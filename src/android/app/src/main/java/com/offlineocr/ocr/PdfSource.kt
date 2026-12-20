package com.offlineocr.ocr

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.pdf.PdfRenderer
import android.net.Uri
import android.os.ParcelFileDescriptor
import java.io.Closeable
import java.io.File

/**
 * PDF 逐页渲染：用系统自带的 PdfRenderer（离线、无第三方依赖）。
 * 先复制到私有缓存拿到可随机读写的 fd，再按 A4 宽度约 220dpi 渲染给 OCR。
 */
class PdfSource private constructor(
    private val cacheFile: File,
    private val pfd: ParcelFileDescriptor,
    private val renderer: PdfRenderer
) : Closeable {

    val pageCount: Int get() = renderer.pageCount

    /** 渲染单页（调用方负责 recycle）。 */
    fun renderPage(index: Int): Bitmap {
        val page = renderer.openPage(index)
        try {
            val scale = TARGET_WIDTH.toFloat() / page.width
            val w = Math.max(1, Math.round(page.width * scale))
            val h = Math.max(1, Math.round(page.height * scale))
            val bmp = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
            // 描边/透明底一律铺白，避免 OCR 把透明当黑底
            bmp.eraseColor(Color.WHITE)
            page.render(bmp, null, null, PdfRenderer.Page.RENDER_MODE_FOR_DISPLAY)
            return bmp
        } finally {
            try {
                page.close()
            } catch (_: Exception) {
            }
        }
    }

    override fun close() {
        try {
            renderer.close()
        } catch (_: Exception) {
        }
        try {
            pfd.close()
        } catch (_: Exception) {
        }
        try {
            cacheFile.delete()
        } catch (_: Exception) {
        }
    }

    companion object {
        /** 渲染宽度（像素）：A4 约 220dpi，兼顾识别率与内存。 */
        const val TARGET_WIDTH = 1800

        /** 单次最多识别页数：超过部分不处理，避免长时间占用与内存峰值。 */
        const val MAX_PAGES = 20

        fun open(ctx: Context, uri: Uri): PdfSource {
            val dir = File(ctx.cacheDir, "pdf").apply { mkdirs() }
            val f = File(dir, "src_" + System.currentTimeMillis() + ".pdf")
            try {
                val input = ctx.contentResolver.openInputStream(uri)
                    ?: throw IllegalStateException("无法读取所选 PDF（provider 未返回数据）")
                input.use { i -> f.outputStream().use { o -> i.copyTo(o) } }
                if (f.length() == 0L) throw IllegalStateException("PDF 内容为空")
                val pfd = ParcelFileDescriptor.open(f, ParcelFileDescriptor.MODE_READ_ONLY)
                try {
                    val r = PdfRenderer(pfd)
                    if (r.pageCount <= 0) {
                        r.close()
                        throw IllegalStateException("PDF 没有可识别的页面")
                    }
                    return PdfSource(f, pfd, r)
                } catch (e: Exception) {
                    try {
                        pfd.close()
                    } catch (_: Exception) {
                    }
                    throw e
                }
            } catch (e: Exception) {
                try {
                    f.delete()
                } catch (_: Exception) {
                }
                throw e
            }
        }
    }
}
