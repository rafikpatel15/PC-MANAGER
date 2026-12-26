// PC Manager - the taskbar monitor (the Taskbar only view): Mini-style cards drawn inside the Windows
// taskbar just left of the tray. Which cards show and their size (Small / Medium / Large) are picked in
// Settings > Widgets > Taskbar monitor. Windows 11 has no taskbar toolbars any more, so this is a
// see-through child window of Shell_TrayWnd; it follows the taskbar (moves, DPI) and puts itself back
// after Explorer restarts. Left click shows or hides the widget, right click opens the widget's menu.
// The user allowed this one-line view as the single exception to "no compact one-line mode".

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PCManager
{
    sealed class TaskbarStrip : LayeredWindow
    {
        // The cards the taskbar can show, in the order they appear.
        public static readonly CardKind[] Choices = { CardKind.Cpu, CardKind.Memory, CardKind.Net, CardKind.Weather, CardKind.Disk, CardKind.Battery, CardKind.Ping, CardKind.Uptime, CardKind.Timer };
        public static readonly string[] SizeNames = { "Small", "Medium", "Large" };

        IntPtr tray;
        bool hot;
        Size size;
        Point at;

        public TaskbarStrip(MonitorApp app) : base(app) { }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Attach();
        }

        // Puts the window inside the taskbar as a child (a popup would fall behind it on each click).
        bool Attach()
        {
            tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return false;
            int style = GetWindowLong(Handle, -16);
            SetWindowLong(Handle, -16, (style & ~unchecked((int)0x80000000)) | 0x40000000); // not WS_POPUP, WS_CHILD
            SetParent(Handle, tray);
            return true;
        }

        // One card's words: a small label over the reading (Medium, Large), or the reading alone (Small);
        // the network card has download over upload instead.
        sealed class Card { public CardKind Kind; public string Label, Value, Line2; public Color Color; public float W; }

        List<Card> Cards()
        {
            var d = app.Data;
            var s = app.Settings;
            var list = new List<Card>();
            foreach (var kind in Choices.Where(s.TaskbarShows))
            {
                var c = new Card { Kind = kind, Label = CardSetting.Title(kind).ToUpperInvariant(), Value = "-" };
                var own = s.CardColor(kind);
                c.Color = own.IsEmpty ? MainWidget.OwnColor(kind) : own;
                var red = Color.FromArgb(222, 60, 60);
                switch (kind)
                {
                    case CardKind.Cpu:
                        c.Value = d.CpuNow.ToString("0") + "%";
                        if (d.CpuNow >= 85) c.Color = red; else if (d.CpuNow >= 60) c.Color = Color.FromArgb(225, 140, 20);
                        break;
                    case CardKind.Memory:
                        c.Label = "RAM";
                        if (!double.IsNaN(d.RamNow)) { c.Value = d.RamNow.ToString("0") + "%"; if (d.RamNow >= 90) c.Color = red; }
                        break;
                    case CardKind.Net:
                        c.Color = Color.FromArgb(22, 46, 118); // deep blue: white text reads better than on the old pink
                        c.Value = "↓ " + Fmt.NetRate(d.Net.Down);
                        c.Line2 = "↑ " + Fmt.NetRate(d.Net.Up);
                        break;
                    case CardKind.Weather:
                        c.Label = "OUT";
                        if (d.Weather != null) c.Value = Fmt.Temp(d.Weather.Temp);
                        break;
                    case CardKind.Disk:
                        c.Label = "FREE";
                        var drive = d.Drives.OrderByDescending(x => x.Total > 0 ? x.Used / (double)x.Total : 0).FirstOrDefault();
                        if (drive != null && drive.Total > 0) { c.Value = Fmt.Bytes(drive.Free); if (drive.Used >= drive.Total * 0.9) c.Color = red; }
                        break;
                    case CardKind.Battery:
                        if (!d.HasBattery) c.Value = "AC";
                        else { c.Value = Math.Round(d.Battery * 100) + "%"; if (!d.OnAc && d.Battery <= 0.2) c.Color = red; }
                        break;
                    case CardKind.Ping:
                        if (d.PingKnown) { c.Value = d.PingMs >= 0 ? d.PingMs.ToString("0") + "ms" : "Off"; if (d.PingMs < 0) c.Color = red; }
                        break;
                    case CardKind.Uptime:
                        c.Label = "UP";
                        var up = d.Uptime;
                        c.Value = up.TotalDays >= 1 ? (int)up.TotalDays + "d " + up.Hours + "h" : up.Hours + "h " + up.Minutes + "m";
                        break;
                    default:
                        var next = TimerService.Items.OrderBy(t => t.End).FirstOrDefault();
                        if (next == null) c.Value = "None";
                        else
                        {
                            var left = next.End - DateTime.Now;
                            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                            c.Value = left.TotalHours >= 1 ? (int)left.TotalHours + ":" + left.Minutes.ToString("00") : (int)left.TotalMinutes + ":" + left.Seconds.ToString("00");
                        }
                        break;
                }
                list.Add(c);
            }
            // The power timer, while one runs: its own red card first.
            if (PowerTimer.Active)
                list.Insert(0, new Card { Kind = CardKind.Timer, Label = "\u23FB " + PowerTimer.Name(PowerTimer.Action).ToUpperInvariant(), Value = PowerTimer.Clock(PowerTimer.Left), Color = Color.FromArgb(226, 60, 72) });
            return list;
        }

        // Called with each reading (once a second) while the Taskbar only view is on.
        public override void Render()
        {
            if (!IsHandleCreated) return;
            if (tray == IntPtr.Zero || !IsWindow(tray) || GetParent(Handle) != tray)
            {
                if (!Attach()) return; // no taskbar right now (Explorer restarting): try again next second
            }
            RECT tr, nr;
            if (!GetWindowRect(tray, out tr)) return;
            IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
            int right = notify != IntPtr.Zero && GetWindowRect(notify, out nr) ? nr.Left : tr.Right - 300;
            int h = tr.Bottom - tr.Top;
            if (h <= 0 || h > 200) return; // a taskbar on the left or right side: not drawn
            float k = GetDpiForWindow(tray) / 96f;
            if (k <= 0) k = 1;

            int z = Math.Max(0, Math.Min(2, app.Settings.TaskbarSize));
            float u = new[] { 0.85f, 1f, 1.15f }[z];
            float ch = Math.Min(h - 4 * k, new[] { 28f, 38f, 44f }[z] * k), gap = 4 * k, rad = 7 * u * k;
            var cards = Cards();
            using (var label = new Font("Segoe UI", 6.5f * u * k, FontStyle.Bold, GraphicsUnit.Point))
            using (var value = new Font("Segoe UI", (z == 0 ? 9.5f : 10.5f) * u * k, FontStyle.Bold, GraphicsUnit.Point))
            using (var line = new Font("Segoe UI Semibold", (z == 0 ? 7f : 8f) * u * k, FontStyle.Regular, GraphicsUnit.Point))
            using (var probe = new Bitmap(1, 1))
            using (var pg = Graphics.FromImage(probe))
            {
                // Widths: room for the longest text a card can show, so cards don't jump as numbers change.
                foreach (var c in cards)
                {
                    float tw;
                    if (c.Kind == CardKind.Net) tw = pg.MeasureString("↓ 888 Kbps", line).Width;
                    else
                    {
                        string widest = c.Kind == CardKind.Cpu || c.Kind == CardKind.Memory || c.Kind == CardKind.Battery ? "100%" : c.Value;
                        tw = Math.Max(pg.MeasureString(widest, value).Width, pg.MeasureString(c.Value, value).Width);
                        if (z > 0) tw = Math.Max(tw, pg.MeasureString(c.Label, label).Width);
                    }
                    c.W = (float)Math.Ceiling(tw + 8 * k);
                }
                int w = cards.Count == 0 ? (int)(60 * k) : (int)Math.Ceiling(cards.Sum(c => c.W) + gap * (cards.Count - 1) + 4 * k);
                size = new Size(w, h);
                at = new Point(right - tr.Left - w - (int)(40 * k), 0); // room for the ^ (hidden icons) button, which sits just left of the tray
                var bmp = Surface(size);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    Gfx.Prepare(g);
                    // Nearly clear behind the cards, so a click between them still reaches the strip.
                    using (var b = new SolidBrush(Color.FromArgb(1, 0, 0, 0))) g.FillRectangle(b, 0, 0, w, h);
                    if (cards.Count == 0)
                        V3Glass.ShadowText(g, "Pick cards", line, Color.White, 4 * k, (h - line.GetHeight(g)) / 2, k);
                    float x = 2 * k, y = (h - ch) / 2;
                    foreach (var c in cards)
                    {
                        var r = new RectangleF(x, y, c.W, ch);
                        V3Glass.CardShadow(g, r, rad, k);
                        Gfx.SolidCard(g, r, rad, k, c.Color, hot);
                        V3Glass.CardRim(g, r, rad, k);
                        if (c.Kind == CardKind.Net)
                        {
                            float lh = line.GetHeight(g), top = r.Y + (r.Height - 2 * lh) / 2;
                            V3Glass.ShadowText(g, c.Value, line, Color.White, r.X + 4 * k, top, k);
                            V3Glass.ShadowText(g, c.Line2, line, Color.FromArgb(255, 232, 242), r.X + 4 * k, top + lh, k);
                        }
                        else if (z == 0) Center(g, c.Value, value, Color.White, r, r.Y + (r.Height - value.GetHeight(g)) / 2, k);
                        else
                        {
                            float lh = label.GetHeight(g), vh = value.GetHeight(g), top = r.Y + (r.Height - lh - vh * 0.92f) / 2;
                            Center(g, c.Label, label, Color.FromArgb(225, 255, 255, 255), r, top, k);
                            Center(g, c.Value, value, Color.White, r, top + lh * 0.9f, k);
                        }
                        x += c.W + gap;
                    }
                }
            }
            Push(size, at, 255);
        }

        static void Center(Graphics g, string s, Font f, Color c, RectangleF r, float y, float k)
        {
            float tw = Gfx.Measure(g, s, f);
            V3Glass.ShadowText(g, s, f, c, r.X + (r.Width - tw) / 2, y, k);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Render(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Render(); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left) app.ToggleWidget();
            else if (e.Button == MouseButtons.Right) app.ShowMenu();
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    }
}
