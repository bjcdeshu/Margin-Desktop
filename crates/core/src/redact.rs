use margin_contract::{CircuitStateView, ProviderConfig, RedactedProviderView};
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

pub fn mask_api_key(key: &str) -> String {
    let k = key.trim();
    if k.is_empty() {
        return String::new();
    }
    if k.chars().count() <= 7 {
        return "••••".into();
    }
    let prefix = if k.starts_with("sk-") { "sk-" } else { "" };
    let end: String = k.chars().skip(k.chars().count() - 4).collect();
    format!("{prefix}••••{end}")
}
/// Even path segments commonly contain DeepLX credentials. Display only the origin.
pub fn redact_url(raw: &str) -> String {
    if raw.is_empty() {
        return String::new();
    }
    let url = if raw.contains("://") {
        Url::parse(raw)
    } else {
        Url::parse(&format!("https://{raw}"))
    };
    match url {
        Ok(u) if matches!(u.scheme(), "http" | "https") => u.origin().ascii_serialization(),
        _ => "[已隐藏]".into(),
    }
}
pub fn is_sensitive_header(name: &str) -> bool {
    let name = name.to_ascii_lowercase();
    [
        "key",
        "auth",
        "secret",
        "token",
        "cookie",
        "credential",
        "password",
        "signature",
        "session",
    ]
    .iter()
    .any(|needle| name.contains(needle))
}
static URL: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"(?i)https?://[^\s"'<>]+"#).unwrap());
static SECRET: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r#"(?i)\b(?:sk-[a-z0-9._-]+|bearer\s+[^\s,;"']+|[\w-]*(?:auth(?:orization)?|api[_-]?keys?|token|secret|password|cookie|signature|session)[\w-]*["']?\s*[:=]\s*[^\r\n]+)"#).unwrap()
});
pub fn redact_error(message: &str) -> String {
    let no_urls = URL.replace_all(message, "[URL]");
    SECRET.replace_all(&no_urls, "[已隐藏]").into_owned()
}
pub fn redacted_provider_view(
    p: &ProviderConfig,
    circuit: CircuitStateView,
) -> RedactedProviderView {
    let mut keys = p.api_keys.iter().filter(|v| !v.trim().is_empty());
    let key_count = keys.clone().count();
    RedactedProviderView {
        id: p.id.clone(),
        name: p.name.clone(),
        preset: p.preset,
        protocol: p.protocol,
        enabled: p.enabled,
        base_url_display: redact_url(&p.base_url),
        model: p.model.clone(),
        models: p.models.clone(),
        fallback_provider_id: p.fallback_provider_id.clone(),
        masked_key: keys.next().map_or_else(String::new, |k| mask_api_key(k)),
        key_count,
        supports_vision: p.supports_vision,
        thinking_policy: p.thinking_policy.clone(),
        circuit,
    }
}
