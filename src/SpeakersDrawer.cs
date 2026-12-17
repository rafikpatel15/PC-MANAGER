using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PCManager
{
    // ------------------------------------------------------- speakers drawer --
    // Slides out from the Full face's volume card: where the PC's sound plays (this PC or a Google
    // speaker), the speaker's volume, the speakers found (Scan to look again) and Speaker Cast's
    // options. Everything Speaker Cast's window had, kept beside the widget.
    sealed class SpeakersDrawer : Drawer
    {
        const float W = 320, Pad = 14, Gap = 8, StatusH = 70, VolH = 30, RowH = 36, OptH = 30, LabelH = 22;
        const int ScanPart = 1, VolumePart = 2, LibraryPart = 3, PcRow = 10, SpeakerRow = 20, OptMute = 40, OptVideo = 41, OptSilence = 42, OptResume = 43, MinutesPart = 44;
        const int MaxRows = 6;

        static readonly Color Edge = Color.FromArgb(150, 92, 230);
        static readonly int[] MinuteSteps = { 5, 10, 15, 30, 60, 120 };

        bool draggingVolume;

        // For --snapshot: made-up speakers instead of a scan.
        public List<CastDevice> Preview;

        public SpeakersDrawer(MonitorApp app) : base(app) { }

        Caster C { get { return app.Caster; } }
        List<CastDevice> Devices { get { return (Preview ?? C.Devices).Take(MaxRows).ToList(); } }
        bool Casting { get { return C.Active && C.Target != null; } }
        // The Full monitor's Volume card already has the speaker's volume while casting, so it isn't repeated there.
        bool ShowVolume { get { return C.State == CastState.Casting && !(app.Face.Tall && app.Settings.FullShows("Volume")); } }

        // ---- layout, in units --------------------------------------------------------------
        static float StatusY { get { return 44; } }
        float VolY { get { return StatusY + StatusH + Gap; } }
        float ListLabelY { get { return VolY + (ShowVolume ? VolH + Gap : 0); } }
        float RowsY { get { return ListLabelY + LabelH; } }
        int RowCount { get { return 1 + Math.Max(1, Devices.Count); } } // this PC, then the speakers (or a note)
        float OptLabelY { get { return RowsY + RowCount * RowH + Gap; } }
        float OptY { get { return OptLabelY + LabelH; } }
        float H { get { return OptY + 4 * OptH + Pad; } }
        protected override SizeF BaseSize { get { return new SizeF(W, H); } }

        RectangleF ScanRect { get { return new RectangleF(W - 44 - 74, 12, 74, 22); } }
        // The music library (its own window): casting and the library live together here.
        RectangleF LibraryRect { get { return new RectangleF(W - 44 - 74 - 6 - 84, 12, 84, 22); } }
        RectangleF VolTrack { get { return new RectangleF(Pad + 112, VolY + 11, W - 2 * Pad - 112 - 44, 8); } }
        RectangleF RowRect(int i) { return new RectangleF(Pad, RowsY + i * RowH, W - 2 * Pad, RowH - 4); }
        RectangleF OptRect(int i) { return new RectangleF(Pad, OptY + i * OptH, W - 2 * Pad, OptH - 3); }
        RectangleF Switch(int i) { var r = OptRect(i); return new RectangleF(r.Right - 40, r.Y + (r.Height - 20) / 2, 34, 20); }
        RectangleF MinutesRect { get { var r = OptRect(2); return new RectangleF(r.X + 70, r.Y + 3, 44, r.Height - 6); } }

        protected override void Opening()
        {
            if (Preview == null && !C.Scanning && C.Devices.Count == 0) C.ScanAsync();
        }

        protected override int PartAt(PointF u)
        {
            if (ScanRect.Contains(u)) return ScanPart;
            if (LibraryRect.Contains(u)) return LibraryPart;
            if (ShowVolume && RectangleF.Inflate(VolTrack, 6, 8).Contains(u)) return VolumePart;
            if (RowRect(0).Contains(u)) return PcRow;
            var list = Devices;
            for (int i = 0; i < list.Count; i++) if (RowRect(i + 1).Contains(u)) return SpeakerRow + i;
            if (MinutesRect.Contains(u)) return MinutesPart;
            for (int i = 0; i < 4; i++) if (OptRect(i).Contains(u)) return OptMute + i;
            return -1;
        }

        protected override void ClickPart(int part, PointF u)
        {
            var s = app.Settings;
            if (part == ScanPart) { if (!C.Scanning) C.ScanAsync(); }
            else if (part == LibraryPart) { app.CloseDrawers(); app.OpenManager(ManagerTab.Library); return; }
            else if (part == VolumePart) SetVolumeAt(u.X, true);
            else if (part == PcRow) { if (Casting) app.StopCasting(); }
            else if (part >= SpeakerRow && part < SpeakerRow + MaxRows)
            {
                var d = Devices[part - SpeakerRow];
                if (Casting && C.Target.Id == d.Id) app.StopCasting();
                else app.CastToSpeaker(d);
            }
            else if (part == MinutesPart)
            {
                int i = Array.IndexOf(MinuteSteps, s.CastSilenceMin);
                s.CastSilenceMin = MinuteSteps[(i + 1) % MinuteSteps.Length];
                s.Save();
            }
            else if (part == OptMute) { s.CastMutePc = !s.CastMutePc; s.Save(); }
            else if (part == OptVideo) { s.CastVideoOnPc = !s.CastVideoOnPc; s.Save(); }
            else if (part == OptSilence) { s.CastStopSilent = !s.CastStopSilent; s.Save(); }
            else if (part == OptResume) { s.CastResume = !s.CastResume; s.Save(); }
            Render();
        }

        protected override void Wheel(int notches, PointF u)
        {
            if (!ShowVolume) return;
            double v = C.Volume >= 0 ? C.Volume : 0.5;
            app.SetSpeakerVolume(Math.Max(0, Math.Min(1, v + notches * 0.05)));
            Render();
        }

        void SetVolumeAt(float ux, bool remember)
        {
            var t = VolTrack;
            double v = Math.Max(0, Math.Min(1, (ux - t.X) / t.Width));
            if (remember) app.SetSpeakerVolume(v); else C.SetVolume(v);
            Render();
        }

        // Dragging the volume: the speaker follows; the level is remembered when let go.
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && ShowVolume && PartAt(U(e.Location)) == VolumePart) { draggingVolume = true; Capture = true; }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (draggingVolume) { SetVolumeAt(U(e.Location).X, false); return; }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (draggingVolume) { draggingVolume = false; Capture = false; }
            base.OnMouseUp(e);
        }

        // ---- drawing -----------------------------------------------------------------------
        protected override void Draw(Graphics g, float k)
        {
            var f = fonts;
            var s = app.Settings;
            Gfx.GlassPanel(g, new RectangleF(0.5f * k, 0.5f * k, W * k - k, H * k - k), 18 * k, k, Edge, MainWidget.EdgeC, MainWidget.EdgeB, Color.Empty);
            DrawClose(g, k);
            Gfx.Text(g, "Speakers", f.Title, Gfx.Ink, (Pad + 4) * k, (Pad - 3) * k);
            PillButton(g, k, LibraryRect, "\u266B  Library", TPink, hotPart == LibraryPart);
            PillButton(g, k, ScanRect, C.Scanning ? "Scanning…" : "Scan", C.Scanning ? Gfx.Mix(TViolet, Color.Gray, 0.45f) : TViolet, hotPart == ScanPart);

            DrawStatus(g, k);
            if (ShowVolume) DrawVolume(g, k);

            SectionLabel(g, k, "PLAY PC SOUND ON", ListLabelY);
            var list = Devices;
            DrawRow(g, k, 0, "This PC", app.Data.Audio.Available ? Fmt.Device(app.Data.Audio.DeviceName) : "PC speakers", "", !Casting, null, hotPart == PcRow);
            if (list.Count == 0)
            {
                var r = S(RowRect(1), k);
                string note = C.Scanning || Preview != null && Preview.Count > 0 ? "Looking for Google speakers…" : "No Google speakers found. Check they're on this Wi-Fi, then Scan.";
                Gfx.TextFit(g, note, f.Small, Gfx.InkSoft, r.X + 8 * k, r.Y + (r.Height - f.Small.GetHeight(g)) / 2, r.Width - 16 * k);
            }
            for (int i = 0; i < list.Count; i++)
            {
                var d = list[i];
                bool on = Casting && C.Target.Id == d.Id;
                string action = !on ? "Play here" : C.State == CastState.Casting ? "Playing" : C.State == CastState.Reconnecting ? "Retrying" : "Connecting";
                DrawRow(g, k, i + 1, d.Name, string.IsNullOrEmpty(d.Model) ? "Google Cast" : d.Model, d.IsGroup ? "" : "", on, action, hotPart == SpeakerRow + i);
            }

            SectionLabel(g, k, "OPTIONS", OptLabelY);
            string muteSub = app.CastExtras != null && app.CastExtras.CantMutePc ? "This PC's speakers can't be muted safely" : null;
            DrawOption(g, k, 0, "Mute PC speakers while casting", muteSub, s.CastMutePc, TOrange);
            DrawOption(g, k, 1, "Fullscreen video plays on the PC", null, s.CastVideoOnPc, TPink);
            DrawOption(g, k, 2, "Stop after", null, s.CastStopSilent, TGold);
            DrawOption(g, k, 3, "Resume casting when PC Manager starts", null, s.CastResume, TTeal);

            // "Stop after [15] min of silence": the minutes are a button that steps through 5..120.
            var o = S(OptRect(2), k);
            var mr = S(MinutesRect, k);
            bool hotMin = hotPart == MinutesPart;
            Gfx.FillRounded(g, mr, mr.Height / 2, Color.FromArgb(hotMin ? 70 : 40, 60, 40, 120));
            Gfx.Text(g, s.CastSilenceMin + " min", f.SmallBold, Gfx.Ink, mr.X + mr.Width / 2, mr.Y + (mr.Height - f.SmallBold.GetHeight(g)) / 2, StringAlignment.Center);
            Gfx.Text(g, "of silence", f.Small, Gfx.Ink, mr.Right + 6 * k, o.Y + (o.Height - f.Small.GetHeight(g)) / 2);
        }

        void SectionLabel(Graphics g, float k, string text, float y)
        {
            Gfx.Text(g, text, fonts.Tiny, Gfx.InkSoft, (Pad + 4) * k, (y + 4) * k);
        }

        // Where the sound is now, and how it's going.
        void DrawStatus(Graphics g, float k)
        {
            var u = new RectangleF(Pad, StatusY, W - 2 * Pad, StatusH);
            var st = C.State;
            var ext = app.CastExtras;
            Color c = !Casting ? TTeal : st == CastState.Casting ? TViolet : st == CastState.Reconnecting ? TGold : TBlue;
            Tile(g, k, u, c);
            TileLabel(g, k, u, "Playing on");
            string where = Casting ? C.Target.Name : "This PC";
            Big(g, where, 20 * k, 12 * k, Color.White, (u.X + 10) * k, (u.Y + 22) * k, (u.Width - 20) * k);
            string line;
            if (!Casting) line = C.Note ?? "Pick a speaker below to play your PC sound on it";
            else if (st == CastState.Connecting) line = "Connecting…";
            else if (st == CastState.Reconnecting) line = "Reconnecting" + (string.IsNullOrEmpty(C.Note) ? "…" : " · " + C.Note);
            else if (ext != null && ext.VideoOnPc) line = "Fullscreen video · sound is on the PC";
            else
            {
                line = "Playing your PC sound" + (C.Lag > 0 ? " · " + C.Lag.ToString("0.0") + " s behind" : "");
                if (ext != null && ext.PcMuted) line += " · PC muted";
                if (!string.IsNullOrEmpty(C.Note)) line = C.Note;
            }
            Gfx.TextFit(g, line, fonts.Tiny, Color.FromArgb(230, 255, 255, 255), (u.X + 10) * k, (u.Bottom - 20) * k, (u.Width - 20) * k);
        }

        void DrawVolume(Graphics g, float k)
        {
            var f = fonts;
            double v = C.Volume >= 0 ? C.Volume : 0;
            float y = VolY;
            Gfx.Text(g, "Speaker volume", f.SmallBold, Gfx.Ink, (Pad + 4) * k, (y + 6) * k);
            var t = S(VolTrack, k);
            Gfx.FillRounded(g, t, t.Height / 2, Color.FromArgb(50, 40, 30, 90));
            var fill = new RectangleF(t.X, t.Y, Math.Max(t.Height, t.Width * (float)v), t.Height);
            using (var b = Gfx.Horizontal(fill, new[] { Color.FromArgb(150, 100, 255), Color.FromArgb(220, 90, 200) }))
            using (var p = Gfx.Rounded(fill, fill.Height / 2)) g.FillPath(b, p);
            float kx = t.X + t.Width * (float)v, kr = (hotPart == VolumePart || draggingVolume ? 8 : 7) * k;
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, kx - kr, t.Y + t.Height / 2 - kr, 2 * kr, 2 * kr);
            using (var pen = new Pen(Color.FromArgb(120, 90, 60, 160), 1.2f * k)) g.DrawEllipse(pen, kx - kr, t.Y + t.Height / 2 - kr, 2 * kr, 2 * kr);
            Gfx.Text(g, C.Volume >= 0 ? Fmt.Percent(v) : "…", f.SmallBold, Gfx.Ink, (W - Pad - 4) * k, (y + 6) * k, StringAlignment.Far);
        }

        // A row: icon, name over a small second line, and on the right a radio dot or a pill.
        void DrawRow(Graphics g, float k, int i, string name, string sub, string icon, bool on, string action, bool hot)
        {
            var f = fonts;
            var r = S(RowRect(i), k);
            if (on || hot) Gfx.FillRounded(g, r, 9 * k, on ? Color.FromArgb(hot ? 70 : 50, 124, 72, 214) : Color.FromArgb(28, 60, 40, 120));
            var ir = new RectangleF(r.X + 6 * k, r.Y + (r.Height - 24 * k) / 2, 24 * k, 24 * k);
            using (var b = new SolidBrush(on ? TViolet : Color.FromArgb(150, 90, 100, 130))) g.FillEllipse(b, ir);
            Gfx.Icon(g, icon, ir, Color.White, 11 * k);
            float tx = ir.Right + 8 * k, right = r.Right - (action != null ? 84 : 30) * k;
            Gfx.TextFit(g, name, f.SmallBold, Gfx.Ink, tx, r.Y + 2 * k, right - tx);
            Gfx.TextFit(g, sub, f.Tiny, Gfx.InkSoft, tx, r.Y + 17 * k, right - tx);
            if (action == null)
            {
                // This PC: a radio dot, filled while the sound plays here.
                var d = new RectangleF(r.Right - 24 * k, r.Y + (r.Height - 14 * k) / 2, 14 * k, 14 * k);
                using (var pen = new Pen(on ? TViolet : Gfx.InkSoft, 1.6f * k)) g.DrawEllipse(pen, d);
                if (on) using (var b = new SolidBrush(TViolet)) g.FillEllipse(b, RectangleF.Inflate(d, -3.5f * k, -3.5f * k));
                return;
            }
            var pill = new RectangleF(r.Right - 80 * k, r.Y + (r.Height - 22 * k) / 2, 74 * k, 22 * k);
            Color pc = on ? (C.State == CastState.Casting ? TGreen : TGold) : TViolet;
            Gfx.SolidCard(g, pill, pill.Height / 2, k, hot ? Gfx.Lighten(pc, 0.12f) : pc, hot);
            Gfx.Text(g, action, f.Tiny, Color.White, pill.X + pill.Width / 2, pill.Y + (pill.Height - f.Tiny.GetHeight(g)) / 2, StringAlignment.Center);
        }

        // An option: its text (and a second line when there's a note) with a switch on the right.
        void DrawOption(Graphics g, float k, int i, string text, string sub, bool on, Color c)
        {
            var f = fonts;
            var r = S(OptRect(i), k);
            bool hot = hotPart == OptMute + i;
            if (hot) Gfx.FillRounded(g, r, 8 * k, Color.FromArgb(24, 60, 40, 120));
            float ty = sub == null ? r.Y + (r.Height - f.Small.GetHeight(g)) / 2 : r.Y + 1 * k;
            Gfx.TextFit(g, text, f.Small, Gfx.Ink, r.X + 6 * k, ty, r.Width - 56 * k);
            if (sub != null) Gfx.TextFit(g, sub, f.Tiny, TRed, r.X + 6 * k, r.Y + 15 * k, r.Width - 56 * k);
            var sw = S(Switch(i), k);
            Gfx.FillRounded(g, sw, sw.Height / 2, on ? c : Color.FromArgb(70, 90, 100, 130));
            float kd = sw.Height - 6 * k, kx = on ? sw.Right - 3 * k - kd : sw.X + 3 * k;
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, kx, sw.Y + 3 * k, kd, kd);
        }
    }
}
