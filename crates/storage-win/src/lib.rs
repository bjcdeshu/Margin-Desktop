//! Windows secrets, migration and encrypted storage. No plaintext fallback.
pub mod atomic;
pub mod cache_store;
pub mod dpapi;
pub mod store;
pub use cache_store::EncryptedL2Cache;
pub use store::SettingsStore;

#[cfg(test)]
mod tests {
    use std::{
        fs,
        path::PathBuf,
        sync::atomic::{AtomicU64, Ordering},
    };
    pub struct Dir(pub PathBuf);
    impl Dir {
        pub fn new() -> Self {
            static ID: AtomicU64 = AtomicU64::new(0);
            let path = std::env::temp_dir().join(format!(
                "margin-store-{}-{}-{}",
                std::process::id(),
                chrono::Utc::now().timestamp_micros(),
                ID.fetch_add(1, Ordering::Relaxed)
            ));
            fs::create_dir(&path).unwrap();
            Self(path)
        }
    }
    impl Drop for Dir {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }
}
