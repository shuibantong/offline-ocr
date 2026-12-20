using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OfflineOcr.Transfer
{
    internal enum FrameType : byte
    {
        Hello = 1,
        HelloAck = 2,
        Ping = 3,
        Pong = 4,
        Text = 5,
        FileBegin = 6,
        FileChunk = 7,
        FileEnd = 8,
        Ack = 9,
        Bye = 10,
        Cancel = 11
    }

    internal sealed class Frame
    {
        public FrameType Type;
        public byte[] Payload;

        public JObject Json()
        {
            if (Payload == null || Payload.Length == 0) return new JObject();
            return JObject.Parse(Encoding.UTF8.GetString(Payload));
        }

        public static byte[] JsonBytes(object o)
        {
            return Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(o));
        }
    }

    internal static class Fmt
    {
        public static string Size(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("F1") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("F2") + " MB";
            return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("F2") + " GB";
        }
    }

    /// <summary>
    /// 分帧 TCP 通道：帧 = [4字节大端长度][1字节类型][负载]。
    /// 写出统一走单一写线程（写帧串行化），保证帧头/负载不会被并发写打断。
    /// </summary>
    internal sealed class FramedSocket : IDisposable
    {
        private readonly TcpClient _client;
        private readonly NetworkStream _stream;
        private readonly BlockingCollection<Frame> _outbox = new BlockingCollection<Frame>();
        private readonly Task _writer;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private long _lastInboundTicks = DateTime.UtcNow.Ticks;

        public event Action<Frame> FrameReceived;
        public event Action<string> Closed;

        public FramedSocket(TcpClient client)
        {
            _client = client;
            _client.NoDelay = true;
            _stream = client.GetStream();
            _writer = Task.Run(WriteLoop);
        }

        public bool Connected
        {
            get { return _client != null && _client.Connected && !_cts.IsCancellationRequested; }
        }

        public TimeSpan SinceLastInbound
        {
            get { return TimeSpan.FromTicks(DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastInboundTicks)); }
        }

        public void Send(FrameType type, byte[] payload)
        {
            if (_cts.IsCancellationRequested) return;
            try { _outbox.Add(new Frame { Type = type, Payload = payload }); }
            catch { }
        }

        public void SendJson(FrameType type, object obj)
        {
            Send(type, Frame.JsonBytes(obj));
        }

        private async Task WriteLoop()
        {
            try
            {
                foreach (var f in _outbox.GetConsumingEnumerable(_cts.Token))
                {
                    int len = 1 + (f.Payload == null ? 0 : f.Payload.Length);
                    byte[] head = new byte[5];
                    head[0] = (byte)(len >> 24);
                    head[1] = (byte)(len >> 16);
                    head[2] = (byte)(len >> 8);
                    head[3] = (byte)len;
                    head[4] = (byte)f.Type;
                    await _stream.WriteAsync(head, 0, head.Length).ConfigureAwait(false);
                    if (f.Payload != null && f.Payload.Length > 0)
                        await _stream.WriteAsync(f.Payload, 0, f.Payload.Length).ConfigureAwait(false);
                    await _stream.FlushAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                RaiseClosed("写通道结束：" + ex.Message);
            }
        }

        public async Task ReadLoop()
        {
            var head = new byte[5];
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    if (!await ReadExact(head, 5).ConfigureAwait(false)) break;
                    int len = (head[0] << 24) | (head[1] << 16) | (head[2] << 8) | head[3];
                    if (len < 1 || len > 64 * 1024 * 1024) break;
                    var payload = new byte[len - 1];
                    if (len > 1 && !await ReadExact(payload, len - 1).ConfigureAwait(false)) break;
                    Interlocked.Exchange(ref _lastInboundTicks, DateTime.UtcNow.Ticks);
                    var f = new Frame { Type = (FrameType)head[4], Payload = payload };
                    var h = FrameReceived;
                    if (h != null)
                    {
                        try { h(f); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                RaiseClosed("读通道结束：" + ex.Message);
            }
            if (!_cts.IsCancellationRequested) RaiseClosed("连接已断开");
        }

        private async Task<bool> ReadExact(byte[] buf, int count)
        {
            int off = 0;
            while (off < count)
            {
                int n = await _stream.ReadAsync(buf, off, count - off).ConfigureAwait(false);
                if (n <= 0) return false;
                off += n;
            }
            return true;
        }

        private void RaiseClosed(string reason)
        {
            if (_cts.IsCancellationRequested) return;
            try { _cts.Cancel(); } catch { }
            var h = Closed;
            if (h != null)
            {
                try { h(reason); } catch { }
            }
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _outbox.CompleteAdding(); } catch { }
            try { _stream.Close(); } catch { }
            try { _client.Close(); } catch { }
        }
    }
}
