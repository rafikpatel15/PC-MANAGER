// PC Manager - the Full monitor's volume card (the user picked this dark-glass look on 2026-12-27):
// a cyan speaker button with a glow, a thick rounded cyan-to-violet slider with a glowing white
// knob, and under it slim rounded level bars that glow green, then amber, then red. Muted turns
// the accent red. DrawSpeaker and DrawStill go into the face's cached layer; DrawLive draws the lit
// level bars over it each frame from one pre-drawn strip, so a frame is a bitmap copy. Owned by one
// face, on the UI thread.

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace PCManager
{
    sealed class VolumeMeter : IDisposable
    {
        public static readonly Color Accent = Color.FromArgb(31, 200, 232), Accent2 = Color.FromArgb(138, 92, 255), Muted = Color.FromArgb(255, 90, 100),
            Green = Color.FromArgb(47, 227, 138), Amber = Color.FromArgb(255, 201, 58), Red = Color.FromArgb(255, 90, 74);

        Bitmap strip;               // every level bar lit, with its glow
        RectangleF stripFor;        // the bars it was drawn for, and at what scale
        float stripK;
        Point stripAt;              // where its top left goes on the face (pixels)

        // Green for most of the way, amber near the top, red at the end.
        public static Color Heat(float f) { return f < 0.6f ? Green : f < 0.82f ? Amber : Red; }

        static void Layout(RectangleF bars, float k, out int n, out float gap, out float w)
        {
            gap = 2.2f * k;
            n = Math.Max(12, (int)Math.Round((bars.Width + gap) / (5.4f * k)));
            w = (bars.Width - (n - 1) * gap) / n;
        }

        // A bar's height rises a little to the right, like a volume ramp.
        static RectangleF Bar(RectangleF bars, int i, int n, float gap, float w)
        {
            float f = n > 1 ? i / (float)(n - 1) : 1, h = bars.Height * (0.5f + 0.5f * f);
            return new RectangleF(bars.X + i * (w + gap), bars.Bottom - h, w, h);
        }

        static void FillRound(Graphics g, RectangleF r, float radius, Brush b)
        {
            using (var path = Gfx.Rounded(r, Math.Max(0.5f, Math.Min(radius, Math.Min(r.Width, r.Height) / 2)))) g.FillPath(b, path);
        }

        // The speaker button: a glowing disc of the accent with a dark glyph.
        public void DrawSpeaker(Graphics g, RectangleF r, float k, bool available, bool muted, float volume, bool hot, bool down)
        {
            var c = muted || !available ? Muted : Accent;
            float power = down ? 0.5f : hot ? 1.4f : 1f;
            for (int i = 3; i >= 1; i--)
                using (var b = new SolidBrush(Color.FromArgb((int)Math.Min(255, (16 + (3 - i) * 14) * power), c)))
                    g.FillEllipse(b, RectangleF.Inflate(r, i * 1.3f * k, i * 1.3f * k));
            var face = down ? Gfx.Mix(c, Color.Black, 0.2f) : hot ? Gfx.Lighten(c, 0.2f) : c;
            using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), Gfx.Lighten(face, 0.3f), face, LinearGradientMode.Vertical))
                g.FillEllipse(b, r);
            Gfx.Icon(g, V3Glass.SpeakerGlyph(available, muted, volume), new RectangleF(r.X, r.Y + (down ? 0.5f * k : 0), r.Width, r.Height),
                     Color.FromArgb(12, 22, 40), r.Height * 0.58f);
        }

        // The slider (track, gradient fill to the volume, glowing knob) and the unlit level bars.
        public void DrawStill(Graphics g, RectangleF slider, RectangleF bars, float k, bool available, bool muted, float volume, bool sliderHot)
        {
            float v = available ? Math.Max(0, Math.Min(1, volume)) : 0, rad = slider.Height / 2;
            using (var b = new SolidBrush(Color.FromArgb(34, 255, 255, 255))) FillRound(g, slider, rad, b);
            Color a = muted ? Gfx.Mix(Muted, Color.Gray, 0.35f) : Accent, z = muted ? Muted : Accent2;
            float hx = slider.X + slider.Width * v;
            if (v > 0)
            {
                var fill = new RectangleF(slider.X, slider.Y, Math.Max(slider.Height, hx - slider.X), slider.Height);
                using (var glow = new SolidBrush(Color.FromArgb(muted ? 30 : 55, z))) FillRound(g, RectangleF.Inflate(fill, 1.6f * k, 1.6f * k), rad + 1.6f * k, glow);
                using (var b = new LinearGradientBrush(new RectangleF(slider.X - 1, slider.Y, slider.Width + 2, slider.Height), a, z, LinearGradientMode.Horizontal))
                    FillRound(g, fill, rad, b);
            }
            if (available)
            {
                float kr = (sliderHot ? 6.5f : 5.5f) * k, cy = slider.Y + slider.Height / 2;
                var knob = new RectangleF(hx - kr, cy - kr, 2 * kr, 2 * kr);
                for (int i = 3; i >= 1; i--)
                    using (var b = new SolidBrush(Color.FromArgb(22 + (3 - i) * 18, z))) g.FillEllipse(b, RectangleF.Inflate(knob, i * 1.2f * k, i * 1.2f * k));
                using (var b = new SolidBrush(muted ? Color.FromArgb(210, 214, 224) : Color.White)) g.FillEllipse(b, knob);
                using (var pen = new Pen(Gfx.A(150, z), 1f * k)) g.DrawEllipse(pen, knob);
            }

            int n; float gap, w;
            Layout(bars, k, out n, out gap, out w);
            using (var b = new SolidBrush(Color.FromArgb(26, 255, 255, 255)))
                for (int i = 0; i < n; i++) FillRound(g, Bar(bars, i, n, gap, w), w / 2, b);
        }

        // The lit level bars up to the level, and the peak bar if it's above them.
        public void DrawLive(Graphics g, RectangleF clip, RectangleF bars, float k, bool on, float level, float peakHold, float beat)
        {
            if (!on) return;
            int n; float gap, w;
            Layout(bars, k, out n, out gap, out w);
            int nLit = Math.Max(0, Math.Min(n, (int)Math.Floor(level * n + 0.5f)));
            var state = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            if (nLit > 0)
            {
                Strip(bars, k, n, gap, w);
                int right = Math.Min(strip.Width, (int)Math.Ceiling(bars.X + nLit * (w + gap) - gap + 1.6f * k) - stripAt.X);
                if (right > 0)
                {
                    var im = g.InterpolationMode;
                    var po = g.PixelOffsetMode;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.None;
                    g.DrawImage(strip, new Rectangle(stripAt.X, stripAt.Y, right, strip.Height), new Rectangle(0, 0, right, strip.Height), GraphicsUnit.Pixel);
                    g.InterpolationMode = im;
                    g.PixelOffsetMode = po;
                }
                // A beat lights the top of the lit bars.
                if (beat > 0.05f)
                    using (var b = new SolidBrush(Color.FromArgb((int)(beat * 120), 255, 255, 255)))
                        for (int i = 0; i < nLit; i++)
                        {
                            var r = Bar(bars, i, n, gap, w);
                            FillRound(g, new RectangleF(r.X, r.Y, r.Width, Math.Min(r.Height, w * 1.6f)), w / 2, b);
                        }
            }
            int peak = peakHold > 0.01f ? Math.Min(n - 1, (int)(peakHold * n)) : -1;
            if (peak >= nLit)
                using (var b = new SolidBrush(Gfx.Lighten(Heat((peak + 0.5f) / n), 0.3f))) FillRound(g, Bar(bars, peak, n, gap, w), w / 2, b);
            g.Restore(state);
        }

        // Every bar lit with its glow; drawn again only when the bars move or the scale changes.
        void Strip(RectangleF bars, float k, int n, float gap, float w)
        {
            if (strip != null && bars == stripFor && Math.Abs(k - stripK) < 0.0001f) return;
            Free();
            stripFor = bars;
            stripK = k;
            float m = 1.6f * k + 1;
            stripAt = new Point((int)Math.Floor(bars.X - m), (int)Math.Floor(bars.Y - m));
            int sw = (int)Math.Ceiling(bars.Right + m) - stripAt.X, sh = (int)Math.Ceiling(bars.Bottom + m) - stripAt.Y;
            strip = new Bitmap(Math.Max(1, sw), Math.Max(1, sh), PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(strip))
            {
                g.Clear(Color.Transparent);
                Gfx.Prepare(g);
                g.TranslateTransform(-stripAt.X, -stripAt.Y);
                for (int i = 0; i < n; i++)
                {
                    var c = Heat((i + 0.5f) / n);
                    var r = Bar(bars, i, n, gap, w);
                    using (var glow = new SolidBrush(Color.FromArgb(70, c))) FillRound(g, RectangleF.Inflate(r, 1.4f * k, 1.4f * k), w / 2 + 1.4f * k, glow);
                    using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), Gfx.Lighten(c, 0.35f), c, LinearGradientMode.Vertical))
                        FillRound(g, r, w / 2, b);
                }
            }
        }

        void Free()
        {
            if (strip != null) { strip.Dispose(); strip = null; }
        }

        public void Dispose() { Free(); }
    }
}
