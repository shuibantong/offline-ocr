using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using OfflineOcr.Core.Model;

namespace OfflineOcr.Core.Export
{
    /// <summary>导出 Markdown（MinerU 形态）：标题分级、表格转 GFM、插图落盘并以相对路径引用。</summary>
    internal static class MarkdownExporter
    {
        public static void Export(OcrDocument doc, string mdPath)
        {
            string dir = Path.GetDirectoryName(mdPath);
            if (string.IsNullOrEmpty(dir)) dir = ".";
            string baseName = Path.GetFileNameWithoutExtension(mdPath);
            string imgDirName = baseName + "_images";
            string imgDir = Path.Combine(dir, imgDirName);

            var sb = new StringBuilder();
            foreach (var page in doc.Pages)
            {
                int figNo = 0;
                foreach (var el in page.Elements)
                {
                    var pe = el as ParagraphElement;
                    if (pe != null)
                    {
                        string text = pe.Para.JoinedText().Trim();
                        if (text.Length == 0) continue;
                        int lv = pe.Para.HeadingLevel;
                        if (lv <= 0 && pe.Para.IsHeading) lv = 2;
                        if (lv > 0)
                            sb.Append(new string('#', Math.Min(6, lv))).Append(' ').Append(EscapeInline(text));
                        else
                            sb.Append(EscapeInline(text));
                        sb.Append("\n\n");
                        continue;
                    }

                    var te = el as TableElement;
                    if (te != null)
                    {
                        AppendTable(sb, te.Table);
                        sb.Append('\n');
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
                        sb.Append("![").Append(EscapeInline(fe.Figure.Caption)).Append("](")
                          .Append(imgDirName).Append('/').Append(fileName).Append(")\n\n");
                        if (!string.IsNullOrEmpty(fe.Figure.Caption))
                            sb.Append(EscapeInline(fe.Figure.Caption)).Append("\n\n");
                    }
                }
            }

            File.WriteAllText(mdPath, sb.ToString(), new UTF8Encoding(false));
        }

        private static void AppendTable(StringBuilder sb, OcrTable t)
        {
            var rows = new List<List<string>>();
            for (int r = 0; r < t.Rows; r++)
            {
                var vals = new List<string>();
                for (int c = 0; c < t.Cols; c++)
                {
                    var cell = t.CellAt(r, c);
                    bool isOrigin = cell != null && cell.Row == r && cell.Col == c;
                    vals.Add(isOrigin ? CellText(cell.Text) : "");
                }
                rows.Add(vals);
            }
            if (rows.Count == 0) return;

            AppendRow(sb, rows[0]);
            var sep = new List<string>();
            for (int c = 0; c < t.Cols; c++) sep.Add("---");
            AppendRow(sb, sep);
            for (int r = 1; r < rows.Count; r++) AppendRow(sb, rows[r]);
        }

        private static void AppendRow(StringBuilder sb, List<string> vals)
        {
            sb.Append('|');
            foreach (var v in vals) sb.Append(' ').Append(v).Append(" |");
            sb.Append('\n');
        }

        private static string CellText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ").Trim();
        }

        /// <summary>避免正文被误认成 Markdown 语法，只处理行首与表格竖线。</summary>
        private static string EscapeInline(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = s.Replace("\r", "").Replace("\n", "  \n");
            t = t.TrimStart();
            if (t.Length > 0 && (t[0] == '#' || t[0] == '>' || t[0] == '-' || t[0] == '+' || t[0] == '*'))
                t = "\\" + t;
            return t;
        }
    }
}
