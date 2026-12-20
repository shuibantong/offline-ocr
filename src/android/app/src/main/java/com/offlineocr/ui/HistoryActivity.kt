package com.offlineocr.ui

import android.app.AlertDialog
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.os.Bundle
import android.text.TextUtils
import android.view.View
import android.view.ViewGroup
import android.widget.BaseAdapter
import android.widget.Button
import android.widget.LinearLayout
import android.widget.ListView
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import com.offlineocr.R
import com.offlineocr.core.AppPaths
import com.offlineocr.core.DocxExporter
import com.offlineocr.core.HistoryItem
import com.offlineocr.core.HistoryStore
import com.offlineocr.util.FileOpener
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/** 识别历史：列表查看、点开看全文并可复制/发送、长按删除单条、右上角清空。 */
class HistoryActivity : AppCompatActivity() {

    private lateinit var listView: ListView
    private lateinit var txtEmpty: TextView
    private var items: List<HistoryItem> = ArrayList()
    private var detailDialog: AlertDialog? = null
    private val adapter = HistoryAdapter()
    private val fmt = SimpleDateFormat("MM-dd HH:mm", Locale.CHINA)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_history)
        listView = findViewById(R.id.listHistory)
        txtEmpty = findViewById(R.id.txtEmpty)
        listView.adapter = adapter
        listView.setOnItemClickListener { _, _, pos, _ ->
            if (pos in items.indices) showDetail(items[pos])
        }
        listView.setOnItemLongClickListener { _, _, pos, _ ->
            if (pos in items.indices) confirmDelete(items[pos])
            true
        }
        findViewById<TextView>(R.id.btnClear).setOnClickListener { confirmClear() }
    }

    override fun onResume() {
        super.onResume()
        reload()
    }

    private fun reload() {
        items = HistoryStore.list()
        adapter.notifyDataSetChanged()
        txtEmpty.visibility = if (items.isEmpty()) View.VISIBLE else View.GONE
        listView.visibility = if (items.isEmpty()) View.GONE else View.VISIBLE
    }

    private fun showDetail(item: HistoryItem) {
        val tv = TextView(this).apply {
            text = item.text
            setTextIsSelectable(true)
            textSize = 13f
            setTextColor(Color.parseColor("#1C2430"))
            setPadding(dp(4), dp(4), dp(4), dp(4))
        }
        val sv = ScrollView(this).apply { addView(tv) }

        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(14), dp(4), dp(14), dp(6))
        }
        root.addView(sv, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(300)))

        val row1 = actionRow()
        val row2 = actionRow()
        row1.addView(actionButton("导出 Word") { exportWord(item) }, weightParams(false))
        row1.addView(actionButton("复制全文") { copyText(item.text) }, weightParams(true))
        row2.addView(actionButton("发送到电脑") {
            SendActivity.pendingText = item.text
            startActivity(Intent(this, SendActivity::class.java))
        }, weightParams(false))
        row2.addView(actionButton("删除") { confirmDelete(item) }, weightParams(true))
        root.addView(row1)
        root.addView(row2)

        detailDialog = AlertDialog.Builder(this)
            .setTitle(item.title + " · " + item.pages + " 页 · " + item.chars + " 字")
            .setView(root)
            .setNegativeButton("关闭", null)
            .show()
    }

    private fun actionRow(): LinearLayout = LinearLayout(this).apply {
        orientation = LinearLayout.HORIZONTAL
        setPadding(0, dp(8), 0, 0)
    }

    private fun actionButton(text: String, onClick: () -> Unit): Button = Button(this).apply {
        this.text = text
        isAllCaps = false
        textSize = 14f
        setTextColor(Color.parseColor("#1C2430"))
        background = ContextCompat.getDrawable(this@HistoryActivity, R.drawable.bg_btn_light)
        setOnClickListener { onClick() }
    }

    private fun weightParams(withLeftGap: Boolean): LinearLayout.LayoutParams =
        LinearLayout.LayoutParams(0, dp(42), 1f).apply {
            if (withLeftGap) leftMargin = dp(8)
        }

    /** 导出 Word：优先用该次识别已生成的 docx，文件不在了就按历史全文重新生成。 */
    private fun exportWord(item: HistoryItem) {
        try {
            val existing = item.docxPath.takeIf { it.isNotEmpty() && File(it).exists() }
            val out: File = if (existing != null) {
                File(existing)
            } else {
                val stamp = SimpleDateFormat("yyyyMMdd_HHmmss", Locale.CHINA).format(Date())
                File(AppPaths.exportDir, "${safeName(item.title)}_$stamp.docx").also {
                    DocxExporter.exportText(item.title, item.text, it.absolutePath)
                }
            }
            Toast.makeText(this, "Word 已保存：${out.absolutePath}", Toast.LENGTH_LONG).show()
            if (!FileOpener.open(this, out.absolutePath)) {
                Toast.makeText(this, "没有可打开 .docx 的应用，文件已保存在：${out.absolutePath}", Toast.LENGTH_LONG).show()
            }
        } catch (e: Exception) {
            Toast.makeText(this, "导出 Word 失败：${e.message}", Toast.LENGTH_LONG).show()
        }
    }

    private fun safeName(s: String): String {
        var n = s
        for (c in charArrayOf('/', '\\', ':', '*', '?', '"', '<', '>', '|', '\n', '\r')) n = n.replace(c, '_')
        n = n.trim()
        if (n.isEmpty()) n = "识别历史"
        return if (n.length > 40) n.substring(0, 40) else n
    }

    private fun copyText(text: String) {
        val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        cm.setPrimaryClip(ClipData.newPlainText("离线OCR", text))
        Toast.makeText(this, "已复制 ${text.length} 字", Toast.LENGTH_SHORT).show()
    }

    private fun confirmDelete(item: HistoryItem) {
        AlertDialog.Builder(this)
            .setTitle("删除这条历史？")
            .setMessage(item.title + "\n" + item.chars + " 字 · " + fmt.format(Date(item.time)))
            .setPositiveButton("删除") { _, _ ->
                HistoryStore.delete(item.id)
                detailDialog?.dismiss()
                reload()
                Toast.makeText(this, "已删除", Toast.LENGTH_SHORT).show()
            }
            .setNegativeButton("取消", null)
            .show()
    }

    private fun confirmClear() {
        if (items.isEmpty()) {
            Toast.makeText(this, "历史已是空的", Toast.LENGTH_SHORT).show()
            return
        }
        AlertDialog.Builder(this)
            .setTitle("清空全部识别历史？")
            .setMessage("将删除 ${items.size} 条历史记录（已导出的 Word/Markdown/JSON 文件不受影响）。")
            .setPositiveButton("清空") { _, _ ->
                HistoryStore.clear()
                reload()
                Toast.makeText(this, "已清空识别历史", Toast.LENGTH_SHORT).show()
            }
            .setNegativeButton("取消", null)
            .show()
    }

    private fun dp(v: Int): Int = (v * resources.displayMetrics.density).toInt()

    private inner class HistoryAdapter : BaseAdapter() {
        override fun getCount(): Int = items.size
        override fun getItem(position: Int): Any = items[position]
        override fun getItemId(position: Int): Long = items[position].id.hashCode().toLong()

        override fun getView(position: Int, convertView: View?, parent: ViewGroup?): View {
            val item = items[position]
            val ctx = this@HistoryActivity
            val root = LinearLayout(ctx).apply {
                orientation = LinearLayout.VERTICAL
                setPadding(dp(16), dp(12), dp(16), dp(12))
                setBackgroundColor(Color.WHITE)
            }
            val title = TextView(ctx).apply {
                text = item.title
                textSize = 15f
                setTextColor(Color.parseColor("#1C2430"))
                setSingleLine(true)
                ellipsize = TextUtils.TruncateAt.END
            }
            val meta = TextView(ctx).apply {
                text = "${item.source} · ${item.pages} 页 · ${item.chars} 字 · ${fmt.format(Date(item.time))}"
                textSize = 12f
                setTextColor(Color.parseColor("#7A828C"))
                setPadding(0, dp(3), 0, dp(3))
            }
            val preview = TextView(ctx).apply {
                val one = item.text.replace('\n', ' ')
                text = if (one.length > 48) one.substring(0, 48) + "…" else one
                textSize = 12f
                setTextColor(Color.parseColor("#5A6270"))
                setSingleLine(true)
                ellipsize = TextUtils.TruncateAt.END
            }
            root.addView(title)
            root.addView(meta)
            root.addView(preview)
            return root
        }
    }
}
