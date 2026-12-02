using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LgRemote
{
    /// <summary>Several TVs, and following the Windows display setup (Win+P / Display settings).</summary>
    partial class MainForm
    {
        // ---------- which Windows display is which TV ----------

        /// <summary>
        /// Is this TV enabled as a display in Windows? null = unknown (display not found, e.g. TV off and unplugged,
        /// or several identical TVs without a manual link) – then the TV is treated as in use.
        /// </summary>
        internal static bool? DisplayActive(TvEntry t, List<PcDisplay.Disp> list)
        {
            if (!string.IsNullOrEmpty(t.Display))
                return list.FirstOrDefault(d => d.Path == t.Display)?.Active;
            var lg = list.Where(d => d.Name.IndexOf("LG", StringComparison.OrdinalIgnoreCase) >= 0
                                  && d.Name.IndexOf("TV", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (lg.Count == 0) return null;
            if (lg.Count == 1 || lg.All(d => d.Active == lg[0].Active)) return lg[0].Active;
            return null;
        }

        /// <summary>Should the app turn this TV on/off with the PC right now?</summary>
        bool InUse(TvEntry t, List<PcDisplay.Disp> list = null)
        {
            if (!cfg.FollowDisplays) return true;
            return DisplayActive(t, list ?? PcDisplay.ListDisplays()) != false;
        }

        IEnumerable<TvEntry> KnownTvs => cfg.Tvs.Where(t => !string.IsNullOrEmpty(t.Ip) && !string.IsNullOrEmpty(t.Key));

        // ---------- power for all TVs ----------

        /// <summary>Turns on every TV that is in use (PC start, wake, display on).</summary>
        async Task PowerOnAll()
        {
            var list = PcDisplay.ListDisplays();
            var tvs = KnownTvs.Where(t => !string.IsNullOrEmpty(t.Mac) && InUse(t, list)).ToList();
            foreach (var t in KnownTvs.Except(tvs)) Log($"{t.Label}: not in use as a display in Windows, not turning it on");
            if (tvs.Count == 0) return;
            var cur = cfg.Cur;
            SetStatus(tvs.Count > 1 ? "Turning the TVs on…" : "Turning the TV on…", Theme.Muted);
            var results = await Task.WhenAll(tvs.Select(t =>
                Task.Run(() => TvClient.EnsureOn(t.Ip, t.Key, t.Mac.Split(','), 30, x => Log(t.Label + ": " + x)))));
            int ci = tvs.IndexOf(cur);
            if (ci >= 0 && results[ci]) { await Task.Delay(1500); await Connect(false); }
            else if (ci >= 0) SetStatus("The TV didn't turn on. Enable “Turn on via Wi-Fi/LAN” on the TV.", Red);
        }

        /// <summary>Runs an action on one TV with its own connection (the selected TV reuses the app's).</summary>
        async Task OnTv(TvEntry t, Func<TvClient, Task> action, bool onlyOnPcInput)
        {
            TvClient c = null; bool own = false;
            try
            {
                var curClient = tv;
                if (t == cfg.Cur && curClient != null && curClient.Connected) c = curClient;
                else { c = new TvClient(); own = true; await c.ConnectAsync(t.Ip, t.Key, null); }
                if (onlyOnPcInput && !string.IsNullOrEmpty(t.PcInput))
                {
                    var app = "";
                    try { app = await c.ForegroundApp(); } catch { }
                    if (app.Length > 0 && !app.EndsWith("." + t.PcInput.Replace("_", "").ToLowerInvariant(), StringComparison.OrdinalIgnoreCase))
                    {
                        Log($"{t.Label}: on another input ({app}), leaving it alone");
                        return;
                    }
                }
                await action(c);
            }
            catch (Exception ex) { Log($"{t.Label}: {ex.Message}"); }
            finally { if (own) c?.Dispose(); }
        }

        /// <summary>Runs an action on every TV that is in use, in parallel.</summary>
        Task ForAllTvs(Func<TvClient, Task> action, bool onlyOnPcInput)
        {
            var list = PcDisplay.ListDisplays();
            return Task.WhenAll(KnownTvs.Where(t => InUse(t, list)).ToList().Select(t => Task.Run(() => OnTv(t, action, onlyOnPcInput))));
        }

        // ---------- following the Windows display setup ----------

        const int WM_DISPLAYCHANGE = 0x007E;
        Timer topologyTimer;

        /// <summary>Called on WM_DISPLAYCHANGE; waits until Windows has finished switching.</summary>
        void TopologyChanged()
        {
            if (topologyTimer == null)
            {
                topologyTimer = new Timer { Interval = 2500 };
                topologyTimer.Tick += async (s, e) => { topologyTimer.Stop(); await CheckTopology(true); };
            }
            topologyTimer.Stop();
            topologyTimer.Start();
        }

        /// <summary>Compares each TV's display state with the last one; with “follow displays” on, turns TVs on/off.</summary>
        async Task CheckTopology(bool act)
        {
            var list = await Task.Run(() => PcDisplay.ListDisplays());
            bool changed = false;
            foreach (var t in KnownTvs.ToList())
            {
                var st = DisplayActive(t, list);
                if (st == null || st == t.Active) continue;
                t.Active = st.Value; changed = true;
                Log($"{t.Label}: {(st.Value ? "enabled" : "disabled")} as a display in Windows");
                if (!act || !cfg.FollowDisplays) continue;
                if (st.Value)
                {
                    if (string.IsNullOrEmpty(t.Mac)) continue;
                    var ok = await Task.Run(() => TvClient.EnsureOn(t.Ip, t.Key, t.Mac.Split(','), 30, x => Log(t.Label + ": " + x)));
                    if (ok && t == cfg.Cur) { await Task.Delay(1500); await Connect(false); }
                }
                else
                {
                    var one = t;
                    await Task.Run(() => OnTv(one, async c => { await c.Request("system/turnOff", null, 3000); Log($"{one.Label}: turned off"); }, true));
                }
            }
            if (changed) { cfg.Save(); SchedulePush(); }
        }

        // ---------- selecting / adding / removing TVs ----------

        async Task SelectTv(int index)
        {
            if (index < 0 || index >= cfg.Tvs.Count || index == cfg.CurrentTv) return;
            // an unfinished “new TV” entry is dropped when leaving it
            var leaving = cfg.Cur;
            cfg.CurrentTv = index;
            var target = cfg.Cur;
            if (string.IsNullOrEmpty(leaving.Ip) && cfg.Tvs.Count > 1) { cfg.Tvs.Remove(leaving); cfg.CurrentTv = cfg.Tvs.IndexOf(target); }
            cfg.Save();
            ResetTvView();
            txtIp.Text = cfg.Ip;
            if (!string.IsNullOrEmpty(cfg.Ip)) await Connect(false);
        }

        void AddTv()
        {
            var empty = cfg.Tvs.FindIndex(t => string.IsNullOrEmpty(t.Ip));
            if (empty < 0) { cfg.Tvs.Add(new TvEntry()); empty = cfg.Tvs.Count - 1; }
            cfg.CurrentTv = empty;
            ResetTvView();
            txtIp.Text = "";
            SetStatus("Enter the new TV's IP address or click Find", Theme.Muted);
        }

        void RemoveTv()
        {
            if (cfg.Tvs.Count == 0) return;
            Log($"{cfg.Cur.Label}: removed");
            cfg.Tvs.RemoveAt(cfg.CurrentTv);
            cfg.CurrentTv = 0;
            cfg.Save();
            ResetTvView();
            txtIp.Text = cfg.Ip;
            if (!string.IsNullOrEmpty(cfg.Ip)) _ = Connect(false);
        }

        /// <summary>Forgets everything read from the previous TV.</summary>
        void ResetTvView()
        {
            try { tv?.Dispose(); } catch { }
            tv = null;
            tvModel = tvFirmware = tvWebOs = null; tvVersionRead = false;
            inputsList.Clear();
            SetStatus("Not connected", Theme.Muted);
            SchedulePush();
        }
    }
}
