using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SteamPluginManager.Helpers
{
    internal static class BigPictureMotion
    {
        public static readonly CubicEase EaseOut = CreateFrozenEase(EasingMode.EaseOut);
        public static readonly CubicEase EaseIn = CreateFrozenEase(EasingMode.EaseIn);
        public static readonly ExponentialEase ExpoOut = CreateFrozenExpoOut();

        private static CubicEase CreateFrozenEase(EasingMode mode)
        {
            var e = new CubicEase { EasingMode = mode };
            e.Freeze();
            return e;
        }

        private static ExponentialEase CreateFrozenExpoOut()
        {
            var e = new ExponentialEase { Exponent = 5.0, EasingMode = EasingMode.EaseOut };
            e.Freeze();
            return e;
        }

        public static (ScaleTransform Scale, TranslateTransform Translate) EnsureTransformGroup(UIElement element)
        {
            if (element.RenderTransform is TransformGroup existing)
            {
                ScaleTransform? foundScale = null;
                TranslateTransform? foundTranslate = null;
                foreach (var child in existing.Children)
                {
                    if (foundScale == null && child is ScaleTransform st) foundScale = st;
                    else if (foundTranslate == null && child is TranslateTransform tt) foundTranslate = tt;
                }
                if (foundScale != null && foundTranslate != null)
                    return (foundScale, foundTranslate);
            }

            var scale = element.RenderTransform as ScaleTransform ?? new ScaleTransform(1.0, 1.0);
            var translate = element.RenderTransform as TranslateTransform ?? new TranslateTransform(0.0, 0.0);
            var group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(translate);

            if (element.RenderTransform == null || element.RenderTransform == Transform.Identity)
                element.RenderTransformOrigin = new Point(0.5, 0.5);

            element.RenderTransform = group;
            return (scale, translate);
        }

        public static void ResetVisibleState(UIElement element)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1.0;

            if (element.RenderTransform is TransformGroup)
            {
                var (scale, translate) = EnsureTransformGroup(element);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                scale.ScaleX = 1.0;
                scale.ScaleY = 1.0;

                translate.BeginAnimation(TranslateTransform.XProperty, null);
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.X = 0.0;
                translate.Y = 0.0;
            }
        }

        private static void RunAfterDelay(UIElement owner, int delayMs, Action action)
        {
            if (delayMs <= 0)
            {
                action();
                return;
            }

            var timer = new DispatcherTimer(DispatcherPriority.Render, owner.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(delayMs)
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                action();
            };
            timer.Start();
        }

        public static void Fade(UIElement element, double from, double to, int ms, int delayMs = 0, Action? onCompleted = null)
        {
            void Start()
            {
                element.Opacity = to;
                var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
                {
                    EasingFunction = to >= from ? EaseOut : EaseIn,
                    FillBehavior = FillBehavior.HoldEnd
                };
                anim.Completed += (_, _) =>
                {
                    element.BeginAnimation(UIElement.OpacityProperty, null);
                    element.Opacity = to;
                    onCompleted?.Invoke();
                };
                element.BeginAnimation(UIElement.OpacityProperty, anim, HandoffBehavior.SnapshotAndReplace);
            }

            RunAfterDelay(element, delayMs, Start);
        }

        public static void AnimateScale(UIElement element, double fromScale, double toScale, int ms, int delayMs = 0)
        {
            void Start()
            {
                var (scale, _) = EnsureTransformGroup(element);
                scale.ScaleX = toScale;
                scale.ScaleY = toScale;
                var dur = TimeSpan.FromMilliseconds(ms);
                var ax = new DoubleAnimation(fromScale, toScale, dur) { EasingFunction = ExpoOut, FillBehavior = FillBehavior.Stop };
                var ay = new DoubleAnimation(fromScale, toScale, dur) { EasingFunction = ExpoOut, FillBehavior = FillBehavior.Stop };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, ax, HandoffBehavior.SnapshotAndReplace);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, ay, HandoffBehavior.SnapshotAndReplace);
            }

            RunAfterDelay(element, delayMs, Start);
        }

        public static void AnimateScaleX(UIElement element, double fromX, double toX, int ms, int delayMs = 0)
        {
            void Start()
            {
                var (scale, _) = EnsureTransformGroup(element);
                scale.ScaleX = toX;
                var ax = new DoubleAnimation(fromX, toX, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ExpoOut, FillBehavior = FillBehavior.Stop };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, ax, HandoffBehavior.SnapshotAndReplace);
            }

            RunAfterDelay(element, delayMs, Start);
        }

        public static void SlideFadeIn(UIElement element, double fromX, double fromY, int ms, int delayMs = 0, double fromOpacity = 0.0, Action? onCompleted = null)
        {
            void Start()
            {
                var (scale, translate) = EnsureTransformGroup(element);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                scale.ScaleX = 1.0;
                scale.ScaleY = 1.0;

                element.BeginAnimation(UIElement.OpacityProperty, null);
                element.Opacity = 1.0;
                translate.X = 0.0;
                translate.Y = 0.0;

                var dur = TimeSpan.FromMilliseconds(ms);
                bool completedHooked = false;

                if (fromOpacity < 0.999)
                {
                    var op = new DoubleAnimation(fromOpacity, 1.0, dur) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop };
                    if (onCompleted != null)
                    {
                        completedHooked = true;
                        op.Completed += (_, _) => onCompleted();
                    }
                    element.BeginAnimation(UIElement.OpacityProperty, op, HandoffBehavior.SnapshotAndReplace);
                }

                if (Math.Abs(fromX) > 0.01)
                {
                    var tx = new DoubleAnimation(fromX, 0.0, dur) { EasingFunction = ExpoOut, FillBehavior = FillBehavior.Stop };
                    if (!completedHooked && onCompleted != null)
                    {
                        completedHooked = true;
                        tx.Completed += (_, _) => onCompleted();
                    }
                    translate.BeginAnimation(TranslateTransform.XProperty, tx, HandoffBehavior.SnapshotAndReplace);
                }
                else
                {
                    translate.BeginAnimation(TranslateTransform.XProperty, null);
                }

                if (Math.Abs(fromY) > 0.01)
                {
                    var ty = new DoubleAnimation(fromY, 0.0, dur) { EasingFunction = ExpoOut, FillBehavior = FillBehavior.Stop };
                    if (!completedHooked && onCompleted != null)
                    {
                        completedHooked = true;
                        ty.Completed += (_, _) => onCompleted();
                    }
                    translate.BeginAnimation(TranslateTransform.YProperty, ty, HandoffBehavior.SnapshotAndReplace);
                }
                else
                {
                    translate.BeginAnimation(TranslateTransform.YProperty, null);
                }

                if (!completedHooked && onCompleted != null)
                    onCompleted();
            }

            RunAfterDelay(element, delayMs, Start);
        }

        public static void SlideFadeOut(UIElement element, double toX, double toY, int ms, Action? onCompleted = null)
        {
            var (_, translate) = EnsureTransformGroup(element);
            var dur = TimeSpan.FromMilliseconds(ms);

            var op = new DoubleAnimation(0.0, dur) { EasingFunction = EaseIn, FillBehavior = FillBehavior.HoldEnd };
            if (onCompleted != null)
                op.Completed += (_, _) => onCompleted();
            element.BeginAnimation(UIElement.OpacityProperty, op, HandoffBehavior.SnapshotAndReplace);

            if (Math.Abs(toX) > 0.01)
                translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(toX, dur) { EasingFunction = EaseIn }, HandoffBehavior.SnapshotAndReplace);
            if (Math.Abs(toY) > 0.01)
                translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(toY, dur) { EasingFunction = EaseIn }, HandoffBehavior.SnapshotAndReplace);
        }

        public static void ScaleFadeIn(UIElement element, double fromScale, double fromY, int ms, int delayMs = 0, double fromOpacity = 0.0, Action? onCompleted = null)
        {
            void Start()
            {
                var (scale, translate) = EnsureTransformGroup(element);
                element.BeginAnimation(UIElement.OpacityProperty, null);
                element.Opacity = 1.0;
                scale.ScaleX = 1.0;
                scale.ScaleY = 1.0;
                translate.X = 0.0;
                translate.Y = 0.0;

                var dur = TimeSpan.FromMilliseconds(ms);
                bool completedHooked = false;

                if (fromOpacity < 0.999)
                {
                    var op = new DoubleAnimation(fromOpacity, 1.0, dur) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop };
                    if (onCompleted != null)
                    {
                        completedHooked = true;
                        op.Completed += (_, _) => onCompleted();
                    }
                    element.BeginAnimation(UIElement.OpacityProperty, op, HandoffBehavior.SnapshotAndReplace);
                }

                var sx = new DoubleAnimation(fromScale, 1.0, dur) { EasingFunction = ExpoOut, FillBehavior = FillBehavior.Stop };
                if (!completedHooked && onCompleted != null)
                {
                    completedHooked = true;
                    sx.Completed += (_, _) => onCompleted();
                }
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, sx, HandoffBehavior.SnapshotAndReplace);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(fromScale, 1.0, dur) { EasingFunction = ExpoOut, FillBehavior = FillBehavior.Stop }, HandoffBehavior.SnapshotAndReplace);

                translate.BeginAnimation(TranslateTransform.XProperty, null);
                if (Math.Abs(fromY) > 0.01)
                    translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0.0, dur) { EasingFunction = ExpoOut, FillBehavior = FillBehavior.Stop }, HandoffBehavior.SnapshotAndReplace);
                else
                    translate.BeginAnimation(TranslateTransform.YProperty, null);
            }

            RunAfterDelay(element, delayMs, Start);
        }

        public static void ScaleFadeOut(UIElement element, double toScale, double toY, int ms, Action? onCompleted = null)
        {
            var (scale, translate) = EnsureTransformGroup(element);
            var dur = TimeSpan.FromMilliseconds(ms);

            var op = new DoubleAnimation(0.0, dur) { EasingFunction = EaseIn, FillBehavior = FillBehavior.HoldEnd };
            if (onCompleted != null)
                op.Completed += (_, _) => onCompleted();
            element.BeginAnimation(UIElement.OpacityProperty, op, HandoffBehavior.SnapshotAndReplace);

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(toScale, dur) { EasingFunction = EaseIn }, HandoffBehavior.SnapshotAndReplace);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(toScale, dur) { EasingFunction = EaseIn }, HandoffBehavior.SnapshotAndReplace);
            if (Math.Abs(toY) > 0.01)
                translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(toY, dur) { EasingFunction = EaseIn }, HandoffBehavior.SnapshotAndReplace);
        }

        public static void GlideCanvasRect(FrameworkElement element, double left, double top, double width, double height, int ms)
        {
            var dur = TimeSpan.FromMilliseconds(ms);
            element.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(left, dur) { EasingFunction = EaseOut }, HandoffBehavior.SnapshotAndReplace);
            element.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(top, dur) { EasingFunction = EaseOut }, HandoffBehavior.SnapshotAndReplace);
            element.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(width, dur) { EasingFunction = EaseOut }, HandoffBehavior.SnapshotAndReplace);
            element.BeginAnimation(FrameworkElement.HeightProperty, new DoubleAnimation(height, dur) { EasingFunction = EaseOut }, HandoffBehavior.SnapshotAndReplace);
        }

        public static void StopCanvasRectAnimations(FrameworkElement element)
        {
            element.BeginAnimation(Canvas.LeftProperty, null);
            element.BeginAnimation(Canvas.TopProperty, null);
            element.BeginAnimation(FrameworkElement.WidthProperty, null);
            element.BeginAnimation(FrameworkElement.HeightProperty, null);
        }

        public static void SetSpinning(
            UIElement? spinnerVisual,
            RotateTransform? rotate,
            bool isSpinning,
            UIElement? hideWhenSpinning = null)
        {
            if (isSpinning)
            {
                if (hideWhenSpinning != null)
                    hideWhenSpinning.Visibility = Visibility.Collapsed;
                if (spinnerVisual != null)
                    spinnerVisual.Visibility = Visibility.Visible;
                if (rotate != null)
                {
                    var spin = new DoubleAnimation(0.0, 360.0, TimeSpan.FromMilliseconds(800))
                    {
                        RepeatBehavior = RepeatBehavior.Forever
                    };
                    rotate.BeginAnimation(RotateTransform.AngleProperty, spin, HandoffBehavior.SnapshotAndReplace);
                }
            }
            else
            {
                if (rotate != null)
                {
                    rotate.BeginAnimation(RotateTransform.AngleProperty, null);
                    rotate.Angle = 0.0;
                }
                if (spinnerVisual != null)
                    spinnerVisual.Visibility = Visibility.Collapsed;
                if (hideWhenSpinning != null)
                    hideWhenSpinning.Visibility = Visibility.Visible;
            }
        }
    }
}
