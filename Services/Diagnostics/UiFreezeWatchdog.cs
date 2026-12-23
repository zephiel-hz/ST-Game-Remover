using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SteamPluginManager.Services.Diagnostics
{
    /// <summary>
    /// Low-overhead UI responsiveness watchdog that pings the WPF Dispatcher every 2s.
    /// When a stall >= 5s occurs, captures UI/RenderThread native RIP diagnostics and auto-arms
    /// software render fallback on stalls >= 8s.
    /// </summary>
    public static class UiFreezeWatchdog
    {
        private const int PollIntervalMs = 2000;
        private const double LogThresholdSeconds = 5.0;
        private const double FallbackThresholdSeconds = 8.0;
        private const int ThreadQuerySetWin32StartAddress = 9;
        private const uint ThreadQueryInformation = 0x0040;
        private const uint ThreadSuspendResume = 0x0002;
        private const uint ThreadGetContext = 0x0008;
        private const uint ImageFileMachineAmd64 = 0x8664;
        private const uint AddrModeFlat = 3;
        private const uint ContextAmd64Full = 0x100007;
        private const int ContextStructSize = 1232;
        private const int ContextFlagsOffset = 48;
        private const int ContextRspOffset = 152;
        private const int ContextRbpOffset = 160;
        private const int ContextRipOffset = 248;

        public static volatile string CurrentViewName = "Startup";

        private static readonly object _stateLock = new();
        private static Dispatcher? _uiDispatcher;
        private static uint _uiThreadId;
        private static Thread? _watchdogThread;
        private static ManualResetEventSlim? _stopEvent;

        private static long _lastHeartbeatTicks;
        private static long _pingSentTicks;
        private static int _pingPending;
        private static bool _loggedCurrentStall;
        private static bool _armedFallbackForStall;
        private static string? _lastStallReport;

        [StructLayout(LayoutKind.Sequential)]
        private struct ADDRESS64
        {
            public ulong Offset;
            public ushort Segment;
            public uint Mode;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KDHELP64
        {
            public ulong Thread;
            public uint ThCallbackStack;
            public uint ThCallbackBStore;
            public uint NextCallback;
            public uint FramePointer;
            public ulong KiCallUserMode;
            public ulong KeUserCallbackDispatcher;
            public ulong SystemRangeStart;
            public ulong KiUserExceptionDispatcher;
            public ulong StackBase;
            public ulong StackLimit;
            public uint BuildVersion;
            public uint RetpolineStubFunctionTableSize;
            public ulong RetpolineStubFunctionTable;
            public uint RetpolineStubOffset;
            public uint RetpolineStubSize;
            public ulong Reserved0;
            public ulong Reserved1;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct STACKFRAME64
        {
            public ADDRESS64 AddrPC;
            public ADDRESS64 AddrReturn;
            public ADDRESS64 AddrFrame;
            public ADDRESS64 AddrStack;
            public ADDRESS64 AddrBStore;
            public IntPtr FuncTableEntry;
            public ulong Param0;
            public ulong Param1;
            public ulong Param2;
            public ulong Param3;
            public int Far;
            public int Virtual;
            public ulong Reserved0;
            public ulong Reserved1;
            public ulong Reserved2;
            public KDHELP64 KdHelp;
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryW(string lpLibFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenThread(uint dwDesiredAccess, bool bInheritHandle, uint dwThreadId);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll")]
        private static extern uint SuspendThread(IntPtr hThread);

        [DllImport("kernel32.dll")]
        private static extern uint ResumeThread(IntPtr hThread);

        [DllImport("kernel32.dll")]
        private static extern bool GetThreadContext(IntPtr hThread, IntPtr lpContext);

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationThread(
            IntPtr threadHandle,
            int threadInformationClass,
            out IntPtr threadInformation,
            int threadInformationLength,
            out int returnLength);

        [DllImport("dbghelp.dll", SetLastError = true)]
        private static extern bool SymInitialize(IntPtr hProcess, string? userSearchPath, bool fInvadeProcess);

        [DllImport("dbghelp.dll", SetLastError = true)]
        private static extern bool SymCleanup(IntPtr hProcess);

        [DllImport("dbghelp.dll", SetLastError = true)]
        private static extern bool StackWalk64(
            uint machineType,
            IntPtr hProcess,
            IntPtr hThread,
            ref STACKFRAME64 stackFrame,
            IntPtr contextRecord,
            IntPtr readMemoryRoutine,
            IntPtr functionTableAccessRoutine,
            IntPtr getModuleBaseRoutine,
            IntPtr translateAddress);

        public static void Start(Dispatcher uiDispatcher)
        {
            if (uiDispatcher == null)
            {
                return;
            }

            lock (_stateLock)
            {
                if (_watchdogThread != null)
                {
                    return;
                }

                _uiDispatcher = uiDispatcher;
                _uiThreadId = uiDispatcher.CheckAccess() ? GetCurrentThreadId() : 0;
                Interlocked.Exchange(ref _lastHeartbeatTicks, Stopwatch.GetTimestamp());
                Interlocked.Exchange(ref _pingSentTicks, 0);
                Interlocked.Exchange(ref _pingPending, 0);
                _loggedCurrentStall = false;
                _armedFallbackForStall = false;

                _stopEvent = new ManualResetEventSlim(false);
                _watchdogThread = new Thread(WatchdogLoop)
                {
                    IsBackground = true,
                    Name = "UiFreezeWatchdog",
                    Priority = ThreadPriority.BelowNormal
                };
                _watchdogThread.Start();
            }
        }

        public static void Stop()
        {
            Thread? threadToWait;
            ManualResetEventSlim? stopEvent;

            lock (_stateLock)
            {
                threadToWait = _watchdogThread;
                stopEvent = _stopEvent;
                _watchdogThread = null;
                _stopEvent = null;
                _uiDispatcher = null;
            }

            try
            {
                stopEvent?.Set();
                threadToWait?.Join(300);
            }
            catch { }
            finally
            {
                stopEvent?.Dispose();
            }
        }

        private static void WatchdogLoop()
        {
            var stopEvent = _stopEvent;
            var dispatcher = _uiDispatcher;
            if (stopEvent == null || dispatcher == null)
            {
                return;
            }

            while (!stopEvent.Wait(PollIntervalMs))
            {
                try
                {
                    if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                    {
                        break;
                    }

                    if (Volatile.Read(ref _pingPending) == 0)
                    {
                        _loggedCurrentStall = false;
                        _armedFallbackForStall = false;
                        _lastStallReport = null;

                        Interlocked.Exchange(ref _pingSentTicks, Stopwatch.GetTimestamp());
                        Interlocked.Exchange(ref _pingPending, 1);

                        try
                        {
                            dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                            {
                                if (_uiThreadId == 0)
                                {
                                    _uiThreadId = GetCurrentThreadId();
                                }
                                Interlocked.Exchange(ref _lastHeartbeatTicks, Stopwatch.GetTimestamp());
                                Interlocked.Exchange(ref _pingPending, 0);
                            }));
                        }
                        catch
                        {
                            Interlocked.Exchange(ref _pingPending, 0);
                        }

                        continue;
                    }

                    long sent = Interlocked.Read(ref _pingSentTicks);
                    if (sent <= 0)
                    {
                        continue;
                    }

                    double stalledSec = (Stopwatch.GetTimestamp() - sent) / (double)Stopwatch.Frequency;
                    if (stalledSec >= LogThresholdSeconds && !_loggedCurrentStall)
                    {
                        _loggedCurrentStall = true;
                        string report = BuildStallReport(stalledSec);
                        _lastStallReport = report;
                        try { Logger.Log(report); } catch { }
                        WriteFreezeFile(report);
                    }

                    if (stalledSec >= FallbackThresholdSeconds && !_armedFallbackForStall)
                    {
                        bool isSoftware = false;
                        try
                        {
                            isSoftware = RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly;
                        }
                        catch { }

                        if (!isSoftware && !Debugger.IsAttached && RenderStabilityPolicy.IsGraphicsPipelineStack(_lastStallReport))
                        {
                            _armedFallbackForStall = true;
                            RenderStabilityPolicy.WriteFallbackFlag($"UiFreeze_{stalledSec:F1}s_{CurrentViewName}");
                        }
                    }
                }
                catch
                {
                    // Watchdog must never terminate unexpectedly
                }
            }
        }

        private static string BuildStallReport(double stalledSec)
        {
            var sb = new StringBuilder();
            string viewName = CurrentViewName;
            string policyReason = RenderStabilityHelper.CurrentPolicy.Reason;
            int tier = 0;
            RenderMode processMode = RenderMode.Default;

            try
            {
                tier = RenderCapability.Tier >> 16;
                processMode = RenderOptions.ProcessRenderMode;
            }
            catch { }

            sb.Append($"[UiFreezeWatchdog] UI thread stalled {stalledSec:F1}s! ")
              .Append($"View={viewName}, Policy={policyReason}, ProcessRenderMode={processMode}, RenderTier={tier}");

            bool symInit = false;
            IntPtr hProc = GetCurrentProcess();
            try
            {
                uint selfTid = GetCurrentThreadId();
                using var proc = Process.GetCurrentProcess();
                var modules = proc.Modules.Cast<ProcessModule>().ToList();
                var exportCache = new Dictionary<IntPtr, List<(uint Rva, string Name)>>();

                IntPtr dbghelp = LoadLibraryW("dbghelp.dll");
                IntPtr fnTableAccess = dbghelp != IntPtr.Zero ? GetProcAddress(dbghelp, "SymFunctionTableAccess64") : IntPtr.Zero;
                IntPtr getModBase = dbghelp != IntPtr.Zero ? GetProcAddress(dbghelp, "SymGetModuleBase64") : IntPtr.Zero;
                symInit = dbghelp != IntPtr.Zero && SymInitialize(hProc, null, true);

                var candidates = new List<(ProcessThread Thread, ulong StartAddr, string StartSym, string Role, int MaxFrames)>();
                foreach (ProcessThread th in proc.Threads)
                {
                    uint tid = unchecked((uint)th.Id);
                    if (tid == selfTid)
                    {
                        continue;
                    }

                    ulong startAddr = GetWin32StartAddress(tid);
                    string startSym = ResolveModuleOffset(modules, startAddr);

                    if (_uiThreadId != 0 && tid == _uiThreadId)
                    {
                        candidates.Add((th, startAddr, startSym, "UI", 16));
                    }
                    else if (startSym.Contains("wpfgfx_cor3", StringComparison.OrdinalIgnoreCase))
                    {
                        candidates.Add((th, startAddr, startSym, "Render", 8));
                    }
                    else if (th.ThreadState == System.Diagnostics.ThreadState.Wait &&
                             th.WaitReason == ThreadWaitReason.UserRequest)
                    {
                        candidates.Add((th, startAddr, startSym, "WaitUser", 6));
                    }
                }

                var selected = candidates
                    .Where(c => c.Role == "UI" || c.Role == "Render")
                    .Concat(candidates
                        .Where(c => c.Role == "WaitUser")
                        .OrderByDescending(c => c.Thread.TotalProcessorTime)
                        .Take(8))
                    .ToList();

                foreach (var entry in selected)
                {
                    uint tid = unchecked((uint)entry.Thread.Id);
                    var frames = WalkThreadStack(tid, hProc, fnTableAccess, getModBase, modules, exportCache, entry.MaxFrames);
                    string stackText = frames.Count > 0 ? string.Join(" <- ", frames) : "n/a";
                    string waitStr = entry.Thread.ThreadState == System.Diagnostics.ThreadState.Wait
                        ? entry.Thread.WaitReason.ToString()
                        : entry.Thread.ThreadState.ToString();

                    sb.AppendLine()
                      .Append($"  [{entry.Role} TID={tid} Wait={waitStr} CPU={entry.Thread.TotalProcessorTime.TotalSeconds:F2}s Start={entry.StartSym}] {stackText}");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine().Append($"  SnapshotError={ex.Message}");
            }
            finally
            {
                if (symInit)
                {
                    try { SymCleanup(hProc); } catch { }
                }
            }

            return sb.ToString();
        }

        private static void WriteFreezeFile(string report)
        {
            try
            {
                string path = Path.Combine(CacheManager.CacheDirectory, "last_freeze.txt");
                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {report}{Environment.NewLine}";
                File.WriteAllText(path, line);
            }
            catch { }
        }

        private static ulong GetWin32StartAddress(uint tid)
        {
            IntPtr handle = OpenThread(ThreadQueryInformation, false, tid);
            if (handle == IntPtr.Zero)
            {
                return 0;
            }

            try
            {
                int status = NtQueryInformationThread(
                    handle,
                    ThreadQuerySetWin32StartAddress,
                    out IntPtr addr,
                    IntPtr.Size,
                    out _);
                return status == 0 ? unchecked((ulong)addr.ToInt64()) : 0;
            }
            catch
            {
                return 0;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        internal static List<string> WalkThreadStack(
            uint tid,
            IntPtr hProc,
            IntPtr fnTableAccess,
            IntPtr getModBase,
            List<ProcessModule> modules,
            Dictionary<IntPtr, List<(uint Rva, string Name)>> exportCache,
            int maxFrames)
        {
            var pcs = new List<ulong>(maxFrames);
            if (IntPtr.Size != 8 || tid == 0 || tid == GetCurrentThreadId() || Marshal.SizeOf<STACKFRAME64>() != 264)
            {
                return new List<string>();
            }

            IntPtr handle = OpenThread(ThreadSuspendResume | ThreadGetContext | ThreadQueryInformation, false, tid);
            if (handle == IntPtr.Zero)
            {
                return new List<string>();
            }

            IntPtr rawBuffer = Marshal.AllocHGlobal(ContextStructSize + 16);
            try
            {
                long aligned = (rawBuffer.ToInt64() + 15) & ~15L;
                IntPtr ctx = new IntPtr(aligned);
                for (int i = 0; i < ContextStructSize; i++)
                {
                    Marshal.WriteByte(ctx, i, 0);
                }

                Marshal.WriteInt32(ctx, ContextFlagsOffset, unchecked((int)ContextAmd64Full));

                if (SuspendThread(handle) == 0xFFFFFFFF)
                {
                    return new List<string>();
                }

                try
                {
                    if (!GetThreadContext(handle, ctx))
                    {
                        return new List<string>();
                    }

                    ulong rip = unchecked((ulong)Marshal.ReadInt64(ctx, ContextRipOffset));
                    ulong rsp = unchecked((ulong)Marshal.ReadInt64(ctx, ContextRspOffset));
                    ulong rbp = unchecked((ulong)Marshal.ReadInt64(ctx, ContextRbpOffset));
                    if (rip == 0)
                    {
                        return new List<string>();
                    }

                    var frame = new STACKFRAME64
                    {
                        AddrPC = new ADDRESS64 { Offset = rip, Mode = AddrModeFlat },
                        AddrStack = new ADDRESS64 { Offset = rsp, Mode = AddrModeFlat },
                        AddrFrame = new ADDRESS64 { Offset = rbp, Mode = AddrModeFlat }
                    };

                    for (int i = 0; i < maxFrames; i++)
                    {
                        bool ok = StackWalk64(
                            ImageFileMachineAmd64,
                            hProc,
                            handle,
                            ref frame,
                            ctx,
                            IntPtr.Zero,
                            fnTableAccess,
                            getModBase,
                            IntPtr.Zero);
                        if (!ok || frame.AddrPC.Offset == 0)
                        {
                            break;
                        }

                        if (pcs.Count == 0 || pcs[pcs.Count - 1] != frame.AddrPC.Offset)
                        {
                            pcs.Add(frame.AddrPC.Offset);
                        }
                    }
                }
                finally
                {
                    ResumeThread(handle);
                }
            }
            catch
            {
                // Best-effort snapshot; never risk thread termination
            }
            finally
            {
                Marshal.FreeHGlobal(rawBuffer);
                CloseHandle(handle);
            }

            // Resolve PE exports strictly AFTER ResumeThread so no CRT/loader allocations occur while suspended
            var resolved = new List<string>(pcs.Count);
            foreach (ulong pc in pcs)
            {
                resolved.Add(ResolveSymbol(modules, exportCache, pc));
            }
            return resolved;
        }

        private static string ResolveSymbol(
            List<ProcessModule> modules,
            Dictionary<IntPtr, List<(uint Rva, string Name)>> exportCache,
            ulong addr)
        {
            if (addr == 0)
            {
                return "0x0";
            }

            ProcessModule? owner = null;
            ulong baseAddr = 0;
            foreach (var mod in modules)
            {
                ulong modBase = unchecked((ulong)mod.BaseAddress.ToInt64());
                ulong modEnd = modBase + unchecked((ulong)mod.ModuleMemorySize);
                if (addr >= modBase && addr < modEnd)
                {
                    owner = mod;
                    baseAddr = modBase;
                    break;
                }
            }

            if (owner == null)
            {
                return $"0x{addr:X}";
            }

            uint rva = unchecked((uint)(addr - baseAddr));
            var exports = GetOrBuildExports(owner, exportCache);
            if (exports.Count > 0)
            {
                int lo = 0;
                int hi = exports.Count - 1;
                int bestIdx = -1;
                while (lo <= hi)
                {
                    int mid = lo + ((hi - lo) >> 1);
                    if (exports[mid].Rva <= rva)
                    {
                        bestIdx = mid;
                        lo = mid + 1;
                    }
                    else
                    {
                        hi = mid - 1;
                    }
                }

                if (bestIdx >= 0 && rva - exports[bestIdx].Rva < 0x10000)
                {
                    uint delta = rva - exports[bestIdx].Rva;
                    return delta == 0
                        ? $"{owner.ModuleName}!{exports[bestIdx].Name}"
                        : $"{owner.ModuleName}!{exports[bestIdx].Name}+0x{delta:X}";
                }
            }

            return $"{owner.ModuleName}+0x{rva:X}";
        }

        private static List<(uint Rva, string Name)> GetOrBuildExports(
            ProcessModule mod,
            Dictionary<IntPtr, List<(uint Rva, string Name)>> cache)
        {
            if (cache.TryGetValue(mod.BaseAddress, out var cached))
            {
                return cached;
            }

            var list = new List<(uint Rva, string Name)>();
            cache[mod.BaseAddress] = list;

            try
            {
                IntPtr modBase = mod.BaseAddress;
                int modSize = mod.ModuleMemorySize;
                if (modBase == IntPtr.Zero || modSize < 0x100)
                {
                    return list;
                }

                if (Marshal.ReadInt16(modBase, 0) != 0x5A4D)
                {
                    return list;
                }

                int peOff = Marshal.ReadInt32(modBase, 0x3C);
                if (peOff <= 0 || peOff + 0xA0 >= modSize || Marshal.ReadInt32(modBase, peOff) != 0x00004550)
                {
                    return list;
                }

                ushort magic = unchecked((ushort)Marshal.ReadInt16(modBase, peOff + 0x18));
                if (magic != 0x020B)
                {
                    return list;
                }

                uint expRva = unchecked((uint)Marshal.ReadInt32(modBase, peOff + 0x88));
                uint expSize = unchecked((uint)Marshal.ReadInt32(modBase, peOff + 0x8C));
                if (expRva == 0 || expSize == 0 || expRva + 40 > (uint)modSize)
                {
                    return list;
                }

                int numNames = Marshal.ReadInt32(modBase, (int)expRva + 24);
                uint addrFuncs = unchecked((uint)Marshal.ReadInt32(modBase, (int)expRva + 28));
                uint addrNames = unchecked((uint)Marshal.ReadInt32(modBase, (int)expRva + 32));
                uint addrOrds = unchecked((uint)Marshal.ReadInt32(modBase, (int)expRva + 36));
                if (numNames <= 0 || numNames >= 65536 || addrFuncs == 0 || addrNames == 0 || addrOrds == 0)
                {
                    return list;
                }

                if (addrNames + (ulong)(numNames * 4) > (ulong)modSize ||
                    addrOrds + (ulong)(numNames * 2) > (ulong)modSize)
                {
                    return list;
                }

                for (int i = 0; i < numNames; i++)
                {
                    uint nameRva = unchecked((uint)Marshal.ReadInt32(modBase, (int)addrNames + (i * 4)));
                    ushort ord = unchecked((ushort)Marshal.ReadInt16(modBase, (int)addrOrds + (i * 2)));
                    ulong funcEntryRva = addrFuncs + ((ulong)ord * 4);
                    if (nameRva == 0 || nameRva >= (uint)modSize || funcEntryRva + 4 > (ulong)modSize)
                    {
                        continue;
                    }

                    uint fnRva = unchecked((uint)Marshal.ReadInt32(modBase, (int)funcEntryRva));
                    // Skip forwarded exports pointing back inside the export directory
                    if (fnRva == 0 || (fnRva >= expRva && fnRva < expRva + expSize))
                    {
                        continue;
                    }

                    string? name = Marshal.PtrToStringAnsi(new IntPtr(modBase.ToInt64() + nameRva));
                    if (!string.IsNullOrEmpty(name))
                    {
                        list.Add((fnRva, name));
                    }
                }

                list.Sort((a, b) => a.Rva.CompareTo(b.Rva));
            }
            catch
            {
                list.Clear();
            }

            return list;
        }

        private static string ResolveModuleOffset(List<ProcessModule> modules, ulong addr)
        {
            if (addr == 0)
            {
                return "0x0";
            }

            foreach (var mod in modules)
            {
                ulong baseAddr = unchecked((ulong)mod.BaseAddress.ToInt64());
                ulong endAddr = baseAddr + unchecked((ulong)mod.ModuleMemorySize);
                if (addr >= baseAddr && addr < endAddr)
                {
                    return $"{mod.ModuleName}+0x{addr - baseAddr:X}";
                }
            }

            return $"0x{addr:X}";
        }
    }
}
