using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace OfflineOcr.UI
{
    /// <summary>统一视觉样式：分层配色、圆角卡片、扁平但有层次（兼容 Win7 的纯 GDI+ 绘制）。</summary>
    internal static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(0xF3, 0xF6, 0xFA);
        public static readonly Color Card = Color.White;
        public static readonly Color Border = Color.FromArgb(0xDC, 0xE3, 0xEC);
        public static readonly Color Primary = Color.FromArgb(0x1F, 0x62, 0xB8);
        public static readonly Color PrimaryDark = Color.FromArgb(0x18, 0x4E, 0x94);
        public static readonly Color Accent = Color.FromArgb(0xE8, 0x94, 0x1F);
        public static readonly Color TextMain = Color.FromArgb(0x24, 0x2F, 0x3D);
        public static readonly Color TextSub = Color.FromArgb(0x66, 0x74, 0x86);

        public static Font Ui(float size, FontStyle style = FontStyle.Regular)
        {
            return new Font("Microsoft YaHei UI", size, style, GraphicsUnit.Point);
        }

        public static Font Mono(float size)
        {
            return new Font("Consolas", size, FontStyle.Regular, GraphicsUnit.Point);
        }

        public static void RoundRect(Graphics g, Rectangle r, int radius, Color fill, Color border)
        {
            using (var path = RoundPath(r, radius))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                if (border.A > 0)
                {
                    using (var p = new Pen(border)) g.DrawPath(p, path);
                }
            }
        }

        public static GraphicsPath RoundPath(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Max(2, radius * 2);
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Button MakeButton(string text, bool primary, int width = 0)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = false,
                Height = 34,
                Width = width > 0 ? width : 96,
                FlatStyle = FlatStyle.Flat,
                Font = Ui(9f),
                BackColor = primary ? Primary : Color.White,
                ForeColor = primary ? Color.White : TextMain,
                Cursor = Cursors.Hand,
                TextAlign = ContentAlignment.MiddleCenter,
                UseVisualStyleBackColor = false
            };
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = primary ? PrimaryDark : Border;
            var normal = b.BackColor;
            b.MouseEnter += (s, e) => { if (b.Enabled) b.BackColor = primary ? PrimaryDark : Color.FromArgb(0xEF, 0xF4, 0xFB); };
            b.MouseLeave += (s, e) => { if (b.Enabled) b.BackColor = normal; };
            b.EnabledChanged += (s, e) =>
            {
                b.BackColor = b.Enabled ? normal : Color.FromArgb(0xE9, 0xED, 0xF2);
                b.ForeColor = b.Enabled ? (primary ? Color.White : TextMain) : TextSub;
            };
            return b;
        }

        public static Label MakeLabel(string text, float size, Color color, bool bold = false)
        {
            return new Label
            {
                Text = text,
                Font = Ui(size, bold ? FontStyle.Bold : FontStyle.Regular),
                ForeColor = color,
                AutoSize = true,
                BackColor = Color.Transparent
            };
        }
    }

    /// <summary>圆角白卡片容器。</summary>
    internal sealed class CardPanel : Panel
    {
        public CardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var fill = new SolidBrush(Theme.Card)) g.FillRectangle(fill, r);
            using (var pen = new Pen(Theme.Border)) g.DrawRectangle(pen, r);
            base.OnPaint(e);
        }
    }
}
