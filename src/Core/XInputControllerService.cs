using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace GameOS.Core
{
    public class ControllerEventArgs : EventArgs
    {
        public string Type { get; set; } // "connected", "disconnected", "action"
        public string Action { get; set; } // "left", "right", "up", "down", "confirm", "back", "options", "search", "settings", "fullscreen", "lb", "rb"
        public int ControllerIndex { get; set; }
        public string Backend { get; set; } // "XInput" | "WinMM"
    }

    /// <summary>
    /// Dual-backend native Windows controller engine:
    /// 1) XInput (xinput1_4 -> xinput1_3 -> xinput9_1_0) for Xbox 360 / One / Series / PowerA controllers.
    /// 2) WinMM (joyGetPosEx) for DirectInput / ShanWan / generic USB gamepads.
    /// </summary>
    public class XInputControllerService : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct XINPUT_GAMEPAD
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
        public struct XINPUT_STATE
        {
            public uint dwPacketNumber;
            public XINPUT_GAMEPAD Gamepad;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct XINPUT_VIBRATION
        {
            public ushort wLeftMotorSpeed;
            public ushort wRightMotorSpeed;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JOYINFOEX
        {
            public uint dwSize;
            public uint dwFlags;
            public uint dwXpos;
            public uint dwYpos;
            public uint dwZpos;
            public uint dwRpos;
            public uint dwUpos;
            public uint dwVpos;
            public uint dwButtons;
            public uint dwButtonNumber;
            public uint dwPOV;
            public uint dwReserved1;
            public uint dwReserved2;
        }

        private const int ERROR_SUCCESS = 0;
        private const uint JOYERR_NOERROR = 0;
        private const uint JOY_RETURNALL = 0x000000FF;
        private const uint JOY_POVCENTERED = 0xFFFF;

        private const ushort DPAD_UP = 0x0001;
        private const ushort DPAD_DOWN = 0x0002;
        private const ushort DPAD_LEFT = 0x0004;
        private const ushort DPAD_RIGHT = 0x0008;
        private const ushort BTN_START = 0x0010;
        private const ushort BTN_BACK = 0x0020;
        private const ushort BTN_LB = 0x0100;
        private const ushort BTN_RB = 0x0200;
        private const ushort BTN_A = 0x1000;
        private const ushort BTN_B = 0x2000;
        private const ushort BTN_X = 0x4000;
        private const ushort BTN_Y = 0x8000;

        private const short STICK_DEADZONE = 13500;
        private const uint WINMM_LOW = 18000;
        private const uint WINMM_HIGH = 47500;

        private static class XInput14
        {
            [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
            public static extern int GetState(int dwUserIndex, ref XINPUT_STATE pState);
            [DllImport("xinput1_4.dll", EntryPoint = "XInputSetState")]
            public static extern int SetState(int dwUserIndex, ref XINPUT_VIBRATION pVibration);
        }

        private static class XInput13
        {
            [DllImport("xinput1_3.dll", EntryPoint = "XInputGetState")]
            public static extern int GetState(int dwUserIndex, ref XINPUT_STATE pState);
            [DllImport("xinput1_3.dll", EntryPoint = "XInputSetState")]
            public static extern int SetState(int dwUserIndex, ref XINPUT_VIBRATION pVibration);
        }

        private static class XInput910
        {
            [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
            public static extern int GetState(int dwUserIndex, ref XINPUT_STATE pState);
            [DllImport("xinput9_1_0.dll", EntryPoint = "XInputSetState")]
            public static extern int SetState(int dwUserIndex, ref XINPUT_VIBRATION pVibration);
        }

        private static class WinMM
        {
            [DllImport("winmm.dll")]
            public static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);
        }

        private int _xinputBackend = 0; // 0=1_4, 1=1_3, 2=9_1_0
        private CancellationTokenSource _cts;
        private Thread _pollThread;

        private readonly bool[] _xConnected = new bool[4];
        private readonly bool[] _wConnected = new bool[4];
        private ushort _prevXButtons = 0;
        private uint _prevWButtons = 0;
        private string _heldDir = null;
        private DateTime _dirPressedAt = DateTime.MinValue;
        private DateTime _lastDirRepeat = DateTime.MinValue;

        public bool IsAnyConnected
        {
            get
            {
                for (int i = 0; i < 4; i++)
                {
                    if (_xConnected[i] || _wConnected[i]) return true;
                }
                return false;
            }
        }

        public event EventHandler<ControllerEventArgs> ControllerEvent;

        public void Start()
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            _pollThread = new Thread(() => PollLoop(_cts.Token))
            {
                IsBackground = true,
                Name = "GameOS-Controller"
            };
            _pollThread.Start();
            AppLogger.Info("Controller service started (XInput + WinMM DirectInput).");
        }

        public void PulseVibration(int userIndex = 0, ushort leftMotor = 18000, ushort rightMotor = 12000, int durationMs = 95)
        {
            if (userIndex < 0 || userIndex > 3 || !_xConnected[userIndex]) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var vib = new XINPUT_VIBRATION { wLeftMotorSpeed = leftMotor, wRightMotorSpeed = rightMotor };
                    TrySetXState(userIndex, ref vib);
                    Thread.Sleep(durationMs);
                    var stop = new XINPUT_VIBRATION { wLeftMotorSpeed = 0, wRightMotorSpeed = 0 };
                    TrySetXState(userIndex, ref stop);
                }
                catch { }
            });
        }

        private int TryGetXState(int idx, ref XINPUT_STATE state)
        {
            for (int attempt = _xinputBackend; attempt <= 2; attempt++)
            {
                try
                {
                    int r = attempt == 0 ? XInput14.GetState(idx, ref state)
                          : attempt == 1 ? XInput13.GetState(idx, ref state)
                          : XInput910.GetState(idx, ref state);
                    _xinputBackend = attempt;
                    return r;
                }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                catch { }
            }
            return 1167;
        }

        private void TrySetXState(int idx, ref XINPUT_VIBRATION vib)
        {
            try
            {
                if (_xinputBackend == 0) XInput14.SetState(idx, ref vib);
                else if (_xinputBackend == 1) XInput13.SetState(idx, ref vib);
                else XInput910.SetState(idx, ref vib);
            }
            catch { }
        }

        private void PollLoop(CancellationToken token)
        {
            int tick = 0;

            while (!token.IsCancellationRequested)
            {
                try
                {
                    bool scanDisconnected = (tick++ % 8) == 0; // ~130ms hot-plug responsiveness
                    int activeX = -1;
                    XINPUT_STATE activeXState = new XINPUT_STATE();

                    for (int i = 0; i < 4; i++)
                    {
                        if (!_xConnected[i] && !scanDisconnected) continue;
                        var st = new XINPUT_STATE();
                        bool conn = TryGetXState(i, ref st) == ERROR_SUCCESS;

                        if (conn && !_xConnected[i])
                        {
                            _xConnected[i] = true;
                            AppLogger.Info("XInput controller connected on slot " + i);
                            Raise("connected", null, i, "XInput");
                        }
                        else if (!conn && _xConnected[i])
                        {
                            _xConnected[i] = false;
                            AppLogger.Info("XInput controller disconnected on slot " + i);
                            Raise("disconnected", null, i, "XInput");
                        }

                        if (conn && activeX == -1)
                        {
                            activeX = i;
                            activeXState = st;
                        }
                    }

                    if (activeX >= 0)
                    {
                        ProcessXInput(activeX, activeXState.Gamepad);
                    }
                    else
                    {
                        _prevXButtons = 0;

                        // WinMM / DirectInput fallback (handles ShanWan 2563:0575 & generic USB pads!)
                        int activeW = -1;
                        JOYINFOEX activeWState = new JOYINFOEX();

                        for (uint i = 0; i < 4; i++)
                        {
                            if (!_wConnected[i] && !scanDisconnected) continue;
                            var ji = new JOYINFOEX();
                            ji.dwSize = (uint)Marshal.SizeOf(typeof(JOYINFOEX));
                            ji.dwFlags = JOY_RETURNALL;
                            bool conn = WinMM.joyGetPosEx(i, ref ji) == JOYERR_NOERROR;

                            if (conn && !_wConnected[i])
                            {
                                _wConnected[i] = true;
                                AppLogger.Info("WinMM/DirectInput controller connected on slot " + i);
                                Raise("connected", null, (int)i, "WinMM");
                            }
                            else if (!conn && _wConnected[i])
                            {
                                _wConnected[i] = false;
                                AppLogger.Info("WinMM/DirectInput controller disconnected on slot " + i);
                                Raise("disconnected", null, (int)i, "WinMM");
                            }

                            if (conn && activeW == -1)
                            {
                                activeW = (int)i;
                                activeWState = ji;
                            }
                        }

                        if (activeW >= 0)
                        {
                            ProcessWinMM(activeW, activeWState);
                        }
                        else
                        {
                            _prevWButtons = 0;
                            _heldDir = null;
                        }
                    }
                }
                catch { }

                Thread.Sleep(16);
            }
        }

        private void ProcessXInput(int idx, XINPUT_GAMEPAD pad)
        {
            ushort buttons = pad.wButtons;
            ushort pressed = (ushort)(buttons & ~_prevXButtons);
            _prevXButtons = buttons;

            if ((pressed & BTN_A) != 0) Raise("action", "confirm", idx, "XInput");
            if ((pressed & BTN_B) != 0) Raise("action", "back", idx, "XInput");
            if ((pressed & BTN_X) != 0) Raise("action", "options", idx, "XInput");
            if ((pressed & BTN_Y) != 0) Raise("action", "search", idx, "XInput");
            if ((pressed & BTN_START) != 0) Raise("action", "settings", idx, "XInput");
            if ((pressed & BTN_BACK) != 0) Raise("action", "fullscreen", idx, "XInput");
            if ((pressed & BTN_LB) != 0) Raise("action", "lb", idx, "XInput");
            if ((pressed & BTN_RB) != 0) Raise("action", "rb", idx, "XInput");

            string dir = null;
            if ((buttons & DPAD_LEFT) != 0 || pad.sThumbLX < -STICK_DEADZONE || pad.sThumbRX < -STICK_DEADZONE) dir = "left";
            else if ((buttons & DPAD_RIGHT) != 0 || pad.sThumbLX > STICK_DEADZONE || pad.sThumbRX > STICK_DEADZONE) dir = "right";
            else if ((buttons & DPAD_UP) != 0 || pad.sThumbLY > STICK_DEADZONE || pad.sThumbRY > STICK_DEADZONE) dir = "up";
            else if ((buttons & DPAD_DOWN) != 0 || pad.sThumbLY < -STICK_DEADZONE || pad.sThumbRY < -STICK_DEADZONE) dir = "down";

            HandleDirRepeat(dir, idx, "XInput");
        }

        private void ProcessWinMM(int idx, JOYINFOEX ji)
        {
            uint buttons = ji.dwButtons;
            uint pressed = buttons & ~_prevWButtons;
            _prevWButtons = buttons;

            // Standard DirectInput / ShanWan mapping (bit 0=A/Cross/1, 1=B/Circle/2, 2=X/Square/3, 3=Y/Triangle/4, 4=LB, 5=RB, 8=Back, 9=Start)
            if ((pressed & (1u << 0)) != 0) Raise("action", "confirm", idx, "WinMM");
            if ((pressed & (1u << 1)) != 0) Raise("action", "back", idx, "WinMM");
            if ((pressed & (1u << 2)) != 0) Raise("action", "options", idx, "WinMM");
            if ((pressed & (1u << 3)) != 0) Raise("action", "search", idx, "WinMM");
            if ((pressed & (1u << 4)) != 0) Raise("action", "lb", idx, "WinMM");
            if ((pressed & (1u << 5)) != 0) Raise("action", "rb", idx, "WinMM");
            if ((pressed & (1u << 8)) != 0) Raise("action", "fullscreen", idx, "WinMM");
            if ((pressed & (1u << 9)) != 0) Raise("action", "settings", idx, "WinMM");

            string dir = null;
            if (ji.dwPOV != JOY_POVCENTERED && ji.dwPOV < 36000)
            {
                if (ji.dwPOV >= 22500 && ji.dwPOV <= 31500) dir = "left";
                else if (ji.dwPOV >= 4500 && ji.dwPOV <= 13500) dir = "right";
                else if (ji.dwPOV <= 4500 || ji.dwPOV >= 31500) dir = "up";
                else if (ji.dwPOV >= 13500 && ji.dwPOV <= 22500) dir = "down";
            }
            if (dir == null)
            {
                if (ji.dwXpos < WINMM_LOW) dir = "left";
                else if (ji.dwXpos > WINMM_HIGH) dir = "right";
                else if (ji.dwYpos < WINMM_LOW) dir = "up";
                else if (ji.dwYpos > WINMM_HIGH) dir = "down";
            }

            HandleDirRepeat(dir, idx, "WinMM");
        }

        private void HandleDirRepeat(string dir, int idx, string backend)
        {
            DateTime now = DateTime.UtcNow;
            if (dir != null)
            {
                if (dir != _heldDir)
                {
                    _heldDir = dir;
                    _dirPressedAt = now;
                    _lastDirRepeat = now;
                    Raise("action", dir, idx, backend);
                }
                else if ((now - _dirPressedAt).TotalMilliseconds >= 320 &&
                         (now - _lastDirRepeat).TotalMilliseconds >= 130)
                {
                    _lastDirRepeat = now;
                    Raise("action", dir, idx, backend);
                }
            }
            else
            {
                _heldDir = null;
            }
        }

        private void Raise(string type, string action, int idx, string backend)
        {
            var h = ControllerEvent;
            if (h != null)
            {
                h(this, new ControllerEventArgs
                {
                    Type = type,
                    Action = action,
                    ControllerIndex = idx,
                    Backend = backend
                });
            }
        }

        public void Dispose()
        {
            if (_cts != null)
            {
                _cts.Cancel();
                _cts = null;
            }
        }
    }
}
