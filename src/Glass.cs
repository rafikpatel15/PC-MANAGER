using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace PCManager
{
    // ------------------------------------------------------------ v3 glass --
    // System Monitor v3's "Gadget" look, shared by the widget's faces: a silver bezel round blue
    // glass with a gloss over its top, a dark navy title band, pastel section panels, recessed navy
    // tracks, and the LED volume meter. Mini draws its frame and meter with it; Full (stage 2) adds
    // the section panels. Sizes are in units, times k (the display scaling times the widget's size).
    static class V3Glass
    {
        public const float Bezel = 4, OuterRadius = 13, InnerRadius = 10;

        // Text colours, as v3 has them: white and cyan on the navy band and the tracks, dark ink on
        // the pastel panels.
        public static readonly Color Cyan = Color.FromArgb(125, 238, 255),
            Ink = Color.FromArgb(10, 18, 32), InkSoft = Color.FromArgb(28, 48, 74), TextShadow = Color.FromArgb(200, 0, 0, 0);

        static Color C(int r, int g, int b) { return Color.FromArgb(r, g, b); }

        public static Color Darken(Color c, float amount)
        {
            return Color.FromArgb(c.A, (int)(c.R * (1 - amount)), (int)(c.G * (1 - amount)), (int)(c.B * (1 - amount)));
        }

        static LinearGradientBrush Gradient(RectangleF r, Color[] colors, float[] positions)
        {
            var b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, Math.Max(1, r.Width), r.Height + 2), colors[0], colors[colors.Length - 1], LinearGradientMode.Vertical);
            b.InterpolationColors = new ColorBlend { Colors = colors, Positions = positions };
            return b;
        }

        // The whole frame in r (pixels): the silver bezel, the blue glass inside it, a navy title band
        // bandH pixels tall across its top (none when 0), and the gloss over the top of it all.
        // Returns the glass's rectangle.
        public static RectangleF Frame(Graphics g, RectangleF r, float k, float bandH)
        {
            var outer = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            using (var path = Gfx.Rounded(outer, OuterRadius * k))
            {
                using (var silver = Gradient(outer, new[] { C(248, 250, 252), C(200, 207, 216), C(158, 168, 181), C(214, 220, 228) }, new[] { 0f, 0.25f, 0.75f, 1f }))
                    g.FillPath(silver, path);
                using (var pen = new Pen(Color.FromArgb(220, 60, 70, 86), 1f)) g.DrawPath(pen, path);
            }
            // A bright bevel along the top of the bezel.
            Highlight(g, outer, OuterRadius * k, 200);

            float b = Bezel * k;
            var inner = new RectangleF(outer.X + b, outer.Y + b, outer.Width - 2 * b, outer.Height - 2 * b);
            using (var path = Gfx.Rounded(inner, InnerRadius * k))
            {
                using (var glass = Gradient(inner, new[] { C(132, 178, 222), C(84, 136, 192), C(64, 114, 172), C(78, 128, 184) }, new[] { 0f, 0.35f, 0.85f, 1f }))
                    g.FillPath(glass, path);
                var state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                if (bandH > 0)
                {
                    var band = new RectangleF(inner.X, inner.Y, inner.Width, bandH);
                    using (var bb = Gradient(band, new[] { C(70, 88, 118), C(22, 32, 52) }, new[] { 0f, 1f })) g.FillRectangle(bb, band);
                    using (var shine = new Pen(Color.FromArgb(70, 255, 255, 255), 1f)) g.DrawLine(shine, band.X, band.Y + 1, band.Right, band.Y + 1);
                    using (var line = new Pen(Color.FromArgb(180, 10, 18, 32), 1f)) g.DrawLine(line, band.X, band.Bottom, band.Right, band.Bottom);
                    // The glass catches the light just under the band.
                    using (var lip = new Pen(Color.FromArgb(60, 255, 255, 255), 1f)) g.DrawLine(lip, band.X, band.Bottom + 1, band.Right, band.Bottom + 1);
                }
                var gloss = new RectangleF(inner.X, inner.Y, inner.Width, Math.Min(inner.Height * 0.45f, 80 * k));
                using (var gb = Gfx.Vertical(gloss, Color.FromArgb(75, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))) g.FillRectangle(gb, gloss);
                g.Restore(state);
                using (var pen = new Pen(Color.FromArgb(170, 22, 40, 70), 1f)) g.DrawPath(pen, path);
            }
            return inner;
        }

        // The Full monitor's frame in the matched-neon style (the user picked it on 2026-12-29): deep
        // navy glass with a cyan neon edge and its glow, a faint gloss, and a thin cyan line under the
        // title band. Replaces the silver bezel and blue glass of Frame for the Full face.
        public static readonly Color NeonFrameEdge = Color.FromArgb(91, 127, 224); // royal blue since 2026-12-29 (was cyan 47,214,255)
        public static void NeonFrame(Graphics g, RectangleF r, float k, float bandH)
        {
            var fr = RectangleF.Inflate(r, -2.6f * k, -2.6f * k);
            float radius = OuterRadius * k;
            for (int i = 2; i >= 1; i--)
                Gfx.StrokeRounded(g, RectangleF.Inflate(fr, i * 1.1f * k, i * 1.1f * k), radius + i * 1.1f * k, Gfx.A(i == 1 ? 70 : 32, NeonFrameEdge), 1.4f * k);
            using (var path = Gfx.Rounded(fr, radius))
            {
                using (var fill = Gradient(fr, new[] { C(16, 24, 56), C(10, 15, 36), C(6, 9, 20) }, new[] { 0f, 0.45f, 1f })) g.FillPath(fill, path);
                var state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                using (var pen = new Pen(Gfx.A(40, NeonFrameEdge), 5f * k)) g.DrawPath(pen, path);
                var gloss = new RectangleF(fr.X, fr.Y, fr.Width, Math.Min(fr.Height * 0.3f, 70 * k));
                using (var gb = Gfx.Vertical(gloss, Color.FromArgb(22, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))) g.FillRectangle(gb, gloss);
                if (bandH > 0)
                {
                    float y = r.Y + Bezel * k + bandH;
                    using (var b = Gfx.Horizontal(new RectangleF(fr.X, y - 1, fr.Width, 2), Gfx.A(0, NeonFrameEdge), Gfx.A(70, NeonFrameEdge), Gfx.A(0, NeonFrameEdge)))
                        g.FillRectangle(b, fr.X + 8 * k, y, fr.Width - 16 * k, Math.Max(1, k));
                }
                g.Restore(state);
                using (var pen = new Pen(NeonFrameEdge, 1.6f * k)) g.DrawPath(pen, path);
            }
        }

        // A 1px light line just inside the top half of a rounded shape (a bevel).
        public static void Highlight(Graphics g, RectangleF r, float radius, int alpha)
        {
            var inner = new RectangleF(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
            using (var path = Gfx.Rounded(inner, Math.Max(1, radius - 1)))
            using (var pen = new Pen(Color.FromArgb(alpha, 255, 255, 255), 1f))
            {
                var state = g.Save();
                g.SetClip(new RectangleF(r.X, r.Y, r.Width, r.Height / 2), CombineMode.Intersect);
                g.DrawPath(pen, path);
                g.Restore(state);
            }
        }

        // A section's panel: a light pastel of its tint so dark text stays crisp, with a bevel and a
        // darker outline of the same hue (v3's section panels, for the Full face).
        public static void Panel(Graphics g, RectangleF r, float k, Color tint)
        {
            float radius = 6 * k;
            using (var path = Gfx.Rounded(r, radius))
            {
                using (var b = Gradient(r, new[] { Gfx.Lighten(tint, 0.78f), Gfx.Lighten(tint, 0.52f), Gfx.Lighten(tint, 0.38f) }, new[] { 0f, 0.45f, 1f }))
                    g.FillPath(b, path);
                using (var pen = new Pen(Gfx.A(230, Darken(tint, 0.45f)), 1f)) g.DrawPath(pen, path);
            }
            Highlight(g, r, radius, 190);
        }

        // A recessed navy panel (behind the graphs and the meter), with a light edge along its
        // bottom as if it were set into the glass.
        public static void Track(Graphics g, RectangleF r, float k)
        {
            float radius = 4 * k;
            using (var path = Gfx.Rounded(r, radius))
            {
                using (var b = Gradient(r, new[] { C(8, 20, 42), C(14, 34, 64), C(10, 26, 50) }, new[] { 0f, 0.6f, 1f })) g.FillPath(b, path);
                using (var pen = new Pen(Color.FromArgb(220, 6, 14, 30), 1f)) g.DrawPath(pen, path);
            }
            using (var pen = new Pen(Color.FromArgb(90, 255, 255, 255), 1f))
                g.DrawLine(pen, r.X + radius, r.Bottom + 1, r.Right - radius, r.Bottom + 1);
        }

        // A coloured card sitting on the glass: a soft navy shadow under it. Drawn before the card.
        public static void CardShadow(Graphics g, RectangleF r, float radius, float k)
        {
            using (var path = Gfx.Rounded(new RectangleF(r.X + 0.5f * k, r.Y + 2f * k, r.Width, r.Height), radius))
            using (var b = new SolidBrush(Color.FromArgb(70, 6, 18, 44))) g.FillPath(b, path);
            using (var path = Gfx.Rounded(new RectangleF(r.X - 0.5f * k, r.Y + 1f * k, r.Width + 1f * k, r.Height + 0.5f * k), radius + 0.5f * k))
            using (var b = new SolidBrush(Color.FromArgb(55, 6, 18, 44))) g.FillPath(b, path);
        }

        // ...and a thin dark rim round it, drawn after, so its edge stays crisp on the light glass.
        public static void CardRim(Graphics g, RectangleF r, float radius, float k)
        {
            using (var path = Gfx.Rounded(RectangleF.Inflate(r, 0.5f * k, 0.5f * k), radius + 0.5f * k))
            using (var pen = new Pen(Color.FromArgb(150, 8, 24, 52), 1f)) g.DrawPath(pen, path);
        }

        // Text with v3's drop shadow, for the title band.
        public static float ShadowText(Graphics g, string s, Font f, Color c, float x, float y, float k)
        {
            Gfx.Text(g, s, f, TextShadow, x + k, y + k);
            return Gfx.Text(g, s, f, c, x, y);
        }

        public static void ShadowTextFit(Graphics g, string s, Font f, Color c, float x, float y, float maxWidth, float k)
        {
            Gfx.TextFit(g, s, f, TextShadow, x + k, y + k, maxWidth);
            Gfx.TextFit(g, s, f, c, x, y, maxWidth);
        }

        // The speaker glyph (Segoe MDL2 Assets): muted, or 0 to 3 sound waves for the volume.
        public static string SpeakerGlyph(bool available, bool muted, float volume)
        {
            return !available || muted ? "" : volume <= 0.004f ? "" : volume < 0.34f ? "" : volume < 0.67f ? "" : "";
        }

        // ---- the title band ----------------------------------------------------------------
        public const string HideGlyph = "\uE921", DownloadsGlyph = "\uE896", TodayGlyph = "\uE9D2", ToolsGlyph = "\uE713";
        public const string PowerGlyph = "";

        // Full's top bar beads (the user picked these on 2026-12-27): a dark glass centre inside a
        // bright neon ring of the bead's own colour that glows outward, and a white glyph. Hot
        // brightens the ring and its glow, down dims them, lit adds a thin white rim inside.
        public static readonly Color NeonCyan = Color.FromArgb(46, 230, 255), NeonPink = Color.FromArgb(255, 79, 163),
            NeonViolet = Color.FromArgb(168, 120, 255), NeonRed = Color.FromArgb(255, 74, 92);

        public static void NeonBead(Graphics g, RectangleF r, float k, Color ring, string glyph, float glyphShare, bool isHot, bool down, bool lit)
        {
            float power = down ? 0.55f : isHot || lit ? 1.35f : 1f;
            var core = RectangleF.Inflate(r, -1.6f * k, -1.6f * k);
            // The outer glow: widening, fading rings of its colour.
            for (int i = 4; i >= 1; i--)
            {
                int a = (int)Math.Min(255, (14 + 10 * (4 - i)) * power);
                using (var pen = new Pen(Gfx.A(a, ring), (1.6f + i * 1.25f) * k)) g.DrawEllipse(pen, core);
            }
            // The dark glass centre, lighter at the top left.
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(core);
                using (var b = new PathGradientBrush(path))
                {
                    b.CenterPoint = new PointF(core.X + core.Width * 0.38f, core.Y + core.Height * 0.3f);
                    b.CenterColor = down ? Color.FromArgb(30, 40, 64) : isHot ? Color.FromArgb(58, 74, 112) : Color.FromArgb(44, 59, 92);
                    b.SurroundColors = new[] { Color.FromArgb(13, 20, 38) };
                    g.FillPath(b, path);
                }
                // A faint tint of the ring's colour inside, and a small gloss at the top.
                using (var b = new SolidBrush(Gfx.A(isHot ? 40 : 24, ring))) g.FillPath(b, path);
                var state = g.Save();
                g.SetClip(path);
                var gloss = new RectangleF(core.X + core.Width * 0.22f, core.Y + core.Height * 0.06f, core.Width * 0.56f, core.Height * 0.32f);
                using (var b = Gfx.Vertical(gloss, Color.FromArgb(down ? 30 : 70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)))
                using (var gp = new GraphicsPath())
                {
                    gp.AddEllipse(gloss);
                    g.FillPath(b, gp);
                }
                g.Restore(state);
            }
            // The neon ring: its colour, with a lighter hot line along it.
            Color bright = down ? Gfx.Mix(ring, Color.Black, 0.3f) : isHot || lit ? Gfx.Lighten(ring, 0.25f) : ring;
            using (var pen = new Pen(bright, 2.4f * k)) g.DrawEllipse(pen, core);
            using (var pen = new Pen(Gfx.A(down ? 90 : 170, Gfx.Lighten(ring, 0.6f)), 0.8f * k)) g.DrawEllipse(pen, core);
            if (lit) using (var pen = new Pen(Color.FromArgb(200, 255, 255, 255), 1f * k)) g.DrawEllipse(pen, RectangleF.Inflate(core, -2.6f * k, -2.6f * k));
            // The white glyph, with a faint glow of the ring's colour behind it.
            float px = core.Height * glyphShare;
            Gfx.Icon(g, glyph, new RectangleF(core.X, core.Y + 0.4f * k, core.Width, core.Height), Gfx.A(down ? 60 : 120, ring), px * 1.06f);
            var ink = down ? Color.FromArgb(210, 220, 230) : Color.White;
            Gfx.Icon(g, glyph, new RectangleF(core.X - 0.2f * k, core.Y, core.Width, core.Height), ink, px);
            Gfx.Icon(g, glyph, new RectangleF(core.X + 0.2f * k, core.Y, core.Width, core.Height), ink, px);
        }

    }

}
