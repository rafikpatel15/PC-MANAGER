// PC Manager - the apps that start with Windows: list them, switch each off or on. It uses the same
// switch Task Manager's Startup tab uses (StartupApproved), so nothing is deleted: turn it back on any time.
// Items under "all users" need administrator rights to change; the list says so.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PCManager
{
    static class StartupItems
    {
        public sealed class Item
        {
            public string Name, Command, Where;
            public bool Enabled, AllUsers;
            public RegistryHive Hive;
            public string ApprovedKey; // StartupApproved\Run or \StartupFolder
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

        public static List<Item> All()
        {
            var list = new List<Item>();
            AddRun(list, Registry.CurrentUser, RegistryHive.CurrentUser, false, "Your sign-in");
            AddRun(list, Registry.LocalMachine, RegistryHive.LocalMachine, true, "All users");
            AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), RegistryHive.CurrentUser, false, "Your Startup folder");
            AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), RegistryHive.LocalMachine, true, "All users' Startup folder");
            return list.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static void AddRun(List<Item> list, RegistryKey root, RegistryHive hive, bool all, string where)
        {
            try
            {
                using (var k = root.OpenSubKey(RunKey))
                {
                    if (k == null) return;
                    foreach (var n in k.GetValueNames())
                        list.Add(new Item { Name = n, Command = Convert.ToString(k.GetValue(n)), Where = where, AllUsers = all, Hive = hive, ApprovedKey = Approved + "Run", Enabled = IsOn(hive, "Run", n) });
                }
            }
            catch (Exception) { }
        }

        static void AddFolder(List<Item> list, string dir, RegistryHive hive, bool all, string where)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir))
                {
                    string name = Path.GetFileName(f);
                    if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new Item { Name = name, Command = f, Where = where, AllUsers = all, Hive = hive, ApprovedKey = Approved + "StartupFolder", Enabled = IsOn(hive, "StartupFolder", name) });
                }
            }
            catch (Exception) { }
        }

        static RegistryKey Base(RegistryHive h) { return RegistryKey.OpenBaseKey(h, RegistryView.Default); }

        static bool IsOn(RegistryHive hive, string sub, string name)
        {
            try
            {
                using (var k = Base(hive).OpenSubKey(Approved + sub))
                {
                    var b = k == null ? null : k.GetValue(name) as byte[];
                    return b == null || b.Length == 0 || (b[0] & 1) == 0; // 02/06 on, 03 off
                }
            }
            catch (Exception) { return true; }
        }

        // Returns null when done, or why not.
        public static string Set(Item it, bool on)
        {
            try
            {
                using (var k = Base(it.Hive).CreateSubKey(it.ApprovedKey))
                {
                    var b = new byte[12];
                    b[0] = (byte)(on ? 2 : 3);
                    if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(b, 4);
                    k.SetValue(it.Name, b, RegistryValueKind.Binary);
                }
                it.Enabled = on;
                return null;
            }
            catch (UnauthorizedAccessException) { return "Windows needs administrator rights to change an item for all users."; }
            catch (System.Security.SecurityException) { return "Windows needs administrator rights to change an item for all users."; }
            catch (Exception ex) { return ex.Message; }
        }
    }

    sealed class StartupWindow : Form
    {
        static StartupWindow instance;
        readonly ListView list = Ui.List("Program", "Starts with Windows", "From", "Command");
        readonly Label note = Ui.Text("", true);

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new StartupWindow();
            instance.Fill();
            if (!instance.Visible) instance.Show();
            instance.Activate();
        }

        StartupWindow()
        {
            Text = "Startup apps - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(760, 440);
            MinimumSize = new Size(560, 300);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
            var bar = Ui.Bar();
            var toggle = Ui.Btn("Turn off / on", 110);
            var find = Ui.Btn("Show file", 90);
            var refresh = Ui.Btn("Refresh", 80);
            bar.Controls.AddRange(new Control[] { toggle, find, refresh });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 28, BackColor = Theme.Panel };
            note.Location = new Point(14, 6);
            note.Text = "Turning an app off here keeps it installed; it just no longer starts with Windows. Takes effect next sign-in.";
            foot.Controls.Add(note);
            list.MultiSelect = false;
            Controls.Add(list); Controls.Add(foot); Controls.Add(bar);
            Ui.Fit(list, 200, 130, 150, 260);
            toggle.Click += delegate { ToggleSelected(); };
            list.DoubleClick += delegate { ToggleSelected(); };
            refresh.Click += delegate { Fill(); };
            find.Click += delegate
            {
                var it = Selected();
                if (it == null) return;
                string path = ExePath(it.Command);
                if (path != null && File.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else MessageBox.Show(this, "Can't find the file for this one.", AppInfo.Name);
            };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        // The program inside a command line: a quoted path, or up to ".exe".
        static string ExePath(string cmd)
        {
            if (string.IsNullOrEmpty(cmd)) return null;
            cmd = cmd.Trim();
            if (cmd.StartsWith("\"")) { int e = cmd.IndexOf('"', 1); return e > 1 ? cmd.Substring(1, e - 1) : null; }
            int x = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return x > 0 ? cmd.Substring(0, x + 4) : cmd;
        }

        StartupItems.Item Selected() { return list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Tag as StartupItems.Item; }

        void ToggleSelected()
        {
            var it = Selected();
            if (it == null) return;
            if (it.Enabled && ExePath(it.Command) != null && ExePath(it.Command).EndsWith("PCManager.exe", StringComparison.OrdinalIgnoreCase) &&
                MessageBox.Show(this, "This is PC Manager itself. Turn off starting it with Windows?", AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            string err = StartupItems.Set(it, !it.Enabled);
            if (err != null) MessageBox.Show(this, err, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Fill();
        }

        void Fill()
        {
            var keep = Selected();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var it in StartupItems.All())
            {
                var row = new ListViewItem(it.Name) { Tag = it, ForeColor = it.Enabled ? Theme.Text : Theme.Muted };
                row.SubItems.Add(it.Enabled ? "On" : "Off");
                row.SubItems.Add(it.Where);
                row.SubItems.Add(it.Command);
                list.Items.Add(row);
                if (keep != null && keep.Name == it.Name && keep.Where == it.Where) row.Selected = true;
            }
            list.EndUpdate();
        }
    }
}
