package com.offlineocr.core

import android.graphics.Bitmap
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.FileOutputStream
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt

/** 纯本地生成 .docx（OOXML），保留字号、对齐、缩进、行距、段落、合并单元格与内嵌插图。 */
object DocxExporter {

    // A4 公文版式：上 37mm 下 35mm 左 28mm 右 26mm（1mm ≈ 56.7 twip）
    private const val PAGE_W = 11906
    private const val PAGE_H = 16838
    private const val MARGIN_TOP = 2098
    private const val MARGIN_BOTTOM = 1984
    private const val MARGIN_LEFT = 1587
    private const val MARGIN_RIGHT = 1474
    private const val CONTENT_W = PAGE_W - MARGIN_LEFT - MARGIN_RIGHT

    fun export(doc: OcrDocument, path: String) {
        val figures = ArrayList<Figure>()
        for (page in doc.pages) {
            for (el in page.elements) {
                if (el is FigureElement && el.figure.image != null) figures.add(el.figure)
            }
        }
        ZipOutputStream(FileOutputStream(File(path))).use { zip ->
            write(zip, "[Content_Types].xml", contentTypes(figures.size))
            write(zip, "_rels/.rels", rootRels())
            write(zip, "word/_rels/document.xml.rels", docRels(figures.size))
            write(zip, "word/styles.xml", styles())
            write(zip, "word/document.xml", document(doc, figures))
            write(zip, "docProps/core.xml", coreProps(doc))
            for (i in figures.indices) {
                writeBytes(zip, "word/media/image${i + 1}.png", png(figures[i].image!!))
            }
        }
    }

    /** 从纯文本重新生成 .docx（识别历史里导出用；不依赖原版面结构）。 */
    fun exportText(title: String, text: String, path: String) {
        ZipOutputStream(FileOutputStream(File(path))).use { zip ->
            write(zip, "[Content_Types].xml", contentTypes(0))
            write(zip, "_rels/.rels", rootRels())
            write(zip, "word/_rels/document.xml.rels", docRels(0))
            write(zip, "word/styles.xml", styles())
            write(zip, "word/document.xml", textDocument(text))
            write(zip, "docProps/core.xml", coreProps(title))
        }
    }

    private fun textDocument(text: String): String {
        val sb = StringBuilder()
        sb.append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>")
        sb.append("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">")
        sb.append("<w:body>")
        val lines = text.replace("\r\n", "\n").replace('\r', '\n').split('\n')
        for (line in lines) {
            if (line.isBlank()) {
                sb.append("<w:p/>")
                continue
            }
            sb.append("<w:p><w:pPr><w:spacing w:before=\"0\" w:after=\"0\" w:line=\"360\" w:lineRule=\"auto\"/></w:pPr>")
            sb.append("<w:r><w:rPr><w:rFonts w:ascii=\"Times New Roman\" w:hAnsi=\"Times New Roman\" w:eastAsia=\"宋体\"/>")
            sb.append("<w:sz w:val=\"28\"/><w:szCs w:val=\"28\"/></w:rPr>")
            sb.append("<w:t xml:space=\"preserve\">${escape(line)}</w:t></w:r></w:p>")
        }
        sb.append("<w:sectPr><w:pgSz w:w=\"$PAGE_W\" w:h=\"$PAGE_H\"/>")
        sb.append(
            "<w:pgMar w:top=\"$MARGIN_TOP\" w:right=\"$MARGIN_RIGHT\" w:bottom=\"$MARGIN_BOTTOM\"" +
                " w:left=\"$MARGIN_LEFT\" w:header=\"851\" w:footer=\"992\" w:gutter=\"0\"/>"
        )
        sb.append("<w:docGrid w:type=\"lines\" w:linePitch=\"312\"/></w:sectPr>")
        sb.append("</w:body></w:document>")
        return sb.toString()
    }

    private fun coreProps(titleText: String): String {
        val title = escape(if (titleText.isEmpty()) "离线OCR 识别结果" else titleText)
        return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\"" +
            " xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\"" +
            " xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<dc:title>$title</dc:title>" +
            "<dc:creator>离线OCR</dc:creator>" +
            "<cp:lastModifiedBy>离线OCR</cp:lastModifiedBy>" +
            "</cp:coreProperties>"
    }

    private fun png(bmp: Bitmap): ByteArray {
        val bos = ByteArrayOutputStream()
        bmp.compress(Bitmap.CompressFormat.PNG, 100, bos)
        return bos.toByteArray()
    }

    private fun writeBytes(zip: ZipOutputStream, name: String, content: ByteArray) {
        zip.putNextEntry(ZipEntry(name))
        zip.write(content)
        zip.closeEntry()
    }

    private fun write(zip: ZipOutputStream, name: String, content: String) {
        val e = ZipEntry(name)
        zip.putNextEntry(e)
        zip.write(content.toByteArray(Charsets.UTF_8))
        zip.closeEntry()
    }

    private fun contentTypes(imageCount: Int): String =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            (if (imageCount > 0) "<Default Extension=\"png\" ContentType=\"image/png\"/>" else "") +
            "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
            "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>" +
            "<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>" +
            "</Types>"

    private fun rootRels(): String =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
            "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/>" +
            "</Relationships>"

    private fun docRels(imageCount: Int): String {
        val sb = StringBuilder()
        sb.append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>")
        sb.append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">")
        sb.append("<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>")
        for (i in 0 until imageCount) {
            sb.append("<Relationship Id=\"rId${i + 2}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/image${i + 1}.png\"/>")
        }
        sb.append("</Relationships>")
        return sb.toString()
    }

    private fun styles(): String =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
            "<w:docDefaults><w:rPrDefault><w:rPr>" +
            "<w:rFonts w:ascii=\"Times New Roman\" w:hAnsi=\"Times New Roman\" w:eastAsia=\"宋体\"/>" +
            "<w:sz w:val=\"32\"/><w:szCs w:val=\"32\"/>" +
            "</w:rPr></w:rPrDefault>" +
            "<w:pPrDefault><w:pPr><w:widowControl w:val=\"0\"/><w:jc w:val=\"both\"/></w:pPr></w:pPrDefault>" +
            "</w:docDefaults>" +
            "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\">" +
            "<w:name w:val=\"Normal\"/><w:qFormat/></w:style>" +
            "</w:styles>"

    private fun coreProps(doc: OcrDocument): String = coreProps(doc.title)

    private fun document(doc: OcrDocument, figures: List<Figure>): String {
        val sb = StringBuilder()
        sb.append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>")
        sb.append("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"")
        sb.append(" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"")
        sb.append(" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\">")
        sb.append("<w:body>")

        val figIndex = HashMap<Figure, Int>()
        for (i in figures.indices) figIndex[figures[i]] = i
        var picId = 1

        for (i in doc.pages.indices) {
            val page = doc.pages[i]
            for (el in page.elements) {
                when (el) {
                    is ParagraphElement -> appendParagraph(sb, el.para)
                    is TableElement -> appendTable(sb, el.table)
                    is FigureElement -> {
                        val idx = figIndex[el.figure]
                        if (idx != null && el.figure.image != null) {
                            appendFigure(sb, el.figure, idx + 2, picId++, page)
                        }
                    }
                }
            }
            if (i < doc.pages.size - 1) {
                sb.append("<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>")
            }
        }

        sb.append("<w:sectPr><w:pgSz w:w=\"$PAGE_W\" w:h=\"$PAGE_H\"/>")
        sb.append(
            "<w:pgMar w:top=\"$MARGIN_TOP\" w:right=\"$MARGIN_RIGHT\" w:bottom=\"$MARGIN_BOTTOM\"" +
                " w:left=\"$MARGIN_LEFT\" w:header=\"851\" w:footer=\"992\" w:gutter=\"0\"/>"
        )
        sb.append("<w:docGrid w:type=\"lines\" w:linePitch=\"312\"/></w:sectPr>")
        sb.append("</w:body></w:document>")
        return sb.toString()
    }

    /** 内嵌插图：按插图宽度占页宽比例换算成版心内的显示尺寸，并附上图注。 */
    private fun appendFigure(sb: StringBuilder, fig: Figure, relId: Int, picId: Int, page: PageDoc) {
        val img = fig.image ?: return
        val ratio = fig.box.w / max(1f, page.widthPx.toFloat())
        var cx = (CONTENT_W * 635.0 * min(0.92f, max(0.12f, ratio))).toLong()
        var cy = (cx * img.height.toDouble() / max(1, img.width)).toLong()
        val maxCy = 5943600L   // 6.5 英寸
        if (cy > maxCy) {
            cx = (cx.toDouble() * maxCy / cy).toLong()
            cy = maxCy
        }

        sb.append("<w:p><w:pPr><w:spacing w:before=\"60\" w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/>")
        sb.append("<w:jc w:val=\"center\"/></w:pPr><w:r><w:drawing>")
        sb.append("<wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"")
        sb.append(" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"")
        sb.append(" xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">")
        sb.append("<wp:extent cx=\"$cx\" cy=\"$cy\"/>")
        sb.append("<wp:docPr id=\"$picId\" name=\"Picture $picId\"/>")
        sb.append("<wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect=\"1\"/></wp:cNvGraphicFramePr>")
        sb.append("<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">")
        sb.append("<pic:pic><pic:nvPicPr><pic:cNvPr id=\"${picId - 1}\" name=\"image${relId - 1}.png\"/>")
        sb.append("<pic:cNvPicPr/></pic:nvPicPr>")
        sb.append("<pic:blipFill><a:blip r:embed=\"rId$relId\"/>")
        sb.append("<a:stretch><a:fillRect/></a:stretch></pic:blipFill>")
        sb.append("<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"$cx\" cy=\"$cy\"/></a:xfrm>")
        sb.append("<a:prstGeom prst=\"rect\"/></pic:spPr></pic:pic></a:graphicData></a:graphic>")
        sb.append("</wp:inline></w:drawing></w:r></w:p>")

        if (fig.caption.isNotEmpty()) {
            sb.append("<w:p><w:pPr><w:jc w:val=\"center\"/></w:pPr>")
            sb.append("<w:r><w:rPr><w:rFonts w:ascii=\"Times New Roman\" w:hAnsi=\"Times New Roman\" w:eastAsia=\"宋体\"/>")
            sb.append("<w:sz w:val=\"20\"/><w:szCs w:val=\"20\"/></w:rPr>")
            sb.append("<w:t xml:space=\"preserve\">${escape(fig.caption)}</w:t></w:r></w:p>")
        }
    }

    private fun jcValue(a: TextAlign): String = when (a) {
        TextAlign.CENTER -> "center"
        TextAlign.RIGHT -> "right"
        TextAlign.JUSTIFY -> "both"
        else -> "left"
    }

    private fun appendParagraph(sb: StringBuilder, b: ParaBlock) {
        val splitLines = (b.align == TextAlign.CENTER || b.align == TextAlign.RIGHT) && b.lines.size > 1
        if (!splitLines) {
            appendParagraphRun(sb, b.joinedText(), b)
            return
        }
        for (line in b.lines) appendParagraphRun(sb, line.text, b)
    }

    private fun appendParagraphRun(sb: StringBuilder, text: String, b: ParaBlock) {
        var sz = (b.fontPt * 2).roundToInt()
        if (sz < 8) sz = 8
        if (sz > 200) sz = 200
        var line20 = (b.lineSpacingPt * 20).roundToInt()
        if (line20 < sz * 10) line20 = sz * 10

        sb.append("<w:p><w:pPr>")
        sb.append("<w:spacing w:before=\"0\" w:after=\"0\" w:line=\"$line20\" w:lineRule=\"exact\"/>")
        if (b.indentChars > 0.4f) {
            val chars = (b.indentChars * 100).roundToInt()
            sb.append("<w:ind w:firstLineChars=\"$chars\" w:firstLine=\"${(b.indentChars * b.fontPt * 20).roundToInt()}\"/>")
        }
        sb.append("<w:jc w:val=\"${jcValue(b.align)}\"/>")
        sb.append("</w:pPr>")

        var red = 0f
        var n = 0
        for (l in b.lines) {
            red += l.redRatio
            n++
        }
        red = if (n > 0) red / n else 0f

        sb.append("<w:r><w:rPr>")
        sb.append("<w:rFonts w:ascii=\"Times New Roman\" w:hAnsi=\"Times New Roman\" w:eastAsia=\"宋体\"/>")
        if (b.isHeading) sb.append("<w:b/>")
        if (red > 0.82f) sb.append("<w:color w:val=\"C00000\"/>")
        sb.append("<w:sz w:val=\"$sz\"/><w:szCs w:val=\"$sz\"/>")
        sb.append("</w:rPr><w:t xml:space=\"preserve\">${escape(text)}</w:t></w:r></w:p>")
    }

    private fun appendTable(sb: StringBuilder, t: OcrTable) {
        val tableWidth = t.box.w
        sb.append("<w:tbl><w:tblPr>")
        sb.append("<w:tblW w:w=\"$CONTENT_W\" w:type=\"dxa\"/>")
        sb.append("<w:jc w:val=\"center\"/>")
        sb.append("<w:tblBorders>")
        for (side in listOf("top", "left", "bottom", "right", "insideH", "insideV"))
            sb.append("<w:$side w:val=\"single\" w:sz=\"6\" w:space=\"0\" w:color=\"000000\"/>")
        sb.append("</w:tblBorders>")
        sb.append("<w:tblLayout w:type=\"fixed\"/>")
        sb.append("</w:tblPr>")

        sb.append("<w:tblGrid>")
        for (c in 0 until t.cols) {
            val w = t.colEdges[c + 1] - t.colEdges[c]
            val tw = (CONTENT_W * (w / max(1f, tableWidth))).roundToInt()
            sb.append("<w:gridCol w:w=\"$tw\"/>")
        }
        sb.append("</w:tblGrid>")

        for (r in 0 until t.rows) {
            sb.append("<w:tr>")
            var c = 0
            while (c < t.cols) {
                val cell = t.cellAt(r, c)
                if (cell == null) {
                    sb.append("<w:tc><w:tcPr><w:tcW w:w=\"0\" w:type=\"auto\"/></w:tcPr><w:p/></w:tc>")
                    c++
                    continue
                }
                val isStartRow = cell.row == r
                val isStartCol = cell.col == c
                val tcPr = StringBuilder("<w:tcPr><w:tcW w:w=\"0\" w:type=\"auto\"/>")
                if (cell.colSpan > 1 && isStartRow) tcPr.append("<w:gridSpan w:val=\"${cell.colSpan}\"/>")
                if (cell.rowSpan > 1) tcPr.append(if (isStartRow) "<w:vMerge w:val=\"restart\"/>" else "<w:vMerge/>")
                tcPr.append("<w:vAlign w:val=\"center\"/></w:tcPr>")

                sb.append("<w:tc>")
                sb.append(tcPr)

                if (!isStartRow || !isStartCol) {
                    sb.append("<w:p/></w:tc>")
                } else {
                    var sz = (cell.fontPt * 2).roundToInt()
                    if (sz < 8) sz = 8
                    sb.append("<w:p><w:pPr><w:spacing w:before=\"0\" w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/>")
                    sb.append("<w:jc w:val=\"${jcValue(cell.align)}\"/></w:pPr>")
                    sb.append("<w:r><w:rPr><w:rFonts w:ascii=\"Times New Roman\" w:hAnsi=\"Times New Roman\" w:eastAsia=\"宋体\"/>")
                    sb.append("<w:sz w:val=\"$sz\"/><w:szCs w:val=\"$sz\"/></w:rPr>")
                    sb.append("<w:t xml:space=\"preserve\">${escape(cell.text)}</w:t></w:r></w:p></w:tc>")
                }
                if (isStartRow) c += cell.colSpan else c++
            }
            sb.append("</w:tr>")
        }
        sb.append("</w:tbl>")
        sb.append("<w:p><w:pPr><w:spacing w:line=\"120\" w:lineRule=\"exact\"/></w:pPr></w:p>")
    }

    fun escape(s: String?): String {
        if (s.isNullOrEmpty()) return ""
        val sb = StringBuilder(s.length + 8)
        for (ch in s) {
            when (ch) {
                '&' -> sb.append("&amp;")
                '<' -> sb.append("&lt;")
                '>' -> sb.append("&gt;")
                '"' -> sb.append("&quot;")
                '\'' -> sb.append("&apos;")
                else -> if (ch.code < 0x20 && ch != '\t' && ch != '\n' && ch != '\r') sb.append(' ') else sb.append(ch)
            }
        }
        return sb.toString()
    }
}
