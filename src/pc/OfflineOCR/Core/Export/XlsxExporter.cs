using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using OfflineOcr.Core.Model;

namespace OfflineOcr.Core.Export
{
    /// <summary>纯本地生成 .xlsx：表格逐行逐列写回，对齐方式随单元格填入，合并单元格还原。</summary>
    internal static class XlsxExporter
    {
        private sealed class StyleKey : IEquatable<StyleKey>
        {
            public int SizeHalfPt;
            public TextAlign Align;
            public bool Border;

            public bool Equals(StyleKey other)
            {
                return other != null && other.SizeHalfPt == SizeHalfPt && other.Align == Align && other.Border == Border;
            }

            public override bool Equals(object obj) { return Equals(obj as StyleKey); }

            public override int GetHashCode()
            {
                return SizeHalfPt * 31 + (int)Align * 7 + (Border ? 3 : 0);
            }
        }

        public static void Export(OcrDocument doc, string path)
        {
            var styles = new List<StyleKey>();
            var styleIndex = new Dictionary<StyleKey, int>();
            var fonts = new List<int>();          // 半磅字号
            var fontIndex = new Dictionary<int, int>();
            var sheets = new List<string>();
            var mergeSets = new List<string>();

            int GetStyle(int sizeHalfPt, TextAlign align, bool border)
            {
                var key = new StyleKey { SizeHalfPt = sizeHalfPt, Align = align, Border = border };
                int idx;
                if (styleIndex.TryGetValue(key, out idx)) return idx;
                if (!fontIndex.TryGetValue(sizeHalfPt, out idx))
                {
                    idx = fonts.Count;
                    fonts.Add(sizeHalfPt);
                    fontIndex[sizeHalfPt] = idx;
                }
                var k2 = new StyleKey { SizeHalfPt = sizeHalfPt, Align = align, Border = border };
                int si = styleIndex.Count;
                styleIndex[k2] = si;
                styles.Add(k2);
                return si;
            }

            for (int p = 0; p < doc.Pages.Count; p++)
            {
                var page = doc.Pages[p];
                var sb = new StringBuilder();
                sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");

                // 列宽
                float maxW = 0;
                foreach (var el in page.Elements)
                {
                    var te0 = el as TableElement;
                    if (te0 != null) maxW = Math.Max(maxW, te0.Box.Right);
                }
                sb.Append("<cols>");
                for (int c = 1; c <= 12; c++)
                {
                    double w = 11.5;
                    var firstTable = page.Elements.Count > 0 ? page.Elements[0] as TableElement : null;
                    if (firstTable != null && firstTable.Table.Cols >= c)
                    {
                        float px = firstTable.Table.ColEdges[c] - firstTable.Table.ColEdges[c - 1];
                        w = Math.Max(8, Math.Min(60, px / 7.0));
                    }
                    sb.Append("<col min=\"" + c + "\" max=\"" + c + "\" width=\"" + w.ToString("F1", CultureInfo.InvariantCulture) + "\" customWidth=\"1\"/>");
                }
                sb.Append("</cols><sheetData>");

                int rowCursor = 1;
                var merges = new List<string>();
                foreach (var el in page.Elements)
                {
                    var pe = el as ParagraphElement;
                    if (pe != null)
                    {
                        var b = pe.Para;
                        int sz = (int)Math.Round(b.FontPt * 2);
                        int st = GetStyle(sz, b.Align, false);
                        sb.Append("<row r=\"" + rowCursor + "\">");
                        sb.Append("<c r=\"A" + rowCursor + "\" s=\"" + st + "\" t=\"inlineStr\"><is><t xml:space=\"preserve\">"
                            + DocxExporter.Escape(b.JoinedText()) + "</t></is></c>");
                        sb.Append("</row>");
                        rowCursor++;
                        continue;
                    }
                    var te = el as TableElement;
                    if (te == null) continue;
                    var t = te.Table;
                    for (int r = 0; r < t.Rows; r++)
                    {
                        sb.Append("<row r=\"" + (rowCursor + r) + "\">");
                        for (int c = 0; c < t.Cols; c++)
                        {
                            var cell = t.CellAt(r, c);
                            if (cell == null || cell.Row != r || cell.Col != c) continue;
                            int sz = (int)Math.Round(cell.FontPt * 2);
                            int st = GetStyle(sz, cell.Align, true);
                            string addr = ColName(c + 1) + (rowCursor + r);
                            AppendCell(sb, addr, st, cell.Text);
                            if (cell.ColSpan > 1 || cell.RowSpan > 1)
                            {
                                string end = ColName(c + cell.ColSpan) + (rowCursor + r + cell.RowSpan - 1);
                                merges.Add(addr + ":" + end);
                            }
                        }
                        sb.Append("</row>");
                    }
                    rowCursor += t.Rows + 1;
                }
                sb.Append("</sheetData>");
                if (merges.Count > 0)
                {
                    sb.Append("<mergeCells count=\"" + merges.Count + "\">");
                    foreach (var m in merges) sb.Append("<mergeCell ref=\"" + m + "\"/>");
                    sb.Append("</mergeCells>");
                }
                sb.Append("</worksheet>");
                sheets.Add(sb.ToString());
            }

            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                Write(zip, "[Content_Types].xml", ContentTypes(doc.Pages.Count));
                Write(zip, "_rels/.rels", RootRels());
                Write(zip, "xl/workbook.xml", Workbook(doc));
                Write(zip, "xl/_rels/workbook.xml.rels", WorkbookRels(doc.Pages.Count));
                Write(zip, "xl/styles.xml", StylesXml(fonts, styles));
                for (int i = 0; i < sheets.Count; i++)
                    Write(zip, "xl/worksheets/sheet" + (i + 1) + ".xml", sheets[i]);
            }
        }

        private static void AppendCell(StringBuilder sb, string addr, int style, string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                sb.Append("<c r=\"" + addr + "\" s=\"" + style + "\"/>");
                return;
            }
            double num = 0;
            bool isNum = Regex.IsMatch(text, @"^-?\d+(\.\d+)?$")
                         && double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out num)
                         && !(text.Length > 1 && text[0] == '0');
            if (isNum)
            {
                sb.Append("<c r=\"" + addr + "\" s=\"" + style + "\"><v>"
                    + num.ToString(CultureInfo.InvariantCulture) + "</v></c>");
            }
            else
            {
                sb.Append("<c r=\"" + addr + "\" s=\"" + style + "\" t=\"inlineStr\"><is><t xml:space=\"preserve\">"
                    + DocxExporter.Escape(text) + "</t></is></c>");
            }
        }

        private static string ColName(int c)
        {
            var s = "";
            while (c > 0)
            {
                int m = (c - 1) % 26;
                s = (char)('A' + m) + s;
                c = (c - 1) / 26;
            }
            return s;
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

        private static string ContentTypes(int pages)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
            sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            for (int i = 1; i <= pages; i++)
                sb.Append("<Override PartName=\"/xl/worksheets/sheet" + i + ".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            sb.Append("</Types>");
            return sb.ToString();
        }

        private static string RootRels()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>"
                + "</Relationships>";
        }

        private static string Workbook(OcrDocument doc)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"");
            sb.Append(" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
            for (int i = 0; i < doc.Pages.Count; i++)
                sb.Append("<sheet name=\"第" + (i + 1) + "页\" sheetId=\"" + (i + 1) + "\" r:id=\"rId" + (i + 1) + "\"/>");
            sb.Append("</sheets></workbook>");
            return sb.ToString();
        }

        private static string WorkbookRels(int pages)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int i = 1; i <= pages; i++)
                sb.Append("<Relationship Id=\"rId" + i + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet" + i + ".xml\"/>");
            sb.Append("<Relationship Id=\"rId" + (pages + 1) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            sb.Append("</Relationships>");
            return sb.ToString();
        }

        private static string HorAlign(TextAlign a)
        {
            switch (a)
            {
                case TextAlign.Center: return "center";
                case TextAlign.Right: return "right";
                case TextAlign.Justify: return "justify";
                default: return "left";
            }
        }

        private static string StylesXml(List<int> fonts, List<StyleKey> styles)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            sb.Append("<fonts count=\"" + fonts.Count + "\">");
            foreach (var f in fonts)
            {
                sb.Append("<font><sz val=\"" + (f / 2.0).ToString("0.##", CultureInfo.InvariantCulture) + "\"/>");
                sb.Append("<name val=\"宋体\"/><charset val=\"134\"/></font>");
            }
            sb.Append("</fonts>");
            sb.Append("<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill>");
            sb.Append("<fill><patternFill patternType=\"gray125\"/></fill></fills>");
            sb.Append("<borders count=\"2\"><border><left/><right/><top/><bottom/><diagonal/></border>");
            sb.Append("<border><left style=\"thin\"/><right style=\"thin\"/><top style=\"thin\"/><bottom style=\"thin\"/><diagonal/></border></borders>");
            sb.Append("<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>");
            sb.Append("<cellXfs count=\"" + styles.Count + "\">");
            foreach (var s in styles)
            {
                int fid = 0;
                for (int i = 0; i < fonts.Count; i++) if (fonts[i] == s.SizeHalfPt) { fid = i; break; }
                sb.Append("<xf numFmtId=\"0\" fontId=\"" + fid + "\" fillId=\"0\" borderId=\"" + (s.Border ? 1 : 0)
                    + "\" xfId=\"0\" applyFont=\"1\" applyAlignment=\"1\" applyBorder=\"1\">");
                sb.Append("<alignment horizontal=\"" + HorAlign(s.Align) + "\" vertical=\"center\" wrapText=\"1\"/>");
                sb.Append("</xf>");
            }
            sb.Append("</cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>");
            sb.Append("</styleSheet>");
            return sb.ToString();
        }
    }
}
