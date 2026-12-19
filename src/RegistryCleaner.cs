// PC Manager - Registry cleaner. Finds entries that point at programs or files that are surely gone
// (leftovers of uninstalled programs) and removes the ones you tick. Before removing anything it saves
// a .reg backup of every key it touches; Undo puts them back.
// "Unsure" never counts as missing: unplugged drives, network paths, folders this account can't read,
// Store apps and relative names are all left alone (see RegTools.SurelyMissing).
// The deeper scan adds older areas (shared DLL counts, COM classes, fonts, help files, installer
// folders, all-users file types) that occasionally matter to an old program.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PCManager
{
    static class RegistryScan
    {
        public sealed class Finding
        {
            public string Category, Title, Detail, Key, Value;   // Value null = the whole key
            public bool Deep, Marked = true;
            public bool Exists { get { return Value == null ? RegTools.KeyExists(Key) : RegTools.ValueExists(Key, Value); } }
        }

        const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        const string Uninstall32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

        public static List<Finding> Scan(bool deep, Action<string> progress)
        {
            var all = new List<Finding>();
            var steps = new List<Tuple<string, Action<List<Finding>>>>
            {
                Tuple.Create<string, Action<List<Finding>>>("Uninstalled programs", Leftovers),
                Tuple.Create<string, Action<List<Finding>>>("Startup entries", StartupEntries),
                Tuple.Create<string, Action<List<Finding>>>("Program paths", AppPaths),
                Tuple.Create<string, Action<List<Finding>>>("Program registrations", Applications),
                Tuple.Create<string, Action<List<Finding>>>("Right-click menus", MenuItems),
                Tuple.Create<string, Action<List<Finding>>>("Open-with history", MuiCache),
                Tuple.Create<string, Action<List<Finding>>>("Compatibility settings", Compatibility),
                Tuple.Create<string, Action<List<Finding>>>("Your file types", l => FileTypes(l, RegistryHive.CurrentUser, false)),
            };
            if (deep)
            {
                steps.Add(Tuple.Create<string, Action<List<Finding>>>("Shared DLLs", SharedDlls));
                steps.Add(Tuple.Create<string, Action<List<Finding>>>("COM classes", l => ComClasses(l, false)));
                steps.Add(Tuple.Create<string, Action<List<Finding>>>("COM classes (32-bit)", l => ComClasses(l, true)));
                steps.Add(Tuple.Create<string, Action<List<Finding>>>("Fonts", Fonts));
                steps.Add(Tuple.Create<string, Action<List<Finding>>>("Help files", HelpFiles));
                steps.Add(Tuple.Create<string, Action<List<Finding>>>("Installer folders", InstallerFolders));
                steps.Add(Tuple.Create<string, Action<List<Finding>>>("All users' file types", l => FileTypes(l, RegistryHive.LocalMachine, true)));
            }
            foreach (var s in steps)
            {
                progress?.Invoke("Checking " + s.Item1.ToLowerInvariant() + "...");
                try { s.Item2(all); } catch (Exception logEx) { Log.Error(logEx); }
            }
            return all;
        }

        static string Full(RegistryHive h, string path) { return RegTools.Long(h) + "\\" + path; }

        static void EachSubKey(RegistryHive hive, string path, Action<RegistryKey, string> act)
        {
            using (var k = RegTools.Root(hive).OpenSubKey(path))
            {
                if (k == null) return;
                foreach (var name in k.GetSubKeyNames())
                    try { using (var s = k.OpenSubKey(name)) if (s != null) act(s, name); } catch (Exception logEx) { Log.Error(logEx); }
            }
        }

        static void EachValue(RegistryHive hive, string path, Action<string, string> act)
        {
            using (var k = RegTools.Root(hive).OpenSubKey(path))
            {
                if (k == null) return;
                foreach (var name in k.GetValueNames())
                    try { act(name, RegTools.Str(k, name)); } catch (Exception logEx) { Log.Error(logEx); }
            }
        }

        // ---- safe ----

        static void Leftovers(List<Finding> list)
        {
            foreach (var place in new[] { Tuple.Create(RegistryHive.CurrentUser, Uninstall.Replace("SOFTWARE", "Software")), Tuple.Create(RegistryHive.LocalMachine, Uninstall), Tuple.Create(RegistryHive.LocalMachine, Uninstall32) })
                EachSubKey(place.Item1, place.Item2, (k, name) =>
                {
                    string display = RegTools.Str(k, "DisplayName");
                    if (string.IsNullOrWhiteSpace(display)) return;
                    if (Convert.ToString(k.GetValue("WindowsInstaller", 0)) == "1" || Convert.ToString(k.GetValue("SystemComponent", 0)) == "1") return;
                    string exe = RegTools.ProgramOf(RegTools.Str(k, "UninstallString"));
                    string loc = Environment.ExpandEnvironmentVariables(RegTools.Str(k, "InstallLocation") ?? "").Trim().Trim('"');
                    string icon = RegTools.ProgramOf((RegTools.Str(k, "DisplayIcon") ?? "").Split(',')[0]);
                    string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                    bool systemTool = exe != null && exe.StartsWith(win, StringComparison.OrdinalIgnoreCase);
                    bool gone;
                    // installers kept in caches (Package Cache, Windows\Installer) say nothing about whether the program is still there
                    bool cached = exe != null && (exe.IndexOf(@"\Package Cache\", StringComparison.OrdinalIgnoreCase) >= 0 || exe.IndexOf(@"\Installer\", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (cached) gone = loc.Length > 0 && RegTools.SurelyMissing(loc) && (icon == null || RegTools.SurelyMissing(icon));
                    else if (exe != null && !systemTool)   // the uninstaller's whole folder must be gone, not just the file
                        gone = RegTools.SurelyMissing(Path.GetDirectoryName(exe)) && (loc.Length == 0 || RegTools.SurelyMissing(loc)) && (icon == null || RegTools.SurelyMissing(icon));
                    else gone = loc.Length > 0 && RegTools.SurelyMissing(loc) && (icon == null || RegTools.SurelyMissing(icon));
                    if (!gone) return;
                    list.Add(new Finding
                    {
                        Category = "Uninstalled program", Title = display.Trim(), Key = Full(place.Item1, place.Item2 + "\\" + name),
                        Detail = "Listed in Installed apps, but its files are gone: " + (exe != null && !systemTool ? exe : loc),
                    });
                });
        }

        static void StartupEntries(List<Finding> list)
        {
            var places = new[]
            {
                Tuple.Create(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run"),
                Tuple.Create(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce"),
                Tuple.Create(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
                Tuple.Create(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce"),
                Tuple.Create(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
            };
            foreach (var p in places)
                EachValue(p.Item1, p.Item2, (name, data) =>
                {
                    string exe = RegTools.ProgramOf(data);
                    if (exe != null && RegTools.SurelyMissing(exe))
                        list.Add(new Finding { Category = "Startup entry", Title = name, Detail = "Starts a program that's gone: " + exe, Key = Full(p.Item1, p.Item2), Value = name });
                });
        }

        static void AppPaths(List<Finding> list)
        {
            foreach (var p in new[] { Tuple.Create(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\App Paths"), Tuple.Create(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"), Tuple.Create(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths") })
                EachSubKey(p.Item1, p.Item2, (k, name) =>
                {
                    string exe = RegTools.ProgramOf(RegTools.Str(k, ""));
                    if (exe != null && RegTools.SurelyMissing(exe))
                        list.Add(new Finding { Category = "Program path", Title = name, Detail = "Run box shortcut to a program that's gone: " + exe, Key = Full(p.Item1, p.Item2 + "\\" + name) });
                });
        }

        static void Applications(List<Finding> list)
        {
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                EachSubKey(hive, @"Software\Classes\Applications", (k, name) =>
                {
                    string exe;
                    using (var c = k.OpenSubKey(@"shell\open\command")) exe = RegTools.ProgramOf(RegTools.Str(c, ""));
                    if (exe != null && RegTools.SurelyMissing(exe))
                        list.Add(new Finding { Category = "Program registration", Title = name, Detail = "\"Open with\" entry for a program that's gone: " + exe, Key = Full(hive, @"Software\Classes\Applications\" + name), Deep = hive == RegistryHive.LocalMachine });
                });
        }

        static readonly string[] MenuBases = { "*", "AllFilesystemObjects", "Directory", @"Directory\Background", "DesktopBackground", "Folder", "Drive" };

        static void MenuItems(List<Finding> list)
        {
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (var b in MenuBases)
                    EachSubKey(hive, @"Software\Classes\" + b + @"\shell", (k, name) =>
                    {
                        string exe;
                        using (var c = k.OpenSubKey("command")) exe = RegTools.ProgramOf(RegTools.Str(c, ""));
                        if (exe == null || !RegTools.SurelyMissing(exe)) return;
                        string label = RegTools.Indirect(RegTools.Str(k, "MUIVerb")) ?? RegTools.Indirect(RegTools.Str(k, "")) ?? name;
                        list.Add(new Finding { Category = "Right-click item", Title = (string.IsNullOrWhiteSpace(label) ? name : label).Replace("&", ""), Detail = "Opens a program that's gone: " + exe, Key = Full(hive, @"Software\Classes\" + b + @"\shell\" + name) });
                    });
        }

        static void MuiCache(List<Finding> list)
        {
            const string path = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
            EachValue(RegistryHive.CurrentUser, path, (name, data) =>
            {
                if (name.StartsWith("@")) return;
                int x = name.LastIndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (x < 0) return;
                string exe = name.Substring(0, x + 4);
                if (RegTools.SurelyMissing(exe))
                    list.Add(new Finding { Category = "Open-with history", Title = string.IsNullOrWhiteSpace(data) ? Path.GetFileName(exe) : data, Detail = "Remembered name of a program that's gone: " + exe, Key = Full(RegistryHive.CurrentUser, path), Value = name });
            });
        }

        static void Compatibility(List<Finding> list)
        {
            foreach (var p in new[] { @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers", @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store" })
                EachValue(RegistryHive.CurrentUser, p, (name, data) =>
                {
                    if (RegTools.IsFullPath(name) && RegTools.SurelyMissing(name))
                        list.Add(new Finding { Category = "Compatibility setting", Title = Path.GetFileName(name), Detail = "Settings kept for a program that's gone: " + name, Key = Full(RegistryHive.CurrentUser, p), Value = name });
                });
        }

        // File types (ProgIDs) whose "open" runs a program that's gone.
        static void FileTypes(List<Finding> list, RegistryHive hive, bool deep)
        {
            using (var classes = RegTools.Root(hive).OpenSubKey(@"Software\Classes"))
            {
                if (classes == null) return;
                foreach (var name in classes.GetSubKeyNames())
                {
                    if (name.StartsWith(".") || name == "*" || name.Equals("CLSID", StringComparison.OrdinalIgnoreCase) || name.Equals("Applications", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("Interface", StringComparison.OrdinalIgnoreCase) || name.Equals("TypeLib", StringComparison.OrdinalIgnoreCase) || name.Equals("Wow6432Node", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        using (var c = classes.OpenSubKey(name + @"\shell\open\command"))
                        {
                            string exe = RegTools.ProgramOf(RegTools.Str(c, ""));
                            if (exe == null || !RegTools.SurelyMissing(exe)) continue;
                            string title;
                            using (var k = classes.OpenSubKey(name)) title = RegTools.Indirect(RegTools.Str(k, "FriendlyTypeName")) ?? RegTools.Str(k, "");
                            list.Add(new Finding { Category = "File type", Title = string.IsNullOrWhiteSpace(title) ? name : title + " (" + name + ")", Detail = "Opens with a program that's gone: " + exe, Key = Full(hive, @"Software\Classes\" + name), Deep = deep });
                        }
                    }
                    catch (Exception logEx) { Log.Error(logEx); }
                }
            }
        }

        // ---- deeper ----

        static void SharedDlls(List<Finding> list)
        {
            foreach (var p in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\SharedDLLs" })
                EachValue(RegistryHive.LocalMachine, p, (name, data) =>
                {
                    string f = Environment.ExpandEnvironmentVariables(name);
                    if (RegTools.SurelyMissing(f))
                        list.Add(new Finding { Category = "Shared DLL", Title = Path.GetFileName(f), Detail = "Usage count for a file that's gone: " + f, Key = Full(RegistryHive.LocalMachine, p), Value = name, Deep = true });
                });
        }

        static void ComClasses(List<Finding> list, bool wow)
        {
            string path = wow ? @"SOFTWARE\Classes\WOW6432Node\CLSID" : @"SOFTWARE\Classes\CLSID";
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            EachSubKey(RegistryHive.LocalMachine, path, (k, name) =>
            {
                if (!RegTools.IsGuid(name)) return;
                foreach (var sub in new[] { "InprocServer32", "LocalServer32" })
                    using (var s = k.OpenSubKey(sub))
                    {
                        if (s == null) continue;
                        if (s.GetValue("Assembly") != null || s.GetValue("CodeBase") != null) return;   // .NET classes
                        string raw = RegTools.Str(s, "");
                        string file = sub == "LocalServer32" ? RegTools.ProgramOf(raw) : Environment.ExpandEnvironmentVariables((raw ?? "").Trim().Trim('"'));
                        if (file == null || !RegTools.IsFullPath(file)) return;
                        if (file.StartsWith(win, StringComparison.OrdinalIgnoreCase)) return;   // Windows' own: features can come and go
                        if (wow && file.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase))
                            file = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) + file.Substring(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).Length);
                        if (!RegTools.SurelyMissing(file)) return;
                        string title = RegTools.Str(k, "");
                        list.Add(new Finding { Category = "COM class", Title = string.IsNullOrWhiteSpace(title) ? name : title, Detail = "Component of a program that's gone: " + file, Key = Full(RegistryHive.LocalMachine, path + "\\" + name), Deep = true });
                        return;
                    }
            });
        }

        static void Fonts(List<Finding> list)
        {
            string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            string userFonts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Fonts");
            foreach (var p in new[] { Tuple.Create(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts"), Tuple.Create(RegistryHive.CurrentUser, @"Software\Microsoft\Windows NT\CurrentVersion\Fonts") })
                EachValue(p.Item1, p.Item2, (name, data) =>
                {
                    if (string.IsNullOrWhiteSpace(data)) return;
                    string f = Environment.ExpandEnvironmentVariables(data.Trim());
                    if (!RegTools.IsFullPath(f))
                    {
                        if (File.Exists(Path.Combine(userFonts, f))) return;
                        f = Path.Combine(fonts, f);
                    }
                    if (RegTools.SurelyMissing(f))
                        list.Add(new Finding { Category = "Font", Title = name, Detail = "Font file is gone: " + f, Key = Full(p.Item1, p.Item2), Value = name, Deep = true });
                });
        }

        static void HelpFiles(List<Finding> list)
        {
            foreach (var p in new[] { @"SOFTWARE\Microsoft\Windows\Help", @"SOFTWARE\Microsoft\Windows\HTML Help", @"SOFTWARE\WOW6432Node\Microsoft\Windows\Help", @"SOFTWARE\WOW6432Node\Microsoft\Windows\HTML Help" })
                EachValue(RegistryHive.LocalMachine, p, (name, data) =>
                {
                    string dir = Environment.ExpandEnvironmentVariables((data ?? "").Trim().Trim('"'));
                    if (!RegTools.IsFullPath(dir)) return;
                    if (RegTools.SurelyMissing(Path.Combine(dir, name)) && RegTools.SurelyMissing(dir))
                        list.Add(new Finding { Category = "Help file", Title = name, Detail = "Help file is gone: " + Path.Combine(dir, name), Key = Full(RegistryHive.LocalMachine, p), Value = name, Deep = true });
                });
        }

        static void InstallerFolders(List<Finding> list)
        {
            const string p = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\Folders";
            EachValue(RegistryHive.LocalMachine, p, (name, data) =>
            {
                if (RegTools.SurelyMissing(name.TrimEnd('\\')))
                    list.Add(new Finding { Category = "Installer folder", Title = Path.GetFileName(name.TrimEnd('\\')), Detail = "Folder recorded by Windows Installer is gone: " + name, Key = Full(RegistryHive.LocalMachine, p), Value = name, Deep = true });
            });
        }

        // ---- fixing ----

        public sealed class Result { public int Removed, Left; public string Backup, Error; }

        public static Result Fix(IList<Finding> picked)
        {
            var r = new Result();
            if (picked.Count == 0) return r;
            r.Backup = RegTools.Backup(picked.Select(f => f.Key), "Registry cleaner");
            if (r.Backup == null) { r.Error = "Couldn't make a backup, so nothing was changed."; return r; }
            var change = new RegTools.Change();
            foreach (var f in picked)
            {
                if (f.Value == null) change.DeleteKey(f.Key);
                else change.DeleteValue(f.Key, f.Value);
            }
            r.Error = RegTools.Apply(change);
            foreach (var f in picked) if (f.Exists) r.Left++; else r.Removed++;
            if (r.Left > 0 && r.Error == null) r.Error = "Windows protects some of these entries, so they were left as they are.";
            return r;
        }

        public static string Undo(string backup)
        {
            bool machine = File.ReadAllText(backup, System.Text.Encoding.Unicode).IndexOf("[HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase) >= 0;
            return RegTools.ImportFile(backup, machine);
        }
    }

    sealed class RegistryCleanerWindow : Form
    {
        static RegistryCleanerWindow instance;
        readonly ListView list = Ui.List("", "Problem", "Entry", "Details", "Registry key");
        readonly CheckBox deep = new CheckBox { Text = "Deeper scan", AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(4, 6, 12, 0) };
        readonly Button scan = Ui.Btn("Scan", 70), fix = Ui.Btn("Remove ticked", 116), all = Ui.Btn("Tick all", 76), none = Ui.Btn("Untick all", 84),
            undo = Ui.Btn("Undo...", 76), folder = Ui.Btn("Backups", 76);
        readonly Label note = Ui.Text("", true);
        List<RegistryScan.Finding> found = new List<RegistryScan.Finding>();

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new RegistryCleanerWindow();
            if (!instance.Visible) instance.Show();
            instance.Activate();
        }

        RegistryCleanerWindow()
        {
            Text = "Registry cleaner - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(980, 560);
            MinimumSize = new Size(720, 360);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
            var bar = Ui.Bar();
            bar.Controls.AddRange(new Control[] { scan, deep, fix, all, none, undo, folder });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 48, BackColor = Theme.Panel, Padding = new Padding(14, 6, 14, 4) };
            note.AutoSize = false; note.Dock = DockStyle.Fill;
            foot.Controls.Add(note);
            Controls.Add(Ui.Box(list, Ui.HGold)); Controls.Add(foot); Controls.Add(bar);
            Ui.Fit(list, 30, 150, 220, 330, 240);
            fix.Enabled = all.Enabled = none.Enabled = false;
            note.Text = "Finds entries left behind by programs that are gone. Nothing changes until you click Remove ticked, and a backup is saved first. " +
                        "(Cleaning the registry doesn't make Windows faster; it just tidies leftovers.) Deeper scan adds shared DLLs, COM classes, fonts, help files and installer folders.";
            scan.Click += delegate { RunScan(); };
            fix.Click += delegate { RunFix(); };
            all.Click += delegate { foreach (var f in found) f.Marked = true; Fill(); };
            none.Click += delegate { foreach (var f in found) f.Marked = false; Fill(); };
            undo.Click += delegate { RunUndo(); };
            folder.Click += delegate { Process.Start("explorer.exe", "\"" + RegTools.BackupDir + "\""); };
            list.MouseClick += (s, e) =>
            {
                var hit = list.HitTest(e.Location);
                if (hit.Item != null && hit.Item.SubItems.IndexOf(hit.SubItem) == 0) Toggle(hit.Item);
            };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Space) { foreach (ListViewItem r in list.SelectedItems) Toggle(r); e.Handled = true; } };
            list.DoubleClick += delegate
            {
                if (list.SelectedItems.Count == 0) return;
                var f = (RegistryScan.Finding)list.SelectedItems[0].Tag;
                OpenInRegedit(f.Key);
            };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        void Toggle(ListViewItem r)
        {
            var f = (RegistryScan.Finding)r.Tag;
            f.Marked = !f.Marked;
            r.Text = f.Marked ? "✓" : "";
            Count();
        }

        void Count()
        {
            int k = found.Count(f => f.Marked);
            fix.Enabled = k > 0;
            fix.Text = k > 0 ? "Remove " + k : "Remove ticked";
        }

        async void RunScan()
        {
            scan.Enabled = fix.Enabled = deep.Enabled = false;
            list.Items.Clear();
            bool d = deep.Checked;
            var prog = new Progress<string>(t => note.Text = t);
            IProgress<string> p = prog;
            try { found = await Task.Run(() => RegistryScan.Scan(d, t => p.Report(t))); }
            catch (Exception ex) { note.Text = "Scan failed: " + ex.Message; found = new List<RegistryScan.Finding>(); }
            scan.Enabled = deep.Enabled = true;
            Fill();
            int deepCount = found.Count(f => f.Deep);
            note.Text = found.Count == 0 ? "Nothing to clean: every entry checked points to something that still exists."
                : found.Count + " leftover entr" + (found.Count == 1 ? "y" : "ies") + " found" + (deepCount > 0 ? " (" + deepCount + " from the deeper scan)" : "") +
                  ". Untick anything you want to keep (click the tick), then Remove. Double-click an entry to see it in Registry Editor.";
        }

        void Fill()
        {
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var f in found.OrderBy(f => f.Deep).ThenBy(f => f.Category).ThenBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase))
            {
                var r = new ListViewItem(f.Marked ? "✓" : "") { Tag = f };
                r.SubItems.Add(f.Category + (f.Deep ? " (deeper)" : ""));
                r.SubItems.Add(f.Title);
                r.SubItems.Add(f.Detail);
                r.SubItems.Add(f.Key.Replace("HKEY_LOCAL_MACHINE", "HKLM").Replace("HKEY_CURRENT_USER", "HKCU") + (f.Value != null ? "  [" + f.Value + "]" : ""));
                list.Items.Add(r);
            }
            list.EndUpdate();
            all.Enabled = none.Enabled = found.Count > 0;
            Count();
        }

        async void RunFix()
        {
            var picked = found.Where(f => f.Marked).ToList();
            if (picked.Count == 0) return;
            bool admin = picked.Any(f => f.Key.StartsWith("HKEY_LOCAL_MACHINE"));
            if (MessageBox.Show(this, "Remove " + picked.Count + " entr" + (picked.Count == 1 ? "y" : "ies") + "?\n\nA backup is saved first; Undo puts everything back." +
                    (admin ? "\n\nSome are for all users, so Windows will ask for administrator permission." : ""), AppInfo.Name,
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            scan.Enabled = fix.Enabled = false;
            note.Text = "Saving a backup and removing...";
            var r = await Task.Run(() => RegistryScan.Fix(picked));
            scan.Enabled = true;
            found = found.Where(f => !picked.Contains(f) || f.Exists).ToList();
            Fill();
            note.Text = "Removed " + r.Removed + (r.Left > 0 ? ", left " + r.Left : "") + ". " + (r.Backup != null ? "Backup: " + Path.GetFileName(r.Backup) + ". " : "") + (r.Error ?? "");
        }

        void RunUndo()
        {
            using (var d = new OpenFileDialog { InitialDirectory = RegTools.BackupDir, Filter = "Registry backup (*.reg)|*.reg", Title = "Put back a registry backup" })
            {
                var files = Directory.GetFiles(RegTools.BackupDir, "*.reg").OrderByDescending(f => File.GetLastWriteTime(f)).ToList();
                if (files.Count > 0) d.FileName = Path.GetFileName(files[0]);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string err = RegistryScan.Undo(d.FileName);
                if (err != null) MessageBox.Show(this, err, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else MessageBox.Show(this, "Done: the entries from " + Path.GetFileName(d.FileName) + " are back.", AppInfo.Name);
            }
        }

        // Registry Editor opens at the key it was last showing.
        static void OpenInRegedit(string key)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit"))
                    k.SetValue("LastKey", "Computer\\" + key);
                Process.Start(new ProcessStartInfo("regedit.exe") { UseShellExecute = true });
            }
            catch (Exception logEx) { Log.Error(logEx); }
        }
    }
}
