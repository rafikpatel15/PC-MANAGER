// PC Manager - a small log file, so failures that used to be swallowed leave a trace.
// %APPDATA%\PCManager\logs\pcmanager.log (the previous one is kept as pcmanager.1.log once it passes 1 MB).
// The same error repeating is written once a minute, with a count, so a loop can't flood the file.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;

namespace PCManager
{
    static class Log
    {
        static readonly object gate = new object();
        static readonly Dictionary<string, Seen> seen = new Dictionary<string, Seen>();
        const long MaxBytes = 1024 * 1024;

        sealed class Seen { public DateTime Last; public int Skipped; }

        public static string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCManager", "logs"); }
        }

        public static string FilePath { get { return Path.Combine(Folder, "pcmanager.log"); } }

        // An exception that was caught and carried on from; where it happened comes from the compiler.
        public static void Error(Exception ex, [CallerMemberName] string member = null, [CallerFilePath] string file = null, [CallerLineNumber] int line = 0)
        {
            if (ex == null) return;
            string where = Path.GetFileNameWithoutExtension(file ?? "") + "." + member + ":" + line;
            Write("ERROR " + where + "  " + ex.GetType().Name + ": " + ex.Message, where + ex.GetType().Name);
        }

        public static void Info(string message, [CallerMemberName] string member = null)
        {
            Write("INFO  " + member + "  " + message, "info" + member + message);
        }

        // An exception nobody caught (the process may be about to end): with its stack.
        public static void Fatal(Exception ex, string source)
        {
            if (ex == null) return;
            Write("FATAL " + source + "  " + ex, null);
        }

        static void Write(string text, string key)
        {
            try
            {
                lock (gate)
                {
                    var now = DateTime.Now;
                    string extra = "";
                    if (key != null)
                    {
                        Seen s;
                        if (seen.TryGetValue(key, out s))
                        {
                            if ((now - s.Last).TotalSeconds < 60) { s.Skipped++; return; }
                            if (s.Skipped > 0) extra = "  (+" + s.Skipped + " like it in the last minute)";
                            s.Last = now; s.Skipped = 0;
                        }
                        else
                        {
                            if (seen.Count > 500) seen.Clear();
                            seen[key] = new Seen { Last = now };
                        }
                    }
                    Directory.CreateDirectory(Folder);
                    var path = FilePath;
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        var old = Path.Combine(Folder, "pcmanager.1.log");
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(path, old);
                    }
                    File.AppendAllText(path, now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + extra + Environment.NewLine);
                }
            }
            catch (Exception) { /* logging must never be the thing that fails */ }
        }
    }
}
