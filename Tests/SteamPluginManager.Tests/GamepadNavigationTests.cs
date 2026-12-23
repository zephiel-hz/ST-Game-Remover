using SteamPluginManager.Services.Input;
using Xunit;

namespace SteamPluginManager.Tests
{
    public class GamepadNavigationTests
    {
        [Fact]
        public void AnalogStick_WithinDeadzone_ReturnsNone()
        {
            var engine = new GamepadNavigationEngine();

            Assert.Equal(GamepadAction.None, engine.UpdateDirection(false, false, false, false, 10000, -11000, nowMs: 100, isPaused: false));
            Assert.Equal(GamepadAction.Right, engine.UpdateDirection(false, false, false, false, 20000, 0, nowMs: 116, isPaused: false));
        }

        [Fact]
        public void HeldDirection_RespectsInitialDelayAndRepeatInterval()
        {
            var engine = new GamepadNavigationEngine();

            Assert.Equal(GamepadAction.Right, engine.UpdateDirection(false, true, false, false, 0, 0, nowMs: 0, isPaused: false));
            Assert.Equal(GamepadAction.None, engine.UpdateDirection(false, true, false, false, 0, 0, nowMs: 200, isPaused: false));
            Assert.Equal(GamepadAction.Right, engine.UpdateDirection(false, true, false, false, 0, 0, nowMs: 280, isPaused: false));
            Assert.Equal(GamepadAction.None, engine.UpdateDirection(false, true, false, false, 0, 0, nowMs: 360, isPaused: false));
            Assert.Equal(GamepadAction.Right, engine.UpdateDirection(false, true, false, false, 0, 0, nowMs: 390, isPaused: false));
        }

        [Fact]
        public void ReleaseDirection_ResetsRepeatCadence()
        {
            var engine = new GamepadNavigationEngine();

            Assert.Equal(GamepadAction.Left, engine.UpdateDirection(true, false, false, false, 0, 0, nowMs: 0, isPaused: false));
            Assert.Equal(GamepadAction.Left, engine.UpdateDirection(true, false, false, false, 0, 0, nowMs: 280, isPaused: false));
            Assert.Equal(GamepadAction.None, engine.UpdateDirection(false, false, false, false, 0, 0, nowMs: 300, isPaused: false));

            // Re-pressing must fire immediately and require full initial delay again
            Assert.Equal(GamepadAction.Left, engine.UpdateDirection(true, false, false, false, 0, 0, nowMs: 320, isPaused: false));
            Assert.Equal(GamepadAction.None, engine.UpdateDirection(true, false, false, false, 0, 0, nowMs: 440, isPaused: false));
        }

        [Fact]
        public void PausedState_SuppressesDirectionalAndButtonInputs()
        {
            var engine = new GamepadNavigationEngine();

            Assert.Equal(GamepadAction.None, engine.UpdateDirection(false, true, false, false, 32767, 0, nowMs: 50, isPaused: true));
            Assert.Equal(GamepadAction.None, GamepadNavigationEngine.MapDigitalButton("A", isPaused: true));
            Assert.Equal(GamepadAction.Confirm, GamepadNavigationEngine.MapDigitalButton("A", isPaused: false));
            Assert.Equal(GamepadAction.Back, GamepadNavigationEngine.MapDigitalButton("B", isPaused: false));
        }

        [Theory]
        [InlineData("DualSense Wireless Controller", "PS5", ControllerGlyphStyle.PlayStation)]
        [InlineData("Sony Interactive Entertainment DualShock 4", null, ControllerGlyphStyle.PlayStation)]
        [InlineData("Xbox Series X Controller", "Xboxone", ControllerGlyphStyle.Xbox)]
        [InlineData("Nintendo Switch Pro Controller", "NintendoSwitchPro", ControllerGlyphStyle.Nintendo)]
        [InlineData("Generic USB Gamepad", "Unknown", ControllerGlyphStyle.Xbox)]
        [InlineData(null, null, ControllerGlyphStyle.Keyboard)]
        public void DetectGlyphStyleFromName_MapsAllMajorControllers(
            string? name,
            string? sdlType,
            ControllerGlyphStyle expected)
        {
            Assert.Equal(expected, ControllerPromptMap.DetectGlyphStyleFromName(name, sdlType));
            var prompts = ControllerPromptMap.GetPrompts(expected);
            Assert.False(string.IsNullOrWhiteSpace(prompts.Confirm));
            Assert.False(string.IsNullOrWhiteSpace(prompts.Back));
        }

        [Fact]
        public void XInputHelpers_InvertThumbAndDetectRisingEdgeButtons()
        {
            Assert.Equal((short)-32767, GamepadNavigationEngine.InvertXInputThumbY(32767));
            Assert.Equal(short.MaxValue, GamepadNavigationEngine.InvertXInputThumbY(short.MinValue));

            // Held button from previous frame should not fire; only newly pressed A (0x1000) & RB (0x0200)
            var actions = GamepadNavigationEngine.MapXInputPressedButtons(0x1200 | 0x4000, 0x4000, isPaused: false);
            Assert.Contains(GamepadAction.Confirm, actions);
            Assert.Contains(GamepadAction.NextTab, actions);
            Assert.DoesNotContain(GamepadAction.SecondaryAction, actions);

            Assert.Empty(GamepadNavigationEngine.MapXInputPressedButtons(0x1000, 0, isPaused: true));
        }

        [Fact]
        public void MapXInputPressedButtons_DetectsGuideButtonOnRisingEdgeOnly()
        {
            var pressed = GamepadNavigationEngine.MapXInputPressedButtons(0x0400, 0, isPaused: false);
            Assert.Contains(GamepadAction.Guide, pressed);

            Assert.Empty(GamepadNavigationEngine.MapXInputPressedButtons(0x0400, 0x0400, isPaused: false));
            Assert.Empty(GamepadNavigationEngine.MapXInputPressedButtons(0x0400, 0, isPaused: true));
        }

        [Fact]
        public void SpatialFocus_HorizontalStopsAtRowEnd_WithoutJumpingToLowerRow()
        {
            var topLeft = new FocusRect(60, 20, 100, 40);
            var topRight = new FocusRect(200, 20, 100, 40);
            var bottomRowItem = new FocusRect(420, 180, 120, 44);

            var candidates = new[]
            {
                new SpatialCandidate(1, topLeft),
                new SpatialCandidate(2, bottomRowItem)
            };

            // From topRight pressing Right must stop (-1), NOT jump diagonally down-right to bottomRowItem
            Assert.Equal(-1, SpatialFocusEngine.FindNext(topRight, candidates, GamepadAction.Right));
            Assert.Equal(1, SpatialFocusEngine.FindNext(topRight, candidates, GamepadAction.Left));
        }

        [Fact]
        public void SpatialFocus_VerticalNavigatesAlignedColumnAndCrossSectionNonOverlappingBackButton()
        {
            var detailBack = new FocusRect(36, 12, 92, 34);
            var primaryBtn = new FocusRect(260, 220, 195, 44);
            var secondaryBtn = new FocusRect(470, 220, 130, 44);
            var trainerBtn = new FocusRect(620, 220, 120, 44);
            var mediaCard0 = new FocusRect(64, 340, 272, 154);
            var mediaCard1 = new FocusRect(350, 340, 272, 154);

            var all = new[]
            {
                new SpatialCandidate(0, detailBack),
                new SpatialCandidate(1, primaryBtn),
                new SpatialCandidate(2, secondaryBtn),
                new SpatialCandidate(3, trainerBtn),
                new SpatialCandidate(4, mediaCard0),
                new SpatialCandidate(5, mediaCard1)
            };

            // Horizontal walk across Hero CTA buttons
            Assert.Equal(2, SpatialFocusEngine.FindNext(primaryBtn, all, GamepadAction.Right));
            Assert.Equal(3, SpatialFocusEngine.FindNext(secondaryBtn, all, GamepadAction.Right));

            // Down from SecondaryBtn prefers aligned mediaCard1 over mediaCard0
            Assert.Equal(5, SpatialFocusEngine.FindNext(secondaryBtn, all, GamepadAction.Down));

            // Up from TrainerBtn reaches non-overlapping DetailBackButton cleanly
            Assert.Equal(0, SpatialFocusEngine.FindNext(trainerBtn, all, GamepadAction.Up));
        }

        [Fact]
        public void FindClosestByCenterX_SelectsNearestTopBarElementAndSkipsEmptyBounds()
        {
            var candidates = new[]
            {
                new SpatialCandidate(10, new FocusRect(120, 16, 80, 36)),  // center 160
                new SpatialCandidate(20, new FocusRect(220, 16, 80, 36)),  // center 260
                new SpatialCandidate(30, new FocusRect(500, 16, 0, 36)),   // empty
                new SpatialCandidate(40, new FocusRect(900, 16, 90, 32))   // center 945
            };

            Assert.Equal(20, SpatialFocusEngine.FindClosestByCenterX(275, candidates));
            Assert.Equal(40, SpatialFocusEngine.FindClosestByCenterX(880, candidates));
        }

        [Fact]
        public void MenuAndViewButtons_MapDistinctActions_OnRisingEdge_WithPrompts()
        {
            Assert.Equal(GamepadAction.Menu, GamepadNavigationEngine.MapDigitalButton("start", isPaused: false));
            Assert.Equal(GamepadAction.View, GamepadNavigationEngine.MapDigitalButton("view", isPaused: false));
            Assert.Equal(GamepadAction.Menu, GamepadNavigationEngine.MapDigitalButton("options", isPaused: false));
            Assert.Equal(GamepadAction.None, GamepadNavigationEngine.MapDigitalButton("start", isPaused: true));

            var startPressed = GamepadNavigationEngine.MapXInputPressedButtons(0x0010, 0x0000, isPaused: false);
            Assert.Contains(GamepadAction.Menu, startPressed);
            Assert.DoesNotContain(GamepadAction.View, startPressed);

            var viewPressed = GamepadNavigationEngine.MapXInputPressedButtons(0x0020, 0x0000, isPaused: false);
            Assert.Contains(GamepadAction.View, viewPressed);
            Assert.DoesNotContain(GamepadAction.Menu, viewPressed);

            Assert.Empty(GamepadNavigationEngine.MapXInputPressedButtons(0x0030, 0x0030, isPaused: false));

            foreach (ControllerGlyphStyle style in Enum.GetValues(typeof(ControllerGlyphStyle)))
            {
                var prompts = ControllerPromptMap.GetPrompts(style);
                Assert.False(string.IsNullOrWhiteSpace(prompts.Menu));
                Assert.False(string.IsNullOrWhiteSpace(prompts.View));
                Assert.False(string.IsNullOrWhiteSpace(prompts.PrevTrigger));
                Assert.False(string.IsNullOrWhiteSpace(prompts.NextTrigger));
            }
        }

        [Fact]
        public void MapTriggerEdges_FiresOnRisingEdgeOnly_AndRespectsPausedState()
        {
            Assert.Equal(GamepadAction.PrevTrigger, GamepadNavigationEngine.MapTriggerEdges(true, false, false, false, isPaused: false));
            Assert.Equal(GamepadAction.None, GamepadNavigationEngine.MapTriggerEdges(true, false, true, false, isPaused: false));
            Assert.Equal(GamepadAction.NextTrigger, GamepadNavigationEngine.MapTriggerEdges(false, true, false, false, isPaused: false));
            Assert.Equal(GamepadAction.None, GamepadNavigationEngine.MapTriggerEdges(false, true, false, true, isPaused: false));
            Assert.Equal(GamepadAction.None, GamepadNavigationEngine.MapTriggerEdges(true, false, false, false, isPaused: true));

            Assert.Equal(GamepadAction.PrevTrigger, GamepadNavigationEngine.MapDigitalButton("lt", isPaused: false));
            Assert.Equal(GamepadAction.NextTrigger, GamepadNavigationEngine.MapDigitalButton("r2", isPaused: false));

            Assert.Equal("LT", ControllerPromptMap.GetPrompts(ControllerGlyphStyle.Xbox).PrevTrigger);
            Assert.Equal("RT", ControllerPromptMap.GetPrompts(ControllerGlyphStyle.Xbox).NextTrigger);
            Assert.Equal("L2", ControllerPromptMap.GetPrompts(ControllerGlyphStyle.PlayStation).PrevTrigger);
            Assert.Equal("R2", ControllerPromptMap.GetPrompts(ControllerGlyphStyle.PlayStation).NextTrigger);
            Assert.Equal("ZL", ControllerPromptMap.GetPrompts(ControllerGlyphStyle.Nintendo).PrevTrigger);
            Assert.Equal("ZR", ControllerPromptMap.GetPrompts(ControllerGlyphStyle.Nintendo).NextTrigger);
            Assert.Equal("PgUp", ControllerPromptMap.GetPrompts(ControllerGlyphStyle.Keyboard).PrevTrigger);
            Assert.Equal("PgDn", ControllerPromptMap.GetPrompts(ControllerGlyphStyle.Keyboard).NextTrigger);
        }

        [Fact]
        public void StickClicks_MapL3AndR3_AcrossXInputAndDigital()
        {
            var l3Pressed = GamepadNavigationEngine.MapXInputPressedButtons(0x0040, 0x0000, isPaused: false);
            var r3Pressed = GamepadNavigationEngine.MapXInputPressedButtons(0x0080, 0x0000, isPaused: false);
            Assert.Contains(GamepadAction.LeftStickClick, l3Pressed);
            Assert.Contains(GamepadAction.RightStickClick, r3Pressed);
            Assert.Empty(GamepadNavigationEngine.MapXInputPressedButtons(0x00C0, 0x00C0, isPaused: false));
            Assert.Empty(GamepadNavigationEngine.MapXInputPressedButtons(0x00C0, 0x0000, isPaused: true));

            Assert.Equal(GamepadAction.LeftStickClick, GamepadNavigationEngine.MapDigitalButton("l3", isPaused: false));
            Assert.Equal(GamepadAction.RightStickClick, GamepadNavigationEngine.MapDigitalButton("r3", isPaused: false));
            Assert.Equal(GamepadAction.LeftStickClick, GamepadNavigationEngine.MapDigitalButton("ls", isPaused: false));
            Assert.Equal(GamepadAction.RightStickClick, GamepadNavigationEngine.MapDigitalButton("rs", isPaused: false));
        }

        [Fact]
        public void RightStickScroll_RespectsDeadzoneInitialDelayRepeatAndPause()
        {
            var engine = new GamepadNavigationEngine();

            Assert.Equal(GamepadAction.None, engine.UpdateRightStickScroll(10000, nowMs: 50, isPaused: false));
            Assert.Equal(GamepadAction.ScrollDown, engine.UpdateRightStickScroll(24000, nowMs: 100, isPaused: false));
            Assert.Equal(GamepadAction.None, engine.UpdateRightStickScroll(24000, nowMs: 220, isPaused: false));
            Assert.Equal(GamepadAction.ScrollDown, engine.UpdateRightStickScroll(24000, nowMs: 260, isPaused: false));
            Assert.Equal(GamepadAction.None, engine.UpdateRightStickScroll(24000, nowMs: 300, isPaused: false));
            Assert.Equal(GamepadAction.ScrollDown, engine.UpdateRightStickScroll(24000, nowMs: 325, isPaused: false));

            // Switching to negative Y flips direction immediately
            Assert.Equal(GamepadAction.ScrollUp, engine.UpdateRightStickScroll(-24000, nowMs: 335, isPaused: false));

            // Paused resets held scroll state
            Assert.Equal(GamepadAction.None, engine.UpdateRightStickScroll(-24000, nowMs: 350, isPaused: true));
            Assert.Equal(GamepadAction.ScrollUp, engine.UpdateRightStickScroll(-24000, nowMs: 370, isPaused: false));
        }

        [Fact]
        public void UpdateTriggers_RespectsInitialFireHoldRepeatAndPause()
        {
            var engine = new GamepadNavigationEngine();

            Assert.Equal(GamepadAction.NextTrigger, engine.UpdateTriggers(false, true, nowMs: 0, isPaused: false));
            Assert.Equal(GamepadAction.None, engine.UpdateTriggers(false, true, nowMs: 350, isPaused: false));
            Assert.Equal(GamepadAction.NextTrigger, engine.UpdateTriggers(false, true, nowMs: 420, isPaused: false));
            Assert.Equal(GamepadAction.None, engine.UpdateTriggers(false, true, nowMs: 550, isPaused: false));
            Assert.Equal(GamepadAction.NextTrigger, engine.UpdateTriggers(false, true, nowMs: 620, isPaused: false));

            Assert.Equal(GamepadAction.None, engine.UpdateTriggers(false, true, nowMs: 640, isPaused: true));
            Assert.Equal(GamepadAction.PrevTrigger, engine.UpdateTriggers(true, false, nowMs: 660, isPaused: false));
        }

        [Fact]
        public void PollLoopCadence_IdleDirectionDoesNotResetTriggerOrRightStickScroll()
        {
            var engine = new GamepadNavigationEngine();
            int triggerCount = 0;
            int scrollCount = 0;

            for (long nowMs = 0; nowMs <= 192; nowMs += 16)
            {
                if (engine.UpdateTriggers(false, true, nowMs, isPaused: false) == GamepadAction.NextTrigger)
                    triggerCount++;

                // Idle Left Stick / D-Pad on every frame must NOT wipe held trigger or scroll state!
                Assert.Equal(GamepadAction.None, engine.UpdateDirection(false, false, false, false, 0, 0, nowMs, isPaused: false));

                if (engine.UpdateRightStickScroll(24000, nowMs, isPaused: false) == GamepadAction.ScrollDown)
                    scrollCount++;
            }

            Assert.Equal(1, triggerCount);
            Assert.Equal(2, scrollCount); // t=0 initial + t=160 repeat
        }

        [Fact]
        public void UpdateAnalogTriggers_HysteresisPreventsThresholdBounce()
        {
            var engine = new GamepadNavigationEngine();

            // Below press threshold -> does not engage
            Assert.Equal(GamepadAction.None, engine.UpdateAnalogTriggers(0, 110, 120, 60, nowMs: 0, isPaused: false));
            // Crosses press threshold -> fires once
            Assert.Equal(GamepadAction.NextTrigger, engine.UpdateAnalogTriggers(0, 125, 120, 60, nowMs: 16, isPaused: false));
            // Jitters below 120 (95 -> 125 -> 80 -> 115) while staying >= release threshold 60 -> must NOT re-fire
            Assert.Equal(GamepadAction.None, engine.UpdateAnalogTriggers(0, 95, 120, 60, nowMs: 32, isPaused: false));
            Assert.Equal(GamepadAction.None, engine.UpdateAnalogTriggers(0, 125, 120, 60, nowMs: 48, isPaused: false));
            Assert.Equal(GamepadAction.None, engine.UpdateAnalogTriggers(0, 80, 120, 60, nowMs: 64, isPaused: false));
            Assert.Equal(GamepadAction.None, engine.UpdateAnalogTriggers(0, 115, 120, 60, nowMs: 80, isPaused: false));
            // Releases cleanly below release threshold 60 -> next deliberate press fires again
            Assert.Equal(GamepadAction.None, engine.UpdateAnalogTriggers(0, 45, 120, 60, nowMs: 96, isPaused: false));
            Assert.Equal(GamepadAction.NextTrigger, engine.UpdateAnalogTriggers(0, 130, 120, 60, nowMs: 112, isPaused: false));
        }
    }
}
