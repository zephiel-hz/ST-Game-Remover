using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Collections.ObjectModel;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Profile;
using SteamPluginManager.Services.Steam;
using SteamPluginManager.Services.Security;
using SteamPluginManager;

namespace SteamPluginManager.Views
{
    public partial class DevView : UserControl
    {
        private readonly List<DevManifestGame> _allGames = new();
        private readonly List<DevTokenRevokeItem> _allTokens = new();
        private readonly List<DevDeviceAccessItem> _allDevices = new();
        private readonly List<DevBlockedItem> _allBlocked = new();
        private readonly List<DevUserItem> _allUsers = new();
        private readonly List<DevStorageFileItem> _allGameBypassFiles = new();
        private readonly List<DevStorageFileItem> _allOnlineFixFiles = new();
        private long _totalGameBypassBytes = 0;
        private long _totalOnlineFixBytes = 0;
        private string _activeStorageCategory = "gamebypass";
        private string _selectedStorageCategory = "ALL";
        private readonly List<CustomLaunchTutorial> _allTutorials = new();
        private readonly ObservableCollection<CustomLaunchTutorial> _filteredTutorials = new();
        private readonly ObservableCollection<TutorialStep> _editingSteps = new();
        private List<SidebarFeatureVisibility> _sidebarVisibilitySettings = new();
        private CustomLaunchTutorial? _selectedTutorial;
        private string _selectedTutorialPlatformFilter = "ALL";
        private bool _requestCredentialsLoaded;

        private DevUserItem? _selectedUser;
        private UserProfile? _currentAdminProfile;

        private static readonly JsonSerializerOptions _jsonOpts = new() { PropertyNameCaseInsensitive = true };

        public DevView()
        {
            InitializeComponent();
            TutorialsListBox.ItemsSource = _filteredTutorials;
            EditorStepsItemsControl.ItemsSource = _editingSteps;
            Loaded += DevView_Loaded;
        }

        private async void DevView_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                // Security check: ensure user is Admin (Level 0)
                _currentAdminProfile = await DashboardView.LoadUserProfileForEditingAsync();
                if (_currentAdminProfile == null || !_currentAdminProfile.IsAdmin)
                {
                    Logger.Log("[DevView] Unauthorized access attempt blocked.");
                    ModernMessageBox.ShowError(
                        "Halaman Dev Console ini hanya dapat diakses oleh Administrator dengan Level 0.",
                        "Akses Ditolak"
                    );
                    WindowNavigator.NavigateToDashboard();
                    return;
                }

                if (!await EnsureAdminSessionAuthenticatedAsync())
                {
                    Logger.Log("[DevView] Admin passphrase verification cancelled or failed.");
                    WindowNavigator.NavigateToDashboard();
                    return;
                }

                LogConsole($"[DevConsole] Admin session initialized for '{_currentAdminProfile.DisplayName}' (Level {_currentAdminProfile.Level}).");
                await RefreshAllDataAsync();
            }
            catch (Exception ex)
            {
                Logger.Log($"[DevView] Load error: {ex.Message}");
            }
        }

        private async Task<bool> EnsureAdminSessionAuthenticatedAsync()
        {
            while (true)
            {
                if (!AdminSessionService.HasAdminSecret)
                {
                    string? enteredSecret = PromptAdminPassphrase();
                    if (string.IsNullOrWhiteSpace(enteredSecret))
                    {
                        return false;
                    }
                    AdminSessionService.SetAdminSecret(enteredSecret);
                }

                try
                {
                    await EdgeFunctionClient.PostJsonAsync(
                        "admin-ops",
                        new
                        {
                            action = "verify-session",
                            deviceId = DeviceIdentifier.GetDeviceId()
                        },
                        requireAdminSecret: true);
                    return true;
                }
                catch (Exception ex)
                {
                    AdminSessionService.Clear();
                    bool retry = ModernMessageBox.ShowConfirm(
                        $"Admin passphrase verification failed:\n{ex.Message}\n\nTry entering the admin passphrase again?",
                        "Admin Authentication Required");
                    if (!retry)
                    {
                        return false;
                    }
                }
            }
        }

        private string? PromptAdminPassphrase()
        {
            string? result = null;
            var owner = Window.GetWindow(this);
            var dialog = new Window
            {
                Title = "Admin Passphrase",
                Width = 420,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Owner = owner,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                Background = new SolidColorBrush(Color.FromRgb(18, 22, 31)),
                Foreground = Brushes.White
            };

            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(new TextBlock
            {
                Text = "Enter Admin Passphrase to unlock Dev Console",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var passwordBox = new PasswordBox
            {
                Height = 36,
                Padding = new Thickness(10, 6, 10, 6),
                FontSize = 13,
                Background = new SolidColorBrush(Color.FromRgb(27, 33, 46)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(56, 68, 92)),
                Margin = new Thickness(0, 0, 0, 14)
            };
            root.Children.Add(passwordBox);

            var buttonRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var cancelBtn = new Button
            {
                Content = "Cancel",
                Width = 90,
                Height = 32,
                Margin = new Thickness(0, 0, 8, 0),
                IsCancel = true
            };
            var okBtn = new Button
            {
                Content = "Unlock",
                Width = 96,
                Height = 32,
                IsDefault = true
            };
            okBtn.Click += (_, _) =>
            {
                result = passwordBox.Password;
                dialog.DialogResult = true;
                dialog.Close();
            };
            cancelBtn.Click += (_, _) =>
            {
                dialog.DialogResult = false;
                dialog.Close();
            };

            buttonRow.Children.Add(cancelBtn);
            buttonRow.Children.Add(okBtn);
            root.Children.Add(buttonRow);
            dialog.Content = root;
            dialog.Loaded += (_, _) => passwordBox.Focus();

            return dialog.ShowDialog() == true ? result : null;
        }

        private string? PromptGitHubToken(string actionTitle)
        {
            string? result = null;
            var owner = Window.GetWindow(this);
            var dialog = new Window
            {
                Title = actionTitle,
                Width = 460,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Owner = owner,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                Background = new SolidColorBrush(Color.FromRgb(18, 22, 31)),
                Foreground = Brushes.White
            };

            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(new TextBlock
            {
                Text = "Enter a GitHub token with Contents: write permission",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 6)
            });
            root.Children.Add(new TextBlock
            {
                Text = "The saved Windows credential is used automatically. Entering a different token replaces it.",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                Margin = new Thickness(0, 0, 0, 10)
            });
            var passwordBox = new PasswordBox
            {
                Height = 36,
                Padding = new Thickness(10, 6, 10, 6),
                FontSize = 13,
                Background = new SolidColorBrush(Color.FromRgb(27, 33, 46)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(56, 68, 92)),
                Margin = new Thickness(0, 0, 0, 14)
            };
            try
            {
                passwordBox.Password = GitHubTokenVault.Load() ?? string.Empty;
            }
            catch (Exception ex)
            {
                Logger.Log($"[DevView] Could not load saved GitHub token: {ex.Message}");
            }
            root.Children.Add(passwordBox);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = "Cancel", Width = 90, Height = 32, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
            var confirm = new Button { Content = "Continue", Width = 96, Height = 32, IsDefault = true };
            confirm.Click += (_, _) =>
            {
                result = passwordBox.Password;
                if (!string.IsNullOrWhiteSpace(result))
                {
                    try
                    {
                        GitHubTokenVault.Save(result);
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[DevView] Could not save GitHub token: {ex.Message}");
                    }
                }
                dialog.DialogResult = true;
                dialog.Close();
            };
            cancel.Click += (_, _) =>
            {
                dialog.DialogResult = false;
                dialog.Close();
            };
            buttons.Children.Add(cancel);
            buttons.Children.Add(confirm);
            root.Children.Add(buttons);
            dialog.Content = root;
            dialog.Loaded += (_, _) => passwordBox.Focus();
            return dialog.ShowDialog() == true ? result : null;
        }

        private async void RefreshAllButton_Click(object sender, RoutedEventArgs e)
        {
            await RefreshAllDataAsync();
        }

        private async Task RefreshAllDataAsync()
        {
            try
            {
                RefreshAllButton.IsEnabled = false;
                LogConsole("[DevConsole] Refreshing all console datasets...");

                await LoadGamesAsync();
                await Task.WhenAll(
                    LoadTokensAndDevicesAsync(),
                    LoadBlockedDevicesAsync(),
                    LoadUsersAsync(),
                    LoadActiveBroadcastAsync(),
                    LoadSidebarVisibilityAsync(),
                    LoadStorageDataAsync(),
                    LoadTutorialsAsync(),
                    LoadRequestSourceCredentialsAsync()
                );

                LogConsole("[DevConsole] All console datasets successfully refreshed.");
            }
            catch (Exception ex)
            {
                LogConsole($"[DevConsole] Error during dataset refresh: {ex.Message}");
            }
            finally
            {
                RefreshAllButton.IsEnabled = true;
            }
        }

        private async Task LoadSidebarVisibilityAsync()
        {
            try
            {
                _sidebarVisibilitySettings = await SidebarVisibilityConfigService.LoadAsync();
                SidebarVisibilityItemsControl.ItemsSource = _sidebarVisibilitySettings;
                SidebarSettingsStatusText.Text = "Loaded current global sidebar settings.";
                SaveSidebarSettingsButton.IsEnabled = _currentAdminProfile?.IsAdmin == true;
            }
            catch (Exception ex)
            {
                SidebarSettingsStatusText.Text = $"Unable to load global sidebar settings: {ex.Message}";
                SaveSidebarSettingsButton.IsEnabled = false;
                LogConsole($"[Sidebar] Failed to load global settings: {ex.Message}");
            }
        }

        private async void RefreshSidebarSettings_Click(object sender, RoutedEventArgs e)
        {
            await LoadSidebarVisibilityAsync();
        }

        private async void SaveSidebarSettings_Click(object sender, RoutedEventArgs e)
        {
            if (_currentAdminProfile?.IsAdmin != true)
            {
                SidebarSettingsStatusText.Text = "Only an administrator can save global sidebar settings.";
                return;
            }

            SaveSidebarSettingsButton.IsEnabled = false;
            RefreshSidebarSettingsButton.IsEnabled = false;
            try
            {
                await SidebarVisibilityConfigService.SaveAsync(_sidebarVisibilitySettings);
                SidebarSettingsStatusText.Text = "Saved. Changes are active here now and will reach other running clients within two minutes.";
                LogConsole("[Sidebar] Global button visibility settings saved.");
            }
            catch (Exception ex)
            {
                SidebarSettingsStatusText.Text = $"Unable to save global sidebar settings: {ex.Message}";
                LogConsole($"[Sidebar] Failed to save global settings: {ex.Message}");
            }
            finally
            {
                SaveSidebarSettingsButton.IsEnabled = true;
                RefreshSidebarSettingsButton.IsEnabled = true;
            }
        }

        private void SetRequestSourceActionsEnabled(bool isBusy)
        {
            bool isAdmin = _currentAdminProfile?.IsAdmin == true;
            RefreshRequestCredentialsButton.IsEnabled = !isBusy;
            SaveRequestCredentialsButton.IsEnabled = !isBusy && isAdmin;
            HubcapApiKey1ActionButton.IsEnabled = !isBusy && isAdmin;
            HubcapApiKey2ActionButton.IsEnabled = !isBusy && isAdmin;
            LuaToolsCookieActionButton.IsEnabled = !isBusy && isAdmin;
        }

        private async Task LoadRequestSourceCredentialsAsync()
        {
            if (_currentAdminProfile?.IsAdmin != true)
            {
                RequestCredentialsStatusText.Text = "Only an administrator can read request source credentials.";
                SetRequestSourceActionsEnabled(isBusy: false);
                return;
            }

            _requestCredentialsLoaded = false;
            SetRequestSourceActionsEnabled(isBusy: true);
            RequestCredentialsStatusText.Text = "Loading credentials...";
            try
            {
                var credentials = await RequestSourceCredentialsService.LoadAsync(DeviceIdentifier.GetDeviceId());
                HubcapApiKey1TextBox.Text = credentials.HubcapApiKey1;
                HubcapApiKey2TextBox.Text = credentials.HubcapApiKey2;
                LuaToolsCookieTextBox.Text = credentials.LuaToolsCookie;
                _requestCredentialsLoaded = true;
                UpdateRequestCredentialStatuses();
                bool hasPrimaryKey = !string.IsNullOrWhiteSpace(credentials.HubcapApiKey1);
                bool hasFallbackKey = !string.IsNullOrWhiteSpace(credentials.HubcapApiKey2);
                RequestCredentialsStatusText.Text = hasPrimaryKey && hasFallbackKey
                    ? "Both Hubcap API keys loaded from private Supabase storage."
                    : hasPrimaryKey
                        ? "Primary key loaded. The fallback account is not configured."
                        : hasFallbackKey
                            ? "Only the fallback account is configured."
                            : "Credentials loaded, but no Hubcap API key is configured.";
                if (string.IsNullOrWhiteSpace(credentials.LuaToolsCookie))
                    RequestCredentialsStatusText.Text += " The lua.tools cookie is empty.";
                LogConsole("[Request Sources] Credentials loaded.");
            }
            catch (Exception ex)
            {
                RequestCredentialsStatusText.Text = $"Unable to load credentials: {ex.Message}";
                LogConsole($"[Request Sources] Failed to load credentials: {ex.Message}");
            }
            finally
            {
                SetRequestSourceActionsEnabled(isBusy: false);
            }
        }

        private async void RefreshRequestCredentials_Click(object sender, RoutedEventArgs e)
        {
            await LoadRequestSourceCredentialsAsync();
        }

        private async void SaveRequestCredentials_Click(object sender, RoutedEventArgs e)
        {
            if (_currentAdminProfile?.IsAdmin != true)
            {
                RequestCredentialsStatusText.Text = "Only an administrator can update request source credentials.";
                return;
            }

            SetRequestSourceActionsEnabled(isBusy: true);
            RequestCredentialsStatusText.Text = "Saving credentials...";
            try
            {
                await RequestSourceCredentialsService.SaveAsync(
                    DeviceIdentifier.GetDeviceId(),
                    HubcapApiKey1TextBox.Text.Trim(),
                    HubcapApiKey2TextBox.Text.Trim(),
                    LuaToolsCookieTextBox.Text.Trim());
                _requestCredentialsLoaded = true;
                UpdateRequestCredentialStatuses();
                RequestCredentialsStatusText.Text = "Credentials saved to private Supabase storage.";
                LogConsole("[Request Sources] Credentials saved.");
            }
            catch (Exception ex)
            {
                RequestCredentialsStatusText.Text = $"Unable to save credentials: {ex.Message}";
                LogConsole($"[Request Sources] Failed to save credentials: {ex.Message}");
            }
            finally
            {
                SetRequestSourceActionsEnabled(isBusy: false);
            }
        }

        private void UpdateRequestCredentialStatuses()
        {
            bool account1HasKey = !string.IsNullOrWhiteSpace(HubcapApiKey1TextBox.Text);
            bool account2HasKey = !string.IsNullOrWhiteSpace(HubcapApiKey2TextBox.Text);
            bool hasLuaToolsCookie = !string.IsNullOrWhiteSpace(LuaToolsCookieTextBox.Text);
            HubcapApiKey1ActionButton.Content = account1HasKey ? "Regenerate API key" : "Generate API key";
            HubcapApiKey2ActionButton.Content = account2HasKey ? "Regenerate API key" : "Generate API key";
            HubcapApiKey1StatusText.Text = account1HasKey ? "API key configured." : "No API key configured.";
            HubcapApiKey2StatusText.Text = account2HasKey ? "API key configured." : "No API key configured.";
            LuaToolsCookieActionButton.Content = hasLuaToolsCookie ? "Refresh cookie" : "Retrieve cookie";
            LuaToolsCookieStatusText.Text = hasLuaToolsCookie ? "Cookie configured." : "No cookie configured.";
        }

        private async void GenerateHubcapApiKey1_Click(object sender, RoutedEventArgs e)
        {
            await GenerateHubcapApiKeyAsync(1);
        }

        private async void GenerateHubcapApiKey2_Click(object sender, RoutedEventArgs e)
        {
            await GenerateHubcapApiKeyAsync(2);
        }

        private async Task GenerateHubcapApiKeyAsync(int accountNumber)
        {
            if (_currentAdminProfile?.IsAdmin != true)
            {
                RequestCredentialsStatusText.Text = "Only an administrator can generate Hubcap API keys.";
                return;
            }
            if (!_requestCredentialsLoaded)
            {
                RequestCredentialsStatusText.Text = "Reload credentials successfully before generating a key.";
                return;
            }

            var accountStatus = accountNumber == 1 ? HubcapApiKey1StatusText : HubcapApiKey2StatusText;
            var keyTextBox = accountNumber == 1 ? HubcapApiKey1TextBox : HubcapApiKey2TextBox;
            string accountLabel = $"Discord account {accountNumber}";

            SetRequestSourceActionsEnabled(isBusy: true);
            accountStatus.Text = "Opening the isolated Discord session...";
            RequestCredentialsStatusText.Text = $"Generating a Hubcap key for {accountLabel}...";

            try
            {
                var dialog = new HubcapLoginDialog(
                    silentMode: false,
                    forceRegenerate: true,
                    expiredKeyToAvoid: keyTextBox.Text.Trim(),
                    browserProfileAccount: accountNumber,
                    saveToRemoteConfig: false)
                {
                    Owner = Window.GetWindow(this)
                };
                dialog.Title = $"Hubcap API Key, Discord account {accountNumber}";

                bool? result = dialog.ShowDialog();
                if (result != true || string.IsNullOrWhiteSpace(dialog.ExtractedApiKey))
                {
                    accountStatus.Text = "Key generation was canceled or no key was returned.";
                    RequestCredentialsStatusText.Text = $"{accountLabel} key was not changed.";
                    return;
                }

                keyTextBox.Text = dialog.ExtractedApiKey;
                await RequestSourceCredentialsService.SaveAsync(
                    DeviceIdentifier.GetDeviceId(),
                    HubcapApiKey1TextBox.Text.Trim(),
                    HubcapApiKey2TextBox.Text.Trim(),
                    LuaToolsCookieTextBox.Text.Trim());

                UpdateRequestCredentialStatuses();
                accountStatus.Text = "New API key generated and saved.";
                RequestCredentialsStatusText.Text = $"{accountLabel} key saved to private Supabase storage.";
                LogConsole($"[Request Sources] Hubcap key generated and saved for account {accountNumber}.");
            }
            catch (Exception ex)
            {
                accountStatus.Text = $"Unable to generate or save key: {ex.Message}";
                RequestCredentialsStatusText.Text = $"{accountLabel} key generation failed.";
                LogConsole($"[Request Sources] Hubcap key generation failed for account {accountNumber}: {ex.Message}");
            }
            finally
            {
                SetRequestSourceActionsEnabled(isBusy: false);
            }
        }

        private async void RetrieveLuaToolsCookie_Click(object sender, RoutedEventArgs e)
        {
            await RetrieveLuaToolsCookieAsync();
        }

        private async Task RetrieveLuaToolsCookieAsync()
        {
            if (_currentAdminProfile?.IsAdmin != true)
            {
                RequestCredentialsStatusText.Text = "Only an administrator can retrieve the lua.tools cookie.";
                return;
            }
            if (!_requestCredentialsLoaded)
            {
                RequestCredentialsStatusText.Text = "Reload credentials successfully before retrieving the cookie.";
                return;
            }

            SetRequestSourceActionsEnabled(isBusy: true);
            LuaToolsCookieStatusText.Text = "Opening isolated lua.tools Discord session...";
            RequestCredentialsStatusText.Text = "Retrieving lua.tools session cookie...";

            try
            {
                var dialog = new LuaToolsLoginDialog
                {
                    Owner = Window.GetWindow(this)
                };

                bool? result = dialog.ShowDialog();
                if (result != true || string.IsNullOrWhiteSpace(dialog.ExtractedCookie))
                {
                    LuaToolsCookieStatusText.Text = "Cookie retrieval was canceled or no cookie was returned.";
                    RequestCredentialsStatusText.Text = "lua.tools cookie was not changed.";
                    return;
                }

                LuaToolsCookieTextBox.Text = dialog.ExtractedCookie;
                await RequestSourceCredentialsService.SaveAsync(
                    DeviceIdentifier.GetDeviceId(),
                    HubcapApiKey1TextBox.Text.Trim(),
                    HubcapApiKey2TextBox.Text.Trim(),
                    LuaToolsCookieTextBox.Text.Trim());

                UpdateRequestCredentialStatuses();
                LuaToolsCookieStatusText.Text = "New cookie retrieved and saved.";
                RequestCredentialsStatusText.Text = "lua.tools cookie saved to private Supabase storage.";
                LogConsole("[Request Sources] lua.tools cookie retrieved and saved.");
            }
            catch (Exception ex)
            {
                LuaToolsCookieStatusText.Text = $"Unable to retrieve or save cookie: {ex.Message}";
                RequestCredentialsStatusText.Text = "lua.tools cookie retrieval failed.";
                LogConsole($"[Request Sources] lua.tools cookie retrieval failed: {ex.Message}");
            }
            finally
            {
                SetRequestSourceActionsEnabled(isBusy: false);
            }
        }

        #region 1. Game Catalog & Multi-Select Purge

        private async Task LoadGamesAsync()
        {
            try
            {
                _allGames.Clear();
                var manifests = await SupabaseConfig.GetNewestManifestFilesAsync(2000);
                foreach (var m in manifests)
                {
                    _allGames.Add(new DevManifestGame
                    {
                        IsSelected = false,
                        AppId = m.AppId ?? 0,
                        Name = m.Name,
                        Genre = m.Genre,
                        StorageType = m.StorageType,
                        FolderPath = m.FolderPath,
                        IsVersionLocked = m.IsVersionLocked,
                        UploadDate = m.CreatedAt?.ToString("yyyy-MM-dd HH:mm") ?? "-",
                        RawManifest = m
                    });
                }

                FilterGames();
                UpdateGameSelectionUI();
                LogConsole($"[Catalog] Loaded {_allGames.Count} games from Supabase database.");
            }
            catch (Exception ex)
            {
                LogConsole($"[Catalog] Failed to load games: {ex.Message}");
            }
        }

        private void GameSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            FilterGames();
        }

        private void FilterGames()
        {
            string query = GameSearchTextBox?.Text?.Trim().ToLowerInvariant() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(query))
            {
                GamesDataGrid.ItemsSource = _allGames.ToList();
            }
            else
            {
                GamesDataGrid.ItemsSource = _allGames.Where(g =>
                    g.AppId.ToString().Contains(query) ||
                    (!string.IsNullOrEmpty(g.Name) && g.Name.ToLowerInvariant().Contains(query)) ||
                    (!string.IsNullOrEmpty(g.Genre) && g.Genre.ToLowerInvariant().Contains(query))
                ).ToList();
            }
        }

        private async void ReloadGames_Click(object sender, RoutedEventArgs e)
        {
            await LoadGamesAsync();
        }

        private int? GetSelectedLuaManifestAppId()
        {
            var selectedGame = _allGames.FirstOrDefault(g => g.IsSelected) ?? (GamesDataGrid?.SelectedItem as DevManifestGame);
            if (selectedGame != null)
            {
                return selectedGame.AppId;
            }

            if (StorageDataGrid?.SelectedItem is DevStorageFileItem storageFile)
            {
                var match = System.Text.RegularExpressions.Regex.Match(storageFile.Key, @"^(\d+)");
                if (match.Success && int.TryParse(match.Groups[1].Value, out int storageAppId))
                {
                    return storageAppId;
                }
            }

            if (!string.IsNullOrWhiteSpace(GameSearchTextBox?.Text) &&
                int.TryParse(GameSearchTextBox.Text.Trim(), out int searchAppId))
            {
                return searchAppId;
            }

            return null;
        }

        private int? GetContextGameAppId(object sender)
        {
            if (sender is MenuItem menuItem)
            {
                if (menuItem.DataContext is DevManifestGame game)
                {
                    return game.AppId;
                }
                if (menuItem.Parent is ContextMenu contextMenu &&
                    contextMenu.PlacementTarget is DataGridRow row &&
                    row.DataContext is DevManifestGame rowGame)
                {
                    return rowGame.AppId;
                }
            }

            return GamesDataGrid?.SelectedItem is DevManifestGame selectedGame
                ? selectedGame.AppId
                : GetSelectedLuaManifestAppId();
        }

        private async Task ShowLuaManifestDialogAsync(int? appId)
        {
            try
            {
                var dialog = new UI.Dialogs.DevReplaceLuaManifestDialog(_allGames, appId)
                {
                    Owner = Window.GetWindow(this)
                };

                if (dialog.ShowDialog() == true && dialog.OperationSucceeded)
                {
                    string operation = dialog.ReplaceExistingFiles ? "Replaced" : "Uploaded";
                    LogConsole($"[DevConsole] {operation} Lua & Manifest files for AppID {dialog.TargetAppId} ({dialog.UploadedFilesCount} files, {SupabaseStorageService.FormatSize(dialog.UploadedTotalBytes)}).");
                    await LoadGamesAsync();

                    DashboardView.InvalidateCache();
                    HZManifestView.InvalidateCache();
                    _ = DashboardView.RefreshNewestManifestsAsync();
                }
            }
            catch (Exception ex)
            {
                LogConsole($"[DevConsole] Error opening Lua/manifest dialog: {ex}");
            }
        }

        private async void LuaManifestActionsButton_Click(object sender, RoutedEventArgs e)
        {
            await ShowLuaManifestDialogAsync(GetSelectedLuaManifestAppId());
        }

        private async void GameRowLuaManifestActions_Click(object sender, RoutedEventArgs e)
        {
            await ShowLuaManifestDialogAsync(GetContextGameAppId(sender));
        }

        private async void GameRowToggleVersionLock_Click(object sender, RoutedEventArgs e)
        {
            int? appId = GetContextGameAppId(sender);
            var game = appId.HasValue ? _allGames.FirstOrDefault(g => g.AppId == appId.Value) : null;
            if (game != null)
            {
                await ToggleVersionLockAsync(game);
            }
        }

        private async void GameVersionLockButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is DevManifestGame game)
            {
                // Fire immediately on first click so DataGridCell focus stealing cannot swallow Release-mode Button.Click.
                e.Handled = true;
                await ToggleVersionLockAsync(game);
            }
        }

        private async void GameVersionLockButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is DevManifestGame game)
            {
                await ToggleVersionLockAsync(game);
            }
        }

        private async Task ToggleVersionLockAsync(DevManifestGame game)
        {
            if (game.IsVersionLockBusy)
                return;

            if (_currentAdminProfile?.IsAdmin != true)
            {
                ModernMessageBox.Show("Only an administrator can change version lock status.", "Unauthorized", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            game.IsVersionLockBusy = true;
            bool targetLock = !game.IsVersionLocked;
            try
            {
                await EdgeFunctionClient.PostJsonAsync(
                    "admin-ops",
                    new
                    {
                        action = "set-version-lock",
                        deviceId = DeviceIdentifier.GetDeviceId(),
                        appId = game.AppId,
                        bucketName = SupabaseConfig.StorageBucketName,
                        isVersionLocked = targetLock
                    },
                    requireAdminSecret: true);

                game.IsVersionLocked = targetLock;
                if (game.RawManifest != null)
                    game.RawManifest.IsVersionLocked = targetLock;

                DashboardView.InvalidateCache();
                HZManifestView.InvalidateCache();

                LogConsole($"[Catalog] AppID {game.AppId} ({game.Name}) version lock set to {(targetLock ? "LOCKED" : "AUTO/UNLOCKED")}.");
            }
            catch (HttpRequestException httpEx) when (httpEx.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                game.IsVersionLocked = true;
                if (game.RawManifest != null)
                    game.RawManifest.IsVersionLocked = true;

                LogConsole($"[Catalog] Blocked unlock for AppID {game.AppId}: {httpEx.Message}");
                ModernMessageBox.Show(
                    httpEx.Message,
                    "Cannot Unlock Version",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                LogConsole($"[Catalog] Failed to update version lock for AppID {game.AppId}: {ex.Message}");
                ModernMessageBox.Show(
                    $"Failed to update version lock for AppID {game.AppId}:\n{ex.Message}",
                    "Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                game.IsVersionLockBusy = false;
            }
        }

        private void SelectAllGames_Click(object sender, RoutedEventArgs e)
        {
            var visibleGames = GamesDataGrid.ItemsSource as IEnumerable<DevManifestGame> ?? _allGames;
            foreach (var g in visibleGames)
            {
                g.IsSelected = true;
            }
            GamesDataGrid.Items.Refresh();
            UpdateGameSelectionUI();
        }

        private void DeselectAllGames_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in _allGames)
            {
                g.IsSelected = false;
            }
            GamesDataGrid.Items.Refresh();
            UpdateGameSelectionUI();
        }

        private void GameSelectionCheckBox_Click(object sender, RoutedEventArgs e)
        {
            UpdateGameSelectionUI();
        }

        private void GamesDataGrid_Row_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep)
            {
                // If user clicked directly on a CheckBox or Button, allow native handling
                DependencyObject? current = dep;
                while (current != null && current != sender)
                {
                    if (current is CheckBox || current is Button)
                    {
                        return;
                    }
                    current = VisualTreeHelper.GetParent(current);
                }
            }

            if (sender is DataGridRow row && row.DataContext is DevManifestGame game)
            {
                game.IsSelected = !game.IsSelected;
                GamesDataGrid.Items.Refresh();
                UpdateGameSelectionUI();
            }
        }

        private void GamesDataGrid_Row_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is DataGridRow row && row.DataContext is DevManifestGame game)
            {
                GamesDataGrid.SelectedItem = game;
            }
        }

        private void UpdateGameSelectionUI()
        {
            int selectedCount = _allGames.Count(g => g.IsSelected);
            SelectedGamesCountLabel.Text = $"{selectedCount} {(selectedCount == 1 ? "Game" : "Games")} Selected";
            ExecutePurgeButton.IsEnabled = selectedCount > 0;

            if (selectedCount == 0)
            {
                PurgeStatusText.Text = "Select one or more games above, then choose the components to purge.";
            }
            else if (selectedCount == 1)
            {
                var single = _allGames.First(g => g.IsSelected);
                PurgeStatusText.Text = $"Ready to purge components for game: {single.Name} (AppID: {single.AppId}).";
            }
            else
            {
                PurgeStatusText.Text = $"Ready to batch purge components for {selectedCount} selected games.";
            }
        }

        private void PurgeDbCatalogCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep)
            {
                DependencyObject? current = dep;
                while (current != null && current != sender)
                {
                    if (current is CheckBox) return;
                    current = VisualTreeHelper.GetParent(current);
                }
            }
            PurgeDbCatalogCheck.IsChecked = !PurgeDbCatalogCheck.IsChecked;
        }

        private void PurgeSupabaseStorageCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep)
            {
                DependencyObject? current = dep;
                while (current != null && current != sender)
                {
                    if (current is CheckBox) return;
                    current = VisualTreeHelper.GetParent(current);
                }
            }
            PurgeSupabaseStorageCheck.IsChecked = !PurgeSupabaseStorageCheck.IsChecked;
        }

        private void PurgeOnlineFixCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep)
            {
                DependencyObject? current = dep;
                while (current != null && current != sender)
                {
                    if (current is CheckBox) return;
                    current = VisualTreeHelper.GetParent(current);
                }
            }
            PurgeOnlineFixCheck.IsChecked = !PurgeOnlineFixCheck.IsChecked;
        }

        private void PurgeGameBypassCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep)
            {
                DependencyObject? current = dep;
                while (current != null && current != sender)
                {
                    if (current is CheckBox) return;
                    current = VisualTreeHelper.GetParent(current);
                }
            }
            PurgeGameBypassCheck.IsChecked = !PurgeGameBypassCheck.IsChecked;
        }

        private async void ExecutePurgeButton_Click(object sender, RoutedEventArgs e)
        {
            var targetGames = _allGames.Where(g => g.IsSelected).ToList();
            if (targetGames.Count == 0) return;

            bool doDb = PurgeDbCatalogCheck.IsChecked == true;
            bool doStorage = PurgeSupabaseStorageCheck.IsChecked == true;
            bool doOnlineFix = PurgeOnlineFixCheck.IsChecked == true;
            bool doGameBypass = PurgeGameBypassCheck.IsChecked == true;

            if (!doDb && !doStorage && !doOnlineFix && !doGameBypass)
            {
                ModernMessageBox.ShowWarning("Please select at least one component to purge.", "Warning");
                return;
            }

            var prompt = new StringBuilder();
            prompt.AppendLine($"Are you sure you want to PURGE the following {targetGames.Count} selected games?");
            prompt.AppendLine();
            prompt.AppendLine("Game List:");
            foreach (var g in targetGames.Take(8))
            {
                prompt.AppendLine($"  • {g.Name} (AppID: {g.AppId})");
            }
            if (targetGames.Count > 8)
            {
                prompt.AppendLine($"  ... and {targetGames.Count - 8} other games.");
            }
            prompt.AppendLine();
            prompt.AppendLine("Components to be deleted:");
            if (doDb) prompt.AppendLine("  [✓] 1. Database Catalog (hzmanifest_files & games_dlc)");
            if (doStorage) prompt.AppendLine("  [✓] 2. Supabase Storage (Folder {appId}/)");
            if (doOnlineFix) prompt.AppendLine("  [✓] 3. Cloudflare R2 OnlineFix account (onlinefix/{appId}.zip)");
            if (doGameBypass) prompt.AppendLine("  [✓] 4. Cloudflare R2 (gamebypass/{appId}.zip)");

            bool confirm = ModernMessageBox.ShowConfirm(
                prompt.ToString(),
                "Confirm Game Purge (Permanent)",
                isDestructive: true
            );

            if (!confirm) return;

            ExecutePurgeButton.IsEnabled = false;
            LogConsole($"\r\n=== STARTING PURGE FOR {targetGames.Count} GAMES ===");

            int processed = 0;
            var http = SharedHttpClient.Instance;

            foreach (var game in targetGames)
            {
                processed++;
                int appId = game.AppId;
                PurgeStatusText.Text = $"Processing [{processed}/{targetGames.Count}]: {game.Name} ({appId})...";
                LogConsole($"[Purge {processed}/{targetGames.Count}] Processing {game.Name} ({appId})...");

                try
                {
                    // 1 & 2. Database + Supabase Storage Purge via admin-ops Edge Function
                    if (doDb || doStorage)
                    {
                        using var doc = JsonDocument.Parse(
                            await EdgeFunctionClient.PostJsonAsync(
                                "admin-ops",
                                new
                                {
                                    action = "delete-manifest-package",
                                    deviceId = DeviceIdentifier.GetDeviceId(),
                                    appId,
                                    bucketName = SupabaseConfig.StorageBucketName,
                                    deleteDb = doDb,
                                    deleteStorage = doStorage
                                },
                                requireAdminSecret: true));

                        if (doDb)
                            LogConsole($"  - Deleted database records for AppID {appId}");
                        if (doStorage)
                        {
                            int deletedCount = doc.RootElement.TryGetProperty("deletedStorageCount", out var scEl) && scEl.TryGetInt32(out int sc)
                                ? sc
                                : 0;
                            LogConsole($"  - Deleted {deletedCount} files from Supabase Storage for {appId}");
                        }
                    }

                    // 3. Cloudflare R2 OnlineFix Purge
                    if (doOnlineFix)
                    {
                        bool onlineFixRes = await OnlineFixR2Config.DeleteFileAsync($"onlinefix/{appId}.zip");
                        LogConsole($"  - Cloudflare R2 OnlineFix delete onlinefix/{appId}.zip: {onlineFixRes}");
                    }

                    // 4. Cloudflare R2 GameBypass Purge
                    if (doGameBypass)
                    {
                        var matchedKeys = _allGameBypassFiles.Where(f => f.AppId == appId).Select(f => f.Key).ToList();
                        if (matchedKeys.Count > 0)
                        {
                            foreach (var key in matchedKeys)
                            {
                                bool r2Res = await R2Config.DeleteFileAsync(key);
                                LogConsole($"  - Cloudflare R2 delete {key}: {r2Res}");
                            }
                        }
                        else
                        {
                            string[] cats = { "DENUVO", "UBISOFT", "EA", "ROCKSTAR", "OTHERS" };
                            foreach (var cat in cats)
                            {
                                await R2Config.DeleteFileAsync($"gamebypass/{cat}/{appId}.zip");
                            }
                            bool r2Res = await R2Config.DeleteFileAsync($"gamebypass/{appId}.zip");
                            LogConsole($"  - Cloudflare R2 delete gamebypass/(all categories)/{appId}.zip: {r2Res}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogConsole($"  - Error purging {game.Name} ({appId}): {ex.Message}");
                }
            }

            LogConsole($"=== PURGE COMPLETED: {targetGames.Count} GAMES PROCESSED ===\r\n");
            PurgeStatusText.Text = $"Purge operation completed for {targetGames.Count} games.";

            ModernMessageBox.ShowInformation(
                $"Purge operation completed. A total of {targetGames.Count} games and their components have been permanently deleted.",
                "Purge Successful"
            );

            await LoadGamesAsync();

            // Clear caches and notify views so purged manifest disappears immediately
            CacheManager.ClearHzmCache("hzm_manifest_data");
            SteamDataUpdater.InvalidateCache();
            HZManifestView.InvalidateCache();
            OnlineFixView.InvalidateCache();
            GameBypassView.InvalidateCache();
            DashboardView.InvalidateCache();
            _ = DashboardView.RefreshNewestManifestsAsync();
        }

        #endregion

        #region 2. Tokens & Device Access (Revoke & Hardware Ban)

        private async Task LoadTokensAndDevicesAsync()
        {
            try
            {
                _allTokens.Clear();
                _allDevices.Clear();

                var http = SharedHttpClient.Instance;

                // 1. Fetch user profiles for mapping
                var userProfiles = new List<UserProfile>();
                try
                {
                    var uUrl = $"{SupabaseConfig.SupabaseUrl}/rest/v1/user_profiles?select=id,device_id,display_name,avatar_url";
                    using var uReq = new HttpRequestMessage(HttpMethod.Get, uUrl);
                    uReq.Headers.Add("apikey", SupabaseConfig.SupabaseKey);
                    uReq.Headers.Add("Authorization", $"Bearer {SupabaseConfig.SupabaseKey}");
                    var uResp = await http.SendAsync(uReq);
                    if (uResp.IsSuccessStatusCode)
                    {
                        var uContent = await uResp.Content.ReadAsStringAsync();
                        userProfiles = JsonSerializer.Deserialize<List<UserProfile>>(uContent, _jsonOpts) ?? new();
                    }
                }
                catch { }

                var profileByDev = userProfiles
                    .Where(p => !string.IsNullOrWhiteSpace(p.DeviceId))
                    .ToDictionary(p => p.DeviceId, p => p, StringComparer.OrdinalIgnoreCase);

                // 2. Fetch device tokens via admin-ops
                var tokensBody = await EdgeFunctionClient.PostJsonAsync(
                    "admin-ops",
                    new { action = "list-tokens", deviceId = DeviceIdentifier.GetDeviceId() },
                    requireAdminSecret: true);

                using (var doc = JsonDocument.Parse(tokensBody))
                {
                    if (doc.RootElement.TryGetProperty("tokens", out var tokensEl) && tokensEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in tokensEl.EnumerateArray())
                        {
                            string token = el.TryGetProperty("token", out var tEl) ? tEl.GetString() ?? "" : "";
                            bool isActive = !el.TryGetProperty("is_active", out var aEl) || aEl.ValueKind != JsonValueKind.False;
                            string verifiedAt = el.TryGetProperty("verified_at", out var vEl) && vEl.ValueKind == JsonValueKind.String ? vEl.GetString() ?? "-" : "-";

                            var devIds = new List<string>();
                            if (el.TryGetProperty("device_ids", out var dIdsEl) && dIdsEl.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var d in dIdsEl.EnumerateArray())
                                {
                                    var str = d.GetString();
                                    if (!string.IsNullOrWhiteSpace(str)) devIds.Add(str.Trim());
                                }
                            }
                            if (devIds.Count == 0 && el.TryGetProperty("device_id", out var dIdEl) && dIdEl.ValueKind == JsonValueKind.String)
                            {
                                var singleDev = dIdEl.GetString();
                                if (!string.IsNullOrWhiteSpace(singleDev)) devIds.Add(singleDev.Trim());
                            }

                            // Collect Display Names from all bound devices
                            var nameList = new List<string>();
                            for (int i = 0; i < devIds.Count; i++)
                            {
                                string devId = devIds[i];
                                string userDisplayName = profileByDev.TryGetValue(devId, out var p) ? p.DisplayName : $"Device #{i + 1}";
                                if (!string.IsNullOrWhiteSpace(userDisplayName))
                                {
                                    nameList.Add(userDisplayName);
                                }

                                // Populate Device Access Item for Tab 3 (Hardware Ban/Unbind)
                                _allDevices.Add(new DevDeviceAccessItem
                                {
                                    DeviceId = devId,
                                    DisplayName = userDisplayName,
                                    Token = token,
                                    SlotName = $"Slot #{i + 1}",
                                    SlotIndex = i,
                                    BoundDeviceIds = devIds
                                });
                            }

                            string combinedDisplayNames = nameList.Count > 0
                                ? string.Join(", ", nameList)
                                : "Unregistered / Disconnected";

                            // Populate Token Item for Tab 2 (Token Revoke)
                            _allTokens.Add(new DevTokenRevokeItem
                            {
                                Token = token,
                                DisplayNames = combinedDisplayNames,
                                DeviceCountText = $"{devIds.Count} / 2 Devices",
                                IsActive = isActive,
                                StatusBadge = isActive ? "ACTIVE" : "REVOKED",
                                VerifiedAt = verifiedAt,
                                BoundDeviceIds = devIds
                            });
                        }
                    }
                }

                FilterTokens();
                FilterDevices();
                LogConsole($"[Tokens] Loaded {_allTokens.Count} tokens and {_allDevices.Count} active devices.");
            }
            catch (Exception ex)
            {
                LogConsole($"[Tokens] Failed to load tokens: {ex.Message}");
            }
        }

        private void TokenSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            FilterTokens();
        }

        private void FilterTokens()
        {
            string query = TokenSearchTextBox?.Text?.Trim().ToLowerInvariant() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(query))
            {
                TokensDataGrid.ItemsSource = _allTokens.ToList();
            }
            else
            {
                TokensDataGrid.ItemsSource = _allTokens.Where(t =>
                    t.Token.ToLowerInvariant().Contains(query) ||
                    t.DisplayNames.ToLowerInvariant().Contains(query)
                ).ToList();
            }
        }

        private async void ReloadTokens_Click(object sender, RoutedEventArgs e)
        {
            await LoadTokensAndDevicesAsync();
        }

        private async void ToggleTokenActive_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is DevTokenRevokeItem item)
            {
                bool newActive = !item.IsActive;
                string actionStr = newActive ? "REACTIVATE" : "REVOKE";

                bool confirm = ModernMessageBox.ShowConfirm(
                    $"Are you sure you want to {actionStr} the following token?\n\nToken: {item.Token}\nUser: {item.DisplayNames}",
                    "Confirm Token Status"
                );

                if (!confirm) return;

                try
                {
                    await EdgeFunctionClient.PostJsonAsync(
                        "admin-ops",
                        new
                        {
                            action = "toggle-token",
                            deviceId = DeviceIdentifier.GetDeviceId(),
                            token = item.Token,
                            isActive = newActive
                        },
                        requireAdminSecret: true);

                    LogConsole($"[Tokens] Token '{item.Token}' updated to {(newActive ? "Active" : "Revoked")}.");
                    await LoadTokensAndDevicesAsync();
                }
                catch (Exception ex)
                {
                    ModernMessageBox.ShowError($"Failed to update token status: {ex.Message}", "Error");
                    LogConsole($"[Tokens] Toggle token error: {ex.Message}");
                }
            }
        }

        #endregion

        #region 3. Hardware Bans & Device Unbind

        private void DeviceSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            FilterDevices();
        }

        private void FilterDevices()
        {
            string query = DeviceSearchTextBox?.Text?.Trim().ToLowerInvariant() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(query))
            {
                DevicesDataGrid.ItemsSource = _allDevices.ToList();
            }
            else
            {
                DevicesDataGrid.ItemsSource = _allDevices.Where(d =>
                    d.DisplayName.ToLowerInvariant().Contains(query) ||
                    d.DeviceId.ToLowerInvariant().Contains(query) ||
                    d.Token.ToLowerInvariant().Contains(query)
                ).ToList();
            }
        }

        private async void ReloadDevices_Click(object sender, RoutedEventArgs e)
        {
            await LoadTokensAndDevicesAsync();
            await LoadBlockedDevicesAsync();
        }

        private async void UnbindDeviceItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is DevDeviceAccessItem item)
            {
                bool confirm = ModernMessageBox.ShowConfirm(
                    $"Are you sure you want to unbind device '{item.DisplayName}' ({item.DeviceId}) from token '{item.Token}'?\n\nThis device will be removed from its slot and can log in again using the same or another active token.",
                    "Unbind Device from Token"
                );

                if (!confirm) return;

                try
                {
                    await EdgeFunctionClient.PostJsonAsync(
                        "admin-ops",
                        new
                        {
                            action = "unbind-device",
                            deviceId = DeviceIdentifier.GetDeviceId(),
                            token = item.Token,
                            targetDeviceId = item.DeviceId
                        },
                        requireAdminSecret: true);

                    LogConsole($"[Hardware] Device '{item.DeviceId}' unbound from token '{item.Token}'.");
                    await LoadTokensAndDevicesAsync();
                }
                catch (Exception ex)
                {
                    LogConsole($"[Hardware] Unbind error: {ex.Message}");
                }
            }
        }

        private async void BanDeviceItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is DevDeviceAccessItem item)
            {
                bool confirm = ModernMessageBox.ShowConfirm(
                    $"⛔ WARNING: PERMANENT HARDWARE BAN\n\nUser: {item.DisplayName}\nHardware ID: {item.DeviceId}\nToken: {item.Token}\n\nBan Effects:\n• Device cannot open or log into the application.\n• Device cannot generate new tokens.\n• Device cannot use any other active token.\n• Access is permanently revoked unless lifted by Administrator.",
                    "Confirm Hardware Ban",
                    isDestructive: true
                );

                if (!confirm) return;

                try
                {
                    await EdgeFunctionClient.PostJsonAsync(
                        "admin-ops",
                        new
                        {
                            action = "block-device",
                            deviceId = DeviceIdentifier.GetDeviceId(),
                            targetDeviceId = item.DeviceId,
                            reason = $"Banned by admin via device console ({item.DisplayName})",
                            blockedBy = _currentAdminProfile?.DisplayName ?? "Administrator",
                            token = item.Token
                        },
                        requireAdminSecret: true);

                    LogConsole($"[HardwareBan] Blocked device '{item.DeviceId}' and unbound token slot.");
                    ModernMessageBox.ShowInformation(
                        $"Hardware ID '{item.DeviceId}' ({item.DisplayName}) has been permanently banned.",
                        "Device Banned"
                    );

                    await LoadTokensAndDevicesAsync();
                    await LoadBlockedDevicesAsync();
                }
                catch (Exception ex)
                {
                    LogConsole($"[HardwareBan] Error banning device: {ex.Message}");
                    ModernMessageBox.ShowError($"Failed to ban device: {ex.Message}", "Error");
                }
            }
        }

        private async Task LoadBlockedDevicesAsync()
        {
            try
            {
                _allBlocked.Clear();
                var body = await EdgeFunctionClient.PostJsonAsync(
                    "admin-ops",
                    new { action = "list-blocked", deviceId = DeviceIdentifier.GetDeviceId() },
                    requireAdminSecret: true);

                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("blocked", out var blockedEl) && blockedEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in blockedEl.EnumerateArray())
                    {
                        int id = el.TryGetProperty("id", out var idEl) ? idEl.GetInt32() : 0;
                        string devId = el.TryGetProperty("device_id", out var dEl) ? dEl.GetString() ?? "" : "";
                        string reason = el.TryGetProperty("reason", out var rEl) ? rEl.GetString() ?? "" : "";
                        string blockedBy = el.TryGetProperty("blocked_by", out var bEl) ? bEl.GetString() ?? "" : "";
                        string createdAt = el.TryGetProperty("created_at", out var cEl) && cEl.ValueKind == JsonValueKind.String ? cEl.GetString() ?? "" : "";

                        _allBlocked.Add(new DevBlockedItem
                        {
                            Id = id,
                            DeviceId = devId,
                            Reason = reason,
                            BlockedBy = blockedBy,
                            CreatedAt = createdAt
                        });
                    }
                }

                BlockedDevicesDataGrid.ItemsSource = _allBlocked.ToList();
                LogConsole($"[BlockedDevices] Loaded {_allBlocked.Count} hardware blacklist records.");
            }
            catch (Exception ex)
            {
                LogConsole($"[BlockedDevices] Failed to load blocked devices: {ex.Message}");
            }
        }

        private async void UnblockDevice_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is DevBlockedItem item)
            {
                bool confirm = ModernMessageBox.ShowConfirm(
                    $"Are you sure you want to unblock the following hardware ID?\n\n'{item.DeviceId}'",
                    "Unblock Hardware"
                );

                if (!confirm) return;

                try
                {
                    await EdgeFunctionClient.PostJsonAsync(
                        "admin-ops",
                        new
                        {
                            action = "unblock-device",
                            deviceId = DeviceIdentifier.GetDeviceId(),
                            blockedId = item.Id
                        },
                        requireAdminSecret: true);

                    LogConsole($"[BlockedDevices] Unblocked device '{item.DeviceId}'.");
                    ModernMessageBox.ShowInformation($"Hardware ban for '{item.DeviceId}' has been lifted.", "Success");
                    await LoadBlockedDevicesAsync();
                }
                catch (Exception ex)
                {
                    LogConsole($"[BlockedDevices] Error unblocking device: {ex.Message}");
                }
            }
        }

        #endregion

        #region 4. User Roles & Profiles

        private async Task LoadUsersAsync()
        {
            try
            {
                _allUsers.Clear();
                var profiles = new List<UserProfile>();
                var usersBody = await EdgeFunctionClient.PostJsonAsync(
                    "admin-ops",
                    new { action = "list-users", deviceId = DeviceIdentifier.GetDeviceId() },
                    requireAdminSecret: true);

                using (var uDoc = JsonDocument.Parse(usersBody))
                {
                    if (uDoc.RootElement.TryGetProperty("users", out var usersEl))
                    {
                        profiles = JsonSerializer.Deserialize<List<UserProfile>>(usersEl.GetRawText(), _jsonOpts) ?? new();
                    }
                }

                var tokenBoundDeviceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool tokenBindingsAvailable = false;
                try
                {
                    var tokensBody = await EdgeFunctionClient.PostJsonAsync(
                        "admin-ops",
                        new { action = "list-tokens", deviceId = DeviceIdentifier.GetDeviceId() },
                        requireAdminSecret: true);
                    using var tDoc = JsonDocument.Parse(tokensBody);
                    if (tDoc.RootElement.TryGetProperty("tokens", out var tokensEl))
                    {
                        tokenBoundDeviceIds = GetTokenBoundDeviceIds(tokensEl.GetRawText());
                        tokenBindingsAvailable = true;
                    }
                }
                catch (Exception ex)
                {
                    LogConsole($"[Users] Token binding status unavailable: {ex.Message}");
                }

                foreach (var p in profiles)
                {
                    bool canCheckBinding = tokenBindingsAvailable && !string.IsNullOrWhiteSpace(p.DeviceId);
                    _allUsers.Add(new DevUserItem
                    {
                        Id = p.Id ?? 0,
                        DisplayName = p.DisplayName,
                        BadgeText = p.BadgeText,
                        DeviceId = p.DeviceId,
                        Bio = p.Bio,
                        Level = p.Level,
                        AvatarUrl = p.AvatarUrl,
                        CreatedAt = p.LastSeenText,
                        TokenBindingText = !canCheckBinding
                            ? "Unknown"
                            : tokenBoundDeviceIds.Contains(p.DeviceId) ? "Bound" : "Not bound"
                    });
                }

                _allUsers.Sort((a, b) =>
                {
                    int rankCmp = a.RoleRank.CompareTo(b.RoleRank);
                    if (rankCmp != 0) return rankCmp;
                    return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
                });

                FilterUsers();
                LogConsole($"[Users] Loaded {_allUsers.Count} user profiles.");
            }
            catch (Exception ex)
            {
                LogConsole($"[Users] Error loading user profiles: {ex.Message}");
            }
        }

        private static HashSet<string> GetTokenBoundDeviceIds(string tokenContent)
        {
            var deviceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var doc = JsonDocument.Parse(tokenContent);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new JsonException("The device token response was not an array.");
            }

            foreach (var token in doc.RootElement.EnumerateArray())
            {
                bool hasDeviceIds = false;
                if (token.TryGetProperty("device_ids", out var idsElement) && idsElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var idElement in idsElement.EnumerateArray())
                    {
                        if (idElement.ValueKind != JsonValueKind.String) continue;
                        var deviceId = idElement.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(deviceId))
                        {
                            deviceIds.Add(deviceId);
                            hasDeviceIds = true;
                        }
                    }
                }

                if (!hasDeviceIds &&
                    token.TryGetProperty("device_id", out var legacyIdElement) &&
                    legacyIdElement.ValueKind == JsonValueKind.String)
                {
                    var deviceId = legacyIdElement.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(deviceId))
                    {
                        deviceIds.Add(deviceId);
                    }
                }
            }

            return deviceIds;
        }

        private void UserSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            FilterUsers();
        }

        private void FilterUsers()
        {
            string query = UserSearchTextBox?.Text?.Trim().ToLowerInvariant() ?? string.Empty;
            bool hasUidQuery = TryExtractUidQuery(query, out string uidToken, out int exactUid);

            var filtered = string.IsNullOrWhiteSpace(query)
                ? _allUsers
                : _allUsers.Where(u => MatchesUserSearch(u, query, hasUidQuery, uidToken));

            UsersDataGrid.ItemsSource = filtered
                .OrderBy(u => hasUidQuery && u.Id == exactUid ? 0 : 1)
                .ThenBy(u => u.RoleRank)
                .ThenBy(u => u.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        internal static bool MatchesUserSearch(DevUserItem user, string normalizedQuery, bool hasUidQuery, string uidToken)
        {
            if (user == null)
                return false;

            string uidText = user.Id.ToString();
            if (hasUidQuery && uidText.Contains(uidToken, StringComparison.Ordinal))
                return true;

            if ($"{user.DisplayName} - {uidText}".ToLowerInvariant().Contains(normalizedQuery))
                return true;

            return user.DisplayName.ToLowerInvariant().Contains(normalizedQuery) ||
                   user.DeviceId.ToLowerInvariant().Contains(normalizedQuery) ||
                   user.Bio.ToLowerInvariant().Contains(normalizedQuery);
        }

        internal static bool TryExtractUidQuery(string normalizedQuery, out string uidToken, out int exactUid)
        {
            uidToken = normalizedQuery.Trim();
            exactUid = 0;
            if (string.IsNullOrEmpty(uidToken))
                return false;

            if (uidToken.StartsWith("uid:", StringComparison.Ordinal))
                uidToken = uidToken.Substring(4).Trim();
            else if (uidToken.StartsWith("uid ", StringComparison.Ordinal))
                uidToken = uidToken.Substring(4).Trim();
            else if (uidToken.StartsWith("#", StringComparison.Ordinal))
                uidToken = uidToken.Substring(1).Trim();

            return !string.IsNullOrEmpty(uidToken) && int.TryParse(uidToken, out exactUid);
        }

        private async void ReloadUsers_Click(object sender, RoutedEventArgs e)
        {
            await LoadUsersAsync();
        }

        private async void DeleteUserProfile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.DataContext is not DevUserItem user)
                return;

            if (user.Id <= 0)
            {
                ModernMessageBox.ShowWarning("This profile has an invalid ID and cannot be deleted.", "Invalid Profile");
                return;
            }

            bool confirm = ModernMessageBox.ShowConfirm(
                $"Are you sure you want to delete profile '{user.DisplayName}' (UID {user.Id})?\n\n" +
                $"Token binding: {user.TokenBindingText}.\n" +
                "This removes the profile and unbinds its device from any active token(s).",
                "Delete User Profile",
                isDestructive: true
            );

            if (!confirm) return;

            try
            {
                var delBody = await EdgeFunctionClient.PostJsonAsync(
                    "admin-ops",
                    new
                    {
                        action = "delete-user",
                        deviceId = DeviceIdentifier.GetDeviceId(),
                        userId = user.Id
                    },
                    requireAdminSecret: true);

                using var delDoc = JsonDocument.Parse(delBody);
                bool deletionConfirmed = delDoc.RootElement.TryGetProperty("deletedCount", out var dcEl) &&
                                         dcEl.TryGetInt32(out int deletedCount) &&
                                         deletedCount > 0;
                string verificationFailure = string.Empty;

                if (!deletionConfirmed)
                {
                    LogConsole($"[UserRoles] Could not confirm deletion of profile '{user.DisplayName}' (UID {user.Id}). {verificationFailure}");
                    ModernMessageBox.ShowWarning(
                        string.IsNullOrWhiteSpace(verificationFailure)
                            ? "The profile still exists on the server. The database is not allowing this delete operation. Apply Database/allow_service_role_delete_user_profiles.sql in the Supabase SQL Editor, then try again."
                            : $"The server could not confirm whether the profile was deleted. {verificationFailure} Refresh the list before trying again.",
                        "Profile Not Deleted"
                    );
                    await LoadUsersAsync();
                    return;
                }

                bool avatarDeleted = string.IsNullOrWhiteSpace(user.AvatarUrl) ||
                    await ProfilePictureCacheService.DeleteAvatarAsync(user.Id);
                if (!avatarDeleted)
                {
                    LogConsole($"[UserRoles] Profile '{user.DisplayName}' deleted, but avatar cleanup failed.");
                }

                _allUsers.Remove(user);
                FilterUsers();

                if (_selectedUser?.Id == user.Id)
                {
                    _selectedUser = null;
                    UsersDataGrid.SelectedItem = null;
                }

                LogConsole($"[UserRoles] Profile '{user.DisplayName}' (UID {user.Id}) deleted.");

                int unboundCount = 0;
                if (!string.IsNullOrWhiteSpace(user.DeviceId))
                {
                    try
                    {
                        var tokensBody = await EdgeFunctionClient.PostJsonAsync(
                            "admin-ops",
                            new { action = "list-tokens", deviceId = DeviceIdentifier.GetDeviceId() },
                            requireAdminSecret: true);
                        using var tDoc = JsonDocument.Parse(tokensBody);
                        if (tDoc.RootElement.TryGetProperty("tokens", out var tokensEl) &&
                            tokensEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var tok in tokensEl.EnumerateArray())
                            {
                                bool isActive = !tok.TryGetProperty("is_active", out var aEl) || aEl.ValueKind != JsonValueKind.False;
                                if (!isActive)
                                    continue;

                                string tokenStr = tok.TryGetProperty("token", out var tEl) ? (tEl.GetString() ?? string.Empty) : string.Empty;
                                if (string.IsNullOrWhiteSpace(tokenStr))
                                    continue;

                                bool boundToThisToken = false;
                                if (tok.TryGetProperty("device_ids", out var idsEl) && idsEl.ValueKind == JsonValueKind.Array)
                                {
                                    boundToThisToken = idsEl.EnumerateArray().Any(idEl =>
                                        idEl.ValueKind == JsonValueKind.String &&
                                        string.Equals(idEl.GetString()?.Trim(), user.DeviceId, StringComparison.OrdinalIgnoreCase));
                                }
                                if (!boundToThisToken &&
                                    tok.TryGetProperty("device_id", out var legacyIdEl) &&
                                    legacyIdEl.ValueKind == JsonValueKind.String)
                                {
                                    boundToThisToken = string.Equals(legacyIdEl.GetString()?.Trim(), user.DeviceId, StringComparison.OrdinalIgnoreCase);
                                }

                                if (!boundToThisToken)
                                    continue;

                                await EdgeFunctionClient.PostJsonAsync(
                                    "admin-ops",
                                    new
                                    {
                                        action = "unbind-device",
                                        deviceId = DeviceIdentifier.GetDeviceId(),
                                        token = tokenStr,
                                        targetDeviceId = user.DeviceId
                                    },
                                    requireAdminSecret: true);
                                unboundCount++;
                                LogConsole($"[UserRoles] Unbound device '{user.DeviceId}' from active token '{tokenStr}'.");
                            }
                        }

                        if (unboundCount > 0)
                            await LoadTokensAndDevicesAsync();
                    }
                    catch (Exception unbindEx)
                    {
                        LogConsole($"[UserRoles] Failed to unbind device '{user.DeviceId}' from active token: {unbindEx.Message}");
                    }
                }

                string unbindSuffix = unboundCount > 0 ? $" Unbound from {unboundCount} active token(s)." : string.Empty;
                if (avatarDeleted)
                {
                    ModernMessageBox.ShowInformation($"Profile '{user.DisplayName}' has been deleted.{unbindSuffix}", "Profile Deleted");
                }
                else
                {
                    ModernMessageBox.ShowWarning(
                        $"Profile '{user.DisplayName}' was deleted, but its avatar could not be removed from storage.{unbindSuffix}",
                        "Profile Deleted with Warning"
                    );
                }
            }
            catch (Exception ex)
            {
                LogConsole($"[UserRoles] Error deleting profile '{user.DisplayName}': {ex.Message}");
                ModernMessageBox.ShowError($"An error occurred while deleting the profile: {ex.Message}", "Delete Error");
            }
        }

        private void UsersDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _selectedUser = UsersDataGrid.SelectedItem as DevUserItem;
            if (_selectedUser != null)
            {
                foreach (ComboBoxItem item in RoleLevelComboBox.Items)
                {
                    if (item.Tag?.ToString() == _selectedUser.Level.ToString())
                    {
                        RoleLevelComboBox.SelectedItem = item;
                        break;
                    }
                }
            }
        }

        private async void UpdateRoleButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedUser == null)
            {
                ModernMessageBox.ShowWarning("Please select a user from the table first.", "Warning");
                return;
            }

            var selectedItem = RoleLevelComboBox.SelectedItem as ComboBoxItem;
            if (selectedItem == null || !int.TryParse(selectedItem.Tag?.ToString(), out int newLevel))
                return;

            string roleName = newLevel switch { 0 => "ADMIN", 3 => "MODERATOR", 1 => "SUPPORTER", _ => "MEMBER" };

            bool confirm = ModernMessageBox.ShowConfirm(
                $"Are you sure you want to change user '{_selectedUser.DisplayName}' role to [{roleName}] (Level {newLevel})?",
                "Confirm Role Change"
            );

            if (!confirm) return;

            try
            {
                await EdgeFunctionClient.PostJsonAsync(
                    "admin-ops",
                    new
                    {
                        action = "update-user",
                        deviceId = DeviceIdentifier.GetDeviceId(),
                        userId = _selectedUser.Id,
                        level = newLevel
                    },
                    requireAdminSecret: true);

                LogConsole($"[UserRoles] User '{_selectedUser.DisplayName}' (UID {_selectedUser.Id}) level updated to {newLevel} [{roleName}].");
                ModernMessageBox.ShowInformation($"User '{_selectedUser.DisplayName}' role has been updated to [{roleName}].", "Success");
                await LoadUsersAsync();
            }
            catch (Exception ex)
            {
                ModernMessageBox.ShowError($"Failed to update role: {ex.Message}", "Error");
                LogConsole($"[UserRoles] Error updating role: {ex.Message}");
            }
        }

        private async void ResetUserAvatar_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedUser == null)
            {
                ModernMessageBox.ShowWarning("Please select a user first.", "Warning");
                return;
            }

            bool confirm = ModernMessageBox.ShowConfirm(
                $"Are you sure you want to reset profile picture for '{_selectedUser.DisplayName}'?",
                "Reset Profile Picture"
            );

            if (!confirm) return;

            try
            {
                await ProfilePictureCacheService.DeleteAvatarAsync(_selectedUser.Id);

                await EdgeFunctionClient.PostJsonAsync(
                    "admin-ops",
                    new
                    {
                        action = "update-user",
                        deviceId = DeviceIdentifier.GetDeviceId(),
                        userId = _selectedUser.Id,
                        avatar_url = (string?)null
                    },
                    requireAdminSecret: true);

                LogConsole($"[UserRoles] Avatar for user '{_selectedUser.DisplayName}' reset.");
                ModernMessageBox.ShowInformation("User profile picture has been reset to default initial.", "Success");
                await LoadUsersAsync();
            }
            catch (Exception ex)
            {
                LogConsole($"[UserRoles] Error resetting avatar: {ex.Message}");
            }
        }

        private async void ClearUserBio_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedUser == null)
            {
                ModernMessageBox.ShowWarning("Please select a user first.", "Warning");
                return;
            }

            bool confirm = ModernMessageBox.ShowConfirm(
                $"Are you sure you want to clear bio for '{_selectedUser.DisplayName}'?",
                "Clear User Bio"
            );

            if (!confirm) return;

            try
            {
                await EdgeFunctionClient.PostJsonAsync(
                    "admin-ops",
                    new
                    {
                        action = "update-user",
                        deviceId = DeviceIdentifier.GetDeviceId(),
                        userId = _selectedUser.Id,
                        bio = ""
                    },
                    requireAdminSecret: true);

                LogConsole($"[UserRoles] Bio for user '{_selectedUser.DisplayName}' cleared.");
                ModernMessageBox.ShowInformation("User bio has been cleared.", "Success");
                await LoadUsersAsync();
            }
            catch (Exception ex)
            {
                LogConsole($"[UserRoles] Error clearing bio: {ex.Message}");
            }
        }

        #endregion

        #region 5. Cloud Storage Manager & Orphan Scanner

        public static string FormatStorageBytes(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{(bytes / 1024.0):F1} KB";
            if (bytes < 1024 * 1024 * 1024) return $"{(bytes / (1024.0 * 1024)):F2} MB";
            return $"{(bytes / (1024.0 * 1024 * 1024)):F2} GB";
        }

        private static int? TryParseAppId(string fileName)
        {
            string baseName = Path.GetFileNameWithoutExtension(fileName);
            var match = Regex.Match(baseName, @"\b(\d{4,8})\b");
            if (match.Success && int.TryParse(match.Groups[1].Value, out int appId))
            {
                return appId;
            }
            return null;
        }

        private async Task LoadStorageDataAsync()
        {
            try
            {
                LogConsole("[DevConsole] Fetching R2, GitHub GameBypass, and OnlineFix storage catalogs...");

                var r2Task = R2Config.ListFilesAsync("gamebypass/");
                var githubTask = GitHubReleaseStorageService.TryListGameBypassAssetsAsync();
                var onlineFixR2Task = OnlineFixR2Config.ListFilesAsync("onlinefix/");

                await Task.WhenAll(r2Task, githubTask, onlineFixR2Task);

                var r2Files = await r2Task;
                var githubFiles = await githubTask;
                var onlineFixFiles = await onlineFixR2Task;

                var gameDict = _allGames.GroupBy(g => g.AppId).ToDictionary(g => g.Key, g => g.First());

                _allGameBypassFiles.Clear();
                foreach (var rf in r2Files)
                {
                    string fileName = Path.GetFileName(rf.Key);
                    int? appId = TryParseAppId(fileName);
                    string gameTitle = "—";
                    if (appId.HasValue && gameDict.TryGetValue(appId.Value, out var matched))
                    {
                        gameTitle = matched.Name;
                    }

                    // Extract category from R2 subfolder structure (e.g. gamebypass/DENUVO/12345.zip -> "DENUVO")
                    string category = "OTHERS";
                    var pathParts = rf.Key.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
                    if (pathParts.Length >= 3 && string.Equals(pathParts[0], "gamebypass", StringComparison.OrdinalIgnoreCase))
                    {
                        category = pathParts[1].Trim().ToUpperInvariant();
                    }
                    else if (pathParts.Length == 2 && !string.Equals(pathParts[0], "gamebypass", StringComparison.OrdinalIgnoreCase))
                    {
                        category = pathParts[0].Trim().ToUpperInvariant();
                    }

                    _allGameBypassFiles.Add(new DevStorageFileItem
                    {
                        Key = rf.Key,
                        FileName = fileName,
                        Category = category,
                        StorageProvider = "gamebypass",
                        Url = rf.Url,
                        SizeBytes = rf.Size,
                        LastModified = rf.LastModified,
                        AppId = appId,
                        MatchedGameTitle = gameTitle
                    });
                }

                foreach (var asset in githubFiles)
                {
                    int? appId = TryParseAppId(asset.Name);
                    string gameTitle = "—";
                    if (appId.HasValue && gameDict.TryGetValue(appId.Value, out var matched))
                        gameTitle = matched.Name;

                    _allGameBypassFiles.Add(new DevStorageFileItem
                    {
                        Key = $"github/{asset.Category}/{asset.Name}",
                        FileName = asset.Name,
                        Category = asset.Category,
                        StorageProvider = "github",
                        Url = asset.DownloadUrl,
                        SizeBytes = asset.Size,
                        LastModified = asset.UpdatedAt,
                        AppId = appId,
                        MatchedGameTitle = gameTitle,
                        GitHubAssetId = asset.Id
                    });
                }

                _allOnlineFixFiles.Clear();
                foreach (var bf in onlineFixFiles)
                {
                    string fileName = Path.GetFileName(bf.Key);
                    int? appId = TryParseAppId(fileName);
                    string gameTitle = "—";
                    if (appId.HasValue && gameDict.TryGetValue(appId.Value, out var matched))
                    {
                        gameTitle = matched.Name;
                    }

                    _allOnlineFixFiles.Add(new DevStorageFileItem
                    {
                        Key = bf.Key,
                        FileName = fileName,
                        Category = "—",
                        StorageProvider = "onlinefix",
                        Url = bf.Url,
                        SizeBytes = bf.Size,
                        LastModified = bf.LastModified,
                        AppId = appId,
                        MatchedGameTitle = gameTitle
                    });
                }

                _totalGameBypassBytes = _allGameBypassFiles.Sum(f => f.SizeBytes);
                _totalOnlineFixBytes = _allOnlineFixFiles.Sum(f => f.SizeBytes);

                Dispatcher.Invoke(() =>
                {
                    R2TotalSizeText.Text = FormatStorageBytes(_totalGameBypassBytes);
                    R2TotalFilesText.Text = $"{_allGameBypassFiles.Count:N0} files";

                    B2TotalSizeText.Text = FormatStorageBytes(_totalOnlineFixBytes);
                    B2TotalFilesText.Text = $"{_allOnlineFixFiles.Count:N0} files";

                    ApplyStorageFilter();
                });

                LogConsole($"[DevConsole] Storage loaded: GameBypass R2 + GitHub={_allGameBypassFiles.Count} files ({FormatStorageBytes(_totalGameBypassBytes)}), OnlineFix={_allOnlineFixFiles.Count} files ({FormatStorageBytes(_totalOnlineFixBytes)}).");
            }
            catch (Exception ex)
            {
                LogConsole($"[DevConsole] Error loading cloud storage data: {ex.Message}");
            }
        }

        private void StorageSubTab_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;

            if (StorageSubTabMaintenanceRadio?.IsChecked == true)
            {
                StorageDataGridContainer.Visibility = Visibility.Collapsed;
                StorageMaintenanceContainer.Visibility = Visibility.Visible;
                StorageSearchContainer.Visibility = Visibility.Collapsed;
                UploadStorageFileButton.Visibility = Visibility.Collapsed;
                if (StorageCategoryFilterContainer != null) StorageCategoryFilterContainer.Visibility = Visibility.Collapsed;
            }
            else
            {
                StorageDataGridContainer.Visibility = Visibility.Visible;
                StorageMaintenanceContainer.Visibility = Visibility.Collapsed;
                StorageSearchContainer.Visibility = Visibility.Visible;
                UploadStorageFileButton.Visibility = Visibility.Visible;

                if (StorageSubTabOnlineFixRadio?.IsChecked == true)
                {
                    _activeStorageCategory = "onlinefix";
                    if (StorageCategoryFilterContainer != null) StorageCategoryFilterContainer.Visibility = Visibility.Collapsed;
                }
                else
                {
                    _activeStorageCategory = "gamebypass";
                    if (StorageCategoryFilterContainer != null) StorageCategoryFilterContainer.Visibility = Visibility.Visible;
                }

                ApplyStorageFilter();
            }
        }

        private void StorageCategoryFilter_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            if (sender is RadioButton rb && rb.Tag is string cat)
            {
                _selectedStorageCategory = cat.Trim().ToUpperInvariant();
                ApplyStorageFilter();
            }
        }

        private void StorageSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyStorageFilter();
        }

        private void ApplyStorageFilter()
        {
            var sourceList = _activeStorageCategory == "onlinefix" ? _allOnlineFixFiles : _allGameBypassFiles;

            if (_activeStorageCategory == "gamebypass" && !string.Equals(_selectedStorageCategory, "ALL", StringComparison.OrdinalIgnoreCase))
            {
                sourceList = sourceList.Where(f => string.Equals(f.Category, _selectedStorageCategory, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            string query = StorageSearchTextBox?.Text?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(query))
            {
                StorageDataGrid.ItemsSource = sourceList.OrderByDescending(f => f.LastModified ?? DateTime.MinValue).ToList();
            }
            else
            {
                var filtered = sourceList.Where(f =>
                    f.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    f.Key.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    f.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    f.AppIdText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    f.MatchedGameTitle.Contains(query, StringComparison.OrdinalIgnoreCase)
                ).OrderByDescending(f => f.LastModified ?? DateTime.MinValue).ToList();

                StorageDataGrid.ItemsSource = filtered;
            }
        }

        private async void RefreshStorageButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                RefreshStorageButton.IsEnabled = false;
                await LoadStorageDataAsync();
            }
            finally
            {
                RefreshStorageButton.IsEnabled = true;
            }
        }

        private async void UploadStorageFile_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string initialCat = _selectedStorageCategory != "ALL" ? _selectedStorageCategory : "DENUVO";
                var dialog = new UI.Dialogs.DevStorageUploadDialog(_allGames, _activeStorageCategory, initialCat);
                dialog.Owner = Window.GetWindow(this);
                if (dialog.ShowDialog() == true && dialog.UploadSucceeded)
                {
                    LogConsole($"[DevConsole] Archive uploaded: '{dialog.UploadedKey}' to {dialog.UploadedStorageType}. Reloading storage...");
                    await LoadStorageDataAsync();

                    // Auto-refresh views and caches so newly uploaded bypass/onlinefix appears immediately with real name
                    OnlineFixR2Config.InvalidateListCache();
                    R2Config.InvalidateListCache();
                    GameBypassView.InvalidateCache();
                    OnlineFixView.InvalidateCache();
                    DashboardView.InvalidateCache();
                    _ = DashboardView.RefreshNewestManifestsAsync();
                }
            }
            catch (Exception ex)
            {
                LogConsole($"[DevConsole] Error launching storage upload dialog: {ex.Message}");
            }
        }

        private async void DownloadStorageFile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is DevStorageFileItem item)
            {
                try
                {
                    var saveDialog = new Microsoft.Win32.SaveFileDialog
                    {
                        Title = $"Save {item.FileName} to disk",
                        FileName = item.FileName,
                        Filter = "Archive Files (*.zip;*.7z;*.rar;*.tar.gz)|*.zip;*.7z;*.rar;*.tar.gz|All Files (*.*)|*.*"
                    };

                    if (saveDialog.ShowDialog(Window.GetWindow(this)) == true)
                    {
                        string targetPath = saveDialog.FileName;
                        LogConsole($"[DevConsole] Downloading '{item.Key}' ({item.FormattedSize}) to '{targetPath}'...");

                        btn.IsEnabled = false;
                        btn.Content = "⏳ Downloading...";

                        try
                        {
                            if (item.StorageProvider == "github")
                            {
                                await GitHubReleaseStorageService.DownloadAssetToPathAsync(item.Url, targetPath);
                            }
                            else if (item.StorageProvider == "gamebypass")
                            {
                                await R2Config.DownloadFileToPathAsync(item.Key, targetPath);
                            }
                            else
                            {
                                await OnlineFixR2Config.DownloadFileToPathAsync(item.Key, targetPath);
                            }

                            LogConsole($"[DevConsole] Download complete: '{targetPath}'");
                            ModernMessageBox.ShowInformation($"Successfully downloaded '{item.FileName}' ({item.FormattedSize}) to:\n{targetPath}", "Download Complete");
                        }
                        finally
                        {
                            btn.IsEnabled = true;
                            btn.Content = "⬇ Download";
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogConsole($"[DevConsole] Error downloading '{item.Key}': {ex.Message}");
                    ModernMessageBox.ShowError($"Failed to download '{item.FileName}': {ex.Message}", "Download Failed");
                }
            }
        }

        private async void CopyStorageFileUrl_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button && ((Button)sender).DataContext is DevStorageFileItem item)
            {
                try
                {
                    string url;
                    string validity;
                    if (item.StorageProvider == "github")
                    {
                        url = item.Url;
                        validity = "public GitHub release URL";
                    }
                    else
                    {
                        string bucketType = item.StorageProvider == "onlinefix" ? "onlinefix" : "bypass";
                        url = await R2Config.GetPresignedDownloadUrlAsync(item.Key, bucketType);
                        validity = "signed URL, valid for 5 minutes";
                    }

                    Clipboard.SetText(url);
                    LogConsole($"[DevConsole] Copied {validity} for '{item.Key}' to clipboard.");
                    ModernMessageBox.ShowInformation($"Copied {validity} to clipboard:\n\n{url}", "Link Copied");
                }
                catch (Exception ex)
                {
                    LogConsole($"[DevConsole] Error copying storage URL: {ex.Message}");
                }
            }
        }

        private async void DeleteStorageFile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is DevStorageFileItem item)
            {
                try
                {
                    string providerName = item.StorageProvider switch
                    {
                        "github" => "GitHub Releases",
                        "gamebypass" => "Cloudflare R2 (GameBypass account)",
                        _ => "Cloudflare R2 (OnlineFix account)"
                    };
                    bool confirm = ModernMessageBox.ShowConfirm(
                        $"Are you sure you want to PERMANENTLY delete '{item.Key}' ({item.FormattedSize}) from {providerName}?\n\nThis cannot be undone.",
                        "Delete Cloud File",
                        isDestructive: true,
                        owner: Window.GetWindow(this)
                    );

                    if (!confirm) return;

                    btn.IsEnabled = false;
                    btn.Content = "Deleting...";

                    bool deleted = false;
                    if (item.StorageProvider == "github")
                    {
                        string? token = PromptGitHubToken("Delete GitHub release asset");
                        if (string.IsNullOrWhiteSpace(token) || !item.GitHubAssetId.HasValue)
                        {
                            btn.IsEnabled = true;
                            btn.Content = "🗑 Delete";
                            return;
                        }
                        await GitHubReleaseStorageService.DeleteAssetAsync(item.GitHubAssetId.Value, token);
                        deleted = true;
                    }
                    else if (item.StorageProvider == "gamebypass")
                    {
                        deleted = await R2Config.DeleteFileAsync(item.Key);
                    }
                    else
                    {
                        deleted = await OnlineFixR2Config.DeleteFileAsync(item.Key);
                    }

                    if (deleted)
                    {
                        LogConsole($"[DevConsole] Deleted '{item.Key}' from {providerName}.");
                        ModernMessageBox.ShowInformation($"File '{item.FileName}' has been deleted from {providerName}.", "File Deleted");
                        await LoadStorageDataAsync();

                        // Auto-refresh views and list caches so deleted file immediately disappears
                        OnlineFixR2Config.InvalidateListCache();
                        R2Config.InvalidateListCache();
                        GameBypassView.InvalidateCache();
                        OnlineFixView.InvalidateCache();
                        DashboardView.InvalidateCache();
                        _ = DashboardView.RefreshNewestManifestsAsync();
                    }
                    else
                    {
                        ModernMessageBox.ShowError($"Failed to delete '{item.Key}'. Please check the dev console logs.", "Deletion Failed");
                        btn.IsEnabled = true;
                        btn.Content = "🗑 Delete";
                    }
                }
                catch (Exception ex)
                {
                    LogConsole($"[DevConsole] Error deleting '{item.Key}': {ex.Message}");
                    ModernMessageBox.ShowError($"Error deleting file: {ex.Message}", "Delete Error");
                    btn.IsEnabled = true;
                    btn.Content = "🗑 Delete";
                }
            }
        }

        private void ClearAvatarDiskCache_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamPluginManager", "AvatarCache");
                if (Directory.Exists(cacheDir))
                {
                    var files = Directory.GetFiles(cacheDir, "*.jpg");
                    int count = 0;
                    long bytes = 0;
                    foreach (var f in files)
                    {
                        try
                        {
                            var fi = new FileInfo(f);
                            bytes += fi.Length;
                            File.Delete(f);
                            count++;
                        }
                        catch { }
                    }

                    string sizeStr = (bytes / 1024.0).ToString("F1") + " KB";
                    LogConsole($"[Storage] Local avatar cache cleared: {count} files removed ({sizeStr}).");
                    ModernMessageBox.ShowInformation($"Successfully removed {count} local avatar cache files ({sizeStr}).", "Cache Cleared");
                }
                else
                {
                    ModernMessageBox.ShowInformation("Local avatar cache directory is empty or does not exist.", "Info");
                }
            }
            catch (Exception ex)
            {
                LogConsole($"[Storage] Error clearing avatar cache: {ex.Message}");
            }
        }

        private async void ScanOrphanStorage_Click(object sender, RoutedEventArgs e)
        {
            StorageLogsTextBox.Text = "=== STORAGE ORPHAN SCANNER STARTED ===\r\nScanning OnlineFix and GameBypass Cloudflare R2 accounts...\r\n";
            try
            {
                var knownAppIds = new HashSet<int>(_allGames.Select(g => g.AppId));
                var orphanOnlineFix = new List<string>();
                var orphanR2 = new List<string>();

                // 1. Scan Cloudflare R2 OnlineFix
                try
                {
                    var onlineFixFiles = await OnlineFixR2Config.ListFilesAsync("onlinefix/");
                    StorageLogsTextBox.AppendText($"\r\n[Cloudflare R2 OnlineFix] Found {onlineFixFiles.Count} files in 'onlinefix/'\r\n");
                    foreach (var f in onlineFixFiles)
                    {
                        string fileName = Path.GetFileNameWithoutExtension(f.Key);
                        if (int.TryParse(fileName, out int aid))
                        {
                            if (!knownAppIds.Contains(aid))
                            {
                                orphanOnlineFix.Add(f.Key);
                            }
                        }
                    }
                }
                catch (Exception onlineFixEx)
                {
                    StorageLogsTextBox.AppendText($"[Cloudflare R2 OnlineFix] Scan error: {onlineFixEx.Message}\r\n");
                }

                // 2. Scan Cloudflare R2 gamebypass/
                try
                {
                    var r2Files = await R2Config.ListFilesAsync("gamebypass/");
                    StorageLogsTextBox.AppendText($"[Cloudflare R2] Found {r2Files.Count} files in 'gamebypass/'\r\n");
                    foreach (var f in r2Files)
                    {
                        string fileName = Path.GetFileNameWithoutExtension(f.Key);
                        if (int.TryParse(fileName, out int aid))
                        {
                            if (!knownAppIds.Contains(aid))
                            {
                                orphanR2.Add(f.Key);
                            }
                        }
                    }
                }
                catch (Exception r2Ex)
                {
                    StorageLogsTextBox.AppendText($"[Cloudflare R2] Scan error: {r2Ex.Message}\r\n");
                }

                StorageLogsTextBox.AppendText("\r\n=== SCAN RESULTS ===\r\n");
                StorageLogsTextBox.AppendText($"Orphan R2 OnlineFix files (no DB entry): {orphanOnlineFix.Count}\r\n");
                foreach (var o in orphanOnlineFix) StorageLogsTextBox.AppendText($"  • {o}\r\n");

                StorageLogsTextBox.AppendText($"\r\nOrphan R2 GameBypass files (no DB entry): {orphanR2.Count}\r\n");
                foreach (var o in orphanR2) StorageLogsTextBox.AppendText($"  • {o}\r\n");

                StorageLogsTextBox.AppendText("\r\nScan completed successfully.");
            }
            catch (Exception ex)
            {
                StorageLogsTextBox.AppendText($"\r\nScan failed with exception: {ex.Message}\r\n");
            }
        }

        #endregion

        #region 6. Pinned Announcement

        private BroadcastAnnouncement? _activeBroadcast;

        private async Task LoadActiveBroadcastAsync()
        {
            try
            {
                _activeBroadcast = await CommunityChatService.GetActiveBroadcastAsync();
                Dispatcher.Invoke(() =>
                {
                    if (_activeBroadcast != null)
                    {
                        ActiveBroadcastPanel.Visibility = Visibility.Visible;
                        NoActiveBroadcastText.Visibility = Visibility.Collapsed;
                        DeleteBroadcastBtn.IsEnabled = true;

                        ActiveBroadcastTitleText.Text = _activeBroadcast.Title;
                        ActiveBroadcastMessageText.Text = _activeBroadcast.Message;
                        ActiveBroadcastTimeText.Text = $"Posted: {_activeBroadcast.FormattedTime}";
                    }
                    else
                    {
                        ActiveBroadcastPanel.Visibility = Visibility.Collapsed;
                        NoActiveBroadcastText.Visibility = Visibility.Visible;
                        DeleteBroadcastBtn.IsEnabled = false;
                    }
                });
            }
            catch (Exception ex)
            {
                LogConsole($"[Announcement] Error loading active broadcast: {ex.Message}");
            }
        }

        private async void RefreshBroadcast_Click(object sender, RoutedEventArgs e)
        {
            await LoadActiveBroadcastAsync();
        }

        private async void BroadcastMessage_Click(object sender, RoutedEventArgs e)
        {
            string title = BroadcastTitleInput?.Text?.Trim() ?? "";
            string body = BroadcastBodyInput?.Text?.Trim() ?? "";

            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(body))
            {
                ModernMessageBox.ShowWarning("Announcement title and message body cannot be empty.", "Warning");
                return;
            }

            bool confirm = ModernMessageBox.ShowConfirm(
                $"Are you sure you want to display this broadcast announcement beneath the MainShell header for users with an active token?\n\nTitle: {title}\n\nMessage:\n{body}",
                "Confirm Announcement"
            );

            if (!confirm) return;

            try
            {
                if (!await EnsureAdminSessionAuthenticatedAsync())
                    return;

                var result = await CommunityChatService.PublishBroadcastAsync(title, body);
                if (result.Success)
                {
                    LogConsole($"[Announcement] Pinned broadcast successfully published: '{title}'");
                    ModernMessageBox.ShowInformation("Pinned broadcast announcement successfully published.", "Success");
                    await LoadActiveBroadcastAsync();
                    if (WindowNavigator.GetMainShell() is { } shell)
                        await shell.RefreshPinnedAnnouncementAsync();
                }
                else
                {
                    ModernMessageBox.ShowError($"Failed to publish announcement: {result.ErrorMessage}", "Error");
                }
            }
            catch (Exception ex)
            {
                LogConsole($"[Announcement] Error publishing broadcast: {ex.Message}");
            }
        }

        private async void DeleteBroadcast_Click(object sender, RoutedEventArgs e)
        {
            if (_activeBroadcast == null)
            {
                ModernMessageBox.ShowWarning("There is no active pinned announcement to delete.", "Notice");
                return;
            }

            bool confirm = ModernMessageBox.ShowConfirm(
                $"Are you sure you want to delete and unpin the active broadcast announcement?\n\n'{_activeBroadcast.Title}'",
                "Delete Announcement",
                isDestructive: true
            );

            if (!confirm) return;

            try
            {
                if (!await EnsureAdminSessionAuthenticatedAsync())
                    return;

                var result = await CommunityChatService.DeleteBroadcastAsync();
                if (result.Success)
                {
                    LogConsole("[Announcement] Pinned broadcast announcement deleted and unpinned.");
                    ModernMessageBox.ShowInformation("Broadcast announcement has been removed and unpinned.", "Success");
                    await LoadActiveBroadcastAsync();
                    if (WindowNavigator.GetMainShell() is { } shell)
                        await shell.RefreshPinnedAnnouncementAsync();
                }
                else
                {
                    ModernMessageBox.ShowError($"Failed to delete announcement: {result.ErrorMessage}", "Error");
                }
            }
            catch (Exception ex)
            {
                LogConsole($"[Announcement] Error deleting broadcast: {ex.Message}");
            }
        }

        #endregion

        #region 7. Diagnostics & System Console

        private async void RunDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            DiagnosticsSummaryText.Text = "Running endpoint latency tests...";
            LogConsole("\r\n=== STARTING SYSTEM DIAGNOSTICS & PING TESTS ===");

            var tests = new List<(string Name, Func<Task<long>> Action)>
            {
                ("Supabase Database REST", async () => {
                    var sw = Stopwatch.StartNew();
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"{SupabaseConfig.SupabaseUrl}/rest/v1/");
                    req.Headers.Add("apikey", SupabaseConfig.SupabaseKey);
                    var resp = await http.SendAsync(req);
                    sw.Stop();
                    return resp.IsSuccessStatusCode ? sw.ElapsedMilliseconds : throw new Exception($"HTTP {(int)resp.StatusCode}");
                }),
                ("Supabase Storage API", async () => {
                    var sw = Stopwatch.StartNew();
                    await EdgeFunctionClient.PostJsonAsync(
                        "admin-ops",
                        new { action = "ping-storage", deviceId = DeviceIdentifier.GetDeviceId() },
                        requireAdminSecret: true);
                    sw.Stop();
                    return sw.ElapsedMilliseconds;
                }),
                ("Cloudflare R2 OnlineFix Endpoint", async () => {
                    var sw = Stopwatch.StartNew();
                    await OnlineFixR2Config.ListFilesAsync("test_ping/");
                    sw.Stop();
                    return sw.ElapsedMilliseconds;
                }),
                ("Cloudflare R2 S3 Endpoint", async () => {
                    var sw = Stopwatch.StartNew();
                    await R2Config.ListFilesAsync("test_ping/");
                    sw.Stop();
                    return sw.ElapsedMilliseconds;
                }),
                ("Steam Store API", async () => {
                    var sw = Stopwatch.StartNew();
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                    var resp = await http.GetAsync("https://store.steampowered.com/api/appdetails?appids=730");
                    sw.Stop();
                    return resp.IsSuccessStatusCode ? sw.ElapsedMilliseconds : throw new Exception($"HTTP {(int)resp.StatusCode}");
                })
            };

            int successCount = 0;
            foreach (var test in tests)
            {
                try
                {
                    long ms = await test.Action();
                    LogConsole($"  ✅ {test.Name,-30} : SUCCESS ({ms} ms)");
                    successCount++;
                }
                catch (Exception ex)
                {
                    LogConsole($"  ❌ {test.Name,-30} : FAILED ({ex.Message})");
                }
            }

            DiagnosticsSummaryText.Text = $"Diagnostics completed: {successCount}/{tests.Count} services online.";
            LogConsole($"=== DIAGNOSTICS COMPLETED: {successCount}/{tests.Count} ONLINE ===\r\n");
        }

        private void CopyLogs_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(DiagnosticsConsoleTextBox.Text))
                {
                    Clipboard.SetText(DiagnosticsConsoleTextBox.Text);
                    ModernMessageBox.ShowInformation("Diagnostic console logs copied to clipboard.", "Copied");
                }
            }
            catch (Exception ex)
            {
                LogConsole($"[Console] Copy error: {ex.Message}");
            }
        }

        private void ClearConsole_Click(object sender, RoutedEventArgs e)
        {
            DiagnosticsConsoleTextBox.Text = $"Console cleared at {DateTime.Now:HH:mm:ss}.\r\n";
        }

        private void LogConsole(string message)
        {
            string timeStamp = DateTime.Now.ToString("HH:mm:ss");
            string formatted = $"[{timeStamp}] {message}";
            Logger.Log(formatted);

            Dispatcher.InvokeAsync(() =>
            {
                DiagnosticsConsoleTextBox?.AppendText(formatted + Environment.NewLine);
                DiagnosticsConsoleTextBox?.ScrollToEnd();
            });
        }

        #endregion

        #region 8. Custom Launch Tutorials Manager

        private async Task LoadTutorialsAsync(bool forceRefresh = false)
        {
            try
            {
                Dispatcher.Invoke(() =>
                {
                    TutorialsCountText.Text = "Loading tutorials from Cloudflare R2...";
                });

                var list = await CustomLaunchTutorialService.GetAllTutorialsAsync(forceRefresh: forceRefresh);
                _allTutorials.Clear();
                _allTutorials.AddRange(list);

                ApplyTutorialsFilter();

                Dispatcher.Invoke(() =>
                {
                    TutorialsCountText.Text = $"Total: {_allTutorials.Count} tutorials active in R2";
                    LogConsole($"[CustomLaunch] Loaded {_allTutorials.Count} tutorials from R2.");
                });
            }
            catch (Exception ex)
            {
                LogConsole($"[CustomLaunch] Error loading tutorials: {ex.Message}");
                Dispatcher.Invoke(() =>
                {
                    TutorialsCountText.Text = "Failed to load tutorials from R2";
                });
            }
        }

        private void TutorialFilter_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            if (sender is RadioButton rb && rb.Tag is string tag)
            {
                _selectedTutorialPlatformFilter = tag.Trim().ToUpperInvariant();
                ApplyTutorialsFilter();
            }
        }

        private void ApplyTutorialsFilter()
        {
            Dispatcher.Invoke(() =>
            {
                string search = TutorialSearchTextBox?.Text?.Trim().ToLowerInvariant() ?? "";
                _filteredTutorials.Clear();
                foreach (var tut in _allTutorials)
                {
                    bool matchesPlatform = _selectedTutorialPlatformFilter == "ALL" ||
                        string.Equals(tut.ApplicableTo, "ALL", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tut.ApplicableTo, _selectedTutorialPlatformFilter, StringComparison.OrdinalIgnoreCase);

                    if (!matchesPlatform) continue;

                    if (string.IsNullOrWhiteSpace(search) ||
                        tut.GameTitle.ToLowerInvariant().Contains(search) ||
                        tut.AppId.ToString().Contains(search) ||
                        tut.RecommendedExecutable.ToLowerInvariant().Contains(search) ||
                        tut.ApplicableTo.ToLowerInvariant().Contains(search))
                    {
                        _filteredTutorials.Add(tut);
                    }
                }
            });
        }

        private void TutorialSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyTutorialsFilter();
        }

        private async void RefreshTutorials_Click(object sender, RoutedEventArgs e)
        {
            await LoadTutorialsAsync(forceRefresh: true);
        }

        private void NewTutorialButton_Click(object sender, RoutedEventArgs e)
        {
            _selectedTutorial = null;
            TutorialsListBox.SelectedItem = null;
            EditorAppIdTextBox.Text = "";
            EditorGameTitleTextBox.Text = "";
            EditorSummaryTextBox.Text = "";
            EditorExeTextBox.Text = "";
            EditorArgsTextBox.Text = "";
            EditorNotesTextBox.Text = "";
            if (EditorPlatformComboBox != null)
            {
                EditorPlatformComboBox.SelectedIndex = 0; // ALL
            }

            _editingSteps.Clear();
            _editingSteps.Add(new TutorialStep
            {
                StepNumber = 1,
                Title = "Extract Game Files / Bypass / Fix",
                Description = "Extract all required game files or bypass patches into the game's root installation folder."
            });
            _editingSteps.Add(new TutorialStep
            {
                StepNumber = 2,
                Title = "Configure Executable & Launch Arguments",
                Description = "Set the target executable and launch parameters, or click Auto-Apply to configure automatically."
            });
            _editingSteps.Add(new TutorialStep
            {
                StepNumber = 3,
                Title = "Launch Game",
                Description = "Launch the game using the PLAY button in your Game Library or via desktop shortcut."
            });

            TutorialEditorTitle.Text = "Tutorial Editor: Create New";
            DeleteTutorialButton.IsEnabled = false;
        }

        private void TutorialsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (TutorialsListBox.SelectedItem is CustomLaunchTutorial tut)
            {
                _selectedTutorial = tut;
                EditorAppIdTextBox.Text = tut.AppId.ToString();
                EditorGameTitleTextBox.Text = tut.GameTitle;
                EditorSummaryTextBox.Text = tut.Summary;
                EditorExeTextBox.Text = tut.RecommendedExecutable;
                EditorArgsTextBox.Text = tut.RecommendedArguments;
                EditorNotesTextBox.Text = tut.Notes;

                if (EditorPlatformComboBox != null)
                {
                    string targetPlatform = string.IsNullOrWhiteSpace(tut.ApplicableTo) ? "ALL" : tut.ApplicableTo.ToUpperInvariant();
                    int targetIdx = 0;
                    for (int i = 0; i < EditorPlatformComboBox.Items.Count; i++)
                    {
                        if (EditorPlatformComboBox.Items[i] is ComboBoxItem cbi && string.Equals(cbi.Tag?.ToString(), targetPlatform, StringComparison.OrdinalIgnoreCase))
                        {
                            targetIdx = i;
                            break;
                        }
                    }
                    EditorPlatformComboBox.SelectedIndex = targetIdx;
                }

                _editingSteps.Clear();
                if (tut.Steps != null)
                {
                    foreach (var s in tut.Steps)
                    {
                        _editingSteps.Add(new TutorialStep
                        {
                            StepNumber = s.StepNumber,
                            Title = s.Title,
                            Description = s.Description
                        });
                    }
                }

                TutorialEditorTitle.Text = $"Tutorial Editor: {tut.GameTitle} (ID: {tut.AppId})";
                DeleteTutorialButton.IsEnabled = true;
            }
        }

        private void EditorAppIdTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            // Auto lookup title if empty and user types valid AppID
            if (int.TryParse(EditorAppIdTextBox.Text.Trim(), out int appId) && appId > 0)
            {
                if (string.IsNullOrWhiteSpace(EditorGameTitleTextBox.Text))
                {
                    var match = _allGames.FirstOrDefault(g => g.AppId == appId);
                    if (match != null && !string.IsNullOrWhiteSpace(match.Name))
                    {
                        EditorGameTitleTextBox.Text = match.Name;
                    }
                }
            }
        }

        private void LookupCatalogGame_Click(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(EditorAppIdTextBox.Text.Trim(), out int appId) && appId > 0)
            {
                var match = _allGames.FirstOrDefault(g => g.AppId == appId);
                if (match != null && !string.IsNullOrWhiteSpace(match.Name))
                {
                    EditorGameTitleTextBox.Text = match.Name;
                    ModernMessageBox.Show($"Game found in catalog: {match.Name}", "Game Found", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                ModernMessageBox.Show($"Game with AppID {appId} was not found in the local catalog.", "Not Found", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                ModernMessageBox.Show("Please enter a valid numeric Steam AppID.", "Invalid AppID", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void AddStepButton_Click(object sender, RoutedEventArgs e)
        {
            int nextNumber = _editingSteps.Count + 1;
            _editingSteps.Add(new TutorialStep
            {
                StepNumber = nextNumber,
                Title = $"Step {nextNumber}",
                Description = ""
            });
        }

        private void RemoveStepButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is TutorialStep step)
            {
                _editingSteps.Remove(step);
                // Renumber steps
                for (int i = 0; i < _editingSteps.Count; i++)
                {
                    _editingSteps[i].StepNumber = i + 1;
                }
            }
        }

        private async void PublishTutorial_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!int.TryParse(EditorAppIdTextBox.Text.Trim(), out int appId) || appId <= 0)
                {
                    ModernMessageBox.Show("Please enter a valid positive numeric Steam AppID.", "Validation Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                string title = EditorGameTitleTextBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(title))
                {
                    ModernMessageBox.Show("Game title cannot be empty.", "Validation Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                string platform = (EditorPlatformComboBox?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "ALL";

                PublishTutorialButton.IsEnabled = false;
                PublishTutorialButton.Content = "Publishing to R2...";

                var tutorial = new CustomLaunchTutorial
                {
                    AppId = appId,
                    GameTitle = title,
                    ApplicableTo = platform,
                    Summary = EditorSummaryTextBox.Text.Trim(),
                    RecommendedExecutable = EditorExeTextBox.Text.Trim(),
                    RecommendedArguments = EditorArgsTextBox.Text.Trim(),
                    Notes = EditorNotesTextBox.Text.Trim(),
                    Steps = _editingSteps.ToList()
                };

                bool success = await CustomLaunchTutorialService.SaveTutorialAsync(tutorial);
                if (success)
                {
                    LogConsole($"[CustomLaunch] Tutorial for '{title}' (AppID: {appId}, Platform: {platform}) published successfully to R2.");
                    ModernMessageBox.Show(
                        $"Custom Launch tutorial for '{title}' successfully published to Cloudflare R2!\n\nTarget Platform: {platform}\nThe tutorial is now live and will appear in details view for compatible games.",
                        "Published Successfully",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information
                    );
                    await LoadTutorialsAsync(forceRefresh: true);
                }
                else
                {
                    ModernMessageBox.Show("Failed to publish tutorial to Cloudflare R2. Check network connection or dev logs.", "Publish Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                LogConsole($"[CustomLaunch] Publish error: {ex.Message}");
                ModernMessageBox.Show($"Error while publishing: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                PublishTutorialButton.IsEnabled = true;
                PublishTutorialButton.Content = "🚀 Publish to Cloud (R2)";
            }
        }

        private async void DeleteTutorial_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!int.TryParse(EditorAppIdTextBox.Text.Trim(), out int appId) || appId <= 0)
                {
                    ModernMessageBox.Show("Please select a tutorial to delete first.", "No Selection", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var confirm = ModernMessageBox.Show(
                    $"Are you sure you want to permanently delete the custom launch tutorial for AppID {appId} ({EditorGameTitleTextBox.Text}) from Cloudflare R2?",
                    "Confirm Tutorial Deletion",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question
                );

                if (confirm != MessageBoxResult.Yes) return;

                DeleteTutorialButton.IsEnabled = false;
                bool success = await CustomLaunchTutorialService.DeleteTutorialAsync(appId);
                if (success)
                {
                    LogConsole($"[CustomLaunch] Tutorial for AppID {appId} deleted from R2.");
                    ModernMessageBox.Show("Tutorial successfully deleted from Cloudflare R2.", "Deleted Successfully", MessageBoxButton.OK, MessageBoxImage.Information);
                    NewTutorialButton_Click(this, new RoutedEventArgs());
                    await LoadTutorialsAsync(forceRefresh: true);
                }
                else
                {
                    ModernMessageBox.Show("Failed to delete tutorial from Cloudflare R2.", "Delete Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                LogConsole($"[CustomLaunch] Delete error: {ex.Message}");
                ModernMessageBox.Show($"Error while deleting: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                DeleteTutorialButton.IsEnabled = true;
            }
        }

        #endregion
    }

    #region View Models for DevView

    public class DevManifestGame : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }

        public int AppId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Genre { get; set; } = string.Empty;
        public string StorageType { get; set; } = string.Empty;
        public string FolderPath { get; set; } = string.Empty;
        public string UploadDate { get; set; } = string.Empty;
        public ManifestFile? RawManifest { get; set; }

        private bool _isVersionLocked;
        public bool IsVersionLocked
        {
            get => _isVersionLocked;
            set
            {
                if (_isVersionLocked != value)
                {
                    _isVersionLocked = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVersionLocked)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VersionLockLabel)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VersionLockGlyph)));
                }
            }
        }

        private bool _isVersionLockBusy;
        public bool IsVersionLockBusy
        {
            get => _isVersionLockBusy;
            set
            {
                if (_isVersionLockBusy != value)
                {
                    _isVersionLockBusy = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVersionLockBusy)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanToggleVersionLock)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VersionLockLabel)));
                }
            }
        }

        public bool CanToggleVersionLock => !IsVersionLockBusy;
        public string VersionLockLabel => IsVersionLockBusy ? "..." : (IsVersionLocked ? "Locked" : "Auto");
        public string VersionLockGlyph => IsVersionLocked ? "\uE72E" : "\uE785";
    }

    public class DevTokenRevokeItem
    {
        public string Token { get; set; } = string.Empty;
        public string DisplayNames { get; set; } = string.Empty;
        public string DeviceCountText { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public string StatusBadge { get; set; } = string.Empty;
        public string VerifiedAt { get; set; } = string.Empty;
        public List<string> BoundDeviceIds { get; set; } = new();
    }

    public class DevDeviceAccessItem
    {
        public string DeviceId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Token { get; set; } = string.Empty;
        public string SlotName { get; set; } = string.Empty;
        public int SlotIndex { get; set; }
        public List<string> BoundDeviceIds { get; set; } = new();
    }

    public class DevBlockedItem
    {
        public int Id { get; set; }
        public string DeviceId { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public string BlockedBy { get; set; } = string.Empty;
        public string CreatedAt { get; set; } = string.Empty;
    }

    public class DevUserItem
    {
        public int Id { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string BadgeText { get; set; } = string.Empty;
        public string DeviceId { get; set; } = string.Empty;
        public string Bio { get; set; } = string.Empty;
        public int Level { get; set; }
        public string? AvatarUrl { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
        public string TokenBindingText { get; set; } = "Unknown";

        public int RoleRank => Level switch
        {
            0 => 0, // Admin
            3 => 1, // Moderator
            1 => 2, // Supporter
            2 => 3, // Member
            _ => 4
        };
    }

    public class DevStorageFileItem
    {

        public string Key { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string StorageProvider { get; set; } = "gamebypass"; // "gamebypass" or "onlinefix"
        public string Category { get; set; } = "—";
        public string Url { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string FormattedSize => DevView.FormatStorageBytes(SizeBytes);
        public DateTime? LastModified { get; set; }
        public string FormattedDate => LastModified.HasValue ? LastModified.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";

        public int? AppId { get; set; }
        public string AppIdText => AppId.HasValue ? AppId.Value.ToString() : "—";
        public string MatchedGameTitle { get; set; } = "—";
        public long? GitHubAssetId { get; set; }
        public string ProviderDisplay => StorageProvider switch
        {
            "github" => "GitHub",
            "onlinefix" => "R2 OnlineFix",
            _ => "R2 Bypass"
        };

        public Brush MatchedTitleForeground => MatchedGameTitle != "—"
            ? (Brush)new BrushConverter().ConvertFromString("#F1F5F9")!
            : (Brush)new BrushConverter().ConvertFromString("#64748B")!;

        public string KeyIcon => StorageProvider switch
        {
            "gamebypass" => "🚀",
            "github" => "GH",
            _ => "📦"
        };

        public Visibility CategoryBadgeVisibility => ((StorageProvider == "gamebypass" || StorageProvider == "github") && !string.IsNullOrWhiteSpace(Category) && Category != "—")
            ? Visibility.Visible : Visibility.Collapsed;

        public Visibility NoCategoryVisibility => CategoryBadgeVisibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;

        public Brush CategoryBadgeBackground => Category.ToUpperInvariant() switch
        {
            "DENUVO" => (Brush)new BrushConverter().ConvertFromString("#2A194C")!,
            "UBISOFT" => (Brush)new BrushConverter().ConvertFromString("#0D2A3A")!,
            "EA" => (Brush)new BrushConverter().ConvertFromString("#33180D")!,
            "ROCKSTAR" => (Brush)new BrushConverter().ConvertFromString("#33220A")!,
            _ => (Brush)new BrushConverter().ConvertFromString("#1E293B")!
        };

        public Brush CategoryBadgeBorder => Category.ToUpperInvariant() switch
        {
            "DENUVO" => (Brush)new BrushConverter().ConvertFromString("#8B5CF6")!,
            "UBISOFT" => (Brush)new BrushConverter().ConvertFromString("#06B6D4")!,
            "EA" => (Brush)new BrushConverter().ConvertFromString("#F97316")!,
            "ROCKSTAR" => (Brush)new BrushConverter().ConvertFromString("#F59E0B")!,
            _ => (Brush)new BrushConverter().ConvertFromString("#475569")!
        };

        public Brush CategoryBadgeForeground => Category.ToUpperInvariant() switch
        {
            "DENUVO" => (Brush)new BrushConverter().ConvertFromString("#C084FC")!,
            "UBISOFT" => (Brush)new BrushConverter().ConvertFromString("#38BDF8")!,
            "EA" => (Brush)new BrushConverter().ConvertFromString("#FB923C")!,
            "ROCKSTAR" => (Brush)new BrushConverter().ConvertFromString("#FBBF24")!,
            _ => (Brush)new BrushConverter().ConvertFromString("#94A3B8")!
        };

        public Brush SizeBadgeBackground => SizeBytes > 1024L * 1024 * 1024
            ? (Brush)new BrushConverter().ConvertFromString("#33EC4899")!
            : (Brush)new BrushConverter().ConvertFromString("#2010B981")!;

        public Brush SizeBadgeBorder => SizeBytes > 1024L * 1024 * 1024
            ? (Brush)new BrushConverter().ConvertFromString("#EC4899")!
            : (Brush)new BrushConverter().ConvertFromString("#10B981")!;

        public Brush SizeBadgeForeground => SizeBytes > 1024L * 1024 * 1024
            ? (Brush)new BrushConverter().ConvertFromString("#F472B6")!
            : (Brush)new BrushConverter().ConvertFromString("#34D399")!;
    }

    #endregion
}
