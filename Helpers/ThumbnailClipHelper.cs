using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamPluginManager.Helpers
{
    public static class ThumbnailClipHelper
    {
        public static void ApplyTopRoundedClip(Border border, double width, double height, double cornerRadius)
        {
            if (width <= 0 || height <= 0)
                return;

            var radius = Math.Min(cornerRadius, Math.Min(width / 2, height));
            var geometry = new StreamGeometry();

            using (var context = geometry.Open())
            {
                context.BeginFigure(new Point(0, radius), true, true);
                context.ArcTo(new Point(radius, 0), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
                context.LineTo(new Point(width - radius, 0), true, false);
                context.ArcTo(new Point(width, radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
                context.LineTo(new Point(width, height), true, false);
                context.LineTo(new Point(0, height), true, false);
            }

            geometry.Freeze();
            border.Clip = geometry;
        }

        public static readonly DependencyProperty RoundedClipRadiusProperty =
            DependencyProperty.RegisterAttached(
                "RoundedClipRadius",
                typeof(double),
                typeof(ThumbnailClipHelper),
                new PropertyMetadata(0d, OnRoundedClipRadiusChanged));

        public static double GetRoundedClipRadius(DependencyObject obj) =>
            (double)obj.GetValue(RoundedClipRadiusProperty);

        public static void SetRoundedClipRadius(DependencyObject obj, double value) =>
            obj.SetValue(RoundedClipRadiusProperty, value);

        private static void OnRoundedClipRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement element)
                return;

            element.SizeChanged -= Element_SizeChanged;
            if ((double)e.NewValue > 0)
            {
                element.SizeChanged += Element_SizeChanged;
                ApplyRoundedClip(element, (double)e.NewValue);
            }
            else
            {
                element.Clip = null;
            }
        }

        private static void Element_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is FrameworkElement element)
                ApplyRoundedClip(element, GetRoundedClipRadius(element));
        }

        private static void ApplyRoundedClip(FrameworkElement element, double radius)
        {
            if (radius <= 0 || element.ActualWidth <= 0 || element.ActualHeight <= 0)
                return;

            var geometry = new RectangleGeometry(new Rect(0, 0, element.ActualWidth, element.ActualHeight), radius, radius);
            geometry.Freeze();
            element.Clip = geometry;
        }
    }
}
