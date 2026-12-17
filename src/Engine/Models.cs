using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Web.Script.Serialization;

namespace PCManager.Downloads
{
    public enum Status { Queued, Downloading, Paused, Completed, Failed }

    // One piece of the file still to fetch: bytes [Pos, End). A connection works on one piece at a
    // time; finished pieces are dropped, so the list is also the resume map.
    public class Segment
    {
        public long Pos { get; set; }
        public long End { get; set; }
        [ScriptIgnore] public bool Active;
    }

    // Where a video/audio download can be found, most precise first: a page or embed URL that
    // yt-dlp's site support handles ("site"), or a media file / HLS / DASH address seen on the page
    // ("direct"), with the headers the page used.
    public class MediaTarget
    {
        public string Url { get; set; }
        public string Mode { get; set; }
        public Dictionary<string, string> Headers { get; set; } = new Dictionary<string, string>();
    }

    // What a video/audio download is: where to find it, and the format picked in the menu (a
    // format id the site offers) or a preset (best video, best audio, MP3 at a bitrate).
    public class MediaSpec
    {
        public List<MediaTarget> Targets { get; set; } = new List<MediaTarget>();
        public string ProbeId { get; set; }
        public string FormatId { get; set; }
        public string Preset { get; set; }
        public string Label { get; set; }
        public string Title { get; set; }
        public string Thumbnail { get; set; }
        public bool Video { get; set; }
    }

    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }

        protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    // A download in the list. The plain properties are saved to downloads.json; the [ScriptIgnore]
    // ones are live figures and display text, refreshed by the manager twice a second.
    public class DownloadItem : Observable
    {
        string fileName, folder, category, error;
        long size = -1, done;
        Status status;
        double speed;
        int connections;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Url { get; set; }
        public string PageUrl { get; set; }      // sent as Referer
        // The browser's cookies for this download. Never written as plain text: downloads.json (and so a
        // settings backup) holds only CookiesSealed, encrypted for this Windows user (DPAPI).
        [ScriptIgnore] public string Cookies { get; set; }
        public string CookiesSealed
        {
            get
            {
                if (string.IsNullOrEmpty(Cookies)) return null;
                try { return Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(Cookies), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
                catch (Exception) { return null; }
            }
            set
            {
                if (string.IsNullOrEmpty(value)) return;
                try { Cookies = System.Text.Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(value), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
                catch (Exception) { Cookies = null; }
            }
        }
        public string UserAgent { get; set; }
        public string Source { get; set; } = "Manual";
        public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
        public DateTime? FinishedUtc { get; set; }
        public bool Resumable { get; set; }
        public bool SingleConnection { get; set; } // the site refused split downloads
        public List<Segment> Segments { get; set; } = new List<Segment>();
        public MediaSpec Media { get; set; }       // set for video/audio found on a page
        string stage, stageText;
        [ScriptIgnore] public bool IsMedia => Media != null;
        [ScriptIgnore] public bool Forced;   // started by hand: the schedule does not hold it
        [ScriptIgnore] public bool Requeue;  // being stopped because the schedule window closed: goes back to the queue
        [ScriptIgnore] public Dictionary<string, string> ExtraHeaders; // for one run only (media streams)
        // Media steps: info, download, convert, save; and what is happening, for the list and the page card.
        [ScriptIgnore] public string Stage { get => stage; set => Set(ref stage, value); }
        [ScriptIgnore] public string StageText { get => stageText; set { if (Set(ref stageText, value)) Raise(nameof(StateText)); } }
        // A finished file that is no longer where it was saved (moved or deleted outside the app).
        bool missing;
        [ScriptIgnore] public bool Missing { get => missing; set { if (Set(ref missing, value)) Raise(nameof(StateText)); } }
        [ScriptIgnore] public string FinishedText => FinishedUtc.HasValue ? Format.When(FinishedUtc.Value.ToLocalTime()) : "";

        public string FileName { get => fileName; set { if (Set(ref fileName, value)) { Raise(nameof(Ext)); Raise(nameof(FilePath)); } } }
        public string Folder { get => folder; set { if (Set(ref folder, value)) Raise(nameof(FilePath)); } }
        public string Category { get => category; set => Set(ref category, value); }
        public long Size { get => size; set { if (Set(ref size, value)) RaiseFigures(); } }
        public long Done { get => done; set { if (Set(ref done, value)) RaiseFigures(); } }
        public Status Status { get => status; set { if (Set(ref status, value)) RaiseFigures(); } }
        public string Error { get => error; set { if (Set(ref error, value)) Raise(nameof(StateText)); } }

        [ScriptIgnore] public double Speed { get => speed; set { if (Set(ref speed, value)) RaiseFigures(); } }
        [ScriptIgnore] public int Connections { get => connections; set { if (Set(ref connections, value)) Raise(nameof(InfoText)); } }
        [ScriptIgnore] public string FilePath => Path.Combine(Folder ?? "", FileName ?? "");
        [ScriptIgnore] public string TempPath => FilePath + ".pcmpart";
        [ScriptIgnore] public string Host { get { try { return new Uri(Url).Host; } catch (UriFormatException) { return ""; } } }
        [ScriptIgnore] public string Site => Host.StartsWith("www.") ? Host.Substring(4) : Host;
        [ScriptIgnore] public string Ext { get { var e = Path.GetExtension(FileName ?? "").TrimStart('.').ToUpperInvariant(); return e.Length == 0 ? "?" : e.Length > 4 ? e.Substring(0, 4) : e; } }
        [ScriptIgnore] public bool IsActive => Status == Status.Downloading;

        // The page the download came from, to open again: the page the browser was on, else the
        // site's front page (the file link itself would just start the download again).
        [ScriptIgnore]
        public Uri SourceUri
        {
            get
            {
                if (Uri.TryCreate(PageUrl, UriKind.Absolute, out var p) && (p.Scheme == Uri.UriSchemeHttp || p.Scheme == Uri.UriSchemeHttps)) return p;
                if (Uri.TryCreate(Url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                    return IsMedia ? u : new Uri(u.GetLeftPart(UriPartial.Authority) + "/");
                return null;
            }
        }
        // Whether the row can show the per-part map: a plain download that is running with a piece list.
        [ScriptIgnore] public bool HasMap { get { if (Status != Status.Downloading || IsMedia || Size <= 0) return false; lock (Segments) return Segments.Count > 0; } }
        // The list can offer a new link for anything not finished.
        [ScriptIgnore] public bool CanRefresh => Status != Status.Completed;
        [ScriptIgnore] public bool LinkProblem => Status == Status.Failed && Friendly.NeedsNewLink(Error);

        [ScriptIgnore] public double Progress => Status == Status.Completed ? 100 : Size > 0 ? Math.Min(100, Done * 100.0 / Size) : 0;
        [ScriptIgnore] public string SizeText => Size >= 0 ? Format.Bytes(Size) : Done > 0 ? Format.Bytes(Done) + "+" : "—";
        [ScriptIgnore] public string SpeedText => Status == Status.Downloading && Speed > 0 ? Format.Bytes((long)Speed) + "/s" : "";
        [ScriptIgnore] public string LeftText => Status == Status.Downloading && Speed > 1 && Size > 0 ? Format.Duration((Size - Done) / Speed) : "";
        [ScriptIgnore] public string AddedText => Format.When(AddedUtc.ToLocalTime());
        [ScriptIgnore]
        public string StateText
        {
            get
            {
                switch (Status)
                {
                    case Status.Downloading:
                        if (IsMedia && Stage != "download") return StageText ?? "Starting";
                        return Size > 0 ? $"{(IsMedia ? StageText ?? "Downloading" : "Downloading")} {Progress:0}%" : "Downloading";
                    case Status.Queued: return DownloadManager.ScheduleHolding && !Forced ? "Waiting for schedule" : "Queued";
                    case Status.Paused:
                        return Done > 0 && Size > 0 ? $"Paused {Progress:0}%" : "Not started";
                    case Status.Completed: return Missing ? "File missing" : "Completed";
                    default: return "Failed" + (string.IsNullOrEmpty(Error) ? "" : " · " + Friendly.Error(Error));
                }
            }
        }
        [ScriptIgnore]
        public string InfoText
        {
            get
            {
                var parts = new List<string>();
                if (Status == Status.Downloading) parts.Add(Connections == 1 ? "1 connection" : $"{Connections} connections");
                if (SingleConnection) parts.Add("site allows one connection");
                parts.Add(Resumable ? "resume supported" : Status == Status.Completed ? "" : "no resume");
                if (Size > 0 && Status != Status.Completed) parts.Add($"{Format.Bytes(Done)} of {Format.Bytes(Size)}");
                else if (Status == Status.Completed && Size > 0) parts.Add(Format.Bytes(Size));
                return string.Join(" · ", parts.Where(p => p.Length > 0));
            }
        }

        // The file map: 32 cells across the file, each 0..1 by how much of it is downloaded.
        [ScriptIgnore]
        public double[] Map
        {
            get
            {
                var cells = new double[32];
                if (Status == Status.Completed) { for (int i = 0; i < cells.Length; i++) cells[i] = 1; return cells; }
                if (Size <= 0) return cells;
                double cell = Size / (double)cells.Length;
                for (int i = 0; i < cells.Length; i++) cells[i] = 1;
                List<Segment> segs;
                lock (Segments) segs = Segments.Select(s => new Segment { Pos = s.Pos, End = s.End }).ToList();
                if (segs.Count == 0 && Done == 0) return new double[cells.Length];
                foreach (var s in segs)
                    for (int i = (int)(s.Pos / cell); i < cells.Length && i * cell < s.End; i++)
                    {
                        double a = Math.Max(s.Pos, i * cell), b = Math.Min(s.End, (i + 1) * cell);
                        if (b > a) cells[i] -= (b - a) / cell;
                    }
                return cells.Select(c => Math.Max(0, Math.Min(1, c))).ToArray();
            }
        }

        public void RaiseFigures()
        {
            foreach (var n in new[] { nameof(Progress), nameof(SizeText), nameof(SpeedText), nameof(LeftText), nameof(StateText), nameof(InfoText), nameof(Map), nameof(IsActive), nameof(FinishedText), nameof(HasMap) })
                Raise(n);
        }
    }

    // Error texts in plain words, with what to do about them.
    public static class Friendly
    {
        // The link itself is what's wrong (expired, moved, needs sign-in): a new link fixes it.
        public static bool NeedsNewLink(string error) =>
            error != null && (error.Contains("(403)") || error.Contains("(404)") || error.Contains("(410)") || error.Contains("(401)"));

        public static string Error(string error)
        {
            if (string.IsNullOrEmpty(error)) return "";
            if (error.Contains("(403)")) return "The link expired or the site refused access. Refresh the link.";
            if (error.Contains("(404)") || error.Contains("(410)")) return "The file is no longer at that link. Refresh the link or open its page.";
            if (error.Contains("(401)")) return "The site wants you to sign in. Open its page, then refresh the link.";
            if (error.Contains("(429)")) return "The site says too many requests. Wait a minute, then retry.";
            if (error.Contains("Server ignored the range") || error.Contains("(416)")) return "The site doesn't allow resuming. Retry starts over.";
            if (error.Contains("Connection closed early")) return "The connection dropped. Retry to carry on.";
            var low = error.ToLowerInvariant();
            if (low.Contains("no such host") || low.Contains("name could not be resolved") || low.Contains("unable to connect") || low.Contains("timed out") || low.Contains("actively refused") || low.Contains("remote name"))
                return "Can't reach the site. Check your internet connection, then retry.";
            if (low.Contains("not enough space") || low.Contains("disk is full") || low.Contains("no space"))
                return "The disk is full. Free some space, then retry.";
            if (low.Contains("access to the path") || low.Contains("denied"))
                return "Can't write to the folder. Pick another folder or check its permissions.";
            return error;
        }
    }

    public static class Format
    {
        public static string Bytes(long b)
        {
            if (b < 1024) return b + " B";
            string[] u = { "KB", "MB", "GB", "TB" };
            double v = b;
            int i = -1;
            do { v /= 1024; i++; } while (v >= 1000 && i < u.Length - 1);
            return (v >= 100 ? v.ToString("0") : v >= 10 ? v.ToString("0.0") : v.ToString("0.00")) + " " + u[i];
        }

        public static string Duration(double seconds)
        {
            if (double.IsInfinity(seconds) || double.IsNaN(seconds)) return "";
            var t = TimeSpan.FromSeconds(Math.Ceiling(seconds));
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
        }

        public static string When(DateTime local)
        {
            var today = DateTime.Today;
            if (local.Date == today) return "Today " + local.ToString("h:mm tt");
            if (local.Date == today.AddDays(-1)) return "Yesterday " + local.ToString("h:mm tt");
            return local.ToString("MMM d, yyyy");
        }
    }
}
