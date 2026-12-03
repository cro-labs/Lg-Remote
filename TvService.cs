using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;

namespace LgRemote
{
    /// <summary>Windows service: turns the TV on/off even when nobody is signed in (sign-in screen).</summary>
    class TvService : ServiceBase
    {
        public const string Name = "LGTVRemote";
        const string OldName = "LGDaljinski";   // name used by older versions
        readonly string cfgPath;
        CancellationTokenSource startup;

        TvService(string cfgPath)
        {
            this.cfgPath = cfgPath;
            ServiceName = Name;
            CanShutdown = true;
            CanHandlePowerEvent = true;
            CanStop = true;
            AutoLog = false;
        }

        public static void RunService(string cfgPath)
        {
            if (!string.IsNullOrEmpty(cfgPath))
            {
                Config.FilePath = cfgPath;
                Config.Dir = Path.GetDirectoryName(cfgPath);
            }
            Run(new TvService(cfgPath));
        }

        Config Cfg() => Config.Load();   // fresh every time, so changes made in the app apply

        protected override void OnStart(string[] args)
        {
            MainForm.Log("Service started");
            var cfg = Cfg();
            if (cfg.OnStartup) WakeLoop(cfg, 90);
            WatchDisplay();
        }

        // ---------- display off/on on the sign-in screen ----------
        // The app handles “When Windows turns off the display” while someone is signed in. On the sign-in screen
        // (e.g. after a restart) only the service runs, so it listens for the console display state itself.

        delegate int HandlerEx(int control, int eventType, IntPtr eventData, IntPtr context);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr RegisterServiceCtrlHandlerEx(string name, HandlerEx handler, IntPtr context);
        [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);
        [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)] static extern bool WTSQuerySessionInformation(IntPtr server, uint session, int infoClass, out IntPtr buffer, out int bytes);
        [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr p);
        static Guid GUID_CONSOLE_DISPLAY_STATE = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
        const int SERVICE_CONTROL_POWEREVENT = 0x0D, PBT_POWERSETTINGCHANGE = 0x8013, DEVICE_NOTIFY_SERVICE_HANDLE = 1;
        HandlerEx handler;          // kept so it isn't garbage-collected
        MethodInfo baseHandler;     // ServiceBase's own handler – everything else goes there
        bool displayFirst = true;

        void WatchDisplay()
        {
            try
            {
                baseHandler = typeof(ServiceBase).GetMethod("ServiceCommandCallbackEx", BindingFlags.NonPublic | BindingFlags.Instance);
                if (baseHandler == null) { MainForm.Log("Service: display watch not available"); return; }
                handler = OnControl;
                var h = RegisterServiceCtrlHandlerEx(ServiceName, handler, IntPtr.Zero);
                if (h == IntPtr.Zero || RegisterPowerSettingNotification(h, ref GUID_CONSOLE_DISPLAY_STATE, DEVICE_NOTIFY_SERVICE_HANDLE) == IntPtr.Zero)
                    MainForm.Log("Service: couldn't register for display notifications");
            }
            catch (Exception ex) { MainForm.Log("Service: display watch – " + ex.Message); }
        }

        int OnControl(int control, int eventType, IntPtr eventData, IntPtr context)
        {
            if (control == SERVICE_CONTROL_POWEREVENT && eventType == PBT_POWERSETTINGCHANGE && eventData != IntPtr.Zero)
            {
                try
                {
                    var g = (Guid)Marshal.PtrToStructure(eventData, typeof(Guid));
                    if (g == GUID_CONSOLE_DISPLAY_STATE)
                    {
                        int state = Marshal.ReadInt32(eventData, 20);   // 0 off, 1 on, 2 dimmed
                        if (displayFirst) displayFirst = false;          // the first one is just the current state
                        else if (state != 2 && NobodySignedIn()) Task.Run(() => OnDisplay(state == 1));
                    }
                }
                catch { }
                return 0;
            }
            try { return (int)baseHandler.Invoke(this, new object[] { control, eventType, eventData, context }); }
            catch { return 0; }
        }

        /// <summary>True on the sign-in screen (no user on the console session) – then the app isn't running.</summary>
        static bool NobodySignedIn()
        {
            try
            {
                uint s = WTSGetActiveConsoleSessionId();
                if (s == 0xFFFFFFFF) return true;
                if (!WTSQuerySessionInformation(IntPtr.Zero, s, 5 /* WTSUserName */, out var buf, out _)) return false;
                try { return string.IsNullOrEmpty(Marshal.PtrToStringUni(buf)); }
                finally { WTSFreeMemory(buf); }
            }
            catch { return false; }
        }

        async Task OnDisplay(bool on)
        {
            var cfg = Cfg();
            if (cfg.DisplayOffAction == 0) return;
            MainForm.Log("Service: display " + (on ? "on" : "off") + " on the sign-in screen");
            if (!on)
            {
                if (cfg.DisplayOffAction == 2) { TurnOff(cfg, 6000); return; }
                await Task.WhenAll(ServiceTvs(cfg).Select(t => Task.Run(async () =>
                {
                    try
                    {
                        using (var c = new TvClient())
                        {
                            await c.ConnectAsync(t.Ip, t.Key, null);
                            if (!OnPcInput(c, t, await SafeApp(c))) return;
                            await c.SetScreen(false);
                            MainForm.Log($"Service: {t.Label} screen off");
                        }
                    }
                    catch (Exception ex) { MainForm.Log($"Service: {t.Label}: " + (ex.InnerException ?? ex).Message); }
                })));
            }
            else
            {
                foreach (var t in ServiceTvs(cfg))
                {
                    bool ok = false;
                    if (cfg.DisplayOffAction == 1)
                        try { using (var c = new TvClient()) { await c.ConnectAsync(t.Ip, t.Key, null); await c.SetScreen(true); ok = true; } } catch { }
                    if (!ok && !string.IsNullOrEmpty(t.Mac))
                        await TvClient.EnsureOn(t.Ip, t.Key, t.Mac.Split(','), 30, x => MainForm.Log($"Service: {t.Label}: {x}"));
                }
            }
        }

        static async Task<string> SafeApp(TvClient c) { try { return await c.ForegroundApp(); } catch { return ""; } }

        static bool OnPcInput(TvClient c, TvEntry t, string app)
        {
            if (string.IsNullOrEmpty(t.PcInput) || app.Length == 0) return true;
            if (app.EndsWith("." + t.PcInput.Replace("_", "").ToLowerInvariant(), StringComparison.OrdinalIgnoreCase)) return true;
            MainForm.Log($"Service: {t.Label} is on another input ({app}), leaving it alone");
            return false;
        }

        protected override void OnStop() => startup?.Cancel();

        protected override void OnShutdown()
        {
            var cfg = Cfg();
            bool restart = MainForm.IsRestart();
            if (restart ? cfg.OffRestart : cfg.OffShutdown) TurnOff(cfg, 4000);
        }

        protected override bool OnPowerEvent(PowerBroadcastStatus s)
        {
            var cfg = Cfg();
            if (s == PowerBroadcastStatus.Suspend && cfg.OffSleep)
            {
                MainForm.Log("Service: PC going to sleep");
                TurnOff(cfg, 4000);
            }
            else if ((s == PowerBroadcastStatus.ResumeAutomatic || s == PowerBroadcastStatus.ResumeSuspend) && cfg.OnWake)
            {
                MainForm.Log("Service: PC woke up");
                WakeLoop(cfg, 60);
            }
            return true;
        }

        /// <summary>TVs the service handles: all paired ones; with “follow displays” only those last enabled as a display in Windows.</summary>
        static List<TvEntry> ServiceTvs(Config cfg) =>
            cfg.Tvs.Where(t => !string.IsNullOrEmpty(t.Ip) && !string.IsNullOrEmpty(t.Key) && (!cfg.FollowDisplays || t.Active)).ToList();

        /// <summary>sends Wake-on-LAN until the TVs respond (the network comes up slowly at boot)</summary>
        void WakeLoop(Config cfg, int seconds)
        {
            startup?.Cancel();
            startup = new CancellationTokenSource();
            var ct = startup.Token;
            foreach (var t in ServiceTvs(cfg))
            {
                if (string.IsNullOrEmpty(t.Mac)) { MainForm.Log($"Service: {t.Label}: MAC address unknown"); continue; }
                var tvEntry = t;
                Task.Run(async () =>
                {
                    await TvClient.EnsureOn(tvEntry.Ip, tvEntry.Key, tvEntry.Mac.Split(','), seconds, x => MainForm.Log($"Service: {tvEntry.Label}: {x}"), ct);
                });
            }
        }

        static async Task<bool> PortOpen(string ip)
        {
            foreach (var port in new[] { 3001, 3000 })
                try
                {
                    using (var c = new System.Net.Sockets.TcpClient())
                    {
                        var t = c.ConnectAsync(ip, port);
                        if (await Task.WhenAny(t, Task.Delay(800)) == t && c.Connected) return true;
                    }
                }
                catch { }
            return false;
        }

        static void TurnOff(Config cfg, int timeoutMs)
        {
            var tvs = ServiceTvs(cfg);
            if (tvs.Count == 0) return;
            try
            {
                var ok = Task.WhenAll(tvs.Select(t => Task.Run(async () =>
                {
                    try
                    {
                        using (var c = new TvClient())
                        {
                            await c.ConnectAsync(t.Ip, t.Key, null);
                            if (!string.IsNullOrEmpty(t.PcInput))
                            {
                                var app = "";
                                try { app = await c.ForegroundApp(); } catch { }
                                if (app.Length > 0 && !app.EndsWith("." + t.PcInput.Replace("_", "").ToLowerInvariant(), StringComparison.OrdinalIgnoreCase))
                                {
                                    MainForm.Log($"Service: {t.Label} is on another input ({app}), not turning it off");
                                    return;
                                }
                            }
                            await c.Request("system/turnOff", null, 3000);
                            MainForm.Log($"Service: {t.Label} turned off");
                        }
                    }
                    catch (Exception ex) { MainForm.Log($"Service: {t.Label}: turn-off failed – " + (ex.InnerException ?? ex).Message); }
                }))).Wait(timeoutMs);
                if (!ok) MainForm.Log("Service: TV turn-off didn't finish in time");
            }
            catch (Exception ex) { MainForm.Log("Service: turn-off failed – " + (ex.InnerException ?? ex).Message); }
        }

        // ---------- installation ----------

        static int Sc(string args)
        {
            var p = Process.Start(new ProcessStartInfo("sc.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            var o = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) MainForm.Log($"sc {args} → {p.ExitCode}: {o.Trim()}");
            return p.ExitCode;
        }

        public static bool Install(string cfgPath)
        {
            var exe = System.Windows.Forms.Application.ExecutablePath;
            if (IsInstalled()) Uninstall();
            var bin = $"\\\"{exe}\\\" --service \\\"{cfgPath}\\\"";
            bool ok = Sc($"create {Name} binPath= \"{bin}\" start= auto DisplayName= \"LG TV Remote\"") == 0;
            if (ok)
            {
                Sc($"description {Name} \"Turns the LG TV on and off together with the PC (also on the sign-in screen).\"");
                Sc($"failure {Name} reset= 86400 actions= restart/60000");
                Sc($"start {Name}");
                MainForm.Log("Service installed");
            }
            return ok;
        }

        public static bool Uninstall()
        {
            bool ok = true;
            foreach (var n in new[] { Name, OldName })
            {
                if (Find(n) == null) continue;
                Sc($"stop {n}");
                Thread.Sleep(1500);
                ok &= Sc($"delete {n}") == 0;
            }
            if (ok) MainForm.Log("Service removed");
            return ok;
        }

        static ServiceController Find(string n)
        {
            try { return ServiceController.GetServices().FirstOrDefault(x => x.ServiceName == n); }
            catch { return null; }
        }

        public static bool IsInstalled() => Status() != null;

        public static string Status()
        {
            try
            {
                var s = Find(Name) ?? Find(OldName);
                if (s == null) return null;
                switch (s.Status)
                {
                    case ServiceControllerStatus.Running: return "running";
                    case ServiceControllerStatus.Stopped: return "stopped";
                    default: return s.Status.ToString();
                }
            }
            catch { return null; }
        }
    }
}
