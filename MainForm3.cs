using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace LgRemote
{
    /// <summary>Bridge between the HTML UI (WebView2) and the app logic.</summary>
    partial class MainForm
    {
        static readonly JavaScriptSerializer Js = new JavaScriptSerializer();
        object webUi;                 // WebUi (object on purpose: WebView2 types are loaded only when needed)
        bool webMode;
        List<(string id, string label)> inputsList = new List<(string, string)>();
        bool infoBusy, updateChecked;

        void StartWebUi()
        {
            if (Environment.GetCommandLineArgs().Contains("--klasicno")) return;   // classic UI on request
            Load += async (s, e) =>
            {
                try
                {
                    var ui = await CreateWeb();
                    webUi = ui;
                    webMode = true;
                    foreach (Control c in Controls) if (c != ui) c.Visible = false;
                    sized = false;
                    if (!StartInTray && WindowState != FormWindowState.Minimized) ApplySize();
                    // status messages from the classic UI are forwarded to the web UI
                    lblStatus.TextChanged += (o, a) => PostStatus();
                    lblStatus.ForeColorChanged += (o, a) => PostStatus();
                    lblPic.TextChanged += (o, a) => Post(new { type = "pic", text = lblPic.Text, color = Hex(lblPic.ForeColor) });
                    lblSaved.TextChanged += (o, a) => Post(new { type = "saved", text = lblSaved.Text, color = Hex(lblSaved.ForeColor) });
                    lblVol.TextChanged += (o, a) => SchedulePush();
                }
                catch (Exception ex)
                {
                    Log("HTML UI not available (" + (ex.InnerException ?? ex).Message + "), using the classic UI");
                }
            };
        }

        // separate so WebView2 types aren't touched until needed
        async Task<Control> CreateWeb()
        {
            var ui = await WebUi.CreateAsync(this, Theme.Back, OnWebMessage);
            webObj = ui;
            return ui.Control;
        }
        WebUi webObj;

        void Post(object o)
        {
            if (!webMode) return;
            var json = Js.Serialize(o);
            if (InvokeRequired) BeginInvoke((Action)(() => webObj?.Post(json))); else webObj?.Post(json);
        }

        static string Hex(Color c) => c.IsEmpty ? "" : $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        void PostStatus() => Post(new { type = "status", text = lblStatus.Text, color = Hex(lblStatus.ForeColor), connected = tv != null && tv.Connected });

        bool pushPending;
        object ActiveProfileForUi()
        {
            if (tv == null || !tv.Connected) return null;
            var (key, modified) = ActiveProfile();
            return key == null ? null : new { key, modified };
        }

        void SchedulePush()
        {
            if (!webMode || pushPending) return;
            pushPending = true;
            BeginInvoke((Action)(async () => { await Task.Delay(120); pushPending = false; PushState(); }));
        }

        void PushTheme() => Post(new { type = "theme", dark = Theme.IsDark, accent = Hex(Theme.Accent) });

        void PushState()
        {
            if (!webMode) return;
            int ct = tempBar != null ? tempBar.Value - 50 : 0;
            var picValues = new Dictionary<string, object>();
            foreach (var kv in sliderCtl) picValues[kv.Key] = int.TryParse(kv.Value.val.Text, out int n) ? (object)n : null;
            Post(new
            {
                type = "state",
                lang = cfg.Lang,
                version = AppInfo.Version,
                tvModel = tv != null && tv.Connected ? tvModel : null,
                tvFirmware = tv != null && tv.Connected ? tvFirmware : null,
                theme = new { dark = Theme.IsDark, accent = Hex(Theme.Accent) },
                ip = txtIp.Text,
                status = new { text = lblStatus.Text, color = Hex(lblStatus.ForeColor), connected = tv != null && tv.Connected },
                volume = lblVol.Text == "–" ? -1 : trkVol.Value,
                muted,
                inputs = inputsList.Select(i => new { i.id, i.label }).ToArray(),
                apps = apps.Select(a => new { a.id, a.title }).ToArray(),
                presets = Presets.Select(p => new { p.name, p.hint }).ToArray(),
                userProfiles = cfg.Profiles.Select(p => new { name = p.name, count = p.data.Split(';').Length }).ToList(),
                activeProfile = ActiveProfileForUi(),
                pic = new
                {
                    modes = currentModes.Select(m => new { m.id, m.label }).ToArray(),
                    mode = cmbMode.SelectedIndex >= 0 && cmbMode.SelectedIndex < currentModes.Length ? currentModes[cmbMode.SelectedIndex].id : null,
                    values = picValues,
                    temp = tempVal != null && tempVal.Text != "–" ? (int?)ct : null,
                    gamma = cmbGamma.SelectedIndex >= 0 ? GammaModes[cmbGamma.SelectedIndex].id : null,
                    energy = cmbEnergy.SelectedIndex >= 0 ? EnergyModes[cmbEnergy.SelectedIndex].id : null,
                    gammas = GammaModes.Select(g => new { g.id, g.label }).ToArray(),
                    energies = EnergyModes.Select(g => new { g.id, g.label }).ToArray()
                },
                comp = new
                {
                    autoStart = cfg.AutoStart, wakeOnInput = cfg.WakeOnInput, onStartup = cfg.OnStartup, onWake = cfg.OnWake,
                    offShutdown = cfg.OffShutdown, offRestart = cfg.OffRestart, offSleep = cfg.OffSleep,
                    displayOff = cfg.DisplayOffAction.ToString(), pcInput = cfg.PcInput, followDisplays = cfg.FollowDisplays,
                    idleMinutes = cfg.IdleMinutes.ToString(), idleAction = cfg.IdleAction.ToString(),
                    idleSkipFullscreen = cfg.IdleSkipFullscreen, idleSkipVideo = cfg.IdleSkipVideo
                },
                tvs = cfg.Tvs.Select(t => new { name = t.Label, ip = t.Ip, display = t.Display }).ToList(),
                currentTv = cfg.CurrentTv,
                displays = PcDisplay.ListDisplays().Select(d => new { path = d.Path, name = d.Name, active = d.Active }).ToList(),
                service = TvService.Status()
            });
        }

        // ---------- commands from the HTML ----------

        async void OnWebMessage(string json)
        {
            Dictionary<string, object> m;
            try { m = Js.DeserializeObject(json) as Dictionary<string, object>; } catch { return; }
            if (m == null) return;
            string S(string k) => m.TryGetValue(k, out var v) && v != null ? v.ToString() : null;
            int I(string k) => int.TryParse(S(k), out int n) ? n : 0;

            try
            {
                switch (S("cmd"))
                {
                    case "ready": PushTheme(); PushState(); if (!updateChecked) { updateChecked = true; _ = AutoCheckUpdate(); } return;
                    case "checkUpdate": await CheckUpdate(false); return;
                    case "installUpdate": await InstallUpdate(); return;
                    case "toTray":
                        Hide();
                        tray?.ShowBalloonTip(2000, "LG TV Remote", L("Program radi u pozadini. Dvoklik na ikonu ga otvara.", "Still running in the background. Double-click the icon to open.", "Läuft im Hintergrund weiter. Doppelklick auf das Symbol öffnet es."), ToolTipIcon.Info);
                        return;
                    case "exit": reallyExit = true; Close(); return;
                    case "lang":
                        cfg.Lang = S("lang") ?? "hr";
                        cfg.Save();
                        if (tray?.ContextMenuStrip != null) TranslateTray(tray.ContextMenuStrip);
                        return;
                    case "size":
                        {
                            var h = I("h");
                            if (h > 200 && h != webContentHeight)
                            {
                                webContentHeight = h;
                                if (WindowState == FormWindowState.Normal && !(StartInTray && !Visible)) { sized = false; ApplySize(); }
                            }
                            return;
                        }
                    case "grow":
                        {
                            var by = I("by");
                            if (by <= 0 || WindowState != FormWindowState.Normal) return;
                            float sc = UiScale();
                            var wa = Screen.FromControl(this).WorkingArea;
                            int newH = Math.Min(Height + (int)Math.Ceiling(by * sc), wa.Height);
                            if (newH > Height)
                            {
                                webContentHeight += by;
                                Height = newH;
                                if (Bottom > wa.Bottom) Top = Math.Max(wa.Top, wa.Bottom - Height);
                            }
                            return;
                        }
                    case "connect": txtIp.Text = S("ip") ?? ""; await Connect(true); break;
                    case "discover": await DiscoverWeb(); break;
                    case "powerOn": await PowerOn(); break;
                    case "powerOff": await Do(() => tv.Request("system/turnOff")); break;
                    case "screenOff": await Do(ScreenOffManual); break;
                    case "screenOn": await Do(() => tv.SetScreen(true)); break;
                    case "volUp": await Do(async () => { await tv.Request("audio/volumeUp"); await RefreshVolume(); }); break;
                    case "volDown": await Do(async () => { await tv.Request("audio/volumeDown"); await RefreshVolume(); }); break;
                    case "setVol": { var v = I("value"); await Do(async () => { await tv.Request("audio/setVolume", TvClient.Obj("volume", v)); await RefreshVolume(); }); break; }
                    case "mute": await Do(async () => { await tv.Request("audio/setMute", TvClient.Obj("mute", !muted)); await RefreshVolume(); }); break;
                    case "input": { var id = S("id"); await Do(() => tv.Request("tv/switchInput", TvClient.Obj("inputId", id))); break; }
                    case "button": { var n = S("name"); await Do(() => tv.Button(n)); return; }
                    case "launch": { var id = S("id"); await Do(() => tv.Request("system.launcher/launch", TvClient.Obj("id", id))); break; }
                    case "toast":
                        {
                            var t = S("text");
                            await Do(() => tv.Request("system.notifications/createToast", TvClient.Obj("message", t)));
                            Post(new { type = "toast", text = "Message sent to the TV." });
                            break;
                        }
                    case "loadPic": if (tv != null && tv.Connected) await Do(LoadPicture); break;
                    case "advLoad": if (tv != null && tv.Connected) await Do(async () => { await LoadPicture(); await LoadAdvanced(); }); break;   // picture too: the bar shows the mode
                    case "advSet": { var c = S("cat"); var k = S("key"); var v = S("value"); var l = S("label"); await Do(() => SetAdvanced(c, k, v, l)); break; }
                    case "info":
                        if (infoBusy || !Visible || WindowState == FormWindowState.Minimized) return;   // in the tray / minimized: do nothing
                        infoBusy = true;
                        try { await PushInfo(); } finally { infoBusy = false; }
                        return;
                    case "picSet":
                        {
                            var key = S("key");
                            object val = m["value"] is int iv ? (object)iv : S("value");
                            await Do(async () =>
                            {
                                await tv.SetSettings("picture", TvClient.Obj(key, val));
                                await Task.Delay(900);           // the TV applies workaround commands with a delay
                                await LoadPicture();
                            });
                            break;
                        }
                    case "picMode": await ChangeMode(S("id")); break;
                    case "preset":
                        {
                            var p = Presets[Math.Max(0, Math.Min(Presets.Length - 1, I("index")))];
                            RememberProfile("p:" + p.name);
                            await Do(() => ApplyPreset(p.name, p.settings, p.hdr));
                            break;
                        }
                    case "userProfile": { int i = Convert.ToInt32(m["index"]); await Do(() => ApplyProfile(i)); break; }
                    case "saveProfile": { var n = S("name"); await Do(() => SaveProfile(n)); break; }
                    case "deleteProfile": DeleteProfile(Convert.ToInt32(m["index"])); break;
                    case "exportProfiles": ExportProfiles(); break;
                    case "importProfiles": ImportProfiles(); break;
                    case "saveComp":
                        {
                            if (m["cfg"] is Dictionary<string, object> c)
                            {
                                bool B(string k) => c.TryGetValue(k, out var v) && v is bool b && b;
                                string T(string k) => c.TryGetValue(k, out var v) ? v?.ToString() ?? "" : "";
                                chkAuto.Checked = B("autoStart"); chkWakeInput.Checked = B("wakeOnInput");
                                chkOnStart.Checked = B("onStartup"); chkOnWake.Checked = B("onWake");
                                chkOffShut.Checked = B("offShutdown"); chkOffRestart.Checked = B("offRestart"); chkOffSleep.Checked = B("offSleep");
                                cmbDisp.SelectedIndex = int.TryParse(T("displayOff"), out int d) ? Math.Max(0, Math.Min(2, d)) : 0;
                                cmbIn.SelectedIndex = Math.Max(0, Array.IndexOf(InputIds, T("pcInput")));
                                cfg.FollowDisplays = B("followDisplays");
                                cfg.IdleMinutes = int.TryParse(T("idleMinutes"), out int im) ? Math.Max(0, im) : 0;
                                cfg.IdleAction = T("idleAction") == "2" ? 2 : 1;
                                cfg.IdleSkipFullscreen = B("idleSkipFullscreen"); cfg.IdleSkipVideo = B("idleSkipVideo");
                                if (c.TryGetValue("tvDisplays", out var td) && td is System.Collections.ArrayList al)
                                    for (int i = 0; i < al.Count && i < cfg.Tvs.Count; i++) cfg.Tvs[i].Display = al[i]?.ToString() ?? "";
                                SaveCompanion();
                            }
                            break;
                        }
                    case "toggleService": await ToggleService(); break;
                    case "winLoad": await PushWin(); return;
                    case "winHdr":
                        {
                            bool on = m["on"] is bool b && b;
                            bool ok = await Task.Run(() => PcDisplay.SetHdr(on, cfg.Cur.Display));
                            Log("Windows HDR " + (on ? "on" : "off") + (ok ? "" : " – failed"));
                            await Task.Delay(1500);   // Windows switches modes, the screen flickers
                            await PushWin();
                            return;
                        }
                    case "winSdr":
                        {
                            int nits = Convert.ToInt32(m["nits"]);
                            bool ok = await Task.Run(() => PcDisplay.SetSdrNits(nits, cfg.Cur.Display));
                            if (!ok) Log("SDR content brightness " + nits + " – failed");
                            await Task.Delay(300);
                            await PushWin();
                            return;
                        }
                    case "selectTv": await SelectTv(Convert.ToInt32(m["index"])); break;
                    case "addTv": AddTv(); break;
                    case "removeTv": RemoveTv(); break;
                }
            }
            catch (Exception ex) { SetStatus("Error: " + ex.Message, Red); }
            PushState();
        }

        async Task ChangeMode(string id)
        {
            var label = currentModes.FirstOrDefault(x => x.id == id).label ?? id;
            lblPic.Text = $"Switching to “{label}”…"; lblPic.ForeColor = Theme.Muted;
            await Do(async () =>
            {
                await tv.SetSettings("picture", TvClient.Obj("pictureMode", id));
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

        async Task DiscoverWeb()
        {
            SetStatus("Searching for LG TV on the network…", Theme.Muted);
            var list = await TvClient.Discover();
            if (list.Count == 0)
            {
                SetStatus("TV not found. Enter the IP manually (TV: Settings → General → Network).", Red);
                return;
            }
            if (list.Count == 1) { txtIp.Text = list[0].ip; await Connect(true); return; }
            SetStatus($"Found: {list.Count}", Theme.Muted);
            Post(new { type = "choose", list = list.Select(x => new { x.ip, x.name }).ToArray() });
        }
    }
}
