using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Input;

namespace SteamPluginManager.UI.Dialogs
{
    public partial class TrainerPickerDialog : Window
    {
        private readonly List<TrainerVersionEntry> _allVersions;
        private string _activeFilter = "All";

        public TrainerVersionEntry? SelectedVersion { get; private set; }

        public TrainerPickerDialog(string gameName, IReadOnlyList<TrainerVersionEntry> versions)
        {
            InitializeComponent();
            _allVersions = versions.ToList();
            GameTitleText.Text = string.IsNullOrWhiteSpace(gameName) ? "Select Trainer" : gameName;

            int flingCount = _allVersions.Count(v => string.Equals(v.SourceName, "FLiNG", StringComparison.OrdinalIgnoreCase));
            int h4xCount = _allVersions.Count(v => string.Equals(v.SourceName, "H4xMod", StringComparison.OrdinalIgnoreCase));

            FilterAllButton.Content = $"All ({_allVersions.Count})";
            FilterFlingButton.Content = $"FLiNG ({flingCount})";
            FilterH4xModButton.Content = $"H4xMod ({h4xCount})";

            FilterFlingButton.Visibility = flingCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            FilterH4xModButton.Visibility = h4xCount > 0 ? Visibility.Visible : Visibility.Collapsed;

            ApplyFilter("All");
        }

        private void ApplyFilter(string filter)
        {
            _activeFilter = filter;
            FilterAllButton.Tag = filter == "All" ? "Active" : null;
            FilterFlingButton.Tag = filter == "FLiNG" ? "Active" : null;
            FilterH4xModButton.Tag = filter == "H4xMod" ? "Active" : null;

            var filtered = filter == "All"
                ? _allVersions
                : _allVersions.Where(v => string.Equals(v.SourceName, filter, StringComparison.OrdinalIgnoreCase)).ToList();

            VersionsList.ItemsSource = filtered;
            VersionsList.SelectedIndex = filtered.Count > 0 ? 0 : -1;
            FooterSummaryText.Text = filtered.Count == 1
                ? "1 version available · Offline use only"
                : $"{filtered.Count} versions available · Offline use only";
        }

        public void HandleGamepadAction(GamepadAction action)
        {
            switch (action)
            {
                case GamepadAction.Up:
                    MoveSelection(-1);
                    break;
                case GamepadAction.Down:
                    MoveSelection(1);
                    break;
                case GamepadAction.PrevTab:
                    CycleFilter(-1);
                    break;
                case GamepadAction.NextTab:
                    CycleFilter(1);
                    break;
                case GamepadAction.Confirm:
                    if (VersionsList.SelectedItem is TrainerVersionEntry entry)
                    {
                        SelectedVersion = entry;
                        DialogResult = true;
                        Close();
                    }
                    break;
                case GamepadAction.Back:
                    DialogResult = false;
                    Close();
                    break;
            }
        }

        private void MoveSelection(int delta)
        {
            int count = VersionsList.Items.Count;
            if (count == 0) return;

            int next = VersionsList.SelectedIndex < 0
                ? 0
                : (VersionsList.SelectedIndex + delta + count) % count;
            VersionsList.SelectedIndex = next;
            VersionsList.ScrollIntoView(VersionsList.SelectedItem);
        }

        private void CycleFilter(int delta)
        {
            var tabs = new List<string> { "All" };
            if (FilterFlingButton.Visibility == Visibility.Visible) tabs.Add("FLiNG");
            if (FilterH4xModButton.Visibility == Visibility.Visible) tabs.Add("H4xMod");
            if (tabs.Count <= 1) return;

            int cur = tabs.IndexOf(_activeFilter);
            int next = (cur + delta + tabs.Count) % tabs.Count;
            ApplyFilter(tabs[next]);
        }

        private void FilterButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender == FilterFlingButton)
                ApplyFilter("FLiNG");
            else if (sender == FilterH4xModButton)
                ApplyFilter("H4xMod");
            else
                ApplyFilter("All");
        }

        private void DownloadVersionButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is TrainerVersionEntry entry)
            {
                SelectedVersion = entry;
                DialogResult = true;
                Close();
            }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    HandleGamepadAction(GamepadAction.Back);
                    e.Handled = true;
                    break;
                case Key.Up:
                    HandleGamepadAction(GamepadAction.Up);
                    e.Handled = true;
                    break;
                case Key.Down:
                    HandleGamepadAction(GamepadAction.Down);
                    e.Handled = true;
                    break;
                case Key.Enter:
                    HandleGamepadAction(GamepadAction.Confirm);
                    e.Handled = true;
                    break;
                case Key.Q:
                    HandleGamepadAction(GamepadAction.PrevTab);
                    e.Handled = true;
                    break;
                case Key.E:
                    HandleGamepadAction(GamepadAction.NextTab);
                    e.Handled = true;
                    break;
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
