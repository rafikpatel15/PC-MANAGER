using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PCManager.Downloads
{
    // Finding video and audio with yt-dlp: running it, reading the media info it extracts (-J),
    // the short format list the page menu shows, and the probe cache that lets a picked format
    // start at once. The download itself is MediaJob.
    public static class Media
    {
        public static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };
        public static string WorkRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCManager", "media");

        // ---- yt-dlp ----

        public class RunResult { public int Code; public string Stdout = ""; public string Error = ""; }

        public static async Task<List<string>> CommonArgs(Action<string, double> progress, CancellationToken ct)
        {
            var args = new List<string> { "--no-warnings", "--encoding", "utf-8", "--js-runtimes", await Tools.JsRuntimeArg(progress, ct) };
            if (Tools.HaveFfmpeg) { args.Add("--ffmpeg-location"); args.Add(Tools.Folder); }
            return args;
        }

        // Runs a tool with hidden window; stdout is kept (keepStdout) and every line goes to onLine.
        public static Task<RunResult> Run(string exe, IEnumerable<string> args, CancellationToken ct, Action<string> onLine = null, bool keepStdout = true)
        {
            var psi = new ProcessStartInfo(exe, string.Join(" ", args.Select(Quote)))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(exe),
            };
            var result = new RunResult();
            var stdout = new StringBuilder();
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var tcs = new TaskCompletionSource<RunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            // Finished when stdout and stderr have both ended and the process has exited. (Calling
            // WaitForExit() from an output handler deadlocks: it waits for that same handler.)
            var pending = 3;
            void Line(string l, bool err)
            {
                if (l == null) return;
                if (!err && keepStdout) lock (stdout) stdout.AppendLine(l);
                if (l.StartsWith("ERROR:")) result.Error = l.Substring(6).Trim();
                else if (err && l.Trim().Length > 0 && !l.StartsWith("WARNING")) result.Error = result.Error.Length == 0 ? l.Trim() : result.Error;
                try { onLine?.Invoke(l.Trim()); } catch (Exception logEx) { Log.Error(logEx); }
            }
            void Done()
            {
                if (Interlocked.Decrement(ref pending) > 0) return;
                result.Code = p.ExitCode;
                result.Stdout = stdout.ToString();
                if (ct.IsCancellationRequested) result.Error = "Cancelled";
                p.Dispose();
                tcs.TrySetResult(result);
            }
            p.OutputDataReceived += (s, e) => { if (e.Data == null) Done(); else Line(e.Data, false); };
            p.ErrorDataReceived += (s, e) => { if (e.Data == null) Done(); else Line(e.Data, true); };
            p.Exited += (s, e) => Done();
            try { p.Start(); }
            catch (Exception ex) { return Task.FromResult(new RunResult { Code = -1, Error = $"Could not start {Path.GetFileName(exe)}: {ex.Message}" }); }
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            int pid = p.Id;
            var reg = ct.Register(() => KillTree(pid));
            tcs.Task.ContinueWith(_ => reg.Dispose());
            return tcs.Task;
        }

        public static void KillTree(int pid)
        {
            try
            {
                var k = Process.Start(new ProcessStartInfo("taskkill", $"/PID {pid} /T /F") { CreateNoWindow = true, UseShellExecute = false });
                k?.WaitForExit(5000);
            }
            catch (Exception logEx) { Log.Error(logEx); }
        }

        // Windows command-line quoting (the rules CommandLineToArgvW reads back).
        public static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (var c in a)
            {
                if (c == '\\') { slashes++; continue; }
                sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                slashes = 0;
                sb.Append(c);
            }
            sb.Append('\\', slashes * 2).Append('"');
            return sb.ToString();
        }

        // ---- reading yt-dlp's JSON ----

        public static Dictionary<string, object> Obj(object o) => o as Dictionary<string, object>;
        public static object Get(Dictionary<string, object> d, string k) => d != null && d.TryGetValue(k, out var v) ? v : null;
        public static string Str(Dictionary<string, object> d, string k) { var v = Get(d, k); return v == null ? null : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture); }
        public static double Num(Dictionary<string, object> d, string k)
        {
            var v = Get(d, k);
            if (v == null || v is string || v is bool) return 0;
            try { return Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture); } catch (Exception) { return 0; }
        }
        public static bool Bool(Dictionary<string, object> d, string k) => Get(d, k) is bool b && b;
        public static List<Dictionary<string, object>> List(Dictionary<string, object> d, string k) =>
            (Get(d, k) as System.Collections.IEnumerable)?.Cast<object>().Select(Obj).Where(x => x != null).ToList() ?? new List<Dictionary<string, object>>();

        public static Dictionary<string, object> Parse(string json)
        {
            try { return Obj(Json.DeserializeObject(json)); } catch (Exception) { return null; }
        }

        // ---- errors a person can act on ----

        // Since 2026-12-30 the raw error is written to the log, and a mapped message ends with what the
        // site actually said (shortened), so "needs you to be signed in" can be told apart from a bot check.
        public static string Friendly(string raw)
        {
            var e = raw ?? "";
            if (e == "Cancelled") return e;
            if (e.Length > 0) Log.Info("yt-dlp: " + (e.Length > 600 ? e.Substring(0, 600) + "…" : e));
            string said = SiteSaid(e);
            string mapped = Mapped(e);
            if (mapped == null)
            {
                e = Regex.Replace(e, @"^ERROR:\s*", "");
                e = Regex.Replace(e, @"^\[[\w:]+\] [\w-]+: ", "");
                return e.Length == 0 ? "Download failed" : e;
            }
            return said == null ? mapped : mapped + " The site said: " + said;
        }

        // The error line without yt-dlp's prefixes, the [site] id: part and its help text; at most 140 characters.
        static string SiteSaid(string raw)
        {
            var line = (raw ?? "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal)) ?? "";
            line = Regex.Replace(line, @"^ERROR:\s*", "");
            line = Regex.Replace(line, @"^\[[\w:]+\] [\w-]+: ", "");
            line = Regex.Replace(line, @"\s*(Use --cookies|See https?://|Also see).*$", "", RegexOptions.IgnoreCase).Trim();
            if (line.Length == 0) return null;
            return line.Length > 140 ? line.Substring(0, 140).TrimEnd() + "…" : line;
        }

        static string Mapped(string e)
        {
            if (Regex.IsMatch(e, "DRM", RegexOptions.IgnoreCase)) return "This media is DRM-protected and can't be downloaded.";
            if (Regex.IsMatch(e, @"live (stream|event)|is_live|is live", RegexOptions.IgnoreCase)) return "Live streams can't be downloaded.";
            if (Regex.IsMatch(e, "Unsupported URL|No suitable extractor", RegexOptions.IgnoreCase)) return "No downloadable media found here. Play the video for a few seconds, then try again.";
            if (Regex.IsMatch(e, "HTTP Error 403", RegexOptions.IgnoreCase)) return "The site refused the download (403). Reload the page, play the media, then try again.";
            if (Regex.IsMatch(e, "HTTP Error 40[4]|HTTP Error 410", RegexOptions.IgnoreCase)) return "The media link expired. Reload the page and try again.";
            if (Regex.IsMatch(e, "not a bot", RegexOptions.IgnoreCase)) return "The site asked to confirm you're not a bot. Play the video for a few seconds in the browser, reload, and try again.";
            if (Regex.IsMatch(e, "log ?in|sign ?in|cookies|members-only|private video", RegexOptions.IgnoreCase)) return "This media needs you to be signed in. Sign in on the site, reload, and try again.";
            return null;
        }

        // ---- finding the media ----

        public class Extracted
        {
            public Dictionary<string, object> Info;
            public string InfoJson;
            public MediaTarget Target;
        }

        static IEnumerable<string> TargetArgs(MediaTarget t, string cookieFile)
        {
            // Site mode: only real site extractors, so an unsupported page fails in milliseconds.
            if (t.Mode == "site") { yield return "--ies"; yield return "default,-generic"; }
            foreach (var h in t.Headers ?? new Dictionary<string, string>())
            {
                if (string.IsNullOrEmpty(h.Value) || h.Value.IndexOfAny(new[] { '\r', '\n' }) >= 0) continue;
                if (h.Key == "User-Agent") { yield return "--user-agent"; yield return h.Value; }
                else if (h.Key == "Referer" || h.Key == "Origin") { yield return "--add-header"; yield return h.Key + ":" + h.Value; }
            }
            if (cookieFile != null && File.Exists(cookieFile)) { yield return "--cookies"; yield return cookieFile; }
        }

        // Tries each target with `yt-dlp -J`; the first that yields formats wins.
        public static async Task<Extracted> Extract(List<MediaTarget> targets, string cookieFile, Action<string, double> progress, CancellationToken ct)
        {
            var common = await CommonArgs(progress, ct);
            string lastError = "";
            for (int i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                string where;
                try { where = t.Mode == "site" ? new Uri(t.Url).Host : "the media stream"; } catch (UriFormatException) { continue; }
                progress(targets.Count > 1 ? $"Finding the media… ({i + 1} of {targets.Count})" : "Finding the media…", -1);
                var args = common.Concat(new[] { "-J", "--no-playlist", "--playlist-items", "1" }).Concat(TargetArgs(t, cookieFile)).Concat(new[] { "--", t.Url });
                var r = await Run(Tools.YtDlp, args, ct);
                if (ct.IsCancellationRequested) throw new OperationCanceledException();
                var info = Parse(r.Stdout);
                if (info != null && Str(info, "_type") == "playlist") info = List(info, "entries").FirstOrDefault();
                if (info != null && (List(info, "formats").Count > 0 || Str(info, "url") != null))
                {
                    if (Bool(info, "is_live") || Str(info, "live_status") == "is_live") { lastError = "live stream"; continue; }
                    return new Extracted { Info = info, InfoJson = Json.Serialize(info), Target = t };
                }
                var err = r.Error.Length > 0 ? r.Error : "no media found";
                // The most specific error wins: "Unsupported URL" from a site attempt says little.
                if (lastError.Length == 0 || !Regex.IsMatch(err, "Unsupported URL|No suitable extractor", RegexOptions.IgnoreCase)) lastError = err;
            }
            throw new Exception(Friendly(lastError));
        }

        // ---- playlists ----

        public class PlaylistEntry { public string Url, Title; }

        // A playlist's title and videos (address and title each), read without fetching any video.
        // Private and deleted videos are left out; at most max.
        public static async Task<(string Title, List<PlaylistEntry> Entries)> ListPlaylist(string url, int max, CancellationToken ct)
        {
            await Tools.EnsureYtDlp((t, f) => { }, ct);
            var common = await CommonArgs((t, f) => { }, ct);
            var args = common.Concat(new[] { "-J", "--flat-playlist", "--yes-playlist", "--playlist-end", max.ToString(), "--ies", "default,-generic", "--", url });
            var r = await Run(Tools.YtDlp, args, ct);
            if (ct.IsCancellationRequested) throw new OperationCanceledException();
            var info = Parse(r.Stdout);
            if (info == null || Str(info, "_type") != "playlist")
                throw new Exception(r.Error.Length > 0 ? Friendly(r.Error) : "This page isn't a playlist");
            var entries = new List<PlaylistEntry>();
            foreach (var e in List(info, "entries"))
            {
                var title = Str(e, "title") ?? "";
                var link = Str(e, "url") ?? Str(e, "webpage_url");
                if (link == null && Str(e, "id") != null && Regex.IsMatch(Str(e, "ie_key") ?? "", "^Youtube$", RegexOptions.IgnoreCase))
                    link = "https://www.youtube.com/watch?v=" + Str(e, "id");
                if (link == null || Regex.IsMatch(title, @"^\[(Private|Deleted) video\]$")) continue;
                entries.Add(new PlaylistEntry { Url = link, Title = title });
            }
            if (entries.Count == 0) throw new Exception("The playlist has no videos that can be downloaded");
            return (Str(info, "title") ?? "Playlist", entries);
        }

        // ---- the menu's format list ----

        static readonly (Regex re, string name)[] Codecs =
        {
            (new Regex("^avc|^h264", RegexOptions.IgnoreCase), "H.264"), (new Regex("^hev|^hvc|^h265", RegexOptions.IgnoreCase), "H.265"),
            (new Regex("^vp0?9", RegexOptions.IgnoreCase), "VP9"), (new Regex("^av01", RegexOptions.IgnoreCase), "AV1"), (new Regex("^vp0?8", RegexOptions.IgnoreCase), "VP8"),
        };
        static readonly Regex AudioFile = new Regex("^(mp3|m4a|aac|ogg|oga|opus|flac|wav|weba|mka)$");

        static string CodecName(string c) => Codecs.FirstOrDefault(x => x.re.IsMatch(c ?? "")).name ?? "";
        public static double SizeOf(Dictionary<string, object> f) => Num(f, "filesize") > 0 ? Num(f, "filesize") : Num(f, "filesize_approx");
        public static bool HasVideo(Dictionary<string, object> f)
        {
            var v = Str(f, "vcodec");
            if (v != null) return v != "none";
            return !(Str(f, "resolution") == "audio only" || Str(f, "video_ext") == "none" || AudioFile.IsMatch(Str(f, "ext") ?? ""));
        }
        static bool HasAudio(Dictionary<string, object> f) { var a = Str(f, "acodec"); return a == null || a != "none"; }
        static bool Usable(Dictionary<string, object> f) =>
            f != null && !Bool(f, "has_drm") && Str(f, "ext") != "mhtml" && Str(f, "protocol") != "mhtml"
            && !Regex.IsMatch(Str(f, "format_note") ?? Str(f, "format") ?? "", "storyboard|images", RegexOptions.IgnoreCase)
            && (HasVideo(f) || HasAudio(f));
        // Direct HTTP files beat HLS/DASH copies (they get the multi-connection download); the normal
        // audio mix beats the "-drc" (compressed) one.
        public static bool IsDirect(Dictionary<string, object> f) => Regex.IsMatch(Str(f, "protocol") ?? "", "^https?$") && Get(f, "fragments") == null;
        static int Rank(Dictionary<string, object> f) => (IsDirect(f) ? 4 : 0) + (Regex.IsMatch($"{Str(f, "format_id")} {Str(f, "format_note")}", "drc", RegexOptions.IgnoreCase) ? 0 : 2);
        static double EstSize(Dictionary<string, object> f, Dictionary<string, object> info)
        {
            var s = SizeOf(f);
            if (s > 0) return s;
            return Num(f, "tbr") > 0 && Num(info, "duration") > 0 ? Math.Round(Num(f, "tbr") * 1000 / 8 * Num(info, "duration")) : 0;
        }

        // Videos with several audio tracks (YouTube's auto-dubbed ones) offer each language at the same
        // bitrate: the original track always wins. yt-dlp marks it with language_preference 10 (dubs -1)
        // and "original"/"default" in its note; HLS copies only say "original" or "dubbed" in the note.
        public static int LangScore(Dictionary<string, object> f)
        {
            var note = Str(f, "format_note") ?? "";
            if (Num(f, "language_preference") >= 10 || Regex.IsMatch(note, @"\b(original|default)\b", RegexOptions.IgnoreCase)) return 2;
            if (Num(f, "language_preference") < 0 || Regex.IsMatch(note, @"dubbed", RegexOptions.IgnoreCase)) return 0;
            return 1;
        }

        public static Dictionary<string, object> BestAudioFor(Dictionary<string, object> info, string videoExt)
        {
            var pref = videoExt == "webm" ? "webm" : "m4a";
            return List(info, "formats").Where(f => Usable(f) && !HasVideo(f) && HasAudio(f))
                .OrderByDescending(LangScore).ThenByDescending(f => Str(f, "ext") == pref).ThenByDescending(Rank)
                .ThenByDescending(f => Num(f, "abr") > 0 ? Num(f, "abr") : Num(f, "tbr")).FirstOrDefault();
        }

        static bool IsH264(Dictionary<string, object> f) => Regex.IsMatch(Str(f, "vcodec") ?? "", @"^(avc|h264)", RegexOptions.IgnoreCase);

        // One entry per resolution, MP4 first: when the site has an MP4 of a resolution, only that one is
        // listed (H.264 before other codecs, as it plays everywhere; a direct file before an HLS/DASH copy).
        // Other containers show only for resolutions with no MP4. Plus the best audio-only stream per container.
        public static List<Dictionary<string, object>> Summarize(Dictionary<string, object> info)
        {
            var formats = List(info, "formats");
            if (formats.Count == 0) formats = new List<Dictionary<string, object>> { info };
            formats = formats.Where(Usable).ToList();
            var video = new Dictionary<string, Dictionary<string, object>>();
            var audio = new Dictionary<string, Dictionary<string, object>>();
            // Video: direct file, then H.264, then bitrate. (Video streams carry no language: YouTube marks them all -1.)
            bool BetterVideo(Dictionary<string, object> f, Dictionary<string, object> cur)
            {
                if (cur == null) return true;
                if (IsDirect(f) != IsDirect(cur)) return IsDirect(f);
                if (IsH264(f) != IsH264(cur)) return IsH264(f);
                return Num(f, "tbr") + Num(f, "fps") / 1000 > Num(cur, "tbr") + Num(cur, "fps") / 1000;
            }
            // Audio: the original language, then direct and not "drc", then bitrate.
            bool BetterAudio(Dictionary<string, object> f, Dictionary<string, object> cur)
            {
                if (cur == null) return true;
                if (LangScore(f) != LangScore(cur)) return LangScore(f) > LangScore(cur);
                if (Rank(f) != Rank(cur)) return Rank(f) > Rank(cur);
                return (Num(f, "abr") > 0 ? Num(f, "abr") : Num(f, "tbr")) > (Num(cur, "abr") > 0 ? Num(cur, "abr") : Num(cur, "tbr"));
            }
            foreach (var f in formats)
            {
                if (HasVideo(f))
                {
                    var key = $"{Num(f, "height")}|{Str(f, "ext")}";
                    video.TryGetValue(key, out var cur);
                    if (BetterVideo(f, cur)) video[key] = f;
                }
                else if (HasAudio(f))
                {
                    var key = Str(f, "ext") ?? "";
                    audio.TryGetValue(key, out var cur);
                    if (BetterAudio(f, cur)) audio[key] = f;
                }
            }
            // Per resolution: the MP4 alone if there is one; otherwise the other containers, an HLS/DASH
            // copy only if no direct file of that resolution exists.
            var picks = new List<Dictionary<string, object>>();
            foreach (var g in video.Values.GroupBy(f => Num(f, "height")))
            {
                var mp4 = g.FirstOrDefault(f => Str(f, "ext") == "mp4");
                if (mp4 != null) { picks.Add(mp4); continue; }
                bool direct = g.Any(IsDirect);
                picks.AddRange(g.Where(f => IsDirect(f) || !direct));
            }
            var output = new List<Dictionary<string, object>>();
            foreach (var f in picks.OrderByDescending(f => Num(f, "height")).ThenByDescending(f => Num(f, "tbr")).Take(10))
            {
                bool needsAudio = Str(f, "acodec") == "none";
                var a = needsAudio ? BestAudioFor(info, Str(f, "ext")) : null;
                var ext = Str(f, "ext") ?? "mp4";
                if (needsAudio && a != null && !(ext == "mp4" && Str(a, "ext") == "m4a") && !(ext == "webm" && Str(a, "ext") == "webm")) ext = "mkv";
                double h = Num(f, "height"), fps = Num(f, "fps");
                var vsize = EstSize(f, info);
                output.Add(new Dictionary<string, object>
                {
                    ["id"] = Str(f, "format_id"), ["type"] = "video",
                    ["label"] = h > 0 ? $"{h}p{(fps > 30 ? Math.Round(fps).ToString() : "")}" : Str(f, "format_note") ?? "Original",
                    ["ext"] = ext.ToUpperInvariant(), ["codec"] = CodecName(Str(f, "vcodec")),
                    ["size"] = vsize > 0 ? vsize + (a != null ? EstSize(a, info) : 0) : 0, ["needsAudio"] = needsAudio && a != null,
                });
            }
            bool directAudio = audio.Values.Any(IsDirect);
            foreach (var f in audio.Values.Where(f => IsDirect(f) || !directAudio)
                         .OrderByDescending(f => Num(f, "abr") > 0 ? Num(f, "abr") : Num(f, "tbr")).Take(4))
            {
                output.Add(new Dictionary<string, object>
                {
                    ["id"] = Str(f, "format_id"), ["type"] = "audio", ["label"] = "Audio", ["ext"] = (Str(f, "ext") ?? "audio").ToUpperInvariant(),
                    ["kbps"] = Math.Round(Num(f, "abr") > 0 ? Num(f, "abr") : Num(f, "tbr")), ["size"] = EstSize(f, info),
                });
            }
            return output;
        }

        // ---- subtitles ----

        // The subtitles a video has: the creator's own first, then automatic captions in the spoken language,
        // then YouTube's machine translations (translated: true; the menu folds those away). Each:
        // { lang (yt-dlp's key), name, auto, translated }.
        public static List<Dictionary<string, object>> SubtitleList(Dictionary<string, object> info)
        {
            var own = new List<Dictionary<string, object>>();
            var spoken = new List<Dictionary<string, object>>();
            var translated = new List<Dictionary<string, object>>();
            void From(string field, bool auto)
            {
                var all = Obj(Get(info, field));
                if (all == null) return;
                foreach (var kv in all)
                {
                    if (kv.Key == "live_chat" || kv.Key.Length == 0) continue;
                    var tracks = (kv.Value as System.Collections.IEnumerable)?.Cast<object>().Select(Obj).Where(t => t != null).ToList();
                    if (tracks == null || tracks.Count == 0) continue;
                    var name = tracks.Select(t => Str(t, "name")).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? kv.Key;
                    name = Regex.Replace(name, @"\s*\((Original|auto-generated)\)\s*$", "", RegexOptions.IgnoreCase).Trim();
                    // YouTube's translations are fetched with &tlang=xx; the spoken-language track isn't.
                    bool isTranslated = auto && tracks.All(t => (Str(t, "url") ?? "").Contains("tlang="));
                    var row = new Dictionary<string, object> { ["lang"] = kv.Key, ["name"] = name, ["auto"] = auto, ["translated"] = isTranslated };
                    (!auto ? own : isTranslated ? translated : spoken).Add(row);
                }
            }
            From("subtitles", false);
            From("automatic_captions", true);
            // "en" and "en-orig" are the same captions: one entry per language, the -orig one kept.
            spoken = spoken.GroupBy(r => (string)r["name"]).Select(g => g.OrderByDescending(r => ((string)r["lang"]).EndsWith("-orig")).First()).ToList();
            var names = new HashSet<string>(spoken.Select(r => (string)r["name"]));
            translated = translated.Where(r => !names.Contains((string)r["name"])).GroupBy(r => (string)r["name"]).Select(g => g.First()).OrderBy(r => (string)r["name"]).ToList();
            return own.OrderBy(r => (string)r["name"]).Concat(spoken.OrderBy(r => (string)r["name"])).Concat(translated).ToList();
        }

        // Saves one subtitle track as <title>.srt in folder (<title>.<lang>.srt if that name is taken, then
        // (2), (3)...), from the probe's saved info, so nothing is looked up again. SRT when the site has it;
        // WebVTT is turned into SRT here; anything else is kept as it came. Returns the file's path.
        public static async Task<string> SaveSubtitles(Probe p, string lang, bool auto, string folder, CancellationToken ct)
        {
            await Tools.EnsureYtDlp((t, f) => { }, ct);
            var common = await CommonArgs((t, f) => { }, ct);
            var work = Path.Combine(p.Dir, "subs-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(work);
            try
            {
                var args = common.Concat(new[]
                {
                    "--load-info-json", p.InfoFile, "--skip-download", auto ? "--write-auto-subs" : "--write-subs",
                    "--sub-langs", Regex.Escape(lang), "--sub-format", "srt/vtt/best", "-o", Path.Combine(work, "subs.%(ext)s"),
                }).ToList();
                if (File.Exists(p.CookieFile)) { args.Add("--cookies"); args.Add(p.CookieFile); }
                var r = await Run(Tools.YtDlp, args, ct);
                if (ct.IsCancellationRequested) throw new OperationCanceledException();
                var got = Directory.GetFiles(work).Where(f => !f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.EndsWith(".srt", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
                if (got == null) throw new Exception(r.Error.Length > 0 ? Friendly(r.Error) : "The site didn't give these subtitles");
                string ext = Path.GetExtension(got).ToLowerInvariant(), text = null;
                if (ext == ".vtt") { text = VttToSrt(File.ReadAllText(got)); ext = ".srt"; }
                Directory.CreateDirectory(folder);
                string name = SafeName(p.Title), dest = Path.Combine(folder, name + ext);
                if (File.Exists(dest)) dest = Path.Combine(folder, name + "." + SafeName(lang, 20) + ext);
                for (int i = 2; File.Exists(dest); i++) dest = Path.Combine(folder, name + "." + SafeName(lang, 20) + " (" + i + ")" + ext);
                if (text != null) File.WriteAllText(dest, text, new UTF8Encoding(false));
                else File.Copy(got, dest);
                return dest;
            }
            finally { TryDeleteDir(work); }
        }

        // WebVTT to SubRip: numbered cues, commas in the times, no header, styles, positions or tags.
        public static string VttToSrt(string vtt)
        {
            var blocks = Regex.Split((vtt ?? "").Replace("\r\n", "\n").Replace("\r", "\n"), @"\n\s*\n");
            var sb = new StringBuilder();
            int n = 0;
            string lastText = null;
            foreach (var block in blocks)
            {
                var lines = block.Split('\n').ToList();
                int at = lines.FindIndex(l => l.Contains("-->"));
                if (at < 0) continue;
                var m = Regex.Match(lines[at], @"((?:\d+:)?\d{1,2}:\d{2}[.,]\d{3})\s*-->\s*((?:\d+:)?\d{1,2}:\d{2}[.,]\d{3})");
                if (!m.Success) continue;
                var text = string.Join("\n", lines.Skip(at + 1).Select(l => System.Net.WebUtility.HtmlDecode(Regex.Replace(l, "<[^>]+>", "")).TrimEnd()).Where(l => l.Trim().Length > 0));
                if (text.Length == 0) continue;
                // YouTube's automatic captions repeat each line as the next one scrolls in: keep it once.
                if (text == lastText) continue;
                lastText = text;
                sb.Append(++n).Append('\n').Append(SrtTime(m.Groups[1].Value)).Append(" --> ").Append(SrtTime(m.Groups[2].Value)).Append('\n').Append(text).Append("\n\n");
            }
            return sb.ToString().Replace("\n", "\r\n");
        }

        static string SrtTime(string t)
        {
            t = t.Replace('.', ',');
            return t.Count(c => c == ':') == 1 ? "00:" + t.PadLeft(9, '0') : t.PadLeft(12, '0');
        }

        // ---- the probe cache ----

        public class Probe
        {
            public string Id, Dir, Title, Thumbnail;
            public MediaTarget Target;
            public DateTime At;
            public string InfoFile => Path.Combine(Dir, "info.json");
            public string CookieFile => Path.Combine(Dir, "cookies.txt");
        }

        static readonly Dictionary<string, Probe> probes = new Dictionary<string, Probe>();

        public static Probe FindProbe(string id)
        {
            lock (probes) return id != null && probes.TryGetValue(id, out var p) && File.Exists(p.InfoFile) ? p : null;
        }

        // Extracts once and remembers the result for 10 minutes, so picking a format starts at once.
        public static async Task<Dictionary<string, object>> ProbeAsync(List<MediaTarget> targets, string pageTitle, object cookies, CancellationToken ct)
        {
            Cleanup();
            if (targets.Count == 0) throw new Exception("No downloadable media found here. Play it for a few seconds, then try again.");
            await Tools.EnsureYtDlp((t, f) => { }, ct);
            var p = new Probe { Id = Guid.NewGuid().ToString("N").Substring(0, 16), At = DateTime.UtcNow };
            p.Dir = Path.Combine(WorkRoot, "probe-" + p.Id);
            Directory.CreateDirectory(p.Dir);
            WriteCookies(cookies, p.CookieFile);
            Extracted x;
            try { x = await Extract(targets, p.CookieFile, (t, f) => { }, ct); }
            catch (Exception) { TryDeleteDir(p.Dir); throw; }
            File.WriteAllText(p.InfoFile, x.InfoJson);
            p.Target = x.Target;
            p.Title = x.Target.Mode == "site" ? Str(x.Info, "title") : pageTitle ?? Str(x.Info, "title");
            p.Thumbnail = Str(x.Info, "thumbnail");
            lock (probes) probes[p.Id] = p;
            return new Dictionary<string, object>
            {
                ["probeId"] = p.Id, ["title"] = p.Title ?? "", ["thumbnail"] = p.Thumbnail ?? "", ["duration"] = Num(x.Info, "duration"),
                ["site"] = x.Target.Mode == "site" ? Str(x.Info, "extractor_key") ?? "" : "", ["formats"] = Summarize(x.Info), ["subtitles"] = SubtitleList(x.Info),
            };
        }

        static void Cleanup()
        {
            List<Probe> old;
            lock (probes)
            {
                old = probes.Values.Where(p => DateTime.UtcNow - p.At > TimeSpan.FromMinutes(10)).ToList();
                foreach (var p in old) probes.Remove(p.Id);
            }
            foreach (var p in old) TryDeleteDir(p.Dir);
        }

        public static void TryDeleteDir(string dir) { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception logEx) { Log.Error(logEx); } }

        // Netscape cookies.txt (what yt-dlp's --cookies reads) from the extension's cookie list.
        // Google/YouTube cookies never come here: the extension leaves them out.
        public static bool WriteCookies(object cookies, string file)
        {
            var lines = new List<string> { "# Netscape HTTP Cookie File" };
            foreach (var c in (cookies as System.Collections.IEnumerable)?.Cast<object>().Select(Obj).Where(x => x != null) ?? Enumerable.Empty<Dictionary<string, object>>())
            {
                string domain = Str(c, "domain"), path = Str(c, "path") ?? "/", name = Str(c, "name"), value = Str(c, "value") ?? "";
                if (string.IsNullOrEmpty(domain) || string.IsNullOrEmpty(name) || new[] { domain, path, name, value }.Any(v => v.IndexOfAny(new[] { '\t', '\r', '\n' }) >= 0)) continue;
                bool hostOnly = Bool(c, "hostOnly");
                domain = hostOnly ? domain.TrimStart('.') : domain.StartsWith(".") ? domain : "." + domain;
                long expiry = Bool(c, "session") ? 0 : (long)Num(c, "expirationDate");
                lines.Add(string.Join("\t", domain, hostOnly ? "FALSE" : "TRUE", path, Bool(c, "secure") ? "TRUE" : "FALSE", expiry.ToString(), name, value));
            }
            if (lines.Count == 1) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, string.Join("\n", lines) + "\n");
            return true;
        }

        // Windows-safe file name from a title.
        public static string SafeName(string title, int max = 150)
        {
            var t = Regex.Replace(title ?? "", "[\\\\/:*?\"<>|\\u0000-\\u001f]", " ");
            t = Regex.Replace(t, @"\s+", " ").Trim().Trim('.', ' ');
            if (t.Length > max) { t = t.Substring(0, max); var cut = t.LastIndexOf(' '); if (cut > max / 2) t = t.Substring(0, cut); }
            return t.Length == 0 ? "media" : t;
        }
    }
}
