package com.offlineocr.core

import ai.onnxruntime.OnnxTensor
import ai.onnxruntime.OrtEnvironment
import ai.onnxruntime.OrtSession
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import com.offlineocr.ocr.ModelStore
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.ceil
import kotlin.math.exp
import kotlin.math.max
import kotlin.math.min

/**
 * 版面区域检测（PP-Structure CDLA / layout_cdla 模型，PicoDet 解码头）。
 * 纯本地 CPU 推理：输入固定 608×800，输出 4 个尺度的「类别概率 + 32 维回归」，
 * 解码为 10 类区域框（text/title/figure/table/页眉页脚…），供阅读顺序与插图抽取使用。
 */
class LayoutDetector(modelPath: String) : AutoCloseable {

    private val env: OrtEnvironment = OrtEnvironment.getEnvironment()
    private var session: OrtSession? = null
    private var inputName: String = ""

    val available: Boolean get() = session != null

    init {
        if (File(modelPath).exists()) {
            try {
                val threads = max(2, min(Runtime.getRuntime().availableProcessors(), 4))
                val opt = OrtSession.SessionOptions()
                opt.setIntraOpNumThreads(threads)
                opt.setInterOpNumThreads(1)
                opt.setOptimizationLevel(OrtSession.SessionOptions.OptLevel.ALL_OPT)
                val s = env.createSession(ModelStore.loadable(modelPath), opt)
                session = s
                inputName = s.inputNames.first()
            } catch (_: Throwable) {
                session = null
            }
        }
    }

    /** 检测一页的版面区域；模型不可用时返回 null。 */
    fun detect(page: Bitmap, lines: List<OcrLine>?, log: ((String) -> Unit)? = null): List<LayoutRegion>? {
        val sess = session ?: return null
        if (page.width < 16 || page.height < 16) return null

        val t0 = System.currentTimeMillis()
        val input = preprocess(page)
        val scores = ArrayList<Tensor>()
        val boxes = ArrayList<Tensor>()
        runAll(sess, input).forEach { t ->
            if (t.dims.size != 3) return@forEach
            if (t.dims[2] == NUM_CLASSES) scores.add(t)
            else if (t.dims[2] == REG_DIM) boxes.add(t)
        }
        scores.sortByDescending { it.dims[1] }
        boxes.sortByDescending { it.dims[1] }
        if (scores.isEmpty() || scores.size != boxes.size) {
            log?.invoke("版面模型输出不符合预期，跳过版面分析")
            return null
        }

        val sx = page.width.toFloat() / INPUT_W
        val sy = page.height.toFloat() / INPUT_H
        val perClass = Array(NUM_CLASSES) { ArrayList<Cand>() }

        val levels = min(scores.size, boxes.size)
        for (lv in 0 until levels) {
            val sc = scores[lv]
            val bx = boxes[lv]
            val n = min(sc.dims[1], bx.dims[1])
            val stride = strideForCount(n, lv)
            val fmW = (INPUT_W + stride - 1) / stride
            for (idx in 0 until n) {
                val cx = ((idx % fmW) + 0.5f) * stride
                val cy = ((idx / fmW) + 0.5f) * stride
                val b0 = idx * REG_DIM
                val dl = softmaxExpect(bx.data, b0) * stride
                val dt = softmaxExpect(bx.data, b0 + 8) * stride
                val dr = softmaxExpect(bx.data, b0 + 16) * stride
                val db = softmaxExpect(bx.data, b0 + 24) * stride
                val x1 = cx - dl
                val y1 = cy - dt
                val x2 = cx + dr
                val y2 = cy + db
                if (x2 - x1 < 2f || y2 - y1 < 2f) continue

                val s0 = idx * NUM_CLASSES
                for (c in 0 until NUM_CLASSES) {
                    val p = sc.data[s0 + c]
                    if (p <= CONF_THRESHOLD) continue
                    perClass[c].add(
                        Cand(
                            RectF.fromLTRB(x1 * sx, y1 * sy, x2 * sx, y2 * sy),
                            p
                        )
                    )
                }
            }
        }

        val regions = ArrayList<LayoutRegion>()
        for (c in 0 until NUM_CLASSES) {
            for (k in nms(perClass[c], NMS_IOU)) {
                val b = clampToPage(k.box, page.width, page.height)
                if (b.w < 8f || b.h < 8f) continue
                if (b.w * b.h < page.width.toFloat() * page.height * 0.002f) continue
                regions.add(LayoutRegion().also {
                    it.kind = RegionKind.values()[c]
                    it.originKind = RegionKind.values()[c]
                    it.box = b
                    it.score = k.score
                })
            }
        }

        deoverlap(regions)
        applyGuards(regions, page, lines, log)

        regions.sortBy { it.box.top }
        log?.invoke("版面分析：${regions.size} 个区域，用时 ${System.currentTimeMillis() - t0}ms")
        return regions
    }

    // ---------------- 预处理 / 推理 ----------------

    private fun preprocess(page: Bitmap): FloatArray {
        val data = FloatArray(3 * INPUT_H * INPUT_W)
        val small = Bitmap.createBitmap(INPUT_W, INPUT_H, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(small)
        canvas.drawColor(Color.WHITE)
        val paint = Paint().apply {
            isFilterBitmap = true
            isAntiAlias = true
            isDither = true
        }
        canvas.drawBitmap(page, null, android.graphics.Rect(0, 0, INPUT_W, INPUT_H), paint)

        val px = IntArray(INPUT_W * INPUT_H)
        small.getPixels(px, 0, INPUT_W, 0, 0, INPUT_W, INPUT_H)
        small.recycle()

        val plane = INPUT_H * INPUT_W
        for (i in 0 until plane) {
            val c = px[i]
            val b = (c and 0xFF) / 255f
            val g = ((c shr 8) and 0xFF) / 255f
            val r = ((c shr 16) and 0xFF) / 255f
            data[i] = (r - MEAN[0]) / STD[0]
            data[plane + i] = (g - MEAN[1]) / STD[1]
            data[2 * plane + i] = (b - MEAN[2]) / STD[2]
        }
        return data
    }

    private class Tensor(val data: FloatArray, val dims: IntArray)

    private fun runAll(sess: OrtSession, input: FloatArray): List<Tensor> {
        val bb = ByteBuffer.allocateDirect(input.size * 4).order(ByteOrder.nativeOrder())
        val fb = bb.asFloatBuffer()
        fb.put(input)
        fb.rewind()
        val out = ArrayList<Tensor>(8)
        OnnxTensor.createTensor(env, fb, longArrayOf(1, 3, INPUT_H.toLong(), INPUT_W.toLong())).use { t ->
            sess.run(mapOf(inputName to t)).use { res ->
                for (e in res) {
                    val v = e.value
                    if (v !is OnnxTensor) continue
                    val buf = v.floatBuffer
                    val arr = FloatArray(buf.remaining())
                    buf.get(arr)
                    out.add(Tensor(arr, v.info.shape.map { it.toInt() }.toIntArray()))
                }
            }
        }
        return out
    }

    /** 输出张量长度 → 对应步长（8/16/32/64），按特征图网格数反推，避免依赖输出顺序。 */
    private fun strideForCount(n: Int, level: Int): Int {
        for (s in intArrayOf(8, 16, 32, 64)) {
            val h = ceil(INPUT_H.toFloat() / s).toInt()
            val w = ceil(INPUT_W.toFloat() / s).toInt()
            if (h * w == n) return s
        }
        return 8 shl level
    }

    private fun softmaxExpect(data: FloatArray, start: Int): Float {
        var maxV = -Float.MAX_VALUE
        for (i in 0 until 8) if (data[start + i] > maxV) maxV = data[start + i]
        var sum = 0f
        for (i in 0 until 8) sum += exp((data[start + i] - maxV).toDouble()).toFloat()
        var acc = 0f
        for (i in 0 until 8) acc += i * exp((data[start + i] - maxV).toDouble()).toFloat()
        return acc / sum
    }

    private class Cand(val box: RectF, val score: Float)

    private fun nms(cands: MutableList<Cand>, iouThres: Float): List<Cand> {
        val res = ArrayList<Cand>()
        if (cands.isEmpty()) return res
        cands.sortByDescending { it.score }
        val removed = BooleanArray(cands.size)
        for (i in cands.indices) {
            if (removed[i]) continue
            res.add(cands[i])
            for (j in i + 1 until cands.size) {
                if (removed[j]) continue
                if (iou(cands[i].box, cands[j].box) > iouThres) removed[j] = true
            }
        }
        return res
    }

    private fun iou(a: RectF, b: RectF): Float {
        val inter = a.intersectionArea(b)
        val ua = a.w * a.h + b.w * b.h - inter
        return if (ua <= 0f) 0f else inter / ua
    }

    private fun clampToPage(r: RectF, w: Int, h: Int): RectF {
        val l = max(0f, min(w.toFloat(), r.left))
        val t = max(0f, min(h.toFloat(), r.top))
        val rr = max(0f, min(w.toFloat(), r.right))
        val b = max(0f, min(h.toFloat(), r.bottom))
        return RectF.fromLTRB(l, t, rr, b)
    }

    /** 跨类别去重：同一位置被判成两类时只保留置信度更高的一个。 */
    private fun deoverlap(regions: MutableList<LayoutRegion>) {
        regions.sortByDescending { it.score }
        for (i in regions.size - 1 downTo 0) {
            for (j in 0 until i) {
                if (iou(regions[j].box, regions[i].box) > 0.72f) {
                    regions.removeAt(i)
                    break
                }
            }
        }
    }

    /**
     * 守卫规则（不删除任何文字内容）：
     * 1) 红头大标题被判 header、落款被判 footer —— 只作为阅读顺序提示，位置不符时改回正文；
     * 2) 落款 + 红章区域被判 figure —— 区域内文字行占比高则说明是文字，不能裁成插图。
     */
    private fun applyGuards(
        regions: MutableList<LayoutRegion>,
        page: Bitmap,
        lines: List<OcrLine>?,
        log: ((String) -> Unit)?
    ) {
        val h = page.height.toFloat()
        for (r in regions) {
            if (r.kind == RegionKind.HEADER && r.box.centerY > h * 0.14f) {
                r.kind = RegionKind.TEXT
                r.relabeled = true
            } else if (r.kind == RegionKind.FOOTER && r.box.centerY < h * 0.86f) {
                r.kind = RegionKind.TEXT
                r.relabeled = true
            }
        }

        if (lines.isNullOrEmpty()) return
        for (r in regions) {
            if (r.kind != RegionKind.FIGURE) continue
            var inside = 0
            var cover = 0f
            val area = max(1f, r.box.w * r.box.h)
            for (l in lines) {
                val lb = l.bounds
                if (lb.centerX < r.box.left || lb.centerX > r.box.right) continue
                if (lb.centerY < r.box.top || lb.centerY > r.box.bottom) continue
                inside++
                cover += lb.intersectionArea(r.box) / area
            }
            if (inside >= 3 || cover > 0.18f) {
                r.kind = RegionKind.TEXT
                r.relabeled = true
                log?.invoke("区域守卫：该图区含 $inside 行文字，按文字处理（不裁插图）")
            }
        }
    }

    override fun close() {
        try {
            session?.close()
        } catch (_: Exception) {
        }
        session = null
    }

    companion object {
        const val INPUT_W = 608
        const val INPUT_H = 800
        private const val NUM_CLASSES = 10
        private const val REG_DIM = 32
        private const val CONF_THRESHOLD = 0.40f
        private const val NMS_IOU = 0.50f

        private val MEAN = floatArrayOf(0.485f, 0.456f, 0.406f)
        private val STD = floatArrayOf(0.229f, 0.224f, 0.225f)

        private val NAMES = arrayOf(
            "text", "title", "figure", "figure_caption", "table",
            "table_caption", "header", "footer", "reference", "equation"
        )

        fun kindName(k: RegionKind): String =
            NAMES.getOrElse(k.ordinal) { "unknown" }
    }
}
