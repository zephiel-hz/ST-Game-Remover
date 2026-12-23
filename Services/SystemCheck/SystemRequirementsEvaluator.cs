using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace SteamPluginManager.Services.SystemCheck
{
    public enum RequirementStatus
    {
        Pass,
        Warning,
        Fail,
        Unknown
    }

    public sealed record UserSystemSpecs(
        string CpuName,
        int CpuCores,
        int CpuThreads,
        int CpuMaxClockMhz,
        double RamGb,
        string GpuName,
        double GpuVramGb,
        IReadOnlyList<string> AllGpus,
        string OsName,
        int OsMajorVersion,
        bool Is64BitOs,
        double BestDriveFreeGb,
        string BestDriveLetter)
    {
        public int RoundedRamGb => RamGb <= 0 ? 0 : (int)Math.Round(RamGb, MidpointRounding.AwayFromZero);

        public string FormatCompactSummary()
        {
            var parts = new List<string>(4);
            if (!string.IsNullOrWhiteSpace(CpuName))
                parts.Add(ShortenCpuName(CpuName));
            if (!string.IsNullOrWhiteSpace(GpuName))
            {
                string gpuShort = ShortenGpuName(GpuName);
                parts.Add(GpuVramGb >= 0.5 ? $"{gpuShort} ({GpuVramGb:0.#} GB)" : gpuShort);
            }
            if (RoundedRamGb > 0)
                parts.Add($"{RoundedRamGb} GB RAM");
            if (BestDriveFreeGb > 0)
            {
                string driveTag = string.IsNullOrWhiteSpace(BestDriveLetter) ? string.Empty : $" ({BestDriveLetter.TrimEnd('\\')})";
                parts.Add($"{BestDriveFreeGb:0} GB free{driveTag}");
            }
            return parts.Count > 0 ? string.Join(" · ", parts) : "Hardware detection unavailable";
        }

        internal static string ShortenCpuName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = Regex.Replace(raw, @"\(R\)|\(TM\)|CPU|Processor|@\s*[\d.]+\s*[GM]Hz|with Radeon.*$", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\b\d+-Core\b", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\b\d+(?:th|st|nd|rd)\s+Gen\s+", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s{2,}", " ").Trim();
            return s.Length > 34 ? s[..34].TrimEnd() : s;
        }

        internal static string ShortenGpuName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = Regex.Replace(raw, @"\(R\)|\(TM\)|Laptop GPU", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bNVIDIA\s+GeForce\s+", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bAMD\s+Radeon\s+", "Radeon ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bIntel\s+", "Intel ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s{2,}", " ").Trim();
            return s.Length > 32 ? s[..32].TrimEnd() : s;
        }
    }

    public sealed record ParsedRequirements(
        string? Os,
        string? Cpu,
        string? Memory,
        string? Graphics,
        string? Storage,
        string? DirectX,
        string? AdditionalNotes,
        bool Requires64Bit,
        string FormattedRawText)
    {
        public bool HasStructuredFields =>
            !string.IsNullOrWhiteSpace(Os) ||
            !string.IsNullOrWhiteSpace(Cpu) ||
            !string.IsNullOrWhiteSpace(Memory) ||
            !string.IsNullOrWhiteSpace(Graphics) ||
            !string.IsNullOrWhiteSpace(Storage) ||
            !string.IsNullOrWhiteSpace(DirectX);
    }

    public sealed record ComponentCheckResult(
        string Component,
        string RequiredText,
        string UserSpecText,
        RequirementStatus Status,
        string Summary);

    public sealed record RequirementTierEvaluation(
        RequirementStatus OverallStatus,
        string Headline,
        IReadOnlyList<ComponentCheckResult> Components,
        string? AdditionalNotes,
        string FormattedRawText,
        bool HasRequirements);

    public sealed record GameCompatibilityReport(
        RequirementTierEvaluation Minimum,
        RequirementTierEvaluation Recommended,
        RequirementStatus OverallStatus,
        string OverallBadgeText,
        string OverallDetailText,
        UserSystemSpecs UserSpecs);

    public static partial class SystemRequirementsEvaluator
    {
        private static readonly Regex FieldHeaderRegex = new(
            @"(?:^|\n|\s+)(?=(?:OS\s*\*?|Operating System|Processor|CPU|Memory|RAM|Graphics|GPU|Video Card|Video|DirectX|Network|Storage|Hard Drive|Hard Disk Space|Disk Space|Sound Card|Additional Notes|VR Support)\s*:)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex KeyValueLineRegex = new(
            @"^\s*(OS\s*\*?|Operating System|Processor|CPU|Memory|RAM|Graphics|GPU|Video Card|Video|DirectX|Network|Storage|Hard Drive|Hard Disk Space|Disk Space|Sound Card|Additional Notes|VR Support)\s*:\s*(.+)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex AlternativeSplitRegex = new(
            @"\s*(?:/|\||;|\bor\b|\bequivalent\b)\s*",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string CleanAndFormatRequirements(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            string text = raw;
            text = Regex.Replace(text, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"</(?:li|p|div|tr)>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<[^>]+>", string.Empty);
            text = WebUtility.HtmlDecode(text);
            text = text.Replace("\r\n", "\n").Replace('\r', '\n');
            text = Regex.Replace(text, @"^(?:Minimum|Recommended)\s*:\s*", "", RegexOptions.IgnoreCase | RegexOptions.Multiline);

            var rawLines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var formatted = new List<string>();
            foreach (var rawLine in rawLines)
            {
                string compact = Regex.Replace(rawLine, @"[ \t]+", " ").Trim();
                if (string.IsNullOrWhiteSpace(compact))
                    continue;

                var segments = FieldHeaderRegex.Split(compact);
                foreach (var seg in segments)
                {
                    string cleanSeg = seg.Trim().TrimStart('•', '-', '*').Trim();
                    if (!string.IsNullOrWhiteSpace(cleanSeg))
                        formatted.Add(cleanSeg);
                }
            }

            return string.Join("\n", formatted);
        }

        public static ParsedRequirements ParseRequirements(string? raw)
        {
            string formatted = CleanAndFormatRequirements(raw);
            if (string.IsNullOrWhiteSpace(formatted))
                return new ParsedRequirements(null, null, null, null, null, null, null, false, string.Empty);

            string? os = null, cpu = null, mem = null, gpu = null, storage = null, dx = null;
            var notes = new List<string>();
            bool requires64Bit = formatted.Contains("64-bit", StringComparison.OrdinalIgnoreCase) ||
                                 formatted.Contains("64 bit", StringComparison.OrdinalIgnoreCase) ||
                                 formatted.Contains("x64", StringComparison.OrdinalIgnoreCase);

            foreach (var line in formatted.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Regex.IsMatch(line, @"^Requires a 64-bit processor", RegexOptions.IgnoreCase))
                {
                    requires64Bit = true;
                    continue;
                }

                var m = KeyValueLineRegex.Match(line);
                if (!m.Success)
                {
                    notes.Add(line);
                    continue;
                }

                string key = m.Groups[1].Value.Trim().ToLowerInvariant().TrimEnd('*').Trim();
                string val = m.Groups[2].Value.Trim();
                if (string.IsNullOrWhiteSpace(val))
                    continue;

                switch (key)
                {
                    case "os":
                    case "operating system":
                        os = os == null ? val : $"{os}; {val}";
                        break;
                    case "processor":
                    case "cpu":
                        cpu = cpu == null ? val : $"{cpu}; {val}";
                        break;
                    case "memory":
                    case "ram":
                        mem = mem == null ? val : $"{mem}; {val}";
                        break;
                    case "graphics":
                    case "gpu":
                    case "video card":
                    case "video":
                        gpu = gpu == null ? val : $"{gpu}; {val}";
                        break;
                    case "storage":
                    case "hard drive":
                    case "hard disk space":
                    case "disk space":
                        storage = storage == null ? val : $"{storage}; {val}";
                        break;
                    case "directx":
                        dx = dx == null ? val : $"{dx}; {val}";
                        break;
                    case "additional notes":
                        notes.Add(val);
                        break;
                    case "network":
                    case "sound card":
                    case "vr support":
                        notes.Add($"{m.Groups[1].Value.Trim()}: {val}");
                        break;
                }
            }

            string? notesJoined = notes.Count > 0 ? string.Join(" · ", notes) : null;
            return new ParsedRequirements(os, cpu, mem, gpu, storage, dx, notesJoined, requires64Bit, formatted);
        }

        public static GameCompatibilityReport Evaluate(string? minReqRaw, string? recReqRaw, UserSystemSpecs userSpecs)
        {
            var minEval = EvaluateTier(minReqRaw, userSpecs, isRecommended: false);
            var recEval = EvaluateTier(recReqRaw, userSpecs, isRecommended: true);

            RequirementStatus overall;
            string badge;
            string detail;

            if (recEval.HasRequirements && recEval.OverallStatus == RequirementStatus.Pass)
            {
                overall = RequirementStatus.Pass;
                badge = "RECOMMENDED";
                detail = "Meets or exceeds recommended specs";
            }
            else if (minEval.HasRequirements && minEval.OverallStatus == RequirementStatus.Pass)
            {
                overall = RequirementStatus.Pass;
                badge = "PLAYABLE (MIN)";
                detail = recEval.HasRequirements
                    ? "Meets minimum requirements; recommended specs not fully met"
                    : "Meets minimum requirements";
            }
            else if (minEval.OverallStatus == RequirementStatus.Warning ||
                     (!minEval.HasRequirements && recEval.OverallStatus == RequirementStatus.Warning))
            {
                overall = RequirementStatus.Warning;
                badge = "BORDERLINE";
                detail = "Close to minimum requirements or component could not be verified automatically";
            }
            else if (minEval.OverallStatus == RequirementStatus.Fail)
            {
                overall = RequirementStatus.Fail;
                badge = "BELOW MIN";
                detail = BuildBottleneckSummary(minEval);
            }
            else if (recEval.HasRequirements && recEval.OverallStatus == RequirementStatus.Fail)
            {
                overall = RequirementStatus.Warning;
                badge = "BORDERLINE";
                detail = "Only recommended specs listed and one or more components are below recommended";
            }
            else
            {
                overall = RequirementStatus.Unknown;
                badge = "SPECS UNKNOWN";
                detail = "No comparable system requirements available";
            }

            return new GameCompatibilityReport(minEval, recEval, overall, badge, detail, userSpecs);
        }

        private static string BuildBottleneckSummary(RequirementTierEvaluation tier)
        {
            var fails = tier.Components.Where(c => c.Status == RequirementStatus.Fail).Select(c => c.Component).ToList();
            if (fails.Count == 0)
                return "Does not meet minimum requirements";
            return $"Below minimum: {string.Join(", ", fails)}";
        }

        public static RequirementTierEvaluation EvaluateTier(string? rawReq, UserSystemSpecs userSpecs, bool isRecommended)
        {
            var parsed = ParseRequirements(rawReq);
            if (string.IsNullOrWhiteSpace(parsed.FormattedRawText))
            {
                return new RequirementTierEvaluation(
                    RequirementStatus.Unknown,
                    isRecommended ? "No recommended requirements available" : "No minimum requirements available",
                    Array.Empty<ComponentCheckResult>(),
                    null,
                    string.Empty,
                    HasRequirements: false);
            }

            var results = new List<ComponentCheckResult>();
            if (!string.IsNullOrWhiteSpace(parsed.Cpu))
                results.Add(EvaluateCpu(parsed.Cpu, userSpecs));
            if (!string.IsNullOrWhiteSpace(parsed.Graphics))
                results.Add(EvaluateGpu(parsed.Graphics, userSpecs));
            if (!string.IsNullOrWhiteSpace(parsed.Memory))
                results.Add(EvaluateRam(parsed.Memory, userSpecs));
            if (!string.IsNullOrWhiteSpace(parsed.Storage))
                results.Add(EvaluateStorage(parsed.Storage, userSpecs));
            if (!string.IsNullOrWhiteSpace(parsed.Os))
                results.Add(EvaluateOs(parsed.Os, parsed.Requires64Bit, userSpecs));

            RequirementStatus status;
            if (results.Any(r => r.Status == RequirementStatus.Fail))
                status = RequirementStatus.Fail;
            else if (results.Any(r => r.Status == RequirementStatus.Warning))
                status = RequirementStatus.Warning;
            else if (results.Any(r => r.Status == RequirementStatus.Pass))
                status = RequirementStatus.Pass;
            else
                status = RequirementStatus.Unknown;

            string headline = status switch
            {
                RequirementStatus.Pass => isRecommended ? "Meets recommended specs" : "Meets minimum specs",
                RequirementStatus.Warning => isRecommended ? "Borderline / unverified for recommended" : "Borderline / check warnings",
                RequirementStatus.Fail => isRecommended ? "Below recommended specs" : "Does not meet minimum specs",
                _ => "Could not parse component specs automatically"
            };

            return new RequirementTierEvaluation(
                status,
                headline,
                results,
                parsed.AdditionalNotes,
                parsed.FormattedRawText,
                HasRequirements: true);
        }

        private static ComponentCheckResult EvaluateRam(string requiredText, UserSystemSpecs user)
        {
            string userDisplay = user.RoundedRamGb > 0 ? $"{user.RoundedRamGb} GB" : "Unknown";
            double? reqGb = ExtractMaxStorageOrRamGb(requiredText, allowTb: false);
            if (reqGb == null)
                return new ComponentCheckResult("RAM", requiredText, userDisplay, RequirementStatus.Warning, "Could not parse RAM size");
            if (user.RoundedRamGb <= 0)
                return new ComponentCheckResult("RAM", requiredText, userDisplay, RequirementStatus.Warning, "Local RAM unknown");

            double actual = user.RoundedRamGb;
            if (actual >= reqGb.Value)
                return new ComponentCheckResult("RAM", requiredText, userDisplay, RequirementStatus.Pass, $"{actual:0.#} GB >= {reqGb.Value:0.#} GB");
            if (actual >= reqGb.Value * 0.85)
                return new ComponentCheckResult("RAM", requiredText, userDisplay, RequirementStatus.Warning, $"{actual:0.#} GB is close to {reqGb.Value:0.#} GB");
            return new ComponentCheckResult("RAM", requiredText, userDisplay, RequirementStatus.Fail, $"{actual:0.#} GB < {reqGb.Value:0.#} GB required");
        }

        private static ComponentCheckResult EvaluateStorage(string requiredText, UserSystemSpecs user)
        {
            string driveTag = string.IsNullOrWhiteSpace(user.BestDriveLetter) ? string.Empty : $" ({user.BestDriveLetter.TrimEnd('\\')})";
            string userDisplay = user.BestDriveFreeGb > 0 ? $"{user.BestDriveFreeGb:0.#} GB free{driveTag}" : "Unknown";
            double? reqGb = ExtractMaxStorageOrRamGb(requiredText, allowTb: true);
            if (reqGb == null)
                return new ComponentCheckResult("Storage", requiredText, userDisplay, RequirementStatus.Warning, "Could not parse disk space");
            if (user.BestDriveFreeGb <= 0)
                return new ComponentCheckResult("Storage", requiredText, userDisplay, RequirementStatus.Warning, "Free disk space unknown");

            if (user.BestDriveFreeGb >= reqGb.Value)
                return new ComponentCheckResult("Storage", requiredText, userDisplay, RequirementStatus.Pass, $"{user.BestDriveFreeGb:0} GB free >= {reqGb.Value:0.#} GB");
            if (user.BestDriveFreeGb >= reqGb.Value * 0.90)
                return new ComponentCheckResult("Storage", requiredText, userDisplay, RequirementStatus.Warning, $"{user.BestDriveFreeGb:0} GB free (tight vs {reqGb.Value:0.#} GB)");
            return new ComponentCheckResult("Storage", requiredText, userDisplay, RequirementStatus.Fail, $"{user.BestDriveFreeGb:0} GB free < {reqGb.Value:0.#} GB needed");
        }

        private static ComponentCheckResult EvaluateOs(string requiredText, bool parsed64Bit, UserSystemSpecs user)
        {
            string userDisplay = string.IsNullOrWhiteSpace(user.OsName) ? $"Windows {user.OsMajorVersion}" : ShortenOsName(user.OsName);
            bool req64 = parsed64Bit ||
                         requiredText.Contains("64-bit", StringComparison.OrdinalIgnoreCase) ||
                         requiredText.Contains("64 bit", StringComparison.OrdinalIgnoreCase) ||
                         requiredText.Contains("x64", StringComparison.OrdinalIgnoreCase);

            if (req64 && !user.Is64BitOs)
                return new ComponentCheckResult("OS", requiredText, userDisplay, RequirementStatus.Fail, "Requires 64-bit OS");

            int? minWinVer = ExtractMinWindowsVersion(requiredText);
            if (minWinVer == null)
            {
                bool mentionsWindows = requiredText.Contains("windows", StringComparison.OrdinalIgnoreCase) ||
                                       requiredText.Contains("win", StringComparison.OrdinalIgnoreCase);
                if (mentionsWindows && user.OsMajorVersion >= 7)
                    return new ComponentCheckResult("OS", requiredText, userDisplay, RequirementStatus.Pass, "Windows compatible");
                return new ComponentCheckResult("OS", requiredText, userDisplay, RequirementStatus.Warning, "OS requirement unspecified");
            }

            if (user.OsMajorVersion <= 0)
                return new ComponentCheckResult("OS", requiredText, userDisplay, RequirementStatus.Warning, "Could not detect OS version");

            if (user.OsMajorVersion >= minWinVer.Value)
                return new ComponentCheckResult("OS", requiredText, userDisplay, RequirementStatus.Pass, $"Windows {user.OsMajorVersion} >= Windows {minWinVer.Value}");

            return new ComponentCheckResult("OS", requiredText, userDisplay, RequirementStatus.Fail, $"Needs Windows {minWinVer.Value} or newer");
        }

        private static ComponentCheckResult EvaluateCpu(string requiredText, UserSystemSpecs user)
        {
            string userDisplay = string.IsNullOrWhiteSpace(user.CpuName) ? "Unknown CPU" : UserSystemSpecs.ShortenCpuName(user.CpuName);
            if (string.IsNullOrWhiteSpace(user.CpuName) && user.CpuMaxClockMhz <= 0)
                return new ComponentCheckResult("CPU", requiredText, userDisplay, RequirementStatus.Warning, "Local CPU unrecognized — check manually");

            double userScore = EstimateCpuScore(user.CpuName, user.CpuCores, user.CpuMaxClockMhz / 1000.0);

            if (userScore <= 0)
                return new ComponentCheckResult("CPU", requiredText, userDisplay, RequirementStatus.Warning, "Local CPU unrecognized — check manually");

            double? reqScore = EstimateLowestCandidateCpuScore(requiredText);
            if (reqScore == null || reqScore.Value <= 0)
                return new ComponentCheckResult("CPU", requiredText, userDisplay, RequirementStatus.Warning, "Required CPU unrecognized — check manually");

            double ratio = userScore / reqScore.Value;
            if (ratio >= 0.92)
                return new ComponentCheckResult("CPU", requiredText, userDisplay, RequirementStatus.Pass, ratio >= 1.25 ? "Exceeds CPU requirement" : "Meets CPU requirement");
            if (ratio >= 0.75)
                return new ComponentCheckResult("CPU", requiredText, userDisplay, RequirementStatus.Warning, "Slightly below listed CPU tier");
            return new ComponentCheckResult("CPU", requiredText, userDisplay, RequirementStatus.Fail, "CPU below minimum tier");
        }

        private static ComponentCheckResult EvaluateGpu(string requiredText, UserSystemSpecs user)
        {
            string gpuShort = string.IsNullOrWhiteSpace(user.GpuName) ? "Unknown GPU" : UserSystemSpecs.ShortenGpuName(user.GpuName);
            string userDisplay = user.GpuVramGb >= 0.5 ? $"{gpuShort} ({user.GpuVramGb:0.#} GB)" : gpuShort;

            double? explicitVramGb = ExtractExplicitVramGb(requiredText);
            double? reqScore = EstimateLowestCandidateGpuScore(requiredText);

            if (reqScore == null || reqScore.Value <= 0)
            {
                if (IsGenericGpuRequirement(requiredText))
                {
                    if (explicitVramGb.HasValue && user.GpuVramGb > 0)
                    {
                        if (user.GpuVramGb + 0.25 >= explicitVramGb.Value)
                            return new ComponentCheckResult("GPU", requiredText, userDisplay, RequirementStatus.Pass, $"{user.GpuVramGb:0.#} GB VRAM >= {explicitVramGb.Value:0.#} GB");
                        return new ComponentCheckResult("GPU", requiredText, userDisplay, RequirementStatus.Fail, $"{user.GpuVramGb:0.#} GB VRAM < {explicitVramGb.Value:0.#} GB");
                    }
                    if (!string.IsNullOrWhiteSpace(user.GpuName))
                        return new ComponentCheckResult("GPU", requiredText, userDisplay, RequirementStatus.Pass, "Compatible DirectX GPU detected");
                }
                return new ComponentCheckResult("GPU", requiredText, userDisplay, RequirementStatus.Warning, "Required GPU unrecognized — check manually");
            }

            double userScore = EstimateGpuScore(user.GpuName);
            if (userScore <= 0)
                return new ComponentCheckResult("GPU", requiredText, userDisplay, RequirementStatus.Warning, "Local GPU unrecognized — check manually");

            double ratio = userScore / reqScore.Value;
            RequirementStatus scoreStatus = ratio >= 0.95
                ? RequirementStatus.Pass
                : (ratio >= 0.78 ? RequirementStatus.Warning : RequirementStatus.Fail);

            if (explicitVramGb.HasValue && user.GpuVramGb > 0)
            {
                if (user.GpuVramGb < explicitVramGb.Value * 0.6)
                    return new ComponentCheckResult("GPU", requiredText, userDisplay, RequirementStatus.Fail, $"VRAM {user.GpuVramGb:0.#} GB < {explicitVramGb.Value:0.#} GB needed");

                if (user.GpuVramGb + 0.5 < explicitVramGb.Value && scoreStatus == RequirementStatus.Pass)
                    return new ComponentCheckResult("GPU", requiredText, userDisplay, RequirementStatus.Warning, $"GPU fast enough, but VRAM {user.GpuVramGb:0.#} GB < {explicitVramGb.Value:0.#} GB");
            }

            string summary = scoreStatus switch
            {
                RequirementStatus.Pass => ratio >= 1.25 ? "Exceeds GPU requirement" : "Meets GPU requirement",
                RequirementStatus.Warning => "Borderline GPU tier",
                _ => "GPU below minimum tier"
            };
            return new ComponentCheckResult("GPU", requiredText, userDisplay, scoreStatus, summary);
        }

        private static string ShortenOsName(string osName)
        {
            string s = Regex.Replace(osName, @"Microsoft\s+", "", RegexOptions.IgnoreCase).Trim();
            return s.Length > 28 ? s[..28].TrimEnd() : s;
        }

        private static double? ExtractMaxStorageOrRamGb(string text, bool allowTb)
        {
            double? best = null;
            foreach (Match m in Regex.Matches(text, @"(\d+(?:\.\d+)?)\s*(TB|GB|MB)\b", RegexOptions.IgnoreCase))
            {
                if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
                    continue;
                string unit = m.Groups[2].Value.ToUpperInvariant();
                double gb = unit switch
                {
                    "TB" when allowTb => val * 1024.0,
                    "TB" => val * 1024.0,
                    "GB" => val,
                    "MB" => val / 1024.0,
                    _ => 0
                };
                if (gb > 0 && (best == null || gb > best.Value))
                    best = gb;
            }
            return best;
        }

        private static int? ExtractMinWindowsVersion(string text)
        {
            int? minVer = null;
            foreach (Match m in Regex.Matches(text, @"\b(?:windows|win)\s*(11|10|8\.1|8|7|vista|xp)\b", RegexOptions.IgnoreCase))
            {
                string verStr = m.Groups[1].Value.ToLowerInvariant();
                int v = verStr switch
                {
                    "11" => 11,
                    "10" => 10,
                    "8.1" or "8" => 8,
                    "7" => 7,
                    "vista" => 6,
                    "xp" => 5,
                    _ => 0
                };
                if (v > 0 && (minVer == null || v < minVer.Value))
                    minVer = v;
            }
            return minVer;
        }

        internal static double? ExtractExplicitVramGb(string text)
        {
            double? minReqVram = null;
            foreach (Match m in Regex.Matches(text, @"(\d+(?:\.\d+)?)\s*(GB|MB)\b(?:\s*(?:VRAM|Video\s*(?:Memory|RAM)|dedicated))?", RegexOptions.IgnoreCase))
            {
                if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
                    continue;
                double gb = m.Groups[2].Value.Equals("MB", StringComparison.OrdinalIgnoreCase) ? val / 1024.0 : val;
                if (gb > 0 && gb <= 64 && (minReqVram == null || gb < minReqVram.Value))
                    minReqVram = gb;
            }
            return minReqVram;
        }

        private static bool IsGenericGpuRequirement(string text)
        {
            return Regex.IsMatch(text, @"directx|shader\s*model|compatible\s+(?:video|graphics)|dedicated\s+(?:video|graphics)|opengl|vulkan|vram", RegexOptions.IgnoreCase);
        }

        private static double? EstimateLowestCandidateCpuScore(string text)
        {
            double? minScore = null;
            foreach (var part in SplitAlternatives(text))
            {
                double s = EstimateCpuScore(part);
                if (s > 0 && (minScore == null || s < minScore.Value))
                    minScore = s;
            }
            if (minScore.HasValue)
                return minScore;

            double whole = EstimateCpuScore(text);
            return whole > 0 ? whole : null;
        }

        private static double? EstimateLowestCandidateGpuScore(string text)
        {
            double? minScore = null;
            foreach (var part in SplitAlternatives(text))
            {
                double s = EstimateGpuScore(part);
                if (s > 0 && (minScore == null || s < minScore.Value))
                    minScore = s;
            }
            if (minScore.HasValue)
                return minScore;

            double whole = EstimateGpuScore(text);
            return whole > 0 ? whole : null;
        }

        private static IEnumerable<string> SplitAlternatives(string text)
        {
            return AlternativeSplitRegex.Split(text)
                .Select(p => p.Trim())
                .Where(p => !string.IsNullOrWhiteSpace(p));
        }
    }
}
