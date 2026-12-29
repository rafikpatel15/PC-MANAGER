// PC Manager - the Full monitor's volume card (dark glass, picked by the user on 2026-12-27; no
// slider): a cyan speaker button with a glow, the volume as a cyan-to-violet ring round the
// percentage, and the level as liquid (the user picked it on 2026-12-28, replacing the classic
// equaliser bars): one glass capsule that fills with glowing rainbow liquid (cyan-violet-pink until 2026-12-29) to the
// loudness, its edge rippling, a few bubbles drifting in it and a faint line at the recent peak.
// Windows only gives one loudness number, which is all this needs. Dragging across the capsule or
// the wheel sets the volume. DrawSpeaker, DrawRing and DrawStill (an idle hairline: no empty capsule,
// the user asked on 2026-12-28) go into the face's cached layer; DrawLive draws the glass and liquid each frame. Owned by one face, on the UI thread.

using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace PCManager
{
    sealed class VolumeMeter : IDisposable
    {
        public static readonly Color Accent = Color.FromArgb(31, 200, 232), Accent2 = Color.FromArgb(138, 92, 255), Muted = Color.FromArgb(255, 90, 100);

        static readonly Color[] Rainbow =
        {
            Color.FromArgb(255, 59, 79), Color.FromArgb(255, 138, 31), Color.FromArgb(255, 211, 31),
            Color.FromArgb(61, 220, 106), Color.FromArgb(47, 155, 255), Color.FromArgb(164, 92, 255),
        };

        float fill;                 // the liquid's level, eased toward the sound
        float phase;                // the ripple's and bubbles' clock (seconds)
        long lastTicks;

        static RectangleF Capsule(RectangleF area, float k)
        {
            float h = Math.Min(area.Height, 17 * k);
            return new RectangleF(area.X, area.Y + (area.Height - h) / 2, area.Width, h);
        }

        static Brush Liquid(RectangleF cap)
        {
            // A rainbow over the whole capsule (the user picked it on 2026-12-29), so the louder it is,
            // the more of it shows: red, orange, yellow, green, blue, violet.
            var b = new LinearGradientBrush(new RectangleF(cap.X - 1, cap.Y, cap.Width + 2, cap.Height), Rainbow[0], Rainbow[5], LinearGradientMode.Horizontal);
            b.InterpolationColors = new ColorBlend { Colors = Rainbow, Positions = new[] { 0f, 0.18f, 0.36f, 0.55f, 0.74f, 1f } };
            return b;
        }

        // The glass over it: a gloss along the top and the rim.
        static void Glass(Graphics g, GraphicsPath path, RectangleF cap, float k, float show)
        {
            var top = new RectangleF(cap.X, cap.Y, cap.Width, cap.Height * 0.5f);
            using (var b = Gfx.Vertical(top, Color.FromArgb((int)(60 * show), 255, 255, 255), Color.FromArgb(0, 255, 255, 255)))
            {
                var state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                g.FillRectangle(b, top);
                g.Restore(state);
            }
            using (var pen = new Pen(Color.FromArgb((int)(95 * show), 127, 233, 255), 1.1f * k)) g.DrawPath(pen, path);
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


        // While nothing plays, no empty capsule: just a faint hairline where it sits (red when
        // muted), so the card stays tidy and still shows where to drag. The glass fades in with the
        // liquid (DrawLive).
        public void DrawStill(Graphics g, RectangleF area, float k, bool muted)
        {
            var cap = Capsule(area, k);
            float y = cap.Y + cap.Height / 2, inset = cap.Height / 2;
            using (var pen = new Pen(muted ? Color.FromArgb(130, Muted) : Color.FromArgb(40, 127, 233, 255), 1.2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(pen, cap.X + inset, y, cap.Right - inset, y);
        }

        // The liquid: rises quickly with the sound, drains smoothly, and is empty once the sound
        // (and its peak hold) has died away.
        public void DrawLive(Graphics g, RectangleF clip, RectangleF area, float k, bool on, float level, float peakHold, float beat)
        {
            long now = Stopwatch.GetTimestamp(), f = Stopwatch.Frequency;
            float dt = lastTicks == 0 ? 0.033f : Math.Min(0.25f, (now - lastTicks) / (float)f);
            lastTicks = now;
            phase += dt * (1.5f + 3 * fill);
            float ceiling = on ? Math.Min(1, peakHold * 1.25f + 0.02f) : 0;
            if (ceiling <= 0.021f) ceiling = 0;
            float target = on ? Math.Min(1, level * 1.25f + beat * 0.06f) : 0;
            fill = target >= fill ? fill + (target - fill) * Math.Min(1, dt * 18) : Math.Max(target, fill - 0.9f * dt);
            fill = Math.Min(fill, ceiling);
            if (fill < 0.005f) { fill = 0; return; }

            var cap = Capsule(area, k);
            var state = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            using (var path = Gfx.Rounded(cap, cap.Height / 2))
            {
                // The glass comes up with the first sound and goes as it drains.
                float show = Math.Min(1, fill * 8);
                using (var b = new SolidBrush(Color.FromArgb((int)(150 * show), 14, 18, 38))) g.FillPath(b, path);
                using (var b = new SolidBrush(Color.FromArgb((int)(22 * show), 255, 255, 255))) g.FillPath(b, path);
                var inner = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                // The liquid up to its rippling edge.
                float edge = cap.X + Math.Max(cap.Height * 0.35f, cap.Width * fill);
                float amp = (0.8f + 3.2f * Math.Min(1, fill * 1.4f) + beat * 1.5f) * k;
                var pts = new System.Collections.Generic.List<PointF> { new PointF(cap.X - 1, cap.Y - 1) };
                int steps = Math.Max(6, (int)(cap.Height / (1.5f * k)));
                for (int i = 0; i <= steps; i++)
                {
                    float y = cap.Y - 1 + (cap.Height + 2) * i / steps;
                    pts.Add(new PointF(edge + (float)Math.Sin((y - cap.Y) / cap.Height * Math.PI * 3 + phase * 4) * amp, y));
                }
                pts.Add(new PointF(cap.X - 1, cap.Bottom + 1));
                using (var b = Liquid(cap)) g.FillPolygon(b, pts.ToArray());
                using (var pen = new Pen(Color.FromArgb(150, 255, 255, 255), 1.1f * k) { LineJoin = LineJoin.Round })
                    g.DrawLines(pen, pts.GetRange(1, steps + 1).ToArray());
                // Bubbles drifting right through the liquid.
                using (var b = new SolidBrush(Color.FromArgb(95, 255, 255, 255)))
                    for (int i = 0; i < 7; i++)
                    {
                        float span = edge - cap.X - 4 * k;
                        if (span < 6 * k) break;
                        float x = cap.X + 2 * k + (i * 61 * k + phase * (9 + i * 3) * k) % span;
                        float y = cap.Y + cap.Height * (0.25f + 0.5f * (float)(0.5 + 0.5 * Math.Sin(i * 1.7 + phase * (1 + i * 0.2))));
                        float r = (0.9f + (i % 3) * 0.45f) * k;
                        g.FillEllipse(b, x - r, y - r, 2 * r, 2 * r);
                    }
                // A faint line at the recent peak, when it's past the liquid.
                float px = cap.X + cap.Width * Math.Min(1, peakHold * 1.25f);
                if (px > edge + 3 * k && px < cap.Right - cap.Height / 3)
                    using (var pen = new Pen(Color.FromArgb(150, 255, 255, 255), 1.4f * k)) g.DrawLine(pen, px, cap.Y + 3 * k, px, cap.Bottom - 3 * k);
                g.Restore(inner);
                Glass(g, path, cap, k, show);
            }
            g.Restore(state);
        }

        public void Dispose() { }
    }
}
