// PC Manager - the PC tools widget: a pop-out from the Tools card with a button for each tool;
// each opens a window (Junk cleaner, Uninstaller, Built-in apps, Network monitor, Duplicates, Privacy, Auto actions, Context menu, Registry cleaner, Disk space, App updates, DNS switcher, What's using this?, Old devices, Power timer). The weekly
// report is the Week tab of the Today pop-out. (Network tools are in the Network pop-out, timers in the Calendar pop-out.)

using System;
using System.Collections.Generic;
using System.Drawing;

namespace PCManager
{
    class ToolsDrawer : Drawer
    {
        sealed class Btn
        {
            public string Label, Sub = "";
            public Color Color;
            public Action Do;
        }

        const float W = 320, Pad = 14, Gap = 8, Top = 44, TileH = 52;
        List<Btn> btns = new List<Btn>();
        List<RectangleF> rects = new List<RectangleF>();
        float height = 200;

        public ToolsDrawer(MonitorApp app) : base(app) { }

        protected override CardKind? Card { get { return CardKind.Tools; } }
        protected override SizeF BaseSize { get { return new SizeF(W, height); } }
        protected override void Opening() { Rebuild(); }

        // For --snapshot.
        public void Preview() { Rebuild(); }

        // Opens a window and puts the pop-out away.
        Action Win(Action show) { return delegate { app.CloseDrawers(); show(); }; }

        void Rebuild()
        {
            var list = new List<Btn>();
            list.Add(new Btn { Label = "Junk cleaner", Sub = "temp files, caches", Color = TGreen, Do = Win(JunkCleanerWindow.ShowWindow) });
            list.Add(new Btn { Label = "Uninstaller", Sub = "apps and leftovers", Color = TBlue, Do = Win(UninstallerWindow.ShowWindow) });
            list.Add(new Btn { Label = "Built-in apps", Sub = "Xbox, News, Clipchamp...", Color = TViolet, Do = Win(BuiltInAppsWindow.ShowWindow) });
            list.Add(new Btn { Label = "Network monitor", Sub = "live speed, apps online", Color = TCyan, Do = Win(NetMonitorWindow.ShowWindow) });
            list.Add(new Btn { Label = "Duplicates", Sub = "same file twice", Color = TPink, Do = Win(DuplicatesWindow.ShowWindow) });
            list.Add(new Btn { Label = "Privacy", Sub = "ads, Copilot, tracking", Color = TTeal, Do = Win(PrivacyWindow.ShowWindow) });
            list.Add(new Btn { Label = "Auto actions", Sub = AutoActions.Rules.Count + " rules", Color = TOrange, Do = Win(AutoActionsWindow.ShowWindow) });
            list.Add(new Btn { Label = "Context menu", Sub = "right-click items, style", Color = TViolet, Do = Win(ContextMenuWindow.ShowWindow) });
            list.Add(new Btn { Label = "Registry cleaner", Sub = "leftovers, with undo", Color = TGold, Do = Win(RegistryCleanerWindow.ShowWindow) });
            list.Add(new Btn { Label = "Disk space", Sub = "what fills my drives", Color = TRed, Do = Win(DiskSpaceWindow.ShowWindow) });
            list.Add(new Btn { Label = "App updates", Sub = "update apps (winget)", Color = TCyan, Do = Win(() => AppUpdatesWindow.ShowWindow(app)) });
            list.Add(new Btn { Label = "DNS switcher", Sub = "faster, safer DNS", Color = TTeal, Do = Win(DnsWindow.ShowWindow) });
            list.Add(new Btn { Label = "What's using this?", Sub = "who has a file open", Color = TGold, Do = Win(() => WhatsUsingWindow.ShowWindow()) });
            list.Add(new Btn { Label = "Old devices", Sub = "unplugged ones", Color = TViolet, Do = Win(OldDevicesWindow.ShowWindow) });
            list.Add(new Btn { Label = "Power timer", Sub = PowerTimer.Active ? PowerTimer.LongText : "shut down later", Color = TRed, Do = Win(() => PowerTimer.TimerForm.ShowWindow()) });
            btns = list;
            rects = new List<RectangleF>();
            float y = Top, colW = (W - 2 * Pad - Gap) / 2;
            int col = 0;
            foreach (var b in btns)
            {
                rects.Add(new RectangleF(Pad + col * (colW + Gap), y, colW, TileH));
                if (col == 1) { y += TileH + Gap; col = 0; } else col = 1;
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
            Gfx.Text(g, "PC tools", f.Title, Gfx.Ink, (Pad + 4) * k, (Pad - 3) * k);
            for (int i = 0; i < btns.Count && i < rects.Count; i++)
            {
                var b = btns[i];
                var u = rects[i];
                bool hot = hotPart == i;
                Tile(g, k, u, b.Color, hot);
                Gfx.TextFit(g, b.Label, f.Bold, Color.White, (u.X + 10) * k, (u.Y + 8) * k, (u.Width - 20) * k);
                if (b.Sub.Length > 0)
                    Gfx.TextFit(g, b.Sub, f.Tiny, Color.FromArgb(225, 255, 255, 255), (u.X + 10) * k, (u.Bottom - 20) * k, (u.Width - 20) * k);
            }
        }
    }
}
