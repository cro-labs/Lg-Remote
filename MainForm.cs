using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LgRemote
{
    /// <summary>One TV the app knows about.</summary>
    class TvEntry
    {
        public string Name = "", Ip = "", Key = "", Mac = "";
        public string PcInput = "";       // "" = any input
        public string Display = "";       // Windows display (device path) this TV is; "" = automatic
        public bool Active = true;        // last known: enabled as a display in Windows (used by the service)
        public string Label => !string.IsNullOrEmpty(Name) ? Name : !string.IsNullOrEmpty(Ip) ? Ip : "New TV";
    }

    class Config
    {
        public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LG TV Remote");
        public static string FilePath = Path.Combine(Dir, "settings.ini");
        static readonly string OldFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LG Daljinski", "postavke.ini");
        public List<TvEntry> Tvs = new List<TvEntry>();
        public int CurrentTv;
        public bool FollowDisplays;       // turn TVs on/off when they are enabled/disabled as a display in Windows
        /// <summary>The TV selected in the app (remote, picture, …). Power on/off with the PC applies to all TVs.</summary>
        public TvEntry Cur
        {
            get
            {
                if (Tvs.Count == 0) Tvs.Add(new TvEntry());
                if (CurrentTv < 0 || CurrentTv >= Tvs.Count) CurrentTv = 0;
                return Tvs[CurrentTv];
            }
        }
        public string Ip { get => Cur.Ip; set => Cur.Ip = value; }
        public string Key { get => Cur.Key; set => Cur.Key = value; }
        public string Mac { get => Cur.Mac; set => Cur.Mac = value; }
        public string PcInput { get => Cur.PcInput; set => Cur.PcInput = value; }
        public bool AutoStart, OnStartup, OnWake, OffShutdown, OffSleep, WakeOnInput = true;
        public bool? OffRestartRaw;
        public bool OffRestart { get => OffRestartRaw ?? OffShutdown; set => OffRestartRaw = value; }
        public int DisplayOffAction;      // 0 nothing, 1 turn off the TV screen, 2 turn off the TV
        public int IdleMinutes;           // own idle timer: 0 off, otherwise minutes without mouse/keyboard
        public int IdleAction = 1;        // 1 turn off the TV screen, 2 turn off the TV
        public bool IdleSkipFullscreen = true, IdleSkipVideo = true;
        public string MyProfile = "";     // old single profile (taken over as “My profile”)
        public List<(string name, string data)> Profiles = new List<(string, string)>();   // user picture profiles: "key:value;key:value"
        public long UpdateCheck;          // ticks of the last update check
        public bool ServiceWanted;
        public string LastProfile = "";   // last applied profile: "p:<name>" built-in, "u:<name>" user        // the user installed the service (so the app can notice when Windows removes or stops it)
        public string AdvLast = "";       // last values sent for options the TV won't report: "key:value;key:value"
        public string Lang = DefaultLang();

        // first start: follow the Windows display language
        static string DefaultLang()
        {
            var l = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return l == "hr" || l == "bs" || l == "sr" ? "hr" : l == "de" ? "de" : "en";
        }

        public static Config Load()
        {
            var c = new Config();
            var legacy = new TvEntry();
            try
            {
                // settings from older versions (%APPDATA%\LG Daljinski\postavke.ini) are taken over once
                if (!File.Exists(FilePath) && File.Exists(OldFile) && FilePath.StartsWith(Dir))
                {
                    Directory.CreateDirectory(Dir);
                    File.Copy(OldFile, FilePath);
                }
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var i = line.IndexOf('=');
                    if (i < 0) continue;
                    var k = line.Substring(0, i).Trim(); var v = line.Substring(i + 1).Trim();
                    switch (k)
                    {
                        // single-TV settings from older versions
                        case "ip": legacy.Ip = v; break;
                        case "key": legacy.Key = v; break;
                        case "mac": legacy.Mac = v; break;
                        case "tv":
                            {
                                var f = v.Split('|');
                                string F(int i) => i < f.Length ? f[i] : "";
                                c.Tvs.Add(new TvEntry { Name = F(0), Ip = F(1), Key = F(2), Mac = F(3), PcInput = F(4), Display = F(5), Active = F(6) != "0" });
                                break;
                            }
                        case "currenttv": int.TryParse(v, out c.CurrentTv); break;
                        case "followdisplays": c.FollowDisplays = v == "1"; break;
                        case "autostart": c.AutoStart = v == "1"; break;
                        case "onstartup": c.OnStartup = v == "1"; break;
                        case "onwake": c.OnWake = v == "1"; break;
                        case "offshutdown": c.OffShutdown = v == "1"; break;
                        case "offsleep": c.OffSleep = v == "1"; break;
                        case "displayoff": int.TryParse(v, out c.DisplayOffAction); break;
                        case "idleminutes": int.TryParse(v, out c.IdleMinutes); break;
                        case "idleaction": c.IdleAction = v == "2" ? 2 : 1; break;
                        case "idleskipfullscreen": c.IdleSkipFullscreen = v != "0"; break;
                        case "idleskipvideo": c.IdleSkipVideo = v != "0"; break;
                        case "pcinput": legacy.PcInput = v; break;
                        case "wakeoninput": c.WakeOnInput = v != "0"; break;
                        case "offrestart": c.OffRestartRaw = v == "1"; break;
                        case "myprofile": c.MyProfile = v; break;
                        case "profile":
                            {
                                int p = v.IndexOf('|');
                                if (p > 0) c.Profiles.Add((v.Substring(0, p), v.Substring(p + 1)));
                                break;
                            }
                        case "lang": c.Lang = v; break;
                        case "advlast": c.AdvLast = v; break;
                        case "updatecheck": long.TryParse(v, out c.UpdateCheck); break;
                        case "service": c.ServiceWanted = v == "1"; break;
                        case "lastprofile": c.LastProfile = v; break;
                    }
                }
            }
            catch { }
            if (c.Tvs.Count == 0 && (legacy.Ip != "" || legacy.PcInput != "")) c.Tvs.Add(legacy);
            if (c.Profiles.Count == 0 && !string.IsNullOrEmpty(c.MyProfile)) c.Profiles.Add(("My profile", c.MyProfile));
            c.MyProfile = "";
            return c;
        }

        static string B(bool b) => b ? "1" : "0";

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var lines = new List<string> { "currenttv=" + CurrentTv, "followdisplays=" + B(FollowDisplays),
                    "autostart=" + B(AutoStart), "onstartup=" + B(OnStartup), "onwake=" + B(OnWake),
                    "offshutdown=" + B(OffShutdown), "offsleep=" + B(OffSleep),
                    "displayoff=" + DisplayOffAction, "idleminutes=" + IdleMinutes, "idleaction=" + IdleAction,
                    "idleskipfullscreen=" + B(IdleSkipFullscreen), "idleskipvideo=" + B(IdleSkipVideo), "wakeoninput=" + B(WakeOnInput), "offrestart=" + B(OffRestart), "lang=" + Lang, "advlast=" + AdvLast, "updatecheck=" + UpdateCheck, "service=" + B(ServiceWanted), "lastprofile=" + LastProfile };
                string Clean(string x) => (x ?? "").Replace("|", "/").Replace("\r", "").Replace("\n", "");
                foreach (var t in Tvs)
                    if (t.Ip != "" || Tvs.Count == 1) lines.Add("tv=" + string.Join("|", Clean(t.Name), Clean(t.Ip), Clean(t.Key), Clean(t.Mac), Clean(t.PcInput), Clean(t.Display), t.Active ? "1" : "0"));
                foreach (var p in Profiles) lines.Add("profile=" + p.name.Replace("|", "/") + "|" + p.data);
                File.WriteAllLines(FilePath, lines);
            }
            catch { }
        }
    }

    partial class MainForm : Form
    {
        readonly Config cfg = Config.Load();
        TvClient tv;
        bool connecting, volUpdating;

        readonly TextBox txtIp = new TextBox { Width = 150 };
        readonly Label lblStatus = new Label { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(10, 8, 0, 0) };
        readonly TrackBar trkVol = new TrackBar { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 300, Height = 45 };
        readonly Label lblVol = new Label { AutoSize = true, Text = "–", Font = new Font("Segoe UI", 14f, FontStyle.Bold), Margin = new Padding(6, 6, 0, 0), Width = 50 };
        readonly Button btnMute;
        readonly FlowLayoutPanel inputsPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        readonly ComboBox cmbApps = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
        readonly TextBox txtToast = new TextBox { Width = 330 };
        List<(string id, string title)> apps = new List<(string, string)>();
        bool muted;

        internal static readonly Color Dark = Color.FromArgb(55, 71, 79), Red = Color.FromArgb(198, 40, 40),
                              Green = Color.FromArgb(46, 125, 50), Wine = Color.FromArgb(165, 0, 52);
        static Color Blue => Theme.Accent;   // accent color from Windows

        public MainForm()
        {
            Text = "LG TV Remote";
            Font = new Font(System.Drawing.FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI", 10f);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Padding = new Padding(14, 10, 14, 6) };

            // --- connection ---
            var conn = Row();
            conn.Controls.Add(new Label { Text = "TV IP:", AutoSize = true, Margin = new Padding(0, 8, 4, 0) });
            txtIp.Text = cfg.Ip;
            txtIp.Margin = new Padding(0, 4, 6, 0);
            conn.Controls.Add(txtIp);
            conn.Controls.Add(Btn("Find", Dark, async () => await Discover(), 110, Icons.Search));
            conn.Controls.Add(Btn("Connect", Blue, async () => await Connect(true), 100, Icons.Link));
            conn.Controls.Add(lblStatus);
            root.Controls.Add(conn);

            // --- power ---
            var power = Group("Power", Icons.Power);
            power.Controls.Add(Btn("Turn on", Green, async () => await PowerOn(), 140, Icons.Power));
            power.Controls.Add(Btn("Turn off", Red, () => Do(() => tv.Request("system/turnOff")), 140, Icons.Power));
            power.Controls.Add(Btn("Screen off", Dark, () => Do(ScreenOffManual), 150, Icons.Tv));
            power.Controls.Add(Btn("Screen on", Dark, () => Do(() => tv.SetScreen(true)), 150, Icons.Tv));
            root.Controls.Add(power.Parent);

            // --- volume ---
            var sound = Group("Zvuk", Icons.Volume);
            sound.Controls.Add(Btn(Icons.Available ? "" : "−", Dark, () => Do(async () => { await tv.Request("audio/volumeDown"); await RefreshVolume(); }), 44, Icons.Minus));
            trkVol.Margin = new Padding(4, 6, 4, 0);
            trkVol.Scroll += async (s, e) =>
            {
                lblVol.Text = trkVol.Value.ToString();
                if (volUpdating) return;
                var v = trkVol.Value;
                await Task.Delay(150);
                if (v == trkVol.Value) await Do(() => tv.Request("audio/setVolume", TvClient.Obj("volume", v)));
            };
            sound.Controls.Add(trkVol);
            sound.Controls.Add(Btn(Icons.Available ? "" : "+", Dark, () => Do(async () => { await tv.Request("audio/volumeUp"); await RefreshVolume(); }), 44, Icons.Plus));
            sound.Controls.Add(lblVol);
            btnMute = Btn("Mute", Dark, () => Do(async () => { await tv.Request("audio/setMute", TvClient.Obj("mute", !muted)); await RefreshVolume(); }), 130, Icons.Mute);
            sound.Controls.Add(btnMute);
            root.Controls.Add(sound.Parent);

            // --- inputs ---
            var inputs = Group("Inputs", Icons.Input);
            inputs.Controls.Add(inputsPanel);
            SetInputs(Enumerable.Range(1, 4).Select(i => ($"HDMI_{i}", $"HDMI {i}")).ToList());
            root.Controls.Add(inputs.Parent);

            // --- remote ---
            var remote = Group("Remote  ·  keyboard: arrows, Enter, Backspace, Esc, H", Icons.Settings);
            var pad = new TableLayoutPanel { ColumnCount = 3, RowCount = 3, AutoSize = true, Margin = new Padding(0, 0, 20, 0) };
            pad.Controls.Add(Key(Icons.Available ? "" : "▲", "UP", null, Icons.Up), 1, 0);
            pad.Controls.Add(Key(Icons.Available ? "" : "◀", "LEFT", null, Icons.Left), 0, 1);
            pad.Controls.Add(Key("OK", "ENTER", Blue), 1, 1);
            pad.Controls.Add(Key(Icons.Available ? "" : "▶", "RIGHT", null, Icons.Right), 2, 1);
            pad.Controls.Add(Key(Icons.Available ? "" : "▼", "DOWN", null, Icons.Down), 1, 2);
            remote.Controls.Add(pad);
            var side = new TableLayoutPanel { ColumnCount = 2, RowCount = 4, AutoSize = true };
            side.Controls.Add(Btn("Back", Dark, () => Do(() => tv.Button("BACK")), 140, Icons.Back), 0, 0);
            side.Controls.Add(Btn("Home", Dark, () => Do(() => tv.Button("HOME")), 140, Icons.Home), 1, 0);
            side.Controls.Add(Btn("Settings", Dark, () => Do(() => tv.Button("MENU")), 140, Icons.Settings), 0, 1);
            side.Controls.Add(Btn("Exit", Dark, () => Do(() => tv.Button("EXIT")), 140, Icons.Close), 1, 1);
            side.Controls.Add(Btn("Play", Dark, () => Do(() => tv.Button("PLAY")), 140, Icons.Play), 0, 2);
            side.Controls.Add(Btn("Pause", Dark, () => Do(() => tv.Button("PAUSE")), 140, Icons.Pause), 1, 2);
            side.Controls.Add(Btn("Rewind", Dark, () => Do(() => tv.Button("REWIND")), 140, Icons.Rewind), 0, 3);
            side.Controls.Add(Btn("Forward", Dark, () => Do(() => tv.Button("FASTFORWARD")), 140, Icons.Forward), 1, 3);
            remote.Controls.Add(side);
            root.Controls.Add(remote.Parent);

            // --- apps ---
            var appsBox = Group("Aplikacije", Icons.Play);
            cmbApps.Margin = new Padding(3, 7, 6, 0);
            appsBox.Controls.Add(cmbApps);
            appsBox.Controls.Add(Btn("Pokreni", Wine, 140, Icons.Play, () => Do(async () =>
            {
                if (cmbApps.SelectedIndex < 0) return;
                await tv.Request("system.launcher/launch", TvClient.Obj("id", apps[cmbApps.SelectedIndex].id));
            })));
            root.Controls.Add(appsBox.Parent);

            // --- message ---
            var toast = Group("Message on the TV screen", Icons.Send);
            txtToast.Margin = new Padding(3, 7, 6, 0);
            toast.Controls.Add(txtToast);
            toast.Controls.Add(Btn("Send", Wine, 140, Icons.Send, () => Do(async () =>
            {
                if (txtToast.Text.Trim().Length == 0) return;
                await tv.Request("system.notifications/createToast", TvClient.Obj("message", txtToast.Text.Trim()));
                txtToast.Clear();
            })));
            txtToast.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ((Button)toast.Controls[1]).PerformClick(); } };
            root.Controls.Add(toast.Parent);

            BuildTabs(root);
            SetStatus("Not connected", Theme.Muted);

            Shown += async (s, e) =>
            {
                ActiveControl = null;
                if (StartInTray) Hide();
                await CheckTopology(false);   // remember which TVs are enabled as displays (no action)
                if (!string.IsNullOrEmpty(cfg.Ip) || KnownTvs.Any())
                {
                    if (StartInTray && cfg.OnStartup)
                    {
                        for (int i = 0; i < 10 && displayState < 0; i++) await Task.Delay(100);   // Windows reports the state right away
                        if (displayState == 0)
                        {
                            // Windows signed in by itself after a restart and the screen is already off: turning the TV
                            // on now would only show “No signal”. It's turned on when the display comes back.
                            startupOnPending = true;
                            Log("Started while the display is off – the TV is turned on when the display comes back");
                        }
                        else await PowerOnAll();
                    }
                    if ((tv == null || !tv.Connected) && !string.IsNullOrEmpty(cfg.Ip)) await Connect(false);
                }
            };
            KeyDown += OnKey;
        }

        // ---------- UI helpers ----------

        static FlowLayoutPanel Row() => new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };

        static FlowLayoutPanel Group(string title, string glyph = null)
        {
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
            Card.Wrap(title, f, glyph, 660);
            return f;
        }

        Button Btn(string text, Color c, int width, string glyph, Func<Task> click) => Btn(text, c, click, width, glyph);

        Button Btn(string text, Color c, Func<Task> click, int width = 140, string glyph = null)
        {
            var b = new RoundButton { Text = text, Glyph = glyph, Width = width, Height = 38, BackColor = c, Margin = new Padding(3) };
            b.Click += async (s, e) => { b.Enabled = false; try { await click(); } finally { b.Enabled = true; } };
            return b;
        }

        Button Key(string text, string name, Color? c = null, string glyph = null)
        {
            var b = (RoundButton)Btn(text, c ?? Dark, () => Do(() => tv.Button(name)), 60, glyph);
            b.Height = 52;
            b.Radius = 12;
            b.Font = new Font(Font.FontFamily, 12f, FontStyle.Bold);
            return b;
        }

        void SetStatus(string text, Color c) { lblStatus.Text = text; lblStatus.ForeColor = c; }

        void SetInputs(List<(string id, string label)> list)
        {
            inputsList = list;
            SchedulePush();
            inputsPanel.Controls.Clear();
            foreach (var (id, label) in list)
            {
                var inputId = id;
                inputsPanel.Controls.Add(Btn(label, Blue, () => Do(() => tv.Request("tv/switchInput", TvClient.Obj("inputId", inputId))), 140, Icons.Input));
                Theme.Apply(inputsPanel);
            }
        }

        // ---------- actions ----------

        async Task Do(Func<Task> action)
        {
            try
            {
                if (tv == null || !tv.Connected)
                {
                    await Connect(false);
                    if (tv == null || !tv.Connected) return;
                }
                await action();
            }
            catch (Exception ex) { SetStatus("Error: " + ex.Message, Red); }
        }

        async Task Connect(bool showErrors)
        {
            if (connecting) return;
            var ip = txtIp.Text.Trim();
            if (ip.Length == 0) { SetStatus("Enter the IP address or click Find", Red); return; }
            connecting = true;
            SetStatus("Connecting…", Theme.Muted);
            try
            {
                // an IP of another known TV: switch to it instead of overwriting the selected one
                int known = cfg.Tvs.FindIndex(t => t.Ip == ip);
                if (known >= 0 && known != cfg.CurrentTv)
                {
                    var leaving = cfg.Cur; var target = cfg.Tvs[known];
                    if (string.IsNullOrEmpty(leaving.Ip)) cfg.Tvs.Remove(leaving);
                    cfg.CurrentTv = cfg.Tvs.IndexOf(target);
                }
                if (ip != cfg.Ip) { cfg.Key = ""; cfg.Cur.Name = ""; }   // different TV, pair again
                tv?.Dispose();
                tv = new TvClient();
                tv.Disconnected += () => BeginInvoke((Action)(() => SetStatus("Connection lost (TV off?)", Theme.Muted)));
                await tv.ConnectAsync(ip, cfg.Key, () => BeginInvoke((Action)(() =>
                    SetStatus("Accept the connection request on the TV (Yes)…", Color.DarkOrange))));
                cfg.Ip = ip;
                cfg.Key = tv.ClientKey;
                var macs = await tv.GetMacs();
                if (macs.Count > 0) cfg.Mac = string.Join(",", macs);
                cfg.Save();
                SetStatus("Connected", Green);
                await LoadTvData();
            }
            catch (Exception ex)
            {
                tv?.Dispose();
                SetStatus(ex.Message, Red);
                if (showErrors)
                    MessageBox.Show(this, ex.Message + "\n\nCheck that the TV is on and on the same network.", "Not connected",
                                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { connecting = false; SchedulePush(); }
        }

        string tvModel, tvFirmware, tvWebOs;
        bool tvVersionRead;

        /// <summary>
        /// Model / firmware / webOS version. Newer firmware refuses some of these calls (401) for third-party apps,
        /// so several sources are tried one after another.
        /// </summary>
        async Task ReadTvVersion()
        {
            tvVersionRead = true;
            var errors = new List<string>();
            async Task<Dictionary<string, object>> Try(string uri, Dictionary<string, object> payload = null)
            {
                try { return await tv.Request(uri, payload, 3000); }
                catch (Exception ex) { errors.Add(uri.Substring(uri.LastIndexOf('/') + 1) + ": " + ex.Message); return null; }
            }
            var sys = await Try("system/getSystemInfo");
            tvModel = TvClient.Str(sys, "modelName") ?? tvModel;
            var sw = await Try("com.webos.service.update/getCurrentSWInformation");
            var maj = TvClient.Str(sw, "major_ver"); var min = TvClient.Str(sw, "minor_ver");
            if (maj != null) tvFirmware = maj + (min != null ? "." + min : "");
            tvWebOs = TvClient.Str(sw, "product_name") ?? tvWebOs;
            if (tvFirmware == null || tvModel == null)
            {
                var sp = await Try("com.webos.service.tv.systemproperty/getSystemInfo", TvClient.Obj("keys", new[] { "modelName", "firmwareVersion", "sdkVersion" }));
                tvModel = tvModel ?? TvClient.Str(sp, "modelName");
                tvFirmware = tvFirmware ?? TvClient.Str(sp, "firmwareVersion");
                if (tvWebOs == null && TvClient.Str(sp, "sdkVersion") != null) tvWebOs = "webOS " + TvClient.Str(sp, "sdkVersion");
            }
            if (tvFirmware == null || tvModel == null)
            {
                // plain HTTP API on port 3000 (webOS 5+), no pairing needed
                try
                {
                    using (var wc = new System.Net.WebClient())
                    {
                        wc.Headers[System.Net.HttpRequestHeader.ContentType] = "application/json";
                        var json = await wc.UploadStringTaskAsync("http://" + cfg.Ip + ":3000/api/com.webos.service.tv.systemproperty/getSystemInfo",
                            "{\"keys\":[\"modelName\",\"firmwareVersion\",\"sdkVersion\"]}");
                        var d = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                        tvModel = tvModel ?? TvClient.Str(d, "modelName");
                        tvFirmware = tvFirmware ?? TvClient.Str(d, "firmwareVersion");
                    }
                }
                catch (Exception ex) { errors.Add("http getSystemInfo: " + ex.Message); }
            }
            // name the TV after its model (with the IP if two have the same model)
            if (string.IsNullOrEmpty(cfg.Cur.Name) && tvModel != null)
            {
                var name = tvModel.Split('.')[0];
                if (cfg.Tvs.Any(t => t != cfg.Cur && t.Name == name)) name += " (" + cfg.Ip + ")";
                cfg.Cur.Name = name; cfg.Save(); SchedulePush();
            }
            Log("TV: " + (tvModel ?? "?") + ", firmware " + (tvFirmware ?? "?") + ", " + (tvWebOs ?? "?")
                + (tvFirmware == null || tvModel == null ? "  (" + string.Join("; ", errors) + ")" : ""));
        }

        async Task LoadTvData()
        {
            // model and firmware, shown under the connection status
            await ReadTvVersion();
            try { var inp = await tv.GetInputs(); if (inp.Count > 0) SetInputs(inp); } catch { }
            try
            {
                apps = await tv.GetApps();
                cmbApps.Items.Clear();
                foreach (var a in apps) cmbApps.Items.Add(a.title);
                if (cmbApps.Items.Count > 0) cmbApps.SelectedIndex = 0;
            }
            catch { }
            try { await RefreshVolume(); } catch { }
        }

        async Task RefreshVolume()
        {
            var (vol, mute) = await tv.GetVolume();
            muted = mute;
            btnMute.Text = mute ? "Unmute" : "Mute";
            if (vol >= 0)
            {
                volUpdating = true;
                trkVol.Value = Math.Max(0, Math.Min(100, vol));
                volUpdating = false;
                lblVol.Text = mute ? "×" : vol.ToString();
            }
            else lblVol.Text = "–";
        }

        async Task PowerOn()
        {
            if (string.IsNullOrEmpty(cfg.Mac))
            {
                MessageBox.Show(this, "The TV's MAC address isn't known yet. Connect once while the TV is on, " +
                                      "and the app will remember it.", "Turn on", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SetStatus("Turning the TV on…", Theme.Muted);
            var macs = cfg.Mac.Split(',');
            var ip = txtIp.Text.Trim();
            var key = cfg.Key;
            bool on = await Task.Run(() => TvClient.EnsureOn(ip, key, macs, 30, MainForm.Log));
            if (on) { await Task.Delay(1500); await Connect(false); return; }
            SetStatus("The TV didn't turn on. Enable “Turn on via Wi-Fi/LAN” on the TV.", Red);
        }

        async Task Discover()
        {
            SetStatus("Searching for LG TV on the network (up to 20 s)…", Theme.Muted);
            var list = await TvClient.Discover();
            if (list.Count == 0)
            {
                SetStatus("TV not found.", Red);
                MessageBox.Show(this, "TV not found. Check that:\n\n• the TV is on and on the same network (not a guest / IoT network)\n• “LG Connect Apps” / “Mobile TV On” is enabled on the TV\n• the app is allowed in Windows Firewall\n\nYou can find the TV's IP address on the TV: Settings → General → Network → (Wired / Wi-Fi) → Advanced settings, then enter it manually.", "Find", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (list.Count == 1) { txtIp.Text = list[0].ip; await Connect(true); return; }
            var menu = new ContextMenuStrip();
            foreach (var (ip, name) in list)
                menu.Items.Add($"{ip}  –  {name}", null, async (s, e) => { txtIp.Text = ip; await Connect(true); });
            menu.Show(txtIp, new Point(0, txtIp.Height));
            SetStatus($"Found: {list.Count}", Theme.Muted);
        }

        async void OnKey(object sender, KeyEventArgs e)
        {
            if (ActiveControl is TextBox || ActiveControl is ComboBox) return;
            string b = null;
            switch (e.KeyCode)
            {
                case Keys.Up: b = "UP"; break;
                case Keys.Down: b = "DOWN"; break;
                case Keys.Left: b = "LEFT"; break;
                case Keys.Right: b = "RIGHT"; break;
                case Keys.Enter: b = "ENTER"; break;
                case Keys.Back: b = "BACK"; break;
                case Keys.Escape: b = "EXIT"; break;
                case Keys.H: b = "HOME"; break;
                case Keys.Space: b = "PAUSE"; break;
                case Keys.Add: case Keys.Oemplus:
                    e.Handled = true; await Do(async () => { await tv.Request("audio/volumeUp"); await RefreshVolume(); }); return;
                case Keys.Subtract: case Keys.OemMinus:
                    e.Handled = true; await Do(async () => { await tv.Request("audio/volumeDown"); await RefreshVolume(); }); return;
            }
            if (b == null) return;
            e.Handled = true; e.SuppressKeyPress = true;
            await Do(() => tv.Button(b));
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            // otherwise the arrow keys move focus between buttons
            if (!(ActiveControl is TextBox) && !(ActiveControl is ComboBox) && !(ActiveControl is TrackBar) &&
                (keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Enter))
            {
                OnKey(this, new KeyEventArgs(keyData));
                return true;
            }
            return base.ProcessDialogKey(keyData);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            EmbeddedAssemblies.Install();
            if (args.Length > 0 && args[0] == "--service") { TvService.RunService(args.Length > 1 ? args[1] : null); return; }
            if (args.Length > 0 && args[0] == "--install-service") { Environment.Exit(TvService.Install(args.Length > 1 ? args[1] : Config.FilePath) ? 0 : 1); }
            if (args.Length > 0 && args[0] == "--uninstall-service") { Environment.Exit(TvService.Uninstall() ? 0 : 1); }
            bool created;
            var mutex = new System.Threading.Mutex(true, "LgDaljinski_jedna_instanca", out created);   // name kept from older versions so old and new can't run at the same time
            // after an update the old instance may still be closing – wait for it
            if (!created && args.Contains("--updated"))
                try { created = mutex.WaitOne(15000); } catch (System.Threading.AbandonedMutexException) { created = true; }
            if (!created) return;
            Updater.CleanUp();
            MainForm.StartInTray = args.Contains("--tray");
            var ti = Array.IndexOf(args, "--tab");
            if (ti >= 0 && ti + 1 < args.Length) int.TryParse(args[ti + 1], out MainForm.StartTab);
            Theme.Load();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            GC.KeepAlive(mutex);
        }
    }
}
