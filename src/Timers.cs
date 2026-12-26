// PC Manager - timers, Pomodoro and "turn the PC off at...". They live while PC Manager runs
// (a restart clears them). When one ends: a tray note and a chime; the power ones start the
// 60-second countdown that can be cancelled.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PCManager
{
    sealed class TimerItem
    {
        public string Label;
        public DateTime End;
        public string Power = "none";   // none | sleep | hibernate | shutdown
        public bool Pomodoro, Working;  // Pomodoro: 25 min work, 5 min break, again and again
    }

    static class TimerService
    {
        public static readonly List<TimerItem> Items = new List<TimerItem>();
        static MonitorApp app;
        static readonly Timer clock = new Timer { Interval = 1000 };

        public static void Init(MonitorApp a)
        {
            app = a;
            clock.Tick += delegate { Tick(); };
            clock.Start();
        }

        public static void AddMinutes(string label, double minutes, string power = "none")
        {
            Items.Add(new TimerItem { Label = label, End = DateTime.Now.AddMinutes(minutes), Power = power });
        }

        public static void AddAt(string label, DateTime at, string power)
        {
            Items.Add(new TimerItem { Label = label, End = at, Power = power });
        }

        public static void StartPomodoro()
        {
            Items.RemoveAll(t => t.Pomodoro);
            Items.Add(new TimerItem { Label = "Pomodoro: work", End = DateTime.Now.AddMinutes(25), Pomodoro = true, Working = true });
        }

        static void Tick()
        {
            foreach (var t in Items.Where(t => t.End <= DateTime.Now).ToList())
            {
                Chime.Done();
                if (t.Pomodoro)
                {
                    t.Working = !t.Working;
                    t.Label = t.Working ? "Pomodoro: work" : "Pomodoro: break";
                    t.End = DateTime.Now.AddMinutes(t.Working ? 25 : 5);
                    app.Inform("Pomodoro", t.Working ? "Break over. Back to work for 25 minutes." : "Time for a 5 minute break.");
                    continue;
                }
                Items.Remove(t);
                if (t.Power != "none") PowerAction.Countdown(t.Power, 60, delegate { });
                else app.Inform("Timer finished", t.Label);
            }
        }
    }

    sealed class TimersWindow : Form
    {
        static TimersWindow instance;
        readonly ListView list = Ui.List("Timer", "Left", "Ends");
        readonly Timer refresh = new Timer { Interval = 1000 };
        readonly NumericUpDown minutes = new NumericUpDown { Minimum = 1, Maximum = 1440, Value = 10, Width = 60, BackColor = Theme.Card, ForeColor = Theme.Text };
        readonly TextBox label = new TextBox { Width = 140, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        readonly ComboBox then = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, BackColor = Theme.Card, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat };
        readonly DateTimePicker at = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 64 };
        readonly ComboBox atPower = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120, BackColor = Theme.Card, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat };
        static readonly string[] Keys = { "none", "sleep", "hibernate", "shutdown" };
        static readonly string[] Names = { "just tell me", "then sleep", "then hibernate", "then shut down" };

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new TimersWindow();
            instance.Fill();
            if (!instance.Visible) instance.Show();
            instance.Activate();
        }

        TimersWindow()
        {
            Text = "Timers - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 400);
            MinimumSize = new Size(520, 360);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
            then.Items.AddRange(Names); then.SelectedIndex = 0;
            atPower.Items.AddRange(new object[] { "shut down", "sleep", "hibernate" }); atPower.SelectedIndex = 0;
            at.Value = DateTime.Today.AddHours(23);

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 78, Padding = new Padding(12, 8, 8, 0), BackColor = Theme.Panel, WrapContents = true };
            var go = Ui.Btn("Start", 64);
            top.Controls.Add(Ui.Text("Timer for")); top.Controls.Add(minutes); top.Controls.Add(Ui.Text("min   Name")); top.Controls.Add(label); top.Controls.Add(then); top.Controls.Add(go);
            var pomo = Ui.Btn("Start Pomodoro (25 / 5)", 170);
            var goAt = Ui.Btn("Set", 50);
            var line2 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(12, 4, 8, 0), BackColor = Theme.Panel };
            line2.Controls.Add(Ui.Text("At")); line2.Controls.Add(at); line2.Controls.Add(Ui.Text("today (or tomorrow) turn the PC")); line2.Controls.Add(atPower); line2.Controls.Add(goAt);
            var bar = Ui.Bar();
            var stop = Ui.Btn("Cancel selected", 130);
            bar.Controls.AddRange(new Control[] { pomo, stop });
            top.BackColor = line2.BackColor = Theme.Card;
            var setup = new Panel { Dock = DockStyle.Top, Height = top.Height + line2.Height, BackColor = Theme.Card };
            setup.Controls.Add(line2); setup.Controls.Add(top);
            Controls.Add(Ui.Box(list, Ui.HViolet)); Controls.Add(bar); Controls.Add(Ui.Box(setup, Ui.HGold));
            list.MultiSelect = false;
            Ui.Fit(list, 260, 100, 120);

            go.Click += delegate
            {
                string name = label.Text.Trim().Length > 0 ? label.Text.Trim() : minutes.Value + " minute timer";
                TimerService.AddMinutes(name, (double)minutes.Value, Keys[then.SelectedIndex]);
                label.Text = ""; Fill();
            };
            goAt.Click += delegate
            {
                var when = DateTime.Today.Add(at.Value.TimeOfDay);
                if (when <= DateTime.Now) when = when.AddDays(1);
                string key = new[] { "shutdown", "sleep", "hibernate" }[atPower.SelectedIndex];
                // Shut down and sleep are the power timer's (one at a time, shown on the widget, kept over a restart).
                if (key != "hibernate") { PowerTimer.Set(key, when); Close(); return; }
                TimerService.AddAt("PC " + atPower.Text + " at " + when.ToString("ddd HH:mm"), when, key);
                Fill();
            };
            pomo.Click += delegate { TimerService.StartPomodoro(); Fill(); };
            stop.Click += delegate
            {
                if (list.SelectedItems.Count > 0) TimerService.Items.Remove(list.SelectedItems[0].Tag as TimerItem);
                Fill();
            };
            refresh.Tick += delegate { if (Visible) Fill(); };
            VisibleChanged += delegate { if (Visible) refresh.Start(); else refresh.Stop(); };
            FormClosing += (s, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        void Fill()
        {
            var keep = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag : null;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var t in TimerService.Items.OrderBy(t => t.End))
            {
                var left = t.End - DateTime.Now;
                if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                var row = new ListViewItem(t.Label + (t.Power != "none" ? " (" + PowerAction.Describe(t.Power) + ")" : "")) { Tag = t, Selected = t == keep };
                row.SubItems.Add(left.TotalHours >= 1 ? (int)left.TotalHours + ":" + left.Minutes.ToString("00") + ":" + left.Seconds.ToString("00") : left.Minutes + ":" + left.Seconds.ToString("00"));
                row.SubItems.Add(t.End.ToString("HH:mm"));
                list.Items.Add(row);
            }
            list.EndUpdate();
        }
    }
}
