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
    // Everything the widget shows, updated once a second by MonitorApp.
    // A reading kept over three spans for the pop-outs' history graphs: the last minute (each
    // second), the last hour (each minute's average) and the last day (each 10 minutes' average).
    // NaN means no reading (e.g. no answer to a ping). Kept in memory only.
    class Series
    {
        public static readonly int[] Capacity = { 60, 60, 144 };
        public static readonly string[] Names = { "1 min", "1 hour", "1 day" };
        readonly List<float>[] spans = { new List<float>(), new List<float>(), new List<float>() };
        double minuteSum, daySum;
        int minuteN, dayN, seconds, minutes;

        public List<float> Span(int range) { return spans[Math.Max(0, Math.Min(2, range))]; }

        // Once a second.
        public void Add(double v)
        {
            Push(0, (float)v);
            if (!double.IsNaN(v)) { minuteSum += v; minuteN++; }
            if (++seconds < 60) return;
            seconds = 0;
            float m = minuteN > 0 ? (float)(minuteSum / minuteN) : float.NaN;
            minuteSum = 0; minuteN = 0;
            Push(1, m);
            if (!float.IsNaN(m)) { daySum += m; dayN++; }
            if (++minutes < 10) return;
            minutes = 0;
            Push(2, dayN > 0 ? (float)(daySum / dayN) : float.NaN);
            daySum = 0; dayN = 0;
        }

        void Push(int span, float v)
        {
            var list = spans[span];
            list.Add(v);
            if (list.Count > Capacity[span]) list.RemoveAt(0);
        }
    }

    class MonitorData
    {
        public const int History = 60; // one minute at 1 sample/s

        public readonly CpuMonitor Cpu = new CpuMonitor();
        public readonly NetworkMonitor Net = new NetworkMonitor();
        public readonly HwMonitor Hw = new HwMonitor(); // disk activity, on a thread of its own
        public readonly AudioMonitor Audio = new AudioMonitor();
        public readonly CalendarStore Calendar = CalendarStore.Load();
        public readonly List<double> CpuHistory = new List<double>();
        public readonly List<double> DownHistory = new List<double>(), UpHistory = new List<double>(); // bytes/s
        public double CpuNow, Ghz;
        public double RamNow = double.NaN; // percent of memory in use
        public long MemUsed, MemTotal;     // bytes; MemTotal 0 when Windows wouldn't say
        public TimeSpan Uptime;
        // The fixed drives, looked at every 15 seconds (RefreshDrives) and when the System pop-out opens.
        public List<SystemInfo.Drive> Drives = new List<SystemInfo.Drive>();
        public DateTime DrivesAt = DateTime.MinValue;
        // The battery (PCs without one never show it): charge 0..1, seconds left (-1 unknown).
        public bool HasBattery, Charging, OnAc;
        public double Battery;
        public int BatteryLeft = -1;
        public readonly Series DownSeries = new Series(), UpSeries = new Series(), PingSeries = new Series();
        // Ping to the internet (1.1.1.1) every 10 seconds: the last time in ms (-1 = no answer), and
        // how many in a row went unanswered.
        public double PingMs = -1;
        public int PingFails;
        public bool PingKnown;
        public bool Ready;
        public WeatherNow Weather;  // null until the first fetch for the current place and units
        public string WeatherError; // shown when there's no weather to show

        public static void Push(List<double> list, double v)
        {
            list.Add(v);
            if (list.Count > History) list.RemoveAt(0);
        }

        public double MemFraction { get { return MemTotal > 0 ? MemUsed / (double)MemTotal : 0; } }

        // Memory, up time and the battery: cheap, so read every second.
        public void SampleSystem()
        {
            long used, total;
            if (SystemInfo.Memory(out used, out total) && total > 0) { MemUsed = used; MemTotal = total; RamNow = 100.0 * used / total; }
            else { MemUsed = MemTotal = 0; RamNow = double.NaN; }
            Uptime = SystemInfo.Uptime;
            var power = SystemInformation.PowerStatus;
            var status = power.BatteryChargeStatus;
            HasBattery = status != BatteryChargeStatus.Unknown && (status & BatteryChargeStatus.NoSystemBattery) == 0;
            Charging = (status & BatteryChargeStatus.Charging) != 0;
            OnAc = power.PowerLineStatus == PowerLineStatus.Online;
            Battery = Math.Max(0, Math.Min(1, power.BatteryLifePercent)); // 255% means unknown
            BatteryLeft = power.BatteryLifeRemaining;
        }

        // Drive space changes slowly: every 15 seconds is plenty while something shows it, once a
        // minute (for the alerts) otherwise; force: now.
        public bool RefreshDrives(bool force, int maxAgeSeconds = 15)
        {
            if (!force && DateTime.Now - DrivesAt < TimeSpan.FromSeconds(maxAgeSeconds)) return false;
            Drives = SystemInfo.Drives();
            DrivesAt = DateTime.Now;
            return true;
        }
    }

    class MonitorApp : ApplicationContext
    {
        const int WeatherRefreshMs = 15 * 60000, LinkedRefreshMs = 2 * 3600000, EdgeMargin = 6, SnapDistance = 18;

        public readonly Settings Settings = Settings.Load();
        public readonly MonitorData Data = new MonitorData();
        public CalendarStore Calendar { get { return Data.Calendar; } }
        public readonly float Scale;
        readonly MainWidget main;
        readonly FullWidget full;
        readonly CalendarDrawer calDrawer;
        readonly WeatherDrawer wxDrawer;
        readonly NetworkDrawer netDrawer;
        readonly SystemDrawer sysDrawer;
        public readonly Player Player;
        // Speakers: casts all PC audio to a Google speaker. Raises Changed on a background thread.
        public readonly Caster Caster = new Caster();
        bool castWasActive;
        // Downloads: the engine (on the UI thread) and the browser link.
        public PCManager.Downloads.DownloadManager Downloads;
        ClipboardWatch clipWatch;
        System.Windows.Forms.Timer updateTimer;
        Action balloonClick;
        public Bridge Bridge;
        string volumeAppliedFor = "";
        readonly PlayerDrawer playerDrawer;
        readonly ToolsDrawer toolsDrawer;
        readonly TodayDrawer todayDrawer;
        readonly SpeakersDrawer spkDrawer;
        readonly DownloadsDrawer dlDrawer;
        // Speaker Cast's options (mute the PC, stop after silence, fullscreen video on the PC); null in --snapshot.
        public CastHelper CastExtras;
        // Today's screen time and stats (the Today pop-out and the daily report).
        public readonly DayLog DayLog;
        int unsavedSeconds; // data-used totals are saved once a minute
        readonly Control invoker = new Control(); // marshals background results onto the UI thread
        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = true };
        PowerPanel powerPanel;
        readonly System.Windows.Forms.Timer timer, volumeTimer, meterTimer, weatherTimer, linkedTimer, skyTimer;
        Icon trayIcon;
        SettingsForm settingsForm;
        CalendarForm calendarForm;
        ReminderPopup reminderPopup;
        bool hidden;
        // The session is locked (or the PC is going to sleep): nobody sees the meter, so it rests.
        bool locked;
        int weatherRunning;
        int upcomingMinute = -1;
        DateTime today = DateTime.Today;
        int holidayYear;
        readonly string snapshotDir;
        WinEventDelegate foregroundHook; // kept alive while hooked
        IntPtr hook;

        public MainWidget Main { get { return main; } }
        public FullWidget Full { get { return full; } }
        // The face that shows (or would, while hidden): Mini or Full, from Settings.Layout.
        public FaceWindow Face { get { return Settings.Layout == FaceLayout.Full ? (FaceWindow)full : main; } }
        // The active face's own size (Settings.Size for Mini, Settings.FullSize for Full).
        public float FaceSize { get { return Settings.Layout == FaceLayout.Full ? Settings.FullSize : Settings.Size; } }
        // Where the pop-out opens beside the Full face: units down from its top (the section clicked),
        // and that in pixels at the face's size now (it follows Ctrl + wheel resizing).
        public float AnchorUnits;
        public int AnchorOffset { get { return (int)Math.Round(AnchorUnits * full.K); } }
        // Seconds since start, for the Full face's weather animation.
        readonly Stopwatch clock = Stopwatch.StartNew();
        public double AnimationTime { get { return clock.Elapsed.TotalSeconds; } }
        // The pop-outs' scale: their own size (Size menu, Settings), independent of dragging the widget's corner.
        public float PopupK { get { return Scale * Settings.PopupSizeOrDefault; } }
        public bool CalendarOpen { get { return calDrawer.IsOpen; } }
        public bool WeatherOpen { get { return wxDrawer.IsOpen; } }
        public bool NetworkOpen { get { return netDrawer.IsOpen; } }
        public bool SystemOpen { get { return sysDrawer.IsOpen; } }
        public bool PlayerOpen { get { return playerDrawer.IsOpen; } }
        public bool ToolsOpen { get { return toolsDrawer.IsOpen; } }
        public bool TodayOpen { get { return todayDrawer.IsOpen; } }
        public bool SpeakersOpen { get { return spkDrawer.IsOpen; } }
        public bool DownloadsOpen { get { return dlDrawer.IsOpen; } }
        // The browsers whose PC Manager extension has reached us (Chrome, Edge, ...).
        public IList<string> LinkedBrowsers { get { return Bridge != null ? Bridge.Browsers : (IList<string>)new List<string>(); } }

        // The running app, for dialogs that are opened without one (New download's "Already downloaded").
        public static MonitorApp Current { get; private set; }

        public MonitorApp(bool openSettings, string snapshot)
        {
            Current = this;
            snapshotDir = snapshot;
            GC.KeepAlive(invoker.Handle); // forces handle creation
            using (var g = invoker.CreateGraphics()) Scale = g.DpiX / 96f;
            Migration.Run(Settings, Calendar);

            Player = new Player(this);
            Data.Audio.CheckDevice(); // the Windows volume, for the widget's bar
            // Memory, up time, the battery and the drives before either face is laid out (the Full
            // face's height depends on the drives and the battery), so it doesn't jump on the first tick.
            Data.SampleSystem();
            Data.RefreshDrives(true);
            main = new MainWidget(this);
            full = new FullWidget(this);
            calDrawer = new CalendarDrawer(this);
            wxDrawer = new WeatherDrawer(this);
            netDrawer = new NetworkDrawer(this);
            sysDrawer = new SystemDrawer(this);
            playerDrawer = new PlayerDrawer(this, Player);
            toolsDrawer = new ToolsDrawer(this);
            todayDrawer = new TodayDrawer(this);
            spkDrawer = new SpeakersDrawer(this);
            dlDrawer = new DownloadsDrawer(this);
            DayLog = new DayLog(Settings);
            if (snapshot == null) DayLog.Startup();
            // The header shows the track, so the widget redraws with the player's news.
            Player.Changed += delegate
            {
                if (!hidden) { Face.Render(); Face.RecheckHover(); }
                playerDrawer.Changed();
                // The Full face's music spectrum moves while it plays.
                if (FullSpectrum && !hidden && !locked && snapshotDir == null) meterTimer.Start();
            };
            main.RefreshUpcoming();
            Caster.Changed += delegate { Post(OnCastChanged); };
            if (snapshot == null)
            {
                CastExtras = new CastHelper(this);
                StartDownloads();
                // A first look for speakers a few seconds after start, so the Speakers menu is ready when opened,
                // and casting picks up again where it was if that was asked for.
                System.Threading.Tasks.Task.Run(delegate
                {
                    System.Threading.Thread.Sleep(4000);
                    var found = Caster.ScanAsync().Result;
                    if (Settings.CastResume && Settings.CastWas && !string.IsNullOrEmpty(Settings.CastLastId))
                    {
                        var last = found == null ? null : found.FirstOrDefault(d => d.Id == Settings.CastLastId);
                        if (last != null) Post(delegate { if (!Caster.Active) CastToSpeaker(last); });
                    }
                });
            }

            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += delegate { Sample(); };
            // The Windows volume and mute, read 4 times a second so the meter follows the volume keys
            // (the widget redraws only when one changed), and a look at the output level: when sound
            // is playing, the meter starts animating. Not read at all while the widget is hidden
            // (ShowWidget reads it before drawing), nor while the meter runs (it reads them itself).
            volumeTimer = new System.Windows.Forms.Timer { Interval = 250 };
            volumeTimer.Tick += delegate
            {
                if (hidden || locked || meterTimer.Enabled) return;
                if (Data.Audio.ReadVolume()) Face.Render();
                if (Data.Audio.Sounding() || FullSpectrum) meterTimer.Start();
            };
            // The LED meter, ~30 times a second (as v3), only while sound plays and the widget shows;
            // it stops once the bar has fallen back to rest.
            meterTimer = new System.Windows.Forms.Timer { Interval = 33 };
            meterTimer.Tick += delegate { MeterTick(); };
            // The Full face's weather card (rain, snow, clouds, sun, stars, storm flashes), ~30 times
            // a second as v3, only while that face shows a forecast (UpdateSky).
            skyTimer = new System.Windows.Forms.Timer { Interval = 33 };
            skyTimer.Tick += delegate { if (hidden || locked || !full.Visible) skyTimer.Stop(); else full.RenderSky(); };
            weatherTimer = new System.Windows.Forms.Timer { Interval = WeatherRefreshMs };
            weatherTimer.Tick += delegate { RefreshWeather(true); };
            linkedTimer = new System.Windows.Forms.Timer { Interval = LinkedRefreshMs };
            linkedTimer.Tick += delegate { RefreshLinked(null); };
            Calendar.Changed += OnCalendarChanged;

            if (snapshot != null)
            {
                StartLoading();
                RunSnapshot();
                return;
            }

            try { trayIcon = TrayArt.MakeIcon(SystemInformation.SmallIconSize.Width); } catch (Exception) { trayIcon = null; }
            tray = new NotifyIcon { Icon = trayIcon ?? SystemIcons.Application, Text = TrayPrefix, ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ToggleHidden(); };
            tray.MouseDoubleClick += (s, e) => { if (e.Button == MouseButtons.Left) OpenManager(ManagerTab.Downloads); };
            tray.BalloonTipClicked += delegate { if (balloonClick != null) { var go = balloonClick; balloonClick = null; go(); } };
            menu.Opening += (s, e) => { BuildMenu(); e.Cancel = false; };
            menu.Closed += delegate { menuCard = null; };
            UpdateTaskbarStrip();

            main.TopMost = full.TopMost = Settings.TopMost;
            if (Settings.TaskbarOnly)
            {
                // Taskbar only: the face is placed, ready for when it's asked for, but not shown.
                var f = Face;
                f.Size = f.PixelSize;
                PlaceFace(f);
                hidden = true;
            }
            else ShowFace();

            SystemEvents.SessionEnding += delegate { Settings.Save(); DayLog.Save(); };
            SystemEvents.PowerModeChanged += OnPowerMode;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.DisplaySettingsChanged += delegate { if (!hidden) { FitFull(); KeepOnScreen(Face); } FollowDrawers(); };
            foregroundHook = OnForeground;
            hook = SetWinEventHook(3 /* EVENT_SYSTEM_FOREGROUND */, 3, IntPtr.Zero, foregroundHook, 0, 0, 0 /* WINEVENT_OUTOFCONTEXT */);

            volumeTimer.Start();
            weatherTimer.Start();
            linkedTimer.Start();
            StartLoading();
            if (openSettings) OpenSettings();
        }

        public int S(float v) { return (int)Math.Round(v * Scale); }

        // CPU counters (slow to set up) in the background, then the 1-second tick; weather, holidays
        // and linked calendars load alongside.
        void StartLoading()
        {
            new Thread(() =>
            {
                Data.Cpu.Init();
                Data.Hw.Start();
                Post(() =>
                {
                    Data.Ready = true;
                    Sample();
                    timer.Start();
                });
            }) { IsBackground = true }.Start();
            RefreshWeather(false);
            LoadHolidays(null);
            RefreshLinked(null);
        }

        public void Post(Action a)
        {
            try { if (invoker.IsHandleCreated && !invoker.IsDisposed) invoker.BeginInvoke(a); }
            catch (InvalidOperationException logEx) { Log.Error(logEx); } // exiting
        }

        // ---- ping and alerts -------------------------------------------------
        // A ping to 1.1.1.1 every 10 seconds, on a background thread so the widget never waits.
        bool pinging;
        int pingTick;
        // Drops: two unanswered pings in a row (20 s or more) start one, timed from the first of
        // them; the next answer ends it. Just after waking from sleep, while the network comes back,
        // nothing counts.
        DateTime firstFail = DateTime.MinValue, pingQuietUntil = DateTime.MinValue;

        void OnPowerMode(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend) { RestMeter(true); EndOutage(DateTime.Now); }
            else if (e.Mode == PowerModes.Resume) { RestMeter(false); pingQuietUntil = DateTime.Now.AddMinutes(1); firstFail = DateTime.MinValue; }
        }

        // Locking the PC rests the meter (no 30 frames a second for a screen nobody sees); unlocking
        // lets the volume poll start it again when there's sound.
        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock) RestMeter(true);
            else if (e.Reason == SessionSwitchReason.SessionUnlock) RestMeter(false);
        }

        void RestMeter(bool rest)
        {
            locked = rest;
            UpdateSky();
            if (!rest) return;
            meterTimer.Stop();
            Data.Audio.ResetMeter();
            if (!hidden) Face.Render();
        }

        Outage CurrentOutage { get { return Settings.Outages.LastOrDefault(o => o.Ongoing); } }

        void EndOutage(DateTime at)
        {
            var o = CurrentOutage;
            if (o == null) return;
            o.End = at;
            Settings.Save();
        }

        void PingNow()
        {
            if (pinging) return;
            pinging = true;
            var sentAt = DateTime.Now;
            new Thread(() =>
            {
                double ms = -1;
                try
                {
                    using (var p = new Ping())
                    {
                        var reply = p.Send("1.1.1.1", 2000);
                        if (reply.Status == IPStatus.Success) ms = reply.RoundtripTime;
                    }
                }
                catch (Exception logEx) { Log.Error(logEx); } // no network at all
                Post(() =>
                {
                    pinging = false;
                    var d = Data;
                    d.PingMs = ms;
                    d.PingKnown = true;
                    d.PingFails = ms < 0 ? d.PingFails + 1 : 0;
                    if (ms >= 0) { firstFail = DateTime.MinValue; EndOutage(DateTime.Now); }
                    else if (DateTime.Now >= pingQuietUntil)
                    {
                        if (firstFail == DateTime.MinValue) firstFail = sentAt;
                        else if (CurrentOutage == null)
                        {
                            Settings.Outages.Add(new Outage { Start = firstFail });
                            Settings.Save();
                        }
                    }
                    netDrawer.Render();
                });
            }) { IsBackground = true }.Start();
        }

        // Tray pop-ups when something needs attention (each can be turned off, with its threshold, in
        // Settings > Alerts). Each says so once, and again only after things went back to normal.
        DateTime cpuHighSince = DateTime.MaxValue, memHighSince = DateTime.MaxValue, drivesChecked = DateTime.MinValue;
        bool cpuAlerted, memAlerted, netAlerted;
        readonly HashSet<string> drivesAlerted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void CheckAlerts()
        {
            var s = Settings;
            var d = Data;
            var now = DateTime.Now;

            // CPU: at or above the threshold for 5 minutes in a row.
            if (d.CpuNow >= s.AlertCpuPercent)
            {
                if (cpuHighSince == DateTime.MaxValue) cpuHighSince = now;
                if (s.AlertCpu && !cpuAlerted && now - cpuHighSince >= TimeSpan.FromMinutes(5))
                {
                    cpuAlerted = true;
                    Alert("CPU busy for 5 minutes", "It's been at " + s.AlertCpuPercent + "% or more. Open Task Manager to see what's using it.");
                }
            }
            else if (d.CpuNow < s.AlertCpuPercent - 10) { cpuHighSince = DateTime.MaxValue; cpuAlerted = false; }

            // Memory: at or above the threshold for a minute.
            if (!double.IsNaN(d.RamNow) && d.RamNow >= s.AlertMemoryPercent)
            {
                if (memHighSince == DateTime.MaxValue) memHighSince = now;
                if (s.AlertMemory && !memAlerted && now - memHighSince >= TimeSpan.FromMinutes(1))
                {
                    memAlerted = true;
                    Alert("Memory almost full", Math.Round(d.RamNow) + "% of memory is in use. Closing some apps will help.");
                }
            }
            else if (d.RamNow < s.AlertMemoryPercent - 5) { memHighSince = DateTime.MaxValue; memAlerted = false; }

            // Drives: checked once a minute.
            if (now - drivesChecked >= TimeSpan.FromMinutes(1))
            {
                drivesChecked = now;
                foreach (var dr in d.Drives)
                {
                    double full = dr.Total > 0 ? 100.0 * dr.Used / dr.Total : 0;
                    if (full >= s.AlertDiskPercent)
                    {
                        if (s.AlertDisk && drivesAlerted.Add(dr.Name))
                            Alert("Drive " + dr.Name + " almost full", Math.Round(full) + "% used, " + Fmt.Bytes(dr.Free) + " free.");
                    }
                    else if (full < s.AlertDiskPercent - 2) drivesAlerted.Remove(dr.Name);
                }
            }

            // Internet: three pings in a row unanswered (30 seconds), then back again.
            if (d.PingKnown)
            {
                if (d.PingFails >= 3 && !netAlerted)
                {
                    netAlerted = true;
                    if (s.AlertInternet) Alert("Internet connection lost", "No answer from the internet for 30 seconds.");
                }
                else if (d.PingFails == 0 && netAlerted)
                {
                    netAlerted = false;
                    if (s.AlertInternet) Alert("Internet is back", "Ping " + d.PingMs.ToString("0") + " ms.");
                }
            }
        }

        // The extra alerts: battery low / charged, the PC on for days, casting lost.
        bool batteryAlerted, batteryFullAlerted, uptimeAlerted, castWasUp;
        void CheckMoreAlerts()
        {
            var s = Settings;
            var d = Data;
            if (d.HasBattery)
            {
                int pct = (int)Math.Round(d.Battery * 100);
                if (!d.OnAc && pct <= s.AlertBatteryPercent)
                {
                    if (s.AlertBattery && !batteryAlerted) { batteryAlerted = true; Alert("Battery low", pct + "% left. Plug in the charger."); }
                }
                else if (d.OnAc || pct > s.AlertBatteryPercent + 5) batteryAlerted = false;
                if (d.OnAc && pct >= 100)
                {
                    if (s.AlertBatteryFull && !batteryFullAlerted) { batteryFullAlerted = true; Alert("Battery charged", "It is full: you can unplug the charger."); }
                }
                else if (!d.OnAc || pct < 95) batteryFullAlerted = false;
            }
            if (d.Uptime.TotalDays >= s.AlertUptimeDays)
            {
                if (s.AlertUptime && !uptimeAlerted) { uptimeAlerted = true; Alert("This PC has been on for " + (int)d.Uptime.TotalDays + " days", "A restart now and then keeps it quick."); }
            }
            else uptimeAlerted = false;
            // Casting that stopped by itself (not by the user): the speaker was lost.
            bool up = Caster.State == CastState.Casting;
            if (castWasUp && !Caster.Active && s.AlertCast && s.CastWas && Caster.Target != null)
                Alert("Casting stopped", "Lost " + Caster.Target.Name + ". Open the Speakers menu to cast again.");
            castWasUp = up;
        }

        void Alert(string title, string text)
        {
            if (tray != null) { balloonClick = null; tray.ShowBalloonTip(8000, title, text, ToolTipIcon.Warning); }
        }

        // The pop-outs' graphs: the last minute, hour or day.
        public void SetHistoryRange(int range)
        {
            Settings.HistoryRange = Math.Max(0, Math.Min(2, range));
            Settings.Save();
            sysDrawer.Render();
            netDrawer.Render();
        }

        // ---- sampling -------------------------------------------------------
        void Sample()
        {
            var d = Data;
            d.CpuNow = d.Cpu.Percent();
            d.Ghz = d.Cpu.Ghz();
            MonitorData.Push(d.CpuHistory, d.CpuNow);
            d.Net.Sample(Settings.NetAdapterId);
            MonitorData.Push(d.DownHistory, d.Net.Down);
            MonitorData.Push(d.UpHistory, d.Net.Up);
            d.SampleSystem();
            d.RefreshDrives(false, Settings.Layout == FaceLayout.Full && !hidden || sysDrawer.IsOpen ? 15 : 60);
            if (pingTick++ % 10 == 0) PingNow();
            AutoActions.Tick(this);
            d.Audio.CheckDevice(); // follows the default output device, e.g. headphones plugged in
            d.DownSeries.Add(d.Net.Down);
            d.UpSeries.Add(d.Net.Up);
            d.PingSeries.Add(d.PingKnown && d.PingMs >= 0 ? d.PingMs : double.NaN);
            CheckAlerts();
            CheckMoreAlerts();
            // Data used: today (from midnight) and in total since the last reset; saved once a minute.
            if (Settings.NetToday != DateTime.Today) { Settings.NetToday = DateTime.Today; Settings.NetTodayDown = Settings.NetTodayUp = 0; }
            Settings.NetTodayDown += d.Net.DeltaDown;
            Settings.NetTodayUp += d.Net.DeltaUp;
            Settings.NetTotalDown += d.Net.DeltaDown;
            Settings.NetTotalUp += d.Net.DeltaUp;
            if (++unsavedSeconds >= 60) { unsavedSeconds = 0; Settings.Save(); }
            netDrawer.Render();
            sysDrawer.Render();
            if (snapshotDir == null) DayLog.Tick(d, locked);
            todayDrawer.Render();

            if (DateTime.Today != today)
            {
                today = DateTime.Today;
                Settings.Outages.RemoveAll(o => !o.Ongoing && o.Start.Date < today);
                if (today.Year != holidayYear) LoadHolidays(null);
                calDrawer.Render();
            }
            if (tray != null)
            {
                string tip = CastTrayText() ?? TrayText(d.CpuNow, d.Net.Down, d.Net.Up);
                if (PowerTimer.Active) tip = PowerTimer.TrayLine + "\n" + tip; // the power timer's countdown first
                tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            }
            if (taskbarStrip != null && !taskbarStrip.IsDisposed && !locked) taskbarStrip.Render();
            CheckReminders();
            if (DateTime.Now.Minute != upcomingMinute) { upcomingMinute = DateTime.Now.Minute; RefreshUpcoming(); }
            if (!hidden) Face.Render();
            // Tick just after each new second, so the readings line up with the clock.
            timer.Interval = Math.Max(500, 1015 - DateTime.Now.Millisecond);
        }

        // The tray icon's text, e.g. "PC Manager · CPU 12% · ↓1.2 MB/s ↑0.3 KB/s". Windows takes
        // at most 63 characters; the longest readings come to about 50, and it's cut just in case.
        const string TrayPrefix = "PC Manager";
        public static string TrayText(double cpu, double down, double up)
        {
            string text = TrayPrefix + " · CPU " + cpu.ToString("0") + "% · " + Fmt.Down + Fmt.NetRate(down) + " " + Fmt.Up + Fmt.NetRate(up);
            return text.Length > 63 ? text.Substring(0, 63) : text;
        }

        // ---- speakers ---------------------------------------------------------
        // While casting, the tray text says so ("Casting to Kitchen · PC Manager").
        string CastTrayText()
        {
            if (!Caster.Active || Caster.Target == null) return null;
            string text = (Caster.State == CastState.Casting ? "Casting to " : "Connecting to ") + Caster.Target.Name + " · " + TrayPrefix;
            return text.Length > 63 ? text.Substring(0, 63) : text;
        }

        // The caster's news (UI thread): the casting row appears and disappears, so the widget resizes then;
        // otherwise it just redraws.
        void OnCastChanged()
        {
            bool active = Caster.Active;
            var target = Caster.Target;
            if (active && target != null && Settings.CastLastId != target.Id)
            {
                Settings.CastLastId = target.Id; Settings.CastLastName = target.Name; Settings.Save();
            }
            if (active && Settings.CastWas == false) { Settings.CastWas = true; Settings.Save(); }
            if (!active && castWasActive && Settings.CastWas) { Settings.CastWas = false; Settings.Save(); }
            // Each speaker keeps its own volume: put it back when the cast is up.
            if (Caster.State == CastState.Casting && target != null && volumeAppliedFor != target.Id)
            {
                volumeAppliedFor = target.Id;
                double saved = SavedVolume(target.Id);
                if (saved >= 0) Caster.SetVolume(saved);
            }
            if (!active) volumeAppliedFor = "";
            if (active != castWasActive) { castWasActive = active; ApplySettings(); }
            else if (!hidden) Face.Render();
            if (tray != null) tray.Text = CastTrayText() ?? tray.Text;
            if (spkDrawer.IsOpen) spkDrawer.Follow(true); // its rows and height follow the casting state
        }

        // The cast options changed something worth showing (the PC muted or given back, fullscreen video).
        public void CastOptionsChanged()
        {
            if (!hidden) Face.Render();
            if (spkDrawer.IsOpen) spkDrawer.Render();
        }

        // Looks for a newer release a little after start and every few hours, and says so once per version.
        // Quiet about everything else: offline or no release means no note.
        void QuietUpdateCheck()
        {
            if (!Settings.UpdateCheck || Settings.Portable) return;
            System.Threading.Tasks.Task.Run(delegate
            {
                try
                {
                    var r = Updater.Latest();
                    if (r == null || !Updater.IsNewer(r) || Settings.UpdateSeen == r.Version) return;
                    Settings.UpdateSeen = r.Version;
                    Settings.Save();
                    if (tray != null && !Face.IsDisposed)
                        Face.BeginInvoke(new Action(delegate
                        {
                            balloonClick = delegate { OpenSettings(); };
                            tray.ShowBalloonTip(10000, AppInfo.Name + " " + r.Version + " is available", "Click here, then Settings > About > Update now.", ToolTipIcon.Info);
                        }));
                }
                catch (Exception logEx) { Log.Error(logEx); }
            });
        }

        // Once a week, the report for the week that just ended.
        void WeeklyDue()
        {
            string file;
            try { file = WeeklyReport.MakeLastWeekIfDue(); } catch (Exception) { return; }
            if (file == null || tray == null) return;
            balloonClick = delegate { Open(file); };
            tray.ShowBalloonTip(8000, "Your week on the PC", "The weekly report is ready. Click to open it.", ToolTipIcon.Info);
        }

        // A quiet note from the tray (not a warning).
        public void Inform(string title, string text)
        {
            if (tray != null) { balloonClick = null; tray.ShowBalloonTip(5000, title, text, ToolTipIcon.Info); }
        }

        // Stop by the user: casting will not resume at the next start.
        public void StopCasting() { Settings.CastWas = false; Settings.Save(); Caster.Stop(); }

        // The speaker volume (0..1) from the Speakers tab; remembered per speaker.
        public void SetSpeakerVolume(double level)
        {
            Caster.SetVolume(level);
            var t = Caster.Target;
            if (t == null) return;
            var map = Settings.CastVolumes.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Where(x => !x.StartsWith(t.Id + "=")).ToList();
            map.Add(t.Id + "=" + level.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            Settings.CastVolumes = string.Join(";", map.Skip(Math.Max(0, map.Count - 30)));
            Settings.Save();
        }

        double SavedVolume(string id)
        {
            foreach (var x in Settings.CastVolumes.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                if (x.StartsWith(id + "="))
                {
                    double v;
                    if (double.TryParse(x.Substring(id.Length + 1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) return Math.Max(0, Math.Min(1, v));
                }
            return -1;
        }

        // Starts casting. The speaker fetches the sound from this PC, so Windows Firewall has to allow us in;
        // that is asked once, with the Windows admin prompt.
        public void CastToSpeaker(CastDevice d)
        {
            System.Threading.Tasks.Task.Run(delegate
            {
                if (!CastFirewall.IsAllowed()) Post(delegate { AskFirewall(d); });
                else Caster.CastTo(d);
            });
        }

        void AskFirewall(CastDevice d)
        {
            var answer = MessageBox.Show(
                "Your speaker has to connect to this PC to fetch the sound, and Windows Firewall will block it.\n\n" +
                "Allow PC Manager on home (private) networks? Windows asks for permission once.",
                "PC Manager - Speakers", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            System.Threading.Tasks.Task.Run(delegate
            {
                if (answer == DialogResult.Yes) CastFirewall.Allow();
                Caster.CastTo(d); // try anyway: the player may still reach us
            });
        }

        // The "Speakers" tray submenu: the speakers found, a tick on the one in use, Stop, Scan.
        void AddSpeakersMenu()
        {
            var item = new ToolStripMenuItem("Speakers");
            var drop = (ToolStripDropDownMenu)item.DropDown;
            drop.Renderer = menu.Renderer;
            drop.ShowImageMargin = false;
            drop.ShowCheckMargin = true;
            var target = Caster.Target;
            if (Caster.Active)
            {
                var stop = new ToolStripMenuItem("Stop casting" + (target == null ? "" : " to " + target.Name), null, delegate { StopCasting(); });
                stop.Font = new Font(menu.Font, FontStyle.Bold);
                drop.Items.Add(stop);
                drop.Items.Add(new ToolStripSeparator());
            }
            var devices = Caster.Devices;
            foreach (var d in devices)
            {
                var dev = d;
                bool current = Caster.Active && target != null && target.Id == dev.Id;
                drop.Items.Add(new ToolStripMenuItem(dev.Name + (dev.IsGroup ? " (group)" : ""), null, delegate { if (!current) CastToSpeaker(dev); }) { Checked = current });
            }
            if (devices.Count == 0)
                drop.Items.Add(new ToolStripMenuItem(Caster.Scanning ? "Looking for speakers..." : "No speakers found") { Enabled = false });
            drop.Items.Add(new ToolStripSeparator());
            drop.Items.Add(new ToolStripMenuItem("Scan for speakers", null, delegate { Caster.ScanAsync(); }) { Enabled = !Caster.Scanning });
            drop.Items.Add(new ToolStripMenuItem("Speaker settings...", null, delegate { ShowSpeakers(); }));
            menu.Items.Add(item);
        }

        // ---- the LED meter ----------------------------------------------------
        void MeterTick()
        {
            if (hidden || locked) { meterTimer.Stop(); return; }
            bool volumeChanged;
            bool changed = Data.Audio.Tick(out volumeChanged);
            bool spectrum = FullSpectrum;
            if (volumeChanged) Face.Render(); // the handle and the percentage moved too
            else if (changed || spectrum) Face.RenderMeter();
            if (!Data.Audio.Active && !spectrum) meterTimer.Stop();
        }

        // The Full face shows and the player plays: its small spectrum moves with the meter.
        bool FullSpectrum { get { return Settings.Layout == FaceLayout.Full && Player.NowState == PlayState.Playing; } }

        // Starts or stops the Full face's weather animation: it runs only while that face shows a
        // forecast and the PC is in use.
        public void UpdateSky()
        {
            bool run = snapshotDir == null && !hidden && !locked && Settings.Layout == FaceLayout.Full && full.Visible && full.SkyAnimates;
            if (run && !skyTimer.Enabled) skyTimer.Start();
            else if (!run && skyTimer.Enabled) skyTimer.Stop();
        }

        // ---- weather --------------------------------------------------------
        // Fetches the weather in the background. Unless forced (the 15-minute timer), it only
        // fetches when there's nothing recent.
        void RefreshWeather(bool force)
        {
            if (!Settings.HasWeatherPlace) return;
            var have = Data.Weather;
            if (!force && have != null && DateTime.Now - have.Fetched < TimeSpan.FromMilliseconds(WeatherRefreshMs - 60000)) return;
            if (Interlocked.Exchange(ref weatherRunning, 1) == 1) return; // previous fetch still running
            double lat = Settings.WeatherLat, lon = Settings.WeatherLon;
            bool fahrenheit = Settings.WeatherFahrenheit;
            string country = Settings.WeatherCountry;
            new Thread(() =>
            {
                WeatherNow now = null;
                try { now = WeatherService.Fetch(lat, lon, fahrenheit, country); }
                catch (Exception logEx) { Log.Error(logEx); } // offline, service down or unexpected reply: keep what we have
                Interlocked.Exchange(ref weatherRunning, 0);
                Post(() =>
                {
                    // The place or units changed while this was in flight: fetch again for the new ones.
                    if (lat != Settings.WeatherLat || lon != Settings.WeatherLon || fahrenheit != Settings.WeatherFahrenheit)
                    {
                        RefreshWeather(false);
                        return;
                    }
                    if (now != null) { Data.Weather = now; Data.WeatherError = null; Notify(now); }
                    else if (Data.Weather == null) Data.WeatherError = "Weather unavailable (offline?)";
                    if (!hidden) Face.Render();
                    UpdateSky();
                    wxDrawer.Follow(true);
                });
            }) { IsBackground = true }.Start();
        }

        // Called by the settings window: a new place (or units) means the old reading no longer applies.
        public void SetWeatherPlace(Place place)
        {
            if (place != null)
            {
                Settings.WeatherName = place.Name;
                Settings.WeatherLat = place.Lat;
                Settings.WeatherLon = place.Lon;
                Settings.WeatherCountry = place.Country ?? "";
                Settings.WeatherRegion = place.Region ?? "";
            }
            Data.Weather = null;
            Data.WeatherError = null;
            Settings.Save();
            if (!hidden) Face.Render();
            UpdateSky();
            wxDrawer.Follow(true);
            RefreshWeather(false);
            if (Settings.HolidayCountry.Length == 0) LoadHolidays(null);
        }

        // A tray pop-up for each new official warning, and one when rain is less than an hour away.
        readonly HashSet<string> told = new HashSet<string>();

        void Notify(WeatherNow w)
        {
            if (!Settings.WeatherNotify || tray == null) return;
            foreach (var a in w.Alerts)
            {
                if (a.Level < 2 && !a.Official) continue; // forecast heads-ups show on the widget only
                if (!told.Add("alert:" + a.Id + ":" + DateTime.Today.ToString("yyyyMMdd"))) continue;
                balloonClick = OpenWeatherFromTray;
                tray.ShowBalloonTip(8000, "⚠ " + a.Title, Settings.WeatherName + (a.Expires > DateTime.Now ? " · until " + a.Expires.ToString("ddd h:mm tt", CultureInfo.CurrentCulture) : ""),
                    a.Level >= 2 ? ToolTipIcon.Warning : ToolTipIcon.Info);
                return; // one at a time; the next fetch tells the next
            }
            if (w.RainAt > DateTime.Now && w.RainAt <= DateTime.Now.AddMinutes(70) && told.Add("rain:" + w.RainAt.ToString("yyyyMMddHH")))
            {
                balloonClick = OpenWeatherFromTray;
                tray.ShowBalloonTip(6000, "☂ " + w.RainSoon, "Take an umbrella if you're heading out.", ToolTipIcon.Info);
            }
        }

        void OpenWeatherFromTray()
        {
            if (Data.Weather == null) return;
            ShowWidget();
            if (!WeatherOpen) { full.AnchorWeather(); ToggleWeather(); }
        }

        public void OpenWeatherSite()
        {
            if (!Settings.HasWeatherPlace) return;
            var inv = CultureInfo.InvariantCulture;
            Open("https://weather.com/weather/today/l/" + Settings.WeatherLat.ToString("0.####", inv) + "," + Settings.WeatherLon.ToString("0.####", inv));
        }

        // ---- holidays and linked calendars ----------------------------------
        // This year's and next year's, in the background; done gets how many were found this year,
        // or -1 if the country isn't covered or couldn't be reached.
        public void LoadHolidays(Action<int> done)
        {
            holidayYear = DateTime.Today.Year;
            if (!Settings.Holidays) { Calendar.SetExtra(CalendarItem.Holiday, new List<CalendarItem>()); if (done != null) done(0); return; }
            string country = Settings.HolidayCountryOrDefault, region = Settings.HolidayRegionOrDefault;
            int year = holidayYear;
            new Thread(() =>
            {
                var a = Holidays.Get(year, country, region);
                var b = Holidays.Get(year + 1, country, region);
                Post(() =>
                {
                    var all = (a ?? new List<CalendarItem>()).Concat(b ?? new List<CalendarItem>()).ToList();
                    Calendar.SetExtra(CalendarItem.Holiday, all);
                    if (done != null) done(a == null ? -1 : all.Count(i => i.When.Year == year));
                });
            }) { IsBackground = true }.Start();
        }

        public void RefreshLinked(Action<string> done)
        {
            var urls = Settings.LinkedUrls.ToArray();
            if (urls.Length == 0) { Calendar.SetExtra(CalendarItem.Linked, new List<CalendarItem>()); if (done != null) done(""); return; }
            new Thread(() =>
            {
                var items = new List<CalendarItem>();
                int failed = 0;
                foreach (var url in urls)
                    try { items.AddRange(LinkedCalendar.Parse(LinkedCalendar.Download(url), DateTime.Today.AddDays(-45), DateTime.Today.AddDays(400))); }
                    catch (Exception) { failed++; }
                Post(() =>
                {
                    if (failed < urls.Length || items.Count > 0) Calendar.SetExtra(CalendarItem.Linked, items);
                    if (done != null)
                        done(failed == urls.Length ? "Couldn't load " + (urls.Length == 1 ? "that calendar" : "those calendars") + ". Check the address and your connection."
                             : items.Count + " events loaded" + (failed > 0 ? "; " + failed + " address(es) didn't load." : "."));
                });
            }) { IsBackground = true }.Start();
        }

        void OnCalendarChanged()
        {
            calDrawer.Render();
            RefreshUpcoming();
        }

        // The Date card widens while an entry is coming up (MainWidget.RefreshUpcoming). Against the
        // right edge of the screen the widget grows and shrinks to the left, so it stays there. The
        // Full face's calendar shows the next reminder too, so it redraws.
        void RefreshUpcoming()
        {
            var before = main.Bounds;
            bool changed = main.RefreshUpcoming();
            if (snapshotDir != null) return;
            if (Face != main)
            {
                if (!hidden) full.Render();
                return;
            }
            if (!changed) return;
            var wa = Screen.FromRectangle(before).WorkingArea;
            if (wa.Right - before.Right <= S(SnapDistance))
            {
                main.Location = new Point(before.Right - main.PixelSize.Width, before.Top);
                Settings.X = main.Left;
                Settings.Save();
            }
            main.Render();
            KeepOnScreen(main);
            FollowDrawers();
        }

        // ---- drawers --------------------------------------------------------
        // One pop-out at a time: opening one closes the others.
        void Toggle(Drawer drawer, Action opening = null)
        {
            if (drawer.IsOpen) drawer.CloseDrawer();
            else
            {
                foreach (var d in Drawers) if (d != drawer) d.CloseDrawer();
                if (opening != null) opening();
                drawer.Open();
            }
            Face.Render();
        }

        public void ToggleNetwork() { Toggle(netDrawer); }
        public void TogglePlayer() { Toggle(playerDrawer); }

        // The player opened on its library (the music strip's and section's library button).
        public void OpenPlayerLibrary()
        {
            playerDrawer.ShowTab(1);
            if (!playerDrawer.IsOpen) Toggle(playerDrawer);
        }

        public void ToggleTools() { Toggle(toolsDrawer); }
        public void ToggleToday() { Toggle(todayDrawer); }
        public void ToggleSpeakers() { Toggle(spkDrawer); }
        public void ShowSpeakers() { ShowWidget(); if (!spkDrawer.IsOpen) Toggle(spkDrawer); }
        public void ToggleDownloads() { Toggle(dlDrawer); }

        // The New download window (a link typed or pasted in), and the browser link's setup window.
        public void NewDownload()
        {
            if (Downloads == null) return;
            new NewDownloadForm(Downloads, null, null).Show();
        }

        public void OpenBrowserSetup() { BrowserSetupForm.ShowFor(this); }

        public void ToggleSystem() { Toggle(sysDrawer); }

        // The public address, looked up when the network pop-out opens (at most every 10 minutes)
        // (the Full face's Network card no longer shows it).
        DateTime publicIpAt = DateTime.MinValue;
        public string PublicAddress { get { return netDrawer.PublicAddress; } }
        public bool LookingUpPublicIp { get { return netDrawer.LookingUp; } }
        public void LookUpPublicIp(int maxAgeMinutes = 10)
        {
            if (netDrawer.LookingUp || DateTime.Now - publicIpAt < TimeSpan.FromMinutes(maxAgeMinutes) && netDrawer.PublicAddress != null) return;
            netDrawer.LookingUp = true;
            new Thread(() =>
            {
                string ip = PublicIp.Get();
                Post(() =>
                {
                    netDrawer.LookingUp = false;
                    if (ip != null) { netDrawer.PublicAddress = ip; publicIpAt = DateTime.Now; }
                    else if (netDrawer.PublicAddress == null) netDrawer.PublicAddress = "Not available";
                    netDrawer.Render();
                    if (!hidden) Face.Render();
                });
            }) { IsBackground = true }.Start();
        }

        public void ConfirmResetNetworkUsage()
        {
            string msg = "Reset the data used to zero?\n\nSince " + Settings.NetSince.ToString("d MMM yyyy") + ":\n" +
                         Fmt.Down + " " + Fmt.Bytes(Settings.NetTotalDown) + " downloaded,  " + Fmt.Up + " " + Fmt.Bytes(Settings.NetTotalUp) + " uploaded";
            if (MessageBox.Show(netDrawer.Visible ? (IWin32Window)netDrawer : Face, msg, AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Settings.NetTotalDown = Settings.NetTotalUp = Settings.NetTodayDown = Settings.NetTodayUp = 0;
            Settings.NetSince = DateTime.Now;
            Settings.Save();
            netDrawer.Render();
            if (!hidden) Face.Render();
        }

        public void ToggleCalendar() { Toggle(calDrawer, () => calDrawer.ShowDay(DateTime.Today)); }

        public void ToggleWeather()
        {
            bool opening = !wxDrawer.IsOpen;
            Toggle(wxDrawer);
            if (opening) RefreshWeather(false);
        }

        public void CloseDrawers()
        {
            bool was = Drawers.Any(d => d.IsOpen);
            foreach (var d in Drawers) d.CloseDrawer();
            if (was && !hidden) Face.Render();
        }

        void FollowDrawers()
        {
            foreach (var d in Drawers) d.Follow();
        }

        // ---- the Windows volume (the LED meter on both faces) ----------------
        public void SetVolume(float v)
        {
            Data.Audio.SetVolume((float)Math.Round(Math.Max(0, Math.Min(1, v)) * 100) / 100);
            Face.Render();
        }

        public void ToggleMute()
        {
            Data.Audio.ToggleMute();
            Face.Render();
        }

        // ---- the two faces --------------------------------------------------
        // Switches between Mini and Full (the menus and Settings > General). Only one face shows:
        // the pop-outs and the power panel close, the player plays on, and the other face comes up
        // where it was last (the first time Full shows: at the top of the primary screen's right edge).
        public void SetLayout(FaceLayout layout)
        {
            if (Settings.Layout == layout) return;
            foreach (var d in Drawers) d.CloseDrawer();
            if (powerPanel != null && !powerPanel.IsDisposed) powerPanel.Close();
            var old = Face;
            Settings.Layout = layout;
            Settings.Save();
            if (settingsForm != null && !settingsForm.IsDisposed) settingsForm.MarkLayout();
            if (hidden)
            {
                // Placed now, so it comes up in its place when the widget is shown again.
                var f = Face;
                f.Size = f.PixelSize;
                PlaceFace(f);
                UpdateSky();
                return;
            }
            old.Hide();
            ShowFace();
        }

        // Places the active face, draws it and shows it.
        void ShowFace()
        {
            var f = Face;
            f.Size = f.PixelSize;
            PlaceFace(f);
            f.TopMost = Settings.TopMost;
            Data.Audio.ReadVolume();
            f.Render();
            f.Show();
            f.Render();
            f.RecheckHover(); // a part left lit when it was hidden (e.g. by the menu's Layout) goes dark
            UpdateSky();
            if (FullSpectrum && !locked) meterTimer.Start();
        }

        // ---- moving and sizing ----------------------------------------------
        public void BeginMove() { }

        // Each face remembers its own place.
        void SaveFacePlace()
        {
            var f = Face;
            if (f == full) { Settings.FullX = f.Left; Settings.FullY = f.Top; }
            else { Settings.X = f.Left; Settings.Y = f.Top; }
        }

        public void EndMove()
        {
            SaveFacePlace();
            Settings.Save();
            FollowDrawers();
        }

        public void MainMoved() { FollowDrawers(); }

        // The active face's size (dragging its corner, or Ctrl + scroll).
        public void Resize(float size)
        {
            size = Math.Max(Settings.MinSize, Math.Min(Settings.MaxSize, size));
            // The tall face grows no taller than its screen.
            if (Settings.Layout == FaceLayout.Full)
                size = full.FitSize(size, Screen.FromRectangle(full.Bounds).WorkingArea.Height - 2 * S(EdgeMargin));
            if (Math.Abs(size - FaceSize) < 0.001f) return;
            if (Settings.Layout == FaceLayout.Full) Settings.FullSize = size;
            else Settings.Size = size;
            Face.Render();
        }

        public void EndResize()
        {
            var f = Face;
            KeepOnScreen(f);
            SaveFacePlace();
            Settings.Save();
            f.Render();
            FollowDrawers();
        }

        // After a card was moved, resized or turned on or off: the widget changes size to fit.
        public void EndLayout()
        {
            main.RefreshUpcoming();
            Settings.Save();
            if (hidden) return;
            Face.Render();
            KeepOnScreen(Face);
            FollowDrawers();
        }

        // The Size menu and Settings: the pop-outs' size only. The widget keeps its own size, which
        // changes only by dragging its corner (or Ctrl + scroll).
        public void SetSize(float size)
        {
            Settings.PopupSize = Math.Max(Settings.MinSize, Math.Min(Settings.MaxSize, size));
            Settings.Save();
            foreach (var d in Drawers) d.Follow(true);
        }

        // A card's colour, from its right-click menu (Empty = its own); its pop-out follows it.
        public void SetCardColor(CardKind kind, Color c)
        {
            var card = Settings.Cards.FirstOrDefault(x => x.Kind == kind);
            if (card == null) return;
            card.Color = c;
            Settings.Save();
            if (!hidden) Face.Render();
            foreach (var d in Drawers) d.Follow(true);
        }

        IEnumerable<Drawer> Drawers { get { return new Drawer[] { calDrawer, wxDrawer, netDrawer, sysDrawer, playerDrawer, todayDrawer, spkDrawer, dlDrawer, toolsDrawer }; } }

        // Where the widget dropped at `at` ends up: its edges stick to the screen's edges.
        public Point SnapPos(Point at, Size size)
        {
            var wa = Screen.FromRectangle(new Rectangle(at, size)).WorkingArea;
            int m = S(EdgeMargin), snap = S(SnapDistance), x = at.X, y = at.Y;
            if (Math.Abs(x - wa.Left) < snap) x = wa.Left + m;
            if (Math.Abs(wa.Right - (x + size.Width)) < snap) x = wa.Right - size.Width - m;
            if (Math.Abs(y - wa.Top) < snap) y = wa.Top + m;
            if (Math.Abs(wa.Bottom - (y + size.Height)) < snap) y = wa.Bottom - size.Height - m;
            return new Point(x, y);
        }

        // Puts a face where it was last, or (never placed, or that screen is gone) at the top of
        // the primary screen's right edge. Full, the first time, also shrinks to fit the screen's
        // height if it's too tall for it.
        void PlaceFace(FaceWindow f)
        {
            bool isFull = f == full;
            int sx = isFull ? Settings.FullX : Settings.X, sy = isFull ? Settings.FullY : Settings.Y;
            var size = f.PixelSize;
            var saved = new Rectangle(sx, sy, size.Width, size.Height);
            if (sx != int.MinValue && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(saved)))
            {
                f.Location = saved.Location;
                if (isFull) FitFull();
                KeepOnScreen(f);
                return;
            }
            var wa = Screen.PrimaryScreen.WorkingArea;
            if (isFull)
            {
                int m = S(EdgeMargin);
                f.Location = new Point(wa.Right - size.Width - m, wa.Top + m);
                if (FitFull()) size = f.PixelSize;
                f.Location = new Point(wa.Right - size.Width - m, wa.Top + m);
            }
            else f.Location = new Point(wa.Right - size.Width - S(12), wa.Top + S(12));
        }

        // The tall Full face never stands taller than the screen it's on (a small laptop screen, a
        // monitor unplugged, the taskbar moved): it shrinks to fit, down to the smallest size.
        // Returns whether it shrank.
        bool FitFull()
        {
            var wa = Screen.FromRectangle(new Rectangle(full.Location, full.PixelSize)).WorkingArea;
            float fit = full.FitSize(Settings.FullSize, wa.Height - 2 * S(EdgeMargin));
            if (fit >= Settings.FullSize - 0.0001f) return false;
            Settings.FullSize = fit;
            full.Size = full.PixelSize;
            if (full.Visible) full.Render();
            return true;
        }

        public void KeepOnScreen(Form f)
        {
            var wa = Screen.FromRectangle(f.Bounds).WorkingArea;
            int x = Math.Max(wa.Left, Math.Min(f.Left, wa.Right - f.Width));
            int y = Math.Max(wa.Top, Math.Min(f.Top, wa.Bottom - f.Height));
            if (x != f.Left || y != f.Top) f.Location = new Point(x, y);
        }

        // Settings > General: the active face back to its first place.
        public void ResetPosition()
        {
            if (Face == full) Settings.FullX = int.MinValue; else Settings.X = int.MinValue;
            PlaceFace(Face);
            EndMove();
            ShowWidget();
        }

        // The three views (Settings > General > Layout, and the widget menu): 0 Mini, 1 Full (the widget
        // faces) or 2 Taskbar only (the strip in the taskbar; the widget stays away until the strip or the
        // tray icon is clicked). Full or Mini stays chosen underneath, for when the widget comes back.
        public int View { get { return Settings.TaskbarOnly ? 2 : (int)Settings.Layout; } }

        public void SetView(int view)
        {
            if (view == 2)
            {
                if (!Settings.TaskbarOnly)
                {
                    Settings.TaskbarOnly = true;
                    Settings.Save();
                    if (!hidden) ToggleHidden();
                    UpdateTaskbarStrip();
                }
            }
            else
            {
                Settings.TaskbarOnly = false;
                Settings.Save();
                UpdateTaskbarStrip();
                SetLayout((FaceLayout)view);
                if (hidden) ShowWidget();
            }
            if (settingsForm != null && !settingsForm.IsDisposed) settingsForm.MarkLayout();
        }

        // The taskbar strip: shown only in the Taskbar only view.
        TaskbarStrip taskbarStrip;
        void UpdateTaskbarStrip()
        {
            if (snapshotDir != null) return;
            bool want = Settings.TaskbarOnly;
            if (want && (taskbarStrip == null || taskbarStrip.IsDisposed))
            {
                taskbarStrip = new TaskbarStrip(this);
                taskbarStrip.Show();
                taskbarStrip.Render();
            }
            else if (!want && taskbarStrip != null && !taskbarStrip.IsDisposed) { taskbarStrip.AllowClose = true; taskbarStrip.Close(); taskbarStrip = null; }
            else if (want) taskbarStrip.Render(); // new cards or size from Settings > Widgets show at once
        }

        public void ToggleWidget() { ToggleHidden(); }

        // The Full monitor's top-left button: the widget goes away into the taskbar strip. In the Full view
        // that turns the Taskbar only view on (which hides it); already there, it just hides the widget.
        public void HideToTaskbar()
        {
            if (!Settings.TaskbarOnly) SetView(2);
            else if (!hidden) ToggleHidden();
        }

        void ToggleHidden()
        {
            if (hidden) ShowWidget();
            else
            {
                hidden = true;
                meterTimer.Stop();
                skyTimer.Stop();
                Data.Audio.ResetMeter();
                // The whole monitor goes: both faces and every pop-out, at once.
                foreach (var d in Drawers) d.HideNow();
                if (powerPanel != null && !powerPanel.IsDisposed) powerPanel.Close();
                main.Hide();
                full.Hide();
            }
        }

        void ShowWidget()
        {
            if (!hidden) return;
            hidden = false;
            var f = Face;
            Data.Audio.ReadVolume();
            // The screens may have changed while it was hidden.
            if (f == full) FitFull();
            KeepOnScreen(f);
            f.Render(); // drawn fresh before it shows, so nothing stale flashes up
            f.Show();
            f.Render();
            f.RecheckHover(); // a part left lit when it was hidden (e.g. by the menu's Layout) goes dark
            UpdateSky();
            if (FullSpectrum && !locked) meterTimer.Start();
        }

        // Always on top stays on top: when another window comes to the front, the widget (and its
        // drawer) go back above it, without taking the focus.
        void OnForeground(IntPtr h, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (!Settings.TopMost || hidden) return;
            Face.KeepOnTop();
            foreach (var d in Drawers) d.KeepOnTop();
        }

        public void ApplyTopMost()
        {
            main.TopMost = full.TopMost = Settings.TopMost;
            foreach (var d in Drawers) d.TopMost = Settings.TopMost;
            Settings.Save();
        }

        // ---- buttons --------------------------------------------------------
        public static void Open(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception ex)
            {
                MessageBox.Show("Couldn't open " + target + "\n\n" + ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // The power panel by the widget's power button (a second click on the button closes it).
        // chosen: 1 Restart or 2 Shut down to ask "Are you sure?" straight away (the Full face's
        // icons). Beside the tall Full face, the panel opens at its side.
        public void ShowPowerMenu(Rectangle button, int chosen = -1)
        {
            if (powerPanel != null && !powerPanel.IsDisposed) { powerPanel.Close(); return; }
            CloseDrawers();
            powerPanel = new PowerPanel(this, button, chosen, Face.Tall ? Face.Bounds : (Rectangle?)null);
            powerPanel.FormClosed += delegate { powerPanel.Dispose(); };
            powerPanel.Show();
            powerPanel.Activate();
        }

        // Sleep, Restart or Shut down (0, 1, 2), once the power panel has asked "Are you sure?".
        public void DoPower(int which)
        {
            string what = PowerPanel.Names[which];
            Settings.Save();
            try
            {
                if (what == "Sleep") Application.SetSuspendState(PowerState.Suspend, false, false);
                else Process.Start(new ProcessStartInfo("shutdown.exe", what == "Restart" ? "/r /t 0" : "/s /t 0") { UseShellExecute = false, CreateNoWindow = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(Face, "Could not " + what.ToLowerInvariant() + ": " + ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ---- menu -----------------------------------------------------------
        // card: the widget card (or its pop-out) under the mouse, whose colour the menu then offers.
        CardKind? menuCard;
        public void ShowMenu(CardKind? card = null)
        {
            menuCard = card;
            menu.Show(Cursor.Position);
        }

        // The Windows colour picker for a card, with the cards' own colours as quick picks.
        void PickCardColor(CardKind kind)
        {
            var own = Settings.CardColor(kind);
            var quick = new[] { MainWidget.CpuCard, MainWidget.DateCard, MainWidget.WeatherCard, MainWidget.NetCard, MainWidget.HeaderColor,
                                Color.FromArgb(92, 52, 176), Color.FromArgb(196, 40, 140), Color.FromArgb(0, 150, 200), Color.FromArgb(70, 160, 60), Color.FromArgb(62, 72, 94) };
            using (var dialog = new ColorDialog { Color = own.IsEmpty ? MainWidget.OwnColor(kind) : own, FullOpen = true, AnyColor = true,
                                                 CustomColors = quick.Select(c => c.R | c.G << 8 | c.B << 16).ToArray() })
                if (dialog.ShowDialog() == DialogResult.OK) SetCardColor(kind, Color.FromArgb(255, dialog.Color));
        }

        void BuildMenu()
        {
            menu.Items.Clear();
            if (menuCard.HasValue)
            {
                var kind = menuCard.Value;
                string title = CardSetting.Title(kind);
                Add("Change " + title + " colour...", () => PickCardColor(kind));
                Add("Original " + title + " colour", () => SetCardColor(kind, Color.Empty)).Enabled = !Settings.CardColor(kind).IsEmpty;
                menu.Items.Add(new ToolStripSeparator());
            }
            Add(hidden ? "Show PC Manager" : "Hide PC Manager", ToggleHidden).Font = new Font(menu.Font, FontStyle.Bold);
            menu.Items.Add(new ToolStripSeparator());

            // The two views: Full (the tall column) or Taskbar only. Mini was removed in 2.3.3.
            bool isFull = Settings.Layout == FaceLayout.Full;
            Add("Full monitor", () => SetView(1)).Checked = View == 1;
            Add("Taskbar only", () => SetView(2)).Checked = View == 2;
            menu.Items.Add(new ToolStripSeparator());

            Add("Always on top", () => { Settings.TopMost = !Settings.TopMost; ApplyTopMost(); }).Checked = Settings.TopMost;
            var text = new ToolStripMenuItem("Text size");
            var texts = (ToolStripDropDownMenu)text.DropDown;
            texts.Renderer = menu.Renderer;
            texts.ShowImageMargin = false;
            texts.ShowCheckMargin = true;
            for (int i = 0; i < Settings.TextSizeNames.Length; i++)
            {
                int v = i;
                text.DropDownItems.Add(new ToolStripMenuItem(Settings.TextSizeNames[i], null, delegate { SetTextSize(v); }) { Checked = Settings.TextSize == i });
            }
            menu.Items.Add(text);
            if (!isFull)
            {
                Add("Compact cards", () => SetCompact(!Settings.CompactCards)).Checked = Settings.CompactCards;
                Add("Music strip", () => { Settings.MusicStrip = !Settings.MusicStrip; ApplySettings(); }).Checked = Settings.MusicStrip;
            }
            // Pop-out size is offered on Mini only.
            if (!isFull)
            {
                var size = new ToolStripMenuItem("Pop-out size");
                var drop = (ToolStripDropDownMenu)size.DropDown;
                drop.Renderer = menu.Renderer;
                drop.ShowImageMargin = false;
                drop.ShowCheckMargin = true;
                for (int i = 0; i < Settings.SizeSteps.Length; i++)
                {
                    float v = Settings.SizeSteps[i];
                    size.DropDownItems.Add(new ToolStripMenuItem(Settings.SizeNames[i], null, delegate { SetSize(v); }) { Checked = Math.Abs(Settings.PopupSizeOrDefault - v) < 0.02f });
                }
                size.DropDownItems.Add(new ToolStripSeparator());
                size.DropDownItems.Add(new ToolStripMenuItem("Size the widget by dragging its corner") { Enabled = false });
                menu.Items.Add(size);
            }
            // The windows and casting, then Settings and Exit.
            menu.Items.Add(new ToolStripSeparator());
            Add("PC tools", ToggleTools);
            AddManagerMenu();
            menu.Items.Add(new ToolStripSeparator());
            Add("Settings...", () => OpenSettings()).Font = new Font(menu.Font, FontStyle.Bold);
            Add("Exit", Exit);
        }

        ToolStripMenuItem Add(string text, Action action)
        {
            var item = new ToolStripMenuItem(text, null, delegate { action(); });
            menu.Items.Add(item);
            return item;
        }

        void AddManagerMenu()
        {
            Add("Downloads", () => OpenManager(ManagerTab.Downloads));
        }

        // The widget's downloads row: shown while something downloads or waits.
        bool dlWasActive;
        public bool DownloadsActive { get { return Downloads != null && Downloads.Items.Any(i => i.Status == PCManager.Downloads.Status.Downloading || i.Status == PCManager.Downloads.Status.Queued); } }
        public string DownloadsText
        {
            get
            {
                if (Downloads == null) return "";
                var live = Downloads.Items.Where(i => i.Status == PCManager.Downloads.Status.Downloading || i.Status == PCManager.Downloads.Status.Queued).ToList();
                if (live.Count == 0) return "";
                var running = live.Where(i => i.Status == PCManager.Downloads.Status.Downloading).ToList();
                string head = live.Count == 1 ? "Downloading " + live[0].FileName : "Downloading " + live.Count + " files";
                if (running.Count > 0 && running.All(i => i.Size > 0))
                    head += " · " + (int)(running.Sum(i => (double)i.Done) * 100 / Math.Max(1, running.Sum(i => (double)i.Size))) + "%";
                if (Downloads.TotalSpeed > 0) head += " · " + PCManager.Downloads.Format.Bytes((long)Downloads.TotalSpeed) + "/s";
                return head;
            }
        }

        void OnDownloadsTick()
        {
            if (toasts != null) toasts.Tick();
            bool active = DownloadsActive;
            if (active != dlWasActive) { dlWasActive = active; ApplySettings(); }
            else if (active && !hidden) Face.Render();
            if (dlDrawer.IsOpen) dlDrawer.Follow(true); // its rows and their progress
        }

        // Download pop-ups: a strip per download that fills up as it goes (DownloadToasts.cs).
        DownloadToasts toasts;

        public void OpenManager(ManagerTab tab) { ManagerForm.Show(this, tab); }

        // Settings > Downloads changed: saved, the speed limit and the queue follow, and the browsers are told.
        public void DownloadSettingsChanged()
        {
            if (Downloads == null) return;
            var s = Downloads.Settings;
            s.Save();
            PCManager.Downloads.SpeedLimit.BytesPerSecond = Math.Max(0, s.SpeedLimitKB) * 1024L;
            Downloads.Pump();
            if (Bridge != null) Bridge.Broadcast(BrowserLink.Config(s));
            if (dlDrawer.IsOpen) dlDrawer.Follow(true);
        }

        // ---- downloads --------------------------------------------------------
        void StartDownloads()
        {
            try { File.Delete(PCManager.Downloads.AppPaths.ExitedFlag); } catch (Exception logEx) { Log.Error(logEx); }
            // The engine posts its news back to this thread: make sure a UI context exists before it is built.
            if (System.Threading.SynchronizationContext.Current == null)
                System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Forms.WindowsFormsSynchronizationContext());
            var engine = PCManager.Downloads.Settings.Load();
            Downloads = new PCManager.Downloads.DownloadManager(engine, PCManager.Downloads.HostRules.Load());
            Downloads.Load();
            toasts = new DownloadToasts(this);
            Downloads.Completed += OnDownloadDone;
            Downloads.Failed += OnDownloadFailed;
            Downloads.Ticked += OnDownloadsTick;
            Downloads.AllDone += OnAllDownloadsDone;
            Bridge = new Bridge(Post);
            Bridge.Message += (c, m) =>
            {
                try { BrowserLink.Handle(this, c, m); }
                catch (Exception ex)
                {
                    object id;
                    m.TryGetValue("id", out id);
                    Bridge.Reply(c, id, new Dictionary<string, object> { { "error", ex.Message } });
                }
            };
            Bridge.Start();
            clipWatch = new ClipboardWatch(this);
            updateTimer = new System.Windows.Forms.Timer { Interval = 6 * 3600 * 1000 };
            updateTimer.Tick += delegate { QuietUpdateCheck(); };
            updateTimer.Start();
            TimerService.Init(this);
            PowerTimer.Init(this);
            AutoActions.Load();
            var first = new System.Windows.Forms.Timer { Interval = 45000 };
            first.Tick += delegate { first.Stop(); first.Dispose(); QuietUpdateCheck(); WeeklyDue(); };
            first.Start();
            BrowserRegistration.Register();
            OfferBrowserSetup();
            PCManager.Downloads.SpeedLimit.BytesPerSecond = Math.Max(0, engine.SpeedLimitKB) * 1024L;
            BrowserLink.Refreshed += d => Inform("Link refreshed", d.FileName + " carries on with its new link.");
        }

        // The browser walkthrough opens by itself when the installer asked for it (--browser-setup), and
        // once, on the first start where no browser is linked after a few seconds. Never again after that:
        // Settings > Downloads > Set up a browser opens it whenever it's wanted.
        void OfferBrowserSetup()
        {
            if (PCManager.Settings.ReadOnly) return;
            bool asked = Program.SetupBrowserOnStart;
            string flag = Path.Combine(PCManager.Downloads.AppPaths.Data, "browser-setup-offered");
            if (!asked && File.Exists(flag)) return;
            var t = new System.Windows.Forms.Timer { Interval = asked ? 1500 : 12000 };
            t.Tick += delegate
            {
                t.Stop(); t.Dispose();
                if (!asked && Bridge.Browsers.Count > 0) return; // already linked
                try { Directory.CreateDirectory(Path.GetDirectoryName(flag)); File.WriteAllText(flag, DateTime.Now.ToString("s")); } catch (Exception logEx) { Log.Error(logEx); }
                OpenBrowserSetup();
            };
            t.Start();
        }
        // "When all downloads finish": sleep / hibernate / shut down, after a countdown that can be cancelled. One time only.
        void OnAllDownloadsDone()
        {
            var s = Downloads.Settings;
            string action = s.AfterAll;
            if (action == null || action == "none" || PowerAction.Describe(action).Length == 0) return;
            s.AfterAll = "none";
            s.Save();
            PowerAction.Countdown(action, 60, delegate { });
        }

        void OnDownloadDone(PCManager.Downloads.DownloadItem d)
        {
            // Finished audio joins the library (without starting to play over what is playing).
            if (Player.IsMusic(d.FilePath) && !Player.Queue.Exists(q => string.Equals(q, d.FilePath, StringComparison.OrdinalIgnoreCase)))
                Player.Add(new[] { d.FilePath }, false);
            if (Downloads.Settings.PlaySounds) Chime.Done();
            if (toasts != null) toasts.Finished(d);
            if (!hidden) ApplySettings();
        }

        void OnDownloadFailed(PCManager.Downloads.DownloadItem d)
        {
            if (Downloads.Settings.PlaySounds) Chime.Failed();
            if (toasts != null) toasts.Failed(d);
        }

        // A finished download: music plays in the built-in player, anything else opens with its own app.
        public void OpenDownload(PCManager.Downloads.DownloadItem d)
        {
            if (d.Status != PCManager.Downloads.Status.Completed || !File.Exists(d.FilePath)) { OpenManager(ManagerTab.Downloads); return; }
            if (Player.IsMusic(d.FilePath))
            {
                Player.Add(new[] { d.FilePath }, false);
            if (Downloads.Settings.PlaySounds) Chime.Done();
                int i = Player.Queue.FindIndex(p => string.Equals(p, d.FilePath, StringComparison.OrdinalIgnoreCase));
                if (i >= 0) Player.PlayIndex(i);
            }
            else DlShell.Open(d.FilePath);
        }

        public void OpenSettings(int tab = -1)
        {
            if (settingsForm == null || settingsForm.IsDisposed)
            {
                settingsForm = new SettingsForm(this);
                settingsForm.Show();
            }
            if (tab >= 0) settingsForm.ShowTab(tab);
            if (settingsForm.WindowState == FormWindowState.Minimized) settingsForm.WindowState = FormWindowState.Normal;
            settingsForm.Activate();
        }

        // Called by the settings window after a change.
        public void ApplySettings()
        {
            Settings.Save();
            ApplyTopMost();
            UpdateTaskbarStrip();
            if (hidden) return;
            if (Face == full) FitFull();
            KeepOnScreen(Face);
            Face.Render();
            FollowDrawers();
        }

        // Text size and compact cards (the menu and Settings): both faces change size with them.
        public void SetTextSize(int size)
        {
            Settings.TextSize = Math.Max(0, Math.Min(3, size));
            main.RefreshUpcoming();
            ApplySettings();
        }

        public void SetCompact(bool on)
        {
            Settings.CompactCards = on;
            main.RefreshUpcoming();
            ApplySettings();
        }

        // The Calendar window, open on a day (and an entry to change, or ready to add one).
        public void OpenCalendar(DateTime day, CalendarItem item, bool add)
        {
            if (calendarForm == null || calendarForm.IsDisposed)
            {
                calendarForm = new CalendarForm(this);
                calendarForm.Show();
            }
            if (calendarForm.WindowState == FormWindowState.Minimized) calendarForm.WindowState = FormWindowState.Normal;
            calendarForm.ShowDay(day, item, add);
            calendarForm.Activate();
        }

        // Once a second: due reminders join the popup (which plays a sound and stays until answered).
        void CheckReminders()
        {
            var due = Calendar.Due(DateTime.Now);
            if (due.Count == 0) return;
            if (reminderPopup == null || reminderPopup.IsDisposed) reminderPopup = new ReminderPopup(this);
            reminderPopup.Add(due);
        }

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
                    main.Render();
                    main.RefreshUpcoming();
                    Save(main.Snapshot(), "widget.png");
                    // Compact cards, and the extra large text (read-only: never saved).
                    bool wasCompact = Settings.CompactCards;
                    int wasText = Settings.TextSize;
                    Settings.CompactCards = true;
                    main.RefreshUpcoming();
                    main.Render();
                    Save(main.Snapshot(), "widget-compact.png");
                    Settings.CompactCards = false;
                    Settings.TextSize = 3;
                    main.RefreshUpcoming();
                    main.Render();
                    Save(main.Snapshot(), "widget-xl.png");
                    Settings.TextSize = 0;
                    main.RefreshUpcoming();
                    main.Render();
                    Save(main.Snapshot(), "widget-small.png");
                    Settings.CompactCards = wasCompact;
                    Settings.TextSize = wasText;
                    // Every card on the row (read-only: never saved).
                    var wasShow = Settings.Cards.Select(cc => cc.Show).ToList();
                    foreach (var cc in Settings.Cards) cc.Show = true;
                    main.RefreshUpcoming();
                    main.Render();
                    Save(main.Snapshot(), "widget-all-cards.png");
                    for (int ci = 0; ci < Settings.Cards.Count; ci++) Settings.Cards[ci].Show = wasShow[ci];
                    main.RefreshUpcoming();
                    main.Render();
                    SnapWidgetStates();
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
                    Caster.FakeForSnapshot("Living Room speaker", CastState.Casting, null);
                    Caster.Volume = 0.62; Caster.Lag = 1.2;
                    Save(spkDrawer.DrawForSnapshot(PopupK), "speakers.png");
                    full.Render();
                    Save(full.Snapshot(), "full-casting.png");
                    Caster.FakeForSnapshot(null, CastState.Idle, null);
                    Caster.Volume = -1; Caster.Lag = -1;
                    Save(spkDrawer.DrawForSnapshot(PopupK), "speakers-idle.png");
                    spkDrawer.Preview = null;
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
                    // A power timer running (read-only: never saved): the panel, the Mini pill and the Full pill.
                    PowerTimer.Set("shutdown", DateTime.Now.Add(new TimeSpan(1, 24, 37)));
                    Save(PowerPanel.Snapshot(PopupK, -1), "power-timer-on.png");
                    main.Render();
                    Save(main.Snapshot(), "widget-power-timer.png");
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
                    // PCM_BENCHFACE=full skips the Mini run.
                    if (string.Equals(Environment.GetEnvironmentVariable("PCM_BENCHFACE"), "full", StringComparison.OrdinalIgnoreCase))
                        RunFullBench(benchSeconds, ExitThread);
                    else RunBench(benchSeconds, () => RunFullBench(benchSeconds, ExitThread));
                }
                else ExitThread();
            };
            poll.Start();
            // Sampling runs on the normal timer once the CPU counters are ready.
        }

        // The widget's header and volume bar in each state, with a made-up track ("Tum Hi Ho") so
        // they can be seen without playing anything. Nothing on the PC is changed.
        void SnapWidgetStates()
        {
            Player.FakeForSnapshot("Tum Hi Ho", "Arijit Singh", PlayState.Playing);
            main.Render();
            Save(main.Snapshot(), "widget-playing.png");
            main.Preview(true, -1, true);
            Save(main.Snapshot(), "widget-player-open-muted.png");
            // Paused, with a title too long to fit, and the mouse over the Power button.
            Player.FakeForSnapshot("Channa Mereya (From \"Ae Dil Hai Mushkil\") - Extended Version", "Arijit Singh, Pritam", PlayState.Paused);
            main.Preview(false, 1, false);
            Save(main.Snapshot(), "widget-paused-long.png");
            main.Preview(false, -1, false);
            Player.FakeForSnapshot(null, null, PlayState.Stopped);
            main.Render();
            Save(main.Snapshot(), "widget-empty.png");

            // The casting row (a made-up speaker, nothing is cast): casting, then a problem.
            Player.FakeForSnapshot("Tum Hi Ho", "Arijit Singh", PlayState.Playing);
            Caster.FakeForSnapshot("Living Room speaker", CastState.Casting, null);
            main.Render();
            Save(main.Snapshot(), "widget-casting.png");
            Caster.FakeForSnapshot("Living Room speaker", CastState.Reconnecting, "Lost the speaker, reconnecting");
            main.Render();
            Save(main.Snapshot(), "widget-casting-problem.png");
            Caster.FakeForSnapshot(null, CastState.Idle, null);
            Player.FakeForSnapshot(null, null, PlayState.Stopped);
            main.Render();

            SnapDownloads();

            // The LED meter in its states, made up from the real volume (the PC's sound isn't
            // touched): silent; mid; a peak mark held above a falling bar; a beat; muted.
            Player.FakeForSnapshot("Tum Hi Ho", "Arijit Singh", PlayState.Playing);
            var a = Data.Audio;
            float v = a.Available ? Math.Max(0.3f, a.Volume) : 0;
            SnapMeter("meter-silent.png", 0, 0, 0, false);
            SnapMeter("meter-mid.png", 0.55f * v, 0.6f * v, 0, false);
            SnapMeter("meter-peakhold.png", 0.32f * v, 0.93f * v, 0, false);
            SnapMeter("meter-beat.png", 0.9f * v, 0.95f * v, 0.85f, false);
            SnapMeter("meter-muted.png", 0.55f * v, 0.6f * v, 0, true);
            a.ResetMeter();
            Player.EndFake();
            main.Render();
        }

        // Made-up downloads (nothing is fetched or saved): the widget's downloads row and the three tabs of the main window.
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
            main.Render();
            Save(main.Snapshot(), "widget-downloading.png");
            Save(dlDrawer.DrawForSnapshot(PopupK), "downloads.png");
            full.Render();
            Save(full.Snapshot(), "full-downloading.png");
            Caster.FakeForSnapshot("Living Room speaker", CastState.Casting, null);
            main.Render();
            Save(main.Snapshot(), "widget-casting-and-downloading.png");
            ManagerForm.Snap(this, snapshotDir);
            Caster.FakeForSnapshot(null, CastState.Idle, null);
            Downloads.Items.Clear();
            main.Render();
        }

        void SnapMeter(string name, float level, float hold, float beat, bool muted)
        {
            var a = Data.Audio;
            a.Level = level;
            a.PeakHold = hold;
            a.Beat = beat;
            main.Preview(false, -1, muted);
            Save(main.Snapshot(), name);
            main.Preview(false, -1, false);
        }

        // PCM_BENCH=<seconds> (with --snapshot): shows the widget off screen and times the process's
        // CPU with the meter animating on a made-up beat, then with no sound (the normal slow
        // cadence), and writes bench.txt. Nothing on the PC is changed and nothing is heard.
        void RunBench(int seconds, Action done)
        {
            var a = Data.Audio;
            main.Location = new Point(-6000, -6000);
            main.Show();
            main.Render();
            var report = new StringBuilder();
            var proc = Process.GetCurrentProcess();
            var clock = Stopwatch.StartNew();
            // What one whole frame and one meter-only frame cost.
            a.Level = 0.5f; a.PeakHold = 0.6f; a.Beat = 0.5f;
            for (int i = 0; i < 5; i++) main.Render();
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 40; i++) main.Render();
            double full = sw.Elapsed.TotalMilliseconds / 40;
            sw.Restart();
            for (int i = 0; i < 200; i++) main.RenderMeter();
            double meterOnly = sw.Elapsed.TotalMilliseconds / 200;
            sw.Restart();
            bool vc;
            for (int i = 0; i < 200; i++) a.Tick(out vc);
            double tick = sw.Elapsed.TotalMilliseconds / 200;
            sw.Restart();
            using (var bmp = new Bitmap(main.Width, main.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                Gfx.Prepare(g);
                for (int i = 0; i < 40; i++) V3Glass.Frame(g, new RectangleF(0, 0, main.Width, main.Height), main.K, 30 * main.K);
            }
            double frame = sw.Elapsed.TotalMilliseconds / 40;
            // A meter-only frame must come out exactly as a whole frame would: draw one meter state
            // whole, move the meter to another state with RenderMeter, and compare with that state
            // drawn whole.
            int differ = 0;
            {
                a.Level = 0.2f; a.PeakHold = 0.9f; a.Beat = 0;
                main.Render();
                a.Level = 0.75f; a.PeakHold = 0.8f; a.Beat = 0.6f;
                main.RenderMeter();
                using (var partial = main.Snapshot())
                {
                    main.Render();
                    using (var whole = main.Snapshot())
                        for (int y = 0; y < whole.Height; y++)
                            for (int x = 0; x < whole.Width; x++)
                                if (partial.GetPixel(x, y) != whole.GetPixel(x, y)) differ++;
                }
            }
            a.ResetMeter();
            main.Render();
            report.AppendLine("Meter-only frame vs whole frame: " + differ + " pixels differ");
            report.AppendLine("Whole frame " + full.ToString("0.00", CultureInfo.InvariantCulture) + " ms (glass frame alone " + frame.ToString("0.00", CultureInfo.InvariantCulture) +
                              " ms), meter-only frame " + meterOnly.ToString("0.000", CultureInfo.InvariantCulture) + " ms, audio tick " + tick.ToString("0.000", CultureInfo.InvariantCulture) + " ms");
            var rnd = new Random(1);
            // About 120 bpm: a kick every half second over a busy, wavering mix.
            a.FakePeak = () =>
            {
                double t = clock.Elapsed.TotalSeconds, beatT = t % 0.5;
                double p = 0.32 + 0.12 * Math.Sin(t * 7.3) + 0.08 * rnd.NextDouble() + 0.55 * Math.Exp(-beatT * 14);
                return (float)Math.Max(0, Math.Min(1, p));
            };
            Action<string, Action> phase = null;
            int frames = 0;
            EventHandler count = (s, e) => frames++;
            meterTimer.Tick += count;
            phase = (label, next) =>
            {
                proc.Refresh();
                var cpu0 = proc.TotalProcessorTime;
                var t0 = clock.Elapsed;
                frames = 0;
                var wait = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
                wait.Tick += delegate
                {
                    wait.Stop();
                    wait.Dispose();
                    proc.Refresh();
                    double cpu = (proc.TotalProcessorTime - cpu0).TotalMilliseconds, wall = (clock.Elapsed - t0).TotalMilliseconds;
                    report.AppendLine(label + ": " + (100 * cpu / wall).ToString("0.00", CultureInfo.InvariantCulture) + "% of one core over " +
                                      (wall / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " s, meter ticks " + frames +
                                      " (" + (frames * 1000 / wall).ToString("0.0", CultureInfo.InvariantCulture) + "/s), widget " + main.Width + "x" + main.Height + " px");
                    next();
                };
                wait.Start();
            };
            volumeTimer.Start();
            phase("Playing (made-up beat)", () =>
            {
                a.FakePeak = () => 0f;
                phase("Silent", () =>
                {
                    a.FakePeak = null;
                    phase("Real output level (whatever the PC is playing now)", () =>
                    {
                        meterTimer.Tick -= count;
                        meterTimer.Stop();
                        volumeTimer.Stop();
                        report.AppendLine("Partial pushes Windows refused (fell back to whole): " + LayeredWindow.AreaFallbacks);
                        File.WriteAllText(Path.Combine(snapshotDir, "bench.txt"), report.ToString());
                        done();
                    });
                });
            });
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
            main.Render();
            Save(main.Snapshot(), "widget-music.png");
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
            main.Hide();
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

        public void Exit()
        {
            timer.Stop();
            volumeTimer.Stop();
            meterTimer.Stop();
            skyTimer.Stop();
            weatherTimer.Stop();
            linkedTimer.Stop();
            if (hook != IntPtr.Zero) UnhookWinEvent(hook);
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerMode;
            Settings.Save();
            DayLog.Save();
            if (tray != null)
            {
                tray.Visible = false; // otherwise a dead icon lingers in the tray
                tray.Dispose();
            }
            if (trayIcon != null) trayIcon.Dispose();
            if (taskbarStrip != null && !taskbarStrip.IsDisposed) { taskbarStrip.AllowClose = true; taskbarStrip.Close(); }
            if (settingsForm != null && !settingsForm.IsDisposed) settingsForm.Close();
            if (calendarForm != null && !calendarForm.IsDisposed) calendarForm.Close();
            if (reminderPopup != null && !reminderPopup.IsDisposed) reminderPopup.Close();
            if (CastExtras != null) CastExtras.Dispose(); // gives the PC its sound back first
            Caster.Dispose();
            if (clipWatch != null) clipWatch.Dispose();
            if (Downloads != null)
            {
                try { Directory.CreateDirectory(PCManager.Downloads.AppPaths.Data); File.WriteAllText(PCManager.Downloads.AppPaths.ExitedFlag, ""); } catch (Exception logEx) { Log.Error(logEx); }
                Downloads.Shutdown();
            }
            Player.Dispose();
            foreach (var w in new LayeredWindow[] { calDrawer, wxDrawer, netDrawer, sysDrawer, playerDrawer, todayDrawer, spkDrawer, dlDrawer, toolsDrawer, main, full })
            {
                w.AllowClose = true;
                w.Close();
            }
            ExitThread();
        }

        delegate void WinEventDelegate(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")]
        static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventDelegate proc, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    }

    // ------------------------------------------------------------- tray icon --
    // PC Manager's tray icon, drawn in code at the tray's own size so it stays crisp at any display
    // scaling: a small monitor with a bright pulse line across its screen, on a tile in the
    // widget's neon colours (cyan, violet, pink). System Monitor 2's is a dark tile with a blue graph.
    static class TrayArt
    {
        public static Bitmap Draw(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            float s = size;
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                // The tile: a diagonal neon gradient with a soft gloss over the top.
                var tile = new RectangleF(0, 0, s, s);
                using (var path = Gfx.Rounded(tile, s * 0.22f))
                {
                    using (var b = new LinearGradientBrush(new PointF(-1, -1), new PointF(s + 1, s + 1), MainWidget.EdgeA, MainWidget.EdgeC))
                    {
                        b.InterpolationColors = new ColorBlend
                        {
                            Colors = new[] { Color.FromArgb(0, 200, 255), MainWidget.EdgeB, Color.FromArgb(255, 60, 170) },
                            Positions = new[] { 0f, 0.5f, 1f },
                        };
                        g.FillPath(b, path);
                    }
                    var state = g.Save();
                    g.SetClip(path);
                    var gloss = new RectangleF(0, 0, s, s * 0.45f);
                    using (var b = Gfx.Vertical(gloss, Color.FromArgb(70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))) g.FillRectangle(b, gloss);
                    g.Restore(state);
                }

                // The monitor: a white bezel round a dark screen, on a short stand. Snapped to whole
                // pixels so the small sizes stay sharp.
                float bx = (float)Math.Round(s * 0.13f), by = (float)Math.Round(s * 0.16f);
                float bw = s - 2 * bx, bh = (float)Math.Round(s * 0.56f);
                float rim = Math.Max(1, (float)Math.Round(s * 0.07f));
                var bezel = new RectangleF(bx, by, bw, bh);
                Gfx.FillRounded(g, bezel, Math.Max(1.5f, s * 0.09f), Color.White);
                var screen = RectangleF.Inflate(bezel, -rim, -rim);
                Gfx.FillRounded(g, screen, Math.Max(0.5f, s * 0.05f), Color.FromArgb(16, 20, 44));
                float neckW = Math.Max(2, (float)Math.Round(s * 0.14f)), neckH = Math.Max(1, (float)Math.Round(s * 0.09f));
                float baseW = (float)Math.Round(s * 0.44f), baseH = Math.Max(1, (float)Math.Round(s * 0.07f));
                using (var b = new SolidBrush(Color.White))
                {
                    g.FillRectangle(b, (s - neckW) / 2, bezel.Bottom, neckW, neckH);
                    Gfx.FillRounded(g, new RectangleF((s - baseW) / 2, bezel.Bottom + neckH, baseW, baseH), baseH / 2, Color.White);
                }

                // The pulse: flat, a sharp beat up and down, then flat again.
                float[] xs = { 0f, 0.26f, 0.38f, 0.52f, 0.64f, 0.74f, 1f };
                float[] ys = { 0.6f, 0.6f, 0.08f, 0.94f, 0.42f, 0.6f, 0.6f };
                var inner = RectangleF.Inflate(screen, -Math.Max(0.5f, s * 0.03f), -Math.Max(0.5f, s * 0.06f));
                var pts = new PointF[xs.Length];
                for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(inner.X + xs[i] * inner.Width, inner.Y + ys[i] * inner.Height);
                float lw = Math.Max(1.25f, s * 0.08f);
                // Kept on the screen, so its glow and round ends don't spill onto the white bezel.
                using (var clip = Gfx.Rounded(screen, Math.Max(0.5f, s * 0.05f))) g.SetClip(clip);
                if (s >= 24)
                    using (var glow = new Pen(Color.FromArgb(90, 80, 255, 170), lw * 2.4f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLines(glow, pts);
                using (var pen = new Pen(Color.FromArgb(110, 255, 170), lw) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLines(pen, pts);
            }
            return bmp;
        }

        // An icon of it at size pixels. The handle GetHicon makes is copied, then destroyed.
        public static Icon MakeIcon(int size)
        {
            using (var bmp = Draw(Math.Max(16, size)))
            {
                IntPtr h = bmp.GetHicon();
                try
                {
                    using (var icon = Icon.FromHandle(h)) return (Icon)icon.Clone();
                }
                finally { DestroyIcon(h); }
            }
        }

        // For --snapshot: a small image blown up with hard pixel edges, to check it pixel by pixel.
        public static Bitmap Enlarge(Bitmap src, int times)
        {
            var big = new Bitmap(src.Width * times, src.Height * times, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(big))
            {
                g.Clear(Color.FromArgb(32, 36, 48)); // about the colour of a dark taskbar
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(src, new Rectangle(0, 0, big.Width, big.Height));
            }
            return big;
        }

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);
    }
}
