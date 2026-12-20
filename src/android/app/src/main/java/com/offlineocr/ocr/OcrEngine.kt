package com.offlineocr.ocr

import ai.onnxruntime.OnnxTensor
import ai.onnxruntime.OrtEnvironment
import ai.onnxruntime.OrtSession
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import com.offlineocr.core.OcrLine
import com.offlineocr.core.Quad
import com.offlineocr.core.Vec2
import org.json.JSONObject
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.Callable
import java.util.concurrent.Executors
import kotlin.math.cos
import kotlin.math.max
import kotlin.math.min
import kotlin.math.sin

/** 本地 CPU OCR：DBNet 检测 + CTC 识别，全部离线（ONNX Runtime Android，本地模型文件）。 */
class OcrEngine(modelDir: String) : AutoCloseable {

    private val env: OrtEnvironment = OrtEnvironment.getEnvironment()
    private val det: OrtSession
    private val rec: OrtSession
    private val decoder: CtcDecoder
    private val detInputName: String
    private val recInputName: String
    private val pool = Executors.newFixedThreadPool(max(1, min(4, Runtime.getRuntime().availableProcessors())))

    var detLimitSide: Int = 960
    var recImgH: Int = 48

    init {
        val dir = File(modelDir)
        val detPath = File(dir, "det.onnx")
        val recPath = File(dir, "rec.onnx")
        val dictPath = File(dir, "dict.txt")
        if (!detPath.exists() || !recPath.exists() || !dictPath.exists())
            throw IllegalStateException("模型文件缺失：$modelDir")

        val meta = File(dir, "meta.json")
        if (meta.exists()) {
            try {
                val jo = JSONObject(meta.readText())
                if (!jo.isNull("det_limit_side")) detLimitSide = jo.getInt("det_limit_side")
                if (!jo.isNull("rec_img_h")) recImgH = jo.getInt("rec_img_h")
            } catch (_: Exception) {
            }
        }

        val threads = max(2, min(Runtime.getRuntime().availableProcessors(), 4))
        val opt = OrtSession.SessionOptions()
        opt.setIntraOpNumThreads(threads)
        opt.setInterOpNumThreads(1)
        opt.setOptimizationLevel(OrtSession.SessionOptions.OptLevel.ALL_OPT)
        det = env.createSession(ModelStore.loadable(detPath.absolutePath), opt)
        rec = env.createSession(ModelStore.loadable(recPath.absolutePath), opt)
        detInputName = det.inputNames.first()
        recInputName = rec.inputNames.first()
        decoder = CtcDecoder(dictPath.absolutePath)
    }

    fun recognize(bmp: Bitmap, log: ((String) -> Unit)? = null): List<OcrLine> {
        val t0 = System.currentTimeMillis()
        val map = detectMap(bmp)
        val quads = postProcess(map.prob, map.pw, map.ph, 0.2f, 0.45f)
        val lines = ArrayList<OcrLine>(quads.size)
        for (q in quads) {
            // 概率图坐标还原到原图
            for (i in 0..3) q.pts[i] = Vec2(q.pts[i].x * map.sx, q.pts[i].y * map.sy)
            lines.add(OcrLine().also { it.quad = q })
        }
        val detMs = System.currentTimeMillis() - t0

        val futures = lines.map { ln ->
            pool.submit(Callable {
                val r = recognizeLine(bmp, ln.quad!!)
                ln.text = r.first
                ln.score = r.second
            })
        }
        for (f in futures) f.get()

        val kept = lines.filter { it.text.isNotEmpty() && it.score >= 0.30f }
        log?.invoke(
            "检测 ${lines.size} 区域，保留 ${kept.size} 行，检测耗时 ${detMs}ms，总耗时 ${System.currentTimeMillis() - t0}ms"
        )
        return kept
    }

    private class DetMap(val prob: FloatArray, val pw: Int, val ph: Int, val sx: Float, val sy: Float)

    private fun detectMap(bmp: Bitmap): DetMap {
        val w = bmp.width
        val h = bmp.height
        val ratio = min(1.0f, detLimitSide.toFloat() / max(w, h))
        val nw = max(32, (Math.round(w * ratio / 32f) * 32))
        val nh = max(32, (Math.round(h * ratio / 32f) * 32))
        val sx = w.toFloat() / nw
        val sy = h.toFloat() / nh

        val input = FloatArray(3 * nh * nw)
        val small = Bitmap.createScaledBitmap(bmp, nw, nh, true)
        val px = IntArray(nw * nh)
        small.getPixels(px, 0, nw, 0, 0, nw, nh)
        small.recycle()

        val plane = nw * nh
        for (y in 0 until nh) {
            val row = y * nw
            for (x in 0 until nw) {
                val c = px[row + x]
                val b = ((c and 0xFF) / 255f - MEAN[0]) / STD[0]
                val g = (((c shr 8) and 0xFF) / 255f - MEAN[1]) / STD[1]
                val r = (((c shr 16) and 0xFF) / 255f - MEAN[2]) / STD[2]
                val idx = row + x
                input[idx] = b
                input[plane + idx] = g
                input[2 * plane + idx] = r
            }
        }

        val (out, shape) = runInference(det, detInputName, input, longArrayOf(1, 3, nh.toLong(), nw.toLong()))
        val ph = shape[2].toInt()
        val pw = shape[3].toInt()
        return DetMap(out, pw, ph, sx, sy)
    }

    private fun recognizeLine(src: Bitmap, quad: Quad): Pair<String, Float> {
        val w = quad.width
        val h = quad.height
        if (w < 4f || h < 4f) return "" to 0f
        val imgH = recImgH
        var rw = Math.round(imgH * w / h)
        rw = max(8, min(3200, rw))

        val crop = Bitmap.createBitmap(rw, imgH, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(crop)
        canvas.drawColor(Color.WHITE)
        val paint = Paint().apply {
            isFilterBitmap = true
            isAntiAlias = true
            isDither = true
        }
        val b = quad.bounds
        val s = imgH.toFloat() / max(1f, h)
        canvas.save()
        canvas.translate(rw / 2f, imgH / 2f)
        canvas.rotate(-quad.angleDeg)
        canvas.scale(s, s)
        canvas.translate(-b.centerX, -b.centerY)
        canvas.drawBitmap(src, 0f, 0f, paint)
        canvas.restore()

        val px = IntArray(rw * imgH)
        crop.getPixels(px, 0, rw, 0, 0, rw, imgH)
        crop.recycle()

        val input = FloatArray(3 * rw * imgH)
        val plane = rw * imgH
        for (i in 0 until plane) {
            val c = px[i]
            input[i] = ((c and 0xFF) / 255f - 0.5f) / 0.5f
            input[plane + i] = (((c shr 8) and 0xFF) / 255f - 0.5f) / 0.5f
            input[2 * plane + i] = (((c shr 16) and 0xFF) / 255f - 0.5f) / 0.5f
        }

        val (out, shape) = runInference(rec, recInputName, input, longArrayOf(1, 3, imgH.toLong(), rw.toLong()))
        val steps = shape[1].toInt()
        val classes = shape[2].toInt()
        return decoder.decode(out, steps, classes)
    }

    private fun runInference(
        sess: OrtSession,
        inputName: String,
        data: FloatArray,
        shape: LongArray
    ): Pair<FloatArray, LongArray> {
        val bb = ByteBuffer.allocateDirect(data.size * 4).order(ByteOrder.nativeOrder())
        val fb = bb.asFloatBuffer()
        fb.put(data)
        fb.rewind()
        OnnxTensor.createTensor(env, fb, shape).use { tensor ->
            sess.run(mapOf(inputName to tensor)).use { result ->
                val v = result.get(0) as OnnxTensor
                val buf = v.floatBuffer
                val arr = FloatArray(buf.remaining())
                buf.get(arr)
                return arr to v.info.shape
            }
        }
    }

    // ---------------- DBNet 后处理 ----------------

    private fun postProcess(prob: FloatArray, pw: Int, ph: Int, thresh: Float, boxThresh: Float): List<Quad> {
        val result = ArrayList<Quad>()
        val bin = ByteArray(pw * ph)
        for (i in bin.indices) bin[i] = if (prob[i] > thresh) 1 else 0

        val visited = BooleanArray(pw * ph)
        val stack = IntArray(pw * ph)
        val comp = ArrayList<Int>(1024)
        for (y0 in 0 until ph) {
            for (x0 in 0 until pw) {
                val start = y0 * pw + x0
                if (bin[start].toInt() == 0 || visited[start]) continue
                comp.clear()
                var sp = 0
                stack[sp++] = start
                visited[start] = true
                while (sp > 0) {
                    val cur = stack[--sp]
                    comp.add(cur)
                    val cy = cur / pw
                    val cx = cur % pw
                    // 4 邻域：避免相邻行、表格框线与文字在对角粘连成一块
                    for (k in 0 until 4) {
                        var nx = cx
                        var ny = cy
                        if (k == 0) nx-- else if (k == 1) nx++ else if (k == 2) ny-- else ny++
                        if (nx < 0 || ny < 0 || nx >= pw || ny >= ph) continue
                        val ni = ny * pw + nx
                        if (bin[ni].toInt() != 0 && !visited[ni]) {
                            visited[ni] = true
                            stack[sp++] = ni
                        }
                    }
                }
                if (comp.size < 12) continue

                // 1) 外接框内的概率均值与"覆盖率"，用于剔除表格框线、印章轮廓这类稀疏笔画
                var minX = Int.MAX_VALUE
                var minY = Int.MAX_VALUE
                var maxX = Int.MIN_VALUE
                var maxY = Int.MIN_VALUE
                for (idx in comp) {
                    val px = idx % pw
                    val py = idx / pw
                    if (px < minX) minX = px
                    if (px > maxX) maxX = px
                    if (py < minY) minY = py
                    if (py > maxY) maxY = py
                }
                var sum = 0.0
                var cnt = 0
                var on = 0
                for (py in minY..maxY) {
                    val row = py * pw
                    for (px in minX..maxX) {
                        val p = prob[row + px]
                        sum += p
                        cnt++
                        if (p > thresh) on++
                    }
                }
                val score = if (cnt > 0) (sum / cnt).toFloat() else 0f
                val coverage = if (cnt > 0) on.toFloat() / cnt else 0f
                if (score < boxThresh || coverage < 0.18f) continue

                val pts = ArrayList<Vec2>(min(comp.size, 2048))
                val stepPts = max(1, comp.size / 2048)
                var i = 0
                while (i < comp.size) {
                    val idx = comp[i]
                    pts.add(Vec2((idx % pw).toFloat(), (idx / pw).toFloat()))
                    i += stepPts
                }
                if (pts.size < 4) continue
                val mr = minAreaRect(pts)
                val mcx = mr[0].x
                val mcy = mr[0].y
                var w = mr[1].x
                var h = mr[1].y
                var ang = mr[2].x
                if (w < 3f || h < 3f) continue

                // 角度折叠到 [-45°, 45°]，并让长边水平（矩形每 180° 对称）
                val pi = Math.PI.toFloat()
                val halfPi = pi / 2
                val quarter = pi / 4
                while (ang < 0) ang += pi
                while (ang >= pi) ang -= pi
                if (ang > pi * 3f / 4f) ang -= pi
                if (ang > quarter) {
                    ang -= halfPi
                    val t0 = w
                    w = h
                    h = t0
                }

                val longSide = max(w, h)
                val shortSide = min(w, h)
                // 仅剔除"薄如发丝"的笔画（表格框线/装饰线在检测图中厚度 1~2px）
                if (shortSide < 3.5f || longSide < 4f) continue

                // 反膨胀：d = area * ratio / perimeter
                val area = w * h
                val peri = 2 * (w + h)
                val d = area * 1.4f / max(peri, 1e-3f)
                w += 2 * d
                h += 2 * d

                val q = Quad()
                val qcos = cos(ang.toDouble()).toFloat()
                val qsin = sin(ang.toDouble()).toFloat()
                val hw = w / 2f
                val hh = h / 2f
                q.pts[0] = Vec2(mcx - hw * qcos + hh * qsin, mcy - hw * qsin - hh * qcos)
                q.pts[1] = Vec2(mcx + hw * qcos + hh * qsin, mcy + hw * qsin - hh * qcos)
                q.pts[2] = Vec2(mcx + hw * qcos - hh * qsin, mcy + hw * qsin + hh * qcos)
                q.pts[3] = Vec2(mcx - hw * qcos - hh * qsin, mcy - hw * qsin + hh * qcos)
                result.add(q)
            }
        }
        return result
    }

    /** 最小外接矩形：返回 [中心, (宽,高), (角度,0)]。 */
    private fun minAreaRect(pts: List<Vec2>): Array<Vec2> {
        val n = pts.size
        val sorted = pts.sortedWith(compareBy({ it.x.toDouble() }, { it.y.toDouble() }))
        val hull = arrayOfNulls<Vec2>(2 * n)
        var k = 0
        for (i in 0 until n) {
            while (k >= 2 && cross(hull[k - 2]!!, hull[k - 1]!!, sorted[i]) <= 0) k--
            hull[k++] = sorted[i]
        }
        var t = k + 1
        for (i in n - 2 downTo 0) {
            while (k >= t && cross(hull[k - 2]!!, hull[k - 1]!!, sorted[i]) <= 0) k--
            hull[k++] = sorted[i]
        }
        val hn = max(1, k - 1)
        var bestArea = Float.MAX_VALUE
        var bestCenter = Vec2()
        var bestW = 0f
        var bestH = 0f
        var bestAng = 0f
        for (i in 0 until hn) {
            val a = hull[i]!!
            val b = hull[(i + 1) % hn]!!
            val ang = Math.atan2((b.y - a.y).toDouble(), (b.x - a.x).toDouble()).toFloat()
            val c = cos(ang.toDouble()).toFloat()
            val s = sin(ang.toDouble()).toFloat()
            var minX = Float.MAX_VALUE
            var maxX = -Float.MAX_VALUE
            var minY = Float.MAX_VALUE
            var maxY = -Float.MAX_VALUE
            for (j in 0 until hn) {
                val h2 = hull[j]!!
                val px = h2.x * c + h2.y * s
                val py = -h2.x * s + h2.y * c
                if (px < minX) minX = px
                if (px > maxX) maxX = px
                if (py < minY) minY = py
                if (py > maxY) maxY = py
            }
            val w = maxX - minX
            val h2 = maxY - minY
            val area = w * h2
            if (area < bestArea) {
                bestArea = area
                bestW = w
                bestH = h2
                val cx = (minX + maxX) / 2f
                val cy = (minY + maxY) / 2f
                bestCenter = Vec2(cx * c - cy * s, cx * s + cy * c)
                bestAng = ang
            }
        }
        return arrayOf(bestCenter, Vec2(bestW, bestH), Vec2(bestAng, 0f))
    }

    private fun cross(o: Vec2, a: Vec2, b: Vec2): Float =
        (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x)

    override fun close() {
        try {
            pool.shutdownNow()
        } catch (_: Exception) {
        }
        try {
            det.close()
            rec.close()
        } catch (_: Exception) {
        }
    }

    companion object {
        private val MEAN = floatArrayOf(0.485f, 0.456f, 0.406f)
        private val STD = floatArrayOf(0.229f, 0.224f, 0.225f)
    }
}
