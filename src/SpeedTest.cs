// PC Manager - the speed test (Network tools > Speed test), against Cloudflare's public speed server.
// Measured like the big speed tests do: several connections at once (one connection alone can't fill a
// fast line), each fetching or sending again and again for a few seconds; the start (connecting, TLS and
// TCP ramp-up) is left out, and the result is the 90th percentile of the 1-second speeds that follow, as on
// speed.cloudflare.com. A data cap ends the test early on very fast lines.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace PCManager
{
    static class SpeedTest
    {
        const string Server = "https://speed.cloudflare.com";
        public const int Streams = 6;
        public static readonly TimeSpan Duration = TimeSpan.FromSeconds(8);
        public const long DownBudget = 200L * 1000 * 1000, UpBudget = 100L * 1000 * 1000; // Cloudflare refuses (429) an address that pulls much more

        sealed class Counter { public long Bytes; public volatile bool Stop; public readonly List<HttpWebRequest> Open = new List<HttpWebRequest>(); }

        // Mbps (megabits per second). live gets the speed over the last second as it goes.
        public static double Download(Action<double> live, CancellationToken ct) { return Measure(false, DownBudget, live, ct); }
        public static double Upload(Action<double> live, CancellationToken ct) { return Measure(true, UpBudget, live, ct); }

        static double Measure(bool upload, long budget, Action<double> live, CancellationToken ct)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var sp = ServicePointManager.FindServicePoint(new Uri(Server));
            sp.ConnectionLimit = Math.Max(sp.ConnectionLimit, Streams * 2);
            sp.Expect100Continue = false;
            sp.UseNagleAlgorithm = false;

            var c = new Counter();
            var sw = Stopwatch.StartNew();
            var workers = Enumerable.Range(0, Streams).Select(i => Task.Run(() =>
            {
                while (!c.Stop && !ct.IsCancellationRequested)
                {
                    try { if (upload) SendOnce(c); else FetchOnce(c); }
                    catch (WebException) when (c.Stop) { break; }
                    catch (IOException) when (c.Stop) { break; }
                    catch (ObjectDisposedException) when (c.Stop) { break; }
                }
            })).ToArray();

            // A sample every 200 ms: { seconds, bytes so far }.
            var samples = new List<KeyValuePair<double, long>> { new KeyValuePair<double, long>(0, 0) };
            while (true)
            {
                Thread.Sleep(200);
                double t = sw.Elapsed.TotalSeconds;
                long b = Interlocked.Read(ref c.Bytes);
                samples.Add(new KeyValuePair<double, long>(t, b));
                var ago = samples.LastOrDefault(s => s.Key <= t - 1.0);
                if (ago.Key > 0 || samples.Count > 5) live?.Invoke((b - ago.Value) * 8 / 1e6 / Math.Max(0.2, t - ago.Key));
                bool failed = workers.All(w => w.IsCompleted);
                if (t >= Duration.TotalSeconds || b >= budget || ct.IsCancellationRequested || failed) break;
            }
            c.Stop = true;
            lock (c.Open) foreach (var r in c.Open) r.Abort();
            try { Task.WaitAll(workers, 5000); }
            catch (AggregateException ex)
            {
                var first = ex.InnerExceptions.FirstOrDefault();
                if (samples.Last().Value == 0 && first != null) throw Friendly(first); // nothing moved: say why
            }
            ct.ThrowIfCancellationRequested();

            // After the ramp-up (the first 1.5 s, or a quarter of a short test), the speed of each 1-second
            // stretch; the result is their 90th percentile, as Cloudflare's own test reports it (a line's speed
            // dips now and then, and the average would count those dips).
            var end = samples.Last();
            if (end.Value == 0) throw new Exception("Cloudflare's speed server didn't answer");
            double from = Math.Min(1.5, end.Key * 0.25);
            var rates = new List<double>();
            for (int i = 0; i < samples.Count; i++)
            {
                if (samples[i].Key < from) continue;
                int j = samples.FindIndex(i, s => s.Key >= samples[i].Key + 1.0);
                if (j < 0) break;
                rates.Add((samples[j].Value - samples[i].Value) * 8 / 1e6 / (samples[j].Key - samples[i].Key));
            }
            if (rates.Count == 0) return end.Value * 8 / 1e6 / Math.Max(0.2, end.Key);
            rates.Sort();
            return rates[(int)Math.Min(rates.Count - 1, Math.Floor(rates.Count * 0.9))];
        }

        // Cloudflare limits how often one address may test: say so plainly.
        static Exception Friendly(Exception ex)
        {
            var resp = (ex as WebException)?.Response as HttpWebResponse;
            if (resp != null && (int)resp.StatusCode == 429)
                return new Exception("Cloudflare's speed server has had too many tests from this connection. Wait a few minutes, then try again.", ex);
            return ex;
        }

        static HttpWebRequest Open(Counter c, string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "PCManager-speedtest";
            req.Timeout = 10000;
            req.ReadWriteTimeout = 10000;
            req.AutomaticDecompression = DecompressionMethods.None;
            lock (c.Open) c.Open.Add(req);
            return req;
        }

        static void Done(Counter c, HttpWebRequest req) { lock (c.Open) c.Open.Remove(req); }

        static void FetchOnce(Counter c)
        {
            var req = Open(c, Server + "/__down?bytes=25000000");
            try
            {
                using (var resp = req.GetResponse())
                using (var s = resp.GetResponseStream())
                {
                    var buf = new byte[65536];
                    int n;
                    while (!c.Stop && (n = s.Read(buf, 0, buf.Length)) > 0) Interlocked.Add(ref c.Bytes, n);
                }
            }
            finally { Done(c, req); }
        }

        static readonly byte[] Payload = MakePayload();
        static byte[] MakePayload() { var b = new byte[16 * 1024 * 1024]; new Random(7).NextBytes(b); return b; }

        static void SendOnce(Counter c)
        {
            var req = Open(c, Server + "/__up");
            try
            {
                req.Method = "POST";
                req.ContentType = "application/octet-stream";
                req.ContentLength = Payload.Length;
                req.AllowWriteStreamBuffering = false;
                using (var s = req.GetRequestStream())
                    for (int at = 0; at < Payload.Length && !c.Stop; at += 65536)
                    {
                        int n = Math.Min(65536, Payload.Length - at);
                        s.Write(Payload, at, n);
                        Interlocked.Add(ref c.Bytes, n);
                    }
                if (!c.Stop) using (req.GetResponse()) { }
            }
            finally { Done(c, req); }
        }
    }
}
