using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using OfflineOcr.Core.Model;

namespace OfflineOcr.Core.Export
{
    /// <summary>纯本地生成 .docx（OOXML），保留字号、对齐、缩进、行距、段落与合并单元格。</summary>
    internal static class DocxExporter
    {
        // A4 公文版式：上 37mm 下 35mm 左 28mm 右 26mm （1mm = 56.7 twip）
        private const int PageW = 11906;
        private const int PageH = 16838;
        private const int MarginTop = 2098;
        private const int MarginBottom = 1984;
        private const int MarginLeft = 1587;
        private const int MarginRight = 1474;
        private const int ContentW = PageW - MarginLeft - MarginRight;

        public static void Export(OcrDocument doc, string path)
        {
            var figures = new List<Figure>();
            foreach (var page in doc.Pages)
            {
                foreach (var el in page.Elements)
                {
                    var fe = el as FigureElement;
                    if (fe != null && fe.Figure != null && fe.Figure.Image != null) figures.Add(fe.Figure);
                }
            }

            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                Write(zip, "[Content_Types].xml", ContentTypes(figures.Count));
                Write(zip, "_rels/.rels", RootRels());
                Write(zip, "word/_rels/document.xml.rels", DocRels(figures.Count));
                Write(zip, "word/styles.xml", Styles());
                Write(zip, "word/document.xml", Document(doc, figures));
                Write(zip, "docProps/core.xml", CoreProps(doc));
                for (int i = 0; i < figures.Count; i++)
                    WriteBytes(zip, "word/media/image" + (i + 1) + ".png", Png(figures[i].Image));
            }
        }

        /// <summary>按纯文本重新生成 .docx（识别历史导出用，不依赖原版面结构）。</summary>
        public static void ExportText(string title, string text, string path)
        {
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                Write(zip, "[Content_Types].xml", ContentTypes(0));
                Write(zip, "_rels/.rels", RootRels());
                Write(zip, "word/_rels/document.xml.rels", DocRels(0));
                Write(zip, "word/styles.xml", Styles());
                Write(zip, "word/document.xml", TextDocument(text ?? ""));
                Write(zip, "docProps/core.xml", CoreProps(string.IsNullOrEmpty(title) ? "离线OCR 识别结果" : title));
            }
        }

        private static string TextDocument(string text)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>");
            string[] lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    sb.Append("<w:p/>");
                    continue;
                }
                sb.Append("<w:p><w:pPr><w:spacing w:before=\"0\" w:after=\"0\" w:line=\"360\" w:lineRule=\"auto\"/></w:pPr>");
                sb.Append("<w:r><w:rPr><w:rFonts w:ascii=\"Times New Roman\" w:hAnsi=\"Times New Roman\" w:eastAsia=\"宋体\"/>");
                sb.Append("<w:sz w:val=\"28\"/><w:szCs w:val=\"28\"/></w:rPr>");
                sb.Append("<w:t xml:space=\"preserve\">" + Escape(line) + "</w:t></w:r></w:p>");
            }
            sb.Append("<w:sectPr><w:pgSz w:w=\"" + PageW + "\" w:h=\"" + PageH + "\"/>");
            sb.Append("<w:pgMar w:top=\"" + MarginTop + "\" w:right=\"" + MarginRight + "\" w:bottom=\"" + MarginBottom
                + "\" w:left=\"" + MarginLeft + "\" w:header=\"851\" w:footer=\"992\" w:gutter=\"0\"/>");
            sb.Append("<w:docGrid w:type=\"lines\" w:linePitch=\"312\"/></w:sectPr></w:body></w:document>");
            return sb.ToString();
        }

        private static byte[] Png(System.Drawing.Bitmap bmp)
        {
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                return ms.ToArray();
            }
        }

        private static void WriteBytes(ZipArchive zip, string name, byte[] content)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var s = e.Open()) s.Write(content, 0, content.Length);
        }

        private static void Write(ZipArchive zip, string name, string content)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var s = e.Open())
            {
                var bytes = new UTF8Encoding(false).GetBytes(content);
                s.Write(bytes, 0, bytes.Length);
            }
        }

        private static string ContentTypes(int imageCount)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                + (imageCount > 0 ? "<Default Extension=\"png\" ContentType=\"image/png\"/>" : "")
                + "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>"
                + "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>"
                + "<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>"
                + "</Types>";
        }

        private static string RootRels()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>"
                + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/>"
                + "</Relationships>";
        }

        private static string DocRels(int imageCount)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            sb.Append("<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            for (int i = 0; i < imageCount; i++)
            {
                sb.Append("<Relationship Id=\"rId" + (i + 2) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/image" + (i + 1) + ".png\"/>");
            }
            sb.Append("</Relationships>");
            return sb.ToString();
        }

        private static string Styles()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">"
                + "<w:docDefaults><w:rPrDefault><w:rPr>"
                + "<w:rFonts w:ascii=\"Times New Roman\" w:hAnsi=\"Times New Roman\" w:eastAsia=\"宋体\"/>"
                + "<w:sz w:val=\"32\"/><w:szCs w:val=\"32\"/>"
                + "</w:rPr></w:rPrDefault>"
                + "<w:pPrDefault><w:pPr><w:widowControl w:val=\"0\"/><w:jc w:val=\"both\"/></w:pPr></w:pPrDefault>"
                + "</w:docDefaults>"
                + "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\">"
                + "<w:name w:val=\"Normal\"/><w:qFormat/></w:style>"
                + "</w:styles>";
        }

        private static string CoreProps(OcrDocument doc)
        {
            return CoreProps(string.IsNullOrEmpty(doc.Title) ? "离线OCR 识别结果" : doc.Title);
        }

        private static string CoreProps(string titleText)
        {
            string title = Escape(titleText);
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\""
                + " xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\""
                + " xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">"
                + "<dc:title>" + title + "</dc:title>"
                + "<dc:creator>离线OCR</dc:creator>"
                + "<cp:lastModifiedBy>离线OCR</cp:lastModifiedBy>"
                + "</cp:coreProperties>";
        }

        private static string Document(OcrDocument doc, List<Figure> figures)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"");
            sb.Append(" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"");
            sb.Append(" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\">");
            sb.Append("<w:body>");

            var figIndex = new Dictionary<Figure, int>();
            for (int i = 0; i < figures.Count; i++) figIndex[figures[i]] = i;
            int picId = 1;

            for (int i = 0; i < doc.Pages.Count; i++)
            {
                var page = doc.Pages[i];
                foreach (var el in page.Elements)
                {
                    var pe = el as ParagraphElement;
                    if (pe != null)
                    {
                        AppendParagraph(sb, pe.Para);
                        continue;
                    }
                    var te = el as TableElement;
                    if (te != null)
                    {
                        AppendTable(sb, te.Table);
                        continue;
                    }
                    var fe = el as FigureElement;
                    if (fe != null && fe.Figure != null && figIndex.ContainsKey(fe.Figure))
                    {
                        AppendFigure(sb, fe.Figure, figIndex[fe.Figure] + 2, picId++, page);
                    }
                }
                if (i < doc.Pages.Count - 1)
                {
                    // 分页符
                    sb.Append("<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>");
                }
            }

            sb.Append("<w:sectPr><w:pgSz w:w=\"" + PageW + "\" w:h=\"" + PageH + "\"/>");
            sb.Append("<w:pgMar w:top=\"" + MarginTop + "\" w:right=\"" + MarginRight + "\" w:bottom=\"" + MarginBottom
                + "\" w:left=\"" + MarginLeft + "\" w:header=\"851\" w:footer=\"992\" w:gutter=\"0\"/>");
            sb.Append("<w:docGrid w:type=\"lines\" w:linePitch=\"312\"/></w:sectPr>");
            sb.Append("</w:body></w:document>");
            return sb.ToString();
        }

        /// <summary>内嵌插图：按插图宽度占页宽比例换算成版心内的显示尺寸，并附上图注。</summary>
        private static void AppendFigure(StringBuilder sb, Figure fig, int relId, int picId, PageDoc page)
        {
            float ratio = fig.Box.W / Math.Max(1f, page.WidthPx);
            long cx = (long)(ContentW * 635.0 * Math.Min(0.92f, Math.Max(0.12f, ratio)));
            long cy = (long)(cx * (double)fig.Image.Height / Math.Max(1, fig.Image.Width));
            const long maxCy = 5943600L;   // 6.5 英寸
            if (cy > maxCy)
            {
                cx = (long)(cx * (double)maxCy / cy);
                cy = maxCy;
            }

            sb.Append("<w:p><w:pPr><w:spacing w:before=\"60\" w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/>");
            sb.Append("<w:jc w:val=\"center\"/></w:pPr><w:r><w:drawing>");
            sb.Append("<wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"");
            sb.Append(" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"");
            sb.Append(" xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">");
            sb.Append("<wp:extent cx=\"" + cx + "\" cy=\"" + cy + "\"/>");
            sb.Append("<wp:docPr id=\"" + picId + "\" name=\"Picture " + picId + "\"/>");
            sb.Append("<wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect=\"1\"/></wp:cNvGraphicFramePr>");
            sb.Append("<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">");
            sb.Append("<pic:pic><pic:nvPicPr><pic:cNvPr id=\"" + (picId - 1) + "\" name=\"image" + (relId - 1) + ".png\"/>");
            sb.Append("<pic:cNvPicPr/></pic:nvPicPr>");
            sb.Append("<pic:blipFill><a:blip r:embed=\"rId" + relId + "\"/>");
            sb.Append("<a:stretch><a:fillRect/></a:stretch></pic:blipFill>");
            sb.Append("<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"" + cx + "\" cy=\"" + cy + "\"/></a:xfrm>");
            sb.Append("<a:prstGeom prst=\"rect\"/></pic:spPr></pic:pic></a:graphicData></a:graphic>");
            sb.Append("</wp:inline></w:drawing></w:r></w:p>");

            if (!string.IsNullOrEmpty(fig.Caption))
            {
                sb.Append("<w:p><w:pPr><w:jc w:val=\"center\"/></w:pPr>");
                sb.Append("<w:r><w:rPr><w:rFonts w:ascii=\"Times New Roman\" w:hAnsi=\"Times New Roman\" w:eastAsia=\"宋体\"/>");
                sb.Append("<w:sz w:val=\"20\"/><w:szCs w:val=\"20\"/></w:rPr>");
                sb.Append("<w:t xml:space=\"preserve\">" + Escape(fig.Caption) + "</w:t></w:r></w:p>");
            }
        }

        private static string JcValue(TextAlign a)
        {
            switch (a)
            {
                case TextAlign.Center: return "center";
                case TextAlign.Right: return "right";
                case TextAlign.Justify: return "both";
                default: return "left";
            }
        }

        private static void AppendParagraph(StringBuilder sb, ParaBlock b)
        {
            bool splitLines = (b.Align == TextAlign.Center || b.Align == TextAlign.Right) && b.Lines.Count > 1;
            if (!splitLines)
            {
                AppendParagraphRun(sb, b.JoinedText(), b);
                return;
            }
            foreach (var line in b.Lines)
            {
                AppendParagraphRun(sb, line.Text, b);
            }
        }

        private static void AppendParagraphRun(StringBuilder sb, string text, ParaBlock b)
        {
            int sz = (int)Math.Round(b.FontPt * 2);
            if (sz < 8) sz = 8;
            if (sz > 200) sz = 200;
            int line20 = (int)Math.Round(b.LineSpacingPt * 20);
            if (line20 < sz * 10) line20 = sz * 10;

            sb.Append("<w:p><w:pPr>");
            sb.Append("<w:spacing w:before=\"0\" w:after=\"0\" w:line=\"" + line20 + "\" w:lineRule=\"exact\"/>");
            if (b.IndentChars > 0.4f)
            {
                int chars = (int)Math.Round(b.IndentChars * 100);
                sb.Append("<w:ind w:firstLineChars=\"" + chars + "\" w:firstLine=\"" + (int)Math.Round(b.IndentChars * b.FontPt * 20) + "\"/>");
            }
            sb.Append("<w:jc w:val=\"" + JcValue(b.Align) + "\"/>");
            sb.Append("</w:pPr>");

            float red = 0;
            int n = 0;
            foreach (var l in b.Lines) { red += l.RedRatio; n++; }
            red = n > 0 ? red / n : 0;

            sb.Append("<w:r><w:rPr>");
            sb.Append("<w:rFonts w:ascii=\"Times New Roman\" w:hAnsi=\"Times New Roman\" w:eastAsia=\"宋体\"/>");
            if (b.IsHeading) sb.Append("<w:b/>");
            if (red > 0.82f) sb.Append("<w:color w:val=\"C00000\"/>");
            sb.Append("<w:sz w:val=\"" + sz + "\"/><w:szCs w:val=\"" + sz + "\"/>");
            sb.Append("</w:rPr><w:t xml:space=\"preserve\">" + Escape(text) + "</w:t></w:r></w:p>");
        }

        private static void AppendTable(StringBuilder sb, OcrTable t)
        {
            float tableWidth = t.Box.W;
            sb.Append("<w:tbl><w:tblPr>");
            sb.Append("<w:tblW w:w=\"" + ContentW + "\" w:type=\"dxa\"/>");
            sb.Append("<w:jc w:val=\"center\"/>");
            sb.Append("<w:tblBorders>");
            foreach (var side in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
                sb.Append("<w:" + side + " w:val=\"single\" w:sz=\"6\" w:space=\"0\" w:color=\"000000\"/>");
            sb.Append("</w:tblBorders>");
            sb.Append("<w:tblLayout w:type=\"fixed\"/>");
            sb.Append("</w:tblPr>");

            sb.Append("<w:tblGrid>");
            for (int c = 0; c < t.Cols; c++)
            {
                float w = t.ColEdges[c + 1] - t.ColEdges[c];
                int tw = (int)Math.Round(ContentW * (w / Math.Max(1f, tableWidth)));
                sb.Append("<w:gridCol w:w=\"" + tw + "\"/>");
            }
            sb.Append("</w:tblGrid>");

            for (int r = 0; r < t.Rows; r++)
            {
                sb.Append("<w:tr>");
                int c = 0;
                while (c < t.Cols)
                {
                    var cell = t.CellAt(r, c);
                    if (cell == null)
                    {
                        sb.Append("<w:tc><w:tcPr><w:tcW w:w=\"0\" w:type=\"auto\"/></w:tcPr><w:p/></w:tc>");
                        c++;
                        continue;
                    }
                    bool isStartRow = cell.Row == r;
                    bool isStartCol = cell.Col == c;
                    var tcPr = new StringBuilder("<w:tcPr><w:tcW w:w=\"0\" w:type=\"auto\"/>");
                    if (cell.ColSpan > 1 && isStartRow)
                        tcPr.Append("<w:gridSpan w:val=\"" + cell.ColSpan + "\"/>");
                    if (cell.RowSpan > 1)
                        tcPr.Append(isStartRow ? "<w:vMerge w:val=\"restart\"/>" : "<w:vMerge/>");
                    tcPr.Append("<w:vAlign w:val=\"center\"/></w:tcPr>");

                    sb.Append("<w:tc>");
                    sb.Append(tcPr);

                    if (!isStartRow || !isStartCol)
                    {
                        sb.Append("<w:p/></w:tc>");
                    }
                    else
                    {
                        int sz = (int)Math.Round(cell.FontPt * 2);
                        if (sz < 8) sz = 8;
                        sb.Append("<w:p><w:pPr><w:spacing w:before=\"0\" w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/>");
                        sb.Append("<w:jc w:val=\"" + JcValue(cell.Align) + "\"/></w:pPr>");
                        sb.Append("<w:r><w:rPr><w:rFonts w:ascii=\"Times New Roman\" w:hAnsi=\"Times New Roman\" w:eastAsia=\"宋体\"/>");
                        sb.Append("<w:sz w:val=\"" + sz + "\"/><w:szCs w:val=\"" + sz + "\"/></w:rPr>");
                        sb.Append("<w:t xml:space=\"preserve\">" + Escape(cell.Text) + "</w:t></w:r></w:p></w:tc>");
                    }
                    if (isStartRow) c += cell.ColSpan;
                    else c++;
                }
                sb.Append("</w:tr>");
            }
            sb.Append("</w:tbl>");
            // 表后空段落，避免与下一段粘连
            sb.Append("<w:p><w:pPr><w:spacing w:line=\"120\" w:lineRule=\"exact\"/></w:pPr></w:p>");
        }

        internal static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&apos;"); break;
                    default:
                        if (ch < 0x20 && ch != '\t' && ch != '\n' && ch != '\r')
                            sb.Append(' ');
                        else
                            sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
