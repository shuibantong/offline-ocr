using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Forms;
using OfflineOcr.Transfer;

namespace OfflineOcr.UI
{
    /// <summary>与微信一致的聊天气泡列表：整块自绘 + 双缓冲，滚动不掉帧；文字支持拖选复制。</summary>
    internal sealed class ChatList : Control
    {
        private readonly List<ChatMessage> _items = new List<ChatMessage>();
        private readonly Dictionary<string, WrapInfo> _wrapCache = new Dictionary<string, WrapInfo>();
        private int _cacheWidth = -1;
        private int _scroll;
        private bool _dragging;
        private bool _stickToBottom = true;
        private int _dragStartY;
        private int _dragStartScroll;

        // 文字选区：按"某条消息内的字符区间"记录，避免跨气泡的复杂映射
        private int _selIndex = -1;
        private int _selA;
        private int _selB;
        private bool _selecting;

        public event Action<ChatMessage> FileClicked;
        public event Action<ChatMessage> FileFolderClicked;
        public event Action<ChatMessage> RetryClicked;

        private const int PadX = 16;
        private const int PadY = 10;
        private const int BubbleGap = 12;
        private const int MaxBubbleW = 460;
        private const int MetaHeight = 20;

        private const TextFormatFlags TextFlags =
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

        public ChatList()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Color.FromArgb(0xF2, 0xF3, 0xF5);
            Cursor = Cursors.Default;
            TabStop = true;
        }

        public IList<ChatMessage> Items { get { return _items; } }

        public void SetMessages(IEnumerable<ChatMessage> msgs)
        {
            _items.Clear();
            _items.AddRange(msgs);
            ClearSelection();
            Invalidate();
        }

        public void InvalidateHeights()
        {
            _wrapCache.Clear();
            _cacheWidth = -1;
            Invalidate();
        }

        public bool NearBottom
        {
            get { return _scroll + Height >= ContentHeight - 40; }
        }

        public void ScrollToBottom()
        {
            _stickToBottom = true;
            _scroll = Math.Max(0, ContentHeight - Height);
            Invalidate();
        }

        public bool HasSelection
        {
            get { return _selIndex >= 0 && _selA != _selB; }
        }

        private int SelLo { get { return Math.Min(_selA, _selB); } }
        private int SelHi { get { return Math.Max(_selA, _selB); } }

        public void ClearSelection()
        {
            _selIndex = -1;
            _selA = 0;
            _selB = 0;
            _selecting = false;
            Invalidate();
        }

        /// <summary>复制当前选区（Ctrl+C）。</summary>
        public bool CopySelection()
        {
            if (!HasSelection) return false;
            var m = _items[_selIndex];
            string t = m.Text.Substring(SelLo, SelHi - SelLo);
            if (t.Length == 0) return false;
            return SetClipboard(t);
        }

        /// <summary>复制某条消息全文（右键菜单）。</summary>
        public bool CopyMessage(ChatMessage m)
        {
            if (m == null || m.Kind != MsgKind.Text || string.IsNullOrEmpty(m.Text)) return false;
            return SetClipboard(m.Text);
        }

        /// <summary>复制整段会话（文本内容，文件以 [文件] 名称 形式出现）。</summary>
        public bool CopyAll()
        {
            var sb = new StringBuilder();
            foreach (var m in _items)
            {
                if (m.Kind == MsgKind.Text) sb.AppendLine(m.Text);
                else sb.AppendLine("[文件] " + m.FileName);
            }
            if (sb.Length == 0) return false;
            return SetClipboard(sb.ToString().TrimEnd());
        }

        private static bool SetClipboard(string text)
        {
            for (int i = 0; i < 2; i++)
            {
                try
                {
                    Clipboard.SetText(text);
                    return true;
                }
                catch
                {
                    System.Threading.Thread.Sleep(80);
                }
            }
            return false;
        }

        private int ContentHeight
        {
            get
            {
                EnsureMeasured();
                int total = PadY;
                foreach (var m in _items) total += HeightOf(m) + BubbleGap;
                return total + PadY;
            }
        }

        private void EnsureMeasured()
        {
            if (_cacheWidth == Width) return;
            _cacheWidth = Width;
            _wrapCache.Clear();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            _cacheWidth = -1;
            ClearSelection();
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int max = Math.Max(0, ContentHeight - Height);
            _scroll = Math.Max(0, Math.Min(max, _scroll - e.Delta / 3));
            _stickToBottom = _scroll >= max - 4;
            Invalidate();
            base.OnMouseWheel(e);
        }

        // ---------------- 文本排版与测量 ----------------

        private sealed class WrapInfo
        {
            public readonly List<string> Lines = new List<string>();
            public readonly List<int> Starts = new List<int>();
            public int LineHeight;
            public int TextWidth;
            public Size Bubble;
        }

        private int TextMaxWidth
        {
            get
            {
                int maxW = Math.Min(MaxBubbleW, Math.Max(180, Width - 120));
                return Math.Max(60, maxW - 24);
            }
        }

        private WrapInfo GetWrap(ChatMessage m)
        {
            string key = m.Id + "|" + Width + "|" + m.Text.Length + "|" + m.Status + "|"
                         + Math.Round(m.Progress * 100) + "|" + m.FileSize;
            WrapInfo wi;
            if (_wrapCache.TryGetValue(key, out wi)) return wi;

            wi = new WrapInfo();
            if (m.Kind == MsgKind.File)
            {
                wi.LineHeight = 20;
                wi.Bubble = new Size(Math.Min(MaxBubbleW, 300), 76);
                _wrapCache[key] = wi;
                return wi;
            }

            wi.LineHeight = Math.Max(14, TextRenderer.MeasureText("汉字Ag", UiFont,
                new Size(int.MaxValue, int.MaxValue), TextFlags).Height);
            int maxW = TextMaxWidth;
            WrapText(m.Text ?? "", maxW, wi);

            int widest = 0;
            foreach (var line in wi.Lines)
            {
                int w = MeasureWidth(line);
                if (w > widest) widest = w;
            }
            wi.TextWidth = widest;
            wi.Bubble = new Size(Math.Min(MaxBubbleW, Math.Max(48, widest + 24)),
                                 Math.Max(34, wi.Lines.Count * wi.LineHeight + 20));
            _wrapCache[key] = wi;
            return wi;
        }

        private static int MeasureWidth(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            return TextRenderer.MeasureText(s, UiFont, new Size(int.MaxValue, int.MaxValue), TextFlags).Width;
        }

        private void WrapText(string text, int maxWidth, WrapInfo wi)
        {
            int n = text.Length;
            int pos = 0;
            while (true)
            {
                int nl = text.IndexOf('\n', pos);
                int segEnd = nl < 0 ? n : nl;
                if (pos >= segEnd)
                {
                    wi.Lines.Add("");
                    wi.Starts.Add(pos);
                }
                else
                {
                    int s = pos;
                    while (s < segEnd)
                    {
                        int remaining = segEnd - s;
                        int fit;
                        int lo = 1, hi = remaining;
                        fit = 0;
                        while (lo <= hi)
                        {
                            int mid = (lo + hi) / 2;
                            if (MeasureWidth(text.Substring(s, mid)) <= maxWidth)
                            {
                                fit = mid;
                                lo = mid + 1;
                            }
                            else hi = mid - 1;
                        }
                        if (fit <= 0) fit = 1;
                        else if (fit < remaining)
                        {
                            // 英文尽量在空格处断行
                            int scanFrom = s + fit - 1;
                            int count = Math.Min(fit, 40);
                            int sp = text.LastIndexOf(' ', scanFrom, count);
                            if (sp > s) fit = sp - s + 1;
                        }
                        wi.Lines.Add(text.Substring(s, fit));
                        wi.Starts.Add(s);
                        s += fit;
                    }
                }
                if (nl < 0) break;
                pos = nl + 1;
            }
        }

        private int HeightOf(ChatMessage m)
        {
            return GetWrap(m).Bubble.Height + MetaHeight;
        }

        private static readonly Font UiFont = new Font("Microsoft YaHei UI", 10f);
        private static readonly Font UiSmall = new Font("Microsoft YaHei UI", 8f);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            EnsureMeasured();

            int contentHeight = ContentHeight;
            if (_stickToBottom) _scroll = Math.Max(0, contentHeight - Height);
            else _scroll = Math.Min(_scroll, Math.Max(0, contentHeight - Height));

            int y = PadY - _scroll;
            int index = 0;
            foreach (var m in _items)
            {
                int h = HeightOf(m);
                if (y + h < -20) { y += h + BubbleGap; index++; continue; }
                if (y > Height + 20) break;
                DrawMessage(g, m, index, y, h);
                y += h + BubbleGap;
                index++;
            }

            int contentH = ContentHeight;
            if (contentH > Height)
            {
                int barH = Math.Max(30, (int)((float)Height / contentH * Height));
                int barY = (int)((float)_scroll / (contentH - Height) * (Height - barH));
                using (var b = new SolidBrush(Color.FromArgb(60, 0, 0, 0)))
                    g.FillRectangle(b, Width - 6, barY, 4, barH);
            }
        }

        private void DrawMessage(Graphics g, ChatMessage m, int index, int y, int h)
        {
            bool self = m.Direction == MsgDirection.Out;
            var wi = GetWrap(m);
            int bubbleW = wi.Bubble.Width;
            int bubbleH = wi.Bubble.Height;
            int x = self ? Width - PadX - bubbleW : PadX + 42;

            var avatarRect = new Rectangle(self ? Width - PadX - 34 : PadX, y, 34, 34);
            DrawAvatar(g, avatarRect, self);

            var bubble = new Rectangle(x, y, bubbleW, bubbleH);
            Color fill = self ? Color.FromArgb(0x95, 0xEC, 0x69) : Color.White;
            using (var path = Theme.RoundPath(bubble, 8))
            using (var b = new SolidBrush(fill))
            {
                g.FillPath(b, path);
                if (!self)
                {
                    using (var p = new Pen(Color.FromArgb(0xE2, 0xE4, 0xE8))) g.DrawPath(p, path);
                }
            }

            if (m.Kind == MsgKind.Text)
            {
                DrawTextLines(g, m, index, wi, bubble);
            }
            else
            {
                DrawFileCard(g, m, bubble, self);
            }

            string meta = m.Time.ToString("HH:mm");
            if (m.Kind == MsgKind.File && m.Status == MsgStatus.Sending)
                meta += "  " + (int)(m.Progress * 100) + "%";
            string state = "";
            if (self)
            {
                if (m.Status == MsgStatus.Sending) state = "发送中";
                else if (m.Status == MsgStatus.Sent) state = "已发送";
                else if (m.Status == MsgStatus.Failed) state = "发送失败，点击重发";
                else if (m.Status == MsgStatus.Canceled) state = "已取消";
            }
            var metaFont = UiSmall;
            var metaColor = Color.FromArgb(0x9A, 0xA3, 0xAE);
            int metaY = bubble.Bottom + 1;
            if (self)
            {
                var t = meta + (state.Length > 0 ? "  " + state : "");
                var ms = TextRenderer.MeasureText(t, metaFont);
                TextRenderer.DrawText(g, t, metaFont,
                    new Point(bubble.Left + bubble.Width - ms.Width, metaY + 2),
                    m.Status == MsgStatus.Failed ? Color.FromArgb(0xD0, 0x4B, 0x4B) : metaColor);
            }
            else
            {
                TextRenderer.DrawText(g, meta, metaFont, new Point(bubble.Left, metaY + 2), metaColor);
            }
        }

        private void DrawTextLines(Graphics g, ChatMessage m, int index, WrapInfo wi, Rectangle bubble)
        {
            int textX = bubble.X + 12;
            int textY = bubble.Y + 10;
            bool sel = _selIndex == index && HasSelection;
            int selLo = SelLo;
            int selHi = SelHi;
            for (int i = 0; i < wi.Lines.Count; i++)
            {
                string line = wi.Lines[i];
                int lineTop = textY + i * wi.LineHeight;

                if (sel)
                {
                    int lineStart = wi.Starts[i];
                    int lineEnd = lineStart + line.Length;
                    int a = Math.Max(selLo, lineStart);
                    int b = Math.Min(selHi, lineEnd);
                    if (b > a)
                    {
                        int x0 = textX + MeasureWidth(line.Substring(0, a - lineStart));
                        int x1 = textX + MeasureWidth(line.Substring(0, b - lineStart));
                        using (var brush = new SolidBrush(Color.FromArgb(90, 0x2E, 0x81, 0xD6)))
                            g.FillRectangle(brush, x0, lineTop, Math.Max(1, x1 - x0), wi.LineHeight);
                    }
                    else if (line.Length == 0 && selLo <= lineStart && selHi > lineStart)
                    {
                        using (var brush = new SolidBrush(Color.FromArgb(90, 0x2E, 0x81, 0xD6)))
                            g.FillRectangle(brush, textX, lineTop, 3, wi.LineHeight);
                    }
                }

                TextRenderer.DrawText(g, line, UiFont, new Point(textX, lineTop),
                    Color.FromArgb(0x1C, 0x1C, 0x1C), TextFlags);
            }
        }

        private void DrawAvatar(Graphics g, Rectangle r, bool self)
        {
            using (var b = new SolidBrush(self ? Theme.Primary : Color.FromArgb(0x6B, 0x7B, 0x8C)))
                g.FillEllipse(b, r);
            string t = self ? "我" : "机";
            var sz = TextRenderer.MeasureText(t, UiSmall);
            TextRenderer.DrawText(g, t, UiFont,
                new Point(r.X + (r.Width - sz.Width) / 2 + 1, r.Y + 8), Color.White);
        }

        private void DrawFileCard(Graphics g, ChatMessage m, Rectangle bubble, bool self)
        {
            var iconRect = new Rectangle(bubble.X + 12, bubble.Y + 12, 40, 40);
            using (var b = new SolidBrush(self ? Color.FromArgb(0x7F, 0xD8, 0x54) : Color.FromArgb(0xEF, 0xF3, 0xF9)))
                g.FillRectangle(b, iconRect);
            TextRenderer.DrawText(g, "FILE", new Font("Consolas", 8f, FontStyle.Bold), iconRect,
                self ? Color.White : Theme.Primary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            int tx = iconRect.Right + 10;
            int tw = bubble.Right - tx - 12;
            string name = m.FileName.Length > 22 ? m.FileName.Substring(0, 20) + "…" : m.FileName;
            TextRenderer.DrawText(g, name, UiFont, new Rectangle(tx, bubble.Y + 10, tw, 22),
                Color.FromArgb(0x1C, 0x1C, 0x1C), TextFormatFlags.EndEllipsis);
            string sizeText = TransferService.FormatSize(m.FileSize);
            if (m.Status == MsgStatus.Sending)
                sizeText += "  ·  " + m.SpeedText;
            else if (m.Status == MsgStatus.Received)
                sizeText += "  ·  已接收";
            else if (m.Status == MsgStatus.Failed)
                sizeText = "传输失败，点击可重发";
            TextRenderer.DrawText(g, sizeText, UiSmall, new Rectangle(tx, bubble.Y + 34, tw, 18),
                Color.FromArgb(0x6B, 0x74, 0x80), TextFormatFlags.EndEllipsis);

            if (m.Status == MsgStatus.Sending)
            {
                var bar = new Rectangle(bubble.X + 12, bubble.Bottom - 18, bubble.Width - 24, 5);
                using (var bg = new SolidBrush(Color.FromArgb(60, 0, 0, 0))) g.FillRectangle(bg, bar);
                using (var fg = new SolidBrush(Color.FromArgb(0x2E, 0x81, 0xD6)))
                    g.FillRectangle(fg, bar.X, bar.Y, (int)(bar.Width * Math.Min(1, Math.Max(0, m.Progress))), bar.Height);
            }
        }

        // ---------------- 命中测试与选区 ----------------

        private sealed class HitResult
        {
            public int Index = -1;
            public ChatMessage Message;
            public Rectangle Bubble;
            public WrapInfo Wrap;
            public bool InText;
        }

        private HitResult HitTest(Point p)
        {
            EnsureMeasured();
            int y = PadY - _scroll;
            int index = 0;
            foreach (var m in _items)
            {
                var wi = GetWrap(m);
                int h = wi.Bubble.Height + MetaHeight;
                bool self = m.Direction == MsgDirection.Out;
                int x = self ? Width - PadX - wi.Bubble.Width : PadX + 42;
                var rect = new Rectangle(x, y, wi.Bubble.Width, wi.Bubble.Height);
                if (rect.Contains(p))
                {
                    return new HitResult
                    {
                        Index = index,
                        Message = m,
                        Bubble = rect,
                        Wrap = wi,
                        InText = m.Kind == MsgKind.Text
                    };
                }
                y += h + BubbleGap;
                index++;
            }
            return null;
        }

        /// <summary>把鼠标点换算成文本字符下标（用于选区锚点/光标）。</summary>
        private int IndexAt(Point p, HitResult hit)
        {
            var wi = hit.Wrap;
            int textX = hit.Bubble.X + 12;
            int textY = hit.Bubble.Y + 10;
            int line = (p.Y - textY) / Math.Max(1, wi.LineHeight);
            if (line < 0) return wi.Starts.Count > 0 ? wi.Starts[0] : 0;
            if (line >= wi.Lines.Count) line = wi.Lines.Count - 1;

            string lineText = wi.Lines[line];
            int rel = Math.Max(0, p.X - textX);
            int best = 0;
            int bestDist = int.MaxValue;
            for (int i = 0; i <= lineText.Length; i++)
            {
                int w = MeasureWidth(lineText.Substring(0, i));
                int d = Math.Abs(w - rel);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            return wi.Starts[line] + best;
        }

        private void StartSelection(HitResult hit, Point p)
        {
            Focus();
            int idx = IndexAt(p, hit);
            if (_selIndex == hit.Index && HasSelection && idx >= SelLo && idx <= SelHi)
            {
                // 在已有选区内点击：保持选区，不重新起选
                return;
            }
            _selIndex = hit.Index;
            _selA = idx;
            _selB = idx;
            _selecting = true;
            Capture = true;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            var hit = HitTest(e.Location);

            if (e.Button == MouseButtons.Right)
            {
                if (hit != null && hit.Message.Kind == MsgKind.File)
                {
                    ShowFileMenu(hit.Message);
                }
                else if (hit != null && hit.Message.Kind == MsgKind.Text)
                {
                    ShowBubbleMenu(hit);
                }
                else
                {
                    ShowEmptyMenu();
                }
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            if (hit != null)
            {
                var m = hit.Message;
                if (m.Kind == MsgKind.File)
                {
                    if (m.Status == MsgStatus.Failed && m.Direction == MsgDirection.Out)
                    {
                        var h = RetryClicked;
                        if (h != null) h(m);
                    }
                    else
                    {
                        var h = FileClicked;
                        if (h != null) h(m);
                    }
                    return;
                }
                if (m.Direction == MsgDirection.Out && m.Status == MsgStatus.Failed)
                {
                    var h = RetryClicked;
                    if (h != null) h(m);
                    return;
                }
                if (hit.InText)
                {
                    StartSelection(hit, e.Location);
                    return;
                }
            }

            // 空白处点击：清除选区并开始拖动滚动
            ClearSelection();
            _dragging = true;
            _stickToBottom = false;
            _dragStartY = e.Y;
            _dragStartScroll = _scroll;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_selecting)
            {
                var hit = HitTest(e.Location);
                if (hit != null && hit.Index == _selIndex && hit.Message.Kind == MsgKind.Text)
                {
                    // 锚点固定，光标随鼠标移动（支持反向拖选）
                    _selB = IndexAt(e.Location, hit);
                    Invalidate();
                }
                return;
            }
            if (_dragging)
            {
                int max = Math.Max(0, ContentHeight - Height);
                _scroll = Math.Max(0, Math.Min(max, _dragStartScroll - (e.Y - _dragStartY) * 2));
                _stickToBottom = _scroll >= max - 4;
                Invalidate();
                return;
            }
            var h = HitTest(e.Location);
            Cursor = h != null ? Cursors.IBeam : Cursors.Default;
            if (h != null && h.Message.Kind == MsgKind.File) Cursor = Cursors.Hand;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_selecting)
            {
                _selecting = false;
                Capture = false;
                if (!HasSelection) ClearSelection();
            }
            _dragging = false;
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            var hit = HitTest(e.Location);
            if (hit == null || hit.Message.Kind != MsgKind.Text) return;
            // 双击选词：以点击处为中心向两侧扩展到空白/换行
            int idx = IndexAt(e.Location, hit);
            string text = hit.Message.Text ?? "";
            if (text.Length == 0) return;
            if (idx > text.Length) idx = text.Length;
            int a = idx;
            while (a > 0 && !IsBoundary(text[a - 1])) a--;
            int b = idx;
            while (b < text.Length && !IsBoundary(text[b])) b++;
            if (b <= a && a < text.Length) b = a + 1;
            _selIndex = hit.Index;
            _selA = a;
            _selB = b;
            Invalidate();
        }

        private static bool IsBoundary(char c)
        {
            return char.IsWhiteSpace(c) || c == '\n' || c == '\r'
                   || "，。、；：？！（）《》“”‘’【】".IndexOf(c) >= 0;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.C)
            {
                if (HasSelection) CopySelection();
                e.Handled = true;
                return;
            }
            if (e.Control && e.KeyCode == Keys.A)
            {
                SelectAllText();
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Escape && HasSelection)
            {
                ClearSelection();
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        private void SelectAllText()
        {
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                if (_items[i].Kind == MsgKind.Text && !string.IsNullOrEmpty(_items[i].Text))
                {
                    _selIndex = i;
                    _selA = 0;
                    _selB = _items[i].Text.Length;
                    Invalidate();
                    return;
                }
            }
        }

        private void ShowBubbleMenu(HitResult hit)
        {
            var menu = new ContextMenuStrip();
            var copySel = new ToolStripMenuItem("复制选中文字", null, (s, e) =>
            {
                if (!CopySelection()) CopyMessage(hit.Message);
            });
            copySel.Enabled = HasSelection && _selIndex == hit.Index;
            menu.Items.Add(copySel);
            menu.Items.Add(new ToolStripMenuItem("复制本条", null, (s, e) => CopyMessage(hit.Message)));
            menu.Items.Add(new ToolStripMenuItem("复制全部会话", null, (s, e) => CopyAll()));
            menu.Show(this, PointToClient(Cursor.Position));
        }

        private void ShowEmptyMenu()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem("复制全部会话", null, (s, e) => CopyAll()));
            menu.Show(this, PointToClient(Cursor.Position));
        }

        /// <summary>文件气泡右键：打开 / 打开所在文件夹 / 复制文件名。</summary>
        private void ShowFileMenu(ChatMessage m)
        {
            bool has = !string.IsNullOrEmpty(m.LocalPath);
            var menu = new ContextMenuStrip();

            var open = new ToolStripMenuItem("打开", null, (s, e) =>
            {
                var h = FileClicked;
                if (h != null) h(m);
            });
            open.Enabled = has;
            menu.Items.Add(open);

            var folder = new ToolStripMenuItem("打开所在文件夹", null, (s, e) =>
            {
                var h = FileFolderClicked;
                if (h != null) h(m);
            });
            folder.Enabled = has;
            menu.Items.Add(folder);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("复制文件名", null, (s, e) =>
                SetClipboard(m.FileName)));
            menu.Show(this, PointToClient(Cursor.Position));
        }
    }
}
