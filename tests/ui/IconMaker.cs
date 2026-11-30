using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace DiscordStreamMute.Tests
{
    // Writes assets/app.ico: C-System's app glyph, a speaker with a muted
    // cross, on a Ground tile so it reads on light and dark taskbars alike.
    // Rerun with: DiscordStreamMute.Tests.exe icon assets\app.ico
    internal static class IconMaker
    {
        private static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };

        public static int Write(string path)
        {
            using (FileStream file = File.Create(path))
            using (BinaryWriter w = new BinaryWriter(file))
            {
                byte[][] images = new byte[Sizes.Length][];
                for (int i = 0; i < Sizes.Length; i++) images[i] = Sizes[i] == 256 ? Png(Sizes[i]) : Dib(Sizes[i]);

                w.Write((short)0);
                w.Write((short)1);
                w.Write((short)Sizes.Length);
                int offset = 6 + 16 * Sizes.Length;
                for (int i = 0; i < Sizes.Length; i++)
                {
                    w.Write((byte)(Sizes[i] % 256));
                    w.Write((byte)(Sizes[i] % 256));
                    w.Write((byte)0);
                    w.Write((byte)0);
                    w.Write((short)1);
                    w.Write((short)32);
                    w.Write(images[i].Length);
                    w.Write(offset);
                    offset += images[i].Length;
                }
                foreach (byte[] image in images) w.Write(image);
            }
            Console.WriteLine("Wrote " + path);
            return 0;
        }

        private static Bitmap Draw(int size)
        {
            Bitmap b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float inset = size <= 24 ? 0 : size / 32f;
                Glyphs.FillRounded(g, Theme.Dark.Ground, new RectangleF(inset, inset, size - 2 * inset, size - 2 * inset), size * 0.22f);
                Glyphs.StrokeRounded(g, Theme.Dark.Line, new RectangleF(inset, inset, size - 2 * inset, size - 2 * inset), size * 0.22f, Math.Max(1f, size / 32f));

                float glyph = size * 0.8f;
                float unit = glyph / 16f;
                g.TranslateTransform((size - glyph) / 2f, (size - glyph) / 2f);
                g.ScaleTransform(unit, unit);
                float stroke = size <= 20 ? 1.6f : 1.4f;
                using (Pen speaker = new Pen(Theme.Dark.Text, stroke))
                using (Pen cross = new Pen(Theme.Dark.Accent, stroke))
                using (GraphicsPath body = new GraphicsPath())
                {
                    speaker.LineJoin = LineJoin.Round;
                    cross.StartCap = LineCap.Round;
                    cross.EndCap = LineCap.Round;
                    body.AddPolygon(new[] { new PointF(2.5f, 6), new PointF(5, 6), new PointF(8.5f, 3), new PointF(8.5f, 13), new PointF(5, 10), new PointF(2.5f, 10) });
                    g.DrawPath(speaker, body);
                    g.DrawLine(cross, 10.8f, 6.2f, 14.4f, 9.8f);
                    g.DrawLine(cross, 14.4f, 6.2f, 10.8f, 9.8f);
                }
            }
            return b;
        }

        private static byte[] Png(int size)
        {
            using (Bitmap b = Draw(size))
            using (MemoryStream s = new MemoryStream())
            {
                b.Save(s, ImageFormat.Png);
                return s.ToArray();
            }
        }

        // A 32 bpp DIB with an empty AND mask, bottom-up, as ICO entries are stored.
        private static byte[] Dib(int size)
        {
            using (Bitmap b = Draw(size))
            using (MemoryStream s = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(s))
            {
                int maskStride = ((size + 31) / 32) * 4;
                w.Write(40);
                w.Write(size);
                w.Write(size * 2);
                w.Write((short)1);
                w.Write((short)32);
                w.Write(0);
                w.Write(size * size * 4 + maskStride * size);
                w.Write(0);
                w.Write(0);
                w.Write(0);
                w.Write(0);
                for (int y = size - 1; y >= 0; y--)
                {
                    for (int x = 0; x < size; x++)
                    {
                        Color c = b.GetPixel(x, y);
                        w.Write(c.B);
                        w.Write(c.G);
                        w.Write(c.R);
                        w.Write(c.A);
                    }
                }
                w.Write(new byte[maskStride * size]);
                return s.ToArray();
            }
        }
    }
}
