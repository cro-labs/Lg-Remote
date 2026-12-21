using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LgRemote
{
    /// <summary>Decides when the PC counts as idle. Only the clock and the inputs passed in, no Windows calls.
    /// The TV comes back only on real input – never because a window or video started or stopped – so it can't
    /// get into an off/on loop with video wallpapers.</summary>
    class IdleLogic
    {
        public enum Act { None, TurnOff, TurnOn }

        public const int JitterPx = 3;            // a mouse that moves this little hasn't been touched
        public const double BlockStable = 5;      // seconds a game/video must last before it counts as use
        const double Gap = 30;                    // no ticks for this long = the PC was asleep

        double last = -1, used, blockedFrom = -1;
        Point anchor, prev;
        double nudged = -1000;                    // last tiny movement
        public bool Off { get; private set; }     // the TV was turned off by the idle timer
        double ignoreUntil;

        /// <summary>Seconds since the PC was last used.</summary>
        public double IdleFor(double now) => now - used;

        /// <param name="input">Windows saw new input since the last tick</param>
        /// <param name="cursor">mouse position; null when unknown (sign-in screen)</param>
        /// <param name="blocked">a fullscreen app or a video is running right now</param>
        /// <param name="slept">true when the PC was asleep since the last tick</param>
        public Act Tick(double now, bool input, Point? cursor, bool blocked, double limit, out bool slept)
        {
            slept = last >= 0 && now - last > Gap;
            if (last < 0 || slept) { used = now; blockedFrom = -1; if (cursor != null) anchor = prev = cursor.Value; }
            last = now;

            bool real = false;
            if (input)
            {
                if (cursor == null || cursor.Value == prev) real = true;   // the mouse didn't move = key or click
                else
                {
                    if (now - nudged > 10) anchor = prev;                  // slow sensor drift doesn't add up over the night
                    real = Math.Max(Math.Abs(cursor.Value.X - anchor.X), Math.Abs(cursor.Value.Y - anchor.Y)) > JitterPx;
                    nudged = now;
                }
                if (cursor != null) { prev = cursor.Value; if (real) anchor = prev; }
            }

            if (Off)
            {
                if (!real || now < ignoreUntil) return Act.None;
                Off = false; used = now; blockedFrom = -1;
                return Act.TurnOn;
            }

            if (real) used = now;
            if (!blocked) blockedFrom = -1;
            else
            {
                if (blockedFrom < 0) blockedFrom = now;
                if (now - blockedFrom >= BlockStable) used = now;   // the countdown starts over when the game/video ends
            }
            return limit > 0 && !blocked && now - used >= limit ? Act.TurnOff : Act.None;
        }

        /// <summary>Result of TurnOff. Nothing turned off (other input, TV already off): try again after another full period.</summary>
        public void Done(double now, bool turnedOff, double settle)
        {
            Off = turnedOff;
            if (turnedOff) ignoreUntil = now + settle; else used = now;
        }

        public void Reset(double now) { Off = false; used = now; blockedFrom = -1; }
    }

    /// <summary>Own idle timer: turns off the TV screen (or the TV) when nobody uses the PC, independent of Windows' display timeout.</summary>
    partial class MainForm
    {
        [StructLayout(LayoutKind.Sequential)] struct WINRECT { public int L, T, R, B; }
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, int flags);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out WINRECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("powrprof.dll")] static extern uint CallNtPowerInformation(int level, IntPtr inBuf, int inLen, out uint outBuf, int outLen);

        readonly IdleLogic idle = new IdleLogic();
        readonly List<TvEntry> idleOffTvs = new List<TvEntry>();   // only these are turned back on
        int idleOffAction;                                         // how they were turned off
        Timer idleTimer;
        bool idleBusy;
        uint idleLastInput;
        string idleLogged = "";

        void StartIdleTimer()
        {
            idleLastInput = LastInput();
            idleTimer = new Timer { Interval = 1000 };
            idleTimer.Tick += async (s, e) =>
            {
                if (idleBusy) return;
                idleBusy = true;
                try { await IdleTick(); }
                catch (Exception ex) { Log("Idle timer: " + ex.Message); }
                finally { idleBusy = false; }
            };
            idleTimer.Start();
        }

        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();   // keeps counting during sleep
        static double IdleNow() => GetTickCount64() / 1000.0;

        async Task IdleTick()
        {
            if (cfg.IdleMinutes <= 0 && !idle.Off) { idleLastInput = LastInput(); idle.Reset(IdleNow()); return; }

            var li = LastInput();
            bool input = li != idleLastInput;
            idleLastInput = li;
            Point? cur = GetCursorPos(out var p) ? p : (Point?)null;
            var why = idle.Off ? null : IdleBlockedBy();
            double now = IdleNow(), limit = cfg.IdleMinutes * 60;
            var act = idle.Tick(now, input, cur, why != null, limit, out bool slept);

            if (slept && cfg.OffSleep && idle.Off)   // the TV was turned off with the PC; “When the PC wakes” decides what happens now
            {
                idleOffTvs.Clear(); idle.Reset(now); idleTimer.Interval = 1000;
                return;
            }

            if (act == IdleLogic.Act.TurnOn) { await IdleTurnOn(); return; }
            if (act == IdleLogic.Act.TurnOff && displayState != 0) { await IdleTurnOff(); return; }

            // note in the log once why the TV stays on although nobody touches the PC
            bool noInput = unchecked((uint)Environment.TickCount - li) >= limit * 1000;
            if (!noInput) idleLogged = "";
            else if (!idle.Off && why != null && idleLogged != why) { idleLogged = why; IdleLog($"no input for {cfg.IdleMinutes} min, but {why} – leaving the TV on"); }
        }

        static void IdleLog(string s) => Log("Idle timer: " + s);

        async Task IdleTurnOff()
        {
            int action = cfg.IdleAction;
            var notes = new List<string>();
            var list = PcDisplay.ListDisplays();
            var results = await Task.WhenAll(KnownTvs.Where(t => InUse(t, list)).ToList().Select(t => Task.Run(async () =>
            {
                string note;
                try
                {
                    var shared = t == cfg.Cur && tv != null && tv.Connected ? tv : null;
                    try { note = await IdleOffOne(t, action, shared); }
                    catch when (shared != null) { note = await IdleOffOne(t, action, null); }   // the app's connection was dead
                }
                catch (Exception ex) { note = "not reachable (" + (ex.InnerException ?? ex).Message + ")"; }
                if (note != null) lock (notes) notes.Add(t.Label + ": " + note);
                return (t, ok: note == null);
            })));
            idleOffTvs.Clear();
            idleOffTvs.AddRange(results.Where(r => r.ok).Select(r => r.t));
            idleOffAction = action;
            bool any = idleOffTvs.Count > 0;
            idle.Done(IdleNow(), any, action == 2 ? 5 : 1.5);
            idleTimer.Interval = any ? 200 : 1000;   // quick reaction to the mouse while the screen is off
            if (any)
            {
                idleLogged = "";
                IdleLog($"PC idle for {cfg.IdleMinutes} min – {string.Join(", ", idleOffTvs.Select(t => t.Label))} {(action == 2 ? "turned off" : "screen off")}");
            }
            else
            {
                var text = notes.Count == 0 ? "no TV in use" : string.Join("; ", notes);
                if (text != idleLogged) { idleLogged = text; IdleLog($"PC idle for {cfg.IdleMinutes} min, nothing turned off – {text}"); }
            }
        }

        /// <summary>null = turned off, otherwise the reason it wasn't.</summary>
        async Task<string> IdleOffOne(TvEntry t, int action, TvClient shared)
        {
            bool own = shared == null;
            var c = shared ?? new TvClient();
            try
            {
                if (own)
                {
                    var connect = c.ConnectAsync(t.Ip, t.Key, null);
                    if (await Task.WhenAny(connect, Task.Delay(6000)) != connect)
                    {
                        _ = connect.ContinueWith(x => x.Exception, TaskContinuationOptions.OnlyOnFaulted);
                        return "not reachable";
                    }
                    await connect;
                }
                string state = null;
                try { state = await c.PowerState(); } catch { }   // older TV without that service
                if (!string.IsNullOrEmpty(state) && state != "Active" && state != "Screen Saver") return "already off (" + state + ")";
                if (!string.IsNullOrEmpty(t.PcInput))
                {
                    var app = "";
                    try { app = await c.ForegroundApp(); } catch { }
                    if (app.Length > 0 && !app.EndsWith("." + t.PcInput.Replace("_", "").ToLowerInvariant(), StringComparison.OrdinalIgnoreCase))
                        return "on another input (" + app + ")";
                }
                if (action == 2) await c.Request("system/turnOff", null, 3000); else await c.SetScreen(false);
                return null;
            }
            finally { if (own) c.Dispose(); }
        }

        async Task IdleTurnOn()
        {
            idleTimer.Interval = 1000;
            var tvs = idleOffTvs.ToList();
            idleOffTvs.Clear();
            IdleLog("PC in use again – turning on " + string.Join(", ", tvs.Select(t => t.Label)));
            await Task.WhenAll(tvs.Select(t => Task.Run(async () =>
            {
                bool ok = false;
                if (idleOffAction != 2) await OnTv(t, async c => { await c.SetScreen(true); ok = true; }, false);
                // turned off completely, or gone to standby in the meantime
                if (!ok && !string.IsNullOrEmpty(t.Mac)) await TvClient.EnsureOn(t.Ip, t.Key, t.Mac.Split(','), 30, x => Log(t.Label + ": " + x));
            })));
            if (tv == null || !tv.Connected) await Connect(false);
        }

        /// <summary>Windows turned its display off and that setting now takes care of the TV.</summary>
        void IdleHandOver()
        {
            if (!idle.Off) return;
            idleOffTvs.Clear();
            idle.Reset(IdleNow());
            if (idleTimer != null) idleTimer.Interval = 1000;
        }

        // ---------- what counts as “in use” without mouse and keyboard ----------

        string IdleBlockedBy()
        {
            if (cfg.IdleSkipFullscreen) { var f = FullscreenApp(); if (f != null) return f + " is fullscreen"; }
            // ES_DISPLAY_REQUIRED: video players and browsers set it while a video plays (not when paused)
            if (cfg.IdleSkipVideo && CallNtPowerInformation(16 /* SystemExecutionState */, IntPtr.Zero, 0, out uint es, 4) == 0 && (es & 2) != 0)
                return "an app keeps the display on (video)";
            return null;
        }

        // the desktop itself – where Wallpaper Engine and Lively draw, behind the icons – and Windows' own full-size windows
        static readonly string[] NotFullscreenClasses = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
            "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "ForegroundStaging", "Windows.UI.Core.CoreWindow" };
        static readonly string[] NotFullscreenApps = { "wallpaper32", "wallpaper64", "webwallpaper32", "webwallpaper64", "wallpaperservice32", "lively", "livelywpf", "lockapp", "logonui" };

        /// <summary>Name of the app in front if it's fullscreen, otherwise null.</summary>
        internal static string FullscreenApp()
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return null;
            var root = GetAncestor(h, 2 /* GA_ROOT */);
            if (root != IntPtr.Zero) h = root;
            if (!IsWindowVisible(h) || IsIconic(h)) return null;
            var sb = new StringBuilder(128);
            GetClassName(h, sb, sb.Capacity);
            if (NotFullscreenClasses.Contains(sb.ToString())) return null;
            // a normal maximized window covers the whole monitor too when the taskbar hides itself
            if (IsZoomed(h) && (GetWindowLong(h, -16 /* GWL_STYLE */) & 0x00C00000 /* WS_CAPTION */) == 0x00C00000) return null;
            if (!GetWindowRect(h, out var r)) return null;
            var m = Screen.FromHandle(h).Bounds;
            if (r.L > m.Left || r.T > m.Top || r.R < m.Right || r.B < m.Bottom) return null;
            GetWindowThreadProcessId(h, out uint pid);
            string name = "an app";
            try { using (var pr = Process.GetProcessById((int)pid)) name = pr.ProcessName; } catch { }
            var low = name.ToLowerInvariant();
            return NotFullscreenApps.Contains(low) || low.StartsWith("lively.") ? null : name;
        }
    }
}
