// PC Manager - the main window: tabs [Speakers] [Downloads] [Library].
// Plain WinForms controls in the app's dark colours; the widget stays the quick view, this is the full one.

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using PCManager.Downloads;

namespace PCManager
{
    enum ManagerTab { Speakers, Downloads, Library }

    static class Ui
    {
        public static Button Btn(string text, int w = 96)
        {
            var b = new Button
            {
                Text = text, Width = w, Height = 28, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Text,
                Margin = new Padding(0, 0, 8, 0), UseVisualStyleBackColor = false, Cursor = Cursors.Hand,
            };
            b.FlatAppearance.BorderColor = Theme.Track;
            b.FlatAppearance.MouseOverBackColor = Theme.MenuHover;
            return b;
        }

        public static ListView List(params string[] columns)
        {
            var l = new ListView
            {
                View = View.Details, FullRowSelect = true, HideSelection = false, BorderStyle = BorderStyle.None, MultiSelect = true,
                BackColor = Theme.Card, ForeColor = Theme.Text, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9.5F),
                HeaderStyle = ColumnHeaderStyle.Nonclickable, OwnerDraw = true,
            };
            // Double-buffered, so the list does not flicker as the figures refresh twice a second.
            typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(l, true, null);
            foreach (var c in columns) l.Columns.Add(c);
            l.DrawColumnHeader += (s, e) =>
            {
                using (var br = new SolidBrush(Theme.Track)) e.Graphics.FillRectangle(br, e.Bounds);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, l.Font, Rectangle.Inflate(e.Bounds, -6, 0), Theme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            };
            l.DrawItem += (s, e) => { };
            // The last column takes the room that is left, so the header has no bare end.
            EventHandler fill = (s, e) =>
            {
                if (l.Columns.Count == 0 || l.ClientSize.Width < 50) return;
                int others = 0;
                for (int i = 0; i < l.Columns.Count - 1; i++) others += l.Columns[i].Width;
                int w = Math.Max(90, l.ClientSize.Width - others);
                if (l.Columns[l.Columns.Count - 1].Width != w) l.Columns[l.Columns.Count - 1].Width = w;
            };
            l.SizeChanged += fill;
            l.ColumnWidthChanged += (s, e) => { };
            l.HandleCreated += fill;
            l.Tag = fill;
            l.DrawSubItem += (s, e) =>
            {
                bool sel = e.Item.Selected;
                using (var br = new SolidBrush(sel ? Theme.Selected : Theme.Card)) e.Graphics.FillRectangle(br, e.Bounds);
                var tag = e.Item.Tag as DownloadItem;
                if (tag != null && e.ColumnIndex == 2) { DrawProgress(e.Graphics, e.Bounds, tag); return; }
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, l.Font, Rectangle.Inflate(e.Bounds, -6, 0), e.ColumnIndex == 0 ? Theme.Text : Theme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            };
            return l;
        }

        static void DrawProgress(Graphics g, Rectangle r, DownloadItem d)
        {
            var bar = new Rectangle(r.X + 6, r.Y + r.Height / 2 - 4, r.Width - 12, 8);
            if (bar.Width < 10) return;
            using (var br = new SolidBrush(Theme.Track)) g.FillRectangle(br, bar);
            var col = d.Status == Status.Failed ? Theme.Red : d.Status == Status.Completed ? Theme.Green : d.Status == Status.Paused ? Theme.Amber : Theme.Cyan;
            using (var br = new SolidBrush(col)) g.FillRectangle(br, new Rectangle(bar.X, bar.Y, (int)(bar.Width * d.Progress / 100), bar.Height));
        }

        public static Label Text(string text, bool muted = false)
        {
            return new Label { Text = text, AutoSize = true, ForeColor = muted ? Theme.Muted : Theme.Text, BackColor = Color.Transparent };
        }

        public static FlowLayoutPanel Bar()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(12, 8, 8, 4), BackColor = Theme.Panel, WrapContents = false };
        }

        public static void Fit(ListView l, params int[] widths)
        {
            for (int i = 0; i < widths.Length && i < l.Columns.Count; i++) l.Columns[i].Width = widths[i];
            var fill = l.Tag as EventHandler; if (fill != null) fill(l, EventArgs.Empty);
        }
    }

    sealed class ManagerForm : Form
    {
        readonly MonitorApp app;
        readonly List<Button> tabButtons = new List<Button>();
        readonly List<Control> pages = new List<Control>();
        readonly SpeakersPage speakers;
        readonly DownloadsPage downloads;
        readonly LibraryPage library;
        ManagerTab current;
        static ManagerForm instance;

        public static void Show(MonitorApp app, ManagerTab tab)
        {
            if (instance == null || instance.IsDisposed) instance = new ManagerForm(app);
            instance.Select(tab);
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
            instance.BringToFront();
        }

        // --snapshot: the three tabs drawn to PNG files without showing the window.
        public static void Snap(MonitorApp app, string dir)
        {
            var f = new ManagerForm(app);
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-5000, -5000);
            f.Show();
            string[] names = { "manager-speakers.png", "manager-downloads.png", "manager-library.png" };
            for (int i = 0; i < names.Length; i++)
            {
                f.Select((ManagerTab)i);
                Application.DoEvents();
                using (var bmp = new Bitmap(f.ClientSize.Width, f.ClientSize.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(Path.Combine(dir, names[i]), System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            f.Dispose();
        }

        ManagerForm(MonitorApp app)
        {
            this.app = app;
            Text = AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(820, 520);
            MinimumSize = new Size(640, 400);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            speakers = new SpeakersPage(app);
            downloads = new DownloadsPage(app);
            library = new LibraryPage(app);
            var tabs = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 6, 0, 0), BackColor = Theme.Panel };
            string[] names = { "Speakers", "Downloads", "Library" };
            var all = new Control[] { speakers, downloads, library };
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                var b = new Button
                {
                    Text = names[i], Width = 110, Height = 28, FlatStyle = FlatStyle.Flat, ForeColor = Theme.Muted, BackColor = Theme.Panel,
                    Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
                };
                b.FlatAppearance.BorderSize = 0;
                b.FlatAppearance.MouseOverBackColor = Theme.MenuHover;
                b.Click += delegate { Select((ManagerTab)index); };
                tabButtons.Add(b);
                tabs.Controls.Add(b);
                pages.Add(all[i]);
                all[i].Dock = DockStyle.Fill;
                all[i].Visible = false;
            }
            var body = new Panel { Dock = DockStyle.Fill };
            foreach (var p in pages) body.Controls.Add(p);
            Controls.Add(body);
            Controls.Add(tabs);
            // Closing the window only hides it: the widget and the tray stay.
            FormClosing += (s, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
            Select(ManagerTab.Speakers);
        }

        void Select(ManagerTab tab)
        {
            current = tab;
            for (int i = 0; i < pages.Count; i++)
            {
                bool on = i == (int)tab;
                pages[i].Visible = on;
                tabButtons[i].ForeColor = on ? Theme.Cyan : Theme.Muted;
                tabButtons[i].Font = new Font("Segoe UI" + (on ? " Semibold" : ""), 9.5F);
            }
            ((IPage)pages[(int)tab]).Shown();
        }
    }

    interface IPage { void Shown(); }

    // ---------------------------------------------------------------- Speakers --
    sealed class SpeakersPage : Panel, IPage
    {
        readonly MonitorApp app;
        readonly ListView list = Ui.List("Speaker", "Model", "Status");
        readonly Label status = Ui.Text("", true);
        readonly TrackBar volume = new TrackBar { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, Width = 220, Height = 28, BackColor = Theme.Panel };
        readonly Label volumeText = Ui.Text("Speaker volume");
        readonly Button castBtn = Ui.Btn("Cast to this"), stopBtn = Ui.Btn("Stop"), scanBtn = Ui.Btn("Scan");
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 700 };
        bool settingVolume;
        string signature = "";

        public SpeakersPage(MonitorApp app)
        {
            this.app = app;
            BackColor = Theme.Panel;
            var bar = Ui.Bar();
            bar.Controls.AddRange(new Control[] { castBtn, stopBtn, scanBtn });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 108, BackColor = Theme.Panel, Padding = new Padding(14, 8, 14, 8) };
            volumeText.Location = new Point(14, 10);
            volume.Location = new Point(10, 30);
            status.Location = new Point(14, 62);
            status.MaximumSize = new Size(760, 0);
            var resume = new CheckBox { Text = "Resume casting to the last speaker when PC Manager starts", AutoSize = true, ForeColor = Theme.Text, Location = new Point(300, 34), Checked = app.Settings.CastResume };
            resume.CheckedChanged += delegate { app.Settings.CastResume = resume.Checked; app.Settings.Save(); };
            foot.Controls.AddRange(new Control[] { volumeText, volume, status, resume });
            Controls.Add(list);
            Controls.Add(foot);
            Controls.Add(bar);
            Ui.Fit(list, 250, 200, 280);

            castBtn.Click += delegate { var d = Selected(); if (d != null) app.CastToSpeaker(d); };
            stopBtn.Click += delegate { app.StopCasting(); };
            scanBtn.Click += delegate { app.Caster.ScanAsync(); };
            list.DoubleClick += delegate { var d = Selected(); if (d != null) app.CastToSpeaker(d); };
            volume.ValueChanged += delegate
            {
                if (settingVolume) return;
                app.SetSpeakerVolume(volume.Value / 100.0);
            };
            timer.Tick += delegate { Refresh2(); };
            VisibleChanged += delegate { if (Visible) { timer.Start(); Refresh2(); } else timer.Stop(); };
        }

        CastDevice Selected()
        {
            if (list.SelectedItems.Count == 0) return null;
            return list.SelectedItems[0].Tag as CastDevice;
        }

        public void Shown()
        {
            if (app.Caster.Devices.Count == 0 && !app.Caster.Scanning) app.Caster.ScanAsync();
            Refresh2();
        }

        void Refresh2()
        {
            var c = app.Caster;
            var devices = c.Devices;
            var target = c.Target;
            string sig = string.Join("|", devices.Select(d => d.Id + d.Name)) + "/" + (c.Active && target != null ? target.Id + c.State : "") + "/" + c.Scanning;
            if (sig != signature)
            {
                signature = sig;
                string keep = Selected() == null ? null : Selected().Id;
                list.BeginUpdate();
                list.Items.Clear();
                foreach (var d in devices)
                {
                    bool on = c.Active && target != null && target.Id == d.Id;
                    string st = on ? (c.State == CastState.Casting ? "Casting" : c.State == CastState.Reconnecting ? "Reconnecting..." : "Connecting...") : "";
                    var it = new ListViewItem(d.Name + (d.IsGroup ? " (group)" : "")) { Tag = d, Selected = d.Id == keep || (keep == null && on) };
                    it.SubItems.Add(d.Model ?? "");
                    it.SubItems.Add(st);
                    list.Items.Add(it);
                }
                list.EndUpdate();
            }
            stopBtn.Enabled = c.Active;
            scanBtn.Enabled = !c.Scanning;
            scanBtn.Text = c.Scanning ? "Scanning..." : "Scan";
            if (!c.Active)
                status.Text = devices.Count == 0
                    ? (c.Scanning ? "Looking for speakers on your network..." : "No speakers found. The PC and the speaker must be on the same Wi-Fi network (set to Private).")
                    : "Pick a speaker and press Cast. All sound playing on this PC goes to it.";
            else
                status.Text = (c.Note ?? "") != "" ? c.Note : (c.State == CastState.Casting ? "Casting all PC sound" + (c.Lag >= 0 ? " (speaker " + c.Lag.ToString("0.0") + " s behind)" : "") : "Connecting...");
            status.ForeColor = c.Active && !string.IsNullOrEmpty(c.Note) ? Theme.Amber : Theme.Muted;
            volume.Enabled = c.Active;
            volumeText.Text = "Speaker volume" + (c.Active && c.Volume >= 0 ? "  " + (int)Math.Round(c.Volume * 100) + "%" : "");
            if (c.Active && c.Volume >= 0 && !volume.Focused)
            {
                settingVolume = true;
                volume.Value = Math.Max(0, Math.Min(100, (int)Math.Round(c.Volume * 100)));
                settingVolume = false;
            }
        }
    }

    // --------------------------------------------------------------- Downloads --
    sealed class DownloadsPage : Panel, IPage
    {
        readonly MonitorApp app;
        readonly ListView list = Ui.List("File", "Size", "Progress", "Speed", "Left", "Status");
        readonly Label footer = Ui.Text("", true);
        bool dirty = true;

        DownloadManager M { get { return app.Downloads; } }

        public DownloadsPage(MonitorApp app)
        {
            this.app = app;
            BackColor = Theme.Panel;
            var bar = Ui.Bar();
            var add = Ui.Btn("Add link", 84); var pause = Ui.Btn("Pause", 70); var resume = Ui.Btn("Resume", 76); var remove = Ui.Btn("Remove", 76);
            var folder = Ui.Btn("Show in folder", 124); var clear = Ui.Btn("Clear finished", 112); var browser = Ui.Btn("Browser setup", 112);
            bar.Controls.AddRange(new Control[] { add, pause, resume, remove, folder, clear, browser });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 26, BackColor = Theme.Panel };
            footer.Location = new Point(14, 5);
            foot.Controls.Add(footer);
            Controls.Add(list);
            Controls.Add(foot);
            Controls.Add(bar);
            Ui.Fit(list, 290, 80, 140, 90, 70, 130);

            add.Click += delegate { var f = new NewDownloadForm(M, this, null); f.Show(this); };
            pause.Click += delegate { foreach (var d in Picked()) M.Pause(d); };
            resume.Click += delegate { foreach (var d in Picked()) M.Start(d); };
            remove.Click += async delegate
            {
                var picked = Picked();
                if (picked.Count == 0) return;
                bool files = picked.Any(d => d.Status == Status.Completed && File.Exists(d.FilePath)) &&
                    MessageBox.Show(this, "Also delete the downloaded files from disk?", "Remove", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
                foreach (var d in picked) await M.Remove(d, files);
            };
            folder.Click += delegate { var d = Picked().FirstOrDefault(); if (d != null) DlShell.ShowInFolder(d.Status == Status.Completed ? d.FilePath : d.Folder); };
            clear.Click += delegate { M.ClearFinished(); };
            browser.Click += delegate { new BrowserSetupForm(app).Show(this); };
            list.DoubleClick += delegate { var d = Picked().FirstOrDefault(); if (d != null) app.OpenDownload(d); };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) remove.PerformClick(); };

            M.Items.CollectionChanged += delegate { dirty = true; };
            M.Ticked += delegate { if (Visible) Sync(); };
            VisibleChanged += delegate { if (Visible) Sync(); };
        }

        List<DownloadItem> Picked() { return list.SelectedItems.Cast<ListViewItem>().Select(i => (DownloadItem)i.Tag).ToList(); }

        public void Shown() { dirty = true; Sync(); }

        void Sync()
        {
            if (dirty)
            {
                dirty = false;
                var keep = new HashSet<DownloadItem>(Picked());
                list.BeginUpdate();
                list.Items.Clear();
                foreach (var d in M.Items)
                {
                    var it = new ListViewItem(d.FileName ?? "") { Tag = d, Selected = keep.Contains(d) };
                    for (int i = 0; i < 5; i++) it.SubItems.Add("");
                    list.Items.Add(it);
                }
                list.EndUpdate();
            }
            foreach (ListViewItem it in list.Items)
            {
                var d = (DownloadItem)it.Tag;
                it.Text = d.FileName ?? "";
                it.SubItems[1].Text = d.SizeText;
                it.SubItems[2].Text = d.Progress.ToString("0") + "%";
                it.SubItems[3].Text = d.SpeedText;
                it.SubItems[4].Text = d.LeftText;
                it.SubItems[5].Text = d.StateText;
            }
            list.Invalidate();
            int running = M.Items.Count(i => i.Status == Status.Downloading);
            footer.Text = M.Items.Count == 0
                ? "No downloads yet. Click a download in your browser (with the PC Manager extension), or press Add link."
                : M.Items.Count + " downloads · " + running + " running" + (M.TotalSpeed > 0 ? " · " + Format.Bytes((long)M.TotalSpeed) + "/s" : "");
        }
    }

    // ----------------------------------------------------------------- Library --
    sealed class LibraryPage : Panel, IPage
    {
        readonly MonitorApp app;
        readonly ListView list = Ui.List("Title", "Artist", "Length");
        readonly TextBox search = new TextBox { Width = 200, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        readonly Label footer = Ui.Text("", true);
        string shown = "";

        public LibraryPage(MonitorApp app)
        {
            this.app = app;
            BackColor = Theme.Panel;
            var bar = Ui.Bar();
            var play = Ui.Btn("Play", 70); var files = Ui.Btn("Add files", 84); var folder = Ui.Btn("Add folder", 90); var clear = Ui.Btn("Clear all", 84);
            search.Margin = new Padding(8, 3, 0, 0);
            bar.Controls.AddRange(new Control[] { play, files, folder, clear, search });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 26, BackColor = Theme.Panel };
            footer.Location = new Point(14, 5);
            foot.Controls.Add(footer);
            Controls.Add(list);
            Controls.Add(foot);
            Controls.Add(bar);
            Ui.Fit(list, 380, 220, 90);

            play.Click += delegate { PlaySelected(); };
            list.DoubleClick += delegate { PlaySelected(); };
            files.Click += delegate { app.Player.AddFiles(this); };
            folder.Click += delegate { app.Player.AddFolder(this); };
            clear.Click += delegate
            {
                if (app.Player.Queue.Count > 0 && MessageBox.Show(this, "Remove all songs from the library list? The files stay on disk.", "Clear", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    app.Player.Clear();
            };
            search.TextChanged += delegate { Fill(); };
            app.Player.Changed += delegate { if (Visible) Fill(); };
            VisibleChanged += delegate { if (Visible) Fill(); };
        }

        public void Shown() { Fill(); }

        void PlaySelected()
        {
            if (list.SelectedItems.Count == 0) return;
            app.Player.PlayIndex((int)list.SelectedItems[0].Tag);
        }

        void Fill()
        {
            var p = app.Player;
            string q = search.Text.Trim();
            string sig = q + "|" + p.Queue.Count + "|" + p.Index + "|" + p.Scanning;
            if (sig == shown) return;
            shown = sig;
            list.BeginUpdate();
            list.Items.Clear();
            for (int i = 0; i < p.Queue.Count && list.Items.Count < 5000; i++)
            {
                var info = p.Info(i);
                if (q.Length > 0 && (info.Title ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                    (info.Artist ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                    Path.GetFileName(p.Queue[i]).IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var it = new ListViewItem((i == p.Index ? "▶ " : "") + info.Title) { Tag = i };
                it.SubItems.Add(info.Artist ?? "");
                var t = TimeSpan.FromSeconds(info.Seconds);
                it.SubItems.Add(info.Seconds > 0 ? (int)t.TotalMinutes + ":" + t.Seconds.ToString("00") : "");
                list.Items.Add(it);
            }
            list.EndUpdate();
            footer.Text = p.Scanning ? "Reading the folder..." : p.Queue.Count == 0 ? "The library is empty. Add files or a folder, or let finished audio downloads land here." : p.Queue.Count + " songs";
        }
    }

    // --------------------------------------------------------- New download --
    sealed class NewDownloadForm : Form
    {
        readonly DownloadManager manager;
        readonly DownloadItem item;
        readonly TextBox url = new TextBox(), name = new TextBox(), folder = new TextBox();
        readonly Label info = Ui.Text("", true);
        readonly CheckBox dontAsk = new CheckBox { Text = "Don't ask again for this file type", AutoSize = true, ForeColor = Theme.Muted };
        readonly CancellationTokenSource cts = new CancellationTokenSource();

        public NewDownloadResult Result = NewDownloadResult.Cancelled;
        public bool DontAskAgain { get { return dontAsk.Checked; } }

        public NewDownloadForm(DownloadManager manager, Control owner, DownloadItem from)
        {
            this.manager = manager;
            bool fromBrowser = from != null;
            item = from ?? new DownloadItem { Source = "Manual" };
            Text = "New download";
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(520, 250);
            TopMost = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            AddRow("Link", url, 14, 0);
            AddRow("Save as", name, 62, 0);
            AddRow("Folder", folder, 110, 70);
            var browse = Ui.Btn("Browse", 60);
            browse.Location = new Point(446, 128);
            browse.Click += delegate
            {
                using (var d = new FolderBrowserDialog { SelectedPath = folder.Text })
                    if (d.ShowDialog(this) == DialogResult.OK) folder.Text = d.SelectedPath;
            };
            Controls.Add(browse);
            info.Location = new Point(14, 164);
            Controls.Add(info);
            dontAsk.Location = new Point(14, 188);
            dontAsk.Visible = fromBrowser;
            Controls.Add(dontAsk);
            var go = Ui.Btn("Download", 90); var later = Ui.Btn("Later", 70); var cancel = Ui.Btn("Cancel", 70); var use = Ui.Btn("Use browser", 96);
            go.Location = new Point(14, 212); later.Location = new Point(112, 212); cancel.Location = new Point(190, 212); use.Location = new Point(410, 212);
            use.Visible = fromBrowser;
            go.BackColor = Theme.Selected;
            go.Click += delegate { Finish(true); };
            later.Click += delegate { Finish(false); };
            cancel.Click += delegate { Result = NewDownloadResult.Cancelled; Close(); };
            use.Click += delegate { Result = NewDownloadResult.Browser; Close(); };
            Controls.AddRange(new Control[] { go, later, cancel, use });
            AcceptButton = go;
            CancelButton = cancel;

            url.Text = item.Url ?? ClipboardLink();
            url.ReadOnly = fromBrowser;
            name.Text = item.FileName ?? "";
            folder.Text = item.Folder ?? "";
            url.TextChanged += delegate { if (!fromBrowser) Probe(false); };
            name.TextChanged += delegate { if (string.IsNullOrEmpty(item.Folder)) folder.Text = manager.Settings.FolderFor(Categories.Of(name.Text)); };
            Shown += delegate { Probe(true); };
            FormClosed += delegate { cts.Cancel(); };
        }

        static string ClipboardLink()
        {
            try
            {
                var t = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
                Uri u;
                return Uri.TryCreate(t, UriKind.Absolute, out u) && (u.Scheme == "http" || u.Scheme == "https") ? t : "";
            }
            catch (Exception) { return ""; }
        }

        void AddRow(string label, TextBox box, int y, int rightPad)
        {
            var l = Ui.Text(label, true);
            l.Location = new Point(14, y);
            box.Location = new Point(14, y + 18);
            box.Width = 492 - rightPad;
            box.BackColor = Theme.Card;
            box.ForeColor = Theme.Text;
            box.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(l);
            Controls.Add(box);
        }

        int probeId;

        async void Probe(bool first)
        {
            Uri u;
            if (!Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https")) { info.Text = "Paste a link to a file."; return; }
            int mine = ++probeId;
            info.Text = "Checking the link...";
            var probe = new DownloadItem { Url = url.Text.Trim(), PageUrl = item.PageUrl, Cookies = item.Cookies, UserAgent = item.UserAgent };
            try
            {
                var p = await Http.Probe(probe, cts.Token);
                if (mine != probeId || IsDisposed) return;
                item.Size = p.Size;
                if (string.IsNullOrWhiteSpace(name.Text) || !first || item.FileName == null) { if (!string.IsNullOrEmpty(p.FileName)) name.Text = p.FileName; }
                info.Text = (p.Size > 0 ? Format.Bytes(p.Size) : "Size unknown") + (p.Resumable ? " · can resume" : " · no resume");
            }
            catch (Exception ex)
            {
                if (mine != probeId || IsDisposed) return;
                info.Text = "Can't check this link: " + Friendly.Error(ex.Message);
                if (string.IsNullOrWhiteSpace(name.Text)) { Uri x; if (Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out x)) name.Text = Http.Sanitize(Http.NameFromUrl(x)) ?? "download"; }
            }
        }

        void Finish(bool start)
        {
            Uri u;
            if (!Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https")) { info.Text = "That isn't a web link."; return; }
            item.Url = url.Text.Trim();
            item.FileName = Http.Sanitize(name.Text) ?? "download";
            item.Folder = string.IsNullOrWhiteSpace(folder.Text) ? manager.Settings.FolderFor(Categories.Of(item.FileName)) : folder.Text.Trim();
            item.Category = Categories.Of(item.FileName);
            item.Size = -1;
            try { Directory.CreateDirectory(item.Folder); } catch (Exception) { info.Text = "Can't use that folder."; return; }
            manager.Add(item, start);
            Result = start ? NewDownloadResult.Started : NewDownloadResult.Later;
            Close();
        }
    }

    // -------------------------------------------------------- Browser setup --
    sealed class BrowserSetupForm : Form
    {
        public BrowserSetupForm(MonitorApp app)
        {
            Text = "Browser setup";
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(560, 340);
            var intro = Ui.Text("Add the PC Manager extension to your browser, once, so its downloads and Download buttons come here.", true);
            intro.MaximumSize = new Size(530, 0);
            intro.Location = new Point(14, 12);
            Controls.Add(intro);
            var steps = Ui.Text("1. Press a browser's button: its Extensions page address is copied and the browser opens.\n" +
                                "2. Paste the address in the address bar, turn on Developer mode.\n" +
                                "3. Click \"Load unpacked\" and choose the folder shown below (also copied).", false);
            steps.MaximumSize = new Size(530, 0);
            steps.Location = new Point(14, 52);
            Controls.Add(steps);
            var dir = BrowserList.ExtensionDir;
            var folder = new TextBox { Text = dir, ReadOnly = true, Width = 440, Location = new Point(14, 118), BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
            var copy = Ui.Btn("Copy", 70); copy.Location = new Point(462, 115);
            copy.Click += delegate { try { Clipboard.SetText(dir); } catch (Exception) { } };
            Controls.Add(folder); Controls.Add(copy);
            int y = 160;
            var found = BrowserList.Installed();
            foreach (var b in found)
            {
                var info = b;
                var btn = Ui.Btn(b.Name, 120);
                btn.Location = new Point(14, y);
                btn.Click += delegate
                {
                    try { Clipboard.SetText(info.ExtensionsPage); } catch (Exception) { }
                    BrowserList.Open(info);
                };
                var hint = Ui.Text("opens " + b.ExtensionsPage + "  ·  Developer mode: " + b.DevModeWhere, true);
                hint.Location = new Point(142, y + 6);
                Controls.Add(btn); Controls.Add(hint);
                y += 34;
            }
            if (found.Count == 0) { var none = Ui.Text("No Chrome, Edge, Brave, Opera or Vivaldi found.", true); none.Location = new Point(14, y); Controls.Add(none); }
            var connected = app.Bridge.Browsers;
            var state = Ui.Text(connected.Count == 0 ? "Not connected yet: no browser has the extension running." : "Connected: " + string.Join(", ", connected), connected.Count == 0);
            state.ForeColor = connected.Count == 0 ? Theme.Muted : Theme.Green;
            state.Location = new Point(14, 308);
            Controls.Add(state);
        }
    }
}
