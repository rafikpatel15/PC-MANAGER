// PC Manager - one frosted light-glass desktop widget: live CPU, network speeds, today's date
// and weather on coloured cards. The date opens a calendar drawer, the weather a forecast drawer. Build with build.cmd (uses the C# compiler bundled with Windows'
// .NET Framework, so PCManager.exe runs on any Windows 10/11 machine with nothing to install).
//
// Free and open-source software under the MIT License (see LICENSE).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("PC Manager")]
[assembly: System.Reflection.AssemblyProduct("PC Manager")]
[assembly: System.Reflection.AssemblyDescription("PC Manager")]
[assembly: System.Reflection.AssemblyCompany("INNOVATION HUB")]
[assembly: System.Reflection.AssemblyCopyright("Copyright (c) 2026 Rafik Patel. MIT License.")]
[assembly: System.Reflection.AssemblyVersion("2.3.19.0")]
[assembly: System.Reflection.AssemblyFileVersion("2.3.19.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("2.3.19")] // shown by the installer and About

namespace PCManager
{
    static class AppInfo
    {
        public const string Name = "PC Manager";
        public const string Credit = "Created for INNOVATION HUB by RAFIK PATEL";
        public const string Disclaimer =
            "Free and open-source software, released under the MIT License. " +
            "It is provided \"as is\", without warranty of any kind, express or implied. " +
            "The author is not liable for any claim, damages or other liability arising from its use.";

        public static string Version { get { return Application.ProductVersion; } }
    }

    // Dark theme for the settings and calendar windows and the menus.
    static class Theme
    {
        public static readonly Color Panel = Color.FromArgb(20, 22, 30);
        public static readonly Color Track = Color.FromArgb(34, 38, 50);
        public static readonly Color Card = Color.FromArgb(27, 30, 40);
        public static readonly Color Text = Color.FromArgb(236, 239, 244);
        public static readonly Color Muted = Color.FromArgb(150, 160, 178);
        public static readonly Color MenuHover = Color.FromArgb(44, 48, 62);
        public static readonly Color Selected = Color.FromArgb(0, 84, 102);
        public static readonly Color Cyan = Color.FromArgb(0, 229, 255);
        public static readonly Color Magenta = Color.FromArgb(234, 64, 251);
        public static readonly Color Green = Color.FromArgb(0, 230, 118);
        public static readonly Color Amber = Color.FromArgb(255, 171, 0);
        public static readonly Color Red = Color.FromArgb(255, 90, 90);
    }

    // Starts a program, file, folder or link and lets go of the process handle at once (Process.Start
    // hands back a Process holding a handle until the garbage collector gets to it).
    static class Launch
    {
        public static void Run(System.Diagnostics.ProcessStartInfo info) { using (System.Diagnostics.Process.Start(info)) { } }
        public static void Run(string file) { using (System.Diagnostics.Process.Start(file)) { } }
        public static void Run(string file, string args)
        {
            using (args == null ? System.Diagnostics.Process.Start(file) : System.Diagnostics.Process.Start(file, args)) { }
        }
    }

    static class Fmt
    {
        public static readonly string Down = ((char)0x2193).ToString();
        public static readonly string Up = ((char)0x2191).ToString();

        public static string Bytes(double b)
        {
            string[] u = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (b >= 1024 && i < u.Length - 1) { b /= 1024; i++; }
            return b.ToString(i == 0 ? "0" : b < 100 ? "0.0" : "0") + " " + u[i];
        }

        public static string Rate(double bytesPerSec) { string n, u; RateParts(bytesPerSec, out n, out u); return n + " " + u; }

        // Live network speed (widget, taskbar strip, tray, Network pop-out and monitor): the real
        // transfer speed in bytes per second, like a file download ("230 KB/s", "25.3 MB/s"); the user
        // asked on 2027-01-02 (Task Manager-style Kbps/Mbps bits from 2026-12-26 until then). The
        // Speed test keeps Mbps, as internet plans are sold in it.
        public static string NetRate(double bytesPerSec) { return Rate(bytesPerSec); }
        public static void NetRateParts(double bytesPerSec, out string number, out string unit) { RateParts(bytesPerSec, out number, out unit); }

        // A speed split into its number and unit, e.g. "13.4" and "KB/s".
        // Speeds start at KB/s ("0.4 KB/s", not "417 B/s"), so the unit doesn't jump about when quiet.
        public static void RateParts(double bytesPerSec, out string number, out string unit)
        {
            if (bytesPerSec < 1024)
            {
                number = (Math.Max(0, bytesPerSec) / 1024).ToString("0.0");
                unit = "KB/s";
                return;
            }
            string s = Bytes(bytesPerSec);
            int sp = s.LastIndexOf(' ');
            number = s.Substring(0, sp);
            unit = s.Substring(sp + 1) + "/s";
        }

        public static string Percent(double fraction) { return (fraction * 100).ToString("0") + "%"; }

        // A sound device's name without Windows' generic wrapper: "Speakers (2- Jabra SPEAK 510 USB)"
        // -> "Jabra SPEAK 510 USB". Names that start with something specific (a monitor's) stay whole.
        static readonly System.Text.RegularExpressions.Regex GenericDevice = new System.Text.RegularExpressions.Regex(
            @"^\s*(Speakers?|Headphones?|Headset( Earphone| Microphone)?|Earphones?|Line( Out)?|Digital (Output|Audio)|Output)\s*\((.+)\)\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        public static string Device(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            var m = GenericDevice.Match(name);
            string s = m.Success ? m.Groups[5].Value : name;
            s = System.Text.RegularExpressions.Regex.Replace(s, @"^\d+\s*-\s*", "");
            s = s.Replace("(R)", "").Replace("(TM)", "").Replace("®", "").Replace("™", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s{2,}", " ").Trim();
            return s.Length > 0 ? s : name;
        }

        public static string Temp(double t) { return Math.Round(t).ToString("0") + "°"; }

        public static string Hour(DateTime t) { return t.ToString("h tt", CultureInfo.CurrentCulture).ToLowerInvariant().Replace(" ", ""); }

        public static string Time(DateTime t) { return t.ToString("h:mm tt", CultureInfo.CurrentCulture); }

        // A link speed in bits per second, e.g. "1.0 Gbps".
        public static string BitRate(double bits)
        {
            string[] u = { "bps", "Kbps", "Mbps", "Gbps" };
            int i = 0;
            while (bits >= 1000 && i < u.Length - 1) { bits /= 1000; i++; }
            return bits.ToString(i == 0 ? "0" : bits < 100 ? "0.0" : "0") + " " + u[i];
        }

        // Up time as System Monitor v3 shows it: "04:12:09", or "3d 04:12" once past a day.
        public static string Uptime(TimeSpan t)
        {
            string hm = t.Hours.ToString("00") + ":" + t.Minutes.ToString("00");
            return t.Days == 0 ? hm + ":" + t.Seconds.ToString("00") : t.Days + "d " + hm;
        }

        // A track's time, e.g. "3:07" or "1:02:45".
        public static string Clock(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, double.IsNaN(seconds) ? 0 : seconds));
            return t.TotalHours >= 1 ? (int)t.TotalHours + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00") : (int)t.TotalMinutes + ":" + t.Seconds.ToString("00");
        }
    }

    // The widget's two faces: Mini (the card row) and Full (System Monitor v3's tall column).
    enum FaceLayout { Mini, Full }

    // ------------------------------------------------------------- settings --
    enum ButtonKind { Keys, App, WindowsUpdate }

    // One of the old Control buttons (a key combination, an app, or Windows Update). The widget no
    // longer shows them; they're only read and written back so older settings files still load.
    class ControlButton
    {
        public ButtonKind Kind;
        public string Name = "", Value = "";

        public string Label
        {
            get
            {
                if (Name.Length > 0) return Name;
                if (Kind == ButtonKind.WindowsUpdate) return "Windows Update";
                if (Kind == ButtonKind.App) return Path.GetFileNameWithoutExtension(Value.Trim('"'));
                return Value;
            }
        }

        public string Serialize() { return Kind + "|" + Name.Replace("|", "/") + "|" + Value.Replace("|", "/"); }

        public static ControlButton Parse(string s)
        {
            var p = s.Split('|');
            ButtonKind k;
            if (p.Length < 3 || !Enum.TryParse(p[0], out k)) return null;
            return new ControlButton { Kind = k, Name = p[1].Trim(), Value = p[2].Trim() };
        }

        public static List<ControlButton> Defaults()
        {
            return new List<ControlButton>
            {
                new ControlButton { Kind = ButtonKind.Keys, Name = "Clipboard", Value = "Win+V" },
                new ControlButton { Kind = ButtonKind.App, Name = "Control", Value = "control.exe" },
            };
        }
    }

    enum CardKind { Cpu, Date, Weather, Net, Tools, Memory, Disk, Battery, Uptime, Ping, Timer }

    // A time the internet stopped answering: from the first unanswered ping to the next answer.
    class Outage
    {
        public DateTime Start;
        public DateTime End = DateTime.MinValue; // MinValue while it's still down
        public bool Ongoing { get { return End == DateTime.MinValue; } }
        public TimeSpan Length { get { return (Ongoing ? DateTime.Now : End) - Start; } }
    }

    // One card in the widget's row: which, how wide (in widget units) and whether it shows.
    class CardSetting
    {
        public CardKind Kind;
        public float Width;
        public bool Show = true;
        public Color Color = Color.Empty; // chosen from the card's right-click menu; Empty = its own colour

        public static string Hex(Color c) { return c.IsEmpty ? "" : (c.ToArgb() & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture); }

        public static Color FromHex(string s)
        {
            int n;
            return s != null && s.Length == 6 && int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out n) ? Color.FromArgb(255, Color.FromArgb(n)) : Color.Empty;
        }

        public static float DefaultWidth(CardKind k) { return k == CardKind.Cpu ? 76 : k == CardKind.Date ? 66 : k == CardKind.Weather ? 100 : k == CardKind.Net ? 84 : 78; }
        public static float MinWidth(CardKind k) { return k == CardKind.Cpu ? 56 : k == CardKind.Date ? 52 : k == CardKind.Weather ? 84 : k == CardKind.Net ? 72 : 60; }
        public const float MaxWidth = 240;

        public static string Title(CardKind k)
        {
            switch (k)
            {
                case CardKind.Cpu: return "CPU";
                case CardKind.Date: return "Date";
                case CardKind.Weather: return "Weather";
                case CardKind.Net: return "Network";
                case CardKind.Tools: return "PC tools";
                case CardKind.Memory: return "Memory";
                case CardKind.Disk: return "Disk space";
                case CardKind.Battery: return "Battery";
                case CardKind.Uptime: return "Up time";
                case CardKind.Ping: return "Ping";
                default: return "Timer";
            }
        }

        public static List<CardSetting> Defaults()
        {
            // The four monitor cards and PC tools show at first; the others are one tick away in Settings > Widgets.
            return Enum.GetValues(typeof(CardKind)).Cast<CardKind>()
                .Select(k => new CardSetting { Kind = k, Width = DefaultWidth(k), Show = k <= CardKind.Net || k == CardKind.Tools }).ToList();
        }
    }

    class Settings
    {
        public const float DefaultRowHeight = 70, MinRowHeight = 52, MaxRowHeight = 130;
        public List<CardSetting> Cards = CardSetting.Defaults(); // in order, left to right
        public float RowHeight = DefaultRowHeight;

        public const int MaxButtons = 6;
        public const float MinSize = 0.35f, MaxSize = 2.2f;
        // The Pop-out size menu. (2.3.18 made every step 25% smaller; the user only wanted the pop-outs
        // narrower, so 2.3.19 put the steps back and made the pop-outs themselves narrower instead.)
        public static readonly float[] SizeSteps = { 0.8f, 1f, 1.25f, 1.5f };
        public static readonly string[] SizeNames = { "Small", "Normal", "Large", "Extra large" };

        public int X = int.MinValue, Y = int.MinValue; // int.MinValue = not placed yet
        public float Size = 1f;                         // the main widget, set only by dragging its corner (or Ctrl + scroll)
        // Which face shows, and the Full face's own place and size (each face keeps its own: a size
        // that suits the wide card row is not the one that suits the tall column).
        public FaceLayout Layout = FaceLayout.Full;               // Mini was removed in 2.3.3: always Full
        public int FullX = int.MinValue, FullY = int.MinValue;
        public float FullSize = 1f;
        public float PopupSize = float.NaN;             // the pop-outs, set by the Size menu or Settings; NaN = as the widget                         // 1 = 420 px wide at 100% display scaling
        public bool TopMost = true;
        public int OpacityPercent = 100;
        public string NetAdapterId = "";                // "" = the one with the internet connection
        public string WeatherName = "";
        public double WeatherLat = double.NaN, WeatherLon = double.NaN;
        public string WeatherCountry = "", WeatherRegion = ""; // two-letter codes, e.g. "CA", "ON"
        public bool WeatherFahrenheit;
        public bool WeatherNotify = true;               // tray pop-ups for warnings and rain on the way
        public int HistoryRange;                        // the pop-outs' graphs: 0 last minute, 1 hour, 2 day
        // Tray alerts, each with its threshold (percent).
        public bool AlertCpu = true, AlertMemory = true, AlertDisk = true, AlertInternet = true;
        public int AlertCpuPercent = 95, AlertMemoryPercent = 90, AlertDiskPercent = 90;
        // More alerts: battery low (percent), battery charged, the PC has been on for days, casting lost.
        public bool AlertBattery = true, AlertBatteryFull, AlertUptime, AlertCast = true;
        public int AlertBatteryPercent = 20, AlertUptimeDays = 7;
        public bool UpdateCheck = true;
        public string UpdateSeen = "";
        public bool Holidays = true;
        public string HolidayCountry = "", HolidayRegion = "";
        public List<string> LinkedUrls = new List<string>();
        // The old Control buttons: still read and kept in the file, but no longer shown on the widget.
        public List<ControlButton> Buttons = ControlButton.Defaults();
        public bool PowerButton = true;
        // Mini's music strip above the cards (song, prev/play/next, library).
        public bool MusicStrip = true;
        public bool TaskbarOnly;                            // the third view: only the strip in the taskbar, no widget
        public string TaskbarCards = "Cpu,Memory,Net";      // the cards the taskbar monitor shows (CardKind names)
        public int TaskbarSize = 1;                         // taskbar cards: 0 Small, 1 Medium, 2 Large
        public int TaskbarText = 1;                         // taskbar text: 0 Small, 1 Normal, 2 Large, 3 Extra large
        public bool TaskbarShows(CardKind k) { return (TaskbarCards ?? "").Split(',').Contains(k.ToString()); }
        public void SetTaskbarCard(CardKind k, bool on)
        {
            var set = TaskbarStrip.Choices.Where(c => c == k ? on : TaskbarShows(c));
            TaskbarCards = string.Join(",", set.Select(c => c.ToString()));
        }
        // Speakers: the last speaker (to pick it first and resume at start), whether casting was on when the app closed,
        // each speaker's volume (id:level;...), and whether the PC's own speakers go quiet while casting.
        public string CastLastId = "", CastLastName = "";
        public bool CastWas, CastResume = true, CastMutePc;
        public string CastVolumes = "";
        // Speaker Cast's options: let the speaker go after CastSilenceMin minutes of nothing playing;
        // fullscreen video and games play on the PC (in sync with the picture) while the speaker is muted.
        // CastMutedDevice / CastMutedSpeaker: what we muted, so the sound comes back even after a crash.
        public bool CastStopSilent = true, CastVideoOnPc = true;
        public int CastSilenceMin = 15;
        public string CastMutedDevice = "", CastMutedSpeaker = "";
        // The Full face: the cards turned off in Settings (names, comma-separated), and the calendar
        // card as the whole month (otherwise today's date and what's on).
        public string FullHidden = "";
        public bool CalendarFull;
        public bool FullShows(string card) { return !FullHidden.Split(',').Any(x => string.Equals(x.Trim(), card, StringComparison.OrdinalIgnoreCase)); }
        public void SetFullShows(string card, bool show)
        {
            var list = FullHidden.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0 && !string.Equals(x, card, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!show) list.Add(card);
            FullHidden = string.Join(",", list);
        }
        // The cards' text size (0 small, 1 normal, 2 large, 3 extra large), and compact cards (the
        // main reading only, shorter).
        public int TextSize = 1;
        public bool CompactCards;
        public static readonly string[] TextSizeNames = { "Small", "Normal", "Large", "Extra large" };
        public float TextScale { get { return TextSize == 0 ? 0.88f : TextSize == 2 ? 1.14f : TextSize == 3 ? 1.28f : 1f; } }
        // One-click cleanup: what it cleans.
        // Today: screen time per app and the daily report.
        public bool ScreenTime = true, DailyReport = true;
        // The player: the tone (Tone.Save), shuffle, and repeat (0 off, 1 all, 2 one). It has no
        // volume of its own (the widget's bar sets the Windows volume).
        public string PlayerTone = "";
        public bool PlayerShuffle;
        public int PlayerRepeat = 1;
        public bool Migrated;                           // Colors of Life's settings and calendar brought in
        // Data used: in total since NetSince (until Reset), and today.
        public long NetTotalDown, NetTotalUp, NetTodayDown, NetTodayUp;
        public DateTime NetSince = DateTime.Now, NetToday = DateTime.Today;
        // Today's internet drops (older days are dropped on load and at midnight).
        public List<Outage> Outages = new List<Outage>();

        public float PopupSizeOrDefault { get { return float.IsNaN(PopupSize) ? Size : PopupSize; } }

        // The colour chosen for a card (and its pop-out); Empty = its own.
        public Color CardColor(CardKind k) { var c = Cards.FirstOrDefault(x => x.Kind == k); return c == null ? Color.Empty : c.Color; }

        public bool HasWeatherPlace { get { return !double.IsNaN(WeatherLat) && !double.IsNaN(WeatherLon); } }

        // Holidays follow the weather's country until one is chosen.
        public string HolidayCountryOrDefault { get { return HolidayCountry.Length > 0 ? HolidayCountry : WeatherCountry; } }
        public string HolidayRegionOrDefault
        {
            get { return HolidayCountry.Length > 0 ? HolidayRegion : WeatherRegion; }
        }

        // Snapshot previews never write anything.
        public static bool ReadOnly;

        static readonly string FilePath = ChooseFilePath();
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // Installed copies (the uninstaller sits next to the exe) keep settings in %APPDATA%.
        // Portable copies keep them beside the exe, e.g. on a USB stick, when that folder is writable.
        static string ChooseFilePath()
        {
            string appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCManager", "settings.ini");
            string dir = Path.GetDirectoryName(Application.ExecutablePath);
            if (File.Exists(Path.Combine(dir, "unins000.exe"))) return appData;
            string local = Path.Combine(dir, "PCManager.ini");
            if (File.Exists(local)) return local;
            try
            {
                using (File.Create(local)) { }
                File.Delete(local); // probe only; Save() writes the real file
                return local;
            }
            catch (IOException) { return appData; }
            catch (UnauthorizedAccessException) { return appData; }
        }

        // The folder holding the settings, the calendar and the holidays.
        public static string Folder { get { return Path.GetDirectoryName(FilePath); } }

        public static bool Portable { get { return !FilePath.EndsWith(@"PCManager\settings.ini", StringComparison.OrdinalIgnoreCase); } }

        // PC Manager grew out of PC Monitor (a fork of System Monitor 2), so on its very first run it
        // starts from a copy of PC Monitor's settings, calendar and holidays (%APPDATA%\PCMonitor), or
        // SM2's (%APPDATA%\SystemMonitor). Those files are only read, never changed.
        static void SeedFromSystemMonitor2()
        {
            if (ReadOnly) return;
            foreach (string name in new[] { "PCMonitor", "SystemMonitor" })
                if (SeedFrom(name)) return;
        }

        static bool SeedFrom(string appDataName)
        {
            try
            {
                string from = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), appDataName);
                string ini = Path.Combine(from, "settings.ini");
                if (!File.Exists(ini)) return false;
                Directory.CreateDirectory(Folder);
                string cal = Path.Combine(from, "calendar.json"), calTo = Path.Combine(Folder, "calendar.json");
                if (File.Exists(cal) && !File.Exists(calTo)) File.Copy(cal, calTo);
                string hol = Path.Combine(from, "holidays"), holTo = Path.Combine(Folder, "holidays");
                if (Directory.Exists(hol))
                {
                    Directory.CreateDirectory(holTo);
                    foreach (var f in Directory.GetFiles(hol, "*.json"))
                    {
                        string dest = Path.Combine(holTo, Path.GetFileName(f));
                        if (!File.Exists(dest)) File.Copy(f, dest);
                    }
                }
                File.Copy(ini, FilePath); // last, so a failure above is retried next run
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) SeedFromSystemMonitor2();
                if (!File.Exists(FilePath)) return s;
                var buttons = new SortedDictionary<int, ControlButton>();
                bool buttonsSaved = false;
                float oldPopup = float.NaN, popup18 = float.NaN; // PopupSize (before 2.3.18), PopupScale (2.3.18)
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string key = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    int n;
                    bool b;
                    double d;
                    if (key.StartsWith("Button") && int.TryParse(key.Substring(6), out n))
                    {
                        var cb = ControlButton.Parse(v);
                        if (cb != null && n >= 1 && n <= MaxButtons) buttons[n] = cb;
                        continue;
                    }
                    switch (key)
                    {
                        case "X": if (int.TryParse(v, out n)) s.X = n; break;
                        case "Y": if (int.TryParse(v, out n)) s.Y = n; break;
                        case "WidgetSize":
                            if (double.TryParse(v, NumberStyles.Float, Inv, out d) && !double.IsNaN(d)) s.Size = (float)Math.Max(MinSize, Math.Min(MaxSize, d));
                            break;
                        case "PopupSize": if (double.TryParse(v, NumberStyles.Float, Inv, out d)) oldPopup = (float)d; break;
                        case "PopupScale": if (double.TryParse(v, NumberStyles.Float, Inv, out d)) popup18 = (float)d; break;
                        case "PopupZoom":
                            if (double.TryParse(v, NumberStyles.Float, Inv, out d) && !double.IsNaN(d)) s.PopupSize = (float)Math.Max(MinSize, Math.Min(MaxSize, d));
                            break;
                        case "TopMost": if (bool.TryParse(v, out b)) s.TopMost = b; break;
                        case "Opacity": if (int.TryParse(v, out n)) s.OpacityPercent = Math.Max(40, Math.Min(100, n)); break;
                        case "NetAdapter": s.NetAdapterId = v; break;
                        case "WeatherName": s.WeatherName = v; break;
                        case "WeatherLat": if (double.TryParse(v, NumberStyles.Float, Inv, out d)) s.WeatherLat = d; break;
                        case "WeatherLon": if (double.TryParse(v, NumberStyles.Float, Inv, out d)) s.WeatherLon = d; break;
                        case "WeatherCountry": s.WeatherCountry = v.ToUpperInvariant(); break;
                        case "WeatherRegion": s.WeatherRegion = v.ToUpperInvariant(); break;
                        case "WeatherFahrenheit": if (bool.TryParse(v, out b)) s.WeatherFahrenheit = b; break;
                        case "WeatherNotify": if (bool.TryParse(v, out b)) s.WeatherNotify = b; break;
                        case "HistoryRange": if (int.TryParse(v, out n)) s.HistoryRange = Math.Max(0, Math.Min(2, n)); break;
                        case "AlertCpu": if (bool.TryParse(v, out b)) s.AlertCpu = b; break;
                        case "AlertMemory": if (bool.TryParse(v, out b)) s.AlertMemory = b; break;
                        case "AlertDisk": if (bool.TryParse(v, out b)) s.AlertDisk = b; break;
                        case "AlertInternet": if (bool.TryParse(v, out b)) s.AlertInternet = b; break;
                        case "AlertBattery": if (bool.TryParse(v, out b)) s.AlertBattery = b; break;
                        case "AlertBatteryFull": if (bool.TryParse(v, out b)) s.AlertBatteryFull = b; break;
                        case "AlertUptime": if (bool.TryParse(v, out b)) s.AlertUptime = b; break;
                        case "AlertCast": if (bool.TryParse(v, out b)) s.AlertCast = b; break;
                        case "UpdateCheck": if (bool.TryParse(v, out b)) s.UpdateCheck = b; break;
                        case "UpdateSeen": s.UpdateSeen = v; break;
                        case "AlertBatteryPercent": if (int.TryParse(v, out n)) s.AlertBatteryPercent = Math.Max(5, Math.Min(60, n)); break;
                        case "AlertUptimeDays": if (int.TryParse(v, out n)) s.AlertUptimeDays = Math.Max(1, Math.Min(60, n)); break;
                        case "AlertCpuPercent": if (int.TryParse(v, out n)) s.AlertCpuPercent = Math.Max(50, Math.Min(100, n)); break;
                        case "AlertMemoryPercent": if (int.TryParse(v, out n)) s.AlertMemoryPercent = Math.Max(50, Math.Min(99, n)); break;
                        case "AlertDiskPercent": if (int.TryParse(v, out n)) s.AlertDiskPercent = Math.Max(50, Math.Min(99, n)); break;
                        case "Holidays": if (bool.TryParse(v, out b)) s.Holidays = b; break;
                        case "HolidayCountry": s.HolidayCountry = v.ToUpperInvariant(); break;
                        case "HolidayRegion": s.HolidayRegion = v.ToUpperInvariant(); break;
                        case "CalendarLinks":
                            s.LinkedUrls = v.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                            break;
                        case "ButtonsSaved": buttonsSaved = true; break;
                        case "NetTotalDown": long.TryParse(v, out s.NetTotalDown); break;
                        case "NetTotalUp": long.TryParse(v, out s.NetTotalUp); break;
                        case "NetTodayDown": long.TryParse(v, out s.NetTodayDown); break;
                        case "NetTodayUp": long.TryParse(v, out s.NetTodayUp); break;
                        case "NetSince":
                            DateTime since;
                            if (DateTime.TryParse(v, Inv, DateTimeStyles.RoundtripKind, out since)) s.NetSince = since;
                            break;
                        case "NetToday":
                            DateTime day;
                            if (DateTime.TryParseExact(v, "yyyy-MM-dd", Inv, DateTimeStyles.None, out day)) s.NetToday = day;
                            break;
                        case "Outages": // start+seconds,... e.g. 20261020151200+40
                            foreach (var o in v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                            {
                                var parts = o.Split('+');
                                DateTime start;
                                if (parts.Length == 2 && DateTime.TryParseExact(parts[0], "yyyyMMddHHmmss", Inv, DateTimeStyles.None, out start)
                                    && int.TryParse(parts[1], out n) && start.Date == DateTime.Today)
                                    s.Outages.Add(new Outage { Start = start, End = start.AddSeconds(n) });
                            }
                            break;
                        case "RowHeight":
                            if (double.TryParse(v, NumberStyles.Float, Inv, out d)) s.RowHeight = (float)Math.Max(MinRowHeight, Math.Min(MaxRowHeight, d));
                            break;
                        case "Cards":
                            // e.g. "Cpu:76:1,Date:66:1,Weather:128:1,Net:82:0"; any card it doesn't name is added at the end.
                            var cards = new List<CardSetting>();
                            foreach (var part in v.Split(','))
                            {
                                var bits = part.Split(':');
                                CardKind kind;
                                double w;
                                if (bits.Length < 3 || !Enum.TryParse(bits[0], out kind) || cards.Any(c => c.Kind == kind)) continue;
                                if (!double.TryParse(bits[1], NumberStyles.Float, Inv, out w)) w = CardSetting.DefaultWidth(kind);
                                cards.Add(new CardSetting { Kind = kind, Width = (float)Math.Max(CardSetting.MinWidth(kind), Math.Min(CardSetting.MaxWidth, w)), Show = bits[2] != "0", Color = CardSetting.FromHex(bits.Length > 3 ? bits[3] : null) });
                            }
                            foreach (var c in CardSetting.Defaults()) if (!cards.Any(x => x.Kind == c.Kind)) cards.Add(c);
                            s.Cards = cards;
                            break;
                        case "PowerButton": if (bool.TryParse(v, out b)) s.PowerButton = b; break;
                        case "MusicStrip": if (bool.TryParse(v, out b)) s.MusicStrip = b; break;
                    case "TaskbarOnly": if (bool.TryParse(v, out b)) s.TaskbarOnly = b; break;
                    case "TaskbarCards": s.TaskbarCards = v; break;
                    case "TaskbarSize": { int tsz; if (int.TryParse(v, out tsz)) s.TaskbarSize = Math.Max(0, Math.Min(2, tsz)); } break;
                    case "TaskbarText": { int ttx; if (int.TryParse(v, out ttx)) s.TaskbarText = Math.Max(0, Math.Min(3, ttx)); } break;
                        case "CastLastId": s.CastLastId = v; break;
                        case "CastLastName": s.CastLastName = v; break;
                        case "CastWas": if (bool.TryParse(v, out b)) s.CastWas = b; break;
                        case "CastResume": if (bool.TryParse(v, out b)) s.CastResume = b; break;
                        case "CastMutePc": if (bool.TryParse(v, out b)) s.CastMutePc = b; break;
                        case "CastVolumes": s.CastVolumes = v; break;
                        case "CastStopSilent": if (bool.TryParse(v, out b)) s.CastStopSilent = b; break;
                        case "CastVideoOnPc": if (bool.TryParse(v, out b)) s.CastVideoOnPc = b; break;
                        case "CastSilenceMin": if (int.TryParse(v, out n)) s.CastSilenceMin = Math.Max(1, Math.Min(240, n)); break;
                        case "CastMutedDevice": s.CastMutedDevice = v; break;
                        case "CastMutedSpeaker": s.CastMutedSpeaker = v; break;
                        case "FullHidden": s.FullHidden = v; break;
                        case "CalendarFull": if (bool.TryParse(v, out b)) s.CalendarFull = b; break;
                        case "TextSize": if (int.TryParse(v, out n)) s.TextSize = Math.Max(0, Math.Min(3, n)); break;
                        case "CompactCards": if (bool.TryParse(v, out b)) s.CompactCards = b; break;
                        case "ScreenTime": if (bool.TryParse(v, out b)) s.ScreenTime = b; break;
                        case "DailyReport": if (bool.TryParse(v, out b)) s.DailyReport = b; break;
                        // An unknown value (a newer or hand-edited file) keeps Mini.
                    case "Layout": s.Layout = FaceLayout.Full; break; // Mini was removed: old Mini settings open as Full
                        case "FullX": if (int.TryParse(v, out n)) s.FullX = n; break;
                        case "FullY": if (int.TryParse(v, out n)) s.FullY = n; break;
                        case "FullSize":
                            if (double.TryParse(v, NumberStyles.Float, Inv, out d) && !double.IsNaN(d)) s.FullSize = (float)Math.Max(MinSize, Math.Min(MaxSize, d));
                            break;
                        case "PlayerVolume": break; // older files: the player has no volume of its own any more
                        case "PlayerTone": s.PlayerTone = v; break;
                        case "PlayerShuffle": if (bool.TryParse(v, out b)) s.PlayerShuffle = b; break;
                        case "PlayerRepeat": if (int.TryParse(v, out n)) s.PlayerRepeat = Math.Max(0, Math.Min(2, n)); break;
                        case "MigratedColorsOfLife": if (bool.TryParse(v, out b)) s.Migrated = b; break;
                    }
                }
                if (buttonsSaved) s.Buttons = buttons.Values.ToList();
                // Older keys, used only when PopupZoom isn't saved yet: 2.3.18 saved its 25%-smaller size
                // as PopupScale, so that is put back (/ 0.75); before that, PopupSize is used as is.
                if (float.IsNaN(s.PopupSize))
                {
                    float was = !float.IsNaN(popup18) ? popup18 / 0.75f : oldPopup;
                    if (!float.IsNaN(was)) s.PopupSize = Math.Max(MinSize, Math.Min(MaxSize, was));
                }
            }
            catch (IOException logEx) { Log.Error(logEx); }
            catch (UnauthorizedAccessException logEx) { Log.Error(logEx); }
            return s;
        }

        public void Save()
        {
            if (ReadOnly) return;
            var lines = new List<string>
            {
                "X=" + X, "Y=" + Y, "WidgetSize=" + Size.ToString("0.###", Inv), "PopupZoom=" + PopupSizeOrDefault.ToString("0.###", Inv), "TopMost=" + TopMost, "Opacity=" + OpacityPercent,
                "NetAdapter=" + NetAdapterId,
                "WeatherName=" + WeatherName,
            };
            if (HasWeatherPlace)
            {
                lines.Add("WeatherLat=" + WeatherLat.ToString("R", Inv));
                lines.Add("WeatherLon=" + WeatherLon.ToString("R", Inv));
            }
            lines.Add("WeatherCountry=" + WeatherCountry);
            lines.Add("WeatherRegion=" + WeatherRegion);
            lines.Add("WeatherFahrenheit=" + WeatherFahrenheit);
            lines.Add("WeatherNotify=" + WeatherNotify);
            lines.Add("HistoryRange=" + HistoryRange);
            lines.Add("AlertCpu=" + AlertCpu);
            lines.Add("AlertCpuPercent=" + AlertCpuPercent);
            lines.Add("AlertMemory=" + AlertMemory);
            lines.Add("AlertMemoryPercent=" + AlertMemoryPercent);
            lines.Add("AlertDisk=" + AlertDisk);
            lines.Add("AlertDiskPercent=" + AlertDiskPercent);
            lines.Add("AlertInternet=" + AlertInternet);
            lines.Add("AlertBattery=" + AlertBattery);
            lines.Add("AlertBatteryPercent=" + AlertBatteryPercent);
            lines.Add("AlertBatteryFull=" + AlertBatteryFull);
            lines.Add("AlertUptime=" + AlertUptime);
            lines.Add("AlertUptimeDays=" + AlertUptimeDays);
            lines.Add("AlertCast=" + AlertCast);
            lines.Add("UpdateCheck=" + UpdateCheck);
            lines.Add("UpdateSeen=" + UpdateSeen);
            lines.Add("Holidays=" + Holidays);
            lines.Add("HolidayCountry=" + HolidayCountry);
            lines.Add("HolidayRegion=" + HolidayRegion);
            lines.Add("CalendarLinks=" + string.Join(" ", LinkedUrls));
            lines.Add("Cards=" + string.Join(",", Cards.Select(c => c.Kind + ":" + c.Width.ToString("0.#", Inv) + ":" + (c.Show ? "1" : "0") + (c.Color.IsEmpty ? "" : ":" + CardSetting.Hex(c.Color)))));
            lines.Add("RowHeight=" + RowHeight.ToString("0.#", Inv));
            lines.Add("NetTotalDown=" + NetTotalDown);
            lines.Add("NetTotalUp=" + NetTotalUp);
            lines.Add("NetSince=" + NetSince.ToString("o", Inv));
            lines.Add("NetTodayDown=" + NetTodayDown);
            lines.Add("NetTodayUp=" + NetTodayUp);
            lines.Add("NetToday=" + NetToday.ToString("yyyy-MM-dd", Inv));
            // One still under way is saved as it stands, so a restart keeps it as a finished drop.
            lines.Add("Outages=" + string.Join(",", Outages.Where(o => o.Start.Date == DateTime.Today)
                .Select(o => o.Start.ToString("yyyyMMddHHmmss", Inv) + "+" + (int)o.Length.TotalSeconds)));
            lines.Add("ButtonsSaved=True");
            for (int i = 0; i < Buttons.Count && i < MaxButtons; i++) lines.Add("Button" + (i + 1) + "=" + Buttons[i].Serialize());
            lines.Add("PowerButton=" + PowerButton);
            lines.Add("MusicStrip=" + MusicStrip);
            lines.Add("TaskbarOnly=" + TaskbarOnly);
            lines.Add("TaskbarCards=" + TaskbarCards);
            lines.Add("TaskbarSize=" + TaskbarSize);
            lines.Add("TaskbarText=" + TaskbarText);
            lines.Add("CastLastId=" + CastLastId);
            lines.Add("CastLastName=" + CastLastName);
            lines.Add("CastWas=" + CastWas);
            lines.Add("CastResume=" + CastResume);
            lines.Add("CastMutePc=" + CastMutePc);
            lines.Add("CastVolumes=" + CastVolumes);
            lines.Add("CastStopSilent=" + CastStopSilent);
            lines.Add("CastVideoOnPc=" + CastVideoOnPc);
            lines.Add("CastSilenceMin=" + CastSilenceMin);
            lines.Add("CastMutedDevice=" + CastMutedDevice);
            lines.Add("CastMutedSpeaker=" + CastMutedSpeaker);
            lines.Add("FullHidden=" + FullHidden);
            lines.Add("CalendarFull=" + CalendarFull);
            lines.Add("TextSize=" + TextSize);
            lines.Add("CompactCards=" + CompactCards);
            lines.Add("ScreenTime=" + ScreenTime);
            lines.Add("DailyReport=" + DailyReport);
            lines.Add("Layout=" + Layout);
            lines.Add("FullX=" + FullX);
            lines.Add("FullY=" + FullY);
            lines.Add("FullSize=" + FullSize.ToString("0.###", Inv));
            lines.Add("PlayerTone=" + PlayerTone);
            lines.Add("PlayerShuffle=" + PlayerShuffle);
            lines.Add("PlayerRepeat=" + PlayerRepeat);
            lines.Add("MigratedColorsOfLife=" + Migrated);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                string tmp = FilePath + ".tmp";
                File.WriteAllLines(tmp, lines);
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                else File.Move(tmp, FilePath);
            }
            catch (IOException logEx) { Log.Error(logEx); }
            catch (UnauthorizedAccessException logEx) { Log.Error(logEx); }
        }
    }

    // Start-at-sign-in via the per-user Run key (the installer's uninstaller removes it).
    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "PCManager";
        // Started by Windows with this flag, the app waits a while first, so it does not slow the sign-in.
        public const string Flag = "--startup";
        public const int DelaySeconds = 120;
        static string Command { get { return "\"" + Application.ExecutablePath + "\" " + Flag; } }

        // An older entry for this same copy (without the flag) is brought up to date; the entry of another copy is left alone.
        public static void Refresh()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    var v = k == null ? null : k.GetValue(ValueName) as string;
                    if (v != null && v != Command && v.IndexOf(Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) >= 0) k.SetValue(ValueName, Command);
                }
            }
            catch (Exception) { }
        }

        public static bool Enabled
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                        return k != null && k.GetValue(ValueName) != null;
                }
                catch (Exception) { return false; }
            }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue(ValueName, Command);
                    else k.DeleteValue(ValueName, false);
                }
            }
        }
    }

    // ----------------------------------------------------------- migration --
    // Once, on the first run of version 4: brings in what Colors of Life knew (weather place,
    // holidays, linked calendars, Control buttons, reminders and notes) and the reminders an
    // installed copy of System Monitor kept in %APPDATA%. Calendars are merged, never overwritten:
    // an entry already there (same day, time and text) is skipped.
    static class Migration
    {
        public static string Report = ""; // what was brought in, for the About tab and the log

        static string AppData { get { return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData); } }

        public static void Run(Settings s, CalendarStore cal)
        {
            if (s.Migrated) return;
            var done = new List<string>();
            string col = Path.Combine(AppData, "ColorsOfLife");
            var ini = ReadIni(Path.Combine(col, "settings.ini"));
            if (ini != null)
            {
                double lat, lon;
                if (double.TryParse(Get(ini, "lat", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out lat) &&
                    double.TryParse(Get(ini, "lon", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out lon))
                {
                    s.WeatherName = Get(ini, "city", s.WeatherName);
                    s.WeatherLat = lat;
                    s.WeatherLon = lon;
                    s.WeatherCountry = Get(ini, "country", "").ToUpperInvariant();
                    s.WeatherRegion = Get(ini, "region", "").ToUpperInvariant();
                    s.WeatherFahrenheit = Bool(Get(ini, "fahrenheit", "0"));
                    done.Add("weather for " + s.WeatherName);
                }
                s.WeatherNotify = Bool(Get(ini, "weather.notify", "1"));
                s.Holidays = Bool(Get(ini, "holidays", "1"));
                s.HolidayCountry = Get(ini, "holidays.country", "").ToUpperInvariant();
                s.HolidayRegion = Get(ini, "holidays.region", "").ToUpperInvariant();
                s.LinkedUrls = Get(ini, "calendar.links", "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                if (s.LinkedUrls.Count > 0) done.Add(s.LinkedUrls.Count + " linked calendar(s)");
                // Colors of Life's Control drawer: one key combination and one app (its defaults when unchanged).
                s.Buttons = new List<ControlButton>
                {
                    new ControlButton { Kind = ButtonKind.Keys, Name = Get(ini, "control.key1.name", "Clipboard"), Value = Get(ini, "control.key1.combo", "Win+V") },
                    new ControlButton { Kind = ButtonKind.App, Name = Get(ini, "control.app2.name", "Control"), Value = Get(ini, "control.app2.path", "control.exe") },
                };
                s.Buttons.RemoveAll(b => b.Value.Trim().Length == 0);
                s.PowerButton = true;
                done.Add("Control buttons");
                CopyHolidays(Path.Combine(col, "holidays"));
            }

            int added = 0;
            added += cal.Merge(CalendarStore.ReadFile(Path.Combine(col, "calendar.json")));
            string installed = Path.Combine(AppData, "SystemMonitor", "calendar.json");
            if (!string.Equals(Path.GetFullPath(installed), Path.GetFullPath(CalendarStore.FilePath), StringComparison.OrdinalIgnoreCase))
                added += cal.Merge(CalendarStore.ReadFile(installed));
            if (added > 0)
            {
                cal.Save();
                done.Add(added + " reminder(s) and note(s)");
            }

            s.Migrated = true;
            s.Save();
            Report = done.Count == 0 ? "Nothing to bring in." : "Brought in: " + string.Join(", ", done) + ".";
        }

        static void CopyHolidays(string from)
        {
            if (Settings.ReadOnly) return;
            try
            {
                if (!Directory.Exists(from)) return;
                string to = Path.Combine(Settings.Folder, "holidays");
                Directory.CreateDirectory(to);
                foreach (var f in Directory.GetFiles(from, "*.json"))
                {
                    string dest = Path.Combine(to, Path.GetFileName(f));
                    if (!File.Exists(dest)) File.Copy(f, dest);
                }
            }
            catch (Exception logEx) { Log.Error(logEx); } // only a cache: they're downloaded again when missing
        }

        static Dictionary<string, string> ReadIni(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in File.ReadAllLines(path))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) d[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
                return d;
            }
            catch (Exception) { return null; }
        }

        static string Get(Dictionary<string, string> d, string key, string fallback)
        {
            string v;
            return d.TryGetValue(key, out v) ? v : fallback;
        }

        static bool Bool(string v) { return v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase); }
    }

    static class Program
    {
        public static bool SetupBrowserOnStart;

        // The installer checks this name (AppMutex) to ask the user to close the app first.
        static string MutexName { get { return "PCManagerApp.SingleInstance" + PCManager.Downloads.AppPaths.InstanceTag; } }

        [STAThread]
        static void Main(string[] args)
        {
            // What nobody caught goes to the log too (these don't change how the app crashes or carries on).
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Fatal(e.ExceptionObject as Exception, "unhandled");
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) => Log.Fatal(e.Exception, "task");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // "PCManager.exe --snapshot=<folder>": draws the widget and both drawers with live data to
            // PNG files and exits, touching nothing (for checking the drawing without the desktop).
            string snap = args.Where(a => a.StartsWith("--snapshot=", StringComparison.OrdinalIgnoreCase)).Select(a => a.Substring(11).Trim('"')).FirstOrDefault();
            if (snap != null)
            {
                Settings.ReadOnly = true;
                Application.Run(new MonitorApp(false, snap));
                return;
            }

            string test = args.Where(a => a.StartsWith("--audiotest=", StringComparison.OrdinalIgnoreCase)).Select(a => a.Substring(12).Trim('"')).FirstOrDefault();
            if (test != null) { AudioTest.Run(test); return; }

            // "PCManager.exe --casttest[=speaker name]": speaker engine check, logs to %TEMP%\PCManager-cast.log.
            string ct = args.Where(a => a.StartsWith("--casttest", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            if (ct != null) { CastTest.Run(ct.Length > 11 ? ct.Substring(11).Trim('"') : ""); return; }

            // "--profile=<folder>": a separate data folder (tests); "--register"/"--unregister": the browser link, no window.
            string prof = args.Where(a => a.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase)).Select(a => a.Substring(10).Trim('"')).FirstOrDefault();
            if (prof != null) { try { PCManager.Downloads.AppPaths.Data = Path.GetFullPath(prof); } catch (Exception logEx) { Log.Error(logEx); } }
            if (args.Contains("--register", StringComparer.OrdinalIgnoreCase)) { BrowserRegistration.Register(); return; }
            if (args.Contains("--unregister", StringComparer.OrdinalIgnoreCase)) { BrowserRegistration.Unregister(); ContextMenus.RemoveAllExtras(); return; }
            // Right-click extras (PC tools > Context menu > Extras) run these and exit.
            if (args.Contains("--toggle-hidden", StringComparer.OrdinalIgnoreCase)) { RegTools.ToggleExplorerSetting("hidden"); return; }
            if (args.Contains("--toggle-extensions", StringComparer.OrdinalIgnoreCase)) { RegTools.ToggleExplorerSetting("ext"); return; }
            if (args.Contains("--restart-explorer", StringComparer.OrdinalIgnoreCase)) { RegTools.RestartExplorer(); return; }
            // What's using this? > Check as administrator relaunches as this: a window of its own (no tray icon, no widget).
            int wu = Array.FindIndex(args, a => a.StartsWith("--whats-using", StringComparison.OrdinalIgnoreCase));
            if (wu >= 0)
            {
                string target = args[wu].Length > 14 && args[wu][13] == '=' ? args[wu].Substring(14) : wu + 1 < args.Length ? args[wu + 1] : null;
                WhatsUsingWindow.RunStandalone(target == null ? null : target.Trim('"'));
                return;
            }

            // Started with Windows: wait two minutes, so the PC settles first. Opened by hand meanwhile,
            // that copy runs at once and this one then finds it running and leaves.
            if (args.Contains(Startup.Flag, StringComparer.OrdinalIgnoreCase)) Thread.Sleep(Startup.DelaySeconds * 1000);

            bool first;
            using (var mutex = new Mutex(true, MutexName, out first))
            {
                SetupBrowserOnStart = args.Contains("--browser-setup", StringComparer.OrdinalIgnoreCase);
                if (!first) return; // already running; its tray icon is the way in
                Startup.Refresh();
                // "PCManager.exe --settings" opens the settings window on launch.
                Application.Run(new MonitorApp(args.Contains("--settings", StringComparer.OrdinalIgnoreCase), null));
                GC.KeepAlive(mutex);
            }
        }
    }
}
