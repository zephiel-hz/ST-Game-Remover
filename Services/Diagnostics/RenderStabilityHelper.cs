using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace SteamPluginManager.Services.Diagnostics
{
    /// <summary>
    /// Detects virtual/indirect display adapters via Win32 EnumDisplayDevicesW
    /// and applies WPF process/window render mode policies safely before D3D9 init.
    /// </summary>
    public static class RenderStabilityHelper
    {
        private const int MaxEnumeratedAdapters = 64;
        private static readonly object _initLock = new();
        private static bool _initialized;

        public static RenderPolicyDecision CurrentPolicy { get; private set; } =
            new RenderPolicyDecision(false, false, "Uninitialized");

        public static string? DetectedVirtualAdapter { get; private set; }

        public static bool HasVirtualDisplayAdapter => !string.IsNullOrEmpty(DetectedVirtualAdapter);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICEW
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;
            public uint StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevicesW(
            string? lpDevice,
            uint iDevNum,
            ref DISPLAY_DEVICEW lpDisplayDevice,
            uint dwFlags);

        public static RenderPolicyDecision InitializeProcessRenderMode()
        {
            lock (_initLock)
            {
                if (_initialized)
                {
                    return CurrentPolicy;
                }

                DetectedVirtualAdapter = DetectVirtualDisplayAdapter();
                bool haEnabled = HardwareAccelerationPreferences.IsHardwareAccelerationEnabled();
                bool hasFallback = RenderStabilityPolicy.HasFallbackFlag();

                CurrentPolicy = RenderStabilityPolicy.ResolvePolicy(
                    hardwareAccelerationEnabled: haEnabled,
                    hasFallbackFlag: hasFallback,
                    hasVirtualDisplayAdapter: !string.IsNullOrEmpty(DetectedVirtualAdapter));

                if (CurrentPolicy.ProcessSoftwareOnly)
                {
                    RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                }

                _initialized = true;

                try
                {
                    Logger.Log(
                        $"[RenderStability] Policy={CurrentPolicy.Reason} " +
                        $"ProcessSoftwareOnly={CurrentPolicy.ProcessSoftwareOnly} " +
                        $"DesktopShellSoftwareOnly={CurrentPolicy.DesktopShellSoftwareOnly} " +
                        $"VirtualAdapter='{DetectedVirtualAdapter ?? "none"}'");
                }
                catch
                {
                    // Ignore logging failures during early startup
                }

                return CurrentPolicy;
            }
        }

        public static void ApplyDesktopWindowRenderMode(Window? window)
        {
            if (window == null)
            {
                return;
            }

            if (!_initialized)
            {
                InitializeProcessRenderMode();
            }

            if (!CurrentPolicy.DesktopShellSoftwareOnly)
            {
                return;
            }

            try
            {
                if (PresentationSource.FromVisual(window) is HwndSource hwndSource &&
                    hwndSource.CompositionTarget != null)
                {
                    hwndSource.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
                }
            }
            catch (Exception ex)
            {
                try
                {
                    Logger.Log($"[RenderStability] ApplyDesktopWindowRenderMode failed for {window.GetType().Name}: {ex.Message}");
                }
                catch { }
            }
        }

        private static string? DetectVirtualDisplayAdapter()
        {
            try
            {
                var foundNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var dd = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };

                for (uint i = 0; i < MaxEnumeratedAdapters && EnumDisplayDevicesW(null, i, ref dd, 0); i++)
                {
                    if (RenderStabilityPolicy.IsVirtualDisplayAdapter(dd.DeviceString, dd.DeviceID))
                    {
                        string label = !string.IsNullOrWhiteSpace(dd.DeviceString)
                            ? dd.DeviceString.Trim()
                            : (dd.DeviceID?.Trim() ?? "VirtualDisplay");
                        foundNames.Add(label);
                    }

                    dd.cb = Marshal.SizeOf<DISPLAY_DEVICEW>();
                }

                return foundNames.Count > 0 ? string.Join(", ", foundNames) : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
