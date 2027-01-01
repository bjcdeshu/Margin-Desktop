use margin_contract::{DesktopSettings, GlossaryEntry};
use regex::{Captures, Regex, RegexBuilder};
use sha2::{Digest, Sha256};
use std::{
    cmp::Reverse,
    collections::{HashMap, HashSet},
    sync::LazyLock,
};
use url::Url;

static PACKS: LazyLock<Vec<GlossaryEntry>> = LazyLock::new(|| {
    serde_json::from_str(include_str!("glossary_packs.json")).expect("builtin glossary packs")
});
static TAG: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"(?i)</?m(?:\d+|-g\b|_term_\d+)[^>]*>").unwrap());
static PLACEHOLDER: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r#"(?i)[<＜]\s*(?:m_term_(\d+)\s*/?[>＞]|m-g\s+id\s*=\s*["'“”]?(\d+)["'“”]?\s*(?:/\s*[>＞]|[>＞]\s*[<＜]/m-g[>＞]))"#).unwrap()
});

pub fn matches_domain(target: Option<&str>, pattern: Option<&str>) -> bool {
    let Some(pattern) = pattern.map(str::trim).filter(|s| !s.is_empty()) else {
        return true;
    };
    let Some(raw) = target.map(str::trim).filter(|s| !s.is_empty()) else {
        return false;
    };
    let url = if raw.contains("://") {
        Url::parse(raw)
    } else {
        Url::parse(&format!("https://{raw}"))
    };
    let Ok(url) = url else {
        return false;
    };
    let host = url.host_str().unwrap_or_default();
    let pat = pattern.to_ascii_lowercase();
    let suffix = pat.strip_prefix("*.").unwrap_or(&pat);
    if suffix.contains(['*', '/']) {
        let glob = regex::escape(&pat).replace(r"\*", ".*");
        return Regex::new(&format!("(?i)^{glob}$"))
            .is_ok_and(|r| r.is_match(url.as_str()) || r.is_match(host));
    }
    host == suffix || host.ends_with(&format!(".{suffix}"))
}

pub fn effective_glossary(s: &DesktopSettings) -> Vec<GlossaryEntry> {
    let mut terms = s.glossary.clone();
    let mut claimed: HashSet<_> = terms
        .iter()
        .filter(|e| e.domain.as_deref().unwrap_or_default().is_empty())
        .map(|e| e.k.trim().to_lowercase())
        .collect();
    terms.extend(
        PACKS
            .iter()
            .filter(|e| {
                e.group
                    .as_ref()
                    .is_some_and(|g| s.enabled_glossary_packs.contains(g))
                    && claimed.insert(e.k.to_lowercase())
            })
            .cloned(),
    );
    terms
}

#[derive(Default)]
pub struct GlossaryMatches {
    pub entries: Vec<GlossaryEntry>,
    pub protected_text: String,
    replacements: HashMap<usize, String>,
}
impl GlossaryMatches {
    pub fn restore(&self, text: &str) -> String {
        PLACEHOLDER
            .replace_all(text, |caps: &Captures<'_>| {
                caps.get(1)
                    .or_else(|| caps.get(2))
                    .and_then(|id| id.as_str().parse().ok())
                    .and_then(|id: usize| self.replacements.get(&id))
                    .cloned()
                    .unwrap_or_else(|| caps[0].to_owned())
            })
            .into_owned()
    }
    pub fn prompt_block(&self) -> String {
        let mut keep = Vec::new();
        let mut map = Vec::new();
        let mut blocks = Vec::new();
        for e in &self.entries {
            if e.v.trim().is_empty() {
                keep.push(e.k.trim());
            } else {
                map.push(format!("- {} → {}", e.k.trim(), e.v.trim()));
            }
        }
        if !keep.is_empty() {
            blocks.push(format!(
                "Keep Original (preserve exact source spelling): {}",
                keep.join(", ")
            ));
        }
        if !map.is_empty() {
            blocks.push(format!("Required Term Mappings:\n{}", map.join("\n")));
        }
        blocks.join("\n")
    }
}
fn word(b: u8) -> bool {
    b.is_ascii_alphanumeric() || b == b'_'
}

/// Claim longest spans first. An existing tag in the source is neither a term
/// nor a holder assigned by this operation (including on restoration).
pub fn match_glossary(
    text: &str,
    terms: &[GlossaryEntry],
    domain: Option<&str>,
) -> GlossaryMatches {
    let lower = text.to_lowercase();
    let mut candidates: Vec<_> = terms
        .iter()
        .filter(|e| {
            let k = e.k.trim();
            e.enabled
                && !k.is_empty()
                && matches_domain(domain, e.domain.as_deref())
                && if e.case_sensitive {
                    text.contains(k)
                } else {
                    lower.contains(&k.to_lowercase())
                }
        })
        .collect();
    candidates.sort_by_key(|e| (Reverse(e.k.trim().len()), e.domain.is_none()));
    let mut claimed = vec![false; text.len()];
    let mut spans = Vec::new();
    let mut result = GlossaryMatches::default();
    for m in TAG.find_iter(text) {
        claimed[m.range()].fill(true);
    }
    let bytes = text.as_bytes();
    for e in candidates {
        let key = e.k.trim();
        let before = word(key.as_bytes()[0]);
        let after = word(key.as_bytes()[key.len() - 1]);
        let Ok(re) = RegexBuilder::new(&regex::escape(key))
            .case_insensitive(!e.case_sensitive)
            .build()
        else {
            continue;
        };
        let mut hit = false;
        for m in re.find_iter(text) {
            if (before && m.start() > 0 && word(bytes[m.start() - 1]))
                || (after && m.end() < bytes.len() && word(bytes[m.end()]))
                || claimed[m.range()].contains(&true)
            {
                continue;
            }
            hit = true;
            claimed[m.range()].fill(true);
            spans.push((
                m.start(),
                m.end(),
                if e.v.trim().is_empty() {
                    m.as_str()
                } else {
                    e.v.trim()
                },
            ));
        }
        if hit {
            result.entries.push(e.clone());
        }
    }
    let used: HashSet<usize> = PLACEHOLDER
        .captures_iter(text)
        .filter_map(|c| c.get(1).or_else(|| c.get(2))?.as_str().parse().ok())
        .collect();
    spans.sort_unstable();
    let mut pos = 0;
    let mut id = 1;
    for (start, end, target) in spans {
        while used.contains(&id) {
            id += 1;
        }
        result.protected_text.push_str(&text[pos..start]);
        result
            .protected_text
            .push_str(&format!(r#"<m-g id="{id}"/>"#));
        result.replacements.insert(id, target.to_owned());
        id += 1;
        pos = end;
    }
    result.protected_text.push_str(&text[pos..]);
    result
}
pub fn compute_matched_glossary_signature(entries: &[GlossaryEntry]) -> String {
    let mut rows: Vec<_> = entries
        .iter()
        .map(|e| (&e.k, &e.v, &e.domain, e.case_sensitive))
        .collect();
    rows.sort_unstable();
    format!("{:x}", Sha256::digest(serde_json::to_vec(&rows).unwrap()))
}
