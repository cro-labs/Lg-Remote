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
            MainForm.Log("Service started (v" + AppInfo.Version + ")");
            MainForm.ShutdownHandledByApp();   // drop a leftover note from the previous shutdown
            var cfg = Cfg();
            if (cfg.OnStartup) WakeLoop(cfg, 90);
            WatchDisplay();
        }

        // ---------- display off/on when the app isn't running ----------
        // The app handles “When Windows turns off the display” while it runs. When it doesn't (sign-in screen after
        // a restart, Windows signed the user in by itself, the app was closed) the service does it instead.

        delegate int HandlerEx(int control, int eventType, IntPtr eventData, IntPtr context);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr RegisterServiceCtrlHandlerEx(string name, HandlerEx handler, IntPtr context);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);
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
                if (h == IntPtr.Zero) { MainForm.Log("Service: couldn't register the control handler (error " + Marshal.GetLastWin32Error() + ")"); return; }
                if (RegisterPowerSettingNotification(h, ref GUID_CONSOLE_DISPLAY_STATE, DEVICE_NOTIFY_SERVICE_HANDLE) == IntPtr.Zero)
                    MainForm.Log("Service: couldn't register for display notifications (error " + Marshal.GetLastWin32Error() + ")");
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
                        if (displayFirst)
                        {
                            displayFirst = false;                        // the first one is just the current state
                            MainForm.Log("Service: watching the display (now " + StateName(state) + ")");
                        }
                        else if (state != 2) Task.Run(() => OnDisplayEvent(state == 1));
                    }
                }
                catch { }
                return 0;
            }
            try { return (int)baseHandler.Invoke(this, new object[] { control, eventType, eventData, context }); }
            catch { return 0; }
        }

        static string StateName(int state) => state == 0 ? "off" : state == 1 ? "on" : state == 2 ? "dimmed" : state.ToString();

        /// <summary>Console session and its user ("" on the sign-in screen).</summary>
        static (uint session, string user) ConsoleUser()
        {
            uint s = 0xFFFFFFFF;
            try
            {
                s = WTSGetActiveConsoleSessionId();
                if (s == 0xFFFFFFFF) return (s, "");
                if (!WTSQuerySessionInformation(IntPtr.Zero, s, 5 /* WTSUserName */, out var buf, out _)) return (s, "?");
                try { return (s, Marshal.PtrToStringUni(buf) ?? ""); }
                finally { WTSFreeMemory(buf); }
            }
            catch { return (s, "?"); }
        }

        /// <summary>Is the app (same exe, not this service) running in that session?</summary>
        static bool AppRunningIn(uint session)
        {
            try
            {
                using (var me = Process.GetCurrentProcess())
                    return Process.GetProcessesByName(me.ProcessName).Any(p =>
                    {
                        try { return p.Id != me.Id && (uint)p.SessionId == session; }
                        catch { return false; }
                        finally { p.Dispose(); }
                    });
            }
            catch { return false; }
        }

        async Task OnDisplayEvent(bool on)
        {
            var (session, user) = ConsoleUser();
            bool app = session != 0xFFFFFFFF && AppRunningIn(session);
            var who = user.Length == 0 ? "sign-in screen" : "user " + user;
            if (app)
            {
                MainForm.Log($"Service: display {(on ? "on" : "off")} ({who}) – the app handles it");
                return;
            }
            var cfg = Cfg();
            if (cfg.DisplayOffAction == 0)
            {
                MainForm.Log($"Service: display {(on ? "on" : "off")} ({who}, app not running) – setting is “Do nothing”");
                return;
            }
            MainForm.Log($"Service: display {(on ? "on" : "off")} ({who}, app not running)");
            await OnDisplay(cfg, on);
        }

        async Task OnDisplay(Config cfg, bool on)
        {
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
                        try
                        {
                            using (var c = new TvClient()) { await c.ConnectAsync(t.Ip, t.Key, null); await c.SetScreen(true); ok = true; }
                            MainForm.Log($"Service: {t.Label} screen on");
                        }
                        catch (Exception ex) { MainForm.Log($"Service: {t.Label}: screen on failed – " + (ex.InnerException ?? ex).Message); }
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
            if (!cfg.OffShutdown && !cfg.OffRestart) return;
            if (MainForm.ShutdownHandledByApp()) { MainForm.Log("Service: shutdown already handled by the app"); return; }
            if (MainForm.TurnOffOnShutdown(cfg, 1000)) TurnOff(cfg, 3500);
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
                // default rights + “start” for signed-in users, so the app can start it again without asking for admin
                Sc($"sdset {Name} D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWRPLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)");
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

        /// <summary>Starts the stopped service (works without admin if it was installed by v1.07 or later).</summary>
        public static bool TryStart()
        {
            try
            {
                using (var s = new ServiceController(Name))
                {
                    if (s.Status == ServiceControllerStatus.Stopped) s.Start();
                    s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
                    return s.Status == ServiceControllerStatus.Running;
                }
            }
            catch { return false; }
        }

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
