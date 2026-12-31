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

namespace PocketMail.Tests
{
    /// <summary>Small in-memory SMTP submission server used by the SMTP / MailSession tests.</summary>
    public sealed class FakeSmtpServer : IDisposable
    {
        public sealed class ServerOptions
        {
            public bool EnableStartTls;
            public bool EnableSsl;
            public bool RequireAuth = true;
            public string AuthMechanisms = "LOGIN PLAIN";
            public string User = "user@example.com";
            public string Password = "password123";
            /// <summary>When non-empty the server accepts AUTH XOAUTH2 with this bearer token (for the configured User).</summary>
            public string AccessToken;
            public string RejectRecipient;
            public int DataResponseCode = 250;
        }

        public sealed class ReceivedMail
        {
            public string MailFrom;
            public readonly List<string> Recipients = new List<string>();
            public string Raw;
            public string AuthUser;
            public bool AuthLoginMechanism;
            public bool AuthXoauth2Mechanism;
            public bool UsedStartTls;
        }

        private sealed class Connection
        {
            public Stream Stream;
            public bool IsTls;
            public bool Authenticated;
            public bool AuthLoginMechanism;
            public bool AuthXoauth2Mechanism;
            public string AuthUser;
            public string MailFrom;
            public readonly List<string> Recipients = new List<string>();
            public bool CloseAfter;
        }

        private readonly ServerOptions _options;
        private TcpListener _listener;
        private readonly List<TcpClient> _clients = new List<TcpClient>();
        private volatile bool _disposed;
        private Task _acceptTask;

        public int Port { get; private set; }
        public int Connections;
        public int AuthCount;
        public readonly List<ReceivedMail> Received = new List<ReceivedMail>();
        public readonly ManualResetEventSlim ReceivedEvent = new ManualResetEventSlim(false);

        public ServerOptions Options { get { return _options; } }

        public FakeSmtpServer(ServerOptions options)
        {
            _options = options ?? new ServerOptions();
        }

        public FakeSmtpServer Start()
        {
            return Start(0);
        }

        /// <summary>Starts listening on the given loopback port (0 = pick a free port).</summary>
        public FakeSmtpServer Start(int port)
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptTask = Task.Run((Func<Task>)AcceptLoopAsync);
            return this;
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
                await WriteAsync(conn, "220 fake.smtp.local ESMTP FakeSmtpServer\r\n").ConfigureAwait(false);

                while (!_disposed)
                {
                    string line = await NetUtil.ReadLineStringAsync(conn.Stream).ConfigureAwait(false);
                    if (line == null) break;
                    await ProcessAsync(conn, line).ConfigureAwait(false);
                    if (conn.CloseAfter) break;
                }
            }
            catch
            {
                // expected when tests close sockets
            }
            finally
            {
                try { client.Close(); } catch { }
            }
        }

        private async Task ProcessAsync(Connection conn, string line)
        {
            string upper = line.ToUpperInvariant();

            if (upper.StartsWith("EHLO", StringComparison.Ordinal))
            {
                await WriteEhloAsync(conn).ConfigureAwait(false);
                return;
            }
            if (upper.StartsWith("HELO", StringComparison.Ordinal))
            {
                await WriteAsync(conn, "250 fake.smtp.local\r\n").ConfigureAwait(false);
                return;
            }
            if (upper == "STARTTLS")
            {
                if (conn.IsTls || !_options.EnableStartTls)
                {
                    await WriteAsync(conn, "454 4.7.0 TLS not available\r\n").ConfigureAwait(false);
                    return;
                }
                await WriteAsync(conn, "220 2.0.0 Ready to start TLS\r\n").ConfigureAwait(false);
                var ssl = new SslStream(conn.Stream, false);
                await ssl.AuthenticateAsServerAsync(TestCertificate.Cert, false, SslProtocols.Tls12 | SslProtocols.Tls13, false).ConfigureAwait(false);
                conn.Stream = ssl;
                conn.IsTls = true;
                return;
            }
            if (upper.StartsWith("AUTH XOAUTH2", StringComparison.Ordinal))
            {
                if (_options.AuthMechanisms.IndexOf("XOAUTH2", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    await WriteAsync(conn, "504 5.5.4 Unrecognized authentication type\r\n").ConfigureAwait(false);
                    return;
                }
                string token = line.Length > "AUTH XOAUTH2".Length ? line.Substring("AUTH XOAUTH2".Length).Trim() : string.Empty;
                if (token.Length == 0)
                {
                    await WriteAsync(conn, "334 \r\n").ConfigureAwait(false);
                    token = (await NetUtil.ReadLineStringAsync(conn.Stream).ConfigureAwait(false) ?? string.Empty).Trim();
                }
                string decoded;
                try { decoded = DecodeBase64(token); }
                catch { decoded = string.Empty; }
                string expected = "user=" + _options.User + "\u0001auth=Bearer " + _options.AccessToken + "\u0001\u0001";
                if (!string.IsNullOrEmpty(_options.AccessToken) && decoded == expected)
                {
                    conn.Authenticated = true;
                    conn.AuthUser = _options.User;
                    conn.AuthLoginMechanism = false;
                    conn.AuthXoauth2Mechanism = true;
                    Interlocked.Increment(ref AuthCount);
                    await WriteAsync(conn, "235 2.7.0 Authentication successful\r\n").ConfigureAwait(false);
                }
                else
                {
                    await WriteAsync(conn, "334 eyJzdGF0dXMiOiI0MDEifQ==\r\n").ConfigureAwait(false);
                    await NetUtil.ReadLineStringAsync(conn.Stream).ConfigureAwait(false);
                    await WriteAsync(conn, "535 5.7.8 Authentication credentials invalid\r\n").ConfigureAwait(false);
                }
                return;
            }
            if (upper.StartsWith("AUTH LOGIN", StringComparison.Ordinal))
            {
                if (_options.AuthMechanisms.IndexOf("LOGIN", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    await WriteAsync(conn, "504 5.5.4 Unrecognized authentication type\r\n").ConfigureAwait(false);
                    return;
                }
                await WriteAsync(conn, "334 VXNlcm5hbWU6\r\n").ConfigureAwait(false);
                string userLine = await NetUtil.ReadLineStringAsync(conn.Stream).ConfigureAwait(false);
                if (userLine == null) return;
                await WriteAsync(conn, "334 UGFzc3dvcmQ6\r\n").ConfigureAwait(false);
                string passLine = await NetUtil.ReadLineStringAsync(conn.Stream).ConfigureAwait(false);
                if (passLine == null) return;
                string user = DecodeBase64(userLine.Trim());
                string pass = DecodeBase64(passLine.Trim());
                await FinishAuthAsync(conn, user, pass, true).ConfigureAwait(false);
                return;
            }
            if (upper.StartsWith("AUTH PLAIN", StringComparison.Ordinal))
            {
                if (_options.AuthMechanisms.IndexOf("PLAIN", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    await WriteAsync(conn, "504 5.5.4 Unrecognized authentication type\r\n").ConfigureAwait(false);
                    return;
                }
                string token = line.Length > 10 ? line.Substring(10).Trim() : string.Empty;
                if (token.Length == 0)
                {
                    await WriteAsync(conn, "334 \r\n").ConfigureAwait(false);
                    token = (await NetUtil.ReadLineStringAsync(conn.Stream).ConfigureAwait(false) ?? string.Empty).Trim();
                }
                string decoded = DecodeBase64(token);
                string[] parts = decoded.Split('\0');
                string user = parts.Length >= 2 ? parts[1] : string.Empty;
                string pass = parts.Length >= 3 ? parts[2] : string.Empty;
                await FinishAuthAsync(conn, user, pass, false).ConfigureAwait(false);
                return;
            }
            if (upper.StartsWith("MAIL FROM:", StringComparison.Ordinal))
            {
                if (_options.RequireAuth && !conn.Authenticated)
                {
                    await WriteAsync(conn, "530 5.7.0 Authentication required\r\n").ConfigureAwait(false);
                    return;
                }
                Match m = Regex.Match(line, @"^MAIL FROM:<([^>]*)>", RegexOptions.IgnoreCase);
                conn.MailFrom = m.Success ? m.Groups[1].Value : string.Empty;
                conn.Recipients.Clear();
                await WriteAsync(conn, "250 2.1.0 Sender OK\r\n").ConfigureAwait(false);
                return;
            }
            if (upper.StartsWith("RCPT TO:", StringComparison.Ordinal))
            {
                Match m = Regex.Match(line, @"^RCPT TO:<([^>]*)>", RegexOptions.IgnoreCase);
                string rcpt = m.Success ? m.Groups[1].Value : string.Empty;
                if (!string.IsNullOrEmpty(_options.RejectRecipient) &&
                    string.Equals(rcpt, _options.RejectRecipient, StringComparison.OrdinalIgnoreCase))
                {
                    await WriteAsync(conn, "550 5.1.1 User unknown\r\n").ConfigureAwait(false);
                    return;
                }
                conn.Recipients.Add(rcpt);
                await WriteAsync(conn, "250 2.1.5 Recipient OK\r\n").ConfigureAwait(false);
                return;
            }
            if (upper == "DATA")
            {
                if (conn.Recipients.Count == 0)
                {
                    await WriteAsync(conn, "503 5.5.1 Need RCPT first\r\n").ConfigureAwait(false);
                    return;
                }
                await WriteAsync(conn, "354 End data with <CR><LF>.<CR><LF>\r\n").ConfigureAwait(false);
                byte[] raw = await ReadDataAsync(conn.Stream).ConfigureAwait(false);
                if (raw == null) return;
                if (_options.DataResponseCode == 250)
                {
                    var mail = new ReceivedMail
                    {
                        MailFrom = conn.MailFrom,
                        AuthUser = conn.AuthUser,
                        AuthLoginMechanism = conn.AuthLoginMechanism,
                        AuthXoauth2Mechanism = conn.AuthXoauth2Mechanism,
                        UsedStartTls = conn.IsTls && _options.EnableStartTls
                    };
                    mail.Recipients.AddRange(conn.Recipients);
                    mail.Raw = Encoding.GetEncoding(28591).GetString(raw);
                    lock (Received)
                    {
                        Received.Add(mail);
                        ReceivedEvent.Set();
                    }
                    conn.MailFrom = null;
                    conn.Recipients.Clear();
                    await WriteAsync(conn, "250 2.0.0 Message accepted for delivery\r\n").ConfigureAwait(false);
                }
                else
                {
                    await WriteAsync(conn, _options.DataResponseCode.ToString(CultureInfo.InvariantCulture) + " 5.0.0 Message rejected\r\n").ConfigureAwait(false);
                }
                return;
            }
            if (upper == "RSET")
            {
                conn.MailFrom = null;
                conn.Recipients.Clear();
                await WriteAsync(conn, "250 2.0.0 OK\r\n").ConfigureAwait(false);
                return;
            }
            if (upper == "NOOP")
            {
                await WriteAsync(conn, "250 2.0.0 OK\r\n").ConfigureAwait(false);
                return;
            }
            if (upper == "QUIT")
            {
                await WriteAsync(conn, "221 2.0.0 Bye\r\n").ConfigureAwait(false);
                conn.CloseAfter = true;
                return;
            }
            await WriteAsync(conn, "500 5.5.1 Command not recognized\r\n").ConfigureAwait(false);
        }

        private async Task FinishAuthAsync(Connection conn, string user, string pass, bool loginMechanism)
        {
            if (user == _options.User && pass == _options.Password)
            {
                conn.Authenticated = true;
                conn.AuthUser = user;
                conn.AuthLoginMechanism = loginMechanism;
                Interlocked.Increment(ref AuthCount);
                await WriteAsync(conn, "235 2.7.0 Authentication successful\r\n").ConfigureAwait(false);
            }
            else
            {
                await WriteAsync(conn, "535 5.7.8 Authentication credentials invalid\r\n").ConfigureAwait(false);
            }
        }

        private async Task WriteEhloAsync(Connection conn)
        {
            var lines = new List<string>();
            lines.Add("fake.smtp.local greets you");
            lines.Add("SIZE 52428800");
            lines.Add("8BITMIME");
            if (_options.EnableStartTls && !conn.IsTls) lines.Add("STARTTLS");
            if (!string.IsNullOrEmpty(_options.AuthMechanisms)) lines.Add("AUTH " + _options.AuthMechanisms);
            var sb = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                sb.Append(i == lines.Count - 1 ? "250 " : "250-").Append(lines[i]).Append("\r\n");
            }
            await WriteAsync(conn, sb.ToString()).ConfigureAwait(false);
        }

        private static async Task<byte[]> ReadDataAsync(Stream stream)
        {
            using (var data = new MemoryStream())
            {
                while (true)
                {
                    byte[] line = await NetUtil.ReadLineBytesAsync(stream).ConfigureAwait(false);
                    if (line == null) return null;
                    if (line.Length == 1 && line[0] == (byte)'.') break;
                    if (line.Length > 0 && line[0] == (byte)'.')
                        data.Write(line, 1, line.Length - 1); // undo dot-stuffing
                    else
                        data.Write(line, 0, line.Length);
                    data.WriteByte((byte)'\r');
                    data.WriteByte((byte)'\n');
                }
                return data.ToArray();
            }
        }

        private static string DecodeBase64(string value)
        {
            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(value));
            }
            catch
            {
                return string.Empty;
            }
        }

        private static async Task WriteAsync(Connection conn, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            await conn.Stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            await conn.Stream.FlushAsync().ConfigureAwait(false);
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
            ReceivedEvent.Dispose();
        }
    }
}
