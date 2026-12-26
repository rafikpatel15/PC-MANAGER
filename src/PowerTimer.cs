// PC Manager - the power timer: shut down, restart or sleep after a while or at a clock time (Power pop-out
// > Timer). One at a time. While it runs, a red pill counts down on the widget's band, the taskbar monitor
// gets its own card and the tray tooltip says it. Ten minutes before, a pop-up in the corner offers Cancel,
// +15 min or "now"; in the last minute the usual 60-second countdown (PowerAction) can still cancel it.
// Kept in power-timer.txt, so it survives a restart of PC Manager; a time that passed while PC Manager
// wasn't running is dropped (with a note), never acted on late.

using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace PCManager
{
    static class PowerTimer
    {
        public static readonly string[] Actions = { "shutdown", "restart", "sleep" };
        public static readonly string[] ActionNames = { "Shut down", "Restart", "Sleep" };

        static MonitorApp app;
        static readonly Timer clock = new Timer { Interval = 1000 };
        static WarningForm warning;
        static bool warned;

        public static string Action { get; private set; }   // null: no timer
        public static DateTime End { get; private set; }
        public static DateTime SetAt { get; private set; }
        public static bool Active { get { return Action != null; } }
        public static TimeSpan Left { get { var l = End - DateTime.Now; return l < TimeSpan.Zero ? TimeSpan.Zero : l; } }

        static string FilePath { get { return Path.Combine(Settings.Folder, "power-timer.txt"); } }

        public static void Init(MonitorApp a)
        {
            app = a;
            Load();
            clock.Tick += delegate { Tick(); };
            clock.Start();
        }

        public static void Set(string action, DateTime end)
        {
            if (Array.IndexOf(Actions, action) < 0) return;
            Action = action;
            End = end;
            SetAt = DateTime.Now;
            warned = Left.TotalMinutes <= 10.5; // set for 10 minutes or less: no separate warning
            CloseWarning();
            Save();
            Changed();
        }

        public static void SetIn(string action, TimeSpan after) { Set(action, DateTime.Now.Add(after)); }

        // The next time the clock shows that time of day (today, or tomorrow if it has passed).
        public static DateTime NextAt(TimeSpan timeOfDay)
        {
            var when = DateTime.Today.Add(timeOfDay);
            if (when <= DateTime.Now.AddSeconds(30)) when = when.AddDays(1);
            return when;
        }

        public static void Cancel()
        {
            if (!Active) return;
            Action = null;
            CloseWarning();
            Save();
            Changed();
        }

        public static void Extend(int minutes)
        {
            if (!Active) return;
            End = (End < DateTime.Now ? DateTime.Now : End).AddMinutes(minutes);
            warned = Left.TotalMinutes <= 10.5;
            CloseWarning();
            Save();
            Changed();
        }

        static void Changed()
        {
            if (app == null) return;
            try { app.Face.Render(); } catch (Exception logEx) { Log.Error(logEx); }
        }

        // ---- words ----
        public static string Name(string action) { int i = Array.IndexOf(Actions, action); return i < 0 ? "" : ActionNames[i]; }

        // "Shuts down in", "Restarts in", "Sleeps in".
        public static string Verb { get { return Action == "restart" ? "Restarts in" : Action == "sleep" ? "Sleeps in" : "Shuts down in"; } }
        static string Infinitive(string action) { return action == "restart" ? "restart" : action == "sleep" ? "go to sleep" : "shut down"; }

        // 1:24:37, or 9:58 under an hour.
        public static string Clock(TimeSpan t)
        {
            return t.TotalHours >= 1 ? (int)t.TotalHours + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00")
                : t.Minutes + ":" + t.Seconds.ToString("00");
        }

        public static string LongText { get { return Active ? Verb + " " + Clock(Left) : ""; } }

        // The tray tooltip's first line.
        public static string TrayLine { get { return Active ? "\u23FB " + LongText : null; } }

        // ---- running ----
        static void Tick()
        {
            if (!Active) return;
            var left = Left;
            if (!warned && left.TotalMinutes <= 10)
            {
                warned = true;
                ShowWarning();
            }
            if (left.TotalSeconds <= 60)
            {
                // The last minute is the usual countdown, which can still be cancelled.
                string action = Action;
                int seconds = Math.Max(1, (int)Math.Round(left.TotalSeconds));
                Action = null;
                CloseWarning();
                Save();
                Changed();
                PowerAction.Countdown(action, seconds, delegate { }, "The timer is up.");
            }
        }

        static void ShowWarning()
        {
            CloseWarning();
            warning = new WarningForm();
            warning.FormClosed += delegate { warning = null; };
            warning.Show();
        }

        static void CloseWarning()
        {
            var w = warning;
            warning = null;
            if (w != null && !w.IsDisposed) w.Close();
        }

        // Now, without waiting (the warning's button): Settings are saved first.
        public static void RunNow()
        {
            string action = Action;
            Action = null;
            CloseWarning();
            Save();
            Changed();
            if (action == null) return;
            try { app.Settings.Save(); } catch (Exception logEx) { Log.Error(logEx); }
            PowerAction.Run(action);
        }

        // ---- the file ----
        static void Save()
        {
            if (Settings.ReadOnly) return;
            try
            {
                if (!Active) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
                File.WriteAllText(FilePath, Action + "|" + End.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) + "|" + SetAt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
            }
            catch (Exception logEx) { Log.Error(logEx); }
        }

        static void Load()
        {
            try
            {
                if (Settings.ReadOnly || !File.Exists(FilePath)) return;
                var parts = File.ReadAllText(FilePath).Trim().Split('|');
                DateTime end, at;
                if (parts.Length < 2 || Array.IndexOf(Actions, parts[0]) < 0
                    || !DateTime.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out end)) { File.Delete(FilePath); return; }
                end = end.ToLocalTime();
                if (end <= DateTime.Now.AddSeconds(30))
                {
                    File.Delete(FilePath);
                    app.Inform("Power timer", "The timer to " + Infinitive(parts[0]) + " at " + end.ToString("t") + " ran out while PC Manager was closed, so it was dropped.");
                    return;
                }
                Action = parts[0];
                End = end;
                SetAt = parts.Length > 2 && DateTime.TryParse(parts[2], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out at) ? at.ToLocalTime() : DateTime.Now;
                warned = Left.TotalMinutes <= 10.5;
            }
            catch (Exception logEx) { Log.Error(logEx); }
        }

        // ---- the pill's menu (widget, Full face) ----
        public static void ShowMenu(Control owner, Point at, Action openPower)
        {
            var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false };
            if (Active)
            {
                menu.Items.Add(new ToolStripMenuItem(LongText + " (at " + End.ToString("t") + ")") { Enabled = false });
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(new ToolStripMenuItem("Cancel the timer", null, delegate { Cancel(); }));
                menu.Items.Add(new ToolStripMenuItem("+15 min", null, delegate { Extend(15); }));
                menu.Items.Add(new ToolStripMenuItem("+1 hour", null, delegate { Extend(60); }));
                menu.Items.Add(new ToolStripMenuItem("Change...", null, delegate { TimerForm.ShowWindow(Action); }));
            }
            if (openPower != null)
            {
                if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(new ToolStripMenuItem("Sleep, restart or shut down...", null, delegate { openPower(); }));
            }
            menu.Closed += delegate { if (menu.IsHandleCreated) menu.BeginInvoke((Action)menu.Dispose); };
            menu.Show(owner, at);
        }

        // ---- ten minutes before: the pop-up in the bottom-right corner ----
        sealed class WarningForm : Form
        {
            readonly Label title = new Label { AutoSize = false, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 11.5F), BackColor = Color.Transparent };
            readonly Label note = new Label { AutoSize = false, ForeColor = Theme.Muted, BackColor = Color.Transparent };
            readonly Label clockText = new Label { AutoSize = false, ForeColor = Color.FromArgb(255, 120, 130), Font = new Font("Segoe UI", 18F, FontStyle.Bold), TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent };
            readonly Timer timer = new Timer { Interval = 500 };

            public WarningForm()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                TopMost = true;
                StartPosition = FormStartPosition.Manual;
                BackColor = Color.FromArgb(24, 27, 38);
                Font = new Font("Segoe UI", 9F);
                ClientSize = new Size(Ui.S(400), Ui.S(150));
                Text = "Power timer";
                int pad = Ui.S(20);
                title.SetBounds(pad, Ui.S(14), ClientSize.Width - pad - Ui.S(12), Ui.S(26));
                note.SetBounds(pad, Ui.S(42), ClientSize.Width - pad * 2, Ui.S(20));
                clockText.SetBounds(ClientSize.Width - Ui.S(130) - Ui.S(14), Ui.S(58), Ui.S(130), Ui.S(36));
                var cancel = Ui.Btn("Cancel", 90);
                var more = Ui.Btn("+15 min", 90);
                var now = Ui.Btn(PowerTimer.Name(Action) + " now", 120);
                now.BackColor = Theme.Selected;
                var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Color.Transparent, AutoSize = false };
                buttons.SetBounds(pad, ClientSize.Height - Ui.S(46), ClientSize.Width - pad - Ui.S(10), Ui.S(36));
                buttons.Controls.AddRange(new Control[] { cancel, more, now });
                Controls.AddRange(new Control[] { title, note, clockText, buttons });
                cancel.Click += delegate { PowerTimer.Cancel(); };
                more.Click += delegate { Extend(15); };
                now.Click += delegate { RunNow(); };
                Show2();
                timer.Tick += delegate { Show2(); };
                timer.Start();
                var wa = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(wa.Right - Width - Ui.S(12), wa.Bottom - Height - Ui.S(12));
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                Glassy.Round(Handle, Color.FromArgb(226, 60, 72));
            }

            void Show2()
            {
                if (!Active) return;
                var left = PowerTimer.Left;
                int min = (int)Math.Ceiling(left.TotalMinutes);
                title.Text = "Your PC will " + Infinitive(Action) + " in " + min + " minute" + (min == 1 ? "" : "s");
                note.Text = "Save your work. Timer set at " + SetAt.ToString("t") + (Action == "sleep" ? "; your apps stay open." : ".");
                clockText.Text = Clock(left);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using (var b = new SolidBrush(Color.FromArgb(226, 60, 72))) e.Graphics.FillRectangle(b, 0, 0, Ui.S(5), ClientSize.Height);
            }

            protected override void OnFormClosed(FormClosedEventArgs e) { timer.Dispose(); base.OnFormClosed(e); }
        }

        // ---- "Custom..." and "At a time...": a small window ----
        public sealed class TimerForm : Form
        {
            static TimerForm instance;
            readonly ComboBox what = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120, BackColor = Theme.Card, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat };
            readonly RadioButton inRadio = new RadioButton { Text = "In", AutoSize = true, Checked = true, ForeColor = Theme.Text };
            readonly RadioButton atRadio = new RadioButton { Text = "At", AutoSize = true, ForeColor = Theme.Text };
            readonly NumericUpDown hours = new NumericUpDown { Minimum = 0, Maximum = 48, Value = 1, Width = 52, BackColor = Theme.Card, ForeColor = Theme.Text };
            readonly NumericUpDown minutes = new NumericUpDown { Minimum = 0, Maximum = 59, Value = 0, Width = 52, BackColor = Theme.Card, ForeColor = Theme.Text };
            readonly DateTimePicker at = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern, ShowUpDown = true, Width = 100 };

            public static void ShowWindow(string action = null, bool clock = false)
            {
                if (instance == null || instance.IsDisposed) instance = new TimerForm();
                instance.what.SelectedIndex = Math.Max(0, Array.IndexOf(Actions, action ?? Action ?? "shutdown"));
                (clock ? instance.atRadio : instance.inRadio).Checked = true;
                if (!instance.Visible) instance.Show();
                instance.Activate();
            }

            TimerForm()
            {
                Text = "Power timer - " + AppInfo.Name;
                Font = new Font("Segoe UI", 9.5F);
                BackColor = Theme.Panel; ForeColor = Theme.Text;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = MinimizeBox = false;
                StartPosition = FormStartPosition.CenterScreen;
                TopMost = true;
                AutoScaleMode = AutoScaleMode.Dpi;
                try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
                what.Items.AddRange(ActionNames);
                what.SelectedIndex = 0;
                at.Value = DateTime.Today.AddHours(DateTime.Now.Hour + 1);
                var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(Ui.S(16), Ui.S(14), Ui.S(16), Ui.S(8)), ColumnCount = 1, AutoSize = true };
                var row1 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
                row1.Controls.Add(Ui.Text("Then")); row1.Controls.Add(what);
                var row2 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
                row2.Controls.Add(inRadio); row2.Controls.Add(hours); row2.Controls.Add(Ui.Text("h")); row2.Controls.Add(minutes); row2.Controls.Add(Ui.Text("min"));
                var row3 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
                row3.Controls.Add(atRadio); row3.Controls.Add(at); row3.Controls.Add(Ui.Text("(today, or tomorrow if it has passed)", true));
                var row4 = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Padding = new Padding(0, Ui.S(10), 0, 0) };
                var start = Ui.Btn("Start", 90); start.BackColor = Theme.Selected;
                var close = Ui.Btn("Close", 80);
                row4.Controls.Add(start); row4.Controls.Add(close);
                grid.Controls.Add(row1); grid.Controls.Add(row2); grid.Controls.Add(row3); grid.Controls.Add(row4);
                Controls.Add(grid);
                AutoSize = true;
                AutoSizeMode = AutoSizeMode.GrowAndShrink;
                hours.ValueChanged += delegate { inRadio.Checked = true; };
                minutes.ValueChanged += delegate { inRadio.Checked = true; };
                at.ValueChanged += delegate { atRadio.Checked = true; };
                start.Click += delegate
                {
                    string action = Actions[Math.Max(0, what.SelectedIndex)];
                    if (inRadio.Checked)
                    {
                        var span = new TimeSpan((int)hours.Value, (int)minutes.Value, 0);
                        if (span.TotalMinutes < 1) { MessageBox.Show(this, "Pick at least one minute.", AppInfo.Name); return; }
                        SetIn(action, span);
                    }
                    else Set(action, NextAt(at.Value.TimeOfDay));
                    app.Inform("Power timer", "The PC will " + Infinitive(action) + " at " + End.ToString("t") + (End.Date != DateTime.Today ? " tomorrow" : "") + ".");
                    Close();
                };
                close.Click += delegate { Close(); };
                CancelButton = close;
                AcceptButton = start;
            }

            protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }
        }
    }

    // Windows 11 rounded corners and a coloured edge on a borderless window (ignored on older Windows).
    static class Glassy
    {
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void Round(IntPtr handle, Color edge)
        {
            try
            {
                int round = 2, c = ColorTranslator.ToWin32(edge);
                DwmSetWindowAttribute(handle, 33, ref round, 4);
                DwmSetWindowAttribute(handle, 34, ref c, 4);
            }
            catch (Exception logEx) { Log.Error(logEx); }
        }
    }
}
