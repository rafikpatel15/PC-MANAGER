// PC Manager - per-app volume (the user asked on 2026-12-28), like Windows' volume mixer: the apps
// with a sound session on the default output, one line per program (Chrome's many tabs are one
// line), each with its own volume and mute. Read with WASAPI's session manager (hand-written COM,
// no NuGet); shown in the Speakers pop-out. UI thread only. Changes are Windows' own per-app
// settings, so they stay when PC Manager closes, just as if set in the volume mixer.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace PCManager
{
    sealed class AppVolume
    {
        public string Key, Name, Path;
        public bool System;     // Windows' own sounds
        public bool Active;     // playing now (not just open)
        public float Volume;    // 0..1
        public bool Muted;
        internal readonly List<object> Sessions = new List<object>(); // ISimpleAudioVolume each

        public Bitmap Icon { get { return AppVolumes.IconFor(Path); } }
    }

    static class AppVolumes
    {
        static object enumerator;
        static List<AppVolume> last = new List<AppVolume>();
        static Guid context = Guid.NewGuid();
        static readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Bitmap> icons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        // The apps now, playing ones first, then by name. Releases what the last read held.
        public static List<AppVolume> Read()
        {
            Release(last);
            var found = new Dictionary<string, AppVolume>(StringComparer.OrdinalIgnoreCase);
            IMMDevice dev = null;
            object mgrObj = null;
            IAudioSessionEnumerator list = null;
            try
            {
                if (enumerator == null) enumerator = Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorClsid));
                ((IMMDeviceEnumerator)enumerator).GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out dev);
                var iid = typeof(IAudioSessionManager2).GUID;
                dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out mgrObj);
                ((IAudioSessionManager2)mgrObj).GetSessionEnumerator(out list);
                int count;
                list.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl2 s;
                    if (list.GetSession(i, out s) != 0 || s == null) continue;
                    bool keep = false;
                    try { keep = Add(found, s); }
                    catch (Exception ex) { Log.Error(ex); }
                    if (!keep) Marshal.ReleaseComObject(s);
                }
            }
            catch (COMException ex) { Log.Error(ex); } // no output device
            finally
            {
                if (list != null) Marshal.ReleaseComObject(list);
                if (mgrObj != null) Marshal.ReleaseComObject(mgrObj);
                if (dev != null) Marshal.ReleaseComObject(dev);
            }
            last = found.Values.OrderByDescending(a => a.Active).ThenBy(a => a.System).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            return last;
        }

        // One session into its app's line. Returns true when the session is kept (for its volume).
        static bool Add(Dictionary<string, AppVolume> found, IAudioSessionControl2 s)
        {
            int state;
            s.GetState(out state);
            if (state == 2 /* AudioSessionStateExpired */) return false;
            bool system = s.IsSystemSoundsSession() == 0;
            uint pid;
            s.GetProcessId(out pid);
            string path = system || pid == 0 ? null : ExePath(pid);
            if (!system && path == null) return false; // the program has gone
            string key = system ? "*system" : path;
            AppVolume a;
            if (!found.TryGetValue(key, out a))
            {
                a = new AppVolume { Key = key, Path = path, System = system, Name = system ? "System sounds" : NameOf(path) };
                found[key] = a;
            }
            var vol = (ISimpleAudioVolume)s;
            float v; bool m;
            vol.GetMasterVolume(out v);
            vol.GetMute(out m);
            if (state == 1 /* Active */ || a.Sessions.Count == 0) { a.Volume = v; a.Muted = m; }
            if (state == 1) a.Active = true;
            a.Sessions.Add(s);
            return true;
        }

        public static void Set(AppVolume a, float volume)
        {
            a.Volume = Math.Max(0, Math.Min(1, volume));
            foreach (ISimpleAudioVolume v in a.Sessions)
                try { v.SetMasterVolume(a.Volume, ref context); }
                catch (COMException ex) { Log.Error(ex); }
        }

        public static void SetMute(AppVolume a, bool mute)
        {
            a.Muted = mute;
            foreach (ISimpleAudioVolume v in a.Sessions)
                try { v.SetMute(mute, ref context); }
                catch (COMException ex) { Log.Error(ex); }
        }

        static void Release(List<AppVolume> apps)
        {
            foreach (var a in apps)
            {
                foreach (var s in a.Sessions)
                    try { Marshal.ReleaseComObject(s); } catch (ArgumentException ex) { Log.Error(ex); }
                a.Sessions.Clear();
            }
        }

        // The program's own name ("Google Chrome"), else its file name.
        static string NameOf(string path)
        {
            string n;
            if (names.TryGetValue(path, out n)) return n;
            try
            {
                var d = FileVersionInfo.GetVersionInfo(path).FileDescription;
                n = string.IsNullOrWhiteSpace(d) ? null : d.Trim();
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is UnauthorizedAccessException) { n = null; }
            if (n == null) n = System.IO.Path.GetFileNameWithoutExtension(path);
            return names[path] = n;
        }

        // The program's icon, 32 px, kept for next time (a handful of apps at most).
        public static Bitmap IconFor(string path)
        {
            if (path == null) return null;
            Bitmap b;
            if (icons.TryGetValue(path, out b)) return b;
            try { using (var ic = System.Drawing.Icon.ExtractAssociatedIcon(path)) b = ic == null ? null : ic.ToBitmap(); }
            catch (Exception ex) when (ex is ArgumentException || ex is FileNotFoundException) { b = null; }
            if (icons.Count > 40) { foreach (var x in icons.Values) if (x != null) x.Dispose(); icons.Clear(); }
            return icons[path] = b;
        }

        static string ExePath(uint pid)
        {
            var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int n = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString(0, n) : null;
            }
            finally { CloseHandle(h); }
        }

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, uint pid);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        static readonly Guid EnumeratorClsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"); // MMDeviceEnumerator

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
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionManager2
        {
            void GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
            void GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
            void GetSessionEnumerator(out IAudioSessionEnumerator list);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionEnumerator
        {
            void GetCount(out int count);
            [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl2
        {
            void GetState(out int state);
            void GetDisplayName(out IntPtr name);
            void SetDisplayName(IntPtr name, IntPtr context);
            void GetIconPath(out IntPtr path);
            void SetIconPath(IntPtr path, IntPtr context);
            void GetGroupingParam(out Guid param);
            void SetGroupingParam(IntPtr param, IntPtr context);
            void RegisterAudioSessionNotification(IntPtr client);
            void UnregisterAudioSessionNotification(IntPtr client);
            void GetSessionIdentifier(out IntPtr id);
            void GetSessionInstanceIdentifier(out IntPtr id);
            void GetProcessId(out uint pid);
            [PreserveSig] int IsSystemSoundsSession();
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISimpleAudioVolume
        {
            void SetMasterVolume(float level, ref Guid eventContext);
            void GetMasterVolume(out float level);
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }
    }
}
