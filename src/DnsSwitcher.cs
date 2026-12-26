// PC Manager - DNS switcher (Network pop-out > DNS, PC tools > DNS switcher): which DNS servers each
// connected adapter uses now, and a switch to Automatic (the router's / provider's), Cloudflare, Google,
// Quad9, Cloudflare Family or your own. Test speed asks each one a few questions straight over UDP and marks
// the fastest; Flush DNS empties Windows' DNS cache. Switching changes every connected adapter (IPv4 and,
// for the presets, IPv6) with netsh in one elevated run, so Windows asks for administrator rights once.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PCManager
{
    sealed class DnsChoice
    {
        public string Name, Note;
        public string[] V4 = new string[0], V6 = new string[0];
        public bool Automatic, Custom;
        public int Ms = -2; // -2 not tested, -1 no answer
    }

    sealed class DnsAdapter
    {
        public string Name, Id;
        public int Index;
        public List<string> Servers = new List<string>();     // what it uses now
        public List<string> DhcpServers = new List<string>(); // what Automatic gives it
        public bool Manual;                                   // set by hand (not from DHCP)
    }

    static class DnsTools
    {
        public static List<DnsChoice> Choices()
        {
            return new List<DnsChoice>
            {
                new DnsChoice { Name = "Automatic", Note = "your router / internet provider", Automatic = true },
                new DnsChoice { Name = "Cloudflare", Note = "fast, private", V4 = new[] { "1.1.1.1", "1.0.0.1" }, V6 = new[] { "2606:4700:4700::1111", "2606:4700:4700::1001" } },
                new DnsChoice { Name = "Google", Note = "fast, everywhere", V4 = new[] { "8.8.8.8", "8.8.4.4" }, V6 = new[] { "2001:4860:4860::8888", "2001:4860:4860::8844" } },
                new DnsChoice { Name = "Quad9", Note = "blocks bad sites", V4 = new[] { "9.9.9.9", "149.112.112.112" }, V6 = new[] { "2620:fe::fe", "2620:fe::9" } },
                new DnsChoice { Name = "Cloudflare Family", Note = "blocks malware and adult sites", V4 = new[] { "1.1.1.3", "1.0.0.3" }, V6 = new[] { "2606:4700:4700::1113", "2606:4700:4700::1003" } },
                new DnsChoice { Name = "Custom", Note = "your own servers", Custom = true },
            };
        }

        // Adapters that are up and reach a gateway (the ones that carry the internet).
        public static List<DnsAdapter> Adapters()
        {
            var list = new List<DnsAdapter>();
            NetworkInterface[] all;
            try { all = NetworkInterface.GetAllNetworkInterfaces(); }
            catch (Exception ex) { Log.Error(ex); return list; }
            foreach (var ni in all)
            {
                try
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    var ip = ni.GetIPProperties();
                    if (!ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))) continue;
                    var a = new DnsAdapter { Name = ni.Name, Id = ni.Id };
                    try { a.Index = ip.GetIPv4Properties().Index; } catch (Exception logEx) { Log.Error(logEx); continue; }
                    a.Servers = ip.DnsAddresses.Where(d => d.AddressFamily == AddressFamily.InterNetwork).Select(d => d.ToString())
                        .Concat(ip.DnsAddresses.Where(d => d.AddressFamily == AddressFamily.InterNetworkV6 && !d.IsIPv6SiteLocal).Select(d => d.ToString())).ToList();
                    using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + ni.Id))
                    {
                        string fixedOnes = k == null ? "" : (k.GetValue("NameServer") as string ?? "");
                        string dhcp = k == null ? "" : (k.GetValue("DhcpNameServer") as string ?? "");
                        a.Manual = fixedOnes.Trim().Length > 0;
                        a.DhcpServers = dhcp.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                    }
                    list.Add(a);
                }
                catch (Exception ex) { Log.Error(ex); }
            }
            return list;
        }

        // Which choice an adapter's servers are: a preset by its first IPv4 server, Automatic, or Custom.
        public static DnsChoice Match(DnsAdapter a, List<DnsChoice> choices)
        {
            if (!a.Manual) return choices.First(c => c.Automatic);
            var first = a.Servers.FirstOrDefault(s => s.Contains('.'));
            return choices.FirstOrDefault(c => c.V4.Length > 0 && c.V4[0] == first) ?? choices.First(c => c.Custom);
        }

        // The netsh lines that set one adapter to a choice.
        static IEnumerable<string> Commands(DnsAdapter a, DnsChoice c, string[] customV4)
        {
            string n = "name=" + a.Index;
            if (c.Automatic)
            {
                yield return "netsh interface ipv4 set dnsservers " + n + " source=dhcp";
                yield return "netsh interface ipv6 set dnsservers " + n + " source=dhcp";
                yield break;
            }
            var v4 = c.Custom ? customV4 : c.V4;
            for (int i = 0; i < v4.Length; i++)
                yield return i == 0 ? "netsh interface ipv4 set dnsservers " + n + " source=static address=" + v4[i] + " register=primary validate=no"
                                    : "netsh interface ipv4 add dnsservers " + n + " address=" + v4[i] + " index=" + (i + 1) + " validate=no";
            if (c.Custom) { yield return "netsh interface ipv6 set dnsservers " + n + " source=dhcp"; yield break; }
            for (int i = 0; i < c.V6.Length; i++)
                yield return i == 0 ? "netsh interface ipv6 set dnsservers " + n + " source=static address=" + c.V6[i] + " register=primary validate=no"
                                    : "netsh interface ipv6 add dnsservers " + n + " address=" + c.V6[i] + " index=" + (i + 1) + " validate=no";
        }

        // Sets every adapter in one elevated run. Returns null when done, else what went wrong.
        public static string Apply(List<DnsAdapter> adapters, DnsChoice c, string[] customV4)
        {
            var lines = adapters.SelectMany(a => Commands(a, c, customV4)).ToList();
            if (lines.Count == 0) return "No connected network adapter was found.";
            lines.Add("ipconfig /flushdns");
            var psi = new ProcessStartInfo(Path(), "/c " + string.Join(" & ", lines.Select(l => l + " >nul 2>&1")))
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true };
            try
            {
                using (var p = Process.Start(psi))
                {
                    p.WaitForExit(60000);
                    return null;
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return "Cancelled: changing DNS needs administrator permission, and it wasn't given."; }
            catch (Exception ex) { Log.Error(ex); return ex.Message; }
        }

        static string Path() { return System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"); }

        [DllImport("dnsapi.dll")] static extern bool DnsFlushResolverCache();

        public static bool Flush()
        {
            try { return DnsFlushResolverCache(); }
            catch (Exception ex) { Log.Error(ex); return false; }
        }

        static readonly string[] TestNames = { "example.com", "wikipedia.org", "microsoft.com", "github.com", "cloudflare.com" };

        // The middle of five answer times, in ms; -1 when the server doesn't answer.
        public static int Speed(string server)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(server, out ip)) return -1;
            var times = new List<int>();
            foreach (var name in TestNames)
            {
                int ms = Ask(ip, name);
                if (ms >= 0) times.Add(ms);
            }
            if (times.Count < 2) return -1;
            times.Sort();
            return times[times.Count / 2];
        }

        static readonly Random rnd = new Random();

        // One DNS question (an A record) over UDP; the time to the matching answer, or -1.
        static int Ask(IPAddress server, string name)
        {
            try
            {
                using (var u = new UdpClient(server.AddressFamily))
                {
                    u.Client.ReceiveTimeout = 1500;
                    int id;
                    lock (rnd) id = rnd.Next(1, 65535);
                    var q = new List<byte> { (byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
                    foreach (var label in name.Split('.')) { q.Add((byte)label.Length); q.AddRange(System.Text.Encoding.ASCII.GetBytes(label)); }
                    q.AddRange(new byte[] { 0, 0, 1, 0, 1 });
                    var packet = q.ToArray();
                    var sw = Stopwatch.StartNew();
                    u.Send(packet, packet.Length, new IPEndPoint(server, 53));
                    while (sw.ElapsedMilliseconds < 1500)
                    {
                        var from = new IPEndPoint(IPAddress.Any, 0);
                        var r = u.Receive(ref from);
                        if (r.Length >= 12 && r[0] == packet[0] && r[1] == packet[1]) return (int)sw.ElapsedMilliseconds;
                    }
                }
            }
            catch (SocketException) { } // no answer in time: the caller counts it as missing
            return -1;
        }
    }

    sealed class DnsWindow : Form
    {
        static DnsWindow instance;
        readonly ListView list = Ui.List("DNS", "Servers", "About", "Speed");
        readonly Label now = new Label { AutoSize = false, ForeColor = Theme.Text, Dock = DockStyle.Fill, Font = new Font("Segoe UI Semibold", 9.5F) };
        readonly TextBox custom1 = new TextBox { Width = 130, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        readonly TextBox custom2 = new TextBox { Width = 130, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        readonly Button test = Ui.Btn("Test speed", 100), flush = Ui.Btn("Flush DNS", 96), use = Ui.Btn("Use Cloudflare", 140);
        readonly Label status = Ui.Text("", true);
        List<DnsChoice> choices = DnsTools.Choices();
        List<DnsAdapter> adapters = new List<DnsAdapter>();
        DnsChoice current;
        bool busy;

        public static void ShowWindow()
        {
            if (instance == null || instance.IsDisposed) instance = new DnsWindow();
            instance.Read();
            if (!instance.Visible) instance.Show();
            if (instance.WindowState == FormWindowState.Minimized) instance.WindowState = FormWindowState.Normal;
            instance.Activate();
        }

        DnsWindow()
        {
            Text = "DNS switcher - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Ui.S(720), Ui.S(430));
            MinimumSize = new Size(Ui.S(600), Ui.S(380));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }

            var top = new Panel { Dock = DockStyle.Top, Height = Ui.S(40), Padding = new Padding(Ui.S(14), Ui.S(8), Ui.S(10), Ui.S(4)), BackColor = Theme.Card };
            top.Controls.Add(now);
            var customRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Ui.S(40), Padding = new Padding(Ui.S(12), Ui.S(6), Ui.S(8), 0), BackColor = Theme.Panel, WrapContents = false };
            customRow.Controls.Add(Ui.Text("Custom:  first")); customRow.Controls.Add(custom1); customRow.Controls.Add(Ui.Text("second")); customRow.Controls.Add(custom2);
            customRow.Controls.Add(Ui.Text("(IPv4, e.g. 94.140.14.14)", true));
            var bar = Ui.Bar();
            bar.Dock = DockStyle.Bottom;
            use.BackColor = Theme.Selected;
            bar.Controls.AddRange(new Control[] { test, flush, use, status });
            Controls.Add(Ui.Box(list, Ui.HTeal));
            Controls.Add(customRow);
            Controls.Add(bar);
            Controls.Add(Ui.Box(top, Ui.HTeal));
            list.MultiSelect = false;
            Ui.Fit(list, Ui.S(170), Ui.S(230), Ui.S(200), Ui.S(110));

            list.SelectedIndexChanged += delegate { ShowUse(); };
            list.DoubleClick += async delegate { await Apply(); };
            custom1.TextChanged += delegate { PickCustom(); };
            custom2.TextChanged += delegate { PickCustom(); };
            use.Click += async delegate { await Apply(); };
            flush.Click += delegate
            {
                status.Text = DnsTools.Flush() ? "Windows' DNS cache is empty now." : "Couldn't flush the DNS cache.";
            };
            test.Click += async delegate { await TestAll(); };
            FormClosing += (s, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        void PickCustom()
        {
            var c = choices.First(x => x.Custom);
            foreach (ListViewItem row in list.Items) row.Selected = row.Tag == c;
            ShowUse();
        }

        // Reads the adapters again and shows what they use.
        void Read()
        {
            adapters = DnsTools.Adapters();
            var auto = choices.First(c => c.Automatic);
            auto.V4 = adapters.SelectMany(a => a.DhcpServers).Where(s => s.Contains('.')).Distinct().ToArray();
            if (adapters.Count == 0) { now.Text = "No connected network adapter."; current = null; }
            else
            {
                var lines = adapters.Select(a =>
                {
                    var c = DnsTools.Match(a, choices);
                    string servers = string.Join(", ", a.Servers.Where(s => s.Contains('.')).Take(3));
                    return "Now:  " + (c.Automatic ? "Automatic (" + auto.Note + ")" : c.Name) + (servers.Length > 0 ? "  \u00B7  " + servers : "") + "  \u00B7  " + a.Name;
                });
                now.Text = string.Join("\n", lines.Take(2));
                now.Parent.Height = Ui.S(adapters.Count > 1 ? 58 : 40);
                current = DnsTools.Match(adapters[0], choices);
                if (current.Custom && custom1.Text.Length == 0)
                {
                    var v4 = adapters[0].Servers.Where(s => s.Contains('.')).ToList();
                    custom1.Text = v4.ElementAtOrDefault(0) ?? "";
                    custom2.Text = v4.ElementAtOrDefault(1) ?? "";
                }
            }
            Fill();
        }

        void Fill()
        {
            var keep = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag : current;
            int fastest = choices.Where(c => c.Ms >= 0).Select(c => c.Ms).DefaultIfEmpty(-1).Min();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var c in choices)
            {
                string servers = c.Custom ? "type them below" : c.V4.Length > 0 ? string.Join("  \u00B7  ", c.V4) : "from your router";
                var row = new ListViewItem((c == current ? "\u25CF  " : "") + c.Name + (c == current ? "  (in use)" : "")) { Tag = c, UseItemStyleForSubItems = false };
                row.SubItems.Add(servers);
                row.SubItems.Add(c.Note);
                var speed = row.SubItems.Add(c.Ms == -2 ? "" : c.Ms < 0 ? "no answer" : c.Ms + " ms" + (c.Ms == fastest ? "  fastest" : ""));
                if (c.Ms >= 0 && c.Ms == fastest) speed.ForeColor = Theme.Green;
                else if (c.Ms == -1) speed.ForeColor = Theme.Red;
                if (c == current) row.ForeColor = Theme.Green;
                row.Selected = c == keep;
                list.Items.Add(row);
            }
            list.EndUpdate();
            ShowUse();
        }

        DnsChoice Picked { get { return list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as DnsChoice : null; } }

        void ShowUse()
        {
            var c = Picked;
            use.Text = c == null ? "Use..." : "Use " + c.Name;
            use.Enabled = c != null && !busy;
        }

        string[] CustomServers()
        {
            return new[] { custom1.Text.Trim(), custom2.Text.Trim() }.Where(s => s.Length > 0).ToArray();
        }

        async Task TestAll()
        {
            if (busy) return;
            busy = true;
            test.Enabled = false;
            status.Text = "Testing...";
            foreach (var c in choices) c.Ms = -2;
            Fill();
            var custom = CustomServers();
            var jobs = choices.Select(c => Task.Run(() =>
            {
                var first = c.Custom ? custom.FirstOrDefault() : c.V4.FirstOrDefault();
                c.Ms = first == null ? -2 : DnsTools.Speed(first);
            })).ToArray();
            await Task.WhenAll(jobs);
            busy = false;
            if (IsDisposed) return;
            test.Enabled = true;
            var best = choices.Where(c => c.Ms >= 0).OrderBy(c => c.Ms).FirstOrDefault();
            status.Text = best == null ? "No server answered: is the internet on?" : best.Name + " answered fastest here.";
            Fill();
        }

        async Task Apply()
        {
            var c = Picked;
            if (c == null || busy) return;
            string[] custom = null;
            if (c.Custom)
            {
                custom = CustomServers();
                IPAddress ip;
                if (custom.Length == 0 || custom.Any(s => !IPAddress.TryParse(s, out ip) || ip.AddressFamily != AddressFamily.InterNetwork))
                {
                    MessageBox.Show(this, "Type one or two IPv4 addresses for your own DNS servers (like 94.140.14.14).", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    custom1.Focus();
                    return;
                }
            }
            if (adapters.Count == 0) { status.Text = "No connected network adapter."; return; }
            busy = true;
            use.Enabled = false;
            status.Text = "Switching to " + c.Name + "...";
            Cursor = Cursors.WaitCursor;
            var those = adapters;
            string err = await Task.Run(() => DnsTools.Apply(those, c, custom));
            if (IsDisposed) return;
            Cursor = Cursors.Default;
            busy = false;
            Read();
            status.Text = err ?? "Now using " + c.Name + " on " + string.Join(", ", adapters.Select(a => a.Name)) + ".";
        }
    }
}
