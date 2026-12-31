using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Protocol;

namespace PocketMail.Tests
{
    /// <summary>
    /// Small in-memory IMAP4rev1 server used to exercise <see cref="ImapClient"/> and <see cref="PocketMail.Services.MailSession"/>
    /// end to end over real loopback sockets (plain, STARTTLS and implicit TLS).
    /// </summary>
    public sealed class FakeImapServer : IDisposable
    {
        public sealed class Message
        {
            public uint Uid;
            public byte[] Raw;
            public readonly HashSet<string> Flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public DateTimeOffset InternalDate;
        }

        public sealed class Mailbox
        {
            public string Name;
            public readonly List<string> Attributes = new List<string>();
            public readonly List<Message> Messages = new List<Message>();
            public uint NextUid = 1;
        }

        public sealed class ServerOptions
        {
            public bool EnableStartTls;
            public bool EnableSsl;
            public bool AdvertiseMove = true;
            public bool AdvertiseUidPlus = true;
            public bool AdvertiseId = true;
            public bool RequireId;
            public string User = "user@example.com";
            public string Password = "password123";
            /// <summary>When non-empty the server advertises AUTH=XOAUTH2 and accepts this bearer token.</summary>
            public string AccessToken;
            public bool AdvertiseSaslIr = true;
        }

        public sealed class AppendedMessage
        {
            public string Folder;
            public byte[] Raw;
            public HashSet<string> Flags;
            public DateTimeOffset Date;
        }

        private sealed class Connection
        {
            public Stream Stream;
            public bool IsTls;
            public bool Authenticated;
            public bool SawId;
            public bool CloseAfter;
            public Mailbox Selected;
        }

        private readonly ServerOptions _options;
        private TcpListener _listener;
        private readonly List<TcpClient> _clients = new List<TcpClient>();
        private readonly Dictionary<string, Mailbox> _mailboxes = new Dictionary<string, Mailbox>(StringComparer.OrdinalIgnoreCase);
        private volatile bool _disposed;
        private Task _acceptTask;

        public int Port { get; private set; }
        public int Connections;
        public int CommandCount;
        public int LoginCount;
        public int Xoauth2Count;
        public volatile bool DropNextCommand;
        public readonly List<AppendedMessage> Appended = new List<AppendedMessage>();

        public FakeImapServer(ServerOptions options)
        {
            _options = options ?? new ServerOptions();
        }

        public FakeImapServer Start()
        {
            return Start(0);
        }

        /// <summary>Starts listening on the given loopback port (0 = pick a free port).</summary>
        public FakeImapServer Start(int port)
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptTask = Task.Run((Func<Task>)AcceptLoopAsync);
            return this;
        }

        public Mailbox AddMailbox(string name, params string[] attributes)
        {
            var box = new Mailbox { Name = name };
            if (attributes != null) box.Attributes.AddRange(attributes);
            _mailboxes[name] = box;
            return box;
        }

        public Mailbox Box(string name)
        {
            return _mailboxes[name];
        }

        public void AddDefaultBoxes()
        {
            AddMailbox("INBOX", "\\HasNoChildren");
            AddMailbox("Sent", "\\HasNoChildren", "\\Sent");
            AddMailbox("Drafts", "\\HasNoChildren", "\\Drafts");
            AddMailbox("Trash", "\\HasNoChildren", "\\Trash");
            AddMailbox("Junk", "\\HasNoChildren", "\\Junk");
            AddMailbox("Archive", "\\HasNoChildren", "\\Archive");
            AddMailbox(ImapUtf7.Encode("工作"), "\\HasNoChildren");
            AddMailbox(ImapUtf7.Encode("项目/资料"), "\\HasNoChildren");
            AddMailbox("NoSelect", "\\Noselect", "\\HasChildren");
        }

        public Message AddMessage(string boxName, byte[] raw, IEnumerable<string> flags = null, DateTimeOffset? internalDate = null)
        {
            Mailbox box = _mailboxes[boxName];
            var msg = new Message
            {
                Uid = box.NextUid++,
                Raw = raw,
                InternalDate = internalDate ?? new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.FromHours(8))
            };
            if (flags != null)
            {
                foreach (string f in flags) msg.Flags.Add(f);
            }
            box.Messages.Add(msg);
            return msg;
        }

        private async Task AcceptLoopAsync()
        {
            while (!_disposed)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
                lock (_clients) _clients.Add(client);
                var ignored = Task.Run(() => HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            var conn = new Connection { Stream = client.GetStream() };
            try
            {
                if (_options.EnableSsl)
                {
                    var ssl = new SslStream(conn.Stream, false);
                    await ssl.AuthenticateAsServerAsync(TestCertificate.Cert, false, SslProtocols.Tls12 | SslProtocols.Tls13, false).ConfigureAwait(false);
                    conn.Stream = ssl;
                    conn.IsTls = true;
                }
                Interlocked.Increment(ref Connections);
                await WriteAsync(conn, "* OK [CAPABILITY IMAP4rev1 ID] FakeImapServer ready\r\n").ConfigureAwait(false);

                while (!_disposed)
                {
                    string line = await NetUtil.ReadLineStringAsync(conn.Stream).ConfigureAwait(false);
                    if (line == null) break;
                    if (line.Length == 0) continue;
                    if (DropNextCommand)
                    {
                        DropNextCommand = false;
                        break; // simulate an abruptly dropped connection (no response at all)
                    }
                    Interlocked.Increment(ref CommandCount);
                    await ProcessAsync(conn, line).ConfigureAwait(false);
                    if (conn.CloseAfter) break;
                }
            }
            catch
            {
                // connection level errors are expected when a test drops the connection
            }
            finally
            {
                try { client.Close(); } catch { }
            }
        }

        private async Task ProcessAsync(Connection conn, string line)
        {
            int sp = line.IndexOf(' ');
            string tag = sp > 0 ? line.Substring(0, sp) : line;
            string rest = sp > 0 ? line.Substring(sp + 1).TrimStart() : string.Empty;
            string upper = rest.ToUpperInvariant();

            if (upper == "CAPABILITY" || upper.StartsWith("CAPABILITY ", StringComparison.Ordinal))
            {
                await WriteAsync(conn, "* CAPABILITY " + BuildCapabilities(conn) + "\r\n").ConfigureAwait(false);
                await ReplyAsync(conn, tag + " OK CAPABILITY completed\r\n").ConfigureAwait(false);
                return;
            }
            if (upper.StartsWith("STARTTLS", StringComparison.Ordinal))
            {
                if (conn.IsTls || !_options.EnableStartTls)
                {
                    await ReplyAsync(conn, tag + " BAD STARTTLS not available\r\n").ConfigureAwait(false);
                    return;
                }
                await WriteAsync(conn, tag + " OK Begin TLS negotiation now\r\n").ConfigureAwait(false);
                var ssl = new SslStream(conn.Stream, false);
                await ssl.AuthenticateAsServerAsync(TestCertificate.Cert, false, SslProtocols.Tls12 | SslProtocols.Tls13, false).ConfigureAwait(false);
                conn.Stream = ssl;
                conn.IsTls = true;
                return;
            }
            if (upper.StartsWith("ID", StringComparison.Ordinal) && (upper.Length == 2 || upper[2] == ' '))
            {
                conn.SawId = true;
                await WriteAsync(conn, "* ID (\"name\" \"FakeImapServer\" \"version\" \"1.0\")\r\n" + tag + " OK ID completed\r\n").ConfigureAwait(false);
                return;
            }
            if (upper.StartsWith("AUTHENTICATE XOAUTH2", StringComparison.Ordinal))
            {
                if (string.IsNullOrEmpty(_options.AccessToken))
                {
                    await ReplyAsync(conn, tag + " NO [AUTHENTICATIONFAILED] XOAUTH2 not enabled\r\n").ConfigureAwait(false);
                    return;
                }
                string initial = rest.Length > "AUTHENTICATE XOAUTH2".Length
                    ? rest.Substring("AUTHENTICATE XOAUTH2".Length).Trim()
                    : string.Empty;
                if (initial.Length == 0)
                {
                    // Two-step form (client did not use SASL-IR): ask for the initial response.
                    await WriteAsync(conn, "+ \r\n").ConfigureAwait(false);
                    initial = (await NetUtil.ReadLineStringAsync(conn.Stream).ConfigureAwait(false) ?? string.Empty).Trim();
                }
                string decoded;
                try { decoded = Encoding.UTF8.GetString(Convert.FromBase64String(initial)); }
                catch { decoded = string.Empty; }
                string expected = "user=" + _options.User + "\u0001auth=Bearer " + _options.AccessToken + "\u0001\u0001";
                if (decoded == expected)
                {
                    conn.Authenticated = true;
                    Interlocked.Increment(ref LoginCount);
                    Interlocked.Increment(ref Xoauth2Count);
                    await ReplyAsync(conn, tag + " OK [CAPABILITY " + BuildCapabilities(conn) + "] AUTHENTICATE completed\r\n").ConfigureAwait(false);
                }
                else
                {
                    // SASL error challenge (base64 JSON) followed by an empty client response, then the tagged NO.
                    await WriteAsync(conn, "+ eyJzdGF0dXMiOiI0MDEiLCJzY2hlbWVzIjoieG9hdXRoMiJ9\r\n").ConfigureAwait(false);
                    await NetUtil.ReadLineStringAsync(conn.Stream).ConfigureAwait(false);
                    await ReplyAsync(conn, tag + " NO [AUTHENTICATIONFAILED] Invalid credentials\r\n").ConfigureAwait(false);
                }
                return;
            }
            if (upper.StartsWith("LOGIN ", StringComparison.Ordinal))
            {
                List<string> args = SplitArgs(rest.Substring(6));
                string user = args.Count > 0 ? args[0] : string.Empty;
                string pass = args.Count > 1 ? args[1] : string.Empty;
                if (user == _options.User && pass == _options.Password)
                {
                    conn.Authenticated = true;
                    Interlocked.Increment(ref LoginCount);
                    await ReplyAsync(conn, tag + " OK [CAPABILITY " + BuildCapabilities(conn) + "] LOGIN completed\r\n").ConfigureAwait(false);
                }
                else
                {
                    await ReplyAsync(conn, tag + " NO [AUTHENTICATIONFAILED] Invalid credentials\r\n").ConfigureAwait(false);
                }
                return;
            }
            if (upper == "NOOP")
            {
                await ReplyAsync(conn, tag + " OK NOOP completed\r\n").ConfigureAwait(false);
                return;
            }
            if (upper == "LOGOUT")
            {
                await WriteAsync(conn, "* BYE FakeImapServer logging out\r\n" + tag + " OK LOGOUT completed\r\n").ConfigureAwait(false);
                conn.CloseAfter = true;
                return;
            }

            if (!conn.Authenticated)
            {
                await ReplyAsync(conn, tag + " NO [AUTHENTICATIONFAILED] Not authenticated\r\n").ConfigureAwait(false);
                return;
            }

            bool isSelect = upper.StartsWith("SELECT ", StringComparison.Ordinal) || upper.StartsWith("EXAMINE ", StringComparison.Ordinal);
            bool isFetch = upper.StartsWith("FETCH ", StringComparison.Ordinal);
            bool isUid = upper == "UID" || upper.StartsWith("UID ", StringComparison.Ordinal);
            bool isAppend = upper.StartsWith("APPEND ", StringComparison.Ordinal);
            if ((isSelect || isFetch || isUid || isAppend) && _options.RequireId && !conn.SawId)
            {
                await ReplyAsync(conn, tag + " NO [UNAVAILABLE] Unsafe Login. Please contact kefu@example.com for help\r\n").ConfigureAwait(false);
                return;
            }

            if (upper.StartsWith("LIST", StringComparison.Ordinal))
            {
                foreach (Mailbox box in _mailboxes.Values)
                {
                    string attrs = box.Attributes.Count == 0 ? string.Empty : string.Join(" ", box.Attributes.ToArray());
                    await WriteAsync(conn, "* LIST (" + attrs + ") \"/\" " + Quote(box.Name) + "\r\n").ConfigureAwait(false);
                }
                await ReplyAsync(conn, tag + " OK LIST completed\r\n").ConfigureAwait(false);
                return;
            }
            if (isSelect)
            {
                await HandleSelectAsync(conn, tag, rest, upper.StartsWith("EXAMINE", StringComparison.Ordinal)).ConfigureAwait(false);
                return;
            }
            if (isFetch)
            {
                await HandleFetchAsync(conn, tag, rest.Substring(6)).ConfigureAwait(false);
                return;
            }
            if (isUid)
            {
                await HandleUidAsync(conn, tag, rest.Substring(3).TrimStart()).ConfigureAwait(false);
                return;
            }
            if (isAppend)
            {
                await HandleAppendAsync(conn, tag, rest.Substring(7)).ConfigureAwait(false);
                return;
            }
            if (upper == "EXPUNGE")
            {
                if (conn.Selected == null)
                {
                    await ReplyAsync(conn, tag + " BAD No mailbox selected\r\n").ConfigureAwait(false);
                    return;
                }
                await ExpungeAsync(conn, conn.Selected, null).ConfigureAwait(false);
                await ReplyAsync(conn, tag + " OK EXPUNGE completed\r\n").ConfigureAwait(false);
                return;
            }

            await ReplyAsync(conn, tag + " BAD Unknown command: " + rest + "\r\n").ConfigureAwait(false);
        }

        private string BuildCapabilities(Connection conn)
        {
            var caps = new List<string> { "IMAP4rev1", "AUTH=PLAIN", "CHILDREN" };
            if (_options.AdvertiseSaslIr) caps.Add("SASL-IR");
            if (!string.IsNullOrEmpty(_options.AccessToken)) caps.Add("AUTH=XOAUTH2");
            if (_options.AdvertiseUidPlus) caps.Add("UIDPLUS");
            if (_options.AdvertiseMove) caps.Add("MOVE");
            if (_options.AdvertiseId) caps.Add("ID");
            if (!conn.IsTls && _options.EnableStartTls) caps.Add("STARTTLS");
            return string.Join(" ", caps.ToArray());
        }

        private async Task HandleSelectAsync(Connection conn, string tag, string rest, bool examine)
        {
            List<string> args = SplitArgs(rest.Substring(rest.IndexOf(' ') + 1));
            string name = args.Count > 0 ? args[0] : string.Empty;
            Mailbox box;
            if (!_mailboxes.TryGetValue(name, out box))
            {
                await ReplyAsync(conn, tag + " NO Mailbox does not exist: " + name + "\r\n").ConfigureAwait(false);
                return;
            }
            conn.Selected = box;
            var sb = new StringBuilder();
            sb.Append("* ").Append(box.Messages.Count.ToString(CultureInfo.InvariantCulture)).Append(" EXISTS\r\n");
            sb.Append("* 0 RECENT\r\n");
            sb.Append("* FLAGS (\\Seen \\Answered \\Flagged \\Deleted \\Draft)\r\n");
            sb.Append("* OK [PERMANENTFLAGS (\\Seen \\Answered \\Flagged \\Deleted \\Draft \\*)] Flags permitted\r\n");
            sb.Append("* OK [UIDVALIDITY 1] UIDs valid\r\n");
            sb.Append("* OK [UIDNEXT ").Append(box.NextUid.ToString(CultureInfo.InvariantCulture)).Append("] Predicted next UID\r\n");
            sb.Append(tag).Append(" OK [").Append(examine ? "READ-ONLY" : "READ-WRITE").Append("] ").Append(examine ? "EXAMINE" : "SELECT").Append(" completed\r\n");
            await ReplyAsync(conn, sb.ToString()).ConfigureAwait(false);
        }

        private async Task HandleFetchAsync(Connection conn, string tag, string arg)
        {
            if (conn.Selected == null)
            {
                await ReplyAsync(conn, tag + " BAD No mailbox selected\r\n").ConfigureAwait(false);
                return;
            }
            List<string> args = SplitArgs(arg);
            string range = args.Count > 0 ? args[0] : string.Empty;
            Mailbox box = conn.Selected;

            if (range.IndexOf(':') >= 0)
            {
                string[] parts = range.Split(':');
                int start = int.Parse(parts[0], CultureInfo.InvariantCulture);
                int end = int.Parse(parts[1], CultureInfo.InvariantCulture);
                if (start < 1) start = 1;
                if (end > box.Messages.Count) end = box.Messages.Count;
                for (int seq = start; seq <= end; seq++)
                {
                    Message msg = box.Messages[seq - 1];
                    byte[] headers = BuildSummaryHeaders(msg.Raw, new[] { "From", "Subject", "Date" });
                    string head = "* " + seq.ToString(CultureInfo.InvariantCulture) + " FETCH (UID " + msg.Uid.ToString(CultureInfo.InvariantCulture) +
                                  " FLAGS (" + FlagsText(msg) + ") INTERNALDATE \"" + TextUtil.FormatInternalDate(msg.InternalDate) +
                                  "\" RFC822.SIZE " + msg.Raw.Length.ToString(CultureInfo.InvariantCulture) +
                                  " BODY[HEADER.FIELDS (FROM SUBJECT DATE)] {" + headers.Length.ToString(CultureInfo.InvariantCulture) + "}\r\n";
                    await WriteAsync(conn, head).ConfigureAwait(false);
                    await WriteBytesAsync(conn, headers).ConfigureAwait(false);
                    await WriteAsync(conn, ")\r\n").ConfigureAwait(false);
                }
                await ReplyAsync(conn, tag + " OK FETCH completed\r\n").ConfigureAwait(false);
                return;
            }

            await ReplyAsync(conn, tag + " BAD Unsupported FETCH\r\n").ConfigureAwait(false);
        }

        private async Task HandleUidAsync(Connection conn, string tag, string arg)
        {
            if (conn.Selected == null)
            {
                await ReplyAsync(conn, tag + " BAD No mailbox selected\r\n").ConfigureAwait(false);
                return;
            }
            List<string> parts = SplitArgs(arg);
            if (parts.Count < 2)
            {
                await ReplyAsync(conn, tag + " BAD Malformed UID command\r\n").ConfigureAwait(false);
                return;
            }
            string sub = parts[0].ToUpperInvariant();
            Mailbox box = conn.Selected;

            if (sub == "FETCH")
            {
                uint uid = uint.Parse(parts[1], CultureInfo.InvariantCulture);
                int index = FindByUid(box, uid);
                if (index >= 0)
                {
                    Message msg = box.Messages[index];
                    string head = "* " + (index + 1).ToString(CultureInfo.InvariantCulture) + " FETCH (UID " + msg.Uid.ToString(CultureInfo.InvariantCulture) +
                                  " BODY[] {" + msg.Raw.Length.ToString(CultureInfo.InvariantCulture) + "}\r\n";
                    await WriteAsync(conn, head).ConfigureAwait(false);
                    await WriteBytesAsync(conn, msg.Raw).ConfigureAwait(false);
                    await WriteAsync(conn, ")\r\n").ConfigureAwait(false);
                }
                await ReplyAsync(conn, tag + " OK UID FETCH completed\r\n").ConfigureAwait(false);
                return;
            }

            if (sub == "STORE")
            {
                uint uid = uint.Parse(parts[1], CultureInfo.InvariantCulture);
                string op = parts[2].ToUpperInvariant();
                string flagsText = parts.Count > 3 ? parts[3] : "()";
                int index = FindByUid(box, uid);
                if (index >= 0)
                {
                    Message msg = box.Messages[index];
                    bool add = op.StartsWith("+", StringComparison.Ordinal);
                    foreach (string rawFlag in flagsText.Trim('(', ')').Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (add) msg.Flags.Add(rawFlag);
                        else msg.Flags.Remove(rawFlag);
                    }
                    await WriteAsync(conn, "* " + (index + 1).ToString(CultureInfo.InvariantCulture) + " FETCH (UID " + uid.ToString(CultureInfo.InvariantCulture) +
                                            " FLAGS (" + FlagsText(msg) + "))\r\n").ConfigureAwait(false);
                }
                await ReplyAsync(conn, tag + " OK UID STORE completed\r\n").ConfigureAwait(false);
                return;
            }

            if (sub == "COPY" || sub == "MOVE")
            {
                uint uid = uint.Parse(parts[1], CultureInfo.InvariantCulture);
                string destName = parts.Count > 2 ? parts[2] : string.Empty;
                Mailbox dest;
                if (!_mailboxes.TryGetValue(destName, out dest))
                {
                    await ReplyAsync(conn, tag + " NO [TRYCREATE] Mailbox does not exist: " + destName + "\r\n").ConfigureAwait(false);
                    return;
                }
                int index = FindByUid(box, uid);
                if (index < 0)
                {
                    await ReplyAsync(conn, tag + " NO No such message\r\n").ConfigureAwait(false);
                    return;
                }
                Message source = box.Messages[index];
                var copy = new Message { Uid = dest.NextUid++, Raw = source.Raw, InternalDate = DateTimeOffset.Now };
                foreach (string f in source.Flags) copy.Flags.Add(f);
                dest.Messages.Add(copy);
                if (sub == "MOVE")
                {
                    box.Messages.RemoveAt(index);
                    await WriteAsync(conn, "* OK [COPYUID " + dest.NextUid.ToString(CultureInfo.InvariantCulture) + "] Moved\r\n").ConfigureAwait(false);
                }
                await ReplyAsync(conn, tag + " OK UID " + sub + " completed\r\n").ConfigureAwait(false);
                return;
            }

            if (sub == "EXPUNGE")
            {
                uint uid = uint.Parse(parts[1], CultureInfo.InvariantCulture);
                int index = FindByUid(box, uid);
                if (index >= 0 && box.Messages[index].Flags.Contains("\\Deleted"))
                {
                    box.Messages.RemoveAt(index);
                    await WriteAsync(conn, "* " + (index + 1).ToString(CultureInfo.InvariantCulture) + " EXPUNGE\r\n").ConfigureAwait(false);
                }
                await ReplyAsync(conn, tag + " OK UID EXPUNGE completed\r\n").ConfigureAwait(false);
                return;
            }

            await ReplyAsync(conn, tag + " BAD Unsupported UID command\r\n").ConfigureAwait(false);
        }

        private async Task ExpungeAsync(Connection conn, Mailbox box, uint? onlyUid)
        {
            for (int i = 0; i < box.Messages.Count; )
            {
                Message msg = box.Messages[i];
                bool deleted = msg.Flags.Contains("\\Deleted") && (!onlyUid.HasValue || msg.Uid == onlyUid.Value);
                if (deleted)
                {
                    box.Messages.RemoveAt(i);
                    await WriteAsync(conn, "* " + (i + 1).ToString(CultureInfo.InvariantCulture) + " EXPUNGE\r\n").ConfigureAwait(false);
                }
                else
                {
                    i++;
                }
            }
        }

        private async Task HandleAppendAsync(Connection conn, string tag, string arg)
        {
            Match m = Regex.Match(arg, "^\"((?:[^\"\\\\]|\\\\.)*)\"\\s+\\(([^)]*)\\)\\s+\"([^\"]*)\"\\s+\\{(\\d+)\\}$", RegexOptions.IgnoreCase);
            if (!m.Success)
            {
                await ReplyAsync(conn, tag + " BAD Malformed APPEND: " + arg + "\r\n").ConfigureAwait(false);
                return;
            }
            string name = UnescapeQuoted(m.Groups[1].Value);
            Mailbox box;
            if (!_mailboxes.TryGetValue(name, out box))
            {
                await ReplyAsync(conn, tag + " NO [TRYCREATE] Mailbox does not exist: " + name + "\r\n").ConfigureAwait(false);
                return;
            }
            int count = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
            await WriteAsync(conn, "+ Ready for literal data\r\n").ConfigureAwait(false);

            byte[] literal = await NetUtil.ReadExactAsync(conn.Stream, count).ConfigureAwait(false);
            await NetUtil.ReadLineBytesAsync(conn.Stream).ConfigureAwait(false); // CRLF that terminates the command

            DateTimeOffset date;
            if (!TextUtil.TryParseInternalDate(m.Groups[3].Value, out date)) date = DateTimeOffset.Now;
            var msg = new Message { Uid = box.NextUid++, Raw = literal, InternalDate = date };
            string flagsText = m.Groups[2].Value;
            foreach (string flag in flagsText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) msg.Flags.Add(flag);
            box.Messages.Add(msg);

            lock (Appended)
            {
                Appended.Add(new AppendedMessage
                {
                    Folder = box.Name,
                    Raw = literal,
                    Flags = new HashSet<string>(msg.Flags, StringComparer.OrdinalIgnoreCase),
                    Date = date
                });
            }
            await ReplyAsync(conn, tag + " OK [APPENDUID 1 " + msg.Uid.ToString(CultureInfo.InvariantCulture) + "] APPEND completed\r\n").ConfigureAwait(false);
        }

        private static int FindByUid(Mailbox box, uint uid)
        {
            for (int i = 0; i < box.Messages.Count; i++)
            {
                if (box.Messages[i].Uid == uid) return i;
            }
            return -1;
        }

        private static string FlagsText(Message msg)
        {
            return string.Join(" ", new List<string>(msg.Flags).ToArray());
        }

        private static byte[] BuildSummaryHeaders(byte[] raw, string[] wanted)
        {
            int end = raw.Length;
            for (int i = 0; i + 3 < raw.Length; i++)
            {
                if (raw[i] == (byte)'\r' && raw[i + 1] == (byte)'\n' && raw[i + 2] == (byte)'\r' && raw[i + 3] == (byte)'\n')
                {
                    end = i;
                    break;
                }
            }
            byte[] headerBytes = new byte[end];
            Buffer.BlockCopy(raw, 0, headerBytes, 0, end);
            MimeHeaders headers = MimeHeaders.Parse(headerBytes);
            using (var output = new MemoryStream())
            {
                for (int i = 0; i < wanted.Length; i++)
                {
                    byte[] value = headers.GetBytes(wanted[i]);
                    if (value == null) continue;
                    byte[] prefix = Encoding.ASCII.GetBytes(wanted[i] + ": ");
                    output.Write(prefix, 0, prefix.Length);
                    output.Write(value, 0, value.Length);
                    output.WriteByte((byte)'\r');
                    output.WriteByte((byte)'\n');
                }
                output.WriteByte((byte)'\r');
                output.WriteByte((byte)'\n');
                return output.ToArray();
            }
        }

        private static string Quote(string value)
        {
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private static string UnescapeQuoted(string value)
        {
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] == '\\' && i + 1 < value.Length) sb.Append(value[++i]);
                else sb.Append(value[i]);
            }
            return sb.ToString();
        }

        /// <summary>Tokenizes an IMAP argument string into quoted strings, parenthesized groups and atoms.</summary>
        public static List<string> SplitArgs(string text)
        {
            var list = new List<string>();
            if (text == null) return list;
            int i = 0;
            while (i < text.Length)
            {
                while (i < text.Length && text[i] == ' ') i++;
                if (i >= text.Length) break;
                if (text[i] == '"')
                {
                    i++;
                    var sb = new StringBuilder();
                    while (i < text.Length)
                    {
                        char c = text[i++];
                        if (c == '\\' && i < text.Length) sb.Append(text[i++]);
                        else if (c == '"') break;
                        else sb.Append(c);
                    }
                    list.Add(sb.ToString());
                }
                else if (text[i] == '(')
                {
                    int depth = 0;
                    int start = i;
                    while (i < text.Length)
                    {
                        if (text[i] == '(') depth++;
                        else if (text[i] == ')')
                        {
                            depth--;
                            if (depth == 0) { i++; break; }
                        }
                        i++;
                    }
                    list.Add(text.Substring(start, i - start));
                }
                else
                {
                    int start = i;
                    while (i < text.Length && text[i] != ' ') i++;
                    list.Add(text.Substring(start, i - start));
                }
            }
            return list;
        }

        private static async Task WriteAsync(Connection conn, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            await conn.Stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            await conn.Stream.FlushAsync().ConfigureAwait(false);
        }

        private static async Task WriteBytesAsync(Connection conn, byte[] bytes)
        {
            await conn.Stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            await conn.Stream.FlushAsync().ConfigureAwait(false);
        }

        private static async Task ReplyAsync(Connection conn, string text)
        {
            await WriteAsync(conn, text).ConfigureAwait(false);
        }

        public void Dispose()
        {
            _disposed = true;
            try { _listener.Stop(); } catch { }
            lock (_clients)
            {
                foreach (TcpClient c in _clients)
                {
                    try { c.Close(); } catch { }
                }
                _clients.Clear();
            }
        }
    }
}
