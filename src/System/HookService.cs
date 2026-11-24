using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using MarginDesktop.Contracts;

namespace MarginDesktop.WinSystem
{
    public sealed class HookService : IHookService
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;

        private const int WM_QUIT = 0x0012;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_MBUTTONDOWN = 0x0207;

        private const int VK_SPACE = 0x20;
        private const int VK_ESCAPE = 0x1B;
        private const int VK_BACK = 0x08;
        private const int VK_RETURN = 0x0D;
        private const int VK_INSERT = 0x2D;
        private const int VK_DELETE = 0x2E;
        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12;
        private const int VK_CAPITAL = 0x14;
        private const int VK_LSHIFT = 0xA0;
        private const int VK_RSHIFT = 0xA1;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;
        private const int VK_LMENU = 0xA4;
        private const int VK_RMENU = 0xA5;
        private const int VK_PROCESSKEY = 0xE5;
        private const int VK_PACKET = 0xE7;

        private const int LLMHF_INJECTED = 0x00000001;
        private const int LLKHF_INJECTED = 0x00000010;
        private const uint PM_NOREMOVE = 0x0000;

        private delegate IntPtr LowLevelHookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeMsg
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public NativePoint pt;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetMessage(out NativeMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool PeekMessage(out NativeMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref NativeMsg lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref NativeMsg lpMsg);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetDoubleClickTime();

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        private sealed class SyntheticScopeToken : IDisposable
        {
            private readonly HookService _owner;
            private int _disposed;

            public SyntheticScopeToken(HookService owner)
            {
                _owner = owner;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    Interlocked.Decrement(ref _owner._syntheticScopeDepth);
                }
            }
        }

        private sealed class MouseUpWorkItem
        {
            public HookService Owner;
            public PhysicalPoint Down;
            public PhysicalPoint Up;
            public bool IsMultiClick;
            public int Tick;
        }

        private sealed class PointerDownWorkItem
        {
            public HookService Owner;
            public PhysicalPoint Point;
        }

        // Rooted instance fields so GC NEVER collects unmanaged callback delegates!
        private readonly LowLevelHookProc _mouseProc;
        private readonly LowLevelHookProc _keyboardProc;
        private readonly object _lifecycleLock = new object();
        private readonly ManualResetEventSlim _pumpStartedEvent = new ManualResetEventSlim(false);

        private Thread _hookThread;
        private uint _hookThreadId;
        private IntPtr _mouseHook;
        private IntPtr _keyboardHook;
        private volatile bool _isRunning;
        private volatile bool _selectionHookEnabled = true;
        private volatile bool _tripleSpaceHookEnabled = true;
        private volatile int _tripleSpaceWindowMs = 650;
        private int _doubleClickTimeMs = 500;
        private int _syntheticScopeDepth;
        private bool _disposed;

        // Fast-path state mutated ONLY on the single dedicated hook thread (zero locks!)
        private bool _leftButtonDown;
        private int _downX;
        private int _downY;
        private int _lastUpTick;
        private int _lastUpX;
        private int _lastUpY;
        private int _clickStreak;

        private int _spaceCount;
        private bool _spaceKeyDownArmed;
        private int _firstSpaceTick;
        private int _lastSpaceTick;
        private int _tripleSpaceTriggerCount;
        private int _physicalActivitySeq;
        private bool _ctrlKeyDown;
        private bool _shiftKeyDown;
        private bool _altKeyDown;
        private IntPtr _lastEditKeystrokeHwnd;
        private int _lastEditKeystrokeTick;

        public int TripleSpaceTriggerCount
        {
            get { return Volatile.Read(ref _tripleSpaceTriggerCount); }
        }

        public int PhysicalActivitySequence
        {
            get { return Volatile.Read(ref _physicalActivitySeq); }
        }

        public bool HasRecentTypingWitness(IntPtr hwnd, int maxAgeMs = 60000)
        {
            if (hwnd == IntPtr.Zero) return false;
            IntPtr lastHwnd = _lastEditKeystrokeHwnd;
            if (lastHwnd != hwnd) return false;
            int dt = unchecked(Environment.TickCount - Volatile.Read(ref _lastEditKeystrokeTick));
            return dt >= -500 && dt <= Math.Max(1000, maxAgeMs);
        }

        public void RecordTypingWitnessForTesting(IntPtr hwnd)
        {
            _lastEditKeystrokeHwnd = hwnd;
            Volatile.Write(ref _lastEditKeystrokeTick, Environment.TickCount);
        }

        public void ClearTypingWitnessForTesting()
        {
            _lastEditKeystrokeHwnd = IntPtr.Zero;
            Volatile.Write(ref _lastEditKeystrokeTick, 0);
        }

        public event EventHandler<MouseSelectionCompletedEventArgs> MouseSelectionCompleted;
        public event EventHandler<PointerDownOutsideEventArgs> PointerPressed;
        public event EventHandler TripleSpaceTriggered;
        public event EventHandler EscapePressed;

        public HookService()
        {
            _mouseProc = MouseHookCallback;
            _keyboardProc = KeyboardHookCallback;
            try
            {
                uint dct = GetDoubleClickTime();
                if (dct >= 100 && dct <= 2000)
                {
                    _doubleClickTimeMs = (int)dct;
                }
            }
            catch
            {
            }
        }

        public bool IsRunning
        {
            get { return _isRunning; }
        }

        public bool SelectionHookEnabled
        {
            get { return _selectionHookEnabled; }
            set { _selectionHookEnabled = value; }
        }

        public bool TripleSpaceHookEnabled
        {
            get { return _tripleSpaceHookEnabled; }
            set { _tripleSpaceHookEnabled = value; }
        }

        public int TripleSpaceWindowMs
        {
            get { return _tripleSpaceWindowMs; }
            set { _tripleSpaceWindowMs = Math.Max(200, Math.Min(2000, value)); }
        }

        public void Start()
        {
            lock (_lifecycleLock)
            {
                if (_disposed || _isRunning)
                {
                    return;
                }
                _pumpStartedEvent.Reset();
                _hookThread = new Thread(HookPumpThreadMain);
                _hookThread.Name = "MarginDesktop.LLHookPump";
                _hookThread.IsBackground = true;
                _hookThread.Priority = ThreadPriority.AboveNormal;
                _hookThread.Start();
            }
            _pumpStartedEvent.Wait(1500);
        }

        public void Stop()
        {
            Thread threadToJoin = null;
            uint tid = 0;
            lock (_lifecycleLock)
            {
                if (!_isRunning && _hookThread == null)
                {
                    return;
                }
                tid = _hookThreadId;
                threadToJoin = _hookThread;
                _hookThread = null;
                _hookThreadId = 0;
                _isRunning = false;
            }

            if (tid != 0)
            {
                PostThreadMessage(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }
            if (threadToJoin != null && threadToJoin != Thread.CurrentThread)
            {
                threadToJoin.Join(1000);
            }
        }

        public IDisposable BeginSyntheticInputScope()
        {
            Interlocked.Increment(ref _syntheticScopeDepth);
            return new SyntheticScopeToken(this);
        }

        private void HookPumpThreadMain()
        {
            _hookThreadId = GetCurrentThreadId();
            NativeMsg initMsg;
            PeekMessage(out initMsg, IntPtr.Zero, 0, 0, PM_NOREMOVE);

            IntPtr moduleHandle = IntPtr.Zero;
            try
            {
                using (Process curProc = Process.GetCurrentProcess())
                using (ProcessModule curMod = curProc.MainModule)
                {
                    moduleHandle = GetModuleHandle(curMod.ModuleName);
                }
            }
            catch
            {
                moduleHandle = IntPtr.Zero;
            }

            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, moduleHandle, 0);
            _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, moduleHandle, 0);
            _isRunning = (_mouseHook != IntPtr.Zero || _keyboardHook != IntPtr.Zero);
            _pumpStartedEvent.Set();

            try
            {
                NativeMsg msg;
                int ret;
                while ((ret = GetMessage(out msg, IntPtr.Zero, 0, 0)) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            finally
            {
                _isRunning = false;
                if (_mouseHook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_mouseHook);
                    _mouseHook = IntPtr.Zero;
                }
                if (_keyboardHook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_keyboardHook);
                    _keyboardHook = IntPtr.Zero;
                }
                GC.KeepAlive(_mouseProc);
                GC.KeepAlive(_keyboardProc);
            }
        }

        // STRICT <0.05ms 240Hz-safe mouse callback:
        // Zero UIA, zero clipboard, zero locks, immediate CallNextHookEx on WM_MOUSEMOVE!
        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg != WM_MOUSEMOVE)
                {
                    if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN)
                    {
                        _spaceCount = 0;
                        _spaceKeyDownArmed = false;
                        int flags = Marshal.ReadInt32(lParam, 12);
                        if ((flags & LLMHF_INJECTED) == 0 && Volatile.Read(ref _syntheticScopeDepth) == 0)
                        {
                            Interlocked.Increment(ref _physicalActivitySeq);
                            int x = Marshal.ReadInt32(lParam, 0);
                            int y = Marshal.ReadInt32(lParam, 4);
                            if (msg == WM_LBUTTONDOWN)
                            {
                                _leftButtonDown = true;
                                _downX = x;
                                _downY = y;
                            }
                            if (PointerPressed != null)
                            {
                                var pItem = new PointerDownWorkItem { Owner = this, Point = new PhysicalPoint(x, y) };
                                ThreadPool.UnsafeQueueUserWorkItem(DispatchPointerDownCallback, pItem);
                            }
                        }
                    }
                    else if (msg == WM_LBUTTONUP)
                    {
                        int flags = Marshal.ReadInt32(lParam, 12);
                        if (_leftButtonDown && (flags & LLMHF_INJECTED) == 0 && Volatile.Read(ref _syntheticScopeDepth) == 0)
                        {
                            _leftButtonDown = false;
                            if (_selectionHookEnabled && MouseSelectionCompleted != null)
                            {
                                int upX = Marshal.ReadInt32(lParam, 0);
                                int upY = Marshal.ReadInt32(lParam, 4);
                                int tick = Marshal.ReadInt32(lParam, 16);

                                int dxDrag = Math.Abs(upX - _downX);
                                int dyDrag = Math.Abs(upY - _downY);
                                bool isDrag = dxDrag >= 5 || dyDrag >= 5;

                                bool nearPrevUp = Math.Abs(upX - _lastUpX) <= 6 && Math.Abs(upY - _lastUpY) <= 6;
                                int dtUp = unchecked(tick - _lastUpTick);
                                if (!isDrag && nearPrevUp && dtUp >= 0 && dtUp <= _doubleClickTimeMs)
                                {
                                    _clickStreak++;
                                }
                                else
                                {
                                    _clickStreak = 1;
                                }
                                _lastUpTick = tick;
                                _lastUpX = upX;
                                _lastUpY = upY;

                                bool isMultiClick = _clickStreak >= 2;
                                if (isDrag || isMultiClick)
                                {
                                    var item = new MouseUpWorkItem
                                    {
                                        Owner = this,
                                        Down = new PhysicalPoint(_downX, _downY),
                                        Up = new PhysicalPoint(upX, upY),
                                        IsMultiClick = isMultiClick,
                                        Tick = tick
                                    };
                                    ThreadPool.UnsafeQueueUserWorkItem(DispatchMouseSelectionCallback, item);
                                }
                            }
                        }
                        else
                        {
                            _leftButtonDown = false;
                        }
                    }
                }
            }
            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        // STRICT <0.05ms keyboard callback:
        // Tracks 3x physical VK_SPACE taps (requiring keydown+keyup per tap so holding Space never triggers),
        // ignores Chinese IME composition VKs (VK_PROCESSKEY / VK_PACKET / VK_IME_*), and never swallows keys!
        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int flags = Marshal.ReadInt32(lParam, 8);
                if ((flags & LLKHF_INJECTED) == 0 && Volatile.Read(ref _syntheticScopeDepth) == 0)
                {
                    int msg = wParam.ToInt32();
                    int vk = Marshal.ReadInt32(lParam, 0);
                    int tick = Marshal.ReadInt32(lParam, 12);

                    bool isDown = (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN);
                    bool isUp = (msg == WM_KEYUP || msg == WM_SYSKEYUP);
                    UpdateModifierKeyTracking(vk, isDown, isUp);

                    if (isDown)
                    {
                        if (vk == VK_ESCAPE)
                        {
                            Interlocked.Increment(ref _physicalActivitySeq);
                            if (EscapePressed != null)
                            {
                                ThreadPool.UnsafeQueueUserWorkItem(DispatchEscapePressedCallback, this);
                            }
                        }
                        else if (vk != VK_SPACE && !IsNonResettingModifierOrImeKey(vk))
                        {
                            Interlocked.Increment(ref _physicalActivitySeq);
                        }

                        if (IsEditOrImeWitnessKey(vk, _ctrlKeyDown, _shiftKeyDown, _altKeyDown))
                        {
                            IntPtr fg = GetForegroundWindow();
                            if (fg != IntPtr.Zero)
                            {
                                _lastEditKeystrokeHwnd = fg;
                                Volatile.Write(ref _lastEditKeystrokeTick, Environment.TickCount);
                            }
                        }
                    }

                    if (_tripleSpaceHookEnabled)
                    {
                        ProcessPhysicalKeyForTripleSpace(msg, vk, tick);
                    }
                }
            }
            return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        public void SimulatePhysicalKeyForTesting(int msg, int vk, int tick)
        {
            if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
            {
                if (vk == VK_ESCAPE)
                {
                    Interlocked.Increment(ref _physicalActivitySeq);
                    if (EscapePressed != null)
                    {
                        DispatchEscapePressedCallback(this);
                    }
                }
                else if (vk != VK_SPACE && !IsNonResettingModifierOrImeKey(vk))
                {
                    Interlocked.Increment(ref _physicalActivitySeq);
                }
            }
            if (_tripleSpaceHookEnabled)
            {
                ProcessPhysicalKeyForTripleSpace(msg, vk, tick);
            }
        }

        public void SimulateMouseDownForTesting(int x, int y)
        {
            _spaceCount = 0;
            _spaceKeyDownArmed = false;
            Interlocked.Increment(ref _physicalActivitySeq);
            if (PointerPressed != null)
            {
                DispatchPointerDownCallback(new PointerDownWorkItem { Owner = this, Point = new PhysicalPoint(x, y) });
            }
        }

        private void ProcessPhysicalKeyForTripleSpace(int msg, int vk, int tick)
        {
            if (vk == VK_SPACE)
            {
                if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                {
                    if (!_spaceKeyDownArmed)
                    {
                        _spaceKeyDownArmed = true;
                    }
                }
                else if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
                {
                    if (!_spaceKeyDownArmed)
                    {
                        return;
                    }
                    _spaceKeyDownArmed = false;

                    int rawWin = _tripleSpaceWindowMs;
                    int maxInterTapMs = Math.Max(600, Math.Min(950, rawWin));
                    int maxTotalSpanMs = Math.Max(1400, rawWin * 2);

                    int dtPrev = unchecked(tick - _lastSpaceTick);
                    int dtFirst = unchecked(tick - _firstSpaceTick);

                    if (_spaceCount <= 0 || dtPrev < 0 || dtPrev > maxInterTapMs || dtFirst < 0 || dtFirst > maxTotalSpanMs)
                    {
                        _spaceCount = 1;
                        _firstSpaceTick = tick;
                        _lastSpaceTick = tick;
                    }
                    else
                    {
                        _spaceCount++;
                        _lastSpaceTick = tick;
                        if (_spaceCount >= 3)
                        {
                            _spaceCount = 0;
                            Interlocked.Increment(ref _tripleSpaceTriggerCount);
                            if (TripleSpaceTriggered != null)
                            {
                                ThreadPool.UnsafeQueueUserWorkItem(DispatchTripleSpaceCallback, this);
                            }
                        }
                    }
                }
                return;
            }

            if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
            {
                if (!IsNonResettingModifierOrImeKey(vk))
                {
                    _spaceCount = 0;
                    _spaceKeyDownArmed = false;
                }
            }
        }

        private void UpdateModifierKeyTracking(int vk, bool isDown, bool isUp)
        {
            if (!isDown && !isUp) return;
            if (vk == VK_CONTROL || vk == VK_LCONTROL || vk == VK_RCONTROL)
            {
                _ctrlKeyDown = isDown;
            }
            else if (vk == VK_SHIFT || vk == VK_LSHIFT || vk == VK_RSHIFT)
            {
                _shiftKeyDown = isDown;
            }
            else if (vk == VK_MENU || vk == VK_LMENU || vk == VK_RMENU)
            {
                _altKeyDown = isDown;
            }
        }

        // First-principles Positive Typing & IME Witness classifier (<0.001ms, zero allocations):
        // Returns true ONLY for physical text-authoring keys, CJK IME composition (VK_PROCESSKEY / VK_PACKET),
        // Backspace/Delete/Enter, or paste/edit chords (Ctrl+V/X/Z, Shift+Insert).
        // Returns false for Spacebar, Escape, arrows, PageUp/Down, F-keys, media keys, and non-edit shortcuts (Ctrl+C/F/S/O)!
        public static bool IsEditOrImeWitnessKey(int vk, bool ctrlHeld, bool shiftHeld, bool altHeld)
        {
            if (altHeld) return false;
            if (ctrlHeld)
            {
                return vk == 0x56 /* V */ || vk == 0x58 /* X */ || vk == 0x5A /* Z */;
            }
            if (shiftHeld && vk == VK_INSERT)
            {
                return true;
            }
            if (vk == VK_PROCESSKEY || vk == VK_PACKET)
            {
                return true;
            }
            if (vk == VK_BACK || vk == VK_DELETE || vk == VK_RETURN)
            {
                return true;
            }
            if ((vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A))
            {
                return true;
            }
            if (vk >= 0x60 && vk <= 0x6F)
            {
                return true;
            }
            if ((vk >= 0xBA && vk <= 0xC0) || (vk >= 0xDB && vk <= 0xDF) || vk == 0xE2)
            {
                return true;
            }
            return false;
        }

        private static bool IsNonResettingModifierOrImeKey(int vk)
        {
            if (vk == VK_SHIFT || vk == VK_LSHIFT || vk == VK_RSHIFT ||
                vk == VK_CONTROL || vk == VK_LCONTROL || vk == VK_RCONTROL ||
                vk == VK_CAPITAL || vk == VK_PROCESSKEY || vk == VK_PACKET)
            {
                return true;
            }
            // IME mode / conversion virtual keys (VK_KANA 0x15 .. VK_MODECHANGE 0x1F)
            if (vk >= 0x15 && vk <= 0x1F)
            {
                return true;
            }
            return false;
        }

        private static void DispatchMouseSelectionCallback(object state)
        {
            var item = (MouseUpWorkItem)state;
            var handler = item.Owner.MouseSelectionCompleted;
            if (handler != null)
            {
                try
                {
                    handler(item.Owner, new MouseSelectionCompletedEventArgs(item.Down, item.Up, item.IsMultiClick, item.Tick));
                }
                catch { }
            }
        }

        private static void DispatchPointerDownCallback(object state)
        {
            var item = (PointerDownWorkItem)state;
            var handler = item.Owner.PointerPressed;
            if (handler != null)
            {
                try
                {
                    handler(item.Owner, new PointerDownOutsideEventArgs(item.Point));
                }
                catch { }
            }
        }

        private static void DispatchTripleSpaceCallback(object state)
        {
            var owner = (HookService)state;
            var handler = owner.TripleSpaceTriggered;
            if (handler != null)
            {
                try { handler(owner, EventArgs.Empty); } catch { }
            }
        }

        private static void DispatchEscapePressedCallback(object state)
        {
            var owner = (HookService)state;
            var handler = owner.EscapePressed;
            if (handler != null)
            {
                try { handler(owner, EventArgs.Empty); } catch { }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            _pumpStartedEvent.Dispose();
        }
    }
}
