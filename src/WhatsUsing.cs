// PC Manager - "What's using this?": which programs hold a file or folder open (the reason Windows says
// "the action can't be completed because the file is open in..."). Right-click a file or folder > What's
// using this? (an Extra in ContextMenus, added once by itself; runs "PCManager.exe --whats-using <path>",
// a window of its own), or PC tools > What's using this? (drop, browse or paste a path). Asks the Windows
// Restart Manager (RmStartSession / RmRegisterResources / RmGetList), the same thing Windows Explorer and
// installers use. A folder is checked file by file (at most MaxFiles), plus programs that run from inside it.
// Close it nicely sends the window's close (the program can still ask to save); Force close asks first and
// ends the process. Programs of other accounts and services only show to "Check as administrator".

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PCManager
{
    sealed class FileUser
    {
        public int Pid;
        public string Name, Path, Kind;
        public bool Service, Critical;
    }

    static class RestartManager
    {
        public const int MaxFiles = 3000;

        [StructLayout(LayoutKind.Sequential)]
        struct RM_UNIQUE_PROCESS { public int dwProcessId; public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct RM_PROCESS_INFO
        {
            public RM_UNIQUE_PROCESS Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint handle, int flags, StringBuilder key);
        [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint handle);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmRegisterResources(uint handle, uint nFiles, string[] files, uint nApps, RM_UNIQUE_PROCESS[] apps, uint nServices, string[] services);
        [DllImport("rstrtmgr.dll")]
        static extern int RmGetList(uint handle, out uint needed, ref uint count, [In, Out] RM_PROCESS_INFO[] info, ref uint rebootReasons);

        static readonly string[] Kinds = { "Program", "Program", "Program", "Service", "Windows Explorer", "Console program" };

        // The files to ask about: the file itself, or a folder's files (at most MaxFiles; capped tells).
        public static List<string> FilesOf(string path, out bool capped)
        {
            capped = false;
            if (File.Exists(path)) return new List<string> { path };
            var list = new List<string>();
            var stack = new Stack<string>();
            stack.Push(path);
            while (stack.Count > 0 && list.Count < MaxFiles)
            {
                var dir = stack.Pop();
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir)) { list.Add(f); if (list.Count >= MaxFiles) { capped = true; break; } }
                    foreach (var d in Directory.EnumerateDirectories(dir))
                        if ((new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) == 0) stack.Push(d);
                }
                catch (UnauthorizedAccessException) { } // a folder this account can't read: its files are skipped
                catch (IOException ex) { Log.Error(ex); }
            }
            return list;
        }

        // The programs holding any of the files open.
        public static List<FileUser> Users(IList<string> files)
        {
            var found = new Dictionary<int, FileUser>();
            for (int at = 0; at < files.Count; at += 500)
            {
                var chunk = files.Skip(at).Take(500).ToArray();
                var key = new StringBuilder(64);
                uint handle;
                int rc = RmStartSession(out handle, 0, key);
                if (rc != 0) throw new Win32Exception(rc);
                try
                {
                    rc = RmRegisterResources(handle, (uint)chunk.Length, chunk, 0, null, 0, null);
                    if (rc != 0) throw new Win32Exception(rc);
                    uint needed, count = 0, reasons = 0;
                    RM_PROCESS_INFO[] info = null;
                    rc = RmGetList(handle, out needed, ref count, null, ref reasons);
                    for (int tries = 0; rc == 234 && tries < 5; tries++) // ERROR_MORE_DATA: once more with room for them
                    {
                        count = needed + 4;
                        info = new RM_PROCESS_INFO[count];
                        rc = RmGetList(handle, out needed, ref count, info, ref reasons);
                    }
                    if (rc != 0) throw new Win32Exception(rc);
                    for (int i = 0; info != null && i < count; i++)
                    {
                        var p = info[i];
                        int pid = p.Process.dwProcessId;
                        if (pid == Process.GetCurrentProcess().Id || found.ContainsKey(pid)) continue;
                        found[pid] = new FileUser
                        {
                            Pid = pid, Path = PathOf(pid),
                            Kind = p.ApplicationType == 1000 ? "Part of Windows" : p.ApplicationType >= 0 && p.ApplicationType < Kinds.Length ? Kinds[p.ApplicationType] : "Program",
                            Service = p.ApplicationType == 3, Critical = p.ApplicationType == 1000,
                        };
                        var u = found[pid];
                        u.Name = !string.IsNullOrWhiteSpace(p.strAppName) ? p.strAppName : u.Path != null ? System.IO.Path.GetFileNameWithoutExtension(u.Path) : "PID " + pid;
                    }
                }
                finally { RmEndSession(handle); }
            }
            return found.Values.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // Programs whose own .exe sits inside the folder (they keep it in use too).
        public static List<FileUser> RunningFrom(string folder)
        {
            var list = new List<FileUser>();
            string root = folder.TrimEnd('\\') + "\\";
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    string path = PathOf(p.Id);
                    if (path == null || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || p.Id == Process.GetCurrentProcess().Id) continue;
                    string name = p.ProcessName;
                    try { name = FileVersionInfo.GetVersionInfo(path).FileDescription; if (string.IsNullOrWhiteSpace(name)) name = p.ProcessName; }
                    catch (FileNotFoundException) { } // the file went away: the process name will do
                    list.Add(new FileUser { Pid = p.Id, Name = name, Path = path, Kind = "Runs from this folder" });
                }
            }
            return list;
        }

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        // The .exe of a process, or null when Windows won't say (protected and other accounts' processes).
        public static string PathOf(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally { CloseHandle(h); }
        }
    }

    sealed class WhatsUsingWindow : Form
    {
        static WhatsUsingWindow instance;
        readonly bool standalone;
        readonly TextBox pathBox = new TextBox { BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Width = 420 };
        readonly ListView list = Ui.List("Program", "PID", "Kind", "File");
        readonly Label heading = new Label { AutoSize = false, Dock = DockStyle.Top, Height = Ui.S(26), ForeColor = Theme.Text, Font = new Font("Segoe UI Semibold", 10.5F) };
        readonly Label status = new Label { AutoSize = false, Dock = DockStyle.Top, Height = Ui.S(22), ForeColor = Theme.Muted };
        readonly Button closeNice = Ui.Btn("Close it nicely", 120), force = Ui.Btn("Force close", 100), show = Ui.Btn("Show in folder", 110),
            again = Ui.Btn("Check again", 100), admin = Ui.Btn("Check as administrator", 170);
        string target;
        bool busy;

        public static void ShowWindow(string path = null)
        {
            if (instance == null || instance.IsDisposed) instance = new WhatsUsingWindow(false);
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
            if (path != null) instance.Check(path);
        }

        // From the right-click menu: a window of its own in its own process.
        public static void RunStandalone(string path)
        {
            var w = new WhatsUsingWindow(true);
            w.Shown += delegate { if (!string.IsNullOrEmpty(path)) w.Check(path); };
            Application.Run(w);
        }

        WhatsUsingWindow(bool standalone)
        {
            this.standalone = standalone;
            Text = "What's using this? - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Ui.S(760), Ui.S(440));
            MinimumSize = new Size(Ui.S(600), Ui.S(360));
            AllowDrop = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }

            var pick = Ui.Bar();
            var file = Ui.Btn("File...", 70);
            var folder = Ui.Btn("Folder...", 80);
            var check = Ui.Btn("Check", 70);
            check.BackColor = Theme.Selected;
            pick.Controls.AddRange(new Control[] { Ui.Text("File or folder"), pathBox, file, folder, check });
            var info = new Panel { Dock = DockStyle.Top, Height = Ui.S(56), Padding = new Padding(Ui.S(14), Ui.S(6), Ui.S(10), 0), BackColor = Theme.Panel };
            info.Controls.Add(status); info.Controls.Add(heading);
            var bar = Ui.Bar();
            bar.Dock = DockStyle.Bottom;
            closeNice.BackColor = Theme.Selected;
            bar.Controls.AddRange(new Control[] { closeNice, force, show, again, admin });
            Controls.Add(Ui.Box(list, Ui.HGold));
            Controls.Add(bar);
            Controls.Add(info);
            Controls.Add(pick);
            Ui.Fit(list, Ui.S(240), Ui.S(70), Ui.S(140), Ui.S(260));
            heading.Text = "Drop a file or folder here, or pick one above.";

            file.Click += delegate
            {
                using (var d = new OpenFileDialog { Title = "Which file?", CheckFileExists = true })
                    if (d.ShowDialog(this) == DialogResult.OK) Check(d.FileName);
            };
            folder.Click += delegate
            {
                using (var d = new FolderBrowserDialog { Description = "Which folder?" })
                    if (d.ShowDialog(this) == DialogResult.OK) Check(d.SelectedPath);
            };
            check.Click += delegate { Check(pathBox.Text); };
            pathBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Check(pathBox.Text); } };
            again.Click += delegate { if (target != null) Check(target); };
            closeNice.Click += delegate { CloseNicely(); };
            force.Click += delegate { ForceClose(); };
            show.Click += delegate
            {
                var u = Picked.FirstOrDefault(x => x.Path != null);
                if (u != null) DlShellSelect(u.Path);
            };
            admin.Click += delegate { AsAdmin(); };
            list.SelectedIndexChanged += delegate { Buttons(); };
            DragEnter += (s, e) => { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
            DragDrop += (s, e) =>
            {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null && paths.Length > 0) Check(paths[0]);
            };
            FormClosing += (s, e) => { if (!this.standalone && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
            Buttons();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        List<FileUser> Picked { get { return list.SelectedItems.Cast<ListViewItem>().Select(r => r.Tag as FileUser).Where(u => u != null).ToList(); } }

        void Buttons()
        {
            var p = Picked;
            closeNice.Enabled = force.Enabled = !busy && p.Count > 0 && p.All(u => !u.Critical);
            show.Enabled = p.Any(u => u.Path != null);
            again.Enabled = !busy && target != null;
            admin.Visible = !RegTools.IsAdmin;
            admin.Enabled = target != null;
        }

        static void DlShellSelect(string path)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error(ex); }
        }

        public async void Check(string path)
        {
            path = (path ?? "").Trim().Trim('"');
            if (path.Length == 0 || busy) return;
            try { path = Path.GetFullPath(path); } catch (Exception) { status.Text = "That isn't a file or folder path."; return; }
            bool isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path)) { status.Text = "Can't find " + path; return; }
            target = path;
            pathBox.Text = path;
            busy = true;
            Buttons();
            heading.Text = (isDir ? "Folder: " : "") + Path.GetFileName(path.TrimEnd('\\'));
            status.Text = "Checking...";
            list.Items.Clear();
            List<FileUser> users = null;
            string error = null;
            bool capped = false;
            int fileCount = 0;
            await Task.Run(() =>
            {
                try
                {
                    var files = RestartManager.FilesOf(path, out capped);
                    fileCount = files.Count;
                    users = files.Count > 0 ? RestartManager.Users(files) : new List<FileUser>();
                    if (isDir)
                        foreach (var u in RestartManager.RunningFrom(path))
                            if (!users.Any(x => x.Pid == u.Pid)) users.Add(u);
                }
                catch (Exception ex) { Log.Error(ex); error = ex.Message; }
            });
            busy = false;
            if (IsDisposed) return;
            if (error != null) { status.Text = "Couldn't check: " + error; Buttons(); return; }
            list.BeginUpdate();
            foreach (var u in users)
            {
                var row = new ListViewItem(u.Name) { Tag = u };
                row.SubItems.Add(u.Pid.ToString());
                row.SubItems.Add(u.Kind);
                row.SubItems.Add(u.Path ?? "(Windows won't say)");
                list.Items.Add(row);
            }
            list.EndUpdate();
            string where = isDir ? " (" + fileCount + (capped ? "+" : "") + " files checked" + (capped ? ", the first " + RestartManager.MaxFiles : "") + ")" : "";
            status.Text = users.Count == 0
                ? "Nothing has it open" + where + "." + (RegTools.IsAdmin ? "" : " Programs of other accounts and services only show to Check as administrator.")
                : "Open in " + users.Count + " program" + (users.Count == 1 ? "" : "s") + where + ". Pick one, then close it.";
            if (list.Items.Count > 0) list.Items[0].Selected = true;
            Buttons();
        }

        async void CloseNicely()
        {
            var picked = Picked.Where(u => !u.Critical).ToList();
            if (picked.Count == 0) return;
            var noWindow = new List<string>();
            foreach (var u in picked)
            {
                try
                {
                    using (var p = Process.GetProcessById(u.Pid))
                        if (!p.CloseMainWindow()) noWindow.Add(u.Name);
                }
                catch (ArgumentException) { } // it has already ended
                catch (Exception ex) { Log.Error(ex); noWindow.Add(u.Name); }
            }
            status.Text = "Asked " + picked.Count + " program" + (picked.Count == 1 ? "" : "s") + " to close...";
            await Task.Delay(2500);
            if (IsDisposed) return;
            if (target != null) Check(target);
            if (noWindow.Count > 0)
                MessageBox.Show(this, string.Join(", ", noWindow.Distinct()) + " has no window to close. Save your work in it, then use Force close.", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        async void ForceClose()
        {
            var picked = Picked.Where(u => !u.Critical).ToList();
            if (picked.Count == 0) return;
            string names = string.Join("\n", picked.Select(u => u.Name + " (PID " + u.Pid + ")"));
            bool explorer = picked.Any(u => u.Kind == "Windows Explorer" || (u.Path ?? "").EndsWith("\\explorer.exe", StringComparison.OrdinalIgnoreCase));
            if (MessageBox.Show(this, "Force close these? Anything not saved in them is lost.\n\n" + names + (explorer ? "\n\nWindows Explorer restarts by itself afterwards." : ""),
                AppInfo.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            var failed = new List<string>();
            foreach (var u in picked)
            {
                try
                {
                    if (u.Service) { failed.Add(u.Name + ": a service; stop it in Services"); continue; }
                    using (var p = Process.GetProcessById(u.Pid)) p.Kill();
                }
                catch (ArgumentException) { } // it has already ended
                catch (Exception ex) { Log.Error(ex); failed.Add(u.Name + ": " + ex.Message); }
            }
            if (picked.Any(u => (u.Path ?? "").EndsWith("\\explorer.exe", StringComparison.OrdinalIgnoreCase)))
            {
                await Task.Delay(1500);
                if (Process.GetProcessesByName("explorer").Length == 0)
                    try { Process.Start("explorer.exe"); } catch (Exception ex) { Log.Error(ex); }
            }
            await Task.Delay(800);
            if (IsDisposed) return;
            if (target != null) Check(target);
            if (failed.Count > 0) MessageBox.Show(this, "Couldn't close:\n" + string.Join("\n", failed), AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        void AsAdmin()
        {
            if (target == null) return;
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--whats-using \"" + target.TrimEnd('\\') + "\"") { UseShellExecute = true, Verb = "runas" });
                if (standalone) Close();
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { status.Text = "Cancelled: administrator permission wasn't given."; }
            catch (Exception ex) { Log.Error(ex); status.Text = ex.Message; }
        }
    }
}
