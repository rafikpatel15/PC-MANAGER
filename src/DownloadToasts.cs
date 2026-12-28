// PC Manager - download pop-ups: a slim strip per download in the bottom-right corner, just above the
// taskbar, that fills up with the file type's colour as it downloads: a type badge, the name, the
// percent and speed, and x to close. Several downloads stack upward, the oldest at the bottom.
// Finished turns green ("Done", a click opens the file) and goes after 10 s; failed turns red (a click
// opens Downloads) and goes after 10 s too. A strip closed with x stays away until that download ends.
// Paused or waiting ones go after 10 s and come back when they run again. Settings > Downloads >
// "Download pop-ups" (Settings.ShowToasts) switches them off.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using PCManager.Downloads;

namespace PCManager
{
    sealed class DownloadToasts
    {
        const int MaxShown = 6;
        internal static readonly TimeSpan Linger = TimeSpan.FromSeconds(10);
        readonly MonitorApp app;
        readonly List<DownloadStrip> strips = new List<DownloadStrip>(); // bottom one first
        readonly HashSet<string> dismissed = new HashSet<string>();
        readonly Timer timer = new Timer { Interval = 500 };

        public DownloadToasts(MonitorApp app)
        {
            this.app = app;
            timer.Tick += delegate { Tick(); };
        }

        bool On => app.Downloads != null && app.Downloads.Settings.ShowToasts;

        // From the engine's tick and from the strips' own timer: new downloads get a strip, the rest follow theirs.
        public void Tick()
        {
            if (!On) { foreach (var s in strips.ToList()) Remove(s); timer.Enabled = false; return; }
            var items = app.Downloads.Items;
            foreach (var d in items)
            {
                if (strips.Count >= MaxShown) break;
                if (d.Status == Status.Downloading && !dismissed.Contains(d.Id) && Find(d) == null) Open(d);
            }
            foreach (var s in strips.ToList())
            {
                // Deleted from the list while showing: gone too (a finished or failed one keeps its last look).
                if (!s.Ended && !items.Contains(s.Item)) { Remove(s); continue; }
                s.Follow();
                if (s.Gone) Remove(s);
            }
            timer.Enabled = strips.Count > 0;
        }

        public void Finished(DownloadItem d) { End(d, true); }
        public void Failed(DownloadItem d) { End(d, false); }

        void End(DownloadItem d, bool ok)
        {
            dismissed.Remove(d.Id);
            if (!On) return;
            var s = Find(d) ?? (strips.Count < MaxShown ? Open(d) : null);
            if (s != null) s.End(ok);
            timer.Enabled = strips.Count > 0;
        }

        // x on a strip: away until that download ends.
        internal void Dismiss(DownloadStrip s)
        {
            if (!s.Ended) dismissed.Add(s.Item.Id);
            Remove(s);
        }

        // "Hide all for now": every strip showing goes, each until its download ends; new downloads still get one.
        internal void HideAll()
        {
            foreach (var s in strips.ToList()) Dismiss(s);
        }

        // "Turn off download pop-ups": the Settings > Downloads switch, off.
        internal void TurnOff()
        {
            app.Downloads.Settings.ShowToasts = false;
            app.DownloadSettingsChanged();
            foreach (var s in strips.ToList()) Remove(s);
            timer.Enabled = false;
            app.Inform("Download pop-ups are off", "Turn them back on in Settings > Downloads.");
        }

        internal void Remove(DownloadStrip s)
        {
            strips.Remove(s);
            s.AllowClose = true;
            s.Close();
            s.Dispose();
            Layout();
        }

        DownloadStrip Find(DownloadItem d) => strips.FirstOrDefault(s => s.Item == d);

        DownloadStrip Open(DownloadItem d)
        {
            var s = new DownloadStrip(app, this, d);
            strips.Add(s);
            Layout();
            s.Show();
            s.Follow(true);
            return s;
        }

        // Bottom-right of the main screen's work area (above the taskbar), the oldest at the bottom.
        void Layout()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            int margin = (int)(12 * app.Scale), gap = (int)(6 * app.Scale);
            int y = wa.Bottom - margin;
            foreach (var s in strips)
            {
                y -= s.Height0;
                s.MoveTo(new Point(wa.Right - margin - s.Width0, y));
                y -= gap;
            }
        }

        // --snapshot: three strips (two running, one finished) as they look, on a dark backdrop.
        public static void Snap(MonitorApp app, IEnumerable<DownloadItem> items, string path)
        {
            var list = items.ToList();
            float k = app.Scale;
            var size = DownloadStrip.SizeFor(k);
            int gap = (int)(6 * k), pad = (int)(16 * k);
            using (var bmp = new Bitmap(size.Width + pad * 2, pad * 2 + list.Count * size.Height + (list.Count - 1) * gap))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(46, 52, 78));
                int y = pad;
                foreach (var d in list)
                {
                    using (var one = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                    {
                        using (var g1 = Graphics.FromImage(one)) DownloadStrip.Draw(g1, size, k, d, DownloadStrip.StateOf(d, null), false, false);
                        g.DrawImage(one, pad, y);
                    }
                    y += size.Height + gap;
                }
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }

    sealed class DownloadStrip : LayeredWindow
    {
        internal enum State { Running, Waiting, Paused, Done, Failed }

        public readonly DownloadItem Item;
        readonly DownloadToasts owner;
        readonly Size size;
        Point at;
        bool hover, hotX;
        bool? ended;           // true finished, false failed
        DateTime? goAt;        // when it closes by itself
        string lastKey = "";

        public DownloadStrip(MonitorApp app, DownloadToasts owner, DownloadItem d) : base(app)
        {
            Item = d;
            this.owner = owner;
            size = SizeFor(app.Scale);
            TopMost = true;
            Size = size;
        }

        public static Size SizeFor(float k) => new Size((int)(300 * k), (int)(38 * k));
        public int Width0 => size.Width;
        public int Height0 => size.Height;
        public bool Ended => ended.HasValue;
        public bool Gone => goAt.HasValue && DateTime.Now >= goAt.Value;

        public void MoveTo(Point p)
        {
            if (at == p) return;
            at = p;
            if (IsHandleCreated) Render();
        }

        public void End(bool ok)
        {
            ended = ok;
            goAt = DateTime.Now + DownloadToasts.Linger;
            Follow(true);
        }

        internal static State StateOf(DownloadItem d, bool? ended)
        {
            if (ended == true || (ended == null && d.Status == Status.Completed)) return State.Done;
            if (ended == false || (ended == null && d.Status == Status.Failed)) return State.Failed;
            if (d.Status == Status.Paused) return State.Paused;
            if (d.Status == Status.Queued) return State.Waiting;
            return State.Running;
        }

        // Redrawn only when what it shows changed. Paused or waiting for 10 s: it goes (and comes back when it runs).
        public void Follow(bool force = false)
        {
            var st = StateOf(Item, ended);
            if (!Ended)
            {
                if (st == State.Paused || st == State.Waiting) { if (!goAt.HasValue) goAt = DateTime.Now + DownloadToasts.Linger; }
                else goAt = null;
            }
            string key = st + "|" + (int)Percent(Item) + "|" + RightText(Item, st) + "|" + hover + hotX + "|" + Item.FileName;
            if (!force && key == lastKey) return;
            lastKey = key;
            Render();
        }

        public override void Render()
        {
            if (!IsHandleCreated) return;
            var bmp = Surface(size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                Draw(g, size, app.Scale, Item, StateOf(Item, ended), hover, hotX);
            }
            Push(size, at, 255);
            KeepOnTop(); // above the widget, which is always on top too
        }

        static double Percent(DownloadItem d)
        {
            if (d.Size > 0) return Math.Max(0, Math.Min(100, d.Done * 100.0 / d.Size));
            return Math.Max(0, Math.Min(100, d.Progress));
        }

        static string RightText(DownloadItem d, State st)
        {
            switch (st)
            {
                case State.Done: return "Done \u2713";
                case State.Failed: return "Failed";
                case State.Paused: return "Paused" + (Percent(d) > 0 ? "  " + (int)Percent(d) + "%" : "");
                case State.Waiting: return "Waiting";
            }
            bool known = d.Size > 0 || d.Progress > 0;
            string speed = d.Speed > 1 ? d.SpeedText : "";
            if (!known) return string.IsNullOrEmpty(d.StageText) ? (speed.Length > 0 ? speed : "Starting\u2026") : d.StageText;
            return (int)Percent(d) + "%" + (speed.Length > 0 ? "  " + speed : "");
        }

        static readonly Color Card = Color.FromArgb(30, 33, 41), Edge = Color.FromArgb(70, 76, 92), EdgeHot = Color.FromArgb(120, 128, 150);
        static readonly Color Green = Color.FromArgb(38, 166, 94), Red = Color.FromArgb(220, 66, 78), Gray = Color.FromArgb(110, 116, 134);

        static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        static Rectangle CloseBox(Size sz, float k) => new Rectangle(sz.Width - (int)(26 * k), 0, (int)(26 * k), sz.Height);

        // One strip: the card, the fill (as far as it got), a bright line along its foot, the type badge,
        // the name, what it's doing on the right, and x.
        internal static void Draw(Graphics g, Size sz, float k, DownloadItem d, State st, bool hover, bool hotX)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias; // grid-fitting spaces letters oddly at this size
            var hue = DownloadsWindow.CategoryColor(d.Category);
            var r = new RectangleF(0.5f, 0.5f, sz.Width - 1.5f, sz.Height - 1.5f);
            float rad = 9 * k;
            using (var path = Round(r, rad))
            {
                using (var b = new SolidBrush(Card)) g.FillPath(b, path);
                var fill = st == State.Done ? Green : st == State.Failed ? Red : st == State.Running ? hue : Gray;
                float part = st == State.Done || st == State.Failed ? 1f : (float)(Percent(d) / 100);
                float w = Math.Max(18 * k, r.Width * part);
                var clip = g.Clip;
                g.SetClip(path);
                // While it downloads (or waits), the filled part is a solid, deeper shade of the
                // category colour (the faint tint looked too light, the user said on 2026-12-28),
                // with the full colour along the bottom; done/failed keep their soft wash.
                bool solid = st == State.Running || st == State.Paused || st == State.Waiting;
                var body = solid ? Gfx.Mix(fill, Color.Black, 0.2f) : Color.FromArgb(st == State.Failed ? 70 : 90, fill);
                using (var b = new SolidBrush(body)) g.FillRectangle(b, r.X, r.Y, w, r.Height);
                using (var b = new SolidBrush(solid ? Gfx.Lighten(fill, 0.15f) : fill)) g.FillRectangle(b, r.X, r.Bottom - 3 * k, w, 3 * k);
                g.Clip = clip;
                using (var pen = new Pen(hover ? EdgeHot : Edge, 1f)) g.DrawPath(pen, path);
            }

            // The type badge: the file's extension on its category's colour.
            string ext = Path.GetExtension(d.FileName ?? "").TrimStart('.').ToUpperInvariant();
            if (ext.Length > 4) ext = ext.Substring(0, 4);
            if (ext.Length == 0) ext = "FILE";
            var badge = new RectangleF(8 * k, 9 * k, 34 * k, 20 * k);
            using (var p = Round(badge, 5 * k)) using (var b = new SolidBrush(hue)) g.FillPath(b, p);
            using (var f = new Font("Segoe UI", 7F, FontStyle.Bold))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(ext, f, Brushes.White, badge, sf);

            // What it's doing, right-aligned before x; the name takes the room left.
            string right = RightText(d, st);
            var x = CloseBox(sz, k);
            using (var f = new Font("Segoe UI Semibold", 8.5F))
            using (var bold = new Font("Segoe UI Semibold", 9F))
            using (var sf = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                float rw = g.MeasureString(right, f).Width;
                var rr = new RectangleF(x.Left - rw - 2 * k, 0, rw + 2 * k, sz.Height);
                var rc = st == State.Done ? Color.FromArgb(150, 230, 175) : st == State.Failed ? Color.FromArgb(255, 170, 175) : Color.FromArgb(232, 234, 240);
                using (var b = new SolidBrush(rc)) g.DrawString(right, f, b, rr, sf);
                var nr = new RectangleF(50 * k, 0, Math.Max(10, rr.Left - 50 * k - 8 * k), sz.Height);
                using (var b = new SolidBrush(Color.FromArgb(240, 242, 246))) g.DrawString(d.FileName ?? "", bold, b, nr, sf);
            }
            using (var f = new Font("Segoe UI", 10F))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var b = new SolidBrush(hotX ? Color.White : Color.FromArgb(150, 156, 172)))
                g.DrawString("\u00D7", f, b, x, sf);
        }

        // Right-click: hide every strip now (they stay away until their downloads end), switch the
        // pop-ups off for good (Settings > Downloads turns them back on), or show this one in Downloads.
        void Menu(Point p)
        {
            var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false };
            menu.Items.Add(new ToolStripMenuItem("Hide all for now", null, delegate { owner.HideAll(); }));
            menu.Items.Add(new ToolStripMenuItem("Turn off download pop-ups", null, delegate { owner.TurnOff(); }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Show in Downloads", null, delegate { DownloadsWindow.Reveal(app, Item); }));
            // Disposed by itself, later: a pick may close this strip before the menu is done.
            menu.Closed += delegate { if (menu.IsHandleCreated) menu.BeginInvoke((Action)menu.Dispose); };
            menu.Show(this, p);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool h = true, hx = CloseBox(size, app.Scale).Contains(e.Location);
            if (h != hover || hx != hotX) { hover = h; hotX = hx; Follow(); }
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover || hotX) { hover = hotX = false; Follow(); }
        }

        // x closes it; elsewhere: a finished file opens, anything else shows in Downloads.
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right) { Menu(e.Location); return; }
            if (e.Button != MouseButtons.Left) return;
            if (CloseBox(size, app.Scale).Contains(e.Location)) { owner.Dismiss(this); return; }
            var st = StateOf(Item, ended);
            if (st == State.Done && File.Exists(Item.FilePath)) { owner.Remove(this); app.OpenDownload(Item); }
            else DownloadsWindow.Reveal(app, Item);
        }
    }
}
