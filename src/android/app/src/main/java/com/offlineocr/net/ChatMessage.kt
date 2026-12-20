package com.offlineocr.net

import org.json.JSONObject
import java.util.UUID

enum class MsgKind { TEXT, FILE }
enum class MsgDirection { OUT, IN }
enum class MsgStatus { SENDING, SENT, FAILED, RECEIVED, CANCELED }

class ChatMessage {
    var id: String = UUID.randomUUID().toString().replace("-", "")
    var kind: MsgKind = MsgKind.TEXT
    var direction: MsgDirection = MsgDirection.OUT
    var text: String = ""
    var fileName: String = ""
    var fileSize: Long = 0
    var localPath: String = ""
    var time: Long = System.currentTimeMillis()
    var status: MsgStatus = MsgStatus.SENDING
    var transferId: String = ""

    /** 0~1 的文件传输进度。 */
    var progress: Float = 0f
    var speedText: String = ""

    val isProgressing: Boolean
        get() = kind == MsgKind.FILE && status == MsgStatus.SENDING

    fun toJson(): JSONObject = JSONObject().apply {
        put("id", id)
        put("kind", kind.name)
        put("dir", direction.name)
        put("text", text)
        put("name", fileName)
        put("size", fileSize)
        put("path", localPath)
        put("time", time)
        put("status", status.name)
        put("tid", transferId)
        put("progress", progress.toDouble())
        put("speed", speedText)
    }

    companion object {
        fun fromJson(o: JSONObject): ChatMessage = ChatMessage().apply {
            id = o.optString("id", id)
            kind = runCatching { MsgKind.valueOf(o.optString("kind", "TEXT")) }.getOrDefault(MsgKind.TEXT)
            direction = runCatching { MsgDirection.valueOf(o.optString("dir", "OUT")) }.getOrDefault(MsgDirection.OUT)
            text = o.optString("text", "")
            fileName = o.optString("name", "")
            fileSize = o.optLong("size", 0)
            localPath = o.optString("path", "")
            time = o.optLong("time", System.currentTimeMillis())
            status = runCatching { MsgStatus.valueOf(o.optString("status", "SENDING")) }.getOrDefault(MsgStatus.SENDING)
            transferId = o.optString("tid", "")
            progress = o.optDouble("progress", 0.0).toFloat()
            speedText = o.optString("speed", "")
        }
    }
}

object Fmt {
    fun size(bytes: Long): String = when {
        bytes < 1024 -> "$bytes B"
        bytes < 1024 * 1024 -> String.format("%.1f KB", bytes / 1024.0)
        bytes < 1024L * 1024 * 1024 -> String.format("%.2f MB", bytes / 1024.0 / 1024.0)
        else -> String.format("%.2f GB", bytes / 1024.0 / 1024.0 / 1024.0)
    }
}
