using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using SteamPluginManager.Services.Security;

namespace SteamPluginManager
{
    public partial class App : Application
    {
        public static event EventHandler? LanguageChanged;
        public static event EventHandler? ThemeChanged;
        public static string ThemeIconFileName { get; private set; } = "SGR.ico";
        private Mutex? _singleInstanceMutex;
        private Views.SplashWindow? _splashWindow;

        public static void RaiseLanguageChanged()
        {
            try
            {
                LanguageChanged?.Invoke(Application.Current, EventArgs.Empty);
            }
            catch { }
        }

        public static void RaiseThemeChanged()
        {
            try { ThemeChanged?.Invoke(Application.Current, EventArgs.Empty); } catch { }
        }

        public static string GetThemeIconPath() => Path.Combine(AppContext.BaseDirectory, "Config", ThemeIconFileName);

        public static void SetThemeIcon(string themeName)
        {
            ThemeIconFileName = GetThemeIconFileName(themeName);
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _singleInstanceMutex = new Mutex(true, "Local\\HZLuaManagerSingleInstance", out bool createdNew);
            if (!createdNew)
            {
                try { ApplySavedTheme(); } catch { }
                ModernMessageBox.Show("HZ Lua Manager is already running.", "Already Running", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            try
            {
                ApplySavedTheme();
                ApplySavedLanguage();
            }
            catch (Exception ex)
            {
                try { Logger.Log($"App startup failed to apply resources: {ex.Message}"); } catch { }
            }

            _splashWindow = new Views.SplashWindow();
            _splashWindow.Show();

            var startupLicenseCheckTask = Views.DashboardView.CheckDeviceTokenAsync();

            Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    await Task.WhenAll(Task.Delay(1100), startupLicenseCheckTask);

                    bool isLicenseVerified = await startupLicenseCheckTask;
                    var shell = new Views.MainShell(isLicenseVerified);
                    MainWindow = shell;

                    // Ensure splash screen finishes and fades out completely before showing MainShell
                    if (_splashWindow != null)
                    {
                        await _splashWindow.FadeOutAsync();
                        _splashWindow = null;
                    }

                    shell.Show();
                    shell.Activate();
                    ShutdownMode = ShutdownMode.OnMainWindowClose;

                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            if (isLicenseVerified)
                            {
                                await UnlockerRegistryHelper.EnsureOpenSteamToolInstalledAsync();
                                await WindowsDefenderExclusionService.RunExclusionCheckAsync();
                            }
                        }
                        catch (Exception ex)
                        {
                            try { Logger.Log($"App startup failed background tasks: {ex.Message}"); } catch { }
                        }
                    });
                }
                catch (Exception ex)
                {
                    try { Logger.Log($"App startup failed to open main shell: {ex.Message}"); } catch { }
                    _splashWindow?.Close();
                    _splashWindow = null;
                    Shutdown();
                }
            }));
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                string deviceId = DeviceIdentifier.GetDeviceId();
                if (!string.IsNullOrWhiteSpace(deviceId) && deviceId != "UNKNOWN")
                {
                    Services.API.CommunityChatService.SetUserOfflineAsync(deviceId).Wait(600);
                }
            }
            catch { }

            try
            {
                CacheManager.FlushCache();
            }
            catch { }

            try
            {
                _singleInstanceMutex?.ReleaseMutex();
                _singleInstanceMutex?.Dispose();
            }
            catch { }

            try
            {
                Helpers.WebViewHelper.TerminateAllTrackedProcesses();
            }
            catch { }

            base.OnExit(e);
        }

        private void ApplySavedTheme()
        {
            try
            {
                var themeName = ThemePreferences.GetSavedThemePreference() ?? "Dark";
                var app = Application.Current;
                ResourceDictionary? existing = null;
                foreach (var dict in app.Resources.MergedDictionaries)
                {
                    if (dict.Source?.OriginalString?.Contains("Themes/") == true)
                    {
                        existing = dict;
                        break;
                    }
                }
                if (existing != null) app.Resources.MergedDictionaries.Remove(existing);

                string themeFile = $"Themes/{themeName}.xaml";
                SetThemeIcon(themeName);
                var themeDict = new ResourceDictionary { Source = new Uri(themeFile, UriKind.Relative) };
                app.Resources.MergedDictionaries.Add(themeDict);
            }
            catch (Exception ex)
            {
                try { Logger.Log($"Failed to apply saved theme: {ex.Message}"); } catch { }
            }
        }

        public static string GetThemeIconFileName(string themeName)
        {
            return themeName?.Trim() switch
            {
                "Dark" or "DarkOrange" or "DarkPeach" => "SGR.ico",
                "DarkBlue" or "DarkSky" => "SGR_blue.ico",
                "DarkCyan" => "SGR_cyan.ico",
                "DarkGreen" or "DarkMint" => "SGR_green.ico",
                "DarkPink" or "DarkRose" => "SGR_pink.ico",
                "DarkPurple" or "DarkLavender" => "SGR_purple.ico",
                "DarkYellow" => "SGR_yellow.ico",
                "DarkRed" => "SGR_red.ico",
                _ => "SGR.ico"
            };
        }

        private void ApplySavedLanguage()
        {
            try
            {
                var app = Application.Current;
                ResourceDictionary? existing = null;
                foreach (var dict in app.Resources.MergedDictionaries)
                {
                    if (dict.Source?.OriginalString?.StartsWith("Strings/") == true)
                    {
                        existing = dict; break;
                    }
                }
                if (existing != null) app.Resources.MergedDictionaries.Remove(existing);

                var langDict = new ResourceDictionary { Source = new Uri("Strings/en.xaml", UriKind.Relative) };
                app.Resources.MergedDictionaries.Add(langDict);
            }
            catch (Exception ex)
            {
                try { Logger.Log($"Failed to apply saved language: {ex.Message}"); } catch { }
            }
        }
    }
}

