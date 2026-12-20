package com.offlineocr.ui

import android.Manifest
import android.app.AlertDialog
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.net.Uri
import android.os.Bundle
import android.provider.MediaStore
import android.util.Log
import android.view.View
import android.widget.Button
import android.widget.ProgressBar
import android.widget.TextView
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import androidx.core.content.FileProvider
import com.offlineocr.R
import com.offlineocr.core.AppPaths
import com.offlineocr.core.DocxExporter
import com.offlineocr.core.HistoryStore
import com.offlineocr.core.OcrDocument
import com.offlineocr.net.LinkService
import com.offlineocr.net.NetLink
import com.offlineocr.ocr.OcrPipeline
import com.offlineocr.ocr.OcrResultHolder
import com.offlineocr.ocr.PdfSource
import com.offlineocr.util.ImageLoader
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

class MainActivity : AppCompatActivity() {

    private lateinit var txtStatus: TextView
    private lateinit var txtLink: TextView
    private lateinit var progress: ProgressBar
    private var pendingPhoto: File? = null
    private var busy = false
    private var useLayout = true

    private val io = Executors.newSingleThreadExecutor { r -> Thread(r, "ocr-io").apply { isDaemon = true } }

    private val requestCamera = registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) takePhoto() else Toast.makeText(this, "需要相机权限才能拍照识别", Toast.LENGTH_LONG).show()
    }

    private val takePicture = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { res ->
        val f = pendingPhoto
        if (res.resultCode != RESULT_OK || f == null || !f.exists() || f.length() == 0L) {
            Toast.makeText(this, "拍照已取消或没有拿到照片", Toast.LENGTH_SHORT).show()
            return@registerForActivityResult
        }
        runOcrFromFile(f)
    }

    private val pickImage = registerForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        if (uri != null) runOcrFromUri(uri)
    }

    private val pickPdf = registerForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        if (uri != null) runPdf(uri)
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)
        txtStatus = findViewById(R.id.txtStatus)
        txtLink = findViewById(R.id.txtLink)
        progress = findViewById(R.id.progress)

        findViewById<Button>(R.id.btnCamera).setOnClickListener {
            if (ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) {
                takePhoto()
            } else {
                requestCamera.launch(Manifest.permission.CAMERA)
            }
        }

        findViewById<Button>(R.id.btnImage).setOnClickListener { pickImage.launch("image/*") }

        findViewById<Button>(R.id.btnPdf).setOnClickListener { pickPdf.launch("application/pdf") }

        findViewById<Button>(R.id.btnHistory).setOnClickListener {
            startActivity(Intent(this, HistoryActivity::class.java))
        }

        findViewById<Button>(R.id.btnChat).setOnClickListener {
            NetLink.init(applicationContext)
            LinkService.ensure(this)
            startActivity(Intent(this, ChatActivity::class.java))
        }

        findViewById<Button>(R.id.btnScan).setOnClickListener {
            startActivity(Intent(this, ScanActivity::class.java))
        }

        val chk = findViewById<android.widget.CheckBox>(R.id.chkLayout)
        useLayout = chk.isChecked
        chk.setOnCheckedChangeListener { _, checked -> useLayout = checked }
    }

    override fun onResume() {
        super.onResume()
        NetLink.init(applicationContext)
        txtLink.text = "互传状态：" + NetLink.state()
    }

    /**
     * 拍照：MediaStore.ACTION_IMAGE_CAPTURE + EXTRA_OUTPUT，
     * 让相机把原始分辨率照片直接写到我们提供的文件，避免系统返回压缩缩略图。
     */
    private fun takePhoto() {
        try {
            val stamp = SimpleDateFormat("yyyyMMdd_HHmmss", Locale.CHINA).format(Date())
            val f = File(AppPaths.shotDir, "IMG_$stamp.jpg")
            val uri: Uri = FileProvider.getUriForFile(this, packageName + ".files", f)
            pendingPhoto = f
            val intent = Intent(MediaStore.ACTION_IMAGE_CAPTURE)
            intent.putExtra(MediaStore.EXTRA_OUTPUT, uri)
            intent.addFlags(Intent.FLAG_GRANT_WRITE_URI_PERMISSION or Intent.FLAG_GRANT_READ_URI_PERMISSION)
            takePicture.launch(intent)
        } catch (e: Exception) {
            Toast.makeText(this, "无法启动相机：${e.message}", Toast.LENGTH_LONG).show()
        }
    }

    private fun runOcrFromFile(f: File) {
        runOcr("拍照_" + f.nameWithoutExtension, "拍照") { ImageLoader.decodeFile(f.absolutePath) }
    }

    private fun runOcrFromUri(uri: Uri) {
        note("pick uri=$uri")
        runOcr("图片_" + System.currentTimeMillis(), "图片") { ImageLoader.decodeUri(this, uri) }
    }

    private fun runOcr(title: String, source: String, loader: () -> Bitmap) {
        if (busy) {
            Toast.makeText(this, "正在识别中，请稍候", Toast.LENGTH_SHORT).show()
            return
        }
        busy = true
        progress.visibility = View.VISIBLE
        txtStatus.text = "正在准备…"
        io.execute {
            var bmp: Bitmap? = null
            try {
                bmp = loader()
                note("正在加载模型…")
                val t0 = System.currentTimeMillis()
                val doc = OcrPipeline.process(bmp, title, useLayout) { msg -> note(msg) }
                val out = exportDocx(doc)
                OcrResultHolder.doc = doc
                OcrResultHolder.docxPath = out.absolutePath
                HistoryStore.addFromDoc(doc, source, out.absolutePath)
                note("识别完成：用时 ${(System.currentTimeMillis() - t0) / 1000.0} 秒，已生成 Word：${out.name}")
            } catch (e: Throwable) {
                note("识别失败：" + (e.message ?: e.javaClass.simpleName))
            } finally {
                try {
                    bmp?.recycle()
                } catch (_: Exception) {
                }
                runOnUiThread {
                    busy = false
                    progress.visibility = View.GONE
                }
            }
        }
    }

    /** PDF：逐页渲染 → 逐页识别 → 拼成多页文档（全程离线，页数有上限）。 */
    private fun runPdf(uri: Uri) {
        if (busy) {
            Toast.makeText(this, "正在识别中，请稍候", Toast.LENGTH_SHORT).show()
            return
        }
        busy = true
        progress.visibility = View.VISIBLE
        txtStatus.text = "正在打开 PDF…"
        io.execute {
            var src: PdfSource? = null
            try {
                val pdf = PdfSource.open(this, uri)
                src = pdf
                val total = pdf.pageCount
                val limit = PdfSource.MAX_PAGES
                if (total > limit && !confirmPages(total, limit)) {
                    note("已取消 PDF 识别（共 $total 页，上限 $limit 页）")
                    return@execute
                }
                val pages = minOf(total, limit)
                val doc = OcrDocument()
                doc.title = queryDisplayName(uri) ?: ("PDF_" + System.currentTimeMillis())
                var pageStart = System.currentTimeMillis()
                var ocrMs = 0L
                for (i in 0 until pages) {
                    note("正在识别第 ${i + 1}/$pages 页…")
                    val bmp = pdf.renderPage(i)
                    try {
                        val page = OcrPipeline.processPage(bmp, i, useLayout) { msg ->
                            Log.i("OfflineOCR", "第${i + 1}页 $msg")
                        }
                        doc.pages.add(page)
                    } finally {
                        try {
                            bmp.recycle()
                        } catch (_: Exception) {
                        }
                    }
                    val cost = System.currentTimeMillis() - pageStart
                    ocrMs += cost
                    Log.i("OfflineOCR", "PDF 第 ${i + 1}/$pages 页完成，用时 ${cost}ms，内存 maxHeap=${Runtime.getRuntime().maxMemory() / 1048576}MB used=${(Runtime.getRuntime().totalMemory() - Runtime.getRuntime().freeMemory()) / 1048576}MB")
                    note("第 ${i + 1}/$pages 页完成，用时 ${"%.1f".format(cost / 1000.0)} 秒")
                    pageStart = System.currentTimeMillis()
                }
                pdf.close()
                src = null
                val out = exportDocx(doc)
                OcrResultHolder.doc = doc
                OcrResultHolder.docxPath = out.absolutePath
                HistoryStore.addFromDoc(doc, "PDF", out.absolutePath)
                val chars = doc.allText().length
                val extra = if (total > limit) "（PDF 共 $total 页，仅识别前 $limit 页）" else ""
                val avg = if (pages > 0) ocrMs / pages else 0
                note("识别完成：$pages 页 / $chars 字，平均每页 ${"%.1f".format(avg / 1000.0)} 秒$extra，已生成 Word：${out.name}")
            } catch (e: Throwable) {
                note("PDF 识别失败：" + (e.message ?: e.javaClass.simpleName))
            } finally {
                try {
                    src?.close()
                } catch (_: Exception) {
                }
                runOnUiThread {
                    busy = false
                    progress.visibility = View.GONE
                }
            }
        }
    }

    /** 页数超限时由后台线程同步询问用户。 */
    private fun confirmPages(total: Int, limit: Int): Boolean {
        val latch = CountDownLatch(1)
        val ok = AtomicBoolean(false)
        runOnUiThread {
            try {
                AlertDialog.Builder(this)
                    .setTitle("PDF 页数较多")
                    .setMessage("该 PDF 共 $total 页，单次最多识别 $limit 页（页数越多耗时越长、占用内存越大）。\n\n是否只识别前 $limit 页？")
                    .setPositiveButton("识别前 $limit 页") { _, _ ->
                        ok.set(true)
                        latch.countDown()
                    }
                    .setNegativeButton("取消") { _, _ -> latch.countDown() }
                    .setOnCancelListener { latch.countDown() }
                    .show()
            } catch (_: Exception) {
                latch.countDown()
            }
        }
        latch.await()
        return ok.get()
    }

    /** 取所选文件的显示名（DocumentsUI 返回的 lastPathSegment 是 raw:/... 不好看）。 */
    private fun queryDisplayName(uri: Uri): String? {
        try {
            contentResolver.query(uri, arrayOf(MediaStore.MediaColumns.DISPLAY_NAME), null, null, null)?.use { c ->
                if (c.moveToFirst()) return c.getString(0)
            }
        } catch (_: Exception) {
        }
        return null
    }

    private fun exportDocx(doc: OcrDocument): File {        val stamp = SimpleDateFormat("yyyyMMdd_HHmmss", Locale.CHINA).format(Date())
        val out = File(AppPaths.exportDir, "离线OCR_$stamp.docx")
        DocxExporter.export(doc, out.absolutePath)
        return out
    }

    private fun note(msg: String) {
        Log.i("OfflineOCR", msg)
        ui(msg)
    }

    private fun ui(msg: String) {
        runOnUiThread {
            txtStatus.text = msg
            if (msg.startsWith("识别完成") && !isFinishing) {
                startActivity(Intent(this, ResultActivity::class.java))
            }
        }
    }

    override fun onDestroy() {
        try {
            io.shutdown()
        } catch (_: Exception) {
        }
        super.onDestroy()
    }
}
