using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SteamPluginManager
{
    public static class WindowsDefenderExclusionService
    {
        private static readonly string PersistedExclusionsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SteamPluginManager",
            "defender_exclusions.txt");

        internal static bool IsRunningAsAdministrator()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        public static async Task RunExclusionCheckAsync()
        {
            try
            {
                Logger.Log("[WindowsDefenderExclusionService] Starting exclusion check...");

                var foldersToExclude = GetFoldersToExclude();
                var validFolders = foldersToExclude.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                Logger.Log($"[WindowsDefenderExclusionService] Folders to check: {validFolders.Count}");

                if (validFolders.Count == 0)
                {
                    Logger.Log("[WindowsDefenderExclusionService] No valid folders to exclude. Completed.");
                    return;
                }

                var persisted = DefenderExclusionHelper.LoadPersistedExclusions(PersistedExclusionsPath);
                var unrecorded = DefenderExclusionHelper.ComputeMissingFolders(validFolders, persisted);
                if (unrecorded.Count == 0)
                {
                    Logger.Log("[WindowsDefenderExclusionService] All folders already recorded as excluded. Skipping PowerShell/UAC check.");
                    return;
                }

                var (currentExclusions, accessDenied) = await GetCurrentExclusionsAsync();
                var combinedKnown = new HashSet<string>(persisted, StringComparer.OrdinalIgnoreCase);
                foreach (var ex in currentExclusions)
                    combinedKnown.Add(ex);

                if (!accessDenied && currentExclusions.Count > 0)
                {
                    DefenderExclusionHelper.SavePersistedExclusions(PersistedExclusionsPath, combinedKnown);
                }

                var foldersToAdd = DefenderExclusionHelper.ComputeMissingFolders(validFolders, combinedKnown);
                if (foldersToAdd.Count == 0)
                {
                    Logger.Log("[WindowsDefenderExclusionService] All folders already excluded. Completed.");
                    return;
                }

                Logger.Log($"[WindowsDefenderExclusionService] Requesting {(IsRunningAsAdministrator() ? "elevated" : "UAC")} exclusion for {foldersToAdd.Count} new folders...");
                bool success = await AddExclusionsAsync(foldersToAdd);

                if (success)
                {
                    foreach (var folder in foldersToAdd)
                    {
                        combinedKnown.Add(folder);
                        Logger.Log($"[WindowsDefenderExclusionService] Successfully added exclusion: {folder}");
                    }
                    DefenderExclusionHelper.SavePersistedExclusions(PersistedExclusionsPath, combinedKnown);
                }
                else
                {
                    Logger.Log("[WindowsDefenderExclusionService] Failed to add exclusions (UAC denied or error).");
                }

                Logger.Log("[WindowsDefenderExclusionService] Exclusion check completed.");
            }
            catch (Exception ex)
            {
                Logger.Log($"[WindowsDefenderExclusionService] Error during exclusion check: {ex.Message}");
            }
        }

        private static List<string> GetFoldersToExclude()
        {
            var folders = new List<string>();

            try
            {
                folders.Add(Path.GetTempPath());
            }
            catch (Exception ex)
            {
                Logger.Log($"[WindowsDefenderExclusionService] Error getting temp path: {ex.Message}");
            }

            string? steamPath = null;
            try
            {
                steamPath = SteamHelper.GetSteamPath();
                if (!string.IsNullOrWhiteSpace(steamPath))
                {
                    folders.Add(steamPath);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[WindowsDefenderExclusionService] Error getting Steam path: {ex.Message}");
            }

            try
            {
                folders.AddRange(GetSteamLibraryFolders(steamPath));
            }
            catch (Exception ex)
            {
                Logger.Log($"[WindowsDefenderExclusionService] Error getting Steam library folders: {ex.Message}");
            }

            return folders;
        }

        private static List<string> GetSteamLibraryFolders(string? steamPath)
        {
            var libraries = new List<string>();

            if (!string.IsNullOrWhiteSpace(steamPath))
            {
                try
                {
                    string[] possibleVdfPaths = {
                        Path.Combine(steamPath, "steamapps", "libraryfolders.vdf"),
                        Path.Combine(steamPath, "config", "libraryfolders.vdf")
                    };

                    foreach (var vdfPath in possibleVdfPaths)
                    {
                        if (File.Exists(vdfPath))
                        {
                            string content = File.ReadAllText(vdfPath);
                            var matches = Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                            foreach (Match match in matches)
                            {
                                if (match.Groups.Count > 1)
                                {
                                    string libPath = match.Groups[1].Value.Replace("\\\\", "\\");
                                    libraries.Add(libPath);
                                }
                            }
                            break; 
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log($"[WindowsDefenderExclusionService] Error parsing libraryfolders.vdf: {ex.Message}");
                }
            }

            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.IsReady && drive.DriveType == DriveType.Fixed)
                    {
                        string possibleLib = Path.Combine(drive.RootDirectory.FullName, "SteamLibrary");
                        if (Directory.Exists(possibleLib))
                        {
                            libraries.Add(possibleLib);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[WindowsDefenderExclusionService] Error scanning drives for SteamLibrary: {ex.Message}");
            }

            return libraries;
        }

        private static async Task<(HashSet<string> Exclusions, bool AccessDenied)> GetCurrentExclusionsAsync()
        {
            var exclusions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool accessDenied = false;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -Command \"(Get-MpPreference).ExclusionPath\"",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(psi);
                if (process != null)
                {
                    string output = await process.StandardOutput.ReadToEndAsync();
                    bool exited = await Task.Run(() => process.WaitForExit(15000));
                    if (!exited)
                    {
                        try { process.Kill(entireProcessTree: true); } catch { }
                        return (exclusions, false);
                    }

                    if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
                    {
                        (exclusions, accessDenied) = DefenderExclusionHelper.ParseExclusionOutput(output);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[WindowsDefenderExclusionService] Error getting current exclusions: {ex.Message}");
            }
            return (exclusions, accessDenied);
        }

        private static async Task<bool> AddExclusionsAsync(List<string> folders)
        {
            try
            {
                string pathsArg = string.Join(", ", folders.Select(f => $"'{f.Replace("'", "''")}'"));
                string command = $"Add-MpPreference -ExclusionPath {pathsArg}";

                bool isAdmin = IsRunningAsAdministrator();
                var psi = isAdmin
                    ? new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{command}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                    : new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"{command}\"",
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };

                using var process = Process.Start(psi);
                if (process != null)
                {
                    bool exited = await Task.Run(() => process.WaitForExit(30000));
                    if (!exited)
                    {
                        try { process.Kill(entireProcessTree: true); } catch { }
                        return false;
                    }
                    return process.ExitCode == 0;
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return false;
            }
            catch (Exception ex)
            {
                Logger.Log($"[WindowsDefenderExclusionService] Error adding exclusions: {ex.Message}");
                return false;
            }
            return false;
        }
    }
}

