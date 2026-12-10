using System.Reflection;

[assembly: AssemblyTitle("LG TV Remote")]
[assembly: AssemblyProduct("LG TV Remote")]
[assembly: AssemblyDescription("Network remote and companion app for LG webOS TVs")]
[assembly: AssemblyCopyright("Made in Croatia")]
[assembly: AssemblyVersion("1.0.10.0")]
[assembly: AssemblyFileVersion("1.0.10.0")]
[assembly: AssemblyInformationalVersion(LgRemote.AppInfo.Version)]

namespace LgRemote
{
    static class AppInfo
    {
        /// <summary>Version shown in the app (change it here for every release).</summary>
        public const string Version = "1.10";

        /// <summary>GitHub repository used for update checks (owner/name).</summary>
        public const string Repo = "cro-labs/Lg-Remote";
    }
}
