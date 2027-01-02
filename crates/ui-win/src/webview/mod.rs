use margin_contract::{HostToWebMessage, PhysicalRect, SurfaceId, WebToHostMessage};
use std::{io, path::PathBuf};

include!(concat!(env!("OUT_DIR"), "/embedded_assets.rs"));
pub const CSP:&str="default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self'; connect-src 'none'; object-src 'none'; frame-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
pub fn asset(path: &str) -> Option<(&'static str, &'static [u8])> {
    if !path.starts_with('/') || path.contains("..") || path.contains(['%', '\\', '#', '?']) {
        return None;
    }
    let i = ASSETS.binary_search_by_key(&path, |row| row.0).ok()?;
    Some((ASSETS[i].1, ASSETS[i].2))
}
/// Data URL for the imageDataUrl field in QuickInitSnapshot or ResultRunStarted.
pub fn png_data_url(bytes: &[u8]) -> String {
    use base64::{engine::general_purpose::STANDARD, Engine};
    let mut url = String::from("data:image/png;base64,");
    STANDARD.encode_string(bytes, &mut url);
    url
}
pub fn webview_dir() -> io::Result<PathBuf> {
    let dir = std::env::var_os("MARGIN_DESKTOP_DATA_DIR")
        .filter(|v| !v.is_empty())
        .map(PathBuf::from)
        .or_else(|| {
            std::env::var_os("LOCALAPPDATA").map(|v| PathBuf::from(v).join("MarginDesktop"))
        })
        .ok_or(io::ErrorKind::NotFound)?;
    Ok(dir.join("WebView2"))
}
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum TrayAction {
    Quick,
    Region,
    Settings,
    TogglePause,
    Quit,
}
#[derive(Debug, Clone)]
pub enum UiCommand {
    Show(SurfaceId, Option<PhysicalRect>),
    Hide(SurfaceId),
    Push(SurfaceId, Box<HostToWebMessage>),
    SetIdleTimeouts { web_ms: u64, studio_ms: u64 },
    Quit,
}
#[derive(Debug)]
pub enum UiEvent {
    Message(SurfaceId, Box<WebToHostMessage>),
    Tray(TrayAction),
    Closed(SurfaceId),
    Error(SurfaceId, String),
}
#[cfg(windows)]
mod shell;
#[cfg(windows)]
mod tray;
#[cfg(any(windows, test))]
mod window_state;
#[cfg(not(windows))]
mod shell {
    use super::*;
    pub struct Shell;
    pub struct UiProxy;
    impl Clone for UiProxy {
        fn clone(&self) -> Self {
            Self
        }
    }
    impl UiProxy {
        pub fn send(&self, _: UiCommand) -> io::Result<()> {
            Err(io::ErrorKind::Unsupported.into())
        }
    }
    impl Shell {
        pub fn new(_: bool, _: PathBuf) -> io::Result<Self> {
            Err(io::ErrorKind::Unsupported.into())
        }
        pub fn proxy(&self) -> UiProxy {
            UiProxy
        }
        pub fn run(self, _: impl FnMut(UiEvent)) -> io::Result<()> {
            Err(io::ErrorKind::Unsupported.into())
        }
    }
}
pub use shell::{Shell, UiProxy};

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn embedded_allowlist() {
        assert!(ASSETS.windows(2).all(|rows| rows[0].0 < rows[1].0));
        assert!(
            asset("/index.html").unwrap().1.is_ascii()
                || std::str::from_utf8(asset("/index.html").unwrap().1).is_ok()
        );
        for (key, mime, bytes) in ASSETS {
            assert!(asset(key).is_some());
            assert!(!mime.is_empty() && !bytes.is_empty())
        }
    }
    #[test]
    fn reject_traversal() {
        for path in [
            "/../index.html",
            "/%2e%2e/index.html",
            "/unknown",
            "//index.html",
            "/index.html?x",
            "/index.html\\..",
        ] {
            assert!(asset(path).is_none())
        }
    }
}
