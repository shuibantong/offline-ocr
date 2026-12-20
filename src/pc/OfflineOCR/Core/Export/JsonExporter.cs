using System;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OfflineOcr.Core.Model;

namespace OfflineOcr.Core.Export
{
    /// <summary>导出结构化 JSON（MinerU 形态）：页 → 版面区域 + 按阅读顺序的内容块。</summary>
    internal static class JsonExporter
    {
        public static void Export(OcrDocument doc, string jsonPath)
        {
            string dir = Path.GetDirectoryName(jsonPath);
            if (string.IsNullOrEmpty(dir)) dir = ".";
            string baseName = Path.GetFileNameWithoutExtension(jsonPath);
            string imgDirName = baseName + "_images";
            string imgDir = Path.Combine(dir, imgDirName);

            var root = new JObject();
            root["engine"] = "离线OCR 1.0";
            root["source"] = doc.SourcePath;
            root["title"] = doc.Title;
            root["page_count"] = doc.Pages.Count;

            var pages = new JArray();
            foreach (var page in doc.Pages)
            {
                var pj = new JObject();
                pj["page_index"] = page.PageIndex;
                pj["width"] = page.WidthPx;
                pj["height"] = page.HeightPx;
                pj["dpi"] = Math.Round(page.Dpi, 1);
                pj["reading_order_applied"] = page.ReadingOrderApplied;
                pj["layout_ms"] = page.LayoutMs;

                var regions = new JArray();
                foreach (var r in page.Regions)
                {
                    var rj = new JObject();
                    rj["type"] = r.KindName;
                    rj["box"] = Box(r.Box);
                    rj["score"] = Math.Round(r.Score, 4);
                    if (r.Relabeled) rj["origin_type"] = Layout.LayoutDetector.KindName(r.OriginKind);
                    rj["reading_order"] = r.Order;
                    regions.Add(rj);
                }
                pj["regions"] = regions;

                var blocks = new JArray();
                int figNo = 0;
                foreach (var el in page.Elements)
                {
                    var pe = el as ParagraphElement;
                    if (pe != null)
                    {
                        var b = pe.Para;
                        var bj = new JObject();
                        bj["type"] = b.HeadingLevel > 0 ? "title" : "text";
                        if (b.HeadingLevel > 0) bj["level"] = b.HeadingLevel;
                        bj["text"] = b.JoinedText().Trim();
                        bj["box"] = Box(el.Box);
                        bj["font_pt"] = b.FontPt;
                        bj["align"] = AlignName(b.Align);
                        bj["lines"] = b.Lines.Count;
                        blocks.Add(bj);
                        continue;
                    }

                    var te = el as TableElement;
                    if (te != null)
                    {
                        var t = te.Table;
                        var bj = new JObject();
                        bj["type"] = "table";
                        bj["box"] = Box(el.Box);
                        bj["rows"] = t.Rows;
                        bj["cols"] = t.Cols;
                        var cells = new JArray();
                        foreach (var c in t.Cells)
                        {
                            if (string.IsNullOrEmpty(c.Text) && c.RowSpan == 1 && c.ColSpan == 1) continue;
                            var cj = new JObject();
                            cj["row"] = c.Row;
                            cj["col"] = c.Col;
                            if (c.RowSpan > 1) cj["row_span"] = c.RowSpan;
                            if (c.ColSpan > 1) cj["col_span"] = c.ColSpan;
                            cj["text"] = c.Text;
                            cells.Add(cj);
                        }
                        bj["cells"] = cells;
                        blocks.Add(bj);
                        continue;
                    }

                    var fe = el as FigureElement;
                    if (fe != null && fe.Figure != null && fe.Figure.Image != null)
                    {
                        Directory.CreateDirectory(imgDir);
                        figNo++;
                        string fileName = string.Format("fig_p{0}_{1}.png", page.PageIndex + 1, figNo);
                        string full = Path.Combine(imgDir, fileName);
                        fe.Figure.Image.Save(full, ImageFormat.Png);
                        fe.Figure.Index = figNo;
                        fe.Figure.SavedPath = full;

                        var bj = new JObject();
                        bj["type"] = "figure";
                        bj["box"] = Box(el.Box);
                        bj["image"] = imgDirName + "/" + fileName;
                        bj["caption"] = fe.Figure.Caption;
                        blocks.Add(bj);
                    }
                }
                pj["blocks"] = blocks;
                pages.Add(pj);
            }
            root["pages"] = pages;

            File.WriteAllText(jsonPath, root.ToString(Formatting.Indented), new UTF8Encoding(false));
        }

        private static JArray Box(RectF r)
        {
            return new JArray(
                (int)Math.Round(r.Left), (int)Math.Round(r.Top),
                (int)Math.Round(r.Right), (int)Math.Round(r.Bottom));
        }

        private static string AlignName(TextAlign a)
        {
            switch (a)
            {
                case TextAlign.Center: return "center";
                case TextAlign.Right: return "right";
                case TextAlign.Justify: return "justify";
                default: return "left";
            }
        }
    }
}
