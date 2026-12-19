using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace PCManager
{
    // ------------------------------------------------------------ one day --
    // A day's record: how long the PC was in use and on which apps, the CPU's peak (when, and the
    // app using the most then) and average, memory's average and peak, and the data used. Kept as
    // a small text file per day in History beside the settings, for 30 days.
    sealed class DayStats
    {
        public DateTime Day = DateTime.Today;
        public long Active;                       // seconds in use (not idle, not locked)
        public double CpuPeak, CpuSum, RamSum, RamPeak;
        public long CpuN, RamN;
        public DateTime CpuPeakAt;
        public string CpuPeakApp = "";
        public long Down, Up;
        public readonly Dictionary<string, long> Apps = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        public double CpuAvg { get { return CpuN > 0 ? CpuSum / CpuN : 0; } }
        public double RamAvg { get { return RamN > 0 ? RamSum / RamN : 0; } }
        public bool Empty { get { return CpuN == 0 && Active == 0; } }

        public List<KeyValuePair<string, long>> TopApps(int n)
        {
            return Apps.Where(a => a.Value >= 60 || Apps.Count <= n).OrderByDescending(a => a.Value).Take(n).ToList();
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public void Save(string path)
        {
            var lines = new List<string>
            {
                "Day=" + Day.ToString("yyyy-MM-dd", Inv), "Active=" + Active,
                "CpuPeak=" + CpuPeak.ToString("0.#", Inv), "CpuPeakAt=" + CpuPeakAt.ToString("s", Inv), "CpuPeakApp=" + CpuPeakApp,
                "CpuSum=" + CpuSum.ToString("0.#", Inv), "CpuN=" + CpuN,
                "RamSum=" + RamSum.ToString("0.#", Inv), "RamN=" + RamN, "RamPeak=" + RamPeak.ToString("0.#", Inv),
                "Down=" + Down, "Up=" + Up,
            };
            foreach (var a in Apps) lines.Add("App=" + a.Value + "|" + a.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            File.WriteAllLines(tmp, lines, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }

        public static DayStats Load(string path)
        {
            var s = new DayStats();
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq), v = line.Substring(eq + 1);
                double d;
                long n;
                DateTime t;
                switch (key)
                {
                    case "Day": if (DateTime.TryParseExact(v, "yyyy-MM-dd", Inv, DateTimeStyles.None, out t)) s.Day = t; break;
                    case "Active": long.TryParse(v, out s.Active); break;
                    case "CpuPeak": if (double.TryParse(v, NumberStyles.Float, Inv, out d)) s.CpuPeak = d; break;
                    case "CpuPeakAt": if (DateTime.TryParse(v, Inv, DateTimeStyles.None, out t)) s.CpuPeakAt = t; break;
                    case "CpuPeakApp": s.CpuPeakApp = v; break;
                    case "CpuSum": if (double.TryParse(v, NumberStyles.Float, Inv, out d)) s.CpuSum = d; break;
                    case "CpuN": long.TryParse(v, out s.CpuN); break;
                    case "RamSum": if (double.TryParse(v, NumberStyles.Float, Inv, out d)) s.RamSum = d; break;
                    case "RamN": long.TryParse(v, out s.RamN); break;
                    case "RamPeak": if (double.TryParse(v, NumberStyles.Float, Inv, out d)) s.RamPeak = d; break;
                    case "Down": long.TryParse(v, out s.Down); break;
                    case "Up": long.TryParse(v, out s.Up); break;
                    case "App":
                        int bar = v.IndexOf('|');
                        if (bar > 0 && long.TryParse(v.Substring(0, bar), out n) && bar + 1 < v.Length) s.Apps[v.Substring(bar + 1)] = n;
                        break;
                }
            }
            return s;
        }

        public static string Duration(long seconds)
        {
            if (seconds < 60) return seconds + " s";
            long h = seconds / 3600, m = seconds % 3600 / 60;
            return h > 0 ? h + " h " + m + " min" : m + " min";
        }

        // One line, e.g. "Peak CPU 92% at 3:40 PM (Chrome), average RAM 41%, 12 GB downloaded."
        public string Summary()
        {
            var parts = new List<string>();
            if (CpuN > 0) parts.Add("Peak CPU " + CpuPeak.ToString("0") + "% at " + Fmt.Time(CpuPeakAt) + (CpuPeakApp.Length > 0 ? " (" + CpuPeakApp + ")" : ""));
            if (RamN > 0) parts.Add("average RAM " + RamAvg.ToString("0") + "%");
            parts.Add(Fmt.Bytes(Down) + " downloaded");
            return string.Join(", ", parts) + ".";
        }
    }

    // ---------------------------------------------------------- today's log --
    // Fed once a second by the app: counts the time in use (the mouse or keys used in the last 2
    // minutes, and the PC not locked) and, with screen time on, which app is in front; keeps the
    // CPU, memory and data for the day; and every 5 seconds looks at every process's CPU time in
    // one call, so a new CPU peak can name the app behind it. Saved each minute; at midnight the
    // day is written as an HTML report (with Daily report on) and a new day starts.
    sealed class DayLog
    {
        public const int KeepDays = 30, IdleSeconds = 120;
        public DayStats Today { get; private set; }
        readonly Settings settings;
        int tick;
        double windowPeak;
        DateTime windowPeakAt;

        public DayLog(Settings settings)
        {
            this.settings = settings;
            Today = LoadDay(DateTime.Today) ?? new DayStats();
        }

        public static string HistoryFolder { get { return Path.Combine(Settings.Folder, "History"); } }
        public static string ReportFolder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"PC Manager\Reports"); } }
        static string DayFile(DateTime day) { return Path.Combine(HistoryFolder, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".txt"); }
        public static string ReportFile(DateTime day) { return Path.Combine(ReportFolder, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".html"); }

        public static DayStats LoadDay(DateTime day)
        {
            try { string f = DayFile(day); return File.Exists(f) ? DayStats.Load(f) : null; }
            catch (Exception) { return null; }
        }

        // At start: reports for past days that have none yet (the PC was off at midnight), and
        // anything past 30 days goes.
        public void Startup()
        {
            if (Settings.ReadOnly) return;
            // A first look at the processes, so the first 5 seconds can name a busy app too.
            try { Processes.TopSince(); } catch (Exception logEx) { Log.Error(logEx); }
            try
            {
                if (!Directory.Exists(HistoryFolder)) return;
                foreach (var f in Directory.GetFiles(HistoryFolder, "*.txt"))
                {
                    DateTime day;
                    if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)) continue;
                    if (day < DateTime.Today.AddDays(-KeepDays)) { try { File.Delete(f); } catch (Exception logEx) { Log.Error(logEx); } continue; }
                    if (day < DateTime.Today && settings.DailyReport && !File.Exists(ReportFile(day)))
                        try { WriteReport(DayStats.Load(f)); } catch (Exception logEx) { Log.Error(logEx); }
                }
                if (Directory.Exists(ReportFolder))
                    foreach (var f in Directory.GetFiles(ReportFolder, "????-??-??.html"))
                    {
                        DateTime day;
                        if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day) && day < DateTime.Today.AddDays(-KeepDays))
                            try { File.Delete(f); } catch (Exception logEx) { Log.Error(logEx); }
                    }
            }
            catch (Exception logEx) { Log.Error(logEx); }
        }

        public void Tick(MonitorData d, bool locked)
        {
            var now = DateTime.Now;
            if (Today.Day != DateTime.Today) Roll();
            var t = Today;
            t.CpuSum += d.CpuNow;
            t.CpuN++;
            if (d.CpuNow > windowPeak) { windowPeak = d.CpuNow; windowPeakAt = now; }
            if (d.MemTotal > 0)
            {
                double ram = d.MemUsed * 100.0 / d.MemTotal;
                t.RamSum += ram;
                t.RamN++;
                t.RamPeak = Math.Max(t.RamPeak, ram);
            }
            t.Down = settings.NetTodayDown;
            t.Up = settings.NetTodayUp;
            if (!locked && IdleFor() < IdleSeconds)
            {
                t.Active++;
                if (settings.ScreenTime)
                {
                    string app = Foreground.Name();
                    if (app != null) { long v; t.Apps.TryGetValue(app, out v); t.Apps[app] = v + 1; }
                }
            }
            if (++tick % 5 == 0)
            {
                string top = Processes.TopSince();
                if (windowPeak > t.CpuPeak) { t.CpuPeak = windowPeak; t.CpuPeakAt = windowPeakAt; t.CpuPeakApp = top ?? ""; }
                windowPeak = 0;
            }
            if (tick % 60 == 0) Save();
        }

        public void Save()
        {
            if (Settings.ReadOnly) return;
            try { Today.Save(DayFile(Today.Day)); } catch (Exception logEx) { Log.Error(logEx); }
        }

        // Midnight: yesterday is saved and reported, and today starts empty.
        void Roll()
        {
            Save();
            if (settings.DailyReport && !Settings.ReadOnly && !Today.Empty) try { WriteReport(Today); } catch (Exception logEx) { Log.Error(logEx); }
            Today = LoadDay(DateTime.Today) ?? new DayStats();
            Startup();
        }

        // ---- the HTML report
        public static string WriteReport(DayStats s)
        {
            string file = ReportFile(s.Day);
            Directory.CreateDirectory(ReportFolder);
            File.WriteAllText(file, ReportHtml(s), new UTF8Encoding(false));
            return file;
        }

        static string H(string s) { return WebUtility.HtmlEncode(s ?? ""); }

        public static string ReportHtml(DayStats s)
        {
            var sb = new StringBuilder();
            string date = s.Day.ToString("dddd, d MMMM yyyy", CultureInfo.CurrentCulture);
            sb.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
            sb.Append("<title>PC Manager · " + H(date) + "</title><style>");
            sb.Append(":root{--bg:#0d1430;--card:#16204a;--ink:#eef2ff;--soft:#9fb0d8;--line:#2a3870}");
            sb.Append("@media (prefers-color-scheme: light){:root{--bg:#eef2fb;--card:#fff;--ink:#141a33;--soft:#5a6688;--line:#d8def0}}");
            sb.Append("*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--ink);font:15px/1.5 'Segoe UI',system-ui,sans-serif;padding:24px 16px}");
            sb.Append(".wrap{max-width:760px;margin:0 auto}h1{font-size:26px;margin:0}p.sub{color:var(--soft);margin:2px 0 20px}");
            sb.Append(".tiles{display:grid;grid-template-columns:repeat(auto-fit,minmax(130px,1fr));gap:12px;margin-bottom:20px}");
            sb.Append(".tile{border-radius:14px;padding:14px 16px;color:#fff}.tile b{display:block;font-size:26px;line-height:1.2}.tile span{font-size:12px;text-transform:uppercase;letter-spacing:.05em;opacity:.9}.tile i{font-style:normal;font-size:13px;opacity:.92}");
            sb.Append(".v{background:linear-gradient(135deg,#8a5cf0,#5b3cc4)}.o{background:linear-gradient(135deg,#f08a3c,#c9561a)}.b{background:linear-gradient(135deg,#3f7ff0,#2450c0)}.p{background:linear-gradient(135deg,#e2559c,#b1306e)}.t{background:linear-gradient(135deg,#17b39b,#0b7d6c)}");
            sb.Append(".card{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:16px}h2{font-size:16px;margin:0 0 10px}");
            sb.Append(".row{display:grid;grid-template-columns:minmax(0,180px) 1fr 90px;gap:12px;align-items:center;padding:6px 0}.name{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}");
            sb.Append(".bar{height:10px;border-radius:5px;background:var(--line);overflow:hidden}.bar div{height:100%;border-radius:5px;background:linear-gradient(90deg,#00c8ff,#965fff,#ff46be)}.time{color:var(--soft);font-variant-numeric:tabular-nums;text-align:right}");
            sb.Append("footer{color:var(--soft);font-size:12px;margin-top:18px}</style></head><body><div class=\"wrap\">");
            sb.Append("<h1>Your day on the PC</h1><p class=\"sub\">" + H(date) + " · " + H(s.Summary()) + "</p><div class=\"tiles\">");
            Tile(sb, "v", "Screen time", DayStats.Duration(s.Active), "in active use");
            Tile(sb, "o", "Peak CPU", s.CpuPeak.ToString("0") + "%", s.CpuN > 0 ? "at " + Fmt.Time(s.CpuPeakAt) + (s.CpuPeakApp.Length > 0 ? " · " + s.CpuPeakApp : "") : "");
            Tile(sb, "t", "Average CPU", s.CpuAvg.ToString("0") + "%", "");
            Tile(sb, "b", "Average RAM", s.RamAvg.ToString("0") + "%", "peak " + s.RamPeak.ToString("0") + "%");
            Tile(sb, "p", "Data used", Fmt.Bytes(s.Down), "↓ downloaded · ↑ " + Fmt.Bytes(s.Up));
            sb.Append("</div><div class=\"card\"><h2>Apps you used</h2>");
            var apps = s.TopApps(15);
            if (apps.Count == 0) sb.Append("<p class=\"sub\">No app time recorded.</p>");
            long most = apps.Count > 0 ? Math.Max(1, apps[0].Value) : 1;
            foreach (var a in apps)
                sb.Append("<div class=\"row\"><div class=\"name\">" + H(a.Key) + "</div><div class=\"bar\"><div style=\"width:" +
                          (a.Value * 100.0 / most).ToString("0.#", CultureInfo.InvariantCulture) + "%\"></div></div><div class=\"time\">" + H(DayStats.Duration(a.Value)) + "</div></div>");
            sb.Append("</div><footer>Made by PC Manager on this PC. Screen time counts only while you're using it (not idle for 2 minutes, not locked). Reports are kept for " + KeepDays + " days.</footer></div></body></html>");
            return sb.ToString();
        }

        static void Tile(StringBuilder sb, string cls, string label, string big, string sub)
        {
            sb.Append("<div class=\"tile " + cls + "\"><span>" + H(label) + "</span><b>" + H(big) + "</b><i>" + H(sub) + "</i></div>");
        }

        // ---- idle time
        [StructLayout(LayoutKind.Sequential)]
        struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

        [DllImport("user32.dll")]
        static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        static double IdleFor()
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            if (!GetLastInputInfo(ref info)) return 0;
            return unchecked((uint)Environment.TickCount - info.dwTime) / 1000.0;
        }
    }

    // ------------------------------------------------------ the app in front --
    // The app whose window is in front, by its friendly name (its file description, e.g. "Google
    // Chrome"); looked up again only when the window in front changes.
    static class Foreground
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);

        static IntPtr lastWindow;
        static uint lastPid;
        static string lastName;

        public static string Name()
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return null;
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (h == lastWindow && pid == lastPid) return lastName;
            lastWindow = h;
            lastPid = pid;
            string name = Apps.NameOf(pid);
            // Store apps sit inside a frame host: their window's title names them.
            if (name == "Application Frame Host")
            {
                var sb = new StringBuilder(256);
                GetWindowText(h, sb, sb.Capacity);
                name = sb.Length > 0 ? sb.ToString() : null;
            }
            lastName = name;
            return name;
        }
    }

    // A process's friendly name from its file (cached by path).
    static class Apps
    {
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

        static readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static string NameOf(uint pid)
        {
            string path = PathOf(pid);
            return path == null ? null : NameOfFile(path);
        }

        static string PathOf(uint pid)
        {
            var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        public static string NameOfFile(string path)
        {
            string name;
            if (names.TryGetValue(path, out name)) return name;
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                name = (info.FileDescription ?? "").Trim();
            }
            catch (Exception) { name = ""; }
            if (name.Length == 0 || name.Length > 40) name = Plain(Path.GetFileNameWithoutExtension(path));
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = Plain(name.Substring(0, name.Length - 4));
            if (names.Count > 500) names.Clear();
            names[path] = name;
            return name;
        }

        // "chrome" → "Chrome".
        public static string Plain(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return "";
            return char.ToUpper(exe[0], CultureInfo.CurrentCulture) + exe.Substring(1);
        }
    }

    // --------------------------------------------- every process's CPU time --
    // One NtQuerySystemInformation call lists every process with its CPU time so far, without
    // opening any of them. TopSince compares with the last look and returns the app (all its
    // processes together, e.g. every chrome.exe) that used the most CPU in between.
    static class Processes
    {
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returned);

        static IntPtr buffer = IntPtr.Zero;
        static int bufferSize;
        static Dictionary<ulong, long> last;      // pid + start → CPU time
        static readonly Dictionary<string, uint> pidOf = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        // Windows' own processes that can't be opened for their description.
        static readonly Dictionary<string, string> WindowsNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "MsMpEng", "Microsoft Defender" }, { "System", "Windows (System)" }, { "svchost", "Windows services" },
            { "dwm", "Desktop Window Manager" }, { "csrss", "Windows" }, { "Registry", "Windows" }, { "MemCompression", "Windows memory" },
            { "TiWorker", "Windows Update" }, { "TrustedInstaller", "Windows Update" }, { "SearchIndexer", "Windows Search" },
        };

        public static string TopSince()
        {
            var now = new Dictionary<ulong, long>();
            var image = new Dictionary<ulong, string>();
            if (!Read(now, image)) return null;
            string top = null;
            if (last != null)
            {
                var byApp = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in now)
                {
                    long before;
                    if (!last.TryGetValue(p.Key, out before)) continue;
                    long used = p.Value - before;
                    if (used <= 0) continue;
                    string img = image[p.Key];
                    long v;
                    byApp.TryGetValue(img, out v);
                    byApp[img] = v + used;
                }
                if (byApp.Count > 0)
                {
                    string img = byApp.OrderByDescending(a => a.Value).First().Key;
                    uint pid;
                    string friendly = pidOf.TryGetValue(img, out pid) ? Apps.NameOf(pid) : null;
                    string plain = Path.GetFileNameWithoutExtension(img), known;
                    top = !string.IsNullOrEmpty(friendly) ? friendly : WindowsNames.TryGetValue(plain, out known) ? known : Apps.Plain(plain);
                }
            }
            last = now;
            return top;
        }

        static bool Read(Dictionary<ulong, long> times, Dictionary<ulong, string> image)
        {
            if (buffer == IntPtr.Zero) { bufferSize = 512 * 1024; buffer = Marshal.AllocHGlobal(bufferSize); }
            int returned, status;
            while ((status = NtQuerySystemInformation(5 /* SystemProcessInformation */, buffer, bufferSize, out returned)) == unchecked((int)0xC0000004))
            {
                Marshal.FreeHGlobal(buffer);
                bufferSize = Math.Max(bufferSize * 2, returned + 64 * 1024);
                if (bufferSize > 64 * 1024 * 1024) { buffer = IntPtr.Zero; return false; }
                buffer = Marshal.AllocHGlobal(bufferSize);
            }
            if (status != 0) return false;
            bool x64 = IntPtr.Size == 8;
            int nameOff = 56, bufOff = x64 ? 64 : 60, pidOff = x64 ? 80 : 68;
            long offset = 0;
            pidOf.Clear();
            while (true)
            {
                var entry = new IntPtr(buffer.ToInt64() + offset);
                uint next = (uint)Marshal.ReadInt32(entry, 0);
                long create = Marshal.ReadInt64(entry, 32);
                long cpu = Marshal.ReadInt64(entry, 40) + Marshal.ReadInt64(entry, 48);
                uint pid = (uint)Marshal.ReadIntPtr(entry, pidOff).ToInt64();
                if (pid != 0)
                {
                    int len = Marshal.ReadInt16(entry, nameOff) & 0xFFFF;
                    var namePtr = Marshal.ReadIntPtr(entry, bufOff);
                    string img = len > 0 && namePtr != IntPtr.Zero ? Marshal.PtrToStringUni(namePtr, len / 2) : "System";
                    ulong key = (ulong)pid << 32 ^ (ulong)create;
                    times[key] = cpu;
                    image[key] = img;
                    if (!pidOf.ContainsKey(img)) pidOf[img] = pid;
                }
                if (next == 0) break;
                offset += next;
            }
            return true;
        }
    }

    // --------------------------------------------------------- today drawer --
    // From the Today bead: today, yesterday or the last 7 days at a glance: screen time, the CPU's
    // peak (when, and the app behind it), memory's average, the data used and the CPU's average,
    // then the apps used most with a bar each, and a button that opens the day's report (on Week,
    // the weekly report). Redrawn each second.
    class TodayDrawer : Drawer
    {
        const float W = 340, Pad = 14, Gap = 8, Row1 = 44, TopH = 78, MidH = 62, AppRowH = 22;
        const int ReportPart = 1, TodayTab = 2, YesterdayTab = 3, WeekTab = 4, AppRows = 6;
        static readonly string[] TabNames = { "Today", "Yesterday", "Week" };

        int view;                 // 0 today, 1 yesterday, 2 the last 7 days
        bool yesterday { get { return view == 1; } }
        bool week { get { return view == 2; } }
        DayStats shownYesterday, shownWeek;
        int weekDays;             // days of the 7 with anything recorded
        public DayStats Preview; // for --snapshot: shown instead of the real day

        public TodayDrawer(MonitorApp app) : base(app) { }

        static float Third { get { return (W - 2 * Pad - 2 * Gap) / 3; } }
        static float Half { get { return (W - 2 * Pad - Gap) / 2; } }
        static float Row2 { get { return Row1 + TopH + Gap; } }
        static float AppsTop { get { return Row2 + MidH + Gap; } }
        static float AppsH { get { return 30 + AppRows * AppRowH + 6; } }
        static float FootY { get { return AppsTop + AppsH + 10; } }
        static float H { get { return FootY + 28 + Pad; } }
        static RectangleF ReportRect { get { return new RectangleF(W - Pad - 130, FootY, 130, 28); } }
        static RectangleF TabRect(int i) { return new RectangleF(W - 44 - (3 - i) * 62, 12, 58, 20); }

        protected override SizeF BaseSize { get { return new SizeF(W, H); } }

        protected override void Opening() { view = 0; shownYesterday = shownWeek = null; }

        // For --snapshot: a tab with the made-up day.
        public void ShowTab(int tab) { view = tab; shownWeek = null; }

        DayStats Day
        {
            get
            {
                if (week) return shownWeek ?? (shownWeek = Week());
                if (Preview != null) return Preview;
                if (!yesterday) return app.DayLog.Today;
                return shownYesterday ?? (shownYesterday = DayLog.LoadDay(DateTime.Today.AddDays(-1)) ?? new DayStats { Day = DateTime.Today.AddDays(-1) });
            }
        }

        // The last 7 days (today as it stands) added up: time, data and app times summed, CPU and
        // memory averaged over the days that have any, the busiest moment of the week as its peak.
        DayStats Week()
        {
            var days = new List<DayStats>();
            for (int i = 6; i >= 0; i--)
            {
                var day = DateTime.Today.AddDays(-i);
                var s = Preview != null ? (i == 0 ? Preview : null) : i == 0 ? app.DayLog.Today : DayLog.LoadDay(day);
                if (s != null && !s.Empty) days.Add(s);
            }
            weekDays = days.Count;
            var w = new DayStats { Day = DateTime.Today };
            foreach (var s in days)
            {
                w.Active += s.Active; w.Down += s.Down; w.Up += s.Up;
                w.CpuSum += s.CpuSum; w.CpuN += s.CpuN; w.RamSum += s.RamSum; w.RamN += s.RamN;
                w.RamPeak = Math.Max(w.RamPeak, s.RamPeak);
                if (s.CpuPeak > w.CpuPeak) { w.CpuPeak = s.CpuPeak; w.CpuPeakAt = s.CpuPeakAt; w.CpuPeakApp = s.CpuPeakApp; }
                foreach (var a in s.Apps) { long v; w.Apps.TryGetValue(a.Key, out v); w.Apps[a.Key] = v + a.Value; }
            }
            return w;
        }

        protected override int PartAt(PointF u)
        {
            if (ReportRect.Contains(u)) return ReportPart;
            for (int i = 0; i < 3; i++) if (TabRect(i).Contains(u)) return TodayTab + i;
            return -1;
        }

        protected override void ClickPart(int part, PointF u)
        {
            if (part >= TodayTab && part <= WeekTab)
            {
                view = part - TodayTab;
                shownYesterday = shownWeek = null;
                Render();
                return;
            }
            if (part != ReportPart) return;
            try
            {
                if (!yesterday) app.DayLog.Save();
                string file = week ? WeeklyReport.MakeNow() : DayLog.WriteReport(Day);
                app.CloseDrawers();
                MonitorApp.Open(file);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not write the report: " + ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override void Draw(Graphics g, float k)
        {
            var f = fonts;
            var s = Day;
            Gfx.GlassPanel(g, new RectangleF(0.5f * k, 0.5f * k, W * k - k, H * k - k), 18 * k, k, TOrange, MainWidget.EdgeB, MainWidget.EdgeC, Color.Empty);
            DrawClose(g, k);
            Gfx.TextFit(g, week ? "7 days" : TabNames[view], f.Title, Gfx.Ink, (Pad + 4) * k, (Pad - 3) * k, (TabRect(0).X - Pad - 8) * k);
            for (int i = 0; i < 3; i++)
            {
                var r = S(TabRect(i), k);
                bool on = view == i, hot = hotPart == TodayTab + i;
                Gfx.FillRounded(g, r, r.Height / 2, on ? TOrange : Color.FromArgb(hot ? 60 : 30, 255, 255, 255));
                Gfx.Text(g, TabNames[i], f.Tiny, on || hot ? Color.White : Gfx.InkSoft, r.X + r.Width / 2, r.Y + (r.Height - f.Tiny.GetHeight(g)) / 2, StringAlignment.Center);
            }

            // Screen time, peak CPU, average memory.
            var a = new RectangleF(Pad, Row1, Third, TopH);
            var b = new RectangleF(Pad + Third + Gap, Row1, Third, TopH);
            var c = new RectangleF(Pad + 2 * (Third + Gap), Row1, Third, TopH);
            Tile(g, k, a, TViolet);
            TileLabel(g, k, a, "Screen time");
            Big(g, Short(s.Active), 22 * k, 12 * k, Color.White, (a.X + 10) * k, (a.Y + 24) * k, (a.Width - 20) * k);
            Sub(g, k, a, week ? (weekDays > 0 ? Short(s.Active / weekDays) + " a day" : "nothing yet") : app.Settings.ScreenTime ? "in active use" : "app times off");
            bool any = s.CpuN > 0;
            Tile(g, k, b, !any ? TBlue : s.CpuPeak >= 85 ? TRed : TOrange);
            TileLabel(g, k, b, "Peak CPU");
            Big(g, any ? s.CpuPeak.ToString("0") + "%" : "—", 22 * k, 12 * k, Color.White, (b.X + 10) * k, (b.Y + 24) * k, (b.Width - 20) * k);
            Sub(g, k, b, !any ? "" : week ? s.CpuPeakAt.ToString("ddd", CultureInfo.CurrentCulture) + " " + Fmt.Time(s.CpuPeakAt) : "at " + Fmt.Time(s.CpuPeakAt));
            Tile(g, k, c, TBlue);
            TileLabel(g, k, c, "Average RAM");
            Big(g, s.RamN > 0 ? s.RamAvg.ToString("0") + "%" : "—", 22 * k, 12 * k, Color.White, (c.X + 10) * k, (c.Y + 24) * k, (c.Width - 20) * k);
            Sub(g, k, c, s.RamN > 0 ? "peak " + s.RamPeak.ToString("0") + "%" : "");

            // Data used, and the CPU's average.
            var d = new RectangleF(Pad, Row2, Half, MidH);
            var e = new RectangleF(Pad + Half + Gap, Row2, Half, MidH);
            Tile(g, k, d, TPink);
            TileLabel(g, k, d, "Data used");
            Big(g, Fmt.Down + " " + Fmt.Bytes(s.Down) + "   " + Fmt.Up + " " + Fmt.Bytes(s.Up), 17 * k, 10 * k, Color.White, (d.X + 10) * k, (d.Y + 26) * k, (d.Width - 20) * k);
            Tile(g, k, e, TTeal);
            TileLabel(g, k, e, "Average CPU");
            Big(g, any ? s.CpuAvg.ToString("0") + "%" : "—", 20 * k, 12 * k, Color.White, (e.Right - 10) * k, (e.Y + 6) * k, (e.Width * 0.4f) * k, StringAlignment.Far);
            if (s.CpuPeakApp.Length > 0) Sub(g, k, e, "Peak by " + s.CpuPeakApp);

            // The apps used most.
            var box = S(new RectangleF(Pad, AppsTop, W - 2 * Pad, AppsH), k);
            V3Glass.Track(g, box, k);
            Gfx.Text(g, "APPS USED MOST", f.Tiny, Color.FromArgb(220, 200, 215, 240), box.X + 10 * k, box.Y + 8 * k);
            var apps = s.TopApps(AppRows);
            if (apps.Count == 0)
                Gfx.Text(g, app.Settings.ScreenTime ? "Nothing yet: it fills in as you use the PC." : "Screen time is off in Settings.", f.Small, Color.FromArgb(200, 200, 215, 240),
                         box.X + box.Width / 2, box.Y + box.Height / 2 - 8 * k, StringAlignment.Center);
            long most = apps.Count > 0 ? Math.Max(1, apps[0].Value) : 1;
            Color[] bars = { TViolet, TPink, TOrange, TBlue, TTeal, TGold };
            for (int i = 0; i < apps.Count; i++)
            {
                float y = box.Y + (30 + i * AppRowH) * k;
                float nameW = 120 * k, timeW = 60 * k;
                Gfx.TextFit(g, apps[i].Key, f.SmallBold, Color.White, box.X + 10 * k, y, nameW - 6 * k);
                var track = new RectangleF(box.X + 10 * k + nameW, y + 5 * k, box.Width - 20 * k - nameW - timeW, 8 * k);
                Gfx.FillRounded(g, track, track.Height / 2, Color.FromArgb(40, 255, 255, 255));
                var fill = new RectangleF(track.X, track.Y, Math.Max(track.Height, track.Width * apps[i].Value / most), track.Height);
                using (var br = Gfx.Horizontal(fill, Gfx.Lighten(bars[i], 0.25f), bars[i])) using (var p = Gfx.Rounded(fill, fill.Height / 2)) g.FillPath(br, p);
                Gfx.Text(g, DayStats.Duration(apps[i].Value), f.Small, Color.FromArgb(220, 200, 215, 240), box.Right - 10 * k, y, StringAlignment.Far);
            }

            Gfx.Text(g, "Kept " + DayLog.KeepDays + " days, on this PC only", f.Tiny, Gfx.InkSoft, (Pad + 2) * k, (FootY + 7) * k);
            PillButton(g, k, ReportRect, week ? "Week report" : "Open report", TOrange, hotPart == ReportPart);
        }

        static string Short(long seconds)
        {
            long h = seconds / 3600, m = seconds % 3600 / 60;
            return h > 0 ? h + "h " + m + "m" : m + " min";
        }

        void Sub(Graphics g, float k, RectangleF u, string text)
        {
            Gfx.TextFit(g, text, fonts.Tiny, Color.FromArgb(230, 255, 255, 255), (u.X + 10) * k, (u.Bottom - 20) * k, (u.Width - 20) * k);
        }
    }
}
