using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace PCManager
{
    // The player's tone controls, in dB (balance -1 left .. 1 right). The same chain as the web
    // prototype: preamp, bass shelf, five peaking bands, treble shelf, then balance.
    class Tone
    {
        public static readonly float[] Freqs = { 60, 230, 910, 3600, 14000 };
        public bool EqOn = true;
        public float Preamp, Bass, Treble, Balance;
        public float[] Bands = new float[5];

        public Tone Clone() { var t = (Tone)MemberwiseClone(); t.Bands = (float[])Bands.Clone(); return t; }

        // For settings.ini: "1;preamp;bass;treble;balance;b1,b2,b3,b4,b5".
        static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
        public string Save()
        {
            return (EqOn ? "1" : "0") + ";" + string.Join(";", new[] { Preamp, Bass, Treble, Balance }.Select(v => v.ToString("0.##", Inv))) + ";" +
                   string.Join(",", Bands.Select(v => v.ToString("0.##", Inv)));
        }

        public static Tone Parse(string s)
        {
            var t = new Tone();
            var p = (s ?? "").Split(';');
            if (p.Length < 6) return t;
            float v;
            t.EqOn = p[0] != "0";
            if (float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out v)) t.Preamp = Clamp(v, 12);
            if (float.TryParse(p[2], System.Globalization.NumberStyles.Float, Inv, out v)) t.Bass = Clamp(v, 12);
            if (float.TryParse(p[3], System.Globalization.NumberStyles.Float, Inv, out v)) t.Treble = Clamp(v, 12);
            if (float.TryParse(p[4], System.Globalization.NumberStyles.Float, Inv, out v)) t.Balance = Clamp(v, 1);
            var b = p[5].Split(',');
            for (int i = 0; i < 5 && i < b.Length; i++)
                if (float.TryParse(b[i], System.Globalization.NumberStyles.Float, Inv, out v)) t.Bands[i] = Clamp(v, 12);
            return t;
        }

        static float Clamp(float v, float max) { return Math.Max(-max, Math.Min(max, v)); }
    }

    enum PlayState { Stopped, Playing, Paused }

    // ---------------------------------------------------------------- engine --
    // Plays one file after another with no gap between them: Media Foundation decodes each file to
    // float samples, the tone and volume are applied here, and WASAPI (shared mode) plays the result.
    // Everything runs on one thread of its own, made on the first Play, so the player costs nothing
    // until it's used. While playing it wakes about 33 times a second to top up a 150 ms buffer;
    // paused for 20 s it lets go of the sound device, and stopped it sleeps.
    // The UI calls the public methods; the engine answers through the events, posted to the UI thread.
    sealed class AudioEngine : IDisposable
    {
        const long BufferHns = 1500000;          // 150 ms
        const int WakeMs = 30, IdleReleaseMs = 20000, DeviceCheckMs = 2000;
        const int RingSize = 8192;                // the spectrum's look back, in frames

        public event Action<string> TrackStarted; // a file began playing (the first, or the next one)
        public event Action<string> Failed;       // a file couldn't be played
        public event Action Ended;                // the last file finished
        public event Action StateChanged;         // paused, resumed or stopped

        public volatile float Volume = 1;         // 0..1, as set by the slider (applied on a curve)
        public volatile Tone Tone = new Tone();   // replaced as a whole when it changes
        public volatile int Glitches;             // times the buffer ran dry while playing (for --audiotest)

        readonly Action<Action> post;
        readonly object gate = new object();
        readonly Queue<Action> commands = new Queue<Action>();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        Thread thread;
        bool quit;

        // What the UI reads (under gate).
        PlayState state;
        string current;
        double position, duration;
        string next;

        public AudioEngine(Action<Action> post) { this.post = post; }

        public PlayState State { get { lock (gate) return state; } }
        public string Current { get { lock (gate) return current; } }
        public double Position { get { lock (gate) return position; } }
        public double Duration { get { lock (gate) return duration; } }

        // ---- commands (UI thread)
        public void Play(string path, double at = 0, bool paused = false) { Send(() => Open(path, at, paused)); }
        public void Pause() { Send(DoPause); }
        public void Resume() { Send(DoResume); }
        public void Seek(double seconds) { Send(() => DoSeek(seconds)); }
        public void Stop() { Send(() => Finish(false)); }
        // The file to carry straight on with when the current one ends (null: stop there).
        public void SetNext(string path) { lock (gate) next = path; }

        void Send(Action a)
        {
            lock (gate) commands.Enqueue(a);
            if (thread == null)
            {
                thread = new Thread(Run) { IsBackground = true, Name = "Player audio" };
                thread.SetApartmentState(ApartmentState.MTA);
                thread.Start();
            }
            wake.Set();
        }

        public void Dispose()
        {
            if (thread == null) return;
            quit = true;
            wake.Set();
            thread.Join(1000);
            thread = null;
        }

        // ---- the engine thread
        IMFSourceReader reader;
        string decoding;          // the file the reader has open
        int rate;                 // its sample rate (the stream's, as the device plays it)
        int channels;             // its channel count (made stereo here)
        bool readerDone;          // reached the end of everything there is to play
        IAudioClient client;
        IAudioRenderClient render;
        int clientRate, bufferFrames;
        long written;             // frames handed to the device since it last started from empty
        bool running, switchPending;
        Mark switchMark;          // the file to go on with once the device is remade at its rate
        int fillCount;            // frames already gathered in this round, not yet handed over
        long idleSince;
        long lastDeviceCheck;
        string deviceId;

        // Where each file starts in the stream of frames, so the one actually playing is known.
        struct Mark { public long Frame; public string Path; public double Start, Duration; }
        readonly List<Mark> marks = new List<Mark>();

        // Decoded stereo frames waiting to be played.
        float[] dec = new float[8192];
        int decPos, decLen;       // in floats
        float[] outBuf = new float[0];

        void Run()
        {
            int task = 0;
            IntPtr mmcss = AvSetMmThreadCharacteristics("Audio", ref task);
            bool mf = false;
            try { MFStartup(0x20070, 1 /* MFSTARTUP_LITE: no network */); mf = true; } catch (Exception logEx) { Log.Error(logEx); }
            while (!quit)
            {
                wake.WaitOne(running ? WakeMs : client != null ? 1000 : Timeout.Infinite);
                if (quit) break;
                for (;;)
                {
                    Action a;
                    lock (gate) { if (commands.Count == 0) break; a = commands.Dequeue(); }
                    if (!mf) { lock (gate) current = null; Raise(Failed, "Media Foundation isn't available"); continue; }
                    try { a(); }
                    catch (Exception) { Fail(); }
                }
                try
                {
                    if (running) { Fill(); if (running) CheckDevice(); }
                    else if (client != null && Environment.TickCount - idleSince >= IdleReleaseMs) { ReleaseDevice(); ReleaseReader(); }
                }
                catch (COMException) { Recover(); }
            }
            ReleaseDevice();
            ReleaseReader();
            if (mf) try { MFShutdown(); } catch (Exception logEx) { Log.Error(logEx); }
            if (mmcss != IntPtr.Zero) AvRevertMmThreadCharacteristics(mmcss);
        }

        // Starts a file at `at` seconds, dropping whatever was queued for the device.
        void Open(string path, double at, bool paused)
        {
            ReleaseReader();
            decPos = decLen = 0;
            readerDone = switchPending = false;
            if (!OpenReader(path)) { Fail(path); return; }
            if (at > 0) SeekReader(at);
            if (client != null && clientRate != rate) ReleaseDevice();
            if (client == null) InitDevice();
            else { client.Stop(); client.Reset(); }
            written = 0;
            marks.Clear();
            marks.Add(new Mark { Frame = 0, Path = path, Start = at, Duration = ReaderDuration() });
            Publish(marks[0], at, paused ? PlayState.Paused : PlayState.Playing);
            Raise(TrackStarted, path);
            running = false;
            idleSince = Environment.TickCount;
            if (!paused) { Fill(); client.Start(); running = true; }
        }

        void DoPause()
        {
            if (!running) return;
            client.Stop();
            running = false;
            idleSince = Environment.TickCount;
            lock (gate) if (state == PlayState.Playing) state = PlayState.Paused;
            Raise(StateChanged);
        }

        void DoResume()
        {
            string path;
            double at;
            lock (gate) { if (state != PlayState.Paused || current == null) return; path = current; at = position; }
            if (client == null || reader == null) { Open(path, at, false); return; }
            client.Start();
            running = true;
            lock (gate) state = PlayState.Playing;
            Raise(StateChanged);
        }

        void DoSeek(double seconds)
        {
            string path;
            PlayState was;
            lock (gate) { path = current; was = state; }
            if (path == null) return;
            Open(path, Math.Max(0, seconds), was != PlayState.Playing);
        }

        void Finish(bool ended)
        {
            running = false;
            ReleaseDevice();
            ReleaseReader();
            marks.Clear();
            lock (gate) { state = PlayState.Stopped; position = 0; }
            Raise(StateChanged);
            if (ended) Raise(Ended);
        }

        void Fail(string path = null)
        {
            lock (gate) path = path ?? decoding ?? current;
            Finish(false);
            lock (gate) current = null;
            Raise(Failed, path);
        }

        // The device went away (headphones unplugged) or changed: carry on where it was on the new default.
        void Recover()
        {
            string path;
            double at;
            lock (gate) { if (state != PlayState.Playing) return; path = current; at = position; }
            ReleaseDevice();
            if (path != null) try { Open(path, at, false); } catch (Exception) { Fail(path); }
        }

        void CheckDevice()
        {
            long now = Environment.TickCount;
            if (now - lastDeviceCheck < DeviceCheckMs) return;
            lastDeviceCheck = now;
            if (DefaultDeviceId() != deviceId) Recover();
        }

        // ---- feeding the device
        void Fill()
        {
            int padding;
            client.GetCurrentPadding(out padding);
            long played = written - padding;
            Track(played);
            Interlocked.Exchange(ref ringPlayed, ringTotal - padding);

            // At the end, or before a file at a different sample rate: let the device play out, then go on.
            if (readerDone || switchPending)
            {
                if (padding > 0) return;
                if (readerDone) { Finish(true); return; }
                switchPending = false;
                client.Stop();
                ReleaseDevice();
                InitDevice();
                written = 0;
                var m = switchMark;
                m.Frame = 0; // the new device counts from its own start
                marks.Clear();
                marks.Add(m);
                Publish(m, m.Start, PlayState.Playing);
                Raise(TrackStarted, m.Path);
                padding = 0;
                client.Start();
                running = true; // ReleaseDevice stopped it
            }
            else if (padding == 0 && written > 0) Glitches++;

            int free = bufferFrames - padding;
            if (free < bufferFrames / 4) return;
            if (outBuf.Length < free * 2) outBuf = new float[free * 2];
            int n = 0;
            while (n < free)
            {
                fillCount = n;
                if (decPos >= decLen && !Decode()) break;
                int take = Math.Min(free - n, (decLen - decPos) / 2);
                Array.Copy(dec, decPos, outBuf, n * 2, take * 2);
                decPos += take * 2;
                n += take;
            }
            if (n == 0) return;
            Process(outBuf, n);
            IntPtr data;
            render.GetBuffer(n, out data);
            Marshal.Copy(outBuf, 0, data, n * 2);
            render.ReleaseBuffer(n, 0);
            written += n;
        }

        // The file now playing: moves on once the device has played up to the next one's first frame.
        void Track(long played)
        {
            while (marks.Count > 1 && marks[1].Frame <= played)
            {
                marks.RemoveAt(0);
                Publish(marks[0], marks[0].Start, PlayState.Playing);
                Raise(TrackStarted, marks[0].Path);
            }
            if (marks.Count == 0) return;
            var m = marks[0];
            double pos = m.Start + Math.Max(0, played - m.Frame) / (double)Math.Max(1, clientRate);
            lock (gate) position = m.Duration > 0 ? Math.Min(pos, m.Duration) : pos;
        }

        void Publish(Mark m, double at, PlayState s)
        {
            lock (gate) { current = m.Path; duration = m.Duration; position = at; state = s; }
        }

        // Decodes the next piece into dec. At the end of a file it carries straight on with the next
        // one (gapless); false when there's nothing more for now.
        bool Decode()
        {
            decPos = decLen = 0;
            while (reader != null)
            {
                int actual, flags;
                long time;
                IMFSample sample;
                reader.ReadSample(FirstAudio, 0, out actual, out flags, out time, out sample);
                if ((flags & 0x20 /* CURRENTMEDIATYPECHANGED */) != 0) ReadFormat();
                if (sample != null)
                {
                    try { Append(sample); }
                    finally { Marshal.ReleaseComObject(sample); }
                    // The stream changed rate (HE-AAC can, at its start): remake the device at the new one,
                    // straight away if nothing has been played yet, else once the device has played out.
                    if (decLen > 0 && rate != clientRate)
                    {
                        if (written == 0 && fillCount == 0)
                        {
                            bool was = running;
                            ReleaseDevice();
                            InitDevice();
                            if (was) { client.Start(); running = true; }
                            return false;
                        }
                        switchMark = new Mark { Path = decoding, Start = time / 1e7, Duration = marks.Count > 0 ? marks[marks.Count - 1].Duration : 0 };
                        switchPending = true;
                        return false;
                    }
                    if (decLen > 0) return true;
                }
                // A damaged file ends where it breaks.
                if ((flags & 0x3 /* ERROR | ENDOFSTREAM */) == 0) continue;
                ReleaseReader();
                // On to the next file, which starts where this one's last frame ends.
                string path;
                lock (gate) { path = next; next = null; }
                if (path == null) { readerDone = true; return false; }
                if (!OpenReader(path)) { readerDone = true; Raise(Failed, path); return false; }
                var m = new Mark { Frame = written + fillCount, Path = path, Start = 0, Duration = ReaderDuration() };
                if (rate != clientRate) { switchMark = m; switchPending = true; return false; }
                marks.Add(m);
            }
            return false;
        }

        // Copies a decoded sample into dec as stereo (mono doubled; more channels folded down).
        void Append(IMFSample sample)
        {
            IMFMediaBuffer buf;
            sample.ConvertToContiguousBuffer(out buf);
            try
            {
                IntPtr p;
                int max, len;
                buf.Lock(out p, out max, out len);
                try
                {
                    int ch = Math.Max(1, channels), frames = len / 4 / ch;
                    if (frames <= 0) return;
                    if (dec.Length < frames * 2) dec = new float[frames * 2];
                    if (ch == 2) { Marshal.Copy(p, dec, 0, frames * 2); decLen = frames * 2; return; }
                    if (scratch.Length < frames * ch) scratch = new float[frames * ch];
                    Marshal.Copy(p, scratch, 0, frames * ch);
                    for (int i = 0; i < frames; i++)
                    {
                        int s = i * ch;
                        float l, r;
                        if (ch == 1) l = r = scratch[s];
                        else
                        {
                            // FL FR FC LFE BL BR ...: centre and surrounds folded into left and right.
                            float c = ch > 2 ? scratch[s + 2] * 0.707f : 0, bl = ch > 4 ? scratch[s + 4] * 0.5f : 0, br = ch > 5 ? scratch[s + 5] * 0.5f : 0;
                            l = scratch[s] + c + bl;
                            r = scratch[s + 1] + c + br;
                        }
                        dec[i * 2] = l;
                        dec[i * 2 + 1] = r;
                    }
                    decLen = frames * 2;
                }
                finally { buf.Unlock(); }
            }
            finally { Marshal.ReleaseComObject(buf); }
        }
        float[] scratch = new float[0];

        // ---- tone, balance and volume
        Tone toneApplied;
        int toneRate;
        readonly Biquad[] filters = new Biquad[7];
        float preGain = 1, volNow = -1;

        void Process(float[] x, int frames)
        {
            var t = Tone;
            if (t != toneApplied || toneRate != clientRate) Design(t);
            bool eq = t.EqOn;
            float vol = Volume;
            vol = vol * vol; // a curve that sounds even across the slider
            if (volNow < 0) volNow = vol;
            float step = (vol - volNow) / frames, v = volNow;
            float bl = t.Balance > 0 ? 1 - t.Balance : 1, br = t.Balance < 0 ? 1 + t.Balance : 1;
            for (int i = 0; i < frames; i++)
            {
                float l = x[i * 2], r = x[i * 2 + 1];
                if (eq)
                {
                    l *= preGain;
                    r *= preGain;
                    for (int f = 0; f < filters.Length; f++)
                        if (filters[f].On) { l = filters[f].L(l); r = filters[f].R(r); }
                }
                l *= bl;
                r *= br;
                Ring((l + r) * 0.5f);
                v += step;
                l *= v;
                r *= v;
                x[i * 2] = l > 1 ? 1 : l < -1 ? -1 : l;
                x[i * 2 + 1] = r > 1 ? 1 : r < -1 ? -1 : r;
            }
            volNow = vol;
        }

        void Design(Tone t)
        {
            toneApplied = t;
            toneRate = clientRate;
            float fs = Math.Max(8000, clientRate);
            preGain = (float)Math.Pow(10, t.Preamp / 20);
            filters[0].Shelf(fs, 120, t.Bass, false);
            for (int i = 0; i < 5; i++) filters[i + 1].Peak(fs, Tone.Freqs[i], t.Bands[i], 1.05);
            filters[6].Shelf(fs, 6500, t.Treble, true);
        }

        // One RBJ biquad (as the Web Audio filters), stereo, in transposed direct form II.
        struct Biquad
        {
            public bool On;
            float b0, b1, b2, a1, a2, l1, l2, r1, r2;

            public float L(float x) { float y = b0 * x + l1; l1 = b1 * x - a1 * y + l2; l2 = b2 * x - a2 * y; return y; }
            public float R(float x) { float y = b0 * x + r1; r1 = b1 * x - a1 * y + r2; r2 = b2 * x - a2 * y; return y; }

            public void Peak(double fs, double f, double db, double q)
            {
                if (Off(db, fs, f)) return;
                double A = Math.Pow(10, db / 40), w = 2 * Math.PI * f / fs, al = Math.Sin(w) / (2 * q), c = Math.Cos(w);
                Set(1 + al * A, -2 * c, 1 - al * A, 1 + al / A, -2 * c, 1 - al / A);
            }

            public void Shelf(double fs, double f, double db, bool high)
            {
                if (Off(db, fs, f)) return;
                double A = Math.Pow(10, db / 40), w = 2 * Math.PI * f / fs, c = Math.Cos(w), s = Math.Sin(w);
                double al = s / 2 * Math.Sqrt(2), sq = 2 * Math.Sqrt(A) * al; // shelf slope 1
                if (high) Set(A * ((A + 1) + (A - 1) * c + sq), -2 * A * ((A - 1) + (A + 1) * c), A * ((A + 1) + (A - 1) * c - sq),
                              (A + 1) - (A - 1) * c + sq, 2 * ((A - 1) - (A + 1) * c), (A + 1) - (A - 1) * c - sq);
                else Set(A * ((A + 1) - (A - 1) * c + sq), 2 * A * ((A - 1) - (A + 1) * c), A * ((A + 1) - (A - 1) * c - sq),
                         (A + 1) + (A - 1) * c + sq, -2 * ((A - 1) + (A + 1) * c), (A + 1) + (A - 1) * c - sq);
            }

            // A flat filter is skipped altogether (and starts clean when turned on).
            bool Off(double db, double fs, double f)
            {
                if (Math.Abs(db) >= 0.05 && f < fs * 0.49) return false;
                if (On) l1 = l2 = r1 = r2 = 0;
                On = false;
                return true;
            }

            void Set(double B0, double B1, double B2, double A0, double A1, double A2)
            {
                b0 = (float)(B0 / A0); b1 = (float)(B1 / A0); b2 = (float)(B2 / A0); a1 = (float)(A1 / A0); a2 = (float)(A2 / A0);
                On = true;
            }
        }

        // ---- spectrum (the UI thread reads what the device is playing right now)
        readonly float[] ring = new float[RingSize];
        long ringTotal, ringPlayed;

        void Ring(float v) { ring[ringTotal++ & (RingSize - 1)] = v; }

        const int FftN = 1024;
        float[] window, re, im;

        // Fills bars (0..1 each, low to high, on a log scale of 50 Hz - 16 kHz); false when silent or stopped.
        public bool Spectrum(float[] bars)
        {
            if (State != PlayState.Playing) return false;
            if (window == null)
            {
                window = new float[FftN];
                for (int i = 0; i < FftN; i++) window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FftN - 1)));
                re = new float[FftN];
                im = new float[FftN];
            }
            long end = Interlocked.Read(ref ringPlayed);
            for (int i = 0; i < FftN; i++)
            {
                re[i] = ring[(end - FftN + i) & (RingSize - 1)] * window[i];
                im[i] = 0;
            }
            Fft(re, im);
            int fs = Math.Max(8000, clientRate);
            double lo = 50, hi = Math.Min(16000, fs / 2.0);
            bool any = false;
            for (int b = 0; b < bars.Length; b++)
            {
                double f0 = lo * Math.Pow(hi / lo, b / (double)bars.Length), f1 = lo * Math.Pow(hi / lo, (b + 1) / (double)bars.Length);
                int i0 = Math.Max(1, (int)(f0 * FftN / fs)), i1 = Math.Max(i0, Math.Min(FftN / 2 - 1, (int)(f1 * FftN / fs)));
                double m = 0;
                for (int i = i0; i <= i1; i++) m = Math.Max(m, re[i] * re[i] + im[i] * im[i]);
                double db = 10 * Math.Log10(m / (FftN * FftN / 16.0) + 1e-12);
                float v = (float)Math.Max(0, Math.Min(1, (db + 62) / 58));
                bars[b] = v;
                if (v > 0.02f) any = true;
            }
            return any;
        }

        static void Fft(float[] re, float[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { float t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t; }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = -2 * Math.PI / len;
                float wr = (float)Math.Cos(ang), wi = (float)Math.Sin(ang);
                for (int i = 0; i < n; i += len)
                {
                    float cr = 1, ci = 0;
                    for (int k = 0; k < len / 2; k++)
                    {
                        int a = i + k, b = a + len / 2;
                        float tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                        re[b] = re[a] - tr; im[b] = im[a] - ti;
                        re[a] += tr; im[a] += ti;
                        float nr = cr * wr - ci * wi;
                        ci = cr * wi + ci * wr;
                        cr = nr;
                    }
                }
            }
        }

        // ---- Media Foundation
        const int FirstAudio = -3, AllStreams = -2, MediaSource = -1;
        static Guid MT_MAJOR = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
            MT_CHANNELS = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a"), MT_RATE = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),
            Audio = new Guid("73647561-0000-0010-8000-00aa00389b71"), Float = new Guid("00000003-0000-0010-8000-00aa00389b71"),
            PD_DURATION = new Guid("6c990d33-bb8e-477a-8598-0d5d96fcd88a");

        bool OpenReader(string path)
        {
            IMFSourceReader r = null;
            try
            {
                MFCreateSourceReaderFromURL(path, IntPtr.Zero, out r);
                r.SetStreamSelection(AllStreams, false);
                r.SetStreamSelection(FirstAudio, true); // the picture of a video isn't decoded at all
                IMFMediaType t;
                MFCreateMediaType(out t);
                try
                {
                    t.SetGUID(ref MT_MAJOR, ref Audio);
                    t.SetGUID(ref MT_SUBTYPE, ref Float);
                    r.SetCurrentMediaType(FirstAudio, IntPtr.Zero, t);
                }
                finally { Marshal.ReleaseComObject(t); }
                reader = r;
                decoding = path;
                ReadFormat();
                return rate > 0;
            }
            catch (Exception)
            {
                if (r != null) Marshal.ReleaseComObject(r);
                reader = null;
                decoding = null;
                return false;
            }
        }

        void ReadFormat()
        {
            IMFMediaType t;
            reader.GetCurrentMediaType(FirstAudio, out t);
            try
            {
                int ch, sr;
                t.GetUINT32(ref MT_CHANNELS, out ch);
                t.GetUINT32(ref MT_RATE, out sr);
                channels = ch;
                rate = sr;
            }
            finally { Marshal.ReleaseComObject(t); }
        }

        double ReaderDuration()
        {
            try
            {
                PROPVARIANT v;
                reader.GetPresentationAttribute(MediaSource, ref PD_DURATION, out v);
                return v.vt == 21 /* VT_UI8 */ ? v.value / 1e7 : 0;
            }
            catch (Exception) { return 0; }
        }

        void SeekReader(double seconds)
        {
            var v = new PROPVARIANT { vt = 20 /* VT_I8 */, value = (long)(seconds * 1e7) };
            var none = Guid.Empty;
            reader.SetCurrentPosition(ref none, ref v);
        }

        void ReleaseReader()
        {
            if (reader != null) Marshal.ReleaseComObject(reader);
            reader = null;
            decoding = null;
        }

        // ---- WASAPI
        void InitDevice()
        {
            var en = NewEnumerator();
            IMMDevice dev = null;
            IntPtr wf = Marshal.AllocCoTaskMem(18);
            try
            {
                en.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out dev);
                dev.GetId(out deviceId);
                var iid = typeof(IAudioClient).GUID;
                object o;
                dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out o);
                client = (IAudioClient)o;
                // Float stereo at the file's own rate; Windows converts to the device's rate when they differ.
                int sr = Math.Max(8000, rate);
                Marshal.WriteInt16(wf, 0, 3);          // WAVE_FORMAT_IEEE_FLOAT
                Marshal.WriteInt16(wf, 2, 2);          // channels
                Marshal.WriteInt32(wf, 4, sr);
                Marshal.WriteInt32(wf, 8, sr * 8);     // bytes per second
                Marshal.WriteInt16(wf, 12, 8);         // block align
                Marshal.WriteInt16(wf, 14, 32);        // bits
                Marshal.WriteInt16(wf, 16, 0);
                client.Initialize(0 /* shared */, unchecked((int)0x88000000) /* AUTOCONVERTPCM | SRC_DEFAULT_QUALITY */, BufferHns, 0, wf, IntPtr.Zero);
                client.GetBufferSize(out bufferFrames);
                var rid = typeof(IAudioRenderClient).GUID;
                client.GetService(ref rid, out o);
                render = (IAudioRenderClient)o;
                clientRate = sr;
                volNow = -1;
                lastDeviceCheck = Environment.TickCount;
            }
            catch (Exception)
            {
                ReleaseDevice();
                throw;
            }
            finally
            {
                Marshal.FreeCoTaskMem(wf);
                if (dev != null) Marshal.ReleaseComObject(dev);
                Marshal.ReleaseComObject(en);
            }
        }

        string DefaultDeviceId()
        {
            IMMDeviceEnumerator en = null;
            IMMDevice dev = null;
            try
            {
                en = NewEnumerator();
                en.GetDefaultAudioEndpoint(0, 1, out dev);
                string id;
                dev.GetId(out id);
                return id;
            }
            catch (Exception) { return null; }
            finally
            {
                if (dev != null) Marshal.ReleaseComObject(dev);
                if (en != null) Marshal.ReleaseComObject(en);
            }
        }

        void ReleaseDevice()
        {
            running = false;
            if (client != null) try { client.Stop(); } catch (Exception logEx) { Log.Error(logEx); }
            if (render != null) Marshal.ReleaseComObject(render);
            if (client != null) Marshal.ReleaseComObject(client);
            render = null;
            client = null;
            deviceId = null;
        }

        void Raise(Action e) { var h = e; if (h != null) post(h); }
        void Raise(Action<string> e, string arg) { var h = e; if (h != null) post(() => h(arg)); }

        // ---- interop
        [StructLayout(LayoutKind.Explicit, Size = 24)] struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public long value; }

        [DllImport("mfplat.dll", ExactSpelling = true, PreserveSig = false)] static extern void MFStartup(int version, int flags);
        [DllImport("mfplat.dll", ExactSpelling = true, PreserveSig = false)] static extern void MFShutdown();
        [DllImport("mfplat.dll", ExactSpelling = true, PreserveSig = false)] static extern void MFCreateMediaType(out IMFMediaType type);
        [DllImport("mfreadwrite.dll", ExactSpelling = true, PreserveSig = false)]
        static extern void MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, IntPtr attributes, out IMFSourceReader reader);
        [DllImport("avrt.dll", EntryPoint = "AvSetMmThreadCharacteristicsW", CharSet = CharSet.Unicode)] static extern IntPtr AvSetMmThreadCharacteristics(string task, ref int index);
        [DllImport("avrt.dll")] static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);

        [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFSourceReader
        {
            void GetStreamSelection(int stream, [MarshalAs(UnmanagedType.Bool)] out bool selected);
            void SetStreamSelection(int stream, [MarshalAs(UnmanagedType.Bool)] bool selected);
            void GetNativeMediaType(int stream, int index, out IMFMediaType type);
            void GetCurrentMediaType(int stream, out IMFMediaType type);
            void SetCurrentMediaType(int stream, IntPtr reserved, IMFMediaType type);
            void SetCurrentPosition(ref Guid timeFormat, ref PROPVARIANT position);
            void ReadSample(int stream, int control, out int actualStream, out int flags, out long timestamp, out IMFSample sample);
            void Flush(int stream);
            void GetServiceForStream(int stream, ref Guid service, ref Guid iid, out IntPtr obj);
            void GetPresentationAttribute(int stream, ref Guid key, out PROPVARIANT value);
        }

        // IMFAttributes comes first in both of these; only the methods used are typed, the rest hold their places.
        [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFMediaType
        {
            void GetItem(); void GetItemType(); void CompareItem(); void Compare();
            void GetUINT32(ref Guid key, out int value);
            void GetUINT64(); void GetDouble(); void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString();
            void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem(); void DeleteAllItems();
            void SetUINT32(ref Guid key, int value);
            void SetUINT64(); void SetDouble();
            void SetGUID(ref Guid key, ref Guid value);
        }

        [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFSample
        {
            void GetItem(); void GetItemType(); void CompareItem(); void Compare(); void GetUINT32(); void GetUINT64(); void GetDouble(); void GetGUID();
            void GetStringLength(); void GetString(); void GetAllocatedString(); void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown();
            void SetItem(); void DeleteItem(); void DeleteAllItems(); void SetUINT32(); void SetUINT64(); void SetDouble(); void SetGUID(); void SetString();
            void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore(); void GetCount(); void GetItemByIndex(); void CopyAllItems();
            void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime(); void SetSampleTime(); void GetSampleDuration(); void SetSampleDuration();
            void GetBufferCount(); void GetBufferByIndex();
            void ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
        }

        [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFMediaBuffer
        {
            void Lock(out IntPtr data, out int maxLength, out int currentLength);
            void Unlock();
        }

        // The device enumerator, made from its CLSID. Windows hands every caller in the process the
        // same enumerator, so .NET wraps it once; a [ComImport] class here would clash with the
        // widget's volume bar (AudioMonitor) asking for it first (InvalidCastException, no sound).
        static readonly Guid EnumeratorClsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        static IMMDeviceEnumerator NewEnumerator() { return (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorClsid)); }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            void EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            void OpenPropertyStore(int stgmAccess, out IntPtr properties);
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            void Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
            void GetBufferSize(out int frames);
            void GetStreamLatency(out long latency);
            void GetCurrentPadding(out int frames);
            void IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
            void GetMixFormat(out IntPtr format);
            void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
            void Start();
            void Stop();
            void Reset();
            void SetEventHandle(IntPtr handle);
            void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioRenderClient
        {
            void GetBuffer(int frames, out IntPtr data);
            void ReleaseBuffer(int frames, int flags);
        }
    }

    // ------------------------------------------------------------------ tags --
    // A file's title and artist, from Windows' own property handlers (MP3, FLAC, M4A, WMA ...).
    static class Tags
    {
        public static void Read(string path, out string title, out string artist, out double seconds)
        {
            title = artist = null;
            seconds = 0;
            IPropertyStore store = null;
            try
            {
                var iid = typeof(IPropertyStore).GUID;
                SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out store);
                title = Get(store, "f29f85e0-4ff9-1068-ab91-08002b27b3d9", 2);               // System.Title
                artist = Get(store, "fd122953-fa93-4ef7-92c3-04c946b2f7c8", 100)             // System.Music.DisplayArtist
                         ?? Get(store, "56a3372e-ce9c-11d2-9f0e-006097c686f6", 13);          // System.Music.AlbumArtist
                var key = new PROPERTYKEY { fmtid = new Guid("64440490-4c8b-11d1-8b70-080036b11a03"), pid = 3 }; // System.Media.Duration
                PROPVARIANT v;
                store.GetValue(ref key, out v);
                if (v.vt == 21 /* VT_UI8, in 100 ns */) seconds = (IntPtr.Size == 8 ? v.p.ToInt64() : v.p2.ToInt64() << 32 | (uint)v.p.ToInt32()) / 1e7;
                PropVariantClear(ref v);
            }
            catch (Exception logEx) { Log.Error(logEx); }
            finally { if (store != null) Marshal.ReleaseComObject(store); }
        }

        static string Get(IPropertyStore store, string fmtid, int pid)
        {
            var key = new PROPERTYKEY { fmtid = new Guid(fmtid), pid = pid };
            PROPVARIANT v;
            store.GetValue(ref key, out v);
            try
            {
                string s = v.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(v.p) : null;
                return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            }
            finally { PropVariantClear(ref v); }
        }

        [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public int pid; }
        [StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p, p2; }

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pvar);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHGetPropertyStoreFromParsingName(string path, IntPtr bindCtx, int flags, ref Guid iid, out IPropertyStore store);

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            void GetCount(out int count);
            void GetAt(int index, out PROPERTYKEY key);
            void GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        }
    }

    // "PCManager.exe --audiotest=<folder>": plays the folder's files silently (volume 0) and writes
    // audiotest.txt there: each file's length and position after playing and seeking, the order
    // the files followed each other in (gapless), buffer underruns and the CPU it took.
    static class AudioTest
    {
        public static void Run(string dir)
        {
            var log = new System.Text.StringBuilder();
            var posted = new Queue<Action>();
            var engine = new AudioEngine(a => { lock (posted) posted.Enqueue(a); });
            var started = new List<string>();
            engine.TrackStarted += p => started.Add(System.IO.Path.GetFileName(p));
            engine.Failed += p => log.AppendLine("  failed: " + System.IO.Path.GetFileName(p));
            engine.Ended += () => log.AppendLine("  ended");
            engine.Volume = 0;
            Action<int> wait = ms =>
            {
                var until = Environment.TickCount + ms;
                while (Environment.TickCount - until < 0)
                {
                    Thread.Sleep(20);
                    for (;;) { Action a; lock (posted) { if (posted.Count == 0) break; a = posted.Dequeue(); } a(); }
                }
            };
            var files = new List<string>(System.IO.Directory.GetFiles(dir, "a.*"));
            files.Sort();
            foreach (var f in files)
            {
                engine.Play(f);
                wait(1500);
                double p1 = engine.Position;
                engine.Seek(4);
                wait(600);
                log.AppendLine(System.IO.Path.GetFileName(f) + ": " + engine.State + ", length " + engine.Duration.ToString("0.00") +
                               " s, at " + p1.ToString("0.00") + " s after 1.5 s, " + engine.Position.ToString("0.00") + " s after seeking to 4 and 0.6 s");
            }
            // Gapless: one after another, a change of sample rate, a mono file and one that can't play.
            started.Clear();
            engine.Glitches = 0;
            var chain = new[] { "a.mp3", "a.flac", "b48.flac", "mono.mp3", "bad.mp3", "a.wav" };
            int at = 0;
            engine.TrackStarted += p => { at = Array.IndexOf(chain, System.IO.Path.GetFileName(p)); engine.SetNext(at + 1 < chain.Length ? System.IO.Path.Combine(dir, chain[at + 1]) : null); };
            engine.Failed += p => { int i = Array.IndexOf(chain, System.IO.Path.GetFileName(p)); if (i >= 0 && i + 1 < chain.Length) engine.Play(System.IO.Path.Combine(dir, chain[i + 1]), 3); };
            var cpu0 = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            engine.Play(System.IO.Path.Combine(dir, chain[0]), 3);
            for (int i = 0; i < 22; i++)
            {
                wait(1000);
                if (Environment.GetEnvironmentVariable("PCM_AUDIOTRACE") != null)
                    log.AppendLine("  " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s: " + engine.State + " " + System.IO.Path.GetFileName(engine.Current ?? "-") + " at " + engine.Position.ToString("0.00"));
            }
            double cpu = (System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpu0).TotalMilliseconds / clock.Elapsed.TotalMilliseconds / Environment.ProcessorCount * 100;
            log.AppendLine("chain: " + string.Join(" > ", started) + "; state " + engine.State + ", underruns " + engine.Glitches);
            log.AppendLine("CPU while playing: " + cpu.ToString("0.00") + "% of the machine (" + Environment.ProcessorCount + " threads)");
            var bars = new float[32];
            engine.Play(files[0]);
            wait(800);
            bool any = engine.Spectrum(bars);
            engine.Volume = 0;
            log.AppendLine("spectrum: " + any + ", peak bar " + Array.IndexOf(bars, Max(bars)) + " of 32 (440 Hz tone)");
            engine.Dispose();
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "audiotest.txt"), log.ToString());
        }

        static float Max(float[] v) { float m = 0; foreach (var x in v) m = Math.Max(m, x); return m; }
    }
}
