package com.offlineocr.core

import android.graphics.Bitmap
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/**
 * 阅读顺序与插图抽取：先按版面区域做 XY-cut 切分（多栏页面按栏内先后、栏间左右），
 * 再把段落/表格归入区域，最后把 figure 区域裁成插图并吸附邻近图注。
 */
object ReadingOrder {

    private class Slot(val region: LayoutRegion) {
        val items = ArrayList<PageElement>()
        var consumed = false
        var synthetic = false
    }

    /** 就地重排 page.elements，并写入插图元素与区域阅读序号。 */
    fun arrange(page: PageDoc, bmp: Bitmap) {
        val regions = page.regions
        if (regions.isEmpty()) return

        val slots = ArrayList<Slot>(regions.size + 4)
        for (r in regions) slots.add(Slot(r))

        // 1) 元素归属：中心点落在区域内、或重叠面积占自身一半以上
        val orphans = ArrayList<PageElement>()
        for (el in page.elements) {
            var best = -1
            var bestScore = 0f
            for (i in regions.indices) {
                val rb = regions[i].box
                val inter = rb.intersectionArea(el.box)
                val own = max(1f, el.box.w * el.box.h)
                val ratio = inter / own
                val centerIn = el.box.centerX >= rb.left && el.box.centerX <= rb.right &&
                    el.box.centerY >= rb.top && el.box.centerY <= rb.bottom
                val score = ratio + if (centerIn) 0.6f else 0f
                if (score > bestScore) {
                    bestScore = score
                    best = i
                }
            }
            if (best >= 0 && bestScore >= 0.6f) slots[best].items.add(el)
            else orphans.add(el)
        }

        // 2) 未被任何区域覆盖的元素：各自补一个合成区域参与排序，保证不漏内容
        for (el in orphans) {
            val s = Slot(LayoutRegion().also {
                it.kind = RegionKind.TEXT
                it.originKind = RegionKind.TEXT
                it.box = el.box
                it.score = 0f
                it.relabeled = true
            })
            s.items.add(el)
            s.synthetic = true
            slots.add(s)
        }

        // 3) 区域排序：先探测栏间空白（判断是否多栏），跨栏元素作为上下分隔带
        val minGapX = max(8f, page.widthPx * 0.02f)
        val minGapY = max(8f, page.heightPx * 0.012f)
        val ordered = orderSlots(slots, page.widthPx.toFloat(), page.heightPx.toFloat())

        // 4) 图注吸附：figure 区域就近吸收 figure_caption 区域
        val captions = HashMap<LayoutRegion, String>()
        for (s in ordered) {
            if (s.region.kind != RegionKind.FIGURE) continue
            val cap = findCaption(s, ordered, page) ?: continue
            cap.consumed = true
            val texts = ArrayList<String>()
            for (it in cap.items) {
                if (it is ParagraphElement) texts.add(it.para.joinedText())
            }
            captions[s.region] = texts.joinToString(" ")
        }

        // 5) 依序输出元素；figure 区域裁图，caption 区域已被吸收则跳过
        val result = ArrayList<PageElement>()
        var order = 0
        for (s in ordered) {
            s.region.order = if (s.synthetic) -1 else order++
            if (s.consumed) continue

            if (s.region.kind == RegionKind.FIGURE) {
                val fig = crop(bmp, s.region.box)
                if (fig != null) {
                    fig.caption = captions[s.region] ?: ""
                    fig.box = s.region.box
                    result.add(FigureElement(s.region.box, fig))
                }
                continue
            }

            val items = ArrayList<PageElement>()
            cut(s.items, minGapX, minGapY, 0, items)
            result.addAll(items)
        }

        page.elements.clear()
        page.elements.addAll(result)
        page.readingOrderApplied = true
    }

    private fun findCaption(fig: Slot, ordered: List<Slot>, page: PageDoc): Slot? {
        val h = page.heightPx.toFloat()
        var best: Slot? = null
        var bestGap = Float.MAX_VALUE
        for (c in ordered) {
            if (c === fig || c.region.kind != RegionKind.FIGURE_CAPTION) continue
            val fb = fig.region.box
            val cb = c.region.box
            val ov = min(fb.right, cb.right) - max(fb.left, cb.left)
            if (ov < min(fb.w, cb.w) * 0.30f) continue
            var gap = if (cb.top >= fb.bottom) cb.top - fb.bottom else (fb.top - cb.bottom)
            if (gap < 0f) gap = 0f
            if (gap > h * 0.05f) continue
            if (gap < bestGap) {
                bestGap = gap
                best = c
            }
        }
        return best
    }

    private fun crop(bmp: Bitmap, box: RectF): Figure? {
        var l = Math.round(box.left)
        var t = Math.round(box.top)
        var r = Math.round(box.right)
        var b = Math.round(box.bottom)
        l = max(0, l)
        t = max(0, t)
        r = min(bmp.width, r)
        b = min(bmp.height, b)
        if (r - l < 24 || b - t < 24) return null
        return try {
            Figure().also {
                it.image = Bitmap.createBitmap(bmp, l, t, r - l, b - t)
                it.box = box
            }
        } catch (_: Throwable) {
            null
        }
    }

    // ---------------- 栏识别与排序 ----------------

    /**
     * 版面排序：单栏页按上→下；多栏页先按「栏间空白」识别分栏，跨栏元素（通栏标题/大图/宽表）
     * 作为上下分隔带 —— 段内先左栏后右栏，段间按分隔带插入。
     */
    private fun orderSlots(slots: List<Slot>, w: Float, h: Float): List<Slot> {
        val ordered = ArrayList<Slot>(slots.size)
        val gutter = findGutter(slots, w, h)
        if (gutter <= 0f) {
            ordered.addAll(slots.sortedWith(byTop))
            return ordered
        }

        val left = ArrayList<Slot>()
        val right = ArrayList<Slot>()
        val seps = ArrayList<Slot>()
        for (s in slots) {
            val b = s.region.box
            if (b.left < gutter && b.right > gutter) seps.add(s)
            else if (b.centerX <= gutter) left.add(s)
            else right.add(s)
        }
        left.sortWith(byTop)
        right.sortWith(byTop)
        seps.sortWith(byTop)

        var li = 0
        var ri = 0
        for (sep in seps) {
            val top = sep.region.box.top
            while (li < left.size && left[li].region.box.top < top) ordered.add(left[li++])
            while (ri < right.size && right[ri].region.box.top < top) ordered.add(right[ri++])
            ordered.add(sep)
        }
        while (li < left.size) ordered.add(left[li++])
        while (ri < right.size) ordered.add(right[ri++])
        return ordered
    }

    private val byTop = Comparator<Slot> { a, b ->
        val c = a.region.box.top.compareTo(b.region.box.top)
        if (c != 0) c else a.region.box.left.compareTo(b.region.box.left)
    }

    /**
     * 找「栏间空白」：候选切点两侧都要有足量区域（纵向覆盖 ≥12% 页高），
     * 跨切点的区域越少越好；找不到则判为单栏。
     */
    private fun findGutter(slots: List<Slot>, w: Float, h: Float): Float {
        if (slots.size < 4) return -1f
        val cands = ArrayList<Float>(slots.size * 2)
        for (s in slots) {
            cands.add(s.region.box.left)
            cands.add(s.region.box.right)
        }
        cands.sort()

        var best = -1f
        var bestScore = 0f
        for (i in cands.indices) {
            if (i > 0 && abs(cands[i] - cands[i - 1]) < 1f) continue
            val c = cands[i]
            if (c < w * 0.18f || c > w * 0.82f) continue

            var leftCount = 0
            var rightCount = 0
            var cross = 0
            var leftH = 0f
            var rightH = 0f
            for (s in slots) {
                val b = s.region.box
                if (b.right <= c) {
                    leftCount++
                    leftH += b.h
                } else if (b.left >= c) {
                    rightCount++
                    rightH += b.h
                } else cross++
            }
            if (leftCount == 0 || rightCount == 0) continue
            if (leftH < h * 0.12f || rightH < h * 0.12f) continue

            val score = leftCount + rightCount - cross * 1.5f
            if (score > bestScore) {
                bestScore = score
                best = c
            }
        }
        return if (bestScore >= 2f) best else -1f
    }

    // ---------------- XY-cut（区域内部元素排序） ----------------

    private fun cut(items: List<PageElement>, minGapX: Float, minGapY: Float, depth: Int, out: MutableList<PageElement>) {
        if (items.size <= 1) {
            out.addAll(items)
            return
        }
        if (depth > 8) {
            out.addAll(sortedByPos(items))
            return
        }
        var parts = trySplit(items, true, minGapX)
        if (parts != null) {
            cut(parts.first, minGapX, minGapY, depth + 1, out)
            cut(parts.second, minGapX, minGapY, depth + 1, out)
            return
        }
        parts = trySplit(items, false, minGapY)
        if (parts != null) {
            cut(parts.first, minGapX, minGapY, depth + 1, out)
            cut(parts.second, minGapX, minGapY, depth + 1, out)
            return
        }
        out.addAll(sortedByPos(items))
    }

    private fun sortedByPos(items: List<PageElement>): List<PageElement> =
        items.sortedWith(compareBy({ it.box.top }, { it.box.left }))

    /** 找一条贯穿的空白带（竖切=栏间空白，横切=纵向空白），取最宽者切开。 */
    private fun trySplit(items: List<PageElement>, vertical: Boolean, minGap: Float): Pair<List<PageElement>, List<PageElement>>? {
        val edges = ArrayList<Float>(items.size * 2)
        for (it in items) {
            val r = it.box
            edges.add(if (vertical) r.left else r.top)
            edges.add(if (vertical) r.right else r.bottom)
        }
        edges.sort()

        var bestGap = 0f
        var bestCut = 0f
        for (i in 1 until edges.size) {
            val gap = edges[i] - edges[i - 1]
            if (gap < minGap || gap <= bestGap) continue
            val cut = (edges[i] + edges[i - 1]) / 2f
            var spans = false
            for (it in items) {
                val r = it.box
                val s = if (vertical) r.left else r.top
                val e = if (vertical) r.right else r.bottom
                if (s < cut && e > cut) {
                    spans = true
                    break
                }
            }
            if (spans) continue
            bestGap = gap
            bestCut = cut
        }
        if (bestGap <= 0f) return null

        val first = ArrayList<PageElement>()
        val second = ArrayList<PageElement>()
        for (it in items) {
            val r = it.box
            val c = if (vertical) (r.left + r.right) / 2f else (r.top + r.bottom) / 2f
            if (c < bestCut) first.add(it) else second.add(it)
        }
        return if (first.isNotEmpty() && second.isNotEmpty()) first to second else null
    }
}
