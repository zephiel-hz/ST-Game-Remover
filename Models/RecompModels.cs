using System;
using System.Collections.Generic;

namespace SteamPluginManager.Models
{
    public sealed class RecompApp
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Game { get; set; } = string.Empty;
        public string Origin { get; set; } = string.Empty;
        public string OriginDisplayName { get; set; } = string.Empty;
        public string Repo { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Released { get; set; } = string.Empty;
        public string FirstReleased { get; set; } = string.Empty;
        public DateTime? ReleasedAt { get; set; }
        public string Added { get; set; } = string.Empty;
        public DateTime? AddedAt { get; set; }
        public string Size { get; set; } = string.Empty;
        public long Downloads { get; set; }
        public int Stars { get; set; }
        public int Players { get; set; }
        public string Blurb { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public string DevSlug { get; set; } = string.Empty;
        public string DevDisplayName { get; set; } = string.Empty;
        public bool IsDeveloperVerified { get; set; }
        public bool IsGreatOnHandhelds { get; set; }
        public bool IsAiAssisted { get; set; }
        public bool IsEnded { get; set; }
        public bool IsMultiplayer { get; set; }
        public bool IsPlaysGreat => IsGreatOnHandhelds || (!IsEnded && Players >= 25);
        public string Genre { get; set; } = string.Empty;
        public int ReleasesCount { get; set; }
        public bool IsLite { get; set; }
        public bool IsEasySetup { get; set; }
        public bool IsSoonFlag { get; set; }
        public string TitleSlug { get; set; } = string.Empty;
        public int TitleVariantCount { get; set; } = 1;
        public int WindowsBannerOrder { get; set; } = -1;
        public int TrendRank { get; set; }
        public string TrendMoveKind { get; set; } = string.Empty;
        public string TrendMoveText { get; set; } = string.Empty;
        public string CustomSubtitle { get; set; } = string.Empty;
        public bool IsLibraryCard { get; set; }
        public bool IsInstalledInLibrary { get; set; }
        public InstalledRecompEntry? InstalledEntry { get; set; }
        public DateTime LibraryAddedAt { get; set; }
        public DateTime? LibraryLastPlayed { get; set; }

        public bool HasRankBadge => TrendRank > 0;
        public bool IsTopThreeRank => TrendRank > 0 && TrendRank <= 3;
        public bool HasLibraryBadge => IsLibraryCard && !HasRankBadge;
        public bool ShowSoonBadge => IsComingSoon && !IsLibraryCard && !HasRankBadge;
        public string LibraryBadgeText => IsInstalledInLibrary ? "Installed" : "In Library";
        public bool CanPlayFromLibrary => IsLibraryCard && IsInstalledInLibrary && InstalledEntry != null;
        public bool CanInstallFromLibrary => IsLibraryCard && !IsInstalledInLibrary && !IsComingSoon;
        public string RankBadge => TrendRank > 0 ? $"#{TrendRank}" : string.Empty;
        public bool HasTrendMove => !string.IsNullOrEmpty(TrendMoveKind);
        public bool IsTrendUp => TrendMoveKind == "up";
        public bool IsTrendDown => TrendMoveKind == "down";
        public bool ShowFullEasySetupPill => !HasRankBadge && IsEasySetup && TitleVariantCount <= 1 && !(IsComingSoon && !string.IsNullOrWhiteSpace(TitleSlug));
        public bool ShowCompactEasyIcon => !HasRankBadge && IsEasySetup && (TitleVariantCount > 1 || (IsComingSoon && !string.IsNullOrWhiteSpace(TitleSlug)));
        public bool ShowVariantCountPill => !HasRankBadge && (TitleVariantCount > 1 || (IsComingSoon && !string.IsNullOrWhiteSpace(TitleSlug)));
        public bool SupportsWindows => Systems.Count == 0 || Systems.Exists(s => s.Equals("windows", StringComparison.OrdinalIgnoreCase));
        public bool SupportsLinux => Systems.Exists(s => s.Equals("linux", StringComparison.OrdinalIgnoreCase));
        public bool SupportsMacOs => Systems.Exists(s => s.Equals("macos", StringComparison.OrdinalIgnoreCase) || s.Equals("mac", StringComparison.OrdinalIgnoreCase));
        public bool WasUpdated => !string.IsNullOrWhiteSpace(Released) && ReleasesCount > 1 && !string.Equals(Released, FirstReleased, StringComparison.OrdinalIgnoreCase);
        public bool ShowDiscIconInSubtitle => !HasRankBadge && string.IsNullOrEmpty(CustomSubtitle);
        public string CardSubtitle => !string.IsNullOrWhiteSpace(Game) ? Game : OriginDisplayName;
        public string CardSubtitleText => !string.IsNullOrEmpty(CustomSubtitle) ? CustomSubtitle : CardSubtitle;

        public RecompApp WithSubtitle(string subtitle)
        {
            var copy = (RecompApp)MemberwiseClone();
            copy.CustomSubtitle = subtitle;
            return copy;
        }

        public RecompApp WithTrending(RecompTrendingEntry entry)
        {
            var copy = (RecompApp)MemberwiseClone();
            copy.TrendRank = entry.Rank;
            string who = !string.IsNullOrWhiteSpace(DevDisplayName) ? DevDisplayName : Author;
            copy.CustomSubtitle = string.IsNullOrWhiteSpace(who) ? CardSubtitle : $"By {who}";

            if (string.Equals(entry.Move, "up", StringComparison.OrdinalIgnoreCase) && entry.Last > entry.Rank)
            {
                copy.TrendMoveKind = "up";
                copy.TrendMoveText = (entry.Last - entry.Rank).ToString();
            }
            else if (string.Equals(entry.Move, "down", StringComparison.OrdinalIgnoreCase) && entry.Rank > entry.Last && entry.Last > 0)
            {
                copy.TrendMoveKind = "down";
                copy.TrendMoveText = (entry.Rank - entry.Last).ToString();
            }
            else if (string.Equals(entry.Move, "new", StringComparison.OrdinalIgnoreCase))
            {
                copy.TrendMoveKind = "new";
                copy.TrendMoveText = "New";
            }
            else
            {
                copy.TrendMoveKind = "same";
                copy.TrendMoveText = "—";
            }

            return copy;
        }

        public RecompApp WithLibraryState(
            bool isInstalled,
            InstalledRecompEntry? installedEntry,
            DateTime addedAt,
            DateTime? lastPlayed,
            string subtitle)
        {
            var copy = (RecompApp)MemberwiseClone();
            copy.TrendRank = 0;
            copy.TrendMoveKind = string.Empty;
            copy.TrendMoveText = string.Empty;
            copy.IsLibraryCard = true;
            copy.IsInstalledInLibrary = isInstalled;
            copy.InstalledEntry = installedEntry;
            copy.LibraryAddedAt = addedAt;
            copy.LibraryLastPlayed = lastPlayed;
            copy.CustomSubtitle = subtitle;
            return copy;
        }
        public string IconUrl { get; set; } = string.Empty;
        public string CoverUrl { get; set; } = string.Empty;
        public string HeroUrl { get; set; } = string.Empty;
        public string LogoUrl { get; set; } = string.Empty;
        public List<string> Systems { get; set; } = new();
        public List<string> Tags { get; set; } = new();
        public List<string> AboutParagraphs { get; set; } = new();

        public bool IsComingSoon => IsSoonFlag;
        public string PageUrl => $"https://recomplauncher.com/game/{Id}";
        public string RepoUrl => string.IsNullOrWhiteSpace(Repo) ? PageUrl : $"https://github.com/{Repo}";
        public string SubtitleLine => string.IsNullOrWhiteSpace(OriginDisplayName)
            ? Game
            : $"{Game} · {OriginDisplayName}";
        public string FormattedDownloads => Downloads >= 1_000_000
            ? $"{Downloads / 1_000_000.0:F1}M"
            : Downloads >= 1_000
                ? $"{Downloads / 1_000.0:F1}K"
                : Downloads.ToString();
    }

    public sealed class RecompReleaseAsset
    {
        public string Name { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string Version { get; set; } = string.Empty;
        public bool IsInstalled { get; set; }
        public bool CanInstall => !IsInstalled;
        public string ActionLabel => IsInstalled ? "Installed" : "Install";
        public string SizeLabel => SizeBytes >= 1024 * 1024
            ? $"{SizeBytes / (1024.0 * 1024.0):F1} MB"
            : SizeBytes >= 1024
                ? $"{SizeBytes / 1024.0:F0} KB"
                : "-";
    }

    public sealed class InstalledRecompEntry
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string InstallPath { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
        public string CoverUrl { get; set; } = string.Empty;
        public string OriginDisplayName { get; set; } = string.Empty;
        public bool HasCustomExecutable { get; set; }
        public DateTime InstalledAt { get; set; }
        public DateTime? LastPlayed { get; set; }
    }

    public sealed class SavedLibraryEntry
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Game { get; set; } = string.Empty;
        public string OriginDisplayName { get; set; } = string.Empty;
        public string CoverUrl { get; set; } = string.Empty;
        public string Repo { get; set; } = string.Empty;
        public DateTime AddedAt { get; set; } = DateTime.UtcNow;
    }

    public sealed class RecompDownloadItem : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public void NotifyChanged() => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(string.Empty));

        public string AppId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string CoverUrl { get; set; } = string.Empty;
        public string HeroUrl { get; set; } = string.Empty;
        public string ThumbnailUrl => !string.IsNullOrWhiteSpace(HeroUrl) ? HeroUrl : CoverUrl;
        public string FileName { get; set; } = string.Empty;
        public string InstallPath { get; set; } = string.Empty;
        public string TempFilePath { get; set; } = string.Empty;
        public string Status { get; set; } = "Queued";
        public string SizeProgressText { get; set; } = string.Empty;
        public string SpeedText { get; set; } = string.Empty;
        public string MetaLineText { get; set; } = string.Empty;
        public double ProgressPercent { get; set; }
        public bool IsActive { get; set; }
        public bool IsPaused { get; set; }
        public bool PauseRequested { get; set; }
        public bool IsCompletedUnseen { get; set; }
        public bool IsInstalledDone { get; set; }
        public DateTime CompletedAt { get; set; } = DateTime.Now;
        public string HistoryDateLabel { get; set; } = string.Empty;
        public bool ShowDateHeader { get; set; }
        public string PauseResumeLabel => IsPaused ? "Resume" : "Pause";
        public string RecentSubtitleText => IsInstalledDone
            ? (string.IsNullOrWhiteSpace(Version) ? "Installed" : $"Installed {Version}")
            : Status;
        public string CompletedTimeText => CompletedAt.ToLocalTime().ToString("h:mm tt");
        public RecompApp? SourceApp { get; set; }
        public RecompReleaseAsset? SourceAsset { get; set; }
        public System.Threading.CancellationTokenSource? Cts { get; set; }
        public DateTime StartedAt { get; set; } = DateTime.Now;
    }

    public sealed class RecompDownloadHistoryEntry
    {
        public string AppId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string CoverUrl { get; set; } = string.Empty;
        public string HeroUrl { get; set; } = string.Empty;
        public string InstallPath { get; set; } = string.Empty;
        public string Status { get; set; } = "Installed";
        public bool IsInstalledDone { get; set; }
        public DateTime CompletedAt { get; set; } = DateTime.UtcNow;
    }

    public sealed class RecompSaveBackupItem
    {
        public string GameId { get; set; } = string.Empty;
        public string GameName { get; set; } = string.Empty;
        public string BackupFilePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public long SizeBytes { get; set; }
        public string SizeLabel { get; set; } = string.Empty;
        public string TimestampLabel => CreatedAt.ToString("MMM d, yyyy · h:mm tt");
        public string SummaryLabel => $"{TimestampLabel} · {SizeLabel}";
    }

    public sealed class RecompSaveGameRow : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        private bool _isExpanded;
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded != value)
                {
                    _isExpanded = value;
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsExpanded)));
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ToggleButtonLabel)));
                }
            }
        }

        public string GameId { get; set; } = string.Empty;
        public string GameName { get; set; } = string.Empty;
        public string CoverUrl { get; set; } = string.Empty;
        public string StatusText { get; set; } = "Not played yet";
        public bool HasBackups { get; set; }
        public bool CanBackupNow { get; set; }
        public string ToggleButtonLabel => IsExpanded ? "Hide" : "Restore";
        public InstalledRecompEntry? InstalledEntry { get; set; }
        public List<RecompSaveBackupItem> Backups { get; set; } = new();
    }

    public sealed class RecompScreenshotItem
    {
        public string FilePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
    }

    public sealed class RecompTrendingEntry
    {
        public string Id { get; set; } = string.Empty;
        public int Rank { get; set; }
        public int Last { get; set; }
        public string Move { get; set; } = string.Empty;
    }

    public sealed class RecompSettings
    {
        public string DefaultLibraryDir { get; set; } = @"C:\HZ Recomp";
        public string SaveBackupDir { get; set; } = string.Empty;
        public List<string> LibraryDirs { get; set; } = new() { @"C:\HZ Recomp" };
        public bool AskWhereToInstall { get; set; }
        public bool EasySetupDefault { get; set; } = true;
        public bool KeepDownloads { get; set; }
        public bool HideAiAssisted { get; set; }
        public bool ShowFeaturedHero { get; set; } = true;
        public bool ShowLibrarySizeSlider { get; set; } = true;
        public string StartPage { get; set; } = "home";
        public bool HasAcceptedDisclaimer { get; set; }
    }

    public sealed class RecompLibraryFolderItem
    {
        public string FolderPath { get; set; } = string.Empty;
        public string DetailsText { get; set; } = string.Empty;
        public bool IsDefault { get; set; }
        public bool CanMakeDefault => !IsDefault;
    }
}
