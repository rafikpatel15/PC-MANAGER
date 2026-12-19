// PC Manager - playlists (named .m3u8 files), album art (the Windows thumbnail of the song file,
// which is its embedded cover) and the mini player: a small always-on-top control with the cover.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace PCManager
{
    // Named playlists: one UTF-8 .m3u8 per name in <settings folder>\Playlists.
    static class Playlists
    {
        public static string Folder { get { return Path.Combine(Settings.Folder, "Playlists"); } }

        public static string[] Names()
        {
            try
            {
                if (!Directory.Exists(Folder)) return new string[0];
                return Directory.GetFiles(Folder, "*.m3u8").Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch (IOException) { return new string[0]; }
        }

        static string PathOf(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return Path.Combine(Folder, name.Trim() + ".m3u8");
        }

        public static void Save(string name, IEnumerable<string> paths)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllLines(PathOf(name), new[] { "#EXTM3U" }.Concat(paths), new UTF8Encoding(false));
        }

        public static List<string> Load(string name)
        {
            var list = new List<string>();
            foreach (var raw in File.ReadAllLines(PathOf(name), Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length > 0 && line[0] != '#' && File.Exists(line)) list.Add(line);
            }
            return list;
        }

        public static void Delete(string name) { try { File.Delete(PathOf(name)); } catch (IOException logEx) { Log.Error(logEx); } }
    }

    // The cover of a song, as Windows shows it in Explorer. Null when the file has none.
    static class AlbumArt
    {
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(Size size, int flags, out IntPtr hbitmap); }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bind, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        static readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        public static Bitmap Get(string path, int size)
        {
            if (path == null) return null;
            string key = path + "|" + size;
            Bitmap b;
            if (cache.TryGetValue(key, out b)) return b;
            b = Read(path, size);
            if (cache.Count > 40) { foreach (var v in cache.Values) if (v != null) v.Dispose(); cache.Clear(); }
            cache[key] = b;
            return b;
        }

        static Bitmap Read(string path, int size)
        {
            try
            {
                var iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
                IShellItemImageFactory f;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out f) != 0 || f == null) return null;
                IntPtr h;
                // 0x8 THUMBNAILONLY: fail instead of returning the generic file icon; 0x1 BIGGERSIZEOK
                if (f.GetImage(new Size(size, size), 0x8 | 0x1, out h) != 0 || h == IntPtr.Zero) return null;
                try
                {
                    using (var raw = Image.FromHbitmap(h))
                    {
                        var copy = new Bitmap(raw.Width, raw.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        using (var g = Graphics.FromImage(copy)) g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
                        return copy;
                    }
                }
                finally { DeleteObject(h); }
            }
            catch (Exception) { return null; }
        }
    }

    sealed class MiniPlayer : Form
    {
        static MiniPlayer instance;
        readonly MonitorApp app;
        readonly Timer tick = new Timer { Interval = 500 };
        readonly Rectangle progress = new Rectangle(104, 70, 232, 8);
        readonly Rectangle[] buttons = { new Rectangle(104, 36, 34, 28), new Rectangle(144, 36, 34, 28), new Rectangle(184, 36, 34, 28) };
        Point drag;
        bool dragging;
        string artFor;
        Bitmap art;

        public static void ShowPlayer(MonitorApp app)
        {
            if (instance == null || instance.IsDisposed) instance = new MiniPlayer(app);
            if (!instance.Visible) instance.Show();
            instance.Activate();
        }

        MiniPlayer(MonitorApp app)
        {
            this.app = app;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            var wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(352, 96);
            Location = new Point(wa.Right - Width - 20, wa.Bottom - Height - 20);
            BackColor = Theme.Panel;
            DoubleBuffered = true;
            tick.Tick += delegate { Invalidate(); };
            app.Player.Changed += OnChanged;
            VisibleChanged += delegate { if (Visible) tick.Start(); else tick.Stop(); };
            FormClosed += delegate { tick.Stop(); app.Player.Changed -= OnChanged; };
        }

        void OnChanged() { if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(Invalidate)); }

        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; } } // drop shadow

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            var p = app.Player;
            string path = p.CurrentPath;
            var accent = path == null ? Theme.Cyan : Player.ColorOf(path);
            using (var pen = new Pen(Theme.Track)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

            // Cover, or a coloured tile with a note when the file has none.
            if (artFor != path) { artFor = path; art = AlbumArt.Get(path, 160); }
            var box = new Rectangle(12, 12, 72, 72);
            if (art != null) g.DrawImage(art, box);
            else
            {
                using (var b = new SolidBrush(accent)) g.FillRectangle(b, box);
                using (var f = new Font("Segoe UI Symbol", 26F)) g.DrawString("♫", f, Brushes.White, new RectangleF(box.X, box.Y + 12, box.Width, box.Height), new StringFormat { Alignment = StringAlignment.Center });
            }

            var info = p.NowInfo;
            using (var f = new Font("Segoe UI Semibold", 10F))
                TextRenderer.DrawText(g, info == null ? "Nothing playing" : info.Title, f, new Rectangle(100, 8, 220, 20), Theme.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            using (var f = new Font("Segoe UI", 8.5F))
                TextRenderer.DrawText(g, info == null ? "Add songs in the Library" : info.Artist ?? "", f, new Rectangle(100, 28, 220, 16), Theme.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            string[] glyphs = { "⏮", p.Playing ? "⏸" : "▶", "⏭" };
            using (var f = new Font("Segoe UI Symbol", 12F))
                for (int i = 0; i < 3; i++)
                {
                    var r = buttons[i];
                    r.Offset(0, 10);
                    if (i == 1) using (var b = new SolidBrush(accent)) g.FillEllipse(b, r.X + 2, r.Y - 1, 30, 30);
                    TextRenderer.DrawText(g, glyphs[i], f, new Rectangle(r.X, r.Y, r.Width, 28), Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }

            // Close mark, top right.
            using (var f = new Font("Segoe UI", 9F)) TextRenderer.DrawText(g, "✕", f, new Rectangle(Width - 26, 4, 22, 18), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);

            double dur = p.Duration, pos = p.Position;
            using (var b = new SolidBrush(Theme.Track)) g.FillRectangle(b, progress);
            if (dur > 0) using (var b = new SolidBrush(accent)) g.FillRectangle(b, progress.X, progress.Y, (int)(progress.Width * Math.Min(1, pos / dur)), progress.Height);
            using (var f = new Font("Segoe UI", 7.5F))
            {
                TextRenderer.DrawText(g, Clock(pos), f, new Rectangle(228, 40, 50, 14), Theme.Muted, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, dur > 0 ? Clock(dur) : "", f, new Rectangle(290, 40, 50, 14), Theme.Muted, TextFormatFlags.NoPadding | TextFormatFlags.Right);
            }
        }

        static string Clock(double s) { var t = TimeSpan.FromSeconds(Math.Max(0, s)); return (int)t.TotalMinutes + ":" + t.Seconds.ToString("00"); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            var p = app.Player;
            if (new Rectangle(Width - 28, 2, 26, 22).Contains(e.Location)) { Hide(); return; }
            for (int i = 0; i < 3; i++)
            {
                var r = buttons[i]; r.Offset(0, 10);
                if (r.Contains(e.Location)) { if (i == 0) p.Prev(); else if (i == 1) p.Toggle(); else p.Next(); Invalidate(); return; }
            }
            var bar = progress; bar.Inflate(0, 6);
            if (bar.Contains(e.Location) && p.Duration > 0) { p.Seek(p.Duration * (e.X - progress.X) / progress.Width); Invalidate(); return; }
            dragging = true; drag = e.Location;
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (dragging) Location = new Point(Left + e.X - drag.X, Top + e.Y - drag.Y); }
        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; }
    }
}
