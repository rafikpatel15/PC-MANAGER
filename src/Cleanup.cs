using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace PCManager
{
    // -------------------------------------------------------------- cleanup --
    // One-click cleanup: your temp folder, the Recycle Bin, the browsers' caches (only the cache:
    // never logins, history or cookies) and Windows' own temp and update leftovers (the last asks
    // for admin each time, through a second copy of this exe started with "--clean-windows").
    // Each is measured first and shown in the pop-out; nothing goes until Clean is clicked there.
    // Files in use are skipped, and so is a browser that's open.
    static class Cleaner
    {
        public enum Kind { Temp, Recycle, Browsers, Windows }

        public sealed class Item
        {
            public Kind Kind;
            public long Bytes = -1;   // measured: -1 while measuring
            public long Freed = -1;   // cleaned: -1 until then
            public string Note = "";
        }

        public static string Title(Kind k)
        {
            return k == Kind.Temp ? "Temp files" : k == Kind.Recycle ? "Recycle Bin" : k == Kind.Browsers ? "Browser caches" : "Windows temp + updates";
        }

        // The kinds turned on in Settings, in order.
        public static List<Kind> Chosen(Settings s)
        {
            var list = new List<Kind>();
            if (s.CleanTemp) list.Add(Kind.Temp);
            if (s.CleanRecycle) list.Add(Kind.Recycle);
            if (s.CleanBrowsers) list.Add(Kind.Browsers);
            if (s.CleanWindows) list.Add(Kind.Windows);
            return list;
        }

        // ---- measuring and cleaning (on a background thread)
        public static void Measure(Item it)
        {
            string note = "";
            long bytes = 0;
            try
            {
                switch (it.Kind)
                {
                    case Kind.Temp: bytes = DirSize(Path.GetTempPath()); break;
                    case Kind.Recycle:
                        long items;
                        bytes = RecycleBin(out items);
                        note = items == 0 ? "Empty" : items + (items == 1 ? " item" : " items") + " · gone for good";
                        break;
                    case Kind.Browsers:
                        var open = new List<string>();
                        foreach (var b in Browsers())
                        {
                            if (b.Running) { open.Add(b.Name); continue; }
                            foreach (var d in b.Dirs) bytes += DirSize(d);
                        }
                        note = open.Count > 0 ? string.Join(", ", open) + (open.Count == 1 ? " is" : " are") + " open: skipped" : "Cache only: logins and history stay";
                        break;
                    case Kind.Windows:
                        foreach (var d in WindowsDirs) bytes += DirSize(d);
                        note = "Asks for admin";
                        break;
                }
            }
            catch (Exception) { }
            it.Bytes = bytes;
            it.Note = note;
        }

        public static void Clean(Item it)
        {
            long freed = 0;
            string note = "";
            try
            {
                switch (it.Kind)
                {
                    case Kind.Temp: freed = CleanDir(Path.GetTempPath()); break;
                    case Kind.Recycle:
                        long items;
                        long before = RecycleBin(out items);
                        if (items > 0) SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4); // no confirm, no progress, no sound
                        freed = Math.Max(0, before - RecycleBin(out items));
                        break;
                    case Kind.Browsers:
                        var skipped = new List<string>();
                        foreach (var b in Browsers())
                        {
                            if (b.Running) { skipped.Add(b.Name); continue; }
                            foreach (var d in b.Dirs) freed += CleanDir(d);
                        }
                        if (skipped.Count > 0) note = string.Join(", ", skipped) + " open: skipped";
                        break;
                    case Kind.Windows: freed = CleanWindowsElevated(out note); break;
                }
            }
            catch (Exception) { }
            it.Freed = freed;
            if (note.Length > 0 || it.Kind != Kind.Browsers) it.Note = note;
        }

        // ---- the folders
        static long DirSize(string dir)
        {
            long total = 0;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(dir));
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                try
                {
                    foreach (var f in d.EnumerateFiles()) { try { total += f.Length; } catch (Exception) { } }
                    foreach (var sub in d.EnumerateDirectories())
                        if ((sub.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push(sub);
                }
                catch (Exception) { } // no access, or gone meanwhile
            }
            return total;
        }

        // Deletes what it can under dir (files in use are skipped), then the folders left empty;
        // dir itself stays. Returns the bytes deleted.
        static long CleanDir(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
            long freed = 0;
            var all = new List<DirectoryInfo>();
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(dir));
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                all.Add(d);
                try
                {
                    foreach (var f in d.EnumerateFiles())
                    {
                        try
                        {
                            long len = f.Length;
                            if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
                            f.Delete();
                            freed += len;
                        }
                        catch (Exception) { } // in use
                    }
                    foreach (var sub in d.EnumerateDirectories())
                        if ((sub.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push(sub);
                }
                catch (Exception) { }
            }
            // Deepest first, never the top folder itself.
            for (int i = all.Count - 1; i >= 1; i--)
                try { if (!all[i].EnumerateFileSystemInfos().Any()) all[i].Delete(); } catch (Exception) { }
            return freed;
        }

        static string[] WindowsDirs
        {
            get
            {
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                return new[] { Path.Combine(win, "Temp"), Path.Combine(win, @"SoftwareDistribution\Download") };
            }
        }

        // ---- the browsers: where each keeps its cache, and whether it's running
        sealed class Browser { public string Name; public bool Running; public List<string> Dirs = new List<string>(); }

        static IEnumerable<Browser> Browsers()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var list = new List<Browser>();
            Chromium(list, "Chrome", "chrome", Path.Combine(local, @"Google\Chrome\User Data"));
            Chromium(list, "Edge", "msedge", Path.Combine(local, @"Microsoft\Edge\User Data"));
            Chromium(list, "Brave", "brave", Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"));
            foreach (var opera in new[] { "Opera Stable", "Opera GX Stable" })
            {
                string dir = Path.Combine(local, @"Opera Software\" + opera);
                if (!Directory.Exists(dir)) continue;
                var b = new Browser { Name = opera.StartsWith("Opera GX") ? "Opera GX" : "Opera", Running = Running("opera") };
                foreach (var c in new[] { "Cache", "Code Cache", "GPUCache" }) b.Dirs.Add(Path.Combine(dir, c));
                list.Add(b);
            }
            string ff = Path.Combine(local, @"Mozilla\Firefox\Profiles");
            if (Directory.Exists(ff))
            {
                var b = new Browser { Name = "Firefox", Running = Running("firefox") };
                try { foreach (var p in Directory.GetDirectories(ff)) b.Dirs.Add(Path.Combine(p, "cache2")); } catch (Exception) { }
                list.Add(b);
            }
            return list;
        }

        static void Chromium(List<Browser> list, string name, string process, string userData)
        {
            if (!Directory.Exists(userData)) return;
            var b = new Browser { Name = name, Running = Running(process) };
            try
            {
                foreach (var p in Directory.GetDirectories(userData))
                {
                    string n = Path.GetFileName(p);
                    if (n != "Default" && !n.StartsWith("Profile ", StringComparison.Ordinal) && n != "Guest Profile") continue;
                    foreach (var c in new[] { "Cache", "Code Cache", "GPUCache" }) b.Dirs.Add(Path.Combine(p, c));
                }
            }
            catch (Exception) { }
            b.Dirs.Add(Path.Combine(userData, "ShaderCache"));
            b.Dirs.Add(Path.Combine(userData, "GrShaderCache"));
            list.Add(b);
        }

        static bool Running(string process)
        {
            var found = Process.GetProcessesByName(process);
            foreach (var p in found) p.Dispose();
            return found.Length > 0;
        }

        // ---- the Recycle Bin
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, int dwFlags);

        static long RecycleBin(out long items)
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO)) };
            items = 0;
            if (SHQueryRecycleBin(null, ref info) != 0) return 0;
            items = info.i64NumItems;
            return info.i64Size;
        }

        // ---- Windows' own folders, with admin
        static bool IsAdmin
        {
            get { using (var id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
        }

        // Starts this exe again as admin to clean them (Windows asks first), and reads back how much
        // it freed. Declining the prompt frees nothing.
        static long CleanWindowsElevated(out string note)
        {
            note = "";
            if (IsAdmin) return CleanWindowsHere();
            string result = Path.Combine(Path.GetTempPath(), "PCManager-clean-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath, "--clean-windows=\"" + result + "\"") { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                using (var p = Process.Start(psi))
                {
                    if (p == null || !p.WaitForExit(10 * 60 * 1000)) { note = "Didn't finish"; return 0; }
                }
                long freed;
                if (File.Exists(result) && long.TryParse(File.ReadAllText(result).Trim(), out freed)) return freed;
                note = "Nothing freed";
                return 0;
            }
            catch (Win32Exception) { note = "Admin not given: skipped"; return 0; }
            finally { try { File.Delete(result); } catch (Exception) { } }
        }

        static long CleanWindowsHere()
        {
            long freed = 0;
            foreach (var d in WindowsDirs) freed += CleanDir(d);
            return freed;
        }

        // "PCManager.exe --clean-windows=<file>" (run as admin by the app): cleans Windows' temp and
        // update leftovers and writes how many bytes went to file.
        public static void RunElevated(string resultFile)
        {
            long freed = 0;
            try { freed = CleanWindowsHere(); } catch (Exception) { }
            try { File.WriteAllText(resultFile, freed.ToString(CultureInfo.InvariantCulture)); } catch (Exception) { }
        }
    }

    // ------------------------------------------------------- cleanup drawer --
    // From the cleanup bead: each chosen kind on its own coloured tile with how much it would free
    // (measured as it opens), the total, and Clean. While cleaning, then once done, each tile shows
    // what went, and the button reads "Freed 4.9 GB". "Choose what to clean" opens Settings.
    class CleanupDrawer : Drawer
    {
        const float W = 320, Pad = 14, Gap = 8, Row1 = 44, ItemH = 54;
        const int CleanPart = 1, SettingsPart = 2;
        enum Stage { Measuring, Ready, Cleaning, Done }

        readonly List<Cleaner.Item> items = new List<Cleaner.Item>();
        Stage stage = Stage.Measuring;
        long freedTotal;
        int run; // which opening the background work belongs to

        public CleanupDrawer(MonitorApp app) : base(app) { }

        static readonly Color[] Colors = { TBlue, TGreen, TViolet, TOrange };

        float ItemsBottom { get { return Row1 + Math.Max(1, items.Count) * (ItemH + Gap); } }
        RectangleF CleanRect { get { return new RectangleF(Pad, ItemsBottom + 30, W - 2 * Pad, 34); } }
        RectangleF SettingsRect { get { return new RectangleF(W / 2 - 90, CleanRect.Bottom + 8, 180, 20); } }
        float H { get { return SettingsRect.Bottom + 10; } }

        protected override SizeF BaseSize { get { return new SizeF(W, H); } }

        // Measured each time it opens.
        protected override void Opening()
        {
            items.Clear();
            foreach (var kind in Cleaner.Chosen(app.Settings)) items.Add(new Cleaner.Item { Kind = kind });
            stage = items.Count == 0 ? Stage.Ready : Stage.Measuring;
            freedTotal = 0;
            int mine = ++run;
            if (items.Count == 0) return;
            var work = items.ToList();
            new Thread(() =>
            {
                foreach (var it in work)
                {
                    Cleaner.Measure(it);
                    app.Post(() => { if (mine == run) Render(); });
                }
                app.Post(() => { if (mine == run && stage == Stage.Measuring) { stage = Stage.Ready; Render(); } });
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
        }

        // For --snapshot: made-up sizes (and, done, what was freed), without touching anything.
        public void Preview(bool done)
        {
            items.Clear();
            long[] sizes = { 3435973837L, 1181116006L, 629145600L, 412316860L };
            string[] notes = { "", "214 items · gone for good", "Chrome is open: skipped", "Asks for admin" };
            for (int i = 0; i < 4; i++)
                items.Add(new Cleaner.Item { Kind = (Cleaner.Kind)i, Bytes = sizes[i], Note = notes[i], Freed = done ? sizes[i] : -1 });
            stage = done ? Stage.Done : Stage.Ready;
            freedTotal = done ? sizes.Sum() : 0;
        }

        long Total { get { return items.Where(i => i.Bytes > 0).Sum(i => i.Bytes); } }

        protected override int PartAt(PointF u)
        {
            if (CleanRect.Contains(u) && (stage == Stage.Ready && Total > 0 || stage == Stage.Done)) return CleanPart;
            if (SettingsRect.Contains(u)) return SettingsPart;
            return -1;
        }

        protected override void ClickPart(int part, PointF u)
        {
            if (part == SettingsPart) { app.CloseDrawers(); app.OpenSettings(SettingsForm.ToolsTab); return; }
            if (part != CleanPart) return;
            if (stage == Stage.Done) { app.CloseDrawers(); return; }
            stage = Stage.Cleaning;
            Render();
            int mine = run;
            var work = items.ToList();
            new Thread(() =>
            {
                foreach (var it in work)
                {
                    if (it.Bytes <= 0 && it.Kind != Cleaner.Kind.Windows) { it.Freed = 0; continue; }
                    Cleaner.Clean(it);
                    app.Post(() => { if (mine == run) Render(); });
                }
                app.Post(() =>
                {
                    if (mine != run) return;
                    freedTotal = work.Sum(i => Math.Max(0, i.Freed));
                    stage = Stage.Done;
                    Render();
                    app.Data.RefreshDrives(true);
                });
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
        }

        protected override void Draw(Graphics g, float k)
        {
            var f = fonts;
            Gfx.GlassPanel(g, new RectangleF(0.5f * k, 0.5f * k, W * k - k, H * k - k), 18 * k, k, TGreen, MainWidget.EdgeA, MainWidget.EdgeB, Color.Empty);
            DrawClose(g, k);
            Gfx.Text(g, "Cleanup", f.Title, Gfx.Ink, (Pad + 4) * k, (Pad - 3) * k);
            string state = stage == Stage.Measuring ? "Measuring…" : stage == Stage.Cleaning ? "Cleaning…" : "";
            if (state.Length > 0) Gfx.Text(g, state, f.SmallBold, Gfx.InkSoft, (W - 44) * k, (Pad - 1) * k, StringAlignment.Far);

            if (items.Count == 0)
                Gfx.Text(g, "Nothing chosen to clean.", f.Body, Gfx.InkSoft, W / 2 * k, (Row1 + 18) * k, StringAlignment.Center);
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                var u = new RectangleF(Pad, Row1 + i * (ItemH + Gap), W - 2 * Pad, ItemH);
                Tile(g, k, u, Colors[(int)it.Kind]);
                TileLabel(g, k, u, Cleaner.Title(it.Kind));
                string big = stage == Stage.Done || it.Freed >= 0 ? (it.Freed >= 0 ? "Freed " + Fmt.Bytes(it.Freed) : "…")
                           : it.Bytes < 0 ? "…" : it.Kind == Cleaner.Kind.Windows && it.Bytes == 0 ? "?" : Fmt.Bytes(it.Bytes);
                Big(g, big, 20 * k, 12 * k, Color.White, (u.Right - 10) * k, (u.Y + 15) * k, (u.Width * 0.55f) * k, StringAlignment.Far);
                if (it.Note.Length > 0)
                    Gfx.TextFit(g, it.Note, f.Tiny, Color.FromArgb(230, 255, 255, 255), (u.X + 10) * k, (u.Bottom - 19) * k, (u.Width - 20) * k);
            }

            // The total and the button.
            float ty = ItemsBottom + 4;
            string total = stage == Stage.Done ? "All done" : stage == Stage.Measuring ? "Adding it up…" : Total > 0 ? Fmt.Bytes(Total) + " can be freed" : items.Count > 0 ? "Nothing to free" : "";
            Gfx.Text(g, total, f.Bold, Gfx.Ink, W / 2 * k, ty * k, StringAlignment.Center);
            string label = stage == Stage.Done ? "Freed " + Fmt.Bytes(freedTotal) + "  ·  Close" : stage == Stage.Cleaning ? "Cleaning…" : "Clean " + (Total > 0 ? Fmt.Bytes(Total) : "");
            bool can = stage == Stage.Ready && Total > 0 || stage == Stage.Done;
            PillButton(g, k, CleanRect, label.Trim(), can ? (stage == Stage.Done ? TGreen : TTeal) : Color.FromArgb(90, 100, 120), can && hotPart == CleanPart);
            Gfx.Text(g, "Choose what to clean…", f.Tiny, hotPart == SettingsPart ? Color.White : Gfx.InkSoft, W / 2 * k, (SettingsRect.Y + 3) * k, StringAlignment.Center);
        }
    }
}
