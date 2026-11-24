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

        private static readonly Regex SecretTripwireRe = new Regex(
            @"-----BEGIN [A-Z ]*PRIVATE KEY-----|\b(?:sk-[A-Za-z0-9_-]{24,}|gh[pousr]_[A-Za-z0-9]{30,})\b",
            RegexOptions.Compiled);

        private static readonly HashSet<string> NonEditableViewerOrMediaProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "sumatrapdf", "acrord32", "acrobat", "foxitreader", "foxitpdfreader",
            "vlc", "mpv", "mpc-hc", "mpc-hc64", "mpc-be", "mpc-be64", "wmplayer",
            "screensketch", "dllhost", "rundll32"
        };

        private static readonly HashSet<string> NonEditableViewerWindowClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CabinetWClass", "ExploreWClass", "Progman", "WorkerW", "Shell_TrayWnd",
            "Shell_SecondaryTrayWnd", "SUMATRA_PDF_FRAME", "AcrobatSDIWindow", "MediaPlayerClassicW"
        };

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private readonly IForegroundGuard _guard;
        private readonly IHookService _hookService;
        private readonly ITranslationEngine _engine;
        private int _busyFlag;
        private InputTranslateTelemetrySnapshot _lastTelemetry;

        public event Action<InputTranslateTelemetrySnapshot> TelemetryRecorded;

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

        public InputTranslateTelemetrySnapshot LastTelemetry
        {
            get { return _lastTelemetry; }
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

                // Allow async WinUI3 / Qt / Chromium / WeChat input queues to commit the 3rd physical space character
                if (triggeredByTripleSpace)
                {
                    await Task.Delay(35, cancellationToken).ConfigureAwait(false);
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
                    // Never send synthetic Ctrl+A / Ctrl+C to terminals or IDEs even on explicit Alt+I!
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

                    // P1-3 (Smart Negative Exclusion): Block non-editable shell/PDF/media viewers & explicit buttons/list-items BEFORE Ctrl+A -> Ctrl+C,
                    // while allowing Win11 WinUI3 Notepad, WeChat (Qt/Pane/Window), Feishu, Telegram, Discord, Word, WPF, and Electron!
                    if (triggeredByTripleSpace && !HasEditableFocusOrCaretForTripleSpace(eval.Foreground, targetHwnd))
                    {
                        RecordTelemetry(trigName, "suppressed-non-editable-viewer", false, "Allowed", fgProc, fgCls, "none", 0, 0, sw.ElapsedMilliseconds);
                        return new InputQuickTranslateResultDto
                        {
                            Ok = false,
                            ClipboardRestoredCleanly = true,
                            ErrorMessage = "当前焦点非可编辑输入框，已安全跳过三击空格。"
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
                                await Task.Delay(35, cancellationToken).ConfigureAwait(false);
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

                            // P0-1: ONLY read clipboard when sequence number actually changed! Never translate pre-existing clipboard!
                            rawDraft = changed ? ClipboardTransactionHelper.TryReadText() : string.Empty;
                        }
                        finally
                        {
                            // P1-1 & R2-1: Immediately restore clipboard BEFORE network translation, ONLY if Ctrl+C actually changed it!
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

                // P1-3: When triggered by Triple-Space, verify draft ends with >= 2 spaces (ignoring trailing \r/\n/\u200B)!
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

                // 4. Phase C: Re-verify foreground & modifiers, fresh snapshot, undo-preserving Ctrl+A -> Ctrl+V, sequence-guarded restore!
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
                        ErrorMessage = "等待翻译期间焦点已切换，为防止误粘贴已自动取消替换。"
                    };
                }

                bool pasteModsOk = await Win32SyntheticKeyboard.WaitForModifiersReleaseAsync(160, cancellationToken).ConfigureAwait(false);
                if (!pasteModsOk || GetForegroundWindow() != targetHwnd)
                {
                    RecordTelemetry(trigName, "paste-modifiers-or-focus-aborted", false, "Allowed", fgProc, fgCls, extractMethod, rawLen, cleanLen, sw.ElapsedMilliseconds);
                    return new InputQuickTranslateResultDto
                    {
                        Ok = false,
                        OriginalDraft = cleanDraft,
                        TranslatedDraft = transRes.TranslatedText,
                        ResolvedTargetLang = targetLang,
                        ClipboardRestoredCleanly = true,
                        ErrorMessage = "修饰键按下或焦点变化，已取消粘贴替换。"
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
                        await Task.Delay(30, CancellationToken.None).ConfigureAwait(false);
                        Win32SyntheticKeyboard.SendCtrlChord(Win32SyntheticKeyboard.VK_V);
                    }
                    finally
                    {
                        if (pasteScope != null) pasteScope.Dispose();
                    }

                    await Task.Delay(120, CancellationToken.None).ConfigureAwait(false);
                    pasteRestoreOk = ClipboardTransactionHelper.RestoreSnapshotIfSequenceMatches(pasteSnap, seqAfterOurWrite);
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
            finally
            {
                Interlocked.Exchange(ref _busyFlag, 0);
            }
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

        public static bool IsNonEditableViewerOrMediaSnapshot(ForegroundAppSnapshot fg)
        {
            if (fg == null)
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(fg.WindowClassName) &&
                NonEditableViewerWindowClasses.Contains(fg.WindowClassName.Trim()))
            {
                return true;
            }
            string stem = ForegroundGuard.NormalizeProcessStem(fg.ProcessName);
            if (stem.Length > 0)
            {
                if (NonEditableViewerOrMediaProcesses.Contains(stem) ||
                    stem.StartsWith("potplayer", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        // Smart negative exclusion:
        // - For shell / PDF / media viewers (Explorer CabinetWClass, SumatraPDF, Acrobat, VLC, PotPlayer, mpv),
        //   only allow when UIA explicitly confirms FocusedElement is an enabled non-password ControlType.Edit.
        // - For all normal desktop apps (Win11 WinUI3 Notepad, WeChat Qt/Duilib, Feishu, Telegram, Discord, Word, WPF),
        //   allow by default unless UIA explicitly reports a Password box or non-text Button/ListItem/TreeItem/MenuItem/ScrollBar!
        public static bool HasEditableFocusOrCaretForTripleSpace(ForegroundAppSnapshot fg, IntPtr targetHwnd)
        {
            if (targetHwnd == IntPtr.Zero)
            {
                return false;
            }

            bool isViewerOrShell = fg != null && IsNonEditableViewerOrMediaSnapshot(fg);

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
                    if (isViewerOrShell)
                    {
                        if (ct != ControlType.Edit)
                        {
                            return false;
                        }
                        object vpViewerObj;
                        if (focused.TryGetCurrentPattern(ValuePattern.Pattern, out vpViewerObj))
                        {
                            var vpViewer = vpViewerObj as ValuePattern;
                            if (vpViewer != null && vpViewer.Current.IsReadOnly)
                            {
                                return false;
                            }
                        }
                        return true;
                    }

                    if (ct == ControlType.Button || ct == ControlType.CheckBox ||
                        ct == ControlType.RadioButton || ct == ControlType.ListItem ||
                        ct == ControlType.TreeItem || ct == ControlType.MenuItem ||
                        ct == ControlType.Menu || ct == ControlType.MenuBar ||
                        ct == ControlType.ScrollBar || ct == ControlType.Slider ||
                        ct == ControlType.TabItem || ct == ControlType.DataItem)
                    {
                        return false;
                    }
                }
                else if (isViewerOrShell)
                {
                    return false;
                }
            }
            catch
            {
                if (isViewerOrShell)
                {
                    return false;
                }
            }

            return !isViewerOrShell;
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
