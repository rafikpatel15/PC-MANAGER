using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PCManager
{
    // ------------------------------------------------------------- drawing --
    static class Gfx
    {
        static readonly StringFormat Typo = CreateTypographic();

        static StringFormat CreateTypographic()
        {
            var f = (StringFormat)StringFormat.GenericTypographic.Clone();
            f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
            return f;
        }

        public static void Prepare(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; // ClearType needs an opaque target
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        }

        public static Color A(int alpha, Color c) { return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), c); }

        public static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static Color Lighten(Color c, float amount)
        {
            return Color.FromArgb(c.A, (int)(c.R + (255 - c.R) * amount), (int)(c.G + (255 - c.G) * amount), (int)(c.B + (255 - c.B) * amount));
        }

        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var p = new GraphicsPath();
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRounded(Graphics g, RectangleF r, float radius, Color c)
        {
            using (var p = Rounded(r, radius))
            using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void StrokeRounded(Graphics g, RectangleF r, float radius, Color c, float width)
        {
            using (var p = Rounded(r, radius))
            using (var pen = new Pen(c, width)) g.DrawPath(pen, p);
        }

        // Gradient brushes get a 1px margin so GDI+ doesn't wrap the end colour onto the first row.
        public static LinearGradientBrush Vertical(RectangleF r, Color top, Color bottom)
        {
            return new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, Math.Max(1, r.Width), r.Height + 2), top, bottom, LinearGradientMode.Vertical);
        }

        public static LinearGradientBrush Horizontal(RectangleF r, params Color[] colors)
        {
            var b = new LinearGradientBrush(new RectangleF(r.X - 1, r.Y, r.Width + 2, Math.Max(1, r.Height)), colors[0], colors[colors.Length - 1], LinearGradientMode.Horizontal);
            if (colors.Length > 2)
            {
                var pos = new float[colors.Length];
                for (int i = 0; i < pos.Length; i++) pos[i] = i / (float)(pos.Length - 1);
                b.InterpolationColors = new ColorBlend { Colors = colors, Positions = pos };
            }
            return b;
        }

        public static float Measure(Graphics g, string s, Font f)
        {
            return string.IsNullOrEmpty(s) ? 0 : g.MeasureString(s, f, PointF.Empty, Typo).Width;
        }

        // Draws a line of text; align Near (x is the left), Center or Far (x is the right). Returns its width.
        public static float Text(Graphics g, string s, Font f, Color c, float x, float y, StringAlignment align = StringAlignment.Near)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            float w = Measure(g, s, f);
            if (align == StringAlignment.Center) x -= w / 2;
            else if (align == StringAlignment.Far) x -= w;
            using (var b = new SolidBrush(c)) g.DrawString(s, f, b, x, y, Typo);
            return w;
        }

        // A single line cut to maxWidth with an ellipsis.
        public static void TextFit(Graphics g, string s, Font f, Color c, float x, float y, float maxWidth, StringAlignment align = StringAlignment.Near)
        {
            if (string.IsNullOrEmpty(s) || maxWidth <= 0) return;
            using (var b = new SolidBrush(c))
            using (var sf = new StringFormat(Typo))
            {
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.Alignment = align;
                g.DrawString(s, f, b, new RectangleF(x, y, maxWidth, f.GetHeight(g) * 1.3f), sf);
            }
        }

        // The width the Glow text above takes. Remembered, as the widget measures the same few
        // readings every second (UI thread only).
        static readonly Dictionary<string, float> glowWidths = new Dictionary<string, float>();

        // A Segoe MDL2 Assets icon centred in r. Its fonts are kept by size (UI thread only).
        static readonly Dictionary<float, Font> iconFonts = new Dictionary<float, Font>();
        static readonly StringFormat Centred = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        public static void Icon(Graphics g, string glyph, RectangleF r, Color c, float px)
        {
            Font f;
            if (!iconFonts.TryGetValue(px, out f))
            {
                if (iconFonts.Count > 64) { foreach (var old in iconFonts.Values) old.Dispose(); iconFonts.Clear(); }
                iconFonts[px] = f = new Font("Segoe MDL2 Assets", px, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            using (var b = new SolidBrush(c))
                g.DrawString(glyph, f, b, new RectangleF(r.X, r.Y + px * 0.04f, r.Width, r.Height), Centred);
        }

        // A weather glyph (Segoe UI Symbol) centred on a point.
        public static void Symbol(Graphics g, string glyph, float cx, float cy, float px, Color c)
        {
            using (var f = new Font("Segoe UI Symbol", px, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                using (var b = new SolidBrush(A(70, Color.Black))) g.DrawString(glyph, f, b, new RectangleF(cx - px, cy - px + px * 0.06f, 2 * px, 2 * px), sf);
                using (var b = new SolidBrush(c)) g.DrawString(glyph, f, b, new RectangleF(cx - px, cy - px, 2 * px, 2 * px), sf);
            }
        }

        // Text and lines drawn straight on the dark glass (the tiles keep white text).
        public static readonly Color Ink = Color.FromArgb(236, 240, 248), InkSoft = Color.FromArgb(150, 160, 184), Hairline = Color.FromArgb(40, 255, 255, 255);

        // The dark glass panel with a neon edge that every window of the widget is made of. fill, when
        // set, tints the glass (a pop-out takes its card's colour), kept dark so text stands out.
        public static void GlassPanel(Graphics g, RectangleF r, float radius, float k, Color edgeA, Color edgeB, Color edgeC, Color fill = default(Color))
        {
            using (var path = Rounded(r, radius))
            {
                using (var b = fill.IsEmpty ? Vertical(r, Color.FromArgb(240, 20, 24, 40), Color.FromArgb(246, 9, 11, 20))
                                            : Vertical(r, A(248, Mix(fill, Color.FromArgb(12, 14, 26), 0.58f)), A(250, Mix(fill, Color.FromArgb(6, 7, 14), 0.78f)))) g.FillPath(b, path);
                var state = g.Save();
                g.SetClip(path);
                var sheen = new RectangleF(r.X, r.Y, r.Width, r.Height * 0.42f);
                using (var b = Vertical(sheen, Color.FromArgb(22, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))) g.FillRectangle(b, sheen);
                g.Restore(state);
                // The neon edge: a wide soft glow, a mid glow, then the bright line itself.
                using (var b = Horizontal(r, A(46, edgeA), A(46, edgeB), A(46, edgeC)))
                using (var pen = new Pen(b, 7f * k)) g.DrawPath(pen, path);
                using (var b = Horizontal(r, A(110, edgeA), A(110, edgeB), A(110, edgeC)))
                using (var pen = new Pen(b, 3.4f * k)) g.DrawPath(pen, path);
                using (var b = Horizontal(r, edgeA, edgeB, edgeC))
                using (var pen = new Pen(b, 1.7f * k)) g.DrawPath(pen, path);
            }
        }

        // A plain card for the quieter parts (the hours, the days): faint glass with a hairline
        // edge, lit in accent under the mouse.
        public static void PaperCard(Graphics g, RectangleF r, float radius, float k, Color accent, bool hot)
        {
            using (var path = Rounded(r, radius))
            {
                var inside = HueShift(accent, 120f);
                using (var b = Vertical(r, A(hot ? 88 : 62, inside), A(hot ? 52 : 34, inside))) g.FillPath(b, path);
                var state = g.Save();
                g.SetClip(path);
                var gloss = new RectangleF(r.X, r.Y, r.Width, r.Height * 0.45f);
                using (var b = Vertical(gloss, Color.FromArgb(hot ? 46 : 30, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))) g.FillRectangle(b, gloss);
                g.Restore(state);
                using (var pen = new Pen(A(hot ? 120 : 64, Neonize(accent)), 4f * k)) g.DrawPath(pen, path);
                using (var pen = new Pen(Neonize(accent), (hot ? 1.9f : 1.5f) * k)) g.DrawPath(pen, path);
            }
        }

        // A soft inner card (the strip cells, the drawer sections); hot lights its edge.
        public static void Card(Graphics g, RectangleF r, float radius, float k, Color accent, bool hot)
        {
            using (var path = Rounded(r, radius))
            {
                var inside = HueShift(accent, 120f);
                using (var b = Vertical(r, A(hot ? 84 : 56, inside), A(hot ? 48 : 30, inside))) g.FillPath(b, path);
                var state = g.Save();
                g.SetClip(path);
                var gloss = new RectangleF(r.X, r.Y, r.Width, r.Height * 0.45f);
                using (var b = Vertical(gloss, Color.FromArgb(hot ? 42 : 26, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))) g.FillRectangle(b, gloss);
                g.Restore(state);
                using (var pen = new Pen(A(hot ? 120 : 60, Neonize(accent)), 4f * k)) g.DrawPath(pen, path);
                using (var pen = new Pen(Neonize(accent), (hot ? 1.8f : 1.4f) * k)) g.DrawPath(pen, path);
            }
        }

        // ---- the neon design (the user picked it on 2026-12-29) -------------------------------
        // Every tile: its own neon border colour with a glow, and the inside filled with a
        // different colour, glossy over the top. NeonCard takes an explicit pair (Palette);
        // SolidCard derives the pair from the tile's own colour, so every tile that renders
        // through it (drawers, calendar days, pills, power tiles, taskbar cards) is neon too.

        public static void NeonCard(Graphics g, RectangleF r, float radius, float k, Palette.NeonPair pair, bool hot)
        {
            NeonCard(g, r, radius, k, pair.Edge, pair.FillTop, pair.FillBottom, hot);
        }

        public static void NeonCard(Graphics g, RectangleF r, float radius, float k, Color edge, Color fillTop, Color fillBottom, bool hot)
        {
            using (var path = Rounded(r, radius))
            {
                // The glow round the border, wider and brighter under the mouse.
                using (var pen = new Pen(A(hot ? 130 : 84, edge), (hot ? 7f : 5.5f) * k)) g.DrawPath(pen, path);
                using (var b = Vertical(r, hot ? Lighten(fillTop, 0.14f) : fillTop, fillBottom)) g.FillPath(b, path);
                var state = g.Save();
                g.SetClip(path);
                var gloss = new RectangleF(r.X, r.Y, r.Width, Math.Min(r.Height * 0.48f, 44 * k));
                using (var b = Vertical(gloss, Color.FromArgb(hot ? 92 : 70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))) g.FillRectangle(b, gloss);
                // A soft pool of the border colour at the base, so the inside picks up the neon.
                var pool = new RectangleF(r.X, r.Bottom - r.Height * 0.42f, r.Width, r.Height * 0.42f);
                using (var b = Vertical(pool, A(0, edge), A(hot ? 64 : 44, edge))) g.FillRectangle(b, pool);
                g.Restore(state);
                using (var pen = new Pen(edge, (hot ? 2.4f : 2f) * k)) g.DrawPath(pen, path);
                using (var pen = new Pen(Color.FromArgb(120, 255, 255, 255), 0.8f * k))
                    using (var inner = Rounded(RectangleF.Inflate(r, -1.6f * k, -1.6f * k), Math.Max(1f, radius - 1.6f * k))) g.DrawPath(pen, inner);
            }
        }

        // A tile in one colour, neon style: the border is that colour turned neon (full
        // saturation, bright), the inside a clearly different colour (its hue turned 120
        // degrees), deep enough for white text.
        public static void SolidCard(Graphics g, RectangleF r, float radius, float k, Color c, bool hot)
        {
            var inside = HueShift(c, 120f);
            NeonCard(g, r, radius, k, Neonize(c),
                Mix(inside, Color.Black, 0.08f), Mix(inside, Color.Black, 0.52f), hot);
        }

        // The colour at full neon: saturation pushed up, lightness bright but not washed out.
        public static Color Neonize(Color c)
        {
            double h, s, l;
            ToHsl(c, out h, out s, out l);
            return FromHsl(h, Math.Max(s, 0.92), 0.60);
        }

        public static Color HueShift(Color c, float degrees)
        {
            double h, s, l;
            ToHsl(c, out h, out s, out l);
            return FromHsl(h + degrees, Math.Max(s, 0.72), Math.Min(Math.Max(l, 0.34), 0.46));
        }

        static void ToHsl(Color c, out double h, out double s, out double l)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            l = (max + min) / 2;
            if (max == min) { h = 0; s = 0; return; }
            double d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h *= 60;
        }

        static Color FromHsl(double h, double s, double l)
        {
            h = ((h % 360) + 360) % 360;
            double c = (1 - Math.Abs(2 * l - 1)) * s;
            double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
            double m = l - c / 2, r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromArgb((int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
        }

        public static RectangleF Circle(PointF c, float r) { return new RectangleF(c.X - r, c.Y - r, 2 * r, 2 * r); }
    }
}
