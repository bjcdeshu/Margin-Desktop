/**
 * Wire types mirroring `crates/contract/src/lib.rs` (frozen camelCase JSON).
 * Rust `Option<T>` without `skip_serializing_if` is emitted as `null`, so those
 * fields are typed `T | null` and we also tolerate `undefined`.
 */

export type SurfaceId = 'result-card' | 'quick-translate' | 'studio';

export type TranslationScene =
  | 'selection'
  | 'region-ocr'
  | 'quick-window'
  | 'launcher'
  | 'input'
  | 'vision'
  | 'service-test';

export type TranslationAction = 'translate' | 'explain' | 'summarize';
export type UiColorMode = 'system' | 'paper' | 'night';
export type ProviderPreset = 'openai' | 'deepseek' | 'zhipu' | 'anthropic' | 'deeplx' | 'google-free' | 'custom';
export type WireProtocol = 'openai-chat' | 'anthropic-messages' | 'deeplx' | 'google-web';

export type ErrorCode =
  | 'auth-denied'
  | 'rate-limited'
  | 'challenge-blocked'
  | 'provider-cooling'
  | 'timeout'
  | 'cancelled'
  | 'invalid-codec-output'
  | 'no-provider'
  | 'vision-unsupported'
  | 'ocr-unavailable'
  | 'network'
  | 'internal';

export type ThinkingPolicy =
  | { mode: 'low' }
  | { mode: 'provider-default' }
  | { mode: 'disabled' }
  | { mode: 'enabled'; budgetTokens?: number | null };

export type CircuitStateView =
  | { state: 'closed' }
  | { state: 'cooling'; untilEpochMs: number; remainingSecs: number; reason: string }
  | { state: 'half-open' };

export interface GlossaryEntry {
  k: string;
  /** Empty string keeps the source token untranslated. */
  v: string;
  domain?: string | null;
  caseSensitive?: boolean;
  enabled?: boolean;
  group?: string | null;
  note?: string | null;
}

export interface SceneRoutingConfig {
  webpage: string;
  input: string;
  subtitle: string;
  hover: string;
  selection: string;
  pdf: string;
  image: string;
}

export interface HotkeySettings {
  regionTranslate: string;
  directSelection: string;
  quickWindow: string;
  inputQuickTranslate: string;
}

export interface DesktopPreferences {
  browserAutoYield: boolean;
  suppressTripleSpaceInSensitiveApps: boolean;
  smartClipboardEnabled: boolean;
  autoVisionOnEmptyOcr: boolean;
  startWithWindows: boolean;
  ocrIdleUnloadSecs: number;
  webviewIdleDisposeSecs: number;
  studioIdleDisposeSecs: number;
  inheritWebStyleGuide: boolean;
  desktopStyleGuide?: string | null;
  persistEncryptedCache: boolean;
  readingFontSize: number;
  hotkeys: HotkeySettings;
  lastSyncAtUtc?: string | null;
  lastSyncWebVersion?: string | null;
  pausedHooks: boolean;
}

export interface RuntimeStatusSnapshot {
  pid: number;
  version: string;
  hostMode: string;
  connectedWinshun: boolean;
  workingSetMb: number;
  ocrEngineLabel: string;
  ocrLoaded: boolean;
  cacheBytes: number;
  hooksActive: boolean;
  hooksPaused: boolean;
  browserAutoYield: boolean;
  updatedAtUtc: string;
}

export interface ChannelHealthCard {
  slotLabel: string;
  providerId: string;
  providerName: string;
  model: string;
  fallbackLabel: string | null;
  circuit: CircuitStateView;
  p50Ms: number | null;
  recentLatenciesMs: number[];
  statusSummary: string;
}

export interface TodayStats {
  totalRuns: number;
  selectionRuns: number;
  inputRuns: number;
  avgLatencyMs: number | null;
  glossaryHits: number;
  glossaryKeepOriginalHits: number;
  failoverCount: number;
}

export interface RedactedProviderView {
  id: string;
  name: string;
  preset: ProviderPreset;
  protocol: WireProtocol;
  enabled: boolean;
  baseUrlDisplay: string;
  model: string;
  models: string[];
  fallbackProviderId: string | null;
  maskedKey: string;
  keyCount: number;
  supportsVision: boolean;
  thinkingPolicy: ThinkingPolicy;
  circuit: CircuitStateView;
}

export type SyncDiffKind = 'add' | 'mod' | 'del' | 'same';

export interface SyncDiffRow {
  kind: SyncDiffKind | string;
  category: string;
  label: string;
  detail: string;
}

export interface SyncPreviewDiff {
  sourceLabel: string;
  schemaVersion: number;
  providersAdded: number;
  providersUpdated: number;
  routingChanged: number;
  glossaryAdded: number;
  glossaryUpdated: number;
  conflicts: number;
  hasSecrets: boolean;
  endpointChangeWarnings: string[];
  unsupportedFields: string[];
  rows: SyncDiffRow[];
}

export interface SelectionSettings {
  enabled: boolean;
  triggerMode: 'icon' | 'dot' | 'instant' | 'off';
}

export interface DesktopSettingsPatch {
  selection?: SelectionSettings;
  uiColorMode?: UiColorMode;
  targetLang?: string;
  browserAutoYield?: boolean;
  suppressTripleSpaceInSensitiveApps?: boolean;
  smartClipboardEnabled?: boolean;
  autoVisionOnEmptyOcr?: boolean;
  pausedHooks?: boolean;
  startWithWindows?: boolean;
  ocrIdleUnloadSecs?: number;
  webviewIdleDisposeSecs?: number;
  /** Send a string; an empty string clears the desktop style guide. */
  desktopStyleGuide?: string;
  routing?: SceneRoutingConfig;
  hotkeys?: HotkeySettings;
}

// ---------------------------------------------------------------------------
// Web -> Host
// ---------------------------------------------------------------------------

export type WebToHostMessage =
  | { type: 'uiReady'; surface: SurfaceId; generation: number }
  | { type: 'copyText'; text: string }
  | { type: 'closeSurface'; surface: SurfaceId }
  | { type: 'minimizeSurface'; surface: SurfaceId }
  | { type: 'startDragSurface'; surface: SurfaceId }
  | { type: 'startResizeSurface'; surface: SurfaceId }
  | { type: 'togglePin'; surface: SurfaceId; pinned: boolean }
  | {
      type: 'runTranslate';
      runId: string;
      scene: TranslationScene;
      action: TranslationAction;
      text: string;
      sourceLang: string;
      targetLang: string;
      imageToken: string | null;
      useVision: boolean;
      bypassCache: boolean;
    }
  | { type: 'cancelRun'; runId: string }
  | { type: 'pasteImageBase64'; surface: SurfaceId; dataBase64: string }
  | { type: 'clearImageAttachment'; surface: SurfaceId }
  | { type: 'saveGlossaryTerm'; entry: GlossaryEntry }
  | { type: 'deleteGlossaryTerm'; k: string; domain?: string | null }
  | { type: 'updateSettings'; patch: DesktopSettingsPatch }
  | {
      type: 'updateProviderFallback';
      providerId: string;
      fallbackProviderId: string | null;
      thinkingPolicy: ThinkingPolicy | null;
      enabled: boolean | null;
    }
  | { type: 'testProvider'; providerId: string }
  | { type: 'previewImportJson'; rawJson: string }
  | { type: 'confirmImportJson'; rawJson: string; preserveCredentials: boolean; allowEndpointChange: boolean }
  | { type: 'pickImportFile' }
  | { type: 'clearCache' }
  | { type: 'openStudio'; panel: string | null }
  | { type: 'triggerRegionCapture' };

// ---------------------------------------------------------------------------
// Host -> Web
// ---------------------------------------------------------------------------

export interface ResultRunStartedMsg {
  type: 'resultRunStarted';
  runId: string;
  scene: TranslationScene;
  action: TranslationAction;
  sourceText: string;
  targetLang: string;
  ocrBadge: string | null;
  imageToken: string | null;
  imageDataUrl: string | null;
  imageWidth: number | null;
  imageHeight: number | null;
  canVision: boolean;
}

export interface ResultRunDeltaMsg {
  type: 'resultRunDelta';
  runId: string;
  accumulatedText: string;
  providerLabel: string;
  failoverFrom: string | null;
}

export interface ResultRunCompletedMsg {
  type: 'resultRunCompleted';
  runId: string;
  resolvedTargetLang?: string | null;
  translatedText: string;
  providerLabel: string;
  elapsedMs: number;
  cached: boolean;
  failoverFrom: string | null;
  fallbackNote: string | null;
}

export interface ResultRunFailedMsg {
  type: 'resultRunFailed';
  runId: string;
  code: ErrorCode;
  message: string;
  canVision: boolean;
  retryable: boolean;
}

export interface QuickInitSnapshotMsg {
  type: 'quickInitSnapshot';
  text: string;
  targetLang: string;
  imageToken: string | null;
  imageDataUrl: string | null;
  imageWidth: number | null;
  imageHeight: number | null;
  ocrBadge: string | null;
  autoTrigger: boolean;
  canVision: boolean;
}

export interface StudioSnapshotMsg {
  type: 'studioSnapshot';
  runtime: RuntimeStatusSnapshot;
  uiColorMode: UiColorMode;
  targetLang: string;
  routing: SceneRoutingConfig;
  selection: SelectionSettings;
  desktop: DesktopPreferences;
  providers: RedactedProviderView[];
  healthCards: ChannelHealthCard[];
  todayStats: TodayStats;
  glossary: GlossaryEntry[];
  activePanel: string | null;
}

export interface ImportPreviewReadyMsg {
  type: 'importPreviewReady';
  diff: SyncPreviewDiff;
  rawJson: string;
}

export type HostToWebMessage =
  | { type: 'themeChanged'; dark: boolean; mode: UiColorMode }
  | ResultRunStartedMsg
  | ResultRunDeltaMsg
  | ResultRunCompletedMsg
  | ResultRunFailedMsg
  | QuickInitSnapshotMsg
  | StudioSnapshotMsg
  | ImportPreviewReadyMsg
  | { type: 'importApplied'; ok: boolean; message: string }
  | { type: 'providerTestResult'; providerId: string; ok: boolean; latencyMs: number; message: string }
  | { type: 'toast'; level: 'info' | 'ok' | 'warn' | 'error' | string; message: string };

export type RunMessage = ResultRunStartedMsg | ResultRunDeltaMsg | ResultRunCompletedMsg | ResultRunFailedMsg;

// ---------------------------------------------------------------------------
// Surface plumbing
// ---------------------------------------------------------------------------

export type SendFn = (msg: WebToHostMessage) => void;

export interface SurfaceContext {
  send: SendFn;
  surface: SurfaceId;
  generation: number;
  /** True when running inside the Rust host (window.ipc present). */
  hosted: boolean;
}

export interface SurfaceController {
  readonly el: HTMLElement;
  handle(msg: HostToWebMessage): void;
  destroy(): void;
}
