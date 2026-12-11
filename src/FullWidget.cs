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
        const float WeatherH = 60, CpuH = 40, DialGap = 5, BarH = 17, BarStep = 20, NetworkH = 62, MusicH = 66, VolumeH = 37, DownloadsH = 37;
        const float CalHead = 27, CalWeek = 15, CalRow = 18, CalFoot = 29, CalPad = 7;
        // The music card stays this long after the music stops, then the column closes up.
        static readonly TimeSpan MusicLinger = TimeSpan.FromMinutes(5);
        static float CW { get { return W - 2 * X0; } }

        // System: the CPU graph with a usage bar under it for RAM, each drive and the battery.
        // Downloads: one slim line (how many, how far, how fast; or today's tally), "+" to add a link.
        enum Sec { System, Weather, Network, Music, Volume, Downloads, Calendar }

        // What the mouse can be over: a few fixed parts, or a section's body (SectionPart + Sec).
        const int PNone = -1, PHeader = 0, PTitle = 1, PMusicBead = 2, PPowerBead = 3, PRestart = 4, PShutDown = 5,
                  PPrev = 6, PPlay = 7, PNext = 8, PSpeaker = 9, PVolume = 10, PGrip = 11, PFaceBead = 13, PCleanBead = 14,
                  PTodayBead = 15, PLibrary = 16, PAddLink = 17, PNetReset = 18, PToolsBead = 19, SectionPart = 100;

        // Each section's colours: its own hue (Tint) running diagonally into a partner hue (Tint2)
        // across its glass panel.
        static Color Tint(Sec s)
        {
            switch (s)
            {
                case Sec.System: return C(64, 156, 255);    // azure
                case Sec.Network: return C(30, 196, 210);   // teal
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
                case Sec.Network: return C(60, 220, 150);   // into green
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
            DriveLight = C(110, 215, 95), DriveDark = C(40, 150, 55), DownColor = C(255, 110, 120), UpColor = C(255, 200, 70),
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
                case Sec.System: return CpuH + DialGap + DialRowH;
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

        // The music card shows while music plays and for MusicLinger after it stops or pauses
        // (so it can be resumed with one click); otherwise it's left out and the column is shorter.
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
                if (s == Sec.Music && !music) continue;
                if (!app.Settings.FullShows(s.ToString())) continue; // turned off in Settings > General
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
        // The band's beads, as Mini's: the player, the other face, cleanup and Today from the left,
        // and Power (when on in Settings) at the right end.
        static readonly int[] BeadParts = { PMusicBead, PFaceBead, PCleanBead, PTodayBead, PToolsBead, PPowerBead };
        int BeadCount { get { return 5 + (app.Settings.PowerButton ? 1 : 0); } }
        RectangleF BeadRect(int i)
        {
            float x = BeadParts[i] == PPowerBead ? W - 12 - BeadD : BandLeft + i * (BeadD + BeadGap);
            return new RectangleF(x, BandCy - BeadD / 2, BeadD, BeadD);
        }
        bool BeadLit(int part)
        {
            return part == PMusicBead ? app.PlayerOpen || previewLit : part == PTodayBead ? app.TodayOpen : part == PToolsBead ? app.ToolsOpen : part == PCleanBead && app.CleanupOpen;
        }
        RectangleF GripRect { get { return new RectangleF(W - 13, baseH - 13, 12, 12); } }

        // The system section's parts: the CPU graph across the top, the dials' row under it.
        RectangleF CpuRect { get { var b = Box(Sec.System); return new RectangleF(b.X, b.Y, b.Width, CpuH); } }
        // The usage bars under the CPU graph: RAM, each drive, the battery (laptops).
        float DialRowH
        {
            get
            {
                int count = 1 + app.Data.Drives.Count + (app.Data.HasBattery ? 1 : 0);
                return count * BarStep - (BarStep - BarH);
            }
        }
        RectangleF DialRow { get { var b = Box(Sec.System); return new RectangleF(b.X, b.Y + CpuH + DialGap, b.Width, DialRowH); } }

        // The CPU graph's Restart and Shut down icons (v3's), at its top right.
        RectangleF PowerIcon(int i)
        {
            var b = CpuRect;
            float size = 20, gap = 3, right = b.Right - 3, top = b.Y + 3;
            return i == 0 ? new RectangleF(right - 2 * size - gap, top, size, size) : new RectangleF(right - size, top, size, size);
        }

        // The music section's parts.
        RectangleF MusicButton(int i) // 0 previous, 1 play/pause, 2 next, 3 the library
        {
            var b = Box(Sec.Music);
            float x = b.X + 6, y = b.Y + 36;
            if (i == 0) return new RectangleF(x, y + 1, 20, 20);
            if (i == 1) return new RectangleF(x + 24, y - 1, 24, 24);
            if (i == 2) return new RectangleF(x + 52, y + 1, 20, 20);
            return new RectangleF(x + 76, y + 1, 20, 20);
        }
        RectangleF SpectrumRect { get { var b = Box(Sec.Music); return new RectangleF(b.X + 104, b.Y + 35, b.Width - 110, 22); } }
        RectangleF ProgressRect { get { var b = Box(Sec.Music); return new RectangleF(b.X + 6, b.Y + 60, b.Width - 12, 3); } }

        // The volume section's parts (v3's): the track, the speaker and the LED bar.
        RectangleF VolTrack { get { var b = Box(Sec.Volume); return new RectangleF(b.X, b.Y + 19, b.Width, 18); } }
        RectangleF VolSpeaker { get { var t = VolTrack; return new RectangleF(t.X + 3, t.Y + 2, 14, 14); } }
        RectangleF VolBar { get { var t = VolTrack; var s = VolSpeaker; return new RectangleF(s.Right + 6, t.Y + 5, t.Right - s.Right - 12, t.Height - 8); } }

        // The downloads section's parts: the "+" (add a link) at the heading's right, the bar under it.
        // The network card's small reset button, at the right of its Today line.
        RectangleF NetResetRect { get { var b = Box(Sec.Network); return new RectangleF(b.Right - 16, b.Y + 44, 15, 15); } }

        RectangleF AddLinkRect { get { var b = Box(Sec.Downloads); return new RectangleF(b.Right - 18, b.Y - 1, 18, 18); } }

        static RectangleF S(RectangleF r, float k) { return new RectangleF(r.X * k, r.Y * k, r.Width * k, r.Height * k); }

        // ---- the mouse's place -------------------------------------------------------------
        int HitTest(Point pt)
        {
            var u = new PointF(pt.X / K, pt.Y / K);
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
                        if (app.Settings.PowerButton)
                            for (int i = 0; i < 2; i++) if (PowerIcon(i).Contains(u)) return i == 0 ? PRestart : PShutDown;
                        break;
                    case Sec.Network:
                        if (RectangleF.Inflate(NetResetRect, 2, 2).Contains(u)) return PNetReset;
                        break;
                    case Sec.Downloads:
                        if (RectangleF.Inflate(AddLinkRect, 2, 2).Contains(u)) return PAddLink;
                        break;
                    case Sec.Music:
                        for (int i = 0; i < 3; i++) if (RectangleF.Inflate(MusicButton(i), 1.5f, 1.5f).Contains(u)) return PPrev + i;
                        if (RectangleF.Inflate(MusicButton(3), 1.5f, 1.5f).Contains(u)) return PLibrary;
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
            StartFrame();
            WholeFrames++;
            float k = K;
            if (fonts == null || Math.Abs(fonts.K - k) > 0.0001f)
            {
                if (fonts != null) fonts.Dispose();
                fonts = new FullFonts(k);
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
            // Kept without the glint, so the glint's own frames only redraw the strip it crosses;
            // then the glint and the gems' flare over it.
            KeepClean(surface);
            using (var g = Graphics.FromImage(surface))
            {
                Gfx.Prepare(g);
                DrawShimmer(g, k);
                DrawFlares(g, k);
            }
            shimmerDirty = ShimmerArea(k);
            if (resized && Visible)
            {
                // Grown (a drive added, a longer month): kept on screen.
                var wa = Screen.FromRectangle(new Rectangle(Location, size)).WorkingArea;
                var at = new Point(Math.Max(wa.Left, Math.Min(Left, wa.Right - size.Width)), Math.Max(wa.Top, Math.Min(Top, wa.Bottom - size.Height)));
                Push(size, at);
            }
            else if (resized) Push(size, Location);
            else Push(size);
            ScheduleFrames();
        }

        void Draw(Graphics g, float k)
        {
            DrawFrame(g, k);
            DrawBand(g, k);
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

        // The title band: the beads.
        void DrawBand(Graphics g, float k)
        {
            string key = hot + "|" + pressing + "|" + downPart + "|" + BeadLit(PMusicBead) + BeadLit(PCleanBead) + BeadLit(PTodayBead) + BeadLit(PToolsBead) + "|" + BeadCount;
            var band = new RectangleF(V3Glass.Bezel, V3Glass.Bezel, W - 2 * V3Glass.Bezel, BandH + 1);
            Cached(g, "band", S(band, k), 2, key, cg =>
            {
                for (int i = 0; i < BeadCount; i++)
                {
                    int part = BeadParts[i];
                    bool isHot = hot == part, down = isHot && pressing && downPart == part, lit = BeadLit(part);
                    var r = S(BeadRect(i), k);
                    switch (part)
                    {
                        case PMusicBead: V3Glass.Bead(cg, r, k, true, isHot, down, lit); break;
                        case PFaceBead: V3Glass.Bead(cg, r, k, V3Glass.FaceBead, V3Glass.MiniGlyph, 0.5f, isHot, down, lit); break;
                        case PCleanBead: V3Glass.Bead(cg, r, k, V3Glass.CleanBead, V3Glass.CleanGlyph, 0.52f, isHot, down, lit); break;
                        case PTodayBead: V3Glass.Bead(cg, r, k, V3Glass.TodayBead, V3Glass.TodayGlyph, 0.52f, isHot, down, lit); break;
                        case PToolsBead: V3Glass.Bead(cg, r, k, V3Glass.ToolsBead, V3Glass.ToolsGlyph, 0.52f, isHot, down, lit); break;
                        default: V3Glass.Bead(cg, r, k, false, isHot, down, lit); break;
                    }
                }
            });
        }

        // Whether a section is lit: under the mouse, or its pop-out is open.
        bool Lit(Sec s)
        {
            // The Network card has nothing to open on Full (all it knows is on it), so it never lights.
            if (s == Sec.Network) return false;
            if (hot == SectionPart + (int)s) return true;
            switch (s)
            {
                case Sec.Weather: return app.WeatherOpen;
                case Sec.System: return false;    // opens Task Manager, no pop-out
                case Sec.Network: return false;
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
        // it (fading in and out) and a white rim.
        readonly float[] glowLevel = new float[7];
        float PanelPad { get { return 2 + 6 * K; } } // the room kept round a panel for its glow and shadow

        void Panel(Graphics g, RectangleF r, float k, Sec s, bool lit)
        {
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

        // ---- motion: values glide, a glint now and then, glows fade ------------------------------
        // Each whole redraw moves every gliding value part of the way to where it's headed; while
        // any is still on its way (or the glint is crossing), a timer redraws ~30 times a second,
        // and stops as soon as all is still, so a quiet face costs nothing.
        sealed class Glide { public double V; public int Frame; }
        readonly Dictionary<string, Glide> glides = new Dictionary<string, Glide>();
        static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        double lastFrameAt = -1, frameDt;
        int frame;
        bool gliding;
        System.Windows.Forms.Timer animTimer;

        // The value to show for key this frame: target, reached smoothly (within eps it snaps). A
        // change smaller than jump isn't worth the motion (nor the redraws): it lands at once.
        double G(string key, double target, double eps, double jump = 0)
        {
            Glide gl;
            if (!glides.TryGetValue(key, out gl)) { glides[key] = new Glide { V = target, Frame = frame }; return target; }
            if (gl.Frame == frame) { if (gl.V != target) gliding = true; return gl.V; }
            gl.Frame = frame;
            if (frameDt <= 0 || double.IsNaN(target) || double.IsNaN(gl.V) || previewTime >= 0 || Math.Abs(target - gl.V) < jump) gl.V = target;
            else
            {
                gl.V += (target - gl.V) * (1 - Math.Exp(-13 * frameDt));
                if (Math.Abs(target - gl.V) <= eps) gl.V = target; else gliding = true;
            }
            return gl.V;
        }

        // The glint: every ShimmerEvery seconds a soft band of light crosses each panel in turn,
        // top to bottom, and the separators' gems flare as it passes. Its frames redraw only the
        // strip it crosses (from a copy of the face kept without it); it leaves out the weather card
        // and the live meter and spectrum, which redraw on their own.
        const double ShimmerEvery = 10, ShimmerSweep = 0.85, ShimmerStagger = 0.12;
        double shimmerAt = -100, nextShimmer = 4;
        Bitmap clean;
        Rectangle shimmerDirty;

        double ShimmerPhase
        {
            get
            {
                var force = Environment.GetEnvironmentVariable("PCM_SHIMMER");
                double p;
                if (force != null && double.TryParse(force, NumberStyles.Float, CultureInfo.InvariantCulture, out p)) return p;
                return previewTime >= 0 ? double.MaxValue : clock.Elapsed.TotalSeconds - shimmerAt;
            }
        }
        double ShimmerLength { get { return ShimmerSweep + ShimmerStagger * Math.Max(0, items.Count - 1) + 0.4; } }

        void StartFrame()
        {
            double now = clock.Elapsed.TotalSeconds;
            frameDt = lastFrameAt < 0 ? 0 : Math.Min(0.04, now - lastFrameAt);
            lastFrameAt = now;
            frame++;
            gliding = false;
            if (now >= nextShimmer && Visible && previewTime < 0) { shimmerAt = now; nextShimmer = now + ShimmerEvery; }
        }

        bool Shimmering { get { return ShimmerPhase < ShimmerLength || !shimmerDirty.IsEmpty; } }

        void ScheduleFrames()
        {
            bool want = (gliding || Shimmering) && Visible && !IsDisposed;
            if (want)
            {
                if (animTimer == null)
                {
                    animTimer = new System.Windows.Forms.Timer { Interval = 40 };
                    animTimer.Tick += delegate
                    {
                        if (IsDisposed || !Visible) { animTimer.Stop(); return; }
                        if (resizing) return;
                        if (gliding) Render(); else RenderShimmer();
                    };
                }
                if (!animTimer.Enabled) animTimer.Start();
            }
            else if (animTimer != null && animTimer.Enabled) animTimer.Stop();
        }

        void KeepClean(Bitmap surface)
        {
            if (clean == null || clean.Size != surface.Size)
            {
                if (clean != null) clean.Dispose();
                clean = new Bitmap(surface.Width, surface.Height, PixelFormat.Format32bppPArgb);
            }
            using (var g = Graphics.FromImage(clean))
            {
                CopyMode(g);
                g.DrawImage(surface, 0, 0);
            }
        }

        // A glint frame: the strip it crossed last frame and crosses now put back from the clean
        // copy, the glint drawn over it, and only that strip handed to Windows.
        void RenderShimmer()
        {
            float k = K;
            if (clean == null || clean.Size != pixelSize || Math.Abs(k - underK) > 0.0001f) { Render(); return; }
            var now = ShimmerArea(k);
            var dirty = Union(now, shimmerDirty);
            shimmerDirty = now;
            dirty.Intersect(new Rectangle(Point.Empty, pixelSize));
            if (!dirty.IsEmpty)
            {
                var surface = Surface(pixelSize);
                using (var g = Graphics.FromImage(surface))
                {
                    g.SetClip(dirty);
                    ExcludeLive(g);
                    CopyMode(g);
                    g.DrawImage(clean, dirty, dirty, GraphicsUnit.Pixel);
                    g.CompositingMode = CompositingMode.SourceOver;
                    Gfx.Prepare(g);
                    DrawShimmer(g, k);
                    DrawFlares(g, k);
                }
                PushArea(pixelSize, dirty);
            }
            ScheduleFrames();
        }

        static Rectangle Union(Rectangle a, Rectangle b)
        {
            if (a.IsEmpty) return b;
            if (b.IsEmpty) return a;
            return Rectangle.Union(a, b);
        }

        // Keeps the glint off what redraws on its own (the sky, the meter, the spectrum).
        void ExcludeLive(Graphics g)
        {
            if (liveSky && !skyArea.IsEmpty) g.SetClip(skyArea, CombineMode.Exclude);
            if (!meterArea.IsEmpty) g.SetClip(meterArea, CombineMode.Exclude);
            if (!specArea.IsEmpty && !Box(Sec.Music).IsEmpty) g.SetClip(specArea, CombineMode.Exclude);
        }

        // The pixels the glint and the flaring gems cover at this moment (empty: none).
        Rectangle ShimmerArea(float k)
        {
            var area = Rectangle.Empty;
            double phase = ShimmerPhase;
            if (phase < 0 || phase >= ShimmerLength) return area;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Kind == Sec.Weather) continue;
                double t = (phase - i * ShimmerStagger) / ShimmerSweep;
                if (t > 0 && t < 1) area = Union(area, Rectangle.Inflate(Rectangle.Round(S(PanelOf(items[i].Box), k)), 1, 1));
            }
            for (int i = 1; i < items.Count; i++)
            {
                if (Flare(i) <= 0) continue;
                float y = SeparatorY(i, k), cx = W / 2 * k, r = 14 * k;
                area = Union(area, Rectangle.FromLTRB((int)Math.Floor(cx - r), (int)Math.Floor(y - r), (int)Math.Ceiling(cx + r), (int)Math.Ceiling(y + r)));
            }
            return area;
        }

        // How brightly separator i's gem flares (0..1): as the glint goes from the card above it to
        // the card below.
        float Flare(int i)
        {
            double at = (i - 0.5) * ShimmerStagger + ShimmerSweep * 0.5, d = Math.Abs(ShimmerPhase - at);
            return d >= 0.35 ? 0 : (float)(1 - d / 0.35);
        }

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
                Gem(g, k, cx, y, c, 0);
            }
        }

        // The gem: a soft halo and a small diamond, white at its heart; flaring, bigger and brighter.
        static void Gem(Graphics g, float k, float cx, float y, Color c, float flare)
        {
            var hi = Gfx.Lighten(c, 0.6f);
            float gr = (8 + 5 * flare) * k;
            using (var halo = new GraphicsPath())
            {
                halo.AddEllipse(cx - gr, y - gr, 2 * gr, 2 * gr);
                using (var pb = new PathGradientBrush(halo) { CenterColor = Gfx.A((int)(flare > 0 ? 200 * flare : 170), flare > 0 ? Color.White : hi), SurroundColors = new[] { Gfx.A(0, c) } })
                    g.FillPath(pb, halo);
            }
            float d = (3.6f + 1.2f * flare) * k;
            var gem = new[] { new PointF(cx, y - d), new PointF(cx + d, y), new PointF(cx, y + d), new PointF(cx - d, y) };
            using (var gb = new LinearGradientBrush(new RectangleF(cx - d, y - d, 2 * d, 2 * d), Color.White, Gfx.Lighten(c, 0.2f + 0.5f * flare), LinearGradientMode.ForwardDiagonal))
                g.FillPolygon(gb, gem);
            using (var pen = new Pen(Gfx.A(170, V3Glass.Darken(c, 0.35f)), Math.Max(0.8f, 0.7f * k))) g.DrawPolygon(pen, gem);
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, cx - 0.8f * k, y - 0.8f * k, 1.6f * k, 1.6f * k);
        }

        // The gems the glint is passing, flaring (over the face kept without them).
        void DrawFlares(Graphics g, float k)
        {
            for (int i = 1; i < items.Count; i++)
            {
                float flare = Flare(i);
                if (flare > 0) Gem(g, k, W / 2 * k, SeparatorY(i, k), SeparatorColor(i), flare);
            }
        }

        // The glint over the cards: a soft slanted band of light crossing each in turn.
        void DrawShimmer(Graphics g, float k)
        {
            double phase = ShimmerPhase;
            if (phase < 0 || phase >= ShimmerLength) return;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Kind == Sec.Weather) continue; // the sky has its own motion
                double t = (phase - i * ShimmerStagger) / ShimmerSweep;
                if (t <= 0 || t >= 1) continue;
                t = t * t * (3 - 2 * t); // eased
                var p = S(PanelOf(items[i].Box), k);
                float hx = 20 * k, lean = 0.5f;
                float c = (float)(p.X - hx - p.Height * lean + t * (p.Width + 2 * hx + p.Height * lean));
                var state = g.Save();
                using (var path = Gfx.Rounded(p, 6 * k)) g.SetClip(path, CombineMode.Intersect);
                ExcludeLive(g);
                // The band leans right going down; its light falls off across it.
                var u = new PointF(1 / 1.118f, -lean / 1.118f);
                float hw = hx / 1.118f;
                var mid = new PointF(c, p.Y);
                using (var b = new LinearGradientBrush(new PointF(mid.X - u.X * hw, mid.Y - u.Y * hw), new PointF(mid.X + u.X * hw, mid.Y + u.Y * hw), Color.Transparent, Color.Transparent))
                {
                    b.InterpolationColors = new ColorBlend
                    {
                        Colors = new[] { Color.FromArgb(0, 255, 255, 255), Color.FromArgb(100, 255, 255, 255), Color.FromArgb(0, 255, 255, 255) },
                        Positions = new[] { 0f, 0.5f, 1f },
                    };
                    g.FillPolygon(b, new[] { new PointF(c - hx, p.Y), new PointF(c + hx, p.Y), new PointF(c + hx + p.Height * lean, p.Bottom), new PointF(c - hx + p.Height * lean, p.Bottom) });
                }
                g.Restore(state);
            }
        }

        void DrawSection(Graphics g, float k, Item it)
        {
            var box = S(it.Box, k);
            var panel = S(PanelOf(it.Box), k);
            bool lit = Lit(it.Kind);
            float glow = (float)G("glow" + (int)it.Kind, lit ? 1 : 0, 0.02);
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
                        // The panel and the dials change rarely (kept); the CPU graph moves each second.
                        var dials = Dials().Select(x =>
                        {
                            double share = G("bar" + x.Label, x.Share, 0.002, 0.03);
                            if (share != x.Share && x.Value != "\u2026") x.Value = Fmt.Percent(share);
                            x.Share = share;
                            return x;
                        }).ToList();
                        string key = lit + "|" + string.Join(";", dials.Select(x => x.Label + x.Value + x.Sub + Math.Round(x.Share * 200) + (float.IsNaN(x.Activity) ? "" : "a" + Math.Round(x.Activity / 4))));
                        Cached(g, "system", panel, PanelPad, key + gk, cg =>
                        {
                            Panel(cg, panel, k, it.Kind, lit);
                            DrawBars(cg, k, S(DialRow, k), dials);
                        });
                        DrawCpu(g, k, S(CpuRect, k));
                    }
                    break;
                case Sec.Network:
                    {
                        var n = d.Net;
                        string key = lit + "|" + n.AdapterName + "|" + n.Ip + "|" + n.Connected + d.Ready + "|" + n.LinkBitsPerSec + "|" + Fmt.Rate(NetDown) + "|" + Fmt.Rate(NetUp) + "|" +
                                     Fmt.Bytes(app.Settings.NetTotalDown) + "|" + Fmt.Bytes(app.Settings.NetTotalUp) + "|" +
                                     Math.Round(d.DownHistory.Sum() + d.UpHistory.Sum()) + "|" + d.DownHistory.Count + "|" + // the graph
                                     (hot == PNetReset) + "|" + pressing + downPart + "|" +
                                     Fmt.Bytes(app.Settings.NetTodayDown) + Fmt.Bytes(app.Settings.NetTodayUp);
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

        // ---- CPU: one graph with the usage and the up time over it (v3's) --------------------
        void DrawCpu(Graphics g, float k, RectangleF r)
        {
            var d = app.Data;
            float pad = 6 * k;
            Track(g, r, k, Sec.System);
            using (var grid = new Pen(Grid, 1f))
                for (int i = 1; i < 4; i++)
                {
                    float gy = r.Y + r.Height * i / 4;
                    g.DrawLine(grid, r.X + 2 * k, gy, r.Right - 2 * k, gy);
                }
            // Scaled in 25% steps so light loads still fill the panel.
            double peak = d.CpuHistory.DefaultIfEmpty(0).Max();
            AreaGraph(g, k, r, d.CpuHistory, Math.Min(100, Math.Max(25, Math.Ceiling(peak * 1.15 / 25) * 25)), CpuBar);
            // "CPU" small, the reading large beside it (bottoms lined up), so the load reads at a glance.
            const float LabelPx = 11.5f, ValuePx = 22f;
            GlowCached(g, k, "CPU", r.X + pad, r.Y + 13 * k, LabelPx * k, Cyan);
            float valueX = r.X + pad + Gfx.Measure(g, "CPU", fonts.Bold) + 5 * k;
            GlowCached(g, k, d.Ready ? G("cpu", d.CpuNow, 0.5, 4).ToString("0") + "%" : "…", valueX, r.Y + 1 * k, ValuePx * k, Cyan);
            Overlay(g, "Up " + (d.Ready ? Fmt.Uptime(d.Uptime) : "…"), fonts.Uptime, UptimeColor, r.Right - pad, r.Bottom - 11.5f * 1.39f * k, true, Halo, k);
            // The clock speed now, bottom left (the System pop-out's "at 3.42 GHz").
            if (d.Ready && d.Ghz > 0)
                Overlay(g, d.Ghz.ToString("0.00", CultureInfo.InvariantCulture) + " GHz", fonts.Uptime, C(150, 225, 255), r.X + pad, r.Bottom - 11.5f * 1.39f * k, false, Halo, k);
            if (app.Settings.PowerButton)
            {
                for (int i = 0; i < 2; i++)
                {
                    int part = i == 0 ? PRestart : PShutDown;
                    bool isHot = hot == part;
                    IconButton(g, k, S(PowerIcon(i), k), i == 0 ? "" : "", i == 0 ? C(120, 200, 255) : C(255, 110, 100), isHot, isHot && pressing && downPart == part);
                }
            }
        }

        // ---- the usage bars under the CPU graph: RAM, each drive, the battery (laptops) -----------
        // Each: the share used, its percent, a size line ("10/48 GB", "40 GB free"); red from 90%
        // (battery: at 20% or less while unplugged).
        struct Dial { public string Label, Value; public double Share; public Color Light, Dark; public float Activity; public string Sub, SubShort; }
        // Activity: a drive's disk busy 0..100 (NaN: no bar). Sub: a line of detail under the label
        // ("6.8/32 GB", "120 GB free"), SubShort when that doesn't fit.

        // Gigabytes for the RAM line: "6.8" under 10, else whole ("32").
        static string Gb(long bytes)
        {
            double gb = bytes / 1073741824.0;
            return gb.ToString(gb < 10 ? "0.0" : "0", CultureInfo.InvariantCulture);
        }

        List<Dial> Dials()
        {
            var d = app.Data;
            var list = new List<Dial>();
            bool ramFull = d.MemFraction >= 0.9;
            list.Add(new Dial { Label = "RAM", Share = d.MemTotal > 0 ? d.MemFraction : 0, Value = d.MemTotal > 0 ? Fmt.Percent(d.MemFraction) : "…",
                                Light = ramFull ? HotLight : TealLight, Dark = ramFull ? Hot : Teal, Activity = float.NaN,
                                Sub = d.MemTotal > 0 ? Gb(d.MemUsed) + "/" + Gb(d.MemTotal) + " GB" : "", SubShort = d.MemTotal > 0 ? Gb(d.MemUsed) + " GB" : "" });
            foreach (var dr in d.Drives)
            {
                double used = dr.Total > 0 ? dr.Used / (double)dr.Total : 0;
                bool full = used >= 0.9;
                list.Add(new Dial { Label = dr.Name.TrimEnd('\\'), Share = used, Value = Fmt.Percent(used), Light = full ? HotLight : DriveLight, Dark = full ? Hot : DriveDark,
                                    Activity = d.Hw.DiskBusy(dr.Name), Sub = Fmt.Bytes(dr.Free) + " free", SubShort = Fmt.Bytes(dr.Free).Replace(" GB", "G").Replace(" TB", "T").Replace(" MB", "M") + " free" });
            }
            if (d.HasBattery)
            {
                bool low = !d.OnAc && d.Battery <= 0.2;
                string left = d.BatteryLeft > 0 && !d.OnAc ? (d.BatteryLeft / 3600) + "h " + (d.BatteryLeft / 60 % 60) + "m left" : "";
                list.Add(new Dial { Label = d.Charging ? "Charging" : "Battery", Share = d.Battery, Value = Fmt.Percent(d.Battery),
                                    Light = low ? HotLight : C(190, 240, 110), Dark = low ? Hot : C(110, 180, 40), Activity = float.NaN,
                                    Sub = left, SubShort = left });
            }
            return list;
        }

        // v3's usage bars, one under another: a white bar filled to the share used (red from 90%),
        // the name and size on its left, the percent on its right. A drive's disk activity is a thin
        // blue line along the bottom of its bar (amber from 80% busy).
        void DrawBars(Graphics g, float k, RectangleF row, List<Dial> dials)
        {
            for (int i = 0; i < dials.Count; i++)
            {
                var dl = dials[i];
                var r = new RectangleF(row.X, row.Y + i * BarStep * k, row.Width, BarH * k);
                UsageBar(g, k, r, dl.Share, string.IsNullOrEmpty(dl.Sub) ? dl.Label : dl.Label + "   " + dl.Sub, dl.Value, null, null, dl.Light, dl.Dark);
                if (float.IsNaN(dl.Activity) || dl.Activity < 0.5f) continue;
                var clip = g.Save();
                using (var path = Gfx.Rounded(r, 4 * k)) g.SetClip(path, CombineMode.Intersect);
                float share = Math.Min(1, dl.Activity / 100), lh = 2 * k;
                using (var b = new SolidBrush(dl.Activity >= 80 ? C(235, 140, 30) : C(30, 120, 220)))
                    g.FillRectangle(b, r.X, r.Bottom - lh, Math.Max(lh, r.Width * share), lh);
                g.Restore(clip);
            }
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

        // ---- network: v3's dark panel with a cyan title and light text --------------------------
        void DrawNetwork(Graphics g, float k, RectangleF box)
        {
            var f = fonts;
            var d = app.Data;
            var n = d.Net;
            Track(g, box, k, Sec.Network);
            float pad = 6 * k, x = box.X + pad, w = box.Width - 2 * pad, ry = box.Y + 2 * k;

            // The last minute's speeds, faint behind the speeds.
            var graph = new RectangleF(box.X + 1 * k, box.Y + 4 * k, box.Width - 2 * k, 34 * k);
            double top = Math.Max(8 * 1024, Math.Max(d.DownHistory.DefaultIfEmpty(0).Max(), d.UpHistory.DefaultIfEmpty(0).Max()) * 1.1);
            Sparkline(g, k, graph, d.UpHistory, top, C(150, 235, 170));  // the graph in green: upload pale,
            Sparkline(g, k, graph, d.DownHistory, top, CpuBar);           // download the CPU graph's green

            // The download speed large (red), the upload beside it (amber), their bottoms lined up.
            // Each number ends at a fixed place, so the arrows and units hold still as it changes.
            Speed(g, k, f.NetBig, Fmt.Down, NetDown, DownColor, x, ry, false);
            float lift = f.NetBig.GetHeight(g) - f.Body.GetHeight(g) - 2 * k;
            Speed(g, k, f.Body, Fmt.Up, NetUp, UpColor, x + w, ry + lift, true);

            // This PC's address on the network, and the link speed.
            ry += 27 * k;
            Gfx.Text(g, "IP", f.Small, TrackSoft, x, ry + 1 * k);
            string ip = !n.Connected && d.Ready ? "Offline" : string.IsNullOrEmpty(n.Ip) ? "-" : n.Ip;
            float ipX = x + Gfx.Measure(g, "IP", f.Small) + 5 * k;
            Shade(g, ip, f.Body, Color.White, ipX, ry, false, k);
            string link = n.LinkBitsPerSec > 0 ? Fmt.BitRate(n.LinkBitsPerSec) : "";
            if (link.Length > 0 && ipX + Gfx.Measure(g, ip, f.Body) + 6 * k < x + w - Gfx.Measure(g, link, f.Small))
                Gfx.Text(g, link, f.Small, TrackSoft, x + w, ry + 1 * k, StringAlignment.Far);

            // The data used today (from midnight), and the small button that resets the count (its
            // question says what was used since the last reset).
            var s = app.Settings;
            ry += 16 * k;
            var reset = S(NetResetRect, k);
            DataRow(g, k, "Today", s.NetToday == DateTime.Today ? s.NetTodayDown : 0, s.NetToday == DateTime.Today ? s.NetTodayUp : 0, x, reset.X - 4 * k, ry);
            bool rHot = hot == PNetReset;
            IconButton(g, k, reset, "\uE72C", C(185, 205, 230), rHot, rHot && pressing && downPart == PNetReset);
        }

        // The speeds shown, gliding to each new reading.
        double NetDown { get { double v = app.Data.Net.Down; return G("down", v, Math.Max(60, Math.Abs(v) * 0.015), Math.Max(16384, Math.Abs(v) * 0.35)); } }
        double NetUp { get { double v = app.Data.Net.Up; return G("up", v, Math.Max(60, Math.Abs(v) * 0.015), Math.Max(16384, Math.Abs(v) * 0.35)); } }

        // "Today      ↓ 1.2 GB     ↑ 80 MB": the label, then the two amounts in fixed columns.
        void DataRow(Graphics g, float k, string label, long down, long up, float left, float right, float y)
        {
            var f = fonts;
            Gfx.Text(g, label, f.Small, TrackSoft, left, y + 1 * k);
            float upCol = right - Gfx.Measure(g, Fmt.Up + " 88.8 MB", f.Body);
            Shade(g, Fmt.Down + " " + Fmt.Bytes(down), f.Body, Color.White, upCol - 6 * k, y, true, k);
            Shade(g, Fmt.Up + " " + Fmt.Bytes(up), f.Body, Color.White, right, y, true, k);
        }

        // "↓ 12.4 MB/s": the number ends at a fixed place (its digits are all one width, so the
        // decimal point holds still too) and the unit has a slot of its own after it, so neither
        // moves as the speed changes; the arrow sits just before the number. From x (or, alignRight,
        // ending at x).
        void Speed(Graphics g, float k, Font f, string arrow, double rate, Color c, float x, float y, bool alignRight)
        {
            string num, unit;
            Fmt.RateParts(rate, out num, out unit);
            float gap = 3 * k * f.Size / fonts.Bold.Size, aw = Gfx.Measure(g, arrow, f), nw = Gfx.Measure(g, "88.8", f);
            float uw = new[] { "KB/s", "MB/s", "GB/s" }.Max(u => Gfx.Measure(g, u, f));
            float numEnd = alignRight ? x - uw - gap : x + aw + gap + nw;
            Shade(g, num, f, c, numEnd, y, true, k);
            Shade(g, arrow, f, c, numEnd - Gfx.Measure(g, num, f) - gap - aw, y, false, k);
            Shade(g, unit, f, c, numEnd + gap, y, false, k);
        }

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
        readonly float[] rawBars = new float[32], bars = new float[16];

        void DrawMusic(Graphics g, float k, RectangleF box)
        {
            var f = fonts;
            var p = app.Player;
            var info = p.NowInfo;
            bool playing = p.NowState == PlayState.Playing;
            Track(g, box, k, Sec.Music);
            float pad = 6 * k, x = box.X + pad, w = box.Width - 2 * pad;
            if (info == null)
            {
                Gfx.TextFit(g, "No music playing", f.Bold, TrackSoft, x, box.Y + 4 * k, w);
                Gfx.TextFit(g, "Click to open the player", f.Body, Gfx.A(170, TrackSoft), x, box.Y + 19 * k, w);
            }
            else
            {
                string title = string.IsNullOrEmpty(info.Title) ? "Unknown title" : info.Title;
                V3Glass.ShadowTextFit(g, title, f.Bold, playing ? Color.White : C(205, 216, 230), x, box.Y + 4 * k, w, k);
                // The artist stops short of the time (drawn each second by DrawMusicTime); room is
                // kept for the longest it gets, so the artist doesn't shift as the seconds tick.
                double dur = p.Duration;
                float tw = dur > 0 ? Gfx.Measure(g, Fmt.Clock(dur) + " / " + Fmt.Clock(dur), f.Small) : 0;
                if (!string.IsNullOrEmpty(info.Artist))
                    Gfx.TextFit(g, info.Artist, f.Body, playing ? Cyan : Gfx.A(185, Cyan), x, box.Y + 19 * k, w - tw - 6 * k);
            }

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
            {
                bool isHot = hot == PLibrary;
                IconButton(g, k, S(MusicButton(3), k), "\uE8F1", C(185, 205, 230), isHot, isHot && pressing && downPart == PLibrary);
            }

            // The progress line's track (its fill is drawn each second by DrawMusicTime).
            var pr = S(ProgressRect, k);
            Gfx.FillRounded(g, pr, pr.Height / 2, Color.FromArgb(40, 255, 255, 255));

            // The spectrum's floor: a row of faint dots (its bars are drawn live over it).
            var sp = S(SpectrumRect, k);
            float gap = 1.6f * k, bw = (sp.Width - gap * (bars.Length - 1)) / bars.Length;
            using (var b = new SolidBrush(Color.FromArgb(26, 255, 255, 255)))
                for (int i = 0; i < bars.Length; i++) g.FillRectangle(b, sp.X + i * (bw + gap), sp.Bottom - 1.5f * k, bw, 1.5f * k);
        }

        // What moves each second: the time and the progress line.
        void DrawMusicTime(Graphics g, float k, RectangleF box)
        {
            var p = app.Player;
            if (p.NowInfo == null) return;
            double dur = p.Duration, pos = p.Position;
            if (dur <= 0) return;
            float pad = 6 * k;
            Gfx.Text(g, Fmt.Clock(pos) + " / " + Fmt.Clock(dur), fonts.Small, TrackSoft, box.Right - pad, box.Y + 20 * k, StringAlignment.Far);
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
                float v = live ? Math.Max(rawBars[2 * i], rawBars[2 * i + 1]) : 0;
                bars[i] = v > bars[i] ? v : bars[i] * (live ? 0.86f : 0f);
                if (bars[i] > 0.01f) anyBar = true;
            }
            if (!anyBar) return;
            var sp = S(SpectrumRect, k);
            float gap = 1.6f * k, bw = (sp.Width - gap * (bars.Length - 1)) / bars.Length;
            for (int i = 0; i < bars.Length; i++)
            {
                float h = Math.Max(1.5f * k, bars[i] * sp.Height);
                var c = Gfx.Mix(i < bars.Length / 2 ? SpecColors[0] : SpecColors[1], i < bars.Length / 2 ? SpecColors[1] : SpecColors[2], (i % (bars.Length / 2)) / (float)(bars.Length / 2));
                var r = new RectangleF(sp.X + i * (bw + gap), sp.Bottom - h, bw, h);
                using (var b = Gfx.Vertical(r, Gfx.Lighten(c, 0.35f), c)) g.FillRectangle(b, r);
            }
        }

        // ---- volume: v3's section, with the shared LED meter --------------------------------
        readonly LedMeter meter = new LedMeter();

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
            Gfx.Text(g, "Volume", f.Heading, Ink, box.X, box.Y);
            string level = !on ? "" : muted ? "Muted" : casting && app.Caster.Volume < 0 ? "…" : Fmt.Percent(ShownVolume);
            float lw = Gfx.Measure(g, level, f.Bold);
            Gfx.Text(g, level, f.Bold, muted ? Hot : Ink, box.Right, box.Y + 1.5f * k, StringAlignment.Far);
            float left = box.X + Gfx.Measure(g, "Volume", f.Heading) + 6 * k, right = box.Right - lw;
            if (casting)
            {
                // A cast icon, then the speaker's name in violet.
                var ic = new RectangleF(left, box.Y + 2 * k, 13 * k, 13 * k);
                Gfx.Icon(g, "", ic, C(110, 60, 200), 10 * k);
                Gfx.TextFit(g, app.Caster.Target.Name, f.Small, C(95, 50, 185), ic.Right + 3 * k, box.Y + 2.5f * k, right - 6 * k - ic.Right - 3 * k);
            }
            else Gfx.TextFit(g, a.Available ? Fmt.Device(a.DeviceName) : "No sound output", f.Small, InkSoft, left, box.Y + 2.5f * k, right - 6 * k - left);
            Track(g, S(VolTrack, k), k, Sec.Volume);
            bool spHot = hot == PSpeaker;
            meter.DrawStill(g, S(VolSpeaker, k), S(VolBar, k), k, on, muted, ShownVolume, spHot, spHot && pressing && downPart == PSpeaker);
        }

        void DrawMeterLive(Graphics g, float k)
        {
            if (Box(Sec.Volume).IsEmpty) return; // the card is turned off
            var a = app.Data.Audio;
            bool on = a.Available || Casting, muted = !Casting && a.Available && (a.Muted || previewMuted);
            meter.DrawLive(g, S(VolTrack, k), S(VolSpeaker, k), S(VolBar, k), k, on, muted, ShownVolume,
                           muted ? 0 : a.Level, muted ? 0 : a.PeakHold, muted ? 0 : a.Beat, hot == PVolume || draggingVolume);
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

        // How far a download is, gliding as it moves.
        double DlShare(DownloadItem it)
        {
            double part = it.Size > 0 ? Math.Min(1, it.Done / (double)it.Size) : 0;
            return G("dl" + it.FileName, part, 0.002, 0.01);
        }

        // ---- calendar: v3's macOS Big Sur month card ----------------------------------------
        // The month's name in red, single-letter weekdays, weekends in grey, today in a red disc and
        // a dot under days with reminders (orange) or notes (green); the next reminder at the foot.
        static readonly string CalFamily = PickFamily("Segoe UI Variable Text", "Segoe UI");

        static string PickFamily(params string[] names)
        {
            foreach (var n in names)
                try { using (new FontFamily(n)) return n; }
                catch (ArgumentException) { }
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
                case PMusicBead: Render(); AnchorAt(V3Glass.Bezel); app.TogglePlayer(); break;
                case PFaceBead: Render(); app.SetLayout(FaceLayout.Mini); break;
                case PCleanBead: Render(); AnchorAt(V3Glass.Bezel); app.ToggleCleanup(); break;
                case PTodayBead: Render(); AnchorAt(V3Glass.Bezel); app.ToggleToday(); break;
                case PLibrary: Render(); AnchorAt(PanelOf(Box(Sec.Music)).Y); app.OpenPlayerLibrary(); break;
                case PToolsBead: Render(); AnchorAt(V3Glass.Bezel); app.ToggleTools(); break;
                case PPowerBead: Render(); app.ShowPowerMenu(ScreenRect(BeadRect(BeadCount - 1))); break;
                case PRestart: Render(); app.ShowPowerMenu(ScreenRect(PowerIcon(0)), 1); break;
                case PShutDown: Render(); app.ShowPowerMenu(ScreenRect(PowerIcon(1)), 2); break;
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
                case PNetReset: Render(); app.ConfirmResetNetworkUsage(); break;
                default:
                    if (part < SectionPart) { Render(); break; }
                    var s = (Sec)(part - SectionPart);
                    AnchorAt(PanelOf(Box(s)).Y);
                    switch (s)
                    {
                        case Sec.Weather: app.ToggleWeather(); break;
                        case Sec.Network: break; // everything it knows is on the card
                        case Sec.Music: app.TogglePlayer(); break;
                        case Sec.Calendar: app.ToggleCalendar(); break;
                        case Sec.Volume: app.ToggleSpeakers(); break;
                        case Sec.Downloads: app.CloseDrawers(); app.OpenManager(ManagerTab.Downloads); break;
                        default: app.CloseDrawers(); MonitorApp.Open("taskmgr.exe"); break; // CPU, RAM, drives: the details are on the card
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
                if (animTimer != null) animTimer.Dispose();
                if (clean != null) clean.Dispose();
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
                Body = F("Segoe UI", 11.5f, FontStyle.Regular);
                Bold = F("Segoe UI", 11.5f, FontStyle.Bold);
                Heading = F("Segoe UI", 13f, FontStyle.Bold);
                Small = F("Segoe UI", 10.5f, FontStyle.Regular);
                Symbol = F("Segoe UI Symbol", 18f, FontStyle.Regular);
                SymbolSmall = F("Segoe UI Symbol", 13f, FontStyle.Regular);
                Thin = F("Segoe UI Light", 36f, FontStyle.Regular);
                Uptime = F("Segoe UI", 11.5f, FontStyle.Bold);
                BandNone = F("Segoe UI", 12.5f, FontStyle.Regular);
                BandTitle = F("Segoe UI Semibold", 13f, FontStyle.Regular);
                BandDot = F("Segoe UI", 11f, FontStyle.Regular);
                BandArtist = F("Segoe UI Semibold", 11.5f, FontStyle.Regular);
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
                Tiny = F("Segoe UI", 9f, FontStyle.Regular);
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
