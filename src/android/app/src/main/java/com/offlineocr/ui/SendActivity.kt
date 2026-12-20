package com.offlineocr.ui

import android.app.AlertDialog
import android.content.ClipboardManager
import android.content.Context
import android.os.Bundle
import android.text.Editable
import android.text.TextWatcher
import android.view.View
import android.widget.Button
import android.widget.EditText
import android.widget.TextView
import android.widget.Toast
import androidx.appcompat.app.AppCompatActivity
import com.offlineocr.R
import com.offlineocr.core.HistoryStore
import com.offlineocr.net.ChatMessage
import com.offlineocr.net.LinkService
import com.offlineocr.net.MsgStatus
import com.offlineocr.net.NetLink
import com.offlineocr.ocr.OcrResultHolder

/**
 * 发送窗口：可选内容来源（当前结果 / 识别历史 / 剪切板），
 * 发送后实时显示「发送中 / 已送达 / 失败（可重试）」，不再静默发送。
 */
class SendActivity : AppCompatActivity(), NetLink.Listener {

    companion object {
        /** 从历史或结果页带入的初始文本（避免把大段文字塞进 Intent）。 */
        var pendingText: String = ""
    }

    private lateinit var etText: EditText
    private lateinit var txtLinkState: TextView
    private lateinit var txtSendState: TextView
    private lateinit var txtCount: TextView
    private lateinit var btnSend: Button
    private lateinit var btnRetry: Button

    private var lastMsg: ChatMessage? = null

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_send)
        etText = findViewById(R.id.etText)
        txtLinkState = findViewById(R.id.txtLinkState)
        txtSendState = findViewById(R.id.txtSendState)
        txtCount = findViewById(R.id.txtCount)
        btnSend = findViewById(R.id.btnSend)
        btnRetry = findViewById(R.id.btnRetry)

        NetLink.init(applicationContext)
        LinkService.ensure(this)
        NetLink.addListener(this)
        renderLink(NetLink.state())

        if (pendingText.isNotEmpty()) {
            etText.setText(pendingText)
            pendingText = ""
        }
        updateCount()

        findViewById<Button>(R.id.btnSrcCurrent).setOnClickListener { fillFromCurrent() }
        findViewById<Button>(R.id.btnSrcHistory).setOnClickListener { pickFromHistory() }
        findViewById<Button>(R.id.btnSrcClip).setOnClickListener { fillFromClipboard() }
        findViewById<TextView>(R.id.btnSendClose).setOnClickListener { finish() }
        btnSend.setOnClickListener { doSend() }
        btnRetry.setOnClickListener {
            val m = lastMsg ?: return@setOnClickListener
            NetLink.retry(m)
            renderMessage(m, retried = true)
        }

        etText.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, start: Int, count: Int, after: Int) {}
            override fun onTextChanged(s: CharSequence?, start: Int, before: Int, count: Int) {}
            override fun afterTextChanged(s: Editable?) {
                updateCount()
            }
        })
    }

    private fun updateCount() {
        txtCount.text = "${etText.text.length} 字"
    }

    private fun fillFromCurrent() {
        val text = OcrResultHolder.doc?.allText().orEmpty()
        if (text.isEmpty()) {
            Toast.makeText(this, "当前没有识别结果，请先识别或改用识别历史", Toast.LENGTH_SHORT).show()
            return
        }
        etText.setText(text)
        txtSendState.text = "已填入当前识别结果（${text.length} 字）"
    }

    private fun pickFromHistory() {
        val items = HistoryStore.list()
        if (items.isEmpty()) {
            Toast.makeText(this, "还没有识别历史", Toast.LENGTH_SHORT).show()
            return
        }
        val labels = items.map { "${it.title}\n${it.pages} 页 · ${it.chars} 字" }.toTypedArray()
        AlertDialog.Builder(this)
            .setTitle("选择识别历史")
            .setItems(labels) { _, which ->
                val item = items[which]
                etText.setText(item.text)
                txtSendState.text = "已填入历史《${item.title}》（${item.chars} 字）"
            }
            .setNegativeButton("取消", null)
            .show()
    }

    private fun fillFromClipboard() {
        val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        val clip = cm.primaryClip
        if (clip == null || clip.itemCount == 0) {
            Toast.makeText(this, "剪切板里没有文字", Toast.LENGTH_SHORT).show()
            return
        }
        val sb = StringBuilder()
        for (i in 0 until clip.itemCount) {
            val cs = clip.getItemAt(i).coerceToText(this) ?: continue
            if (sb.isNotEmpty()) sb.append('\n')
            sb.append(cs)
        }
        if (sb.isEmpty()) {
            Toast.makeText(this, "剪切板里没有文字", Toast.LENGTH_SHORT).show()
            return
        }
        etText.setText(sb.toString())
        txtSendState.text = "已读取剪切板（${sb.length} 字）"
    }

    private fun doSend() {
        val text = etText.text.toString().trim()
        if (text.isEmpty()) {
            Toast.makeText(this, "没有可发送的内容", Toast.LENGTH_SHORT).show()
            return
        }
        val m = NetLink.sendText(text)
        lastMsg = m
        btnSend.isEnabled = false
        btnRetry.visibility = View.GONE
        renderMessage(m, retried = false)
    }

    private fun renderMessage(m: ChatMessage, retried: Boolean) {
        val chars = m.text.length
        when (m.status) {
            MsgStatus.SENDING -> {
                if (NetLink.isConnected()) {
                    txtSendState.text = "发送中…（$chars 字，等待电脑确认）"
                } else {
                    txtSendState.text = "电脑未连接：已排队 $chars 字\n连上电脑后会自动发送；可在「互传聊天」里查看连接状态"
                }
                btnSend.isEnabled = false
                btnRetry.visibility = View.GONE
            }
            MsgStatus.SENT -> {
                txtSendState.text = "已送达 ${NetLink.peerName()}（$chars 字）\n${timeText(m.time)}"
                btnSend.isEnabled = true
                btnRetry.visibility = View.GONE
            }
            MsgStatus.FAILED -> {
                txtSendState.text = "发送失败：没收到电脑确认\n可点「重试发送」，或先确认两端已连接同一局域网并完成配对"
                btnSend.isEnabled = true
                btnRetry.visibility = View.VISIBLE
            }
            else -> {
                txtSendState.text = if (retried) "已重新排队发送（$chars 字）" else "状态：${m.status.name}"
                btnSend.isEnabled = true
            }
        }
    }

    private fun renderLink(state: String) {
        txtLinkState.text = "互传状态：$state"
    }

    private fun timeText(t: Long): String =
        java.text.SimpleDateFormat("HH:mm:ss", java.util.Locale.CHINA).format(java.util.Date(t))

    override fun onState(text: String) {
        runOnUiThread { renderLink(text) }
    }

    override fun onMessageChanged(msg: ChatMessage) {
        val cur = lastMsg ?: return
        if (msg.id != cur.id) return
        runOnUiThread { renderMessage(msg, retried = false) }
    }

    override fun onDestroy() {
        NetLink.removeListener(this)
        super.onDestroy()
    }
}
