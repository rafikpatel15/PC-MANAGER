// PC Manager - Duplicate files: finds files with exactly the same content in a folder or drive.
// Files are grouped by size, then by a quick hash of their start and end, then by a full SHA-256, so
// only true copies end up in a set. "Tick extras" ticks all but the oldest of each set; Delete ticked
// sends them to the Recycle Bin and refuses to remove every copy of a set.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PCManager
{
    sealed class DupFile
    {
        public string Path;
        public long Size;
        public DateTime Modified;
        public int Set;
        public bool Ticked;
    }

    static class DupScan
    {
        public sealed class Progress { public long Files; public volatile string Now = ""; public volatile string Stage = "Listing files"; }

        public static List<List<DupFile>> Run(string root, long minSize, Progress p, CancellationToken stop)
        {
            var bySize = new Dictionary<long, List<DupFile>>();
            Walk(new DirectoryInfo(root), minSize, bySize, p, stop);
            var sets = new List<List<DupFile>>();
            p.Stage = "Comparing";
            foreach (var group in bySize.Values.Where(g => g.Count > 1).OrderByDescending(g => g[0].Size))
            {
                if (stop.IsCancellationRequested) break;
                long size = group[0].Size;
                // A quick look at the start and end first; the full hash only for files that still match.
                foreach (var quick in group.GroupBy(f => Hash(f.Path, size <= 2 * Chunk ? -1 : Chunk, p)).Where(g => g.Key != null && g.Count() > 1))
                {
                    var same = size <= 2 * Chunk ? quick.GroupBy(f => quick.Key) : quick.GroupBy(f => Hash(f.Path, -1, p));
                    foreach (var full in same.Where(g => g.Key != null && g.Count() > 1))
                    {
                        if (stop.IsCancellationRequested) break;
                        sets.Add(full.OrderBy(f => f.Modified).ToList());
                    }
                }
            }
            return sets.OrderByDescending(s => s[0].Size * (s.Count - 1)).ToList();
        }

        const int Chunk = 64 * 1024;

        static void Walk(DirectoryInfo dir, long minSize, Dictionary<long, List<DupFile>> bySize, Progress p, CancellationToken stop)
        {
            if (stop.IsCancellationRequested) return;
            p.Now = dir.FullName;
            try
            {
                foreach (var f in dir.EnumerateFiles())
                {
                    try
                    {
                        if ((f.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                        long len = f.Length;
                        if (len < Math.Max(1, minSize)) continue;
                        List<DupFile> g;
                        if (!bySize.TryGetValue(len, out g)) bySize[len] = g = new List<DupFile>();
                        g.Add(new DupFile { Path = f.FullName, Size = len, Modified = f.LastWriteTime });
                        Interlocked.Increment(ref p.Files);
                    }
                    catch (Exception ex) { Log.Error(ex); }
                }
                foreach (var d in dir.EnumerateDirectories())
                    if ((d.Attributes & FileAttributes.ReparsePoint) == 0) Walk(d, minSize, bySize, p, stop);
            }
            catch (UnauthorizedAccessException ex) { Log.Info("Duplicates: skipped (no access) " + ex.Message); } // folders only Windows or an administrator may read: skipped
            catch (IOException ex) { Log.Error(ex); }
        }

        // The SHA-256 of the whole file (part < 0) or of its first and last `part` bytes; null if it can't be read.
        static string Hash(string path, int part, Progress p)
        {
            p.Now = path;
            try
            {
                using (var sha = new SHA256CryptoServiceProvider())
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
                {
                    if (part < 0) return Convert.ToBase64String(sha.ComputeHash(fs));
                    var buf = new byte[part * 2];
                    int n = Read(fs, buf, 0, part);
                    fs.Seek(-part, SeekOrigin.End);
                    n += Read(fs, buf, n, part);
                    return Convert.ToBase64String(sha.ComputeHash(buf, 0, n));
                }
            }
            catch (Exception ex) { Log.Error(ex); return null; }
        }

        static int Read(Stream s, byte[] buf, int at, int count)
        {
            int got = 0, r;
            while (got < count && (r = s.Read(buf, at + got, count - got)) > 0) got += r;
            return got;
        }
    }

    sealed class DuplicatesWindow : Form
    {
        static DuplicatesWindow instance;
        readonly ListView list = Ui.List("", "Name", "Size", "Set", "Modified", "Folder");
        readonly ComboBox where = new ComboBox { Width = 190, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Text };
        readonly ComboBox minSize = new ComboBox { Width = 110, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Text };
        readonly Button scan = Ui.Btn("Scan", 70), extras = Ui.Btn("Tick extras", 96), none = Ui.Btn("Untick all", 90),
            show = Ui.Btn("Show in folder", 116), del = Ui.Btn("Delete ticked", 116);
        readonly Label footer = Ui.Text("", true);
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 300 };
        readonly List<string> places = new List<string>();
        static readonly long[] Mins = { 1, 100 * 1024, 1024 * 1024, 10 * 1024 * 1024, 100 * 1024 * 1024 };
        List<List<DupFile>> sets = new List<List<DupFile>>();
        CancellationTokenSource cts;
        DupScan.Progress prog;

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new DuplicatesWindow();
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
        }

        DuplicatesWindow()
        {
            Text = "Duplicate files - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(900, 540);
            MinimumSize = new Size(700, 340);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }

            foreach (var sf in new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures,
                                       Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.DesktopDirectory })
            {
                string path = Environment.GetFolderPath(sf);
                if (Directory.Exists(path) && !places.Contains(path)) places.Add(path);
            }
            string dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (Directory.Exists(dl)) places.Insert(1, dl);
            foreach (var d in DriveInfo.GetDrives())
                try { if (d.IsReady && d.DriveType == DriveType.Fixed) places.Add(d.Name); } catch (Exception logEx) { Log.Error(logEx); }
            foreach (var pl in places) where.Items.Add(pl);
            where.Items.Add("Choose a folder...");
            where.SelectedIndex = places.Count > 1 ? 1 : 0;
            minSize.Items.AddRange(new object[] { "Any size", "100 KB and up", "1 MB and up", "10 MB and up", "100 MB and up" });
            minSize.SelectedIndex = 2;
            where.Margin = minSize.Margin = new Padding(0, 3, 8, 0);
            del.BackColor = Theme.Selected; ((UiButton)del).Accent = Ui.HRed;

            var bar = Ui.Bar();
            bar.Controls.AddRange(new Control[] { where, minSize, scan, extras, none, show, del });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 30, BackColor = Theme.Panel };
            footer.Location = new Point(14, 6);
            foot.Controls.Add(footer);
            list.MultiSelect = false;
            Controls.Add(Ui.Box(list, Ui.HPink)); Controls.Add(foot); Controls.Add(bar);
            Ui.Fit(list, 34, 240, 80, 60, 130, 300);

            // The Set column: a small pill in the set's colour, so copies of one file read as a group.
            list.DrawSubItem += (s, e) =>
            {
                if (e.ColumnIndex != 3) return;
                var f = e.Item.Tag as DupFile;
                if (f == null) return;
                Ui.DrawRow(e.Graphics, e.Bounds, e.ItemIndex, e.Item.Selected, false);
                var hue = Ui.Hue(f.Set);
                int h = Math.Min(e.Bounds.Height - 8, list.Font.Height), w = Math.Min(e.Bounds.Width - 12, h * 3);
                var r = new Rectangle(e.Bounds.X + 8, e.Bounds.Y + (e.Bounds.Height - h) / 2, w, h);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var p = Ui.Round(r, h / 2f)) using (var br = new SolidBrush(hue)) e.Graphics.FillPath(br, p);
                TextRenderer.DrawText(e.Graphics, (f.Set + 1).ToString(), list.Font, r, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            };

            where.SelectedIndexChanged += delegate
            {
                if (where.SelectedIndex != where.Items.Count - 1) return;
                using (var dlg = new FolderBrowserDialog { Description = "Folder to look in" })
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK) { where.Items.Insert(where.Items.Count - 1, dlg.SelectedPath); where.SelectedIndex = where.Items.Count - 2; }
                    else where.SelectedIndex = 0;
                }
            };
            list.MouseClick += (s, e) => { var h = list.HitTest(e.Location); if (h.Item != null && h.Item.SubItems.IndexOf(h.SubItem) == 0) Toggle(h.Item); };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Space && list.SelectedItems.Count > 0) { Toggle(list.SelectedItems[0]); e.Handled = true; } };
            list.DoubleClick += delegate { var f = Picked(); if (f != null) try { Process.Start(f.Path); } catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name); } };
            scan.Click += delegate { if (cts != null) cts.Cancel(); else StartScan(); };
            extras.Click += delegate { foreach (var set in sets) for (int i = 0; i < set.Count; i++) set[i].Ticked = i > 0; Fill(); };
            none.Click += delegate { foreach (var set in sets) foreach (var f in set) f.Ticked = false; Fill(); };
            show.Click += delegate { var f = Picked(); if (f != null) try { Process.Start("explorer.exe", "/select,\"" + f.Path + "\""); } catch (Exception ex) { Log.Error(ex); } };
            del.Click += delegate { DeleteTicked(); };
            tick.Tick += delegate { var p = prog; if (p != null) footer.Text = p.Stage + "... " + Interlocked.Read(ref p.Files).ToString("N0") + " files · " + p.Now; };
            FormClosing += (s, e) => { if (cts != null) cts.Cancel(); };
            footer.Text = "Pick a folder and press Scan. Only files with exactly the same content are listed.";
            UpdateButtons();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        DupFile Picked() { return list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Tag as DupFile; }

        void Toggle(ListViewItem it) { var f = it.Tag as DupFile; if (f == null) return; f.Ticked = !f.Ticked; Fill(); }

        void StartScan()
        {
            string root = where.SelectedItem as string;
            if (root == null || !Directory.Exists(root)) { footer.Text = "Pick a folder first."; return; }
            long min = Mins[Math.Max(0, minSize.SelectedIndex)];
            cts = new CancellationTokenSource();
            prog = new DupScan.Progress();
            var token = cts.Token;
            var p = prog;
            sets = new List<List<DupFile>>();
            Fill();
            scan.Text = "Stop";
            UpdateButtons();
            tick.Start();
            var started = DateTime.UtcNow;
            Task.Run(() => DupScan.Run(root, min, p, token)).ContinueWith(t => After(() =>
            {
                tick.Stop();
                bool stopped = token.IsCancellationRequested;
                cts = null;
                scan.Text = "Scan";
                if (t.IsFaulted) { footer.Text = "Scan failed: " + t.Exception.GetBaseException().Message; UpdateButtons(); return; }
                sets = t.Result.Take(3000).ToList();
                for (int i = 0; i < sets.Count; i++) foreach (var f in sets[i]) f.Set = i;
                Fill();
                long waste = sets.Sum(s => s[0].Size * (s.Count - 1));
                footer.Text = (stopped ? "Stopped early. " : "") + (sets.Count == 0 ? "No duplicates found" : sets.Count.ToString("N0") + " sets of copies, " + Fmt.Bytes(waste) + " could be freed") +
                    " (" + Interlocked.Read(ref p.Files).ToString("N0") + " files looked at in " + Math.Max(1, (int)(DateTime.UtcNow - started).TotalSeconds) + " s). Tick extras keeps the oldest of each set.";
            }));
        }

        void Fill()
        {
            var keep = Picked();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var set in sets)
                foreach (var f in set)
                {
                    var it = new ListViewItem(f.Ticked ? "✓" : "") { Tag = f, Selected = f == keep };
                    it.SubItems.Add(Path.GetFileName(f.Path));
                    it.SubItems.Add(Fmt.Bytes(f.Size));
                    it.SubItems.Add("");
                    it.SubItems.Add(f.Modified.ToString("MMM d yyyy, h:mm tt"));
                    it.SubItems.Add(Path.GetDirectoryName(f.Path));
                    list.Items.Add(it);
                }
            list.EndUpdate();
            UpdateButtons();
        }

        void UpdateButtons()
        {
            bool ready = cts == null && sets.Count > 0;
            extras.Enabled = none.Enabled = show.Enabled = ready;
            del.Enabled = ready && sets.Any(s => s.Any(f => f.Ticked));
            where.Enabled = minSize.Enabled = cts == null;
        }

        void DeleteTicked()
        {
            var ticked = sets.SelectMany(s => s).Where(f => f.Ticked).ToList();
            if (ticked.Count == 0) return;
            if (sets.Any(s => s.All(f => f.Ticked)))
            {
                MessageBox.Show(this, "Every copy of a file is ticked in at least one set. Untick one copy of each to keep it.", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(this, "Move " + ticked.Count.ToString("N0") + " files (" + Fmt.Bytes(ticked.Sum(f => f.Size)) + ") to the Recycle Bin?\n\nOne copy of each file stays where it is.",
                    "Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            int failed = 0;
            foreach (var f in ticked) if (!DiskScan.Recycle(Handle, f.Path)) failed++;
            foreach (var s in sets) s.RemoveAll(f => !File.Exists(f.Path));
            sets = sets.Where(s => s.Count > 1).ToList();
            for (int i = 0; i < sets.Count; i++) foreach (var f in sets[i]) f.Set = i;
            Fill();
            footer.Text = (ticked.Count - failed).ToString("N0") + " moved to the Recycle Bin." + (failed > 0 ? " " + failed + " couldn't be moved (in use, or need administrator rights)." : "");
        }

        void After(Action a)
        {
            if (IsDisposed) return;
            try { BeginInvoke(a); } catch (InvalidOperationException ex) { Log.Error(ex); }
        }
    }
}
