using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace LgRemote
{
    /// <summary>Info about the signal the PC sends to the TV (Windows DisplayConfig + NVIDIA NVAPI).</summary>
    static class PcDisplay
    {
        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPath, out uint numMode);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPath, IntPtr paths, ref uint numMode, IntPtr modes, IntPtr topology);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(IntPtr packet);
        [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(IntPtr packet);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string dev, uint i, ref DISPLAY_DEVICE dd, uint flags);

        public class Info
        {
            public string Monitor, Gdi, Gpu, Connection, Encoding, Error;
            public int W, H, DeskW, DeskH, Bits;
            public double Hz;
            public bool? Hdr, HdrSupported, AdvColor, Vrr, VrrPossible;
            public double SdrNits;
            public bool? WinVrr;
        }

        const int PATH = 72, MODE = 64;

        public static Info Read()
        {
            var r = new Info();
            try
            {
                if (GetDisplayConfigBufferSizes(2, out uint np, out uint nm) != 0) { r.Error = "DisplayConfig"; return r; }
                IntPtr paths = Marshal.AllocHGlobal((int)(np * PATH)), modes = Marshal.AllocHGlobal((int)(nm * MODE));
                try
                {
                    if (QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) { r.Error = "QueryDisplayConfig"; return r; }
                    int best = -1, score = -1;
                    var names = new string[np];
                    for (int i = 0; i < np; i++)
                    {
                        IntPtr p = paths + i * PATH;
                        names[i] = TargetName(p, out _);
                        int s = names[i].IndexOf("LG", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 0;
                        if (names[i].IndexOf("TV", StringComparison.OrdinalIgnoreCase) >= 0) s++;
                        if (s > score) { score = s; best = i; }
                    }
                    if (best < 0) { r.Error = "no display"; return r; }
                    IntPtr bp = paths + best * PATH;
                    r.Monitor = TargetName(bp, out int tech);
                    r.Connection = Tech(tech);
                    r.Gdi = SourceName(bp);

                    // source (desktop)
                    int sIdx = Marshal.ReadInt32(bp, 12);
                    if (sIdx >= 0 && sIdx < nm && Marshal.ReadInt32(modes + sIdx * MODE) == 1)
                    { r.DeskW = Marshal.ReadInt32(modes + sIdx * MODE, 16); r.DeskH = Marshal.ReadInt32(modes + sIdx * MODE, 20); }
                    // target (actual signal)
                    int tIdx = Marshal.ReadInt32(bp, 32);
                    if (tIdx >= 0 && tIdx < nm && Marshal.ReadInt32(modes + tIdx * MODE) == 2)
                    {
                        IntPtr m = modes + tIdx * MODE;
                        uint n = (uint)Marshal.ReadInt32(m, 32), d = (uint)Marshal.ReadInt32(m, 36);
                        if (d != 0) r.Hz = (double)n / d;
                        r.W = Marshal.ReadInt32(m, 40); r.H = Marshal.ReadInt32(m, 44);
                    }
                    if (r.Hz <= 0)
                    {
                        uint n = (uint)Marshal.ReadInt32(bp, 48), d = (uint)Marshal.ReadInt32(bp, 52);
                        if (d != 0) r.Hz = (double)n / d;
                    }
                    if (r.W <= 0) { r.W = r.DeskW; r.H = r.DeskH; }
                    ColorInfo(bp, r);
                    r.SdrNits = SdrWhite(bp);
                }
                finally { Marshal.FreeHGlobal(paths); Marshal.FreeHGlobal(modes); }

                // graphics card
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
                for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++)
                {
                    if (dd.DeviceName == r.Gdi) { r.Gpu = dd.DeviceString; break; }
                    dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                }
                Nv.Vrr(r);
                r.WinVrr = WindowsVrr();
            }
            catch (Exception ex) { r.Error = ex.Message; }
            return r;
        }

        // ---------- changing Windows HDR / SDR content brightness for the TV's display ----------

        /// <summary>Runs f on the active path of the TV's display (devicePath, or the LG TV if empty).</summary>
        static bool WithTvPath(string devicePath, Func<IntPtr, bool> f)
        {
            if (GetDisplayConfigBufferSizes(2, out uint np, out uint nm) != 0) return false;
            IntPtr paths = Marshal.AllocHGlobal((int)(np * PATH)), modes = Marshal.AllocHGlobal((int)(nm * MODE));
            try
            {
                if (QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return false;
                int best = -1, score = -1;
                for (int i = 0; i < np; i++)
                {
                    IntPtr p = paths + i * PATH;
                    int sc;
                    if (!string.IsNullOrEmpty(devicePath)) sc = TargetPath(p) == devicePath ? 10 : 0;
                    else
                    {
                        var n = TargetName(p, out _);
                        sc = (n.IndexOf("LG", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 0) + (n.IndexOf("TV", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0);
                    }
                    if (sc > score) { score = sc; best = i; }
                }
                return best >= 0 && f(paths + best * PATH);
            }
            finally { Marshal.FreeHGlobal(paths); Marshal.FreeHGlobal(modes); }
        }

        /// <summary>Turns Windows HDR on/off for the TV's display (like Win+Alt+B).</summary>
        public static bool SetHdr(bool on, string devicePath = null) => WithTvPath(devicePath, p =>
        {
            foreach (var type in new[] { 16, 10 })   // SET_HDR_STATE (Windows 11 24H2+), then SET_ADVANCED_COLOR_STATE
            {
                IntPtr b = Packet(p, type, 24, true);
                try
                {
                    Marshal.WriteInt32(b, 20, on ? 1 : 0);
                    if (DisplayConfigSetDeviceInfo(b) == 0) return true;
                }
                finally { Marshal.FreeHGlobal(b); }
            }
            return false;
        });

        /// <summary>“SDR content brightness” in nits (80–480), as the Windows HDR settings slider sets it.</summary>
        public static bool SetSdrNits(int nits, string devicePath = null) => WithTvPath(devicePath, p =>
        {
            nits = Math.Max(80, Math.Min(480, nits));
            // undocumented SET_SDR_WHITE_LEVEL (0xFFFFFFEE): level in 1/1000 of 80 nits + “final value” flag
            IntPtr b = Packet(p, unchecked((int)0xFFFFFFEE), 28, true);
            try
            {
                Marshal.WriteInt32(b, 20, (int)Math.Round(nits / 80.0 * 1000));
                Marshal.WriteByte(b, 24, 1);
                return DisplayConfigSetDeviceInfo(b) == 0;
            }
            finally { Marshal.FreeHGlobal(b); }
        });

        public class Disp { public string Path, Name; public bool Active; }

        /// <summary>All connected displays (also the ones disabled in Windows), one entry per monitor.</summary>
        public static List<Disp> ListDisplays()
        {
            var res = new List<Disp>();
            try
            {
                // QDC_ALL_PATHS = 1: also paths that aren't in use
                if (GetDisplayConfigBufferSizes(1, out uint np, out uint nm) != 0) return res;
                IntPtr paths = Marshal.AllocHGlobal((int)(np * PATH)), modes = Marshal.AllocHGlobal((int)(nm * MODE));
                try
                {
                    if (QueryDisplayConfig(1, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return res;
                    for (int i = 0; i < np; i++)
                    {
                        IntPtr p = paths + i * PATH;
                        bool available = Marshal.ReadInt32(p, 60) != 0;      // targetAvailable: a monitor is plugged in
                        if (!available) continue;
                        bool active = (Marshal.ReadInt32(p, 68) & 1) != 0;   // DISPLAYCONFIG_PATH_ACTIVE
                        string name = TargetName(p, out _), devPath = TargetPath(p);
                        if (string.IsNullOrEmpty(devPath)) continue;
                        var d = res.FirstOrDefault(x => x.Path == devPath);
                        if (d == null) res.Add(new Disp { Path = devPath, Name = string.IsNullOrEmpty(name) ? "Display" : name, Active = active });
                        else d.Active |= active;
                    }
                }
                finally { Marshal.FreeHGlobal(paths); Marshal.FreeHGlobal(modes); }
            }
            catch { }
            // same names (two identical TVs) get a number
            foreach (var g in res.GroupBy(d => d.Name).Where(g => g.Count() > 1))
            {
                int n = 1;
                foreach (var d in g) d.Name += " #" + n++;
            }
            return res;
        }

        static string TargetPath(IntPtr path)
        {
            IntPtr b = Packet(path, 2, 420, true);
            try { return DisplayConfigGetDeviceInfo(b) == 0 ? Marshal.PtrToStringUni(b + 164) : null; }
            finally { Marshal.FreeHGlobal(b); }
        }

        static IntPtr Packet(IntPtr path, int type, int size, bool target)
        {
            IntPtr b = Marshal.AllocHGlobal(size);
            for (int i = 0; i < size; i++) Marshal.WriteByte(b, i, 0);
            Marshal.WriteInt32(b, 0, type);
            Marshal.WriteInt32(b, 4, size);
            int o = target ? 20 : 0;                       // LUID + source or target id
            Marshal.WriteInt64(b, 8, Marshal.ReadInt64(path, o));
            Marshal.WriteInt32(b, 16, Marshal.ReadInt32(path, o + 8));
            return b;
        }

        static string TargetName(IntPtr path, out int tech)
        {
            IntPtr b = Packet(path, 2, 420, true);
            try
            {
                tech = -1;
                if (DisplayConfigGetDeviceInfo(b) != 0) return "";
                tech = Marshal.ReadInt32(b, 24);
                return Marshal.PtrToStringUni(b + 36) ?? "";
            }
            finally { Marshal.FreeHGlobal(b); }
        }

        static string SourceName(IntPtr path)
        {
            IntPtr b = Packet(path, 1, 84, false);
            try { return DisplayConfigGetDeviceInfo(b) == 0 ? Marshal.PtrToStringUni(b + 20) : null; }
            finally { Marshal.FreeHGlobal(b); }
        }

        static void ColorInfo(IntPtr path, Info r)
        {
            // Windows 11 24H2+: GET_ADVANCED_COLOR_INFO_2 (15), otherwise the old one (9)
            IntPtr b = Packet(path, 15, 36, true);
            try
            {
                if (DisplayConfigGetDeviceInfo(b) == 0)
                {
                    uint v = (uint)Marshal.ReadInt32(b, 20);
                    r.AdvColor = (v & 2) != 0;
                    r.HdrSupported = (v & 16) != 0;
                    r.Encoding = Enc(Marshal.ReadInt32(b, 24));
                    r.Bits = Marshal.ReadInt32(b, 28);
                    r.Hdr = Marshal.ReadInt32(b, 32) == 2;
                    return;
                }
            }
            finally { Marshal.FreeHGlobal(b); }
            b = Packet(path, 9, 32, true);
            try
            {
                if (DisplayConfigGetDeviceInfo(b) == 0)
                {
                    uint v = (uint)Marshal.ReadInt32(b, 20);
                    r.HdrSupported = (v & 1) != 0;
                    r.AdvColor = (v & 2) != 0;
                    r.Hdr = (v & 2) != 0 && (v & 4) == 0;   // enabled, not just forced wide gamut
                    r.Encoding = Enc(Marshal.ReadInt32(b, 24));
                    r.Bits = Marshal.ReadInt32(b, 28);
                }
            }
            finally { Marshal.FreeHGlobal(b); }
        }

        static double SdrWhite(IntPtr path)
        {
            IntPtr b = Packet(path, 11, 24, true);
            try { return DisplayConfigGetDeviceInfo(b) == 0 ? (uint)Marshal.ReadInt32(b, 20) / 1000.0 * 80 : 0; }
            finally { Marshal.FreeHGlobal(b); }
        }

        static bool? WindowsVrr()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
                {
                    var s = k?.GetValue("DirectXUserGlobalSettings") as string;
                    if (s == null) return null;
                    if (s.Contains("VRROptimizeEnable=1")) return true;
                    if (s.Contains("VRROptimizeEnable=0")) return false;
                    return null;
                }
            }
            catch { return null; }
        }

        static string Enc(int e) => e == 0 ? "RGB" : e == 1 ? "YCbCr 4:4:4" : e == 2 ? "YCbCr 4:2:2" : e == 3 ? "YCbCr 4:2:0" : null;

        static string Tech(int t)
        {
            switch (t)
            {
                case 5: return "HDMI";
                case 10: case 11: return "DisplayPort";
                case 18: return "USB-C (DisplayPort)";
                case 4: return "DVI";
                case 15: return "Miracast";
                default: return t < 0 ? null : "other";
            }
        }

        /// <summary>NVIDIA G-Sync / VRR via nvapi64.dll (only with an NVIDIA card).</summary>
        static class Nv
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr LoadLibrary(string n);
            [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr h, string n);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr QI(uint id);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Init();
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ById([MarshalAs(UnmanagedType.LPStr)] string name, out uint id);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int VrrInfo(uint id, IntPtr info);
            static bool tried; static ById byId; static VrrInfo vrr;

            public static void Vrr(Info r)
            {
                try
                {
                    if (!tried)
                    {
                        tried = true;
                        IntPtr h = LoadLibrary(IntPtr.Size == 8 ? "nvapi64.dll" : "nvapi.dll");
                        if (h == IntPtr.Zero) return;
                        IntPtr q = GetProcAddress(h, "nvapi_QueryInterface");
                        if (q == IntPtr.Zero) return;
                        var qi = Marshal.GetDelegateForFunctionPointer<QI>(q);
                        IntPtr f;
                        if ((f = qi(0x0150e828)) == IntPtr.Zero || Marshal.GetDelegateForFunctionPointer<Init>(f)() != 0) return;
                        if ((f = qi(0xae457190)) != IntPtr.Zero) byId = Marshal.GetDelegateForFunctionPointer<ById>(f);
                        if ((f = qi(0xdf8fda57)) != IntPtr.Zero) vrr = Marshal.GetDelegateForFunctionPointer<VrrInfo>(f);
                    }
                    if (byId == null || vrr == null || r.Gdi == null) return;
                    if (byId(r.Gdi, out uint did) != 0) return;
                    IntPtr b = Marshal.AllocHGlobal(24);
                    try
                    {
                        for (int i = 0; i < 24; i++) Marshal.WriteByte(b, i, 0);
                        Marshal.WriteInt32(b, 0, 24 | (1 << 16));
                        if (vrr(did, b) != 0) return;
                        uint v = (uint)Marshal.ReadInt32(b, 4);
                        r.Vrr = (v & 1) != 0 || (v & 16) != 0;
                        r.VrrPossible = (v & 2) != 0;
                    }
                    finally { Marshal.FreeHGlobal(b); }
                }
                catch { }
            }
        }
    }

    partial class MainForm
    {
        static string OnOff(bool? b) => b == null ? null : b.Value ? "On" : "Off";
        static string T(bool? b) => b == null ? "" : b.Value ? "on" : "off";

        static string Fmt(object v)
        {
            if (v == null) return null;
            var s = v.ToString();
            switch (s)
            {
                case "on": return "On";
                case "off": return "Off";
                case "auto": return "Auto";
                case "low": return "Low";
                case "medium": return "Medium";
                case "high": return "High";
                case "HGIG": return "HGIG";
                case "standard": return "Standard";
                case "extended": return "Extended";
                case "aiSoundPlus": case "aiSound": return "AI Sound";
                case "cinema": return "Cinema";
                case "game": return "Game";
                case "movie": return "Cinema";
                case "music": return "Music";
                case "clearVoice": return "Clear Voice";
                case "sports": return "Sports";
                case "tv_speaker": return "TV speakers";
                case "external_arc": return "HDMI ARC";
                case "external_optical": return "Optical output";
                case "bt_soundbar": return "Bluetooth";
                case "headphone": return "Headphones";
                case "tv_external_speaker": return "TV + external speaker";
                case "Active": return "Powered on";
                case "Screen Off": return "Screen is off";
                case "Active Standby": return "Standby";
                default: return s;
            }
        }

        async Task PushWin()
        {
            var pc = await Task.Run(() => PcDisplay.Read());
            Post(new { type = "win", hdr = pc.Hdr == true, supported = pc.HdrSupported, sdr = pc.SdrNits });
        }

        async Task PushInfo()
        {
            // --- PC ---
            var pc = await Task.Run(() => PcDisplay.Read());
            var pcRows = new List<object[]>();
            void P(string l, string v, string tone = "") { if (!string.IsNullOrEmpty(v)) pcRows.Add(new object[] { l, v, tone }); }
            if (pc.Error != null && pc.W == 0) P("Error", pc.Error);
            P("Display", pc.Monitor);
            P("Graphics card", pc.Gpu);
            P("Connection", pc.Connection);
            if (pc.W > 0) P("Signal resolution", pc.W + " × " + pc.H);
            if (pc.DeskW > 0 && (pc.DeskW != pc.W || pc.DeskH != pc.H)) P("Desktop resolution", pc.DeskW + " × " + pc.DeskH);
            if (pc.Hz > 0) P("Refresh rate", pc.Hz.ToString(Math.Abs(pc.Hz - Math.Round(pc.Hz)) < 0.005 ? "0" : "0.00", System.Globalization.CultureInfo.InvariantCulture) + " Hz");
            P("HDR (Windows)", OnOff(pc.Hdr), T(pc.Hdr));
            if (pc.HdrSupported == false) P("HDR support", "Not available");
            if (pc.Bits > 0) P("Color depth", pc.Bits + "-bit");
            P("Color format", pc.Encoding);
            if (pc.Hdr == true && pc.SdrNits > 0) P("SDR content brightness", Math.Round(pc.SdrNits) + " nits");
            if (pc.Vrr != null) P("G-Sync / VRR (NVIDIA)", pc.Vrr == true ? "Active" : pc.VrrPossible == true ? "Possible, not active" : "Not available", T(pc.Vrr));
            else P("G-Sync / VRR (NVIDIA)", "Not an NVIDIA card or no data");
            P("VRR in Windows", OnOff(pc.WinVrr), T(pc.WinVrr));

            // --- TV ---
            var tvRows = new List<object[]>();
            void V(string l, string v, string tone = "") { if (!string.IsNullOrEmpty(v)) tvRows.Add(new object[] { l, v, tone }); }
            if (tv != null && tv.Connected)
            {
                async Task<T2> Try<T2>(Func<Task<T2>> f) where T2 : class { try { return await f(); } catch { return null; } }
                var sys = await Try(() => tv.Request("system/getSystemInfo", null, 3000));
                var power = await Try(() => tv.PowerState());
                var app = await Try(() => tv.ForegroundApp());
                // one key at a time: one key the TV refuses (e.g. TruMotion in Game mode) would fail the whole request
                var pic = new Dictionary<string, object>();
                foreach (var k in new[] { "pictureMode", "energySaving", "hdrDynamicToneMapping", "truMotionMode", "peakBrightness", "dynamicContrast", "colorGamut", "eyeComfortMode" })
                {
                    var one = await Try(() => tv.GetSettings("picture", k));
                    if (one != null && one.TryGetValue(k, out var v)) pic[k] = v;
                }
                var snd = await Try(() => tv.GetSettings("sound", "soundOutput", "soundMode"));
                var net = await Try(() => tv.GetSettings("network", "deviceName"));

                V("Model", TvClient.Str(sys, "modelName") ?? tvModel);
                V("Network name", TvClient.Str(net, "deviceName"));
                if (!tvVersionRead) await ReadTvVersion();
                V("System", tvWebOs);
                V("Firmware", tvFirmware);
                V("State", Fmt(power), power == "Active" ? "on" : power != null ? "off" : "");

                string port = null;
                if (app != null && app.StartsWith("com.webos.app.hdmi")) port = app.Substring("com.webos.app.hdmi".Length);
                var inName = port != null ? inputsList.FirstOrDefault(i => i.id == "HDMI_" + port).label : null;
                V("Current input", port != null ? "HDMI " + port + (string.IsNullOrEmpty(inName) || inName == "HDMI " + port ? "" : " (" + inName + ")") : (app ?? null));

                var mode = TvClient.Str(pic, "pictureMode");
                if (mode != null)
                {
                    string sig = mode.StartsWith("dolbyHdr") ? "Dolby Vision" : mode.StartsWith("hdr") || mode.StartsWith("technicolor") ? "HDR10 / HLG" : "SDR";
                    V("Signal (from picture mode)", sig, sig == "SDR" ? "off" : "on");
                    var lbl = PictureModes.Concat(HdrModes).Concat(DolbyModes).FirstOrDefault(x => x.id == mode).label;
                    V("Picture mode", lbl ?? mode);
                }
                // HDMI Deep Color isn't shown: on 2024/2025 models the readable key always says "off"
                V("Dynamic tone mapping", Fmt(TvClient.Str(pic, "hdrDynamicToneMapping")));
                V("Peak brightness", Fmt(TvClient.Str(pic, "peakBrightness")));
                V("Dynamic contrast", Fmt(TvClient.Str(pic, "dynamicContrast")));
                V("Color gamut", Fmt(TvClient.Str(pic, "colorGamut")));
                V("TruMotion", Fmt(TvClient.Str(pic, "truMotionMode")));
                V("Energy saving", Fmt(TvClient.Str(pic, "energySaving")));
                V("Eye comfort", Fmt(TvClient.Str(pic, "eyeComfortMode")));
                V("Sound output", Fmt(TvClient.Str(snd, "soundOutput")));
                V("Sound mode", Fmt(TvClient.Str(snd, "soundMode")));
                try { var (vol, mute) = await tv.GetVolume(); if (vol >= 0) V("Volume", vol + (mute ? " (muted)" : "")); } catch { }
            }
            Post(new { type = "info", pc = pcRows, tv = tvRows, connected = tv != null && tv.Connected });
        }
    }
}
