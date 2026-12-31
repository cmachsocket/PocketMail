using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PocketMail.Protocol
{
    public sealed class SmtpConnectionOptions
    {
        public string Host { get; set; }
        public int Port { get; set; }
        public MailSecurity Security { get; set; }
        public string UserName { get; set; }
        public string Password { get; set; }
        /// <summary>OAuth2 bearer token (XOAUTH2). When non-empty it is used instead of AUTH LOGIN/PLAIN.</summary>
        public string AccessToken { get; set; }
        public string ClientName { get; set; }

        public SmtpConnectionOptions()
        {
            ClientName = "PocketMail";
        }
    }

    /// <summary>
    /// Minimal SMTP submission client (RFC 5321 + RFC 4954 AUTH LOGIN / PLAIN + STARTTLS).
    /// One instance sends one message; the connection is always closed afterwards.
    /// </summary>
    public sealed class SmtpClient : IDisposable
    {
        private const int DefaultTimeoutMs = 60000;

        private sealed class SmtpResponse
        {
            public int Code;
            public List<string> Lines = new List<string>();

            public string Summary
            {
                get
                {
                    if (Lines.Count == 0) return string.Empty;
                    return Lines[Lines.Count - 1];
                }
            }
        }

        private readonly Func<IMailTransport> _factory;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private BufferedTransport _io;
        private readonly HashSet<string> _extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _authMechanisms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public SmtpClient(Func<IMailTransport> transportFactory)
        {
            if (transportFactory == null) throw new ArgumentNullException("transportFactory");
            _factory = transportFactory;
        }

        public bool IsConnected
        {
            get { return _io != null && !_io.IsClosed; }
        }

        /// <summary>Sends one message. Recipients are envelope addresses (no display names).</summary>
        public async Task SendAsync(SmtpConnectionOptions options, string fromAddress, IList<string> recipients, byte[] rawMessage, CancellationToken ct)
        {
            if (options == null) throw new ArgumentNullException("options");
            if (rawMessage == null) throw new ArgumentNullException("rawMessage");

            string from = ValidateEnvelopeAddress(fromAddress, "发件人");
            var rcpts = new List<string>();
            if (recipients != null)
            {
                for (int i = 0; i < recipients.Count; i++)
                {
                    string rcpt = ValidateEnvelopeAddress(recipients[i], "收件人");
                    if (!ContainsIgnoreCase(rcpts, rcpt)) rcpts.Add(rcpt);
                }
            }
            if (rcpts.Count == 0) throw new MailException("没有有效的收件人地址。");

            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await ConnectAsync(options, ct).ConfigureAwait(false);
                await AuthenticateAsync(options, ct).ConfigureAwait(false);

                SmtpResponse r = await CommandAsync("MAIL FROM:<" + from + ">", ct).ConfigureAwait(false);
                if (r.Code != 250) throw new MailProtocolException("发件人被服务器拒绝：" + r.Summary, r.Summary);

                for (int i = 0; i < rcpts.Count; i++)
                {
                    r = await CommandAsync("RCPT TO:<" + rcpts[i] + ">", ct).ConfigureAwait(false);
                    if (r.Code != 250 && r.Code != 251)
                    {
                        try { await CommandAsync("RSET", ct).ConfigureAwait(false); } catch { }
                        throw new MailProtocolException("收件人被服务器拒绝（" + rcpts[i] + "）：" + r.Summary, r.Summary);
                    }
                }

                r = await CommandAsync("DATA", ct).ConfigureAwait(false);
                if (r.Code != 354) throw new MailProtocolException("服务器拒绝开始发送邮件内容：" + r.Summary, r.Summary);

                byte[] payload = BuildDataPayload(rawMessage);
                int writeTimeout = Math.Max(DefaultTimeoutMs, 120000 + (int)Math.Min(480000L, payload.Length / 1024L * 100L));
                await _io.WriteAsync(payload, 0, payload.Length, ct, writeTimeout).ConfigureAwait(false);

                r = await ReadResponseAsync(ct).ConfigureAwait(false);
                if (r.Code != 250) throw new MailProtocolException("服务器拒绝接收邮件：" + r.Summary, r.Summary);

                try { await _io.WriteLineAsync("QUIT", ct).ConfigureAwait(false); } catch { }
            }
            finally
            {
                CloseInternal();
                _gate.Release();
            }
        }

        private async Task ConnectAsync(SmtpConnectionOptions options, CancellationToken ct)
        {
            CloseInternal();
            _extensions.Clear();
            _authMechanisms.Clear();

            IMailTransport transport = _factory();
            _io = new BufferedTransport(transport) { TimeoutMs = DefaultTimeoutMs };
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
                    throw new MailConnectionException("无法连接到 SMTP 服务器 " + options.Host + ":" + options.Port + "。", ex);
                }

                SmtpResponse greeting = await ReadResponseAsync(ct).ConfigureAwait(false);
                if (greeting.Code != 220)
                    throw new MailProtocolException("SMTP 服务器拒绝连接：" + greeting.Summary, greeting.Summary);

                await EhloAsync(options, ct).ConfigureAwait(false);

                if (options.Security == MailSecurity.StartTls)
                {
                    if (!_extensions.Contains("STARTTLS"))
                        throw new MailProtocolException("SMTP 服务器不支持 STARTTLS 加密，请改用 SSL/TLS 端口或检查服务器设置。", null);
                    SmtpResponse r = await CommandAsync("STARTTLS", ct).ConfigureAwait(false);
                    if (r.Code != 220) throw new MailProtocolException("STARTTLS 失败：" + r.Summary, r.Summary);
                    await _io.UpgradeToSslAsync(options.Host, ct).ConfigureAwait(false);
                    await EhloAsync(options, ct).ConfigureAwait(false);
                }
            }
            catch
            {
                CloseInternal();
                throw;
            }
        }

        private async Task EhloAsync(SmtpConnectionOptions options, CancellationToken ct)
        {
            string name = string.IsNullOrWhiteSpace(options.ClientName) ? "PocketMail" : options.ClientName.Trim();
            if (!TextUtil.IsPlainAscii(name) || name.IndexOf(' ') >= 0) name = "PocketMail";

            SmtpResponse r = await CommandAsync("EHLO " + name, ct).ConfigureAwait(false);
            if (r.Code != 250)
            {
                // Very old server: fall back to HELO (no extensions, no AUTH).
                r = await CommandAsync("HELO " + name, ct).ConfigureAwait(false);
                if (r.Code != 250) throw new MailProtocolException("SMTP 握手失败：" + r.Summary, r.Summary);
                _extensions.Clear();
                _authMechanisms.Clear();
                return;
            }

            _extensions.Clear();
            _authMechanisms.Clear();
            for (int i = 1; i < r.Lines.Count; i++)
            {
                string line = (r.Lines[i] ?? string.Empty).Trim();
                if (line.Length == 0) continue;
                int space = line.IndexOf(' ');
                string keyword = space > 0 ? line.Substring(0, space) : line;
                string rest = space > 0 ? line.Substring(space + 1).Trim() : string.Empty;
                _extensions.Add(keyword);
                if (keyword.Equals("AUTH", StringComparison.OrdinalIgnoreCase))
                {
                    string[] mechanisms = rest.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int k = 0; k < mechanisms.Length; k++) _authMechanisms.Add(mechanisms[k]);
                }
            }
        }

        private async Task AuthenticateAsync(SmtpConnectionOptions options, CancellationToken ct)
        {
            if (!string.IsNullOrEmpty(options.AccessToken))
            {
                if (!_authMechanisms.Contains("XOAUTH2"))
                    throw new MailAuthenticationException("SMTP 服务器不支持 XOAUTH2 授权登录，请检查服务器地址和端口。");
                await AuthXoauth2Async(options, ct).ConfigureAwait(false);
                return;
            }
            if (string.IsNullOrEmpty(options.UserName)) return;
            if (_authMechanisms.Count == 0)
                throw new MailAuthenticationException("SMTP 服务器没有提供 AUTH 认证，无法登录。请检查服务器地址和端口。");

            if (_authMechanisms.Contains("LOGIN")) await AuthLoginAsync(options, ct).ConfigureAwait(false);
            else if (_authMechanisms.Contains("PLAIN")) await AuthPlainAsync(options, ct).ConfigureAwait(false);
            else await AuthLoginAsync(options, ct).ConfigureAwait(false);
        }

        private async Task AuthXoauth2Async(SmtpConnectionOptions options, CancellationToken ct)
        {
            string initial = OAuth2.BuildXoauth2InitialResponse(options.UserName ?? string.Empty, options.AccessToken);
            SmtpResponse r = await CommandAsync("AUTH XOAUTH2 " + initial, ct).ConfigureAwait(false);
            if (r.Code == 235 || r.Code == 503) return;
            if (r.Code == 334)
            {
                // Error challenge from the server: reply with an empty line and read the final failure.
                r = await CommandAsync(string.Empty, ct).ConfigureAwait(false);
                if (r.Code == 235 || r.Code == 503) return;
            }
            throw new MailAuthenticationException("SMTP 登录失败：" + r.Summary);
        }

        private async Task AuthLoginAsync(SmtpConnectionOptions options, CancellationToken ct)
        {
            SmtpResponse r = await CommandAsync("AUTH LOGIN", ct).ConfigureAwait(false);
            if (r.Code == 503 || r.Code == 235) return; // already authenticated
            if (r.Code == 334)
            {
                r = await CommandAsync(Convert.ToBase64String(Encoding.UTF8.GetBytes(options.UserName ?? string.Empty)), ct).ConfigureAwait(false);
                if (r.Code == 334)
                    r = await CommandAsync(Convert.ToBase64String(Encoding.UTF8.GetBytes(options.Password ?? string.Empty)), ct).ConfigureAwait(false);
                if (r.Code == 235 || r.Code == 503) return;
                throw new MailAuthenticationException("SMTP 登录失败：" + r.Summary);
            }
            if (r.Code == 504 || r.Code == 500)
            {
                // Mechanism not recognized although advertised; try PLAIN as a fallback.
                await AuthPlainAsync(options, ct).ConfigureAwait(false);
                return;
            }
            throw new MailAuthenticationException("SMTP 登录失败：" + r.Summary);
        }

        private async Task AuthPlainAsync(SmtpConnectionOptions options, CancellationToken ct)
        {
            string token = Convert.ToBase64String(Encoding.UTF8.GetBytes("\0" + (options.UserName ?? string.Empty) + "\0" + (options.Password ?? string.Empty)));
            SmtpResponse r = await CommandAsync("AUTH PLAIN " + token, ct).ConfigureAwait(false);
            if (r.Code == 334)
                r = await CommandAsync(token, ct).ConfigureAwait(false);
            if (r.Code == 235 || r.Code == 503) return;
            throw new MailAuthenticationException("SMTP 登录失败：" + r.Summary);
        }

        private async Task<SmtpResponse> CommandAsync(string command, CancellationToken ct)
        {
            if (command.IndexOf('\r') >= 0 || command.IndexOf('\n') >= 0)
                throw new MailException("SMTP 命令包含非法字符。");
            await _io.WriteLineAsync(command, ct).ConfigureAwait(false);
            return await ReadResponseAsync(ct).ConfigureAwait(false);
        }

        private async Task<SmtpResponse> ReadResponseAsync(CancellationToken ct)
        {
            var response = new SmtpResponse();
            while (true)
            {
                string line = await _io.ReadLineAsync(ct).ConfigureAwait(false);
                if (line.Length < 3)
                    throw new MailProtocolException("无效的 SMTP 响应：" + line, line);
                int code;
                if (!int.TryParse(line.Substring(0, 3), out code))
                    throw new MailProtocolException("无效的 SMTP 响应：" + line, line);
                string text = line.Length > 4 ? line.Substring(4) : string.Empty;
                response.Code = code;
                response.Lines.Add(text);
                bool more = line.Length > 3 && line[3] == '-';
                if (!more) break;
                if (response.Lines.Count > 200)
                    throw new MailProtocolException("SMTP 响应过长。", null);
            }
            return response;
        }

        private static string ValidateEnvelopeAddress(string address, string label)
        {
            string value = (address ?? string.Empty).Trim();
            if (value.StartsWith("<", StringComparison.Ordinal) && value.EndsWith(">", StringComparison.Ordinal) && value.Length >= 2)
                value = value.Substring(1, value.Length - 2).Trim();
            if (value.IndexOfAny(new[] { '\r', '\n', '<', '>' }) >= 0 || !TextUtil.IsValidEmailAddress(value))
                throw new MailException(label + "地址无效：" + address);
            if (!TextUtil.IsAscii(value))
                throw new MailException(label + "地址包含非 ASCII 字符，当前版本暂不支持：" + address);
            return value;
        }

        private static bool ContainsIgnoreCase(List<string> list, string value)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>Applies SMTP dot-stuffing and appends the CRLF.CRLF terminator.</summary>
        private static byte[] BuildDataPayload(byte[] raw)
        {
            using (var ms = new MemoryStream(raw.Length + 2048))
            {
                bool atLineStart = true;
                for (int i = 0; i < raw.Length; i++)
                {
                    byte b = raw[i];
                    if (atLineStart && b == (byte)'.') ms.WriteByte((byte)'.');
                    ms.WriteByte(b);
                    if (b == (byte)'\n') atLineStart = true;
                    else if (b != (byte)'\r') atLineStart = false;
                }
                if (raw.Length == 0 || raw[raw.Length - 1] != (byte)'\n')
                {
                    ms.WriteByte((byte)'\r');
                    ms.WriteByte((byte)'\n');
                }
                ms.WriteByte((byte)'.');
                ms.WriteByte((byte)'\r');
                ms.WriteByte((byte)'\n');
                return ms.ToArray();
            }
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

        public void Dispose()
        {
            CloseInternal();
        }
    }
}
