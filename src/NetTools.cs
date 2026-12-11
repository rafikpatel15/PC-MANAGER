// PC Manager - network tools in one window: a ping/latency graph, who is on this network, the Wi-Fi
// passwords this PC has saved, and a speed test (which talks to Cloudflare's public speed server).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PCManager
{
    sealed class NetToolsWindow : Form
    {
        static NetToolsWindow instance;
        readonly Panel host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
        readonly Control[] pages = new Control[4];

        public static void ShowWindow(int page = 0)
        {
            if (instance == null || instance.IsDisposed) instance = new NetToolsWindow();
            instance.Select(page);
            if (!instance.Visible) instance.Show();
            instance.Activate();
        }

        NetToolsWindow()
        {
            Text = "Network tools - " + AppInfo.Name;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(680, 460);
            MinimumSize = new Size(600, 380);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
            var bar = Ui.Bar();
            string[] names = { "Ping", "Devices", "Wi-Fi passwords", "Speed test" };
            for (int i = 0; i < 4; i++)
            {
                int n = i;
                var b = Ui.Btn(names[i], i == 2 ? 120 : 96);
                b.Click += delegate { Select(n); };
                bar.Controls.Add(b);
            }
            pages[0] = new PingPage(); pages[1] = new DevicesPage(); pages[2] = new WifiPage(); pages[3] = new SpeedPage();
            foreach (var p in pages) { p.Dock = DockStyle.Fill; p.Visible = false; host.Controls.Add(p); }
            Controls.Add(host); Controls.Add(bar);
            FormClosing += (s, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); foreach (var p in pages) (p as IStoppable)?.Stop(); } };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SettingsForm.DarkTitleBar(Handle); }

        void Select(int i)
        {
            for (int k = 0; k < pages.Length; k++) pages[k].Visible = k == i;
        }
    }

    interface IStoppable { void Stop(); }

    // ---- ping and latency graph --------------------------------------------------------------
    sealed class PingPage : Panel, IStoppable
    {
        readonly TextBox target = new TextBox { Text = "1.1.1.1", Width = 160, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        readonly Button go = Ui.Btn("Start", 80);
        readonly Label stats = Ui.Text("", true);
        readonly Panel graph = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card };
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly List<long> samples = new List<long>(); // -1 = lost
        bool busy;

        public PingPage()
        {
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(12, 8, 8, 4) };
            top.Controls.Add(Ui.Text("Ping")); top.Controls.Add(target); top.Controls.Add(go);
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 30 };
            stats.Location = new Point(14, 6); foot.Controls.Add(stats);
            Controls.Add(graph); Controls.Add(foot); Controls.Add(top);
            typeof(Panel).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(graph, true, null);
            graph.Paint += Draw;
            go.Click += delegate { if (timer.Enabled) Stop(); else { samples.Clear(); timer.Start(); go.Text = "Stop"; Probe(); } };
            timer.Tick += delegate { Probe(); };
        }

        public void Stop() { timer.Stop(); go.Text = "Start"; }

        async void Probe()
        {
            if (busy) return;
            busy = true;
            long ms = -1;
            try
            {
                using (var p = new Ping())
                {
                    var r = await p.SendPingAsync(target.Text.Trim(), 2000);
                    if (r.Status == IPStatus.Success) ms = r.RoundtripTime;
                }
            }
            catch (Exception) { }
            busy = false;
            samples.Add(ms);
            if (samples.Count > 120) samples.RemoveAt(0);
            var ok = samples.Where(s => s >= 0).ToList();
            int lost = samples.Count - ok.Count;
            stats.Text = ok.Count == 0 ? "No answer yet (" + lost + " lost)" :
                "Now " + (ms >= 0 ? ms + " ms" : "lost") + "   Average " + (int)ok.Average() + " ms   Best " + ok.Min() + " ms   Worst " + ok.Max() + " ms   Lost " + lost + " of " + samples.Count;
            graph.Invalidate();
        }

        void Draw(object s, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = graph.ClientRectangle; r.Inflate(-12, -16);
            if (samples.Count < 2) { TextRenderer.DrawText(g, "Press Start. One reading a second, the last two minutes.", Font, r, Theme.Muted); return; }
            long max = Math.Max(50, samples.Max());
            using (var grid = new Pen(Theme.Track))
                for (int i = 0; i <= 4; i++)
                {
                    int y = r.Bottom - r.Height * i / 4;
                    g.DrawLine(grid, r.Left, y, r.Right, y);
                    TextRenderer.DrawText(g, (max * i / 4) + " ms", Font, new Point(r.Left + 2, y - 15), Theme.Muted);
                }
            var pts = new List<PointF>();
            for (int i = 0; i < samples.Count; i++)
            {
                float x = r.Left + r.Width * (float)i / 119;
                if (samples[i] < 0) { using (var red = new SolidBrush(Theme.Red)) g.FillRectangle(red, x - 2, r.Bottom - 6, 4, 6); continue; }
                pts.Add(new PointF(x, r.Bottom - r.Height * (float)samples[i] / max));
            }
            if (pts.Count > 1) using (var pen = new Pen(Theme.Cyan, 2f)) g.DrawLines(pen, pts.ToArray());
        }
    }

    // ---- devices on this network -------------------------------------------------------------
    sealed class DevicesPage : Panel
    {
        readonly ListView list = Ui.List("Address", "Name", "Hardware address");
        readonly Button scan = Ui.Btn("Scan", 80);
        readonly Label note = Ui.Text("", true);

        public DevicesPage()
        {
            var top = Ui.Bar();
            top.Controls.Add(scan);
            note.Margin = new Padding(8, 7, 0, 0); top.Controls.Add(note);
            Controls.Add(list); Controls.Add(top);
            Ui.Fit(list, 150, 280, 180);
            note.Text = "Asks every address on your network (a /24) whether anyone is there. Takes about 10 seconds.";
            scan.Click += delegate { Scan(); };
        }

        async void Scan()
        {
            scan.Enabled = false; list.Items.Clear(); note.Text = "Scanning...";
            try
            {
                string mine = null;
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var ip = ni.GetIPProperties();
                    if (!ip.GatewayAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
                    var u = ip.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                    if (u != null) { mine = u.Address.ToString(); break; }
                }
                if (mine == null) { note.Text = "Not connected to a network."; return; }
                string prefix = mine.Substring(0, mine.LastIndexOf('.') + 1);
                var gate = new SemaphoreSlim(64);
                var tasks = Enumerable.Range(1, 254).Select(async i =>
                {
                    await gate.WaitAsync();
                    try { using (var p = new Ping()) await p.SendPingAsync(prefix + i, 800); }
                    catch (Exception) { }
                    finally { gate.Release(); }
                }).ToArray();
                await Task.WhenAll(tasks);
                var arp = await Task.Run(() => ReadArp());
                var rows = new List<string[]>();
                var names = arp.Where(a => a.Key.StartsWith(prefix)).OrderBy(a => int.Parse(a.Key.Substring(prefix.Length))).Select(a => new
                {
                    a.Key, Mac = a.Value, Name = Task.Run(() => { try { return Dns.GetHostEntry(a.Key).HostName; } catch (Exception) { return ""; } })
                }).ToList();
                foreach (var n in names)
                {
                    string name = await Task.WhenAny(n.Name, Task.Delay(1500)) == n.Name ? n.Name.Result : "";
                    var row = new ListViewItem(n.Key + (n.Key == mine ? "  (this PC)" : ""));
                    row.SubItems.Add(name); row.SubItems.Add(n.Mac);
                    list.Items.Add(row);
                }
                note.Text = list.Items.Count + " devices answered. Phones that sleep, and devices that ignore pings, can be missing.";
            }
            catch (Exception ex) { note.Text = ex.Message; }
            finally { scan.Enabled = true; }
        }

        static Dictionary<string, string> ReadArp()
        {
            var d = new Dictionary<string, string>();
            var psi = new ProcessStartInfo("arp", "-a") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var p = Process.Start(psi))
            {
                string text = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                foreach (Match m in Regex.Matches(text, @"(\d+\.\d+\.\d+\.\d+)\s+([0-9a-f]{2}(?:-[0-9a-f]{2}){5})\s+dynamic", RegexOptions.IgnoreCase))
                    d[m.Groups[1].Value] = m.Groups[2].Value.ToUpperInvariant();
            }
            return d;
        }
    }

    // ---- saved Wi-Fi passwords -----------------------------------------------------------------
    sealed class WifiPage : Panel
    {
        readonly ListView list = Ui.List("Network", "Password");
        readonly Button load = Ui.Btn("Show saved networks", 150);
        readonly Button copy = Ui.Btn("Copy password", 120);
        readonly Label note = Ui.Text("", true);

        public WifiPage()
        {
            var top = Ui.Bar();
            top.Controls.Add(load); top.Controls.Add(copy);
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 30 };
            note.Location = new Point(14, 6);
            note.Text = "Only the Wi-Fi networks this Windows account has joined. Windows lets you read these without extra rights.";
            foot.Controls.Add(note);
            Controls.Add(list); Controls.Add(foot); Controls.Add(top);
            Ui.Fit(list, 300, 260);
            list.MultiSelect = false;
            load.Click += delegate { Load(); };
            copy.Click += delegate
            {
                if (list.SelectedItems.Count == 0 || list.SelectedItems[0].SubItems[1].Text.Length == 0) return;
                Clipboard.SetText(list.SelectedItems[0].SubItems[1].Text);
                note.Text = "Copied. Clear your clipboard when you've pasted it.";
            };
        }

        static string Netsh(string args)
        {
            var psi = new ProcessStartInfo("netsh", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.Default };
            using (var p = Process.Start(psi)) { string s = p.StandardOutput.ReadToEnd(); p.WaitForExit(5000); return s; }
        }

        async void Load()
        {
            load.Enabled = false; list.Items.Clear();
            var found = await Task.Run(() =>
            {
                var rows = new List<string[]>();
                foreach (Match m in Regex.Matches(Netsh("wlan show profiles"), @"All User Profile\s*:\s*(.+)|User Profile\s*:\s*(.+)"))
                {
                    string name = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim();
                    var k = Regex.Match(Netsh("wlan show profile name=\"" + name.Replace("\"", "") + "\" key=clear"), @"Key Content\s*:\s*(.+)");
                    rows.Add(new[] { name, k.Success ? k.Groups[1].Value.Trim() : "" });
                }
                return rows;
            });
            foreach (var r in found) { var it = new ListViewItem(r[0]); it.SubItems.Add(r[1].Length > 0 ? r[1] : "(open network, or not readable)"); list.Items.Add(it); }
            if (found.Count == 0) note.Text = "No saved Wi-Fi networks found (or this PC has no Wi-Fi).";
            load.Enabled = true;
        }
    }

    // ---- speed test ----------------------------------------------------------------------------
    sealed class SpeedPage : Panel
    {
        readonly Button go = Ui.Btn("Run speed test", 130);
        readonly Label result = new Label { AutoSize = false, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 12F), ForeColor = Theme.Text, Padding = new Padding(16, 14, 0, 0) };

        public SpeedPage()
        {
            var top = Ui.Bar();
            top.Controls.Add(go);
            var note = Ui.Text("Uses Cloudflare's public speed server (speed.cloudflare.com). Takes up to 20 seconds and uses about 40 MB.", true);
            note.Margin = new Padding(8, 7, 0, 0); top.Controls.Add(note);
            Controls.Add(result); Controls.Add(top);
            result.Text = "Press Run speed test.";
            go.Click += delegate { Run(); };
        }

        async void Run()
        {
            go.Enabled = false;
            var sb = new StringBuilder();
            try
            {
                result.Text = "Checking delay...";
                long best = long.MaxValue;
                using (var p = new Ping())
                    for (int i = 0; i < 4; i++) { var r = await p.SendPingAsync("1.1.1.1", 1500); if (r.Status == IPStatus.Success) best = Math.Min(best, r.RoundtripTime); }
                sb.AppendLine("Delay: " + (best == long.MaxValue ? "no answer" : best + " ms"));
                result.Text = sb + "Download...";
                double down = await Task.Run(() => Download());
                sb.AppendLine("Download: " + down.ToString("0.0") + " Mbps");
                result.Text = sb + "Upload...";
                double up = await Task.Run(() => Upload());
                sb.AppendLine("Upload: " + up.ToString("0.0") + " Mbps");
                result.Text = sb.ToString();
            }
            catch (Exception ex) { result.Text = sb + "Couldn't finish: " + ex.Message; }
            go.Enabled = true;
        }

        static double Download()
        {
            var req = (HttpWebRequest)WebRequest.Create("https://speed.cloudflare.com/__down?bytes=30000000");
            req.UserAgent = "PCManager-speedtest"; req.Timeout = 10000;
            var sw = Stopwatch.StartNew();
            long total = 0;
            using (var resp = req.GetResponse())
            using (var s = resp.GetResponseStream())
            {
                var buf = new byte[65536]; int n;
                while (sw.Elapsed.TotalSeconds < 10 && (n = s.Read(buf, 0, buf.Length)) > 0) total += n;
            }
            return total * 8 / 1e6 / Math.Max(0.1, sw.Elapsed.TotalSeconds);
        }

        static double Upload()
        {
            var data = new byte[8 * 1024 * 1024];
            var req = (HttpWebRequest)WebRequest.Create("https://speed.cloudflare.com/__up");
            req.Method = "POST"; req.UserAgent = "PCManager-speedtest"; req.ContentLength = data.Length; req.Timeout = 15000; req.AllowWriteStreamBuffering = false;
            var sw = Stopwatch.StartNew();
            using (var s = req.GetRequestStream()) s.Write(data, 0, data.Length);
            using (req.GetResponse()) { }
            return data.Length * 8 / 1e6 / Math.Max(0.1, sw.Elapsed.TotalSeconds);
        }
    }
}
