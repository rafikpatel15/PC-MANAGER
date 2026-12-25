using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PCManager.Downloads
{
    // The download list and its queue: runs up to Settings.MaxActive downloads at once (oldest
    // queued first), refreshes their figures twice a second, and saves the list every 2 s while
    // anything runs, so downloads carry on after the app or the PC restarts.
    public class DownloadManager
    {
        class Runner
        {
            public IJob Downloader;
            public CancellationTokenSource Cancel;
            public long LastDone;
            public DateTime LastAt;
        }

        static readonly int[] RefusalCodes = { 200, 403, 416, 429, 503, 509 };

        public readonly ObservableCollection<DownloadItem> Items = new ObservableCollection<DownloadItem>();
        public readonly Settings Settings;
        public readonly HostRules Hosts;
        public event Action<DownloadItem> Completed;
        public event Action<DownloadItem> Failed;
        public event Action Ticked;
        // Every download has finished (and at least one completed since the last time): the app may sleep or shut down.
        public event Action AllDone;
        public static bool ScheduleHolding;
        bool wasBusy, completedSince;

        // Whether the schedule lets the queue start downloads now (always true when it is off).
        public bool InWindow()
        {
            if (!Settings.ScheduleOn) return true;
            TimeSpan from, to;
            if (!TimeSpan.TryParse(Settings.ScheduleFrom, out from) || !TimeSpan.TryParse(Settings.ScheduleTo, out to) || from == to) return true;
            var now = DateTime.Now.TimeOfDay;
            return from < to ? now >= from && now < to : now >= from || now < to;
        }

        readonly SynchronizationContext ui;
        readonly Dictionary<DownloadItem, Runner> running = new Dictionary<DownloadItem, Runner>();
        readonly Timer timer;
        int ticks;

        public DownloadManager(Settings settings, HostRules hosts)
        {
            Settings = settings;
            Hosts = hosts;
            ui = SynchronizationContext.Current;
            timer = new Timer(_ => Post(Tick), null, 500, 500);
        }

        public double TotalSpeed { get; private set; }
        public int RunningCount { get { lock (running) return running.Count; } }

        public void Load()
        {
            var saved = Json.Load<List<DownloadItem>>(AppPaths.Downloads);
            foreach (var item in saved.OrderByDescending(i => i.AddedUtc))
            {
                item.Segments = item.Segments ?? new List<Segment>();
                if (item.Status == Status.Downloading) item.Status = Status.Queued; // interrupted: pick it up again
                Items.Add(item);
            }
            CheckFiles();
            DownloadHistory.SeedIfNew(Items); DownloadHistory.FillLinks(Items);
            Pump();
        }

        // ---- Keeping yt-dlp current ----

        readonly DateTime startedAt = DateTime.UtcNow;
        bool updating;

        // Once a day, a minute after start at the earliest, and never while video or audio downloads.
        async void CheckYtDlp()
        {
            if (updating || !Settings.UpdateYtDlp || !Tools.HaveYtDlp || DateTime.UtcNow - startedAt < TimeSpan.FromMinutes(1)) return;
            if (Settings.YtDlpCheckedUtc.HasValue && DateTime.UtcNow - Settings.YtDlpCheckedUtc.Value < TimeSpan.FromDays(1)) return;
            if (Items.Any(i => i.IsMedia && i.Status == Status.Downloading)) return;
            updating = true;
            try
            {
                await Tools.UpdateYtDlp(CancellationToken.None);
                Settings.YtDlpCheckedUtc = DateTime.UtcNow;
                Settings.Save();
            }
            catch (Exception logEx) { Log.Error(logEx); /* offline: try again later */ }
            finally { updating = false; }
        }

        public void Save()
        {
            try { Json.Save(AppPaths.Downloads, Items.Select(Snapshot).ToList()); }
            catch (Exception logEx) { Log.Error(logEx); /* next save will try again */ }
        }

        static DownloadItem Snapshot(DownloadItem i)
        {
            List<Segment> segs;
            lock (i.Segments) segs = i.Segments.Select(s => new Segment { Pos = s.Pos, End = s.End }).ToList();
            return new DownloadItem
            {
                Id = i.Id, Url = i.Url, PageUrl = i.PageUrl, Cookies = i.Cookies, UserAgent = i.UserAgent, Source = i.Source,
                AddedUtc = i.AddedUtc, FinishedUtc = i.FinishedUtc, Resumable = i.Resumable, SingleConnection = i.SingleConnection,
                Segments = segs, FileName = i.FileName, Folder = i.Folder, Category = i.Category, Size = i.Size, Done = i.Done,
                Status = i.Status, Error = i.Error, Media = i.Media,
            };
        }

        // A file name not used by a file on disk or by another download in the list.
        public string FreeName(string folder, string name, DownloadItem except = null) =>
            Http.UniqueName(folder, name, p => Items.Any(i => i != except && i.Status != Status.Completed &&
                                                              string.Equals(i.FilePath, p, StringComparison.OrdinalIgnoreCase)));

        public void Add(DownloadItem item, bool start)
        {
            if (Items.Contains(item)) return;
            if (string.IsNullOrEmpty(item.Category)) item.Category = Categories.Of(item.FileName);
            if (string.IsNullOrEmpty(item.Folder)) item.Folder = Settings.FolderFor(item.Category);
            item.FileName = FreeName(item.Folder, item.FileName, item);
            item.Status = start ? Status.Queued : Status.Paused;
            Items.Insert(0, item);
            Save();
            Pump();
        }

        // ---- Duplicates and new links ----

        static string Norm(string url)
        {
            if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u)) return (url ?? "").Trim();
            return u.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped).TrimEnd('/').ToLowerInvariant();
        }

        // A download already in the list for this link, or a finished file of the same name and size
        // (when the size is known) already in the folder. Null if it is new.
        public DownloadItem FindDuplicate(string url, string fileName, string folder, long size, DownloadItem except = null)
        {
            var key = Norm(url);
            var path = string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(folder) ? null : Path.Combine(folder, fileName);
            foreach (var i in Items)
            {
                if (i == except || i.IsMedia) continue;
                bool onDisk = i.Status == Status.Completed && !i.Missing && File.Exists(i.FilePath);
                if (i.Status == Status.Completed && !onDisk) continue; // the file is gone: downloading again is fine
                if (Norm(i.Url) == key) return i;
                if (onDisk && path != null && size > 0 && i.Size == size && string.Equals(i.FilePath, path, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return null;
        }

        // A file of this name already in the folder, though its download may have been cleared from the
        // list: a stand-in (finished) item for it, or null. When the size is known it must match too.
        public DownloadItem FindOnDisk(string url, string fileName, string folder, long size)
        {
            if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(folder)) return null;
            try
            {
                var fi = new FileInfo(Path.Combine(folder, fileName));
                if (!fi.Exists || fi.Length == 0 || (size > 0 && fi.Length != size)) return null;
                return new DownloadItem
                {
                    Url = url, FileName = fi.Name, Folder = fi.DirectoryName, Category = Categories.Of(fi.Name),
                    Size = fi.Length, Done = fi.Length, Status = Status.Completed, FinishedUtc = fi.LastWriteTimeUtc,
                };
            }
            catch (Exception ex) { Log.Error(ex); return null; }
        }

        // The same video or song with the same choice already here: in the list (not failed, and if
        // finished, its file still there), else a file of its name in its folder. Null if it is new.
        public DownloadItem FindMediaTwin(DownloadItem item)
        {
            foreach (var i in Items)
            {
                if (!i.IsMedia || i.Url != item.Url || i.Media.Preset != item.Media.Preset || i.Media.FormatId != item.Media.FormatId) continue;
                if (i.Status == Status.Failed) continue;
                if (i.Status == Status.Completed && (i.Missing || !File.Exists(i.FilePath))) continue;
                return i;
            }
            return FindOnDisk(item.Url, item.FileName, Settings.FolderFor(item.Category), 0);
        }

        // Gives an unfinished download a new link (the old one expired or moved). With restart the
        // pieces already fetched are dropped (the new link is a different file); otherwise it carries
        // on from where it stopped.
        public bool Refresh(DownloadItem item, string url, bool restart = false, DownloadItem from = null)
        {
            if (item.Status == Status.Completed || item.Status == Status.Downloading || RunningHas(item)) return false; // pause it first
            item.Url = url.Trim();
            if (from != null)
            {
                item.PageUrl = from.PageUrl ?? item.PageUrl;
                item.Cookies = from.Cookies ?? item.Cookies;
                item.UserAgent = from.UserAgent ?? item.UserAgent;
            }
            if (restart)
            {
                TryDelete(item.TempPath);
                lock (item.Segments) item.Segments.Clear();
                item.Done = 0;
                item.Size = -1;
            }
            item.Error = null;
            item.SingleConnection = false;
            item.Status = Status.Queued;
            Save();
            Pump();
            return true;
        }

        public void Start(DownloadItem item)
        {
            item.Forced = true;
            if (item.Status == Status.Paused || item.Status == Status.Failed)
            {
                item.Status = Status.Queued;
                item.Error = null;
                Pump();
            }
        }

        public void Pause(DownloadItem item)
        {
            Runner r;
            lock (running) running.TryGetValue(item, out r);
            if (r != null) r.Cancel.Cancel();
            else if (item.Status == Status.Queued) { item.Status = Status.Paused; Save(); }
        }

        public void StartAll() { foreach (var i in Items.Where(i => i.Status == Status.Paused || i.Status == Status.Failed).Reverse().ToList()) Start(i); }

        public void PauseAll() { foreach (var i in Items.Where(i => i.Status == Status.Queued || i.Status == Status.Downloading).ToList()) Pause(i); }

        public async Task Remove(DownloadItem item, bool deleteFile)
        {
            Runner r;
            lock (running) running.TryGetValue(item, out r);
            if (r != null)
            {
                item.Status = Status.Paused; // stops it being queued again
                r.Cancel.Cancel();
                for (int i = 0; i < 100 && RunningHas(item); i++) await Task.Delay(50);
            }
            Items.Remove(item);
            TryDelete(item.TempPath);
            if (item.IsMedia && item.Folder != null) Media.TryDeleteDir(Path.Combine(item.Folder, ".pcm-" + item.Id));
            if (deleteFile && item.Status == Status.Completed) TryDelete(item.FilePath);
            Save();
        }

        bool RunningHas(DownloadItem item) { lock (running) return running.ContainsKey(item); }

        // ---- Library ----

        // Marks finished files that were moved or deleted outside the app, and lets go of finished
        // downloads older than Settings.ForgetFinishedDays (their files stay on disk).
        public void CheckFiles()
        {
            foreach (var i in Items.Where(i => i.Status == Status.Completed)) i.Missing = !File.Exists(i.FilePath);
            if (Settings.ForgetFinishedDays <= 0) return;
            var before = DateTime.UtcNow.AddDays(-Settings.ForgetFinishedDays);
            var old = Items.Where(i => i.Status == Status.Completed && (i.FinishedUtc ?? i.AddedUtc) < before).ToList();
            foreach (var i in old) Items.Remove(i);
            if (old.Count > 0) Save();
        }

        // Takes finished, failed or missing downloads off the list; files on disk stay.
        public int Forget(Func<DownloadItem, bool> which)
        {
            var list = Items.Where(i => i.Status != Status.Downloading && i.Status != Status.Queued && which(i)).ToList();
            foreach (var i in list)
            {
                Items.Remove(i);
                if (i.Status != Status.Completed) TryDelete(i.TempPath);
                if (i.IsMedia && i.Folder != null) Media.TryDeleteDir(Path.Combine(i.Folder, ".pcm-" + i.Id));
            }
            if (list.Count > 0) Save();
            return list.Count;
        }

        // "Delete all": empties the list of finished and failed downloads. Paused, waiting and
        // running ones stay, so nothing that can still be resumed is lost. Files on disk stay.
        public int ClearFinished() => Forget(i => i.Status == Status.Completed || i.Status == Status.Failed);

        // "Download again": a failed download, or a finished one whose file is gone, starts over in
        // its own row; a finished file still on disk gets a new row and a new name beside it.
        public DownloadItem Redownload(DownloadItem item)
        {
            if (item.Status == Status.Downloading || item.Status == Status.Queued) return item;
            if (item.Status == Status.Completed && File.Exists(item.FilePath))
            {
                var copy = new DownloadItem
                {
                    Url = item.Url, PageUrl = item.PageUrl, Cookies = item.Cookies, UserAgent = item.UserAgent, Source = item.Source,
                    FileName = item.FileName, Folder = item.Folder, Category = item.Category, Media = Json.Clone(item.Media),
                };
                Add(copy, true);
                return copy;
            }
            TryDelete(item.TempPath);
            if (item.IsMedia && item.Folder != null) Media.TryDeleteDir(Path.Combine(item.Folder, ".pcm-" + item.Id));
            lock (item.Segments) item.Segments.Clear();
            item.Done = 0;
            item.Error = null;
            item.Missing = false;
            item.FinishedUtc = null;
            item.FileName = FreeName(item.Folder, item.FileName, item);
            item.Status = Status.Queued;
            Save();
            Pump();
            return item;
        }

        // Renames a download and its file (or its unfinished part-file). Returns why not, or null.
        public string Rename(DownloadItem item, string name)
        {
            name = Http.Sanitize(name);
            if (name == null) return "Type a file name.";
            if (name == item.FileName) return null;
            if (item.Status == Status.Downloading) return "Pause the download first.";
            var target = Path.Combine(item.Folder ?? "", name);
            bool sameFile = string.Equals(target, item.FilePath, StringComparison.OrdinalIgnoreCase); // only the case changes
            if (!sameFile && (File.Exists(target) || File.Exists(target + ".pcmpart") || FreeName(item.Folder, name, item) != name))
                return "There is already a file with that name in this folder.";
            try
            {
                if (item.Status == Status.Completed) { if (File.Exists(item.FilePath)) File.Move(item.FilePath, target); }
                else if (File.Exists(item.TempPath)) File.Move(item.TempPath, target + ".pcmpart");
            }
            catch (Exception ex) { return ex.Message; }
            item.FileName = name;
            item.Category = Categories.Of(name) == "Other" ? item.Category : Categories.Of(name);
            Save();
            return null;
        }

        // Starts queued downloads, oldest first, while there are free slots.
        public void Pump()
        {
            while (true)
            {
                lock (running) if (running.Count >= Math.Max(1, Settings.MaxActive)) return;
                bool open = InWindow();
                var next = Items.Where(i => i.Status == Status.Queued && (open || i.Forced)).OrderBy(i => i.AddedUtc).FirstOrDefault();
                if (next == null) return;
                Run(next);
            }
        }

        void Run(DownloadItem item)
        {
            if (Hosts.IsSingle(item.Host)) item.SingleConnection = true;
            var r = new Runner
            {
                Downloader = item.IsMedia ? (IJob)new MediaJob(item, Settings.Connections) : new Downloader(item, Settings.Connections),
                Cancel = new CancellationTokenSource(),
                LastDone = item.Done,
                LastAt = DateTime.UtcNow,
            };
            lock (running) running[item] = r;
            item.Error = null;
            item.Status = Status.Downloading;
            var job = Task.Run(() => r.Downloader.RunAsync(r.Cancel.Token));
            job.ContinueWith(t => Post(() => Finish(item, r, t)));
        }

        void Finish(DownloadItem item, Runner r, Task job)
        {
            lock (running) running.Remove(item);
            item.Speed = 0;
            item.Connections = 0;
            item.Stage = null;
            item.StageText = null;
            var ex = job.Exception?.GetBaseException();
            if (job.Status == TaskStatus.RanToCompletion)
            {
                item.Done = item.Size;
                item.Status = Status.Completed;
                completedSince = true;
                item.FinishedUtc = DateTime.UtcNow;
                DownloadHistory.Add(item); // kept even after the list is cleared
                Completed?.Invoke(item);
            }
            else if (job.IsCanceled || ex is OperationCanceledException)
            {
                if (item.Status == Status.Downloading) item.Status = item.Requeue ? Status.Queued : Status.Paused;
                item.Requeue = false;
            }
            else if (!item.IsMedia && ex is HttpStatusError h && RefusalCodes.Contains(h.Status) && !item.SingleConnection && item.Resumable)
            {
                // The site turned the split download away: carry on with one connection.
                item.SingleConnection = true;
                item.Status = Status.Queued;
            }
            else
            {
                item.Error = ex?.Message ?? "Unknown error";
                item.Status = Status.Failed;
                Failed?.Invoke(item);
            }
            if (item.SingleConnection) Hosts.SetSingle(item.Host);
            item.RaiseFigures();
            Save();
            Pump();
        }

        void Tick()
        {
            List<KeyValuePair<DownloadItem, Runner>> list;
            lock (running) list = running.ToList();
            double total = 0;
            bool save = ++ticks % 4 == 0;
            var now = DateTime.UtcNow;
            foreach (var kv in list)
            {
                var item = kv.Key;
                var r = kv.Value;
                if (save) r.Downloader.Checkpoint();
                long d = r.Downloader.Done;
                double secs = Math.Max(0.05, (now - r.LastAt).TotalSeconds);
                double inst = Math.Max(0, (d - r.LastDone) / secs);
                item.Speed = item.Speed <= 0 ? inst : item.Speed * 0.6 + inst * 0.4;
                r.LastDone = d;
                r.LastAt = now;
                item.Done = d;
                item.Connections = r.Downloader.ActiveConnections;
                item.RaiseFigures();
                total += item.Speed;
            }
            TotalSpeed = total;
            // The schedule: when its window closes, running downloads go back to the queue; when it opens, the queue starts.
            bool open = InWindow();
            ScheduleHolding = !open;
            if (!open)
                foreach (var kv in list)
                    if (!kv.Key.Forced && kv.Key.Status == Status.Downloading) { kv.Key.Requeue = true; kv.Value.Cancel.Cancel(); }
            if (Settings.ScheduleOn) Pump();
            bool busy = Items.Any(i => i.Status == Status.Queued || i.Status == Status.Downloading);
            if (wasBusy && !busy && completedSince) { completedSince = false; AllDone?.Invoke(); }
            wasBusy = busy;
            if (save && list.Count > 0) Save();
            if (ticks % 1200 == 0) CheckYtDlp(); // every 10 minutes
            Ticked?.Invoke();
        }

        void Post(Action a)
        {
            if (ui != null) ui.Post(_ => a(), null);
            else lock (Items) a();
        }

        public void Shutdown()
        {
            timer.Dispose();
            List<Runner> list;
            lock (running) list = running.Values.ToList();
            foreach (var r in list) { r.Downloader.Checkpoint(); }
            // Leave running items marked Downloading so they resume on next start.
            Save();
        }

        static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (Exception logEx) { Log.Error(logEx); } }
    }
}
