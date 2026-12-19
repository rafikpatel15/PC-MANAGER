using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PCManager
{
    // The Calendar window's month: ‹ month › across the top, weekday initials, then the days, with
    // today ringed, the chosen day filled, and a dot under days for each kind of entry.
    sealed class MonthGrid : Control
    {
        readonly CalendarStore cal;
        DateTime month, selected = DateTime.Today;
        int hot = -1; // the cell under the mouse; -2 / -3 the previous / next arrow
        readonly Font titleFont = new Font("Segoe UI Semibold", 10.5F), dayFont = new Font("Segoe UI", 9.5F),
                      boldFont = new Font("Segoe UI", 9.5F, FontStyle.Bold), smallFont = new Font("Segoe UI", 8F);
        public event Action<DateTime> DayPicked;

        public MonthGrid(CalendarStore cal)
        {
            this.cal = cal;
            month = First(DateTime.Today);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
        }

        static DateTime First(DateTime d) { return new DateTime(d.Year, d.Month, 1); }

        public DateTime Selected
        {
            get { return selected; }
            set { selected = value.Date; month = First(selected); Invalidate(); }
        }

        static DayOfWeek FirstDay { get { return CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek; } }
        DateTime GridStart { get { return month.AddDays(-(((int)month.DayOfWeek - (int)FirstDay + 7) % 7)); } }

        float U { get { return Width / 238f; } }
        RectangleF Prev { get { return new RectangleF(6 * U, 6 * U, 28 * U, 26 * U); } }
        RectangleF Next { get { return new RectangleF(Width - 34 * U, 6 * U, 28 * U, 26 * U); } }

        RectangleF Cell(int i)
        {
            float top = 58 * U, w = (Width - 12 * U) / 7, h = (Height - top - 6 * U) / 6;
            return new RectangleF(6 * U + i % 7 * w, top + i / 7 * h, w, h);
        }

        int HitTest(Point pt)
        {
            if (Prev.Contains(pt)) return -2;
            if (Next.Contains(pt)) return -3;
            for (int i = 0; i < 42; i++)
                if (Cell(i).Contains(pt) && GridStart.AddDays(i).Month == month.Month) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float u = U;
            var center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(g, month.ToString("MMMM yyyy", CultureInfo.CurrentCulture), titleFont,
                Rectangle.Round(new RectangleF(Prev.Right, Prev.Y, Next.X - Prev.Right, Prev.Height)), Theme.Text, center);
            TextRenderer.DrawText(g, "‹", titleFont, Rectangle.Round(Prev), hot == -2 ? Theme.Cyan : Theme.Muted, center);
            TextRenderer.DrawText(g, "›", titleFont, Rectangle.Round(Next), hot == -3 ? Theme.Cyan : Theme.Muted, center);

            var names = CultureInfo.CurrentCulture.DateTimeFormat.ShortestDayNames;
            for (int i = 0; i < 7; i++)
            {
                var c = Cell(i);
                string n = names[((int)FirstDay + i) % 7];
                TextRenderer.DrawText(g, n.Substring(0, Math.Min(2, n.Length)), smallFont, Rectangle.Round(new RectangleF(c.X, 36 * u, c.Width, 18 * u)), Theme.Muted, center);
            }

            var today = DateTime.Today;
            var start = GridStart;
            for (int i = 0; i < 42; i++)
            {
                var d = start.AddDays(i);
                if (d.Month != month.Month) continue;
                var c = Cell(i);
                float r = Math.Min(c.Width, c.Height) / 2 - 2 * u;
                var circle = new RectangleF(c.X + c.Width / 2 - r, c.Y + c.Height / 2 - r, 2 * r, 2 * r);
                bool sel = d == selected;
                if (sel) using (var b = new SolidBrush(Theme.Selected)) g.FillEllipse(b, circle);
                else if (i == hot) using (var b = new SolidBrush(Theme.MenuHover)) g.FillEllipse(b, circle);
                if (d == today) using (var pen = new Pen(MainWidget.DateColor, 1.5f * u)) g.DrawEllipse(pen, circle);
                bool holiday = cal.Has(CalendarItem.Holiday, d);
                var col = sel ? Color.White : holiday ? CalendarStore.HolidayColor : d < today ? Theme.Muted : Theme.Text;
                TextRenderer.DrawText(g, d.Day.ToString(CultureInfo.InvariantCulture), sel || d == today ? boldFont : dayFont,
                    Rectangle.Round(new RectangleF(c.X, c.Y - 2 * u, c.Width, c.Height)), col, center);
                var dots = cal.Dots(d);
                float ds = 3.4f * u, gap = 1.6f * u, total = dots.Count * ds + Math.Max(0, dots.Count - 1) * gap;
                float dx = c.X + c.Width / 2 - total / 2, dy = circle.Bottom - 5 * u;
                foreach (var dc in dots)
                {
                    using (var b = new SolidBrush(dc)) g.FillEllipse(b, dx, dy, ds, ds);
                    dx += ds + gap;
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = HitTest(e.Location);
            Cursor = h != -1 ? Cursors.Hand : Cursors.Default;
            if (h == hot) return;
            hot = h;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot == -1) return;
            hot = -1;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int h = HitTest(e.Location);
            if (h == -2 || h == -3) { month = month.AddMonths(h == -2 ? -1 : 1); hot = HitTest(e.Location); Invalidate(); return; }
            if (h < 0) return;
            selected = GridStart.AddDays(h);
            Invalidate();
            if (DayPicked != null) DayPicked(selected);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            month = month.AddMonths(e.Delta < 0 ? 1 : -1);
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                titleFont.Dispose();
                dayFont.Dispose();
                boldFont.Dispose();
                smallFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
