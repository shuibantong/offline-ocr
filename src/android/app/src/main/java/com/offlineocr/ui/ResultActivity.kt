package com.offlineocr.ui

import android.app.AlertDialog
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.widget.Button
import android.widget.TextView
import android.widget.Toast
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.FileProvider
import com.offlineocr.R
import com.offlineocr.core.AppPaths
import com.offlineocr.core.DocxExporter
import com.offlineocr.core.JsonExporter
import com.offlineocr.core.MarkdownExporter
import com.offlineocr.ocr.OcrResultHolder
import com.offlineocr.util.FileOpener
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/** 识别结果：全文展示、复制、导出 Word（纯本地生成 .docx）、发到电脑、分享到微信/QQ。 */
class ResultActivity : AppCompatActivity() {

    private var docxPath: String? = null
    private var fullText: String = ""

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_result)
        val doc = OcrResultHolder.doc
        val txt = findViewById<TextView>(R.id.txtResult)
        val info = findViewById<TextView>(R.id.txtInfo)

        fullText = doc?.allText().orEmpty()
        txt.text = fullText
        val pages = doc?.pages?.size ?: 0
        val regions = doc?.pages?.sumOf { it.regions.size } ?: 0
        val figs = doc?.pages?.sumOf { p -> p.elements.count { it is com.offlineocr.core.FigureElement } } ?: 0
        var infoText = "$pages 页 · ${fullText.length} 字"
        if (regions > 0) infoText += " · 区域 $regions"
        if (figs > 0) infoText += " · 插图 $figs"
        info.text = infoText
        findViewById<TextView>(R.id.txtTitle).text = doc?.title ?: "识别结果"
        docxPath = OcrResultHolder.docxPath

        findViewById<Button>(R.id.btnCopy).setOnClickListener { copyText(fullText) }
        findViewById<Button>(R.id.btnWord).setOnClickListener { ensureDocxAndOpen() }
        findViewById<Button>(R.id.btnOpen).setOnClickListener { ensureDocxAndOpen() }
        findViewById<Button>(R.id.btnToPc).setOnClickListener { openSendWindow() }
        findViewById<Button>(R.id.btnShare).setOnClickListener { showShareDialog() }
        findViewById<Button>(R.id.btnMd).setOnClickListener { exportSide("md") { MarkdownExporter.export(OcrResultHolder.doc!!, it.absolutePath) } }
        findViewById<Button>(R.id.btnJson).setOnClickListener { exportSide("json") { JsonExporter.export(OcrResultHolder.doc!!, it.absolutePath) } }
    }

    /** 导出 Markdown / JSON（含插图目录），保存后直接打开。 */
    private fun exportSide(ext: String, writer: (File) -> Unit) {
        val doc = OcrResultHolder.doc
        if (doc == null) {
            Toast.makeText(this, "没有可导出的内容", Toast.LENGTH_SHORT).show()
            return
        }
        try {
            val stamp = docxPath?.let { File(it).nameWithoutExtension }
                ?: ("离线OCR_" + SimpleDateFormat("yyyyMMdd_HHmmss", Locale.CHINA).format(Date()))
            val out = File(AppPaths.exportDir, "$stamp.$ext")
            writer(out)
            Toast.makeText(this, "已导出：${out.absolutePath}", Toast.LENGTH_LONG).show()
            if (!FileOpener.open(this, out.absolutePath)) {
                Toast.makeText(this, "没有可打开 .$ext 的应用，文件已保存在：${out.absolutePath}", Toast.LENGTH_LONG).show()
            }
        } catch (e: Exception) {
            Toast.makeText(this, "导出失败：${e.message}", Toast.LENGTH_LONG).show()
        }
    }

    private fun copyText(text: String) {
        val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        var ok = false
        for (attempt in 0 until 2) {
            try {
                cm.setPrimaryClip(ClipData.newPlainText("离线OCR", text))
                ok = true
                break
            } catch (_: Exception) {
                Thread.sleep(120)
            }
        }
        Toast.makeText(this, if (ok) "已复制 ${text.length} 字" else "复制失败，请稍后重试", Toast.LENGTH_SHORT).show()
    }

    /** 打开发送窗口：可选择内容来源、查看连接与发送状态、失败重试。 */
    private fun openSendWindow() {
        if (fullText.isEmpty()) {
            Toast.makeText(this, "没有可发送的内容", Toast.LENGTH_SHORT).show()
            return
        }
        SendActivity.pendingText = fullText
        startActivity(Intent(this, SendActivity::class.java))
    }

    private fun showShareDialog() {
        val items = arrayOf("分享识别文字", "分享 Word 文件")
        AlertDialog.Builder(this)
            .setTitle("分享到微信 / QQ")
            .setItems(items) { _, which ->
                if (which == 0) shareText() else shareDocx()
            }
            .setNegativeButton("取消", null)
            .show()
    }

    private fun shareText() {
        if (fullText.isEmpty()) {
            Toast.makeText(this, "没有可分享的内容", Toast.LENGTH_SHORT).show()
            return
        }
        val send = Intent(Intent.ACTION_SEND).apply {
            type = "text/plain"
            putExtra(Intent.EXTRA_SUBJECT, "离线OCR 识别结果")
            putExtra(Intent.EXTRA_TEXT, fullText)
        }
        startChooser(send)
    }

    private fun shareDocx() {
        val path = ensureDocxPath()
        if (path == null) {
            Toast.makeText(this, "导出 Word 失败", Toast.LENGTH_SHORT).show()
            return
        }
        val uri = FileProvider.getUriForFile(this, packageName + ".files", File(path))
        val send = Intent(Intent.ACTION_SEND).apply {
            type = "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
            putExtra(Intent.EXTRA_STREAM, uri)
            putExtra(Intent.EXTRA_SUBJECT, "离线OCR 识别结果")
            clipData = ClipData.newUri(contentResolver, "docx", uri)
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        }
        startChooser(send)
    }

    private fun startChooser(send: Intent) {
        try {
            startActivity(Intent.createChooser(send, "分享到"))
        } catch (e: Exception) {
            Toast.makeText(this, "没有可分享的应用：${e.message}", Toast.LENGTH_LONG).show()
        }
    }

    private fun ensureDocxPath(): String? {
        var path: String? = docxPath
        if (path != null && File(path).exists()) return path
        val doc = OcrResultHolder.doc ?: return null
        return try {
            val stamp = SimpleDateFormat("yyyyMMdd_HHmmss", Locale.CHINA).format(Date())
            val out = File(com.offlineocr.core.AppPaths.exportDir, "离线OCR_$stamp.docx")
            DocxExporter.export(doc, out.absolutePath)
            docxPath = out.absolutePath
            OcrResultHolder.docxPath = out.absolutePath
            out.absolutePath
        } catch (_: Exception) {
            null
        }
    }

    private fun ensureDocxAndOpen() {
        val p = ensureDocxPath()
        if (p == null) {
            Toast.makeText(this, "没有可导出的内容", Toast.LENGTH_SHORT).show()
            return
        }
        Toast.makeText(this, "Word 已保存：$p", Toast.LENGTH_LONG).show()
        if (!FileOpener.open(this, p)) {
            Toast.makeText(this, "没有可打开 .docx 的应用，文件已保存在：$p", Toast.LENGTH_LONG).show()
        }
    }
}
