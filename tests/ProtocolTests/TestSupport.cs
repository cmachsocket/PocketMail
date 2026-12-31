using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Protocol;

namespace PocketMail.Tests
{
    /// <summary>Very small assertion / test runner helper (no external test framework needed).</summary>
    public static class Check
    {
        public static int Passed;
        public static int Failed;
        public static readonly List<string> Failures = new List<string>();

        public static void True(bool condition, string message)
        {
            if (condition)
            {
                Passed++;
                return;
            }
            Failed++;
            Failures.Add(message);
            Console.WriteLine("    [FAIL] " + message);
            Console.Out.Flush();
        }

        public static void Equal<T>(T expected, T actual, string message)
        {
            bool ok = EqualityComparer<T>.Default.Equals(expected, actual);
            True(ok, ok ? message : message + " (expected: " + Format(expected) + ", actual: " + Format(actual) + ")");
        }

        public static void Contains(string needle, string haystack, string message)
        {
            bool ok = haystack != null && haystack.IndexOf(needle, StringComparison.Ordinal) >= 0;
            True(ok, ok ? message : message + " (missing '" + needle + "' in: " + Format(haystack) + ")");
        }

        public static void NotNull(object value, string message)
        {
            True(value != null, message);
        }

        public static async Task ThrowsAsync<TException>(Func<Task> action, string message) where TException : Exception
        {
            try
            {
                await action().ConfigureAwait(false);
                True(false, message + " (no exception was thrown, expected " + typeof(TException).Name + ")");
            }
            catch (TException)
            {
                True(true, message);
            }
            catch (Exception ex)
            {
                True(false, message + " (expected " + typeof(TException).Name + ", got " + ex.GetType().Name + ": " + ex.Message + ")");
            }
        }

        private static string Format(object value)
        {
            if (value == null) return "<null>";
            string s = value.ToString();
            if (s.Length > 300) s = s.Substring(0, 300) + "...";
            return s.Replace("\r", "\\r").Replace("\n", "\\n");
        }
    }

    public static class TestRng
    {
        public static byte[] Bytes(int count, int seed)
        {
            var random = new Random(seed);
            byte[] data = new byte[count];
            random.NextBytes(data);
            return data;
        }
    }

    public static class TestCertificate
    {
        private static X509Certificate2 _certificate;
        private static readonly object Sync = new object();

        public static X509Certificate2 Cert
        {
            get
            {
                lock (Sync)
                {
                    if (_certificate == null) _certificate = Create();
                    return _certificate;
                }
            }
        }

        private static X509Certificate2 Create()
        {
            using (RSA rsa = RSA.Create(2048))
            {
                var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var san = new SubjectAlternativeNameBuilder();
                san.AddDnsName("localhost");
                san.AddIpAddress(IPAddress.Loopback);
                request.CertificateExtensions.Add(san.Build());
                using (X509Certificate2 cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30)))
                {
                    byte[] pfx = cert.Export(X509ContentType.Pfx, "pocketmail");
                    return X509CertificateLoader.LoadPkcs12(pfx, "pocketmail", X509KeyStorageFlags.Exportable);
                }
            }
        }
    }

    /// <summary>TcpClient / SslStream implementation of IMailTransport for the desktop test harness.</summary>
    public sealed class TcpTransport : IMailTransport
    {
        private TcpClient _client;
        private Stream _stream;

        public bool IsSecure { get; private set; }

        public async Task ConnectAsync(string host, int port, bool useSsl, CancellationToken ct)
        {
            _client = new TcpClient();
            await _client.ConnectAsync(host, port, ct).ConfigureAwait(false);
            _stream = _client.GetStream();
            if (useSsl) await UpgradeToSslAsync(host, ct).ConfigureAwait(false);
        }

        public async Task UpgradeToSslAsync(string host, CancellationToken ct)
        {
            var ssl = new SslStream(_stream, false, delegate { return true; });
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, ct).ConfigureAwait(false);
            _stream = ssl;
            IsSecure = true;
        }

        public Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            Stream stream = _stream;
            if (stream == null) throw new ObjectDisposedException("TcpTransport");
            return stream.ReadAsync(buffer, offset, count, ct);
        }

        public async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            Stream stream = _stream;
            if (stream == null) throw new ObjectDisposedException("TcpTransport");
            await stream.WriteAsync(buffer, offset, count, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        public void Close()
        {
            TcpClient client = _client;
            _client = null;
            _stream = null;
            if (client != null)
            {
                try { client.Close(); } catch { }
            }
        }

        public void Dispose()
        {
            Close();
        }
    }

    /// <summary>Byte-stream helpers for the fake servers (line reading never over-reads the socket).</summary>
    public static class NetUtil
    {
        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

        public static async Task<byte[]> ReadLineBytesAsync(Stream stream)
        {
            using (var ms = new MemoryStream(64))
            {
                byte[] one = new byte[1];
                while (true)
                {
                    int n = await stream.ReadAsync(one, 0, 1).ConfigureAwait(false);
                    if (n <= 0) return ms.Length == 0 ? null : ms.ToArray();
                    if (one[0] == (byte)'\n')
                    {
                        byte[] line = ms.ToArray();
                        if (line.Length > 0 && line[line.Length - 1] == (byte)'\r')
                        {
                            byte[] trimmed = new byte[line.Length - 1];
                            Buffer.BlockCopy(line, 0, trimmed, 0, trimmed.Length);
                            return trimmed;
                        }
                        return line;
                    }
                    ms.WriteByte(one[0]);
                }
            }
        }

        public static async Task<string> ReadLineStringAsync(Stream stream)
        {
            byte[] line = await ReadLineBytesAsync(stream).ConfigureAwait(false);
            if (line == null) return null;
            return Latin1.GetString(line);
        }

        public static async Task<byte[]> ReadExactAsync(Stream stream, int count)
        {
            byte[] result = new byte[count];
            int read = 0;
            while (read < count)
            {
                int n = await stream.ReadAsync(result, read, count - read).ConfigureAwait(false);
                if (n <= 0) throw new EndOfStreamException("connection closed while reading literal");
                read += n;
            }
            return result;
        }

        public static byte[] Latin1Bytes(string text)
        {
            return Latin1.GetBytes(text);
        }
    }

    public static class TestMessages
    {
        /// <summary>Builds a simple, 7-bit clean UTF-8 text/plain message with properly encoded headers.</summary>
        public static byte[] Simple(string fromName, string fromEmail, string subject, string body, DateTimeOffset date)
        {
            var sb = new StringBuilder();
            string fromHeader = fromEmail;
            if (!string.IsNullOrEmpty(fromName))
            {
                fromHeader = TextUtil.IsPlainAscii(fromName)
                    ? "\"" + fromName + "\" <" + fromEmail + ">"
                    : TextUtil.EncodeHeaderText(fromName) + " <" + fromEmail + ">";
            }
            sb.Append("From: ").Append(fromHeader).Append("\r\n");
            sb.Append("To: user@example.com\r\n");
            sb.Append("Subject: ").Append(TextUtil.EncodeHeaderText(subject)).Append("\r\n");
            sb.Append("Date: ").Append(TextUtil.FormatRfc2822Date(date)).Append("\r\n");
            sb.Append("MIME-Version: 1.0\r\n");
            sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
            sb.Append("Content-Transfer-Encoding: base64\r\n");
            sb.Append("\r\n");
            string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(body));
            for (int i = 0; i < b64.Length; i += 76) sb.Append(b64, i, Math.Min(76, b64.Length - i)).Append("\r\n");
            return Encoding.ASCII.GetBytes(sb.ToString());
        }

        public static string Latin1(byte[] data)
        {
            return Encoding.GetEncoding(28591).GetString(data);
        }

        public static byte[] Ascii(string text)
        {
            return Encoding.ASCII.GetBytes(text);
        }
    }
}
