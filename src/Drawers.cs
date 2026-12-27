using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace PCManager
{
    // A panel that slides out beside the main widget, on whichever side has more room, and stays
    // there until clicked away. It's drawn once (and again only when what it shows changes); the
    // slide just moves and fades the same picture.
    abstract class Drawer : LayeredWindow
    {
        protected FontSet fonts;
        protected float K = 1;
        protected Size size;
        Point final;
        bool fromRight = true;
        int frame;
        bool closing; // sliding back in
        readonly Timer anim = new Timer { Interval = 15 };
        const int Frames = 16;
        protected int hotPart = -1; // what the mouse is over, as each drawer numbers its parts
        protected const int CloseButton = 9000;

        // Drawers that move (the weather's sky) redraw about 25 times a second while open, and only then.
        readonly Timer live = new Timer { Interval = 40 };
        protected virtual bool Animated { get { return false; } }
        protected virtual void Opened() { }
        // Just before it's measured and placed (e.g. to fetch what decides its height).
        protected virtual void Opening() { }
        // Starts the smooth redraw (it runs while Animated says so), e.g. for a tile flipping over.
        protected void StartLive() { if (Visible && !live.Enabled) live.Start(); }
        // Which side of the widget it came out on.
        protected bool OnLeft { get { return !fromRight; } }

        protected Drawer(MonitorApp app) : base(app)
        {
            anim.Tick += delegate { Step(); };
            live.Tick += delegate
            {
                if (!Visible || !Animated) { live.Stop(); return; }
                Repaint();
                if (anim.Enabled) ShowFrame(frame); else Push(size, final);
            };
        }

        protected abstract SizeF BaseSize { get; }
        protected abstract void Draw(Graphics g, float k);
        protected abstract int PartAt(PointF u);  // u in units; -1 for none
        protected abstract void ClickPart(int part, PointF u);
        protected virtual void Wheel(int notches, PointF u) { }
        // The widget card it comes from: its colour (when one was chosen) colours this pop-out too,
        // and right-clicking here offers to change it.
        protected virtual CardKind? Card { get { return null; } }
        protected Color Fill { get { return Card.HasValue ? app.Settings.CardColor(Card.Value) : Color.Empty; } }

        // The panel's tint: the card's chosen colour, else the card's own (a faint wash on the light glass).
        protected Color Tint { get { return !Card.HasValue ? Color.Empty : Fill.IsEmpty ? MainWidget.OwnColor(Card.Value) : Fill; } }

        // ---- tiles: solid glossy squares like the widget's cards, a small label on top and the
        // reading large below. These colours are deep enough for white text.
        protected static readonly Color TTeal = Color.FromArgb(0, 140, 122), TBlue = Color.FromArgb(44, 98, 214), TViolet = Color.FromArgb(124, 72, 214),
            TPink = Color.FromArgb(204, 52, 132), TOrange = Color.FromArgb(214, 104, 26), TRed = Color.FromArgb(206, 58, 64),
            TGreen = Color.FromArgb(36, 146, 82), TCyan = Color.FromArgb(0, 128, 180), TGold = Color.FromArgb(184, 124, 8);

        protected void Tile(Graphics g, float k, RectangleF u, Color c, bool hot = false)
        {
            Gfx.SolidCard(g, S(u, k), 12 * k, k, c, hot);
        }

        protected void TileLabel(Graphics g, float k, RectangleF u, string text)
        {
            Gfx.TextFit(g, text.ToUpper(CultureInfo.CurrentCulture), fonts.Tiny, Color.FromArgb(230, 255, 255, 255), (u.X + 10) * k, (u.Y + 7) * k, (u.Width - 20) * k);
        }

        // Semibold text of px pixels, made once per size.
        readonly Dictionary<int, Font> sized = new Dictionary<int, Font>();
        protected Font Sized(float px)
        {
            int key = Math.Max(4, (int)Math.Round(px * 4));
            Font f;
            if (!sized.TryGetValue(key, out f)) sized[key] = f = new Font("Segoe UI Semibold", key / 4f, FontStyle.Regular, GraphicsUnit.Pixel);
            return f;
        }

        // A reading as large as fits in width (px down to minPx, in pixels), with a soft shadow; returns its width.
        protected float Big(Graphics g, string s, float px, float minPx, Color c, float x, float y, float width, StringAlignment align = StringAlignment.Near)
        {
            var f = Sized(px);
            float w = Gfx.Measure(g, s, f);
            if (w > width && px > minPx) { f = Sized(Math.Max(minPx, px * width / w)); w = Gfx.Measure(g, s, f); }
            Gfx.Text(g, s, f, Color.FromArgb(c.A / 3, 0, 0, 0), x, y + Math.Max(1, f.Size / 16), align);
            Gfx.Text(g, s, f, c, x, y, align);
            return w;
        }

        // A white bar along a tile's bottom: share 0..1 filled.
        protected void TileBar(Graphics g, float k, RectangleF u, double share)
        {
            var track = S(new RectangleF(u.X + 10, u.Bottom - 14, u.Width - 20, 6), k);
            using (var p = Gfx.Rounded(track, track.Height / 2))
            using (var b = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillPath(b, p);
            var fill = new RectangleF(track.X, track.Y, (float)Math.Max(track.Height, track.Width * Math.Min(1, Math.Max(0, share))), track.Height);
            using (var p = Gfx.Rounded(fill, fill.Height / 2))
            using (var b = new SolidBrush(Color.FromArgb(240, 255, 255, 255))) g.FillPath(b, p);
        }

        // ---- history graphs: inside a tile, on a darker strip, oldest on the left, newest at the right
        // edge; a as a filled area, b (if any) as a line; gaps where there was no reading.
        protected void Graph(Graphics g, float k, RectangleF u, IList<float> a, Color ca, IList<float> b, Color cb, double max, int capacity)
        {
            var r = S(u, k);
            using (var p = Gfx.Rounded(r, 7 * k))
            using (var bg = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillPath(bg, p);
            if (max <= 0) return;
            var inner = new RectangleF(r.X + 3 * k, r.Y + 4 * k, r.Width - 6 * k, r.Height - 6 * k);
            if (a != null) Plot(g, k, inner, a, ca, max, capacity, true);
            if (b != null) Plot(g, k, inner, b, cb, max, capacity, false);
            if ((a == null || a.Count < 2) && (b == null || b.Count < 2))
                Gfx.Text(g, "Collecting…", fonts.Tiny, Color.FromArgb(210, 255, 255, 255), r.X + r.Width / 2, r.Y + (r.Height - fonts.Tiny.GetHeight(g)) / 2, StringAlignment.Center);
        }

        static void Plot(Graphics g, float k, RectangleF r, IList<float> v, Color c, double max, int capacity, bool fill)
        {
            float step = r.Width / Math.Max(1, capacity - 1);
            var run = new List<PointF>();
            for (int i = 0; i <= v.Count; i++)
            {
                bool gap = i == v.Count || float.IsNaN(v[i]);
                if (!gap)
                {
                    float x = r.Right - (v.Count - 1 - i) * step;
                    float y = r.Bottom - (float)(Math.Max(0, Math.Min(1, v[i] / max)) * r.Height);
                    run.Add(new PointF(x, y));
                    continue;
                }
                if (run.Count >= 2)
                {
                    var pts = run.ToArray();
                    if (fill)
                        using (var path = new GraphicsPath())
                        {
                            path.AddLines(pts);
                            path.AddLine(pts[pts.Length - 1].X, r.Bottom, pts[0].X, r.Bottom);
                            path.CloseFigure();
                            using (var b = Gfx.Vertical(r, Color.FromArgb(150, c), Color.FromArgb(30, c))) g.FillPath(b, path);
                        }
                    using (var pen = new Pen(c, 2.6f * k) { LineJoin = LineJoin.Round }) g.DrawLines(pen, pts);
                }
                run.Clear();
            }
        }

        // The 1 min / 1 hour / 1 day buttons at a tile's top right (parts RangePart + 0..2).
        protected const int RangePart = 50;
        protected static RectangleF RangeRect(RectangleF tile, int i)
        {
            const float w = 44, h = 18, gap = 4;
            return new RectangleF(tile.Right - 8 - (3 - i) * w - (2 - i) * gap, tile.Y + 6, w, h);
        }

        protected int RangeAt(RectangleF tile, PointF u)
        {
            for (int i = 0; i < 3; i++) if (RangeRect(tile, i).Contains(u)) return RangePart + i;
            return -1;
        }

        protected void DrawRange(Graphics g, float k, RectangleF tile, Color c)
        {
            for (int i = 0; i < 3; i++)
            {
                var r = S(RangeRect(tile, i), k);
                bool on = app.Settings.HistoryRange == i, hot = hotPart == RangePart + i;
                using (var p = Gfx.Rounded(r, r.Height / 2))
                using (var b = new SolidBrush(on ? Color.White : Color.FromArgb(hot ? 90 : 55, 0, 0, 0))) g.FillPath(b, p);
                Gfx.Text(g, Series.Names[i], fonts.Tiny, on ? Gfx.Mix(c, Color.Black, 0.25f) : Color.White, r.X + r.Width / 2, r.Y + (r.Height - fonts.Tiny.GetHeight(g)) / 2, StringAlignment.Center);
            }
        }

        // A rounded pill button (Task Manager, Reset).
        protected void PillButton(Graphics g, float k, RectangleF u, string text, Color c, bool hot)
        {
            var r = S(u, k);
            Gfx.SolidCard(g, r, r.Height / 2, k, hot ? Gfx.Lighten(c, 0.12f) : c, hot);
            Gfx.Text(g, text, fonts.SmallBold, Color.White, r.X + r.Width / 2, r.Y + (r.Height - fonts.SmallBold.GetHeight(g)) / 2, StringAlignment.Center);
        }


        public bool IsOpen { get { return Visible && !closing; } }

        protected RectangleF CloseRect { get { return new RectangleF(BaseSize.Width - 32, 10, 22, 22); } }

        // Where it opens, by the face that shows (app.Face). Beside the Mini face's card row: above
        // it; beside it only when there's no room above (the widget docked at the top of the
        // screen), on the left if that fits, else on the right. Beside the tall Full face: always
        // on its left or right (the left when it fits, as the column usually sits at the right
        // edge), level with the section that was clicked (app.AnchorOffset) and kept on screen.
        enum Side { Above, Left, Right }
        Side side = Side.Above;

        // Sizes it (the pop-out size from Settings, smaller if the screen hasn't room) and finds its place.
        void Measure()
        {
            var face = app.Face;
            var main = face.Bounds;
            var wa = Screen.FromRectangle(main).WorkingArea;
            float k = app.PopupK, gap = 8 * app.Scale;
            var bs = BaseSize;
            float spaceAbove = main.Top - wa.Top - gap, spaceRight = wa.Right - main.Right - gap, spaceLeft = main.Left - wa.Left - gap;
            k = Math.Min(k, Math.Min((wa.Height - 2 * gap) / bs.Height, (wa.Width - 2 * gap) / bs.Width));
            if (face.Tall)
            {
                side = spaceLeft >= bs.Width * k * 0.85f || spaceLeft >= spaceRight ? Side.Left : Side.Right;
                float room = side == Side.Left ? spaceLeft : spaceRight;
                if (bs.Width * k > room) k = Math.Max(room / bs.Width, app.PopupK * 0.7f);
                fromRight = side == Side.Right;
                K = Math.Max(0.5f, k);
                size = new Size((int)Math.Ceiling(bs.Width * K), (int)Math.Ceiling(bs.Height * K));
                int tx = side == Side.Right ? main.Right + (int)gap : main.Left - (int)gap - size.Width;
                int ty = main.Top + Math.Max(0, app.AnchorOffset);
                tx = Math.Max(wa.Left, Math.Min(tx, wa.Right - size.Width));
                ty = Math.Max(wa.Top, Math.Min(ty, wa.Bottom - size.Height));
                final = new Point(tx, ty);
                return;
            }
            if (spaceAbove >= bs.Height * k * 0.85f)
            {
                side = Side.Above;
                k = Math.Min(k, spaceAbove / bs.Height);
            }
            else
            {
                side = spaceLeft >= bs.Width * k * 0.85f || spaceLeft >= spaceRight ? Side.Left : Side.Right;
                float room = side == Side.Left ? spaceLeft : spaceRight;
                if (bs.Width * k > room) k = Math.Max(room / bs.Width, app.PopupK * 0.7f);
            }
            fromRight = side == Side.Right;
            K = Math.Max(0.5f, k);
            size = new Size((int)Math.Ceiling(bs.Width * K), (int)Math.Ceiling(bs.Height * K));
            int x, y;
            if (side == Side.Above)
            {
                x = main.Right - size.Width; // lined up with the widget's right edge
                y = main.Top - (int)gap - size.Height;
            }
            else
            {
                x = side == Side.Right ? main.Right + (int)gap : main.Left - (int)gap - size.Width;
                y = main.Top;
            }
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - size.Width));
            y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - size.Height));
            final = new Point(x, y);
        }
        public void Open()
        {
            closing = false;
            Opening();
            Measure();
            Opened();
            Repaint();
            frame = 0;
            TopMost = app.Settings.TopMost;
            if (!Visible) Show();
            ShowFrame(0);
            anim.Start();
            if (Animated) live.Start();
        }

        // Slides back in behind the widget, then hides.
        public void CloseDrawer()
        {
            hotPart = -1;
            if (!Visible || closing) return;
            closing = true;
            anim.Start();
        }

        // Gone at once, without sliding in (the whole monitor is being hidden).
        public void HideNow()
        {
            hotPart = -1;
            anim.Stop();
            live.Stop();
            closing = false;
            frame = 0;
            if (Visible) Hide();
        }

        // Follows the widget when it moves or changes size; redrawn only when its size changed or
        // what it shows did (repaint).
        public void Follow(bool repaint = false)
        {
            if (!Visible || closing) return;
            var old = size;
            float oldK = K;
            Measure();
            if (repaint || size != old || Math.Abs(K - oldK) > 0.0001f) Repaint();
            anim.Stop();
            frame = Frames;
            Push(size, final);
        }

        // A drawer sliding out from behind the widget: its edge stays at the widget while more of it
        // shows, leading edge first (the top when above, the far side when beside), fading in.
        void ShowFrame(int f)
        {
            float t = f / (float)Frames;
            t = 1 - (1 - t) * (1 - t) * (1 - t); // ease out
            int alpha = (int)(app.Settings.OpacityPercent * 255 / 100 * Math.Min(1f, t * 1.8f));
            if (side == Side.Above)
            {
                int h = Math.Max(1, (int)Math.Round(size.Height * t));
                Push(new Size(size.Width, h), new Point(final.X, final.Y + size.Height - h), alpha);
            }
            else
            {
                int w = Math.Max(1, (int)Math.Round(size.Width * t));
                if (side == Side.Left) Push(new Size(w, size.Height), new Point(final.X + size.Width - w, final.Y), alpha);
                else Push(new Size(w, size.Height), final, alpha, new Point(size.Width - w, 0));
            }
        }

        void Step()
        {
            if (closing)
            {
                frame -= 2; // closes a little quicker than it opens
                if (frame <= 0)
                {
                    anim.Stop();
                    live.Stop();
                    closing = false;
                    Hide();
                    return;
                }
                ShowFrame(frame);
                return;
            }
            frame++;
            if (frame >= Frames) { anim.Stop(); frame = Frames; Push(size, final); return; }
            ShowFrame(frame);
        }

        // Draws it again where it is (what it shows changed).
        public override void Render()
        {
            if (!Visible) return;
            Repaint();
            if (!anim.Enabled) Push(size, final);
        }

        void Repaint()
        {
            if (fonts == null || Math.Abs(fonts.K - K) > 0.0001f)
            {
                if (fonts != null) fonts.Dispose();
                fonts = new FontSet(K);
                foreach (var f in sized.Values) f.Dispose();
                sized.Clear();
            }
            var bmp = Surface(size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                Gfx.Prepare(g);
                Draw(g, K);
            }
        }

        // For --snapshot: drawn at the widget's size without showing it.
        public Bitmap DrawForSnapshot(float k)
        {
            K = k;
            var bs = BaseSize;
            size = new Size((int)Math.Ceiling(bs.Width * K), (int)Math.Ceiling(bs.Height * K));
            Repaint();
            return Snapshot();
        }

        protected void DrawClose(Graphics g, float k)
        {
            var r = S(CloseRect, k);
            bool hot = hotPart == CloseButton;
            using (var b = new SolidBrush(Gfx.A(hot ? 40 : 16, Gfx.Ink))) g.FillEllipse(b, r);
            Gfx.Icon(g, "", r, hot ? Gfx.Ink : Gfx.InkSoft, 9 * k);
        }

        protected static RectangleF S(RectangleF r, float k) { return new RectangleF(r.X * k, r.Y * k, r.Width * k, r.Height * k); }

        protected PointF U(Point p) { return new PointF(p.X / K, p.Y / K); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (anim.Enabled) return; // still sliding
            var u = U(e.Location);
            int part = CloseRect.Contains(u) ? CloseButton : PartAt(u);
            if (part == hotPart) return;
            hotPart = part;
            Cursor = part >= 0 ? Cursors.Hand : Cursors.Default;
            Render();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hotPart == -1) return;
            hotPart = -1;
            Render();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (anim.Enabled) return;
            if (e.Button == MouseButtons.Right) { app.ShowMenu(Card); return; }
            if (e.Button != MouseButtons.Left) return;
            var u = U(e.Location);
            if (CloseRect.Contains(u)) { app.CloseDrawers(); return; }
            int part = PartAt(u);
            if (part >= 0) ClickPart(part, u);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Wheel(e.Delta > 0 ? 1 : -1, U(e.Location));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                anim.Dispose();
                live.Dispose();
                if (fonts != null) fonts.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ------------------------------------------------------- calendar drawer --
    // Just the month: today in a coral circle, weekends tinted, holidays violet, a dot for each kind
    // of entry. Clicking a day that has entries opens the Calendar window on it (its agenda, and
    // adding, changing or deleting entries); an empty day is just picked, and + Add opens the window
    // there. The next reminder shows along the bottom.
    class CalendarDrawer : Drawer
    {
        const float MX = 18, MW = 294, PaperTop = 48, GridTop = 84, CellH = 36;
        const float W = MX + MW + 18, H = GridTop + 6 * CellH + 6 + 71 + 20 + 24 + 16;
        DateTime month = First(DateTime.Today), selected = DateTime.Today;

        // Parts: 0..41 the day cells, then these.
        const int PrevPart = 100, NextPart = 101, TodayPart = 102, AddPart = 103, TimerPart = 110; // TimerPart + 0..5

        // The timers row under the next reminder: quick timers, Pomodoro, and the Timers window.
        static readonly string[] TimerNames = { "5m", "10m", "25m", "45m", "Pomodoro", "All…" };
        static readonly int[] TimerMinutes = { 5, 10, 25, 45 };
        static readonly float[] TimerWidths = { 38, 38, 38, 38, 68, 44 };
        static readonly Color TimerGold = Color.FromArgb(240, 184, 60);

        static readonly Color Coral = MainWidget.DateColor, Pink = MainWidget.EdgeC, Violet = MainWidget.EdgeB;
        // The month is on a faint glass card: light dates, Sundays red, Saturdays blue. Past days
        // fade toward the glass (Back).
        static readonly Color Ink = Color.FromArgb(232, 236, 246), Red = Color.FromArgb(255, 96, 112), SatBlue = Color.FromArgb(110, 168, 255),
            Faint = Color.FromArgb(92, 102, 128), Past = Color.FromArgb(150, 160, 184), Back = Color.FromArgb(22, 24, 42);

        public CalendarDrawer(MonitorApp app) : base(app) { }

        protected override CardKind? Card { get { return CardKind.Date; } }

        protected override SizeF BaseSize { get { return new SizeF(W, H); } }

        static DateTime First(DateTime d) { return new DateTime(d.Year, d.Month, 1); }
        static DayOfWeek FirstDay { get { return CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek; } }
        DateTime GridStart { get { return month.AddDays(-(((int)month.DayOfWeek - (int)FirstDay + 7) % 7)); } }

        public void ShowDay(DateTime day)
        {
            selected = day.Date;
            month = First(selected);
        }

        static RectangleF Cell(int i)
        {
            float w = MW / 7;
            return new RectangleF(MX + i % 7 * w, GridTop + i / 7 * CellH, w, CellH);
        }

        // The arrows sit either side of the month's name, clear of the close button.
        static readonly RectangleF PrevRect = new RectangleF(MX, 12, 26, 26), NextRect = new RectangleF(MX + MW - 58, 12, 26, 26);
        static readonly RectangleF Paper = new RectangleF(MX - 8, PaperTop, MW + 16, GridTop + 6 * CellH + 6 - PaperTop);
        static readonly RectangleF TodayRect = new RectangleF(MX, Paper.Bottom + 12, 64, 24);
        static readonly RectangleF AddRect = new RectangleF(MX + 72, Paper.Bottom + 12, 70, 24);
        static readonly float TimerTop = Paper.Bottom + 71;
        static RectangleF TimerRect(int i)
        {
            float x = MX;
            for (int j = 0; j < i; j++) x += TimerWidths[j] + 5;
            return new RectangleF(x, TimerTop + 20, TimerWidths[i], 24);
        }

        protected override int PartAt(PointF u)
        {
            if (PrevRect.Contains(u)) return PrevPart;
            if (NextRect.Contains(u)) return NextPart;
            if (TodayRect.Contains(u)) return TodayPart;
            if (AddRect.Contains(u)) return AddPart;
            for (int i = 0; i < TimerNames.Length; i++) if (TimerRect(i).Contains(u)) return TimerPart + i;
            for (int i = 0; i < 42; i++) if (Cell(i).Contains(u)) return i;
            return -1;
        }

        protected override void ClickPart(int part, PointF u)
        {
            if (part == PrevPart || part == NextPart) month = month.AddMonths(part == PrevPart ? -1 : 1);
            else if (part == TodayPart) ShowDay(DateTime.Today);
            else if (part == AddPart) { app.OpenCalendar(selected, null, true); return; }
            else if (part >= TimerPart && part < TimerPart + TimerNames.Length)
            {
                int i = part - TimerPart;
                if (i < TimerMinutes.Length) TimerService.AddMinutes(TimerMinutes[i] + " minute timer", TimerMinutes[i]);
                else if (TimerNames[i] == "Pomodoro") TimerService.StartPomodoro();
                else { app.CloseDrawers(); TimersWindow.ShowWindow(); return; }
            }
            else if (part >= 0 && part < 42)
            {
                selected = GridStart.AddDays(part);
                if (selected.Month != month.Month) month = First(selected);
                Render();
                // A day with something on it opens the Calendar window there.
                if (app.Calendar.On(selected).Count > 0) app.OpenCalendar(selected, null, false);
                return;
            }
            Render();
        }

        protected override void Wheel(int notches, PointF u)
        {
            month = month.AddMonths(-notches);
            Render();
        }

        protected override void Draw(Graphics g, float k)
        {
            var f = fonts;
            Gfx.GlassPanel(g, new RectangleF(0.5f * k, 0.5f * k, W * k - k, H * k - k), 18 * k, k, Coral, Pink, Violet, Tint);
            DrawClose(g, k);
            var cal = app.Calendar;
            var today = DateTime.Today;

            // Month title between the arrows.
            string title = month.ToString("MMMM", CultureInfo.CurrentCulture), year = month.ToString(" yyyy", CultureInfo.CurrentCulture);
            float tw = Gfx.Measure(g, title, f.Title) + Gfx.Measure(g, year, f.Title);
            float tx = (PrevRect.Right + NextRect.X) / 2 * k - tw / 2, ty = (PrevRect.Y + 13) * k - f.Title.GetHeight(g) / 2;
            tx += Gfx.Text(g, title, f.Title, Coral, tx, ty);
            Gfx.Text(g, year, f.Title, Gfx.Ink, tx, ty);
            foreach (var part in new[] { PrevPart, NextPart })
            {
                var r = S(part == PrevPart ? PrevRect : NextRect, k);
                if (hotPart == part) using (var b = new SolidBrush(Gfx.A(22, Gfx.Ink))) g.FillEllipse(b, r);
                Gfx.Icon(g, part == PrevPart ? "" : "", r, hotPart == part ? Gfx.Ink : Gfx.InkSoft, 11 * k);
            }

            // The glass card the month sits on.
            Gfx.PaperCard(g, S(Paper, k), 12 * k, k, Coral, false);
            var oldHint = g.TextRenderingHint;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit; // crisp dates

            // Weekday initials.
            var names = CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedDayNames;
            for (int i = 0; i < 7; i++)
            {
                var dow = (DayOfWeek)(((int)FirstDay + i) % 7);
                var c = Cell(i);
                string n = names[(int)dow];
                n = n.Substring(0, Math.Min(2, n.Length)).ToUpper(CultureInfo.CurrentCulture);
                var col = dow == DayOfWeek.Saturday ? SatBlue : dow == DayOfWeek.Sunday ? Red : Past;
                Gfx.Text(g, n, f.SmallBold, col, (c.X + c.Width / 2) * k, (GridTop - 26) * k, StringAlignment.Center);
            }
            using (var pen = new Pen(Color.FromArgb(46, 255, 255, 255), 1f * k)) g.DrawLine(pen, MX * k, (GridTop - 5) * k, (MX + MW) * k, (GridTop - 5) * k);

            // Days.
            var start = GridStart;
            for (int i = 0; i < 42; i++)
            {
                var d = start.AddDays(i);
                var c = S(Cell(i), k);
                bool inMonth = d.Month == month.Month;
                float r = Math.Min(c.Width, c.Height) / 2 - 1.5f * k;
                var center = new PointF(c.X + c.Width / 2, c.Y + c.Height / 2 - 1 * k);
                var circle = Gfx.Circle(center, r);
                bool isToday = d == today, isSel = d == selected;
                if (isToday)
                    using (var b = new LinearGradientBrush(RectangleF.Inflate(circle, 0, 1), Gfx.Lighten(Red, 0.2f), Red, 90f)) g.FillEllipse(b, circle);
                else if (hotPart == i) using (var b = new SolidBrush(Color.FromArgb(30, 255, 255, 255))) g.FillEllipse(b, circle);
                if (isSel && !isToday) using (var pen = new Pen(Red, 1.8f * k)) g.DrawEllipse(pen, RectangleF.Inflate(circle, -1 * k, -1 * k));
                else if (isSel) using (var pen = new Pen(Gfx.A(150, Red), 1.4f * k)) g.DrawEllipse(pen, RectangleF.Inflate(circle, 1.5f * k, 1.5f * k));

                bool holiday = cal.Has(CalendarItem.Holiday, d);
                Color col = isToday ? Color.White : holiday ? Gfx.Lighten(CalendarStore.HolidayColor, 0.2f)
                          : d.DayOfWeek == DayOfWeek.Saturday ? SatBlue : d.DayOfWeek == DayOfWeek.Sunday ? Red : Ink;
                if (!inMonth) col = Faint;
                else if (d < today && !isToday) col = Gfx.Mix(col, Back, 0.42f);
                var font = f.Title;
                Gfx.Text(g, d.Day.ToString(CultureInfo.InvariantCulture), font, col, center.X, center.Y - font.GetHeight(g) / 2 - 1.5f * k, StringAlignment.Center);

                var dots = cal.Dots(d);
                if (dots.Count > 0)
                {
                    float ds = 4.2f * k, gap = 2f * k, total = dots.Count * ds + (dots.Count - 1) * gap;
                    float dx = center.X - total / 2, dy = circle.Bottom - (isToday ? 8f : 5.5f) * k;
                    foreach (var dc in dots)
                    {
                        using (var b = new SolidBrush(isToday ? Color.White : Gfx.A(inMonth ? 255 : 90, dc))) g.FillEllipse(b, dx, dy, ds, ds);
                        dx += ds + gap;
                    }
                }
            }
            g.TextRenderingHint = oldHint;

            // Today and Add, then the next reminder.
            Pill(g, k, TodayRect, "Today", Coral, hotPart == TodayPart, false);
            Pill(g, k, AddRect, "+  Add", Coral, hotPart == AddPart, true);
            var next = cal.Next(DateTime.Now);
            if (next != null)
            {
                string when = next.When.Date == today ? Fmt.Time(next.When) : next.When.Date == today.AddDays(1) ? "Tomorrow " + Fmt.Time(next.When)
                            : next.When.ToString("ddd d MMM, h:mm tt", CultureInfo.CurrentCulture);
                float nx = MX * k, ny = (TodayRect.Bottom + 9) * k, room = MW * k;
                float lw = Gfx.Text(g, "Next  ", f.SmallBold, CalendarStore.ColorOf(next), nx, ny);
                Gfx.TextFit(g, when + " · " + OneLine(next.Text), f.Small, Gfx.InkSoft, nx + lw, ny, room - lw);
            }

            // Timers: how many are running, then a pill for each quick timer.
            float tx2 = MX * k, ty2 = TimerTop * k;
            float tl = Gfx.Text(g, "Timers  ", f.SmallBold, TimerGold, tx2, ty2);
            int running = TimerService.Items.Count;
            Gfx.Text(g, running == 0 ? "none running" : running + " running", f.Small, Gfx.InkSoft, tx2 + tl, ty2);
            for (int i = 0; i < TimerNames.Length; i++)
                Pill(g, k, TimerRect(i), TimerNames[i], i == 4 ? Red : TimerGold, hotPart == TimerPart + i, false);
        }

        static string OneLine(string s) { return s.Replace("\r\n", " / ").Replace("\n", " / ").Trim(); }

        void Pill(Graphics g, float k, RectangleF u, string text, Color c, bool hot, bool filled)
        {
            var r = S(u, k);
            using (var path = Gfx.Rounded(r, r.Height / 2))
            {
                if (filled)
                    using (var b = new LinearGradientBrush(new RectangleF(r.X - 1, r.Y, r.Width + 2, r.Height), Gfx.Lighten(c, hot ? 0.2f : 0), Pink, LinearGradientMode.Horizontal))
                        g.FillPath(b, path);
                else
                {
                    using (var b = new SolidBrush(Color.FromArgb(hot ? 50 : 18, c))) g.FillPath(b, path);
                    using (var pen = new Pen(Gfx.A(hot ? 255 : 170, c), 1f * k)) g.DrawPath(pen, path);
                }
            }
            // White on the filled pill, the accent on the outlined one.
            Gfx.Text(g, text, fonts.SmallBold, filled ? Color.White : c, r.X + r.Width / 2, r.Y + (r.Height - fonts.SmallBold.GetHeight(g)) / 2, StringAlignment.Center);
        }
    }

    // -------------------------------------------------------- weather drawer --
    // A light panel where only today is in colour: any warning as a red (or amber) pill on top;
    // today on a wide card with a live sky moving in it (rain, snow, drifting clouds, the sun's
    // turning rays, twinkling stars, storm flashes): the place, icon, temperature, conditions, high
    // and low on the left, and how it feels, humidity, wind and air quality as frosted chips on the
    // right, with the day's progress from sunrise to sunset along the bottom; rain on its way in
    // blue; then the next 12 hours on a blue-violet-pink strip and the next five days on tiles of
    // their own colours, with each day's chance of rain and a bar for where it sits in the week. Click for the full forecast on weather.com.
    class WeatherDrawer : Drawer
    {
        const float W = 430, Pad = 14, PillH = 30, RainH = 30, HoursH = 76, TileH = 112, TileGap = 8;
        const int DayCount = 5, HourCount = 12, CardPart = 1, TilePart = 10;

        static readonly Color Pink = Color.FromArgb(255, 60, 170), Violet = Color.FromArgb(170, 80, 255), Blue = Color.FromArgb(40, 170, 255);
        // The one colour outside today's card: the weather card's blue (hover, Now, the week bars).
        static readonly Color Accent = MainWidget.WeatherCard, RainLight = Color.FromArgb(190, 230, 255);

        readonly Stopwatch clock = Stopwatch.StartNew(); // drives the sky
        Stopwatch opened;                                // drives the tiles popping in

        public WeatherDrawer(MonitorApp app) : base(app) { }

        protected override CardKind? Card { get { return CardKind.Weather; } }

        WeatherNow Wx { get { return app.Data.Weather; } }
        WeatherAlert Alert { get { var w = Wx; return w != null && w.Alerts.Count > 0 ? w.Alerts[0] : null; } }
        bool Rain { get { var w = Wx; return w != null && w.RainSoon != null; } }

        // The Full monitor's weather card already has the temperature, conditions and high/low, so there this card
        // keeps to what it doesn't show: how it feels, humidity, wind, air, and the sun.
        bool Slim { get { return app.Face.Tall; } }
        float CardH { get { return Slim ? 98 : 136; } }
        float CardTop { get { return Pad + 22 + (Alert != null ? PillH + 8 : 0); } }
        float RainTop { get { return CardTop + CardH + 8; } }
        float HoursTop { get { return RainTop + (Rain ? RainH + 8 : 0); } }
        bool HasHours { get { var w = Wx; return w != null && w.Hours.Count >= 2; } }
        float TilesTop { get { return HoursTop + (HasHours ? HoursH + 8 : 0); } }
        float PanelH { get { return Wx == null ? 200 : TilesTop + TileH + 34; } }

        protected override SizeF BaseSize { get { return new SizeF(W, PanelH); } }
        protected override bool Animated { get { return Wx != null; } }
        protected override void Opened() { opened = Stopwatch.StartNew(); }

        // 0 just opened .. 1 settled (always 1 for a snapshot).
        float Since(float delay, float length)
        {
            if (opened == null) return 1;
            return Math.Max(0, Math.Min(1, ((float)opened.Elapsed.TotalSeconds - delay) / length));
        }

        RectangleF CardRect { get { return new RectangleF(Pad, CardTop, W - 2 * Pad, CardH); } }

        RectangleF Tile(int i)
        {
            float w = (W - 2 * Pad - (DayCount - 1) * TileGap) / DayCount;
            return new RectangleF(Pad + i * (w + TileGap), TilesTop, w, TileH);
        }

        RectangleF SiteRect { get { return new RectangleF(W / 2 - 130, PanelH - 26, 260, 20); } }

        protected override int PartAt(PointF u)
        {
            if (Wx == null) return -1;
            if (CardRect.Contains(u)) return CardPart;
            for (int i = 0; i < DayCount; i++) if (Tile(i).Contains(u)) return TilePart + i;
            if (SiteRect.Contains(u)) return 2;
            return -1;
        }

        protected override void ClickPart(int part, PointF u) { app.OpenWeatherSite(); }

        static float Ease(float t) { t = Math.Max(0, Math.Min(1, t)); return 1 - (1 - t) * (1 - t) * (1 - t); }

        protected override void Draw(Graphics g, float k)
        {
            var f = fonts;
            var wx = Wx;
            float h = PanelH;
            Gfx.GlassPanel(g, new RectangleF(0.5f * k, 0.5f * k, W * k - k, h * k - k), 18 * k, k, Blue, Violet, Pink, Tint);
            DrawClose(g, k);
            string place = app.Settings.WeatherName.Length > 0 ? app.Settings.WeatherName : "Weather";
            float pw = Gfx.Measure(g, place, f.Title);
            Gfx.TextFit(g, place, f.Title, Gfx.Ink, (Pad + 4) * k, (Pad - 3) * k, 240 * k);
            if (wx == null)
            {
                string msg = !app.Settings.HasWeatherPlace ? "Choose your city in Settings > Weather." : app.Data.WeatherError ?? "Getting the weather…";
                Gfx.Text(g, msg, f.Body, Gfx.InkSoft, W / 2 * k, h / 2 * k, StringAlignment.Center);
                return;
            }
            Gfx.Text(g, "  Updated " + Fmt.Time(wx.Fetched), f.Small, Gfx.InkSoft, (Pad + 4) * k + Math.Min(pw, 240 * k), (Pad - 1) * k);

            var alert = Alert;
            if (alert != null)
            {
                // A light banner with dark writing, so it reads at a glance: amber, or red for a warning.
                var pill = S(new RectangleF(Pad, Pad + 22, W - 2 * Pad, PillH), k);
                var ac = AlertColor(alert);
                var light = alert.Level >= 2 ? Color.FromArgb(255, 208, 208) : Color.FromArgb(255, 226, 160);
                var ink = alert.Level >= 2 ? Color.FromArgb(120, 10, 20) : Color.FromArgb(92, 50, 0);
                using (var p = Gfx.Rounded(pill, 10 * k))
                {
                    using (var b = Gfx.Vertical(pill, Gfx.Lighten(light, 0.3f), light)) g.FillPath(b, p);
                    using (var pen = new Pen(ac, 1.6f * k)) g.DrawPath(pen, p);
                }
                string until = alert.Expires > DateTime.Now ? "  ·  until " + alert.Expires.ToString("ddd h:mm tt", CultureInfo.CurrentCulture) : "";
                var oldHint = g.TextRenderingHint;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                Gfx.TextFit(g, "⚠  " + alert.Title + until, f.Bold, ink, pill.X + 12 * k, pill.Y + (pill.Height - f.Bold.GetHeight(g)) / 2, pill.Width - 24 * k, StringAlignment.Center);
                g.TextRenderingHint = oldHint;
            }

            DrawToday(g, k, wx, alert);

            if (Rain)
            {
                var r = S(new RectangleF(Pad, RainTop, W - 2 * Pad, RainH), k);
                // Light blue with dark writing, like the warning banner.
                using (var p = Gfx.Rounded(r, 10 * k))
                {
                    using (var b = Gfx.Vertical(r, Color.FromArgb(214, 236, 255), Color.FromArgb(186, 220, 252))) g.FillPath(b, p);
                    using (var pen = new Pen(Color.FromArgb(40, 130, 230), 1.4f * k)) g.DrawPath(pen, p);
                }
                var oldHint = g.TextRenderingHint;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                Gfx.TextFit(g, "☂  " + wx.RainSoon, f.Bold, Color.FromArgb(10, 50, 120), r.X + 12 * k, r.Y + (r.Height - f.Bold.GetHeight(g)) / 2, r.Width - 24 * k);
                g.TextRenderingHint = oldHint;
            }

            if (HasHours) DrawHours(g, k, wx, Ease(Since(0.08f, 0.35f)));

            var days = wx.Days.Where(d => d.Date > DateTime.Today).Take(DayCount).ToList();
            if (days.Count > 0)
            {
                double min = days.Min(d => d.Low), max = days.Max(d => d.High);
                for (int i = 0; i < days.Count; i++)
                {
                    float t = Ease(Since(0.15f + i * 0.07f, 0.35f));
                    if (t <= 0) continue;
                    var r = Tile(i);
                    r.Offset(0, (1 - t) * 14);
                    DrawTile(g, k, days[i], S(r, k), t, min, max, hotPart == TilePart + i);
                }
            }

            var site = S(SiteRect, k);
            Gfx.Text(g, "Forecast by Open-Meteo  ·  click for weather.com", f.Tiny, hotPart == 2 ? Accent : Gfx.InkSoft,
                     site.X + site.Width / 2, site.Y + 3 * k, StringAlignment.Center);
        }

        // Today: the sky card with the reading on the left and the details on the right.
        void DrawToday(Graphics g, float k, WeatherNow wx, WeatherAlert alert)
        {
            var f = fonts;
            var r = S(CardRect, k);
            float radius = 16 * k;
            Color top, bottom;
            SkyColors(wx, out top, out bottom);
            using (var path = Gfx.Rounded(r, radius))
            {
                using (var b = Gfx.Vertical(r, top, bottom)) g.FillPath(b, path);
                var state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                Sky.Draw(g, wx, r, new PointF(r.X + 150 * k, r.Y + 34 * k), clock.Elapsed.TotalSeconds, k);
                // Darker behind the words, so they read over any sky.
                using (var b = Gfx.Horizontal(r, Color.FromArgb(90, 8, 6, 28), Color.FromArgb(20, 8, 6, 28), Color.FromArgb(110, 8, 6, 28))) g.FillRectangle(b, r);
                g.Restore(state);
                // A quiet edge (the accent under the mouse); a warning makes it pulse in its colour.
                bool hot = hotPart == CardPart;
                using (var pen = new Pen(hot ? Accent : Color.FromArgb(60, 20, 40, 90), (hot ? 1.6f : 1f) * k)) g.DrawPath(pen, path);
                if (alert != null)
                {
                    var ac = AlertColor(alert);
                    float pulse = 0.55f + 0.45f * (float)Math.Sin(clock.Elapsed.TotalSeconds * 3.5);
                    using (var pen = new Pen(Color.FromArgb((int)(70 * pulse), ac), 9 * k)) g.DrawPath(pen, path);
                    using (var pen = new Pen(Color.FromArgb((int)(150 + 105 * pulse), Gfx.Lighten(ac, 0.2f)), 2.2f * k)) g.DrawPath(pen, path);
                }
            }

            // Left: the temperature with the sky's icon, conditions, high and low; the details sit on
            // the right as small frosted chips (DrawDetails).
            float x = r.X + 16 * k;
            if (!Slim)
            {
                Color gc;
                string glyph = WeatherService.Glyph(wx.Code, wx.IsDay, out gc);
                Gfx.Symbol(g, glyph, r.X + 160 * k, r.Y + 40 * k, 28 * k, gc);
                TempText(g, Fmt.Temp(wx.Temp), 54 * k, x - 4 * k, r.Y + 6 * k, k);
                Shadowed(g, WeatherService.Describe(wx.Code), f.Title, Color.White, x, r.Y + 70 * k);
                float hw = Shadowed(g, "H " + Fmt.Temp(wx.High), f.Bold, Color.FromArgb(255, 160, 215), x, r.Y + 92 * k);
                Shadowed(g, "L " + Fmt.Temp(wx.Low), f.Bold, Color.FromArgb(150, 215, 255), x + hw + 14 * k, r.Y + 92 * k);
            }
            DrawDetails(g, k, wx);

            // Bottom: sunrise ... sunset, with the day's progress as a glowing dot.
            if (wx.Sunrise != DateTime.MinValue && wx.Sunset > wx.Sunrise)
            {
                float by = r.Bottom - 16 * k, icon = 13 * k;
                string rise = wx.Sunrise.ToString("h:mm", CultureInfo.InvariantCulture), set = wx.Sunset.ToString("h:mm", CultureInfo.InvariantCulture);
                float x0 = r.X + 16 * k, x1 = r.Right - 16 * k;
                SunIcon(g, new RectangleF(x0, by - icon / 2 - 1 * k, icon, icon), true, k);
                float rw = Shadowed(g, rise, f.SmallBold, Color.FromArgb(255, 225, 160), x0 + icon + 4 * k, by - f.SmallBold.GetHeight(g) / 2);
                float sw = Gfx.Measure(g, set, f.SmallBold);
                Shadowed(g, set, f.SmallBold, Color.FromArgb(255, 180, 210), x1 - sw, by - f.SmallBold.GetHeight(g) / 2);
                SunIcon(g, new RectangleF(x1 - sw - 4 * k - icon, by - icon / 2 - 1 * k, icon, icon), false, k);
                float l0 = x0 + icon + 4 * k + rw + 10 * k, l1 = x1 - sw - icon - 14 * k;
                if (l1 > l0)
                {
                    using (var pen = new Pen(Color.FromArgb(70, 255, 255, 255), 2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(pen, l0, by, l1, by);
                    var now = DateTime.Now;
                    double f01 = Math.Max(0, Math.Min(1, (now - wx.Sunrise).TotalMinutes / (wx.Sunset - wx.Sunrise).TotalMinutes));
                    float px = l0 + (float)f01 * (l1 - l0);
                    using (var b = Gfx.Horizontal(new RectangleF(l0, by - 1, Math.Max(1, px - l0), 2), Color.FromArgb(255, 200, 80), Pink))
                    using (var pen = new Pen(b, 2.4f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round }) if (px > l0 + 1) g.DrawLine(pen, l0, by, px, by);
                    bool day = now >= wx.Sunrise && now <= wx.Sunset;
                    for (int i = 3; i >= 1; i--)
                        using (var b = new SolidBrush(Color.FromArgb(40 + (3 - i) * 50, 255, 200, 240)))
                            g.FillEllipse(b, px - (1.5f + i * 2) * k, by - (1.5f + i * 2) * k, (3 + i * 4) * k, (3 + i * 4) * k);
                    using (var b = new SolidBrush(day ? Color.White : Color.FromArgb(200, 210, 255))) g.FillEllipse(b, px - 2.8f * k, by - 2.8f * k, 5.6f * k, 5.6f * k);
                }
            }
        }

        // Inside today's card, on the right: how it feels, humidity, wind and air quality as small
        // frosted chips, two to a row.
        void DrawDetails(Graphics g, float k, WeatherNow wx)
        {
            var chips = new List<KeyValuePair<string, string>>();
            if (!double.IsNaN(wx.FeelsLike)) chips.Add(Kv("Feels like", Fmt.Temp(wx.FeelsLike)));
            if (!double.IsNaN(wx.Humidity)) chips.Add(Kv("Humidity", wx.Humidity.ToString("0") + "%"));
            chips.Add(Kv("Wind", wx.Wind.ToString("0") + (wx.Fahrenheit ? " mph " : " km/h ") + WeatherService.Compass(wx.WindDir)));
            if (wx.Aqi >= 0) chips.Add(Kv("Air", wx.Aqi.ToString(CultureInfo.InvariantCulture) + "  " + WeatherService.AqiWord(wx.Aqi)));
            var card = CardRect;
            float x0 = Slim ? card.X + 16 : card.X + 200;
            int perRow = Slim ? Math.Max(1, chips.Count) : 2;
            float w = (card.Right - 12 - x0 - (perRow - 1) * ChipGap) / perRow;
            for (int i = 0; i < chips.Count; i++)
            {
                var c = chips[i];
                var u = new RectangleF(x0 + i % perRow * (w + ChipGap), card.Y + 10 + i / perRow * (ChipH + ChipGap), w, ChipH);
                var r = S(u, k);
                using (var p = Gfx.Rounded(r, 9 * k))
                {
                    using (var b = new SolidBrush(Color.FromArgb(44, 255, 255, 255))) g.FillPath(b, p);
                    using (var pen = new Pen(Color.FromArgb(70, 255, 255, 255), 1f * k)) g.DrawPath(pen, p);
                }
                Gfx.TextFit(g, c.Key.ToUpper(CultureInfo.CurrentCulture), fonts.Tiny, Color.FromArgb(220, 255, 255, 255), r.X + 8 * k, r.Y + 3 * k, r.Width - 14 * k);
                Big(g, c.Value, 15 * k, 10 * k, Color.White, r.X + 8 * k, r.Y + 16 * k, r.Width - 14 * k);
            }
        }

        const float ChipH = 38, ChipGap = 6;

        // The next 12 hours on one plain white card, an hour a column: the time ("Now" first), the
        // icon, the temperature, and the chance of rain or snow when it's 20% or more.
        void DrawHours(Graphics g, float k, WeatherNow wx, float fade)
        {
            if (fade <= 0) return;
            var f = fonts;
            int a = (int)(255 * fade);
            var hours = wx.Hours.Take(HourCount).ToList();
            var u = new RectangleF(Pad, HoursTop + (1 - fade) * 10, W - 2 * Pad, HoursH);
            var r = S(u, k);
            using (var p = Gfx.Rounded(r, 12 * k))
            {
                using (var b = Gfx.Horizontal(r, Gfx.A(a, TBlue), Gfx.A(a, TViolet), Gfx.A(a, TPink))) g.FillPath(b, p);
                using (var pen = new Pen(Gfx.A(a * 90 / 255, Color.White), 1f * k)) g.DrawPath(pen, p);
            }
            float col = (u.Width - 8) / HourCount;
            for (int i = 0; i < hours.Count; i++)
            {
                var h = hours[i];
                float x = u.X + 4 + i * col, cx = (x + col / 2) * k;
                if (i == 0)
                    using (var p = Gfx.Rounded(S(new RectangleF(x + 1, u.Y + 4, col - 2, u.Height - 8), k), 8 * k))
                    using (var b = new SolidBrush(Gfx.A(a * 60 / 255, Color.White))) g.FillPath(b, p);
                string when = i == 0 ? "Now" : h.Time.ToString("h tt", CultureInfo.InvariantCulture);
                Gfx.Text(g, when, i == 0 ? f.SmallBold : f.Tiny, Gfx.A(a * (i == 0 ? 255 : 220) / 255, Color.White), cx, (u.Y + 7) * k, StringAlignment.Center);
                Color gc;
                string glyph = WeatherService.Glyph(h.Code, h.IsDay, out gc);
                Gfx.Symbol(g, glyph, cx, (u.Y + 33) * k, 12 * k, Gfx.A(a, gc));
                Gfx.Text(g, Fmt.Temp(h.Temp), f.Bold, Gfx.A(a, Color.White), cx, (u.Y + 45) * k, StringAlignment.Center);
                if (h.Chance >= 20)
                    Gfx.Text(g, h.Chance + "%", f.Tiny, Gfx.A(a, RainLight), cx, (u.Y + 61) * k, StringAlignment.Center);
            }
        }

        // One day on a tile coloured by its weather: the day, date, icon, high and low, the chance
        // of rain, and its span on the week's scale.
        void DrawTile(Graphics g, float k, WeatherDay d, RectangleF r, float fade, double min, double max, bool hot)
        {
            var f = fonts;
            int a = (int)(255 * fade);
            Gfx.SolidCard(g, r, 12 * k, k, DayColors[(int)(d.Date - DateTime.Today).TotalDays % DayColors.Length], hot);
            var soft = Gfx.A(a * 220 / 255, Color.White);
            float cx = r.X + r.Width / 2;
            string name = d.Date.ToString("ddd", CultureInfo.CurrentCulture).ToUpper(CultureInfo.CurrentCulture);
            Gfx.Text(g, name, f.Bold, Gfx.A(a, Color.White), cx, r.Y + 6 * k, StringAlignment.Center);
            Gfx.Text(g, d.Date.ToString("d MMM", CultureInfo.CurrentCulture), f.Tiny, soft, cx, r.Y + 24 * k, StringAlignment.Center);
            Color gc;
            string glyph = WeatherService.Glyph(d.Code, true, out gc);
            Gfx.Symbol(g, glyph, cx, r.Y + 50 * k, 15 * k, Gfx.A(a, Color.White));
            string hi = Fmt.Temp(d.High), lo = Fmt.Temp(d.Low);
            float hw = Gfx.Measure(g, hi, f.Bold), lw = Gfx.Measure(g, lo, f.Small), gap = 5 * k;
            float x = cx - (hw + gap + lw) / 2, y = r.Y + 66 * k;
            Gfx.Text(g, hi, f.Bold, Gfx.A(a, Color.White), x, y);
            Gfx.Text(g, lo, f.Small, soft, x + hw + gap, y + 1.5f * k);
            if (d.Chance >= 10)
                Gfx.Text(g, "☂ " + d.Chance + "%", f.Tiny, Gfx.A(a, RainLight), cx, r.Y + 85 * k, StringAlignment.Center);

            var track = new RectangleF(r.X + 9 * k, r.Bottom - 10 * k, r.Width - 18 * k, 3.4f * k);
            using (var p = Gfx.Rounded(track, track.Height / 2))
            using (var b = new SolidBrush(Gfx.A(a * 70 / 255, Color.White))) g.FillPath(b, p);
            double range = Math.Max(1, max - min);
            float x0 = track.X + track.Width * (float)((d.Low - min) / range), x1 = track.X + track.Width * (float)((d.High - min) / range);
            var s = new RectangleF(x0, track.Y, Math.Max(track.Height, x1 - x0), track.Height);
            using (var p = Gfx.Rounded(s, s.Height / 2))
            using (var b = new SolidBrush(Gfx.A(a, Color.White))) g.FillPath(b, p);
        }

        // Each day of the week ahead its own colour (the icon tells the weather).
        static readonly Color[] DayColors = { TTeal, TBlue, TViolet, TPink, TOrange, TGold };

        static void SkyColors(WeatherNow wx, out Color top, out Color bottom)
        {
            int c = wx == null ? 0 : wx.Code;
            bool snow = c >= 71 && c <= 77 || c == 85 || c == 86, rain = c >= 51 && !snow && c < 95;
            if (wx != null && c >= 95) { top = Color.FromArgb(96, 76, 150); bottom = Color.FromArgb(34, 24, 66); }
            else if (wx != null && !wx.IsDay) { top = Color.FromArgb(52, 62, 138); bottom = Color.FromArgb(14, 18, 50); }
            else if (snow) { top = Color.FromArgb(160, 196, 238); bottom = Color.FromArgb(92, 120, 190); }
            else if (rain) { top = Color.FromArgb(84, 120, 168); bottom = Color.FromArgb(34, 58, 104); }
            else if (c == 45 || c == 48) { top = Color.FromArgb(160, 160, 186); bottom = Color.FromArgb(94, 98, 128); }
            else if (c == 3) { top = Color.FromArgb(124, 146, 176); bottom = Color.FromArgb(62, 82, 116); }
            else if (c == 1 || c == 2) { top = Color.FromArgb(104, 178, 244); bottom = Color.FromArgb(44, 106, 200); }
            else { top = Color.FromArgb(70, 170, 255); bottom = Color.FromArgb(24, 92, 210); }
        }

        static Color AlertColor(WeatherAlert a) { return a.Level >= 2 ? Color.FromArgb(225, 45, 55) : Color.FromArgb(230, 140, 20); }

        static KeyValuePair<string, string> Kv(string a, string b) { return new KeyValuePair<string, string>(a, b); }

        // A half sun on the horizon with a small arrow: up for sunrise (amber), down for sunset (pink).
        static void SunIcon(Graphics g, RectangleF r, bool rise, float k)
        {
            var col = rise ? Color.FromArgb(255, 200, 80) : Color.FromArgb(255, 110, 170);
            float cx = r.X + r.Width / 2, horizon = r.Y + r.Height * 0.78f, rad = r.Width * 0.3f;
            using (var b = new SolidBrush(col)) g.FillPie(b, cx - rad, horizon - rad, rad * 2, rad * 2, 180, 180);
            using (var pen = new Pen(col, 1.2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(pen, r.X, horizon + 0.8f * k, r.Right, horizon + 0.8f * k);
                float ay = r.Y + 1 * k, h = 2.2f * k, x2 = r.Right - 1.5f * k;
                g.DrawLine(pen, x2, ay, x2, ay + h * 1.6f);
                if (rise) { g.DrawLine(pen, x2, ay, x2 - h * 0.7f, ay + h * 0.7f); g.DrawLine(pen, x2, ay, x2 + h * 0.7f, ay + h * 0.7f); }
                else { g.DrawLine(pen, x2, ay + h * 1.6f, x2 - h * 0.7f, ay + h * 0.9f); g.DrawLine(pen, x2, ay + h * 1.6f, x2 + h * 0.7f, ay + h * 0.9f); }
            }
        }

        // Text with a soft shadow under it, so it reads over the sky; returns its width.
        static float Shadowed(Graphics g, string s, Font f, Color c, float x, float y)
        {
            Gfx.Text(g, s, f, Color.FromArgb(c.A * 2 / 3, 0, 0, 0), x, y + 1);
            return Gfx.Text(g, s, f, c, x, y);
        }

        // The big temperature: light white figures with a soft shadow under them.
        static void TempText(Graphics g, string text, float px, float x, float y, float k)
        {
            using (var path = new GraphicsPath())
            using (var fam = new FontFamily("Segoe UI Light"))
            {
                path.AddString(text, fam, (int)FontStyle.Regular, px, new PointF(x, y + 1.5f * k), StringFormat.GenericTypographic);
                using (var b = new SolidBrush(Color.FromArgb(70, 0, 0, 20))) g.FillPath(b, path);
                path.Reset();
                path.AddString(text, fam, (int)FontStyle.Regular, px, new PointF(x, y), StringFormat.GenericTypographic);
                using (var b = new SolidBrush(Color.White)) g.FillPath(b, path);
            }
        }
    }

    // -------------------------------------------------------- network drawer --
    // A small panel from the network card, in coloured tiles: download and upload now, this PC's
    // address on the network (flips to the public one the internet sees), the ping to the
    // internet (flips to today's drops), and the data used today and since the last reset (with
    // Reset; flips to the download and upload history, 1 min / 1 hour / 1 day). Each tile flips
    // over when clicked and back when clicked again. It's redrawn once a second while open.
    class NetworkDrawer : Drawer
    {
        const float W = 300, Pad = 14, Gap = 8, Row1 = 44, SpeedH = 78, IpH = 72, ToolH = 50;
        const int ResetPart = 1, AddrPart = 2, UsedPart = 3, LinkPart = 4, ToolPart = 10; // ToolPart + 0..5

        // Two rows of labelled buttons since 2026-12-27, when the Network monitor and DNS switcher left PC tools.
        static readonly string[] ToolNames = { "Network monitor", "DNS switcher", "Speed test", "Ping", "Devices", "Wi-Fi passwords" };
        static readonly string[] ToolIcons = { "\uE9D2", "\uE774", "\uEC4A", "\uE968", "\uE772", "\uE701" };
        static readonly Color[] ToolColors = { TCyan, TTeal, TOrange, TGreen, TBlue, TViolet };
        static readonly int[] ToolPage = { -1, -2, 3, 0, 1, 2 }; // NetToolsWindow page; -1 Network monitor, -2 DNS switcher
        const double FlipSeconds = 0.4;

        // Download is mint/ocean and upload amber everywhere (the widget's Network card too).
        static readonly Color DownLine = Color.FromArgb(120, 255, 185), UpLine = Color.FromArgb(255, 196, 80);
        static readonly Color DownTile = Color.FromArgb(14, 128, 160), UpTile = Color.FromArgb(200, 128, 14);

        public string PublicAddress;   // null until looked up
        public bool LookingUp;

        // Which face each flipping tile shows, and its flip under way (null when still).
        bool showPublic, showDrops, showHistory;
        Stopwatch flipAddr, flipLink, flipUsed;

        public NetworkDrawer(MonitorApp app) : base(app) { }

        protected override CardKind? Card { get { return CardKind.Net; } }

        static float Half { get { return (W - 2 * Pad - Gap) / 2; } }
        // Both faces show the speeds, so there are no speed tiles here. The Full monitor also shows this PC's address
        // (on its upload tile), so there it's the public address that gets the tile; the Mini monitor has neither.
        bool OnFull { get { return app.Face.Tall; } }
        float Row2 { get { return Row1; } }
        float Row3 { get { return Row2 + IpH + Gap; } }
        RectangleF AddrRect { get { return new RectangleF(Pad, Row2, Half, IpH); } }
        RectangleF LinkRect { get { return new RectangleF(Pad + Half + Gap, Row2, Half, IpH); } }
        // Data used is one short tile; flipped to its history graph it grows to full height.
        float UsedH { get { return showHistory ? 124 : 66; } }
        RectangleF UsedRect { get { return new RectangleF(Pad, Row3, W - 2 * Pad, UsedH); } }
        float Row4 { get { return Row3 + UsedH + Gap; } }
        RectangleF ToolRect(int i) { float w = (W - 2 * Pad - 2 * Gap) / 3; return new RectangleF(Pad + i % 3 * (w + Gap), Row4 + i / 3 * (ToolH + Gap), w, ToolH); }
        float FootY { get { return Row4 + 2 * ToolH + Gap + 10; } }
        float H { get { return FootY + 26 + Pad; } }
        RectangleF ResetRect { get { return new RectangleF(W - Pad - 76, FootY, 76, 26); } }

        protected override SizeF BaseSize { get { return new SizeF(W, H); } }

        // Redrawn smoothly only while a tile is turning over.
        protected override bool Animated { get { return flipAddr != null || flipLink != null || flipUsed != null; } }

        protected override void Opened()
        {
            showPublic = showDrops = showHistory = false;
            flipAddr = flipLink = flipUsed = null;
            app.LookUpPublicIp();
        }

        protected override int PartAt(PointF u)
        {
            if (ResetRect.Contains(u)) return ResetPart;
            for (int i = 0; i < ToolNames.Length; i++) if (ToolRect(i).Contains(u)) return ToolPart + i;
            if (showHistory && flipUsed == null)
            {
                int range = RangeAt(HistoryRangeArea, u);
                if (range >= 0) return range;
            }
            if (AddrRect.Contains(u)) return AddrPart;
            if (LinkRect.Contains(u)) return LinkPart;
            if (UsedRect.Contains(u)) return UsedPart;
            return -1;
        }

        // For --snapshot: the tiles on their back faces (public IP, drops, history), or not.
        public void ShowBacks(bool on) { showPublic = showDrops = showHistory = on; flipAddr = flipLink = flipUsed = null; }

        // The range buttons sit left of the flip arrow.
        RectangleF HistoryRangeArea { get { var u = UsedRect; return new RectangleF(u.X, u.Y, u.Width - 18, u.Height); } }

        protected override void ClickPart(int part, PointF u)
        {
            if (part == ResetPart) app.ConfirmResetNetworkUsage();
            else if (part >= ToolPart && part < ToolPart + ToolNames.Length) { int page = ToolPage[part - ToolPart]; app.CloseDrawers(); if (page == -1) NetMonitorWindow.ShowWindow(); else if (page == -2) DnsWindow.ShowWindow(); else NetToolsWindow.ShowWindow(page); }
            else if (part >= RangePart && part < RangePart + 3) app.SetHistoryRange(part - RangePart);
            else if (part == AddrPart) { if (OnFull) app.LookUpPublicIp(); else { showPublic = !showPublic; flipAddr = Stopwatch.StartNew(); StartLive(); } }
            else if (part == LinkPart) { showDrops = !showDrops; flipLink = Stopwatch.StartNew(); StartLive(); }
            else if (part == UsedPart) { showHistory = !showHistory; flipUsed = Stopwatch.StartNew(); StartLive(); Follow(true); }
        }

        protected override void Draw(Graphics g, float k)
        {
            var f = fonts;
            var net = app.Data.Net;
            Gfx.GlassPanel(g, new RectangleF(0.5f * k, 0.5f * k, W * k - k, H * k - k), 18 * k, k, MainWidget.NetCard, MainWidget.EdgeC, MainWidget.EdgeB, Tint);
            DrawClose(g, k);
            Gfx.Text(g, "Network", f.Title, Gfx.Ink, (Pad + 4) * k, (Pad - 3) * k);
            if (!net.Connected) Gfx.Text(g, "Not connected", f.SmallBold, TRed, (W - 44) * k, (Pad - 1) * k, StringAlignment.Far);

            // Full: the public address (the local one is on the face). Mini: this PC's address, or, flipped, the public one.
            // Beside it the ping (or, flipped, the drops).
            if (OnFull) DrawPublic(g, k, AddrRect, hotPart == AddrPart);
            else Flip(g, k, AddrRect, ref flipAddr, showPublic, hotPart == AddrPart, DrawLocal, DrawPublic);
            Flip(g, k, LinkRect, ref flipLink, showDrops, hotPart == LinkPart, DrawPing, DrawDrops);

            // Data used (or, flipped, the history), then Reset.
            Flip(g, k, UsedRect, ref flipUsed, showHistory, hotPart == UsedPart, DrawUsed, DrawHistory);

            // The network tools.
            for (int i = 0; i < ToolNames.Length; i++)
            {
                var u = ToolRect(i);
                Tile(g, k, u, ToolColors[i], hotPart == ToolPart + i);
                var r = S(u, k);
                // An icon over the name; a name too wide for one line goes onto two.
                string name = ToolNames[i];
                string[] lines = Gfx.Measure(g, name, f.Tiny) > r.Width - 8 * k && name.Contains(" ")
                    ? new[] { name.Substring(0, name.LastIndexOf(' ')), name.Substring(name.LastIndexOf(' ') + 1) } : new[] { name };
                float lh = f.Tiny.GetHeight(g) * 0.92f, iconH = 17 * k;
                float top = r.Y + (r.Height - iconH - lines.Length * lh) / 2;
                Gfx.Icon(g, ToolIcons[i], new RectangleF(r.X, top, r.Width, iconH), Color.White, 13 * k);
                for (int li = 0; li < lines.Length; li++)
                    Gfx.TextFit(g, lines[li], f.Tiny, Color.White, r.X + 2 * k, top + iconH + li * lh, r.Width - 4 * k, StringAlignment.Center);
            }
            Gfx.Text(g, "Counted while PC Manager runs.", f.Tiny, Gfx.InkSoft, (Pad + 2) * k, (FootY + 6) * k);
            PillButton(g, k, ResetRect, "Reset", TRed, hotPart == ResetPart);
        }

        // A tile turning over top to bottom: it folds flat showing the old face, then opens showing
        // the new one. A small arrow in its corner says it can be flipped.
        void Flip(Graphics g, float k, RectangleF u, ref Stopwatch flip, bool back, bool hot,
                  Action<Graphics, float, RectangleF, bool> front, Action<Graphics, float, RectangleF, bool> rear)
        {
            double t = flip == null ? 1 : Math.Min(1, flip.Elapsed.TotalSeconds / FlipSeconds);
            if (t >= 1) flip = null;
            bool showBack = t >= 0.5 ? back : !back;
            float sy = (float)Math.Abs(Math.Cos(Math.PI * t));
            if (sy < 0.03f) return;
            var state = g.Save();
            float cy = (u.Y + u.Height / 2) * k;
            g.TranslateTransform(0, cy);
            g.ScaleTransform(1, sy);
            g.TranslateTransform(0, -cy);
            (showBack ? rear : front)(g, k, u, hot);
            Gfx.Icon(g, "", S(new RectangleF(u.Right - 22, u.Y + 5, 16, 16), k), Color.FromArgb(hot ? 255 : 190, 255, 255, 255), 10 * k);
            g.Restore(state);
        }

        void DrawLocal(Graphics g, float k, RectangleF u, bool hot)
        {
            var net = app.Data.Net;
            Tile(g, k, u, TBlue, hot);
            TileLabel(g, k, u, "Local IP");
            Big(g, net.Connected && net.Ip.Length > 0 ? net.Ip : "—", 19 * k, 11 * k, Color.White, (u.X + 10) * k, (u.Y + 30) * k, (u.Width - 20) * k);
            LinkLine(g, k, u);
        }

        void DrawPublic(Graphics g, float k, RectangleF u, bool hot)
        {
            Tile(g, k, u, TViolet, hot);
            TileLabel(g, k, u, "Public IP");
            Big(g, PublicAddress ?? (LookingUp ? "Looking up…" : "—"), 19 * k, 11 * k, Color.White, (u.X + 10) * k, (u.Y + 30) * k, (u.Width - 20) * k);
            LinkLine(g, k, u);
        }

        // The connection under the address: its name and link speed (e.g. "Ethernet  \u00b7  702 Mbps").
        void LinkLine(Graphics g, float k, RectangleF u)
        {
            var net = app.Data.Net;
            if (!net.Connected) return;
            string speed = net.LinkBitsPerSec > 0 ? Fmt.BitRate(net.LinkBitsPerSec) : "";
            string line = string.IsNullOrEmpty(net.AdapterName) ? speed : speed.Length > 0 ? net.AdapterName + "  \u00b7  " + speed : net.AdapterName;
            if (line.Length > 0) Gfx.TextFit(g, line, fonts.Tiny, Color.FromArgb(225, 255, 255, 255), (u.X + 10) * k, (u.Bottom - 17) * k, (u.Width - 20) * k);
        }

        // The ping to the internet: the last answer, coloured by how quick it is, with its graph.
        void DrawPing(Graphics g, float k, RectangleF u, bool hot)
        {
            var d = app.Data;
            bool answered = d.PingKnown && d.PingMs >= 0;
            Tile(g, k, u, !d.PingKnown ? TBlue : !answered || d.PingMs >= 150 ? TRed : d.PingMs >= 60 ? TGold : TGreen, hot);
            TileLabel(g, k, u, "Ping");
            Big(g, !d.PingKnown ? "…" : answered ? d.PingMs.ToString("0") + " ms" : "No answer", 20 * k, 11 * k, Color.White, (u.X + 10) * k, (u.Y + 24) * k, 62 * k);
            Gfx.Text(g, "1.1.1.1", fonts.Tiny, Color.FromArgb(220, 255, 255, 255), (u.X + 10) * k, (u.Bottom - 20) * k);
            int range = app.Settings.HistoryRange;
            var pings = d.PingSeries.Span(range);
            double top = 100;
            foreach (var v in pings) if (!float.IsNaN(v)) top = Math.Max(top, v * 1.2);
            Graph(g, k, new RectangleF(u.X + 76, u.Y + 24, u.Width - 84, u.Height - 32), pings, Color.White, null, Color.Empty, top, Series.Capacity[range]);
        }

        // Today's drops in the internet connection: green with none, gold after one, red while down;
        // how many (or how long it has been down), then the latest and the longest.
        void DrawDrops(Graphics g, float k, RectangleF u, bool hot)
        {
            var drops = app.Settings.Outages.Where(o => o.Start.Date == DateTime.Today || o.Ongoing).ToList();
            var now = drops.LastOrDefault(o => o.Ongoing);
            Tile(g, k, u, now != null ? TRed : drops.Count > 0 ? TGold : TGreen, hot);
            TileLabel(g, k, u, "Drops today");
            float x = (u.X + 10) * k, y = (u.Y + 28) * k, room = (u.Width - 20) * k;
            var soft = Color.FromArgb(225, 255, 255, 255);
            if (drops.Count == 0)
            {
                Big(g, "None", 20 * k, 12 * k, Color.White, x, y, room);
                Gfx.TextFit(g, "Checked every 10 s", fonts.Tiny, soft, x, (u.Bottom - 18) * k, room);
                return;
            }
            Big(g, now != null ? "Down " + Length(now.Length) : drops.Count.ToString(), 20 * k, 12 * k, Color.White, x, y, room);
            var latest = drops.OrderByDescending(o => o.Start).First();
            var longest = drops.OrderByDescending(o => o.Length).First();
            string line = now != null ? drops.Count + " today" : "Last " + Fmt.Time(latest.Start) + " · max " + Length(longest.Length);
            Gfx.TextFit(g, line, fonts.Tiny, soft, x, (u.Bottom - 18) * k, room);
        }

        static string Length(TimeSpan t)
        {
            if (t.TotalSeconds < 60) return Math.Max(1, (int)t.TotalSeconds) + " s";
            if (t.TotalHours < 1) return (int)t.TotalMinutes + " min";
            return (int)t.TotalHours + " h " + t.Minutes + " min";
        }

        void DrawUsed(Graphics g, float k, RectangleF u, bool hot)
        {
            var s = app.Settings;
            Tile(g, k, u, TTeal, hot);
            TileLabel(g, k, u, "Data used");
            // One short tile: two columns, each a title over "down  up".
            Used(g, k, u.X + 10, u.Y + 25, "Today", s.NetTodayDown, s.NetTodayUp);
            Used(g, k, u.X + u.Width / 2 + 4, u.Y + 25, "Since " + s.NetSince.ToString("d MMM", CultureInfo.CurrentCulture), s.NetTotalDown, s.NetTotalUp);
            using (var pen = new Pen(Color.FromArgb(70, 255, 255, 255), 1f * k))
                g.DrawLine(pen, (u.X + u.Width / 2 - 4) * k, (u.Y + 28) * k, (u.X + u.Width / 2 - 4) * k, (u.Bottom - 8) * k);
        }

        // Download and upload over the last minute, hour or day.
        void DrawHistory(Graphics g, float k, RectangleF u, bool hot)
        {
            var d = app.Data;
            int range = app.Settings.HistoryRange;
            Tile(g, k, u, TCyan, hot);
            TileLabel(g, k, u, "History");
            DrawRange(g, k, HistoryRangeArea, TCyan);
            var downs = d.DownSeries.Span(range);
            var ups = d.UpSeries.Span(range);
            double peak = 0;
            foreach (var v in downs) if (!float.IsNaN(v)) peak = Math.Max(peak, v);
            foreach (var v in ups) if (!float.IsNaN(v)) peak = Math.Max(peak, v);
            Graph(g, k, new RectangleF(u.X + 10, u.Y + 30, u.Width - 20, u.Height - 54), downs, DownLine, ups, UpLine, Math.Max(1024, peak * 1.1), Series.Capacity[range]);
            float lx = (u.X + 10) * k, ly = (u.Bottom - 20) * k;
            lx += Gfx.Text(g, Fmt.Down + " Download", fonts.Tiny, DownLine, lx, ly) + 12 * k;
            Gfx.Text(g, Fmt.Up + " Upload", fonts.Tiny, UpLine, lx, ly);
            Gfx.Text(g, "peak " + Fmt.NetRate(peak), fonts.Tiny, Color.FromArgb(220, 255, 255, 255), (u.Right - 10) * k, ly, StringAlignment.Far);
        }

        // A speed: the number large, the unit small beside it.
        void Speed(Graphics g, float k, RectangleF u, string label, double rate)
        {
            TileLabel(g, k, u, label);
            string num, unit;
            Fmt.NetRateParts(rate, out num, out unit);
            float x = (u.X + 10) * k, room = (u.Width - 20) * k;
            float uw = Gfx.Measure(g, unit, fonts.Tiny);
            float nw = Big(g, num, 32 * k, 16 * k, Color.White, x, (u.Y + 24) * k, room - uw - 4 * k);
            Gfx.Text(g, unit, fonts.Tiny, Color.FromArgb(235, 255, 255, 255), x + nw + 4 * k, (u.Y + 46) * k);
        }

        void Used(Graphics g, float k, float x, float y, string title, long down, long up)
        {
            float w = (W - 2 * Pad) / 2 - 18;
            Gfx.TextFit(g, title, fonts.Tiny, Color.FromArgb(225, 255, 255, 255), x * k, y * k, w * k);
            Big(g, Fmt.Down + " " + Fmt.Bytes(down) + "  " + Fmt.Up + " " + Fmt.Bytes(up), 15 * k, 10 * k, Color.White, x * k, (y + 16) * k, w * k);
        }
    }

    // --------------------------------------------------------- system drawer --
    // From the CPU card, in coloured tiles: the CPU now, how long Windows has been up, memory in
    // use, and each fixed drive's free space, with a Task Manager button. Redrawn once a second.
    class SystemDrawer : Drawer
    {
        const float W = 320, Pad = 14, Gap = 8, Row1 = 44, TopH = 80, MemH = 84, DriveH = 88;
        const int TaskPart = 1, ReportPart = 2;
        static readonly Color[] DriveColors = { TOrange, TPink, TGreen, TViolet, TGold, TRed };

        public SystemDrawer(MonitorApp app) : base(app) { }

        protected override CardKind? Card { get { return CardKind.Cpu; } }

        // The drives, memory and up time come from the shared data (MonitorData), which looks at
        // the drives every 15 seconds; opening this looks again straight away.
        List<SystemInfo.Drive> drives { get { return app.Data.Drives; } }

        static float Half { get { return (W - 2 * Pad - Gap) / 2; } }
        // The face shows what it shows: the Full monitor has the CPU and up time tiles itself, the Mini monitor's CPU card
        // shows the load only. So this keeps to memory and the drives, plus the clock speed and up time on the Mini.
        bool OnFull { get { return app.Face.Tall; } }
        float TopRow { get { return OnFull ? 0 : TopH + Gap; } }
        float MemTop { get { return Row1 + TopRow; } }
        float DrivesTop { get { return MemTop + MemH + Gap; } }
        float FootY { get { int rows = Math.Max(1, (drives.Count + 1) / 2); return DrivesTop + rows * (DriveH + Gap) + 2; } }
        float H { get { return FootY + 28 + Pad; } }
        RectangleF TaskRect { get { return new RectangleF(W - Pad - 128, FootY, 128, 28); } }
        // The Today / Yesterday / Week report (screen time), moved here from the Full monitor's top bar on 2026-12-27.
        RectangleF ReportRect { get { return new RectangleF(Pad, FootY, 128, 28); } }

        protected override SizeF BaseSize { get { return new SizeF(W, H); } }

        protected override void Opened() { }

        // Looked at again just before it opens, so it opens at the right height.
        protected override void Opening() { app.Data.RefreshDrives(true); }

        protected override int PartAt(PointF u) { return TaskRect.Contains(u) ? TaskPart : ReportRect.Contains(u) ? ReportPart : -1; }

        protected override void ClickPart(int part, PointF u)
        {
            if (part == TaskPart) { app.CloseDrawers(); MonitorApp.Open("taskmgr.exe"); }
            else if (part == ReportPart) { app.CloseDrawers(); app.ToggleToday(); }
        }

        protected override void Draw(Graphics g, float k)
        {
            var f = fonts;
            var d = app.Data;
            Gfx.GlassPanel(g, new RectangleF(0.5f * k, 0.5f * k, W * k - k, H * k - k), 18 * k, k, MainWidget.CpuCard, MainWidget.EdgeA, MainWidget.EdgeB, Tint);
            DrawClose(g, k);
            Gfx.Text(g, "System", f.Title, Gfx.Ink, (Pad + 4) * k, (Pad - 3) * k);

            // The clock speed and up time (Mini only: the Full monitor's CPU section already shows both).
            if (!OnFull)
            {
                var cpu = new RectangleF(Pad, Row1, Half, TopH);
                var upTile = new RectangleF(Pad + Half + Gap, Row1, Half, TopH);
                Tile(g, k, cpu, TTeal);
                TileLabel(g, k, cpu, "Clock speed");
                Big(g, d.Ghz > 0 ? d.Ghz.ToString("0.00", CultureInfo.InvariantCulture) : "-", 32 * k, 18 * k, Color.White, (cpu.X + 10) * k, (cpu.Y + 22) * k, (cpu.Width - 20) * k);
                Sub(g, k, cpu, "GHz");
                Tile(g, k, upTile, TViolet);
                TileLabel(g, k, upTile, "Up time");
                var up = d.Uptime;
                Big(g, Uptime(up), 22 * k, 12 * k, Color.White, (upTile.X + 10) * k, (upTile.Y + 26) * k, (upTile.Width - 20) * k);
                Sub(g, k, upTile, "since " + (DateTime.Now - up).ToString("ddd h:mm tt", CultureInfo.CurrentCulture));
            }

            // Memory.
            var mem = new RectangleF(Pad, MemTop, W - 2 * Pad, MemH);
            long used = d.MemUsed, total = d.MemTotal;
            bool known = total > 0;
            double share = known ? used / (double)total : 0;
            Tile(g, k, mem, share >= 0.9 ? TRed : TBlue);
            TileLabel(g, k, mem, "Memory");
            if (known)
            {
                Gfx.Text(g, Math.Round(share * 100) + "% used", f.SmallBold, Color.White, (mem.Right - 10) * k, (mem.Y + 6) * k, StringAlignment.Far);
                Big(g, Fmt.Bytes(used) + " of " + Fmt.Bytes(total), 24 * k, 13 * k, Color.White, (mem.X + 10) * k, (mem.Y + 24) * k, (mem.Width - 20) * k);
                TileBar(g, k, mem, share);
            }
            else Big(g, "Not available", 18 * k, 12 * k, Color.White, (mem.X + 10) * k, (mem.Y + 26) * k, (mem.Width - 20) * k);

            // Drives, two to a row.
            if (drives.Count == 0)
                Gfx.Text(g, "No drives found", f.Small, Gfx.InkSoft, (Pad + 4) * k, DrivesTop * k);
            for (int i = 0; i < drives.Count; i++)
            {
                var dr = drives[i];
                var u = new RectangleF(Pad + i % 2 * (Half + Gap), DrivesTop + i / 2 * (DriveH + Gap), Half, DriveH);
                double full = dr.Total > 0 ? dr.Used / (double)dr.Total : 0;
                Tile(g, k, u, full >= 0.9 ? TRed : DriveColors[i % DriveColors.Length]);
                TileLabel(g, k, u, dr.Name + (string.IsNullOrEmpty(dr.Label) ? "" : "  " + dr.Label));
                Big(g, Fmt.Bytes(dr.Free) + " free", 20 * k, 12 * k, Color.White, (u.X + 10) * k, (u.Y + 24) * k, (u.Width - 20) * k);
                Gfx.TextFit(g, "of " + Fmt.Bytes(dr.Total) + "  ·  " + Math.Round(full * 100) + "% used", f.Tiny, Color.FromArgb(230, 255, 255, 255),
                            (u.X + 10) * k, (u.Y + 52) * k, (u.Width - 20) * k);
                TileBar(g, k, u, full);
            }

            PillButton(g, k, ReportRect, "Daily report", TViolet, hotPart == ReportPart);
            PillButton(g, k, TaskRect, "Task Manager", TTeal, hotPart == TaskPart);
        }

        // A small line along a tile's bottom.
        void Sub(Graphics g, float k, RectangleF u, string text)
        {
            Gfx.TextFit(g, text, fonts.Tiny, Color.FromArgb(230, 255, 255, 255), (u.X + 10) * k, (u.Bottom - 22) * k, (u.Width - 20) * k);
        }

        static string Uptime(TimeSpan t)
        {
            if (t.TotalDays >= 1) return (int)t.TotalDays + "d " + t.Hours + "h " + t.Minutes + "m";
            if (t.TotalHours >= 1) return t.Hours + " h " + t.Minutes + " min";
            return t.Minutes + " min";
        }
    }

    // The weather card's moving sky: every particle's place is worked out from the time t and its index, so
    // nothing is kept between frames. k scales it like the drawer.
    static class Sky
    {
        public static void Draw(Graphics g, WeatherNow n, RectangleF card, PointF sun, double t, float k)
        {
            int c = n.Code;
            bool snow = c >= 71 && c <= 77 || c == 85 || c == 86, storm = c >= 95;
            if (snow) Snow(g, card, t, 30, k);
            else if (c >= 51) Rain(g, card, t, c == 65 || c == 67 || c == 82 || storm ? 46 : c == 63 || c == 66 || c == 81 ? 32 : 20, k);
            else if (c >= 2) Clouds(g, card, t, c >= 45 ? 80 : 55, k);
            else if (n.IsDay) Sun(g, sun, t, k);
            if (!n.IsDay && !storm && c < 51) Stars(g, card, t, k);
            if (c == 1 && n.IsDay) Clouds(g, card, t, 40, k);
            if (storm) Lightning(g, card, t);
        }

        // A steady pseudo-random number in 0..1 for particle i.
        static float Rand(int i, int salt)
        {
            double v = Math.Sin(i * 12.9898 + salt * 78.233) * 43758.5453;
            return (float)(v - Math.Floor(v));
        }

        static float Wrap(double v, float range) { return (float)(v - Math.Floor(v / range) * range); }

        static void Rain(Graphics g, RectangleF card, double t, int count, float k)
        {
            for (int i = 0; i < count; i++)
            {
                float len = (7 + 6 * Rand(i, 1)) * k, speed = (110 + 70 * Rand(i, 2)) * k;
                float fy = Wrap(Rand(i, 3) * card.Height + t * speed, card.Height + len) - len;
                float fx = Wrap(Rand(i, 4) * (card.Width + 30 * k) - fy * 0.25f, card.Width + 30 * k) - 10 * k;
                using (var pen = new Pen(Color.FromArgb(70 + (int)(80 * Rand(i, 5)), 190, 225, 255), 1.2f * k))
                    g.DrawLine(pen, card.X + fx, card.Y + fy, card.X + fx - len * 0.25f, card.Y + fy + len);
            }
        }

        static void Snow(Graphics g, RectangleF card, double t, int count, float k)
        {
            for (int i = 0; i < count; i++)
            {
                float size = (1.6f + 2.2f * Rand(i, 1)) * k, speed = (12 + 18 * Rand(i, 2)) * k;
                float fy = Wrap(Rand(i, 3) * card.Height + t * speed, card.Height + size) - size;
                float fx = Wrap(Rand(i, 4) * card.Width + (float)Math.Sin(t * (0.8 + Rand(i, 5)) + i) * 5 * k, card.Width);
                using (var b = new SolidBrush(Color.FromArgb(150 + (int)(90 * Rand(i, 6)), 255, 255, 255)))
                    g.FillEllipse(b, card.X + fx, card.Y + fy, size, size);
            }
        }

        // Soft cloud puffs drifting slowly to the right.
        static void Clouds(Graphics g, RectangleF card, double t, int alpha, float k)
        {
            for (int i = 0; i < 4; i++)
            {
                float cw = (46 + 20 * Rand(i, 1)) * k, ch = cw * 0.42f;
                float speed = (4 + 4 * Rand(i, 2)) * k;
                float cx = Wrap(Rand(i, 3) * (card.Width + cw) + t * speed, card.Width + cw) - cw;
                float cy = (6 + 60 * Rand(i, 4)) * k;
                using (var b = new SolidBrush(Color.FromArgb(alpha / 2, 255, 255, 255)))
                {
                    g.FillEllipse(b, card.X + cx, card.Y + cy + ch * 0.3f, cw, ch * 0.7f);
                    g.FillEllipse(b, card.X + cx + cw * 0.18f, card.Y + cy, cw * 0.45f, ch * 0.8f);
                    g.FillEllipse(b, card.X + cx + cw * 0.42f, card.Y + cy + ch * 0.1f, cw * 0.4f, ch * 0.7f);
                }
            }
        }

        // A warm glow that breathes behind the sun and rays turning slowly around it.
        static void Sun(Graphics g, PointF at, double t, float k)
        {
            float pulse = (float)(0.5 + 0.5 * Math.Sin(t * 1.6));
            float r = (13 + 3 * pulse) * k;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(at.X - r * 1.8f, at.Y - r * 1.8f, r * 3.6f, r * 3.6f);
                using (var b = new PathGradientBrush(path)
                {
                    CenterColor = Color.FromArgb(90 + (int)(50 * pulse), 255, 220, 110),
                    SurroundColors = new[] { Color.FromArgb(0, 255, 220, 110) },
                })
                    g.FillPath(b, path);
            }
            double turn = t * 0.35;
            using (var pen = new Pen(Color.FromArgb(110, 255, 230, 140), 1.6f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                for (int i = 0; i < 10; i++)
                {
                    double a = turn + i * Math.PI / 5;
                    float r1 = 14 * k, r2 = (i % 2 == 0 ? 22 : 18) * k + 2 * pulse * k;
                    g.DrawLine(pen, at.X + (float)Math.Cos(a) * r1, at.Y + (float)Math.Sin(a) * r1, at.X + (float)Math.Cos(a) * r2, at.Y + (float)Math.Sin(a) * r2);
                }
        }

        static void Stars(Graphics g, RectangleF card, double t, float k)
        {
            for (int i = 0; i < 20; i++)
            {
                float sx = card.X + 6 * k + (card.Width - 12 * k) * Rand(i, 1), sy = card.Y + (4 + 66 * Rand(i, 2)) * k;
                float twinkle = (float)(0.5 + 0.5 * Math.Sin(t * (1.2 + 2 * Rand(i, 3)) + i * 1.7));
                float size = (1 + 1.3f * Rand(i, 4)) * k;
                using (var b = new SolidBrush(Color.FromArgb(50 + (int)(190 * twinkle), 255, 255, 230)))
                    g.FillEllipse(b, sx - size / 2, sy - size / 2, size, size);
            }
        }

        // A double flash every few seconds.
        static void Lightning(Graphics g, RectangleF card, double t)
        {
            float phase = Wrap(t, 6.5f);
            float a = phase < 0.2f ? 1 - phase / 0.2f : phase > 0.3f && phase < 0.45f ? 0.6f * (1 - (phase - 0.3f) / 0.15f) : 0;
            if (a <= 0) return;
            using (var b = new SolidBrush(Color.FromArgb((int)(120 * a), 235, 240, 255))) g.FillRectangle(b, card);
        }
    }
}
