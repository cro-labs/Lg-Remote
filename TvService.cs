using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
