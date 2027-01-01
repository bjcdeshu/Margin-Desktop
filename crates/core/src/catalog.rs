use margin_contract::*;
use std::collections::BTreeMap;
use std::sync::LazyLock;

pub const LANGUAGES: &[(&str, &str)] = &[
    ("auto", "Auto Detect"),
    ("zh-CN", "Simplified Chinese"),
    ("zh-TW", "Traditional Chinese"),
    ("en", "English"),
    ("ja", "Japanese"),
    ("ko", "Korean"),
    ("fr", "French"),
    ("de", "German"),
    ("es", "Spanish"),
    ("ru", "Russian"),
    ("pt", "Portuguese"),
    ("it", "Italian"),
    ("ar", "Arabic"),
    ("vi", "Vietnamese"),
    ("th", "Thai"),
];
pub fn language_name(code: &str) -> &str {
    LANGUAGES
        .iter()
        .find(|(k, _)| k.eq_ignore_ascii_case(code.trim()))
        .map_or(code.trim(), |(_, name)| name)
}

// Keep template data in the same schema as imports. Only Google Free is
// initially configured; the remaining entries are never implicit backups.
static CATALOG: LazyLock<DesktopSettings> =
    LazyLock::new(|| serde_json::from_str(include_str!("catalog.json")).expect("builtin catalog"));

pub fn builtin_providers() -> BTreeMap<String, ProviderConfig> {
    CATALOG.providers.clone()
}

pub fn builtin_assistants() -> BTreeMap<String, AssistantConfig> {
    CATALOG.assistants.clone()
}

pub fn default_desktop_settings() -> DesktopSettings {
    let mut settings = CATALOG.clone();
    settings.providers.retain(|id, _| id == "google-free");
    settings
}

pub fn resolve_provider_for_scene<'a>(
    settings: &'a DesktopSettings,
    scene: TranslationScene,
    explicit_id: Option<&str>,
) -> Result<&'a ProviderConfig, MarginError> {
    let routing = &settings.routing;
    let id = explicit_id
        .filter(|s| !s.is_empty())
        .unwrap_or(match scene.routing_slot() {
            RoutingSlot::Webpage => &routing.webpage,
            RoutingSlot::Input => &routing.input,
            RoutingSlot::Selection => &routing.selection,
            RoutingSlot::Image => &routing.image,
        });
    let id = if id == "inherit" || id.is_empty() {
        &routing.webpage
    } else {
        id
    };
    settings
        .providers
        .get(id)
        .filter(|p| p.enabled)
        .ok_or_else(|| {
            MarginError::new(
                ErrorCode::NoProvider,
                "所选翻译服务不存在或已停用，请检查服务路由。",
            )
        })
}
