using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace PCManager
{
    // ---------------------------------------------------------------- player --
    // The queue and what comes next; the AudioEngine (made on the first Play) does the playing.
    // Lives on the UI thread: the engine's events arrive here through the app's Post. The queue
    // is kept in queue.m3u8 beside the settings, and nothing plays by itself at start.
    sealed class Player : IDisposable
    {
        public static readonly string[] Kinds = { ".mp3", ".flac", ".m4a", ".aac", ".wav", ".wma" };
        const int MaxFiles = 20000;
        // Each folder's own colour, picked from these by its name: deep enough for white text, and
        // clear of the CPU card's teal.
        static readonly Color[] Jewels = { Color.FromArgb(124, 72, 214), Color.FromArgb(204, 52, 132), Color.FromArgb(44, 98, 214),
                                           Color.FromArgb(176, 58, 96), Color.FromArgb(92, 80, 220), Color.FromArgb(196, 84, 36) };

        public class TrackInfo { public string Title, Artist; public double Seconds; }

        readonly MonitorApp app;
        AudioEngine engine;
        Tone tone;
        public readonly List<string> Queue = new List<string>();
        public int Index = -1;
        public bool Scanning;
        // The player has no volume of its own: it always plays at full level, and the widget's
        // bar sets the Windows volume. Silent is for --snapshot and tests only (plays at 0).
        public bool Silent;
        // For --snapshot only: a made-up track (or none) for the widget's header.
        bool fakeOn;
        TrackInfo fake;
        PlayState fakeState;
        int[] order;          // the shuffled order (queue indexes), or null
        int expected = -1;    // the index the engine was last told to start
        int failed;           // files in a row that wouldn't play
        int afterEnd = -1;    // the next file wouldn't open while this one played on: go to this once it ends
        double resumeAt;      // where a stopped track starts again (from last time)
        DateTime toastUntil = DateTime.MinValue;
        string toast;
        readonly System.Windows.Forms.Timer later = new System.Windows.Forms.Timer();
        readonly Dictionary<string, TrackInfo> infos = new Dictionary<string, TrackInfo>(StringComparer.OrdinalIgnoreCase);
        readonly Random random = new Random();

        public event Action Changed;

        public Player(MonitorApp app)
        {
            this.app = app;
            tone = Tone.Parse(app.Settings.PlayerTone);
            // Redraws once a message has gone.
            later.Tick += delegate { later.Stop(); Fire(); };
            LoadQueue();
        }

        Settings S { get { return app.Settings; } }

        AudioEngine E
        {
            get
            {
                if (engine != null) return engine;
                engine = new AudioEngine(app.Post) { Volume = Silent ? 0 : 1, Tone = tone.Clone() };
                engine.TrackStarted += OnStarted;
                engine.Failed += OnFailed;
                engine.Ended += OnEnded;
                engine.StateChanged += OnState;
                return engine;
            }
        }

        // ---- what the pop-out and the card show
        public PlayState State { get { return engine == null ? PlayState.Stopped : engine.State; } }
        public bool Playing { get { return State == PlayState.Playing; } }
        public string CurrentPath { get { return Index >= 0 && Index < Queue.Count ? Queue[Index] : null; } }
        public double Position { get { return engine == null || engine.State == PlayState.Stopped ? resumeAt : engine.Position; } }
        public double Duration
        {
            get
            {
                if (engine != null && engine.State != PlayState.Stopped && engine.Duration > 0) return engine.Duration;
                return Index >= 0 && Index < Queue.Count ? Info(Index).Seconds : 0;
            }
        }
        // What the widget's header shows: the current track (null when the queue is empty) and
        // whether it's playing.
        public TrackInfo NowInfo { get { if (fakeOn) return fake; return Index >= 0 && Index < Queue.Count ? Info(Index) : null; } }
        public PlayState NowState { get { return fakeOn ? fakeState : State; } }

        // For --snapshot only: the header shows this track (title null: nothing loaded) instead.
        public void FakeForSnapshot(string title, string artist, PlayState state)
        {
            fakeOn = true;
            fake = title == null ? null : new TrackInfo { Title = title, Artist = artist };
            fakeState = state;
        }
        public void EndFake() { fakeOn = false; fake = null; }
        public string Toast { get { return toast != null && DateTime.Now < toastUntil ? toast : null; } }
        public string Format { get { var p = CurrentPath; return p == null ? "" : Path.GetExtension(p).TrimStart('.').ToUpperInvariant(); } }
        public Color Accent { get { return ColorOf(CurrentPath); } }
        public Tone Tone { get { return tone; } }
        public bool Shuffle { get { return S.PlayerShuffle; } }
        public int Repeat { get { return S.PlayerRepeat; } } // 0 off, 1 all, 2 this one

        public static Color ColorOf(string path)
        {
            if (path == null) return Jewels[0];
            string dir = Path.GetDirectoryName(path) ?? "";
            uint h = 2166136261;
            foreach (char ch in dir.ToLowerInvariant()) h = (h ^ ch) * 16777619;
            return Jewels[h % (uint)Jewels.Length];
        }

        public bool Spectrum(float[] bars) { return engine != null && engine.Spectrum(bars); }

        // Title, artist and length from the file's tags, read once and only for the files shown.
        public TrackInfo Info(int i)
        {
            string path = Queue[i];
            TrackInfo t;
            if (infos.TryGetValue(path, out t)) return t;
            if (infos.Count > 200) infos.Clear();
            t = new TrackInfo();
            Tags.Read(path, out t.Title, out t.Artist, out t.Seconds);
            if (t.Title == null) t.Title = Path.GetFileNameWithoutExtension(path);
            infos[path] = t;
            return t;
        }

        // ---- the order
        int Pos(int index) { return order == null ? index : Array.IndexOf(order, index); }
        int At(int pos) { return order == null ? pos : order[pos]; }

        // auto: the track ended by itself (repeat one plays it again; a skip goes on).
        public int NextIndex(int from, bool auto)
        {
            int n = Queue.Count;
            if (n == 0) return -1;
            if (auto && Repeat == 2 && from >= 0) return from;
            int p = from < 0 ? -1 : Pos(from);
            if (p + 1 < n) return At(p + 1);
            return Repeat != 0 ? At(0) : -1;
        }

        int PrevIndex(int from)
        {
            int n = Queue.Count;
            if (n == 0) return -1;
            int p = from < 0 ? 0 : Pos(from);
            if (p > 0) return At(p - 1);
            return Repeat != 0 ? At(n - 1) : -1;
        }

        void Reorder()
        {
            if (!Shuffle || Queue.Count == 0) { order = null; return; }
            order = Enumerable.Range(0, Queue.Count).ToArray();
            for (int i = order.Length - 1; i > 0; i--) { int j = random.Next(i + 1); int t = order[i]; order[i] = order[j]; order[j] = t; }
            // The one playing stays first, so everything else is still to come.
            int at = Index >= 0 ? Array.IndexOf(order, Index) : -1;
            if (at > 0) { order[at] = order[0]; order[0] = Index; }
        }

        // Tells the engine what to carry straight on with.
        void ResetNext()
        {
            if (engine == null || engine.State == PlayState.Stopped) return;
            expected = Index;
            int n = NextIndex(Index, true);
            engine.SetNext(n >= 0 ? Queue[n] : null);
        }

        // ---- the engine's news
        void OnStarted(string path)
        {
            int i = expected >= 0 && expected < Queue.Count && string.Equals(Queue[expected], path, StringComparison.OrdinalIgnoreCase) ? expected : Queue.IndexOf(path);
            if (i >= 0) Index = i;
            failed = 0;
            expected = NextIndex(Index, true);
            engine.SetNext(expected >= 0 ? Queue[expected] : null);
            Fire();
        }

        void OnFailed(string path)
        {
            ShowToast("Couldn't play " + Path.GetFileName(path ?? ""));
            int i = path == null ? -1 : expected >= 0 && expected < Queue.Count && string.Equals(Queue[expected], path, StringComparison.OrdinalIgnoreCase) ? expected : Queue.IndexOf(path);
            // Nothing here will play: stop trying.
            if (i < 0 || ++failed >= Math.Min(Queue.Count, 20)) { failed = 0; Fire(); return; }
            int n = NextIndex(i, false);
            if (engine.State == PlayState.Playing && engine.Current != path) afterEnd = n; // the one playing finishes first
            else if (n >= 0) PlayIndex(n);
            Fire();
        }

        void OnEnded()
        {
            if (afterEnd >= 0) { int n = afterEnd; afterEnd = -1; PlayIndex(n); return; }
            resumeAt = 0;
            Fire();
        }

        void OnState()
        {
            Fire();
        }

        void ShowToast(string text) { toast = text; toastUntil = DateTime.Now.AddSeconds(4); Later(4100); }
        void Later(int ms) { later.Stop(); later.Interval = ms; later.Start(); }

        void Fire() { var h = Changed; if (h != null) h(); }

        // ---- what the buttons do
        public void PlayIndex(int i, double at = 0)
        {
            if (i < 0 || i >= Queue.Count) return;
            Index = expected = i;
            afterEnd = -1;
            resumeAt = 0;
            E.Play(Queue[i], at);
            Fire();
        }

        public void Toggle()
        {
            var s = State;
            if (s == PlayState.Playing) E.Pause();
            else if (s == PlayState.Paused) E.Resume();
            else if (Queue.Count > 0) PlayIndex(Index >= 0 && Index < Queue.Count ? Index : At(0), resumeAt);
        }

        public void Next() { int n = NextIndex(Index, false); if (n >= 0) PlayIndex(n); }

        // Back to the start of this track, or (in its first 3 seconds) the one before.
        public void Prev()
        {
            if (State != PlayState.Stopped && Position > 3) { Seek(0); return; }
            int p = PrevIndex(Index);
            if (p >= 0) PlayIndex(p);
        }

        public void Seek(double seconds)
        {
            double d = Duration;
            seconds = Math.Max(0, d > 1 ? Math.Min(seconds, d - 0.5) : seconds);
            if (State == PlayState.Stopped) { resumeAt = seconds; Fire(); }
            else E.Seek(seconds);
        }

        public void SetTone(Tone t)
        {
            tone = t;
            S.PlayerTone = t.Save();
            if (engine != null) engine.Tone = t.Clone(); // a new one, so the engine sees the change
            Fire();
        }

        public void ToggleShuffle() { S.PlayerShuffle = !S.PlayerShuffle; Reorder(); ResetNext(); Fire(); }
        public void CycleRepeat() { S.PlayerRepeat = (S.PlayerRepeat + 1) % 3; ResetNext(); Fire(); }

        public void AddFolder(IWin32Window owner)
        {
            using (var d = new FolderBrowserDialog { Description = "Choose a folder of music", ShowNewFolderButton = false })
            {
                if (d.ShowDialog(owner) != DialogResult.OK) return;
                string root = d.SelectedPath;
                Scanning = true;
                Fire();
                // Looked through on a quiet background thread; folders that can't be read are skipped.
                new Thread(() =>
                {
                    var found = new List<string>();
                    var dirs = new Stack<string>();
                    dirs.Push(root);
                    while (dirs.Count > 0 && found.Count < MaxFiles)
                    {
                        string dir = dirs.Pop();
                        try
                        {
                            var files = Directory.GetFiles(dir);
                            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                            found.AddRange(files.Where(IsMusic));
                            var subs = Directory.GetDirectories(dir);
                            Array.Sort(subs, StringComparer.OrdinalIgnoreCase);
                            for (int i = subs.Length - 1; i >= 0; i--) dirs.Push(subs[i]);
                        }
                        catch (Exception logEx) { Log.Error(logEx); }
                    }
                    app.Post(() => { Scanning = false; Add(found); });
                }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
            }
        }

        public void AddFiles(IWin32Window owner)
        {
            using (var d = new OpenFileDialog { Multiselect = true, Title = "Add music",
                       Filter = "Music|" + string.Join(";", Kinds.Select(x => "*" + x)) + "|All files|*.*" })
                if (d.ShowDialog(owner) == DialogResult.OK) Add(d.FileNames);
        }

        public static bool IsMusic(string path) { return Kinds.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase); }

        // Adds to the end of the queue; into an empty one, it starts playing.
        public void Add(IEnumerable<string> files, bool autoplay = true)
        {
            bool wasEmpty = Queue.Count == 0;
            foreach (var f in files) if (Queue.Count < MaxFiles && IsMusic(f)) Queue.Add(f);
            Reorder();
            SaveQueue();
            if (autoplay && wasEmpty && Queue.Count > 0) PlayIndex(At(0));
            else { ResetNext(); Fire(); }
        }

        public void Clear()
        {
            if (engine != null) engine.Stop();
            Queue.Clear();
            Index = expected = afterEnd = -1;
            order = null;
            resumeAt = 0;
            SaveQueue();
            Fire();
        }

        // ---- the queue file: the paths, and where it was
        static string QueueFile { get { return Path.Combine(Settings.Folder, "queue.m3u8"); } }

        void LoadQueue()
        {
            try
            {
                if (!File.Exists(QueueFile)) return;
                int index = -1;
                double at;
                foreach (var raw in File.ReadAllLines(QueueFile, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("#PCM-INDEX:")) int.TryParse(line.Substring(11), out index);
                    else if (line.StartsWith("#PCM-POS:") && double.TryParse(line.Substring(9), NumberStyles.Float, CultureInfo.InvariantCulture, out at)) resumeAt = Math.Max(0, at);
                    else if (line.Length > 0 && line[0] != '#' && Queue.Count < MaxFiles) Queue.Add(line);
                }
                Index = index >= 0 && index < Queue.Count ? index : Queue.Count > 0 ? 0 : -1;
                Reorder();
            }
            catch (IOException logEx) { Log.Error(logEx); }
            catch (UnauthorizedAccessException logEx) { Log.Error(logEx); }
        }

        public void SaveQueue()
        {
            if (Settings.ReadOnly) return;
            try
            {
                var lines = new List<string> { "#EXTM3U", "#PCM-INDEX:" + Index, "#PCM-POS:" + Position.ToString("0.#", CultureInfo.InvariantCulture) };
                lines.AddRange(Queue);
                Directory.CreateDirectory(Settings.Folder);
                File.WriteAllLines(QueueFile, lines, new UTF8Encoding(false));
            }
            catch (IOException logEx) { Log.Error(logEx); }
            catch (UnauthorizedAccessException logEx) { Log.Error(logEx); }
        }

        public void Dispose()
        {
            SaveQueue();
            later.Dispose();
            if (engine != null) engine.Dispose();
        }
    }

    // --------------------------------------------------------- player drawer --
    // The pop-out: Playing (the track, the transport and what's up next), Library (the
    // queue) and Sound (equalizer, bass, treble, preamp, balance). It has no volume: the widget's
    // bar sets the Windows volume. The still parts are drawn once into a cache; while playing, only
    // the seek bar and the time are drawn again, 25 times a second, and only while it's open on Playing.
    class PlayerDrawer : Drawer
    {
        const float W = 320, Pad = 14, VT = 44, RowH = 24;
        const int Rows = 9;
        static readonly string[] TabNames = { "Playing", "Library", "Sound" };
        static readonly string[] PresetNames = { "Flat", "Bass", "Vocal", "Bright", "Loud" };
        static readonly float[][] Presets =
        {   // bass, treble, then the five bands
            new float[] { 0, 0, 0, 0, 0, 0, 0 }, new float[] { 6, 0, 4, 2, 0, 0, 0 }, new float[] { -2, 1, -2, 0, 3, 3, 1 },
            new float[] { 0, 5, 0, 0, 0, 2, 4 }, new float[] { 5, 4, 3, 0, -1, 1, 3 },
        };

        // Parts.
        const int PlayPart = 1, PrevPart = 2, NextPart = 3, SeekPart = 4, ShufflePart = 5, RepeatPart = 6, FolderPart = 7, FilesPart = 8, ClearPart = 9,
            UpNextPart = 10, EqPart = 14, PresetPart = 20, BassPart = 30, TreblePart = 31, PreampPart = 32, BalancePart = 33,
            BandPart = 40, TabPart = 100, RowPart = 1000;

        readonly Player player;
        int tab, scroll, drag = -1;
        float seekTo = -1;
        Bitmap cache;
        bool dirty = true;

        public PlayerDrawer(MonitorApp app, Player player) : base(app) { this.player = player; }

        static float ViewH(int t) { return t == 0 ? 138 : t == 1 ? 36 + Rows * RowH : 270; }
        float H { get { return VT + ViewH(tab) + 12; } }
        protected override SizeF BaseSize { get { return new SizeF(W, H); } }
        protected override bool Animated { get { return IsOpen && tab == 0 && player.Playing; } }

        public void ShowTab(int t)
        {
            if (t == tab) return;
            tab = t;
            if (tab == 1) ScrollToCurrent();
            dirty = true;
            Follow(true);
            StartLive();
        }

        // What it shows changed (the player's news): drawn again, and moving again if playing.
        public void Changed() { Render(); StartLive(); }

        public override void Render() { dirty = true; base.Render(); }
        protected override void Opened() { dirty = true; if (tab == 1) ScrollToCurrent(); }

        void ScrollToCurrent()
        {
            int i = player.Index;
            if (i >= 0 && (i < scroll || i >= scroll + Rows)) scroll = i - Rows / 2;
            scroll = Math.Max(0, Math.Min(scroll, player.Queue.Count - Rows));
        }

        // For --snapshot.
        public Bitmap Snap(int t, float k) { tab = t; dirty = true; return DrawForSnapshot(k); }

        // ---- layout (units)
        static RectangleF TabRect(int i) { return new RectangleF(Pad + i * 76, 10, 72, 24); }
        static RectangleF PlayRect { get { return new RectangleF(Pad, VT + 28, 32, 32); } }
        static RectangleF PrevRect { get { return new RectangleF(Pad + 38, VT + 32, 24, 24); } }
        static RectangleF NextRect { get { return new RectangleF(Pad + 64, VT + 32, 24, 24); } }
        static RectangleF SeekRect { get { return new RectangleF(Pad + 98, VT + 38, W - 2 * Pad - 98 - 80, 12); } }
        static RectangleF ShuffleRect { get { return new RectangleF(W - Pad - 50, VT + 75, 22, 22); } }
        static RectangleF RepeatRect { get { return new RectangleF(W - Pad - 22, VT + 75, 22, 22); } }
        static RectangleF PillRect(int i) { float w = (W - 2 * Pad - 8) / 2; return new RectangleF(Pad + i * (w + 8), VT + 102, w, 34); }
        static RectangleF EmptyButton(int i) { return new RectangleF(46 + i * 118, VT + 70, 110, 28); }
        static RectangleF LibButton(int i) { return i == 0 ? new RectangleF(Pad, VT, 100, 26) : i == 1 ? new RectangleF(Pad + 106, VT, 90, 26) : new RectangleF(W - Pad - 66, VT, 66, 26); }
        static RectangleF RowRect(int i) { return new RectangleF(Pad, VT + 36 + i * RowH, W - 2 * Pad, RowH); }
        static RectangleF EqRect { get { return new RectangleF(Pad, VT + 2, 36, 20); } }
        static RectangleF PresetRect(int i) { float w = (W - 2 * Pad - 4 * 6) / 5; return new RectangleF(Pad + i * (w + 6), VT + 30, w, 24); }
        static float SoundRowY(int part) { return VT + (part == BassPart ? 64 : part == TreblePart ? 90 : part == PreampPart ? 220 : 246); }
        static RectangleF SoundSlider(int part) { return new RectangleF(Pad + 62, SoundRowY(part) + 5, W - 2 * Pad - 62 - 58, 12); }
        static RectangleF BandsBox { get { return new RectangleF(Pad, VT + 120, W - 2 * Pad, 92); } }
        static RectangleF Rail(int i) { var b = BandsBox; float cx = b.X + (i + 0.5f) * b.Width / 5; return new RectangleF(cx - 10, b.Y + 10, 20, 58); }

        bool Empty { get { return player.Queue.Count == 0; } }

        protected override int PartAt(PointF u)
        {
            for (int i = 0; i < 3; i++) if (TabRect(i).Contains(u)) return TabPart + i;
            if (tab == 0)
            {
                if (Empty) { for (int i = 0; i < 2; i++) if (EmptyButton(i).Contains(u)) return FolderPart + i; return -1; }
                if (Inflate(PlayRect, 2).Contains(u)) return PlayPart;
                if (Inflate(PrevRect, 2).Contains(u)) return PrevPart;
                if (Inflate(NextRect, 2).Contains(u)) return NextPart;
                if (Inflate(SeekRect, 5).Contains(u)) return SeekPart;
                if (Inflate(ShuffleRect, 2).Contains(u)) return ShufflePart;
                if (Inflate(RepeatRect, 2).Contains(u)) return RepeatPart;
                for (int i = 0; i < 2; i++) if (PillRect(i).Contains(u) && UpNext(i) >= 0) return UpNextPart + i;
            }
            else if (tab == 1)
            {
                for (int i = 0; i < 3; i++) if (LibButton(i).Contains(u)) return FolderPart + i;
                for (int i = 0; i < Rows; i++) if (RowRect(i).Contains(u) && scroll + i < player.Queue.Count) return RowPart + scroll + i;
            }
            else
            {
                if (Inflate(EqRect, 2).Contains(u) || new RectangleF(EqRect.Right, EqRect.Y, 80, EqRect.Height).Contains(u)) return EqPart;
                for (int i = 0; i < 5; i++) if (PresetRect(i).Contains(u)) return PresetPart + i;
                foreach (int p in new[] { BassPart, TreblePart, PreampPart, BalancePart }) if (Inflate(SoundSlider(p), 5).Contains(u)) return p;
                for (int i = 0; i < 5; i++) if (Inflate(Rail(i), 4).Contains(u)) return BandPart + i;
            }
            return -1;
        }

        static RectangleF Inflate(RectangleF r, float by) { return RectangleF.Inflate(r, by, by); }

        // The two after this one (in the order they'll play).
        int UpNext(int i)
        {
            int n = player.NextIndex(player.Index, true);
            if (i == 1 && n >= 0) n = player.NextIndex(n, true);
            return n == player.Index && player.Repeat != 2 ? -1 : n;
        }

        protected override void ClickPart(int part, PointF u)
        {
            if (part >= RowPart) { player.PlayIndex(part - RowPart); return; }
            if (part >= TabPart) { ShowTab(part - TabPart); return; }
            if (part >= BandPart && part < BandPart + 5 || part >= BassPart && part <= BalancePart || part == SeekPart) return; // sliders: done as they move
            if (part >= PresetPart && part < PresetPart + 5)
            {
                var t = player.Tone.Clone();
                var p = Presets[part - PresetPart];
                t.Bass = p[0];
                t.Treble = p[1];
                for (int i = 0; i < 5; i++) t.Bands[i] = p[2 + i];
                t.EqOn = true;
                player.SetTone(t);
                return;
            }
            switch (part)
            {
                case PlayPart: player.Toggle(); break;
                case PrevPart: player.Prev(); break;
                case NextPart: player.Next(); break;
                case ShufflePart: player.ToggleShuffle(); break;
                case RepeatPart: player.CycleRepeat(); break;
                case FolderPart: player.AddFolder(this); break;
                case FilesPart: player.AddFiles(this); break;
                case ClearPart: player.Clear(); scroll = 0; break;
                case UpNextPart: case UpNextPart + 1: player.PlayIndex(UpNext(part - UpNextPart)); break;
                case EqPart: { var t = player.Tone.Clone(); t.EqOn = !t.EqOn; player.SetTone(t); break; }
            }
        }

        // ---- dragging the sliders
        bool IsSlider(int part) { return part == SeekPart || part >= BassPart && part <= BalancePart || part >= BandPart && part < BandPart + 5; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            var u = U(e.Location);
            int part = PartAt(u);
            if (!IsSlider(part) || part == SeekPart && player.Duration <= 0) return;
            drag = part;
            Capture = true;
            Slide(part, u);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (drag >= 0) { Slide(drag, U(e.Location)); return; }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (drag >= 0 && e.Button == MouseButtons.Left)
            {
                int d = drag;
                drag = -1;
                Capture = false;
                if (d == SeekPart && seekTo >= 0) { player.Seek(seekTo * player.Duration); seekTo = -1; }
                Render();
                return;
            }
            base.OnMouseUp(e);
        }

        static float Snap(float v, float step) { return (float)Math.Round(v / step) * step; }

        void Slide(int part, PointF u)
        {
            if (part >= BandPart && part < BandPart + 5)
            {
                var r = Rail(part - BandPart);
                var t = player.Tone.Clone();
                t.Bands[part - BandPart] = Snap(Math.Max(-12, Math.Min(12, 12 - (u.Y - r.Y) / r.Height * 24)), 0.5f);
                player.SetTone(t);
                return;
            }
            var rect = part == SeekPart ? SeekRect : SoundSlider(part);
            float f = Math.Max(0, Math.Min(1, (u.X - rect.X) / rect.Width));
            if (part == SeekPart) { seekTo = f; Render(); return; } // seeks when let go
            var tone = player.Tone.Clone();
            if (part == BalancePart) { float b = Snap(f * 2 - 1, 0.05f); tone.Balance = Math.Abs(b) < 0.06f ? 0 : b; }
            else
            {
                float db = Snap(f * 24 - 12, 0.5f);
                if (part == BassPart) tone.Bass = db; else if (part == TreblePart) tone.Treble = db; else tone.Preamp = db;
            }
            player.SetTone(tone);
        }

        // The wheel: scrolls the library, or seeks 5 s on the seek bar.
        protected override void Wheel(int notches, PointF u)
        {
            if (tab == 1 && u.Y >= VT + 36 && u.Y < VT + ViewH(1))
            {
                scroll = Math.Max(0, Math.Min(scroll - notches * 3, player.Queue.Count - Rows));
                Render();
            }
            else if (tab == 0 && Inflate(SeekRect, 5).Contains(u) && player.Duration > 0) player.Seek(player.Position + notches * 5);
        }

        // ---- drawing
        protected override void Draw(Graphics g, float k)
        {
            var px = new Size((int)Math.Ceiling(W * k), (int)Math.Ceiling(H * k));
            if (cache == null || cache.Size != px)
            {
                if (cache != null) cache.Dispose();
                cache = new Bitmap(px.Width, px.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                dirty = true;
            }
            if (dirty)
            {
                using (var cg = Graphics.FromImage(cache))
                {
                    cg.Clear(Color.Transparent);
                    Gfx.Prepare(cg);
                    DrawStill(cg, k);
                }
                dirty = false;
            }
            g.DrawImageUnscaled(cache, 0, 0);
            if (tab == 0 && !Empty) DrawLive(g, k);
        }

        Color Accent { get { return player.Accent; } }

        void DrawStill(Graphics g, float k)
        {
            var f = fonts;
            var c = Accent;
            Gfx.GlassPanel(g, new RectangleF(0.5f * k, 0.5f * k, W * k - k, H * k - k), 18 * k, k, c, MainWidget.EdgeB, MainWidget.EdgeC);
            DrawClose(g, k);
            for (int i = 0; i < 3; i++)
            {
                var r = S(TabRect(i), k);
                bool on = tab == i, hot = hotPart == TabPart + i;
                if (on) Gfx.FillRounded(g, r, r.Height / 2, c);
                else if (hot) Gfx.FillRounded(g, r, r.Height / 2, Gfx.A(28, c));
                Gfx.Text(g, TabNames[i], f.SmallBold, on ? Color.White : hot ? c : Gfx.InkSoft, r.X + r.Width / 2, r.Y + (r.Height - f.SmallBold.GetHeight(g)) / 2, StringAlignment.Center);
            }
            if (tab == 0) DrawPlaying(g, k);
            else if (tab == 1) DrawLibrary(g, k);
            else DrawSound(g, k);
        }

        void DrawPlaying(Graphics g, float k)
        {
            var f = fonts;
            var c = Accent;
            if (Empty)
            {
                Gfx.Text(g, "Nothing to play yet", f.Title, Gfx.Ink, W / 2 * k, (VT + 12) * k, StringAlignment.Center);
                Gfx.Text(g, "Pick a folder of music, or some files.", f.Small, Gfx.InkSoft, W / 2 * k, (VT + 38) * k, StringAlignment.Center);
                Button(g, k, EmptyButton(0), "", "Open folder", c, hotPart == FolderPart, true);
                Button(g, k, EmptyButton(1), "", "Add files", c, hotPart == FilesPart, false);
                if (player.Scanning) Gfx.Text(g, "Looking for music…", f.Small, Gfx.InkSoft, W / 2 * k, (VT + 108) * k, StringAlignment.Center);
                return;
            }
            var info = player.Index >= 0 ? player.Info(player.Index) : null;
            // Title · artist on one line, and the format.
            string fmt = player.Format;
            float chipW = fmt.Length > 0 ? Gfx.Measure(g, fmt, f.Tiny) / k + 12 : 0;
            if (chipW > 0)
            {
                var chip = S(new RectangleF(W - Pad - chipW, VT + 1, chipW, 18), k);
                Gfx.FillRounded(g, chip, chip.Height / 2, Gfx.A(30, c));
                Gfx.Text(g, fmt, f.Tiny, c, chip.X + chip.Width / 2, chip.Y + (chip.Height - f.Tiny.GetHeight(g)) / 2, StringAlignment.Center);
            }
            float room = (W - 2 * Pad - chipW - 8) * k;
            string toast = player.Toast;
            if (toast != null)
            {
                // A message (a file that wouldn't play) takes the title's line for a moment.
                float w = Math.Min(Gfx.Measure(g, toast, f.SmallBold) + 24 * k, room);
                var t = new RectangleF(Pad * k, (VT - 2) * k, w, 22 * k);
                Gfx.FillRounded(g, t, t.Height / 2, Color.FromArgb(206, 58, 64));
                Gfx.TextFit(g, toast, f.SmallBold, Color.White, t.X + 12 * k, t.Y + (t.Height - f.SmallBold.GetHeight(g)) / 2, t.Width - 24 * k);
            }
            else
            {
                string title = info != null ? info.Title : "";
                float tw = Math.Min(Gfx.Measure(g, title, f.Bold), room);
                Gfx.TextFit(g, title, f.Bold, Gfx.Ink, Pad * k, VT * k, room);
                if (info != null && info.Artist != null && room - tw > 30 * k)
                    Gfx.TextFit(g, "·  " + info.Artist, f.Small, Gfx.InkSoft, Pad * k + tw + 6 * k, (VT + 1.5f) * k, room - tw - 6 * k);
            }

            // Transport.
            var pr = S(PlayRect, k);
            bool hot = hotPart == PlayPart;
            using (var b = new SolidBrush(hot ? Gfx.Lighten(c, 0.12f) : c)) g.FillEllipse(b, pr);
            Gfx.Icon(g, player.Playing ? "" : "", pr, Color.White, 13 * k);
            RoundIcon(g, k, PrevRect, "", hotPart == PrevPart, false, c);
            RoundIcon(g, k, NextRect, "", hotPart == NextPart, false, c);

            // Up next.
            using (var pen = new Pen(Gfx.Hairline, 1f * k)) g.DrawLine(pen, Pad * k, (VT + 70) * k, (W - Pad) * k, (VT + 70) * k);
            Gfx.Text(g, "UP NEXT", f.Tiny, Gfx.InkSoft, Pad * k, (VT + 79) * k);
            RoundIcon(g, k, ShuffleRect, "", hotPart == ShufflePart, player.Shuffle, c);
            RoundIcon(g, k, RepeatRect, player.Repeat == 2 ? "" : "", hotPart == RepeatPart, player.Repeat != 0, c);
            for (int i = 0; i < 2; i++)
            {
                int n = UpNext(i);
                var r = S(PillRect(i), k);
                if (n < 0)
                {
                    if (i == 0) Gfx.Text(g, "Nothing after this one", f.Small, Gfx.InkSoft, r.X + 4 * k, r.Y + 8 * k);
                    break;
                }
                var col = Player.ColorOf(player.Queue[n]);
                bool ph = hotPart == UpNextPart + i;
                using (var p = Gfx.Rounded(r, r.Height / 2))
                {
                    using (var b = new SolidBrush(Gfx.A(ph ? 110 : 72, Gfx.Mix(col, Color.Black, 0.3f)))) g.FillPath(b, p);
                    using (var pen = new Pen(Gfx.A(ph ? 220 : 140, col), 1f * k)) g.DrawPath(pen, p);
                }
                var ni = player.Info(n);
                string sub = (ni.Artist ?? "") + (ni.Seconds > 0 ? (ni.Artist != null ? "  ·  " : "") + Time(ni.Seconds) : "");
                Gfx.TextFit(g, ni.Title, f.SmallBold, Gfx.Mix(col, Color.White, 0.75f), r.X + 12 * k, r.Y + 2.5f * k, r.Width - 24 * k);
                Gfx.TextFit(g, sub, f.Tiny, Gfx.Mix(col, Gfx.InkSoft, 0.6f), r.X + 12 * k, r.Y + 18 * k, r.Width - 24 * k);
            }
        }

        // The moving parts: the seek bar and the time.
        void DrawLive(Graphics g, float k)
        {
            var f = fonts;
            var c = Accent;
            double d = player.Duration, pos = seekTo >= 0 ? seekTo * d : player.Position;
            float share = d > 0 ? (float)Math.Max(0, Math.Min(1, pos / d)) : 0;
            Slider(g, k, SeekRect, share, false, c, false, hotPart == SeekPart || drag == SeekPart);
            string time = Time(pos) + (d > 0 ? " / " + Time(d) : "");
            Gfx.Text(g, time, f.Tiny, Gfx.InkSoft, (W - Pad) * k, (VT + 36) * k, StringAlignment.Far);
        }

        void DrawLibrary(Graphics g, float k)
        {
            var f = fonts;
            var c = Accent;
            Button(g, k, LibButton(0), "", "Open folder", c, hotPart == FolderPart, true);
            Button(g, k, LibButton(1), "", "Add files", c, hotPart == FilesPart, false);
            Button(g, k, LibButton(2), "", "Clear", c, hotPart == ClearPart, false);
            var q = player.Queue;
            if (q.Count == 0)
            {
                Gfx.Text(g, player.Scanning ? "Looking for music…" : "No music yet", f.Small, Gfx.InkSoft, W / 2 * k, (VT + 90) * k, StringAlignment.Center);
                return;
            }
            scroll = Math.Max(0, Math.Min(scroll, q.Count - Rows));
            for (int i = 0; i < Rows && scroll + i < q.Count; i++)
            {
                int n = scroll + i;
                var r = S(RowRect(i), k);
                bool now = n == player.Index, hot = hotPart == RowPart + n;
                if (now || hot) Gfx.FillRounded(g, r, 8 * k, Gfx.A(now ? 26 : 14, c));
                var font = now ? f.SmallBold : f.Small;
                float y = r.Y + (r.Height - font.GetHeight(g)) / 2;
                if (now) Gfx.Icon(g, player.Playing ? "" : "", new RectangleF(r.X + 4 * k, r.Y, 18 * k, r.Height), c, 10 * k);
                else Gfx.Text(g, (n + 1).ToString(CultureInfo.CurrentCulture), f.Tiny, Gfx.InkSoft, r.X + 13 * k, r.Y + (r.Height - f.Tiny.GetHeight(g)) / 2, StringAlignment.Center);
                Gfx.TextFit(g, Path.GetFileNameWithoutExtension(q[n]), font, now ? c : Gfx.Ink, r.X + 26 * k, y, r.Width - 34 * k);
            }
            // A thin scroll bar when there's more than fits.
            if (q.Count > Rows)
            {
                float top = (VT + 36) * k, h = Rows * RowH * k, th = Math.Max(16 * k, h * Rows / q.Count), ty = top + (h - th) * scroll / Math.Max(1, q.Count - Rows);
                Gfx.FillRounded(g, new RectangleF((W - Pad + 4) * k, ty, 3 * k, th), 1.5f * k, Gfx.A(70, Gfx.InkSoft));
            }
        }

        void DrawSound(Graphics g, float k)
        {
            var f = fonts;
            var c = Accent;
            var t = player.Tone;
            // The switch.
            var sw = S(EqRect, k);
            Gfx.FillRounded(g, sw, sw.Height / 2, t.EqOn ? c : Gfx.Hairline);
            float kd = sw.Height - 4 * k;
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, t.EqOn ? sw.Right - 2 * k - kd : sw.X + 2 * k, sw.Y + 2 * k, kd, kd);
            Gfx.Text(g, "Equalizer", f.Bold, Gfx.Ink, (EqRect.Right + 8) * k, (VT + 1) * k);
            Gfx.Text(g, t.EqOn ? "On" : "Off", f.Small, Gfx.InkSoft, (W - Pad) * k, (VT + 3) * k, StringAlignment.Far);

            for (int i = 0; i < 5; i++)
            {
                var p = Presets[i];
                bool on = t.EqOn && t.Bass == p[0] && t.Treble == p[1] && Enumerable.Range(0, 5).All(j => t.Bands[j] == p[2 + j]);
                bool hot = hotPart == PresetPart + i;
                var r = S(PresetRect(i), k);
                if (on) Gfx.FillRounded(g, r, r.Height / 2, c);
                else Gfx.PaperCard(g, r, r.Height / 2, k, c, hot);
                Gfx.Text(g, PresetNames[i], f.Tiny, on ? Color.White : hot ? c : Gfx.Ink, r.X + r.Width / 2, r.Y + (r.Height - f.Tiny.GetHeight(g)) / 2, StringAlignment.Center);
            }

            bool dim = !t.EqOn;
            SoundRow(g, k, BassPart, "Bass", (t.Bass + 12) / 24, true, Db(t.Bass), dim);
            SoundRow(g, k, TreblePart, "Treble", (t.Treble + 12) / 24, true, Db(t.Treble), dim);

            // The five bands, as upright rails (+12 dB at the top).
            var box = S(BandsBox, k);
            Gfx.PaperCard(g, box, 12 * k, k, c, false);
            for (int i = 0; i < 5; i++)
            {
                var r = Rail(i);
                var rail = S(new RectangleF(r.X + r.Width / 2 - 2, r.Y, 4, r.Height), k);
                Gfx.FillRounded(g, rail, 2 * k, Gfx.Hairline);
                float mid = rail.Y + rail.Height / 2, y = rail.Y + rail.Height * (12 - t.Bands[i]) / 24;
                var fill = RectangleF.FromLTRB(rail.X, Math.Min(mid, y), rail.Right, Math.Max(mid, y));
                if (fill.Height > 0.5f) Gfx.FillRounded(g, fill, 2 * k, dim ? Gfx.A(110, c) : c);
                Knob(g, k, rail.X + rail.Width / 2, y, c, hotPart == BandPart + i || drag == BandPart + i);
                float fq = Tone.Freqs[i];
                string label = fq >= 1000 ? (fq / 1000).ToString("0.#", CultureInfo.InvariantCulture) + "k" : fq.ToString(CultureInfo.InvariantCulture);
                Gfx.Text(g, label, f.Tiny, Gfx.InkSoft, rail.X + rail.Width / 2, (r.Bottom + 6) * k, StringAlignment.Center);
            }

            SoundRow(g, k, PreampPart, "Preamp", (t.Preamp + 12) / 24, true, Db(t.Preamp), dim);
            string bal = Math.Abs(t.Balance) < 0.01f ? "Centre" : (t.Balance < 0 ? "L " : "R ") + Math.Round(Math.Abs(t.Balance) * 100) + "%";
            SoundRow(g, k, BalancePart, "Balance", (t.Balance + 1) / 2, true, bal, false);
        }

        static string Db(float v) { return (v > 0 ? "+" : "") + v.ToString("0.#", CultureInfo.CurrentCulture) + " dB"; }

        void SoundRow(Graphics g, float k, int part, string label, float share, bool bipolar, string value, bool dim)
        {
            var f = fonts;
            float y = SoundRowY(part);
            Gfx.Text(g, label, f.Small, dim ? Gfx.A(140, Gfx.InkSoft) : Gfx.Ink, Pad * k, (y + 3) * k);
            Slider(g, k, SoundSlider(part), share, bipolar, Accent, dim, hotPart == part || drag == part);
            Gfx.Text(g, value, f.Tiny, Gfx.InkSoft, (W - Pad) * k, (y + 4) * k, StringAlignment.Far);
        }

        // A thin track, filled in the accent (from the middle when it goes both ways), with a white knob.
        void Slider(Graphics g, float k, RectangleF u, float share, bool bipolar, Color c, bool dim, bool hot)
        {
            share = Math.Max(0, Math.Min(1, share));
            var r = S(new RectangleF(u.X, u.Y + u.Height / 2 - 2, u.Width, 4), k);
            Gfx.FillRounded(g, r, 2 * k, Gfx.Hairline);
            float x = r.X + r.Width * share, from = bipolar ? r.X + r.Width / 2 : r.X;
            var fill = RectangleF.FromLTRB(Math.Min(from, x), r.Y, Math.Max(from, x), r.Bottom);
            if (fill.Width > 0.5f) Gfx.FillRounded(g, fill, 2 * k, dim ? Gfx.A(110, c) : c);
            Knob(g, k, x, r.Y + r.Height / 2, c, hot);
        }

        static void Knob(Graphics g, float k, float x, float y, Color c, bool hot)
        {
            float rad = (hot ? 7 : 6) * k;
            using (var b = new SolidBrush(Color.FromArgb(40, 20, 30, 60))) g.FillEllipse(b, x - rad, y - rad + 1 * k, 2 * rad, 2 * rad);
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, x - rad, y - rad, 2 * rad, 2 * rad);
            using (var pen = new Pen(c, 1.6f * k)) g.DrawEllipse(pen, x - rad, y - rad, 2 * rad, 2 * rad);
        }

        void RoundIcon(Graphics g, float k, RectangleF u, string glyph, bool hot, bool on, Color c)
        {
            var r = S(u, k);
            if (on || hot) using (var b = new SolidBrush(Gfx.A(on ? 34 : 20, c))) g.FillEllipse(b, r);
            Gfx.Icon(g, glyph, r, on || hot ? c : Gfx.InkSoft, 11 * k);
        }

        void Button(Graphics g, float k, RectangleF u, string glyph, string text, Color c, bool hot, bool main)
        {
            var r = S(u, k);
            if (main) Gfx.FillRounded(g, r, r.Height / 2, hot ? Gfx.Lighten(c, 0.12f) : c);
            else Gfx.PaperCard(g, r, r.Height / 2, k, c, hot);
            var ink = main ? Color.White : hot ? c : Gfx.Ink;
            float tw = Gfx.Measure(g, text, fonts.SmallBold), x = r.X + (r.Width - tw - 18 * k) / 2;
            Gfx.Icon(g, glyph, new RectangleF(x, r.Y, 12 * k, r.Height), ink, 11 * k);
            Gfx.Text(g, text, fonts.SmallBold, ink, x + 18 * k, r.Y + (r.Height - fonts.SmallBold.GetHeight(g)) / 2);
        }

        static string Time(double s)
        {
            if (double.IsNaN(s) || s < 0) s = 0;
            var t = TimeSpan.FromSeconds(Math.Floor(s));
            return t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00") : t.Minutes + ":" + t.Seconds.ToString("00");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && cache != null) cache.Dispose();
            base.Dispose(disposing);
        }
    }
}
