using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace LgRemote
{
    /// <summary>Checks GitHub Releases for a newer version and installs it (replaces the exe and restarts).</summary>
    static class Updater
    {
        public class Release
        {
            public string Version, Notes, Page, AssetUrl, AssetName;
        }

        static WebClient Client()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var wc = new WebClient();
            wc.Headers[HttpRequestHeader.UserAgent] = "LG-TV-Remote/" + AppInfo.Version;   // GitHub requires a User-Agent
            return wc;
        }

        /// <summary>Latest published release (drafts and pre-releases are ignored by GitHub's /latest).</summary>
        public static async Task<Release> GetLatest()
        {
            using (var wc = Client())
            {
                wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                var json = await wc.DownloadStringTaskAsync("https://api.github.com/repos/" + AppInfo.Repo + "/releases/latest");
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                var r = new Release
                {
                    Version = (d.TryGetValue("tag_name", out var t) ? t as string : "")?.TrimStart('v', 'V'),
                    Notes = d.TryGetValue("body", out var b) ? b as string : null,
                    Page = d.TryGetValue("html_url", out var h) ? h as string : "https://github.com/" + AppInfo.Repo + "/releases/latest",
                };
                if (d.TryGetValue("assets", out var a) && a is ArrayList list)
                {
                    // prefer the exe zip, then any exe, then any zip
                    var assets = list.OfType<Dictionary<string, object>>()
                        .Select(x => (name: x["name"] as string ?? "", url: x["browser_download_url"] as string))
                        .Where(x => x.url != null).ToList();
                    var pick = assets.FirstOrDefault(x => x.name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && x.name.IndexOf("Remote", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (pick.url == null) pick = assets.FirstOrDefault(x => x.name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                    if (pick.url == null) pick = assets.FirstOrDefault(x => x.name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
                    r.AssetUrl = pick.url; r.AssetName = pick.name;
                }
                return r;
            }
        }

        /// <summary>What changed between this version and the new one: the CHANGELOG.md sections from the release's tag
        /// (so skipped versions are included too). Falls back to the release description.</summary>
        public static async Task<string> GetChanges(Release r)
        {
            try
            {
                using (var wc = Client())
                {
                    wc.Encoding = System.Text.Encoding.UTF8;
                    var md = await wc.DownloadStringTaskAsync($"https://raw.githubusercontent.com/{AppInfo.Repo}/v{r.Version}/CHANGELOG.md");
                    var text = ChangesSince(md, AppInfo.Version);
                    if (text.Length > 0) return text;
                }
            }
            catch (Exception ex) { MainForm.Log("Changelog: " + ex.Message); }
            return r.Notes ?? "";
        }

        /// <summary>The "## vX.YY" sections newer than <paramref name="current"/>, newest first.</summary>
        public static string ChangesSince(string changelog, string current)
        {
            var sb = new System.Text.StringBuilder();
            bool take = false;
            foreach (var raw in (changelog ?? "").Replace("\r", "").Split('\n'))
            {
                var line = raw.TrimEnd();
                if (line.StartsWith("## "))
                {
                    var v = line.Substring(3).Trim().TrimStart('v', 'V').Split(' ', '\t')[0];   // "## v1.07 – 2026-12-03" → "1.07"
                    take = IsNewer(v, current);
                }
                else if (line.StartsWith("# ")) { take = false; continue; }   // the file's title
                if (take) sb.AppendLine(line);
            }
            return sb.ToString().Trim();
        }

        /// <summary>"1.10" > "1.02" > "1.01" – compares the dot-separated numbers.</summary>
        public static bool IsNewer(string remote, string local)
        {
            int[] P(string s) => (s ?? "").Split('.', '-').Select(p => int.TryParse(new string(p.TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 0).ToArray();
            var a = P(remote); var b = P(local);
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                int x = i < a.Length ? a[i] : 0, y = i < b.Length ? b[i] : 0;
                if (x != y) return x > y;
            }
            return false;
        }

        /// <summary>Downloads the new exe, swaps it with the running one and starts it. Returns false if it couldn't.</summary>
        public static async Task Install(Release r)
        {
            if (r.AssetUrl == null) throw new Exception("the release has no exe or zip attached");
            var tmp = Path.Combine(Path.GetTempPath(), "LG TV Remote update");
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(tmp);
            var file = Path.Combine(tmp, r.AssetName);
            using (var wc = Client()) await wc.DownloadFileTaskAsync(r.AssetUrl, file);

            string newExe = file;
            if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var dir = Path.Combine(tmp, "x");
                ZipFile.ExtractToDirectory(file, dir);
                newExe = Directory.GetFiles(dir, "*.exe", SearchOption.AllDirectories).FirstOrDefault()
                         ?? throw new Exception("no exe in the zip");
            }

            // a running exe can't be overwritten, but it can be renamed
            var cur = Application.ExecutablePath;
            var old = cur + ".old";
            try { if (File.Exists(old)) File.Delete(old); } catch { old = cur + "." + DateTime.Now.Ticks + ".old"; }
            File.Move(cur, old);
            try { File.Copy(newExe, cur); }
            catch { File.Move(old, cur); throw; }   // put the old one back
            MainForm.Log("Updated to " + r.Version);
            Process.Start(new ProcessStartInfo(cur, "--updated") { UseShellExecute = false });
        }

        /// <summary>Removes the previous exe left over from an update (it's locked until that process ends).</summary>
        public static void CleanUp()
        {
            try
            {
                var cur = Application.ExecutablePath;
                foreach (var f in Directory.GetFiles(Path.GetDirectoryName(cur), Path.GetFileName(cur) + "*.old"))
                    try { File.Delete(f); } catch { }
            }
            catch { }
        }
    }

    partial class MainForm
    {
        Updater.Release pendingUpdate;

        async Task CheckUpdate(bool silent)
        {
            if (!silent) Post(new { type = "update", state = "checking" });
            try
            {
                var r = await Updater.GetLatest();
                cfg.UpdateCheck = DateTime.Now.Ticks; cfg.Save();
                if (Updater.IsNewer(r.Version, AppInfo.Version))
                {
                    r.Notes = await Updater.GetChanges(r);
                    pendingUpdate = r;
                    Post(new { type = "update", state = "available", version = r.Version, notes = r.Notes ?? "" });
                    if (silent) Log("Update available: " + r.Version);
                }
                else if (!silent) Post(new { type = "update", state = "latest" });
            }
            catch (Exception ex)
            {
                Log("Update check: " + ex.Message);
                if (!silent) Post(new { type = "update", state = "error", text = ex.Message });
            }
        }

        async Task InstallUpdate()
        {
            if (pendingUpdate == null) { await CheckUpdate(false); return; }
            Post(new { type = "update", state = "installing" });
            try
            {
                await Updater.Install(pendingUpdate);
                reallyExit = true;
                Close();
            }
            catch (Exception ex)
            {
                Log("Update failed: " + ex.Message);
                Post(new { type = "update", state = "error", text = ex.Message });
                try { Process.Start(pendingUpdate.Page); } catch { }   // download it by hand instead
            }
        }

        /// <summary>Quiet check once a day, a little after start.</summary>
        async Task AutoCheckUpdate()
        {
            if (DateTime.Now.Ticks - cfg.UpdateCheck < TimeSpan.FromDays(1).Ticks) return;
            await Task.Delay(15000);
            await CheckUpdate(true);
        }
    }
}
