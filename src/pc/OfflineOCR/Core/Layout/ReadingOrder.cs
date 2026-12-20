using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using OfflineOcr.Core.Model;

namespace OfflineOcr.Core.Layout
{
    /// <summary>
    /// 阅读顺序与插图抽取：先按版面区域做 XY-cut 切分（多栏页面按栏内先后、栏间左右），
    /// 再把段落/表格归入区域，最后把 figure 区域裁成插图并吸附邻近图注。
    /// </summary>
    internal static class ReadingOrder
    {
        private sealed class Slot
        {
            public LayoutRegion Region;
            public List<PageElement> Items = new List<PageElement>();
            public bool Consumed;
            public bool Synthetic;
        }

        /// <summary>就地重排 page.Elements，并写入插图元素与区域阅读序号。</summary>
        public static void Arrange(PageDoc page, Bitmap bmp)
        {
            var regions = page.Regions;
            if (regions == null || regions.Count == 0 || bmp == null) return;

            var slots = new List<Slot>();
            foreach (var r in regions) slots.Add(new Slot { Region = r });

            // 1) 元素归属：中心点落在区域内、或重叠面积占自身一半以上
            var orphans = new List<PageElement>();
            foreach (var el in page.Elements)
            {
                int best = -1;
                float bestScore = 0;
                for (int i = 0; i < regions.Count; i++)
                {
                    var rb = regions[i].Box;
                    float inter = rb.IntersectionArea(el.Box);
                    float own = Math.Max(1f, el.Box.W * el.Box.H);
                    float ratio = inter / own;
                    bool centerIn = el.Box.CenterX >= rb.Left && el.Box.CenterX <= rb.Right
                                    && el.Box.CenterY >= rb.Top && el.Box.CenterY <= rb.Bottom;
                    float score = ratio + (centerIn ? 0.6f : 0f);
                    if (score > bestScore) { bestScore = score; best = i; }
                }
                if (best >= 0 && bestScore >= 0.6f) slots[best].Items.Add(el);
                else orphans.Add(el);
            }

            // 2) 未被任何区域覆盖的元素：各自补一个合成区域参与排序，保证不漏内容
            foreach (var el in orphans)
            {
                slots.Add(new Slot
                {
                    Region = new LayoutRegion
                    {
                        Kind = RegionKind.Text,
                        OriginKind = RegionKind.Text,
                        Box = el.Box,
                        Score = 0f,
                        Relabeled = true
                    },
                    Items = { el },
                    Synthetic = true
                });
            }

            // 3) 区域排序：先探测栏间空白（判断是否多栏），跨栏元素作为上下分隔带
            float minGapX = Math.Max(8f, page.WidthPx * 0.02f);
            float minGapY = Math.Max(8f, page.HeightPx * 0.012f);
            var ordered = OrderSlots(slots, page.WidthPx, page.HeightPx);

            // 4) 图注吸附：figure 区域就近吸收 figure_caption 区域
            var captions = new Dictionary<LayoutRegion, string>();
            for (int i = 0; i < ordered.Count; i++)
            {
                var s = ordered[i];
                if (s.Region.Kind != RegionKind.Figure) continue;
                Slot cap = FindCaption(s, ordered, page);
                if (cap == null) continue;
                cap.Consumed = true;
                var texts = new List<string>();
                foreach (var it in cap.Items)
                {
                    var pe = it as ParagraphElement;
                    if (pe != null) texts.Add(pe.Para.JoinedText());
                }
                captions[s.Region] = string.Join(" ", texts.ToArray());
            }

            // 5) 依序输出元素；figure 区域裁图，caption 区域已被吸收则跳过
            var result = new List<PageElement>();
            int order = 0;
            foreach (var s in ordered)
            {
                if (s.Synthetic) { s.Region.Order = -1; }
                else s.Region.Order = order++;
                if (s.Consumed) continue;

                if (s.Region.Kind == RegionKind.Figure)
                {
                    var fig = Crop(bmp, s.Region.Box);
                    if (fig != null)
                    {
                        string cap;
                        captions.TryGetValue(s.Region, out cap);
                        fig.Caption = cap ?? "";
                        fig.Box = s.Region.Box;
                        result.Add(new FigureElement { Box = s.Region.Box, Figure = fig });
                    }
                    continue;
                }

                var items = new List<PageElement>();
                Cut(s.Items, e => e.Box, items, minGapX, minGapY, 0);
                result.AddRange(items);
            }

            page.Elements = result;
            page.ReadingOrderApplied = true;
        }

        private static Slot FindCaption(Slot fig, List<Slot> ordered, PageDoc page)
        {
            float H = page.HeightPx;
            Slot best = null;
            float bestGap = float.MaxValue;
            foreach (var c in ordered)
            {
                if (c == fig || c.Region.Kind != RegionKind.FigureCaption) continue;
                var fb = fig.Region.Box;
                var cb = c.Region.Box;
                float ov = Math.Min(fb.Right, cb.Right) - Math.Max(fb.Left, cb.Left);
                if (ov < Math.Min(fb.W, cb.W) * 0.30f) continue;
                float gap = cb.Top >= fb.Bottom ? cb.Top - fb.Bottom
                          : (fb.Top - cb.Bottom);
                if (gap < 0) gap = 0;
                if (gap > H * 0.05f) continue;
                if (gap < bestGap) { bestGap = gap; best = c; }
            }
            return best;
        }

        private static Figure Crop(Bitmap bmp, RectF box)
        {
            int l = (int)Math.Round(box.Left), t = (int)Math.Round(box.Top);
            int r = (int)Math.Round(box.Right), b = (int)Math.Round(box.Bottom);
            l = Math.Max(0, l); t = Math.Max(0, t);
            r = Math.Min(bmp.Width, r); b = Math.Min(bmp.Height, b);
            if (r - l < 24 || b - t < 24) return null;
            var rect = new Rectangle(l, t, r - l, b - t);
            return new Figure
            {
                Image = bmp.Clone(rect, PixelFormat.Format24bppRgb),
                Box = box
            };
        }

        // ---------------- 栏识别与排序 ----------------

        /// <summary>
        /// 版面排序：单栏页按上→下；多栏页先按「栏间空白」识别分栏，跨栏元素（通栏标题/大图/宽表）
        /// 作为上下分隔带 —— 段内先左栏后右栏，段间按分隔带插入，符合双栏论文与公文附图的阅读习惯。
        /// </summary>
        private static List<Slot> OrderSlots(List<Slot> slots, float W, float H)
        {
            var ordered = new List<Slot>();
            float gutter = FindGutter(slots, W, H);
            if (gutter <= 0)
            {
                var one = new List<Slot>(slots);
                one.Sort(ByTop);
                ordered.AddRange(one);
                return ordered;
            }

            var left = new List<Slot>();
            var right = new List<Slot>();
            var seps = new List<Slot>();
            foreach (var s in slots)
            {
                var b = s.Region.Box;
                if (b.Left < gutter && b.Right > gutter) seps.Add(s);
                else if (b.CenterX <= gutter) left.Add(s);
                else right.Add(s);
            }
            left.Sort(ByTop);
            right.Sort(ByTop);
            seps.Sort(ByTop);

            int li = 0, ri = 0;
            foreach (var sep in seps)
            {
                float top = sep.Region.Box.Top;
                EmitBand(ordered, left, ref li, top);
                EmitBand(ordered, right, ref ri, top);
                ordered.Add(sep);
            }
            while (li < left.Count) ordered.Add(left[li++]);
            while (ri < right.Count) ordered.Add(right[ri++]);
            return ordered;
        }

        private static void EmitBand(List<Slot> ordered, List<Slot> col, ref int idx, float untilTop)
        {
            while (idx < col.Count && col[idx].Region.Box.Top < untilTop) ordered.Add(col[idx++]);
        }

        private static int ByTop(Slot a, Slot b)
        {
            int c = a.Region.Box.Top.CompareTo(b.Region.Box.Top);
            return c != 0 ? c : a.Region.Box.Left.CompareTo(b.Region.Box.Left);
        }

        /// <summary>
        /// 找「栏间空白」：候选切点两侧都要有足量区域（纵向覆盖 ≥22% 页高），
        /// 跨切点的区域越少越好；找不到则判为单栏。
        /// </summary>
        private static float FindGutter(List<Slot> slots, float W, float H)
        {
            if (slots.Count < 4) return -1;
            var cands = new List<float>(slots.Count * 2);
            foreach (var s in slots)
            {
                cands.Add(s.Region.Box.Left);
                cands.Add(s.Region.Box.Right);
            }
            cands.Sort();

            float best = -1, bestScore = 0;
            for (int i = 0; i < cands.Count; i++)
            {
                if (i > 0 && Math.Abs(cands[i] - cands[i - 1]) < 1f) continue;
                float c = cands[i];
                if (c < W * 0.18f || c > W * 0.82f) continue;

                int leftCount = 0, rightCount = 0, cross = 0;
                float leftH = 0, rightH = 0;
                foreach (var s in slots)
                {
                    var b = s.Region.Box;
                    if (b.Right <= c) { leftCount++; leftH += b.H; }
                    else if (b.Left >= c) { rightCount++; rightH += b.H; }
                    else cross++;
                }
                if (leftCount == 0 || rightCount == 0) continue;
                if (leftH < H * 0.12f || rightH < H * 0.12f) continue;

                float score = leftCount + rightCount - cross * 1.5f;
                if (score > bestScore) { bestScore = score; best = c; }
            }
            return bestScore >= 2 ? best : -1;
        }

        // ---------------- XY-cut（区域内部元素排序） ----------------

        private static void Cut<T>(IList<T> items, Func<T, RectF> boxOf, List<T> outList,
            float minGapX, float minGapY, int depth)
        {
            if (items.Count <= 1) { outList.AddRange(items); return; }
            if (depth > 8)
            {
                outList.AddRange(items.OrderBy(i => boxOf(i).Top).ThenBy(i => boxOf(i).Left));
                return;
            }
            List<T> a, b;
            if (TrySplit(items, boxOf, true, minGapX, out a, out b)) { Cut(a, boxOf, outList, minGapX, minGapY, depth + 1); Cut(b, boxOf, outList, minGapX, minGapY, depth + 1); return; }
            if (TrySplit(items, boxOf, false, minGapY, out a, out b)) { Cut(a, boxOf, outList, minGapX, minGapY, depth + 1); Cut(b, boxOf, outList, minGapX, minGapY, depth + 1); return; }
            outList.AddRange(items.OrderBy(i => boxOf(i).Top).ThenBy(i => boxOf(i).Left));
        }

        /// <summary>找一条贯穿的空白带（竖切=栏间空白，横切=纵向空白），取最宽者切开。</summary>
        private static bool TrySplit<T>(IList<T> items, Func<T, RectF> boxOf, bool vertical,
            float minGap, out List<T> first, out List<T> second)
        {
            first = null; second = null;
            var edges = new List<float>(items.Count * 2);
            foreach (var it in items)
            {
                var r = boxOf(it);
                edges.Add(vertical ? r.Left : r.Top);
                edges.Add(vertical ? r.Right : r.Bottom);
            }
            edges.Sort();

            float bestGap = 0, bestCut = 0;
            for (int i = 1; i < edges.Count; i++)
            {
                float gap = edges[i] - edges[i - 1];
                if (gap < minGap || gap <= bestGap) continue;
                float cut = (edges[i] + edges[i - 1]) / 2f;
                bool spans = false;
                foreach (var it in items)
                {
                    var r = boxOf(it);
                    float s = vertical ? r.Left : r.Top;
                    float e = vertical ? r.Right : r.Bottom;
                    if (s < cut && e > cut) { spans = true; break; }
                }
                if (spans) continue;
                bestGap = gap; bestCut = cut;
            }
            if (bestGap <= 0) return false;

            first = new List<T>();
            second = new List<T>();
            foreach (var it in items)
            {
                var r = boxOf(it);
                float c = vertical ? (r.Left + r.Right) / 2f : (r.Top + r.Bottom) / 2f;
                if (c < bestCut) first.Add(it); else second.Add(it);
            }
            return first.Count > 0 && second.Count > 0;
        }
    }
}
