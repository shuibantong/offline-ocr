using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OfflineOcr.Core;
using OfflineOcr.Core.Export;
using OfflineOcr.Core.Model;
using OfflineOcr.Transfer;

namespace OfflineOcr.UI
{
    internal sealed class MainForm : Form
    {
        private readonly string _modelDir;
        private OcrDocument _doc;
        private string _openPath = "";
        private bool _busy;

        private PictureBox _preview;
        private RichTextBox _structBox;
        private RichTextBox _textBox;
        private RichTextBox _logBox;
        private ComboBox _pageCombo;
        private Label _statusLabel;
        private Label _counterLabel;
        private ProgressBar _bar;
        private TabControl _tabs;
        private readonly List<Button> _exportButtons = new List<Button>();
        private Button _btnChat;
        private ComboBox _modelCombo;
        private CheckBox _chkLayout;

        private static TransferService _transfer;
        private static ChatStore _store;
        private static ChatForm _chat;

        public MainForm() : this("") { }

        public MainForm(string initialFile)
        {
            _modelDir = Path.Combine(AppPaths.ModelsDir, "ppocrv6-small");
            Text = "离线OCR";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(980, 660);
            Size = new Size(1240, 800);
            BackColor = Theme.Bg;
            Font = Theme.Ui(9f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            AllowDrop = true;
            DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += (s, e) =>
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0) RunRecognize(files[0]);
            };
            KeyPreview = true;
            KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.O) { PickFile(); e.Handled = true; }
                else if (e.Control && e.KeyCode == Keys.S) { ExportWord(); e.Handled = true; }
            };
            BuildUi();
            if (initialFile == "--chat")
            {
                Shown += (s, e) => OpenChat();
            }
            else if (!string.IsNullOrEmpty(initialFile) && File.Exists(initialFile))
            {
                Shown += (s, e) => RunRecognize(initialFile);
            }
        }

        // ---------------- 界面 ----------------

        private void BuildUi()
        {
            var header = new Panel { Dock = DockStyle.Top, Height = 74, BackColor = Theme.Primary };
            header.Paint += (s, e) =>
            {
                using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(
                    header.ClientRectangle, Theme.Primary, Theme.PrimaryDark, 25f))
                    e.Graphics.FillRectangle(brush, header.ClientRectangle);
            };

            var logo = new PictureBox { Size = new Size(44, 44), Location = new Point(20, 15), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent };
            try { logo.Image = Icon.ToBitmap(); } catch { }
            header.Controls.Add(logo);

            var title = Theme.MakeLabel("离线OCR", 16f, Color.White, true);
            title.Location = new Point(76, 13);
            header.Controls.Add(title);

            var sub = Theme.MakeLabel("本地识别 · 全程离线 · 局域网互传", 9f, Color.FromArgb(0xD6, 0xE4, 0xF7));
            sub.Location = new Point(78, 44);
            header.Controls.Add(sub);

            _statusLabel = Theme.MakeLabel("就绪", 9.5f, Color.FromArgb(0xE8, 0xF1, 0xFC));
            _statusLabel.AutoSize = false;
            _statusLabel.TextAlign = ContentAlignment.MiddleRight;
            _statusLabel.Size = new Size(460, 24);
            _statusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _statusLabel.Location = new Point(Width - 480, 26);
            header.Controls.Add(_statusLabel);
            header.Resize += (s, e) => { _statusLabel.Left = header.Width - _statusLabel.Width - 20; };

            var toolbar = new Panel { Dock = DockStyle.Top, Height = 54, BackColor = Color.White, Padding = new Padding(14, 9, 14, 9) };
            toolbar.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, toolbar.Height - 1, toolbar.Width, toolbar.Height - 1);
            };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true, BackColor = Color.Transparent };
            toolbar.Controls.Add(flow);

            var btnOpen = Theme.MakeButton("打开文件", true, 108);
            btnOpen.Click += (s, e) => PickFile();
            flow.Controls.Add(btnOpen);

            var btnWord = Theme.MakeButton("导出 Word", false, 108);
            btnWord.Click += (s, e) => ExportWord();
            flow.Controls.Add(btnWord);
            _exportButtons.Add(btnWord);

            var btnExcel = Theme.MakeButton("导出 Excel", false, 108);
            btnExcel.Click += (s, e) => ExportExcel();
            flow.Controls.Add(btnExcel);
            _exportButtons.Add(btnExcel);

            var btnMd = Theme.MakeButton("导出 Markdown", false, 126);
            btnMd.Click += (s, e) => ExportMarkdown();
            flow.Controls.Add(btnMd);
            _exportButtons.Add(btnMd);

            var btnJson = Theme.MakeButton("导出 JSON", false, 108);
            btnJson.Click += (s, e) => ExportJson();
            flow.Controls.Add(btnJson);
            _exportButtons.Add(btnJson);

            flow.Controls.Add(new Panel { Width = 12, Height = 10 });

            _chkLayout = new CheckBox
            {
                Text = "版面理解",
                Checked = true,
                AutoSize = true,
                Font = Theme.Ui(9f),
                ForeColor = Theme.TextMain,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 13, 10, 0)
            };
            flow.Controls.Add(_chkLayout);

            _modelCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 150,
                Font = Theme.Ui(9f),
                Margin = new Padding(0, 4, 8, 0)
            };
            _modelCombo.Items.Add(new ModelItem("ppocrv6-small", "标准模型（更准）"));
            _modelCombo.Items.Add(new ModelItem("ppocrv6-tiny", "轻量模型（更快）"));
            _modelCombo.SelectedIndex = 0;
            _modelCombo.SelectedIndexChanged += (s, e) =>
            {
                var item = _modelCombo.SelectedItem as ModelItem;
                if (item != null) { /* 下次识别生效 */ }
            };
            flow.Controls.Add(_modelCombo);

            _btnChat = Theme.MakeButton("局域网互传", false, 122);
            _btnChat.Click += (s, e) => OpenChat();
            flow.Controls.Add(_btnChat);

            var btnHistory = Theme.MakeButton("识别历史", false, 108);
            btnHistory.Click += (s, e) => OpenHistory();
            flow.Controls.Add(btnHistory);

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 12, 12, 6), BackColor = Theme.Bg };
            Controls.Add(body);
            body.BringToFront();

            var split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterDistance = 520,
                SplitterWidth = 10,
                BackColor = Theme.Bg,
                BorderStyle = BorderStyle.None
            };
            // 高 DPI / 不同窗口宽度下按比例分配，避免右侧文本面板被挤窄、按钮被挤出可视区
            split.Resize += (s, e) =>
            {
                try
                {
                    int want = Math.Max(360, (int)(split.Width * 0.5));
                    if (Math.Abs(split.SplitterDistance - want) > 8) split.SplitterDistance = want;
                }
                catch (Exception)
                {
                }
            };
            split.Panel1.BackColor = Theme.Bg;
            split.Panel2.BackColor = Theme.Bg;
            body.Controls.Add(split);

            var previewCard = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(10), BackColor = Theme.Card };
            _preview = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(0xFA, 0xFB, 0xFD)
            };
            previewCard.Controls.Add(_preview);
            split.Panel1.Controls.Add(previewCard);

            _tabs = new TabControl { Dock = DockStyle.Fill, Font = Theme.Ui(9.5f), Padding = new Point(14, 6) };
            split.Panel2.Controls.Add(_tabs);

            // 结构
            var tabStruct = new TabPage("结构") { BackColor = Theme.Card, Padding = new Padding(8) };
            _structBox = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                Font = Theme.Ui(9.5f),
                BackColor = Theme.Card,
                ForeColor = Theme.TextMain,
                DetectUrls = false
            };
            tabStruct.Controls.Add(_structBox);
            _tabs.TabPages.Add(tabStruct);

            // 文本
            var tabText = new TabPage("文本") { BackColor = Theme.Card, Padding = new Padding(8) };
            var textTop = new Panel { Dock = DockStyle.Top, Height = 46, BackColor = Theme.Card };
            var textFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Color.Transparent,
                Padding = new Padding(2, 4, 2, 4)
            };
            var lblPage = Theme.MakeLabel("页码", 9f, Theme.TextSub);
            lblPage.Margin = new Padding(0, 10, 6, 0);
            textFlow.Controls.Add(lblPage);

            _pageCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 104,
                Font = Theme.Ui(9f),
                Margin = new Padding(0, 7, 10, 0)
            };
            _pageCombo.SelectedIndexChanged += (s, e) => ShowPage(_pageCombo.SelectedIndex);
            textFlow.Controls.Add(_pageCombo);

            var btnCopyPage = Theme.MakeButton("复制本页", false, 96);
            btnCopyPage.Margin = new Padding(0, 0, 8, 0);
            btnCopyPage.Click += (s, e) => CopyCurrentPage();
            textFlow.Controls.Add(btnCopyPage);

            var btnCopyAll = Theme.MakeButton("复制全部", false, 96);
            btnCopyAll.Margin = new Padding(0, 0, 10, 0);
            btnCopyAll.Click += (s, e) => CopyAllPages();
            textFlow.Controls.Add(btnCopyAll);

            _counterLabel = Theme.MakeLabel("", 9f, Theme.TextSub);
            _counterLabel.Margin = new Padding(0, 10, 0, 0);
            textFlow.Controls.Add(_counterLabel);
            textTop.Controls.Add(textFlow);
            tabText.Controls.Add(textTop);

            _textBox = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                Font = new Font("微软雅黑", 10.5f),
                BackColor = Theme.Card,
                ForeColor = Theme.TextMain,
                WordWrap = true,
                ScrollBars = RichTextBoxScrollBars.Vertical
            };
            tabText.Controls.Add(_textBox);
            _textBox.BringToFront();
            _tabs.TabPages.Add(tabText);

            // 日志
            var tabLog = new TabPage("日志") { BackColor = Theme.Card, Padding = new Padding(8) };
            _logBox = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                Font = Theme.Mono(9f),
                BackColor = Color.FromArgb(0xFB, 0xFC, 0xFE),
                ForeColor = Theme.TextSub
            };
            tabLog.Controls.Add(_logBox);
            _tabs.TabPages.Add(tabLog);

            var status = new Panel { Dock = DockStyle.Bottom, Height = 36, BackColor = Color.White };
            status.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, status.Width, 0);
            };
            _bar = new ProgressBar { Style = ProgressBarStyle.Marquee, Visible = false, Width = 160, Height = 10, Left = 16, Top = 13 };
            status.Controls.Add(_bar);
            var ver = Theme.MakeLabel("v1.0 · 目标机 Windows 7 SP1 x64 / .NET Framework 4.8", 8.5f, Theme.TextSub);
            ver.Location = new Point(16, 11);
            status.Controls.Add(ver);
            Controls.Add(status);

            // Dock 布局以 z-order 反向生效：最后加入者取得最外边缘，Fill 需排在最内层
            var topHost = new Panel { Dock = DockStyle.Top, Height = 74 + 54, BackColor = Theme.Primary };
            topHost.Controls.Add(toolbar);
            topHost.Controls.Add(header);
            Controls.Add(topHost);
            Controls.SetChildIndex(topHost, Controls.Count - 1);
            Controls.SetChildIndex(status, Controls.Count - 2);
        }

        private sealed class ModelItem
        {
            public readonly string Dir;
            public readonly string Label;
            public ModelItem(string dir, string label) { Dir = dir; Label = label; }
            public override string ToString() { return Label; }
        }

        // ---------------- 识别流程 ----------------

        private void PickFile()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "打开图片或 PDF";
                dlg.Filter = "支持的文件|*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|PDF 文件|*.pdf|图片|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                RunRecognize(dlg.FileName);
            }
        }

        private async void RunRecognize(string path)
        {
            if (_busy) return;
            if (!File.Exists(path)) { MessageBox.Show(this, "文件不存在", "离线OCR"); return; }
            _busy = true;
            SetBusy(true, "正在加载模型…");
            Log("开始处理：" + path);
            _openPath = path;
            var item = _modelCombo.SelectedItem as ModelItem;
            string modelDir = Path.Combine(AppPaths.ModelsDir, item != null ? item.Dir : "ppocrv6-small");
            bool useLayout = _chkLayout.Checked;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var doc = await Task.Run(() =>
                {
                    var proc = new DocumentProcessor(modelDir, useLayout);
                    try
                    {
                        return proc.Process(path,
                            p => BeginInvoke(new Action(() => SetBusy(true, p.Message))),
                            s => BeginInvoke(new Action(() => Log(s))),
                            CancellationToken.None);
                    }
                    finally { proc.Dispose(); }
                });
                if (_doc != null) { _preview.Image = null; _doc.DisposeImages(); }
                _doc = doc;
                sw.Stop();
                Log("完成，用时 " + sw.Elapsed.TotalSeconds.ToString("F1") + " 秒，共 " + doc.Pages.Count + " 页");
                BindDocument();
                try
                {
                    string src = Path.GetExtension(path).ToLowerInvariant() == ".pdf" ? "PDF" : "图片";
                    HistoryStore.Add(doc, src, "");
                    Log("已记录到识别历史（" + src + "，" + doc.Pages.Count + " 页）");
                }
                catch (Exception hex)
                {
                    Log("写识别历史失败：" + hex.Message);
                }
                SetBusy(false, "识别完成 · " + doc.Pages.Count + " 页 · " + sw.Elapsed.TotalSeconds.ToString("F1") + " 秒");
            }
            catch (Exception ex)
            {
                Log("错误：" + ex);
                SetBusy(false, "识别失败");
                MessageBox.Show(this, ex.Message, "识别失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { _busy = false; }
        }

        private void BindDocument()
        {
            _pageCombo.Items.Clear();
            for (int i = 0; i < _doc.Pages.Count; i++) _pageCombo.Items.Add("第 " + (i + 1) + " 页");
            if (_pageCombo.Items.Count > 0) _pageCombo.SelectedIndex = 0;
            _structBox.Text = BuildStructureText();
            foreach (var b in _exportButtons) b.Enabled = true;
            Text = "离线OCR - " + Path.GetFileName(_openPath);
        }

        private void ShowPage(int index)
        {
            if (_doc == null || index < 0 || index >= _doc.Pages.Count) return;
            var page = _doc.Pages[index];
            if (index < _doc.Previews.Count && _doc.Previews[index] != null) _preview.Image = _doc.Previews[index];
            _textBox.Text = page.TabText();
            _counterLabel.Text = "本页 " + CountChars(page.TabText()) + " 字";
        }

        private static int CountChars(string s)
        {
            int n = 0;
            foreach (char c in s) if (!char.IsWhiteSpace(c)) n++;
            return n;
        }

        private string BuildStructureText()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < _doc.Pages.Count; i++)
            {
                var p = _doc.Pages[i];
                if (i > 0) sb.AppendLine();
                sb.AppendLine("第 " + (i + 1) + " 页 · " + p.WidthPx + "×" + p.HeightPx + " · 版心 " + p.ContentBox);
                if (p.Regions.Count > 0)
                {
                    sb.AppendLine(string.Format("  版面区域 {0} 个（{1}ms，{2}）",
                        p.Regions.Count, p.LayoutMs,
                        p.ReadingOrderApplied ? "已按阅读顺序重排" : "未重排"));
                    foreach (var r in p.Regions)
                    {
                        sb.AppendLine(string.Format("    [{0,2}] {1,-14} 置信 {2:F2}  {3}{4}",
                            r.Order, r.KindName, r.Score, r.Box,
                            r.Relabeled ? "（守卫改写：" + Core.Layout.LayoutDetector.KindName(r.OriginKind) + "）" : ""));
                    }
                }
                int np = 1, nt = 1, nf = 1;
                foreach (var el in p.Elements)
                {
                    var fe = el as FigureElement;
                    if (fe != null)
                    {
                        var fig = fe.Figure;
                        string cap = string.IsNullOrEmpty(fig.Caption) ? "" : "  图注：" + fig.Caption;
                        sb.AppendLine(string.Format("  插图{0}  {1}×{2}px  {3}{4}",
                            nf++, fig.Image != null ? fig.Image.Width : 0, fig.Image != null ? fig.Image.Height : 0,
                            fig.Box, cap));
                        continue;
                    }
                    var pe = el as ParagraphElement;
                    if (pe != null)
                    {
                        var b = pe.Para;
                        sb.AppendLine(string.Format("  段落{0}  {1}  {2}磅  行距{3}磅  缩进{4}字  {5}行",
                            np++, AlignName(b.Align), b.FontPt, b.LineSpacingPt, b.IndentChars, b.Lines.Count));
                        string head = b.JoinedText();
                        if (head.Length > 46) head = head.Substring(0, 46) + "…";
                        sb.AppendLine("        " + head);
                        continue;
                    }
                    var te = el as TableElement;
                    if (te != null)
                    {
                        var t = te.Table;
                        int merged = 0;
                        foreach (var cell in t.Cells)
                            if (cell.RowSpan > 1 || cell.ColSpan > 1) merged++;
                        sb.AppendLine(string.Format("  表格{0}  {1} 行 × {2} 列  合并单元格 {3} 个",
                            nt++, t.Rows, t.Cols, merged));
                        for (int r = 0; r < t.Rows; r++)
                        {
                            var cells = new List<string>();
                            for (int c = 0; c < t.Cols; c++)
                            {
                                var cell = t.CellAt(r, c);
                                if (cell != null && cell.Row == r && cell.Col == c) cells.Add(cell.Text);
                            }
                            sb.AppendLine("        " + string.Join(" | ", cells.ToArray()));
                        }
                    }
                }
            }
            return sb.ToString();
        }

        private static string AlignName(TextAlign a)
        {
            switch (a)
            {
                case TextAlign.Center: return "居中";
                case TextAlign.Right: return "右对齐";
                case TextAlign.Justify: return "两端对齐";
                default: return "左对齐";
            }
        }

        // ---------------- 复制 ----------------

        private static bool CopyWithRetry(string text)
        {
            for (int i = 0; i < 2; i++)
            {
                try
                {
                    if (string.IsNullOrEmpty(text)) return false;
                    Clipboard.SetDataObject(text, true, 6, 200);
                    return true;
                }
                catch (Exception)
                {
                    Thread.Sleep(150);
                }
            }
            return false;
        }

        private void CopyCurrentPage()
        {
            if (_doc == null) { MessageBox.Show(this, "请先识别文件", "离线OCR"); return; }
            int i = _pageCombo.SelectedIndex;
            if (i < 0 || i >= _doc.Pages.Count) return;
            string text = _doc.Pages[i].TabText();
            int chars = CountChars(text);
            bool ok = CopyWithRetry(text);
            _statusLabel.Text = ok ? ("已复制第 " + (i + 1) + " 页，共 " + chars + " 字")
                                   : "复制失败：剪贴板被占用";
            if (!ok) MessageBox.Show(this, "复制失败，剪贴板可能被其他程序占用，请稍后重试。", "离线OCR", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void CopyAllPages()
        {
            if (_doc == null) { MessageBox.Show(this, "请先识别文件", "离线OCR"); return; }
            var sb = new StringBuilder();
            for (int i = 0; i < _doc.Pages.Count; i++)
            {
                if (i > 0) sb.Append("\n\n");
                sb.Append(_doc.Pages[i].TabText());
            }
            string text = sb.ToString();
            int chars = CountChars(text);
            bool ok = CopyWithRetry(text);
            _statusLabel.Text = ok ? ("已复制全部 " + _doc.Pages.Count + " 页，共 " + chars + " 字")
                                   : "复制失败：剪贴板被占用";
            if (!ok) MessageBox.Show(this, "复制失败，剪贴板可能被其他程序占用，请稍后重试。", "离线OCR", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // ---------------- 导出 ----------------

        private void ExportWord()
        {
            if (_doc == null) { MessageBox.Show(this, "请先识别文件", "离线OCR"); return; }
            string name = Path.GetFileNameWithoutExtension(_openPath) + ".docx";
            using (var dlg = new SaveFileDialog())
            {
                dlg.Filter = "Word 文档|*.docx";
                dlg.FileName = name;
                dlg.InitialDirectory = AppPaths.ExportDir;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    DocxExporter.Export(_doc, dlg.FileName);
                    _statusLabel.Text = "已导出 Word：" + Path.GetFileName(dlg.FileName);
                    if (MessageBox.Show(this, "导出完成：\n" + dlg.FileName + "\n\n是否立即打开？", "离线OCR",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                        ShellOpen(dlg.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "导出失败：" + ex.Message, "离线OCR", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void ExportExcel()
        {
            if (_doc == null) { MessageBox.Show(this, "请先识别文件", "离线OCR"); return; }
            string name = Path.GetFileNameWithoutExtension(_openPath) + ".xlsx";
            using (var dlg = new SaveFileDialog())
            {
                dlg.Filter = "Excel 工作簿|*.xlsx";
                dlg.FileName = name;
                dlg.InitialDirectory = AppPaths.ExportDir;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    XlsxExporter.Export(_doc, dlg.FileName);
                    _statusLabel.Text = "已导出 Excel：" + Path.GetFileName(dlg.FileName);
                    if (MessageBox.Show(this, "导出完成：\n" + dlg.FileName + "\n\n是否立即打开？", "离线OCR",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                        ShellOpen(dlg.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "导出失败：" + ex.Message, "离线OCR", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void ExportMarkdown()
        {
            if (_doc == null) { MessageBox.Show(this, "请先识别文件", "离线OCR"); return; }
            string name = Path.GetFileNameWithoutExtension(_openPath) + ".md";
            using (var dlg = new SaveFileDialog())
            {
                dlg.Filter = "Markdown 文档|*.md";
                dlg.FileName = name;
                dlg.InitialDirectory = AppPaths.ExportDir;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    MarkdownExporter.Export(_doc, dlg.FileName);
                    _statusLabel.Text = "已导出 Markdown：" + Path.GetFileName(dlg.FileName);
                    if (MessageBox.Show(this, "导出完成：\n" + dlg.FileName + "\n插图目录：" + Path.GetFileNameWithoutExtension(dlg.FileName) + "_images\n\n是否立即打开？",
                        "离线OCR", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                        ShellOpen(dlg.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "导出失败：" + ex.Message, "离线OCR", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void ExportJson()
        {
            if (_doc == null) { MessageBox.Show(this, "请先识别文件", "离线OCR"); return; }
            string name = Path.GetFileNameWithoutExtension(_openPath) + ".json";
            using (var dlg = new SaveFileDialog())
            {
                dlg.Filter = "JSON 文件|*.json";
                dlg.FileName = name;
                dlg.InitialDirectory = AppPaths.ExportDir;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    JsonExporter.Export(_doc, dlg.FileName);
                    _statusLabel.Text = "已导出 JSON：" + Path.GetFileName(dlg.FileName);
                    if (MessageBox.Show(this, "导出完成：\n" + dlg.FileName + "\n\n是否立即打开？", "离线OCR",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                        ShellOpen(dlg.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "导出失败：" + ex.Message, "离线OCR", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        /// <summary>用系统默认程序打开文件；文件不存在时打开所在目录。</summary>
        internal static void ShellOpen(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
                    return;
                }
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else
                    MessageBox.Show("文件已不存在：" + path, "离线OCR");
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法打开：" + ex.Message, "离线OCR");
            }
        }

        // ---------------- 识别历史 ----------------

        private void OpenHistory()
        {
            using (var f = new HistoryForm())
            {
                f.ShowDialog(this);
            }
        }

        // ---------------- 互传 ----------------

        private void OpenChat()
        {
            if (_transfer == null)
            {
                _store = new ChatStore(AppPaths.ChatDbPath);
                _transfer = new TransferService(_store);
                _transfer.Start();
            }
            if (_chat == null || _chat.IsDisposed)
            {
                _chat = new ChatForm(_transfer);
            }
            _chat.Show(this);
            _chat.BringToFront();
            _chat.Focus();
        }

        private void SetBusy(bool busy, string text)
        {
            _bar.Visible = busy;
            _statusLabel.Text = text;
            Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
            _btnChat.Enabled = true;
        }

        private void Log(string line)
        {
            _logBox.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + line + Environment.NewLine);
            _logBox.ScrollToCaret();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_chat != null && !_chat.IsDisposed) _chat.Close();
            if (_transfer != null) { _transfer.Dispose(); _transfer = null; }
            base.OnFormClosing(e);
        }
    }
}
