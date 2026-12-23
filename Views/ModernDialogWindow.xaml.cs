using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SteamPluginManager.Services.Input;

namespace SteamPluginManager.Views
{
    public partial class ModernDialogWindow : Window
    {
        public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;
        private MessageBoxButton _buttons = MessageBoxButton.OK;
        private Button? _focusedDialogButton;

        public ModernDialogWindow()
        {
            InitializeComponent();
        }

        public void Configure(
            string message,
            string caption,
            MessageBoxButton buttons = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            _buttons = buttons;
            Title = caption ?? "Notification";
            TitleTextBlock.Text = caption ?? "Notification";
            MessageTextBlock.Text = message ?? string.Empty;

            ConfigureIcon(icon, caption, message);
            ConfigureButtons(buttons, caption, message, defaultResult);
            ApplyBigPictureConsolePresentation();
        }

        private void ApplyBigPictureConsolePresentation()
        {
            if (WindowNavigator.GetBigPicture() == null)
                return;

            MinWidth = 540;
            MaxWidth = 660;

            var consoleSurface = new SolidColorBrush(Color.FromArgb(0xF5, 0x0D, 0x0F, 0x14));
            consoleSurface.Freeze();
            var consoleBorder = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
            consoleBorder.Freeze();
            var consoleStrip = new SolidColorBrush(Color.FromArgb(0xFF, 0x08, 0x09, 0x0C));
            consoleStrip.Freeze();

            DialogOuterBorder.Background = consoleSurface;
            DialogOuterBorder.BorderBrush = consoleBorder;
            DialogOuterBorder.CornerRadius = new CornerRadius(18);

            DialogHeaderBorder.Background = consoleStrip;
            DialogHeaderBorder.CornerRadius = new CornerRadius(17, 17, 0, 0);
            DialogHeaderBorder.Padding = new Thickness(24, 18, 24, 18);

            DialogFooterBorder.Background = consoleStrip;
            DialogFooterBorder.CornerRadius = new CornerRadius(0, 0, 17, 17);
            DialogFooterBorder.Padding = new Thickness(24, 18, 24, 18);

            TitleTextBlock.FontSize = 19;
            MessageTextBlock.FontSize = 14.5;
            MessageTextBlock.LineHeight = 23;
            DialogCloseButton.Visibility = Visibility.Collapsed;
            BigPicturePromptStrip.Visibility = Visibility.Visible;

            foreach (var btn in new[] { PrimaryButton, CancelButton, NoButton })
            {
                btn.Height = 44;
                btn.MinWidth = 124;
                btn.Padding = new Thickness(22, 0, 22, 0);
                btn.FontSize = 13.5;
            }
        }

        private void ConfigureIcon(MessageBoxImage icon, string? caption, string? message)
        {
            bool isDestructive = IsDestructiveAction(caption, message);

            switch (icon)
            {
                case MessageBoxImage.Error: // or Hand, Stop
                    SetIconVisual("\uE711", "#EF4444", "#20EF4444", "#40EF4444");
                    break;

                case MessageBoxImage.Warning: // or Exclamation
                    SetIconVisual("\uE7BA", "#F59E0B", "#20F59E0B", "#40F59E0B");
                    break;

                case MessageBoxImage.Question:
                    if (isDestructive)
                    {
                        SetIconVisual("\uE74D", "#EF4444", "#20EF4444", "#40EF4444"); // Trash bin
                    }
                    else
                    {
                        SetIconVisual("\uE897", "#818CF8", "#206366F1", "#406366F1"); // Help question
                    }
                    break;

                case MessageBoxImage.Information: // or Asterisk
                    if (caption != null && (caption.Contains("Success", StringComparison.OrdinalIgnoreCase) ||
                                           caption.Contains("Complete", StringComparison.OrdinalIgnoreCase)))
                    {
                        SetIconVisual("\uE73E", "#10B981", "#2010B981", "#4010B981"); // Success checkmark
                    }
                    else
                    {
                        SetIconVisual("\uE946", "#38BDF8", "#200284C7", "#400284C7"); // Information
                    }
                    break;

                default:
                    if (isDestructive)
                    {
                        SetIconVisual("\uE74D", "#EF4444", "#20EF4444", "#40EF4444");
                    }
                    else
                    {
                        SetIconVisual("\uE946", "#38BDF8", "#200284C7", "#400284C7");
                    }
                    break;
            }
        }

        private void SetIconVisual(string glyph, string foregroundHex, string bgHex, string borderHex)
        {
            try
            {
                IconGlyphText.Text = glyph;
                IconGlyphText.Foreground = (Brush)new BrushConverter().ConvertFromString(foregroundHex)!;
                IconBadgeBorder.Background = (Brush)new BrushConverter().ConvertFromString(bgHex)!;
                IconBadgeBorder.BorderBrush = (Brush)new BrushConverter().ConvertFromString(borderHex)!;
            }
            catch { }
        }

        private void ConfigureButtons(MessageBoxButton buttons, string? caption, string? message, MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            bool isDestructive = IsDestructiveAction(caption, message);

            CancelButton.Visibility = Visibility.Collapsed;
            NoButton.Visibility = Visibility.Collapsed;
            PrimaryButton.Visibility = Visibility.Visible;

            switch (buttons)
            {
                case MessageBoxButton.OK:
                    PrimaryButton.Content = "OK";
                    ApplyButtonStyle(PrimaryButton, isDestructive ? "DangerDialogButton" : "PrimaryDialogButton");
                    break;

                case MessageBoxButton.OKCancel:
                    PrimaryButton.Content = "OK";
                    ApplyButtonStyle(PrimaryButton, isDestructive ? "DangerDialogButton" : "PrimaryDialogButton");
                    CancelButton.Content = "Cancel";
                    CancelButton.Visibility = Visibility.Visible;
                    break;

                case MessageBoxButton.YesNo:
                    PrimaryButton.Content = "Yes";
                    ApplyButtonStyle(PrimaryButton, isDestructive ? "DangerDialogButton" : "PrimaryDialogButton");
                    NoButton.Content = "No";
                    NoButton.Visibility = Visibility.Visible;
                    break;

                case MessageBoxButton.YesNoCancel:
                    PrimaryButton.Content = "Yes";
                    ApplyButtonStyle(PrimaryButton, isDestructive ? "DangerDialogButton" : "PrimaryDialogButton");
                    NoButton.Content = "No";
                    NoButton.Visibility = Visibility.Visible;
                    CancelButton.Content = "Cancel";
                    CancelButton.Visibility = Visibility.Visible;
                    break;
            }

            Button initialFocus = PrimaryButton;
            if (defaultResult == MessageBoxResult.Cancel && CancelButton.Visibility == Visibility.Visible)
                initialFocus = CancelButton;
            else if (defaultResult == MessageBoxResult.No && NoButton.Visibility == Visibility.Visible)
                initialFocus = NoButton;

            SetFocusedDialogButton(initialFocus);
        }

        private List<Button> GetVisibleFooterButtons()
        {
            var list = new List<Button>(3);
            if (CancelButton.Visibility == Visibility.Visible) list.Add(CancelButton);
            if (NoButton.Visibility == Visibility.Visible) list.Add(NoButton);
            if (PrimaryButton.Visibility == Visibility.Visible) list.Add(PrimaryButton);
            return list;
        }

        private void SetFocusedDialogButton(Button? target)
        {
            CancelButton.Tag = null;
            NoButton.Tag = null;
            PrimaryButton.Tag = null;
            DialogCloseButton.Tag = null;

            _focusedDialogButton = target;
            if (target != null && target.IsVisible && target.IsEnabled)
            {
                target.Tag = "GamepadFocused";
                target.Focus();
            }
        }

        public void HandleGamepadAction(GamepadAction action)
        {
            var footerButtons = GetVisibleFooterButtons();
            switch (action)
            {
                case GamepadAction.Left:
                case GamepadAction.Right:
                    if (footerButtons.Count == 0) return;
                    if (_focusedDialogButton == DialogCloseButton)
                    {
                        SetFocusedDialogButton(footerButtons[^1]);
                        return;
                    }
                    int idx = _focusedDialogButton != null ? footerButtons.IndexOf(_focusedDialogButton) : footerButtons.Count - 1;
                    if (idx < 0) idx = footerButtons.Count - 1;
                    int next = action == GamepadAction.Left
                        ? Math.Max(0, idx - 1)
                        : Math.Min(footerButtons.Count - 1, idx + 1);
                    SetFocusedDialogButton(footerButtons[next]);
                    break;

                case GamepadAction.Up:
                    SetFocusedDialogButton(DialogCloseButton);
                    break;

                case GamepadAction.Down:
                    if (_focusedDialogButton == DialogCloseButton && footerButtons.Count > 0)
                        SetFocusedDialogButton(footerButtons[^1]);
                    break;

                case GamepadAction.Confirm:
                    if (_focusedDialogButton == CancelButton)
                        CancelButton_Click(this, new RoutedEventArgs());
                    else if (_focusedDialogButton == NoButton)
                        NoButton_Click(this, new RoutedEventArgs());
                    else if (_focusedDialogButton == DialogCloseButton)
                        CloseButton_Click(this, new RoutedEventArgs());
                    else
                        PrimaryButton_Click(this, new RoutedEventArgs());
                    break;

                case GamepadAction.Back:
                case GamepadAction.Menu:
                case GamepadAction.Guide:
                    CloseButton_Click(this, new RoutedEventArgs());
                    break;
            }
        }

        private void ApplyButtonStyle(Button button, string styleKey)
        {
            if (TryFindResource(styleKey) is Style style)
            {
                button.Style = style;
            }
        }

        private static bool IsDestructiveAction(string? caption, string? message)
        {
            string combined = $"{(caption ?? "")} {(message ?? "")}";
            return combined.Contains("delete", StringComparison.OrdinalIgnoreCase) ||
                   combined.Contains("remove", StringComparison.OrdinalIgnoreCase) ||
                   combined.Contains("clear", StringComparison.OrdinalIgnoreCase) ||
                   combined.Contains("uninstall", StringComparison.OrdinalIgnoreCase) ||
                   combined.Contains("reset", StringComparison.OrdinalIgnoreCase);
        }

        private void PrimaryButton_Click(object sender, RoutedEventArgs e)
        {
            Result = (_buttons == MessageBoxButton.OK || _buttons == MessageBoxButton.OKCancel)
                ? MessageBoxResult.OK
                : MessageBoxResult.Yes;
            Close();
        }

        private void NoButton_Click(object sender, RoutedEventArgs e)
        {
            Result = MessageBoxResult.No;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            Result = MessageBoxResult.Cancel;
            Close();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            if (_buttons == MessageBoxButton.YesNo)
                Result = MessageBoxResult.No;
            else if (_buttons == MessageBoxButton.OK)
                Result = MessageBoxResult.OK;
            else
                Result = MessageBoxResult.Cancel;

            Close();
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                HandleGamepadAction(GamepadAction.Confirm);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CloseButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Key.Left)
            {
                HandleGamepadAction(GamepadAction.Left);
                e.Handled = true;
            }
            else if (e.Key == Key.Right)
            {
                HandleGamepadAction(GamepadAction.Right);
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                HandleGamepadAction(GamepadAction.Up);
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                HandleGamepadAction(GamepadAction.Down);
                e.Handled = true;
            }
        }
    }
}
