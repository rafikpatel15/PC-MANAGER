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
        public static readonly Color Cyan = Color.FromArgb(125, 238, 255), BandSoft = Color.FromArgb(185, 205, 230),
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

        // ---- the LED volume meter -------------------------------------------------------------
        // LED colours: green, then yellow, then red towards full.
        public static Color MeterColor(float f)
        {
            Color gr = C(50, 220, 110), yl = C(255, 212, 60), rd = C(255, 78, 70);
            return f < 0.6f ? Gfx.Mix(gr, yl, f / 0.6f * 0.35f) : f < 0.85f ? Gfx.Mix(gr, yl, 0.35f + (f - 0.6f) / 0.25f * 0.65f) : Gfx.Mix(yl, rd, (f - 0.85f) / 0.15f);
        }

        public static readonly Color SpeakerColor = C(120, 200, 255), MutedColor = C(255, 110, 100);

        // The speaker glyph (Segoe MDL2 Assets): muted, or 0 to 3 sound waves for the volume.
        public static string SpeakerGlyph(bool available, bool muted, float volume)
        {
            return !available || muted ? "" : volume <= 0.004f ? "" : volume < 0.34f ? "" : volume < 0.67f ? "" : "";
        }

        // How many segments a bar w pixels wide gets (about one per 6 units, as v3's 24 in its bar).
        public static int Segments(float w, float k) { return Math.Max(12, (int)Math.Round(w / (6.2f * k))); }

        // ---- the title band, shared by both faces --------------------------------------------
        // The header buttons are glossy beads in their own colours, light at the top left and deep
        // at the bottom right: the player violet into pink, Power coral into red.
        public static readonly Color[] MusicBead = { C(178, 110, 255), C(150, 70, 240), C(232, 60, 160) };
        public static readonly Color[] PowerBead = { C(255, 150, 112), C(250, 92, 76), C(206, 34, 52) };
        // The other beads of the band: the face switch cyan into blue, PC tools amber into brown,
        // Today amber into orange.
        public static readonly Color[] FaceBead = { C(110, 230, 255), C(30, 170, 240), C(30, 90, 220) };
        public static readonly Color[] ToolsBead = { C(255, 200, 120), C(240, 150, 50), C(190, 100, 20) };
        // The Downloads bead: orange, pink and violet, always in colour (the user picked it on 2026-12-27).
        public static readonly Color[] DownloadsBead = { C(255, 176, 58), C(240, 69, 142), C(122, 74, 224) };
        public static readonly Color[] TodayBead = { C(255, 225, 120), C(255, 175, 40), C(235, 110, 20) };
        // Every bead at rest: steel blue, a little lighter than the band.
        public static readonly Color[] PlainBead = { C(150, 190, 235), C(78, 128, 196), C(40, 74, 140) };
        public const string FullGlyph = "\uE740", MiniGlyph = "\uE73F", HideGlyph = "\uE921", DownloadsGlyph = "\uE896", TodayGlyph = "\uE9D2", ToolsGlyph = "\uE713";
        public const string MusicGlyph = "", PowerGlyph = "";

        // A bead in r: hot (under the mouse) brightens it, down (pressed) deepens it, lit (its
        // pop-out is open) rings it in white.
        public static void Bead(Graphics g, RectangleF r, float k, bool music, bool isHot, bool down, bool lit)
        {
            Bead(g, r, k, music ? MusicBead : PowerBead, music ? MusicGlyph : PowerGlyph, music ? 0.595f : 0.548f, isHot, down, lit);
        }

        // Any bead: its three colours (light, middle, deep), its glyph and the glyph's size (a share
        // of the bead's height).
        public static void Bead(Graphics g, RectangleF r, float k, Color[] c, string glyph, float glyphShare, bool isHot, bool down, bool lit)
        {
            // All beads wear one calm steel blue, so they don't compete with the cards; a bead takes
            // its own colour only for a state: lit (its pop-out open), or Power under the mouse (red).
            if (!lit && !(isHot && c == PowerBead) && c != DownloadsBead) c = PlainBead;
            float lift = down ? -0.18f : isHot ? 0.16f : 0;
            Func<Color, Color> tone = x => lift >= 0 ? Gfx.Lighten(x, lift) : Gfx.Mix(x, Color.Black, -lift);
            Color top = tone(c[0]), mid = tone(c[1]), bottom = tone(c[2]);

            // A soft glow round it in its own colour (stronger while hot or lit).
            int glowA = lit ? 120 : isHot ? 95 : 55;
            using (var pen = new Pen(Gfx.A(glowA, mid), (lit ? 4.5f : 3.4f) * k)) g.DrawEllipse(pen, RectangleF.Inflate(r, 0.6f * k, 0.6f * k));
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(r);
                using (var b = new LinearGradientBrush(new PointF(r.X - 1, r.Y - 1), new PointF(r.Right + 1, r.Bottom + 1), top, bottom))
                {
                    b.InterpolationColors = new ColorBlend { Colors = new[] { top, mid, bottom }, Positions = new[] { 0f, 0.45f, 1f } };
                    g.FillPath(b, path);
                }
                // A glossy highlight over its top half.
                var state = g.Save();
                g.SetClip(path);
                var gloss = new RectangleF(r.X + r.Width * 0.14f, r.Y + r.Height * 0.04f, r.Width * 0.72f, r.Height * 0.5f);
                using (var b = Gfx.Vertical(gloss, Color.FromArgb(down ? 50 : 105, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)))
                using (var gp = new GraphicsPath())
                {
                    gp.AddEllipse(gloss);
                    g.FillPath(b, gp);
                }
                g.Restore(state);
                using (var pen = new Pen(Gfx.A(150, Gfx.Lighten(top, 0.4f)), 0.9f * k)) g.DrawPath(pen, path);
            }
            if (lit) using (var pen = new Pen(Color.FromArgb(235, 255, 255, 255), 1.4f * k)) g.DrawEllipse(pen, RectangleF.Inflate(r, 2.4f * k, 2.4f * k));
            // The white glyph, drawn twice a hair apart so it reads bolder, over a faint shadow.
            float px = r.Height * glyphShare;
            Gfx.Icon(g, glyph, new RectangleF(r.X, r.Y + 0.8f * k, r.Width, r.Height), Color.FromArgb(80, 40, 0, 30), px);
            Gfx.Icon(g, glyph, new RectangleF(r.X - 0.25f * k, r.Y, r.Width, r.Height), Color.White, px);
            Gfx.Icon(g, glyph, new RectangleF(r.X + 0.25f * k, r.Y, r.Width, r.Height), Color.White, px);
        }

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

        // The play/pause button at the start of the band (units across).
        public const float PlayD = 18;

        // Where that button sits, in pixels, for a band starting at left on the line cy.
        public static RectangleF PlayButton(float left, float cy, float k)
        {
            return new RectangleF(left, cy - PlayD / 2 * k, PlayD * k, PlayD * k);
        }

        // What the player is playing, across the band from left to right (pixels) on the line cy:
        // a round play/pause button in the music bead's colours, then the song in bold and its
        // artist in cyan after it; dimmer when paused (or stopped part way); a quiet "No music
        // playing" when nothing is loaded. btnHot lights the button; hot (the mouse over the text)
        // lights it and puts a faint pill behind it (it opens the player); hotRight is where the
        // text ended last time, for that pill. Returns where the text ends now (pixels).
        public static float NowPlaying(Graphics g, Player p, float left, float right, float cy, float k,
                                       Font none, Font title, Font dot, Font artist, bool hot, float hotRight, bool btnHot = false)
        {
            var info = p.NowInfo;
            if (info == null)
            {
                float iconW = 14 * k, mx = left + iconW + 7 * k;
                if (hot && hotRight > left)
                    Gfx.FillRounded(g, new RectangleF(left - 5 * k, cy - 10 * k, hotRight - left + 10 * k, 20 * k), 10 * k, Color.FromArgb(34, 255, 255, 255));
                Gfx.Icon(g, MusicGlyph, new RectangleF(left, cy - iconW / 2, iconW, iconW), Gfx.A(hot ? 230 : 160, BandSoft), 11.5f * k);
                string msg = "No music playing";
                ShadowTextFit(g, msg, none, hot ? Color.White : BandSoft, mx, cy - none.GetHeight(g) / 2, right - mx, k);
                return mx + Math.Min(Gfx.Measure(g, msg, none), right - mx);
            }
            bool playing = p.NowState == PlayState.Playing;
            var btn = PlayButton(left, cy, k);
            float tx = btn.Right + 7 * k, room = right - tx;
            if (hot && hotRight > tx)
                Gfx.FillRounded(g, new RectangleF(tx - 5 * k, cy - 10 * k, hotRight - tx + 10 * k, 20 * k), 10 * k, Color.FromArgb(34, 255, 255, 255));
            PlayPause(g, btn, k, playing, btnHot);
            // v3's two-tone title: the song in white, a soft dot, the artist in cyan; each with a
            // drop shadow. Dimmer while paused.
            Color titleC = playing || hot ? Color.White : Color.FromArgb(205, 225, 235, 245);
            Color artistC = playing || hot ? Cyan : Gfx.A(185, Cyan);
            string song = string.IsNullOrEmpty(info.Title) ? "Unknown title" : info.Title;
            float tw = Math.Min(Gfx.Measure(g, song, title), room);
            ShadowTextFit(g, song, title, titleC, tx, cy - title.GetHeight(g) / 2, room, k);
            float end = tx + tw;
            if (!string.IsNullOrEmpty(info.Artist) && room - tw > 40 * k)
            {
                float dx = tx + tw + 4 * k;
                float dw = Gfx.Text(g, "•", dot, Color.FromArgb(150, 190, 215, 240), dx, cy - dot.GetHeight(g) / 2 + 0.5f * k);
                float ax = dx + dw + 5 * k, aroom = right - ax;
                ShadowTextFit(g, info.Artist, artist, artistC, ax, cy - artist.GetHeight(g) / 2 + 0.5f * k, aroom, k);
                end = ax + Math.Min(Gfx.Measure(g, info.Artist, artist), aroom);
            }
            return end;
        }

        // The band's round button in the music bead's violet-pink, glossy: two bars while it plays
        // (click to pause), a triangle while it doesn't (click to play). hot brightens it.
        static void PlayPause(Graphics g, RectangleF r, float k, bool playing, bool hot)
        {
            var c = MusicBead;
            float lift = hot ? 0.16f : 0;
            Color top = Gfx.Lighten(c[0], lift), mid = Gfx.Lighten(c[1], lift), bottom = Gfx.Lighten(c[2], lift);
            using (var pen = new Pen(Gfx.A(hot ? 95 : 55, mid), 3f * k)) g.DrawEllipse(pen, RectangleF.Inflate(r, 0.5f * k, 0.5f * k));
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(r);
                using (var b = new LinearGradientBrush(new PointF(r.X - 1, r.Y - 1), new PointF(r.Right + 1, r.Bottom + 1), top, bottom))
                {
                    b.InterpolationColors = new ColorBlend { Colors = new[] { top, mid, bottom }, Positions = new[] { 0f, 0.45f, 1f } };
                    g.FillPath(b, path);
                }
                var state = g.Save();
                g.SetClip(path);
                var gloss = new RectangleF(r.X + r.Width * 0.14f, r.Y + r.Height * 0.04f, r.Width * 0.72f, r.Height * 0.5f);
                using (var b = Gfx.Vertical(gloss, Color.FromArgb(100, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)))
                using (var gp = new GraphicsPath())
                {
                    gp.AddEllipse(gloss);
                    g.FillPath(b, gp);
                }
                g.Restore(state);
                using (var pen = new Pen(Gfx.A(150, Gfx.Lighten(top, 0.4f)), 0.9f * k)) g.DrawPath(pen, path);
            }
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, s = r.Width;
            using (var b = new SolidBrush(Color.White))
            {
                if (playing)
                {
                    float bw = s * 0.13f, bh = s * 0.42f, gap = s * 0.11f;
                    Gfx.FillRounded(g, new RectangleF(cx - gap / 2 - bw, cy - bh / 2, bw, bh), bw / 3, Color.White);
                    Gfx.FillRounded(g, new RectangleF(cx + gap / 2, cy - bh / 2, bw, bh), bw / 3, Color.White);
                }
                else
                {
                    float h = s * 0.44f, w = h * 0.88f, x0 = cx - w * 0.38f;
                    g.FillPolygon(b, new[] { new PointF(x0, cy - h / 2), new PointF(x0 + w, cy), new PointF(x0, cy + h / 2) });
                }
            }
        }
    }

    // v3's LED volume meter, split so it can redraw ~30 times a second for next to nothing:
    // DrawStill draws what only changes with the volume, the mute or the mouse (the speaker
    // button, the segments dim up to the volume and dark past it), to be kept in the face's cached
    // layer; DrawLive draws over that what follows the sound: the segments lit up to the level (on
    // a beat they jump taller and brighter), the falling peak mark, the handle at the volume and
    // the rings pulsing out of the speaker on a beat. The lit segments are pre-drawn strips, one
    // per step of the beat, so a frame is a few bitmap copies. Owned by one face, on the UI thread.
    sealed class LedMeter : IDisposable
    {
        const int BeatSteps = 8;
        readonly Bitmap[] lit = new Bitmap[BeatSteps + 1];
        RectangleF spriteBar;   // the bar the strips were drawn for, and at what scale
        float spriteK;
        Point spriteAt;         // where the strips' top left goes on the face (pixels)

        static void Layout(RectangleF bar, float k, out int n, out float gap, out float segW)
        {
            n = V3Glass.Segments(bar.Width, k);
            gap = 1.5f * k;
            segW = (bar.Width - (n - 1) * gap) / n;
        }

        // The speaker button and the still segments.
        public void DrawStill(Graphics g, RectangleF speaker, RectangleF bar, float k, bool available, bool muted, float volume, bool speakerHot, bool speakerDown)
        {
            var sc = muted || !available ? V3Glass.MutedColor : V3Glass.SpeakerColor;
            int alpha = speakerDown ? 230 : speakerHot ? 200 : 110;
            using (var b = new SolidBrush(Color.FromArgb(alpha, 6, 14, 30))) g.FillEllipse(b, speaker);
            if (speakerHot || speakerDown || muted)
                using (var pen = new Pen(Color.FromArgb(muted && !speakerHot ? 140 : 200, sc), 1f)) g.DrawEllipse(pen, speaker);
            Gfx.Icon(g, V3Glass.SpeakerGlyph(available, muted, volume), new RectangleF(speaker.X, speaker.Y + (speakerDown ? 0.5f * k : 0), speaker.Width, speaker.Height),
                     speakerHot ? Gfx.Lighten(sc, 0.3f) : sc, speaker.Height * 0.62f);

            int n; float gap, segW;
            Layout(bar, k, out n, out gap, out segW);
            float vol = available ? volume : 0;
            for (int i = 0; i < n; i++)
            {
                float f = (i + 0.5f) / n;
                var seg = new RectangleF(bar.X + i * (segW + gap), bar.Y, segW, bar.Height);
                using (var b = new SolidBrush(f <= vol ? Color.FromArgb(muted ? 45 : 95, V3Glass.MeterColor(f)) : Color.FromArgb(22, 255, 255, 255))) g.FillRectangle(b, seg);
            }
        }

        // The live part; clip (the track) keeps the rings and the jump inside it.
        public void DrawLive(Graphics g, RectangleF clip, RectangleF speaker, RectangleF bar, float k, bool available, bool muted, float volume,
                             float level, float peakHold, float beat, bool barHot)
        {
            int n; float gap, segW;
            Layout(bar, k, out n, out gap, out segW);
            var state = g.Save();
            g.SetClip(clip, CombineMode.Intersect);

            // The lit segments: a copy of the strip for this beat, cut just past the last lit one.
            int nLit = Math.Max(0, Math.Min(n, (int)Math.Floor(level * n + 0.5f)));
            if (nLit > 0)
            {
                Sprites(bar, k, n, gap, segW);
                var strip = lit[Math.Max(0, Math.Min(BeatSteps, (int)Math.Round(beat * BeatSteps)))];
                int right = (int)Math.Ceiling(bar.X + nLit * (segW + gap) - gap + 1.35f * k) - spriteAt.X;
                right = Math.Min(strip.Width, right);
                if (right > 0)
                {
                    var im = g.InterpolationMode;
                    var po = g.PixelOffsetMode;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.None;
                    g.DrawImage(strip, new Rectangle(spriteAt.X, spriteAt.Y, right, strip.Height), new Rectangle(0, 0, right, strip.Height), GraphicsUnit.Pixel);
                    g.InterpolationMode = im;
                    g.PixelOffsetMode = po;
                }
            }
            // The peak mark, when it's above the lit ones.
            int peakSeg = peakHold > 0.01f ? Math.Min(n - 1, (int)(peakHold * n)) : -1;
            if (peakSeg >= nLit)
                using (var b = new SolidBrush(Gfx.Lighten(V3Glass.MeterColor((peakSeg + 0.5f) / n), 0.3f)))
                    g.FillRectangle(b, new RectangleF(bar.X + peakSeg * (segW + gap), bar.Y, segW, bar.Height));

            // The handle at the volume, a little wider under the mouse.
            if (available)
            {
                float hw = (barHot ? 4 : 3) * k, hx = bar.X + bar.Width * Math.Max(0, Math.Min(1, volume));
                var handle = new RectangleF(hx - hw / 2, bar.Y - 3 * k, hw, bar.Height + 6 * k);
                using (var path = Gfx.Rounded(handle, hw / 2))
                {
                    using (var b = new SolidBrush(muted ? Color.FromArgb(170, 180, 195) : Color.White)) g.FillPath(b, path);
                    using (var pen = new Pen(Color.FromArgb(200, 6, 14, 30), 1f)) g.DrawPath(pen, path);
                }
            }

            // A beat: rings pulse out of the speaker, like a drum skin being hit.
            if (beat > 0)
                for (int i = 0; i < 2; i++)
                {
                    float grow = (1 - beat) * (5 + i * 4) * k + i * 2 * k + 0.6f * k;
                    using (var pen = new Pen(Color.FromArgb((int)(beat * (i == 0 ? 230 : 130)), V3Glass.MeterColor(level * 0.9f)), (2 - i * 0.6f) * k))
                        g.DrawEllipse(pen, RectangleF.Inflate(speaker, grow, grow));
                }
            g.Restore(state);
        }

        // The lit strips, one per beat step: every segment lit, with its glow, taller and brighter
        // with the beat. Drawn again only when the bar moves or the scale changes.
        void Sprites(RectangleF bar, float k, int n, float gap, float segW)
        {
            if (lit[0] != null && bar == spriteBar && Math.Abs(k - spriteK) < 0.0001f) return;
            Free();
            spriteBar = bar;
            spriteK = k;
            float mx = 1.2f * k + 1, my = 2.5f * k + 1.2f * k + 1;
            spriteAt = new Point((int)Math.Floor(bar.X - mx), (int)Math.Floor(bar.Y - my));
            int w = (int)Math.Ceiling(bar.Right + mx) - spriteAt.X, h = (int)Math.Ceiling(bar.Bottom + my) - spriteAt.Y;
            for (int s = 0; s <= BeatSteps; s++)
            {
                float beat = s / (float)BeatSteps;
                var bmp = new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    Gfx.Prepare(g);
                    g.TranslateTransform(-spriteAt.X, -spriteAt.Y);
                    for (int i = 0; i < n; i++)
                    {
                        var c = V3Glass.MeterColor((i + 0.5f) / n);
                        var seg = RectangleF.Inflate(new RectangleF(bar.X + i * (segW + gap), bar.Y, segW, bar.Height), 0, beat * 2.5f * k);
                        var on = Gfx.Lighten(c, beat * 0.45f);
                        using (var glow = new SolidBrush(Color.FromArgb(70 + (int)(beat * 80), c)))
                            g.FillRectangle(glow, RectangleF.Inflate(seg, 1.2f * k, 1.2f * k));
                        using (var b = new LinearGradientBrush(new RectangleF(seg.X, seg.Y - 1, seg.Width, seg.Height + 2), Gfx.Lighten(on, 0.35f), on, LinearGradientMode.Vertical))
                            g.FillRectangle(b, seg);
                    }
                }
                lit[s] = bmp;
            }
        }

        void Free()
        {
            for (int i = 0; i < lit.Length; i++)
                if (lit[i] != null) { lit[i].Dispose(); lit[i] = null; }
        }

        public void Dispose() { Free(); }
    }
}
