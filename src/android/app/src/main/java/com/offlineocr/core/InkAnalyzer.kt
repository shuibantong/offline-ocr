package com.offlineocr.core

import kotlin.math.max
import kotlin.math.min

class InkStats {
    /** 黑色墨迹带高度（像素）。 */
    var darkHeight: Float = 0f

    /** 红色墨迹带高度（像素）。 */
    var redHeight: Float = 0f

    /** 红墨占比 0~1。 */
    var redRatio: Float = 0f
    var columns: Int = 0
}

class RuleSegment(
    var x1: Float,
    var y1: Float,
    var x2: Float,
    var y2: Float,
    var thickness: Float,
    var horizontal: Boolean
)

/**
 * 页面墨迹分析：分别建立"黑色墨迹"与"红色墨迹"掩码。
 * 字号测量对"红头压黑字""黑字压红章"分别取掩码并择优，落款/日期只按黑色墨迹带测量。
 */
class InkAnalyzer(pixels: IntArray, val width: Int, val height: Int) {
    private val dark = ByteArray(width * height)
    private val red = ByteArray(width * height)

    var darkCount: Long = 0
        private set
    var redCount: Long = 0
        private set

    init {
        var dc = 0L
        var rc = 0L
        for (i in pixels.indices) {
            val c = pixels[i]
            val r = (c shr 16) and 0xFF
            val g = (c shr 8) and 0xFF
            val b = c and 0xFF
            val mn = min(r, min(g, b))
            val mx = max(r, max(g, b))
            // 先判红色：偏红的像素一律算红墨（含印章压字产生的暗红），避免污染黑色墨迹带
            if (r > 80 && r - g > 25 && r - b > 25) {
                red[i] = 1
                rc++
            } else if (mn < 120 && (mx - mn) < 45) {
                dark[i] = 1
                dc++
            }
        }
        darkCount = dc
        redCount = rc
    }

    fun isDark(x: Int, y: Int): Boolean {
        if (x < 0 || y < 0 || x >= width || y >= height) return false
        return dark[y * width + x].toInt() != 0
    }

    fun isRed(x: Int, y: Int): Boolean {
        if (x < 0 || y < 0 || x >= width || y >= height) return false
        return red[y * width + x].toInt() != 0
    }

    private fun isDarkOrRed(x: Int, y: Int): Boolean {
        if (x < 0 || y < 0 || x >= width || y >= height) return false
        val i = y * width + x
        return dark[i].toInt() != 0 || red[i].toInt() != 0
    }

    /** 测量一行文本的墨迹高度（黑色 / 红色分别统计）。 */
    fun measure(q: Quad): InkStats {
        val b = q.bounds
        val x0 = max(0, Math.floor(b.left.toDouble()).toInt())
        val x1 = min(width - 1, Math.ceil(b.right.toDouble()).toInt())
        val y0 = max(0, Math.floor(b.top.toDouble()).toInt())
        val y1 = min(height - 1, Math.ceil(b.bottom.toDouble()).toInt())
        val stats = InkStats()
        if (x1 <= x0 || y1 <= y0) return stats

        val w = x1 - x0 + 1
        val h = y1 - y0 + 1
        val darkRow = IntArray(h)
        val redRow = IntArray(h)
        val darkCol = IntArray(w)
        val redCol = IntArray(w)
        var darkPx = 0L
        var redPx = 0L
        for (y in y0..y1) {
            val rowOff = y * width + x0
            var dCnt = 0
            var rCnt = 0
            for (x in 0 until w) {
                val i = rowOff + x
                if (dark[i].toInt() != 0) {
                    dCnt++
                    darkCol[x]++
                } else if (red[i].toInt() != 0) {
                    rCnt++
                    redCol[x]++
                }
            }
            darkRow[y - y0] = dCnt
            redRow[y - y0] = rCnt
            darkPx += dCnt
            redPx += rCnt
        }

        // 行列规整的框线会污染字号测量：占满整宽的行 / 整高的列视为框线，剔除后再量墨迹带
        val rowRuleMin = (w * 0.72f).toInt()
        val colRuleMin = (h * 0.78f).toInt()
        val darkRow2 = IntArray(h)
        val redRow2 = IntArray(h)
        for (yy in 0 until h) {
            if (darkRow[yy] >= rowRuleMin) continue
            if (redRow[yy] >= rowRuleMin) continue
            var d = 0
            var r = 0
            for (x in 0 until w) {
                if (darkCol[x] >= colRuleMin || redCol[x] >= colRuleMin) continue
                val i = (y0 + yy) * width + x0 + x
                if (dark[i].toInt() != 0) d++ else if (red[i].toInt() != 0) r++
            }
            darkRow2[yy] = d
            redRow2[yy] = r
        }

        stats.columns = w
        stats.darkHeight = bandHeight(darkRow2, w)
        stats.redHeight = bandHeight(redRow2, w)
        val total = darkPx + redPx
        stats.redRatio = if (total > 0) redPx.toFloat() / total else 0f
        return stats
    }

    /**
     * 墨迹带高度：取"该行墨点数达到阈值"的最高/最低行，避免中位数列高被字内空白低估。
     */
    private fun bandHeight(rowCounts: IntArray, lineWidth: Int): Float {
        val th = max(1, (lineWidth * 0.002f).toInt())
        var top = -1
        var bottom = -1
        for (y in rowCounts.indices) {
            if (rowCounts[y] >= th) {
                top = y
                break
            }
        }
        for (y in rowCounts.indices.reversed()) {
            if (rowCounts[y] >= th) {
                bottom = y
                break
            }
        }
        if (top < 0 || bottom < top) return 0f
        return (bottom - top + 1).toFloat()
    }

    /** 扫描横向框线/装饰线。 */
    fun scanHorizontalLines(minLength: Float, maxThickness: Int): List<RuleSegment> {
        val list = ArrayList<RuleSegment>()
        var y = 0
        while (y < height) {
            var bestStart = -1
            var bestLen = 0
            var runStart = -1
            for (x in 0 until width) {
                val on = isDarkOrRed(x, y)
                if (on) {
                    if (runStart < 0) runStart = x
                } else {
                    if (runStart >= 0) {
                        val len = x - runStart
                        if (len > bestLen) {
                            bestLen = len
                            bestStart = runStart
                        }
                        runStart = -1
                    }
                }
            }
            if (runStart >= 0) {
                val len = width - runStart
                if (len > bestLen) {
                    bestLen = len
                    bestStart = runStart
                }
            }
            if (bestLen >= minLength) {
                var thick = 1
                var yy = y + 1
                var miss = 0
                while (yy < height && thick < maxThickness + 1) {
                    if (rowRunLength(bestStart, yy, bestLen * 0.8f) >= bestLen * 0.8f) {
                        thick++
                        miss = 0
                    } else {
                        miss++
                        if (miss >= 2) break
                    }
                    yy++
                }
                if (thick <= maxThickness) {
                    list.add(
                        RuleSegment(
                            bestStart.toFloat(), y + thick / 2f,
                            (bestStart + bestLen - 1).toFloat(), y + thick / 2f,
                            thick.toFloat(), true
                        )
                    )
                    y += thick + 1
                    continue
                }
            }
            y++
        }
        return list
    }

    private fun rowRunLength(x0: Int, y: Int, minLen: Float): Int {
        if (y < 0 || y >= height) return 0
        var run = 0
        var best = 0
        var x = max(0, x0 - 2)
        val end = min(width, x0 + minLen.toInt() + 4)
        while (x < end) {
            if (isDarkOrRed(x, y)) {
                run++
                if (run > best) best = run
            } else run = 0
            x++
        }
        return best
    }

    /** 扫描纵向框线。 */
    fun scanVerticalLines(minLength: Float, maxThickness: Int): List<RuleSegment> {
        val list = ArrayList<RuleSegment>()
        var x = 0
        while (x < width) {
            var bestStart = -1
            var bestLen = 0
            var runStart = -1
            for (y in 0 until height) {
                val on = isDarkOrRed(x, y)
                if (on) {
                    if (runStart < 0) runStart = y
                } else {
                    if (runStart >= 0) {
                        val len = y - runStart
                        if (len > bestLen) {
                            bestLen = len
                            bestStart = runStart
                        }
                        runStart = -1
                    }
                }
            }
            if (runStart >= 0) {
                val len = height - runStart
                if (len > bestLen) {
                    bestLen = len
                    bestStart = runStart
                }
            }
            if (bestLen >= minLength) {
                var thick = 1
                var xx = x + 1
                var miss = 0
                while (xx < width && thick < maxThickness + 1) {
                    if (columnRunLength(bestStart, xx, bestLen * 0.8f) >= bestLen * 0.8f) {
                        thick++
                        miss = 0
                    } else {
                        miss++
                        if (miss >= 2) break
                    }
                    xx++
                }
                if (thick <= maxThickness) {
                    list.add(
                        RuleSegment(
                            x + thick / 2f, bestStart.toFloat(),
                            x + thick / 2f, (bestStart + bestLen - 1).toFloat(),
                            thick.toFloat(), false
                        )
                    )
                    x += thick + 1
                    continue
                }
            }
            x++
        }
        return list
    }

    private fun columnRunLength(y0: Int, x: Int, minLen: Float): Int {
        if (x < 0 || x >= width) return 0
        var run = 0
        var best = 0
        var y = max(0, y0 - 2)
        val end = min(height, y0 + minLen.toInt() + 4)
        while (y < end) {
            if (isDarkOrRed(x, y)) {
                run++
                if (run > best) best = run
            } else run = 0
            y++
        }
        return best
    }

    /** 判断某段竖线在给定纵向区间是否存在（用于合并单元格判定）。 */
    fun verticalCoverage(x: Float, yTop: Float, yBot: Float): Float {
        val xi = Math.round(x)
        val y0 = Math.round(yTop)
        val y1 = Math.round(yBot)
        if (y1 <= y0) return 0f
        var hit = 0
        for (y in y0..y1) {
            var on = false
            for (d in -2..2) {
                if (isDarkOrRed(xi + d, y)) {
                    on = true
                    break
                }
            }
            if (on) hit++
        }
        return hit.toFloat() / (y1 - y0 + 1)
    }

    fun horizontalCoverage(y: Float, xLeft: Float, xRight: Float): Float {
        val yi = Math.round(y)
        val x0 = Math.round(xLeft)
        val x1 = Math.round(xRight)
        if (x1 <= x0) return 0f
        var hit = 0
        for (x in x0..x1) {
            var on = false
            for (d in -2..2) {
                if (isDarkOrRed(x, yi + d)) {
                    on = true
                    break
                }
            }
            if (on) hit++
        }
        return hit.toFloat() / (x1 - x0 + 1)
    }
}
