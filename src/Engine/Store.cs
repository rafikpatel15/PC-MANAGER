using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace PCManager.Downloads
{
    public static class Json
    {
        static readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public static T Load<T>(string path) where T : new()
        {
            try { if (File.Exists(path)) return serializer.Deserialize<T>(File.ReadAllText(path)) ?? new T(); }
            catch (Exception) { TryBackup(path); }
            return new T();
        }

        // Writes beside the file, then swaps it in, so a crash mid-save never leaves half a file.
        public static void Save(string path, object value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, serializer.Serialize(value));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        public static T Clone<T>(T value) where T : class =>
            value == null ? null : serializer.Deserialize<T>(serializer.Serialize(value));

        static void TryBackup(string path)
        {
            try { File.Copy(path, path + ".broken", true); } catch (Exception logEx) { Log.Error(logEx); }
        }
    }

    public class Settings
    {
        public int MaxActive { get; set; } = 3;          // downloads running at once
        public int Connections { get; set; } = 16;       // connections per download
        public string Root { get; set; } = Categories.DefaultRoot; // before 2.3.9: one folder for all; read only for old settings files
        public Dictionary<string, string> Folders { get; set; } = new Dictionary<string, string>(); // category -> its own folder, when changed (files go straight in)
        public bool CloseToTray { get; set; } = true;
        public bool ShowToasts { get; set; } = true;
        public bool TrayHintShown { get; set; }
        public List<string> AutoStartExts { get; set; } = new List<string>(); // browser downloads of these types skip the dialog
        public int ForgetFinishedDays { get; set; }      // finished downloads leave the list after this many days (0: never; files stay)

        public string ToastPlace { get; set; } = "corner"; // the download notice: "corner" (by the clock), "left" (slides in, bottom-left) or "top" (drops down, middle)
        public bool PlaySounds { get; set; } = true;       // a chime when a download finishes, a low tone when one fails

        public bool WatchClipboard { get; set; } = true; // copying a link to a file offers to download it
        public bool UpdateYtDlp { get; set; } = true;     // keep yt-dlp current (sites change often)
        public DateTime? YtDlpCheckedUtc { get; set; }

        public Dictionary<string, double> ColumnWidths { get; set; } = new Dictionary<string, double>(); // list column -> width, once dragged
        public double[] NewDownloadAt { get; set; }       // where the New download dialog was last dragged to (left, top); null: centred
        public bool CompactRows { get; set; }             // the list as one dense line per download
        public string Theme { get; set; } = "dark";       // "dark", "light" or "system" (follow Windows)
        public string AccentColor { get; set; } = "#4C9EFF";

        // Settings > Downloads (PC Manager's own): saving, the browser takeover and the button on sites.
        public bool SortByCategory { get; set; } = true;  // before 2.3.9; no longer used (each category has its own folder)
        public bool AskFirst { get; set; } = true;        // browser downloads open the New download window (else they start at once)
        // Schedule: the queue only starts downloads between these times (24-hour "HH:mm"; a window past midnight is fine).
        public bool ScheduleOn { get; set; }
        public string ScheduleFrom { get; set; } = "01:00";
        public string ScheduleTo { get; set; } = "07:00";
        // Once every download has finished: "none", "sleep", "hibernate" or "shutdown". One time only.
        public string AfterAll { get; set; } = "none";
        public int SpeedLimitKB { get; set; }            // all downloads together, KB/s (0: no limit)
        public bool CaptureBrowser { get; set; } = true;  // take over the browser's downloads
        public int CaptureMinKB { get; set; }            // ...only files at least this big (0: any size)
        public List<string> CaptureExts { get; set; } = new List<string>(); // ...only these types (empty: every type)
        public List<string> SkipSites { get; set; } = new List<string>();   // never take over downloads from these sites
        public bool SiteButton { get; set; } = true;      // the Download button on videos and audio
        public string ButtonPlace { get; set; } = "top";  // "top" (top centre), "right" (top-right corner), "bottom", "corner" (pop-out in the page's corner)
        public List<string> ButtonHiddenSites { get; set; } = new List<string>();

        public bool AutoStarts(string fileName)
        {
            if (!AskFirst) return true;
            var ext = Path.GetExtension(fileName ?? "").TrimStart('.');
            return ext.Length > 0 && AutoStartExts != null && AutoStartExts.Exists(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
        }

        // Where a category saves: the folder picked for it (straight in, no category folder made), else
        // Downloads\PC Manager\<Category>.
        public string FolderFor(string category)
        {
            category = Categories.Known(category);
            return Folders != null && Folders.TryGetValue(category, out var f) && !string.IsNullOrEmpty(f) ? f : DefaultFolder(category);
        }

        public static string DefaultFolder(string category) => Path.Combine(Categories.DefaultRoot, Categories.Known(category));

        // Settings > Downloads: a folder for one category; null (or its default) goes back to the default.
        public void SetFolder(string category, string folder)
        {
            category = Categories.Known(category);
            if (Folders == null) Folders = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(folder) || string.Equals(Path.GetFullPath(folder).TrimEnd('\\'), DefaultFolder(category), StringComparison.OrdinalIgnoreCase)) Folders.Remove(category);
            else Folders[category] = folder;
        }

        // A site in a list ("example.com" also covers "www." and other subdomains).
        public static bool SiteIn(List<string> sites, string url)
        {
            if (sites == null || sites.Count == 0 || string.IsNullOrEmpty(url)) return false;
            string host;
            try { host = new Uri(url).Host.ToLowerInvariant(); } catch (UriFormatException) { return false; }
            return sites.Exists(s => { var t = (s ?? "").Trim().ToLowerInvariant(); return t.Length > 0 && (host == t || host.EndsWith("." + t)); });
        }

        public static Settings Load() => Json.Load<Settings>(AppPaths.Settings);
        public void Save() => Json.Save(AppPaths.Settings, this);
    }

    // Sites that refused split downloads: their downloads start straight on one connection.
    public class HostRules
    {
        public Dictionary<string, DateTime> SingleConnection { get; set; } = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        public bool IsSingle(string host) => !string.IsNullOrEmpty(host) && SingleConnection.ContainsKey(host);

        public bool SetSingle(string host)
        {
            if (string.IsNullOrEmpty(host) || IsSingle(host)) return false;
            SingleConnection[host] = DateTime.UtcNow;
            Save();
            return true;
        }

        public static HostRules Load()
        {
            var r = Json.Load<HostRules>(AppPaths.Hosts);
            r.SingleConnection = new Dictionary<string, DateTime>(r.SingleConnection ?? new Dictionary<string, DateTime>(), StringComparer.OrdinalIgnoreCase);
            return r;
        }

        public void Save() { try { Json.Save(AppPaths.Hosts, this); } catch (Exception logEx) { Log.Error(logEx); } }
    }
}
