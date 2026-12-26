using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PCManager
{
    // ------------------------------------------------------------ power panel --
    // From the widget's power button: Sleep, Restart and Shut down as three large coloured tiles.
    // Picking one turns the panel into "Are you sure?" with that action's own question, Cancel and
    // the action itself; nothing happens until that second click. Esc goes back, then closes, and
    // clicking anywhere else closes it. It follows the pop-out size.
    class PowerPanel : Form
    {
        public static readonly string[] Names = { "Sleep", "Restart", "Shut down" };
        static readonly string[] Glyphs = { "", "", "" };
        static readonly Color[] Colors = { Color.FromArgb(92, 92, 240), Color.FromArgb(232, 140, 20), Color.FromArgb(226, 50, 70) };
        static readonly string[] Questions =
        {
            "Put the computer to sleep?",
            "Restart the computer?",
            "Shut down the computer?",
        };
        static readonly string[] Notes =
        {
            "Your apps stay open.",
            "Open apps will close. Save your work first.",
            "Open apps will close. Save your work first.",
        };

        const float W = 236, Pad = 10, TileTop = 32, TileH = 66, TileGap = 6, ButtonW = 84, ButtonH = 26;
        const int CancelPart = 10, ConfirmPart = 11;
        static readonly Color Back = Color.FromArgb(16, 18, 32);

        readonly MonitorApp app;
        readonly Rectangle button; // the widget's power button, on screen
        readonly Rectangle? beside; // the tall Full face, on screen: the panel opens beside it
        readonly float k;
        readonly FontSet fonts;
        int chosen = -1, hot = -1;
        bool above;

        // chosen: 1 Restart or 2 Shut down to open straight at "Are you sure?" (the Full face's
        // Restart / Shut down icons), -1 for the three choices.
        public PowerPanel(MonitorApp app, Rectangle button, int chosen = -1, Rectangle? beside = null)
        {
            this.app = app;
            this.button = button;
            this.beside = beside;
            this.chosen = chosen;
            k = app.PopupK;
            fonts = new FontSet(k);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Back;
            KeyPreview = true;
            Text = "Power";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            if (PowerTimer.Active) act = Math.Max(0, Array.IndexOf(PowerTimer.Actions, PowerTimer.Action));
            tick.Tick += delegate { OnTick(); };
            tick.Start();
            Place();
        }

        // Under the tiles, the timer: what to do, then when (15 min to 2 h, Custom..., At a time...) and
        // Start; while a timer runs, its countdown with Cancel, +15 min and Change... instead.
        static float H(int chosen) { return chosen < 0 ? (PowerTimer.Active ? 222 : 250) : 140; }
        const int ActPart = 20, DurPart = 30, CustomPart = 40, AtPart = 41, StartPart = 42, StopPart = 50, MorePart = 51, ChangePart = 52;
        static readonly string[] DurNames = { "15 min", "30 min", "1 h", "2 h" };
        static readonly int[] DurMinutes = { 15, 30, 60, 120 };
        static readonly Color TimerRed = Color.FromArgb(226, 60, 72);
        int act, dur = 2;
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 1000 };
        static RectangleF ActRect(int i) { float w = (W - 2 * Pad - 2 * 5) / 3; return new RectangleF(Pad + i * (w + 5), 128, w, 22); }
        static RectangleF DurRect(int i) { float w = (W - 2 * Pad - 3 * 5) / 4; return new RectangleF(Pad + i * (w + 5), 156, w, 22); }
        static RectangleF CustomRect { get { float w = (W - 2 * Pad - 5) / 2; return new RectangleF(Pad, 184, w, 22); } }
        static RectangleF AtRect { get { float w = (W - 2 * Pad - 5) / 2; return new RectangleF(Pad + w + 5, 184, w, 22); } }
        static RectangleF StartRect { get { return new RectangleF(Pad, 214, W - 2 * Pad, 26); } }
        static RectangleF CountRect { get { return new RectangleF(Pad, 128, W - 2 * Pad, 34); } }
        static RectangleF RunRect(int i) { float w = (W - 2 * Pad - 2 * 5) / 3; return new RectangleF(Pad + i * (w + 5), 186, w, 26); }

        void OnTick()
        {
            if (!IsHandleCreated || IsDisposed) return;
            if (chosen < 0 && Math.Abs(Height - (int)Math.Ceiling(H(chosen) * k)) > 1) Place();
            Invalidate();
        }

        // Above the button when there's room, otherwise below it; right edges lined up.
        void Place()
        {
            var size = new Size((int)Math.Ceiling(W * k), (int)Math.Ceiling(H(chosen) * k));
            var wa = Screen.FromRectangle(button).WorkingArea;
            int gap = (int)(6 * k);
            if (beside != null)
            {
                // Beside the tall face (its left when that fits), level with the button.
                var f = beside.Value;
                int bx = f.Left - gap - size.Width >= wa.Left ? f.Left - gap - size.Width : f.Right + gap;
                bx = Math.Max(wa.Left, Math.Min(wa.Right - size.Width, bx));
                int by = Math.Max(wa.Top, Math.Min(wa.Bottom - size.Height, button.Top));
                Bounds = new Rectangle(bx, by, size.Width, size.Height);
                return;
            }
            if (Width == 0 || !Visible) above = button.Top - gap - size.Height >= wa.Top;
            int x = Math.Max(wa.Left, Math.Min(wa.Right - size.Width, button.Right - size.Width));
            int y = above ? button.Top - gap - size.Height : button.Bottom + gap;
            y = Math.Max(wa.Top, Math.Min(wa.Bottom - size.Height, y));
            Bounds = new Rectangle(x, y, size.Width, size.Height);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Windows 11: rounded corners and a violet edge (ignored on older Windows).
            try
            {
                int round = 2, edge = ColorTranslator.ToWin32(MainWidget.EdgeB);
                DwmSetWindowAttribute(Handle, 33, ref round, 4);
                DwmSetWindowAttribute(Handle, 34, ref edge, 4);
            }
            catch { }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Close();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (chosen >= 0) Choose(-1); else Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void Choose(int which)
        {
            chosen = which;
            hot = -1;
            Place();
            Invalidate();
        }

        // ---- parts, in units
        static RectangleF Tile(int i)
        {
            float w = (W - 2 * Pad - 2 * TileGap) / 3;
            return new RectangleF(Pad + i * (w + TileGap), TileTop, w, TileH);
        }
        static RectangleF CancelRect { get { return new RectangleF(W - Pad - 2 * ButtonW - 6, H(0) - Pad - ButtonH, ButtonW, ButtonH); } }
        static RectangleF ConfirmRect { get { return new RectangleF(W - Pad - ButtonW, H(0) - Pad - ButtonH, ButtonW, ButtonH); } }

        int PartAt(Point p)
        {
            var u = new PointF(p.X / k, p.Y / k);
            if (chosen < 0)
            {
                for (int i = 0; i < 3; i++) if (Tile(i).Contains(u)) return i;
                if (PowerTimer.Active)
                {
                    for (int i = 0; i < 3; i++) if (RunRect(i).Contains(u)) return StopPart + i;
                    return -1;
                }
                for (int i = 0; i < 3; i++) if (ActRect(i).Contains(u)) return ActPart + i;
                for (int i = 0; i < DurNames.Length; i++) if (DurRect(i).Contains(u)) return DurPart + i;
                if (CustomRect.Contains(u)) return CustomPart;
                if (AtRect.Contains(u)) return AtPart;
                if (StartRect.Contains(u)) return StartPart;
                return -1;
            }
            if (CancelRect.Contains(u)) return CancelPart;
            if (ConfirmRect.Contains(u)) return ConfirmPart;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int part = PartAt(e.Location);
            if (part == hot) return;
            hot = part;
            Cursor = part >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot != -1) { hot = -1; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int part = PartAt(e.Location);
            if (chosen < 0)
            {
                if (part >= 0 && part < 3) { Choose(part); return; }
                string action = PowerTimer.Actions[act];
                if (part >= ActPart && part < ActPart + 3) { act = part - ActPart; Invalidate(); }
                else if (part >= DurPart && part < DurPart + DurNames.Length) { dur = part - DurPart; Invalidate(); }
                else if (part == CustomPart) { Close(); PowerTimer.TimerForm.ShowWindow(action); }
                else if (part == AtPart) { Close(); PowerTimer.TimerForm.ShowWindow(action, true); }
                else if (part == StartPart) { PowerTimer.SetIn(action, TimeSpan.FromMinutes(DurMinutes[dur])); Close(); }
                else if (part == StopPart) { PowerTimer.Cancel(); Place(); Invalidate(); }
                else if (part == MorePart) { PowerTimer.Extend(15); Invalidate(); }
                else if (part == ChangePart) { Close(); PowerTimer.TimerForm.ShowWindow(PowerTimer.Action); }
                return;
            }
            if (part == CancelPart) Close();
            else if (part == ConfirmPart)
            {
                int what = chosen;
                Close();
                app.DoPower(what);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Draw(e.Graphics, k, fonts, chosen, hot, act, dur);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fonts.Dispose(); tick.Dispose(); }
            base.Dispose(disposing);
        }

        // For --snapshot.
        public static Bitmap Snapshot(float k, int chosen)
        {
            var bmp = new Bitmap((int)Math.Ceiling(W * k), (int)Math.Ceiling(H(chosen) * k));
            using (var g = Graphics.FromImage(bmp))
            using (var f = new FontSet(k))
            {
                g.Clear(Back);
                Draw(g, k, f, chosen, -1, 0, 2);
            }
            return bmp;
        }

        static RectangleF S(RectangleF r, float k) { return new RectangleF(r.X * k, r.Y * k, r.Width * k, r.Height * k); }

        // A small rounded button: filled in its colour when picked, an outline otherwise.
        static void Chip(Graphics g, float k, FontSet f, RectangleF u, string text, bool on, bool isHot, Color c)
        {
            var r = S(u, k);
            using (var p = Gfx.Rounded(r, 6 * k))
            {
                using (var b = new SolidBrush(on ? c : Color.FromArgb(isHot ? 46 : 22, 255, 255, 255))) g.FillPath(b, p);
                using (var pen = new Pen(on ? Gfx.Lighten(c, 0.3f) : Color.FromArgb(isHot ? 150 : 60, 255, 255, 255), 1f * k)) g.DrawPath(pen, p);
            }
            var font = f.Tiny;
            Gfx.TextFit(g, text, font, on ? Color.White : Gfx.InkSoft, r.X + 3 * k, r.Y + (r.Height - font.GetHeight(g)) / 2, r.Width - 6 * k, StringAlignment.Center);
        }

        static void DrawTimer(Graphics g, float k, FontSet f, int hot, int act, int dur)
        {
            using (var pen = new Pen(Color.FromArgb(40, 255, 255, 255), 1f * k)) g.DrawLine(pen, Pad * k, 106 * k, (W - Pad) * k, 106 * k);
            Gfx.Text(g, "TIMER", f.Tiny, Color.FromArgb(255, 130, 140), (Pad + 2) * k, 110 * k);
            if (PowerTimer.Active)
            {
                var cr = S(CountRect, k);
                Gfx.SolidCard(g, cr, 9 * k, k, TimerRed, false);
                string line = "\u23FB  " + PowerTimer.LongText;
                Gfx.TextFit(g, line, f.Bold, Color.White, cr.X + 6 * k, cr.Y + (cr.Height - f.Bold.GetHeight(g)) / 2, cr.Width - 12 * k, StringAlignment.Center);
                string at = "at " + PowerTimer.End.ToString("t") + (PowerTimer.End.Date != DateTime.Today ? " tomorrow" : "") + " \u00B7 warning 10 min before";
                Gfx.TextFit(g, at, f.Tiny, Gfx.InkSoft, Pad * k, 167 * k, (W - 2 * Pad) * k, StringAlignment.Center);
                string[] names = { "Cancel", "+15 min", "Change..." };
                for (int i = 0; i < 3; i++) Chip(g, k, f, RunRect(i), names[i], false, hot == StopPart + i, TimerRed);
                return;
            }
            for (int i = 0; i < 3; i++) Chip(g, k, f, ActRect(i), PowerTimer.ActionNames[i], act == i, hot == ActPart + i, TimerRed);
            for (int i = 0; i < DurNames.Length; i++) Chip(g, k, f, DurRect(i), DurNames[i], dur == i, hot == DurPart + i, Color.FromArgb(120, 70, 80));
            Chip(g, k, f, CustomRect, "Custom...", false, hot == CustomPart, TimerRed);
            Chip(g, k, f, AtRect, "At a time...", false, hot == AtPart, TimerRed);
            var sr = S(StartRect, k);
            Gfx.SolidCard(g, sr, sr.Height / 2, k, TimerRed, hot == StartPart);
            var end = DateTime.Now.AddMinutes(DurMinutes[dur]);
            string verb = act == 1 ? "restarts" : act == 2 ? "sleeps" : "shuts down";
            Gfx.TextFit(g, "Start \u00B7 " + verb + " at " + end.ToString("t"), f.SmallBold, Color.White, sr.X + 8 * k, sr.Y + (sr.Height - f.SmallBold.GetHeight(g)) / 2, sr.Width - 16 * k, StringAlignment.Center);
        }

        static void Draw(Graphics g, float k, FontSet f, int chosen, int hot, int act, int dur)
        {
            Gfx.Prepare(g);
            float h = H(chosen);
            var all = new RectangleF(0, 0, W * k, h * k);
            using (var b = Gfx.Vertical(all, Color.FromArgb(24, 26, 46), Color.FromArgb(10, 11, 20))) g.FillRectangle(b, all);
            var sheen = new RectangleF(0, 0, W * k, h * k * 0.4f);
            using (var b = Gfx.Vertical(sheen, Color.FromArgb(20, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))) g.FillRectangle(b, sheen);

            if (chosen < 0)
            {
                Gfx.Text(g, "Power", f.Bold, Gfx.Ink, (Pad + 2) * k, (Pad - 2) * k);
                for (int i = 0; i < 3; i++)
                {
                    var r = S(Tile(i), k);
                    bool isHot = hot == i;
                    Gfx.SolidCard(g, r, 10 * k, k, Colors[i], isHot);
                    Gfx.Icon(g, Glyphs[i], new RectangleF(r.X, r.Y + 7 * k, r.Width, 32 * k), Color.White, 22 * k);
                    Gfx.Text(g, Names[i], f.Tiny, Color.White, r.X + r.Width / 2, r.Bottom - 21 * k, StringAlignment.Center);
                }
                DrawTimer(g, k, f, hot, act, dur);
                return;
            }

            var c = Colors[chosen];
            Gfx.Text(g, "Are you sure?", f.Bold, Gfx.Ink, (Pad + 2) * k, (Pad - 2) * k);
            // The action's icon on a disc in its colour, the question beside it.
            var disc = S(new RectangleF(Pad + 2, 36, 40, 40), k);
            using (var b = Gfx.Vertical(disc, Gfx.Lighten(c, 0.2f), Gfx.Mix(c, Color.Black, 0.25f))) g.FillEllipse(b, disc);
            using (var pen = new Pen(Gfx.Lighten(c, 0.4f), 1.2f * k)) g.DrawEllipse(pen, disc);
            Gfx.Icon(g, Glyphs[chosen], disc, Color.White, 19 * k);
            float tx = (Pad + 52) * k, tw = (W - Pad - 52 - Pad) * k;
            using (var b = new SolidBrush(Gfx.Ink))
                g.DrawString(Questions[chosen], f.SmallBold, b, new RectangleF(tx, 34 * k, tw, 36 * k));
            using (var b = new SolidBrush(Gfx.InkSoft))
                g.DrawString(Notes[chosen], f.Tiny, b, new RectangleF(tx, 70 * k, tw, 32 * k));

            // Cancel, then the action in its colour.
            var cr = S(CancelRect, k);
            using (var p = Gfx.Rounded(cr, cr.Height / 2))
            {
                using (var b = new SolidBrush(Color.FromArgb(hot == CancelPart ? 50 : 22, 255, 255, 255))) g.FillPath(b, p);
                using (var pen = new Pen(Color.FromArgb(hot == CancelPart ? 220 : 120, 255, 255, 255), 1f * k)) g.DrawPath(pen, p);
            }
            Gfx.Text(g, "Cancel", f.SmallBold, Gfx.Ink, cr.X + cr.Width / 2, cr.Y + (cr.Height - f.SmallBold.GetHeight(g)) / 2, StringAlignment.Center);
            var ar = S(ConfirmRect, k);
            Gfx.SolidCard(g, ar, ar.Height / 2, k, c, hot == ConfirmPart);
            Gfx.Text(g, Names[chosen], f.SmallBold, Color.White, ar.X + ar.Width / 2, ar.Y + (ar.Height - f.SmallBold.GetHeight(g)) / 2, StringAlignment.Center);
        }
    }
}
