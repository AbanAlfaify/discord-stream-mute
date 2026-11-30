using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DiscordStreamMute
{
    // The sixteen color tokens of C-System, by name. Controls hold no colors of their own.
    internal sealed class Theme
    {
        public Color Ground, Hover, Raised, RaisedHover, Field, Line, Control, Text, Text2, Text3,
                     Accent, AccentHover, OnAccent, Warning, Focus, CloseHover;
        public bool IsDark;

        // High contrast: raised surfaces get a border, since their fill is the ground.
        public bool HighContrast;
        public string Name;

        public static readonly Theme Dark = new Theme
        {
            Name = "dark", IsDark = true,
            Ground = Hex(0x1C1B19), Hover = Hex(0x2C2926), Raised = Hex(0x2E2B27), RaisedHover = Hex(0x3D3934),
            Field = Hex(0x24221F), Line = Hex(0x3D3A34), Control = Hex(0x77716A), Text = Hex(0xEDE9E3),
            Text2 = Hex(0xB8B2A8), Text3 = Hex(0x948E85), Accent = Hex(0x86B4EC), AccentHover = Hex(0x97BFEF),
            OnAccent = Hex(0x0F1D2E), Warning = Hex(0xF0A766), Focus = Hex(0x3D82D6), CloseHover = Hex(0xC42B1C)
        };

        public static readonly Theme Light = new Theme
        {
            Name = "light", IsDark = false,
            Ground = Hex(0xF6F4F0), Hover = Hex(0xE7E4DF), Raised = Hex(0xE4E0D8), RaisedHover = Hex(0xD2CDC5),
            Field = Hex(0xFFFFFF), Line = Hex(0xD3CDC2), Control = Hex(0x8A8378), Text = Hex(0x1F1D1A),
            Text2 = Hex(0x57524B), Text3 = Hex(0x6B655D), Accent = Hex(0x1D5DAE), AccentHover = Hex(0x3A72B8),
            OnAccent = Hex(0xFFFFFF), Warning = Hex(0xA04E0C), Focus = Hex(0x3D82D6), CloseHover = Hex(0xC42B1C)
        };

        // The text input's placeholder. C-System gives #9C9891 on the dark
        // field, which is the text color at 60 percent; light uses the same mix.
        public Color Placeholder
        {
            get
            {
                if (HighContrast) return SystemColors.GrayText;
                return IsDark ? Hex(0x9C9891) : Blend(Text, Field, 0.6);
            }
        }

        // The accent as text on the ground: quiet buttons, Muted, the On
        // eyebrow. High contrast pairs link-like text with HotTrack, not Highlight.
        public Color Link
        {
            get { return HighContrast ? SystemColors.HotTrack : Accent; }
        }

        // AppsUseLightTheme from the registry, or a set built from SystemColors
        // when high contrast is on.
        public static Theme Current()
        {
            if (SystemInformation.HighContrast) return FromSystemColors();
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object value = key == null ? null : key.GetValue("AppsUseLightTheme");
                    if (value is int && (int)value != 0) return Light;
                }
            }
            catch (System.Security.SecurityException) { }
            return Dark;
        }

        public static Theme FromSystemColors()
        {
            Color window = SystemColors.Window, text = SystemColors.WindowText;
            Color highlight = SystemColors.Highlight, onHighlight = SystemColors.HighlightText;
            return new Theme
            {
                Name = "contrast", HighContrast = true, IsDark = window.GetBrightness() < 0.5f,
                Ground = window, Hover = window, Raised = SystemColors.ButtonFace, RaisedHover = SystemColors.ButtonFace,
                Field = window, Line = text, Control = text, Text = text, Text2 = text, Text3 = text,
                Accent = highlight, AccentHover = highlight, OnAccent = onHighlight, Warning = text,
                Focus = text, CloseHover = highlight
            };
        }

        public static Theme Named(string name)
        {
            if (name == "light") return Light;
            if (name == "contrast") return FromSystemColors();
            return Dark;
        }

        private static Color Hex(int rgb)
        {
            return Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
        }

        private static Color Blend(Color top, Color under, double amount)
        {
            return Color.FromArgb(
                (int)Math.Round(top.R * amount + under.R * (1 - amount)),
                (int)Math.Round(top.G * amount + under.G * (1 - amount)),
                (int)Math.Round(top.B * amount + under.B * (1 - amount)));
        }
    }

    // Layout numbers are written in 96 dpi units and scaled here, once.
    internal struct Metrics
    {
        public const int WindowWidth = 480, WindowHeight = 752, Gutter = 32, RowHeight = 40, ButtonHeight = 32, FocusInset = 4;

        public readonly int Dpi;

        public Metrics(int dpi)
        {
            Dpi = dpi;
        }

        public int Px(int dip)
        {
            return (dip * Dpi + 48) / 96;
        }

        public float Pxf(float dip)
        {
            return dip * Dpi / 96f;
        }
    }

    internal enum TextRole { Headline, Title, Body, BodyStrong, Caption, CaptionStrong }

    // Raw GDI text through named Segoe UI Variable instances, never GDI+
    // fonts: asking GDI for weight 600 of a regular face gives fake bold, and
    // GDI+ cannot name these faces. One instance per window DPI.
    internal sealed class Ink : IDisposable
    {
        private sealed class Face
        {
            public IntPtr Font;
            public int LineHeight;

            // From the top of a line box to the baseline, as CSS centers the
            // font's ascent plus descent in the line box.
            public int Baseline;
            public int Ascent;
        }

        private static readonly string[] Wanted =
        {
            "Segoe UI Variable Display Semibold", "Segoe UI Variable Display Semibold", "Segoe UI Variable Text",
            "Segoe UI Variable Text Semibold", "Segoe UI Variable Small", "Segoe UI Variable Small Semibold"
        };

        private static readonly string[] Fallback = { "Segoe UI Semibold", "Segoe UI Semibold", "Segoe UI", "Segoe UI Semibold", "Segoe UI", "Segoe UI Semibold" };
        private static readonly int[] Sizes = { 28, 20, 14, 14, 12, 12 };
        private static readonly int[] Lines = { 36, 28, 20, 20, 16, 16 };

        private readonly Face[] faces = new Face[6];
        private readonly IntPtr dc;

        public Ink(int dpi)
        {
            Metrics m = new Metrics(dpi);
            dc = Native.CreateCompatibleDC(IntPtr.Zero);
            for (int i = 0; i < faces.Length; i++)
            {
                Face face = Open(Wanted[i], m.Px(Sizes[i]));
                if (face == null) face = Open(Fallback[i], m.Px(Sizes[i]));
                face.LineHeight = m.Px(Lines[i]);
                Native.TEXTMETRIC tm;
                Native.SelectObject(dc, face.Font);
                Native.GetTextMetricsW(dc, out tm);
                face.Ascent = tm.tmAscent;
                face.Baseline = (int)Math.Round((face.LineHeight - (tm.tmAscent + tm.tmDescent)) / 2.0 + tm.tmAscent);
                faces[i] = face;
            }
        }

        // Null when GDI substituted another face. GDI may report a face name
        // cut to 31 characters, so the first 31 are compared.
        private Face Open(string name, int px)
        {
            IntPtr font = Native.CreateFontW(-px, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, name);
            Native.SelectObject(dc, font);
            StringBuilder actual = new StringBuilder(64);
            Native.GetTextFaceW(dc, actual.Capacity, actual);
            if (string.Compare(First31(actual.ToString()), First31(name), StringComparison.OrdinalIgnoreCase) != 0)
            {
                Native.DeleteObject(font);
                return null;
            }
            Face face = new Face();
            face.Font = font;
            return face;
        }

        private static string First31(string s)
        {
            return s.Length > 31 ? s.Substring(0, 31) : s;
        }

        public IntPtr Handle(TextRole role)
        {
            return faces[(int)role].Font;
        }

        public int LineHeight(TextRole role)
        {
            return faces[(int)role].LineHeight;
        }

        public int Baseline(TextRole role)
        {
            return faces[(int)role].Baseline;
        }

        public int Width(string text, TextRole role)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            Native.SelectObject(dc, faces[(int)role].Font);
            Native.SIZE size;
            Native.GetTextExtentPoint32W(dc, text, text.Length, out size);
            return size.cx;
        }

        // Word-wrapped lines that fit maxWidth. A word longer than the width gets a line of its own.
        public List<string> Wrap(string text, TextRole role, int maxWidth)
        {
            List<string> lines = new List<string>();
            foreach (string paragraph in (text ?? "").Split('\n'))
            {
                string line = "";
                foreach (string word in paragraph.Split(' '))
                {
                    string candidate = line.Length == 0 ? word : line + " " + word;
                    if (line.Length > 0 && Width(candidate, role) > maxWidth)
                    {
                        lines.Add(line);
                        line = word;
                    }
                    else line = candidate;
                }
                lines.Add(line);
            }
            return lines;
        }

        public Size Measure(string text, TextRole role, int maxWidth)
        {
            List<string> lines = Wrap(text, role, maxWidth);
            int width = 0;
            foreach (string line in lines) width = Math.Max(width, Width(line, role));
            return new Size(width, lines.Count * LineHeight(role));
        }

        // Word-wraps inside bounds, lines exactly one line height apart, or one
        // line ended with an ellipsis. bounds.Top is the top of the first line box.
        public void Draw(Graphics g, string text, TextRole role, Color color, Rectangle bounds, bool ellipsis)
        {
            if (string.IsNullOrEmpty(text)) return;
            Face face = faces[(int)role];
            List<string> lines = ellipsis ? new List<string> { text } : Wrap(text, role, bounds.Width);
            IntPtr hdc = g.GetHdc();
            try
            {
                IntPtr old = Native.SelectObject(hdc, face.Font);
                Native.SetTextColor(hdc, color.R | (color.G << 8) | (color.B << 16));
                Native.SetBkMode(hdc, 1);
                for (int i = 0; i < lines.Count; i++)
                {
                    int top = bounds.Top + i * face.LineHeight + face.Baseline - face.Ascent;
                    Native.RECT r = new Native.RECT(bounds.Left, top, bounds.Right, top + face.LineHeight * 2);
                    uint flags = 0x0800 | 0x0100 | 0x0020;   // DT_NOPREFIX | DT_NOCLIP | DT_SINGLELINE
                    if (ellipsis) flags = (flags & ~0x0100u) | 0x8000;   // DT_END_ELLIPSIS, clipped to the bounds' width
                    Native.DrawTextW(hdc, lines[i], lines[i].Length, ref r, flags);
                }
                Native.SelectObject(hdc, old);
            }
            finally { g.ReleaseHdc(hdc); }
        }

        // One line whose baseline sits at `baseline`, cut with an ellipsis at maxWidth.
        public void DrawOnBaseline(Graphics g, string text, TextRole role, Color color, int x, int baseline, int maxWidth)
        {
            Face face = faces[(int)role];
            Draw(g, text, role, color, new Rectangle(x, baseline - face.Baseline, Math.Max(0, maxWidth), face.LineHeight), true);
        }

        public void Dispose()
        {
            foreach (Face face in faces)
            {
                if (face != null) Native.DeleteObject(face.Font);
            }
            Native.DeleteDC(dc);
        }
    }

    // What every control paints from. MainWindow owns it and swaps its parts on a DPI or theme change.
    internal sealed class Skin
    {
        public Theme Theme;
        public Ink Ink;
        public Metrics M;
    }

    internal enum Glyph { On, Warning, Paused, NotSetUp, Check, Dot, Bars, NotConnected, ChevronDown, ChevronUp, Remove, App }

    // The C artboards' SVG glyphs as GDI+ paths, in each glyph's own viewBox units.
    internal static class Glyphs
    {
        // The size of each glyph's viewBox, which is also its size at 96 dpi.
        public static int Size(Glyph glyph)
        {
            switch (glyph)
            {
                case Glyph.Check:
                case Glyph.ChevronDown:
                case Glyph.ChevronUp: return 12;
                case Glyph.Dot:
                case Glyph.Bars: return 8;
                case Glyph.NotConnected:
                case Glyph.Remove: return 10;
                default: return 16;
            }
        }

        // `ink` is the glyph's color; `on` is the color drawn over a filled shape.
        public static void Draw(Graphics g, Glyph glyph, RectangleF box, Color ink, Color on)
        {
            GraphicsState state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float unit = box.Width / Size(glyph);
            g.TranslateTransform(box.X, box.Y);
            g.ScaleTransform(unit, unit);
            switch (glyph)
            {
                case Glyph.On:
                    Fill(g, ink, Circle(8, 8, 7));
                    Stroke(g, on, 1.6f, Lines(4.8f, 8.2f, 6.9f, 10.3f, 11.2f, 5.8f));
                    break;
                case Glyph.Warning:
                    using (GraphicsPath p = new GraphicsPath())
                    {
                        p.AddPolygon(new[] { new PointF(8, 1.8f), new PointF(14.6f, 13.5f), new PointF(1.4f, 13.5f) });
                        Stroke(g, ink, 1.4f, p);
                    }
                    Stroke(g, ink, 1.4f, Lines(8, 6, 8, 9.4f));
                    Fill(g, ink, Circle(8, 11.5f, 0.85f));
                    break;
                case Glyph.Paused:
                    Stroke(g, ink, 1.3f, Circle(8, 8, 6.8f));
                    Stroke(g, ink, 1.5f, Lines(6.4f, 5.4f, 6.4f, 10.6f));
                    Stroke(g, ink, 1.5f, Lines(9.6f, 5.4f, 9.6f, 10.6f));
                    break;
                case Glyph.NotSetUp:
                    Stroke(g, ink, 1.4f, Circle(8, 8, 6.3f));
                    break;
                case Glyph.Check:
                    Stroke(g, ink, 1.8f, Lines(2.4f, 6.2f, 4.8f, 8.6f, 9.6f, 3.5f));
                    break;
                case Glyph.Dot:
                    Fill(g, ink, Circle(4, 4, 4));
                    break;
                case Glyph.Bars:
                    Stroke(g, ink, 1.6f, Lines(2, 1, 2, 7));
                    Stroke(g, ink, 1.6f, Lines(6, 1, 6, 7));
                    break;
                case Glyph.NotConnected:
                    using (Pen pen = new Pen(ink, 1.3f))
                    using (GraphicsPath p = Circle(5, 5, 4.2f))
                    {
                        pen.DashPattern = new[] { 2f / 1.3f, 1.6f / 1.3f };
                        g.DrawPath(pen, p);
                    }
                    break;
                case Glyph.ChevronDown:
                    Stroke(g, ink, 1.4f, Lines(2.5f, 4.5f, 6, 8, 9.5f, 4.5f));
                    break;
                case Glyph.ChevronUp:
                    Stroke(g, ink, 1.4f, Lines(2.5f, 7.5f, 6, 4, 9.5f, 7.5f));
                    break;
                case Glyph.Remove:
                    Stroke(g, ink, 1.4f, Lines(2, 2, 8, 8));
                    Stroke(g, ink, 1.4f, Lines(8, 2, 2, 8));
                    break;
                case Glyph.App:
                    using (GraphicsPath p = new GraphicsPath())
                    {
                        p.AddPolygon(new[] { new PointF(2.5f, 6), new PointF(5, 6), new PointF(8.5f, 3), new PointF(8.5f, 13), new PointF(5, 10), new PointF(2.5f, 10) });
                        Stroke(g, ink, 1.3f, p);
                    }
                    Stroke(g, on, 1.3f, Lines(10.8f, 6.2f, 14.4f, 9.8f));
                    Stroke(g, on, 1.3f, Lines(14.4f, 6.2f, 10.8f, 9.8f));
                    break;
            }
            g.Restore(state);
        }

        private static GraphicsPath Circle(float cx, float cy, float r)
        {
            GraphicsPath p = new GraphicsPath();
            p.AddEllipse(cx - r, cy - r, 2 * r, 2 * r);
            return p;
        }

        private static GraphicsPath Lines(params float[] xy)
        {
            GraphicsPath p = new GraphicsPath();
            PointF[] points = new PointF[xy.Length / 2];
            for (int i = 0; i < points.Length; i++) points[i] = new PointF(xy[2 * i], xy[2 * i + 1]);
            p.AddLines(points);
            return p;
        }

        private static void Stroke(Graphics g, Color color, float width, GraphicsPath path)
        {
            using (path)
            using (Pen pen = new Pen(color, width))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawPath(pen, path);
            }
        }

        private static void Fill(Graphics g, Color color, GraphicsPath path)
        {
            using (path)
            using (SolidBrush brush = new SolidBrush(color)) g.FillPath(brush, path);
        }

        // A rounded rectangle whose edges sit on pixel boundaries.
        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0)
            {
                p.AddRectangle(r);
                return p;
            }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRounded(Graphics g, Color color, RectangleF r, float radius)
        {
            GraphicsState state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (GraphicsPath p = Rounded(r, radius))
            using (SolidBrush brush = new SolidBrush(color)) g.FillPath(brush, p);
            g.Restore(state);
        }

        // A stroke of `width` drawn inside r, like a CSS border.
        public static void StrokeRounded(Graphics g, Color color, RectangleF r, float radius, float width)
        {
            GraphicsState state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            RectangleF inner = RectangleF.Inflate(r, -width / 2, -width / 2);
            using (GraphicsPath p = Rounded(inner, Math.Max(0, radius - width / 2)))
            using (Pen pen = new Pen(color, width)) g.DrawPath(pen, p);
            g.Restore(state);
        }
    }

    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;

            public RECT(int left, int top, int right, int bottom)
            {
                Left = left;
                Top = top;
                Right = right;
                Bottom = bottom;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE
        {
            public int cx, cy;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct TEXTMETRIC
        {
            public int tmHeight, tmAscent, tmDescent, tmInternalLeading, tmExternalLeading, tmAveCharWidth, tmMaxCharWidth,
                       tmWeight, tmOverhang, tmDigitizedAspectX, tmDigitizedAspectY;
            public char tmFirstChar, tmLastChar, tmDefaultChar, tmBreakChar;
            public byte tmItalic, tmUnderlined, tmStruckOut, tmPitchAndFamily, tmCharSet;
        }

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline,
            uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr dc);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr dc);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetTextFaceW(IntPtr dc, int count, StringBuilder face);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetTextMetricsW(IntPtr dc, out TEXTMETRIC tm);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetTextExtentPoint32W(IntPtr dc, string text, int count, out SIZE size);

        [DllImport("gdi32.dll")]
        public static extern int SetTextColor(IntPtr dc, int color);

        [DllImport("gdi32.dll")]
        public static extern int SetBkMode(IntPtr dc, int mode);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int DrawTextW(IntPtr dc, string text, int count, ref RECT rect, uint format);

        [DllImport("user32.dll")]
        public static extern int GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetricsForDpi(int index, int dpi);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr icon);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        public static extern bool AllowSetForegroundWindow(int processId);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
    }
}
