using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using MarginDesktop.Contracts;
using MarginDesktop.Core;

namespace MarginDesktop.WinSystem
{
    public sealed class ForegroundGuard : IForegroundGuard
    {
        private const int GWL_STYLE = -16;
        private const uint WS_CAPTION = 0x00C00000;
        private const uint WS_MAXIMIZE = 0x01000000;
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MonitorInfo
        {
            public int cbSize;
            public NativeRect rcMonitor;
            public NativeRect rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

        [DllImport("user32.dll")]
        private static extern uint GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int pquns);

        private static readonly HashSet<string> DefaultBrowsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "chrome", "msedge", "brave", "vivaldi", "arc", "firefox", "opera", "zen"
        };

        private static readonly HashSet<string> DefaultTerminals = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "windowsterminal", "wt", "powershell", "pwsh", "cmd", "conhost", "wsl", "wslhost", "bash",
            "mintty", "wezterm", "wezterm-gui", "alacritty", "hyper", "tabby", "warp"
        };

        private static readonly HashSet<string> DefaultIdes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "code", "code - insiders", "antigravity", "cursor", "windsurf", "zed",
            "devenv", "idea64", "rider64", "pycharm64", "webstorm64", "goland64",
            "clion64", "rustrover64", "sublime_text", "notepad++", "nvim-qt"
        };

        private static readonly HashSet<string> DefaultPasswordManagers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "1password", "bitwarden", "keepass", "keepassxc", "enpass", "dashlane", "roboform"
        };

        private static readonly HashSet<string> DesktopShellClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"
        };

        private static readonly HashSet<string> TerminalWindowClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ConsoleWindowClass", "CASCADIA_HOSTING_WINDOW_CLASS", "mintty", "PuTTY", "VirtualConsoleClass"
        };

        private readonly Func<DesktopSettingsData> _settingsProvider;
        private readonly int _ownProcessId;

        public ForegroundGuard(Func<DesktopSettingsData> settingsProvider)
        {
            _settingsProvider = settingsProvider;
            _ownProcessId = Process.GetCurrentProcess().Id;
        }

        public static string NormalizeProcessStem(string rawProcessName)
        {
            if (string.IsNullOrWhiteSpace(rawProcessName))
            {
                return string.Empty;
            }
            string s = rawProcessName.Trim().Replace('\\', '/');
            int slash = s.LastIndexOf('/');
            if (slash >= 0)
            {
                s = s.Substring(slash + 1);
            }
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(0, s.Length - 4);
            }
            return s.Trim().ToLowerInvariant();
        }

        public bool IsYieldedBrowserProcess(string processName)
        {
            string stem = NormalizeProcessStem(processName);
            return stem.Length > 0 && DefaultBrowsers.Contains(stem);
        }

        public bool IsTerminalProcess(string processName)
        {
            string stem = NormalizeProcessStem(processName);
            return stem.Length > 0 && DefaultTerminals.Contains(stem);
        }

        public bool IsTerminalWindowClass(string windowClassName)
        {
            return !string.IsNullOrWhiteSpace(windowClassName) && TerminalWindowClasses.Contains(windowClassName.Trim());
        }

        public bool IsUnsafeForSyntheticInputChords(ForegroundAppSnapshot fg)
        {
            if (fg == null) return false;
            return IsTerminalProcess(fg.ProcessName) ||
                   IsTerminalWindowClass(fg.WindowClassName) ||
                   IsPasswordManagerProcess(fg.ProcessName);
        }

        public static bool IsIdeOrCodeEditorProcessStatic(string processName)
        {
            string stem = NormalizeProcessStem(processName);
            return stem.Length > 0 && DefaultIdes.Contains(stem);
        }

        public bool IsIdeOrCodeEditorProcess(string processName)
        {
            return IsIdeOrCodeEditorProcessStatic(processName);
        }

        public bool IsPasswordManagerProcess(string processName)
        {
            string stem = NormalizeProcessStem(processName);
            if (stem.Length == 0) return false;
            return DefaultPasswordManagers.Contains(stem) || stem.StartsWith("keepass", StringComparison.OrdinalIgnoreCase);
        }

        public bool IsTripleSpaceBlacklistedProcess(string processName)
        {
            if (IsTerminalProcess(processName) || IsPasswordManagerProcess(processName))
            {
                return true;
            }

            DesktopSettingsData settings = _settingsProvider != null ? _settingsProvider() : null;
            if (settings != null && settings.Boundaries != null && settings.Boundaries.CustomBlockedProcesses != null)
            {
                string stem = NormalizeProcessStem(processName);
                for (int i = 0; i < settings.Boundaries.CustomBlockedProcesses.Count; i++)
                {
                    if (NormalizeProcessStem(settings.Boundaries.CustomBlockedProcesses[i]) == stem)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public ForegroundAppSnapshot GetForegroundSnapshot()
        {
            var snap = new ForegroundAppSnapshot();
            IntPtr hwnd = GetForegroundWindow();
            snap.Hwnd = hwnd;
            if (hwnd == IntPtr.Zero)
            {
                return snap;
            }

            uint pid = 0;
            GetWindowThreadProcessId(hwnd, out pid);
            snap.ProcessId = (int)pid;
            snap.IsOwnWindow = (snap.ProcessId == _ownProcessId);

            var clsSb = new StringBuilder(128);
            if (GetClassName(hwnd, clsSb, clsSb.Capacity) > 0)
            {
                snap.WindowClassName = clsSb.ToString();
            }

            var titleSb = new StringBuilder(256);
            if (GetWindowText(hwnd, titleSb, titleSb.Capacity) > 0)
            {
                snap.WindowTitle = titleSb.ToString();
            }

            if (pid > 0)
            {
                try
                {
                    using (Process proc = Process.GetProcessById((int)pid))
                    {
                        snap.ProcessName = NormalizeProcessStem(proc.ProcessName);
                    }
                }
                catch
                {
                    snap.ProcessName = string.Empty;
                }
            }

            NativeRect wr;
            if (GetWindowRect(hwnd, out wr))
            {
                snap.WindowBounds = new PhysicalRect(wr.Left, wr.Top, wr.Right, wr.Bottom);
                snap.IsFullscreen = ClassifyIsFullscreen(hwnd, wr, snap.WindowClassName);
            }

            return snap;
        }

        public GuardEvaluation Evaluate(DesktopTriggerKind trigger, bool inspectFocusedPasswordControl)
        {
            ForegroundAppSnapshot fg = GetForegroundSnapshot();
            bool isPasswordField = false;
            if (inspectFocusedPasswordControl && !fg.IsOwnWindow &&
                (trigger == DesktopTriggerKind.InputTripleSpace || trigger == DesktopTriggerKind.InputHotkey || trigger == DesktopTriggerKind.SelectionToolbar))
            {
                isPasswordField = IsFocusedElementPasswordSafe();
            }
            DesktopSettingsData settings = _settingsProvider != null ? _settingsProvider() : null;
            return EvaluateSnapshot(trigger, fg, settings, isPasswordField);
        }

        // Pure deterministic evaluator for both live foreground evaluation and adversarial unit tests!
        public GuardEvaluation EvaluateSnapshot(
            DesktopTriggerKind trigger,
            ForegroundAppSnapshot fg,
            DesktopSettingsData settings,
            bool isPasswordControlFocused = false)
        {
            if (fg == null)
            {
                fg = new ForegroundAppSnapshot();
            }

            // Alt+S (RegionCaptureHotkey) and Ctrl+Alt+T (QuickWindowHotkey) stay ALWAYS ACTIVE everywhere!
            if (trigger == DesktopTriggerKind.RegionCaptureHotkey || trigger == DesktopTriggerKind.QuickWindowHotkey)
            {
                return GuardEvaluation.Allow(fg);
            }

            if (fg.IsOwnWindow)
            {
                return GuardEvaluation.Suppress(GuardSuppressionReason.OwnMarginWindow, fg);
            }

            bool browserAutoYield = settings == null || settings.Boundaries == null || settings.Boundaries.BrowserAutoYield;
            bool safetyBlacklist = settings == null || settings.Boundaries == null || settings.Boundaries.TripleSpaceSafetyBlacklist;

            // Feature enablement checks
            if (trigger == DesktopTriggerKind.SelectionToolbar)
            {
                if (settings != null && settings.Selection != null &&
                    (!settings.Selection.Enabled || string.Equals(settings.Selection.TriggerMode, "off", StringComparison.OrdinalIgnoreCase)))
                {
                    return GuardEvaluation.Suppress(GuardSuppressionReason.FeatureDisabled, fg);
                }
            }
            if (trigger == DesktopTriggerKind.InputTripleSpace)
            {
                if (settings != null && settings.Input != null && (!settings.Input.Enabled || !settings.Input.TripleSpaceTrigger))
                {
                    return GuardEvaluation.Suppress(GuardSuppressionReason.FeatureDisabled, fg);
                }
            }
            if (trigger == DesktopTriggerKind.InputHotkey)
            {
                if (settings != null && settings.Input != null && !settings.Input.Enabled)
                {
                    return GuardEvaluation.Suppress(GuardSuppressionReason.FeatureDisabled, fg);
                }
            }

            // 1. Browser Auto-Yield (default ON): yields passive selection toolbar, Alt+D, Triple-Space, and Alt+I to Browser Margin!
            if (browserAutoYield && IsYieldedBrowserProcess(fg.ProcessName))
            {
                return GuardEvaluation.Suppress(GuardSuppressionReason.BrowserAutoYield, fg);
            }

            // 2. Fullscreen game / exclusive borderless app check
            if (fg.IsFullscreen)
            {
                return GuardEvaluation.Suppress(GuardSuppressionReason.FullscreenAppOrGame, fg);
            }

            // 3. Password manager & UIA password control safety
            if (IsPasswordManagerProcess(fg.ProcessName))
            {
                return GuardEvaluation.Suppress(GuardSuppressionReason.PasswordManagerBlacklisted, fg);
            }
            if (isPasswordControlFocused)
            {
                return GuardEvaluation.Suppress(GuardSuppressionReason.PasswordFieldDetected, fg);
            }

            // 4. User custom blocked processes
            if (settings != null && settings.Boundaries != null && settings.Boundaries.CustomBlockedProcesses != null)
            {
                string stem = NormalizeProcessStem(fg.ProcessName);
                for (int i = 0; i < settings.Boundaries.CustomBlockedProcesses.Count; i++)
                {
                    if (stem.Length > 0 && NormalizeProcessStem(settings.Boundaries.CustomBlockedProcesses[i]) == stem)
                    {
                        if (trigger == DesktopTriggerKind.InputTripleSpace || trigger == DesktopTriggerKind.InputHotkey)
                        {
                            return GuardEvaluation.Suppress(GuardSuppressionReason.UserCustomBlacklist, fg);
                        }
                    }
                }
            }

            // 5. Terminal Safety Blacklist (blocks Triple-Space AND synthetic Alt+I input chords in terminals;
            //    IDEs such as Antigravity / VS Code / Cursor are unlocked and guarded by InputQuickTranslator's smart code-buffer & integrated-terminal filter!)
            if ((trigger == DesktopTriggerKind.InputTripleSpace && safetyBlacklist) || trigger == DesktopTriggerKind.InputHotkey)
            {
                if (IsTerminalProcess(fg.ProcessName) || IsTerminalWindowClass(fg.WindowClassName))
                {
                    return GuardEvaluation.Suppress(GuardSuppressionReason.TerminalBlacklisted, fg);
                }
            }

            return GuardEvaluation.Allow(fg);
        }

        // StartAllBack-safe true fullscreen classifier:
        // Excludes desktop shell classes, and requires EITHER D3D exclusive fullscreen OR (covers entire rcMonitor AND lacks WS_CAPTION).
        private static bool ClassifyIsFullscreen(IntPtr hwnd, NativeRect winRect, string className)
        {
            if (!string.IsNullOrEmpty(className) && DesktopShellClasses.Contains(className))
            {
                return false;
            }

            try
            {
                int quns;
                if (SHQueryUserNotificationState(out quns) == 0 && quns == QUNS_RUNNING_D3D_FULL_SCREEN)
                {
                    return true;
                }
            }
            catch
            {
            }

            uint style = GetWindowLong(hwnd, GWL_STYLE);
            if ((style & WS_CAPTION) != 0 || (style & WS_MAXIMIZE) != 0)
            {
                // Normal titled or maximized desktop window (which overhangs rcMonitor by ~8px resize frame) is NOT fullscreen!
                return false;
            }

            IntPtr hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (hMon == IntPtr.Zero) return false;

            var mi = new MonitorInfo();
            mi.cbSize = Marshal.SizeOf(typeof(MonitorInfo));
            if (!GetMonitorInfo(hMon, ref mi)) return false;

            return winRect.Left <= mi.rcMonitor.Left &&
                   winRect.Top <= mi.rcMonitor.Top &&
                   winRect.Right >= mi.rcMonitor.Right &&
                   winRect.Bottom >= mi.rcMonitor.Bottom;
        }

        private static bool IsFocusedElementPasswordSafe()
        {
            try
            {
                AutomationElement focused = AutomationElement.FocusedElement;
                if (focused != null)
                {
                    return focused.Current.IsPassword;
                }
            }
            catch
            {
            }
            return false;
        }
    }
}
