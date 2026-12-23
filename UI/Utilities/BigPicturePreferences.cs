using Microsoft.Win32;
using System;

namespace SteamPluginManager
{
    public static class BigPicturePreferences
    {
        private const string RegistryKeyPath = @"Software\SteamPluginManager";
        private const string LastModeBigPictureValueName = "LastModeBigPicture";

        private static bool? _cachedLastModeBigPicture = null;

        public static bool IsLastModeBigPicture()
        {
            if (_cachedLastModeBigPicture.HasValue)
                return _cachedLastModeBigPicture.Value;

            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RegistryKeyPath);
                if (key?.GetValue(LastModeBigPictureValueName) is int value)
                {
                    _cachedLastModeBigPicture = value == 1;
                    return _cachedLastModeBigPicture.Value;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[BigPicturePreferences] Failed to load preference: {ex.Message}");
            }

            _cachedLastModeBigPicture = false;
            return false;
        }

        public static void SaveLastModeBigPicture(bool isBigPicture)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RegistryKeyPath);
                key?.SetValue(LastModeBigPictureValueName, isBigPicture ? 1 : 0);
                _cachedLastModeBigPicture = isBigPicture;
                Logger.Log($"[BigPicturePreferences] Saved LastModeBigPicture preference: {isBigPicture}");
            }
            catch (Exception ex)
            {
                Logger.Log($"[BigPicturePreferences] Failed to save preference: {ex.Message}");
            }
        }
    }
}
