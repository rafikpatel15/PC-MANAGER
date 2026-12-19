// PC Manager - Disk space finder: scans a drive or folder and lists what takes the room, biggest first.
// Double-click a folder to go into it, Up to come back. "Biggest files" lists the largest single files
// found anywhere in the scan. Delete sends to the Recycle Bin (it can be put back from there).
// Links and junctions are not followed, so nothing is counted twice.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PCManager
{
    sealed class DiskNode
    {
        public string Name, Path;
        public bool IsDir, Small;      // Small = the "(small files)" row of a folder
        public long Size, Files;
        public DiskNode Parent;
        public List<DiskNode> Kids = new List<DiskNode>();
    }

    static class DiskScan
    {
        const long KeepFile = 50L * 1024 * 1024;  // single files this big are shown as their own row
        const long BigFile = 100L * 1024 * 1024;  // and join the "Biggest files" list

        public sealed class Progress { public long Bytes, Files; public volatile string Now = ""; }

        public static DiskNode Run(string root, Progress p, CancellationToken stop, List<DiskNode> big)
        {
            var node = new DiskNode { Name = root, Path = root, IsDir = true };
            Walk(node, p, stop, big);
            return node;
        }

        static void Walk(DiskNode dir, Progress p, CancellationToken stop, List<DiskNode> big)
        {
            if (stop.IsCancellationRequested) return;
            p.Now = dir.Path;
            long smallSize = 0, smallCount = 0;
            IEnumerable<FileSystemInfo> items;
            try { items = new DirectoryInfo(dir.Path).EnumerateFileSystemInfos(); }
            catch (Exception) { return; }
            var e = items.GetEnumerator();
            while (true)
            {
                FileSystemInfo fi;
                try { if (!e.MoveNext()) break; fi = e.Current; }
                catch (Exception) { break; } // the folder went away or can't be read
                if (stop.IsCancellationRequested) return;
                FileAttributes a;
                try { a = fi.Attributes; } catch (Exception) { continue; }
                if ((a & FileAttributes.ReparsePoint) != 0) continue;
                if ((a & FileAttributes.Directory) != 0)
                {
                    var kid = new DiskNode { Name = fi.Name, Path = fi.FullName, IsDir = true, Parent = dir };
                    Walk(kid, p, stop, big);
                    dir.Kids.Add(kid);
                    dir.Size += kid.Size;
                    dir.Files += kid.Files;
                }
                else
                {
                    long len;
                    try { len = ((FileInfo)fi).Length; } catch (Exception) { continue; }
                    dir.Size += len; dir.Files++;
                    Interlocked.Add(ref p.Bytes, len);
                    Interlocked.Increment(ref p.Files);
                    if (len >= KeepFile)
                    {
                        var f = new DiskNode { Name = fi.Name, Path = fi.FullName, Size = len, Files = 1, Parent = dir };
                        dir.Kids.Add(f);
                        if (len >= BigFile) lock (big) big.Add(f);
                    }
                    else { smallSize += len; smallCount++; }
                }
            }
            if (smallCount > 0)
                dir.Kids.Add(new DiskNode { Name = "(" + smallCount.ToString("N0") + " smaller files)", Path = dir.Path, Size = smallSize, Files = smallCount, Parent = dir, Small = true });
            dir.Kids.Sort((x, y) => y.Size.CompareTo(x.Size));
        }

        // ---- Recycle Bin delete (SHFileOperation with undo) ---------------------------------------
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags;
            public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        // True when it went to the Recycle Bin.
        public static bool Recycle(IntPtr owner, string path)
        {
            var op = new SHFILEOPSTRUCT
            {
                hwnd = owner, wFunc = 3 /* FO_DELETE */, pFrom = path + "\0\0",
                fFlags = 0x0040 /* FOF_ALLOWUNDO */ | 0x0010 /* FOF_NOCONFIRMATION */,
            };
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path) && !Directory.Exists(path);
        }
    }

    sealed class DiskSpaceWindow : Form
    {
        static DiskSpaceWindow instance;
        readonly ListView list = Ui.List("Name", "Size", "Share", "Files", "Where");
        readonly ComboBox where = new ComboBox { Width = 170, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Text };
        readonly Label crumb = Ui.Text(""), footer = Ui.Text("", true);
        readonly Button scan = Ui.Btn("Scan", 70), up = Ui.Btn("Up", 56), bigBtn = Ui.Btn("Biggest files", 104),
            open = Ui.Btn("Open", 64), show = Ui.Btn("Show in folder", 110), del = Ui.Btn("Delete", 70);
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 250 };
        DiskNode root, here;
        List<DiskNode> big = new List<DiskNode>();
        bool showingBig;
        CancellationTokenSource cts;
        DiskScan.Progress prog;

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new DiskSpaceWindow();
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
            instance.BringToFront();
        }

        DiskSpaceWindow()
        {
            Text = "Disk space - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(820, 520);
            MinimumSize = new Size(620, 320);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }

            var bar = Ui.Bar();
            where.Margin = new Padding(0, 3, 8, 0);
            foreach (var d in DriveInfo.GetDrives())
            {
                try { if (d.IsReady && (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable)) where.Items.Add(DriveText(d)); }
                catch (Exception logEx) { Log.Error(logEx); }
            }
            where.Items.Add("Choose a folder...");
            if (where.Items.Count > 1) where.SelectedIndex = 0;
            bar.Controls.AddRange(new Control[] { where, scan, up, bigBtn, open, show, del });

            var crumbBar = new Panel { Dock = DockStyle.Top, Height = 26, BackColor = Theme.Panel };
            crumb.Location = new Point(14, 4);
            crumbBar.Controls.Add(crumb);
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 26, BackColor = Theme.Panel };
            footer.Location = new Point(14, 5);
            foot.Controls.Add(footer);
            list.MultiSelect = false;
            list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            Controls.Add(Ui.Box(list, Ui.HRed)); Controls.Add(foot); Controls.Add(crumbBar); Controls.Add(bar);
            Ui.Fit(list, 280, 90, 120, 80, 200);

            // the Share column is a bar, drawn over the default text
            list.DrawSubItem += (s, e) =>
            {
                if (e.ColumnIndex != 2) return;
                var n = e.Item.Tag as DiskNode;
                long whole = showingBig ? (root == null ? 0 : root.Size) : (here == null ? 0 : here.Size);
                if (n == null || whole <= 0) return;
                double share = (double)n.Size / whole;
                const int textW = 48;
                var r = new Rectangle(e.Bounds.X + 6, e.Bounds.Y + e.Bounds.Height / 2 - 4, e.Bounds.Width - 18 - textW, 8);
                if (r.Width >= 10)
                {
                    using (var br = new SolidBrush(Theme.Track)) e.Graphics.FillRectangle(br, r);
                    using (var br = new SolidBrush(n.IsDir ? Theme.Cyan : n.Small ? Theme.Muted : Theme.Amber))
                        e.Graphics.FillRectangle(br, new Rectangle(r.X, r.Y, (int)Math.Max(1, r.Width * share), r.Height));
                }
                TextRenderer.DrawText(e.Graphics, (100 * share).ToString("0.0") + "%", list.Font, new Rectangle(e.Bounds.Right - textW - 6, e.Bounds.Y, textW, e.Bounds.Height),
                    Theme.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            };

            where.SelectedIndexChanged += delegate
            {
                if (where.SelectedIndex != where.Items.Count - 1) return;
                using (var dlg = new FolderBrowserDialog { Description = "Folder to scan" })
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        where.Items.Insert(where.Items.Count - 1, dlg.SelectedPath);
                        where.SelectedIndex = where.Items.Count - 2;
                        StartScan();
                    }
                    else if (where.Items.Count > 1) where.SelectedIndex = 0;
                }
            };
            scan.Click += delegate { if (cts != null) cts.Cancel(); else StartScan(); };
            up.Click += delegate { GoUp(); };
            bigBtn.Click += delegate { if (root == null) return; showingBig = !showingBig; Fill(); };
            list.DoubleClick += delegate { var n = Selected(); if (n != null && n.IsDir) { here = n; showingBig = false; Fill(); } else OpenSelected(); };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Back) GoUp(); else if (e.KeyCode == Keys.Delete) DeleteSelected(); };
            open.Click += delegate { OpenSelected(); };
            show.Click += delegate
            {
                var n = Selected() ?? here;
                if (n == null) return;
                try { if (n.Small) Process.Start("explorer.exe", "\"" + n.Path + "\""); else Process.Start("explorer.exe", "/select,\"" + n.Path + "\""); } catch (Exception logEx) { Log.Error(logEx); }
            };
            del.Click += delegate { DeleteSelected(); };
            tick.Tick += delegate { ShowProgress(); };
            FormClosing += (s, e) => { if (cts != null) cts.Cancel(); };
            UpdateButtons();
            footer.Text = "Pick a drive or folder and press Scan.";
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        static string DriveText(DriveInfo d)
        {
            string label = "";
            try { label = d.VolumeLabel; } catch (Exception logEx) { Log.Error(logEx); }
            return d.Name.TrimEnd('\\') + (label.Length > 0 ? " " + label : "") + "  (" + Fmt.Bytes(d.AvailableFreeSpace) + " free)";
        }

        string ChosenPath()
        {
            string s = where.SelectedItem as string;
            if (string.IsNullOrEmpty(s) || where.SelectedIndex == where.Items.Count - 1) return null;
            if (s.Length >= 2 && s[1] == ':' && (s.Length == 2 || s[2] == ' ')) return s.Substring(0, 2) + "\\";
            return s;
        }

        void StartScan()
        {
            string path = ChosenPath();
            if (path == null || !Directory.Exists(path)) { footer.Text = "Pick a drive or folder first."; return; }
            cts = new CancellationTokenSource();
            prog = new DiskScan.Progress();
            var found = new List<DiskNode>();
            var token = cts.Token;
            root = here = null; showingBig = false;
            list.Items.Clear();
            crumb.Text = path;
            scan.Text = "Stop";
            UpdateButtons();
            tick.Start();
            var started = DateTime.UtcNow;
            Task.Run(() => DiskScan.Run(path, prog, token, found)).ContinueWith(t =>
            {
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        tick.Stop();
                        bool stopped = token.IsCancellationRequested;
                        cts = null;
                        scan.Text = "Scan";
                        if (t.IsFaulted) { footer.Text = "Scan failed: " + t.Exception.GetBaseException().Message; UpdateButtons(); return; }
                        root = here = t.Result;
                        big = found.OrderByDescending(n => n.Size).Take(200).ToList();
                        Fill();
                        footer.Text = (stopped ? "Stopped early: sizes are partial. " : "") + Fmt.Bytes(root.Size) + " in " + root.Files.ToString("N0") + " files, scanned in " +
                            Math.Max(1, (int)(DateTime.UtcNow - started).TotalSeconds) + " s. Double-click a folder to go in.";
                    }));
                }
                catch (InvalidOperationException logEx) { Log.Error(logEx); }
            });
        }

        void ShowProgress()
        {
            var p = prog;
            if (p == null) return;
            footer.Text = "Scanning... " + Fmt.Bytes(Interlocked.Read(ref p.Bytes)) + " in " + Interlocked.Read(ref p.Files).ToString("N0") + " files · " + p.Now;
        }

        DiskNode Selected() { return list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Tag as DiskNode; }

        void GoUp()
        {
            if (showingBig) { showingBig = false; Fill(); return; }
            if (here != null && here.Parent != null) { var from = here; here = here.Parent; Fill(from); }
        }

        void OpenSelected()
        {
            var n = Selected();
            if (n == null) return;
            try { Process.Start(n.IsDir || n.Small ? "explorer.exe" : n.Path, n.IsDir || n.Small ? "\"" + n.Path + "\"" : null); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name); }
        }

        void DeleteSelected()
        {
            var n = Selected();
            if (n == null || n.Small || n.Parent == null) return;
            if (MessageBox.Show(this, "Move \"" + n.Name + "\" (" + Fmt.Bytes(n.Size) + ") to the Recycle Bin?\n\n" + n.Path,
                    "Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            if (!DiskScan.Recycle(Handle, n.Path))
            {
                MessageBox.Show(this, "Windows could not move it to the Recycle Bin (it may be in use, or need administrator rights).", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // take it out of the tree and the totals
            n.Parent.Kids.Remove(n);
            for (var p = n.Parent; p != null; p = p.Parent) { p.Size -= n.Size; p.Files -= n.Files; }
            big.RemoveAll(b => b == n || b.Path.StartsWith(n.Path + "\\", StringComparison.OrdinalIgnoreCase));
            Fill();
        }

        void Fill(DiskNode select = null)
        {
            list.BeginUpdate();
            list.Items.Clear();
            IEnumerable<DiskNode> rows = showingBig ? big : here == null ? Enumerable.Empty<DiskNode>() : here.Kids;
            foreach (var n in rows)
            {
                var it = new ListViewItem(n.Name) { Tag = n, ForeColor = n.Small ? Theme.Muted : Theme.Text };
                it.SubItems.Add(Fmt.Bytes(n.Size));
                it.SubItems.Add(""); // drawn as a bar
                it.SubItems.Add(n.Files.ToString("N0"));
                it.SubItems.Add(showingBig ? Path.GetDirectoryName(n.Path) : n.IsDir ? "folder" : n.Small ? "" : "file");
                if (n == select) it.Selected = true;
                list.Items.Add(it);
            }
            list.EndUpdate();
            if (list.SelectedItems.Count > 0) list.SelectedItems[0].EnsureVisible();
            crumb.Text = showingBig ? "Biggest files in " + (root == null ? "" : root.Path) + " (100 MB and up)"
                : here == null ? "" : here.Path + "  ·  " + Fmt.Bytes(here.Size);
            bigBtn.Text = showingBig ? "Folders" : "Biggest files";
            UpdateButtons();
        }

        void UpdateButtons()
        {
            bool ready = root != null && cts == null;
            up.Enabled = ready && (showingBig || (here != null && here.Parent != null));
            bigBtn.Enabled = open.Enabled = show.Enabled = del.Enabled = ready;
            where.Enabled = cts == null;
        }
    }
}
