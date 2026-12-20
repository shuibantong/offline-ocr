using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace OfflineOcr
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--selftest")
            {
                RunSelfTest(args);
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                try
                {
                    File.AppendAllText(
                        Path.Combine(AppPaths.DataDir, "error.log"),
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + e.ExceptionObject + Environment.NewLine);
                }
                catch { }
            };
            Application.ThreadException += (s, e) => { };
            Application.Run(new UI.MainForm(args.Length > 0 ? args[0] : ""));
        }

        /// <summary>命令行自检：离线OCR.exe --selftest &lt;图片或PDF&gt; &lt;输出txt&gt; [模型目录]</summary>
        private static void RunSelfTest(string[] args)
        {
            var sb = new StringBuilder();
            string output = args.Length > 2 ? args[2] : Path.Combine(AppPaths.DataDir, "selftest.txt");
            try
            {
                string input = args.Length > 1 ? args[1] : "";
                string modelDir = args.Length > 3 ? args[3] : Path.Combine(AppPaths.ModelsDir, "ppocrv6-small");
                sb.AppendLine("model: " + modelDir);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Core.Ocr.OcrEngine.DebugDir = @"C:\Users\Administrator\Desktop\离线OCR-dev\dbg"; var engine = new Core.Ocr.OcrEngine(modelDir);
                sb.AppendLine("load ms: " + sw.ElapsedMilliseconds);

                var pages = new List<Tuple<int, Bitmap>>();
                if (input.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    using (var pdfDoc = PdfiumViewer.PdfDocument.Load(input))
                    {
                        for (int i = 0; i < pdfDoc.PageCount; i++)
                            pages.Add(Tuple.Create(i, Core.Pdf.PdfPageRenderer.Render(pdfDoc, i, 2400)));
                    }
                }
                else
                {
                    var img = Image.FromFile(input) as Bitmap;
                    pages.Add(Tuple.Create(0, new Bitmap(img)));
                }

                foreach (var p in pages)
                {
                    sw.Restart();
                    var lines = engine.Recognize(p.Item2, s => sb.AppendLine("  " + s));
                    sb.AppendLine(string.Format("page {0}: {1} lines in {2}ms", p.Item1, lines.Count, sw.ElapsedMilliseconds));
                    float dpi = p.Item2.Width / 8.268f;
                    var inkTest = new Core.Imaging.InkAnalyzer(p.Item2);
                    sb.AppendLine("ink dark=" + inkTest.DarkCount + " red=" + inkTest.RedCount + " size=" + p.Item2.Width + "x" + p.Item2.Height + " fmt=" + p.Item2.PixelFormat);
                    var layout = new Core.Layout.LayoutEngine(dpi);
                    var pd = layout.Analyze(p.Item2, lines, p.Item1);
                    string layoutModel = Path.Combine(AppPaths.ModelsDir, "layout", "layout_cdla.onnx");
                    using (var det = new Core.Layout.LayoutDetector(layoutModel))
                    {
                        sb.AppendLine("layout model: " + layoutModel + " available=" + det.Available);
                        var sw2 = System.Diagnostics.Stopwatch.StartNew();
                        var regions = det.Detect(p.Item2, lines, s => sb.AppendLine("  " + s));
                        sb.AppendLine("layout detect ms: " + sw2.ElapsedMilliseconds);
                        if (regions != null)
                        {
                            pd.Regions = regions;
                            foreach (var r in regions)
                            {
                                sb.AppendLine(string.Format("R {0,-14} {1:F3} {2} {3}",
                                    r.KindName, r.Score, r.Box, r.Relabeled ? "relabeled-from:" + Core.Layout.LayoutDetector.KindName(r.OriginKind) : ""));
                            }
                            Core.Layout.ReadingOrder.Arrange(pd, p.Item2);
                            sb.AppendLine("---- 阅读顺序 ----");
                            int idx = 0;
                            foreach (var r in pd.Regions)
                                sb.AppendLine(string.Format("O{0} {1} {2}", r.Order, r.KindName, r.Box));
                            foreach (var el in pd.Elements)
                            {
                                var fe = el as Core.Model.FigureElement;
                                if (fe != null)
                                {
                                    sb.AppendLine(string.Format("F{0} {1} {2}x{3} cap={4}",
                                        idx++, fe.Box, fe.Figure.Image.Width, fe.Figure.Image.Height, fe.Figure.Caption));
                                    continue;
                                }
                                var pe = el as Core.Model.ParagraphElement;
                                if (pe != null)
                                {
                                    sb.AppendLine(string.Format("P{0} {1} | {2}", idx++, pe.Para.HeadingLevel > 0 ? "H" + pe.Para.HeadingLevel : "T", pe.Para.JoinedText()));
                                    continue;
                                }
                                var te = el as Core.Model.TableElement;
                                if (te != null) sb.AppendLine(string.Format("T{0} {1}行x{2}列 {3}", idx++, te.Table.Rows, te.Table.Cols, te.Box));
                            }
                        }
                    }
                    sb.AppendLine("---- 结构 ----");
                    foreach (var l in pd.Lines)
                    {
                        var lb = l.Bounds;
                        sb.AppendLine(string.Format("L [{0,4:F0},{1,4:F0},{2,4:F0},{3,4:F0}] ink={4:F0} red={5:F2} pt={6} s={7:F2} {8}",
                            lb.X, lb.Y, lb.Right, lb.Bottom, l.InkHeightPx, l.RedRatio, l.FontPt, l.Score, l.Text));
                    }
                    foreach (var el in pd.Elements)
                    {
                        var pe = el as Core.Model.ParagraphElement;
                        if (pe != null)
                        {
                            var b = pe.Para;
                            sb.AppendLine(string.Format("P {0} {1}pt 缩进{2} 行距{3} 段首={4} | {5}",
                                b.Align, b.FontPt, b.IndentChars, b.LineSpacingPt,
                                b.Lines[0].Text.Length > 14 ? b.Lines[0].Text.Substring(0, 14) : b.Lines[0].Text,
                                b.JoinedText()));
                            continue;
                        }
                        var te = el as Core.Model.TableElement;
                        if (te != null)
                        {
                            var t = te.Table;
                            sb.AppendLine(string.Format("T {0}行 x {1}列 box={2} 单元格={3}", t.Rows, t.Cols, t.Box, t.Cells.Count));
                            foreach (var c in t.Cells)
                                sb.AppendLine(string.Format("   cell r{0}c{1} span{2}x{3} {4} | {5}", c.Row, c.Col, c.RowSpan, c.ColSpan, c.Align, c.Text));
                        }
                    }
                    sb.AppendLine("---- 排版文本 ----");
                    sb.AppendLine(pd.PlainText());
                    sb.AppendLine("---- TSV ----");
                    sb.AppendLine(pd.TabText());
                    p.Item2.Dispose();
                }

                // 导出验证
                var processor = new Core.DocumentProcessor(modelDir);
                var doc = processor.Process(input, null, s => sb.AppendLine("  " + s), System.Threading.CancellationToken.None);
                processor.Dispose();
                string outDir = Path.Combine(@"C:\Users\Administrator\Desktop\离线OCR-dev\out");
                Directory.CreateDirectory(outDir);
                string baseName = Path.GetFileNameWithoutExtension(input);
                Core.Export.DocxExporter.Export(doc, Path.Combine(outDir, baseName + ".docx"));
                Core.Export.XlsxExporter.Export(doc, Path.Combine(outDir, baseName + ".xlsx"));
                Core.Export.MarkdownExporter.Export(doc, Path.Combine(outDir, baseName + ".md"));
                Core.Export.JsonExporter.Export(doc, Path.Combine(outDir, baseName + ".json"));
                sb.AppendLine("exported: " + outDir);
                engine.Dispose();
            }
            catch (Exception ex)
            {
                sb.AppendLine("ERROR: " + ex);
            }
            File.WriteAllText(output, sb.ToString(), new UTF8Encoding(false));
        }
    }
}
