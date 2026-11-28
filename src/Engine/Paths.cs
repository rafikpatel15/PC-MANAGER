using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PCManager.Downloads
{
    // Where PC Manager keeps its files: %APPDATA%\PC Manager, or another folder given with
    // --profile=<dir> or the PCMANAGER_PROFILE variable (tests). Shared with PCManagerHost.exe,
    // which finds the app's pipe the same way.
    public static class AppPaths
    {
        public static readonly string DefaultData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCManager", "Downloads");
        public static string Data = FromEnvironment() ?? DefaultData;

        public static string Downloads => Path.Combine(Data, "downloads.json");
        public static string Settings => Path.Combine(Data, "settings.json");
        public static string Hosts => Path.Combine(Data, "hosts.json");
        // There while the user has chosen Exit: the browser relay then leaves the app closed.
        public static string ExitedFlag => Path.Combine(Data, "exited");
        public static string HostManifest => Path.Combine(DefaultData, "native-host.json"); // the same for every profile
        public static bool IsDefault => string.Equals(Path.GetFullPath(Data).TrimEnd('\\'), DefaultData, StringComparison.OrdinalIgnoreCase);

        // "" for the normal data folder; a short tag for any other, so a test copy gets its own
        // single-instance lock and pipe.
        public static string InstanceTag
        {
            get
            {
                if (IsDefault) return "";
                using (var sha = SHA1.Create())
                {
                    var h = sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(Data).TrimEnd('\\').ToLowerInvariant()));
                    return "." + BitConverter.ToString(h, 0, 6).Replace("-", "");
                }
            }
        }

        // The pipe the browser relay talks to, one per Windows user and data folder.
        public static string PipeName => "PCManager.Bridge." + Environment.UserName + InstanceTag;

        static string FromEnvironment()
        {
            var p = Environment.GetEnvironmentVariable("PCMANAGER_PROFILE");
            if (string.IsNullOrWhiteSpace(p)) return null;
            try { return Path.GetFullPath(p); } catch (Exception) { return null; }
        }
    }
}
