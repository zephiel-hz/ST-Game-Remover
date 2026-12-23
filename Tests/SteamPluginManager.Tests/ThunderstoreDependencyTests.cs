using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SteamPluginManager.Services.API;

namespace SteamPluginManager.Tests;

public sealed class ThunderstoreDependencyTests : IDisposable
{
    private readonly string _tempDir;

    public ThunderstoreDependencyTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hz_ts_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    private static ThunderstorePackage MakePackage(
        string fullName,
        bool isDeprecated = false,
        params (string Version, string[] Deps)[] versions)
    {
        var parts = fullName.Split('-', 2);
        string owner = parts.Length == 2 ? parts[0] : "Author";
        string name = parts.Length == 2 ? parts[1] : fullName;

        return new ThunderstorePackage
        {
            Owner = owner,
            Name = name,
            FullName = fullName,
            IsDeprecated = isDeprecated,
            Versions = versions.Select(v => new ThunderstoreVersion
            {
                VersionNumber = v.Version,
                DownloadUrl = $"https://example.com/{fullName}/{v.Version}.zip",
                Dependencies = v.Deps.ToList()
            }).ToList()
        };
    }

    [Theory]
    [InlineData("BepInEx-BepInExPack-5.4.2100", "BepInEx-BepInExPack", "5.4.2100")]
    [InlineData("Author-MyMod-1.2.3-beta.1", "Author-MyMod", "1.2.3-beta.1")]
    [InlineData("Author-MyMod", "Author-MyMod", null)]
    public void ParseDependency_ExtractsFullNameAndMinimumVersion(
        string raw,
        string expectedFullName,
        string? expectedMinVersion)
    {
        var (fullName, minVersion) = ThunderstoreService.ParseDependency(raw);
        Assert.Equal(expectedFullName, fullName);
        Assert.Equal(expectedMinVersion, minVersion);
    }

    [Theory]
    [InlineData("1.2.3", "1.2.3", true)]
    [InlineData("1.3.0", "1.2.3", true)]
    [InlineData("1.2.2", "1.2.3", false)]
    [InlineData("v1.2.3.0", "1.2.3", true)]
    [InlineData("1.2.3-beta", "1.2.3", false)]
    [InlineData("1.2.3", "1.2.3-beta", true)]
    [InlineData("detected", "1.0.0", false)]
    [InlineData("detected", null, true)]
    [InlineData("", null, false)]
    public void MeetsMinimumVersion_EvaluatesSemVerAndDetectedVersions(
        string installed,
        string? requiredMin,
        bool expected)
    {
        Assert.Equal(expected, ThunderstoreService.MeetsMinimumVersion(installed, requiredMin));
    }

    [Fact]
    public void ResolveInstallPlan_InstallsMissingDirectAndTransitiveDependenciesFirst()
    {
        var pkgC = MakePackage("Author-DepC", false, ("1.0.0", Array.Empty<string>()));
        var pkgB = MakePackage("Author-DepB", false, ("2.1.0", new[] { "Author-DepC-1.0.0" }));
        var pkgA = MakePackage("Author-RootA", false, ("1.5.0", new[] { "Author-DepB-2.0.0" }));

        var plan = ThunderstoreService.ResolveInstallPlan(
            pkgA,
            new[] { pkgA, pkgB, pkgC },
            Array.Empty<InstalledModEntry>());

        Assert.Empty(plan.MissingDependencies);
        Assert.Equal(new[] { "Author-DepC", "Author-DepB", "Author-RootA" },
            plan.Steps.Select(s => s.Package.FullName).ToArray());
        Assert.Equal(new[] { true, true, false },
            plan.Steps.Select(s => s.IsDependency).ToArray());
    }

    [Fact]
    public void ResolveInstallPlan_SkipsSatisfiedTrackedAndPreExistingDependenciesEvenWhenNewerExists()
    {
        var depTracked = MakePackage("Author-LibTracked", false, ("2.0.0", Array.Empty<string>()), ("1.2.0", Array.Empty<string>()));
        var depPre = MakePackage("BepInEx-BepInExPack", false, ("5.4.2200", Array.Empty<string>()), ("5.4.2100", Array.Empty<string>()));
        var root = MakePackage("Author-Root", false, ("1.0.0", new[] { "Author-LibTracked-1.0.0", "BepInEx-BepInExPack-5.4.2100" }));

        var installed = new List<InstalledModEntry>
        {
            new() { FullName = "Author-LibTracked", Name = "LibTracked", Version = "1.2.0", IsEnabled = true },
            new() { FullName = "external:BepInEx", Name = "BepInEx (Pre-installed)", Version = "5.4.2100", IsEnabled = true, IsPreExisting = true }
        };

        var plan = ThunderstoreService.ResolveInstallPlan(root, new[] { root, depTracked, depPre }, installed);

        Assert.Empty(plan.MissingDependencies);
        Assert.Single(plan.Steps);
        Assert.Equal("Author-Root", plan.Steps[0].Package.FullName);
    }

    [Fact]
    public void ResolveInstallPlan_UpgradesOutdatedDependencyToMeetMinimumVersion()
    {
        var dep = MakePackage("Author-CoreLib", false, ("2.3.0", Array.Empty<string>()), ("1.4.0", Array.Empty<string>()));
        var root = MakePackage("Author-Root", false, ("1.0.0", new[] { "Author-CoreLib-2.0.0" }));

        var installed = new List<InstalledModEntry>
        {
            new() { FullName = "Author-CoreLib", Name = "CoreLib", Version = "1.4.0", IsEnabled = true }
        };

        var plan = ThunderstoreService.ResolveInstallPlan(root, new[] { root, dep }, installed);

        Assert.Empty(plan.MissingDependencies);
        Assert.Equal(2, plan.Steps.Count);
        Assert.Equal("Author-CoreLib", plan.Steps[0].Package.FullName);
        Assert.Equal("2.3.0", plan.Steps[0].Version.VersionNumber);
        Assert.Equal("1.4.0", plan.Steps[0].InstalledVersion);
        Assert.Equal("2.0.0", plan.Steps[0].RequiredMinVersion);
        Assert.Equal("Author-Root", plan.Steps[1].Package.FullName);
    }

    [Fact]
    public void ResolveInstallPlan_DiamondDependenciesUseHighestMinimumVersionAndUpgradeInstalledIntermediate()
    {
        var shared = MakePackage("Author-Shared", false, ("2.5.0", Array.Empty<string>()), ("1.0.0", Array.Empty<string>()));
        var branch = MakePackage("Author-Branch", false, ("1.0.0", new[] { "Author-Shared-2.0.0" }));
        var root = MakePackage("Author-Root", false, ("1.0.0", new[] { "Author-Shared-1.0.0", "Author-Branch-1.0.0" }));

        var installed = new List<InstalledModEntry>
        {
            new() { FullName = "Author-Shared", Name = "Shared", Version = "1.0.0", IsEnabled = true }
        };

        var plan = ThunderstoreService.ResolveInstallPlan(root, new[] { root, shared, branch }, installed);

        Assert.Empty(plan.MissingDependencies);
        var sharedStep = Assert.Single(plan.Steps, s => s.Package.FullName == "Author-Shared");
        Assert.Equal("2.5.0", sharedStep.Version.VersionNumber);
        Assert.Equal("2.0.0", sharedStep.RequiredMinVersion);
        int sharedIdx = plan.Steps.FindIndex(s => s.Package.FullName == "Author-Shared");
        int branchIdx = plan.Steps.FindIndex(s => s.Package.FullName == "Author-Branch");
        int rootIdx = plan.Steps.FindIndex(s => s.Package.FullName == "Author-Root");
        Assert.True(sharedIdx < branchIdx && branchIdx < rootIdx);
    }

    [Fact]
    public void ResolveInstallPlan_HandlesCyclesAndDeprecatedCatalogDependencies()
    {
        var depA = MakePackage("Author-CycleA", isDeprecated: true, ("1.0.0", new[] { "Author-CycleB-1.0.0" }));
        var depB = MakePackage("Author-CycleB", false, ("1.0.0", new[] { "Author-CycleA-1.0.0" }));
        var root = MakePackage("Author-Root", false, ("1.0.0", new[] { "Author-CycleA-1.0.0" }));

        var plan = ThunderstoreService.ResolveInstallPlan(
            root,
            new[] { root, depA, depB },
            Array.Empty<InstalledModEntry>());

        Assert.Empty(plan.MissingDependencies);
        Assert.Equal(3, plan.Steps.Count);
        Assert.Equal("Author-Root", plan.Steps[^1].Package.FullName);
    }

    [Fact]
    public void ResolveInstallPlan_ReportsMissingOrTooOldDependenciesAndEnablesDisabledSatisfiedDeps()
    {
        var tooOld = MakePackage("Author-OldLib", false, ("1.5.0", Array.Empty<string>()));
        var disabledOk = MakePackage("Author-DisabledOk", false, ("2.0.0", Array.Empty<string>()));
        var root = MakePackage("Author-Root", false, ("1.0.0", new[]
        {
            "Author-UnknownDep-1.0.0",
            "Author-OldLib-2.0.0",
            "Author-DisabledOk-1.5.0"
        }));

        var installed = new List<InstalledModEntry>
        {
            new() { FullName = "Author-DisabledOk", Name = "DisabledOk", Version = "2.0.0", IsEnabled = false }
        };

        var plan = ThunderstoreService.ResolveInstallPlan(root, new[] { root, tooOld, disabledOk }, installed);

        Assert.Equal(2, plan.MissingDependencies.Count);
        Assert.Contains(plan.MissingDependencies, m => m.Contains("Author-UnknownDep"));
        Assert.Contains(plan.MissingDependencies, m => m.Contains("OldLib") && m.Contains("2.0.0"));
        Assert.Equal(new[] { "Author-DisabledOk" }, plan.DependenciesToEnable);
        Assert.Single(plan.Steps);
        Assert.Equal("Author-Root", plan.Steps[0].Package.FullName);
    }

    [Fact]
    public async Task InstallPackageWithDependenciesAsync_InstallsUpgradesEnablesAndPreservesSharedFiles()
    {
        string sharedRel = Path.Combine("BepInEx", "plugins", "shared.dll");
        string staleRel = Path.Combine("BepInEx", "plugins", "old_only.dll");
        string disabledRel = Path.Combine("BepInEx", "plugins", "DisabledLib", "lib.dll");

        Directory.CreateDirectory(Path.Combine(_tempDir, "BepInEx", "plugins", "DisabledLib"));
        File.WriteAllText(Path.Combine(_tempDir, sharedRel), "shared");
        File.WriteAllText(Path.Combine(_tempDir, staleRel), "stale");
        File.WriteAllText(Path.Combine(_tempDir, disabledRel + ".disabled"), "disabled");

        string manifestJson = """
        [
          {
            "FullName": "Author-OutdatedDep",
            "Name": "OutdatedDep",
            "Version": "1.0.0",
            "IsEnabled": true,
            "Files": ["BepInEx\\plugins\\shared.dll", "BepInEx\\plugins\\old_only.dll"]
          },
          {
            "FullName": "Author-SharedHolder",
            "Name": "SharedHolder",
            "Version": "1.0.0",
            "IsEnabled": true,
            "Files": ["BepInEx\\plugins\\shared.dll"]
          },
          {
            "FullName": "Author-DisabledOk",
            "Name": "DisabledOk",
            "Version": "2.0.0",
            "IsEnabled": false,
            "Files": ["BepInEx\\plugins\\DisabledLib\\lib.dll.disabled"]
          }
        ]
        """;
        File.WriteAllText(Path.Combine(_tempDir, ".hz_mods.json"), manifestJson);

        var outdatedDep = MakePackage("Author-OutdatedDep", false, ("2.0.0", Array.Empty<string>()), ("1.0.0", Array.Empty<string>()));
        var sharedHolder = MakePackage("Author-SharedHolder", false, ("1.0.0", Array.Empty<string>()));
        var disabledOk = MakePackage("Author-DisabledOk", false, ("2.0.0", Array.Empty<string>()));
        var missingDep = MakePackage("Author-NewDep", false, ("1.1.0", Array.Empty<string>()));
        var root = MakePackage("Author-Root", false, ("1.0.0", new[]
        {
            "Author-OutdatedDep-2.0.0",
            "Author-SharedHolder-1.0.0",
            "Author-DisabledOk-1.5.0",
            "Author-NewDep-1.0.0"
        }));

        var installOrder = new List<string>();
        var statuses = new List<string>();
        var progressEvents = new List<ThunderstoreInstallProgress>();

        int count = await ThunderstoreService.InstallPackageWithDependenciesAsync(
            root,
            new[] { root, outdatedDep, sharedHolder, disabledOk, missingDep },
            _tempDir,
            precomputedPlan: null,
            status => statuses.Add(status),
            targetVersion: null,
            progressCallback: p => progressEvents.Add(p),
            (fullName, _, gameDir, _) =>
            {
                installOrder.Add(fullName);
                string rel = Path.Combine("BepInEx", "plugins", fullName, $"{fullName}.dll");
                string full = Path.Combine(gameDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, fullName);
                return Task.FromResult(new List<string> { rel });
            },
            CancellationToken.None);

        Assert.Equal(3, count);
        Assert.Equal(new[] { "Author-OutdatedDep", "Author-NewDep", "Author-Root" }, installOrder);
        Assert.Contains(statuses, s => s.Contains("Updating required mod") && s.Contains("OutdatedDep"));
        Assert.Contains(statuses, s => s.Contains("Installing required mod") && s.Contains("NewDep"));
        Assert.Contains(progressEvents, p => p.Stage == ThunderstoreInstallStage.Preparing);
        Assert.Contains(progressEvents, p => p.Stage == ThunderstoreInstallStage.Downloading && p.PackageName == "OutdatedDep" && p.StepIndex == 1 && p.TotalSteps == 3);
        Assert.Contains(progressEvents, p => p.Stage == ThunderstoreInstallStage.Applying && p.PackageName == "Root" && p.StepIndex == 3 && p.TotalSteps == 3);
        Assert.False(File.Exists(Path.Combine(_tempDir, staleRel)));
        Assert.True(File.Exists(Path.Combine(_tempDir, sharedRel)));
        Assert.True(File.Exists(Path.Combine(_tempDir, disabledRel)));

        var finalInstalled = ThunderstoreService.LoadInstalledMods(_tempDir);
        Assert.Equal("2.0.0", finalInstalled.Single(m => m.FullName == "Author-OutdatedDep").Version);
        Assert.True(finalInstalled.Single(m => m.FullName == "Author-DisabledOk").IsEnabled);
        Assert.Equal("1.1.0", finalInstalled.Single(m => m.FullName == "Author-NewDep").Version);
        Assert.Equal("1.0.0", finalInstalled.Single(m => m.FullName == "Author-Root").Version);
    }

    [Fact]
    public void ExtractArchiveToGameDir_ReportsProgressAndExtractsModFiles()
    {
        string zipPath = Path.Combine(_tempDir, "sample_mod.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var manifest = archive.CreateEntry("manifest.json");
            using (var w = new StreamWriter(manifest.Open()))
                w.Write("{}");

            var pluginDll = archive.CreateEntry("plugins/SampleMod.dll");
            using (var w = new StreamWriter(pluginDll.Open()))
                w.Write("dll");

            var cfg = archive.CreateEntry("config/sample.cfg");
            using (var w = new StreamWriter(cfg.Open()))
                w.Write("cfg");
        }

        var progressReports = new List<(int Done, int Total)>();
        var extracted = ThunderstoreService.ExtractArchiveToGameDir(
            zipPath,
            "Author-SampleMod",
            _tempDir,
            (done, total) => progressReports.Add((done, total)));

        Assert.Equal((0, 3), progressReports[0]);
        Assert.Equal((3, 3), progressReports[^1]);
        Assert.Contains(extracted, p => p.EndsWith(Path.Combine("BepInEx", "plugins", "SampleMod.dll"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(extracted, p => p.EndsWith(Path.Combine("BepInEx", "config", "sample.cfg"), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(extracted, p => p.EndsWith("manifest.json", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(512, "512 B")]
    [InlineData(2048, "2 KB")]
    [InlineData(1572864, "1.5 MB")]
    public void FormatByteSize_FormatsReadableUnits(long bytes, string expected)
    {
        Assert.Equal(expected, ThunderstoreService.FormatByteSize(bytes));
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1024, "1 KB/s")]
    [InlineData(2097152, "2.0 MB/s")]
    public void FormatTransferSpeed_FormatsSpeedOrEmptyWhenZero(double bytesPerSec, string expected)
    {
        Assert.Equal(expected, ThunderstoreService.FormatTransferSpeed(bytesPerSec));
    }
}
