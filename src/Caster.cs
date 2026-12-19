// PC Manager - Speakers: the controller. Owns capture + stream + Cast session, reconnects when the link drops.
// UI-independent: raises Changed on a background thread, so the UI must marshal to its own thread.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PCManager
{
    enum CastState { Idle, Connecting, Casting, Reconnecting }

    sealed class Caster : IDisposable
    {
        public event Action Changed;

        readonly object gate = new object();
        Loopback audio;
        CastStream server;
        CastSession session;
        int generation;

        public volatile CastState State = CastState.Idle;
        public volatile CastDevice Target;
        public volatile string Note;      // last problem or hint, shown by the UI
        public double Lag = -1;           // seconds the speaker is behind the PC
        public double Volume = -1;        // the speaker's volume 0..1, -1 unknown
        public bool Scanning;

        List<CastDevice> devices = new List<CastDevice>();
        public List<CastDevice> Devices { get { lock (gate) return new List<CastDevice>(devices); } }

        public bool Active { get { return State != CastState.Idle; } }

        void Raise() { var h = Changed; if (h != null) h(); }

        void SetState(CastState s, string note)
        {
            State = s;
            Note = note;
            if (s != CastState.Casting) { Lag = -1; }
            Raise();
        }

        /// Looks for speakers for a few seconds (background thread).
        public Task<List<CastDevice>> ScanAsync()
        {
            return Task.Run(() =>
            {
                Scanning = true; Raise();
                try
                {
                    var found = CastDiscovery.Scan(3000);
                    var t = Target;
                    if (t != null && Active && !found.Exists(f => f.Id == t.Id)) found.Insert(0, t);
                    lock (gate) devices = found;
                    return found;
                }
                finally { Scanning = false; Raise(); }
            });
        }

        /// Starts casting all PC audio to the speaker (switching if already casting).
        public void CastTo(CastDevice d)
        {
            int gen;
            lock (gate)
            {
                StopLocked();
                gen = ++generation;
                Target = d;
                server = new CastStream();
                try { server.Start(0); }
                catch (Exception ex) { server = null; SetState(CastState.Idle, ex.Message); return; }
                audio = new Loopback();
                audio.Pcm += server.Push;
                audio.Start();
            }
            SetState(CastState.Connecting, null);
            var thread = new Thread(() => Run(d, gen)) { IsBackground = true, Name = "cast run" };
            thread.Start();
        }

        public void Stop()
        {
            lock (gate) StopLocked();
            SetState(CastState.Idle, null);
        }

        // Ends the current cast. The session's polite STOP (up to 2.5 s) happens off-thread.
        void StopLocked()
        {
            generation++;
            var s = session; session = null;
            var a = audio; audio = null;
            var sv = server; server = null;
            if (a != null) a.Stop();
            if (sv != null) sv.Dispose();
            if (s != null) Task.Run(() => { try { s.Stop(); } catch (Exception logEx) { Log.Error(logEx); } });
        }

        public void SetVolume(double level)
        {
            var s = session;
            if (s != null) s.SetVolume(level);
            Volume = Math.Max(0, Math.Min(1, level));
        }

        public void Dispose() { Stop(); }

        // For CastHelper (Speaker Cast's options):
        /// Loudest PC sample since the last call (0..1); 0 while not capturing.
        public float TakePeak() { var a = audio; return a == null ? 0f : a.TakePeak(); }
        /// The PC output being captured (its endpoint id), or null.
        public string CaptureDeviceId { get { var a = audio; return a == null ? null : a.DeviceName; } }
        /// The speaker reports it's actually playing (not just connected or buffering).
        public bool SpeakerPlaying { get { var s = session; return s != null && State == CastState.Casting && s.PlayerState == "PLAYING"; } }
        /// Mutes or unmutes the Google speaker itself (fullscreen video plays on the PC meanwhile).
        public void SetSpeakerMuted(bool muted) { var s = session; if (s != null) try { s.SetMuted(muted); } catch (Exception logEx) { Log.Error(logEx); } }

        // For --snapshot only: shows a state without casting anything.
        public void FakeForSnapshot(string speaker, CastState state, string note)
        {
            Target = speaker == null ? null : new CastDevice { Id = "fake", Name = speaker, Model = "", Port = 8009 };
            State = state;
            Note = note;
        }

        bool Current(int gen) { return gen == Volatile.Read(ref generation); }

        void Run(CastDevice d, int gen)
        {
            for (int attempt = 0; Current(gen); attempt++)
            {
                if (attempt > 0) SetState(CastState.Reconnecting, Note);
                var s = new CastSession();
                EndReason reason = EndReason.Lost;
                s.Ended += r => { reason = r; };
                try
                {
                    s.Connect(d);
                    var sv = server;
                    if (sv == null || !Current(gen)) { s.Dispose(); return; }
                    string ip = CastDiscovery.LocalAddressFor(d.Address).ToString();
                    lock (gate) { if (!Current(gen)) { s.Dispose(); return; } session = s; }
                    s.Play("http://" + ip + ":" + sv.Port + "/live.wav", "audio/wav", "Sound from " + Environment.MachineName);
                    if (!Current(gen)) return;
                    attempt = 0;
                    s.StatusChanged += () => { Volume = s.Volume; Raise(); };
                    Volume = s.Volume;
                    SetState(CastState.Casting, null);
                    CastLog.Write("casting to " + d.Name);
                    var watch = new Thread(() => WatchFirstListener(s, sv, gen)) { IsBackground = true };
                    watch.Start();
                    s.KeepNearLive(() => sv.LiveEdgeSeconds, 0.5, 1.8, l => { Lag = l; Raise(); });
                    if (!Current(gen)) return;
                    if (reason == EndReason.StoppedOnSpeaker || reason == EndReason.TakenOver)
                    {
                        lock (gate) { if (Current(gen)) { StopLocked(); } }
                        SetState(CastState.Idle, reason == EndReason.TakenOver ? "Another app took over the speaker" : "Stopped on the speaker");
                        return;
                    }
                    Note = "Lost the speaker, reconnecting";
                }
                catch (Exception ex)
                {
                    if (!Current(gen)) return;
                    CastLog.Write("cast failed: " + ex.Message);
                    Note = ex is TimeoutException ? "The speaker didn't answer" : ex.Message;
                }
                finally
                {
                    lock (gate) { if (session == s) session = null; }
                    s.Dispose();
                }
                int wait = Math.Min(30, 3 + (attempt + 1) * 3) * 1000;
                for (int t = 0; t < wait && Current(gen); t += 250) Thread.Sleep(250);
            }
        }

        // If the speaker never fetches the stream, the firewall (or a guest-network setting) is in the way.
        void WatchFirstListener(CastSession s, CastStream sv, int gen)
        {
            Thread.Sleep(12000);
            if (!Current(gen) || sv.ListenerCount > 0) return;
            Note = "The speaker can't reach this PC. Check Windows Firewall.";
            Raise();
        }
    }

    /// "PCManager.exe --casttest[=speaker name]": lists speakers and, with a name, casts to it for 40 s,
    /// logging to %TEMP%\PCManager-cast.log. Used to check the engine against a real speaker.
    static class CastTest
    {
        public static void Run(string name)
        {
            CastLog.Write("--- casttest ---");
            if (name == "@self") { SelfTest(); return; }
            var found = CastDiscovery.Scan(3500);
            foreach (var d in found) CastLog.Write("found: " + d.Name + " [" + d.Model + "] " + d.Address + ":" + d.Port + (d.IsGroup ? " (group)" : ""));
            if (found.Count == 0) CastLog.Write("no speakers found");
            if (string.IsNullOrEmpty(name)) return;
            var target = found.Find(d => d.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
            if (target == null) { CastLog.Write("no speaker named like '" + name + "'"); return; }
            using (var c = new Caster())
            {
                c.Changed += () => { };
                c.CastTo(target);
                for (int i = 0; i < 20; i++)
                {
                    Thread.Sleep(2000);
                    CastLog.Write("state=" + c.State + " lag=" + c.Lag.ToString("0.00") + " vol=" + c.Volume.ToString("0.00") + " note=" + c.Note);
                }
                c.Stop();
            }
            CastLog.Write("--- done ---");
        }

        // "--casttest=@self": captures real PC audio and reads it back through our own HTTP stream (no speaker needed).
        // Play something during the 11 s; the first 5 s of the stream are the speaker's silent head start.
        static void SelfTest()
        {
            using (var sv = new CastStream())
            using (var audio = new Loopback())
            {
                sv.Start(0);
                audio.Pcm += sv.Push;
                audio.Start();
                var c = new System.Net.Sockets.TcpClient("127.0.0.1", sv.Port);
                var ns = c.GetStream();
                var req = System.Text.Encoding.ASCII.GetBytes("GET /live.wav HTTP/1.1\r\nHost: x\r\n\r\n");
                ns.Write(req, 0, req.Length);
                var all = new System.IO.MemoryStream();
                var buf = new byte[65536];
                long end = Environment.TickCount + 11000;
                ns.ReadTimeout = 500;
                while (Environment.TickCount - end < 0)
                {
                    try { int n = ns.Read(buf, 0, buf.Length); if (n <= 0) break; all.Write(buf, 0, n); }
                    catch (System.IO.IOException) { }
                }
                var data = all.ToArray();
                string text = System.Text.Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 200));
                int body = text.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
                CastLog.Write("device: " + audio.DeviceName);
                CastLog.Write("http: " + text.Substring(0, text.IndexOf("\r\n", StringComparison.Ordinal)) + ", total bytes " + data.Length);
                CastLog.Write("wav header: " + System.Text.Encoding.ASCII.GetString(data, body, 4) + "/" + System.Text.Encoding.ASCII.GetString(data, body + 8, 4) +
                    " rate=" + BitConverter.ToInt32(data, body + 24) + " ch=" + BitConverter.ToInt16(data, body + 22) + " bits=" + BitConverter.ToInt16(data, body + 34));
                int pcmStart = body + 44;
                int liveStart = pcmStart + Loopback.BytesPerSecond * 5;
                int peakPre = 0, peakLive = 0;
                for (int i = pcmStart; i + 1 < data.Length; i += 2)
                {
                    int v = Math.Abs((int)BitConverter.ToInt16(data, i));
                    if (i < liveStart) { if (v > peakPre) peakPre = v; } else if (v > peakLive) peakLive = v;
                }
                double liveSecs = Math.Max(0, data.Length - liveStart) / (double)Loopback.BytesPerSecond;
                CastLog.Write("prefill peak=" + peakPre + " (should be 0); live part " + liveSecs.ToString("0.0") + " s of audio in ~6 s (real time), peak=" + peakLive + "/32767");
                c.Close();
            }
            CastLog.Write("--- done ---");
        }
    }
}
