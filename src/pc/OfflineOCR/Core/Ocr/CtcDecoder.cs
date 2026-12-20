using System;
using System.Collections.Generic;
using System.Text;

namespace OfflineOcr.Core.Ocr
{
    /// <summary>CTC 解码（PP-OCR 字典：0 为 blank，1..N 为字符）。</summary>
    internal sealed class CtcDecoder
    {
        private readonly string[] _chars;

        public CtcDecoder(string dictPath)
        {
            var lines = System.IO.File.ReadAllLines(dictPath, Encoding.UTF8);
            var list = new List<string>(lines.Length + 1);
            foreach (var l in lines)
            {
                // 字典最后一行若为空行，PaddleOCR 会保留（表示空格字符），这里同样保留但去掉行尾 \r
                list.Add(l.TrimEnd('\r'));
            }
            list.Add(" ");
            _chars = list.ToArray();
        }

        public int ClassCount { get { return _chars.Length + 1; } }

        /// <summary>pred: [T, C] 行优先。返回文本与平均置信度。</summary>
        public string Decode(float[] pred, int steps, int classes, out float confidence)
        {
            var sb = new StringBuilder();
            double sum = 0;
            int count = 0;
            int prev = -1;
            for (int t = 0; t < steps; t++)
            {
                int best = 0;
                float bestP = pred[t * classes];
                for (int c = 1; c < classes; c++)
                {
                    float p = pred[t * classes + c];
                    if (p > bestP) { bestP = p; best = c; }
                }
                if (best != 0 && best != prev)
                {
                    int idx = best - 1;
                    if (idx >= 0 && idx < _chars.Length) sb.Append(_chars[idx]);
                    sum += bestP;
                    count++;
                }
                prev = best;
            }
            confidence = count > 0 ? (float)(sum / count) : 0f;
            return sb.ToString();
        }
    }
}
