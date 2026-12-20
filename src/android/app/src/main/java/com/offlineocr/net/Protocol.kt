package com.offlineocr.net

import java.io.EOFException
import java.io.InputStream
import java.io.OutputStream
import java.net.Socket
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.atomic.AtomicBoolean

/** 帧类型，必须与 PC 端 Transfer/Protocol.cs 完全一致。 */
enum class FrameType(val code: Int) {
    HELLO(1),
    HELLO_ACK(2),
    PING(3),
    PONG(4),
    TEXT(5),
    FILE_BEGIN(6),
    FILE_CHUNK(7),
    FILE_END(8),
    ACK(9),
    BYE(10),
    CANCEL(11);

    companion object {
        fun of(code: Int): FrameType? = values().firstOrNull { it.code == code }
    }
}

class Frame(val type: FrameType, val payload: ByteArray?)

/**
 * 分帧 TCP 通道：帧 = [4字节大端长度][1字节类型][负载]。
 * 写出统一走单一写线程（写帧串行化），保证帧头/负载不会被并发写打断。
 */
class FramedSocket(private val socket: Socket) {

    private val out: OutputStream = socket.getOutputStream()
    private val input: InputStream = socket.getInputStream()
    private val outbox = LinkedBlockingQueue<Frame>()
    private val closed = AtomicBoolean(false)
    private val writeLock = Any()

    @Volatile
    var lastInboundAt: Long = System.currentTimeMillis()
        private set

    @Volatile
    var onFrame: ((Frame) -> Unit)? = null

    @Volatile
    var onClosed: ((String) -> Unit)? = null

    val isConnected: Boolean
        get() = !closed.get() && socket.isConnected && !socket.isClosed

    private val writerThread = Thread({ writeLoop() }, "link-writer").apply {
        isDaemon = true
        start()
    }

    private val readerThread = Thread({ readLoop() }, "link-reader").apply {
        isDaemon = true
        start()
    }

    fun send(type: FrameType, payload: ByteArray?) {
        if (closed.get()) return
        outbox.offer(Frame(type, payload))
    }

    fun sendJson(type: FrameType, json: String) {
        send(type, json.toByteArray(Charsets.UTF_8))
    }

    /**
     * 带背压的发送：文件分块时若写队列积压过多则等待，
     * 避免大文件把内存吃满，同时让文本/心跳帧及时穿插。
     */
    fun sendBlocking(type: FrameType, payload: ByteArray?, maxQueued: Int = 128) {
        if (closed.get()) return
        while (outbox.size > maxQueued && !closed.get()) {
            try {
                Thread.sleep(2)
            } catch (_: InterruptedException) {
                return
            }
        }
        send(type, payload)
    }

    private fun writeLoop() {
        try {
            while (!closed.get()) {
                val f = outbox.take()
                val payload = f.payload
                val len = 1 + (payload?.size ?: 0)
                val head = ByteArray(5)
                head[0] = (len ushr 24).toByte()
                head[1] = (len ushr 16).toByte()
                head[2] = (len ushr 8).toByte()
                head[3] = len.toByte()
                head[4] = f.type.code.toByte()
                synchronized(writeLock) {
                    out.write(head)
                    if (payload != null && payload.isNotEmpty()) out.write(payload)
                    out.flush()
                }
            }
        } catch (e: Exception) {
            close("写通道结束：${e.message}")
        }
    }

    private fun readLoop() {
        val head = ByteArray(5)
        try {
            while (!closed.get()) {
                if (!readExact(head, 5)) break
                val len = ((head[0].toInt() and 0xFF) shl 24) or
                    ((head[1].toInt() and 0xFF) shl 16) or
                    ((head[2].toInt() and 0xFF) shl 8) or
                    (head[3].toInt() and 0xFF)
                if (len < 1 || len > 64 * 1024 * 1024) break
                val payload = ByteArray(len - 1)
                if (len > 1 && !readExact(payload, len - 1)) break
                lastInboundAt = System.currentTimeMillis()
                val t = FrameType.of(head[4].toInt() and 0xFF) ?: continue
                try {
                    onFrame?.invoke(Frame(t, payload))
                } catch (_: Exception) {
                }
            }
        } catch (e: Exception) {
            if (!closed.get()) close("读通道结束：${e.message}")
            return
        }
        if (!closed.get()) close("连接已断开")
    }

    private fun readExact(buf: ByteArray, count: Int): Boolean {
        var off = 0
        while (off < count) {
            val n = input.read(buf, off, count - off)
            if (n <= 0) throw EOFException()
            off += n
        }
        return true
    }

    fun close(reason: String = "主动断开") {
        if (!closed.compareAndSet(false, true)) return
        outbox.offer(Frame(FrameType.BYE, null))
        try {
            socket.close()
        } catch (_: Exception) {
        }
        try {
            onClosed?.invoke(reason)
        } catch (_: Exception) {
        }
    }
}
