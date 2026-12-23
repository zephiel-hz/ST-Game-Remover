using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SteamPluginManager.Services.Steam
{
    public enum LibraryLaunchStrategy
    {
        ViaSteam,
        DirectWithoutSteam
    }

    /// <summary>
    /// Launch routing for Library Play actions. All routes launch through the Steam client
    /// silently (tray, via steam.exe -silent -applaunch), like steam://rungameid but without
    /// opening the client window, so saves, Steam Cloud, achievements and anti-cheat identity
    /// stay on the single Steam profile:
    /// - Online Fix present => ViaSteam (respects configured Steam Custom Launch).
    /// - Bypass present (without Online Fix) => ViaSteam; applying a Bypass writes its targeted
    ///   exe/batch into the appinfo.vdf custom launch options, so the Steam launch runs it.
    /// - Neither present => ViaSteam (Easy Anti-Cheat titles included; their bootstrapper would
    ///   relaunch through Steam anyway via SteamAPI_RestartAppIfNecessary).
    /// </summary>
    public static class GameLaunchRouter
    {
        private static readonly string[] IgnoredExePrefixes =
        {
            "unins", "vc_redist", "vcredist", "dxsetup", "ue4prereq", "ueprereq",
            "unitycrashhandler", "crashreport", "crashpad"
        };

        private static readonly string[] IgnoredSubdirNames =
        {
            "_commonredist", "directx", "vcredist", "dotnet", "installers"
        };

        public static LibraryLaunchStrategy DetermineStrategy(bool hasOnlineFix, bool hasBypass)
        {
            // Every route goes through Steam silently; see the class summary.
            return LibraryLaunchStrategy.ViaSteam;
        }

        /// <summary>
        /// Command line for steam.exe to launch a game with the client staying in the system tray:
        /// -silent suppresses the main window on start, -applaunch runs the game (respecting the
        /// game's configured launch options, like steam://rungameid does).
        /// </summary>
        public static string BuildSteamSilentLaunchArguments(int appId) => $"-silent -applaunch {appId}";

        /// <summary>
        /// Helper/redist binaries that must never be mistaken for the game's own executable when
        /// scanning an install folder for running-process detection.
        /// </summary>
        internal static bool IsIgnoredHelperBinary(string filePath, string rootPath)
        {
            string name = Path.GetFileNameWithoutExtension(filePath);
            if (IgnoredExePrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                return true;

            string? relDir = Path.GetDirectoryName(Path.GetRelativePath(rootPath, filePath));
            if (string.IsNullOrEmpty(relDir))
                return false;

            return relDir.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(seg => IgnoredSubdirNames.Contains(seg, StringComparer.OrdinalIgnoreCase));
        }
    }
}
