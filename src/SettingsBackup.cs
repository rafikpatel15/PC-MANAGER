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

        // Replaces the data folder's files with the zip's. Throws when the zip is not one of ours.
        public static int Import(string zipPath)
        {
            int n = 0;
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                if (zip.GetEntry("pcmanager-backup.txt") == null) throw new InvalidDataException("This isn't a PC Manager settings backup.");
                string root = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
                foreach (var e in zip.Entries)
                {
                    if (e.FullName.EndsWith("/") || e.Name == "pcmanager-backup.txt") continue;
                    // Auto actions were removed on 2026-12-28: an old backup's rules.json (which could start programs) is never brought in.
                    if (e.FullName.Equals("rules.json", StringComparison.OrdinalIgnoreCase)) continue;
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
