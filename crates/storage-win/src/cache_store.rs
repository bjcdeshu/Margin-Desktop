//! The in-memory L2 index contains ciphertext too. Never persist source, labels or URLs.
use crate::{atomic::write_atomic, dpapi};
use chrono::Utc;
use margin_core::PersistentCacheBackend;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::VecDeque,
    fs, io,
    path::{Path, PathBuf},
    sync::Mutex,
};

pub const DEFAULT_BYTE_CAP: usize = 16 * 1024 * 1024;
pub const MAX_TTL_MS: i64 = 30 * 24 * 3600 * 1000;
#[derive(Serialize, Deserialize, Clone)]
struct Entry {
    key: String,
    payload: String,
    expires_at_ms: i64,
}
fn hash(key: &str) -> String {
    format!("{:x}", Sha256::digest(key.as_bytes()))
}
pub struct EncryptedL2Cache {
    path: PathBuf,
    cap: usize,
    entries: Mutex<VecDeque<Entry>>,
}
impl EncryptedL2Cache {
    pub fn open(path: impl AsRef<Path>) -> io::Result<Self> {
        Self::with_byte_cap(path, DEFAULT_BYTE_CAP)
    }
    pub fn with_byte_cap(path: impl AsRef<Path>, cap: usize) -> io::Result<Self> {
        let path = path.as_ref().to_owned();
        if cap < 2 {
            return Err(io::ErrorKind::InvalidInput.into());
        }
        let mut entries: VecDeque<Entry> = match fs::metadata(&path) {
            Ok(m) if m.len() <= cap as u64 => serde_json::from_slice(&fs::read(&path)?)?,
            Ok(_) => {
                write_atomic(&path, b"[]")?;
                VecDeque::new()
            }
            Err(e) if e.kind() == io::ErrorKind::NotFound => VecDeque::new(),
            Err(e) => return Err(e),
        };
        let now = Utc::now().timestamp_millis();
        let n = entries.len();
        entries.retain(|e| {
            e.expires_at_ms > now
                && e.expires_at_ms <= now + MAX_TTL_MS
                && e.key.len() == 64
                && e.key.bytes().all(|c| c.is_ascii_hexdigit())
                && e.payload.starts_with(dpapi::PREFIX)
        });
        if n != entries.len() {
            write_atomic(&path, &serde_json::to_vec(&entries)?)?
        }
        Ok(Self {
            path,
            cap,
            entries: Mutex::new(entries),
        })
    }
    pub fn size_bytes(&self) -> u64 {
        fs::metadata(&self.path).map_or(0, |m| m.len())
    }
    pub fn get(&self, key: &str) -> Option<(String, i64)> {
        let k = hash(key);
        let now = Utc::now().timestamp_millis();
        let rows = self.entries.lock().ok()?;
        let e = rows.iter().find(|e| e.key == k && e.expires_at_ms > now)?;
        Some((dpapi::unprotect(&e.payload).ok()?, e.expires_at_ms))
    }
    pub fn put(&self, key: &str, value: &str, expires_at_ms: i64) -> io::Result<()> {
        let now = Utc::now().timestamp_millis();
        let key = hash(key);
        let expires_at_ms = expires_at_ms.min(now + MAX_TTL_MS);
        let mut rows = self
            .entries
            .lock()
            .map_err(|_| io::Error::other("cache unavailable"))?;
        let mut next = rows.clone();
        next.retain(|e| e.key != key && e.expires_at_ms > now);
        if expires_at_ms > now && !value.is_empty() && value.len() <= self.cap {
            let entry = Entry {
                key,
                payload: dpapi::protect(value)?,
                expires_at_ms,
            };
            if serde_json::to_vec(&entry)?.len() + 2 <= self.cap {
                next.push_back(entry)
            }
        }
        // Each compact JSON element costs its serialized size plus a comma.
        let mut document = serde_json::to_vec(&next)?;
        let mut n = document.len();
        while n > self.cap {
            let Some(old) = next.pop_front() else { break };
            n = n.saturating_sub(serde_json::to_vec(&old)?.len() + 1);
        }
        if n != document.len() {
            document = serde_json::to_vec(&next)?;
        }
        write_atomic(&self.path, &document)?;
        *rows = next;
        Ok(())
    }
    pub fn clear(&self) -> io::Result<()> {
        let mut rows = self
            .entries
            .lock()
            .map_err(|_| io::Error::other("cache unavailable"))?;
        write_atomic(&self.path, b"[]")?;
        rows.clear();
        Ok(())
    }
}
impl PersistentCacheBackend for EncryptedL2Cache {
    fn get(&self, key: &str) -> Option<(String, i64)> {
        self.get(key)
    }
    fn put(&self, key: &str, value: &str, expires: i64) {
        let _ = self.put(key, value, expires);
    }
    fn clear(&self) {
        let _ = self.clear();
    }
}
#[cfg(all(test, windows))]
mod tests {
    use super::*;
    #[test]
    fn encrypted_cache() {
        let d = crate::tests::Dir::new();
        let path = d.0.join("l2.dpapi.json");
        let c = EncryptedL2Cache::with_byte_cap(&path, 1024).unwrap();
        for i in 0..5 {
            c.put(&format!("source{i}"), "private译文", i64::MAX)
                .unwrap();
        }
        let dump = fs::read_to_string(&path).unwrap();
        assert!(
            dump.contains(dpapi::PREFIX)
                && !dump.contains("source")
                && !dump.contains("private")
                && !dump.contains("译文")
        );
        assert!(dump.len() <= 1024);
        drop(c);
        let c = EncryptedL2Cache::open(&path).unwrap();
        let (text, exp) = c.get("source4").unwrap();
        assert_eq!(text, "private译文");
        assert!(exp <= Utc::now().timestamp_millis() + MAX_TTL_MS);
        assert!(c.get("source0").is_none());
        c.put("source4", "stale", 1).unwrap();
        assert!(c.get("source4").is_none());
        c.clear().unwrap();
        assert_eq!(fs::read(path).unwrap(), b"[]");
    }
}
