// PC Manager - updates from the project's own site (the GitHub repo is private). release.ps1
// publishes latest.json and the newest installer there; Settings > Update checks it when asked.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace PCManager
{
    // latest.json: { "version", "date", "notes", "setup", "portable", "sha256" } (sha256 of the setup).
    // Nothing is checked in the background: only the Update tab's button asks.
    static class Updater
    {
        public const string Site = "https://pc-manager-update.invalid/";

        public sealed class Release { public string Version, Date, Notes, Setup, Portable, Sha256; }

        // The newest release. Blocks, so callers run it off the UI thread; throws when offline or malformed.
        public static Release Latest()
        {
            var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(
                WeatherService.Get(Site + "latest.json?t=" + DateTime.UtcNow.Ticks, 15000));
            var r = new Release { Version = Str(d, "version"), Date = Str(d, "date"), Notes = Str(d, "notes"),
                                  Setup = Url(Str(d, "setup")), Portable = Url(Str(d, "portable")), Sha256 = Str(d, "sha256").ToLowerInvariant() };
            Version v;
            if (!System.Version.TryParse(r.Version, out v) || r.Setup.Length == 0) throw new FormatException("latest.json");
            return r;
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }

        static string Url(string s) { return s.Length == 0 || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? s : Site + s.TrimStart('/'); }

        public static bool IsNewer(Release r)
        {
            Version v, mine;
            return System.Version.TryParse(r.Version, out v) && System.Version.TryParse(AppInfo.Version, out mine) && v > mine;
        }

        // Downloads the setup to %TEMP% and checks its SHA-256; progress gets 0..100. Blocks; throws on failure.
        public static string Download(Release r, Action<int> progress)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string path = Path.Combine(Path.GetTempPath(), "PCManager-Setup-" + r.Version + ".exe");
            var req = (HttpWebRequest)WebRequest.Create(r.Setup);
            req.Timeout = req.ReadWriteTimeout = 30000;
            req.UserAgent = "PCManager/" + AppInfo.Version;
            using (var resp = req.GetResponse())
            using (var from = resp.GetResponseStream())
            using (var to = File.Create(path))
            {
                long total = resp.ContentLength, done = 0;
                var buf = new byte[81920];
                int n, last = -1;
                while ((n = from.Read(buf, 0, buf.Length)) > 0)
                {
                    to.Write(buf, 0, n);
                    done += n;
                    int pct = total > 0 ? (int)(done * 100 / total) : 0;
                    if (pct != last) { last = pct; progress(pct); }
                }
            }
            string hash;
            using (var sha = SHA256.Create())
            using (var f = File.OpenRead(path))
                hash = BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
            if (r.Sha256.Length > 0 && hash != r.Sha256)
            {
                try { File.Delete(path); } catch (IOException) { }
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
