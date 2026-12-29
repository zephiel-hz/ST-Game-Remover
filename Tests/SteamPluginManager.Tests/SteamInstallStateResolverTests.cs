using SteamPluginManager.Services.Steam;

namespace SteamPluginManager.Tests;

public class SteamInstallStateResolverTests
{
    [Fact]
    public void Resolve_RegistryUpdatingBeforeAcfExists_ReturnsDownloading()
    {
        var state = SteamInstallStateResolver.Resolve(
            regInstalled: false,
            regUpdating: true,
            acfStateFlags: 0,
            hasInstallFolder: false,
            hasDownloadingFolder: false);

        Assert.Equal(SteamAppState.Downloading, state);
    }

    [Theory]
    [InlineData(SteamInstallStateResolver.StateUpdateStarted)]
    [InlineData(SteamInstallStateResolver.StateUpdateRunning)]
    [InlineData(SteamInstallStateResolver.StateStaging)]
    public void Resolve_ActiveAcfStateFlags_ReturnsDownloading(int flags)
    {
        var state = SteamInstallStateResolver.Resolve(
            regInstalled: false,
            regUpdating: false,
            acfStateFlags: flags,
            hasInstallFolder: false,
            hasDownloadingFolder: false);

        Assert.Equal(SteamAppState.Downloading, state);
    }

    [Fact]
    public void Resolve_PausedAndNotFullyInstalled_ReturnsPaused()
    {
        var state = SteamInstallStateResolver.Resolve(
            regInstalled: false,
            regUpdating: false,
            acfStateFlags: SteamInstallStateResolver.StateUpdatePaused | SteamInstallStateResolver.StateUpdateStarted,
            hasInstallFolder: false,
            hasDownloadingFolder: true);

        Assert.Equal(SteamAppState.Paused, state);
    }

    [Fact]
    public void Resolve_ValidatingFlagSet_ReturnsValidating()
    {
        var state = SteamInstallStateResolver.Resolve(
            regInstalled: true,
            regUpdating: true,
            acfStateFlags: SteamInstallStateResolver.StateInstalled | SteamInstallStateResolver.StateValidating,
            hasInstallFolder: true,
            hasDownloadingFolder: false);

        Assert.Equal(SteamAppState.Validating, state);
    }

    [Fact]
    public void Resolve_InstalledFlagWithFolder_ReturnsInstalled()
    {
        var state = SteamInstallStateResolver.Resolve(
            regInstalled: false,
            regUpdating: false,
            acfStateFlags: SteamInstallStateResolver.StateInstalled,
            hasInstallFolder: true,
            hasDownloadingFolder: false);

        Assert.Equal(SteamAppState.Installed, state);
    }

    [Fact]
    public void Resolve_InstalledFlagWithoutFolder_ReturnsNotInstalled()
    {
        var state = SteamInstallStateResolver.Resolve(
            regInstalled: true,
            regUpdating: false,
            acfStateFlags: SteamInstallStateResolver.StateInstalled,
            hasInstallFolder: false,
            hasDownloadingFolder: false);

        Assert.Equal(SteamAppState.NotInstalled, state);
    }

    [Fact]
    public void Resolve_InstalledGameUpdatingViaRegistry_ReturnsDownloading()
    {
        var state = SteamInstallStateResolver.Resolve(
            regInstalled: true,
            regUpdating: true,
            acfStateFlags: SteamInstallStateResolver.StateInstalled,
            hasInstallFolder: true,
            hasDownloadingFolder: false);

        Assert.Equal(SteamAppState.Downloading, state);
    }

    [Fact]
    public void Resolve_DownloadingFolderWithoutAcf_ReturnsDownloading()
    {
        var state = SteamInstallStateResolver.Resolve(
            regInstalled: false,
            regUpdating: false,
            acfStateFlags: 0,
            hasInstallFolder: false,
            hasDownloadingFolder: true);

        Assert.Equal(SteamAppState.Downloading, state);
    }

    [Fact]
    public void Resolve_InstalledGameWithStaleDownloadingFolderAndNoUpdateFlags_ReturnsInstalled()
    {
        var state = SteamInstallStateResolver.Resolve(
            regInstalled: true,
            regUpdating: false,
            acfStateFlags: SteamInstallStateResolver.StateInstalled | 32,
            hasInstallFolder: true,
            hasDownloadingFolder: true);

        Assert.Equal(SteamAppState.Installed, state);
    }

    [Fact]
    public void Resolve_AllClear_ReturnsNotInstalled()
    {
        var state = SteamInstallStateResolver.Resolve(
            regInstalled: false,
            regUpdating: false,
            acfStateFlags: 0,
            hasInstallFolder: false,
            hasDownloadingFolder: false);

        Assert.Equal(SteamAppState.NotInstalled, state);
    }

    [Fact]
    public void IsAppRunningFromFlags_DetectsPerAppFlagGlobalIdAndParentApp()
    {
        Assert.True(SteamInstallStateResolver.IsAppRunningFromFlags(regRunning: true, globalRunningAppId: 0, appId: 524220));
        Assert.True(SteamInstallStateResolver.IsAppRunningFromFlags(regRunning: false, globalRunningAppId: 524220, appId: 524220));
        Assert.True(SteamInstallStateResolver.IsAppRunningFromFlags(regRunning: false, globalRunningAppId: 1938090, appId: 2519060, parentAppId: 1938090));
        Assert.False(SteamInstallStateResolver.IsAppRunningFromFlags(regRunning: false, globalRunningAppId: 730, appId: 524220, parentAppId: 1938090));
    }
}
