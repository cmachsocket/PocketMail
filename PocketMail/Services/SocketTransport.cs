using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Protocol;
using Windows.Networking;
using Windows.Networking.Sockets;

namespace PocketMail.Services
{
    /// <summary>
    /// UWP implementation of <see cref="IMailTransport"/> on top of Windows.Networking.Sockets.StreamSocket.
    /// Supports implicit TLS (SocketProtectionLevel.Tls12) and STARTTLS via UpgradeToSslAsync.
    /// </summary>
    public sealed class SocketTransport : IMailTransport
    {
        private const int ConnectTimeoutMs = 30000;
        private const int UpgradeTimeoutMs = 30000;

        private StreamSocket _socket;
        private Stream _input;
        private Stream _output;
        private bool _closed;
        private bool _secured;

        public bool IsSecure { get { return _secured; } }

        public async Task ConnectAsync(string host, int port, bool useSsl, CancellationToken ct)
        {
            Close();
            if (string.IsNullOrWhiteSpace(host)) throw new MailConnectionException("服务器地址不能为空。");
            host = host.Trim();

            var socket = new StreamSocket();
            try
            {
                SocketProtectionLevel level = useSsl ? SocketProtectionLevel.Tls12 : SocketProtectionLevel.PlainSocket;
                Task connectTask = socket.ConnectAsync(new HostName(host), port.ToString(CultureInfo.InvariantCulture), level).AsTask();
                Task finished = await Task.WhenAny(connectTask, Task.Delay(ConnectTimeoutMs, ct)).ConfigureAwait(false);
                if (finished != connectTask)
                {
                    Observe(connectTask);
                    try { socket.Dispose(); } catch { }
                    if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                    throw new MailTimeoutException("连接 " + host + ":" + port + " 超时。");
                }
                await connectTask.ConfigureAwait(false);

                _socket = socket;
                _input = socket.InputStream.AsStreamForRead();
                _output = socket.OutputStream.AsStreamForWrite();
                _secured = useSsl;
                _closed = false;
            }
            catch (MailException)
            {
                try { socket.Dispose(); } catch { }
                throw;
            }
            catch (OperationCanceledException)
            {
                try { socket.Dispose(); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                try { socket.Dispose(); } catch { }
                throw new MailConnectionException("无法连接到 " + host + ":" + port + "，请检查网络和服务器地址。", ex);
            }
        }

        public async Task UpgradeToSslAsync(string host, CancellationToken ct)
        {
            StreamSocket socket = _socket;
            if (socket == null || _closed) throw new ObjectDisposedException("SocketTransport");
            try
            {
                Task upgradeTask = socket.UpgradeToSslAsync(SocketProtectionLevel.Tls12, new HostName(host)).AsTask();
                Task finished = await Task.WhenAny(upgradeTask, Task.Delay(UpgradeTimeoutMs, ct)).ConfigureAwait(false);
                if (finished != upgradeTask)
                {
                    Observe(upgradeTask);
                    Close();
                    if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                    throw new MailTimeoutException("与服务器进行 TLS 协商超时。");
                }
                await upgradeTask.ConfigureAwait(false);
            }
            catch (MailException)
            {
                Close();
                throw;
            }
            catch (OperationCanceledException)
            {
                Close();
                throw;
            }
            catch (Exception ex)
            {
                Close();
                throw new MailConnectionException("TLS 加密协商失败：服务器证书或加密设置不受支持。", ex);
            }

            _input = socket.InputStream.AsStreamForRead();
            _output = socket.OutputStream.AsStreamForWrite();
            _secured = true;
        }

        public Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            Stream input = _input;
            if (input == null || _closed) throw new ObjectDisposedException("SocketTransport");
            return input.ReadAsync(buffer, offset, count, ct);
        }

        public async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            Stream output = _output;
            if (output == null || _closed) throw new ObjectDisposedException("SocketTransport");
            await output.WriteAsync(buffer, offset, count, ct).ConfigureAwait(false);
            await output.FlushAsync(ct).ConfigureAwait(false);
        }

        public void Close()
        {
            if (_closed && _socket == null) return;
            _closed = true;
            _input = null;
            _output = null;
            StreamSocket socket = _socket;
            _socket = null;
            if (socket != null)
            {
                try { socket.Dispose(); } catch { }
            }
        }

        public void Dispose()
        {
            Close();
        }

        private static void Observe(Task task)
        {
            task.ContinueWith(
                delegate(Task t) { var ignored = t.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }
}
