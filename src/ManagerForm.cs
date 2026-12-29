// PC Manager - shared bits of the Downloads and Library windows (Ui helpers), the Library page, and the
// New download and Browser setup dialogs. Plain WinForms controls in the app's dark colours.

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using PCManager.Downloads;

namespace PCManager
{
    enum ManagerTab { Speakers, Downloads, Library }

    static class Ui
    {
        // The colours of the widget's tiles, for buttons, boxes and headers in the windows.
        public static readonly Color HTeal = Color.FromArgb(0, 160, 140), HBlue = Color.FromArgb(58, 118, 234), HViolet = Color.FromArgb(140, 90, 230),
            HPink = Color.FromArgb(214, 66, 148), HOrange = Color.FromArgb(228, 120, 34), HRed = Color.FromArgb(220, 66, 78),
            HGreen = Color.FromArgb(38, 166, 94), HCyan = Color.FromArgb(0, 150, 204), HGold = Color.FromArgb(200, 144, 20), HGray = Color.FromArgb(104, 112, 134);
        static readonly Color[] Cycle = { HCyan, HViolet, HPink, HOrange, HGreen, HBlue, HGold, HTeal };
        public static readonly Color RowAlt = Color.FromArgb(31, 35, 46), RowLine = Color.FromArgb(37, 41, 54), HeadBack = Color.FromArgb(33, 37, 50);

        public static Color Hue(int i) { return Cycle[((i % Cycle.Length) + Cycle.Length) % Cycle.Length]; }

        // t of a, the rest b.
        public static Color Mix(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.R * t + b.R * (1 - t)), (int)(a.G * t + b.G * (1 - t)), (int)(a.B * t + b.B * (1 - t)));
        }

        static float dpi;
        public static float Dpi
        {
            get
            {
                if (dpi == 0) { try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX / 96f; } catch (Exception) { dpi = 1; } }
                return dpi;
            }
        }
        public static int S(int px) { return (int)Math.Round(px * Dpi); }

        // A button's colour from what it does: add green-teal, delete red, pause orange, open blue...
        public static Color HueFor(string text)
        {
            string t = (text ?? "").ToLowerInvariant();
            Func<string[], bool> has = words => words.Any(w => System.Text.RegularExpressions.Regex.IsMatch(t, @"(^|[^a-z])" + w + @"s?([^a-z]|$)"));
            if (t.StartsWith("+")) return HTeal;
            if (has(new[] { "force close", "shut down" })) return HRed;
            if (has(new[] { "cancel", "close", "no", "later", "none", "untick" })) return HGray;
            if (has(new[] { "delete", "remove", "clear", "uninstall", "forget", "kill", "end task" })) return HRed;
            if (has(new[] { "pause", "stop", "turn off" })) return HOrange;
            if (has(new[] { "add", "new" })) return HTeal;
            if (has(new[] { "settings", "options", "edit", "rename", "change", "playlist", "mini", "move", "style", "copy" })) return HViolet;
            if (has(new[] { "resume", "start", "play", "run", "go", "update", "install", "use", "set", "ok", "save", "yes", "turn on", "on" })) return HGreen;
            if (has(new[] { "refresh", "rescan", "scan", "check", "reload", "ping", "test", "find", "look", "deeper" })) return HCyan;
            if (has(new[] { "open", "folder", "show", "browse", "view", "file", "backup", "biggest", "up" })) return HBlue;
            if (has(new[] { "undo", "restore", "back", "restart", "export", "import", "tick" })) return HGold;
            int h = 0; foreach (char c in t) h = h * 31 + c;
            return Hue(h);
        }

        public static System.Drawing.Drawing2D.GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new System.Drawing.Drawing2D.GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d < 1) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // The nearest real colour behind a control (Transparent ones look further up).
        public static Color BackOf(Control c)
        {
            for (; c != null; c = c.Parent)
            {
                if (c is BoxPanel || c is CardPage) return Theme.Card;
                if (c.BackColor.A == 255) return c.BackColor;
            }
            return Theme.Panel;
        }

        public static Button Btn(string text, int w = 96)
        {
            var b = new UiButton { Text = text, Width = w, Height = S(28), Margin = new Padding(0, 0, 8, 0) };
            b.MinimumSize = new Size(w, S(28));
            b.AutoSize = true; // wide enough for its label at any text scaling
            b.Padding = new Padding(S(6), 0, S(6), 0);
            return b;
        }

        // A box with rounded corners round a list (or anything), with a coloured line along its top.
        public static Control Box(Control inner, Color accent)
        {
            var box = new BoxPanel { Accent = accent, Dock = inner.Dock == DockStyle.None ? DockStyle.Fill : inner.Dock };
            if (inner.Dock != DockStyle.Fill) box.Size = new Size(inner.Width + box.Padding.Horizontal, inner.Height + box.Padding.Vertical);
            inner.Dock = DockStyle.Fill;
            box.Controls.Add(inner);
            return box;
        }

        public static ListView List(params string[] columns)
        {
            var l = new ListView
            {
                View = View.Details, FullRowSelect = true, HideSelection = false, BorderStyle = BorderStyle.None, MultiSelect = true,
                BackColor = Theme.Card, ForeColor = Theme.Text, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9.5F),
                HeaderStyle = ColumnHeaderStyle.Nonclickable, OwnerDraw = true,
            };
            // Taller rows: an empty picture list sets the row height.
            l.SmallImageList = new ImageList { ImageSize = new Size(1, l.Font.Height + S(10)) };
            // Double-buffered, so the list does not flicker as the figures refresh twice a second.
            typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(l, true, null);
            foreach (var c in columns) l.Columns.Add(c);
            l.DrawColumnHeader += (s, e) => DrawHeader(e.Graphics, e.Bounds, e.Header.Text, e.ColumnIndex, l.Font, false);
            l.DrawItem += (s, e) => { };
            // The last column takes the room that is left, so the header has no bare end.
            EventHandler fill = (s, e) =>
            {
                if (l.Columns.Count == 0 || l.ClientSize.Width < 50) return;
                int others = 0;
                for (int i = 0; i < l.Columns.Count - 1; i++) others += l.Columns[i].Width;
                int w = Math.Max(90, l.ClientSize.Width - others);
                if (l.Columns[l.Columns.Count - 1].Width != w) l.Columns[l.Columns.Count - 1].Width = w;
            };
            l.SizeChanged += fill;
            l.ColumnWidthChanged += (s, e) => { };
            l.HandleCreated += fill;
            l.Tag = fill;
            l.DrawSubItem += (s, e) =>
            {
                bool sel = e.Item.Selected;
                DrawRow(e.Graphics, e.Bounds, e.ItemIndex, sel, e.ColumnIndex == 0);
                var tag = e.Item.Tag as DownloadItem;
                if (tag != null && e.ColumnIndex == 2) { DrawProgress(e.Graphics, e.Bounds, tag); return; }
                if (e.ColumnIndex == 0 && l.Columns[0].Text.Length == 0 && (e.SubItem.Text == "✓" || e.SubItem.Text.Length == 0))
                {
                    DrawTick(e.Graphics, e.Bounds, e.SubItem.Text.Length > 0);
                    return;
                }
                Color fore = e.ColumnIndex == 0 ? (e.Item.ForeColor != l.ForeColor ? e.Item.ForeColor : Theme.Text)
                    : !e.Item.UseItemStyleForSubItems && e.SubItem.ForeColor != l.ForeColor ? e.SubItem.ForeColor : Theme.Muted; // a cell may carry its own colour
                if (e.ColumnIndex > 0 && e.SubItem.Text == "On") fore = Mix(Theme.Green, Theme.Text, 0.75);
                else if (e.ColumnIndex > 0 && e.SubItem.Text == "Off") fore = Mix(Theme.Red, Theme.Text, 0.75);
                else if (sel) fore = e.ColumnIndex == 0 ? Color.White : Color.FromArgb(214, 222, 236);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, l.Font, Rectangle.Inflate(e.Bounds, -S(8), 0), fore,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            return l;
        }

        // A list header cell: a darker strip, light text, and a line under it in the column's colour.
        public static void DrawHeader(Graphics g, Rectangle b, string text, int col, Font font, bool active)
        {
            using (var br = new SolidBrush(HeadBack)) g.FillRectangle(br, b);
            var hue = Hue(col);
            using (var br = new SolidBrush(active ? hue : Mix(hue, HeadBack, 0.75))) g.FillRectangle(br, b.X, b.Bottom - S(2), b.Width, S(2));
            using (var pen = new Pen(Theme.Panel)) g.DrawLine(pen, b.Right - 1, b.Y + S(5), b.Right - 1, b.Bottom - S(6));
            using (var f = new Font("Segoe UI Semibold", font.SizeInPoints * 0.92f))
                TextRenderer.DrawText(g, text, f, new Rectangle(b.X + S(8), b.Y, b.Width - S(12), b.Height - S(2)), active ? Color.White : Color.FromArgb(196, 204, 220),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        // A row cell's background: stripes, a fine line between rows, and the picked row lit with a bar at its left.
        public static void DrawRow(Graphics g, Rectangle b, int row, bool sel, bool first)
        {
            using (var br = new SolidBrush(sel ? Mix(HCyan, Theme.Card, 0.34) : row % 2 == 1 ? RowAlt : Theme.Card)) g.FillRectangle(br, b);
            using (var br = new SolidBrush(sel ? Mix(HCyan, Theme.Card, 0.5) : RowLine)) g.FillRectangle(br, b.X, b.Bottom - 1, b.Width, 1);
            if (sel && first) using (var br = new SolidBrush(Theme.Cyan)) g.FillRectangle(br, b.X, b.Y, S(3), b.Height - 1);
        }

        static void DrawTick(Graphics g, Rectangle b, bool on)
        {
            int s = S(14);
            var r = new Rectangle(b.X + (b.Width - s) / 2, b.Y + (b.Height - s) / 2, s, s);
            var old = g.SmoothingMode;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var p = Round(r, S(3)))
            {
                if (on) using (var br = new SolidBrush(HGreen)) g.FillPath(br, p);
                using (var pen = new Pen(on ? HGreen : Theme.Muted, 1.2f)) g.DrawPath(pen, p);
            }
            if (on)
                using (var pen = new Pen(Color.White, 1.8f * Dpi))
                    g.DrawLines(pen, new[] { new PointF(r.X + s * 0.24f, r.Y + s * 0.52f), new PointF(r.X + s * 0.43f, r.Y + s * 0.72f), new PointF(r.X + s * 0.78f, r.Y + s * 0.3f) });
            g.SmoothingMode = old;
        }

        static void DrawProgress(Graphics g, Rectangle r, DownloadItem d)
        {
            var bar = new Rectangle(r.X + 6, r.Y + r.Height / 2 - 4, r.Width - 12, 8);
            if (bar.Width < 10) return;
            using (var br = new SolidBrush(Theme.Track)) g.FillRectangle(br, bar);
            var col = d.Status == Status.Failed ? Theme.Red : d.Status == Status.Completed ? Theme.Green : d.Status == Status.Paused ? Theme.Amber : Theme.Cyan;
            using (var br = new SolidBrush(col)) g.FillRectangle(br, new Rectangle(bar.X, bar.Y, (int)(bar.Width * d.Progress / 100), bar.Height));
        }

        public static Label Text(string text, bool muted = false)
        {
            return new Label { Text = text, AutoSize = true, ForeColor = muted ? Theme.Muted : Theme.Text, BackColor = Color.Transparent, Margin = new Padding(3, S(6), 3, 0) };
        }

        public static FlowLayoutPanel Bar()
        {
            return new UiBar { Dock = DockStyle.Top, Height = S(50), Padding = new Padding(S(12), S(10), S(8), S(6)), BackColor = Theme.Panel, WrapContents = false };
        }

        public static void Fit(ListView l, params int[] widths)
        {
            for (int i = 0; i < widths.Length && i < l.Columns.Count; i++) l.Columns[i].Width = widths[i];
            var fill = l.Tag as EventHandler; if (fill != null) fill(l, EventArgs.Empty);
        }
    }

    // A rounded button tinted with the colour of what it does; a "main" one (BackColor = Theme.Selected) is filled.
    class UiButton : Button
    {
        Color accent = Color.Empty;
        bool hover, down;

        public UiButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            BackColor = Theme.Card;
            ForeColor = Theme.Text;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
        }

        public Color Accent { get { return accent.IsEmpty ? Ui.HueFor(Text) : accent; } set { accent = value; Invalidate(); } }

        public override void NotifyDefault(bool value) { base.NotifyDefault(false); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var behind = Ui.BackOf(Parent);
            g.Clear(behind);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var a = Accent;
            bool main = BackColor == Theme.Selected;
            Color fill, edge, text;
            if (!Enabled) { fill = Ui.Mix(Theme.Track, behind, 0.7); edge = Theme.Track; text = Ui.Mix(Theme.Muted, behind, 0.55); }
            else if (main) { fill = down ? Ui.Mix(a, Color.Black, 0.8) : hover ? Ui.Mix(a, Color.White, 0.85) : a; edge = Ui.Mix(a, Color.White, 0.7); text = Color.White; }
            else
            {
                fill = Ui.Mix(a, Theme.Card, down ? 0.55 : hover ? 0.42 : 0.22);
                edge = Ui.Mix(a, Theme.Card, hover ? 0.95 : 0.6);
                text = ForeColor == Theme.Muted ? Color.FromArgb(200, 208, 222) : Color.White;
            }
            var r = new RectangleF(1.5f, 1.5f, Width - 3.5f, Height - 3.5f);
            using (var p = Ui.Round(r, Ui.S(6)))
            {
                if (Enabled)
                {
                    // The neon design: border neon in the button's accent, inside a different colour.
                    var inside = Gfx.HueShift(a, 120f);
                    using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(r,
                        main ? Ui.Mix(inside, Color.Black, down ? 0.45 : hover ? 0.05 : 0.18) : Ui.Mix(inside, Theme.Card, down ? 0.35 : hover ? 0.45 : 0.62),
                        main ? Ui.Mix(inside, Color.Black, 0.55) : Ui.Mix(inside, Theme.Card, 0.78), 90f)) g.FillPath(br, p);
                    var old = g.Clip;
                    g.SetClip(p);
                    using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(r.X, r.Y, r.Width, r.Height * 0.5f),
                        Color.FromArgb(hover ? 70 : 48, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                        g.FillRectangle(br, r.X, r.Y, r.Width, r.Height * 0.5f);
                    g.Clip = old;
                    using (var pen = new Pen(Gfx.A(hover ? 130 : 84, Gfx.Neonize(a)), Ui.S(4))) g.DrawPath(pen, p);
                    using (var pen = new Pen(Gfx.Neonize(a), Math.Max(1.4f, Ui.S(2)))) g.DrawPath(pen, p);
                }
                else
                {
                    using (var br = new SolidBrush(fill)) g.FillPath(br, p);
                    using (var pen = new Pen(edge)) g.DrawPath(pen, p);
                }
            }
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            if (!UseMnemonic) flags |= TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(2, 0, Width - 4, Height), text, flags);
            if (Focused && ShowFocusCues)
                using (var pen = new Pen(Color.FromArgb(150, Color.White)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot })
                using (var p = Ui.Round(RectangleF.Inflate(r, -3, -3), Ui.S(4))) g.DrawPath(pen, p);
        }
    }

    // A toolbar with a fine line of the widget's colours along its foot.
    sealed class UiBar : FlowLayoutPanel
    {
        public UiBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int h = Math.Max(1, Ui.S(2)), w = Width;
            if (w < 4) return;
            var r = new Rectangle(0, Height - h, w, h);
            using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(r, Ui.HCyan, Ui.HPink, 0f))
            {
                var blend = new System.Drawing.Drawing2D.ColorBlend
                {
                    Colors = new[] { Ui.Mix(Ui.HCyan, Theme.Panel, 0.8), Ui.Mix(Ui.HViolet, Theme.Panel, 0.8), Ui.Mix(Ui.HPink, Theme.Panel, 0.8), Ui.Mix(Ui.HOrange, Theme.Panel, 0.8) },
                    Positions = new[] { 0f, 0.35f, 0.7f, 1f },
                };
                br.InterpolationColors = blend;
                e.Graphics.FillRectangle(br, r);
            }
        }
    }

    // The rounded box Ui.Box draws round a list: card colour, a soft border and a coloured line on top.
    sealed class BoxPanel : Panel
    {
        public Color Accent = Ui.HCyan;

        public BoxPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Panel;
            int o = Ui.S(10), i = Ui.S(5);
            Padding = new Padding(o + i, o + i + Ui.S(2), o + i, o + i);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Panel);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int o = Padding.Left * 2 / 3;
            var r = new RectangleF(o - 0.5f, o - 0.5f, Width - 2 * o, Height - 2 * o);
            if (r.Width < 10 || r.Height < 10) return;
            using (var p = Ui.Round(r, Ui.S(8)))
            {
                var inside = Gfx.HueShift(Accent, 120f);
                using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(r,
                    Ui.Mix(inside, Theme.Card, 0.78), Ui.Mix(inside, Theme.Card, 0.90), 90f)) g.FillPath(br, p);
                var old = g.Clip;
                g.SetClip(p);
                using (var br = new SolidBrush(Gfx.Neonize(Accent))) g.FillRectangle(br, r.X, r.Y, r.Width, Ui.S(3));
                g.Clip = old;
                using (var pen = new Pen(Gfx.A(84, Gfx.Neonize(Accent)), Ui.S(4))) g.DrawPath(pen, p);
                using (var pen = new Pen(Gfx.Neonize(Accent), Math.Max(1.4f, Ui.S(2)))) g.DrawPath(pen, p);
            }
        }
    }

    // A settings page whose sections are cards: a tinted header band, a stripe of the section's colour down the left.
    sealed class CardPage : Panel
    {
        public sealed class Section { public Label Title; public Color Color; public List<Control> Members = new List<Control>(); }
        public readonly List<Section> Sections = new List<Section>();

        public CardPage()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float k = Width / 520f;
            foreach (var s in Sections)
            {
                if (s.Members.Count == 0) continue;
                float top = s.Title.Top - 9 * k, bottom = s.Members.Max(c => c.Bottom) + 10 * k;
                var r = new RectangleF(8 * k, top, ClientSize.Width - 16 * k - 1, bottom - top);
                using (var p = Ui.Round(r, 8 * k))
                {
                    using (var br = new SolidBrush(Theme.Card)) g.FillPath(br, p);
                    var old = g.Clip;
                    g.SetClip(p, System.Drawing.Drawing2D.CombineMode.Intersect);
                    using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(r.X, r.Y, r.Width, 30 * k), Ui.Mix(s.Color, Theme.Card, 0.22), Theme.Card, 0f))
                        g.FillRectangle(br, r.X, r.Y, r.Width, s.Title.Bottom + 5 * k - r.Y);
                    using (var br = new SolidBrush(Gfx.Neonize(s.Color))) g.FillRectangle(br, r.X, r.Y, 3.5f * k, r.Height);
                    g.Clip = old;
                    using (var pen = new Pen(Gfx.A(84, Gfx.Neonize(s.Color)), 4f * k)) g.DrawPath(pen, p);
                    using (var pen = new Pen(Gfx.Neonize(s.Color), Math.Max(1.4f, 1.8f * k))) g.DrawPath(pen, p);
                }
            }
        }
    }
    // Where the old main window's tabs went: Downloads and the Library have windows of their own;
    // casting is in the volume card's Speakers pop-out.
    static class ManagerForm
    {
        public static void Show(MonitorApp app, ManagerTab tab)
        {
            if (tab == ManagerTab.Library) LibraryWindow.ShowWindow(app);
            else if (tab == ManagerTab.Speakers) app.ShowSpeakers();
            else DownloadsWindow.ShowWindow(app);
        }

        // --snapshot: the two windows drawn to PNG files.
        public static void Snap(MonitorApp app, string dir)
        {
            DownloadsWindow.Snap(app, Path.Combine(dir, "downloads-window.png"));
            DownloadsWindow.Snap(app, Path.Combine(dir, "downloads-history.png"), true);
            var done = app.Downloads.Items.FirstOrDefault(i => i.Status == PCManager.Downloads.Status.Completed);
            if (done != null) AlreadyDownloadedForm.Snap(app, done, Path.Combine(dir, "downloads-already.png"));
            var going = app.Downloads.Items.FirstOrDefault(i => i.Status == PCManager.Downloads.Status.Downloading);
            if (going != null) AlreadyDownloadedForm.Snap(app, going, Path.Combine(dir, "downloads-already-unfinished.png"));
            var strips = app.Downloads.Items.Where(i => i.Status == PCManager.Downloads.Status.Downloading).Take(2).Reverse().ToList();
            if (done != null) strips.Add(done);
            var paused = app.Downloads.Items.FirstOrDefault(i => i.Status == PCManager.Downloads.Status.Paused);
            if (paused != null) strips.Insert(0, paused);
            var failed = app.Downloads.Items.FirstOrDefault(i => i.Status == PCManager.Downloads.Status.Failed);
            if (failed != null) strips.Insert(0, failed);
            DownloadToasts.Snap(app, strips, Path.Combine(dir, "downloads-toasts.png"));
            LibraryWindow.Snap(app, Path.Combine(dir, "library-window.png"));
        }
    }

    interface IPage { void Shown(); }


    // ----------------------------------------------------------------- Library --
    sealed class LibraryPage : Panel, IPage
    {
        readonly MonitorApp app;
        readonly ListView list = Ui.List("Title", "Artist", "Length");
        readonly TextBox search = new TextBox { Width = 200, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        readonly Label footer = Ui.Text("", true);
        string shown = "";

        public LibraryPage(MonitorApp app)
        {
            this.app = app;
            BackColor = Theme.Panel;
            var bar = Ui.Bar();
            var play = Ui.Btn("Play", 70); var files = Ui.Btn("Add files", 84); var folder = Ui.Btn("Add folder", 90); var clear = Ui.Btn("Clear all", 84); var lists = Ui.Btn("Playlists", 84); var mini = Ui.Btn("Mini player", 92);
            search.Margin = new Padding(8, 3, 0, 0);
            bar.Controls.AddRange(new Control[] { play, files, folder, clear, lists, mini, search });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 26, BackColor = Theme.Panel };
            footer.Location = new Point(14, 5);
            foot.Controls.Add(footer);
            Controls.Add(Ui.Box(list, Ui.HPink));
            Controls.Add(foot);
            Controls.Add(bar);
            Ui.Fit(list, 380, 220, 90);

            play.Click += delegate { PlaySelected(); };
            list.DoubleClick += delegate { PlaySelected(); };
            files.Click += delegate { app.Player.AddFiles(this); };
            folder.Click += delegate { app.Player.AddFolder(this); };
            clear.Click += delegate
            {
                if (app.Player.Queue.Count > 0 && MessageBox.Show(this, "Remove all songs from the library list? The files stay on disk.", "Clear", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    app.Player.Clear();
            };
            mini.Click += delegate { MiniPlayer.ShowPlayer(app); };
            lists.Click += delegate { PlaylistMenu(lists); };
            search.TextChanged += delegate { Fill(); };
            Action onPlayer = delegate { if (Visible) Fill(); };
            app.Player.Changed += onPlayer;
            Disposed += delegate { app.Player.Changed -= onPlayer; };
            VisibleChanged += delegate { if (Visible) Fill(); };
        }

        public void Shown() { Fill(); }

        // Save the queue as a named playlist, or load / delete one.
        void PlaylistMenu(Control anchor)
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Save the list as a playlist...", null, delegate
            {
                if (app.Player.Queue.Count == 0) { MessageBox.Show(this, "The list is empty.", AppInfo.Name); return; }
                string name = Prompt("Name for the playlist:");
                if (string.IsNullOrWhiteSpace(name)) return;
                try { Playlists.Save(name, app.Player.Queue); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            });
            var names = Playlists.Names();
            if (names.Length > 0) menu.Items.Add(new ToolStripSeparator());
            foreach (var n in names)
            {
                string name = n;
                var item = new ToolStripMenuItem(name);
                item.DropDownItems.Add("Play (replaces the list)", null, delegate
                {
                    try { var songs = Playlists.Load(name); app.Player.Clear(); app.Player.Add(songs); }
                    catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                });
                item.DropDownItems.Add("Add to the end of the list", null, delegate
                {
                    try { app.Player.Add(Playlists.Load(name), false); }
                    catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                });
                item.DropDownItems.Add("Delete", null, delegate
                {
                    if (MessageBox.Show(this, "Delete the playlist " + name + "? The songs stay on disk.", AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) Playlists.Delete(name);
                });
                menu.Items.Add(item);
            }
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        string Prompt(string text)
        {
            using (var f = new Form { Text = AppInfo.Name, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(320, 96), MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = Theme.Panel, ForeColor = Theme.Text })
            {
                var lbl = new Label { Text = text, Location = new Point(12, 10), AutoSize = true };
                var box = new TextBox { Location = new Point(12, 32), Width = 296, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
                var ok = Ui.Btn("Save", 80); ok.Location = new Point(148, 62); ok.DialogResult = DialogResult.OK;
                var cancel = Ui.Btn("Cancel", 80); cancel.Location = new Point(232, 62); cancel.DialogResult = DialogResult.Cancel;
                f.Controls.AddRange(new Control[] { lbl, box, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(this) == DialogResult.OK ? box.Text.Trim() : null;
            }
        }

        void PlaySelected()
        {
            if (list.SelectedItems.Count == 0) return;
            app.Player.PlayIndex((int)list.SelectedItems[0].Tag);
        }

        void Fill()
        {
            var p = app.Player;
            string q = search.Text.Trim();
            string sig = q + "|" + p.Queue.Count + "|" + p.Index + "|" + p.Scanning;
            if (sig == shown) return;
            shown = sig;
            list.BeginUpdate();
            list.Items.Clear();
            for (int i = 0; i < p.Queue.Count && list.Items.Count < 5000; i++)
            {
                var info = p.Info(i);
                if (q.Length > 0 && (info.Title ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                    (info.Artist ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                    Path.GetFileName(p.Queue[i]).IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var it = new ListViewItem((i == p.Index ? "▶ " : "") + info.Title) { Tag = i };
                it.SubItems.Add(info.Artist ?? "");
                var t = TimeSpan.FromSeconds(info.Seconds);
                it.SubItems.Add(info.Seconds > 0 ? (int)t.TotalMinutes + ":" + t.Seconds.ToString("00") : "");
                list.Items.Add(it);
            }
            list.EndUpdate();
            footer.Text = p.Scanning ? "Reading the folder..." : p.Queue.Count == 0 ? "The library is empty. Add files or a folder, or let finished audio downloads land here." : p.Queue.Count + " songs";
        }
    }

    // --------------------------------------------------------- New download --
    sealed class NewDownloadForm : Form
    {
        readonly DownloadManager manager;
        readonly DownloadItem item;
        readonly TextBox url = new TextBox(), name = new TextBox(), folder = new TextBox();
        readonly Label info = Ui.Text("", true);
        readonly CheckBox dontAsk = new CheckBox { Text = "Don't ask again for this file type", AutoSize = true, ForeColor = Theme.Muted };
        readonly CancellationTokenSource cts = new CancellationTokenSource();

        public NewDownloadResult Result = NewDownloadResult.Cancelled;
        public bool DontAskAgain { get { return dontAsk.Checked; } }

        public NewDownloadForm(DownloadManager manager, Control owner, DownloadItem from)
        {
            this.manager = manager;
            bool fromBrowser = from != null;
            item = from ?? new DownloadItem { Source = "Manual" };
            Text = "New download";
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(520, 250);
            TopMost = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }

            AddRow("Link", url, 14, 0);
            AddRow("Save as", name, 62, 0);
            AddRow("Folder", folder, 110, 70);
            var browse = Ui.Btn("Browse", 60);
            browse.Location = new Point(446, 128);
            browse.Click += delegate
            {
                using (var d = new FolderBrowserDialog { SelectedPath = folder.Text })
                    if (d.ShowDialog(this) == DialogResult.OK) folder.Text = d.SelectedPath;
            };
            Controls.Add(browse);
            info.Location = new Point(14, 164);
            Controls.Add(info);
            dontAsk.Location = new Point(14, 188);
            dontAsk.Visible = fromBrowser;
            Controls.Add(dontAsk);
            var go = Ui.Btn("Download", 90); var later = Ui.Btn("Later", 70); var cancel = Ui.Btn("Cancel", 70); var use = Ui.Btn("Use browser", 96);
            go.Location = new Point(14, 212); later.Location = new Point(112, 212); cancel.Location = new Point(190, 212); use.Location = new Point(410, 212);
            use.Visible = fromBrowser;
            go.BackColor = Theme.Selected;
            go.Click += delegate { Finish(true); };
            later.Click += delegate { Finish(false); };
            cancel.Click += delegate { Result = NewDownloadResult.Cancelled; Close(); };
            use.Click += delegate { Result = NewDownloadResult.Browser; Close(); };
            Controls.AddRange(new Control[] { go, later, cancel, use });
            AcceptButton = go;
            CancelButton = cancel;

            url.Text = item.Url ?? ClipboardLink();
            url.ReadOnly = fromBrowser;
            name.Text = item.FileName ?? "";
            folder.Text = item.Folder ?? "";
            url.TextChanged += delegate { if (!fromBrowser) Probe(false); };
            name.TextChanged += delegate { if (string.IsNullOrEmpty(item.Folder)) folder.Text = manager.Settings.FolderFor(Categories.Of(name.Text)); };
            Shown += delegate { Probe(true); };
            FormClosed += delegate { cts.Cancel(); };
        }

        static string ClipboardLink()
        {
            try
            {
                var t = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
                Uri u;
                return Uri.TryCreate(t, UriKind.Absolute, out u) && (u.Scheme == "http" || u.Scheme == "https") ? t : "";
            }
            catch (Exception) { return ""; }
        }

        void AddRow(string label, TextBox box, int y, int rightPad)
        {
            var l = Ui.Text(label, true);
            l.Location = new Point(14, y);
            box.Location = new Point(14, y + 18);
            box.Width = 492 - rightPad;
            box.BackColor = Theme.Card;
            box.ForeColor = Theme.Text;
            box.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(l);
            Controls.Add(box);
        }

        int probeId;

        async void Probe(bool first)
        {
            Uri u;
            if (!Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https")) { info.Text = "Paste a link to a file."; return; }
            int mine = ++probeId;
            info.Text = "Checking the link...";
            var probe = new DownloadItem { Url = url.Text.Trim(), PageUrl = item.PageUrl, Cookies = item.Cookies, UserAgent = item.UserAgent };
            try
            {
                var p = await Http.Probe(probe, cts.Token);
                if (mine != probeId || IsDisposed) return;
                item.Size = p.Size;
                if (string.IsNullOrWhiteSpace(name.Text) || !first || item.FileName == null) { if (!string.IsNullOrEmpty(p.FileName)) name.Text = p.FileName; }
                info.Text = (p.Size > 0 ? Format.Bytes(p.Size) : "Size unknown") + (p.Resumable ? " · can resume" : " · no resume");
            }
            catch (Exception ex)
            {
                if (mine != probeId || IsDisposed) return;
                info.Text = "Can't check this link: " + Friendly.Error(ex.Message);
                if (string.IsNullOrWhiteSpace(name.Text)) { Uri x; if (Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out x)) name.Text = Http.Sanitize(Http.NameFromUrl(x)) ?? "download"; }
            }
        }

        void Finish(bool start)
        {
            Uri u;
            if (!Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https")) { info.Text = "That isn't a web link."; return; }
            item.Url = url.Text.Trim();
            item.FileName = Http.Sanitize(name.Text) ?? "download";
            item.Folder = string.IsNullOrWhiteSpace(folder.Text) ? manager.Settings.FolderFor(Categories.Of(item.FileName)) : folder.Text.Trim();
            item.Category = Categories.Of(item.FileName);
            long known = item.Size; // what the link check found, for matching a file already in the folder
            item.Size = -1;
            try { Directory.CreateDirectory(item.Folder); } catch (Exception) { info.Text = "Can't use that folder."; return; }
            // Already here (in the list, or the file in that folder): say so; only Download again goes on.
            var existing = manager.FindDuplicate(item.Url, item.FileName, item.Folder, known) ?? manager.FindOnDisk(item.Url, item.FileName, item.Folder, known);
            if (existing != null && existing != item && !AlreadyDownloadedForm.AskModal(this, MonitorApp.Current, existing))
            {
                Result = NewDownloadResult.Cancelled;
                Close();
                return;
            }
            manager.Add(item, start);
            Result = start ? NewDownloadResult.Started : NewDownloadResult.Later;
            Close();
        }
    }

    // -------------------------------------------------------- Browser setup --
    // A short guided walkthrough: pick the browser, follow three steps, and the window turns green by
    // itself the moment the extension connects. Opened from the installer's last page, once on the first
    // start when no browser is linked yet, and from Settings > Downloads > Set up a browser.
    sealed class BrowserSetupForm : Form
    {
        readonly MonitorApp app;
        readonly Label state, steps;
        readonly Dictionary<string, Label> marks = new Dictionary<string, Label>();
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 1000 };
        static BrowserSetupForm open;

        public static void ShowFor(MonitorApp app)
        {
            if (open != null && !open.IsDisposed) { open.Show(); open.Activate(); return; }
            open = new BrowserSetupForm(app);
            open.Show();
            open.Activate();
        }

        BrowserSetupForm(MonitorApp app)
        {
            this.app = app;
            Text = "Add PC Manager to your browser";
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(600, 440);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }

            var title = new Label { Text = "Send your browser's downloads to PC Manager", Font = new Font("Segoe UI Semibold", 12F), AutoSize = true, Location = new Point(14, 12), ForeColor = Theme.Text };
            var intro = Ui.Text("One-time setup, about a minute. The PC Manager extension takes over your downloads and adds a Download button to videos and music.", true);
            intro.MaximumSize = new Size(570, 0);
            intro.Location = new Point(14, 42);
            Controls.AddRange(new Control[] { title, intro });

            var head = Ui.Text("STEP 1  Pick your browser");
            head.ForeColor = Theme.Amber;
            head.Location = new Point(14, 82);
            Controls.Add(head);
            int y = 104;
            var found = BrowserList.Installed();
            foreach (var b in found)
            {
                var info = b;
                var btn = Ui.Btn("Set up " + b.Name, 150);
                btn.Location = new Point(14, y);
                btn.Click += delegate { Choose(info); };
                var mark = Ui.Text("", true);
                mark.Location = new Point(176, y + 6);
                marks[b.Name] = mark;
                Controls.Add(btn); Controls.Add(mark);
                y += 32;
            }
            if (found.Count == 0)
            {
                var none = Ui.Text("No Chrome, Edge, Brave, Opera or Vivaldi found on this PC.", true);
                none.Location = new Point(14, y);
                Controls.Add(none);
                y += 28;
            }

            y = Math.Max(y + 6, 104 + 32 * 3);
            var head2 = Ui.Text("STEP 2  Follow these three steps");
            head2.ForeColor = Theme.Amber;
            head2.Location = new Point(14, y);
            Controls.Add(head2);
            steps = Ui.Text("", false);
            steps.MaximumSize = new Size(570, 0);
            steps.Location = new Point(14, y + 22);
            Controls.Add(steps);
            ShowSteps(null);

            int fy = y + 22 + 84;
            var dir = BrowserList.ExtensionDir;
            var folder = new TextBox { Text = dir, ReadOnly = true, Width = 360, Location = new Point(14, fy), BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
            var copy = Ui.Btn("Copy folder", 96); copy.Location = new Point(382, fy - 3);
            copy.Click += delegate { try { Clipboard.SetText(dir); } catch (Exception logEx) { Log.Error(logEx); } };
            var show = Ui.Btn("Open folder", 96); show.Location = new Point(484, fy - 3);
            show.Click += delegate { DlShell.Open(dir); };
            Controls.AddRange(new Control[] { folder, copy, show });

            state = Ui.Text("", true);
            state.MaximumSize = new Size(440, 0);
            state.Location = new Point(14, ClientSize.Height - 40);
            Controls.Add(state);
            var done = Ui.Btn("Done", 90);
            done.Location = new Point(ClientSize.Width - 104, ClientSize.Height - 46);
            done.Click += delegate { Close(); };
            Controls.Add(done);
            AcceptButton = done;

            poll.Tick += delegate { Refresh2(); };
            poll.Start();
            Refresh2();
            FormClosed += delegate { poll.Stop(); poll.Dispose(); };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        void Choose(BrowserList.Info b)
        {
            try { Clipboard.SetText(b.ExtensionsPage); } catch (Exception logEx) { Log.Error(logEx); }
            BrowserList.Open(b);
            ShowSteps(b);
        }

        void ShowSteps(BrowserList.Info b)
        {
            string name = b == null ? "your browser" : b.Name;
            string page = b == null ? "its Extensions page" : b.ExtensionsPage;
            string dev = b == null ? "" : "  (" + b.DevModeWhere + ")";
            steps.Text = "1.  In " + name + ", click the address bar, press Ctrl+V and Enter to open " + page + "." + (b == null ? "" : "  The address is already copied.") + "\n" +
                         "2.  Turn on Developer mode" + dev + ".\n" +
                         "3.  Click \"Load unpacked\" and choose the folder below (Copy folder, then paste it into the folder box).";
        }

        // The window follows the link: a browser row turns green when its extension is running.
        void Refresh2()
        {
            var connected = app.Bridge.Browsers;
            foreach (var kv in marks)
            {
                bool on = connected.Any(c => c.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0);
                kv.Value.Text = on ? "✓ Connected" : "";
                kv.Value.ForeColor = on ? Theme.Green : Theme.Muted;
            }
            if (connected.Count > 0)
            {
                state.Text = "✓ All set. Connected: " + string.Join(", ", connected.ToArray()) + ". Your downloads now come to PC Manager.";
                state.ForeColor = Theme.Green;
            }
            else
            {
                state.Text = "Waiting for the extension... this turns green by itself once the browser is connected.";
                state.ForeColor = Theme.Muted;
            }
        }
    }
}
