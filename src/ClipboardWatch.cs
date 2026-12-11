// PC Manager - copying a link to a file (.../setup.zip, .../talk.mp4) offers to download it, as IDM does.
// Windows tells us about clipboard changes (AddClipboardFormatListener); web pages and other links are
// left alone. Settings > Downloads > "Offer to download file links I copy".

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using PCManager.Downloads;

namespace PCManager
{
    sealed class ClipboardWatch : NativeWindow, IDisposable
    {
        const int WM_CLIPBOARDUPDATE = 0x031D;
        static readonly string[] NotFiles = { ".htm", ".html", ".shtml", ".php", ".asp", ".aspx", ".jsp", ".cgi", ".pl", ".cfm" };
        static string ignore;

        readonly MonitorApp app;
        readonly Timer settle = new Timer { Interval = 200 };
        string lastUrl;
        DateTime lastAt;

        public ClipboardWatch(MonitorApp app)
        {
            this.app = app;
            // A message-only window: never shown, it just receives WM_CLIPBOARDUPDATE.
            CreateHandle(new CreateParams { Parent = new IntPtr(-3), Caption = "PC Manager clipboard" });
            AddClipboardFormatListener(Handle);
            settle.Tick += delegate { settle.Stop(); Check(); };
        }

        // Our own "Copy link" must not offer the link straight back.
        public static void Ignore(string text) { ignore = text == null ? null : text.Trim(); }

        protected override void WndProc(ref Message m)
        {
            // The app that copied may still hold the clipboard open for a moment: look a little later.
            if (m.Msg == WM_CLIPBOARDUPDATE) { settle.Stop(); settle.Start(); }
            base.WndProc(ref m);
        }

        void Check()
        {
            var manager = app.Downloads;
            if (manager == null || !manager.Settings.WatchClipboard) return;
            string text;
            try { if (!Clipboard.ContainsText()) return; text = Clipboard.GetText().Trim(); }
            catch (Exception) { return; }
            if (text == ignore) { ignore = null; return; }
            var url = FileLink(text);
            if (url == null) return;
            if (url == lastUrl && DateTime.UtcNow - lastAt < TimeSpan.FromMinutes(1)) return; // copied twice
            lastUrl = url;
            lastAt = DateTime.UtcNow;
            if (manager.Items.Any(i => i.Url == url && i.Status != Status.Completed)) return; // already in the list
            var form = new NewDownloadForm(manager, null, null);
            form.Show();
            form.Activate();
        }

        // The link, when the text is one http(s) link whose path ends in a file name of a known type.
        public static string FileLink(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 2048 || text.Any(char.IsWhiteSpace)) return null;
            Uri u;
            if (!Uri.TryCreate(text, UriKind.Absolute, out u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)) return null;
            var name = Http.NameFromUrl(u);
            var ext = Path.GetExtension(name ?? "").ToLowerInvariant();
            if (ext.Length < 2 || NotFiles.Contains(ext) || Categories.Of(name) == "Other") return null;
            return u.AbsoluteUri;
        }

        public void Dispose()
        {
            settle.Dispose();
            if (Handle != IntPtr.Zero) { RemoveClipboardFormatListener(Handle); DestroyHandle(); }
        }

        [DllImport("user32.dll", SetLastError = true)] static extern bool AddClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll", SetLastError = true)] static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    }
}
