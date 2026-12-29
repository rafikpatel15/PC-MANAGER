// PC Manager - the PC tools widget: a pop-out from the Tools card. The tools are sorted into three
// groups (Clean up, Apps, Windows), each a small coloured heading over its tiles, two to a row; every
// tile has its own colour (the user picked these compact coloured tiles on 2026-12-27) and opens its window in one click (Junk cleaner, Disk space, Duplicates, Registry cleaner,
// Uninstaller, App updates, Built-in apps, Privacy, Context menu, What's using this?, Old devices).
// The user picked this grouped layout on 2026-12-27; since 2026-12-29 the tiles are matched neon
// (Gfx.SolidCard) with a small glowing icon chip at the left of each. The weekly report is the Week tab of the Today
// pop-out. (Network tools, the Network monitor and the DNS switcher are in the Network pop-out, timers
// in the Calendar pop-out, the power timer in the Power pop-out.)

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
            public string Label, Sub = "", Glyph = "";
            public Color Color;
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

        const float W = 316, Pad = 11, Gap = 4, Top = 40, HeadH = 18, TileH = 38, TileGap = 6;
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

        static Btn B(string label, string sub, string glyph, Color c, Action go) { return new Btn { Label = label, Sub = sub, Glyph = glyph, Color = c, Do = go }; }
        static Color C(int r, int g, int b) { return Color.FromArgb(r, g, b); }

        void Rebuild()
        {
            groups = new List<Group>
            {
                new Group { Name = "Clean up", Color = C(95, 227, 154), Tools = {
                    B("Junk cleaner", "temp files, caches", "\uEA99", C(34, 146, 79), Win(JunkCleanerWindow.ShowWindow)),
                    B("Disk space", "what fills my drives", "\uEDA2", C(194, 58, 68), Win(DiskSpaceWindow.ShowWindow)),
                    B("Duplicates", "same file twice", "\uE8C8", C(200, 52, 127), Win(DuplicatesWindow.ShowWindow)),
                    B("Registry cleaner", "leftovers, with undo", "\uE9F5", C(181, 122, 10), Win(RegistryCleanerWindow.ShowWindow)) } },
                new Group { Name = "Apps", Color = C(127, 176, 255), Tools = {
                    B("Uninstaller", "apps and leftovers", "\uE74D", C(44, 98, 212), Win(UninstallerWindow.ShowWindow)),
                    B("App updates", "update apps (winget)", "\uE895", C(10, 127, 178), Win(() => AppUpdatesWindow.ShowWindow(app))),
                    B("Built-in apps", "Xbox, News, Clipchamp", "\uE71D", C(122, 72, 212), Win(BuiltInAppsWindow.ShowWindow)) } },
                new Group { Name = "Windows", Color = C(196, 163, 255), Tools = {
                    B("Privacy", "ads, Copilot, tracking", "\uE72E", C(0, 138, 120), Win(PrivacyWindow.ShowWindow)),
                    B("Context menu", "right-click items", "\uE700", C(107, 71, 200), Win(ContextMenuWindow.ShowWindow)),
                    B("What's using this?", "who has a file open", "\uE721", C(200, 100, 26), Win(() => WhatsUsingWindow.ShowWindow())),
                    B("Old devices", "unplugged ones", "\uE772", C(74, 90, 120), Win(OldDevicesWindow.ShowWindow)) } },
            };
            // Gone on 2026-12-27 (the user's call): Network monitor and DNS switcher live in the Network pop-out;
            // Automate (Power timer, Auto actions) is dropped; the Power pop-out still sets a power timer.
            btns = new List<Btn>();
            float y = Top, colW = (W - 2 * Pad - TileGap) / 2;
            foreach (var grp in groups)
            {
                int rows = (grp.Tools.Count + 1) / 2;
                float gh = HeadH + rows * (TileH + TileGap) - TileGap;
                grp.Rect = new RectangleF(Pad, y, W - 2 * Pad, gh);
                for (int i = 0; i < grp.Tools.Count; i++)
                {
                    var b = grp.Tools[i];
                    b.Rect = new RectangleF(Pad + (i % 2) * (colW + TileGap), y + HeadH + (i / 2) * (TileH + TileGap), colW, TileH);
                    btns.Add(b);
                }
                y += gh + Gap;
            }
            height = y - Gap + Pad + 2;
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
            Gfx.GlassPanel(g, new RectangleF(0.5f * k, 0.5f * k, W * k - k, height * k - k), 18 * k, k, TBlue, Palette.EdgeA, Palette.EdgeB, Color.Empty);
            DrawClose(g, k);
            Gfx.Text(g, "PC tools", f.Title, Gfx.Ink, (Pad + 4) * k, (Pad - 1) * k);
            var sub = Sized(10.5f * k);
            int index = 0;
            foreach (var grp in groups)
            {
                Gfx.Text(g, grp.Name.ToUpper(CultureInfo.CurrentCulture), f.Tiny, grp.Color, (grp.Rect.X + 3) * k, (grp.Rect.Y + 1) * k);
                foreach (var b in grp.Tools)
                {
                    var u = b.Rect;
                    bool hot = hotPart == index++;
                    Gfx.SolidCard(g, S(u, k), 9 * k, k, b.Color, hot);
                    // The icon chip: frosted glass with a neon rim and glow, the tool's glyph in white.
                    var edge = Gfx.Neon(b.Color);
                    var chip = S(new RectangleF(u.X + 6, u.Y + (u.Height - 22) / 2, 22, 22), k);
                    Gfx.StrokeRounded(g, RectangleF.Inflate(chip, 1.2f * k, 1.2f * k), 7.2f * k, Gfx.A(hot ? 90 : 55, edge), 1.6f * k);
                    Gfx.FillRounded(g, chip, 6 * k, Color.FromArgb(hot ? 58 : 40, 255, 255, 255));
                    Gfx.StrokeRounded(g, chip, 6 * k, Gfx.A(220, Gfx.Lighten(edge, 0.3f)), 1f * k);
                    Gfx.Icon(g, b.Glyph, chip, Color.White, 11.5f * k);
                    float tx = u.X + 32, tw = u.Width - 32 - 3;
                    Gfx.TextFit(g, b.Label, f.Small, Color.White, tx * k, (u.Y + 4) * k, tw * k);
                    if (b.Sub.Length > 0)
                        Gfx.TextFit(g, b.Sub, sub, Color.FromArgb(215, 255, 255, 255), tx * k, (u.Y + 20) * k, tw * k);
                }
            }
        }
    }
}
