using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LgRemote
{
    partial class MainForm
    {
        public static bool StartInTray;
        public static int StartTab;
        NotifyIcon tray;
        bool reallyExit, displayFirst = true;
        int displayState = -1;          // Windows display: -1 not known yet, 0 off, 1 on, 2 dimmed
        bool startupOnPending;          // started while the display was off: turn the TV on when it comes back
        IntPtr displayNotify = IntPtr.Zero;

        // ---------------- tabs ----------------

        void BuildTabs(Control remoteRoot)
        {
            TvClient.DebugLog = MainForm.Log;

            // custom tabs (the system TabControl can't be themed dark)
            tabHeader = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(14, 10, 14, 6) };
            var host = new Panel { Dock = DockStyle.Fill };
            var remotePage = new Panel { Text = "Remote", AutoScroll = true };
            remotePage.Controls.Add(remoteRoot);
            pages = new[] { remotePage, BuildPictureTab(), BuildCompanionTab() };
            tabButtons = new Button[pages.Length];
            for (int i = 0; i < pages.Length; i++)
            {
                int idx = i;
                pages[i].Dock = DockStyle.Fill;
                pages[i].Visible = i == 0;
                host.Controls.Add(pages[i]);
                var b = new RoundButton
                {
                    Text = pages[i].Text, Glyph = new[] { Icons.Settings, Icons.Picture, Icons.Power }[i], Tag = "tab",
                    Height = 36, Radius = 18, Margin = new Padding(0, 0, 6, 0)
                };
                b.Width = TextRenderer.MeasureText(b.Text, new Font(Font, FontStyle.Bold)).Width + (Icons.Available ? 62 : 36);
                b.Click += async (s, e) => await SelectPage(idx);
                tabButtons[i] = b;
                tabHeader.Controls.Add(b);
            }

            AutoSize = false;
            FormBorderStyle = FormBorderStyle.Sizable;
            Controls.Add(tabHeader);
            Controls.Add(host);
            host.BringToFront();      // Fill is laid out last
            StyleTabs();

            Load += async (s, e) => { if (!StartInTray) ApplySize(); if (StartTab > 0 && StartTab < pages.Length) await SelectPage(StartTab); };

            // Windows theme
            Theme.Apply(this);
            StyleTabs();
            HandleCreated += (s, e) => Theme.SetDarkTitleBar(this);
            var sig = Theme.Signature;
            SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color && e.Category != UserPreferenceCategory.VisualStyle) return;
                BeginInvoke((Action)(() =>
                {
                    Theme.Load();
                    if (Theme.Signature == sig) return;
                    sig = Theme.Signature;
                    Theme.Apply(this);
                    StyleTabs();
                    if (tray?.ContextMenuStrip != null) Theme.StyleMenu(tray.ContextMenuStrip);
                    if (webMode) { webObj?.SetBackground(Theme.Back); PushTheme(); }
                    Invalidate(true);
                }));
            };

            if (StartInTray) { WindowState = FormWindowState.Minimized; ShowInTaskbar = false; }
            StartWebUi();
            BuildTray();
            Theme.StyleMenu(tray.ContextMenuStrip);
            HookPower();
            StartIdleTimer();
        }

        Panel[] pages;
        int webContentHeight;
        bool webCentered;
        Button[] tabButtons;
        FlowLayoutPanel tabHeader;
        int currentPage;
        bool sized;

        async Task SelectPage(int i)
        {
            currentPage = i;
            for (int k = 0; k < pages.Length; k++) pages[k].Visible = k == i;
            StyleTabs();
            if (i == 1 && tv != null && tv.Connected) await Do(LoadPicture);
        }

        void StyleTabs()
        {
            if (tabButtons == null) return;
            tabHeader.BackColor = Theme.Back;
            for (int k = 0; k < tabButtons.Length; k++)
            {
                var sel = k == currentPage;
                tabButtons[k].BackColor = sel ? Theme.Accent : Theme.Back;
                tabButtons[k].ForeColor = sel ? Color.White : Theme.Muted;
                tabButtons[k].Font = new Font(Font, sel ? FontStyle.Bold : FontStyle.Regular);
                tabButtons[k].Invalidate();
            }
        }

        // window size from the largest tab (only once layout is done and the window isn't minimized)
        void ApplySize()
        {
            if (WindowState == FormWindowState.Minimized) return;
            if (webMode)
            {
                float sc = UiScale();
                var waW = Screen.FromControl(this).WorkingArea;
                var bd = Size - ClientSize;
                MinimumSize = Size.Empty;
                int hCss = webContentHeight > 0 ? webContentHeight : 800;
                ClientSize = new Size(Math.Min((int)(1090 * sc), waW.Width - bd.Width), Math.Min((int)(hCss * sc), waW.Height - bd.Height));
                FormBorderStyle = FormBorderStyle.FixedSingle;   // fixed size based on the tallest page
                MaximizeBox = false;
                if (!webCentered) { CenterToScreen(); webCentered = true; }
                else
                {   // stay where you are, just don't go past the screen edge
                    if (Bottom > waW.Bottom) Top = Math.Max(waW.Top, waW.Bottom - Height);
                    if (Right > waW.Right) Left = Math.Max(waW.Left, waW.Right - Width);
                }
                sized = true;
                return;
            }
            PerformLayout();
            var pref = Size.Empty;
            foreach (var p in pages)
                foreach (Control c in p.Controls)
                {
                    var ps = c.GetPreferredSize(Size.Empty);
                    pref = new Size(Math.Max(pref.Width, ps.Width + c.Left), Math.Max(pref.Height, ps.Height + c.Top));
                }
            var want = new Size(pref.Width + 16, pref.Height + tabHeader.Height + 16);
            var wa = Screen.FromControl(this).WorkingArea;
            var border = Size - ClientSize;
            MinimumSize = Size.Empty;
            ClientSize = new Size(Math.Min(want.Width, wa.Width - border.Width), Math.Min(want.Height, wa.Height - border.Height));
            MinimumSize = new Size(Math.Min(Width, 500), Math.Min(Height, 400));
            CenterToScreen();
            sized = true;
        }

        // ---------------- picture ----------------

        // same names and order as the TV's “Select Mode” menu (webOS 25)
        static readonly (string id, string label)[] PictureModes =
        {
            ("personalized", "Personalised Picture"), ("vivid", "Vivid"), ("normal", "Standard"), ("eco", "Auto Power Save"),
            ("cinema", "Cinema"), ("sports", "Sports"), ("game", "Game Optimizer"), ("filmMaker", "Filmmaker Mode"),
            ("expert1", "ISF Expert (bright room)"), ("expert2", "ISF Expert (dark room)")
        };
        static readonly (string id, string label)[] HdrModes =
        {
            ("hdrPersonalized", "Personalised Picture (HDR)"), ("hdrVivid", "Vivid (HDR)"), ("hdrStandard", "Standard (HDR)"), ("hdrEco", "Auto Power Save (HDR)"),
            ("hdrCinemaBright", "Cinema Home (HDR)"), ("hdrCinema", "Cinema (HDR)"), ("hdrGame", "Game Optimizer (HDR)"), ("hdrFilmMaker", "Filmmaker Mode (HDR)")
        };
        static readonly (string id, string label)[] DolbyModes =
        {
            ("dolbyHdrPersonalized", "Personalised Picture (Dolby Vision)"), ("dolbyHdrVivid", "Vivid (Dolby Vision)"), ("dolbyHdrStandard", "Standard (Dolby Vision)"),
            ("dolbyHdrCinemaBright", "Cinema Home (Dolby Vision)"), ("dolbyHdrCinema", "Cinema (Dolby Vision)"), ("dolbyHdrGame", "Game Optimizer (Dolby Vision)")
        };
        (string id, string label)[] currentModes = PictureModes;

        static (string id, string label)[] ModesFor(string mode) =>
            mode == null ? PictureModes : mode.StartsWith("dolbyHdr") ? DolbyModes : mode.StartsWith("hdr") ? HdrModes : PictureModes;

        static readonly (string id, string label)[] EnergyModes =
        {
            ("off", "Off"), ("auto", "Auto"), ("min", "Minimum"), ("med", "Medium"), ("max", "Maximum"), ("screen_off", "Screen off")
        };
        static readonly (string key, string label, int max)[] Sliders =
        {
            ("backlight", "OLED brightness (Pixel)", 100), ("contrast", "Contrast", 100), ("brightness", "Brightness (black)", 100),
            ("color", "Color", 100), ("sharpness", "Sharpness", 50)
        };

        readonly ComboBox cmbMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
        readonly ComboBox cmbEnergy = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
        readonly Dictionary<string, (TrackBar bar, Label val)> sliderCtl = new Dictionary<string, (TrackBar, Label)>();
        readonly Label lblPic = new Label { AutoSize = true, ForeColor = Theme.Muted, MaximumSize = new Size(600, 0) };
        bool picLoading;
        TrackBar tempBar;
        Label tempVal;
        readonly ComboBox cmbGamma = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
        static readonly (string id, string label)[] GammaModes =
        {
            ("low", "1.9"), ("medium", "2.2"), ("mediumHavingLevel", "2.2 (with level)"), ("high1", "BT.1886"), ("high2", "2.4")
        };
        static string TempLabel(int ct) => ct < 0 ? $"Warm {-ct}" : ct > 0 ? $"Cool {ct}" : "Neutral";

        Panel BuildPictureTab()
        {
            var page = new Panel { Text = "Picture", AutoScroll = true };
            var t = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Padding = new Padding(0) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 340));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 60));

            // --- quick profiles ---
            var presetsBox = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(600, 0), Margin = new Padding(0, 0, 0, 8) };
            foreach (var p in Presets)
            {
                var preset = p;
                var b = Btn(preset.name, Wine, () => Do(() => ApplyPreset(preset.name, preset.settings, preset.hdr)), 190, Icons.Picture);
                new ToolTip().SetToolTip(b, preset.hint);
                presetsBox.Controls.Add(b);
            }
            presetsBox.Controls.Add(Btn("My profile", Blue, () => Do(ApplyMyProfile), 190, Icons.Picture));
            presetsBox.Controls.Add(Btn("Save as my profile", Dark, () => Do(SaveMyProfile), 220, Icons.Save));
            var presetsLbl = new Label { Text = "Quick profiles", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 4, 0, 2) };
            t.Controls.Add(presetsLbl, 0, t.RowCount++);
            t.SetColumnSpan(presetsLbl, 3);
            t.Controls.Add(presetsBox, 0, t.RowCount++);
            t.SetColumnSpan(presetsBox, 3);
            var manualLbl = new Label { Text = "Manual", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 8, 0, 2) };
            t.Controls.Add(manualLbl, 0, t.RowCount++);
            t.SetColumnSpan(manualLbl, 3);

            foreach (var m in PictureModes) cmbMode.Items.Add(m.label);
            // only when the user actually picks (not the mouse wheel or a list refresh)
            cmbMode.MouseWheel += (s, e) => ((HandledMouseEventArgs)e).Handled = true;
            cmbMode.SelectionChangeCommitted += async (s, e) =>
            {
                if (picLoading || cmbMode.SelectedIndex < 0) return;
                var (id, label) = currentModes[cmbMode.SelectedIndex];
                cmbMode.Enabled = false;
                lblPic.Text = $"Switching to “{label}”…"; lblPic.ForeColor = Theme.Muted;
                try
                {
                    await Do(async () =>
                    {
                        await tv.SetSettings("picture", TvClient.Obj("pictureMode", id));
                        // the TV applies the command with a delay – wait until it reports the new mode (up to ~5 s)
                        string now = null;
                        for (int i = 0; i < 10; i++)
                        {
                            await Task.Delay(500);
                            now = TvClient.Str(await tv.GetSettings("picture", "pictureMode"), "pictureMode");
                            if (now == id) break;
                        }
                        await LoadPicture();
                        lblPic.Text = now == id ? $"Picture mode: {label}" : $"The TV didn't switch to “{label}” (still: {now}). In HDR only HDR modes are available.";
                        lblPic.ForeColor = now == id ? Green : Color.DarkOrange;
                    });
                }
                finally { cmbMode.Enabled = true; }
            };
            AddRow(t, "Picture mode", cmbMode);

            foreach (var (key, label, max) in Sliders)
            {
                var bar = new TrackBar { Minimum = 0, Maximum = max, TickFrequency = max / 10, Width = 330, Height = 45 };
                var val = new Label { AutoSize = true, Text = "–", Font = new Font(Font, FontStyle.Bold), Margin = new Padding(4, 8, 0, 0) };
                var k = key;
                bar.Scroll += (s, e) => val.Text = bar.Value.ToString();
                bar.MouseWheel += (s, e) => ((HandledMouseEventArgs)e).Handled = true;
                async void apply(object s, EventArgs e)
                {
                    if (picLoading) return;
                    await Do(() => tv.SetSettings("picture", TvClient.Obj(k, bar.Value)));
                }
                bar.MouseUp += apply;
                bar.KeyUp += apply;
                sliderCtl[key] = (bar, val);
                AddRow(t, label, bar, val);
            }

            // color temperature: LG internal -50 = Warm 50, 0 = neutral, +50 = Cool 50 (warm on the left)
            tempBar = new TrackBar { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 330, Height = 45, SmallChange = 5, LargeChange = 10 };
            tempVal = new Label { AutoSize = true, Text = "–", Font = new Font(Font, FontStyle.Bold), Margin = new Padding(4, 8, 0, 0) };
            tempBar.Scroll += (s, e) => tempVal.Text = TempLabel(tempBar.Value - 50);
            tempBar.MouseWheel += (s, e) => ((HandledMouseEventArgs)e).Handled = true;
            async void applyTemp(object s, EventArgs e)
            {
                if (picLoading) return;
                int want = tempBar.Value - 50;
                await Do(async () =>
                {
                    await tv.SetSettings("picture", TvClient.Obj("colorTemperature", want));
                    await Task.Delay(1200);
                    var got = TvClient.Str(await tv.GetSettings("picture", "colorTemperature", "pictureMode"), "colorTemperature");
                    Log($"Color temperature: sent {want}, TV reports {got}");
                    lblPic.Text = int.TryParse(got, out int g) && g == want
                        ? $"The TV accepted: {TempLabel(g)}"
                        : $"The TV reports {(int.TryParse(got, out g) ? TempLabel(g) : got)} instead of {TempLabel(want)}";
                    lblPic.ForeColor = got == want.ToString() ? Green : Color.DarkOrange;
                });
            }
            tempBar.MouseUp += applyTemp;
            tempBar.KeyUp += applyTemp;
            AddRow(t, "Color temperature", tempBar, tempVal);
            t.ColumnStyles[2].Width = 90;

            foreach (var g in GammaModes) cmbGamma.Items.Add(g.label);
            cmbGamma.MouseWheel += (s, e) => ((HandledMouseEventArgs)e).Handled = true;
            cmbGamma.SelectionChangeCommitted += async (s, e) =>
            {
                if (picLoading || cmbGamma.SelectedIndex < 0) return;
                await Do(() => tv.SetSettings("picture", TvClient.Obj("gamma", GammaModes[cmbGamma.SelectedIndex].id)));
            };
            AddRow(t, "Gamma", cmbGamma);

            foreach (var m in EnergyModes) cmbEnergy.Items.Add(m.label);
            cmbEnergy.MouseWheel += (s, e) => ((HandledMouseEventArgs)e).Handled = true;
            cmbEnergy.SelectionChangeCommitted += async (s, e) =>
            {
                if (picLoading || cmbEnergy.SelectedIndex < 0) return;
                await Do(() => tv.SetSettings("picture", TvClient.Obj("energySaving", EnergyModes[cmbEnergy.SelectedIndex].id)));
            };
            AddRow(t, "Energy saving", cmbEnergy);

            var btns = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
            btns.Controls.Add(Btn("Load from TV", Dark, () => Do(LoadPicture), 160, Icons.Refresh));
            btns.Controls.Add(Btn("Screen off", Dark, () => Do(ScreenOffManual), 160, Icons.Tv));
            t.Controls.Add(btns, 1, t.RowCount);
            t.SetColumnSpan(btns, 2);
            t.RowCount++;

            lblPic.Text = "Changes apply to the picture mode and input currently active on the TV (e.g. HDMI 1 + Game).";
            t.Controls.Add(lblPic, 0, t.RowCount);
            t.SetColumnSpan(lblPic, 3);
            var holderP = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(14, 4, 14, 6), Location = new Point(0, 0) };
            holderP.Controls.Add(Card.Wrap("Postavke slike", t, Icons.Picture, 660));
            page.Controls.Add(holderP);
            return page;
        }

        // ---------------- profiles ----------------

        static Dictionary<string, object> S(params object[] kv) => TvClient.Obj(kv);

        // values from RTINGS (C5 calibration), the AVPasión C5/G5 guide and forums; “Peak Brightness” isn't sent because PC mode locks it.
        // Last element: what changes if the signal is HDR (the TV keeps separate settings for HDR).
        static readonly (string name, string hint, Dictionary<string, object> settings, Dictionary<string, object> hdr)[] Presets =
        {
            ("PC – work", "For the Windows desktop: OLED brightness 40 (less panel wear with static images), contrast 85, Warm 40, gamma 2.2, sharpness 0",
                S("pictureMode", "game", "backlight", 40, "contrast", 85, "brightness", 50, "color", 50, "sharpness", 0,
                  "colorTemperature", -40, "gamma", "medium", "dynamicContrast", "off",
                  "superResolution", "off", "noiseReduction", "off", "mpegNoiseReduction", "off", "energySaving", "off"),
                null),
            ("Game", "SDR: OLED brightness 60, contrast 85. HDR: brightness and contrast 100, tone mapping off (AVPasión)",
                S("pictureMode", "game", "backlight", 60, "contrast", 85, "brightness", 50, "color", 50, "sharpness", 0,
                  "colorTemperature", -40, "gamma", "medium", "dynamicContrast", "off", "hdrDynamicToneMapping", "off",
                  "superResolution", "off", "noiseReduction", "off", "mpegNoiseReduction", "off", "energySaving", "off"),
                S("backlight", 100, "contrast", 100)),
            ("Movie / HDR", "Filmmaker, OLED brightness 100, contrast 100, Warm 40, tone mapping off, sharpness 0 (RTINGS)",
                S("pictureMode", "filmMaker", "backlight", 100, "contrast", 100, "brightness", 50, "color", 50, "sharpness", 0,
                  "colorTemperature", -40, "dynamicContrast", "off", "hdrDynamicToneMapping", "off", "energySaving", "off"),
                null),
            ("Night (200 nits)", "OLED brightness 25 (≈200 nits per RTINGS), contrast 85, gamma 2.2, Warm 40 – for a dark room",
                S("pictureMode", "game", "backlight", 25, "contrast", 85, "brightness", 50, "colorTemperature", -40,
                  "gamma", "medium", "dynamicContrast", "off", "energySaving", "off"),
                null),
        };

        static readonly string[] ProfileKeys =
        {
            "pictureMode", "backlight", "contrast", "brightness", "color", "sharpness", "colorTemperature", "gamma",
            "dynamicContrast", "peakBrightness", "hdrDynamicToneMapping", "superResolution", "noiseReduction", "mpegNoiseReduction", "energySaving"
        };

        /// <summary>sends settings one by one – if the TV doesn't support one, the rest are still applied</summary>
        async Task ApplyPreset(string name, Dictionary<string, object> settings, Dictionary<string, object> hdrOverrides = null)
        {
            settings = new Dictionary<string, object>(settings);
            TvClient.DebugLog = MainForm.Log;
            lblPic.Text = $"Applying “{name}”…";
            lblPic.ForeColor = Theme.Muted;
            Log($"--- Profile “{name}” ---");
            var problems = new List<string>();

            // 1) picture mode first, then check the TV actually changed it
            if (settings.TryGetValue("pictureMode", out var mode))
            {
                // in HDR (e.g. HDR enabled in Windows) the TV has separate HDR modes: game → hdrGame
                try
                {
                    var cur = TvClient.Str(await tv.GetSettings("picture", "pictureMode"), "pictureMode") ?? "";
                    var mapped = MapForSignal(mode.ToString(), cur);
                    if (hdrOverrides != null && (cur.StartsWith("hdr") || cur.StartsWith("dolbyHdr")))
                        foreach (var kv in hdrOverrides) settings[kv.Key] = kv.Value;
                    if (mapped != mode.ToString()) { Log($"Signal is HDR ({cur}), using {mapped}"); mode = mapped; }
                }
                catch { }
                try { await tv.SetSettings("picture", TvClient.Obj("pictureMode", mode)); } catch (Exception ex) { problems.Add("picture mode: " + ex.Message); }
                await Task.Delay(3000);   // the TV needs time to switch modes
                try
                {
                    var now = TvClient.Str(await tv.GetSettings("picture", "pictureMode"), "pictureMode");
                    Log($"Picture mode after change: {now} (requested {mode})");
                    if (now != null && now != mode.ToString()) problems.Add($"The TV stayed on “{now}”");
                }
                catch { }
            }

            // 2) the remaining settings one by one
            int ok = 0, total = 0;
            foreach (var kv in settings.Where(k => k.Key != "pictureMode"))
            {
                total++;
                try { await tv.SetSettings("picture", TvClient.Obj(kv.Key, kv.Value)); ok++; }
                catch (Exception ex) { problems.Add(kv.Key + ": " + ex.Message); }
            }

            // 3) verify – the TV applies workaround commands with a small delay
            await Task.Delay(1500);
            try
            {
                var check = await tv.GetSettings("picture", settings.Keys.ToArray());
                var diff = settings.Where(kv => kv.Key != "pictureMode" && check.TryGetValue(kv.Key, out var v) && v != null && v.ToString() != kv.Value.ToString())
                                   .Select(kv => $"{kv.Key} ({check[kv.Key]} instead of {kv.Value})").ToList();
                if (diff.Count > 0) { problems.Add("not applied: " + string.Join(", ", diff)); Log("Differences: " + string.Join(", ", diff)); }
            }
            catch { }

            await LoadPicture();
            lblPic.Text = problems.Count == 0 ? $"“{name}” applied." : $"“{name}”: " + string.Join("; ", problems.Take(3)) + "  (details in log.txt)";
            lblPic.ForeColor = problems.Count == 0 ? Green : Color.DarkOrange;
        }

        static string MapForSignal(string mode, string current)
        {
            string prefix = current.StartsWith("dolbyHdr") ? "dolbyHdr" : current.StartsWith("hdr") ? "hdr" : "";
            if (prefix == "" || mode.StartsWith("hdr") || mode.StartsWith("dolbyHdr")) return mode;
            switch (mode)
            {
                case "game": return prefix + "Game";
                case "filmMaker": return prefix == "hdr" ? "hdrFilmMaker" : "dolbyHdrCinema";
                case "cinema": return prefix + "Cinema";
                case "vivid": return prefix + "Vivid";
                case "normal": return prefix + "Standard";
                case "personalized": return prefix + "Personalized";
                default: return mode;
            }
        }

        /// <summary>Reads the current picture settings from the TV and stores them under a name (same name = overwrite).</summary>
        async Task SaveProfile(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) name = "My profile";
            if (name.Length > 40) name = name.Substring(0, 40);
            var s = await tv.GetSettings("picture", ProfileKeys);
            var parts = s.Where(kv => kv.Value != null && ProfileKeys.Contains(kv.Key)).Select(kv => kv.Key + ":" + kv.Value).ToList();
            if (parts.Count == 0) { lblPic.Text = "The TV returned no settings."; lblPic.ForeColor = Red; return; }
            int i = cfg.Profiles.FindIndex(p => string.Equals(p.name, name, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) cfg.Profiles[i] = (cfg.Profiles[i].name, string.Join(";", parts));
            else cfg.Profiles.Add((name, string.Join(";", parts)));
            cfg.Save();
            Log($"Profile “{name}” saved: " + string.Join(";", parts));
            lblPic.Text = $"Profile “{name}” saved ({parts.Count} settings).";
            lblPic.ForeColor = Green;
            SchedulePush();
        }

        Dictionary<string, string> tvPicture;   // picture settings last read from the TV

        /// <summary>Does the TV's current picture match these profile settings? Only the keys the profile sets count;
        /// a non-HDR picture mode also matches its HDR version (the profile was applied while the signal was HDR).</summary>
        static bool Matches(Dictionary<string, string> tvNow, IEnumerable<KeyValuePair<string, string>> profile)
        {
            if (tvNow == null) return false;
            tvNow.TryGetValue("pictureMode", out var curMode);
            curMode = curMode ?? "";
            int compared = 0;
            foreach (var kv in profile)
            {
                if (!tvNow.TryGetValue(kv.Key, out var v)) continue;   // the TV doesn't have it in this mode
                compared++;
                bool same = kv.Key == "pictureMode" ? MapForSignal(kv.Value, curMode) == curMode : v == kv.Value;
                if (!same) return false;
            }
            return compared > 0;
        }

        static IEnumerable<KeyValuePair<string, string>> ParseProfile(string data) =>
            data.Split(';').Select(p => p.Split(new[] { ':' }, 2)).Where(a => a.Length == 2 && a[0].Length > 0)
                .Select(a => new KeyValuePair<string, string>(a[0], a[1]));

        /// <summary>Which profile is the TV on? Exact match wins (the last applied one first); otherwise the last
        /// applied profile is shown as “modified”. Key: "p:&lt;name&gt;" built-in, "u:&lt;name&gt;" user profile.</summary>
        (string key, bool modified) ActiveProfile()
        {
            if (tvPicture == null) return (null, false);
            var all = Presets.Select(p =>
                {
                    var set = p.settings.ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
                    if (p.hdr != null && tvPicture.TryGetValue("pictureMode", out var m) && (m.StartsWith("hdr") || m.StartsWith("dolbyHdr")))
                        foreach (var kv in p.hdr) set[kv.Key] = kv.Value.ToString();
                    return (key: "p:" + p.name, set: (IEnumerable<KeyValuePair<string, string>>)set);
                })
                .Concat(cfg.Profiles.Select(p => (key: "u:" + p.name, set: ParseProfile(p.data))))
                .ToList();
            var last = all.FirstOrDefault(a => a.key == cfg.LastProfile);
            if (last.key != null && Matches(tvPicture, last.set)) return (last.key, false);
            var hit = all.Where(a => a.key.StartsWith("u:")).Concat(all.Where(a => a.key.StartsWith("p:")))
                         .FirstOrDefault(a => Matches(tvPicture, a.set));
            if (hit.key != null) return (hit.key, false);
            return last.key != null ? (last.key, true) : (null, false);
        }

        void RememberProfile(string key)
        {
            if (cfg.LastProfile == key) return;
            cfg.LastProfile = key;
            cfg.Save();
        }

        async Task ApplyProfile(int index)
        {
            if (index < 0 || index >= cfg.Profiles.Count) return;
            var p = cfg.Profiles[index];
            RememberProfile("u:" + p.name);
            var d = new Dictionary<string, object>();
            foreach (var part in p.data.Split(';'))
            {
                var i = part.IndexOf(':');
                if (i <= 0) continue;
                var v = part.Substring(i + 1);
                d[part.Substring(0, i)] = int.TryParse(v, out int n) ? (object)n : v;
            }
            await ApplyPreset(p.name, d);
        }

        // ---------- profiles to / from a file ----------
        // File: JSON  { "app": "LG TV Remote", "version": "1.08", "profiles": [ { "name": "...", "settings": { "backlight": 51, ... } } ] }

        void ExportProfiles()
        {
            if (cfg.Profiles.Count == 0)
            {
                Post(new { type = "toast", text = L("Nemaš svojih profila za izvoz.", "You have no profiles of your own to export.", "Keine eigenen Profile zum Exportieren.") });
                return;
            }
            using (var dlg = new SaveFileDialog
            {
                Title = L("Izvoz profila", "Export profiles", "Profile exportieren"),
                Filter = "LG TV Remote profiles (*.lgprofiles)|*.lgprofiles|JSON (*.json)|*.json",
                FileName = "LG TV Remote profiles " + DateTime.Now.ToString("yyyy-MM-dd") + ".lgprofiles",
                OverwritePrompt = true,
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var data = new Dictionary<string, object>
                    {
                        ["app"] = "LG TV Remote",
                        ["version"] = AppInfo.Version,
                        ["profiles"] = cfg.Profiles.Select(p => new Dictionary<string, object>
                        {
                            ["name"] = p.name,
                            ["settings"] = ParseProfile(p.data).ToDictionary(kv => kv.Key,
                                kv => int.TryParse(kv.Value, out int n) ? (object)n : kv.Value),
                        }).ToList(),
                    };
                    System.IO.File.WriteAllText(dlg.FileName, PrettyJson(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(data)),
                        new System.Text.UTF8Encoding(false));
                    Log($"Profiles exported ({cfg.Profiles.Count}): {dlg.FileName}");
                    Post(new { type = "toast", text = L($"Izvezeno profila: {cfg.Profiles.Count}.", $"Exported {cfg.Profiles.Count} profile(s).", $"{cfg.Profiles.Count} Profil(e) exportiert.") });
                }
                catch (Exception ex)
                {
                    Log("Export profiles: " + ex.Message);
                    MessageBox.Show(this, ex.Message, L("Izvoz profila", "Export profiles", "Profile exportieren"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        void ImportProfiles()
        {
            var title = L("Uvoz profila", "Import profiles", "Profile importieren");
            using (var dlg = new OpenFileDialog { Title = title, Filter = "LG TV Remote profiles (*.lgprofiles;*.json)|*.lgprofiles;*.json|All files (*.*)|*.*" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                List<(string name, string data)> found;
                try { found = ReadProfileFile(System.IO.File.ReadAllText(dlg.FileName)); }
                catch (Exception ex)
                {
                    Log("Import profiles: " + ex.Message);
                    MessageBox.Show(this, L("Datoteka nije ispravna datoteka s profilima.", "This isn't a valid profiles file.", "Keine gültige Profildatei.") + "\n\n" + ex.Message,
                        title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (found.Count == 0)
                {
                    MessageBox.Show(this, L("U datoteci nema profila.", "The file has no profiles.", "Die Datei enthält keine Profile."), title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                var clash = found.Where(f => cfg.Profiles.Any(p => string.Equals(p.name, f.name, StringComparison.OrdinalIgnoreCase))).Select(f => f.name).ToList();
                bool overwrite = false;
                if (clash.Count > 0)
                {
                    var r = MessageBox.Show(this,
                        L("Ovi profili već postoje:", "These profiles already exist:", "Diese Profile gibt es schon:") + "\n\n• " + string.Join("\n• ", clash.Take(10)) + (clash.Count > 10 ? "\n…" : "") + "\n\n" +
                        L("Da – zamijeni ih onima iz datoteke\nNe – zadrži postojeće (uvezi samo nove)",
                          "Yes – replace them with the ones from the file\nNo – keep the existing ones (import only new)",
                          "Ja – durch die aus der Datei ersetzen\nNein – vorhandene behalten (nur neue importieren)"),
                        title, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (r == DialogResult.Cancel) return;
                    overwrite = r == DialogResult.Yes;
                }
                int added = 0, replaced = 0;
                foreach (var f in found)
                {
                    int i = cfg.Profiles.FindIndex(p => string.Equals(p.name, f.name, StringComparison.OrdinalIgnoreCase));
                    if (i < 0) { cfg.Profiles.Add(f); added++; }
                    else if (overwrite) { cfg.Profiles[i] = (cfg.Profiles[i].name, f.data); replaced++; }
                }
                cfg.Save();
                Log($"Profiles imported from {dlg.FileName}: {added} new, {replaced} replaced, {found.Count - added - replaced} skipped");
                Post(new { type = "toast", text = L($"Uvezeno: {added} novih, {replaced} zamijenjeno.", $"Imported: {added} new, {replaced} replaced.", $"Importiert: {added} neu, {replaced} ersetzt.") });
                SchedulePush();
            }
        }

        /// <summary>Profiles from an export file. Only known picture settings are taken; names are cleaned like when saving.</summary>
        internal static List<(string name, string data)> ReadProfileFile(string json)
        {
            var root = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>
                       ?? throw new FormatException("not a JSON object");
            if (!(root.TryGetValue("profiles", out var list) && list is object[] arr)) throw new FormatException("no \"profiles\" list");
            var result = new List<(string, string)>();
            foreach (var item in arr.OfType<Dictionary<string, object>>())
            {
                var name = (item.TryGetValue("name", out var n) ? n?.ToString() : null)?.Replace("|", "/").Trim() ?? "";
                if (name.Length == 0) continue;
                if (name.Length > 40) name = name.Substring(0, 40);
                if (!(item.TryGetValue("settings", out var st) && st is Dictionary<string, object> set)) continue;
                var parts = set.Where(kv => ProfileKeys.Contains(kv.Key) && kv.Value != null)
                               .Select(kv => kv.Key + ":" + kv.Value.ToString().Replace(";", "").Replace("|", "")).ToList();
                if (parts.Count == 0) continue;
                if (result.Any(r => string.Equals(r.Item1, name, StringComparison.OrdinalIgnoreCase))) continue;   // twice in the file: first one wins
                result.Add((name, string.Join(";", parts)));
            }
            return result;
        }

        /// <summary>Indents JavaScriptSerializer output so the file is readable (it has no indent option).</summary>
        static string PrettyJson(string json)
        {
            var sb = new System.Text.StringBuilder();
            int indent = 0; bool str = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (str) { sb.Append(c); if (c == '\\') sb.Append(json[++i]); else if (c == '"') str = false; continue; }
                switch (c)
                {
                    case '"': str = true; sb.Append(c); break;
                    case '{': case '[': sb.Append(c).Append("\r\n").Append(' ', ++indent * 2); break;
                    case '}': case ']': sb.Append("\r\n").Append(' ', --indent * 2).Append(c); break;
                    case ',': sb.Append(c).Append("\r\n").Append(' ', indent * 2); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        void DeleteProfile(int index)
        {
            if (index < 0 || index >= cfg.Profiles.Count) return;
            var name = cfg.Profiles[index].name;
            cfg.Profiles.RemoveAt(index);
            cfg.Save();
            lblPic.Text = $"Profile “{name}” deleted.";
            lblPic.ForeColor = Theme.Muted;
            SchedulePush();
        }

        // classic UI buttons
        Task SaveMyProfile() => SaveProfile("My profile");
        async Task ApplyMyProfile()
        {
            if (cfg.Profiles.Count == 0)
            {
                lblPic.Text = "No profile saved yet. Adjust the picture, then save it as a profile.";
                lblPic.ForeColor = Color.DarkOrange;
                return;
            }
            await ApplyProfile(Math.Max(0, cfg.Profiles.FindIndex(p => p.name == "My profile")));
        }

        static void AddRow(TableLayoutPanel t, string label, Control c, Control extra = null)
        {
            int r = t.RowCount++;
            t.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 10, 6, 0) }, 0, r);
            c.Margin = new Padding(3, 6, 3, 0);
            t.Controls.Add(c, 1, r);
            if (extra != null) t.Controls.Add(extra, 2, r);
        }

        async Task LoadPicture()
        {
            var s = await tv.GetSettings("picture", Sliders.Select(x => x.key).Concat(new[] { "pictureMode", "energySaving", "colorTemperature", "gamma" })
                                                    .Concat(ProfileKeys).Distinct().ToArray());
            tvPicture = s.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
            picLoading = true;
            try
            {
                foreach (var (key, _, max) in Sliders)
                    if (s.TryGetValue(key, out var v) && int.TryParse(v?.ToString(), out int n))
                    {
                        sliderCtl[key].bar.Value = Math.Max(0, Math.Min(max, n));
                        sliderCtl[key].val.Text = n.ToString();
                    }
                var mode = TvClient.Str(s, "pictureMode");
                var list = ModesFor(mode);
                if (mode != null && Array.FindIndex(list, m => m.id == mode) < 0)
                    list = list.Concat(new[] { (mode, mode) }).ToArray();      // unknown mode – show it once
                if (list != currentModes || cmbMode.Items.Count != list.Length)
                {
                    currentModes = list;
                    cmbMode.Items.Clear();
                    foreach (var m in list) cmbMode.Items.Add(m.label);
                }
                cmbMode.SelectedIndex = Array.FindIndex(currentModes, m => m.id == mode);
                if (int.TryParse(TvClient.Str(s, "colorTemperature"), out int ct))
                {
                    tempBar.Value = Math.Max(0, Math.Min(100, ct + 50));
                    tempVal.Text = TempLabel(ct);
                }
                var gm = TvClient.Str(s, "gamma");
                cmbGamma.SelectedIndex = Array.FindIndex(GammaModes, g => g.id == gm);
                var en = TvClient.Str(s, "energySaving");
                cmbEnergy.SelectedIndex = Array.FindIndex(EnergyModes, m => m.id == en);
            }
            finally { picLoading = false; SchedulePush(); }
        }

        // ---------------- companion ----------------

        // tab controls (values are stored only on “Save”)
        CheckBox chkWakeInput, chkAuto, chkOnStart, chkOnWake, chkOffShut, chkOffRestart, chkOffSleep;
        ComboBox cmbDisp, cmbIn;
        Label lblSaved;
        static readonly string[] InputIds = { "", "HDMI_1", "HDMI_2", "HDMI_3", "HDMI_4" };

        Panel BuildCompanionTab()
        {
            var page = new Panel { Text = "Power on / off", AutoScroll = true };
            var f = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Padding = new Padding(0), WrapContents = false };

            CheckBox Chk(string text)
            {
                var c = new CheckBox { Text = text, AutoSize = true, Margin = new Padding(3, 5, 3, 0) };
                c.CheckedChanged += (s, e) => MarkDirty();
                f.Controls.Add(c);
                return c;
            }
            Label Head(string text)
            {
                var l = new Label { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 14, 3, 0) };
                f.Controls.Add(l);
                return l;
            }

            Head("Program");
            chkAuto = Chk("Start with Windows (hidden in the tray next to the clock)");
            chkWakeInput = Chk("Turn the TV screen back on with the mouse or keyboard (after “Screen off”)");

            Head("Turning the TV on");
            chkOnStart = Chk("When the PC starts");
            chkOnWake = Chk("When the PC wakes from sleep");

            Head("Turning the TV off");
            chkOffShut = Chk("When the PC shuts down");
            chkOffRestart = Chk("When the PC restarts");
            chkOffSleep = Chk("When the PC goes to sleep");

            Head("When Windows turns off the display (idle)");
            cmbDisp = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360, Margin = new Padding(3, 5, 3, 0) };
            cmbDisp.Items.AddRange(new object[] { "Do nothing", "Turn off only the TV screen (quick to come back)", "Turn off the TV" });
            cmbDisp.SelectedIndexChanged += (s, e) => MarkDirty();
            f.Controls.Add(cmbDisp);

            Head("Turn off only if the TV is on the PC input");
            cmbIn = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360, Margin = new Padding(3, 5, 3, 0) };
            cmbIn.Items.AddRange(new object[] { "Any input (always turn off)", "HDMI 1", "HDMI 2", "HDMI 3", "HDMI 4" });
            cmbIn.SelectedIndexChanged += (s, e) => MarkDirty();
            f.Controls.Add(cmbIn);
            f.Controls.Add(new Label
            {
                Text = "So the TV doesn't turn off while someone watches Netflix or plays PS5 when the PC shuts down.\n" +
                       "To turn the TV on, “Turn on via Wi-Fi / LAN” must be enabled on the TV.",
                AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Theme.Muted, Margin = new Padding(3, 4, 3, 0)
            });

            Head("Service (also works on the sign-in screen, before anyone signs in)");
            var svcRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            lblSvc = new Label { AutoSize = true, Margin = new Padding(3, 10, 10, 0) };
            svcRow.Controls.Add(lblSvc);
            btnSvc = Btn("", Blue, ToggleService, 200, Icons.Settings);
            svcRow.Controls.Add(btnSvc);
            f.Controls.Add(svcRow);
            f.Controls.Add(new Label
            {
                Text = "The service turns the TV on when the PC starts and off at shutdown, restart and sleep, " +
                       "even when nobody is signed in. It uses the settings from this tab. Installing requires an administrator.",
                AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Theme.Muted, Margin = new Padding(3, 4, 3, 0)
            });
            Shown += (s, e) => RefreshServiceUi();

            var btns = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 14, 0, 0) };
            btns.Controls.Add(Btn("Save", Green, () => { SaveCompanion(); return Task.CompletedTask; }, 130, Icons.Save));
            btns.Controls.Add(Btn("Cancel", Dark, () => { LoadCompanion(); return Task.CompletedTask; }, 130, Icons.Undo));
            lblSaved = new Label { AutoSize = true, Margin = new Padding(10, 12, 0, 0) };
            btns.Controls.Add(lblSaved);
            f.Controls.Add(btns);

            var holderC = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(14, 4, 14, 6), Location = new Point(0, 0) };
            holderC.Controls.Add(Card.Wrap("TV power on / off", f, Icons.Power, 660));
            page.Controls.Add(holderC);
            LoadCompanion();
            return page;
        }

        bool loadingCompanion;
        Label lblSvc;
        Button btnSvc;

        void RefreshServiceUi()
        {
            var st = TvService.Status();
            lblSvc.Text = st == null ? "Service not installed" : "Service: " + st;
            lblSvc.ForeColor = st == null ? Theme.Muted : Green;
            btnSvc.Text = st == null ? "Instaliraj servis" : "Ukloni servis";
        }

        async Task ToggleService()
        {
            if (lblSaved.ForeColor == Color.DarkOrange && lblSaved.Text.Length > 0) SaveCompanion();
            bool installed = TvService.IsInstalled();
            var args = installed ? "--uninstall-service" : $"--install-service \"{Config.FilePath}\"";
            try
            {
                var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, args)
                { UseShellExecute = true, Verb = "runas" });
                await Task.Run(() => p.WaitForExit(30000));
                if (p.ExitCode != 0)
                    MessageBox.Show(this, "Failed. Details are in log.txt.", "Service", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch { }   // the user declined UAC
            cfg.ServiceWanted = TvService.IsInstalled();
            cfg.Save();
            RefreshServiceUi();
        }

        /// <summary>Big Windows updates sometimes remove or stop services. If the user had installed it and it isn't
        /// running, start it (or tell the user to install it again).</summary>
        async Task CheckServiceHealth()
        {
            await Task.Delay(8000);
            var st = await Task.Run(() => TvService.Status());
            if (st != null && !cfg.ServiceWanted) { cfg.ServiceWanted = true; cfg.Save(); }   // installed by an older version
            if (!cfg.ServiceWanted || st == "running") return;
            if (st == "stopped")
            {
                if (await Task.Run(() => TvService.TryStart())) { Log("Service was stopped – started it again"); return; }
                Log("Service is stopped and couldn't be started");
            }
            else if (st == null) Log("Service is missing (removed by a Windows update?)");
            else return;   // starting or stopping right now
            var text = st == null
                ? L("Servis više nije instaliran (vjerojatno ga je uklonilo ažuriranje Windowsa). Instaliraj ga ponovno: Paljenje / gašenje → Servis.",
                    "The service is no longer installed (probably removed by a Windows update). Install it again: Power on / off → Service.",
                    "Der Dienst ist nicht mehr installiert (wahrscheinlich durch ein Windows-Update entfernt). Neu installieren: Ein / Aus → Dienst.")
                : L("Servis ne radi. Ukloni ga i ponovno instaliraj: Paljenje / gašenje → Servis.",
                    "The service isn't running. Remove and install it again: Power on / off → Service.",
                    "Der Dienst läuft nicht. Entfernen und neu installieren: Ein / Aus → Dienst.");
            tray?.ShowBalloonTip(10000, "LG TV Remote", text, ToolTipIcon.Warning);
            Post(new { type = "toast", text });
            RefreshServiceUi();
            PushState();
        }

        void MarkDirty()
        {
            if (loadingCompanion || lblSaved == null) return;
            lblSaved.Text = "Changes not saved";
            lblSaved.ForeColor = Color.DarkOrange;
        }

        void LoadCompanion()
        {
            loadingCompanion = true;
            chkAuto.Checked = cfg.AutoStart;
            chkWakeInput.Checked = cfg.WakeOnInput;
            chkOnStart.Checked = cfg.OnStartup;
            chkOnWake.Checked = cfg.OnWake;
            chkOffShut.Checked = cfg.OffShutdown;
            chkOffRestart.Checked = cfg.OffRestart;
            chkOffSleep.Checked = cfg.OffSleep;
            cmbDisp.SelectedIndex = Math.Max(0, Math.Min(2, cfg.DisplayOffAction));
            cmbIn.SelectedIndex = Math.Max(0, Array.IndexOf(InputIds, cfg.PcInput));
            lblSaved.Text = "";
            loadingCompanion = false;
        }

        void SaveCompanion()
        {
            cfg.AutoStart = chkAuto.Checked;
            cfg.WakeOnInput = chkWakeInput.Checked;
            cfg.OnStartup = chkOnStart.Checked;
            cfg.OnWake = chkOnWake.Checked;
            cfg.OffShutdown = chkOffShut.Checked;
            cfg.OffRestart = chkOffRestart.Checked;
            cfg.OffSleep = chkOffSleep.Checked;
            cfg.DisplayOffAction = cmbDisp.SelectedIndex;
            cfg.PcInput = InputIds[Math.Max(0, cmbIn.SelectedIndex)];
            cfg.Save();
            var ok = SetAutoStart(cfg.AutoStart);
            lblSaved.Text = ok ? "Saved" : "Saved, but autostart could not be set";
            lblSaved.ForeColor = ok ? Green : Red;
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        const string RunName = "LG TV Remote";
        const string OldRunName = "LG Daljinski";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool DeleteFile(string path);

        const string TaskName = "LG TV daljinski";   // old Task Scheduler task (removed if still present)

        static int Schtasks(string args)
        {
            try
            {
                var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
                p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
                p.WaitForExit(10000);
                return p.ExitCode;
            }
            catch { return -1; }
        }

        /// <summary>Autostart via the standard Run key (Defender kept deleting the Task Scheduler task).</summary>
        static bool SetAutoStart(bool on)
        {
            // remove the old Task Scheduler task if it's still there
            try
            {
                var old = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Tasks", TaskName);
                if (System.IO.File.Exists(old)) Schtasks($"/delete /tn \"{TaskName}\" /f");
            }
            catch { }
            try
            {
                // entry from older versions
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) k.DeleteValue(OldRunName, false);
                using (var k = Registry.CurrentUser.CreateSubKey(ApprovedKey)) k.DeleteValue(OldRunName, false);
            }
            catch { }
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (!on) { k.DeleteValue(RunName, false); Log("Autostart disabled"); return true; }
                    var want = $"\"{Application.ExecutablePath}\" --tray";
                    if (k.GetValue(RunName) as string != want) { k.SetValue(RunName, want); Log("Autostart set: " + want); }
                }
                // if it was disabled in Task Manager → Startup apps, enable it again
                using (var k = Registry.CurrentUser.CreateSubKey(ApprovedKey))
                    if (k.GetValue(RunName) is byte[] b && b.Length > 0 && b[0] != 2)
                        k.SetValue(RunName, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                return true;
            }
            catch (Exception ex) { Log("Autostart error: " + ex.Message); return false; }
        }

        bool CompanionActive => cfg.AutoStart || cfg.OffShutdown || cfg.OffRestart || cfg.OffSleep || cfg.OnWake || cfg.DisplayOffAction > 0;

        void BuildTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open", null, (s, e) => ShowWindow());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Turn on the TV", null, async (s, e) => await PowerOn());
            menu.Items.Add("Turn off the TV", null, async (s, e) => await Do(() => tv.Request("system/turnOff")));
            menu.Items.Add("Turn off the TV screen", null, async (s, e) => await Do(ScreenOffManual));
            menu.Items.Add("Turn on the TV screen", null, async (s, e) => await Do(() => tv.SetScreen(true)));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (s, e) => { reallyExit = true; Close(); });
            TranslateTray(menu);
            tray = new NotifyIcon { Icon = Icon ?? SystemIcons.Application, Text = "LG TV Remote", ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (s, e) => ShowWindow();
            if (cfg.AutoStart) Task.Run(() => SetAutoStart(true));   // check every time that it exists and points to this exe
            _ = CheckServiceHealth();
            if (StartInTray) { Log("Started with Windows"); tray.ShowBalloonTip(3000, "LG TV Remote", L("Radi u pozadini.", "Running in the background.", "Läuft im Hintergrund."), ToolTipIcon.None); }

            FormClosing += (s, e) =>
            {
                if (!reallyExit && e.CloseReason == CloseReason.UserClosing && CompanionActive)
                {
                    e.Cancel = true;
                    Hide();
                    tray.ShowBalloonTip(2000, "LG TV Remote", L("Program radi u pozadini. Desni klik na ikonu za izlaz.", "Still running in the background. Right-click the icon to exit.", "Läuft im Hintergrund weiter. Rechtsklick auf das Symbol zum Beenden."), ToolTipIcon.Info);
                    return;
                }
                tray.Visible = false;
                if (displayNotify != IntPtr.Zero) UnregisterPowerSettingNotification(displayNotify);
                tv?.Dispose();
            };
        }

        // language of the tray menu and notifications (hr / en / de)
        internal string L(string hr, string en, string de) => cfg.Lang == "en" ? en : cfg.Lang == "de" ? de : hr;

        void TranslateTray(ContextMenuStrip menu)
        {
            var t = new[]
            {
                L("Otvori", "Open", "Öffnen"), null, L("Upali TV", "Turn TV on", "TV einschalten"), L("Ugasi TV", "Turn TV off", "TV ausschalten"),
                L("Isključi ekran TV-a", "TV screen off", "TV-Bildschirm aus"), L("Uključi ekran TV-a", "TV screen on", "TV-Bildschirm an"), null,
                L("Izlaz", "Exit", "Beenden")
            };
            for (int i = 0; i < t.Length && i < menu.Items.Count; i++) if (t[i] != null) menu.Items[i].Text = t[i];
            if (tray != null) tray.Text = L("LG TV daljinski", "LG TV Remote", "LG TV Fernbedienung") + " " + AppInfo.Version;
        }

        void ShowWindow()
        {
            if (!ShowInTaskbar) ShowInTaskbar = true;
            Show();
            WindowState = FormWindowState.Normal;
            if (!sized) ApplySize();
            if (webMode) Post(new { type = "measure" });
            Activate();
        }

        // ---------------- screen comes back with mouse / keyboard ----------------

        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize, dwTime; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO lii);
        static uint LastInput() { var l = new LASTINPUTINFO { cbSize = 8 }; GetLastInputInfo(ref l); return l.dwTime; }

        Timer wakeWatch;
        uint wakeAfter;

        async Task ScreenOffManual()
        {
            await tv.SetScreen(false);
            if (!cfg.WakeOnInput) return;
            wakeAfter = unchecked((uint)Environment.TickCount + 1500);   // a click on the button doesn't count
            if (wakeWatch == null)
            {
                wakeWatch = new Timer { Interval = 250 };
                wakeWatch.Tick += async (s, e) =>
                {
                    if ((int)(LastInput() - wakeAfter) <= 0) return;
                    wakeWatch.Stop();
                    await Do(() => tv.SetScreen(true));
                };
            }
            wakeWatch.Start();
        }

        // ---------------- power events ----------------

        const int WM_QUERYENDSESSION = 0x11, WM_POWERBROADCAST = 0x218, PBT_POWERSETTINGCHANGE = 0x8013;
        const long ENDSESSION_LOGOFF = 0x80000000;
        static Guid GUID_CONSOLE_DISPLAY_STATE = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47");

        [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid g, int flags);
        [DllImport("user32.dll")] static extern bool UnregisterPowerSettingNotification(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool ShutdownBlockReasonCreate(IntPtr h, string reason);
        [DllImport("user32.dll")] static extern bool ShutdownBlockReasonDestroy(IntPtr h);

        void HookPower()
        {
            void reg() { displayFirst = true; try { displayNotify = RegisterPowerSettingNotification(Handle, ref GUID_CONSOLE_DISPLAY_STATE, 0); } catch { } }
            HandleCreated += (s, e) => reg();
            if (IsHandleCreated) reg();
            SystemEvents.PowerModeChanged += (s, e) =>
            {
                if (e.Mode == PowerModes.Suspend && cfg.OffSleep && !TvService.IsInstalled()) BackgroundOff(false);   // otherwise the service does it
                else if (e.Mode == PowerModes.Resume && cfg.OnWake)
                    BeginInvoke((Action)(async () => { await Task.Delay(4000); await PowerOnAll(); }));
            };
        }

        const int WM_DPICHANGED = 0x02E0;
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);

        /// <summary>Scale of the monitor the window is on (DeviceDpi only reports the primary monitor's DPI on .NET Framework).</summary>
        float UiScale()
        {
            try { uint d = GetDpiForWindow(Handle); if (d > 0) return d / 96f; } catch { }
            return DeviceDpi / 96f;
        }

        protected override void WndProc(ref Message m)
        {
            // The app turns the TV off here even when the service is installed: at this point the network still works,
            // by the time the service hears about the shutdown it often doesn't any more. It leaves a note for the service.
            if (m.Msg == WM_QUERYENDSESSION && (cfg.OffShutdown || cfg.OffRestart) && ((long)m.LParam & ENDSESSION_LOGOFF) == 0
                && (DateTime.Now - shutdownHandledAt).TotalMinutes > 1)
            {
                shutdownHandledAt = DateTime.Now;   // once per shutdown (Windows may ask again; a cancelled one is retried later)
                bool off = TurnOffOnShutdown(cfg, 1000);   // Windows waits ~5 s for apps, BackgroundOff takes up to 4
                MarkShutdownHandled();
                if (off)
                {
                    try { ShutdownBlockReasonCreate(Handle, "Turning off the TV…"); } catch { }
                    BackgroundOff(false);
                    try { ShutdownBlockReasonDestroy(Handle); } catch { }
                    reallyExit = true;
                }
            }
            else if (m.Msg == WM_POWERBROADCAST && (int)m.WParam == PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
            {
                // POWERBROADCAST_SETTING: Guid (16) + DataLength (4) + Data
                var g = (Guid)Marshal.PtrToStructure(m.LParam, typeof(Guid));
                if (g == GUID_CONSOLE_DISPLAY_STATE)
                {
                    int state = Marshal.ReadInt32(m.LParam, 20);   // 0 off, 1 on, 2 dimmed
                    displayState = state;
                    if (displayFirst) displayFirst = false;         // skip the first one (current state)
                    else OnDisplayState(state);
                }
            }
            else if (m.Msg == WM_DISPLAYCHANGE) TopologyChanged();
            base.WndProc(ref m);
            // moved to a monitor with a different scale: size the window again (keeps its position)
            if (m.Msg == WM_DPICHANGED && webMode && sized) BeginInvoke((Action)(() => { ApplySize(); Post(new { type = "measure" }); }));
        }

        DateTime shutdownHandledAt;

        static readonly string[] RestartWords = { "restart", "reboot", "ponovn", "neustart", "redémarr", "riavvi", "reinici", "uudelleen", "opnieuw" };
        static readonly string[] ShutdownWords = { "power off", "shutdown", "shut down", "isključ", "iskljuc", "herunterfahren", "ausschalten", "arrêt", "apagar", "spegn", "sammuta", "afsluiten", "uitschakelen" };

        /// <summary>Restart (true), shutdown (false) or unknown (null)? Windows writes it to the event log (ID 1074),
        /// sometimes a moment after it starts closing apps, so this looks a few times.</summary>
        internal static bool? ShutdownIsRestart(int waitMs)
        {
            string type = "", detail = "event 1074 not found";
            var until = DateTime.Now.AddMilliseconds(waitMs);
            do
            {
                try
                {
                    var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System",
                        System.Diagnostics.Eventing.Reader.PathType.LogName,
                        "*[System[(EventID=1074) and TimeCreated[timediff(@SystemTime) <= 120000]]]") { ReverseDirection = true };
                    using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
                    using (var ev = r.ReadEvent())
                        if (ev != null)
                        {
                            var props = ev.Properties.Select(p => p.Value?.ToString() ?? "").ToList();
                            type = props.Count > 4 ? props[4] : "";
                            detail = $"{ev.ProviderName}, {props.Count} fields: " + string.Join(" | ", props.Take(7));
                            var t = type.ToLowerInvariant();
                            if (RestartWords.Any(t.Contains)) { Log($"PC shutdown: type=\"{type}\" → restart"); return true; }
                            if (ShutdownWords.Any(t.Contains)) { Log($"PC shutdown: type=\"{type}\" → shutdown"); return false; }
                        }
                }
                catch (Exception ex) { detail = "event log: " + ex.Message; }
                if (DateTime.Now >= until) break;
                System.Threading.Thread.Sleep(250);
            } while (true);
            Log($"PC shutdown: type unknown ({detail})");
            return null;
        }

        /// <summary>Should the TV be turned off for this shutdown/restart? When it can't tell which one it is and the two
        /// settings differ, it leaves the TV on – a TV left on is less annoying than one turned off on a restart.</summary>
        internal static bool TurnOffOnShutdown(Config cfg, int waitMs)
        {
            if (cfg.OffShutdown == cfg.OffRestart)
            {
                Log("PC shutdown/restart → " + (cfg.OffShutdown ? "turning the TV off" : "leaving the TV on"));
                return cfg.OffShutdown;
            }
            var restart = ShutdownIsRestart(waitMs);
            if (restart == null) { Log("PC shutdown: can't tell restart from shutdown – leaving the TV on"); return false; }
            return restart.Value ? cfg.OffRestart : cfg.OffShutdown;
        }

        static string ShutdownMarker => System.IO.Path.Combine(Config.Dir, "shutdown-handled.txt");

        static void MarkShutdownHandled()
        {
            try { System.IO.File.WriteAllText(ShutdownMarker, DateTime.UtcNow.Ticks.ToString()); } catch { }
        }

        /// <summary>For the service: did the app already deal with this shutdown (in the last 2 minutes)?</summary>
        internal static bool ShutdownHandledByApp()
        {
            try
            {
                if (!System.IO.File.Exists(ShutdownMarker)) return false;
                var ok = long.TryParse(System.IO.File.ReadAllText(ShutdownMarker).Trim(), out long t)
                         && DateTime.UtcNow.Ticks - t < TimeSpan.FromMinutes(2).Ticks;
                System.IO.File.Delete(ShutdownMarker);
                return ok;
            }
            catch { return false; }
        }

        internal static void Log(string text)
        {
            try
            {
                var dir = Config.Dir;
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "log.txt"), $"{DateTime.Now:dd.MM.yyyy HH:mm:ss}  {text}\r\n");
            }
            catch { }
        }

        async void OnDisplayState(int state)
        {
            try
            {
                if (state == 2) return;
                if (state == 1 && startupOnPending)
                {
                    startupOnPending = false;
                    Log("Display on – turning the TV on (wasn't done at start because the display was off)");
                    await PowerOnAll();
                    return;
                }
                Log("Display " + (state == 0 ? "off" : "on") + (cfg.DisplayOffAction == 0 ? " – setting is “Do nothing”"
                    : cfg.DisplayOffAction == 1 ? " – TV screen " + (state == 0 ? "off" : "on") : " – TV " + (state == 0 ? "off" : "on")));
                if (cfg.DisplayOffAction == 0) return;
                if (state == 0)
                {
                    IdleHandOver();
                    if (cfg.DisplayOffAction == 1) await ForAllTvs(c => c.SetScreen(false), true);
                    else await ForAllTvs(c => c.Request("system/turnOff"), true);
                }
                else if (state == 1)
                {
                    if (cfg.DisplayOffAction == 1)
                    {
                        // screen back on; a TV that has gone to standby in the meantime is turned on
                        var list = PcDisplay.ListDisplays();
                        await Task.WhenAll(KnownTvs.Where(t => InUse(t, list)).ToList().Select(t => Task.Run(async () =>
                        {
                            bool ok = false;
                            await OnTv(t, async c => { await c.SetScreen(true); ok = true; }, false);
                            if (!ok && !string.IsNullOrEmpty(t.Mac)) await TvClient.EnsureOn(t.Ip, t.Key, t.Mac.Split(','), 30, x => Log(t.Label + ": " + x));
                        })));
                        if (tv == null || !tv.Connected) await Connect(false);
                    }
                    else await PowerOnAll();
                }
            }
            catch { }
        }

        async Task<bool> OnPcInput()
        {
            if (string.IsNullOrEmpty(cfg.PcInput)) return true;
            try
            {
                var app = await tv.ForegroundApp();
                return app.EndsWith("." + cfg.PcInput.Replace("_", "").ToLowerInvariant(), StringComparison.OrdinalIgnoreCase);
            }
            catch { return true; }
        }

        /// <summary>synchronous turn-off of all TVs in use (PC shutdown/sleep) – no UI, at most ~4 s</summary>
        void BackgroundOff(bool screenOnly)
        {
            try
            {
                Task.Run(() => ForAllTvs(c => screenOnly ? c.SetScreen(false) : (Task)c.Request("system/turnOff", null, 3000), true)).Wait(4000);
            }
            catch { }
        }
    }
}
