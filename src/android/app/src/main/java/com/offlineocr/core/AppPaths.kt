package com.offlineocr.core

import android.content.Context
import java.io.File

/** 全部数据都保存在应用私有目录，运行期不访问网络存储。 */
object AppPaths {
    lateinit var root: File
        private set

    val modelDir: File get() = File(root, "models")
    val modelCache: File get() = File(root, "modelcache")
    val receiveDir: File get() = File(root, "received")
    val exportDir: File get() = File(root, "exports")
    val shotDir: File get() = File(root, "shots")
    val chatFile: File get() = File(root, "chat.json")

    fun init(ctx: Context) {
        if (::root.isInitialized) return
        root = ctx.filesDir
        for (d in listOf(modelDir, modelCache, receiveDir, exportDir, shotDir)) d.mkdirs()
    }
}
