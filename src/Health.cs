// PC Manager - System health for the PC tools pop-out's ring (the user asked on 2026-12-29, from
// their PC tools image): a score out of 100 from what PC Manager can measure, each problem taking
// points off: drives nearly full, memory nearly used up, junk the Junk cleaner would clean (the
// kinds ticked by default) and old devices left behind. The slow parts (junk, devices) are looked
// at in the background when the pop-out opens, at most every 10 minutes.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PCManager
{
    // A problem found: what it is, the points it costs, and the tool that fixes it.
    sealed class HealthIssue
    {
        public string Text;
        public int Points;
        public string Tool; // "disk", "memory", "junk", "devices"
    }

    static class HealthCheck
    {
        static long junk = -1;
        static int oldDevices = -1;
        static DateTime checkedAt = DateTime.MinValue;
        static Task running;

        public static bool Ready { get { return junk >= 0; } }

        // Looks at the junk and old devices again in the background (unless it did within 10
        // minutes); done runs on a worker thread when it has.
        public static void Refresh(Action done)
        {
            if (running != null && !running.IsCompleted) return;
            if (DateTime.Now - checkedAt < TimeSpan.FromMinutes(10)) return;
            running = Task.Run(() => Measure());
            running.ContinueWith(t =>
            {
                if (t.IsFaulted) { Log.Error(t.Exception); return; }
                if (done != null) done();
            });
        }

        // For --snapshot: measures now, waiting up to the given time.
        public static void Wait(TimeSpan most)
        {
            Refresh(null);
            try { if (running != null) running.Wait(most); }
            catch (AggregateException ex) { Log.Error(ex); }
        }

        static void Measure()
        {
            long size = 0;
            foreach (var k in Junk.Kinds().Where(x => x.On && !x.RecycleBin))
            {
                try { Junk.Scan(k, CancellationToken.None, true); size += k.Size; }
                catch (Exception ex) { Log.Error(ex); }
                k.Found.Clear();
            }
            int devices = 0;
            try { devices = DeviceScan.NotConnected().Count(d => !d.System); }
            catch (Exception ex) { Log.Error(ex); }
            junk = size;
            oldDevices = devices;
            checkedAt = DateTime.Now;
        }

        // What takes points off now, the worst first.
        public static List<HealthIssue> Issues(MonitorData d)
        {
            var list = new List<HealthIssue>();
            int drivePoints = 0;
            foreach (var dr in d.Drives)
            {
                if (dr.Total <= 0) continue;
                double free = dr.Free / (double)dr.Total;
                int p = free < 0.10 ? 15 : free < 0.20 ? 6 : 0;
                if (p == 0 || drivePoints >= 30) continue;
                p = Math.Min(p, 30 - drivePoints);
                drivePoints += p;
                list.Add(new HealthIssue { Text = dr.Name + " is " + Math.Round((1 - free) * 100) + "% full (" + Fmt.Bytes(dr.Free) + " free)", Points = p, Tool = "disk" });
            }
            if (d.MemTotal > 0)
            {
                double used = d.MemUsed / (double)d.MemTotal;
                int p = used > 0.90 ? 12 : used > 0.80 ? 6 : used > 0.70 ? 2 : 0;
                if (p > 0) list.Add(new HealthIssue { Text = "Memory " + Math.Round(used * 100) + "% in use", Points = p, Tool = "memory" });
            }
            if (junk >= 0)
            {
                const long GB = 1L << 30;
                int p = junk > 5 * GB ? 15 : junk > GB ? 8 : junk > 200L << 20 ? 3 : 0;
                if (p > 0) list.Add(new HealthIssue { Text = Fmt.Bytes(junk) + " of junk to clean", Points = p, Tool = "junk" });
            }
            if (oldDevices >= 0)
            {
                int p = oldDevices >= 15 ? 5 : oldDevices >= 5 ? 3 : 0;
                if (p > 0) list.Add(new HealthIssue { Text = oldDevices + " old devices left behind", Points = p, Tool = "devices" });
            }
            return list.OrderByDescending(i => i.Points).ToList();
        }

        public static int Score(List<HealthIssue> issues) { return Math.Max(0, 100 - issues.Sum(i => i.Points)); }

        public static string Word(int score) { return score >= 90 ? "Great" : score >= 80 ? "Good" : score >= 60 ? "Fair" : "Poor"; }
    }
}
