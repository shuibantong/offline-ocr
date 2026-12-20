package com.offlineocr.core

import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/** 一条识别历史（全文 + 导出文件位置），全部保存在应用私有目录。 */
class HistoryItem {
    var id: String = ""
    var title: String = ""
    var time: Long = 0L
    var pages: Int = 0
    var chars: Int = 0
    var source: String = ""
    var text: String = ""
    var docxPath: String = ""

    fun toJson(): JSONObject = JSONObject().apply {
        put("id", id)
        put("title", title)
        put("time", time)
        put("pages", pages)
        put("chars", chars)
        put("source", source)
        put("text", text)
        put("docx", docxPath)
    }

    companion object {
        fun fromJson(o: JSONObject): HistoryItem = HistoryItem().apply {
            id = o.optString("id")
            title = o.optString("title")
            time = o.optLong("time")
            pages = o.optInt("pages")
            chars = o.optInt("chars")
            source = o.optString("source")
            text = o.optString("text")
            docxPath = o.optString("docx")
        }
    }
}

/** 识别历史：files/history.json，最多保留 [LIMIT] 条，新的在前。 */
object HistoryStore {

    const val LIMIT = 50

    private val lock = Any()
    private val file: File get() = File(AppPaths.root, "history.json")

    fun list(): List<HistoryItem> = synchronized(lock) { read() }

    fun get(id: String): HistoryItem? = synchronized(lock) {
        read().firstOrNull { it.id == id }
    }

    /** 识别完成后写入一条历史；返回写入的条目。 */
    fun addFromDoc(doc: OcrDocument, source: String, docxPath: String?): HistoryItem? {
        val text = doc.allText()
        if (text.isBlank()) return null
        val item = HistoryItem().apply {
            id = System.currentTimeMillis().toString() + "_" + (1000..9999).random()
            title = doc.title.ifBlank { "识别结果" }
            time = System.currentTimeMillis()
            pages = doc.pages.size
            chars = text.length
            this.source = source
            this.text = text
            this.docxPath = docxPath.orEmpty()
        }
        synchronized(lock) {
            val items = read()
            items.add(0, item)
            while (items.size > LIMIT) items.removeAt(items.size - 1)
            write(items)
        }
        return item
    }

    fun delete(id: String): Boolean = synchronized(lock) {
        val items = read()
        val n = items.size
        items.removeAll { it.id == id }
        if (items.size == n) return false
        write(items)
        true
    }

    fun clear() = synchronized(lock) { write(ArrayList()) }

    private fun read(): ArrayList<HistoryItem> {
        val out = ArrayList<HistoryItem>()
        try {
            if (!file.exists()) return out
            val arr = JSONObject(file.readText(Charsets.UTF_8)).optJSONArray("items") ?: return out
            for (i in 0 until arr.length()) {
                val o = arr.optJSONObject(i) ?: continue
                out.add(HistoryItem.fromJson(o))
            }
        } catch (_: Exception) {
        }
        return out
    }

    private fun write(items: List<HistoryItem>) {
        try {
            val arr = JSONArray()
            for (it in items) arr.put(it.toJson())
            val root = JSONObject().put("items", arr)
            file.writeText(root.toString(), Charsets.UTF_8)
        } catch (_: Exception) {
        }
    }
}
