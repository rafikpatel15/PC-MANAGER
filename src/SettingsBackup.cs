// PC Manager - export and import of every setting as one .zip: the settings file, calendar, queue,
// playlists, download list and rules. Import puts the files back and the app restarts.

using System;
using System.IO;
using System.IO.Compression;

namespace PCManager
{
    static class SettingsBackup
    {
        static string Root { get { return Settings.Folder; } }

        // Writes the whole data folder to a zip (not the browser-link pipe tag or logs).
        public static int Export(string zipPath)
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
            int n = 0;
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (var file in Directory.GetFiles(Root, "*", SearchOption.AllDirectories))
                {
                    string rel = file.Substring(Root.Length).TrimStart(Path.DirectorySeparatorChar, '/');
                    if (rel.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                    try { zip.CreateEntryFromFile(file, rel.Replace(Path.DirectorySeparatorChar, '/')); n++; }
                    catch (IOException logEx) { Log.Error(logEx); } // a file in use is skipped, the rest still go in
                }
                var mark = zip.CreateEntry("pcmanager-backup.txt");
                using (var w = new StreamWriter(mark.Open())) w.Write("PC Manager " + AppInfo.Version + " settings backup, " + DateTime.Now.ToString("s"));
            }
            return n;
        }

        // The programs that "Run a program" rules in this backup would start; empty when none (or no rules).
        public static System.Collections.Generic.List<string> RunRulesIn(string zipPath)
        {
            var list = new System.Collections.Generic.List<string>();
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var entry = zip.GetEntry("rules.json");
                if (entry == null) return list;
                try
                {
                    string text;
                    using (var r = new StreamReader(entry.Open(), System.Text.Encoding.UTF8)) text = r.ReadToEnd();
                    var rules = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<System.Collections.Generic.List<AutoRule>>(text);
                    foreach (var rule in rules ?? new System.Collections.Generic.List<AutoRule>())
                        if (rule.Do == "run" && !string.IsNullOrEmpty(rule.DoArg)) list.Add(rule.DoArg);
                }
                catch (Exception) { list.Add("(rules.json could not be read)"); }
            }
            return list;
        }

        // Replaces the data folder's files with the zip's. Throws when the zip is not one of ours.
        public static int Import(string zipPath, bool keepOwnRules = false)
        {
            int n = 0;
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                if (zip.GetEntry("pcmanager-backup.txt") == null) throw new InvalidDataException("This isn't a PC Manager settings backup.");
                string root = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
                foreach (var e in zip.Entries)
                {
                    if (e.FullName.EndsWith("/") || e.Name == "pcmanager-backup.txt") continue;
                    if (keepOwnRules && e.FullName.Equals("rules.json", StringComparison.OrdinalIgnoreCase)) continue; // this PC's Auto actions stay
                    string dest = Path.GetFullPath(Path.Combine(Root, e.FullName.Replace('/', Path.DirectorySeparatorChar)));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // never write outside the folder
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    e.ExtractToFile(dest, true);
                    n++;
                }
            }
            return n;
        }
    }
}
