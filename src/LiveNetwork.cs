// PC Manager - Network monitor. Idle until Start: nothing is read while it is stopped. Running, it shows a
// live download/upload graph, the apps online (left) and each connection of the picked app (right):
// the site name the app asked for (from Windows' own DNS cache, read locally; reverse lookup as a fallback),
// the company behind it, the IP address, the port and what it is for, when it opened and, with
// "Show closed", the ones that ended since Start. Connections come from GetExtendedTcpTable (IPv4 and
// IPv6). Windows doesn't list UDP (QUIC, calls) by address, nor each app's share of the speed without
// administrator tracing, so speeds are for the whole PC.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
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
        public string Key { get { return Pid + "|" + LocalPort + "|" + Remote + "|" + RemotePort; } }
    }

    // One connection as the window shows it; kept after it closes (Show closed).
    sealed class NetLine
    {
        public string Key, AppKey, App, Path, Ip, Site = "", Server = "", Company = "", Service = "";
        public int Port, LocalPort;
        public DateTime Since, Ended;
        public bool Closed;
    }

    // The rows on the right: the connections of one app to one address and port, put together.
    sealed class ConnRow
    {
        public string Key;
        public NetLine First;
        public int Open, Total;
        public DateTime Since, Ended;
        public List<int> LocalPorts = new List<int>();
        public bool Closed { get { return Open == 0; } }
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
            return IPAddress.IsLoopback(a) || a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any);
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

        // ---- reverse lookups (when the DNS cache doesn't know the address) ----
        static readonly Dictionary<string, string> reverse = new Dictionary<string, string>();
        static int lookups;

        public static string Reverse(IPAddress a)
        {
            string key = a.ToString(), n;
            lock (reverse)
            {
                if (reverse.TryGetValue(key, out n)) return n;
                if (lookups >= 6) return null;
                reverse[key] = null;
                lookups++;
            }
            Task.Run(async () =>
            {
                string got = null;
                try
                {
                    var t = Dns.GetHostEntryAsync(a);
                    t.ContinueWith(x => { var unused = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted); // a lookup that fails after the timeout: seen, not reported as unhandled
                    if (await Task.WhenAny(t, Task.Delay(4000)) == t && t.Status == TaskStatus.RanToCompletion && !string.IsNullOrEmpty(t.Result.HostName) && t.Result.HostName != key)
                        got = t.Result.HostName.TrimEnd('.').ToLowerInvariant();
                }
                catch (SocketException) { got = null; } // no name for this address: the number stays
                catch (Exception ex) { Log.Error(ex); }
                lock (reverse) { reverse[key] = got ?? ""; lookups--; }
            });
            return null;
        }
    }

    sealed class NetMonitorWindow : Form
    {
        static NetMonitorWindow instance;
        readonly NetworkMonitor net = new NetworkMonitor();
        readonly List<double> down = new List<double>(), up = new List<double>();
        readonly Panel graph = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card };
        readonly ListView apps = Ui.List("App", "Open", "Sites");
        readonly ListView conns = Ui.List("Site", "Company", "IP address", "Port", "Conns", "Since", "State");
        readonly Button go = Ui.Btn("Start", 80), clear = Ui.Btn("Clear", 70), folder = Ui.Btn("Open app folder", 120);
        readonly CheckBox closed = new CheckBox { Text = "Show closed", AutoSize = true, ForeColor = Theme.Text, BackColor = Theme.Panel, Margin = new Padding(12, 9, 3, 0) };
        readonly TextBox search = new TextBox { Width = 180, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(8, 5, 8, 0) };
        readonly Label adapter = Ui.Text("", true), footer = Ui.Text("", true), detail = Ui.Text("", false);
        readonly Timer timer = new Timer { Interval = 1000 };
        readonly Dictionary<string, NetLine> lines = new Dictionary<string, NetLine>();
        readonly Dictionary<string, int> listening = new Dictionary<string, int>(); // app -> ports listened on
        long totalDown, totalUp;
        DateTime started;
        bool reading;
        const int Span = 120, MaxClosed = 3000;
        const string AllApps = "\u0001all";

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new NetMonitorWindow();
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        NetMonitorWindow()
        {
            Text = "Network monitor - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1180, 700);
            MinimumSize = new Size(820, 480);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }
            go.BackColor = Theme.Selected; ((UiButton)go).Accent = Ui.HGreen;
            var bar = Ui.Bar();
            bar.Controls.AddRange(new Control[] { go, clear, folder, closed, search, adapter });
            adapter.Margin = new Padding(10, 9, 3, 0);
            search.HandleCreated += delegate { SendMessage(search.Handle, 0x1501, (IntPtr)1, "Search app, site, IP"); };
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 52, BackColor = Theme.Panel };
            detail.Location = new Point(14, 4); footer.Location = new Point(14, 27);
            foot.Controls.Add(detail); foot.Controls.Add(footer);

            var graphBox = Ui.Box(graph, Ui.HCyan);
            graphBox.Dock = DockStyle.Top; graphBox.Height = 170;
            apps.MultiSelect = false; conns.MultiSelect = false;
            var split = new SplitContainer { Dock = DockStyle.Fill, BackColor = Theme.Panel, SplitterWidth = 6, FixedPanel = FixedPanel.Panel1 };
            split.Panel1.BackColor = split.Panel2.BackColor = Theme.Panel;
            split.Panel1.Controls.Add(Ui.Box(apps, Ui.HBlue));
            split.Panel2.Controls.Add(Ui.Box(conns, Ui.HViolet));
            Controls.Add(split); Controls.Add(graphBox); Controls.Add(foot); Controls.Add(bar);
            Shown += delegate { try { split.SplitterDistance = 300; } catch (InvalidOperationException ex) { Log.Error(ex); } };
            Ui.Fit(apps, 140, 60, 70);
            Ui.Fit(conns, 200, 165, 115, 130, 62, 78, 82);
            typeof(Panel).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(graph, true, null);
            graph.Paint += DrawGraph;

            go.Click += delegate { if (timer.Enabled) Stop(); else Start(); };
            clear.Click += delegate { lines.Clear(); listening.Clear(); totalDown = totalUp = 0; down.Clear(); up.Clear(); graph.Invalidate(); ShowAll(); };
            folder.Click += delegate
            {
                var key = apps.SelectedItems.Count > 0 ? apps.SelectedItems[0].Tag as string : null;
                var line = key == null ? null : lines.Values.FirstOrDefault(l => l.AppKey == key && l.Path.Length > 0);
                if (line == null) { footer.Text = "Pick an app with a known file first."; return; }
                try { Process.Start("explorer.exe", "/select,\"" + line.Path + "\""); } catch (Exception ex) { Log.Error(ex); }
            };
            closed.CheckedChanged += delegate { ShowAll(); };
            search.TextChanged += delegate { ShowAll(); };
            apps.SelectedIndexChanged += delegate { if (apps.SelectedItems.Count > 0) ShowConns(); };
            conns.SelectedIndexChanged += delegate { ShowDetail(); };
            timer.Tick += delegate { Tick(); };
            FormClosed += delegate { timer.Stop(); timer.Dispose(); };
            adapter.Text = "";
            ShowAll();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        void Start()
        {
            started = DateTime.Now;
            net.ResetBaseline();
            net.Sample("");
            timer.Start();
            go.Text = "Stop"; ((UiButton)go).Accent = Ui.HRed; go.Invalidate();
            Scan();
        }

        void Stop()
        {
            timer.Stop();
            go.Text = "Start"; ((UiButton)go).Accent = Ui.HGreen; go.Invalidate();
            ShowAll();
        }

        void Tick()
        {
            net.Sample("");
            down.Add(net.Down); up.Add(net.Up);
            if (down.Count > Span) { down.RemoveAt(0); up.RemoveAt(0); }
            totalDown += Math.Max(0, net.DeltaDown); totalUp += Math.Max(0, net.DeltaUp);
            adapter.Text = net.Connected ? net.AdapterName + (net.Ip.Length > 0 ? "  ·  " + net.Ip : "") : "Not connected";
            graph.Invalidate();
            Scan();
        }

        // Reads the connections and names off the UI thread, then shows them.
        void Scan()
        {
            if (reading) return;
            reading = true;
            Task.Run(() =>
            {
                try { DnsCache.Refresh(); } catch (Exception ex) { Log.Error(ex); }
                var list = NetConns.Tcp();
                var alive = new HashSet<int>(list.Select(c => c.Pid));
                var owners = list.Select(c => c.Pid).Distinct().ToDictionary(p => p, p => NetConns.Owner(p, alive));
                return Tuple.Create(list, owners);
            }).ContinueWith(t =>
            {
                if (IsDisposed) return;
                try { BeginInvoke((Action)(() => { reading = false; if (t.Exception != null) Log.Error(t.Exception); else if (timer.Enabled) Merge(t.Result.Item1, t.Result.Item2); })); }
                catch (InvalidOperationException ex) { Log.Error(ex); }
            });
        }

        void Merge(List<NetConn> list, Dictionary<int, Tuple<string, string>> owners)
        {
            var now = DateTime.Now;
            var seen = new HashSet<string>();
            listening.Clear();
            foreach (var c in list)
            {
                var o = owners[c.Pid];
                string appKey = o.Item2.Length > 0 ? o.Item2 : o.Item1;
                if (c.Listening) { int n; listening.TryGetValue(appKey, out n); listening[appKey] = n + 1; continue; }
                if (NetConns.IsLocal(c.Remote)) continue; // an app talking to another app on this PC
                string key = c.Key;
                seen.Add(key);
                NetLine l;
                if (!lines.TryGetValue(key, out l) || l.Closed)
                {
                    lines[key] = l = new NetLine { Key = key, AppKey = appKey, App = o.Item1, Path = o.Item2, Ip = c.Remote.ToString(), Port = c.RemotePort, LocalPort = c.LocalPort, Since = now };
                    l.Service = NetWords.Service(c.RemotePort);
                }
                if (l.Site.Length == 0 || l.Site.StartsWith("(")) NameLine(l, c.Remote);
            }
            foreach (var l in lines.Values) if (!l.Closed && !seen.Contains(l.Key)) { l.Closed = true; l.Ended = now; }
            var old = lines.Values.Where(l => l.Closed).OrderBy(l => l.Ended).ToList();
            for (int i = 0; i < old.Count - MaxClosed; i++) lines.Remove(old[i].Key);
            ShowAll();
        }

        static void NameLine(NetLine l, IPAddress ip)
        {
            string site = DnsCache.Name(l.Ip);
            if (site == null && NetConns.IsLan(ip)) { l.Site = "(this home network)"; l.Company = "a device at home"; return; }
            if (site == null) site = NetConns.Reverse(ip);
            if (string.IsNullOrEmpty(site)) { l.Site = "(no name)"; return; }
            l.Server = site;
            l.Site = DnsCache.Name(l.Ip) != null ? site : NetWords.Domain(site);
            l.Company = NetWords.Company(site);
        }

        bool Shows(NetLine l)
        {
            if (l.Closed && !closed.Checked) return false;
            string q = search.Text.Trim();
            if (q.Length == 0) return true;
            return l.App.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || l.Site.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   l.Company.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || l.Ip.Contains(q);
        }

        void ShowAll() { ShowApps(); ShowConns(); ShowFooter(); }

        // Left: one row per app, the busiest first; the order changes only when apps come or go.
        void ShowApps()
        {
            var shown = lines.Values.Where(Shows).ToList();
            var groups = shown.GroupBy(l => l.AppKey).Select(g => new
            {
                Key = g.Key, Name = g.First().App, Open = g.Count(l => !l.Closed),
                Sites = g.Select(l => l.Company.Length > 0 ? l.Company : l.Site).Where(s => !s.StartsWith("(")).Distinct().Count()
            }).OrderByDescending(g => g.Open).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var keys = new List<string> { AllApps };
            keys.AddRange(groups.Select(g => g.Key));
            bool same = apps.Items.Count == keys.Count && keys.All(k => apps.Items.Cast<ListViewItem>().Any(i => (string)i.Tag == k));
            string sel = apps.SelectedItems.Count > 0 ? (string)apps.SelectedItems[0].Tag : AllApps;
            if (!same)
            {
                apps.BeginUpdate();
                apps.Items.Clear();
                foreach (var k in keys) apps.Items.Add(new ListViewItem(new[] { "", "", "" }) { Tag = k });
                apps.EndUpdate();
            }
            foreach (ListViewItem it in apps.Items)
            {
                string k = (string)it.Tag;
                if (k == AllApps) { Set(it, 0, "All apps"); Set(it, 1, shown.Count(l => !l.Closed).ToString()); Set(it, 2, ""); continue; }
                var g = groups.First(x => x.Key == k);
                Set(it, 0, g.Name); Set(it, 1, g.Open.ToString()); Set(it, 2, g.Sites > 0 ? g.Sites + (g.Sites == 1 ? " site" : " sites") : "");
            }
            if (!same)
            {
                var pick = apps.Items.Cast<ListViewItem>().FirstOrDefault(i => (string)i.Tag == sel) ?? apps.Items[0];
                pick.Selected = true;
            }
        }

        // Right: the picked app's connections, one row per address and port (with how many are open),
        // grouped by company and site; open ones first.
        void ShowConns()
        {
            string app = apps.SelectedItems.Count > 0 ? (string)apps.SelectedItems[0].Tag : AllApps;
            bool all = app == AllApps;
            var rows = lines.Values.Where(l => Shows(l) && (all || l.AppKey == app))
                .GroupBy(l => l.AppKey + "|" + l.Ip + "|" + l.Port)
                .Select(g =>
                {
                    var r = new ConnRow { Key = g.Key, First = g.OrderBy(l => l.Closed).First(), Open = g.Count(l => !l.Closed), Total = g.Count(), Since = g.Min(l => l.Since) };
                    r.Ended = g.Max(l => l.Ended);
                    r.LocalPorts = g.Where(l => !l.Closed).Select(l => l.LocalPort).OrderBy(x => x).ToList();
                    return r;
                })
                .OrderBy(r => r.Closed).ThenBy(r => r.First.Company.Length == 0).ThenBy(r => r.First.Company).ThenBy(r => r.First.Site).ThenBy(r => r.Since).ToList();
            conns.Columns[0].Text = all ? "App  ·  site" : "Site";
            var current = conns.Items.Cast<ListViewItem>().Select(i => ((ConnRow)i.Tag).Key).ToList();
            if (!current.SequenceEqual(rows.Select(r => r.Key)))
            {
                int top = conns.TopItem != null ? conns.TopItem.Index : 0;
                string sel = conns.SelectedItems.Count > 0 ? ((ConnRow)conns.SelectedItems[0].Tag).Key : null;
                conns.BeginUpdate();
                conns.Items.Clear();
                foreach (var r in rows)
                {
                    var it = new ListViewItem(new[] { "", "", "", "", "", "", "" }) { Tag = r, UseItemStyleForSubItems = false };
                    if (r.Key == sel) it.Selected = true;
                    conns.Items.Add(it);
                }
                conns.EndUpdate();
                if (top > 0 && top < conns.Items.Count) conns.TopItem = conns.Items[top];
            }
            else for (int i = 0; i < rows.Count; i++) conns.Items[i].Tag = rows[i];
            foreach (ListViewItem it in conns.Items)
            {
                var r = (ConnRow)it.Tag;
                var l = r.First;
                Set(it, 0, (all ? l.App + "  ·  " : "") + l.Site);
                Set(it, 1, l.Company);
                Set(it, 2, l.Ip);
                Set(it, 3, l.Service);
                Set(it, 4, r.Closed ? "" : r.Open.ToString());
                Set(it, 5, r.Since.ToString("HH:mm:ss"));
                Set(it, 6, r.Closed ? "Closed " + r.Ended.ToString("HH:mm") : "Open");
                Color c = r.Closed ? Color.FromArgb(110, 118, 134) : Theme.Muted;
                for (int i = 1; i < 7; i++) if (it.SubItems[i].ForeColor != c) it.SubItems[i].ForeColor = c;
                if (!r.Closed && l.Port == 80) it.SubItems[3].ForeColor = Theme.Amber; // not encrypted
                if (!r.Closed) it.SubItems[6].ForeColor = Color.FromArgb(120, 220, 160);
            }
            ShowDetail();
        }

        // The bottom line: everything known about the picked row.
        void ShowDetail()
        {
            var r = conns.SelectedItems.Count > 0 ? conns.SelectedItems[0].Tag as ConnRow : null;
            if (r == null) { detail.Text = "Pick a connection to see its details."; detail.ForeColor = Theme.Muted; return; }
            var l = r.First;
            detail.ForeColor = Theme.Text;
            detail.Text = l.App + "  →  " + (l.Server.Length > 0 ? l.Server : l.Site) + (l.Company.Length > 0 ? "  (" + l.Company + ")" : "") +
                "   ·   " + l.Ip + " port " + l.Port + (l.Service != l.Port.ToString() ? " " + l.Service.Substring(l.Port.ToString().Length).Trim() : "") +
                "   ·   " + (r.Closed ? "closed at " + r.Ended.ToString("HH:mm:ss") : r.Open + " open, from local port" + (r.LocalPorts.Count == 1 ? " " : "s ") + string.Join(", ", r.LocalPorts.Take(6))) +
                "   ·   first seen " + r.Since.ToString("HH:mm:ss");
        }
        void ShowFooter()
        {
            int open = lines.Values.Count(l => !l.Closed);
            if (!timer.Enabled && lines.Count == 0) { footer.Text = "Stopped: nothing is read. Press Start to watch the connections and speed live."; return; }
            string run = timer.Enabled ? "Watching since " + started.ToString("HH:mm:ss") : "Stopped (press Start to go on)";
            int lis = listening.Values.Sum();
            footer.Text = run + ".  " + open + " open connections, " + lines.Values.Count(l => l.Closed) + " closed.  " +
                Fmt.Bytes(totalDown) + " down, " + Fmt.Bytes(totalUp) + " up." + (lis > 0 ? "  " + lis + " ports listening." : "") +
                "  Speeds are for the whole PC; port 80 in yellow is not encrypted.";
        }

        static void Set(ListViewItem it, int col, string text) { if (it.SubItems[col].Text != text) it.SubItems[col].Text = text; }

        void DrawGraph(object s, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = graph.ClientRectangle;
            r = new Rectangle(r.Left + 70, r.Top + 34, r.Width - 84, r.Height - 44);
            if (!timer.Enabled && down.Count == 0)
            {
                TextRenderer.DrawText(g, "Press Start to see the speed and every live connection. Nothing runs until then.", Font,
                    graph.ClientRectangle, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            double nowD = down.Count > 0 ? down[down.Count - 1] : 0, nowU = up.Count > 0 ? up[up.Count - 1] : 0;
            using (var big = new Font("Segoe UI Semibold", 11F))
            {
                TextRenderer.DrawText(g, "↓ " + Fmt.NetRate(nowD), big, new Point(14, 6), Theme.Cyan);
                TextRenderer.DrawText(g, "↑ " + Fmt.NetRate(nowU), big, new Point(170, 6), Theme.Amber);
            }
            string peak = "Peak  ↓ " + Fmt.NetRate(down.Count > 0 ? down.Max() : 0) + "   ↑ " + Fmt.NetRate(up.Count > 0 ? up.Max() : 0) + "   ·   last 2 minutes";
            var ps = TextRenderer.MeasureText(peak, Font);
            TextRenderer.DrawText(g, peak, Font, new Point(graph.Width - ps.Width - 14, 10), Theme.Muted);
            double max = Math.Max(64 * 1024, Math.Max(down.Count > 0 ? down.Max() : 0, up.Count > 0 ? up.Max() : 0) * 1.15);
            using (var grid = new Pen(Theme.Track))
                for (int i = 0; i <= 2; i++)
                {
                    int y = r.Bottom - r.Height * i / 2;
                    g.DrawLine(grid, r.Left, y, r.Right, y);
                    var lab = Fmt.NetRate(max * i / 2);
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
