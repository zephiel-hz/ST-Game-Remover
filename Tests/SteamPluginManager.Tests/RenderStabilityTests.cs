using System;
using System.IO;
using SteamPluginManager.Services.Diagnostics;
using Xunit;

namespace SteamPluginManager.Tests
{
    public class RenderStabilityTests
    {
        [Theory]
        [InlineData("MuMuPlayer Virtual Display Adapter", @"Root\MuMuPlayerIddDriver", true)]
        [InlineData("Parsec Virtual Display Adapter", null, true)]
        [InlineData("Unknown Adapter", @"ROOT\IndirectDisplay", false)]
        [InlineData("DisplayLink USB Device", null, true)]
        [InlineData("AMD Radeon(TM) Vega 8 Graphics", @"PCI\VEN_1002&DEV_15D8&SUBSYS_380117AA&REV_C2", false)]
        [InlineData(null, null, false)]
        [InlineData("", "", false)]
        public void IsVirtualDisplayAdapter_DetectsKnownVirtualAdapters(
            string? deviceString,
            string? deviceId,
            bool expected)
        {
            Assert.Equal(expected, RenderStabilityPolicy.IsVirtualDisplayAdapter(deviceString, deviceId));
        }

        [Fact]
        public void IsVirtualDisplayAdapter_DetectsIndirectDisplayWithSpace()
        {
            Assert.True(RenderStabilityPolicy.IsVirtualDisplayAdapter("Citrix Indirect Display Adapter", null));
            Assert.True(RenderStabilityPolicy.IsVirtualDisplayAdapter(null, @"ROOT\IddSampleDriver"));
        }

        [Fact]
        public void ResolvePolicy_DisablesProcessGpuWhenHardwareAccelerationDisabled()
        {
            var policy = RenderStabilityPolicy.ResolvePolicy(
                hardwareAccelerationEnabled: false,
                hasFallbackFlag: false,
                hasVirtualDisplayAdapter: false);

            Assert.True(policy.ProcessSoftwareOnly);
            Assert.True(policy.DesktopShellSoftwareOnly);
            Assert.Equal("UserDisabledHardwareAcceleration", policy.Reason);
        }

        [Fact]
        public void ResolvePolicy_DisablesProcessGpuWhenFallbackFlagExists()
        {
            var policy = RenderStabilityPolicy.ResolvePolicy(
                hardwareAccelerationEnabled: true,
                hasFallbackFlag: true,
                hasVirtualDisplayAdapter: true);

            Assert.True(policy.ProcessSoftwareOnly);
            Assert.True(policy.DesktopShellSoftwareOnly);
            Assert.Equal("AutoFallbackAfterUiFreeze", policy.Reason);
        }

        [Fact]
        public void ResolvePolicy_KeepsHardwareAccelerationWhenVirtualAdapterDetectedWithoutFallback()
        {
            var policy = RenderStabilityPolicy.ResolvePolicy(
                hardwareAccelerationEnabled: true,
                hasFallbackFlag: false,
                hasVirtualDisplayAdapter: true);

            Assert.False(policy.ProcessSoftwareOnly);
            Assert.False(policy.DesktopShellSoftwareOnly);
            Assert.Equal("HardwareDefaultWithVirtualAdapter", policy.Reason);
        }

        [Fact]
        public void ResolvePolicy_DefaultsToHardwareWhenCleanGpuAndEnabled()
        {
            var policy = RenderStabilityPolicy.ResolvePolicy(
                hardwareAccelerationEnabled: true,
                hasFallbackFlag: false,
                hasVirtualDisplayAdapter: false);

            Assert.False(policy.ProcessSoftwareOnly);
            Assert.False(policy.DesktopShellSoftwareOnly);
            Assert.Equal("HardwareDefault", policy.Reason);
        }

        [Fact]
        public void FallbackFlag_WriteHasAndClear_WorksWithTempPath()
        {
            string tempFlag = Path.Combine(
                Path.GetTempPath(),
                $"render_fallback_test_{Guid.NewGuid():N}",
                "d3d9_fallback.flag");

            try
            {
                Assert.False(RenderStabilityPolicy.HasFallbackFlag(tempFlag));

                RenderStabilityPolicy.WriteFallbackFlag("UiFreeze_8.2s_DashboardView", tempFlag);
                Assert.True(RenderStabilityPolicy.HasFallbackFlag(tempFlag));

                string contents = File.ReadAllText(tempFlag);
                Assert.Contains("UiFreeze_8.2s_DashboardView", contents);

                RenderStabilityPolicy.ClearFallbackFlag(tempFlag);
                Assert.False(RenderStabilityPolicy.HasFallbackFlag(tempFlag));
            }
            finally
            {
                try
                {
                    string? dir = Path.GetDirectoryName(tempFlag);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    {
                        Directory.Delete(dir, recursive: true);
                    }
                }
                catch { }
            }
        }

        [Theory]
        [InlineData("win32u.dll!NtUserMsgWaitForMultipleObjectsEx+0x14 <- combase.dll!CoWaitForMultipleHandles+0x90", false)]
        [InlineData("ntdll.dll!ZwWaitForSingleObject+0x14 <- wpfgfx_cor3.dll+0x42010", true)]
        [InlineData("d3d9.dll!Direct3DCreate9Ex+0x100 <- wpfgfx_cor3.dll+0x1200", true)]
        [InlineData("atiumd64.dll+0x1234", true)]
        [InlineData(null, false)]
        [InlineData("", false)]
        public void IsGraphicsPipelineStack_IdentifiesGraphicsStallsOnly(string? stackText, bool expected)
        {
            Assert.Equal(expected, RenderStabilityPolicy.IsGraphicsPipelineStack(stackText));
        }

        [Fact]
        public void IsGraphicsPipelineStack_MultiThreadReport_IgnoresIdleRenderAndDriverThreads()
        {
            const string report = """
                [2026-12-20 02:45:45] [UiFreezeWatchdog] UI thread stalled 6.0s! View=DashboardView, Policy=HardwareDefaultWithVirtualAdapter, ProcessRenderMode=Default, RenderTier=2
                  [UI TID=14480 Wait=UserRequest CPU=1.84s Start=dotnet.exe+0xB2B0] win32u.dll!NtUserMsgWaitForMultipleObjectsEx+0x14 <- combase.dll!CoWaitForMultipleHandles+0xC2
                  [Render TID=7320 Wait=UserRequest CPU=0.05s Start=wpfgfx_cor3.dll+0xB0D70] ntdll.dll!NtWaitForSingleObject+0x14 <- wpfgfx_cor3.dll!MilContent_DetachFromHwnd+0xC06
                  [WaitUser TID=9124 Wait=UserRequest CPU=0.02s Start=atiumd64.dll+0x1EAAB8] ntdll.dll!NtWaitForSingleObject+0x14 <- atiumd64.dll+0xA832F
                """;

            Assert.False(RenderStabilityPolicy.IsGraphicsPipelineStack(report));
        }
    }
}
