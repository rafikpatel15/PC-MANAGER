using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PCManager.Downloads
{
    public class HttpStatusError : Exception
    {
        public readonly int Status;
        public HttpStatusError(int status, string message = null) : base(message ?? Describe(status)) { Status = status; }

        static string Describe(int s) =>
            s == 403 ? "Access denied (403)" : s == 404 ? "Not found (404)" : s == 410 ? "Gone (410)" :
            s == 401 ? "Sign-in needed (401)" : s == 429 ? "Too many requests (429)" : s == 416 ? "Bad range (416)" :
            "HTTP error " + s;
    }

    public class ProbeResult
    {
        public long Size = -1;
        public bool Resumable;
        public string FileName;
        public string ContentType;
    }

    // The one HttpClient every connection shares, plus the helpers that read file names and sizes
    // off replies.
    public static class Http
    {
        public const string DefaultUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36";

        public static readonly HttpClient Client;

        static Http()
        {
            // .NET Framework allows only 2 connections per server by default: far too few here.
            ServicePointManager.DefaultConnectionLimit = 512;
            ServicePointManager.Expect100Continue = false;
            // Servers close idle connections after a few seconds (Node and nginx: 5 s); reusing
            // one they've closed fails the request. Let ours go after 2 s idle instead.
            ServicePointManager.MaxServicePointIdleTime = 2000;
            // TLS versions are left to Windows (SystemDefault): forcing TLS 1.3 on .NET Framework
            // makes some servers drop the connection.
            var handler = new WebRequestHandler
            {
                // .NET Framework pipelines by default: a new request may queue on a connection
                // still finishing an earlier reply (one a split cut short), so a download's extra
                // connections would wait in line instead of running side by side.
                AllowPipelining = false,
                AllowAutoRedirect = false, // followed by Send(), which drops the cookies when the host changes
                UseCookies = false, // the browser's cookies go in as a plain header
                AutomaticDecompression = DecompressionMethods.None,
            };
            Client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        }

        public static HttpRequestMessage Request(DownloadItem item, long from, long to)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, item.Url);
            req.Headers.TryAddWithoutValidation("User-Agent", string.IsNullOrEmpty(item.UserAgent) ? DefaultUserAgent : item.UserAgent);
            req.Headers.TryAddWithoutValidation("Accept", "*/*");
            if (!string.IsNullOrEmpty(item.PageUrl)) req.Headers.TryAddWithoutValidation("Referer", item.PageUrl);
            if (!string.IsNullOrEmpty(item.Cookies)) req.Headers.TryAddWithoutValidation("Cookie", item.Cookies);
            if (item.ExtraHeaders != null)
                foreach (var h in item.ExtraHeaders)
                    if (!string.Equals(h.Key, "User-Agent", StringComparison.OrdinalIgnoreCase) && !string.Equals(h.Key, "Range", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(h.Key, "Accept-Encoding", StringComparison.OrdinalIgnoreCase))
                    {
                        req.Headers.Remove(h.Key);
                        req.Headers.TryAddWithoutValidation(h.Key, h.Value);
                    }
            if (from >= 0) req.Headers.Range = new RangeHeaderValue(from, to >= 0 ? to : (long?)null);
            return req;
        }

        // Sends the request and follows redirects itself (up to 20). When a redirect leaves the host the
        // request was made to, the Cookie and Authorization headers are dropped, so the browser's cookies
        // never reach another site; a redirect from https to http is refused.
        public static async Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct)
        {
            var first = req.RequestUri;
            for (int hops = 0; ; hops++)
            {
                var res = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                int code = (int)res.StatusCode;
                var loc = res.Headers.Location;
                if (loc == null || (code != 301 && code != 302 && code != 303 && code != 307 && code != 308)) return res;
                var target = loc.IsAbsoluteUri ? loc : new Uri(req.RequestUri, loc);
                res.Dispose();
                if (hops >= 20) throw new HttpStatusError(310, "Too many redirects");
                if (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps) throw new HttpStatusError(310, "Redirected to an unsupported address");
                if (req.RequestUri.Scheme == Uri.UriSchemeHttps && target.Scheme == Uri.UriSchemeHttp) throw new HttpStatusError(310, "Refused a redirect from https to http");
                var next = new HttpRequestMessage(HttpMethod.Get, target);
                bool sameSite = string.Equals(target.Host, first.Host, StringComparison.OrdinalIgnoreCase);
                foreach (var h in req.Headers)
                {
                    if (!sameSite && (string.Equals(h.Key, "Cookie", StringComparison.OrdinalIgnoreCase) || string.Equals(h.Key, "Authorization", StringComparison.OrdinalIgnoreCase))) continue;
                    next.Headers.TryAddWithoutValidation(h.Key, h.Value);
                }
                req.Dispose();
                req = next;
            }
        }

        // Asks for the first byte only: tells us the size, whether ranges work, and the file name.
        public static async Task<ProbeResult> Probe(DownloadItem item, CancellationToken ct)
        {
            using (var req = Request(item, 0, 0))
            using (var res = await Send(req, ct).ConfigureAwait(false))
            {
                int code = (int)res.StatusCode;
                var r = new ProbeResult { ContentType = res.Content.Headers.ContentType?.MediaType };
                if (code == 206)
                {
                    r.Size = TotalFromContentRange(res) ?? -1;
                    r.Resumable = r.Size > 0;
                }
                else if (code == 200) r.Size = res.Content.Headers.ContentLength ?? -1;
                else throw new HttpStatusError(code);
                r.FileName = NameFromReply(res, r.ContentType);
                return r;
            }
        }

        public static long? TotalFromContentRange(HttpResponseMessage res)
        {
            var cr = res.Content.Headers.ContentRange;
            return cr != null && cr.HasLength ? cr.Length : (long?)null;
        }

        public static long? StartFromContentRange(HttpResponseMessage res)
        {
            var cr = res.Content.Headers.ContentRange;
            return cr != null && cr.HasRange ? cr.From : null;
        }

        public static string NameFromReply(HttpResponseMessage res, string mime)
        {
            string name = null;
            if (res.Content.Headers.TryGetValues("Content-Disposition", out var cds)) name = NameFromDisposition(cds.FirstOrDefault());
            if (string.IsNullOrEmpty(name)) name = NameFromUrl(res.RequestMessage?.RequestUri);
            name = Sanitize(name);
            if (string.IsNullOrEmpty(name)) name = "download";
            if (!Path.HasExtension(name))
            {
                var ext = ExtForMime(mime);
                if (ext != null) name += ext;
            }
            return name;
        }

        public static string NameFromDisposition(string cd)
        {
            if (string.IsNullOrEmpty(cd)) return null;
            var star = Regex.Match(cd, @"filename\*\s*=\s*([^']*)'[^']*'([^;]+)", RegexOptions.IgnoreCase);
            if (star.Success)
            {
                try { return Uri.UnescapeDataString(star.Groups[2].Value.Trim().Trim('"')); } catch (Exception logEx) { Log.Error(logEx); }
            }
            var plain = Regex.Match(cd, "filename\\s*=\\s*(?:\"([^\"]*)\"|([^;]+))", RegexOptions.IgnoreCase);
            if (!plain.Success) return null;
            var v = (plain.Groups[1].Success ? plain.Groups[1].Value : plain.Groups[2].Value).Trim();
            // Some servers send raw UTF-8 bytes read as Latin-1.
            try
            {
                var bytes = System.Text.Encoding.GetEncoding("ISO-8859-1").GetBytes(v);
                var utf = new System.Text.UTF8Encoding(false, true).GetString(bytes);
                if (utf != v) v = utf;
            }
            catch (Exception logEx) { Log.Error(logEx); }
            return v;
        }

        public static string NameFromUrl(Uri uri)
        {
            if (uri == null) return null;
            var seg = uri.AbsolutePath.Split('/').LastOrDefault(s => s.Length > 0);
            if (seg == null) return uri.Host;
            try { return Uri.UnescapeDataString(seg); } catch (Exception) { return seg; }
        }

        public static string Sanitize(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            name = Path.GetFileName(name.Replace('/', '\\').TrimEnd('\\'));
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().TrimEnd('.', ' ');
            // CON, NUL, COM1... can't be file names on Windows, with or without an extension.
            if (Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\..*)?$", RegexOptions.IgnoreCase)) name = "_" + name;
            if (name.Length > 180)
            {
                var ext = Path.GetExtension(name);
                name = name.Substring(0, 180 - ext.Length) + ext;
            }
            return name.Length == 0 ? null : name;
        }

        static string ExtForMime(string mime)
        {
            switch (mime)
            {
                case "application/pdf": return ".pdf";
                case "application/zip": return ".zip";
                case "video/mp4": return ".mp4";
                case "video/webm": return ".webm";
                case "audio/mpeg": return ".mp3";
                case "audio/mp4": return ".m4a";
                case "image/jpeg": return ".jpg";
                case "image/png": return ".png";
                case "image/gif": return ".gif";
                case "image/webp": return ".webp";
                case "text/plain": return ".txt";
                case "application/x-msdownload": return ".exe";
                default: return null;
            }
        }

        // "name.ext", or "name (2).ext" and so on when that file (or its unfinished .pcmpart) exists.
        public static string UniqueName(string folder, string name, Func<string, bool> takenByList = null)
        {
            string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
            for (int i = 1; ; i++)
            {
                var candidate = i == 1 ? name : $"{stem} ({i}){ext}";
                var path = Path.Combine(folder, candidate);
                if (!File.Exists(path) && !File.Exists(path + ".pcmpart") && !(takenByList?.Invoke(path) ?? false)) return candidate;
            }
        }
    }
}
