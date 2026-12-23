using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace SteamPluginManager.Views
{
    public partial class SaweriaView : UserControl
    {
        private const string SaweriaUrl = "https://saweria.co/zortyyy";
        private string? _lockedDisplayName;
        private int? _lockedUserId;
        private string? _lockedDonorName;
        private bool _isDisposed;

        public SaweriaView(string? initialDisplayName = null, int? initialUserId = null)
        {
            InitializeComponent();
            UpdateDonorProfile(initialDisplayName, initialUserId);

            Loaded += SaweriaView_Loaded;
            Unloaded += SaweriaView_Unloaded;
        }

        public void UpdateDonorProfile(string? displayName, int? userId = null)
        {
            if (userId.HasValue && userId.Value > 0)
                _lockedUserId = userId;
            if (!string.IsNullOrWhiteSpace(displayName))
                _lockedDisplayName = displayName.Trim();

            string? formatted = FormatDonorName(_lockedDisplayName, _lockedUserId);
            if (string.IsNullOrWhiteSpace(formatted))
                return;

            void Apply()
            {
                SetSyncedDonorState(formatted);
                _ = ApplyDonorNameLockAsync();
            }

            if (Dispatcher.CheckAccess())
                Apply();
            else
                Dispatcher.BeginInvoke(new Action(Apply));
        }

        internal static string? FormatDonorName(string? displayName, int? userId)
        {
            if (string.IsNullOrWhiteSpace(displayName))
                return null;

            string cleanName = displayName.Trim();
            return userId.HasValue && userId.Value > 0
                ? $"{cleanName} - {userId.Value}"
                : cleanName;
        }

        private void SetSyncedDonorState(string formattedDonorName)
        {
            _lockedDonorName = formattedDonorName;
            if (SyncedDonorText != null)
                SyncedDonorText.Text = $"Dari: {_lockedDonorName} (Synced)";
            if (SyncedDonorBadge != null)
                SyncedDonorBadge.Visibility = Visibility.Visible;
        }

        private async void SaweriaView_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= SaweriaView_Loaded;

            if (string.IsNullOrWhiteSpace(_lockedDisplayName) || !_lockedUserId.HasValue)
            {
                var shell = Window.GetWindow(this) as MainShell ?? Application.Current?.MainWindow as MainShell;
                UpdateDonorProfile(
                    !string.IsNullOrWhiteSpace(_lockedDisplayName) ? _lockedDisplayName : shell?.CurrentDisplayName,
                    _lockedUserId ?? shell?.CurrentUserId);
            }

            // Refresh latest display name & UID from profile storage without blocking WebView2 startup
            _ = RefreshAuthoritativeDonorNameAsync();

            try
            {
                string userDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SteamPluginManager",
                    "WebView2");
                Directory.CreateDirectory(userDataFolder);

                CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(
                    browserExecutableFolder: null,
                    userDataFolder: userDataFolder);
                await SaweriaBrowser.EnsureCoreWebView2Async(environment);
                if (_isDisposed)
                    return;

                SteamPluginManager.Helpers.WebViewHelper.TrackBrowserProcess(SaweriaBrowser);
                SaweriaBrowser.NavigationStarting += SaweriaBrowser_NavigationStarting;
                SaweriaBrowser.NavigationCompleted += SaweriaBrowser_NavigationCompleted;
                SaweriaBrowser.CoreWebView2.HistoryChanged += CoreWebView2_HistoryChanged;
                SaweriaBrowser.Source = new Uri(SaweriaUrl);
            }
            catch (Exception ex)
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
                ModernMessageBox.Show(
                    $"WebView2 Runtime is required to display Saweria inside the app.\n\n{ex.Message}",
                    "Saweria",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private async Task RefreshAuthoritativeDonorNameAsync()
        {
            try
            {
                var profile = await DashboardView.LoadUserProfileForEditingAsync();
                if (!_isDisposed && profile != null &&
                    (!string.IsNullOrWhiteSpace(profile.DisplayName) || (profile.Id.HasValue && profile.Id.Value > 0)))
                {
                    UpdateDonorProfile(profile.DisplayName, profile.Id);
                }
            }
            catch { }
        }

        private void SaweriaView_Unloaded(object sender, RoutedEventArgs e)
        {
            _isDisposed = true;
            try
            {
                if (SaweriaBrowser != null)
                {
                    SaweriaBrowser.NavigationStarting -= SaweriaBrowser_NavigationStarting;
                    SaweriaBrowser.NavigationCompleted -= SaweriaBrowser_NavigationCompleted;
                    if (SaweriaBrowser.CoreWebView2 != null)
                    {
                        SaweriaBrowser.CoreWebView2.HistoryChanged -= CoreWebView2_HistoryChanged;
                    }
                }
            }
            catch { }

            SteamPluginManager.Helpers.WebViewHelper.TerminateBrowserProcess(SaweriaBrowser);
        }

        private void SaweriaBrowser_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            LoadingOverlay.Visibility = Visibility.Visible;
        }

        private async void SaweriaBrowser_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
            UpdateNavigationButtons();
            if (e.IsSuccess)
                await ApplyDonorNameLockAsync();
        }

        private void CoreWebView2_HistoryChanged(object? sender, object e)
        {
            Dispatcher.BeginInvoke(async () =>
            {
                UpdateNavigationButtons();
                await ApplyDonorNameLockAsync();
            });
        }

        private async Task ApplyDonorNameLockAsync()
        {
            if (_isDisposed || string.IsNullOrWhiteSpace(_lockedDonorName) || SaweriaBrowser?.CoreWebView2 == null)
                return;

            if (!Uri.TryCreate(SaweriaBrowser.CoreWebView2.Source, UriKind.Absolute, out var currentUri) ||
                !IsSaweriaHost(currentUri))
                return;

            try
            {
                string script = BuildDonorNameSyncScript(_lockedDonorName);
                await SaweriaBrowser.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch { }
        }

        internal static bool IsSaweriaHost(Uri? uri)
        {
            if (uri == null || !uri.IsAbsoluteUri)
                return false;

            string host = uri.Host;
            return host.Equals("saweria.co", StringComparison.OrdinalIgnoreCase) ||
                   host.EndsWith(".saweria.co", StringComparison.OrdinalIgnoreCase);
        }

        internal static string BuildDonorNameSyncScript(string donorName)
        {
            string nameJson = JsonSerializer.Serialize(donorName.Trim());
            return $@"(function(targetName) {{
  if (!targetName || typeof targetName !== 'string') return;
  const trimmed = targetName.trim();
  if (!trimmed) return;

  const win = window;
  if (!win.__hzDonorSyncState) {{
    win.__hzDonorSyncState = {{
      targetName: trimmed,
      observer: null,
      intervalId: 0
    }};
  }} else {{
    win.__hzDonorSyncState.targetName = trimmed;
  }}

  const state = win.__hzDonorSyncState;
  const nativeValueSetter = Object.getOwnPropertyDescriptor(win.HTMLInputElement.prototype, 'value')?.set;

  function isTextCandidate(el) {{
    if (!el || el.tagName !== 'INPUT') return false;
    const t = (el.type || 'text').toLowerCase();
    return t === 'text' || t === 'search' || t === '';
  }}

  function findDariInput() {{
    const direct = document.querySelectorAll('input[name=""from"" i], input[name=""donator_name"" i], input#from');
    for (const el of direct) {{
      if (isTextCandidate(el)) return el;
    }}

    const labels = document.querySelectorAll('label');
    for (const label of labels) {{
      const text = (label.textContent || '').replace(/[*:\s]+/g, ' ').trim().toLowerCase();
      if (text === 'dari' || text === 'from' || text === '差出人') {{
        if (label.htmlFor) {{
          const forEl = document.getElementById(label.htmlFor);
          if (isTextCandidate(forEl)) return forEl;
        }}
        const scope = label.closest('.chakra-form-control, fieldset, form, div');
        if (scope) {{
          const inputs = scope.querySelectorAll('input');
          for (const inp of inputs) {{
            if (isTextCandidate(inp)) return inp;
          }}
        }}
      }}
    }}

    const byPlaceholder = document.querySelectorAll('input[placeholder*=""budi"" i]');
    for (const el of byPlaceholder) {{
      if (isTextCandidate(el)) return el;
    }}
    return null;
  }}

  function setReactInputValue(input, value) {{
    if (!input || input.value === value) return;
    if (nativeValueSetter) {{
      nativeValueSetter.call(input, value);
    }} else {{
      input.value = value;
    }}
    if (input._valueTracker) {{
      try {{ input._valueTracker.setValue(''); }} catch (_) {{}}
    }}
    input.dispatchEvent(new Event('input', {{ bubbles: true }}));
    input.dispatchEvent(new Event('change', {{ bubbles: true }}));
  }}

  function lockAndSyncInput(input) {{
    if (!input) return;
    const expected = state.targetName;

    if (!input.readOnly) input.readOnly = true;
    if (input.getAttribute('readonly') !== 'readonly') input.setAttribute('readonly', 'readonly');
    if (input.getAttribute('aria-readonly') !== 'true') input.setAttribute('aria-readonly', 'true');
    if (input.tabIndex !== -1) input.tabIndex = -1;
    input.autocomplete = 'off';
    input.style.pointerEvents = 'none';
    input.style.userSelect = 'none';
    input.style.opacity = '0.88';
    input.title = 'Tersinkronisasi otomatis dengan nama user HZ';

    setReactInputValue(input, expected);

    if (input.dataset.hzDariLocked !== '1') {{
      input.dataset.hzDariLocked = '1';
      const blockEdit = function(e) {{
        if (e) {{
          e.preventDefault();
          if (typeof e.stopImmediatePropagation === 'function') e.stopImmediatePropagation();
        }}
        setReactInputValue(input, state.targetName);
      }};
      for (const evt of ['beforeinput', 'keydown', 'keypress', 'paste', 'drop', 'cut']) {{
        input.addEventListener(evt, blockEdit, true);
      }}
      input.addEventListener('input', function() {{
        if (input.value !== state.targetName) {{
          setReactInputValue(input, state.targetName);
        }}
      }}, true);
      input.addEventListener('focus', function() {{
        input.blur();
      }}, true);
    }}
  }}

  function syncNow() {{
    const input = findDariInput();
    if (input) {{
      lockAndSyncInput(input);
    }}
  }}

  state.syncNow = syncNow;
  syncNow();

  if (!state.observer && document.documentElement) {{
    state.observer = new MutationObserver(function() {{
      syncNow();
    }});
    state.observer.observe(document.documentElement, {{ childList: true, subtree: true }});
  }}

  if (!state.intervalId) {{
    state.intervalId = win.setInterval(function() {{
      const input = findDariInput();
      if (input && (input.value !== state.targetName || !input.readOnly || input.dataset.hzDariLocked !== '1')) {{
        lockAndSyncInput(input);
      }}
    }}, 500);
  }}
}})({nameJson});";
        }

        private void UpdateNavigationButtons()
        {
            if (SaweriaBrowser.CoreWebView2 is null)
                return;

            BackButton.IsEnabled = SaweriaBrowser.CoreWebView2.CanGoBack;
            ForwardButton.IsEnabled = SaweriaBrowser.CoreWebView2.CanGoForward;
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (SaweriaBrowser.CoreWebView2?.CanGoBack == true)
                SaweriaBrowser.CoreWebView2.GoBack();
        }

        private void ForwardButton_Click(object sender, RoutedEventArgs e)
        {
            if (SaweriaBrowser.CoreWebView2?.CanGoForward == true)
                SaweriaBrowser.CoreWebView2.GoForward();
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            SaweriaBrowser.CoreWebView2?.Reload();
        }
    }
}
