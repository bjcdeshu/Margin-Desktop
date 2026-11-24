using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MarginDesktop.Contracts
{
    // =========================================================================
    // 1. Physical Screen Geometry & Per-Monitor DPI v2 Primitives
    // =========================================================================

    public struct PhysicalPoint
    {
        public int X;
        public int Y;

        public PhysicalPoint(int x, int y)
        {
            X = x;
            Y = y;
        }
    }

    public struct PhysicalRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public PhysicalRect(int left, int top, int right, int bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }

        public static PhysicalRect FromXYWH(int x, int y, int width, int height)
        {
            return new PhysicalRect(x, y, x + width, y + height);
        }

        public int Width
        {
            get { return Right - Left; }
        }

        public int Height
        {
            get { return Bottom - Top; }
        }

        public bool IsEmpty
        {
            get { return Right <= Left || Bottom <= Top; }
        }
    }

    public sealed class MonitorDescriptor
    {
        public IntPtr Handle { get; set; }
        public PhysicalRect Bounds { get; set; }
        public PhysicalRect SafeWorkArea { get; set; }
        public int DpiX { get; set; }
        public int DpiY { get; set; }
        public bool IsPrimary { get; set; }

        public double ScaleFactor
        {
            get { return DpiX > 0 ? (DpiX / 96.0) : 1.0; }
        }
    }

    // =========================================================================
    // 2. Margin Translation Brain, Providers, Glossaries & Streaming Session
    // =========================================================================

    public enum TranslationScene
    {
        Selection = 0,
        Input = 1,
        Image = 2,
        QuickWindow = 3,
        ServiceTest = 4
    }

    public enum TranslationActionKind
    {
        Translate = 0,
        Explain = 1,
        Summarize = 2,
        VisionRefine = 3
    }

    public enum TranslationErrorKind
    {
        None = 0,
        Cancelled = 1,
        NoUsableProvider = 2,
        NeedsSecret = 3,
        VisionUnsupported = 4,
        AuthError = 5,
        RateLimit = 6,
        BadRequest = 7,
        UpstreamError = 8,
        NetworkError = 9,
        Timeout = 10,
        InvalidResponse = 11,
        Truncated = 12
    }

    public enum CacheHitKind
    {
        None = 0,
        MemoryL1 = 1,
        DiskL2 = 2
    }

    public sealed class GlossaryTermDto
    {
        public string K { get; set; }
        /// <summary>Empty string "" preserves source term K verbatim per Margin spec.</summary>
        public string V { get; set; }
        public string Domain { get; set; }
        public bool CaseSensitive { get; set; }
        public bool Enabled { get; set; }
        public string Group { get; set; }
        public string Note { get; set; }

        public GlossaryTermDto()
        {
            K = string.Empty;
            V = string.Empty;
            Domain = string.Empty;
            Enabled = true;
            Group = string.Empty;
            Note = string.Empty;
        }
    }

    public sealed class TranslationRequestDto
    {
        public string RequestId { get; set; }
        public TranslationScene Scene { get; set; }
        public TranslationActionKind Action { get; set; }
        public string SourceText { get; set; }
        /// <summary>Non-null PNG bytes triggers Multimodal Vision LLM translation.</summary>
        public byte[] ImagePng { get; set; }
        public string SourceLang { get; set; }
        public string TargetLang { get; set; }
        public string ProviderId { get; set; }
        public bool PreferStream { get; set; }
        public bool BypassCache { get; set; }
        public string ContextDomainOrApp { get; set; }

        public TranslationRequestDto()
        {
            RequestId = Guid.NewGuid().ToString("N");
            Scene = TranslationScene.Selection;
            Action = TranslationActionKind.Translate;
            SourceText = string.Empty;
            SourceLang = "auto";
            TargetLang = "zh-CN";
            PreferStream = true;
            ContextDomainOrApp = string.Empty;
        }
    }

    public sealed class TranslationDiagnosticDto
    {
        public string ProviderId { get; set; }
        public string ProviderName { get; set; }
        public string Protocol { get; set; }
        public string Model { get; set; }
        public string EndpointOrigin { get; set; }
        public int HttpStatus { get; set; }
        public int Attempts { get; set; }
        public int LatencyMs { get; set; }
        public string TemperatureTrace { get; set; }
        public bool Streamed { get; set; }
        public CacheHitKind CacheHit { get; set; }
        public string SanitizedError { get; set; }

        public TranslationDiagnosticDto()
        {
            ProviderId = string.Empty;
            ProviderName = string.Empty;
            Protocol = string.Empty;
            Model = string.Empty;
            EndpointOrigin = string.Empty;
            TemperatureTrace = "omitted-default";
            SanitizedError = string.Empty;
        }
    }

    public sealed class TranslationResultDto
    {
        public bool Ok { get; set; }
        public string RequestId { get; set; }
        public string TranslatedText { get; set; }
        public string DetectedSourceLang { get; set; }
        public string ResolvedTargetLang { get; set; }
        public TranslationErrorKind ErrorKind { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorMessage { get; set; }
        public bool Retryable { get; set; }
        public List<GlossaryTermDto> MatchedGlossary { get; set; }
        public TranslationDiagnosticDto Diagnostic { get; set; }

        public TranslationResultDto()
        {
            RequestId = string.Empty;
            TranslatedText = string.Empty;
            DetectedSourceLang = "auto";
            ResolvedTargetLang = "zh-CN";
            ErrorCode = string.Empty;
            ErrorMessage = string.Empty;
            MatchedGlossary = new List<GlossaryTermDto>();
            Diagnostic = new TranslationDiagnosticDto();
        }
    }

    public sealed class TranslationStreamProgressEventArgs : EventArgs
    {
        public string RequestId { get; set; }
        /// <summary>Full decoded translation snapshot so far (safe with YAML/JSON codecs and glossary restoration).</summary>
        public string TextSoFar { get; set; }
        /// <summary>Optional raw incremental delta when streaming plain text.</summary>
        public string Delta { get; set; }
        public string RouteLabel { get; set; }

        public TranslationStreamProgressEventArgs(string requestId, string textSoFar, string delta, string routeLabel)
        {
            RequestId = requestId ?? string.Empty;
            TextSoFar = textSoFar ?? string.Empty;
            Delta = delta ?? string.Empty;
            RouteLabel = routeLabel ?? string.Empty;
        }
    }

    public sealed class TranslationCompletedEventArgs : EventArgs
    {
        public TranslationResultDto Result { get; private set; }

        public TranslationCompletedEventArgs(TranslationResultDto result)
        {
            Result = result;
        }
    }

    public interface ITranslationSession : IDisposable
    {
        string RequestId { get; }
        TranslationRequestDto Request { get; }
        bool IsCompleted { get; }
        Task<TranslationResultDto> Completion { get; }
        event EventHandler<TranslationStreamProgressEventArgs> Progress;
        event EventHandler<TranslationCompletedEventArgs> Completed;
        void Start();
        void Cancel();
    }

    public interface ITranslationEngine
    {
        ITranslationSession CreateSession(TranslationRequestDto request);
        Task<TranslationResultDto> TranslateAsync(TranslationRequestDto request, Action<TranslationStreamProgressEventArgs> onProgress, CancellationToken cancellationToken);
        bool SupportsVision(string providerIdOrNull, out string unavailableReason);
        string ResolveTargetLanguage(TranslationScene scene, string sourceText);
        Task<TranslationResultDto> TestChannelAsync(string providerId, string overrideModelOrNull, CancellationToken cancellationToken);
    }

    // =========================================================================
    // 3. Settings, Margin v2/v1 Config Import & DPAPI Secret State
    // =========================================================================

    public enum SecretProtectionState
    {
        NotRequired = 0,
        EncryptedPresent = 1,
        Missing = 2,
        RedactedPlaceholder = 3,
        Undecryptable = 4
    }

    public enum ImportedConfigFormat
    {
        Unknown = 0,
        MarginV2 = 1,
        LegacyV1 = 2
    }

    public sealed class ChannelSummaryDto
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Preset { get; set; }
        public string Protocol { get; set; }
        public string BaseUrl { get; set; }
        public string Model { get; set; }
        public string MaskedKey { get; set; }
        public int ApiKeyCount { get; set; }
        public bool Enabled { get; set; }
        public bool SupportsVision { get; set; }
        public SecretProtectionState SecretState { get; set; }

        public ChannelSummaryDto()
        {
            Id = string.Empty;
            Name = string.Empty;
            Preset = "openai";
            Protocol = "openai-chat";
            BaseUrl = string.Empty;
            Model = string.Empty;
            MaskedKey = string.Empty;
        }
    }

    public sealed class MarginConfigImportSummaryDto
    {
        public bool Ok { get; set; }
        public ImportedConfigFormat Format { get; set; }
        public string SummaryMessage { get; set; }
        public int ProvidersImported { get; set; }
        public int AssistantsImported { get; set; }
        public int GlossaryImported { get; set; }
        public int KeepOriginalTermCount { get; set; }
        public bool HasRedactedSecrets { get; set; }
        public bool EncryptedWithDpapi { get; set; }
        public string ActiveTranslationSummary { get; set; }
        public string ActiveVisionSummary { get; set; }
        public List<string> ChannelSummaries { get; set; }
        public List<string> Warnings { get; set; }

        public MarginConfigImportSummaryDto()
        {
            SummaryMessage = string.Empty;
            ActiveTranslationSummary = string.Empty;
            ActiveVisionSummary = string.Empty;
            ChannelSummaries = new List<string>();
            Warnings = new List<string>();
        }
    }

    public interface ISettingsService
    {
        string DataDirectory { get; }
        event EventHandler SettingsChanged;
        MarginConfigImportSummaryDto ImportMarginJson(string rawJson);
        string ExportMarginJson(bool includeSecrets);
        void UpsertGlossaryTerm(string sourceTerm, string targetTerm, string domain, bool caseSensitive);
        void RemoveGlossaryTerm(string sourceTerm, string domain);
    }

    // =========================================================================
    // 4. Screen Capture & Win11 Offline OCR (Zero Clipboard Mutation)
    // =========================================================================

    public sealed class OcrLineDto
    {
        public string Text { get; set; }
        public PhysicalRect Bounds { get; set; }

        public OcrLineDto()
        {
            Text = string.Empty;
        }
    }

    public sealed class OcrRecognitionResultDto
    {
        public bool Ok { get; set; }
        public bool IsEmpty { get; set; }
        public string Text { get; set; }
        public string LanguageTag { get; set; }
        public int ElapsedMs { get; set; }
        public string ErrorMessage { get; set; }
        public List<OcrLineDto> Lines { get; set; }

        public OcrRecognitionResultDto()
        {
            Text = string.Empty;
            LanguageTag = string.Empty;
            ErrorMessage = string.Empty;
            Lines = new List<OcrLineDto>();
        }
    }

    public interface IScreenCaptureOcrService
    {
        IList<MonitorDescriptor> GetMonitors();
        byte[] CaptureScreenRectPng(PhysicalRect physicalRect, out int pixelWidth, out int pixelHeight);
        IList<string> GetAvailableOcrLanguages();
        Task<OcrRecognitionResultDto> RecognizePngAsync(byte[] pngBytes, string preferredLanguageOrAuto, CancellationToken cancellationToken);
    }

    // =========================================================================
    // 5. Foreground App, Browser Auto-Yield & Triple-Space Safety Guard
    // =========================================================================

    public enum DesktopTriggerKind
    {
        SelectionToolbar = 0,
        DirectSelectionHotkey = 1,
        RegionCaptureHotkey = 2,
        QuickWindowHotkey = 3,
        InputTripleSpace = 4,
        InputHotkey = 5
    }

    public enum GuardSuppressionReason
    {
        Allowed = 0,
        FeatureDisabled = 1,
        BrowserAutoYield = 2,
        TerminalBlacklisted = 3,
        IdeOrCodeEditorBlacklisted = 4,
        PasswordManagerBlacklisted = 5,
        PasswordFieldDetected = 6,
        FullscreenAppOrGame = 7,
        ElevatedProcess = 8,
        OwnMarginWindow = 9,
        UserCustomBlacklist = 10
    }

    public sealed class ForegroundAppSnapshot
    {
        public IntPtr Hwnd { get; set; }
        public int ProcessId { get; set; }
        /// <summary>Lowercase process executable stem without .exe (e.g. "chrome", "msedge", "code").</summary>
        public string ProcessName { get; set; }
        public string WindowClassName { get; set; }
        public string WindowTitle { get; set; }
        public PhysicalRect WindowBounds { get; set; }
        public bool IsFullscreen { get; set; }
        public bool IsOwnWindow { get; set; }

        public ForegroundAppSnapshot()
        {
            ProcessName = string.Empty;
            WindowClassName = string.Empty;
            WindowTitle = string.Empty;
        }
    }

    public sealed class GuardEvaluation
    {
        public bool Allowed { get; set; }
        public GuardSuppressionReason Reason { get; set; }
        public ForegroundAppSnapshot Foreground { get; set; }

        public static GuardEvaluation Allow(ForegroundAppSnapshot fg)
        {
            var g = new GuardEvaluation();
            g.Allowed = true;
            g.Reason = GuardSuppressionReason.Allowed;
            g.Foreground = fg;
            return g;
        }

        public static GuardEvaluation Suppress(GuardSuppressionReason reason, ForegroundAppSnapshot fg)
        {
            var g = new GuardEvaluation();
            g.Allowed = false;
            g.Reason = reason;
            g.Foreground = fg;
            return g;
        }
    }

    public interface IForegroundGuard
    {
        ForegroundAppSnapshot GetForegroundSnapshot();
        GuardEvaluation Evaluate(DesktopTriggerKind trigger, bool inspectFocusedPasswordControl);
        bool IsYieldedBrowserProcess(string processName);
        bool IsTripleSpaceBlacklistedProcess(string processName);
    }

    // =========================================================================
    // 6. 240Hz-Safe Dedicated Hook Thread, Hotkeys & Input Quick-Translate
    // =========================================================================

    public enum HotkeySlot
    {
        RegionTranslate = 1,
        DirectSelection = 2,
        QuickWindow = 3,
        InputQuickTranslate = 4
    }

    public sealed class MouseSelectionCompletedEventArgs : EventArgs
    {
        public PhysicalPoint DownPoint { get; private set; }
        public PhysicalPoint UpPoint { get; private set; }
        public bool IsMultiClick { get; private set; }
        public int TimestampTick { get; private set; }

        public MouseSelectionCompletedEventArgs(PhysicalPoint downPoint, PhysicalPoint upPoint, bool isMultiClick, int timestampTick)
        {
            DownPoint = downPoint;
            UpPoint = upPoint;
            IsMultiClick = isMultiClick;
            TimestampTick = timestampTick;
        }
    }

    public sealed class PointerDownOutsideEventArgs : EventArgs
    {
        public PhysicalPoint Point { get; private set; }

        public PointerDownOutsideEventArgs(PhysicalPoint point)
        {
            Point = point;
        }
    }

    public sealed class HotkeyTriggeredEventArgs : EventArgs
    {
        public HotkeySlot Slot { get; private set; }
        public PhysicalPoint Cursor { get; private set; }

        public HotkeyTriggeredEventArgs(HotkeySlot slot, PhysicalPoint cursor)
        {
            Slot = slot;
            Cursor = cursor;
        }
    }

    public interface IHookService : IDisposable
    {
        bool IsRunning { get; }
        bool SelectionHookEnabled { get; set; }
        bool TripleSpaceHookEnabled { get; set; }
        int TripleSpaceWindowMs { get; set; }
        void Start();
        void Stop();
        IDisposable BeginSyntheticInputScope();
        event EventHandler<MouseSelectionCompletedEventArgs> MouseSelectionCompleted;
        event EventHandler<PointerDownOutsideEventArgs> PointerPressed;
        event EventHandler TripleSpaceTriggered;
    }

    public interface IHotkeyService : IDisposable
    {
        bool RegisterOrUpdate(HotkeySlot slot, string gestureText, out string errorMessage);
        void Unregister(HotkeySlot slot);
        void SetBrowserYieldSuspended(bool browserForeground);
        event EventHandler<HotkeyTriggeredEventArgs> HotkeyTriggered;
    }

    public enum SelectionExtractMethod
    {
        None = 0,
        UiaTextPattern = 1,
        UiaValuePattern = 2,
        GuardedClipboard = 3
    }

    public sealed class SelectionExtractResultDto
    {
        public bool Ok { get; set; }
        public string Text { get; set; }
        public SelectionExtractMethod Method { get; set; }
        public PhysicalRect AnchorRect { get; set; }
        public bool HasAnchorRect { get; set; }
        public bool ClipboardRestoredCleanly { get; set; }

        public SelectionExtractResultDto()
        {
            Text = string.Empty;
            ClipboardRestoredCleanly = true;
        }
    }

    public interface ISelectionExtractor
    {
        Task<SelectionExtractResultDto> ExtractAsync(PhysicalPoint releaseCursor, bool allowClipboardFallback, CancellationToken cancellationToken);
    }

    public sealed class InputQuickTranslateResultDto
    {
        public bool Ok { get; set; }
        public GuardSuppressionReason SuppressionReason { get; set; }
        public string OriginalDraft { get; set; }
        public string TranslatedDraft { get; set; }
        public string ResolvedTargetLang { get; set; }
        public bool ClipboardRestoredCleanly { get; set; }
        public string ErrorMessage { get; set; }

        public InputQuickTranslateResultDto()
        {
            OriginalDraft = string.Empty;
            TranslatedDraft = string.Empty;
            ResolvedTargetLang = string.Empty;
            ClipboardRestoredCleanly = true;
            ErrorMessage = string.Empty;
        }
    }

    public interface IInputQuickTranslator
    {
        bool IsBusy { get; }
        Task<InputQuickTranslateResultDto> TranslateFocusedInputAsync(bool triggeredByTripleSpace, CancellationToken cancellationToken);
    }

    // =========================================================================
    // 7. Single-Instance NamedPipe IPC Commands
    // =========================================================================

    public static class CliPipeCommands
    {
        public const string Region = "region";
        public const string Quick = "quick";
        public const string Settings = "settings";
        public const string Quit = "quit";
    }
}
