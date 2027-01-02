//! Input diagnostics deliberately accept only closed event types, never payloads or error messages.
use super::{CommitError, ReadSkip};
use margin_contract::ErrorCode;
use margin_win32::foreground::process_stem;
use std::{
    fs::OpenOptions,
    io::{self, Seek, SeekFrom, Write},
    path::{Path, PathBuf},
    sync::Mutex,
    time::Instant,
};

const LIMIT: u64 = 128 * 1024;

pub(super) enum Extract {
    Uia,
    Clipboard,
}

#[derive(Clone, Copy)]
pub(super) enum Stage {
    ReadSkip(ReadSkip),
    Translating,
    TranslateErr(ErrorCode),
    CommitErr(CommitError),
    Success,
}

pub(super) struct InputLog {
    path: PathBuf,
    start: Instant,
    trigger: &'static str,
    process: String,
    pub method: Extract,
}

impl InputLog {
    pub fn new(dir: &Path, triple: bool, process: &str) -> Self {
        let process = process_stem(process)
            .chars()
            .take(64)
            .map(|c| {
                if c.is_alphanumeric() || matches!(c, '-' | '_' | '+' | '.') {
                    c
                } else {
                    '_'
                }
            })
            .collect();
        Self {
            path: dir.join("diagnostic.log"),
            start: Instant::now(),
            trigger: if triple { "triple-space" } else { "hotkey" },
            process,
            method: Extract::Uia,
        }
    }

    fn line(&self, stage: Stage) -> String {
        let outcome = match stage {
            Stage::ReadSkip(reason) => format!("read-skip({reason:?})"),
            Stage::Translating => "translating".into(),
            Stage::TranslateErr(code) => format!("translate-err({code:?})"),
            Stage::CommitErr(reason) => format!("commit-err({reason:?})"),
            Stage::Success => "ok".into(),
        };
        let method = match self.method {
            Extract::Uia => "uia",
            Extract::Clipboard => "clipboard",
        };
        format!(
            "{} trigger={} process={} extract={method} latency_ms={} {outcome}\n",
            chrono::Utc::now().format("%FT%T%.3fZ"),
            self.trigger,
            self.process,
            self.start.elapsed().as_millis()
        )
    }

    // Called on blocking workers only. A logging failure must never affect a paste.
    pub fn record(&self, stage: Stage) {
        let _ = self.append(&self.line(stage));
    }
    fn append(&self, line: &str) -> io::Result<()> {
        static LOCK: Mutex<()> = Mutex::new(());
        let _lock = LOCK.lock().unwrap_or_else(|e| e.into_inner());
        let mut file = OpenOptions::new()
            .create(true)
            .write(true)
            .truncate(false)
            .open(&self.path)?;
        if file.seek(SeekFrom::End(0))? + line.len() as u64 > LIMIT {
            file.set_len(0)?;
            file.rewind()?;
        }
        file.write_all(line.as_bytes())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rollover_discards_old_bytes_and_keeps_appending() {
        let mut log = InputLog::new(Path::new("."), false, "Editor.exe");
        log.path =
            std::env::temp_dir().join(format!("margin-diag-{}.log", crate::image_store::token()));
        std::fs::File::create_new(&log.path)
            .unwrap()
            .set_len(LIMIT)
            .unwrap();
        log.record(Stage::CommitErr(CommitError::ClipboardBusy));
        log.record(Stage::CommitErr(CommitError::Interrupted));
        log.record(Stage::Success);
        let data = std::fs::read_to_string(&log.path).unwrap();
        std::fs::remove_file(&log.path).unwrap();
        assert_eq!(data.lines().count(), 3);
        assert!(data.len() < 512 && !data.contains('\0'));
        assert!(data.contains("trigger=hotkey process=editor extract=uia"));
        assert!(data.contains("commit-err(ClipboardBusy)\n"));
        assert!(data.contains("commit-err(Interrupted)\n"));
        assert!(data.ends_with(" ok\n"));
    }

    #[test]
    fn diagnostics_are_single_line_stem_and_code_only() {
        let mut log = InputLog::new(Path::new("."), true, "C:\\private\\Editor\r\nApp.EXE");
        log.method = Extract::Clipboard;
        let line = log.line(Stage::TranslateErr(ErrorCode::AuthDenied));
        assert_eq!(line.lines().count(), 1);
        assert!(!line.contains("private"));
        assert!(
            line.contains("trigger=triple-space process=editor__app extract=clipboard latency_ms=")
        );
        assert!(line.ends_with(" translate-err(AuthDenied)\n"));
    }
}
