using System;

namespace SteamPluginManager.Services.Security
{
    /// <summary>
    /// Stores the administrator passphrase in memory for the active Dev Console session only.
    /// Never persists secrets to disk or configuration files.
    /// </summary>
    public static class AdminSessionService
    {
        private static readonly object LockObj = new();
        private static string _adminSecret = string.Empty;

        public static bool HasAdminSecret
        {
            get
            {
                lock (LockObj)
                {
                    return !string.IsNullOrWhiteSpace(_adminSecret);
                }
            }
        }

        public static string GetAdminSecret()
        {
            lock (LockObj)
            {
                return _adminSecret;
            }
        }

        public static void SetAdminSecret(string? secret)
        {
            lock (LockObj)
            {
                _adminSecret = secret?.Trim() ?? string.Empty;
            }
        }

        public static void Clear()
        {
            lock (LockObj)
            {
                _adminSecret = string.Empty;
            }
        }
    }
}
