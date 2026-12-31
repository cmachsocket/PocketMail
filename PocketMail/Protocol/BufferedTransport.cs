using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PocketMail.Protocol
{
    /// <summary>
    /// Buffered reader / direct writer on top of <see cref="IMailTransport"/>.
    /// Adds line reading (without CRLF), exact byte reading for IMAP literals and per-operation timeouts.
    /// </summary>
    public sealed class BufferedTransport : IDisposable
    {
        private const int BufferSize = 16384;
        private const int MaxLineLength = 1024 * 1024;
        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

        private readonly IMailTransport _transport;
        private readonly byte[] _buffer = new byte[BufferSize];
        private int _pos;
        private int _count;
        private bool _closed;

        public int TimeoutMs { get; set; }

        public bool IsClosed { get { return _closed; } }

        public IMailTransport Transport { get { return _transport; } }

        public BufferedTransport(IMailTransport transport)
        {
            if (transport == null) throw new ArgumentNullException("transport");
            _transport = transport;
            TimeoutMs = 60000;
        }

        /// <summary>Reads one line (terminated by LF or CRLF). The line terminator is not returned.</summary>
        public async Task<byte[]> ReadLineBytesAsync(CancellationToken ct)
        {
            using (var ms = new MemoryStream(128))
            {
                while (true)
                {
                    if (_pos < _count)
                    {
                        int idx = Array.IndexOf(_buffer, (byte)'\n', _pos, _count - _pos);
                        if (idx >= 0)
                        {
                            ms.Write(_buffer, _pos, idx - _pos);
                            _pos = idx + 1;
                            byte[] line = ms.ToArray();
                            int len = line.Length;
                            if (len > 0 && line[len - 1] == (byte)'\r') len--;
                            if (len == line.Length) return line;
                            byte[] trimmed = new byte[len];
                            Buffer.BlockCopy(line, 0, trimmed, 0, len);
                            return trimmed;
                        }
                        ms.Write(_buffer, _pos, _count - _pos);
                        _pos = _count;
                        if (ms.Length > MaxLineLength) throw new MailProtocolException("服务器响应行过长。", null);
                    }
                    await FillAsync(ct).ConfigureAwait(false);
                }
            }
        }

        /// <summary>Reads one line and maps every byte to the character with the same code (Latin-1).</summary>
        public async Task<string> ReadLineAsync(CancellationToken ct)
        {
            byte[] bytes = await ReadLineBytesAsync(ct).ConfigureAwait(false);
            return Latin1.GetString(bytes, 0, bytes.Length);
        }

        /// <summary>Reads exactly <paramref name="count"/> bytes (IMAP literals).</summary>
        public async Task<byte[]> ReadExactAsync(int count, CancellationToken ct)
        {
            if (count < 0) throw new ArgumentOutOfRangeException("count");
            byte[] result = new byte[count];
            int copied = 0;
            while (copied < count)
            {
                if (_pos >= _count) await FillAsync(ct).ConfigureAwait(false);
                int n = Math.Min(count - copied, _count - _pos);
                Buffer.BlockCopy(_buffer, _pos, result, copied, n);
                _pos += n;
                copied += n;
            }
            return result;
        }

        public Task WriteAsync(byte[] data, CancellationToken ct)
        {
            return WriteAsync(data, 0, data.Length, ct, TimeoutMs);
        }

        public async Task WriteAsync(byte[] data, int offset, int count, CancellationToken ct, int timeoutMs)
        {
            EnsureOpen();
            Task writeTask = _transport.WriteAsync(data, offset, count, ct);
            try
            {
                await WaitWithTimeoutAsync(writeTask, ct, timeoutMs).ConfigureAwait(false);
            }
            catch (MailException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _closed = true;
                throw new MailConnectionException("向服务器发送数据失败：" + ex.Message, ex);
            }
        }

        /// <summary>Writes a line terminated with CRLF. The line must not contain CR or LF.</summary>
        public async Task WriteLineAsync(string line, CancellationToken ct, int timeoutMs = -1)
        {
            EnsureOpen();
            if (line.IndexOf('\r') >= 0 || line.IndexOf('\n') >= 0)
                throw new ArgumentException("命令行不能包含换行符。", "line");
            byte[] bytes = Latin1.GetBytes(line + "\r\n");
            int timeout = timeoutMs > 0 ? timeoutMs : TimeoutMs;
            await WriteAsync(bytes, 0, bytes.Length, ct, timeout).ConfigureAwait(false);
        }

        /// <summary>Upgrades a plain connection to TLS (IMAP STARTTLS / SMTP STARTTLS).</summary>
        public async Task UpgradeToSslAsync(string host, CancellationToken ct)
        {
            EnsureOpen();
            if (_pos < _count)
                throw new MailProtocolException("在 TLS 协商之前收到了意外的数据。", null);
            try
            {
                await WaitWithTimeoutAsync(_transport.UpgradeToSslAsync(host, ct), ct, TimeoutMs).ConfigureAwait(false);
            }
            catch (MailException)
            {
                _closed = true;
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _closed = true;
                throw new MailConnectionException("TLS 加密协商失败：" + ex.Message, ex);
            }
            _pos = 0;
            _count = 0;
        }

        public void Close()
        {
            if (_closed) return;
            _closed = true;
            try { _transport.Close(); } catch { }
        }

        public void Dispose()
        {
            if (_closed)
            {
                try { _transport.Dispose(); } catch { }
                return;
            }
            _closed = true;
            try { _transport.Dispose(); } catch { }
        }

        private void EnsureOpen()
        {
            if (_closed) throw new MailConnectionException("连接已关闭。");
        }

        private async Task FillAsync(CancellationToken ct)
        {
            EnsureOpen();
            _pos = 0;
            _count = 0;

            Task<int> readTask;
            try
            {
                readTask = _transport.ReadAsync(_buffer, 0, _buffer.Length, ct);
            }
            catch (Exception ex)
            {
                _closed = true;
                if (ex is OperationCanceledException) throw;
                throw new MailConnectionException("读取服务器数据失败：" + ex.Message, ex);
            }

            int n;
            try
            {
                n = await WaitWithTimeoutAsync(readTask, ct, TimeoutMs).ConfigureAwait(false);
            }
            catch (MailException)
            {
                _closed = true;
                throw;
            }
            catch (OperationCanceledException)
            {
                _closed = true;
                throw;
            }
            catch (Exception ex)
            {
                _closed = true;
                throw new MailConnectionException("读取服务器数据失败：" + ex.Message, ex);
            }

            if (n <= 0)
            {
                _closed = true;
                throw new MailConnectionException("服务器已关闭连接。");
            }
            _count = n;
        }

        private async Task WaitWithTimeoutAsync(Task task, CancellationToken ct, int timeoutMs)
        {
            if (task.IsCompleted)
            {
                await task.ConfigureAwait(false);
                return;
            }
            int effective = timeoutMs > 0 ? timeoutMs : TimeoutMs;
            Task delay = Task.Delay(effective);
            Task finished = await Task.WhenAny(task, delay).ConfigureAwait(false);
            if (finished == task)
            {
                await task.ConfigureAwait(false);
                return;
            }
            Observe(task);
            Close();
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            throw new MailTimeoutException("网络操作超时（" + (effective / 1000) + " 秒）。");
        }

        private async Task<T> WaitWithTimeoutAsync<T>(Task<T> task, CancellationToken ct, int timeoutMs)
        {
            if (task.IsCompleted) return await task.ConfigureAwait(false);
            int effective = timeoutMs > 0 ? timeoutMs : TimeoutMs;
            Task delay = Task.Delay(effective);
            Task finished = await Task.WhenAny(task, delay).ConfigureAwait(false);
            if (finished == task) return await task.ConfigureAwait(false);
            Observe(task);
            Close();
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            throw new MailTimeoutException("网络操作超时（" + (effective / 1000) + " 秒）。");
        }

        private static void Observe(Task task)
        {
            task.ContinueWith(
                t => { var ignored = t.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }
}
