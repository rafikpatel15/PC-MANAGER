// PC Manager - the PC tools widget: a pop-out from the Tools card with a button for each tool.
// Some buttons open a window; some open a second page of buttons (Network tools, Quick toggles,
// Timers) with a Back button.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace PCManager
{
    class ToolsDrawer : Drawer
    {
        sealed class Btn
        {
            public string Label, Sub = "";
            public Color Color;
            public Action Do;
            public bool Wide, Back;
        }

        const float W = 320, Pad = 14, Gap = 8, Top = 44, TileH = 52, BackH = 28;
        string page = "";   // "" = the main page, else "net", "toggles", "timers"
        List<Btn> btns = new List<Btn>();
        List<RectangleF> rects = new List<RectangleF>();
        float height = 200;

        public ToolsDrawer(MonitorApp app) : base(app) { }

        protected override CardKind? Card { get { return CardKind.Tools; } }
        protected override SizeF BaseSize { get { return new SizeF(W, height); } }
        protected override void Opening() { page = ""; Rebuild(); }

        // For --snapshot: a page of buttons.
        public void Preview(string p) { page = p; Rebuild(); }

        // Opens a window and puts the pop-out away.
        Action Win(Action show) { return delegate { app.CloseDrawers(); show(); }; }
        Action Go(string p) { return delegate { page = p; Rebuild(); Render(); }; }
        Action Stay(Action act) { return delegate { act(); Rebuild(); Render(); }; }

        void Rebuild()
        {
            var list = new List<Btn>();
            switch (page)
            {
                case "net":
                    list.Add(new Btn { Label = "Back", Back = true, Wide = true, Do = Go("") });
                    list.Add(new Btn { Label = "Ping", Sub = "latency graph", Color = TTeal, Do = Win(() => NetToolsWindow.ShowWindow(0)) });
                    list.Add(new Btn { Label = "Devices", Sub = "who is on my network", Color = TBlue, Do = Win(() => NetToolsWindow.ShowWindow(1)) });
                    list.Add(new Btn { Label = "Wi-Fi passwords", Sub = "saved networks", Color = TViolet, Do = Win(() => NetToolsWindow.ShowWindow(2)) });
                    list.Add(new Btn { Label = "Speed test", Sub = "down, up, delay", Color = TOrange, Do = Win(() => NetToolsWindow.ShowWindow(3)) });
                    break;
                case "toggles":
                    list.Add(new Btn { Label = "Back", Back = true, Wide = true, Do = Go("") });
                    list.Add(new Btn { Label = "Do not disturb", Sub = QuickToggles.DoNotDisturb ? "On" : "Off", Color = QuickToggles.DoNotDisturb ? TGreen : TBlue, Do = Stay(() => QuickToggles.DoNotDisturb = !QuickToggles.DoNotDisturb) });
                    bool? mic = AudioSwitch.MicMuted();
                    list.Add(new Btn { Label = "Microphone", Sub = mic == null ? "none found" : mic == true ? "Muted" : "Live", Color = mic == true ? TRed : TTeal, Do = Stay(() => AudioSwitch.ToggleMic()) });
                    foreach (var o in AudioSwitch.Outputs())
                    {
                        var id = o.Id;
                        list.Add(new Btn { Label = o.Name, Sub = o.IsDefault ? "In use" : "Switch to this", Color = o.IsDefault ? TGreen : TViolet, Wide = true, Do = Stay(() => AudioSwitch.MakeDefault(id)) });
                    }
                    break;
                case "timers":
                    list.Add(new Btn { Label = "Back", Back = true, Wide = true, Do = Go("") });
                    foreach (int m in new[] { 5, 10, 25, 45 })
                    {
                        int minutes = m;
                        list.Add(new Btn { Label = m + " minutes", Sub = "start a timer", Color = TGold, Do = Stay(() => TimerService.AddMinutes(minutes + " minute timer", minutes)) });
                    }
                    list.Add(new Btn { Label = "Pomodoro", Sub = "25 work / 5 break", Color = TRed, Do = Stay(() => TimerService.StartPomodoro()) });
                    list.Add(new Btn { Label = "All timers...", Sub = TimerService.Items.Count + " running", Color = TBlue, Do = Win(TimersWindow.ShowWindow) });
                    break;
                default:
                    list.Add(new Btn { Label = "Top apps", Sub = "what is using my PC", Color = TTeal, Do = Win(TopAppsWindow.ShowWindow) });
                    list.Add(new Btn { Label = "Startup apps", Sub = StartupItems.All().Count(s => s.Enabled) + " start with Windows", Color = TBlue, Do = Win(StartupWindow.ShowWindow) });
                    list.Add(new Btn { Label = "Network tools", Sub = "ping, devices, speed", Color = TViolet, Do = Go("net") });
                    list.Add(new Btn { Label = "Quick toggles", Sub = "DND, mic, speakers", Color = TPink, Do = Go("toggles") });
                    list.Add(new Btn { Label = "Timers", Sub = TimerService.Items.Count > 0 ? TimerService.Items.Count + " running" : "timer, Pomodoro", Color = TGold, Do = Go("timers") });
                    list.Add(new Btn { Label = "Auto actions", Sub = AutoActions.Rules.Count + " rules", Color = TOrange, Do = Win(AutoActionsWindow.ShowWindow) });
                    list.Add(new Btn { Label = "Weekly report", Sub = "last 7 days", Color = TGreen, Do = Win(delegate { try { MonitorApp.Open(WeeklyReport.MakeNow()); } catch (Exception ex) { app.Inform("Weekly report", ex.Message); } }) });
                    list.Add(new Btn { Label = "Cleanup", Sub = "free disk space", Color = TCyan, Do = delegate { app.CloseDrawers(); app.ToggleCleanup(); } });
                    break;
            }
            btns = list;
            rects = new List<RectangleF>();
            float y = Top, colW = (W - 2 * Pad - Gap) / 2;
            int col = 0;
            foreach (var b in btns)
            {
                float h = b.Back ? BackH : TileH;
                if (b.Wide || b.Back)
                {
                    if (col == 1) { y += TileH + Gap; col = 0; }
                    rects.Add(new RectangleF(Pad, y, W - 2 * Pad, h));
                    y += h + Gap;
                }
                else
                {
                    rects.Add(new RectangleF(Pad + col * (colW + Gap), y, colW, h));
                    if (col == 1) { y += h + Gap; col = 0; } else col = 1;
                }
            }
            if (col == 1) y += TileH + Gap;
            height = y + Pad - Gap;
        }

        protected override int PartAt(PointF u)
        {
            for (int i = 0; i < rects.Count; i++) if (rects[i].Contains(u)) return i;
            return -1;
        }

        protected override void ClickPart(int part, PointF u)
        {
            if (part >= 0 && part < btns.Count) btns[part].Do();
        }

        protected override void Draw(Graphics g, float k)
        {
            var f = fonts;
            Gfx.GlassPanel(g, new RectangleF(0.5f * k, 0.5f * k, W * k - k, height * k - k), 18 * k, k, TBlue, MainWidget.EdgeA, MainWidget.EdgeB, Color.Empty);
            DrawClose(g, k);
            string title = page == "net" ? "Network tools" : page == "toggles" ? "Quick toggles" : page == "timers" ? "Timers" : "PC tools";
            Gfx.Text(g, title, f.Title, Gfx.Ink, (Pad + 4) * k, (Pad - 3) * k);
            for (int i = 0; i < btns.Count && i < rects.Count; i++)
            {
                var b = btns[i];
                var u = rects[i];
                bool hot = hotPart == i;
                if (b.Back)
                {
                    PillButton(g, k, u, "‹  Back", Color.FromArgb(90, 100, 120), hot);
                    continue;
                }
                Tile(g, k, u, b.Color, hot);
                Gfx.TextFit(g, b.Label, f.Bold, Color.White, (u.X + 10) * k, (u.Y + 8) * k, (u.Width - 20) * k);
                if (b.Sub.Length > 0)
                    Gfx.TextFit(g, b.Sub, f.Tiny, Color.FromArgb(225, 255, 255, 255), (u.X + 10) * k, (u.Bottom - 20) * k, (u.Width - 20) * k);
            }
        }
    }
}
