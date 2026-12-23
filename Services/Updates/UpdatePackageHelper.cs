using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;

namespace SteamPluginManager
{
    public class GitHubRelease
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("draft")]
        public bool Draft { get; set; }

        [JsonPropertyName("prerelease")]
        public bool Prerelease { get; set; }

        [JsonPropertyName("assets")]
        public GitHubAsset[]? Assets { get; set; }

        [JsonPropertyName("published_at")]
        public DateTime PublishedAt { get; set; }
    }

    public class GitHubAsset
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("download_url")]
        public string? DownloadUrl { get; set; }

        [JsonPropertyName("browser_download_url")]
        public string? BrowserDownloadUrl { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }
    }

    public class UpdateInfo
    {
        public string? LatestVersion { get; set; }
        public string? CurrentVersion { get; set; }
        public string? ReleaseNotes { get; set; }
        public string? DownloadUrl { get; set; }
        public string? AssetName { get; set; }
        public bool IsZipPackage { get; set; }
        public bool HasUpdate { get; set; }
        public string? ErrorMessage { get; set; }
    }
}

namespace SteamPluginManager.Services.Updates
{
    public sealed record SelectedUpdateAsset(string Name, string DownloadUrl, bool IsZipPackage);

    /// <summary>
    /// Pure helper logic for choosing ZIP update packages over installer EXEs,
    /// locating extracted app payloads, and generating the external PowerShell updater script.
    /// </summary>
    public static class UpdatePackageHelper
    {
        public static SelectedUpdateAsset? SelectBestUpdateAsset(IEnumerable<GitHubAsset>? assets)
        {
            if (assets == null)
            {
                return null;
            }

            var validAssets = assets
                .Where(a => a != null && !string.IsNullOrWhiteSpace(a.Name))
                .Select(a => (
                    Asset: a,
                    Url: !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl) ? a.BrowserDownloadUrl! : a.DownloadUrl ?? string.Empty))
                .Where(x => !string.IsNullOrWhiteSpace(x.Url))
                .ToList();

            if (validAssets.Count == 0)
            {
                return null;
            }

            // Prefer portable/publish ZIP packages so updates replace files in-place without Setup.exe.
            var zipCandidates = validAssets
                .Where(x => x.Asset.Name!.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !IsDebugOrSymbolArchive(x.Asset.Name!))
                .ToList();

            if (zipCandidates.Count > 0)
            {
                var preferredZip = zipCandidates.FirstOrDefault(x => IsPreferredRuntimePackageName(x.Asset.Name!));
                var chosen = preferredZip.Asset != null ? preferredZip : zipCandidates[0];
                return new SelectedUpdateAsset(chosen.Asset.Name!, chosen.Url, IsZipPackage: true);
            }

            // Fallback to installer EXE for older or single-asset releases.
            var exeAsset = validAssets.FirstOrDefault(x => x.Asset.Name!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            if (exeAsset.Asset != null)
            {
                return new SelectedUpdateAsset(exeAsset.Asset.Name!, exeAsset.Url, IsZipPackage: false);
            }

            return null;
        }

        private static bool IsDebugOrSymbolArchive(string fileName) =>
            fileName.Contains("symbol", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains(".pdb", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("debug", StringComparison.OrdinalIgnoreCase);

        private static bool IsPreferredRuntimePackageName(string fileName) =>
            fileName.Contains("win", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("x64", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("sgr", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("hz", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("portable", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Checks whether the downloaded file begins with a PKZIP local file header (PK\x03\x04).
        /// </summary>
        public static bool IsZipArchiveFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return false;
            }

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (stream.Length < 4)
                {
                    return false;
                }

                Span<byte> header = stackalloc byte[4];
                int read = stream.Read(header);
                return read == 4 && header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Resolves the directory inside an extracted ZIP that actually holds the application binaries.
        /// Supports both root-level archives and archives wrapped inside a single outer folder.
        /// </summary>
        public static string? ResolveZipPayloadRoot(string extractedRoot, string expectedExeName = "SGR.exe")
        {
            if (string.IsNullOrWhiteSpace(extractedRoot) || !Directory.Exists(extractedRoot))
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(expectedExeName))
            {
                expectedExeName = "SGR.exe";
            }

            if (FindExeInDirectory(extractedRoot, expectedExeName) != null)
            {
                return extractedRoot;
            }

            try
            {
                var topSubDirs = Directory.GetDirectories(extractedRoot);
                if (topSubDirs.Length == 1 && FindExeInDirectory(topSubDirs[0], expectedExeName) != null)
                {
                    return topSubDirs[0];
                }

                var match = Directory.EnumerateFiles(extractedRoot, "*", SearchOption.AllDirectories)
                    .FirstOrDefault(f => string.Equals(Path.GetFileName(f), expectedExeName, StringComparison.OrdinalIgnoreCase));

                return match != null ? Path.GetDirectoryName(match) : null;
            }
            catch
            {
                return null;
            }
        }

        private static string? FindExeInDirectory(string directory, string exeFileName)
        {
            try
            {
                return Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(f => string.Equals(Path.GetFileName(f), exeFileName, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return null;
            }
        }

        public static string EscapePowerShellSingleQuoted(string value) =>
            (value ?? string.Empty).Replace("'", "''");

        public static string BuildSelfUpdatePowerShellScript(
            int parentPid,
            string sourceDir,
            string targetDir,
            string executablePath,
            string sessionDir,
            string logPath)
        {
            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Continue'");
            sb.AppendLine($"$parentPid = {parentPid}");
            sb.AppendLine($"$sourceDir = '{EscapePowerShellSingleQuoted(sourceDir)}'");
            sb.AppendLine($"$targetDir = '{EscapePowerShellSingleQuoted(targetDir)}'");
            sb.AppendLine($"$executablePath = '{EscapePowerShellSingleQuoted(executablePath)}'");
            sb.AppendLine($"$sessionDir = '{EscapePowerShellSingleQuoted(sessionDir)}'");
            sb.AppendLine($"$logPath = '{EscapePowerShellSingleQuoted(logPath)}'");
            sb.AppendLine(@"
function Write-UpdateLog([string]$msg) {
    try {
        $dir = Split-Path -Parent $logPath
        if ($dir -and -not (Test-Path -LiteralPath $dir)) {
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
        }
        $line = ""[{0}] {1}"" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $msg
        Add-Content -LiteralPath $logPath -Value $line -Encoding UTF8
    } catch {}
}

Write-UpdateLog ""Updater started (ParentPID=$parentPid, Source=$sourceDir, Target=$targetDir)""

# Wait for the running app process to release all binary locks
for ($i = 0; $i -lt 60; $i++) {
    $proc = Get-Process -Id $parentPid -ErrorAction SilentlyContinue
    if (-not $proc) { break }
    Start-Sleep -Milliseconds 500
}

# Brief settle window for child WebView2 / AV handles
Start-Sleep -Milliseconds 400

# Copy updated files in-place; robocopy retries locked files (/R:20 /W:1) and exits < 8 on success
& robocopy $sourceDir $targetDir /E /R:20 /W:1 /NP /NFL /NDL /NJH /NJS | Out-Null
$rc = $LASTEXITCODE
Write-UpdateLog ""robocopy finished with exit code $rc""

if ($rc -ge 8) {
    Write-UpdateLog ""robocopy failed (exit code $rc); attempting Copy-Item fallback""
    try {
        Get-ChildItem -LiteralPath $sourceDir -Force | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination $targetDir -Recurse -Force
        }
        $rc = 0
        Write-UpdateLog ""Copy-Item fallback succeeded""
    } catch {
        Write-UpdateLog ""Update copy error: $($_.Exception.Message)""
        try {
            Add-Type -AssemblyName PresentationFramework
            [System.Windows.MessageBox]::Show(
                ""Failed to replace application files during update (code $rc).`nPlease ensure no background instances are running and try again.`nLog: $logPath"",
                ""HZ Lua Manager Update Failed"",
                [System.Windows.MessageBoxButton]::OK,
                [System.Windows.MessageBoxImage]::Error
            ) | Out-Null
        } catch {}
    }
}

# Keep legacy Inno Setup Installed Apps version synced when migrated from Setup.exe
if ($rc -lt 8 -and (Test-Path -LiteralPath $executablePath)) {
    try {
        $verInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($executablePath)
        $newVer = $verInfo.ProductVersion
        if ($newVer) { $newVer = ($newVer -split '\+')[0].Trim() }
        if ($newVer) {
            $normTarget = $targetDir.TrimEnd('\', '/').ToLowerInvariant()
            $roots = @(
                'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
                'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
                'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
            )
            foreach ($root in $roots) {
                Get-ItemProperty -Path $root -ErrorAction SilentlyContinue | ForEach-Object {
                    $loc = ($_.InstallLocation -as [string])
                    $innoLoc = ($_.'Inno Setup: App Path' -as [string])
                    $dname = ($_.DisplayName -as [string])
                    $matchLoc = ($loc -and ($loc.TrimEnd('\', '/').ToLowerInvariant() -eq $normTarget)) -or
                                ($innoLoc -and ($innoLoc.TrimEnd('\', '/').ToLowerInvariant() -eq $normTarget))
                    $matchNameNoLoc = (-not $loc) -and (-not $innoLoc) -and $dname -and ($dname -like 'HZ Lua Manager*')
                    if ($matchLoc -or $matchNameNoLoc) {
                        Set-ItemProperty -Path $_.PSPath -Name 'DisplayVersion' -Value $newVer -ErrorAction SilentlyContinue
                    }
                }
            }
        }
    } catch {
        Write-UpdateLog ""Registry version sync warning: $($_.Exception.Message)""
    }
}

if (Test-Path -LiteralPath $executablePath) {
    Write-UpdateLog ""Relaunching $executablePath --updated""
    Start-Process -FilePath $executablePath -ArgumentList '--updated' -WorkingDirectory $targetDir
} else {
    Write-UpdateLog ""Executable missing after update: $executablePath""
}

try {
    Start-Sleep -Milliseconds 300
    Get-ChildItem -LiteralPath $sessionDir -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Extension -ne '.ps1' } |
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
} catch {}
");
            return sb.ToString();
        }
    }
}
