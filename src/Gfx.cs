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
                                            : Vertical(r, A(248, Mix(fill, Color.FromArgb(12, 14, 26), 0.74f)), A(250, Mix(fill, Color.FromArgb(6, 7, 14), 0.88f)))) g.FillPath(b, path);
                var state = g.Save();
                g.SetClip(path);
                var sheen = new RectangleF(r.X, r.Y, r.Width, r.Height * 0.42f);
                using (var b = Vertical(sheen, Color.FromArgb(22, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))) g.FillRectangle(b, sheen);
                g.Restore(state);
                using (var b = Horizontal(r, A(70, edgeA), A(70, edgeB), A(70, edgeC)))
                using (var pen = new Pen(b, 3.2f * k)) g.DrawPath(pen, path);
                using (var b = Horizontal(r, edgeA, edgeB, edgeC))
                using (var pen = new Pen(b, 1.2f * k)) g.DrawPath(pen, path);
            }
        }

        // A plain card for the quieter parts (the hours, the days): faint glass with a hairline
        // edge, lit in accent under the mouse.
        public static void PaperCard(Graphics g, RectangleF r, float radius, float k, Color accent, bool hot)
        {
            using (var path = Rounded(r, radius))
            {
                using (var b = Vertical(r, Color.FromArgb(hot ? 34 : 22, 255, 255, 255), Color.FromArgb(hot ? 16 : 8, 255, 255, 255))) g.FillPath(b, path);
                using (var pen = new Pen(hot ? accent : Hairline, (hot ? 1.4f : 1f) * k)) g.DrawPath(pen, path);
            }
        }

        // A soft inner card (the strip cells, the drawer sections); hot lights its edge.
        public static void Card(Graphics g, RectangleF r, float radius, float k, Color accent, bool hot)
        {
            using (var path = Rounded(r, radius))
            {
                using (var b = Vertical(r, Color.FromArgb(hot ? 30 : 18, 255, 255, 255), Color.FromArgb(hot ? 14 : 6, 255, 255, 255))) g.FillPath(b, path);
                using (var pen = new Pen(hot ? A(200, accent) : Color.FromArgb(34, 255, 255, 255), (hot ? 1.3f : 1f) * k)) g.DrawPath(pen, path);
            }
        }

        // A card in one solid colour: a slight top-to-bottom shade of it, a glossy highlight over the
        // top, and a neon rim in the same colour. hot lights it a little.
        // A coloured card in the matched-neon style (the user picked it on 2026-12-29, then asked for it
        // bolder the same day, like their neon HTML): a thick bright neon edge of its colour with a strong
        // glow round it, a bright shade of the same colour at the top running deep at the bottom, an inner
        // glow and a glassy gloss. Hot (under the mouse): the glow grows and the inside lifts.
        public static void SolidCard(Graphics g, RectangleF r, float radius, float k, Color c, bool hot)
        {
            NeonCard(g, r, radius, k, Neon(c), c, hot);
        }

        // The neon edge for a colour: same hue, light (greys stay soft).
        public static Color Neon(Color c)
        {
            // Softened on 2026-12-29 ("royal jewel", mockup 23): the user found the full-saturation
            // greens and cyans hard on the eyes, so the edge is the same hue, moderately saturated.
            float h = c.GetHue(), s = c.GetSaturation();
            return FromHsl(h, s < 0.2f ? Math.Max(s, 0.25f) : Math.Min(0.78f, 0.25f + s * 0.6f), s < 0.2f ? 0.72f : 0.62f, c.A);
        }

        // The deep jewel shade a card is filled with (emerald, royal blue, amethyst, ruby, amber...):
        // the colour's hue, a moderate saturation and a low lightness, whatever colour came in.
        public static Color Jewel(Color c)
        {
            float h = c.GetHue(), s = c.GetSaturation(), l = c.GetBrightness();
            if (s < 0.12f) return Mix(c, Color.Black, 0.3f);
            return FromHsl(h, Math.Max(0.45f, Math.Min(0.75f, s)), Math.Max(0.18f, Math.Min(0.27f, l * 0.68f)), c.A); // darker on 2027-01-02 (the user: like mockup 26)
        }

        static Color FromHsl(float h, float s, float l, int alpha)
        {
            float q = l < 0.5f ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
            Func<float, int> ch = t =>
            {
                t = (t % 1 + 1) % 1;
                float v = t < 1f / 6 ? p + (q - p) * 6 * t : t < 0.5f ? q : t < 2f / 3 ? p + (q - p) * (2f / 3 - t) * 6 : p;
                return Math.Max(0, Math.Min(255, (int)Math.Round(v * 255)));
            };
            float hh = h / 360f;
            return Color.FromArgb(alpha, ch(hh + 1f / 3), ch(hh), ch(hh - 1f / 3));
        }

        public static void NeonCard(Graphics g, RectangleF r, float radius, float k, Color edge, Color inside, bool hot)
        {
            // The glow outside the edge, fading out (about half the 2.3.12 glow since the royal-jewel change).
            for (int i = 4; i >= 1; i--)
            {
                float o = i * 1.1f * k;
                StrokeRounded(g, RectangleF.Inflate(r, o, o), radius + o, A((int)((hot ? 62 : 38) * (5 - i) / 4f), edge), 1.6f * k);
            }
            using (var path = Rounded(r, radius))
            {
                // A deep jewel shade of the colour, darker at the bottom, so white text reads easily.
                var jewel = Jewel(inside);
                var top = hot ? Lighten(jewel, 0.07f) : jewel;
                using (var b = new LinearGradientBrush(RectangleF.Inflate(r, 1, 1), top, Mix(jewel, Color.Black, 0.66f), LinearGradientMode.ForwardDiagonal))
                    g.FillPath(b, path);
                var state = g.Save();
                g.SetClip(path);
                // A soft inner glow along the edge, and the glassy gloss over the top.
                using (var pen = new Pen(A(hot ? 70 : 46, edge), 4f * k)) g.DrawPath(pen, path);
                var gloss = new RectangleF(r.X, r.Y, r.Width, Math.Min(r.Height * 0.46f, 44 * k));
                using (var b = Vertical(gloss, Color.FromArgb(hot ? 62 : 46, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))) g.FillRectangle(b, gloss);
                using (var pen = new Pen(Color.FromArgb(90, 255, 255, 255), 1f * k)) g.DrawLine(pen, r.X + radius, r.Y + 1.6f * k, r.Right - radius, r.Y + 1.6f * k);
                g.Restore(state);
                using (var pen = new Pen(hot ? Lighten(edge, 0.2f) : edge, 1.6f * k)) g.DrawPath(pen, path);
            }
        }

        public static RectangleF Circle(PointF c, float r) { return new RectangleF(c.X - r, c.Y - r, 2 * r, 2 * r); }
    }
}
