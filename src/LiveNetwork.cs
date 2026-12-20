// PC Manager - Network monitor: a live graph of download and upload (the last two minutes), and which
// apps are online now: their open connections, the ports they listen on and who they talk to
// (names looked up in the background). Connections come from GetExtendedTcpTable (IPv4 and IPv6);
// Windows doesn't tell each app's share of the speed without administrator tracing, so speeds are for the PC.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PCManager
{
    sealed class NetConn
    {
        public int Pid, LocalPort, RemotePort;
        public bool Listening, Open;
        public IPAddress Remote;
    }

    sealed class NetApp
    {
        public string Key, Name, Path = "";
        public int Open, Listening;
        public List<int> Ports = new List<int>();
        public Dictionary<string, int> Remotes = new Dictionary<string, int>();
    }

    static class NetConns
    {
        [DllImport("iphlpapi.dll")]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int tableClass, uint reserved);
        const int AF_INET = 2, AF_INET6 = 23, TCP_TABLE_OWNER_PID_ALL = 5, Listen = 2, Established = 5;

        static int Port(uint p) { return (int)(((p & 0xFF) << 8) | ((p >> 8) & 0xFF)); }

        public static List<NetConn> Tcp()
        {
            var all = new List<NetConn>();
            Read(AF_INET, all);
            Read(AF_INET6, all);
            return all;
        }

        static void Read(int family, List<NetConn> into)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, TCP_TABLE_OWNER_PID_ALL, 0);
            for (int attempt = 0; attempt < 3 && size > 0; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    uint r = GetExtendedTcpTable(buf, ref size, false, family, TCP_TABLE_OWNER_PID_ALL, 0);
                    if (r == 122) continue; // the table grew: try again with the new size
                    if (r != 0) { Log.Info("Network monitor: GetExtendedTcpTable " + r); return; }
                    int n = Marshal.ReadInt32(buf);
                    int rowSize = family == AF_INET ? 24 : 56;
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr row = buf + 4 + i * rowSize;
                        var c = new NetConn();
                        int state;
                        if (family == AF_INET)
                        {
                            state = Marshal.ReadInt32(row);
                            c.LocalPort = Port((uint)Marshal.ReadInt32(row, 8));
                            c.Remote = new IPAddress((uint)Marshal.ReadInt32(row, 12));
                            c.RemotePort = Port((uint)Marshal.ReadInt32(row, 16));
                            c.Pid = Marshal.ReadInt32(row, 20);
                        }
                        else
                        {
                            var addr = new byte[16];
                            c.LocalPort = Port((uint)Marshal.ReadInt32(row, 20));
                            Marshal.Copy(row + 24, addr, 0, 16);
                            c.Remote = new IPAddress(addr);
                            c.RemotePort = Port((uint)Marshal.ReadInt32(row, 44));
                            state = Marshal.ReadInt32(row, 48);
                            c.Pid = Marshal.ReadInt32(row, 52);
                            if (c.Remote.IsIPv4MappedToIPv6) c.Remote = c.Remote.MapToIPv4();
                        }
                        c.Listening = state == Listen;
                        c.Open = state == Established;
                        if (c.Listening || c.Open) into.Add(c);
                    }
                    return;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }

        public static bool IsLocal(IPAddress a)
        {
            if (IPAddress.IsLoopback(a) || a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any)) return true;
            return false;
        }

        public static bool IsLan(IPAddress a)
        {
            if (a.AddressFamily == AddressFamily.InterNetworkV6) return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || (a.GetAddressBytes()[0] & 0xFE) == 0xFC;
            var b = a.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        }

        // ---- which app owns a process id ----
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

        static readonly Dictionary<int, Tuple<string, string>> owners = new Dictionary<int, Tuple<string, string>>();
        static readonly Dictionary<string, string> friendly = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // (name to show, exe path) for a process; cached until the process ends.
        public static Tuple<string, string> Owner(int pid, HashSet<int> alive)
        {
            foreach (var gone in owners.Keys.Where(k => !alive.Contains(k)).ToList()) owners.Remove(gone);
            Tuple<string, string> o;
            if (owners.TryGetValue(pid, out o)) return o;
            string path = "";
            if (pid == 4 || pid == 0) o = Tuple.Create("Windows (System)", "");
            else
            {
                IntPtr h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
                if (h != IntPtr.Zero)
                {
                    try { var sb = new StringBuilder(1024); int n = sb.Capacity; if (QueryFullProcessImageName(h, 0, sb, ref n)) path = sb.ToString(); }
                    finally { CloseHandle(h); }
                }
                string name;
                if (path.Length == 0)
                {
                    try { using (var p = Process.GetProcessById(pid)) name = p.ProcessName; }
                    catch (ArgumentException) { name = "Ended app"; }
                    catch (InvalidOperationException) { name = "Ended app"; }
                    if (name == "svchost") name = "Windows services";
                }
                else if (!friendly.TryGetValue(path, out name))
                {
                    try { name = FileVersionInfo.GetVersionInfo(path).FileDescription; } catch (Exception ex) { Log.Error(ex); }
                    string exe = System.IO.Path.GetFileNameWithoutExtension(path);
                    if (exe.Equals("svchost", StringComparison.OrdinalIgnoreCase)) name = "Windows services";
                    if (string.IsNullOrWhiteSpace(name) || name.Length > 48) name = exe;
                    friendly[path] = name = name.Trim();
                }
                o = Tuple.Create(name, path);
            }
            owners[pid] = o;
            return o;
        }

        // ---- host names, looked up in the background ----
        static readonly Dictionary<string, string> names = new Dictionary<string, string>();
        static int lookups;

        public static string Name(IPAddress a)
        {
            string key = a.ToString(), n;
            lock (names)
            {
                if (names.TryGetValue(key, out n)) return n ?? key;
                if (IsLan(a)) { names[key] = key + " (home network)"; return names[key]; }
                if (lookups >= 6) return key;
                names[key] = null;
                lookups++;
            }
            Task.Run(async () =>
            {
                string got = null;
                try
                {
                    var t = Dns.GetHostEntryAsync(a);
                    if (await Task.WhenAny(t, Task.Delay(4000)) == t && t.Status == TaskStatus.RanToCompletion && !string.IsNullOrEmpty(t.Result.HostName) && t.Result.HostName != key)
                        got = Short(t.Result.HostName);
                }
                catch (SocketException) { got = null; } // no name for this address: the number stays
                catch (Exception ex) { Log.Error(ex); }
                lock (names) { names[key] = got ?? key; lookups--; }
            });
            return key;
        }

        // "lhr48s27-in-f14.1e100.net" -> "1e100.net (Google)"; keeps the last two or three parts.
        static string Short(string host)
        {
            var p = host.TrimEnd('.').Split('.');
            int keep = p.Length >= 3 && p[p.Length - 2].Length <= 3 && p[p.Length - 1].Length == 2 ? 3 : 2; // co.uk, com.au
            string s = string.Join(".", p.Skip(Math.Max(0, p.Length - keep)));
            if (s == "1e100.net") s += " (Google)";
            return s;
        }

        // Groups the connections by app.
        public static List<NetApp> ByApp(List<NetConn> conns)
        {
            var alive = new HashSet<int>(conns.Select(c => c.Pid));
            var apps = new Dictionary<string, NetApp>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in conns)
            {
                if (c.Open && IsLocal(c.Remote)) continue; // the app talking to itself or another app on this PC
                var o = Owner(c.Pid, alive);
                string key = o.Item2.Length > 0 ? o.Item2 : o.Item1;
                NetApp a;
                if (!apps.TryGetValue(key, out a)) apps[key] = a = new NetApp { Key = key, Name = o.Item1, Path = o.Item2 };
                if (c.Listening) { a.Listening++; if (!a.Ports.Contains(c.LocalPort)) a.Ports.Add(c.LocalPort); continue; }
                a.Open++;
                string who = Name(c.Remote);
                int k; a.Remotes.TryGetValue(who, out k); a.Remotes[who] = k + 1;
            }
            return apps.Values.ToList();
        }
    }

    sealed class NetMonitorWindow : Form
    {
        static NetMonitorWindow instance;
        readonly NetworkMonitor net = new NetworkMonitor();
        readonly List<double> down = new List<double>(), up = new List<double>();
        readonly Panel graph = new Panel { Dock = DockStyle.Top, Height = 190, BackColor = Theme.Card };
        readonly ListView list = Ui.List("App", "Connections", "Listening on", "Talking to");
        readonly Button pause = Ui.Btn("Pause", 80), folder = Ui.Btn("Open folder", 100);
        readonly CheckBox online = new CheckBox { Text = "Only apps online now", Checked = true, AutoSize = true, ForeColor = Theme.Text, BackColor = Theme.Panel, Margin = new Padding(12, 9, 3, 0) };
        readonly Label adapter = Ui.Text("", true), footer = Ui.Text("", true);
        readonly Timer timer = new Timer { Interval = 1000 };
        readonly Dictionary<string, ListViewItem> rows = new Dictionary<string, ListViewItem>();
        long totalDown, totalUp;
        int ticks;
        bool reading;
        const int Span = 120;

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new NetMonitorWindow();
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
        }

        NetMonitorWindow()
        {
            Text = "Network monitor - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(900, 600);
            MinimumSize = new Size(680, 440);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
            var bar = Ui.Bar();
            bar.Controls.AddRange(new Control[] { pause, folder, online, adapter });
            adapter.Margin = new Padding(16, 9, 3, 0);
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 30, BackColor = Theme.Panel };
            footer.Location = new Point(14, 6);
            foot.Controls.Add(footer);
            list.MultiSelect = false;
            var graphBox = Ui.Box(graph, Ui.HCyan);
            graphBox.Dock = DockStyle.Top; graphBox.Height = 210;
            Controls.Add(Ui.Box(list, Ui.HBlue)); Controls.Add(graphBox); Controls.Add(foot); Controls.Add(bar);
            Ui.Fit(list, 220, 100, 170, 380);
            typeof(Panel).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(graph, true, null);
            graph.Paint += DrawGraph;

            pause.Click += delegate { if (timer.Enabled) { timer.Stop(); pause.Text = "Resume"; } else { timer.Start(); pause.Text = "Pause"; } };
            folder.Click += delegate
            {
                var a = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as NetApp : null;
                if (a == null || a.Path.Length == 0) { footer.Text = "Pick an app with a known file first."; return; }
                try { Process.Start("explorer.exe", "/select,\"" + a.Path + "\""); } catch (Exception ex) { Log.Error(ex); }
            };
            online.CheckedChanged += delegate { rows.Clear(); list.Items.Clear(); ReadConnections(); };
            timer.Tick += delegate { Tick(); };
            FormClosed += delegate { timer.Dispose(); };
            net.Sample("");
            timer.Start();
            ReadConnections();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        void Tick()
        {
            net.Sample("");
            down.Add(net.Down); up.Add(net.Up);
            if (down.Count > Span) { down.RemoveAt(0); up.RemoveAt(0); }
            totalDown += Math.Max(0, net.DeltaDown); totalUp += Math.Max(0, net.DeltaUp);
            adapter.Text = net.Connected ? net.AdapterName + (net.Ip.Length > 0 ? "  ·  " + net.Ip : "") : "Not connected";
            graph.Invalidate();
            if (++ticks % 2 == 0) ReadConnections();
        }

        void ReadConnections()
        {
            if (reading) return;
            reading = true;
            Task.Run(() => NetConns.ByApp(NetConns.Tcp())).ContinueWith(t =>
            {
                if (IsDisposed) return;
                try { BeginInvoke((Action)(() => { reading = false; if (t.Exception != null) Log.Error(t.Exception); else ShowApps(t.Result); })); }
                catch (InvalidOperationException ex) { Log.Error(ex); }
            });
        }

        // Updates the rows in place (no flicker); the order is set when apps come or go.
        void ShowApps(List<NetApp> apps)
        {
            if (online.Checked) apps = apps.Where(a => a.Open > 0).ToList();
            apps = apps.OrderByDescending(a => a.Open).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            bool same = apps.Count == rows.Count && apps.All(a => rows.ContainsKey(a.Key));
            if (!same)
            {
                string sel = list.SelectedItems.Count > 0 ? ((NetApp)list.SelectedItems[0].Tag).Key : null;
                list.BeginUpdate();
                list.Items.Clear(); rows.Clear();
                foreach (var a in apps)
                {
                    var it = new ListViewItem(new[] { "", "", "", "" }) { Tag = a };
                    rows[a.Key] = it;
                    list.Items.Add(it);
                }
                if (sel != null && rows.ContainsKey(sel)) rows[sel].Selected = true;
                list.EndUpdate();
            }
            foreach (var a in apps)
            {
                var it = rows[a.Key];
                it.Tag = a;
                Set(it, 0, a.Name);
                Set(it, 1, a.Open > 0 ? a.Open.ToString() : "");
                Set(it, 2, a.Ports.Count == 0 ? "" : string.Join(", ", a.Ports.OrderBy(p => p).Take(4)) + (a.Ports.Count > 4 ? " +" + (a.Ports.Count - 4) : ""));
                var who = a.Remotes.OrderByDescending(r => r.Value).Select(r => r.Key).ToList();
                Set(it, 3, string.Join(", ", who.Take(4)) + (who.Count > 4 ? "  +" + (who.Count - 4) + " more" : ""));
            }
            footer.Text = apps.Sum(a => a.Open) + " connections from " + apps.Count(a => a.Open > 0) + " apps. Since this window opened: " +
                Fmt.Bytes(totalDown) + " down, " + Fmt.Bytes(totalUp) + " up. Speeds are for the whole PC.";
        }

        static void Set(ListViewItem it, int col, string text) { if (it.SubItems[col].Text != text) it.SubItems[col].Text = text; }

        void DrawGraph(object s, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = graph.ClientRectangle;
            r = new Rectangle(r.Left + 70, r.Top + 34, r.Width - 84, r.Height - 44);
            double nowD = down.Count > 0 ? down[down.Count - 1] : 0, nowU = up.Count > 0 ? up[up.Count - 1] : 0;
            using (var big = new Font("Segoe UI Semibold", 11F))
            {
                TextRenderer.DrawText(g, "↓ " + Fmt.Rate(nowD), big, new Point(14, 6), Theme.Cyan);
                TextRenderer.DrawText(g, "↑ " + Fmt.Rate(nowU), big, new Point(170, 6), Theme.Amber);
            }
            string peak = "Peak  ↓ " + Fmt.Rate(down.Count > 0 ? down.Max() : 0) + "   ↑ " + Fmt.Rate(up.Count > 0 ? up.Max() : 0) + "   ·   last 2 minutes";
            var ps = TextRenderer.MeasureText(peak, Font);
            TextRenderer.DrawText(g, peak, Font, new Point(graph.Width - ps.Width - 14, 10), Theme.Muted);
            double max = Math.Max(64 * 1024, Math.Max(down.Count > 0 ? down.Max() : 0, up.Count > 0 ? up.Max() : 0) * 1.15);
            using (var grid = new Pen(Theme.Track))
                for (int i = 0; i <= 3; i++)
                {
                    int y = r.Bottom - r.Height * i / 3;
                    g.DrawLine(grid, r.Left, y, r.Right, y);
                    var lab = Fmt.Rate(max * i / 3);
                    var ls = TextRenderer.MeasureText(lab, Font);
                    TextRenderer.DrawText(g, lab, Font, new Point(r.Left - ls.Width - 4, y - ls.Height / 2), Theme.Muted);
                }
            Series(g, r, down, max, Theme.Cyan);
            Series(g, r, up, max, Theme.Amber);
        }

        static void Series(Graphics g, Rectangle r, List<double> v, double max, Color c)
        {
            if (v.Count < 2) return;
            var pts = new PointF[v.Count];
            float start = r.Right - r.Width * (float)(v.Count - 1) / (Span - 1);
            for (int i = 0; i < v.Count; i++)
                pts[i] = new PointF(start + r.Width * (float)i / (Span - 1), r.Bottom - (float)(r.Height * Math.Min(1, v[i] / max)));
            using (var path = new GraphicsPath())
            {
                path.AddLines(pts);
                path.AddLine(pts[pts.Length - 1], new PointF(pts[pts.Length - 1].X, r.Bottom));
                path.AddLine(new PointF(pts[pts.Length - 1].X, r.Bottom), new PointF(pts[0].X, r.Bottom));
                path.CloseFigure();
                using (var fill = new SolidBrush(Color.FromArgb(40, c))) g.FillPath(fill, path);
            }
            using (var pen = new Pen(c, 2f) { LineJoin = LineJoin.Round }) g.DrawLines(pen, pts);
        }
    }
}
