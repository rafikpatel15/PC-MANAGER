// PC Manager - Battery health (PC tools, added 2026-12-29 from the user's PC tools image): the
// battery's charge, how worn it is (full charge against the capacity it was made with) and its
// charge cycles, from Windows' battery data in WMI (root\WMI BatteryStaticData,
// BatteryFullChargedCapacity, BatteryCycleCount; root\CIMV2 Win32_Battery). A desktop has none,
// and says so. Full report runs Windows' own `powercfg /batteryreport` and opens it.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Management;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PCManager
{
    sealed class BatteryReading
    {
        public bool Found;
        public string Name = "";
        public int Charge = -1;          // %
        public string Status = "";
        public long Design = -1, Full = -1; // mWh
        public int Cycles = -1;
    }

    static class BatteryInfo
    {
        public static BatteryReading Read()
        {
            var r = new BatteryReading();
            foreach (var o in Query(@"root\CIMV2", "SELECT Name, EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery"))
            {
                r.Found = true;
                r.Name = (o["Name"] as string ?? "Battery").Trim();
                if (o["EstimatedChargeRemaining"] != null) r.Charge = Convert.ToInt32(o["EstimatedChargeRemaining"]);
                int st = o["BatteryStatus"] != null ? Convert.ToInt32(o["BatteryStatus"]) : 0;
                r.Status = st == 2 ? "Plugged in" : st == 1 ? "On battery" : st >= 6 && st <= 9 ? "Charging" : st == 3 ? "Fully charged" : "";
                break;
            }
            if (!r.Found) return r;
            foreach (var o in Query(@"root\WMI", "SELECT DesignedCapacity FROM BatteryStaticData")) { r.Design = Convert.ToInt64(o["DesignedCapacity"]); break; }
            foreach (var o in Query(@"root\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity")) { r.Full = Convert.ToInt64(o["FullChargedCapacity"]); break; }
            foreach (var o in Query(@"root\WMI", "SELECT CycleCount FROM BatteryCycleCount")) { r.Cycles = Convert.ToInt32(o["CycleCount"]); break; }
            return r;
        }

        // The rows of a WMI query, read at once; none when the class isn't there (no battery).
        static List<ManagementBaseObject> Query(string scope, string wql)
        {
            var list = new List<ManagementBaseObject>();
            try
            {
                using (var s = new ManagementObjectSearcher(scope, wql))
                using (var all = s.Get())
                    foreach (var o in all) list.Add(o);
            }
            catch (ManagementException ex) { Log.Info("Battery: " + wql + ": " + ex.Message); } // no battery: the class has no instances or isn't supported
            return list;
        }
    }

    sealed class BatteryHealthWindow : Form
    {
        static BatteryHealthWindow instance;
        readonly ListView list = Ui.List("Reading", "Value");
        readonly Button refresh = Ui.Btn("Refresh", 80), report = Ui.Btn("Full report", 100);
        readonly Label heading = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 13F), ForeColor = Theme.Text, Location = new Point(14, 10) };

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new BatteryHealthWindow();
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
            instance.Fill();
        }

        BatteryHealthWindow()
        {
            Text = "Battery health - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Ui.S(460), Ui.S(320));
            MinimumSize = new Size(Ui.S(380), Ui.S(260));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
            var top = new Panel { Dock = DockStyle.Top, Height = Ui.S(44), BackColor = Theme.Panel };
            top.Controls.Add(heading);
            var bar = Ui.Bar();
            bar.Controls.AddRange(new Control[] { refresh, report });
            Controls.Add(Ui.Box(list, Ui.HGreen)); Controls.Add(top); Controls.Add(bar);
            Ui.Fit(list, Ui.S(170), Ui.S(240));
            refresh.Click += delegate { Fill(); };
            report.Click += delegate { FullReport(); };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        void Fill()
        {
            heading.Text = "Reading the battery...";
            list.Items.Clear();
            Task.Run(() => BatteryInfo.Read()).ContinueWith(t =>
            {
                if (t.IsFaulted) { Log.Error(t.Exception); return; }
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() => Show(t.Result)));
            });
        }

        void Show(BatteryReading r)
        {
            list.BeginUpdate();
            list.Items.Clear();
            report.Enabled = r.Found;
            if (!r.Found)
            {
                heading.Text = "No battery";
                Add("Battery", "None found: this PC runs on mains power");
            }
            else
            {
                double health = r.Design > 0 && r.Full > 0 ? Math.Min(100, r.Full * 100.0 / r.Design) : -1;
                heading.Text = health >= 0 ? "Battery health " + Math.Round(health) + "%" + (health >= 80 ? " · Good" : health >= 60 ? " · Worn" : " · Replace soon") : "Battery";
                Add("Battery", r.Name);
                if (r.Charge >= 0) Add("Charge now", r.Charge + "%" + (r.Status.Length > 0 ? " · " + r.Status : ""));
                if (health >= 0) Add("Health", Math.Round(health) + "% of what it held new");
                if (r.Design > 0) Add("Made to hold", (r.Design / 1000.0).ToString("0.0") + " Wh");
                if (r.Full > 0) Add("Holds now", (r.Full / 1000.0).ToString("0.0") + " Wh");
                if (r.Cycles > 0) Add("Charge cycles", r.Cycles.ToString("N0"));
            }
            list.EndUpdate();
        }

        void Add(string what, string value)
        {
            var it = new ListViewItem(what);
            it.SubItems.Add(value);
            list.Items.Add(it);
        }

        // Windows' own detailed report (every battery, recent use, capacity history) as a web page.
        void FullReport()
        {
            string path = Path.Combine(Path.GetTempPath(), "PCManager-battery-report.html");
            report.Enabled = false;
            Task.Run(() =>
            {
                var psi = new System.Diagnostics.ProcessStartInfo("powercfg.exe", "/batteryreport /output \"" + path + "\"") { CreateNoWindow = true, UseShellExecute = false };
                using (var p = System.Diagnostics.Process.Start(psi)) p.WaitForExit(20000);
            }).ContinueWith(t =>
            {
                if (t.IsFaulted) Log.Error(t.Exception);
                else if (File.Exists(path)) Launch.Run(path);
                if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)(() => report.Enabled = true));
            });
        }
    }
}
