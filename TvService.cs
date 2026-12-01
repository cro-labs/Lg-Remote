using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;

namespace LgRemote
{
    /// <summary>Windows servis: pali/gasi TV i kad nitko nije prijavljen (zaslon za prijavu).</summary>
    class TvService : ServiceBase
    {
        public const string Name = "LGDaljinski";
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

        Config Cfg() => Config.Load();   // svaki put svježe, da vrijede promjene iz programa

        protected override void OnStart(string[] args)
        {
            MainForm.Log("Servis pokrenut");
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
                MainForm.Log("Servis: računalo ide spavati");
                TurnOff(cfg, 4000);
            }
            else if ((s == PowerBroadcastStatus.ResumeAutomatic || s == PowerBroadcastStatus.ResumeSuspend) && cfg.OnWake)
            {
                MainForm.Log("Servis: računalo se probudilo");
                WakeLoop(cfg, 60);
            }
            return true;
        }

        /// <summary>šalje Wake-on-LAN dok se TV ne javi (mreža se pri pokretanju diže sporo)</summary>
        void WakeLoop(Config cfg, int seconds)
        {
            if (string.IsNullOrEmpty(cfg.Mac)) { MainForm.Log("Servis: MAC adresa TV-a nije poznata"); return; }
            startup?.Cancel();
            startup = new CancellationTokenSource();
            var ct = startup.Token;
            Task.Run(async () =>
            {
                await TvClient.EnsureOn(cfg.Ip, cfg.Key, cfg.Mac.Split(','), seconds, t => MainForm.Log("Servis: " + t), ct);
            });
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
            if (string.IsNullOrEmpty(cfg.Ip) || string.IsNullOrEmpty(cfg.Key)) return;
            try
            {
                var ok = Task.Run(async () =>
                {
                    using (var c = new TvClient())
                    {
                        await c.ConnectAsync(cfg.Ip, cfg.Key, null);
                        if (!string.IsNullOrEmpty(cfg.PcInput))
                        {
                            var app = "";
                            try { app = await c.ForegroundApp(); } catch { }
                            if (app.Length > 0 && !app.EndsWith("." + cfg.PcInput.Replace("_", "").ToLowerInvariant(), StringComparison.OrdinalIgnoreCase))
                            {
                                MainForm.Log($"Servis: TV je na drugom ulazu ({app}), ne gasim");
                                return;
                            }
                        }
                        await c.Request("system/turnOff", null, 3000);
                        MainForm.Log("Servis: TV ugašen");
                    }
                }).Wait(timeoutMs);
                if (!ok) MainForm.Log("Servis: gašenje TV-a nije stiglo na vrijeme");
            }
            catch (Exception ex) { MainForm.Log("Servis: gašenje nije uspjelo – " + (ex.InnerException ?? ex).Message); }
        }

        // ---------- instalacija ----------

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
            bool ok = Sc($"create {Name} binPath= \"{bin}\" start= auto DisplayName= \"LG TV daljinski\"") == 0;
            if (ok)
            {
                Sc($"description {Name} \"Pali i gasi LG TV zajedno s računalom (i na zaslonu za prijavu).\"");
                Sc($"failure {Name} reset= 86400 actions= restart/60000");
                Sc($"start {Name}");
                MainForm.Log("Servis instaliran");
            }
            return ok;
        }

        public static bool Uninstall()
        {
            Sc($"stop {Name}");
            Thread.Sleep(1500);
            bool ok = Sc($"delete {Name}") == 0;
            if (ok) MainForm.Log("Servis uklonjen");
            return ok;
        }

        public static bool IsInstalled() => Status() != null;

        public static string Status()
        {
            try
            {
                var s = ServiceController.GetServices().FirstOrDefault(x => x.ServiceName == Name);
                if (s == null) return null;
                switch (s.Status)
                {
                    case ServiceControllerStatus.Running: return "radi";
                    case ServiceControllerStatus.Stopped: return "zaustavljen";
                    default: return s.Status.ToString();
                }
            }
            catch { return null; }
        }
    }
}
