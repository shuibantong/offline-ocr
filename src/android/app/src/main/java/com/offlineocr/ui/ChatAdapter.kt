package com.offlineocr.ui

import android.annotation.SuppressLint
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.widget.EditText
import android.widget.ProgressBar
import android.widget.TextView
import androidx.recyclerview.widget.RecyclerView
import com.offlineocr.R
import com.offlineocr.net.ChatMessage
import com.offlineocr.net.Fmt
import com.offlineocr.net.MsgDirection
import com.offlineocr.net.MsgKind
import com.offlineocr.net.MsgStatus
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/** 聊天气泡适配器：左右气泡、时间、状态、文件进度，点击文件气泡打开文件。 */
class ChatAdapter(
    private val onFileClick: (ChatMessage) -> Unit,
    private val onRetryClick: (ChatMessage) -> Unit
) : RecyclerView.Adapter<ChatAdapter.VH>() {

    private val items = ArrayList<ChatMessage>()
    private var bubbleMax = 520
    private val dt = SimpleDateFormat("HH:mm", Locale.CHINA)

    override fun getItemCount(): Int = items.size

    override fun getItemViewType(position: Int): Int =
        if (items[position].direction == MsgDirection.OUT) TYPE_OUT else TYPE_IN

    @SuppressLint("NotifyDataSetChanged")
    fun setAll(list: List<ChatMessage>) {
        items.clear()
        items.addAll(list)
        notifyDataSetChanged()
    }

    fun append(m: ChatMessage) {
        items.add(m)
        notifyItemInserted(items.size - 1)
    }

    fun update(m: ChatMessage) {
        val idx = items.indexOfFirst { it.id == m.id }
        if (idx >= 0) notifyItemChanged(idx)
    }

    fun indexOf(id: String): Int = items.indexOfFirst { it.id == id }

    fun setBubbleMaxWidth(px: Int) {
        bubbleMax = px
    }

    override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): VH {
        val layout = if (viewType == TYPE_OUT) R.layout.item_msg_out else R.layout.item_msg_in
        val v = LayoutInflater.from(parent.context).inflate(layout, parent, false)
        return VH(v)
    }

    @SuppressLint("SetTextI18n")
    override fun onBindViewHolder(holder: VH, position: Int) {
        val m = items[position]
        val bubble = holder.bubble
        bubble.layoutParams.width = ViewGroup.LayoutParams.WRAP_CONTENT

        if (m.kind == MsgKind.TEXT) {
            holder.txtText.visibility = View.VISIBLE
            holder.txtText.maxWidth = bubbleMax - 40
            holder.txtText.text = m.text
            holder.txtFileName.visibility = View.GONE
            holder.txtFileDesc.visibility = View.GONE
            holder.progress.visibility = View.GONE
        } else {
            holder.txtText.visibility = View.GONE
            holder.txtFileName.visibility = View.VISIBLE
            holder.txtFileName.maxWidth = bubbleMax - 40
            holder.txtFileName.text = "📄 " + m.fileName
            holder.txtFileDesc.visibility = View.VISIBLE
            holder.txtFileDesc.text = m.speedText.ifEmpty { Fmt.size(m.fileSize) }
            val showBar = m.status == MsgStatus.SENDING && m.progress > 0f && m.progress < 1f
            holder.progress.visibility = if (showBar) View.VISIBLE else View.GONE
            holder.progress.progress = (m.progress * 100).toInt()
        }

        val time = dt.format(Date(m.time))
        holder.txtMeta.text = when {
            m.direction == MsgDirection.IN -> time
            m.status == MsgStatus.SENDING -> "$time · 发送中…"
            m.status == MsgStatus.SENT -> "$time · 已发送"
            m.status == MsgStatus.FAILED -> "$time · 发送失败，点击重发"
            m.status == MsgStatus.CANCELED -> "$time · 已取消"
            else -> time
        }

        bubble.setOnClickListener {
            if (m.kind == MsgKind.FILE) onFileClick(m)
            else if (m.status == MsgStatus.FAILED) onRetryClick(m)
        }
        holder.txtMeta.setOnClickListener {
            if (m.direction == MsgDirection.OUT && m.status == MsgStatus.FAILED) onRetryClick(m)
        }
    }

    class VH(v: View) : RecyclerView.ViewHolder(v) {
        val bubble: View = v.findViewById(R.id.bubble)
        val txtText: TextView = v.findViewById(R.id.txtText)
        val txtFileName: TextView = v.findViewById(R.id.txtFileName)
        val txtFileDesc: TextView = v.findViewById(R.id.txtFileDesc)
        val txtMeta: TextView = v.findViewById(R.id.txtMeta)
        val progress: ProgressBar = v.findViewById(R.id.progress)
    }

    companion object {
        private const val TYPE_OUT = 0
        private const val TYPE_IN = 1
    }
}
