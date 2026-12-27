// PC Manager - the PC tools widget: a pop-out from the Tools card. The tools are sorted into five
// coloured groups (Clean up, Apps, Windows, Network, Automate), each a glossy panel holding small tiles,
// two to a row; every tile opens its window in one click (Junk cleaner, Disk space, Duplicates, Registry
// cleaner, Uninstaller, App updates, Built-in apps, Privacy, Context menu, What's using this?, Old
// devices, Network monitor, DNS switcher, Power timer, Auto actions). The user picked this grouped
// layout on 2026-12-27 over 15 same-size tiles. The weekly report is the Week tab of the Today pop-out.
// (Network tools are in the Network pop-out, timers in the Calendar pop-out.)

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;

namespace PCManager
{
    class ToolsDrawer : Drawer
    {
        sealed class Btn
        {
            public string Label, Sub = "";
            public Action Do;
            public RectangleF Rect;
        }

        sealed class Group
        {
            public string Name;
            public Color Color;
            public List<Btn> Tools = new List<Btn>();
            public RectangleF Rect;
        }

        const float W = 320, Pad = 14, Gap = 6, Top = 44, HeadH = 20, TileH = 34, TileGap = 4, Inner = 7;
        List<Group> groups = new List<Group>();
        List<Btn> btns = new List<Btn>();
        float height = 200;

        public ToolsDrawer(MonitorApp app) : base(app) { }

        protected override CardKind? Card { get { return CardKind.Tools; } }
        protected override SizeF BaseSize { get { return new SizeF(W, height); } }
        protected override void Opening() { Rebuild(); }

        // For --snapshot.
        public void Preview() { Rebuild(); }

        // Opens a window and puts the pop-out away.
        Action Win(Action show) { return delegate { app.CloseDrawers(); show(); }; }

        static Btn B(string label, string sub, Action go) { return new Btn { Label = label, Sub = sub, Do = go }; }

        void Rebuild()
        {
            groups = new List<Group>
            {
                new Group { Name = "Clean up", Color = TGreen, Tools = {
                    B("Junk cleaner", "temp files, caches", Win(JunkCleanerWindow.ShowWindow)),
                    B("Disk space", "what fills my drives", Win(DiskSpaceWindow.ShowWindow)),
                    B("Duplicates", "same file twice", Win(DuplicatesWindow.ShowWindow)),
                    B("Registry cleaner", "leftovers, with undo", Win(RegistryCleanerWindow.ShowWindow)) } },
                new Group { Name = "Apps", Color = TBlue, Tools = {
                    B("Uninstaller", "apps and leftovers", Win(UninstallerWindow.ShowWindow)),
                    B("App updates", "update apps (winget)", Win(() => AppUpdatesWindow.ShowWindow(app))),
                    B("Built-in apps", "Xbox, News, Clipchamp", Win(BuiltInAppsWindow.ShowWindow)) } },
                new Group { Name = "Windows", Color = TViolet, Tools = {
                    B("Privacy", "ads, Copilot, tracking", Win(PrivacyWindow.ShowWindow)),
                    B("Context menu", "right-click items", Win(ContextMenuWindow.ShowWindow)),
                    B("What's using this?", "who has a file open", Win(() => WhatsUsingWindow.ShowWindow())),
                    B("Old devices", "unplugged ones", Win(OldDevicesWindow.ShowWindow)) } },
                new Group { Name = "Network", Color = TCyan, Tools = {
                    B("Network monitor", "live speed, apps", Win(NetMonitorWindow.ShowWindow)),
                    B("DNS switcher", "faster, safer DNS", Win(DnsWindow.ShowWindow)) } },
                new Group { Name = "Automate", Color = TOrange, Tools = {
                    B("Power timer", PowerTimer.Active ? PowerTimer.LongText : "shut down later", Win(() => PowerTimer.TimerForm.ShowWindow())),
                    B("Auto actions", AutoActions.Rules.Count + (AutoActions.Rules.Count == 1 ? " rule" : " rules"), Win(AutoActionsWindow.ShowWindow)) } },
            };
            btns = new List<Btn>();
            float y = Top, colW = (W - 2 * Pad - 2 * Inner - TileGap) / 2;
            foreach (var grp in groups)
            {
                int rows = (grp.Tools.Count + 1) / 2;
                float gh = HeadH + rows * (TileH + TileGap) - TileGap + Inner;
                grp.Rect = new RectangleF(Pad, y, W - 2 * Pad, gh);
                for (int i = 0; i < grp.Tools.Count; i++)
                {
                    var b = grp.Tools[i];
                    b.Rect = new RectangleF(Pad + Inner + (i % 2) * (colW + TileGap), y + HeadH + (i / 2) * (TileH + TileGap), colW, TileH);
                    btns.Add(b);
                }
                y += gh + Gap;
            }
            height = y - Gap + Pad;
        }

        protected override int PartAt(PointF u)
        {
            for (int i = 0; i < btns.Count; i++) if (btns[i].Rect.Contains(u)) return i;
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
            var sub = Sized(10.5f * k);
            using (var dim = new SolidBrush(Color.FromArgb(60, 0, 0, 0)))
            using (var lit = new SolidBrush(Color.FromArgb(46, 255, 255, 255)))
            {
                int index = 0;
                foreach (var grp in groups)
                {
                    Tile(g, k, grp.Rect, grp.Color);
                    Gfx.Text(g, grp.Name.ToUpper(CultureInfo.CurrentCulture), f.Tiny, Color.FromArgb(220, 255, 255, 255), (grp.Rect.X + Inner + 2) * k, (grp.Rect.Y + 4) * k);
                    foreach (var b in grp.Tools)
                    {
                        var u = b.Rect;
                        bool hot = hotPart == index++;
                        using (var path = Gfx.Rounded(S(u, k), 8 * k)) g.FillPath(hot ? lit : dim, path);
                        Gfx.TextFit(g, b.Label, f.Small, Color.White, (u.X + 8) * k, (u.Y + 3) * k, (u.Width - 14) * k);
                        if (b.Sub.Length > 0)
                            Gfx.TextFit(g, b.Sub, sub, Color.FromArgb(215, 255, 255, 255), (u.X + 8) * k, (u.Y + 18) * k, (u.Width - 14) * k);
                    }
                }
            }
        }
    }
}
