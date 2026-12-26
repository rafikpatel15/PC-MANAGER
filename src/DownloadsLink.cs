// PC Manager - Downloads: the link to the browser extension.
//   browser -> extension -(native messaging)-> PCManagerHost.exe -(pipe)-> this app
// Ported from Media Manager (WPF) to WinForms: same messages, same relay, its own identity.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using PCManager.Downloads;

namespace PCManager
{
    /// The app's end of the browser link: a named pipe (only this Windows user may open it) that
    /// PCManagerHost.exe connects to, one connection per browser. One JSON object per line; each is
    /// handled on the UI thread and answered with the same "id".
    sealed class Bridge
    {
        public sealed class Client
        {
            public string Browser;
            internal StreamWriter Writer;
            internal NamedPipeServerStream Pipe;
        }

        static readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        readonly Action<Action> post;
        readonly List<Client> clients = new List<Client>();

        public event Action<Client, Dictionary<string, object>> Message;
        public event Action Changed;

        public Bridge(Action<Action> post) { this.post = post; }

        public IList<string> Browsers
        {
            get { lock (clients) return clients.Where(c => c.Browser != null).Select(c => c.Browser).Distinct().OrderBy(b => b).ToList(); }
        }

        public void Start() { new Thread(Accept) { IsBackground = true, Name = "bridge" }.Start(); }

        void Accept()
        {
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
            while (true)
            {
                NamedPipeServerStream pipe;
                try
                {
                    pipe = new NamedPipeServerStream(AppPaths.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                                                     PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 1 << 16, 1 << 16, security);
                    pipe.WaitForConnection();
                }
                catch (Exception) { Thread.Sleep(1000); continue; }
                var client = new Client { Pipe = pipe, Writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" } };
                lock (clients) clients.Add(client);
                new Thread(() => Serve(client)) { IsBackground = true, Name = "bridge-client" }.Start();
            }
        }

        void Serve(Client c)
        {
            try
            {
                var reader = new StreamReader(c.Pipe, new UTF8Encoding(false));
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    Dictionary<string, object> msg;
                    try { msg = json.DeserializeObject(line) as Dictionary<string, object>; }
                    catch (Exception) { continue; }
                    if (msg == null) continue;
                    post(() => { var h = Message; if (h != null) h(c, msg); });
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
            lock (clients) clients.Remove(c);
            try { c.Pipe.Dispose(); } catch (Exception logEx) { Log.Error(logEx); }
            post(() => { var h = Changed; if (h != null) h(); });
        }

        public void SetBrowser(Client c, string browser)
        {
            c.Browser = string.IsNullOrWhiteSpace(browser) ? "Browser" : browser;
            var h = Changed;
            if (h != null) h();
        }

        // A message to every linked browser (settings changed).
        public void Broadcast(Dictionary<string, object> body)
        {
            List<Client> all;
            lock (clients) all = clients.ToList();
            foreach (var c in all) Reply(c, null, new Dictionary<string, object>(body));
        }

        public static void Reply(Client c, object id, object body)
        {
            var d = body as Dictionary<string, object> ?? new Dictionary<string, object>();
            if (id != null) d["id"] = id;
            var line = json.Serialize(d);
            try { lock (c) c.Writer.WriteLine(line); } catch (Exception logEx) { Log.Error(logEx); /* that browser went away */ }
        }

        public static string Str(Dictionary<string, object> m, string key)
        {
            object v;
            return m.TryGetValue(key, out v) && v != null ? Convert.ToString(v) : null;
        }

        public static long Num(Dictionary<string, object> m, string key, long fallback = -1)
        {
            object v;
            if (!m.TryGetValue(key, out v) || v == null) return fallback;
            try { return Convert.ToInt64(v); } catch (Exception) { return fallback; }
        }
    }

    /// Registers PCManagerHost.exe as a native messaging host for this Windows user (HKCU, no admin),
    /// for every Chromium browser we support. Done at each start, so moving the app or a new browser
    /// being installed fixes itself.
    static class BrowserRegistration
    {
        public const string HostName = "com.innovationhub.pcmanager";
        public const string ExtensionId = "enmohcogeadpakeaccbjkeamjcckobkg";

        static readonly string[] BrowserKeys =
        {
            @"Software\Google\Chrome",            // Chrome, and Opera, which reads Chrome's list
            @"Software\Chromium",
            @"Software\Microsoft\Edge",
            @"Software\BraveSoftware\Brave-Browser",
            @"Software\Vivaldi",
        };

        public static string HostExe { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PCManagerHost.exe"); } }

        public static void Register()
        {
            if (!File.Exists(HostExe)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AppPaths.HostManifest));
                var manifest =
                    "{\n" +
                    "  \"name\": \"" + HostName + "\",\n" +
                    "  \"description\": \"PC Manager browser relay\",\n" +
                    "  \"path\": \"" + HostExe.Replace("\\", "\\\\") + "\",\n" +
                    "  \"type\": \"stdio\",\n" +
                    "  \"allowed_origins\": [\"chrome-extension://" + ExtensionId + "/\"]\n" +
                    "}\n";
                if (!File.Exists(AppPaths.HostManifest) || File.ReadAllText(AppPaths.HostManifest) != manifest)
                    File.WriteAllText(AppPaths.HostManifest, manifest);
                foreach (var b in BrowserKeys)
                    using (var k = Registry.CurrentUser.CreateSubKey(b + @"\NativeMessagingHosts\" + HostName))
                        if (!string.Equals(k.GetValue("") as string, AppPaths.HostManifest, StringComparison.OrdinalIgnoreCase))
                            k.SetValue("", AppPaths.HostManifest);
            }
            catch (Exception logEx) { Log.Error(logEx); /* the browsers just won't find us; the app still works */ }
        }

        public static void Unregister()
        {
            foreach (var b in BrowserKeys)
                try { Registry.CurrentUser.DeleteSubKeyTree(b + @"\NativeMessagingHosts\" + HostName, false); } catch (Exception logEx) { Log.Error(logEx); }
            try { File.Delete(AppPaths.HostManifest); } catch (Exception logEx) { Log.Error(logEx); }
        }
    }

    /// The Chromium browsers on this PC that can take the PC Manager extension.
    static class BrowserList
    {
        public sealed class Info
        {
            public string Name;           // as the extension reports it: Chrome, Edge, Brave, Opera, Vivaldi
            public string Exe;
            public string ExtensionsPage; // chrome://extensions, ...
            public string DevModeWhere;   // where the Developer mode switch is on that page
        }

        sealed class Known
        {
            public string Name, Page, DevMode;
            public string[] Exes;
        }

        static readonly Known[] Browsers =
        {
            new Known { Name = "Chrome", Exes = new[] { "chrome.exe" }, Page = "chrome://extensions", DevMode = "top right" },
            new Known { Name = "Edge", Exes = new[] { "msedge.exe" }, Page = "edge://extensions", DevMode = "on the left, near the bottom" },
            new Known { Name = "Brave", Exes = new[] { "brave.exe" }, Page = "brave://extensions", DevMode = "top right" },
            new Known { Name = "Opera", Exes = new[] { "opera.exe", "launcher.exe" }, Page = "opera://extensions", DevMode = "top right" },
            new Known { Name = "Vivaldi", Exes = new[] { "vivaldi.exe" }, Page = "vivaldi://extensions", DevMode = "top right" },
        };

        public static List<Info> Installed()
        {
            var exes = new List<string>();
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
                foreach (var path in new[] { @"SOFTWARE\Clients\StartMenuInternet", @"SOFTWARE\WOW6432Node\Clients\StartMenuInternet" })
                    try
                    {
                        using (var k = root.OpenSubKey(path))
                            if (k != null)
                                foreach (var name in k.GetSubKeyNames())
                                    using (var cmd = k.OpenSubKey(name + @"\shell\open\command"))
                                        exes.Add(ExeOf(cmd == null ? null : cmd.GetValue("") as string));
                    }
                    catch (Exception logEx) { Log.Error(logEx); }
            foreach (var b in Browsers)
                foreach (var e in b.Exes)
                    foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
                        try
                        {
                            using (var k = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + e))
                                exes.Add(ExeOf(k == null ? null : k.GetValue("") as string));
                        }
                        catch (Exception logEx) { Log.Error(logEx); }

            var list = new List<Info>();
            foreach (var b in Browsers)
            {
                var known = b;
                // Opera starts through launcher.exe, a name too common to trust outside an Opera folder.
                var exe = exes.FirstOrDefault(x => x != null && File.Exists(x) &&
                    known.Exes.Contains(Path.GetFileName(x), StringComparer.OrdinalIgnoreCase) &&
                    (known.Name != "Opera" || x.IndexOf("Opera", StringComparison.OrdinalIgnoreCase) >= 0));
                if (exe != null) list.Add(new Info { Name = b.Name, Exe = exe, ExtensionsPage = b.Page, DevModeWhere = b.DevMode });
            }
            return list;
        }

        static string ExeOf(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;
            command = command.Trim();
            if (command.StartsWith("\"")) { int end = command.IndexOf('"', 1); return end > 1 ? command.Substring(1, end - 1) : null; }
            int exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe > 0 ? command.Substring(0, exe + 4) : command;
        }

        /// A new window of that browser. Browsers refuse to open their own pages (chrome://...) when started
        /// by another program, so the page address goes to the clipboard instead.
        public static void Open(Info b)
        {
            try { Process.Start(new ProcessStartInfo(b.Exe, "--new-window") { UseShellExecute = false }); } catch (Exception logEx) { Log.Error(logEx); }
        }

        /// The extension folder: beside the app when installed, the project's extension\ in a dev build.
        public static string ExtensionDir
        {
            get
            {
                var here = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "extension");
                if (File.Exists(Path.Combine(here, "manifest.json"))) return here;
                var repo = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "extension"));
                return File.Exists(Path.Combine(repo, "manifest.json")) ? repo : here;
            }
        }
    }

    enum NewDownloadResult { Started, Later, Cancelled, Browser }

    /// What the browser extension asks for, and the answers:
    ///   hello {browser}  -> hello {version};   show -> opens the Downloads tab
    ///   download {url, referrer, filename, mime, size, cookies, userAgent, browser} -> {result: started | later | cancelled | browser}
    ///   media-probe / media-download / media-playlist / media-status / media-cancel / media-show  (the page's Download button)
    /// A download shows the New download window, unless its file type was set to "don't ask again";
    /// "browser" tells the extension to let the browser download it after all.
    static class BrowserLink
    {
        public static void Handle(MonitorApp app, Bridge.Client c, Dictionary<string, object> m)
        {
            object id;
            m.TryGetValue("id", out id);
            var manager = app.Downloads;
            switch (Bridge.Str(m, "type"))
            {
                case "hello":
                    app.Bridge.SetBrowser(c, Bridge.Str(m, "browser"));
                    Bridge.Reply(c, null, new Dictionary<string, object> { { "type", "hello" }, { "version", AppInfo.Version } });
                    Bridge.Reply(c, null, Config(manager.Settings));
                    break;
                case "set-capture":
                    // The extension's own "Send browser downloads to PC Manager" tick.
                    manager.Settings.CaptureBrowser = string.Equals(Bridge.Str(m, "on"), "true", StringComparison.OrdinalIgnoreCase);
                    manager.Settings.Save();
                    app.Bridge.Broadcast(Config(manager.Settings));
                    Bridge.Reply(c, id, new Dictionary<string, object> { { "ok", true } });
                    break;
                case "show":
                    app.OpenManager(ManagerTab.Downloads);
                    Bridge.Reply(c, id, new Dictionary<string, object> { { "ok", true } });
                    break;
                case "download":
                    Download(app, c, id, m);
                    break;
                case "media-probe":
                    MediaProbe(c, id, m);
                    break;
                case "media-download":
                    MediaDownload(app, c, id, m);
                    break;
                case "media-subtitles":
                    MediaSubtitles(app, c, id, m);
                    break;
                case "media-playlist":
                    MediaPlaylist(app, c, id, m);
                    break;
                case "media-status":
                    Bridge.Reply(c, id, MediaStatus(Find(manager, m)));
                    break;
                case "media-cancel":
                    var cancel = Find(manager, m);
                    if (cancel != null && cancel.IsMedia && cancel.Status != Status.Completed) { var ignore = manager.Remove(cancel, false); }
                    Bridge.Reply(c, id, new Dictionary<string, object> { { "ok", true } });
                    break;
                case "media-show":
                    var shown = Find(manager, m);
                    if (shown != null) DlShell.ShowInFolder(shown.Status == Status.Completed ? shown.FilePath : shown.Folder);
                    else app.OpenManager(ManagerTab.Downloads);
                    Bridge.Reply(c, id, new Dictionary<string, object> { { "ok", true } });
                    break;
                default:
                    Bridge.Reply(c, id, new Dictionary<string, object> { { "error", "unknown request" } });
                    break;
            }
        }

        // Settings > Downloads, as the extension needs them: what to take over, and the button on sites.
        public static Dictionary<string, object> Config(PCManager.Downloads.Settings s)
        {
            return new Dictionary<string, object>
            {
                { "type", "config" }, { "capture", s.CaptureBrowser }, { "minSize", (long)Math.Max(0, s.CaptureMinKB) * 1024 },
                { "exts", (s.CaptureExts ?? new List<string>()).ToArray() }, { "skipSites", (s.SkipSites ?? new List<string>()).ToArray() },
                { "button", s.SiteButton }, { "place", s.ButtonPlace ?? "top" }, { "hiddenSites", (s.ButtonHiddenSites ?? new List<string>()).ToArray() },
            };
        }

        // ---- Refresh link (as in IDM) ----
        // The download waiting for a new address: the next download the browser hands over within
        // RefreshWindow is taken as its new link (it carries on, or starts over if the size differs).
        static readonly Dictionary<string, NewDownloadForm> askWindows = new Dictionary<string, NewDownloadForm>(); // open New download windows, by link
        static DownloadItem refreshing;
        static DateTime refreshSince;
        static readonly TimeSpan RefreshWindow = TimeSpan.FromMinutes(5);
        public static event Action<DownloadItem> Refreshed;

        public static void AwaitRefresh(DownloadItem item) { refreshing = item; refreshSince = DateTime.UtcNow; }
        public static void CancelRefresh() { refreshing = null; }
        public static DownloadItem Refreshing { get { return refreshing != null && DateTime.UtcNow - refreshSince < RefreshWindow ? refreshing : null; } }

        static DownloadItem Find(DownloadManager manager, Dictionary<string, object> m)
        {
            var itemId = Bridge.Str(m, "itemId");
            return manager.Items.FirstOrDefault(i => i.Id == itemId);
        }

        static List<MediaTarget> Targets(Dictionary<string, object> m)
        {
            var list = new List<MediaTarget>();
            foreach (var t in Media.List(m, "targets"))
            {
                var url = Media.Str(t, "url");
                var mode = Media.Str(t, "mode");
                Uri u;
                if (!Uri.TryCreate(url, UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https") || (mode != "site" && mode != "direct")) continue;
                var headers = new Dictionary<string, string>();
                foreach (var h in Media.Obj(Media.Get(t, "headers")) ?? new Dictionary<string, object>())
                    if (h.Key == "Referer" || h.Key == "Origin" || h.Key == "User-Agent") headers[h.Key] = Convert.ToString(h.Value);
                list.Add(new MediaTarget { Url = url, Mode = mode, Headers = headers });
                if (list.Count == 8) break;
            }
            return list;
        }

        static async void MediaProbe(Bridge.Client c, object id, Dictionary<string, object> m)
        {
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
                {
                    var result = await Media.ProbeAsync(Targets(m), Bridge.Str(m, "title"), Media.Get(m, "cookies"), cts.Token);
                    Bridge.Reply(c, id, result);
                }
            }
            catch (Exception ex)
            {
                Bridge.Reply(c, id, new Dictionary<string, object> { { "error", ex is OperationCanceledException ? "Took too long to find the media" : ex.Message } });
            }
        }

        // "Subtitles" in the page's Download menu: one track saved as an .srt beside the videos.
        static async void MediaSubtitles(MonitorApp app, Bridge.Client c, object id, Dictionary<string, object> m)
        {
            try
            {
                var probe = Media.FindProbe(Bridge.Str(m, "probeId"));
                var lang = Bridge.Str(m, "lang");
                if (probe == null || string.IsNullOrEmpty(lang))
                {
                    Bridge.Reply(c, id, new Dictionary<string, object> { { "error", "Open the Download menu again, then pick the subtitles" } });
                    return;
                }
                bool auto = Media.Get(m, "auto") is bool b && b;
                using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
                {
                    var file = await Media.SaveSubtitles(probe, lang, auto, app.Downloads.Settings.FolderFor("Video"), cts.Token);
                    Bridge.Reply(c, id, new Dictionary<string, object> { { "file", file }, { "name", Path.GetFileName(file) } });
                    app.Inform("Subtitles saved", Path.GetFileName(file));
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                Bridge.Reply(c, id, new Dictionary<string, object> { { "error", ex is OperationCanceledException ? "Took too long to get the subtitles" : ex.Message } });
            }
        }

        static void MediaDownload(MonitorApp app, Bridge.Client c, object id, Dictionary<string, object> m)
        {
            var manager = app.Downloads;
            var targets = Targets(m);
            var probe = Media.FindProbe(Bridge.Str(m, "probeId"));
            if (targets.Count == 0 && probe == null)
            {
                Bridge.Reply(c, id, new Dictionary<string, object> { { "error", "No downloadable media found here. Play it for a few seconds, then try again." } });
                return;
            }
            var preset = Bridge.Str(m, "preset");
            bool audio = Bridge.Str(m, "kind") == "audio" || (preset != null && (preset.StartsWith("mp3") || preset.StartsWith("audio")));
            var title = probe != null ? probe.Title : Bridge.Str(m, "title") ?? "media";
            var firstSite = targets.FirstOrDefault(t => t.Mode == "site");
            var first = targets.FirstOrDefault();
            var item = new DownloadItem
            {
                Url = firstSite != null ? firstSite.Url : first != null ? first.Url : probe.Target.Url,
                PageUrl = Bridge.Str(m, "pageUrl"),
                Source = c.Browser ?? "browser",
                Category = audio ? "Audio" : "Video",
                FileName = Media.SafeName(title) + (preset != null && preset.StartsWith("mp3") ? ".mp3" : audio ? ".m4a" : ".mp4"),
                Media = new MediaSpec
                {
                    Targets = targets, ProbeId = probe != null ? probe.Id : null, FormatId = Bridge.Str(m, "formatId"), Preset = preset,
                    Label = Bridge.Str(m, "label"), Title = title, Thumbnail = probe != null ? probe.Thumbnail : Bridge.Str(m, "poster"), Video = !audio,
                },
            };
            Action add = () =>
            {
                item.Folder = manager.Settings.FolderFor(item.Category);
                // The page's cookies, for a restart after the probe has expired.
                Media.WriteCookies(Media.Get(m, "cookies"), Path.Combine(item.Folder, ".pcm-" + item.Id, "cookies.txt"));
                manager.Add(item, true);
            };
            // The same video with the same choice is already here (in the list, or its file in the folder):
            // say so, and fetch it again only if asked.
            var twin = manager.FindMediaTwin(item);
            if (twin != null)
            {
                Bridge.Reply(c, id, new Dictionary<string, object> { { "itemId", manager.Items.Contains(twin) ? twin.Id : "" }, { "title", title } });
                AlreadyDownloadedForm.Ask(app, twin, add);
                return;
            }
            add();
            Bridge.Reply(c, id, new Dictionary<string, object> { { "itemId", item.Id }, { "title", title } });
        }

        // "Whole playlist": one download per video, all with the same preset (MP3 at a bitrate), saved together
        // in a folder named after the playlist inside the Audio folder. They wait in the queue like any other.
        static async void MediaPlaylist(MonitorApp app, Bridge.Client c, object id, Dictionary<string, object> m)
        {
            var manager = app.Downloads;
            var preset = Bridge.Str(m, "preset");
            var url = Bridge.Str(m, "url");
            Uri u;
            if (preset == null || !preset.StartsWith("mp3") || !Uri.TryCreate(url, UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https"))
            {
                Bridge.Reply(c, id, new Dictionary<string, object> { { "error", "Not a playlist link" } });
                return;
            }
            try
            {
                string listTitle;
                List<Media.PlaylistEntry> entries;
                // A YouTube Mix (list=RD...) never ends: take the songs the page shows, else the first 50.
                bool mix = Regex.IsMatch(url, @"[?&]list=RD");
                var page = PageEntries(m);
                if (mix && page.Count > 0) { listTitle = MixTitle(m); entries = page; }
                else
                {
                    try
                    {
                        using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
                        {
                            var list = await Media.ListPlaylist(url, mix ? 50 : 500, cts.Token);
                            listTitle = list.Title; entries = list.Entries;
                        }
                    }
                    catch (Exception) when (page.Count > 0)
                    {
                        // yt-dlp couldn't read it, but the page showed its songs.
                        listTitle = MixTitle(m); entries = page;
                    }
                }
                var folder = Path.Combine(manager.Settings.FolderFor("Audio"), Media.SafeName(listTitle, 50));
                int added = 0;
                foreach (var e in entries)
                {
                    var entry = e;
                    // Already in the list with this preset and not failed: don't fetch it twice.
                    if (manager.Items.Any(i => i.Media != null && i.Media.Preset == preset && i.Url == entry.Url && i.Status != Status.Failed)) continue;
                    var title = string.IsNullOrEmpty(e.Title) ? "media" : e.Title;
                    var item = new DownloadItem
                    {
                        Url = e.Url,
                        PageUrl = url,
                        Source = c.Browser ?? "browser",
                        Category = "Audio",
                        FileName = Media.SafeName(title) + ".mp3",
                        Folder = folder,
                        Media = new MediaSpec
                        {
                            Targets = new List<MediaTarget> { new MediaTarget { Url = e.Url, Mode = "site" } },
                            Preset = preset, Label = Bridge.Str(m, "label"), Title = title, Video = false,
                        },
                    };
                    manager.Add(item, true);
                    added++;
                }
                Bridge.Reply(c, id, new Dictionary<string, object> { { "count", added }, { "total", entries.Count }, { "title", listTitle } });
            }
            catch (Exception ex)
            {
                Bridge.Reply(c, id, new Dictionary<string, object> { { "error", ex is OperationCanceledException ? "Took too long to read the playlist" : ex.Message } });
            }
        }

        static string MixTitle(Dictionary<string, object> m)
        {
            var t = Bridge.Str(m, "pageTitle");
            return t != null && t.Length > 0 ? t : "YouTube Mix";
        }

        // The songs the page listed (YouTube watch addresses only), for playlists yt-dlp can't read.
        static List<Media.PlaylistEntry> PageEntries(Dictionary<string, object> m)
        {
            var list = new List<Media.PlaylistEntry>();
            foreach (var e in Media.List(m, "pageEntries"))
            {
                var url = Media.Str(e, "url");
                if (url == null || !Regex.IsMatch(url, @"^https://www\.youtube\.com/watch\?v=[\w-]{6,20}$")) continue;
                if (list.Any(x => x.Url == url)) continue;
                list.Add(new Media.PlaylistEntry { Url = url, Title = Media.Str(e, "title") ?? "" });
                if (list.Count == 500) break;
            }
            return list;
        }

        static Dictionary<string, object> MediaStatus(DownloadItem i)
        {
            if (i == null) return new Dictionary<string, object> { { "status", "gone" } };
            var status = i.Status == Status.Completed ? "done" : i.Status == Status.Failed ? "error" : i.Status == Status.Paused ? "paused"
                       : i.Status == Status.Queued ? "queued" : "running";
            return new Dictionary<string, object>
            {
                { "status", status }, { "stage", i.Stage ?? (i.Status == Status.Queued ? "info" : "") },
                { "stageText", i.Status == Status.Queued ? "Waiting in the queue" : i.Status == Status.Paused ? "Paused in PC Manager" : i.StageText ?? "" },
                { "percent", i.Progress }, { "speed", i.SpeedText }, { "eta", i.LeftText }, { "size", i.Size > 0 ? Format.Bytes(i.Size) : "" },
                { "connections", i.Connections }, { "file", i.Status == Status.Completed ? i.FileName : "" },
                { "title", i.Media != null ? i.Media.Title : i.FileName }, { "thumbnail", i.Media != null ? i.Media.Thumbnail ?? "" : "" }, { "error", i.Error ?? "" },
            };
        }

        static void Answer(Bridge.Client c, object id, NewDownloadResult r)
        {
            Bridge.Reply(c, id, new Dictionary<string, object> { { "result", r.ToString().ToLowerInvariant() } });
        }

        // Whatever goes wrong, the browser is told to carry on with its own download; the app never dies of a bad message.
        static async void Download(MonitorApp app, Bridge.Client c, object id, Dictionary<string, object> m)
        {
            try { await DownloadCore(app, c, id, m); }
            catch (Exception) { Answer(c, id, NewDownloadResult.Browser); }
        }

        static async System.Threading.Tasks.Task DownloadCore(MonitorApp app, Bridge.Client c, object id, Dictionary<string, object> m)
        {
            var url = Bridge.Str(m, "url");
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                Answer(c, id, NewDownloadResult.Browser);
                return;
            }
            var browserName = Http.Sanitize(Bridge.Str(m, "filename"));
            var item = new DownloadItem
            {
                Url = url,
                PageUrl = Bridge.Str(m, "referrer"),
                Cookies = Bridge.Str(m, "cookies"),
                UserAgent = Bridge.Str(m, "userAgent"),
                Source = Bridge.Str(m, "browser") ?? c.Browser ?? "browser",
                FileName = browserName ?? Http.Sanitize(Http.NameFromUrl(uri)) ?? "download",
                Size = Bridge.Num(m, "size"),
            };

            var manager = app.Downloads;
            // A site set to "never take over" (an older extension may still send it): back to the browser.
            if (!manager.Settings.CaptureBrowser || PCManager.Downloads.Settings.SiteIn(manager.Settings.SkipSites, item.Url) || PCManager.Downloads.Settings.SiteIn(manager.Settings.SkipSites, item.PageUrl))
            {
                Answer(c, id, NewDownloadResult.Browser);
                return;
            }
            // Refresh link: this is the new address of the download that asked for one.
            var waiting = Refreshing;
            if (waiting != null && manager.Items.Contains(waiting))
            {
                refreshing = null;
                bool otherFile = item.Size > 0 && waiting.Size > 0 && item.Size != waiting.Size;
                if (waiting.Status == Status.Downloading || waiting.Status == Status.Queued) manager.Pause(waiting);
                for (int i = 0; i < 100 && waiting.Status == Status.Downloading; i++) await System.Threading.Tasks.Task.Delay(50);
                if (manager.Refresh(waiting, item.Url, otherFile, item))
                {
                    Answer(c, id, NewDownloadResult.Started);
                    var h = Refreshed;
                    if (h != null) h(waiting);
                    return;
                }
            }
            // A link or file already here (in the list, or in its folder after the list was cleared) is never
            // fetched silently: "Already downloaded" says where it is, and Download again starts a new copy.
            var home = manager.Settings.FolderFor(Categories.Of(item.FileName));
            var existing = manager.FindDuplicate(item.Url, item.FileName, home, item.Size) ?? manager.FindOnDisk(item.Url, item.FileName, home, item.Size);
            if (existing != null)
            {
                AlreadyDownloadedForm.Ask(app, existing,
                    () => { item.Size = -1; manager.Add(item, true); Answer(c, id, NewDownloadResult.Started); },
                    () => Answer(c, id, NewDownloadResult.Cancelled));
                return;
            }
            if (manager.Settings.AutoStarts(item.FileName))
            {
                // "Don't ask again" for this type: start straight away (with the server's name if the browser didn't know it yet).
                if (browserName == null)
                {
                    try
                    {
                        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                        {
                            var p = await Http.Probe(item, cts.Token);
                            if (!string.IsNullOrEmpty(p.FileName)) item.FileName = p.FileName;
                        }
                    }
                    catch (Exception logEx) { Log.Error(logEx); }
                }
                item.Size = -1;
                manager.Add(item, true);
                Answer(c, id, NewDownloadResult.Started);
                return;
            }

            // The same link already has its window open (a browser that announces a download twice): bring that one forward.
            NewDownloadForm already;
            if (askWindows.TryGetValue(item.Url, out already) && !already.IsDisposed)
            {
                already.Activate();
                Answer(c, id, NewDownloadResult.Cancelled);
                return;
            }
            var w = new NewDownloadForm(manager, null, item);
            askWindows[item.Url] = w;
            w.FormClosed += (s, e) =>
            {
                askWindows.Remove(item.Url);
                if (w.Result == NewDownloadResult.Started && w.DontAskAgain)
                {
                    var ext = Path.GetExtension(item.FileName).TrimStart('.').ToLowerInvariant();
                    if (ext.Length > 0 && !manager.Settings.AutoStarts(item.FileName))
                    {
                        manager.Settings.AutoStartExts.Add(ext);
                        manager.Settings.Save();
                    }
                }
                Answer(c, id, w.Result);
            };
            w.Show();
            w.Activate();
        }
    }

    /// Small Explorer helpers.
    static class DlShell
    {
        public static void ShowInFolder(string path)
        {
            try
            {
                if (File.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else if (Directory.Exists(path)) Process.Start("explorer.exe", "\"" + path + "\"");
                else
                {
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Process.Start("explorer.exe", "\"" + dir + "\"");
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
        }

        public static void Open(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception logEx) { Log.Error(logEx); }
        }
    }
}
