// PC Manager - updates from the GitHub repo's Releases. The repo is private, so this PC's GitHub
// sign-in is used to read it: the GitHub CLI's (gh auth login), or else the one Git keeps for
// github.com (Git Credential Manager). Settings > About > Check for updates asks; nothing is
// checked in the background. Publish a release: tag vX.Y.Z with dist\PCManager-Setup-X.Y.Z.exe.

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

        public sealed class Release { public string Version, Date, Notes, Setup, Portable, Sha256; }

        // Why there is nothing to check (no sign-in on this PC), for the About tab to show.
        public sealed class NoSignIn : Exception
        {
            public NoSignIn() : base("Sign in to GitHub on this PC to get updates: install the GitHub CLI and run \"gh auth login\".") { }
        }

        // The newest release. Blocks, so callers run it off the UI thread; throws when offline,
        // signed out, or when the repo has no release with a setup yet.
        public static Release Latest()
        {
            string token = Token();
            if (token == null) throw new NoSignIn();
            Dictionary<string, object> d;
            try { d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(Get(Api + "/releases/latest", token, "application/vnd.github+json")); }
            catch (WebException ex) when (ex.Response is HttpWebResponse && ((HttpWebResponse)ex.Response).StatusCode == HttpStatusCode.NotFound)
            {
                throw new InvalidDataException("No release has been published yet.");
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse && ((HttpWebResponse)ex.Response).StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new NoSignIn();
            }
            var r = new Release { Version = Str(d, "tag_name").TrimStart('v', 'V'), Notes = Str(d, "body").Trim(), Setup = "", Portable = "", Sha256 = "" };
            DateTime when;
            if (DateTime.TryParse(Str(d, "published_at"), out when)) r.Date = when.ToLocalTime().ToString("MMM d, yyyy");
            else r.Date = "";
            var assets = d.ContainsKey("assets") ? d["assets"] as object[] : null;
            foreach (var o in assets ?? new object[0])
            {
                var a = o as Dictionary<string, object>;
                if (a == null) continue;
                string name = Str(a, "name"), url = Str(a, "url"); // the API address: works for private repos
                if (name.StartsWith("PCManager-Setup-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    r.Setup = url;
                    string digest = Str(a, "digest");
                    if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) r.Sha256 = digest.Substring(7).ToLowerInvariant();
                }
                else if (name.StartsWith("PCManager-Portable-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) r.Portable = url;
            }
            Version v;
            if (!System.Version.TryParse(r.Version, out v)) throw new FormatException("The newest release (" + r.Version + ") has no version number as its tag.");
            if (r.Setup.Length == 0) throw new InvalidDataException("The newest release (" + r.Version + ") has no setup attached.");
            return r;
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

        static HttpWebRequest Request(string url, string token, string accept)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = req.ReadWriteTimeout = 30000;
            req.UserAgent = "PCManager/" + AppInfo.Version;
            req.Accept = accept;
            if (token != null) req.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
            return req;
        }

        static string Get(string url, string token, string accept)
        {
            using (var resp = Request(url, token, accept).GetResponse())
            using (var reader = new StreamReader(resp.GetResponseStream()))
                return reader.ReadToEnd();
        }

        // Downloads the setup to %TEMP% and checks its SHA-256; progress gets 0..100. Blocks; throws on failure.
        // GitHub answers the asset's API address with a redirect to a signed download link, which must
        // be fetched without the sign-in (it carries its own).
        public static string Download(Release r, Action<int> progress)
        {
            string token = Token();
            if (token == null) throw new NoSignIn();
            var first = Request(r.Setup, token, "application/octet-stream");
            first.AllowAutoRedirect = false;
            string path = Path.Combine(Path.GetTempPath(), "PCManager-Setup-" + r.Version + ".exe");
            WebResponse resp = first.GetResponse();
            try
            {
                var http = (HttpWebResponse)resp;
                if ((int)http.StatusCode >= 300 && (int)http.StatusCode < 400)
                {
                    string to = http.Headers[HttpResponseHeader.Location];
                    resp.Dispose();
                    resp = Request(to, null, "application/octet-stream").GetResponse();
                }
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
            }
            finally { resp.Dispose(); }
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

        // ---- this PC's GitHub sign-in ----
        // The GitHub CLI's token first, then Git's saved github.com credential. Never asks: if neither
        // is there, null. Kept only in memory, only for api.github.com.
        static string Token()
        {
            string t = Run(GhPath(), "auth token --hostname github.com", null);
            if (IsToken(t)) return t;
            string cred = Run("git", "credential fill", "protocol=https\nhost=github.com\n\n");
            if (cred != null)
                foreach (var line in cred.Split('\n'))
                    if (line.StartsWith("password=")) { var p = line.Substring(9).Trim(); if (p.Length > 0) return p; }
            return null;
        }

        static bool IsToken(string t) { return !string.IsNullOrEmpty(t) && !t.Contains(" ") && t.Length >= 20; }

        static string GhPath()
        {
            foreach (var p in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI", "gh.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GitHub CLI", "gh.exe"),
            })
                if (File.Exists(p)) return p;
            return "gh";
        }

        // Runs a program hidden, with no prompts; its output, or null if it failed or took over 10 s.
        static string Run(string exe, string args, string input)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    RedirectStandardInput = input != null, WindowStyle = ProcessWindowStyle.Hidden,
                };
                psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
                psi.EnvironmentVariables["GCM_INTERACTIVE"] = "never";
                psi.EnvironmentVariables["GH_PROMPT_DISABLED"] = "1";
                using (var p = Process.Start(psi))
                {
                    if (input != null) { p.StandardInput.Write(input); p.StandardInput.Close(); }
                    var output = p.StandardOutput.ReadToEndAsync();
                    p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(10000)) { try { p.Kill(); } catch (Exception) { } return null; }
                    return p.ExitCode == 0 ? output.Result.Trim() : null;
                }
            }
            catch (Exception) { return null; }
        }
    }
}
