using System;
using System.IO;
using System.IO.Compression;
using SteamPluginManager;
using SteamPluginManager.Services.Updates;

namespace SteamPluginManager.Tests;

public class UpdatePackageHelperTests
{
    [Fact]
    public void SelectBestUpdateAsset_PrefersRuntimeZipOverSetupExe()
    {
        var assets = new[]
        {
            new GitHubAsset
            {
                Name = "HZ_Lua_Manager_Setup_v3.3.0.exe",
                BrowserDownloadUrl = "https://example.com/setup.exe"
            },
            new GitHubAsset
            {
                Name = "HZ_Lua_Manager_symbols.pdb.zip",
                BrowserDownloadUrl = "https://example.com/symbols.zip"
            },
            new GitHubAsset
            {
                Name = "HZ-Lua-Manager-win-x64.zip",
                BrowserDownloadUrl = "https://example.com/app-win-x64.zip"
            }
        };

        var selected = UpdatePackageHelper.SelectBestUpdateAsset(assets);

        Assert.NotNull(selected);
        Assert.True(selected.IsZipPackage);
        Assert.Equal("HZ-Lua-Manager-win-x64.zip", selected.Name);
        Assert.Equal("https://example.com/app-win-x64.zip", selected.DownloadUrl);
    }

    [Fact]
    public void SelectBestUpdateAsset_FallsBackToExeWhenNoZipExists()
    {
        var assets = new[]
        {
            new GitHubAsset
            {
                Name = "HZ_Lua_Manager_Setup_v3.2.3.exe",
                DownloadUrl = "https://example.com/legacy-setup.exe"
            }
        };

        var selected = UpdatePackageHelper.SelectBestUpdateAsset(assets);

        Assert.NotNull(selected);
        Assert.False(selected.IsZipPackage);
        Assert.Equal("https://example.com/legacy-setup.exe", selected.DownloadUrl);
    }

    [Fact]
    public void ResolveZipPayloadRoot_FindsRootAndNestedPayloadAndRejectsMissingExe()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "UpdateHelperTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            string flatDir = Path.Combine(tempRoot, "flat");
            Directory.CreateDirectory(flatDir);
            File.WriteAllText(Path.Combine(flatDir, "SGR.exe"), "stub");
            Assert.Equal(flatDir, UpdatePackageHelper.ResolveZipPayloadRoot(flatDir, "SGR.exe"));

            string nestedRoot = Path.Combine(tempRoot, "nested");
            string nestedApp = Path.Combine(nestedRoot, "HZ Lua Manager");
            Directory.CreateDirectory(nestedApp);
            File.WriteAllText(Path.Combine(nestedApp, "SGR.exe"), "stub");
            Assert.Equal(nestedApp, UpdatePackageHelper.ResolveZipPayloadRoot(nestedRoot, "SGR.exe"));

            string invalidDir = Path.Combine(tempRoot, "invalid");
            Directory.CreateDirectory(invalidDir);
            File.WriteAllText(Path.Combine(invalidDir, "readme.txt"), "no exe");
            Assert.Null(UpdatePackageHelper.ResolveZipPayloadRoot(invalidDir, "SGR.exe"));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void IsZipArchiveFile_DistinguishesZipFromExeHeader()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "ZipSigTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            string zipPath = Path.Combine(tempRoot, "pkg.zip");
            string srcDir = Path.Combine(tempRoot, "src");
            Directory.CreateDirectory(srcDir);
            File.WriteAllText(Path.Combine(srcDir, "SGR.exe"), "payload");
            ZipFile.CreateFromDirectory(srcDir, zipPath);

            string exePath = Path.Combine(tempRoot, "setup.exe");
            File.WriteAllBytes(exePath, new byte[] { 0x4D, 0x5A, 0x90, 0x00 });

            Assert.True(UpdatePackageHelper.IsZipArchiveFile(zipPath));
            Assert.False(UpdatePackageHelper.IsZipArchiveFile(exePath));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void BuildSelfUpdatePowerShellScript_EscapesQuotesAndIncludesRelaunch()
    {
        string script = UpdatePackageHelper.BuildSelfUpdatePowerShellScript(
            parentPid: 9876,
            sourceDir: @"C:\Temp\Joe's Update\extracted",
            targetDir: @"C:\Program Files\HZ Lua Manager",
            executablePath: @"C:\Program Files\HZ Lua Manager\SGR.exe",
            sessionDir: @"C:\Temp\Joe's Update",
            logPath: @"C:\Users\Test\AppData\Local\SteamPluginManager\updater.log");

        Assert.Contains("$parentPid = 9876", script);
        Assert.Contains("Joe''s Update", script);
        Assert.Contains("& robocopy $sourceDir $targetDir /E /R:20 /W:1", script);
        Assert.Contains("-ArgumentList '--updated'", script);
        Assert.Contains("DisplayVersion", script);
    }
}
