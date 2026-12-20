using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using PdfiumViewer;

namespace OfflineOcr.Core.Pdf
{
    /// <summary>本地 PDFium 逐页渲染（不使用任何 Windows 10 专有 PDF API）。</summary>
    internal static class PdfPageRenderer
    {
        /// <summary>渲染指定页，长边缩放到 targetLongSide 像素。</summary>
        public static Bitmap Render(PdfDocument doc, int pageIndex, int targetLongSide)
        {
            var size = doc.PageSizes[pageIndex];
            float maxSide = Math.Max(size.Width, size.Height);
            if (maxSide <= 0) maxSide = 842f;
            float scale = targetLongSide / maxSide;
            int w = Math.Max(1, (int)Math.Round(size.Width * scale));
            int h = Math.Max(1, (int)Math.Round(size.Height * scale));
            float dpiX = w / (size.Width / 72f);
            float dpiY = h / (size.Height / 72f);
            using (var img = doc.Render(pageIndex, w, h, dpiX, dpiY, false))
            {
                var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.White);
                    g.DrawImage(img, new Rectangle(0, 0, w, h));
                }
                return bmp;
            }
        }

        public static PdfDocument Load(string path)
        {
            return PdfDocument.Load(path);
        }
    }
}
