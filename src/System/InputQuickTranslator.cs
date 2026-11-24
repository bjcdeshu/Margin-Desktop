using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using MarginDesktop.Contracts;

namespace MarginDesktop.WinSystem
{
    public sealed class InputTranslateTelemetrySnapshot
    {
        public string UpdatedAtUtc { get; set; }
        public string Trigger { get; set; }
        public string Stage { get; set; }
        public bool Ok { get; set; }
        public string SuppressionReason { get; set; }
        public string ForegroundProcess { get; set; }
        public string ForegroundClass { get; set; }
        public string ExtractionMethod { get; set; }
        public int RawDraftLength { get; set; }
        public int CleanDraftLength { get; set; }
        public long LatencyMs { get; set; }
    }

    public sealed class InputQuickTranslator : IInputQuickTranslator
    {
        public const int MaxInputDraftChars = 8000;
        public const int DefaultPasteClipboardHoldMs = 280;
        public const int DefaultPostPasteCooldownMs = 500;

        private static readonly Regex SecretTripwireRe = new Regex(
            @"-----BEGIN [A-Z ]*PRIVATE KEY-----|\b(?:sk-[A-Za-z0-9_-]{24,}|gh[pousr]_[A-Za-z0-9]{30,})\b",
            RegexOptions.Compiled);

        private static readonly HashSet<string> ExplicitNonEditorPopupOrShellClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CabinetWClass", "ExploreWClass", "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
            // WeChat 3.x / 4.x non-editor preview, media & embedded webview popups
            "ImagePreviewWnd", "VideoPlayerWnd", "CefWebViewWnd", "WxPlayerWindow",
            "AudioWnd", "ScreenRecorderWnd", "MsgPreviewWnd", "FileListMgrWnd", "FavNoteWnd", "SNSWnd", "WeChatLoginWndForPC"
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GuiThreadInfo
        {
            public int cbSize;
            public int flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public NativeRect rcCaret;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo lpgui);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref NativePoint lpPoint);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out NativePoint lpPoint);

        private readonly IForegroundGuard _guard;
        private readonly IHookService _hookService;
        private readonly ITranslationEngine _engine;
        private int _busyFlag;
        private int _pasteClipboardHoldMs = DefaultPasteClipboardHoldMs;
        private long _lastPasteCompletedTimestamp;
        private InputTranslateTelemetrySnapshot _lastTelemetry;

        public event Action<InputTranslateTelemetrySnapshot> TelemetryRecorded;
        public event Action<PhysicalPoint, string> PhaseBTranslationStarting;
        public event Action<PhysicalPoint> PasteCommitted;

        public InputQuickTranslator(
            IForegroundGuard guard,
            IHookService hookService,
            ITranslationEngine engine)
        {
            if (guard == null) throw new ArgumentNullException("guard");
            if (engine == null) throw new ArgumentNullException("engine");
            _guard = guard;
            _hookService = hookService;
            _engine = engine;
        }

        public bool IsBusy
        {
            get { return Volatile.Read(ref _busyFlag) != 0; }
        }

        public int PasteClipboardHoldMs
        {
            get { return _pasteClipboardHoldMs; }
            set { _pasteClipboardHoldMs = Math.Max(40, Math.Min(2000, value)); }
        }

        public bool ShouldSuppressPassiveSelection
        {
            get
            {
                if (IsBusy) return true;
                long ts = Interlocked.Read(ref _lastPasteCompletedTimestamp);
                if (ts == 0) return false;
                long elapsedTicks = Stopwatch.GetTimestamp() - ts;
                if (elapsedTicks < 0) return false;
                double elapsedMs = (elapsedTicks * 1000.0) / Stopwatch.Frequency;
                return elapsedMs < DefaultPostPasteCooldownMs;
            }
        }

        public InputTranslateTelemetrySnapshot LastTelemetry
        {
            get { return _lastTelemetry; }
        }

        public static PhysicalPoint ResolveInputStatusAnchorPoint(ForegroundAppSnapshot fg)
        {
            try
            {
                IntPtr hwnd = (fg != null && fg.Hwnd != IntPtr.Zero) ? fg.Hwnd : GetForegroundWindow();
                if (hwnd != IntPtr.Zero)
                {
                    uint pid;
                    uint tid = GetWindowThreadProcessId(hwnd, out pid);
                    if (tid != 0)
                    {
                        var gui = new GuiThreadInfo();
                        gui.cbSize = Marshal.SizeOf(typeof(GuiThreadInfo));
                        if (GetGUIThreadInfo(tid, ref gui) &&
                            gui.hwndCaret != IntPtr.Zero &&
                            (gui.rcCaret.Right > gui.rcCaret.Left || gui.rcCaret.Bottom > gui.rcCaret.Top))
                        {
                            var pt = new NativePoint { X = gui.rcCaret.Right, Y = gui.rcCaret.Top };
                            if (ClientToScreen(gui.hwndCaret, ref pt) && (pt.X != 0 || pt.Y != 0))
                            {
                                return new PhysicalPoint(pt.X, pt.Y);
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            PhysicalRect focusRect = TryGetFocusedElementPhysicalRect();
            if (!focusRect.IsEmpty && focusRect.Height <= 360)
            {
                int ax = focusRect.Left + Math.Min(focusRect.Width / 2, 160);
                int ay = focusRect.Top;
                return new PhysicalPoint(ax, ay);
            }

            if (fg != null && !fg.WindowBounds.IsEmpty)
            {
                int wx = fg.WindowBounds.Left + (fg.WindowBounds.Width / 2);
                int wy = Math.Max(fg.WindowBounds.Top + 48, fg.WindowBounds.Bottom - 76);
                return new PhysicalPoint(wx, wy);
            }

            NativePoint cur;
            if (GetCursorPos(out cur))
            {
                return new PhysicalPoint(cur.X, cur.Y);
            }
            return new PhysicalPoint(0, 0);
        }

        public async Task<InputQuickTranslateResultDto> TranslateFocusedInputAsync(
            bool triggeredByTripleSpace,
            CancellationToken cancellationToken)
        {
            var sw = Stopwatch.StartNew();
            string trigName = triggeredByTripleSpace ? "TripleSpace" : "Hotkey";

            if (Interlocked.CompareExchange(ref _busyFlag, 1, 0) != 0)
            {
                RecordTelemetry(trigName, "busy-skipped", false, "Allowed", "", "", "none", 0, 0, sw.ElapsedMilliseconds);
                return new InputQuickTranslateResultDto
                {
                    Ok = false,
                    ErrorMessage = "已有进行中的输入框译写任务。"
                };
            }

            try
            {
                DesktopTriggerKind trigger = triggeredByTripleSpace
                    ? DesktopTriggerKind.InputTripleSpace
                    : DesktopTriggerKind.InputHotkey;

                GuardEvaluation eval = _guard.Evaluate(trigger, true);
                string fgProc = eval.Foreground != null ? (eval.Foreground.ProcessName ?? "") : "";
                string fgCls = eval.Foreground != null ? (eval.Foreground.WindowClassName ?? "") : "";

                if (!eval.Allowed)
                {
                    RecordTelemetry(trigName, "suppressed-guard", false, eval.Reason.ToString(), fgProc, fgCls, "none", 0, 0, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        SuppressionReason = eval.Reason,
                        ClipboardRestoredCleanly = true
                    };
                }

                IntPtr targetHwnd = eval.Foreground != null ? eval.Foreground.Hwnd : GetForegroundWindow();
                if (targetHwnd == IntPtr.Zero)
                {
                    RecordTelemetry(trigName, "no-foreground-hwnd", false, "Allowed", fgProc, fgCls, "none", 0, 0, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        ErrorMessage = "未检测到活动输入窗口。"
                    };
                }

                // Never send Ctrl+A / Ctrl+C to an IDE's integrated xterm/terminal panel!
                if (ForegroundGuard.IsIdeOrCodeEditorProcessStatic(fgProc) && IsFocusedIntegratedTerminalUia())
                {
                    RecordTelemetry(trigName, "suppressed-ide-terminal", false, "TerminalBlacklisted", fgProc, fgCls, "none", 0, 0, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        SuppressionReason = GuardSuppressionReason.TerminalBlacklisted,
                        ClipboardRestoredCleanly = true
                    };
                }

                // Allow async WinUI3 / Qt / Chromium / WeChat input queues to commit the 3rd physical space character (trimmed to 18ms)
                if (triggeredByTripleSpace)
                {
                    await Task.Delay(18, cancellationToken).ConfigureAwait(false);
                }

                // 1. Wait for physical Alt/Ctrl/Shift/Win release (abort if still held!)
                bool modsReleased = await Win32SyntheticKeyboard.WaitForModifiersReleaseAsync(260, cancellationToken).ConfigureAwait(false);
                if (!modsReleased)
                {
                    RecordTelemetry(trigName, "modifiers-held-aborted", false, "Allowed", fgProc, fgCls, "none", 0, 0, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        ClipboardRestoredCleanly = true,
                        ErrorMessage = "修饰键未释放，已安全中止输入操作。"
                    };
                }

                // 2. Phase A: Extract input draft (preferring UIA ValuePattern/TextPattern, else short TransactionLock Ctrl+A->Ctrl+C with IMMEDIATE restore!)
                string extractMethod = "uia";
                string rawDraft = TryReadFocusedEditableTextUia(triggeredByTripleSpace);
                bool usedSelectAllCopy = false;
                bool extractRestoreOk = true;

                if (string.IsNullOrEmpty(rawDraft))
                {
                    // Never send synthetic Ctrl+A / Ctrl+C to terminals or password managers even on explicit Alt+I!
                    var concreteGuard = _guard as ForegroundGuard;
                    if (eval.Foreground != null && concreteGuard != null && concreteGuard.IsUnsafeForSyntheticInputChords(eval.Foreground))
                    {
                        RecordTelemetry(trigName, "suppressed-unsafe-chord", false, "TerminalBlacklisted", fgProc, fgCls, "none", 0, 0, sw.ElapsedMilliseconds);
                        return new InputQuickTranslateResultDto
                        {
                            Ok = false,
                            SuppressionReason = GuardSuppressionReason.TerminalBlacklisted,
                            ClipboardRestoredCleanly = true
                        };
                    }

                    // Optimization B (First-Principles Positive Typing & IME Witness):
                    // Require EITHER recent typing/IME/paste witness on targetHwnd OR positive UIA editable focus (ControlType.Edit / ValuePattern),
                    // blocking any untyped video player, PDF reader, desktop shell, or game in <1ms with zero process blacklist!
                    var witnessHooks = _hookService as HookService;
                    bool hasWitness = witnessHooks != null && witnessHooks.HasRecentTypingWitness(targetHwnd, 60000);
                    if (triggeredByTripleSpace && !HasEditableFocusOrCaretForTripleSpace(eval.Foreground, targetHwnd, hasWitness))
                    {
                        RecordTelemetry(trigName, "suppressed-no-typing-witness", false, "Allowed", fgProc, fgCls, "none", 0, 0, sw.ElapsedMilliseconds);
                        return new InputQuickTranslateResultDto
                        {
                            Ok = false,
                            ClipboardRestoredCleanly = true,
                            ErrorMessage = "当前窗口无近期输入记录或非可编辑框，已安全跳过三击空格。"
                        };
                    }

                    extractMethod = "clipboard-chord";
                    await ClipboardTransactionHelper.TransactionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        ClipboardSnapshotData extractSnap = ClipboardTransactionHelper.CaptureSnapshot();
                        if (extractSnap == null)
                        {
                            RecordTelemetry(trigName, "clipboard-busy-extract", false, "Allowed", fgProc, fgCls, extractMethod, 0, 0, sw.ElapsedMilliseconds);
                            return new InputQuickTranslateResultDto
                            {
                                Ok = false,
                                ClipboardRestoredCleanly = true,
                                ErrorMessage = "剪贴板忙，已安全跳过。"
                            };
                        }

                        uint seqBefore = ClipboardTransactionHelper.GetClipboardSequenceNumber();
                        bool changed = false;
                        try
                        {
                            usedSelectAllCopy = true;
                            IDisposable copyScope = _hookService != null ? _hookService.BeginSyntheticInputScope() : null;
                            try
                            {
                                Win32SyntheticKeyboard.SendCtrlChord(Win32SyntheticKeyboard.VK_A);
                                await Task.Delay(22, cancellationToken).ConfigureAwait(false);
                                Win32SyntheticKeyboard.SendCtrlChord(Win32SyntheticKeyboard.VK_C);
                            }
                            finally
                            {
                                if (copyScope != null) copyScope.Dispose();
                            }

                            int waited = 0;
                            while (waited < 220)
                            {
                                await Task.Delay(15, cancellationToken).ConfigureAwait(false);
                                waited += 15;
                                if (ClipboardTransactionHelper.GetClipboardSequenceNumber() != seqBefore)
                                {
                                    changed = true;
                                    break;
                                }
                            }

                            // ONLY read clipboard when sequence number actually changed! Never translate pre-existing clipboard!
                            rawDraft = changed ? ClipboardTransactionHelper.TryReadText() : string.Empty;
                        }
                        finally
                        {
                            // Immediately restore clipboard BEFORE network translation, ONLY if Ctrl+C actually changed it!
                            if (ClipboardTransactionHelper.GetClipboardSequenceNumber() != seqBefore)
                            {
                                extractRestoreOk = ClipboardTransactionHelper.RestoreSnapshot(extractSnap);
                            }
                        }
                    }
                    finally
                    {
                        ClipboardTransactionHelper.TransactionLock.Release();
                    }
                }

                int rawLen = rawDraft != null ? rawDraft.Length : 0;

                // Verify draft ends with >= 2 spaces when triggered by Triple-Space (ignoring trailing \r/\n/\u200B)!
                if (triggeredByTripleSpace && !HasTrailingTripleSpaceSignal(rawDraft))
                {
                    DeselectIfNeeded(usedSelectAllCopy, targetHwnd);
                    RecordTelemetry(trigName, "rejected-no-trailing-spaces", false, "Allowed", fgProc, fgCls, extractMethod, rawLen, 0, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        ClipboardRestoredCleanly = extractRestoreOk,
                        ErrorMessage = "非三击空格输入草稿，已安全跳过。"
                    };
                }

                string cleanDraft = StripTrailingSpacesForQuickInput(rawDraft);
                int cleanLen = cleanDraft != null ? cleanDraft.Length : 0;
                if (string.IsNullOrWhiteSpace(cleanDraft) || cleanDraft.Length > MaxInputDraftChars || SecretTripwireRe.IsMatch(cleanDraft))
                {
                    DeselectIfNeeded(usedSelectAllCopy, targetHwnd);
                    RecordTelemetry(trigName, "rejected-empty-or-bounds", false, "Allowed", fgProc, fgCls, extractMethod, rawLen, cleanLen, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        ClipboardRestoredCleanly = extractRestoreOk,
                        ErrorMessage = string.IsNullOrWhiteSpace(cleanDraft) ? "输入框内容为空。" : "输入文本超长或包含敏感凭证，已跳过。"
                    };
                }

                // Smart IDE Code-File Guard: allow chat prompts in Antigravity / VS Code / Cursor while protecting multi-line source files!
                if (triggeredByTripleSpace && ShouldAbortIdeCodeBufferOnTripleSpace(fgProc, cleanDraft))
                {
                    DeselectIfNeeded(usedSelectAllCopy, targetHwnd);
                    RecordTelemetry(trigName, "suppressed-ide-code-buffer", false, "IdeOrCodeEditorBlacklisted", fgProc, fgCls, extractMethod, rawLen, cleanLen, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        SuppressionReason = GuardSuppressionReason.IdeOrCodeEditorBlacklisted,
                        ClipboardRestoredCleanly = extractRestoreOk,
                        ErrorMessage = "检测到多行代码编辑器缓冲区，已保护性跳过三击空格替换。"
                    };
                }

                // Snapshot foreground HWND, window bounds, focused control rect, and physical mouse/key activity counter BEFORE network wait!
                var concreteHooks = _hookService as HookService;
                int activitySeqBeforeTranslate = concreteHooks != null ? concreteHooks.PhysicalActivitySequence : 0;
                PhysicalRect winRectBeforeTranslate = GetWindowPhysicalRect(targetHwnd);
                PhysicalRect focusRectBeforeTranslate = TryGetFocusedElementPhysicalRect();
                PhysicalPoint anchorPoint = ResolveInputStatusAnchorPoint(eval.Foreground);

                var startingHandler = PhaseBTranslationStarting;
                if (startingHandler != null)
                {
                    try { startingHandler(anchorPoint, "正在译写… · Esc 取消"); } catch { }
                }

                // 3. Phase B: Network translation (system clipboard is 100% untouched during this await!)
                string targetLang = _engine.ResolveTargetLanguage(TranslationScene.Input, cleanDraft);
                var req = new TranslationRequestDto
                {
                    RequestId = Guid.NewGuid().ToString("N"),
                    Scene = TranslationScene.Input,
                    Action = TranslationActionKind.Translate,
                    SourceText = cleanDraft,
                    SourceLang = "auto",
                    TargetLang = targetLang,
                    PreferStream = false,
                    BypassCache = true,
                    ContextDomainOrApp = fgProc
                };

                TranslationResultDto transRes = await _engine.TranslateAsync(req, null, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested || transRes.ErrorKind == TranslationErrorKind.Cancelled)
                {
                    DeselectIfNeeded(usedSelectAllCopy, targetHwnd);
                    RecordTelemetry(trigName, "cancelled-by-user", false, "Cancelled", fgProc, fgCls, extractMethod, rawLen, cleanLen, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        OriginalDraft = cleanDraft,
                        ResolvedTargetLang = targetLang,
                        ClipboardRestoredCleanly = extractRestoreOk,
                        ErrorMessage = "译写已取消"
                    };
                }

                if (!transRes.Ok || string.IsNullOrWhiteSpace(transRes.TranslatedText))
                {
                    DeselectIfNeeded(usedSelectAllCopy, targetHwnd);
                    RecordTelemetry(trigName, "translation-failed", false, transRes.ErrorKind.ToString(), fgProc, fgCls, extractMethod, rawLen, cleanLen, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        OriginalDraft = cleanDraft,
                        ResolvedTargetLang = targetLang,
                        ClipboardRestoredCleanly = extractRestoreOk,
                        ErrorMessage = !string.IsNullOrWhiteSpace(transRes.ErrorMessage) ? transRes.ErrorMessage : "输入框译写失败。"
                    };
                }

                // 4. Phase C: Re-verify foreground HWND, physical click/key activity (catches WeChat single-HWND chat switch!),
                //    window bounds & focused element rect, then execute undo-preserving Ctrl+A -> Ctrl+V with 280ms async paste hold!
                if (GetForegroundWindow() != targetHwnd)
                {
                    RecordTelemetry(trigName, "focus-changed-during-translate", false, "Allowed", fgProc, fgCls, extractMethod, rawLen, cleanLen, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        OriginalDraft = cleanDraft,
                        TranslatedDraft = transRes.TranslatedText,
                        ResolvedTargetLang = targetLang,
                        ClipboardRestoredCleanly = true,
                        ErrorMessage = "等待翻译期间焦点已切换，已自动取消替换。"
                    };
                }

                if (concreteHooks != null && concreteHooks.PhysicalActivitySequence != activitySeqBeforeTranslate)
                {
                    RecordTelemetry(trigName, "user-activity-aborted", false, "Allowed", fgProc, fgCls, extractMethod, rawLen, cleanLen, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        OriginalDraft = cleanDraft,
                        TranslatedDraft = transRes.TranslatedText,
                        ResolvedTargetLang = targetLang,
                        ClipboardRestoredCleanly = true,
                        ErrorMessage = "译写已取消"
                    };
                }

                if (HasRectShiftedSignificantly(winRectBeforeTranslate, GetWindowPhysicalRect(targetHwnd), 24) ||
                    (!focusRectBeforeTranslate.IsEmpty && HasRectShiftedSignificantly(focusRectBeforeTranslate, TryGetFocusedElementPhysicalRect(), 48)))
                {
                    RecordTelemetry(trigName, "control-bounds-changed-aborted", false, "Allowed", fgProc, fgCls, extractMethod, rawLen, cleanLen, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        OriginalDraft = cleanDraft,
                        TranslatedDraft = transRes.TranslatedText,
                        ResolvedTargetLang = targetLang,
                        ClipboardRestoredCleanly = true,
                        ErrorMessage = "输入位置已变化，已安全取消替换。"
                    };
                }

                bool pasteModsOk = await Win32SyntheticKeyboard.WaitForModifiersReleaseAsync(160, cancellationToken).ConfigureAwait(false);
                if (!pasteModsOk || GetForegroundWindow() != targetHwnd ||
                    (concreteHooks != null && concreteHooks.PhysicalActivitySequence != activitySeqBeforeTranslate))
                {
                    RecordTelemetry(trigName, "paste-modifiers-or-focus-aborted", false, "Allowed", fgProc, fgCls, extractMethod, rawLen, cleanLen, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        OriginalDraft = cleanDraft,
                        TranslatedDraft = transRes.TranslatedText,
                        ResolvedTargetLang = targetLang,
                        ClipboardRestoredCleanly = true,
                        ErrorMessage = "焦点变化或按键中断，已取消替换。"
                    };
                }

                bool pasteRestoreOk = true;
                await ClipboardTransactionHelper.TransactionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    ClipboardSnapshotData pasteSnap = ClipboardTransactionHelper.CaptureSnapshot();
                    if (pasteSnap == null)
                    {
                        RecordTelemetry(trigName, "clipboard-busy-paste", false, "Allowed", fgProc, fgCls, extractMethod, rawLen, cleanLen, sw.ElapsedMilliseconds);
                        return new InputQuickTranslateResultDto
                        {
                            Ok = false,
                            OriginalDraft = cleanDraft,
                            TranslatedDraft = transRes.TranslatedText,
                            ResolvedTargetLang = targetLang,
                            ClipboardRestoredCleanly = true,
                            ErrorMessage = "剪贴板忙，无法安全执行替换。"
                        };
                    }

                    if (!ClipboardTransactionHelper.SetEphemeralText(transRes.TranslatedText))
                    {
                        ClipboardTransactionHelper.RestoreSnapshot(pasteSnap);
                        RecordTelemetry(trigName, "ephemeral-write-failed", false, "Allowed", fgProc, fgCls, extractMethod, rawLen, cleanLen, sw.ElapsedMilliseconds);
                        return new InputQuickTranslateResultDto
                        {
                            Ok = false,
                            OriginalDraft = cleanDraft,
                            TranslatedDraft = transRes.TranslatedText,
                            ResolvedTargetLang = targetLang,
                            ClipboardRestoredCleanly = true,
                            ErrorMessage = "写入临时译文到剪贴板失败。"
                        };
                    }

                    uint seqAfterOurWrite = ClipboardTransactionHelper.GetClipboardSequenceNumber();

                    IDisposable pasteScope = _hookService != null ? _hookService.BeginSyntheticInputScope() : null;
                    try
                    {
                        Win32SyntheticKeyboard.SendCtrlChord(Win32SyntheticKeyboard.VK_A);
                        await Task.Delay(20, CancellationToken.None).ConfigureAwait(false);
                        Win32SyntheticKeyboard.SendCtrlChord(Win32SyntheticKeyboard.VK_V);
                    }
                    finally
                    {
                        if (pasteScope != null) pasteScope.Dispose();
                    }

                    // Optimization A.3: Notify UI micro-pill ("已译写 · Ctrl+Z 撤回") IMMEDIATELY upon Ctrl+V commit,
                    // BEFORE waiting through the 280ms background clipboard-restore hold!
                    var committedHandler = PasteCommitted;
                    if (committedHandler != null)
                    {
                        try { committedHandler(anchorPoint); } catch { }
                    }

                    // Hold translated text on clipboard for 280ms so WeChat 4.2 / Qt / Electron async paste handlers
                    // finish reading CF_UNICODETEXT before we restore the user's prior clipboard text/image!
                    await Task.Delay(_pasteClipboardHoldMs, CancellationToken.None).ConfigureAwait(false);
                    pasteRestoreOk = ClipboardTransactionHelper.RestoreSnapshotIfSequenceMatches(pasteSnap, seqAfterOurWrite);
                    Interlocked.Exchange(ref _lastPasteCompletedTimestamp, Stopwatch.GetTimestamp());
                }
                finally
                {
                    ClipboardTransactionHelper.TransactionLock.Release();
                }

                RecordTelemetry(trigName, "completed-ok", true, "Allowed", fgProc, fgCls, extractMethod, rawLen, cleanLen, sw.ElapsedMilliseconds);
                return new InputQuickTranslateResultDto
                {
                    Ok = true,
                    SuppressionReason = GuardSuppressionReason.Allowed,
                    OriginalDraft = cleanDraft,
                    TranslatedDraft = transRes.TranslatedText,
                    ResolvedTargetLang = targetLang,
                    ClipboardRestoredCleanly = extractRestoreOk && pasteRestoreOk
                };
            }
            catch (OperationCanceledException)
            {
                RecordTelemetry(trigName, "cancelled-by-user", false, "Cancelled", "", "", "none", 0, 0, sw.ElapsedMilliseconds);
                return new InputQuickTranslateResultDto
                {
                    Ok = false,
                    ClipboardRestoredCleanly = true,
                    ErrorMessage = "译写已取消"
                };
            }
            finally
            {
                Interlocked.Exchange(ref _busyFlag, 0);
            }
        }

        public static bool ShouldAbortIdeCodeBufferOnTripleSpace(string processName, string cleanDraft)
        {
            if (string.IsNullOrWhiteSpace(cleanDraft)) return false;
            if (!ForegroundGuard.IsIdeOrCodeEditorProcessStatic(processName))
            {
                return false;
            }

            int lineCount = 1;
            int cjkCount = 0;
            for (int i = 0; i < cleanDraft.Length; i++)
            {
                char c = cleanDraft[i];
                if (c == '\n')
                {
                    lineCount++;
                }
                else if ((c >= '\u3040' && c <= '\u30FF') ||
                         (c >= '\u3400' && c <= '\u4DBF') ||
                         (c >= '\u4E00' && c <= '\u9FFF'))
                {
                    cjkCount++;
                }
            }

            if (lineCount > 12)
            {
                return true;
            }
            if (cleanDraft.Length > 1200 && cjkCount == 0)
            {
                return true;
            }
            return false;
        }

        private static bool IsFocusedIntegratedTerminalUia()
        {
            try
            {
                AutomationElement focused = AutomationElement.FocusedElement;
                if (focused == null) return false;
                string cls = (focused.Current.ClassName ?? "").ToLowerInvariant();
                string name = (focused.Current.Name ?? "").ToLowerInvariant();
                if (cls.IndexOf("xterm", StringComparison.Ordinal) >= 0 ||
                    name.IndexOf("xterm", StringComparison.Ordinal) >= 0 ||
                    cls.IndexOf("terminal", StringComparison.Ordinal) >= 0 ||
                    (name.IndexOf("terminal", StringComparison.Ordinal) >= 0 && name.IndexOf("chat", StringComparison.Ordinal) < 0))
                {
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        private static PhysicalRect GetWindowPhysicalRect(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return new PhysicalRect(0, 0, 0, 0);
            NativeRect r;
            if (GetWindowRect(hwnd, out r))
            {
                return new PhysicalRect(r.Left, r.Top, r.Right, r.Bottom);
            }
            return new PhysicalRect(0, 0, 0, 0);
        }

        private static PhysicalRect TryGetFocusedElementPhysicalRect()
        {
            try
            {
                AutomationElement focused = AutomationElement.FocusedElement;
                if (focused == null) return new PhysicalRect(0, 0, 0, 0);
                System.Windows.Rect br = focused.Current.BoundingRectangle;
                if (br.Width <= 0 || br.Height <= 0 || double.IsNaN(br.Left) || double.IsInfinity(br.Left) ||
                    double.IsNaN(br.Top) || double.IsInfinity(br.Top))
                {
                    return new PhysicalRect(0, 0, 0, 0);
                }
                return new PhysicalRect(
                    (int)Math.Floor(br.Left),
                    (int)Math.Floor(br.Top),
                    (int)Math.Ceiling(br.Right),
                    (int)Math.Ceiling(br.Bottom));
            }
            catch
            {
                return new PhysicalRect(0, 0, 0, 0);
            }
        }

        private static bool HasRectShiftedSignificantly(PhysicalRect a, PhysicalRect b, int tolerancePx)
        {
            if (a.IsEmpty || b.IsEmpty) return false;
            return Math.Abs(a.Left - b.Left) > tolerancePx ||
                   Math.Abs(a.Top - b.Top) > tolerancePx ||
                   Math.Abs(a.Right - b.Right) > tolerancePx ||
                   Math.Abs(a.Bottom - b.Bottom) > tolerancePx;
        }

        private void RecordTelemetry(
            string trigger,
            string stage,
            bool ok,
            string suppressionReason,
            string fgProcess,
            string fgClass,
            string extractMethod,
            int rawLen,
            int cleanLen,
            long latencyMs)
        {
            var snap = new InputTranslateTelemetrySnapshot
            {
                UpdatedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Trigger = trigger ?? "",
                Stage = stage ?? "",
                Ok = ok,
                SuppressionReason = suppressionReason ?? "",
                ForegroundProcess = fgProcess ?? "",
                ForegroundClass = fgClass ?? "",
                ExtractionMethod = extractMethod ?? "",
                RawDraftLength = rawLen,
                CleanDraftLength = cleanLen,
                LatencyMs = latencyMs
            };
            _lastTelemetry = snap;
            var handler = TelemetryRecorded;
            if (handler != null)
            {
                try { handler(snap); } catch { }
            }
        }

        private static bool IsIgnorableTrailingSentinelChar(char c)
        {
            return c == '\r' || c == '\n' || c == '\0' ||
                   c == '\u200B' || c == '\u200C' || c == '\u200D' || c == '\uFEFF';
        }

        private static bool IsTrailingSpaceChar(char c)
        {
            return c == ' ' || c == '\u00A0' || c == '\u3000' || (c >= '\u2000' && c <= '\u200A');
        }

        public static bool HasTrailingTripleSpaceSignal(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw.Length < 3)
            {
                return false;
            }

            int idx = raw.Length - 1;
            while (idx >= 0 && IsIgnorableTrailingSentinelChar(raw[idx]))
            {
                idx--;
            }

            int trailingSpaces = 0;
            while (idx >= 0 && IsTrailingSpaceChar(raw[idx]))
            {
                trailingSpaces++;
                idx--;
            }

            if (trailingSpaces < 2)
            {
                return false;
            }

            // Require at least one non-whitespace content character before the trailing spaces
            while (idx >= 0)
            {
                if (!char.IsWhiteSpace(raw[idx]) && !IsIgnorableTrailingSentinelChar(raw[idx]))
                {
                    return true;
                }
                idx--;
            }
            return false;
        }

        public static string StripTrailingSpacesForQuickInput(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            int end = raw.Length - 1;
            while (end >= 0 && (char.IsWhiteSpace(raw[end]) || IsIgnorableTrailingSentinelChar(raw[end]) || raw[end] == '\u3000'))
            {
                end--;
            }
            if (end < 0) return string.Empty;
            return raw.Substring(0, end + 1).Trim();
        }

        private void DeselectIfNeeded(bool usedSelectAllCopy, IntPtr targetHwnd)
        {
            if (!usedSelectAllCopy || GetForegroundWindow() != targetHwnd) return;
            IDisposable scope = _hookService != null ? _hookService.BeginSyntheticInputScope() : null;
            try
            {
                Win32SyntheticKeyboard.SendKeyTap(Win32SyntheticKeyboard.VK_RIGHT);
            }
            finally
            {
                if (scope != null) scope.Dispose();
            }
        }

        public static bool IsExplicitNonEditorPopupOrShellClass(ForegroundAppSnapshot fg)
        {
            if (fg == null || string.IsNullOrWhiteSpace(fg.WindowClassName))
            {
                return false;
            }
            return ExplicitNonEditorPopupOrShellClasses.Contains(fg.WindowClassName.Trim());
        }

        // First-Principles Positive Typing & IME Witness + Positive UIA Editable Focus:
        // 1. Rejects password fields, disabled controls, and explicit non-text UIA controls (Button/MenuItem/ScrollBar/etc.).
        // 2. For shell desktop / explicit media-preview popups (CabinetWClass, ImagePreviewWnd, VideoPlayerWnd, etc.),
        //    requires positive UIA ControlType.Edit (non-readonly).
        // 3. For all apps without any viewer/player process blacklist: requires EITHER positive UIA editable focus
        //    (ControlType.Edit / non-readonly ValuePattern) OR recent physical typing/IME/paste witness on targetHwnd!
        public static bool HasEditableFocusOrCaretForTripleSpace(
            ForegroundAppSnapshot fg,
            IntPtr targetHwnd,
            bool hasRecentTypingWitness = false)
        {
            if (targetHwnd == IntPtr.Zero)
            {
                return false;
            }

            bool isExplicitPopupOrShell = IsExplicitNonEditorPopupOrShellClass(fg);
            bool positiveUiaEditable = false;

            try
            {
                AutomationElement focused = AutomationElement.FocusedElement;
                if (focused != null)
                {
                    if (focused.Current.IsPassword || !focused.Current.IsEnabled)
                    {
                        return false;
                    }

                    ControlType ct = focused.Current.ControlType;
                    if (ct == ControlType.Button || ct == ControlType.CheckBox ||
                        ct == ControlType.RadioButton || ct == ControlType.ListItem ||
                        ct == ControlType.TreeItem || ct == ControlType.MenuItem ||
                        ct == ControlType.Menu || ct == ControlType.MenuBar ||
                        ct == ControlType.ScrollBar || ct == ControlType.Slider ||
                        ct == ControlType.TabItem || ct == ControlType.DataItem)
                    {
                        return false;
                    }

                    bool isReadOnly = false;
                    bool hasValuePattern = false;
                    object vpObj;
                    if (focused.TryGetCurrentPattern(ValuePattern.Pattern, out vpObj))
                    {
                        var vp = vpObj as ValuePattern;
                        if (vp != null)
                        {
                            hasValuePattern = true;
                            isReadOnly = vp.Current.IsReadOnly;
                        }
                    }

                    if (isReadOnly)
                    {
                        return false;
                    }

                    if (ct == ControlType.Edit || hasValuePattern)
                    {
                        positiveUiaEditable = true;
                    }
                }
            }
            catch
            {
            }

            if (isExplicitPopupOrShell)
            {
                return positiveUiaEditable;
            }

            return positiveUiaEditable || hasRecentTypingWitness;
        }

        private static string TryReadFocusedEditableTextUia(bool requireTrailingTripleSpace)
        {
            try
            {
                AutomationElement focused = AutomationElement.FocusedElement;
                if (focused == null || focused.Current.IsPassword) return null;

                object vpObj;
                if (focused.TryGetCurrentPattern(ValuePattern.Pattern, out vpObj))
                {
                    var vp = vpObj as ValuePattern;
                    if (vp != null && !vp.Current.IsReadOnly)
                    {
                        string val = vp.Current.Value;
                        if (!string.IsNullOrWhiteSpace(val) && val.Length <= MaxInputDraftChars + 32)
                        {
                            if (!requireTrailingTripleSpace || HasTrailingTripleSpaceSignal(val))
                            {
                                return val;
                            }
                        }
                    }
                }

                ControlType ct = focused.Current.ControlType;
                if (ct == ControlType.Edit || ct == ControlType.Document)
                {
                    object tpObj;
                    if (focused.TryGetCurrentPattern(TextPattern.Pattern, out tpObj))
                    {
                        var tp = tpObj as TextPattern;
                        if (tp != null && tp.DocumentRange != null)
                        {
                            string docText = tp.DocumentRange.GetText(MaxInputDraftChars + 32);
                            if (!string.IsNullOrWhiteSpace(docText) && docText.Length <= MaxInputDraftChars + 32)
                            {
                                if (!requireTrailingTripleSpace || HasTrailingTripleSpaceSignal(docText))
                                {
                                    return docText;
                                }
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
    }
}
