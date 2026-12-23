using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace SteamPluginManager.Services.SystemCheck
{
    public static class LocalSystemSpecsService
    {
        private static readonly string[] VirtualGpuMarkers =
        {
            "microsoft basic display",
            "parsec",
            "virtual desktop",
            "indirect display",
            "citrix",
            "rdp",
            "vmware",
            "spacedesk",
            "meta virtual",
            "virtualbox",
            "qemu",
            "mumu",
            "bluestacks",
            "nox",
            "ldplayer",
            "virtual display",
            "mirror driver"
        };

        private const string DisplayClassRegPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        private const string DisplayClassRegPathFallback = @"SYSTEM\ControlSet001\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

        private static readonly object CacheLock = new();
        private static Task<UserSystemSpecs>? _cachedTask;

        public static Task<UserSystemSpecs> GetSpecsAsync(bool forceRefresh = false)
        {
            lock (CacheLock)
            {
                if (forceRefresh || _cachedTask == null || _cachedTask.IsFaulted || _cachedTask.IsCanceled)
                {
                    _cachedTask = Task.Run(DetectLocalSpecsCore);
                }
                return _cachedTask;
            }
        }

        private static UserSystemSpecs DetectLocalSpecsCore()
        {
            var (cpuName, cpuCores, cpuThreads, cpuMaxClockMhz) = DetectCpu();
            double ramGb = DetectRamGb();
            var (gpuName, gpuVramGb, allGpus) = DetectBestGpu();
            var (osName, osMajorVersion, is64Bit) = DetectOs();
            var (bestDriveFreeGb, bestDriveLetter) = DetectBestStorage();

            var specs = new UserSystemSpecs(
                cpuName,
                cpuCores,
                cpuThreads,
                cpuMaxClockMhz,
                ramGb,
                gpuName,
                gpuVramGb,
                allGpus,
                osName,
                osMajorVersion,
                is64Bit,
                bestDriveFreeGb,
                bestDriveLetter);

            Logger.Log($"[LocalSystemSpecsService] Detected: CPU='{specs.CpuName}' ({specs.CpuCores}C/{specs.CpuThreads}T), GPU='{specs.GpuName}' ({specs.GpuVramGb:0.#} GB VRAM), RAM={specs.RamGb:0.#} GB, OS='{specs.OsName}' (v{specs.OsMajorVersion}, x64={specs.Is64BitOs}), Storage={specs.BestDriveFreeGb:0} GB free ({specs.BestDriveLetter})");
            return specs;
        }

        private static (string Name, int Cores, int Threads, int MaxClockMhz) DetectCpu()
        {
            string name = string.Empty;
            int threads = Environment.ProcessorCount;
            int maxClock = 0;

            try
            {
                using var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                if (cpuKey != null)
                {
                    name = cpuKey.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? string.Empty;
                    object? mhzObj = cpuKey.GetValue("~MHz");
                    if (mhzObj != null && int.TryParse(mhzObj.ToString(), out int mhz) && mhz > 0)
                        maxClock = mhz;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[LocalSystemSpecsService] CPU registry error: {ex.Message}");
            }

            int cores = GetPhysicalCoreCount();
            if (cores <= 0)
                cores = Math.Max(1, threads / 2);

            return (name, cores, threads, maxClock);
        }

        private static double DetectRamGb()
        {
            try
            {
                var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
                    return mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            }
            catch (Exception ex)
            {
                Logger.Log($"[LocalSystemSpecsService] RAM GlobalMemoryStatusEx error: {ex.Message}");
            }

            try
            {
                long availBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
                if (availBytes > 0)
                    return availBytes / (1024.0 * 1024.0 * 1024.0);
            }
            catch { }

            return 0;
        }

        private static (string BestName, double BestVramGb, IReadOnlyList<string> AllGpus) DetectBestGpu()
        {
            var registryGpus = ReadRegistryGpus();
            var registryVramMap = BuildVramMap(registryGpus);
            var candidates = new List<(string Name, double VramGb, double Score)>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++)
                {
                    string name = dd.DeviceString?.Trim() ?? string.Empty;
                    dd.cb = Marshal.SizeOf<DISPLAY_DEVICE>();

                    if (string.IsNullOrWhiteSpace(name) || !seenNames.Add(name))
                        continue;

                    if (IsVirtualGpu(name))
                        continue;

                    double vramGb = TryLookupRegistryVram(registryVramMap, name, out double regGb) && regGb > 0
                        ? regGb
                        : 0;
                    double score = SystemRequirementsEvaluator.EstimateGpuScore(name);
                    candidates.Add((name, vramGb, score));
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[LocalSystemSpecsService] GPU EnumDisplayDevices error: {ex.Message}");
            }

            // Fallback to display class registry entries if EnumDisplayDevices yielded none (e.g. headless/RDP session).
            if (candidates.Count == 0)
            {
                foreach (var (name, vramGb) in registryGpus)
                {
                    if (!seenNames.Add(name) || IsVirtualGpu(name))
                        continue;

                    double score = SystemRequirementsEvaluator.EstimateGpuScore(name);
                    candidates.Add((name, vramGb, score));
                }
            }

            if (candidates.Count == 0)
                return (string.Empty, 0, Array.Empty<string>());

            var ordered = candidates
                .OrderByDescending(c => c.Score)
                .ThenByDescending(c => c.VramGb)
                .ToList();

            var best = ordered[0];
            var names = ordered.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return (best.Name, best.VramGb, names);
        }

        private static bool IsVirtualGpu(string name) =>
            VirtualGpuMarkers.Any(marker => name.Contains(marker, StringComparison.OrdinalIgnoreCase));

        private static List<(string Name, double VramGb)> ReadRegistryGpus()
        {
            var list = new List<(string Name, double VramGb)>();
            if (!TryReadDisplayClassKey(DisplayClassRegPath, list))
                TryReadDisplayClassKey(DisplayClassRegPathFallback, list);
            return list;
        }

        private static bool TryReadDisplayClassKey(string classPath, List<(string Name, double VramGb)> output)
        {
            try
            {
                using var baseKey = Registry.LocalMachine.OpenSubKey(classPath);
                if (baseKey == null)
                    return false;

                foreach (var subName in baseKey.GetSubKeyNames())
                {
                    if (!subName.StartsWith("00", StringComparison.Ordinal))
                        continue;

                    try
                    {
                        using var subKey = baseKey.OpenSubKey(subName);
                        if (subKey == null) continue;

                        string? desc = subKey.GetValue("DriverDesc")?.ToString()?.Trim();
                        if (string.IsNullOrWhiteSpace(desc)) continue;

                        double gb = 0;
                        object? qwVal = subKey.GetValue("HardwareInformation.qwMemorySize")
                                        ?? subKey.GetValue("HardwareInformation.MemorySize");
                        if (TryParseRegistryBytes(qwVal, out ulong bytes) && bytes > 0)
                            gb = bytes / (1024.0 * 1024.0 * 1024.0);

                        output.Add((desc, gb));
                    }
                    catch { }
                }

                return output.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        private static Dictionary<string, double> BuildVramMap(IEnumerable<(string Name, double VramGb)> gpus)
        {
            var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, gb) in gpus)
            {
                if (gb > 0 && (!map.TryGetValue(name, out double existing) || gb > existing))
                    map[name] = gb;
            }
            return map;
        }

        private static bool TryLookupRegistryVram(Dictionary<string, double> map, string gpuName, out double vramGb)
        {
            if (map.TryGetValue(gpuName, out vramGb))
                return true;

            foreach (var kv in map)
            {
                if (kv.Key.Contains(gpuName, StringComparison.OrdinalIgnoreCase) ||
                    gpuName.Contains(kv.Key, StringComparison.OrdinalIgnoreCase))
                {
                    vramGb = kv.Value;
                    return true;
                }
            }

            vramGb = 0;
            return false;
        }

        private static bool TryParseRegistryBytes(object? raw, out ulong bytes)
        {
            switch (raw)
            {
                case long l when l > 0:
                    bytes = (ulong)l;
                    return true;
                case ulong ul when ul > 0:
                    bytes = ul;
                    return true;
                case int i when i > 0:
                    bytes = (ulong)i;
                    return true;
                case uint ui when ui > 0:
                    bytes = ui;
                    return true;
                case byte[] arr when arr.Length >= 8:
                    bytes = BitConverter.ToUInt64(arr, 0);
                    return true;
                case byte[] arr when arr.Length >= 4:
                    bytes = BitConverter.ToUInt32(arr, 0);
                    return true;
                default:
                    bytes = 0;
                    return false;
            }
        }

        private static (string OsName, int MajorVersion, bool Is64Bit) DetectOs()
        {
            string caption = string.Empty;
            int build = Environment.OSVersion.Version.Build;

            try
            {
                using var ntKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                if (ntKey != null)
                {
                    caption = ntKey.GetValue("ProductName")?.ToString()?.Trim() ?? string.Empty;
                    string? buildStr = ntKey.GetValue("CurrentBuildNumber")?.ToString()
                                       ?? ntKey.GetValue("CurrentBuild")?.ToString();
                    if (int.TryParse(buildStr, out int b) && b > 0)
                        build = b;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[LocalSystemSpecsService] OS registry error: {ex.Message}");
            }

            int major;
            if (build >= 22000 || caption.Contains("11", StringComparison.OrdinalIgnoreCase))
            {
                major = 11;
                if (caption.Contains("Windows 10", StringComparison.OrdinalIgnoreCase))
                    caption = caption.Replace("Windows 10", "Windows 11", StringComparison.OrdinalIgnoreCase);
            }
            else if (build >= 10240 || caption.Contains("10", StringComparison.OrdinalIgnoreCase))
            {
                major = 10;
            }
            else if (caption.Contains("8", StringComparison.OrdinalIgnoreCase))
            {
                major = 8;
            }
            else if (caption.Contains("7", StringComparison.OrdinalIgnoreCase))
            {
                major = 7;
            }
            else
            {
                major = Environment.OSVersion.Version.Major;
            }

            if (string.IsNullOrWhiteSpace(caption))
                caption = $"Windows {major}";

            return (caption, major, Environment.Is64BitOperatingSystem);
        }

        private static (double FreeGb, string DriveLetter) DetectBestStorage()
        {
            double bestFreeGb = 0;
            string bestDrive = string.Empty;

            try
            {
                var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var libPath in SteamHelper.EnumerateSteamLibraries())
                {
                    try
                    {
                        string? root = Path.GetPathRoot(libPath);
                        if (!string.IsNullOrWhiteSpace(root))
                            roots.Add(root);
                    }
                    catch { }
                }

                foreach (var root in roots)
                {
                    try
                    {
                        var di = new DriveInfo(root);
                        if (!di.IsReady) continue;
                        double freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                        if (freeGb > bestFreeGb)
                        {
                            bestFreeGb = freeGb;
                            bestDrive = di.Name;
                        }
                    }
                    catch { }
                }

                if (bestFreeGb <= 0)
                {
                    foreach (var di in DriveInfo.GetDrives())
                    {
                        try
                        {
                            if (!di.IsReady || di.DriveType != DriveType.Fixed) continue;
                            double freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                            if (freeGb > bestFreeGb)
                            {
                                bestFreeGb = freeGb;
                                bestDrive = di.Name;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[LocalSystemSpecsService] Storage detection error: {ex.Message}");
            }

            return (bestFreeGb, bestDrive);
        }

        private static int GetPhysicalCoreCount()
        {
            nint buffer = 0;
            try
            {
                uint returnLength = 0;
                GetLogicalProcessorInformation(0, ref returnLength);
                if (returnLength == 0)
                    return 0;

                buffer = Marshal.AllocHGlobal((int)returnLength);
                if (!GetLogicalProcessorInformation(buffer, ref returnLength))
                    return 0;

                // SYSTEM_LOGICAL_PROCESSOR_INFORMATION: ULONG_PTR + LOGICAL_PROCESSOR_RELATIONSHIP (at offset IntPtr.Size) + 16 bytes union.
                int structSize = nint.Size == 8 ? 32 : 24;
                int count = (int)(returnLength / structSize);
                int physicalCores = 0;

                for (int i = 0; i < count; i++)
                {
                    int relationship = Marshal.ReadInt32(buffer, i * structSize + nint.Size);
                    if (relationship == 0) // RelationProcessorCore
                        physicalCores++;
                }

                return physicalCores;
            }
            catch
            {
                return 0;
            }
            finally
            {
                if (buffer != 0)
                    Marshal.FreeHGlobal(buffer);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetLogicalProcessorInformation(nint buffer, ref uint returnLength);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);
    }
}
