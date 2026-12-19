// PC Manager - App updates: the installed apps that have a newer version, read from Windows' own winget
// ("winget upgrade"), with Update for the selected ones or all of them. winget does the downloading and
// installing; some installers ask for administrator rights, and Windows shows its usual prompt for those.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PCManager
{
    static class Winget
    {
        public sealed class Pkg { public string Name, Id, Version, Available, Source; }

        public static string Exe
        {
            get
            {
                string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
                return File.Exists(p) ? p : "winget.exe";
            }
        }

        public static bool Installed
        {
            get
            {
                try { using (var p = Start("--version")) { p.WaitForExit(15000); return p.HasExited && p.ExitCode == 0; } }
                catch (Exception) { return false; }
            }
        }

        static Process Start(string args)
        {
            var si = new ProcessStartInfo(Exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            return Process.Start(si);
        }

        // A line as the console would show it: winget redraws its spinner with \r.
        static string Clean(string line)
        {
            if (line == null) return "";
            int r = line.LastIndexOf('\r');
            return (r >= 0 ? line.Substring(r + 1) : line).TrimEnd();
        }

        // The apps with an update. Throws when winget fails.
        public static List<Pkg> Upgradable()
        {
            string text;
            int code;
            using (var p = Start("upgrade --accept-source-agreements --disable-interactivity"))
            {
                var err = p.StandardError.ReadToEndAsync();
                text = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                code = p.ExitCode;
                if (text.Trim().Length == 0) text = err.Result;
            }
            var lines = text.Replace("\r\n", "\n").Split('\n').Select(Clean).ToList();
            var list = new List<Pkg>();
            for (int i = 0; i + 1 < lines.Count; i++)
            {
                string h = lines[i];
                int id = h.IndexOf(" Id ", StringComparison.Ordinal), ver = h.IndexOf(" Version ", StringComparison.Ordinal),
                    av = h.IndexOf(" Available", StringComparison.Ordinal), src = h.IndexOf(" Source", StringComparison.Ordinal);
                if (!h.StartsWith("Name") || id < 0 || ver < 0 || av < 0 || !lines[i + 1].StartsWith("---")) continue;
                id++; ver++; av++; src = src < 0 ? -1 : src + 1;
                for (int j = i + 2; j < lines.Count; j++)
                {
                    string l = lines[j];
                    if (l.Length <= av || l.StartsWith("---")) break; // "11 upgrades available." and the like
                    var pkg = new Pkg
                    {
                        Name = Cut(l, 0, id), Id = Cut(l, id, ver), Version = Cut(l, ver, av),
                        Available = Cut(l, av, src), Source = src < 0 ? "" : Cut(l, src, -1),
                    };
                    if (pkg.Id.Length > 0 && pkg.Id.IndexOf(' ') < 0) list.Add(pkg);
                }
                i += 1;
            }
            if (list.Count == 0 && code != 0 && !text.Contains("No installed package") && !text.Contains("No available upgrade"))
                throw new Exception("winget did not answer (code 0x" + code.ToString("X8") + ").");
            return list;
        }

        static string Cut(string s, int from, int to)
        {
            if (from >= s.Length) return "";
            int end = to < 0 || to > s.Length ? s.Length : to;
            return s.Substring(from, end - from).Trim();
        }

        // Runs one update, sending its readable output lines to log. Returns winget's exit code.
        public static int Update(string id, Action<string> log)
        {
            using (var p = Start("upgrade --id \"" + id + "\" --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity"))
            {
                DataReceivedEventHandler h = (s, e) =>
                {
                    string l = Clean(e.Data);
                    if (l.Length == 0 || l.Trim().Length <= 1 || l.IndexOf('█') >= 0 || l.IndexOf('▒') >= 0) return; // spinner, progress bar
                    log(l.Trim());
                };
                p.OutputDataReceived += h;
                p.ErrorDataReceived += h;
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                return p.ExitCode;
            }
        }
    }

    sealed class AppUpdatesWindow : Form
    {
        static AppUpdatesWindow instance;
        readonly ListView list = Ui.List("App", "Installed", "New version", "Id");
        readonly TextBox log = new TextBox
        {
            Dock = DockStyle.Bottom, Height = 130, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true,
            BackColor = Theme.Card, ForeColor = Theme.Muted, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 9F),
        };
        readonly Label footer = Ui.Text("", true);
        readonly Button check = Ui.Btn("Check again", 100), one = Ui.Btn("Update selected", 120), all = Ui.Btn("Update all", 92), stop = Ui.Btn("Stop after this one", 140);
        List<Winget.Pkg> pkgs = new List<Winget.Pkg>();
        bool busy, stopAsked;

        MonitorApp app;

        public static void ShowWindow(MonitorApp app)
        {
            bool fresh = instance == null || instance.IsDisposed;
            if (fresh) instance = new AppUpdatesWindow();
            instance.app = app;
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
            instance.BringToFront();
            if (fresh) instance.Check();
        }

        AppUpdatesWindow()
        {
            Text = "App updates - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(780, 520);
            MinimumSize = new Size(560, 340);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { PCManager.Log.Error(logEx); }

            var bar = Ui.Bar();
            stop.Visible = false;
            bar.Controls.AddRange(new Control[] { check, one, all, stop });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 26, BackColor = Theme.Panel };
            footer.Location = new Point(14, 5);
            foot.Controls.Add(footer);
            var gap = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.Track };
            Controls.Add(Ui.Box(list, Ui.HCyan)); Controls.Add(Ui.Box(log, Ui.HGray)); Controls.Add(foot); Controls.Add(bar);
            Ui.Fit(list, 300, 120, 120, 200);

            check.Click += delegate { Check(); };
            one.Click += delegate { RunUpdates(list.SelectedItems.Cast<ListViewItem>().Select(i => (Winget.Pkg)i.Tag).ToList()); };
            all.Click += delegate
            {
                if (pkgs.Count == 0) return;
                if (MessageBox.Show(this, "Update all " + pkgs.Count + " apps now?\nClose the apps first; some installers ask for administrator rights.",
                        "App updates", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) RunUpdates(pkgs.ToList());
            };
            list.DoubleClick += delegate { if (!busy && list.SelectedItems.Count > 0) one.PerformClick(); };
            stop.Click += delegate { stopAsked = true; stop.Enabled = false; Log("Stopping after the current app..."); };
            FormClosing += (s, e) =>
            {
                if (busy && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } // keep going in the background
            };
            UpdateButtons();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        void Log(string line)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { try { BeginInvoke(new Action<string>(Log), line); } catch (InvalidOperationException logEx) { PCManager.Log.Error(logEx); } return; }
            if (log.TextLength > 60000) log.Text = log.Text.Substring(log.TextLength - 30000);
            log.AppendText((log.TextLength > 0 ? Environment.NewLine : "") + line);
        }

        void UI(Action a) { if (IsDisposed) return; try { BeginInvoke(a); } catch (InvalidOperationException logEx) { PCManager.Log.Error(logEx); } }

        void UpdateButtons()
        {
            check.Enabled = !busy;
            one.Enabled = !busy && pkgs.Count > 0;
            all.Enabled = !busy && pkgs.Count > 0;
            stop.Visible = busy;
        }

        void Check()
        {
            if (busy) return;
            busy = true; UpdateButtons();
            footer.Text = "Asking winget for updates... (this can take half a minute)";
            Task.Run(() =>
            {
                if (!Winget.Installed) throw new Exception("winget (App Installer) is not on this PC. Get \"App Installer\" from the Microsoft Store, then try again.");
                return Winget.Upgradable();
            }).ContinueWith(t => UI(() =>
            {
                busy = false;
                if (t.IsFaulted) { pkgs = new List<Winget.Pkg>(); Fill(); footer.Text = t.Exception.GetBaseException().Message; UpdateButtons(); return; }
                pkgs = t.Result;
                Fill();
                footer.Text = pkgs.Count == 0 ? "Everything is up to date." : pkgs.Count + (pkgs.Count == 1 ? " app has" : " apps have") + " an update. Select some and press Update selected, or Update all.";
                UpdateButtons();
            }));
        }

        void Fill()
        {
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var p in pkgs)
            {
                var it = new ListViewItem(p.Name) { Tag = p };
                it.SubItems.Add(p.Version);
                it.SubItems.Add(p.Available);
                it.SubItems.Add(p.Id);
                list.Items.Add(it);
            }
            list.EndUpdate();
        }

        void RunUpdates(List<Winget.Pkg> todo)
        {
            if (busy || todo.Count == 0) return;
            busy = true; stopAsked = false; stop.Enabled = true; UpdateButtons();
            Task.Run(() =>
            {
                int ok = 0, failed = 0, n = 0;
                foreach (var p in todo)
                {
                    if (stopAsked) break;
                    n++;
                    UI(() => footer.Text = "Updating " + p.Name + " (" + n + " of " + todo.Count + ")...");
                    Log("== " + p.Name + " " + p.Version + " -> " + p.Available);
                    int code;
                    try { code = Winget.Update(p.Id, Log); }
                    catch (Exception ex) { Log(ex.Message); code = -1; }
                    if (code == 0) { ok++; Log("Done."); }
                    else { failed++; Log("Not updated (winget code 0x" + code.ToString("X8") + ")."); }
                }
                return Tuple.Create(ok, failed);
            }).ContinueWith(t => UI(() =>
            {
                busy = false; UpdateButtons();
                string msg = t.IsFaulted ? "Update stopped: " + t.Exception.GetBaseException().Message
                    : t.Result.Item1 + " updated" + (t.Result.Item2 > 0 ? ", " + t.Result.Item2 + " not updated (see the log)" : "") + ".";
                Log(msg);
                if (!Visible && app != null) app.Inform("App updates", msg);
                Check();
            }));
        }
    }
}
