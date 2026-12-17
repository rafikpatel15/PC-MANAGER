using System;
using System.IO;
using System.IO.Pipes;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using PCManager.Downloads;

// The browser relay. The browser starts it (native messaging) and talks to it over stdin/stdout:
// each message is a 4-byte length followed by UTF-8 JSON. It connects to PC Manager's pipe,
// starting PC Manager first if it isn't running, and copies messages both ways: browser to app
// one JSON per line, app to browser framed again. It exits when either side goes away; the app
// and its downloads carry on.
static class Program
{
    static readonly object outLock = new object();
    static Stream stdout;

    static int Main(string[] args)
    {
        var stdin = Console.OpenStandardInput();
        stdout = Console.OpenStandardOutput();

        var pipe = Connect();
        if (pipe == null && File.Exists(AppPaths.ExitedFlag))
        {
            Send("{\"type\":\"exited\"}"); // the user chose Exit: leave it closed
            return 0;
        }
        if (pipe == null)
        {
            Send("{\"type\":\"error\",\"message\":\"PC Manager could not be started\"}");
            return 1;
        }

        var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        var reader = new StreamReader(pipe, new UTF8Encoding(false));
        new Thread(() =>
        {
            try
            {
                string line;
                while ((line = reader.ReadLine()) != null) Send(line);
            }
            catch (Exception) { }
            Environment.Exit(0); // the app closed
        }) { IsBackground = true }.Start();

        try
        {
            string msg;
            while ((msg = Receive(stdin)) != null) writer.WriteLine(msg.Replace("\r", "").Replace("\n", ""));
        }
        catch (Exception) { }
        return 0; // the browser closed the port
    }

    // ---- Native messaging framing ----

    static string Receive(Stream s)
    {
        var len = new byte[4];
        if (!ReadAll(s, len)) return null;
        int n = BitConverter.ToInt32(len, 0);
        if (n <= 0 || n > 64 << 20) return null;
        var buf = new byte[n];
        return ReadAll(s, buf) ? Encoding.UTF8.GetString(buf) : null;
    }

    static bool ReadAll(Stream s, byte[] buf)
    {
        int got = 0;
        while (got < buf.Length)
        {
            int r = s.Read(buf, got, buf.Length - got);
            if (r <= 0) return false;
            got += r;
        }
        return true;
    }

    static void Send(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        lock (outLock)
        {
            stdout.Write(BitConverter.GetBytes(bytes.Length), 0, 4);
            stdout.Write(bytes, 0, bytes.Length);
            stdout.Flush();
        }
    }

    // ---- Reaching the app ----

    static NamedPipeClientStream Connect()
    {
        var pipe = TryConnect(300);
        if (pipe != null || File.Exists(AppPaths.ExitedFlag)) return pipe;
        StartApp();
        var until = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < until)
        {
            pipe = TryConnect(500);
            if (pipe != null) return pipe;
            Thread.Sleep(200);
        }
        return null;
    }

    static NamedPipeClientStream TryConnect(int ms)
    {
        var p = new NamedPipeClientStream(".", AppPaths.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { p.Connect(ms); if (IsOurApp(p)) return p; p.Dispose(); return null; }
        catch (Exception) { p.Dispose(); return null; }
    }

    // The browser's cookies travel over this pipe, so only the PCManager.exe installed beside this relay
    // may be on the other end: another program that created the pipe first is refused.
    static bool IsOurApp(NamedPipeClientStream p)
    {
        try
        {
            uint pid;
            if (!GetNamedPipeServerProcessId(p.SafePipeHandle.DangerousGetHandle(), out pid)) return false;
            using (var proc = System.Diagnostics.Process.GetProcessById((int)pid))
            {
                var theirs = Path.GetFullPath(proc.MainModule.FileName);
                var ours = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PCManager.exe"));
                return string.Equals(theirs, ours, StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (Exception) { return false; }
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverPid);

    // Starts PC Manager hidden in the tray. The browser runs this relay inside a job that may end
    // its processes when the browser closes, so the app is started outside it: by breaking away from
    // the job, or else through WMI, whose processes don't belong to the browser at all.
    static void StartApp()
    {
        var exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PCManager.exe");
        if (!File.Exists(exe)) return;
        var cmd = Quote(exe) + " --tray";
        if (!AppPaths.IsDefault) cmd += " " + Quote("--profile=" + AppPaths.Data);
        foreach (var name in new[] { "PCMANAGER_TEST_CAPTURE", "PCMANAGER_TEST_SHOTS" })
        {
            var v = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(v)) cmd += " " + Quote("--" + name.Substring(13).ToLowerInvariant().Replace('_', '-') + "=" + v);
        }
        if (StartBreakaway(cmd, Path.GetDirectoryName(exe))) return;
        try
        {
            using (var cls = new ManagementClass("Win32_Process"))
            {
                var inParams = cls.GetMethodParameters("Create");
                inParams["CommandLine"] = cmd;
                inParams["CurrentDirectory"] = Path.GetDirectoryName(exe);
                cls.InvokeMethod("Create", inParams, null);
            }
        }
        catch (Exception) { }
    }

    static string Quote(string s) => "\"" + s + "\"";

    static bool StartBreakaway(string cmd, string dir)
    {
        const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000, DETACHED_PROCESS = 0x00000008, CREATE_NEW_PROCESS_GROUP = 0x00000200;
        var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
        bool inJob = IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out bool result) && result;
        uint flags = DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP | (inJob ? CREATE_BREAKAWAY_FROM_JOB : 0);
        if (!CreateProcess(null, new StringBuilder(cmd), IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, dir, ref si, out var pi))
            return false; // the job doesn't allow breaking away
        CloseHandle(pi.hProcess);
        CloseHandle(pi.hThread);
        return true;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
                                     IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
}
