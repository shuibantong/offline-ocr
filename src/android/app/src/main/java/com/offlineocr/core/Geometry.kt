package com.offlineocr.core

import kotlin.math.atan2
import kotlin.math.max
import kotlin.math.min
import kotlin.math.sqrt

data class Vec2(var x: Float = 0f, var y: Float = 0f) {
    operator fun plus(o: Vec2) = Vec2(x + o.x, y + o.y)
    operator fun minus(o: Vec2) = Vec2(x - o.x, y - o.y)
    operator fun times(k: Float) = Vec2(x * k, y * k)
    val length: Float get() = sqrt(x * x + y * y)
    fun dot(o: Vec2) = x * o.x + y * o.y
}

/** 浮点矩形（左上角 + 宽高）。 */
class RectF(var x: Float = 0f, var y: Float = 0f, var w: Float = 0f, var h: Float = 0f) {
    val left: Float get() = x
    val top: Float get() = y
    val right: Float get() = x + w
    val bottom: Float get() = y + h
    val centerX: Float get() = x + w / 2f
    val centerY: Float get() = y + h / 2f

    fun inflate(d: Float) = RectF(x - d, y - d, w + 2 * d, h + 2 * d)

    fun intersects(o: RectF): Boolean =
        left < o.right && o.left < right && top < o.bottom && o.top < bottom

    fun intersectionArea(o: RectF): Float {
        val l = max(left, o.left)
        val r = min(right, o.right)
        val t = max(top, o.top)
        val b = min(bottom, o.bottom)
        if (r <= l || b <= t) return 0f
        return (r - l) * (b - t)
    }

    companion object {
        fun fromLTRB(l: Float, t: Float, r: Float, b: Float) =
            RectF(l, t, max(0f, r - l), max(0f, b - t))
    }
}

/** 带旋转的文本行四边形（顺序：左上、右上、右下、左下）。 */
class Quad {
    val pts: Array<Vec2> = Array(4) { Vec2() }

    val bounds: RectF
        get() {
            var l = Float.MAX_VALUE
            var t = Float.MAX_VALUE
            var r = -Float.MAX_VALUE
            var b = -Float.MAX_VALUE
            for (p in pts) {
                if (p.x < l) l = p.x
                if (p.y < t) t = p.y
                if (p.x > r) r = p.x
                if (p.y > b) b = p.y
            }
            return RectF.fromLTRB(l, t, r, b)
        }

    /** 上边方向角（度），用于把倾斜文本行旋转成水平后识别。 */
    val angleDeg: Float
        get() {
            val d = pts[1] - pts[0]
            return Math.toDegrees(atan2(d.y.toDouble(), d.x.toDouble())).toFloat()
        }

    val width: Float get() = (pts[1] - pts[0]).length
    val height: Float get() = (pts[3] - pts[0]).length

    companion object {
        fun fromRect(r: RectF): Quad {
            val q = Quad()
            q.pts[0] = Vec2(r.left, r.top)
            q.pts[1] = Vec2(r.right, r.top)
            q.pts[2] = Vec2(r.right, r.bottom)
            q.pts[3] = Vec2(r.left, r.bottom)
            return q
        }
    }
}

object Geo {
    fun dist(a: Vec2, b: Vec2): Float {
        val dx = a.x - b.x
        val dy = a.y - b.y
        return sqrt(dx * dx + dy * dy)
    }

    fun median(vals: MutableList<Float>): Float {
        if (vals.isEmpty()) return 0f
        vals.sort()
        val n = vals.size
        return if (n % 2 == 1) vals[n / 2] else (vals[n / 2 - 1] + vals[n / 2]) / 2f
    }

    fun percentile(sorted: List<Float>, p: Float): Float {
        if (sorted.isEmpty()) return 0f
        val i = Math.round((sorted.size - 1) * p)
        return sorted[max(0, min(sorted.size - 1, i))]
    }
}
