// PC Manager - "when this happens, do that" rules. Checked once a second by the app. Each rule fires
// once when its trigger turns true (not while it stays true). Rules live in rules.json in the
// settings folder, so Export settings carries them.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace PCManager
{
    sealed class AutoRule
    {
        public bool On = true;
        public string When = "onbattery", WhenArg = "", Do = "note", DoArg = "";
    }

    static class AutoActions
    {
        public static readonly string[] WhenKeys = { "onbattery", "onac", "appstart", "appstop", "netlost", "netback", "output" };
        public static readonly string[] WhenNames = { "The PC runs on battery", "The PC is plugged in", "An app starts (name)", "An app closes (name)", "The internet is lost", "The internet is back", "Sound output changes to (part of its name)" };
        public static readonly string[] DoKeys = { "note", "pausedl", "resumedl", "mute", "unmute", "volume", "brightness", "run", "sleep" };
        public static readonly string[] DoNames = { "Show a note (text)", "Pause all downloads", "Resume downloads", "Mute the PC", "Unmute the PC", "Set the volume (0-100)", "Set the screen brightness (0-100)", "Run a program (path)", "Sleep the PC (60 s countdown)" };

        public static List<AutoRule> Rules = new List<AutoRule>();
        static string FilePath { get { return Path.Combine(Settings.Folder, "rules.json"); } }

        public static string WhenText(AutoRule r)
        {
            int i = Array.IndexOf(WhenKeys, r.When);
            string t = i < 0 ? r.When : WhenNames[i];
            int p = t.IndexOf(" (");
            if (p > 0) t = t.Substring(0, p);
            return r.WhenArg.Length > 0 ? t + ": " + r.WhenArg : t;
        }

        public static string DoText(AutoRule r)
        {
            int i = Array.IndexOf(DoKeys, r.Do);
            string t = i < 0 ? r.Do : DoNames[i];
            int p = t.IndexOf(" (");
            if (p > 0) t = t.Substring(0, p);
            return r.DoArg.Length > 0 ? t + ": " + r.DoArg : t;
        }

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    Rules = new JavaScriptSerializer().Deserialize<List<AutoRule>>(File.ReadAllText(FilePath, Encoding.UTF8)) ?? new List<AutoRule>();
            }
            catch (Exception) { Rules = new List<AutoRule>(); }
        }

        public static void Save()
        {
            if (Settings.ReadOnly) return;
            try
            {
                Directory.CreateDirectory(Settings.Folder);
                File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(Rules), new UTF8Encoding(false));
            }
            catch (Exception logEx) { Log.Error(logEx); }
        }

        // ---- the engine
        static bool? wasOnAc, wasNetUp;
        static string wasOutput;
        static HashSet<string> wasApps;
        static int tick;

        public static void Tick(MonitorApp app)
        {
            if (Rules.Count == 0) { wasApps = null; return; }
            var fired = new List<string>(); // trigger keys that just became true, with the argument after '|'
            var d = app.Data;
            if (wasOnAc.HasValue && wasOnAc.Value != d.OnAc && d.HasBattery) fired.Add(d.OnAc ? "onac|" : "onbattery|");
            wasOnAc = d.OnAc;
            bool netUp = d.PingFails < 3;
            if (d.PingKnown)
            {
                if (wasNetUp.HasValue && wasNetUp.Value != netUp) fired.Add(netUp ? "netback|" : "netlost|");
                wasNetUp = netUp;
            }
            string output = d.Audio.Available ? d.Audio.DeviceName : null;
            if (wasOutput != null && output != null && output != wasOutput) fired.Add("output|" + output);
            if (output != null) wasOutput = output;
            if (tick++ % 3 == 0 && Rules.Any(r => r.On && (r.When == "appstart" || r.When == "appstop")))
            {
                var now = new HashSet<string>();
                foreach (var p in Process.GetProcesses())
                    using (p) { try { now.Add(p.ProcessName.ToLowerInvariant()); } catch (Exception logEx) { Log.Error(logEx); } }
                if (wasApps != null)
                {
                    foreach (var n in now.Except(wasApps)) fired.Add("appstart|" + n);
                    foreach (var n in wasApps.Except(now)) fired.Add("appstop|" + n);
                }
                wasApps = now;
            }
            foreach (var f in fired)
            {
                int bar = f.IndexOf('|');
                string key = f.Substring(0, bar), arg = f.Substring(bar + 1);
                foreach (var r in Rules.Where(r => r.On && r.When == key).ToList())
                {
                    string want = (r.WhenArg ?? "").Trim().ToLowerInvariant();
                    if (want.EndsWith(".exe")) want = want.Substring(0, want.Length - 4);
                    if (want.Length > 0 && arg.ToLowerInvariant().IndexOf(want, StringComparison.Ordinal) < 0) continue;
                    if (want.Length == 0 && (key == "appstart" || key == "appstop" || key == "output")) continue;
                    if ((key == "appstart" || key == "appstop") && arg.ToLowerInvariant() != want) continue;
                    try { Run(app, r); }
                    catch (Exception ex) { app.Inform("Auto action failed", AutoActions.DoText(r) + ": " + ex.Message); }
                }
            }
        }

        static void Run(MonitorApp app, AutoRule r)
        {
            int n;
            switch (r.Do)
            {
                case "note": app.Inform("Auto action", r.DoArg.Length > 0 ? r.DoArg : WhenText(r)); break;
                case "pausedl": if (app.Downloads != null) app.Downloads.PauseAll(); break;
                case "resumedl": if (app.Downloads != null) app.Downloads.StartAll(); break;
                case "mute": if (!app.Data.Audio.Muted) app.Data.Audio.ToggleMute(); break;
                case "unmute": if (app.Data.Audio.Muted) app.Data.Audio.ToggleMute(); break;
                case "volume": if (int.TryParse(r.DoArg, out n)) app.Data.Audio.SetVolume(Math.Max(0, Math.Min(100, n)) / 100f); break;
                case "brightness": if (int.TryParse(r.DoArg, out n)) SetBrightness(Math.Max(0, Math.Min(100, n))); break;
                case "run": if (r.DoArg.Length > 0) Process.Start(new ProcessStartInfo(r.DoArg) { UseShellExecute = true }); break;
                case "sleep": PowerAction.Countdown("sleep", 60, delegate { }); break;
            }
        }

        // Laptop screens only (desktop monitors don't answer to Windows for this).
        static void SetBrightness(int percent)
        {
            using (var s = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorBrightnessMethods"))
                foreach (ManagementObject m in s.Get()) m.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)percent });
        }
    }

    sealed class AutoActionsWindow : Form
    {
        static AutoActionsWindow instance;
        readonly ListView list = Ui.List("On", "When", "Do");

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new AutoActionsWindow();
            instance.Fill();
            if (!instance.Visible) instance.Show();
            instance.Activate();
        }

        AutoActionsWindow()
        {
            Text = "Auto actions - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(700, 400);
            MinimumSize = new Size(560, 300);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
            var bar = Ui.Bar();
            var add = Ui.Btn("Add rule", 90); var edit = Ui.Btn("Edit", 70); var on = Ui.Btn("On / off", 80); var del = Ui.Btn("Delete", 76);
            bar.Controls.AddRange(new Control[] { add, edit, on, del });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 28, BackColor = Theme.Panel };
            var note = Ui.Text("A rule runs once when its \"when\" starts to be true. Example: plugged in -> resume downloads.", true);
            note.Location = new Point(14, 6); foot.Controls.Add(note);
            list.MultiSelect = false;
            Controls.Add(Ui.Box(list, Ui.HOrange)); Controls.Add(foot); Controls.Add(bar);
            Ui.Fit(list, 50, 300, 300);
            add.Click += delegate { var r = new AutoRule(); if (RuleForm.Edit(this, r)) { AutoActions.Rules.Add(r); AutoActions.Save(); Fill(); } };
            edit.Click += delegate { EditSelected(); };
            list.DoubleClick += delegate { EditSelected(); };
            on.Click += delegate { var r = Selected(); if (r != null) { r.On = !r.On; AutoActions.Save(); Fill(); } };
            del.Click += delegate { var r = Selected(); if (r != null) { AutoActions.Rules.Remove(r); AutoActions.Save(); Fill(); } };
            FormClosing += (s, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        AutoRule Selected() { return list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Tag as AutoRule; }

        void EditSelected() { var r = Selected(); if (r != null && RuleForm.Edit(this, r)) { AutoActions.Save(); Fill(); } }

        void Fill()
        {
            var keep = Selected();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var r in AutoActions.Rules)
            {
                var row = new ListViewItem(r.On ? "On" : "Off") { Tag = r, Selected = r == keep, ForeColor = r.On ? Theme.Text : Theme.Muted };
                row.SubItems.Add(AutoActions.WhenText(r)); row.SubItems.Add(AutoActions.DoText(r));
                list.Items.Add(row);
            }
            list.EndUpdate();
        }
    }

    static class RuleForm
    {
        public static bool Edit(IWin32Window owner, AutoRule r)
        {
            using (var f = new Form { Text = "Auto action", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(440, 190), MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = Theme.Panel, ForeColor = Theme.Text, Font = new Font("Segoe UI", 9F) })
            {
                Func<int, ComboBox> combo = y => new ComboBox { Location = new Point(12, y), Width = 416, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Card, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat };
                Func<int, TextBox> text = y => new TextBox { Location = new Point(12, y), Width = 416, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
                var when = combo(28); when.Items.AddRange(AutoActions.WhenNames); when.SelectedIndex = Math.Max(0, Array.IndexOf(AutoActions.WhenKeys, r.When));
                var whenArg = text(54); whenArg.Text = r.WhenArg;
                var doo = combo(98); doo.Items.AddRange(AutoActions.DoNames); doo.SelectedIndex = Math.Max(0, Array.IndexOf(AutoActions.DoKeys, r.Do));
                var doArg = text(124); doArg.Text = r.DoArg;
                var ok = Ui.Btn("Save", 80); ok.Location = new Point(264, 154); ok.DialogResult = DialogResult.OK;
                var cancel = Ui.Btn("Cancel", 80); cancel.Location = new Point(348, 154); cancel.DialogResult = DialogResult.Cancel;
                f.Controls.AddRange(new Control[] { Ui.Text("When"), when, whenArg, Ui.Text("Do"), doo, doArg, ok, cancel });
                f.Controls[0].Location = new Point(12, 8); f.Controls[3].Location = new Point(12, 80);
                f.AcceptButton = ok; f.CancelButton = cancel;
                if (f.ShowDialog(owner) != DialogResult.OK) return false;
                r.When = AutoActions.WhenKeys[when.SelectedIndex]; r.WhenArg = whenArg.Text.Trim();
                r.Do = AutoActions.DoKeys[doo.SelectedIndex]; r.DoArg = doArg.Text.Trim();
                return true;
            }
        }
    }
}
