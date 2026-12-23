using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SteamPluginManager.Models;
using SteamPluginManager.Services;
using SteamPluginManager.Services.API;
using SteamPluginManager.Services.Diagnostics;
using SteamPluginManager.Services.Profile;
using SteamPluginManager.Services.Security;
using SteamPluginManager.UI.Dialogs;
using SteamPluginManager;

namespace SteamPluginManager.Views.BigPicture
{
    public partial class BigPictureProfileView : UserControl
    {
        private UserProfile? _editingProfile;
        private Action? _onSaved;
        private Action? _onClosed;
        private byte[]? _pendingCroppedBytes;
        private bool _photoRemoved;
        private bool _isLoading;

        public BigPictureProfileView(Action? onSaved = null, Action? onClosed = null)
        {
            InitializeComponent();
            _onSaved = onSaved;
            _onClosed = onClosed;
            Loaded += BigPictureProfileView_Loaded;
        }

        private async void BigPictureProfileView_Loaded(object sender, RoutedEventArgs e)
        {
            if (_editingProfile != null)
                return;

            _isLoading = true;
            try
            {
                _editingProfile = await DashboardView.LoadUserProfileForEditingAsync() ?? new UserProfile();
                DisplayNameTextBox.Text = _editingProfile.DisplayName ?? string.Empty;
                BioTextBox.Text = _editingProfile.Bio ?? string.Empty;

                var deviceId = DeviceIdentifier.GetDeviceId();
                var shortId = !string.IsNullOrEmpty(deviceId) && deviceId.Length >= 8 ? deviceId[..8] : (deviceId ?? "UNKNOWN");
                DeviceIdPreviewText.Text = $"Device ID: {shortId}";

                if (_editingProfile.AvatarImage == null
                    && _editingProfile.Id.HasValue
                    && !string.IsNullOrWhiteSpace(_editingProfile.AvatarUrl))
                {
                    _editingProfile.AvatarImage = await ProfilePictureCacheService.GetAvatarAsync(
                        _editingProfile.Id.Value,
                        _editingProfile.AvatarUrl);
                }

                if (_editingProfile.AvatarImage != null)
                {
                    AvatarPreviewImage.Source = _editingProfile.AvatarImage;
                    AvatarPreviewImage.Visibility = Visibility.Visible;
                    AvatarPreviewInitial.Visibility = Visibility.Collapsed;
                    RemovePhotoButton.Visibility = Visibility.Visible;
                }
                else
                {
                    AvatarPreviewImage.Source = null;
                    AvatarPreviewImage.Visibility = Visibility.Collapsed;
                    AvatarPreviewInitial.Visibility = Visibility.Visible;
                    RemovePhotoButton.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[BigPictureProfileView] Failed to load profile: {ex.Message}");
            }
            finally
            {
                _isLoading = false;
                UpdateLivePreview();
            }
        }

        private void UpdateLivePreview()
        {
            string name = DisplayNameTextBox.Text?.Trim() ?? string.Empty;
            string bio = BioTextBox.Text?.Trim() ?? string.Empty;

            DisplayNamePlaceholder.Visibility = string.IsNullOrEmpty(DisplayNameTextBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            BioPlaceholder.Visibility = string.IsNullOrEmpty(BioTextBox.Text) ? Visibility.Visible : Visibility.Collapsed;

            NameCharCountText.Text = $"{DisplayNameTextBox.Text?.Length ?? 0}/30";
            BioCharCountText.Text = $"{BioTextBox.Text?.Length ?? 0}/180";

            AvatarPreviewName.Text = string.IsNullOrWhiteSpace(name) ? "Player" : name;
            AvatarPreviewInitial.Text = string.IsNullOrWhiteSpace(name) ? "P" : name[..1].ToUpperInvariant();
            AvatarPreviewBio.Text = string.IsNullOrWhiteSpace(bio) ? "No bio provided." : bio;
        }

        private void DisplayNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isLoading)
                HideValidation();
            UpdateLivePreview();
        }

        private void BioTextBox_TextChanged(object sender, TextChangedEventArgs e)
            => UpdateLivePreview();

        private void ChangePhoto_Click(object sender, RoutedEventArgs e)
        {
            var parentWindow = Window.GetWindow(this);
            var dlg = new OpenFileDialog
            {
                Title = "Select Profile Picture",
                Filter = "Image Files (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp"
            };

            if (dlg.ShowDialog(parentWindow) != true || string.IsNullOrWhiteSpace(dlg.FileName))
                return;

            try
            {
                var croppedBytes = ImageCropperDialog.ShowAndCrop(parentWindow, dlg.FileName);
                if (croppedBytes is { Length: > 0 })
                {
                    _pendingCroppedBytes = croppedBytes;
                    _photoRemoved = false;

                    var bmp = ProfilePictureCacheService.LoadBitmapFromBytes(croppedBytes);
                    if (bmp != null)
                    {
                        AvatarPreviewImage.Source = bmp;
                        AvatarPreviewImage.Visibility = Visibility.Visible;
                        AvatarPreviewInitial.Visibility = Visibility.Collapsed;
                        RemovePhotoButton.Visibility = Visibility.Visible;
                    }
                }
            }
            catch (Exception ex)
            {
                ShowValidation($"Could not load cropped image: {ex.Message}");
            }
        }

        private void RemovePhoto_Click(object sender, RoutedEventArgs e)
        {
            _pendingCroppedBytes = null;
            _photoRemoved = true;
            AvatarPreviewImage.Source = null;
            AvatarPreviewImage.Visibility = Visibility.Collapsed;
            AvatarPreviewInitial.Visibility = Visibility.Visible;
            RemovePhotoButton.Visibility = Visibility.Collapsed;
        }

        private async void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            string newName = DisplayNameTextBox.Text?.Trim() ?? string.Empty;
            string newBio = BioTextBox.Text?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(newName))
            {
                ShowValidation("Display Name cannot be empty.");
                DisplayNameTextBox.Focus();
                return;
            }

            HideValidation();
            SaveButton.IsEnabled = false;
            CancelButton.IsEnabled = false;
            SavingProgressPanel.Visibility = Visibility.Visible;
            SavingStatusText.Text = "Saving profile...";

            try
            {
                _editingProfile ??= new UserProfile();
                _editingProfile.DisplayName = newName;
                _editingProfile.Bio = newBio;

                if (_photoRemoved)
                {
                    if (_editingProfile.Id.HasValue)
                        await ProfilePictureCacheService.DeleteAvatarAsync(_editingProfile.Id.Value);
                    _editingProfile.AvatarUrl = null;
                    _editingProfile.AvatarImage = null;
                }

                if (!_editingProfile.Id.HasValue)
                {
                    var (initOk, initErr) = await DashboardView.SaveUserProfileAsync(_editingProfile);
                    if (!initOk)
                    {
                        ShowValidation(string.IsNullOrWhiteSpace(initErr) ? "Failed to initialize profile." : initErr);
                        return;
                    }
                }

                if (_pendingCroppedBytes is { Length: > 0 } && _editingProfile.Id.HasValue)
                {
                    SavingStatusText.Text = "Uploading profile photo...";
                    int uid = _editingProfile.Id.Value;
                    bool uploadOk = await ProfilePictureCacheService.SaveAndUploadAvatarAsync(uid, _pendingCroppedBytes);
                    if (uploadOk)
                    {
                        _editingProfile.AvatarUrl = $"pfp/{uid}.jpg";
                        _editingProfile.AvatarImage = AvatarPreviewImage.Source;
                    }
                }

                SavingStatusText.Text = "Syncing profile...";
                var (success, errorMsg) = await DashboardView.SaveUserProfileAsync(_editingProfile);
                if (!success)
                {
                    ShowValidation(string.IsNullOrWhiteSpace(errorMsg) ? "Failed to save profile." : errorMsg);
                    return;
                }

                _ = CommunityChatRealtimeClient.BroadcastProfileUpdatedAsync(_editingProfile);

                if (WindowNavigator.GetMainShell() is { } shell)
                {
                    shell.SetHeaderProfile(newName, _editingProfile.AvatarImage, clearAvatar: _photoRemoved);
                    shell.GlobalSidebar?.SetProfile(newName, string.Empty, _editingProfile.AvatarImage);
                }

                _onSaved?.Invoke();
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast("Profile updated");
                _onClosed?.Invoke();
            }
            catch (Exception ex)
            {
                ShowValidation($"Error saving profile: {ex.Message}");
            }
            finally
            {
                SaveButton.IsEnabled = true;
                CancelButton.IsEnabled = true;
                SavingProgressPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
            => _onClosed?.Invoke();

        private void ShowValidation(string message)
        {
            ValidationText.Text = message;
            ValidationBanner.Visibility = Visibility.Visible;
        }

        private void HideValidation()
            => ValidationBanner.Visibility = Visibility.Collapsed;
    }
}
