using System;
using System.Windows;
using SteamPluginManager.Views;

namespace SteamPluginManager
{
    public static class WindowNavigator
    {
        // When navigation requires token verification, this property holds the target view identifier.
        public static string? NextViewAfterVerify { get; set; }

        public static string CurrentHZManifestDetailSource { get; private set; } = "HZManifest";

        public static void NavigateToOnlineFix()
        {
            if (_mainShellInstance != null)
            {
                _mainShellInstance.NavigateToOnlineFix();
            }
        }

        public static void NavigateToMods()
        {
            _mainShellInstance?.NavigateToMods();
        }

        public static void NavigateToOnlineFixWithSort(string sortOrder)
        {
            if (_mainShellInstance != null)
            {
                _mainShellInstance.NavigateToOnlineFixWithSort(sortOrder);
            }
        }

        public static void RefreshOnlineFixView()
        {
            _mainShellInstance?.RefreshOnlineFixView();
        }
        private static MainWindow? _mainWindowInstance;
        private static MainShell? _mainShellInstance;
        private static BigPictureWindow? _activeBigPicture;

        public static void RegisterBigPicture(BigPictureWindow? window)
        {
            _activeBigPicture = window;
        }

        public static BigPictureWindow? GetBigPicture() => _activeBigPicture;

        // New single-window navigation methods
        public static void RegisterMainShell(MainShell shell)
        {
            _mainShellInstance = shell;
        }

        public static MainShell? GetMainShell()
        {
            return _mainShellInstance;
        }

        public static OperationProgressModalView? GetProgressModal()
        {
            return _activeBigPicture?.ProgressModal ?? _mainShellInstance?.GlobalProgressModal;
        }

        public static RequestGameModalView? GetRequestModal()
        {
            return _mainShellInstance?.GlobalRequestModal;
        }

        public static void ShowRequestGameModal(Func<int, bool>? isGameAvailableInApp = null, Action? onGameAddedOrRequested = null)
        {
            _mainShellInstance?.GlobalRequestModal?.ShowModal(isGameAvailableInApp, onGameAddedOrRequested);
        }

        public static CustomizeProfileModalView? GetProfileModal()
        {
            return _mainShellInstance?.GlobalProfileModal;
        }

        public static void ShowCustomizeProfileModal(Models.UserProfile? profile = null, Action? onSaved = null)
        {
            _mainShellInstance?.GlobalProfileModal?.ShowModal(profile, onSaved);
        }

        public static void NavigateToDashboard()
        {
            _mainShellInstance?.NavigateToDashboard();
        }

        public static void NavigateToGameLibrary()
        {
            _mainShellInstance?.NavigateToGameLibrary();

            // Update MainWindow title
            if (_mainWindowInstance != null)
            {
                _mainWindowInstance.UpdateWindowTitle("Game Library");
            }
        }

        public static void NavigateToGameLibraryDetail(GameEntry game)
        {
            _mainShellInstance?.NavigateToGameLibraryDetail(game);
        }

        public static void NavigateToSettings()
        {
            _mainShellInstance?.NavigateToSettings();
        }

        public static void NavigateToTools()
        {
            _mainShellInstance?.NavigateToTools();
        }

        public static void NavigateToDev()
        {
            _mainShellInstance?.NavigateToDev();
        }

        public static void NavigateToSaweria()
        {
            _mainShellInstance?.NavigateToSaweria();
        }

        public static void NavigateToRecompSection(string section)
        {
            _mainShellInstance?.NavigateToRecompSection(section);
        }

        public static void ToggleCommunityChat()
        {
            _mainShellInstance?.ToggleCommunityChat();
        }

        public static void OpenCommunityChat()
        {
            _mainShellInstance?.OpenCommunityChat();
        }

        public static void NavigateToGenerateToken()
        {
            if (_mainShellInstance != null)
            {
                _mainShellInstance?.NavigateToGenerateToken();
            }
        }

        public static void NavigateToHZManifest()
        {
            NavigateToHZManifest(forceRefresh: false);
        }

        public static void NavigateToHZManifest(bool forceRefresh)
        {
            if (_mainShellInstance != null)
            {
                _mainShellInstance.NavigateToHZManifest(forceRefresh);
            }
        }

        public static void NavigateToHZManifestWithSort(string sortOrder, bool forceRefresh = false)
        {
            if (_mainShellInstance != null)
            {
                _mainShellInstance.NavigateToHZManifestWithSort(sortOrder, forceRefresh);
            }
        }

        public static void NavigateToHZManifestFromDetail()
        {
            NavigateToHZManifest(forceRefresh: false);
        }

        public static void NavigateToVerifyToken()
        {
            if (_mainShellInstance != null)
            {
                _mainShellInstance.TransitionToView(new VerifyTokenView());
            }
        }

        public static void NavigateToVerifyToken(string token)
        {
            if (_mainShellInstance != null)
            {
                var view = new VerifyTokenView();
                try { view.SetToken(token); } catch { }
                _mainShellInstance.TransitionToView(view);
            }
        }

        public static void NavigateToHZManifestDetail(ManifestFile file, string source = "HZManifest")
        {
            CurrentHZManifestDetailSource = source;
            if (_activeBigPicture != null)
            {
                _activeBigPicture.ShowManifestDetail(file);
                return;
            }
            _mainShellInstance?.NavigateToHZManifestDetail(file, source);
        }

        public static void NavigateBackFromHZManifestDetail()
        {
            if (_activeBigPicture != null && _activeBigPicture.CloseEmbeddedDetail())
                return;

            if (_mainShellInstance != null)
            {
                _mainShellInstance.NavigateBackFromHZManifestDetail();
                return;
            }

            if (string.Equals(CurrentHZManifestDetailSource, "Dashboard", StringComparison.OrdinalIgnoreCase))
            {
                NavigateToDashboard();
                return;
            }

            NavigateToHZManifest(forceRefresh: false);
        }

        public static void NavigateToGameBypass()
        {
            if (_mainShellInstance != null)
            {
                _mainShellInstance.NavigateToGameBypass();
            }
        }

        public static void NavigateToGameBypassWithSort(string sortOrder)
        {
            if (_mainShellInstance != null)
            {
                _mainShellInstance.NavigateToGameBypassWithSort(sortOrder);
            }
        }

        public static void RestartSteam()
        {
            _mainShellInstance?.RestartSteam();
        }

        public static void CheckForUpdates()
        {
            _mainShellInstance?.CheckForUpdates();
        }

        public static void NavigateToAbout()
        {
            _mainShellInstance?.ShowAboutDialog();
        }

        public static void NavigateToGameBypassDetail(BypassFile file)
        {
            if (_activeBigPicture != null)
            {
                _activeBigPicture.ShowBypassDetail(file);
                return;
            }
            _mainShellInstance?.NavigateToGameBypassDetail(file);
        }

        public static void NavigateBackFromGameBypassDetail()
        {
            if (_activeBigPicture != null && _activeBigPicture.CloseEmbeddedDetail())
                return;

            if (_mainShellInstance != null)
            {
                _mainShellInstance.NavigateBackFromGameBypassDetail();
                return;
            }

            NavigateToGameBypass();
        }

        public static void NavigateToOnlineFixDetail(OnlineFixFile file)
        {
            if (_activeBigPicture != null)
            {
                _activeBigPicture.ShowOnlineFixDetail(file);
                return;
            }
            _mainShellInstance?.NavigateToOnlineFixDetail(file);
        }

        public static void NavigateBackFromOnlineFixDetail()
        {
            if (_activeBigPicture != null && _activeBigPicture.CloseEmbeddedDetail())
                return;

            if (_mainShellInstance != null)
            {
                _mainShellInstance.NavigateBackFromOnlineFixDetail();
                return;
            }

            NavigateToOnlineFix();
        }

        /// <summary>
        /// Buka Dashboard via MainShell
        /// </summary>
        public static void OpenDashboard()
        {
            NavigateToDashboard();
        }

        /// <summary>
        /// Buka MainWindow via MainShell atau fallback
        /// </summary>
        public static void OpenMainWindow()
        {
            if (_mainShellInstance != null)
            {
                NavigateToGameLibrary();
                return;
            }

            if (_mainWindowInstance == null || !_mainWindowInstance.IsVisible)
            {
                _mainWindowInstance = new MainWindow();
                _mainWindowInstance.Show();
            }
            else
            {
                _mainWindowInstance.Activate();
                _mainWindowInstance.Focus();
            }
        }

        public static void RegisterMainWindow(MainWindow window)
        {
            _mainWindowInstance = window;
        }

        public static MainWindow? GetMainWindow()
        {
            return _mainWindowInstance
                ?? (_mainShellInstance?.DataContext as MainWindow)
                ?? Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault();
        }

        public static void RefreshGameList()
        {
            var mw = GetMainWindow();
            mw?.RefreshGameList();
        }

        public static void RefreshGameLibraryView()
        {
            if (_mainShellInstance != null)
            {
                _mainShellInstance.RefreshGameLibrary();
            }
        }
    }
}
