using System;
using System.Collections.Generic;
using System.Drawing;

namespace OfflineOcr.Core
{
    internal struct Vec2
    {
        public float X;
        public float Y;

        public Vec2(float x, float y) { X = x; Y = y; }
        public static Vec2 operator +(Vec2 a, Vec2 b) { return new Vec2(a.X + b.X, a.Y + b.Y); }
        public static Vec2 operator -(Vec2 a, Vec2 b) { return new Vec2(a.X - b.X, a.Y - b.Y); }
        public static Vec2 operator *(Vec2 a, float k) { return new Vec2(a.X * k, a.Y * k); }
        public float Length { get { return (float)Math.Sqrt(X * X + Y * Y); } }
        public float Dot(Vec2 o) { return X * o.X + Y * o.Y; }
    }

    /// <summary>浮点矩形（左上角 + 宽高）。</summary>
    internal struct RectF
    {
        public float X, Y, W, H;

        public RectF(float x, float y, float w, float h) { X = x; Y = y; W = w; H = h; }

        public float Left { get { return X; } }
        public float Top { get { return Y; } }
        public float Right { get { return X + W; } }
        public float Bottom { get { return Y + H; } }
        public float CenterX { get { return X + W / 2f; } }
        public float CenterY { get { return Y + H / 2f; } }

        public static RectF FromLTRB(float l, float t, float r, float b)
        {
            return new RectF(l, t, Math.Max(0, r - l), Math.Max(0, b - t));
        }

        public RectF Inflate(float d)
        {
            return new RectF(X - d, Y - d, W + 2 * d, H + 2 * d);
        }

        public bool Intersects(RectF o)
        {
            return Left < o.Right && o.Left < Right && Top < o.Bottom && o.Top < Bottom;
        }

        public float IntersectionArea(RectF o)
        {
            float l = Math.Max(Left, o.Left), r = Math.Min(Right, o.Right);
            float t = Math.Max(Top, o.Top), b = Math.Min(Bottom, o.Bottom);
            if (r <= l || b <= t) return 0;
            return (r - l) * (b - t);
        }

        public Rectangle ToRectangle()
        {
            return new Rectangle((int)Math.Round(X), (int)Math.Round(Y),
                Math.Max(1, (int)Math.Round(W)), Math.Max(1, (int)Math.Round(H)));
        }

        public override string ToString()
        {
            return string.Format("({0:F0},{1:F0},{2:F0},{3:F0})", X, Y, W, H);
        }
    }

    /// <summary>带旋转的文本行四边形（顺序：左上、右上、右下、左下）。</summary>
    internal sealed class Quad
    {
        public Vec2[] Pts = new Vec2[4];

        public static Quad FromRect(RectF r)
        {
            var q = new Quad();
            q.Pts[0] = new Vec2(r.Left, r.Top);
            q.Pts[1] = new Vec2(r.Right, r.Top);
            q.Pts[2] = new Vec2(r.Right, r.Bottom);
            q.Pts[3] = new Vec2(r.Left, r.Bottom);
            return q;
        }

        public RectF Bounds
        {
            get
            {
                float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
                foreach (var p in Pts)
                {
                    if (p.X < l) l = p.X;
                    if (p.Y < t) t = p.Y;
                    if (p.X > r) r = p.X;
                    if (p.Y > b) b = p.Y;
                }
                return RectF.FromLTRB(l, t, r, b);
            }
        }

        public float Angle
        {
            get
            {
                // 上边方向角（度）
                Vec2 d = Pts[1] - Pts[0];
                return (float)(Math.Atan2(d.Y, d.X) * 180.0 / Math.PI);
            }
        }

        public float Width { get { return (Pts[1] - Pts[0]).Length; } }
        public float Height { get { return (Pts[3] - Pts[0]).Length; } }
    }

    internal static class Geo
    {
        public static float Dist(Vec2 a, Vec2 b)
        {
            float dx = a.X - b.X, dy = a.Y - b.Y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>点是否在凸四边形内（按给定顶点顺序，用于文本行归属判断）。</summary>
        public static bool PointInConvexQuad(Quad q, Vec2 p)
        {
            int sign = 0;
            for (int i = 0; i < 4; i++)
            {
                Vec2 a = q.Pts[i], b = q.Pts[(i + 1) % 4];
                float cross = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
                int s = cross >= 0 ? 1 : -1;
                if (cross == 0) continue;
                if (sign == 0) sign = s;
                else if (sign != s) return false;
            }
            return true;
        }

        public static float Median(List<float> vals)
        {
            if (vals == null || vals.Count == 0) return 0;
            vals.Sort();
            int n = vals.Count;
            return n % 2 == 1 ? vals[n / 2] : (vals[n / 2 - 1] + vals[n / 2]) / 2f;
        }

        public static float Percentile(List<float> sorted, float p)
        {
            if (sorted.Count == 0) return 0;
            int i = (int)Math.Round((sorted.Count - 1) * p);
            return sorted[Math.Max(0, Math.Min(sorted.Count - 1, i))];
        }
    }
}
