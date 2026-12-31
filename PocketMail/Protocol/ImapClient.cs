using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PocketMail.Protocol
{
    /// <summary>
    /// IMAP4rev1 client (RFC 3501) with UIDPLUS, MOVE, ID (RFC 2971) and STARTTLS support.
    /// All public operations are serialized; one instance represents one connection session.
    /// </summary>
    public sealed class ImapClient : IDisposable
    {
        private const int DefaultTimeoutMs = 60000;
        private const int MaxLiteralSize = 128 * 1024 * 1024;

        private sealed class CommandResult
        {
            public string Tag;
            public string Status;
            public string Text;
            public string Code;
            public readonly List<List<object>> Untagged = new List<List<object>>();
        }

        private readonly Func<IMailTransport> _transportFactory;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private BufferedTransport _io;
        private int _tagCounter;
        private ImapCapabilities _capabilities = new ImapCapabilities(null);

        public ImapClient(Func<IMailTransport> transportFactory)
        {
            if (transportFactory == null) throw new ArgumentNullException("transportFactory");
            _transportFactory = transportFactory;
        }

        public ImapCapabilities Capabilities { get { return _capabilities; } }

        public bool IsConnected { get { return _io != null && !_io.IsClosed; } }

        // ---------------------------------------------------------------------
        // Connection management
        // ---------------------------------------------------------------------

        public async Task ConnectAsync(ImapConnectionOptions options, CancellationToken ct)
        {
            if (options == null) throw new ArgumentNullException("options");
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                CloseInternal();
                _tagCounter = 0;
                _capabilities = new ImapCapabilities(null);

                IMailTransport transport = _transportFactory();
                var io = new BufferedTransport(transport) { TimeoutMs = DefaultTimeoutMs };
                _io = io;
                try
                {
                    try
                    {
                        await transport.ConnectAsync(options.Host, options.Port, options.Security == MailSecurity.SslTls, ct).ConfigureAwait(false);
                    }
                    catch (MailException) { throw; }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        throw new MailConnectionException("无法连接到 IMAP 服务器 " + options.Host + ":" + options.Port + "。", ex);
                    }

                    string greeting = await io.ReadLineAsync(ct).ConfigureAwait(false);
                    bool preAuth = greeting.StartsWith("* PREAUTH", StringComparison.OrdinalIgnoreCase);
                    if (!greeting.StartsWith("* OK", StringComparison.OrdinalIgnoreCase) && !preAuth)
                        throw new MailConnectionException("IMAP 服务器拒绝连接：" + greeting);

                    await FetchCapabilitiesInternalAsync(ct).ConfigureAwait(false);

                    if (options.Security == MailSecurity.StartTls)
                    {
                        if (!_capabilities.Has("STARTTLS"))
                            throw new MailProtocolException("IMAP 服务器不支持 STARTTLS 加密，请改用 SSL/TLS 端口或检查服务器设置。", null);
                        CommandResult startTls = await SendCommandAsync("STARTTLS", ct).ConfigureAwait(false);
                        if (!IsOk(startTls)) throw new MailProtocolException("STARTTLS 失败：" + startTls.Text, startTls.Text);
                        await io.UpgradeToSslAsync(options.Host, ct).ConfigureAwait(false);
                        await FetchCapabilitiesInternalAsync(ct).ConfigureAwait(false);
                    }

                    if (!preAuth)
                    {
                        if (!string.IsNullOrEmpty(options.AccessToken))
                        {
                            // OAuth2 (XOAUTH2): used by Outlook.com / Microsoft 365 and Gmail.
                            CommandResult auth = await AuthenticateXoauth2Async(options.UserName ?? string.Empty, options.AccessToken, ct).ConfigureAwait(false);
                            if (!IsOk(auth))
                                throw new MailAuthenticationException("Outlook 授权登录被服务器拒绝：" + auth.Text);
                            await FetchCapabilitiesInternalAsync(ct).ConfigureAwait(false);
                        }
                        else
                        {
                            if (options.Security == MailSecurity.None && _capabilities.Has("LOGINDISABLED"))
                                throw new MailAuthenticationException("服务器禁止在未加密的连接上登录，请启用 SSL/TLS 或 STARTTLS。");
                            string command = "LOGIN " + QuoteImapString(options.UserName ?? string.Empty) + " " + QuoteImapString(options.Password ?? string.Empty);
                            CommandResult login = await SendCommandAsync(command, ct).ConfigureAwait(false);
                            if (!IsOk(login)) throw new MailAuthenticationException("登录被服务器拒绝：" + login.Text);
                            await FetchCapabilitiesInternalAsync(ct).ConfigureAwait(false);
                        }
                    }

                    // RFC 2971 ID: NetEase (163 / 126 / yeah.net) requires clients to identify themselves.
                    if (_capabilities.Has("ID"))
                    {
                        await SendCommandAsync("ID (\"name\" \"PocketMail\" \"version\" \"1.0\" \"vendor\" \"PocketMail\")", ct).ConfigureAwait(false);
                    }
                }
                catch
                {
                    CloseInternal();
                    throw;
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<ImapCapabilities> RefreshCapabilitiesAsync(CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                EnsureConnected();
                return await FetchCapabilitiesInternalAsync(ct).ConfigureAwait(false);
            }
            catch (MailConnectionException)
            {
                CloseInternal();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task LogoutAsync(CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (IsConnected)
                {
                    try
                    {
                        string tag = NextTag();
                        await _io.WriteLineAsync(tag + " LOGOUT", ct).ConfigureAwait(false);
                        await ReadUntilTaggedAsync(tag, ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        // The server is allowed to close the connection immediately after LOGOUT.
                    }
                }
            }
            finally
            {
                CloseInternal();
                _gate.Release();
            }
        }

        public async Task NoopAsync(CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                EnsureConnected();
                CommandResult r = await SendCommandAsync("NOOP", ct).ConfigureAwait(false);
                if (!IsOk(r)) throw new MailProtocolException("NOOP 失败：" + r.Text, r.Text);
            }
            catch (MailConnectionException)
            {
                CloseInternal();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        public void Dispose()
        {
            CloseInternal();
        }

        // ---------------------------------------------------------------------
        // IMAP commands
        // ---------------------------------------------------------------------

        public async Task<IList<ImapMailboxInfo>> ListMailboxesAsync(CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                EnsureConnected();
                CommandResult r = await SendCommandAsync("LIST \"\" \"*\"", ct).ConfigureAwait(false);
                if (!IsOk(r)) throw new MailProtocolException("读取文件夹列表失败：" + r.Text, r.Text);

                var result = new List<ImapMailboxInfo>();
                for (int u = 0; u < r.Untagged.Count; u++)
                {
                    List<object> tokens = r.Untagged[u];
                    if (tokens.Count < 5) continue;
                    if (!string.Equals(tokens[1] as string, "LIST", StringComparison.OrdinalIgnoreCase)) continue;

                    var attributes = new List<string>();
                    var attrList = tokens[2] as List<object>;
                    if (attrList != null)
                    {
                        for (int i = 0; i < attrList.Count; i++)
                        {
                            string a = attrList[i] as string;
                            if (a != null) attributes.Add(a);
                        }
                    }

                    string delimiter = tokens[3] as string;
                    if (string.Equals(delimiter, "NIL", StringComparison.OrdinalIgnoreCase)) delimiter = null;

                    string rawName = tokens[4] as string;
                    byte[] nameLiteral = tokens[4] as byte[];
                    if (rawName == null && nameLiteral != null) rawName = TextUtil.Latin1String(nameLiteral, 0, nameLiteral.Length);
                    if (rawName == null) continue;

                    string decoded = ImapUtf7.Decode(rawName);
                    var info = new ImapMailboxInfo
                    {
                        EncodedName = rawName,
                        Name = decoded,
                        Delimiter = delimiter,
                        Attributes = attributes,
                        Kind = ImapFolderKinds.Determine(decoded, attributes)
                    };
                    result.Add(info);
                }
                return result;
            }
            catch (MailConnectionException)
            {
                CloseInternal();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<SelectResult> SelectAsync(string encodedMailboxName, bool readOnly, CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                EnsureConnected();
                string command = (readOnly ? "EXAMINE " : "SELECT ") + QuoteImapString(encodedMailboxName);
                CommandResult r = await SendCommandAsync(command, ct).ConfigureAwait(false);
                if (!IsOk(r)) throw new MailProtocolException("无法打开文件夹「" + ImapUtf7.Decode(encodedMailboxName ?? string.Empty) + "」：" + r.Text, r.Text);
                return ProcessSelectResult(r, readOnly);
            }
            catch (MailConnectionException)
            {
                CloseInternal();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Fetches flags and FROM/SUBJECT/DATE headers for a sequence number range (inclusive).</summary>
        public async Task<IList<MailSummary>> FetchSummariesAsync(int startSequence, int endSequence, CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                EnsureConnected();
                string command = "FETCH " + startSequence.ToString(CultureInfo.InvariantCulture) + ":" +
                                 endSequence.ToString(CultureInfo.InvariantCulture) +
                                 " (UID FLAGS INTERNALDATE RFC822.SIZE BODY.PEEK[HEADER.FIELDS (FROM SUBJECT DATE)])";
                CommandResult r = await SendCommandAsync(command, ct).ConfigureAwait(false);
                if (!IsOk(r)) throw new MailProtocolException("读取邮件列表失败：" + r.Text, r.Text);

                var result = new List<MailSummary>();
                for (int u = 0; u < r.Untagged.Count; u++)
                {
                    List<object> tokens = r.Untagged[u];
                    if (tokens.Count < 4) continue;
                    if (tokens[1] as string == null) continue;
                    if (!string.Equals(tokens[2] as string, "FETCH", StringComparison.OrdinalIgnoreCase)) continue;
                    var items = tokens[3] as List<object>;
                    if (items == null) continue;
                    MailSummary summary = ParseSummaryFetch(tokens[1] as string, items);
                    if (summary != null) result.Add(summary);
                }
                return result;
            }
            catch (MailConnectionException)
            {
                CloseInternal();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Downloads the complete raw message (headers + body) for a UID.</summary>
        public async Task<byte[]> FetchMessageRawAsync(uint uid, CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                EnsureConnected();
                CommandResult r = await SendCommandAsync("UID FETCH " + uid.ToString(CultureInfo.InvariantCulture) + " (BODY.PEEK[])", ct).ConfigureAwait(false);
                if (!IsOk(r)) throw new MailProtocolException("读取邮件内容失败：" + r.Text, r.Text);

                for (int u = 0; u < r.Untagged.Count; u++)
                {
                    List<object> tokens = r.Untagged[u];
                    if (tokens.Count < 4) continue;
                    if (!string.Equals(tokens[2] as string, "FETCH", StringComparison.OrdinalIgnoreCase)) continue;
                    var items = tokens[3] as List<object>;
                    if (items == null) continue;
                    for (int i = 0; i + 1 < items.Count; i += 2)
                    {
                        string key = items[i] as string;
                        if (key == null || !key.StartsWith("BODY[", StringComparison.OrdinalIgnoreCase)) continue;
                        byte[] literal = items[i + 1] as byte[];
                        if (literal != null) return literal;
                        string text = items[i + 1] as string;
                        if (text != null) return TextUtil.Latin1Bytes(text);
                    }
                }
                throw new MailProtocolException("服务器没有返回该邮件的内容（UID " + uid + "）。", null);
            }
            catch (MailConnectionException)
            {
                CloseInternal();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task StoreFlagsAsync(uint uid, string flag, bool set, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(flag) || flag.IndexOfAny(new[] { ' ', '(', ')', '"', '\r', '\n' }) >= 0)
                throw new ArgumentException("无效的邮件标记。", "flag");
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                EnsureConnected();
                string command = "UID STORE " + uid.ToString(CultureInfo.InvariantCulture) + " " +
                                 (set ? "+FLAGS.SILENT " : "-FLAGS.SILENT ") + "(" + flag + ")";
                CommandResult r = await SendCommandAsync(command, ct).ConfigureAwait(false);
                if (!IsOk(r)) throw new MailProtocolException("更新邮件标记失败：" + r.Text, r.Text);
            }
            catch (MailConnectionException)
            {
                CloseInternal();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Moves a message to <paramref name="destinationEncodedName"/> (using MOVE when available, otherwise
        /// COPY + STORE \Deleted + EXPUNGE). When <paramref name="permanent"/> is true or no destination is
        /// given the message is deleted permanently from the currently selected mailbox.
        /// </summary>
        public async Task DeleteMessageAsync(uint uid, string destinationEncodedName, bool permanent, CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                EnsureConnected();
                string uidText = uid.ToString(CultureInfo.InvariantCulture);

                if (!permanent && !string.IsNullOrEmpty(destinationEncodedName))
                {
                    if (_capabilities.Has("MOVE"))
                    {
                        CommandResult move = await SendCommandAsync("UID MOVE " + uidText + " " + QuoteImapString(destinationEncodedName), ct).ConfigureAwait(false);
                        if (!IsOk(move)) throw new MailProtocolException("移动邮件失败：" + move.Text, move.Text);
                        return;
                    }
                    CommandResult copy = await SendCommandAsync("UID COPY " + uidText + " " + QuoteImapString(destinationEncodedName), ct).ConfigureAwait(false);
                    if (!IsOk(copy)) throw new MailProtocolException("移动邮件失败（无法复制到目标文件夹）：" + copy.Text, copy.Text);
                }

                CommandResult store = await SendCommandAsync("UID STORE " + uidText + " +FLAGS.SILENT (\\Deleted)", ct).ConfigureAwait(false);
                if (!IsOk(store)) throw new MailProtocolException("删除邮件失败：" + store.Text, store.Text);

                string expungeCommand = _capabilities.Has("UIDPLUS") ? "UID EXPUNGE " + uidText : "EXPUNGE";
                CommandResult expunge = await SendCommandAsync(expungeCommand, ct).ConfigureAwait(false);
                if (!IsOk(expunge)) throw new MailProtocolException("删除邮件失败：" + expunge.Text, expunge.Text);
            }
            catch (MailConnectionException)
            {
                CloseInternal();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Appends a raw message to a mailbox (used for Sent copies and drafts).</summary>
        public async Task AppendMessageAsync(string encodedMailboxName, IList<string> flags, DateTimeOffset date, byte[] rawMessage, CancellationToken ct)
        {
            if (rawMessage == null) throw new ArgumentNullException("rawMessage");
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                EnsureConnected();
                var flagText = new StringBuilder();
                flagText.Append('(');
                if (flags != null)
                {
                    for (int i = 0; i < flags.Count; i++)
                    {
                        string f = flags[i];
                        if (string.IsNullOrEmpty(f) || f.IndexOfAny(new[] { ' ', '(', ')', '"', '\r', '\n' }) >= 0) continue;
                        if (flagText.Length > 1) flagText.Append(' ');
                        flagText.Append(f);
                    }
                }
                flagText.Append(')');

                string tag = NextTag();
                string command = tag + " APPEND " + QuoteImapString(encodedMailboxName) + " " + flagText +
                                 " " + QuoteImapString(TextUtil.FormatInternalDate(date)) + " {" + rawMessage.Length.ToString(CultureInfo.InvariantCulture) + "}";
                await _io.WriteLineAsync(command, ct).ConfigureAwait(false);

                // Wait for the continuation request ("+ ..."). The server may reject the command immediately.
                while (true)
                {
                    string line = await _io.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line.StartsWith("+", StringComparison.Ordinal)) break;
                    if (line.StartsWith("* BYE", StringComparison.OrdinalIgnoreCase))
                        throw new MailConnectionException("服务器关闭了连接：" + line);
                    if (line.StartsWith(tag + " ", StringComparison.OrdinalIgnoreCase))
                    {
                        string[] parts = line.Split(new[] { ' ' }, 3);
                        string status = parts.Length > 1 ? parts[1] : string.Empty;
                        string text = parts.Length > 2 ? parts[2] : string.Empty;
                        throw new MailProtocolException("追加邮件失败：" + text, text);
                    }
                    // ignore other untagged responses
                }

                int writeTimeout = Math.Max(DefaultTimeoutMs, 120000 + (int)Math.Min(480000L, rawMessage.Length / 1024L * 100L));
                await _io.WriteAsync(rawMessage, 0, rawMessage.Length, ct, writeTimeout).ConfigureAwait(false);
                await _io.WriteLineAsync(string.Empty, ct).ConfigureAwait(false);

                CommandResult r = await ReadUntilTaggedAsync(tag, ct).ConfigureAwait(false);
                if (!IsOk(r)) throw new MailProtocolException("追加邮件失败：" + r.Text, r.Text);
            }
            catch (MailConnectionException)
            {
                CloseInternal();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        // ---------------------------------------------------------------------
        // Response parsing
        // ---------------------------------------------------------------------

        private async Task<ImapCapabilities> FetchCapabilitiesInternalAsync(CancellationToken ct)
        {
            CommandResult r = await SendCommandAsync("CAPABILITY", ct).ConfigureAwait(false);
            if (IsOk(r))
            {
                var list = new List<string>();
                for (int u = 0; u < r.Untagged.Count; u++)
                {
                    List<object> tokens = r.Untagged[u];
                    if (tokens.Count >= 2 && string.Equals(tokens[1] as string, "CAPABILITY", StringComparison.OrdinalIgnoreCase))
                    {
                        for (int i = 2; i < tokens.Count; i++)
                        {
                            string cap = tokens[i] as string;
                            if (!string.IsNullOrEmpty(cap)) list.Add(cap);
                        }
                    }
                }
                _capabilities = new ImapCapabilities(list);
            }
            return _capabilities;
        }

        private static SelectResult ProcessSelectResult(CommandResult r, bool readOnly)
        {
            var result = new SelectResult { ReadOnly = readOnly };
            for (int u = 0; u < r.Untagged.Count; u++)
            {
                List<object> tokens = r.Untagged[u];
                if (tokens.Count < 3) continue;
                string second = tokens[1] as string;
                if (second == null) continue;

                int exists;
                if (string.Equals(tokens[2] as string, "EXISTS", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(second, NumberStyles.Integer, CultureInfo.InvariantCulture, out exists))
                {
                    result.Exists = exists;
                }
                else if (second.Equals("OK", StringComparison.OrdinalIgnoreCase))
                {
                    ApplySelectCode(result, ExtractResponseCode(tokens, 2));
                }
            }
            ApplySelectCode(result, r.Code);
            if (r.Code != null && r.Code.StartsWith("READ-ONLY", StringComparison.OrdinalIgnoreCase)) result.ReadOnly = true;
            return result;
        }

        private static void ApplySelectCode(SelectResult result, string code)
        {
            if (string.IsNullOrEmpty(code)) return;
            string[] parts = code.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return;
            uint value;
            if (!uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out value)) return;
            if (parts[0].Equals("UIDVALIDITY", StringComparison.OrdinalIgnoreCase)) result.UidValidity = value;
            else if (parts[0].Equals("UIDNEXT", StringComparison.OrdinalIgnoreCase)) result.UidNext = value;
        }

        private static MailSummary ParseSummaryFetch(string sequenceText, List<object> items)
        {
            uint sequence;
            if (!uint.TryParse(sequenceText, NumberStyles.None, CultureInfo.InvariantCulture, out sequence)) return null;

            var summary = new MailSummary { SequenceNumber = sequence };
            byte[] headerBytes = null;
            DateTimeOffset internalDate = DateTimeOffset.MinValue;

            for (int i = 0; i + 1 < items.Count; i += 2)
            {
                string key = items[i] as string;
                if (key == null) { i--; continue; }
                object value = items[i + 1];

                if (key.Equals("UID", StringComparison.OrdinalIgnoreCase))
                {
                    uint uid;
                    if (value is string && uint.TryParse((string)value, NumberStyles.None, CultureInfo.InvariantCulture, out uid)) summary.Uid = uid;
                }
                else if (key.Equals("FLAGS", StringComparison.OrdinalIgnoreCase))
                {
                    var flags = value as List<object>;
                    if (flags != null)
                    {
                        for (int f = 0; f < flags.Count; f++)
                        {
                            string flag = flags[f] as string;
                            if (flag == null) continue;
                            if (flag.Equals("\\Seen", StringComparison.OrdinalIgnoreCase)) summary.IsRead = true;
                            else if (flag.Equals("\\Flagged", StringComparison.OrdinalIgnoreCase)) summary.IsFlagged = true;
                            else if (flag.Equals("\\Answered", StringComparison.OrdinalIgnoreCase)) summary.IsAnswered = true;
                            else if (flag.Equals("\\Draft", StringComparison.OrdinalIgnoreCase)) summary.IsDraft = true;
                            else if (flag.Equals("\\Deleted", StringComparison.OrdinalIgnoreCase)) summary.IsDeleted = true;
                        }
                    }
                }
                else if (key.Equals("INTERNALDATE", StringComparison.OrdinalIgnoreCase))
                {
                    string text = value as string;
                    if (text != null) TextUtil.TryParseInternalDate(text, out internalDate);
                }
                else if (key.Equals("RFC822.SIZE", StringComparison.OrdinalIgnoreCase))
                {
                    long size;
                    if (value is string && long.TryParse((string)value, NumberStyles.Integer, CultureInfo.InvariantCulture, out size)) summary.Size = size;
                }
                else if (key.StartsWith("BODY[", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] literal = value as byte[];
                    if (literal != null) headerBytes = literal;
                }
            }

            if (headerBytes != null) MimeParser.FillSummaryFromHeaders(headerBytes, summary);
            if (summary.Date == DateTimeOffset.MinValue && internalDate != DateTimeOffset.MinValue) summary.Date = internalDate;
            return summary;
        }

        /// <summary>
        /// Runs AUTHENTICATE XOAUTH2 using SASL-IR when advertised and a two-step exchange otherwise.
        /// A "+" challenge after the initial response is the server's base64 error JSON: an empty line
        /// is sent to terminate the exchange so the tagged NO can be read.
        /// </summary>
        private async Task<CommandResult> AuthenticateXoauth2Async(string userName, string accessToken, CancellationToken ct)
        {
            string initial = OAuth2.BuildXoauth2InitialResponse(userName, accessToken);
            bool saslIr = _capabilities.Has("SASL-IR");
            string tag = NextTag();
            await _io.WriteLineAsync(tag + " AUTHENTICATE XOAUTH2" + (saslIr ? (" " + initial) : string.Empty), ct).ConfigureAwait(false);

            bool sentInitial = saslIr;
            var result = new CommandResult { Tag = tag };
            while (true)
            {
                string line = await _io.ReadLineAsync(ct).ConfigureAwait(false);
                if (line.StartsWith("+", StringComparison.Ordinal))
                {
                    if (!sentInitial)
                    {
                        await _io.WriteLineAsync(initial, ct).ConfigureAwait(false);
                        sentInitial = true;
                    }
                    else
                    {
                        await _io.WriteLineAsync(string.Empty, ct).ConfigureAwait(false);
                    }
                    continue;
                }
                if (line.StartsWith("* BYE", StringComparison.OrdinalIgnoreCase))
                    throw new MailConnectionException("服务器关闭了连接：" + line);
                if (line.StartsWith("*", StringComparison.Ordinal))
                {
                    // Untagged server responses (capabilities etc.) are not needed here.
                    continue;
                }
                if (line.StartsWith(tag + " ", StringComparison.OrdinalIgnoreCase))
                {
                    string[] parts = line.Split(new[] { ' ' }, 3);
                    result.Status = parts.Length > 1 ? parts[1] : string.Empty;
                    result.Text = parts.Length > 2 ? parts[2] : string.Empty;
                    return result;
                }
                // Unexpected continuation/tag: keep scanning until the tagged response or connection close.
            }
        }

        private async Task<CommandResult> SendCommandAsync(string command, CancellationToken ct)
        {
            string tag = NextTag();
            await _io.WriteLineAsync(tag + " " + command, ct).ConfigureAwait(false);
            return await ReadUntilTaggedAsync(tag, ct).ConfigureAwait(false);
        }

        private async Task<CommandResult> ReadUntilTaggedAsync(string tag, CancellationToken ct)
        {
            var result = new CommandResult { Tag = tag };
            while (true)
            {
                List<object> tokens = await ReadResponseAsync(ct).ConfigureAwait(false);
                if (tokens.Count == 0) continue;
                string first = tokens[0] as string;
                if (first == null) continue;

                if (first == "*")
                {
                    result.Untagged.Add(tokens);
                    continue;
                }
                if (string.Equals(first, tag, StringComparison.OrdinalIgnoreCase))
                {
                    result.Status = tokens.Count > 1 ? (tokens[1] as string ?? string.Empty) : string.Empty;
                    result.Text = BuildText(tokens, 2);
                    result.Code = ExtractResponseCode(tokens, 2);
                    return result;
                }
                // Ignore unexpected lines (wrong tag, stray continuation).
            }
        }

        private async Task<List<object>> ReadResponseAsync(CancellationToken ct)
        {
            string line = await _io.ReadLineAsync(ct).ConfigureAwait(false);
            var reader = new TokenReader(this, line, ct);
            return await reader.ReadResponseAsync().ConfigureAwait(false);
        }

        private Task<byte[]> ReadLiteralAsync(int count, CancellationToken ct)
        {
            return _io.ReadExactAsync(count, ct);
        }

        private Task<string> ReadLineRawAsync(CancellationToken ct)
        {
            return _io.ReadLineAsync(ct);
        }

        private static bool IsOk(CommandResult r)
        {
            return r != null && string.Equals(r.Status, "OK", StringComparison.OrdinalIgnoreCase);
        }

        private static string BuildText(List<object> tokens, int start)
        {
            var sb = new StringBuilder();
            for (int i = start; i < tokens.Count; i++)
            {
                string s = tokens[i] as string;
                if (s == null) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(s);
            }
            return sb.ToString();
        }

        private static string ExtractResponseCode(List<object> tokens, int startIndex)
        {
            if (tokens == null || startIndex >= tokens.Count) return null;
            string first = tokens[startIndex] as string;
            if (first == null || !first.StartsWith("[", StringComparison.Ordinal)) return null;

            var sb = new StringBuilder(first);
            if (!first.EndsWith("]", StringComparison.Ordinal))
            {
                for (int i = startIndex + 1; i < tokens.Count; i++)
                {
                    string t = tokens[i] as string;
                    if (t == null) break;
                    sb.Append(' ').Append(t);
                    if (t.EndsWith("]", StringComparison.Ordinal)) break;
                }
            }
            string code = sb.ToString();
            if (code.StartsWith("[", StringComparison.Ordinal)) code = code.Substring(1);
            if (code.EndsWith("]", StringComparison.Ordinal)) code = code.Substring(0, code.Length - 1);
            return code.Trim();
        }

        private string NextTag()
        {
            _tagCounter++;
            return "A" + _tagCounter.ToString("D4", CultureInfo.InvariantCulture);
        }

        public static string QuoteImapString(string value)
        {
            if (value == null) value = string.Empty;
            if (value.IndexOf('\r') >= 0 || value.IndexOf('\n') >= 0)
                throw new MailException("参数中包含非法的换行符。");
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private void EnsureConnected()
        {
            if (_io == null || _io.IsClosed) throw new MailConnectionException("尚未连接到 IMAP 服务器。");
        }

        private void CloseInternal()
        {
            BufferedTransport io = _io;
            _io = null;
            if (io != null)
            {
                try { io.Dispose(); } catch { }
            }
        }

        // ---------------------------------------------------------------------
        // IMAP response tokenizer (handles literals and bracket atoms)
        // ---------------------------------------------------------------------

        private sealed class TokenReader
        {
            private readonly ImapClient _client;
            private readonly CancellationToken _ct;
            private string _line;
            private int _pos;

            public TokenReader(ImapClient client, string line, CancellationToken ct)
            {
                _client = client;
                _line = line ?? string.Empty;
                _ct = ct;
                _pos = 0;
            }

            public async Task<List<object>> ReadResponseAsync()
            {
                var tokens = new List<object>();
                while (true)
                {
                    SkipSpaces();
                    if (_pos >= _line.Length) break;
                    object value = await ParseValueAsync().ConfigureAwait(false);
                    tokens.Add(value);
                }
                return tokens;
            }

            private void SkipSpaces()
            {
                while (_pos < _line.Length && _line[_pos] == ' ') _pos++;
            }

            private async Task<object> ParseValueAsync()
            {
                SkipSpaces();
                if (_pos >= _line.Length) return string.Empty;
                char c = _line[_pos];

                if (c == '(')
                {
                    _pos++;
                    var list = new List<object>();
                    while (true)
                    {
                        SkipSpaces();
                        if (_pos >= _line.Length) break;
                        if (_line[_pos] == ')') { _pos++; break; }
                        list.Add(await ParseValueAsync().ConfigureAwait(false));
                    }
                    return list;
                }

                if (c == '"')
                {
                    _pos++;
                    var sb = new StringBuilder();
                    while (_pos < _line.Length)
                    {
                        char ch = _line[_pos++];
                        if (ch == '\\' && _pos < _line.Length) sb.Append(_line[_pos++]);
                        else if (ch == '"') break;
                        else sb.Append(ch);
                    }
                    return sb.ToString();
                }

                if (c == '{')
                {
                    int close = _line.IndexOf('}', _pos);
                    if (close > _pos && close == _line.Length - 1)
                    {
                        string spec = _line.Substring(_pos + 1, close - _pos - 1);
                        if (spec.EndsWith("+", StringComparison.Ordinal)) spec = spec.Substring(0, spec.Length - 1);
                        int count;
                        if (int.TryParse(spec, NumberStyles.None, CultureInfo.InvariantCulture, out count))
                        {
                            if (count < 0 || count > MaxLiteralSize)
                                throw new MailProtocolException("服务器返回的数据块过大。", null);
                            _pos = close + 1;
                            byte[] literal = await _client.ReadLiteralAsync(count, _ct).ConfigureAwait(false);
                            _line = await _client.ReadLineRawAsync(_ct).ConfigureAwait(false);
                            _pos = 0;
                            return literal;
                        }
                    }
                }

                // Atom. A bracketed section (e.g. BODY[HEADER.FIELDS (FROM SUBJECT DATE)]) belongs to the atom
                // even if it contains spaces or parentheses.
                int start = _pos;
                while (_pos < _line.Length)
                {
                    char ch = _line[_pos];
                    if (ch == ' ' || ch == '(' || ch == ')' || ch == '"') break;
                    if (ch == '[')
                    {
                        int end = _line.IndexOf(']', _pos + 1);
                        if (end < 0) { _pos = _line.Length; break; }
                        _pos = end + 1;
                        continue;
                    }
                    _pos++;
                }
                if (_pos == start)
                {
                    _pos++;
                    return _line.Substring(start, 1);
                }
                return _line.Substring(start, _pos - start);
            }
        }
    }
}
