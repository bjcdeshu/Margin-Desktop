//! Dynamic ORT backend. Engines are constructed, used and dropped on the OCR thread.
use crate::unavailable;
use margin_contract::{ErrorCode, MarginError};
use std::{
    fs,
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
    if !verified_path(&root.join("components")) {
        return Vec::new();
    }
    let mut dirs: Vec<_> = fs::read_dir(root.join("components"))
        .into_iter()
        .flatten()
        .flatten()
        .map(|e| e.path())
        .filter(|p| verified_path(p) && p.join(".ready").is_file())
        .collect();
    dirs.sort_by_cached_key(|p| std::cmp::Reverse(version(p)));
    dirs
}
// Callers build candidates from canonical trusted anchors only. Require an exact
// match, not just a path prefix: neither junctions nor symlinks may redirect a
// component, the DLL (including its dependency directory), or a model.
fn verified_path(path: &Path) -> bool {
    path.is_absolute()
        && !path
            .components()
            .any(|c| c == std::path::Component::ParentDir)
        && path.canonicalize().is_ok_and(|actual| actual == path)
}

fn files_at(root: &Path) -> Option<Files> {
    if !verified_path(root) {
        return None;
    }
    let files = Files {
        dll: root.join("onnxruntime.dll"),
        det: root.join("ocr/PP-OCRv6_det_tiny.onnx"),
        rec: root.join("ocr/PP-OCRv6_rec_tiny.onnx"),
    };
    for path in [&files.dll, &files.det, &files.rec] {
        if !verified_path(path) || !path.metadata().is_ok_and(|m| m.is_file() && m.len() > 1024) {
            return None;
        }
    }
    Some(files)
}

fn winshun_files(root: &Path) -> Option<Files> {
    if !verified_path(root) {
        return None;
    }
    components(root)
        .into_iter()
        .find_map(|p| files_at(&p))
        .or_else(|| files_at(root))
}

#[cfg(windows)]
fn known_folder(id: &windows::core::GUID) -> Option<PathBuf> {
    use std::{ffi::OsString, os::windows::ffi::OsStringExt};
    use windows::Win32::{
        System::Com::CoTaskMemFree,
        UI::Shell::{SHGetKnownFolderPath, KF_FLAG_DEFAULT},
    };
    // SHGetKnownFolderPath allocates a NUL-terminated string with the COM allocator.
    let path = unsafe {
        let raw = SHGetKnownFolderPath(id, KF_FLAG_DEFAULT, None).ok()?;
        let path = PathBuf::from(OsString::from_wide(raw.as_wide()));
        CoTaskMemFree(Some(raw.0.cast()));
        path
    };
    if !path.is_absolute() {
        return None;
    }
    path.canonicalize().ok()
}

pub fn discover() -> Option<Files> {
    // Never use PATH, an environment override or the working directory for code loading.
    #[cfg(windows)]
    {
        use windows::Win32::UI::Shell::{FOLDERID_LocalAppData, FOLDERID_ProgramFiles};
        if let Some(local) = known_folder(&FOLDERID_LocalAppData) {
            if let Some(files) = winshun_files(&local.join("WinShun"))
                .or_else(|| files_at(&local.join("Programs/WinShun")))
            {
                return Some(files);
            }
        }
        if let Some(files) =
            known_folder(&FOLDERID_ProgramFiles).and_then(|base| files_at(&base.join("WinShun")))
        {
            return Some(files);
        }
    }
    let exe = std::env::current_exe().ok()?.canonicalize().ok()?;
    files_at(exe.parent()?)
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
    fn discovery_requires_canonical_roots_and_ready_components() {
        let base = std::env::current_exe()
            .unwrap()
            .canonicalize()
            .unwrap()
            .parent()
            .unwrap()
            .join(format!("ocr-discovery-{}", std::process::id()));
        let root = base.join("WinShun");
        let component = root.join("components").join("v2.0");
        fs::create_dir(&base).unwrap();
        fs::create_dir_all(component.join("ocr")).unwrap();
        for file in [
            "onnxruntime.dll",
            "ocr/PP-OCRv6_det_tiny.onnx",
            "ocr/PP-OCRv6_rec_tiny.onnx",
        ] {
            fs::write(component.join(file), [0; 1025]).unwrap();
        }
        assert!(winshun_files(&root).is_none());
        fs::write(component.join(".ready"), []).unwrap();
        assert_eq!(
            winshun_files(&root).unwrap().dll,
            component.join("onnxruntime.dll")
        );
        assert!(files_at(Path::new(".")).is_none());
        // Joining to a verbatim Windows path normalizes '..' before the check.
        let mut traversal = component.join("ocr").into_os_string();
        traversal.push(std::path::MAIN_SEPARATOR_STR);
        traversal.push("..");
        assert!(files_at(Path::new(&traversal)).is_none());
        #[cfg(windows)]
        if std::os::windows::fs::symlink_dir(&component, base.join("redirect")).is_ok() {
            assert!(files_at(&base.join("redirect")).is_none());
        }
        fs::remove_dir_all(base).unwrap();
    }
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
