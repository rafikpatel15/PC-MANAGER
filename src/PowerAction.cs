// PC Manager - "when all downloads finish" and the power timer: sleep, hibernate, restart or shut down, after a countdown that can be
// cancelled. One time only: the choice goes back to "do nothing" once it has run (or was cancelled).

using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PCManager
{
    static class PowerAction
    {
        [DllImport("powrprof.dll", SetLastError = true)]
        static extern bool SetSuspendState(bool hibernate, bool force, bool disableWakeEvent);

        public static string Describe(string action)
        {
            switch (action)
            {
                case "sleep": return "go to sleep";
                case "hibernate": return "hibernate";
                case "shutdown": return "shut down";
                case "restart": return "restart";
                default: return "";
            }
        }

        public static void Run(string action)
        {
            try
            {
                if (action == "restart") Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false });
                else if (action == "shutdown") Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
                else if (action == "hibernate") SetSuspendState(true, false, false);
                else if (action == "sleep") SetSuspendState(false, false, false);
            }
            catch (Exception logEx) { Log.Error(logEx); }
        }

        // A small window counting down; returns when it ran the action or was cancelled.
        public static void Countdown(string action, int seconds, Action done, string reason = "All downloads are finished.")
        {
            var f = new CountdownForm(action, seconds, reason);
            f.FormClosed += delegate { done(); };
            f.Show();
            f.Activate();
        }

        sealed class CountdownForm : Form
        {
            readonly string action, reason;
            int left;
            readonly Label text = new Label { AutoSize = false, ForeColor = Theme.Text, Location = new Point(16, 14), Size = new Size(328, 44) };
            readonly Timer timer = new Timer { Interval = 1000 };

            public CountdownForm(string action, int seconds, string reason)
            {
                this.action = action;
                this.reason = reason;
                left = seconds;
                Text = AppInfo.Name;
                Font = new Font("Segoe UI", 9.5F);
                BackColor = Theme.Panel;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = MinimizeBox = false;
                StartPosition = FormStartPosition.CenterScreen;
                ClientSize = new Size(360, 110);
                TopMost = true;
                var cancel = Ui.Btn("Cancel", 90);
                cancel.Location = new Point(16, 68);
                cancel.Click += delegate { timer.Stop(); Close(); };
                var now = Ui.Btn("Do it now", 90);
                now.Location = new Point(114, 68);
                now.Click += delegate { Go(); };
                Controls.AddRange(new Control[] { text, cancel, now });
                CancelButton = cancel;
                Show2();
                timer.Tick += delegate { if (--left <= 0) Go(); else Show2(); };
                timer.Start();
            }

            void Show2() { text.Text = reason + " The PC will " + Describe(action) + " in " + left + " seconds."; }

            void Go() { timer.Stop(); var a = action; Close(); Run(a); }

            protected override void OnFormClosed(FormClosedEventArgs e) { timer.Dispose(); base.OnFormClosed(e); }
        }
    }
}
