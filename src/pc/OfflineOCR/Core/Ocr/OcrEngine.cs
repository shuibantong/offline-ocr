using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using OfflineOcr.Core.Model;

namespace OfflineOcr.Core.Ocr
{
    /// <summary>本地 CPU OCR：DBNet 检测 + CTC 识别，全部离线。</summary>
    internal sealed class OcrEngine : IDisposable
    {
        private readonly OrtSession _det;
        private readonly OrtSession _rec;
        private readonly CtcDecoder _decoder;
        public readonly string ModelName;
        public readonly int DetLimitSide;

        private static readonly float[] Mean = { 0.485f, 0.456f, 0.406f };
        private static readonly float[] Std = { 0.229f, 0.224f, 0.225f };
        private readonly object _gdiLock = new object();
        /// <summary>调试输出目录（为空则不输出）。</summary>
        public static string DebugDir;

        public OcrEngine(string modelDir)
        {
            string det = Path.Combine(modelDir, "det.onnx");
            string rec = Path.Combine(modelDir, "rec.onnx");
            string dict = Path.Combine(modelDir, "dict.txt");
            if (!File.Exists(det) || !File.Exists(rec) || !File.Exists(dict))
                throw new FileNotFoundException("模型文件缺失：" + modelDir);

            ModelName = new DirectoryInfo(modelDir).Name;
            DetLimitSide = 960;
            string metaPath = Path.Combine(modelDir, "meta.json");
            if (File.Exists(metaPath))
            {
                try
                {
                    var jo = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(metaPath));
                    var lim = jo["det_limit_side"];
                    if (lim != null) DetLimitSide = (int)lim;
                }
                catch { }
            }

            int threads = Math.Max(2, Math.Min(Environment.ProcessorCount, 8));
            _det = new OrtSession(det, threads);
            _rec = new OrtSession(rec, Math.Max(2, threads / 2));
            _decoder = new CtcDecoder(dict);
        }

        public List<OcrLine> Recognize(Bitmap bmp, Action<string> log)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            float scaleX, scaleY;
            float[] prob;
            int pw, ph;
            DetectMap(bmp, out prob, out pw, out ph, out scaleX, out scaleY);
            long detMs = sw.ElapsedMilliseconds;

            var rects = PostProcess(prob, pw, ph, 0.2f, 0.45f);
            var lines = new List<OcrLine>();
            foreach (var rr in rects)
            {
                var q = rr;
                // 概率图坐标还原到原图
                for (int i = 0; i < 4; i++)
                    q.Pts[i] = new Vec2(q.Pts[i].X * scaleX, q.Pts[i].Y * scaleY);
                lines.Add(new OcrLine { Quad = q });
            }

            // 识别（并行，CPU）
            int deg = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));
            Parallel.For(0, lines.Count, new ParallelOptions { MaxDegreeOfParallelism = deg }, i =>
            {
                var ln = lines[i];
                float score;
                string txt = RecognizeLine(bmp, ln.Quad, out score);
                ln.Text = txt;
                ln.Score = score;
            });

            var kept = new List<OcrLine>();
            foreach (var l in lines)
            {
                if (!string.IsNullOrEmpty(l.Text) && l.Score >= 0.30f) kept.Add(l);
            }
            if (log != null)
                log(string.Format("检测 {0} 区域，保留 {1} 行，检测耗时 {2}ms，总耗时 {3}ms",
                    lines.Count, kept.Count, detMs, sw.ElapsedMilliseconds));
            return kept;
        }

        private void DetectMap(Bitmap bmp, out float[] prob, out int pw, out int ph, out float sx, out float sy)
        {
            int W = bmp.Width, H = bmp.Height;
            float ratio = Math.Min(1.0f, (float)DetLimitSide / Math.Max(W, H));
            int nw = Math.Max(32, (int)Math.Round(W * ratio / 32f) * 32);
            int nh = Math.Max(32, (int)Math.Round(H * ratio / 32f) * 32);
            sx = (float)W / nw;
            sy = (float)H / nh;

            float[] input = new float[3 * nh * nw];
            using (var small = new Bitmap(nw, nh, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(bmp, new Rectangle(0, 0, nw, nh), new Rectangle(0, 0, W, H), GraphicsUnit.Pixel);
                }
                if (!string.IsNullOrEmpty(DebugDir))
                {
                    Directory.CreateDirectory(DebugDir);
                    small.Save(Path.Combine(DebugDir, "det_input.png"), ImageFormat.Png);
                }
                byte[] bgr = ToBgrBytes(small);
                int plane = nw * nh;
                Parallel.For(0, nh, y =>
                {
                    int row = y * nw * 3;
                    for (int x = 0; x < nw; x++)
                    {
                        float b = bgr[row + x * 3] / 255f;
                        float g2 = bgr[row + x * 3 + 1] / 255f;
                        float r = bgr[row + x * 3 + 2] / 255f;
                        int idx = y * nw + x;
                        input[idx] = (b - Mean[0]) / Std[0];
                        input[plane + idx] = (g2 - Mean[1]) / Std[1];
                        input[2 * plane + idx] = (r - Mean[2]) / Std[2];
                    }
                });
            }

            int[] outDims;
            prob = _det.Run(input, new[] { 1, 3, nh, nw }, out outDims);
            ph = outDims[2];
            pw = outDims[3];
            if (!string.IsNullOrEmpty(DebugDir))
            {
                Directory.CreateDirectory(DebugDir);
                using (var pb = new Bitmap(pw, ph, PixelFormat.Format24bppRgb))
                {
                    for (int y = 0; y < ph; y++)
                        for (int x = 0; x < pw; x++)
                        {
                            int v = (int)Math.Max(0, Math.Min(255, prob[y * pw + x] * 255));
                            pb.SetPixel(x, y, Color.FromArgb(v, v, v));
                        }
                    pb.Save(Path.Combine(DebugDir, "det_prob.png"), ImageFormat.Png);
                }
            }
        }

        private string RecognizeLine(Bitmap src, Quad quad, out float score)
        {
            score = 0;
            float w = quad.Width, h = quad.Height;
            if (w < 4 || h < 4) return "";
            int imgH = 48;
            int rw = (int)Math.Round(imgH * w / h);
            rw = Math.Max(8, Math.Min(3200, rw));

            float[] input = new float[3 * imgH * rw];
            // GDI+ 的 Bitmap 不能并发读取，裁剪区在锁内完成，推理在锁外
            lock (_gdiLock)
            {
                using (var crop = new Bitmap(rw, imgH, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(crop))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.CompositingQuality = CompositingQuality.HighQuality;
                        g.Clear(Color.White);
                        var b = quad.Bounds;
                        float theta = (float)(-quad.Angle * Math.PI / 180.0);
                        float cos = (float)Math.Cos(theta), sin = (float)Math.Sin(theta);
                        float s = (float)imgH / Math.Max(1f, h);
                        float ccx = b.CenterX, ccy = b.CenterY;
                        float tx = rw / 2f - s * (ccx * cos - ccy * sin);
                        float ty = imgH / 2f - s * (ccx * sin + ccy * cos);
                        using (var mx = new Matrix(s * cos, s * sin, -s * sin, s * cos, tx, ty))
                        {
                            g.Transform = mx;
                            g.DrawImage(src, 0, 0);
                        }
                    }
                    byte[] bgr = ToBgrBytes(crop);
                    int plane = rw * imgH;
                    for (int y = 0; y < imgH; y++)
                    {
                        int row = y * rw * 3;
                        for (int x = 0; x < rw; x++)
                        {
                            int idx = y * rw + x;
                            input[idx] = (bgr[row + x * 3] / 255f - 0.5f) / 0.5f;
                            input[plane + idx] = (bgr[row + x * 3 + 1] / 255f - 0.5f) / 0.5f;
                            input[2 * plane + idx] = (bgr[row + x * 3 + 2] / 255f - 0.5f) / 0.5f;
                        }
                    }
                }
            }

            int[] outDims;
            float[] pred = _rec.Run(input, new[] { 1, 3, imgH, rw }, out outDims);
            int steps = outDims[1];
            int classes = outDims[2];
            return _decoder.Decode(pred, steps, classes, out score);
        }

        internal static byte[] ToBgrBytes(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stride = data.Stride;
                byte[] buf = new byte[stride * h];
                Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                if (stride == w * 3) return buf;
                byte[] packed = new byte[w * h * 3];
                for (int y = 0; y < h; y++)
                    Buffer.BlockCopy(buf, y * stride, packed, y * w * 3, w * 3);
                return packed;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        private static Vec2[] MinAreaRect(List<Vec2> pts)
        {
            // 凸包
            pts.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
            int n = pts.Count;
            var hull = new Vec2[2 * n];
            int k = 0;
            for (int i = 0; i < n; i++)
            {
                while (k >= 2 && Cross(hull[k - 2], hull[k - 1], pts[i]) <= 0) k--;
                hull[k++] = pts[i];
            }
            for (int i = n - 2, t = k + 1; i >= 0; i--)
            {
                while (k >= t && Cross(hull[k - 2], hull[k - 1], pts[i]) <= 0) k--;
                hull[k++] = pts[i];
            }
            int hn = Math.Max(1, k - 1);
            float bestArea = float.MaxValue;
            Vec2 bestCenter = new Vec2();
            float bestW = 0, bestH = 0, bestAng = 0;
            for (int i = 0; i < hn; i++)
            {
                Vec2 a = hull[i], b = hull[(i + 1) % hn];
                float ang = (float)Math.Atan2(b.Y - a.Y, b.X - a.X);
                float cos = (float)Math.Cos(ang), sin = (float)Math.Sin(ang);
                float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
                for (int j = 0; j < hn; j++)
                {
                    float px = hull[j].X * cos + hull[j].Y * sin;
                    float py = -hull[j].X * sin + hull[j].Y * cos;
                    if (px < minX) minX = px;
                    if (px > maxX) maxX = px;
                    if (py < minY) minY = py;
                    if (py > maxY) maxY = py;
                }
                float w = maxX - minX, h = maxY - minY;
                float area = w * h;
                if (area < bestArea)
                {
                    bestArea = area;
                    bestW = w; bestH = h;
                    float cx = (minX + maxX) / 2f, cy = (minY + maxY) / 2f;
                    bestCenter = new Vec2(cx * cos - cy * sin, cx * sin + cy * cos);
                    bestAng = ang;
                }
            }
            return new[] { new Vec2(bestCenter.X, bestCenter.Y), new Vec2(bestW, bestH), new Vec2(bestAng, 0) };
        }

        private static float Cross(Vec2 o, Vec2 a, Vec2 b)
        {
            return (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        }

        /// <summary>DB 后处理：二值化 → 连通域 → 最小外接矩形 → 反膨胀。</summary>
        internal List<Quad> PostProcess(float[] prob, int pw, int ph, float thresh, float boxThresh)
        {
            var result = new List<Quad>();
            var dbg = new System.Text.StringBuilder();
            var bin = new byte[pw * ph];
            for (int i = 0; i < bin.Length; i++) bin[i] = prob[i] > thresh ? (byte)1 : (byte)0;

            var visited = new bool[pw * ph];
            var stack = new int[pw * ph];
            var comp = new List<int>(1024);
            for (int y0 = 0; y0 < ph; y0++)
            {
                for (int x0 = 0; x0 < pw; x0++)
                {
                    int start = y0 * pw + x0;
                    if (bin[start] == 0 || visited[start]) continue;
                    comp.Clear();
                    int sp = 0;
                    stack[sp++] = start;
                    visited[start] = true;
                    while (sp > 0)
                    {
                        int cur = stack[--sp];
                        comp.Add(cur);
                        int cy = cur / pw, cx = cur % pw;
                        // 4 邻域：避免相邻行、表格框线与文字在对角粘连成一块
                        for (int k = 0; k < 4; k++)
                        {
                            int nx = cx, ny = cy;
                            if (k == 0) nx--;
                            else if (k == 1) nx++;
                            else if (k == 2) ny--;
                            else ny++;
                            if (nx < 0 || ny < 0 || nx >= pw || ny >= ph) continue;
                            int ni = ny * pw + nx;
                            if (bin[ni] != 0 && !visited[ni])
                            {
                                visited[ni] = true;
                                stack[sp++] = ni;
                            }
                        }
                    }
                    if (comp.Count < 12) continue;

                    // 1) 外接框内的概率均值与"覆盖率"，用于剔除表格框线、印章轮廓这类稀疏笔画
                    int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
                    foreach (int idx in comp)
                    {
                        int px = idx % pw, py = idx / pw;
                        if (px < minX) minX = px;
                        if (px > maxX) maxX = px;
                        if (py < minY) minY = py;
                        if (py > maxY) maxY = py;
                    }
                    double sum = 0;
                    int cnt = 0, on = 0;
                    for (int py = minY; py <= maxY; py++)
                    {
                        int row = py * pw;
                        for (int px = minX; px <= maxX; px++)
                        {
                            float p = prob[row + px];
                            sum += p;
                            cnt++;
                            if (p > thresh) on++;
                        }
                    }
                    float score = cnt > 0 ? (float)(sum / cnt) : 0f;
                    float coverage = cnt > 0 ? (float)on / cnt : 0f;
                    if (score < boxThresh || coverage < 0.18f) continue;

                    var pts = new List<Vec2>(Math.Min(comp.Count, 2048));
                    int stepPts = Math.Max(1, comp.Count / 2048);
                    for (int i = 0; i < comp.Count; i += stepPts)
                    {
                        int idx = comp[i];
                        pts.Add(new Vec2(idx % pw, idx / pw));
                    }
                    if (pts.Count < 4) continue;
                    var mr = MinAreaRect(pts);
                    float mcx = mr[0].X, mcy = mr[0].Y, w = mr[1].X, h = mr[1].Y, ang = mr[2].X;
                    dbg.AppendLine(string.Format("raw {0:F0},{1:F0} {2:F1}x{3:F1} ang={4:F1} score={5:F2} cov={6:F2} px={7}",
                        mcx, mcy, w, h, ang * 180f / (float)Math.PI, score, coverage, comp.Count));
                    if (w < 3 || h < 3) continue;

                    // 角度折叠到 [-45°, 45°]，并让长边水平（矩形每 180° 对称）
                    float halfPi = (float)(Math.PI / 2);
                    float quarter = (float)(Math.PI / 4);
                    while (ang < 0) ang += (float)Math.PI;
                    while (ang >= (float)Math.PI) ang -= (float)Math.PI;
                    if (ang > Math.PI * 3f / 4f) ang -= (float)Math.PI;
                    if (ang > quarter)
                    {
                        ang -= halfPi;
                        float t0 = w; w = h; h = t0;
                    }

                    float longSide = Math.Max(w, h), shortSide = Math.Min(w, h);
                    // 仅剔除"薄如发丝"的笔画（表格框线/装饰线在检测图中厚度 1~2px）
                    if (shortSide < 3.5f || longSide < 4f)
                    {
                        dbg.AppendLine("  drop: hairline");
                        continue;
                    }

                    // 反膨胀：d = area * ratio / perimeter
                    float area = w * h;
                    float peri = 2 * (w + h);
                    float d = area * 1.4f / Math.Max(peri, 1e-3f);
                    w += 2 * d;
                    h += 2 * d;

                    var q = new Quad();
                    float qcos = (float)Math.Cos(ang), qsin = (float)Math.Sin(ang);
                    float hw = w / 2f, hh = h / 2f;
                    q.Pts[0] = new Vec2(mcx - hw * qcos + hh * qsin, mcy - hw * qsin - hh * qcos);
                    q.Pts[1] = new Vec2(mcx + hw * qcos + hh * qsin, mcy + hw * qsin - hh * qcos);
                    q.Pts[2] = new Vec2(mcx + hw * qcos - hh * qsin, mcy + hw * qsin + hh * qcos);
                    q.Pts[3] = new Vec2(mcx - hw * qcos - hh * qsin, mcy - hw * qsin + hh * qcos);
                    result.Add(q);
                    dbg.AppendLine(string.Format("{0:F0},{1:F0} {2:F0}x{3:F0} ang={4:F1} score={5:F2} cov={6:F2} px={7}",
                        mcx, mcy, w, h, ang * 180f / (float)Math.PI, score, coverage, comp.Count));
                }
            }
            if (!string.IsNullOrEmpty(DebugDir))
            {
                Directory.CreateDirectory(DebugDir);
                File.WriteAllText(Path.Combine(DebugDir, "det_boxes.txt"), dbg.ToString());
            }
            return result;
        }

        public void Dispose()
        {
            _det.Dispose();
            _rec.Dispose();
        }
    }
}
