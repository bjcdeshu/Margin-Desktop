//! Windows integration. All coordinates are physical pixels. Never do COM or clipboard work in a hook.
pub mod clipboard;
pub mod foreground;
pub mod hooks;
pub mod ipc;
pub mod uia;

#[cfg(not(windows))]
fn unsupported<T>() -> std::io::Result<T> {
    Err(std::io::ErrorKind::Unsupported.into())
}

#[cfg(windows)]
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}

#[cfg(windows)]
struct Apartment;
#[cfg(windows)]
impl Apartment {
    fn enter(mode: windows::Win32::System::Com::COINIT) -> std::io::Result<Self> {
        unsafe {
            windows::Win32::System::Com::CoInitializeEx(None, mode)
                .ok()
                .map_err(std::io::Error::other)?;
        }
        Ok(Self)
    }
}
#[cfg(windows)]
impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe { windows::Win32::System::Com::CoUninitialize() }
    }
}
