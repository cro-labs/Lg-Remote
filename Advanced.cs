using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace LgRemote
{
    /// <summary>Napredne postavke slike, igara i HDMI-ja (kartica „Napredno”).</summary>
    partial class MainForm
    {
        static readonly string[] AdvPictureKeys =
        {
            "hdrDynamicToneMapping", "peakBrightness", "dynamicContrast", "superResolution", "noiseReduction",
            "mpegNoiseReduction", "smoothGradation", "truMotionMode", "colorGamut", "dynamicColor",
            "realCinema", "eyeComfortMode", "motionEyeCare"
        };

        /// <summary>HDMI ulaz na kojem je računalo (trenutni ulaz, inače onaj iz postavki, inače 1).</summary>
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

        async Task LoadAdvanced()
        {
            var port = await PcPort();
            var vals = new Dictionary<string, object>();
            try
            {
                var s = await tv.GetSettings("picture", AdvPictureKeys);
                foreach (var kv in s)
                    vals["picture." + kv.Key] = kv.Value is Dictionary<string, object> d ? d.Values.FirstOrDefault()?.ToString() : kv.Value?.ToString();
            }
            catch (Exception ex) { TvClient.DebugLog?.Invoke("Napredno (slika): " + ex.Message); }
            try
            {
                var o = await tv.GetSettings("other", "uhdDeepColorHDMI" + port);
                if (o.TryGetValue("uhdDeepColorHDMI" + port, out var v)) vals["other.uhdDeepColorHDMI{n}"] = v?.ToString();
            }
            catch (Exception ex) { TvClient.DebugLog?.Invoke("Napredno (HDMI): " + ex.Message); }
            Post(new { type = "adv", port, values = vals });
        }

        async Task SetAdvanced(string cat, string key, string value, string label)
        {
            if (cat != "picture" && cat != "other") return;
            var port = await PcPort();
            var realKey = key.Replace("{n}", port);
            object val = value;
            if (int.TryParse(value, out int n)) val = n;
            else if (value == "true" || value == "false") val = value == "true";
            await tv.SetSettings(cat, TvClient.Obj(realKey, val));
            Log("Napredno: " + cat + "." + realKey + " = " + value);
            Post(new { type = "toast", text = "Poslano na TV: " + label });
            await Task.Delay(900);          // TV zaobilazne naredbe izvršava s kašnjenjem
            await LoadAdvanced();
        }
    }
}
