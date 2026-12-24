using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace SteamPluginManager.Tests
{
    public class WindowsDefenderExclusionTests
    {
        [Fact]
        public void ParseExclusionOutput_DetectsNonAdminAccessDeniedMessage()
        {
            const string output = "N/A: Must be an administrator to view exclusions\r\n";

            var (paths, accessDenied) = DefenderExclusionHelper.ParseExclusionOutput(output);

            Assert.True(accessDenied);
            Assert.Empty(paths);
        }

        [Fact]
        public void ParseExclusionOutput_NormalizesTrailingSlashesCaseInsensitively()
        {
            const string output = "C:\\Users\\Test\\AppData\\Local\\Temp\\\r\nE:\\SteamLibrary/\r\n";

            var (paths, accessDenied) = DefenderExclusionHelper.ParseExclusionOutput(output);

            Assert.False(accessDenied);
            Assert.Contains("C:\\Users\\Test\\AppData\\Local\\Temp", paths);
            Assert.Contains("e:\\steamlibrary", paths);
        }

        [Fact]
        public void ComputeMissingFolders_ReturnsOnlyUnrecordedFolders()
        {
            var valid = new[]
            {
                @"C:\Program Files (x86)\Steam\",
                @"E:\SteamLibrary",
                @"C:\Users\Test\AppData\Local\Temp"
            };
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                @"c:\program files (x86)\steam",
                @"E:\SteamLibrary\"
            };
            // Normalize known set the same way persisted exclusions are loaded
            var normalizedKnown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var k in known)
                normalizedKnown.Add(DefenderExclusionHelper.NormalizeFolderPath(k));

            var missing = DefenderExclusionHelper.ComputeMissingFolders(valid, normalizedKnown);

            var single = Assert.Single(missing);
            Assert.Equal(@"C:\Users\Test\AppData\Local\Temp", single);
        }

        [Fact]
        public void PersistedExclusions_RoundTripsSafely()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"defender_excl_test_{Guid.NewGuid():N}.txt");
            try
            {
                DefenderExclusionHelper.SavePersistedExclusions(tempFile, new[]
                {
                    @"C:\Program Files (x86)\Steam\",
                    @"E:\SteamLibrary"
                });

                var loaded = DefenderExclusionHelper.LoadPersistedExclusions(tempFile);
                Assert.Contains(@"c:\program files (x86)\steam", loaded);
                Assert.Contains(@"e:\steamlibrary", loaded);
                Assert.Empty(DefenderExclusionHelper.ComputeMissingFolders(
                    new[] { @"C:\Program Files (x86)\Steam", @"E:\SteamLibrary\" },
                    loaded));
            }
            finally
            {
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            }
        }

        [Fact]
        public void ResolveKnownExclusions_UsesDefenderResultWhenCacheIsStale()
        {
            var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var persisted = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                DefenderExclusionHelper.NormalizeFolderPath(@"E:\SteamLibrary")
            };

            var known = DefenderExclusionHelper.ResolveKnownExclusions(current, persisted, currentQuerySucceeded: true);
            var missing = DefenderExclusionHelper.ComputeMissingFolders(new[] { @"E:\SteamLibrary" }, known);

            Assert.Single(missing);
        }

        [Fact]
        public void ResolveKnownExclusions_FallsBackToCacheWhenDefenderQueryFails()
        {
            var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var persisted = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                DefenderExclusionHelper.NormalizeFolderPath(@"E:\SteamLibrary")
            };

            var known = DefenderExclusionHelper.ResolveKnownExclusions(current, persisted, currentQuerySucceeded: false);

            Assert.Empty(DefenderExclusionHelper.ComputeMissingFolders(new[] { @"E:\SteamLibrary" }, known));
        }
    }
}
