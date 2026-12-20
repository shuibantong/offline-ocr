package com.offlineocr.ocr

import android.content.Context
import android.graphics.Bitmap
import com.offlineocr.App
import com.offlineocr.core.AppPaths
import com.offlineocr.core.InkAnalyzer
import com.offlineocr.core.LayoutDetector
import com.offlineocr.core.LayoutEngine
import com.offlineocr.core.OcrDocument
import com.offlineocr.core.PageDoc
import com.offlineocr.core.ParagraphElement
import com.offlineocr.core.ReadingOrder
import com.offlineocr.core.RegionKind
import com.offlineocr.core.TableElement
import com.offlineocr.util.ImageLoader
import java.io.File

/** OCR + 版面分析的整条管线（全程本地 CPU）。 */
object OcrPipeline {

    @Volatile
    private var engineRef: OcrEngine? = null

    @Volatile
    private var layoutRef: LayoutDetector? = null

    @Synchronized
    fun engine(ctx: Context): OcrEngine {
        engineRef?.let { return it }
        ModelStore.ensureModels(ctx)
        val e = OcrEngine(AppPaths.modelDir.absolutePath)
        engineRef = e
        return e
    }

    /** 版面模型（可选）：assets 已解到私有目录且能加载时才可用。 */
    @Synchronized
    fun layoutDetector(ctx: Context): LayoutDetector? {
        layoutRef?.let { return it }
        ModelStore.ensureModels(ctx)
        val f = File(AppPaths.modelDir, "layout/layout_cdla.onnx")
        if (!f.exists() || f.length() == 0L) return null
        val d = LayoutDetector(f.absolutePath)
        if (!d.available) {
            d.close()
            return null
        }
        layoutRef = d
        return d
    }

    /**
     * @param bmp 已按最长边采样过的位图（拍照/相册统一走 ImageLoader）
     * @param useLayout 是否做版面理解（区域分类 / 阅读顺序 / 插图抽取）
     */
    fun process(bitmap: Bitmap, title: String, useLayout: Boolean = true, log: (String) -> Unit): OcrDocument {
        val doc = OcrDocument()
        doc.title = title
        doc.pages.add(processPage(bitmap, 0, useLayout, log))
        return doc
    }

    /**
     * 单页识别（图片与 PDF 共用）：OCR + 版面理解，返回该页结构。
     * 多页 PDF 由调用方逐页渲染、逐页 recycle，避免内存峰值。
     */
    fun processPage(bitmap: Bitmap, pageIndex: Int, useLayout: Boolean = true, log: (String) -> Unit): PageDoc {
        val bmp = ImageLoader.scaleToLongSide(bitmap, ImageLoader.MAX_SIDE)
        val w = bmp.width
        val h = bmp.height
        val lines = engine(App.instance).recognize(bmp, log)
        log("识别到 ${lines.size} 行文字，开始版面分析")

        val px = IntArray(w * h)
        bmp.getPixels(px, 0, w, 0, 0, w, h)
        val ink = InkAnalyzer(px, w, h)
        // 按 A4 宽度估算扫描分辨率（与 PC 端一致）
        val dpi = w / 8.268f
        val page = LayoutEngine(dpi).analyze(ink, lines, pageIndex)

        if (useLayout) {
            val det = layoutDetector(App.instance)
            if (det != null) {
                val t0 = System.currentTimeMillis()
                val regions = det.detect(bmp, lines, log)
                if (regions != null && regions.isNotEmpty()) {
                    page.layoutMs = System.currentTimeMillis() - t0
                    page.regions.clear()
                    page.regions.addAll(regions)
                    ReadingOrder.arrange(page, bmp)
                    applyHeadingLevels(page)
                    log("阅读顺序：" + regionsSummary(page))
                }
            } else {
                log("未找到版面模型，跳过区域分类")
            }
        }
        if (!page.readingOrderApplied) applyHeadingLevels(page)

        val paras = page.elements.count { it is ParagraphElement }
        val tables = page.elements.count { it is TableElement }
        log("版面分析完成：段落 $paras 个，表格 $tables 个")
        return page
    }

    /** 用版面类别给标题分级（title 区域内的段落 → 一级标题）。 */
    private fun applyHeadingLevels(page: PageDoc) {
        for (el in page.elements) {
            if (el !is ParagraphElement) continue
            val b = el.para
            b.headingLevel = 0
            var kind = RegionKind.TEXT
            var found = false
            if (page.regions.isNotEmpty()) {
                var best = 0f
                for (r in page.regions) {
                    val inter = r.box.intersectionArea(el.box)
                    if (inter > best) {
                        best = inter
                        kind = r.kind
                        found = true
                    }
                }
            }
            if (found && kind == RegionKind.TITLE) {
                b.headingLevel = 1
                b.isHeading = true
            } else if (b.isHeading) {
                b.headingLevel = 1
            }
            if (found && (kind == RegionKind.EQUATION || kind == RegionKind.REFERENCE)) b.headingLevel = 0
        }
    }

    private fun regionsSummary(page: PageDoc): String {
        val counts = LinkedHashMap<String, Int>()
        for (r in page.regions) {
            val k = LayoutDetector.kindName(r.kind)
            counts[k] = (counts[k] ?: 0) + 1
        }
        val parts = counts.map { "${it.key}×${it.value}" }
        var figs = 0
        for (el in page.elements) if (el is com.offlineocr.core.FigureElement) figs++
        return parts.joinToString("、") + if (figs > 0) "；插图 $figs 张" else ""
    }
}

/** 识别结果在进程内传递（避免把大段文本塞进 Intent）。 */
object OcrResultHolder {
    @Volatile
    var doc: OcrDocument? = null

    @Volatile
    var docxPath: String? = null
}
