using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PCManager
{
    // MonitorApp's --snapshot run (every face, pop-out and window drawn to PNG with made-up data)
    // and the PCM_BENCH timing of the Full face. Moved out of App.cs on 2026-12-28; nothing here
    // runs in a normal start.
    partial class MonitorApp
    {
        // ---- snapshot -------------------------------------------------------
        // Waits (up to 25 s) for the CPU readings, the weather and the calendars, then draws the
        // widget and both drawers to PNG files in the folder and exits.
        void RunSnapshot()
        {
            var watch = Stopwatch.StartNew();
            var poll = new System.Windows.Forms.Timer { Interval = 500 };
            poll.Tick += delegate
            {
                bool weather = !Settings.HasWeatherPlace || Data.Weather != null || Data.WeatherError != null;
                if (!(Data.Ready && Data.CpuHistory.Count >= 8 && weather) && watch.Elapsed.TotalSeconds < 25) return;
                poll.Stop();
                try
                {
                    Directory.CreateDirectory(snapshotDir);
                    SnapDownloads();
                    SnapFull();
                    foreach (int px in new[] { 16, 32, 64 }) Save(TrayArt.Draw(px), "tray-" + px + ".png");
                    using (var small = TrayArt.Draw(16)) Save(TrayArt.Enlarge(small, 8), "tray-16-x8.png");
                    calDrawer.ShowDay(DateTime.Today);
                    Save(calDrawer.DrawForSnapshot(PopupK), "calendar.png");
                    Save(wxDrawer.DrawForSnapshot(PopupK), "weather.png");
                    netDrawer.PublicAddress = PublicIp.Get() ?? "Not available";
                    Save(netDrawer.DrawForSnapshot(PopupK), "network.png");
                    netDrawer.ShowBacks(true);
                    Save(netDrawer.DrawForSnapshot(PopupK), "network-flipped.png");
                    netDrawer.ShowBacks(false);
                    Save(sysDrawer.DrawForSnapshot(PopupK), "system.png");
                    // The same pop-outs as the Full monitor opens them (they leave out what its cards already show).
                    var layoutWas = Settings.Layout;
                    Settings.Layout = FaceLayout.Full;
                    Save(sysDrawer.DrawForSnapshot(PopupK), "system-full.png");
                    Save(netDrawer.DrawForSnapshot(PopupK), "network-full.png");
                    Save(wxDrawer.DrawForSnapshot(PopupK), "weather-full.png");
                    Settings.Layout = layoutWas;
                    toolsDrawer.Preview();
                    Save(toolsDrawer.DrawForSnapshot(PopupK), "tools.png");
                    SnapshotTaskbar();
                    todayDrawer.Preview = SampleDay();
                    Save(todayDrawer.DrawForSnapshot(PopupK), "today.png");
                    todayDrawer.ShowTab(2);
                    Save(todayDrawer.DrawForSnapshot(PopupK), "today-week.png");
                    todayDrawer.ShowTab(0);
                    todayDrawer.Preview = null;
                    // The Speakers pop-out: casting to a made-up speaker, then idle.
                    spkDrawer.Preview = new List<CastDevice>
                    {
                        new CastDevice { Id = "fake", Name = "Living Room speaker", Model = "Google Nest Audio", Port = 8009 },
                        new CastDevice { Id = "k", Name = "Kitchen", Model = "Google Nest Mini", Port = 8009 },
                        new CastDevice { Id = "g", Name = "Whole house", Model = "Google Cast Group", Port = 8009 },
                    };
                    // Made-up apps for App volume (no real program's icon is read: Path is null).
                    spkDrawer.PreviewApps = new List<AppVolume>
                    {
                        new AppVolume { Key = "c", Name = "Google Chrome", Active = true, Volume = 0.8f },
                        new AppVolume { Key = "p", Name = "PC Manager", Active = true, Volume = 1f },
                        new AppVolume { Key = "s", Name = "Spotify", Volume = 0.45f, Muted = true },
                        new AppVolume { Key = "*system", Name = "System sounds", System = true, Volume = 0.6f },
                    };
                    Caster.FakeForSnapshot("Living Room speaker", CastState.Casting, null);
                    Caster.Volume = 0.62; Caster.Lag = 1.2;
                    Save(spkDrawer.DrawForSnapshot(PopupK), "speakers.png");
                    full.Render();
                    Save(full.Snapshot(), "full-casting.png");
                    Caster.FakeForSnapshot(null, CastState.Idle, null);
                    Caster.Volume = -1; Caster.Lag = -1;
                    Save(spkDrawer.DrawForSnapshot(PopupK), "speakers-idle.png");
                    spkDrawer.Preview = null;
                    spkDrawer.PreviewApps = null;
                    // The real apps with sound (read only, nothing set), to check the session reading.
                    File.WriteAllLines(Path.Combine(snapshotDir, "app-volumes.txt"), AppVolumes.Read().Select(a =>
                        a.Name + " | " + Fmt.Percent(a.Volume) + (a.Muted ? " muted" : "") + (a.Active ? " playing" : "") + " | " + (a.Path ?? "system") + " | " + (a.Icon != null ? "icon" : "no icon")));
                    // The Downloads pop-out with nothing in the list (with made-up downloads: SnapDownloads).
                    Save(dlDrawer.DrawForSnapshot(PopupK), "downloads-empty.png");
                    // The settings window's General and Tools tabs, drawn off screen.
                    using (var sf = new SettingsForm(this) { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false })
                    {
                        sf.Show();
                        string[] tabNames = { "general", "mini", "weather-calendar", "downloads", "alerts", "tools", "about" };
                        for (int t = 0; t < tabNames.Length; t++)
                        {
                            sf.ShowTab(t);
                            Application.DoEvents();
                            using (var b = new Bitmap(sf.Width, sf.Height))
                            {
                                sf.DrawToBitmap(b, new Rectangle(Point.Empty, sf.Size));
                                Save((Bitmap)b.Clone(), "settings-" + tabNames[t] + ".png");
                            }
                        }
                        sf.Close();
                    }
                    SnapPlayer();
                    Save(PowerPanel.Snapshot(PopupK, -1), "power.png");
                    Save(PowerPanel.Snapshot(PopupK, 2), "power-confirm.png");
                    // A power timer running (read-only: never saved): the panel and the Full pill.
                    PowerTimer.Set("shutdown", DateTime.Now.Add(new TimeSpan(1, 24, 37)));
                    Save(PowerPanel.Snapshot(PopupK, -1), "power-timer-on.png");
                    full.Render();
                    Save(full.Snapshot(), "full-power-timer.png");
                    PowerTimer.Cancel();
                    File.WriteAllText(Path.Combine(snapshotDir, "info.txt"),
                        "Migration: " + Migration.Report + "\r\n" +
                        "Calendar entries: " + Calendar.Items.Count + "\r\n" +
                        "Weather: " + (Data.Weather != null ? Fmt.Temp(Data.Weather.Temp) + " " + WeatherService.Describe(Data.Weather.Code) + ", " + Data.Weather.Hours.Count + " hours, " + Data.Weather.Days.Count + " days, " + Data.Weather.Alerts.Count + " alerts" : Data.WeatherError) + "\r\n" +
                        "Volume: " + (Data.Audio.Available ? Math.Round(Data.Audio.Volume * 100) + "%" + (Data.Audio.Muted ? " (muted)" : "") + " on " + Data.Audio.DeviceName : "no output device") + "\r\n" +
                        "Holidays: " + Settings.HolidayCountryOrDefault + "-" + Settings.HolidayRegionOrDefault + "\r\n" +
                        "Busiest app (last 2 s): " + BusiestApp() + "\r\n" +
                        "App in front: " + Foreground.Name() + "\r\n");
                }
                catch (Exception ex) { File.WriteAllText(Path.Combine(snapshotDir, "error.txt"), ex.ToString()); }
                int benchSeconds;
                if (int.TryParse(Environment.GetEnvironmentVariable("PCM_BENCH"), out benchSeconds) && benchSeconds > 0)
                {
                    RunFullBench(benchSeconds, ExitThread);
                }
                else ExitThread();
            };
            poll.Start();
            // Sampling runs on the normal timer once the CPU counters are ready.
        }

        // Made-up downloads (nothing is fetched or saved): the Downloads pop-out, the Full face downloading and the three tabs of the main window.
        void SnapDownloads()
        {
            PCManager.Downloads.AppPaths.Data = Path.Combine(snapshotDir, "profile");
            Downloads = new PCManager.Downloads.DownloadManager(new PCManager.Downloads.Settings(), new PCManager.Downloads.HostRules());
            Bridge = new Bridge(Post);
            var D = PCManager.Downloads.Status.Downloading;
            Func<string, string, long, long, PCManager.Downloads.Status, double, PCManager.Downloads.DownloadItem> mk = (name, cat, size, done, st, speed) =>
                new PCManager.Downloads.DownloadItem { FileName = name, Folder = @"C:\Downloads", Category = cat, Size = size, Done = done, Status = st, Speed = speed, Url = "https://example.com/" + name, Resumable = true, Connections = 8 };
            Downloads.Items.Add(mk("Ubuntu-24.04-desktop-amd64.iso", "Compressed", 6000000000L, 2700000000L, D, 3400000));
            var lecture = mk("Lecture 12 - Operating systems.mp4", "Video", 840000000L, 300000000L, D, 1800000);
            lecture.PageUrl = "https://university.edu/courses/os/lecture-12";
            Downloads.Items.Add(lecture);
            Downloads.Items.Add(mk("Report-2026.pdf", "Documents", 4200000L, 4200000L, PCManager.Downloads.Status.Completed, 0));
            Downloads.Items.Add(mk("setup-tools.zip", "Compressed", 90000000L, 21000000L, PCManager.Downloads.Status.Paused, 0));
            var bad = mk("old-link.rar", "Compressed", 50000000L, 0, PCManager.Downloads.Status.Failed, 0);
            bad.Error = "HTTP error (403)";
            Downloads.Items.Add(bad);
            // Made-up history, in the snapshot's own profile folder.
            PCManager.Downloads.DownloadHistory.Clear();
            string[,] past = { { "Report-2026.pdf", "https://example.com/reports" }, { "Lecture 11 - Memory.mp4", "https://university.edu/course" }, { "vlc-3.0.21-win64.exe", "https://videolan.org/vlc" }, { "Holiday photos.zip", "https://drive.example.net/share" } };
            for (int i = past.GetLength(0) - 1; i >= 0; i--)
                PCManager.Downloads.DownloadHistory.Add(new PCManager.Downloads.DownloadItem { FileName = past[i, 0], Url = "https://cdn.example.com/f", PageUrl = past[i, 1], FinishedUtc = DateTime.UtcNow.AddHours(-5 * i - 1) });
            Save(dlDrawer.DrawForSnapshot(PopupK), "downloads.png");
            full.Render();
            Save(full.Snapshot(), "full-downloading.png");
            ManagerForm.Snap(this, snapshotDir);
            Caster.FakeForSnapshot(null, CastState.Idle, null);
            Downloads.Items.Clear();
        }

        // The player's pop-out and its three tabs. With PCM_SNAPMUSIC set to a folder, its files
        // are played (silently: the snapshot never makes a sound) first.
        void SnapPlayer()
        {
            Save(playerDrawer.Snap(0, PopupK), "player-empty.png");
            string dir = Environment.GetEnvironmentVariable("PCM_SNAPMUSIC");
            if (dir == null || !Directory.Exists(dir)) return;
            Player.Silent = true;
            Player.Add(Directory.GetFiles(dir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            var until = DateTime.Now.AddSeconds(2);
            while (DateTime.Now < until) { Application.DoEvents(); Thread.Sleep(15); }
            Save(playerDrawer.Snap(0, PopupK), "player.png");
            Save(playerDrawer.Snap(1, PopupK), "player-library.png");
            Save(playerDrawer.Snap(2, PopupK), "player-sound.png");
            for (int i = 0; i < 8; i++) { full.Render(); Thread.Sleep(40); } // the spectrum's bars rise
            Save(full.Snapshot(), "full-music.png");
        }

        // The Full face: as it is now, then with a made-up track playing (the meter mid-beat),
        // muted, paused with a long title, and with nothing loaded; then its weather card in each
        // kind of weather, made up for the picture only (two moments of the rain, to see it fall).
        // Nothing on the PC is changed.
        void SnapFull()
        {
            var a = Data.Audio;
            full.Render();
            Save(full.Snapshot(), "full.png");
            float v = a.Available ? Math.Max(0.3f, a.Volume) : 0;
            Player.FakeForSnapshot("Tum Hi Ho", "Arijit Singh", PlayState.Playing);
            a.Level = 0.62f * v; a.PeakHold = 0.8f * v; a.Beat = 0.7f;
            full.Preview(true, -1, false);
            Save(full.Snapshot(), "full-playing.png");
            full.Preview(false, -1, true);
            Save(full.Snapshot(), "full-muted.png");
            a.ResetMeter();
            Player.FakeForSnapshot("Channa Mereya (From \"Ae Dil Hai Mushkil\") - Extended Version", "Arijit Singh, Pritam", PlayState.Paused);
            full.Preview(false, -1, false);
            Save(full.Snapshot(), "full-paused-long.png");
            Player.FakeForSnapshot(null, null, PlayState.Stopped);
            full.Render();
            Save(full.Snapshot(), "full-empty.png");
            Player.EndFake();

            string city = Settings.WeatherName.Length > 0 ? Settings.WeatherName : "Toronto";
            var skies = new[]
            {
                new { Name = "rain", Code = 63, Day = true }, new { Name = "drizzle", Code = 53, Day = true }, new { Name = "snow", Code = 73, Day = true },
                new { Name = "storm", Code = 95, Day = true }, new { Name = "sun", Code = 0, Day = true }, new { Name = "clouds", Code = 2, Day = true },
                new { Name = "overcast", Code = 3, Day = true }, new { Name = "night", Code = 0, Day = false },
            };
            foreach (var s in skies)
            {
                full.PreviewWeather(FakeWeather(s.Code, s.Day), city, s.Code == 95 ? 0.05 : 12.0);
                Save(full.Snapshot(), "full-sky-" + s.Name + ".png");
            }
            full.PreviewWeather(FakeWeather(63, true), city, 12.25);
            Save(full.Snapshot(), "full-sky-rain-2.png");
            // The badges by the city, as on the Mini face's card: a warning, a watch, rain on the way.
            var warn = FakeWeather(71, true);
            warn.Alerts.Add(new WeatherAlert { Title = "Snowfall warning", Level = 2 });
            full.PreviewWeather(warn, city, 12.0);
            Save(full.Snapshot(), "full-sky-alert.png");
            var watch = FakeWeather(2, true);
            watch.Alerts.Add(new WeatherAlert { Title = "Heat watch", Level = 1 });
            full.PreviewWeather(watch, city, 12.0);
            Save(full.Snapshot(), "full-sky-watch.png");
            var soon = FakeWeather(3, true);
            soon.RainSoon = "Rain around 3 PM";
            full.PreviewWeather(soon, city, 12.0);
            Save(full.Snapshot(), "full-sky-rainsoon.png");
            full.PreviewWeather(null, null, -1);
        }

        // Made-up weather for the snapshots: the code and day or night, with five hours after it.
        static WeatherNow FakeWeather(int code, bool day)
        {
            var w = new WeatherNow { Temp = day ? 14 : 6, High = 16, Low = 4, Code = code, IsDay = day, Fetched = DateTime.Now };
            var hour = DateTime.Today.AddHours(DateTime.Now.Hour);
            for (int i = 0; i < 6; i++)
                w.Hours.Add(new WeatherHour { Time = hour.AddHours(i), Temp = (day ? 14 : 6) - i, Code = i < 3 ? code : 3, IsDay = day });
            return w;
        }

        // PCM_BENCH (after the Mini run): the Full face off screen, timed as it would run: silent
        // with no weather moving; silent with the weather animating (made-up rain); with the meter
        // animating on a made-up beat and a made-up track "playing" (the spectrum's area redraws
        // too); and both at once. Writes bench-full.txt. Nothing on the PC is changed.
        void RunFullBench(int seconds, Action done)
        {
            var a = Data.Audio;
            var report = new StringBuilder();
            var proc = Process.GetCurrentProcess();
            var clock2 = Stopwatch.StartNew();
            var before = Settings.Layout;
            Settings.Layout = FaceLayout.Full; // read-only in snapshot mode: never saved
            full.Location = new Point(-6000, -6000);
            full.Show();
            full.PreviewWeather(FakeWeather(63, true), "Toronto", -1);
            // What a whole frame, a sky frame and a meter frame cost.
            a.Level = 0.5f; a.PeakHold = 0.6f; a.Beat = 0.5f;
            for (int i = 0; i < 5; i++) full.Render();
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 40; i++) full.Render();
            double whole = sw.Elapsed.TotalMilliseconds / 40;
            sw.Restart();
            for (int i = 0; i < 200; i++) full.RenderSky();
            double sky = sw.Elapsed.TotalMilliseconds / 200;
            sw.Restart();
            for (int i = 0; i < 200; i++) full.RenderMeter();
            double meterOnly = sw.Elapsed.TotalMilliseconds / 200;
            // A sky-only frame must come out as a whole frame at the same moment would.
            int differ = 0;
            {
                var rain = FakeWeather(63, true);
                full.PreviewWeather(rain, "Toronto", 3.0);   // a whole frame at 3 s
                full.SetPreviewTime(5.5);
                full.RenderSky();                             // then only the sky, at 5.5 s
                using (var partial = full.Snapshot())
                {
                    full.PreviewWeather(rain, "Toronto", 5.5); // a whole frame at 5.5 s
                    using (var wholeBmp = full.Snapshot())
                        for (int y = 0; y < wholeBmp.Height; y++)
                            for (int x = 0; x < wholeBmp.Width; x++)
                                if (partial.GetPixel(x, y) != wholeBmp.GetPixel(x, y)) differ++;
                }
                full.PreviewWeather(rain, "Toronto", -1);
            }
            a.ResetMeter();
            full.Render();
            report.AppendLine("Full face " + full.Width + "x" + full.Height + " px; sky-only frame vs whole frame at the same moment: " + differ + " pixels differ");
            report.AppendLine("Whole frame " + whole.ToString("0.00", CultureInfo.InvariantCulture) + " ms, sky-only frame " + sky.ToString("0.000", CultureInfo.InvariantCulture) +
                              " ms, meter (+spectrum) frame " + meterOnly.ToString("0.000", CultureInfo.InvariantCulture) + " ms");
            var rnd = new Random(1);
            Func<float> beat = () =>
            {
                double t = clock2.Elapsed.TotalSeconds, beatT = t % 0.5;
                double p = 0.32 + 0.12 * Math.Sin(t * 7.3) + 0.08 * rnd.NextDouble() + 0.55 * Math.Exp(-beatT * 14);
                return (float)Math.Max(0, Math.Min(1, p));
            };
            int meterFrames = 0, skyFrames = 0;
            EventHandler countMeter = (s, e) => meterFrames++, countSky = (s, e) => skyFrames++;
            meterTimer.Tick += countMeter;
            skyTimer.Tick += countSky;
            Action<string, Action> phase = (label, next) =>
            {
                proc.Refresh();
                var cpu0 = proc.TotalProcessorTime;
                var t0 = clock2.Elapsed;
                meterFrames = skyFrames = 0;
                int whole0 = FullWidget.WholeFrames;
                var wait = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
                wait.Tick += delegate
                {
                    wait.Stop();
                    wait.Dispose();
                    proc.Refresh();
                    double cpu = (proc.TotalProcessorTime - cpu0).TotalMilliseconds, wall = (clock2.Elapsed - t0).TotalMilliseconds;
                    report.AppendLine(label + ": " + (100 * cpu / wall).ToString("0.00", CultureInfo.InvariantCulture) + "% of one core over " +
                                      (wall / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " s, meter ticks " + meterFrames +
                                      " (" + (meterFrames * 1000 / wall).ToString("0.0", CultureInfo.InvariantCulture) + "/s), sky frames " + skyFrames +
                                      " (" + (skyFrames * 1000 / wall).ToString("0.0", CultureInfo.InvariantCulture) + "/s), whole frames " +
                                      ((FullWidget.WholeFrames - whole0) * 1000 / wall).ToString("0.0", CultureInfo.InvariantCulture) + "/s");
                    next();
                };
                wait.Start();
            };
            volumeTimer.Start();
            // 1: idle (silent, no forecast moving, nothing playing).
            a.FakePeak = () => 0f;
            full.PreviewWeather(null, null, -1);
            skyTimer.Stop();
            phase("Full idle (silent, sky still)", () =>
            {
                // 2: the weather animating (made-up rain).
                full.PreviewWeather(FakeWeather(63, true), "Toronto", -1);
                skyTimer.Start();
                phase("Full, weather animating (rain)", () =>
                {
                    // 3: the meter animating (made-up beat) and a made-up track playing, sky still.
                    skyTimer.Stop();
                    full.PreviewWeather(null, null, -1);
                    Player.FakeForSnapshot("Tum Hi Ho", "Arijit Singh", PlayState.Playing);
                    a.FakePeak = beat;
                    phase("Full, meter animating (made-up beat, track playing)", () =>
                    {
                        // 4: both.
                        full.PreviewWeather(FakeWeather(63, true), "Toronto", -1);
                        skyTimer.Start();
                        phase("Full, meter and weather both animating", () =>
                        {
                            skyTimer.Stop();
                            meterTimer.Stop();
                            volumeTimer.Stop();
                            meterTimer.Tick -= countMeter;
                            skyTimer.Tick -= countSky;
                            a.FakePeak = null;
                            a.ResetMeter();
                            Player.EndFake();
                            full.PreviewWeather(null, null, -1);
                            Settings.Layout = before;
                            report.AppendLine("Partial pushes Windows refused (fell back to whole): " + LayeredWindow.AreaFallbacks);
                            File.WriteAllText(Path.Combine(snapshotDir, "bench-full.txt"), report.ToString());
                            done();
                        });
                    });
                });
            });
        }

        // For --snapshot: the app that used the most CPU over two seconds (checks the process list).
        static string BusiestApp()
        {
            Processes.TopSince();
            System.Threading.Thread.Sleep(2000);
            return Processes.TopSince() ?? "(none)";
        }

        // For --snapshot: a made-up day for the Today pop-out (and its report, written to the
        // snapshot folder).
        DayStats SampleDay()
        {
            var s = new DayStats { Active = 5 * 3600 + 12 * 60, CpuPeak = 92, CpuPeakAt = DateTime.Today.AddHours(15).AddMinutes(40), CpuPeakApp = "Google Chrome",
                                   CpuSum = 14 * 1000, CpuN = 1000, RamSum = 41 * 1000, RamN = 1000, RamPeak = 63, Down = 12L << 30, Up = 1200L << 20 };
            s.Apps["Google Chrome"] = 2 * 3600 + 40 * 60;
            s.Apps["Visual Studio Code"] = 1 * 3600 + 25 * 60;
            s.Apps["Spotify"] = 38 * 60;
            s.Apps["File Explorer"] = 21 * 60;
            s.Apps["Microsoft Teams"] = 17 * 60;
            s.Apps["Notepad"] = 6 * 60;
            try { System.IO.File.WriteAllText(System.IO.Path.Combine(snapshotDir, "report.html"), DayLog.ReportHtml(s), new System.Text.UTF8Encoding(false)); } catch (Exception logEx) { Log.Error(logEx); }
            return s;
        }

        // --snapshot: the taskbar strip on a dark 125% taskbar (60 px), real size over 2x, for each bar
        // size (Normal text) and each text size (Large bar), with CPU + Network and with every section on.
        void SnapshotTaskbar()
        {
            int sizeWas = Settings.TaskbarSize, textWas = Settings.TaskbarText;
            string cardsWas = Settings.TaskbarCards;
            var strip = new TaskbarStrip(this);
            try
            {
                Action<string> shot = name =>
                {
                    var b = strip.Paint(60, 1.25f);
                    var img = new Bitmap(b.Width * 3 + 60, 60 + 120 + 20);
                    using (var g = Graphics.FromImage(img))
                    {
                        g.Clear(Color.FromArgb(20, 23, 31));
                        using (var tb = new SolidBrush(Color.FromArgb(31, 33, 38))) g.FillRectangle(tb, 0, 0, img.Width, 60);
                        g.DrawImage(b, 10, 0, b.Width, b.Height);
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                        using (var tb = new SolidBrush(Color.FromArgb(31, 33, 38))) g.FillRectangle(tb, 0, 70, b.Width * 2 + 20, 120);
                        g.DrawImage(b, new Rectangle(10, 70, b.Width * 2, b.Height * 2));
                    }
                    Save(img, name);
                };
                foreach (var cards in new[] { "Cpu,Net", "Cpu,Memory,Net,Weather,Disk,Battery,Ping,Uptime,Timer" })
                {
                    Settings.TaskbarCards = cards;
                    string tag = cards == "Cpu,Net" ? "" : "-all";
                    Settings.TaskbarText = 1;
                    for (int z = 0; z < 3; z++) { Settings.TaskbarSize = z; shot("taskbar" + tag + "-" + TaskbarStrip.SizeNames[z].ToLowerInvariant() + ".png"); }
                    Settings.TaskbarSize = 2;
                    for (int t = 0; t < 4; t++) { Settings.TaskbarText = t; shot("taskbar" + tag + "-large-text-" + TaskbarStrip.TextNames[t].Replace(" ", "").ToLowerInvariant() + ".png"); }
                }
            }
            finally
            {
                Settings.TaskbarSize = sizeWas; Settings.TaskbarText = textWas; Settings.TaskbarCards = cardsWas;
                strip.Dispose();
            }
        }

        void Save(Bitmap b, string name)
        {
            if (b == null) return;
            using (b) b.Save(Path.Combine(snapshotDir, name), ImageFormat.Png);
        }
    }
}
