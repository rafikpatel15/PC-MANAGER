// PC Manager - Speakers: Google Cast discovery (mDNS), Cast v2 session, the live WAV stream and the firewall rule.
// Ported from Speaker Cast without NuGet packages; C# 5, blocking calls meant for background threads.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace PCManager
{
    sealed class CastDevice
    {
        public string Id, Name, Model;
        public IPAddress Address;
        public int Port;
        public bool IsGroup { get { return Model != null && Model.IndexOf("Group", StringComparison.OrdinalIgnoreCase) >= 0; } }
    }

    // ---------------------------------------------------------------- discovery

    /// Finds Google Cast speakers (and speaker groups) on the local network with mDNS.
    static class CastDiscovery
    {
        const string Service = "_googlecast._tcp.local";

        sealed class Entry
        {
            public string Target = "";
            public int Port;
            public IPAddress Source;
            public readonly Dictionary<string, string> Txt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public static List<CastDevice> Scan(int milliseconds)
        {
            var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            var hosts = new Dictionary<string, IPAddress>(StringComparer.OrdinalIgnoreCase);
            byte[] query = BuildQuery();
            var mdns = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
            var sockets = new List<Socket>();
            foreach (var addr in LocalAddresses())
            {
                try
                {
                    var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    s.Bind(new IPEndPoint(addr, 0));
                    s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, addr.GetAddressBytes());
                    s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                    s.ReceiveTimeout = 250;
                    sockets.Add(s);
                }
                catch (SocketException) { }
            }

            long end = Environment.TickCount + milliseconds;
            long nextQuery = 0;
            int sent = 0;
            var buf = new byte[9000];
            while (Environment.TickCount - end < 0)
            {
                if (sent < 3 && Environment.TickCount - nextQuery >= 0)
                {
                    foreach (var s in sockets) { try { s.SendTo(query, mdns); } catch (SocketException) { } }
                    sent++;
                    nextQuery = Environment.TickCount + 800;
                }
                foreach (var s in sockets)
                {
                    try
                    {
                        while (s.Available > 0)
                        {
                            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                            int n = s.ReceiveFrom(buf, ref from);
                            try { Parse(buf, n, ((IPEndPoint)from).Address, entries, hosts); } catch (Exception logEx) { Log.Error(logEx); /* malformed packet */ }
                        }
                    }
                    catch (SocketException) { }
                }
                Thread.Sleep(40);
            }
            foreach (var s in sockets) s.Close();

            var result = new Dictionary<string, CastDevice>();
            foreach (var kv in entries)
            {
                var e = kv.Value;
                if (e.Port == 0) continue;
                IPAddress ip;
                if (!hosts.TryGetValue(e.Target, out ip)) ip = e.Source;
                if (ip == null) continue;
                string id = Txt(e, "id", kv.Key), name = Txt(e, "fn", kv.Key.Split('.')[0]);
                result[id] = new CastDevice { Id = id, Name = name, Model = Txt(e, "md", ""), Address = ip, Port = e.Port };
            }
            return result.Values.OrderBy(d => d.IsGroup).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static string Txt(Entry e, string key, string fallback)
        {
            string v;
            return e.Txt.TryGetValue(key, out v) ? v : fallback;
        }

        /// The address of this PC that the given speaker can reach us on.
        public static IPAddress LocalAddressFor(IPAddress remote)
        {
            using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                s.Connect(remote, 8009);
                return ((IPEndPoint)s.LocalEndPoint).Address;
            }
        }

        static IEnumerable<IPAddress> LocalAddresses()
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || !ni.SupportsMulticast ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    var a = ua.Address;
                    if (a.AddressFamily == AddressFamily.InterNetwork && !a.ToString().StartsWith("169.254."))
                        yield return a;
                }
            }
        }

        static byte[] BuildQuery()
        {
            var ms = new MemoryStream();
            ms.Write(new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, 0, 12); // id, flags, 1 question
            foreach (var label in Service.Split('.'))
            {
                var b = Encoding.ASCII.GetBytes(label);
                ms.WriteByte((byte)b.Length);
                ms.Write(b, 0, b.Length);
            }
            ms.Write(new byte[] { 0, 0, 12, 0, 1 }, 0, 5); // end of name, type PTR, class IN
            return ms.ToArray();
        }

        static void Parse(byte[] b, int len, IPAddress source, Dictionary<string, Entry> entries, Dictionary<string, IPAddress> hosts)
        {
            if (len < 12 || (b[2] & 0x80) == 0) return; // responses only
            int questions = b[4] << 8 | b[5];
            int records = (b[6] << 8 | b[7]) + (b[8] << 8 | b[9]) + (b[10] << 8 | b[11]);
            int off = 12;
            for (int i = 0; i < questions; i++) { ReadName(b, len, ref off); off += 4; }
            for (int i = 0; i < records && off + 10 <= len; i++)
            {
                string name = ReadName(b, len, ref off);
                if (off + 10 > len) return;
                int type = b[off] << 8 | b[off + 1];
                int rdLen = b[off + 8] << 8 | b[off + 9];
                int rd = off + 10;
                off = rd + rdLen;
                if (off > len) return;
                if (type == 12 && name.Equals(Service, StringComparison.OrdinalIgnoreCase))
                {
                    int p = rd;
                    var e = Get(entries, ReadName(b, len, ref p));
                    if (e.Source == null) e.Source = source;
                }
                else if (type == 33 && IsInstance(name) && rdLen >= 7)
                {
                    var e = Get(entries, name);
                    e.Port = b[rd + 4] << 8 | b[rd + 5];
                    int t = rd + 6;
                    e.Target = ReadName(b, len, ref t);
                    e.Source = source;
                }
                else if (type == 16 && IsInstance(name))
                {
                    var txt = Get(entries, name).Txt;
                    for (int q = rd; q < rd + rdLen;)
                    {
                        int l = b[q++];
                        if (q + l > rd + rdLen) break;
                        var kv = Encoding.UTF8.GetString(b, q, l);
                        q += l;
                        int eq = kv.IndexOf('=');
                        if (eq > 0) txt[kv.Substring(0, eq)] = kv.Substring(eq + 1);
                    }
                }
                else if (type == 1 && rdLen == 4)
                    hosts[name] = new IPAddress(new[] { b[rd], b[rd + 1], b[rd + 2], b[rd + 3] });
            }
        }

        static bool IsInstance(string name) { return name.EndsWith("." + Service, StringComparison.OrdinalIgnoreCase); }

        static Entry Get(Dictionary<string, Entry> entries, string instance)
        {
            Entry e;
            if (!entries.TryGetValue(instance, out e)) entries[instance] = e = new Entry();
            return e;
        }

        static string ReadName(byte[] b, int len, ref int off)
        {
            var sb = new StringBuilder();
            int pos = off, jumps = 0;
            bool jumped = false;
            while (pos < len && jumps < 32)
            {
                int l = b[pos];
                if (l == 0) { pos++; break; }
                if ((l & 0xC0) == 0xC0)
                {
                    if (pos + 1 >= len) break;
                    if (!jumped) { off = pos + 2; jumped = true; }
                    pos = (l & 0x3F) << 8 | b[pos + 1];
                    jumps++;
                    continue;
                }
                pos++;
                if (pos + l > len) break;
                if (sb.Length > 0) sb.Append('.');
                sb.Append(Encoding.UTF8.GetString(b, pos, l));
                pos += l;
            }
            if (!jumped) off = pos;
            return sb.ToString();
        }
    }

    // ---------------------------------------------------------------- Cast v2 session

    enum EndReason { Lost, TakenOver, StoppedOnSpeaker, StreamFailed }

    /// One Cast v2 connection to a speaker: launches the Default Media Receiver and plays our stream URL.
    sealed class CastSession : IDisposable
    {
        const string NsConnection = "urn:x-cast:com.google.cast.tp.connection";
        const string NsHeartbeat = "urn:x-cast:com.google.cast.tp.heartbeat";
        const string NsReceiver = "urn:x-cast:com.google.cast.receiver";
        const string NsMedia = "urn:x-cast:com.google.cast.media";
        const string MediaReceiverApp = "CC1AD845";
        const string Sender = "sender-0", Platform = "receiver-0";

        readonly TcpClient tcp = new TcpClient();
        readonly object writeLock = new object();
        readonly Dictionary<int, TaskCompletionSource<Dictionary<string, object>>> pending =
            new Dictionary<int, TaskCompletionSource<Dictionary<string, object>>>();
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        SslStream ssl;
        volatile bool dead;
        int nextRequest, ended;
        string transportId, sessionId;
        long mediaSessionId = -1;
        long lastHeard = Environment.TickCount;
        long ownershipChecksFrom = long.MaxValue;

        public double Volume = -1;
        public bool Muted;
        public volatile string PlayerState = "";

        /// Volume or player state changed. Raised on a background thread.
        public event Action StatusChanged;
        /// The session is over and will not recover by itself. Raised on a background thread.
        public event Action<EndReason> Ended;

        public void Connect(CastDevice device)
        {
            var ar = tcp.BeginConnect(device.Address, device.Port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(8000)) { tcp.Close(); throw new IOException("The speaker didn't answer."); }
            tcp.EndConnect(ar);
            tcp.NoDelay = true;
            ssl = new SslStream(tcp.GetStream(), false, (s, c, ch, e) => true); // speakers use self-signed certificates
            ssl.AuthenticateAsClient(device.Address.ToString(), null, SslProtocols.Tls12, false);
            new Thread(ReadLoop) { IsBackground = true, Name = "cast read" }.Start();
            new Thread(HeartbeatLoop) { IsBackground = true, Name = "cast heartbeat" }.Start();
            Send(Platform, NsConnection, Obj("type", "CONNECT"));
            HandleReceiverStatus(Request(Platform, NsReceiver, Obj("type", "GET_STATUS")));
        }

        public void Play(string url, string contentType, string title)
        {
            var launched = Request(Platform, NsReceiver, Obj("type", "LAUNCH", "appId", MediaReceiverApp));
            if (Str(launched, "type") != "RECEIVER_STATUS") throw new IOException("The speaker refused to start its media player.");
            var app = FindApp(launched, MediaReceiverApp);
            if (app == null) throw new IOException("The speaker did not start its media player.");
            transportId = Str(app, "transportId");
            string launchedSession = Str(app, "sessionId");
            Send(transportId, NsConnection, Obj("type", "CONNECT"));

            var media = Obj("contentId", url, "contentUrl", url, "contentType", contentType, "streamType", "LIVE",
                            "metadata", Obj("metadataType", 3, "title", title, "artist", "PC Manager"));
            var loaded = Request(transportId, NsMedia, Obj("type", "LOAD", "media", media, "autoplay", true,
                                                           "currentTime", 0, "sessionId", launchedSession));
            var list = Arr(loaded, "status");
            if (Str(loaded, "type") != "MEDIA_STATUS" || list == null || list.Length == 0 || Num(list[0] as Dictionary<string, object>, "mediaSessionId") < 0)
                throw new IOException("The speaker couldn't open the audio stream. Check that Windows Firewall allows PC Manager on private networks.");

            // From here on only status about *our* playback counts; notices about an earlier session
            // arrive for a moment after LOAD and must not end this one.
            mediaSessionId = (long)Num((Dictionary<string, object>)list[0], "mediaSessionId");
            sessionId = launchedSession;
            Interlocked.Exchange(ref ownershipChecksFrom, Environment.TickCount + 5000L);
            HandleMediaStatus(loaded);
        }

        /// Where the speaker is in the stream (seconds), or -1 if it can't say.
        public double GetPosition()
        {
            if (transportId == null || mediaSessionId < 0) return -1;
            var r = Request(transportId, NsMedia, Obj("type", "GET_STATUS", "mediaSessionId", mediaSessionId));
            HandleMediaStatus(r);
            var list = Arr(r, "status");
            return list != null && list.Length > 0 ? Num(list[0] as Dictionary<string, object>, "currentTime") : -1;
        }

        /// The speaker's player buffers far more than it needs (~9 s). While playing, whenever it falls more than
        /// <paramref name="trigger"/> seconds behind the live edge, this seeks forward inside its buffer to
        /// <paramref name="target"/> behind. The trigger is raised above the floor the speaker insists on so it
        /// never seeks in a loop (each seek is a short audible stall). Blocks until the session ends.
        public void KeepNearLive(Func<double> liveEdge, double target, double trigger, Action<double> report)
        {
            try
            {
                long lastSeek = 0;
                bool measureFloor = false;
                for (int tick = 0; !dead; tick++)
                {
                    Thread.Sleep(tick < 10 ? 700 : 2000); // watch closely while it settles
                    if (dead) return;
                    double pos = GetPosition(), edge = liveEdge();
                    if (pos < 0 || edge < 0) continue;
                    double lag = edge - pos;
                    if (report != null) report(lag);
                    long now = Environment.TickCount;
                    if (measureFloor && PlayerState == "PLAYING" && now - lastSeek > 3000)
                    {
                        measureFloor = false;
                        trigger = Math.Max(trigger, lag + 1.0);
                        CastLog.Write("lag floor " + lag.ToString("0.00") + "s, seeking again only above " + trigger.ToString("0.00") + "s");
                    }
                    // only while PLAYING: a seek during BUFFERING restarts its (long) buffering wait
                    bool seek = PlayerState == "PLAYING" && !measureFloor && lag > trigger && now - lastSeek > 8000;
                    if (seek) { lastSeek = now; measureFloor = true; }
                    CastLog.Write("lag " + lag.ToString("0.00") + "s player=" + PlayerState + (seek ? " -> SEEK" : ""));
                    if (seek) Seek(edge - target);
                }
            }
            catch (IOException logEx) { Log.Error(logEx); }
            catch (TimeoutException) { }
            catch (ObjectDisposedException logEx) { Log.Error(logEx); }
        }

        public void Seek(double seconds)
        {
            if (transportId == null || mediaSessionId < 0) return;
            SendQuietly(transportId, NsMedia, Obj("type", "SEEK", "requestId", Interlocked.Increment(ref nextRequest),
                                                  "mediaSessionId", mediaSessionId, "currentTime", seconds));
        }

        public void SetVolume(double level)
        {
            SendQuietly(Platform, NsReceiver, Obj("type", "SET_VOLUME", "requestId", Interlocked.Increment(ref nextRequest),
                                                  "volume", Obj("level", Math.Max(0, Math.Min(1, level)))));
        }

        public void SetMuted(bool muted)
        {
            SendQuietly(Platform, NsReceiver, Obj("type", "SET_VOLUME", "requestId", Interlocked.Increment(ref nextRequest),
                                                  "volume", Obj("muted", muted)));
        }

        /// Closes the media player on the speaker (best effort) and ends the session quietly.
        public void Stop()
        {
            if (sessionId != null && !dead)
            {
                try { Request(Platform, NsReceiver, Obj("type", "STOP", "sessionId", sessionId), 2500); }
                catch (Exception logEx) { Log.Error(logEx); }
            }
            Dispose();
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref ended, 1);
            dead = true;
            FailPending();
            try { if (ssl != null) ssl.Dispose(); } catch (Exception logEx) { Log.Error(logEx); }
            tcp.Close();
        }

        void End(EndReason reason)
        {
            if (Interlocked.Exchange(ref ended, 1) != 0) return;
            CastLog.Write("session ended: " + reason);
            dead = true;
            FailPending();
            try { if (ssl != null) ssl.Dispose(); } catch (Exception logEx) { Log.Error(logEx); }
            var h = Ended;
            if (h != null) h(reason);
        }

        void FailPending()
        {
            lock (pending)
            {
                foreach (var t in pending.Values) t.TrySetException(new IOException("The connection to the speaker closed."));
                pending.Clear();
            }
        }

        Dictionary<string, object> Request(string dst, string ns, Dictionary<string, object> payload) { return Request(dst, ns, payload, 20000); }

        Dictionary<string, object> Request(string dst, string ns, Dictionary<string, object> payload, int timeoutMs)
        {
            int id = Interlocked.Increment(ref nextRequest);
            payload["requestId"] = id;
            var tcs = new TaskCompletionSource<Dictionary<string, object>>();
            lock (pending) pending[id] = tcs;
            try
            {
                Send(dst, ns, payload);
                if (!tcs.Task.Wait(timeoutMs)) throw new TimeoutException("The speaker didn't answer.");
                return tcs.Task.Result;
            }
            catch (AggregateException ex) { throw ex.InnerException ?? ex; }
            finally { lock (pending) pending.Remove(id); }
        }

        void SendQuietly(string dst, string ns, Dictionary<string, object> payload)
        {
            try { Send(dst, ns, payload); } catch (Exception logEx) { Log.Error(logEx); }
        }

        void Send(string dst, string ns, Dictionary<string, object> payload)
        {
            var frame = Encode(Sender, dst, ns, json.Serialize(payload));
            lock (writeLock)
            {
                if (dead) throw new IOException("The connection to the speaker closed.");
                ssl.Write(frame, 0, frame.Length);
                ssl.Flush();
            }
        }

        static void ReadExactly(Stream s, byte[] buf, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buf, got, count - got);
                if (n <= 0) throw new IOException("The speaker closed the connection.");
                got += n;
            }
        }

        void ReadLoop()
        {
            var head = new byte[4];
            try
            {
                while (!dead)
                {
                    ReadExactly(ssl, head, 4);
                    int len = head[0] << 24 | head[1] << 16 | head[2] << 8 | head[3];
                    if (len <= 0 || len > 1 << 20) throw new IOException("Bad message from the speaker.");
                    var body = new byte[len];
                    ReadExactly(ssl, body, len);
                    Interlocked.Exchange(ref lastHeard, Environment.TickCount);
                    string source, ns, text;
                    Decode(body, out source, out ns, out text);
                    if (text == null) continue;
                    var msg = json.DeserializeObject(text) as Dictionary<string, object>;
                    if (msg != null) Dispatch(source, ns, msg);
                }
            }
            catch (Exception) { if (!dead) End(EndReason.Lost); }
        }

        void HeartbeatLoop()
        {
            while (!dead)
            {
                Thread.Sleep(5000);
                if (dead) return;
                SendQuietly(Platform, NsHeartbeat, Obj("type", "PING"));
                if (Environment.TickCount - Interlocked.Read(ref lastHeard) > 20000) End(EndReason.Lost);
            }
        }

        void Dispatch(string source, string ns, Dictionary<string, object> msg)
        {
            string type = Str(msg, "type");
            if (ns == NsHeartbeat)
            {
                if (type == "PING") SendQuietly(source, NsHeartbeat, Obj("type", "PONG"));
                return;
            }
            if (ns == NsConnection && type == "CLOSE")
            {
                End(source == transportId ? EndReason.StoppedOnSpeaker : EndReason.Lost);
                return;
            }
            int requestId = (int)Num(msg, "requestId");
            if (requestId > 0)
            {
                TaskCompletionSource<Dictionary<string, object>> tcs = null;
                lock (pending) { if (pending.TryGetValue(requestId, out tcs)) pending.Remove(requestId); }
                if (tcs != null) tcs.TrySetResult(msg);
            }
            if (type == "RECEIVER_STATUS") HandleReceiverStatus(msg);
            else if (type == "MEDIA_STATUS") HandleMediaStatus(msg);
        }

        void HandleReceiverStatus(Dictionary<string, object> msg)
        {
            var status = Sub(msg, "status");
            if (status == null) return;
            var vol = Sub(status, "volume");
            if (vol != null)
            {
                double level = Num(vol, "level");
                if (level >= 0) Volume = level;
                object m;
                if (vol.TryGetValue("muted", out m) && m is bool) Muted = (bool)m;
            }
            if (sessionId != null && Environment.TickCount - Interlocked.Read(ref ownershipChecksFrom) >= 0)
            {
                var apps = Arr(status, "applications");
                bool ours = apps != null && apps.OfType<Dictionary<string, object>>().Any(a => Str(a, "sessionId") == sessionId);
                if (!ours)
                {
                    CastLog.Write("receiver no longer runs our session");
                    End(apps != null && apps.Length > 0 ? EndReason.TakenOver : EndReason.StoppedOnSpeaker);
                    return;
                }
            }
            var h = StatusChanged;
            if (h != null) h();
        }

        void HandleMediaStatus(Dictionary<string, object> msg)
        {
            var list = Arr(msg, "status");
            if (mediaSessionId < 0 || list == null) return;
            var s = list.OfType<Dictionary<string, object>>().FirstOrDefault(x => (long)Num(x, "mediaSessionId") == mediaSessionId);
            if (s == null) return; // about some other (older) playback
            string old = PlayerState, st = Str(s, "playerState");
            if (st.Length > 0) PlayerState = st;
            if (old != PlayerState) CastLog.Write("player " + old + " -> " + PlayerState + " " + Str(s, "idleReason"));
            if (PlayerState == "IDLE")
            {
                switch (Str(s, "idleReason"))
                {
                    case "CANCELLED": End(EndReason.StoppedOnSpeaker); return;
                    case "INTERRUPTED": End(EndReason.TakenOver); return;
                    case "ERROR":
                    case "FINISHED": End(EndReason.StreamFailed); return;
                }
            }
            var h = StatusChanged;
            if (h != null) h();
        }

        static Dictionary<string, object> FindApp(Dictionary<string, object> msg, string appId)
        {
            var status = Sub(msg, "status");
            var apps = status == null ? null : Arr(status, "applications");
            return apps == null ? null : apps.OfType<Dictionary<string, object>>().FirstOrDefault(a => Str(a, "appId") == appId);
        }

        // ---- tiny JSON helpers (JavaScriptSerializer gives Dictionary / object[] / numbers) ----

        static Dictionary<string, object> Obj(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }

        static double Num(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null || v is string || v is bool) return -1;
            try { return Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture); } catch (Exception) { return -1; }
        }

        static Dictionary<string, object> Sub(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }

        static object[] Arr(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return null;
            var a = v as object[];
            if (a != null) return a;
            var l = v as System.Collections.ArrayList;
            return l == null ? null : l.ToArray();
        }

        // ---- CastMessage protobuf, written by hand (it only has six fields) ----

        static byte[] Encode(string source, string destination, string ns, string payload)
        {
            var ms = new MemoryStream();
            ms.Write(new byte[4], 0, 4); // length prefix, filled in below
            WriteVarintField(ms, 1, 0); // protocol_version CASTV2_1_0
            WriteStringField(ms, 2, source);
            WriteStringField(ms, 3, destination);
            WriteStringField(ms, 4, ns);
            WriteVarintField(ms, 5, 0); // payload_type STRING
            WriteStringField(ms, 6, payload);
            var frame = ms.ToArray();
            int len = frame.Length - 4;
            frame[0] = (byte)(len >> 24); frame[1] = (byte)(len >> 16); frame[2] = (byte)(len >> 8); frame[3] = (byte)len;
            return frame;
        }

        static void Decode(byte[] b, out string source, out string ns, out string payload)
        {
            source = ""; ns = ""; payload = null;
            int pos = 0;
            while (pos < b.Length)
            {
                ulong key = ReadVarint(b, ref pos);
                int field = (int)(key >> 3);
                switch ((int)(key & 7))
                {
                    case 0: ReadVarint(b, ref pos); break;
                    case 1: pos += 8; break;
                    case 5: pos += 4; break;
                    case 2:
                        int len = (int)ReadVarint(b, ref pos);
                        if (len < 0 || pos + len > b.Length) { payload = null; return; }
                        if (field == 2 || field == 4 || field == 6)
                        {
                            var s = Encoding.UTF8.GetString(b, pos, len);
                            if (field == 2) source = s; else if (field == 4) ns = s; else payload = s;
                        }
                        pos += len;
                        break;
                    default: return;
                }
            }
        }

        static void WriteVarintField(Stream s, int field, ulong value)
        {
            WriteVarint(s, (ulong)(field << 3));
            WriteVarint(s, value);
        }

        static void WriteStringField(Stream s, int field, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            WriteVarint(s, (ulong)(field << 3 | 2));
            WriteVarint(s, (ulong)bytes.Length);
            s.Write(bytes, 0, bytes.Length);
        }

        static void WriteVarint(Stream s, ulong v)
        {
            while (v >= 0x80) { s.WriteByte((byte)(v | 0x80)); v >>= 7; }
            s.WriteByte((byte)v);
        }

        static ulong ReadVarint(byte[] b, ref int pos)
        {
            ulong v = 0;
            for (int shift = 0; pos < b.Length && shift < 64; shift += 7)
            {
                byte x = b[pos++];
                v |= (ulong)(x & 0x7F) << shift;
                if (x < 0x80) break;
            }
            return v;
        }
    }

    // ---------------------------------------------------------------- live stream

    /// Serves the live PC sound over HTTP (/live.wav) for the speaker to fetch: a never-ending WAV.
    sealed class CastStream : IDisposable
    {
        const int MaxQueuedMs = 1500; // if the network falls further behind than this, skip ahead
        const int PrefillMs = 5000;   // silence at the start so the speaker doesn't run dry; removed again by seeking

        sealed class Listener
        {
            public readonly Queue<byte[]> Queue = new Queue<byte[]>();
            public int QueuedBytes;
            public long SentBytes; // PCM bytes handed to the speaker so far = its position at the live edge
            public bool Closed;
        }

        readonly List<Listener> listeners = new List<Listener>();
        TcpListener tcp;
        long droppedBytes;

        public int Port { get; private set; }
        public int ListenerCount { get { lock (listeners) return listeners.Count; } }

        /// Seconds of audio sent on the newest connection (the stream position of the live edge), or -1.
        public double LiveEdgeSeconds
        {
            get
            {
                lock (listeners)
                    return listeners.Count == 0 ? -1 : Interlocked.Read(ref listeners[listeners.Count - 1].SentBytes) / (double)Loopback.BytesPerSecond;
            }
        }

        /// Seconds of sound skipped so far because the network couldn't keep up.
        public double DroppedSeconds { get { return Interlocked.Read(ref droppedBytes) / (double)Loopback.BytesPerSecond; } }

        public void Start(int preferredPort)
        {
            foreach (int port in new[] { preferredPort, 0 })
            {
                try { tcp = new TcpListener(IPAddress.Any, port); tcp.Start(); break; }
                catch (SocketException) { tcp = null; }
            }
            if (tcp == null) throw new IOException("Could not open a network port for the audio stream.");
            Port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            new Thread(AcceptLoop) { IsBackground = true, Name = "cast accept" }.Start();
        }

        public void Push(byte[] pcm, int count)
        {
            byte[] copy = null;
            long limit = (long)Loopback.BytesPerSecond * MaxQueuedMs / 1000;
            lock (listeners)
            {
                foreach (var l in listeners)
                {
                    lock (l)
                    {
                        if (l.QueuedBytes > limit) { Interlocked.Add(ref droppedBytes, count); continue; }
                        if (copy == null) { copy = new byte[count]; Buffer.BlockCopy(pcm, 0, copy, 0, count); }
                        l.Queue.Enqueue(copy);
                        l.QueuedBytes += count;
                        Monitor.Pulse(l);
                    }
                }
            }
        }

        public void Dispose()
        {
            try { if (tcp != null) tcp.Stop(); } catch (Exception logEx) { Log.Error(logEx); }
            lock (listeners)
                foreach (var l in listeners) lock (l) { l.Closed = true; Monitor.PulseAll(l); }
        }

        void AcceptLoop()
        {
            while (true)
            {
                TcpClient client;
                try { client = tcp.AcceptTcpClient(); }
                catch (Exception) { return; }
                // A speaker (or its group) needs a few connections at most: refuse a crowd, so a stray
                // device on the network cannot pile up threads or take over the sound.
                if (ListenerCount >= 4) { try { client.Close(); } catch (Exception logEx) { Log.Error(logEx); } continue; }
                new Thread(() => Serve(client)) { IsBackground = true, Name = "cast serve" }.Start();
            }
        }

        void Serve(TcpClient client)
        {
            using (client)
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                string request = ReadRequestLine(stream);
                if (request == null) return;
                var parts = request.Split(' ');
                string method = parts[0], path = parts.Length > 1 ? parts[1].Split('?')[0] : "/";
                try
                {
                    if (!path.Equals("/live.wav", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteAscii(stream, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        return;
                    }
                    WriteAscii(stream, "HTTP/1.1 200 OK\r\nContent-Type: audio/wav\r\n" +
                        "Cache-Control: no-cache, no-store\r\nAccess-Control-Allow-Origin: *\r\nConnection: close\r\n\r\n");
                    if (method == "HEAD") return;
                }
                catch (Exception) { return; }

                var listener = new Listener();
                lock (listeners) listeners.Add(listener);
                CastLog.Write("speaker connected to the stream");
                try
                {
                    var header = WavHeader();
                    stream.Write(header, 0, header.Length);
                    var prefill = new byte[Loopback.BytesPerSecond * PrefillMs / 1000];
                    stream.Write(prefill, 0, prefill.Length);
                    Interlocked.Add(ref listener.SentBytes, prefill.Length);

                    for (;;)
                    {
                        byte[] chunk;
                        lock (listener)
                        {
                            while (listener.Queue.Count == 0 && !listener.Closed) Monitor.Wait(listener, 1000);
                            if (listener.Closed && listener.Queue.Count == 0) break;
                            if (listener.Queue.Count == 0) continue;
                            chunk = listener.Queue.Dequeue();
                            listener.QueuedBytes -= chunk.Length;
                        }
                        stream.Write(chunk, 0, chunk.Length);
                        Interlocked.Add(ref listener.SentBytes, chunk.Length);
                    }
                }
                catch (Exception logEx) { Log.Error(logEx); /* the speaker hung up */ }
                finally
                {
                    lock (listeners) listeners.Remove(listener);
                    CastLog.Write("speaker left the stream");
                }
            }
        }

        static byte[] WavHeader()
        {
            // A never-ending WAV: sizes set to "unknown" so the player keeps reading.
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(uint.MaxValue); w.Write(Encoding.ASCII.GetBytes("WAVE"));
            w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(Loopback.OutRate);
            w.Write(Loopback.BytesPerSecond); w.Write((short)4); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(uint.MaxValue);
            return ms.ToArray();
        }

        static void WriteAscii(Stream s, string text)
        {
            var b = Encoding.ASCII.GetBytes(text);
            s.Write(b, 0, b.Length);
        }

        static string ReadRequestLine(NetworkStream s)
        {
            s.ReadTimeout = 5000;
            var buf = new byte[8192];
            int len = 0;
            try
            {
                while (len < buf.Length)
                {
                    int n = s.Read(buf, len, buf.Length - len);
                    if (n <= 0) return null;
                    len += n;
                    var text = Encoding.ASCII.GetString(buf, 0, len);
                    int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (end >= 0) { s.ReadTimeout = Timeout.Infinite; return text.Substring(0, text.IndexOf("\r\n", StringComparison.Ordinal)); }
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
            return null;
        }
    }

    // ---------------------------------------------------------------- firewall

    /// The speaker connects back to this PC to fetch the audio, so Windows Firewall must allow us in.
    static class CastFirewall
    {
        const string RuleName = "PC Manager";

        /// True when an inbound allow rule exists for this exe (also true when we can't tell: don't nag).
        public static bool IsAllowed()
        {
            try
            {
                var psi = new ProcessStartInfo("netsh", "advfirewall firewall show rule name=\"" + RuleName + "\" verbose")
                { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
                using (var p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(5000);
                    return output.IndexOf(Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch (Exception) { return true; }
        }

        /// Adds the rule (private and domain networks only). Shows the Windows admin prompt; false if declined.
        public static bool Allow()
        {
            string args = "/c netsh advfirewall firewall delete rule name=\"" + RuleName + "\" >nul & " +
                          "netsh advfirewall firewall add rule name=\"" + RuleName + "\" dir=in action=allow program=\"" +
                          Application.ExecutablePath + "\" enable=yes profile=private,domain protocol=tcp";
            try
            {
                using (var p = Process.Start(new ProcessStartInfo("cmd.exe", args)
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }))
                    p.WaitForExit(30000);
                return IsAllowed();
            }
            catch (Exception) { return false; } // the user said no to the admin prompt
        }
    }
}
