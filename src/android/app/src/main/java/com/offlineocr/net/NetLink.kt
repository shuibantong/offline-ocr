package com.offlineocr.net

import android.content.Context
import android.net.Uri
import android.os.Build
import com.offlineocr.core.AppPaths
import org.json.JSONObject
import java.io.File
import java.io.FileInputStream
import java.io.FileOutputStream
import java.net.InetSocketAddress
import java.net.Socket
import java.util.UUID
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.TimeUnit

/**
 * 进程级转输会话：连接、心跳、断线重连、消息队列都在这里，与 Activity 生命周期解耦。
 * 协议与 PC 端 Transfer/Protocol.cs 完全一致。
 */
object NetLink {

    interface Listener {
        fun onState(text: String) {}
        fun onMessageAdded(msg: ChatMessage) {}
        fun onMessageChanged(msg: ChatMessage) {}
    }

    const val DEFAULT_PORT = 47821
    private const val CHUNK = 64 * 1024

    private val listeners = CopyOnWriteArrayList<Listener>()
    private val msgLock = Any()
    private val messages = ArrayList<ChatMessage>()
    private val seenIds = HashSet<String>()
    private val incoming = HashMap<String, FileOutputStream>()
    private val incomingMsg = HashMap<String, ChatMessage>()
    private val sendingTransfers = HashSet<String>()

    private var store: ChatStore? = null
    private var sock: FramedSocket? = null
    private var host = ""
    private var port = DEFAULT_PORT
    private var token = ""
    private var peer = ""

    @Volatile
    private var started = false

    @Volatile
    private var stateText = "未配对"

    private var timer: ScheduledExecutorService? = null
    private var connectThread: Thread? = null
    private val io = Executors.newCachedThreadPool { r -> Thread(r, "link-io").apply { isDaemon = true } }

    fun addListener(l: Listener) {
        if (!listeners.contains(l)) listeners.add(l)
    }

    fun removeListener(l: Listener) {
        listeners.remove(l)
    }

    fun state(): String = stateText

    fun peerName(): String = peer

    fun isConnected(): Boolean {
        val s = sock
        return s != null && s.isConnected
    }

    fun snapshot(): List<ChatMessage> = synchronized(msgLock) { ArrayList(messages) }

    @Synchronized
    fun init(ctx: Context) {
        if (store != null) return
        val st = ChatStore(AppPaths.chatFile)
        store = st
        val loaded = st.load()
        synchronized(msgLock) {
            messages.clear()
            messages.addAll(loaded)
            for (m in messages) {
                if (m.status == MsgStatus.SENDING) {
                    // 上次退出时未完成：接收类文件若已落盘则视为完成，其余标记失败待重发
                    if (m.direction == MsgDirection.IN && m.kind == MsgKind.FILE &&
                        m.localPath.isNotEmpty() && File(m.localPath).exists()
                    ) {
                        m.status = MsgStatus.RECEIVED
                        m.progress = 1f
                        m.fileSize = File(m.localPath).length()
                        m.speedText = Fmt.size(m.fileSize)
                    } else {
                        m.status = MsgStatus.FAILED
                    }
                }
                seenIds.add(m.id)
            }
        }
        val sp = ctx.getSharedPreferences("pair", Context.MODE_PRIVATE)
        host = sp.getString("host", "") ?: ""
        port = sp.getInt("port", DEFAULT_PORT)
        token = sp.getString("token", "") ?: ""
        peer = sp.getString("peer", "") ?: ""
        if (host.isNotEmpty() && token.isNotEmpty()) start()
    }

    /** 扫码配对后调用：保存配对信息并（重新）建立连接。 */
    @Synchronized
    fun configure(ctx: Context, newHost: String, newPort: Int, newToken: String, peerName: String) {
        host = newHost
        port = newPort
        token = newToken
        peer = peerName.ifEmpty { "PC" }
        ctx.getSharedPreferences("pair", Context.MODE_PRIVATE).edit()
            .putString("host", host)
            .putInt("port", port)
            .putString("token", token)
            .putString("peer", peer)
            .apply()
        dropSocket("重新配对")
        started = false
        start()
    }

    @Synchronized
    fun start() {
        if (started) return
        if (host.isEmpty() || token.isEmpty()) {
            setState("未配对：请用 PC 端互传窗口的二维码扫码配对")
            return
        }
        started = true
        val sch = Executors.newSingleThreadScheduledExecutor { r ->
            Thread(r, "link-timer").apply { isDaemon = true }
        }
        timer = sch
        sch.scheduleWithFixedDelay({ heartbeat() }, 15, 15, TimeUnit.SECONDS)
        sch.scheduleWithFixedDelay({ watchdog() }, 5, 5, TimeUnit.SECONDS)
        val t = Thread({ connectLoop() }, "link-connect").apply { isDaemon = true }
        connectThread = t
        t.start()
    }

    @Synchronized
    fun stop() {
        started = false
        timer?.shutdownNow()
        timer = null
        dropSocket("已停止")
    }

    private fun dropSocket(reason: String) {
        val s = sock
        sock = null
        try {
            s?.close(reason)
        } catch (_: Exception) {
        }
    }

    private fun connectLoop() {
        var delay = 1000L
        while (started && host.isNotEmpty()) {
            val cur = sock
            if (cur != null && cur.isConnected) {
                Thread.sleep(400)
                continue
            }
            setState("正在连接 $host:$port …")
            try {
                val raw = Socket()
                raw.tcpNoDelay = true
                raw.connect(InetSocketAddress(host, port), 5000)
                val fs = FramedSocket(raw)
                fs.onFrame = { f -> processingFrame(fs, f) }
                fs.onClosed = { reason -> onClosed(fs, reason) }
                sock = fs
                fs.sendJson(
                    FrameType.HELLO,
                    JSONObject().put("role", "android").put("name", deviceName())
                        .put("token", token).put("v", 1).toString()
                )
                setState("已连接（待验证配对令牌）")
                delay = 1000L
                while (started && sock === fs && fs.isConnected) Thread.sleep(300)
            } catch (e: Exception) {
                setState("连接失败：${e.message}，${delay / 1000} 秒后自动重试")
                try {
                    Thread.sleep(delay)
                } catch (_: InterruptedException) {
                    break
                }
                delay = minOf(delay * 2, 15000L)
            }
        }
    }

    private fun onClosed(fs: FramedSocket, reason: String) {
        if (sock === fs) sock = null
        setState("已断开：$reason · 正在自动重连")
    }

    private fun heartbeat() {
        val s = sock ?: return
        if (!s.isConnected) return
        try {
            s.sendJson(FrameType.PING, JSONObject().put("t", System.currentTimeMillis()).toString())
        } catch (_: Exception) {
        }
    }

    private fun watchdog() {
        val s = sock ?: return
        if (!s.isConnected) return
        if (System.currentTimeMillis() - s.lastInboundAt > 60_000) {
            setState("超过 60 秒无入帧，判定断链")
            dropSocket("心跳超时")
        }
    }

    private fun processingFrame(fs: FramedSocket, f: Frame) {
        when (f.type) {
            FrameType.PING -> fs.sendJson(FrameType.PONG, "{}")
            FrameType.PONG -> Unit
            FrameType.HELLO -> {
                val jo = JSONObject(String(f.payload ?: ByteArray(0), Charsets.UTF_8))
                val peerToken = jo.optString("token", "")
                if (!peerToken.equals(token, ignoreCase = true)) {
                    fs.sendJson(
                        FrameType.HELLO_ACK,
                        JSONObject().put("ok", false).put("reason", "配对令牌不匹配").toString()
                    )
                    fs.close("配对令牌不匹配")
                    return
                }
                peer = jo.optString("name", "PC")
                fs.sendJson(
                    FrameType.HELLO_ACK,
                    JSONObject().put("ok", true).put("name", deviceName()).toString()
                )
                setState("已连接：$peer")
                flushPending()
            }
            FrameType.HELLO_ACK -> {
                val jo = JSONObject(String(f.payload ?: ByteArray(0), Charsets.UTF_8))
                if (jo.has("ok") && !jo.optBoolean("ok")) {
                    setState("配对失败：" + jo.optString("reason"))
                    return
                }
                setState("已连接：$peer")
                flushPending()
            }
            FrameType.TEXT -> {
                val jo = JSONObject(String(f.payload ?: ByteArray(0), Charsets.UTF_8))
                val id = jo.optString("id")
                if (seenIds.contains(id)) {
                    fs.sendJson(FrameType.ACK, JSONObject().put("id", id).toString())
                    return
                }
                seenIds.add(id)
                val m = ChatMessage()
                m.id = id
                m.kind = MsgKind.TEXT
                m.direction = MsgDirection.IN
                m.text = jo.optString("text", "")
                m.status = MsgStatus.RECEIVED
                m.time = System.currentTimeMillis()
                addMessage(m)
                fs.sendJson(FrameType.ACK, JSONObject().put("id", id).toString())
            }
            FrameType.FILE_BEGIN -> {
                val jo = JSONObject(String(f.payload ?: ByteArray(0), Charsets.UTF_8))
                val id = jo.optString("id")
                val tid = jo.optString("tid")
                val name = sanitize(jo.optString("name", "文件"))
                val size = jo.optLong("size", 0)
                if (seenIds.contains(id)) return
                val path = uniqueFile(AppPaths.receiveDir, name)
                val fos = FileOutputStream(path)
                incoming[tid] = fos
                val m = ChatMessage()
                m.id = id
                m.kind = MsgKind.FILE
                m.direction = MsgDirection.IN
                m.fileName = path.name
                m.fileSize = size
                m.localPath = path.absolutePath
                m.status = MsgStatus.SENDING
                m.transferId = tid
                m.speedText = "接收中…"
                incomingMsg[tid] = m
                seenIds.add(id)
                addMessage(m)
            }
            FrameType.FILE_CHUNK -> {
                val payload = f.payload ?: return
                if (payload.size < 17) return
                val tid = String(payload, 0, 16, Charsets.US_ASCII).trim('\u0000')
                val fos = incoming[tid] ?: return
                val n = payload.size - 16
                try {
                    fos.write(payload, 16, n)
                } catch (_: Exception) {
                    return
                }
                val m = incomingMsg[tid] ?: return
                m.progress = if (m.fileSize > 0) minOf(0.99f, fos.channel.size().toFloat() / m.fileSize) else 0.5f
                m.speedText = Fmt.size(fos.channel.size()) + " / " + Fmt.size(m.fileSize)
                notifyChanged(m)
            }
            FrameType.FILE_END -> {
                val jo = JSONObject(String(f.payload ?: ByteArray(0), Charsets.UTF_8))
                val tid = jo.optString("tid")
                val fos = incoming.remove(tid)
                val m = incomingMsg.remove(tid)
                if (fos != null) {
                    val len = try {
                        fos.flush()
                        fos.channel.size()
                    } catch (_: Exception) {
                        0L
                    }
                    try {
                        fos.close()
                    } catch (_: Exception) {
                    }
                    if (m != null) {
                        m.progress = 1f
                        m.status = MsgStatus.RECEIVED
                        m.fileSize = len
                        m.speedText = Fmt.size(len)
                        notifyChanged(m)
                        save()
                    }
                }
                fs.sendJson(FrameType.ACK, JSONObject().put("id", m?.id ?: "").toString())
            }
            FrameType.ACK -> {
                val jo = JSONObject(String(f.payload ?: ByteArray(0), Charsets.UTF_8))
                val id = jo.optString("id")
                val m = findMessage(id) ?: return
                if (m.direction == MsgDirection.OUT && m.status == MsgStatus.SENDING) {
                    m.status = MsgStatus.SENT
                    if (m.kind == MsgKind.FILE) m.speedText = Fmt.size(m.fileSize)
                    notifyChanged(m)
                    save()
                }
            }
            FrameType.CANCEL -> {
                val jo = JSONObject(String(f.payload ?: ByteArray(0), Charsets.UTF_8))
                val tid = jo.optString("tid")
                val fos = incoming.remove(tid) ?: return
                val m = incomingMsg.remove(tid)
                val path = m?.localPath
                try {
                    fos.close()
                } catch (_: Exception) {
                }
                if (path != null) try {
                    File(path).delete()
                } catch (_: Exception) {
                }
            }
            FrameType.BYE -> fs.close("对端关闭")
        }
    }

    // ---------------- 发送 ----------------

    fun sendText(text: String): ChatMessage {
        val m = ChatMessage()
        m.kind = MsgKind.TEXT
        m.direction = MsgDirection.OUT
        m.text = text
        m.status = MsgStatus.SENDING
        m.time = System.currentTimeMillis()
        addMessage(m)
        val s = sock
        if (s != null && s.isConnected) {
            sendTextFrame(s, m)
        } else {
            setState("未连接，消息已排队，连上后自动续发")
        }
        return m
    }

    private fun sendTextFrame(s: FramedSocket, m: ChatMessage) {
        s.sendJson(
            FrameType.TEXT,
            JSONObject().put("id", m.id).put("text", m.text).put("t", m.time).toString()
        )
    }

    /** 从系统选择器返回的 Uri 发送文件：先复制到私有目录（后台线程），再分块发送。 */
    fun sendFileFromUri(ctx: Context, uri: Uri, displayName: String): ChatMessage {
        val m = ChatMessage()
        m.kind = MsgKind.FILE
        m.direction = MsgDirection.OUT
        m.fileName = sanitize(displayName)
        m.status = MsgStatus.SENDING
        m.transferId = uuid16()
        m.speedText = "准备发送…"
        addMessage(m)
        io.execute {
            try {
                val dir = File(AppPaths.root, "outbox").apply { mkdirs() }
                val local = File(dir, m.transferId + "_" + m.fileName)
                ctx.contentResolver.openInputStream(uri)?.use { input ->
                    local.outputStream().use { out -> input.copyTo(out, CHUNK) }
                } ?: throw IllegalStateException("无法读取所选文件")
                m.localPath = local.absolutePath
                m.fileSize = local.length()
                m.speedText = Fmt.size(m.fileSize)
                notifyChanged(m)
                sendFileWorker(m, local)
            } catch (e: Exception) {
                m.status = MsgStatus.FAILED
                m.speedText = "发送失败：${e.message}"
                notifyChanged(m)
                save()
            }
        }
        return m
    }

    fun sendFilePath(path: String): ChatMessage? {
        val f = File(path)
        if (!f.exists()) return null
        val m = ChatMessage()
        m.kind = MsgKind.FILE
        m.direction = MsgDirection.OUT
        m.fileName = f.name
        m.fileSize = f.length()
        m.localPath = f.absolutePath
        m.status = MsgStatus.SENDING
        m.transferId = uuid16()
        m.speedText = Fmt.size(m.fileSize)
        addMessage(m)
        io.execute { sendFileWorker(m, f) }
        return m
    }

    private fun sendFileWorker(m: ChatMessage, file: File) {
        synchronized(msgLock) { sendingTransfers.add(m.transferId) }
        try {
            val s = waitForConnection(30_000)
            if (s == null) {
                m.status = MsgStatus.FAILED
                m.speedText = "未连接，待连上后自动续发"
                notifyChanged(m)
                save()
                return
            }
            s.sendJson(
                FrameType.FILE_BEGIN,
                JSONObject().put("id", m.id).put("tid", m.transferId)
                    .put("name", m.fileName).put("size", file.length()).toString()
            )
            val tidBytes = ByteArray(16)
            val tb = m.transferId.toByteArray(Charsets.US_ASCII)
            System.arraycopy(tb, 0, tidBytes, 0, minOf(16, tb.size))

            var sent = 0L
            var lastReport = 0L
            val t0 = System.currentTimeMillis()
            FileInputStream(file).use { fis ->
                val buf = ByteArray(CHUNK)
                while (true) {
                    if (m.status == MsgStatus.CANCELED) {
                        s.sendJson(FrameType.CANCEL, JSONObject().put("tid", m.transferId).toString())
                        break
                    }
                    val n = fis.read(buf)
                    if (n <= 0) break
                    val payload = ByteArray(16 + n)
                    System.arraycopy(tidBytes, 0, payload, 0, 16)
                    System.arraycopy(buf, 0, payload, 16, n)
                    s.sendBlocking(FrameType.FILE_CHUNK, payload)
                    sent += n
                    val now = System.currentTimeMillis()
                    if (now - lastReport > 120) {
                        lastReport = now
                        val total = maxOf(1L, file.length())
                        m.progress = sent.toFloat() / total
                        val secs = maxOf(0.001, (now - t0) / 1000.0)
                        val speed = (sent / secs).toLong()
                        m.speedText = String.format(
                            "%d%% · %s/s · %s/%s",
                            (m.progress * 100).toInt(), Fmt.size(speed), Fmt.size(sent), Fmt.size(file.length())
                        )
                        notifyChanged(m)
                    }
                }
            }
            if (m.status != MsgStatus.CANCELED) {
                s.sendJson(
                    FrameType.FILE_END,
                    JSONObject().put("id", m.id).put("tid", m.transferId).toString()
                )
                m.progress = 1f
                m.speedText = "等待对端确认…"
                notifyChanged(m)
                for (i in 0 until 100) {
                    if (m.status != MsgStatus.SENDING) break
                    Thread.sleep(100)
                }
                if (m.status == MsgStatus.SENDING) {
                    m.status = MsgStatus.SENT
                    m.speedText = Fmt.size(file.length())
                    notifyChanged(m)
                    save()
                }
            }
        } catch (e: Exception) {
            m.status = MsgStatus.FAILED
            m.speedText = "发送中断：${e.message}"
            notifyChanged(m)
            save()
        } finally {
            synchronized(msgLock) { sendingTransfers.remove(m.transferId) }
        }
    }

    fun cancelFile(m: ChatMessage) {
        if (m.kind != MsgKind.FILE) return
        m.status = MsgStatus.CANCELED
        m.speedText = "已取消"
        notifyChanged(m)
        val s = sock
        if (s != null && s.isConnected) {
            s.sendJson(FrameType.CANCEL, JSONObject().put("tid", m.transferId).toString())
        }
        save()
    }

    /** 重发失败消息（未确认的文本/文件）。 */
    fun retry(m: ChatMessage) {
        if (m.direction != MsgDirection.OUT) return
        if (m.kind == MsgKind.TEXT) {
            m.status = MsgStatus.SENDING
            notifyChanged(m)
            val s = sock
            if (s != null && s.isConnected) sendTextFrame(s, m) else setState("未连接，消息已排队")
            save()
        } else {
            val path = m.localPath
            if (path.isEmpty() || !File(path).exists()) {
                m.speedText = "源文件已不存在"
                m.status = MsgStatus.FAILED
                notifyChanged(m)
                return
            }
            m.transferId = uuid16()
            m.status = MsgStatus.SENDING
            m.progress = 0f
            notifyChanged(m)
            io.execute { sendFileWorker(m, File(path)) }
        }
    }

    private fun waitForConnection(timeoutMs: Long): FramedSocket? {
        val t0 = System.currentTimeMillis()
        while (System.currentTimeMillis() - t0 < timeoutMs) {
            val s = sock
            if (s != null && s.isConnected) return s
            try {
                Thread.sleep(200)
            } catch (_: InterruptedException) {
                return null
            }
        }
        val s = sock
        return if (s != null && s.isConnected) s else null
    }

    /** 连接建立后按顺序续发所有未确认消息。 */
    private fun flushPending() {
        val s = sock ?: return
        if (!s.isConnected) return
        val pending = synchronized(msgLock) {
            messages.filter {
                it.direction == MsgDirection.OUT && (it.status == MsgStatus.SENDING || it.status == MsgStatus.FAILED)
            }
        }
        io.execute {
            for (m in pending) {
                if (!s.isConnected) break
                if (m.kind == MsgKind.TEXT) {
                    m.status = MsgStatus.SENDING
                    notifyChanged(m)
                    sendTextFrame(s, m)
                } else {
                    val p = m.localPath
                    if (p.isEmpty() || !File(p).exists()) continue
                    val busy = synchronized(msgLock) { sendingTransfers.contains(m.transferId) }
                    if (busy) continue
                    m.status = MsgStatus.SENDING
                    m.progress = 0f
                    notifyChanged(m)
                    sendFileWorker(m, File(p))
                }
            }
            save()
        }
    }

    // ---------------- 消息表 ----------------

    private fun addMessage(m: ChatMessage) {
        synchronized(msgLock) {
            messages.add(m)
            if (messages.size > 2000) messages.removeAt(0)
            seenIds.add(m.id)
        }
        save()
        for (l in listeners) {
            try {
                l.onMessageAdded(m)
            } catch (_: Exception) {
            }
        }
    }

    fun findMessage(id: String): ChatMessage? = synchronized(msgLock) { messages.firstOrNull { it.id == id } }

    private fun notifyChanged(m: ChatMessage) {
        for (l in listeners) {
            try {
                l.onMessageChanged(m)
            } catch (_: Exception) {
            }
        }
    }

    private fun save() {
        val st = store ?: return
        st.markDirty(snapshot())
    }

    fun saveNow() {
        save()
        store?.flush()
    }

    private fun setState(text: String) {
        if (stateText == text) return
        stateText = text
        for (l in listeners) {
            try {
                l.onState(text)
            } catch (_: Exception) {
            }
        }
    }

    private fun deviceName(): String {
        val model = Build.MODEL ?: "Android"
        return model.ifEmpty { "Android" }
    }

    private fun sanitize(name: String): String {
        var n = name.ifEmpty { "文件" }
        for (c in charArrayOf('/', '\\', ':', '*', '?', '"', '<', '>', '|', '\n', '\r', '\u0000')) {
            n = n.replace(c, '_')
        }
        return n.take(120)
    }

    private fun uniqueFile(dir: File, name: String): File {
        dir.mkdirs()
        var f = File(dir, name)
        if (!f.exists()) return f
        val base = name.substringBeforeLast('.', name)
        val ext = if (name.contains('.')) "." + name.substringAfterLast('.') else ""
        var i = 1
        while (i < 1000) {
            f = File(dir, "$base($i)$ext")
            if (!f.exists()) return f
            i++
        }
        return f
    }

    fun uuid16(): String = UUID.randomUUID().toString().replace("-", "").substring(0, 16)
}
