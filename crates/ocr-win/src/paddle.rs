//! Dynamic ORT backend. Engines are constructed, used and dropped on the OCR thread.
use crate::unavailable;
use margin_contract::{ErrorCode, MarginError};
use std::{
    env, fs,
    path::{Path, PathBuf},
};
#[cfg(windows)]
mod ort;
#[cfg(windows)]
mod vision;

#[derive(Debug, Clone)]
pub struct Files {
    pub dll: PathBuf,
    pub det: PathBuf,
    pub rec: PathBuf,
}
// Numeric release components, then stable > prerelease. Numeric prerelease
// identifiers sort below nonnumeric ones; build metadata never affects order.
#[derive(PartialEq, Eq, PartialOrd, Ord)]
enum Identifier {
    Number(u64),
    Text(String),
}
fn version(p: &Path) -> (Vec<u64>, bool, Vec<Identifier>) {
    let name = p.file_name().unwrap_or_default().to_string_lossy();
    let release = name
        .split('+')
        .next()
        .unwrap_or_default()
        .trim_start_matches('v');
    let (core, pre) = release.split_once('-').unwrap_or((release, ""));
    let mut nums: Vec<_> = core.split('.').map_while(|n| n.parse().ok()).collect();
    while nums.last() == Some(&0) {
        nums.pop();
    }
    let suffix = pre
        .split('.')
        .map(|s| {
            s.parse()
                .map(Identifier::Number)
                .unwrap_or_else(|_| Identifier::Text(s.into()))
        })
        .collect();
    (nums, pre.is_empty(), suffix)
}
fn components(root: &Path) -> Vec<PathBuf> {
    let mut dirs: Vec<_> = fs::read_dir(root.join("components"))
        .into_iter()
        .flatten()
        .flatten()
        .map(|e| e.path())
        .filter(|p| p.join(".ready").is_file())
        .collect();
    dirs.sort_by_cached_key(|p| std::cmp::Reverse(version(p)));
    dirs
}
pub fn discover() -> Option<Files> {
    let mut candidates = Vec::new();
    if let Some(root) = env::var_os("MARGIN_DESKTOP_WINSHUN_DIR") {
        candidates.push(PathBuf::from(root))
    }
    if let Some(local) = env::var_os("LOCALAPPDATA").map(PathBuf::from) {
        let root = local.join("WinShun");
        candidates.extend(components(&root));
        candidates.push(root);
        candidates.push(local.join("Programs/WinShun"));
    }
    if let Some(base) = env::var_os("ProgramFiles") {
        candidates.push(PathBuf::from(base).join("WinShun"))
    }
    candidates.push(PathBuf::from(r"C:\Program Files\WinShun"));
    if let Some(paths) = env::var_os("PATH") {
        candidates.extend(env::split_paths(&paths).filter(|p| {
            p.file_name()
                .is_some_and(|s| s.eq_ignore_ascii_case("WinShun"))
                || p.join("WinShun.exe").is_file()
        }))
    }
    for root in candidates {
        if !root.is_absolute() {
            continue;
        }
        if root
            .parent()
            .and_then(Path::file_name)
            .is_some_and(|s| s.eq_ignore_ascii_case("components"))
            && !root.join(".ready").is_file()
        {
            continue;
        }
        let f = Files {
            dll: root.join("onnxruntime.dll"),
            det: root.join("ocr/PP-OCRv6_det_tiny.onnx"),
            rec: root.join("ocr/PP-OCRv6_rec_tiny.onnx"),
        };
        if [&f.dll, &f.det, &f.rec]
            .iter()
            .all(|p| p.metadata().is_ok_and(|m| m.is_file() && m.len() > 1024))
        {
            return Some(f);
        }
    }
    None
}
#[derive(Default)]
pub struct PaddleOcrEngine {
    // Drop sessions first, then environment and DLL. No Send/Sync overrides.
    #[cfg(windows)]
    sessions: Option<ort::Sessions>,
    #[cfg(windows)]
    runtime: Option<(Files, ort::Runtime)>,
}
impl PaddleOcrEngine {
    pub fn new() -> Self {
        Self::default()
    }
    pub fn is_loaded(&self) -> bool {
        #[cfg(windows)]
        {
            self.sessions.is_some()
        }
        #[cfg(not(windows))]
        {
            false
        }
    }
    pub fn unload_sessions(&mut self) {
        #[cfg(windows)]
        {
            self.sessions = None;
        }
    }
    pub fn recognize_png(&mut self, png: &[u8]) -> Result<String, MarginError> {
        self.recognize_checked(png, &|| false)
    }
    pub(crate) fn recognize_checked(
        &mut self,
        png: &[u8],
        cancel: &dyn Fn() -> bool,
    ) -> Result<String, MarginError> {
        if cancel() {
            return Err(MarginError::new(ErrorCode::Cancelled, "OCR cancelled"));
        }
        #[cfg(not(windows))]
        {
            let _ = png;
            Err(unavailable("PP-OCRv6 requires Windows"))
        }
        #[cfg(windows)]
        {
            let image = vision::Image::decode(png)?;
            if self.runtime.is_none() {
                let f = discover().ok_or_else(|| unavailable("WinShun OCR models unavailable"))?;
                let rt = ort::Runtime::load(&f)?;
                self.runtime = Some((f, rt));
            }
            let (files, rt) = self.runtime.as_ref().unwrap();
            if self.sessions.is_none() {
                self.sessions = Some(rt.sessions(files)?)
            }
            let sessions = self.sessions.as_ref().unwrap();
            let det = vision::Detector::new(&image);
            let mut data = det.tensor(&image);
            if cancel() {
                return Err(MarginError::new(ErrorCode::Cancelled, "OCR cancelled"));
            }
            let (prob, _) = rt.run(sessions, true, &mut data, det.w, det.h)?;
            drop(data);
            let boxes = det.boxes(&image, &prob);
            drop(prob);
            let mut pieces = vec![];
            for rect in boxes {
                if cancel() {
                    return Err(MarginError::new(ErrorCode::Cancelled, "OCR cancelled"));
                }
                let (w, mut data) = image.rec_tensor(rect);
                let (logits, shape) = rt.run(sessions, false, &mut data, w, 48)?;
                if let Some(text) = vision::ctc(&logits, &shape, &sessions.vocab) {
                    pieces.push((rect, text))
                }
            }
            Ok(vision::assemble(pieces))
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn versions() {
        assert!(version(Path::new("v2.10.1")) > version(Path::new("2.9.9")));
        assert!(version(Path::new("2.0.0")) > version(Path::new("2.0.0-beta")));
        assert!(version(Path::new("2.0.0-rc.11")) > version(Path::new("2.0.0-rc.2")))
    }
    #[cfg(windows)]
    #[test]
    fn real_paddle_reload() {
        if discover().is_none() {
            return;
        }
        let mut engine = PaddleOcrEngine::new();
        let regular = crate::service::tests::png();
        let narrow = crate::service::tests::render(3, 240, 28);
        for png in [regular, narrow] {
            let text = engine.recognize_png(&png).unwrap();
            eprintln!(
                "PP-OCRv6: {text}, vocabulary={}",
                engine.sessions.as_ref().unwrap().vocab.len()
            );
            assert!(text.contains("TEST"));
            assert!(engine.is_loaded());
            engine.unload_sessions();
            assert!(!engine.is_loaded());
        }
    }
}
