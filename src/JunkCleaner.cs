// PC Manager - Junk cleaner: files Windows and apps leave behind (temp files, update downloads,
// crash dumps, thumbnail and browser caches, the Recycle Bin). Scan first shows what each kind holds;
// only the ticked kinds are cleaned. Temp files newer than a day are left alone (something may still use
// them), and files in use are skipped quietly. Cleaned files are deleted, not sent to the Recycle Bin.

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
    sealed class JunkKind
    {
        public string Name, Where;
        public bool On, RecycleBin;
        public int MinAgeHours;
        public List<Tuple<string, string>> Spots = new List<Tuple<string, string>>(); // folder, file pattern
        public List<string> Found = new List<string>();
        public long Size, Files;
        public bool Scanned;
    }

    static class Junk
    {
        static string Local { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }
        static string Win { get { return Environment.GetFolderPath(Environment.SpecialFolder.Windows); } }
        static string Common { get { return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData); } }

        public static List<JunkKind> Kinds()
        {
            var list = new List<JunkKind>();
            Func<string, string, bool, int, JunkKind> add = (name, where, on, age) =>
            {
                var k = new JunkKind { Name = name, Where = where, On = on, MinAgeHours = age };
                list.Add(k);
                return k;
            };
            var k1 = add("Your temp files", "%TEMP% (older than a day)", true, 24);
            k1.Spots.Add(Tuple.Create(Path.GetTempPath(), "*"));
            var k2 = add("Windows temp files", "Windows\\Temp (older than a day)", true, 24);
            k2.Spots.Add(Tuple.Create(Path.Combine(Win, "Temp"), "*"));
            var k3 = add("Windows Update downloads", "already-installed update files (older than 3 days)", true, 72);
            k3.Spots.Add(Tuple.Create(Path.Combine(Win, "SoftwareDistribution", "Download"), "*"));
            var k4 = add("Crash dumps and error reports", "CrashDumps, Minidump, Windows error reports", true, 0);
            k4.Spots.Add(Tuple.Create(Path.Combine(Local, "CrashDumps"), "*"));
            k4.Spots.Add(Tuple.Create(Path.Combine(Win, "Minidump"), "*"));
            k4.Spots.Add(Tuple.Create(Path.Combine(Local, "Microsoft", "Windows", "WER"), "*"));
            k4.Spots.Add(Tuple.Create(Path.Combine(Common, "Microsoft", "Windows", "WER", "ReportArchive"), "*"));
            k4.Spots.Add(Tuple.Create(Path.Combine(Common, "Microsoft", "Windows", "WER", "ReportQueue"), "*"));
            var k5 = add("Browser caches", "Chrome, Edge, Brave, Firefox (close them first for a full clean)", true, 0);
            foreach (var root in new[] { Path.Combine(Local, "Google", "Chrome", "User Data"), Path.Combine(Local, "Microsoft", "Edge", "User Data"),
                                         Path.Combine(Local, "BraveSoftware", "Brave-Browser", "User Data") })
            {
                foreach (var profile in Dirs(root).Where(d => { var n = Path.GetFileName(d); return n == "Default" || n.StartsWith("Profile ", StringComparison.Ordinal); }))
                    foreach (var c in new[] { "Cache", "Code Cache", "GPUCache" }) k5.Spots.Add(Tuple.Create(Path.Combine(profile, c), "*"));
            }
            foreach (var profile in Dirs(Path.Combine(Local, "Mozilla", "Firefox", "Profiles"))) k5.Spots.Add(Tuple.Create(Path.Combine(profile, "cache2"), "*"));
            var k6 = add("Thumbnail cache", "picture previews in Explorer (rebuilt as you browse)", false, 0);
            k6.Spots.Add(Tuple.Create(Path.Combine(Local, "Microsoft", "Windows", "Explorer"), "thumbcache_*.db"));
            add("Recycle Bin", "everything in the Recycle Bin, on every drive", false, 0).RecycleBin = true;
            return list;
        }

        static IEnumerable<string> Dirs(string path)
        {
            try { return Directory.Exists(path) ? Directory.GetDirectories(path) : new string[0]; }
            catch (Exception ex) { Log.Error(ex); return new string[0]; }
        }

        // quiet: don't log the folders it can't read (the PC tools health check scans on every open).
        public static void Scan(JunkKind k, CancellationToken stop, bool quiet = false)
        {
            k.Found.Clear(); k.Size = 0; k.Files = 0;
            if (k.RecycleBin)
            {
                var q = new SHQUERYRBINFO { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO)) };
                if (SHQueryRecycleBin(null, ref q) == 0) { k.Size = q.i64Size; k.Files = q.i64NumItems; }
                k.Scanned = true;
                return;
            }
            var cutoff = DateTime.Now.AddHours(-k.MinAgeHours);
            foreach (var spot in k.Spots)
            {
                if (stop.IsCancellationRequested) return;
                if (!Directory.Exists(spot.Item1)) continue;
                Walk(new DirectoryInfo(spot.Item1), spot.Item2, cutoff, k, stop, quiet);
            }
            k.Scanned = true;
        }

        static void Walk(DirectoryInfo dir, string pattern, DateTime cutoff, JunkKind k, CancellationToken stop, bool quiet)
        {
            if (stop.IsCancellationRequested) return;
            try
            {
                foreach (var f in dir.EnumerateFiles(pattern))
                {
                    try
                    {
                        if ((f.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (k.MinAgeHours > 0 && f.LastWriteTime > cutoff) continue;
                        k.Found.Add(f.FullName); k.Size += f.Length; k.Files++;
                    }
                    catch (Exception ex) { Log.Error(ex); } // a file that vanished while listing: nothing to clean
                }
                if (pattern != "*") return; // a pattern (thumbnail cache) is for that folder only
                foreach (var d in dir.EnumerateDirectories())
                    if ((d.Attributes & FileAttributes.ReparsePoint) == 0) Walk(d, pattern, cutoff, k, stop, quiet);
            }
            catch (UnauthorizedAccessException ex) { if (!quiet) Log.Info("Junk: skipped (no access) " + ex.Message); } // a folder only an administrator can read: left alone
            catch (IOException ex) { if (!quiet) Log.Info("Junk: skipped " + ex.Message); }
        }

        // Deletes what the scan found; returns bytes freed and how many files were skipped (in use, or need admin).
        public static void Clean(JunkKind k, out long freed, out int skipped)
        {
            freed = 0; skipped = 0;
            if (k.RecycleBin)
            {
                long before = k.Size;
                if (SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4) == 0) freed = before;
                return;
            }
            foreach (var path in k.Found)
            {
                try
                {
                    var fi = new FileInfo(path);
                    if (!fi.Exists) continue;
                    long len = fi.Length;
                    if ((fi.Attributes & FileAttributes.ReadOnly) != 0) fi.Attributes &= ~FileAttributes.ReadOnly;
                    fi.Delete();
                    freed += len;
                }
                catch (Exception) { skipped++; } // in use or protected: expected, not worth logging each
            }
            // Empty folders left inside the spots go too (never the spot itself).
            foreach (var spot in k.Spots.Where(s => s.Item2 == "*"))
                foreach (var d in Dirs(spot.Item1)) RemoveEmpty(d);
        }

        static void RemoveEmpty(string dir)
        {
            try
            {
                foreach (var d in Directory.GetDirectories(dir)) RemoveEmpty(d);
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            catch (Exception ex) { Log.Error(ex); } // in use or protected: it stays
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);
    }

    sealed class JunkCleanerWindow : Form
    {
        static JunkCleanerWindow instance;
        readonly ListView list = Ui.List("", "What", "Size", "Files", "Where");
        readonly Button scan = Ui.Btn("Scan", 70), clean = Ui.Btn("Clean ticked", 110), open = Ui.Btn("Open folder", 100);
        readonly Label footer = Ui.Text("", true);
        readonly List<JunkKind> kinds = Junk.Kinds();
        bool busy;

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new JunkCleanerWindow();
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
            if (!instance.kinds.Any(k => k.Scanned)) instance.RunScan();
        }

        JunkCleanerWindow()
        {
            Text = "Junk cleaner - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(820, 420);
            MinimumSize = new Size(640, 320);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
            clean.BackColor = Theme.Selected; ((UiButton)clean).Accent = Ui.HGreen;
            var bar = Ui.Bar();
            bar.Controls.AddRange(new Control[] { scan, clean, open });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 30, BackColor = Theme.Panel };
            footer.Location = new Point(14, 6);
            foot.Controls.Add(footer);
            list.MultiSelect = false;
            Controls.Add(Ui.Box(list, Ui.HGreen)); Controls.Add(foot); Controls.Add(bar);
            Ui.Fit(list, 34, 220, 90, 80, 300);

            list.MouseClick += (s, e) => { var h = list.HitTest(e.Location); if (h.Item != null && h.Item.SubItems.IndexOf(h.SubItem) == 0) Toggle(h.Item); };
            list.DoubleClick += delegate { if (list.SelectedItems.Count > 0) Toggle(list.SelectedItems[0]); };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Space && list.SelectedItems.Count > 0) { Toggle(list.SelectedItems[0]); e.Handled = true; } };
            scan.Click += delegate { RunScan(); };
            clean.Click += delegate { RunClean(); };
            open.Click += delegate
            {
                var k = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as JunkKind : null;
                if (k == null) return;
                if (k.RecycleBin) { Run("explorer.exe", "shell:RecycleBinFolder"); return; }
                var spot = k.Spots.Select(x => x.Item1).FirstOrDefault(Directory.Exists);
                if (spot != null) Run("explorer.exe", "\"" + spot + "\"");
            };
            Fill();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        static void Run(string exe, string args) { try { Launch.Run(exe, args); } catch (Exception ex) { Log.Error(ex); } }

        void Toggle(ListViewItem it) { var k = (JunkKind)it.Tag; k.On = !k.On; Fill(); }

        void Fill()
        {
            int sel = list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : -1;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var k in kinds)
            {
                var it = new ListViewItem(k.On ? "✓" : "") { Tag = k };
                it.SubItems.Add(k.Name);
                it.SubItems.Add(k.Scanned ? Fmt.Bytes(k.Size) : "");
                it.SubItems.Add(k.Scanned ? k.Files.ToString("N0") : "");
                it.SubItems.Add(k.Where);
                list.Items.Add(it);
            }
            if (sel >= 0 && sel < list.Items.Count) list.Items[sel].Selected = true;
            list.EndUpdate();
            long total = kinds.Where(k => k.On && k.Scanned).Sum(k => k.Size);
            clean.Enabled = !busy && total > 0;
            scan.Enabled = !busy;
        }

        void RunScan()
        {
            if (busy) return;
            busy = true; Fill();
            footer.Text = "Looking...";
            var token = CancellationToken.None;
            Task.Run(() => { foreach (var k in kinds) { try { Junk.Scan(k, token); } catch (Exception ex) { Log.Error(ex); } } }).ContinueWith(t => After(() =>
            {
                busy = false; Fill();
                long all = kinds.Sum(k => k.Size), ticked = kinds.Where(k => k.On).Sum(k => k.Size);
                footer.Text = Fmt.Bytes(all) + " found, " + Fmt.Bytes(ticked) + " ticked. Click the box at the left of a row to tick or untick it.";
            }));
        }

        void RunClean()
        {
            var pick = kinds.Where(k => k.On && k.Scanned && k.Size > 0).ToList();
            if (busy || pick.Count == 0) return;
            if (MessageBox.Show(this, "Delete " + Fmt.Bytes(pick.Sum(k => k.Size)) + " of junk?\n\n" + string.Join("\n", pick.Select(k => "•  " + k.Name + "  (" + Fmt.Bytes(k.Size) + ")")) +
                    "\n\nThese files are deleted, not put in the Recycle Bin.", "Clean", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            busy = true; Fill();
            footer.Text = "Cleaning...";
            long freed = 0; int skipped = 0;
            Task.Run(() =>
            {
                foreach (var k in pick)
                {
                    long f; int s;
                    try { Junk.Clean(k, out f, out s); freed += f; skipped += s; } catch (Exception ex) { Log.Error(ex); }
                    try { Junk.Scan(k, CancellationToken.None); } catch (Exception ex) { Log.Error(ex); }
                }
            }).ContinueWith(t => After(() =>
            {
                busy = false; Fill();
                footer.Text = "Freed " + Fmt.Bytes(freed) + "." + (skipped > 0 ? " " + skipped.ToString("N0") + " files were in use or need administrator rights, so they stayed." : "");
            }));
        }

        void After(Action a)
        {
            if (IsDisposed) return;
            try { BeginInvoke(a); } catch (InvalidOperationException ex) { Log.Error(ex); }
        }
    }
}
