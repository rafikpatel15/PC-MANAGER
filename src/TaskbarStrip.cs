// PC Manager - the taskbar monitor (the Taskbar only view): one deep-blue glass bar of sections drawn inside the Windows
// taskbar just left of the tray. Which sections show, the bar's size (Small / Medium / Large) and its text size are picked in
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

        // One section of the bar: a tiny label over the reading (Medium, Large), or the reading alone (Small);
        // the network section has the download large and the upload small under it, each with a tiny unit.
        // Color is the reading's text colour (amber or red when it needs looking at).
        sealed class Card { public CardKind Kind; public string Label, Value, Unit = "", Line2, Unit2 = ""; public Color Color = Color.White; public bool Power; public float W; }

        // The bar behind the sections: teal (the user picked it on 2026-12-27 over deep navy, which was too dark).
        static readonly Color BarColor = Color.FromArgb(0, 122, 108), PowerColor = Color.FromArgb(226, 60, 72);
        static readonly Color Amber = Color.FromArgb(255, 190, 80), Red = Color.FromArgb(255, 112, 112), CpuOrange = Color.FromArgb(255, 179, 71);
        public static readonly string[] TextNames = { "Small", "Normal", "Large", "Extra large" };

        // "512 GB" -> "512" and "GB".
        static void Split(string s, out string number, out string unit)
        {
            int sp = s.LastIndexOf(' ');
            if (sp < 0) { number = s; unit = ""; } else { number = s.Substring(0, sp); unit = s.Substring(sp + 1); }
        }

        List<Card> Cards()
        {
            var d = app.Data;
            var s = app.Settings;
            var list = new List<Card>();
            foreach (var kind in Choices.Where(s.TaskbarShows))
            {
                var c = new Card { Kind = kind, Label = CardSetting.Title(kind).ToUpperInvariant(), Value = "-" };
                string n, u;
                switch (kind)
                {
                    case CardKind.Cpu:
                        c.Value = d.CpuNow.ToString("0"); c.Unit = "%";
                        c.Color = d.CpuNow >= 85 ? Red : CpuOrange; // orange reads well on the teal bar and stands apart from the white network text; red when busy
                        break;
                    case CardKind.Memory:
                        c.Label = "RAM"; c.Color = Color.FromArgb(255, 178, 210);
                        if (!double.IsNaN(d.RamNow)) { c.Value = d.RamNow.ToString("0"); c.Unit = "%"; if (d.RamNow >= 90) c.Color = Red; }
                        break;
                    case CardKind.Net:
                        Fmt.NetRateParts(d.Net.Down, out n, out u); c.Value = n; c.Unit = u;
                        Fmt.NetRateParts(d.Net.Up, out n, out u); c.Line2 = n; c.Unit2 = u;
                        break;
                    case CardKind.Weather:
                        c.Label = "OUT"; c.Color = Color.FromArgb(160, 210, 255);
                        if (d.Weather != null) c.Value = Fmt.Temp(d.Weather.Temp);
                        break;
                    case CardKind.Disk:
                        c.Label = "FREE";
                        var drive = d.Drives.OrderByDescending(x => x.Total > 0 ? x.Used / (double)x.Total : 0).FirstOrDefault();
                        if (drive != null && drive.Total > 0) { Split(Fmt.Bytes(drive.Free), out n, out u); c.Value = n; c.Unit = u; if (drive.Used >= drive.Total * 0.9) c.Color = Red; }
                        break;
                    case CardKind.Battery:
                        c.Color = Color.FromArgb(170, 240, 150);
                        if (!d.HasBattery) c.Value = "AC";
                        else { c.Value = Math.Round(d.Battery * 100).ToString("0"); c.Unit = "%"; if (!d.OnAc && d.Battery <= 0.2) c.Color = Red; }
                        break;
                    case CardKind.Ping:
                        c.Color = Color.FromArgb(170, 240, 170);
                        if (d.PingKnown)
                        {
                            if (d.PingMs >= 0) { c.Value = d.PingMs.ToString("0"); c.Unit = "ms"; }
                            else { c.Value = "Off"; c.Color = Red; }
                        }
                        break;
                    case CardKind.Uptime:
                        c.Label = "UP";
                        var up = d.Uptime;
                        c.Value = up.TotalDays >= 1 ? (int)up.TotalDays + "d " + up.Hours + "h" : up.Hours + "h " + up.Minutes + "m";
                        break;
                    default:
                        c.Color = Color.FromArgb(255, 214, 130);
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
            // The power timer, while one runs: its own red card first, apart from the bar.
            if (PowerTimer.Active)
                list.Insert(0, new Card { Kind = CardKind.Timer, Power = true, Label = "\u23FB " + PowerTimer.Name(PowerTimer.Action).ToUpperInvariant(), Value = PowerTimer.Clock(PowerTimer.Left) });
            return list;
        }

        // Segoe UI: the baseline sits 1.079 em below the top of a line drawn with Gfx.Text, digits are 0.70 em tall.
        const float Ascent = 1.079f, Cap = 0.70f;
        static float TopFor(Font f, float baseline) { return baseline - Ascent * f.Size; }

        // Pixel fonts, made once per size.
        readonly Dictionary<int, Font> fontCache = new Dictionary<int, Font>();
        Font Px(float px, bool bold)
        {
            int key = (int)Math.Round(Math.Max(4, px) * 4) * 2 + (bold ? 1 : 0);
            Font f;
            if (!fontCache.TryGetValue(key, out f))
                fontCache[key] = f = new Font(bold ? "Segoe UI" : "Segoe UI Semibold", (key / 2) / 4f, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            return f;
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
            var drawn = Paint(h, k);
            size = drawn.Size;
            at = new Point(right - tr.Left - size.Width - (int)(40 * k), 0); // room for the ^ (hidden icons) button, which sits just left of the tray
            Push(size, at, 255);
        }

        // Draws the strip for a taskbar h pixels tall at scale k, into the window's surface (also used by --snapshot).
        public Bitmap Paint(int h, float k)
        {
            int z = Math.Max(0, Math.Min(2, app.Settings.TaskbarSize));
            float ts = new[] { 0.85f, 1f, 1.15f, 1.3f }[Math.Max(0, Math.Min(3, app.Settings.TaskbarText))];
            float ch = Math.Min(h - 4 * k, new[] { 28f, 38f, 44f }[z] * k), gap = 3 * k, rad = 5 * k, padX = 3.5f * k, room = ch - 6 * k;

            // Sizes, in pixels. Network: the download 2.5x the upload, units tiny. Others: a tiny label over
            // the reading (none on Small). Each shrinks to fit the bar's height at the larger text sizes.
            float down = Math.Min(0.55f * ch * ts, room / (Cap * 1.4f + 0.15f)), upPx = down / 2.5f, unit = Math.Min(5.6f * k * ts, upPx);
            // The other readings (CPU first) as big as the download number, the label about a third of that (the user asked for a bigger CPU).
            float val = z == 0 ? Math.Min(0.62f * ch * ts, room / Cap) : Math.Min(0.55f * ch * ts, room / (Cap + 0.12f + Cap * 0.36f)), lab = z == 0 ? 0 : Math.Max(7.5f * k, val * 0.36f);
            Font fDown = Px(down, true), fDownArrow = Px(down * 0.6f, true), fUp = Px(upPx, false), fUpArrow = Px(upPx, false), fUnit = Px(unit, false);
            Font fVal = Px(val, true), fValUnit = Px(val * 0.45f, true), fLab = Px(Math.Max(1, lab), true);

            var cards = Cards();
            using (var probe = new Bitmap(1, 1))
            using (var pg = Graphics.FromImage(probe))
            {
                // Widths: room for the longest reading a section can show, so the bar doesn't jump as numbers change.
                foreach (var c in cards)
                {
                    float tw;
                    if (c.Kind == CardKind.Net && !c.Power)
                        tw = Gfx.Measure(pg, "↓", fDownArrow) + 1.5f * k + Math.Max(Gfx.Measure(pg, "88.8", fDown), Gfx.Measure(pg, "888", fDown)) + 1.5f * k + Gfx.Measure(pg, "Mbps", fUnit);
                    else
                    {
                        bool pct = c.Unit == "%";
                        string widest = pct ? "88" : c.Value; // two digits; 100 widens it only while it lasts
                        tw = Math.Max(Gfx.Measure(pg, widest, fVal), Gfx.Measure(pg, c.Value, fVal)) + (c.Unit.Length > 0 ? 1.5f * k + Gfx.Measure(pg, c.Unit, fValUnit) : 0);
                        if (z > 0) tw = Math.Max(tw, Gfx.Measure(pg, c.Label, fLab));
                    }
                    c.W = (float)Math.Ceiling(tw + 2 * padX);
                }
                var power = cards.Where(c => c.Power).ToList();
                var inBar = cards.Where(c => !c.Power).ToList();
                float barW = inBar.Sum(c => c.W) + Math.Max(0, inBar.Count - 1) * k;
                float powW = power.Sum(c => c.W + gap);
                int w = cards.Count == 0 ? (int)(60 * k) : (int)Math.Ceiling(powW + barW + 4 * k);
                var bmp = Surface(new Size(w, h));
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    Gfx.Prepare(g);
                    // Nearly clear behind the bar, so a click beside it still reaches the strip.
                    using (var b = new SolidBrush(Color.FromArgb(1, 0, 0, 0))) g.FillRectangle(b, 0, 0, w, h);
                    if (cards.Count == 0)
                        V3Glass.ShadowText(g, "Pick cards", fLab.Size > 1 ? fLab : fUp, Color.White, 4 * k, (h - fUp.GetHeight(g)) / 2, k);
                    float x = 2 * k, y = (h - ch) / 2;
                    foreach (var c in power)
                    {
                        var r = new RectangleF(x, y, c.W, ch);
                        Glass(g, r, PowerColor, rad, k);
                        DrawSection(g, c, r, z, k, fVal, fValUnit, fLab);
                        x += c.W + gap;
                    }
                    if (inBar.Count > 0)
                    {
                        var bar = new RectangleF(x, y, barW, ch);
                        Glass(g, bar, BarColor, rad, k);
                        using (var pen = new Pen(Color.FromArgb(80, 255, 255, 255), 1f))
                        {
                            foreach (var c in inBar)
                            {
                                var r = new RectangleF(x, y, c.W, ch);
                                if (c.Kind == CardKind.Net) DrawNet(g, c, r, k, padX, fDown, fDownArrow, fUp, fUpArrow, fUnit);
                                else DrawSection(g, c, r, z, k, fVal, fValUnit, fLab);
                                x += c.W;
                                if (c != inBar[inBar.Count - 1]) { g.DrawLine(pen, x + 0.5f * k, y + ch * 0.18f, x + 0.5f * k, y + ch * 0.82f); x += k; }
                            }
                        }
                    }
                }
                return bmp;
            }
        }

        void Glass(Graphics g, RectangleF r, Color color, float rad, float k)
        {
            V3Glass.CardShadow(g, r, rad, k);
            Gfx.SolidCard(g, r, rad, k, color, hot);
            V3Glass.CardRim(g, r, rad, k);
        }

        // Download: a small arrow, the number large, the unit tiny on the same baseline; upload the same, small, under it.
        static void DrawNet(Graphics g, Card c, RectangleF r, float k, float padX, Font fDown, Font fDownArrow, Font fUp, Font fUpArrow, Font fUnit)
        {
            float lineGap = 0.15f * fDown.Size;
            float block = Cap * fDown.Size + lineGap + Cap * fUp.Size;
            float base1 = r.Y + (r.Height - block) / 2 + Cap * fDown.Size, base2 = base1 + lineGap + Cap * fUp.Size;
            float x = r.X + padX, sh = Math.Max(1, k * 0.8f);
            x += V3Glass.ShadowText(g, "↓", fDownArrow, Color.White, x, TopFor(fDownArrow, base1), sh) + 1.5f * k;
            x += V3Glass.ShadowText(g, c.Value, fDown, Color.White, x, TopFor(fDown, base1), sh) + 1.5f * k;
            V3Glass.ShadowText(g, c.Unit, fUnit, Color.FromArgb(225, 255, 255, 255), x, TopFor(fUnit, base1), 1);
            var upColor = Color.FromArgb(205, 220, 255);
            x = r.X + padX;
            x += V3Glass.ShadowText(g, "↑", fUpArrow, upColor, x, TopFor(fUpArrow, base2), 1) + 1.5f * k;
            x += V3Glass.ShadowText(g, c.Line2, fUp, upColor, x, TopFor(fUp, base2), 1) + 1.5f * k;
            V3Glass.ShadowText(g, c.Unit2, fUnit, Color.FromArgb(215, 205, 220, 255), x, TopFor(fUnit, base2), 1);
        }

        // Any other section: a tiny label over the reading (centred), or the reading alone on Small; a unit
        // like "%" small after the number.
        static void DrawSection(Graphics g, Card c, RectangleF r, int z, float k, Font fVal, Font fValUnit, Font fLab)
        {
            float sh = Math.Max(1, k * 0.8f);
            float vw = Gfx.Measure(g, c.Value, fVal), uw = c.Unit.Length > 0 ? 1.5f * k + Gfx.Measure(g, c.Unit, fValUnit) : 0;
            float labGap = 0.14f * fVal.Size;
            float block = z == 0 ? Cap * fVal.Size : Cap * fLab.Size + labGap + Cap * fVal.Size;
            float top = r.Y + (r.Height - block) / 2;
            float baseV = top + block;
            if (z > 0)
            {
                float lw = Gfx.Measure(g, c.Label, fLab);
                V3Glass.ShadowText(g, c.Label, fLab, Color.FromArgb(215, 255, 255, 255), r.X + (r.Width - lw) / 2, TopFor(fLab, top + Cap * fLab.Size), 1);
            }
            float x = r.X + (r.Width - vw - uw) / 2;
            V3Glass.ShadowText(g, c.Value, fVal, c.Color, x, TopFor(fVal, baseV), sh);
            if (uw > 0) V3Glass.ShadowText(g, c.Unit, fValUnit, c.Color, x + vw + 1.5f * k, TopFor(fValUnit, baseV), 1);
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
