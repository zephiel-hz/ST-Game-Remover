using System;
using System.IO;

namespace SteamPluginManager.Services.Diagnostics
{
    public readonly record struct RenderPolicyDecision(
        bool ProcessSoftwareOnly,
        bool DesktopShellSoftwareOnly,
        string Reason);

    /// <summary>
    /// Resolves WPF hardware vs software render policy for desktop and Big Picture windows,
    /// and manages persistence of the automatic UI-freeze software fallback flag.
    /// </summary>
    public static class RenderStabilityPolicy
    {
        private static readonly string[] VirtualDisplayMarkers =
        {
            "Virtual Display",
            "MuMuPlayer",
            "IddDriver",
            "IddSample",
            "Parsec Virtual",
            "Indirect Display",
            "Spacedesk",
            "DisplayLink",
            "Citrix Indirect"
        };

        private static readonly string[] GraphicsPipelineMarkers =
        {
            "wpfgfx_cor3",
            "d3d9",
            "atiumd",
            "aticfx",
            "amdihk",
            "dxgi",
            "d3d11",
            "nvd3dum"
        };

        public static bool IsGraphicsPipelineStack(string? stackText)
        {
            if (string.IsNullOrWhiteSpace(stackText))
            {
                return false;
            }

            // For multi-thread UiFreezeWatchdog reports, inspect ONLY the [UI ...] thread line.
            // Idle [Render] (wpfgfx_cor3.dll) and [WaitUser] (atiumd64.dll) worker threads are always present
            // and must not falsely trigger permanent CPU-only fallback.
            string target = stackText;
            var lines = stackText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                if (line.TrimStart().StartsWith("[UI ", StringComparison.Ordinal))
                {
                    target = line;
                    break;
                }
            }

            foreach (var marker in GraphicsPipelineMarkers)
            {
                if (target.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public static string DefaultFallbackFlagPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SteamPluginManager",
            "d3d9_fallback.flag");

        public static bool IsVirtualDisplayAdapter(string? deviceString, string? deviceId)
        {
            foreach (var marker in VirtualDisplayMarkers)
            {
                if ((!string.IsNullOrEmpty(deviceString) &&
                     deviceString.Contains(marker, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(deviceId) &&
                     deviceId.Contains(marker, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            return false;
        }

        public static RenderPolicyDecision ResolvePolicy(
            bool hardwareAccelerationEnabled,
            bool hasFallbackFlag,
            bool hasVirtualDisplayAdapter)
        {
            if (!hardwareAccelerationEnabled)
            {
                return new RenderPolicyDecision(
                    ProcessSoftwareOnly: true,
                    DesktopShellSoftwareOnly: true,
                    Reason: "UserDisabledHardwareAcceleration");
            }

            if (hasFallbackFlag)
            {
                return new RenderPolicyDecision(
                    ProcessSoftwareOnly: true,
                    DesktopShellSoftwareOnly: true,
                    Reason: "AutoFallbackAfterUiFreeze");
            }

            if (hasVirtualDisplayAdapter)
            {
                // Keep full GPU hardware acceleration unless the user disables it or a verified graphics-pipeline freeze occurs.
                return new RenderPolicyDecision(
                    ProcessSoftwareOnly: false,
                    DesktopShellSoftwareOnly: false,
                    Reason: "HardwareDefaultWithVirtualAdapter");
            }

            return new RenderPolicyDecision(
                ProcessSoftwareOnly: false,
                DesktopShellSoftwareOnly: false,
                Reason: "HardwareDefault");
        }

        public static bool HasFallbackFlag(string? flagPath = null)
        {
            try
            {
                string path = string.IsNullOrWhiteSpace(flagPath) ? DefaultFallbackFlagPath : flagPath;
                return File.Exists(path);
            }
            catch
            {
                return false;
            }
        }

        public static void WriteFallbackFlag(string reason, string? flagPath = null)
        {
            try
            {
                string path = string.IsNullOrWhiteSpace(flagPath) ? DefaultFallbackFlagPath : flagPath;
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string content = $"{DateTime.UtcNow:O} | {reason}{Environment.NewLine}";
                File.WriteAllText(path, content);
            }
            catch
            {
                // Best-effort diagnostic persistence; never fail caller
            }
        }

        public static void ClearFallbackFlag(string? flagPath = null)
        {
            try
            {
                string path = string.IsNullOrWhiteSpace(flagPath) ? DefaultFallbackFlagPath : flagPath;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Best-effort cleanup; never fail caller
            }
        }
    }
}
