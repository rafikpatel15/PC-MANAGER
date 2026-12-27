// PC Manager - the Full monitor's volume card (dark glass, picked by the user on 2026-12-27; no
// slider since then): a cyan speaker button with a glow, the volume as a cyan-to-violet ring round
// the percentage, and a classic equaliser: tall rounded bars rising from the floor, green, amber,
// then red as they get taller, each with a white peak cap that falls slowly. Windows only gives
// one loudness number, so each bar follows it with its own spring and wobble, which bounces like
// an equaliser with speech and drum hits. Dragging across the bars or the wheel sets the volume.
// DrawSpeaker, DrawRing and DrawStill go into the face's cached layer; DrawLive draws the bars each
// frame. Owned by one face, on the UI thread.

using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace PCManager
{
    sealed class VolumeMeter : IDisposable
    {
        public static readonly Color Accent = Color.FromArgb(31, 200, 232), Accent2 = Color.FromArgb(138, 92, 255), Muted = Color.FromArgb(255, 90, 100),
            Green = Color.FromArgb(47, 227, 138), Amber = Color.FromArgb(255, 201, 58), Red = Color.FromArgb(255, 90, 74);

        const int Max = 64;
        readonly float[] height = new float[Max], cap = new float[Max], capHold = new float[Max], wobble = new float[Max], wobbleTo = new float[Max];
        readonly Random rnd = new Random();
        long lastTicks, lastWobble;

        public VolumeMeter() { for (int i = 0; i < Max; i++) wobble[i] = wobbleTo[i] = 0.7f + 0.3f * (float)rnd.NextDouble(); }

        // Green for most of the way, amber near the top, red at the end.
        public static Color Heat(float f) { return f < 0.6f ? Green : f < 0.82f ? Amber : Red; }

        static void Layout(RectangleF bars, float k, out int n, out float gap, out float w)
        {
            gap = 2.4f * k;
            n = Math.Min(Max, Math.Max(12, (int)Math.Round((bars.Width + gap) / (7.2f * k))));
            w = (bars.Width - (n - 1) * gap) / n;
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

        // The volume as a ring round the percentage (the text is drawn by the face).
        public void DrawRing(Graphics g, RectangleF r, float k, bool available, bool muted, float volume)
        {
            float t = 2.6f * k;
            var ring = RectangleF.Inflate(r, -t / 2 - 1.5f * k, -t / 2 - 1.5f * k);
            using (var b = new SolidBrush(Color.FromArgb(140, 10, 14, 30))) g.FillEllipse(b, ring);
            using (var pen = new Pen(Color.FromArgb(32, 255, 255, 255), t)) g.DrawEllipse(pen, ring);
            float v = available ? Math.Max(0, Math.Min(1, volume)) : 0;
            if (v <= 0.001f) return;
            Color a = muted ? Muted : Accent, z = muted ? Gfx.Mix(Muted, Color.Gray, 0.3f) : Accent2;
            float sweep = Math.Max(4, 360 * v);
            using (var glow = new Pen(Color.FromArgb(60, a), t + 2.6f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(glow, ring, -90, sweep);
            using (var b = new LinearGradientBrush(RectangleF.Inflate(ring, 2, 2), a, z, LinearGradientMode.ForwardDiagonal))
            using (var pen = new Pen(b, t) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(pen, ring, -90, sweep);
        }

        // The floor under the bars: a faint short stub for each.
        public void DrawStill(Graphics g, RectangleF bars, float k)
        {
            int n; float gap, w;
            Layout(bars, k, out n, out gap, out w);
            using (var b = new SolidBrush(Color.FromArgb(30, 255, 255, 255)))
                for (int i = 0; i < n; i++) FillRound(g, new RectangleF(bars.X + i * (w + gap), bars.Bottom - 2.5f * k, w, 2.5f * k), w / 2, b);
        }

        // The bars: each springs up toward the level times its own wobble and falls back; the peak
        // caps hold a moment, then fall. Nothing is left once the sound has died away.
        public void DrawLive(Graphics g, RectangleF clip, RectangleF bars, float k, bool on, float level, float peakHold, float beat)
        {
            int n; float gap, w;
            Layout(bars, k, out n, out gap, out w);
            long now = Stopwatch.GetTimestamp(), f = Stopwatch.Frequency;
            float dt = lastTicks == 0 ? 0.033f : Math.Min(0.25f, (now - lastTicks) / (float)f);
            lastTicks = now;
            if (now - lastWobble > f / 11) // new wobble targets ~11 times a second
            {
                lastWobble = now;
                for (int i = 0; i < n; i++) wobbleTo[i] = 0.45f + 0.55f * (float)rnd.NextDouble();
            }
            float ceiling = on ? Math.Min(1, peakHold * 1.15f + 0.02f) : 0;
            if (ceiling <= 0.021f) ceiling = 0;
            var state = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            for (int i = 0; i < n; i++)
            {
                wobble[i] += (wobbleTo[i] - wobble[i]) * Math.Min(1, dt * 14);
                // The middle bars run a little taller, like most sound.
                float mid = 1 - Math.Abs(i - (n - 1) / 2f) / n * 0.5f;
                float target = Math.Min(1, on ? level * 1.35f * wobble[i] * mid + beat * 0.18f * wobble[i] : 0);
                height[i] = target >= height[i] ? height[i] + (target - height[i]) * Math.Min(1, dt * 30) : Math.Max(target, height[i] - 1.6f * dt);
                height[i] = Math.Min(height[i], ceiling);
                if (height[i] >= cap[i]) { cap[i] = height[i]; capHold[i] = 0.35f; }
                else if ((capHold[i] -= dt) <= 0) cap[i] = Math.Max(height[i], cap[i] - 0.5f * dt);
                cap[i] = Math.Min(cap[i], ceiling);

                float x = bars.X + i * (w + gap), room = bars.Height - 3.5f * k;
                float h = height[i] * room;
                if (h > 1.5f * k)
                {
                    var c = Heat(height[i]);
                    var r = new RectangleF(x, bars.Bottom - h, w, h);
                    using (var glow = new SolidBrush(Color.FromArgb(60, c))) FillRound(g, RectangleF.Inflate(r, 1.3f * k, 1.3f * k), w / 2 + 1.3f * k, glow);
                    using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), Gfx.Lighten(c, 0.3f), c, LinearGradientMode.Vertical))
                        FillRound(g, r, w / 2.5f, b);
                }
                if (cap[i] > 0.04f)
                    using (var b = new SolidBrush(Color.FromArgb(220, 255, 255, 255)))
                        FillRound(g, new RectangleF(x, bars.Bottom - cap[i] * room - 3.3f * k, w, 1.8f * k), 0.9f * k, b);
            }
            g.Restore(state);
        }

        public void Dispose() { }
    }
}
