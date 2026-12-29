namespace SteamPluginManager.Services.Steam
{
    public enum SteamAppState
    {
        NotInstalled,
        Downloading,
        Paused,
        Validating,
        Installed
    }

    public readonly record struct SteamInstallStatus(
        SteamAppState State,
        string? InstallPath,
        bool IsRegistryUpdating,
        bool IsRunning = false);

    /// <summary>
    /// Pure Playnite-style state resolution combining Steam registry flags and appmanifest StateFlags.
    /// </summary>
    public static class SteamInstallStateResolver
    {
        public const int StateInstalled = 4;
        public const int StateUpdateRunning = 256;
        public const int StateUpdatePaused = 512;
        public const int StateUpdateStarted = 1024;
        public const int StateStaging = 65536;
        public const int StateValidating = 131072;
        public const int StateActiveMask = 256 | 1024 | 65536 | 524288 | 1048576 | 2097152 | 4194304;

        public static SteamAppState Resolve(
            bool regInstalled,
            bool regUpdating,
            int acfStateFlags,
            bool hasInstallFolder,
            bool hasDownloadingFolder)
        {
            if ((acfStateFlags & StateValidating) != 0)
                return SteamAppState.Validating;

            bool acfPaused = (acfStateFlags & StateUpdatePaused) != 0;
            bool acfUpdating = (acfStateFlags & StateActiveMask) != 0;
            bool isAlreadyInstalled = ((acfStateFlags & StateInstalled) != 0 || regInstalled) && hasInstallFolder;

            if (regUpdating || (acfUpdating && !acfPaused) || (hasDownloadingFolder && !acfPaused && !isAlreadyInstalled))
                return SteamAppState.Downloading;

            if (acfPaused && (acfStateFlags & StateInstalled) == 0)
                return SteamAppState.Paused;

            if (((acfStateFlags & StateInstalled) != 0 && hasInstallFolder)
                || (regInstalled && hasInstallFolder))
            {
                return SteamAppState.Installed;
            }

            return SteamAppState.NotInstalled;
        }

        /// <summary>
        /// Playnite-style Steam running resolution using per-app HKCU Running flag or global RunningAppID.
        /// </summary>
        public static bool IsAppRunningFromFlags(bool regRunning, int globalRunningAppId, int appId, int? parentAppId = null)
        {
            if (regRunning)
                return true;

            if (appId > 0 && globalRunningAppId == appId)
                return true;

            return parentAppId is int pid && pid > 0 && globalRunningAppId == pid;
        }
    }
}
