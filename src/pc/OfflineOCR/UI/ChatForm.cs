using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using OfflineOcr.Transfer;
using QRCoder;

namespace OfflineOcr.UI
{
    /// <summary>局域网互传窗口：聊天式气泡、乐观发送、进度可见、文件可点击打开。</summary>
    internal sealed class ChatForm : Form
    {
        private readonly TransferService _service;
        private ChatList _list;
        private TextBox _input;
        private Panel _inputWrap;
        private Button _sendBtn;
        private Label _stateLabel;
        private Label _peerLabel;

        public ChatForm(TransferService service)
        {
            _service = service;
            Text = "离线OCR 互传";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(760, 720);
            MinimumSize = new Size(560, 480);
            BackColor = Color.FromArgb(0xF2, 0xF3, 0xF5);
            Font = Theme.Ui(9.8f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            BuildUi();

            _service.StateChanged += OnStateChanged;
            _service.MessageAdded += OnMessageAdded;
            _service.MessageChanged += OnMessageChanged;
            _list.SetMessages(_service.Store.Messages);
            _list.ScrollToBottom();
            UpdateHeader();
            Shown += (s, e) => { _input.Focus(); };
        }

        private void BuildUi()
        {
            var header = new Panel { Dock = DockStyle.Top, Height = 62, BackColor = Color.White };
            header.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
            };
            _peerLabel = Theme.MakeLabel("局域网互传", 12f, Theme.TextMain, true);
            _peerLabel.Location = new Point(18, 12);
            header.Controls.Add(_peerLabel);

            _stateLabel = Theme.MakeLabel("正在等待配对…", 9f, Theme.TextSub);
            _stateLabel.AutoSize = false;
            _stateLabel.AutoEllipsis = true;
            _stateLabel.Size = new Size(header.Width - 308, 20);
            _stateLabel.Location = new Point(20, 34);
            header.Controls.Add(_stateLabel);

            var btnQr = Theme.MakeButton("配对二维码", true, 118);
            btnQr.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnQr.Location = new Point(header.Width - 258, 13);
            btnQr.Click += (s, e) => ShowPairing();
            header.Controls.Add(btnQr);

            var btnFolder = Theme.MakeButton("接收目录", false, 96);
            btnFolder.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnFolder.Location = new Point(header.Width - 132, 13);
            btnFolder.Click += (s, e) => MainForm.ShellOpen(Path.Combine(AppPaths.ReceiveDir, "."));
            header.Controls.Add(btnFolder);
            header.Resize += (s, e) =>
            {
                btnQr.Left = header.Width - 258;
                btnFolder.Left = header.Width - 132;
                // 状态文字不能伸到按钮下面，超出宽度用省略号
                _stateLabel.Width = Math.Max(120, header.Width - 308);
            };
            _list = new ChatList { Dock = DockStyle.Fill };
            _list.FileClicked += m => OpenFileBubble(m);
            _list.FileFolderClicked += m => OpenFileFolder(m);
            _list.RetryClicked += m => _service.Retry(m);
            // 先加 Fill，最后加贴底控件：WinForms 按 z 序反向布局，Fill 才能拿到"剩余空间"，
            // 否则底部提示条会盖住最后一条气泡。
            Controls.Add(_list);
            Controls.Add(header);

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 118, BackColor = Color.FromArgb(0xF7, 0xF8, 0xFA), Padding = new Padding(12, 10, 12, 10) };
            bottom.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, bottom.Width, 0);
            };

            _inputWrap = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(10, 8, 10, 8) };
            _inputWrap.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, _inputWrap.Width - 1, _inputWrap.Height - 1);
            };
            _input = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                BorderStyle = BorderStyle.None,
                Font = new Font("微软雅黑", 10.5f),
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.White,
                AcceptsReturn = true
            };
            _input.KeyDown += InputKeyDown;
            _input.TextChanged += (s, e) => AutoGrow();
            _inputWrap.Controls.Add(_input);
            bottom.Controls.Add(_inputWrap);

            var rightBtns = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                Width = 132,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(8, 0, 0, 0)
            };
            _sendBtn = Theme.MakeButton("发送", true, 112);
            _sendBtn.Height = 38;
            _sendBtn.Click += (s, e) => SendCurrent();
            rightBtns.Controls.Add(_sendBtn);

            var fileBtn = Theme.MakeButton("发送文件", false, 112);
            fileBtn.Height = 34;
            fileBtn.Margin = new Padding(0, 6, 0, 0);
            fileBtn.Click += (s, e) => PickFile();
            rightBtns.Controls.Add(fileBtn);
            bottom.Controls.Add(rightBtns);

            var hint = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 22,
                Text = "Enter 发送 · Shift+Enter 换行 · 气泡内可拖选文字，Ctrl+C 复制 · 右键可复制整条",
                Font = Theme.Ui(8.5f),
                ForeColor = Theme.TextSub,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(16, 0, 0, 0),
                BackColor = Color.FromArgb(0xF7, 0xF8, 0xFA)
            };
            Controls.Add(hint);
            Controls.Add(bottom);
        }

        private void AutoGrow()
        {
            int lines = _input.GetLineFromCharIndex(_input.TextLength) + 1;
            int h = Math.Min(5, Math.Max(1, lines)) * 22 + 18;
            int target = Math.Max(96, h + 20);
            if (Math.Abs(_inputWrap.Height - target) > 2)
            {
                var bottom = _inputWrap.Parent;
                if (bottom != null) bottom.Height = target + 20;
            }
        }

        private void InputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                SendCurrent();
            }
        }

        private void SendCurrent()
        {
            string text = _input.Text;
            if (string.IsNullOrWhiteSpace(text)) return;
            _input.Clear();
            AutoGrow();
            _service.SendText(text.TrimEnd('\r', '\n'));
            _list.ScrollToBottom();
        }

        private void PickFile()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "选择要发送的文件";
                dlg.Filter = "所有文件|*.*";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                _service.SendFile(dlg.FileName);
                _list.ScrollToBottom();
            }
        }

        private void OpenFileBubble(ChatMessage m)
        {
            if (string.IsNullOrEmpty(m.LocalPath))
            {
                MessageBox.Show(this, "该消息没有本地文件记录。", "离线OCR");
                return;
            }
            MainForm.ShellOpen(m.LocalPath);
        }

        /// <summary>打开文件所在文件夹：文件还在就选中它，已被移动/删除则打开目录。</summary>
        private void OpenFileFolder(ChatMessage m)
        {
            string p = m.LocalPath;
            try
            {
                if (!string.IsNullOrEmpty(p) && File.Exists(p))
                {
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + p + "\"");
                    return;
                }
                string dir = string.IsNullOrEmpty(p) ? null : Path.GetDirectoryName(p);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
                else
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + AppPaths.ReceiveDir + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打开所在文件夹失败：" + ex.Message, "离线OCR");
            }
        }

        /// <summary>把底层异常信息压成一行短状态，避免顶栏文字过长。</summary>
        private static string ShortenState(string state)
        {
            if (string.IsNullOrEmpty(state)) return "";
            if (state.StartsWith("已断开")) return "已断开 · 正在自动重连";
            if (state.Length > 42) return state.Substring(0, 41) + "…";
            return state;
        }

        private void OnStateChanged(string state)
        {
            if (IsDisposed) return;
            BeginInvoke(new Action(() =>
            {
                _stateLabel.Text = ShortenState(state);
                UpdateHeader();
            }));
        }

        private void OnMessageAdded(ChatMessage m)
        {
            if (IsDisposed) return;
            BeginInvoke(new Action(() =>
            {
                bool nearBottom = _list.NearBottom;
                _list.Items.Add(m);
                _list.InvalidateHeights();
                if (nearBottom || m.Direction == MsgDirection.Out) _list.ScrollToBottom();
                BeginInvoke(new Action(() => { _list.InvalidateHeights(); if (m.Direction == MsgDirection.Out) _list.ScrollToBottom(); }));
            }));
        }

        private void OnMessageChanged(ChatMessage m)
        {
            if (IsDisposed) return;
            BeginInvoke(new Action(() =>
            {
                _list.InvalidateHeights();
            }));
        }

        private void UpdateHeader()
        {
            string peer = string.IsNullOrEmpty(_service.PeerName) ? "安卓端" : _service.PeerName;
            _peerLabel.Text = _service.IsConnected ? ("与 " + peer + " 互传中") : "局域网互传";
        }

        private void ShowPairing()
        {
            using (var f = new PairingForm(_service))
            {
                f.ShowDialog(this);
            }
            UpdateHeader();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _service.StateChanged -= OnStateChanged;
            _service.MessageAdded -= OnMessageAdded;
            _service.MessageChanged -= OnMessageChanged;
            base.OnFormClosed(e);
        }
    }

    /// <summary>配对二维码窗口（全部本地生成，不联网）。</summary>
    internal sealed class PairingForm : Form
    {
        private readonly TransferService _service;
        private readonly PictureBox _qr;
        private readonly Label _info;

        public PairingForm(TransferService service)
        {
            _service = service;
            Text = "扫码配对";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(420, 560);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.White;
            Font = Theme.Ui(9.5f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var title = Theme.MakeLabel("用安卓端扫码连接", 13f, Theme.TextMain, true);
            title.Location = new Point(24, 20);
            Controls.Add(title);

            _qr = new PictureBox { Location = new Point(24, 54), Size = new Size(356, 356), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White };
            Controls.Add(_qr);

            _info = new Label
            {
                Location = new Point(24, 420),
                Size = new Size(356, 60),
                Font = Theme.Ui(9f),
                ForeColor = Theme.TextSub
            };
            Controls.Add(_info);

            var btnNew = Theme.MakeButton("重新生成令牌", false, 132);
            btnNew.Location = new Point(24, 482);
            btnNew.Click += (s, e) => { _service.RotateToken(); Refresh_(); };
            Controls.Add(btnNew);

            var btnClose = Theme.MakeButton("关闭", true, 96);
            btnClose.Location = new Point(284, 482);
            btnClose.Click += (s, e) => Close();
            Controls.Add(btnClose);

            Refresh_();
            _service.StateChanged += OnServiceStateChanged;
            FormClosed += (s, e) => _service.StateChanged -= OnServiceStateChanged;
        }

        /// <summary>扫码连接成功后自动关闭二维码窗口，无需手动点关闭。</summary>
        private void OnServiceStateChanged(string state)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (state == null || !state.StartsWith("已连接：")) return;
            if (!_service.IsConnected) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (!IsDisposed) Close();
                }));
            }
            catch
            {
            }
        }

        private void Refresh_()
        {
            string uri = _service.PairUri();
            try
            {
                using (var gen = new QRCodeGenerator())
                using (var data = gen.CreateQrCode(uri, QRCodeGenerator.ECCLevel.M))
                using (var qr = new QRCode(data))
                {
                    _qr.Image = qr.GetGraphic(8, Color.FromArgb(0x1C, 0x24, 0x30), Color.White, true);
                }
            }
            catch (Exception ex)
            {
                _info.Text = "二维码生成失败：" + ex.Message;
            }
            _info.Text = string.Format("PC 地址：{0}:{1}\n配对令牌：{2}\n提示：手机与电脑需在同一局域网/Wi-Fi 下",
                _service.LocalIp, TransferService.DefaultPort, _service.Token);
        }
    }
}
