using System;
using System.IO;

namespace VrcVideoErrorReducerKun
{
    public static class PathResolver
    {
        public static string ResolveDefaultYtDlpPath()
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(userProfile, "AppData", "LocalLow", "VRChat", "VRChat", "Tools", "yt-dlp.exe");
        }

        public static string ResolveFirewallProgramPath(string targetPath)
        {
            // New-NetFirewallRule's -Program matching is evaluated by the Base
            // Filtering Engine service (LocalSystem/NetworkService), which does not
            // share the logged-in user's environment. A "%USERPROFILE%\..." token
            // therefore never expands to the real per-user path there, so the rule
            // is created successfully but silently never matches the running
            // process. Always use the fully resolved literal path instead.
            return string.IsNullOrWhiteSpace(targetPath) ? targetPath : Path.GetFullPath(targetPath);
        }
    }
}
