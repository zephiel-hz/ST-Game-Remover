using System;
using System.Collections.Generic;
using System.IO;

namespace SteamPluginManager
{
    internal static class DefenderExclusionHelper
    {
        public static string NormalizeFolderPath(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
                return string.Empty;

            string trimmed = folder.Trim();
            try
            {
                return Path.GetFullPath(trimmed).TrimEnd('\\', '/');
            }
            catch
            {
                return trimmed.TrimEnd('\\', '/');
            }
        }

        public static bool IsAdminAccessDeniedOutput(string? output)
        {
            if (string.IsNullOrWhiteSpace(output))
                return false;

            return output.Contains("Must be an administrator", StringComparison.OrdinalIgnoreCase)
                || output.Contains("Access is denied", StringComparison.OrdinalIgnoreCase)
                || output.TrimStart().StartsWith("N/A:", StringComparison.OrdinalIgnoreCase);
        }

        public static (HashSet<string> Paths, bool AccessDenied) ParseExclusionOutput(string? output)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(output))
                return (result, false);

            if (IsAdminAccessDeniedOutput(output))
                return (result, true);

            var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                string norm = NormalizeFolderPath(line);
                if (!string.IsNullOrEmpty(norm))
                    result.Add(norm);
            }

            return (result, false);
        }

        public static List<string> ComputeMissingFolders(IEnumerable<string> validFolders, ISet<string> knownExcluded)
        {
            var missing = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var folder in validFolders)
            {
                string norm = NormalizeFolderPath(folder);
                if (string.IsNullOrEmpty(norm) || !seen.Add(norm))
                    continue;

                if (!knownExcluded.Contains(norm))
                    missing.Add(norm);
            }

            return missing;
        }

        public static HashSet<string> ResolveKnownExclusions(
            ISet<string> currentExclusions,
            ISet<string> persistedExclusions,
            bool currentQuerySucceeded)
        {
            // A successful Defender query is authoritative. The local file is only a
            // fallback when Windows refuses access or the query fails, otherwise stale
            // entries could hide exclusions that were removed manually.
            return new HashSet<string>(
                currentQuerySucceeded ? currentExclusions : persistedExclusions,
                StringComparer.OrdinalIgnoreCase);
        }

        public static HashSet<string> LoadPersistedExclusions(string filePath)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(filePath))
                    return result;

                foreach (var line in File.ReadAllLines(filePath))
                {
                    string norm = NormalizeFolderPath(line);
                    if (!string.IsNullOrEmpty(norm))
                        result.Add(norm);
                }
            }
            catch { }
            return result;
        }

        public static void SavePersistedExclusions(string filePath, IEnumerable<string> paths)
        {
            try
            {
                string? dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                var unique = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in paths)
                {
                    string norm = NormalizeFolderPath(p);
                    if (!string.IsNullOrEmpty(norm))
                        unique.Add(norm);
                }

                File.WriteAllLines(filePath, unique);
            }
            catch { }
        }
    }
}
