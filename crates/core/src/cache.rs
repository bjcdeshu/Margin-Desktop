use chrono::Utc;
use margin_contract::{ProviderConfig, TranslationRequest};
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, HashMap},
    sync::{Arc, Mutex},
    time::Duration,
};

pub const PROTOCOL_REV: &str = "desktop-direct-2";
pub const MAX_ENTRIES: usize = 2000;
pub const DEFAULT_TTL: Duration = Duration::from_secs(30 * 86400);

/// Serialize a tuple, not delimited strings: arbitrary user text cannot shift field boundaries.
pub fn cache_key(
    p: &ProviderConfig,
    r: &TranslationRequest,
    matched_glossary_sig: &str,
    style_guide: &str,
    protocol_rev: &str,
) -> String {
    let bytes = serde_json::to_vec(&(
        &p.id,
        &p.model,
        p.protocol,
        r.scene,
        r.action,
        &r.source_lang,
        &r.target_lang,
        &r.source_text,
        matched_glossary_sig,
        style_guide,
        &p.thinking_policy,
        protocol_rev,
        &p.base_url,
        &p.endpoints,
        &r.image_png_base64,
        &p.temperature_policy,
    ))
    .expect("serializable cache fields");
    format!("{:x}", Sha256::digest(bytes))
}

/// Stores an opaque key and an encrypted value in platform storage. Expiration is
/// absolute UTC epoch milliseconds; an L2 hit must not restart its TTL.
pub trait PersistentCacheBackend: Send + Sync {
    fn get(&self, key: &str) -> Option<(String, i64)>;
    fn put(&self, key: &str, value: &str, expires_at_ms: i64);
    fn clear(&self);
}
#[derive(Default)]
struct Lru {
    entries: HashMap<String, (String, i64, u64)>,
    order: BTreeMap<u64, String>,
    clock: u64,
}
impl Lru {
    fn remove(&mut self, key: &str) -> Option<(String, i64)> {
        let (text, expiry, stamp) = self.entries.remove(key)?;
        self.order.remove(&stamp);
        Some((text, expiry))
    }
    fn insert(&mut self, key: &str, text: &str, expiry: i64) {
        self.remove(key);
        if self.entries.len() >= MAX_ENTRIES {
            if let Some((_, old)) = self.order.pop_first() {
                self.entries.remove(&old);
            }
        }
        self.clock += 1;
        self.entries
            .insert(key.to_owned(), (text.to_owned(), expiry, self.clock));
        self.order.insert(self.clock, key.to_owned());
    }
}
#[derive(Default)]
pub struct TranslationCache {
    l1: Mutex<Lru>,
    backend: Option<Arc<dyn PersistentCacheBackend>>,
}
impl TranslationCache {
    pub fn with_backend(backend: Arc<dyn PersistentCacheBackend>) -> Self {
        Self {
            backend: Some(backend),
            ..Self::default()
        }
    }
    pub fn get(&self, key: &str) -> Option<String> {
        self.lookup(key, true)
    }
    pub fn lookup(&self, key: &str, persistent: bool) -> Option<String> {
        let mut lru = self.l1.lock().unwrap();
        let (text, expiry) = lru.remove(key).or_else(|| {
            if persistent {
                self.backend.as_ref()?.get(key)
            } else {
                None
            }
        })?;
        if expiry <= Utc::now().timestamp_millis() || text.trim().is_empty() {
            return None;
        }
        lru.insert(key, &text, expiry);
        Some(text)
    }
    pub fn put(&self, key: &str, value: &str, ttl: Duration) {
        self.store(key, value, ttl, true)
    }
    pub fn store(&self, key: &str, value: &str, ttl: Duration, persistent: bool) {
        if value.trim().is_empty() {
            return;
        }
        let mut lru = self.l1.lock().unwrap();
        let expires = Utc::now()
            .timestamp_millis()
            .saturating_add(i64::try_from(ttl.as_millis()).unwrap_or(i64::MAX));
        lru.insert(key, value, expires);
        if persistent {
            if let Some(b) = &self.backend {
                b.put(key, value, expires);
            }
        }
    }
    pub fn clear(&self) {
        let mut lru = self.l1.lock().unwrap();
        *lru = Lru::default();
        if let Some(b) = &self.backend {
            b.clear();
        }
    }
}
