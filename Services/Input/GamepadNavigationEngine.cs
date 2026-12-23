using System;
using System.Collections.Generic;

namespace SteamPluginManager.Services.Input
{
    public enum ControllerGlyphStyle
    {
        Keyboard,
        PlayStation,
        Xbox,
        Nintendo
    }

    public enum GamepadAction
    {
        None,
        Left,
        Right,
        Up,
        Down,
        Confirm,
        Back,
        SecondaryAction,
        TertiaryAction,
        PrevTab,
        NextTab,
        PrevTrigger,
        NextTrigger,
        Guide,
        Menu,
        View,
        ScrollUp,
        ScrollDown,
        LeftStickClick,
        RightStickClick
    }

    public sealed record ControllerPrompts(
        string Confirm,
        string Back,
        string Secondary,
        string Tertiary,
        string PrevTab,
        string NextTab,
        string Navigate,
        string Menu = "Esc",
        string View = "V",
        string PrevTrigger = "PgUp",
        string NextTrigger = "PgDn",
        string Scroll = "Right Stick",
        string LeftStick = "L3",
        string RightStick = "R3");

    public static class ControllerPromptMap
    {
        private static readonly ControllerPrompts PlayStationPrompts = new("✕", "○", "□", "△", "L1", "R1", "D-Pad / Stick", "OPTIONS", "SHARE", "L2", "R2", "R-Stick", "L3", "R3");
        private static readonly ControllerPrompts XboxPrompts = new("A", "B", "X", "Y", "LB", "RB", "D-Pad / Stick", "☰", "⧉", "LT", "RT", "RS", "LS", "RS");
        private static readonly ControllerPrompts NintendoPrompts = new("A", "B", "Y", "X", "L", "R", "D-Pad / Stick", "+", "-", "ZL", "ZR", "R-Stick", "L3", "R3");
        private static readonly ControllerPrompts KeyboardPrompts = new("Enter", "Esc", "Tab", "F", "Q", "E", "Arrow Keys", "Esc", "V", "PgUp", "PgDn", "PgUp/PgDn", "Home", "F5");

        public static ControllerPrompts GetPrompts(ControllerGlyphStyle style) => style switch
        {
            ControllerGlyphStyle.PlayStation => PlayStationPrompts,
            ControllerGlyphStyle.Xbox => XboxPrompts,
            ControllerGlyphStyle.Nintendo => NintendoPrompts,
            _ => KeyboardPrompts
        };

        public static ControllerGlyphStyle DetectGlyphStyleFromName(string? controllerName, string? sdlTypeName = null)
        {
            string combined = $"{sdlTypeName} {controllerName}".Trim();
            if (string.IsNullOrWhiteSpace(combined))
                return ControllerGlyphStyle.Keyboard;

            if (combined.Contains("ps5", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("ps4", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("ps3", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("dualsense", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("dualshock", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("playstation", StringComparison.OrdinalIgnoreCase))
            {
                return ControllerGlyphStyle.PlayStation;
            }

            if (combined.Contains("nintendo", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("switch", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("joy-con", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("joycon", StringComparison.OrdinalIgnoreCase))
            {
                return ControllerGlyphStyle.Nintendo;
            }

            if (combined.Contains("xbox", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("xinput", StringComparison.OrdinalIgnoreCase))
            {
                return ControllerGlyphStyle.Xbox;
            }

            return ControllerGlyphStyle.Xbox;
        }
    }

    /// <summary>
    /// Stateful analog-deadzone + directional repeat filter for console-smooth UI navigation.
    /// </summary>
    public sealed class GamepadNavigationEngine
    {
        public const double DefaultAnalogDeadzone = 0.38;
        public const double ScrollAnalogDeadzone = 0.42;
        public const long InitialRepeatDelayMs = 280;
        public const long RepeatIntervalMs = 110;
        public const long ScrollInitialRepeatDelayMs = 160;
        public const long ScrollRepeatIntervalMs = 65;
        public const long TriggerInitialRepeatDelayMs = 420;
        public const long TriggerRepeatIntervalMs = 200;
        public const byte XInputTriggerThreshold = 120;
        public const byte XInputTriggerReleaseThreshold = 60;
        public const short SdlTriggerThreshold = 15000;
        public const short SdlTriggerReleaseThreshold = 7500;

        private readonly double _deadzone;
        private GamepadAction _heldDirection = GamepadAction.None;
        private long _lastFireMs;
        private bool _hasRepeated;

        private GamepadAction _heldScroll = GamepadAction.None;
        private long _lastScrollFireMs;
        private bool _hasScrollRepeated;

        private GamepadAction _heldTrigger = GamepadAction.None;
        private long _lastTriggerFireMs;
        private bool _hasTriggerRepeated;
        private bool _leftTriggerEngaged;
        private bool _rightTriggerEngaged;

        public GamepadNavigationEngine(double analogDeadzone = DefaultAnalogDeadzone)
        {
            _deadzone = Math.Clamp(analogDeadzone, 0.05, 0.95);
        }

        public GamepadAction UpdateDirection(
            bool dpadLeft,
            bool dpadRight,
            bool dpadUp,
            bool dpadDown,
            short leftX,
            short leftY,
            long nowMs,
            bool isPaused)
        {
            if (isPaused)
            {
                _heldDirection = GamepadAction.None;
                _hasRepeated = false;
                _lastFireMs = 0;
                return GamepadAction.None;
            }

            GamepadAction target = ResolveDirection(dpadLeft, dpadRight, dpadUp, dpadDown, leftX, leftY);
            return UpdateRepeatableAction(
                target,
                nowMs,
                InitialRepeatDelayMs,
                RepeatIntervalMs,
                ref _heldDirection,
                ref _lastFireMs,
                ref _hasRepeated);
        }

        public static GamepadAction MapDigitalButton(string? buttonName, bool isPaused)
        {
            if (isPaused || string.IsNullOrWhiteSpace(buttonName))
                return GamepadAction.None;

            return buttonName.Trim().ToLowerInvariant() switch
            {
                "a" or "south" => GamepadAction.Confirm,
                "b" or "east" => GamepadAction.Back,
                "x" or "west" => GamepadAction.SecondaryAction,
                "y" or "north" => GamepadAction.TertiaryAction,
                "leftshoulder" or "l1" or "lb" => GamepadAction.PrevTab,
                "rightshoulder" or "r1" or "rb" => GamepadAction.NextTab,
                "lefttrigger" or "l2" or "lt" or "zl" => GamepadAction.PrevTrigger,
                "righttrigger" or "r2" or "rt" or "zr" => GamepadAction.NextTrigger,
                "guide" or "home" => GamepadAction.Guide,
                "start" or "menu" or "options" => GamepadAction.Menu,
                "view" or "select" or "back" => GamepadAction.View,
                "leftstick" or "l3" or "ls" => GamepadAction.LeftStickClick,
                "rightstick" or "r3" or "rs" => GamepadAction.RightStickClick,
                "scrollup" => GamepadAction.ScrollUp,
                "scrolldown" => GamepadAction.ScrollDown,
                _ => GamepadAction.None
            };
        }

        public static short InvertXInputThumbY(short xinputY)
            => xinputY == short.MinValue ? short.MaxValue : (short)-xinputY;

        public static IReadOnlyList<GamepadAction> MapXInputPressedButtons(ushort currentButtons, ushort previousButtons, bool isPaused)
        {
            if (isPaused)
                return Array.Empty<GamepadAction>();

            ushort rising = (ushort)(currentButtons & ~previousButtons);
            if (rising == 0)
                return Array.Empty<GamepadAction>();

            var actions = new List<GamepadAction>(4);
            if ((rising & 0x1000) != 0) actions.Add(GamepadAction.Confirm);         // A
            if ((rising & 0x2000) != 0) actions.Add(GamepadAction.Back);            // B
            if ((rising & 0x4000) != 0) actions.Add(GamepadAction.SecondaryAction); // X
            if ((rising & 0x8000) != 0) actions.Add(GamepadAction.TertiaryAction);  // Y
            if ((rising & 0x0100) != 0) actions.Add(GamepadAction.PrevTab);         // LB
            if ((rising & 0x0200) != 0) actions.Add(GamepadAction.NextTab);         // RB
            if ((rising & 0x0400) != 0) actions.Add(GamepadAction.Guide);           // Guide
            if ((rising & 0x0010) != 0) actions.Add(GamepadAction.Menu);            // Start / Menu
            if ((rising & 0x0020) != 0) actions.Add(GamepadAction.View);            // View / Back
            if ((rising & 0x0040) != 0) actions.Add(GamepadAction.LeftStickClick);  // L3 / LS
            if ((rising & 0x0080) != 0) actions.Add(GamepadAction.RightStickClick); // R3 / RS
            return actions;
        }

        public static GamepadAction MapTriggerEdges(
            bool leftPressed,
            bool rightPressed,
            bool prevLeftPressed,
            bool prevRightPressed,
            bool isPaused)
        {
            if (isPaused)
                return GamepadAction.None;

            if (leftPressed && !prevLeftPressed)
                return GamepadAction.PrevTrigger;

            if (rightPressed && !prevRightPressed)
                return GamepadAction.NextTrigger;

            return GamepadAction.None;
        }

        public GamepadAction UpdateRightStickScroll(short rightY, long nowMs, bool isPaused)
        {
            if (isPaused)
            {
                _heldScroll = GamepadAction.None;
                _hasScrollRepeated = false;
                _lastScrollFireMs = 0;
                return GamepadAction.None;
            }

            double ny = rightY / 32767.0;
            GamepadAction target = Math.Abs(ny) < ScrollAnalogDeadzone
                ? GamepadAction.None
                : (ny < 0 ? GamepadAction.ScrollUp : GamepadAction.ScrollDown);

            return UpdateRepeatableAction(
                target,
                nowMs,
                ScrollInitialRepeatDelayMs,
                ScrollRepeatIntervalMs,
                ref _heldScroll,
                ref _lastScrollFireMs,
                ref _hasScrollRepeated);
        }

        public GamepadAction UpdateAnalogTriggers(
            int leftValue,
            int rightValue,
            int pressThreshold,
            int releaseThreshold,
            long nowMs,
            bool isPaused)
        {
            if (isPaused)
            {
                _leftTriggerEngaged = false;
                _rightTriggerEngaged = false;
                return UpdateTriggers(false, false, nowMs, isPaused: true);
            }

            _leftTriggerEngaged = _leftTriggerEngaged ? leftValue >= releaseThreshold : leftValue >= pressThreshold;
            _rightTriggerEngaged = _rightTriggerEngaged ? rightValue >= releaseThreshold : rightValue >= pressThreshold;
            return UpdateTriggers(_leftTriggerEngaged, _rightTriggerEngaged, nowMs, isPaused: false);
        }

        public GamepadAction UpdateTriggers(bool leftPressed, bool rightPressed, long nowMs, bool isPaused)
        {
            if (isPaused)
            {
                _heldTrigger = GamepadAction.None;
                _hasTriggerRepeated = false;
                _lastTriggerFireMs = 0;
                return GamepadAction.None;
            }

            GamepadAction target = leftPressed && !rightPressed
                ? GamepadAction.PrevTrigger
                : (rightPressed && !leftPressed ? GamepadAction.NextTrigger : GamepadAction.None);

            return UpdateRepeatableAction(
                target,
                nowMs,
                TriggerInitialRepeatDelayMs,
                TriggerRepeatIntervalMs,
                ref _heldTrigger,
                ref _lastTriggerFireMs,
                ref _hasTriggerRepeated);
        }

        private static GamepadAction UpdateRepeatableAction(
            GamepadAction target,
            long nowMs,
            long initialDelayMs,
            long repeatIntervalMs,
            ref GamepadAction held,
            ref long lastFireMs,
            ref bool hasRepeated)
        {
            if (target == GamepadAction.None)
            {
                held = GamepadAction.None;
                hasRepeated = false;
                lastFireMs = 0;
                return GamepadAction.None;
            }

            if (target != held)
            {
                held = target;
                lastFireMs = nowMs;
                hasRepeated = false;
                return target;
            }

            long requiredDelay = hasRepeated ? repeatIntervalMs : initialDelayMs;
            if (nowMs - lastFireMs >= requiredDelay)
            {
                lastFireMs = nowMs;
                hasRepeated = true;
                return target;
            }

            return GamepadAction.None;
        }

        public void Reset()
        {
            _heldDirection = GamepadAction.None;
            _hasRepeated = false;
            _lastFireMs = 0;
            _heldScroll = GamepadAction.None;
            _hasScrollRepeated = false;
            _lastScrollFireMs = 0;
            _heldTrigger = GamepadAction.None;
            _hasTriggerRepeated = false;
            _lastTriggerFireMs = 0;
            _leftTriggerEngaged = false;
            _rightTriggerEngaged = false;
        }

        private GamepadAction ResolveDirection(bool dpadLeft, bool dpadRight, bool dpadUp, bool dpadDown, short leftX, short leftY)
        {
            int dx = (dpadRight ? 1 : 0) - (dpadLeft ? 1 : 0);
            int dy = (dpadDown ? 1 : 0) - (dpadUp ? 1 : 0);

            if (dx != 0 && dy == 0)
                return dx < 0 ? GamepadAction.Left : GamepadAction.Right;
            if (dy != 0 && dx == 0)
                return dy < 0 ? GamepadAction.Up : GamepadAction.Down;

            double nx = leftX / 32767.0;
            double ny = leftY / 32767.0;
            double ax = Math.Abs(nx);
            double ay = Math.Abs(ny);

            if (ax < _deadzone && ay < _deadzone)
            {
                if (dx != 0) return dx < 0 ? GamepadAction.Left : GamepadAction.Right;
                if (dy != 0) return dy < 0 ? GamepadAction.Up : GamepadAction.Down;
                return GamepadAction.None;
            }

            if (ax >= ay)
                return nx < 0 ? GamepadAction.Left : GamepadAction.Right;

            return ny < 0 ? GamepadAction.Up : GamepadAction.Down;
        }
    }
}
