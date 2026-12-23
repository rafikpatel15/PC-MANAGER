// PC Manager - download history: one short line per finished download (when, website, file name),
// kept apart from the download list, so Clear finished, Delete or a moved file never take it away.
// The newest 500 are kept (older ones drop off as new ones come); History > Clear empties it.
// Stored as history.txt beside downloads.json: time (UTC, ISO) <tab> website <tab> file name <tab> link
// (the page it came from, else the file's address; older lines without it still load).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace PCManager.Downloads
{
    public sealed class HistoryEntry
    {
        public DateTime Utc;
        public string Site, FileName, Url;

        // The address to open: the saved link, else the website itself. Only web addresses.
        public string OpenUrl
        {
            get
            {
                if (DownloadHistory.IsWeb(Url)) return Url;
                return string.IsNullOrEmpty(Site) ? null : "https://" + Site + "/";
            }
        }
    }

    public static class DownloadHistory
    {
        public const int Max = 500;
        static readonly object gate = new object();
        static List<HistoryEntry> entries; // oldest first
        public static event Action Changed;

        static string FilePath => Path.Combine(AppPaths.Data, "history.txt");

        // Newest first.
        public static List<HistoryEntry> All()
        {
            lock (gate) { Ensure(); return Enumerable.Reverse(entries).ToList(); }
        }

        public static int Count { get { lock (gate) { Ensure(); return entries.Count; } } }

        // The website a download came from: the page's site when known (the file itself often
        // sits on a CDN), else the file link's.
        public static string SiteOf(DownloadItem d)
        {
            string host = "";
            Uri u;
            if (!string.IsNullOrEmpty(d.PageUrl) && Uri.TryCreate(d.PageUrl, UriKind.Absolute, out u) && (u.Scheme == "http" || u.Scheme == "https")) host = u.Host;
            if (host.Length == 0) host = d.Host;
            return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host.Substring(4) : host;
        }

        // The link a download came from: the page when known, else the file's own address.
        public static string LinkOf(DownloadItem d) => IsWeb(d.PageUrl) ? d.PageUrl : IsWeb(d.Url) ? d.Url : "";

        public static bool IsWeb(string s)
        {
            Uri u;
            return !string.IsNullOrEmpty(s) && Uri.TryCreate(s, UriKind.Absolute, out u) && (u.Scheme == "http" || u.Scheme == "https");
        }

        public static void Add(DownloadItem d)
        {
            if (d == null) return;
            lock (gate)
            {
                Ensure();
                entries.Add(new HistoryEntry { Utc = d.FinishedUtc ?? DateTime.UtcNow, Site = SiteOf(d), FileName = d.FileName ?? "", Url = LinkOf(d) });
                if (entries.Count > Max) entries.RemoveRange(0, entries.Count - Max);
                Save();
            }
            Changed?.Invoke();
        }

        public static void Remove(ICollection<HistoryEntry> picked)
        {
            if (picked == null || picked.Count == 0) return;
            lock (gate) { Ensure(); entries.RemoveAll(picked.Contains); Save(); }
            Changed?.Invoke();
        }

        public static void Clear()
        {
            lock (gate) { entries = new List<HistoryEntry>(); Save(); }
            Changed?.Invoke();
        }

        // The first time (no file yet), what the download list already holds as finished starts it off.
        public static void SeedIfNew(IEnumerable<DownloadItem> items)
        {
            lock (gate)
            {
                if (File.Exists(FilePath)) return;
                entries = items.Where(i => i.Status == Status.Completed)
                    .OrderBy(i => i.FinishedUtc ?? i.AddedUtc)
                    .Select(i => new HistoryEntry { Utc = i.FinishedUtc ?? i.AddedUtc, Site = SiteOf(i), FileName = i.FileName ?? "", Url = LinkOf(i) })
                    .ToList();
                if (entries.Count > Max) entries.RemoveRange(0, entries.Count - Max);
                Save();
            }
        }

        // Lines saved before links were kept get theirs from the list when the same download is still there.
        public static void FillLinks(IEnumerable<DownloadItem> items)
        {
            bool changed = false;
            lock (gate)
            {
                Ensure();
                foreach (var e in entries)
                {
                    if (!string.IsNullOrEmpty(e.Url)) continue;
                    var d = items.FirstOrDefault(i => i.Status == Status.Completed && string.Equals(i.FileName, e.FileName, StringComparison.OrdinalIgnoreCase) && SiteOf(i) == e.Site);
                    var link = d == null ? "" : LinkOf(d);
                    if (link.Length > 0) { e.Url = link; changed = true; }
                }
                if (changed) Save();
            }
        }

        static void Ensure()
        {
            if (entries != null) return;
            entries = new List<HistoryEntry>();
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    DateTime t;
                    if (p.Length < 3 || !DateTime.TryParse(p[0], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t)) continue;
                    entries.Add(new HistoryEntry { Utc = t, Site = p[1], FileName = p[2], Url = p.Length > 3 ? p[3] : "" });
                }
                if (entries.Count > Max) entries.RemoveRange(0, entries.Count - Max);
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        static string Clean(string s) => (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        static void Save()
        {
            try
            {
                Directory.CreateDirectory(AppPaths.Data);
                var lines = entries.Select(e => e.Utc.ToString("o", CultureInfo.InvariantCulture) + "\t" + Clean(e.Site) + "\t" + Clean(e.FileName) + "\t" + Clean(e.Url));
                var tmp = FilePath + ".tmp";
                File.WriteAllLines(tmp, lines, new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
            }
            catch (Exception ex) { Log.Error(ex); }
        }
    }
}
