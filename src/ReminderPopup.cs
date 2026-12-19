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
    // Due reminders: a small window at the bottom right of the screen, above everything but not
    // taking the focus, with a chime. Snooze brings them back in 10 minutes; Dismiss marks them done.
    class ReminderPopup : Form
    {
        readonly MonitorApp app;
        readonly List<CalendarItem> items = new List<CalendarItem>();
        readonly Label title, body;
        readonly Button open, snooze, dismiss;
        const int Wide = 330, Pad = 16;

        public ReminderPopup(MonitorApp app)
        {
            this.app = app;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = true; // a taskbar button too, so it isn't missed
            TopMost = true;
            Text = "Reminder";
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            Font = new Font("Segoe UI", 9.5F);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }

            title = new Label { Text = "REMINDER", AutoSize = true, Font = new Font("Segoe UI Semibold", 10F), ForeColor = Theme.Amber, Location = new Point(app.S(Pad), app.S(12)) };
            body = new Label { AutoSize = false, Location = new Point(app.S(Pad), app.S(38)), ForeColor = Theme.Text, UseMnemonic = false };
            open = SettingsForm.DarkButton("Open calendar", Point.Empty, new Size(app.S(104), app.S(28)));
            snooze = SettingsForm.DarkButton("Snooze 10 min", Point.Empty, new Size(app.S(100), app.S(28)));
            dismiss = SettingsForm.DarkButton("Dismiss", Point.Empty, new Size(app.S(78), app.S(28)));
            open.Click += delegate { if (items.Count > 0) app.OpenCalendar(items[0].When.Date, null, false); };
            snooze.Click += delegate { Snooze(); };
            dismiss.Click += delegate { Dismiss(); };
            Controls.AddRange(new Control[] { title, body, open, snooze, dismiss });
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Amber, 1f)) e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        public void Add(List<CalendarItem> due)
        {
            foreach (var i in due)
            {
                i.Showing = true;
                items.Add(i);
            }
            Arrange();
            if (!Visible) Show();
            System.Media.SystemSounds.Exclamation.Play();
        }

        void Arrange()
        {
            var today = DateTime.Today;
            var lines = items.Select(i =>
                (i.When.Date == today ? "" : i.When.ToString("ddd d MMM", CultureInfo.CurrentCulture) + ", ") + Fmt.Time(i.When) + "    " + i.Text);
            body.Text = string.Join("\n\n", lines);
            title.Text = items.Count == 1 ? "REMINDER" : items.Count + " REMINDERS";
            int w = app.S(Wide), textW = w - 2 * app.S(Pad);
            var size = TextRenderer.MeasureText(body.Text, body.Font, new Size(textW - app.S(12), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
            body.Size = new Size(textW, Math.Min(size.Height + app.S(8), app.S(320)));
            int by = body.Bottom + app.S(14);
            dismiss.Location = new Point(w - app.S(Pad) - dismiss.Width, by);
            snooze.Location = new Point(dismiss.Left - app.S(8) - snooze.Width, by);
            open.Location = new Point(app.S(Pad), by);
            ClientSize = new Size(w, by + dismiss.Height + app.S(14));
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - app.S(12), wa.Bottom - Height - app.S(12));
            Invalidate();
        }

        void Snooze()
        {
            var until = DateTime.Now.AddMinutes(10);
            foreach (var i in items) { i.Snooze = until; i.Showing = false; }
            items.Clear();
            Hide();
        }

        void Dismiss()
        {
            var now = DateTime.Now;
            foreach (var i in items)
            {
                if (i.When <= now) i.Done = true; // unless it was moved to a later time meanwhile
                i.Showing = false;
            }
            items.Clear();
            Hide();
            app.Calendar.Save();
        }

        // Alt+F4 counts as Snooze, so a reminder is never lost by closing the window.
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (items.Count > 0) Snooze();
            base.OnFormClosing(e);
        }
    }
}
