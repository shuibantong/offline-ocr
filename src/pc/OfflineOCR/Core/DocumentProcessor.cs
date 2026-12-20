using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using OfflineOcr.Core.Layout;
using OfflineOcr.Core.Model;
using OfflineOcr.Core.Ocr;
using OfflineOcr.Core.Pdf;

namespace OfflineOcr.Core
{
    internal sealed class ProgressInfo
    {
        public int PageIndex;
        public int PageCount;
        public string Stage = "";
        public string Message = "";
    }

    /// <summary>整篇文档处理流程：PDF 逐页渲染 → 逐页识别 → 版面区域分析 → 阅读顺序重排。</summary>
    internal sealed class DocumentProcessor : IDisposable
    {
        private readonly OcrEngine _engine;
        private readonly LayoutDetector _layout;

        /// <summary>是否启用版面区域模型（MinerU 式版面理解）。</summary>
        public bool UseLayout;

        public DocumentProcessor(string modelDir) : this(modelDir, true) { }

        public DocumentProcessor(string modelDir, bool useLayout)
        {
            _engine = new OcrEngine(modelDir);
            UseLayout = useLayout;
            if (useLayout)
            {
                string lp = Path.Combine(AppPaths.ModelsDir, "layout", "layout_cdla.onnx");
                _layout = new LayoutDetector(lp);
            }
        }

        public OcrDocument Process(string path, Action<ProgressInfo> progress, Action<string> log, CancellationToken token)
        {
            var doc = new OcrDocument { SourcePath = path, Title = Path.GetFileNameWithoutExtension(path) };
            bool isPdf = path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

            if (isPdf)
            {
                using (var pdf = PdfPageRenderer.Load(path))
                {
                    int pageCount = pdf.PageCount;
                    for (int i = 0; i < pageCount; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        Report(progress, i, pageCount, "渲染", "正在渲染第 " + (i + 1) + " 页");
                        using (var bmp = PdfPageRenderer.Render(pdf, i, 2400))
                        {
                            doc.Pages.Add(ProcessPage(bmp, i, progress, log, token));
                            doc.Previews.Add(MakePreview(bmp));
                        }
                    }
                }
            }
            else
            {
                using (var raw = Image.FromFile(path))
                using (var bmp = Normalize(raw))
                {
                    doc.Pages.Add(ProcessPage(bmp, 0, progress, log, token));
                    doc.Previews.Add(MakePreview(bmp));
                }
            }
            return doc;
        }

        private PageDoc ProcessPage(Bitmap bmp, int index, Action<ProgressInfo> progress, Action<string> log, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Report(progress, index, 0, "识别", "正在识别第 " + (index + 1) + " 页");
            var lines = _engine.Recognize(bmp, log);
            token.ThrowIfCancellationRequested();
            Report(progress, index, 0, "版面", "正在分析第 " + (index + 1) + " 页版面");
            float dpi = bmp.Width / 8.268f;   // 按 A4 宽度估算扫描分辨率
            var layout = new LayoutEngine(dpi);
            var page = layout.Analyze(bmp, lines, index);
            page.ImagePath = null;

            if (UseLayout && _layout != null)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var regions = _layout.Detect(bmp, lines, log);
                sw.Stop();
                if (regions != null && regions.Count > 0)
                {
                    page.LayoutMs = sw.ElapsedMilliseconds;
                    page.Regions = regions;
                    ReadingOrder.Arrange(page, bmp);
                    ApplyHeadingLevels(page);
                    if (log != null) log("阅读顺序：" + RegionsSummary(page));
                }
            }
            if (!page.ReadingOrderApplied) ApplyHeadingLevels(page);
            return page;
        }

        /// <summary>用版面类别给标题分级（title 区域内的段落 → 一级标题）。</summary>
        private static void ApplyHeadingLevels(PageDoc page)
        {
            var regions = page.Regions;
            foreach (var el in page.Elements)
            {
                var pe = el as ParagraphElement;
                if (pe == null) continue;
                var b = pe.Para;
                b.HeadingLevel = 0;
                RegionKind kind = RegionKind.Text;
                bool found = false;
                if (regions != null && regions.Count > 0)
                {
                    float best = 0;
                    foreach (var r in regions)
                    {
                        float inter = r.Box.IntersectionArea(el.Box);
                        if (inter > best) { best = inter; kind = r.Kind; found = true; }
                    }
                }
                if (found && kind == RegionKind.Title)
                {
                    b.HeadingLevel = 1;
                    b.IsHeading = true;
                }
                else if (b.IsHeading)
                {
                    b.HeadingLevel = 1;
                }
                if (found && (kind == RegionKind.Equation || kind == RegionKind.Reference))
                    b.HeadingLevel = 0;
            }
        }

        private static string RegionsSummary(PageDoc page)
        {
            var counts = new Dictionary<string, int>();
            foreach (var r in page.Regions)
            {
                string k = r.KindName;
                if (!counts.ContainsKey(k)) counts[k] = 0;
                counts[k]++;
            }
            var parts = new List<string>();
            foreach (var kv in counts) parts.Add(kv.Key + "×" + kv.Value);
            int figs = 0;
            foreach (var el in page.Elements) if (el is FigureElement) figs++;
            string s = string.Join("、", parts.ToArray());
            if (figs > 0) s += "；插图 " + figs + " 张";
            return s;
        }

        private static void Report(Action<ProgressInfo> progress, int index, int count, string stage, string msg)
        {
            if (progress == null) return;
            progress(new ProgressInfo { PageIndex = index, PageCount = count, Stage = stage, Message = msg });
        }

        private static Bitmap MakePreview(Bitmap src)
        {
            int max = 520;
            float s = Math.Min(1f, (float)max / Math.Max(src.Width, src.Height));
            int w = Math.Max(1, (int)(src.Width * s));
            int h = Math.Max(1, (int)(src.Height * s));
            var bmp = new Bitmap(w, h);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, new Rectangle(0, 0, w, h));
            }
            return bmp;
        }

        /// <summary>统一转 24bpp 并按长边限制采样，兼顾速度与精度。</summary>
        internal static Bitmap Normalize(Image src)
        {
            int w = src.Width, h = src.Height;
            int longSide = Math.Max(w, h);
            float scale = longSide > 2600 ? 2600f / longSide : 1f;
            int nw = Math.Max(1, (int)Math.Round(w * scale));
            int nh = Math.Max(1, (int)Math.Round(h * scale));
            var bmp = new Bitmap(nw, nh, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, nw, nh));
            }
            return bmp;
        }

        public void Dispose()
        {
            _engine.Dispose();
            if (_layout != null) _layout.Dispose();
        }
    }
}
