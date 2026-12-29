using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using EmojiData = Emoji.Wpf.EmojiData;
using EmojiInline = Emoji.Wpf.EmojiInline;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Security;

namespace SteamPluginManager.Views
{
    public partial class CommunityChatWidget : UserControl
    {
        public static CommunityChatWidget? CurrentInstance { get; private set; }

        public class MentionCandidate
        {
            public string SenderName { get; set; } = string.Empty;
            public string DisplayNameWithAt => $"@{SenderName}";
            public string AvatarInitial => !string.IsNullOrWhiteSpace(SenderName) ? SenderName.Trim().Substring(0, 1).ToUpper() : "?";
            public int Level { get; set; } = 2;

            public bool IsAdmin => Level == 0;
            public bool IsSupporter => Level == 1;
            public bool IsModerator => Level == 3;
            public bool IsMember => Level == 2;
            public bool HasBadge => Level == 0 || Level == 1 || Level == 3;
            public string BadgeText => Level switch
            {
                0 => "ADMIN",
                1 => "SUPPORTER",
                3 => "MODERATOR",
                2 => "MEMBER",
                _ => "MEMBER"
            };
        }

        #region FormattedMessage Attached Property
        public static readonly DependencyProperty FormattedMessageProperty =
            DependencyProperty.RegisterAttached(
                "FormattedMessage",
                typeof(ChatMessage),
                typeof(CommunityChatWidget),
                new PropertyMetadata(null, OnFormattedMessageChanged));

        public static ChatMessage GetFormattedMessage(DependencyObject obj) => (ChatMessage)obj.GetValue(FormattedMessageProperty);
        public static void SetFormattedMessage(DependencyObject obj, ChatMessage value) => obj.SetValue(FormattedMessageProperty, value);

        private static readonly Regex _mentionOrUrlRegex = new(
            @"(@[a-zA-Z0-9_.-]+|https?://[^\s]+|www\.[^\s]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        /// <summary>
        /// Sisipkan zero-width space (\u200B) pada URL atau token panjang agar line wrapping WPF tidak meluap ke samping.
        /// </summary>
        private static string InsertSoftBreaks(string text, int maxTokenLength = 25)
        {
            if (string.IsNullOrEmpty(text) || text.Length < maxTokenLength) return text;
            var sb = new StringBuilder(text.Length * 2);
            int runLength = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                sb.Append(c);
                runLength++;
                if (c == '/' || c == '?' || c == '&' || c == '=' || c == '-' || c == '_' || c == '.')
                {
                    sb.Append('\u200B');
                    runLength = 0;
                }
                else if (runLength >= maxTokenLength && !char.IsWhiteSpace(c))
                {
                    sb.Append('\u200B');
                    runLength = 0;
                }
                else if (char.IsWhiteSpace(c))
                {
                    runLength = 0;
                }
            }
            return sb.ToString();
        }

        private static void OnFormattedMessageChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is not ChatMessage chatMsg) return;

            if (d is TextBlock textBlock)
            {
                textBlock.Inlines.Clear();
                if (!string.IsNullOrEmpty(chatMsg.Message))
                {
                    RenderFormattedInlines(textBlock, chatMsg);
                }
            }
        }

        private static void RenderFormattedInlines(TextBlock tb, ChatMessage msg)
        {
            string text = msg.Message ?? string.Empty;
            bool isOwn = msg.IsOwnMessage;

            Brush textBrush = isOwn
                ? Brushes.White
                : (Application.Current?.TryFindResource("ForegroundBrush") as Brush ?? Brushes.White);

            Brush mentionBrush = isOwn
                ? new SolidColorBrush(Color.FromRgb(224, 242, 254))
                : (Application.Current?.TryFindResource("AccentBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(56, 189, 248)));

            Brush urlBrush = isOwn
                ? new SolidColorBrush(Color.FromRgb(186, 230, 253))
                : new SolidColorBrush(Color.FromRgb(56, 189, 248));

            var parts = _mentionOrUrlRegex.Split(text);

            foreach (var part in parts)
            {
                if (string.IsNullOrEmpty(part)) continue;

                if (part.StartsWith("@") && part.Length > 1)
                {
                    string username = part.Substring(1);
                    var hyperlink = new Hyperlink(new Run(part))
                    {
                        TextDecorations = null,
                        FontWeight = FontWeights.Bold,
                        Foreground = mentionBrush,
                        Cursor = Cursors.Hand,
                        ToolTip = $"View @{username}'s profile"
                    };

                    hyperlink.Click += (s, e) =>
                    {
                        CurrentInstance?.ShowMiniProfileCard(username);
                    };

                    tb.Inlines.Add(hyperlink);
                }
                else if (part.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         part.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                         part.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
                {
                    AddUrlInlines(tb, part, urlBrush, textBrush);
                }
                else
                {
                    string displayText = InsertSoftBreaks(part);
                    tb.Inlines.Add(new Run(displayText) { Foreground = textBrush });
                }
            }
        }

        private static void AddUrlInlines(TextBlock textBlock, string urlWithPunctuation, Brush urlBrush, Brush textBrush)
        {
            string cleanUrl = urlWithPunctuation;
            string trailingPunctuation = string.Empty;
            while (cleanUrl.Length > 0 && ".,;:!?)'\"".IndexOf(cleanUrl[^1]) >= 0)
            {
                trailingPunctuation = cleanUrl[^1] + trailingPunctuation;
                cleanUrl = cleanUrl.Substring(0, cleanUrl.Length - 1);
            }

            if (cleanUrl.Length > 0)
            {
                string navUrl = cleanUrl.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                    ? "https://" + cleanUrl
                    : cleanUrl;
                var hyperlink = new Hyperlink(new Run(InsertSoftBreaks(cleanUrl)))
                {
                    TextDecorations = TextDecorations.Underline,
                    FontWeight = FontWeights.Normal,
                    Foreground = urlBrush,
                    Cursor = Cursors.Hand,
                    ToolTip = $"Open link: {navUrl}"
                };
                hyperlink.Click += (_, _) => OpenUrl(navUrl);
                textBlock.Inlines.Add(hyperlink);
            }

            if (!string.IsNullOrEmpty(trailingPunctuation))
                textBlock.Inlines.Add(new Run(trailingPunctuation) { Foreground = textBrush });
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatWidget] Failed to open URL '{url}': {ex.Message}");
            }
        }
        #endregion

        private readonly ObservableCollection<ChatMessage> _messages = new();
        private readonly ObservableCollection<UserProfile> _onlineUsersList = new();
        private readonly ObservableCollection<UserProfile> _offlineUsersList = new();
        private readonly DispatcherTimer _pollTimer;
        private readonly DispatcherTimer _mentionDebounceTimer;
        private readonly DispatcherTimer _presenceTimer;
        private UserProfile? _currentProfile;
        private string _currentDeviceId = string.Empty;
        private ChatMessage? _activeReplyMessage;
        private bool _isSending;
        private bool _isLoading;
        private bool _isUpdatingMentionList;
        private bool _isNormalizingChatInput;
        private string _pendingMentionQuery = string.Empty;
        private int _emojiSelectionStart;
        private int _emojiSelectionLength;
        private ChatMessage? _reactionTargetMessage;
        private readonly HashSet<long> _pendingReactionToggles = new();
        private const int MaxChatMessageLength = 300;

        private sealed class EmojiPickerCategory
        {
            public string Name { get; init; } = string.Empty;
            public string Icon { get; init; } = string.Empty;
            public List<List<EmojiData.Emoji>> EmojiRows { get; init; } = new();
        }

        private static List<EmojiPickerCategory> CreateEmojiPickerCategories()
        {
            return EmojiData.AllGroups
                .Select(group =>
                {
                    var emojis = new List<EmojiData.Emoji>();
                    var seenEmoji = new HashSet<string>();

                    foreach (var emoji in group.EmojiList)
                    {
                        IEnumerable<EmojiData.Emoji> variations = emoji.VariationList.Count > 0
                            ? emoji.VariationList
                            : new[] { emoji };

                        foreach (var variation in variations)
                        {
                            if (seenEmoji.Add(variation.Text))
                                emojis.Add(variation);
                        }
                    }

                    var emojiRows = new List<List<EmojiData.Emoji>>();
                    for (int i = 0; i < emojis.Count; i += 8)
                        emojiRows.Add(emojis.Skip(i).Take(8).ToList());

                    return new EmojiPickerCategory
                    {
                        Name = group.Name,
                        Icon = group.Icon ?? string.Empty,
                        EmojiRows = emojiRows
                    };
                })
                .Where(category => category.EmojiRows.Count > 0)
                .ToList();
        }

        private void UpdateDateSeparators()
        {
            DateTime? previousDate = null;
            DateTime today = DateTime.Today;
            foreach (var msg in _messages)
            {
                DateTime msgDate = msg.CreatedAt.ToLocalTime().Date;
                bool show = !previousDate.HasValue || previousDate.Value != msgDate;
                msg.ShowDateSeparator = show;
                msg.DateSeparatorText = show ? ChatMessage.FormatDateSeparator(msgDate, today) : string.Empty;
                previousDate = msgDate;
            }
        }

        private DateTime _lastHeartbeatSent = DateTime.MinValue;

        public bool IsExpanded => ExpandedDrawer.Visibility == Visibility.Visible;

        public CommunityChatWidget()
        {
            InitializeComponent();
            CurrentInstance = this;
            MessagesItemsControl.ItemsSource = _messages;
            _messages.CollectionChanged += (_, _) => UpdateDateSeparators();
            OnlineUsersItemsControl.ItemsSource = _onlineUsersList;
            OfflineUsersItemsControl.ItemsSource = _offlineUsersList;
            EmojiPickerTabControl.ItemsSource = CreateEmojiPickerCategories();

            // Subscribe to local/realtime avatar updates
            Services.Profile.ProfilePictureCacheService.OnAvatarUpdated += (userId, img) =>
            {
                Dispatcher.Invoke(() =>
                {
                    if (_currentProfile?.Id == userId)
                    {
                        _currentProfile.AvatarImage = img;
                    }
                    foreach (var msg in _messages)
                    {
                        if (msg.UserId == userId || (msg.IsOwnMessage && _currentProfile?.Id == userId))
                        {
                            msg.UserId = userId;
                            msg.AvatarImage = img;
                        }
                    }
                    foreach (var u in _onlineUsersList)
                    {
                        if (u.Id == userId)
                        {
                            u.AvatarImage = img;
                        }
                    }
                    foreach (var u in _offlineUsersList)
                    {
                        if (u.Id == userId)
                        {
                            u.AvatarImage = img;
                        }
                    }
                    if (MiniProfileCardOverlay.Visibility == Visibility.Visible)
                    {
                        if (img != null)
                        {
                            MiniCardAvatarImage.Source = img;
                            MiniCardAvatarImage.Visibility = Visibility.Visible;
                            MiniCardAvatarInitial.Visibility = Visibility.Collapsed;
                        }
                        else
                        {
                            MiniCardAvatarImage.Source = null;
                            MiniCardAvatarImage.Visibility = Visibility.Collapsed;
                            MiniCardAvatarInitial.Visibility = Visibility.Visible;
                        }
                    }
                });
            };

            // Setup polling timer (every 5 seconds when expanded as fallback)
            _pollTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(5)
            };
            _pollTimer.Tick += async (s, e) =>
            {
                if (IsExpanded && !_isSending && !_isLoading)
                {
                    await RefreshMessagesSilentlyAsync();
                }
            };

            // Setup debounce timer for searching users in mention popup
            _mentionDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(200)
            };
            _mentionDebounceTimer.Tick += async (s, e) =>
            {
                _mentionDebounceTimer.Stop();
                await ExecuteMentionSearchAsync(_pendingMentionQuery);
            };

            // Setup presence refresh timer (every 15 seconds)
            _presenceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(15)
            };
            _presenceTimer.Tick += async (s, e) =>
            {
                await RefreshOnlinePresenceAsync();
            };

            Loaded += CommunityChatWidget_Loaded;
            Unloaded += CommunityChatWidget_Unloaded;
        }

        private async void CommunityChatWidget_Loaded(object sender, RoutedEventArgs e)
        {
            CurrentInstance = this;
            try
            {
                bool hasActiveToken = await DashboardView.CheckDeviceTokenAsync();
                if (!hasActiveToken)
                {
                    Visibility = Visibility.Collapsed;
                    Collapse();
                    return;
                }

                Visibility = Visibility.Visible;
                Collapse();
                await CheckUserProfileStatusAsync();

                // Setup realtime listeners
                CommunityChatRealtimeClient.OnMessageReceived -= HandleIncomingRealtimeMessage;
                CommunityChatRealtimeClient.OnMessageReceived += HandleIncomingRealtimeMessage;

                CommunityChatRealtimeClient.OnMessageDeleted -= HandleRealtimeMessageDeleted;
                CommunityChatRealtimeClient.OnMessageDeleted += HandleRealtimeMessageDeleted;

                CommunityChatRealtimeClient.OnUserProfileUpdated -= HandleRealtimeUserProfileUpdated;
                CommunityChatRealtimeClient.OnUserProfileUpdated += HandleRealtimeUserProfileUpdated;

                CommunityChatRealtimeClient.OnOnlineUsersChanged -= HandleOnlineUsersChanged;
                CommunityChatRealtimeClient.OnOnlineUsersChanged += HandleOnlineUsersChanged;

                CommunityChatRealtimeClient.OnUserOffline -= HandleUserOffline;
                CommunityChatRealtimeClient.OnUserOffline += HandleUserOffline;

                CommunityChatRealtimeClient.OnPresenceSynced -= HandlePresenceSynced;
                CommunityChatRealtimeClient.OnPresenceSynced += HandlePresenceSynced;

                CommunityChatRealtimeClient.Start();
                _presenceTimer.Start();

                await RefreshOnlinePresenceAsync();
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatWidget] Loaded error: {ex.Message}");
            }
        }

        private void CommunityChatWidget_Unloaded(object sender, RoutedEventArgs e)
        {
            _pollTimer.Stop();
            _mentionDebounceTimer.Stop();
            _presenceTimer.Stop();

            CommunityChatRealtimeClient.OnMessageReceived -= HandleIncomingRealtimeMessage;
            CommunityChatRealtimeClient.OnMessageDeleted -= HandleRealtimeMessageDeleted;
            CommunityChatRealtimeClient.OnUserProfileUpdated -= HandleRealtimeUserProfileUpdated;
            CommunityChatRealtimeClient.OnOnlineUsersChanged -= HandleOnlineUsersChanged;
            CommunityChatRealtimeClient.OnUserOffline -= HandleUserOffline;
            CommunityChatRealtimeClient.OnPresenceSynced -= HandlePresenceSynced;
            CommunityChatRealtimeClient.Stop();

            if (CurrentInstance == this)
            {
                CurrentInstance = null;
            }
        }

        private void HandleIncomingRealtimeMessage(ChatMessage msg)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (msg == null || msg.Id <= 0) return;

                if (string.Equals(msg.DeviceId, "SYSTEM_BROADCAST", StringComparison.OrdinalIgnoreCase))
                    return;

                if (_messages.Any(m => m.Id == msg.Id)) return;

                // Match sender with current profile first, then existing online/offline users or existing messages
                if (!string.IsNullOrWhiteSpace(_currentDeviceId) && string.Equals(msg.DeviceId, _currentDeviceId, StringComparison.OrdinalIgnoreCase) && _currentProfile != null)
                {
                    if (_currentProfile.Id.HasValue) msg.UserId = _currentProfile.Id;
                    msg.AvatarUrl = _currentProfile.AvatarUrl;
                    msg.AvatarImage = _currentProfile.AvatarImage;
                    msg.Level = _currentProfile.Level;
                }
                else
                {
                    bool hasValidMsgDevId = DeviceIdentifier.IsValidDeviceId(msg.DeviceId);
                    var userMatch = _onlineUsersList.Concat(_offlineUsersList).FirstOrDefault(u =>
                        (hasValidMsgDevId && DeviceIdentifier.IsValidDeviceId(u.DeviceId) && string.Equals(u.DeviceId, msg.DeviceId, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(msg.SenderName) && !string.IsNullOrWhiteSpace(u.DisplayName) && string.Equals(u.DisplayName, msg.SenderName, StringComparison.OrdinalIgnoreCase)));

                    var existingMatch = _messages.FirstOrDefault(m =>
                        (hasValidMsgDevId && DeviceIdentifier.IsValidDeviceId(m.DeviceId) && string.Equals(m.DeviceId, msg.DeviceId, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(msg.SenderName) && !string.IsNullOrWhiteSpace(m.SenderName) && string.Equals(m.SenderName, msg.SenderName, StringComparison.OrdinalIgnoreCase)));

                    if (userMatch != null)
                    {
                        if (userMatch.Id.HasValue) msg.UserId = userMatch.Id;
                        msg.AvatarUrl = userMatch.AvatarUrl;
                        msg.AvatarImage = userMatch.AvatarImage;
                        msg.Level = userMatch.Level;
                    }
                    else if (existingMatch != null)
                    {
                        if (existingMatch.UserId.HasValue) msg.UserId = existingMatch.UserId;
                        msg.AvatarUrl = existingMatch.AvatarUrl;
                        msg.AvatarImage = existingMatch.AvatarImage;
                        msg.Level = existingMatch.Level;
                    }
                }

                if (msg.UserId.HasValue && !string.IsNullOrWhiteSpace(msg.AvatarUrl) && msg.AvatarImage == null)
                {
                    _ = msg.LoadAvatarImageAsync();
                }

                // Sync all older messages with newest sender name & badge for this device
                if (!string.IsNullOrWhiteSpace(msg.DeviceId))
                {
                    foreach (var m in _messages)
                    {
                        if (string.Equals(m.DeviceId, msg.DeviceId, StringComparison.OrdinalIgnoreCase))
                        {
                            if (!string.IsNullOrWhiteSpace(msg.SenderName)) m.SenderName = msg.SenderName;
                            m.Level = msg.Level;
                        }
                    }
                }

                msg.IsOwnMessage = !string.IsNullOrWhiteSpace(_currentDeviceId) &&
                                   string.Equals(msg.DeviceId, _currentDeviceId, StringComparison.OrdinalIgnoreCase);

                msg.IsOnline = CommunityChatRealtimeClient.IsUserOnline(msg.SenderName);

                _messages.Add(msg);
                while (_messages.Count > 50)
                {
                    _messages.RemoveAt(0);
                }

                EmptyChatText.Visibility = Visibility.Collapsed;
                ScrollToBottom();
            }));
        }

        private static bool IsSameProfile(UserProfile a, UserProfile b)
        {
            if (a.Id.HasValue && b.Id.HasValue && a.Id.Value == b.Id.Value) return true;
            if (!string.IsNullOrWhiteSpace(a.DeviceId) && !string.IsNullOrWhiteSpace(b.DeviceId) &&
                string.Equals(a.DeviceId, b.DeviceId, StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrWhiteSpace(a.DisplayName) && !string.IsNullOrWhiteSpace(b.DisplayName) &&
                string.Equals(a.DisplayName.Trim().TrimStart('@'), b.DisplayName.Trim().TrimStart('@'), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private string? FindKnownAvatarUrl(UserProfile target)
        {
            var match = _onlineUsersList.Concat(_offlineUsersList).FirstOrDefault(u => IsSameProfile(u, target));
            if (match != null) return match.AvatarUrl;
            if (_currentProfile != null && IsSameProfile(_currentProfile, target)) return _currentProfile.AvatarUrl;
            return _messages.FirstOrDefault(m =>
                (m.UserId.HasValue && target.Id.HasValue && m.UserId.Value == target.Id.Value) ||
                (!string.IsNullOrWhiteSpace(m.DeviceId) && !string.IsNullOrWhiteSpace(target.DeviceId) && string.Equals(m.DeviceId, target.DeviceId, StringComparison.OrdinalIgnoreCase)))?.AvatarUrl;
        }

        private void HandlePresenceSynced(List<UserProfile> liveUsers)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                bool listChanged = false;
                var onlineNames = CommunityChatRealtimeClient.GetOnlineUsersSnapshot();

                // Presence is authoritative for live connections. Users that disappeared
                // from the latest snapshot must immediately move back to the offline list.
                foreach (var online in _onlineUsersList.ToList())
                {
                    if (liveUsers.Any(live => IsSameProfile(online, live)))
                        continue;

                    online.IsOnline = false;
                    online.LastSeen = DateTime.UtcNow;
                    _onlineUsersList.Remove(online);
                    if (!_offlineUsersList.Any(u => IsSameProfile(u, online)))
                        _offlineUsersList.Add(online);
                    listChanged = true;
                }

                foreach (var live in liveUsers)
                {
                    if (!string.IsNullOrWhiteSpace(live.DisplayName))
                        onlineNames.Add(live.DisplayName.Trim().TrimStart('@'));

                    var existingOnline = _onlineUsersList.FirstOrDefault(u => IsSameProfile(u, live));
                    if (existingOnline != null)
                    {
                        existingOnline.IsOnline = true;
                        existingOnline.LastSeen = DateTime.UtcNow;
                        continue;
                    }

                    var existingOffline = _offlineUsersList.FirstOrDefault(u => IsSameProfile(u, live));
                    if (existingOffline != null)
                    {
                        _offlineUsersList.Remove(existingOffline);
                        existingOffline.IsOnline = true;
                        existingOffline.LastSeen = DateTime.UtcNow;
                        _onlineUsersList.Add(existingOffline);
                        listChanged = true;
                    }
                    else if (!string.IsNullOrWhiteSpace(live.DisplayName))
                    {
                        var added = new UserProfile
                        {
                            Id = live.Id,
                            DeviceId = live.DeviceId,
                            DisplayName = live.DisplayName,
                            Bio = live.Bio,
                            AvatarUrl = live.AvatarUrl,
                            Level = live.Level,
                            IsOnline = true,
                            LastSeen = DateTime.UtcNow
                        };
                        _onlineUsersList.Add(added);
                        listChanged = true;
                        if (added.Id.HasValue && !string.IsNullOrWhiteSpace(added.AvatarUrl))
                            _ = added.LoadAvatarImageAsync();
                    }
                }

                if (listChanged)
                    ReorderDirectoryLists();

                UpdateOnlineStatusOnMessages(onlineNames);
                UpdateOnlineCountDisplay(Math.Max(onlineNames.Count, _onlineUsersList.Count));
            }));
        }

        private void HandleRealtimeUserProfileUpdated(UserProfile updatedProfile)
        {
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                if (updatedProfile == null || (!updatedProfile.Id.HasValue && string.IsNullOrWhiteSpace(updatedProfile.DeviceId))) return;

                // 1. Only invalidate & re-download avatar when AvatarUrl actually changed (heartbeats update last_seen only)
                string? previousAvatarUrl = FindKnownAvatarUrl(updatedProfile);
                bool avatarUrlChanged = previousAvatarUrl == null ||
                    !string.Equals(previousAvatarUrl.Trim(), (updatedProfile.AvatarUrl ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);

                System.Windows.Media.ImageSource? updatedAvatarImg = _onlineUsersList.Concat(_offlineUsersList)
                    .FirstOrDefault(u => IsSameProfile(u, updatedProfile))?.AvatarImage;

                if (updatedProfile.Id.HasValue && (avatarUrlChanged || updatedAvatarImg == null))
                {
                    if (avatarUrlChanged)
                        Services.Profile.ProfilePictureCacheService.InvalidateCache(updatedProfile.Id.Value);

                    if (!string.IsNullOrWhiteSpace(updatedProfile.AvatarUrl))
                        updatedAvatarImg = await Services.Profile.ProfilePictureCacheService.GetAvatarAsync(updatedProfile.Id.Value, updatedProfile.AvatarUrl, forceRefresh: avatarUrlChanged);
                    else
                        updatedAvatarImg = null;

                    if (avatarUrlChanged)
                        Services.Profile.ProfilePictureCacheService.TriggerAvatarUpdated(updatedProfile.Id.Value, updatedAvatarImg);
                }

                // 2. Update sender name, level, and avatar across all chat messages from this user in realtime
                foreach (var msg in _messages)
                {
                    bool isMatch = (msg.UserId.HasValue && updatedProfile.Id.HasValue && msg.UserId.Value == updatedProfile.Id.Value) ||
                                   (!string.IsNullOrWhiteSpace(msg.DeviceId) && !string.IsNullOrWhiteSpace(updatedProfile.DeviceId) && string.Equals(msg.DeviceId, updatedProfile.DeviceId, StringComparison.OrdinalIgnoreCase)) ||
                                   (!string.IsNullOrWhiteSpace(msg.SenderName) && !string.IsNullOrWhiteSpace(updatedProfile.DisplayName) && string.Equals(msg.SenderName, updatedProfile.DisplayName, StringComparison.OrdinalIgnoreCase));

                    if (isMatch)
                    {
                        if (!string.IsNullOrWhiteSpace(updatedProfile.DisplayName))
                        {
                            msg.SenderName = updatedProfile.DisplayName;
                        }
                        msg.Level = updatedProfile.Level;
                        if (updatedProfile.Id.HasValue)
                        {
                            msg.UserId = updatedProfile.Id;
                        }
                        msg.AvatarUrl = updatedProfile.AvatarUrl;
                        msg.AvatarImage = updatedAvatarImg;
                    }
                }

                // 3. If current user's profile was updated, refresh header and input status
                if (_currentProfile != null &&
                    ((!string.IsNullOrWhiteSpace(_currentProfile.DeviceId) && !string.IsNullOrWhiteSpace(updatedProfile.DeviceId) && string.Equals(_currentProfile.DeviceId, updatedProfile.DeviceId, StringComparison.OrdinalIgnoreCase)) ||
                     (_currentProfile.Id.HasValue && updatedProfile.Id.HasValue && _currentProfile.Id.Value == updatedProfile.Id.Value)))
                {
                    _currentProfile.DisplayName = updatedProfile.DisplayName;
                    _currentProfile.Level = updatedProfile.Level;
                    _currentProfile.Bio = updatedProfile.Bio;
                    _currentProfile.AvatarUrl = updatedProfile.AvatarUrl;
                    _currentProfile.AvatarImage = updatedAvatarImg;
                    CommunityChatRealtimeClient.SetCurrentUserPresence(_currentProfile, _currentDeviceId);
                    await CheckUserProfileStatusAsync();
                }

                // 4. Update Mini Profile Card if open for this user
                if (MiniProfileCardOverlay.Visibility == Visibility.Visible &&
                    (string.Equals(MiniCardDisplayName.Text, updatedProfile.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                     _messages.Any(m => (m.UserId.HasValue && updatedProfile.Id.HasValue && m.UserId.Value == updatedProfile.Id.Value) ||
                                        (!string.IsNullOrWhiteSpace(m.DeviceId) && !string.IsNullOrWhiteSpace(updatedProfile.DeviceId) && string.Equals(m.DeviceId, updatedProfile.DeviceId, StringComparison.OrdinalIgnoreCase) && string.Equals(m.SenderName, MiniCardDisplayName.Text, StringComparison.OrdinalIgnoreCase)))))
                {
                    MiniCardDisplayName.Text = updatedProfile.DisplayName;
                    MiniCardAvatarInitial.Text = updatedProfile.AvatarInitial;
                    MiniCardBioText.Text = !string.IsNullOrWhiteSpace(updatedProfile.Bio) ? updatedProfile.Bio : "No bio description.";
                    SetMiniCardBadge(updatedProfile.Level, CommunityChatRealtimeClient.IsUserOnline(updatedProfile.DisplayName));

                    if (updatedAvatarImg != null)
                    {
                        MiniCardAvatarImage.Source = updatedAvatarImg;
                        MiniCardAvatarImage.Visibility = Visibility.Visible;
                        MiniCardAvatarInitial.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        MiniCardAvatarImage.Source = null;
                        MiniCardAvatarImage.Visibility = Visibility.Collapsed;
                        MiniCardAvatarInitial.Visibility = Visibility.Visible;
                    }
                }

                // 5. Update online / offline directory lists and promote offline -> online immediately when LastSeen is fresh
                DateTime cutoff = DateTime.UtcNow.AddSeconds(-45);
                bool hasFreshHeartbeat = updatedProfile.LastSeen.HasValue &&
                    (updatedProfile.LastSeen.Value.Kind == DateTimeKind.Unspecified
                        ? DateTime.SpecifyKind(updatedProfile.LastSeen.Value, DateTimeKind.Utc)
                        : updatedProfile.LastSeen.Value.ToUniversalTime()) >= cutoff;
                bool isNowOnline = hasFreshHeartbeat || CommunityChatRealtimeClient.IsDeviceOrNamePresent(updatedProfile.DeviceId, updatedProfile.DisplayName);

                var onlineMatch = _onlineUsersList.FirstOrDefault(u => IsSameProfile(u, updatedProfile));
                var offlineMatch = _offlineUsersList.FirstOrDefault(u => IsSameProfile(u, updatedProfile));
                var existingMatch = onlineMatch ?? offlineMatch;

                if (existingMatch != null)
                {
                    if (!string.IsNullOrWhiteSpace(updatedProfile.DisplayName))
                        existingMatch.DisplayName = updatedProfile.DisplayName;
                    existingMatch.Level = updatedProfile.Level;
                    existingMatch.Bio = updatedProfile.Bio;
                    if (updatedProfile.Id.HasValue) existingMatch.Id = updatedProfile.Id;
                    existingMatch.AvatarUrl = updatedProfile.AvatarUrl;
                    existingMatch.AvatarImage = updatedAvatarImg;
                    if (updatedProfile.LastSeen.HasValue) existingMatch.LastSeen = updatedProfile.LastSeen;
                    existingMatch.IsOnline = isNowOnline;

                    if (offlineMatch != null && isNowOnline)
                    {
                        _offlineUsersList.Remove(offlineMatch);
                        _onlineUsersList.Add(offlineMatch);
                    }
                    else if (onlineMatch != null && !isNowOnline)
                    {
                        _onlineUsersList.Remove(onlineMatch);
                        _offlineUsersList.Add(onlineMatch);
                    }

                    if (isNowOnline && !string.IsNullOrWhiteSpace(existingMatch.DisplayName))
                        CommunityChatRealtimeClient.RegisterOnlineUser(existingMatch.DisplayName);
                    else if (!isNowOnline && !string.IsNullOrWhiteSpace(existingMatch.DisplayName))
                        CommunityChatRealtimeClient.UnregisterOnlineUser(existingMatch.DisplayName);

                    ReorderDirectoryLists();
                }
                else if (!string.IsNullOrWhiteSpace(updatedProfile.DisplayName))
                {
                    var added = new UserProfile
                    {
                        Id = updatedProfile.Id,
                        DeviceId = updatedProfile.DeviceId,
                        DisplayName = updatedProfile.DisplayName,
                        Bio = updatedProfile.Bio,
                        Level = updatedProfile.Level,
                        AvatarUrl = updatedProfile.AvatarUrl,
                        AvatarImage = updatedAvatarImg,
                        LastSeen = updatedProfile.LastSeen,
                        IsOnline = isNowOnline
                    };
                    if (isNowOnline)
                    {
                        _onlineUsersList.Add(added);
                        CommunityChatRealtimeClient.RegisterOnlineUser(added.DisplayName);
                    }
                    else
                    {
                        _offlineUsersList.Add(added);
                    }
                    ReorderDirectoryLists();
                }
                }
                catch (Exception ex)
                {
                    Logger.Log($"[CommunityChatWidget] HandleRealtimeUserProfileUpdated error: {ex.Message}");
                }
            }));
        }

        private void HandleUserOffline(string? username, string? deviceId)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // 1. Mark offline on existing messages
                foreach (var m in _messages)
                {
                    if ((!string.IsNullOrWhiteSpace(deviceId) && string.Equals(m.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(username) && string.Equals(m.SenderName, username, StringComparison.OrdinalIgnoreCase)))
                    {
                        m.IsOnline = false;
                    }
                }

                // 2. Move user from online list to offline list
                var user = _onlineUsersList.FirstOrDefault(u =>
                    (!string.IsNullOrWhiteSpace(deviceId) && string.Equals(u.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(username) && string.Equals(u.DisplayName, username, StringComparison.OrdinalIgnoreCase)));

                if (user != null)
                {
                    user.IsOnline = false;
                    user.LastSeen = DateTime.UtcNow;
                    _onlineUsersList.Remove(user);
                    if (!_offlineUsersList.Any(o => (o.Id.HasValue && user.Id.HasValue && o.Id.Value == user.Id.Value) ||
                                                    (!string.IsNullOrWhiteSpace(o.DeviceId) && string.Equals(o.DeviceId, user.DeviceId, StringComparison.OrdinalIgnoreCase))))
                    {
                        _offlineUsersList.Insert(0, user);
                    }
                    OnlineSectionTitle.Text = $"ONLINE - {_onlineUsersList.Count}";
                    OnlineSectionHeader.Visibility = _onlineUsersList.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                    UpdateOnlineCountDisplay(_onlineUsersList.Count);
                }
            }));
        }

        private void ReorderDirectoryLists()
        {
            var sortedOnline = _onlineUsersList
                .OrderBy(u => u.RoleRank)
                .ThenBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var sortedOffline = _offlineUsersList
                .OrderBy(u => u.RoleRank)
                .ThenBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _onlineUsersList.Clear();
            foreach (var u in sortedOnline) _onlineUsersList.Add(u);

            _offlineUsersList.Clear();
            foreach (var u in sortedOffline) _offlineUsersList.Add(u);

            OnlineSectionTitle.Text = $"ONLINE — {_onlineUsersList.Count}";
            OfflineSectionTitle.Text = $"OFFLINE — {_offlineUsersList.Count}";
            OnlineSectionHeader.Visibility = _onlineUsersList.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            OfflineSectionHeader.Visibility = _offlineUsersList.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateOnlineCountDisplay(_onlineUsersList.Count);
        }

        private void HandleRealtimeMessageDeleted(long deletedId)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var existing = _messages.FirstOrDefault(m => m.Id == deletedId);
                if (existing != null)
                {
                    _messages.Remove(existing);
                    EmptyChatText.Visibility = _messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                }
            }));
        }

        private void HandleOnlineUsersChanged(HashSet<string> onlineUsers)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateOnlineStatusOnMessages(onlineUsers);
                UpdateOnlineCountDisplay(onlineUsers.Count);
            }));
        }

        public async void Expand()
        {
            IsHitTestVisible = true;
            ExpandedDrawer.Visibility = Visibility.Visible;

            await CheckUserProfileStatusAsync();
            await RefreshMessagesAsync();
            await RefreshOnlinePresenceAsync();

            _pollTimer.Start();

            // Focus chat input if user has display name
            if (ActiveInputPanel.Visibility == Visibility.Visible)
            {
                ChatInputTextBox.Focus();
            }
        }

        public void Collapse()
        {
            _pollTimer.Stop();
            _mentionDebounceTimer.Stop();
            CloseEmojiPicker();
            ExpandedDrawer.Visibility = Visibility.Collapsed;
            MentionSuggestionPopup.IsOpen = false;
            MiniProfileCardOverlay.Visibility = Visibility.Collapsed;
            IsHitTestVisible = false;
        }

        public void CloseEmojiPicker()
        {
            EmojiPickerPopup.IsOpen = false;
            _reactionTargetMessage = null;
            EmojiPickerPopup.PlacementTarget = ChatInputContainer;
        }

        public void Toggle()
        {
            if (IsExpanded)
            {
                Collapse();
            }
            else
            {
                Expand();
            }
        }

        public async Task CheckUserProfileStatusAsync()
        {
            try
            {
                _currentProfile = await DashboardView.LoadUserProfileForEditingAsync();
                _currentDeviceId = _currentProfile?.DeviceId ?? string.Empty;
                CommunityChatRealtimeClient.SetCurrentUserPresence(_currentProfile, _currentDeviceId);
                bool hasName = !string.IsNullOrWhiteSpace(_currentProfile?.DisplayName);

                if (hasName)
                {
                    NoNameBanner.Visibility = Visibility.Collapsed;
                    ActiveInputPanel.Visibility = Visibility.Visible;
                    CommunityChatRealtimeClient.RegisterOnlineUser(_currentProfile!.DisplayName);
                }
                else
                {
                    NoNameBanner.Visibility = Visibility.Visible;
                    ActiveInputPanel.Visibility = Visibility.Collapsed;
                }

                // Ensure _currentProfile has AvatarImage loaded
                if (_currentProfile?.Id.HasValue == true && !string.IsNullOrWhiteSpace(_currentProfile.AvatarUrl) && _currentProfile.AvatarImage == null)
                {
                    await _currentProfile.LoadAvatarImageAsync();
                }

                // Update IsOwnMessage flags and avatar on existing messages
                foreach (var msg in _messages)
                {
                    msg.IsOwnMessage = !string.IsNullOrWhiteSpace(_currentDeviceId) &&
                                       string.Equals(msg.DeviceId, _currentDeviceId, StringComparison.OrdinalIgnoreCase);
                    if (msg.IsOwnMessage && _currentProfile != null)
                    {
                        if (_currentProfile.Id.HasValue) msg.UserId = _currentProfile.Id;
                        if (!string.IsNullOrWhiteSpace(_currentProfile.AvatarUrl)) msg.AvatarUrl = _currentProfile.AvatarUrl;
                        if (_currentProfile.AvatarImage != null) msg.AvatarImage = _currentProfile.AvatarImage;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatWidget] CheckUserProfileStatusAsync error: {ex.Message}");
            }
        }

        private void StartLoadingAnimation()
        {
            try
            {
                var animation = new DoubleAnimation
                {
                    From = 0,
                    To = 360,
                    Duration = new Duration(TimeSpan.FromSeconds(0.9)),
                    RepeatBehavior = RepeatBehavior.Forever
                };
                ChatSpinnerRotate?.BeginAnimation(RotateTransform.AngleProperty, animation);
                RefreshIconRotate?.BeginAnimation(RotateTransform.AngleProperty, animation);
            }
            catch { }
        }

        private void StopLoadingAnimation()
        {
            try
            {
                ChatSpinnerRotate?.BeginAnimation(RotateTransform.AngleProperty, null);
                RefreshIconRotate?.BeginAnimation(RotateTransform.AngleProperty, null);
            }
            catch { }
        }

        public async Task RefreshMessagesAsync()
        {
            if (_isLoading) return;
            _isLoading = true;

            try
            {
                if (_messages.Count == 0)
                {
                    ChatLoadingPanel.Visibility = Visibility.Visible;
                    EmptyChatText.Visibility = Visibility.Collapsed;
                }
                StartLoadingAnimation();

                var fetched = await CommunityChatService.GetRecentMessagesAsync(_currentDeviceId);
                _messages.Clear();
                foreach (var msg in fetched)
                {
                    msg.IsOwnMessage = !string.IsNullOrWhiteSpace(_currentDeviceId) &&
                                       string.Equals(msg.DeviceId, _currentDeviceId, StringComparison.OrdinalIgnoreCase);
                    msg.IsOnline = CommunityChatRealtimeClient.IsUserOnline(msg.SenderName);

                    if (msg.IsOwnMessage && _currentProfile != null)
                    {
                        if (_currentProfile.Id.HasValue) msg.UserId = _currentProfile.Id;
                        if (!string.IsNullOrWhiteSpace(_currentProfile.AvatarUrl)) msg.AvatarUrl = _currentProfile.AvatarUrl;
                        if (_currentProfile.AvatarImage != null) msg.AvatarImage = _currentProfile.AvatarImage;
                    }

                    if (msg.UserId.HasValue && !string.IsNullOrWhiteSpace(msg.AvatarUrl) && msg.AvatarImage == null)
                    {
                        _ = msg.LoadAvatarImageAsync();
                    }

                    _messages.Add(msg);
                }

                EmptyChatText.Visibility = _messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                ScrollToBottom();
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatWidget] RefreshMessagesAsync error: {ex.Message}");
            }
            finally
            {
                ChatLoadingPanel.Visibility = Visibility.Collapsed;
                StopLoadingAnimation();
                _isLoading = false;
            }
        }

        private async Task RefreshMessagesSilentlyAsync()
        {
            try
            {
                var fetched = await CommunityChatService.GetRecentMessagesAsync(_currentDeviceId);
                if (fetched == null || fetched.Count == 0) return;

                long lastCurrentId = _messages.LastOrDefault()?.Id ?? 0;
                long lastFetchedId = fetched.LastOrDefault()?.Id ?? 0;

                if (lastCurrentId != lastFetchedId || _messages.Count != fetched.Count)
                {
                    _messages.Clear();
                    foreach (var msg in fetched)
                    {
                        msg.IsOwnMessage = !string.IsNullOrWhiteSpace(_currentDeviceId) &&
                                           string.Equals(msg.DeviceId, _currentDeviceId, StringComparison.OrdinalIgnoreCase);
                        msg.IsOnline = CommunityChatRealtimeClient.IsUserOnline(msg.SenderName);

                        if (msg.IsOwnMessage && _currentProfile != null)
                        {
                            if (_currentProfile.Id.HasValue) msg.UserId = _currentProfile.Id;
                            if (!string.IsNullOrWhiteSpace(_currentProfile.AvatarUrl)) msg.AvatarUrl = _currentProfile.AvatarUrl;
                            if (_currentProfile.AvatarImage != null) msg.AvatarImage = _currentProfile.AvatarImage;
                        }

                        if (msg.UserId.HasValue && !string.IsNullOrWhiteSpace(msg.AvatarUrl) && msg.AvatarImage == null)
                        {
                            _ = msg.LoadAvatarImageAsync();
                        }

                        _messages.Add(msg);
                    }
                    EmptyChatText.Visibility = _messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    ScrollToBottom();
                }
                else
                {
                    // Sync individual item properties (SenderName, Level, IsOnline, Avatars)
                    for (int i = 0; i < _messages.Count && i < fetched.Count; i++)
                    {
                        if (_messages[i].Id == fetched[i].Id)
                        {
                            if (fetched[i].ReactionsLoaded)
                                _messages[i].SetReactions(fetched[i].Reactions);

                            if (_messages[i].SenderName != fetched[i].SenderName)
                                _messages[i].SenderName = fetched[i].SenderName;
                            if (_messages[i].Level != fetched[i].Level)
                                _messages[i].Level = fetched[i].Level;
                            _messages[i].IsOnline = CommunityChatRealtimeClient.IsUserOnline(_messages[i].SenderName);

                            if (fetched[i].UserId.HasValue && _messages[i].UserId != fetched[i].UserId)
                                _messages[i].UserId = fetched[i].UserId;
                            if (!string.IsNullOrWhiteSpace(fetched[i].AvatarUrl) && _messages[i].AvatarUrl != fetched[i].AvatarUrl)
                                _messages[i].AvatarUrl = fetched[i].AvatarUrl;

                            if (_messages[i].IsOwnMessage && _currentProfile?.AvatarImage != null)
                            {
                                if (_messages[i].AvatarImage != _currentProfile.AvatarImage)
                                    _messages[i].AvatarImage = _currentProfile.AvatarImage;
                            }
                            else if (_messages[i].AvatarImage == null && _messages[i].UserId.HasValue && !string.IsNullOrWhiteSpace(_messages[i].AvatarUrl))
                            {
                                _ = _messages[i].LoadAvatarImageAsync();
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatWidget] RefreshMessagesSilentlyAsync error: {ex.Message}");
            }
        }

        private void ScrollToBottom()
        {
            Dispatcher.InvokeAsync(() =>
            {
                MessagesScrollViewer.ScrollToEnd();
            }, DispatcherPriority.Background);
        }

        private async void SendCurrentMessage()
        {
            if (_isSending) return;

            string text = ChatInputTextBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text)) return;

            if (_currentProfile == null || string.IsNullOrWhiteSpace(_currentProfile.DisplayName))
            {
                await CheckUserProfileStatusAsync();
                if (string.IsNullOrWhiteSpace(_currentProfile?.DisplayName))
                {
                    ModernMessageBox.Show("Please set your profile display name before sending messages.", "Attention", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            _isSending = true;
            SendChatBtn.IsEnabled = false;

            try
            {
                long? replyId = _activeReplyMessage?.Id;
                string? replySender = _activeReplyMessage?.SenderName;
                string? replyText = _activeReplyMessage?.Message;

                var (success, errorMsg, sentMessage) = await CommunityChatService.SendMessageAsync(
                    _currentProfile.DeviceId,
                    _currentProfile.DisplayName,
                    text,
                    _currentProfile.Level,
                    replyId,
                    replySender,
                    replyText
                );

                if (success)
                {
                    ChatInputTextBox.Text = string.Empty;
                    ClearReplyTarget();

                    CommunityChatRealtimeClient.RegisterOnlineUser(_currentProfile.DisplayName);

                    if (sentMessage != null)
                    {
                        sentMessage.IsOwnMessage = true;
                        sentMessage.IsOnline = true;
                        if (_currentProfile != null)
                        {
                            sentMessage.UserId = _currentProfile.Id;
                            sentMessage.AvatarUrl = _currentProfile.AvatarUrl;
                            sentMessage.AvatarImage = _currentProfile.AvatarImage;
                            sentMessage.Level = _currentProfile.Level;
                        }
                        _messages.Add(sentMessage);
                        while (_messages.Count > 50)
                        {
                            _messages.RemoveAt(0);
                        }
                        EmptyChatText.Visibility = Visibility.Collapsed;
                        ScrollToBottom();
                    }
                    else
                    {
                        await RefreshMessagesAsync();
                    }
                }
                else
                {
                    ModernMessageBox.Show(errorMsg ?? "Failed to send message.", "Chat Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatWidget] SendCurrentMessage error: {ex.Message}");
            }
            finally
            {
                _isSending = false;
                SendChatBtn.IsEnabled = true;
                ChatInputTextBox.Focus();
            }
        }

        // ========================================================
        // Delete Message Feature
        // ========================================================
        private async void DeleteCurrentMessage(ChatMessage? msg)
        {
            if (msg == null || msg.Id <= 0) return;

            if (string.IsNullOrWhiteSpace(_currentDeviceId) ||
                !string.Equals(msg.DeviceId, _currentDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                ShowChatToast("You can only delete your own messages.");
                return;
            }

            try
            {
                var (success, errorMsg) = await CommunityChatService.DeleteMessageAsync(msg.Id, _currentDeviceId);
                if (success)
                {
                    _messages.Remove(msg);
                    EmptyChatText.Visibility = _messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    ShowChatToast("Message deleted successfully");
                }
                else
                {
                    ShowChatToast(errorMsg ?? "Failed to delete message.");
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatWidget] DeleteCurrentMessage error: {ex.Message}");
                ShowChatToast("An error occurred while deleting the message.");
            }
        }

        private void DeleteMiniButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ChatMessage msg)
            {
                DeleteCurrentMessage(msg);
            }
        }

        private void DeleteContextMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ChatMessage msg)
            {
                DeleteCurrentMessage(msg);
            }
        }

        // ========================================================
        // Mini User Profile Card Features
        // ========================================================
        public void ShowMiniProfileCard(string? username)
        {
            if (string.IsNullOrWhiteSpace(username)) return;

            string cleanName = username.Trim().TrimStart('@');
            MiniCardDisplayName.Text = cleanName;
            MiniCardAvatarInitial.Text = cleanName.Length > 0 ? cleanName.Substring(0, 1).ToUpper() : "?";

            MiniCardAvatarImage.Source = null;
            MiniCardAvatarImage.Visibility = Visibility.Collapsed;
            MiniCardAvatarInitial.Visibility = Visibility.Visible;

            // Set default initial state from cached messages if available
            var cachedMsg = _messages.FirstOrDefault(m => string.Equals(m.SenderName, cleanName, StringComparison.OrdinalIgnoreCase));
            int initialLevel = cachedMsg?.Level ?? 2;
            bool isOnline = CommunityChatRealtimeClient.IsUserOnline(cleanName);
            SetMiniCardBadge(initialLevel, isOnline);
            if (cachedMsg?.AvatarImage != null)
            {
                MiniCardAvatarImage.Source = cachedMsg.AvatarImage;
                MiniCardAvatarImage.Visibility = Visibility.Visible;
                MiniCardAvatarInitial.Visibility = Visibility.Collapsed;
            }
            MiniCardBioText.Text = "Loading user profile...";

            // Show in-drawer overlay
            MiniProfileCardOverlay.Visibility = Visibility.Visible;

            // Fetch full profile info asynchronously
            Task.Run(async () =>
            {
                var profile = await CommunityChatService.GetUserProfileByNameAsync(cleanName);
                System.Windows.Media.ImageSource? avatarImg = null;
                if (profile != null && profile.Id.HasValue && !string.IsNullOrWhiteSpace(profile.AvatarUrl))
                {
                    avatarImg = await Services.Profile.ProfilePictureCacheService.GetAvatarAsync(profile.Id.Value, profile.AvatarUrl);
                }

                Dispatcher.Invoke(() =>
                {
                    if (MiniProfileCardOverlay.Visibility == Visibility.Visible &&
                        string.Equals(MiniCardDisplayName.Text, cleanName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (profile != null)
                        {
                            MiniCardBioText.Text = !string.IsNullOrWhiteSpace(profile.Bio) ? profile.Bio : "No bio description.";
                            SetMiniCardBadge(profile.Level, CommunityChatRealtimeClient.IsUserOnline(cleanName));
                            if (avatarImg != null)
                            {
                                MiniCardAvatarImage.Source = avatarImg;
                                MiniCardAvatarImage.Visibility = Visibility.Visible;
                                MiniCardAvatarInitial.Visibility = Visibility.Collapsed;
                            }
                        }
                        else
                        {
                            MiniCardBioText.Text = "No bio description available.";
                        }
                    }
                });
            });
        }

        private void SetMiniCardBadge(int level, bool isOnline)
        {
            MiniCardOnlineDot.Visibility = isOnline ? Visibility.Visible : Visibility.Collapsed;

            switch (level)
            {
                case 0: // Admin
                    MiniCardLevelText.Text = "ADMIN";
                    MiniCardLevelBadge.Background = new SolidColorBrush(Color.FromRgb(239, 68, 68)); // Red
                    MiniCardAvatarBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
                    MiniCardLevelBadge.Visibility = Visibility.Visible;
                    break;
                case 1: // Supporter
                    MiniCardLevelText.Text = "SUPPORTER";
                    MiniCardLevelBadge.Background = new SolidColorBrush(Color.FromRgb(16, 185, 129)); // Green
                    MiniCardAvatarBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                    MiniCardLevelBadge.Visibility = Visibility.Visible;
                    break;
                case 3: // Moderator
                    MiniCardLevelText.Text = "MODERATOR";
                    MiniCardLevelBadge.Background = new SolidColorBrush(Color.FromRgb(59, 130, 246)); // Blue
                    MiniCardAvatarBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(59, 130, 246));
                    MiniCardLevelBadge.Visibility = Visibility.Visible;
                    break;
                case 2: // Member
                default:
                    MiniCardLevelText.Text = "MEMBER";
                    MiniCardLevelBadge.Background = new SolidColorBrush(Color.FromRgb(107, 114, 128)); // Gray / Abu
                    MiniCardAvatarBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(156, 163, 175));
                    MiniCardLevelBadge.Visibility = Visibility.Visible;
                    break;
            }
        }

        private void MiniProfileCardOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            MiniProfileCardOverlay.Visibility = Visibility.Collapsed;
        }

        private void MiniProfileCardContent_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true; // Prevent closing when clicking card body
        }

        private void MiniCardCloseBtn_Click(object sender, RoutedEventArgs e)
        {
            MiniProfileCardOverlay.Visibility = Visibility.Collapsed;
        }

        private void MiniCardMentionBtn_Click(object sender, RoutedEventArgs e)
        {
            string name = MiniCardDisplayName.Text?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(name))
            {
                SwitchToChatTab();
                TagUser(name);
            }
            MiniProfileCardOverlay.Visibility = Visibility.Collapsed;
        }

        private void MiniCardCopyNameBtn_Click(object sender, RoutedEventArgs e)
        {
            string name = MiniCardDisplayName.Text?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(name))
            {
                try
                {
                    Clipboard.SetText(name);
                    ShowChatToast("Name copied to clipboard");
                }
                catch { }
            }
            MiniProfileCardOverlay.Visibility = Visibility.Collapsed;
        }

        private void SenderAvatar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ChatMessage msg && !string.IsNullOrWhiteSpace(msg.SenderName))
            {
                ShowMiniProfileCard(msg.SenderName);
                e.Handled = true;
            }
        }

        private void SenderName_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ChatMessage msg && !string.IsNullOrWhiteSpace(msg.SenderName))
            {
                ShowMiniProfileCard(msg.SenderName);
                e.Handled = true;
            }
        }

        private void ViewProfileContextMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ChatMessage msg && !string.IsNullOrWhiteSpace(msg.SenderName))
            {
                ShowMiniProfileCard(msg.SenderName);
            }
        }

        // ========================================================
        // Reply, Copy & Jump Navigation Features
        // ========================================================
        private DispatcherTimer? _toastTimer;

        public void ShowChatToast(string message)
        {
            if (ChatToastNotification == null || ChatToastText == null) return;

            ChatToastText.Text = message;
            ChatToastNotification.Visibility = Visibility.Visible;

            _toastTimer?.Stop();
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            _toastTimer.Tick += (s, e) =>
            {
                _toastTimer?.Stop();
                ChatToastNotification.Visibility = Visibility.Collapsed;
            };
            _toastTimer.Start();
        }

        private void SetReplyTarget(ChatMessage? msg)
        {
            if (msg == null) return;
            _activeReplyMessage = msg;
            ReplyTargetSenderText.Text = $"Replying to @{msg.SenderName}";
            ReplyTargetSnippetText.Text = msg.ReplySnippet.Length > 0 ? msg.ReplySnippet : msg.Message;
            ReplyPreviewBar.Visibility = Visibility.Visible;
            SwitchToChatTab();
            ChatInputTextBox.Focus();
        }

        private void ClearReplyTarget()
        {
            _activeReplyMessage = null;
            ReplyPreviewBar.Visibility = Visibility.Collapsed;
        }

        private void CopyMessage(ChatMessage? msg)
        {
            if (msg == null || string.IsNullOrWhiteSpace(msg.Message)) return;
            try
            {
                Clipboard.SetText(msg.Message);
                ShowChatToast("Message copied to clipboard");
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatWidget] CopyMessage error: {ex.Message}");
            }
        }

        private void ReplyMiniButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ChatMessage msg)
            {
                SetReplyTarget(msg);
            }
        }

        private void CopyMiniButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ChatMessage msg)
            {
                CopyMessage(msg);
            }
        }

        private void ReplyContextMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ChatMessage msg)
            {
                SetReplyTarget(msg);
            }
        }

        private void CopyContextMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ChatMessage msg)
            {
                CopyMessage(msg);
            }
        }

        private void CancelReplyBtn_Click(object sender, RoutedEventArgs e)
        {
            ClearReplyTarget();
        }

        private void ReplyQuoteBlock_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ChatMessage msg && msg.ReplyToId.HasValue && msg.ReplyToId.Value > 0)
            {
                ScrollToAndHighlightMessage(msg.ReplyToId.Value);
                e.Handled = true;
            }
        }

        public void ScrollToAndHighlightMessage(long targetMessageId)
        {
            var targetMsg = _messages.FirstOrDefault(m => m.Id == targetMessageId);
            if (targetMsg == null)
            {
                ShowChatToast("Pesan yang dibalas berada di luar riwayat pesan terkini.");
                return;
            }

            SwitchToChatTab();

            var container = MessagesItemsControl.ItemContainerGenerator.ContainerFromItem(targetMsg) as FrameworkElement;
            if (container == null)
            {
                MessagesItemsControl.UpdateLayout();
                container = MessagesItemsControl.ItemContainerGenerator.ContainerFromItem(targetMsg) as FrameworkElement;
            }

            if (container != null)
            {
                container.BringIntoView();
            }

            // Animate highlight
            foreach (var m in _messages)
            {
                m.IsHighlighted = (m.Id == targetMessageId);
            }

            Task.Delay(1800).ContinueWith(_ =>
            {
                Dispatcher.Invoke(() =>
                {
                    targetMsg.IsHighlighted = false;
                });
            });
        }

        public void TagUser(string senderName)
        {
            if (string.IsNullOrWhiteSpace(senderName)) return;

            SwitchToChatTab();

            string cleanName = senderName.Trim().TrimStart('@');
            string currentText = ChatInputTextBox.Text ?? string.Empty;

            if (string.IsNullOrWhiteSpace(currentText))
            {
                ChatInputTextBox.Text = $"@{cleanName} ";
            }
            else
            {
                if (!currentText.EndsWith(" "))
                {
                    ChatInputTextBox.Text += " ";
                }
                ChatInputTextBox.Text += $"@{cleanName} ";
            }

            SetChatInputCaretIndex(ChatInputTextBox.Text.Length);
            ChatInputTextBox.Focus();
        }

        // ========================================================
        // Online Presence & Header Tabs
        // ========================================================
        private async Task RefreshOnlinePresenceAsync()
        {
            try
            {
                // 1. Send heartbeat for current user (aligned with 15s timer tick)
                if (!string.IsNullOrWhiteSpace(_currentDeviceId) && (DateTime.UtcNow - _lastHeartbeatSent).TotalSeconds >= 14)
                {
                    _lastHeartbeatSent = DateTime.UtcNow;
                    await CommunityChatService.SendHeartbeatAsync(_currentDeviceId);
                }

                // If chat drawer is not open, still refresh online user count & status indicators
                if (!IsExpanded)
                {
                    var onlineOnly = await CommunityChatService.GetOnlineUsersAsync();
                    var onlineOnlyNames = onlineOnly
                        .Where(u => !string.IsNullOrWhiteSpace(u.DisplayName))
                        .Select(u => u.DisplayName.Trim().TrimStart('@'))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

                    foreach (var live in CommunityChatRealtimeClient.GetLivePresenceUsers())
                    {
                        if (!string.IsNullOrWhiteSpace(live.DisplayName))
                            onlineOnlyNames.Add(live.DisplayName.Trim().TrimStart('@'));
                    }

                    if (_currentProfile != null && !string.IsNullOrWhiteSpace(_currentProfile.DisplayName))
                        onlineOnlyNames.Add(_currentProfile.DisplayName.Trim().TrimStart('@'));

                    CommunityChatRealtimeClient.SetOnlineUsers(onlineOnlyNames);
                    return;
                }

                // 2. Fetch all users directory (online + offline) and merge live WebSocket presence
                var allUsers = await CommunityChatService.GetAllUsersDirectoryAsync(100);
                foreach (var u in allUsers)
                {
                    if (!u.IsOnline && CommunityChatRealtimeClient.IsDeviceOrNamePresent(u.DeviceId, u.DisplayName))
                    {
                        u.IsOnline = true;
                        u.LastSeen = DateTime.UtcNow;
                    }
                }
                foreach (var live in CommunityChatRealtimeClient.GetLivePresenceUsers())
                {
                    if (!string.IsNullOrWhiteSpace(live.DisplayName) && !allUsers.Any(u => IsSameProfile(u, live)))
                        allUsers.Insert(0, live);
                }

                // 3. Ensure current user is present if logged in and marked online
                if (_currentProfile != null && !string.IsNullOrWhiteSpace(_currentProfile.DisplayName))
                {
                    var existingCurrent = allUsers.FirstOrDefault(u => string.Equals(u.DisplayName, _currentProfile.DisplayName, StringComparison.OrdinalIgnoreCase));
                    if (existingCurrent != null)
                    {
                        existingCurrent.IsOnline = true;
                        existingCurrent.LastSeen = DateTime.UtcNow;
                        if (existingCurrent.AvatarImage == null && _currentProfile.AvatarImage != null)
                        {
                            existingCurrent.AvatarImage = _currentProfile.AvatarImage;
                        }
                    }
                    else
                    {
                        var selfCopy = new UserProfile
                        {
                            Id = _currentProfile.Id,
                            DeviceId = _currentProfile.DeviceId,
                            DisplayName = _currentProfile.DisplayName,
                            Bio = _currentProfile.Bio,
                            Level = _currentProfile.Level,
                            AvatarUrl = _currentProfile.AvatarUrl,
                            AvatarImage = _currentProfile.AvatarImage,
                            IsOnline = true,
                            LastSeen = DateTime.UtcNow
                        };
                        allUsers.Insert(0, selfCopy);
                    }
                }

                // 4. Update online usernames set for fast lookup
                var onlineUsers = allUsers.Where(u => u.IsOnline).ToList();
                var offlineUsers = allUsers.Where(u => !u.IsOnline).ToList();

                var onlineNames = onlineUsers
                    .Where(u => !string.IsNullOrWhiteSpace(u.DisplayName))
                    .Select(u => u.DisplayName.Trim().TrimStart('@'))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                CommunityChatRealtimeClient.SetOnlineUsers(onlineNames);

                // 5. Sort online and offline users: Role rank (Admin > Mod > Supporter > Member), then DisplayName A-Z
                var sortedOnline = onlineUsers
                    .OrderBy(u => u.RoleRank)
                    .ThenBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var sortedOffline = offlineUsers
                    .OrderBy(u => u.RoleRank)
                    .ThenBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                // 6. Reconcile profiles in place so LastSeen and online state notify the UI
                // without replacing every row on each heartbeat.
                ReconcileDirectoryCollection(_onlineUsersList, sortedOnline);
                ReconcileDirectoryCollection(_offlineUsersList, sortedOffline);
                foreach (var user in _offlineUsersList)
                    user.RefreshLastSeenText();

                // 7. Update UI headers & counters
                OnlineSectionTitle.Text = $"ONLINE — {_onlineUsersList.Count}";
                OfflineSectionTitle.Text = $"OFFLINE — {_offlineUsersList.Count}";
                OnlineSectionHeader.Visibility = _onlineUsersList.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                OfflineSectionHeader.Visibility = _offlineUsersList.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

                UpdateOnlineCountDisplay(_onlineUsersList.Count);
                UpdateOnlineStatusOnMessages(onlineNames);
                SyncAvatarsToMessages(allUsers);

                EmptyOnlineUsersText.Visibility = (_onlineUsersList.Count == 0 && _offlineUsersList.Count == 0)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatWidget] RefreshOnlinePresenceAsync error: {ex.Message}");
            }
        }

        private static void ReconcileDirectoryCollection(
            ObservableCollection<UserProfile> current,
            IReadOnlyList<UserProfile> desired)
        {
            bool sameOrder = current.Count == desired.Count &&
                current.Zip(desired, IsSameProfile).All(isSame => isSame);

            if (!sameOrder)
            {
                current.Clear();
                foreach (var profile in desired)
                    current.Add(profile);
                return;
            }

            for (int i = 0; i < current.Count; i++)
            {
                var target = current[i];
                var source = desired[i];
                target.Id = source.Id;
                target.DeviceId = source.DeviceId;
                target.DisplayName = source.DisplayName;
                target.Bio = source.Bio;
                target.Level = source.Level;
                target.LastSeen = source.LastSeen;
                target.IsOnline = source.IsOnline;

                if (!string.Equals(target.AvatarUrl, source.AvatarUrl, StringComparison.OrdinalIgnoreCase))
                    target.AvatarUrl = source.AvatarUrl;
                if (target.AvatarImage == null && source.AvatarImage != null)
                    target.AvatarImage = source.AvatarImage;
            }
        }

        private void SyncAvatarsToMessages(List<UserProfile> allUsers)
        {
            if (allUsers == null || allUsers.Count == 0 || _messages.Count == 0) return;

            var userByName = new Dictionary<string, UserProfile>(StringComparer.OrdinalIgnoreCase);
            var userByDev = new Dictionary<string, UserProfile>(StringComparer.OrdinalIgnoreCase);

            foreach (var u in allUsers)
            {
                if (!string.IsNullOrWhiteSpace(u.DisplayName))
                {
                    var clean = u.DisplayName.Trim().TrimStart('@');
                    if (!userByName.TryGetValue(clean, out var existing) || (string.IsNullOrWhiteSpace(existing.AvatarUrl) && !string.IsNullOrWhiteSpace(u.AvatarUrl)))
                    {
                        userByName[clean] = u;
                    }
                }
                if (DeviceIdentifier.IsValidDeviceId(u.DeviceId))
                {
                    if (!userByDev.TryGetValue(u.DeviceId, out var existing) || (string.IsNullOrWhiteSpace(existing.AvatarUrl) && !string.IsNullOrWhiteSpace(u.AvatarUrl)))
                    {
                        userByDev[u.DeviceId] = u;
                    }
                }
            }

            foreach (var msg in _messages)
            {
                UserProfile? match = null;
                if (!string.IsNullOrWhiteSpace(msg.SenderName))
                {
                    userByName.TryGetValue(msg.SenderName.Trim().TrimStart('@'), out match);
                }
                if (match == null && DeviceIdentifier.IsValidDeviceId(msg.DeviceId))
                {
                    userByDev.TryGetValue(msg.DeviceId, out match);
                }

                if (match != null)
                {
                    if (match.Id.HasValue && msg.UserId != match.Id)
                    {
                        msg.UserId = match.Id;
                    }
                    if (!string.IsNullOrWhiteSpace(match.AvatarUrl) && msg.AvatarUrl != match.AvatarUrl)
                    {
                        msg.AvatarUrl = match.AvatarUrl;
                    }
                    if (match.AvatarImage != null && msg.AvatarImage != match.AvatarImage)
                    {
                        msg.AvatarImage = match.AvatarImage;
                    }
                    else if (msg.AvatarImage == null && msg.UserId.HasValue && !string.IsNullOrWhiteSpace(msg.AvatarUrl))
                    {
                        _ = msg.LoadAvatarImageAsync();
                    }
                }
            }
        }

        private void UpdateOnlineStatusOnMessages(HashSet<string> onlineUsers)
        {
            foreach (var m in _messages)
            {
                m.IsOnline = !string.IsNullOrWhiteSpace(m.SenderName) && onlineUsers.Contains(m.SenderName.Trim().TrimStart('@'));
            }
        }

        private void UpdateOnlineCountDisplay(int count)
        {
            OnlineCountText.Text = $"Online ({count})";
        }

        public void SwitchToChatTab()
        {
            ChatViewPanel.Visibility = Visibility.Visible;
            OnlineUsersViewPanel.Visibility = Visibility.Collapsed;

            TabChatBtn.Background = Application.Current?.TryFindResource("SelectedBrush") as Brush
                ?? Application.Current?.TryFindResource("ButtonBackgroundBrush") as Brush
                ?? Brushes.Transparent;
            TabChatBtn.Foreground = Application.Current?.TryFindResource("ForegroundBrush") as Brush ?? Brushes.White;
            TabOnlineBtn.Background = Brushes.Transparent;
            TabOnlineBtn.Foreground = Application.Current?.TryFindResource("MutedForegroundBrush") as Brush ?? Brushes.Gray;
        }

        public void SwitchToOnlineTab()
        {
            ChatViewPanel.Visibility = Visibility.Collapsed;
            OnlineUsersViewPanel.Visibility = Visibility.Visible;

            TabOnlineBtn.Background = Application.Current?.TryFindResource("SelectedBrush") as Brush
                ?? Application.Current?.TryFindResource("ButtonBackgroundBrush") as Brush
                ?? Brushes.Transparent;
            TabOnlineBtn.Foreground = Application.Current?.TryFindResource("ForegroundBrush") as Brush ?? Brushes.White;
            TabChatBtn.Background = Brushes.Transparent;
            TabChatBtn.Foreground = Application.Current?.TryFindResource("MutedForegroundBrush") as Brush ?? Brushes.Gray;

            Task.Run(async () =>
            {
                await Dispatcher.InvokeAsync(async () => await RefreshOnlinePresenceAsync());
            });
        }

        private void TabChatBtn_Click(object sender, RoutedEventArgs e)
        {
            SwitchToChatTab();
        }

        private void TabOnlineBtn_Click(object sender, RoutedEventArgs e)
        {
            SwitchToOnlineTab();
        }

        private void OnlineUserTagBtn_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is UserProfile user && !string.IsNullOrWhiteSpace(user.DisplayName))
            {
                TagUser(user.DisplayName);
            }
        }

        private void OnlineUserItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is UserProfile user && !string.IsNullOrWhiteSpace(user.DisplayName))
            {
                ShowMiniProfileCard(user.DisplayName);
                e.Handled = true;
            }
        }

        // ========================================================
        // Mention Popup Autocomplete Logic
        // ========================================================
        private string GetChatInputTextUntil(TextPointer end)
        {
            var start = ChatInputTextBox.Document.ContentStart;
            var text = new StringBuilder();

            for (var position = start;
                 position != null && position.CompareTo(end) < 0;)
            {
                var next = position.GetNextContextPosition(LogicalDirection.Forward);
                if (next == null)
                    break;

                var segmentEnd = next.CompareTo(end) < 0 ? next : end;
                switch (position.GetPointerContext(LogicalDirection.Forward))
                {
                    case TextPointerContext.ElementStart:
                        if (position.GetAdjacentElement(LogicalDirection.Forward) is EmojiInline emoji)
                            text.Append(emoji.Text);
                        break;
                    case TextPointerContext.Text:
                        text.Append(new TextRange(position, segmentEnd).Text);
                        break;
                }

                position = next;
            }

            return text.ToString();
        }

        private int GetChatInputCaretIndex()
        {
            return GetChatInputTextUntil(ChatInputTextBox.CaretPosition).Length;
        }

        private TextPointer GetChatInputPositionAtIndex(int index)
        {
            index = Math.Clamp(index, 0, (ChatInputTextBox.Text ?? string.Empty).Length);
            int currentIndex = 0;

            for (var position = ChatInputTextBox.Document.ContentStart;
                 position != null;)
            {
                var context = position.GetPointerContext(LogicalDirection.Forward);
                if (context == TextPointerContext.Text)
                {
                    var run = position.GetTextInRun(LogicalDirection.Forward);
                    if (index <= currentIndex + run.Length)
                        return position.GetPositionAtOffset(index - currentIndex, LogicalDirection.Forward) ?? position;

                    currentIndex += run.Length;
                }
                else if (context == TextPointerContext.ElementStart &&
                         position.GetAdjacentElement(LogicalDirection.Forward) is EmojiInline emoji)
                {
                    if (index <= currentIndex)
                        return position;

                    if (index < currentIndex + emoji.Text.Length)
                        return index - currentIndex < emoji.Text.Length / 2 ? position : emoji.ElementEnd;

                    currentIndex += emoji.Text.Length;
                }

                position = position.GetNextContextPosition(LogicalDirection.Forward);
            }

            return ChatInputTextBox.Document.ContentEnd;
        }

        private void SetChatInputCaretIndex(int index)
        {
            ChatInputTextBox.CaretPosition = GetChatInputPositionAtIndex(index);
        }

        private void ChatInputTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isNormalizingChatInput && ChatInputTextBox.Text.Length > MaxChatMessageLength)
            {
                int caretIndex = GetChatInputCaretIndex();
                _isNormalizingChatInput = true;
                try
                {
                    ChatInputTextBox.Text = ChatInputTextBox.Text.Substring(0, MaxChatMessageLength);
                    SetChatInputCaretIndex(Math.Min(caretIndex, MaxChatMessageLength));
                }
                finally
                {
                    _isNormalizingChatInput = false;
                }
                return;
            }

            if (_isUpdatingMentionList) return;

            try
            {
                string text = ChatInputTextBox.Text ?? string.Empty;
                int caret = GetChatInputCaretIndex();

                if (caret > 0 && caret <= text.Length)
                {
                    int lastAt = text.LastIndexOf('@', caret - 1);
                    if (lastAt >= 0)
                    {
                        // Ensure '@' is at start of line or preceded by whitespace
                        if (lastAt == 0 || char.IsWhiteSpace(text[lastAt - 1]))
                        {
                            string query = text.Substring(lastAt + 1, caret - (lastAt + 1));
                            if (!query.Contains(' ') && !query.Contains('\n') && !query.Contains('\t'))
                            {
                                _pendingMentionQuery = query;
                                _mentionDebounceTimer.Stop();
                                _mentionDebounceTimer.Start();
                                return;
                            }
                        }
                    }
                }

                _mentionDebounceTimer.Stop();
                MentionSuggestionPopup.IsOpen = false;
            }
            catch
            {
                MentionSuggestionPopup.IsOpen = false;
            }
        }

        private async Task ExecuteMentionSearchAsync(string query)
        {
            try
            {
                // 1. Search from Supabase user_profiles (all database users)
                var dbProfiles = await CommunityChatService.SearchUsersAsync(query, 3);
                var candidates = new List<MentionCandidate>();

                if (dbProfiles != null && dbProfiles.Count > 0)
                {
                    foreach (var p in dbProfiles)
                    {
                        if (!string.IsNullOrWhiteSpace(p.DisplayName) &&
                            !candidates.Any(c => string.Equals(c.SenderName, p.DisplayName, StringComparison.OrdinalIgnoreCase)))
                        {
                            candidates.Add(new MentionCandidate
                            {
                                SenderName = p.DisplayName,
                                Level = p.Level
                            });
                        }
                    }
                }

                // 2. Fallback to recent in-memory messages if DB query yielded fewer than 3
                if (candidates.Count < 3)
                {
                    var localMatches = _messages
                        .Where(m => !string.IsNullOrWhiteSpace(m.SenderName))
                        .Where(m => string.IsNullOrWhiteSpace(query) || m.SenderName.Contains(query, StringComparison.OrdinalIgnoreCase))
                        .GroupBy(m => m.SenderName, StringComparer.OrdinalIgnoreCase)
                        .Select(g => new MentionCandidate { SenderName = g.Key, Level = g.First().Level });

                    foreach (var m in localMatches)
                    {
                        if (!candidates.Any(c => string.Equals(c.SenderName, m.SenderName, StringComparison.OrdinalIgnoreCase)))
                        {
                            candidates.Add(m);
                            if (candidates.Count >= 3) break;
                        }
                    }
                }

                _isUpdatingMentionList = true;
                try
                {
                    if (candidates.Count > 0)
                    {
                        MentionListBox.ItemsSource = candidates.Take(3).ToList();
                        MentionListBox.SelectedIndex = 0;
                        MentionSuggestionPopup.IsOpen = true;
                    }
                    else
                    {
                        MentionSuggestionPopup.IsOpen = false;
                    }
                }
                finally
                {
                    _isUpdatingMentionList = false;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatWidget] ExecuteMentionSearchAsync error: {ex.Message}");
                MentionSuggestionPopup.IsOpen = false;
            }
        }

        private void InsertMentionCandidate(string senderName)
        {
            if (string.IsNullOrWhiteSpace(senderName)) return;

            _isUpdatingMentionList = true;
            try
            {
                int caret = GetChatInputCaretIndex();
                string text = ChatInputTextBox.Text ?? string.Empty;
                int lastAt = -1;
                if (caret > 0 && caret <= text.Length)
                {
                    lastAt = text.LastIndexOf('@', caret - 1);
                }

                if (lastAt >= 0)
                {
                    string before = text.Substring(0, lastAt);
                    string after = (caret < text.Length) ? text.Substring(caret) : string.Empty;
                    string inserted = $"@{senderName} ";
                    ChatInputTextBox.Text = before + inserted + after;
                    SetChatInputCaretIndex((before + inserted).Length);
                }
                else
                {
                    TagUser(senderName);
                }

                MentionSuggestionPopup.IsOpen = false;
                ChatInputTextBox.Focus();
            }
            finally
            {
                _isUpdatingMentionList = false;
            }
        }

        private void MentionItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is MentionCandidate cand)
            {
                InsertMentionCandidate(cand.SenderName);
                e.Handled = true;
            }
        }

        private void ChatInputTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (MentionSuggestionPopup.IsOpen)
            {
                if (e.Key == Key.Down)
                {
                    if (MentionListBox.SelectedIndex < MentionListBox.Items.Count - 1)
                    {
                        MentionListBox.SelectedIndex++;
                        MentionListBox.ScrollIntoView(MentionListBox.SelectedItem);
                    }
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Up)
                {
                    if (MentionListBox.SelectedIndex > 0)
                    {
                        MentionListBox.SelectedIndex--;
                        MentionListBox.ScrollIntoView(MentionListBox.SelectedItem);
                    }
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Enter || e.Key == Key.Tab)
                {
                    if (MentionListBox.SelectedItem is MentionCandidate sel)
                    {
                        InsertMentionCandidate(sel.SenderName);
                        e.Handled = true;
                        return;
                    }
                }
                if (e.Key == Key.Escape)
                {
                    MentionSuggestionPopup.IsOpen = false;
                    e.Handled = true;
                    return;
                }
            }

            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                SendCurrentMessage();
            }
        }

        private void MentionListBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter || e.Key == Key.Tab)
            {
                if (MentionListBox.SelectedItem is MentionCandidate sel)
                {
                    InsertMentionCandidate(sel.SenderName);
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Escape)
            {
                MentionSuggestionPopup.IsOpen = false;
                ChatInputTextBox.Focus();
                e.Handled = true;
            }
        }

        // ========================================================
        // Widget Controls & Profile Settings
        // ========================================================
        private void CollapseChatBtn_Click(object sender, RoutedEventArgs e)
        {
            Collapse();
        }

        private async void RefreshChatBtn_Click(object sender, RoutedEventArgs e)
        {
            await RefreshMessagesAsync();
            await RefreshOnlinePresenceAsync();
        }

        private void SendChatBtn_Click(object sender, RoutedEventArgs e)
        {
            SendCurrentMessage();
        }

        private void EmojiPickerButton_Click(object sender, RoutedEventArgs e)
        {
            if (EmojiPickerPopup.IsOpen)
            {
                CloseEmojiPicker();
                return;
            }

            _reactionTargetMessage = null;
            EmojiPickerPopup.PlacementTarget = ChatInputContainer;
            _emojiSelectionStart = GetChatInputTextUntil(ChatInputTextBox.Selection.Start).Length;
            _emojiSelectionLength = ChatInputTextBox.Selection.Text.Length;
            EmojiPickerPopup.IsOpen = true;
        }

        private void AddReactionButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.DataContext is not ChatMessage message)
                return;

            if (EmojiPickerPopup.IsOpen && ReferenceEquals(_reactionTargetMessage, message))
            {
                CloseEmojiPicker();
                return;
            }

            _reactionTargetMessage = message;
            EmojiPickerPopup.PlacementTarget = button;
            EmojiPickerPopup.IsOpen = true;
        }

        private async void ChatReactionButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not ChatReactionSummary reaction)
                return;

            var message = _messages.FirstOrDefault(item => item.Id == reaction.MessageId);
            if (message != null)
                await ToggleMessageReactionAsync(message, reaction.Emoji);
        }

        private async Task ToggleMessageReactionAsync(ChatMessage message, string emoji)
        {
            if (message.Id <= 0 || string.IsNullOrWhiteSpace(_currentDeviceId))
            {
                ShowChatToast("Your device is not ready to react.");
                return;
            }

            var key = message.Id;
            if (!_pendingReactionToggles.Add(key))
                return;

            try
            {
                var reaction = message.Reactions.FirstOrDefault(item => item.Emoji == emoji);
                bool addReaction = reaction?.IsSelected != true;
                var result = await CommunityChatService.SetMessageReactionAsync(
                    message.Id,
                    _currentDeviceId,
                    emoji,
                    addReaction);

                if (!result.Success)
                {
                    ShowChatToast(result.ErrorMessage ?? "Failed to save reaction.");
                    return;
                }

                if (addReaction)
                {
                    var previousReaction = message.Reactions.FirstOrDefault(item => item.IsSelected);
                    if (previousReaction != null && !ReferenceEquals(previousReaction, reaction))
                    {
                        previousReaction.Count--;
                        if (previousReaction.Count <= 0)
                            message.Reactions.Remove(previousReaction);
                        else
                            previousReaction.IsSelected = false;
                    }

                    if (reaction == null)
                    {
                        message.Reactions.Add(new ChatReactionSummary
                        {
                            MessageId = message.Id,
                            Emoji = emoji,
                            Count = 1,
                            IsSelected = true
                        });
                    }
                    else
                    {
                        reaction.Count++;
                        reaction.IsSelected = true;
                    }
                }
                else if (reaction != null)
                {
                    reaction.Count--;
                    if (reaction.Count <= 0)
                        message.Reactions.Remove(reaction);
                    else
                        reaction.IsSelected = false;
                }
            }
            finally
            {
                _pendingReactionToggles.Remove(key);
            }
        }

        private async void EmojiPickerItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not string emoji)
                return;

            if (_reactionTargetMessage != null)
            {
                var targetMessage = _reactionTargetMessage;
                CloseEmojiPicker();
                await ToggleMessageReactionAsync(targetMessage, emoji);
                return;
            }

            string text = ChatInputTextBox.Text ?? string.Empty;
            int start = Math.Clamp(_emojiSelectionStart, 0, text.Length);
            int length = Math.Clamp(_emojiSelectionLength, 0, text.Length - start);
            string updatedText = text.Remove(start, length).Insert(start, emoji);

            if (updatedText.Length > MaxChatMessageLength)
            {
                ChatInputTextBox.Focus();
                ShowChatToast("Message has reached the maximum length.");
                return;
            }

            ChatInputTextBox.Text = updatedText;
            SetChatInputCaretIndex(start + emoji.Length);
            _emojiSelectionStart = start + emoji.Length;
            _emojiSelectionLength = 0;
            ChatInputTextBox.Focus();
        }

        private void SetProfileNameBtn_Click(object sender, RoutedEventArgs e)
        {
            WindowNavigator.ShowCustomizeProfileModal(onSaved: async () =>
            {
                await CheckUserProfileStatusAsync();
            });
        }

    }
}
