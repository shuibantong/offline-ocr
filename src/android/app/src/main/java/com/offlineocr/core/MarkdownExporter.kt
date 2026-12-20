package com.offlineocr.core

import android.graphics.Bitmap
import java.io.File
import java.io.FileOutputStream

/** 导出 Markdown（MinerU 形态）：标题分级、表格转 GFM、插图落盘并以相对路径引用。 */
object MarkdownExporter {

    fun export(doc: OcrDocument, mdPath: String) {
        val mdFile = File(mdPath)
        val dir = mdFile.parentFile ?: File(".")
        val imgDirName = mdFile.nameWithoutExtension + "_images"
        val imgDir = File(dir, imgDirName)

        val sb = StringBuilder()
        for (page in doc.pages) {
            var figNo = 0
            for (el in page.elements) {
                when (el) {
                    is ParagraphElement -> {
                        val text = el.para.joinedText().trim()
                        if (text.isEmpty()) continue
                        var lv = el.para.headingLevel
                        if (lv <= 0 && el.para.isHeading) lv = 2
                        if (lv > 0) {
                            sb.append("#".repeat(minOf(6, lv))).append(' ').append(escapeInline(text))
                        } else {
                            sb.append(escapeInline(text))
                        }
                        sb.append("\n\n")
                    }

                    is TableElement -> {
                        appendTable(sb, el.table)
                        sb.append('\n')
                    }

                    is FigureElement -> {
                        val bmp = el.figure.image ?: continue
                        figNo++
                        val fileName = "fig_p${page.pageIndex + 1}_$figNo.png"
                        val full = File(imgDir, fileName)
                        savePng(bmp, full)
                        el.figure.index = figNo
                        el.figure.savedPath = full.absolutePath
                        val cap = el.figure.caption
                        sb.append("![").append(escapeInline(cap)).append("](")
                            .append(imgDirName).append('/').append(fileName).append(")\n\n")
                        if (cap.isNotEmpty()) sb.append(escapeInline(cap)).append("\n\n")
                    }
                }
            }
        }

        mdFile.writeText(sb.toString(), Charsets.UTF_8)
    }

    private fun savePng(bmp: Bitmap, f: File) {
        f.parentFile?.mkdirs()
        FileOutputStream(f).use { bmp.compress(Bitmap.CompressFormat.PNG, 100, it) }
    }

    private fun appendTable(sb: StringBuilder, t: OcrTable) {
        val rows = ArrayList<List<String>>()
        for (r in 0 until t.rows) {
            val vals = ArrayList<String>()
            for (c in 0 until t.cols) {
                val cell = t.cellAt(r, c)
                val isOrigin = cell != null && cell.row == r && cell.col == c
                vals.add(if (isOrigin) cellText(cell!!.text) else "")
            }
            rows.add(vals)
        }
        if (rows.isEmpty()) return

        appendRow(sb, rows[0])
        appendRow(sb, List(t.cols) { "---" })
        for (r in 1 until rows.size) appendRow(sb, rows[r])
    }

    private fun appendRow(sb: StringBuilder, vals: List<String>) {
        sb.append('|')
        for (v in vals) sb.append(' ').append(v).append(" |")
        sb.append('\n')
    }

    private fun cellText(s: String?): String {
        if (s.isNullOrEmpty()) return ""
        return s.replace("|", "\\|").replace("\r", " ").replace("\n", " ").trim()
    }

    /** 避免正文被误认成 Markdown 语法，只处理行首与表格竖线。 */
    private fun escapeInline(s: String?): String {
        if (s.isNullOrEmpty()) return ""
        var t = s.replace("\r", "").replace("\n", "  \n").trimStart()
        if (t.isNotEmpty() && (t[0] == '#' || t[0] == '>' || t[0] == '-' || t[0] == '+' || t[0] == '*'))
            t = "\\" + t
        return t
    }
}
