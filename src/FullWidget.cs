using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using PCManager.Downloads;
using DlStatus = PCManager.Downloads.Status;

namespace PCManager
{
    // ---------------------------------------------------------------- full face --
    // The Full face: System Monitor v3's tall "Gadget" column in its glass frame (V3Glass): the
    // silver bezel round blue glass, the navy title band with what the player is playing and the
    // two beads (as on Mini), then each section on its own pastel panel, top to bottom: the weather
    // on an animated sky, the CPU graph with the up time (and v3's Restart / Shut down icons), RAM,
    // the drives, the battery (only on PCs with one), the network, the music (new), the LED volume
    // meter and the Big Sur month card. Full shows the details itself: only Weather (the forecast),
    // Volume (casting), Music (the player) and Calendar (editing) open pop-outs; System opens Task
    // Manager, Downloads the Downloads window, Network nothing. Laid out in units (200 wide), times K (the display scaling times Settings.FullSize).
    //
    // Kept cheap: the frame and the quieter sections are kept as bitmaps (redrawn when what they
    // show changes); the moving parts (the weather's rain, snow, clouds, sun and stars; the LED
    // meter; the music spectrum) are redrawn on their own over a kept copy of what lies under them,
    // and only their rectangle is handed to Windows.
    sealed class FullWidget : FaceWindow
    {
        // v3's layout: the frame W wide; the content X0 in from its edges; a band at the top of the
        // glass; Top before the first section, Gap between sections, Bottom after the last.
        const float W = 200, BandH = 38, X0 = 10, TopGap = 7, Gap = 14, BottomGap = 8;
        const float BeadD = 32, BeadGap = 4;
        const float WeatherH = 60, SysH = 58, BatteryH = 40, NetworkH = 64, MusicH = 31, VolumeH = 58, DownloadsH = 37;
        const float CalHead = 27, CalWeek = 15, CalRow = 18, CalFoot = 29, CalPad = 7;
        // The music card goes this soon after the music pauses or stops (long enough not to blink
        // between two songs), and the column closes up.
        static readonly TimeSpan MusicLinger = TimeSpan.FromSeconds(3);
        static float CW { get { return W - 2 * X0; } }

        // System: the CPU graph with a usage bar under it for RAM, each drive and the battery.
        // Downloads: one slim line (how many, how far, how fast; or today's tally), "+" to add a link.
        enum Sec { System, Battery, Weather, Network, Volume, Music, Downloads, Calendar }

        // What the mouse can be over: a few fixed parts, or a section's body (SectionPart + Sec).
        const int PNone = -1, PHeader = 0, PTitle = 1, PPowerBead = 3,
                  PPrev = 6, PPlay = 7, PNext = 8, PSpeaker = 9, PVolume = 10, PGrip = 11, PFaceBead = 13,
                  PTodayBead = 15, PLibrary = 16, PAddLink = 17, PNetReset = 18, PToolsBead = 19, PDate = 20, PPill = 21, PDownloadsBead = 22, SectionPart = 100;

        // Each section's colours: its own hue (Tint) running diagonally into a partner hue (Tint2)
        // across its glass panel.
        static Color Tint(Sec s)
        {
            switch (s)
            {
                case Sec.System: return C(64, 156, 255);    // azure
                case Sec.Network: return C(16, 98, 166);    // deep ocean blue
                case Sec.Battery: return C(60, 168, 96);    // green
                case Sec.Music: return C(245, 92, 178);     // pink
                case Sec.Downloads: return C(40, 205, 135); // green
                case Sec.Volume: return C(160, 108, 255);   // violet
                case Sec.Calendar: return C(255, 118, 84);  // coral
                default: return C(90, 150, 255);            // weather (under the sky)
            }
        }
        static Color Tint2(Sec s)
        {
            switch (s)
            {
                case Sec.System: return C(118, 98, 255);    // into indigo
                case Sec.Network: return C(24, 152, 172);   // into teal
                case Sec.Battery: return C(150, 205, 90);   // into lime
                case Sec.Music: return C(255, 140, 110);    // into peach
                case Sec.Downloads: return C(40, 185, 220); // into sky blue
                case Sec.Volume: return C(225, 105, 230);   // into magenta
                case Sec.Calendar: return C(255, 180, 70);  // into amber
                default: return C(150, 120, 255);
            }
        }

        static Color C(int r, int g, int b) { return Color.FromArgb(r, g, b); }

        // v3's colours on the panels and the navy tracks.
        static readonly Color Ink = V3Glass.Ink, InkSoft = V3Glass.InkSoft, Cyan = V3Glass.Cyan, TrackSoft = V3Glass.BandSoft,
            CpuBar = C(70, 230, 120), UptimeColor = C(255, 160, 150), Halo = Color.FromArgb(230, 4, 12, 28), Grid = Color.FromArgb(30, 255, 255, 255),
            Hot = C(214, 70, 40), HotLight = C(255, 140, 90), Teal = C(34, 158, 132), TealLight = C(78, 212, 176),
            DriveLight = C(110, 215, 95), DriveDark = C(40, 150, 55), DownColor = C(120, 255, 185), UpColor = C(255, 196, 80), // download mint, upload amber: the text and the graph agree,
            SkyHalo = Color.FromArgb(230, 4, 12, 28);

        struct Item { public Sec Kind; public RectangleF Box; } // Box: the section's content, in units

        FullFonts fonts;
        Size pixelSize;
        readonly List<Item> items = new List<Item>();
        float baseH = 400;
        int hot = PNone, downPart = PNone;
        Point downAt;
        bool pressing, resizing, draggingVolume;
        float resizeFrom;
        Point resizeStart;
        int calendarVersion;
        // For --snapshot only: the player bead lit, the volume shown muted, made-up weather at a set moment.
        bool previewLit, previewMuted;
        WeatherNow previewWeather;
        string previewCity;
        double previewTime = -1;

        public FullWidget(MonitorApp app) : base(app)
        {
            app.Calendar.Changed += delegate { calendarVersion++; };
            DoLayout();
            pixelSize = PixelSize;
            Size = pixelSize;
        }

        // The text size (Settings) scales the whole column with it.
        public override float K { get { return app.Scale * app.Settings.FullSize * app.Settings.TextScale; } }
        public override bool Tall { get { return true; } }
        public override Size PixelSize { get { return new Size((int)Math.Ceiling(W * K), (int)Math.Ceiling(baseH * K)); } }

        // The largest size (up to size) at which the face is at most maxHeight pixels tall, and never
        // below the smallest size (MonitorApp.FitFull).
        public float FitSize(float size, int maxHeight)
        {
            DoLayout();
            float most = (maxHeight - 1) / (baseH * app.Scale * app.Settings.TextScale);
            return Math.Max(Settings.MinSize, Math.Min(size, most));
        }

        WeatherNow Wx { get { return previewWeather ?? app.Data.Weather; } }
        string City { get { return previewCity ?? app.Settings.WeatherName; } }
        double Time { get { return previewTime >= 0 ? previewTime : app.AnimationTime; } }

        // The weather card animates while there's a forecast to show.
        public bool SkyAnimates { get { return Wx != null && (previewWeather != null || app.Settings.HasWeatherPlace); } }

        // ---- layout, in units --------------------------------------------------------------
        static DateTime CalMonth { get { var t = DateTime.Today; return new DateTime(t.Year, t.Month, 1); } }
        static int FirstDay { get { return (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek; } }
        static DateTime CalStart { get { var m = CalMonth; return m.AddDays(-(((int)m.DayOfWeek - FirstDay + 7) % 7)); } }
        static int CalRows { get { var m = CalMonth; return ((m - CalStart).Days + DateTime.DaysInMonth(m.Year, m.Month) + 6) / 7; } }
        static float CalendarH { get { return CalHead + CalWeek + CalRows * CalRow + CalFoot; } }

        float SecHeight(Sec s)
        {
            switch (s)
            {
                case Sec.System: return SysH;
                case Sec.Battery: return BatteryH;
                case Sec.Weather: return WeatherH;
                case Sec.Network: return NetworkH;
                case Sec.Downloads: { int rows = ActiveDownloads().Count; return rows > 0 ? DlHeadH + rows * DlRowH - 2 : DownloadsIdleH; }
                case Sec.Music: return MusicH;
                case Sec.Volume: return VolumeH;
                default: return app.Settings.CalendarFull ? CalendarH : CalTodayH;
            }
        }

        // The downloads card: a row per download under way (up to DlRows), else just the heading line.
        const float DownloadsIdleH = 17, DlHeadH = 19, DlRowH = 16;
        const int DlRows = 3;

        // The Downloads bead's badge: how many downloads are running, in an orange dot at its top right.
        void DownloadsBadge(Graphics g, RectangleF r, float k)
        {
            int n = ActiveDownloads().Count;
            if (n == 0) return;
            string s = n > 9 ? "9+" : n.ToString();
            float d = r.Width * 0.46f;
            var b = new RectangleF(r.Right - d * 0.72f, r.Y - d * 0.22f, d, d);
            using (var fill = new SolidBrush(Color.FromArgb(255, 122, 26))) g.FillEllipse(fill, b);
            using (var pen = new Pen(Color.White, 1.3f * k)) g.DrawEllipse(pen, b);
            using (var f = new Font("Segoe UI", d * 0.62f, FontStyle.Bold, GraphicsUnit.Pixel))
                Gfx.Text(g, s, f, Color.White, b.X + b.Width / 2, b.Y + (b.Height - f.GetHeight(g)) / 2, StringAlignment.Center);
        }

        // The downloads under way, those moving first, at most DlRows.
        List<DownloadItem> ActiveDownloads()
        {
            var m = app.Downloads;
            if (m == null) return new List<DownloadItem>();
            return m.Items.Where(i => i.Status == DlStatus.Downloading || i.Status == DlStatus.Queued)
                          .OrderBy(i => i.Status == DlStatus.Downloading ? 0 : 1).Take(DlRows).ToList();
        }

        // The calendar card's tidy form: a date tile with what's on beside it.
        const float CalTodayH = 68, CalTile = 56;

        // The music card (a slim row under Volume) shows only while music plays; otherwise it's left
        // out and the column is shorter.
        DateTime musicLastPlaying = DateTime.MinValue;
        bool MusicShows
        {
            get
            {
                var p = app.Player;
                if (p.NowState == PlayState.Playing) { musicLastPlaying = DateTime.Now; return true; }
                return p.NowInfo != null && DateTime.Now - musicLastPlaying < MusicLinger;
            }
        }

        // The sections in order, each with its content box; the music card only while it's wanted.
        void DoLayout()
        {
            items.Clear();
            float y = V3Glass.Bezel + BandH + TopGap;
            bool music = MusicShows;
            foreach (Sec s in Enum.GetValues(typeof(Sec)))
            {
                if (s == Sec.Calendar) continue; // the date sits beside the CPU tile now; the agenda opens from it
                if (s == Sec.Music && !music) continue;
                if (s == Sec.Battery && !app.Data.HasBattery) continue; // a battery section only on laptops
                if (s == Sec.Downloads) continue; // gone since 2.3.5: the download pop-ups show running ones, the top bar's Downloads button opens the window
                if (!app.Settings.FullShows(s.ToString())) continue; // turned off in Settings > Widgets
                if (items.Count > 0) y += Gap;
                float h = SecHeight(s);
                items.Add(new Item { Kind = s, Box = new RectangleF(X0, y, CW, h) });
                y += h;
            }
            baseH = y + BottomGap + V3Glass.Bezel;
            if (Box(Sec.Weather).IsEmpty) liveSky = false; // no card, no moving sky
        }

        RectangleF Box(Sec s)
        {
            foreach (var i in items) if (i.Kind == s) return i.Box;
            return RectangleF.Empty;
        }

        // A section's pastel panel: its content box with a margin round it.
        static RectangleF PanelOf(RectangleF box) { return new RectangleF(box.X - 4, box.Y - 3, box.Width + 8, box.Height + 6); }

        float BandCy { get { return V3Glass.Bezel + 0.5f + BandH / 2; } }
        const float BandLeft = 12; // where the band's first bead sits
        // The band's beads, from the left, then Power (when on in Settings) at the right end. No player
        // bead: the Volume card's Speakers pop-out opens the library.
        // Hide to taskbar, Downloads (the Today report moved to the System pop-out on 2026-12-27), Tools, Power.
        static readonly int[] BeadParts = { PFaceBead, PDownloadsBead, PToolsBead, PPowerBead };
        int BeadCount { get { return 3 + (app.Settings.PowerButton ? 1 : 0); } }
        RectangleF BeadRect(int i)
        {
            float x = BeadParts[i] == PPowerBead ? W - 12 - BeadD : BandLeft + i * (BeadD + BeadGap);
            return new RectangleF(x, BandCy - BeadD / 2, BeadD, BeadD);
        }
        bool BeadLit(int part)
        {
            return part == PTodayBead ? app.TodayOpen : part == PToolsBead && app.ToolsOpen;
        }
        RectangleF GripRect { get { return new RectangleF(W - 13, baseH - 13, 12, 12); } }

        // The system section: the CPU tile (with the up time in small text) and today's date side by
        // side. The date tile opens the calendar; a dot on it says something is planned.
        const float TileGap = 5;
        RectangleF CpuTile { get { var b = Box(Sec.System); return new RectangleF(b.X, b.Y, (b.Width - TileGap) / 2, SysH); } }
        RectangleF DateTile { get { var b = Box(Sec.System); float w = (b.Width - TileGap) / 2; return new RectangleF(b.X + w + TileGap, b.Y, w, SysH); } }
        // The music section's parts.
        // One slim row: the song and artist at the left, a small spectrum, then previous / play-pause /
        // next at the right; the progress line along the bottom.
        RectangleF MusicButton(int i) // 0 previous, 1 play/pause, 2 next
        {
            var b = Box(Sec.Music);
            float right = b.Right - 3, y = b.Y + 3;
            var next = new RectangleF(right - 18, y + 2, 18, 18);
            var play = new RectangleF(next.X - 2 - 22, y, 22, 22);
            if (i == 2) return next;
            if (i == 1) return play;
            return new RectangleF(play.X - 2 - 18, y + 2, 18, 18);
        }
        RectangleF SpectrumRect { get { var b = Box(Sec.Music); var prev = MusicButton(0); return new RectangleF(prev.X - 5 - 28, b.Y + 6, 28, 16); } }
        RectangleF ProgressRect { get { var b = Box(Sec.Music); return new RectangleF(b.X + 5, b.Bottom - 3, b.Width - 10, 2); } }

        // The volume section's parts (v3's): the track, the speaker and the LED bar.
        // The volume card: the speaker button, "Volume" over the device, the ring with the % at the
        // right, then the live area (VolTrack) with the equaliser bars (VolLevels). There's no slider
        // (the user dropped it on 2026-12-27): dragging across the bars (VolBar) or the wheel sets it.
        RectangleF VolSpeaker { get { var b = Box(Sec.Volume); return new RectangleF(b.X + 1, b.Y + 5, 18, 18); } }
        RectangleF VolRing { get { var b = Box(Sec.Volume); return new RectangleF(b.Right - 31, b.Y - 1, 31, 31); } }
        RectangleF VolTrack { get { var b = Box(Sec.Volume); return new RectangleF(b.X, b.Y + 31, b.Width, b.Height - 31); } }
        RectangleF VolLevels { get { var t = VolTrack; return new RectangleF(t.X + 3, t.Y + 1, t.Width - 6, t.Height - 1); } }
        RectangleF VolBar { get { return VolLevels; } }

        // The downloads section's parts: the "+" (add a link) at the heading's right, the bar under it.

        RectangleF AddLinkRect { get { var b = Box(Sec.Downloads); return new RectangleF(b.Right - 18, b.Y - 1, 18, 18); } }

        static RectangleF S(RectangleF r, float k) { return new RectangleF(r.X * k, r.Y * k, r.Width * k, r.Height * k); }

        // ---- the mouse's place -------------------------------------------------------------
        int HitTest(Point pt)
        {
            var u = new PointF(pt.X / K, pt.Y / K);
            if (PowerTimer.Active && PillRect.Contains(u)) return PPill;
            for (int i = 0; i < BeadCount; i++)
                if (RectangleF.Inflate(BeadRect(i), 2, 2).Contains(u)) return BeadParts[i];
            if (GripRect.Contains(u)) return PGrip;
            if (u.Y <= V3Glass.Bezel + BandH + 2) return PHeader;
            foreach (var it in items)
            {
                var panel = PanelOf(it.Box);
                if (!panel.Contains(u)) continue;
                switch (it.Kind)
                {
                    case Sec.System:
                        if (u.X >= DateTile.X - TileGap / 2) return PDate;
                        break;
                    case Sec.Downloads:
                        if (RectangleF.Inflate(AddLinkRect, 2, 2).Contains(u)) return PAddLink;
                        break;
                    case Sec.Music:
                        for (int i = 0; i < 3; i++) if (RectangleF.Inflate(MusicButton(i), 1f, 1.5f).Contains(u)) return PPrev + i;
                        break;
                    case Sec.Volume:
                        // The speaker and the bar answer while there's something to set (the PC output, or the
                        // Google speaker while casting); the rest of the card opens the Speakers pop-out.
                        if (!app.Data.Audio.Available && !Casting) return SectionPart + (int)Sec.Volume;
                        var sp = VolSpeaker;
                        float dx = u.X - (sp.X + sp.Width / 2), dy = u.Y - (sp.Y + sp.Height / 2), sr = sp.Width / 2 + 2;
                        if (dx * dx + dy * dy <= sr * sr) return PSpeaker;
                        var t = VolTrack;
                        if (u.Y >= t.Y - 2 && u.Y <= t.Bottom + 2 && u.X >= VolBar.X - 5 && u.X <= VolBar.Right + 5) return PVolume;
                        break;
                }
                return SectionPart + (int)it.Kind;
            }
            return PNone;
        }

        // For --snapshot: the player bead lit (as while its pop-out is open), the mouse over a part
        // (-1: none) and the volume muted, without touching the PC's real volume.
        public void Preview(bool playerLit, int hoverPart, bool muted)
        {
            previewLit = playerLit;
            previewMuted = muted;
            hot = hoverPart;
            Render();
        }

        // For --snapshot: made-up weather (null: the real one) for the card, at a set moment of its
        // animation (t < 0: now), for a city.
        public void PreviewWeather(WeatherNow w, string city, double t)
        {
            previewWeather = w;
            previewCity = city;
            previewTime = t;
            Render();
        }

        // For PCM_BENCH: how many whole frames have been drawn.
        public static int WholeFrames;

        // For PCM_BENCH: the animation's moment, without drawing.
        public void SetPreviewTime(double t) { previewTime = t; }

        // ---- drawing -----------------------------------------------------------------------
        public override void Render()
        {
            if (IsDisposed) return;
            DoLayout();
            WholeFrames++;
            float k = K;
            if (fonts == null || Math.Abs(fonts.K - k) > 0.0001f)
            {
                if (fonts != null) fonts.Dispose();
                fonts = new FullFonts(k);
                sized.Clear();
            }
            var size = PixelSize;
            bool resized = size != pixelSize;
            pixelSize = size;
            var surface = Surface(size);
            using (var g = Graphics.FromImage(surface))
            {
                g.Clear(Color.Transparent);
                Gfx.Prepare(g);
                Draw(g, k);
            }
            // Everything but the moving parts is drawn: keep what lies under them, then draw them.
            KeepUnders(surface, k);
            using (var g = Graphics.FromImage(surface))
            {
                Gfx.Prepare(g);
                if (liveSky) DrawSkyLive(g, k);
                DrawMeterLive(g, k);
                DrawSpectrum(g, k);
            }
            if (resized && Visible)
            {
                // Grown (a drive added, a longer month): kept on screen.
                var wa = Screen.FromRectangle(new Rectangle(Location, size)).WorkingArea;
                var at = new Point(Math.Max(wa.Left, Math.Min(Left, wa.Right - size.Width)), Math.Max(wa.Top, Math.Min(Top, wa.Bottom - size.Height)));
                Push(size, at);
            }
            else if (resized) Push(size, Location);
            else Push(size);
        }

        void Draw(Graphics g, float k)
        {
            DrawFrame(g, k);
            DrawBand(g, k);
            if (PowerTimer.Active) DrawPill(g, k);
            DrawSeparators(g, k);
            foreach (var it in items) DrawSection(g, k, it);
            DrawGrip(g, k);
        }

        // The glass frame (bezel, glass, title band, gloss) changes only with the size.
        Bitmap frameCache;
        float frameK;
        void DrawFrame(Graphics g, float k)
        {
            var size = pixelSize;
            if (frameCache == null || frameCache.Size != size || Math.Abs(frameK - k) > 0.0001f)
            {
                if (frameCache != null) frameCache.Dispose();
                frameCache = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                frameK = k;
                using (var fg = Graphics.FromImage(frameCache))
                {
                    fg.Clear(Color.Transparent);
                    Gfx.Prepare(fg);
                    V3Glass.Frame(fg, new RectangleF(0, 0, W * k, baseH * k), k, BandH * k);
                }
            }
            var state = g.Save();
            CopyMode(g);
            var all = new Rectangle(Point.Empty, size);
            g.DrawImage(frameCache, all, all, GraphicsUnit.Pixel);
            g.Restore(state);
        }

        // The power timer's pill: right of the beads, in place of Power, while a timer runs. A click opens
        // its menu (Cancel, +15 min, Change..., and the power choices).
        RectangleF PillRect { get { float left = BandLeft + 3 * (BeadD + BeadGap) + 2, h = 26; return new RectangleF(left, BandCy - h / 2, W - 12 - left, h); } }

        void DrawPill(Graphics g, float k)
        {
            var u = PillRect;
            string key = PowerTimer.Clock(PowerTimer.Left) + "|" + (hot == PPill);
            Cached(g, "pill", S(u, k), 6 * k + 2, key, cg =>
            {
                var r = S(u, k);
                V3Glass.CardShadow(cg, r, r.Height / 2, k);
                Gfx.SolidCard(cg, r, r.Height / 2, k, Color.FromArgb(226, 60, 72), hot == PPill);
                string clock = PowerTimer.Clock(PowerTimer.Left);
                float avail = r.Width - 12 * k;
                var font = fonts.Bold;
                string s = Gfx.Measure(cg, "\u23FB " + clock, font) <= avail ? "\u23FB " + clock : clock;
                if (Gfx.Measure(cg, s, font) > avail) font = fonts.Small;
                float tw = Gfx.Measure(cg, s, font);
                V3Glass.ShadowText(cg, s, font, Color.White, r.X + (r.Width - tw) / 2, r.Y + (r.Height - font.GetHeight(cg)) / 2, k);
            });
        }

        // The title band: the beads.
        void DrawBand(Graphics g, float k)
        {
            string key = hot + "|" + pressing + "|" + downPart + "|" + BeadLit(PToolsBead) + "|" + ActiveDownloads().Count + "|" + BeadCount + "|" + PowerTimer.Active;
            var band = new RectangleF(V3Glass.Bezel, V3Glass.Bezel, W - 2 * V3Glass.Bezel, BandH + 1);
            Cached(g, "band", S(band, k), 2, key, cg =>
            {
                for (int i = 0; i < BeadCount; i++)
                {
                    int part = BeadParts[i];
                    if (part == PPowerBead && PowerTimer.Active) continue; // the pill sits there
                    bool isHot = hot == part, down = isHot && pressing && downPart == part, lit = BeadLit(part);
                    var r = S(BeadRect(i), k);
                    switch (part)
                    {
                        case PFaceBead: V3Glass.NeonBead(cg, r, k, V3Glass.NeonCyan, V3Glass.HideGlyph, 0.48f, isHot, down, lit); break;
                        case PDownloadsBead: V3Glass.NeonBead(cg, r, k, V3Glass.NeonPink, V3Glass.DownloadsGlyph, 0.48f, isHot, down, lit); DownloadsBadge(cg, r, k); break;
                        case PTodayBead: V3Glass.NeonBead(cg, r, k, V3Glass.NeonCyan, V3Glass.TodayGlyph, 0.5f, isHot, down, lit); break;
                        case PToolsBead: V3Glass.NeonBead(cg, r, k, V3Glass.NeonViolet, V3Glass.ToolsGlyph, 0.5f, isHot, down, lit); break;
                        default: V3Glass.NeonBead(cg, r, k, V3Glass.NeonRed, V3Glass.PowerGlyph, 0.52f, isHot, down, lit); break;
                    }
                }
            });
        }

        // Whether a section is lit: under the mouse, or its pop-out is open.
        bool Lit(Sec s)
        {
            // The Network card has nothing to open on Full (all it knows is on it), so it never lights.
            if (hot == SectionPart + (int)s) return true;
            switch (s)
            {
                case Sec.Weather: return app.WeatherOpen;
                case Sec.System: return app.SystemOpen;
                case Sec.Network: return app.NetworkOpen;
                case Sec.Volume: return app.SpeakersOpen;
                case Sec.Downloads: return false; // opens the Downloads window
                case Sec.Music: return app.PlayerOpen || previewLit;
                case Sec.Calendar: return app.CalendarOpen;
                default: return false;
            }
        }

        // A section's coloured glass panel: its hue at the top left running into its partner hue at
        // the bottom right, light enough for dark text, with a gloss over its top half, a soft shadow
        // under it and a bevel. Lit (under the mouse or its pop-out open), a glow of its colour round
        // it and a white rim.
        readonly float[] glowLevel = new float[8];
        float PanelPad { get { return 2 + 6 * K; } } // the room kept round a panel for its glow and shadow

        void Panel(Graphics g, RectangleF r, float k, Sec s, bool lit)
        {
            if (s == Sec.Volume || s == Sec.Music) { DarkPanel(g, r, k, s, lit); return; }
            Color a = Tint(s), b = Tint2(s);
            float radius = 6 * k, glow = glowLevel[(int)s];
            if (glow > 0.01f)
                for (int i = 4; i >= 1; i--)
                {
                    float o = i * 1.1f * k;
                    Gfx.StrokeRounded(g, RectangleF.Inflate(r, o, o), radius + o, Color.FromArgb((int)(glow * (78 - i * 16)), Gfx.Lighten(a, 0.25f)), 1.8f * k);
                }
            V3Glass.CardShadow(g, r, radius, k);
            using (var path = Gfx.Rounded(r, radius))
            {
                using (var fill = new LinearGradientBrush(RectangleF.Inflate(r, 1, 1), a, b, LinearGradientMode.ForwardDiagonal))
                {
                    fill.InterpolationColors = new ColorBlend
                    {
                        Colors = new[] { Gfx.Lighten(a, 0.64f), Gfx.Lighten(a, 0.40f), Gfx.Lighten(Gfx.Mix(a, b, 0.6f), 0.32f), Gfx.Lighten(b, 0.26f) },
                        Positions = new[] { 0f, 0.4f, 0.75f, 1f },
                    };
                    g.FillPath(fill, path);
                }
                var state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                var gloss = new RectangleF(r.X, r.Y, r.Width, r.Height * 0.5f);
                using (var gb = Gfx.Vertical(gloss, Color.FromArgb(lit ? 110 : 80, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))) g.FillRectangle(gb, gloss);
                g.Restore(state);
                using (var pen = new Pen(Gfx.A(230, V3Glass.Darken(Gfx.Mix(a, b, 0.5f), 0.45f)), 1f)) g.DrawPath(pen, path);
            }
            V3Glass.Highlight(g, r, radius, 200);
            if (lit) Gfx.StrokeRounded(g, RectangleF.Inflate(r, 0.5f, 0.5f), radius + 0.5f, Color.FromArgb((int)(120 + 115 * glow), 255, 255, 255), 1.3f * k);
        }

        // Volume and the music row (the user picked this on 2026-12-27): deep indigo glass with a cyan
        // edge, glowing cyan when lit.
        void DarkPanel(Graphics g, RectangleF r, float k, Sec s, bool lit)
        {
            float radius = 6 * k, glow = glowLevel[(int)s];
            var edge = VolumeMeter.Accent;
            if (glow > 0.01f)
                for (int i = 4; i >= 1; i--)
                {
                    float o = i * 1.1f * k;
                    Gfx.StrokeRounded(g, RectangleF.Inflate(r, o, o), radius + o, Color.FromArgb((int)(glow * (78 - i * 16)), edge), 1.8f * k);
                }
            V3Glass.CardShadow(g, r, radius, k);
            using (var path = Gfx.Rounded(r, radius))
            {
                using (var fill = new LinearGradientBrush(RectangleF.Inflate(r, 1, 1), C(36, 32, 74), C(20, 26, 51), LinearGradientMode.ForwardDiagonal)) g.FillPath(fill, path);
                var state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                var gloss = new RectangleF(r.X, r.Y, r.Width, r.Height * 0.45f);
                using (var gb = Gfx.Vertical(gloss, Color.FromArgb(lit ? 34 : 22, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))) g.FillRectangle(gb, gloss);
                g.Restore(state);
                using (var pen = new Pen(Color.FromArgb(lit ? 170 : 80, edge), 1f)) g.DrawPath(pen, path);
            }
        }

        // The recessed dark panel behind a section's graph, text or meter, deep in the section's own
        // colours (rather than v3's one navy), with a light edge along its bottom.
        static void Track(Graphics g, RectangleF r, float k, Sec s)
        {
            Color a = Tint(s), b = Tint2(s);
            float radius = 4 * k;
            using (var path = Gfx.Rounded(r, radius))
            {
                using (var fill = new LinearGradientBrush(RectangleF.Inflate(r, 1, 1), a, b, LinearGradientMode.ForwardDiagonal))
                {
                    fill.InterpolationColors = new ColorBlend
                    {
                        Colors = new[] { V3Glass.Darken(a, 0.70f), V3Glass.Darken(a, 0.80f), V3Glass.Darken(Gfx.Mix(a, b, 0.5f), 0.80f), V3Glass.Darken(b, 0.72f) },
                        Positions = new[] { 0f, 0.35f, 0.7f, 1f },
                    };
                    g.FillPath(fill, path);
                }
                var state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                var top = new RectangleF(r.X, r.Y, r.Width, Math.Min(r.Height * 0.5f, 14 * k));
                using (var gb = Gfx.Vertical(top, Color.FromArgb(34, Gfx.Lighten(a, 0.5f)), Color.FromArgb(0, a))) g.FillRectangle(gb, top);
                g.Restore(state);
                using (var pen = new Pen(Gfx.A(230, V3Glass.Darken(a, 0.88f)), 1f)) g.DrawPath(pen, path);
            }
            using (var pen = new Pen(Color.FromArgb(90, 255, 255, 255), 1f))
                g.DrawLine(pen, r.X + radius, r.Bottom + 1, r.Right - radius, r.Bottom + 1);
        }

        // ---- separators ---------------------------------------------------------------------
        float SeparatorY(int i, float k)
        {
            var above = PanelOf(items[i - 1].Box);
            var below = PanelOf(items[i].Box);
            return (float)Math.Round((above.Bottom + below.Y) / 2 * k) + 0.5f;
        }

        Color SeparatorColor(int i) { return Gfx.Mix(Tint(items[i - 1].Kind), Tint(items[i].Kind), 0.5f); }

        // Between each two cards: a thin line in a mix of their colours, glowing, brightest in the
        // middle and fading to nothing at its ends, with a small bright gem at its centre.
        void DrawSeparators(Graphics g, float k)
        {
            for (int i = 1; i < items.Count; i++)
            {
                float y = SeparatorY(i, k);
                float x1 = (X0 + 2) * k, x2 = (W - X0 - 2) * k, cx = W / 2 * k;
                var c = SeparatorColor(i);
                var hi = Gfx.Lighten(c, 0.6f);
                var span = new RectangleF(x1, y - 3 * k, x2 - x1, 6 * k);
                // The glow (two soft layers), then the line itself.
                using (var b = Gfx.Horizontal(span, Gfx.A(0, c), Gfx.A(70, c), Gfx.A(0, c)))
                    g.FillRectangle(b, x1, y - 2.6f * k, x2 - x1, 5.2f * k);
                using (var b = Gfx.Horizontal(span, Gfx.A(0, c), Gfx.A(150, Gfx.Lighten(c, 0.3f)), Gfx.A(0, c)))
                    g.FillRectangle(b, x1, y - 1.2f * k, x2 - x1, 2.4f * k);
                using (var b = Gfx.Horizontal(span, Gfx.A(0, hi), Gfx.A(230, hi), Color.FromArgb(255, 255, 255, 255), Gfx.A(230, hi), Gfx.A(0, hi)))
                    g.FillRectangle(b, x1, y - 0.6f * Math.Max(1, k), x2 - x1, 1.2f * Math.Max(1, k));
                Gem(g, k, cx, y, c);
            }
        }

        // The gem: a soft halo and a small diamond, white at its heart.
        static void Gem(Graphics g, float k, float cx, float y, Color c)
        {
            var hi = Gfx.Lighten(c, 0.6f);
            float gr = 8 * k;
            using (var halo = new GraphicsPath())
            {
                halo.AddEllipse(cx - gr, y - gr, 2 * gr, 2 * gr);
                using (var pb = new PathGradientBrush(halo) { CenterColor = Gfx.A(170, hi), SurroundColors = new[] { Gfx.A(0, c) } })
                    g.FillPath(pb, halo);
            }
            float d = 3.6f * k;
            var gem = new[] { new PointF(cx, y - d), new PointF(cx + d, y), new PointF(cx, y + d), new PointF(cx - d, y) };
            using (var gb = new LinearGradientBrush(new RectangleF(cx - d, y - d, 2 * d, 2 * d), Color.White, Gfx.Lighten(c, 0.2f), LinearGradientMode.ForwardDiagonal))
                g.FillPolygon(gb, gem);
            using (var pen = new Pen(Gfx.A(170, V3Glass.Darken(c, 0.35f)), Math.Max(0.8f, 0.7f * k))) g.DrawPolygon(pen, gem);
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, cx - 0.8f * k, y - 0.8f * k, 1.6f * k, 1.6f * k);
        }

        void DrawSection(Graphics g, float k, Item it)
        {
            var box = S(it.Box, k);
            var panel = S(PanelOf(it.Box), k);
            bool lit = Lit(it.Kind);
            float glow = lit ? 1 : 0;
            glowLevel[(int)it.Kind] = glow;
            string gk = "|g" + Math.Round(glow * 24);
            var d = app.Data;
            switch (it.Kind)
            {
                case Sec.Weather:
                    DrawWeather(g, k, box, panel, lit);
                    break;
                case Sec.System:
                    {
                        // The two tiles change a little each second; drawn again only when what they show changes.
                        string key = lit + "|" + (d.Ready ? Math.Round(d.CpuNow).ToString() : "-") + "|" + d.Ghz.ToString("0.00", CultureInfo.InvariantCulture) + "|" +
                                     (int)d.Uptime.TotalMinutes + "|" + hot + "|" + DateTime.Today.Ticks + "|" + calendarVersion + "|" + OnToday() + LaterThisWeek();
                        Cached(g, "system", panel, PanelPad, key + gk, cg =>
                        {
                            Panel(cg, panel, k, it.Kind, lit);
                            DrawSystem(cg, k);
                        });
                    }
                    break;
                case Sec.Battery:
                    {
                        string key = lit + "|" + Math.Round(d.Battery * 100) + "|" + d.OnAc + d.Charging + "|" + d.BatteryLeft / 60;
                        Cached(g, "battery", panel, PanelPad, key + gk, cg =>
                        {
                            Panel(cg, panel, k, it.Kind, lit);
                            DrawBattery(cg, k, box);
                        });
                    }
                    break;
                case Sec.Network:
                    {
                        var n = d.Net;
                        string key = lit + "|" + n.Ip + "|" + n.Connected + d.Ready + "|" + Fmt.NetRate(NetDown) + "|" + Fmt.NetRate(NetUp) + "|" +
                                     Math.Round(d.DownHistory.Sum()) + "|" + d.DownHistory.Count; // the graph
                        Cached(g, "network", panel, PanelPad, key + gk, cg =>
                        {
                            Panel(cg, panel, k, it.Kind, lit);
                            DrawNetwork(cg, k, box);
                        });
                    }
                    break;
                case Sec.Music:
                    {
                        var p = app.Player;
                        var info = p.NowInfo;
                        string key = lit + "|" + (info == null ? "-" : info.Title + "\u0001" + info.Artist) + "|" + p.NowState + "|" + (p.Queue.Count > 0) + "|" +
                                     Fmt.Clock(p.Duration) + "|" + hot + "|" + pressing + "|" + downPart;
                        Cached(g, "music", panel, PanelPad, key + gk, cg =>
                        {
                            Panel(cg, panel, k, it.Kind, lit);
                            DrawMusic(cg, k, box);
                        });
                        DrawMusicTime(g, k, box);
                    }
                    break;
                case Sec.Volume:
                    {
                        var a = d.Audio;
                        bool muted = !Casting && a.Available && (a.Muted || previewMuted); // casting: the PC may be muted on purpose
                        string key = lit + "|" + a.Available + "|" + muted + "|" + a.Volume.ToString("R", CultureInfo.InvariantCulture) + "|" + a.DeviceName + "|" + hot + "|" + pressing + "|" + downPart + "|" +
                                     (Casting ? app.Caster.Target.Name + app.Caster.State + app.Caster.Volume.ToString("0.00", CultureInfo.InvariantCulture) : "-");
                        Cached(g, "volume", panel, PanelPad, key + gk, cg =>
                        {
                            Panel(cg, panel, k, it.Kind, lit);
                            DrawVolumeStill(cg, k, box, muted);
                        });
                    }
                    break;
                case Sec.Downloads:
                    {
                        string text, detail;
                        double share;
                        bool active = DownloadsDrawer.Summary(app.Downloads, out text, out share, out detail);
                        bool addHot = hot == PAddLink, addDown = addHot && pressing && downPart == PAddLink;
                        string key = lit + "|" + text + "|" + detail + "|" + addHot + addDown + "|" +
                                     string.Join(";", ActiveDownloads().Select(i => i.FileName + i.Status + Math.Round(DlShare(i) * 400) + Fmt.Rate(i.Speed)));
                        Cached(g, "downloads", panel, PanelPad, key + gk, cg =>
                        {
                            Panel(cg, panel, k, it.Kind, lit);
                            DrawDownloads(cg, k, box, active, text, share, detail, addHot, addDown);
                        });
                    }
                    break;
                case Sec.Calendar:
                    {
                        var next = app.Calendar.Next(DateTime.Now);
                        bool full = app.Settings.CalendarFull;
                        var agenda = full ? null : Agenda();
                        string key = lit + "|" + full + "|" + DateTime.Today.Ticks + "|" + calendarVersion + "|" + app.Calendar.Items.Count + "|" +
                                     (next == null ? "-" : next.When.Ticks + next.Text) + "|" + (agenda == null ? "" : string.Join("\u0001", agenda.Select(a => a.When + a.Text)));
                        Cached(g, "calendar", panel, PanelPad, key + gk, cg =>
                        {
                            Panel(cg, panel, k, it.Kind, lit);
                            if (full) DrawCalendar(cg, k, box, next);
                            else DrawCalendarToday(cg, k, box, agenda);
                        });
                    }
                    break;
            }
        }

        // ---- weather: v3's iPhone-style card on a sky that follows the conditions ------------
        // Animated, the sky (with its panel) is drawn with the rest and kept; the text is drawn into
        // a layer of its own; each frame puts the sky back, draws the moving effects and lays the
        // text over them.
        bool liveSky;
        RectangleF skyCard;    // the card, in pixels
        Rectangle skyArea;     // the pixels kept under it
        Bitmap skyUnder, skyText;
        string skyTextKey;

        static void SkyColors(WeatherNow n, out Color top, out Color bottom)
        {
            if (n == null) { top = C(80, 156, 232); bottom = C(36, 96, 186); }
            else if (n.Code >= 95) { top = C(78, 70, 128); bottom = C(26, 22, 56); }        // a storm: bruised violet
            else if (!n.IsDay) { top = C(34, 48, 96); bottom = C(12, 18, 44); }             // night: deep navy
            else if (n.Code >= 3) { top = C(112, 132, 156); bottom = C(60, 78, 104); }      // cloudy or wet: grey
            else { top = C(80, 156, 232); bottom = C(36, 96, 186); }                        // clear: blue
        }

        void DrawWeather(Graphics g, float k, RectangleF card, RectangleF panel, bool lit)
        {
            var n = Wx;
            liveSky = SkyAnimates;
            skyCard = card;
            Color top, bottom;
            SkyColors(n, out top, out bottom);
            string key = lit + "|" + top.ToArgb() + "|" + bottom.ToArgb() + "|g" + Math.Round(glowLevel[(int)Sec.Weather] * 24);
            Cached(g, "sky", panel, PanelPad, key, cg =>
            {
                Panel(cg, panel, k, Sec.Weather, lit);
                float radius = 7 * k;
                using (var path = Gfx.Rounded(card, radius))
                {
                    var mid = Color.FromArgb((top.R + bottom.R) / 2, (top.G + bottom.G) / 2, (top.B + bottom.B) / 2);
                    using (var b = Gfx.Vertical(card, top, bottom))
                    {
                        b.InterpolationColors = new ColorBlend { Colors = new[] { top, mid, bottom }, Positions = new[] { 0f, 0.5f, 1f } };
                        cg.FillPath(b, path);
                    }
                    using (var pen = new Pen(Color.FromArgb(200, V3Glass.Darken(bottom, 0.4f)), 1f)) cg.DrawPath(pen, path);
                }
                V3Glass.Highlight(cg, card, radius, 110);
            });
            if (!liveSky) DrawWeatherText(g, k, card);
        }

        void DrawWeatherText(Graphics g, float k, RectangleF card)
        {
            var f = fonts;
            var n = Wx;
            float x = card.X, y = card.Y, w = card.Width;
            var white = Color.White;
            var soft = C(225, 236, 248);
            if (n == null)
            {
                string first = !app.Settings.HasWeatherPlace ? "Choose your city" : app.Data.WeatherError ?? "Loading weather…";
                string second = !app.Settings.HasWeatherPlace ? "Right-click > Settings > Weather" : City;
                SoftText(g, first, f.Heading, white, x + w / 2, y + 36 * k, StringAlignment.Center, k);
                SoftText(g, second, f.Body, soft, x + w / 2, y + 56 * k, StringAlignment.Center, k);
                return;
            }
            float left = x + 8 * k, right = x + w - 8 * k;
            // The city, then (as on the Mini face's card) a badge for a weather warning or rain on the way.
            bool badged = n.Alerts.Count > 0 || n.RainSoon != null;
            float cityRoom = badged ? 80 * k : 96 * k;
            Gfx.TextFit(g, City, f.Bold, white, left, y + 5 * k, cityRoom);
            float after = left + Math.Min(Gfx.Measure(g, City, f.Bold), cityRoom) + 4 * k;
            if (badged)
            {
                MainWidget.WeatherBadge(g, new RectangleF(after, y + 6 * k, 13 * k, 13 * k), n, 1f * k, 8f * k);
                after += 17 * k;
            }
            // When the last update failed and the reading is getting old, say how old.
            string stale = Stale(n);
            if (stale != null) SoftTextFit(g, stale, f.Small, Color.FromArgb(255, 255, 215, 150), after, y + 6.5f * k, right - 34 * k - after, k);
            SoftText(g, Fmt.Temp(n.Temp), f.Thin, white, left - 2 * k, y + 14 * k, StringAlignment.Near, k);

            Color glyphColor;
            string glyph = WeatherService.Glyph(n.Code, n.IsDay, out glyphColor);
            Overlay(g, glyph, f.Symbol, glyphColor, right, y + 4 * k, true, SkyHalo, k);
            string cond = WeatherService.Describe(n.Code);
            float condW = Math.Min(Gfx.Measure(g, cond, f.Body), w * 0.55f);
            SoftTextFit(g, cond, f.Body, white, right - condW, y + 27 * k, condW, k);
            SoftText(g, "H:" + Fmt.Temp(n.High) + "  L:" + Fmt.Temp(n.Low), f.Body, white, right, y + 41 * k, StringAlignment.Far, k);
            // Just the top: the hour-by-hour forecast is in the Weather pop-out.
        }

        // "40 min ago" once the forecast is older than about two refreshes (it's fetched every 15
        // minutes, so this means updates are failing); null while it's fresh.
        string Stale(WeatherNow n)
        {
            if (n == null || previewWeather != null) return null;
            var age = DateTime.Now - n.Fetched;
            if (age < TimeSpan.FromMinutes(35)) return null;
            return age < TimeSpan.FromHours(1) ? (int)age.TotalMinutes + " min ago"
                 : age < TimeSpan.FromDays(1) ? (int)age.TotalHours + " h ago" : (int)age.TotalDays + " d ago";
        }

        // The moving sky: the kept sky, this moment's effects clipped to the card, then the text.
        void DrawSkyLive(Graphics g, float k)
        {
            var n = Wx;
            if (n == null || skyUnder == null) return;
            var state = g.Save();
            using (var path = Gfx.Rounded(skyCard, 7 * k)) g.SetClip(path, CombineMode.Intersect);
            Sky.Draw(g, n, skyCard, new PointF(skyCard.Right - 18 * k, skyCard.Y + 16 * k), Time, k);
            g.Restore(state);
            state = g.Save();
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.None;
            g.DrawImage(skyText, new Rectangle(skyArea.Location, skyText.Size), new Rectangle(Point.Empty, skyText.Size), GraphicsUnit.Pixel);
            g.Restore(state);
        }

        // ~30 times a second while the face shows a forecast (MonitorApp.UpdateSky).
        public void RenderSky()
        {
            if (IsDisposed || !Visible) return;
            if (!liveSky || skyUnder == null || Math.Abs(K - underK) > 0.0001f) { Render(); return; }
            var surface = Surface(pixelSize);
            using (var g = Graphics.FromImage(surface))
            {
                CopyMode(g);
                g.DrawImage(skyUnder, skyArea, new Rectangle(Point.Empty, skyArea.Size), GraphicsUnit.Pixel);
                g.CompositingMode = CompositingMode.SourceOver;
                Gfx.Prepare(g);
                DrawSkyLive(g, K);
            }
            PushArea(pixelSize, skyArea);
        }

        // ---- system: the System pop-out's CPU and Up time tiles --------------------------------
        // Solid colours deep enough for white text: teal, turning amber when busy and red when flat out.
        static readonly Color TTeal = C(0, 124, 108), TOrange = C(200, 90, 16), TRed = C(192, 46, 56), TViolet = C(110, 60, 200), TGreen = C(28, 130, 70),
                              TBlue = C(30, 90, 208), TGold = C(186, 124, 4);

        // Semibold text made once per pixel size.
        readonly Dictionary<int, Font> sized = new Dictionary<int, Font>();
        Font Sized(float px)
        {
            int key = Math.Max(4, (int)Math.Round(px * 4));
            Font f;
            if (!sized.TryGetValue(key, out f)) sized[key] = f = new Font("Segoe UI", key / 4f, FontStyle.Bold, GraphicsUnit.Pixel);
            return f;
        }

        // A reading as large as fits (px down to minPx), with a soft shadow; returns its width.
        float BigText(Graphics g, string s, float px, float minPx, Color c, float x, float y, float width, StringAlignment align = StringAlignment.Near)
        {
            var f = Sized(px);
            float w = Gfx.Measure(g, s, f);
            if (w > width && px > minPx) { f = Sized(Math.Max(minPx, px * width / w)); w = Gfx.Measure(g, s, f); }
            Gfx.Text(g, s, f, Color.FromArgb(c.A * 3 / 5, 0, 0, 0), x, y + Math.Max(1, f.Size / 14), align);
            Gfx.Text(g, s, f, c, x, y, align);
            return w;
        }

        void TileLabel(Graphics g, float k, RectangleF r, string text, float width)
        {
            Gfx.TextFit(g, text.ToUpper(CultureInfo.CurrentCulture), fonts.Tiny, Color.FromArgb(230, 255, 255, 255), r.X + 8 * k, r.Y + 5 * k, width);
        }

        static string UpText(TimeSpan t)
        {
            if (t.TotalDays >= 1) return (int)t.TotalDays + "d " + t.Hours + "h " + t.Minutes + "m";
            if (t.TotalHours >= 1) return t.Hours + " h " + t.Minutes + " min";
            return t.Minutes + " min";
        }

        void DrawSystem(Graphics g, float k)
        {
            var d = app.Data;
            var soft = Color.FromArgb(230, 255, 255, 255);
            var cpu = S(CpuTile, k);
            Gfx.SolidCard(g, cpu, 10 * k, k, d.CpuNow >= 85 ? TRed : d.CpuNow >= 60 ? TOrange : TTeal, false);
            TileLabel(g, k, cpu, "CPU", 30 * k);
            if (d.Ready && d.Ghz > 0)
                Gfx.Text(g, d.Ghz.ToString("0.00", CultureInfo.InvariantCulture) + " GHz", fonts.Tiny, soft, cpu.Right - 7 * k, cpu.Y + 5 * k, StringAlignment.Far);
            BigText(g, d.Ready ? Math.Round(d.CpuNow) + "%" : "…", 25 * k, 14 * k, Color.White, cpu.X + 8 * k, cpu.Y + 15 * k, cpu.Width - 16 * k);
            if (d.Ready)
                Gfx.TextFit(g, "Up " + UpText(d.Uptime), fonts.Tiny, soft, cpu.X + 8 * k, cpu.Bottom - 15 * k, cpu.Width - 16 * k);

            // Today's date: the weekday, the day and month large, the year; a red dot with how many
            // things are on today, or a small white dot when something comes later this week.
            var day = S(DateTile, k);
            var today = DateTime.Today;
            bool dateHot = hot == PDate;
            Gfx.SolidCard(g, day, 10 * k, k, dateHot ? C(146, 96, 232) : TViolet, false);
            TileLabel(g, k, day, today.ToString("dddd", CultureInfo.CurrentCulture), day.Width - 30 * k);
            BigText(g, today.ToString("MMM d", CultureInfo.CurrentCulture), 21 * k, 12 * k, Color.White, day.X + 8 * k, day.Y + 17 * k, day.Width - 14 * k);
            Gfx.TextFit(g, today.ToString("yyyy", CultureInfo.CurrentCulture), fonts.Tiny, soft, day.X + 8 * k, day.Bottom - 15 * k, day.Width - 16 * k);
            int on = OnToday();
            if (on > 0)
            {
                float r = 7 * k, cx = day.Right - 9 * k, cy = day.Y + 9 * k;
                using (var b = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillEllipse(b, cx - r - 1 * k, cy - r + 0.5f * k, 2 * r + 2 * k, 2 * r + 2 * k);
                using (var b = new SolidBrush(C(255, 59, 48))) g.FillEllipse(b, cx - r, cy - r, 2 * r, 2 * r);
                using (var pen = new Pen(Color.White, 1.4f * k)) g.DrawEllipse(pen, cx - r, cy - r, 2 * r, 2 * r);
                Gfx.Text(g, on > 9 ? "9+" : on.ToString(CultureInfo.InvariantCulture), fonts.Tiny, Color.White, cx, cy - fonts.Tiny.GetHeight(g) / 2, StringAlignment.Center);
            }
            else if (LaterThisWeek())
            {
                float r = 3.5f * k, cx = day.Right - 10 * k, cy = day.Y + 10 * k;
                using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, cx - r, cy - r, 2 * r, 2 * r);
            }
        }

        // Things on today still to come (holidays, notes, reminders not yet past).
        int OnToday()
        {
            var now = DateTime.Now;
            return app.Calendar.On(DateTime.Today).Count(i => !(i.HasTime && (i.Done || i.When < now.AddMinutes(-30))));
        }

        // Anything on the days left in this week (after today).
        bool LaterThisWeek()
        {
            var today = DateTime.Today;
            int left = 6 - ((int)today.DayOfWeek - FirstDay + 7) % 7;
            for (int i = 1; i <= left; i++)
                if (app.Calendar.On(today.AddDays(i)).Count > 0) return true;
            return false;
        }

        // ---- battery (laptops): its own section ----------------------------------------------------
        void DrawBattery(Graphics g, float k, RectangleF box)
        {
            var d = app.Data;
            bool low = !d.OnAc && d.Battery <= 0.2;
            Gfx.SolidCard(g, box, 10 * k, k, low ? TRed : TGreen, false);
            TileLabel(g, k, box, d.Charging ? "Charging" : "Battery", 60 * k);
            BigText(g, Math.Round(d.Battery * 100) + "%", 21 * k, 12 * k, Color.White, box.X + 8 * k, box.Y + 14 * k, 62 * k);
            string line = d.OnAc ? (d.Charging ? "Charging" : "Plugged in") : d.BatteryLeft > 0 ? (d.BatteryLeft / 3600) + "h " + (d.BatteryLeft / 60 % 60) + "m left" : "On battery";
            float x = box.X + 76 * k, w = box.Right - 8 * k - x;
            Gfx.TextFit(g, line, fonts.Small, Color.White, x, box.Y + 6 * k, w);
            var track = new RectangleF(x, box.Y + 26 * k, w, 7 * k);
            using (var p = Gfx.Rounded(track, track.Height / 2)) using (var b = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillPath(b, p);
            var fill = new RectangleF(track.X, track.Y, (float)Math.Max(track.Height, track.Width * Math.Min(1, Math.Max(0, d.Battery))), track.Height);
            using (var p = Gfx.Rounded(fill, fill.Height / 2)) using (var b = new SolidBrush(Color.FromArgb(240, 255, 255, 255))) g.FillPath(b, p);
        }
        // A filled line graph across the track, newest sample at the right edge.
        static void AreaGraph(Graphics g, float k, RectangleF r, List<double> values, double max, Color color)
        {
            if (values.Count < 2 || max <= 0) return;
            float top = r.Y + 3 * k, bottom = r.Bottom - 1.5f * k, right = r.Right - 1.5f * k;
            float step = (r.Width - 3 * k) / (MonitorData.History - 1);
            var pts = new PointF[values.Count];
            for (int i = 0; i < pts.Length; i++)
                pts[i] = new PointF(right - (pts.Length - 1 - i) * step, bottom - (float)(Math.Max(0, Math.Min(1, values[i] / max)) * (bottom - top)));
            using (var path = new GraphicsPath())
            {
                path.AddLines(pts);
                path.AddLine(pts[pts.Length - 1].X, bottom, pts[0].X, bottom);
                path.CloseFigure();
                using (var fill = Gfx.Vertical(new RectangleF(r.X, top, r.Width, bottom - top), Color.FromArgb(170, color), Color.FromArgb(40, color))) g.FillPath(fill, path);
            }
            using (var pen = new Pen(Gfx.Lighten(color, 0.4f), 2f * k) { LineJoin = LineJoin.Round }) g.DrawLines(pen, pts);
        }

        // ---- network: download blue and large; beside it two small boxes, this PC's address (pink)
        // over the upload speed (orange).
        void DrawNetwork(Graphics g, float k, RectangleF box)
        {
            var d = app.Data;
            var n = d.Net;
            float gap = 5 * k, wd = box.Width * 0.58f;
            var down = new RectangleF(box.X, box.Y, wd, box.Height);
            var up = new RectangleF(box.X + wd + gap, box.Y, box.Width - wd - gap, box.Height);

            // Download: the last minute behind the speed.
            Gfx.SolidCard(g, down, 10 * k, k, TBlue, false);
            var clip = g.Save();
            using (var path = Gfx.Rounded(down, 10 * k)) g.SetClip(path, CombineMode.Intersect);
            double top = Math.Max(8 * 1024, d.DownHistory.DefaultIfEmpty(0).Max() * 1.1);
            Sparkline(g, k, new RectangleF(down.X + 2 * k, down.Y + down.Height * 0.5f, down.Width - 4 * k, down.Height * 0.5f - 2 * k), d.DownHistory, top, C(190, 220, 255));
            g.Restore(clip);
            TileLabel(g, k, down, Fmt.Down + "  Download", down.Width - 16 * k);
            string dn, du;
            Fmt.NetRateParts(NetDown, out dn, out du);
            float uw = Gfx.Measure(g, du, fonts.Tiny);
            float nw = BigText(g, dn, 30 * k, 16 * k, Color.White, down.X + 8 * k, down.Y + 15 * k, down.Width - 16 * k - uw - 4 * k);
            Gfx.Text(g, du, fonts.Tiny, Color.FromArgb(235, 255, 255, 255), down.X + 8 * k + nw + 4 * k, down.Y + 36 * k);

            // Beside it, two small boxes: this PC's address on top (pink), the upload speed under it (orange).
            var soft = Color.FromArgb(225, 255, 255, 255);
            float half = (up.Height - gap) / 2;
            var ipBox = new RectangleF(up.X, up.Y, up.Width, half);
            var upBox = new RectangleF(up.X, up.Y + half + gap, up.Width, half);

            Gfx.SolidCard(g, ipBox, 8 * k, k, C(58, 52, 128), false); // deep indigo (the user picked it on 2026-12-27)
            Gfx.TextFit(g, "MY IP", fonts.Tiny, soft, ipBox.X + 7 * k, ipBox.Y + 3 * k, ipBox.Width - 14 * k);
            string ip = !n.Connected && d.Ready ? "Offline" : string.IsNullOrEmpty(n.Ip) ? "-" : n.Ip;
            BigText(g, ip, 11.5f * k, 7.5f * k, Color.White, ipBox.X + 7 * k, ipBox.Y + 14 * k, ipBox.Width - 13 * k);

            Gfx.SolidCard(g, upBox, 8 * k, k, C(226, 112, 20), false);
            Gfx.TextFit(g, Fmt.Up + " UPLOAD", fonts.Tiny, soft, upBox.X + 7 * k, upBox.Y + 3 * k, upBox.Width - 14 * k);
            string un, uu;
            Fmt.NetRateParts(NetUp, out un, out uu);
            float uuw = Gfx.Measure(g, uu, fonts.Tiny);
            float unw = BigText(g, un, 12.5f * k, 8 * k, Color.White, upBox.X + 7 * k, upBox.Y + 13.5f * k, upBox.Width - 14 * k - uuw - 3 * k);
            Gfx.Text(g, uu, fonts.Tiny, soft, upBox.X + 7 * k + unw + 3 * k, upBox.Y + 16 * k);
        }
        double NetDown { get { return app.Data.Net.Down; } }
        double NetUp { get { return app.Data.Net.Up; } }

        // A faint line graph with a soft fill, newest at the right, for behind text.
        static void Sparkline(Graphics g, float k, RectangleF r, List<double> values, double max, Color color)
        {
            if (values.Count < 2 || max <= 0) return;
            float step = r.Width / (MonitorData.History - 1);
            var pts = new PointF[values.Count];
            for (int i = 0; i < pts.Length; i++)
                pts[i] = new PointF(r.Right - (pts.Length - 1 - i) * step, r.Bottom - (float)(Math.Max(0, Math.Min(1, values[i] / max)) * r.Height));
            using (var path = new GraphicsPath())
            {
                path.AddLines(pts);
                path.AddLine(pts[pts.Length - 1].X, r.Bottom, pts[0].X, r.Bottom);
                path.CloseFigure();
                using (var fill = Gfx.Vertical(r, Color.FromArgb(60, color), Color.FromArgb(8, color))) g.FillPath(fill, path);
            }
            using (var pen = new Pen(Color.FromArgb(215, color), 2f * k) { LineJoin = LineJoin.Round }) g.DrawLines(pen, pts);
        }

        // ---- music (new): the track, the transport, a progress line and a small spectrum ------
        // On a navy track like the network's. Playing: the song in white and the artist in cyan;
        // paused, dimmer; nothing loaded, a quiet line saying so. Clicking it (not a button) opens
        // the player.
        static readonly Color[] SpecColors = { C(0, 210, 255), C(150, 100, 255), C(255, 70, 190) };
        readonly float[] rawBars = new float[32], bars = new float[8];

        void DrawMusic(Graphics g, float k, RectangleF box)
        {
            var f = fonts;
            var p = app.Player;
            var info = p.NowInfo;
            bool playing = p.NowState == PlayState.Playing;
            float x = box.X + 6 * k, w = S(SpectrumRect, k).X - 5 * k - x;
            string title = info == null ? "Music" : string.IsNullOrEmpty(info.Title) ? "Unknown title" : info.Title;
            V3Glass.ShadowTextFit(g, title, f.Bold, playing ? Color.White : C(205, 216, 230), x, box.Y + 2.5f * k, w, k);
            if (info != null && !string.IsNullOrEmpty(info.Artist))
                Gfx.TextFit(g, info.Artist, f.Small, playing ? Cyan : Gfx.A(185, Cyan), x, box.Y + 15.5f * k, w);

            // Previous, play / pause, next: v3's round icon buttons.
            bool any = p.Queue.Count > 0 || info != null;
            string[] glyphs = { "", playing ? "" : "", "" };
            for (int i = 0; i < 3; i++)
            {
                int part = PPrev + i;
                bool isHot = hot == part;
                var c = i == 1 ? Cyan : any ? C(185, 205, 230) : C(110, 125, 150);
                IconButton(g, k, S(MusicButton(i), k), glyphs[i], c, isHot, isHot && pressing && downPart == part);
            }

            // The progress line's track (its fill is drawn each second by DrawMusicTime).
            var pr = S(ProgressRect, k);
            Gfx.FillRounded(g, pr, pr.Height / 2, Color.FromArgb(40, 255, 255, 255));

            // The spectrum's floor: a row of faint dots (its bars are drawn live over it).
            var sp = S(SpectrumRect, k);
            float gap = 1.2f * k, bw = (sp.Width - gap * (bars.Length - 1)) / bars.Length;
            using (var b = new SolidBrush(Color.FromArgb(26, 255, 255, 255)))
                for (int i = 0; i < bars.Length; i++) g.FillRectangle(b, sp.X + i * (bw + gap), sp.Bottom - 1.5f * k, bw, 1.5f * k);
        }

        // What moves each second: the progress line.
        void DrawMusicTime(Graphics g, float k, RectangleF box)
        {
            var p = app.Player;
            if (p.NowInfo == null) return;
            double dur = p.Duration, pos = p.Position;
            if (dur <= 0) return;
            var pr = S(ProgressRect, k);
            float share = (float)Math.Max(0, Math.Min(1, pos / dur));
            if (share <= 0) return;
            var fill = new RectangleF(pr.X, pr.Y, Math.Max(pr.Height, pr.Width * share), pr.Height);
            using (var b = Gfx.Horizontal(new RectangleF(pr.X, pr.Y, pr.Width, pr.Height), SpecColors))
            using (var path = Gfx.Rounded(fill, pr.Height / 2)) g.FillPath(b, path);
        }

        // The spectrum's bars (live, with the meter): straight up, easing down.
        void DrawSpectrum(Graphics g, float k)
        {
            var p = app.Player;
            if (Box(Sec.Music).IsEmpty) return; // the card isn't shown (laid out again on the next whole redraw)
            bool live = p.NowState == PlayState.Playing && p.Spectrum(rawBars);
            bool anyBar = false;
            for (int i = 0; i < bars.Length; i++)
            {
                float v = live ? Math.Max(Math.Max(rawBars[4 * i], rawBars[4 * i + 1]), Math.Max(rawBars[4 * i + 2], rawBars[4 * i + 3])) : 0;
                bars[i] = v > bars[i] ? v : bars[i] * (live ? 0.86f : 0f);
                if (bars[i] > 0.01f) anyBar = true;
            }
            if (!anyBar) return;
            var sp = S(SpectrumRect, k);
            float gap = 1.2f * k, bw = (sp.Width - gap * (bars.Length - 1)) / bars.Length;
            for (int i = 0; i < bars.Length; i++)
            {
                float h = Math.Max(1.5f * k, bars[i] * sp.Height);
                var c = Gfx.Mix(i < bars.Length / 2 ? SpecColors[0] : SpecColors[1], i < bars.Length / 2 ? SpecColors[1] : SpecColors[2], (i % (bars.Length / 2)) / (float)(bars.Length / 2));
                var r = new RectangleF(sp.X + i * (bw + gap), sp.Bottom - h, bw, h);
                using (var b = Gfx.Vertical(r, Gfx.Lighten(c, 0.35f), c)) g.FillRectangle(b, r);
            }
        }

        // ---- volume: v3's section, with the shared LED meter --------------------------------
        readonly VolumeMeter meter = new VolumeMeter();
        static readonly Color VolInk = C(220, 248, 255), VolSoft = C(150, 196, 222), VolPct = C(127, 233, 255);

        // Casting to a Google speaker: the card shows the speaker and its volume, and the bar sets it.
        bool Casting { get { return app.Caster.Active && app.Caster.Target != null; } }
        float ShownVolume
        {
            get
            {
                if (Casting) return (float)Math.Max(0, Math.Min(1, app.Caster.Volume >= 0 ? app.Caster.Volume : 0));
                return Math.Max(0, Math.Min(1, app.Data.Audio.Volume));
            }
        }

        void DrawVolumeStill(Graphics g, float k, RectangleF box, bool muted)
        {
            var f = fonts;
            var a = app.Data.Audio;
            bool casting = Casting;
            bool on = a.Available || casting;
            bool spHot = hot == PSpeaker;
            var sp = S(VolSpeaker, k);
            meter.DrawSpeaker(g, sp, k, on, muted, ShownVolume, spHot, spHot && pressing && downPart == PSpeaker);
            float tx = sp.Right + 7 * k;
            Gfx.Text(g, "Volume", f.Heading, VolInk, tx, box.Y);

            // The ring with the percentage in it (a big number and a small %).
            var ring = S(VolRing, k);
            bool unknown = casting && app.Caster.Volume < 0;
            meter.DrawRing(g, ring, k, on && !unknown, muted, ShownVolume);
            if (on)
            {
                string num = unknown ? "…" : Math.Round(ShownVolume * 100).ToString("0", CultureInfo.InvariantCulture);
                var nf = num.Length >= 3 ? f.Small : f.Bold;
                float nw = Gfx.Measure(g, num, nf), pw = unknown ? 0 : Gfx.Measure(g, "%", f.Tiny) * 0.9f;
                float nx = ring.X + (ring.Width - nw - pw) / 2, ny = ring.Y + (ring.Height - nf.GetHeight(g)) / 2;
                Gfx.Text(g, num, nf, muted ? VolumeMeter.Muted : Color.White, nx, ny);
                if (!unknown) Gfx.Text(g, "%", f.Tiny, muted ? VolumeMeter.Muted : VolPct, nx + nw - 0.5f * k, ny + nf.GetHeight(g) - f.Tiny.GetHeight(g) - 1.2f * k);
            }

            float left = tx, right = ring.X + 4 * k;
            float dy = box.Y + 15.5f * k;
            if (casting)
            {
                // A cast icon, then the speaker's name in violet.
                var ic = new RectangleF(left, dy, 13 * k, 13 * k);
                Gfx.Icon(g, "", ic, C(176, 150, 255), 10 * k);
                Gfx.TextFit(g, app.Caster.Target.Name, f.Small, C(196, 178, 255), ic.Right + 3 * k, dy + 0.5f * k, right - 6 * k - ic.Right - 3 * k);
            }
            else Gfx.TextFit(g, muted ? "Muted" : a.Available ? Fmt.Device(a.DeviceName) : "No sound output", f.Small, muted ? VolumeMeter.Muted : VolSoft, left, dy + 0.5f * k, right - 6 * k - left);
            meter.DrawStill(g, S(VolLevels, k), k);
        }

        void DrawMeterLive(Graphics g, float k)
        {
            if (Box(Sec.Volume).IsEmpty) return; // the card is turned off
            var a = app.Data.Audio;
            bool on = a.Available || Casting, muted = !Casting && a.Available && (a.Muted || previewMuted);
            meter.DrawLive(g, S(VolTrack, k), S(VolLevels, k), k, on && !muted, a.Level, a.PeakHold, a.Beat);
        }

        // ---- downloads: "Downloads" with a "+" button, then a row per download under way ------------
        // While downloading the bar fills with the overall progress and shows the speed at its right;
        // otherwise it shows today's tally. Clicking the card opens the Downloads window.
        void DrawDownloads(Graphics g, float k, RectangleF box, bool active, string text, double share, string detail, bool addHot, bool addDown)
        {
            var f = fonts;
            Gfx.Text(g, "Downloads", f.Heading, Ink, box.X, box.Y);
            IconButton(g, k, S(AddLinkRect, k), "", Color.White, addHot, addDown);
            if (!active)
            {
                // Nothing downloading: one slim line, today's tally beside the heading.
                // The pop-out's words, made short enough for the room beside the heading.
                string tally = text.Replace(" finished today", " today").Replace("Nothing downloading", "Idle").Replace("No downloads yet", "None yet") +
                               (detail.Length > 0 ? " · " + detail : "");
                float tx = box.X + Gfx.Measure(g, "Downloads", f.Heading) + 6 * k;
                Gfx.TextFit(g, tally, f.Small, InkSoft, tx, box.Y + 2.5f * k, S(AddLinkRect, k).X - 4 * k - tx);
                return;
            }
            // Each download on a row of its own (up to DlRows): a navy track filled to how far it
            // is, the file's name, and its percent and speed (or "Queued"). More than that: the
            // count beside the heading.
            var rows = ActiveDownloads();
            int count = app.Downloads == null ? 0 : app.Downloads.Items.Count(i => i.Status == DlStatus.Downloading || i.Status == DlStatus.Queued);
            if (count > rows.Count)
            {
                float hx = box.X + Gfx.Measure(g, "Downloads", f.Heading) + 6 * k;
                Gfx.TextFit(g, count + " active", f.Small, InkSoft, hx, box.Y + 2.5f * k, S(AddLinkRect, k).X - 4 * k - hx);
            }
            float pad = 5 * k;
            for (int i = 0; i < rows.Count; i++)
            {
                var it = rows[i];
                var t = S(new RectangleF(Box(Sec.Downloads).X, Box(Sec.Downloads).Y + DlHeadH + i * DlRowH, Box(Sec.Downloads).Width, DlRowH - 2), k);
                Track(g, t, k, Sec.Downloads);
                double part = DlShare(it);
                if (part > 0)
                {
                    var fill = new RectangleF(t.X + 1.5f * k, t.Y + 1.5f * k, Math.Max(4 * k, (t.Width - 3 * k) * (float)part), t.Height - 3 * k);
                    using (var b = Gfx.Horizontal(fill, new[] { C(14, 128, 96), C(26, 150, 170) }))
                    using (var path = Gfx.Rounded(fill, 2.5f * k)) g.FillPath(b, path);
                }
                bool queued = it.Status == DlStatus.Queued;
                string right = queued ? "Queued" : (it.Size > 0 ? Fmt.Percent(part) + "  " : "") + (it.Speed > 0 ? Fmt.Rate(it.Speed) : "…");
                float rw = Gfx.Measure(g, right, f.Small);
                float ty = t.Y + (t.Height - f.Small.GetHeight(g)) / 2;
                V3Glass.ShadowTextFit(g, string.IsNullOrEmpty(it.FileName) ? "Download" : it.FileName, f.Small, Color.White, t.X + pad, ty, t.Width - 2 * pad - rw - 6 * k, k);
                Shade(g, right, f.Small, queued ? TrackSoft : C(255, 235, 140), t.Right - pad, ty, true, k);
            }
        }

        // How far a download is (0..1).
        static double DlShare(DownloadItem it) { return it.Size > 0 ? Math.Min(1, it.Done / (double)it.Size) : 0; }

        // ---- calendar: v3's macOS Big Sur month card ----------------------------------------
        // The month's name in red, single-letter weekdays, weekends in grey, today in a red disc and
        // a dot under days with reminders (orange) or notes (green); the next reminder at the foot.
        static readonly string CalFamily = PickFamily("Segoe UI Variable Text", "Segoe UI");

        static string PickFamily(params string[] names)
        {
            foreach (var n in names)
                try { using (new FontFamily(n)) return n; }
                catch (ArgumentException logEx) { Log.Error(logEx); }
            return "Segoe UI";
        }

        // ---- the calendar's tidy form: today's date in a tile, what's on beside it ------------
        struct AgendaLine { public string When, Text; public Color Color; }

        // Today's holidays, reminders still to come and notes; when today has nothing, the next
        // thing coming (with its day). At most three lines.
        List<AgendaLine> Agenda()
        {
            var cal = app.Calendar;
            var now = DateTime.Now;
            var list = new List<AgendaLine>();
            foreach (var i in cal.On(DateTime.Today))
            {
                if (i.HasTime && (i.Done || i.When < now.AddMinutes(-30))) continue; // gone by
                list.Add(new AgendaLine
                {
                    When = i.HasTime ? i.When.ToString("h:mm tt", CultureInfo.CurrentCulture) : "",
                    Text = (i.Text ?? "").Replace("\r", "").Replace("\n", " "), Color = CalendarStore.ColorOf(i),
                });
                if (list.Count == 3) break;
            }
            if (list.Count == 0)
            {
                var next = cal.Next(now);
                if (next != null)
                    list.Add(new AgendaLine
                    {
                        When = next.When.Date == DateTime.Today.AddDays(1) ? "Tomorrow" : next.When.ToString("ddd d", CultureInfo.CurrentCulture),
                        Text = next.When.ToString("h:mm tt", CultureInfo.CurrentCulture) + "  " + (next.Text ?? "").Replace("\r", "").Replace("\n", " "),
                        Color = CalendarStore.ColorOf(next),
                    });
            }
            return list;
        }

        void DrawCalendarToday(Graphics g, float k, RectangleF card, List<AgendaLine> agenda)
        {
            var f = fonts;
            var today = DateTime.Today;
            Color ink = C(245, 245, 247), grey = C(152, 152, 157), red = C(255, 69, 58);
            float radius = 10 * k;
            using (var path = Gfx.Rounded(new RectangleF(card.X, card.Y + 1.5f * k, card.Width, card.Height), radius))
            using (var b = new SolidBrush(Color.FromArgb(60, 0, 0, 0))) g.FillPath(b, path);
            using (var path = Gfx.Rounded(card, radius))
            {
                using (var b = Gfx.Vertical(card, Color.FromArgb(246, 44, 44, 48), Color.FromArgb(246, 30, 30, 33))) g.FillPath(b, path);
                using (var pen = new Pen(Color.FromArgb(38, 255, 255, 255), 1f)) g.DrawPath(pen, path);
            }

            // The tile: the month in red, the day large, the weekday under it.
            float pad = CalPad * k;
            var tile = new RectangleF(card.X + pad, card.Y + (card.Height - CalTile * k) / 2, CalTile * k, CalTile * k);
            using (var path = Gfx.Rounded(tile, 7 * k))
            using (var b = new SolidBrush(Color.FromArgb(255, 250, 250, 252))) g.FillPath(b, path);
            var head = new RectangleF(tile.X, tile.Y, tile.Width, 15 * k);
            var clip = g.Save();
            using (var round = Gfx.Rounded(tile, 7 * k)) g.SetClip(round, CombineMode.Intersect);
            using (var b = new SolidBrush(red)) g.FillRectangle(b, head);
            g.Restore(clip);
            float cx = tile.X + tile.Width / 2;
            Gfx.Text(g, today.ToString("MMM", CultureInfo.CurrentCulture).ToUpper(CultureInfo.CurrentCulture), f.TileMonth, Color.White, cx, tile.Y + 1.5f * k, StringAlignment.Center);
            Gfx.Text(g, today.Day.ToString(CultureInfo.InvariantCulture), f.TileDay, C(28, 28, 30), cx, tile.Y + 11 * k, StringAlignment.Center);
            Gfx.Text(g, today.ToString("ddd", CultureInfo.CurrentCulture), f.TileWeek, C(110, 110, 116), cx, tile.Y + 41 * k, StringAlignment.Center);

            // What's on: up to three lines, each with its kind's colour bar.
            float x = tile.Right + 8 * k, right = card.Right - pad, lineH = 13 * k;
            if (agenda.Count == 0)
            {
                Gfx.Text(g, "Nothing on today", f.AgendaBold, ink, x, card.Y + card.Height / 2 - 13 * k);
                Gfx.Text(g, "Click to open the calendar", f.AgendaText, grey, x, card.Y + card.Height / 2 + 1 * k);
                return;
            }
            float y = card.Y + (card.Height - agenda.Count * lineH) / 2;
            foreach (var a in agenda)
            {
                Gfx.FillRounded(g, new RectangleF(x, y + 2 * k, 2.5f * k, 9.5f * k), 1.2f * k, a.Color);
                float tx = x + 6 * k;
                if (a.When.Length > 0) tx += Gfx.Text(g, a.When, f.AgendaBold, ink, tx, y + 0.5f * k) + 4 * k;
                if (tx < right) Gfx.TextFit(g, a.Text, f.AgendaText, grey, tx, y + 0.5f * k, right - tx);
                y += lineH;
            }
        }

        void DrawCalendar(Graphics g, float k, RectangleF card, CalendarItem next)
        {
            var f = fonts;
            var cal = app.Calendar;
            float pad = CalPad * k;
            var today = DateTime.Today;
            Color ink = C(245, 245, 247), grey = C(152, 152, 157), red = C(255, 69, 58), orange = C(255, 159, 10), green = C(48, 209, 88);

            // The card: a soft shadow, then a graphite panel with a hairline edge.
            float radius = 10 * k;
            using (var path = Gfx.Rounded(new RectangleF(card.X, card.Y + 1.5f * k, card.Width, card.Height), radius))
            using (var b = new SolidBrush(Color.FromArgb(60, 0, 0, 0))) g.FillPath(b, path);
            using (var path = Gfx.Rounded(card, radius))
            {
                using (var b = Gfx.Vertical(card, Color.FromArgb(246, 44, 44, 48), Color.FromArgb(246, 30, 30, 33))) g.FillPath(b, path);
                using (var pen = new Pen(Color.FromArgb(38, 255, 255, 255), 1f)) g.DrawPath(pen, path);
            }

            float x = card.X, y = card.Y, w = card.Width;
            Gfx.Text(g, today.ToString("MMMM", CultureInfo.CurrentCulture).ToUpper(CultureInfo.CurrentCulture), f.CalHead, red, x + pad + 2 * k, y + 8 * k);
            Gfx.Text(g, today.Year.ToString(CultureInfo.InvariantCulture), f.CalHead, grey, x + w - pad - 2 * k, y + 8 * k, StringAlignment.Far);

            float cw = (w - 2 * pad) / 7, top = y + (CalHead + CalWeek) * k;
            var names = CultureInfo.CurrentCulture.DateTimeFormat.ShortestDayNames;
            for (int i = 0; i < 7; i++)
            {
                string n = names[(FirstDay + i) % 7];
                Gfx.Text(g, n.Substring(0, 1).ToUpper(CultureInfo.CurrentCulture), f.CalWeek, grey, x + pad + i * cw + cw / 2, y + (CalHead + 1) * k, StringAlignment.Center);
            }
            var start = CalStart;
            int month = CalMonth.Month;
            for (int i = 0; i < CalRows * 7; i++)
            {
                var day = start.AddDays(i);
                if (day.Month != month) continue;
                var cell = new RectangleF(x + pad + i % 7 * cw, top + i / 7 * CalRow * k, cw, CalRow * k);
                var mid = new PointF(cell.X + cell.Width / 2, cell.Y + cell.Height / 2 - 1 * k);
                bool isToday = day == today, weekend = day.DayOfWeek == DayOfWeek.Saturday || day.DayOfWeek == DayOfWeek.Sunday;
                if (isToday) using (var b = new SolidBrush(red)) g.FillEllipse(b, mid.X - 8 * k, mid.Y - 8 * k, 16 * k, 16 * k);
                var font = isToday ? f.CalDayBold : f.CalDay;
                Gfx.Text(g, day.Day.ToString(CultureInfo.InvariantCulture), font, isToday ? Color.White : weekend ? grey : ink, mid.X, mid.Y - font.GetHeight(g) / 2 - 0.5f * k, StringAlignment.Center);
                bool rem = cal.HasReminders(day), note = cal.HasNotes(day);
                float dy = mid.Y + 9.2f * k, dx = rem && note ? 2.4f * k : 0, r = 1.3f * k;
                if (rem) using (var b = new SolidBrush(orange)) g.FillEllipse(b, mid.X - dx - r, dy, 2 * r, 2 * r);
                if (note) using (var b = new SolidBrush(green)) g.FillEllipse(b, mid.X + dx - r, dy, 2 * r, 2 * r);
            }

            // A hairline, then the next reminder beside a red bar (as in Up Next).
            float fy = y + (CalHead + CalWeek + CalRows * CalRow + 4) * k;
            using (var pen = new Pen(Color.FromArgb(30, 255, 255, 255), 1f)) g.DrawLine(pen, x + pad, fy, x + w - pad, fy);
            float ny = fy + 6 * k, tx = x + pad + 2 * k;
            if (next == null)
            {
                Gfx.Text(g, "No upcoming reminders", f.CalSmall, grey, tx, ny + 1 * k);
                return;
            }
            Gfx.FillRounded(g, new RectangleF(tx, ny + 0.5f * k, 3 * k, 14 * k), 1.5f * k, red);
            tx += 8 * k;
            var t = next.When;
            string when = !next.HasTime ? (t.Date == today ? "Today" : t.Date == today.AddDays(1) ? "Tomorrow" : t.ToString("ddd d", CultureInfo.CurrentCulture))
                        : t.Date == today ? t.ToString("h:mm tt", CultureInfo.CurrentCulture)
                        : t.Date == today.AddDays(1) ? "Tomorrow " + t.ToString("h:mm tt", CultureInfo.CurrentCulture)
                        : t.ToString("ddd d, h:mm tt", CultureInfo.CurrentCulture);
            float tx2 = tx + Gfx.Text(g, when, f.CalSmallBold, ink, tx, ny + 1 * k) + 5 * k;
            Gfx.TextFit(g, next.Text.Replace("\r", "").Replace("\n", " "), f.CalSmall, grey, tx2, ny + 1 * k, x + w - pad - tx2);
        }

        void DrawGrip(Graphics g, float k)
        {
            // Dots pressed into the silver bezel's corner, each with a light edge under it.
            var r = S(GripRect, k);
            bool lit = hot == PGrip || resizing;
            using (var light = new SolidBrush(Color.FromArgb(lit ? 230 : 170, 255, 255, 255)))
            using (var dark = new SolidBrush(lit ? Color.FromArgb(240, 20, 60, 120) : Color.FromArgb(150, 30, 44, 66)))
                for (int row = 0; row < 3; row++)
                    for (int col = 0; col <= row; col++)
                    {
                        float cx = r.Right - 3.2f * k - col * 3.4f * k, cy = r.Bottom - 3.2f * k - (2 - row) * 3.4f * k;
                        g.FillEllipse(light, cx - 0.9f * k, cy - 0.6f * k, 1.9f * k, 1.9f * k);
                        g.FillEllipse(dark, cx - 1 * k, cy - 1 * k, 1.8f * k, 1.8f * k);
                    }
        }

        // ---- v3's drawing pieces ------------------------------------------------------------
        // A used/free bar with text on it: one line (top) or two (top and bottom), as v3's.
        void UsageBar(Graphics g, float k, RectangleF r, double fraction, string topLeft, string topRight, string bottomLeft, string bottomRight, Color light, Color dark)
        {
            float radius = 4 * k;
            using (var path = Gfx.Rounded(r, radius))
            {
                using (var b = Gfx.Vertical(r, C(252, 253, 255), C(222, 229, 238)))
                {
                    b.InterpolationColors = new ColorBlend { Colors = new[] { C(252, 253, 255), C(236, 241, 247), C(222, 229, 238) }, Positions = new[] { 0f, 0.5f, 1f } };
                    g.FillPath(b, path);
                }
                var state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                if (fraction > 0)
                {
                    var fill = new RectangleF(r.X, r.Y, (float)(r.Width * Math.Min(1, fraction)), r.Height);
                    using (var lb = Gfx.Vertical(r, light, dark))
                    {
                        lb.InterpolationColors = new ColorBlend { Colors = new[] { light, Gfx.Lighten(dark, 0.15f), dark }, Positions = new[] { 0f, 0.5f, 1f } };
                        g.FillRectangle(lb, fill);
                    }
                    using (var pen = new Pen(V3Glass.Darken(dark, 0.25f), 1f)) g.DrawLine(pen, fill.Right, r.Y, fill.Right, r.Bottom);
                }
                // A glossy top half over both the fill and the empty part.
                var gloss = new RectangleF(r.X, r.Y, r.Width, r.Height / 2);
                using (var gb = Gfx.Vertical(gloss, Color.FromArgb(90, 255, 255, 255), Color.FromArgb(15, 255, 255, 255))) g.FillRectangle(gb, gloss);
                g.Restore(state);
                using (var pen = new Pen(Color.FromArgb(210, 36, 56, 84), 1f)) g.DrawPath(pen, path);
            }
            var f = fonts.Body;
            float px = 4 * k, l1 = r.Y + 1 * k, l2 = r.Y + r.Height / 2 - 0.5f * k;
            float rw = Gfx.Measure(g, topRight, f);
            Gfx.TextFit(g, topLeft, f, Ink, r.X + px, l1, r.Width - 2 * px - rw - 4 * k);
            Gfx.Text(g, topRight, f, Ink, r.Right - px, l1, StringAlignment.Far);
            if (!string.IsNullOrEmpty(bottomLeft)) Gfx.Text(g, bottomLeft, f, Ink, r.X + px, l2);
            if (!string.IsNullOrEmpty(bottomRight)) Gfx.Text(g, bottomRight, f, Ink, r.Right - px, l2, StringAlignment.Far);
        }

        // A small round icon button: a faint navy disc that lights up under the mouse, with the
        // icon (Segoe MDL2 Assets) in its own colour.
        static void IconButton(Graphics g, float k, RectangleF r, string icon, Color c, bool isHot, bool down)
        {
            int alpha = down ? 230 : isHot ? 200 : 110;
            using (var b = new SolidBrush(Color.FromArgb(alpha, 6, 14, 30))) g.FillEllipse(b, r);
            if (isHot || down) using (var pen = new Pen(Color.FromArgb(200, c), 1f)) g.DrawEllipse(pen, r);
            Gfx.Icon(g, icon, new RectangleF(r.X, r.Y + (down ? 0.5f * k : 0), r.Width, r.Height), isHot ? Gfx.Lighten(c, 0.3f) : c, r.Height * 0.5f);
        }

        // The CPU reading changes every second but takes only a few values, and its glow is costly
        // to draw (a path stroked four times): each reading is drawn once into a bitmap and kept.
        readonly Dictionary<string, Bitmap> glows = new Dictionary<string, Bitmap>();
        float glowK;

        void GlowCached(Graphics g, float k, string s, float x, float y, float px, Color color)
        {
            if (Math.Abs(glowK - k) > 0.0001f || glows.Count > 160) { FreeGlows(); glowK = k; }
            Bitmap bmp;
            int m = (int)Math.Ceiling(10 * k);
            if (!glows.TryGetValue(s, out bmp))
            {
                SizeF sz;
                using (var path = new GraphicsPath())
                using (var family = new FontFamily("Segoe UI"))
                {
                    path.AddString(s, family, (int)FontStyle.Bold, px, PointF.Empty, StringFormat.GenericTypographic);
                    var b = path.GetBounds();
                    sz = new SizeF(b.Right, b.Bottom);
                }
                bmp = new Bitmap((int)Math.Ceiling(sz.Width) + 2 * m, (int)Math.Ceiling(sz.Height) + 2 * m, PixelFormat.Format32bppPArgb);
                using (var bg = Graphics.FromImage(bmp))
                {
                    bg.Clear(Color.Transparent);
                    Gfx.Prepare(bg);
                    GlowText(bg, k, s, m, m, px, color);
                }
                glows[s] = bmp;
            }
            // Placed on whole pixels, so the kept bitmap lands exactly as drawn.
            var state = g.Save();
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.None;
            g.DrawImage(bmp, new Rectangle((int)Math.Round(x) - m, (int)Math.Round(y) - m, bmp.Width, bmp.Height), new Rectangle(Point.Empty, bmp.Size), GraphicsUnit.Pixel);
            g.Restore(state);
        }

        void FreeGlows()
        {
            foreach (var b in glows.Values) b.Dispose();
            glows.Clear();
        }

        // Big bold text with a soft glow and a thin dark outline, for the CPU reading.
        static void GlowText(Graphics g, float k, string s, float x, float y, float px, Color color)
        {
            using (var path = new GraphicsPath())
            using (var family = new FontFamily("Segoe UI"))
            {
                float gk = k * Math.Min(1f, px / (23 * k));
                path.AddString(s, family, (int)FontStyle.Bold, px, new PointF(x, y), StringFormat.GenericTypographic);
                for (int i = 3; i >= 1; i--)
                    using (var glow = new Pen(Color.FromArgb(34, color), i * 2.4f * gk) { LineJoin = LineJoin.Round }) g.DrawPath(glow, path);
                using (var outline = new Pen(Color.FromArgb(150, 8, 30, 64), Math.Max(0.8f * k, 1.3f * gk)) { LineJoin = LineJoin.Round }) g.DrawPath(outline, path);
                using (var b = new SolidBrush(color)) g.FillPath(b, path);
            }
        }

        // Light text with a dark outline round it, readable over a graph or a sky.
        static void Overlay(Graphics g, string s, Font f, Color c, float x, float y, bool alignRight, Color halo, float k)
        {
            if (string.IsNullOrEmpty(s)) return;
            if (alignRight) x -= Gfx.Measure(g, s, f);
            float o = Math.Max(1, k);
            Gfx.Text(g, s, f, halo, x + o, y + o);
            Gfx.Text(g, s, f, halo, x - o, y);
            Gfx.Text(g, s, f, halo, x + o, y);
            Gfx.Text(g, s, f, halo, x, y - o);
            Gfx.Text(g, s, f, halo, x, y + o);
            Gfx.Text(g, s, f, c, x, y);
        }

        // Light text with one dark drop shadow: on the navy tracks a full halo can't be seen, and
        // costs five times the drawing.
        static void Shade(Graphics g, string s, Font f, Color c, float x, float y, bool alignRight, float k)
        {
            if (string.IsNullOrEmpty(s)) return;
            var align = alignRight ? StringAlignment.Far : StringAlignment.Near;
            Gfx.Text(g, s, f, Color.FromArgb(200, 0, 0, 0), x + Math.Max(1, k), y + Math.Max(1, k), align);
            Gfx.Text(g, s, f, c, x, y, align);
        }

        // White text with a soft drop shadow (on the sky).
        static void SoftText(Graphics g, string s, Font f, Color c, float x, float y, StringAlignment align, float k)
        {
            if (string.IsNullOrEmpty(s)) return;
            Gfx.Text(g, s, f, Color.FromArgb(90, 0, 10, 30), x, y + k, align);
            Gfx.Text(g, s, f, c, x, y, align);
        }

        static void SoftTextFit(Graphics g, string s, Font f, Color c, float x, float y, float maxWidth, float k)
        {
            Gfx.TextFit(g, s, f, Color.FromArgb(90, 0, 10, 30), x, y + k, maxWidth);
            Gfx.TextFit(g, s, f, c, x, y, maxWidth);
        }

        // ---- kept layers ---------------------------------------------------------------------
        // Parts whose look changes far less often than the face redraws are drawn once into a
        // bitmap, keyed by everything they show, and copied in until the key changes.
        sealed class Part { public string Key; public Bitmap Bmp; public Point At; }
        readonly Dictionary<string, Part> parts = new Dictionary<string, Part>();

        void Cached(Graphics g, string id, RectangleF r, float pad, string key, Action<Graphics> draw)
        {
            var area = Rectangle.FromLTRB((int)Math.Floor(r.X - pad), (int)Math.Floor(r.Y - pad), (int)Math.Ceiling(r.Right + pad), (int)Math.Ceiling(r.Bottom + pad));
            if (area.Width <= 0 || area.Height <= 0) return;
            key = key + "|" + area + "|" + K.ToString("R", CultureInfo.InvariantCulture);
            Part p;
            if (!parts.TryGetValue(id, out p)) parts[id] = p = new Part();
            if (p.Bmp == null || p.Key != key)
            {
                if (p.Bmp != null) p.Bmp.Dispose();
                p.Bmp = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb);
                p.Key = key;
                p.At = area.Location;
                using (var cg = Graphics.FromImage(p.Bmp))
                {
                    cg.Clear(Color.Transparent);
                    Gfx.Prepare(cg);
                    cg.TranslateTransform(-area.X, -area.Y);
                    draw(cg);
                }
            }
            var state = g.Save();
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.None;
            g.DrawImage(p.Bmp, new Rectangle(p.At, p.Bmp.Size), new Rectangle(Point.Empty, p.Bmp.Size), GraphicsUnit.Pixel);
            g.Restore(state);
        }

        static void CopyMode(Graphics g)
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.None;
        }

        // What lies under the moving parts (the sky's effects, the meter, the spectrum), kept after
        // each whole frame so they can redraw on their own; and the sky's text layer.
        Bitmap meterUnder, specUnder;
        Rectangle meterArea, specArea;
        float underK;

        static Rectangle AreaOf(RectangleF r, Size bounds)
        {
            return Rectangle.Intersect(Rectangle.FromLTRB((int)Math.Floor(r.X) - 1, (int)Math.Floor(r.Y) - 1, (int)Math.Ceiling(r.Right) + 1, (int)Math.Ceiling(r.Bottom) + 1),
                                       new Rectangle(Point.Empty, bounds));
        }

        static void Keep(Bitmap surface, Rectangle area, ref Bitmap under)
        {
            if (area.Width <= 0 || area.Height <= 0) return;
            if (under == null || under.Size != area.Size)
            {
                if (under != null) under.Dispose();
                under = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb);
            }
            using (var g = Graphics.FromImage(under))
            {
                CopyMode(g);
                g.DrawImage(surface, new Rectangle(Point.Empty, area.Size), area, GraphicsUnit.Pixel);
            }
        }

        void KeepUnders(Bitmap surface, float k)
        {
            underK = k;
            meterArea = AreaOf(S(VolTrack, k), surface.Size);
            Keep(surface, meterArea, ref meterUnder);
            specArea = AreaOf(S(SpectrumRect, k), surface.Size);
            Keep(surface, specArea, ref specUnder);
            if (!liveSky) return;
            skyArea = AreaOf(skyCard, surface.Size);
            Keep(surface, skyArea, ref skyUnder);
            // The text layer, made again only when what it says (or the size) changes.
            var n = Wx;
            string key = skyArea + "|" + k.ToString("R", CultureInfo.InvariantCulture) + "|" + City + "|" + app.Data.WeatherError + "|" +
                         (n == null ? "-" : Fmt.Temp(n.Temp) + Fmt.Temp(n.High) + Fmt.Temp(n.Low) + n.Code + n.IsDay + "|" +
                          n.Alerts.Count + (n.Alerts.Count > 0 ? n.Alerts[0].Level.ToString() : "") + (n.RainSoon != null) + "|" + Stale(n));
            if (skyText != null && skyText.Size == skyArea.Size && key == skyTextKey) return;
            if (skyText != null) skyText.Dispose();
            skyText = new Bitmap(Math.Max(1, skyArea.Width), Math.Max(1, skyArea.Height), PixelFormat.Format32bppPArgb);
            skyTextKey = key;
            using (var g = Graphics.FromImage(skyText))
            {
                g.Clear(Color.Transparent);
                Gfx.Prepare(g);
                g.TranslateTransform(-skyArea.X, -skyArea.Y);
                DrawWeatherText(g, k, skyCard);
            }
        }

        // Redraws only the meter (and the music spectrum while playing), ~30 times a second while
        // sound plays: puts back what was under them, draws them again and hands Windows just
        // that rectangle.
        public override void RenderMeter()
        {
            if (IsDisposed || !Visible) return;
            float k = K;
            if (meterUnder == null || meterArea.IsEmpty || Math.Abs(k - underK) > 0.0001f) { Render(); return; }
            bool spec = app.Player.NowState == PlayState.Playing || bars.Any(b => b > 0.01f);
            var surface = Surface(pixelSize);
            using (var g = Graphics.FromImage(surface))
            {
                CopyMode(g);
                g.DrawImage(meterUnder, meterArea, new Rectangle(Point.Empty, meterArea.Size), GraphicsUnit.Pixel);
                if (spec && specUnder != null) g.DrawImage(specUnder, specArea, new Rectangle(Point.Empty, specArea.Size), GraphicsUnit.Pixel);
                g.CompositingMode = CompositingMode.SourceOver;
                Gfx.Prepare(g);
                DrawMeterLive(g, k);
                if (spec) DrawSpectrum(g, k);
            }
            PushArea(pixelSize, spec ? Rectangle.Union(meterArea, specArea) : meterArea);
        }

        // ---- mouse -------------------------------------------------------------------------
        Cursor CursorFor(int part)
        {
            if (part == PGrip) return Cursors.SizeNWSE;
            if (part == PNone || part == PHeader) return Cursors.SizeAll;
            return Cursors.Hand;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (draggingVolume) { SetVolumeAt(e.X); return; }
            if (resizing)
            {
                float dx = e.X + Left - resizeStart.X, dy = e.Y + Top - resizeStart.Y;
                float grow = (dx / W + dy / baseH) / 2 / app.Scale; // in face sizes, from both directions
                app.Resize(resizeFrom + grow);
                return;
            }
            bool moved = Math.Abs(e.X - downAt.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - downAt.Y) > SystemInformation.DragSize.Height;
            if (pressing && e.Button == MouseButtons.Left && moved && Draggable(downPart))
            {
                pressing = false;
                DragWindow(); // returns when the mouse is released
                app.EndMove();
                RecheckHover();
                return;
            }
            int part = HitTest(e.Location);
            if (part != hot)
            {
                hot = part;
                Cursor = CursorFor(part);
                Render();
            }
        }

        // Pressing these and moving moves the face (a click on them still acts).
        static bool Draggable(int part) { return part == PNone || part == PHeader || part >= SectionPart; }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot == PNone || resizing || draggingVolume || pressing) return;
            hot = PNone;
            Render();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right) { app.ShowMenu(null); return; }
            if (e.Button != MouseButtons.Left) return;
            downPart = HitTest(e.Location);
            downAt = e.Location;
            if (downPart == PGrip)
            {
                resizing = true;
                Capture = true;
                resizeFrom = app.Settings.FullSize;
                resizeStart = new Point(e.X + Left, e.Y + Top);
                app.CloseDrawers();
                return;
            }
            if (downPart == PVolume)
            {
                draggingVolume = true;
                Capture = true;
                SetVolumeAt(e.X);
                return;
            }
            pressing = true;
            if (downPart != PNone && downPart != PHeader && downPart < SectionPart) Render(); // shows the button pressed
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (draggingVolume) { draggingVolume = false; Capture = false; Render(); return; }
            if (resizing) { resizing = false; Capture = false; app.EndResize(); return; }
            if (!pressing) return;
            pressing = false;
            int part = HitTest(e.Location);
            if (part != downPart) { Render(); return; }
            var p = app.Player;
            switch (part)
            {
                case PFaceBead: Render(); app.HideToTaskbar(); break;
                case PTodayBead: Render(); AnchorAt(V3Glass.Bezel); app.ToggleToday(); break;
                case PDownloadsBead: Render(); app.CloseDrawers(); app.OpenManager(ManagerTab.Downloads); break;
                case PLibrary: Render(); AnchorAt(PanelOf(Box(Sec.Music)).Y); app.OpenPlayerLibrary(); break;
                case PToolsBead: Render(); AnchorAt(V3Glass.Bezel); app.ToggleTools(); break;
                case PPowerBead: Render(); app.ShowPowerMenu(ScreenRect(BeadRect(BeadCount - 1))); break;
                case PPill:
                    Render();
                    var pill = PillRect;
                    var powerAt = ScreenRect(BeadRect(BeadCount - 1));
                    PowerTimer.ShowMenu(this, new Point((int)(pill.X * K), (int)(pill.Bottom * K) + 2), app.Settings.PowerButton ? (Action)(() => app.ShowPowerMenu(powerAt)) : null);
                    break;
                case PDate: Render(); AnchorAt(PanelOf(Box(Sec.System)).Y); app.ToggleCalendar(); break;
                case PPrev: Render(); p.Prev(); break;
                case PNext: Render(); p.Next(); break;
                case PPlay:
                    Render();
                    // With nothing to play, the player opens on its library.
                    if (p.Queue.Count == 0) { AnchorAt(PanelOf(Box(Sec.Music)).Y); app.TogglePlayer(); }
                    else p.Toggle();
                    break;
                case PSpeaker: app.ToggleMute(); break;
                case PAddLink: Render(); app.NewDownload(); break;
                default:
                    if (part < SectionPart) { Render(); break; }
                    var s = (Sec)(part - SectionPart);
                    AnchorAt(PanelOf(Box(s)).Y);
                    switch (s)
                    {
                        case Sec.Weather: app.ToggleWeather(); break;
                        case Sec.Network: app.ToggleNetwork(); break;
                        case Sec.Music: app.TogglePlayer(); break;
                        case Sec.Calendar: app.ToggleCalendar(); break;
                        case Sec.Volume: app.ToggleSpeakers(); break;
                        case Sec.Downloads: app.CloseDrawers(); app.OpenManager(ManagerTab.Downloads); break;
                        case Sec.System: app.ToggleSystem(); break; // memory and the drives, which the card leaves out
                        case Sec.Battery: app.CloseDrawers(); MonitorApp.Open("ms-settings:batterysaver"); break;
                        default: app.CloseDrawers(); MonitorApp.Open("taskmgr.exe"); break;
                    }
                    break;
            }
        }

        // The pop-out opens level with this (units from the face's top).
        void AnchorAt(float unitsY) { app.AnchorUnits = unitsY; }

        // The weather pop-out opened from elsewhere (a weather warning's notification): level with
        // the weather card.
        public void AnchorWeather() { DoLayout(); AnchorAt(PanelOf(Box(Sec.Weather)).Y); }

        Rectangle ScreenRect(RectangleF u) { return RectangleToScreen(Rectangle.Round(S(u, K))); }

        void SetVolumeAt(int x)
        {
            var bar = VolBar;
            double v = Math.Max(0, Math.Min(1, (x / K - bar.X) / bar.Width));
            if (Casting) app.SetSpeakerVolume(v); else app.SetVolume((float)v);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (draggingVolume && !Capture) { draggingVolume = false; Render(); }
            if (resizing && !Capture) { resizing = false; app.EndResize(); }
        }

        public override void RecheckHover()
        {
            if (!Visible || resizing || draggingVolume || pressing) return;
            var pt = PointToClient(Cursor.Position);
            int part = ClientRectangle.Contains(pt) ? HitTest(pt) : PNone;
            if (part == hot) return;
            hot = part;
            Cursor = CursorFor(part);
            Render();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (fonts != null) fonts.Dispose();
                foreach (var b in new[] { frameCache, meterUnder, specUnder, skyUnder, skyText }) if (b != null) b.Dispose();
                foreach (var p in parts.Values) if (p.Bmp != null) p.Bmp.Dispose();
                FreeGlows();
                meter.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---- fonts ---------------------------------------------------------------------------
        // v3's sizes (pixels at 96 dpi), times the face's scale.
        sealed class FullFonts : IDisposable
        {
            public readonly float K;
            public readonly Font Body, Bold, Heading, Small, Symbol, SymbolSmall, Thin, Uptime,
                BandNone, BandTitle, BandDot, BandArtist, CalHead, CalWeek, CalDay, CalDayBold, CalSmall, CalSmallBold,
                TileMonth, TileDay, TileWeek, AgendaText, AgendaBold, Tiny, NetBig;

            public FullFonts(float k)
            {
                K = k;
                Body = F("Segoe UI", 11.5f, FontStyle.Bold);
                Bold = F("Segoe UI", 11.5f, FontStyle.Bold);
                Heading = F("Segoe UI", 13f, FontStyle.Bold);
                Small = F("Segoe UI", 10.5f, FontStyle.Bold);
                Symbol = F("Segoe UI Symbol", 18f, FontStyle.Regular);
                SymbolSmall = F("Segoe UI Symbol", 13f, FontStyle.Regular);
                Thin = F("Segoe UI Semibold", 36f, FontStyle.Regular);
                Uptime = F("Segoe UI", 11.5f, FontStyle.Bold);
                BandNone = F("Segoe UI", 12.5f, FontStyle.Bold);
                BandTitle = F("Segoe UI", 13f, FontStyle.Bold);
                BandDot = F("Segoe UI", 11f, FontStyle.Regular);
                BandArtist = F("Segoe UI", 11.5f, FontStyle.Bold);
                CalHead = F(CalFamily, 11.5f, FontStyle.Bold);
                CalWeek = F(CalFamily, 8.5f, FontStyle.Bold);
                CalDay = F(CalFamily, 10.5f, FontStyle.Regular);
                CalDayBold = F(CalFamily, 10.5f, FontStyle.Bold);
                CalSmall = F(CalFamily, 10f, FontStyle.Regular);
                CalSmallBold = F(CalFamily, 10f, FontStyle.Bold);
                // The calendar card's date tile (a big day number) and its agenda lines (smaller).
                TileMonth = F(CalFamily, 9.5f, FontStyle.Bold);
                TileDay = F(CalFamily, 25f, FontStyle.Bold);
                TileWeek = F(CalFamily, 9.5f, FontStyle.Bold);
                AgendaText = F(CalFamily, 9f, FontStyle.Regular);
                AgendaBold = F(CalFamily, 9f, FontStyle.Bold);
                NetBig = F("Segoe UI", 18f, FontStyle.Bold);
                Tiny = F("Segoe UI", 10f, FontStyle.Bold);
            }

            Font F(string family, float px, FontStyle style) { return new Font(family, px * K, style, GraphicsUnit.Pixel); }

            public void Dispose()
            {
                foreach (var f in new[] { Body, Bold, Heading, Small, Symbol, SymbolSmall, Thin, Uptime, BandNone, BandTitle, BandDot, BandArtist,
                                          CalHead, CalWeek, CalDay, CalDayBold, CalSmall, CalSmallBold,
                                          TileMonth, TileDay, TileWeek, AgendaText, AgendaBold, Tiny, NetBig }) f.Dispose();
            }
        }
    }
}
