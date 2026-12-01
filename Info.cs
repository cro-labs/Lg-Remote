using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace LgRemote
{
    /// <summary>Podaci o signalu koji računalo šalje TV-u (Windows DisplayConfig + NVIDIA NVAPI).</summary>
    static class PcDisplay
    {
        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPath, out uint numMode);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPath, IntPtr paths, ref uint numMode, IntPtr modes, IntPtr topology);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(IntPtr packet);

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
                    if (best < 0) { r.Error = "nema zaslona"; return r; }
                    IntPtr bp = paths + best * PATH;
                    r.Monitor = TargetName(bp, out int tech);
                    r.Connection = Tech(tech);
                    r.Gdi = SourceName(bp);

                    // izvor (radna površina)
                    int sIdx = Marshal.ReadInt32(bp, 12);
                    if (sIdx >= 0 && sIdx < nm && Marshal.ReadInt32(modes + sIdx * MODE) == 1)
                    { r.DeskW = Marshal.ReadInt32(modes + sIdx * MODE, 16); r.DeskH = Marshal.ReadInt32(modes + sIdx * MODE, 20); }
                    // cilj (stvarni signal)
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

                // grafička kartica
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

        static IntPtr Packet(IntPtr path, int type, int size, bool target)
        {
            IntPtr b = Marshal.AllocHGlobal(size);
            for (int i = 0; i < size; i++) Marshal.WriteByte(b, i, 0);
            Marshal.WriteInt32(b, 0, type);
            Marshal.WriteInt32(b, 4, size);
            int o = target ? 20 : 0;                       // LUID + id izvora ili cilja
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
            // Windows 11 24H2+: GET_ADVANCED_COLOR_INFO_2 (15), inače stari (9)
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
                    r.Hdr = (v & 2) != 0 && (v & 4) == 0;   // uključen, a ne samo prisilni široki gamut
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
                default: return t < 0 ? null : "ostalo";
            }
        }

        /// <summary>NVIDIA G-Sync / VRR preko nvapi64.dll (samo ako je NVIDIA kartica).</summary>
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
        static string OnOff(bool? b) => b == null ? null : b.Value ? "Uključeno" : "Isključeno";
        static string T(bool? b) => b == null ? "" : b.Value ? "on" : "off";

        static string Fmt(object v)
        {
            if (v == null) return null;
            var s = v.ToString();
            switch (s)
            {
                case "on": return "Uključeno";
                case "off": return "Isključeno";
                case "auto": return "Automatski";
                case "low": return "Nisko";
                case "medium": return "Srednje";
                case "high": return "Visoko";
                case "HGIG": return "HGIG";
                case "standard": return "Standardno";
                case "extended": return "Prošireno";
                case "aiSoundPlus": case "aiSound": return "AI zvuk";
                case "cinema": return "Kino";
                case "game": return "Igre";
                case "music": return "Glazba";
                case "clearVoice": return "Jasan glas";
                case "sports": return "Sport";
                case "tv_speaker": return "Zvučnici TV-a";
                case "external_arc": return "HDMI ARC";
                case "external_optical": return "Optički izlaz";
                case "bt_soundbar": return "Bluetooth";
                case "headphone": return "Slušalice";
                case "tv_external_speaker": return "TV + vanjski zvučnik";
                case "Active": return "Upaljen";
                case "Screen Off": return "Ekran isključen";
                case "Active Standby": return "Pripravnost";
                default: return s;
            }
        }

        async Task PushInfo()
        {
            // --- računalo ---
            var pc = await Task.Run(() => PcDisplay.Read());
            var pcRows = new List<object[]>();
            void P(string l, string v, string tone = "") { if (!string.IsNullOrEmpty(v)) pcRows.Add(new object[] { l, v, tone }); }
            if (pc.Error != null && pc.W == 0) P("Greška", pc.Error);
            P("Zaslon", pc.Monitor);
            P("Grafička kartica", pc.Gpu);
            P("Veza", pc.Connection);
            if (pc.W > 0) P("Rezolucija signala", pc.W + " × " + pc.H);
            if (pc.DeskW > 0 && (pc.DeskW != pc.W || pc.DeskH != pc.H)) P("Rezolucija radne površine", pc.DeskW + " × " + pc.DeskH);
            if (pc.Hz > 0) P("Osvježavanje", pc.Hz.ToString(Math.Abs(pc.Hz - Math.Round(pc.Hz)) < 0.005 ? "0" : "0.00", System.Globalization.CultureInfo.InvariantCulture) + " Hz");
            P("HDR (Windows)", OnOff(pc.Hdr), T(pc.Hdr));
            if (pc.HdrSupported == false) P("HDR podrška", "Nije dostupna");
            if (pc.Bits > 0) P("Dubina boje", pc.Bits + "-bit");
            P("Format boje", pc.Encoding);
            if (pc.Hdr == true && pc.SdrNits > 0) P("Svjetlina SDR sadržaja", Math.Round(pc.SdrNits) + " nita");
            if (pc.Vrr != null) P("G-Sync / VRR (NVIDIA)", pc.Vrr == true ? "Aktivno" : pc.VrrPossible == true ? "Moguće, nije aktivno" : "Nije dostupno", T(pc.Vrr));
            else P("G-Sync / VRR (NVIDIA)", "Nije NVIDIA kartica ili nema podatka");
            P("VRR u Windowsima", OnOff(pc.WinVrr), T(pc.WinVrr));

            // --- TV ---
            var tvRows = new List<object[]>();
            void V(string l, string v, string tone = "") { if (!string.IsNullOrEmpty(v)) tvRows.Add(new object[] { l, v, tone }); }
            if (tv != null && tv.Connected)
            {
                async Task<T2> Try<T2>(Func<Task<T2>> f) where T2 : class { try { return await f(); } catch { return null; } }
                var sys = await Try(() => tv.Request("system/getSystemInfo", null, 3000));
                var sw = await Try(() => tv.Request("com.webos.service.update/getCurrentSWInformation", null, 3000));
                var power = await Try(() => tv.PowerState());
                var app = await Try(() => tv.ForegroundApp());
                var pic = await Try(() => tv.GetSettings("picture", "pictureMode", "energySaving", "hdrDynamicToneMapping", "truMotionMode", "peakBrightness", "dynamicContrast", "colorGamut", "eyeComfortMode"));
                var snd = await Try(() => tv.GetSettings("sound", "soundOutput", "soundMode"));
                var oth = await Try(() => tv.GetSettings("other", "uhdDeepColorHDMI1", "uhdDeepColorHDMI2", "uhdDeepColorHDMI3", "uhdDeepColorHDMI4"));
                var net = await Try(() => tv.GetSettings("network", "deviceName"));

                V("Model", TvClient.Str(sys, "modelName"));
                V("Ime na mreži", TvClient.Str(net, "deviceName"));
                var webos = TvClient.Str(sw, "product_name");
                var ver = TvClient.Str(sw, "major_ver") != null ? TvClient.Str(sw, "major_ver") + "." + TvClient.Str(sw, "minor_ver") : null;
                V("Sustav", webos);
                V("Firmware", ver);
                V("Stanje", Fmt(power), power == "Active" ? "on" : power != null ? "off" : "");

                string port = null;
                if (app != null && app.StartsWith("com.webos.app.hdmi")) port = app.Substring("com.webos.app.hdmi".Length);
                var inName = port != null ? inputsList.FirstOrDefault(i => i.id == "HDMI_" + port).label : null;
                V("Trenutni ulaz", port != null ? "HDMI " + port + (string.IsNullOrEmpty(inName) || inName == "HDMI " + port ? "" : " (" + inName + ")") : (app ?? null));

                var mode = TvClient.Str(pic, "pictureMode");
                if (mode != null)
                {
                    string sig = mode.StartsWith("dolbyHdr") ? "Dolby Vision" : mode.StartsWith("hdr") || mode.StartsWith("technicolor") ? "HDR10 / HLG" : "SDR";
                    V("Signal (prema načinu slike)", sig, sig == "SDR" ? "off" : "on");
                    var lbl = PictureModes.Concat(HdrModes).Concat(DolbyModes).FirstOrDefault(x => x.id == mode).label;
                    V("Način slike", lbl ?? mode);
                }
                if (port != null) { var dc = TvClient.Str(oth, "uhdDeepColorHDMI" + port); V("HDMI Deep Color (ovaj ulaz)", dc == "4k" || dc == "8k" ? "Uključeno (" + dc.ToUpper() + ")" : Fmt(dc), dc == null ? "" : dc == "off" ? "off" : "on"); }
                V("Dinamičko mapiranje tonova", Fmt(TvClient.Str(pic, "hdrDynamicToneMapping")));
                V("Vršna svjetlina", Fmt(TvClient.Str(pic, "peakBrightness")));
                V("Dinamički kontrast", Fmt(TvClient.Str(pic, "dynamicContrast")));
                V("Gamut boja", Fmt(TvClient.Str(pic, "colorGamut")));
                V("TruMotion", Fmt(TvClient.Str(pic, "truMotionMode")));
                V("Ušteda energije", Fmt(TvClient.Str(pic, "energySaving")));
                V("Zaštita očiju", Fmt(TvClient.Str(pic, "eyeComfortMode")));
                V("Izlaz zvuka", Fmt(TvClient.Str(snd, "soundOutput")));
                V("Način zvuka", Fmt(TvClient.Str(snd, "soundMode")));
                try { var (vol, mute) = await tv.GetVolume(); if (vol >= 0) V("Glasnoća", vol + (mute ? " (utišano)" : "")); } catch { }
            }
            Post(new { type = "info", pc = pcRows, tv = tvRows, connected = tv != null && tv.Connected });
        }
    }
}
