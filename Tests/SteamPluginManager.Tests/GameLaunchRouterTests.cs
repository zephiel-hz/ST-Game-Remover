using System;
using System.IO;
using SteamPluginManager.Models;
using SteamPluginManager.Services.Steam;

namespace SteamPluginManager.Services.Steam
{
    internal static class Logger
    {
        public static void Log(string message) { }
    }
}

namespace SteamPluginManager.Tests
{
public class GameLaunchRouterTests
{
    [Theory]
    [InlineData(true, false, LibraryLaunchStrategy.ViaSteam)]
    [InlineData(true, true, LibraryLaunchStrategy.ViaSteam)]
    [InlineData(false, true, LibraryLaunchStrategy.ViaSteam)]
    [InlineData(false, false, LibraryLaunchStrategy.ViaSteam)]
    public void DetermineStrategy_MatchesLibraryLaunchRules(bool hasOnlineFix, bool hasBypass, LibraryLaunchStrategy expected)
    {
        Assert.Equal(expected, GameLaunchRouter.DetermineStrategy(hasOnlineFix, hasBypass));
    }

    [Theory]
    [InlineData("OnlineFix.ini")]
    [InlineData("OnlineFix64.ini")]
    [InlineData("OnlineFix.dll")]
    [InlineData("OnlineFix64.dll")]
    [InlineData("SteamFix.ini")]
    [InlineData("SteamFix64.ini")]
    [InlineData("SteamFix.dll")]
    [InlineData("SteamFix64.dll")]
    public void HasOnlineFixInstalled_AndScanKnownSignatures_DetectOnlineFixAndSteamFixFiles(string markerFile)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "RouterOnlineFix_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            string markerPath = Path.Combine(tempDir, markerFile);
            File.WriteAllText(markerPath, "stub");

            Assert.True(OnlineFixTrackerService.HasOnlineFixInstalled(9999991, tempDir));

            var (files, _) = OnlineFixTrackerService.ScanKnownOnlineFixSignatures(tempDir);
            Assert.Contains(markerPath, files, StringComparer.OrdinalIgnoreCase);

            if (markerFile.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
            {
                string proxyPath = Path.Combine(tempDir, "winmm.dll");
                File.WriteAllText(proxyPath, "proxy");
                var (filesWithProxy, _) = OnlineFixTrackerService.ScanKnownOnlineFixSignatures(tempDir);
                Assert.Contains(proxyPath, filesWithProxy, StringComparer.OrdinalIgnoreCase);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Theory]
    [InlineData(@"b1\Binaries\Win64\voices38.dll")]
    [InlineData("anadius.cfg")]
    [InlineData("coldclient.ini")]
    [InlineData("1911.dll")]
    [InlineData(@"Engine\Binaries\Win64\steam_settings\configs.app.ini")]
    public void HasBypassInstalled_DetectsLegacyBypassWithoutManifestRecord(string relativeMarkerPath)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "RouterBypassLegacy_" + Guid.NewGuid().ToString("N"));
        try
        {
            string fullPath = Path.Combine(tempDir, relativeMarkerPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, "stub");

            var statusUpdates = new System.Collections.Generic.List<string>();
            Assert.False(OnlineFixTrackerService.HasOnlineFixInstalled(9999992, tempDir, s => statusUpdates.Add(s)));
            Assert.True(OnlineFixTrackerService.HasBypassInstalled(9999992, tempDir, s => statusUpdates.Add(s)));
            Assert.NotEmpty(statusUpdates);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void HasBypassInstalled_DetectsSteamSettingsDirectoryAndEmulatorSteamApi_AndExcludesOnlineFixDll()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "RouterBypassDll_" + Guid.NewGuid().ToString("N"));
        try
        {
            // Empty steam_settings directory
            string settingsDir = Path.Combine(tempDir, "Engine", "steam_settings");
            Directory.CreateDirectory(settingsDir);
            Assert.True(OnlineFixTrackerService.HasBypassInstalled(9999993, tempDir));

            Directory.Delete(settingsDir, true);

            // Clean Valve-like steam_api64.dll must NOT trigger bypass or onlinefix
            string apiDll = Path.Combine(tempDir, "steam_api64.dll");
            File.WriteAllText(apiDll, "Valve Corporation Steam Client API");
            Assert.False(OnlineFixTrackerService.HasBypassInstalled(9999993, tempDir));
            Assert.False(OnlineFixTrackerService.HasOnlineFixInstalled(9999993, tempDir));

            // gbe_fork / Goldberg steam_api64.dll must trigger bypass
            File.WriteAllText(apiDll, "gbe_fork steam_settings emulator");
            Assert.True(OnlineFixTrackerService.HasBypassInstalled(9999993, tempDir));
            Assert.False(OnlineFixTrackerService.HasOnlineFixInstalled(9999993, tempDir));

            // OnlineFix-marked steam_api64.dll must trigger OnlineFix, not Bypass
            File.WriteAllText(apiDll, "online-fix.me gbe_fork wrapper");
            Assert.True(OnlineFixTrackerService.HasOnlineFixInstalled(9999993, tempDir));
            Assert.False(OnlineFixTrackerService.IsBypassSteamEmulatorDll(apiDll));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void BuildSteamSilentLaunchArguments_KeepsClientInTrayAndLaunchesApp()
    {
        Assert.Equal("-silent -applaunch 740130", GameLaunchRouter.BuildSteamSilentLaunchArguments(740130));
    }

    [Fact]
    public void TryBackupOriginalFile_AndRestoreOriginalBackups_PreserveOriginalAndSkipOnlineFixMarkers()
    {
        const int testAppId = 9999994;
        string tempDir = Path.Combine(Path.GetTempPath(), "OnlineFixBackup_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            string dllPath = Path.Combine(tempDir, "steam_api64.dll");
            File.WriteAllText(dllPath, "ORIGINAL VALVE DLL");

            Assert.True(OnlineFixTrackerService.TryBackupOriginalFile(testAppId, tempDir, "steam_api64.dll"));

            // Overwrite with Online-Fix copy and re-run backup: original backup must remain untouched
            File.WriteAllText(dllPath, "online-fix.me wrapper");
            Assert.True(OnlineFixTrackerService.TryBackupOriginalFile(testAppId, tempDir, "steam_api64.dll"));

            // A file that already contains Online-Fix markers with no prior backup must not be backed up
            string unbackedFixPath = Path.Combine(tempDir, "steam_api.dll");
            File.WriteAllText(unbackedFixPath, "online-fix.me wrapper");
            Assert.False(OnlineFixTrackerService.TryBackupOriginalFile(testAppId, tempDir, "steam_api.dll"));

            // Known Online-Fix filenames (even without ASCII markers inside) must never be backed up or restored
            string iniPath = Path.Combine(tempDir, "OnlineFix.ini");
            File.WriteAllText(iniPath, "[Main]\nRealAppId=480");
            Assert.False(OnlineFixTrackerService.TryBackupOriginalFile(testAppId, tempDir, "OnlineFix.ini"));
            string poisonedBackupIni = Path.Combine(OnlineFixTrackerService.GetBackupDirectory(testAppId), "OnlineFix.ini");
            Directory.CreateDirectory(Path.GetDirectoryName(poisonedBackupIni)!);
            File.WriteAllText(poisonedBackupIni, "[Main]\nRealAppId=480");
            File.Delete(iniPath);

            // Path traversal must be rejected
            Assert.False(OnlineFixTrackerService.TryBackupOriginalFile(testAppId, tempDir, @"..\evil.dll"));

            // Simulate Online-Fix restore deleting the DLL, then restoring original backup
            File.Delete(dllPath);
            var (restored, failed, restoredPaths) = OnlineFixTrackerService.RestoreOriginalBackups(testAppId, tempDir);
            Assert.Equal(1, restored);
            Assert.Equal(0, failed);
            Assert.Contains(Path.GetFullPath(dllPath), restoredPaths, StringComparer.OrdinalIgnoreCase);
            Assert.Equal("ORIGINAL VALVE DLL", File.ReadAllText(dllPath));
            Assert.False(File.Exists(iniPath));
            Assert.False(File.Exists(Path.Combine(OnlineFixTrackerService.GetBackupDirectory(testAppId), "steam_api.dll")));

            OnlineFixTrackerService.DeleteBackupFiles(testAppId);
            Assert.Empty(OnlineFixTrackerService.GetBackedUpRelativePaths(testAppId));
        }
        finally
        {
            OnlineFixTrackerService.DeleteBackupFiles(testAppId);
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void TryBackupOriginalBypassFile_AndRestoreOriginalBypassBackups_AreIsolatedAndOverwriteHiddenManifest()
    {
        const int testAppId = 9999995;
        string tempDir = Path.Combine(Path.GetTempPath(), "BypassBackup_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            string exePath = Path.Combine(tempDir, "Game.exe");
            File.WriteAllText(exePath, "ORIGINAL GAME EXE");
            string markerPath = Path.Combine(tempDir, "voices38.dll");
            File.WriteAllText(markerPath, "bypass marker");

            Assert.True(OnlineFixTrackerService.TryBackupOriginalBypassFile(testAppId, tempDir, "Game.exe"));
            Assert.False(OnlineFixTrackerService.TryBackupOriginalBypassFile(testAppId, tempDir, "voices38.dll"));
            Assert.False(OnlineFixTrackerService.TryBackupOriginalBypassFile(testAppId, tempDir, @"..\evil.exe"));

            // Overwrite with patched exe and re-run backup: original backup must remain intact
            File.WriteAllText(exePath, "PATCHED BYPASS EXE");
            Assert.True(OnlineFixTrackerService.TryBackupOriginalBypassFile(testAppId, tempDir, "Game.exe"));

            // Overwriting an existing Hidden .bypass_manifest.json must succeed without UnauthorizedAccessException
            OnlineFixTrackerService.SaveBypassRecord(testAppId, "Test", tempDir, new[] { "Game.exe" }, new[] { "Game.exe" });
            OnlineFixTrackerService.SaveBypassRecord(testAppId, "Test", tempDir, new[] { "Game.exe" }, new[] { "Game.exe" });

            File.Delete(exePath);
            var (restored, failed, restoredPaths) = OnlineFixTrackerService.RestoreOriginalBypassBackups(testAppId, tempDir);
            Assert.Equal(1, restored);
            Assert.Equal(0, failed);
            Assert.Contains(Path.GetFullPath(exePath), restoredPaths, StringComparer.OrdinalIgnoreCase);
            Assert.Equal("ORIGINAL GAME EXE", File.ReadAllText(exePath));

            OnlineFixTrackerService.DeleteBypassRecord(testAppId, tempDir);
            Assert.Empty(OnlineFixTrackerService.GetBackedUpBypassRelativePaths(testAppId));
        }
        finally
        {
            OnlineFixTrackerService.DeleteBypassRecord(testAppId, tempDir);
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
}
