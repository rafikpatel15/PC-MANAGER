// PC Manager - "who is on my network": every device that answers, with as much as can be found out
// about it without any account on it:
//   name      from UPnP (the device's own name), mDNS (Apple, Android, printers), NetBIOS (Windows), DNS
//   maker     from the hardware address (a built-in list of IEEE registered makers)
//   model     from UPnP, plus a guess at the kind of device from its maker and open ports
// You can give a device your own name (kept by its hardware address) and new devices are flagged.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Xml;

namespace PCManager
{
    // The maker of a network card, from its hardware address.
    static class Oui
    {
        static Dictionary<string, string> map;

        static void Load()
        {
            map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var s = typeof(Oui).Assembly.GetManifestResourceStream("PCManager.oui.gz"))
                using (var gz = new GZipStream(s, CompressionMode.Decompress))
                using (var r = new StreamReader(gz, Encoding.UTF8))
                {
                    string line;
                    while ((line = r.ReadLine()) != null)
                    {
                        int tab = line.IndexOf('\t');
                        if (tab == 6) map[line.Substring(0, 6)] = line.Substring(7);
                    }
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
        }

        // "AA-BB-CC-..." or "aa:bb:cc..." -> the maker, or null.
        public static string Maker(string mac)
        {
            if (map == null) Load();
            string hex = new string(mac.Where(Uri.IsHexDigit).ToArray());
            string m;
            return hex.Length >= 6 && map.TryGetValue(hex.Substring(0, 6), out m) ? m : null;
        }

        // Phones and laptops use a made-up address per network to stay private: the maker can't be known.
        public static bool IsRandom(string mac)
        {
            string hex = new string(mac.Where(Uri.IsHexDigit).ToArray());
            return hex.Length >= 2 && (Convert.ToInt32(hex.Substring(0, 2), 16) & 2) != 0;
        }
    }

    sealed class Device
    {
        public string Ip, Mac = "", Maker, Model, Kind = "", UserName = "", UpnpType;
        public long Rtt = -1;
        public bool IsGateway, IsMe, IsNew, RandomMac;
        public readonly Dictionary<string, string> Names = new Dictionary<string, string>(); // source -> name
        public readonly List<int> Ports = new List<int>();
        public DateTime FirstSeen;

        // Your own name first, then the device's own, then what the network says.
        public string BestName
        {
            get
            {
                if (UserName.Length > 0) return UserName;
                foreach (var k in new[] { "UPnP", "mDNS", "NetBIOS", "DNS" }) { string v; if (Names.TryGetValue(k, out v) && v.Length > 0) return v; }
                return IsMe ? Environment.MachineName : "";
            }
        }

        public string Services
        {
            get
            {
                var names = new Dictionary<int, string> { { 22, "SSH" }, { 80, "web" }, { 443, "web (secure)" }, { 445, "file sharing" }, { 139, "NetBIOS" }, { 3389, "remote desktop" },
                                                         { 8009, "Cast" }, { 62078, "Apple sync" }, { 554, "video stream" }, { 9100, "printing" }, { 8080, "web (8080)" }, { 5357, "Windows discovery" } };
                return string.Join(", ", Ports.Select(p => names.ContainsKey(p) ? names[p] : p.ToString()));
            }
        }

        public string Detail()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Name:       " + (BestName.Length > 0 ? BestName : "(none found)") + (IsMe ? "   (this PC)" : IsGateway ? "   (router)" : ""));
            foreach (var n in Names) sb.AppendLine("  " + (n.Key + ":").PadRight(10) + " " + n.Value);
            sb.AppendLine("Address:    " + Ip + "    Hardware: " + (Mac.Length > 0 ? Mac : "?"));
            sb.AppendLine("Made by:    " + (Maker ?? (RandomMac ? "unknown (private address: a phone or laptop hiding its maker)" : "unknown")));
            if (!string.IsNullOrEmpty(Model)) sb.AppendLine("Model:      " + Model);
            if (!string.IsNullOrEmpty(UpnpType)) sb.AppendLine("Device:     " + UpnpType);
            sb.AppendLine("Looks like: " + (Kind.Length > 0 ? Kind : "unknown"));
            sb.AppendLine("Answers in: " + (Rtt >= 0 ? Rtt + " ms" : "no reply to ping") + "     Services: " + (Ports.Count > 0 ? Services : "none seen"));
            sb.Append("First seen: " + (FirstSeen == default(DateTime) ? "now" : FirstSeen.ToString("d MMM yyyy HH:mm")) + (IsNew ? "   NEW on this network" : ""));
            return sb.ToString();
        }
    }

    // What the scan has met before, by hardware address: the names you gave and when each was first seen.
    static class DeviceMemory
    {
        public sealed class Memo { public string Name = "", First = ""; }
        static string FilePath { get { return Path.Combine(Settings.Folder, "devices.json"); } }
        public static Dictionary<string, Memo> Items = new Dictionary<string, Memo>();

        public static void Load()
        {
            try { if (File.Exists(FilePath)) Items = new JavaScriptSerializer().Deserialize<Dictionary<string, Memo>>(File.ReadAllText(FilePath, Encoding.UTF8)) ?? Items; }
            catch (Exception logEx) { Log.Error(logEx); }
        }

        public static void Save()
        {
            if (Settings.ReadOnly) return;
            try { Directory.CreateDirectory(Settings.Folder); File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(Items), new UTF8Encoding(false)); }
            catch (IOException logEx) { Log.Error(logEx); }
        }
    }

    static class DeviceProbe
    {
        // ---- names
        public static string NetBios(string ip)
        {
            try
            {
                using (var u = new UdpClient())
                {
                    u.Client.ReceiveTimeout = 1200;
                    var q = new List<byte> { 0x13, 0x37, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0x20 };
                    q.AddRange(Encoding.ASCII.GetBytes("CKAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"));
                    q.AddRange(new byte[] { 0, 0, 0x21, 0, 1 });
                    u.Send(q.ToArray(), q.Count, ip, 137);
                    var ep = new IPEndPoint(IPAddress.Any, 0);
                    byte[] r = u.Receive(ref ep);
                    if (r.Length < 57) return null;
                    int n = r[56];
                    for (int i = 0; i < n && 57 + i * 18 + 18 <= r.Length; i++)
                    {
                        int o = 57 + i * 18;
                        int flags = r[o + 16] << 8 | r[o + 17];
                        if (r[o + 15] == 0 && (flags & 0x8000) == 0) return Encoding.ASCII.GetString(r, o, 15).Trim();
                    }
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
            return null;
        }

        // Asks the device itself (mDNS, port 5353) what it calls itself: Apple, Android, printers and TVs answer.
        public static string Mdns(string ip)
        {
            try
            {
                var parts = ip.Split('.').Reverse().ToList();
                parts.AddRange(new[] { "in-addr", "arpa" });
                var q = new List<byte> { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
                foreach (var p in parts) { q.Add((byte)p.Length); q.AddRange(Encoding.ASCII.GetBytes(p)); }
                q.AddRange(new byte[] { 0, 0, 12, 0x80, 1 });
                using (var u = new UdpClient())
                {
                    u.Client.ReceiveTimeout = 1200;
                    u.Send(q.ToArray(), q.Count, ip, 5353);
                    var ep = new IPEndPoint(IPAddress.Any, 0);
                    byte[] r = u.Receive(ref ep);
                    int an = r[6] << 8 | r[7];
                    if (an == 0) return null;
                    int pos = 12;
                    int qd = r[4] << 8 | r[5];
                    for (int i = 0; i < qd; i++) { ReadName(r, ref pos); pos += 4; }
                    for (int i = 0; i < an && pos < r.Length; i++)
                    {
                        ReadName(r, ref pos);
                        int type = r[pos] << 8 | r[pos + 1];
                        int len = r[pos + 8] << 8 | r[pos + 9];
                        pos += 10;
                        if (type == 12) { int p2 = pos; string name = ReadName(r, ref p2); return Clean(name); }
                        pos += len;
                    }
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
            return null;
        }

        static string Clean(string n)
        {
            if (n == null) return null;
            foreach (var suf in new[] { ".local.", ".local", ".lan", ".home", ".localdomain" }) if (n.EndsWith(suf, StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - suf.Length);
            return n.Trim('.');
        }

        static string ReadName(byte[] b, ref int pos)
        {
            var sb = new StringBuilder();
            int p = pos, jumped = -1, guard = 0;
            while (p < b.Length && guard++ < 40)
            {
                int len = b[p];
                if (len == 0) { p++; break; }
                if ((len & 0xC0) == 0xC0) { if (jumped < 0) jumped = p + 2; p = (len & 0x3F) << 8 | b[p + 1]; continue; }
                sb.Append(Encoding.UTF8.GetString(b, p + 1, len)).Append('.');
                p += len + 1;
            }
            pos = jumped >= 0 ? jumped : p;
            return sb.ToString();
        }

        public static string Dns(string ip)
        {
            try { return Clean(System.Net.Dns.GetHostEntryAsync(ip).Result.HostName); }
            catch (Exception) { return null; }
        }

        // ---- UPnP / SSDP: devices announce themselves (routers, TVs, speakers, consoles, NAS, printers)
        public sealed class Upnp { public string Name, Maker, Model, Type; }

        public static Dictionary<string, Upnp> Ssdp(int seconds)
        {
            var found = new Dictionary<string, HashSet<string>>(); // ip -> LOCATION urls
            try
            {
                using (var u = new UdpClient(0))
                {
                    u.Client.ReceiveTimeout = 500;
                    var msg = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: ssdp:all\r\n\r\n");
                    for (int i = 0; i < 2; i++) { u.Send(msg, msg.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900)); }
                    var end = DateTime.Now.AddSeconds(seconds);
                    while (DateTime.Now < end)
                    {
                        try
                        {
                            var ep = new IPEndPoint(IPAddress.Any, 0);
                            string text = Encoding.ASCII.GetString(u.Receive(ref ep));
                            var m = Regex.Match(text, @"^location:\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                            if (!m.Success) continue;
                            string ip = ep.Address.ToString();
                            HashSet<string> set;
                            if (!found.TryGetValue(ip, out set)) found[ip] = set = new HashSet<string>();
                            set.Add(m.Groups[1].Value);
                        }
                        catch (SocketException) { }
                    }
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
            var result = new Dictionary<string, Upnp>();
            Parallel.ForEach(found, new ParallelOptions { MaxDegreeOfParallelism = 8 }, kv =>
            {
                foreach (var url in kv.Value.Take(4))
                {
                    var info = Describe(url);
                    if (info == null || string.IsNullOrEmpty(info.Name)) continue;
                    lock (result) { if (!result.ContainsKey(kv.Key)) result[kv.Key] = info; }
                    break;
                }
            });
            return result;
        }

        static Upnp Describe(string url)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Timeout = 2000; req.ReadWriteTimeout = 2000;
                using (var resp = req.GetResponse())
                using (var s = resp.GetResponseStream())
                {
                    var doc = new XmlDocument { XmlResolver = null };
                    doc.Load(s);
                    Func<string, string> get = n => { var e = doc.SelectSingleNode("//*[local-name()='device']/*[local-name()='" + n + "']"); return e == null ? null : e.InnerText.Trim(); };
                    string type = get("deviceType");
                    if (type != null) { var m = Regex.Match(type, @"device:([^:]+)"); type = m.Success ? m.Groups[1].Value : type; }
                    string model = get("modelName"), desc = get("modelDescription"), num = get("modelNumber");
                    return new Upnp { Name = get("friendlyName"), Maker = get("manufacturer"), Type = type, Model = string.Join(" ", new[] { model, num }.Where(x => !string.IsNullOrEmpty(x))).Trim() };
                }
            }
            catch (Exception) { return null; }
        }

        // ---- open ports: what the device offers
        static readonly int[] Probe = { 22, 80, 443, 445, 3389, 8009, 8080, 9100, 554, 62078, 5357 };

        public static List<int> Ports(string ip)
        {
            var open = new List<int>();
            Parallel.ForEach(Probe, p =>
            {
                try
                {
                    using (var c = new TcpClient())
                    {
                        var t = c.ConnectAsync(ip, p);
                        // A port that doesn't answer in time fails later, inside the disposed client: seen here,
                        // so it isn't reported as an unobserved task error (289 of them were in the log).
                        t.ContinueWith(x => { var seen = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                        bool done;
                        try { done = t.Wait(500); } catch (AggregateException) { done = false; } // refused: the port is closed
                        if (done && c.Connected) lock (open) open.Add(p);
                    }
                }
                catch (Exception logEx) { Log.Error(logEx); }
            });
            open.Sort();
            return open;
        }

        // ---- the kind of device: from what it says it is, its maker and its ports
        public static string Kind(Device d)
        {
            if (d.IsMe) return "This PC";
            if (d.IsGateway) return "Router / gateway";
            string t = (d.UpnpType ?? "").ToLowerInvariant();
            string text = ((d.Maker ?? "") + " " + (d.Model ?? "") + " " + d.BestName).ToLowerInvariant();
            if (t.Contains("internetgateway") || t.Contains("wandevice")) return "Router / gateway";
            if (t.Contains("printer") || d.Ports.Contains(9100) || Regex.IsMatch(text, @"\b(printer|laserjet|officejet|pixma|epson|brother)\b")) return "Printer";
            if (t.Contains("mediarenderer") && !text.Contains("sonos")) return "TV / media player";
            if (t.Contains("mediaserver")) return "Media server / NAS";
            if (Regex.IsMatch(text, @"sonos|echo|alexa|homepod|nest audio|speaker|soundbar|bose")) return "Smart speaker";
            if (Regex.IsMatch(text, @"chromecast|google cast|nest hub|google tv") || d.Ports.Contains(8009)) return "Cast device (Google)";
            if (Regex.IsMatch(text, @"roku|fire tv|firetv|apple tv|smarttv|\btv\b|bravia|webos|\blg\b.*tv|samsung.*tv|tizen")) return "TV / streaming";
            if (Regex.IsMatch(text, @"playstation|xbox|nintendo")) return "Game console";
            if (Regex.IsMatch(text, @"camera|hikvision|dahua|reolink|ring|arlo|wyze") || d.Ports.Contains(554)) return "Camera";
            if (Regex.IsMatch(text, @"synology|qnap|western digital|nas\b")) return "NAS / storage";
            if (Regex.IsMatch(text, @"espressif|tuya|shelly|sonoff|philips lighting|signify|tp-link smart|yeelight|ecobee|nest labs")) return "Smart home / IoT";
            if (Regex.IsMatch(text, @"raspberry")) return "Raspberry Pi";
            if (Regex.IsMatch(text, @"tp-link|netgear|asus|ubiquiti|linksys|d-link|mikrotik|zyxel|huawei|arris|technicolor|sagemcom|eero|orbi|extender|access point|\bap\b") && d.Ports.Contains(80)) return "Router / access point";
            if (d.Ports.Contains(62078) || Regex.IsMatch(text, @"iphone|ipad|\bapple\b")) return d.Ports.Contains(62078) ? "iPhone / iPad" : "Apple device";
            if (d.Ports.Contains(3389) || d.Ports.Contains(445) || d.Names.ContainsKey("NetBIOS")) return "Windows PC";
            if (Regex.IsMatch(text, @"samsung|xiaomi|oneplus|oppo|vivo|realme|motorola|pixel|huawei|android")) return "Phone / tablet";
            if (d.Ports.Contains(22)) return "Linux / server";
            if (d.RandomMac && d.Maker == null) return "Phone or laptop (private address)";
            if (Regex.IsMatch(text, @"intel|realtek|liteon|azurewave|dell|lenovo|hewlett|asustek|microsoft|msi|gigabyte")) return "Computer";
            return "";
        }
    }

    sealed class DevicesPage : Panel
    {
        readonly ListView list = Ui.List("Name", "Address", "Made by", "Looks like", "Services", "Ping");
        readonly TextBox detail = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Bottom, Height = 150, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 9F), ScrollBars = ScrollBars.Vertical };
        readonly Button scan = Ui.Btn("Scan", 80);
        readonly Button rename = Ui.Btn("Name it", 80);
        readonly Button copy = Ui.Btn("Copy details", 100);
        readonly Button open = Ui.Btn("Open in browser", 120);
        readonly Label note = Ui.Text("", true);
        readonly List<Device> devices = new List<Device>();

        public DevicesPage()
        {
            var top = Ui.Bar();
            top.Controls.AddRange(new Control[] { scan, rename, copy, open });
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 24 };
            note.Location = new Point(14, 4); foot.Controls.Add(note);
            Controls.Add(Ui.Box(list, Ui.HTeal)); Controls.Add(Ui.Box(detail, Ui.HBlue)); Controls.Add(foot); Controls.Add(top);
            list.BringToFront();
            list.MultiSelect = false;
            list.FullRowSelect = true;
            Ui.Fit(list, 180, 110, 150, 140, 150, 50);
            note.Text = "Press Scan: asks every address on your network, then each device who it is. About 15 seconds.";
            scan.Click += delegate { Scan(); };
            list.SelectedIndexChanged += delegate { ShowDetail(); };
            copy.Click += delegate { var d = Selected(); if (d != null) Clipboard.SetText(d.Detail()); };
            rename.Click += delegate { Rename(); };
            open.Click += delegate
            {
                var d = Selected();
                if (d == null) return;
                string scheme = d.Ports.Contains(443) && !d.Ports.Contains(80) ? "https" : "http";
                try { Launch.Run(scheme + "://" + d.Ip + "/"); } catch (Exception logEx) { Log.Error(logEx); }
            };
        }

        Device Selected() { return list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Tag as Device; }

        void ShowDetail()
        {
            var d = Selected();
            detail.Text = d == null ? "" : d.Detail().Replace("\n", "\r\n").Replace("\r\r", "\r");
            open.Enabled = d != null && (d.Ports.Contains(80) || d.Ports.Contains(443) || d.Ports.Contains(8080));
        }

        void Rename()
        {
            var d = Selected();
            if (d == null || d.Mac.Length == 0) return;
            using (var f = new Form { Text = "Name this device", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(340, 100), MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = Theme.Panel, ForeColor = Theme.Text })
            {
                var box = new TextBox { Location = new Point(12, 34), Width = 316, Text = d.UserName, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
                var ok = Ui.Btn("Save", 80); ok.Location = new Point(164, 64); ok.DialogResult = DialogResult.OK;
                var cancel = Ui.Btn("Cancel", 80); cancel.Location = new Point(248, 64); cancel.DialogResult = DialogResult.Cancel;
                f.Controls.AddRange(new Control[] { new Label { Text = "Your name for " + d.Mac + " (empty to clear):", Location = new Point(12, 10), AutoSize = true }, box, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                if (f.ShowDialog(this) != DialogResult.OK) return;
                d.UserName = box.Text.Trim();
                DeviceMemory.Memo memo;
                if (!DeviceMemory.Items.TryGetValue(d.Mac, out memo)) DeviceMemory.Items[d.Mac] = memo = new DeviceMemory.Memo { First = DateTime.Now.ToString("s") };
                memo.Name = d.UserName;
                DeviceMemory.Save();
                Render();
            }
        }

        void Render()
        {
            var keep = Selected();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var d in devices.OrderBy(x => int.Parse(x.Ip.Substring(x.Ip.LastIndexOf('.') + 1))))
            {
                var row = new ListViewItem((d.IsNew ? "NEW  " : "") + d.BestName) { Tag = d, Selected = keep != null && keep.Ip == d.Ip };
                row.SubItems.Add(d.Ip);
                row.SubItems.Add(d.Maker ?? (d.RandomMac ? "(private address)" : ""));
                row.SubItems.Add(d.Kind);
                row.SubItems.Add(d.Services);
                row.SubItems.Add(d.Rtt >= 0 ? d.Rtt + " ms" : "");
                if (d.IsNew) row.ForeColor = Theme.Amber;
                list.Items.Add(row);
            }
            list.EndUpdate();
            ShowDetail();
        }

        void Post(Action a) { try { BeginInvoke(a); } catch (Exception logEx) { Log.Error(logEx); } }

        async void Scan()
        {
            scan.Enabled = false; list.Items.Clear(); devices.Clear(); detail.Text = "";
            note.Text = "Looking for devices...";
            try
            {
                DeviceMemory.Load();
                string mine = null, gateway = null, myMac = "";
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var ip = ni.GetIPProperties();
                    var gw = ip.GatewayAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                    var u = ip.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                    if (gw == null || u == null) continue;
                    mine = u.Address.ToString(); gateway = gw.Address.ToString();
                    myMac = string.Join("-", ni.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
                    break;
                }
                if (mine == null) { note.Text = "Not connected to a network."; return; }
                string prefix = mine.Substring(0, mine.LastIndexOf('.') + 1);

                // 1. wake every address (also fills the ARP table) and note who answers, and how fast
                var rtt = new Dictionary<string, long>();
                var gate = new SemaphoreSlim(64);
                await Task.WhenAll(Enumerable.Range(1, 254).Select(async i =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        using (var p = new Ping())
                        {
                            var r = await p.SendPingAsync(prefix + i, 800);
                            if (r.Status == IPStatus.Success) lock (rtt) rtt[prefix + i] = r.RoundtripTime;
                        }
                    }
                    catch (Exception logEx) { Log.Error(logEx); }
                    finally { gate.Release(); }
                }));
                var arp = await Task.Run(() => ReadArp());
                var ips = new HashSet<string>(arp.Keys.Where(k => k.StartsWith(prefix)));
                foreach (var k in rtt.Keys) ips.Add(k);
                ips.Add(mine);
                bool firstRun = DeviceMemory.Items.Count == 0;
                foreach (var ip in ips)
                {
                    var d = new Device { Ip = ip, IsMe = ip == mine, IsGateway = ip == gateway };
                    string mac; if (arp.TryGetValue(ip, out mac)) d.Mac = mac;
                    if (d.IsMe) d.Mac = myMac;
                    long ms; if (rtt.TryGetValue(ip, out ms)) d.Rtt = ms;
                    if (d.Mac.Length > 0)
                    {
                        d.Maker = Oui.Maker(d.Mac);
                        d.RandomMac = Oui.IsRandom(d.Mac);
                        DeviceMemory.Memo memo;
                        if (DeviceMemory.Items.TryGetValue(d.Mac, out memo)) { d.UserName = memo.Name ?? ""; DateTime f; if (DateTime.TryParse(memo.First, out f)) d.FirstSeen = f; }
                        else { d.IsNew = !firstRun; d.FirstSeen = DateTime.Now; DeviceMemory.Items[d.Mac] = new DeviceMemory.Memo { First = DateTime.Now.ToString("s") }; }
                    }
                    d.Kind = DeviceProbe.Kind(d);
                    devices.Add(d);
                }
                DeviceMemory.Save();
                Render();
                note.Text = devices.Count + " devices. Asking each one who it is...";

                // 2. ask each device, and listen for UPnP announcements, at the same time
                var upnpTask = Task.Run(() => DeviceProbe.Ssdp(4));
                var asks = devices.Select(d => Task.Run(() =>
                {
                    var nb = Task.Run(() => DeviceProbe.NetBios(d.Ip));
                    var md = Task.Run(() => DeviceProbe.Mdns(d.Ip));
                    var dn = Task.Run(() => DeviceProbe.Dns(d.Ip));
                    var pt = Task.Run(() => DeviceProbe.Ports(d.Ip));
                    Task.WaitAll(new Task[] { nb, md, dn, pt }, 4000);
                    lock (d)
                    {
                        if (nb.IsCompleted && !string.IsNullOrEmpty(nb.Result)) d.Names["NetBIOS"] = nb.Result;
                        if (md.IsCompleted && !string.IsNullOrEmpty(md.Result)) d.Names["mDNS"] = md.Result;
                        if (dn.IsCompleted && !string.IsNullOrEmpty(dn.Result)) d.Names["DNS"] = dn.Result;
                        if (pt.IsCompleted) d.Ports.AddRange(pt.Result);
                    }
                })).ToArray();
                await Task.WhenAll(asks);
                var upnp = await upnpTask;
                foreach (var d in devices)
                {
                    DeviceProbe.Upnp u;
                    if (upnp.TryGetValue(d.Ip, out u))
                    {
                        if (!string.IsNullOrEmpty(u.Name)) d.Names["UPnP"] = u.Name;
                        d.Model = u.Model; d.UpnpType = u.Type;
                        if (d.Maker == null && !string.IsNullOrEmpty(u.Maker)) d.Maker = u.Maker;
                    }
                    d.Kind = DeviceProbe.Kind(d);
                }
                Render();
                int named = devices.Count(d => d.BestName.Length > 0), known = devices.Count(d => d.Kind.Length > 0);
                note.Text = devices.Count + " devices, " + named + " with a name, " + known + " identified. Select one for details; \"Name it\" keeps your own name.";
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
}
