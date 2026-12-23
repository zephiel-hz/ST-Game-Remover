using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SteamPluginManager.Services.Input;

namespace SteamPluginManager.Helpers
{
    public readonly record struct FocusElementCandidate(FrameworkElement Element, FocusRect Bounds);

    /// <summary>
    /// Discovers focusable WPF controls across visual subtrees, scrolls targets into view,
    /// tracks viewport clipping, and activates standard controls for Android TV / console gamepad navigation.
    /// </summary>
    public static class GamepadFocus
    {
        public static readonly DependencyProperty IsFocusableProperty =
            DependencyProperty.RegisterAttached(
                "IsFocusable",
                typeof(bool?),
                typeof(GamepadFocus),
                new FrameworkPropertyMetadata(null));

        public static bool? GetIsFocusable(DependencyObject obj) =>
            (bool?)obj.GetValue(IsFocusableProperty);

        public static void SetIsFocusable(DependencyObject obj, bool? value) =>
            obj.SetValue(IsFocusableProperty, value);

        public static List<FocusElementCandidate> CollectFocusableElements(
            DependencyObject scopeRoot,
            FrameworkElement coordinateRoot,
            bool clipHiddenInHorizontalScrollers = false,
            ScrollViewer? allowedHorizontalScroller = null)
        {
            var results = new List<FocusElementCandidate>();
            if (scopeRoot == null || coordinateRoot == null)
                return results;

            WalkVisualTree(
                scopeRoot,
                coordinateRoot,
                clipHiddenInHorizontalScrollers,
                allowedHorizontalScroller,
                results);

            return results;
        }

        private static void WalkVisualTree(
            DependencyObject node,
            FrameworkElement coordinateRoot,
            bool clipHiddenInHorizontalScrollers,
            ScrollViewer? allowedHorizontalScroller,
            List<FocusElementCandidate> results)
        {
            if (node is UIElement ui)
            {
                if (ui.Visibility != Visibility.Visible || !ui.IsEnabled || !ui.IsHitTestVisible || ui.Opacity <= 0.01)
                    return;
            }

            if (node is FrameworkElement fe && IsElementGamepadFocusable(fe))
            {
                if (TryGetBoundsRelativeTo(fe, coordinateRoot, out var rect) && !rect.IsEmpty)
                {
                    bool clippedOut = false;
                    if (clipHiddenInHorizontalScrollers)
                    {
                        var horizScroller = FindAncestorHorizontalScrollViewer(fe);
                        if (horizScroller != null && !ReferenceEquals(horizScroller, allowedHorizontalScroller))
                        {
                            if (TryGetBoundsRelativeTo(fe, horizScroller, out var scrollerRect))
                            {
                                if (scrollerRect.Right <= 2.0 || scrollerRect.Left >= horizScroller.ViewportWidth - 2.0)
                                    clippedOut = true;
                            }
                        }
                    }

                    if (!clippedOut)
                        results.Add(new FocusElementCandidate(fe, rect));
                }

                // Do not recurse into internal children of an already-focusable control (e.g., Button template borders).
                return;
            }

            int childCount = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < childCount; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child != null)
                {
                    WalkVisualTree(
                        child,
                        coordinateRoot,
                        clipHiddenInHorizontalScrollers,
                        allowedHorizontalScroller,
                        results);
                }
            }
        }

        public static bool IsElementGamepadFocusable(FrameworkElement element)
        {
            bool? explicitFlag = GetIsFocusable(element);
            if (explicitFlag.HasValue)
                return explicitFlag.Value;

            return element is ButtonBase
                or ComboBox
                or Slider
                or TabItem
                or TextBox;
        }

        public static ScrollViewer? FindAncestorHorizontalScrollViewer(DependencyObject? element)
        {
            var current = element != null ? VisualTreeHelper.GetParent(element) : null;
            while (current != null)
            {
                if (current is ScrollViewer sv && sv.ScrollableWidth > 0.5)
                    return sv;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        public static bool IsDescendantOf(DependencyObject? child, DependencyObject? ancestor)
        {
            if (child == null || ancestor == null)
                return false;

            var current = child;
            while (current != null)
            {
                if (ReferenceEquals(current, ancestor))
                    return true;
                current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        public static bool TryGetBoundsRelativeTo(FrameworkElement target, FrameworkElement coordinateRoot, out FocusRect bounds)
        {
            bounds = default;
            if (target == null || coordinateRoot == null)
                return false;

            if (target.ActualWidth <= 0.5 || target.ActualHeight <= 0.5)
                return false;

            if (!ReferenceEquals(target, coordinateRoot) && !coordinateRoot.IsAncestorOf(target))
                return false;

            try
            {
                var rect = target.TransformToAncestor(coordinateRoot)
                    .TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));

                if (double.IsNaN(rect.Left) || double.IsNaN(rect.Top) ||
                    double.IsNaN(rect.Width) || double.IsNaN(rect.Height) ||
                    rect.Width <= 0.5 || rect.Height <= 0.5)
                {
                    return false;
                }

                bounds = new FocusRect(rect.Left, rect.Top, rect.Width, rect.Height);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void BringElementIntoView(FrameworkElement? target)
        {
            if (target == null || PresentationSource.FromVisual(target) == null)
                return;

            var current = VisualTreeHelper.GetParent(target);
            while (current != null)
            {
                if (current is ScrollViewer sv)
                {
                    if (TryGetBoundsRelativeTo(target, sv, out var rect))
                    {
                        if (sv.ScrollableWidth > 0.5)
                        {
                            double hOffset = sv.HorizontalOffset;
                            if (rect.Left < 24.0)
                            {
                                hOffset = Math.Max(0.0, hOffset + rect.Left - 36.0);
                                sv.ScrollToHorizontalOffset(hOffset);
                            }
                            else if (rect.Right > sv.ViewportWidth - 24.0)
                            {
                                hOffset = Math.Min(sv.ScrollableWidth, hOffset + (rect.Right - sv.ViewportWidth) + 36.0);
                                sv.ScrollToHorizontalOffset(hOffset);
                            }
                        }

                        if (sv.ScrollableHeight > 0.5)
                        {
                            double vOffset = sv.VerticalOffset;
                            if (rect.Top < 24.0)
                            {
                                vOffset = Math.Max(0.0, vOffset + rect.Top - 48.0);
                                sv.ScrollToVerticalOffset(vOffset);
                            }
                            else if (rect.Bottom > sv.ViewportHeight - 24.0)
                            {
                                vOffset = Math.Min(sv.ScrollableHeight, vOffset + (rect.Bottom - sv.ViewportHeight) + 48.0);
                                sv.ScrollToVerticalOffset(vOffset);
                            }
                        }
                    }
                }

                current = VisualTreeHelper.GetParent(current);
            }
        }

        public static bool IsVisibleInViewport(FrameworkElement? target, FrameworkElement? coordinateRoot)
        {
            if (target == null || coordinateRoot == null)
                return false;

            if (!target.IsVisible || !target.IsEnabled || !target.IsHitTestVisible)
                return false;

            if (target.ActualWidth <= 0.5 || target.ActualHeight <= 0.5)
                return false;

            if (PresentationSource.FromVisual(target) == null || !coordinateRoot.IsAncestorOf(target))
                return false;

            var current = VisualTreeHelper.GetParent(target);
            while (current != null)
            {
                if (current is ScrollViewer sv && sv.ViewportWidth > 0 && sv.ViewportHeight > 0)
                {
                    if (!TryGetBoundsRelativeTo(target, sv, out var rect))
                        return false;

                    if (rect.Right <= 1.0 || rect.Left >= sv.ViewportWidth - 1.0 ||
                        rect.Bottom <= 1.0 || rect.Top >= sv.ViewportHeight - 1.0)
                    {
                        return false;
                    }
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return true;
        }

        public static bool IsScrolledAboveViewport(FrameworkElement? target, ScrollViewer? scrollViewer)
        {
            if (target == null || scrollViewer == null)
                return false;

            if (!TryGetBoundsRelativeTo(target, scrollViewer, out var rect))
                return false;

            return rect.Bottom < 8.0;
        }

        public static double ResolveCornerRadius(FrameworkElement? target)
        {
            if (target == null)
                return 8.0;

            if (target is Border b && b.CornerRadius.TopLeft > 0)
                return b.CornerRadius.TopLeft;

            double? found = FindBorderCornerRadius(target, depth: 0, maxDepth: 2);
            return found ?? 8.0;
        }

        private static double? FindBorderCornerRadius(DependencyObject node, int depth, int maxDepth)
        {
            if (depth > maxDepth)
                return null;

            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is Border border && border.CornerRadius.TopLeft > 0)
                    return border.CornerRadius.TopLeft;

                double? nested = FindBorderCornerRadius(child, depth + 1, maxDepth);
                if (nested.HasValue)
                    return nested.Value;
            }
            return null;
        }

        public static void ActivateStandardControl(FrameworkElement? target)
        {
            if (target == null || !target.IsEnabled)
                return;

            switch (target)
            {
                case CheckBox cb:
                    cb.IsChecked = !(cb.IsChecked == true);
                    cb.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, cb));
                    break;

                case RadioButton rb:
                    rb.IsChecked = true;
                    rb.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, rb));
                    break;

                case ButtonBase btn:
                    btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, btn));
                    if (btn.Command?.CanExecute(btn.CommandParameter) == true)
                        btn.Command.Execute(btn.CommandParameter);
                    break;

                case TabItem tab:
                    tab.IsSelected = true;
                    break;

                case ComboBox combo:
                    combo.IsDropDownOpen = !combo.IsDropDownOpen;
                    break;

                case TextBox tb:
                    tb.Focus();
                    break;

                default:
                    if (GetIsFocusable(target) == true)
                    {
                        try
                        {
                            var dev = Mouse.PrimaryDevice;
                            if (dev != null)
                            {
                                var downArgs = new MouseButtonEventArgs(dev, Environment.TickCount, MouseButton.Left)
                                {
                                    RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                                    Source = target
                                };
                                target.RaiseEvent(downArgs);

                                var upArgs = new MouseButtonEventArgs(dev, Environment.TickCount, MouseButton.Left)
                                {
                                    RoutedEvent = UIElement.MouseLeftButtonUpEvent,
                                    Source = target
                                };
                                target.RaiseEvent(upArgs);
                            }
                        }
                        catch { }
                    }
                    break;
            }
        }
    }
}
