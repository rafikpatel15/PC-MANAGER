using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PCManager.Downloads
{
    // One running download: a file (Downloader) or a video/audio item (MediaJob).
    public interface IJob
    {
        Task RunAsync(CancellationToken ct);
        long Done { get; }
        int ActiveConnections { get; }
        void Checkpoint();
    }

    // Downloads a video/audio item found on a page, in the same queue as files.
    //   1. info     - the media info: from the menu's probe, a cached copy (< 1 hour old), or a
    //                 fresh yt-dlp extraction over the item's targets.
    //   2. streams  - the picked format (plus the best audio when it is video-only) or a preset,
    //                 resolved by yt-dlp's own selection (no network).
    //   3. download - all streams at once: plain files with our multi-connection Downloader,
    //                 HLS/DASH with yt-dlp, 16 fragments at a time.
    //   4. finish   - ffmpeg merges video + audio without re-encoding; only MP3 converts.
    // Work happens in a hidden ".pcm-<id>" folder beside the destination, so the final move is a
    // rename. Pausing stops it; resuming starts the item again (its info is kept for an hour).
    public class MediaJob : IJob
    {
        const int Fragments = 16;
        static readonly Dictionary<string, (string select, string kind, string bitrate)> Presets = new Dictionary<string, (string, string, string)>
        {
            ["video-best"] = ("bv*+ba/b", "video", null),
            ["audio-original"] = ("ba/b", "audio", null),
            ["mp3-320"] = ("ba/b", "mp3", "320k"),
            ["mp3-192"] = ("ba/b", "mp3", "192k"),
            ["mp3-128"] = ("ba/b", "mp3", "128k"),
            // MP4: H.264 + AAC first (plays everywhere), else whatever exists, made MP4 in ToMp4().
            ["mp4-best"] = ("bv*+ba[ext=m4a]/bv*+ba/b", "mp4", null),
            ["mp4-1080"] = (Mp4Select(1080), "mp4", null),
            ["mp4-720"] = (Mp4Select(720), "mp4", null),
        };

        static string Mp4Select(int h)
        {
            var v = $"[height<=?{h}]";
            return $"bv*{v}[vcodec^=avc1]+ba[ext=m4a]/b{v}[vcodec^=avc1]/bv*{v}+ba[ext=m4a]/bv*{v}+ba/b{v}/bv*+ba/b";
        }

        class Stream
        {
            public long Done, Total;
            public double Speed;
            public Downloader Http;
        }

        readonly DownloadItem item;
        readonly int connections;
        readonly List<Stream> streams = new List<Stream>();
        CancellationToken ct;

        public MediaJob(DownloadItem item, int connections)
        {
            this.item = item;
            this.connections = connections;
        }

        public string WorkDir => Path.Combine(item.Folder, ".pcm-" + item.Id);

        public long Done { get { lock (streams) return streams.Sum(s => s.Http != null ? s.Http.Done : Interlocked.Read(ref s.Done)); } }
        public int ActiveConnections { get { lock (streams) return streams.Sum(s => s.Http != null ? s.Http.ActiveConnections : s.Speed > 0 ? Fragments : 0); } }
        public void Checkpoint() { }

        void Say(string stage, string text) { item.Stage = stage; item.StageText = text; }
        void Progress(string text, double frac) => Say("info", text);

        public async Task RunAsync(CancellationToken token)
        {
            ct = token;
            var spec = item.Media;
            item.Resumable = false;
            Directory.CreateDirectory(WorkDir);
            try { File.SetAttributes(WorkDir, FileAttributes.Directory | FileAttributes.Hidden); } catch (Exception logEx) { Log.Error(logEx); }

            // 1. info
            Say("info", "Finding the media…");
            await Tools.EnsureYtDlp(Progress, ct);
            var infoFile = Path.Combine(WorkDir, "info.json");
            var cookieFile = Path.Combine(WorkDir, "cookies.txt");
            var probe = Media.FindProbe(spec.ProbeId);
            if (probe != null)
            {
                File.Copy(probe.InfoFile, infoFile, true);
                if (File.Exists(probe.CookieFile)) File.Copy(probe.CookieFile, cookieFile, true);
                spec.Targets.RemoveAll(t => t.Url == probe.Target.Url && t.Mode == probe.Target.Mode);
                spec.Targets.Insert(0, probe.Target); // what worked goes first, for a later restart
            }
            Dictionary<string, object> info = null;
            MediaTarget target = spec.Targets.FirstOrDefault();
            if (File.Exists(infoFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(infoFile) < TimeSpan.FromHours(1))
                info = Media.Parse(File.ReadAllText(infoFile));
            if (info == null)
            {
                var x = await Media.Extract(spec.Targets, cookieFile, Progress, ct);
                File.WriteAllText(infoFile, x.InfoJson);
                info = x.Info;
                target = x.Target;
            }
            bool site = target?.Mode == "site";
            var title = site ? Media.Str(info, "title") ?? spec.Title : spec.Title ?? Media.Str(info, "title");
            spec.Title = title;
            if (string.IsNullOrEmpty(spec.Thumbnail)) spec.Thumbnail = Media.Str(info, "thumbnail");

            // 2. which streams
            Presets.TryGetValue(spec.Preset ?? "", out var preset);
            string selector;
            if (!string.IsNullOrEmpty(spec.FormatId))
            {
                var f = Media.List(info, "formats").FirstOrDefault(x => Media.Str(x, "format_id") == spec.FormatId);
                if (f == null && Media.Str(info, "format_id") != spec.FormatId) throw new Exception("That quality is no longer offered - open the menu again");
                var a = f != null && Media.Str(f, "acodec") == "none" && Media.HasVideo(f) ? Media.BestAudioFor(info, Media.Str(f, "ext")) : null;
                selector = a != null ? spec.FormatId + "+" + Media.Str(a, "format_id") : spec.FormatId;
            }
            else if (preset.select != null) selector = preset.select;
            else throw new Exception("Unknown format");
            var chosen = await Resolve(info, infoFile, selector);
            if (chosen.Count == 0) throw new Exception("No downloadable format found");
            if (chosen.Any(s => Media.Bool(s, "has_drm"))) throw new Exception("This media is DRM-protected and can't be downloaded.");

            // Name it now, so the list shows it while downloading.
            var baseName = Media.SafeName(title) + (site && Media.Str(info, "id") != null ? $" [{Media.Str(info, "id")}]" : "");
            item.FileName = baseName + "." + GuessExt(chosen, preset.kind);

            bool needFfmpeg = chosen.Count > 1 || preset.kind == "mp3" || preset.kind == "mp4" || chosen.Any(s => !Media.IsDirect(s)) || (preset.kind == "audio" && Media.HasVideo(chosen[0]));
            if (needFfmpeg) await Tools.EnsureFfmpeg((t, f) => Say("info", t), ct);

            // 3. all streams at once
            lock (streams) { streams.Clear(); streams.AddRange(chosen.Select(s => new Stream { Total = (long)Media.SizeOf(s) })); }
            UpdateSize();
            string what = chosen.Count > 1 ? "video and audio" : preset.kind == "mp3" || preset.kind == "audio" || !Media.HasVideo(chosen[0]) ? "audio" : "video";
            Say("download", "Downloading " + what);
            var common = await Media.CommonArgs(Progress, ct);
            var files = await Task.WhenAll(chosen.Select((s, i) => Fetch(s, i, infoFile, cookieFile, common)));
            ct.ThrowIfCancellationRequested();

            // 4. finish
            Say("convert", "Finishing");
            var output = await Finish(files.ToList(), chosen, preset.kind, preset.bitrate, baseName, info);

            Say("save", "Saving");
            var name = Http.UniqueName(item.Folder, baseName + Path.GetExtension(output));
            File.Move(output, Path.Combine(item.Folder, name));
            item.FileName = name;
            item.Size = new FileInfo(item.FilePath).Length;
            Media.TryDeleteDir(WorkDir);
        }

        static string GuessExt(List<Dictionary<string, object>> chosen, string kind)
        {
            if (kind == "mp3") return "mp3";
            if (kind == "mp4") return "mp4";
            if (chosen.Count > 1)
            {
                string v = Media.Str(chosen[0], "ext"), a = Media.Str(chosen[1], "ext");
                return v == "mp4" && Regex.IsMatch(a ?? "", "^(m4a|mp4|aac)$") ? "mp4" : v == "webm" && Regex.IsMatch(a ?? "", "^(webm|weba|opus)$") ? "webm" : "mkv";
            }
            var e = Media.Str(chosen[0], "ext") ?? "mp4";
            return e == "ts" ? "mp4" : e;
        }

        void UpdateSize()
        {
            long total;
            lock (streams) total = streams.All(s => s.Total > 0) ? streams.Sum(s => s.Total) : -1;
            if (total > 0) item.Size = total;
        }

        // yt-dlp's own format selection turns a selector into stream(s), without the network.
        async Task<List<Dictionary<string, object>>> Resolve(Dictionary<string, object> info, string infoFile, string selector)
        {
            if (Media.List(info, "formats").Count == 0) return new List<Dictionary<string, object>> { info };
            var common = await Media.CommonArgs(Progress, ct);
            var r = await Media.Run(Tools.YtDlp, common.Concat(new[] { "--load-info-json", infoFile, "-f", selector, "-J", "--simulate" }), ct);
            ct.ThrowIfCancellationRequested();
            var sel = Media.Parse(r.Stdout) ?? throw new Exception(Media.Friendly(r.Error.Length > 0 ? r.Error : "Could not choose a format"));
            var req = Media.List(sel, "requested_formats");
            return req.Count > 0 ? req : new List<Dictionary<string, object>> { sel };
        }

        async Task<string> Fetch(Dictionary<string, object> s, int i, string infoFile, string cookieFile, List<string> common)
        {
            var ext = Regex.IsMatch(Media.Str(s, "ext") ?? "", @"^\w{2,5}$") ? Media.Str(s, "ext") : "bin";
            var file = Path.Combine(WorkDir, $"stream{i}.{ext}");
            Stream st;
            lock (streams) st = streams[i];
            var url = Media.Str(s, "url");
            if (Media.IsDirect(s) && url != null)
            {
                // A plain file: our multi-connection downloader, with the headers yt-dlp would send.
                var headers = (Media.Obj(Media.Get(s, "http_headers")) ?? new Dictionary<string, object>())
                    .ToDictionary(kv => kv.Key, kv => Convert.ToString(kv.Value));
                headers.TryGetValue("User-Agent", out var ua);
                var part = new DownloadItem
                {
                    Url = url, FileName = Path.GetFileName(file), Folder = WorkDir, UserAgent = ua,
                    Cookies = CookieHeader(Media.Str(s, "cookies")), ExtraHeaders = headers,
                };
                var dl = new Downloader(part, connections);
                lock (streams) st.Http = dl;
                var watch = new Timer(_ => { if (part.Size > 0) { st.Total = part.Size; UpdateSize(); } }, null, 300, 500);
                try
                {
                    await dl.RunAsync(ct);
                    return part.FilePath;
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    // A server our downloader couldn't handle: yt-dlp below.
                    lock (streams) { st.Http = null; st.Done = 0; }
                }
                finally { watch.Dispose(); }
            }

            // HLS/DASH (or a stubborn server): yt-dlp, 16 fragments at once.
            string printed = null;
            var args = common.Concat(new[]
            {
                "--load-info-json", infoFile, "-f", Media.Str(s, "format_id"), "--newline", "--no-quiet",
                "--concurrent-fragments", Fragments.ToString(), "--no-mtime", "--no-part", "-o", Path.Combine(WorkDir, $"stream{i}.%(ext)s"),
                "--progress-template", "download:[dl] %(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s",
                "--print", "after_move:[file] %(filepath)s",
            }).Concat(File.Exists(cookieFile) ? new[] { "--cookies", cookieFile } : new string[0])
              .Concat(SpeedLimit.BytesPerSecond > 0 ? new[] { "--limit-rate", SpeedLimit.BytesPerSecond.ToString() } : new string[0]);
            var r = await Media.Run(Tools.YtDlp, args, ct, l =>
            {
                var m = Regex.Match(l, @"^\[dl\] ([\d.]+|NA)\|([\d.]+|NA|None)\|([\d.]+|NA|None)\|([\d.]+|NA|None)");
                if (m.Success)
                {
                    double D(int g) => double.TryParse(m.Groups[g].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
                    Interlocked.Exchange(ref st.Done, (long)D(1));
                    var total = D(2) > 0 ? D(2) : D(3);
                    if (total > 0) { st.Total = (long)total; UpdateSize(); }
                    st.Speed = D(4);
                }
                else if (l.StartsWith("[file] ")) printed = l.Substring(7);
            }, keepStdout: false);
            ct.ThrowIfCancellationRequested();
            st.Speed = 0;
            if (r.Code != 0) throw new Exception(Media.Friendly(r.Error.Length > 0 ? r.Error : $"yt-dlp exited with code {r.Code}"));
            if (printed != null && File.Exists(printed)) return printed;
            var found = Directory.GetFiles(WorkDir, $"stream{i}.*").FirstOrDefault(f => !f.EndsWith(".pcmpart") && !f.EndsWith(".part"));
            return found ?? throw new Exception("yt-dlp finished without saving a file");
        }

        // The Cookie header from the cookies field yt-dlp attaches to a format.
        static string CookieHeader(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            var skip = new Regex("^(domain|path|expires|max-age|secure|httponly|samesite|comment|version|discard)$", RegexOptions.IgnoreCase);
            return string.Join("; ", raw.Split(';').Select(p => p.Trim()).Where(p => p.Contains("="))
                .Select(p => p.Split(new[] { '=' }, 2)).Where(kv => !skip.IsMatch(kv[0].Trim())).Select(kv => kv[0].Trim() + "=" + kv[1]));
        }

        async Task Ffmpeg(params string[] args)
        {
            var r = await Media.Run(Tools.Ffmpeg, new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(args), ct, keepStdout: false);
            ct.ThrowIfCancellationRequested();
            if (r.Code != 0) throw new Exception("ffmpeg failed: " + r.Error);
        }

        static readonly Dictionary<string, string> AudioExt = new Dictionary<string, string> { ["aac"] = "m4a", ["mp4a"] = "m4a", ["mp3"] = "mp3", ["opus"] = "opus", ["vorbis"] = "ogg", ["flac"] = "flac" };

        async Task<string> Finish(List<string> files, List<Dictionary<string, object>> chosen, string kind, string bitrate, string baseName, Dictionary<string, object> info)
        {
            // Short names while working: a long title inside a playlist folder can pass Windows'
            // 260-character path limit. The file gets its real name when it is saved.
            string Final(string ext) => Path.Combine(WorkDir, "out." + ext);
            var meta = new List<string> { "-metadata", "title=" + (Media.Str(info, "title") ?? item.Media.Title) };
            var artist = Media.Str(info, "artist") ?? Media.Str(info, "uploader");
            if (artist != null) { meta.Add("-metadata"); meta.Add("artist=" + artist); }

            if (kind == "mp3")
            {
                Say("convert", "Converting to MP3");
                var mp3 = Final("mp3");
                var cover = await FetchCover(info);
                var tail = new List<string> { "-c:a", "libmp3lame", "-b:a", bitrate, "-id3v2_version", "3" };
                tail.AddRange(meta);
                tail.Add(mp3);
                try
                {
                    if (cover == null) throw new Exception("no cover");
                    await Ffmpeg(new[] { "-i", files[0], "-i", cover, "-map", "0:a:0", "-map", "1:v:0", "-c:v", "mjpeg", "-disposition:v", "attached_pic" }.Concat(tail).ToArray());
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    await Ffmpeg(new[] { "-i", files[0], "-map", "0:a:0" }.Concat(tail).ToArray());
                }
                return mp3;
            }

            if (kind == "mp4") return await ToMp4(files, chosen, Final("mp4"), meta);

            if (files.Count > 1)
            {
                // Separate video + audio: merge without re-encoding.
                Say("convert", "Merging video and audio");
                var ext = GuessExt(chosen, kind);
                var output = Final(ext);
                var args = new List<string> { "-i", files[0], "-i", files[1], "-map", "0:v:0", "-map", "1:a:0", "-c", "copy" };
                args.AddRange(meta);
                if (ext == "mp4") { args.Add("-movflags"); args.Add("+faststart"); }
                args.Add(output);
                await Ffmpeg(args.ToArray());
                return output;
            }

            var s = chosen[0];
            if (kind == "audio" && Media.HasVideo(s))
            {
                // "Best audio" but the site only has combined streams: copy the audio track out.
                Say("convert", "Extracting audio");
                var codec = (Media.Str(s, "acodec") ?? "").Split('.')[0].ToLowerInvariant();
                var output = Final(AudioExt.TryGetValue(codec, out var e) ? e : "mka");
                await Ffmpeg("-i", files[0], "-vn", "-map", "0:a:0", "-c:a", "copy", output);
                return output;
            }

            // Exactly what the site served. MPEG-TS from HLS goes into MP4 (same streams, no re-encode).
            var fileExt = Path.GetExtension(files[0]).TrimStart('.');
            if (fileExt == "ts" && Media.HasVideo(s))
            {
                try
                {
                    var mp4 = Final("mp4");
                    await Ffmpeg("-i", files[0], "-map", "0", "-c", "copy", "-movflags", "+faststart", mp4);
                    return mp4;
                }
                catch (Exception) when (!ct.IsCancellationRequested) { }
            }
            var plain = Final(fileExt.Length > 0 ? fileExt : "mp4");
            if (!string.Equals(plain, files[0], StringComparison.OrdinalIgnoreCase)) File.Move(files[0], plain);
            return plain;
        }

        // MP4 output: copy what MP4 can hold, re-encode only the rest (audio -> AAC, video -> H.264).
        async Task<string> ToMp4(List<string> files, List<Dictionary<string, object>> chosen, string output, List<string> meta)
        {
            var v = chosen.FirstOrDefault(Media.HasVideo) ?? chosen[0];
            var a = chosen.FirstOrDefault(x => (Media.Str(x, "acodec") ?? "") != "none");
            int vi = chosen.IndexOf(v), ai = a != null ? chosen.IndexOf(a) : -1;
            var inputs = files.SelectMany(f => new[] { "-i", f }).ToList();
            var maps = new List<string> { "-map", vi + ":v:0" };
            if (ai >= 0) maps.AddRange(new[] { "-map", ai + ":a:0?" });
            bool copyV = Regex.IsMatch(Media.Str(v, "vcodec") ?? "", "^(avc|h264|hev|hvc|h265|vp0?9|av01)", RegexOptions.IgnoreCase);
            bool copyA = Regex.IsMatch(a != null ? Media.Str(a, "acodec") ?? "" : "", "^(mp4a|aac|mp3)", RegexOptions.IgnoreCase);
            var venc = new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p" };
            var aenc = new[] { "-c:a", "aac", "-b:a", "192k" };
            var tail = meta.Concat(new[] { "-movflags", "+faststart", "-y", output }).ToList();
            string[] Args(bool cv, bool ca) => inputs.Concat(maps).Concat(cv ? new[] { "-c:v", "copy" } : venc).Concat(ca ? new[] { "-c:a", "copy" } : aenc).Concat(tail).ToArray();
            Say("convert", copyV && copyA ? "Saving as MP4" : copyV ? "Converting audio for MP4" : "Converting to MP4");
            try
            {
                await Ffmpeg(Args(copyV, copyA));
            }
            catch (Exception) when (!ct.IsCancellationRequested && copyV)
            {
                // Unusual stream the container refused: full re-encode as a last resort.
                Say("convert", "Converting to MP4");
                await Ffmpeg(Args(false, false));
            }
            return output;
        }

        async Task<string> FetchCover(Dictionary<string, object> info)
        {
            var url = Media.Str(info, "thumbnail");
            if (url == null || !url.StartsWith("http")) return null;
            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(8000);
                    var bytes = await Http.Client.GetByteArrayAsync(url);
                    var file = Path.Combine(WorkDir, "cover.img");
                    File.WriteAllBytes(file, bytes);
                    return file;
                }
            }
            catch (Exception) { return null; }
        }
    }
}
