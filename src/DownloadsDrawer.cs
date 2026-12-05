using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using PCManager.Downloads;
using DlStatus = PCManager.Downloads.Status;

namespace PCManager
{
    // ------------------------------------------------------ downloads drawer --
    // Slides out from the Full face's Downloads card: how the downloads are going, the latest five
    // (each with Pause / Resume / Retry / Open and a click to show it in its folder), Add link, Pause
    // or Resume all, Clear finished, the full list, and Media Manager's settings that apply here.
    sealed class DownloadsDrawer : Drawer
    {
        const float W = 340, Pad = 14, Gap = 8, SummaryH = 62, RowH = 44, LabelH = 22, OptH = 30, FootH = 26;
        const int MaxRows = 5;
        const int AddPart = 1, PauseAllPart = 2, ClearPart = 3, ListPart = 4, RowPart = 20, ActionPart = 40,
                  FolderPart = 60, ActiveMinus = 61, ActivePlus = 62, ConnMinus = 63, ConnPlus = 64, NoticePart = 65, YtDlpPart = 66, BrowserPart = 67;

        static readonly Color Edge = Color.FromArgb(40, 170, 120);

        public DownloadsDrawer(MonitorApp app) : base(app) { }

        DownloadManager M { get { return app.Downloads; } }

        // What the card and this pop-out say about the downloads as a whole.
        public static bool Summary(DownloadManager m, out string text, out double share, out string detail)
        {
            share = 0; detail = "";
            if (m == null) { text = "Downloads aren't available"; return false; }
            var items = m.Items.ToList();
            var running = items.Where(i => i.Status == DlStatus.Downloading || i.Status == DlStatus.Queued).ToList();
            if (running.Count > 0)
            {
                long size = running.Where(i => i.Size > 0).Sum(i => i.Size), done = running.Where(i => i.Size > 0).Sum(i => i.Done);
                share = size > 0 ? done / (double)size : 0;
                text = running.Count + " downloading" + (size > 0 ? " \u00B7 " + Fmt.Percent(share) : "");
                double speed = m.TotalSpeed > 0 ? m.TotalSpeed : running.Sum(i => i.Speed);
                detail = speed > 0 ? Fmt.Rate(speed) : "Starting\u2026";
                return true;
            }
            int today = items.Count(i => i.Status == DlStatus.Completed && i.FinishedUtc.HasValue && i.FinishedUtc.Value.ToLocalTime().Date == DateTime.Today);
            int paused = items.Count(i => i.Status == DlStatus.Paused);
            text = today > 0 ? today + " finished today" : paused > 0 ? paused + " paused" : items.Count > 0 ? "Nothing downloading" : "No downloads yet";
            if (paused > 0 && today > 0) detail = paused + " paused";
            return false;
        }

        // Active downloads first (newest first), then the rest by when they finished or were added.
        List<DownloadItem> Shown()
        {
            if (M == null) return new List<DownloadItem>();
            var items = M.Items.ToList();
            return items.Where(i => i.Status == DlStatus.Downloading || i.Status == DlStatus.Queued || i.Status == DlStatus.Paused).OrderByDescending(i => i.AddedUtc)
                .Concat(items.Where(i => i.Status == DlStatus.Completed || i.Status == DlStatus.Failed).OrderByDescending(i => i.FinishedUtc ?? i.AddedUtc))
                .Take(MaxRows).ToList();
        }

        // ---- layout, in units --------------------------------------------------------------
        int RowCount { get { return Math.Max(1, Shown().Count); } }
        static float SummaryY { get { return 44; } }
        static float ListLabelY { get { return SummaryY + SummaryH + Gap; } }
        static float RowsY { get { return ListLabelY + LabelH; } }
        float FootY { get { return RowsY + RowCount * RowH + 2; } }
        float SetLabelY { get { return FootY + FootH + Gap + 4; } }
        float SetY { get { return SetLabelY + LabelH; } }
        float H { get { return SetY + 6 * OptH + Pad; } }
        protected override SizeF BaseSize { get { return new SizeF(W, H); } }

        RectangleF AddRect { get { return new RectangleF(W - 44 - 96, 12, 96, 22); } }
        RectangleF RowRect(int i) { return new RectangleF(Pad, RowsY + i * RowH, W - 2 * Pad, RowH - 4); }
        RectangleF ActionRect(int i) { var r = RowRect(i); return new RectangleF(r.Right - 74, r.Y + 7, 68, 22); }
        RectangleF FootRect(int i) { float w = (W - 2 * Pad - 2 * Gap) / 3; return new RectangleF(Pad + i * (w + Gap), FootY, w, FootH); }
        RectangleF OptRect(int i) { return new RectangleF(Pad, SetY + i * OptH, W - 2 * Pad, OptH - 3); }
        RectangleF Switch(int i) { var r = OptRect(i); return new RectangleF(r.Right - 40, r.Y + (r.Height - 20) / 2, 34, 20); }
        RectangleF Stepper(int i, bool plus) { var r = OptRect(i); return new RectangleF(plus ? r.Right - 28 : r.Right - 92, r.Y + 3, 24, r.Height - 6); }
        RectangleF RightPill(int i) { var r = OptRect(i); return new RectangleF(r.Right - 78, r.Y + 3, 74, r.Height - 6); }

        protected override int PartAt(PointF u)
        {
            if (AddRect.Contains(u)) return AddPart;
            var shown = Shown();
            for (int i = 0; i < shown.Count; i++)
            {
                if (ActionRect(i).Contains(u)) return ActionPart + i;
                if (RowRect(i).Contains(u)) return RowPart + i;
            }
            for (int i = 0; i < 3; i++) if (FootRect(i).Contains(u)) return PauseAllPart + i;
            if (RightPill(0).Contains(u)) return FolderPart;
            if (Stepper(1, false).Contains(u)) return ActiveMinus;
            if (Stepper(1, true).Contains(u)) return ActivePlus;
            if (Stepper(2, false).Contains(u)) return ConnMinus;
            if (Stepper(2, true).Contains(u)) return ConnPlus;
            if (OptRect(3).Contains(u)) return NoticePart;
            if (OptRect(4).Contains(u)) return YtDlpPart;
            if (RightPill(5).Contains(u)) return BrowserPart;
            return -1;
        }

        bool AnyRunning { get { return M != null && M.Items.Any(i => i.Status == DlStatus.Downloading || i.Status == DlStatus.Queued); } }

        protected override void ClickPart(int part, PointF u)
        {
            if (M == null) return;
            var set = M.Settings;
            var shown = Shown();
            if (part == AddPart) app.NewDownload();
            else if (part >= ActionPart && part < ActionPart + MaxRows && part - ActionPart < shown.Count)
            {
                var d = shown[part - ActionPart];
                switch (d.Status)
                {
                    case DlStatus.Downloading: case DlStatus.Queued: M.Pause(d); break;
                    case DlStatus.Paused: case DlStatus.Failed: M.Start(d); break;
                    case DlStatus.Completed: if (File.Exists(d.FilePath)) DlShell.Open(d.FilePath); else DlShell.ShowInFolder(d.Folder); break;
                }
            }
            else if (part >= RowPart && part < RowPart + MaxRows && part - RowPart < shown.Count)
            {
                var d = shown[part - RowPart];
                DlShell.ShowInFolder(d.Status == DlStatus.Completed ? d.FilePath : d.Folder);
            }
            else if (part == PauseAllPart) { if (AnyRunning) M.PauseAll(); else M.StartAll(); }
            else if (part == ClearPart) M.ClearFinished();
            else if (part == ListPart) { app.CloseDrawers(); app.OpenManager(ManagerTab.Downloads); return; }
            else if (part == FolderPart)
            {
                using (var dlg = new FolderBrowserDialog { Description = "Where downloads are saved (each type gets its own folder inside)", SelectedPath = set.Root })
                    if (dlg.ShowDialog() == DialogResult.OK) { set.Root = dlg.SelectedPath; set.Save(); }
            }
            else if (part == ActiveMinus || part == ActivePlus) { set.MaxActive = Math.Max(1, Math.Min(10, set.MaxActive + (part == ActivePlus ? 1 : -1))); set.Save(); M.Pump(); }
            else if (part == ConnMinus || part == ConnPlus) { set.Connections = Math.Max(1, Math.Min(32, set.Connections + (part == ConnPlus ? 1 : -1))); set.Save(); }
            else if (part == NoticePart) { set.ShowToasts = !set.ShowToasts; set.Save(); }
            else if (part == YtDlpPart) { set.UpdateYtDlp = !set.UpdateYtDlp; set.Save(); }
            else if (part == BrowserPart) { app.CloseDrawers(); app.OpenBrowserSetup(); return; }
            Follow(true); // rows come and go: its height follows
        }

        // ---- drawing -----------------------------------------------------------------------
        protected override void Draw(Graphics g, float k)
        {
            var f = fonts;
            Gfx.GlassPanel(g, new RectangleF(0.5f * k, 0.5f * k, W * k - k, H * k - k), 18 * k, k, Edge, MainWidget.EdgeC, MainWidget.EdgeB, Color.Empty);
            DrawClose(g, k);
            Gfx.Text(g, "Downloads", f.Title, Gfx.Ink, (Pad + 4) * k, (Pad - 3) * k);
            PillButton(g, k, AddRect, "+  Add link", TBlue, hotPart == AddPart);

            // How it's going.
            var su = new RectangleF(Pad, SummaryY, W - 2 * Pad, SummaryH);
            string text, detail;
            double share;
            bool active = Summary(M, out text, out share, out detail);
            Tile(g, k, su, active ? TTeal : TGreen);
            TileLabel(g, k, su, active ? "Downloading" : "Downloads");
            Big(g, text, 19 * k, 11 * k, Color.White, (su.X + 10) * k, (su.Y + 21) * k, (su.Width - 110) * k);
            if (detail.Length > 0) Gfx.Text(g, detail, f.SmallBold, Color.White, (su.Right - 10) * k, (su.Y + 24) * k, StringAlignment.Far);
            if (active) TileBar(g, k, su, share);

            Gfx.Text(g, "LATEST", f.Tiny, Gfx.InkSoft, (Pad + 4) * k, (ListLabelY + 4) * k);
            var shown = Shown();
            if (shown.Count == 0)
            {
                var r = S(RowRect(0), k);
                Gfx.TextFit(g, "Nothing yet. Add a link, or set up your browser below.", f.Small, Gfx.InkSoft, r.X + 8 * k, r.Y + 12 * k, r.Width - 16 * k);
            }
            for (int i = 0; i < shown.Count; i++) DrawRow(g, k, i, shown[i]);

            string[] foot = { AnyRunning ? "Pause all" : "Resume all", "Clear finished", "Open list" };
            Color[] footC = { TOrange, TViolet, TBlue };
            for (int i = 0; i < 3; i++) PillButton(g, k, FootRect(i), foot[i], footC[i], hotPart == PauseAllPart + i);

            DrawSettings(g, k);
        }

        void DrawRow(Graphics g, float k, int i, DownloadItem d)
        {
            var f = fonts;
            var r = S(RowRect(i), k);
            bool hot = hotPart == RowPart + i;
            if (hot) Gfx.FillRounded(g, r, 9 * k, Color.FromArgb(26, 40, 90, 70));
            // The file type as a small coloured badge.
            var badge = new RectangleF(r.X + 4 * k, r.Y + 6 * k, 30 * k, 26 * k);
            Color bc = d.Status == DlStatus.Failed ? TRed : d.IsMedia ? TPink : d.Status == DlStatus.Completed ? TGreen : TTeal;
            Gfx.FillRounded(g, badge, 6 * k, bc);
            string ext = string.IsNullOrEmpty(d.Ext) ? "FILE" : d.Ext.Length > 4 ? d.Ext.Substring(0, 4) : d.Ext;
            Gfx.TextFit(g, ext, f.Tiny, Color.White, badge.X + 1 * k, badge.Y + (badge.Height - f.Tiny.GetHeight(g)) / 2, badge.Width - 2 * k, StringAlignment.Center);

            float tx = badge.Right + 8 * k, right = r.Right - 80 * k;
            Gfx.TextFit(g, string.IsNullOrEmpty(d.FileName) ? d.Site : d.FileName, f.SmallBold, Gfx.Ink, tx, r.Y + 1 * k, right - tx);
            string line;
            switch (d.Status)
            {
                case DlStatus.Downloading:
                    line = (d.Size > 0 ? d.Progress.ToString("0") + "%" : Fmt.Bytes(d.Done)) + (d.SpeedText.Length > 0 ? " \u00B7 " + d.SpeedText : "") + (d.LeftText.Length > 0 ? " \u00B7 " + d.LeftText + " left" : "");
                    break;
                case DlStatus.Queued: line = "Waiting to start \u00B7 " + d.SizeText; break;
                case DlStatus.Paused: line = "Paused" + (d.Size > 0 ? " \u00B7 " + d.Progress.ToString("0") + "%" : ""); break;
                case DlStatus.Completed: line = (d.Missing ? "Moved or deleted \u00B7 " : "Done \u00B7 ") + d.SizeText + (d.FinishedText.Length > 0 ? " \u00B7 " + d.FinishedText : ""); break;
                default: line = "Failed" + (string.IsNullOrEmpty(d.Error) ? "" : " \u00B7 " + d.Error); break;
            }
            Gfx.TextFit(g, line, f.Tiny, d.Status == DlStatus.Failed ? TRed : Gfx.InkSoft, tx, r.Y + 17 * k, right - tx);
            if (d.Status == DlStatus.Downloading || d.Status == DlStatus.Paused || d.Status == DlStatus.Queued)
            {
                var bar = new RectangleF(tx, r.Y + 33 * k, right - tx, 3.5f * k);
                Gfx.FillRounded(g, bar, bar.Height / 2, Color.FromArgb(40, 30, 60, 50));
                float w = Math.Max(bar.Height, bar.Width * (float)(d.Progress / 100));
                Gfx.FillRounded(g, new RectangleF(bar.X, bar.Y, w, bar.Height), bar.Height / 2, d.Status == DlStatus.Paused ? TGold : TTeal);
            }

            string act = d.Status == DlStatus.Downloading || d.Status == DlStatus.Queued ? "Pause" : d.Status == DlStatus.Paused ? "Resume" : d.Status == DlStatus.Failed ? "Retry" : "Open";
            Color ac = act == "Pause" ? TOrange : act == "Open" ? TGreen : TBlue;
            PillButton(g, k, ActionRect(i), act, ac, hotPart == ActionPart + i);
        }

        void DrawSettings(Graphics g, float k)
        {
            var f = fonts;
            var set = M != null ? M.Settings : new PCManager.Downloads.Settings();
            Gfx.Text(g, "SETTINGS", f.Tiny, Gfx.InkSoft, (Pad + 4) * k, (SetLabelY + 4) * k);

            // Where downloads go.
            var r0 = S(OptRect(0), k);
            Gfx.Text(g, "Save to", f.Small, Gfx.Ink, r0.X + 6 * k, r0.Y + (r0.Height - f.Small.GetHeight(g)) / 2);
            float px = r0.X + 62 * k;
            Gfx.TextFit(g, set.Root, f.Tiny, Gfx.InkSoft, px, r0.Y + (r0.Height - f.Tiny.GetHeight(g)) / 2, S(RightPill(0), k).X - px - 6 * k);
            PillButton(g, k, RightPill(0), "Change", TViolet, hotPart == FolderPart);

            DrawStepper(g, k, 1, "Downloads at the same time", set.MaxActive, ActiveMinus);
            DrawStepper(g, k, 2, "Connections per download", set.Connections, ConnMinus);
            DrawSwitch(g, k, 3, "Show a notice when a download finishes", set.ShowToasts, TTeal, hotPart == NoticePart);
            DrawSwitch(g, k, 4, "Keep yt-dlp (video downloads) up to date", set.UpdateYtDlp, TPink, hotPart == YtDlpPart);

            // The browser link: which browsers have reached PC Manager, and the setup window.
            var r5 = S(OptRect(5), k);
            var browsers = app.LinkedBrowsers;
            string b = browsers.Count > 0 ? "Browsers linked: " + string.Join(", ", browsers) : "Browsers: not linked yet";
            Gfx.TextFit(g, b, f.Small, Gfx.Ink, r5.X + 6 * k, r5.Y + (r5.Height - f.Small.GetHeight(g)) / 2, S(RightPill(5), k).X - r5.X - 12 * k);
            PillButton(g, k, RightPill(5), "Set up", TBlue, hotPart == BrowserPart);
        }

        void DrawStepper(Graphics g, float k, int i, string text, int value, int minusPart)
        {
            var f = fonts;
            var r = S(OptRect(i), k);
            Gfx.TextFit(g, text, f.Small, Gfx.Ink, r.X + 6 * k, r.Y + (r.Height - f.Small.GetHeight(g)) / 2, r.Width - 110 * k);
            var minus = S(Stepper(i, false), k);
            var plus = S(Stepper(i, true), k);
            foreach (var pair in new[] { Tuple.Create(minus, "\u2212", minusPart), Tuple.Create(plus, "+", minusPart + 1) })
            {
                bool hot = hotPart == pair.Item3;
                Gfx.FillRounded(g, pair.Item1, pair.Item1.Height / 2, Color.FromArgb(hot ? 80 : 45, 40, 90, 70));
                Gfx.Text(g, pair.Item2, f.SmallBold, Gfx.Ink, pair.Item1.X + pair.Item1.Width / 2, pair.Item1.Y + (pair.Item1.Height - f.SmallBold.GetHeight(g)) / 2, StringAlignment.Center);
            }
            Gfx.Text(g, value.ToString(), f.SmallBold, Gfx.Ink, (minus.Right + plus.X) / 2, minus.Y + (minus.Height - f.SmallBold.GetHeight(g)) / 2, StringAlignment.Center);
        }

        void DrawSwitch(Graphics g, float k, int i, string text, bool on, Color c, bool hot)
        {
            var f = fonts;
            var r = S(OptRect(i), k);
            if (hot) Gfx.FillRounded(g, r, 8 * k, Color.FromArgb(24, 40, 90, 70));
            Gfx.TextFit(g, text, f.Small, Gfx.Ink, r.X + 6 * k, r.Y + (r.Height - f.Small.GetHeight(g)) / 2, r.Width - 56 * k);
            var sw = S(Switch(i), k);
            Gfx.FillRounded(g, sw, sw.Height / 2, on ? c : Color.FromArgb(70, 90, 100, 130));
            float kd = sw.Height - 6 * k, kx = on ? sw.Right - 3 * k - kd : sw.X + 3 * k;
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, kx, sw.Y + 3 * k, kd, kd);
        }
    }
}
