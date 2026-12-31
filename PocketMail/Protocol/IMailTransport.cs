using System;
using System.Threading;
using System.Threading.Tasks;

namespace PocketMail.Protocol
{
    /// <summary>
    /// Minimal byte-stream abstraction used by <see cref="ImapClient"/> and <see cref="SmtpClient"/>.
    /// The UWP app implements it with Windows.Networking.Sockets.StreamSocket;
    /// the desktop test harness implements it with TcpClient/SslStream.
    /// </summary>
    public interface IMailTransport : IDisposable
    {
        bool IsSecure { get; }

        Task ConnectAsync(string host, int port, bool useSsl, CancellationToken ct);

        Task UpgradeToSslAsync(string host, CancellationToken ct);

        Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct);

        Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct);

        void Close();
    }
}
