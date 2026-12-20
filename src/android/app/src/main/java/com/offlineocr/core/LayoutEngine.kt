package com.offlineocr.core

import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt

/** 版面分析：行归并→段落→对齐/字号/缩进/行距→表格结构还原。 */
class LayoutEngine(dpi: Float) {

    val dpi: Float = if (dpi <= 0f) 150f else dpi

    fun analyze(ink: InkAnalyzer, lines: List<OcrLine>, pageIndex: Int): PageDoc {
        val doc = PageDoc()
        doc.pageIndex = pageIndex
        doc.widthPx = ink.width
        doc.heightPx = ink.height
        doc.dpi = dpi

        // 1) 逐行测量墨迹（分黑/红掩码）
        for (l in lines) enrichLine(l, ink)

        // 2) 丢弃印章造成的伪文字行
        val kept = ArrayList<OcrLine>()
        for (l in lines) {
            if (l.bounds.h <= 0 || l.bounds.w <= 0) continue
            if (l.redRatio > 0.45f && l.score < 0.88f) continue
            kept.add(l)
        }

        // 3) 表格识别（基于墨迹框线，与文字行无关）
        val tables = detectTables(ink, kept)
        val inTable = tables.map { it.box.inflate(-2f) }

        // 4) 表格外文字 → 段落
        val free = ArrayList<OcrLine>()
        for (l in kept) {
            var inside = false
            for (r in inTable) {
                if (r.intersectionArea(l.bounds) > 0.55f * l.bounds.w * l.bounds.h) {
                    inside = true
                    break
                }
            }
            if (!inside) free.add(l)
        }

        val bodySize = estimateBodySize(free)
        val content = estimateContentBox(free, bodySize)

        val blocks = groupParagraphs(free, bodySize, content)
        for (b in blocks) {
            classifyAlignment(b, content, bodySize)
            measureSpacing(b)
            measureIndent(b)
        }

        // 5) 表格单元格文字
        for (t in tables) fillTableText(t, kept)

        // 6) 按纵向顺序合并元素
        val elements = ArrayList<PageElement>()
        for (b in blocks) elements.add(ParagraphElement(b.box, b))
        for (t in tables) elements.add(TableElement(t.box, t))
        elements.sortWith(compareBy({ it.box.top }, { it.box.left }))
        doc.elements.addAll(elements)
        doc.contentBox = content
        doc.lines.addAll(kept)
        return doc
    }

    private fun enrichLine(l: OcrLine, ink: InkAnalyzer) {
        val st = ink.measure(l.quad!!)
        l.redRatio = st.redRatio
        var px: Float
        if (st.redRatio > 0.82f) {
            // 纯红字（红头）：红/黑两种掩码分别测量后择优
            px = max(st.darkHeight, st.redHeight)
        } else {
            // 黑字压红章（落款、日期等）：只按黑色墨迹带测量，红章不参与
            px = st.darkHeight
        }
        l.inkHeightPx = px
        if (px <= 0f) px = l.bounds.h * 0.72f
        val pt = px * 72f / dpi / GLYPH_RATIO
        l.fontPt = snapFontSize(pt)
    }

    private fun estimateBodySize(lines: List<OcrLine>): Float {
        if (lines.isEmpty()) return 12f
        // 按字符数加权取众数（正文占绝大多数）
        val weights = HashMap<Float, Float>()
        for (l in lines) {
            val w = max(1, l.text.length).toFloat()
            weights[l.fontPt] = (weights[l.fontPt] ?: 0f) + w
        }
        var best = 12f
        var bestW = -1f
        for ((k, v) in weights) {
            if (v > bestW) {
                bestW = v
                best = k
            }
        }
        return best
    }

    private fun estimateContentBox(lines: List<OcrLine>, bodySize: Float): RectF {
        var body = lines.filter { abs(it.fontPt - bodySize) <= 1.2f && it.text.length >= 4 }
        if (body.isEmpty()) body = lines
        if (body.isEmpty()) return RectF(0f, 0f, 100f, 100f)
        val lefts = body.map { it.bounds.left }.sorted()
        val rights = body.map { it.bounds.right }.sorted()
        var left = Geo.percentile(lefts, 0.10f)
        val right = Geo.percentile(rights, 0.90f)
        if (right - left < 50f) {
            left = lefts.first()
            return RectF.fromLTRB(left, 0f, rights.last(), 0f)
        }
        return RectF.fromLTRB(left, 0f, right, 0f)
    }

    /** 行归并成段：同一段内行距稳定、字号接近、左界一致（首行缩进除外）。 */
    private fun groupParagraphs(lines: List<OcrLine>, bodySize: Float, content: RectF): List<ParaBlock> {
        val result = ArrayList<ParaBlock>()
        val sorted = lines.sortedWith(compareBy({ it.bounds.top }, { it.bounds.left }))
        val used = BooleanArray(sorted.size)
        for (i in sorted.indices) {
            if (used[i]) continue
            val block = ParaBlock()
            block.lines.add(sorted[i])
            used[i] = true
            var cur = sorted[i]

            var guard = 0
            while (guard++ < 300) {
                var best = -1
                var bestGap = Float.MAX_VALUE
                val h = max(1f, cur.bounds.h)
                for (j in sorted.indices) {
                    if (used[j]) continue
                    val cand = sorted[j]
                    if (cand.bounds.top < cur.bounds.top - 2f) continue
                    val gap = cand.bounds.top - cur.bounds.bottom
                    if (gap > h * 1.30f || gap < -h * 0.55f) continue
                    if (abs(cand.fontPt - cur.fontPt) > max(1.5f, cur.fontPt * 0.22f)) continue
                    val overlap = min(cur.bounds.right, cand.bounds.right) - max(cur.bounds.left, cand.bounds.left)
                    if (overlap < min(cur.bounds.w, cand.bounds.w) * 0.25f) continue
                    if (gap < bestGap) {
                        bestGap = gap
                        best = j
                    }
                }
                if (best < 0) break

                val nb = sorted[best]
                val em = if (cur.inkHeightPx > 0) cur.inkHeightPx / GLYPH_RATIO else cur.bounds.h * 1.15f
                // 上一行提前结束（未到版心右界）→ 本段结束
                val prevShort = cur.bounds.right < content.right - em * 1.2f
                if (prevShort && cur.bounds.w < content.w * 0.95f) break
                val delta = nb.bounds.left - cur.bounds.left
                // 相对上一行明显右移（首行缩进）→ 新段
                if (delta > em * 1.2f) break

                block.lines.add(nb)
                used[best] = true
                cur = nb
            }
            block.fontPt = block.lines.groupBy { it.fontPt }
                .maxByOrNull { it.value.size }!!.key
            result.add(block)
        }
        return result
    }

    /**
     * 对齐判定：居中必须同时满足"宽度明显小于版心 + 左右留白均非零 + 中线偏差极小"，
     * 满宽两端对齐的正文永远不会被判成居中。
     */
    fun classifyAlignment(b: ParaBlock, content: RectF, bodySize: Float) {
        // 首行缩进会缩短第一行宽度，用其余行判断版式更准
        val refLines = if (b.lines.size >= 2) b.lines.drop(1) else b.lines
        val first = refLines[0].bounds
        var l = first.left
        var t = first.top
        var r = first.right
        var bo = first.bottom
        for (i in 1 until refLines.size) {
            val x = refLines[i].bounds
            l = min(l, x.left); t = min(t, x.top)
            r = max(r, x.right); bo = max(bo, x.bottom)
        }
        val box = RectF.fromLTRB(l, t, r, bo)

        val cw = max(1f, content.w)
        val leftMargin = box.left - content.left
        val rightMargin = content.right - box.right
        val centerOffset = abs(box.centerX - (content.left + content.right) / 2f)
        val widthRatio = box.w / cw

        b.align = TextAlign.LEFT
        b.isCentered = false
        b.isHeading = false

        if (b.fontPt >= bodySize * 1.12f) {
            // 标题类：字号明显大于正文，且必须明显窄于版心并居中，页首不再无条件当标题
            if (widthRatio < 0.86f && leftMargin > cw * 0.04f && rightMargin > cw * 0.04f
                && centerOffset < cw * 0.035f
            ) {
                b.align = TextAlign.CENTER
                b.isCentered = true
                b.isHeading = true
            }
            return
        }

        val tinyRight = rightMargin < cw * 0.05f

        if (widthRatio < 0.82f && leftMargin > cw * 0.06f && rightMargin > cw * 0.06f
            && centerOffset < cw * 0.02f
        ) {
            b.align = TextAlign.CENTER
            b.isCentered = true
            return
        }

        if (tinyRight && leftMargin > cw * 0.18f) {
            b.align = TextAlign.RIGHT
            return
        }

        if (b.lines.size >= 2 && widthRatio > 0.88f) {
            b.align = TextAlign.JUSTIFY
            return
        }

        b.align = TextAlign.LEFT
    }

    private fun measureSpacing(b: ParaBlock) {
        if (b.lines.size >= 2) {
            val gaps = ArrayList<Float>()
            for (i in 1 until b.lines.size) {
                gaps.add(b.lines[i].bounds.bottom - b.lines[i - 1].bounds.bottom)
            }
            val g = Geo.median(gaps)
            b.lineSpacingPt = (Math.round(g * 72f / dpi * 2) / 2.0).toFloat()
        }
        if (b.lineSpacingPt <= 0f) b.lineSpacingPt = (Math.round(b.fontPt * 1.8 * 2) / 2.0).toFloat()
    }

    private fun measureIndent(b: ParaBlock) {
        b.indentChars = 0f
        if (b.lines.size < 2) return
        if (b.align == TextAlign.CENTER || b.align == TextAlign.RIGHT) return
        val firstLeft = b.lines[0].bounds.left
        val restLeft = b.lines.drop(1).minOf { it.bounds.left }
        val em = b.fontPt * dpi / 72f
        if (em <= 0f) return
        val diff = firstLeft - restLeft
        if (diff < em * 0.55f) return
        val chars = diff / em
        val snapped = Math.round(chars).toFloat()
        b.indentChars = if (snapped >= 1f && snapped <= 4f && abs(chars - snapped) < 0.45f) snapped
        else (Math.round(chars * 2) / 2f)
    }

    // ---------------- 表格 ----------------

    private fun detectTables(ink: InkAnalyzer, lines: List<OcrLine>): List<OcrTable> {
        val result = ArrayList<OcrTable>()
        val w = ink.width.toFloat()
        val h = ink.height.toFloat()
        var hs = ink.scanHorizontalLines(w * 0.22f, 8)
        val vs = ink.scanVerticalLines(h * 0.015f, 8)
        if (hs.size < 2 || vs.size < 2) return result

        hs = hs.sortedBy { it.y1 }
        val usedH = BooleanArray(hs.size)
        for (i in hs.indices) {
            if (usedH[i]) continue
            val group = ArrayList<Int>()
            group.add(i)
            var x1 = hs[i].x1
            var x2 = hs[i].x2
            var prevY = hs[i].y1
            for (j in i + 1 until hs.size) {
                if (usedH[j]) continue
                val r = hs[j]
                val ov = min(x2, r.x2) - max(x1, r.x1)
                val minW = min(x2 - x1, r.x2 - r.x1)
                if (minW <= 0f) continue
                if (ov / minW < 0.7f) continue
                if (r.y1 - prevY > h * 0.06f) break
                group.add(j)
                prevY = r.y1
                x1 = min(x1, r.x1)
                x2 = max(x2, r.x2)
            }
            if (group.size < 2) continue

            val top = group.minOf { hs[it].y1 }
            val bottom = group.maxOf { hs[it].y1 }
            val bandH = bottom - top
            if (bandH < 20f) continue // 单线或紧贴的双线 → 装饰线，不作为表格

            // 该带内纵向框线
            var cols = ArrayList<Float>()
            for (v in vs) {
                if (v.x1 < x1 - 4f || v.x1 > x2 + 4f) continue
                val cov = ink.verticalCoverage(v.x1, top + 3f, bottom - 3f)
                if (cov >= 0.62f) cols.add(v.x1)
            }
            cols = mergeNear(cols, max(4f, w * 0.004f))
            if (cols.size < 2) continue

            var rows = ArrayList<Float>()
            for (k in group) rows.add(hs[k].y1)
            rows = mergeNear(rows, max(4f, h * 0.003f))
            if (rows.size < 2) continue

            // 表格内必须有文字
            val textLines = lines.count {
                it.bounds.centerX > x1 - 4f && it.bounds.centerX < x2 + 4f &&
                    it.bounds.centerY > top - 4f && it.bounds.centerY < bottom + 4f
            }
            if (textLines < 2) continue

            val table = OcrTable()
            table.box = RectF.fromLTRB(x1, top, x2, bottom)
            table.rowEdges = rows.toFloatArray()
            table.colEdges = cols.toFloatArray()
            table.rows = rows.size - 1
            table.cols = cols.size - 1
            buildCells(ink, table)
            result.add(table)
            for (k in group) usedH[k] = true
        }
        return result
    }

    private fun mergeNear(vals: List<Float>, tol: Float): ArrayList<Float> {
        val res = ArrayList<Float>()
        for (v in vals.sorted()) {
            if (res.isEmpty() || abs(v - res[res.size - 1]) > tol) res.add(v)
        }
        return res
    }

    /** 依据框线是否存在判定合并单元格。 */
    private fun buildCells(ink: InkAnalyzer, t: OcrTable) {
        val r = t.rows
        val c = t.cols
        val rightBorder = Array(r) { BooleanArray(c) }
        val bottomBorder = Array(r) { BooleanArray(c) }
        for (row in 0 until r) {
            val yTop = t.rowEdges[row]
            val yBot = t.rowEdges[row + 1]
            for (col in 0 until c) {
                val xL = t.colEdges[col]
                val xR = t.colEdges[col + 1]
                rightBorder[row][col] = col == c - 1 || ink.verticalCoverage(xR, yTop + 4f, yBot - 4f) > 0.60f
                bottomBorder[row][col] = row == r - 1 || ink.horizontalCoverage(yBot, xL + 4f, xR - 4f) > 0.60f
            }
        }
        // 向下合并（跨行）
        val spanDown = Array(r) { IntArray(c) }
        for (col in 0 until c) {
            for (row in r - 1 downTo 0) {
                spanDown[row][col] = if (!bottomBorder[row][col] && row + 1 < r)
                    1 + spanDown[row + 1][col]
                else 1
            }
        }
        // 向右合并（跨列），仅在同一行区域内
        val spanRight = Array(r) { IntArray(c) }
        for (row in 0 until r) {
            for (col in c - 1 downTo 0) {
                spanRight[row][col] = if (!rightBorder[row][col] && col + 1 < c && spanDown[row][col] == 1)
                    1 + spanRight[row][col + 1]
                else 1
            }
        }

        t.cells.clear()
        for (row in 0 until r) {
            for (col in 0 until c) {
                val rs = spanDown[row][col]
                val cs = spanRight[row][col]
                if (rs > 1 && col > 0 && spanRight[row][col - 1] > 1) continue
                if (cs > 1 && row > 0 && spanDown[row - 1][col] > 1) continue
                var covered = false
                for (ex in t.cells) {
                    if (row >= ex.row && row < ex.row + ex.rowSpan && col >= ex.col && col < ex.col + ex.colSpan) {
                        covered = true
                        break
                    }
                }
                if (covered) continue
                val xL = t.colEdges[col]
                val xR = t.colEdges[min(c, col + cs)]
                val yT = t.rowEdges[row]
                val yB = t.rowEdges[min(r, row + rs)]
                val cell = TableCell()
                cell.row = row
                cell.col = col
                cell.rowSpan = rs
                cell.colSpan = cs
                cell.box = RectF.fromLTRB(xL, yT, xR, yB)
                cell.align = TextAlign.CENTER
                t.cells.add(cell)
            }
        }
    }

    private fun fillTableText(t: OcrTable, lines: List<OcrLine>) {
        for (cell in t.cells) {
            val inside = lines.filter {
                val cx = it.bounds.centerX
                val cy = it.bounds.centerY
                cx > cell.box.left + 1 && cx < cell.box.right - 1 && cy > cell.box.top + 1 && cy < cell.box.bottom - 1
            }.sortedWith(compareBy({ it.bounds.top }, { it.bounds.left }))
            if (inside.isEmpty()) continue
            cell.text = inside.joinToString("") { it.text.trim() }
            cell.fontPt = inside.groupBy { it.fontPt }.maxByOrNull { it.value.size }!!.key

            val bLeft = inside.minOf { it.bounds.left }
            val bRight = inside.maxOf { it.bounds.right }
            val leftMargin = bLeft - cell.box.left
            val rightMargin = cell.box.right - bRight
            val cw = max(1f, cell.box.w)
            cell.align = when {
                leftMargin < cw * 0.08f -> TextAlign.LEFT
                rightMargin < cw * 0.08f -> TextAlign.RIGHT
                else -> TextAlign.CENTER
            }
        }
    }

    companion object {
        /** 汉字墨迹高度与字号的换算比例（宋体/黑体，按实测标定）。 */
        const val GLYPH_RATIO = 0.90f

        /** 字号吸附到 0.5 磅，避免浮点抖动。 */
        fun snapFontSize(pt0: Float): Float {
            var pt = pt0
            if (pt < 3f) pt = 3f
            if (pt > 120f) pt = 120f
            return (Math.round(pt * 2) / 2.0).toFloat()
        }
    }
}
