// PC Manager - Speakers: captures everything the PC plays (WASAPI loopback) as 48 kHz 16-bit stereo PCM.
// Hand-written COM interop (no NAudio / NuGet). The capture thread owns every COM object it creates.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace PCManager
{
    static class CastLog
    {
        static readonly object gate = new object();
        static readonly string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PCManager-cast.log");

        public static void Write(string text)
        {
            try
            {
                lock (gate)
                {
                    var fi = new System.IO.FileInfo(path);
                    if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                    System.IO.File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") + " " + text + "\r\n");
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
        }
    }

    /// Captures the Windows default output ("what you hear") and raises <see cref="Pcm"/> with 48 kHz 16-bit stereo.
    /// While the PC is silent WASAPI delivers nothing, so the engine adds silence itself to keep the stream ticking.
    sealed class Loopback : IDisposable
    {
        public const int OutRate = 48000;
        public const int BytesPerSecond = OutRate * 4;

        /// New PCM; the buffer is reused, so copy what you keep. Raised on the capture thread.
        public event Action<byte[], int> Pcm;

        Thread thread;
        volatile bool running;
        float peak;

        public string DeviceName { get; private set; }

        public void Start()
        {
            if (running) return;
            running = true;
            thread = new Thread(Run) { IsBackground = true, Name = "PCM loopback" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        public void Stop()
        {
            running = false;
            var t = thread;
            thread = null;
            if (t != null && !t.Join(3000)) CastLog.Write("loopback thread did not stop in time");
        }

        public void Dispose() { Stop(); }

        /// Loudest sample since the last call (0..1).
        public float TakePeak() { return Interlocked.Exchange(ref peak, 0f); }

        // ---------- capture thread ----------

        void Run()
        {
            while (running)
            {
                try { CaptureOnce(); }
                catch (Exception ex) { CastLog.Write("loopback: " + ex.Message); }
                for (int i = 0; i < 15 && running; i++) Thread.Sleep(100); // pause before reopening
            }
        }

        // Opens the current default output and pumps it until stopped, the device goes away or the default changes.
        void CaptureOnce()
        {
            var en = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorClsid));
            IMMDevice device = null;
            IAudioClient client = null;
            IAudioCaptureClient cap = null;
            IntPtr fmt = IntPtr.Zero;
            try
            {
                Check(en.GetDefaultAudioEndpoint(0 /*render*/, 1 /*multimedia*/, out device));
                string id;
                Check(device.GetId(out id));
                DeviceName = id;

                Guid iidClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
                object o;
                Check(device.Activate(ref iidClient, 23, IntPtr.Zero, out o));
                client = (IAudioClient)o;
                Check(client.GetMixFormat(out fmt));

                int tag = Marshal.ReadInt16(fmt, 0);
                int channels = Marshal.ReadInt16(fmt, 2);
                int rate = Marshal.ReadInt32(fmt, 4);
                int bits = Marshal.ReadInt16(fmt, 14);
                bool isFloat = tag == 3;
                if (tag == unchecked((short)0xFFFE) && Marshal.ReadInt16(fmt, 16) >= 22)
                    isFloat = Marshal.ReadInt32(fmt, 24) == 3; // WAVEFORMATEXTENSIBLE sub-format 0x00000003 = IEEE float
                if (channels < 1 || rate < 8000) throw new InvalidOperationException("unusable output format");

                Guid session = Guid.Empty;
                // shared mode, loopback flag, 200 ms buffer
                Check(client.Initialize(0, 0x00020000, 2000000L, 0L, fmt, ref session));
                Guid iidCap = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
                Check(client.GetService(ref iidCap, out o));
                cap = (IAudioCaptureClient)o;
                Check(client.Start());
                CastLog.Write("loopback open: " + channels + " ch, " + rate + " Hz, " + bits + " bit" + (isFloat ? " float" : "") + ", device " + id);

                Pump(en, id, client, cap, channels, rate, bits, isFloat);
            }
            finally
            {
                if (client != null) { try { client.Stop(); } catch (Exception logEx) { Log.Error(logEx); } }
                if (fmt != IntPtr.Zero) Marshal.FreeCoTaskMem(fmt);
                Release(cap); Release(client); Release(device); Release(en);
            }
        }

        static void Release(object com) { if (com != null) { try { Marshal.ReleaseComObject(com); } catch (Exception logEx) { Log.Error(logEx); } } }

        static void Check(int hr)
        {
            if (hr < 0) throw new COMException("WASAPI error 0x" + hr.ToString("X8"), hr);
        }

        void Pump(IMMDeviceEnumerator en, string deviceId, IAudioClient client, IAudioCaptureClient cap,
                  int channels, int rate, int bits, bool isFloat)
        {
            int frameBytes = channels * (bits / 8);
            int bytesPer = bits / 8;
            double step = rate / (double)OutRate;
            bool resample = rate != OutRate;
            float[] stereo = new float[0], rsrc = new float[0];
            byte[] pcm = new byte[0];
            float carryL = 0, carryR = 0;
            double pos = 0;
            var clock = Stopwatch.StartNew();
            long framesOut = 0;
            long nextDeviceCheck = Environment.TickCount + 1000;

            while (running)
            {
                bool got = false;
                for (;;)
                {
                    uint next;
                    int hr = cap.GetNextPacketSize(out next);
                    Check(hr);
                    if (next == 0) break;
                    IntPtr data; uint frames, flags; ulong devPos, qpc;
                    Check(cap.GetBuffer(out data, out frames, out flags, out devPos, out qpc));
                    int n = (int)frames;
                    bool silent = (flags & 2) != 0;
                    if (stereo.Length < n * 2) stereo = new float[n * 2];
                    if (n > 0)
                    {
                        if (silent) Array.Clear(stereo, 0, n * 2);
                        else
                        {
                            byte[] raw = new byte[n * frameBytes];
                            Marshal.Copy(data, raw, 0, raw.Length);
                            Downmix(raw, n, channels, bytesPer, isFloat, stereo);
                        }
                    }
                    Check(cap.ReleaseBuffer(frames));
                    if (n == 0) continue;
                    got = true;

                    float[] src = stereo;
                    int outFrames = n;
                    if (resample)
                    {
                        int m = n + 1; // previous last frame + this packet
                        if (rsrc.Length < m * 2) rsrc = new float[m * 2];
                        rsrc[0] = carryL; rsrc[1] = carryR;
                        Array.Copy(stereo, 0, rsrc, 2, n * 2);
                        int max = (int)(m / step) + 2;
                        if (pcm.Length < max * 4) pcm = new byte[max * 4];
                        outFrames = 0;
                        float[] tmp = new float[max * 2];
                        while ((int)pos + 1 <= m - 1)
                        {
                            int i = (int)pos;
                            float f = (float)(pos - i);
                            tmp[outFrames * 2] = rsrc[i * 2] * (1 - f) + rsrc[(i + 1) * 2] * f;
                            tmp[outFrames * 2 + 1] = rsrc[i * 2 + 1] * (1 - f) + rsrc[(i + 1) * 2 + 1] * f;
                            outFrames++;
                            pos += step;
                        }
                        pos -= (m - 1);
                        carryL = rsrc[(m - 1) * 2]; carryR = rsrc[(m - 1) * 2 + 1];
                        src = tmp;
                    }
                    Emit(src, outFrames, ref pcm);
                    framesOut += outFrames;
                }

                // Nothing arrived: the PC is silent. Keep the stream running at real time with zeros.
                long due = (long)(clock.Elapsed.TotalSeconds * OutRate) - framesOut;
                if (!got && due > OutRate / 33)
                {
                    int n = (int)Math.Min(due, OutRate / 5);
                    if (stereo.Length < n * 2) stereo = new float[n * 2];
                    Array.Clear(stereo, 0, n * 2);
                    Emit(stereo, n, ref pcm);
                    framesOut += n;
                }
                else if (due < -OutRate) { clock.Restart(); framesOut = 0; } // device clock ran ahead: rebase

                if (Environment.TickCount - nextDeviceCheck > 0)
                {
                    nextDeviceCheck = Environment.TickCount + 1000;
                    IMMDevice cur;
                    if (en.GetDefaultAudioEndpoint(0, 1, out cur) >= 0 && cur != null)
                    {
                        string curId; cur.GetId(out curId);
                        Release(cur);
                        if (curId != deviceId) { CastLog.Write("default output changed, reopening"); return; }
                    }
                }
                Thread.Sleep(8);
            }
        }

        void Emit(float[] src, int frames, ref byte[] pcm)
        {
            int bytes = frames * 4;
            if (pcm.Length < bytes) pcm = new byte[bytes];
            float pk = 0;
            for (int i = 0; i < frames * 2; i++)
            {
                float v = src[i];
                if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                float a = v < 0 ? -v : v;
                if (a > pk) pk = a;
                short s = (short)(v * 32767f);
                pcm[i * 2] = (byte)s;
                pcm[i * 2 + 1] = (byte)(s >> 8);
            }
            if (pk > peak) peak = pk;
            var h = Pcm;
            if (h != null) h(pcm, bytes);
        }

        static void Downmix(byte[] b, int frames, int ch, int bytes, bool isFloat, float[] stereo)
        {
            int frameBytes = ch * bytes;
            for (int f = 0, o = 0; f < frames; f++)
            {
                int p = f * frameBytes;
                float l = Sample(b, p, bytes, isFloat), r = ch > 1 ? Sample(b, p + bytes, bytes, isFloat) : l;
                if (ch > 2) { float c = Sample(b, p + 2 * bytes, bytes, isFloat) * 0.707f; l += c; r += c; }
                if (ch >= 6) { l += Sample(b, p + 4 * bytes, bytes, isFloat) * 0.707f; r += Sample(b, p + 5 * bytes, bytes, isFloat) * 0.707f; }
                if (ch >= 8) { l += Sample(b, p + 6 * bytes, bytes, isFloat) * 0.707f; r += Sample(b, p + 7 * bytes, bytes, isFloat) * 0.707f; }
                stereo[o++] = l;
                stereo[o++] = r;
            }
        }

        static float Sample(byte[] b, int p, int bytes, bool isFloat)
        {
            if (isFloat) return bytes == 8 ? (float)BitConverter.ToDouble(b, p) : BitConverter.ToSingle(b, p);
            switch (bytes)
            {
                case 2: return BitConverter.ToInt16(b, p) / 32768f;
                case 3: return (b[p] | b[p + 1] << 8 | (sbyte)b[p + 2] << 16) / 8388608f;
                case 4: return BitConverter.ToInt32(b, p) / 2147483648f;
                default: return (b[p] - 128) / 128f;
            }
        }

        // ---------- COM ----------

        // Created by CLSID, not a [ComImport] class: two such classes with one CLSID in the exe break each other.
        static readonly Guid EnumeratorClsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IntPtr props);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, ref Guid sessionGuid);
            [PreserveSig] int GetBufferSize(out uint frames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out uint padding);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
            [PreserveSig] int GetMixFormat(out IntPtr format);
            [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minPeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr handle);
            [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
            [PreserveSig] int ReleaseBuffer(uint frames);
            [PreserveSig] int GetNextPacketSize(out uint frames);
        }
    }
}
