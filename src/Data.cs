using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace PCManager
{
    // ------------------------------------------------------------------ CPU --
    class CpuMonitor
    {
        PerformanceCounter util, perf;
        double maxMhz;

        // Slow (WMI + counter setup, ~0.5 s), so it runs off the UI thread.
        public void Init()
        {
            try
            {
                using (var q = new ManagementObjectSearcher("SELECT MaxClockSpeed FROM Win32_Processor"))
                    foreach (ManagementObject o in q.Get())
                        maxMhz = Math.Max(maxMhz, Convert.ToDouble(o["MaxClockSpeed"]));
            }
            catch (Exception logEx) { Log.Error(logEx); }
            // "% Processor Utility" matches Task Manager; older systems only have "% Processor Time".
            util = Counter("Processor Information", "% Processor Utility", "_Total")
                ?? Counter("Processor", "% Processor Time", "_Total");
            perf = Counter("Processor Information", "% Processor Performance", "_Total");
        }

        static PerformanceCounter Counter(string category, string counter, string instance)
        {
            try
            {
                var c = new PerformanceCounter(category, counter, instance, true);
                c.NextValue(); // the first read primes the counter
                return c;
            }
            catch (Exception) { return null; }
        }

        public double Percent()
        {
            try { return util == null ? 0 : Math.Max(0, Math.Min(100, util.NextValue())); }
            catch (Exception) { return 0; }
        }

        public double Ghz()
        {
            try { return perf == null || maxMhz <= 0 ? 0 : perf.NextValue() * maxMhz / 100 / 1000; }
            catch (Exception) { return 0; }
        }
    }

    // ------------------------------------------------------------------ disks --
    // How busy each drive's physical disk is (100 - "% Idle Time"), read once a second on a thread
    // of its own. No administrator rights needed.
    class HwMonitor
    {
        // Drive letter ("C:") -> its disk's activity, 0..100.
        Dictionary<string, float> disk = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        public void Start()
        {
            new Thread(Run) { IsBackground = true, Name = "disk activity", Priority = ThreadPriority.BelowNormal }.Start();
        }

        void Run()
        {
            var idle = new List<KeyValuePair<string[], PerformanceCounter>>();
            DateTime disksAt = DateTime.MinValue;
            while (true)
            {
                // The disks: one counter per physical disk ("0 C: D:"), its letters looked up again now and then.
                if (DateTime.Now - disksAt > TimeSpan.FromMinutes(1))
                {
                    disksAt = DateTime.Now;
                    foreach (var c in idle) c.Value.Dispose();
                    idle.Clear();
                    try
                    {
                        foreach (var name in new PerformanceCounterCategory("PhysicalDisk").GetInstanceNames())
                        {
                            if (name == "_Total") continue;
                            var letters = name.Split(' ').Where(s => s.Length == 2 && s[1] == ':').ToArray();
                            if (letters.Length == 0) continue;
                            var pc = new PerformanceCounter("PhysicalDisk", "% Idle Time", name, true);
                            pc.NextValue(); // primes it
                            idle.Add(new KeyValuePair<string[], PerformanceCounter>(letters, pc));
                        }
                    }
                    catch (Exception logEx) { Log.Error(logEx); }
                }
                var busy = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in idle)
                {
                    try
                    {
                        float v = Math.Max(0, Math.Min(100, 100 - c.Value.NextValue()));
                        foreach (var l in c.Key) busy[l] = v;
                    }
                    catch (Exception logEx) { Log.Error(logEx); }
                }
                disk = busy;

                Thread.Sleep(1000);
            }
        }
    }

    // ----------------------------------------------------------------- sound --
    // The default speakers / headphones, through Windows' Core Audio API: the Windows master volume
    // and mute, and the live output level (the meter in Windows' Sound settings) for the widget's
    // LED meter. Needs no administrator rights. Used on the UI thread only.
    class AudioMonitor
    {
        public string DeviceName = "";
        public float Volume;  // 0..1
        public bool Muted;
        // Meter animation (System Monitor v3's), as fractions of the whole bar: Level follows the
        // sound (straight up, eased down), PeakHold marks the recent loudest point, Beat (1 fading
        // to 0) flashes on a sudden hit such as a kick drum.
        public float Level, PeakHold, Beat;
        // For --snapshot's timing run only: a made-up output level in place of the real one.
        public Func<float> FakePeak;

        IMMDeviceEnumerator enumerator;
        IAudioEndpointVolume volume;
        IAudioMeterInformation meter;
        string deviceId;
        float average; // recent loudness, to spot beats against
        long lastTicks, holdUntil, lastBeat, lastVolumeRead;
        static Guid context = Guid.Empty;

        public bool Available { get { return volume != null; } }

        // Follows the default output device (e.g. headphones plugged in). Cheap, so it runs every
        // second. Returns true when the device changed or went away.
        public bool CheckDevice()
        {
            string id = null;
            IMMDevice dev = null;
            try
            {
                // Made from its CLSID, as the player's engine does: Windows hands the whole process
                // one enumerator, so a [ComImport] class here would clash with the engine's.
                if (enumerator == null) enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorClsid));
                enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out dev);
                dev.GetId(out id);
                if (id == deviceId && volume != null) return false;
                Release();
                var iidVolume = typeof(IAudioEndpointVolume).GUID;
                var iidMeter = typeof(IAudioMeterInformation).GUID;
                object o;
                dev.Activate(ref iidVolume, 23 /* CLSCTX_ALL */, IntPtr.Zero, out o);
                volume = (IAudioEndpointVolume)o;
                // The level meter is a bonus: a device (or driver) without one still gets the
                // volume, and the LED meter just stays dark.
                try
                {
                    o = null;
                    dev.Activate(ref iidMeter, 23, IntPtr.Zero, out o);
                    meter = (IAudioMeterInformation)o;
                }
                catch (Exception)
                {
                    if (o != null && Marshal.IsComObject(o)) try { Marshal.ReleaseComObject(o); } catch (Exception logEx) { Log.Error(logEx); }
                    meter = null;
                }
                deviceId = id;
                DeviceName = FriendlyName(dev);
                ReadVolume();
                return true;
            }
            catch (Exception ex) // no output device, or audio service stopped
            {
                bool had = volume != null;
                Release();
                // Anything but "no device" (e.g. the audio service restarted) can leave the
                // enumerator dead: let it go so the next check makes a fresh one. Releasing it only
                // drops this class's own reference; the engine holds its own.
                if (enumerator != null && ex.HResult != unchecked((int)0x80070490) /* E_NOTFOUND */)
                {
                    try { Marshal.ReleaseComObject(enumerator); } catch (Exception logEx) { Log.Error(logEx); }
                    enumerator = null;
                }
                return had;
            }
            finally
            {
                if (dev != null) Marshal.ReleaseComObject(dev);
            }
        }

        void Release()
        {
            if (volume != null) Marshal.ReleaseComObject(volume);
            if (meter != null) Marshal.ReleaseComObject(meter);
            volume = null;
            meter = null;
            deviceId = null;
            DeviceName = "";
            ResetMeter();
        }

        // The meter at rest (on hiding the widget, so it doesn't come back showing old sound).
        public void ResetMeter()
        {
            Level = PeakHold = Beat = average = 0;
            lastTicks = lastVolumeRead = 0;
        }

        // True while the meter has something to show: sound is coming out (the level times the
        // volume, not muted), or the bar is still falling back. The widget animates only then.
        public bool Active { get { return Level > 0 || PeakHold > 0 || Beat > 0; } }

        // The output level right now, 0..1 (before the volume is applied); 0 when there's no meter.
        float ReadPeak()
        {
            if (FakePeak != null) { float fake = FakePeak(); return float.IsNaN(fake) ? 0 : Math.Max(0, Math.Min(1, fake)); }
            float peak = 0;
            if (meter != null) meter.GetPeakValue(out peak);
            return float.IsNaN(peak) ? 0 : Math.Max(0, Math.Min(1, peak));
        }

        // A cheap check, for the slow poll: is sound audible on the meter now?
        public bool Sounding()
        {
            if (volume == null || Muted || Volume <= 0) return false;
            try { return ReadPeak() * Volume > 0.002f; }
            catch (Exception) { return false; }
        }

        // About 30 times a second while sound plays: reads the volume, mute and output level and
        // moves the meter (v3's logic). volumeChanged: the volume or mute changed (the whole widget
        // redraws); the result: anything on the meter changed.
        public bool Tick(out bool volumeChanged)
        {
            volumeChanged = false;
            if (volume == null) return false;
            long now = Stopwatch.GetTimestamp();
            long f = Stopwatch.Frequency;
            float v = Volume, peak;
            bool m = Muted;
            try
            {
                // The volume and mute 4 times a second (as the slow poll does), the level every time.
                if (now - lastVolumeRead >= f / 4)
                {
                    lastVolumeRead = now;
                    volume.GetMasterVolumeLevelScalar(out v);
                    volume.GetMute(out m);
                }
                peak = ReadPeak();
            }
            catch (Exception)
            {
                Release();
                volumeChanged = true;
                return true;
            }
            float dt = lastTicks == 0 ? 0.033f : Math.Min(0.25f, (now - lastTicks) / (float)f);
            lastTicks = now;
            float was = Level + PeakHold + Beat;
            volumeChanged = Math.Abs(v - Volume) > 0.001f || m != Muted;
            Volume = v;
            Muted = m;

            // The peak is the level before the volume is applied, so scale it to where the handle is.
            float target = m ? 0 : peak * v;
            Level = target >= Level ? target : Math.Max(target, Level * (float)Math.Pow(0.04, dt));
            if (Level >= PeakHold) { PeakHold = Level; holdUntil = now + f * 7 / 10; }
            else if (now > holdUntil) PeakHold = Math.Max(Level, PeakHold - 0.7f * dt);

            // A beat: much louder than the last quarter second, and not straight after the last one.
            if (!m && v > 0 && peak > 0.12f && peak > average * 1.45f + 0.03f && now - lastBeat > f / 5)
            {
                Beat = 1;
                lastBeat = now;
            }
            else Beat = Math.Max(0, Beat - 3.2f * dt);
            average += (peak - average) * Math.Min(1, dt * 4);
            if (Level < 0.002f) Level = 0;
            if (PeakHold < 0.002f) PeakHold = 0;
            return volumeChanged || Math.Abs(Level + PeakHold + Beat - was) > 0.0005f;
        }

        // e.g. "Speakers (Realtek(R) Audio)".
        static string FriendlyName(IMMDevice dev)
        {
            IPropertyStore store = null;
            try
            {
                dev.OpenPropertyStore(0 /* STGM_READ */, out store);
                var key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 }; // PKEY_Device_FriendlyName
                PROPVARIANT v;
                store.GetValue(ref key, out v);
                try { return v.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(v.p) : ""; }
                finally { PropVariantClear(ref v); }
            }
            catch (Exception) { return ""; }
            finally
            {
                if (store != null) Marshal.ReleaseComObject(store);
            }
        }

        // Reads only the volume and mute (cheap: the widget's bar polls it a few times a second, so
        // it follows the keyboard's volume keys and the Windows slider). True when either changed.
        public bool ReadVolume()
        {
            if (volume == null) return false;
            float v;
            bool m;
            try
            {
                volume.GetMasterVolumeLevelScalar(out v);
                volume.GetMute(out m);
            }
            catch (Exception)
            {
                Release();
                return true;
            }
            bool changed = Math.Abs(v - Volume) > 0.001f || m != Muted;
            Volume = v;
            Muted = m;
            return changed;
        }

        public void SetVolume(float v)
        {
            if (volume == null) return;
            v = Math.Max(0, Math.Min(1, v));
            try
            {
                volume.SetMasterVolumeLevelScalar(v, ref context);
                if (Muted && v > 0) volume.SetMute(false, ref context); // as Windows' own volume slider does
            }
            catch (Exception logEx) { Log.Error(logEx); }
            ReadVolume();
        }

        public void ToggleMute()
        {
            if (volume == null) return;
            try { volume.SetMute(!Muted, ref context); }
            catch (Exception logEx) { Log.Error(logEx); }
            ReadVolume();
        }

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
            void OpenPropertyStore(int stgmAccess, out IPropertyStore properties);
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            void GetCount(out int count);
            void GetAt(int index, out PROPERTYKEY key);
            void GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        }

        [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public int pid; }
        [StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p, p2; }

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pvar);

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            void RegisterControlChangeNotify(IntPtr notify);
            void UnregisterControlChangeNotify(IntPtr notify);
            void GetChannelCount(out int count);
            void SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
            void SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
            void GetMasterVolumeLevel(out float levelDb);
            void GetMasterVolumeLevelScalar(out float level);
            void SetChannelVolumeLevel(int channel, float levelDb, ref Guid eventContext);
            void SetChannelVolumeLevelScalar(int channel, float level, ref Guid eventContext);
            void GetChannelVolumeLevel(int channel, out float levelDb);
            void GetChannelVolumeLevelScalar(int channel, out float level);
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioMeterInformation
        {
            void GetPeakValue(out float peak);
        }
    }

    // --------------------------------------------------------------- network --
    class AdapterItem
    {
        public string Id, Text;
        public override string ToString() { return Text; }
    }

    class NetworkMonitor
    {
        public string AdapterName = "", Description = "", Ip = "";
        public long LinkBitsPerSec;
        public double Down, Up;        // bytes per second
        public long DeltaDown, DeltaUp; // bytes moved since the previous sample
        public bool Connected;

        string lastId;
        long lastRx, lastTx, lastTicks;
        readonly Queue<long[]> window = new Queue<long[]>(); // { ticks, received, sent }

        // The adapter's bytes in and out from Windows' 64-bit counters (GetIfEntry2), so they never
        // wrap at 4 GB; .NET's own statistics as a fallback.
        [DllImport("iphlpapi.dll")]
        static extern int GetIfEntry2(IntPtr row);
        const int IfRow2Size = 1352, IfRow2Index = 8, IfRow2InOctets = 1208, IfRow2OutOctets = 1280; // MIB_IF_ROW2

        static bool Octets(NetworkInterface ni, out long rx, out long tx)
        {
            rx = tx = 0;
            try
            {
                var p4 = ni.GetIPProperties().GetIPv4Properties();
                if (p4 != null)
                {
                    IntPtr row = Marshal.AllocHGlobal(IfRow2Size);
                    try
                    {
                        for (int i = 0; i < IfRow2Size; i += 8) Marshal.WriteInt64(row, i, 0);
                        Marshal.WriteInt32(row, IfRow2Index, p4.Index);
                        if (GetIfEntry2(row) == 0)
                        {
                            rx = Marshal.ReadInt64(row, IfRow2InOctets);
                            tx = Marshal.ReadInt64(row, IfRow2OutOctets);
                            return true;
                        }
                    }
                    finally { Marshal.FreeHGlobal(row); }
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
            try
            {
                var st = ni.GetIPStatistics();
                rx = st.BytesReceived;
                tx = st.BytesSent;
                return true;
            }
            catch (NetworkInformationException) { return false; }
        }

        public static List<NetworkInterface> Candidates()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                    .ToList();
            }
            catch (NetworkInformationException) { return new List<NetworkInterface>(); }
        }

        public static List<AdapterItem> AdapterChoices()
        {
            var list = new List<AdapterItem> { new AdapterItem { Id = "", Text = "Automatic (internet connection)" } };
            foreach (var n in Candidates())
                list.Add(new AdapterItem { Id = n.Id, Text = n.Name + " - " + n.Description });
            return list;
        }

        static IPInterfaceProperties Props(NetworkInterface n)
        {
            try { return n.GetIPProperties(); }
            catch (NetworkInformationException) { return null; }
        }

        static bool HasV4(IEnumerable<IPAddress> addresses)
        {
            return addresses.Any(x => x.AddressFamily == AddressFamily.InterNetwork && !x.Equals(IPAddress.Any));
        }

        static bool HasGateway(NetworkInterface n)
        {
            var p = Props(n);
            return p != null && HasV4(p.GatewayAddresses.Select(g => g.Address));
        }

        static bool HasAddress(NetworkInterface n)
        {
            var p = Props(n);
            return p != null && HasV4(p.UnicastAddresses.Select(u => u.Address));
        }

        public void ResetBaseline() { lastId = null; }

        // Samples the chosen adapter ("" = the one with an internet gateway).
        public void Sample(string preferredId)
        {
            Down = Up = 0;
            DeltaDown = DeltaUp = 0;
            var all = Candidates();
            NetworkInterface ni = null;
            if (!string.IsNullOrEmpty(preferredId)) ni = all.FirstOrDefault(n => n.Id == preferredId);
            if (ni == null) ni = all.FirstOrDefault(HasGateway) ?? all.FirstOrDefault(HasAddress);
            Connected = ni != null;
            if (ni == null)
            {
                AdapterName = "Not connected";
                Description = Ip = "";
                LinkBitsPerSec = 0;
                lastId = null;
                return;
            }
            long rx, tx;
            if (!Octets(ni, out rx, out tx)) return;
            long now = Stopwatch.GetTimestamp();
            if (ni.Id == lastId && rx >= lastRx && tx >= lastTx)
            {
                DeltaDown = rx - lastRx;
                DeltaUp = tx - lastTx;
                // The speed over the last second, like Task Manager, divided by the real time between
                // samples so the timer's drift doesn't show. (A 3-second average until 2027-01-02 kept
                // showing a download for 2 s after it stopped and half the rate while it ran.)
                window.Enqueue(new long[] { now, rx, tx });
                while (window.Count > 2) window.Dequeue();
                var first = window.Peek();
                double dt = (now - first[0]) / (double)Stopwatch.Frequency;
                if (dt > 0)
                {
                    Down = (rx - first[1]) / dt;
                    Up = (tx - first[2]) / dt;
                }
            }
            else
            {
                // A new adapter, or its counters were reset: start again from here.
                window.Clear();
                window.Enqueue(new long[] { now, rx, tx });
            }
            lastId = ni.Id;
            lastRx = rx;
            lastTx = tx;
            lastTicks = now;
            AdapterName = ni.Name;
            Description = ni.Description;
            try { LinkBitsPerSec = ni.Speed; } catch (Exception) { LinkBitsPerSec = 0; }
            var p = Props(ni);
            var v4 = p == null ? null : p.UnicastAddresses.Select(u => u.Address).FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork && !x.Equals(IPAddress.Any));
            Ip = v4 == null ? "" : v4.ToString();
        }
    }

    // ------------------------------------------------------------ system info --
    // For the CPU pop-out: memory in use, the fixed drives' space, and how long Windows has been up.
    static class SystemInfo
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus
        {
            public uint Length, Load;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        [DllImport("kernel32.dll")]
        static extern ulong GetTickCount64();

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);

        // For the System pop-out's System details card (2026-12-29): the processor's name tidied
        // ("Intel Xeon E5-2678 v3"), its rated speed in GHz (0 when unknown) and the memory
        // installed (bytes; the sticks, so 48 GB rather than the 47.9 Windows can use). Read once.
        static string cpuName;
        static double cpuGhz;
        public static string CpuName { get { ReadCpu(); return cpuName; } }
        public static double CpuRatedGhz { get { ReadCpu(); return cpuGhz; } }

        static void ReadCpu()
        {
            if (cpuName != null) return;
            string raw = "";
            int mhz = 0;
            try
            {
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                    if (key != null)
                    {
                        raw = (key.GetValue("ProcessorNameString") as string ?? "").Trim();
                        var m = key.GetValue("~MHz");
                        if (m is int) mhz = (int)m;
                    }
            }
            catch (System.Security.SecurityException ex) { Log.Error(ex); }
            // "Intel(R) Xeon(R) CPU E5-2678 v3 @ 2.50GHz": the speed after @ is the rated one.
            var at = Regex.Match(raw, @"@\s*([\d.]+)\s*GHz", RegexOptions.IgnoreCase);
            double ghz;
            cpuGhz = at.Success && double.TryParse(at.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out ghz) ? ghz : mhz / 1000.0;
            string name = Regex.Replace(raw, @"@.*$", "");
            name = Regex.Replace(name, @"\((R|TM|tm|r)\)|\bCPU\b|\bProcessor\b|\b\d+-Core\b", "", RegexOptions.IgnoreCase);
            cpuName = Regex.Replace(name, @"\s+", " ").Trim();
            if (cpuName.Length == 0) cpuName = "Processor";
        }

        public static long InstalledMemory()
        {
            ulong kb;
            if (GetPhysicallyInstalledSystemMemory(out kb) && kb > 0) return (long)kb * 1024;
            long used, total;
            return Memory(out used, out total) ? total : 0;
        }

        // Bytes in use and in total; false if Windows wouldn't say.
        public static bool Memory(out long used, out long total)
        {
            var m = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            used = total = 0;
            if (!GlobalMemoryStatusEx(ref m)) return false;
            total = (long)m.TotalPhys;
            used = (long)(m.TotalPhys - m.AvailPhys);
            return true;
        }

        public static TimeSpan Uptime { get { return TimeSpan.FromMilliseconds(GetTickCount64()); } }

        public class Drive
        {
            public string Name, Label;
            public long Total, Free;
            public long Used { get { return Total - Free; } }
        }

        // The fixed drives that are ready, e.g. C: and D:.
        public static List<Drive> Drives()
        {
            var list = new List<Drive>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize <= 0) continue;
                        list.Add(new Drive { Name = d.Name.TrimEnd('\\'), Label = d.VolumeLabel, Total = d.TotalSize, Free = d.TotalFreeSpace });
                    }
                    catch (Exception logEx) { Log.Error(logEx); } // a drive that went away or can't be read
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
            return list;
        }
    }

    static class PublicIp
    {
        // This connection's address as the internet sees it (api.ipify.org); null if it can't be had. Blocks.
        public static string Get()
        {
            try
            {
                string s = WeatherService.Get("https://api.ipify.org", 8000).Trim();
                IPAddress a;
                return IPAddress.TryParse(s, out a) ? s : null;
            }
            catch (Exception) { return null; }
        }
    }

    // --------------------------------------------------------------- weather --
    class WeatherNow
    {
        public double Temp, High, Low, Wind, WindDir;
        public double FeelsLike = double.NaN, Humidity = double.NaN, Uv = double.NaN;
        public int Aqi = -1;      // US air quality index, -1 when it couldn't be had
        public int Code;
        public bool IsDay, Fahrenheit;
        public DateTime Fetched, Sunrise, Sunset;
        public string RainSoon;   // e.g. "Rain around 3 PM"; null when dry for the next 12 hours
        public DateTime RainAt;   // when that rain should start; MinValue while it's already falling
        public readonly List<WeatherHour> Hours = new List<WeatherHour>(); // this hour and the next 24
        public readonly List<WeatherDay> Days = new List<WeatherDay>();    // today first
        public readonly List<WeatherAlert> Alerts = new List<WeatherAlert>(); // the most serious first
    }

    // A weather warning: an official one (Environment Canada, the US National Weather Service), or
    // a heads-up worked out from the forecast where there's no official service to ask.
    class WeatherAlert
    {
        public string Id, Title;
        public int Level;         // 2 a warning, 1 a watch, advisory or heads-up
        public DateTime Expires;  // local time; MinValue when not given
        public bool Official;
    }

    class WeatherDay
    {
        public DateTime Date;
        public double High, Low, Rain; // Rain: total mm (inches with °F)
        public int Code, Chance = -1;  // Chance: the day's highest chance of rain or snow, %
    }

    class WeatherHour
    {
        public DateTime Time;
        public double Temp, Rain;   // Rain: mm (inches with °F) in that hour
        public int Code;
        public bool IsDay;
        public int Chance = -1;     // the chance of rain or snow, %; -1 when not given
    }

    class Place
    {
        public string Name, Text;
        public double Lat, Lon;
        public string Country = "", Region = ""; // two-letter codes when known, e.g. "CA" and "ON"
        public override string ToString() { return Text ?? Name; }
    }

    // Open-Meteo (open-meteo.com): free and needs no API key. Only the searched city name or the
    // chosen coordinates are sent. Every call blocks, so callers run them off the UI thread.
    static class WeatherService
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Get(string url, int timeout = 15000)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = req.ReadWriteTimeout = timeout;
            req.UserAgent = "PCManager/" + AppInfo.Version;
            using (var resp = req.GetResponse())
            using (var reader = new StreamReader(resp.GetResponseStream(), System.Text.Encoding.UTF8))
                return reader.ReadToEnd();
        }

        static Dictionary<string, object> GetJson(string url)
        {
            return (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = 8 << 20 }.DeserializeObject(Get(url));
        }

        static double Num(object o) { return Convert.ToDouble(o, Inv); }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }

        // Up to 8 places matching a city name, e.g. "Toronto, Ontario, Canada".
        public static List<Place> Search(string city)
        {
            var places = new List<Place>();
            var json = GetJson("https://geocoding-api.open-meteo.com/v1/search?count=8&language=en&format=json&name=" + Uri.EscapeDataString(city));
            object results;
            if (!json.TryGetValue("results", out results) || results == null) return places;
            foreach (Dictionary<string, object> r in (object[])results)
            {
                string name = Str(r, "name"), country = Str(r, "country_code").ToUpperInvariant();
                var parts = new[] { name, Str(r, "admin1"), Str(r, "country") }.Where(t => t.Length > 0).Distinct();
                places.Add(new Place
                {
                    Name = name, Text = string.Join(", ", parts), Lat = Num(r["latitude"]), Lon = Num(r["longitude"]),
                    Country = country, Region = RegionCode(country, Str(r, "admin1")),
                });
            }
            return places;
        }

        // Where this computer is, roughly, from its internet address (ipwho.is, else ipinfo.io); null if neither answers.
        public static Place Locate()
        {
            try
            {
                var j = GetJson("https://ipwho.is/");
                object ok;
                if (j.TryGetValue("success", out ok) && ok is bool && (bool)ok && Str(j, "city").Length > 0)
                    return new Place { Name = Str(j, "city"), Text = Str(j, "city"), Lat = Num(j["latitude"]), Lon = Num(j["longitude"]),
                                       Country = Str(j, "country_code").ToUpperInvariant(), Region = Str(j, "region_code").ToUpperInvariant() };
            }
            catch (Exception logEx) { Log.Error(logEx); }
            try
            {
                var j = GetJson("https://ipinfo.io/json");
                var loc = Str(j, "loc").Split(',');
                if (loc.Length == 2 && Str(j, "city").Length > 0)
                {
                    string country = Str(j, "country").ToUpperInvariant();
                    return new Place { Name = Str(j, "city"), Text = Str(j, "city"), Lat = double.Parse(loc[0], Inv), Lon = double.Parse(loc[1], Inv),
                                       Country = country, Region = RegionCode(country, Str(j, "region")) };
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
            return null;
        }

        // A Canadian province's or territory's two-letter code from its name ("" elsewhere, or if unknown).
        static string RegionCode(string country, string name)
        {
            if (country != "CA") return "";
            var codes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "Alberta", "AB" }, { "British Columbia", "BC" }, { "Manitoba", "MB" }, { "New Brunswick", "NB" },
                { "Newfoundland and Labrador", "NL" }, { "Nova Scotia", "NS" }, { "Northwest Territories", "NT" }, { "Nunavut", "NU" },
                { "Ontario", "ON" }, { "Prince Edward Island", "PE" }, { "Quebec", "QC" }, { "Québec", "QC" }, { "Saskatchewan", "SK" }, { "Yukon", "YT" },
            };
            string code;
            return codes.TryGetValue(name.Trim(), out code) ? code : "";
        }

        public static WeatherNow Fetch(double lat, double lon, bool fahrenheit, string country)
        {
            string at0 = "latitude=" + lat.ToString("0.####", Inv) + "&longitude=" + lon.ToString("0.####", Inv);
            var json = GetJson("https://api.open-meteo.com/v1/forecast?" + at0 +
                               "&current=temperature_2m,weather_code,wind_speed_10m,wind_direction_10m,is_day,apparent_temperature,relative_humidity_2m,uv_index" +
                               "&hourly=temperature_2m,weather_code,is_day,precipitation_probability,precipitation" +
                               "&daily=temperature_2m_max,temperature_2m_min,weather_code,sunrise,sunset,precipitation_probability_max,precipitation_sum" +
                               "&forecast_days=7&timezone=auto" + (country == "CA" ? "&models=gem_seamless" : "") +
                               (fahrenheit ? "&temperature_unit=fahrenheit&wind_speed_unit=mph&precipitation_unit=inch" : ""));
            var current = (Dictionary<string, object>)json["current"];
            var daily = (Dictionary<string, object>)json["daily"];
            var highs = (object[])daily["temperature_2m_max"];
            var lows = (object[])daily["temperature_2m_min"];
            var now = new WeatherNow
            {
                Temp = Num(current["temperature_2m"]),
                Code = (int)Num(current["weather_code"]),
                Wind = NumOr(current, "wind_speed_10m", 0),
                WindDir = NumOr(current, "wind_direction_10m", double.NaN),
                FeelsLike = NumOr(current, "apparent_temperature", double.NaN),
                Humidity = NumOr(current, "relative_humidity_2m", double.NaN),
                Uv = NumOr(current, "uv_index", double.NaN),
                IsDay = Num(current["is_day"]) != 0,
                High = Num(highs[0]),
                Low = Num(lows[0]),
                Sunrise = ParseTime(((object[])daily["sunrise"])[0]),
                Sunset = ParseTime(((object[])daily["sunset"])[0]),
                Fahrenheit = fahrenheit,
                Fetched = DateTime.Now,
            };

            var dates = (object[])daily["time"];
            var dayCodes = (object[])daily["weather_code"];
            var dayChance = Column(daily, "precipitation_probability_max", dates.Length);
            var dayRain = Column(daily, "precipitation_sum", dates.Length);
            for (int i = 0; i < dates.Length; i++)
            {
                if (highs[i] == null || lows[i] == null || dayCodes[i] == null) continue;
                now.Days.Add(new WeatherDay
                {
                    Date = DateTime.ParseExact((string)dates[i], "yyyy-MM-dd", Inv),
                    High = Num(highs[i]), Low = Num(lows[i]), Code = (int)Num(dayCodes[i]),
                    Chance = dayChance[i] == null ? -1 : (int)Num(dayChance[i]),
                    Rain = dayRain[i] == null ? 0 : Num(dayRain[i]),
                });
            }

            // This hour and the next 24 (times are the place's local time, e.g. "2026-09-28T15:00").
            var hourly = (Dictionary<string, object>)json["hourly"];
            var times = (object[])hourly["time"];
            var temps = (object[])hourly["temperature_2m"];
            var codes = (object[])hourly["weather_code"];
            var isDay = (object[])hourly["is_day"];
            var chances = Column(hourly, "precipitation_probability", times.Length);
            var rain = Column(hourly, "precipitation", times.Length);
            DateTime at = ParseTime(current["time"]);
            DateTime hour = at.Date.AddHours(at.Hour);
            var ahead = new List<WeatherHour>();
            for (int i = 0; i < times.Length; i++)
            {
                DateTime t = ParseTime(times[i]);
                if (t < hour || t > hour.AddHours(24) || temps[i] == null || codes[i] == null) continue;
                var h = new WeatherHour
                {
                    Time = t, Temp = Num(temps[i]), Code = (int)Num(codes[i]), IsDay = isDay[i] != null && Num(isDay[i]) != 0,
                    Chance = chances[i] == null ? -1 : (int)Num(chances[i]), Rain = rain[i] == null ? 0 : Num(rain[i]),
                };
                now.Hours.Add(h);
                if (t > at) ahead.Add(h);
            }
            RainHeadsUp(now, ahead, at);

            // In Canada the forecast is Environment Canada's GEM model (closer there than the global
            // blend), which has no UV index: that one reading comes from the blend.
            if (double.IsNaN(now.Uv))
            {
                try
                {
                    var uv = (Dictionary<string, object>)GetJson("https://api.open-meteo.com/v1/forecast?" + at0 + "&current=uv_index&timezone=auto")["current"];
                    now.Uv = NumOr(uv, "uv_index", double.NaN);
                }
                catch (Exception logEx) { Log.Error(logEx); }
            }

            try
            {
                var air = GetJson("https://air-quality-api.open-meteo.com/v1/air-quality?" + at0 + "&current=us_aqi");
                var aq = (Dictionary<string, object>)air["current"];
                if (aq["us_aqi"] != null) now.Aqi = (int)Math.Round(Num(aq["us_aqi"]));
            }
            catch (Exception logEx) { Log.Error(logEx); } // air quality is a nicety; the weather stands without it

            try { now.Alerts.AddRange(OfficialAlerts(lat, lon, country)); }
            catch (Exception logEx) { Log.Error(logEx); }
            if (now.Alerts.Count == 0) now.Alerts.AddRange(ForecastAlerts(now, ahead));
            now.Alerts.Sort((a, b) => b.Level.CompareTo(a.Level));
            return now;
        }

        static object[] Column(Dictionary<string, object> d, string key, int length)
        {
            object v;
            return d.TryGetValue(key, out v) && v is object[] && ((object[])v).Length >= length ? (object[])v : new object[length];
        }

        static double NumOr(Dictionary<string, object> d, string key, double fallback)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? Num(v) : fallback;
        }

        // Rain, snow, drizzle, showers or storms.
        public static bool Wet(int code) { return code >= 51; }

        static string WetWord(int code)
        {
            return code >= 95 ? "Storms" : code >= 71 && code <= 77 || code == 85 || code == 86 ? "Snow" : "Rain";
        }

        static string Hour(DateTime t) { return t.ToString("h tt", CultureInfo.InvariantCulture); }

        // Whether to take an umbrella: when the rain should start in the next 12 hours (an hour with a
        // wet forecast or at least a 60% chance), or while it's falling, when it should stop.
        static void RainHeadsUp(WeatherNow now, List<WeatherHour> ahead, DateTime at)
        {
            var soon = ahead.Where(h => h.Time <= at.AddHours(12)).ToList();
            if (Wet(now.Code))
            {
                var dry = soon.FirstOrDefault(h => !Wet(h.Code) && (h.Chance < 0 || h.Chance < 40));
                now.RainAt = DateTime.MinValue;
                now.RainSoon = dry != null ? WetWord(now.Code) + " until about " + Hour(dry.Time) : WetWord(now.Code) + " for a while yet";
                return;
            }
            var wet = soon.FirstOrDefault(h => Wet(h.Code) || h.Chance >= 60);
            if (wet == null) return;
            now.RainAt = wet.Time;
            string what = Wet(wet.Code) ? WetWord(wet.Code) : "Rain";
            now.RainSoon = wet.Time <= DateTime.Now.AddMinutes(60) ? what + " within the hour" : what + " around " + Hour(wet.Time);
        }

        // Environment Canada's alerts in Canada, the National Weather Service's in the US; none elsewhere.
        static List<WeatherAlert> OfficialAlerts(double lat, double lon, string country)
        {
            var list = new List<WeatherAlert>();
            if (country == "CA")
            {
                string box = (lon - 0.05).ToString("0.###", Inv) + "," + (lat - 0.05).ToString("0.###", Inv) + "," +
                             (lon + 0.05).ToString("0.###", Inv) + "," + (lat + 0.05).ToString("0.###", Inv);
                var json = GetJson("https://api.weather.gc.ca/collections/weather-alerts/items?f=json&lang=en&limit=20&bbox=" + box);
                foreach (Dictionary<string, object> f in (object[])json["features"])
                {
                    var p = (Dictionary<string, object>)f["properties"];
                    string type = Str(p, "alert_type"), name = Str(p, "alert_name_en"), status = Str(p, "status_en");
                    if (type != "warning" && type != "watch" && type != "advisory" || status.IndexOf("ended", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (name.Length == 0 || list.Any(a => a.Id == name)) continue; // one alert comes once for each area it covers
                    list.Add(new WeatherAlert { Id = name, Title = char.ToUpperInvariant(name[0]) + name.Substring(1), Level = type == "warning" ? 2 : 1,
                                                Expires = Utc(Str(p, "expiration_datetime")), Official = true });
                }
            }
            else if (country == "US")
            {
                var json = GetJson("https://api.weather.gov/alerts/active?point=" + lat.ToString("0.####", Inv) + "," + lon.ToString("0.####", Inv));
                foreach (Dictionary<string, object> f in (object[])json["features"])
                {
                    var p = (Dictionary<string, object>)f["properties"];
                    string ev = Str(p, "event");
                    if (ev.Length == 0 || list.Any(a => a.Id == ev)) continue;
                    list.Add(new WeatherAlert { Id = ev, Title = ev, Level = ev.IndexOf("Warning", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 1,
                                                Expires = Utc(Str(p, "expires")), Official = true });
                }
            }
            return list;
        }

        static DateTime Utc(string iso)
        {
            DateTime t;
            return DateTime.TryParse(iso, Inv, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t) ? t.ToLocalTime() : DateTime.MinValue;
        }

        // Heads-ups from the forecast itself: freezing rain, storms, heavy snow, and dangerous cold or heat.
        static List<WeatherAlert> ForecastAlerts(WeatherNow now, List<WeatherHour> ahead)
        {
            var list = new List<WeatherAlert>();
            Func<Func<WeatherHour, bool>, int, WeatherHour> first = (test, hours) => ahead.FirstOrDefault(h => h.Time <= DateTime.Now.AddHours(hours) && test(h));
            var ice = first(h => h.Code == 56 || h.Code == 57 || h.Code == 66 || h.Code == 67, 24);
            if (ice != null) list.Add(new WeatherAlert { Id = "ice", Title = "Freezing rain from " + Hour(ice.Time), Level = 2 });
            var storm = first(h => h.Code >= 95, 12);
            if (storm != null) list.Add(new WeatherAlert { Id = "storm", Title = "Thunderstorms from " + Hour(storm.Time), Level = 1 });
            var snow = first(h => h.Code == 75 || h.Code == 86, 24);
            if (snow != null) list.Add(new WeatherAlert { Id = "snow", Title = "Heavy snow from " + Hour(snow.Time), Level = 1 });
            if (!double.IsNaN(now.FeelsLike))
            {
                double c = now.Fahrenheit ? (now.FeelsLike - 32) * 5 / 9 : now.FeelsLike;
                string feels = now.FeelsLike.ToString("0") + "°";
                if (c <= -27) list.Add(new WeatherAlert { Id = "cold", Title = "Extreme cold: feels like " + feels, Level = 2 });
                else if (c >= 36) list.Add(new WeatherAlert { Id = "heat", Title = "Extreme heat: feels like " + feels, Level = 2 });
            }
            return list;
        }

        public static string AqiWord(int aqi)
        {
            return aqi <= 50 ? "Good" : aqi <= 100 ? "Moderate" : aqi <= 150 ? "Poor for some" : aqi <= 200 ? "Unhealthy" : aqi <= 300 ? "Very unhealthy" : "Hazardous";
        }

        public static string Compass(double deg)
        {
            if (double.IsNaN(deg)) return "";
            string[] names = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
            return names[(int)Math.Round(((deg % 360) + 360) % 360 / 45) % 8];
        }

        static DateTime ParseTime(object iso)
        {
            return DateTime.ParseExact((string)iso, "yyyy-MM-dd'T'HH:mm", Inv);
        }

        // WMO weather interpretation codes, as Open-Meteo reports them.
        public static string Describe(int code)
        {
            switch (code)
            {
                case 0: return "Clear";
                case 1: return "Mostly clear";
                case 2: return "Partly cloudy";
                case 3: return "Overcast";
                case 45: case 48: return "Fog";
                case 51: case 53: case 55: return "Drizzle";
                case 56: case 57: return "Freezing drizzle";
                case 61: return "Light rain";
                case 63: return "Rain";
                case 65: return "Heavy rain";
                case 66: case 67: return "Freezing rain";
                case 71: return "Light snow";
                case 73: return "Snow";
                case 75: return "Heavy snow";
                case 77: return "Snow grains";
                case 80: case 81: case 82: return "Showers";
                case 85: case 86: return "Snow showers";
                case 95: return "Thunderstorm";
                case 96: case 99: return "Storm, hail";
                default: return "";
            }
        }

        // Segoe UI Symbol glyph and its colour for a weather code.
        public static string Glyph(int code, bool day, out Color color)
        {
            if (code <= 1)
            {
                color = day ? Color.FromArgb(255, 204, 40) : Color.FromArgb(235, 235, 200);
                return day ? "☀" : "☾";
            }
            if (code == 2) { color = Color.FromArgb(255, 214, 90); return day ? "⛅" : "☁"; }
            if (code >= 71 && code <= 77 || code == 85 || code == 86) { color = Color.FromArgb(215, 240, 255); return "❄"; }
            if (code >= 95) { color = Color.FromArgb(255, 222, 60); return "⚡"; }
            if (code >= 51) { color = Color.FromArgb(120, 190, 255); return "☂"; }
            color = Color.FromArgb(225, 232, 245);
            return "☁";
        }
    }

    // -------------------------------------------------------------- calendar --
    // A reminder (a day and a time; it pops up when due) or a note (a day only); also public
    // holidays and linked calendars' events, which are shown but never saved or changed here.
    class CalendarItem
    {
        public DateTime When;   // the day, plus the time for a reminder
        public bool HasTime;    // a reminder; otherwise a note
        public string Text = "";
        public bool Done;       // a reminder that has popped up and been dismissed
        public DateTime Snooze; // not before this (Snooze 10 min); not saved, so a restart pops it up again
        public bool Showing;    // in the reminder popup right now
        public int Source;      // Mine, a public holiday, or an event from a linked calendar
        public const int Mine = 0, Holiday = 1, Linked = 2;
    }

    // Reminders and notes, kept in calendar.json beside the settings file.
    class CalendarStore
    {
        public readonly List<CalendarItem> Items = new List<CalendarItem>();
        public event Action Changed;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public static string FilePath { get { return Path.Combine(Settings.Folder, "calendar.json"); } }

        public static CalendarStore Load()
        {
            var store = new CalendarStore();
            store.Items.AddRange(ReadFile(FilePath));
            return store;
        }

        // The entries in a calendar.json (System Monitor's and Colors of Life's share the format).
        public static List<CalendarItem> ReadFile(string path)
        {
            var list = new List<CalendarItem>();
            try
            {
                if (!File.Exists(path)) return list;
                var rows = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path, System.Text.Encoding.UTF8)) as object[];
                if (rows == null) return list;
                foreach (var o in rows)
                {
                    var r = o as Dictionary<string, object>;
                    if (r == null) continue;
                    DateTime day, time;
                    string date = Str(r, "date"), at = Str(r, "time");
                    if (!DateTime.TryParseExact(date, "yyyy-MM-dd", Inv, DateTimeStyles.None, out day)) continue;
                    bool hasTime = DateTime.TryParseExact(at, "HH:mm", Inv, DateTimeStyles.None, out time);
                    object done;
                    list.Add(new CalendarItem
                    {
                        When = hasTime ? day.Add(time.TimeOfDay) : day,
                        HasTime = hasTime,
                        Text = Str(r, "text"),
                        Done = r.TryGetValue("done", out done) && done is bool && (bool)done,
                    });
                }
            }
            catch (Exception logEx) { Log.Error(logEx); } // unreadable or badly hand-edited: nothing rather than not start
            return list;
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }

        static string Key(CalendarItem i)
        {
            return i.When.ToString("yyyyMMddHHmm", Inv) + "|" + i.HasTime + "|" + Regex.Replace(i.Text.Trim(), @"\s+", " ").ToLowerInvariant();
        }

        // Adds the entries not already here; returns how many were added.
        public int Merge(List<CalendarItem> more)
        {
            var have = new HashSet<string>(Items.Select(Key));
            int added = 0;
            foreach (var i in more)
                if (have.Add(Key(i))) { Items.Add(i); added++; }
            return added;
        }

        // Saves (through a temporary file, so a crash never leaves half a calendar) and tells the widgets.
        public void Save()
        {
            if (!Settings.ReadOnly)
            {
                var rows = Items.OrderBy(i => i.When).Select(i => new Dictionary<string, object>
                {
                    { "date", i.When.ToString("yyyy-MM-dd", Inv) },
                    { "time", i.HasTime ? i.When.ToString("HH:mm", Inv) : "" },
                    { "text", i.Text },
                    { "done", i.Done },
                }).ToList();
                try
                {
                    Directory.CreateDirectory(Settings.Folder);
                    string tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(rows), System.Text.Encoding.UTF8);
                    if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                    else File.Move(tmp, FilePath);
                }
                catch (IOException logEx) { Log.Error(logEx); }
                catch (UnauthorizedAccessException logEx) { Log.Error(logEx); }
            }
            if (Changed != null) Changed();
        }

        // Public holidays and linked calendars' events, kept apart from the user's own and never saved.
        readonly Dictionary<int, List<CalendarItem>> extra = new Dictionary<int, List<CalendarItem>>();

        public void SetExtra(int source, List<CalendarItem> items)
        {
            foreach (var i in items) i.Source = source;
            extra[source] = items;
            if (Changed != null) Changed();
        }

        IEnumerable<CalendarItem> All { get { return extra.Values.Aggregate((IEnumerable<CalendarItem>)Items, (all, more) => all.Concat(more)); } }

        // A day's holidays first, then everything with a time by time, then the notes and all-day events.
        public List<CalendarItem> On(DateTime day)
        {
            return All.Where(i => i.When.Date == day.Date).OrderBy(i => i.Source == CalendarItem.Holiday ? 0 : i.HasTime ? 1 : 2).ThenBy(i => i.When).ToList();
        }

        public bool HasNotes(DateTime day) { return Items.Any(i => !i.HasTime && i.When.Date == day.Date); }
        public bool HasReminders(DateTime day) { return Items.Any(i => i.HasTime && i.When.Date == day.Date); }
        public bool Has(int source, DateTime day) { List<CalendarItem> l; return extra.TryGetValue(source, out l) && l.Any(i => i.When.Date == day.Date); }

        // Each kind's colour: amber reminders, green notes, violet holidays, blue linked events.
        public static readonly Color ReminderColor = Color.FromArgb(255, 170, 40), NoteColor = Color.FromArgb(60, 210, 110),
            HolidayColor = Color.FromArgb(185, 120, 255), LinkedColor = Color.FromArgb(70, 170, 255);

        public static Color ColorOf(CalendarItem i)
        {
            return i.Source == CalendarItem.Holiday ? HolidayColor : i.Source == CalendarItem.Linked ? LinkedColor : i.HasTime ? ReminderColor : NoteColor;
        }

        // The dots under a day in the month: one for each kind it has.
        public List<Color> Dots(DateTime day)
        {
            var dots = new List<Color>();
            if (Has(CalendarItem.Holiday, day)) dots.Add(HolidayColor);
            if (HasReminders(day)) dots.Add(ReminderColor);
            if (HasNotes(day)) dots.Add(NoteColor);
            if (Has(CalendarItem.Linked, day)) dots.Add(LinkedColor);
            return dots;
        }

        // The next of my reminders or a linked calendar's events still to come, or null.
        public CalendarItem Next(DateTime now)
        {
            return All.Where(i => i.HasTime && !i.Done && i.When > now && i.Source != CalendarItem.Holiday).OrderBy(i => i.When).FirstOrDefault();
        }

        // Reminders whose time has come (including any missed while the app was closed).
        public List<CalendarItem> Due(DateTime now)
        {
            return Items.Where(i => i.HasTime && !i.Done && !i.Showing && i.When <= now && i.Snooze <= now).OrderBy(i => i.When).ToList();
        }
    }

    // Public holidays from Nager.Date (date.nager.at: free, no account), a year at a time, kept on
    // disk so they're there offline. The nation's own and, given a province or state, that one's too.
    static class Holidays
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // Blocks; null when the country isn't covered or there's no connection and nothing saved.
        public static List<CalendarItem> Get(int year, string country, string region)
        {
            if (country.Length != 2) return null;
            string file = Path.Combine(Settings.Folder, "holidays", country + "-" + year + ".json"), text = null;
            try
            {
                if (File.Exists(file) && File.GetLastWriteTime(file) > DateTime.Now.AddDays(-30)) text = File.ReadAllText(file);
                else
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var req = (HttpWebRequest)WebRequest.Create("https://date.nager.at/api/v3/PublicHolidays/" + year + "/" + country);
                    req.Timeout = req.ReadWriteTimeout = 15000;
                    req.UserAgent = "PCManager/" + AppInfo.Version;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var reader = new StreamReader(resp.GetResponseStream(), System.Text.Encoding.UTF8))
                        text = resp.StatusCode == HttpStatusCode.OK ? reader.ReadToEnd() : "[]";
                    if (!Settings.ReadOnly)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(file));
                        File.WriteAllText(file, text);
                    }
                }
            }
            catch (Exception) { try { if (File.Exists(file)) text = File.ReadAllText(file); } catch (Exception logEx) { Log.Error(logEx); } }
            if (string.IsNullOrEmpty(text)) return null;
            object[] rows;
            try { rows = new JavaScriptSerializer().DeserializeObject(text) as object[]; }
            catch (Exception) { return null; }
            if (rows == null) return null;
            var list = new List<CalendarItem>();
            string sub = country + "-" + region;
            bool english = new[] { "CA", "US", "GB", "AU", "NZ", "IE" }.Contains(country);
            foreach (var o in rows)
            {
                var r = o as Dictionary<string, object>;
                if (r == null) continue;
                object g, counties;
                bool national = r.TryGetValue("global", out g) && g is bool && (bool)g;
                bool ours = r.TryGetValue("counties", out counties) && counties is object[] && ((object[])counties).Any(c => string.Equals(c as string, sub, StringComparison.OrdinalIgnoreCase));
                if (!national && !ours) continue;
                DateTime day;
                if (!DateTime.TryParseExact(r["date"] as string, "yyyy-MM-dd", Inv, DateTimeStyles.None, out day)) continue;
                // English-speaking countries' own names ("Boxing Day", not "St. Stephen's Day"); elsewhere the English one.
                string name = (english ? r["localName"] as string : null) ?? (r["name"] as string) ?? (r["localName"] as string) ?? "";
                if (list.Any(i => i.When == day && i.Text == name)) continue;
                list.Add(new CalendarItem { When = day, Text = name });
            }
            return list;
        }
    }

    // A calendar published as an iCal address (Google's "secret address in iCal format", Outlook's
    // published ICS link): its events from a while back to a year ahead, repeating ones spelled out.
    static class LinkedCalendar
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Download(string url)
        {
            url = url.Trim();
            if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url.Substring(9);
            return WeatherService.Get(url, 20000);
        }

        class Prop { public string Params = "", Value = ""; }

        public static List<CalendarItem> Parse(string ics, DateTime from, DateTime to)
        {
            var list = new List<CalendarItem>();
            // Long lines are folded onto the next with a leading space or tab.
            var lines = ics.Replace("\r\n", "\n").Replace("\n ", "").Replace("\n\t", "").Split('\n');
            var events = new List<Dictionary<string, List<Prop>>>();
            Dictionary<string, List<Prop>> ev = null;
            foreach (var raw in lines)
            {
                string line = raw.TrimEnd('\r');
                if (line == "BEGIN:VEVENT") { ev = new Dictionary<string, List<Prop>>(); continue; }
                if (line == "END:VEVENT") { if (ev != null) events.Add(ev); ev = null; continue; }
                if (ev == null) continue;
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string head = line.Substring(0, colon);
                int semi = head.IndexOf(';');
                string name = (semi < 0 ? head : head.Substring(0, semi)).ToUpperInvariant();
                List<Prop> props;
                if (!ev.TryGetValue(name, out props)) ev[name] = props = new List<Prop>();
                props.Add(new Prop { Params = semi < 0 ? "" : head.Substring(semi + 1), Value = line.Substring(colon + 1) });
            }

            Func<Dictionary<string, List<Prop>>, string, Prop> one = (e, n) => { List<Prop> p; return e.TryGetValue(n, out p) ? p[0] : null; };
            // Single changed instances of a repeating event replace that day's instance.
            var moved = new HashSet<string>();
            foreach (var e in events)
            {
                var rid = one(e, "RECURRENCE-ID");
                var uid = one(e, "UID");
                DateTime t; bool allDay;
                if (rid != null && uid != null && When(rid, out t, out allDay)) moved.Add(uid.Value + "|" + t.ToString("yyyyMMddHHmm", Inv));
            }
            foreach (var e in events)
            {
                if (list.Count > 5000) break;
                var status = one(e, "STATUS");
                if (status != null && status.Value.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
                var start = one(e, "DTSTART");
                DateTime first; bool allDay;
                if (start == null || !When(start, out first, out allDay)) continue;
                var summary = one(e, "SUMMARY");
                string text = summary == null ? "(No title)" : Unescape(summary.Value);
                var uid = one(e, "UID");
                var rule = one(e, "RRULE");
                var skip = new HashSet<string>();
                List<Prop> exdates;
                if (e.TryGetValue("EXDATE", out exdates))
                    foreach (var x in exdates)
                        foreach (var v in x.Value.Split(','))
                        {
                            DateTime t; bool ad;
                            if (When(new Prop { Params = x.Params, Value = v }, out t, out ad)) skip.Add(t.ToString("yyyyMMddHHmm", Inv));
                        }
                bool isMaster = one(e, "RECURRENCE-ID") == null;
                IEnumerable<DateTime> times;
                try { times = rule == null || !isMaster ? (IEnumerable<DateTime>)new[] { first } : Expand(first, rule.Value, from, to).ToList(); }
                catch (Exception) { times = new[] { first }; } // a rule we can't read: just the first time
                foreach (var t in times)
                {
                    if (t < from || t > to) continue;
                    string key = t.ToString("yyyyMMddHHmm", Inv);
                    if (skip.Contains(key) || isMaster && rule != null && uid != null && moved.Contains(uid.Value + "|" + key)) continue;
                    list.Add(new CalendarItem { When = allDay ? t.Date : t, HasTime = !allDay, Text = text });
                }
            }
            return list;
        }

        static string Unescape(string s)
        {
            return s.Replace("\\n", " ").Replace("\\N", " ").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\").Trim();
        }

        // A DTSTART-like value as local time: a date (all day), UTC ("...Z"), in a named zone, or floating.
        static bool When(Prop p, out DateTime t, out bool allDay)
        {
            string v = p.Value.Trim();
            allDay = v.Length == 8;
            if (allDay) return DateTime.TryParseExact(v, "yyyyMMdd", Inv, DateTimeStyles.None, out t);
            bool utc = v.EndsWith("Z");
            if (!DateTime.TryParseExact(v.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", Inv, DateTimeStyles.None, out t)) return false;
            if (utc) { t = DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime(); return true; }
            var m = Regex.Match(p.Params, "TZID=\"?([^;\":]+)");
            if (m.Success)
            {
                var zone = Zone(m.Groups[1].Value);
                if (zone != null) try { t = TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified), zone, TimeZoneInfo.Local); } catch (Exception logEx) { Log.Error(logEx); }
            }
            return true;
        }

        // A time zone by its Windows name, or the common IANA names calendars use.
        static TimeZoneInfo Zone(string id)
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (Exception logEx) { Log.Error(logEx); }
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "America/Toronto", "Eastern Standard Time" }, { "America/New_York", "Eastern Standard Time" }, { "America/Montreal", "Eastern Standard Time" },
                { "America/Detroit", "Eastern Standard Time" }, { "America/Chicago", "Central Standard Time" }, { "America/Winnipeg", "Central Standard Time" },
                { "America/Regina", "Canada Central Standard Time" }, { "America/Denver", "Mountain Standard Time" }, { "America/Edmonton", "Mountain Standard Time" },
                { "America/Phoenix", "US Mountain Standard Time" }, { "America/Los_Angeles", "Pacific Standard Time" }, { "America/Vancouver", "Pacific Standard Time" },
                { "America/Halifax", "Atlantic Standard Time" }, { "America/St_Johns", "Newfoundland Standard Time" }, { "Europe/London", "GMT Standard Time" },
                { "Europe/Paris", "Romance Standard Time" }, { "Europe/Berlin", "W. Europe Standard Time" }, { "Asia/Kolkata", "India Standard Time" },
                { "Asia/Calcutta", "India Standard Time" }, { "Asia/Dubai", "Arabian Standard Time" }, { "Asia/Karachi", "Pakistan Standard Time" },
                { "Asia/Tokyo", "Tokyo Standard Time" }, { "Australia/Sydney", "AUS Eastern Standard Time" }, { "UTC", "UTC" }, { "Etc/UTC", "UTC" }, { "Etc/GMT", "UTC" },
            };
            string win;
            if (map.TryGetValue(id, out win)) try { return TimeZoneInfo.FindSystemTimeZoneById(win); } catch (Exception logEx) { Log.Error(logEx); }
            return null;
        }

        static readonly string[] DayCodes = { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };

        // The times a repeating event happens, up to the end of the window (RRULE: daily, weekly,
        // monthly and yearly, with INTERVAL, COUNT, UNTIL, BYDAY and BYMONTHDAY).
        static IEnumerable<DateTime> Expand(DateTime first, string rule, DateTime from, DateTime to)
        {
            var parts = rule.Split(';').Select(x => x.Split('=')).Where(x => x.Length == 2).GroupBy(x => x[0].ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First()[1]);
            string freq; parts.TryGetValue("FREQ", out freq);
            int interval = parts.ContainsKey("INTERVAL") ? Math.Max(1, int.Parse(parts["INTERVAL"], Inv)) : 1;
            int count = parts.ContainsKey("COUNT") ? int.Parse(parts["COUNT"], Inv) : int.MaxValue;
            DateTime until = to;
            if (parts.ContainsKey("UNTIL"))
            {
                DateTime u; bool ad;
                if (When(new Prop { Value = parts["UNTIL"] }, out u, out ad)) until = ad ? u.AddDays(1).AddTicks(-1) : u;
            }
            var byday = parts.ContainsKey("BYDAY") ? parts["BYDAY"].Split(',') : new string[0];
            var bymonthday = parts.ContainsKey("BYMONTHDAY") ? parts["BYMONTHDAY"].Split(',').Select(x => int.Parse(x, Inv)).ToArray() : new int[0];
            var time = first.TimeOfDay;
            int made = 0;
            Func<DateTime, bool> keep = t => t >= first && t <= until && made < count;

            if (freq == "DAILY")
                for (var t = first; t <= until && made < count && t <= to; t = t.AddDays(interval)) { made++; yield return t; }
            else if (freq == "WEEKLY")
            {
                var days = byday.Length == 0 ? new[] { (int)first.DayOfWeek } : byday.Select(d => Array.IndexOf(DayCodes, d.Substring(d.Length - 2))).Where(d => d >= 0).OrderBy(d => (d + 6) % 7).ToArray();
                var week = first.Date.AddDays(-(((int)first.DayOfWeek + 6) % 7)); // Monday
                for (; week <= until && week <= to && made < count; week = week.AddDays(7 * interval))
                    foreach (int d in days)
                    {
                        var t = week.AddDays((d + 6) % 7) + time;
                        if (!keep(t)) continue;
                        made++;
                        yield return t;
                    }
            }
            else if (freq == "MONTHLY")
                for (var m = new DateTime(first.Year, first.Month, 1); m <= until && m <= to && made < count; m = m.AddMonths(interval))
                {
                    var hits = new List<DateTime>();
                    foreach (var d in byday)
                    {
                        int wd = Array.IndexOf(DayCodes, d.Substring(d.Length - 2));
                        int n; if (wd < 0 || !int.TryParse(d.Substring(0, d.Length - 2), out n)) continue;
                        var days = Enumerable.Range(1, DateTime.DaysInMonth(m.Year, m.Month)).Select(x => new DateTime(m.Year, m.Month, x)).Where(x => (int)x.DayOfWeek == wd).ToList();
                        int i = n > 0 ? n - 1 : days.Count + n;
                        if (i >= 0 && i < days.Count) hits.Add(days[i]);
                    }
                    foreach (int md in bymonthday.Length > 0 ? bymonthday : byday.Length == 0 ? new[] { first.Day } : new int[0])
                    {
                        int dim = DateTime.DaysInMonth(m.Year, m.Month), day = md > 0 ? md : dim + md + 1;
                        if (day >= 1 && day <= dim) hits.Add(new DateTime(m.Year, m.Month, day));
                    }
                    foreach (var h in hits.OrderBy(x => x))
                    {
                        var t = h + time;
                        if (!keep(t)) continue;
                        made++;
                        yield return t;
                    }
                }
            else if (freq == "YEARLY")
                for (int y = first.Year; y <= until.Year && y <= to.Year && made < count; y += interval)
                {
                    if (first.Month == 2 && first.Day == 29 && !DateTime.IsLeapYear(y)) continue;
                    var t = new DateTime(y, first.Month, first.Day) + time;
                    if (!keep(t)) continue;
                    made++;
                    yield return t;
                }
            else yield return first;
        }
    }

    // Quick add: "dentist fri 3pm", "call mom tomorrow", "rent oct 31", "gym in 2 days 6:30am" ->
    // the day, the time if any, and what's left as the text.
    static class QuickAdd
    {
        static readonly string[] Months = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };

        public static bool Parse(string input, DateTime now, out DateTime when, out bool hasTime, out string text)
        {
            when = now.Date; hasTime = false; text = "";
            var words = (input ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            var used = new bool[words.Count];
            DateTime? day = null;
            TimeSpan? time = null;
            Func<int, string> w = i => i >= 0 && i < words.Count ? words[i].ToLowerInvariant().Trim(',', '.') : "";
            Action<int> use = i => { if (i >= 0 && i < used.Length) used[i] = true; };
            // "at", "on" and "by" just before a day or time go with it.
            Action<int> joiner = i => { if (i > 0 && (w(i - 1) == "at" || w(i - 1) == "on" || w(i - 1) == "by" || w(i - 1) == "next")) use(i - 1); };

            for (int i = 0; i < words.Count; i++)
            {
                if (used[i]) continue;
                string s = w(i);
                TimeSpan t;
                int dow, n, mon;
                if (s == "today" || s == "tonight") { day = now.Date; use(i); if (s == "tonight" && time == null) time = TimeSpan.FromHours(20); }
                else if (s == "tomorrow" || s == "tmrw" || s == "tmr" || s == "tmw") { day = now.Date.AddDays(1); use(i); joiner(i); }
                else if ((dow = DayOfWeekFrom(s)) >= 0)
                {
                    int ahead = (dow - (int)now.DayOfWeek + 7) % 7;
                    day = now.Date.AddDays(ahead == 0 ? 7 : ahead); use(i); joiner(i); // the coming one; today's name means a week today
                }
                else if (s == "in" && int.TryParse(w(i + 1), out n) && (w(i + 2).StartsWith("day") || w(i + 2).StartsWith("week")))
                {
                    day = now.Date.AddDays(w(i + 2).StartsWith("week") ? 7 * n : n); use(i); use(i + 1); use(i + 2);
                }
                else if ((mon = MonthFrom(s)) >= 0 && DayNumber(w(i + 1), out n)) { day = DateIn(now, mon, n); use(i); use(i + 1); joiner(i); }
                else if (DayNumber(s, out n) && (mon = MonthFrom(w(i + 1))) >= 0) { day = DateIn(now, mon, n); use(i); use(i + 1); joiner(i); }
                else if (Regex.IsMatch(s, @"^\d{4}-\d{1,2}-\d{1,2}$"))
                {
                    DateTime d;
                    if (DateTime.TryParseExact(s, new[] { "yyyy-M-d" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) { day = d; use(i); joiner(i); }
                }
                else if (Regex.IsMatch(s, @"^\d{1,2}/\d{1,2}$"))
                {
                    DateTime d;
                    if (DateTime.TryParse(s + "/" + now.Year, CultureInfo.CurrentCulture, DateTimeStyles.None, out d)) { day = d < now.Date ? d.AddYears(1) : d; use(i); joiner(i); }
                }
                else if (s == "noon") { time = TimeSpan.FromHours(12); use(i); joiner(i); }
                else if (s == "midnight") { time = new TimeSpan(23, 59, 0); use(i); joiner(i); }
                else if (s == "morning") { time = TimeSpan.FromHours(9); use(i); joiner(i); }
                else if (s == "afternoon") { time = TimeSpan.FromHours(14); use(i); joiner(i); }
                else if (s == "evening") { time = TimeSpan.FromHours(19); use(i); joiner(i); }
                else
                {
                    bool bare;
                    if (!TimeFrom(s, w(i + 1), out t, out n, out bare) || bare && w(i - 1) != "at") continue;
                    time = t; use(i); if (n == 2) use(i + 1); joiner(i);
                }
            }
            text = string.Join(" ", words.Where((x, i) => !used[i])).Trim();
            if (text.Length == 0) return false;
            var date = day ?? now.Date;
            if (time != null && day == null && date + time.Value <= now) date = date.AddDays(1); // that time's gone today, so tomorrow
            hasTime = time != null;
            when = hasTime ? date + time.Value : date;
            return true;
        }

        static int DayOfWeekFrom(string s)
        {
            string[] names = { "sun", "mon", "tue", "wed", "thu", "fri", "sat" };
            if (s.Length < 3) return -1;
            for (int i = 0; i < 7; i++)
                if (s.StartsWith(names[i]) && CultureInfo.InvariantCulture.DateTimeFormat.DayNames[i].ToLowerInvariant().StartsWith(s.TrimEnd('s'))) return i;
            return -1;
        }

        static int MonthFrom(string s)
        {
            if (s.Length < 3) return -1;
            for (int i = 0; i < 12; i++)
                if (s.StartsWith(Months[i]) && CultureInfo.InvariantCulture.DateTimeFormat.MonthNames[i].ToLowerInvariant().StartsWith(s.TrimEnd('.'))) return i + 1;
            return -1;
        }

        // "5", "5th", "21st".
        static bool DayNumber(string s, out int n)
        {
            var m = Regex.Match(s, @"^(\d{1,2})(st|nd|rd|th)?$");
            n = m.Success ? int.Parse(m.Groups[1].Value) : 0;
            return m.Success && n >= 1 && n <= 31;
        }

        // The next such date from today (this year, or next once it's gone).
        static DateTime DateIn(DateTime now, int month, int day)
        {
            day = Math.Min(day, DateTime.DaysInMonth(now.Year, month));
            var d = new DateTime(now.Year, month, day);
            return d < now.Date ? d.AddYears(1) : d;
        }

        // "3pm", "3:30pm", "15:00", "3 pm" (taking the next word too: words is 2), or a bare hour
        // ("3": bare, which counts only after "at"; an hour before 8 is the afternoon).
        static bool TimeFrom(string s, string next, out TimeSpan t, out int words, out bool bare)
        {
            t = TimeSpan.Zero; words = 1; bare = false;
            var m = Regex.Match(s, @"^(\d{1,2})(?::(\d{2}))?(am|pm|a|p)?$");
            if (!m.Success) return false;
            int h = int.Parse(m.Groups[1].Value), min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
            string ampm = m.Groups[3].Value;
            if (ampm.Length == 0 && (next == "am" || next == "pm")) { ampm = next; words = 2; }
            bare = ampm.Length == 0 && !m.Groups[2].Success;
            if (ampm.StartsWith("p") && h < 12) h += 12;
            else if (ampm.StartsWith("a") && h == 12) h = 0;
            else if (ampm.Length == 0 && h < 8 && h > 0) h += 12;
            if (h > 23 || min > 59) return false;
            t = new TimeSpan(h, min, 0);
            return true;
        }
    }
}
