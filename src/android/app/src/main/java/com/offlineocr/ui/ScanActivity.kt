package com.offlineocr.ui

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Bundle
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.core.content.ContextCompat
import com.google.zxing.BarcodeFormat
import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.MultiFormatReader
import com.google.zxing.NotFoundException
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.common.HybridBinarizer
import com.offlineocr.R
import com.offlineocr.net.LinkService
import com.offlineocr.net.NetLink
import java.net.URLDecoder
import java.util.concurrent.Executors

/** 扫码配对：CameraX 取预览帧 + ZXing 本地解码（不联网）。 */
class ScanActivity : AppCompatActivity() {

    private lateinit var preview: PreviewView
    private val executor = Executors.newSingleThreadExecutor { r -> Thread(r, "qr-scan").apply { isDaemon = true } }
    private val reader = MultiFormatReader().apply {
        setHints(
            mapOf(
                DecodeHintType.POSSIBLE_FORMATS to listOf(BarcodeFormat.QR_CODE),
                DecodeHintType.TRY_HARDER to true
            )
        )
    }

    @Volatile
    private var handled = false

    private val requestCamera = registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) startCamera() else {
            Toast.makeText(this, "需要相机权限才能扫码", Toast.LENGTH_LONG).show()
            finish()
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_scan)
        preview = findViewById(R.id.preview)
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) {
            startCamera()
        } else {
            requestCamera.launch(Manifest.permission.CAMERA)
        }
    }

    private fun startCamera() {
        val future = ProcessCameraProvider.getInstance(this)
        future.addListener({
            try {
                val provider = future.get()
                val previewCase = Preview.Builder().build().also {
                    it.setSurfaceProvider(preview.surfaceProvider)
                }
                val analysis = ImageAnalysis.Builder()
                    .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                    .build()
                analysis.setAnalyzer(executor) { image -> analyze(image) }
                provider.unbindAll()
                provider.bindToLifecycle(this, CameraSelector.DEFAULT_BACK_CAMERA, previewCase, analysis)
            } catch (e: Exception) {
                Toast.makeText(this, "相机启动失败：${e.message}", Toast.LENGTH_LONG).show()
                finish()
            }
        }, ContextCompat.getMainExecutor(this))
    }

    private fun analyze(image: ImageProxy) {
        try {
            if (handled) return
            val plane = image.planes[0]
            val w = image.width
            val h = image.height
            val rowStride = plane.rowStride
            val buf = plane.buffer
            buf.rewind()
            val lum = ByteArray(w * h)
            val row = ByteArray(rowStride)
            for (y in 0 until h) {
                val need = minOf(rowStride, buf.remaining())
                if (need <= 0) break
                buf.get(row, 0, need)
                System.arraycopy(row, 0, lum, y * w, minOf(w, need))
            }
            val r = rotateLum(lum, w, h, image.imageInfo.rotationDegrees)
            val source = PlanarYUVLuminanceSource(r.first, r.second, r.third, 0, 0, r.second, r.third, false)
            val bitmap = BinaryBitmap(HybridBinarizer(source))
            val result = reader.decodeWithState(bitmap)
            reader.reset()
            handled = true
            onQr(result.text)
        } catch (_: NotFoundException) {
        } catch (_: Exception) {
        } finally {
            image.close()
        }
    }

    private fun rotateLum(src: ByteArray, w: Int, h: Int, degrees: Int): Triple<ByteArray, Int, Int> {
        when (degrees) {
            90 -> {
                val out = ByteArray(w * h)
                for (y in 0 until h) for (x in 0 until w) out[x * h + (h - 1 - y)] = src[y * w + x]
                return Triple(out, h, w)
            }
            180 -> {
                val out = ByteArray(w * h)
                for (y in 0 until h) for (x in 0 until w) out[(h - 1 - y) * w + (w - 1 - x)] = src[y * w + x]
                return Triple(out, w, h)
            }
            270 -> {
                val out = ByteArray(w * h)
                for (y in 0 until h) for (x in 0 until w) out[(w - 1 - x) * h + y] = src[y * w + x]
                return Triple(out, h, w)
            }
            else -> return Triple(src, w, h)
        }
    }

    private fun onQr(text: String) {
        if (!text.startsWith("OFFLINEOCR:1:")) {
            runOnUiThread { Toast.makeText(this, "不是本软件的配对二维码", Toast.LENGTH_SHORT).show() }
            handled = false
            return
        }
        val body = text.removePrefix("OFFLINEOCR:1:")
        val parts = body.split(":")
        if (parts.size < 4) {
            runOnUiThread { Toast.makeText(this, "二维码内容不完整", Toast.LENGTH_SHORT).show() }
            handled = false
            return
        }
        val host = parts[0]
        val port = parts[1].toIntOrNull() ?: NetLink.DEFAULT_PORT
        val token = parts[2]
        val name = try {
            URLDecoder.decode(parts.subList(3, parts.size).joinToString(":"), "UTF-8")
        } catch (_: Exception) {
            "PC"
        }
        runOnUiThread {
            NetLink.init(applicationContext)
            NetLink.configure(applicationContext, host, port, token, name)
            LinkService.ensure(this)
            Toast.makeText(this, "已配对：$host:$port", Toast.LENGTH_SHORT).show()
            val i = Intent(this, ChatActivity::class.java)
            i.addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP)
            startActivity(i)
            finish()
        }
    }

    override fun onDestroy() {
        try {
            executor.shutdownNow()
        } catch (_: Exception) {
        }
        super.onDestroy()
    }
}
