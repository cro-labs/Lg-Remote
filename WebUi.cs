using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LgRemote
{
    /// <summary>
    /// HTML/CSS UI in WebView2. All WebView2 types live only here, so the app still runs (with the classic UI)
    /// on a PC without the WebView2 runtime.
    /// </summary>
    /// <summary>loads the WebView2 libraries embedded in the exe (without referencing any WebView2 type itself)</summary>
    static class EmbeddedAssemblies
    {
        public static void Install()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                var name = new AssemblyName(e.Name).Name;
                if (!name.StartsWith("Microsoft.Web.WebView2")) return null;
                using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream(name + ".dll"))
                {
                    if (st == null) return null;
                    var ms = new MemoryStream();
                    st.CopyTo(ms);
                    return Assembly.Load(ms.ToArray());
                }
            };
        }
    }

    class WebUi
    {
        public Control Control => web;
        WebView2 web;

        static string ExtractLoader()
        {
            string arch = !Environment.Is64BitProcess ? "x86"
                : string.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE"), "ARM64", StringComparison.OrdinalIgnoreCase) ? "arm64" : "x64";
            var ver = Assembly.GetExecutingAssembly().GetName().Version + "-" + File.GetLastWriteTimeUtc(Application.ExecutablePath).Ticks;
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LG TV Remote", "bin", arch);
            var path = Path.Combine(dir, "WebView2Loader.dll");
            var stamp = Path.Combine(dir, "version.txt");
            if (!File.Exists(path) || !File.Exists(stamp) || File.ReadAllText(stamp) != ver)
            {
                Directory.CreateDirectory(dir);
                using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("WebView2Loader." + arch + ".dll"))
                using (var f = File.Create(path))
                    st.CopyTo(f);
                File.WriteAllText(stamp, ver);
            }
            return dir;
        }

        public static string ReadResource(string name)
        {
            using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (var r = new StreamReader(st))
                return r.ReadToEnd();
        }

        // ---------- creation ----------

        public static async Task<WebUi> CreateAsync(Control host, Color back, Action<string> onMessage)
        {
            var ui = new WebUi();
            CoreWebView2Environment.SetLoaderDllFolderPath(ExtractLoader());
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LG TV Remote", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, data);

            ui.web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = back };
            host.Controls.Add(ui.web);
            ui.web.BringToFront();
            await ui.web.EnsureCoreWebView2Async(env);

            var s = ui.web.CoreWebView2.Settings;
            s.AreDevToolsEnabled = false;
            s.AreDefaultContextMenusEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsSwipeNavigationEnabled = false;
            ui.web.CoreWebView2.WebMessageReceived += (o, e) => onMessage(e.WebMessageAsJson);
            ui.web.CoreWebView2.NewWindowRequested += (o, e) => e.Handled = true;
            ui.web.NavigateToString(ReadResource("index.html"));
            return ui;
        }

        public void Post(string json)
        {
            try { web?.CoreWebView2?.PostWebMessageAsJson(json); } catch { }
        }

        public void SetBackground(Color c)
        {
            try { web.DefaultBackgroundColor = c; } catch { }
        }
    }
}
