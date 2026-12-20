// PC Manager - Privacy: switches for what Windows shares and shows (advertising ID, tips and ads,
// Copilot, Recall, Bing in Start search, activity history...). Each is a few documented registry
// settings; "On" means the private choice is set, "Off" puts Windows' own default back (the undo).
// Settings for all users (HKLM) are written in one elevated reg.exe run, so Windows asks once.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PCManager
{
    sealed class PrivacyTweak
    {
        public string Name, About;
        public bool Recommended = true, Explorer; // Explorer: shows after Explorer restarts
        // Key (full name), value name, the private value, Windows' default (null = the value is absent).
        public List<Tuple<string, string, int, int?>> Values = new List<Tuple<string, string, int, int?>>();
        public bool NeedsAdmin { get { return Values.Any(v => v.Item1.StartsWith("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase)); } }

        public PrivacyTweak V(string key, string name, int on, int? off) { Values.Add(Tuple.Create(key, name, on, off)); return this; }

        public bool IsOn
        {
            get
            {
                foreach (var v in Values)
                {
                    int? now = Read(v.Item1, v.Item2);
                    if (now != v.Item3) return false;
                }
                return true;
            }
        }

        static int? Read(string fullKey, string name)
        {
            try
            {
                int s = fullKey.IndexOf('\\');
                var hive = fullKey.StartsWith("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase) ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
                using (var k = RegTools.Root(hive).OpenSubKey(fullKey.Substring(s + 1)))
                {
                    var o = k == null ? null : k.GetValue(name);
                    return o is int ? (int?)(int)o : null;
                }
            }
            catch (Exception ex) { Log.Error(ex); return null; }
        }

        public void Write(RegTools.Change c, bool on)
        {
            foreach (var v in Values)
            {
                int? want = on ? v.Item3 : v.Item4;
                string line = "\"" + RegTools.Esc(v.Item2) + "\"=" + (want.HasValue ? "dword:" + want.Value.ToString("x8") : "-");
                c.Raw(v.Item1, "[" + v.Item1 + "]\r\n" + line + "\r\n\r\n");
            }
        }
    }

    static class Privacy
    {
        const string CU = @"HKEY_CURRENT_USER\Software\", LM = @"HKEY_LOCAL_MACHINE\SOFTWARE\";
        const string CDM = CU + @"Microsoft\Windows\CurrentVersion\ContentDeliveryManager", Adv = CU + @"Microsoft\Windows\CurrentVersion\Explorer\Advanced";

        public static List<PrivacyTweak> All()
        {
            var list = new List<PrivacyTweak>();
            Func<string, string, PrivacyTweak> add = (name, about) => { var t = new PrivacyTweak { Name = name, About = about }; list.Add(t); return t; };
            add("No advertising ID", "Apps can't use an ID to show you personalised ads")
                .V(CU + @"Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, 1);
            add("No tips, ads and suggestions", "Start, Settings, lock screen tips and app suggestions; no apps installed silently")
                .V(CDM, "SubscribedContent-338388Enabled", 0, 1).V(CDM, "SubscribedContent-338389Enabled", 0, 1).V(CDM, "SubscribedContent-338393Enabled", 0, 1)
                .V(CDM, "SubscribedContent-353694Enabled", 0, 1).V(CDM, "SubscribedContent-353696Enabled", 0, 1).V(CDM, "SubscribedContent-310093Enabled", 0, 1)
                .V(CDM, "SystemPaneSuggestionsEnabled", 0, 1).V(CDM, "SoftLandingEnabled", 0, 1).V(CDM, "SilentInstalledAppsEnabled", 0, 1)
                .V(CDM, "RotatingLockScreenOverlayEnabled", 0, 1);
            add("No tailored experiences", "Microsoft doesn't use your diagnostic data for tips and offers")
                .V(CU + @"Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, 1);
            add("No ads in File Explorer", "No OneDrive and Microsoft 365 offers in Explorer")
                .V(Adv, "ShowSyncProviderNotifications", 0, 1).Explorer = true;
            add("Don't track app launches", "Start and search don't keep a list of the apps you open")
                .V(Adv, "Start_TrackProgs", 0, 1).Recommended = false;
            add("Websites can't read my languages", "Sites don't get your list of languages")
                .V(@"HKEY_CURRENT_USER\Control Panel\International\User Profile", "HttpAcceptLanguageOptOut", 1, null);
            add("No Bing results in Start search", "Start searches your PC only, not the web")
                .V(CU + @"Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, null).Explorer = true;
            var copilot = add("Copilot off", "Turns off Windows Copilot and its taskbar button");
            copilot.V(CU + @"Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, null).V(Adv, "ShowCopilotButton", 0, 1);
            copilot.Explorer = true;
            add("Recall off", "Windows doesn't save snapshots of your screen (Copilot+ PCs)")
                .V(CU + @"Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1, null);
            add("No inking and typing data", "Windows doesn't collect what you type and write to learn from it")
                .V(CU + @"Microsoft\InputPersonalization", "RestrictImplicitInkCollection", 1, 0).V(CU + @"Microsoft\InputPersonalization", "RestrictImplicitTextCollection", 1, 0)
                .V(CU + @"Microsoft\InputPersonalization\TrainedDataStore", "HarvestContacts", 0, 1).V(CU + @"Microsoft\Personalization\Settings", "AcceptedPrivacyPolicy", 0, 1);
            add("No feedback requests", "Windows doesn't ask how it's doing")
                .V(CU + @"Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0, null);
            add("No activity history", "Windows doesn't keep or upload a history of what you do (all users)")
                .V(LM + @"Policies\Microsoft\Windows\System", "PublishUserActivities", 0, null).V(LM + @"Policies\Microsoft\Windows\System", "UploadUserActivities", 0, null);
            add("Least diagnostic data", "Only the required diagnostic data goes to Microsoft (all users)")
                .V(LM + @"Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0, null);
            var news = add("No news in Widgets", "The Widgets board shows no news feed (all users)");
            news.V(LM + @"Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0, null);
            news.Recommended = false;
            return list;
        }

        // Turns tweaks on or off together; returns null when done, else why not.
        public static string Set(IEnumerable<PrivacyTweak> tweaks, bool on)
        {
            var c = new RegTools.Change();
            foreach (var t in tweaks) t.Write(c, on);
            return c.Empty ? null : RegTools.Apply(c);
        }
    }

    sealed class PrivacyWindow : Form
    {
        static PrivacyWindow instance;
        readonly ListView list = Ui.List("", "Setting", "Private", "For", "What it does");
        readonly Button on = Ui.Btn("Turn on", 80), off = Ui.Btn("Turn off", 80), recommended = Ui.Btn("Turn on recommended", 160), explorer = Ui.Btn("Restart Explorer", 130);
        readonly Label footer = Ui.Text("", true);
        readonly List<PrivacyTweak> tweaks = Privacy.All();

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new PrivacyWindow();
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
            instance.Fill();
        }

        PrivacyWindow()
        {
            Text = "Privacy - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(940, 560);
            MinimumSize = new Size(700, 360);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
            recommended.BackColor = Theme.Selected; ((UiButton)recommended).Accent = Ui.HTeal;
            ((UiButton)on).Accent = Ui.HGreen; ((UiButton)off).Accent = Ui.HOrange;
            var bar = Ui.Bar();
            bar.Controls.AddRange(new Control[] { recommended, on, off, explorer });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 30, BackColor = Theme.Panel };
            footer.Location = new Point(14, 6);
            foot.Controls.Add(footer);
            Controls.Add(Ui.Box(list, Ui.HTeal)); Controls.Add(foot); Controls.Add(bar);
            Ui.Fit(list, 34, 260, 70, 80, 400);

            // The tick column turns a setting on or off at once.
            list.MouseClick += (s, e) =>
            {
                var h = list.HitTest(e.Location);
                if (h.Item == null || h.Item.SubItems.IndexOf(h.SubItem) != 0) return;
                var t = (PrivacyTweak)h.Item.Tag;
                Apply(new[] { t }, !t.IsOn);
            };
            on.Click += delegate { Apply(Picked(), true); };
            off.Click += delegate { Apply(Picked(), false); };
            recommended.Click += delegate { Apply(tweaks.Where(t => t.Recommended && !t.IsOn).ToList(), true); };
            explorer.Click += delegate { RegTools.RestartExplorer(); footer.Text = "Explorer restarted."; };
            Fill();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        List<PrivacyTweak> Picked() { return list.SelectedItems.Cast<ListViewItem>().Select(i => (PrivacyTweak)i.Tag).ToList(); }

        void Apply(IList<PrivacyTweak> pick, bool turnOn)
        {
            if (pick.Count == 0) { footer.Text = turnOn ? "Everything recommended is already on." : "Pick a setting first."; return; }
            string err = Privacy.Set(pick, turnOn);
            Fill();
            bool restart = pick.Any(t => t.Explorer);
            footer.Text = err != null ? err
                : (turnOn ? "Turned on: " : "Back to Windows' default: ") + string.Join(", ", pick.Select(t => t.Name)) + "." +
                  (restart ? " Press Restart Explorer (or sign out) to see it." : "");
        }

        void Fill()
        {
            var keep = new HashSet<PrivacyTweak>(Picked());
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var t in tweaks)
            {
                bool isOn = t.IsOn;
                var it = new ListViewItem(isOn ? "✓" : "") { Tag = t, Selected = keep.Contains(t) };
                it.SubItems.Add(t.Name + (t.Recommended ? "" : "  (optional)"));
                it.SubItems.Add(isOn ? "On" : "Off");
                it.SubItems.Add(t.NeedsAdmin ? "All users" : "You");
                it.SubItems.Add(t.About);
                list.Items.Add(it);
            }
            list.EndUpdate();
            int n = tweaks.Count(t => t.IsOn);
            footer.Text = n + " of " + tweaks.Count + " are on. Click the box at the left of a row to switch it; Off puts Windows' own setting back. \"All users\" ones ask for administrator permission.";
        }
    }
}
