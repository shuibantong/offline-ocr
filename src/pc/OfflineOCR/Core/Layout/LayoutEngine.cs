using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using OfflineOcr.Core.Imaging;
using OfflineOcr.Core.Model;

namespace OfflineOcr.Core.Layout
{
    /// <summary>版面分析：行归并→段落→对齐/字号/缩进/行距→表格结构还原。</summary>
    internal sealed class LayoutEngine
    {
        /// <summary>汉字墨迹高度与字号的换算比例（宋体/黑体，按实测标定）。</summary>
        private const float GlyphRatio = 0.90f;

        private readonly float _dpi;

        public LayoutEngine(float dpi)
        {
            _dpi = dpi <= 0 ? 150f : dpi;
        }

        public float Dpi { get { return _dpi; } }

        public PageDoc Analyze(Bitmap page, List<OcrLine> lines, int pageIndex)
        {
            var doc = new PageDoc
            {
                PageIndex = pageIndex,
                WidthPx = page.Width,
                HeightPx = page.Height,
                Dpi = _dpi
            };
            var ink = new InkAnalyzer(page);

            // 1) 逐行测量墨迹（分黑/红掩码）
            foreach (var l in lines) EnrichLine(l, ink);

            // 2) 丢弃印章造成的伪文字行
            var kept = new List<OcrLine>();
            foreach (var l in lines)
            {
                if (l.Bounds.H <= 0 || l.Bounds.W <= 0) continue;
                if (l.RedRatio > 0.45f && l.Score < 0.88f) continue; // 红章内文字
                kept.Add(l);
            }

            // 3) 表格识别（基于墨迹框线，与文字行无关）
            var tables = DetectTables(ink, page, kept);
            var inTable = new List<RectF>();
            foreach (var t in tables) inTable.Add(t.Box.Inflate(-2));

            // 4) 表格外文字 → 段落
            var free = new List<OcrLine>();
            foreach (var l in kept)
            {
                bool inside = false;
                foreach (var r in inTable)
                {
                    if (r.IntersectionArea(l.Bounds) > 0.55f * l.Bounds.W * l.Bounds.H) { inside = true; break; }
                }
                if (!inside) free.Add(l);
            }

            var bodySize = EstimateBodySize(free);
            var content = EstimateContentBox(free, bodySize);

            var blocks = GroupParagraphs(free, bodySize, content);
            foreach (var b in blocks)
            {
                ClassifyAlignment(b, content, bodySize);
                MeasureSpacing(b);
                MeasureIndent(b, bodySize);
            }

            // 5) 表格单元格文字
            foreach (var t in tables) FillTableText(t, kept);

            // 6) 按纵向顺序合并元素
            var elements = new List<PageElement>();
            foreach (var b in blocks)
            {
                elements.Add(new ParagraphElement { Box = b.Box, Para = b });
            }
            foreach (var t in tables)
            {
                elements.Add(new TableElement { Box = t.Box, Table = t });
            }
            elements = elements.OrderBy(e => e.Box.Top).ThenBy(e => e.Box.Left).ToList();
            doc.Elements = elements;
            doc.ContentBox = content;
            doc.Lines = kept;
            return doc;
        }

        private void EnrichLine(OcrLine l, InkAnalyzer ink)
        {
            var st = ink.Measure(l.Quad);
            l.RedRatio = st.RedRatio;
            float px;
            if (st.RedRatio > 0.82f)
            {
                // 纯红字（红头）：红/黑两种掩码分别测量后择优
                px = Math.Max(st.DarkHeight, st.RedHeight);
            }
            else
            {
                // 黑字压红章（落款、日期等）：只按黑色墨迹带测量，红章不参与
                px = st.DarkHeight;
            }
            l.InkHeightPx = px;
            if (px <= 0) px = l.Bounds.H * 0.72f;
            float pt = px * 72f / _dpi / GlyphRatio;
            l.FontPt = SnapFontSize(pt);
        }

        /// <summary>字号吸附到 0.5 磅，避免浮点抖动。</summary>
        internal static float SnapFontSize(float pt)
        {
            if (pt < 3f) pt = 3f;
            if (pt > 120f) pt = 120f;
            return (float)(Math.Round(pt * 2) / 2.0);
        }

        private float EstimateBodySize(List<OcrLine> lines)
        {
            if (lines.Count == 0) return 12f;
            // 按字符数加权取众数（正文占绝大多数）
            var weights = new Dictionary<float, float>();
            foreach (var l in lines)
            {
                float w = Math.Max(1, l.Text.Length);
                float key = l.FontPt;
                if (!weights.ContainsKey(key)) weights[key] = 0;
                weights[key] += w;
            }
            float best = 12f, bestW = -1;
            foreach (var kv in weights)
            {
                if (kv.Value > bestW) { bestW = kv.Value; best = kv.Key; }
            }
            return best;
        }

        private RectF EstimateContentBox(List<OcrLine> lines, float bodySize)
        {
            var body = lines.Where(l => Math.Abs(l.FontPt - bodySize) <= 1.2f && l.Text.Length >= 4).ToList();
            if (body.Count == 0) body = lines;
            if (body.Count == 0) return new RectF(0, 0, 100, 100);
            var lefts = body.Select(l => l.Bounds.Left).OrderBy(v => v).ToList();
            var rights = body.Select(l => l.Bounds.Right).OrderBy(v => v).ToList();
            float left = Geo.Percentile(lefts, 0.10f);
            float right = Geo.Percentile(rights, 0.90f);
            if (right - left < 50) { left = lefts.First(); right = rights.Last(); }
            return RectF.FromLTRB(left, 0, right, 0);
        }

        private List<ParaBlock> GroupParagraphs(List<OcrLine> lines, float bodySize, RectF content)
        {
            var result = new List<ParaBlock>();
            var sorted = lines.OrderBy(l => l.Bounds.Top).ThenBy(l => l.Bounds.Left).ToList();
            var used = new bool[sorted.Count];
            for (int i = 0; i < sorted.Count; i++)
            {
                if (used[i]) continue;
                var block = new ParaBlock();
                block.Lines.Add(sorted[i]);
                used[i] = true;
                var cur = sorted[i];

                int guard = 0;
                while (guard++ < 300)
                {
                    int best = -1;
                    float bestGap = float.MaxValue;
                    float h = Math.Max(1f, cur.Bounds.H);
                    for (int j = 0; j < sorted.Count; j++)
                    {
                        if (used[j]) continue;
                        var cand = sorted[j];
                        if (cand.Bounds.Top < cur.Bounds.Top - 2) continue;
                        float gap = cand.Bounds.Top - cur.Bounds.Bottom;
                        if (gap > h * 1.30f || gap < -h * 0.55f) continue;
                        if (Math.Abs(cand.FontPt - cur.FontPt) > Math.Max(1.5f, cur.FontPt * 0.22f)) continue;
                        float overlap = Math.Min(cur.Bounds.Right, cand.Bounds.Right) - Math.Max(cur.Bounds.Left, cand.Bounds.Left);
                        if (overlap < Math.Min(cur.Bounds.W, cand.Bounds.W) * 0.25f) continue;
                        if (gap < bestGap) { bestGap = gap; best = j; }
                    }
                    if (best < 0) break;

                    var nb = sorted[best];
                    float em = cur.InkHeightPx > 0 ? cur.InkHeightPx / GlyphRatio : cur.Bounds.H * 1.15f;
                    // 上一行提前结束（未到版心右界）→ 本段结束
                    bool prevShort = cur.Bounds.Right < content.Right - em * 1.2f;
                    if (prevShort && cur.Bounds.W < content.W * 0.95f) break;
                    float delta = nb.Bounds.Left - cur.Bounds.Left;
                    // 相对上一行明显右移（首行缩进）→ 新段
                    if (delta > em * 1.2f) break;

                    block.Lines.Add(nb);
                    used[best] = true;
                    cur = nb;
                }
                block.FontPt = block.Lines.GroupBy(l => l.FontPt)
                    .OrderByDescending(g => g.Count()).First().Key;
                result.Add(block);
            }
            return result;
        }

        /// <summary>
        /// 对齐判定：居中必须同时满足"宽度明显小于版心 + 左右留白均非零 + 中线偏差极小"，
        /// 满宽两端对齐的正文永远不会被判成居中。
        /// </summary>
        internal void ClassifyAlignment(ParaBlock b, RectF content, float bodySize)
        {
            // 首行缩进会缩短第一行宽度，用其余行判断版式更准
            var refLines = b.Lines.Count >= 2 ? b.Lines.Skip(1).ToList() : b.Lines;
            var box = refLines[0].Bounds;
            for (int i = 1; i < refLines.Count; i++)
            {
                var r = refLines[i].Bounds;
                box = RectF.FromLTRB(Math.Min(box.Left, r.Left), Math.Min(box.Top, r.Top),
                    Math.Max(box.Right, r.Right), Math.Max(box.Bottom, r.Bottom));
            }
            float cw = Math.Max(1f, content.W);
            float leftMargin = box.Left - content.Left;
            float rightMargin = content.Right - box.Right;
            float centerOffset = Math.Abs(box.CenterX - (content.Left + content.Right) / 2f);
            float widthRatio = box.W / cw;

            b.Align = TextAlign.Left;
            b.IsCentered = false;
            b.IsHeading = false;

            if (b.FontPt >= bodySize * 1.12f)
            {
                // 标题类：字号明显大于正文
                if (widthRatio < 0.86f && leftMargin > cw * 0.04f && rightMargin > cw * 0.04f
                    && centerOffset < cw * 0.035f)
                {
                    b.Align = TextAlign.Center;
                    b.IsCentered = true;
                    b.IsHeading = true;
                }
                return;
            }

            bool tinyLeft = leftMargin < cw * 0.05f;
            bool tinyRight = rightMargin < cw * 0.05f;

            if (widthRatio < 0.82f && leftMargin > cw * 0.06f && rightMargin > cw * 0.06f
                && centerOffset < cw * 0.02f)
            {
                b.Align = TextAlign.Center;
                b.IsCentered = true;
                return;
            }

            if (tinyRight && leftMargin > cw * 0.18f)
            {
                b.Align = TextAlign.Right;
                return;
            }

            if (b.Lines.Count >= 2 && widthRatio > 0.88f)
            {
                b.Align = TextAlign.Justify;
                return;
            }

            b.Align = TextAlign.Left;
        }

        private void MeasureSpacing(ParaBlock b)
        {
            if (b.Lines.Count >= 2)
            {
                var gaps = new List<float>();
                for (int i = 1; i < b.Lines.Count; i++)
                    gaps.Add(b.Lines[i].Bounds.Bottom - b.Lines[i - 1].Bounds.Bottom);
                float g = Geo.Median(gaps);
                b.LineSpacingPt = (float)(Math.Round(g * 72f / _dpi * 2) / 2.0);
            }
            if (b.LineSpacingPt <= 0) b.LineSpacingPt = (float)Math.Round(b.FontPt * 1.8 * 2) / 2f;
        }

        private void MeasureIndent(ParaBlock b, float bodySize)
        {
            b.IndentChars = 0;
            if (b.Lines.Count < 2) return;
            if (b.Align == TextAlign.Center || b.Align == TextAlign.Right) return;
            var first = b.Lines[0].Bounds;
            float restLeft = b.Lines.Skip(1).Min(l => l.Bounds.Left);
            float em = b.FontPt * _dpi / 72f;
            if (em <= 0) return;
            float diff = first.Left - restLeft;
            if (diff < em * 0.55f) return;
            float chars = diff / em;
            float snapped = (float)Math.Round(chars);
            if (snapped >= 1 && snapped <= 4 && Math.Abs(chars - snapped) < 0.45f)
                b.IndentChars = snapped;
            else
                b.IndentChars = (float)Math.Round(chars * 2) / 2f;
        }

        // ---------------- 表格 ----------------

        private List<OcrTable> DetectTables(InkAnalyzer ink, Bitmap page, List<OcrLine> lines)
        {
            var result = new List<OcrTable>();
            float W = page.Width, H = page.Height;
            var hs = ink.ScanHorizontalLines(W * 0.22f, 8);
            var vs = ink.ScanVerticalLines(H * 0.015f, 8);
            if (hs.Count < 2 || vs.Count < 2) return result;

            hs = hs.OrderBy(r => r.Y1).ToList();
            var usedH = new bool[hs.Count];
            for (int i = 0; i < hs.Count; i++)
            {
                if (usedH[i]) continue;
                var group = new List<int> { i };
                float x1 = hs[i].X1, x2 = hs[i].X2;
                float prevY = hs[i].Y1;
                for (int j = i + 1; j < hs.Count; j++)
                {
                    if (usedH[j]) continue;
                    var r = hs[j];
                    float ov = Math.Min(x2, r.X2) - Math.Max(x1, r.X1);
                    float minW = Math.Min(x2 - x1, r.X2 - r.X1);
                    if (minW <= 0) continue;
                    if (ov / minW < 0.7f) continue;
                    if (r.Y1 - prevY > H * 0.06f) break;
                    group.Add(j);
                    prevY = r.Y1;
                    x1 = Math.Min(x1, r.X1);
                    x2 = Math.Max(x2, r.X2);
                }
                if (group.Count < 2) continue;

                float top = group.Min(k => hs[k].Y1);
                float bottom = group.Max(k => hs[k].Y1);
                float bandH = bottom - top;
                if (bandH < 20) continue; // 单线或紧贴的双线 → 装饰线，不作为表格

                // 该带内纵向框线
                var cols = new List<float>();
                foreach (var v in vs)
                {
                    if (v.X1 < x1 - 4 || v.X1 > x2 + 4) continue;
                    float cov = ink.VerticalCoverage(v.X1, top + 3, bottom - 3);
                    if (cov >= 0.62f) cols.Add(v.X1);
                }
                cols = MergeNear(cols, Math.Max(4f, W * 0.004f));
                if (cols.Count < 2) continue;

                var rows = group.Select(k => hs[k].Y1).OrderBy(v => v).ToList();
                rows = MergeNear(rows, Math.Max(4f, H * 0.003f));
                if (rows.Count < 2) continue;

                // 表格内必须有文字
                int textLines = lines.Count(l => l.Bounds.CenterX > x1 - 4 && l.Bounds.CenterX < x2 + 4
                                                 && l.Bounds.CenterY > top - 4 && l.Bounds.CenterY < bottom + 4);
                if (textLines < 2) continue;

                var table = new OcrTable
                {
                    Box = RectF.FromLTRB(x1, top, x2, bottom),
                    RowEdges = rows.ToArray(),
                    ColEdges = cols.ToArray(),
                    Rows = rows.Count - 1,
                    Cols = cols.Count - 1
                };
                BuildCells(ink, table);
                result.Add(table);
                foreach (int k in group) usedH[k] = true;
            }
            return result;
        }

        private static List<float> MergeNear(List<float> vals, float tol)
        {
            var res = new List<float>();
            foreach (var v in vals.OrderBy(x => x))
            {
                if (res.Count == 0 || Math.Abs(v - res[res.Count - 1]) > tol) res.Add(v);
            }
            return res;
        }

        /// <summary>依据框线是否存在判定合并单元格。</summary>
        private void BuildCells(InkAnalyzer ink, OcrTable t)
        {
            int R = t.Rows, C = t.Cols;
            var rightBorder = new bool[R, C];
            var bottomBorder = new bool[R, C];
            for (int r = 0; r < R; r++)
            {
                float yTop = t.RowEdges[r], yBot = t.RowEdges[r + 1];
                for (int c = 0; c < C; c++)
                {
                    float xL = t.ColEdges[c], xR = t.ColEdges[c + 1];
                    rightBorder[r, c] = c == C - 1 || ink.VerticalCoverage(xR, yTop + 4, yBot - 4) > 0.60f;
                    bottomBorder[r, c] = r == R - 1 || ink.HorizontalCoverage(yBot, xL + 4, xR - 4) > 0.60f;
                }
            }
            // 向下合并（跨行）
            var spanDown = new int[R, C];
            for (int c = 0; c < C; c++)
            {
                for (int r = R - 1; r >= 0; r--)
                {
                    if (!bottomBorder[r, c] && r + 1 < R)
                        spanDown[r, c] = 1 + spanDown[r + 1, c];
                    else
                        spanDown[r, c] = 1;
                }
            }
            // 向右合并（跨列），仅在同一行区域内
            var spanRight = new int[R, C];
            for (int r = 0; r < R; r++)
            {
                for (int c = C - 1; c >= 0; c--)
                {
                    if (!rightBorder[r, c] && c + 1 < C && spanDown[r, c] == 1)
                        spanRight[r, c] = 1 + spanRight[r, c + 1];
                    else
                        spanRight[r, c] = 1;
                }
            }

            t.Cells.Clear();
            for (int r = 0; r < R; r++)
            {
                for (int c = 0; c < C; c++)
                {
                    int rs = spanDown[r, c];
                    int cs = spanRight[r, c];
                    if (rs > 1 && c > 0 && spanRight[r, c - 1] > 1) continue;
                    if (cs > 1 && r > 0 && spanDown[r - 1, c] > 1) continue;
                    bool covered = false;
                    foreach (var ex in t.Cells)
                    {
                        if (r >= ex.Row && r < ex.Row + ex.RowSpan && c >= ex.Col && c < ex.Col + ex.ColSpan)
                        { covered = true; break; }
                    }
                    if (covered) continue;
                    float xL = t.ColEdges[c], xR = t.ColEdges[Math.Min(C, c + cs)];
                    float yT = t.RowEdges[r], yB = t.RowEdges[Math.Min(R, r + rs)];
                    t.Cells.Add(new TableCell
                    {
                        Row = r,
                        Col = c,
                        RowSpan = rs,
                        ColSpan = cs,
                        Box = RectF.FromLTRB(xL, yT, xR, yB),
                        Align = TextAlign.Center
                    });
                }
            }
        }

        private void FillTableText(OcrTable t, List<OcrLine> lines)
        {
            foreach (var cell in t.Cells)
            {
                var inside = new List<OcrLine>();
                foreach (var l in lines)
                {
                    float cx = l.Bounds.CenterX, cy = l.Bounds.CenterY;
                    if (cx > cell.Box.Left + 1 && cx < cell.Box.Right - 1 && cy > cell.Box.Top + 1 && cy < cell.Box.Bottom - 1)
                        inside.Add(l);
                }
                if (inside.Count == 0) continue;
                inside = inside.OrderBy(l => l.Bounds.Top).ThenBy(l => l.Bounds.Left).ToList();
                cell.Text = string.Join("", inside.Select(l => l.Text.Trim()));
                cell.FontPt = inside.GroupBy(l => l.FontPt).OrderByDescending(g => g.Count()).First().Key;

                var tb = inside[0].Bounds;
                float bLeft = inside.Min(l => l.Bounds.Left);
                float bRight = inside.Max(l => l.Bounds.Right);
                float leftMargin = bLeft - cell.Box.Left;
                float rightMargin = cell.Box.Right - bRight;
                float cw = Math.Max(1f, cell.Box.W);
                if (leftMargin < cw * 0.08f) cell.Align = TextAlign.Left;
                else if (rightMargin < cw * 0.08f) cell.Align = TextAlign.Right;
                else cell.Align = TextAlign.Center;
            }
        }
    }
}
