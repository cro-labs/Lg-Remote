using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LgRemote
{
    class TvException : Exception { public TvException(string m) : base(m) { } }

    /// <summary>webOS SSAP client (port 3001 wss / 3000 ws).</summary>
    class TvClient : IDisposable
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        static TvClient()
        {
            // the TV uses a self-signed certificate
            ServicePointManager.ServerCertificateValidationCallback = (s, c, ch, e) => true;
            try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; }
            catch { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }
        }

        ClientWebSocket ws, input;
        readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1), inputLock = new SemaphoreSlim(1, 1);
        readonly ConcurrentDictionary<string, TaskCompletionSource<Dictionary<string, object>>> pending =
            new ConcurrentDictionary<string, TaskCompletionSource<Dictionary<string, object>>>();
        CancellationTokenSource cts;
        int counter;
        readonly ConcurrentQueue<Dictionary<string, object>> hsQueue = new ConcurrentQueue<Dictionary<string, object>>();
        readonly SemaphoreSlim hsSignal = new SemaphoreSlim(0);

        public string Host { get; private set; }
        public string ClientKey { get; private set; }
        public bool Connected => ws != null && ws.State == WebSocketState.Open;
        public event Action Disconnected;

        public static Dictionary<string, object> Obj(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        async Task<ClientWebSocket> Open(string uri, CancellationToken ct)
        {
            var c = new ClientWebSocket();
            c.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            using (var t = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                t.CancelAfter(TimeSpan.FromSeconds(6));
                await c.ConnectAsync(new Uri(uri), t.Token);
            }
            return c;
        }

        /// <param name="onPrompt">called when the TV shows the pairing prompt</param>
        public async Task ConnectAsync(string host, string clientKey, Action onPrompt)
        {
            Dispose();
            Host = host;
            ClientKey = clientKey;
            cts = new CancellationTokenSource();

            Exception last = null;
            foreach (var uri in new[] { $"wss://{host}:3001", $"ws://{host}:3000" })
            {
                try { ws = await Open(uri, cts.Token); break; }
                catch (Exception ex) { last = ex; ws = null; }
            }
            if (ws == null) throw new TvException("The TV doesn't respond at " + host + " (" + (last?.Message ?? "") + ")");

            _ = Task.Run(ReceiveLoop);

            var resp = await Register(true);
            if (Type(resp) == "error") resp = await Register(false); // newer firmware rejects the signed manifest
            if (Type(resp) == "response" && Str(Payload(resp), "pairingType") == "PROMPT")
            {
                onPrompt?.Invoke();
                resp = await NextHandshake(TimeSpan.FromSeconds(60));
            }
            if (Type(resp) == "error") throw new TvException("Uparivanje odbijeno: " + Str(resp, "error"));
            if (Type(resp) != "registered") throw new TvException("Unexpected response from the TV.");
            var key = Str(Payload(resp), "client-key");
            if (!string.IsNullOrEmpty(key)) ClientKey = key;
        }

        async Task<Dictionary<string, object>> Register(bool signed)
        {
            // the manifest is sent as raw JSON (it has empty keys JavaScriptSerializer can't handle)
            var payload = signed ? Handshake.Signed : Handshake.Unsigned;
            if (!string.IsNullOrEmpty(ClientKey))
                payload = "{\"client-key\":" + Json.Serialize(ClientKey) + "," + payload.Substring(1);
            await Send(ws, sendLock, "{\"type\":\"register\",\"id\":\"register_0\",\"payload\":" + payload + "}");
            return await NextHandshake(TimeSpan.FromSeconds(10));
        }

        async Task<Dictionary<string, object>> NextHandshake(TimeSpan timeout)
        {
            if (!await hsSignal.WaitAsync(timeout))
                throw new TvException("The TV didn't respond in time (pairing).");
            hsQueue.TryDequeue(out var m);
            if (m == null) throw new TvException("The connection to the TV was lost.");
            return m;
        }

        async Task ReceiveLoop()
        {
            var buf = new byte[64 * 1024];
            var sb = new StringBuilder();
            try
            {
                while (ws.State == WebSocketState.Open && !cts.IsCancellationRequested)
                {
                    sb.Clear();
                    WebSocketReceiveResult r;
                    do
                    {
                        r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), cts.Token);
                        if (r.MessageType == WebSocketMessageType.Close) throw new TvException("zatvoreno");
                        sb.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
                    } while (!r.EndOfMessage);

                    Dictionary<string, object> msg;
                    try { msg = Json.DeserializeObject(sb.ToString()) as Dictionary<string, object>; } catch { continue; }
                    if (msg == null) continue;
                    var id = Str(msg, "id");
                    if (id == "register_0" || Type(msg) == "registered")
                    { hsQueue.Enqueue(msg); hsSignal.Release(); }
                    else if (id != null && pending.TryRemove(id, out var tcs))
                        tcs.TrySetResult(msg);
                }
            }
            catch { }
            foreach (var p in pending.Values) p.TrySetException(new TvException("The connection to the TV was lost."));
            pending.Clear();
            hsQueue.Enqueue(null); hsSignal.Release();
            if (!cts.IsCancellationRequested) Disconnected?.Invoke();
        }

        static async Task Send(ClientWebSocket c, SemaphoreSlim l, object o)
        {
            var bytes = Encoding.UTF8.GetBytes(o is string s ? s : Json.Serialize(o));
            await l.WaitAsync();
            try { await c.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None); }
            finally { l.Release(); }
        }

        public async Task<Dictionary<string, object>> Request(string uri, Dictionary<string, object> payload = null, int timeoutMs = 8000)
        {
            if (!Connected) throw new TvException("Not connected to the TV.");
            var id = "c" + Interlocked.Increment(ref counter);
            var tcs = new TaskCompletionSource<Dictionary<string, object>>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[id] = tcs;
            var msg = Obj("type", "request", "id", id, "uri", "ssap://" + uri);
            if (payload != null) msg["payload"] = payload;
            await Send(ws, sendLock, msg);
            if (await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs)) != tcs.Task)
            {
                pending.TryRemove(id, out _);
                throw new TvException("The TV didn't respond: " + uri);
            }
            var resp = await tcs.Task;
            if (Type(resp) == "error")
                throw new TvException(Str(resp, "error") ?? "Error");
            var pl = Payload(resp);
            if (pl.TryGetValue("returnValue", out var rv) && rv is bool b && !b)
                throw new TvException(Str(pl, "errorText") ?? Str(pl, "errorCode") ?? "The TV rejected the command.");
            return pl;
        }

        public async Task Button(string name)
        {
            if (input == null || input.State != WebSocketState.Open)
            {
                var r = await Request("com.webos.service.networkinput/getPointerInputSocket");
                input = await Open(Str(r, "socketPath"), cts.Token);
            }
            try { await Send(input, inputLock, $"type:button\nname:{name}\n\n"); }
            catch { input = null; throw; }
        }

        /// <summary>internal luna API via the alert trick (no result is returned)</summary>
        public async Task Luna(string uri, Dictionary<string, object> prms)
        {
            var lunaUri = "luna://" + uri;
            var payload = Obj("message", " ",
                "buttons", new object[] { Obj("label", "", "onClick", lunaUri, "params", prms) },
                "onclose", Obj("uri", lunaUri, "params", prms),
                "onfail", Obj("uri", lunaUri, "params", prms));
            var r = await Request("system.notifications/createAlert", payload);
            var id = Str(r, "alertId");
            if (id == null) throw new TvException("The TV didn't accept the command.");
            await Request("system.notifications/closeAlert", Obj("alertId", id));
        }

        public static Action<string> DebugLog;
        bool ssapSettingsDenied;

        /// <summary>values are sent as strings, the way the TV stores them itself ("50", "-40", "medium")</summary>
        public async Task SetSettings(string category, Dictionary<string, object> settings)
        {
            // objects (settings per input, e.g. hdmiPcMode: { hdmi1: true }) are sent as they are
            var asText = settings.ToDictionary(kv => kv.Key, kv => kv.Value is Dictionary<string, object> ? kv.Value
                                                                   : (object)(kv.Value is bool b ? (b ? "true" : "false") : kv.Value?.ToString()));
            var prms = Obj("category", category, "settings", asText);
            var what = string.Join(", ", asText.Select(kv => kv.Key + "=" + (kv.Value is Dictionary<string, object> d
                ? "{" + string.Join(",", d.Select(x => x.Key + ":" + (x.Value is bool xb ? (xb ? "true" : "false") : x.Value))) + "}" : kv.Value)));
            if (!ssapSettingsDenied)
            {
                try
                {
                    await Request("settings/setSystemSettings", prms);      // webOS 9+ (2024+)
                    DebugLog?.Invoke("Setting OK: " + what);
                    return;
                }
                catch (TvException ex)
                {
                    // newer firmware gives third-party apps limited rights (401) – go straight to luna from then on
                    if (ex.Message.Contains("401")) { ssapSettingsDenied = true; DebugLog?.Invoke("The TV doesn't allow changing settings directly (401), using the workaround"); }
                    else DebugLog?.Invoke("Setting rejected: " + what + " → " + ex.Message);
                }
            }
            await Luna("com.webos.settingsservice/setSystemSettings", prms);
            DebugLog?.Invoke("Setting (luna): " + what);
        }

        public async Task<Dictionary<string, object>> GetSettings(string category, params string[] keys)
        {
            var p = await Request("settings/getSystemSettings", Obj("category", category, "keys", keys));
            return p.TryGetValue("settings", out var s) && s is Dictionary<string, object> d ? d : new Dictionary<string, object>();
        }

        public async Task<string> ForegroundApp()
        {
            var p = await Request("com.webos.applicationManager/getForegroundAppInfo");
            return Str(p, "appId") ?? "";
        }

        public async Task SetScreen(bool on)
        {
            try { await Request(on ? "com.webos.service.tvpower/power/turnOnScreen" : "com.webos.service.tvpower/power/turnOffScreen"); }
            catch (TvException)
            {
                await Request(on ? "com.webos.service.tv.power/turnOnScreen" : "com.webos.service.tv.power/turnOffScreen",
                              Obj("standbyMode", "active"));
            }
        }

        /// <summary>returns (volume, muted); -1 if unknown</summary>
        public async Task<(int vol, bool mute)> GetVolume()
        {
            var p = await Request("audio/getVolume");
            var src = p.TryGetValue("volumeStatus", out var vs) && vs is Dictionary<string, object> d ? d : p;
            int vol = src.TryGetValue("volume", out var v) ? Convert.ToInt32(v) : -1;
            bool mute = (src.TryGetValue("muteStatus", out var m) || src.TryGetValue("muted", out m)) && m is bool mb && mb;
            return (vol, mute);
        }

        public async Task<List<(string id, string label)>> GetInputs()
        {
            var p = await Request("tv/getExternalInputList");
            var list = new List<(string, string)>();
            if (p.TryGetValue("devices", out var d) && d is IEnumerable e)
                foreach (Dictionary<string, object> dev in e.Cast<object>().OfType<Dictionary<string, object>>())
                    list.Add((Str(dev, "id"), Str(dev, "label") ?? Str(dev, "id")));
            return list;
        }

        public async Task<List<(string id, string title)>> GetApps()
        {
            var p = await Request("com.webos.applicationManager/listLaunchPoints");
            var list = new List<(string, string)>();
            if (p.TryGetValue("launchPoints", out var d) && d is IEnumerable e)
                foreach (Dictionary<string, object> a in e.Cast<object>().OfType<Dictionary<string, object>>())
                    list.Add((Str(a, "id"), Str(a, "title") ?? Str(a, "id")));
            return list.OrderBy(a => a.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public async Task<List<string>> GetMacs()
        {
            var macs = new List<string>();
            try
            {
                var p = await Request("com.webos.service.connectionmanager/getinfo");
                foreach (var k in new[] { "wiredInfo", "wifiInfo" })
                    if (p.TryGetValue(k, out var i) && i is Dictionary<string, object> d && Str(d, "macAddress") is string mac)
                        macs.Add(mac);
            }
            catch { }
            return macs;
        }

        public void Dispose()
        {
            try { cts?.Cancel(); } catch { }
            try { ws?.Abort(); ws?.Dispose(); } catch { }
            try { input?.Abort(); input?.Dispose(); } catch { }
            ws = null; input = null;
        }

        static string Type(Dictionary<string, object> m) => Str(m, "type");
        static Dictionary<string, object> Payload(Dictionary<string, object> m) =>
            m.TryGetValue("payload", out var p) && p is Dictionary<string, object> d ? d : new Dictionary<string, object>();
        public static string Str(Dictionary<string, object> m, string k) =>
            m != null && m.TryGetValue(k, out var v) && v != null ? v.ToString() : null;

        public async Task<string> PowerState()
        {
            var p = await Request("com.webos.service.tvpower/power/getPowerState", null, 3000);
            return Str(p, "state") ?? "";
        }

        /// <summary>
        /// Turns the TV on until it's really on. In “Quick Start+” standby the TV still answers on the network,
        /// so a successful connection alone doesn't mean it's on – the power state is checked.
        /// </summary>
        public static async Task<bool> EnsureOn(string ip, string key, string[] macs, int seconds, Action<string> log, CancellationToken ct = default(CancellationToken))
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            string lastState = null;
            int round = 0;
            while (DateTime.UtcNow < end && !ct.IsCancellationRequested)
            {
                round++;
                if (System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
                    try { WakeOnLan(macs, ip); } catch { }
                else if (round == 1) log?.Invoke("Network not ready yet, waiting…");
                try { await Task.Delay(2500, ct); } catch { return false; }

                if (string.IsNullOrEmpty(key)) continue;
                try
                {
                    using (var c = new TvClient())
                    {
                        var connect = c.ConnectAsync(ip, key, null);
                        if (await Task.WhenAny(connect, Task.Delay(5000)) != connect) continue;
                        await connect;
                        string state;
                        try { state = await c.PowerState(); } catch { state = "Active"; }   // older TV without that service
                        if (state != lastState) { log?.Invoke("TV state: " + state); lastState = state; }
                        if (string.IsNullOrEmpty(state) || state == "Active" || state == "Screen Saver") return true;
                        if (state == "Screen Off") { await c.SetScreen(true); log?.Invoke("Screen on"); return true; }
                        try { await c.Request("system/turnOn", null, 2000); } catch { }
                    }
                }
                catch { }
            }
            log?.Invoke("The TV didn't turn on" + (lastState != null ? " (last state: " + lastState + ")" : " (not responding on the network)"));
            return false;
        }

        // ---------- Wake-on-LAN and discovery ----------

        public static void WakeOnLan(IEnumerable<string> macs, string host)
        {
            foreach (var mac in macs)
            {
                var hex = new string(mac.Where(Uri.IsHexDigit).ToArray());
                if (hex.Length != 12) continue;
                var m = Enumerable.Range(0, 6).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
                var packet = new byte[102];
                for (int i = 0; i < 6; i++) packet[i] = 0xFF;
                for (int i = 1; i <= 16; i++) Array.Copy(m, 0, packet, i * 6, 6);

                var targets = new List<IPAddress> { IPAddress.Broadcast };
                if (IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
                {
                    var b = ip.GetAddressBytes(); b[3] = 255;
                    targets.Add(new IPAddress(b));
                }
                using (var u = new UdpClient { EnableBroadcast = true })
                    for (int round = 0; round < 3; round++)
                    {
                        foreach (var t in targets)
                            foreach (var port in new[] { 9, 7 })
                                try { u.Send(packet, packet.Length, new IPEndPoint(t, port)); } catch { }
                        Thread.Sleep(100);
                    }
            }
        }

        static List<(IPAddress addr, IPAddress mask)> LocalIPv4()
        {
            var list = new List<(IPAddress, IPAddress)>();
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && ua.IPv4Mask != null)
                        list.Add((ua.Address, ua.IPv4Mask));
            }
            return list;
        }

        public static async Task<List<(string ip, string name)>> Discover(int ms = 3000)
        {
            var found = new ConcurrentDictionary<string, string>();
            var req = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\n" +
                "ST: urn:lge-com:service:webos-second-screen:1\r\n\r\n");
            var locals = LocalIPv4();

            // 1) SSDP on each network adapter separately
            var ssdp = locals.Select(l => Task.Run(async () =>
            {
                try
                {
                    using (var u = new UdpClient(new IPEndPoint(l.addr, 0)))
                    {
                        var ep = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
                        for (int i = 0; i < 3; i++) await u.SendAsync(req, req.Length, ep);
                        var end = DateTime.UtcNow.AddMilliseconds(ms);
                        while (DateTime.UtcNow < end)
                        {
                            var t = u.ReceiveAsync();
                            if (await Task.WhenAny(t, Task.Delay(end - DateTime.UtcNow)) != t) break;
                            var r = t.Result;
                            var text = Encoding.ASCII.GetString(r.Buffer);
                            var server = text.Split('\n').FirstOrDefault(x => x.StartsWith("SERVER", StringComparison.OrdinalIgnoreCase));
                            found.TryAdd(r.RemoteEndPoint.Address.ToString(),
                                server == null ? "LG TV" : "LG TV (" + server.Substring(server.IndexOf(':') + 1).Trim() + ")");
                        }
                    }
                }
                catch { }
            })).ToList();

            // 2) if SSDP fails (firewall, VLAN, IGMP), scan the local network for an open port 3001/3000
            var scan = Task.Run(async () =>
            {
                var tasks = new List<Task>();
                using (var sem = new SemaphoreSlim(128))
                {
                    foreach (var (addr, mask) in locals)
                    {
                        var a = addr.GetAddressBytes(); var m = mask.GetAddressBytes();
                        if (m[0] != 255 || m[1] != 255) continue;           // only /16 and smaller networks
                        var bits = m.Sum(b => Convert.ToString(b, 2).Count(c => c == '1'));
                        if (bits < 22) { m[2] = 255; }                      // for large networks only our own /24
                        uint baseIp = (uint)((a[0] << 24) | (a[1] << 16) | (a[2] << 8) | a[3]) & (uint)((m[0] << 24) | (m[1] << 16) | (m[2] << 8) | m[3]);
                        uint hosts = ~(uint)((m[0] << 24) | (m[1] << 16) | (m[2] << 8) | m[3]);
                        for (uint h = 1; h < hosts && h < 1024; h++)
                        {
                            var ipU = baseIp + h;
                            var ip = new IPAddress(new[] { (byte)(ipU >> 24), (byte)(ipU >> 16), (byte)(ipU >> 8), (byte)ipU });
                            if (ip.Equals(addr)) continue;
                            await sem.WaitAsync();
                            tasks.Add(Task.Run(async () =>
                            {
                                try
                                {
                                    foreach (var port in new[] { 3001, 3000 })
                                        using (var c = new TcpClient())
                                        {
                                            var ct = c.ConnectAsync(ip, port);
                                            if (await Task.WhenAny(ct, Task.Delay(400)) == ct && c.Connected)
                                            { found.TryAdd(ip.ToString(), "TV (port " + port + ")"); break; }
                                        }
                                }
                                catch { }
                                finally { sem.Release(); }
                            }));
                        }
                    }
                    await Task.WhenAll(tasks);
                }
            });

            await Task.WhenAll(ssdp);
            if (found.IsEmpty) await scan; else _ = scan.ContinueWith(t => { });
            return found.Select(kv => (kv.Key, kv.Value)).OrderBy(x => x.Key).ToList();
        }
    }
}
