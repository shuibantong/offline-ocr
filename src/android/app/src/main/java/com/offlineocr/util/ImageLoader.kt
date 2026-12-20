package com.offlineocr.util

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Matrix
import android.net.Uri
import androidx.exifinterface.media.ExifInterface
import java.io.File
import kotlin.math.max

/**
 * 图片解码：先按采样率粗采样，再按最长边约 2600px 精确缩放，
 * 避免系统级极致压缩把细节抹掉（拍照识别全错的主要原因）。
 */
object ImageLoader {

    const val MAX_SIDE = 2600

    fun decodeUri(ctx: Context, uri: Uri, maxSide: Int = MAX_SIDE): Bitmap {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        try {
            openInput(ctx, uri).use { BitmapFactory.decodeStream(it, null, bounds) }
        } catch (e: Exception) {
            throw IllegalStateException("无法打开所选图片：$uri (${e.javaClass.simpleName}: ${e.message})")
        }
        val raw = decodeWithSample(ctx, uri, bounds, maxSide)
        val upright = applyExif(ctx, uri, raw)
        return scaleToLongSide(upright, maxSide)
    }

    /** 某些 DocumentsProvider（如下载、第三方网盘）只实现 openFileDescriptor，这里做双重兜底。 */
    private fun openInput(ctx: Context, uri: Uri): java.io.InputStream {
        ctx.contentResolver.openInputStream(uri)?.let { return it }
        val afd = ctx.contentResolver.openAssetFileDescriptor(uri, "r")
            ?: throw IllegalStateException("provider 未返回可读流")
        return java.io.FileInputStream(afd.fileDescriptor)
    }

    fun decodeFile(path: String, maxSide: Int = MAX_SIDE): Bitmap {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(path, bounds)
        var sample = 1
        var longSide = max(bounds.outWidth, bounds.outHeight)
        while (longSide / (sample * 2) >= maxSide) sample *= 2
        val opts = BitmapFactory.Options().apply {
            inSampleSize = sample
            inPreferredConfig = Bitmap.Config.ARGB_8888
        }
        val raw = BitmapFactory.decodeFile(path, opts) ?: throw IllegalStateException("图片解码失败")
        val upright = applyExifFile(path, raw)
        return scaleToLongSide(upright, maxSide)
    }

    private fun decodeWithSample(ctx: Context, uri: Uri, bounds: BitmapFactory.Options, maxSide: Int): Bitmap {
        var sample = 1
        var longSide = max(bounds.outWidth, bounds.outHeight)
        while (longSide / (sample * 2) >= maxSide) sample *= 2
        val opts = BitmapFactory.Options().apply {
            inSampleSize = sample
            inPreferredConfig = Bitmap.Config.ARGB_8888
        }
        return openInput(ctx, uri).use { BitmapFactory.decodeStream(it, null, opts) }
            ?: throw IllegalStateException("图片解码失败")
    }

    private fun applyExif(ctx: Context, uri: Uri, bmp: Bitmap): Bitmap {
        val orientation = try {
            ctx.contentResolver.openInputStream(uri)?.use {
                ExifInterface(it).getAttributeInt(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL)
            } ?: ExifInterface.ORIENTATION_NORMAL
        } catch (_: Exception) {
            ExifInterface.ORIENTATION_NORMAL
        }
        return rotate(bmp, orientation)
    }

    private fun applyExifFile(path: String, bmp: Bitmap): Bitmap {
        val orientation = try {
            ExifInterface(path).getAttributeInt(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL)
        } catch (_: Exception) {
            ExifInterface.ORIENTATION_NORMAL
        }
        return rotate(bmp, orientation)
    }

    private fun rotate(bmp: Bitmap, orientation: Int): Bitmap {
        val m = Matrix()
        when (orientation) {
            ExifInterface.ORIENTATION_ROTATE_90 -> m.postRotate(90f)
            ExifInterface.ORIENTATION_ROTATE_180 -> m.postRotate(180f)
            ExifInterface.ORIENTATION_ROTATE_270 -> m.postRotate(270f)
            ExifInterface.ORIENTATION_FLIP_HORIZONTAL -> m.postScale(-1f, 1f)
            ExifInterface.ORIENTATION_FLIP_VERTICAL -> m.postScale(1f, -1f)
            else -> return bmp
        }
        return try {
            val out = Bitmap.createBitmap(bmp, 0, 0, bmp.width, bmp.height, m, true)
            if (out !== bmp) bmp.recycle()
            out
        } catch (_: Exception) {
            bmp
        }
    }

    fun scaleToLongSide(src: Bitmap, maxSide: Int): Bitmap {
        val longSide = max(src.width, src.height)
        if (longSide <= maxSide) return src
        val scale = maxSide.toFloat() / longSide
        val w = max(1, Math.round(src.width * scale))
        val h = max(1, Math.round(src.height * scale))
        val out = Bitmap.createScaledBitmap(src, w, h, true)
        if (out !== src) src.recycle()
        return out
    }

    fun saveJpeg(bmp: Bitmap, file: File, quality: Int = 95) {
        file.parentFile?.mkdirs()
        file.outputStream().use { bmp.compress(Bitmap.CompressFormat.JPEG, quality, it) }
    }
}
