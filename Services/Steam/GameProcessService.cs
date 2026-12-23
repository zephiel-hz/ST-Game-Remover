using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SteamPluginManager.Models;
using SteamPluginManager.Services.Steam;

namespace SteamPluginManager.Services.Steam
{
    public static class GameProcessService
    {
        private static readonly ConcurrentDictionary<int, Process> ActiveDirectProcesses = new();

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, [Out] System.Text.StringBuilder path, ref int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(int access, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        private const int QueryLimitedInformation = 0x1000;

        public static (bool Success, string Message) LaunchGame(
            int appId,
            int? parentAppId = null,
            string? installationPath = null,
            IProgress<string>? statusProgress = null)
        {
            void Report(string message) => statusProgress?.Report(message);

            Report("Checking game folder...");
            string? effectivePath = !string.IsNullOrWhiteSpace(installationPath) && Directory.Exists(installationPath)
                ? installationPath
                : SteamHelper.GetGameInstallationPath(appId, null);

            Report("Checking Online Fix status...");
            bool hasOnlineFix = OnlineFixTrackerService.HasOnlineFixInstalled(appId, effectivePath, Report);

            var bypassRecord = OnlineFixTrackerService.GetBypassRecord(appId, effectivePath);
            bool hasBypass = bypassRecord != null ||
                (!hasOnlineFix && OnlineFixTrackerService.HasBypassInstalled(appId, effectivePath, Report));

            var strategy = GameLaunchRouter.DetermineStrategy(hasOnlineFix, hasBypass);
            Logger.Log($"[GameProcessService] LaunchGame AppID={appId}: OnlineFix={hasOnlineFix}, Bypass={hasBypass} => Strategy={strategy}");

            // All routes (Online Fix, Bypass, plain games) launch through Steam silently (tray),
            // keeping saves/cloud/anti-cheat on the single Steam profile. Bypass included: applying a
            // Bypass already writes its targeted exe/batch into the appinfo.vdf custom launch options,
            // so the Steam launch runs exactly that target.
            Report("Launching via Steam (silent/tray)...");
            return SteamHelper.TryPlayGameSilent(appId, out string error)
                ? (true, "Launched through Steam silently (tray).")
                : (false, error);
        }

        public static async Task<bool> WaitForRunningStateAsync(
            int appId,
            int? parentAppId,
            string? installationPath,
            bool expectedRunning,
            TimeSpan timeout,
            IEnumerable<string>? knownExecutableNames = null,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyCollection<string>? exeList = knownExecutableNames as IReadOnlyCollection<string> ?? knownExecutableNames?.ToList();
            if (exeList == null && !string.IsNullOrWhiteSpace(installationPath) && Directory.Exists(installationPath))
                exeList = await Task.Run(() => GetGameExecutableNames(installationPath), cancellationToken);

            var sw = Stopwatch.StartNew();
            while (true)
            {
                bool running = await Task.Run(
                    () => IsGameRunning(appId, parentAppId, installationPath, null, exeList),
                    cancellationToken);

                if (running == expectedRunning)
                    return true;

                if (sw.Elapsed >= timeout || cancellationToken.IsCancellationRequested)
                    return false;

                await Task.Delay(350, cancellationToken);
            }
        }

        public static HashSet<string> GetGameExecutableNames(string? installationPath)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(installationPath) || !Directory.Exists(installationPath))
                return names;

            try
            {
                foreach (string file in Directory.EnumerateFiles(installationPath, "*.exe", SearchOption.AllDirectories))
                {
                    if (GameLaunchRouter.IsIgnoredHelperBinary(file, installationPath))
                        continue;

                    string fileName = Path.GetFileNameWithoutExtension(file);
                    if (!string.IsNullOrWhiteSpace(fileName))
                        names.Add(fileName);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameProcessService] Could not scan game executable names: {ex.Message}");
            }
            return names;
        }

        public static bool IsGameRunning(
            int appId,
            int? parentAppId,
            string? installationPath,
            Process? trackedProcess = null,
            IEnumerable<string>? knownExecutableNames = null)
        {
            try
            {
                if (trackedProcess != null)
                {
                    try { if (!trackedProcess.HasExited) return true; }
                    catch (InvalidOperationException) { }
                }

                if (ActiveDirectProcesses.TryGetValue(appId, out var directProc))
                {
                    try
                    {
                        if (!directProc.HasExited)
                            return true;
                    }
                    catch { }

                    if (ActiveDirectProcesses.TryRemove(appId, out var removed))
                    {
                        try { removed.Dispose(); } catch { }
                    }
                }

                // Playnite primary check: HKCU\Software\Valve\Steam\Apps\{appId}\Running or RunningAppID
                if (SteamHelper.IsSteamRegistryAppRunning(appId, parentAppId))
                    return true;

                if (string.IsNullOrWhiteSpace(installationPath) || !Directory.Exists(installationPath))
                    return false;

                string root = Path.GetFullPath(installationPath).TrimEnd('\\', '/') + "\\";
                foreach (string executable in knownExecutableNames ?? GetGameExecutableNames(installationPath))
                {
                    foreach (var process in Process.GetProcessesByName(executable))
                    {
                        try
                        {
                            string? path = GetProcessPath(process.Id);
                            if (path != null && path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                        finally
                        {
                            process.Dispose();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameProcessService] Could not check game process state: {ex.Message}");
            }
            return false;
        }

        public static bool StopGame(
            int appId,
            int? parentAppId,
            string? installationPath,
            Process? trackedProcess = null,
            IEnumerable<string>? knownExecutableNames = null)
        {
            bool stopped = false;
            try
            {
                if (trackedProcess != null)
                {
                    try
                    {
                        if (!trackedProcess.HasExited)
                        {
                            trackedProcess.Kill(entireProcessTree: true);
                            stopped = true;
                        }
                    }
                    catch (InvalidOperationException) { }
                }

                if (ActiveDirectProcesses.TryRemove(appId, out var directProc))
                {
                    try
                    {
                        if (!directProc.HasExited)
                        {
                            directProc.Kill(entireProcessTree: true);
                            stopped = true;
                        }
                    }
                    catch { }
                    finally
                    {
                        try { directProc.Dispose(); } catch { }
                    }
                }

                if (string.IsNullOrWhiteSpace(installationPath) || !Directory.Exists(installationPath))
                    return stopped;

                string root = Path.GetFullPath(installationPath).TrimEnd('\\', '/') + "\\";
                foreach (string executable in knownExecutableNames ?? GetGameExecutableNames(installationPath))
                {
                    foreach (var process in Process.GetProcessesByName(executable))
                    {
                        try
                        {
                            string? path = GetProcessPath(process.Id);
                            if (path == null || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                                continue;
                            process.Kill(entireProcessTree: true);
                            stopped = true;
                            Logger.Log($"[GameProcessService] Stopped game process {process.Id}: {path}");
                        }
                        catch (Exception ex)
                        {
                            Logger.Log($"[GameProcessService] Could not stop process {process.Id}: {ex.Message}");
                        }
                        finally
                        {
                            process.Dispose();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameProcessService] Could not stop game {appId}: {ex.Message}");
            }
            return stopped;
        }

        public static (bool Success, string Message) CreateDesktopShortcut(int appId, string gameName)
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string name = string.Join("_", gameName.Split(Path.GetInvalidFileNameChars()));
                string shortcut = Path.Combine(desktop, $"{name}.url");
                using var writer = new StreamWriter(shortcut, false);
                writer.WriteLine("[InternetShortcut]");
                writer.WriteLine($"URL=steam://rungameid/{appId}");
                string? steamPath = SteamHelper.GetSteamPath();
                string steamIcon = string.IsNullOrWhiteSpace(steamPath)
                    ? string.Empty
                    : Path.Combine(steamPath, "steam.exe");
                if (File.Exists(steamIcon))
                    writer.WriteLine($"IconFile={steamIcon}");
                writer.WriteLine("IconIndex=0");

                string oldShortcut = Path.Combine(desktop, $"{name}.lnk");
                if (File.Exists(oldShortcut))
                    File.Delete(oldShortcut);

                return (true, $"Steam shortcut created for '{gameName}'.");
            }
            catch (Exception ex)
            {
                Logger.Log($"[GameProcessService] Could not create Steam shortcut for {appId}: {ex.Message}");
                return (false, $"Could not create shortcut: {ex.Message}");
            }
        }

        private static string? GetProcessPath(int processId)
        {
            if (processId <= 4)
                return null;

            IntPtr handle = OpenProcess(QueryLimitedInformation, false, processId);
            if (handle == IntPtr.Zero)
                return null;

            try
            {
                var buffer = new System.Text.StringBuilder(1024);
                int length = buffer.Capacity;
                return QueryFullProcessImageName(handle, 0, buffer, ref length) ? buffer.ToString() : null;
            }
            finally
            {
                CloseHandle(handle);
            }
        }
    }
}
