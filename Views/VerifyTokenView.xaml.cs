using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Net.NetworkInformation;
using System.Management;
using System.Text.Json.Serialization;
using SteamPluginManager;
using SteamPluginManager.Services.Security;

namespace SteamPluginManager.Views
{
    public partial class VerifyTokenView : UserControl
    {
        private static readonly string ThumbnailCacheFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SteamPluginManager", "ThumbnailCache");

        private MainWindow? _mainWindow;
        private CancellationTokenSource? _coverLoadCts;

        public VerifyTokenView()
        {
            InitializeComponent();
            VerifyLogoImage.Source = CreateThemeIcon();
            App.ThemeChanged += ThemeChanged_Handler;
            Loaded += VerifyTokenView_Loaded;
            Unloaded += VerifyTokenView_Unloaded;
        }

        private void ThemeChanged_Handler(object? sender, EventArgs e)
        {
            VerifyLogoImage.Source = CreateThemeIcon();
        }

        private static BitmapImage CreateThemeIcon()
        {
            var icon = new BitmapImage();
            icon.BeginInit();
            icon.UriSource = new Uri(App.GetThemeIconPath(), UriKind.Absolute);
            icon.CacheOption = BitmapCacheOption.OnLoad;
            icon.EndInit();
            icon.Freeze();
            return icon;
        }

        private void VerifyTokenView_Unloaded(object sender, RoutedEventArgs e)
        {
            App.ThemeChanged -= ThemeChanged_Handler;
            _coverLoadCts?.Cancel();
            _coverLoadCts?.Dispose();
            _coverLoadCts = null;
            StopLoadingAnimation();
        }

        public void SetToken(string token)
        {
            try
            {
                TokenInput.Text = token;
                TokenInput.Focus();
                TokenInput.CaretIndex = TokenInput.Text?.Length ?? 0;
            }
            catch { }
        }

        private void VerifyTokenView_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _mainWindow = Application.Current.MainWindow as MainWindow;

                // Enable input field and set focus
                TokenInput.IsEnabled = true;
                TokenInput.Focus();
                LoadingGrid.Visibility = Visibility.Collapsed;
                StopLoadingAnimation();

                // Display masked Device Hardware ID
                try
                {
                    string id = DeviceIdentifier.GetDeviceId();
                    if (!string.IsNullOrWhiteSpace(id) && id != "UNKNOWN")
                    {
                        string masked = id.Length > 12 ? $"{id.Substring(0, 4)}...{id.Substring(id.Length - 4)}" : id;
                        if (DeviceIdBadgeText != null)
                            DeviceIdBadgeText.Text = $"Hardware ID: {masked}";
                    }
                    else if (DeviceIdBadgeText != null)
                    {
                        DeviceIdBadgeText.Text = "Hardware ID: Standard PC";
                    }
                }
                catch { }

                _ = LoadRandomGameCoverAsync();

                Logger.Log("[VerifyTokenView] UI initialized");
            }
            catch (Exception ex)
            {
                Logger.Log($"[VerifyTokenView] Error in Loaded: {ex.Message}");
                ModernMessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task LoadRandomGameCoverAsync()
        {
            _coverLoadCts?.Cancel();
            _coverLoadCts?.Dispose();
            var cts = new CancellationTokenSource();
            _coverLoadCts = cts;
            var token = cts.Token;

            try
            {
                IReadOnlyList<ManifestFile> catalog = HZManifestView.GetCachedManifestFiles();
                if (catalog.Count == 0)
                {
                    catalog = await Task.Run(() =>
                    {
                        var diskJson = CacheManager.GetHzmCache("hzm_manifest_data");
                        return string.IsNullOrWhiteSpace(diskJson)
                            ? (IReadOnlyList<ManifestFile>)Array.Empty<ManifestFile>()
                            : SupabaseConfig.ParseManifestFilesFromJson(diskJson);
                    }, token);
                }

                if (catalog.Count == 0)
                    catalog = await SupabaseConfig.GetMostDownloadedManifestFilesAsync(80);

                if (token.IsCancellationRequested || catalog.Count == 0)
                    return;

                var candidates = catalog
                    .Where(m => !m.IsAdult && m.AppId is int appId && appId > 0 && !string.IsNullOrWhiteSpace(m.Name))
                    .GroupBy(m => m.AppId!.Value)
                    .Select(g => g.First())
                    .OrderBy(_ => Random.Shared.Next())
                    .ToList();

                    if (candidates.Count == 0)
                        return;

                    int index = 0;
                    int? lastAppId = null;

                    while (!token.IsCancellationRequested)
                    {
                        int attemptsThisCycle = 0;
                        bool displayed = false;

                        while (!token.IsCancellationRequested && attemptsThisCycle < Math.Min(6, candidates.Count))
                        {
                        if (index >= candidates.Count)
                        {
                            candidates = candidates.OrderBy(_ => Random.Shared.Next()).ToList();
                            index = 0;
                        }

                        var candidate = candidates[index++];
                        attemptsThisCycle++;

                            if (candidate.AppId is not int appId || (candidates.Count > 1 && appId == lastAppId))
                                continue;

                            string? coverUri = SharedHttpClient.TryGetCachedPortraitUri(appId, ThumbnailCacheFolder)
                                ?? await SharedHttpClient.EnsurePortraitCoverCachedAsync(appId, ThumbnailCacheFolder);

                            if (token.IsCancellationRequested || string.IsNullOrWhiteSpace(coverUri))
                                continue;

                            BitmapImage bitmap;
                            try
                            {
                                bitmap = await Task.Run(() =>
                                {
                                    var img = new BitmapImage();
                                    img.BeginInit();
                                    img.UriSource = new Uri(coverUri, UriKind.Absolute);
                                    img.CacheOption = BitmapCacheOption.OnLoad;
                                    img.EndInit();
                                    img.Freeze();
                                    return img;
                                }, token);
                            }
                            catch
                            {
                                continue;
                            }

                            if (token.IsCancellationRequested)
                                return;

                            if (CoverArtworkImage != null)
                            {
                                CoverArtworkImage.Source = bitmap;
                                var fadeIn = new DoubleAnimation(0.45, 1.0, TimeSpan.FromMilliseconds(280))
                                {
                                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                                };
                                CoverArtworkImage.BeginAnimation(OpacityProperty, fadeIn);
                            }

                            if (CoverTitleText != null && CoverCaptionBorder != null)
                            {
                                CoverTitleText.Text = candidate.Name.Trim();
                                CoverCaptionBorder.Visibility = Visibility.Visible;
                            }

                            lastAppId = appId;
                            displayed = true;
                            break;
                        }

                        await Task.Delay(displayed ? 3000 : 1500, token);
                    }
                }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Log($"[VerifyTokenView] Random cover load skipped: {ex.Message}");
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
                    Duration = new Duration(TimeSpan.FromSeconds(1)),
                    RepeatBehavior = RepeatBehavior.Forever
                };
                VerifySpinnerRotate?.BeginAnimation(RotateTransform.AngleProperty, animation);
            }
            catch { }
        }

        private void StopLoadingAnimation()
        {
            try
            {
                VerifySpinnerRotate?.BeginAnimation(RotateTransform.AngleProperty, null);
            }
            catch { }
        }

        private void PasteButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    string text = Clipboard.GetText()?.Trim() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        TokenInput.Text = text;
                        TokenInput.Focus();
                        TokenInput.CaretIndex = TokenInput.Text.Length;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[VerifyTokenView] Paste error: {ex.Message}");
            }
        }

        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            TokenInput.Text = string.Empty;
            TokenInput.Focus();
        }

        private void TokenInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter && VerifyButton.IsEnabled)
                VerifyButton_Click(VerifyButton, new RoutedEventArgs());
        }

        private void OnClickHere(object sender, RoutedEventArgs e)
        {
            Logger.Log("[VerifyTokenView] Click here link clicked - opening in-app token generator");
            try
            {
                WindowNavigator.NavigateToGenerateToken();
            }
            catch (Exception ex)
            {
                Logger.Log($"[VerifyTokenView] Failed to open in-app token generator: {ex.Message}");
                ModernMessageBox.Show("Unable to open the token generator. Please visit: https://hzluamanager-get-token.lovable.app", "Open Link Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BackToDashboard_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Logger.Log("[VerifyTokenView] Back button clicked - Navigating to Dashboard");
                WindowNavigator.NavigateToDashboard();
            }
            catch (Exception ex)
            {
                Logger.Log($"[VerifyTokenView] Error in BackToDashboard_Click: {ex.Message}");
                ModernMessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void VerifyButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string? token = TokenInput.Text?.Trim();

                if (string.IsNullOrEmpty(token))
                {
                    StatusMessage.Foreground = (System.Windows.Media.Brush)TryFindResource("DangerButtonBrush");
                    StatusMessage.Text = "❌ Please enter a token";
                    return;
                }

                // Show loading state
                VerifyButton.IsEnabled = false;
                LoadingGrid.Visibility = Visibility.Visible;
                StartLoadingAnimation();
                LoadingText.Text = "Verifying token...";
                StatusMessage.Text = "";

                Logger.Log($"[VerifyTokenView] Verifying token: {token.Substring(0, Math.Min(20, token.Length))}...");

                // Get device ID
                await DeviceIdentityService.ResolveAndMigrateAsync();
                string deviceId = DeviceIdentifier.GetDeviceId();
                Logger.Log($"[VerifyTokenView] Device ID: {deviceId}");

                // Call Supabase to verify token
                VerificationResult verification = await VerifyTokenAsync(token, deviceId);
                DashboardView.InvalidateDeviceTokenCache();

                if (verification.IsBlocked)
                {
                    StopLoadingAnimation();
                    LoadingGrid.Visibility = Visibility.Collapsed;
                    VerifyButton.IsEnabled = true;
                    StatusMessage.Foreground = (System.Windows.Media.Brush)TryFindResource("DangerButtonBrush");
                    StatusMessage.Text = "⛔ This device has been permanently blocked by administrator.";
                    Logger.Log($"[VerifyTokenView] Device is permanently blocked.");
                }
                else if (verification.IsExpiredOrRevoked)
                {
                    StopLoadingAnimation();
                    LoadingGrid.Visibility = Visibility.Collapsed;
                    VerifyButton.IsEnabled = true;
                    StatusMessage.Foreground = (System.Windows.Media.Brush)TryFindResource("DangerButtonBrush");
                    StatusMessage.Text = "❌ Token is expired/revoked";
                    Logger.Log($"[VerifyTokenView] Token is expired or revoked, redirecting to VerifyTokenView");

                    WindowNavigator.NextViewAfterVerify = null;
                    WindowNavigator.NavigateToVerifyToken();
                }
                else if (verification.IsValid)
                {
                    StopLoadingAnimation();
                    LoadingGrid.Visibility = Visibility.Collapsed;
                    StatusMessage.Foreground = (System.Windows.Media.Brush)TryFindResource("SuccessButtonBrush");
                    StatusMessage.Text = "✓ Token verified successfully! Redirecting...";
                    Logger.Log($"[VerifyTokenView] Token verified successfully");

                    // Immediately reload user profile in MainShell top-right header
                    _ = WindowNavigator.GetMainShell()?.LoadUserProfileHeaderAsync();

                    // Navigate to the originally requested view (if any)
                    await System.Threading.Tasks.Task.Delay(1500);
                    try
                    {
                        var next = WindowNavigator.NextViewAfterVerify;
                        WindowNavigator.NextViewAfterVerify = null;
                        if (string.Equals(next, "GameBypass", StringComparison.OrdinalIgnoreCase))
                            WindowNavigator.NavigateToGameBypass();
                        else if (string.Equals(next, "OnlineFix", StringComparison.OrdinalIgnoreCase))
                            WindowNavigator.NavigateToOnlineFix();
                        else if (string.Equals(next, "Dashboard", StringComparison.OrdinalIgnoreCase))
                            WindowNavigator.NavigateToDashboard();
                        else // default to HZManifest
                            WindowNavigator.NavigateToHZManifest();
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[VerifyTokenView] Navigation after verify failed: {ex.Message}");
                        WindowNavigator.NavigateToHZManifest();
                    }
                }
                else
                {
                    StopLoadingAnimation();
                    LoadingGrid.Visibility = Visibility.Collapsed;
                    VerifyButton.IsEnabled = true;
                    StatusMessage.Foreground = (System.Windows.Media.Brush)TryFindResource("DangerButtonBrush");
                    StatusMessage.Text = "❌ Invalid token or token has reached the two-device limit";
                    Logger.Log($"[VerifyTokenView] Token verification failed");
                }
            }
            catch (Exception ex)
            {
                StopLoadingAnimation();
                VerifyButton.IsEnabled = true;
                LoadingGrid.Visibility = Visibility.Collapsed;
                StatusMessage.Foreground = (System.Windows.Media.Brush)TryFindResource("DangerButtonBrush");
                StatusMessage.Text = $"Error: {ex.Message}";
                Logger.Log($"[VerifyTokenView] Error: {ex.Message}");
            }
        }

        private async System.Threading.Tasks.Task<VerificationResult> VerifyTokenAsync(string token, string deviceId)
        {
            try
            {
                // Check if this device is permanently blocked by administrator
                if (await DashboardView.IsDeviceBlockedAsync(deviceId))
                {
                    Logger.Log($"[VerifyTokenView] Hardware ID {deviceId} is permanently blocked.");
                    return new VerificationResult(false, false, true);
                }

                // Query Supabase to check if token exists and is not used
                using (var http = new System.Net.Http.HttpClient())
                {
                    http.Timeout = TimeSpan.FromSeconds(15);

                    // URL encode the token for the query
                    string escapedToken = Uri.EscapeDataString(token);
                    var url = $"{SupabaseConfig.SupabaseUrl}/rest/v1/device_tokens?token=eq.{escapedToken}&select=token,device_id,device_ids,verified_at,is_active";

                    var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
                    request.Headers.Add("apikey", SupabaseConfig.SupabaseKey);
                    request.Headers.Add("Authorization", $"Bearer {SupabaseConfig.SupabaseKey}");

                    Logger.Log($"[VerifyTokenView] Querying Supabase for token: {escapedToken}");
                    Logger.Log($"[VerifyTokenView] URL: {url}");

                    var response = await http.SendAsync(request);
                    var content = await response.Content.ReadAsStringAsync();

                    Logger.Log($"[VerifyTokenView] Supabase response status: {response.StatusCode}");
                    Logger.Log($"[VerifyTokenView] Supabase response content: {content}");

                    if (!response.IsSuccessStatusCode)
                    {
                        Logger.Log($"[VerifyTokenView] Failed to query Supabase: {content}");
                        return new VerificationResult(false, false);
                    }

                    // Parse response
                    var options = new System.Text.Json.JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    };
                    var tokens = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.List<TokenRecord>>(content, options);

                    Logger.Log($"[VerifyTokenView] Parsed tokens count: {tokens?.Count ?? 0}");

                    if (tokens == null || tokens.Count == 0)
                    {
                        Logger.Log($"[VerifyTokenView] Token not found in database");
                        return new VerificationResult(false, false);
                    }

                    var tokenRecord = tokens[0];
                    var boundDeviceIds = GetBoundDeviceIds(tokenRecord);
                    Logger.Log($"[VerifyTokenView] Token found - device_id: {tokenRecord.device_id ?? "NULL"}, device_ids: {string.Join(",", boundDeviceIds)}, is_active: {tokenRecord.is_active?.ToString() ?? "NULL"}");

                    if (tokenRecord.is_active == false)
                    {
                        Logger.Log($"[VerifyTokenView] Token is inactive/revoked");
                        return new VerificationResult(false, true);
                    }

                    if (boundDeviceIds.Any(existingDeviceId => string.Equals(existingDeviceId, deviceId, StringComparison.OrdinalIgnoreCase)))
                    {
                        Logger.Log($"[VerifyTokenView] Token already bound to this device: {deviceId}");
                        await DeviceIdentityService.ResolveAndMigrateAsync();
                        return new VerificationResult(true, false);
                    }

                    if (boundDeviceIds.Count >= 2)
                    {
                        Logger.Log($"[VerifyTokenView] Token has reached the maximum of two devices");
                        return new VerificationResult(false, false);
                    }

                    // Token is valid for a second device - update the bound devices in Supabase
                    var updatedDeviceIds = boundDeviceIds
                        .Concat(new[] { deviceId })
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    string escapedTokenForUpdate = Uri.EscapeDataString(token);
                    var updateUrl = $"{SupabaseConfig.SupabaseUrl}/rest/v1/device_tokens?token=eq.{escapedTokenForUpdate}";
                    var updateBody = new
                    {
                        device_id = updatedDeviceIds.FirstOrDefault() ?? deviceId,
                        device_ids = updatedDeviceIds,
                        verified_at = DateTime.UtcNow
                    };

                    var updateRequest = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Patch, updateUrl);
                    updateRequest.Headers.Add("apikey", SupabaseConfig.SupabaseKey);
                    updateRequest.Headers.Add("Authorization", $"Bearer {SupabaseConfig.SupabaseKey}");
                    updateRequest.Headers.Add("Prefer", "return=minimal");

                    var jsonBody = System.Text.Json.JsonSerializer.Serialize(updateBody);
                    updateRequest.Content = new System.Net.Http.StringContent(
                        jsonBody,
                        System.Text.Encoding.UTF8,
                        "application/json"
                    );

                    Logger.Log($"[VerifyTokenView] Updating token with device ID: {deviceId}");
                    Logger.Log($"[VerifyTokenView] Update body: {jsonBody}");

                    var updateResponse = await http.SendAsync(updateRequest);
                    var updateContent = await updateResponse.Content.ReadAsStringAsync();

                    Logger.Log($"[VerifyTokenView] Update response status: {updateResponse.StatusCode}");
                    Logger.Log($"[VerifyTokenView] Update response content: {updateContent}");

                    if (updateResponse.IsSuccessStatusCode)
                    {
                        Logger.Log($"[VerifyTokenView] Token updated successfully");
                        await DeviceIdentityService.ResolveAndMigrateAsync();
                        return new VerificationResult(true, false);
                    }
                    else
                    {
                        Logger.Log($"[VerifyTokenView] Failed to update token: {updateContent}");
                        return new VerificationResult(false, false);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[VerifyTokenView] Exception in VerifyTokenAsync: {ex.Message}");
                Logger.Log($"[VerifyTokenView] Stack trace: {ex.StackTrace}");
                return new VerificationResult(false, false);
            }
        }

        private static List<string> GetBoundDeviceIds(TokenRecord tokenRecord)
        {
            var boundDeviceIds = tokenRecord.device_ids?
                .Where(id => DeviceIdentifier.IsValidDeviceId(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? new List<string>();

            if (boundDeviceIds.Count == 0 && DeviceIdentifier.IsValidDeviceId(tokenRecord.device_id))
            {
                boundDeviceIds.Add(tokenRecord.device_id!.Trim());
            }

            return boundDeviceIds;
        }

        private class VerificationResult
        {
            public VerificationResult(bool isValid, bool isExpiredOrRevoked, bool isBlocked = false)
            {
                IsValid = isValid;
                IsExpiredOrRevoked = isExpiredOrRevoked;
                IsBlocked = isBlocked;
            }

            public bool IsValid { get; }
            public bool IsExpiredOrRevoked { get; }
            public bool IsBlocked { get; }
        }

        private class TokenRecord
        {
            [JsonPropertyName("token")]
            public string token { get; set; } = "";

            [JsonPropertyName("device_id")]
            public string? device_id { get; set; }

            [JsonPropertyName("device_ids")]
            public List<string>? device_ids { get; set; }

            [JsonPropertyName("verified_at")]
            public DateTime? verified_at { get; set; }

            [JsonPropertyName("is_active")]
            public bool? is_active { get; set; }
        }
    }
}
