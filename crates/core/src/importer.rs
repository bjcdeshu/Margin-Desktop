//! Non-destructive overlay import: normalize wire formats before comparing identities.
use crate::{builtin_providers, is_sensitive_header};
use margin_contract::*;
use serde::de::DeserializeOwned;
use serde_json::{json, Value};
use std::collections::{BTreeMap, HashSet};

fn invalid() -> MarginError {
    MarginError::new(
        ErrorCode::Internal,
        "无法识别的 Margin 配置或字段格式错误。",
    )
}
fn decode<T: DeserializeOwned>(v: Value) -> Result<T, MarginError> {
    serde_json::from_value(v).map_err(|_| invalid())
}
fn alias(v: &mut Value, key: &str, aliases: &[&str]) {
    if v[key].is_null() {
        if let Some(value) = aliases
            .iter()
            .find_map(|k| v.get(*k).filter(|v| !v.is_null()))
        {
            v[key] = value.clone();
        }
    }
}
fn overlay(dst: &mut Value, src: &Value) {
    if let Some(map) = src.as_object() {
        for (k, val) in map {
            dst[k] = val.clone();
        }
    }
}
fn list(v: &Value) -> Vec<String> {
    let mut out = Vec::new();
    let mut seen = HashSet::new();
    for val in v
        .as_array()
        .map(Vec::as_slice)
        .unwrap_or(std::slice::from_ref(v))
    {
        for item in val
            .as_str()
            .unwrap_or_default()
            .split([',', '\n', '\r', ';', '，', '；'])
            .map(str::trim)
            .filter(|s| !s.is_empty())
        {
            if seen.insert(item) {
                out.push(item.to_owned());
            }
        }
    }
    out
}
fn records(v: &Value) -> Result<Vec<(String, Value)>, MarginError> {
    let mut rows = Vec::new();
    match v {
        Value::Array(values) => {
            for row in values {
                let id = row["id"].as_str().ok_or_else(invalid)?;
                rows.push((id.to_owned(), row.clone()));
            }
        }
        Value::Object(map) => rows.extend(
            map.iter()
                .filter(|(_, r)| r.is_object())
                .map(|(k, r)| (k.clone(), r.clone())),
        ),
        Value::Null => {}
        _ => return Err(invalid()),
    }
    if rows.iter().any(|(id, _)| id.trim().is_empty()) {
        return Err(invalid());
    }
    rows.retain(|(_, r)| r["isDeleted"] != true);
    Ok(rows)
}
fn normalize_common(id: &str, v: &mut Value) {
    v["id"] = json!(id);
    for (key, old) in [
        ("maxBatchCount", "maxTextGroupLengthPerRequest"),
        (
            "maxSubtitleBatchCount",
            "maxTextGroupLengthPerRequestForSubtitle",
        ),
        ("maxCharsPerBatch", "maxTextLengthPerRequest"),
        ("enableRichHtml", "enableRichTranslate"),
        ("maxConcurrency", "concurrency"),
    ] {
        alias(v, key, &[old]);
    }
    for key in [
        "maxBatchCount",
        "maxSubtitleBatchCount",
        "maxCharsPerBatch",
        "maxConcurrency",
    ] {
        if let Some(s) = v[key].as_str() {
            if let Ok(n) = s.parse::<u32>() {
                v[key] = json!(n);
            }
        }
    }
    if v["temperaturePolicy"].is_null() {
        let temp = [
            &v["temperature"],
            &v["temperatre"],
            &v["bodyConfigs"]["temperature"],
        ]
        .into_iter()
        .find_map(|x| x.as_f64().or_else(|| x.as_str()?.parse().ok()));
        if let Some(t) = temp {
            v["temperaturePolicy"] = json!({"mode":"custom","value":t.clamp(0.,2.),"forceOnReasoning":v["forceOnReasoning"]==true});
        }
    }
}
fn assistant(id: &str, mut v: Value) -> Result<AssistantConfig, MarginError> {
    normalize_common(id, &mut v);
    alias(&mut v, "separator", &["translationTextSeparator"]);
    alias(&mut v, "prompt", &["multiplePrompt"]);
    if v.get("codec").is_none() {
        let codec = if v.to_string().contains("yaml") {
            "yaml"
        } else if v.get("separator").is_some() {
            "delimiter"
        } else {
            "single-text"
        };
        v["codec"] = json!(codec);
    }
    decode(v)
}
fn preset(id: &str, v: &Value) -> &'static str {
    let hint = ["preset", "extends", "type"]
        .iter()
        .find_map(|k| v[k].as_str())
        .unwrap_or(id)
        .to_ascii_lowercase();
    match hint.split('-').next().unwrap_or_default() {
        "google" => "google-free",
        "deeplx" => "deeplx",
        "anthropic" | "claude" => "anthropic",
        "zhipu" | "chatglm" | "glm" => "zhipu",
        "deepseek" => "deepseek",
        "openai" => "openai",
        _ => match v["protocol"].as_str() {
            Some("google-web") => "google-free",
            Some("deeplx") => "deeplx",
            Some("anthropic-messages") => "anthropic",
            _ => "custom",
        },
    }
}
fn placeholder(val: &str) -> bool {
    val.trim().is_empty() || val.to_ascii_uppercase().contains("<REDACTED>")
}
fn provider(
    id: &str,
    mut v: Value,
    templates: &BTreeMap<String, ProviderConfig>,
    diff: &mut SyncPreviewDiff,
) -> Result<ProviderConfig, MarginError> {
    normalize_common(id, &mut v);
    alias(&mut v, "enabled", &["visible"]);
    alias(&mut v, "baseUrl", &["apiUrl", "url"]);
    alias(&mut v, "apiKeys", &["APIKEY", "apiKey", "token"]);
    alias(&mut v, "extraHeaders", &["customHeaders", "headers"]);
    alias(&mut v, "enableContext", &["enableAIContext"]);
    alias(&mut v, "rateLimitRps", &["limit", "maxRequestsPerSecond"]);
    if let Some(b) = v["stream"].as_bool() {
        v["stream"] = json!(if b { "on" } else { "off" });
    }
    if let Some(s) = v["rateLimitRps"].as_str() {
        v["rateLimitRps"] = json!(s.parse::<f64>().unwrap_or(5.));
    }
    let template = &templates[preset(id, &v)];
    let mut data = serde_json::to_value(template).unwrap();
    overlay(&mut data, &v);
    let body = &v["bodyConfigs"];
    if let Some(mode) = v["thinkingPolicy"].as_str() {
        data["thinkingPolicy"] = json!({"mode":mode});
    } else if v["thinkingPolicy"].is_null() {
        if body["reasoning_effort"] == "low" {
            data["thinkingPolicy"] = json!({"mode":"low"});
        } else if body["enable_thinking"] == false || body["thinking"]["type"] == "disabled" {
            data["thinkingPolicy"] = json!({"mode":"disabled"});
        } else if body["enable_thinking"] == true || body["thinking"]["type"] == "enabled" {
            data["thinkingPolicy"] = json!({"mode":"enabled","budgetTokens":body["thinking"].get("budget_tokens").unwrap_or(&body["thinking_budget"])});
        }
    }
    let mut keys = list(&v["apiKeys"]);
    let redacted =
        v.get("apiKeys").is_some() && (keys.is_empty() || keys.iter().any(|s| placeholder(s)));
    keys.retain(|k| !placeholder(k));
    data["apiKeys"] = json!(keys);
    let mut models = list(&v["model"]);
    for item in list(&v["models"])
        .into_iter()
        .chain(list(&v["customModels"]))
    {
        if !models.contains(&item) {
            models.push(item);
        }
    }
    if let Some(first) = models.first() {
        data["model"] = json!(first);
        data["models"] = json!(models);
    }
    if data["protocol"] == "deeplx" {
        // A v2 base URL and its pool are separate parts of endpoint identity.
        // Only derive one from the other for legacy multi-URL strings.
        let urls = list(&v["endpoints"]);
        if !urls.is_empty() {
            if v["baseUrl"].as_str().is_none_or(str::is_empty) {
                data["baseUrl"] = json!(urls[0]);
            }
            data["endpoints"] = json!(urls);
        } else {
            let urls = list(&v["baseUrl"]);
            if urls.len() > 1 || v["baseUrl"].is_array() {
                data["baseUrl"] = json!(urls.first().ok_or_else(invalid)?);
                data["endpoints"] = json!(urls);
            }
        }
    }
    let mut p: ProviderConfig = decode(data)?;
    let mut masked = redacted;
    p.extra_headers.retain(|k, h| {
        if placeholder(h) {
            masked = true;
            return false;
        }
        diff.has_secrets |= is_sensitive_header(k);
        true
    });
    diff.has_secrets |= !p.api_keys.is_empty();
    for endpoint in std::iter::once(&p.base_url).chain(&p.endpoints) {
        if endpoint.to_ascii_uppercase().contains("<REDACTED>") {
            masked = true;
            p.enabled = false;
        } else if let Ok(url) = url::Url::parse(endpoint) {
            diff.has_secrets |= !url.username().is_empty()
                || url.password().is_some()
                || url.query().is_some()
                || (p.protocol == WireProtocol::Deeplx && url.path() != "/translate");
        }
    }
    if masked {
        row(diff, "credentials", id, "same", "凭据为空或已脱敏");
    }
    Ok(p)
}
fn parse_terms(
    raw: &Value,
    domain: Option<&str>,
    out: &mut Vec<GlossaryEntry>,
) -> Result<(), MarginError> {
    match raw {
        Value::Array(items) => {
            for item in items {
                let mut t = if let Some(pair) = item.as_array() {
                    json!({"k":pair.first(),"v":pair.get(1).and_then(Value::as_str).unwrap_or_default()})
                } else {
                    item.clone()
                };
                if !t.is_object() || t["active"] == false {
                    continue;
                }
                let group = t["domain"].as_str().or(domain);
                if let Some(children) = ["glossaries", "terms", "items"]
                    .iter()
                    .find_map(|k| t.get(k))
                {
                    if t["enabled"] != false {
                        parse_terms(children, group, out)?;
                    }
                    continue;
                }
                alias(&mut t, "k", &["key", "source"]);
                alias(&mut t, "v", &["value", "target"]);
                if t["k"].as_str().is_none_or(|k| k.trim().is_empty()) {
                    continue;
                }
                let mut e: GlossaryEntry = decode(t)?;
                if e.domain.is_none() {
                    e.domain = domain.map(str::to_owned);
                }
                out.push(e);
            }
        }
        Value::Object(map) if raw["data"].is_array() => parse_terms(&map["data"], domain, out)?,
        Value::Object(map) => {
            for (k, val) in map {
                let mut term = if val.is_object() {
                    val.clone()
                } else if val.is_string() {
                    json!({"v":val})
                } else {
                    continue;
                };
                term["k"] = json!(k);
                parse_terms(&json!([term]), domain, out)?;
            }
        }
        Value::Null => {}
        _ => return Err(invalid()),
    }
    Ok(())
}
fn row(diff: &mut SyncPreviewDiff, category: &str, label: &str, kind: &str, detail: &str) {
    diff.rows.push(SyncDiffRow {
        kind: kind.into(),
        category: category.into(),
        label: label.into(),
        detail: detail.into(),
    });
}
fn change<T: PartialEq>(old: Option<&T>, new: &T) -> &'static str {
    match old {
        None => "add",
        Some(old) if old != new => "mod",
        _ => "same",
    }
}

fn legacy(root: &mut Value) {
    alias(root, "targetLang", &["targetLanguage"]);
    alias(root, "sourceLang", &["sourceLanguage"]);
    alias(root, "interfaceLang", &["interfaceLanguage"]);
    alias(root, "glossary", &["terms"]);
    for (dst, name, enable) in [
        ("input", "inputRule", "enableInputTranslation"),
        (
            "selection",
            "selectionTranslation",
            "enableSelectionTranslation",
        ),
    ] {
        let mut rule = json!({});
        for suffix in ["", ".add", ".modify"] {
            overlay(&mut rule, &root["generalRule"][format!("{name}{suffix}")]);
        }
        overlay(&mut rule, &root[name]);
        alias(&mut rule, "enabled", &["enable"]);
        alias(&mut rule, "targetLang", &["targetLanguage"]);
        if let Some(b) = root[enable].as_bool() {
            rule["enabled"] = json!(b);
        }
        overlay(&mut rule, &root[dst]);
        root[dst] = rule;
    }
    if let Some(style) = root["generalRule"]["styleGuide"].as_str() {
        root["webpage"]["styleGuide"] = json!(style);
    }
    for (slot, keys) in [
        ("webpage", &["translationService"][..]),
        ("input", &["inputTranslationService"]),
        ("selection", &["selectionTranslationService"]),
        (
            "image",
            &["imageTranslationService", "clientImageTranslationService"],
        ),
        ("pdf", &["pdfTranslationService", "pdfTranslateService"]),
        (
            "hover",
            &["mouseHoverTranslationService", "hoverTranslationService"],
        ),
        (
            "subtitle",
            &["subtitleTranslateService", "subtitleTranslationService"],
        ),
    ] {
        let route = [
            &root["userTranslationServices"],
            &*root,
            &root["generalRule"],
        ]
        .into_iter()
        .find_map(|v| {
            keys.iter()
                .find_map(|k| v[k].as_str().filter(|s| !s.is_empty()))
        })
        .map(str::to_owned);
        if let Some(route) = route {
            root["routing"][slot] = json!(route);
        }
    }
}

/// Storage needs the accepted provider IDs even when cleared credentials were
/// already masked in memory. A skipped endpoint change is not a replacement.
pub struct ImportPlan {
    pub settings: DesktopSettings,
    pub diff: SyncPreviewDiff,
    pub replaced_credentials: HashSet<String>,
}

fn parse(
    current: &DesktopSettings,
    raw: &str,
    preserve: bool,
    allow_change: bool,
) -> Result<ImportPlan, MarginError> {
    let mut replaced_credentials = HashSet::new();
    let mut root: Value =
        serde_json::from_str(raw.trim_start_matches('\u{feff}')).map_err(|_| invalid())?;
    let mut diff = SyncPreviewDiff::default();
    loop {
        if let Some(schema) = root.get("schemaVersion") {
            let version = schema
                .as_u64()
                .or_else(|| schema.as_str()?.parse().ok())
                .ok_or_else(invalid)?;
            diff.schema_version = u32::try_from(version).unwrap_or(u32::MAX);
            if diff.schema_version > CONFIG_SCHEMA_VERSION {
                diff.source_label = format!("Margin v{version}");
                diff.unsupported_fields
                    .push(format!("不支持 schemaVersion: {version}，未更改本地设置。"));
                return Ok(ImportPlan {
                    settings: current.clone(),
                    diff,
                    replaced_credentials,
                });
            }
        }
        let Some(k) = ["userCustomConfig", "localConfig", "config"]
            .into_iter()
            .find(|k| root[*k].is_object() || root[*k].is_string())
        else {
            break;
        };
        root = match root[k].take() {
            Value::String(s) => serde_json::from_str(&s).map_err(|_| invalid())?,
            v => v,
        };
    }
    let is_legacy = diff.schema_version != 2
        && [
            "translationServices",
            "userTranslationServices",
            "customAiAssistants",
            "aiAssistants",
            "terms",
            "generalRule",
            "translationService",
            "inputRule",
        ]
        .iter()
        .any(|k| root.get(k).is_some());
    if !root.is_object()
        || (!is_legacy && diff.schema_version != 2 && root.get("providers").is_none())
    {
        return Err(invalid());
    }
    diff.schema_version = if is_legacy { 1 } else { 2 };
    diff.source_label = format!("Margin v{}", diff.schema_version);
    for key in ["routing", "input", "selection", "webpage"] {
        if !root[key].is_null() && !root[key].is_object() {
            return Err(invalid());
        }
    }
    if is_legacy {
        legacy(&mut root);
    }
    let mut merged = serde_json::to_value(current).map_err(|_| invalid())?;
    for k in [
        "uiColorMode",
        "sourceLang",
        "targetLang",
        "interfaceLang",
        "promptSystemVersion",
        "enabledGlossaryPacks",
    ] {
        if let Some(value) = root.get(k) {
            row(
                &mut diff,
                "settings",
                k,
                change(Some(&merged[k]), value),
                "",
            );
            merged[k] = value.clone();
        }
    }
    for section in ["webpage", "input", "selection", "routing"] {
        if let Some(obj) = root[section].as_object() {
            for (k, val) in obj {
                if merged[section].get(k).is_none() && !(section == "webpage" && k == "styleGuide")
                {
                    continue;
                }
                let kind = change(Some(&merged[section][k]), val);
                if section == "routing" && kind == "mod" {
                    diff.routing_changed += 1;
                }
                row(&mut diff, section, k, kind, "");
                merged[section][k] = val.clone();
            }
        }
    }
    let mut next: DesktopSettings = decode(merged)?;
    for section in if is_legacy {
        &["aiAssistants", "customAiAssistants"][..]
    } else {
        &["assistants"][..]
    } {
        for (id, raw) in records(&root[section])? {
            let a = assistant(&id, raw)?;
            row(
                &mut diff,
                "assistants",
                &id,
                change(current.assistants.get(&id), &a),
                "",
            );
            next.assistants.insert(id, a);
        }
    }
    let templates = builtin_providers();
    let explicit_order = root.get("providerOrder").is_some();
    let mut order = list(&root["providerOrder"]);
    let mut providers = records(
        &root[if is_legacy {
            "translationServices"
        } else {
            "providers"
        }],
    )?;
    if is_legacy {
        providers.extend(records(&root["userTranslationServices"])?);
    }
    let mut seen = HashSet::new();
    for (id, raw) in providers {
        if !seen.insert(id.clone()) {
            return Err(invalid());
        }
        if is_legacy
            && preset(&id, &raw) == "custom"
            && raw.get("baseUrl").or_else(|| raw.get("apiUrl")).is_none()
            && raw.get("model").is_none()
            && raw.get("apiKey").is_none()
        {
            diff.unsupported_fields
                .push(format!("translationServices.{id}"));
            continue;
        }
        let mut p = provider(&id, raw, &templates, &mut diff)?;
        let existing = current.providers.get(&id);
        if let Some(old) = existing {
            // Compare every destination (including protocol, path, query and pooled
            // endpoints) BEFORE copying credentials. No origin-only comparison here.
            let changed = old.protocol != p.protocol
                || old.base_url != p.base_url
                || old.endpoints != p.endpoints
                || ((old.base_url.is_empty() || p.base_url.is_empty()) && old.preset != p.preset);
            if changed {
                diff.conflicts += 1;
                diff.endpoint_change_warnings.push(format!(
                    "{id}：服务地址或协议已变更，未经确认将跳过整个通道。"
                ));
                // Do not install the new destination OR its other fields. This also
                // keeps redacted imports from breaking a previously working service.
                if !allow_change {
                    row(&mut diff, "providers", &id, "same", "已跳过接口变更");
                    continue;
                }
            }
            // A fallback can redirect requests even when every primary URL stays put.
            if old.fallback_provider_id != p.fallback_provider_id {
                diff.routing_changed += 1;
                row(&mut diff, "routing", &id, "mod", "备用通道变更");
            }
            if preserve {
                if p.api_keys.is_empty() {
                    p.api_keys.clone_from(&old.api_keys);
                }
                for (name, value) in &old.extra_headers {
                    if is_sensitive_header(name)
                        && !p.extra_headers.keys().any(|k| k.eq_ignore_ascii_case(name))
                    {
                        p.extra_headers.insert(name.clone(), value.clone());
                    }
                }
            } else {
                replaced_credentials.insert(id.clone());
            }
        }
        let kind = change(existing, &p);
        match kind {
            "add" => diff.providers_added += 1,
            "mod" => diff.providers_updated += 1,
            _ => {}
        }
        row(&mut diff, "providers", &id, kind, &p.name);
        order.push(id.clone());
        next.providers.insert(id, p);
    }
    if is_legacy && root["routing"].get("webpage").is_none() {
        if let Some(id) = order
            .iter()
            .find(|id| next.providers.get(*id).is_some_and(|p| p.enabled))
        {
            let kind = change(Some(&current.routing.webpage), id);
            if kind == "mod" {
                diff.routing_changed += 1;
            }
            row(&mut diff, "routing", "webpage", kind, "");
            next.routing.webpage = id.clone();
        }
    }
    if !explicit_order && !is_legacy {
        // A partial overlay must not reorder the existing sidebar.
        order.clear();
    }
    order.extend(next.provider_order);
    order.extend(next.providers.keys().cloned());
    seen.clear();
    order.retain(|id| next.providers.contains_key(id) && seen.insert(id.clone()));
    if explicit_order {
        row(
            &mut diff,
            "settings",
            "providerOrder",
            change(Some(&current.provider_order), &order),
            "",
        );
    }
    next.provider_order = order;
    let mut terms = Vec::new();
    parse_terms(&root["glossary"], None, &mut terms)?;
    for e in terms {
        let old = next
            .glossary
            .iter_mut()
            .find(|g| g.k == e.k && g.domain == e.domain && g.case_sensitive == e.case_sensitive);
        let kind = change(old.as_deref(), &e);
        row(&mut diff, "glossary", &e.k, kind, "");
        if let Some(g) = old {
            if kind == "mod" {
                diff.glossary_updated += 1;
            }
            *g = e;
        } else {
            diff.glossary_added += 1;
            next.glossary.push(e);
        }
    }
    diff.rows.sort_by(|a, b| a.category.cmp(&b.category));
    Ok(ImportPlan {
        settings: next,
        diff,
        replaced_credentials,
    })
}

/// Browser sync may preview any valid import, but cannot authorize new destinations.
pub fn requires_studio_confirmation(diff: &SyncPreviewDiff) -> bool {
    diff.has_secrets
        || !diff.endpoint_change_warnings.is_empty()
        || diff.providers_added > 0
        || diff.routing_changed > 0
}

pub fn preview_import(
    current: &DesktopSettings,
    raw_json: &str,
) -> Result<SyncPreviewDiff, MarginError> {
    // Preview the proposed changes, then enforce consent separately at apply.
    parse(current, raw_json, true, true).map(|plan| plan.diff)
}
pub fn apply_import(
    current: &DesktopSettings,
    raw_json: &str,
    preserve_credentials: bool,
    allow_endpoint_change: bool,
) -> Result<(DesktopSettings, SyncPreviewDiff), MarginError> {
    let plan = plan_import(
        current,
        raw_json,
        preserve_credentials,
        allow_endpoint_change,
    )?;
    Ok((plan.settings, plan.diff))
}

pub fn plan_import(
    current: &DesktopSettings,
    raw_json: &str,
    preserve_credentials: bool,
    allow_endpoint_change: bool,
) -> Result<ImportPlan, MarginError> {
    let plan = parse(
        current,
        raw_json,
        preserve_credentials,
        allow_endpoint_change,
    )?;
    if plan.diff.schema_version > CONFIG_SCHEMA_VERSION {
        return Err(MarginError::new(
            ErrorCode::Internal,
            plan.diff.unsupported_fields.join("；"),
        ));
    }
    Ok(plan)
}
