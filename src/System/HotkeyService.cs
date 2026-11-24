using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using MarginDesktop.Contracts;

namespace MarginDesktop.WinSystem
{
    public sealed class HotkeyService : IHotkeyService
    {
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;
        private const uint MOD_WIN = 0x0008;
        private const uint MOD_NOREPEAT = 0x4000;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out NativePoint lpPoint);

        private sealed class SlotBinding
        {
            public HotkeySlot Slot;
            public string GestureText;
            public uint Modifiers;
            public uint VirtualKey;
            public bool Configured;
            public bool CurrentlyRegistered;
        }

        private readonly Dictionary<HotkeySlot, SlotBinding> _bindings = new Dictionary<HotkeySlot, SlotBinding>();
        private HwndSource _hwndSource;
        private bool _browserYieldSuspended;
        private bool _disposed;

        public event EventHandler<HotkeyTriggeredEventArgs> HotkeyTriggered;

        public HotkeyService()
        {
            var parameters = new HwndSourceParameters("MarginDesktop.HotkeySink");
            parameters.ParentWindow = new IntPtr(-3); // HWND_MESSAGE (message-only window)
            parameters.WindowStyle = 0;
            _hwndSource = new HwndSource(parameters);
            _hwndSource.AddHook(WndProc);
        }

        public static bool TryParseGesture(string gestureText, out uint modifiers, out uint virtualKey)
        {
            modifiers = 0;
            virtualKey = 0;
            if (string.IsNullOrWhiteSpace(gestureText))
            {
                return false;
            }
            string trimmed = gestureText.Trim();
            if (string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "off", StringComparison.OrdinalIgnoreCase) ||
                trimmed == "关闭" || trimmed == "关闭快捷键")
            {
                return false;
            }

            string[] tokens = trimmed.Split(new char[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tokens.Length; i++)
            {
                string tok = tokens[i].Trim();
                if (tok.Length == 0) continue;
                string upper = tok.ToUpperInvariant();

                if (upper == "CTRL" || upper == "CONTROL")
                {
                    modifiers |= MOD_CONTROL;
                }
                else if (upper == "ALT" || upper == "OPTION")
                {
                    modifiers |= MOD_ALT;
                }
                else if (upper == "SHIFT")
                {
                    modifiers |= MOD_SHIFT;
                }
                else if (upper == "WIN" || upper == "META" || upper == "SUPER")
                {
                    modifiers |= MOD_WIN;
                }
                else if (upper.Length == 1 && ((upper[0] >= 'A' && upper[0] <= 'Z') || (upper[0] >= '0' && upper[0] <= '9')))
                {
                    virtualKey = upper[0];
                }
                else if (upper.StartsWith("F", StringComparison.Ordinal) && upper.Length >= 2 && upper.Length <= 3)
                {
                    int fNum;
                    if (int.TryParse(upper.Substring(1), out fNum) && fNum >= 1 && fNum <= 12)
                    {
                        virtualKey = (uint)(0x70 + (fNum - 1));
                    }
                }
                else if (upper == "SPACE")
                {
                    virtualKey = 0x20;
                }
                else if (upper == "OEM3" || upper == "`" || upper == "~")
                {
                    virtualKey = 0xC0;
                }
            }

            return modifiers != 0 && virtualKey != 0;
        }

        public bool RegisterOrUpdate(HotkeySlot slot, string gestureText, out string errorMessage)
        {
            errorMessage = string.Empty;
            if (_disposed || _hwndSource == null)
            {
                errorMessage = "快捷键服务已释放。";
                return false;
            }

            Unregister(slot);

            if (string.IsNullOrWhiteSpace(gestureText) ||
                string.Equals(gestureText.Trim(), "none", StringComparison.OrdinalIgnoreCase) ||
                gestureText.Trim().StartsWith("关闭", StringComparison.Ordinal))
            {
                return true;
            }

            uint mods;
            uint vk;
            if (!TryParseGesture(gestureText, out mods, out vk))
            {
                errorMessage = string.Format("不支持的快捷键格式：{0}", gestureText);
                return false;
            }

            var binding = new SlotBinding
            {
                Slot = slot,
                GestureText = gestureText.Trim(),
                Modifiers = mods | MOD_NOREPEAT,
                VirtualKey = vk,
                Configured = true,
                CurrentlyRegistered = false
            };
            _bindings[slot] = binding;

            if (_browserYieldSuspended && IsSlotYieldedToBrowser(slot))
            {
                // Deferred registration until foreground leaves browser so browser's native Alt+D / Alt+I stays untouched
                return true;
            }

            bool ok = RegisterHotKey(_hwndSource.Handle, (int)slot, binding.Modifiers, binding.VirtualKey);
            binding.CurrentlyRegistered = ok;
            if (!ok)
            {
                errorMessage = string.Format("快捷键 {0} 已被其他程序占用。", binding.GestureText);
            }
            return ok;
        }

        public void Unregister(HotkeySlot slot)
        {
            SlotBinding existing;
            if (_bindings.TryGetValue(slot, out existing))
            {
                if (existing.CurrentlyRegistered && _hwndSource != null && _hwndSource.Handle != IntPtr.Zero)
                {
                    UnregisterHotKey(_hwndSource.Handle, (int)slot);
                    existing.CurrentlyRegistered = false;
                }
                _bindings.Remove(slot);
            }
        }

        // Dynamically releases Alt+D & Alt+I while Chrome/Edge is foreground so browser's native Alt+D address bar works cleanly!
        // Alt+S and Ctrl+Alt+T remain active everywhere!
        public void SetBrowserYieldSuspended(bool browserForeground)
        {
            if (_disposed || _hwndSource == null || _browserYieldSuspended == browserForeground)
            {
                return;
            }
            _browserYieldSuspended = browserForeground;

            HotkeySlot[] yieldableSlots = new HotkeySlot[] { HotkeySlot.DirectSelection, HotkeySlot.InputQuickTranslate };
            for (int i = 0; i < yieldableSlots.Length; i++)
            {
                SlotBinding b;
                if (!_bindings.TryGetValue(yieldableSlots[i], out b) || !b.Configured)
                {
                    continue;
                }

                if (browserForeground)
                {
                    if (b.CurrentlyRegistered)
                    {
                        UnregisterHotKey(_hwndSource.Handle, (int)b.Slot);
                        b.CurrentlyRegistered = false;
                    }
                }
                else
                {
                    if (!b.CurrentlyRegistered)
                    {
                        b.CurrentlyRegistered = RegisterHotKey(_hwndSource.Handle, (int)b.Slot, b.Modifiers, b.VirtualKey);
                    }
                }
            }
        }

        private static bool IsSlotYieldedToBrowser(HotkeySlot slot)
        {
            return slot == HotkeySlot.DirectSelection || slot == HotkeySlot.InputQuickTranslate;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id >= 1 && id <= 4)
                {
                    handled = true;
                    NativePoint pt;
                    GetCursorPos(out pt);
                    var handler = HotkeyTriggered;
                    if (handler != null)
                    {
                        try
                        {
                            handler(this, new HotkeyTriggeredEventArgs((HotkeySlot)id, new PhysicalPoint(pt.X, pt.Y)));
                        }
                        catch { }
                    }
                }
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_hwndSource != null)
            {
                foreach (var kv in _bindings)
                {
                    if (kv.Value.CurrentlyRegistered && _hwndSource.Handle != IntPtr.Zero)
                    {
                        try { UnregisterHotKey(_hwndSource.Handle, (int)kv.Key); } catch { }
                    }
                }
                _bindings.Clear();
                _hwndSource.RemoveHook(WndProc);
                _hwndSource.Dispose();
                _hwndSource = null;
            }
        }
    }
}
