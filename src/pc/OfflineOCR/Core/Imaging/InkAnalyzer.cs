using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace OfflineOcr.Core.Imaging
{
    internal struct InkStats
    {
        /// <summary>黑色墨迹的列中位高度（像素）。</summary>
        public float DarkHeight;
        /// <summary>红色墨迹的列中位高度（像素）。</summary>
        public float RedHeight;
        /// <summary>红墨占比 0~1。</summary>
        public float RedRatio;
        /// <summary>参与统计的列数。</summary>
        public int Columns;
    }

    internal struct RuleSegment
    {
        public float X1, Y1, X2, Y2;
        public float Thickness;
        public bool Horizontal;
    }

    /// <summary>
    /// 页面墨迹分析：分别建立"黑色墨迹"与"红色墨迹"掩码。
    /// 字号测量对"红头压黑字""黑字压红章"分别取掩码并择优，落款/日期只按黑色墨迹带测量，
    /// 从而避免红色印章把字号顶到异常值。
    /// </summary>
    internal sealed class InkAnalyzer
    {
        public readonly int Width;
        public readonly int Height;
        private readonly byte[] _dark;
        private readonly byte[] _red;

        public InkAnalyzer(Bitmap bmp)
        {
            Width = bmp.Width;
            Height = bmp.Height;
            _dark = new byte[Width * Height];
            _red = new byte[Width * Height];

            var data = bmp.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stride = data.Stride;
                byte[] buf = new byte[stride * Height];
                Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                long dc = 0, rc = 0;
                for (int y = 0; y < Height; y++)
                {
                    int row = y * stride;
                    int o = y * Width;
                    for (int x = 0; x < Width; x++)
                    {
                        int b = buf[row + x * 3];
                        int g = buf[row + x * 3 + 1];
                        int r = buf[row + x * 3 + 2];
                        int mn = Math.Min(r, Math.Min(g, b));
                        int mx = Math.Max(r, Math.Max(g, b));
                        // 先判红色：偏红的像素一律算红墨（含印章压字产生的暗红），避免污染黑色墨迹带
                        if (r > 80 && r - g > 25 && r - b > 25) { _red[o + x] = 1; rc++; }
                        // 黑色墨迹：足够暗且低饱和
                        else if (mn < 120 && (mx - mn) < 45) { _dark[o + x] = 1; dc++; }
                    }
                }
                DarkCount = dc;
                RedCount = rc;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        public readonly long DarkCount;
        public readonly long RedCount;

        public bool IsDark(int x, int y)        {
            if (x < 0 || y < 0 || x >= Width || y >= Height) return false;
            return _dark[y * Width + x] != 0;
        }

        public bool IsRed(int x, int y)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height) return false;
            return _red[y * Width + x] != 0;
        }

        /// <summary>测量一行文本的墨迹高度（黑色 / 红色分别统计）。</summary>
        public InkStats Measure(Quad q)
        {
            var b = q.Bounds;
            int x0 = Math.Max(0, (int)Math.Floor(b.Left));
            int x1 = Math.Min(Width - 1, (int)Math.Ceiling(b.Right));
            int y0 = Math.Max(0, (int)Math.Floor(b.Top));
            int y1 = Math.Min(Height - 1, (int)Math.Ceiling(b.Bottom));
            var stats = new InkStats();
            if (x1 <= x0 || y1 <= y0) return stats;

            int w = x1 - x0 + 1, h = y1 - y0 + 1;
            var darkRow = new int[h];
            var redRow = new int[h];
            var darkCol = new int[w];
            var redCol = new int[w];
            long darkPx = 0, redPx = 0;
            for (int y = y0; y <= y1; y++)
            {
                int rowOff = y * Width + x0;
                int dCnt = 0, rCnt = 0;
                for (int x = 0; x < w; x++)
                {
                    int i = rowOff + x;
                    if (_dark[i] != 0) { dCnt++; darkCol[x]++; }
                    else if (_red[i] != 0) { rCnt++; redCol[x]++; }
                }
                darkRow[y - y0] = dCnt;
                redRow[y - y0] = rCnt;
                darkPx += dCnt;
                redPx += rCnt;
            }

            // 行列规整的框线会污染字号测量：占满整宽的行 / 整高的列视为框线，剔除后再量墨迹带
            int rowRuleMin = (int)(w * 0.72f);
            int colRuleMin = (int)(h * 0.78f);
            var darkRow2 = new int[h];
            var redRow2 = new int[h];
            for (int yy = 0; yy < h; yy++)
            {
                if (darkRow[yy] >= rowRuleMin) continue;
                if (redRow[yy] >= rowRuleMin) continue;
                int d = 0, r = 0;
                for (int x = 0; x < w; x++)
                {
                    if (darkCol[x] >= colRuleMin || redCol[x] >= colRuleMin) continue;
                    int i = (y0 + yy) * Width + x0 + x;
                    if (_dark[i] != 0) d++;
                    else if (_red[i] != 0) r++;
                }
                darkRow2[yy] = d;
                redRow2[yy] = r;
            }

            stats.Columns = w;
            stats.DarkHeight = BandHeight(darkRow2, w);
            stats.RedHeight = BandHeight(redRow2, w);
            long total = darkPx + redPx;
            stats.RedRatio = total > 0 ? (float)redPx / total : 0f;
            return stats;
        }

        /// <summary>
        /// 墨迹带高度：取"该行墨点数达到阈值"的最高/最低行，避免中位数列高被字内空白低估。
        /// </summary>
        private static float BandHeight(int[] rowCounts, int lineWidth)
        {
            int th = Math.Max(1, (int)(lineWidth * 0.002f));
            int top = -1, bottom = -1;
            for (int y = 0; y < rowCounts.Length; y++)
            {
                if (rowCounts[y] >= th) { top = y; break; }
            }
            for (int y = rowCounts.Length - 1; y >= 0; y--)
            {
                if (rowCounts[y] >= th) { bottom = y; break; }
            }
            if (top < 0 || bottom < top) return 0;
            return bottom - top + 1;
        }

        /// <summary>扫描横向框线/装饰线。</summary>
        public List<RuleSegment> ScanHorizontalLines(float minLength, int maxThickness)
        {
            var list = new List<RuleSegment>();
            int y = 0;
            while (y < Height)
            {
                // 找一条"连续暗像素"很长的行
                int bestStart = -1, bestLen = 0;
                int runStart = -1;
                for (int x = 0; x < Width; x++)
                {
                    bool on = IsDarkOrRed(x, y);
                    if (on)
                    {
                        if (runStart < 0) runStart = x;
                    }
                    else
                    {
                        if (runStart >= 0)
                        {
                            int len = x - runStart;
                            if (len > bestLen) { bestLen = len; bestStart = runStart; }
                            runStart = -1;
                        }
                    }
                }
                if (runStart >= 0)
                {
                    int len = Width - runStart;
                    if (len > bestLen) { bestLen = len; bestStart = runStart; }
                }
                if (bestLen >= minLength)
                {
                    // 向下检查厚度（允许 1~2 px 断裂）
                    int thick = 1;
                    int yy = y + 1;
                    int miss = 0;
                    while (yy < Height && thick < maxThickness + 1)
                    {
                        if (RowRunLength(bestStart, yy, bestLen * 0.8f) >= bestLen * 0.8f)
                        {
                            thick++;
                            miss = 0;
                        }
                        else
                        {
                            miss++;
                            if (miss >= 2) break;
                        }
                        yy++;
                    }
                    if (thick <= maxThickness)
                    {
                        // 精修左右端点
                        int x1 = bestStart, x2 = bestStart + bestLen - 1;
                        list.Add(new RuleSegment
                        {
                            X1 = x1,
                            Y1 = y + thick / 2f,
                            X2 = x2,
                            Y2 = y + thick / 2f,
                            Thickness = thick,
                            Horizontal = true
                        });
                        y += thick + 1;
                        continue;
                    }
                }
                y++;
            }
            return list;
        }

        private int RowRunLength(int x0, int y, float minLen)
        {
            if (y < 0 || y >= Height) return 0;
            int run = 0, best = 0;
            for (int x = Math.Max(0, x0 - 2); x < Math.Min(Width, x0 + (int)minLen + 4); x++)
            {
                if (IsDarkOrRed(x, y)) { run++; if (run > best) best = run; }
                else run = 0;
            }
            return best;
        }

        /// <summary>扫描纵向框线。</summary>
        public List<RuleSegment> ScanVerticalLines(float minLength, int maxThickness)
        {
            var list = new List<RuleSegment>();
            int x = 0;
            while (x < Width)
            {
                int bestStart = -1, bestLen = 0;
                int runStart = -1;
                for (int y = 0; y < Height; y++)
                {
                    bool on = IsDarkOrRed(x, y);
                    if (on)
                    {
                        if (runStart < 0) runStart = y;
                    }
                    else
                    {
                        if (runStart >= 0)
                        {
                            int len = y - runStart;
                            if (len > bestLen) { bestLen = len; bestStart = runStart; }
                            runStart = -1;
                        }
                    }
                }
                if (runStart >= 0)
                {
                    int len = Height - runStart;
                    if (len > bestLen) { bestLen = len; bestStart = runStart; }
                }
                if (bestLen >= minLength)
                {
                    int thick = 1;
                    int xx = x + 1;
                    int miss = 0;
                    while (xx < Width && thick < maxThickness + 1)
                    {
                        if (ColumnRunLength(bestStart, xx, bestLen * 0.8f) >= bestLen * 0.8f)
                        {
                            thick++;
                            miss = 0;
                        }
                        else
                        {
                            miss++;
                            if (miss >= 2) break;
                        }
                        xx++;
                    }
                    if (thick <= maxThickness)
                    {
                        list.Add(new RuleSegment
                        {
                            X1 = x + thick / 2f,
                            Y1 = bestStart,
                            X2 = x + thick / 2f,
                            Y2 = bestStart + bestLen - 1,
                            Thickness = thick,
                            Horizontal = false
                        });
                        x += thick + 1;
                        continue;
                    }
                }
                x++;
            }
            return list;
        }

        private int ColumnRunLength(int y0, int x, float minLen)
        {
            if (x < 0 || x >= Width) return 0;
            int run = 0, best = 0;
            for (int y = Math.Max(0, y0 - 2); y < Math.Min(Height, y0 + (int)minLen + 4); y++)
            {
                if (IsDarkOrRed(x, y)) { run++; if (run > best) best = run; }
                else run = 0;
            }
            return best;
        }

        private bool IsDarkOrRed(int x, int y)
        {
            int i = y * Width + x;
            return _dark[i] != 0 || _red[i] != 0;
        }

        /// <summary>判断某段竖线在给定纵向区间是否存在（用于合并单元格判定）。</summary>
        public float VerticalCoverage(float x, float yTop, float yBot)
        {
            int xi = (int)Math.Round(x);
            int y0 = (int)Math.Round(yTop), y1 = (int)Math.Round(yBot);
            if (y1 <= y0) return 0;
            int hit = 0;
            for (int y = y0; y <= y1; y++)
            {
                bool on = false;
                for (int d = -2; d <= 2; d++)
                {
                    if (IsDarkOrRed(xi + d, y)) { on = true; break; }
                }
                if (on) hit++;
            }
            return (float)hit / (y1 - y0 + 1);
        }

        public float HorizontalCoverage(float y, float xLeft, float xRight)
        {
            int yi = (int)Math.Round(y);
            int x0 = (int)Math.Round(xLeft), x1 = (int)Math.Round(xRight);
            if (x1 <= x0) return 0;
            int hit = 0;
            for (int x = x0; x <= x1; x++)
            {
                bool on = false;
                for (int d = -2; d <= 2; d++)
                {
                    if (IsDarkOrRed(x, yi + d)) { on = true; break; }
                }
                if (on) hit++;
            }
            return (float)hit / (x1 - x0 + 1);
        }
    }
}
