// PC Manager - Context menu: what shows when you right-click the desktop, a folder, a file, a drive,
// This PC or the Recycle Bin, plus the Send to menu. Each item can be switched off and on again;
// nothing is deleted:
//  - commands (shell verbs) get the "LegacyDisable" value Windows itself honours,
//  - add-in handlers (shellex) move to a "-ContextMenuHandlers" key next to theirs, which Explorer ignores,
//  - Windows' own items (Share, Copilot, Give access...) go on the "Blocked" list for this user,
//  - Send to shortcuts move to a PC Manager folder.
// Extras adds a few handy items (this user only), and Menu style switches Windows 11 to the full
// Windows 10 style menu.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PCManager
{
    static class ContextMenus
    {
        public sealed class Entry
        {
            public string Name, Program, From, Where, Kind, Key, Clsid, File, Note;
            public RegistryHive Hive;
            public bool Enabled, ShiftOnly, Windows;
            public string ForWhom { get { return Kind == "sendto" ? "You" : Hive == RegistryHive.LocalMachine ? "All users" : "You"; } }
        }

        public static readonly string[] Sections =
        {
            "Desktop and folder background", "Files", "Folders", "Drives", "This PC and Recycle Bin", "Send to",
            "Windows items (Share, Copilot...)", "One file type...",
        };

        static readonly string[][] Bases =
        {
            new[] { @"DesktopBackground|Desktop", @"Directory\Background|Folder background" },
            new[] { @"*|All files", @"AllFilesystemObjects|Files and folders" },
            new[] { @"Directory|Folders", @"Folder|Folders, drives, libraries" },
            new[] { @"Drive|Drives" },
            new[] { @"CLSID\{20D04FE0-3AEA-1069-A2D8-08002B30309D}|This PC", @"CLSID\{645FF040-5081-101B-9F08-00AA002F954E}|Recycle Bin" },
        };

        static readonly Dictionary<string, string> VerbNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "open", "Open" }, { "runas", "Run as administrator" }, { "find", "Search" }, { "cmd", "Open command window here" },
            { "Powershell", "Open PowerShell window here" }, { "pintohome", "Pin to Quick access" }, { "print", "Print" }, { "edit", "Edit" },
            { "printto", "Print to" }, { "explore", "Explore" }, { "opennewwindow", "Open in new window" }, { "opennewprocess", "Open in new process" },
            { "opennewtab", "Open in new tab" }, { "WSL", "Open Linux shell here" }, { "UpdateEncryptionSettingsWork", "Change encryption" },
        };

        // Handler key names Windows uses -> what the menu shows.
        static readonly Dictionary<string, string> HandlerNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "EPP", "Scan with Microsoft Defender" }, { "ModernSharing", "Share" }, { "Sharing", "Give access to" }, { "Open With", "Open with" },
            { "CopyAsPathMenu", "Copy as path" }, { "Start Menu Pin", "Pin to Start" }, { "PintoStartScreen", "Pin to Start" }, { "Taskband Pin", "Pin to taskbar" },
            { "Library Location", "Include in library" }, { "Previous Versions Property Page", "Restore previous versions" }, { "SendTo", "Send to" },
            { "WorkFolders", "Work Folders" }, { "New", "New (folder, shortcut, file...)" }, { "DesktopSlideshow", "Next desktop background" },
            { "Client Side Caching UI", "Always available offline" }, { "Offline Files", "Always available offline" }, { "EncryptionMenu", "Encrypt / decrypt" },
            { "Open With EncryptionMenu", "Open with (encrypted files)" }, { "Portable Devices Menu", "Phone and camera actions" },
            { "ShellFolder for CD Burning", "Burn to disc" }, { "EnhancedStorageShell", "Enhanced storage" },
        };

        // Windows' own items: they're switched off through the "Shell Extensions\Blocked" list.
        static readonly string[][] WindowsItems =
        {
            new[] { "{e2bf9676-5f8f-435c-97eb-11607a5bedf7}", "Share", "Files" },
            new[] { "{f81e9010-6ea4-11ce-a7ff-00aa003ca9f6}", "Give access to", "Folders" },
            new[] { "{3dad6c5d-2167-4cae-9914-f99e41c12cfa}", "Include in library", "Folders" },
            new[] { "{596AB062-B4D2-4215-9F74-E9109B0A8153}", "Restore previous versions", "Files and folders" },
            new[] { "{7AD84985-87B4-4a16-BE58-8B72A5B390F7}", "Cast to Device", "Videos and music" },
            new[] { "{09A47860-11B0-4DA5-AFA5-26D86198A780}", "Scan with Microsoft Defender", "Files and folders" },
            new[] { "{7BA4C740-9E81-11CF-99D3-00AA004AE837}", "Send to", "Files and folders" },
            new[] { "{9F156763-7844-4DC4-B2B1-901F640F5155}", "Open in Terminal", "Folders and background" },
            new[] { "{CB3B0003-8088-4EDE-8769-8B354AB2FF8C}", "Ask Copilot", "Files" },
            new[] { "{CA6CC9F1-867A-481E-951E-A28C5E4F01EA}", "Edit in Notepad", "Text files" },
            new[] { "{BFE0E2A4-C70C-4AD7-AC3D-10D1ECEBB5B4}", "Edit with Photos", "Pictures" },
            new[] { "{8AB635F8-9A67-4698-AB99-784AD929F493}", "Edit with Clipchamp", "Pictures and videos" },
        };

        const string Blocked = @"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";
        const string Off = "-ContextMenuHandlers";

        static string WinDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.Windows); } }

        public static List<Entry> List(int section, string ext)
        {
            var list = new List<Entry>();
            if (section == 5) return SendTo();
            if (section == 6) return WindowsList();
            IEnumerable<string> bases = section < Bases.Length ? Bases[section] : FileTypeBases(ext);
            foreach (var b in bases)
            {
                int bar = b.IndexOf('|');
                string path = b.Substring(0, bar), where = b.Substring(bar + 1);
                foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                    try
                    {
                        using (var k = RegTools.Root(hive).OpenSubKey(@"Software\Classes\" + path))
                        {
                            if (k == null) continue;
                            string full = RegTools.Long(hive) + @"\Software\Classes\" + path;
                            Verbs(list, k, full, hive, where);
                            Handlers(list, k, full, hive, where, "ContextMenuHandlers", true);
                            Handlers(list, k, full, hive, where, Off, false);
                        }
                    }
                    catch (Exception logEx) { Log.Error(logEx); }
            }
            return list.OrderBy(e => e.Windows).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // ".jpg" -> its own entries, its file type's, and its kind's (image, video...).
        static IEnumerable<string> FileTypeBases(string ext)
        {
            ext = (ext ?? "").Trim();
            if (ext.Length == 0) yield break;
            if (!ext.StartsWith(".")) ext = "." + ext;
            yield return @"SystemFileAssociations\" + ext + "|" + ext + " files";
            string progid = null, kind = null;
            try
            {
                using (var k = RegTools.Root(RegistryHive.ClassesRoot).OpenSubKey(ext))
                {
                    progid = RegTools.Str(k, "");
                    kind = RegTools.Str(k, "PerceivedType");
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
            if (!string.IsNullOrEmpty(progid)) yield return progid + "|" + ext + " (" + progid + ")";
            if (!string.IsNullOrEmpty(kind)) yield return @"SystemFileAssociations\" + kind + "|All " + kind + " files";
        }

        static void Verbs(List<Entry> list, RegistryKey cls, string full, RegistryHive hive, string where)
        {
            using (var shell = cls.OpenSubKey("shell"))
            {
                if (shell == null) return;
                foreach (var name in shell.GetSubKeyNames())
                    try
                    {
                        using (var v = shell.OpenSubKey(name))
                        {
                            if (v == null || v.GetValue("ProgrammaticAccessOnly") != null) continue;
                            string label = RegTools.Indirect(RegTools.Str(v, "MUIVerb"));
                            if (string.IsNullOrWhiteSpace(label)) label = RegTools.Indirect(RegTools.Str(v, ""));
                            if (string.IsNullOrWhiteSpace(label)) { string known; label = VerbNames.TryGetValue(name, out known) ? known : name; }
                            string prog = null;
                            using (var c = v.OpenSubKey("command")) prog = RegTools.ProgramOf(RegTools.Str(c, ""));
                            if (prog == null)
                            {
                                string h = RegTools.Str(v, "ExplorerCommandHandler") ?? RegTools.Str(v, "VerbHandler");
                                using (var c = v.OpenSubKey("command")) h = h ?? RegTools.Str(c, "DelegateExecute");
                                if (RegTools.IsGuid(h)) prog = RegTools.ClassFile(h);
                            }
                            var e = new Entry
                            {
                                Kind = "verb", Name = Clean(label), Hive = hive, Key = full + @"\shell\" + name, Where = where,
                                Enabled = v.GetValue("LegacyDisable") == null, ShiftOnly = v.GetValue("Extended") != null, Program = prog,
                            };
                            if (v.GetValue("HideBasedOnVelocityId") != null) e.Note = "Hidden by Windows";
                            Describe(e);
                            list.Add(e);
                        }
                    }
                    catch (Exception logEx) { Log.Error(logEx); }
            }
        }

        static void Handlers(List<Entry> list, RegistryKey cls, string full, RegistryHive hive, string where, string sub, bool on)
        {
            using (var hs = cls.OpenSubKey(@"shellex\" + sub))
            {
                if (hs == null) return;
                foreach (var name in hs.GetSubKeyNames())
                    try
                    {
                        using (var h = hs.OpenSubKey(name))
                        {
                            string def = RegTools.Str(h, "");
                            string clsid = RegTools.IsGuid(def) ? def.Trim() : RegTools.IsGuid(name) ? name.Trim() : null;
                            if (clsid == null) continue;
                            string label = RegTools.IsGuid(name) ? (RegTools.ClassName(clsid) ?? name) : name.Trim();
                            string known; if (HandlerNames.TryGetValue(label, out known)) label = known;
                            var e = new Entry
                            {
                                Kind = "handler", Name = Clean(label), Hive = hive, Key = full + @"\shellex\" + sub + @"\" + name, Where = where,
                                Enabled = on, Clsid = clsid, Program = RegTools.ClassFile(clsid),
                            };
                            Describe(e);
                            // a handler named after its program reads better as the program's name
                            if (RegTools.IsGuid(name) && e.Program != null && e.Name == name) e.Name = RegTools.ProgramName(e.Program);
                            list.Add(e);
                        }
                    }
                    catch (Exception logEx) { Log.Error(logEx); }
            }
        }

        static void Describe(Entry e)
        {
            if (string.IsNullOrEmpty(e.Program)) { e.From = "Windows"; e.Windows = true; return; }
            string company = RegTools.Company(e.Program);
            e.Windows = e.Program.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase) || company.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase);
            e.From = e.Windows ? "Windows" : RegTools.ProgramName(e.Program);
            if (company.Length > 0 && !e.Windows && !e.From.Contains(company)) e.From += " (" + company + ")";
        }

        static string Clean(string s)
        {
            s = (s ?? "").Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&").Trim();
            return s.Length == 0 ? "(no name)" : s;
        }

        // ---- Windows items (Blocked list) ----

        static HashSet<string> BlockedIn(RegistryHive hive)
        {
            try
            {
                using (var k = RegTools.Root(hive).OpenSubKey(Blocked))
                    return new HashSet<string>(k == null ? new string[0] : k.GetValueNames(), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception) { return new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
        }

        static List<Entry> WindowsList()
        {
            var user = BlockedIn(RegistryHive.CurrentUser);
            var machine = BlockedIn(RegistryHive.LocalMachine);
            var list = new List<Entry>();
            foreach (var w in WindowsItems)
                list.Add(new Entry { Kind = "blocked", Clsid = w[0], Name = w[1], Where = w[2], From = "Windows", Windows = true, Enabled = !user.Contains(w[0]) && !machine.Contains(w[0]), Hive = machine.Contains(w[0]) ? RegistryHive.LocalMachine : RegistryHive.CurrentUser });
            // anything else already blocked (by another tool, or earlier)
            foreach (var c in user.Concat(machine).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (WindowsItems.Any(w => w[0].Equals(c, StringComparison.OrdinalIgnoreCase)) || !RegTools.IsGuid(c)) continue;
                string prog = RegTools.ClassFile(c);
                var e = new Entry { Kind = "blocked", Clsid = c, Name = RegTools.ClassName(c) ?? "Unknown item " + c, Where = "Switched off earlier", Enabled = false, Program = prog, Hive = machine.Contains(c) ? RegistryHive.LocalMachine : RegistryHive.CurrentUser };
                Describe(e);
                list.Add(e);
            }
            return list;
        }

        // ---- Send to ----

        public static string SendToDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.SendTo); } }
        public static string SendToOffDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCManager", "Send to (off)"); } }

        static List<Entry> SendTo()
        {
            var names = LocalNames(SendToDir);
            var list = new List<Entry>();
            foreach (var pair in new[] { Tuple.Create(SendToDir, true), Tuple.Create(SendToOffDir, false) })
            {
                if (!Directory.Exists(pair.Item1)) continue;
                foreach (var f in Directory.GetFiles(pair.Item1))
                {
                    string file = Path.GetFileName(f);
                    if (file.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    string n; if (!names.TryGetValue(file, out n)) n = Path.GetFileNameWithoutExtension(file);
                    list.Add(new Entry { Kind = "sendto", Name = n, File = f, Enabled = pair.Item2, Where = "Send to", From = Path.GetExtension(file).ToLowerInvariant() == ".lnk" ? "Shortcut" : "Windows", Hive = RegistryHive.CurrentUser });
                }
            }
            return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // desktop.ini [LocalizedFileNames]: "Mail Recipient.MAPIMail=@sendmail.dll,-4"
        static Dictionary<string, string> LocalNames(string dir)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string ini = Path.Combine(dir, "desktop.ini");
                if (!File.Exists(ini)) return d;
                bool inSection = false;
                foreach (var raw in File.ReadAllLines(ini))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("[")) { inSection = line.Equals("[LocalizedFileNames]", StringComparison.OrdinalIgnoreCase); continue; }
                    int eq = line.IndexOf('=');
                    if (!inSection || eq <= 0) continue;
                    string n = RegTools.Indirect(line.Substring(eq + 1).Trim());
                    if (!string.IsNullOrEmpty(n)) d[line.Substring(0, eq).Trim()] = n;
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
            return d;
        }

        // ---- switching ----

        // Turns the entries on or off. Returns null when done, else why not.
        public static string Set(IList<Entry> entries, bool on)
        {
            var change = new RegTools.Change();
            var errors = new List<string>();
            foreach (var e in entries)
            {
                if (e.Enabled == on) continue;
                switch (e.Kind)
                {
                    case "verb":
                        if (on) change.DeleteValue(e.Key, "LegacyDisable"); else change.SetValue(e.Key, "LegacyDisable", "");
                        break;
                    case "handler":
                        {
                            string from = e.Key, to = on ? e.Key.Replace(@"\shellex\" + Off + @"\", @"\shellex\ContextMenuHandlers\") : e.Key.Replace(@"\shellex\ContextMenuHandlers\", @"\shellex\" + Off + @"\");
                            string text = RegTools.Export(from);
                            if (text == null) { errors.Add(e.Name + ": couldn't read it."); break; }
                            var sb = new StringBuilder();
                            foreach (var line in text.Split(new[] { "\r\n" }, StringSplitOptions.None))
                                sb.Append(line.StartsWith("[") && line.Substring(1).StartsWith(from, StringComparison.OrdinalIgnoreCase) ? "[" + to + line.Substring(1 + from.Length) : line).Append("\r\n");
                            change.Raw(from, sb.ToString().TrimEnd() + "\r\n\r\n[-" + from + "]\r\n\r\n");
                            break;
                        }
                    case "blocked":
                        {
                            string user = @"HKEY_CURRENT_USER\" + Blocked, machine = @"HKEY_LOCAL_MACHINE\" + Blocked;
                            if (!on) change.SetValue(user, e.Clsid, e.Name);
                            else
                            {
                                if (RegTools.ValueExists(user, e.Clsid)) change.DeleteValue(user, e.Clsid);
                                if (RegTools.ValueExists(machine, e.Clsid)) change.DeleteValue(machine, e.Clsid);
                            }
                            break;
                        }
                    case "sendto":
                        try
                        {
                            string dest = Path.Combine(on ? SendToDir : SendToOffDir, Path.GetFileName(e.File));
                            Directory.CreateDirectory(Path.GetDirectoryName(dest));
                            if (File.Exists(dest)) File.Delete(dest);
                            File.Move(e.File, dest);
                        }
                        catch (Exception ex) { errors.Add(e.Name + ": " + ex.Message); }
                        break;
                }
            }
            if (!change.Empty) { string err = RegTools.Apply(change); if (err != null) errors.Add(err); }
            return errors.Count == 0 ? null : string.Join("\n", errors.Distinct());
        }

        // ---- extras (this user only; all named PCManager.*) ----

        public sealed class Extra
        {
            public string Id, Name, ShowsOn, About;
            public bool Windows10Only;    // Windows 11 has it already
            public string[] Classes;      // where it's added
            public Func<string, string> Body;   // class -> .reg lines for HKCU\Software\Classes\<class>\shell\PCManager.<Id>
            public string KeyFor(string cls) { return @"HKEY_CURRENT_USER\Software\Classes\" + cls + @"\shell\PCManager." + Id; }
            public bool Added { get { return Classes.All(c => RegTools.KeyExists(KeyFor(c))); } }
        }

        static string Exe { get { return Application.ExecutablePath; } }

        static string Verb(string key, string label, string icon, string command, params string[] more)
        {
            var sb = new StringBuilder("[" + key + "]\r\n");
            sb.Append(RegTools.ValueLine("MUIVerb", label) + "\r\n");
            if (icon != null) sb.Append(RegTools.ValueLine("Icon", icon) + "\r\n");
            foreach (var m in more) sb.Append(m + "\r\n");
            sb.Append("\r\n[" + key + "\\command]\r\n" + RegTools.ValueLine("", command) + "\r\n\r\n");
            return sb.ToString();
        }

        public static readonly Extra[] Extras =
        {
            new Extra
            {
                Id = "CopyPath", Name = "Copy as path", ShowsOn = "Files and folders", Windows10Only = true,
                About = "Copies the full path of what you clicked (several at once too). Windows normally hides it behind Shift.",
                Classes = new[] { "AllFilesystemObjects" },
                Body = k => "[" + k + "]\r\n" + string.Join("\r\n", new[]
                {
                    RegTools.ValueLine("MUIVerb", "@shell32.dll,-30329"), RegTools.ValueLine("Icon", "imageres.dll,-5302"),
                    RegTools.ValueLine("CanonicalName", "{707C7BC6-685A-4A4D-A275-3966A5A3EFAA}"),
                    RegTools.ValueLine("CommandStateHandler", "{3B1599F9-E00A-4BBF-AD3E-B3F99FA87779}"), RegTools.ValueLine("CommandStateSync", ""),
                    "\"InvokeCommandOnSelection\"=dword:00000001", RegTools.ValueLine("VerbHandler", "{f3d06e7c-1e45-4a26-847e-f9fcdee59be0}"),
                    RegTools.ValueLine("VerbName", "copyaspath"),
                }) + "\r\n\r\n",
            },
            new Extra
            {
                Id = "PowerShell", Name = "Open PowerShell here", ShowsOn = "Folders and folder background",
                About = "Opens PowerShell in that folder.", Classes = new[] { "Directory", @"Directory\Background" },
                Body = k => Verb(k, "Open PowerShell here", "powershell.exe", "powershell.exe -NoExit -NoLogo -Command \"Set-Location -LiteralPath '%V'\""),
            },
            new Extra
            {
                Id = "PowerShellAdmin", Name = "Open PowerShell here as administrator", ShowsOn = "Folders and folder background",
                About = "Same, with administrator rights (Windows asks first).", Classes = new[] { "Directory", @"Directory\Background" },
                Body = k => Verb(k, "Open PowerShell here as administrator", "powershell.exe",
                    "powershell.exe -NoProfile -WindowStyle Hidden -Command \"Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoExit','-NoLogo','-Command','Set-Location -LiteralPath ''%V'''\"",
                    RegTools.ValueLine("HasLUAShield", "")),
            },
            new Extra
            {
                Id = "Cmd", Name = "Open Command Prompt here", ShowsOn = "Folders and folder background",
                About = "Opens the Command Prompt in that folder.", Classes = new[] { "Directory", @"Directory\Background" },
                Body = k => Verb(k, "Open Command Prompt here", "cmd.exe", "cmd.exe /s /k pushd \"%V\""),
            },
            new Extra
            {
                Id = "TakeOwn", Name = "Take ownership", ShowsOn = "Files and folders",
                About = "Makes you the owner with full control, for files Windows won't let you change. Asks for administrator rights. Use with care on system files.",
                Classes = new[] { "*", "Directory" },
                Body = k => k.Contains(@"\Directory\")
                    ? Verb(k, "Take ownership", "imageres.dll,-78",
                        "powershell.exe -NoProfile -WindowStyle Hidden -Command \"Start-Process cmd.exe -Verb RunAs -ArgumentList '/c takeown /f \\\"%1\\\" /r /d y && icacls \\\"%1\\\" /grant *S-1-5-32-544:F /t /c /l /q & pause'\"",
                        RegTools.ValueLine("HasLUAShield", ""), RegTools.ValueLine("AppliesTo", "NOT (System.ItemPathDisplay:=\"C:\\Users\" OR System.ItemPathDisplay:=\"C:\\Windows\")"))
                    : Verb(k, "Take ownership", "imageres.dll,-78",
                        "powershell.exe -NoProfile -WindowStyle Hidden -Command \"Start-Process cmd.exe -Verb RunAs -ArgumentList '/c takeown /f \\\"%1\\\" && icacls \\\"%1\\\" /grant *S-1-5-32-544:F /c /l & pause'\"",
                        RegTools.ValueLine("HasLUAShield", ""), "\"NoWorkingDirectory\"=\"\""),
            },
            new Extra
            {
                Id = "WhatsUsing", Name = "What's using this?", ShowsOn = "Files and folders",
                About = "Shows which programs have it open (when Windows says it's in use), and closes them.", Classes = new[] { "*", "Directory" },
                Body = k => Verb(k, "What's using this?", "\"" + Exe + "\",0", "\"" + Exe + "\" --whats-using \"%1\""),
            },
            new Extra
            {
                Id = "ToggleHidden", Name = "Show / hide hidden files", ShowsOn = "Desktop and folder background",
                About = "Switches hidden files on or off in every open folder.", Classes = new[] { "DesktopBackground", @"Directory\Background" },
                Body = k => Verb(k, "Show / hide hidden files", "imageres.dll,-5314", "\"" + Exe + "\" --toggle-hidden"),
            },
            new Extra
            {
                Id = "ToggleExt", Name = "Show / hide file extensions", ShowsOn = "Desktop and folder background",
                About = "Switches showing .jpg, .txt, .exe... at the end of file names.", Classes = new[] { "DesktopBackground", @"Directory\Background" },
                Body = k => Verb(k, "Show / hide file extensions", "imageres.dll,-102", "\"" + Exe + "\" --toggle-extensions"),
            },
            new Extra
            {
                Id = "RestartExplorer", Name = "Restart Explorer", ShowsOn = "Desktop",
                About = "Restarts the taskbar and desktop when they freeze or misbehave.", Classes = new[] { "DesktopBackground" },
                Body = k => Verb(k, "Restart Explorer", "explorer.exe", "\"" + Exe + "\" --restart-explorer", RegTools.ValueLine("Position", "Bottom")),
            },
        };

        public static string SetExtra(Extra x, bool add)
        {
            var c = new RegTools.Change();
            foreach (var cls in x.Classes)
            {
                c.DeleteKey(x.KeyFor(cls));   // also refreshes an old copy (e.g. after PC Manager moved)
                if (add) c.Raw(x.KeyFor(cls), x.Body(x.KeyFor(cls)));
            }
            return RegTools.Apply(c);
        }

        // Called when PC Manager is uninstalled.
        public static void RemoveAllExtras()
        {
            foreach (var x in Extras) try { SetExtra(x, false); } catch (Exception logEx) { Log.Error(logEx); }
        }

        // ---- menu style (Windows 11) ----

        const string ClassicKey = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";

        public static bool IsWindows11
        {
            get
            {
                try { using (var k = RegTools.Root(RegistryHive.LocalMachine).OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")) return int.Parse(RegTools.Str(k, "CurrentBuildNumber") ?? "0") >= 22000; }
                catch (Exception) { return false; }
            }
        }

        public static bool ClassicMenu
        {
            get { try { using (var k = Registry.CurrentUser.OpenSubKey(ClassicKey + @"\InprocServer32")) return k != null; } catch (Exception) { return false; } }
        }

        public static string SetClassicMenu(bool classic)
        {
            var c = new RegTools.Change();
            if (classic) c.SetValue(@"HKEY_CURRENT_USER\" + ClassicKey + @"\InprocServer32", "", "");
            else c.DeleteKey(@"HKEY_CURRENT_USER\" + ClassicKey);
            return RegTools.Apply(c);
        }
    }

    sealed class ContextMenuWindow : Form
    {
        static ContextMenuWindow instance;
        readonly Panel host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
        readonly Control[] pages = new Control[3];
        readonly Button[] tabs = new Button[3];

        // page 1: items
        readonly ComboBox section = new ComboBox { Width = 230, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Text };
        readonly TextBox ext = new TextBox { Width = 70, Text = ".txt", BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Visible = false };
        readonly ListView items = Ui.List("Item", "Shows", "Program", "Where", "For");
        readonly Label itemsNote = Ui.Text("", true);
        // page 2: extras
        readonly ListView extras = Ui.List("Extra", "Added", "Shows on", "What it does");
        // page 3: style
        readonly Label styleNow = Ui.Text("");
        readonly Button win11 = Ui.Btn("Windows 11 menu", 170), win10 = Ui.Btn("Full menu (Windows 10 style)", 220);

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new ContextMenuWindow();
            instance.Select(0);
            if (!instance.Visible) instance.Show();
            instance.Activate();
        }

        ContextMenuWindow()
        {
            Text = "Context menu - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(900, 540);
            MinimumSize = new Size(700, 380);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
            var bar = Ui.Bar();
            string[] names = { "Menu items", "Extras", "Menu style" };
            for (int i = 0; i < 3; i++)
            {
                int n = i;
                tabs[i] = Ui.Btn(names[i], 110);
                tabs[i].Click += delegate { Select(n); };
                bar.Controls.Add(tabs[i]);
            }
            pages[0] = ItemsPage(); pages[1] = ExtrasPage(); pages[2] = StylePage();
            foreach (var p in pages) { p.Dock = DockStyle.Fill; p.Visible = false; host.Controls.Add(p); }
            Controls.Add(host); Controls.Add(bar);
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        void Select(int i)
        {
            for (int k = 0; k < pages.Length; k++)
            {
                pages[k].Visible = k == i;
                tabs[k].BackColor = k == i ? Theme.Selected : Theme.Card;
            }
            if (i == 0) FillItems(); else if (i == 1) FillExtras(); else FillStyle();
        }

        static Panel Foot(Label l)
        {
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 48, BackColor = Theme.Panel, Padding = new Padding(14, 6, 14, 4) };
            l.AutoSize = false; l.Dock = DockStyle.Fill;
            foot.Controls.Add(l);
            return foot;
        }

        // ---- items ----

        Control ItemsPage()
        {
            var page = new Panel { BackColor = Theme.Panel };
            var bar = Ui.Bar();
            section.Items.AddRange(ContextMenus.Sections);
            section.SelectedIndex = 0;
            var toggle = Ui.Btn("Turn off / on", 110);
            var restart = Ui.Btn("Restart Explorer", 120);
            var refresh = Ui.Btn("Refresh", 76);
            section.Margin = new Padding(0, 3, 8, 0); ext.Margin = new Padding(0, 4, 8, 0);
            bar.Controls.AddRange(new Control[] { section, ext, toggle, refresh, restart });
            itemsNote.Text = "Turning an item off hides it; nothing is deleted. Items for \"All users\" ask for administrator permission. " +
                             "On Windows 11 most items are under \"Show more options\" (or use Menu style).";
            page.Controls.Add(Ui.Box(items, Ui.HViolet)); page.Controls.Add(Foot(itemsNote)); page.Controls.Add(bar);
            Ui.Fit(items, 250, 130, 200, 160, 80);
            section.SelectedIndexChanged += delegate { ext.Visible = section.SelectedIndex == 7; FillItems(); };
            ext.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; FillItems(); } };
            ext.Leave += delegate { FillItems(); };
            toggle.Click += delegate { ToggleItems(); };
            items.DoubleClick += delegate { ToggleItems(); };
            refresh.Click += delegate { FillItems(); };
            restart.Click += delegate { RestartExplorer(); };
            return page;
        }

        void RestartExplorer()
        {
            if (MessageBox.Show(this, "Restart Explorer now? The taskbar and open folder windows close and come back in a few seconds.", AppInfo.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            UseWaitCursor = true;
            RegTools.RestartExplorer();
            UseWaitCursor = false;
            Activate();
        }

        void FillItems()
        {
            var keep = new HashSet<string>(items.SelectedItems.Cast<ListViewItem>().Select(r => Id((ContextMenus.Entry)r.Tag)));
            Cursor = Cursors.WaitCursor;
            List<ContextMenus.Entry> list;
            try { list = ContextMenus.List(section.SelectedIndex, ext.Text); }
            finally { Cursor = Cursors.Default; }
            items.BeginUpdate();
            items.Items.Clear();
            foreach (var e in list)
            {
                var row = new ListViewItem(e.Name) { Tag = e };
                row.SubItems.Add(!e.Enabled ? "Off" : e.Note ?? (e.ShiftOnly ? "Shift + right-click" : "On"));
                row.SubItems.Add(e.From ?? "");
                row.SubItems.Add(e.Where ?? "");
                row.SubItems.Add(e.ForWhom);
                if (!e.Enabled) row.ForeColor = Theme.Muted;
                items.Items.Add(row);
                if (keep.Contains(Id(e))) row.Selected = true;
            }
            items.EndUpdate();
            if (section.SelectedIndex == 7 && list.Count == 0) itemsNote.Text = "Type a file type, such as .jpg or .pdf, and press Enter. Items added only for that type are listed.";
            else if (section.SelectedIndex == 6) itemsNote.Text = "Windows' own items. Turning one off adds it to Windows' blocked list for you. If it still shows, restart Explorer.";
            else if (section.SelectedIndex == 5) itemsNote.Text = "Turned-off Send to items are kept in PC Manager's folder and come back when turned on.";
            else itemsNote.Text = "Turning an item off hides it; nothing is deleted. Items for \"All users\" ask for administrator permission. " +
                                  "On Windows 11 most items are under \"Show more options\" (or use Menu style).";
        }

        static string Id(ContextMenus.Entry e) { return e.Kind + "|" + (e.Key ?? e.File ?? e.Clsid); }

        void ToggleItems()
        {
            var sel = items.SelectedItems.Cast<ListViewItem>().Select(r => (ContextMenus.Entry)r.Tag).ToList();
            if (sel.Count == 0) return;
            bool on = !sel.All(e => e.Enabled);
            if (!on && sel.Any(e => e.Windows && e.Kind != "blocked" && e.Kind != "sendto") &&
                MessageBox.Show(this, "Some of these are part of Windows (" + string.Join(", ", sel.Where(e => e.Windows).Select(e => e.Name).Take(4)) + "). " +
                    "Turning them off is safe and can be undone here. Continue?", AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Cursor = Cursors.WaitCursor;
            string err;
            try { err = ContextMenus.Set(sel, on); }
            finally { Cursor = Cursors.Default; }
            if (err != null) MessageBox.Show(this, err, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            FillItems();
        }

        // ---- extras ----

        Control ExtrasPage()
        {
            var page = new Panel { BackColor = Theme.Panel };
            var bar = Ui.Bar();
            var add = Ui.Btn("Add / remove", 110);
            bar.Controls.Add(add);
            var note = Ui.Text("Extras are added for your account only and are removed if PC Manager is uninstalled. " +
                               "On Windows 11 they appear under \"Show more options\", or straight away with the full menu (Menu style).", true);
            page.Controls.Add(Ui.Box(extras, Ui.HPink)); page.Controls.Add(Foot(note)); page.Controls.Add(bar);
            Ui.Fit(extras, 260, 90, 200, 300);
            add.Click += delegate { ToggleExtra(); };
            extras.DoubleClick += delegate { ToggleExtra(); };
            return page;
        }

        void FillExtras()
        {
            int keep = extras.SelectedIndices.Count > 0 ? extras.SelectedIndices[0] : -1;
            extras.BeginUpdate();
            extras.Items.Clear();
            bool win11 = ContextMenus.IsWindows11;
            foreach (var x in ContextMenus.Extras)
            {
                bool added = x.Added, builtIn = x.Windows10Only && win11;
                var row = new ListViewItem(x.Name) { Tag = x, ForeColor = added || builtIn ? Theme.Text : Theme.Muted };
                row.SubItems.Add(builtIn ? "In Windows" : added ? "Added" : "No");
                row.SubItems.Add(x.ShowsOn);
                row.SubItems.Add(x.About);
                extras.Items.Add(row);
            }
            if (keep >= 0 && keep < extras.Items.Count) extras.Items[keep].Selected = true;
            extras.EndUpdate();
        }

        void ToggleExtra()
        {
            if (extras.SelectedItems.Count == 0) return;
            foreach (ListViewItem r in extras.SelectedItems)
            {
                var x = (ContextMenus.Extra)r.Tag;
                if (x.Windows10Only && ContextMenus.IsWindows11 && !x.Added)
                {
                    MessageBox.Show(this, "Windows 11 already shows \"" + x.Name + "\" when you right-click, so there's nothing to add.", AppInfo.Name);
                    continue;
                }
                string err = ContextMenus.SetExtra(x, !x.Added);
                if (err != null) { MessageBox.Show(this, err, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); break; }
            }
            FillExtras();
        }

        // ---- style ----

        Control StylePage()
        {
            var page = new Panel { BackColor = Theme.Panel, Padding = new Padding(18) };
            var title = new Label { Text = "Right-click menu style", AutoSize = true, Font = new Font("Segoe UI Semibold", 12F), ForeColor = Theme.Text, Location = new Point(18, 16) };
            styleNow.Location = new Point(18, 50); styleNow.AutoSize = true;
            var about = new Label
            {
                AutoSize = false, Location = new Point(18, 80), Size = new Size(820, 70), ForeColor = Theme.Muted,
                Text = "Windows 11 shows a short menu first and puts everything else under \"Show more options\". The full menu shows " +
                       "everything straight away, like Windows 10. It's set for your account only and can be switched back here at any time. " +
                       "Explorer restarts to apply it (the taskbar disappears for a few seconds).",
            };
            win11.Location = new Point(18, 160); win10.Location = new Point(200, 160);
            page.Controls.AddRange(new Control[] { title, styleNow, about, win11, win10 });
            win11.Click += delegate { SetStyle(false); };
            win10.Click += delegate { SetStyle(true); };
            return page;
        }

        void FillStyle()
        {
            if (!ContextMenus.IsWindows11)
            {
                styleNow.Text = "This PC runs Windows 10, which already has the full menu.";
                win11.Enabled = win10.Enabled = false;
                return;
            }
            bool classic = ContextMenus.ClassicMenu;
            styleNow.Text = "Now: " + (classic ? "full menu (Windows 10 style)" : "Windows 11 menu");
            win11.BackColor = classic ? Theme.Card : Theme.Selected;
            win10.BackColor = classic ? Theme.Selected : Theme.Card;
        }

        void SetStyle(bool classic)
        {
            if (classic == ContextMenus.ClassicMenu) return;
            string err = ContextMenus.SetClassicMenu(classic);
            if (err != null) { MessageBox.Show(this, err, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            FillStyle();
            if (MessageBox.Show(this, "Restart Explorer now to apply it? (Otherwise it applies the next time you sign in.)", AppInfo.Name,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                UseWaitCursor = true; RegTools.RestartExplorer(); UseWaitCursor = false; Activate();
            }
        }
    }
}
