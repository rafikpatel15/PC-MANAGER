using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace PCManager.Downloads
{
    // Settings > Downloads > Speed limit: one allowance shared by every connection of every download
    // (a token bucket holding at most one second's worth). 0: no limit.
    public static class SpeedLimit
    {
        public static long BytesPerSecond;
        static readonly object gate = new object();
        static double allowance;
        static long last = System.Diagnostics.Stopwatch.GetTimestamp();

        public static async Task Take(int n, CancellationToken ct)
        {
            while (true)
            {
                long rate = Interlocked.Read(ref BytesPerSecond);
                if (rate <= 0) return;
                int waitMs;
                lock (gate)
                {
                    long now = System.Diagnostics.Stopwatch.GetTimestamp();
                    allowance = Math.Min(rate, allowance + (now - last) * (double)rate / System.Diagnostics.Stopwatch.Frequency);
                    last = now;
                    // A read bigger than a whole second's allowance goes through once the bucket is full.
                    if (allowance >= n || allowance >= rate) { allowance -= n; return; }
                    waitMs = (int)Math.Ceiling((Math.Min(n, rate) - allowance) * 1000 / rate);
                }
                await Task.Delay(Math.Max(5, Math.Min(waitMs, 500)), ct).ConfigureAwait(false);
            }
        }
    }

    // Downloads one item over several connections with dynamic segmentation (the IDM approach).
    //
    // The first connection starts at byte 0. If the server answers 206 with a total size, more
    // connections open, up to the limit: each takes the largest piece still being fetched and
    // splits it in half. Whenever a connection finishes its piece it splits the biggest remaining
    // one again, so every connection stays busy until the last byte. Pieces are written straight to
    // their offsets in a preallocated <name>.pcmpart file; the piece list is the resume map.
    //
    // Sites that only allow one connection: an extra connection the server refuses (403/429/503,
    // or a 200 that ignores the range) gives its piece back and lowers the limit. After two refusals
    // the download carries on with one connection and SingleConnection is set, so the manager
    // remembers the site. Servers without ranges or a size are fetched as one plain stream.
    public class Downloader : IJob
    {
        const long MinSplit = 1 << 20;      // never split a remaining piece smaller than 2 x 1 MiB
        const long RequestSpan = 10 << 20;  // at most 10 MiB per request (some servers throttle longer ones)
        const int Retries = 6;
        static readonly int[] RefusalCodes = { 200, 403, 429, 503, 509 };
        internal static Action<string> Trace; // connection errors, for the engine tests

        readonly DownloadItem item;
        readonly object gate;               // guards the pieces (item.Segments) and the counters below
        readonly object fileLock = new object();
        readonly List<Task> workers = new List<Task>();
        int maxConn, refusals;
        long done;
        Exception failure;
        FileStream file;
        CancellationTokenSource cts;
        TaskCompletionSource<bool> finished;

        public Downloader(DownloadItem item, int connections)
        {
            this.item = item;
            gate = item.Segments;
            maxConn = item.SingleConnection ? 1 : Math.Max(1, connections);
        }

        public long Done => Interlocked.Read(ref done);
        public int ActiveConnections { get { lock (gate) return item.Segments.Count(s => s.Active); } }

        public async Task RunAsync(CancellationToken outer)
        {
            cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
            finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Directory.CreateDirectory(item.Folder);
            var temp = item.TempPath;
            bool resume;
            lock (gate)
                resume = item.Resumable && item.Size > 0 && item.Segments.Count > 0 &&
                         File.Exists(temp) && new FileInfo(temp).Length == item.Size;

            using (outer.Register(() => Fail(new OperationCanceledException())))
            {
                try
                {
                    if (resume)
                    {
                        file = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
                        lock (gate)
                        {
                            foreach (var s in item.Segments) s.Active = false;
                            done = item.Size - item.Segments.Sum(s => Math.Max(0, s.End - s.Pos));
                        }
                        Spawn();
                        lock (gate) CheckDone();
                    }
                    else
                    {
                        lock (gate) item.Segments.Clear();
                        done = 0;
                        await Start(temp).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) { Fail(ex); }

                await finished.Task.ConfigureAwait(false);
                // Let every connection stop before the file closes.
                while (true)
                {
                    Task[] ws;
                    lock (gate) ws = workers.Where(w => !w.IsCompleted).ToArray();
                    if (ws.Length == 0) break;
                    await Task.WhenAll(ws).ConfigureAwait(false);
                }
            }

            lock (fileLock) { file?.Dispose(); file = null; }
            item.Done = Done;
            if (failure != null)
            {
                if (!item.Resumable) TryDelete(temp); // nothing to resume from
                if (failure is OperationCanceledException) throw new OperationCanceledException();
                throw failure;
            }
            if (item.Size < 0) item.Size = Done;
            lock (gate) item.Segments.Clear();
            var final = item.FilePath;
            if (File.Exists(final)) item.FileName = Http.UniqueName(item.Folder, item.FileName);
            File.Move(temp, item.FilePath);
        }

        // Pushes the bytes written so far to disk, so the piece map saved next matches the file.
        public void Checkpoint()
        {
            lock (fileLock)
            {
                try { file?.Flush(); } catch (Exception logEx) { Log.Error(logEx); }
                item.Done = Done;
            }
        }

        async Task Start(string temp)
        {
            var res = await Send(0, RequestSpan - 1).ConfigureAwait(false);
            int code = (int)res.StatusCode;
            long? total = code == 206 ? Http.TotalFromContentRange(res) : null;
            if (code == 206 && total > 0)
            {
                item.Size = total.Value;
                item.Resumable = true;
                file = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
                MakeSparse(file);
                file.SetLength(total.Value);
                var seg = new Segment { Pos = 0, End = total.Value, Active = true };
                lock (gate)
                {
                    item.Segments.Add(seg);
                    // The first connection keeps its reply; the others split off its tail.
                    workers.Add(Task.Run(async () =>
                    {
                        try { await Pump(seg, res, RequestSpan).ConfigureAwait(false); }
                        catch (Exception logEx) { Log.Error(logEx); /* RunSegment carries on from wherever it stopped */ }
                        await RunSegment(seg, true).ConfigureAwait(false);
                    }));
                }
                Spawn();
                return;
            }
            if (code == 206)
            {
                // A range reply without a total size: start over as a plain stream.
                res.Dispose();
                res = await Send(-1, -1).ConfigureAwait(false);
                code = (int)res.StatusCode;
            }
            if (code != 200)
            {
                res.Dispose();
                throw new HttpStatusError(code);
            }
            item.Resumable = false;
            item.Size = res.Content.Headers.ContentLength ?? -1;
            file = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
            var whole = new Segment { Pos = 0, End = long.MaxValue, Active = true };
            lock (gate)
            {
                item.Segments.Add(whole);
                workers.Add(Task.Run(async () =>
                {
                    try
                    {
                        await Pump(whole, res, long.MaxValue).ConfigureAwait(false);
                        if (item.Size > 0 && Done < item.Size) throw new IOException("Connection closed early");
                        lock (gate) { whole.End = whole.Pos; whole.Active = false; CheckDone(); }
                    }
                    catch (Exception ex) { Fail(ex); }
                }));
            }
        }

        Task<HttpResponseMessage> Send(long from, long to) =>
            Http.Send(Http.Request(item, from, to), cts.Token);

        // Starts connections up to the limit: idle pieces first, then by splitting the biggest.
        void Spawn()
        {
            lock (gate)
            {
                if (failure != null || !item.Resumable || item.Size <= 0) return;
                var segs = item.Segments;
                while (segs.Count(s => s.Active) < maxConn)
                {
                    var seg = segs.FirstOrDefault(s => !s.Active && s.Pos < s.End);
                    if (seg == null)
                    {
                        var big = segs.Where(s => s.Active).OrderByDescending(s => s.End - s.Pos).FirstOrDefault();
                        if (big == null || big.End - big.Pos < 2 * MinSplit) break;
                        long mid = big.Pos + (big.End - big.Pos) / 2;
                        seg = new Segment { Pos = mid, End = big.End };
                        big.End = mid; // that connection stops when it reaches mid
                        segs.Add(seg);
                    }
                    seg.Active = true;
                    var s2 = seg;
                    workers.Add(Task.Run(() => RunSegment(s2, false)));
                }
                segs.RemoveAll(s => !s.Active && s.Pos >= s.End);
            }
        }

        async Task RunSegment(Segment seg, bool first)
        {
            int tries = 0;
            while (true)
            {
                long pos, end;
                lock (gate)
                {
                    if (failure != null || seg.Pos >= seg.End) break;
                    pos = seg.Pos;
                    end = seg.End;
                }
                try
                {
                    long stop = Math.Min(end, pos + RequestSpan);
                    var res = await Send(pos, stop - 1).ConfigureAwait(false);
                    int code = (int)res.StatusCode;
                    if (code != 206 || Http.StartFromContentRange(res) != pos)
                    {
                        res.Dispose();
                        throw new HttpStatusError(code == 206 ? 416 : code, code == 200 ? "Server ignored the range" : null);
                    }
                    await Pump(seg, res, stop).ConfigureAwait(false);
                    if (seg.Pos > pos) tries = 0;
                    else if (seg.Pos < seg.End) throw new IOException("Connection closed early");
                }
                catch (Exception ex)
                {
                    Trace?.Invoke($"{item.FileName} piece {pos}: {ex.GetType().Name} {ex.Message}");
                    if (cts.IsCancellationRequested || failure != null) break;
                    int status = (ex as HttpStatusError)?.Status ?? 0;
                    int active;
                    lock (gate)
                    {
                        active = item.Segments.Count(s => s.Active);
                        if (!first && RefusalCodes.Contains(status))
                        {
                            // The site won't take another connection. Twice: one connection from now on.
                            refusals++;
                            if (refusals >= 2) { maxConn = 1; item.SingleConnection = true; }
                            if (active > 1)
                            {
                                // Hand the piece back; a connection that finishes picks it up.
                                if (refusals < 2) maxConn = Math.Max(1, active - 1);
                                seg.Active = false;
                                CheckDone();
                                return;
                            }
                        }
                    }
                    if (++tries > Retries || status == 404 || status == 410 || status == 401 || (status == 403 && active <= 1))
                    {
                        Fail(ex is HttpStatusError ? ex : new IOException(ex.Message, ex));
                        return;
                    }
                    try { await Task.Delay((int)Math.Min(500 * Math.Pow(2, tries), 8000), cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
            lock (gate) { seg.Active = false; CheckDone(); }
            Spawn(); // dynamic segmentation: split whatever is still downloading
        }

        // Reads one reply into seg, stopping at seg.End (which may shrink while running) or limit.
        // A reply that sends nothing for 30 s is dropped, so the piece is asked for again.
        async Task Pump(Segment seg, HttpResponseMessage res, long limit)
        {
            long lastData = DateTime.UtcNow.Ticks;
            using (res)
            using (cts.Token.Register(res.Dispose)) // .NET Framework reads ignore the token: drop the socket
            using (new Timer(_ => { if (DateTime.UtcNow.Ticks - Interlocked.Read(ref lastData) > TimeSpan.TicksPerSecond * 30) res.Dispose(); }, null, 5000, 5000))
            using (var stream = await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
            {
                var buf = new byte[128 * 1024];
                while (true)
                {
                    lock (gate) if (seg.Pos >= Math.Min(seg.End, limit)) return;
                    int n = await stream.ReadAsync(buf, 0, buf.Length, cts.Token).ConfigureAwait(false);
                    if (n == 0) return;
                    Interlocked.Exchange(ref lastData, DateTime.UtcNow.Ticks);
                    int take;
                    lock (fileLock)
                    {
                        long start;
                        lock (gate)
                        {
                            take = (int)Math.Min(n, Math.Min(seg.End, limit) - seg.Pos);
                            start = seg.Pos;
                            if (take > 0) seg.Pos += take;
                        }
                        if (take <= 0 || file == null) return;
                        file.Position = start;
                        file.Write(buf, 0, take);
                    }
                    Interlocked.Add(ref done, take);
                    await SpeedLimit.Take(take, cts.Token).ConfigureAwait(false);
                }
            }
        }

        // Call with gate held.
        void CheckDone()
        {
            if (failure == null && item.Segments.All(s => !s.Active && s.Pos >= s.End)) finished.TrySetResult(true);
        }

        void Fail(Exception ex)
        {
            lock (gate)
            {
                if (failure != null || finished.Task.IsCompleted) return;
                failure = ex;
            }
            try { cts.Cancel(); } catch (ObjectDisposedException logEx) { Log.Error(logEx); }
            finished.TrySetResult(false);
        }

        static void TryDelete(string path) { try { File.Delete(path); } catch (Exception logEx) { Log.Error(logEx); } }

        // Without this, the first write far into a new file makes Windows fill everything before it
        // with zeros first (gigabytes, for a big file), stalling that connection. Sparse files skip
        // that. Drives that can't do it (FAT, exFAT) just carry on.
        static void MakeSparse(FileStream f)
        {
            try { DeviceIoControl(f.SafeFileHandle, 0x000900C4 /* FSCTL_SET_SPARSE */, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero); }
            catch (Exception logEx) { Log.Error(logEx); }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, IntPtr inBuf, int inSize,
                                           IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);
    }
}
