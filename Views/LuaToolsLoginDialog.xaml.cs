using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using SteamPluginManager.Helpers;

namespace SteamPluginManager.Views
{
    /// <summary>
    /// Isolated WebView2 dialog that automates Discord OAuth login on lua.tools,
    /// extracts the active session cookie header, and validates it against the manifest endpoint.
    /// </summary>
    public partial class LuaToolsLoginDialog : Window
    {
        private const string LuaToolsHomeUrl = "https://lua.tools/";
        private const string LuaToolsDownloadUrl = "https://lua.tools/api/manifest/download";
        private const string LuaToolsValidationUrl = "https://lua.tools/api/manifest/download?appid=730&source=Luie&game_name=Counter-Strike%202";
        private const int MaxCredentialLength = 16384;

        private DispatcherTimer? _pollTimer;
        private bool _isCookieFound;
        private bool _isEvaluating;
        private bool _isClosing;
        private bool _clearedExpiredSessionOnce;
        private string? _rejectedCookieHeader;
        private DateTime _lastLoginClickTime = DateTime.MinValue;
        private DateTime _lastAuthorizeClickTime = DateTime.MinValue;

        public string? ExtractedCookie { get; private set; }
        public bool UserCanceled { get; private set; } = true;

        public LuaToolsLoginDialog()
        {
            InitializeComponent();

            Loaded += async (_, _) => await InitializeBrowserAsync();
            Closing += (_, _) => StopAndCleanupBrowser();
            Closed += (_, _) => WebViewHelper.TerminateBrowserProcess(Browser);
        }

        private void StopAndCleanupBrowser()
        {
            _isClosing = true;
            _pollTimer?.Stop();
            _pollTimer = null;
            WebViewHelper.TerminateBrowserProcess(Browser);
        }

        private async Task InitializeBrowserAsync()
        {
            try
            {
                LoadingStatusText.Text = "Initializing isolated browser profile...";
                string userDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "HZLuaManager",
                    "LuaToolsBrowserProfile");
                Directory.CreateDirectory(userDataFolder);

                var environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
                await Browser.EnsureCoreWebView2Async(environment);
                WebViewHelper.TrackBrowserProcess(Browser);

                Browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
                Browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
                Browser.NavigationCompleted += Browser_NavigationCompleted;

                LoadingStatusText.Text = "Connecting to lua.tools...";
                Browser.Source = new Uri(LuaToolsHomeUrl);

                _pollTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(1.0)
                };
                _pollTimer.Tick += async (_, _) => await CheckSessionStateAsync();
                _pollTimer.Start();
            }
            catch (Exception ex)
            {
                Logger.Log($"[LuaToolsLoginDialog] Failed to initialize WebView2: {ex.Message}");
                LoadingOverlay.Visibility = Visibility.Collapsed;
                StatusText.Text = $"Browser initialization failed: {ex.Message}";
            }
        }

        private async void Browser_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
            await CheckSessionStateAsync();
        }

        private async Task CheckSessionStateAsync()
        {
            if (_isCookieFound || _isEvaluating || Browser.CoreWebView2 == null)
                return;

            _isEvaluating = true;
            try
            {
                string currentUrl = Browser.Source?.ToString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(currentUrl))
                    return;

                if (currentUrl.Contains("discord.com/login", StringComparison.OrdinalIgnoreCase) ||
                    currentUrl.Contains("discord.com/register", StringComparison.OrdinalIgnoreCase))
                {
                    StatusText.Text = "Please log in to your Discord account in the window above...";
                    return;
                }

                if (currentUrl.Contains("discord.com/oauth2/authorize", StringComparison.OrdinalIgnoreCase))
                {
                    StatusText.Text = "Authorizing Discord access with lua.tools...";
                    await TryClickDiscordAuthorizeAsync();
                    return;
                }

                if (!Uri.TryCreate(currentUrl, UriKind.Absolute, out var currentUri) ||
                    !currentUri.Host.EndsWith("lua.tools", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                // Wait for the Supabase OAuth callback route to finish writing cookies and redirecting.
                if (currentUri.AbsolutePath.StartsWith("/auth/callback", StringComparison.OrdinalIgnoreCase))
                {
                    StatusText.Text = "Completing Discord login callback...";
                    return;
                }

                var cookies = await Browser.CoreWebView2.CookieManager.GetCookiesAsync(LuaToolsDownloadUrl);
                var activeCookies = GetActiveCookies(cookies);
                if (HasSessionCookie(activeCookies))
                {
                    string cookieHeader = string.Join("; ", activeCookies.Select(c => $"{c.Name}={c.Value}"));
                    if (!string.IsNullOrWhiteSpace(cookieHeader) &&
                        cookieHeader.Length <= MaxCredentialLength &&
                        !string.Equals(cookieHeader, _rejectedCookieHeader, StringComparison.Ordinal))
                    {
                        StatusText.Text = "Verifying retrieved lua.tools cookie...";
                        var validationResult = await ValidateCookieAsync(cookieHeader);
                        if (validationResult == CookieValidationResult.Valid)
                        {
                            OnCookieRetrieved(cookieHeader);
                            return;
                        }

                        _rejectedCookieHeader = cookieHeader;
                        if (validationResult == CookieValidationResult.Unauthorized && !_clearedExpiredSessionOnce)
                        {
                            _clearedExpiredSessionOnce = true;
                            StatusText.Text = "Existing lua.tools session expired. Resetting for fresh Discord login...";
                            await ClearDomainCookiesAsync("https://lua.tools", "https://db.lua.tools");
                            Browser.CoreWebView2.Navigate(LuaToolsHomeUrl);
                            return;
                        }
                    }
                }

                if (await TryClickLoginWithDiscordAsync())
                {
                    return;
                }

                StatusText.Text = "Waiting for lua.tools Discord login...";
            }
            catch (Exception ex)
            {
                Logger.Log($"[LuaToolsLoginDialog] Session check error: {ex.Message}");
            }
            finally
            {
                _isEvaluating = false;
            }
        }

        private static List<CoreWebView2Cookie> GetActiveCookies(IReadOnlyList<CoreWebView2Cookie>? cookies)
        {
            var result = new List<CoreWebView2Cookie>();
            if (cookies == null) return result;

            DateTime nowUtc = DateTime.UtcNow;
            foreach (var cookie in cookies)
            {
                if (cookie == null || string.IsNullOrWhiteSpace(cookie.Name))
                    continue;
                if (cookie.Name.IndexOfAny([';', '\r', '\n', '=']) >= 0)
                    continue;
                if (cookie.Value == null || cookie.Value.IndexOfAny([';', '\r', '\n']) >= 0)
                    continue;

                bool isSessionOrUnexpired = cookie.IsSession || cookie.Expires.ToUniversalTime() > nowUtc;
                if (!isSessionOrUnexpired)
                    continue;

                result.Add(cookie);
            }

            return result;
        }

        private static bool HasSessionCookie(IReadOnlyList<CoreWebView2Cookie> cookies)
        {
            return cookies.Any(c =>
                !c.Name.StartsWith("__cf", StringComparison.OrdinalIgnoreCase) &&
                !c.Name.StartsWith("_cf", StringComparison.OrdinalIgnoreCase) &&
                !c.Name.Equals("cf_clearance", StringComparison.OrdinalIgnoreCase));
        }

        private enum CookieValidationResult
        {
            Valid,
            Unauthorized,
            TransientError
        }

        private static async Task<CookieValidationResult> ValidateCookieAsync(string cookieHeader)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, LuaToolsValidationUrl);
                request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
                request.Headers.TryAddWithoutValidation("User-Agent", "HZLuaManager/1.0");

                using var response = await SharedHttpClient.Instance.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead);

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    return CookieValidationResult.Unauthorized;

                return (int)response.StatusCode < 500
                    ? CookieValidationResult.Valid
                    : CookieValidationResult.TransientError;
            }
            catch (Exception ex)
            {
                Logger.Log($"[LuaToolsLoginDialog] Cookie validation request failed: {ex.Message}");
                return CookieValidationResult.TransientError;
            }
        }

        private async Task<bool> TryClickLoginWithDiscordAsync()
        {
            if (Browser.CoreWebView2 == null) return false;
            if ((DateTime.Now - _lastLoginClickTime).TotalSeconds < 4.0) return true;

            const string script = @"
                (() => {
                    const buttons = Array.from(document.querySelectorAll('button, a, [role=""button""]'));
                    for (const btn of buttons) {
                        if (btn.disabled) continue;
                        const text = (btn.innerText || btn.textContent || '').trim().toLowerCase();
                        if (text.includes('login with discord') ||
                            text.includes('sign in with discord') ||
                            text.includes('continue with discord') ||
                            text.includes('log in with discord')) {
                            btn.click();
                            return 'clicked';
                        }
                    }
                    return 'none';
                })();
            ";

            string result = await Browser.ExecuteScriptAsync(script);
            if (!string.IsNullOrWhiteSpace(result) && result.Contains("clicked", StringComparison.Ordinal))
            {
                _lastLoginClickTime = DateTime.Now;
                StatusText.Text = "Starting Discord OAuth login on lua.tools...";
                return true;
            }

            return false;
        }

        private async Task TryClickDiscordAuthorizeAsync()
        {
            if (Browser.CoreWebView2 == null) return;
            if ((DateTime.Now - _lastAuthorizeClickTime).TotalSeconds < 2.5) return;

            const string script = @"
                (() => {
                    const buttons = Array.from(document.querySelectorAll('button'));
                    for (const btn of buttons) {
                        if (btn.disabled) continue;
                        const text = (btn.innerText || btn.textContent || '').trim().toLowerCase();
                        if (text === 'authorize' ||
                            text === 'otorisasikan' ||
                            text === 'autoriser' ||
                            text === 'autorizar' ||
                            btn.getAttribute('type') === 'submit') {
                            btn.click();
                            return 'clicked';
                        }
                    }
                    return 'waiting';
                })();
            ";

            string result = await Browser.ExecuteScriptAsync(script);
            if (!string.IsNullOrWhiteSpace(result) && result.Contains("clicked", StringComparison.Ordinal))
            {
                _lastAuthorizeClickTime = DateTime.Now;
            }
        }

        private void OnCookieRetrieved(string cookieHeader)
        {
            if (_isCookieFound) return;

            _isCookieFound = true;
            UserCanceled = false;
            _pollTimer?.Stop();

            ExtractedCookie = cookieHeader;
            StatusText.Text = "lua.tools cookie retrieved and verified!";

            Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(350);
                if (_isClosing) return;
                DialogResult = true;
                Close();
            });
        }

        private async Task ClearDomainCookiesAsync(params string[] urls)
        {
            if (Browser.CoreWebView2 == null) return;

            foreach (string url in urls)
            {
                var cookies = await Browser.CoreWebView2.CookieManager.GetCookiesAsync(url);
                foreach (var cookie in cookies)
                {
                    Browser.CoreWebView2.CookieManager.DeleteCookie(cookie);
                }
            }
        }

        private async void SwitchAccountButton_Click(object sender, RoutedEventArgs e)
        {
            if (Browser.CoreWebView2 == null) return;

            SwitchAccountButton.IsEnabled = false;
            try
            {
                _rejectedCookieHeader = null;
                _clearedExpiredSessionOnce = false;
                StatusText.Text = "Clearing lua.tools and Discord session cookies...";
                await ClearDomainCookiesAsync("https://lua.tools", "https://db.lua.tools", "https://discord.com");
                Browser.CoreWebView2.Navigate(LuaToolsHomeUrl);
            }
            catch (Exception ex)
            {
                Logger.Log($"[LuaToolsLoginDialog] Failed to switch account: {ex.Message}");
                StatusText.Text = $"Could not clear session: {ex.Message}";
            }
            finally
            {
                SwitchAccountButton.IsEnabled = true;
            }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
