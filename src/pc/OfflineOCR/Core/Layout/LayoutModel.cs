using System;

namespace OfflineOcr.Core.Layout
{
    /// <summary>版面区域类别（与 PP-Structure CDLA 模型的 10 类一一对应）。</summary>
    internal enum RegionKind
    {
        Text = 0,
        Title = 1,
        Figure = 2,
        FigureCaption = 3,
        Table = 4,
        TableCaption = 5,
        Header = 6,
        Footer = 7,
        Reference = 8,
        Equation = 9
    }

    /// <summary>一个版面区域（类别 + 页面像素坐标 + 置信度 + 阅读顺序）。</summary>
    internal sealed class LayoutRegion
    {
        public RegionKind Kind;
        public RectF Box;
        public float Score;
        /// <summary>阅读理解序（0 起），由版面排序写入。</summary>
        public int Order = -1;
        /// <summary>是否由守卫规则改写而来（原始类别保留在 OriginKind）。</summary>
        public RegionKind OriginKind;
        public bool Relabeled;

        public string KindName { get { return LayoutDetector.KindName(Kind); } }

        public override string ToString()
        {
            return KindName + " " + Box + " " + Score.ToString("F3");
        }
    }
}
