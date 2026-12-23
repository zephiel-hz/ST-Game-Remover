using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SteamPluginManager.Models;

namespace SteamPluginManager.Views.Recomp
{
    public static class RecompCardBehavior
    {
        private static readonly Uri SharedResourcesUri = new("pack://application:,,,/SGR;component/Views/Recomp/RecompSharedResources.xaml", UriKind.Absolute);

        internal static void EnsureSharedResourcesLoaded()
        {
            var merged = Application.Current?.Resources?.MergedDictionaries;
            if (merged == null)
                return;

            foreach (var dict in merged)
            {
                if (dict.Source != null &&
                    dict.Source.OriginalString.EndsWith("RecompSharedResources.xaml", StringComparison.OrdinalIgnoreCase))
                    return;
            }

            merged.Add(new ResourceDictionary { Source = SharedResourcesUri });
        }

        public static readonly DependencyProperty RoundedClipProperty =
            DependencyProperty.RegisterAttached(
                "RoundedClip",
                typeof(bool),
                typeof(RecompCardBehavior),
                new PropertyMetadata(false, OnRoundedClipChanged));

        public static bool GetRoundedClip(DependencyObject obj) => (bool)obj.GetValue(RoundedClipProperty);
        public static void SetRoundedClip(DependencyObject obj, bool value) => obj.SetValue(RoundedClipProperty, value);

        public static readonly DependencyProperty EnableCardProperty =
            DependencyProperty.RegisterAttached(
                "EnableCard",
                typeof(bool),
                typeof(RecompCardBehavior),
                new PropertyMetadata(false, OnEnableCardChanged));

        public static bool GetEnableCard(DependencyObject obj) => (bool)obj.GetValue(EnableCardProperty);
        public static void SetEnableCard(DependencyObject obj, bool value) => obj.SetValue(EnableCardProperty, value);

        public static readonly DependencyProperty MenuActionProperty =
            DependencyProperty.RegisterAttached(
                "MenuAction",
                typeof(string),
                typeof(RecompCardBehavior),
                new PropertyMetadata(null, OnMenuActionChanged));

        public static string? GetMenuAction(DependencyObject obj) => (string?)obj.GetValue(MenuActionProperty);
        public static void SetMenuAction(DependencyObject obj, string? value) => obj.SetValue(MenuActionProperty, value);

        internal static void ApplyRoundedClip(FrameworkElement element, double width, double height)
        {
            if (width <= 0 || height <= 0)
                return;

            double radius = 10;
            if (element.Parent is Border parentBorder)
                radius = Math.Max(0, parentBorder.CornerRadius.TopLeft - parentBorder.BorderThickness.Left);

            element.Clip = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
        }

        private static RecompView? FindOwner(object sender)
        {
            DependencyObject? current = sender as DependencyObject;
            while (current != null)
            {
                if (current is RecompView rv)
                    return rv;

                current = current is ContextMenu cm
                    ? cm.PlacementTarget
                    : VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
            }
            return null;
        }

        private static void OnRoundedClipChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement fe)
                return;

            fe.Loaded -= RoundedClip_Loaded;
            fe.SizeChanged -= RoundedClip_SizeChanged;

            if (e.NewValue is true)
            {
                fe.Loaded += RoundedClip_Loaded;
                fe.SizeChanged += RoundedClip_SizeChanged;
            }
        }

        private static void RoundedClip_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe)
                ApplyRoundedClip(fe, fe.ActualWidth, fe.ActualHeight);
        }

        private static void RoundedClip_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is FrameworkElement fe)
                ApplyRoundedClip(fe, e.NewSize.Width, e.NewSize.Height);
        }

        private static void OnEnableCardChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement fe)
                return;

            fe.MouseLeftButtonUp -= Card_MouseLeftButtonUp;
            if (e.NewValue is true)
                fe.MouseLeftButtonUp += Card_MouseLeftButtonUp;
        }

        private static async void Card_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: RecompApp app } && FindOwner(sender) is { } owner)
                await owner.OpenDetailAsync(app);
        }

        private static void OnMenuActionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not MenuItem mi)
                return;

            mi.Click -= MenuItem_Click;
            if (e.NewValue is string action && !string.IsNullOrEmpty(action))
                mi.Click += MenuItem_Click;
        }

        private static async void MenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { DataContext: RecompApp app } mi &&
                GetMenuAction(mi) is { } action &&
                FindOwner(mi) is { } owner)
            {
                if (action == "details")
                    await owner.OpenDetailAsync(app);
                else
                    owner.HandleLibraryMenuAction(action, app);
            }
        }
    }
}
