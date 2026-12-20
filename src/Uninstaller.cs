// PC Manager - Uninstaller: the installed apps (the same list as Windows' Installed apps, from the
// Uninstall keys), with size and install date. Uninstall runs the app's own uninstaller; once its entry is
// gone, PC Manager looks for what it left behind: folders named after the app (Program Files, AppData,
// ProgramData) and registry keys (Software\<publisher>\<app>). Only exact name matches are offered, never
// shared folders; folders go to the Recycle Bin and registry keys are backed up to a .reg file first.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PCManager
{
    sealed class InstalledApp
    {
        public string Name, Publisher, Version, Uninstall, Location, Key, ProductCode;
        public RegistryHive Hive;
        public long SizeKB;
        public DateTime? Installed;
        public bool Msi;
    }

    static class Installed
    {
        const string Path64 = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", Path32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

        public static List<InstalledApp> List()
        {
            var all = new List<InstalledApp>();
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (var path in new[] { Path64, Path32 })
                {
                    try
                    {
                        using (var root = RegTools.Root(hive).OpenSubKey(path))
                        {
                            if (root == null) continue;
                            foreach (var sub in root.GetSubKeyNames())
                            {
                                try { using (var k = root.OpenSubKey(sub)) { var a = Read(k, hive, path + "\\" + sub, sub); if (a != null) all.Add(a); } }
                                catch (Exception ex) { Log.Error(ex); }
                            }
                        }
                    }
                    catch (Exception ex) { Log.Error(ex); }
                }
            // The same app can be listed twice (per-user and all users, or 32- and 64-bit): keep one.
            return all.GroupBy(a => a.Name.ToLowerInvariant() + "|" + (a.Version ?? "")).Select(g => g.First())
                      .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static InstalledApp Read(RegistryKey k, RegistryHive hive, string path, string sub)
        {
            if (k == null) return null;
            string name = RegTools.Str(k, "DisplayName");
            if (string.IsNullOrWhiteSpace(name)) return null;
            if (Convert.ToInt32(k.GetValue("SystemComponent", 0)) == 1) return null;
            if (!string.IsNullOrEmpty(RegTools.Str(k, "ParentKeyName"))) return null; // an update of another app
            string release = RegTools.Str(k, "ReleaseType") ?? "";
            if (release.IndexOf("update", StringComparison.OrdinalIgnoreCase) >= 0 || release.IndexOf("hotfix", StringComparison.OrdinalIgnoreCase) >= 0) return null;
            string un = RegTools.Str(k, "UninstallString");
            bool msi = Convert.ToInt32(k.GetValue("WindowsInstaller", 0)) == 1;
            if (string.IsNullOrWhiteSpace(un) && !msi) return null;
            var a = new InstalledApp
            {
                Name = name.Trim(), Publisher = (RegTools.Str(k, "Publisher") ?? "").Trim(), Version = RegTools.Str(k, "DisplayVersion") ?? "",
                Uninstall = un, Location = (RegTools.Str(k, "InstallLocation") ?? "").Trim().Trim('"'), Hive = hive,
                Key = RegTools.Long(hive) + "\\" + path, Msi = msi, ProductCode = RegTools.IsGuid(sub) ? sub : null,
            };
            try { a.SizeKB = Convert.ToInt64(k.GetValue("EstimatedSize", 0L)); } catch (Exception ex) { Log.Error(ex); }
            DateTime d;
            string date = RegTools.Str(k, "InstallDate") ?? "";
            if (DateTime.TryParseExact(date, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) a.Installed = d;
            return a;
        }

        public static bool StillThere(InstalledApp a) { return RegTools.KeyExists(a.Key); }

        // The command that removes it: msiexec /x for Windows Installer apps, else its own uninstall line.
        public static ProcessStartInfo Command(InstalledApp a)
        {
            string un = (a.Uninstall ?? "").Trim();
            if (a.Msi && a.ProductCode != null && (un.Length == 0 || un.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0))
                return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), "/x " + a.ProductCode) { UseShellExecute = true };
            string exe, args = "";
            if (un.StartsWith("\""))
            {
                int end = un.IndexOf('"', 1);
                exe = end > 0 ? un.Substring(1, end - 1) : un.Trim('"');
                args = end > 0 ? un.Substring(end + 1).Trim() : "";
            }
            else
            {
                int ext = un.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (ext > 0) { exe = un.Substring(0, ext + 4); args = un.Substring(ext + 4).Trim(); }
                else exe = un;
            }
            return new ProcessStartInfo(Environment.ExpandEnvironmentVariables(exe), args) { UseShellExecute = true };
        }

        // ---- what an app left behind ---------------------------------------------------------------
        public sealed class Leftover { public string What, Path; public bool IsKey; public long Size; public bool Ticked = true; }

        static readonly HashSet<string> Shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Microsoft", "Windows", "Common Files", "Microsoft Corporation", "Intel", "Intel Corporation", "NVIDIA", "NVIDIA Corporation", "AMD",
            "Advanced Micro Devices, Inc.", "Google", "Google LLC", "Mozilla", "Programs", "Packages", "Temp", "Apple", "Apple Inc.", "Adobe",
            "Classes", "Policies", "Wow6432Node", "Clients", "RegisteredApplications", "Software", "Default", "Users", "Public", "Program Files",
        };

        static IEnumerable<string> Names(InstalledApp a)
        {
            var names = new List<string> { a.Name };
            // "App 2.1 (64-bit)" -> "App"
            string plain = Regex.Replace(a.Name, @"\s*\((x64|x86|64-bit|32-bit|[^)]*bit)\)", "", RegexOptions.IgnoreCase);
            plain = Regex.Replace(plain, @"\s+v?\d+(\.\d+)+.*$", "").Trim();
            names.Add(plain);
            if (a.Location.Length > 3) names.Add(Path.GetFileName(a.Location.TrimEnd('\\')));
            return names.Where(n => !string.IsNullOrWhiteSpace(n) && n.Trim().Length >= 4 && !Shared.Contains(n.Trim()) && n.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                        .Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        public static List<Leftover> Leftovers(InstalledApp a)
        {
            var found = new List<Leftover>();
            var names = Names(a).ToList();
            string pub = a.Publisher.Length >= 3 && !Shared.Contains(a.Publisher) && a.Publisher.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ? a.Publisher : null;
            var bases = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            }.Where(b => !string.IsNullOrEmpty(b)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var dirs = new List<string>();
            if (a.Location.Length > 3 && Path.IsPathRooted(a.Location) && !bases.Any(b => string.Equals(b.TrimEnd('\\'), a.Location.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
                dirs.Add(a.Location.TrimEnd('\\'));
            foreach (var b in bases)
                foreach (var n in names)
                {
                    dirs.Add(Path.Combine(b, n));
                    if (pub != null) dirs.Add(Path.Combine(b, pub, n));
                }
            foreach (var d in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!Directory.Exists(d) || Path.GetPathRoot(d).TrimEnd('\\').Length >= d.TrimEnd('\\').Length) continue;
                    if (Shared.Contains(Path.GetFileName(d.TrimEnd('\\'))) || IsSpecial(d)) continue; // never a shared or system folder
                    if (found.Any(f => !f.IsKey && d.StartsWith(f.Path + "\\", StringComparison.OrdinalIgnoreCase))) continue;
                    found.Add(new Leftover { What = "Folder", Path = d, Size = FolderSize(d) });
                }
                catch (Exception ex) { Log.Error(ex); }
            }
            var keys = new List<string>();
            foreach (var n in names)
            {
                keys.Add(@"HKEY_CURRENT_USER\Software\" + n);
                keys.Add(@"HKEY_LOCAL_MACHINE\SOFTWARE\" + n);
                keys.Add(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\" + n);
                if (pub != null)
                {
                    keys.Add(@"HKEY_CURRENT_USER\Software\" + pub + "\\" + n);
                    keys.Add(@"HKEY_LOCAL_MACHINE\SOFTWARE\" + pub + "\\" + n);
                    keys.Add(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\" + pub + "\\" + n);
                }
            }
            foreach (var k in keys.Distinct(StringComparer.OrdinalIgnoreCase))
                if (RegTools.KeyExists(k)) found.Add(new Leftover { What = "Registry key", Path = k, IsKey = true });
            return found;
        }

        // A folder Windows or the user owns (Windows, Program Files, the profile and its main folders): never offered.
        static bool IsSpecial(string dir)
        {
            string d = dir.TrimEnd('\\');
            foreach (Environment.SpecialFolder sf in Enum.GetValues(typeof(Environment.SpecialFolder)))
            {
                string s = "";
                try { s = Environment.GetFolderPath(sf); } catch (Exception ex) { Log.Error(ex); }
                if (s.Length > 0 && string.Equals(s.TrimEnd('\\'), d, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return string.Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"), d, StringComparison.OrdinalIgnoreCase);
        }

        static long FolderSize(string dir)
        {
            long n = 0;
            try { foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories)) n += f.Length; }
            catch (Exception ex) { Log.Error(ex); }
            return n;
        }
    }

    sealed class UninstallerWindow : Form
    {
        static UninstallerWindow instance;
        readonly ListView list = Ui.List("App", "Publisher", "Size", "Installed", "Version");
        readonly TextBox search = new TextBox { Width = 200, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(8, 5, 8, 0) };
        readonly ComboBox sort = new ComboBox { Width = 120, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Text, Margin = new Padding(0, 3, 8, 0) };
        readonly Button remove = Ui.Btn("Uninstall", 90), folder = Ui.Btn("Open folder", 100), refresh = Ui.Btn("Refresh", 76);
        readonly Label footer = Ui.Text("", true);
        readonly Timer watch = new Timer { Interval = 2000 };
        List<InstalledApp> apps = new List<InstalledApp>();
        InstalledApp removing;
        DateTime removingSince;

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new UninstallerWindow();
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
            instance.Reload();
        }

        UninstallerWindow()
        {
            Text = "Uninstaller - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(900, 560);
            MinimumSize = new Size(680, 360);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
            remove.BackColor = Theme.Selected; ((UiButton)remove).Accent = Ui.HRed;
            sort.Items.AddRange(new object[] { "By name", "Biggest first", "Newest first" });
            sort.SelectedIndex = 0;
            var bar = Ui.Bar();
            bar.Controls.AddRange(new Control[] { remove, folder, refresh, sort, search });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 30, BackColor = Theme.Panel };
            footer.Location = new Point(14, 6);
            foot.Controls.Add(footer);
            list.MultiSelect = false;
            Controls.Add(Ui.Box(list, Ui.HBlue)); Controls.Add(foot); Controls.Add(bar);
            Ui.Fit(list, 320, 200, 80, 100, 120);

            remove.Click += delegate { Uninstall(); };
            list.DoubleClick += delegate { Uninstall(); };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) Uninstall(); };
            folder.Click += delegate
            {
                var a = Picked();
                if (a != null && a.Location.Length > 0 && Directory.Exists(a.Location)) try { Process.Start("explorer.exe", "\"" + a.Location + "\""); } catch (Exception ex) { Log.Error(ex); }
                else if (a != null) footer.Text = a.Name + " doesn't say where it is installed.";
            };
            refresh.Click += delegate { Reload(); };
            sort.SelectedIndexChanged += delegate { Fill(); };
            search.TextChanged += delegate { Fill(); };
            list.SelectedIndexChanged += delegate { var a = Picked(); folder.Enabled = a != null && a.Location.Length > 0; remove.Enabled = a != null && removing == null; };
            watch.Tick += delegate { CheckRemoved(); };
            FormClosing += (s, e) => { if (e.CloseReason == CloseReason.UserClosing && removing != null) { e.Cancel = true; Hide(); } };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SettingsForm.DarkTitleBar(Handle);
            search.HandleCreated += delegate { SendMessage(search.Handle, 0x1501, (IntPtr)1, "Search"); };
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wp, string lp);

        InstalledApp Picked() { return list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Tag as InstalledApp; }

        void Reload()
        {
            footer.Text = "Reading the installed apps...";
            Task.Run(() => Installed.List()).ContinueWith(t => After(() =>
            {
                apps = t.IsFaulted ? new List<InstalledApp>() : t.Result;
                Fill();
            }));
        }

        void Fill()
        {
            var keep = Picked();
            string q = search.Text.Trim();
            IEnumerable<InstalledApp> rows = apps.Where(a => q.Length == 0 || a.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || a.Publisher.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            if (sort.SelectedIndex == 1) rows = rows.OrderByDescending(a => a.SizeKB);
            else if (sort.SelectedIndex == 2) rows = rows.OrderByDescending(a => a.Installed ?? DateTime.MinValue);
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var a in rows)
            {
                var it = new ListViewItem(a.Name) { Tag = a, Selected = keep != null && keep.Key == a.Key };
                it.SubItems.Add(a.Publisher);
                it.SubItems.Add(a.SizeKB > 0 ? Fmt.Bytes(a.SizeKB * 1024.0) : "");
                it.SubItems.Add(a.Installed.HasValue ? a.Installed.Value.ToString("MMM d, yyyy") : "");
                it.SubItems.Add(a.Version);
                list.Items.Add(it);
            }
            list.EndUpdate();
            if (list.SelectedItems.Count > 0) list.SelectedItems[0].EnsureVisible();
            var pick = Picked();
            remove.Enabled = pick != null && removing == null;
            folder.Enabled = pick != null && pick.Location.Length > 0;
            if (removing == null)
                footer.Text = apps.Count + " apps" + (apps.Any(a => a.SizeKB > 0) ? ", " + Fmt.Bytes(apps.Sum(a => a.SizeKB) * 1024.0) + " where the size is known" : "") +
                              ". Double-click an app to uninstall it.";
        }

        void Uninstall()
        {
            var a = Picked();
            if (a == null || removing != null) return;
            if (MessageBox.Show(this, "Uninstall " + a.Name + "?\n\nIts own uninstaller opens; follow it to the end. Afterwards PC Manager looks for anything it left behind.",
                    "Uninstall", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                var p = Process.Start(Installed.Command(a));
                if (p != null) p.Dispose();
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { footer.Text = "Cancelled."; return; }
            catch (Exception ex) { Log.Error(ex); MessageBox.Show(this, "Couldn't start the uninstaller: " + ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            removing = a;
            removingSince = DateTime.Now;
            remove.Enabled = false;
            footer.Text = "Waiting for " + a.Name + "'s uninstaller to finish...";
            watch.Start();
        }

        // Every two seconds while an uninstaller runs: once the app's entry is gone, look for leftovers.
        void CheckRemoved()
        {
            var a = removing;
            if (a == null) { watch.Stop(); return; }
            if (Installed.StillThere(a))
            {
                if ((DateTime.Now - removingSince).TotalMinutes > 20) { watch.Stop(); removing = null; Fill(); footer.Text = a.Name + " is still installed."; }
                return;
            }
            watch.Stop();
            removing = null;
            Reload();
            Task.Run(() => Installed.Leftovers(a)).ContinueWith(t => After(() =>
            {
                var left = t.IsFaulted ? new List<Installed.Leftover>() : t.Result;
                if (left.Count == 0) { footer.Text = a.Name + " is uninstalled, and nothing was left behind."; return; }
                if (!Visible) Show();
                Activate();
                using (var f = new LeftoversForm(a, left)) f.ShowDialog(this);
                footer.Text = a.Name + " is uninstalled." + (LeftoversForm.LastResult ?? "");
            }));
        }

        void After(Action act)
        {
            if (IsDisposed) return;
            try { BeginInvoke(act); } catch (InvalidOperationException ex) { Log.Error(ex); }
        }
    }

    // What an uninstalled app left behind, all ticked: Remove ticked sends folders to the Recycle Bin and
    // deletes the registry keys after a .reg backup.
    sealed class LeftoversForm : Form
    {
        public static string LastResult;
        readonly List<Installed.Leftover> items;
        readonly ListView list = Ui.List("", "What", "Where", "Size");

        public LeftoversForm(InstalledApp app, List<Installed.Leftover> items)
        {
            this.items = items;
            LastResult = null;
            Text = "Left behind by " + app.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(760, 360);
            MinimizeBox = false; ShowInTaskbar = false;
            var head = new Label
            {
                Text = app.Name + " is uninstalled. These were left behind; untick anything you want to keep. Folders go to the Recycle Bin; registry keys are saved to a backup first.",
                Dock = DockStyle.Top, Height = 46, Padding = new Padding(14, 10, 14, 0), ForeColor = Theme.Text, BackColor = Theme.Panel,
            };
            var bar = Ui.Bar();
            bar.Dock = DockStyle.Bottom;
            var go = Ui.Btn("Remove ticked", 120); go.BackColor = Theme.Selected; ((UiButton)go).Accent = Ui.HRed;
            var keep = Ui.Btn("Keep all", 90);
            bar.Controls.AddRange(new Control[] { go, keep });
            list.MultiSelect = false;
            Controls.Add(Ui.Box(list, Ui.HBlue)); Controls.Add(bar); Controls.Add(head);
            Ui.Fit(list, 34, 100, 500, 90);
            list.MouseClick += (s, e) => { var h = list.HitTest(e.Location); if (h.Item != null && h.Item.SubItems.IndexOf(h.SubItem) == 0) { var l = (Installed.Leftover)h.Item.Tag; l.Ticked = !l.Ticked; Fill(); } };
            keep.Click += delegate { Close(); };
            go.Click += delegate { Remove(); Close(); };
            Fill();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        void Fill()
        {
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var l in items)
            {
                var it = new ListViewItem(l.Ticked ? "✓" : "") { Tag = l };
                it.SubItems.Add(l.What);
                it.SubItems.Add(l.Path);
                it.SubItems.Add(l.IsKey ? "" : Fmt.Bytes(l.Size));
                list.Items.Add(it);
            }
            list.EndUpdate();
        }

        void Remove()
        {
            var pick = items.Where(l => l.Ticked).ToList();
            if (pick.Count == 0) return;
            int folders = 0, failed = 0;
            foreach (var l in pick.Where(l => !l.IsKey)) { if (DiskScan.Recycle(Handle, l.Path)) folders++; else failed++; }
            var keys = pick.Where(l => l.IsKey).Select(l => l.Path).ToList();
            string err = null, backup = null;
            if (keys.Count > 0)
            {
                try { backup = RegTools.Backup(keys, "Leftovers"); } catch (Exception ex) { Log.Error(ex); }
                var c = new RegTools.Change();
                foreach (var k in keys) c.DeleteKey(k);
                err = RegTools.Apply(c);
            }
            LastResult = " Removed " + folders + " folder" + (folders == 1 ? "" : "s") + (keys.Count > 0 && err == null ? " and " + keys.Count + " registry key" + (keys.Count == 1 ? "" : "s") : "") + "." +
                         (failed > 0 ? " " + failed + " folder" + (failed == 1 ? "" : "s") + " couldn't be moved (in use)." : "") +
                         (err != null ? " Registry: " + err : "") + (backup != null && err == null ? " Registry backup: " + Path.GetFileName(backup) : "");
        }
    }
}
