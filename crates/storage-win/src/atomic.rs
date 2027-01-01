//! Same-directory atomic replacement. Neither errors nor cleanup unlink a target.
use std::{
    fs::{self, File, OpenOptions},
    io::{self, Write},
    path::{Path, PathBuf},
    sync::atomic::{AtomicU64, Ordering},
};
static NEXT: AtomicU64 = AtomicU64::new(0);
struct Temp(PathBuf);
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = fs::remove_file(&self.0);
    }
}

pub fn write_atomic(target: &Path, bytes: &[u8]) -> io::Result<()> {
    replace(target, |f| f.write_all(bytes))
}
fn replace(target: &Path, write: impl FnOnce(&mut File) -> io::Result<()>) -> io::Result<()> {
    let name = target.file_name().ok_or(io::ErrorKind::InvalidInput)?;
    fs::create_dir_all(target.parent().ok_or(io::ErrorKind::InvalidInput)?)?;
    let (guard, mut file) = loop {
        let mut tmp = name.to_owned();
        tmp.push(format!(
            ".tmp.{}.{}",
            std::process::id(),
            NEXT.fetch_add(1, Ordering::Relaxed)
        ));
        let path = target.with_file_name(tmp);
        match OpenOptions::new().create_new(true).write(true).open(&path) {
            Ok(f) => break (Temp(path), f),
            Err(e) if e.kind() == io::ErrorKind::AlreadyExists => continue,
            Err(e) => return Err(e),
        }
    };
    // A concurrent startup scavenger skips live writers. std::fs::rename uses
    // MoveFileExW with REPLACE_EXISTING on Windows, not delete-then-rename.
    let outcome = (|| {
        file.lock()?;
        write(&mut file)?;
        file.sync_all()?;
        fs::rename(&guard.0, target)
    })();
    drop(file);
    drop(guard);
    outcome
}
/// Call at startup. Leave the only recoverable copy alone if the target is missing or corrupt.
pub fn cleanup_stale_temps(dir: &Path) -> io::Result<usize> {
    let mut removed = 0;
    for e in fs::read_dir(dir)? {
        let e = e?;
        if !e.file_type()?.is_file() {
            continue;
        }
        let name = e.file_name();
        let Some((base, suffix)) = name.to_str().and_then(|s| s.rsplit_once(".tmp.")) else {
            continue;
        };
        if base.is_empty() || suffix.is_empty() || base.contains(".tmp.") {
            continue;
        }
        let canonical = dir.join(base);
        if !canonical.is_file() {
            continue;
        }
        let Ok(bytes) = fs::read(canonical) else {
            continue;
        };
        if serde_json::from_slice::<serde_json::Value>(
            bytes.strip_prefix(&[0xef, 0xbb, 0xbf]).unwrap_or(&bytes),
        )
        .is_err()
        {
            continue;
        }
        let Ok(tmp) = File::open(e.path()) else {
            continue;
        };
        if tmp.try_lock().is_err() {
            continue;
        }
        if fs::remove_file(e.path()).is_ok() {
            removed += 1
        }
    }
    Ok(removed)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn live_temp_is_not_abandoned() {
        let dir = crate::tests::Dir::new();
        let path = dir.0.join("settings.json");
        write_atomic(&path, b"{}").unwrap();
        replace(&path, |f| {
            f.write_all(b"[]")?;
            assert_eq!(cleanup_stale_temps(&dir.0)?, 0);
            Ok(())
        })
        .unwrap();
        assert_eq!(fs::read(path).unwrap(), b"[]");
    }
    #[cfg(windows)]
    #[test]
    fn sharing_violation_keeps_target() {
        use std::os::windows::fs::OpenOptionsExt;
        let d = crate::tests::Dir::new();
        let path = d.0.join("settings.json");
        write_atomic(&path, b"{}").unwrap();
        let lock = File::options()
            .read(true)
            .share_mode(0)
            .open(&path)
            .unwrap();
        assert!(write_atomic(&path, b"[]").is_err());
        drop(lock);
        assert_eq!(fs::read(path).unwrap(), b"{}");
        assert_eq!(fs::read_dir(&d.0).unwrap().count(), 1);
    }
    #[test]
    fn failure_and_recovery() {
        let d = crate::tests::Dir::new();
        let p = d.0.join("settings.json");
        write_atomic(&p, b"{}").unwrap();
        assert!(replace(&p, |f| {
            f.write_all(b"bad")?;
            Err(io::Error::other("injected"))
        })
        .is_err());
        assert_eq!(fs::read(&p).unwrap(), b"{}");
        assert_eq!(fs::read_dir(&d.0).unwrap().count(), 1);
        write_atomic(&p, b"[]").unwrap();
        for name in [
            "settings.json.tmp.12.2",
            "bad.json.tmp.3",
            "bad.json",
            "missing.tmp.1",
        ] {
            fs::write(d.0.join(name), b"x").unwrap();
        }
        assert_eq!(cleanup_stale_temps(&d.0).unwrap(), 1);
        assert!(!d.0.join("settings.json.tmp.12.2").exists());
        assert_eq!(fs::read(&p).unwrap(), b"[]");
    }
}
