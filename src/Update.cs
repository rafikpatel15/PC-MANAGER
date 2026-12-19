// PC Manager - updates from the public GitHub repo's Releases. No sign-in is needed.
// Settings > About > Check for updates asks, and the app also looks quietly every few hours (the
// switch in Settings > About turns that off). Publish a release: tag vX.Y.Z with
// dist\PCManager-Setup-X.Y.Z.exe. A setup is only installed when its SHA-256 matches the one GitHub
// lists for it (the asset's "digest"), or a PCManager-Setup-X.Y.Z.exe.sha256 file beside it.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace PCManager
{
    static class Updater
    {
        public const string Repo = "rafikpatel15/PC-MANAGER";
        const string Api = "https://api.github.com/repos/" + Repo;

        public sealed class Release { public string Version, Date, Notes, Setup, Portable, Sha256, ShaFile; }

        // The newest release. Blocks, so callers run it off the UI thread; throws when offline or when
        // the repo has no release with a setup yet.
        public static Release Latest()
        {
            Dictionary<string, object> d;
            try { d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(Get(Api + "/releases/latest", "application/vnd.github+json")); }
            catch (WebException ex) when (ex.Response is HttpWebResponse && ((HttpWebResponse)ex.Response).StatusCode == HttpStatusCode.NotFound)
            {
                throw new InvalidDataException("No release has been published yet.");
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse && ((HttpWebResponse)ex.Response).StatusCode == HttpStatusCode.Forbidden)
            {
                throw new InvalidDataException("GitHub is limiting update checks from this network right now. Try again later.");
            }
            var r = new Release { Version = Str(d, "tag_name").TrimStart('v', 'V'), Notes = Str(d, "body").Trim(), Setup = "", Portable = "", Sha256 = "", ShaFile = "" };
            DateTime when;
            r.Date = DateTime.TryParse(Str(d, "published_at"), out when) ? when.ToLocalTime().ToString("MMM d, yyyy") : "";
            var assets = d.ContainsKey("assets") ? d["assets"] as object[] : null;
            var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in assets ?? new object[0])
            {
                var a = o as Dictionary<string, object>;
                if (a == null) continue;
                string name = Str(a, "name"), url = Str(a, "browser_download_url");
                if (!IsGitHub(url)) continue;
                all[name] = url;
                if (name.StartsWith("PCManager-Setup-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    r.Setup = url;
                    string digest = Str(a, "digest");
                    if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) r.Sha256 = digest.Substring(7).ToLowerInvariant();
                    string sha;
                    if (all.TryGetValue(name + ".sha256", out sha)) r.ShaFile = sha;
                }
                else if (name.StartsWith("PCManager-Portable-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) r.Portable = url;
            }
            if (r.Setup.Length > 0 && r.Sha256.Length == 0 && r.ShaFile.Length == 0)
            {
                string sha;
                if (all.TryGetValue(Path.GetFileName(new Uri(r.Setup).AbsolutePath) + ".sha256", out sha)) r.ShaFile = sha;
            }
            Version v;
            if (!System.Version.TryParse(r.Version, out v)) throw new FormatException("The newest release (" + r.Version + ") has no version number as its tag.");
            if (r.Setup.Length == 0) throw new InvalidDataException("The newest release (" + r.Version + ") has no setup attached.");
            return r;
        }

        static bool IsGitHub(string url)
        {
            Uri u;
            return Uri.TryCreate(url, UriKind.Absolute, out u) && u.Scheme == Uri.UriSchemeHttps &&
                   (u.Host == "github.com" || u.Host.EndsWith(".githubusercontent.com"));
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }

        public static bool IsNewer(Release r)
        {
            Version v, mine;
            return System.Version.TryParse(r.Version, out v) && System.Version.TryParse(AppInfo.Version, out mine) && v > mine;
        }

        static HttpWebRequest Request(string url, string accept)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = req.ReadWriteTimeout = 30000;
            req.UserAgent = "PCManager/" + AppInfo.Version;
            req.Accept = accept;
            return req;
        }

        static string Get(string url, string accept)
        {
            using (var resp = Request(url, accept).GetResponse())
            using (var reader = new StreamReader(resp.GetResponseStream()))
                return reader.ReadToEnd();
        }

        // Downloads the setup into a new folder in %TEMP% and checks its SHA-256; progress gets 0..100.
        // Blocks; throws on failure. A setup with no published checksum is never installed.
        public static string Download(Release r, Action<int> progress)
        {
            string expected = r.Sha256;
            if (expected.Length == 0 && r.ShaFile.Length > 0)
            {
                var line = Get(r.ShaFile, "text/plain").Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (line.Length > 0 && line[0].Length == 64) expected = line[0].ToLowerInvariant();
            }
            if (expected.Length == 0) throw new InvalidDataException("This release has no published checksum, so it can't be checked and was not downloaded.");

            string dir = Path.Combine(Path.GetTempPath(), "PCManager-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "PCManager-Setup-" + r.Version + ".exe");
            using (var resp = Request(r.Setup, "application/octet-stream").GetResponse())
            using (var from = resp.GetResponseStream())
            using (var file = File.Create(path))
            {
                long total = resp.ContentLength, done = 0;
                var buf = new byte[81920];
                int n, last = -1;
                while ((n = from.Read(buf, 0, buf.Length)) > 0)
                {
                    file.Write(buf, 0, n);
                    done += n;
                    int pct = total > 0 ? (int)(done * 100 / total) : 0;
                    if (pct != last) { last = pct; progress(pct); }
                }
            }
            string hash;
            using (var sha = SHA256.Create())
            using (var f = File.OpenRead(path))
                hash = BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
            if (hash != expected)
            {
                try { Directory.Delete(dir, true); } catch (IOException logEx) { Log.Error(logEx); }
                throw new InvalidDataException("The download was damaged (its checksum doesn't match). Try again.");
            }
            return path;
        }

        // Runs the setup silently a moment after this copy exits (the setup won't run while the widget
        // does); /relaunch=1 makes it start the widget again when it's done. The caller exits right after.
        public static void Install(string setup)
        {
            string args = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /relaunch=1";
            Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & start \"\" \"" + setup + "\" " + args)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
    }
}
