using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OfflineOcr.Transfer
{
    internal enum MsgKind { Text = 0, File = 1 }
    internal enum MsgDirection { Out = 0, In = 1 }
    internal enum MsgStatus { Sending = 0, Sent = 1, Failed = 2, Received = 3, Canceled = 4 }

    internal sealed class ChatMessage
    {
        public string Id = Guid.NewGuid().ToString("N");
        public MsgKind Kind;
        public MsgDirection Direction;
        public string Text = "";
        public string FileName = "";
        public long FileSize;
        public string LocalPath = "";
        public DateTime Time = DateTime.Now;
        public MsgStatus Status = MsgStatus.Sending;
        public string TransferId = "";
        /// <summary>0~1 的文件传输进度（仅文件消息）。</summary>
        public double Progress;
        public string SpeedText = "";

        public bool IsProgressing { get { return Kind == MsgKind.File && Status == MsgStatus.Sending; } }
    }

    /// <summary>聊天记录本地持久化（chat.json），重启后可回看。</summary>
    internal sealed class ChatStore
    {
        private readonly object _lock = new object();
        public readonly List<ChatMessage> Messages = new List<ChatMessage>();
        private readonly string _path;
        private bool _dirty;
        private Timer _flushTimer;

        public ChatStore(string path)
        {
            _path = path;
            Load();
            _flushTimer = new Timer(_ => Flush(), null, 2000, 2000);
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_path)) return;
                var list = JsonConvert.DeserializeObject<List<ChatMessage>>(File.ReadAllText(_path));
                if (list != null)
                {
                    lock (_lock)
                    {
                        foreach (var m in list)
                        {
                            if (m.Status == MsgStatus.Sending)
                            {
                                // 上次退出时未完成：接收类的文件若已落盘则视为完成，其余标记为失败待重发
                                if (m.Direction == MsgDirection.In && m.Kind == MsgKind.File
                                    && !string.IsNullOrEmpty(m.LocalPath) && File.Exists(m.LocalPath))
                                {
                                    m.Status = MsgStatus.Received;
                                    m.Progress = 1;
                                    m.FileSize = new FileInfo(m.LocalPath).Length;
                                    m.SpeedText = Fmt.Size(m.FileSize);
                                }
                                else
                                {
                                    m.Status = MsgStatus.Failed;
                                }
                            }
                            Messages.Add(m);
                        }
                    }
                }
            }
            catch { }
        }

        public void Add(ChatMessage m)
        {
            lock (_lock)
            {
                Messages.Add(m);
                if (Messages.Count > 2000) Messages.RemoveAt(0);
                _dirty = true;
            }
        }

        public ChatMessage Find(string id)
        {
            lock (_lock) return Messages.FirstOrDefault(x => x.Id == id);
        }

        public void Touch()
        {
            lock (_lock) _dirty = true;
        }

        public void Flush()
        {
            try
            {
                string json;
                lock (_lock)
                {
                    if (!_dirty) return;
                    _dirty = false;
                    json = JsonConvert.SerializeObject(Messages, Formatting.None);
                }
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(_path)) File.Delete(_path);
                File.Move(tmp, _path);
            }
            catch { }
        }
    }

    /// <summary>局域网直连互传：PC 端作为服务端监听，二维码携带 IP/端口/令牌。</summary>
    internal sealed class TransferService : IDisposable
    {
        public const int DefaultPort = 47821;
        private const int ChunkSize = 64 * 1024;

        private TcpListener _listener;
        private FramedSocket _socket;
        private readonly object _sync = new object();
        private readonly ConcurrentDictionary<string, FileStream> _incoming = new ConcurrentDictionary<string, FileStream>();
        private readonly ConcurrentDictionary<string, ChatMessage> _outgoingFiles = new ConcurrentDictionary<string, ChatMessage>();
        private readonly HashSet<string> _seenIds = new HashSet<string>();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private System.Threading.Timer _heartbeat;
        private System.Threading.Timer _watchdog;
        private int _port = DefaultPort;

        public readonly ChatStore Store;
        public string Token { get; private set; }
        public string DeviceName = Environment.MachineName;
        public string PeerName = "";
        public bool IsConnected { get { var s = _socket; return s != null && s.Connected; } }

        public event Action<string> StateChanged;
        public event Action<ChatMessage> MessageChanged;
        public event Action<ChatMessage> MessageAdded;

        public TransferService(ChatStore store)
        {
            Store = store;
            Token = NewToken();
        }

        public static string NewToken()
        {
            var rnd = new Random();
            const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            var sb = new StringBuilder();
            for (int i = 0; i < 8; i++) sb.Append(chars[rnd.Next(chars.Length)]);
            return sb.ToString();
        }

        public string LocalIp
        {
            get
            {
                try
                {
                    var candidates = new List<string>();
                    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up) continue;
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        {
                            if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                            string ip = ua.Address.ToString();
                            if (ip.StartsWith("169.254")) continue;
                            candidates.Add(ip);
                        }
                    }
                    // 优先 192.168 / 10. / 172.16-31
                    var best = candidates.FirstOrDefault(x => x.StartsWith("192.168."))
                               ?? candidates.FirstOrDefault(x => x.StartsWith("10."))
                               ?? candidates.FirstOrDefault(x => x.StartsWith("172."))
                               ?? candidates.FirstOrDefault();
                    return best ?? "127.0.0.1";
                }
                catch { return "127.0.0.1"; }
            }
        }

        public string PairUri()
        {
            return string.Format("OFFLINEOCR:1:{0}:{1}:{2}:{3}", LocalIp, _port, Token, Uri.EscapeDataString(DeviceName));
        }

        public void Start()
        {
            if (_listener != null) return;
            _listener = new TcpListener(IPAddress.Any, _port);
            _listener.Start();
            Task.Run(() => AcceptLoop());
            _heartbeat = new System.Threading.Timer(_ => Heartbeat(), null, 15000, 15000);
            _watchdog = new System.Threading.Timer(_ => Watchdog(), null, 5000, 5000);
            StateChanged?.Invoke("等待安卓端扫码连接");
        }

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client = null;
                try { client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch { break; }
                if (client == null) continue;
                Attach(client);
            }
        }

        private void Attach(TcpClient client)
        {
            var old = _socket;
            if (old != null)
            {
                try { old.SendJson(FrameType.Bye, new { reason = "新连接替换旧连接" }); } catch { }
                old.Dispose();
            }
            var sock = new FramedSocket(client);
            sock.FrameReceived += f => { try { OnFrame(sock, f); } catch { } };
            sock.Closed += reason =>
            {
                lock (_sync) { if (_socket == sock) _socket = null; }
                StateChanged?.Invoke("已断开：" + reason);
            };
            lock (_sync) _socket = sock;
            sock.SendJson(FrameType.Hello, new { role = "pc", name = DeviceName, token = Token, v = 1 });
            Task.Run(() => sock.ReadLoop());
            StateChanged?.Invoke("已连接（待验证配对令牌）");
        }

        private void Heartbeat()
        {
            var s = _socket;
            if (s == null || !s.Connected) return;
            try { s.SendJson(FrameType.Ping, new { t = DateTimeOffset.Now.ToUnixTimeMilliseconds() }); } catch { }
        }

        private void Watchdog()
        {
            var s = _socket;
            if (s == null) return;
            if (s.SinceLastInbound.TotalSeconds > 60)
            {
                StateChanged?.Invoke("超过 60 秒无数据，判定断链");
                try { s.Dispose(); } catch { }
                lock (_sync) { if (_socket == s) _socket = null; }
            }
        }

        private void OnFrame(FramedSocket sock, Frame f)
        {
            switch (f.Type)
            {
                case FrameType.Ping:
                    sock.SendJson(FrameType.Pong, new { });
                    break;
                case FrameType.Pong:
                    break;
                case FrameType.Hello:
                {
                    var jo = f.Json();
                    string token = (string)jo["token"];
                    if (!string.Equals(token, Token, StringComparison.OrdinalIgnoreCase))
                    {
                        sock.SendJson(FrameType.HelloAck, new { ok = false, reason = "配对令牌不匹配" });
                        sock.Dispose();
                        return;
                    }
                    PeerName = (string)jo["name"] ?? "安卓端";
                    sock.SendJson(FrameType.HelloAck, new { ok = true, name = DeviceName });
                    StateChanged?.Invoke("已连接：" + PeerName);
                    FlushPending();
                    break;
                }
                case FrameType.HelloAck:
                {
                    var jo = f.Json();
                    if (jo["ok"] != null && !(bool)jo["ok"])
                    {
                        StateChanged?.Invoke("配对失败：" + (string)jo["reason"]);
                        return;
                    }
                    StateChanged?.Invoke("已连接：" + PeerName);
                    FlushPending();
                    break;
                }
                case FrameType.Text:
                {
                    var jo = f.Json();
                    string id = (string)jo["id"];
                    if (_seenIds.Contains(id)) { sock.SendJson(FrameType.Ack, new { id }); break; }
                    _seenIds.Add(id);
                    var msg = new ChatMessage
                    {
                        Id = id,
                        Kind = MsgKind.Text,
                        Direction = MsgDirection.In,
                        Text = (string)jo["text"] ?? "",
                        Time = DateTime.Now,
                        Status = MsgStatus.Received
                    };
                    Store.Add(msg);
                    MessageAdded?.Invoke(msg);
                    sock.SendJson(FrameType.Ack, new { id });
                    break;
                }
                case FrameType.FileBegin:
                {
                    var jo = f.Json();
                    string id = (string)jo["id"];
                    string tid = (string)jo["tid"];
                    string name = SanitizeFileName((string)jo["name"]);
                    long size = jo["size"] != null ? (long)jo["size"] : 0;
                    if (_seenIds.Contains(id)) break;
                    string dir = AppPaths.ReceiveDir;
                    string path = UniquePath(Path.Combine(dir, name));
                    var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
                    _incoming[tid] = fs;
                    var msg = new ChatMessage
                    {
                        Id = id,
                        Kind = MsgKind.File,
                        Direction = MsgDirection.In,
                        FileName = name,
                        FileSize = size,
                        LocalPath = path,
                        Time = DateTime.Now,
                        Status = MsgStatus.Sending,
                        TransferId = tid
                    };
                    Store.Add(msg);
                    MessageAdded?.Invoke(msg);
                    break;
                }
                case FrameType.FileChunk:
                {
                    if (f.Payload == null || f.Payload.Length < 17) break;
                    string tid = Encoding.ASCII.GetString(f.Payload, 0, 16).Trim('\0');
                    FileStream fs;
                    if (!_incoming.TryGetValue(tid, out fs)) break;
                    int n = f.Payload.Length - 16;
                    fs.Write(f.Payload, 16, n);
                    var msg = Store.Messages.FirstOrDefault(m => m.TransferId == tid);
                    if (msg != null)
                    {
                        msg.Progress = msg.FileSize > 0 ? Math.Min(0.99, (double)fs.Length / msg.FileSize) : 0.5;
                        msg.SpeedText = FormatSize(fs.Length) + " / " + FormatSize(msg.FileSize);
                    }
                    break;
                }
                case FrameType.FileEnd:
                {
                    var jo = f.Json();
                    string tid = (string)jo["tid"];
                    FileStream fs;
                    if (!_incoming.TryRemove(tid, out fs)) break;
                    long len = fs.Length;
                    fs.Flush();
                    fs.Dispose();
                    var msg = Store.Messages.FirstOrDefault(m => m.TransferId == tid);
                    if (msg != null)
                    {
                        msg.Progress = 1;
                        msg.Status = MsgStatus.Received;
                        msg.FileSize = len;
                        msg.SpeedText = FormatSize(len);
                        Store.Touch();
                        MessageChanged?.Invoke(msg);
                    }
                    sock.SendJson(FrameType.Ack, new { id = msg != null ? msg.Id : "" });
                    break;
                }
                case FrameType.Ack:
                {
                    var jo = f.Json();
                    string id = (string)jo["id"];
                    var msg = Store.Find(id);
                    if (msg != null && msg.Direction == MsgDirection.Out && msg.Status == MsgStatus.Sending)
                    {
                        msg.Status = MsgStatus.Sent;
                        Store.Touch();
                        MessageChanged?.Invoke(msg);
                    }
                    break;
                }
                case FrameType.Cancel:
                {
                    var jo = f.Json();
                    string tid = (string)jo["tid"];
                    FileStream fs;
                    if (_incoming.TryRemove(tid, out fs))
                    {
                        string p = fs.Name;
                        try { fs.Dispose(); } catch { }
                        try { File.Delete(p); } catch { }
                    }
                    break;
                }
                case FrameType.Bye:
                    sock.Dispose();
                    break;
            }
        }

        /// <summary>发送文本（乐观上屏，未连接则排队，连接后自动续发）。</summary>
        public ChatMessage SendText(string text)
        {
            var msg = new ChatMessage
            {
                Kind = MsgKind.Text,
                Direction = MsgDirection.Out,
                Text = text,
                Time = DateTime.Now,
                Status = MsgStatus.Sending
            };
            Store.Add(msg);
            MessageAdded?.Invoke(msg);
            TrySendText(msg);
            return msg;
        }

        private void TrySendText(ChatMessage msg)
        {
            var s = _socket;
            if (s != null && s.Connected)
            {
                s.SendJson(FrameType.Text, new { id = msg.Id, text = msg.Text, t = msg.Time.ToString("s") });
            }
            else
            {
                msg.Status = MsgStatus.Sending; // 排队等待连接
            }
        }

        /// <summary>连接建立后按顺序续发所有未确认消息。</summary>
        private void FlushPending()
        {
            var s = _socket;
            if (s == null || !s.Connected) return;
            Task.Run(() =>
            {
                List<ChatMessage> pending;
                lock (Store.Messages)
                    pending = Store.Messages.Where(m => m.Direction == MsgDirection.Out
                        && (m.Status == MsgStatus.Sending || m.Status == MsgStatus.Failed)).ToList();
                foreach (var m in pending)
                {
                    if (m.Kind == MsgKind.Text)
                    {
                        m.Status = MsgStatus.Sending;
                        MessageChanged?.Invoke(m);
                        s.SendJson(FrameType.Text, new { id = m.Id, text = m.Text, t = m.Time.ToString("s") });
                    }
                }
                Store.Touch();
            });
        }

        public ChatMessage SendFile(string path)
        {
            var fi = new FileInfo(path);
            var msg = new ChatMessage
            {
                Kind = MsgKind.File,
                Direction = MsgDirection.Out,
                FileName = fi.Name,
                FileSize = fi.Length,
                LocalPath = path,
                Time = DateTime.Now,
                Status = MsgStatus.Sending,
                TransferId = Guid.NewGuid().ToString("N").Substring(0, 16),
                SpeedText = FormatSize(fi.Length)
            };
            Store.Add(msg);
            MessageAdded?.Invoke(msg);
            _outgoingFiles[msg.TransferId] = msg;
            Task.Run(() => SendFileWorker(msg, path));
            return msg;
        }

        private async Task SendFileWorker(ChatMessage msg, string path)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var s = WaitForConnection(TimeSpan.FromSeconds(30));
                if (s == null)
                {
                    msg.Status = MsgStatus.Failed;
                    MessageChanged?.Invoke(msg);
                    return;
                }
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    s.SendJson(FrameType.FileBegin, new
                    {
                        id = msg.Id,
                        tid = msg.TransferId,
                        name = msg.FileName,
                        size = fs.Length
                    });
                    var buf = new byte[ChunkSize];
                    var prefix = new byte[16];
                    Encoding.ASCII.GetBytes(msg.TransferId).CopyTo(prefix, 0);
                    long sent = 0;
                    long lastReport = 0;
                    while (true)
                    {
                        int n = fs.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        var payload = new byte[16 + n];
                        Buffer.BlockCopy(prefix, 0, payload, 0, 16);
                        Buffer.BlockCopy(buf, 0, payload, 16, n);
                        s.Send(FrameType.FileChunk, payload);
                        sent += n;
                        if (sw.ElapsedMilliseconds - lastReport > 120)
                        {
                            lastReport = sw.ElapsedMilliseconds;
                            msg.Progress = (double)sent / Math.Max(1, fs.Length);
                            double speed = sent / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                            msg.SpeedText = string.Format("{0:F0}% · {1}/s · {2}", msg.Progress * 100,
                                FormatSize((long)speed), FormatSize(sent) + "/" + FormatSize(fs.Length));
                            MessageChanged?.Invoke(msg);
                        }
                        // 通道积压过多时让出，保证界面与心跳不被饿死
                        if (sent % (ChunkSize * 32) == 0) await Task.Delay(1).ConfigureAwait(false);
                    }
                    s.SendJson(FrameType.FileEnd, new { id = msg.Id, tid = msg.TransferId });
                    msg.Progress = 1;
                    msg.SpeedText = "等待对端确认…";
                    MessageChanged?.Invoke(msg);
                    // 等待 ACK
                    for (int i = 0; i < 100 && msg.Status == MsgStatus.Sending; i++)
                        await Task.Delay(100).ConfigureAwait(false);
                    if (msg.Status == MsgStatus.Sending)
                    {
                        msg.Status = MsgStatus.Sent;
                        Store.Touch();
                        MessageChanged?.Invoke(msg);
                    }
                }
            }
            catch (Exception ex)
            {
                msg.Status = MsgStatus.Failed;
                msg.SpeedText = "发送失败：" + ex.Message;
                MessageChanged?.Invoke(msg);
            }
        }

        public void CancelFile(ChatMessage msg)
        {
            if (msg == null || msg.Kind != MsgKind.File) return;
            msg.Status = MsgStatus.Canceled;
            MessageChanged?.Invoke(msg);
            var s = _socket;
            if (s != null && s.Connected) s.SendJson(FrameType.Cancel, new { tid = msg.TransferId });
        }

        private FramedSocket WaitForConnection(TimeSpan timeout)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                var s = _socket;
                if (s != null && s.Connected) return s;
                Thread.Sleep(200);
            }
            return _socket;
        }

        /// <summary>重发失败消息（未确认的文本/文件）。</summary>
        public void Retry(ChatMessage msg)
        {
            if (msg == null) return;
            if (msg.Kind == MsgKind.Text)
            {
                msg.Status = MsgStatus.Sending;
                MessageChanged?.Invoke(msg);
                var s = _socket;
                if (s != null && s.Connected)
                    s.SendJson(FrameType.Text, new { id = msg.Id, text = msg.Text, t = msg.Time.ToString("s") });
                Store.Touch();
            }
            else if (msg.Kind == MsgKind.File && File.Exists(msg.LocalPath))
            {
                var old = msg.TransferId;
                _outgoingFiles.TryRemove(old, out _);
                msg.TransferId = Guid.NewGuid().ToString("N").Substring(0, 16);
                msg.Status = MsgStatus.Sending;
                msg.Progress = 0;
                MessageChanged?.Invoke(msg);
                _outgoingFiles[msg.TransferId] = msg;
                Task.Run(() => SendFileWorker(msg, msg.LocalPath));
            }
        }

        public void RotateToken()
        {
            Token = NewToken();
        }

        public static string FormatSize(long bytes)
        {
            return Fmt.Size(bytes);
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "文件";
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        private static string UniquePath(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 1; i < 1000; i++)
            {
                string p = Path.Combine(dir, name + "(" + i + ")" + ext);
                if (!File.Exists(p)) return p;
            }
            return path;
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            if (_heartbeat != null) _heartbeat.Dispose();
            if (_watchdog != null) _watchdog.Dispose();
            var s = _socket;
            if (s != null) s.Dispose();
            if (_listener != null)
            {
                try { _listener.Stop(); } catch { }
            }
            foreach (var kv in _incoming)
            {
                try { kv.Value.Dispose(); } catch { }
            }
            Store.Flush();
        }
    }
}
