using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using SteamPluginManager.Models;

namespace SteamPluginManager.Services.Steam
{
    public sealed record SteamLaunchState(
        int AppId,
        uint ChangeNumber,
        IReadOnlyList<SteamLaunchOption> Current,
        string? InstallDirectory,
        bool IsModified);

    public sealed record SteamLaunchApplyResult(
        bool Success,
        string? Error = null,
        bool SteamWasRunning = false,
        string? RestartWarning = null);

    public sealed record SteamLaunchProgress(
        int StepNumber,
        bool Completed,
        string Status,
        string Detail,
        bool Failed = false);

    public sealed record SteamLaunchMigrationResult(
        int Imported,
        IReadOnlyList<int> SkippedAppIds,
        SteamLaunchApplyResult ApplyResult);

    public sealed class SteamLaunchOptionsService
    {
        private static readonly string StorePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager",
            "steam_launch_mods.json");

        private static readonly SteamLaunchOptionsService _shared = new(StorePath);
        private readonly LaunchModStore _store;

        public static SteamLaunchOptionsService Shared => _shared;

        internal SteamLaunchOptionsService(string storePath)
        {
            _store = new LaunchModStore(storePath);
        }

        public string? AppInfoPath
        {
            get
            {
                string? steamPath = SteamHelper.GetSteamPath();
                if (string.IsNullOrWhiteSpace(steamPath))
                    return null;

                string monolithic = Path.Combine(steamPath, "appcache", "appinfo.vdf");
                if (File.Exists(monolithic))
                    return monolithic;

                string shardDir = Path.Combine(steamPath, "appcache", "appinfo");
                return Directory.Exists(shardDir) ? shardDir : monolithic;
            }
        }

        public string? ResolveAppInfoPath(int appId)
        {
            string? steamPath = SteamHelper.GetSteamPath();
            if (string.IsNullOrWhiteSpace(steamPath))
                return null;

            string monolithic = Path.Combine(steamPath, "appcache", "appinfo.vdf");
            if (File.Exists(monolithic))
                return monolithic;

            if (appId > 0)
            {
                byte shard = SteamAppInfoCache.GetShardIndex(appId);
                string shardPath = Path.Combine(steamPath, "appcache", "appinfo", $"appinfo_{shard:x2}.vdf");
                if (File.Exists(shardPath))
                    return shardPath;
            }

            return null;
        }

        public bool IsModified(int appId) => _store.Get(appId) != null;

        public IReadOnlyList<SteamLaunchOption>? GetStagedDesired(int appId) =>
            _store.Get(appId)?.Desired;

        /// <summary>
        /// Reads configured Custom Launch options (staged desired options first, else appinfo.vdf / sharded v42 cache)
        /// without closing Steam or modifying launch records.
        /// </summary>
        public IReadOnlyList<SteamLaunchOption>? GetEffectiveLaunchOptions(int appId)
        {
            if (appId <= 0)
                return null;

            var staged = GetStagedDesired(appId);
            if (staged != null && staged.Count > 0)
                return staged;

            try
            {
                string? path = ResolveAppInfoPath(appId);
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    return null;

                using var cache = new SteamAppInfoCache(path);
                var result = cache.ReadApplication(appId);
                var body = result?.Root.FindObject("appinfo");
                return body != null ? ReadOptions(body) : null;
            }
            catch
            {
                return null;
            }
        }

        public int GetLegacyConfigurationCount() => ReadLegacyConfigurations().Count;

        public SteamLaunchMigrationResult MigrateLegacyConfigurations()
        {
            List<KeyValuePair<int, LegacyLaunchConfiguration>> legacy;
            try
            {
                legacy = ReadLegacyConfigurations();
            }
            catch (Exception ex)
            {
                return new SteamLaunchMigrationResult(
                    0,
                    Array.Empty<int>(),
                    new SteamLaunchApplyResult(false, $"Legacy launch settings could not be read: {ex.Message}"));
            }

            if (legacy.Count == 0)
                return new SteamLaunchMigrationResult(0, Array.Empty<int>(), new SteamLaunchApplyResult(true));

            var edits = new Dictionary<int, IReadOnlyList<SteamLaunchOption>>();
            var skipped = new List<int>();
            try
            {
                foreach (var group in legacy.GroupBy(pair => GetAppInfoPathOrThrow(pair.Key), StringComparer.OrdinalIgnoreCase))
                {
                    using var cache = new SteamAppInfoCache(group.Key);
                    foreach (var (appId, config) in group)
                    {
                        if (string.IsNullOrWhiteSpace(config.ExecutablePath) || !File.Exists(config.ExecutablePath))
                        {
                            skipped.Add(appId);
                            continue;
                        }

                        var app = cache.ReadApplication(appId);
                        var body = app?.Root.FindObject("appinfo");
                        if (app is null || body is null)
                        {
                            skipped.Add(appId);
                            continue;
                        }

                        var original = ReadOptions(body);
                        string executable = config.ExecutablePath;
                        string arguments = config.Arguments ?? string.Empty;
                        string? installPath = SteamHelper.GetGameInstallationPath(appId, null);
                        if (!string.IsNullOrWhiteSpace(installPath) && Directory.Exists(installPath))
                        {
                            string relative = !string.IsNullOrWhiteSpace(config.RelativePath)
                                ? config.RelativePath
                                : Path.GetRelativePath(installPath, config.ExecutablePath);
                            string resolved = Path.GetFullPath(Path.Combine(installPath, relative));
                            if (File.Exists(resolved))
                            {
                                executable = relative;
                            }
                        }

                        string extension = Path.GetExtension(config.ExecutablePath);
                        if (extension.Equals(".bat", StringComparison.OrdinalIgnoreCase)
                            || extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!string.IsNullOrWhiteSpace(installPath) && Directory.Exists(installPath))
                            {
                                var batchOption = SteamBatchLaunchCommand.Create(
                                    config.ExecutablePath,
                                    executable,
                                    arguments,
                                    installPath);
                                executable = batchOption.Executable;
                                arguments = batchOption.Arguments;
                            }
                            else
                            {
                                string batchPath = Path.GetFullPath(config.ExecutablePath);
                                executable = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                                string batchArguments = string.IsNullOrWhiteSpace(arguments) ? string.Empty : $" {arguments}";
                                arguments = $"/D /S /C \"\"{batchPath}\"{batchArguments}\"";
                            }
                        }

                        var desired = new List<SteamLaunchOption>
                        {
                            new()
                            {
                                Index = "0",
                                Executable = executable,
                                Arguments = arguments,
                                WorkingDirectory = string.Empty,
                                Type = "default"
                            }
                        };
                        _store.Save(appId, app.Value.ChangeNumber, original, desired);
                        edits[appId] = desired;
                    }
                }
            }
            catch (Exception ex)
            {
                return new SteamLaunchMigrationResult(
                    0,
                    skipped,
                    new SteamLaunchApplyResult(false, ex.Message));
            }

            if (edits.Count == 0)
            {
                ArchiveLegacySettings();
                return new SteamLaunchMigrationResult(
                    0,
                    skipped,
                    new SteamLaunchApplyResult(false, "No legacy launch settings matched an installed Steam app."));
            }

            var applyResult = Apply(edits);
            if (applyResult.Success)
                ArchiveLegacySettings();

            return new SteamLaunchMigrationResult(edits.Count, skipped, applyResult);
        }

        public SteamLaunchState? Read(int appId)
        {
            if (appId <= 0)
                throw new ArgumentOutOfRangeException(nameof(appId));

            string path = GetAppInfoPathOrThrow(appId);
            using var cache = new SteamAppInfoCache(path);
            var result = cache.ReadApplication(appId);
            if (result is null)
                return null;

            var body = result.Value.Root.FindObject("appinfo");
            if (body is null)
                throw new InvalidDataException($"Steam appinfo entry {appId} has no appinfo section.");

            List<SteamLaunchOption> current = ReadOptions(body);
            _store.Rebase(appId, result.Value.ChangeNumber, current);
            string? installDirectory = body.FindObject("config")?.FindText("installdir");

            return new SteamLaunchState(
                appId,
                result.Value.ChangeNumber,
                current,
                installDirectory,
                _store.Get(appId) != null);
        }

        public void Stage(
            int appId,
            uint changeNumber,
            IReadOnlyList<SteamLaunchOption> current,
            IReadOnlyList<SteamLaunchOption> desired)
        {
            _store.Save(appId, changeNumber, current, Normalize(desired));
        }

        public SteamLaunchApplyResult ApplyStaged(
            int appId,
            Action<SteamLaunchProgress>? onProgress = null,
            string? gameInstallDirectory = null)
        {
            var modification = _store.Get(appId);
            if (modification == null)
                return new SteamLaunchApplyResult(false, "There are no staged launch options for this game.");

            var installDirectories = !string.IsNullOrWhiteSpace(gameInstallDirectory)
                ? new Dictionary<int, string> { [appId] = gameInstallDirectory }
                : null;
            var result = Apply(new Dictionary<int, IReadOnlyList<SteamLaunchOption>>
            {
                [appId] = modification.Desired
            }, onProgress: onProgress, installDirectories: installDirectories);
            return result;
        }

        public SteamLaunchApplyResult Restore(int appId, bool restartSteam = true)
        {
            var modification = _store.Get(appId);
            if (modification == null)
                return new SteamLaunchApplyResult(false, "There are no saved launch options to restore.");

            var result = Apply(new Dictionary<int, IReadOnlyList<SteamLaunchOption>>
            {
                [appId] = modification.Original
            }, restartSteam: restartSteam);
            if (result.Success)
            {
                if (modification.Desired.Any(option => SteamBatchLaunchCommand.UsesCrossDriveInterpreter(option.Executable)))
                {
                    string? installPath = SteamHelper.GetGameInstallationPath(appId, null);
                    if (!string.IsNullOrWhiteSpace(installPath) && Directory.Exists(installPath))
                        SteamBatchLaunchCommand.RemoveCrossDriveInterpreterLink(installPath);
                }

                _store.Remove(appId);
            }
            return result;
        }

        public SteamLaunchApplyResult Reapply(IReadOnlyCollection<int> appIds)
        {
            var edits = new Dictionary<int, IReadOnlyList<SteamLaunchOption>>();
            foreach (int appId in appIds.Distinct())
            {
                if (_store.Get(appId) is { } modification)
                    edits[appId] = modification.Desired;
            }
            return Apply(edits);
        }

        public IReadOnlyList<int> FindDrifted()
        {
            if (_store.IsEmpty)
                return Array.Empty<int>();

            var drifted = new List<int>();
            foreach (var group in _store.All.GroupBy(mod => ResolveAppInfoPath(mod.AppId), StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(group.Key) || !File.Exists(group.Key))
                    continue;

                using var cache = new SteamAppInfoCache(group.Key);
                foreach (var modification in group)
                {
                    var result = cache.ReadApplication(modification.AppId);
                    if (result is null)
                        continue;

                    var body = result.Value.Root.FindObject("appinfo");
                    if (body == null)
                        continue;

                    List<SteamLaunchOption> current = ReadOptions(body);
                    _store.Rebase(modification.AppId, result.Value.ChangeNumber, current);
                    if (LaunchModStore.Differs(current, modification.Desired))
                        drifted.Add(modification.AppId);
                }
            }
            return drifted;
        }

        public SteamLaunchApplyResult Apply(
            IReadOnlyDictionary<int, IReadOnlyList<SteamLaunchOption>> edits,
            bool restartSteam = true,
            Action<SteamLaunchProgress>? onProgress = null,
            IReadOnlyDictionary<int, string>? installDirectories = null)
        {
            if (edits.Count == 0)
                return new SteamLaunchApplyResult(true);

            var groupedEdits = new Dictionary<string, Dictionary<int, IReadOnlyList<SteamLaunchOption>>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var (appId, options) in edits)
                {
                    if (options.Any(option => SteamBatchLaunchCommand.UsesCrossDriveInterpreter(option.Executable)))
                    {
                        string? installPath = installDirectories != null
                            && installDirectories.TryGetValue(appId, out string? explicitPath)
                            && Directory.Exists(explicitPath)
                                ? explicitPath
                                : SteamHelper.GetGameInstallationPath(appId, null);
                        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath))
                            throw new InvalidOperationException(
                                "The game must be installed before a cross-drive batch launch option can be applied.");

                        SteamBatchLaunchCommand.EnsureCrossDriveInterpreterLink(installPath);
                    }

                    string targetPath = GetAppInfoPathOrThrow(appId);
                    if (!groupedEdits.TryGetValue(targetPath, out var bucket))
                    {
                        bucket = new Dictionary<int, IReadOnlyList<SteamLaunchOption>>();
                        groupedEdits[targetPath] = bucket;
                    }
                    bucket[appId] = options;
                }
            }
            catch (Exception ex)
            {
                onProgress?.Invoke(new SteamLaunchProgress(2, false, "Could not apply custom launch", ex.Message, Failed: true));
                return new SteamLaunchApplyResult(false, ex.Message);
            }

            bool steamWasRunning = SteamHelper.IsSteamRunning();
            Logger.Log($"[SteamLaunchOptionsService] Applying launch options (steamWasRunning={steamWasRunning}, restartSteam={restartSteam}).");
            if (steamWasRunning)
            {
                onProgress?.Invoke(new SteamLaunchProgress(1, false, "Closing Steam", "Waiting for Steam to exit before updating launch options."));
                if (!CloseSteam(out string closeError))
                {
                    Logger.Log($"[SteamLaunchOptionsService] CloseSteam failed: {closeError}");
                    onProgress?.Invoke(new SteamLaunchProgress(1, false, "Could not close Steam", closeError, Failed: true));
                    return new SteamLaunchApplyResult(false, closeError, SteamWasRunning: true);
                }

                onProgress?.Invoke(new SteamLaunchProgress(1, true, "Steam closed", "Steam has exited. The custom launch can now be saved."));
            }
            else
            {
                onProgress?.Invoke(new SteamLaunchProgress(1, true, "Steam is already closed", "Continuing without stopping or restarting Steam."));
            }

            onProgress?.Invoke(new SteamLaunchProgress(2, false, "Applying custom launch", "Writing the configured launch options to Steam's appinfo cache."));

            var tempFiles = new List<string>();
            string? error = null;
            string? restartWarning = null;
            bool wroteFile = false;
            try
            {
                int totalReplaced = 0;
                foreach (var (path, fileEdits) in groupedEdits)
                {
                    SaveBackup(path);
                    string temporaryPath = path + ".sgr.tmp";
                    tempFiles.Add(temporaryPath);

                    var replacements = new Dictionary<int, KeyValueObject>();
                    using (var cache = new SteamAppInfoCache(path))
                    {
                        foreach (var (appId, options) in fileEdits)
                        {
                            var application = cache.ReadApplication(appId);
                            var body = application?.Root.FindObject("appinfo");
                            if (application is null || body is null)
                                continue;

                            WriteOptions(body, options.Select(option => option.Copy()).ToList());
                            replacements.Add(appId, application.Value.Root);
                        }

                        if (replacements.Count == 0)
                            continue;

                        cache.WriteCopy(temporaryPath, replacements);
                    }

                    File.Move(temporaryPath, path, overwrite: true);
                    totalReplaced += replacements.Count;
                }

                if (totalReplaced == 0)
                    throw new InvalidDataException("None of the selected games were found in Steam's appinfo cache.");

                wroteFile = true;
                onProgress?.Invoke(new SteamLaunchProgress(2, true, "Custom launch saved", "Steam's appinfo cache now contains the configured launch options."));
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                foreach (string temporaryPath in tempFiles)
                {
                    try
                    {
                        if (File.Exists(temporaryPath))
                            File.Delete(temporaryPath);
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[SteamLaunchOptionsService] Could not remove temporary cache file: {ex.Message}");
                    }
                }

                if (steamWasRunning && restartSteam)
                {
                    onProgress?.Invoke(new SteamLaunchProgress(3, false, "Starting Steam", "Reopening Steam after saving the custom launch."));
                    onProgress?.Invoke(new SteamLaunchProgress(3, false, "Waiting for Steam to start", "Waiting for Steam to remain active before finishing the launch option update."));
                    try
                    {
                        StartSteamAndWait();
                        Logger.Log("[SteamLaunchOptionsService] Steam restarted successfully.");
                        onProgress?.Invoke(new SteamLaunchProgress(3, true, "Steam restarted", "Steam has been started with the updated launch options."));
                    }
                    catch (Exception ex)
                    {
                        restartWarning = ex.Message;
                        Logger.Log($"[SteamLaunchOptionsService] Steam could not be restarted: {restartWarning}");
                        onProgress?.Invoke(new SteamLaunchProgress(3, false, "Steam could not be restarted", restartWarning, Failed: true));
                    }
                }
            }

            if (!wroteFile)
            {
                string writeError = error ?? "Steam launch options could not be written.";
                onProgress?.Invoke(new SteamLaunchProgress(2, false, "Could not save custom launch", writeError, Failed: true));
                return new SteamLaunchApplyResult(false, writeError, steamWasRunning);
            }

            if (restartWarning == null)
            {
                onProgress?.Invoke(new SteamLaunchProgress(
                    4,
                    true,
                    "Custom launch complete",
                    steamWasRunning && restartSteam
                        ? "Launch options are saved and Steam is running again."
                        : "Launch options are saved. Steam was not running, so it remains closed."));
            }

            return new SteamLaunchApplyResult(true, SteamWasRunning: steamWasRunning, RestartWarning: restartWarning);
        }

        private string GetAppInfoPathOrThrow(int appId)
        {
            string? path = ResolveAppInfoPath(appId);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                throw new FileNotFoundException("Steam's appinfo.vdf cache was not found. Open Steam and try again.", path);
            return path;
        }

        private List<KeyValuePair<int, LegacyLaunchConfiguration>> ReadLegacyConfigurations()
        {
            string path = GetLegacyConfigurationPath();
            if (!File.Exists(path))
                return new List<KeyValuePair<int, LegacyLaunchConfiguration>>();

            var records = JsonSerializer.Deserialize<Dictionary<string, LegacyLaunchConfiguration>>(
                File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (records == null)
                throw new InvalidDataException("The legacy launch settings file is empty or invalid.");

            var result = new List<KeyValuePair<int, LegacyLaunchConfiguration>>();
            foreach (var pair in records)
            {
                if (!int.TryParse(pair.Key, out int appId) || appId <= 0
                    || pair.Value == null || !pair.Value.IsEnabled || _store.Get(appId) != null)
                    continue;
                result.Add(new KeyValuePair<int, LegacyLaunchConfiguration>(appId, pair.Value));
            }
            return result;
        }

        private static string GetLegacyConfigurationPath() => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SteamPluginManager",
            "custom_launch_configs.json");

        private static void ArchiveLegacySettings()
        {
            string path = GetLegacyConfigurationPath();
            if (!File.Exists(path))
                return;

            try
            {
                string archivePath = path + $".archived-{DateTime.UtcNow:yyyyMMddHHmmss}";
                File.Move(path, archivePath);
            }
            catch (Exception ex)
            {
                Logger.Log($"[SteamLaunchOptionsService] Legacy settings were retained at the original path because they could not be archived: {ex.Message}");
            }
        }

        private static bool CloseSteam(out string error) =>
            SteamHelper.StopSteamGracefully(out error);

        private static void StartSteam() =>
            SteamHelper.StartSteamProcess();

        private static void StartSteamAndWait()
        {
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                StartSteam();
                try
                {
                    WaitForSteamToStart();
                    return;
                }
                catch (TimeoutException) when (attempt == 1 && !SteamHelper.IsSteamRunning())
                {
                    Logger.Log("[SteamLaunchOptionsService] Steam exited during startup. Retrying once.");
                    Thread.Sleep(1000);
                }
            }
        }

        private static void WaitForSteamToStart()
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            DateTime? runningSince = null;
            TimeSpan stableDuration = TimeSpan.FromSeconds(3);
            while (DateTime.UtcNow < deadline)
            {
                if (SteamHelper.IsSteamRunning())
                {
                    runningSince ??= DateTime.UtcNow;
                    if (DateTime.UtcNow - runningSince.Value >= stableDuration)
                        return;
                }
                else
                {
                    runningSince = null;
                }

                Thread.Sleep(500);
            }

            throw new TimeoutException("Steam was launched but did not remain running for 3 seconds within the 30-second startup window.");
        }

        private static void SaveBackup(string path)
        {
            try
            {
                long sourceSize = new FileInfo(path).Length;
                string root = Path.GetPathRoot(Path.GetFullPath(path))
                    ?? throw new IOException("Could not resolve Steam's drive.");
                if (new DriveInfo(root).AvailableFreeSpace < sourceSize * 2)
                {
                    Logger.Log("[SteamLaunchOptionsService] Backup skipped because there is not enough free disk space.");
                    return;
                }

                string? steamPath = SteamHelper.GetSteamPath();
                string backupDirectory = !string.IsNullOrWhiteSpace(steamPath)
                    ? Path.Combine(steamPath, "appcache", "sgr-launch-backup")
                    : Path.Combine(Path.GetDirectoryName(path)!, "sgr-launch-backup");
                Directory.CreateDirectory(backupDirectory);
                string backup = Path.Combine(backupDirectory, Path.GetFileName(path));
                File.Copy(path, backup, overwrite: true);
            }
            catch (Exception ex)
            {
                Logger.Log($"[SteamLaunchOptionsService] Backup could not be created: {ex.Message}");
            }
        }

        private static List<SteamLaunchOption> ReadOptions(KeyValueObject body)
        {
            var launchTable = body.FindObject("config")?.FindObject("launch");
            if (launchTable == null)
                return new List<SteamLaunchOption>();

            return launchTable.Properties
                .Where(property => property.Kind == 0x00 && property.Value is KeyValueObject)
                .Select(property => FromObject(property.Name, (KeyValueObject)property.Value))
                .OrderBy(option => int.TryParse(option.Index, out int index) ? index : int.MaxValue)
                .ThenBy(option => option.Index, StringComparer.Ordinal)
                .ToList();
        }

        private static SteamLaunchOption FromObject(string index, KeyValueObject table)
        {
            var config = table.FindObject("config");
            return new SteamLaunchOption
            {
                Index = index,
                SourceIndex = index,
                Executable = table.FindText("executable") ?? string.Empty,
                Arguments = table.FindText("arguments") ?? string.Empty,
                WorkingDirectory = table.FindText("workingdir") ?? string.Empty,
                Description = table.FindText("description") ?? string.Empty,
                Type = table.FindText("type") ?? string.Empty,
                OperatingSystems = config?.FindText("oslist") ?? string.Empty,
                Architecture = config?.FindText("osarch") ?? string.Empty,
                BetaBranch = config?.FindText("BetaKey") ?? string.Empty,
                OwnsDlc = config?.FindScalarText("ownsdlc") ?? string.Empty
            };
        }

        private static void WriteOptions(KeyValueObject body, IReadOnlyList<SteamLaunchOption> options)
        {
            var config = body.GetOrAddObject("config");
            var existingLaunch = config.FindObject("launch");
            var newLaunch = new KeyValueObject();

            foreach (var option in options)
            {
                string sourceIndex = string.IsNullOrWhiteSpace(option.SourceIndex)
                    ? option.Index
                    : option.SourceIndex;
                KeyValueObject? oldOption = existingLaunch?.Properties
                    .FirstOrDefault(property => property.Kind == 0x00 &&
                        string.Equals(property.Name, sourceIndex, StringComparison.OrdinalIgnoreCase))
                    ?.Value as KeyValueObject;

                var table = oldOption?.DeepCopy() ?? new KeyValueObject();
                table.SetText("executable", option.Executable);
                table.SetText("arguments", option.Arguments);
                table.SetText("workingdir", option.WorkingDirectory);
                table.SetText("description", option.Description);
                table.SetText("type", option.Type);

                bool hasConfiguration = !string.IsNullOrWhiteSpace(option.OperatingSystems)
                    || !string.IsNullOrWhiteSpace(option.Architecture)
                    || !string.IsNullOrWhiteSpace(option.BetaBranch)
                    || !string.IsNullOrWhiteSpace(option.OwnsDlc);
                var configTable = table.FindObject("config");
                if (hasConfiguration)
                {
                    configTable ??= table.GetOrAddObject("config");
                    configTable.SetText("oslist", option.OperatingSystems);
                    configTable.SetText("osarch", option.Architecture);
                    configTable.SetText("BetaKey", option.BetaBranch);
                    configTable.SetTextPreservingUInt32("ownsdlc", option.OwnsDlc);
                }
                else if (configTable != null)
                {
                    configTable.Remove("oslist");
                    configTable.Remove("osarch");
                    configTable.Remove("BetaKey");
                    configTable.Remove("ownsdlc");
                    if (configTable.Properties.Count == 0)
                        table.Remove("config");
                }

                newLaunch.Properties.Add(new KeyValueProperty(option.Index, 0x00, table));
            }

            config.Remove("launch");
            config.Properties.Add(new KeyValueProperty("launch", 0x00, newLaunch));
        }

        private static List<SteamLaunchOption> Normalize(IEnumerable<SteamLaunchOption> options)
        {
            var normalized = options.Select(option =>
            {
                var copy = option.Copy();
                copy.Executable = copy.Executable.Trim();
                copy.Arguments = copy.Arguments.Trim();
                copy.WorkingDirectory = copy.WorkingDirectory.Trim();
                copy.Description = copy.Description.Trim();
                copy.Type = copy.Type.Trim();
                copy.OperatingSystems = copy.OperatingSystems.Trim();
                copy.Architecture = copy.Architecture.Trim();
                copy.BetaBranch = copy.BetaBranch.Trim();
                copy.OwnsDlc = copy.OwnsDlc.Trim();
                return copy;
            }).ToList();

            for (int i = 0; i < normalized.Count; i++)
                normalized[i].Index = i.ToString();
            return normalized;
        }

        private sealed class LaunchModStore
        {
            private readonly string _path;
            private readonly object _gate = new();
            private readonly Dictionary<int, LaunchModification> _modifications = new();
            private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

            public bool IsEmpty
            {
                get { lock (_gate) return _modifications.Count == 0; }
            }

            public IReadOnlyList<LaunchModification> All
            {
                get
                {
                    lock (_gate)
                        return _modifications.Values.Select(Clone).ToList();
                }
            }

            public LaunchModStore(string path)
            {
                _path = path;
                Load();
            }

            public LaunchModification? Get(int appId)
            {
                lock (_gate)
                    return _modifications.TryGetValue(appId, out var item) ? Clone(item) : null;
            }

            public void Save(
                int appId,
                uint changeNumber,
                IReadOnlyList<SteamLaunchOption> original,
                IReadOnlyList<SteamLaunchOption> desired)
            {
                lock (_gate)
                {
                    if (!_modifications.TryGetValue(appId, out var modification))
                    {
                        modification = new LaunchModification
                        {
                            AppId = appId,
                            ChangeNumber = changeNumber,
                            Original = original.Select(option => option.Copy()).ToList()
                        };
                        _modifications.Add(appId, modification);
                    }

                    modification.Desired = desired.Select(option => option.Copy()).ToList();
                    modification.SavedAt = DateTime.UtcNow;
                    Persist();
                }
            }

            public bool Rebase(int appId, uint changeNumber, IReadOnlyList<SteamLaunchOption> current)
            {
                lock (_gate)
                {
                    if (!_modifications.TryGetValue(appId, out var modification)
                        || modification.ChangeNumber == changeNumber)
                        return false;

                    modification.ChangeNumber = changeNumber;
                    modification.Original = current.Select(option => option.Copy()).ToList();
                    Persist();
                    return true;
                }
            }

            public void Remove(int appId)
            {
                lock (_gate)
                {
                    if (_modifications.Remove(appId))
                        Persist();
                }
            }

            private void Load()
            {
                if (!File.Exists(_path))
                    return;

                try
                {
                    var records = JsonSerializer.Deserialize<List<LaunchModification>>(
                        File.ReadAllText(_path), JsonOptions);
                    if (records != null)
                        foreach (var record in records)
                            _modifications[record.AppId] = record;
                }
                catch (Exception ex)
                {
                    Logger.Log($"[SteamLaunchOptionsService] Saved launch records could not be loaded: {ex.Message}");
                    throw new InvalidDataException(
                        $"Saved Steam launch records are unreadable: {_path}. The file was left unchanged.", ex);
                }
            }

            private void Persist()
            {
                string? directory = Path.GetDirectoryName(_path);
                if (string.IsNullOrWhiteSpace(directory))
                    throw new IOException("Could not resolve the Steam launch-record directory.");

                Directory.CreateDirectory(directory);
                string temporaryPath = _path + ".tmp";
                string? backupPath = _path + ".bak";
                try
                {
                    File.WriteAllText(temporaryPath,
                        JsonSerializer.Serialize(_modifications.Values.ToList(), JsonOptions));
                    if (File.Exists(_path))
                        File.Copy(_path, backupPath, overwrite: true);
                    File.Move(temporaryPath, _path, overwrite: true);
                }
                catch
                {
                    try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
                    throw;
                }
            }

            private static LaunchModification Clone(LaunchModification source) => new()
            {
                AppId = source.AppId,
                ChangeNumber = source.ChangeNumber,
                Original = source.Original.Select(option => option.Copy()).ToList(),
                Desired = source.Desired.Select(option => option.Copy()).ToList(),
                SavedAt = source.SavedAt
            };

            public static bool Differs(
                IReadOnlyList<SteamLaunchOption> left,
                IReadOnlyList<SteamLaunchOption> right)
            {
                if (left.Count != right.Count)
                    return true;
                for (int i = 0; i < left.Count; i++)
                {
                    var a = left[i];
                    var b = right[i];
                    if (a.Index != b.Index || a.Executable != b.Executable
                        || a.Arguments != b.Arguments || a.WorkingDirectory != b.WorkingDirectory
                        || a.Description != b.Description || a.Type != b.Type
                        || a.OperatingSystems != b.OperatingSystems || a.Architecture != b.Architecture
                        || a.BetaBranch != b.BetaBranch || a.OwnsDlc != b.OwnsDlc)
                        return true;
                }
                return false;
            }
        }

        private sealed class LaunchModification
        {
            public int AppId { get; set; }
            public uint ChangeNumber { get; set; }
            public List<SteamLaunchOption> Original { get; set; } = new();
            public List<SteamLaunchOption> Desired { get; set; } = new();
            public DateTime SavedAt { get; set; } = DateTime.UtcNow;
        }

        private sealed class LegacyLaunchConfiguration
        {
            [JsonPropertyName("is_enabled")]
            public bool IsEnabled { get; set; }

            [JsonPropertyName("executable_path")]
            public string ExecutablePath { get; set; } = string.Empty;

            [JsonPropertyName("relative_path")]
            public string RelativePath { get; set; } = string.Empty;

            [JsonPropertyName("arguments")]
            public string Arguments { get; set; } = string.Empty;

            [JsonPropertyName("working_directory")]
            public string WorkingDirectory { get; set; } = string.Empty;
        }
    }
}
