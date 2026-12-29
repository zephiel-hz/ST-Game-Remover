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
        public static readonly System.Windows.Media.FontFamily AppFontFamily =
            new System.Windows.Media.FontFamily("pack://application:,,,/Config/Fonts/#Plus Jakarta Sans, Segoe UI Variable Text, Segoe UI");

        static App()
        {
            // Propagate ClearType & Ideal formatting globally, and apply AppFontFamily on every Window before render
            // so all child Controls and TextBlocks inherit Plus Jakarta Sans (WPF Default metadata does not inherit across Control).
            System.Windows.Media.TextOptions.TextFormattingModeProperty.OverrideMetadata(
                typeof(Window),
                new FrameworkPropertyMetadata(System.Windows.Media.TextFormattingMode.Ideal));
            System.Windows.Media.TextOptions.TextRenderingModeProperty.OverrideMetadata(
                typeof(Window),
                new FrameworkPropertyMetadata(System.Windows.Media.TextRenderingMode.ClearType));

            EventManager.RegisterClassHandler(
                typeof(Window),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) =>
                {
                    if (sender is Window window && window.ReadLocalValue(System.Windows.Controls.Control.FontFamilyProperty) == DependencyProperty.UnsetValue)
                    {
                        window.FontFamily = AppFontFamily;
                    }
                }));
        }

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

        internal static void ReleaseSingleInstanceMutexForUpdate()
        {
            try
            {
                if (Current is not App app)
                {
                    return;
                }

                void Release()
                {
                    try { app._singleInstanceMutex?.ReleaseMutex(); } catch { }
                    try { app._singleInstanceMutex?.Dispose(); } catch { }
                    app._singleInstanceMutex = null;
                }

                if (app.Dispatcher.CheckAccess())
                {
                    Release();
                }
                else
                {
                    app.Dispatcher.Invoke(Release);
                }
            }
            catch { }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += (_, args) =>
            {
                try { Logger.Log($"[App] DispatcherUnhandledException: {args.Exception}"); } catch { }
            };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                try { Logger.Log($"[App] AppDomain UnhandledException (terminating={args.IsTerminating}): {args.ExceptionObject}"); } catch { }
            };
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                try { Logger.Log($"[App] UnobservedTaskException: {args.Exception}"); } catch { }
            };

            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _singleInstanceMutex = new Mutex(true, "Local\\HZLuaManagerSingleInstance", out bool createdNew);
            if (!createdNew && Array.Exists(e.Args, arg => string.Equals(arg, "--updated", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    createdNew = _singleInstanceMutex.WaitOne(TimeSpan.FromSeconds(5));
                }
                catch (AbandonedMutexException)
                {
                    createdNew = true;
                }
            }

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

            Services.Diagnostics.RenderStabilityHelper.InitializeProcessRenderMode();
            Services.Diagnostics.UiFreezeWatchdog.Start(Dispatcher);

            Services.Diagnostics.UiFreezeWatchdog.CurrentViewName = "Startup:Splash";
            _splashWindow = new Views.SplashWindow();
            _splashWindow.Show();

            var startupLicenseCheckTask = Views.DashboardView.CheckDeviceTokenAsync();

            Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    await Task.WhenAll(Task.Delay(1100), startupLicenseCheckTask);

                    bool isLicenseVerified = await startupLicenseCheckTask;
                    bool launchInBigPicture = isLicenseVerified && BigPicturePreferences.IsLastModeBigPicture();
                    Services.Diagnostics.UiFreezeWatchdog.CurrentViewName = "Startup:CreatingMainShell";
                    var shell = new Views.MainShell(isLicenseVerified);

                    // Ensure splash screen finishes and fades out completely before showing the active window
                    if (_splashWindow != null)
                    {
                        await _splashWindow.FadeOutAsync();
                        _splashWindow = null;
                    }

                    if (launchInBigPicture)
                    {
                        Services.Diagnostics.UiFreezeWatchdog.CurrentViewName = "Startup:BigPicture";
                        shell.StartDirectlyInBigPicture();
                    }
                    else
                    {
                        Services.Diagnostics.UiFreezeWatchdog.CurrentViewName = "Startup:ShowingMainShell";
                        MainWindow = shell;
                        shell.Show();
                        shell.Activate();
                        ShutdownMode = ShutdownMode.OnMainWindowClose;
                    }

                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            if (isLicenseVerified)
                            {
                                await UnlockerRegistryHelper.EnsureOpenSteamToolInstalledAsync();
                                await Task.Delay(3500);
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

            try
            {
                Services.Diagnostics.UiFreezeWatchdog.Stop();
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

