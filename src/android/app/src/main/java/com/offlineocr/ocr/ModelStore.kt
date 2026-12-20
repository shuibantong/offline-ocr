package com.offlineocr.ocr

import android.content.Context
import com.offlineocr.core.AppPaths
import java.io.File

/**
 * 模型装载：把 assets 内的模型解到私有目录（只解一次）；
 * 若模型头部为 ONNX IR v10（ORT 1.13 只支持到 v8），复制一份并把 ir_version 降为 8，
 * 不改动原模型权重，不改动 assets。
 */
object ModelStore {

    private const val ASSET_DIR = "models/ppocrv6-tiny"
    private const val LAYOUT_ASSET = "models/layout/layout_cdla.onnx"
    private const val LAYOUT_FILE = "layout/layout_cdla.onnx"
    private const val MAX_IR_VERSION = 8

    @Volatile
    private var prepared = false

    /** 确保模型目录可用，返回模型目录。 */
    fun ensureModels(ctx: Context): File {
        val dir = AppPaths.modelDir
        val files = listOf("det.onnx", "rec.onnx", "dict.txt", "meta.json")
        for (name in files) {
            val out = File(dir, name)
            if (out.exists() && out.length() > 0) continue
            ctx.assets.open("$ASSET_DIR/$name").use { input ->
                out.outputStream().use { output -> input.copyTo(output, 64 * 1024) }
            }
        }
        val layout = File(dir, LAYOUT_FILE)
        if (!layout.exists() || layout.length() == 0L) {
            layout.parentFile?.mkdirs()
            try {
                ctx.assets.open(LAYOUT_ASSET).use { input ->
                    layout.outputStream().use { output -> input.copyTo(output, 64 * 1024) }
                }
            } catch (_: Exception) {
                // 旧安装包可能没有版面模型：此时只做 OCR，不影响主流程
            }
        }
        prepared = true
        return dir
    }

    /** 返回可被 ORT 1.13 加载的模型路径（必要时生成 IR8 缓存副本）。 */
    fun loadable(modelPath: String): String {
        val f = File(modelPath)
        if (!f.exists()) throw IllegalStateException("模型缺失：" + modelPath)
        val head = ByteArray(16)
        val n = f.inputStream().use { it.read(head) }
        if (n < 3 || head[0].toInt() != 0x08) return modelPath

        var value = 0
        var shift = 0
        var pos = 1
        while (pos < n) {
            val b = head[pos++].toInt() and 0xFF
            value = value or ((b and 0x7F) shl shift)
            if (b and 0x80 == 0) break
            shift += 7
        }
        if (value <= MAX_IR_VERSION) return modelPath
        if (value >= 128) return modelPath

        val cache = AppPaths.modelCache
        cache.mkdirs()
        val out = File(cache, f.nameWithoutExtension + "_ir8.onnx")
        if (out.exists() && out.length() == f.length()) return out.absolutePath

        val bytes = f.readBytes()
        bytes[1] = MAX_IR_VERSION.toByte()
        val tmp = File(cache, out.name + ".tmp")
        tmp.writeBytes(bytes)
        if (out.exists()) out.delete()
        tmp.renameTo(out)
        return out.absolutePath
    }
}
