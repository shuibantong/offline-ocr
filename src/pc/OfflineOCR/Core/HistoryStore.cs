using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using OfflineOcr.Core.Model;

namespace OfflineOcr.Core
{
    /// <summary>一条识别历史：全文 + 来源 + 页数/字数，落盘在本机数据目录。</summary>
    internal sealed class HistoryItem
    {
        public string Id = "";
        public string Title = "";
        public string Source = "";
        public long Time;
        public int Pages;
        public int Chars;
        public string Text = "";
        public string DocxPath = "";

        [JsonIgnore]
        public DateTime TimeLocal
        {
            get { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(Time).ToLocalTime(); }
        }
    }

    /// <summary>识别历史存储：%LOCALAPPDATA%\离线OCR\history.json，最多保留 50 条，新的在前。</summary>
    internal static class HistoryStore
    {
        public const int Limit = 50;

        private static readonly object Gate = new object();

        private static string FilePath
        {
            get { return Path.Combine(AppPaths.DataDir, "history.json"); }
        }

        public static List<HistoryItem> List()
        {
            lock (Gate) return Read();
        }

        public static HistoryItem Add(OcrDocument doc, string source, string docxPath)
        {
            if (doc == null || doc.Pages.Count == 0) return null;
            string text = doc.AllText();
            if (string.IsNullOrWhiteSpace(text)) return null;
            var item = new HistoryItem
            {
                Id = DateTime.Now.Ticks.ToString(),
                Title = string.IsNullOrWhiteSpace(doc.Title) ? "识别结果" : doc.Title,
                Source = source ?? "",
                Time = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds,
                Pages = doc.Pages.Count,
                Chars = text.Length,
                Text = text,
                DocxPath = docxPath ?? ""
            };
            lock (Gate)
            {
                var items = Read();
                items.Insert(0, item);
                while (items.Count > Limit) items.RemoveAt(items.Count - 1);
                Write(items);
            }
            return item;
        }

        public static bool Delete(string id)
        {
            lock (Gate)
            {
                var items = Read();
                int removed = items.RemoveAll(x => x.Id == id);
                if (removed == 0) return false;
                Write(items);
                return true;
            }
        }

        public static void Clear()
        {
            lock (Gate) Write(new List<HistoryItem>());
        }

        private static List<HistoryItem> Read()
        {
            try
            {
                string path = FilePath;
                if (!File.Exists(path)) return new List<HistoryItem>();
                var list = JsonConvert.DeserializeObject<List<HistoryItem>>(File.ReadAllText(path, Encoding.UTF8));
                return list ?? new List<HistoryItem>();
            }
            catch (Exception)
            {
                return new List<HistoryItem>();
            }
        }

        private static void Write(List<HistoryItem> items)
        {
            try
            {
                File.WriteAllText(FilePath, JsonConvert.SerializeObject(items, Formatting.None), Encoding.UTF8);
            }
            catch (Exception)
            {
            }
        }
    }
}
