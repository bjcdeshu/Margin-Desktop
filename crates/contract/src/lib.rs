#![forbid(unsafe_code)]

use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;
use thiserror::Error;

pub const CONFIG_SCHEMA_VERSION: u32 = 2;
pub const DESKTOP_VERSION: &str = env!("CARGO_PKG_VERSION");
pub const PINNED_WEB_EXTENSION_ID: &str = "gdkbmfndollgfmblnielgfdpeoabekbf";
pub const NATIVE_MESSAGING_HOST_NAME: &str = "com.margin.desktop";

// ---------------------------------------------------------------------------
// 1. Margin Web v2.4.6 Shared Protocol & Config Models
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum WireProtocol {
    #[default]
    OpenaiChat,
    AnthropicMessages,
    Deeplx,
    GoogleWeb,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum ProviderPreset {
    Openai,
    Deepseek,
    Zhipu,
    Anthropic,
    Deeplx,
    GoogleFree,
    #[default]
    Custom,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum PromptCodecId {
    #[default]
    Yaml,
    Delimiter,
    JsonBatch,
    SingleText,
}

/// Execution scene — deliberately decoupled from `RoutingSlot` so QuickWindow
/// and WinShun Launcher ALWAYS use DirectPlain while inheriting main routing.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum TranslationScene {
    Selection,
    RegionOcr,
    QuickWindow,
    Launcher,
    Input,
    Vision,
    ServiceTest,
}

impl TranslationScene {
    pub fn routing_slot(self) -> RoutingSlot {
        match self {
            Self::Selection | Self::RegionOcr => RoutingSlot::Selection,
            Self::QuickWindow | Self::Launcher => RoutingSlot::Webpage,
            Self::Input => RoutingSlot::Input,
            Self::Vision => RoutingSlot::Image,
            Self::ServiceTest => RoutingSlot::Webpage,
        }
    }

    pub fn uses_direct_plain(self) -> bool {
        matches!(
            self,
            Self::Selection
                | Self::RegionOcr
                | Self::QuickWindow
                | Self::Launcher
                | Self::Input
                | Self::ServiceTest
        )
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum RoutingSlot {
    Webpage,
    Input,
    Selection,
    Image,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum TranslationAction {
    #[default]
    Translate,
    Explain,
    Summarize,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum UiColorMode {
    #[default]
    System,
    Paper,
    Night,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum SelectionTriggerMode {
    Off,
    #[default]
    Icon,
    Dot,
    Instant,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum StreamMode {
    #[default]
    Auto,
    On,
    Off,
}

#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize)]
#[serde(tag = "mode", rename_all = "kebab-case")]
pub enum TemperaturePolicy {
    #[default]
    Omit,
    Custom {
        value: f64,
        #[serde(default, rename = "forceOnReasoning")]
        force_on_reasoning: bool,
    },
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "mode", rename_all = "kebab-case")]
pub enum ThinkingPolicy {
    Low,
    #[default]
    ProviderDefault,
    Disabled,
    Enabled {
        #[serde(default, rename = "budgetTokens")]
        budget_tokens: Option<u32>,
    },
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ModelCapabilityEntry {
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub supports_temperature: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub supports_reasoning_effort: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub supports_reasoning_none: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub learned_from_status: Option<u16>,
    #[serde(default)]
    pub updated_at: i64,
}

pub type ModelCapabilityMap = BTreeMap<String, ModelCapabilityEntry>;

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ProviderConfig {
    pub id: String,
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub preset: ProviderPreset,
    #[serde(default)]
    pub protocol: WireProtocol,
    #[serde(default = "default_true")]
    pub enabled: bool,
    #[serde(default)]
    pub base_url: String,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub endpoints: Vec<String>,
    #[serde(default)]
    pub api_keys: Vec<String>,
    #[serde(default)]
    pub model: String,
    #[serde(default)]
    pub models: Vec<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub fallback_provider_id: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub assistant_id: Option<String>,
    #[serde(default)]
    pub enable_context: bool,
    #[serde(default)]
    pub enable_rich_html: bool,
    #[serde(default)]
    pub stream: StreamMode,
    #[serde(default = "default_rate_limit")]
    pub rate_limit_rps: f64,
    #[serde(default = "default_concurrency")]
    pub max_concurrency: u32,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub max_batch_count: Option<u32>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub max_subtitle_batch_count: Option<u32>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub max_chars_per_batch: Option<u32>,
    #[serde(default)]
    pub temperature_policy: TemperaturePolicy,
    #[serde(default)]
    pub thinking_policy: ThinkingPolicy,
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    pub extra_headers: BTreeMap<String, String>,
    #[serde(default)]
    pub supports_vision: bool,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AssistantConfig {
    pub id: String,
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub codec: PromptCodecId,
    #[serde(default)]
    pub enable_rich_html: bool,
    #[serde(default)]
    pub temperature_policy: TemperaturePolicy,
    #[serde(default = "default_batch_count")]
    pub max_batch_count: u32,
    #[serde(default = "default_batch_count")]
    pub max_subtitle_batch_count: u32,
    #[serde(default = "default_chars_per_batch")]
    pub max_chars_per_batch: u32,
    #[serde(default = "default_separator")]
    pub separator: String,
    #[serde(default)]
    pub system_prompt: String,
    #[serde(default)]
    pub prompt: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub multiple_system_prompt: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub multiple_prompt: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub input_prompt: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub selection_prompt: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub subtitle_prompt: Option<String>,
    #[serde(default)]
    pub env: BTreeMap<String, String>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct GlossaryEntry {
    pub k: String,
    /// Empty string `""` preserves source token `k` untranslated.
    #[serde(default)]
    pub v: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub domain: Option<String>,
    #[serde(default)]
    pub case_sensitive: bool,
    #[serde(default = "default_true")]
    pub enabled: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub group: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub note: Option<String>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SceneRoutingConfig {
    #[serde(default = "default_google_free")]
    pub webpage: String,
    #[serde(default = "default_inherit")]
    pub input: String,
    #[serde(default = "default_inherit")]
    pub subtitle: String,
    #[serde(default = "default_inherit")]
    pub hover: String,
    #[serde(default = "default_inherit")]
    pub selection: String,
    #[serde(default = "default_inherit")]
    pub pdf: String,
    #[serde(default = "default_inherit")]
    pub image: String,
}

impl Default for SceneRoutingConfig {
    fn default() -> Self {
        Self {
            webpage: default_google_free(),
            input: default_inherit(),
            subtitle: default_inherit(),
            hover: default_inherit(),
            selection: default_inherit(),
            pdf: default_inherit(),
            image: default_inherit(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct InputTranslateSettings {
    #[serde(default = "default_true")]
    pub enabled: bool,
    #[serde(default = "default_true")]
    pub triple_space_trigger: bool,
    #[serde(default = "default_triple_space_window_ms")]
    pub triple_space_window_ms: u32,
    #[serde(default = "default_en")]
    pub target_lang: String,
    #[serde(default = "default_zh_cn")]
    pub fallback_target_lang: String,
}

impl Default for InputTranslateSettings {
    fn default() -> Self {
        Self {
            enabled: true,
            triple_space_trigger: true,
            triple_space_window_ms: 600,
            target_lang: default_en(),
            fallback_target_lang: default_zh_cn(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SelectionSettings {
    #[serde(default = "default_true")]
    pub enabled: bool,
    #[serde(default)]
    pub trigger_mode: SelectionTriggerMode,
}

impl Default for SelectionSettings {
    fn default() -> Self {
        Self {
            enabled: true,
            trigger_mode: SelectionTriggerMode::Icon,
        }
    }
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WebpageSubsetSettings {
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub style_guide: Option<String>,
}

// ---------------------------------------------------------------------------
// 2. Desktop v2 Settings & Persisted State
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct HotkeySettings {
    #[serde(default = "default_hk_region")]
    pub region_translate: String,
    #[serde(default = "default_hk_direct")]
    pub direct_selection: String,
    #[serde(default = "default_hk_quick")]
    pub quick_window: String,
    #[serde(default = "default_hk_input")]
    pub input_quick_translate: String,
}

impl Default for HotkeySettings {
    fn default() -> Self {
        Self {
            region_translate: default_hk_region(),
            direct_selection: default_hk_direct(),
            quick_window: default_hk_quick(),
            input_quick_translate: default_hk_input(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DesktopPreferences {
    #[serde(default = "default_true")]
    pub browser_auto_yield: bool,
    #[serde(default = "default_true")]
    pub suppress_triple_space_in_sensitive_apps: bool,
    #[serde(default = "default_true")]
    pub smart_clipboard_enabled: bool,
    /// Explicit Vision opt-in: false by default so failed local OCR never silently uploads screenshots.
    #[serde(default)]
    pub auto_vision_on_empty_ocr: bool,
    #[serde(default)]
    pub start_with_windows: bool,
    #[serde(default = "default_ocr_idle_unload_secs")]
    pub ocr_idle_unload_secs: u64,
    #[serde(default = "default_webview_idle_dispose_secs")]
    pub webview_idle_dispose_secs: u64,
    #[serde(default = "default_studio_idle_dispose_secs")]
    pub studio_idle_dispose_secs: u64,
    #[serde(default = "default_true")]
    pub inherit_web_style_guide: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub desktop_style_guide: Option<String>,
    #[serde(default = "default_true")]
    pub persist_encrypted_cache: bool,
    #[serde(default = "default_font_size")]
    pub reading_font_size: f64,
    #[serde(default)]
    pub hotkeys: HotkeySettings,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub last_sync_at_utc: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub last_sync_web_version: Option<String>,
    #[serde(default)]
    pub paused_hooks: bool,
}

impl Default for DesktopPreferences {
    fn default() -> Self {
        Self {
            browser_auto_yield: true,
            suppress_triple_space_in_sensitive_apps: true,
            smart_clipboard_enabled: true,
            auto_vision_on_empty_ocr: false,
            start_with_windows: false,
            ocr_idle_unload_secs: 240,
            webview_idle_dispose_secs: 180,
            studio_idle_dispose_secs: 60,
            inherit_web_style_guide: true,
            desktop_style_guide: None,
            persist_encrypted_cache: true,
            reading_font_size: 14.5,
            hotkeys: HotkeySettings::default(),
            last_sync_at_utc: None,
            last_sync_web_version: None,
            paused_hooks: false,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DesktopSettings {
    #[serde(default = "default_schema_version")]
    pub schema_version: u32,
    #[serde(default)]
    pub ui_color_mode: UiColorMode,
    #[serde(default = "default_zh_cn")]
    pub interface_lang: String,
    #[serde(default = "default_auto")]
    pub source_lang: String,
    #[serde(default = "default_zh_cn")]
    pub target_lang: String,
    #[serde(default)]
    pub routing: SceneRoutingConfig,
    #[serde(default)]
    pub providers: BTreeMap<String, ProviderConfig>,
    #[serde(default)]
    pub provider_order: Vec<String>,
    #[serde(default)]
    pub assistants: BTreeMap<String, AssistantConfig>,
    #[serde(default)]
    pub glossary: Vec<GlossaryEntry>,
    #[serde(default)]
    pub enabled_glossary_packs: Vec<String>,
    #[serde(default)]
    pub prompt_system_version: Option<u32>,
    #[serde(default)]
    pub webpage: WebpageSubsetSettings,
    #[serde(default)]
    pub input: InputTranslateSettings,
    #[serde(default)]
    pub selection: SelectionSettings,
    #[serde(default)]
    pub desktop: DesktopPreferences,
}

// ---------------------------------------------------------------------------
// 3. Translation Execution, Health, Errors & Diagnostics
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum ErrorCode {
    AuthDenied,
    RateLimited,
    ChallengeBlocked,
    ProviderCooling,
    Timeout,
    Cancelled,
    InvalidCodecOutput,
    NoProvider,
    VisionUnsupported,
    OcrUnavailable,
    Network,
    Internal,
}

#[derive(Debug, Clone, Error, Serialize, Deserialize)]
#[error("{message}")]
#[serde(rename_all = "camelCase")]
pub struct MarginError {
    pub code: ErrorCode,
    pub message: String,
    #[serde(default)]
    pub retryable: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub http_status: Option<u16>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub retry_after_secs: Option<u64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub provider_id: Option<String>,
}

impl MarginError {
    pub fn new(code: ErrorCode, message: impl Into<String>) -> Self {
        Self {
            code,
            message: message.into(),
            retryable: matches!(
                code,
                ErrorCode::RateLimited
                    | ErrorCode::ChallengeBlocked
                    | ErrorCode::ProviderCooling
                    | ErrorCode::Timeout
                    | ErrorCode::Network
                    | ErrorCode::InvalidCodecOutput
            ),
            http_status: None,
            retry_after_secs: None,
            provider_id: None,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct TranslationRequest {
    pub run_id: String,
    pub scene: TranslationScene,
    #[serde(default)]
    pub action: TranslationAction,
    pub source_text: String,
    #[serde(default = "default_auto")]
    pub source_lang: String,
    pub target_lang: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub explicit_provider_id: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub image_png_base64: Option<String>,
    #[serde(default)]
    pub prefer_stream: bool,
    #[serde(default)]
    pub bypass_cache: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub deadline_ms: Option<u64>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct TranslationDelta {
    pub run_id: String,
    pub accumulated_text: String,
    pub provider_id: String,
    pub provider_label: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub failover_from: Option<String>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct TranslationResult {
    pub run_id: String,
    pub translated_text: String,
    pub provider_id: String,
    pub provider_label: String,
    pub elapsed_ms: u64,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub first_token_ms: Option<u64>,
    pub cached: bool,
    pub partial: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub failover_from: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub fallback_note: Option<String>,
    pub glossary_hits: u32,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "state", rename_all = "kebab-case")]
pub enum CircuitStateView {
    Closed,
    Cooling {
        #[serde(rename = "untilEpochMs")]
        until_epoch_ms: i64,
        #[serde(rename = "remainingSecs")]
        remaining_secs: u64,
        reason: String,
    },
    HalfOpen,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ChannelHealthCard {
    pub slot_label: String,
    pub provider_id: String,
    pub provider_name: String,
    pub model: String,
    pub fallback_label: Option<String>,
    pub circuit: CircuitStateView,
    pub p50_ms: Option<u64>,
    pub recent_latencies_ms: Vec<u64>,
    pub status_summary: String,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct TodayStats {
    pub total_runs: u64,
    pub selection_runs: u64,
    pub input_runs: u64,
    pub avg_latency_ms: Option<u64>,
    pub glossary_hits: u64,
    pub glossary_keep_original_hits: u64,
    pub failover_count: u64,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RuntimeStatusSnapshot {
    pub pid: u32,
    pub version: String,
    pub host_mode: String,
    pub connected_winshun: bool,
    pub working_set_mb: f64,
    pub ocr_engine_label: String,
    pub ocr_loaded: bool,
    pub cache_bytes: u64,
    pub hooks_active: bool,
    pub hooks_paused: bool,
    pub browser_auto_yield: bool,
    pub updated_at_utc: String,
}

// ---------------------------------------------------------------------------
// 4. Safe Redacted Views & Sync Diff Preview
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RedactedProviderView {
    pub id: String,
    pub name: String,
    pub preset: ProviderPreset,
    pub protocol: WireProtocol,
    pub enabled: bool,
    pub base_url_display: String,
    pub model: String,
    pub models: Vec<String>,
    pub fallback_provider_id: Option<String>,
    pub masked_key: String,
    pub key_count: usize,
    pub supports_vision: bool,
    pub thinking_policy: ThinkingPolicy,
    pub circuit: CircuitStateView,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SyncDiffRow {
    pub kind: String, // "add" | "mod" | "del" | "same"
    pub category: String,
    pub label: String,
    pub detail: String,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SyncPreviewDiff {
    pub source_label: String,
    pub schema_version: u32,
    pub providers_added: usize,
    pub providers_updated: usize,
    pub routing_changed: usize,
    pub glossary_added: usize,
    pub glossary_updated: usize,
    pub conflicts: usize,
    pub has_secrets: bool,
    pub endpoint_change_warnings: Vec<String>,
    pub unsupported_fields: Vec<String>,
    pub rows: Vec<SyncDiffRow>,
}

// ---------------------------------------------------------------------------
// 5. Geometry, Native Direct2D1 Overlays & WebView2 IPC Protocol
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PhysicalPoint {
    pub x: i32,
    pub y: i32,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PhysicalRect {
    pub left: i32,
    pub top: i32,
    pub width: i32,
    pub height: i32,
}

impl PhysicalRect {
    pub fn right(self) -> i32 {
        self.left + self.width
    }
    pub fn bottom(self) -> i32 {
        self.top + self.height
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum SurfaceId {
    ResultCard,
    QuickTranslate,
    Studio,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum InputPillMode {
    Translating,
    Done,
    Failover,
    Error,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "type", rename_all = "camelCase")]
pub enum NativeOverlayCommand {
    SetTheme {
        dark: bool,
    },
    /// Icon-only ultra-compact optical-glass toolbar (ZERO text labels).
    ShowToolbar {
        anchor: PhysicalPoint,
        selection_rect: PhysicalRect,
    },
    HideToolbar,
    /// 26 DIP click-through optical-glass micro-pill.
    ShowInputPill {
        anchor: PhysicalPoint,
        mode: InputPillMode,
        text: String,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        key_hint: Option<String>,
        auto_dismiss_ms: Option<u64>,
    },
    HideInputPill,
    StartRegionCapture,
    CancelRegionCapture,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "type", rename_all = "camelCase")]
pub enum NativeOverlayEvent {
    ToolbarAction {
        action: TranslationAction,
    },
    ToolbarOpenSettings,
    RegionCaptured {
        rect: PhysicalRect,
        png_bytes: Vec<u8>,
        pixel_width: u32,
        pixel_height: u32,
    },
    RegionCancelled,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DesktopSettingsPatch {
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub selection: Option<SelectionSettings>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub ui_color_mode: Option<UiColorMode>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub target_lang: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub browser_auto_yield: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub suppress_triple_space_in_sensitive_apps: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub smart_clipboard_enabled: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub auto_vision_on_empty_ocr: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub paused_hooks: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub start_with_windows: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub ocr_idle_unload_secs: Option<u64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub webview_idle_dispose_secs: Option<u64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub desktop_style_guide: Option<Option<String>>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub routing: Option<SceneRoutingConfig>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub hotkeys: Option<HotkeySettings>,
}

/// Messages sent from embedded `web-ui` (WebView2) -> Rust Host via `window.ipc.postMessage`.
#[allow(clippy::large_enum_variant)]
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(tag = "type", rename_all = "camelCase")]
pub enum WebToHostMessage {
    UiReady {
        surface: SurfaceId,
        generation: u64,
    },
    CopyText {
        text: String,
    },
    CloseSurface {
        surface: SurfaceId,
    },
    MinimizeSurface {
        surface: SurfaceId,
    },
    StartDragSurface {
        surface: SurfaceId,
    },
    StartResizeSurface {
        surface: SurfaceId,
    },
    TogglePin {
        surface: SurfaceId,
        pinned: bool,
    },
    RunTranslate {
        #[serde(rename = "runId")]
        run_id: String,
        scene: TranslationScene,
        action: TranslationAction,
        text: String,
        #[serde(rename = "sourceLang", default = "default_auto")]
        source_lang: String,
        #[serde(rename = "targetLang")]
        target_lang: String,
        #[serde(rename = "imageToken", default)]
        image_token: Option<String>,
        #[serde(rename = "useVision", default)]
        use_vision: bool,
        #[serde(rename = "bypassCache", default)]
        bypass_cache: bool,
    },
    CancelRun {
        #[serde(rename = "runId")]
        run_id: String,
    },
    PasteImageBase64 {
        surface: SurfaceId,
        #[serde(rename = "dataBase64")]
        data_base64: String,
    },
    ClearImageAttachment {
        surface: SurfaceId,
    },
    SaveGlossaryTerm {
        entry: GlossaryEntry,
    },
    DeleteGlossaryTerm {
        k: String,
        #[serde(default)]
        domain: Option<String>,
    },
    UpdateSettings {
        patch: DesktopSettingsPatch,
    },
    UpdateProviderFallback {
        #[serde(rename = "providerId")]
        provider_id: String,
        #[serde(rename = "fallbackProviderId")]
        fallback_provider_id: Option<String>,
        #[serde(rename = "thinkingPolicy")]
        thinking_policy: Option<ThinkingPolicy>,
        enabled: Option<bool>,
    },
    TestProvider {
        #[serde(rename = "providerId")]
        provider_id: String,
    },
    PreviewImportJson {
        #[serde(rename = "rawJson")]
        raw_json: String,
    },
    ConfirmImportJson {
        #[serde(rename = "rawJson")]
        raw_json: String,
        #[serde(rename = "preserveCredentials", default = "default_true")]
        preserve_credentials: bool,
        #[serde(rename = "allowEndpointChange", default)]
        allow_endpoint_change: bool,
    },
    PickImportFile,
    ClearCache,
    OpenStudio {
        #[serde(default)]
        panel: Option<String>,
    },
    TriggerRegionCapture,
}

/// Messages pushed from Rust Host -> embedded `web-ui` (WebView2).
#[allow(clippy::large_enum_variant)]
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(tag = "type", rename_all = "camelCase")]
pub enum HostToWebMessage {
    ThemeChanged {
        dark: bool,
        mode: UiColorMode,
    },
    ResultRunStarted {
        #[serde(rename = "runId")]
        run_id: String,
        scene: TranslationScene,
        action: TranslationAction,
        #[serde(rename = "sourceText")]
        source_text: String,
        #[serde(rename = "targetLang")]
        target_lang: String,
        #[serde(rename = "ocrBadge")]
        ocr_badge: Option<String>,
        #[serde(rename = "imageToken")]
        image_token: Option<String>,
        #[serde(rename = "imageDataUrl")]
        image_data_url: Option<String>,
        #[serde(rename = "imageWidth")]
        image_width: Option<u32>,
        #[serde(rename = "imageHeight")]
        image_height: Option<u32>,
        #[serde(rename = "canVision")]
        can_vision: bool,
    },
    ResultRunDelta {
        #[serde(rename = "runId")]
        run_id: String,
        #[serde(rename = "accumulatedText")]
        accumulated_text: String,
        #[serde(rename = "providerLabel")]
        provider_label: String,
        #[serde(rename = "failoverFrom")]
        failover_from: Option<String>,
    },
    ResultRunCompleted {
        #[serde(rename = "runId")]
        run_id: String,
        #[serde(rename = "translatedText")]
        translated_text: String,
        #[serde(rename = "providerLabel")]
        provider_label: String,
        #[serde(rename = "elapsedMs")]
        elapsed_ms: u64,
        cached: bool,
        #[serde(rename = "failoverFrom")]
        failover_from: Option<String>,
        #[serde(rename = "fallbackNote")]
        fallback_note: Option<String>,
        #[serde(
            rename = "resolvedTargetLang",
            default,
            skip_serializing_if = "Option::is_none"
        )]
        resolved_target_lang: Option<String>,
    },
    ResultRunFailed {
        #[serde(rename = "runId")]
        run_id: String,
        code: ErrorCode,
        message: String,
        #[serde(rename = "canVision")]
        can_vision: bool,
        retryable: bool,
    },
    QuickInitSnapshot {
        text: String,
        #[serde(rename = "targetLang")]
        target_lang: String,
        #[serde(rename = "imageToken")]
        image_token: Option<String>,
        #[serde(rename = "imageDataUrl")]
        image_data_url: Option<String>,
        #[serde(rename = "imageWidth")]
        image_width: Option<u32>,
        #[serde(rename = "imageHeight")]
        image_height: Option<u32>,
        #[serde(rename = "ocrBadge")]
        ocr_badge: Option<String>,
        #[serde(rename = "autoTrigger")]
        auto_trigger: bool,
        #[serde(rename = "canVision")]
        can_vision: bool,
    },
    StudioSnapshot {
        runtime: RuntimeStatusSnapshot,
        #[serde(rename = "uiColorMode")]
        ui_color_mode: UiColorMode,
        #[serde(rename = "targetLang")]
        target_lang: String,
        routing: SceneRoutingConfig,
        #[serde(default)]
        selection: SelectionSettings,
        desktop: DesktopPreferences,
        providers: Vec<RedactedProviderView>,
        #[serde(rename = "healthCards")]
        health_cards: Vec<ChannelHealthCard>,
        #[serde(rename = "todayStats")]
        today_stats: TodayStats,
        glossary: Vec<GlossaryEntry>,
        #[serde(rename = "activePanel")]
        active_panel: Option<String>,
    },
    ImportPreviewReady {
        diff: SyncPreviewDiff,
        #[serde(rename = "rawJson")]
        raw_json: String,
    },
    ImportApplied {
        ok: bool,
        message: String,
    },
    ProviderTestResult {
        #[serde(rename = "providerId")]
        provider_id: String,
        ok: bool,
        #[serde(rename = "latencyMs")]
        latency_ms: u64,
        message: String,
    },
    Toast {
        level: String, // "info" | "ok" | "warn" | "error"
        message: String,
    },
}

fn default_true() -> bool {
    true
}
fn default_schema_version() -> u32 {
    CONFIG_SCHEMA_VERSION
}
fn default_rate_limit() -> f64 {
    5.0
}
fn default_concurrency() -> u32 {
    4
}
fn default_batch_count() -> u32 {
    8
}
fn default_chars_per_batch() -> u32 {
    2400
}
fn default_separator() -> String {
    "%%".to_string()
}
fn default_google_free() -> String {
    "google-free".to_string()
}
fn default_inherit() -> String {
    "inherit".to_string()
}
fn default_triple_space_window_ms() -> u32 {
    600
}
fn default_en() -> String {
    "en".to_string()
}
fn default_zh_cn() -> String {
    "zh-CN".to_string()
}
fn default_auto() -> String {
    "auto".to_string()
}
fn default_hk_region() -> String {
    "Alt+S".to_string()
}
fn default_hk_direct() -> String {
    "Alt+D".to_string()
}
fn default_hk_quick() -> String {
    "Ctrl+Alt+T".to_string()
}
fn default_hk_input() -> String {
    "Alt+I".to_string()
}
fn default_ocr_idle_unload_secs() -> u64 {
    240
}
fn default_webview_idle_dispose_secs() -> u64 {
    180
}
fn default_studio_idle_dispose_secs() -> u64 {
    60
}
fn default_font_size() -> f64 {
    14.5
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn quick_window_and_launcher_always_use_direct_plain() {
        assert!(TranslationScene::QuickWindow.uses_direct_plain());
        assert!(TranslationScene::Launcher.uses_direct_plain());
        assert_eq!(
            TranslationScene::QuickWindow.routing_slot(),
            RoutingSlot::Webpage
        );
        assert_eq!(
            TranslationScene::Launcher.routing_slot(),
            RoutingSlot::Webpage
        );
        assert!(!TranslationScene::Vision.uses_direct_plain());
    }

    #[test]
    fn ipc_message_roundtrip_matches_camel_case_wire_format() {
        let msg = WebToHostMessage::RunTranslate {
            run_id: "r1".into(),
            scene: TranslationScene::QuickWindow,
            action: TranslationAction::Translate,
            text: "Hello".into(),
            source_lang: "auto".into(),
            target_lang: "zh-CN".into(),
            image_token: None,
            use_vision: false,
            bypass_cache: false,
        };
        let json = serde_json::to_string(&msg).unwrap();
        assert!(json.contains("\"type\":\"runTranslate\""));
        assert!(json.contains("\"runId\":\"r1\""));
        assert!(json.contains("\"scene\":\"quick-window\""));
        let back: WebToHostMessage = serde_json::from_str(&json).unwrap();
        assert_eq!(back, msg);
    }

    #[test]
    fn completed_target_is_additive_on_the_wire() {
        let mut wire = serde_json::json!({"type":"resultRunCompleted", "runId":"r1",
            "translatedText":"hello", "providerLabel":"test", "elapsedMs":1, "cached":false,
            "failoverFrom":null, "fallbackNote":null});
        for target in [None, Some("en")] {
            if let Some(lang) = target {
                wire["resolvedTargetLang"] = lang.into();
            }
            let msg: HostToWebMessage = serde_json::from_value(wire.clone()).unwrap();
            assert!(
                matches!(&msg, HostToWebMessage::ResultRunCompleted {resolved_target_lang, ..}
                if resolved_target_lang.as_deref() == target)
            );
            assert_eq!(serde_json::to_value(msg).unwrap(), wire);
        }
    }

    #[test]
    fn thinking_policy_low_serializes_cleanly() {
        let p = ThinkingPolicy::Low;
        let json = serde_json::to_string(&p).unwrap();
        assert_eq!(json, "{\"mode\":\"low\"}");
        let back: ThinkingPolicy = serde_json::from_str(&json).unwrap();
        assert_eq!(back, p);
    }
}
