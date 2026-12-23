using System;
using System.Collections.Generic;

namespace SteamPluginManager.Services.Input
{
    public readonly record struct FocusRect(double Left, double Top, double Width, double Height)
    {
        public double Right => Left + Width;
        public double Bottom => Top + Height;
        public double CenterX => Left + (Width * 0.5);
        public double CenterY => Top + (Height * 0.5);
        public bool IsEmpty => Width <= 0.5 || Height <= 0.5;
    }

    public readonly record struct SpatialCandidate(int Id, FocusRect Bounds);

    /// <summary>
    /// Pure 2D spatial focus geometry solver for Android TV / console D-Pad &amp; stick navigation.
    /// </summary>
    public static class SpatialFocusEngine
    {
        public static int FindNext(FocusRect current, IReadOnlyList<SpatialCandidate> candidates, GamepadAction direction)
        {
            if (current.IsEmpty || candidates == null || candidates.Count == 0)
                return -1;

            bool isHorizontal = direction == GamepadAction.Left || direction == GamepadAction.Right;
            bool isVertical = direction == GamepadAction.Up || direction == GamepadAction.Down;
            if (!isHorizontal && !isVertical)
                return -1;

            int bestId = -1;
            double bestScore = double.MaxValue;

            for (int i = 0; i < candidates.Count; i++)
            {
                var cand = candidates[i];
                var b = cand.Bounds;
                if (b.IsEmpty)
                    continue;

                bool inDirection = direction switch
                {
                    GamepadAction.Right => b.CenterX > current.CenterX + 1.0 && b.Right > current.Right + 1.0 && b.Left >= current.CenterX - 2.0,
                    GamepadAction.Left => b.CenterX < current.CenterX - 1.0 && b.Left < current.Left - 1.0 && b.Right <= current.CenterX + 2.0,
                    GamepadAction.Down => b.CenterY > current.CenterY + 1.0 && b.Bottom > current.Bottom + 1.0 && b.Top >= current.CenterY - 2.0,
                    GamepadAction.Up => b.CenterY < current.CenterY - 1.0 && b.Top < current.Top - 1.0 && b.Bottom <= current.CenterY + 2.0,
                    _ => false
                };

                if (!inDirection)
                    continue;

                double primaryEdgeGap = direction switch
                {
                    GamepadAction.Right => Math.Max(0.0, b.Left - current.Right),
                    GamepadAction.Left => Math.Max(0.0, current.Left - b.Right),
                    GamepadAction.Down => Math.Max(0.0, b.Top - current.Bottom),
                    GamepadAction.Up => Math.Max(0.0, current.Top - b.Bottom),
                    _ => 0.0
                };

                double score;
                if (isHorizontal)
                {
                    double perpGap = AxisGap(current.Top, current.Bottom, b.Top, b.Bottom);
                    // Keep horizontal movement within the same visual band so end-of-row stops cleanly.
                    if (perpGap > Math.Max(current.Height, b.Height) * 0.5 + 32.0)
                        continue;

                    double perpCenterDist = Math.Abs(b.CenterY - current.CenterY);
                    score = (primaryEdgeGap * 2.5) + (perpGap * 3.0) + (perpCenterDist * 0.25);
                }
                else
                {
                    double perpGap = AxisGap(current.Left, current.Right, b.Left, b.Right);
                    double perpCenterDist = Math.Abs(b.CenterX - current.CenterX);
                    score = (primaryEdgeGap * 3.0) + (perpGap * 1.2) + (perpCenterDist * 0.15);
                }

                if (score < bestScore)
                {
                    bestScore = score;
                    bestId = cand.Id;
                }
            }

            return bestId;
        }

        public static int FindClosestByCenterX(double targetX, IReadOnlyList<SpatialCandidate> candidates)
        {
            if (candidates == null || candidates.Count == 0)
                return -1;

            int bestId = -1;
            double bestDist = double.MaxValue;

            for (int i = 0; i < candidates.Count; i++)
            {
                var cand = candidates[i];
                if (cand.Bounds.IsEmpty)
                    continue;

                double dist = Math.Abs(cand.Bounds.CenterX - targetX);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestId = cand.Id;
                }
            }

            return bestId;
        }

        private static double AxisGap(double aMin, double aMax, double bMin, double bMax)
        {
            if (bMax < aMin) return aMin - bMax;
            if (bMin > aMax) return bMin - aMax;
            return 0.0;
        }
    }
}
