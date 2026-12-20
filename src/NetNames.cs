// PC Manager - names for the Network monitor: DnsCache (the site names this PC looked up, from Windows' own
// DNS cache, read locally) and NetWords (who runs a site, what a port is for).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;

namespace PCManager
{
    // Windows' DNS cache, read locally (no network): which names this PC looked up and the addresses they
    // gave, so a connection to 157.240.3.35 shows as www.facebook.com. Names that are only the far end
    // of an alias (CDN names) lose to the name the app asked for.
    static class DnsCache
    {
        [DllImport("dnsapi.dll")] static extern bool DnsGetCacheDataTable(out IntPtr table);
        [DllImport("dnsapi.dll")] static extern void DnsFree(IntPtr p, int type);
        [DllImport("dnsapi.dll", CharSet = CharSet.Unicode, EntryPoint = "DnsQuery_W")]
        static extern int DnsQuery(string name, ushort type, uint options, IntPtr extra, out IntPtr results, IntPtr reserved);
        [DllImport("dnsapi.dll")] static extern void DnsRecordListFree(IntPtr list, int type);
        const uint NoWireQuery = 0x10;
        const ushort TypeA = 1, TypeCname = 5, TypeAaaa = 28;

        static readonly Dictionary<string, Tuple<string, int>> byIp = new Dictionary<string, Tuple<string, int>>(); // ip -> (name, rank)
        static readonly HashSet<string> asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static DateTime lastRead = DateTime.MinValue, lastFull = DateTime.MinValue;

        public static string Name(string ip)
        {
            lock (byIp) { Tuple<string, int> t; return byIp.TryGetValue(ip, out t) ? t.Item1 : null; }
        }

        // Reads new names every few seconds; everything again each minute (addresses change).
        public static void Refresh()
        {
            if ((DateTime.Now - lastRead).TotalSeconds < 4) return;
            lastRead = DateTime.Now;
            if ((DateTime.Now - lastFull).TotalSeconds > 60) { asked.Clear(); lastFull = DateTime.Now; }
            var names = new List<string>();
            IntPtr table;
            try { if (!DnsGetCacheDataTable(out table)) return; }
            catch (EntryPointNotFoundException ex) { Log.Error(ex); return; }
            int ps = IntPtr.Size;
            for (IntPtr e = table; e != IntPtr.Zero;)
            {
                IntPtr next = Marshal.ReadIntPtr(e), name = Marshal.ReadIntPtr(e, ps);
                if (name != IntPtr.Zero) { var s = Marshal.PtrToStringUni(name); if (!string.IsNullOrEmpty(s)) names.Add(s.ToLowerInvariant()); DnsFree(name, 0); }
                DnsFree(e, 0);
                e = next;
            }
            foreach (var n in names.Distinct())
            {
                if (!asked.Add(n)) continue;
                Query(n, TypeA);
                Query(n, TypeAaaa);
            }
        }

        static void Query(string name, ushort type)
        {
            IntPtr list;
            if (DnsQuery(name, type, NoWireQuery, IntPtr.Zero, out list, IntPtr.Zero) != 0 || list == IntPtr.Zero) return;
            try
            {
                int ps = IntPtr.Size, data = ps == 8 ? 32 : 24, typeAt = 2 * ps;
                bool alias = false;
                for (IntPtr r = list; r != IntPtr.Zero; r = Marshal.ReadIntPtr(r))
                {
                    ushort t = (ushort)Marshal.ReadInt16(r, typeAt);
                    if (t == TypeCname) { alias = true; continue; }
                    string ip = null;
                    if (t == TypeA) ip = new IPAddress((uint)Marshal.ReadInt32(r, data)).ToString();
                    else if (t == TypeAaaa) { var b = new byte[16]; Marshal.Copy(r + data, b, 0, 16); ip = new IPAddress(b).ToString(); }
                    if (ip == null) continue;
                    // The name an app asked for (it has an alias chain, or is short) beats a CDN's own name.
                    int rank = (alias ? 2 : 1) * 1000 - name.Length;
                    lock (byIp)
                    {
                        Tuple<string, int> old;
                        if (!byIp.TryGetValue(ip, out old) || rank > old.Item2) byIp[ip] = Tuple.Create(name, rank);
                    }
                }
            }
            finally { DnsRecordListFree(list, 1); }
        }
    }

    // Plain words for who runs a site and what a port is for.
    static class NetWords
    {
        static readonly string[][] Companies =
        {
            new[] { "Meta (Facebook)", "facebook.com", "facebook.net", "fbcdn.net", "fbsbx.com", "messenger.com" },
            new[] { "Meta (Instagram)", "instagram.com", "cdninstagram.com" },
            new[] { "Meta (WhatsApp)", "whatsapp.com", "whatsapp.net" },
            new[] { "Google", "google.com", "google.ca", "googleapis.com", "gstatic.com", "1e100.net", "googleusercontent.com", "googleadservices.com",
                    "doubleclick.net", "googlesyndication.com", "google-analytics.com", "googletagmanager.com", "gvt1.com", "gvt2.com", "withgoogle.com", "googlezip.net" },
            new[] { "Google (YouTube)", "youtube.com", "googlevideo.com", "ytimg.com", "ggpht.com", "youtu.be" },
            new[] { "Microsoft", "microsoft.com", "msn.com", "live.com", "office.com", "office.net", "office365.com", "windows.com", "windows.net", "windowsupdate.com",
                    "msedge.net", "azure.com", "azureedge.net", "azurefd.net", "cloudapp.net", "trafficmanager.net", "bing.com", "bing.net", "skype.com",
                    "microsoftonline.com", "sharepoint.com", "onedrive.com", "visualstudio.com", "msftconnecttest.com", "msauth.net", "msftauth.net", "s-msedge.net",
                    "xboxlive.com", "outlook.com", "microsoftpersonalcontent.com", "vsassets.io", "aka.ms", "teams.microsoft.com", "gfx.ms", "edge.microsoft.com" },
            new[] { "GitHub (Microsoft)", "github.com", "githubusercontent.com", "githubassets.com", "github.io" },
            new[] { "LinkedIn (Microsoft)", "linkedin.com", "licdn.com" },
            new[] { "Amazon", "amazon.com", "amazon.ca", "amazonaws.com", "cloudfront.net", "a2z.com", "media-amazon.com", "ssl-images-amazon.com", "amazontrust.com" },
            new[] { "Apple", "apple.com", "icloud.com", "mzstatic.com", "aaplimg.com", "apple-cloudkit.com", "cdn-apple.com" },
            new[] { "Akamai (delivers for many sites)", "akamai.net", "akamaiedge.net", "akamaitechnologies.com", "akamaized.net", "edgekey.net", "edgesuite.net", "akadns.net" },
            new[] { "Cloudflare (delivers for many sites)", "cloudflare.com", "cloudflare.net", "cloudflare-dns.com", "cloudflareinsights.com" },
            new[] { "Fastly (delivers for many sites)", "fastly.net", "fastly.com", "fastlylb.net" },
            new[] { "LastPass", "lastpass.com", "lastpass.eu" },
            new[] { "Anthropic (Claude)", "anthropic.com", "claude.ai", "claude.com" },
            new[] { "OpenAI", "openai.com", "chatgpt.com", "oaiusercontent.com" },
            new[] { "X (Twitter)", "twitter.com", "x.com", "twimg.com", "t.co" },
            new[] { "TikTok", "tiktok.com", "tiktokcdn.com", "tiktokv.com", "byteoversea.com", "ibytedtos.com" },
            new[] { "Netflix", "netflix.com", "nflxvideo.net", "nflximg.net", "nflxext.com", "nflxso.net" },
            new[] { "Spotify", "spotify.com", "scdn.co", "spotifycdn.com" },
            new[] { "Zoom", "zoom.us", "zoom.com" }, new[] { "Discord", "discord.com", "discord.gg", "discordapp.com", "discordapp.net", "discord.media" },
            new[] { "Dropbox", "dropbox.com", "dropboxapi.com" }, new[] { "Adobe", "adobe.com", "adobe.io", "adobedtm.com" },
            new[] { "Mozilla", "mozilla.org", "mozilla.net", "mozilla.com", "firefox.com" }, new[] { "Reddit", "reddit.com", "redd.it", "redditmedia.com", "redditstatic.com" },
            new[] { "Wikipedia", "wikipedia.org", "wikimedia.org" }, new[] { "Yahoo", "yahoo.com", "yimg.com" }, new[] { "Slack", "slack.com", "slack-edge.com" },
            new[] { "Steam (Valve)", "steampowered.com", "steamcommunity.com", "steamcontent.com", "steamstatic.com", "steamserver.net" },
            new[] { "Epic Games", "epicgames.com", "unrealengine.com" }, new[] { "NVIDIA", "nvidia.com", "geforce.com" }, new[] { "Intel", "intel.com" },
            new[] { "Rogers (internet provider)", "rogers.com" }, new[] { "Bell (internet provider)", "bell.ca", "bell.net" },
            new[] { "Firebase (Google)", "firebaseio.com", "firebaseapp.com", "web.app" }, new[] { "Sentry (error reports)", "sentry.io" },
            new[] { "Datadog (app statistics)", "datadoghq.com" }, new[] { "Segment (app statistics)", "segment.io", "segment.com" },
        };

        static readonly Dictionary<int, string> Ports = new Dictionary<int, string>
        {
            { 443, "HTTPS" }, { 80, "HTTP, not encrypted" }, { 8080, "web" }, { 8443, "HTTPS" }, { 53, "DNS" }, { 853, "secure DNS" },
            { 5228, "Google push" }, { 5223, "Apple push" }, { 5222, "chat" }, { 3478, "calls" }, { 19302, "calls" }, { 22, "SSH" }, { 21, "FTP" },
            { 25, "mail out" }, { 465, "mail out" }, { 587, "mail out" }, { 993, "mail (IMAP)" }, { 995, "mail (POP)" }, { 143, "mail (IMAP)" },
            { 3389, "Remote Desktop" }, { 445, "file sharing" }, { 139, "file sharing" }, { 135, "Windows RPC" }, { 7680, "Update sharing" },
            { 1900, "SSDP" }, { 5353, "mDNS" }, { 8008, "Chromecast" }, { 8009, "Chromecast" }, { 27017, "MongoDB" }, { 3306, "MySQL" },
            { 5432, "PostgreSQL" }, { 6379, "Redis" }, { 1883, "MQTT" }, { 8883, "MQTT" }, { 4070, "Spotify" }, { 5938, "TeamViewer" }, { 6881, "BitTorrent" },
        };

        // "edge-dgw-shv-01-yyz1.facebook.com" -> "facebook.com"; keeps three parts for co.uk, com.au and the like.
        public static string Domain(string host)
        {
            var p = host.TrimEnd('.').Split('.');
            if (p.Length <= 2) return host;
            int keep = p[p.Length - 2].Length <= 3 && p[p.Length - 1].Length == 2 ? 3 : 2;
            return string.Join(".", p, p.Length - keep, keep);
        }
        public static string Company(string host)
        {
            if (string.IsNullOrEmpty(host)) return "";
            foreach (var c in Companies)
                for (int i = 1; i < c.Length; i++)
                    if (host == c[i] || host.EndsWith("." + c[i], StringComparison.Ordinal)) return c[0];
            return "";
        }

        public static string Service(int port)
        {
            string s;
            if (Ports.TryGetValue(port, out s) && s.Length > 0) return port + "  " + s;
            return port.ToString();
        }
    }
}
