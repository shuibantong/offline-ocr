using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using OfflineOcr.Core.Model;
using OfflineOcr.Core.Ocr;

namespace OfflineOcr.Core.Layout
{
    /// <summary>
    /// 版面区域检测（PP-Structure CDLA / RapidLayout layout_cdla 模型，PicoDet 解码头）。
    /// 纯本地 CPU 推理：输入固定 608×800，输出 4 个尺度的「类别概率 + 32 维回归」，
    /// 解码为 10 类区域框（text/title/figure/table/页眉页脚…），供阅读顺序与插图抽取使用。
    /// </summary>
    internal sealed class LayoutDetector : IDisposable
    {
        public const int InputW = 608;
        public const int InputH = 800;
        private const int NumClasses = 10;
        private const int RegDim = 32;          // 4 边 × 8 个 bin
        private const float ConfThreshold = 0.40f;
        private const float NmsIou = 0.50f;

        private static readonly float[] Mean = { 0.485f, 0.456f, 0.406f };
        private static readonly float[] Std = { 0.229f, 0.224f, 0.225f };

        private static readonly string[] Names =
        {
            "text", "title", "figure", "figure_caption", "table",
            "table_caption", "header", "footer", "reference", "equation"
        };

        private readonly OrtSession _session;

        public readonly string ModelPath;
        public bool Available { get { return _session != null; } }

        public LayoutDetector(string modelPath)
        {
            ModelPath = modelPath;
            if (!string.IsNullOrEmpty(modelPath) && File.Exists(modelPath))
            {
                int threads = Math.Max(2, Math.Min(Environment.ProcessorCount, 6));
                _session = new OrtSession(modelPath, threads);
            }
        }

        public static string KindName(RegionKind k)
        {
            int i = (int)k;
            return i >= 0 && i < Names.Length ? Names[i] : "unknown";
        }

        /// <summary>检测一页的版面区域；模型不可用时返回 null。</summary>
        public List<LayoutRegion> Detect(Bitmap page, List<OcrLine> lines, Action<string> log)
        {
            if (_session == null) return null;
            if (page == null || page.Width < 16 || page.Height < 16) return null;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            float[] input = Preprocess(page);
            var outs = _session.RunAll(input, new[] { 1, 3, InputH, InputW });

            var scores = new List<OrtTensor>();
            var boxes = new List<OrtTensor>();
            foreach (var o in outs)
            {
                if (o.Dims.Length != 3) continue;
                if (o.Dims[2] == NumClasses) scores.Add(o);
                else if (o.Dims[2] == RegDim) boxes.Add(o);
            }
            scores.Sort((a, b) => b.Dims[1].CompareTo(a.Dims[1]));
            boxes.Sort((a, b) => b.Dims[1].CompareTo(a.Dims[1]));
            if (scores.Count == 0 || scores.Count != boxes.Count)
            {
                if (log != null) log("版面模型输出不符合预期，跳过版面分析");
                return null;
            }

            float sx = (float)page.Width / InputW;
            float sy = (float)page.Height / InputH;
            var perClass = new List<Cand>[NumClasses];
            for (int c = 0; c < NumClasses; c++) perClass[c] = new List<Cand>();

            int levels = Math.Min(scores.Count, boxes.Count);
            for (int lv = 0; lv < levels; lv++)
            {
                var sc = scores[lv];
                var bx = boxes[lv];
                int n = Math.Min(sc.Dims[1], bx.Dims[1]);
                int stride = StrideForCount(n, lv);
                int fmW = (InputW + stride - 1) / stride;
                for (int idx = 0; idx < n; idx++)
                {
                    float cx = ((idx % fmW) + 0.5f) * stride;
                    float cy = ((idx / fmW) + 0.5f) * stride;
                    int b0 = idx * RegDim;
                    float dl = SoftmaxExpect(bx.Data, b0) * stride;
                    float dt = SoftmaxExpect(bx.Data, b0 + 8) * stride;
                    float dr = SoftmaxExpect(bx.Data, b0 + 16) * stride;
                    float db = SoftmaxExpect(bx.Data, b0 + 24) * stride;
                    float x1 = cx - dl, y1 = cy - dt, x2 = cx + dr, y2 = cy + db;
                    if (x2 - x1 < 2f || y2 - y1 < 2f) continue;

                    int s0 = idx * NumClasses;
                    for (int c = 0; c < NumClasses; c++)
                    {
                        float p = sc.Data[s0 + c];
                        if (p <= ConfThreshold) continue;
                        perClass[c].Add(new Cand
                        {
                            Box = RectF.FromLTRB(x1 * sx, y1 * sy, x2 * sx, y2 * sy),
                            Score = p
                        });
                    }
                }
            }

            var regions = new List<LayoutRegion>();
            for (int c = 0; c < NumClasses; c++)
            {
                foreach (var k in Nms(perClass[c], NmsIou))
                {
                    var b = ClampToPage(k.Box, page.Width, page.Height);
                    if (b.W < 8f || b.H < 8f) continue;
                    if (b.W * b.H < page.Width * page.Height * 0.002f) continue;
                    regions.Add(new LayoutRegion
                    {
                        Kind = (RegionKind)c,
                        OriginKind = (RegionKind)c,
                        Box = b,
                        Score = k.Score
                    });
                }
            }

            Deoverlap(regions);
            ApplyGuards(regions, page, lines, log);

            regions.Sort((a, b) => a.Box.Top.CompareTo(b.Box.Top));
            sw.Stop();
            if (log != null)
                log(string.Format("版面分析：{0} 个区域，用时 {1}ms", regions.Count, sw.ElapsedMilliseconds));
            return regions;
        }

        // ---------------- 预处理 / 解码 ----------------

        private static float[] Preprocess(Bitmap page)
        {
            var data = new float[3 * InputH * InputW];
            using (var small = new Bitmap(InputW, InputH, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(small))
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(page, new Rectangle(0, 0, InputW, InputH));
                }
                var rect = new Rectangle(0, 0, InputW, InputH);
                var bd = small.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int stride = bd.Stride;
                    var row = new byte[stride];
                    for (int y = 0; y < InputH; y++)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(
                            IntPtr.Add(bd.Scan0, y * stride), row, 0, stride);
                        int off = y * InputW;
                        for (int x = 0; x < InputW; x++)
                        {
                            int i = x * 3;
                            float b = row[i] / 255f;
                            float gg = row[i + 1] / 255f;
                            float r = row[i + 2] / 255f;
                            int p = off + x;
                            data[p] = (r - Mean[0]) / Std[0];
                            data[InputH * InputW + p] = (gg - Mean[1]) / Std[1];
                            data[2 * InputH * InputW + p] = (b - Mean[2]) / Std[2];
                        }
                    }
                }
                finally { small.UnlockBits(bd); }
            }
            return data;
        }

        /// <summary>输出张量长度 → 对应步长（8/16/32/64），按特征图网格数反推，避免依赖输出顺序。</summary>
        private static int StrideForCount(int n, int level)
        {
            foreach (int s in new[] { 8, 16, 32, 64 })
            {
                int h = (InputH + s - 1) / s;
                int w = (InputW + s - 1) / s;
                if (h * w == n) return s;
            }
            return 8 << level;
        }

        private static float SoftmaxExpect(float[] data, int start)
        {
            float max = float.MinValue;
            for (int i = 0; i < 8; i++) if (data[start + i] > max) max = data[start + i];
            float sum = 0;
            for (int i = 0; i < 8; i++) sum += (float)Math.Exp(data[start + i] - max);
            float acc = 0;
            for (int i = 0; i < 8; i++) acc += i * (float)Math.Exp(data[start + i] - max);
            return acc / sum;
        }

        private sealed class Cand
        {
            public RectF Box;
            public float Score;
        }

        private static List<Cand> Nms(List<Cand> cands, float iouThres)
        {
            var res = new List<Cand>();
            if (cands.Count == 0) return res;
            cands.Sort((a, b) => b.Score.CompareTo(a.Score));
            var removed = new bool[cands.Count];
            for (int i = 0; i < cands.Count; i++)
            {
                if (removed[i]) continue;
                res.Add(cands[i]);
                for (int j = i + 1; j < cands.Count; j++)
                {
                    if (removed[j]) continue;
                    if (Iou(cands[i].Box, cands[j].Box) > iouThres) removed[j] = true;
                }
            }
            return res;
        }

        private static float Iou(RectF a, RectF b)
        {
            float inter = a.IntersectionArea(b);
            float ua = a.W * a.H + b.W * b.H - inter;
            return ua <= 0 ? 0 : inter / ua;
        }

        private static RectF ClampToPage(RectF r, int w, int h)
        {
            float l = Math.Max(0, Math.Min(w, r.Left));
            float t = Math.Max(0, Math.Min(h, r.Top));
            float rr = Math.Max(0, Math.Min(w, r.Right));
            float b = Math.Max(0, Math.Min(h, r.Bottom));
            return RectF.FromLTRB(l, t, rr, b);
        }

        /// <summary>跨类别去重：同一位置被判成两类时只保留置信度更高的一个。</summary>
        private static void Deoverlap(List<LayoutRegion> regions)
        {
            regions.Sort((a, b) => b.Score.CompareTo(a.Score));
            for (int i = regions.Count - 1; i >= 0; i--)
            {
                for (int j = 0; j < i; j++)
                {
                    if (Iou(regions[j].Box, regions[i].Box) > 0.72f)
                    {
                        regions.RemoveAt(i);
                        break;
                    }
                }
            }
        }

        // ---------------- 守卫规则 ----------------

        /// <summary>
        /// 模型在公文扫描件上会给出两类危险判断，这里做最小必要纠正（不删除任何文字内容）：
        /// 1) 红头大标题被判 header —— 页眉页脚只作为阅读顺序提示，绝不丢弃；
        /// 2) 落款 + 红章区域被判 figure —— 若区域内文字行占比高则该处是文字，不能裁成插图。
        /// </summary>
        private static void ApplyGuards(List<LayoutRegion> regions, Bitmap page, List<OcrLine> lines, Action<string> log)
        {
            float H = page.Height, W = page.Width;
            foreach (var r in regions)
            {
                if (r.Kind == RegionKind.Header && r.Box.CenterY > H * 0.14f)
                {
                    r.Kind = RegionKind.Text;
                    r.Relabeled = true;
                }
                else if (r.Kind == RegionKind.Footer && r.Box.CenterY < H * 0.86f)
                {
                    r.Kind = RegionKind.Text;
                    r.Relabeled = true;
                }
            }

            if (lines == null || lines.Count == 0) return;
            foreach (var r in regions)
            {
                if (r.Kind != RegionKind.Figure) continue;
                int inside = 0;
                float cover = 0;
                foreach (var l in lines)
                {
                    var lb = l.Bounds;
                    if (lb.CenterX < r.Box.Left || lb.CenterX > r.Box.Right) continue;
                    if (lb.CenterY < r.Box.Top || lb.CenterY > r.Box.Bottom) continue;
                    inside++;
                    cover += lb.IntersectionArea(r.Box) / Math.Max(1f, r.Box.W * r.Box.H);
                }
                if (inside >= 3 || cover > 0.18f)
                {
                    r.Kind = RegionKind.Text;
                    r.Relabeled = true;
                    if (log != null)
                        log(string.Format("区域守卫：{0} 内含 {1} 行文字，按文字处理（不裁插图）", r.Box, inside));
                }
            }
        }

        public void Dispose()
        {
            if (_session != null) _session.Dispose();
        }
    }
}
