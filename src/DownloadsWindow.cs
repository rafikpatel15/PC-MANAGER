// PC Manager - the Downloads window, laid out as Internet Download Manager's: a toolbar, the
// categories and states on the left, every download in a sortable table (name, size, progress,
// speed, time left, website, date added), and the picked one's details in a card over the list while picked.
// The Library has a window of its own; casting lives in the volume card's Speakers pop-out.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using PCManager.Downloads;

namespace PCManager
{
    sealed class DownloadsWindow : Form
    {
        static DownloadsWindow instance;

        public static void ShowWindow(MonitorApp app)
        {
            if (instance == null || instance.IsDisposed) instance = new DownloadsWindow(app);
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
            instance.BringToFront();
        }

        // Opens the window with this download picked (its details card showing), e.g. from "Already in your downloads".
        public static void Reveal(MonitorApp app, DownloadItem d)
        {
            ShowWindow(app);
            var w = instance;
            w.ShowHistory(false);
            if (w.search.Text.Length > 0) w.search.Text = "";
            if (w.filters.SelectedIndex != 0) w.filters.SelectedIndex = 0;
            w.dirty = true;
            w.Sync();
            foreach (ListViewItem it in w.list.Items)
            {
                if (it.Tag != d) continue;
                w.list.SelectedItems.Clear();
                it.Selected = true;
                it.Focused = true;
                it.EnsureVisible();
                w.list.Focus();
                w.ShowPopup();
                break;
            }
        }

        // --snapshot: drawn to a PNG without showing it on screen.
        public static void Snap(MonitorApp app, string path, bool history = false)
        {
            using (var f = new DownloadsWindow(app) { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false })
            {
                f.Show();
                if (history) f.ShowHistory(true);
                if (f.list.Items.Count > 0) f.list.Items[0].Selected = true;
                f.Sync();
                Application.DoEvents();
                if (!history) f.ShowPopup();
                Application.DoEvents();
                using (var bmp = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
                    // DrawToBitmap puts overlapping children in the wrong order: the floating card goes on last.
                    if (!history)
                    {
                        if (!f.details.Visible) f.ShowPopup();
                        var at = f.PointToScreen(f.details.Location);
                        using (var card = new Bitmap(f.details.Width, f.details.Height))
                        using (var g = Graphics.FromImage(bmp))
                        {
                            f.details.DrawToBitmap(card, new Rectangle(Point.Empty, f.details.Size));
                            g.DrawImage(card, at.X - f.Left, at.Y - f.Top);
                        }
                    }
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
        }

        // The left column: every download, each category, then by state.
        sealed class Filter
        {
            public string Name; public Func<DownloadItem, bool> Has; public bool Heading;
            public override string ToString() { return Name; }
        }

        readonly MonitorApp app;
        readonly ListBox filters = new ListBox
        {
            Dock = DockStyle.Left, Width = 168, BorderStyle = BorderStyle.None, BackColor = Theme.Panel, ForeColor = Theme.Text,
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 26, IntegralHeight = false, Font = new Font("Segoe UI", 9.5F),
        };
        readonly ListView list = new ListView
        {
            View = View.Details, FullRowSelect = true, HideSelection = false, BorderStyle = BorderStyle.None, MultiSelect = true,
            BackColor = Theme.Card, ForeColor = Theme.Text, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9.5F),
            HeaderStyle = ColumnHeaderStyle.Clickable, OwnerDraw = true,
        };
        readonly TextBox search = new TextBox { Width = 180, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(12, 5, 0, 0) };
        Panel details;
        readonly Label detailName = new Label { AutoSize = false, AutoEllipsis = true, Font = new Font("Segoe UI Semibold", 10F), ForeColor = Theme.Text, UseMnemonic = false };
        readonly LinkLabel detailText = new LinkLabel { AutoSize = false, AutoEllipsis = true, ForeColor = Theme.Muted, UseMnemonic = false, LinkBehavior = LinkBehavior.HoverUnderline, LinkColor = Color.FromArgb(120, 178, 255), ActiveLinkColor = Color.FromArgb(170, 205, 255), VisitedLinkColor = Color.FromArgb(120, 178, 255) };
        readonly Label status = new Label { AutoSize = false, AutoEllipsis = true, ForeColor = Theme.Muted, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
        readonly Button resumeBtn, pauseBtn, deleteBtn, refreshBtn, folderBtn;
        readonly List<Filter> all = new List<Filter>();
        int sortColumn = 6;   // date added
        bool sortDown = true; // newest first
        bool dirty = true;
        string lastStates = "", lastCounts = "";
        string note;          // a message in the status line for a while (refresh link, errors)
        DateTime noteUntil;

        DownloadManager M { get { return app.Downloads; } }

        static readonly string[] Columns = { "File name", "Size", "Status", "Speed", "Time left", "Website", "Date added" };
        static readonly int[] Widths = { 280, 76, 132, 86, 74, 120, 124 };

        DownloadsWindow(MonitorApp app)
        {
            this.app = app;
            Text = "Downloads - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1060, 510);
            MinimumSize = new Size(720, 340);
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }

            // ---- the toolbar ----
            var bar = new UiBar { Dock = DockStyle.Top, Height = 52, Padding = new Padding(10, 11, 8, 6), BackColor = Theme.Panel, WrapContents = false };
            var add = Tool("+  Add URL", 92); add.BackColor = Theme.Selected; ((UiButton)add).Accent = Ui.HTeal;
            resumeBtn = Tool("▶  Resume", 84);
            pauseBtn = Tool("❚❚  Pause", 80);
            var pauseAll = Tool("Pause all", 76);
            deleteBtn = Tool("✕  Delete", 78);
            refreshBtn = Tool("↻  Refresh link", 112);
            folderBtn = Tool("Open folder", 92);
            var clear = Tool("Clear finished", 106);
            var settings = Tool("Settings", 76);

            bar.Controls.AddRange(new Control[] { add, resumeBtn, pauseBtn, pauseAll, deleteBtn, refreshBtn, folderBtn, clear, settings, search });

            // ---- the left column ----
            AddFilter("All downloads", i => true);
            foreach (var c in Categories.All) { var cat = c; AddFilter(c, i => i.Category == cat); }
            AddFilter("STATE", null);
            AddFilter("Unfinished", i => i.Status != Status.Completed);
            AddFilter("Finished", i => i.Status == Status.Completed);
            AddFilter("Failed", i => i.Status == Status.Failed);
            foreach (var f in all) filters.Items.Add(f);
            filters.SelectedIndex = 0;
            filters.DrawItem += DrawFilter;
            filters.SelectedIndexChanged += delegate { if (((Filter)filters.SelectedItem).Heading) filters.SelectedIndex = 0; dirty = true; ShowHistory(false); Sync(); };

            // ---- the table ----
            foreach (var c in Columns) list.Columns.Add(c);
            for (int i = 0; i < Widths.Length; i++) list.Columns[i].Width = (int)(Widths[i] * app.Scale);
            // The file name takes whatever room the other columns leave.
            list.Resize += delegate { FitNameColumn(); };
            typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(list, true, null);
            list.SmallImageList = new ImageList { ImageSize = new Size(1, list.Font.Height + 12) };
            list.DrawColumnHeader += DrawHeader;
            list.DrawItem += (s, e) => { };
            list.DrawSubItem += DrawCell;
            list.ColumnClick += (s, e) =>
            {
                if (sortColumn == e.Column) sortDown = !sortDown;
                else { sortColumn = e.Column; sortDown = e.Column == 1 || e.Column == 3 || e.Column == 6; }
                dirty = true;
                Sync();
            };
            list.SelectedIndexChanged += delegate
            {
                ShowDetails(); UpdateButtons();
                if (details == null) return;
                if (list.SelectedItems.Count == 0) HidePopup(); else { details.Invalidate(); if (details.Visible) PlacePopup(); }
            };
            list.DoubleClick += delegate { var d = Picked().FirstOrDefault(); if (d != null) app.OpenDownload(d); };
            list.ContextMenuStrip = RowMenu();

            // ---- the details of the picked download, and the status line ----
            // A card that floats over the list while a download is picked and the list has focus; gone otherwise.
            details = new Panel { Height = 100, Width = 900, BackColor = Theme.Card, Visible = false };
            typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(details, true, null);
            detailName.SetBounds(24, 12, 860, 22);
            detailText.SetBounds(24, 36, 860, 56);
            detailName.BackColor = detailText.BackColor = Color.Transparent;
            details.Paint += DrawDetails;
            detailName.Anchor = detailText.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            details.Controls.Add(detailName);
            details.Controls.Add(detailText);
            detailText.Links.Clear();
            detailText.LinkClicked += (s, e) => OpenLink(e.Link.LinkData as string);
            // When it shows: a click on a row, or moving through rows with the keys.
            list.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left && list.HitTest(e.Location).Item != null) ShowPopup(); };
            list.KeyUp += (s, e) =>
            {
                switch (e.KeyCode)
                {
                    case Keys.Up: case Keys.Down: case Keys.PageUp: case Keys.PageDown: case Keys.Home: case Keys.End: case Keys.Space: ShowPopup(); break;
                }
            };
            // When it goes: the list (or the card's link) loses focus, the window loses focus, Esc, or nothing picked.
            EventHandler lost = delegate { BeginInvoke((Action)delegate { if (!list.Focused && !details.ContainsFocus) HidePopup(); }); };
            list.LostFocus += lost;
            detailText.LostFocus += lost;
            Deactivate += delegate { HidePopup(); };
            list.Resize += delegate { if (details.Visible) PlacePopup(); };
            details.Resize += delegate { detailName.Width = detailText.Width = details.ClientSize.Width - detailName.Left * 2; details.Invalidate(); };
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 26, BackColor = Theme.Track, Padding = new Padding(12, 0, 12, 0) };
            foot.Controls.Add(status);
            var side = new Panel { Dock = DockStyle.Left, Width = 180, BackColor = Theme.Panel, Padding = new Padding(10, 12, 0, 10) };
            filters.Dock = DockStyle.Fill;
            side.Controls.Add(filters);
            // History: a small tab at the bottom of the left column; the log of finished downloads.
            historyBtn = new Button { Dock = DockStyle.Bottom, Height = 30, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft, BackColor = Theme.Panel, ForeColor = Theme.Text, Font = new Font("Segoe UI Semibold", 9F), Padding = new Padding(10, 0, 0, 0), UseMnemonic = false };
            historyBtn.FlatAppearance.BorderSize = 1;
            historyBtn.FlatAppearance.BorderColor = Ui.Mix(Ui.HViolet, Theme.Panel, 0.45);
            historyBtn.FlatAppearance.MouseOverBackColor = Ui.Mix(Ui.HViolet, Theme.Panel, 0.22);
            historyBtn.Click += delegate { ShowHistory(!historyOn); };
            side.Controls.Add(historyBtn);
            side.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 8, BackColor = Theme.Panel });

            mainBox = Ui.Box(list, Ui.HBlue);
            historyPage = BuildHistory();
            historyPage.Visible = false;
            Controls.Add(historyPage);
            Controls.Add(mainBox);
            Controls.Add(side);
            Controls.Add(details);
            Controls.Add(foot);
            Controls.Add(bar);

            // ---- what the buttons do ----
            add.Click += delegate { new NewDownloadForm(M, this, null).Show(this); };
            resumeBtn.Click += delegate { foreach (var d in Picked()) M.Start(d); };
            pauseBtn.Click += delegate { foreach (var d in Picked()) M.Pause(d); };
            pauseAll.Click += delegate
            {
                if (M.Items.Any(i => i.Status == Status.Downloading || i.Status == Status.Queued)) M.PauseAll();
                else M.StartAll();
            };
            deleteBtn.Click += async delegate
            {
                var picked = Picked();
                if (picked.Count == 0) return;
                bool files = picked.Any(d => d.Status == Status.Completed && File.Exists(d.FilePath)) &&
                    MessageBox.Show(this, "Also delete the downloaded file" + (picked.Count > 1 ? "s" : "") + " from disk?", "Delete",
                                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
                foreach (var d in picked) await M.Remove(d, files);
            };
            refreshBtn.Click += delegate { var d = Picked().FirstOrDefault(); if (d != null) RefreshLink(d); };
            folderBtn.Click += delegate
            {
                var d = Picked().FirstOrDefault();
                if (d != null) DlShell.ShowInFolder(d.Status == Status.Completed ? d.FilePath : d.Folder);
                else { try { Directory.CreateDirectory(M.Settings.Root); MonitorApp.Open(M.Settings.Root); } catch (Exception logEx) { Log.Error(logEx); } }
            };
            clear.Click += delegate { int n = M.ClearFinished(); Note(n == 0 ? "Nothing finished to clear." : n + " cleared from the list (the files stay on disk)."); };
            settings.Click += delegate { app.OpenSettings(SettingsForm.DownloadsTab); };
            search.TextChanged += delegate { dirty = true; Sync(); if (historyOn) FillHistory(); };
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape && details.Visible) { HidePopup(); e.Handled = true; }
                else if (e.KeyCode == Keys.Delete && list.Focused) { deleteBtn.PerformClick(); e.Handled = true; }
                else if (e.KeyCode == Keys.F && e.Control) { search.Focus(); e.Handled = true; }
                else if (e.KeyCode == Keys.A && e.Control && list.Focused) { foreach (ListViewItem it in list.Items) it.Selected = true; e.Handled = true; }
            };

            System.Collections.Specialized.NotifyCollectionChangedEventHandler onItems = delegate { dirty = true; };
            M.Items.CollectionChanged += onItems;
            FormClosed += delegate { M.Items.CollectionChanged -= onItems; };
            Action onHistory = () => { if (IsDisposed) return; if (InvokeRequired) BeginInvoke((Action)HistoryChanged); else HistoryChanged(); };
            DownloadHistory.Changed += onHistory;
            FormClosed += delegate { DownloadHistory.Changed -= onHistory; };
            M.Ticked += OnTick;
            BrowserLink.Refreshed += OnRefreshed;
            VisibleChanged += delegate { if (Visible) { dirty = true; Sync(); } };
            // Closing only hides it; the app and its downloads carry on.
            FormClosing += (s, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
            FormClosed += delegate { M.Ticked -= OnTick; BrowserLink.Refreshed -= OnRefreshed; };
            // Laid out in 96-dpi pixels; scaled once for the screen (fonts already follow it).
            if (Math.Abs(app.Scale - 1f) > 0.01f) Scale(new SizeF(app.Scale, app.Scale));
            filters.ItemHeight = (int)(30 * app.Scale);
            Sync();
            FitNameColumn();
            MarkHistoryButton();
        }

        void OnTick() { if (Visible) Sync(); }

        // ---- the details card: floats over the list, away from the picked row ----
        void ShowPopup()
        {
            if (historyOn || list.SelectedItems.Count == 0) { HidePopup(); return; }
            ShowDetails();
            PlacePopup();
            if (!details.Visible) { details.Visible = true; details.BringToFront(); }
            details.Invalidate();
        }

        void HidePopup()
        {
            if (details != null && details.Visible) details.Visible = false;
        }

        void PlacePopup()
        {
            var lr = RectangleToClient(list.RectangleToScreen(list.ClientRectangle));
            int margin = (int)(10 * app.Scale);
            int head = list.TopItem != null ? list.TopItem.Bounds.Top : (int)(28 * app.Scale);
            int w = Math.Max(100, lr.Width - 2 * margin);
            // Under the rows when the picked row is in the top half; over the top rows when it's lower down.
            var first = list.FocusedItem != null && list.FocusedItem.Selected ? list.FocusedItem : list.SelectedItems.Count > 0 ? list.SelectedItems[0] : null;
            bool low = first != null && first.Bounds.Top + first.Bounds.Height / 2 > head + (lr.Height - head) / 2;
            int y = low ? lr.Top + head + margin / 2 : lr.Bottom - details.Height - margin;
            var b = new Rectangle(lr.Left + margin, y, w, details.Height);
            if (details.Bounds != b) details.Bounds = b;
        }

        // ---- History: the log of finished downloads (when, website, file name), kept apart from the list ----
        Button historyBtn;
        Control mainBox, historyPage;
        bool historyOn;
        int hotLink = -1; // the history row whose website link the mouse is over
        readonly Font historyLinkFont = new Font("Segoe UI", 9.5F, FontStyle.Underline);
        readonly Label historyHead = new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Muted, UseMnemonic = false };
        readonly ListView historyList = new ListView
        {
            View = View.Details, FullRowSelect = true, HideSelection = false, BorderStyle = BorderStyle.None, MultiSelect = true,
            BackColor = Theme.Card, ForeColor = Theme.Text, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9.5F),
            HeaderStyle = ColumnHeaderStyle.Nonclickable, OwnerDraw = true,
        };

        Control BuildHistory()
        {
            var page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
            var top = new Panel { Dock = DockStyle.Top, Height = 40, BackColor = Theme.Panel, Padding = new Padding(4, 2, 0, 8) };
            var clearAll = Ui.Btn("Clear history", 108);
            ((UiButton)clearAll).Accent = Ui.HRed;
            clearAll.Dock = DockStyle.Right;
            clearAll.Click += delegate
            {
                if (DownloadHistory.Count == 0) return;
                if (MessageBox.Show(this, "Clear the whole download history? Your files stay where they are.", "Clear history",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) DownloadHistory.Clear();
            };
            top.Controls.Add(historyHead);
            top.Controls.Add(clearAll);

            foreach (var c in new[] { "File name", "Website", "Downloaded" }) historyList.Columns.Add(c);
            historyList.Columns[1].Width = (int)(190 * app.Scale);
            historyList.Columns[2].Width = (int)(200 * app.Scale);
            historyList.Resize += delegate
            {
                int w = Math.Max((int)(160 * app.Scale), historyList.ClientSize.Width - historyList.Columns[1].Width - historyList.Columns[2].Width - 2);
                if (historyList.Columns[0].Width != w) historyList.Columns[0].Width = w;
            };
            typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(historyList, true, null);
            historyList.SmallImageList = new ImageList { ImageSize = new Size(1, historyList.Font.Height + 10) };
            historyList.DrawColumnHeader += (s, e) => Ui.DrawHeader(e.Graphics, e.Bounds, e.Header.Text, e.ColumnIndex, historyList.Font, e.ColumnIndex == 2);
            historyList.DrawItem += (s, e) => { };
            historyList.DrawSubItem += (s, e) =>
            {
                bool sel = e.Item.Selected;
                Ui.DrawRow(e.Graphics, e.Bounds, e.ItemIndex, sel, e.ColumnIndex == 0);
                // The website is a link to the page the file came from.
                bool link = e.ColumnIndex == 1 && ((HistoryEntry)e.Item.Tag).OpenUrl != null;
                bool hot = link && hotLink == e.ItemIndex;
                var fore = e.ColumnIndex == 0 ? (sel ? Color.White : Theme.Text)
                         : link ? (sel ? Color.FromArgb(170, 205, 255) : Color.FromArgb(120, 178, 255))
                         : sel ? Color.FromArgb(214, 222, 236) : Theme.Muted;
                var font = hot ? historyLinkFont : historyList.Font;
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, font, Rectangle.Inflate(e.Bounds, -8, 0), fore,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            historyList.MouseMove += (s, e) =>
            {
                var hit = historyList.HitTest(e.Location);
                int over = hit.Item != null && hit.SubItem != null && hit.Item.SubItems.IndexOf(hit.SubItem) == 1
                           && ((HistoryEntry)hit.Item.Tag).OpenUrl != null ? hit.Item.Index : -1;
                if (over == hotLink) return;
                int was = hotLink;
                hotLink = over;
                historyList.Cursor = over >= 0 ? Cursors.Hand : Cursors.Default;
                if (was >= 0 && was < historyList.Items.Count) historyList.Invalidate(historyList.Items[was].SubItems[1].Bounds);
                if (over >= 0) historyList.Invalidate(historyList.Items[over].SubItems[1].Bounds);
            };
            historyList.MouseLeave += delegate
            {
                if (hotLink < 0) return;
                int was = hotLink;
                hotLink = -1;
                historyList.Cursor = Cursors.Default;
                if (was < historyList.Items.Count) historyList.Invalidate(historyList.Items[was].SubItems[1].Bounds);
            };
            historyList.MouseClick += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                var hit = historyList.HitTest(e.Location);
                if (hit.Item != null && hit.SubItem != null && hit.Item.SubItems.IndexOf(hit.SubItem) == 1)
                    OpenLink(((HistoryEntry)hit.Item.Tag).OpenUrl);
            };
            historyList.DoubleClick += delegate
            {
                if (historyList.SelectedItems.Count == 1) OpenLink(((HistoryEntry)historyList.SelectedItems[0].Tag).OpenUrl);
            };
            // Right-click: copy what a line says, or take just those lines out of the history.
            var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false };
            menu.Items.Add(new ToolStripMenuItem("Copy", null, delegate
            {
                var lines = historyList.SelectedItems.Cast<ListViewItem>().Select(i => i.Text + "\t" + i.SubItems[1].Text + "\t" + i.SubItems[2].Text);
                try { Clipboard.SetText(string.Join(Environment.NewLine, lines)); } catch (Exception logEx) { Log.Error(logEx); }
            }));
            var openItem = new ToolStripMenuItem("Open the page", null, delegate
            {
                foreach (var i in historyList.SelectedItems.Cast<ListViewItem>().Take(10)) OpenLink(((HistoryEntry)i.Tag).OpenUrl);
            });
            var copyLink = new ToolStripMenuItem("Copy link", null, delegate
            {
                var links = historyList.SelectedItems.Cast<ListViewItem>().Select(i => ((HistoryEntry)i.Tag).OpenUrl).Where(u => u != null);
                try { Clipboard.SetText(string.Join(Environment.NewLine, links)); } catch (Exception logEx) { Log.Error(logEx); }
            });
            menu.Items.Insert(0, openItem);
            menu.Items.Add(copyLink);
            menu.Items.Add(new ToolStripMenuItem("Remove from history", null, delegate
            {
                DownloadHistory.Remove(historyList.SelectedItems.Cast<ListViewItem>().Select(i => (HistoryEntry)i.Tag).ToList());
            }));
            menu.Opening += (s, e) =>
            {
                if (historyList.SelectedItems.Count == 0) { e.Cancel = true; return; }
                bool any = historyList.SelectedItems.Cast<ListViewItem>().Any(i => ((HistoryEntry)i.Tag).OpenUrl != null);
                openItem.Enabled = copyLink.Enabled = any;
            };
            historyList.ContextMenuStrip = menu;

            page.Controls.Add(Ui.Box(historyList, Ui.HViolet));
            page.Controls.Add(top);
            return page;
        }

        void ShowHistory(bool on)
        {
            if (historyPage == null || historyOn == on) return;
            historyOn = on;
            historyPage.Visible = on;
            mainBox.Visible = !on;
            if (on) HidePopup();
            if (on) { FillHistory(); historyPage.BringToFront(); }
            MarkHistoryButton();
            filters.Invalidate();
        }

        void HistoryChanged()
        {
            MarkHistoryButton();
            if (historyOn) FillHistory();
        }

        void MarkHistoryButton()
        {
            if (historyBtn == null) return;
            historyBtn.Text = "🕘  History  ·  " + DownloadHistory.Count;
            historyBtn.BackColor = historyOn ? Ui.Mix(Ui.HViolet, Theme.Panel, 0.36) : Theme.Panel;
            historyBtn.ForeColor = historyOn ? Color.White : Theme.Text;
        }

        void FillHistory()
        {
            var entries = DownloadHistory.All();
            string q = search.Text.Trim();
            var shown = q.Length == 0 ? entries : entries.Where(e => (e.FileName ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                                       (e.Site ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            hotLink = -1;
            historyList.Cursor = Cursors.Default;
            historyList.BeginUpdate();
            historyList.Items.Clear();
            foreach (var e in shown)
            {
                var it = new ListViewItem(e.FileName ?? "") { Tag = e };
                it.SubItems.Add(e.Site ?? "");
                it.SubItems.Add(e.Utc.ToLocalTime().ToString("MMM d yyyy, h:mm tt"));
                historyList.Items.Add(it);
            }
            historyList.EndUpdate();
            SetText(historyHead, entries.Count == 0
                ? "No downloads in the history yet. Each finished download is noted here, and stays after Clear finished."
                : (q.Length > 0 ? shown.Count + " of " : "") + entries.Count + " download" + (entries.Count == 1 ? "" : "s") +
                  " · the newest " + DownloadHistory.Max + " are kept · click a website to open the page it came from");
        }

        void FitNameColumn()
        {
            int others = 0;
            for (int i = 1; i < list.Columns.Count; i++) others += list.Columns[i].Width;
            int w = Math.Max((int)(160 * app.Scale), list.ClientSize.Width - others - 2);
            if (list.Columns[0].Width != w) list.Columns[0].Width = w;
        }

        void OnRefreshed(DownloadItem d)
        {
            if (IsDisposed) return;
            Note("New link found for " + d.FileName + ": it carries on from there.");
            dirty = true;
            Sync();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wp, string lp);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SettingsForm.DarkTitleBar(Handle);
            search.HandleCreated += delegate { SendMessage(search.Handle, 0x1501, (IntPtr)1, "Search"); }; // the box's own grey hint
        }

        static Button Tool(string text, int w)
        {
            var b = Ui.Btn(text, w);
            b.Margin = new Padding(0, 0, 6, 0);
            b.MinimumSize = new Size(w, 28);
            b.Height = 28;
            b.Padding = new Padding(6, 0, 6, 0);
            return b;
        }

        void AddFilter(string name, Func<DownloadItem, bool> has) { all.Add(new Filter { Name = name, Has = has, Heading = has == null }); }

        void Note(string text) { note = text; noteUntil = DateTime.Now.AddSeconds(12); Sync(); }

        List<DownloadItem> Picked() { return list.SelectedItems.Cast<ListViewItem>().Select(i => (DownloadItem)i.Tag).ToList(); }

        // ---- the rows ----
        IEnumerable<DownloadItem> Rows()
        {
            var f = filters.SelectedItem as Filter ?? all[0];
            string q = search.Text.Trim();
            var items = M.Items.Where(i => f.Has(i));
            if (q.Length > 0)
                items = items.Where(i => (i.FileName ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         (i.Site ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         (i.PageUrl ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            Func<DownloadItem, IComparable> key;
            switch (sortColumn)
            {
                case 0: key = i => (i.FileName ?? "").ToLowerInvariant(); break;
                case 1: key = i => i.Size; break;
                case 2: key = i => (int)i.Status * 1000 + (int)(i.Progress * 9.99); break;
                case 3: key = i => i.Speed; break;
                case 4: key = i => i.Status == Status.Downloading && i.Speed > 1 && i.Size > 0 ? (i.Size - i.Done) / i.Speed : double.MaxValue; break;
                case 5: key = i => i.Site ?? ""; break;
                default: key = i => i.AddedUtc; break;
            }
            return sortDown ? items.OrderByDescending(key) : items.OrderBy(key);
        }

        void Sync()
        {
            if (IsDisposed) return;
            // A download changing state can move it in or out of the list shown (Unfinished, Failed...).
            string sig = string.Join(",", M.Items.Select(i => (int)i.Status));
            if (sig != lastStates) { lastStates = sig; dirty = true; }
            if (dirty)
            {
                dirty = false;
                var keep = new HashSet<DownloadItem>(Picked());
                list.BeginUpdate();
                list.Items.Clear();
                foreach (var d in Rows())
                {
                    var it = new ListViewItem(d.FileName ?? "") { Tag = d, Selected = keep.Contains(d) };
                    for (int i = 1; i < Columns.Length; i++) it.SubItems.Add("");
                    list.Items.Add(it);
                }
                list.EndUpdate();
                filters.Invalidate();
            }
            // Only what changed is written: each change redraws just its row, so the window stays still
            // between the twice-a-second ticks (writing the same text again would redraw every row).
            foreach (ListViewItem it in list.Items)
            {
                var d = (DownloadItem)it.Tag;
                if (it.Text != (d.FileName ?? "")) it.Text = d.FileName ?? "";
                SetCell(it, 1, d.SizeText);
                SetCell(it, 2, StatusText(d));
                SetCell(it, 3, d.SpeedText);
                SetCell(it, 4, d.LeftText);
                SetCell(it, 5, d.Site);
                SetCell(it, 6, d.AddedUtc.ToLocalTime().ToString("MMM d, h:mm tt"));
            }
            // The left column only when a count changes.
            string counts = string.Join(",", all.Select(f => f.Heading ? 0 : M.Items.Count(f.Has)));
            if (counts != lastCounts) { lastCounts = counts; filters.Invalidate(); }
            ShowDetails();
            UpdateButtons();

            var waiting = BrowserLink.Refreshing;
            int running = M.Items.Count(i => i.Status == Status.Downloading), queued = M.Items.Count(i => i.Status == Status.Queued);
            if (waiting != null)
                SetText(status, "Waiting for a new link for " + waiting.FileName + ": click its download link on the page again.");
            else if (note != null && DateTime.Now < noteUntil) SetText(status, note);
            else
                SetText(status, M.Items.Count == 0
                    ? "No downloads yet. Download something in your browser (with the PC Manager extension), or press Add URL."
                    : M.Items.Count + " downloads · " + running + " downloading" + (queued > 0 ? " · " + queued + " waiting" : "") +
                      (M.TotalSpeed > 0 ? " · " + Format.Bytes((long)M.TotalSpeed) + "/s" : "") +
                      (SpeedLimit.BytesPerSecond > 0 ? " (limit " + Format.Bytes(SpeedLimit.BytesPerSecond) + "/s)" : ""));
            var fc = waiting != null ? Theme.Amber : Theme.Muted;
            if (status.ForeColor != fc) status.ForeColor = fc;
        }

        static void SetCell(ListViewItem it, int i, string s) { if (it.SubItems[i].Text != (s ?? "")) it.SubItems[i].Text = s ?? ""; }
        static void SetText(Control c, string s) { if (c.Text != s) c.Text = s; }

        static string StatusText(DownloadItem d)
        {
            switch (d.Status)
            {
                case Status.Completed: return d.Missing ? "File moved or deleted" : "Complete";
                case Status.Failed: return "Failed";
                case Status.Paused: return d.Progress > 0 ? "Paused · " + d.Progress.ToString("0") + "%" : "Paused";
                case Status.Queued: return "Waiting";
                default: return d.Size > 0 ? d.Progress.ToString("0.0") + "%" : d.Done > 0 ? Format.Bytes(d.Done) : "Starting…";
            }
        }

        void UpdateButtons()
        {
            var p = Picked();
            resumeBtn.Enabled = p.Any(d => d.Status == Status.Paused || d.Status == Status.Failed);
            pauseBtn.Enabled = p.Any(d => d.Status == Status.Downloading || d.Status == Status.Queued);
            deleteBtn.Enabled = p.Count > 0;
            refreshBtn.Enabled = p.Count == 1 && p[0].Status != Status.Completed;
        }

        void ShowDetails()
        {
            var p = Picked();
            if (p.Count == 0)
            {
                SetText(detailName, "");
                SetDetail("Pick a download to see where it came from.");
                return;
            }
            if (p.Count > 1)
            {
                SetText(detailName, p.Count + " downloads picked");
                SetDetail(Format.Bytes(p.Where(d => d.Size > 0).Sum(d => d.Size)) + " in all");
                return;
            }
            var x = p[0];
            SetText(detailName, x.FileName ?? "");
            var lines = new List<string>();
            lines.Add("From " + (x.Site.Length > 0 ? x.Site : "?") + (string.IsNullOrEmpty(x.PageUrl) ? "" : "  ·  Page: " + x.PageUrl));
            lines.Add((x.Status == Status.Completed ? "Saved to " + x.FilePath : "Saving to " + x.Folder) + "  ·  " + x.Category);
            string when = "Added " + x.AddedUtc.ToLocalTime().ToString("ddd, MMM d yyyy, h:mm tt");
            if (x.FinishedUtc.HasValue) when += "  ·  Finished " + x.FinishedUtc.Value.ToLocalTime().ToString("MMM d, h:mm tt");
            when += "  ·  via " + (x.Source ?? "?");
            if (x.Status == Status.Failed && !string.IsNullOrEmpty(x.Error)) when += "  ·  " + Friendly.Error(x.Error);
            else if (x.Status == Status.Downloading && x.Connections > 0) when += "  ·  " + x.Connections + " connections";
            lines.Add(when);
            string text = string.Join("\n", lines);
            // The page it came from is a link.
            int at = DownloadHistory.IsWeb(x.PageUrl) ? text.IndexOf("Page: " + x.PageUrl, StringComparison.Ordinal) : -1;
            if (at >= 0) SetDetail(text, at + 6, x.PageUrl.Length, x.PageUrl); else SetDetail(text);
        }

        // The details text, with at most one link in it; left alone when nothing changed (no flicker).
        void SetDetail(string text, int start = 0, int length = 0, string url = null)
        {
            bool same = detailText.Text == text && (url == null
                ? detailText.Links.Count == 0
                : detailText.Links.Count == 1 && detailText.Links[0].Start == start && detailText.Links[0].Length == length && (string)detailText.Links[0].LinkData == url);
            if (same) return;
            detailText.Links.Clear();
            detailText.Text = text;
            detailText.Links.Clear();
            if (url != null) detailText.Links.Add(start, length, url);
        }

        // Opens a web address from a download or the history; nothing else is ever run.
        static void OpenLink(string url)
        {
            if (DownloadHistory.IsWeb(url)) MonitorApp.Open(url);
        }

        // ---- Refresh link: the address expired or moved, so get a new one from the page ----
        void RefreshLink(DownloadItem d)
        {
            if (d.Status == Status.Completed) return;
            if (d.IsMedia)
            {
                // Videos are looked up again from their page each time they start.
                if (d.Status == Status.Downloading || d.Status == Status.Queued) M.Pause(d);
                M.Start(d);
                Note("Looking " + d.FileName + " up again from its page.");
                return;
            }
            using (var w = new RefreshForm(d))
            {
                var r = w.ShowDialog(this);
                if (r == DialogResult.Yes)
                {
                    // Watch for the next download the browser hands over.
                    if (d.Status == Status.Downloading || d.Status == Status.Queued) M.Pause(d);
                    BrowserLink.AwaitRefresh(d);
                    MonitorApp.Open(d.PageUrl);
                    Sync();
                }
                else if (r == DialogResult.OK) UseAddress(d, w.Address);
            }
        }

        async void UseAddress(DownloadItem d, string url)
        {
            if (d.Status == Status.Downloading || d.Status == Status.Queued) M.Pause(d);
            for (int i = 0; i < 100 && d.Status == Status.Downloading; i++) await System.Threading.Tasks.Task.Delay(50);
            Note(M.Refresh(d, url) ? "New link set for " + d.FileName + ": it carries on from there." : "Couldn't change the link while it's still stopping. Try again.");
        }

        ContextMenuStrip RowMenu()
        {
            var m = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false };
            Func<string, Action, ToolStripMenuItem> add = (text, a) => { var it = new ToolStripMenuItem(text, null, delegate { a(); }); m.Items.Add(it); return it; };
            var open = add("Open", () => { var d = Picked().FirstOrDefault(); if (d != null) app.OpenDownload(d); });
            var folder = add("Show in folder", () => folderBtn.PerformClick());
            m.Items.Add(new ToolStripSeparator());
            var resume = add("Resume", () => resumeBtn.PerformClick());
            var pause = add("Pause", () => pauseBtn.PerformClick());
            var refresh = add("Refresh link…", () => refreshBtn.PerformClick());
            m.Items.Add(new ToolStripSeparator());
            var copy = add("Copy link", () => { var d = Picked().FirstOrDefault(); if (d != null) try { ClipboardWatch.Ignore(d.Url); Clipboard.SetText(d.Url); } catch (Exception logEx) { Log.Error(logEx); } });
            var delete = add("Delete", () => deleteBtn.PerformClick());
            m.Opening += (s, e) =>
            {
                var p = Picked();
                if (p.Count == 0) { e.Cancel = true; return; }
                open.Enabled = p.Count == 1 && p[0].Status == Status.Completed;
                resume.Enabled = resumeBtn.Enabled;
                pause.Enabled = pauseBtn.Enabled;
                refresh.Enabled = refreshBtn.Enabled;
                copy.Enabled = p.Count == 1;
            };
            return m;
        }

        // ---- drawing ----
        void DrawFilter(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var f = (Filter)filters.Items[e.Index];
            bool on = (e.State & DrawItemState.Selected) != 0 && !f.Heading && !historyOn;
            var g = e.Graphics;
            using (var b = new SolidBrush(Theme.Panel)) g.FillRectangle(b, e.Bounds);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int u = Math.Max(1, e.Bounds.Height / 13); // about 2 px a step
            var r = new Rectangle(e.Bounds.X, e.Bounds.Y + u, e.Bounds.Width - 4 * u, e.Bounds.Height - 2 * u);
            if (f.Heading)
            {
                using (var font = new Font("Segoe UI Semibold", 8F))
                    TextRenderer.DrawText(g, f.Name, font, new Rectangle(r.X + 6 * u, r.Y + 3 * u, r.Width, r.Height - 3 * u), Theme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                using (var br = new SolidBrush(Theme.Track)) g.FillRectangle(br, r.X + 6 * u + TextRenderer.MeasureText(f.Name, filters.Font).Width, r.Y + r.Height / 2 + 2 * u, r.Width - 6 * u - TextRenderer.MeasureText(f.Name, filters.Font).Width - 4 * u, 1);
                return;
            }
            var hue = FilterColor(f.Name);
            if (on)
                using (var p = Ui.Round(r, 4 * u))
                {
                    using (var br = new SolidBrush(Ui.Mix(hue, Theme.Panel, 0.36))) g.FillPath(br, p);
                    using (var pen = new Pen(Ui.Mix(hue, Theme.Panel, 0.7))) g.DrawPath(pen, p);
                }
            int d = 4 * u;
            using (var br = new SolidBrush(hue)) g.FillEllipse(br, r.X + 6 * u, r.Y + (r.Height - d) / 2, d, d);
            var tr = new Rectangle(r.X + 6 * u + d + 5 * u, r.Y, r.Width - 6 * u - d - 5 * u, r.Height);
            bool top = f.Name == "All downloads" || f.Name == "Unfinished" || f.Name == "Finished" || f.Name == "Failed";
            int count = M.Items.Count(f.Has);
            using (var font = on || top ? new Font("Segoe UI Semibold", filters.Font.SizeInPoints) : null)
                TextRenderer.DrawText(g, f.Name, font ?? filters.Font, tr, on ? Color.White : Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (count > 0)
            {
                using (var small = new Font("Segoe UI Semibold", 8F))
                {
                    string s = count.ToString();
                    int w = TextRenderer.MeasureText(s, small).Width + 4 * u, h = r.Height - 6 * u;
                    var pill = new Rectangle(r.Right - w - 4 * u, r.Y + (r.Height - h) / 2, w, h);
                    using (var p = Ui.Round(pill, h / 2f))
                    using (var br = new SolidBrush(on ? hue : Ui.Mix(hue, Theme.Panel, 0.28))) g.FillPath(br, p);
                    TextRenderer.DrawText(g, s, small, pill, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
        }

        void DrawHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            string text = e.Header.Text + (e.ColumnIndex == sortColumn ? (sortDown ? "  ▾" : "  ▴") : "");
            Ui.DrawHeader(e.Graphics, e.Bounds, text, e.ColumnIndex, list.Font, e.ColumnIndex == sortColumn);
        }

        // The card round the picked download's details, with its type's colour down the left.
        void DrawDetails(object sender, PaintEventArgs e)
        {
            var c = (Control)sender;
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float m = detailName.Left / 2.4f;
            var r = new RectangleF(0.5f, 0.5f, c.ClientSize.Width - 1.5f, c.ClientSize.Height - 1.5f);
            if (r.Width < 20 || r.Height < 20) return;
            var p1 = Picked();
            var hue = p1.Count == 1 ? CategoryColor(p1[0].Category) : Ui.HBlue;
            using (var p = Ui.Round(r, m * 0.9f))
            {
                // A shade lighter than the rows it floats over, with a brighter edge.
                using (var br = new SolidBrush(Ui.Mix(hue, Theme.Panel, 0.10))) g.FillPath(br, p);
                var old = g.Clip;
                g.SetClip(p);
                using (var br = new SolidBrush(hue)) g.FillRectangle(br, r.X, r.Y, m * 0.5f, r.Height);
                g.Clip = old;
                using (var pen = new Pen(Ui.Mix(hue, Theme.Card, 0.7), 1.5f)) g.DrawPath(pen, p);
            }
        }

        static Color FilterColor(string name)
        {
            switch (name)
            {
                case "All downloads": return Ui.HBlue;
                case "Unfinished": return Ui.HCyan;
                case "Finished": return Ui.HGreen;
                case "Failed": return Ui.HRed;
                default: return CategoryColor(name);
            }
        }

        void DrawCell(object sender, DrawListViewSubItemEventArgs e)
        {
            var d = (DownloadItem)e.Item.Tag;
            bool sel = e.Item.Selected;
            Ui.DrawRow(e.Graphics, e.Bounds, e.ItemIndex, sel, e.ColumnIndex == 0);
            var r = Rectangle.Inflate(e.Bounds, -8, 0);
            if (e.ColumnIndex == 0)
            {
                // A small badge with the file's type, then its name.
                int bh = Math.Min(r.Height - 8, list.Font.Height + 1);
                var badge = new Rectangle(r.X + 2, r.Y + (r.Height - bh) / 2, bh * 2 + 4, bh);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var p = Ui.Round(badge, 3))
                using (var br = new SolidBrush(CategoryColor(d.Category))) e.Graphics.FillPath(br, p);
                using (var font = new Font("Segoe UI Semibold", 7F))
                    TextRenderer.DrawText(e.Graphics, d.Ext, font, badge, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                r = new Rectangle(badge.Right + 6, r.Y, r.Right - badge.Right - 6, r.Height);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, list.Font, r, sel ? Color.White : Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }
            if (e.ColumnIndex == 2)
            {
                // The progress bar with the state written over it.
                int bh = Math.Min(r.Height - 8, list.Font.Height + 2);
                var bar = new Rectangle(r.X, r.Y + (r.Height - bh) / 2, r.Width, bh);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var col = d.Status == Status.Failed ? Ui.HRed : d.Status == Status.Completed ? Ui.HGreen : d.Status == Status.Paused ? Ui.HOrange : Ui.HCyan;
                double share = d.Status == Status.Failed ? 1 : d.Progress / 100;
                using (var p = Ui.Round(bar, bh / 2f))
                {
                    using (var br = new SolidBrush(Ui.Mix(col, Theme.Card, 0.18))) e.Graphics.FillPath(br, p);
                    var old = e.Graphics.Clip;
                    e.Graphics.SetClip(p, System.Drawing.Drawing2D.CombineMode.Intersect);
                    using (var br = new SolidBrush(Ui.Mix(col, Theme.Card, d.Status == Status.Failed ? 0.55 : 0.85)))
                        e.Graphics.FillRectangle(br, new Rectangle(bar.X, bar.Y, (int)(bar.Width * share), bar.Height));
                    e.Graphics.Clip = old;
                }
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, list.Font, bar, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                return;
            }
            var fore = sel ? Color.FromArgb(214, 222, 236) : e.ColumnIndex == 3 && d.Status == Status.Downloading ? Ui.Mix(Theme.Cyan, Theme.Text, 0.6) : Theme.Muted;
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, list.Font, r, fore, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        internal static Color CategoryColor(string c)
        {
            switch (c)
            {
                case "Video": return Color.FromArgb(200, 70, 90);
                case "Audio": return Color.FromArgb(200, 90, 170);
                case "Documents": return Color.FromArgb(60, 130, 210);
                case "Pictures": return Color.FromArgb(40, 160, 130);
                case "Compressed": return Color.FromArgb(190, 130, 40);
                case "Programs": return Color.FromArgb(120, 90, 200);
                default: return Color.FromArgb(100, 100, 115);
            }
        }
    }

    // "Refresh link": get the address again from the page (Yes), or paste one (OK).
    sealed class RefreshForm : Form
    {
        readonly TextBox address = new TextBox();
        public string Address { get { return address.Text.Trim(); } }

        public RefreshForm(DownloadItem d)
        {
            Text = "Refresh link";
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(500, 214);
            ShowInTaskbar = false;

            bool page = !string.IsNullOrEmpty(d.PageUrl);
            var head = new Label { Text = d.FileName, Font = new Font("Segoe UI Semibold", 10F), AutoSize = false, AutoEllipsis = true, Location = new Point(14, 12), Size = new Size(472, 22), UseMnemonic = false };
            var text = new Label
            {
                AutoSize = false, Location = new Point(14, 38), Size = new Size(472, 52), ForeColor = Theme.Muted, UseMnemonic = false,
                Text = page
                    ? "Links to files often expire. Open the page it came from and click its download link again: PC Manager takes the new address and carries on from where it stopped."
                    : "There's no page saved for this download. Paste a new address for the same file: PC Manager carries on from where it stopped.",
            };
            var openPage = Ui.Btn("Open the page", 120); ((UiButton)openPage).Accent = Ui.HBlue;
            openPage.Location = new Point(14, 92);
            openPage.Visible = page;
            openPage.BackColor = Theme.Selected;
            openPage.Click += delegate { DialogResult = DialogResult.Yes; Close(); };
            var or = new Label { Text = page ? "or paste a new address:" : "New address:", AutoSize = true, ForeColor = Theme.Muted, Location = new Point(14, 132) };
            address.SetBounds(14, 152, 472, 24);
            address.BackColor = Theme.Card;
            address.ForeColor = Theme.Text;
            address.BorderStyle = BorderStyle.FixedSingle;
            var use = Ui.Btn("Use this address", 120);
            use.Location = new Point(286, 182);
            var cancel = Ui.Btn("Cancel", 70);
            cancel.Location = new Point(416, 182);
            use.Click += delegate
            {
                Uri u;
                if (!Uri.TryCreate(Address, UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https")) { address.Focus(); return; }
                DialogResult = DialogResult.OK;
                Close();
            };
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.AddRange(new Control[] { head, text, openPage, or, address, use, cancel });
            CancelButton = cancel;
            ClientSize = new Size(500, 216);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SettingsForm.DarkTitleBar(Handle);
        }
    }

    // The music library in a window of its own (from the volume card's pop-out, the music card and the tray).
    sealed class LibraryWindow : Form
    {
        static LibraryWindow instance;

        public static void ShowWindow(MonitorApp app)
        {
            if (instance == null || instance.IsDisposed) instance = new LibraryWindow(app);
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
            instance.BringToFront();
        }

        public static void Snap(MonitorApp app, string path)
        {
            using (var f = new LibraryWindow(app) { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false })
            {
                f.Show();
                Application.DoEvents();
                using (var bmp = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
        }

        LibraryWindow(MonitorApp app)
        {
            Text = "Music library - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(760, 500);
            MinimumSize = new Size(560, 360);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
            var page = new LibraryPage(app) { Dock = DockStyle.Fill };
            Controls.Add(page);
            Shown += delegate { page.Shown(); };
            FormClosing += (s, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SettingsForm.DarkTitleBar(Handle);
        }
    }
}
