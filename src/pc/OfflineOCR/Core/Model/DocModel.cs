using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;

namespace OfflineOcr.Core.Model
{
    internal enum TextAlign
    {
        Left = 0,
        Center = 1,
        Right = 2,
        Justify = 3
    }

    /// <summary>OCR 得到的一行文本（含几何与墨迹度量）。</summary>
    internal sealed class OcrLine
    {
        public Quad Quad;
        public RectF Box;
        public string Text = "";
        public float Score;
        /// <summary>该行墨迹中位高度（像素），用于字号估算。</summary>
        public float InkHeightPx;
        /// <summary>红墨占比（0~1），用于识别红头与印章。</summary>
        public float RedRatio;
        /// <summary>估算字号（磅），由墨迹高度换算。</summary>
        public float FontPt;

        public RectF Bounds { get { return Quad != null ? Quad.Bounds : Box; } }
    }

    /// <summary>一个自然段（同一版式属性的若干行）。</summary>
    internal sealed class ParaBlock
    {
        public List<OcrLine> Lines = new List<OcrLine>();
        public TextAlign Align = TextAlign.Left;
        public float FontPt = 12f;
        /// <summary>首行缩进字符数（0 表示无缩进）。</summary>
        public float IndentChars;
        /// <summary>行距（磅，精确值）。</summary>
        public float LineSpacingPt;
        /// <summary>是否标题（居中且字号大于正文，或独立大字号行）。</summary>
        public bool IsHeading;
        /// <summary>是否退化为单行居中的居中段落（如标题）。</summary>
        public bool IsCentered;
        /// <summary>标题级别：0 正文，1 一级标题，2 二级标题（由版面区域类别给出）。</summary>
        public int HeadingLevel;

        public RectF Box
        {
            get
            {
                if (Lines.Count == 0) return new RectF();
                var b = Lines[0].Bounds;
                for (int i = 1; i < Lines.Count; i++)
                {
                    var r = Lines[i].Bounds;
                    b = RectF.FromLTRB(Math.Min(b.Left, r.Left), Math.Min(b.Top, r.Top),
                        Math.Max(b.Right, r.Right), Math.Max(b.Bottom, r.Bottom));
                }
                return b;
            }
        }

        public string Text()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < Lines.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append(Lines[i].Text);
            }
            return sb.ToString();
        }

        public string JoinedText()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < Lines.Count; i++)
            {
                if (i > 0)
                {
                    // 中文换行处直接拼接；英文单词之间补空格
                    char prev = sb.Length > 0 ? sb[sb.Length - 1] : ' ';
                    char next = Lines[i].Text.Length > 0 ? Lines[i].Text[0] : ' ';
                    if (IsAsciiWord(prev) && IsAsciiWord(next)) sb.Append(' ');
                }
                sb.Append(Lines[i].Text);
            }
            return sb.ToString();
        }

        private static bool IsAsciiWord(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
        }
    }

    internal sealed class TableCell
    {
        public int Row;
        public int Col;
        public int RowSpan = 1;
        public int ColSpan = 1;
        public string Text = "";
        public TextAlign Align = TextAlign.Center;
        public float FontPt = 10.5f;
        public RectF Box;
    }

    internal sealed class OcrTable
    {
        public RectF Box;
        public int Rows;
        public int Cols;
        public float[] ColEdges = new float[0];   // 列分隔线 x（长度 Cols+1）
        public float[] RowEdges = new float[0];   // 行分隔线 y（长度 Rows+1）
        public List<TableCell> Cells = new List<TableCell>();

        public TableCell CellAt(int row, int col)
        {
            foreach (var c in Cells)
            {
                if (row >= c.Row && row < c.Row + c.RowSpan && col >= c.Col && col < c.Col + c.ColSpan)
                    return c;
            }
            return null;
        }
    }

    internal abstract class PageElement
    {
        public RectF Box;
    }

    internal sealed class ParagraphElement : PageElement
    {
        public ParaBlock Para;
    }

    internal sealed class TableElement : PageElement
    {
        public OcrTable Table;
    }

    /// <summary>从页面裁出的插图（版面模型判为 figure 且通过文字守卫）。</summary>
    internal sealed class Figure
    {
        public Bitmap Image;
        public RectF Box;
        /// <summary>邻近图注文字（可能为空）。</summary>
        public string Caption = "";
        /// <summary>导出时写入的相对/绝对路径（供 Markdown 引用）。</summary>
        public string SavedPath;
        public int Index;

        public void Dispose()
        {
            if (Image != null) { Image.Dispose(); Image = null; }
        }
    }

    internal sealed class FigureElement : PageElement
    {
        public Figure Figure;
    }

    /// <summary>单页识别结果。</summary>
    internal sealed class PageDoc
    {
        public int PageIndex;
        public int WidthPx;
        public int HeightPx;
        /// <summary>估算的页面分辨率（用于像素→磅换算）。</summary>
        public float Dpi = 200f;
        public List<PageElement> Elements = new List<PageElement>();
        public List<OcrLine> Lines = new List<OcrLine>();
        public string ImagePath;
        /// <summary>版面区域（已按阅读顺序编号）；模型不可用时为空。</summary>
        public List<Layout.LayoutRegion> Regions = new List<Layout.LayoutRegion>();
        /// <summary>版面分析耗时（毫秒）。</summary>
        public long LayoutMs;
        /// <summary>是否已按版面区域重排阅读顺序。</summary>
        public bool ReadingOrderApplied;

        public float PxToPt { get { return 72f / Dpi; } }

        /// <summary>版心（正文文字左右边界）。</summary>
        public RectF ContentBox;

        public string PlainText()
        {
            var sb = new StringBuilder();
            AppendPlain(sb, false);
            return sb.ToString();
        }

        /// <summary>制表符分隔文本：表格行用 \t 分隔单元格，粘贴到 Excel 可直接分列。</summary>
        public string TabText()
        {
            var sb = new StringBuilder();
            AppendPlain(sb, true);
            return sb.ToString();
        }

        private void AppendPlain(StringBuilder sb, bool tabs)
        {
            for (int i = 0; i < Elements.Count; i++)
            {
                var pe = Elements[i] as ParagraphElement;
                if (pe != null)
                {
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(pe.Para.JoinedText());
                    continue;
                }
                var te = Elements[i] as TableElement;
                if (te != null)
                {
                    var t = te.Table;
                    for (int r = 0; r < t.Rows; r++)
                    {
                        var vals = new List<string>();
                        for (int c = 0; c < t.Cols; c++)
                        {
                            var cell = t.CellAt(r, c);
                            if (cell == null) { vals.Add(""); continue; }
                            if (cell.Row == r && cell.Col == c) vals.Add(cell.Text);
                        }
                        sb.Append('\n');
                        sb.Append(tabs ? string.Join("\t", vals.ToArray()) : string.Join(" ", vals.ToArray()));
                    }
                }
            }
        }
    }

    internal sealed class OcrDocument
    {
        public string SourcePath = "";
        public string Title = "";
        public List<PageDoc> Pages = new List<PageDoc>();
        /// <summary>每页预览缩略图（与 Pages 对应，供界面显示）。</summary>
        public List<Bitmap> Previews = new List<Bitmap>();

        public string AllText()
        {
            var sb = new StringBuilder();
            foreach (var p in Pages)
            {
                if (sb.Length > 0) sb.Append("\n\n");
                sb.Append(p.PlainText());
            }
            return sb.ToString();
        }

        /// <summary>释放插图位图与预览图（重新识别前调用）。</summary>
        public void DisposeImages()
        {
            foreach (var p in Pages)
            {
                foreach (var el in p.Elements)
                {
                    var fe = el as FigureElement;
                    if (fe != null && fe.Figure != null) fe.Figure.Dispose();
                }
            }
            foreach (var b in Previews) if (b != null) b.Dispose();
            Previews.Clear();
        }
    }
}
