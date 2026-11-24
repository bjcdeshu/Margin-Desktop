using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using MarginDesktop.Contracts;

namespace MarginDesktop.WinSystem
{
    internal sealed class ClipboardSnapshotData
    {
        public bool WasEmpty;
        public bool HasUnclonedFormats;
        public List<KeyValuePair<uint, byte[]>> Formats = new List<KeyValuePair<uint, byte[]>>();
    }

    internal static class ClipboardTransactionHelper
    {
        private const uint CF_TEXT = 1;
        private const uint CF_BITMAP = 2;
        private const uint CF_OEMTEXT = 7;
        private const uint CF_DIB = 8;
        private const uint CF_UNICODETEXT = 13;
        private const uint CF_HDROP = 15;
        private const uint CF_LOCALE = 16;
        private const uint CF_DIBV5 = 17;
        private const uint GMEM_MOVEABLE = 0x0002;
        private const int MaxFormatSnapshotBytes = 32 * 1024 * 1024; // 32 MB safety cap

        public static readonly SemaphoreSlim TransactionLock = new SemaphoreSlim(1, 1);

        private static readonly uint FmtPng = RegisterClipboardFormat("PNG");
        private static readonly uint FmtHtml = RegisterClipboardFormat("HTML Format");
        private static readonly uint FmtRtf = RegisterClipboardFormat("Rich Text Format");

        private static readonly uint FmtExcludeMonitor = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        private static readonly uint FmtCanIncludeHistory = RegisterClipboardFormat("CanIncludeInClipboardHistory");
        private static readonly uint FmtCanUploadCloud = RegisterClipboardFormat("CanUploadToCloudClipboard");

        [DllImport("user32.dll")]
        public static extern uint GetClipboardSequenceNumber();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint EnumClipboardFormats(uint format);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetClipboardData(uint uFormat);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint RegisterClipboardFormat(string lpszFormat);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalUnlock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern UIntPtr GlobalSize(IntPtr hMem);

        private static bool TryOpenClipboardWithRetry(int maxAttempts = 6)
        {
            for (int i = 0; i < maxAttempts; i++)
            {
                if (OpenClipboard(IntPtr.Zero))
                {
                    return true;
                }
                Thread.Sleep(12);
            }
            return false;
        }

        private static bool IsSafeAllowlistedHGlobalFormat(uint fmt)
        {
            if (fmt == CF_UNICODETEXT || fmt == CF_TEXT || fmt == CF_DIB || fmt == CF_DIBV5 || fmt == CF_HDROP)
            {
                return true;
            }
            if (fmt != 0 && (fmt == FmtPng || fmt == FmtHtml || fmt == FmtRtf))
            {
                return true;
            }
            return false;
        }

        private static bool IsWindowsSynthesizedCompanionFormat(uint fmt)
        {
            return fmt == CF_BITMAP || fmt == CF_OEMTEXT || fmt == CF_LOCALE;
        }

        // Returns null if OpenClipboard fails so RestoreSnapshot NEVER wipes an inaccessible clipboard!
        public static ClipboardSnapshotData CaptureSnapshot()
        {
            if (!TryOpenClipboardWithRetry())
            {
                return null;
            }

            var snap = new ClipboardSnapshotData();
            try
            {
                bool hadAnyFormatOnClipboard = false;
                uint fmt = 0;
                while ((fmt = EnumClipboardFormats(fmt)) != 0)
                {
                    if (fmt == FmtExcludeMonitor || fmt == FmtCanIncludeHistory || fmt == FmtCanUploadCloud)
                    {
                        continue;
                    }
                    hadAnyFormatOnClipboard = true;

                    if (!IsSafeAllowlistedHGlobalFormat(fmt))
                    {
                        if (!IsWindowsSynthesizedCompanionFormat(fmt))
                        {
                            snap.HasUnclonedFormats = true;
                        }
                        continue;
                    }

                    IntPtr hData = GetClipboardData(fmt);
                    if (hData == IntPtr.Zero)
                    {
                        snap.HasUnclonedFormats = true;
                        continue;
                    }

                    ulong byteLen = GlobalSize(hData).ToUInt64();
                    if (byteLen == 0 || byteLen > (ulong)MaxFormatSnapshotBytes)
                    {
                        snap.HasUnclonedFormats = true;
                        continue;
                    }

                    IntPtr ptr = GlobalLock(hData);
                    if (ptr == IntPtr.Zero)
                    {
                        snap.HasUnclonedFormats = true;
                        continue;
                    }
                    try
                    {
                        var copy = new byte[(int)byteLen];
                        Marshal.Copy(ptr, copy, 0, (int)byteLen);
                        snap.Formats.Add(new KeyValuePair<uint, byte[]>(fmt, copy));
                    }
                    finally
                    {
                        GlobalUnlock(hData);
                    }
                }

                // Only mark WasEmpty when clipboard genuinely had zero user formats
                snap.WasEmpty = !hadAnyFormatOnClipboard;
                if (hadAnyFormatOnClipboard && snap.Formats.Count == 0)
                {
                    // Clipboard holds an exotic/OLE-only format we cannot clone: return null so we do not wipe it!
                    return null;
                }
            }
            catch
            {
                return null;
            }
            finally
            {
                CloseClipboard();
            }
            return snap;
        }

        // Writes temporary text stamped with Win10/11 Clipboard History & Cloud Clipboard exclusion markers (<0.2ms)!
        public static bool SetEphemeralText(string text)
        {
            if (!TryOpenClipboardWithRetry())
            {
                return false;
            }
            try
            {
                EmptyClipboard();
                string s = text ?? string.Empty;
                int byteLen = (s.Length + 1) * 2;
                IntPtr hMem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)byteLen);
                if (hMem == IntPtr.Zero) return false;

                IntPtr ptr = GlobalLock(hMem);
                if (ptr == IntPtr.Zero)
                {
                    GlobalFree(hMem);
                    return false;
                }
                try
                {
                    if (s.Length > 0)
                    {
                        Marshal.Copy(s.ToCharArray(), 0, ptr, s.Length);
                    }
                    Marshal.WriteInt16(ptr, s.Length * 2, 0);
                }
                finally
                {
                    GlobalUnlock(hMem);
                }

                if (SetClipboardData(CF_UNICODETEXT, hMem) == IntPtr.Zero)
                {
                    GlobalFree(hMem);
                    return false;
                }

                StampHistoryExclusionMarkersUnsafe();
                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }

        public static bool SetTextWithExtraFormatForTesting(string text, string extraFormatName, byte[] extraPayload)
        {
            if (!TryOpenClipboardWithRetry()) return false;
            try
            {
                EmptyClipboard();
                string s = text ?? string.Empty;
                int byteLen = (s.Length + 1) * 2;
                IntPtr hText = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)byteLen);
                if (hText == IntPtr.Zero) return false;
                IntPtr pText = GlobalLock(hText);
                if (pText == IntPtr.Zero) { GlobalFree(hText); return false; }
                try
                {
                    if (s.Length > 0) Marshal.Copy(s.ToCharArray(), 0, pText, s.Length);
                    Marshal.WriteInt16(pText, s.Length * 2, 0);
                }
                finally { GlobalUnlock(hText); }
                if (SetClipboardData(CF_UNICODETEXT, hText) == IntPtr.Zero) { GlobalFree(hText); return false; }

                uint extraFmt = RegisterClipboardFormat(extraFormatName);
                if (extraFmt != 0 && extraPayload != null && extraPayload.Length > 0)
                {
                    IntPtr hExtra = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)extraPayload.Length);
                    if (hExtra != IntPtr.Zero)
                    {
                        IntPtr pExtra = GlobalLock(hExtra);
                        if (pExtra != IntPtr.Zero)
                        {
                            try { Marshal.Copy(extraPayload, 0, pExtra, extraPayload.Length); }
                            finally { GlobalUnlock(hExtra); }
                            if (SetClipboardData(extraFmt, hExtra) == IntPtr.Zero) GlobalFree(hExtra);
                        }
                        else { GlobalFree(hExtra); }
                    }
                }
                StampHistoryExclusionMarkersUnsafe();
                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }

        public static string TryReadText()
        {
            if (!IsClipboardFormatAvailable(CF_UNICODETEXT))
            {
                return string.Empty;
            }
            if (!TryOpenClipboardWithRetry())
            {
                return string.Empty;
            }
            try
            {
                IntPtr hData = GetClipboardData(CF_UNICODETEXT);
                if (hData == IntPtr.Zero) return string.Empty;
                IntPtr ptr = GlobalLock(hData);
                if (ptr == IntPtr.Zero) return string.Empty;
                try
                {
                    return Marshal.PtrToStringUni(ptr) ?? string.Empty;
                }
                finally
                {
                    GlobalUnlock(hData);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }

        public static bool HasFormat(string formatName)
        {
            uint id = RegisterClipboardFormat(formatName);
            return id != 0 && IsClipboardFormatAvailable(id);
        }

        public static bool RestoreSnapshot(ClipboardSnapshotData snap)
        {
            if (snap == null)
            {
                return false;
            }
            if (!TryOpenClipboardWithRetry(8))
            {
                return false;
            }
            try
            {
                EmptyClipboard();
                if (snap.WasEmpty || snap.Formats.Count == 0)
                {
                    return true;
                }

                for (int i = 0; i < snap.Formats.Count; i++)
                {
                    uint fmt = snap.Formats[i].Key;
                    byte[] raw = snap.Formats[i].Value;
                    if (raw == null || raw.Length == 0) continue;

                    IntPtr hMem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)raw.Length);
                    if (hMem == IntPtr.Zero) continue;

                    IntPtr ptr = GlobalLock(hMem);
                    if (ptr == IntPtr.Zero)
                    {
                        GlobalFree(hMem);
                        continue;
                    }
                    try
                    {
                        Marshal.Copy(raw, 0, ptr, raw.Length);
                    }
                    finally
                    {
                        GlobalUnlock(hMem);
                    }

                    if (SetClipboardData(fmt, hMem) == IntPtr.Zero)
                    {
                        GlobalFree(hMem);
                    }
                }

                StampHistoryExclusionMarkersUnsafe();
                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }

        public static bool RestoreSnapshotIfSequenceMatches(ClipboardSnapshotData snap, uint expectedSeq)
        {
            if (snap == null)
            {
                return false;
            }
            if (GetClipboardSequenceNumber() != expectedSeq)
            {
                // User copied new data during settle window; preserve user's newer clipboard!
                return true;
            }
            return RestoreSnapshot(snap);
        }

        private static void StampHistoryExclusionMarkersUnsafe()
        {
            SetDwordFormatUnsafe(FmtExcludeMonitor, 1);
            SetDwordFormatUnsafe(FmtCanIncludeHistory, 0);
            SetDwordFormatUnsafe(FmtCanUploadCloud, 0);
        }

        private static void SetDwordFormatUnsafe(uint formatId, int value)
        {
            if (formatId == 0) return;
            IntPtr hMem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)4);
            if (hMem == IntPtr.Zero) return;
            IntPtr ptr = GlobalLock(hMem);
            if (ptr == IntPtr.Zero)
            {
                GlobalFree(hMem);
                return;
            }
            try
            {
                Marshal.WriteInt32(ptr, value);
            }
            finally
            {
                GlobalUnlock(hMem);
            }
            if (SetClipboardData(formatId, hMem) == IntPtr.Zero)
            {
                GlobalFree(hMem);
            }
        }
    }

    internal static class Win32SyntheticKeyboard
    {
        private const int INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        public const ushort VK_CONTROL = 0x11;
        public const ushort VK_SHIFT = 0x10;
        public const ushort VK_MENU = 0x12; // Alt
        public const ushort VK_LWIN = 0x5B;
        public const ushort VK_RWIN = 0x5C;
        public const ushort VK_A = 0x41;
        public const ushort VK_C = 0x43;
        public const ushort VK_V = 0x56;
        public const ushort VK_RIGHT = 0x27;
        public const ushort VK_UNASSIGNED_MASK = 0xE8;

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)]
            public KEYBDINPUT ki;
            [FieldOffset(0)]
            public MOUSEINPUTPad mi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUTPad
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        public static bool IsKeyDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        public static bool AnyModifierHeld()
        {
            return IsKeyDown(VK_MENU) ||
                   IsKeyDown(VK_CONTROL) ||
                   IsKeyDown(VK_SHIFT) ||
                   IsKeyDown(VK_LWIN) ||
                   IsKeyDown(VK_RWIN);
        }

        // Waits for physical Alt/Ctrl/Shift/Win release (injecting 0xE8 mask tap if Alt was down).
        // Returns false if any modifier is still physically held after maxWaitMs so callers abort synthetic chords!
        public static async Task<bool> WaitForModifiersReleaseAsync(int maxWaitMs, CancellationToken ct)
        {
            if (IsKeyDown(VK_MENU))
            {
                SendKeyTap(VK_UNASSIGNED_MASK);
            }

            int waited = 0;
            while (waited < maxWaitMs)
            {
                if (!AnyModifierHeld())
                {
                    return true;
                }
                await Task.Delay(15, ct).ConfigureAwait(false);
                waited += 15;
            }
            return !AnyModifierHeld();
        }

        public static void SendCtrlChord(ushort keyVk)
        {
            var inputs = new INPUT[4];
            inputs[0] = MakeKey(VK_CONTROL, false);
            inputs[1] = MakeKey(keyVk, false);
            inputs[2] = MakeKey(keyVk, true);
            inputs[3] = MakeKey(VK_CONTROL, true);
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void SendKeyTap(ushort keyVk)
        {
            var inputs = new INPUT[2];
            inputs[0] = MakeKey(keyVk, false);
            inputs[1] = MakeKey(keyVk, true);
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        private static INPUT MakeKey(ushort vk, bool keyUp)
        {
            var inp = new INPUT();
            inp.type = INPUT_KEYBOARD;
            inp.u.ki.wVk = vk;
            inp.u.ki.wScan = (ushort)MapVirtualKey(vk, 0);
            inp.u.ki.dwFlags = keyUp ? KEYEVENTF_KEYUP : 0u;
            return inp;
        }
    }

    public sealed class SelectionExtractor : ISelectionExtractor
    {
        private const int MaxSelectedChars = 16000;
        private readonly IHookService _hookService;

        public SelectionExtractor(IHookService hookService)
        {
            _hookService = hookService;
        }

        public Task<SelectionExtractResultDto> ExtractAsync(
            PhysicalPoint releaseCursor,
            bool allowClipboardFallback,
            CancellationToken cancellationToken)
        {
            return ExtractAsync(releaseCursor, allowClipboardFallback, true, cancellationToken);
        }

        public async Task<SelectionExtractResultDto> ExtractAsync(
            PhysicalPoint releaseCursor,
            bool allowClipboardFallback,
            bool preserveExoticClipboard,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 1. Try zero-clipboard UIA TextPattern first!
            SelectionExtractResultDto uiaRes = await Task.Run(delegate
            {
                return TryExtractViaUia(releaseCursor);
            }, cancellationToken).ConfigureAwait(false);

            if (uiaRes != null && uiaRes.Ok && !string.IsNullOrWhiteSpace(uiaRes.Text))
            {
                return uiaRes;
            }

            if (!allowClipboardFallback)
            {
                return new SelectionExtractResultDto
                {
                    Ok = false,
                    Method = SelectionExtractMethod.None,
                    ClipboardRestoredCleanly = true
                };
            }

            // 2. Guarded Clipboard Snapshot -> Ctrl+C -> Immediate Restore Fallback
            bool modsReleased = await Win32SyntheticKeyboard.WaitForModifiersReleaseAsync(200, cancellationToken).ConfigureAwait(false);
            if (!modsReleased)
            {
                return new SelectionExtractResultDto
                {
                    Ok = false,
                    Method = SelectionExtractMethod.None,
                    ClipboardRestoredCleanly = true
                };
            }

            await ClipboardTransactionHelper.TransactionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ClipboardSnapshotData snapshot = ClipboardTransactionHelper.CaptureSnapshot();
                if (snapshot == null || (preserveExoticClipboard && snapshot.HasUnclonedFormats))
                {
                    // Abort synthetic Ctrl+C if clipboard could not be safely snapshotted or holds uncloned formats (e.g. Explorer File-Cut / Excel metadata)!
                    return new SelectionExtractResultDto
                    {
                        Ok = false,
                        Method = SelectionExtractMethod.None,
                        ClipboardRestoredCleanly = true
                    };
                }

                uint seqBefore = ClipboardTransactionHelper.GetClipboardSequenceNumber();
                string copiedText = string.Empty;
                bool restored = true;

                try
                {
                    IDisposable scope = _hookService != null ? _hookService.BeginSyntheticInputScope() : null;
                    try
                    {
                        Win32SyntheticKeyboard.SendCtrlChord(Win32SyntheticKeyboard.VK_C);
                    }
                    finally
                    {
                        if (scope != null) scope.Dispose();
                    }

                    int waited = 0;
                    bool changed = false;
                    while (waited < 160)
                    {
                        await Task.Delay(12, cancellationToken).ConfigureAwait(false);
                        waited += 12;
                        if (ClipboardTransactionHelper.GetClipboardSequenceNumber() != seqBefore)
                        {
                            changed = true;
                            break;
                        }
                    }

                    if (changed)
                    {
                        copiedText = ClipboardTransactionHelper.TryReadText();
                    }
                }
                finally
                {
                    // R2-1: Only call RestoreSnapshot (EmptyClipboard) when Ctrl+C actually altered the clipboard sequence!
                    if (ClipboardTransactionHelper.GetClipboardSequenceNumber() != seqBefore)
                    {
                        restored = ClipboardTransactionHelper.RestoreSnapshot(snapshot);
                    }
                }

                string clean = TrimAndBound(copiedText);
                if (string.IsNullOrWhiteSpace(clean))
                {
                    return new SelectionExtractResultDto
                    {
                        Ok = false,
                        Method = SelectionExtractMethod.None,
                        ClipboardRestoredCleanly = restored
                    };
                }

                return new SelectionExtractResultDto
                {
                    Ok = true,
                    Text = clean,
                    Method = SelectionExtractMethod.GuardedClipboard,
                    AnchorRect = new PhysicalRect(releaseCursor.X, releaseCursor.Y, releaseCursor.X + 1, releaseCursor.Y + 1),
                    HasAnchorRect = false,
                    ClipboardRestoredCleanly = restored
                };
            }
            finally
            {
                ClipboardTransactionHelper.TransactionLock.Release();
            }
        }

        private static SelectionExtractResultDto TryExtractViaUia(PhysicalPoint releaseCursor)
        {
            try
            {
                AutomationElement focused = AutomationElement.FocusedElement;
                SelectionExtractResultDto fromFocused = TryExtractFromElement(focused);
                if (fromFocused != null && fromFocused.Ok)
                {
                    return fromFocused;
                }

                AutomationElement atPoint = AutomationElement.FromPoint(new Point(releaseCursor.X, releaseCursor.Y));
                if (atPoint != null && !Equals(atPoint, focused))
                {
                    SelectionExtractResultDto fromPt = TryExtractFromElement(atPoint);
                    if (fromPt != null && fromPt.Ok)
                    {
                        return fromPt;
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static SelectionExtractResultDto TryExtractFromElement(AutomationElement element)
        {
            if (element == null) return null;
            try
            {
                if (element.Current.IsPassword)
                {
                    return null;
                }

                object patObj;
                if (element.TryGetCurrentPattern(TextPattern.Pattern, out patObj))
                {
                    var tp = patObj as TextPattern;
                    if (tp != null)
                    {
                        TextPatternRange[] ranges = tp.GetSelection();
                        if (ranges != null && ranges.Length > 0)
                        {
                            var parts = new List<string>(ranges.Length);
                            PhysicalRect bounds = new PhysicalRect(0, 0, 0, 0);
                            bool hasBounds = false;

                            for (int i = 0; i < ranges.Length; i++)
                            {
                                string txt = ranges[i].GetText(MaxSelectedChars);
                                if (!string.IsNullOrEmpty(txt))
                                {
                                    parts.Add(txt);
                                }
                                try
                                {
                                    Rect[] rects = ranges[i].GetBoundingRectangles();
                                    UnionSelectionRects(rects, ref bounds, ref hasBounds);
                                }
                                catch { }
                            }

                            string joined = TrimAndBound(string.Join("\n", parts.ToArray()));
                            if (!string.IsNullOrWhiteSpace(joined))
                            {
                                return new SelectionExtractResultDto
                                {
                                    Ok = true,
                                    Text = joined,
                                    Method = SelectionExtractMethod.UiaTextPattern,
                                    AnchorRect = bounds,
                                    HasAnchorRect = hasBounds,
                                    ClipboardRestoredCleanly = true
                                };
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        public static void UnionSelectionRects(Rect[] rects, ref PhysicalRect unionBounds, ref bool hasBounds)
        {
            if (rects == null || rects.Length == 0)
            {
                return;
            }
            for (int i = 0; i < rects.Length; i++)
            {
                Rect r = rects[i];
                if (r.Width <= 0 || r.Height <= 0 || double.IsNaN(r.Left) || double.IsInfinity(r.Left) ||
                    double.IsNaN(r.Top) || double.IsInfinity(r.Top))
                {
                    continue;
                }
                int left = (int)Math.Floor(r.Left);
                int top = (int)Math.Floor(r.Top);
                int right = (int)Math.Ceiling(r.Right);
                int bottom = (int)Math.Ceiling(r.Bottom);

                if (!hasBounds)
                {
                    unionBounds = new PhysicalRect(left, top, right, bottom);
                    hasBounds = true;
                }
                else
                {
                    unionBounds = new PhysicalRect(
                        Math.Min(unionBounds.Left, left),
                        Math.Min(unionBounds.Top, top),
                        Math.Max(unionBounds.Right, right),
                        Math.Max(unionBounds.Bottom, bottom));
                }
            }
        }

        public static bool ShouldSuppressStalePassiveSelection(
            SelectionExtractResultDto extracted,
            IntPtr fgHwnd,
            PhysicalPoint downPoint,
            PhysicalPoint upPoint,
            IntPtr lastPassiveHwnd,
            string lastPassiveText)
        {
            if (extracted == null || !extracted.Ok || !extracted.HasAnchorRect)
            {
                return false;
            }
            PhysicalRect u = extracted.AnchorRect;
            if (u.IsEmpty)
            {
                return false;
            }

            const int marginPx = 96;
            int infLeft = u.Left - marginPx;
            int infTop = u.Top - marginPx;
            int infRight = u.Right + marginPx;
            int infBottom = u.Bottom + marginPx;

            bool downNear = downPoint.X >= infLeft && downPoint.X <= infRight &&
                            downPoint.Y >= infTop && downPoint.Y <= infBottom;
            bool upNear = upPoint.X >= infLeft && upPoint.X <= infRight &&
                          upPoint.Y >= infTop && upPoint.Y <= infBottom;

            if (downNear || upNear)
            {
                return false;
            }

            if (fgHwnd != IntPtr.Zero &&
                fgHwnd == lastPassiveHwnd &&
                string.Equals(extracted.Text, lastPassiveText, StringComparison.Ordinal))
            {
                return true;
            }

            int dragLeft = Math.Min(downPoint.X, upPoint.X);
            int dragRight = Math.Max(downPoint.X, upPoint.X);
            int dragTop = Math.Min(downPoint.Y, upPoint.Y);
            int dragBottom = Math.Max(downPoint.Y, upPoint.Y);
            bool dragIntersects = dragRight >= infLeft && dragLeft <= infRight &&
                                  dragBottom >= infTop && dragTop <= infBottom;
            return !dragIntersects;
        }

        // WeChat 4.x passive selection hygiene:
        // Clicking contacts, double-clicking avatars/images, or vertical scrolling in Weixin/WeChat must NEVER send synthetic Ctrl+C.
        // Require a genuine horizontal or diagonal text-selection drag (>= 16 physical px horizontal span, not pure vertical scroll).
        public static bool ShouldAllowPassiveClipboardFallbackForDrag(
            string processName,
            PhysicalPoint downPoint,
            PhysicalPoint upPoint,
            bool isMultiClick)
        {
            string stem = ForegroundGuard.NormalizeProcessStem(processName);
            if (stem == "weixin" || stem == "wechat")
            {
                if (isMultiClick)
                {
                    return false;
                }
                int dx = Math.Abs(upPoint.X - downPoint.X);
                int dy = Math.Abs(upPoint.Y - downPoint.Y);
                if (dx < 16)
                {
                    return false;
                }
                if (dy > dx * 4 && dx < 32)
                {
                    return false;
                }
                long distSq = (long)dx * dx + (long)dy * dy;
                return distSq >= 256L;
            }
            return true;
        }

        private static string TrimAndBound(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = raw.Replace("\0", "").Trim();
            if (s.Length > MaxSelectedChars)
            {
                s = s.Substring(0, MaxSelectedChars);
            }
            return s;
        }
    }
}
