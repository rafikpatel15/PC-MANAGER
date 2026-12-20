// PC Manager - Built-in apps: the Windows (Store-type) apps of this account, such as Xbox, Clipchamp,
// News or Solitaire, which the Uninstaller's list doesn't show. Removing uses Remove-AppxPackage for
// this account only; every app can come back from the Microsoft Store ("Get it back" opens its page).
// Parts Windows needs (shell, Store, settings, sign-in, codecs, runtimes) and parts of desktop apps are never listed.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;

namespace PCManager
{
    sealed class AppxApp
    {
        public string Name, FullName, Family, Version, Folder, Kind, Display, Tip = "";
        public bool Suggested, Ticked;
        public long Size = -1;
    }

    static class BuiltIn
    {
        // Parts of Windows: never listed (removing them breaks Start, sign-in, settings or other apps).
        static readonly string[] KeepPrefixes =
        {
            "Microsoft.Windows.", "MicrosoftWindows.", "windows.", "Windows.", "Microsoft.AAD.", "Microsoft.AccountsControl", "Microsoft.Win32WebViewHost",
            "Microsoft.LockApp", "Microsoft.ECApp", "Microsoft.CredDialogHost", "Microsoft.XboxGameCallableUI", "NcsiUwpApp", "Microsoft.SecHealthUI",
            "Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.DesktopAppInstaller", "Microsoft.WindowsAppRuntime", "Microsoft.UI.Xaml",
            "Microsoft.VCLibs", "Microsoft.NET.", "Microsoft.Services.Store", "Microsoft.MicrosoftEdge", "Microsoft.WebMediaExtensions", "Microsoft.HEIFImageExtension",
            "Microsoft.HEVCVideoExtension", "Microsoft.VP9VideoExtensions", "Microsoft.WebpImageExtension", "Microsoft.AV1VideoExtension", "Microsoft.RawImageExtension",
            "Microsoft.MPEG2VideoExtension", "Microsoft.AVCEncoderVideoExtension", "Microsoft.DolbyAudioExtensions", "Microsoft.ApplicationCompatibilityEnhancements",
            "Microsoft.WidgetsPlatformRuntime", "Microsoft.OneDriveSync", "Microsoft.XboxIdentityProvider", "Microsoft.Xbox.TCUI", "MicrosoftCorporationII.WinAppRuntime",
            "Microsoft.LanguageExperiencePack", "Microsoft.Winget.", "Microsoft.WindowsTerminal", "Microsoft.StartExperiencesApp", "Microsoft.CommandPalette", "Microsoft.Ink."
        };
        // Real apps whose name starts like a part of Windows.
        static readonly string[] Allowed = { "Microsoft.Windows.Photos", "Microsoft.Windows.DevHome", "MicrosoftWindows.Client.WebExperience", "MicrosoftWindows.CrossDevice", "MicrosoftCorporationII.QuickAssist" };

        // Apps most people never open: "Tick suggested" ticks these.
        static readonly Dictionary<string, string> Often = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Microsoft.BingNews", "news feed" }, { "Microsoft.BingSearch", "Bing search app" }, { "Microsoft.BingFinance", "" }, { "Microsoft.BingSports", "" },
            { "Microsoft.GetHelp", "" }, { "Microsoft.Getstarted", "Tips" }, { "Microsoft.MicrosoftSolitaireCollection", "game with ads" },
            { "Microsoft.People", "" }, { "Microsoft.WindowsFeedbackHub", "" }, { "Microsoft.ZuneVideo", "Films & TV" }, { "Microsoft.MicrosoftOfficeHub", "Microsoft 365 ads" },
            { "Microsoft.PowerAutomateDesktop", "" }, { "Clipchamp.Clipchamp", "video editor" }, { "Microsoft.549981C3F5F10", "Cortana" },
            { "MicrosoftCorporationII.MicrosoftFamily", "" }, { "Microsoft.WindowsMaps", "" }, { "Microsoft.GamingApp", "Xbox app" },
            { "Microsoft.XboxGamingOverlay", "Game Bar" }, { "Microsoft.XboxSpeechToTextOverlay", "" }, { "Microsoft.YourPhone", "Phone Link" },
            { "Microsoft.windowscommunicationsapps", "old Mail and Calendar" }, { "Microsoft.SkypeApp", "" }, { "Microsoft.MixedReality.Portal", "" },
            { "Microsoft.Microsoft3DViewer", "" }, { "Microsoft.MSPaint", "Paint 3D" }, { "Microsoft.Wallet", "" }, { "Microsoft.Windows.DevHome", "" },
            { "Microsoft.Copilot", "" }, { "Microsoft.OneConnect", "" }, { "Microsoft.Messaging", "" }, { "Microsoft.Todos", "" },
            { "MicrosoftCorporationII.QuickAssist", "" }, { "MicrosoftWindows.Client.WebExperience", "Widgets" }, { "Microsoft.OutlookForWindows", "new Outlook" },
            { "MSTeams", "" }, { "MicrosoftTeams", "" }, { "Microsoft.MicrosoftJournal", "" }, { "Microsoft.Office.Sway", "" },
        };
        // Apps people use: shown with a note, never ticked by "Tick suggested".
        static readonly Dictionary<string, string> Useful = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Microsoft.Windows.Photos", "opens your pictures" }, { "Microsoft.WindowsCalculator", "" }, { "Microsoft.WindowsNotepad", "" },
            { "Microsoft.Paint", "" }, { "Microsoft.ScreenSketch", "Snipping Tool (Win+Shift+S)" }, { "Microsoft.ZuneMusic", "Media Player: plays music and video" },
            { "Microsoft.WindowsCamera", "" }, { "Microsoft.WindowsAlarms", "Clock: alarms and timers" }, { "Microsoft.MicrosoftStickyNotes", "" },
            { "Microsoft.WindowsSoundRecorder", "" }, { "Microsoft.BingWeather", "" },
        };

        static bool Hidden(string name)
        {
            if (Allowed.Any(a => name.Equals(a, StringComparison.OrdinalIgnoreCase))) return false;
            return KeepPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        }

        // Runs Windows PowerShell and returns its output (UTF-8).
        public static string Ps(string script, out string error)
        {
            error = null;
            var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " +
                Convert.ToBase64String(Encoding.Unicode.GetBytes("[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ProgressPreference='SilentlyContinue'; " + script)))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
            using (var p = Process.Start(psi))
            {
                var errTask = p.StandardError.ReadToEndAsync();
                string o = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                string e = errTask.Result.Trim();
                if (e.Length > 0) error = e;
                return o;
            }
        }

        public static List<AppxApp> List(out string error)
        {
            string text = Ps("Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and -not $_.IsResourcePackage } | " +
                "ForEach-Object { $_.Name + \"`t\" + $_.PackageFullName + \"`t\" + $_.PackageFamilyName + \"`t\" + $_.Version + \"`t\" + $_.InstallLocation + \"`t\" + $_.SignatureKind }", out error);
            var list = new List<AppxApp>();
            foreach (var line in text.Split('\n'))
            {
                var f = line.TrimEnd('\r').Split('\t');
                if (f.Length < 6 || Hidden(f[0])) continue;
                // Side-loaded packages are parts of desktop apps (Office, Edge, WinRAR...): they go with that app's own uninstaller.
                if (f[5] == "Developer" && !Allowed.Any(x => f[0].Equals(x, StringComparison.OrdinalIgnoreCase))) continue;
                var a = new AppxApp { Name = f[0], FullName = f[1], Family = f[2], Version = f[3], Folder = f[4], Kind = f[5] == "Store" ? "From the Store" : "Comes with Windows" };
                string tip;
                if (Often.TryGetValue(a.Name, out tip)) { a.Suggested = true; a.Tip = "Often not needed" + (tip.Length > 0 ? " (" + tip + ")" : ""); }
                else if (Useful.TryGetValue(a.Name, out tip)) a.Tip = "Useful" + (tip.Length > 0 ? ": " + tip : "");
                a.Display = DisplayName(a);
                list.Add(a);
            }
            // The same app can be installed for two architectures: list it once.
            return list.GroupBy(a => a.Family).Select(g => g.First()).OrderBy(a => a.Display, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // The name Start shows: from the app's manifest, through its resources when it is "ms-resource:...".
        static string DisplayName(AppxApp a)
        {
            try
            {
                string manifest = Path.Combine(a.Folder ?? "", "AppxManifest.xml");
                if (File.Exists(manifest))
                {
                    var doc = new XmlDocument();
                    doc.Load(manifest);
                    var node = doc.SelectSingleNode("//*[local-name()='Properties']/*[local-name()='DisplayName']");
                    string v = node == null ? "" : node.InnerText.Trim();
                    if (v.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                    {
                        string key = v.Substring("ms-resource:".Length);
                        var tries = key.StartsWith("//") ? new[] { "ms-resource:" + key }
                            : key.StartsWith("/") ? new[] { "ms-resource://" + a.Name + key }
                            : new[] { "ms-resource://" + a.Name + "/resources/" + key, "ms-resource://" + a.Name + "/" + key };
                        foreach (var t in tries)
                        {
                            var sb = new StringBuilder(512);
                            if (SHLoadIndirectString("@{" + a.FullName + "? " + t + "}", sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0) return sb.ToString();
                        }
                    }
                    else if (v.Length > 0) return v;
                }
            }
            catch (Exception ex) { Log.Error(ex); }
            // "Microsoft.WindowsFeedbackHub" -> "Windows Feedback Hub"
            string n = a.Name.Contains('.') ? a.Name.Substring(a.Name.LastIndexOf('.') + 1) : a.Name;
            var o = new StringBuilder();
            for (int i = 0; i < n.Length; i++) { if (i > 0 && char.IsUpper(n[i]) && char.IsLower(n[i - 1])) o.Append(' '); o.Append(n[i]); }
            return o.ToString();
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string source, StringBuilder outBuf, int cch, IntPtr reserved);

        public static long FolderSize(string dir)
        {
            long n = 0;
            try { foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories)) n += f.Length; }
            catch (UnauthorizedAccessException ex) { Log.Info("Built-in apps: size unknown, " + ex.Message); return -1; }
            catch (IOException ex) { Log.Info("Built-in apps: size unknown, " + ex.Message); return -1; }
            return n;
        }

        // Removes the apps for this account. Returns the ones that failed, with why.
        public static List<string> Remove(IEnumerable<AppxApp> apps)
        {
            var sb = new StringBuilder();
            foreach (var a in apps)
                sb.Append("try { Remove-AppxPackage -Package '" + a.FullName.Replace("'", "''") + "' -ErrorAction Stop } catch { '" + a.Display.Replace("'", "''") + ": ' + $_.Exception.Message.Split(\"`n\")[0] }\n");
            string err;
            string o = Ps(sb.ToString(), out err);
            var fails = o.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (err != null) Log.Info("Built-in apps: " + err);
            return fails;
        }
    }

    sealed class BuiltInAppsWindow : Form
    {
        static BuiltInAppsWindow instance;
        readonly ListView list = Ui.List("", "App", "Size", "Kind", "Note");
        readonly Button remove = Ui.Btn("Remove ticked", 120), suggest = Ui.Btn("Tick suggested", 120), untick = Ui.Btn("Untick all", 90),
            store = Ui.Btn("Get it back", 100), refresh = Ui.Btn("Refresh", 80);
        readonly Label footer = Ui.Text("", true);
        List<AppxApp> apps = new List<AppxApp>();
        bool busy, loaded;

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new BuiltInAppsWindow();
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
            if (!instance.loaded) instance.Load();
        }

        BuiltInAppsWindow()
        {
            Text = "Built-in apps - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(900, 560);
            MinimumSize = new Size(680, 360);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
            remove.BackColor = Theme.Selected; ((UiButton)remove).Accent = Ui.HRed;
            ((UiButton)suggest).Accent = Ui.HViolet;
            var bar = Ui.Bar();
            bar.Controls.AddRange(new Control[] { suggest, untick, remove, store, refresh });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 30, BackColor = Theme.Panel };
            footer.Location = new Point(14, 6);
            foot.Controls.Add(footer);
            list.MultiSelect = false;
            Controls.Add(Ui.Box(list, Ui.HViolet)); Controls.Add(foot); Controls.Add(bar);
            Ui.Fit(list, 34, 250, 80, 160, 320);

            list.MouseClick += (s, e) => { var h = list.HitTest(e.Location); if (h.Item != null && h.Item.SubItems.IndexOf(h.SubItem) == 0) Toggle(h.Item); };
            list.DoubleClick += delegate { if (list.SelectedItems.Count > 0) Toggle(list.SelectedItems[0]); };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Space && list.SelectedItems.Count > 0) { Toggle(list.SelectedItems[0]); e.Handled = true; } };
            suggest.Click += delegate { foreach (var a in apps) if (a.Suggested) a.Ticked = true; Fill(); };
            untick.Click += delegate { foreach (var a in apps) a.Ticked = false; Fill(); };
            refresh.Click += delegate { Load(); };
            remove.Click += delegate { RunRemove(); };
            store.Click += delegate
            {
                var a = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as AppxApp : null;
                try { Process.Start("ms-windows-store://pdp/?PFN=" + (a != null ? a.Family : "")); } catch (Exception ex) { Log.Error(ex); }
            };
            Fill();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        void Toggle(ListViewItem it) { var a = (AppxApp)it.Tag; a.Ticked = !a.Ticked; Fill(); }

        new void Load()
        {
            if (busy) return;
            busy = true; loaded = true; Fill();
            footer.Text = "Reading the apps...";
            var ticked = new HashSet<string>(apps.Where(a => a.Ticked).Select(a => a.Family));
            Task.Run(() =>
            {
                string err;
                var got = BuiltIn.List(out err);
                foreach (var a in got) a.Ticked = ticked.Contains(a.Family);
                return Tuple.Create(got, err);
            }).ContinueWith(t => After(() =>
            {
                busy = false;
                if (t.Exception != null) { Log.Error(t.Exception); footer.Text = "Couldn't read the apps: " + t.Exception.InnerException.Message; Fill(); return; }
                apps = t.Result.Item1;
                Fill();
                footer.Text = apps.Count + " apps (" + apps.Count(a => a.Suggested) + " often not needed). Tick the ones to remove; each comes back from the Microsoft Store.";
                Sizes();
            }));
        }

        void Sizes()
        {
            var todo = apps.ToList();
            Task.Run(() => { foreach (var a in todo) a.Size = BuiltIn.FolderSize(a.Folder); })
                .ContinueWith(t => After(() => { if (t.Exception != null) Log.Error(t.Exception); Fill(); }));
        }

        void Fill()
        {
            int sel = list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : -1;
            int top = list.TopItem != null ? list.TopItem.Index : 0;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var a in apps)
            {
                var it = new ListViewItem(a.Ticked ? "✓" : "") { Tag = a };
                it.SubItems.Add(a.Display);
                it.SubItems.Add(a.Size > 0 ? Fmt.Bytes(a.Size) : "");
                it.SubItems.Add(a.Kind);
                it.SubItems.Add(a.Tip);
                if (a.Suggested) { it.UseItemStyleForSubItems = false; it.SubItems[4].ForeColor = Theme.Amber; }
                list.Items.Add(it);
            }
            if (sel >= 0 && sel < list.Items.Count) list.Items[sel].Selected = true;
            list.EndUpdate();
            if (top > 0 && top < list.Items.Count) list.TopItem = list.Items[top];
            int n = apps.Count(a => a.Ticked);
            remove.Enabled = !busy && n > 0;
            remove.Text = n > 0 ? "Remove " + n : "Remove ticked";
            refresh.Enabled = suggest.Enabled = !busy;
        }

        void RunRemove()
        {
            var pick = apps.Where(a => a.Ticked).ToList();
            if (busy || pick.Count == 0) return;
            if (MessageBox.Show(this, "Remove " + pick.Count + " app" + (pick.Count == 1 ? "" : "s") + " for your account?\n\n" +
                    string.Join("\n", pick.Take(20).Select(a => "•  " + a.Display)) + (pick.Count > 20 ? "\n…and " + (pick.Count - 20) + " more" : "") +
                    "\n\nYou can get any of them back from the Microsoft Store.", "Remove apps", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            busy = true; Fill();
            footer.Text = "Removing " + pick.Count + "...";
            Task.Run(() => BuiltIn.Remove(pick)).ContinueWith(t => After(() =>
            {
                busy = false;
                if (t.Exception != null) { Log.Error(t.Exception); footer.Text = "Couldn't remove: " + t.Exception.InnerException.Message; Fill(); return; }
                var fails = t.Result;
                foreach (var a in pick) a.Ticked = false;
                Load();
                if (fails.Count > 0)
                    MessageBox.Show(this, "Some apps stayed:\n\n" + string.Join("\n", fails.Take(15)), "Remove apps", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }));
        }

        void After(Action a)
        {
            if (IsDisposed) return;
            try { BeginInvoke(a); } catch (InvalidOperationException ex) { Log.Error(ex); }
        }
    }
}
