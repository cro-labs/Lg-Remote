using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LgRemote
{
    class Config
    {
        public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LG Daljinski");
        public static string FilePath = Path.Combine(Dir, "postavke.ini");
        public string Ip = "", Key = "", Mac = "";
        public bool AutoStart, OnStartup, OnWake, OffShutdown, OffSleep, WakeOnInput = true;
        public bool? OffRestartRaw;
        public bool OffRestart { get => OffRestartRaw ?? OffShutdown; set => OffRestartRaw = value; }
        public int DisplayOffAction;      // 0 ništa, 1 isključi ekran TV-a, 2 ugasi TV
        public string PcInput = "";       // "" = bilo koji ulaz
        public string MyProfile = "";
        public string Lang = "hr";

        public static Config Load()
        {
            var c = new Config();
            try
            {
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var i = line.IndexOf('=');
                    if (i < 0) continue;
                    var k = line.Substring(0, i).Trim(); var v = line.Substring(i + 1).Trim();
                    switch (k)
                    {
                        case "ip": c.Ip = v; break;
                        case "key": c.Key = v; break;
                        case "mac": c.Mac = v; break;
                        case "autostart": c.AutoStart = v == "1"; break;
                        case "onstartup": c.OnStartup = v == "1"; break;
                        case "onwake": c.OnWake = v == "1"; break;
                        case "offshutdown": c.OffShutdown = v == "1"; break;
                        case "offsleep": c.OffSleep = v == "1"; break;
                        case "displayoff": int.TryParse(v, out c.DisplayOffAction); break;
                        case "pcinput": c.PcInput = v; break;
                        case "wakeoninput": c.WakeOnInput = v != "0"; break;
                        case "offrestart": c.OffRestartRaw = v == "1"; break;
                        case "myprofile": c.MyProfile = v; break;
                        case "lang": c.Lang = v; break;
                    }
                }
            }
            catch { }
            return c;
        }

        static string B(bool b) => b ? "1" : "0";

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllLines(FilePath, new[] { "ip=" + Ip, "key=" + Key, "mac=" + Mac,
                    "autostart=" + B(AutoStart), "onstartup=" + B(OnStartup), "onwake=" + B(OnWake),
                    "offshutdown=" + B(OffShutdown), "offsleep=" + B(OffSleep),
                    "displayoff=" + DisplayOffAction, "pcinput=" + PcInput, "wakeoninput=" + B(WakeOnInput), "offrestart=" + B(OffRestart), "myprofile=" + MyProfile, "lang=" + Lang });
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
        static Color Blue => Theme.Accent;   // boja naglaska iz Windowsa

        public MainForm()
        {
            Text = "LG TV daljinski";
            Font = new Font(System.Drawing.FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI", 10f);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Padding = new Padding(14, 10, 14, 6) };

            // --- veza ---
            var conn = Row();
            conn.Controls.Add(new Label { Text = "IP TV-a:", AutoSize = true, Margin = new Padding(0, 8, 4, 0) });
            txtIp.Text = cfg.Ip;
            txtIp.Margin = new Padding(0, 4, 6, 0);
            conn.Controls.Add(txtIp);
            conn.Controls.Add(Btn("Pronađi", Dark, async () => await Discover(), 110, Icons.Search));
            conn.Controls.Add(Btn("Spoji", Blue, async () => await Connect(true), 100, Icons.Link));
            conn.Controls.Add(lblStatus);
            root.Controls.Add(conn);

            // --- napajanje ---
            var power = Group("Napajanje", Icons.Power);
            power.Controls.Add(Btn("Upali", Green, async () => await PowerOn(), 140, Icons.Power));
            power.Controls.Add(Btn("Ugasi", Red, () => Do(() => tv.Request("system/turnOff")), 140, Icons.Power));
            power.Controls.Add(Btn("Ekran isključi", Dark, () => Do(ScreenOffManual), 150, Icons.Tv));
            power.Controls.Add(Btn("Ekran uključi", Dark, () => Do(() => tv.SetScreen(true)), 150, Icons.Tv));
            root.Controls.Add(power.Parent);

            // --- zvuk ---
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
            btnMute = Btn("Utišaj", Dark, () => Do(async () => { await tv.Request("audio/setMute", TvClient.Obj("mute", !muted)); await RefreshVolume(); }), 130, Icons.Mute);
            sound.Controls.Add(btnMute);
            root.Controls.Add(sound.Parent);

            // --- ulazi ---
            var inputs = Group("Ulazi", Icons.Input);
            inputs.Controls.Add(inputsPanel);
            SetInputs(Enumerable.Range(1, 4).Select(i => ($"HDMI_{i}", $"HDMI {i}")).ToList());
            root.Controls.Add(inputs.Parent);

            // --- daljinski ---
            var remote = Group("Daljinski  ·  tipkovnica: strelice, Enter, Backspace, Esc, H", Icons.Settings);
            var pad = new TableLayoutPanel { ColumnCount = 3, RowCount = 3, AutoSize = true, Margin = new Padding(0, 0, 20, 0) };
            pad.Controls.Add(Key(Icons.Available ? "" : "▲", "UP", null, Icons.Up), 1, 0);
            pad.Controls.Add(Key(Icons.Available ? "" : "◀", "LEFT", null, Icons.Left), 0, 1);
            pad.Controls.Add(Key("OK", "ENTER", Blue), 1, 1);
            pad.Controls.Add(Key(Icons.Available ? "" : "▶", "RIGHT", null, Icons.Right), 2, 1);
            pad.Controls.Add(Key(Icons.Available ? "" : "▼", "DOWN", null, Icons.Down), 1, 2);
            remote.Controls.Add(pad);
            var side = new TableLayoutPanel { ColumnCount = 2, RowCount = 4, AutoSize = true };
            side.Controls.Add(Btn("Natrag", Dark, () => Do(() => tv.Button("BACK")), 140, Icons.Back), 0, 0);
            side.Controls.Add(Btn("Početna", Dark, () => Do(() => tv.Button("HOME")), 140, Icons.Home), 1, 0);
            side.Controls.Add(Btn("Postavke", Dark, () => Do(() => tv.Button("MENU")), 140, Icons.Settings), 0, 1);
            side.Controls.Add(Btn("Izlaz", Dark, () => Do(() => tv.Button("EXIT")), 140, Icons.Close), 1, 1);
            side.Controls.Add(Btn("Play", Dark, () => Do(() => tv.Button("PLAY")), 140, Icons.Play), 0, 2);
            side.Controls.Add(Btn("Pauza", Dark, () => Do(() => tv.Button("PAUSE")), 140, Icons.Pause), 1, 2);
            side.Controls.Add(Btn("Premotaj", Dark, () => Do(() => tv.Button("REWIND")), 140, Icons.Rewind), 0, 3);
            side.Controls.Add(Btn("Naprijed", Dark, () => Do(() => tv.Button("FASTFORWARD")), 140, Icons.Forward), 1, 3);
            remote.Controls.Add(side);
            root.Controls.Add(remote.Parent);

            // --- aplikacije ---
            var appsBox = Group("Aplikacije", Icons.Play);
            cmbApps.Margin = new Padding(3, 7, 6, 0);
            appsBox.Controls.Add(cmbApps);
            appsBox.Controls.Add(Btn("Pokreni", Wine, 140, Icons.Play, () => Do(async () =>
            {
                if (cmbApps.SelectedIndex < 0) return;
                await tv.Request("system.launcher/launch", TvClient.Obj("id", apps[cmbApps.SelectedIndex].id));
            })));
            root.Controls.Add(appsBox.Parent);

            // --- poruka ---
            var toast = Group("Poruka na ekranu TV-a", Icons.Send);
            txtToast.Margin = new Padding(3, 7, 6, 0);
            toast.Controls.Add(txtToast);
            toast.Controls.Add(Btn("Pošalji", Wine, 140, Icons.Send, () => Do(async () =>
            {
                if (txtToast.Text.Trim().Length == 0) return;
                await tv.Request("system.notifications/createToast", TvClient.Obj("message", txtToast.Text.Trim()));
                txtToast.Clear();
            })));
            txtToast.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ((Button)toast.Controls[1]).PerformClick(); } };
            root.Controls.Add(toast.Parent);

            BuildTabs(root);
            SetStatus("Nije spojen", Theme.Muted);

            Shown += async (s, e) =>
            {
                ActiveControl = null;
                if (StartInTray) Hide();
                if (!string.IsNullOrEmpty(cfg.Ip))
                {
                    if (StartInTray && cfg.OnStartup) await PowerOn(); else await Connect(false);
                }
            };
            KeyDown += OnKey;
        }

        // ---------- UI pomoćnici ----------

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

        // ---------- radnje ----------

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
            catch (Exception ex) { SetStatus("Greška: " + ex.Message, Red); }
        }

        async Task Connect(bool showErrors)
        {
            if (connecting) return;
            var ip = txtIp.Text.Trim();
            if (ip.Length == 0) { SetStatus("Upiši IP adresu ili klikni Pronađi", Red); return; }
            connecting = true;
            SetStatus("Spajam se…", Theme.Muted);
            try
            {
                if (ip != cfg.Ip) cfg.Key = "";   // drugi TV, novo uparivanje
                tv?.Dispose();
                tv = new TvClient();
                tv.Disconnected += () => BeginInvoke((Action)(() => SetStatus("Veza prekinuta (TV ugašen?)", Theme.Muted)));
                await tv.ConnectAsync(ip, cfg.Key, () => BeginInvoke((Action)(() =>
                    SetStatus("Na TV-u prihvati zahtjev za povezivanje (Da / Yes)…", Color.DarkOrange))));
                cfg.Ip = ip;
                cfg.Key = tv.ClientKey;
                var macs = await tv.GetMacs();
                if (macs.Count > 0) cfg.Mac = string.Join(",", macs);
                cfg.Save();
                SetStatus("Spojeno", Green);
                await LoadTvData();
            }
            catch (Exception ex)
            {
                tv?.Dispose();
                SetStatus(ex.Message, Red);
                if (showErrors)
                    MessageBox.Show(this, ex.Message + "\n\nProvjeri je li TV upaljen i na istoj mreži.", "Nije spojeno",
                                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { connecting = false; SchedulePush(); }
        }

        async Task LoadTvData()
        {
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
            btnMute.Text = mute ? "Uključi zvuk" : "Utišaj";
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
                MessageBox.Show(this, "MAC adresa TV-a još nije poznata. Spoji se jednom dok je TV upaljen, " +
                                      "program će je zapamtiti.", "Upali", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SetStatus("Palim TV…", Theme.Muted);
            var macs = cfg.Mac.Split(',');
            var ip = txtIp.Text.Trim();
            var key = cfg.Key;
            bool on = await Task.Run(() => TvClient.EnsureOn(ip, key, macs, 30, MainForm.Log));
            if (on) { await Task.Delay(1500); await Connect(false); return; }
            SetStatus("TV se nije upalio. Uključi „Uključi putem Wi-Fi-ja/LAN-a” na TV-u.", Red);
        }

        async Task Discover()
        {
            SetStatus("Tražim LG TV na mreži (do 20 s)…", Theme.Muted);
            var list = await TvClient.Discover();
            if (list.Count == 0)
            {
                SetStatus("Nisam pronašao TV.", Red);
                MessageBox.Show(this, "TV nije pronađen. Provjeri:\n\n• je li TV upaljen i na istoj mreži (ne u gostinjskoj / IoT mreži)\n• je li na TV-u uključeno „LG Connect Apps” / „Mobilna veza TV-a”\n• je li program dopušten u Windows vatrozidu\n\nIP adresu TV-a vidiš na TV-u: Postavke → Općenito → Mreža → (Žična / Wi-Fi) → Napredne postavke, pa je upiši ručno.", "Pronađi", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (list.Count == 1) { txtIp.Text = list[0].ip; await Connect(true); return; }
            var menu = new ContextMenuStrip();
            foreach (var (ip, name) in list)
                menu.Items.Add($"{ip}  –  {name}", null, async (s, e) => { txtIp.Text = ip; await Connect(true); });
            menu.Show(txtIp, new Point(0, txtIp.Height));
            SetStatus($"Pronađeno: {list.Count}", Theme.Muted);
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
            // strelice inače mijenjaju fokus između gumba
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
            var mutex = new System.Threading.Mutex(true, "LgDaljinski_jedna_instanca", out created);
            if (!created) return;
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
