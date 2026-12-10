using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace LgRemote
{
    /// <summary>Advanced picture, gaming and HDMI settings (the “Advanced” tab).</summary>
    partial class MainForm
    {
        static readonly string[] AdvPictureKeys =
        {
            "hdrDynamicToneMapping", "peakBrightness", "dynamicContrast", "superResolution", "noiseReduction",
            "mpegNoiseReduction", "smoothGradation", "truMotionMode", "colorGamut", "dynamicColor",
            "realCinema", "eyeComfortMode", "motionEyeCare"
        };

        /// <summary>HDMI input the PC is on (current input, otherwise the one from settings, otherwise 1).</summary>
        async Task<string> PcPort()
        {
            try
            {
                var app = await tv.ForegroundApp();
                if (app.StartsWith("com.webos.app.hdmi")) return app.Substring("com.webos.app.hdmi".Length);
            }
            catch { }
            var p = cfg.PcInput ?? "";
            return p.StartsWith("HDMI_") ? p.Substring(5) : "1";
        }

        string lastAdvFailed;

        async Task LoadAdvanced()
        {
            var port = await PcPort();
            var vals = new Dictionary<string, object>();
            // one key at a time: if the TV refuses one key, the whole request fails
            var failed = new List<string>();
            foreach (var key in AdvPictureKeys)
            {
                try
                {
                    var s = await tv.GetSettings("picture", key);
                    if (s.TryGetValue(key, out var v))
                        vals["picture." + key] = v is Dictionary<string, object> d ? d.Values.FirstOrDefault()?.ToString() : v?.ToString();
                    else failed.Add(key);
                }
                catch (Exception ex) { failed.Add(key + " (" + ex.Message + ")"); }
            }
            // HDMI settings the TV does let apps read (per input)
            foreach (var id in new[] { "444BypassHDMI{n}", "simplinkEnable", "qmsVrr", "enableDolbyVisionPC" })
            {
                try
                {
                    var key = id.Replace("{n}", port);
                    var s = await tv.GetSettings("other", key);
                    if (s.TryGetValue(key, out var v)) vals["other." + id] = v?.ToString();
                }
                catch { }
            }
            // extra settings the TV lets apps read (category:key[.sub])
            foreach (var id in new[] { "picture:blackLevel.unknown", "network:wolwowlOnOff" })
            {
                var c = id.Substring(0, id.IndexOf(':')); var key = id.Substring(id.IndexOf(':') + 1);
                string sub = null;
                if (key.Contains(".")) { sub = key.Substring(key.IndexOf('.') + 1); key = key.Substring(0, key.IndexOf('.')); }
                try
                {
                    var s = await tv.GetSettings(c, key);
                    if (s.TryGetValue(key, out var v))
                    {
                        if (v is Dictionary<string, object> d)
                        {
                            var mine = sub != null && d.TryGetValue(sub, out var sv) ? sv : d.TryGetValue("hdmi" + port, out var pv) ? pv : d.Values.FirstOrDefault();
                            vals["other." + id] = mine?.ToString().ToLowerInvariant();
                        }
                        else vals["other." + id] = v?.ToString().ToLowerInvariant();
                    }
                }
                catch { }
            }
            var msg = string.Join(", ", failed);
            if (failed.Count > 0 && msg != lastAdvFailed) Log("Advanced: TV didn't return " + msg);   // log each change only once
            lastAdvFailed = msg;
            // options the TV won't report: show the last value this app sent
            var remembered = new List<string>();
            foreach (var kv in LastSent())
                if (!vals.ContainsKey(kv.Key)) { vals[kv.Key] = kv.Value; remembered.Add(kv.Key); }
            Post(new { type = "adv", port, values = vals, remembered });
        }

        Dictionary<string, string> LastSent()
        {
            var d = new Dictionary<string, string>();
            foreach (var part in (cfg.AdvLast ?? "").Split(';'))
            {
                int i = part.LastIndexOf(':');
                if (i > 0) d[part.Substring(0, i)] = part.Substring(i + 1);
            }
            return d;
        }

        void RememberSent(string id, string value)
        {
            var d = LastSent();
            d[id] = value;
            cfg.AdvLast = string.Join(";", d.Select(kv => kv.Key + ":" + kv.Value));
            cfg.Save();
        }

        async Task SetAdvanced(string cat, string key, string value, string label)
        {
            if (cat != "picture" && cat != "other") return;
            var port = await PcPort();
            object val = value;
            if (int.TryParse(value, out int n)) val = n;
            else if (value == "true" || value == "false") val = value == "true";
            // "a|b" = send several keys one after another (the TV ignores keys it doesn't use)
            if (key == "eim:icon")
            {
                // input icon (PC, Game console…) – on newer TVs this is what PC mode is
                var iconLabel = value == "pc" ? "PC" : value == "gameconsole" ? "Game Console" : value;
                try
                {
                    await tv.Luna("com.webos.service.eim/setDeviceInfo", TvClient.Obj("id", "HDMI_" + port, "icon", value + ".png", "label", iconLabel));
                    Log("Advanced: input icon HDMI_" + port + " = " + value);
                }
                catch (Exception ex) { Log("Advanced: input icon failed: " + ex.Message); }
                RememberSent("other." + key, value);
                Post(new { type = "toast", text = "Sent to the TV: " + iconLabel });
                // the TV resets 4:4:4 etc. to the icon's defaults – read the real state again once it has settled
                await Task.Delay(2000);
                await LoadAdvanced();
                return;
            }
            foreach (var k in key.Split('|'))
            {
                var realKey = k.Replace("{n}", port);
                // "picture:key" = send this key in another category than the row's
                var kcat = cat;
                int colon = realKey.IndexOf(':');
                if (colon > 0) { kcat = realKey.Substring(0, colon); realKey = realKey.Substring(colon + 1); }
                // "a.b" = a setting that is an object per input, e.g. hdmiPcMode.hdmi1 → { "hdmiPcMode": { "hdmi1": true } }
                Dictionary<string, object> payload;
                var dot = realKey.IndexOf('.');
                if (dot > 0)
                {
                    object inner = value == "on" ? true : value == "off" ? false : val;
                    payload = TvClient.Obj(realKey.Substring(0, dot), new Dictionary<string, object> { [realKey.Substring(dot + 1)] = inner });
                }
                else payload = TvClient.Obj(realKey, val);
                try { await tv.SetSettings(kcat, payload); Log("Advanced: " + kcat + "." + realKey + " = " + value); }
                catch (Exception ex) { Log("Advanced: " + kcat + "." + realKey + " failed: " + ex.Message); }
            }
            if (cat == "other") RememberSent(cat + "." + key, value);
            Post(new { type = "toast", text = "Sent to the TV: " + label });
            await Task.Delay(900);          // the TV applies workaround commands with a delay
            await LoadAdvanced();
            if (cat == "other")
            {
                // game options (ALLM etc.) make the TV switch picture processing for a moment – read again once it has settled
                await Task.Delay(3000);
                await LoadAdvanced();
            }
        }
    }
}
