// PC Manager - the weekly health report: seven days of the daily history (time in use, CPU, memory,
// data, busiest apps) plus what is on disk and starting with Windows now, as one HTML page in
// Documents\PC Manager\Reports. Made on its own each week (the week that just ended) and any time
// from the tray menu (the last 7 days).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace PCManager
{
    static class WeeklyReport
    {
        static string H(string s) { return WebUtility.HtmlEncode(s ?? ""); }
        static string FileFor(DateTime end) { return Path.Combine(DayLog.ReportFolder, "week-" + end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".html"); }

        // The week that just ended (Monday to Sunday), once; null when it was made already or there is no history.
        public static string MakeLastWeekIfDue()
        {
            var end = DateTime.Today;
            while (end.DayOfWeek != DayOfWeek.Sunday || end >= DateTime.Today) end = end.AddDays(-1);
            string file = FileFor(end);
            if (File.Exists(file)) return null;
            return Write(end, false) ? file : null;
        }

        // The last 7 days up to now.
        public static string MakeNow()
        {
            Write(DateTime.Today, true);
            return FileFor(DateTime.Today);
        }

        static bool Write(DateTime end, bool force)
        {
            var days = new List<DayStats>();
            for (int i = 6; i >= 0; i--)
            {
                var day = end.AddDays(-i);
                var s = DayLog.LoadDay(day) ?? new DayStats { Day = day };
                days.Add(s);
            }
            if (!force && days.All(d => d.Empty)) return false;
            try
            {
                Directory.CreateDirectory(DayLog.ReportFolder);
                File.WriteAllText(FileFor(end), Html(days), new UTF8Encoding(false));
                return true;
            }
            catch (IOException) { return false; }
        }

        static string Html(List<DayStats> days)
        {
            var used = days.Where(d => !d.Empty).ToList();
            long active = days.Sum(d => d.Active);
            double cpuAvg = used.Count > 0 ? used.Average(d => d.CpuAvg) : 0, ramAvg = used.Count > 0 ? used.Average(d => d.RamAvg) : 0;
            var peak = used.OrderByDescending(d => d.CpuPeak).FirstOrDefault();
            string range = days[0].Day.ToString("d MMM", CultureInfo.CurrentCulture) + " to " + days[6].Day.ToString("d MMM yyyy", CultureInfo.CurrentCulture);
            var sb = new StringBuilder();
            sb.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>PC Manager · week report</title><style>");
            sb.Append(":root{--bg:#0d1430;--card:#16204a;--ink:#eef2ff;--soft:#9fb0d8;--line:#2a3870}@media (prefers-color-scheme: light){:root{--bg:#eef2fb;--card:#fff;--ink:#141a33;--soft:#5a6688;--line:#d8def0}}");
            sb.Append("*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--ink);font:15px/1.5 'Segoe UI',system-ui,sans-serif;padding:24px 16px}.wrap{max-width:780px;margin:0 auto}h1{font-size:26px;margin:0}p.sub{color:var(--soft);margin:2px 0 20px}");
            sb.Append(".tiles{display:grid;grid-template-columns:repeat(auto-fit,minmax(140px,1fr));gap:12px;margin-bottom:20px}.tile{border-radius:14px;padding:14px 16px;color:#fff}.tile b{display:block;font-size:26px;line-height:1.2}.tile span{font-size:12px;text-transform:uppercase;letter-spacing:.05em;opacity:.9}.tile i{font-style:normal;font-size:13px;opacity:.92}");
            sb.Append(".v{background:linear-gradient(135deg,#8a5cf0,#5b3cc4)}.o{background:linear-gradient(135deg,#f08a3c,#c9561a)}.b{background:linear-gradient(135deg,#3f7ff0,#2450c0)}.p{background:linear-gradient(135deg,#e2559c,#b1306e)}.t{background:linear-gradient(135deg,#17b39b,#0b7d6c)}");
            sb.Append(".card{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:16px;margin-bottom:16px}h2{font-size:16px;margin:0 0 10px}table{width:100%;border-collapse:collapse}td,th{padding:6px 4px;text-align:left;border-bottom:1px solid var(--line);font-variant-numeric:tabular-nums}th{color:var(--soft);font-weight:600;font-size:12px;text-transform:uppercase}");
            sb.Append(".bar{height:10px;border-radius:5px;background:var(--line);overflow:hidden;min-width:80px}.bar div{height:100%;background:linear-gradient(90deg,#00c8ff,#965fff,#ff46be)}footer{color:var(--soft);font-size:12px}</style></head><body><div class=\"wrap\">");
            sb.Append("<h1>Your week on the PC</h1><p class=\"sub\">" + H(range) + "</p><div class=\"tiles\">");
            Tile(sb, "v", "Time in use", DayStats.Duration(active), "about " + DayStats.Duration(used.Count > 0 ? active / used.Count : 0) + " a day");
            Tile(sb, "t", "Average CPU", cpuAvg.ToString("0") + "%", "");
            Tile(sb, "o", "Worst CPU", peak == null ? "-" : peak.CpuPeak.ToString("0") + "%", peak == null ? "" : peak.Day.ToString("dddd", CultureInfo.CurrentCulture) + (peak.CpuPeakApp.Length > 0 ? " · " + peak.CpuPeakApp : ""));
            Tile(sb, "b", "Average RAM", ramAvg.ToString("0") + "%", "");
            Tile(sb, "p", "Data used", Fmt.Bytes(days.Sum(d => d.Down)), "↑ " + Fmt.Bytes(days.Sum(d => d.Up)) + " uploaded");
            sb.Append("</div><div class=\"card\"><h2>Day by day</h2><table><tr><th>Day</th><th>In use</th><th></th><th>CPU avg / peak</th><th>RAM avg</th><th>Downloaded</th></tr>");
            long most = Math.Max(1, days.Max(d => d.Active));
            foreach (var d in days)
                sb.Append("<tr><td>" + H(d.Day.ToString("ddd d MMM", CultureInfo.CurrentCulture)) + "</td><td>" + H(DayStats.Duration(d.Active)) + "</td><td><div class=\"bar\"><div style=\"width:" +
                          (d.Active * 100.0 / most).ToString("0", CultureInfo.InvariantCulture) + "%\"></div></div></td><td>" + (d.Empty ? "-" : d.CpuAvg.ToString("0") + "% / " + d.CpuPeak.ToString("0") + "%") +
                          "</td><td>" + (d.Empty ? "-" : d.RamAvg.ToString("0") + "%") + "</td><td>" + H(Fmt.Bytes(d.Down)) + "</td></tr>");
            sb.Append("</table></div>");

            var apps = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in days) foreach (var a in d.Apps) { long v; apps.TryGetValue(a.Key, out v); apps[a.Key] = v + a.Value; }
            sb.Append("<div class=\"card\"><h2>Apps you used most</h2><table>");
            var top = apps.OrderByDescending(a => a.Value).Take(10).ToList();
            if (top.Count == 0) sb.Append("<tr><td>No app time recorded (screen time per app may be switched off).</td></tr>");
            foreach (var a in top) sb.Append("<tr><td>" + H(a.Key) + "</td><td>" + H(DayStats.Duration(a.Value)) + "</td><td><div class=\"bar\"><div style=\"width:" + (a.Value * 100.0 / top[0].Value).ToString("0", CultureInfo.InvariantCulture) + "%\"></div></div></td></tr>");
            sb.Append("</table></div><div class=\"card\"><h2>Right now</h2><table>");
            foreach (var dr in SystemInfo.Drives())
                sb.Append("<tr><td>Drive " + H(dr.Name) + "</td><td>" + H(Fmt.Bytes(dr.Free)) + " free of " + H(Fmt.Bytes(dr.Total)) + "</td><td>" + (dr.Free < dr.Total / 10 ? "getting full" : "ok") + "</td></tr>");
            var startup = StartupItems.All();
            sb.Append("<tr><td>Starts with Windows</td><td>" + startup.Count(s => s.Enabled) + " apps on</td><td>" + (startup.Count(s => s.Enabled) > 12 ? "a lot: try the Startup apps window" : "ok") + "</td></tr>");
            sb.Append("<tr><td>Up since</td><td>" + H((DateTime.Now - SystemInfo.Uptime).ToString("ddd d MMM HH:mm", CultureInfo.CurrentCulture)) + "</td><td>" + (SystemInfo.Uptime.TotalDays > 7 ? "restart soon" : "ok") + "</td></tr>");
            sb.Append("</table></div><footer>Made by PC Manager on this PC from its daily history (kept 30 days).</footer></div></body></html>");
            return sb.ToString();
        }

        static void Tile(StringBuilder sb, string cls, string label, string big, string sub)
        {
            sb.Append("<div class=\"tile " + cls + "\"><span>" + H(label) + "</span><b>" + H(big) + "</b><i>" + H(sub) + "</i></div>");
        }
    }
}
