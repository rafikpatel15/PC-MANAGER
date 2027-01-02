// PC Manager - the PC tools widget: a pop-out from the Tools card. The tools are sorted into three
// groups (Clean up, Apps, Windows), each a small coloured heading over its tiles, two to a row; every
// tile has its own colour (the user picked these compact coloured tiles on 2026-12-27) and opens its window in one click (Junk cleaner, Disk space, Duplicates, Registry cleaner,
// Uninstaller, App updates, Built-in apps, Privacy, Context menu, What's using this?, Old devices).
// The user picked this grouped layout on 2026-12-27; since 2026-12-29 the tiles are matched neon
// (Gfx.SolidCard) with a small glowing icon chip at the left of each. Later that day (the user's PC tools
// image, mockup 22): a header with a logo chip, the System health ring (HealthCheck; click it for what
// took points off, each with its tool) and a settings gear; a little more room; and Battery health
// (BatteryHealth.cs) in the Windows group. The weekly report is the Week tab of the Today
// pop-out. (Network tools, the Network monitor and the DNS switcher are in the Network pop-out, timers
// in the Calendar pop-out, the power timer in the Power pop-out.)

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;

namespace PCManager
{
    class ToolsDrawer : Drawer
    {
        sealed class Btn
        {
            public string Label, Sub = "", Glyph = "";
            public bool New;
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

        const float W = 258, Pad = 12, Gap = 6, HeadH = 20, TileH = 44, TileGap = 8, IssueH = 26;
        const int RingPart = 100, GearPart = 101, IssuePart = 200;
        List<Group> groups = new List<Group>();
        List<Btn> btns = new List<Btn>();
        float height = 200;
        bool healthOpen; // the list of what took points off, under the header
        List<HealthIssue> issues = new List<HealthIssue>();

        static RectangleF RingRect { get { return new RectangleF(W - 128, 6, 56, 56); } }
        static RectangleF GearRect { get { return new RectangleF(W - 62, 10, 22, 22); } }
        float IssuesTop { get { return 68; } }
        float GroupsTop { get { return IssuesTop + (healthOpen ? 18 + Math.Max(1, issues.Count) * IssueH + 8 : 0); } }
        RectangleF IssueRect(int i) { return new RectangleF(Pad, IssuesTop + 18 + i * IssueH, W - 2 * Pad, IssueH - 4); }

        public ToolsDrawer(MonitorApp app) : base(app) { }

        protected override CardKind? Card { get { return CardKind.Tools; } }
        protected override SizeF BaseSize { get { return new SizeF(W, height); } }
        protected override void Opening()
        {
            Rebuild();
            HealthCheck.Refresh(() => { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() => { Rebuild(); Render(); })); });
        }

        // For --snapshot (open: also with the health list shown, for health-open.png).
        public void Preview(bool open = false) { HealthCheck.Wait(TimeSpan.FromSeconds(20)); healthOpen = open; Rebuild(); }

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
                    B("Old devices", "unplugged ones", "\uE772", C(74, 90, 120), Win(OldDevicesWindow.ShowWindow)),
                    new Btn { Label = "Battery health", Sub = "wear and capacity", Glyph = "\uE83F", Color = C(17, 150, 104), Do = Win(BatteryHealthWindow.ShowWindow), New = true } } },
            };
            // Gone on 2026-12-27 (the user's call): Network monitor and DNS switcher live in the Network pop-out;
            // Automate (Power timer, Auto actions) is dropped; the Power pop-out still sets a power timer.
            issues = HealthCheck.Issues(app.Data);
            btns = new List<Btn>();
            float y = GroupsTop, colW = (W - 2 * Pad - TileGap) / 2;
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
            if (RingRect.Contains(u)) return RingPart;
            if (GearRect.Contains(u)) return GearPart;
            if (healthOpen) for (int i = 0; i < issues.Count; i++) if (IssueRect(i).Contains(u)) return IssuePart + i;
            for (int i = 0; i < btns.Count; i++) if (btns[i].Rect.Contains(u)) return i;
            return -1;
        }

        protected override void ClickPart(int part, PointF u)
        {
            if (part == RingPart) { healthOpen = !healthOpen; Rebuild(); Follow(true); return; }
            if (part == GearPart) { app.CloseDrawers(); app.OpenSettings(); return; }
            if (part >= IssuePart && part < IssuePart + issues.Count) { Fix(issues[part - IssuePart].Tool); return; }
            if (part >= 0 && part < btns.Count) btns[part].Do();
        }

        // The tool that fixes a health problem.
        void Fix(string tool)
        {
            app.CloseDrawers();
            if (tool == "disk") DiskSpaceWindow.ShowWindow();
            else if (tool == "junk") JunkCleanerWindow.ShowWindow();
            else if (tool == "devices") OldDevicesWindow.ShowWindow();
            else MonitorApp.Open("taskmgr.exe");
        }

        protected override void Draw(Graphics g, float k)
        {
            var f = fonts;
            Gfx.GlassPanel(g, new RectangleF(0.5f * k, 0.5f * k, W * k - k, height * k - k), 18 * k, k, TBlue, Palette.EdgeA, Palette.EdgeB, Color.Empty);
            DrawClose(g, k);
            DrawHeader(g, k);
            if (healthOpen) DrawIssues(g, k);
            var sub = Sized(11 * k);
            int index = 0;
            foreach (var grp in groups)
            {
                Gfx.Text(g, grp.Name.ToUpper(CultureInfo.CurrentCulture), f.Tiny, grp.Color, (grp.Rect.X + 3) * k, (grp.Rect.Y + 1) * k);
                foreach (var b in grp.Tools)
                {
                    var u = b.Rect;
                    bool hot = hotPart == index++;
                    Gfx.SolidCard(g, S(u, k), 10 * k, k, b.Color, hot);
                    // The icon chip: frosted glass with a neon rim and glow, the tool's glyph in white.
                    var edge = Gfx.Neon(b.Color);
                    var chip = S(new RectangleF(u.X + 8, u.Y + (u.Height - 26) / 2, 26, 26), k);
                    Gfx.StrokeRounded(g, RectangleF.Inflate(chip, 1.2f * k, 1.2f * k), 8.2f * k, Gfx.A(hot ? 90 : 55, edge), 1.6f * k);
                    Gfx.FillRounded(g, chip, 7 * k, Color.FromArgb(hot ? 58 : 40, 255, 255, 255));
                    Gfx.StrokeRounded(g, chip, 7 * k, Gfx.A(220, Gfx.Lighten(edge, 0.3f)), 1f * k);
                    Gfx.Icon(g, b.Glyph, chip, Color.White, 13 * k);
                    float tx = u.X + 40, tw = u.Width - 40 - 4;
                    // A long name shrinks to fit (down to 72%) before it is cut.
                    float fullW = Gfx.Measure(g, b.Label, f.SmallBold), room = (tw - (b.New ? 34 : 0)) * k, lw;
                    if (fullW <= room)
                    {
                        Gfx.TextFit(g, b.Label, f.SmallBold, Color.White, tx * k, (u.Y + 6) * k, tw * k);
                        lw = fullW;
                    }
                    else
                        using (var lf = new Font(f.SmallBold.FontFamily, f.SmallBold.Size * Math.Max(0.72f, room / fullW), f.SmallBold.Style, f.SmallBold.Unit))
                        {
                            Gfx.TextFit(g, b.Label, lf, Color.White, tx * k, (u.Y + 6) * k + (f.SmallBold.GetHeight(g) - lf.GetHeight(g)) / 2, tw * k);
                            lw = Math.Min(Gfx.Measure(g, b.Label, lf), tw * k);
                        }
                    if (b.New)
                    {
                        // A small NEW badge after the name.
                        var nf = Sized(8 * k);
                        var nr = new RectangleF(tx * k + lw + 5 * k, (u.Y + 8) * k, Gfx.Measure(g, "NEW", nf) + 8 * k, 13 * k);
                        Gfx.StrokeRounded(g, nr, nr.Height / 2, Color.White, 1f * k);
                        Gfx.Text(g, "NEW", nf, Color.White, nr.X + nr.Width / 2, nr.Y + (nr.Height - nf.GetHeight(g)) / 2, StringAlignment.Center);
                    }
                    if (b.Sub.Length > 0)
                        Gfx.TextFit(g, b.Sub, sub, Color.FromArgb(215, 255, 255, 255), tx * k, (u.Y + 24) * k, tw * k);
                }
            }
        }

        // The logo chip and title, the System health ring and the settings gear.
        void DrawHeader(Graphics g, float k)
        {
            var f = fonts;
            var logo = S(new RectangleF(Pad + 2, 12, 30, 30), k);
            using (var p = Gfx.Rounded(logo, 9 * k))
            using (var b = new LinearGradientBrush(logo, Color.FromArgb(47, 214, 255), Color.FromArgb(106, 63, 214), 45f))
                g.FillPath(b, p);
            Gfx.StrokeRounded(g, RectangleF.Inflate(logo, 1.5f * k, 1.5f * k), 10.5f * k, Color.FromArgb(70, 47, 214, 255), 2f * k);
            Gfx.Icon(g, "\uE90F", logo, Color.White, 15 * k);
            Gfx.Text(g, "PC tools", f.Title, Gfx.Ink, (Pad + 40) * k, 14 * k);

            // The gear: PC Manager's settings.
            var gr = S(GearRect, k);
            Gfx.FillRounded(g, gr, gr.Height / 2, Color.FromArgb(hotPart == GearPart ? 70 : 34, 255, 255, 255));
            Gfx.Icon(g, "\uE713", gr, Gfx.Ink, 11 * k);

            // The ring: the score round a dark centre, green from 80, gold 60-79, red under 60.
            var r = S(RingRect, k);
            bool ready = HealthCheck.Ready;
            int score = HealthCheck.Score(issues);
            Color c = !ready ? Color.FromArgb(120, 140, 170) : score >= 80 ? Color.FromArgb(43, 255, 142) : score >= 60 ? Color.FromArgb(255, 200, 58) : Color.FromArgb(255, 80, 90);
            bool hot = hotPart == RingPart;
            float th = 5.5f * k;
            var arc = RectangleF.Inflate(r, -th, -th);
            using (var b = new SolidBrush(Color.FromArgb(235, 10, 18, 30))) g.FillEllipse(b, RectangleF.Inflate(r, -1 * k, -1 * k));
            for (int i = 3; i >= 1; i--)
                using (var pen = new Pen(Color.FromArgb((hot ? 50 : 32) / i, c), th + i * 4 * k)) g.DrawEllipse(pen, arc);
            using (var pen = new Pen(Color.FromArgb(40, 255, 255, 255), th)) g.DrawEllipse(pen, arc);
            if (ready && score > 0)
                using (var b = new LinearGradientBrush(r, Color.FromArgb(47, 214, 255), c, 45f))
                using (var pen = new Pen(b, th) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(pen, arc, -90, 360f * score / 100);
            var nf = Sized(18 * k);
            string num = ready ? score.ToString(CultureInfo.InvariantCulture) : "…";
            float cx = r.X + r.Width / 2, ny = r.Y + r.Height / 2 - nf.GetHeight(g) / 2 - 4 * k;
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4;
                Gfx.Text(g, num, nf, Gfx.A(60, c), cx + (float)Math.Cos(a) * 1.3f * k, ny + (float)Math.Sin(a) * 1.3f * k, StringAlignment.Center);
            }
            Gfx.Text(g, num, nf, Color.White, cx, ny, StringAlignment.Center);
            var lf = Sized(7.5f * k);
            Gfx.Text(g, ready ? HealthCheck.Word(score) : "Checking", lf, Color.FromArgb(220, 230, 240, 255), cx, ny + nf.GetHeight(g) - 3 * k, StringAlignment.Center);
        }

        // Under the header while the ring is open: what took points off, each row opening its tool.
        void DrawIssues(Graphics g, float k)
        {
            var f = fonts;
            Gfx.Text(g, "SYSTEM HEALTH", f.Tiny, Color.FromArgb(95, 227, 154), (Pad + 3) * k, IssuesTop * k);
            if (issues.Count == 0)
            {
                var r0 = S(IssueRect(0), k);
                Gfx.Text(g, HealthCheck.Ready ? "Nothing to fix: drives, memory, junk and devices all look fine." : "Checking junk and old devices…", f.Small, Gfx.InkSoft, r0.X + 4 * k, r0.Y + (r0.Height - f.Small.GetHeight(g)) / 2);
                return;
            }
            for (int i = 0; i < issues.Count; i++)
            {
                var it = issues[i];
                var r = S(IssueRect(i), k);
                bool hot = hotPart == IssuePart + i;
                Gfx.FillRounded(g, r, 8 * k, Color.FromArgb(hot ? 60 : 34, 255, 255, 255));
                string pts = "-" + it.Points;
                float pw = Gfx.Measure(g, pts, f.SmallBold);
                Gfx.Text(g, pts, f.SmallBold, Color.FromArgb(255, 120, 130), r.X + 8 * k, r.Y + (r.Height - f.SmallBold.GetHeight(g)) / 2);
                string fix = (it.Tool == "disk" ? "Disk space" : it.Tool == "junk" ? "Junk cleaner" : it.Tool == "devices" ? "Old devices" : "Task Manager") + "  \u203A";
                float fw = Gfx.Measure(g, fix, f.Tiny);
                Gfx.Text(g, fix, f.Tiny, Color.FromArgb(150, 220, 255), r.Right - 8 * k, r.Y + (r.Height - f.Tiny.GetHeight(g)) / 2, StringAlignment.Far);
                Gfx.TextFit(g, it.Text, f.Small, Gfx.Ink, r.X + 16 * k + pw, r.Y + (r.Height - f.Small.GetHeight(g)) / 2, r.Width - 32 * k - pw - fw);
            }
        }
    }
}
