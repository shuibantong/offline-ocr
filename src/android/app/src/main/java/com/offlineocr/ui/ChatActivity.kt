package com.offlineocr.ui

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.OpenableColumns
import android.view.KeyEvent
import android.view.View
import android.widget.Button
import android.widget.EditText
import android.widget.TextView
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import androidx.recyclerview.widget.LinearLayoutManager
import androidx.recyclerview.widget.RecyclerView
import com.offlineocr.R
import com.offlineocr.net.ChatMessage
import com.offlineocr.net.LinkService
import com.offlineocr.net.MsgKind
import com.offlineocr.net.NetLink
import com.offlineocr.util.FileOpener
import java.io.File

/** 局域网互传聊天：微信式左右气泡、乐观上屏、失败重发、文件进度与点击打开。 */
class ChatActivity : AppCompatActivity(), NetLink.Listener {

    private lateinit var list: RecyclerView
    private lateinit var input: EditText
    private lateinit var txtState: TextView
    private lateinit var txtPeer: TextView
    private lateinit var adapter: ChatAdapter

    private val pickFile = registerForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri == null) return@registerForActivityResult
        val name = queryName(uri)
        // 选择器返回时可能尚未连上：NetLink 会先落盘再等待连接就绪后自动发送
        Toast.makeText(this, "正在准备发送：$name", Toast.LENGTH_SHORT).show()
        NetLink.sendFileFromUri(this, uri, name)
        scrollToBottom()
    }

    private val scanPair = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) {
        updateHeader()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_chat)

        list = findViewById(R.id.list)
        input = findViewById(R.id.input)
        txtState = findViewById(R.id.txtState)
        txtPeer = findViewById(R.id.txtPeer)

        adapter = ChatAdapter(
            onFileClick = { m -> openFileBubble(m) },
            onRetryClick = { m -> NetLink.retry(m) }
        )
        adapter.setBubbleMaxWidth((resources.displayMetrics.widthPixels * 0.72f).toInt())
        list.layoutManager = LinearLayoutManager(this).apply { stackFromEnd = true }
        list.adapter = adapter

        NetLink.init(applicationContext)
        NetLink.addListener(this)
        LinkService.ensure(this)
        adapter.setAll(NetLink.snapshot())
        scrollToBottom()

        findViewById<Button>(R.id.btnSend).setOnClickListener { sendCurrent() }
        findViewById<Button>(R.id.btnFile).setOnClickListener { pickFile.launch(arrayOf("*/*")) }
        findViewById<Button>(R.id.btnPair).setOnClickListener {
            scanPair.launch(Intent(this, ScanActivity::class.java))
        }

        input.setOnKeyListener { _, keyCode, event ->
            if (keyCode == KeyEvent.KEYCODE_ENTER && event.action == KeyEvent.ACTION_DOWN && !event.isShiftPressed) {
                sendCurrent()
                true
            } else false
        }

        findViewById<View>(R.id.txtPeer).setOnClickListener { scrollToBottom() }
        requestNotificationPermission()
        updateHeader()
    }

    private fun requestNotificationPermission() {
        if (Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            try {
                requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 101)
            } catch (_: Exception) {
            }
        }
    }

    private fun sendCurrent() {
        val text = input.text.toString().trim()
        if (text.isEmpty()) return
        // 先清空输入框，再乐观上屏，主线程不做任何 IO
        input.setText("")
        NetLink.sendText(text)
        scrollToBottom()
    }

    private fun openFileBubble(m: ChatMessage) {
        if (m.kind != MsgKind.FILE) return
        if (m.localPath.isEmpty() || !File(m.localPath).exists()) {
            Toast.makeText(this, "文件已不存在：${m.localPath}", Toast.LENGTH_LONG).show()
            return
        }
        if (!FileOpener.open(this, m.localPath)) {
            Toast.makeText(this, "没有可打开该文件的应用：${m.localPath}", Toast.LENGTH_LONG).show()
        }
    }

    private fun queryName(uri: Uri): String {
        var name = "文件"
        try {
            contentResolver.query(uri, null, null, null, null)?.use { c ->
                val idx = c.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                if (idx >= 0 && c.moveToFirst()) {
                    val v = c.getString(idx)
                    if (!v.isNullOrEmpty()) name = v
                }
            }
        } catch (_: Exception) {
        }
        return name
    }

    private fun scrollToBottom() {
        if (adapter.itemCount == 0) return
        list.post { list.scrollToPosition(adapter.itemCount - 1) }
    }

    private fun isNearBottom(): Boolean {
        val lm = list.layoutManager as? LinearLayoutManager ?: return true
        val last = lm.findLastVisibleItemPosition()
        return last >= adapter.itemCount - 2
    }

    private fun updateHeader() {
        txtPeer.text = if (NetLink.isConnected()) "与 ${NetLink.peerName()} 互传中" else "局域网互传"
        txtState.text = NetLink.state()
    }

    override fun onResume() {
        super.onResume()
        updateHeader()
        NetLink.addListener(this)
    }

    override fun onDestroy() {
        NetLink.removeListener(this)
        super.onDestroy()
    }

    override fun onState(text: String) {
        runOnUiThread {
            txtState.text = text
            txtPeer.text = if (NetLink.isConnected()) "与 ${NetLink.peerName()} 互传中" else "局域网互传"
        }
    }

    override fun onMessageAdded(msg: ChatMessage) {
        runOnUiThread {
            val near = isNearBottom()
            adapter.append(msg)
            if (near || msg.direction == com.offlineocr.net.MsgDirection.OUT) scrollToBottom()
        }
    }

    override fun onMessageChanged(msg: ChatMessage) {
        runOnUiThread { adapter.update(msg) }
    }
}
