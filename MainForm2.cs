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
        IntPtr displayNotify = IntPtr.Zero;

        // ---------------- kartice ----------------

        void BuildTabs(Control remoteRoot)
        {
            TvClient.DebugLog = MainForm.Log;

            // vlastite kartice (sistemski TabControl se ne može obojiti za tamnu temu)
            tabHeader = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(14, 10, 14, 6) };
            var host = new Panel { Dock = DockStyle.Fill };
            var remotePage = new Panel { Text = "Daljinski", AutoScroll = true };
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
            host.BringToFront();      // Fill se raspoređuje zadnji
            StyleTabs();

            Load += async (s, e) => { if (!StartInTray) ApplySize(); if (StartTab > 0 && StartTab < pages.Length) await SelectPage(StartTab); };

            // tema Windowsa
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

        // veličina prozora prema najvećoj kartici (tek kad je raspored gotov i prozor nije minimiziran)
        void ApplySize()
        {
            if (WindowState == FormWindowState.Minimized) return;
            if (webMode)
            {
                float sc = DeviceDpi / 96f;
                var waW = Screen.FromControl(this).WorkingArea;
                var bd = Size - ClientSize;
                MinimumSize = Size.Empty;
                int hCss = webContentHeight > 0 ? webContentHeight : 800;
                ClientSize = new Size(Math.Min((int)(1090 * sc), waW.Width - bd.Width), Math.Min((int)(hCss * sc), waW.Height - bd.Height));
                FormBorderStyle = FormBorderStyle.FixedSingle;   // fiksna veličina prema najvećoj stranici
                MaximizeBox = false;
                if (!webCentered) { CenterToScreen(); webCentered = true; }
                else
                {   // ostani gdje jesi, samo ne izlazi preko ruba ekrana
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

        // ---------------- slika ----------------

        static readonly (string id, string label)[] PictureModes =
        {
            ("vivid", "Živo"), ("normal", "Standardno"), ("eco", "Eco / Auto ušteda"), ("cinema", "Kino"),
            ("sports", "Sport"), ("game", "Igre (Game Optimizer)"), ("filmMaker", "Filmmaker"),
            ("expert1", "ISF Expert (svijetla soba)"), ("expert2", "ISF Expert (tamna soba)"), ("personalized", "Osobno")
        };
        static readonly (string id, string label)[] HdrModes =
        {
            ("hdrVivid", "Živo (HDR)"), ("hdrStandard", "Standardno (HDR)"), ("hdrCinemaBright", "Kino dom (HDR)"), ("hdrCinema", "Kino (HDR)"),
            ("hdrFilmMaker", "Filmmaker (HDR)"), ("hdrGame", "Igre (HDR)"), ("hdrPersonalized", "Osobno (HDR)")
        };
        static readonly (string id, string label)[] DolbyModes =
        {
            ("dolbyHdrVivid", "Živo (Dolby Vision)"), ("dolbyHdrStandard", "Standardno (Dolby Vision)"), ("dolbyHdrCinemaBright", "Kino dom (Dolby Vision)"),
            ("dolbyHdrCinema", "Kino (Dolby Vision)"), ("dolbyHdrGame", "Igre (Dolby Vision)"), ("dolbyHdrPersonalized", "Osobno (Dolby Vision)")
        };
        (string id, string label)[] currentModes = PictureModes;

        static (string id, string label)[] ModesFor(string mode) =>
            mode == null ? PictureModes : mode.StartsWith("dolbyHdr") ? DolbyModes : mode.StartsWith("hdr") ? HdrModes : PictureModes;

        static readonly (string id, string label)[] EnergyModes =
        {
            ("off", "Isključeno"), ("auto", "Automatski"), ("min", "Minimalno"), ("med", "Srednje"), ("max", "Maksimalno"), ("screen_off", "Isključi ekran")
        };
        static readonly (string key, string label, int max)[] Sliders =
        {
            ("backlight", "OLED svjetlina (Pixel)", 100), ("contrast", "Kontrast", 100), ("brightness", "Svjetlina (crna)", 100),
            ("color", "Boja", 100), ("sharpness", "Oštrina", 50)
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
            ("low", "1.9"), ("medium", "2.2"), ("mediumHavingLevel", "2.2 (s razinom)"), ("high1", "BT.1886"), ("high2", "2.4")
        };
        static string TempLabel(int ct) => ct < 0 ? $"Toplo {-ct}" : ct > 0 ? $"Hladno {ct}" : "Neutralno";

        Panel BuildPictureTab()
        {
            var page = new Panel { Text = "Slika", AutoScroll = true };
            var t = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Padding = new Padding(0) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 340));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 60));

            // --- brzi profili ---
            var presetsBox = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(600, 0), Margin = new Padding(0, 0, 0, 8) };
            foreach (var p in Presets)
            {
                var preset = p;
                var b = Btn(preset.name, Wine, () => Do(() => ApplyPreset(preset.name, preset.settings, preset.hdr)), 190, Icons.Picture);
                new ToolTip().SetToolTip(b, preset.hint);
                presetsBox.Controls.Add(b);
            }
            presetsBox.Controls.Add(Btn("Moj profil", Blue, () => Do(ApplyMyProfile), 190, Icons.Picture));
            presetsBox.Controls.Add(Btn("Spremi kao moj profil", Dark, () => Do(SaveMyProfile), 220, Icons.Save));
            var presetsLbl = new Label { Text = "Brzi profili", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 4, 0, 2) };
            t.Controls.Add(presetsLbl, 0, t.RowCount++);
            t.SetColumnSpan(presetsLbl, 3);
            t.Controls.Add(presetsBox, 0, t.RowCount++);
            t.SetColumnSpan(presetsBox, 3);
            var manualLbl = new Label { Text = "Ručno", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 8, 0, 2) };
            t.Controls.Add(manualLbl, 0, t.RowCount++);
            t.SetColumnSpan(manualLbl, 3);

            foreach (var m in PictureModes) cmbMode.Items.Add(m.label);
            // samo kad korisnik stvarno odabere (ne kotačić miša ni osvježavanje popisa)
            cmbMode.MouseWheel += (s, e) => ((HandledMouseEventArgs)e).Handled = true;
            cmbMode.SelectionChangeCommitted += async (s, e) =>
            {
                if (picLoading || cmbMode.SelectedIndex < 0) return;
                var (id, label) = currentModes[cmbMode.SelectedIndex];
                cmbMode.Enabled = false;
                lblPic.Text = $"Prebacujem na „{label}”…"; lblPic.ForeColor = Theme.Muted;
                try
                {
                    await Do(async () =>
                    {
                        await tv.SetSettings("picture", TvClient.Obj("pictureMode", id));
                        // TV naredbu izvrši s kašnjenjem – pričekaj dok ne javi novi način (najviše ~5 s)
                        string now = null;
                        for (int i = 0; i < 10; i++)
                        {
                            await Task.Delay(500);
                            now = TvClient.Str(await tv.GetSettings("picture", "pictureMode"), "pictureMode");
                            if (now == id) break;
                        }
                        await LoadPicture();
                        lblPic.Text = now == id ? $"Način slike: {label}" : $"TV nije prebacio na „{label}” (ostao: {now}). U HDR-u su dostupni samo HDR načini.";
                        lblPic.ForeColor = now == id ? Green : Color.DarkOrange;
                    });
                }
                finally { cmbMode.Enabled = true; }
            };
            AddRow(t, "Način slike", cmbMode);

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

            // temperatura boje: LG interno -50 = Toplo 50, 0 = neutralno, +50 = Hladno 50 (lijevo toplo)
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
                    Log($"Temperatura boje: poslano {want}, TV javlja {got}");
                    lblPic.Text = int.TryParse(got, out int g) && g == want
                        ? $"TV je prihvatio: {TempLabel(g)}"
                        : $"TV javlja {(int.TryParse(got, out g) ? TempLabel(g) : got)} umjesto {TempLabel(want)}";
                    lblPic.ForeColor = got == want.ToString() ? Green : Color.DarkOrange;
                });
            }
            tempBar.MouseUp += applyTemp;
            tempBar.KeyUp += applyTemp;
            AddRow(t, "Temperatura boje", tempBar, tempVal);
            t.ColumnStyles[2].Width = 90;

            foreach (var g in GammaModes) cmbGamma.Items.Add(g.label);
            cmbGamma.MouseWheel += (s, e) => ((HandledMouseEventArgs)e).Handled = true;
            cmbGamma.SelectionChangeCommitted += async (s, e) =>
            {
                if (picLoading || cmbGamma.SelectedIndex < 0) return;
                await Do(() => tv.SetSettings("picture", TvClient.Obj("gamma", GammaModes[cmbGamma.SelectedIndex].id)));
            };
            AddRow(t, "Gama", cmbGamma);

            foreach (var m in EnergyModes) cmbEnergy.Items.Add(m.label);
            cmbEnergy.MouseWheel += (s, e) => ((HandledMouseEventArgs)e).Handled = true;
            cmbEnergy.SelectionChangeCommitted += async (s, e) =>
            {
                if (picLoading || cmbEnergy.SelectedIndex < 0) return;
                await Do(() => tv.SetSettings("picture", TvClient.Obj("energySaving", EnergyModes[cmbEnergy.SelectedIndex].id)));
            };
            AddRow(t, "Ušteda energije", cmbEnergy);

            var btns = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
            btns.Controls.Add(Btn("Učitaj s TV-a", Dark, () => Do(LoadPicture), 160, Icons.Refresh));
            btns.Controls.Add(Btn("Ekran isključi", Dark, () => Do(ScreenOffManual), 160, Icons.Tv));
            t.Controls.Add(btns, 1, t.RowCount);
            t.SetColumnSpan(btns, 2);
            t.RowCount++;

            lblPic.Text = "Promjene vrijede za način slike i ulaz koji su trenutno aktivni na TV-u (npr. HDMI 1 + Igre).";
            t.Controls.Add(lblPic, 0, t.RowCount);
            t.SetColumnSpan(lblPic, 3);
            var holderP = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(14, 4, 14, 6), Location = new Point(0, 0) };
            holderP.Controls.Add(Card.Wrap("Postavke slike", t, Icons.Picture, 660));
            page.Controls.Add(holderP);
            return page;
        }

        // ---------------- profili ----------------

        static Dictionary<string, object> S(params object[] kv) => TvClient.Obj(kv);

        // vrijednosti prema RTINGS (C5 kalibracija), AVPasión vodiču za C5/G5 i forumima; „Peak Brightness” se ne šalje jer ga PC način zaključa.
        // Zadnji element: što se mijenja ako je signal HDR (TV za HDR pamti zasebne postavke).
        static readonly (string name, string hint, Dictionary<string, object> settings, Dictionary<string, object> hdr)[] Presets =
        {
            ("PC – rad", "Za Windows desktop: OLED svjetlina 40 (manje trošenja panela kod statične slike), kontrast 85, Topla 40, gama 2.2, oštrina 0",
                S("pictureMode", "game", "backlight", 40, "contrast", 85, "brightness", 50, "color", 50, "sharpness", 0,
                  "colorTemperature", -40, "gamma", "medium", "dynamicContrast", "off",
                  "superResolution", "off", "noiseReduction", "off", "mpegNoiseReduction", "off", "energySaving", "off"),
                null),
            ("Igre", "SDR: OLED svjetlina 60, kontrast 85.  HDR: svjetlina i kontrast 100, mapiranje tonova isključeno (AVPasión)",
                S("pictureMode", "game", "backlight", 60, "contrast", 85, "brightness", 50, "color", 50, "sharpness", 0,
                  "colorTemperature", -40, "gamma", "medium", "dynamicContrast", "off", "hdrDynamicToneMapping", "off",
                  "superResolution", "off", "noiseReduction", "off", "mpegNoiseReduction", "off", "energySaving", "off"),
                S("backlight", 100, "contrast", 100)),
            ("Film / HDR", "Filmmaker, OLED svjetlina 100, kontrast 100, Topla 40, mapiranje tonova isključeno, oštrina 0 (RTINGS)",
                S("pictureMode", "filmMaker", "backlight", 100, "contrast", 100, "brightness", 50, "color", 50, "sharpness", 0,
                  "colorTemperature", -40, "dynamicContrast", "off", "hdrDynamicToneMapping", "off", "energySaving", "off"),
                null),
            ("Noć (200 nita)", "OLED svjetlina 25 (≈200 nita prema RTINGS), kontrast 85, gama 2.2, Topla 40 – za tamnu sobu",
                S("pictureMode", "game", "backlight", 25, "contrast", 85, "brightness", 50, "colorTemperature", -40,
                  "gamma", "medium", "dynamicContrast", "off", "energySaving", "off"),
                null),
        };

        static readonly string[] ProfileKeys =
        {
            "pictureMode", "backlight", "contrast", "brightness", "color", "sharpness", "colorTemperature", "gamma",
            "dynamicContrast", "peakBrightness", "hdrDynamicToneMapping", "superResolution", "noiseReduction", "mpegNoiseReduction", "energySaving"
        };

        /// <summary>šalje postavke jednu po jednu – ako TV neku ne podržava, ostale se ipak primijene</summary>
        async Task ApplyPreset(string name, Dictionary<string, object> settings, Dictionary<string, object> hdrOverrides = null)
        {
            settings = new Dictionary<string, object>(settings);
            TvClient.DebugLog = MainForm.Log;
            lblPic.Text = $"Primjenjujem „{name}”…";
            lblPic.ForeColor = Theme.Muted;
            Log($"--- Profil „{name}” ---");
            var problems = new List<string>();

            // 1) način slike prvi, pa provjera je li ga TV stvarno promijenio
            if (settings.TryGetValue("pictureMode", out var mode))
            {
                // u HDR-u (npr. uključen HDR u Windowsima) TV ima zasebne HDR načine: game → hdrGame
                try
                {
                    var cur = TvClient.Str(await tv.GetSettings("picture", "pictureMode"), "pictureMode") ?? "";
                    var mapped = MapForSignal(mode.ToString(), cur);
                    if (hdrOverrides != null && (cur.StartsWith("hdr") || cur.StartsWith("dolbyHdr")))
                        foreach (var kv in hdrOverrides) settings[kv.Key] = kv.Value;
                    if (mapped != mode.ToString()) { Log($"Signal je HDR ({cur}), koristim {mapped}"); mode = mapped; }
                }
                catch { }
                try { await tv.SetSettings("picture", TvClient.Obj("pictureMode", mode)); } catch (Exception ex) { problems.Add("način slike: " + ex.Message); }
                await Task.Delay(3000);   // TV treba vremena da prebaci način
                try
                {
                    var now = TvClient.Str(await tv.GetSettings("picture", "pictureMode"), "pictureMode");
                    Log($"Način slike nakon promjene: {now} (traženo {mode})");
                    if (now != null && now != mode.ToString()) problems.Add($"TV je ostao na načinu „{now}”");
                }
                catch { }
            }

            // 2) ostale postavke jedna po jedna
            int ok = 0, total = 0;
            foreach (var kv in settings.Where(k => k.Key != "pictureMode"))
            {
                total++;
                try { await tv.SetSettings("picture", TvClient.Obj(kv.Key, kv.Value)); ok++; }
                catch (Exception ex) { problems.Add(kv.Key + ": " + ex.Message); }
            }

            // 3) provjera – TV zaobilazne naredbe izvršava s malim zakašnjenjem
            await Task.Delay(1500);
            try
            {
                var check = await tv.GetSettings("picture", settings.Keys.ToArray());
                var diff = settings.Where(kv => kv.Key != "pictureMode" && check.TryGetValue(kv.Key, out var v) && v != null && v.ToString() != kv.Value.ToString())
                                   .Select(kv => $"{kv.Key} ({check[kv.Key]} umjesto {kv.Value})").ToList();
                if (diff.Count > 0) { problems.Add("nije primijenjeno: " + string.Join(", ", diff)); Log("Razlike: " + string.Join(", ", diff)); }
            }
            catch { }

            await LoadPicture();
            lblPic.Text = problems.Count == 0 ? $"„{name}” primijenjen." : $"„{name}”: " + string.Join("; ", problems.Take(3)) + "  (detalji u dnevnik.txt)";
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

        async Task SaveMyProfile()
        {
            var s = await tv.GetSettings("picture", ProfileKeys);
            var parts = s.Where(kv => kv.Value != null && ProfileKeys.Contains(kv.Key)).Select(kv => kv.Key + ":" + kv.Value).ToList();
            if (parts.Count == 0) { lblPic.Text = "TV nije vratio postavke."; lblPic.ForeColor = Red; return; }
            cfg.MyProfile = string.Join(";", parts);
            cfg.Save();
            lblPic.Text = $"Moj profil spremljen ({parts.Count} postavki).";
            lblPic.ForeColor = Green;
        }

        async Task ApplyMyProfile()
        {
            if (string.IsNullOrEmpty(cfg.MyProfile))
            {
                lblPic.Text = "Moj profil još nije spremljen. Namjesti sliku pa klikni „Spremi kao moj profil”.";
                lblPic.ForeColor = Color.DarkOrange;
                return;
            }
            var d = new Dictionary<string, object>();
            foreach (var part in cfg.MyProfile.Split(';'))
            {
                var i = part.IndexOf(':');
                if (i <= 0) continue;
                var v = part.Substring(i + 1);
                d[part.Substring(0, i)] = int.TryParse(v, out int n) ? (object)n : v;
            }
            await ApplyPreset("Moj profil", d);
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
            var s = await tv.GetSettings("picture", Sliders.Select(x => x.key).Concat(new[] { "pictureMode", "energySaving", "colorTemperature", "gamma" }).ToArray());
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
                    list = list.Concat(new[] { (mode, mode) }).ToArray();      // nepoznat način – prikaži ga jednom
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

        // kontrole kartice (vrijednosti se spremaju tek na „Spremi”)
        CheckBox chkWakeInput, chkAuto, chkOnStart, chkOnWake, chkOffShut, chkOffRestart, chkOffSleep;
        ComboBox cmbDisp, cmbIn;
        Label lblSaved;
        static readonly string[] InputIds = { "", "HDMI_1", "HDMI_2", "HDMI_3", "HDMI_4" };

        Panel BuildCompanionTab()
        {
            var page = new Panel { Text = "Paljenje / gašenje", AutoScroll = true };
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
            chkAuto = Chk("Pokreni program s Windowsima (skriven u traci pokraj sata)");
            chkWakeInput = Chk("Uključi ekran TV-a pomicanjem miša ili tipkom (nakon „Ekran isključi”)");

            Head("Paljenje TV-a");
            chkOnStart = Chk("Kad se računalo pokrene");
            chkOnWake = Chk("Kad se računalo probudi iz spavanja");

            Head("Gašenje TV-a");
            chkOffShut = Chk("Kad se računalo gasi");
            chkOffRestart = Chk("Kad se računalo restarta");
            chkOffSleep = Chk("Kad računalo ide spavati");

            Head("Kad Windows ugasi zaslon (neaktivnost)");
            cmbDisp = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360, Margin = new Padding(3, 5, 3, 0) };
            cmbDisp.Items.AddRange(new object[] { "Ne radi ništa", "Isključi samo ekran TV-a (brzo se vraća)", "Ugasi TV" });
            cmbDisp.SelectedIndexChanged += (s, e) => MarkDirty();
            f.Controls.Add(cmbDisp);

            Head("Gasi TV samo ako je na ulazu računala");
            cmbIn = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360, Margin = new Padding(3, 5, 3, 0) };
            cmbIn.Items.AddRange(new object[] { "Bilo koji ulaz (uvijek gasi)", "HDMI 1", "HDMI 2", "HDMI 3", "HDMI 4" });
            cmbIn.SelectedIndexChanged += (s, e) => MarkDirty();
            f.Controls.Add(cmbIn);
            f.Controls.Add(new Label
            {
                Text = "Tako se TV ne ugasi ako netko gleda Netflix ili PS5 dok se računalo gasi.\n" +
                       "Za paljenje mora na TV-u biti uključeno „Uključi putem Wi-Fi-ja / LAN-a”.",
                AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Theme.Muted, Margin = new Padding(3, 4, 3, 0)
            });

            Head("Servis (radi i na zaslonu za prijavu, prije prijave korisnika)");
            var svcRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            lblSvc = new Label { AutoSize = true, Margin = new Padding(3, 10, 10, 0) };
            svcRow.Controls.Add(lblSvc);
            btnSvc = Btn("", Blue, ToggleService, 200, Icons.Settings);
            svcRow.Controls.Add(btnSvc);
            f.Controls.Add(svcRow);
            f.Controls.Add(new Label
            {
                Text = "Servis pali TV pri pokretanju računala i gasi ga pri gašenju, restartu i spavanju, " +
                       "i kad nitko nije prijavljen. Koristi iste postavke s ove kartice. Za instalaciju treba administrator.",
                AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Theme.Muted, Margin = new Padding(3, 4, 3, 0)
            });
            Shown += (s, e) => RefreshServiceUi();

            var btns = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 14, 0, 0) };
            btns.Controls.Add(Btn("Spremi", Green, () => { SaveCompanion(); return Task.CompletedTask; }, 130, Icons.Save));
            btns.Controls.Add(Btn("Odustani", Dark, () => { LoadCompanion(); return Task.CompletedTask; }, 130, Icons.Undo));
            lblSaved = new Label { AutoSize = true, Margin = new Padding(10, 12, 0, 0) };
            btns.Controls.Add(lblSaved);
            f.Controls.Add(btns);

            var holderC = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(14, 4, 14, 6), Location = new Point(0, 0) };
            holderC.Controls.Add(Card.Wrap("Paljenje i gašenje TV-a", f, Icons.Power, 660));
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
            lblSvc.Text = st == null ? "Servis nije instaliran" : "Servis: " + st;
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
                    MessageBox.Show(this, "Nije uspjelo. Detalji su u dnevnik.txt.", "Servis", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch { }   // korisnik je odbio UAC
            RefreshServiceUi();
        }

        void MarkDirty()
        {
            if (loadingCompanion || lblSaved == null) return;
            lblSaved.Text = "Promjene nisu spremljene";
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
            lblSaved.Text = ok ? "Spremljeno" : "Spremljeno, ali automatsko pokretanje nije postavljeno";
            lblSaved.ForeColor = ok ? Green : Red;
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        const string RunName = "LG Daljinski";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool DeleteFile(string path);

        const string TaskName = "LG TV daljinski";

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

        /// <summary>
        /// Pokretanje pri prijavi preko Task Schedulera: bez odgode koju Windows dodaje programima iz „Run” ključa
        /// i s normalnim prioritetom.
        /// </summary>
        /// <summary>Autostart preko standardnog Run ključa (Defender je brisao zadatak iz Task Schedulera).</summary>
        static bool SetAutoStart(bool on)
        {
            // stari zadatak iz Task Schedulera makni ako je ostao
            try
            {
                var old = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Tasks", TaskName);
                if (System.IO.File.Exists(old)) Schtasks($"/delete /tn \"{TaskName}\" /f");
            }
            catch { }
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (!on) { k.DeleteValue(RunName, false); Log("Autostart isključen"); return true; }
                    var want = $"\"{Application.ExecutablePath}\" --tray";
                    if (k.GetValue(RunName) as string != want) { k.SetValue(RunName, want); Log("Autostart postavljen: " + want); }
                }
                // ako je isključen u Upravitelju zadataka → Pokretanje, ponovno ga omogući
                using (var k = Registry.CurrentUser.CreateSubKey(ApprovedKey))
                    if (k.GetValue(RunName) is byte[] b && b.Length > 0 && b[0] != 2)
                        k.SetValue(RunName, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                return true;
            }
            catch (Exception ex) { Log("Autostart greška: " + ex.Message); return false; }
        }

        bool CompanionActive => cfg.AutoStart || cfg.OffShutdown || cfg.OffRestart || cfg.OffSleep || cfg.OnWake || cfg.DisplayOffAction > 0;

        void BuildTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Otvori", null, (s, e) => ShowWindow());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Upali TV", null, async (s, e) => await PowerOn());
            menu.Items.Add("Ugasi TV", null, async (s, e) => await Do(() => tv.Request("system/turnOff")));
            menu.Items.Add("Isključi ekran TV-a", null, async (s, e) => await Do(ScreenOffManual));
            menu.Items.Add("Uključi ekran TV-a", null, async (s, e) => await Do(() => tv.SetScreen(true)));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Izlaz", null, (s, e) => { reallyExit = true; Close(); });
            TranslateTray(menu);
            tray = new NotifyIcon { Icon = Icon ?? SystemIcons.Application, Text = "LG TV daljinski", ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (s, e) => ShowWindow();
            if (cfg.AutoStart) Task.Run(() => SetAutoStart(true));   // svaki put provjeri da postoji i da pokazuje na ovaj exe
            if (StartInTray) { Log("Pokrenut s Windowsima"); tray.ShowBalloonTip(3000, "LG TV daljinski", L("Radi u pozadini.", "Running in the background.", "Läuft im Hintergrund."), ToolTipIcon.None); }

            FormClosing += (s, e) =>
            {
                if (!reallyExit && e.CloseReason == CloseReason.UserClosing && CompanionActive)
                {
                    e.Cancel = true;
                    Hide();
                    tray.ShowBalloonTip(2000, "LG TV daljinski", L("Program radi u pozadini. Desni klik na ikonu za izlaz.", "Still running in the background. Right-click the icon to exit.", "Läuft im Hintergrund weiter. Rechtsklick auf das Symbol zum Beenden."), ToolTipIcon.Info);
                    return;
                }
                tray.Visible = false;
                if (displayNotify != IntPtr.Zero) UnregisterPowerSettingNotification(displayNotify);
                tv?.Dispose();
            };
        }

        // jezik izbornika ikone i obavijesti (hr / en / de)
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
            if (tray != null) tray.Text = L("LG TV daljinski", "LG TV Remote", "LG TV Fernbedienung");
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

        // ---------------- ekran se vraća mišem / tipkovnicom ----------------

        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize, dwTime; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO lii);
        static uint LastInput() { var l = new LASTINPUTINFO { cbSize = 8 }; GetLastInputInfo(ref l); return l.dwTime; }

        Timer wakeWatch;
        uint wakeAfter;

        async Task ScreenOffManual()
        {
            await tv.SetScreen(false);
            if (!cfg.WakeOnInput) return;
            wakeAfter = unchecked((uint)Environment.TickCount + 1500);   // klik na gumb se ne računa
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

        // ---------------- događaji napajanja ----------------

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
                if (e.Mode == PowerModes.Suspend && cfg.OffSleep && !TvService.IsInstalled()) BackgroundOff(false);   // inače to radi servis
                else if (e.Mode == PowerModes.Resume && cfg.OnWake)
                    BeginInvoke((Action)(async () => { await Task.Delay(4000); await PowerOn(); }));
            };
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_QUERYENDSESSION && (cfg.OffShutdown || cfg.OffRestart) && ((long)m.LParam & ENDSESSION_LOGOFF) == 0
                && !TvService.IsInstalled()
                && (IsRestart() ? cfg.OffRestart : cfg.OffShutdown))
            {
                try { ShutdownBlockReasonCreate(Handle, "Gasim TV…"); } catch { }
                BackgroundOff(false);
                try { ShutdownBlockReasonDestroy(Handle); } catch { }
                reallyExit = true;
            }
            else if (m.Msg == WM_POWERBROADCAST && (int)m.WParam == PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
            {
                // POWERBROADCAST_SETTING: Guid (16) + DataLength (4) + Data
                var g = (Guid)Marshal.PtrToStructure(m.LParam, typeof(Guid));
                if (g == GUID_CONSOLE_DISPLAY_STATE)
                {
                    int state = Marshal.ReadInt32(m.LParam, 20);   // 0 isključen, 1 uključen, 2 zatamnjen
                    if (displayFirst) displayFirst = false;         // prvu (trenutno stanje) preskoči
                    else OnDisplayState(state);
                }
            }
            base.WndProc(ref m);
        }

        /// <summary>Restart ili gašenje? Windows to zapiše u dnevnik događaja (ID 1074) prije nego što zatvori programe.</summary>
        internal static bool IsRestart()
        {
            string type = "";
            try
            {
                var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System",
                    System.Diagnostics.Eventing.Reader.PathType.LogName,
                    "*[System[(EventID=1074) and TimeCreated[timediff(@SystemTime) <= 180000]]]") { ReverseDirection = true };
                using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
                using (var ev = r.ReadEvent())
                    if (ev != null && ev.Properties.Count > 4) type = ev.Properties[4].Value?.ToString() ?? "";
            }
            catch { }
            var t = type.ToLowerInvariant();
            bool restart = new[] { "restart", "reboot", "ponovn", "neustart", "redémarr", "riavvi", "reinici", "uudelleen", "opnieuw" }.Any(t.Contains);
            Log($"Gašenje računala: vrsta=\"{type}\" → {(restart ? "restart" : "gašenje")}");
            return restart;
        }

        internal static void Log(string text)
        {
            try
            {
                var dir = Config.Dir;
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "dnevnik.txt"), $"{DateTime.Now:dd.MM.yyyy HH:mm:ss}  {text}\r\n");
            }
            catch { }
        }

        async void OnDisplayState(int state)
        {
            try
            {
                if (cfg.DisplayOffAction == 0) return;
                if (state == 0)
                {
                    if (cfg.DisplayOffAction == 1) await Do(async () => { if (await OnPcInput()) await tv.SetScreen(false); });
                    else await Do(async () => { if (await OnPcInput()) await tv.Request("system/turnOff"); });
                }
                else if (state == 1)
                {
                    if (cfg.DisplayOffAction == 1)
                    {
                        if (tv != null && tv.Connected) await Do(() => tv.SetScreen(true));
                        else await PowerOn();
                    }
                    else await PowerOn();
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

        /// <summary>sinkrono gašenje (gašenje/spavanje računala) – bez UI-ja, najviše ~4 s</summary>
        void BackgroundOff(bool screenOnly)
        {
            var ip = cfg.Ip; var key = cfg.Key; var pcInput = cfg.PcInput; var current = tv;
            try
            {
                Task.Run(async () =>
                {
                    var c = current;
                    if (c == null || !c.Connected)
                    {
                        c = new TvClient();
                        await c.ConnectAsync(ip, key, null);
                    }
                    if (!string.IsNullOrEmpty(pcInput))
                    {
                        var app = "";
                        try { app = await c.ForegroundApp(); } catch { }
                        if (app.Length > 0 && !app.EndsWith("." + pcInput.Replace("_", "").ToLowerInvariant(), StringComparison.OrdinalIgnoreCase)) return;
                    }
                    if (screenOnly) await c.SetScreen(false); else await c.Request("system/turnOff", null, 3000);
                }).Wait(4000);
            }
            catch { }
        }
    }
}
