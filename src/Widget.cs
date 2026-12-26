using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PCManager
{
    // ---------------------------------------------------------- main widget --
    // The Mini face, in System Monitor v3's frame (V3Glass): a silver bezel round blue glass, a
    // navy title band of round buttons (the player, Full, cleanup, Today, and Power at the right),
    // the music strip (the song, play / pause, previous, next, the library; can be turned off),
    // then one row of solid coloured cards (CPU, date, weather, network) that can be dragged into
    // any order, made wider or narrower (right edge) and taller or shorter (bottom edge), or turned
    // off in Settings; compact cards show just the reading, and the text size scales them. Along
    // the bottom, v3's LED meter for the Windows volume. Laid out in units (about 420 x 180 by
    // default), times K (the display scaling times the widget's size).
    class MainWidget : FaceWindow
    {
        // BandH: the title band, from the top of the glass. TrackH: the meter's track; FootH: the
        // strip below the cards that holds it.
        const float X0 = 14, Gap = 7, BandH = 52, HeaderY = 8, HeaderH = 44, RowY = 64, Edge = 4.5f, TrackH = 16, FootH = TrackH + 16;

        public static readonly Color EdgeA = Color.FromArgb(0, 220, 255), EdgeB = Color.FromArgb(150, 100, 255), EdgeC = Color.FromArgb(255, 70, 190);
        // The header buttons' colour under the mouse (and a quick pick for a card's colour).
        public static readonly Color HeaderColor = Color.FromArgb(132, 86, 226);
        // A card's colour: the one chosen from its right-click menu, or its own.
        Color Fill(CardKind kind, Color own) { var c = app.Settings.CardColor(kind); return c.IsEmpty ? own : c; }

        // The cards' own solid colours, each clearly its own: teal, violet, blue, pink. (The CPU card
        // turns amber and red when busy, so no card is red or orange.)
        public static readonly Color CpuCard = Color.FromArgb(0, 138, 118), DateCard = Color.FromArgb(116, 70, 210),
            WeatherCard = Color.FromArgb(28, 108, 214), NetCard = Color.FromArgb(204, 50, 126);
        public static readonly Color DateColor = DateCard;
        public static readonly Color ToolsCard = Color.FromArgb(62, 74, 150), MemoryCard = Color.FromArgb(160, 46, 84), DiskCard = Color.FromArgb(0, 112, 164),
            BatteryCard = Color.FromArgb(48, 134, 60), UptimeCard = Color.FromArgb(80, 66, 206), PingCard = Color.FromArgb(12, 124, 144), TimerCard = Color.FromArgb(170, 112, 4);
        public static Color OwnColor(CardKind k)
        {
            switch (k)
            {
                case CardKind.Cpu: return CpuCard;
                case CardKind.Date: return DateCard;
                case CardKind.Weather: return WeatherCard;
                case CardKind.Net: return NetCard;
                case CardKind.Tools: return ToolsCard;
                case CardKind.Memory: return MemoryCard;
                case CardKind.Disk: return DiskCard;
                case CardKind.Battery: return BatteryCard;
                case CardKind.Uptime: return UptimeCard;
                case CardKind.Ping: return PingCard;
                default: return TimerCard;
            }
        }

        enum Zone { None, Header, Title, Play, StripButton, Strip, Button, Card, CardWidth, RowHeight, Speaker, Volume, Grip, CastStop, DlOpen, PowerPill, PillStop }

        FontSet fonts, cardFonts;
        Size pixelSize;
        Zone hot = Zone.None;
        int hotIndex = -1;          // the button or card under the mouse
        Zone downZone = Zone.None;
        int downIndex = -1;
        Point downAt;
        bool pressing, resizing, draggingVolume;
        float resizeFrom;
        Point resizeStart;
        // Dragging a card: which (in the order), and where the mouse holds it (units from its left).
        CardSetting dragCard;
        float dragGrab, dragX;
        // Resizing a card or the row: the value it started at, and where the mouse started (units).
        float sizeFrom, sizeStart;
        // Where the header's track text ends (units): clicking it opens the player.
        float titleRight = X0;
        // For --snapshot only: the player button lit, a button under the mouse, the volume muted.
        bool previewLit, previewMuted;

        public MainWidget(MonitorApp app) : base(app)
        {
            pixelSize = PixelSize;
            Size = pixelSize;
        }

        public override float K { get { return app.Scale * app.Settings.Size; } }

        // ---- layout, in units
        List<CardSetting> Cards { get { return app.Settings.Cards.Where(c => c.Show).ToList(); } }
        // Bare: with a single card on, the widget is just that card in its glass (no band and beads, music
        // strip, casting/downloads rows or volume meter), as small as the card. Dragging the card moves it;
        // right-click still opens the menu.
        bool Bare { get { return app.Settings.Cards.Count(c => c.Show) == 1; } }
        const float BarePad = V3Glass.Bezel + 3;
        float Left0 { get { return Bare ? BarePad : X0; } }
        // The text size scales the cards (and so their text) as a whole; compact cards are short
        // and show just the reading.
        float TS { get { return app.Settings.TextScale; } }
        bool Compact { get { return app.Settings.CompactCards; } }
        const float CompactRow = 44;
        float RowH { get { return (Compact ? CompactRow : app.Settings.RowHeight) * TS; } }
        float RowW { get { var c = Cards; return c.Sum(x => WidthOf(x)) + Gap * Math.Max(0, c.Count - 1); } }

        // The next reminder or linked event within a week, shown beside the date on a widened Date
        // card (the widget grows to make room); null when there's none.
        CalendarItem upcoming;
        float dateGrow; // units the Date card is widened by for it
        public const int UpcomingDays = 7;

        // The text sizes follow the row's height (as the card fonts do).
        float RowScale { get { return Math.Max(0.8f, Math.Min(2.1f, RowH / Settings.DefaultRowHeight)); } }
        float DateColumn { get { return 48 * RowScale; } }
        float WidthOf(CardSetting c) { return c.Width * TS + (c.Kind == CardKind.Date ? dateGrow : 0); }

        // Looks for the next entry again (each minute, and when the calendar or the layout changes);
        // true when that changes the widget's width.
        public bool RefreshUpcoming()
        {
            var now = DateTime.Now;
            var next = app.Calendar.Next(now);
            if (next != null && next.When > now.AddDays(UpcomingDays)) next = null;
            var date = Cards.FirstOrDefault(c => c.Kind == CardKind.Date);
            float grow = next != null && date != null && !Compact ? Math.Max(0, DateColumn + 104 * RowScale - date.Width * TS) : 0;
            upcoming = date != null ? next : null;
            bool changed = Math.Abs(grow - dateGrow) > 0.01f;
            dateGrow = grow;
            return changed;
        }

        // Wide enough for the cards, and for the track and the buttons.
        float HeaderNeed { get { return 2 * X0 + 190 + ButtonCount * (ButtonD + ButtonGap); } }
        // The row of the shown cards: the widget is only as wide as they need (hidden cards add nothing), and the
        // cards still on share out the room it leaves.
        float FullRowW { get { var c = Cards; return c.Sum(x => WidthOf(x)) + Gap * Math.Max(0, c.Count - 1); } }
        // How much wider than its own width each shown card is drawn, to fill the row.
        float Stretch { get { int n = Cards.Count; return n == 0 ? 0 : Math.Max(0, (X1 - Left0 - RowW) / n); } }
        public float BaseW { get { return Bare ? 2 * BarePad + FullRowW : Math.Max(Math.Max(HeaderNeed, 2 * X0 + FullRowW), 220); } }
        public float BaseH { get { return Bare ? 2 * BarePad + RowH : (Cards.Count == 0 ? RowTop + 18 : RowTop + RowH) + FootH; } }

        // The music strip (when on) sits under the band, and the cards under it.
        const float StripH = 28;
        bool HasStrip { get { return app.Settings.MusicStrip && !Bare; } }
        // The casting row sits under the music strip and exists only while PC audio goes to a speaker.
        const float CastH = 24;
        bool HasCast { get { return app.Caster.Active && !Bare; } }
        float CastTop { get { return RowY + (HasStrip ? StripH + Gap : 0); } }
        // The downloads row, under the casting row, exists only while something downloads.
        bool HasDl { get { return app.DownloadsActive && !Bare; } }
        float DlTop { get { return CastTop + (HasCast ? CastH + Gap : 0); } }
        float RowTop { get { return Bare ? BarePad : DlTop + (HasDl ? CastH + Gap : 0); } }
        RectangleF DlRect { get { return new RectangleF(X0, DlTop, X1 - X0, CastH); } }
        RectangleF DlOpenRect { get { return new RectangleF(X1 - 60, DlTop + 4, 54, CastH - 8); } }
        RectangleF StripRect { get { return new RectangleF(X0, RowY, X1 - X0, StripH); } }
        RectangleF CastRect { get { return new RectangleF(X0, CastTop, X1 - X0, CastH); } }
        RectangleF CastStopRect { get { return new RectangleF(X1 - 60, CastTop + 4, 54, CastH - 8); } }
        // The strip's buttons at its right end: previous, next, the library.
        const int StripPrev = 0, StripNext = 1, StripLibrary = 2;
        const float StripBtnD = 20;
        RectangleF StripButton(int i)
        {
            var s = StripRect;
            float x = s.Right - 6 - (3 - i) * StripBtnD - (2 - i) * 4;
            return new RectangleF(x, s.Y + (s.Height - StripBtnD) / 2, StripBtnD, StripBtnD);
        }
        float X1 { get { return BaseW - Left0; } }
        RectangleF HeaderRect { get { return new RectangleF(X0, HeaderY, X1 - X0, HeaderH); } }
        // In the bottom right corner, on the bezel just past the meter's track.
        RectangleF GripRect { get { return new RectangleF(BaseW - 13, BaseH - 13, 12, 12); } }

        public override Size PixelSize { get { return new Size((int)Math.Ceiling(BaseW * K), (int)Math.Ceiling(BaseH * K)); } }

        // Each shown card's place: the shown cards stretch evenly to fill the row (when some cards are
        // off, or the header makes the widget wider). While a card is dragged, its slot stays where
        // it would drop and the card itself follows the mouse.
        List<KeyValuePair<CardSetting, RectangleF>> CardRects()
        {
            var list = new List<KeyValuePair<CardSetting, RectangleF>>();
            float x = Left0, extra = Stretch;
            foreach (var c in Cards)
            {
                list.Add(new KeyValuePair<CardSetting, RectangleF>(c, new RectangleF(x, RowTop, WidthOf(c) + extra, RowH)));
                x += WidthOf(c) + extra + Gap;
            }
            return list;
        }

        static RectangleF S(RectangleF r, float k) { return new RectangleF(r.X * k, r.Y * k, r.Width * k, r.Height * k); }

        // ---- the band's beads: the player, the other face and Today from the left, and
        // Power (when on in Settings) at the right end. Each is a glossy bead in its own colours.
        const int PlayerButton = 0, FaceButton = 1, TodayButton = 2, PowerButton = 3;
        const float ButtonD = 42, ButtonGap = 7;
        int ButtonCount { get { return Bare ? 0 : 3 + (app.Settings.PowerButton ? 1 : 0); } }

        RectangleF ButtonRect(int i)
        {
            float x = i == PowerButton ? X1 - ButtonD : X0 + i * (ButtonD + ButtonGap);
            return new RectangleF(x, HeaderY + (HeaderH - ButtonD) / 2, ButtonD, ButtonD);
        }

        // ---- the power timer's pill: in the band between the beads and Power while a timer runs. Its words
        // shrink to fit: "⏻ Shuts down in 1:24:37", "⏻ 1:24:37", "1:24:37". The × cancels; the rest opens a menu.
        RectangleF PillRect
        {
            get
            {
                float left = X0 + 3 * (ButtonD + ButtonGap), right = app.Settings.PowerButton ? X1 - ButtonD - ButtonGap : X1, h = 28;
                return new RectangleF(left, HeaderY + (HeaderH - h) / 2, right - left, h);
            }
        }
        bool HasPill { get { return !Bare && PowerTimer.Active && PillRect.Width >= 46; } }
        bool PillHasStop { get { return PillRect.Width >= 120; } }
        RectangleF PillStopRect { get { var r = PillRect; return new RectangleF(r.Right - 24, r.Y, 24, r.Height); } }

        void DrawPill(Graphics g, float k)
        {
            var u = PillRect;
            bool stop = PillHasStop;
            string key = PowerTimer.LongText + "|" + hot + "|" + u.Width.ToString("0.0", CultureInfo.InvariantCulture);
            Cached(g, "pill", S(u, k), 6 * k + 2, key, cg =>
            {
                var r = S(u, k);
                V3Glass.CardShadow(cg, r, r.Height / 2, k);
                Gfx.SolidCard(cg, r, r.Height / 2, k, Color.FromArgb(226, 60, 72), hot == Zone.PowerPill);
                float left = r.X + 10 * k, right = stop ? r.Right - 24 * k : r.Right - 8 * k, avail = right - left;
                string clock = PowerTimer.Clock(PowerTimer.Left);
                var font = fonts.Bold;
                string s = new[] { "\u23FB  " + PowerTimer.LongText, "\u23FB  " + clock, clock }.FirstOrDefault(x => Gfx.Measure(cg, x, font) <= avail);
                if (s == null) { s = clock; font = fonts.SmallBold; }
                float tw = Gfx.Measure(cg, s, font);
                V3Glass.ShadowText(cg, s, font, Color.White, left + Math.Max(0, (avail - tw) / 2), r.Y + (r.Height - font.GetHeight(cg)) / 2, k);
                if (stop)
                {
                    var x = S(PillStopRect, k);
                    if (hot == Zone.PillStop) Gfx.FillRounded(cg, RectangleF.Inflate(x, -3 * k, -4 * k), 8 * k, Color.FromArgb(60, 255, 255, 255));
                    Gfx.Text(cg, "\u00D7", fonts.Bold, Color.White, x.X + x.Width / 2 - 2 * k, x.Y + (x.Height - fonts.Bold.GetHeight(cg)) / 2, StringAlignment.Center);
                }
            });
        }

        // ---- the LED meter along the bottom, in a recessed track: the speaker (click to mute), the
        // segments (click or drag to set the volume), then the percentage. The wheel anywhere on the
        // widget turns it in 2% steps.
        const float PctW = 38;
        RectangleF TrackRect { get { return new RectangleF(X0, BaseH - FootH + 8, X1 - X0, TrackH); } }
        RectangleF SpeakerRect { get { var t = TrackRect; return new RectangleF(t.X + 2.5f, t.Y + 2, TrackH - 4, TrackH - 4); } }
        RectangleF BarRect { get { var t = TrackRect; float x = SpeakerRect.Right + 7; return new RectangleF(x, t.Y + 5, t.Right - PctW - x, TrackH - 10); } }

        Zone HitTest(Point pt, out int index)
        {
            index = -1;
            var u = new PointF(pt.X / K, pt.Y / K);
            for (int i = 0; i < ButtonCount; i++)
                if (RectangleF.Inflate(ButtonRect(i), 2, 2).Contains(u)) { index = i; return Zone.Button; }
            if (HasPill && PillRect.Contains(u)) return PillHasStop && PillStopRect.Contains(u) ? Zone.PillStop : Zone.PowerPill;
            if (GripRect.Contains(u)) return Zone.Grip;
            var rects = CardRects();
            for (int i = 0; i < rects.Count; i++)
            {
                var r = rects[i].Value;
                if (u.Y >= r.Y && u.Y <= r.Bottom + Edge && Math.Abs(u.X - r.Right) <= Edge) { index = i; return Zone.CardWidth; }
                if (!Compact && u.X >= r.X && u.X <= r.Right && Math.Abs(u.Y - r.Bottom) <= Edge) { index = i; return Zone.RowHeight; }
                if (r.Contains(u)) { index = i; return Zone.Card; }
            }
            // The speaker and the bar only answer while there is an output device to set.
            var sp = SpeakerRect;
            float dx = u.X - (sp.X + sp.Width / 2), dy = u.Y - (sp.Y + sp.Height / 2), sr = sp.Width / 2 + 2;
            bool audio = app.Data.Audio.Available && !Bare; // no meter on a bare card
            var t = TrackRect;
            var bar = BarRect;
            if (audio && dx * dx + dy * dy <= sr * sr) return Zone.Speaker;
            if (audio && u.Y >= t.Y - 2 && u.Y <= t.Bottom + 2 && u.X >= bar.X - 5 && u.X <= bar.Right + 5) return Zone.Volume;
            if (HasDl && DlRect.Contains(u))
                return RectangleF.Inflate(DlOpenRect, 3, 3).Contains(u) ? Zone.DlOpen : Zone.Strip;
            if (HasCast && CastRect.Contains(u))
                return RectangleF.Inflate(CastStopRect, 3, 3).Contains(u) ? Zone.CastStop : Zone.Strip;
            if (HasStrip && StripRect.Contains(u))
            {
                for (int i = 0; i < 3; i++)
                    if (RectangleF.Inflate(StripButton(i), 2, 2).Contains(u)) { index = i; return Zone.StripButton; }
                float px = StripRect.X + StripPad;
                if (app.Player.NowInfo != null && u.X >= px - 2 && u.X <= px + V3Glass.PlayD + 2) return Zone.Play;
                return u.X <= titleRight + 4 ? Zone.Title : Zone.Strip;
            }
            if (!Bare && u.Y >= HeaderY - 4 && u.Y <= HeaderY + HeaderH + 4) return Zone.Header;
            return Zone.None;
        }

        // For --snapshot: shows the player button lit (as while its pop-out is open), a button under
        // the mouse (-1: none) and the volume muted, without touching the PC's real volume.
        public void Preview(bool playerLit, int hoverButton, bool muted)
        {
            previewLit = playerLit;
            previewMuted = muted;
            hot = hoverButton >= 0 ? Zone.Button : Zone.None;
            hotIndex = hoverButton;
            Render();
        }

        // ---- drawing
        public override void Render()
        {
            if (IsDisposed) return;
            var size = PixelSize;
            float k = K;
            if (fonts == null || Math.Abs(fonts.K - k) > 0.0001f)
            {
                if (fonts != null) fonts.Dispose();
                fonts = new FontSet(k);
            }
            // The cards' text grows and shrinks with the row's height.
            float ck = k * RowScale;
            if (cardFonts == null || Math.Abs(cardFonts.K - ck) > 0.0001f)
            {
                if (cardFonts != null) cardFonts.Dispose();
                cardFonts = new FontSet(ck);
            }
            bool resized = size != pixelSize;
            pixelSize = size;
            var surface = Surface(size);
            using (var g = Graphics.FromImage(surface))
            {
                g.Clear(Color.Transparent);
                Gfx.Prepare(g);
                Draw(g, k);
            }
            // Everything but the meter's live part is drawn: keep the pixels under it, so the meter
            // can redraw ~30 times a second on its own (RenderMeter), then draw it.
            KeepMeterUnder(surface, k);
            using (var g = Graphics.FromImage(surface))
            {
                Gfx.Prepare(g);
                DrawMeter(g, k);
            }
            if (resized) Push(size, Location);
            else Push(size);
        }

        // The pixels under the meter's track (the track and the percentage, without the live part).
        Bitmap meterUnder;
        Rectangle meterArea;

        // The meter's places in pixels, worked out with each whole frame (the layout's properties
        // walk the cards, too much for 30 times a second).
        RectangleF trackPx, speakerPx, barPx;

        void KeepMeterUnder(Bitmap surface, float k)
        {
            if (Bare) { meterArea = Rectangle.Empty; return; }
            trackPx = S(TrackRect, k);
            speakerPx = S(SpeakerRect, k);
            barPx = S(BarRect, k);
            var t = trackPx;
            var area = Rectangle.Intersect(Rectangle.FromLTRB((int)Math.Floor(t.X) - 1, (int)Math.Floor(t.Y) - 1, (int)Math.Ceiling(t.Right) + 1, (int)Math.Ceiling(t.Bottom) + 1),
                                           new Rectangle(Point.Empty, surface.Size));
            if (area.Width <= 0 || area.Height <= 0) { meterArea = Rectangle.Empty; return; }
            if (meterUnder == null || meterUnder.Size != area.Size)
            {
                if (meterUnder != null) meterUnder.Dispose();
                meterUnder = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb);
            }
            meterArea = area;
            meterK = k;
            using (var g = Graphics.FromImage(meterUnder))
            {
                CopyMode(g);
                g.DrawImage(surface, new Rectangle(Point.Empty, area.Size), area, GraphicsUnit.Pixel);
            }
        }

        float meterK;

        // An exact pixel-for-pixel copy (no blending, smoothing or half-pixel shift).
        static void CopyMode(Graphics g)
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.None;
        }

        // Redraws only the meter (while sound plays, ~30 times a second): puts back what was under
        // it, draws it again and hands the frame to Windows. The rest stays as last drawn.
        public override void RenderMeter()
        {
            if (IsDisposed || !Visible || Bare) return;
            // Every change of layout or size draws the whole widget (Render), which also places the
            // meter again, so the places kept from then still hold.
            // A change of scale not drawn yet also gets a whole frame.
            float k = K;
            if (meterUnder == null || meterArea.IsEmpty || Math.Abs(k - meterK) > 0.0001f) { Render(); return; }
            var surface = Surface(pixelSize);
            using (var g = Graphics.FromImage(surface))
            {
                CopyMode(g);
                g.DrawImage(meterUnder, meterArea, new Rectangle(Point.Empty, meterArea.Size), GraphicsUnit.Pixel);
                g.CompositingMode = CompositingMode.SourceOver;
                Gfx.Prepare(g);
                DrawMeter(g, k);
            }
            PushArea(pixelSize, meterArea);
        }

        // The glass frame (bezel, glass, title band, gloss) only changes with the size, so it's drawn
        // once into a bitmap and copied in each frame.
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
                    V3Glass.Frame(fg, new RectangleF(0, 0, BaseW * k, BaseH * k), k, Bare ? 0 : BandH * k);
                }
            }
            var state = g.Save();
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.None;
            var all = new Rectangle(Point.Empty, size);
            g.DrawImage(frameCache, all, all, GraphicsUnit.Pixel);
            g.Restore(state);
        }

        void Draw(Graphics g, float k)
        {
            float w = BaseW, h = BaseH;
            DrawFrame(g, k);

            // The title band: the beads. Then the music strip under it.
            var f = fonts;
            for (int i = 0; i < ButtonCount; i++)
            {
                int b = i;
                string key = hot + "|" + hotIndex + "|" + pressing + "|" + downZone + "|" + downIndex + "|" + ButtonLit(b);
                Cached(g, "button" + b, S(ButtonRect(b), k), 6 * k + 2, key, cg => DrawButton(cg, k, b));
            }
            if (HasPill) DrawPill(g, k);
            if (HasStrip) DrawStrip(g, k);
            if (HasCast) DrawCast(g, k);
            if (HasDl) DrawDl(g, k);

            var rects = CardRects();
            for (int i = 0; i < rects.Count; i++)
            {
                var c = rects[i].Key;
                var r = rects[i].Value;
                if (c == dragCard)
                {
                    // The slot it will drop into.
                    using (var path = Gfx.Rounded(S(r, k), 12 * k))
                    using (var pen = new Pen(Gfx.A(120, Gfx.InkSoft), 1.2f * k) { DashStyle = DashStyle.Dash }) g.DrawPath(pen, path);
                    continue;
                }
                DrawCard(g, k, c, S(r, k), i);
            }
            if (dragCard != null)
            {
                // The dragged card, lifted, under the mouse.
                var r = new RectangleF(dragX - dragGrab, RowTop - 3, WidthOf(dragCard) + Stretch, RowH);
                using (var path = Gfx.Rounded(S(new RectangleF(r.X + 2, r.Y + 5, r.Width, r.Height), k), 12 * k))
                using (var b = new SolidBrush(Color.FromArgb(45, 20, 30, 60))) g.FillPath(b, path);
                DrawCard(g, k, dragCard, S(r, k), -1);
            }
            if (Cards.Count == 0)
            {
                string off = "All cards are off: Settings > General";
                V3Glass.ShadowText(g, off, f.Small, Color.White, (w * k - Gfx.Measure(g, off, f.Small)) / 2, RowTop * k, k);
            }
            if (!Bare)
            {
                var a = app.Data.Audio;
                string key = a.Available + "|" + a.Muted + "|" + previewMuted + "|" + a.Volume.ToString("R", CultureInfo.InvariantCulture) + "|" + hot + "|" + pressing + "|" + downZone;
                Cached(g, "track", S(TrackRect, k), 2 * k + 2, key, cg => DrawTrack(cg, k));
            }
            DrawGrip(g, k);
        }

        const float StripPad = 5;

        // The music strip: a recessed track like the meter's, with the play/pause button, the song in
        // bold and its artist in cyan (a quiet "No music playing" when nothing is loaded), and at
        // its right end previous, next and the library. Kept as a bitmap until what it shows changes.
        void DrawStrip(Graphics g, float k)
        {
            var p = app.Player;
            var info = p.NowInfo;
            string key = (info == null ? "-" : info.Title + "\u0001" + info.Artist) + "|" + p.NowState + "|" + hot + "|" + hotIndex + "|" + pressing + "|" + downZone + "|" + app.PlayerOpen;
            Cached(g, "strip", S(StripRect, k), 2 * k + 2, key, cg =>
            {
                var f = fonts;
                var s = S(StripRect, k);
                V3Glass.Track(cg, s, k);
                float left = s.X + StripPad * k, right = S(StripButton(0), k).X - 8 * k, cy = s.Y + s.Height / 2;
                titleRight = V3Glass.NowPlaying(cg, p, left, right, cy, k, f.Body, f.Bold, f.Small, f.SmallBold, hot == Zone.Title, titleRight * k, hot == Zone.Play) / k;
                string[] glyphs = { "", "", "" };
                for (int i = 0; i < 3; i++)
                {
                    var r = S(StripButton(i), k);
                    bool isHot = hot == Zone.StripButton && hotIndex == i, down = isHot && pressing && downZone == Zone.StripButton;
                    bool off = info == null && i != StripLibrary;
                    if (isHot && !off) Gfx.FillRounded(cg, r, r.Height / 2, Color.FromArgb(down ? 70 : 44, 255, 255, 255));
                    var c = off ? Color.FromArgb(90, 200, 215, 235) : isHot ? Color.White : Color.FromArgb(215, 220, 232, 245);
                    Gfx.Icon(cg, glyphs[i], r, c, (i == StripLibrary ? 11.5f : 10.5f) * k);
                }
            });
        }

        // The casting row: "Casting to <speaker>" (or Connecting / Reconnecting, or the problem) in the
        // same recessed track as the strip, and a Stop button at its right end.
        void DrawCast(Graphics g, float k)
        {
            var c = app.Caster;
            var target = c.Target;
            string name = target == null ? "speaker" : target.Name;
            string note = c.Note;
            CastState state = c.State;
            bool hotStop = hot == Zone.CastStop, downStop = hotStop && pressing && downZone == Zone.CastStop;
            string key = state + "|" + name + "|" + note + "|" + hotStop + "|" + downStop;
            Cached(g, "cast", S(CastRect, k), 2 * k + 2, key, cg =>
            {
                var f = fonts;
                var s = S(CastRect, k);
                V3Glass.Track(cg, s, k);
                string text = state == CastState.Casting ? "Casting to " + name
                            : state == CastState.Reconnecting ? "Reconnecting to " + name + "..." : "Connecting to " + name + "...";
                bool warn = !string.IsNullOrEmpty(note) && state != CastState.Connecting;
                var stop = S(CastStopRect, k);
                float left = s.X + StripPad * k + 2 * k, room = stop.X - 8 * k - left;
                var nameFont = f.SmallBold;
                if (warn)
                {
                    // the problem takes the line, in amber, so it can't be missed
                    text = note;
                }
                while (text.Length > 4 && Gfx.Measure(cg, text, nameFont) > room) text = text.Substring(0, text.Length - 2).TrimEnd() + "…";
                Gfx.Text(cg, text, nameFont, warn ? Color.FromArgb(255, 200, 90) : Color.FromArgb(150, 235, 200), left, s.Y + (s.Height - nameFont.GetHeight(cg)) / 2);
                Gfx.FillRounded(cg, stop, stop.Height / 2, Color.FromArgb(downStop ? 110 : hotStop ? 80 : 46, 255, 255, 255));
                var sf = f.Small;
                Gfx.Text(cg, "Stop", sf, hotStop ? Color.White : Color.FromArgb(225, 230, 240, 250),
                         stop.X + stop.Width / 2, stop.Y + (stop.Height - sf.GetHeight(cg)) / 2, StringAlignment.Center);
            });
        }

        // The downloads row: "Downloading 2 files - 45% - 3.2 MB/s" and an Open button for the Downloads tab.
        void DrawDl(Graphics g, float k)
        {
            string text = app.DownloadsText;
            bool hotOpen = hot == Zone.DlOpen, downOpen = hotOpen && pressing && downZone == Zone.DlOpen;
            string key = text + "|" + hotOpen + "|" + downOpen;
            Cached(g, "dl", S(DlRect, k), 2 * k + 2, key, cg =>
            {
                var f = fonts;
                var s = S(DlRect, k);
                V3Glass.Track(cg, s, k);
                var open = S(DlOpenRect, k);
                float left = s.X + StripPad * k + 2 * k, room = open.X - 8 * k - left;
                var nameFont = f.SmallBold;
                string t = text;
                while (t.Length > 4 && Gfx.Measure(cg, t, nameFont) > room) t = t.Substring(0, t.Length - 2).TrimEnd() + "…";
                Gfx.Text(cg, t, nameFont, Color.FromArgb(150, 200, 255), left, s.Y + (s.Height - nameFont.GetHeight(cg)) / 2);
                Gfx.FillRounded(cg, open, open.Height / 2, Color.FromArgb(downOpen ? 110 : hotOpen ? 80 : 46, 255, 255, 255));
                var sf = f.Small;
                Gfx.Text(cg, "Open", sf, hotOpen ? Color.White : Color.FromArgb(225, 230, 240, 250),
                         open.X + open.Width / 2, open.Y + (open.Height - sf.GetHeight(cg)) / 2, StringAlignment.Center);
            });
        }

        // Whether a bead is lit: its pop-out (or window) is open.
        bool ButtonLit(int b)
        {
            return b == PlayerButton ? app.PlayerOpen || previewLit : b == TodayButton && app.TodayOpen;
        }

        // The meter's still part: v3's recessed track, and the percentage at its right end (red
        // when muted). Drawn with the rest; the live part goes over it (DrawMeter).
        void DrawTrack(Graphics g, float k)
        {
            var a = app.Data.Audio;
            bool on = a.Available, muted = on && (a.Muted || previewMuted);
            var t = S(TrackRect, k);
            V3Glass.Track(g, t, k);
            string pct = on ? Math.Round(Math.Max(0, Math.Min(1, a.Volume)) * 100).ToString(CultureInfo.CurrentCulture) + "%" : "–";
            var f = fonts.SmallBold;
            Gfx.Text(g, pct, f, muted || !on ? V3Glass.MutedColor : Color.White, t.Right - 6 * k, t.Y + (t.Height - f.GetHeight(g)) / 2, StringAlignment.Far);
            bool spHot = hot == Zone.Speaker;
            meter.DrawStill(g, S(SpeakerRect, k), S(BarRect, k), k, on, muted, Math.Max(0, Math.Min(1, a.Volume)), spHot, spHot && pressing && downZone == Zone.Speaker);
        }

        // The meter's live part: the LED segments lit by whatever is playing, the peak mark, the
        // handle at the Windows volume and the beat's rings round the speaker.
        readonly LedMeter meter = new LedMeter();

        void DrawMeter(Graphics g, float k)
        {
            if (Bare) return;
            var a = app.Data.Audio;
            bool on = a.Available, muted = on && (a.Muted || previewMuted);
            meter.DrawLive(g, trackPx, speakerPx, barPx, k, on, muted, Math.Max(0, Math.Min(1, a.Volume)),
                           muted ? 0 : a.Level, muted ? 0 : a.PeakHold, muted ? 0 : a.Beat, hot == Zone.Volume || draggingVolume);
        }

        // ---- parts kept as bitmaps: the cards and buttons whose look changes far less often than
        // the widget redraws (each second, and on every mouse change) are drawn once into a bitmap,
        // keyed by everything they show, and copied in until the key changes.
        sealed class Part { public string Key; public Bitmap Bmp; public Point At; }
        readonly Dictionary<string, Part> parts = new Dictionary<string, Part>();

        void Cached(Graphics g, string id, RectangleF r, float pad, string key, Action<Graphics> draw)
        {
            var area = Rectangle.FromLTRB((int)Math.Floor(r.X - pad), (int)Math.Floor(r.Y - pad), (int)Math.Ceiling(r.Right + pad), (int)Math.Ceiling(r.Bottom + pad));
            if (area.Width <= 0 || area.Height <= 0) return;
            key = key + "|" + area + "|" + K.ToString("R", CultureInfo.InvariantCulture) + "|" + CK.ToString("R", CultureInfo.InvariantCulture);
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

        // What a card shows, as a key for Cached; null for the CPU card (its graph moves each second).
        string CardKey(CardSetting c, bool isHot, int index)
        {
            var d = app.Data;
            string common = c.Kind + "|" + isHot + "|" + (index >= 0 && hotIndex == index ? hot.ToString() : "") + "|" + Compact + app.Settings.TextSize + "|";
            switch (c.Kind)
            {
                case CardKind.Date:
                    var now = DateTime.Now;
                    return common + app.CalendarOpen + "|" + Fill(CardKind.Date, DateCard).ToArgb() + "|" + now.ToString("yyyyMMdd ddd MMM", CultureInfo.CurrentCulture) + "|" +
                           (upcoming == null ? "" : upcoming.When.Ticks + "|" + upcoming.Text + "|" + Fmt.Time(upcoming.When));
                case CardKind.Weather:
                    var w = d.Weather;
                    return common + app.WeatherOpen + "|" + Fill(CardKind.Weather, WeatherCard).ToArgb() + "|" + app.Settings.HasWeatherPlace + "|" + d.WeatherError + "|" + app.Settings.WeatherName + "|" +
                           (w == null ? "-" : w.Fetched.Ticks + "|" + Fmt.Temp(w.Temp) + Fmt.Temp(w.High) + Fmt.Temp(w.Low) + "|" + w.Code + w.IsDay + "|" + w.Alerts.Count +
                                              (w.Alerts.Count > 0 ? w.Alerts[0].Level.ToString() : "") + "|" + (w.RainSoon != null));
                case CardKind.Net:
                    string dn, du, un, uu;
                    Fmt.NetRateParts(d.Net.Down, out dn, out du);
                    Fmt.NetRateParts(d.Net.Up, out un, out uu);
                    return common + app.NetworkOpen + "|" + Fill(CardKind.Net, NetCard).ToArgb() + "|" + d.Net.Connected + d.Ready + "|" + dn + du + un + uu;
                default: return null;
            }
        }

        void DrawCard(Graphics g, float k, CardSetting c, RectangleF r, int index)
        {
            bool isHot = index >= 0 && hotIndex == index && (hot == Zone.Card || hot == Zone.CardWidth || hot == Zone.RowHeight);
            string key = index >= 0 ? CardKey(c, isHot, index) : null;
            if (key != null) Cached(g, "card" + c.Kind, r, 3 * k + 2, key, cg => DrawCardNow(cg, k, c, r, index, isHot));
            else DrawCardNow(g, k, c, r, index, isHot);
        }

        void DrawCardNow(Graphics g, float k, CardSetting c, RectangleF r, int index, bool isHot)
        {
            // Set into v3's glass: a soft shadow under the card and a thin dark rim round it.
            if (index >= 0) V3Glass.CardShadow(g, r, 12 * k, k);
            switch (c.Kind)
            {
                case CardKind.Cpu: DrawCpu(g, r, isHot || app.SystemOpen); break;
                case CardKind.Date: DrawDate(g, r, isHot || app.CalendarOpen); break;
                case CardKind.Weather: DrawWeather(g, r, isHot || app.WeatherOpen); break;
                case CardKind.Net: DrawNet(g, r, isHot || app.NetworkOpen); break;
                default: DrawInfo(g, r, isHot || (c.Kind == CardKind.Tools && app.ToolsOpen), c.Kind); break;
            }
            V3Glass.CardRim(g, r, 12 * k, k);
            // While the mouse is on an edge that resizes, a bright bar marks it.
            if (index >= 0 && hotIndex == index && (hot == Zone.CardWidth || hot == Zone.RowHeight))
            {
                var bar = hot == Zone.CardWidth ? new RectangleF(r.Right - 1.5f * k, r.Y + r.Height * 0.25f, 3 * k, r.Height * 0.5f)
                                                : new RectangleF(r.X + r.Width * 0.25f, r.Bottom - 1.5f * k, r.Width * 0.5f, 3 * k);
                Gfx.FillRounded(g, bar, 1.5f * k, Color.White);
            }
        }

        void DrawButton(Graphics g, float k, int i)
        {
            var r = S(ButtonRect(i), k);
            bool isHot = hot == Zone.Button && hotIndex == i, down = pressing && downZone == Zone.Button && downIndex == i && isHot;
            bool lit = ButtonLit(i);
            switch (i)
            {
                case PlayerButton: V3Glass.Bead(g, r, k, true, isHot, down, lit); break;
                case FaceButton: V3Glass.Bead(g, r, k, V3Glass.FaceBead, V3Glass.FullGlyph, 0.5f, isHot, down, lit); break;
                case TodayButton: V3Glass.Bead(g, r, k, V3Glass.TodayBead, V3Glass.TodayGlyph, 0.52f, isHot, down, lit); break;
                default: V3Glass.Bead(g, r, k, false, isHot, down, lit); break;
            }
        }

        // The cards' own scale: their text and spacing follow the row's height.
        float CK { get { return cardFonts.K; } }
        static readonly Color Soft = Color.FromArgb(245, 255, 255, 255);
        static readonly Color Shadow = Color.FromArgb(200, 0, 0, 0);

        void DrawCpu(Graphics g, RectangleF r, bool isHot)
        {
            var d = app.Data;
            float c = CK;
            // Teal (or the chosen colour), turning amber when busy and red when flat out.
            var color = d.CpuNow >= 85 ? Color.FromArgb(222, 60, 60) : d.CpuNow >= 60 ? Color.FromArgb(225, 140, 20) : Fill(CardKind.Cpu, CpuCard);
            Gfx.SolidCard(g, r, 12 * K, K, color, isHot);
            var state = g.Save();
            using (var clip = Gfx.Rounded(r, 12 * K)) g.SetClip(clip);
            Area(g, new RectangleF(r.X, r.Y + r.Height * 0.55f, r.Width, r.Height * 0.45f), d.CpuHistory, 100, Color.White, c * 0.6f, 70);
            g.Restore(state);
            var f = cardFonts;
            float cx = r.X + r.Width / 2;
            string pct = d.Ready ? d.CpuNow.ToString("0") + "%" : "…";
            if (Compact) { CompactText(g, r, pct); return; }
            Gfx.Text(g, "CPU", f.SmallBold, Soft, cx, r.Y + 6 * c, StringAlignment.Center);
            Gfx.Glow(g, pct, "Segoe UI", FontStyle.Bold, FitPx(g, pct, r.Width - 10 * c, 28 * c), Color.White, Shadow, cx, r.Y + 21 * c, StringAlignment.Center, 1.2f);
        }

        // A filled line graph across r, newest sample at the right edge.
        static void Area(Graphics g, RectangleF r, IList<double> values, double max, Color color, float k, int fillAlpha)
        {
            if (values.Count < 2 || max <= 0) return;
            float top = r.Y + 4 * k, bottom = r.Bottom - 1, right = r.Right - 1;
            float step = (r.Width - 2) / (MonitorData.History - 1);
            var pts = new PointF[values.Count];
            for (int i = 0; i < pts.Length; i++)
                pts[i] = new PointF(right - (pts.Length - 1 - i) * step, bottom - (float)(Math.Max(0, Math.Min(1, values[i] / max)) * (bottom - top)));
            using (var path = new GraphicsPath())
            {
                path.AddLines(pts);
                path.AddLine(pts[pts.Length - 1].X, bottom, pts[0].X, bottom);
                path.CloseFigure();
                using (var fill = Gfx.Vertical(new RectangleF(r.X, top, r.Width, bottom - top), Color.FromArgb(fillAlpha, color), Color.FromArgb(fillAlpha / 8, color)))
                    g.FillPath(fill, path);
            }
            using (var pen = new Pen(Color.FromArgb(200, color), 1.6f * k) { LineJoin = LineJoin.Round }) g.DrawLines(pen, pts);
        }

        void DrawDate(Graphics g, RectangleF r, bool isHot)
        {
            Gfx.SolidCard(g, r, 12 * K, K, Fill(CardKind.Date, DateCard), isHot);
            var f = cardFonts;
            float c = CK, cx = r.X + r.Width / 2;
            var now = DateTime.Now;
            if (Compact) { CompactText(g, r, now.ToString("ddd", CultureInfo.CurrentCulture) + " " + now.Day.ToString(CultureInfo.CurrentCulture)); return; }
            var next = upcoming;
            // With an entry coming up: the date in a column on the left, the entry on the right.
            float col = DateColumn * K;
            bool split = next != null && r.Width >= col + 40 * c;
            if (split) cx = r.X + col / 2 + 2 * c;
            Gfx.Text(g, now.ToString("ddd", CultureInfo.CurrentCulture).ToUpperInvariant(), f.SmallBold, Soft, cx, r.Y + 6 * c, StringAlignment.Center);
            Gfx.Glow(g, now.Day.ToString(CultureInfo.CurrentCulture), "Segoe UI", FontStyle.Bold, 28 * c, Color.White, Shadow, cx, r.Y + 19 * c, StringAlignment.Center, 1.2f);
            Gfx.Text(g, now.ToString("MMM", CultureInfo.CurrentCulture).ToUpperInvariant(), f.SmallBold, Soft, cx, r.Bottom - 18 * c, StringAlignment.Center);
            if (!split) return;

            float lx = r.X + col + 4 * c;
            using (var pen = new Pen(Color.FromArgb(80, 255, 255, 255), 1f * K)) g.DrawLine(pen, lx, r.Y + 9 * c, lx, r.Bottom - 9 * c);
            float tx = lx + 7 * c, room = r.Right - 7 * c - tx;
            var day = next.When.Date;
            string when = day == now.Date ? "TODAY" : day == now.Date.AddDays(1) ? "TOMORROW"
                        : next.When.ToString("ddd d", CultureInfo.CurrentCulture).ToUpperInvariant();
            Gfx.TextFit(g, when, f.SmallBold, Soft, tx, r.Y + 6 * c, room);
            string text = next.Text.Replace("\r\n", " / ").Replace("\n", " / ").Trim();
            Gfx.TextFit(g, text.Length > 0 ? text : "Reminder", f.Bold, Color.White, tx, r.Y + r.Height / 2 - f.Bold.GetHeight(g) / 2, room);
            Gfx.TextFit(g, Fmt.Time(next.When), f.SmallBold, Color.FromArgb(255, 240, 190), tx, r.Bottom - 18 * c, room);
        }

        void DrawWeather(Graphics g, RectangleF r, bool isHot)
        {
            var d = app.Data;
            var w = d.Weather;
            Gfx.SolidCard(g, r, 12 * K, K, Fill(CardKind.Weather, WeatherCard), isHot);
            var f = cardFonts;
            float c = CK;
            if (w == null)
            {
                string msg = !app.Settings.HasWeatherPlace ? "Set your city in Settings" : d.WeatherError ?? "Getting the weather…";
                Gfx.TextFit(g, msg, f.Small, Soft, r.X + 9 * c, r.Y + r.Height / 2 - 8 * c, r.Width - 18 * c);
                return;
            }
            if (Compact)
            {
                // The icon (when there's room) and the temperature, centred together.
                string t = Fmt.Temp(w.Temp);
                float px = FitPx(g, t, r.Width * 0.6f, r.Height * 0.56f);
                float tw0 = Gfx.GlowWidth(g, t, "Segoe UI", FontStyle.Bold, px), isz = r.Height * 0.5f; // the icon's size (pixels, about its width)
                bool room = r.Width >= tw0 + isz + 22 * c;
                float x0 = r.X + (r.Width - tw0 - (room ? isz + 6 * c : 0)) / 2;
                if (room)
                {
                    Color gc0;
                    string glyph0 = WeatherService.Glyph(w.Code, w.IsDay, out gc0);
                    Gfx.Symbol(g, glyph0, x0 + isz / 2, r.Y + r.Height / 2, isz, gc0);
                    x0 += isz + 6 * c;
                }
                Gfx.Glow(g, t, "Segoe UI", FontStyle.Bold, px, Color.White, Shadow, x0, r.Y + (r.Height - px * 1.1f) / 2, StringAlignment.Near, 1.2f);
                if (w.Alerts.Count > 0 || w.RainSoon != null)
                    WeatherBadge(g, new RectangleF(r.Right - 17 * c, r.Y + 4 * c, 12 * c, 12 * c), w, 1f * K, 7.5f * c);
                return;
            }
            // The icon only when the card is wide enough; otherwise the temperature takes its place.
            bool icon = r.Width >= 118 * c;
            if (icon)
            {
                Color gc;
                string glyph = WeatherService.Glyph(w.Code, w.IsDay, out gc);
                Gfx.Symbol(g, glyph, r.X + 21 * c, r.Y + 27 * c, 21 * c, gc);
            }
            string temp = Fmt.Temp(w.Temp);
            float tx = r.X + (icon ? 39 : 9) * c;
            float tpx = FitPx(g, temp, r.Width * 0.5f, 28 * c);
            Gfx.Glow(g, temp, "Segoe UI", FontStyle.Bold, tpx, Color.White, Shadow, tx, r.Y + 8 * c, StringAlignment.Near, 1.2f);
            float tw = Gfx.GlowWidth(g, temp, "Segoe UI", FontStyle.Bold, tpx);
            float hx = tx + tw + 6 * c, hy = r.Y + 9 * c;
            if (hx + 30 * c < r.Right)
            {
                Gfx.Text(g, "H " + Fmt.Temp(w.High), f.SmallBold, Color.FromArgb(255, 222, 200), hx, hy);
                Gfx.Text(g, "L " + Fmt.Temp(w.Low), f.SmallBold, Color.FromArgb(200, 232, 255), hx, hy + 17 * c);
            }
            bool badged = w.Alerts.Count > 0 || w.RainSoon != null;
            string line = (app.Settings.WeatherName.Length > 0 ? app.Settings.WeatherName + " · " : "") + WeatherService.Describe(w.Code);
            Gfx.TextFit(g, line, f.Tiny, Soft, r.X + 9 * c, r.Bottom - 19 * c, r.Width - (badged ? 32 : 18) * c);

            // A warning, or rain on the way: a small badge in the corner.
            if (badged)
                WeatherBadge(g, new RectangleF(r.Right - 20 * c, r.Bottom - 19 * c, 14 * c, 14 * c), w, 1f * K, 8.5f * c);
        }

        // A weather warning (red, or amber for a watch or heads-up) or rain on the way (blue): a small
        // white-ringed badge, as the Mini face's weather card and the Full face's weather card show it.
        public static void WeatherBadge(Graphics g, RectangleF badge, WeatherNow w, float penWidth, float iconPx)
        {
            bool alert = w.Alerts.Count > 0;
            var bc = alert ? (w.Alerts[0].Level >= 2 ? Color.FromArgb(240, 50, 50) : Color.FromArgb(255, 160, 30)) : Color.FromArgb(20, 70, 160);
            using (var b = new SolidBrush(bc)) g.FillEllipse(b, badge);
            using (var pen = new Pen(Color.White, penWidth)) g.DrawEllipse(pen, badge);
            Gfx.Icon(g, alert ? "" : "" /* rain drops */, badge, Color.White, iconPx);
        }

        // The simple cards: a label, the reading large, a line under it and (where it fits) a thin bar.
        void DrawInfo(Graphics g, RectangleF r, bool isHot, CardKind kind)
        {
            var d = app.Data;
            string title = CardSetting.Title(kind).ToUpperInvariant(), big = "â€¦", sub = "";
            double share = -1;
            var color = Fill(kind, OwnColor(kind));
            switch (kind)
            {
                case CardKind.Tools: big = "Tools"; sub = "tap to open"; break;
                case CardKind.Memory:
                    if (!double.IsNaN(d.RamNow)) { big = d.RamNow.ToString("0") + "%"; sub = Fmt.Bytes(d.MemUsed) + " of " + Fmt.Bytes(d.MemTotal); share = d.RamNow / 100; }
                    if (d.RamNow >= 90) color = Color.FromArgb(222, 60, 60);
                    break;
                case CardKind.Disk:
                    var drive = d.Drives.OrderByDescending(x => x.Total > 0 ? x.Used / (double)x.Total : 0).FirstOrDefault();
                    if (drive != null && drive.Total > 0)
                    {
                        big = Fmt.Bytes(drive.Free); sub = "free on " + drive.Name; share = drive.Used / (double)drive.Total;
                        if (share >= 0.9) color = Color.FromArgb(222, 60, 60);
                    }
                    break;
                case CardKind.Battery:
                    if (!d.HasBattery) { big = "AC"; sub = "no battery"; break; }
                    big = Math.Round(d.Battery * 100) + "%"; share = d.Battery;
                    sub = d.Charging ? "charging" : d.OnAc ? "plugged in" : d.BatteryLeft > 0 ? (d.BatteryLeft / 3600) + "h " + (d.BatteryLeft / 60 % 60) + "m left" : "on battery";
                    if (!d.OnAc && d.Battery <= 0.2) color = Color.FromArgb(222, 60, 60);
                    break;
                case CardKind.Uptime:
                    var up = d.Uptime;
                    big = up.TotalDays >= 1 ? (int)up.TotalDays + "d " + up.Hours + "h" : up.Hours + "h " + up.Minutes + "m";
                    sub = "since " + (DateTime.Now - up).ToString("ddd HH:mm", CultureInfo.CurrentCulture);
                    break;
                case CardKind.Ping:
                    if (d.PingKnown) { big = d.PingMs >= 0 ? d.PingMs.ToString("0") + " ms" : "Offline"; sub = "to the internet"; if (d.PingMs < 0) color = Color.FromArgb(222, 60, 60); }
                    break;
                default:
                    var next = TimerService.Items.OrderBy(t => t.End).FirstOrDefault();
                    if (next == null) { big = "None"; sub = "tap to set one"; break; }
                    var left = next.End - DateTime.Now;
                    if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                    big = left.TotalHours >= 1 ? (int)left.TotalHours + ":" + left.Minutes.ToString("00") + ":" + left.Seconds.ToString("00") : (int)left.TotalMinutes + ":" + left.Seconds.ToString("00");
                    sub = next.Label;
                    break;
            }
            Gfx.SolidCard(g, r, 12 * K, K, color, isHot);
            if (Compact) { CompactText(g, r, big); return; }
            var f = cardFonts;
            float c = CK, cx = r.X + r.Width / 2;
            Gfx.Text(g, title, f.SmallBold, Soft, cx, r.Y + 6 * c, StringAlignment.Center);
            Gfx.Glow(g, big, "Segoe UI", FontStyle.Bold, FitPx(g, big, r.Width - 10 * c, 26 * c), Color.White, Shadow, cx, r.Y + 20 * c, StringAlignment.Center, 1.2f);
            if (sub.Length > 0) Gfx.TextFit(g, sub, f.Tiny, Soft, r.X + 7 * c, r.Bottom - 21 * c, r.Width - 14 * c);
            if (share >= 0)
            {
                var track = new RectangleF(r.X + 7 * c, r.Bottom - 5 * c, r.Width - 14 * c, 3 * c);
                Gfx.FillRounded(g, track, 1.5f * c, Color.FromArgb(70, 0, 0, 0));
                Gfx.FillRounded(g, new RectangleF(track.X, track.Y, (float)Math.Max(track.Height, track.Width * Math.Min(1, Math.Max(0, share))), track.Height), 1.5f * c, Color.White);
            }
        }

        void DrawNet(Graphics g, RectangleF r, bool isHot)
        {
            var d = app.Data;
            Gfx.SolidCard(g, r, 12 * K, K, Fill(CardKind.Net, NetCard), isHot);
            var f = cardFonts;
            float c = CK, x = r.X + 8 * c;
            if (!d.Net.Connected && d.Ready)
            {
                Gfx.TextFit(g, "Offline", f.Bold, Color.White, x, r.Y + r.Height / 2 - 9 * c, r.Width - 16 * c);
                return;
            }
            // Download above upload, both at the same size: a small arrow, the number as large as
            // both fit, and the unit in very small text on its right. Compact: the download alone.
            string dn, du, un, uu;
            Fmt.NetRateParts(d.Net.Down, out dn, out du);
            Fmt.NetRateParts(d.Net.Up, out un, out uu);
            if (Compact)
            {
                float cpx = RatePx(g, Fmt.Down, dn, du, r.Width - 12 * c, r.Height * 0.8f);
                DrawRate(g, r, r.Y, r.Height, Fmt.Down, dn, du, cpx);
                return;
            }
            float band = (r.Height - 6 * c) / 2, top = r.Y + 3 * c;
            float px = Math.Min(RatePx(g, Fmt.Down, dn, du, r.Width - 12 * c, band), RatePx(g, Fmt.Up, un, uu, r.Width - 12 * c, band));
            DrawRate(g, r, top, band, Fmt.Down, dn, du, px);
            using (var pen = new Pen(Color.FromArgb(80, 255, 255, 255), 1f)) g.DrawLine(pen, r.X + 8 * c, top + band, r.Right - 8 * c, top + band);
            DrawRate(g, r, top + band, band, Fmt.Up, un, uu, px);
        }

        // A compact card's reading: as large as fits, centred.
        void CompactText(Graphics g, RectangleF r, string s)
        {
            float px = FitPx(g, s, r.Width - 12 * CK, r.Height * 0.58f);
            Gfx.Glow(g, s, "Segoe UI", FontStyle.Bold, px, Color.White, Shadow, r.X + r.Width / 2, r.Y + (r.Height - px * 1.1f) / 2, StringAlignment.Center, 1.2f);
        }

        // The largest size at which an arrow, a number and its unit fit in width w and a band of height h.
        float RatePx(Graphics g, string arrow, string num, string unit, float w, float h)
        {
            var f = cardFonts;
            float aw = Gfx.Measure(g, arrow, f.SmallBold), uw = Gfx.Measure(g, unit, f.Tiny);
            return FitPx(g, num, w - aw - uw - 4 * CK, h * 0.8f);
        }

        // One speed, centred in the band from top, with the digits px pixels high.
        void DrawRate(Graphics g, RectangleF r, float top, float band, string arrow, string num, string unit, float px)
        {
            var f = cardFonts;
            float gap = 2 * CK, aw = Gfx.Measure(g, arrow, f.SmallBold), uw = Gfx.Measure(g, unit, f.Tiny);
            float nw = Gfx.GlowWidth(g, num, "Segoe UI", FontStyle.Bold, px);
            float nx = r.X + (r.Width - (aw + gap + nw + gap + uw)) / 2, ny = top + (band - px * 1.1f) / 2;
            float baseline = ny + px * 0.93f; // the bottom of the digits
            Gfx.Text(g, arrow, f.SmallBold, Soft, nx, baseline - f.SmallBold.GetHeight(g) * 0.95f);
            Gfx.Glow(g, num, "Segoe UI", FontStyle.Bold, px, Color.White, Shadow, nx + aw + gap, ny, StringAlignment.Near, 1.2f);
            Gfx.Text(g, unit, f.Tiny, Soft, nx + aw + gap + nw + gap, baseline - f.Tiny.GetHeight(g) * 0.95f);
        }

        // The largest bold text size (pixels) at which s fits in width w, at most maxPx.
        static float FitPx(Graphics g, string s, float w, float maxPx)
        {
            float px = Math.Max(6, maxPx);
            float width = Gfx.GlowWidth(g, s, "Segoe UI", FontStyle.Bold, px);
            if (width > w && width > 0) px = Math.Max(6, px * w / width * 0.97f);
            return px;
        }

        void DrawGrip(Graphics g, float k)
        {
            // Dots pressed into the silver bezel's corner, each with a light edge under it.
            var r = S(GripRect, k);
            bool lit = hot == Zone.Grip || resizing;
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

        // ---- mouse
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var u = new PointF(e.X / K, e.Y / K);
            if (draggingVolume) { SetVolumeAt(u); return; }
            if (resizing)
            {
                float dx = e.X + Left - resizeStart.X, dy = e.Y + Top - resizeStart.Y;
                float grow = (dx / BaseW + dy / BaseH) / 2 / app.Scale; // in widget sizes, from both directions
                app.Resize(resizeFrom + grow);
                return;
            }
            if (downZone == Zone.CardWidth && pressing)
            {
                var c = Cards[downIndex];
                c.Width = Math.Max(CardSetting.MinWidth(c.Kind), Math.Min(CardSetting.MaxWidth, sizeFrom + (u.X - sizeStart) / TS));
                Render();
                return;
            }
            if (downZone == Zone.RowHeight && pressing)
            {
                app.Settings.RowHeight = Math.Max(Settings.MinRowHeight, Math.Min(Settings.MaxRowHeight, sizeFrom + (u.Y - sizeStart) / TS));
                Render();
                return;
            }
            if (dragCard != null) { MoveCard(u.X); return; }
            bool moved = Math.Abs(e.X - downAt.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - downAt.Y) > SystemInformation.DragSize.Height;
            if (pressing && e.Button == MouseButtons.Left && moved)
            {
                if (downZone == Zone.Card && !Bare)
                {
                    // Pick the card up.
                    var r = CardRects()[downIndex];
                    dragCard = r.Key;
                    dragGrab = downAt.X / K - r.Value.X;
                    pressing = false;
                    app.CloseDrawers();
                    MoveCard(u.X);
                    return;
                }
                if (downZone == Zone.None || downZone == Zone.Header || downZone == Zone.Title || downZone == Zone.Strip || (Bare && downZone == Zone.Card))
                {
                    pressing = false;
                    DragWindow(); // returns when the mouse is released
                    app.EndMove();
                    return;
                }
            }
            int index;
            var z = HitTest(e.Location, out index);
            if (z != hot || index != hotIndex)
            {
                hot = z;
                hotIndex = index;
                Cursor = CursorFor(z);
                Render();
            }
        }

        // The dragged card follows the mouse; once its middle passes a neighbour's middle they swap.
        void MoveCard(float x)
        {
            dragX = x;
            var all = app.Settings.Cards;
            var shown = Cards;
            float mid = x - dragGrab + (WidthOf(dragCard) + Stretch) / 2;
            int at = shown.IndexOf(dragCard);
            var rects = CardRects();
            int target = at;
            for (int i = 0; i < rects.Count; i++)
            {
                if (rects[i].Key == dragCard) continue;
                float m = rects[i].Value.X + rects[i].Value.Width / 2;
                if (i < at && mid < m) { target = i; break; }
                if (i > at && mid > m) target = i;
            }
            if (target != at)
            {
                var other = shown[target];
                all.Remove(dragCard);
                int to = all.IndexOf(other);
                all.Insert(target > at ? to + 1 : to, dragCard);
            }
            Render();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot == Zone.None || resizing || draggingVolume || dragCard != null || pressing) return;
            hot = Zone.None;
            hotIndex = -1;
            Render();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                // Over a card, the menu also offers that card's colour.
                int at;
                var zone = HitTest(e.Location, out at);
                bool onCard = (zone == Zone.Card || zone == Zone.CardWidth) && at >= 0 && at < Cards.Count;
                app.ShowMenu(onCard ? Cards[at].Kind : (CardKind?)null);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            downZone = HitTest(e.Location, out downIndex);
            downAt = e.Location;
            var u = new PointF(e.X / K, e.Y / K);
            if (downZone == Zone.Grip)
            {
                resizing = true;
                Capture = true;
                resizeFrom = app.Settings.Size;
                resizeStart = new Point(e.X + Left, e.Y + Top);
                app.CloseDrawers();
                return;
            }
            if (downZone == Zone.Volume)
            {
                draggingVolume = true;
                Capture = true;
                SetVolumeAt(u);
                return;
            }
            if (downZone == Zone.CardWidth) { sizeFrom = Cards[downIndex].Width; sizeStart = u.X; Capture = true; app.CloseDrawers(); }
            if (downZone == Zone.RowHeight) { sizeFrom = app.Settings.RowHeight; sizeStart = u.Y; Capture = true; app.CloseDrawers(); }
            pressing = true;
            if (downZone == Zone.Button || downZone == Zone.Speaker || downZone == Zone.StripButton || downZone == Zone.CastStop || downZone == Zone.DlOpen) Render();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (draggingVolume) { draggingVolume = false; Capture = false; Render(); return; }
            if (resizing) { resizing = false; Capture = false; app.EndResize(); return; }
            if (dragCard != null)
            {
                dragCard = null;
                Capture = false;
                app.EndLayout();
                return;
            }
            if (pressing && (downZone == Zone.CardWidth || downZone == Zone.RowHeight))
            {
                pressing = false;
                Capture = false;
                app.EndLayout();
                return;
            }
            if (!pressing) return;
            pressing = false;
            int index;
            var z = HitTest(e.Location, out index);
            if (z != downZone || index != downIndex) { Render(); return; }
            switch (z)
            {
                case Zone.Button:
                    Render();
                    var b = ButtonRect(index);
                    var at = RectangleToScreen(Rectangle.Round(new RectangleF(b.X * K, b.Y * K, b.Width * K, b.Height * K)));
                    switch (index)
                    {
                        case PlayerButton: app.TogglePlayer(); break;
                        case FaceButton: app.SetLayout(FaceLayout.Full); break;
                        case TodayButton: app.ToggleToday(); break;
                        default: app.ShowPowerMenu(at); break;
                    }
                    break;
                case Zone.PillStop:
                    PowerTimer.Cancel();
                    break;
                case Zone.PowerPill:
                    Render();
                    var pr = PillRect;
                    var pb = ButtonRect(PowerButton);
                    var pbAt = RectangleToScreen(Rectangle.Round(new RectangleF(pb.X * K, pb.Y * K, pb.Width * K, pb.Height * K)));
                    PowerTimer.ShowMenu(this, new Point((int)(pr.X * K), (int)(pr.Bottom * K) + 2), () => app.ShowPowerMenu(pbAt));
                    break;
                case Zone.StripButton:
                    if (index == StripPrev) app.Player.Prev();
                    else if (index == StripNext) app.Player.Next();
                    else app.OpenPlayerLibrary();
                    break;
                case Zone.Card:
                    var kind = Cards[index].Kind;
                    if (kind == CardKind.Date) app.ToggleCalendar();
                    else if (kind == CardKind.Weather) app.ToggleWeather();
                    else if (kind == CardKind.Cpu || kind == CardKind.Memory || kind == CardKind.Disk || kind == CardKind.Battery || kind == CardKind.Uptime) app.ToggleSystem();
                    else if (kind == CardKind.Tools) app.ToggleTools();
                    else if (kind == CardKind.Timer) TimersWindow.ShowWindow();
                    else app.ToggleNetwork(); // Network and Ping
                    break;
                case Zone.Title: app.TogglePlayer(); break; // the track opens the player
                case Zone.Play: app.Player.Toggle(); break;
                case Zone.Speaker: app.ToggleMute(); break;
                case Zone.CastStop: app.StopCasting(); break;
                case Zone.DlOpen: app.OpenManager(ManagerTab.Downloads); break;
            }
        }

        // Losing the mouse to another window mid-drag ends a volume drag.
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (draggingVolume && !Capture) { draggingVolume = false; Render(); }
        }

        // After the header changes under a still mouse (a new track, a shorter title), works out
        // again what the mouse is over, so the track is not left lit (or unlit) wrongly.
        public override void RecheckHover()
        {
            if (!Visible || resizing || draggingVolume || dragCard != null || pressing) return;
            var pt = PointToClient(Cursor.Position);
            if (!ClientRectangle.Contains(pt)) return;
            int index;
            var z = HitTest(pt, out index);
            if (z == hot && index == hotIndex) return;
            hot = z;
            hotIndex = index;
            Cursor = CursorFor(z);
            Render();
        }

        static Cursor CursorFor(Zone z)
        {
            return z == Zone.Grip ? Cursors.SizeNWSE : z == Zone.CardWidth ? Cursors.SizeWE : z == Zone.RowHeight ? Cursors.SizeNS
                 : z == Zone.None || z == Zone.Header || z == Zone.Strip ? Cursors.SizeAll : Cursors.Hand;
        }

        void SetVolumeAt(PointF u)
        {
            var bar = BarRect;
            app.SetVolume((u.X - bar.X) / bar.Width);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (fonts != null) fonts.Dispose();
                if (cardFonts != null) cardFonts.Dispose();
                if (meterUnder != null) meterUnder.Dispose();
                if (frameCache != null) frameCache.Dispose();
                foreach (var p in parts.Values) if (p.Bmp != null) p.Bmp.Dispose();
                meter.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
