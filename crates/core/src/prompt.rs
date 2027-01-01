//! Single-item desktop prompts are deliberately independent of the routing slot
//! and assistant batch codec. Structured decoders only accept complete batches.
use crate::{glossary::GlossaryMatches, language_name};
use margin_contract::*;
use regex::Regex;
use serde::Deserialize;
use std::{collections::HashSet, sync::LazyLock};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum PromptMode {
    DirectPlain,
    Explain,
    Summarize,
    Vision,
}
#[derive(Debug, Clone)]
pub struct Prompt {
    pub mode: PromptMode,
    pub system: String,
    pub user: String,
}
pub struct PromptEngine;

pub fn effective_style_guide(s: &DesktopSettings) -> &str {
    s.desktop
        .desktop_style_guide
        .as_deref()
        .or({
            if s.desktop.inherit_web_style_guide {
                s.webpage.style_guide.as_deref()
            } else {
                None
            }
        })
        .unwrap_or_default()
        .trim()
}
impl PromptEngine {
    pub fn build(s: &DesktopSettings, r: &TranslationRequest, matched: &GlossaryMatches) -> Prompt {
        let target = language_name(&r.target_lang);
        let (mode, mut system) = match r.action {
            TranslationAction::Explain => (
                PromptMode::Explain,
                format!(
                    "Explain the key meaning, terminology and nuances in {target}. \
                 Use concise Markdown and preserve technical identifiers."
                ),
            ),
            TranslationAction::Summarize => (
                PromptMode::Summarize,
                format!(
                    "Summarize the main points in {target} as concise Markdown bullets. \
                 Do not invent details."
                ),
            ),
            TranslationAction::Translate if r.scene.uses_direct_plain() => {
                let from = if r.source_lang == "auto" {
                    String::new()
                } else {
                    format!(" from {}", language_name(&r.source_lang))
                };
                (PromptMode::DirectPlain, format!(
                    "Translate{from} into natural, idiomatic {target}. Return only the translation, \
                     without preamble, wrappers or explanations. Preserve paragraphs, Markdown, \
                     code, identifiers, URLs and mentions."
                ))
            }
            TranslationAction::Translate => (
                PromptMode::Vision,
                format!(
                    "Read the attached image in visual order and translate its visible text into \
                 {target}. Preserve layout, code and identifiers. Output only the translation. \
                 Do not invent unreadable content."
                ),
            ),
        };
        if r.scene == TranslationScene::Input && r.action == TranslationAction::Translate {
            system.push_str(" Write a concise native-speaker draft ready to send.");
        }
        let style = effective_style_guide(s);
        if !style.is_empty() {
            system.push_str("\nStyle Guide: ");
            system.push_str(style);
        }
        if !matched.entries.is_empty() {
            system.push('\n');
            system.push_str(&matched.prompt_block());
        }
        let user = if r.scene == TranslationScene::Vision && r.source_text.is_empty() {
            "Use the attached image.".into()
        } else {
            r.source_text.clone()
        };
        Prompt { mode, system, user }
    }
}
fn invalid() -> MarginError {
    MarginError::new(ErrorCode::InvalidCodecOutput, "翻译服务未返回有效译文。")
}
static THINK: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"(?is)<think(?:ing)?>.*?(?:</think(?:ing)?>|$)").unwrap());
fn visible(s: &str) -> String {
    THINK.replace_all(s, "").trim().to_owned()
}
fn unfence(s: &str) -> &str {
    if s.starts_with("~~~") || s.starts_with("```") {
        if let Some((_, body)) = s.split_once('\n') {
            return body.strip_suffix(&s[..3]).unwrap_or(body).trim();
        }
    }
    s
}
fn wire_id(s: &str) -> Option<u64> {
    if !s.bytes().all(|b| b.is_ascii_digit()) {
        return None;
    }
    s.parse::<u64>()
        .ok()
        .filter(|id| *id > 0 && *id <= 9_007_199_254_740_991)
}
fn align(rows: Vec<(u64, String)>, expected: &[u64]) -> Result<Vec<String>, MarginError> {
    if expected.is_empty()
        || expected.len() != rows.len()
        || expected
            .iter()
            .any(|id| !(1..=9_007_199_254_740_991).contains(id))
        || expected.iter().collect::<HashSet<_>>().len() != expected.len()
    {
        return Err(invalid());
    }
    let mut outputs = vec![String::new(); expected.len()];
    for (id, text) in rows {
        let slot = if id > 0 && id <= expected.len() as u64 {
            id as usize - 1
        } else {
            expected.iter().position(|k| *k == id).ok_or_else(invalid)?
        };
        if !outputs[slot].is_empty() || text.trim().is_empty() {
            return Err(invalid());
        }
        outputs[slot] = text.trim().to_owned();
    }
    Ok(outputs)
}
#[derive(Deserialize)]
struct JsonRow {
    id: serde_json::Value,
    #[serde(alias = "translation", alias = "target", alias = "text")]
    trans: String,
}
pub fn decode_json_batch(raw: &str, expected: &[u64]) -> Result<Vec<String>, MarginError> {
    let clean = visible(raw);
    let body = unfence(&clean);
    let rows: Vec<JsonRow> = serde_json::from_str(body).map_err(|_| invalid())?;
    let mut pairs = Vec::new();
    for row in rows {
        let id = row
            .id
            .as_u64()
            .or_else(|| wire_id(row.id.as_str()?))
            .ok_or_else(invalid)?;
        pairs.push((id, row.trans));
    }
    align(pairs, expected)
}

static INDICATOR: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"^[|>](?:[1-9][-+]?|[-+]?[1-9]?)(?:[ \t]+#.*)?$").unwrap());
fn indent(s: &str) -> usize {
    s.len() - s.trim_start_matches(' ').len()
}
fn scalar(s: &str) -> Result<String, MarginError> {
    if s.starts_with('"') {
        return serde_json::from_str(s).map_err(|_| invalid());
    }
    if let Some(q) = s.strip_prefix('\'') {
        return q
            .strip_suffix('\'')
            .map(|s| s.replace("''", "'"))
            .ok_or_else(invalid);
    }
    if s.starts_with(['[', '{', '&', '*', '!', '|', '>', '#'])
        || s == "~"
        || s.eq_ignore_ascii_case("null")
    {
        return Err(invalid());
    }
    Ok(s.split_once(" #").map_or(s, |(v, _)| v).to_owned())
}
/// Consume a whole scalar, including apparent records inside src or thinking.
/// Recovery never searches inside these lines for a convenient trans field.
fn block(lines: &[&str], i: &mut usize, parent: usize, style: &str) -> Result<String, MarginError> {
    let start = *i;
    let mut depth = None;
    while let Some(line) = lines.get(*i) {
        if !line.trim().is_empty() {
            let n = indent(line);
            if n <= parent {
                break;
            }
            if n < *depth.get_or_insert(n) {
                return Err(invalid());
            }
        }
        *i += 1;
    }
    let n = depth.ok_or_else(invalid)?;
    let mut out = String::new();
    for line in &lines[start..*i] {
        let value = line.get(n..).unwrap_or_default();
        if !out.is_empty() {
            out.push(
                if style.starts_with('>') && !value.is_empty() && !out.ends_with('\n') {
                    ' '
                } else {
                    '\n'
                },
            );
        }
        out.push_str(value);
    }
    Ok(out)
}
#[derive(Default)]
struct YamlRow {
    id: Option<u64>,
    text: Option<String>,
    fields: HashSet<String>,
}
impl YamlRow {
    fn finish(self, rows: &mut Vec<(u64, String)>) -> Result<(), MarginError> {
        rows.push((self.id.ok_or_else(invalid)?, self.text.ok_or_else(invalid)?));
        Ok(())
    }
}
pub fn decode_yaml(raw: &str, expected: &[u64]) -> Result<Vec<String>, MarginError> {
    let clean = visible(raw);
    let mut body = unfence(&clean);
    if let Some(inner) = body.strip_prefix("<yaml>") {
        body = inner
            .strip_suffix("</yaml>")
            .ok_or_else(invalid)?
            .trim_matches(['\r', '\n']);
    }
    let lines: Vec<_> = body.lines().collect();
    let mut i = 0;
    let mut rows = Vec::new();
    let mut current: Option<YamlRow> = None;
    while i < lines.len() {
        let line = lines[i].trim_end();
        i += 1;
        let col = indent(line);
        let trimmed = line.trim_start();
        if trimmed.is_empty() || trimmed.starts_with('#') || matches!(trimmed, "---" | "...") {
            continue;
        }
        let seq = trimmed.starts_with("- ");
        let field = trimmed.strip_prefix("- ").unwrap_or(trimmed);
        let (key, value) = field.split_once(':').ok_or_else(invalid)?;
        let key = key.trim();
        let value = value.trim();
        if col == 0 && (key == "id" || wire_id(key).is_some()) {
            if let Some(row) = current.take() {
                row.finish(&mut rows)?;
            }
            let id = if key == "id" {
                wire_id(&scalar(value)?)
            } else if value.is_empty() && !seq {
                wire_id(key)
            } else {
                None
            };
            current = Some(YamlRow {
                id: Some(id.ok_or_else(invalid)?),
                ..YamlRow::default()
            });
            continue;
        }
        if seq
            || col > 2
            || !matches!(
                key,
                "trans" | "src" | "source" | "thinking" | "thought" | "translation" | "target"
            )
        {
            return Err(invalid());
        }
        // Zero-hit repair: a single unambiguous root map or left-aligned field.
        if current.is_none() && col == 0 && expected.len() == 1 && rows.is_empty() && key == "trans"
        {
            current = Some(YamlRow {
                id: Some(1),
                ..YamlRow::default()
            });
        }
        let row = current.as_mut().ok_or_else(invalid)?;
        if !row.fields.insert(key.to_owned()) {
            return Err(invalid());
        }
        let text = if INDICATOR.is_match(value) {
            block(&lines, &mut i, col, value)?
        } else {
            scalar(value)?
        };
        if matches!(key, "trans" | "translation" | "target") && row.text.replace(text).is_some() {
            return Err(invalid());
        }
    }
    current.ok_or_else(invalid)?.finish(&mut rows)?;
    align(rows, expected)
}

pub fn clean_delimiter_incremental(raw: &str) -> String {
    let clean = visible(raw);
    let mut s = clean.trim_start_matches("%%").trim();
    if let Some(prefix) = s.strip_suffix("%%") {
        s = prefix;
    } else if let Some(prefix) = s.strip_suffix('%') {
        if prefix.ends_with(char::is_whitespace) {
            s = prefix;
        }
    }
    s.trim().to_owned()
}
pub fn decode_delimiter(raw: &str, count: usize) -> Result<Vec<String>, MarginError> {
    let clean = visible(raw);
    let mut body = clean.as_str();
    while let Some(t) = body.strip_prefix("%%") {
        body = t.trim_start();
    }
    while let Some(t) = body.strip_suffix("%%") {
        body = t.trim_end();
    }
    let mut parts = Vec::new();
    let mut segment = Vec::new();
    for line in body.lines() {
        if line.trim() == "%%" {
            parts.push(segment.join("\n").trim().to_owned());
            segment.clear();
        } else {
            segment.push(line);
        }
    }
    parts.push(segment.join("\n").trim().to_owned());
    if parts.len() == 1 && count > 1 {
        parts = body.split("%%").map(|v| v.trim().to_owned()).collect();
    }
    if parts.len() != count || parts.iter().any(|s| s.is_empty() || structured(unfence(s))) {
        return Err(invalid());
    }
    Ok(parts)
}
static YAML_WRAPPER: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)^(?:<yaml>|(?:-\s*)?(?:id|trans|src|thinking)\s*:|[0-9]+:\s*\n)").unwrap()
});
fn structured(s: &str) -> bool {
    YAML_WRAPPER.is_match(s)
        || s.contains("<yaml>")
        || s.starts_with('{')
        || s.strip_prefix('[').is_some_and(|tail| {
            let tail = tail.trim_start();
            tail.is_empty() || tail.starts_with(['{', ']', '"', '['])
        })
}
pub fn clean_streaming_plain(raw: &str) -> String {
    let clean = visible(raw);
    if structured(&clean)
        || clean.starts_with("```")
        || clean.starts_with("~~~")
        || ["- id:", "id:", "trans:"]
            .iter()
            .any(|field| field.starts_with(&clean))
        || ["<think>", "<thinking>", "<yaml>"]
            .iter()
            .any(|tag| tag.starts_with(&clean))
    {
        String::new()
    } else {
        clean
    }
}
pub fn decode_plain(raw: &str) -> Result<String, MarginError> {
    let clean = visible(raw);
    let body = unfence(&clean);
    if body.is_empty() {
        return Err(invalid());
    }
    if YAML_WRAPPER.is_match(body) {
        return decode_yaml(body, &[1]).map(|mut v| v.remove(0));
    }
    if structured(body) {
        return decode_json_batch(body, &[1]).map(|mut v| v.remove(0));
    }
    Ok(clean)
}
