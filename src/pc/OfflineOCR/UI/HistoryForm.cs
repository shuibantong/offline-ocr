using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using OfflineOcr.Core;
using OfflineOcr.Core.Export;

namespace OfflineOcr.UI
{
    /// <summary>识别历史：左侧列表、右侧全文预览，可复制全文、删除单条、清空全部。</summary>
    internal sealed class HistoryForm : Form
    {
        private readonly ListView _list;
        private readonly RichTextBox _preview;
        private readonly Label _info;
        private readonly Label _status;
        private List<HistoryItem> _items = new List<HistoryItem>();

        public HistoryForm()
        {
            Text = "离线OCR - 识别历史";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1040, 660);
            MinimumSize = new Size(860, 540);
            BackColor = Theme.Bg;
            Font = Theme.Ui(9f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var header = new Panel { Dock = DockStyle.Top, Height = 62, BackColor = Color.White };
            header.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
            };
            var title = Theme.MakeLabel("识别历史", 13.5f, Theme.TextMain, true);
            title.Location = new Point(18, 9);
            header.Controls.Add(title);
            var sub = Theme.MakeLabel("本机保存 · 最多保留 " + HistoryStore.Limit + " 条 · 删除/清空只影响记录，不影响已导出文件", 8.5f, Theme.TextSub);
            sub.Location = new Point(20, 36);
            header.Controls.Add(sub);
            _info = Theme.MakeLabel("", 9f, Theme.TextSub);
            _info.AutoSize = false;
            _info.TextAlign = ContentAlignment.MiddleRight;
            _info.Size = new Size(260, 22);
            _info.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _info.Location = new Point(Width - 300, 20);
            header.Controls.Add(_info);
            header.Resize += (s, e) => { _info.Left = header.Width - _info.Width - 24; };

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 12, 14, 8), BackColor = Theme.Bg };

            var split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterDistance = 460,
                SplitterWidth = 8,
                BackColor = Theme.Bg,
                BorderStyle = BorderStyle.None
            };
            split.Resize += (s, e) =>
            {
                try
                {
                    int want = Math.Max(320, (int)(split.Width * 0.45));
                    if (Math.Abs(split.SplitterDistance - want) > 8) split.SplitterDistance = want;
                }
                catch (Exception)
                {
                }
            };

            var leftCard = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(8), BackColor = Theme.Card };
            _list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                HideSelection = false,
                BorderStyle = BorderStyle.None,
                Font = Theme.Ui(9f),
                BackColor = Theme.Card,
                ForeColor = Theme.TextMain
            };
            _list.Columns.Add("时间", 108);
            _list.Columns.Add("标题", 206);
            _list.Columns.Add("来源", 58);
            _list.Columns.Add("页数", 50);
            _list.Columns.Add("字数", 56);
            _list.SelectedIndexChanged += (s, e) => ShowSelected();
            leftCard.Controls.Add(_list);
            split.Panel1.Controls.Add(leftCard);

            var rightCard = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(10), BackColor = Theme.Card };
            _preview = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                Font = new Font("微软雅黑", 10.5f),
                BackColor = Theme.Card,
                ForeColor = Theme.TextMain,
                WordWrap = true,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                DetectUrls = false
            };
            rightCard.Controls.Add(_preview);
            split.Panel2.Controls.Add(rightCard);
            body.Controls.Add(split);

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 58, BackColor = Color.White };
            bottom.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, bottom.Width, 0);
            };

            var flow = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                Width = 600,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Padding = new Padding(0, 11, 12, 8),
                BackColor = Color.Transparent
            };
            var btnClose = Theme.MakeButton("关闭", false, 88);
            btnClose.Click += (s, e) => Close();
            flow.Controls.Add(btnClose);

            var btnClear = Theme.MakeButton("清空历史", false, 104);
            btnClear.Click += (s, e) => ClearAll();
            flow.Controls.Add(btnClear);

            var btnDelete = Theme.MakeButton("删除选中", false, 104);
            btnDelete.Click += (s, e) => DeleteSelected();
            flow.Controls.Add(btnDelete);

            var btnExport = Theme.MakeButton("导出 Word", false, 104);
            btnExport.Click += (s, e) => ExportSelected();
            flow.Controls.Add(btnExport);

            var btnCopy = Theme.MakeButton("复制全文", true, 104);
            btnCopy.Click += (s, e) => CopySelected();
            flow.Controls.Add(btnCopy);

            _status = Theme.MakeLabel("", 9f, Theme.TextSub);
            _status.AutoSize = false;
            _status.AutoEllipsis = true;
            _status.Dock = DockStyle.Fill;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.Padding = new Padding(10, 0, 6, 0);
            bottom.Controls.Add(_status);
            bottom.Controls.Add(flow);

            Controls.Add(body);
            Controls.Add(bottom);
            Controls.Add(header);

            Load += (s, e) => Reload();
        }

        private void Reload()
        {
            _items = HistoryStore.List();
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var it in _items)
            {
                var li = new ListViewItem(it.TimeLocal.ToString("MM-dd HH:mm"));
                li.SubItems.Add(it.Title);
                li.SubItems.Add(it.Source);
                li.SubItems.Add(it.Pages.ToString());
                li.SubItems.Add(it.Chars.ToString());
                li.Tag = it;
                _list.Items.Add(li);
            }
            _list.EndUpdate();
            _info.Text = "共 " + _items.Count + " 条 / 上限 " + HistoryStore.Limit;
            if (_list.Items.Count > 0)
            {
                _list.Items[0].Selected = true;
                ShowSelected();
            }
            else
            {
                _preview.Clear();
                _status.Text = "暂无识别历史：识别图片或 PDF 后会自动记录在这里";
            }
        }

        private HistoryItem SelectedItem()
        {
            if (_list.SelectedItems.Count == 0) return null;
            return _list.SelectedItems[0].Tag as HistoryItem;
        }

        private void ShowSelected()
        {
            var item = SelectedItem();
            if (item == null) return;
            _preview.Text = item.Text;
            _preview.SelectionStart = 0;
            _preview.ScrollToCaret();
            _status.Text = "选中：" + item.Title + " · " + item.Pages + " 页 · " + item.Chars + " 字 · " + item.TimeLocal.ToString("yyyy-MM-dd HH:mm:ss");
        }

        private void CopySelected()
        {
            var item = SelectedItem();
            if (item == null)
            {
                MessageBox.Show(this, "请先在左侧选择一条历史", "离线OCR");
                return;
            }
            bool ok = CopyWithRetry(item.Text);
            _status.Text = ok ? ("已复制《" + item.Title + "》全文，共 " + item.Text.Length + " 字")
                              : "复制失败：剪贴板被其他程序占用，请稍后重试";
            if (!ok) MessageBox.Show(this, "复制失败，剪贴板可能被其他程序占用，请稍后重试。", "离线OCR", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void DeleteSelected()
        {
            var item = SelectedItem();
            if (item == null)
            {
                MessageBox.Show(this, "请先在左侧选择一条历史", "离线OCR");
                return;
            }
            var r = MessageBox.Show(this, "删除这条识别历史？\n\n" + item.Title + "\n" + item.Chars + " 字 · " + item.TimeLocal.ToString("yyyy-MM-dd HH:mm"),
                "离线OCR", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) return;
            HistoryStore.Delete(item.Id);
            Reload();
            _status.Text = "已删除 1 条历史";
        }

        private void ClearAll()
        {
            if (_items.Count == 0)
            {
                MessageBox.Show(this, "识别历史已经是空的", "离线OCR");
                return;
            }
            var r = MessageBox.Show(this, "清空全部识别历史？共 " + _items.Count + " 条。\n\n已导出的 Word / Markdown / JSON 文件不受影响。",
                "离线OCR", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return;
            HistoryStore.Clear();
            Reload();
            _status.Text = "已清空识别历史";
        }

        /// <summary>导出选中历史为 Word（.docx），默认保存到导出目录。</summary>
        private void ExportSelected()
        {
            var item = SelectedItem();
            if (item == null)
            {
                MessageBox.Show(this, "请先在左侧选择一条历史", "离线OCR");
                return;
            }
            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = "导出识别历史为 Word";
                dlg.Filter = "Word 文档 (*.docx)|*.docx";
                dlg.FileName = SafeName(item.Title) + ".docx";
                try { dlg.InitialDirectory = AppPaths.ExportDir; } catch (Exception) { }
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    DocxExporter.ExportText(item.Title, item.Text, dlg.FileName);
                    _status.Text = "已导出 Word：" + dlg.FileName;
                    var r = MessageBox.Show(this, "导出完成：\n" + dlg.FileName + "\n\n是否立即打开？",
                        "离线OCR", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                    if (r == DialogResult.Yes)
                    {
                        try { System.Diagnostics.Process.Start(dlg.FileName); }
                        catch (Exception ex)
                        {
                            MessageBox.Show(this, "无法打开文件：" + ex.Message, "离线OCR", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "导出 Word 失败：" + ex.Message, "离线OCR", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private static string SafeName(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "识别历史";
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            s = s.Trim();
            if (s.Length == 0) return "识别历史";
            return s.Length > 40 ? s.Substring(0, 40) : s;
        }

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
                    System.Threading.Thread.Sleep(150);
                }
            }
            return false;
        }
    }
}
