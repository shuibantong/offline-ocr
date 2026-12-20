package com.offlineocr.net

import org.json.JSONArray
import java.io.File
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

/** 聊天记录本地持久化（chat.json），重启后可回看。序列化全部在后台线程完成。 */
class ChatStore(private val file: File) {

    private val io = Executors.newSingleThreadScheduledExecutor { r ->
        Thread(r, "chat-store").apply { isDaemon = true }
    }

    @Volatile
    private var dirty = false

    @Volatile
    private var pending: List<ChatMessage>? = null

    init {
        io.scheduleWithFixedDelay({ flush() }, 2, 2, TimeUnit.SECONDS)
    }

    fun load(): List<ChatMessage> {
        if (!file.exists()) return emptyList()
        return try {
            val arr = JSONArray(file.readText(Charsets.UTF_8))
            val list = ArrayList<ChatMessage>(arr.length())
            for (i in 0 until arr.length()) list.add(ChatMessage.fromJson(arr.getJSONObject(i)))
            list
        } catch (_: Exception) {
            emptyList()
        }
    }

    /** 只做一次浅拷贝，JSON 序列化留给后台线程，保证发送消息时主线程零阻塞。 */
    fun markDirty(messages: List<ChatMessage>) {
        pending = ArrayList(messages)
        dirty = true
    }

    fun flush() {
        if (!dirty) return
        val list = pending ?: return
        dirty = false
        try {
            val arr = JSONArray()
            for (m in list) arr.put(m.toJson())
            val json = arr.toString()
            val tmp = File(file.parentFile, file.name + ".tmp")
            tmp.writeText(json, Charsets.UTF_8)
            if (file.exists()) file.delete()
            if (!tmp.renameTo(file)) {
                file.writeText(json, Charsets.UTF_8)
                tmp.delete()
            }
        } catch (_: Exception) {
        }
    }

    fun flushBlocking() {
        flush()
        io.shutdown()
        try {
            io.awaitTermination(2, TimeUnit.SECONDS)
        } catch (_: Exception) {
        }
    }
}
