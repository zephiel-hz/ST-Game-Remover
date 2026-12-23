using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Silk.NET.SDL;

namespace SteamPluginManager.Services.Input
{
    /// <summary>
    /// Background SDL2 game controller polling service supporting DualSense, DualShock 4,
    /// Xbox, Nintendo Switch, and generic gamepads over USB/Bluetooth.
    /// </summary>
    public sealed unsafe class SdlGamepadService : IDisposable
    {
        private readonly GamepadNavigationEngine _navEngine = new();
        private readonly byte _ledR;
        private readonly byte _ledG;
        private readonly byte _ledB;
        private readonly object _lifecycleLock = new();

        private CancellationTokenSource? _cts;
        private System.Threading.Thread? _pollThread;
        private volatile bool _isPaused;
        private bool _disposed;

        public event Action<GamepadAction>? ActionTriggered;
        public event Action<bool, string, ControllerGlyphStyle>? ControllerStatusChanged;

        public SdlGamepadService(byte ledR = 249, byte ledG = 115, byte ledB = 22)
        {
            _ledR = ledR;
            _ledG = ledG;
            _ledB = ledB;
        }

        public bool IsPaused
        {
            get => _isPaused;
            set
            {
                if (_isPaused == value) return;
                _isPaused = value;
                if (value)
                    _navEngine.Reset();
            }
        }

        public void Start()
        {
            lock (_lifecycleLock)
            {
                if (_disposed || _pollThread != null) return;
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _pollThread = new System.Threading.Thread(() => PollLoop(token))
                {
                    Name = "BigPicture-SDL-Gamepad",
                    IsBackground = true
                };
                _pollThread.Start();
            }
        }

        public void Stop()
        {
            System.Threading.Thread? threadToJoin;
            lock (_lifecycleLock)
            {
                if (_cts == null) return;
                try { _cts.Cancel(); } catch { }
                threadToJoin = _pollThread;
                _pollThread = null;
            }

            if (threadToJoin != null && threadToJoin.IsAlive)
            {
                try { threadToJoin.Join(1200); } catch { }
            }

            lock (_lifecycleLock)
            {
                _cts?.Dispose();
                _cts = null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
        }

        private void PollLoop(CancellationToken ct)
        {
            Sdl? sdl = null;
            var controllers = new Dictionary<int, nint>();
            int activeInstanceId = -1;
            var stopwatch = Stopwatch.StartNew();
            bool sdlInitialized = false;
            bool xinputConnected = false;
            int xinputSlot = -1;
            ushort prevXInputButtons = 0;
            ushort prevSdlButtons = 0;
            const uint subsystems = Sdl.InitGamecontroller | Sdl.InitJoystick | Sdl.InitEvents;

            try
            {
                try
                {
                    sdl = Sdl.GetApi();
                    sdl.SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");
                    sdl.SetHint("SDL_XINPUT_ENABLED", "1");
                    sdl.SetHint("SDL_JOYSTICK_RAWINPUT", "0");
                    sdl.SetHint("SDL_JOYSTICK_WGI", "0");
                    sdl.SetHint("SDL_JOYSTICK_HIDAPI", "1");
                    sdl.SetHint("SDL_JOYSTICK_HIDAPI_XBOX", "0");
                    sdl.SetHint("SDL_JOYSTICK_HIDAPI_PS5", "1");
                    sdl.SetHint("SDL_JOYSTICK_HIDAPI_PS4", "1");
                    sdl.SetHint("SDL_JOYSTICK_HIDAPI_SWITCH", "1");

                    if (sdl.InitSubSystem(subsystems) == 0)
                    {
                        sdlInitialized = true;
                        int count = sdl.NumJoysticks();
                        for (int i = 0; i < count; i++)
                        {
                            TryOpenController(sdl, i, controllers, ref activeInstanceId);
                        }
                    }
                    else
                    {
                        Logger.Log($"[SdlGamepadService] SDL_Init failed, continuing with XInput: {sdl.GetErrorS()}");
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log($"[SdlGamepadService] SDL2 init unavailable, falling back to XInput: {ex.Message}");
                    sdl = null;
                    sdlInitialized = false;
                }

                if (controllers.Count > 0 && sdl != null)
                {
                    PublishActiveControllerStatus(sdl, controllers, activeInstanceId);
                }
                else if (NativeXInput.TryGetState(out ushort initButtons, out _, out _, out _, out _, out _, out _, out int initSlot))
                {
                    xinputConnected = true;
                    xinputSlot = initSlot;
                    prevXInputButtons = initButtons;
                    RaiseStatus(true, $"XInput Controller (Player {initSlot + 1})", ControllerGlyphStyle.Xbox);
                }
                else
                {
                    RaiseStatus(false, "Keyboard Mode", ControllerGlyphStyle.Keyboard);
                }

                Event ev = default;
                while (!ct.IsCancellationRequested)
                {
                    NativeMessagePump.PumpCurrentThread();

                    if (sdlInitialized && sdl != null)
                    {
                        sdl.GameControllerUpdate();
                        while (sdl.PollEvent(&ev) != 0)
                        {
                            switch ((EventType)ev.Type)
                            {
                                case EventType.Controllerdeviceadded:
                                    int openedId = TryOpenController(sdl, ev.Cdevice.Which, controllers, ref activeInstanceId);
                                    if (openedId >= 0)
                                    {
                                        activeInstanceId = openedId;
                                        xinputConnected = false;
                                        prevXInputButtons = 0;
                                        PublishActiveControllerStatus(sdl, controllers, activeInstanceId);
                                    }
                                    break;

                                case EventType.Controllerdeviceremoved:
                                    int removedId = ev.Cdevice.Which;
                                    if (controllers.Remove(removedId, out nint ptr) && ptr != 0)
                                    {
                                        try { sdl.GameControllerClose((GameController*)ptr); } catch { }
                                    }
                                    if (activeInstanceId == removedId)
                                    {
                                        activeInstanceId = FirstKeyOrMinusOne(controllers);
                                    }
                                    if (controllers.Count > 0)
                                    {
                                        PublishActiveControllerStatus(sdl, controllers, activeInstanceId);
                                    }
                                    else if (!NativeXInput.TryGetState(out _, out _, out _, out _, out _, out _, out _, out _))
                                    {
                                        RaiseStatus(false, "Keyboard Mode", ControllerGlyphStyle.Keyboard);
                                    }
                                    break;
                            }
                        }
                    }

                    if (controllers.Count > 0 && sdl != null)
                    {
                        xinputConnected = false;
                        prevXInputButtons = 0;

                        bool dpadLeft = false, dpadRight = false, dpadUp = false, dpadDown = false;
                        short maxLt = 0, maxRt = 0;
                        short stickX = 0, stickY = 0;
                        short rightStickY = 0;
                        int bestAxisMag = 0;
                        int bestRightMag = 0;
                        ushort sdlButtons = 0;

                        foreach (var kv in controllers)
                        {
                            var ctrl = (GameController*)kv.Value;
                            if (ctrl == null) continue;

                            if (sdl.GameControllerGetButton(ctrl, GameControllerButton.A) != 0) sdlButtons |= 0x1000;
                            if (sdl.GameControllerGetButton(ctrl, GameControllerButton.B) != 0) sdlButtons |= 0x2000;
                            if (sdl.GameControllerGetButton(ctrl, GameControllerButton.X) != 0) sdlButtons |= 0x4000;
                            if (sdl.GameControllerGetButton(ctrl, GameControllerButton.Y) != 0) sdlButtons |= 0x8000;
                            if (sdl.GameControllerGetButton(ctrl, GameControllerButton.Leftshoulder) != 0) sdlButtons |= 0x0100;
                            if (sdl.GameControllerGetButton(ctrl, GameControllerButton.Rightshoulder) != 0) sdlButtons |= 0x0200;
                            if (sdl.GameControllerGetButton(ctrl, GameControllerButton.Guide) != 0) sdlButtons |= 0x0400;
                            if (sdl.GameControllerGetButton(ctrl, GameControllerButton.Start) != 0) sdlButtons |= 0x0010;
                            if (sdl.GameControllerGetButton(ctrl, GameControllerButton.Back) != 0) sdlButtons |= 0x0020;
                            if (sdl.GameControllerGetButton(ctrl, GameControllerButton.Leftstick) != 0) sdlButtons |= 0x0040;
                            if (sdl.GameControllerGetButton(ctrl, GameControllerButton.Rightstick) != 0) sdlButtons |= 0x0080;

                            dpadLeft |= sdl.GameControllerGetButton(ctrl, GameControllerButton.DpadLeft) != 0;
                            dpadRight |= sdl.GameControllerGetButton(ctrl, GameControllerButton.DpadRight) != 0;
                            dpadUp |= sdl.GameControllerGetButton(ctrl, GameControllerButton.DpadUp) != 0;
                            dpadDown |= sdl.GameControllerGetButton(ctrl, GameControllerButton.DpadDown) != 0;

                            short lt = sdl.GameControllerGetAxis(ctrl, GameControllerAxis.Triggerleft);
                            short rt = sdl.GameControllerGetAxis(ctrl, GameControllerAxis.Triggerright);
                            if (lt > maxLt) maxLt = lt;
                            if (rt > maxRt) maxRt = rt;

                            short lx = sdl.GameControllerGetAxis(ctrl, GameControllerAxis.Leftx);
                            short ly = sdl.GameControllerGetAxis(ctrl, GameControllerAxis.Lefty);
                            int mag = Math.Max(Math.Abs((int)lx), Math.Abs((int)ly));
                            if (mag > bestAxisMag)
                            {
                                bestAxisMag = mag;
                                stickX = lx;
                                stickY = ly;
                            }

                            short ry = sdl.GameControllerGetAxis(ctrl, GameControllerAxis.Righty);
                            int rmag = Math.Abs((int)ry);
                            if (rmag > bestRightMag)
                            {
                                bestRightMag = rmag;
                                rightStickY = ry;
                            }
                        }

                        long nowMs = stopwatch.ElapsedMilliseconds;
                        var pressed = GamepadNavigationEngine.MapXInputPressedButtons(sdlButtons, prevSdlButtons, IsPaused);
                        prevSdlButtons = sdlButtons;
                        for (int i = 0; i < pressed.Count; i++)
                            ActionTriggered?.Invoke(pressed[i]);

                        var trigAction = _navEngine.UpdateAnalogTriggers(
                            maxLt,
                            maxRt,
                            GamepadNavigationEngine.SdlTriggerThreshold,
                            GamepadNavigationEngine.SdlTriggerReleaseThreshold,
                            nowMs,
                            IsPaused);
                        if (trigAction != GamepadAction.None)
                            ActionTriggered?.Invoke(trigAction);

                        var dirAction = _navEngine.UpdateDirection(
                            dpadLeft,
                            dpadRight,
                            dpadUp,
                            dpadDown,
                            stickX,
                            stickY,
                            nowMs,
                            IsPaused);

                        if (dirAction != GamepadAction.None)
                            ActionTriggered?.Invoke(dirAction);

                        var scrollAction = _navEngine.UpdateRightStickScroll(rightStickY, nowMs, IsPaused);
                        if (scrollAction != GamepadAction.None)
                            ActionTriggered?.Invoke(scrollAction);
                    }
                    else if (NativeXInput.TryGetState(out ushort buttons, out short xLx, out short xLy, out short xRx, out short xRy, out byte xLt, out byte xRt, out int slot))
                    {
                        _ = xRx;
                        prevSdlButtons = 0;
                        if (!xinputConnected || xinputSlot != slot)
                        {
                            xinputConnected = true;
                            xinputSlot = slot;
                            prevXInputButtons = buttons;
                            RaiseStatus(true, $"XInput Controller (Player {slot + 1})", ControllerGlyphStyle.Xbox);
                        }

                        long nowMs = stopwatch.ElapsedMilliseconds;
                        var pressed = GamepadNavigationEngine.MapXInputPressedButtons(buttons, prevXInputButtons, IsPaused);
                        prevXInputButtons = buttons;
                        for (int i = 0; i < pressed.Count; i++)
                            ActionTriggered?.Invoke(pressed[i]);

                        var trigAction = _navEngine.UpdateAnalogTriggers(
                            xLt,
                            xRt,
                            GamepadNavigationEngine.XInputTriggerThreshold,
                            GamepadNavigationEngine.XInputTriggerReleaseThreshold,
                            nowMs,
                            IsPaused);
                        if (trigAction != GamepadAction.None)
                            ActionTriggered?.Invoke(trigAction);

                        bool dpadUp = (buttons & 0x0001) != 0;
                        bool dpadDown = (buttons & 0x0002) != 0;
                        bool dpadLeft = (buttons & 0x0004) != 0;
                        bool dpadRight = (buttons & 0x0008) != 0;

                        var dirAction = _navEngine.UpdateDirection(
                            dpadLeft,
                            dpadRight,
                            dpadUp,
                            dpadDown,
                            xLx,
                            GamepadNavigationEngine.InvertXInputThumbY(xLy),
                            nowMs,
                            IsPaused);

                        if (dirAction != GamepadAction.None)
                            ActionTriggered?.Invoke(dirAction);

                        var scrollAction = _navEngine.UpdateRightStickScroll(
                            GamepadNavigationEngine.InvertXInputThumbY(xRy),
                            nowMs,
                            IsPaused);
                        if (scrollAction != GamepadAction.None)
                            ActionTriggered?.Invoke(scrollAction);
                    }
                    else
                    {
                        prevSdlButtons = 0;
                        if (xinputConnected)
                        {
                            xinputConnected = false;
                            xinputSlot = -1;
                            prevXInputButtons = 0;
                            _navEngine.Reset();
                            RaiseStatus(false, "Keyboard Mode", ControllerGlyphStyle.Keyboard);
                        }
                        else if (IsPaused)
                        {
                            _navEngine.Reset();
                        }
                    }

                    System.Threading.Thread.Sleep(16);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[SdlGamepadService] Controller loop stopped: {ex.Message}");
                RaiseStatus(false, "Keyboard Mode", ControllerGlyphStyle.Keyboard);
            }
            finally
            {
                if (sdlInitialized && sdl != null)
                {
                    foreach (var ptr in controllers.Values)
                    {
                        if (ptr != 0)
                        {
                            try { sdl.GameControllerClose((GameController*)ptr); } catch { }
                        }
                    }
                    controllers.Clear();

                    try
                    {
                        sdl.QuitSubSystem(subsystems);
                    }
                    catch { }
                }
            }
        }

        private int TryOpenController(Sdl sdl, int deviceIndex, Dictionary<int, nint> controllers, ref int activeInstanceId)
        {
            if (sdl.IsGameController(deviceIndex) == SdlBool.False)
                return -1;

            GameController* ctrl = sdl.GameControllerOpen(deviceIndex);
            if (ctrl == null)
                return -1;

            Joystick* joy = sdl.GameControllerGetJoystick(ctrl);
            int instanceId = joy != null ? sdl.JoystickInstanceID(joy) : deviceIndex;

            if (controllers.ContainsKey(instanceId))
            {
                try { sdl.GameControllerClose(ctrl); } catch { }
                return instanceId;
            }

            controllers[instanceId] = (nint)ctrl;
            if (activeInstanceId < 0)
                activeInstanceId = instanceId;

            try
            {
                var type = sdl.GameControllerGetType(ctrl);
                string? name = sdl.GameControllerNameS(ctrl);
                if (ControllerPromptMap.DetectGlyphStyleFromName(name, type.ToString()) == ControllerGlyphStyle.PlayStation)
                {
                    sdl.GameControllerSetLED(ctrl, _ledR, _ledG, _ledB);
                }
            }
            catch { }

            return instanceId;
        }

        private void PublishActiveControllerStatus(Sdl sdl, Dictionary<int, nint> controllers, int activeInstanceId)
        {
            if (activeInstanceId >= 0 && controllers.TryGetValue(activeInstanceId, out nint ptr) && ptr != 0)
            {
                var ctrl = (GameController*)ptr;
                string? name = null;
                string? typeName = null;
                try { name = sdl.GameControllerNameS(ctrl); } catch { }
                try { typeName = sdl.GameControllerGetType(ctrl).ToString(); } catch { }

                string displayName = string.IsNullOrWhiteSpace(name) ? "Game Controller" : name.Trim();
                var glyphStyle = ControllerPromptMap.DetectGlyphStyleFromName(displayName, typeName);
                RaiseStatus(true, displayName, glyphStyle);
                return;
            }

            RaiseStatus(false, "Keyboard Mode", ControllerGlyphStyle.Keyboard);
        }

        private void RaiseStatus(bool isConnected, string displayName, ControllerGlyphStyle glyphStyle)
        {
            try
            {
                ControllerStatusChanged?.Invoke(isConnected, displayName, glyphStyle);
            }
            catch { }
        }

        private static int FirstKeyOrMinusOne(Dictionary<int, nint> map)
        {
            foreach (int key in map.Keys)
                return key;
            return -1;
        }

        private static class NativeMessagePump
        {
            private const uint PM_REMOVE = 0x0001;

            [StructLayout(LayoutKind.Sequential)]
            private struct POINT
            {
                public int X;
                public int Y;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct MSG
            {
                public nint hwnd;
                public uint message;
                public nuint wParam;
                public nint lParam;
                public uint time;
                public POINT pt;
                public uint lPrivate;
            }

            [DllImport("user32.dll")]
            private static extern bool PeekMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

            [DllImport("user32.dll")]
            private static extern bool TranslateMessage(ref MSG lpMsg);

            [DllImport("user32.dll")]
            private static extern nint DispatchMessageW(ref MSG lpMsg);

            public static void PumpCurrentThread()
            {
                int count = 0;
                while (count++ < 32 && PeekMessageW(out var msg, nint.Zero, 0, 0, PM_REMOVE))
                {
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
            }
        }

        private static class NativeXInput
        {
            private static int _provider = 0; // 0=unprobed, 1=xinput1_4, 2=xinput1_3, 3=xinput9_1_0, -1=unavailable

            [StructLayout(LayoutKind.Sequential)]
            private struct XInputGamepad
            {
                public ushort wButtons;
                public byte bLeftTrigger;
                public byte bRightTrigger;
                public short sThumbLX;
                public short sThumbLY;
                public short sThumbRX;
                public short sThumbRY;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct XInputState
            {
                public uint dwPacketNumber;
                public XInputGamepad Gamepad;
            }

            [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
            private static extern uint XInputGetState14(uint dwUserIndex, out XInputState pState);

            [DllImport("xinput1_3.dll", EntryPoint = "XInputGetState")]
            private static extern uint XInputGetState13(uint dwUserIndex, out XInputState pState);

            [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
            private static extern uint XInputGetState910(uint dwUserIndex, out XInputState pState);

            public static bool TryGetState(out ushort buttons, out short lx, out short ly, out short rx, out short ry, out byte lt, out byte rt, out int slotIndex)
            {
                buttons = 0;
                lx = 0;
                ly = 0;
                rx = 0;
                ry = 0;
                lt = 0;
                rt = 0;
                slotIndex = -1;

                if (_provider == -1)
                    return false;

                for (uint i = 0; i < 4; i++)
                {
                    if (TryCallGetState(i, out var state) == 0)
                    {
                        buttons = state.Gamepad.wButtons;
                        lx = state.Gamepad.sThumbLX;
                        ly = state.Gamepad.sThumbLY;
                        rx = state.Gamepad.sThumbRX;
                        ry = state.Gamepad.sThumbRY;
                        lt = state.Gamepad.bLeftTrigger;
                        rt = state.Gamepad.bRightTrigger;
                        slotIndex = (int)i;
                        return true;
                    }
                }

                return false;
            }

            private static uint TryCallGetState(uint index, out XInputState state)
            {
                state = default;
                if (_provider == 0 || _provider == 1)
                {
                    try { uint r = XInputGetState14(index, out state); _provider = 1; return r; }
                    catch (DllNotFoundException) { }
                    catch (EntryPointNotFoundException) { }
                }
                if (_provider == 0 || _provider == 2)
                {
                    try { uint r = XInputGetState13(index, out state); _provider = 2; return r; }
                    catch (DllNotFoundException) { }
                    catch (EntryPointNotFoundException) { }
                }
                if (_provider == 0 || _provider == 3)
                {
                    try { uint r = XInputGetState910(index, out state); _provider = 3; return r; }
                    catch (DllNotFoundException) { }
                    catch (EntryPointNotFoundException) { }
                }

                _provider = -1;
                return 1167;
            }
        }
    }
}
