// PC Manager - Speakers: Speaker Cast's options, on top of the Caster.
//  - Mute PC speakers while casting (Settings.CastMutePc): once the Google speaker really plays, the
//    PC output is muted; volume changes made on the PC meanwhile (keys, the Windows slider, the widget)
//    move the speaker's volume instead, and the PC is muted again. Only outputs with a hardware mute
//    are touched: there the loopback capture keeps getting the sound (verified in Speaker Cast on a
//    Jabra SPEAK 510); on others muting would silence the cast too, so they're left alone.
//  - Stop after N minutes of silence (CastStopSilent / CastSilenceMin): frees the speaker for alarms
//    and voice answers.
//  - Fullscreen video plays on the PC (CastVideoOnPc): video and games need sound in sync with the
//    picture, which the speaker's delay can't give; while a fullscreen app is in front the speaker is
//    muted and the PC speakers play.
// What was muted is remembered in Settings, so the sound comes back even after a crash.

using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace PCManager
{
    sealed class CastHelper : IDisposable
    {
        readonly MonitorApp app;
        readonly Timer timer = new Timer { Interval = 250 };
        string mutedId;        // the PC output we muted
        string cantMuteId;     // an output without a hardware mute (this cast)
        float guardLevel = -1; // its volume when we last looked, to notice changes made on the PC
        bool videoMode;        // a fullscreen app is in front: speaker muted, sound on the PC
        DateTime lastSound = DateTime.Now;
        int ticks;

        public CastHelper(MonitorApp app)
        {
            this.app = app;
            var s = app.Settings;
            if (s.CastMutedDevice.Length > 0) // the last run ended without giving the sound back
            {
                PcOutput.SetMute(s.CastMutedDevice, false);
                s.CastMutedDevice = "";
                s.Save();
            }
            timer.Tick += delegate { Tick(); };
            timer.Start();
        }

        /// The PC's own speakers are muted by us right now.
        public bool PcMuted { get { return mutedId != null; } }
        /// This PC's output can't be muted safely (no hardware mute), so it keeps playing too.
        public bool CantMutePc { get { return cantMuteId != null && cantMuteId == app.Caster.CaptureDeviceId; } }
        /// A fullscreen app is in front: the speaker is muted and the sound plays on the PC.
        public bool VideoOnPc { get { return videoMode; } }

        void Tick()
        {
            var c = app.Caster;
            var s = app.Settings;
            if (!c.Active)
            {
                cantMuteId = null;
                if (videoMode) { videoMode = false; Changed(); }
            }
            else if (c.State == CastState.Casting && c.Target != null && !videoMode && s.CastMutedSpeaker == c.Target.Id)
            {
                // A speaker we muted for fullscreen video last time: give it its sound back.
                c.SetSpeakerMuted(false);
                s.CastMutedSpeaker = "";
                s.Save();
            }
            if (++ticks % 4 == 0) CheckSilence(c, s);
            CheckFullscreen(c, s);
            SyncPcSpeakers(c, s);
            Guard(c);
        }

        void Changed() { app.CastOptionsChanged(); }

        void CheckSilence(Caster c, Settings s)
        {
            if (c.TakePeak() > 0.003f || c.State != CastState.Casting) lastSound = DateTime.Now;
            if (!s.CastStopSilent || !c.Active) return;
            if (DateTime.Now - lastSound < TimeSpan.FromMinutes(s.CastSilenceMin)) return;
            CastLog.Write("nothing played for " + s.CastSilenceMin + " min: stopping");
            app.StopCasting();
            app.Inform("Speakers", "Stopped casting after " + s.CastSilenceMin + " min of silence.");
            lastSound = DateTime.Now;
        }

        void CheckFullscreen(Caster c, Settings s)
        {
            bool want = s.CastVideoOnPc && c.SpeakerPlaying && FullscreenApp.InFront();
            if (want == videoMode) return;
            videoMode = want;
            CastLog.Write(want ? "fullscreen app: sound to the PC, speaker muted" : "left fullscreen: sound back to the speaker");
            c.SetSpeakerMuted(want);
            s.CastMutedSpeaker = want && c.Target != null ? c.Target.Id : "";
            s.Save();
            Changed();
        }

        // PC speakers go quiet once the Google speaker is really playing, and come back as soon as it
        // isn't (stopped, reconnecting, fullscreen video, the option turned off, app closing).
        void SyncPcSpeakers(Caster c, Settings s)
        {
            bool keep = s.CastMutePc && !videoMode && c.State == CastState.Casting;
            string id = keep ? c.CaptureDeviceId : null;
            if (mutedId != null && mutedId != id) GiveSoundBack();
            if (!keep || id == null || !c.SpeakerPlaying || mutedId == id || id == cantMuteId) return;
            if (PcOutput.CanMute(id) && PcOutput.SetMute(id, true))
            {
                CastLog.Write("muted PC output");
                mutedId = s.CastMutedDevice = id;
                s.Save();
                float lvl; bool m;
                guardLevel = PcOutput.Read(id, out lvl, out m) ? lvl : -1;
            }
            else
            {
                CastLog.Write("PC output has no hardware mute: left playing");
                cantMuteId = id;
            }
            Changed();
        }

        // While the PC is muted for casting: a volume change made on the PC moves the speaker instead.
        void Guard(Caster c)
        {
            if (mutedId == null) return;
            float lvl; bool muted;
            if (!PcOutput.Read(mutedId, out lvl, out muted)) return;
            if (guardLevel >= 0 && Math.Abs(lvl - guardLevel) > 0.001f)
            {
                double from = c.Volume >= 0 ? c.Volume : 0.5;
                double to = Math.Max(0, Math.Min(1, from + (lvl - guardLevel)));
                CastLog.Write("PC volume nudged: speaker " + from.ToString("0.00") + " -> " + to.ToString("0.00"));
                app.SetSpeakerVolume(to);
            }
            guardLevel = lvl;
            if (!muted) PcOutput.SetMute(mutedId, true); // volume keys and sliders unmute: keep it quiet
        }

        void GiveSoundBack()
        {
            if (mutedId == null) return;
            CastLog.Write("unmuted PC output");
            PcOutput.SetMute(mutedId, false);
            mutedId = null;
            guardLevel = -1;
            app.Settings.CastMutedDevice = "";
            app.Settings.Save();
            Changed();
        }

        public void Dispose()
        {
            timer.Stop();
            timer.Dispose();
            GiveSoundBack();
            if (videoMode) app.Caster.SetSpeakerMuted(false);
        }
    }

    /// Is a fullscreen app (a video in fullscreen, a game) in front? Maximized windows don't count.
    static class FullscreenApp
    {
        public static bool InFront()
        {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero || IsZoomed(h) || IsIconic(h)) return false;
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return false;
            var cls = new StringBuilder(64);
            GetClassName(h, cls, cls.Capacity);
            string c = cls.ToString();
            if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd") return false; // the desktop
            RECT r;
            if (!GetWindowRect(h, out r)) return false;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetMonitorInfo(MonitorFromWindow(h, 2), ref mi)) return false;
            var m = mi.rcMonitor;
            return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    }

    /// A PC output's volume and mute, by its endpoint id (hand-written Core Audio COM, as the rest of the app).
    static class PcOutput
    {
        const int HardwareMute = 0x2; // ENDPOINT_HARDWARE_SUPPORT_MUTE

        public static bool CanMute(string id)
        {
            bool ok = false;
            With(id, v => { uint hw; if (v.QueryHardwareSupport(out hw) >= 0) ok = (hw & HardwareMute) != 0; });
            return ok;
        }

        public static bool SetMute(string id, bool mute)
        {
            bool ok = false;
            With(id, v => { Guid ctx = Guid.Empty; ok = v.SetMute(mute, ref ctx) >= 0; });
            return ok;
        }

        public static bool Read(string id, out float level, out bool muted)
        {
            float l = 0; bool m = false, ok = false;
            With(id, v => { ok = v.GetMasterVolumeLevelScalar(out l) >= 0 && v.GetMute(out m) >= 0; });
            level = l; muted = m;
            return ok;
        }

        static void With(string id, Action<IEndpointVolume> act)
        {
            if (string.IsNullOrEmpty(id)) return;
            IDeviceEnumerator en = null;
            IDevice dev = null;
            object o = null;
            try
            {
                en = (IDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorClsid));
                if (en.GetDevice(id, out dev) < 0 || dev == null) return;
                Guid iid = typeof(IEndpointVolume).GUID;
                if (dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out o) < 0 || o == null) return;
                act((IEndpointVolume)o);
            }
            catch (Exception logEx) { Log.Error(logEx); }
            finally
            {
                if (o != null) Marshal.ReleaseComObject(o);
                if (dev != null) Marshal.ReleaseComObject(dev);
                if (en != null) Marshal.ReleaseComObject(en);
            }
        }

        // Created by CLSID, not a [ComImport] class: two such classes with one CLSID in the exe break each other.
        static readonly Guid EnumeratorClsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int GetChannelCount(out uint count);
            [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid ctx);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
            [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid ctx);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid ctx);
            [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
            [PreserveSig] int GetVolumeStepInfo(out uint step, out uint stepCount);
            [PreserveSig] int VolumeStepUp(ref Guid ctx);
            [PreserveSig] int VolumeStepDown(ref Guid ctx);
            [PreserveSig] int QueryHardwareSupport(out uint mask);
            [PreserveSig] int GetVolumeRange(out float minDb, out float maxDb, out float incrementDb);
        }
    }
}
