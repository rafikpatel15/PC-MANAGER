// PC Manager - shared helpers for the Context menu and Registry cleaner tools.
// Every change goes through a .reg file and reg.exe: what the current user owns is imported directly,
// "all users" (HKLM) parts in one elevated reg.exe run (one Windows permission prompt). Before anything
// is removed, the keys are exported to a .reg backup so they can be put back.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace PCManager
{
    static class RegTools
    {
        public static RegistryKey Root(RegistryHive h) { return RegistryKey.OpenBaseKey(h, RegistryView.Registry64); }
        public static string Long(RegistryHive h) { return h == RegistryHive.LocalMachine ? "HKEY_LOCAL_MACHINE" : h == RegistryHive.ClassesRoot ? "HKEY_CLASSES_ROOT" : "HKEY_CURRENT_USER"; }
        public static string Short(RegistryHive h) { return h == RegistryHive.LocalMachine ? "HKLM" : h == RegistryHive.ClassesRoot ? "HKCR" : "HKCU"; }

        public static bool IsAdmin
        {
            get { try { using (var id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); } catch (Exception) { return false; } }
        }

        public static string BackupDir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCManager", "Registry backups");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        // ---- reading -------------------------------------------------------------------------------

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string src, StringBuilder buf, int cch, IntPtr reserved);

        // "@shell32.dll,-8506" style names -> the text Windows shows.
        public static string Indirect(string s)
        {
            if (string.IsNullOrEmpty(s) || s[0] != '@') return s;
            try
            {
                var sb = new StringBuilder(512);
                if (SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0) return sb.ToString();
            }
            catch (Exception logEx) { Log.Error(logEx); }
            return null;
        }

        public static string Str(RegistryKey k, string name)
        {
            try { var v = k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames); return v == null ? null : Convert.ToString(v); }
            catch (Exception) { return null; }
        }

        public static bool IsGuid(string s) { Guid g; return !string.IsNullOrEmpty(s) && s.Trim().StartsWith("{") && Guid.TryParse(s.Trim(), out g); }

        // The program a command line runs: a quoted path, or up to ".exe", with %vars% expanded.
        // rundll32 lines give the DLL. Null when the command has no full path (e.g. "notepad.exe %1").
        public static string ProgramOf(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return null;
            cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
            string exe, rest;
            if (cmd.StartsWith("\""))
            {
                int e = cmd.IndexOf('"', 1);
                if (e < 2) return null;
                exe = cmd.Substring(1, e - 1); rest = cmd.Substring(e + 1).Trim();
            }
            else
            {
                int x = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (x > 0 && (x + 4 == cmd.Length || cmd[x + 4] == ' ' || cmd[x + 4] == ',')) { exe = cmd.Substring(0, x + 4); rest = cmd.Substring(x + 4).Trim(); }
                else
                {
                    exe = cmd; rest = "";
                    if (!File.Exists(exe)) { int sp = cmd.IndexOf(' '); if (sp > 0) { exe = cmd.Substring(0, sp); rest = cmd.Substring(sp + 1); } }
                }
            }
            if (Path.GetFileName(exe).Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase) || exe.Equals("rundll32", StringComparison.OrdinalIgnoreCase))
            {
                string dll = rest.Trim().Trim('"');
                int comma = dll.IndexOf(',');
                if (comma > 0) dll = dll.Substring(0, comma);
                dll = dll.Trim().Trim('"');
                return IsFullPath(dll) ? dll : null;
            }
            exe = exe.Trim().Trim('"');
            return IsFullPath(exe) ? exe : null;
        }

        public static bool IsFullPath(string p)
        {
            return !string.IsNullOrEmpty(p) && p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/') && p.IndexOfAny(Path.GetInvalidPathChars()) < 0;
        }

        // True only when the file or folder is surely gone. Anything unsure counts as present:
        // drives that aren't plugged in, network paths, folders this account can't look into.
        public static bool SurelyMissing(string path)
        {
            if (!IsFullPath(path)) return false;
            try
            {
                path = path.Replace('/', '\\');
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                path = Regex(path, win + @"\Sysnative", win + @"\System32");
                if (File.Exists(path) || Directory.Exists(path)) return false;
                // Windows' own files come and go with features and updates; only fonts are judged there
                if (path.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase) && !path.StartsWith(win + @"\Fonts\", StringComparison.OrdinalIgnoreCase)) return false;
                string root = Path.GetPathRoot(path);
                var drive = new DriveInfo(root);
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed) return false;
                // a 32-bit program's "System32" is SysWOW64
                if (path.StartsWith(win + @"\System32\", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(win + @"\SysWOW64\" + path.Substring(win.Length + 10))) return false;
                // walk up to the first folder that exists; if it can't be read, we can't be sure
                string dir = Path.GetDirectoryName(path);
                while (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) dir = Path.GetDirectoryName(dir);
                if (string.IsNullOrEmpty(dir)) return false;
                try { Directory.GetFileSystemEntries(dir, "*", SearchOption.TopDirectoryOnly).Take(1).ToList(); }
                catch (Exception) { return false; }
                if (dir.IndexOf(@"\WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                return true;
            }
            catch (Exception) { return false; }
        }

        static string Regex(string s, string find, string repl)
        {
            return s.StartsWith(find, StringComparison.OrdinalIgnoreCase) ? repl + s.Substring(find.Length) : s;
        }

        // Friendly name of a program file: its description, else its file name.
        public static string ProgramName(string file)
        {
            if (string.IsNullOrEmpty(file)) return "";
            try
            {
                if (File.Exists(file))
                {
                    var v = FileVersionInfo.GetVersionInfo(file);
                    if (!string.IsNullOrWhiteSpace(v.FileDescription)) return v.FileDescription.Trim();
                    if (!string.IsNullOrWhiteSpace(v.ProductName)) return v.ProductName.Trim();
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
            return Path.GetFileName(file);
        }

        public static string Company(string file)
        {
            try { return File.Exists(file) ? (FileVersionInfo.GetVersionInfo(file).CompanyName ?? "").Trim() : ""; } catch (Exception) { return ""; }
        }

        // The DLL or EXE behind a COM class id.
        public static string ClassFile(string clsid)
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                try
                {
                    using (var cr = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view))
                    using (var k = cr.OpenSubKey(@"CLSID\" + clsid))
                    {
                        if (k == null) continue;
                        foreach (var sub in new[] { "InprocServer32", "LocalServer32" })
                            using (var s = k.OpenSubKey(sub))
                            {
                                string p = Str(s, "");
                                if (!string.IsNullOrEmpty(p)) return ProgramOf(p) ?? Environment.ExpandEnvironmentVariables(p.Trim('"'));
                            }
                    }
                }
                catch (Exception logEx) { Log.Error(logEx); }
            return null;
        }

        public static string ClassName(string clsid)
        {
            try
            {
                using (var k = Root(RegistryHive.ClassesRoot).OpenSubKey(@"CLSID\" + clsid))
                {
                    string n = Indirect(Str(k, "LocalizedString")) ?? Str(k, "");
                    return string.IsNullOrWhiteSpace(n) ? null : n;
                }
            }
            catch (Exception) { return null; }
        }

        // ---- writing -------------------------------------------------------------------------------

        public static string Esc(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\""); }
        public static string ValueLine(string name, string data) { return (name == "" ? "@" : "\"" + Esc(name) + "\"") + "=\"" + Esc(data) + "\""; }
        public static string DeleteValueLine(string name) { return (name == "" ? "@" : "\"" + Esc(name) + "\"") + "=-"; }

        // A .reg body split by who may write it.
        public sealed class Change
        {
            public readonly StringBuilder User = new StringBuilder(), Machine = new StringBuilder();
            public StringBuilder For(string fullKey) { return fullKey.StartsWith("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase) || fullKey.StartsWith("HKEY_CLASSES_ROOT", StringComparison.OrdinalIgnoreCase) ? Machine : User; }
            public void SetValue(string key, string name, string data) { For(key).Append("[" + key + "]\r\n" + ValueLine(name, data) + "\r\n\r\n"); }
            public void DeleteValue(string key, string name) { For(key).Append("[" + key + "]\r\n" + DeleteValueLine(name) + "\r\n\r\n"); }
            public void DeleteKey(string key) { For(key).Append("[-" + key + "]\r\n\r\n"); }
            public void Raw(string key, string text) { For(key).Append(text); }
            public bool NeedsAdmin { get { return Machine.Length > 0; } }
            public bool Empty { get { return User.Length == 0 && Machine.Length == 0; } }
        }

        // Applies a change. Returns null when done, else why not.
        public static string Apply(Change c)
        {
            string err = null;
            if (c.User.Length > 0) err = Import(c.User.ToString(), false);
            if (err == null && c.Machine.Length > 0) err = Import(c.Machine.ToString(), true);
            return err;
        }

        public static string Import(string body, bool admin)
        {
            string file = Path.Combine(Path.GetTempPath(), "PCManager-" + Guid.NewGuid().ToString("N") + ".reg");
            File.WriteAllText(file, "Windows Registry Editor Version 5.00\r\n\r\n" + body, Encoding.Unicode);
            try { return ImportFile(file, admin); }
            finally { try { File.Delete(file); } catch (Exception logEx) { Log.Error(logEx); } }
        }

        public static string ImportFile(string file, bool admin)
        {
            return RunReg("import \"" + file + "\" /reg:64", admin && !IsAdmin);
        }

        static string RunReg(string args, bool elevate)
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"), args) { CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            if (elevate) { psi.UseShellExecute = true; psi.Verb = "runas"; }
            else { psi.UseShellExecute = false; psi.RedirectStandardError = true; psi.RedirectStandardOutput = true; }
            try
            {
                using (var p = Process.Start(psi))
                {
                    string err = "";
                    if (!elevate) { p.StandardOutput.ReadToEnd(); err = p.StandardError.ReadToEnd(); }
                    p.WaitForExit();
                    if (p.ExitCode == 0) return null;
                    err = (err ?? "").Trim();
                    if (err.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase)) err = err.Substring(6).Trim();
                    return err.Length > 0 ? err : "Windows didn't allow some of the changes (some entries are protected by Windows itself).";
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return "Cancelled: the change needs administrator permission, and it wasn't given."; }
            catch (Exception ex) { return ex.Message; }
        }

        // Exports keys (full names like HKEY_LOCAL_MACHINE\...) into one .reg file. Keys that don't exist are skipped.
        public static string Backup(IEnumerable<string> keys, string label)
        {
            var sb = new StringBuilder("Windows Registry Editor Version 5.00\r\n\r\n");
            int n = 0;
            foreach (var key in keys.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string text = Export(key);
                if (text == null) continue;
                sb.Append(text.TrimEnd() + "\r\n\r\n");
                n++;
            }
            if (n == 0) return null;
            string file = Path.Combine(BackupDir, label + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + ".reg");
            File.WriteAllText(file, sb.ToString(), Encoding.Unicode);
            return file;
        }

        // One key as .reg text without the header, or null.
        public static string Export(string key)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "PCManager-" + Guid.NewGuid().ToString("N") + ".reg");
            try
            {
                if (RunReg("export \"" + key + "\" \"" + tmp + "\" /y /reg:64", false) != null || !File.Exists(tmp)) return null;
                string text = File.ReadAllText(tmp, Encoding.Unicode);
                int start = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                return start < 0 ? "" : text.Substring(start + 4);
            }
            catch (Exception) { return null; }
            finally { try { File.Delete(tmp); } catch (Exception logEx) { Log.Error(logEx); } }
        }

        public static bool KeyExists(string fullKey)
        {
            try
            {
                int s = fullKey.IndexOf('\\');
                var hive = fullKey.StartsWith("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase) ? RegistryHive.LocalMachine
                         : fullKey.StartsWith("HKEY_CLASSES_ROOT", StringComparison.OrdinalIgnoreCase) ? RegistryHive.ClassesRoot : RegistryHive.CurrentUser;
                using (var k = Root(hive).OpenSubKey(fullKey.Substring(s + 1))) return k != null;
            }
            catch (Exception) { return true; }
        }

        public static bool ValueExists(string fullKey, string name)
        {
            try
            {
                int s = fullKey.IndexOf('\\');
                var hive = fullKey.StartsWith("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase) ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
                using (var k = Root(hive).OpenSubKey(fullKey.Substring(s + 1)))
                    return k != null && k.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception) { return true; }
        }

        // ---- Explorer --------------------------------------------------------------------------------

        // Closes Explorer and starts it again (the taskbar comes back after a moment).
        public static void RestartExplorer()
        {
            int session = Process.GetCurrentProcess().SessionId;
            foreach (var p in Process.GetProcessesByName("explorer"))
                try { if (p.SessionId == session) { p.Kill(); p.WaitForExit(5000); } } catch (Exception logEx) { Log.Error(logEx); }
            // Windows usually restarts the shell by itself; start it if it hasn't.
            for (int i = 0; i < 30; i++)
            {
                System.Threading.Thread.Sleep(100);
                if (Process.GetProcessesByName("explorer").Any(p => { try { return p.SessionId == session; } catch (Exception) { return false; } })) return;
            }
            try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true }); } catch (Exception logEx) { Log.Error(logEx); }
        }

        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc f, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("shell32.dll")] static extern void SHChangeNotify(int e, uint f, IntPtr a, IntPtr b);
        delegate bool EnumProc(IntPtr h, IntPtr l);

        static string ClassOf(IntPtr h) { var sb = new StringBuilder(64); GetClassName(h, sb, 64); return sb.ToString(); }

        // Makes open folders and the desktop re-read "show hidden files" / "show extensions".
        public static void RefreshExplorer()
        {
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
            EnumWindows((top, _) =>
            {
                string c = ClassOf(top);
                if (c == "CabinetWClass" || c == "ExploreWClass" || c == "Progman" || c == "WorkerW")
                    EnumChildWindows(top, (child, __) =>
                    {
                        if (ClassOf(child) == "SHELLDLL_DefView") PostMessage(child, 0x0111, (IntPtr)0x7103, IntPtr.Zero); // WM_COMMAND: refresh view settings
                        return true;
                    }, IntPtr.Zero);
                return true;
            }, IntPtr.Zero);
        }

        const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

        // For the "Show/hide hidden files" and "Show/hide file extensions" menu items.
        public static void ToggleExplorerSetting(string which)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(Advanced))
            {
                if (which == "hidden")
                {
                    bool shown = Convert.ToInt32(k.GetValue("Hidden", 2)) == 1;
                    k.SetValue("Hidden", shown ? 2 : 1, RegistryValueKind.DWord);
                }
                else
                {
                    bool hidden = Convert.ToInt32(k.GetValue("HideFileExt", 1)) == 1;
                    k.SetValue("HideFileExt", hidden ? 0 : 1, RegistryValueKind.DWord);
                }
            }
            RefreshExplorer();
        }
    }
}
