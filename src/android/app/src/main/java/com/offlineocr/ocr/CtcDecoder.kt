package com.offlineocr.ocr

import java.io.File

/** CTC 解码（PP-OCR 字典：0 为 blank，1..N 为字符）。 */
class CtcDecoder(dictPath: String) {

    private val chars: Array<String>

    init {
        val list = ArrayList<String>()
        File(dictPath).forEachLine { list.add(it.trimEnd('\r')) }
        // 字典末尾的空行在 PP-OCR 中表示空格字符
        list.add(" ")
        chars = list.toTypedArray()
    }

    val classCount: Int get() = chars.size + 1

    /** pred: [T, C] 行优先。返回文本与平均置信度。 */
    fun decode(pred: FloatArray, steps: Int, classes: Int): Pair<String, Float> {
        val sb = StringBuilder()
        var sum = 0.0
        var count = 0
        var prev = -1
        for (t in 0 until steps) {
            var best = 0
            var bestP = pred[t * classes]
            for (c in 1 until classes) {
                val p = pred[t * classes + c]
                if (p > bestP) {
                    bestP = p
                    best = c
                }
            }
            if (best != 0 && best != prev) {
                val idx = best - 1
                if (idx >= 0 && idx < chars.size) sb.append(chars[idx])
                sum += bestP
                count++
            }
            prev = best
        }
        val conf = if (count > 0) (sum / count).toFloat() else 0f
        return sb.toString() to conf
    }
}
