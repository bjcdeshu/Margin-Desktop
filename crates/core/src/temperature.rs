use chrono::Utc;
use margin_contract::*;
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

static OPENAI: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"(?i)^(?:o[1-9]|gpt-(?:[5-9]|\d{2,}))(?:[-._]|$)").unwrap());
static STRICT: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"(?i)codex|reasoner|thinking|\br1\b|\bqwq\b").unwrap());
pub fn is_openai_reasoning(model: &str) -> bool {
    OPENAI.is_match(model.trim())
}
pub fn is_reasoning_model(model: &str) -> bool {
    is_openai_reasoning(model) || STRICT.is_match(model)
}
pub fn capability_key(endpoint: &str, model: &str) -> String {
    let origin = Url::parse(endpoint)
        .map(|u| u.origin().ascii_serialization())
        .unwrap_or_default();
    format!("{origin}::{}", model.trim().to_ascii_lowercase())
}
/// Learned rejections override provider overrides, model guard, and assistant defaults.
pub fn resolve_temperature(
    p: &ProviderConfig,
    a: Option<&AssistantConfig>,
    caps: &ModelCapabilityEntry,
) -> Option<f64> {
    if caps.supports_temperature == Some(false) {
        return None;
    }
    let (temperature, force) = match p.temperature_policy {
        TemperaturePolicy::Custom {
            value,
            force_on_reasoning,
        } => (value, force_on_reasoning),
        TemperaturePolicy::Omit => match a?.temperature_policy {
            TemperaturePolicy::Custom { value, .. } => (value, false),
            TemperaturePolicy::Omit => return None,
        },
    };
    if !temperature.is_finite() || (!force && is_reasoning_model(&p.model)) {
        return None;
    }
    Some((temperature.clamp(0., 2.) * 1000.).round() / 1000.)
}
pub fn resolve_reasoning_effort(
    p: &ProviderConfig,
    scene: TranslationScene,
    action: TranslationAction,
    caps: &ModelCapabilityEntry,
) -> Option<&'static str> {
    if p.protocol != WireProtocol::OpenaiChat || caps.supports_reasoning_effort == Some(false) {
        return None;
    }
    if p.thinking_policy == ThinkingPolicy::Low {
        return Some("low");
    }
    if !is_openai_reasoning(&p.model) {
        return None;
    }
    if matches!(p.thinking_policy, ThinkingPolicy::Enabled { .. }) && !scene.uses_direct_plain() {
        return Some("medium");
    }
    if action != TranslationAction::Translate || caps.supports_reasoning_none == Some(false) {
        Some("low")
    } else {
        Some("none")
    }
}

/// Only learn about a parameter actually sent and explicitly rejected. Each
/// transition disables one capability and therefore bounds the retry loop.
pub fn record_rejection(
    map: &mut ModelCapabilityMap,
    key: &str,
    status: u16,
    body: &str,
    sent_temperature: bool,
    effort: Option<&str>,
) -> bool {
    if !matches!(status, 400 | 422) {
        return false;
    }
    let body = body.to_ascii_lowercase().replace(['-', '_', ' '], "");
    let reason = body.contains("reasoningeffort");
    let temp = body.contains("temperature") || body.contains("onlythedefault(1)valueissupported");
    let mut entry = map.get(key).cloned().unwrap_or_default();
    if reason && effort.is_some() {
        let unknown = [
            "unsupportedparameter",
            "unknownparameter",
            "unrecognizedparameter",
        ]
        .iter()
        .any(|s| body.contains(s));
        if effort == Some("none")
            && (!unknown
                || body.contains("none")
                || body.contains("invalidvalue")
                || body.contains("supportedvalues"))
        {
            entry.supports_reasoning_none = Some(false);
        } else {
            entry.supports_reasoning_effort = Some(false);
        }
    } else if !reason
        && temp
        && sent_temperature
        && !body.contains("\"param\":\"thinking")
        && !body.contains("\"param\":\"enablethinking")
    {
        entry.supports_temperature = Some(false);
    } else {
        return false;
    }
    entry.learned_from_status = Some(status);
    entry.updated_at = Utc::now().timestamp_millis();
    map.insert(key.to_owned(), entry);
    true
}
