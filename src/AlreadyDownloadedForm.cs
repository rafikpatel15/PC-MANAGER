// PC Manager - "Already downloaded": shown when a link (from the browser, the page's Download button,
// Add URL or a copied link) is a file already here, either in the download list or in its folder.
// It says where the file is and offers Open / Show in folder (finished) or Show in Downloads (still
// going), or Download again, which saves a new copy beside it. Nothing is downloaded twice silently.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using PCManager.Downloads;

namespace PCManager
{
    sealed class AlreadyDownloadedForm : Form
    {
        // One window per file: the same link clicked again brings the open one forward.
        static readonly Dictionary<string, AlreadyDownloadedForm> open = new Dictionary<string, AlreadyDownloadedForm>(StringComparer.OrdinalIgnoreCase);

        public bool Again { get; private set; }

        // Not modal (the browser and the extension carry on); again runs if Download again is picked, else notAgain.
        public static void Ask(MonitorApp app, DownloadItem existing, Action again, Action notAgain = null)
        {
            AlreadyDownloadedForm f;
            if (open.TryGetValue(Key(existing), out f) && !f.IsDisposed)
            {
                f.Activate();
                notAgain?.Invoke();
                return;
            }
            f = new AlreadyDownloadedForm(app, existing) { StartPosition = FormStartPosition.CenterScreen, TopMost = true, ShowInTaskbar = true };
            open[Key(existing)] = f;
            f.FormClosed += delegate
            {
                open.Remove(Key(existing));
                if (f.Again) again?.Invoke(); else notAgain?.Invoke();
            };
            f.Show();
            f.Activate();
        }

        // Modal, over another window (Add URL): true if Download again was picked.
        public static bool AskModal(IWin32Window owner, MonitorApp app, DownloadItem existing)
        {
            using (var f = new AlreadyDownloadedForm(app, existing) { StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false })
            {
                f.ShowDialog(owner);
                return f.Again;
            }
        }

        static string Key(DownloadItem d) => d.Id ?? d.FilePath;

        // --snapshot: drawn to a PNG without showing it on screen.
        public static void Snap(MonitorApp app, DownloadItem d, string path)
        {
            using (var f = new AlreadyDownloadedForm(app, d) { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false })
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

        AlreadyDownloadedForm(MonitorApp app, DownloadItem d)
        {
            bool done = d.Status == Status.Completed;
            Text = done ? "Already downloaded" : "Already in your downloads";
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(500, 178);
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }

            var hue = DownloadsWindow.CategoryColor(d.Category);
            var stripe = new Panel { Location = new Point(0, 0), Size = new Size(5, 178), BackColor = hue };
            var title = new Label
            {
                Text = done ? "You already have this file" : "This download is already in your list",
                Font = new Font("Segoe UI Semibold", 11F), ForeColor = Ui.Mix(hue, Color.White, 0.25), AutoSize = false,
                Location = new Point(18, 12), Size = new Size(470, 24), UseMnemonic = false,
            };
            var name = new Label { Text = d.FileName, Font = new Font("Segoe UI Semibold", 10F), AutoSize = false, AutoEllipsis = true, Location = new Point(18, 42), Size = new Size(470, 22), UseMnemonic = false };
            string where, when = "";
            if (done)
            {
                where = "Saved in " + d.Folder;
                when = (d.Size > 0 ? Format.Bytes(d.Size) : "") +
                       (d.FinishedUtc.HasValue ? (d.Size > 0 ? "  ·  " : "") + "downloaded " + d.FinishedUtc.Value.ToLocalTime().ToString("ddd, MMM d yyyy, h:mm tt") : "");
            }
            else
            {
                where = "Saving to " + d.Folder;
                when = d.StateText;
            }
            var text = new Label
            {
                AutoSize = false, AutoEllipsis = true, Location = new Point(18, 66), Size = new Size(470, 42), ForeColor = Theme.Muted, UseMnemonic = false,
                Text = where + "\n" + when,
            };

            var buttons = new List<Control>();
            if (done)
            {
                var openFile = Ui.Btn("Open", 80); ((UiButton)openFile).Accent = hue; openFile.BackColor = Theme.Selected;
                openFile.Click += delegate { Close(); if (app != null) app.OpenDownload(d); else DlShell.Open(d.FilePath); };
                var folder = Ui.Btn("Show in folder", 110);
                folder.Click += delegate { Close(); DlShell.ShowInFolder(d.FilePath); };
                buttons.Add(openFile); buttons.Add(folder);
                AcceptButton = (IButtonControl)openFile;
            }
            else if (app != null)
            {
                var show = Ui.Btn("Show in Downloads", 130); ((UiButton)show).Accent = Ui.HBlue; show.BackColor = Theme.Selected;
                show.Click += delegate { Close(); DownloadsWindow.Reveal(app, d); };
                buttons.Add(show);
                AcceptButton = (IButtonControl)show;
            }
            int x = 18;
            foreach (var b in buttons) { b.Location = new Point(x, 124); x += b.Width + 8; }

            var again = Ui.Btn("Download again", 118); ((UiButton)again).Accent = Ui.HOrange;
            again.Location = new Point(290, 124);
            again.Click += delegate { Again = true; Close(); };
            var close = Ui.Btn("Close", 70);
            close.Location = new Point(416, 124);
            close.Click += delegate { Close(); };
            CancelButton = (IButtonControl)close;

            Controls.Add(stripe);
            Controls.Add(title);
            Controls.Add(name);
            Controls.Add(text);
            foreach (var b in buttons) Controls.Add(b);
            Controls.Add(again);
            Controls.Add(close);
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            // Buttons grow to fit their text: line them up by their real widths once laid out.
            Load += delegate
            {
                int gap = (int)(8 * (app != null ? app.Scale : 1f));
                int edge = (int)(14 * (app != null ? app.Scale : 1f));
                int left = name.Left;
                foreach (var b in buttons) { b.Left = left; left += b.Width + gap; }
                close.Left = ClientSize.Width - edge - close.Width;
                again.Left = close.Left - gap - again.Width;
            };
            // Laid out in 96-dpi pixels; scaled once for the screen (fonts already follow it).
            float scale = app != null ? app.Scale : 1f;
            if (Math.Abs(scale - 1f) > 0.01f) Scale(new SizeF(scale, scale));
        }
    }
}
