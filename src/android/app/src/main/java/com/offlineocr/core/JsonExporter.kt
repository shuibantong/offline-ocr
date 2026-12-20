package com.offlineocr.core

import android.graphics.Bitmap
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream

/** 导出结构化 JSON（MinerU 形态）：页 → 版面区域 + 按阅读顺序的内容块。 */
object JsonExporter {

    fun export(doc: OcrDocument, jsonPath: String) {
        val jsonFile = File(jsonPath)
        val dir = jsonFile.parentFile ?: File(".")
        val imgDirName = jsonFile.nameWithoutExtension + "_images"
        val imgDir = File(dir, imgDirName)

        val root = JSONObject()
        root.put("engine", "离线OCR 1.0")
        root.put("source", doc.sourcePath)
        root.put("title", doc.title)
        root.put("page_count", doc.pages.size)

        val pages = JSONArray()
        for (page in doc.pages) {
            val pj = JSONObject()
            pj.put("page_index", page.pageIndex)
            pj.put("width", page.widthPx)
            pj.put("height", page.heightPx)
            pj.put("dpi", round1(page.dpi))
            pj.put("reading_order_applied", page.readingOrderApplied)
            pj.put("layout_ms", page.layoutMs)

            val regions = JSONArray()
            for (r in page.regions) {
                val rj = JSONObject()
                rj.put("type", LayoutDetector.kindName(r.kind))
                rj.put("box", box(r.box))
                rj.put("score", Math.round(r.score * 10000f) / 10000.0)
                if (r.relabeled) rj.put("origin_type", LayoutDetector.kindName(r.originKind))
                rj.put("reading_order", r.order)
                regions.put(rj)
            }
            pj.put("regions", regions)

            val blocks = JSONArray()
            var figNo = 0
            for (el in page.elements) {
                when (el) {
                    is ParagraphElement -> {
                        val b = el.para
                        val bj = JSONObject()
                        bj.put("type", if (b.headingLevel > 0) "title" else "text")
                        if (b.headingLevel > 0) bj.put("level", b.headingLevel)
                        bj.put("text", b.joinedText().trim())
                        bj.put("box", box(el.box))
                        bj.put("font_pt", round1(b.fontPt))
                        bj.put("align", alignName(b.align))
                        bj.put("lines", b.lines.size)
                        blocks.put(bj)
                    }

                    is TableElement -> {
                        val t = el.table
                        val bj = JSONObject()
                        bj.put("type", "table")
                        bj.put("box", box(el.box))
                        bj.put("rows", t.rows)
                        bj.put("cols", t.cols)
                        val cells = JSONArray()
                        for (c in t.cells) {
                            if (c.text.isEmpty() && c.rowSpan == 1 && c.colSpan == 1) continue
                            val cj = JSONObject()
                            cj.put("row", c.row)
                            cj.put("col", c.col)
                            if (c.rowSpan > 1) cj.put("row_span", c.rowSpan)
                            if (c.colSpan > 1) cj.put("col_span", c.colSpan)
                            cj.put("text", c.text)
                            cells.put(cj)
                        }
                        bj.put("cells", cells)
                        blocks.put(bj)
                    }

                    is FigureElement -> {
                        val bmp = el.figure.image ?: continue
                        figNo++
                        val fileName = "fig_p${page.pageIndex + 1}_$figNo.png"
                        val full = File(imgDir, fileName)
                        savePng(bmp, full)
                        el.figure.index = figNo
                        el.figure.savedPath = full.absolutePath

                        val bj = JSONObject()
                        bj.put("type", "figure")
                        bj.put("box", box(el.box))
                        bj.put("image", "$imgDirName/$fileName")
                        bj.put("caption", el.figure.caption)
                        blocks.put(bj)
                    }
                }
            }
            pj.put("blocks", blocks)
            pages.put(pj)
        }
        root.put("pages", pages)

        jsonFile.writeText(root.toString(2), Charsets.UTF_8)
    }

    private fun savePng(bmp: Bitmap, f: File) {
        f.parentFile?.mkdirs()
        FileOutputStream(f).use { bmp.compress(Bitmap.CompressFormat.PNG, 100, it) }
    }

    private fun box(r: RectF): JSONArray =
        JSONArray().put(Math.round(r.left)).put(Math.round(r.top))
            .put(Math.round(r.right)).put(Math.round(r.bottom))

    private fun round1(v: Float): Double = Math.round(v * 10f) / 10.0

    private fun alignName(a: TextAlign): String = when (a) {
        TextAlign.CENTER -> "center"
        TextAlign.RIGHT -> "right"
        TextAlign.JUSTIFY -> "justify"
        else -> "left"
    }
}
