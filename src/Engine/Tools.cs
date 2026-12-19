using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PCManager.Downloads
{
    // The helper programs video and audio downloads need, fetched the first time they're needed
    // into %LOCALAPPDATA%\PC Manager\tools (the installer stays small):
    //   yt-dlp.exe              finds the media on ~1800 sites and lists its formats (23 MB)
    //   ffmpeg.exe, ffprobe.exe merges video + audio, converts to MP3 ("shared" build, 92 MB zip)
    //   qjs.exe                 QuickJS, the JavaScript engine yt-dlp needs for YouTube (2 MB),
    //                           only when the PC has neither Node nor Deno
    public static class Tools
    {
        public static string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCManager", "tools");
        public static string YtDlp => Path.Combine(Folder, "yt-dlp.exe");
        public static string Ffmpeg => Path.Combine(Folder, "ffmpeg.exe");
        public static string QuickJs => Path.Combine(Folder, "qjs.exe");

        const string YtDlpUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
        const string FfmpegUrl = "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl-shared.zip";
        // QuickJS publishes no checksum file, so one release is pinned: its SHA-256 (also what GitHub lists for it) is checked.
        const string QuickJsUrl = "https://github.com/quickjs-ng/quickjs/releases/download/v0.18.0/qjs-windows-x86_64.exe";
        const string QuickJsSha256 = "ff03398d74ea6e6bd3a8e58058f7003225abcac229d7d57775b7aaae812a49c7";
        // Checksums published beside each release; downloads are checked against them.
        const string YtDlpSums = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/SHA2-256SUMS";
        const string FfmpegSums = "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/checksums.sha256";

        static readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1); // one download of each at a time

        public static bool HaveYtDlp => File.Exists(YtDlp);
        public static bool HaveFfmpeg => File.Exists(Ffmpeg) && File.Exists(Path.Combine(Folder, "ffprobe.exe"));

        // progress(text, fraction 0..1 or -1)
        public static async Task EnsureYtDlp(Action<string, double> progress, CancellationToken ct)
        {
            var u = update; // yt-dlp swaps its own exe while updating: wait for that
            if (u != null) try { await u.ConfigureAwait(false); } catch (Exception logEx) { Log.Error(logEx); }
            await Ensure(() => HaveYtDlp, async () => await Fetch(YtDlpUrl, YtDlp, "Getting yt-dlp (first time only)", progress, ct, YtDlpSums, "yt-dlp.exe"), ct).ConfigureAwait(false);
        }

        // ---- Keeping yt-dlp current: sites change often, and yt-dlp follows within days ----

        static Task<string> update;

        // "2026.10.20", or null before yt-dlp is fetched.
        public static async Task<string> YtDlpVersion(CancellationToken ct)
        {
            if (!HaveYtDlp) return null;
            var r = await Media.Run(YtDlp, new[] { "--version" }, ct).ConfigureAwait(false);
            return r.Code == 0 ? r.Stdout.Trim() : null;
        }

        // yt-dlp's own updater (-U). Returns what happened: "Updated to 2026.10.20", "Up to date".
        public static Task<string> UpdateYtDlp(CancellationToken ct)
        {
            lock (updateLock) if (update == null || update.IsCompleted) update = Update(ct);
            return update;
        }

        static readonly object updateLock = new object();

        static async Task<string> Update(CancellationToken outer)
        {
            if (!HaveYtDlp) return "Not needed yet: yt-dlp is fetched with the first video download";
            await gate.WaitAsync(outer).ConfigureAwait(false);
            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(outer))
                {
                    cts.CancelAfter(TimeSpan.FromMinutes(3));
                    var r = await Media.Run(YtDlp, new[] { "-U" }, cts.Token).ConfigureAwait(false);
                    var text = r.Stdout + "\n" + r.Error;
                    var updated = System.Text.RegularExpressions.Regex.Match(text, @"Updated yt-dlp to \S*?@?(\d[\d.]+)");
                    if (updated.Success) return "Updated to " + updated.Groups[1].Value;
                    if (text.Contains("is up to date")) return "Up to date";
                    var error = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("ERROR"));
                    throw new Exception(error ?? $"yt-dlp -U exited with code {r.Code}");
                }
            }
            finally { gate.Release(); }
        }

        public static Task EnsureFfmpeg(Action<string, double> progress, CancellationToken ct) =>
            Ensure(() => HaveFfmpeg, async () =>
            {
                var zip = Path.Combine(Folder, "ffmpeg-download.zip");
                await Fetch(FfmpegUrl, zip, "Getting ffmpeg (first time only)", progress, ct, FfmpegSums, "ffmpeg-master-latest-win64-gpl-shared.zip");
                progress("Unpacking ffmpeg", -1);
                await Task.Run(() =>
                {
                    using (var archive = ZipFile.OpenRead(zip))
                        foreach (var e in archive.Entries)
                        {
                            // bin\ffmpeg.exe, bin\ffprobe.exe and the DLLs they share; not ffplay.
                            var parts = e.FullName.Split('/');
                            if (parts.Length < 2 || parts[parts.Length - 2] != "bin" || e.Name.Length == 0 || e.Name.StartsWith("ffplay")) continue;
                            e.ExtractToFile(Path.Combine(Folder, e.Name), true);
                        }
                }, ct);
                File.Delete(zip);
            }, ct);

        // The --js-runtimes argument for yt-dlp: Node or Deno when installed, else QuickJS.
        // (PCMANAGER_JS=quickjs forces QuickJS, to test what a PC without Node or Deno gets.)
        public static async Task<string> JsRuntimeArg(Action<string, double> progress, CancellationToken ct)
        {
            if (Environment.GetEnvironmentVariable("PCMANAGER_JS") != "quickjs")
            {
                var deno = OnPath("deno.exe");
                if (deno != null) return "deno:" + deno;
                var node = OnPath("node.exe");
                if (node != null) return "node:" + node;
            }
            await Ensure(() => File.Exists(QuickJs), async () => await Fetch(QuickJsUrl, QuickJs, "Getting QuickJS (first time only)", progress, ct, null, "qjs.exe", QuickJsSha256), ct);
            return "quickjs:" + QuickJs;
        }

        public static string OnPath(string exe)
        {
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try
                {
                    var p = Path.Combine(dir.Trim().Trim('"'), exe);
                    if (dir.Trim().Length > 0 && File.Exists(p)) return p;
                }
                catch (ArgumentException logEx) { Log.Error(logEx); }
            }
            return null;
        }

        static async Task Ensure(Func<bool> have, Func<Task> get, CancellationToken ct)
        {
            if (have()) return;
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try { if (!have()) { Directory.CreateDirectory(Folder); await get().ConfigureAwait(false); } }
            finally { gate.Release(); }
        }

        // Downloads url to dest. When sumsUrl is given, the file's SHA-256 must match the entry for sumName in
        // that checksums file (published with the release); a mismatch, or no entry, deletes the download.
        static async Task Fetch(string url, string dest, string what, Action<string, double> progress, CancellationToken ct, string sumsUrl = null, string sumName = null, string pinnedSha = null)
        {
            progress(what, 0);
            var part = dest + ".part";
            try
            {
                var item = new DownloadItem { Url = url };
                using (var req = Http.Request(item, -1, -1))
                using (var res = await Http.Send(req, ct).ConfigureAwait(false))
                {
                    if (!res.IsSuccessStatusCode) throw new HttpStatusError((int)res.StatusCode, $"{what.Split('(')[0].Trim()} failed: HTTP {(int)res.StatusCode}");
                    long total = res.Content.Headers.ContentLength ?? -1, got = 0;
                    using (var src = await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (ct.Register(res.Dispose))
                    using (var dst = File.Create(part))
                    {
                        var buf = new byte[1 << 17];
                        int n;
                        var last = DateTime.MinValue;
                        while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                        {
                            dst.Write(buf, 0, n);
                            got += n;
                            if (total > 0 && (DateTime.UtcNow - last).TotalMilliseconds > 300)
                            {
                                last = DateTime.UtcNow;
                                progress($"{what} · {Format.Bytes(got)} of {Format.Bytes(total)}", got / (double)total);
                            }
                        }
                    }
                }
                if (sumsUrl != null || pinnedSha != null)
                {
                    progress("Checking the download", -1);
                    var expected = pinnedSha ?? await ExpectedHash(sumsUrl, sumName, ct).ConfigureAwait(false);
                    string actual;
                    using (var sha = System.Security.Cryptography.SHA256.Create())
                    using (var f = File.OpenRead(part))
                        actual = BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
                    if (expected == null) throw new InvalidDataException($"No checksum was published for {sumName}, so it was not installed.");
                    if (expected != actual) throw new InvalidDataException($"{sumName} did not match its published checksum, so it was not installed.");
                }
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(part, dest);
            }
            catch
            {
                try { File.Delete(part); } catch (IOException logEx) { Log.Error(logEx); }
                throw;
            }
        }

        // The SHA-256 listed for a file in a "hash  name" checksums file, or null.
        static async Task<string> ExpectedHash(string sumsUrl, string name, CancellationToken ct)
        {
            using (var req = Http.Request(new DownloadItem { Url = sumsUrl }, -1, -1))
            using (var res = await Http.Send(req, ct).ConfigureAwait(false))
            {
                if (!res.IsSuccessStatusCode) return null;
                var text = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                foreach (var line in text.Split('\n'))
                {
                    var parts = line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 && parts[1].TrimStart('*') == name && parts[0].Length == 64) return parts[0].ToLowerInvariant();
                }
                return null;
            }
        }

        public static string Describe() =>
            string.Join(", ", new[] { HaveYtDlp ? "yt-dlp" : null, HaveFfmpeg ? "ffmpeg" : null, File.Exists(QuickJs) ? "QuickJS" : null }.Where(s => s != null));
    }
}
