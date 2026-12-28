using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Portal
{
    internal static class EdgePainter
    {
        // A screen-height strip previously made two GDI+ brushes and two native
        // draw calls for every eight rows. Rasterize the thin opaque strip in
        // one reusable buffer, leaving only one image draw plus the indicators.
        [ThreadStatic] static Surface cached;

        sealed class Surface
        {
            internal readonly Bitmap Image;
            internal readonly int[] Pixels;
            internal readonly int Width, Height;
            internal Surface(int width, int height)
            {
                Width = width; Height = height;
                Pixels = new int[checked(width * height)];
                Image = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            }
            internal void CopyTo(Graphics g)
            {
                Rectangle bounds = new Rectangle(0, 0, Width, Height);
                BitmapData bits = Image.LockBits(bounds, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    if (bits.Stride == Width * 4)
                        Marshal.Copy(Pixels, 0, bits.Scan0, Pixels.Length);
                    else
                        for (int y = 0; y < Height; y++)
                            Marshal.Copy(Pixels, y * Width, IntPtr.Add(bits.Scan0, y * bits.Stride), Width);
                }
                finally { Image.UnlockBits(bits); }
                g.DrawImage(Image, bounds, 0, 0, Width, Height, GraphicsUnit.Pixel);
            }
        }

        public static void Draw(Graphics g, int width, int height, double seconds, bool hover, double progress, bool connected)
        {
            Draw(g, width, height, seconds, hover, progress, connected, false);
        }

        public static void Draw(Graphics g, int width, int height, double seconds, bool hover, double progress,
                                bool connected, bool horizontal, bool reverseArrow = false)
        {
            if (width <= 0 || height <= 0) return;
            if (cached == null || cached.Width != width || cached.Height != height)
            {
                if (cached != null) cached.Image.Dispose();
                cached = new Surface(width, height);
            }
            // Change pixel strides rather than rotate the bitmap on every frame.
            int length = horizontal ? width : height, thickness = horizontal ? height : width;
            int along = horizontal ? 1 : width, across = horizontal ? width : 1;
            float center = thickness <= 8 ? (thickness - 1) / 2f : thickness / 2f;
            // Keep the bright three-pixel core inside a narrow reserved edge.
            double amplitude = Math.Min(hover ? 2.2 : 1.2, Math.Max(0, (thickness - 3) / 2.0));
            int bg = hover ? unchecked((int)0xffb5c1d0) : unchecked((int)0xffb9c4d4);
            int[] pixels = cached.Pixels;
            for (int y = 0; y < length; y += 8)
            {
                int color = Hue(y / (double)length * .8 - seconds * .12, connected ? .72 : .52, connected ? 1 : .91);
                int middle = (int)Math.Round((center + Math.Sin(y * .025 - seconds * 2.2) * amplitude) * 8);
                int index = y * along;
                for (int x = 0; x < thickness; x++, index += across)
                {
                    // Coverage at 1/8 pixel precision, matching the original
                    // antialiased ten-pixel glow and three-pixel solid core.
                    int distance = Math.Abs(x * 8 - middle);
                    int glow = Math.Min(8, Math.Max(0, 44 - distance)) * 36 / 8;
                    int core = Math.Min(8, Math.Max(0, 16 - distance)) * 32;
                    int full = Paint(bg, color, glow, core);
                    // The original 9px bands overlap by one pixel, with half
                    // coverage at each endpoint. Keep both overlap rows.
                    pixels[index] = Paint(y == 0 ? bg : pixels[index - along], color, glow / 2, core / 2);
                    if (y + 1 < length)
                        pixels[index + along] = y == 0 ? full : Paint(pixels[index + along], color, glow, core);
                    for (int k = 2; k < 8 && y + k < length; k++) pixels[index + k * along] = full;
                    if (y + 9 < length) pixels[index + 9 * along] = Paint(bg, color, glow / 2, core / 2);
                }
            }
            cached.CopyTo(g);
            if (!hover && progress < 0) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (progress >= 0)
            {
                float size = (float)(length * Math.Min(1, progress));
                float line = thickness <= 6 ? 1 : 2;
                using (Brush b = new SolidBrush(Color.FromArgb(160,211,255,247)))
                {
                    if (horizontal) g.FillRectangle(b, 0, 0, size, line);
                    else g.FillRectangle(b, 0, height - size, line, size);
                }
            }
            if (hover)
            {
                float cy = length / 2f, dx = Math.Min(3f, Math.Max(0, (thickness-2) / 2f));
                if (reverseArrow) dx = -dx;
                using (Pen p = new Pen(Color.FromArgb(220,44,59,145),1.5f))
                {
                    for (int i = 0; i < 2; i++)
                    {
                        float t = cy - 6 + i * 18;
                        if (horizontal)
                        {
                            g.DrawLine(p,t-6,center-dx,t,center+dx);
                            g.DrawLine(p,t,center+dx,t+6,center-dx);
                        }
                        else
                        {
                            g.DrawLine(p,center-dx,t-6,center+dx,t);
                            g.DrawLine(p,center+dx,t,center-dx,t+6);
                        }
                    }
                }
            }
        }

        static int Paint(int bg, int color, int glow, int core)
        {
            if (core >= 256) return color;
            if (glow > 0) bg = Mix(bg, color, glow);
            return core == 0 ? bg : Mix(bg, color, core);
        }
        static int Mix(int bg, int color, int alpha)
        {
            // Opaque source-over. Interpolate red and blue in parallel.
            unchecked
            {
                const int rb = 0xff00ff, green = 0x00ff00;
                int inv = 256 - alpha;
                int a = (bg & rb) * inv + (color & rb) * alpha + 0x800080;
                int b = (bg & green) * inv + (color & green) * alpha + 0x008000;
                return (int)0xff000000 | ((a >> 8) & rb) | ((b >> 8) & green);
            }
        }
        static int Hue(double h, double s, double v)
        {
            h -= Math.Floor(h);
            double x = h * 6;
            int i = (int)x;
            double f = x - i, p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
            double r, g, b;
            switch (i % 6)
            {
                case 0: r=v; g=t; b=p; break;
                case 1: r=q; g=v; b=p; break;
                case 2: r=p; g=v; b=t; break;
                case 3: r=p; g=q; b=v; break;
                case 4: r=t; g=p; b=v; break;
                default: r=v; g=p; b=q; break;
            }
            return unchecked((int)0xff000000) | ((int)(r * 255) << 16) | ((int)(g * 255) << 8) | (int)(b * 255);
        }
    }
}



