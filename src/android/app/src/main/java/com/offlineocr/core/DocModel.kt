package com.offlineocr.core

import android.graphics.Bitmap

enum class TextAlign { LEFT, CENTER, RIGHT, JUSTIFY }

/** 版面区域类别（PP-Structure CDLA 的 10 类，顺序与模型输出一致）。 */
enum class RegionKind { TEXT, TITLE, FIGURE, FIGURE_CAPTION, TABLE, TABLE_CAPTION, HEADER, FOOTER, REFERENCE, EQUATION }

/** 版面模型给出的一个区域框（矩形，页面像素坐标）。 */
class LayoutRegion {
    var kind: RegionKind = RegionKind.TEXT
    var originKind: RegionKind = RegionKind.TEXT
    var box: RectF = RectF()
    var score: Float = 0f

    /** 阅读顺序（从 0 开始，-1 表示未参与排序）。 */
    var order: Int = -1

    /** 是否被后处理守卫改写过类别。 */
    var relabeled: Boolean = false
}

/** 从页面裁出的插图（含邻近图注）。 */
class Figure {
    var image: Bitmap? = null
    var box: RectF = RectF()
    var caption: String = ""

    /** 导出时的落盘路径（Markdown/JSON 引用）。 */
    var savedPath: String? = null
    var index: Int = 0
}

/** OCR 得到的一行文本（含几何与墨迹度量）。 */
class OcrLine {
    var quad: Quad? = null
    var text: String = ""
    var score: Float = 0f

    /** 该行墨迹带高度（像素），用于字号估算。 */
    var inkHeightPx: Float = 0f

    /** 红墨占比（0~1），用于识别红头与印章。 */
    var redRatio: Float = 0f

    /** 估算字号（磅）。 */
    var fontPt: Float = 12f

    val bounds: RectF get() = quad!!.bounds
}

/** 一个自然段（同一版式属性的若干行）。 */
class ParaBlock {
    val lines = ArrayList<OcrLine>()
    var align: TextAlign = TextAlign.LEFT
    var fontPt: Float = 12f

    /** 首行缩进字符数（0 表示无缩进）。 */
    var indentChars: Float = 0f

    /** 行距（磅）。 */
    var lineSpacingPt: Float = 0f

    var isHeading: Boolean = false
    var isCentered: Boolean = false

    /** 标题级别（0 表示正文；1 表示由版面 title 区域判定的一级标题）。 */
    var headingLevel: Int = 0

    val box: RectF
        get() {
            if (lines.isEmpty()) return RectF()
            val b = lines[0].bounds
            var l = b.left
            var t = b.top
            var r = b.right
            var bo = b.bottom
            for (i in 1 until lines.size) {
                val x = lines[i].bounds
                l = minOf(l, x.left); t = minOf(t, x.top)
                r = maxOf(r, x.right); bo = maxOf(bo, x.bottom)
            }
            return RectF.fromLTRB(l, t, r, bo)
        }

    fun text(): String = lines.joinToString("\n") { it.text }

    /** 段落正文：中文换行处直接拼接，英文单词之间补空格。 */
    fun joinedText(): String {
        val sb = StringBuilder()
        for (i in lines.indices) {
            if (i > 0) {
                val prev = if (sb.isNotEmpty()) sb[sb.length - 1] else ' '
                val next = if (lines[i].text.isNotEmpty()) lines[i].text[0] else ' '
                if (isAsciiWord(prev) && isAsciiWord(next)) sb.append(' ')
            }
            sb.append(lines[i].text)
        }
        return sb.toString()
    }

    private fun isAsciiWord(c: Char): Boolean =
        (c in 'a'..'z') || (c in 'A'..'Z') || (c in '0'..'9')
}

class TableCell {
    var row: Int = 0
    var col: Int = 0
    var rowSpan: Int = 1
    var colSpan: Int = 1
    var text: String = ""
    var align: TextAlign = TextAlign.CENTER
    var fontPt: Float = 10.5f
    var box: RectF = RectF()
}

class OcrTable {
    var box: RectF = RectF()
    var rows: Int = 0
    var cols: Int = 0
    var colEdges: FloatArray = FloatArray(0)
    var rowEdges: FloatArray = FloatArray(0)
    val cells = ArrayList<TableCell>()

    fun cellAt(row: Int, col: Int): TableCell? {
        for (c in cells) {
            if (row >= c.row && row < c.row + c.rowSpan && col >= c.col && col < c.col + c.colSpan) return c
        }
        return null
    }
}

sealed class PageElement {
    abstract val box: RectF
}

class ParagraphElement(override val box: RectF, val para: ParaBlock) : PageElement()

class TableElement(override val box: RectF, val table: OcrTable) : PageElement()

class FigureElement(override val box: RectF, val figure: Figure) : PageElement()

/** 单页识别结果。 */
class PageDoc {
    var pageIndex: Int = 0
    var widthPx: Int = 0
    var heightPx: Int = 0
    var dpi: Float = 200f
    val elements = ArrayList<PageElement>()
    val lines = ArrayList<OcrLine>()
    var contentBox: RectF = RectF()

    /** 版面区域（已按阅读顺序编号）；模型不可用时为空。 */
    val regions = ArrayList<LayoutRegion>()

    /** 版面分析耗时（毫秒）。 */
    var layoutMs: Long = 0

    /** 是否已按版面区域重排阅读顺序。 */
    var readingOrderApplied: Boolean = false

    fun plainText(): String {
        val sb = StringBuilder()
        appendPlain(sb, false)
        return sb.toString()
    }

    /** 制表符分隔文本：表格行用 \t 分隔单元格，粘贴到 Excel 可直接分列。 */
    fun tabText(): String {
        val sb = StringBuilder()
        appendPlain(sb, true)
        return sb.toString()
    }

    private fun appendPlain(sb: StringBuilder, tabs: Boolean) {
        for (e in elements) {
            when (e) {
                is ParagraphElement -> {
                    if (sb.isNotEmpty()) sb.append('\n')
                    sb.append(e.para.joinedText())
                }
                is TableElement -> {
                    val t = e.table
                    for (r in 0 until t.rows) {
                        val vals = ArrayList<String>()
                        for (c in 0 until t.cols) {
                            val cell = t.cellAt(r, c) ?: continue
                            if (cell.row == r && cell.col == c) vals.add(cell.text)
                        }
                        sb.append('\n')
                        sb.append(if (tabs) vals.joinToString("\t") else vals.joinToString(" "))
                    }
                }
                is FigureElement -> {
                    val cap = e.figure.caption
                    if (cap.isNotEmpty()) {
                        if (sb.isNotEmpty()) sb.append('\n')
                        sb.append(cap)
                    }
                }
            }
        }
    }
}

class OcrDocument {
    var sourcePath: String = ""
    var title: String = ""
    val pages = ArrayList<PageDoc>()

    fun allText(): String = pages.joinToString("\n\n") { it.plainText() }
}
