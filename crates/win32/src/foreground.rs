use margin_contract::{DesktopSettings, PhysicalPoint, PhysicalRect, SelectionTriggerMode};

#[derive(Default, Debug, Clone)]
pub struct Foreground {
    pub hwnd: isize,
    pub process_id: u32,
    pub process_name: String,
    pub class_name: String,
    pub title: String,
    pub bounds: PhysicalRect,
    pub is_own_window: bool,
    pub is_fullscreen: bool,
}

pub fn process_stem(name: &str) -> String {
    let s = name
        .trim()
        .rsplit(['\\', '/'])
        .next()
        .unwrap_or_default()
        .to_lowercase();
    s.strip_suffix(".exe").unwrap_or(&s).trim().to_owned()
}
pub fn is_browser(name: &str) -> bool {
    matches!(
        process_stem(name).as_str(),
        "chrome" | "msedge" | "brave" | "vivaldi" | "arc" | "firefox" | "opera" | "zen"
    )
}
pub fn is_ide(name: &str) -> bool {
    matches!(
        process_stem(name).as_str(),
        "code"
            | "code - insiders"
            | "antigravity"
            | "cursor"
            | "windsurf"
            | "zed"
            | "devenv"
            | "idea64"
            | "rider64"
            | "pycharm64"
            | "webstorm64"
            | "goland64"
            | "clion64"
            | "rustrover64"
            | "sublime_text"
            | "notepad++"
            | "nvim-qt"
    )
}
pub fn is_password_manager(name: &str) -> bool {
    let s = process_stem(name);
    s.starts_with("keepass")
        || matches!(
            s.as_str(),
            "1password" | "bitwarden" | "enpass" | "dashlane" | "roboform"
        )
}
pub fn is_terminal(name: &str, class: &str) -> bool {
    matches!(
        process_stem(name).as_str(),
        "windowsterminal"
            | "wt"
            | "powershell"
            | "pwsh"
            | "cmd"
            | "conhost"
            | "wsl"
            | "wslhost"
            | "bash"
            | "mintty"
            | "wezterm"
            | "wezterm-gui"
            | "alacritty"
            | "hyper"
            | "tabby"
            | "warp"
    ) || matches!(
        class.trim().to_ascii_lowercase().as_str(),
        "consolewindowclass"
            | "cascadia_hosting_window_class"
            | "mintty"
            | "putty"
            | "virtualconsoleclass"
    )
}
#[derive(Debug, Copy, Clone, PartialEq, Eq)]
pub enum Trigger {
    Region,
    Quick,
    Selection,
    Direct,
    Input,
    TripleSpace,
}
impl Foreground {
    pub fn unsafe_for_chords(&self) -> bool {
        is_terminal(&self.process_name, &self.class_name) || is_password_manager(&self.process_name)
    }
    pub fn allows(
        &self,
        trigger: Trigger,
        settings: &DesktopSettings,
        password: bool,
        blocked: &[String],
    ) -> bool {
        use Trigger::*;
        if matches!(trigger, Region | Quick) {
            return true;
        }
        if self.hwnd == 0
            || self.is_own_window
            || self.is_fullscreen
            || password
            || is_password_manager(&self.process_name)
            || (settings.desktop.browser_auto_yield && is_browser(&self.process_name))
        {
            return false;
        }
        match trigger {
            Selection => {
                !settings.desktop.paused_hooks
                    && settings.selection.enabled
                    && settings.selection.trigger_mode != SelectionTriggerMode::Off
            }
            Input | TripleSpace => {
                settings.input.enabled
                    && (trigger == Input
                        || (!settings.desktop.paused_hooks && settings.input.triple_space_trigger))
                    && !blocked
                        .iter()
                        .any(|p| process_stem(p) == process_stem(&self.process_name))
                    && (!(trigger == Input
                        || settings.desktop.suppress_triple_space_in_sensitive_apps)
                        || !is_terminal(&self.process_name, &self.class_name))
            }
            _ => true,
        }
    }
}

pub fn fullscreen(class: &str, style: u32, d3d: bool, r: PhysicalRect, m: PhysicalRect) -> bool {
    if matches!(
        class.to_ascii_lowercase().as_str(),
        "progman" | "workerw" | "shell_traywnd" | "shell_secondarytraywnd"
    ) {
        return false;
    }
    d3d || (style & (0x00c00000 | 0x01000000) == 0
        && m.width > 0
        && m.height > 0
        && r.left <= m.left
        && r.top <= m.top
        && r.right() >= m.right()
        && r.bottom() >= m.bottom())
}
#[derive(Default, Debug, Clone, Copy)]
pub struct Monitor {
    pub work: PhysicalRect,
    pub bounds: PhysicalRect,
    pub dpi: u32,
}
impl Monitor {
    pub fn scale(self) -> f32 {
        self.dpi.max(96) as f32 / 96.
    }
}
#[cfg(windows)]
mod platform {
    use super::*;
    use std::ptr::null_mut;
    use windows_sys::Win32::{
        Foundation::*,
        Graphics::Gdi::*,
        System::{Registry::*, Threading::*},
        UI::{HiDpi::*, Shell::*, WindowsAndMessaging::*},
    };
    fn rect(r: RECT) -> PhysicalRect {
        PhysicalRect {
            left: r.left,
            top: r.top,
            width: r.right - r.left,
            height: r.bottom - r.top,
        }
    }
    fn monitor(h: HMONITOR) -> Monitor {
        unsafe {
            let mut mi: MONITORINFO = std::mem::zeroed();
            mi.cbSize = size_of::<MONITORINFO>() as _;
            GetMonitorInfoW(h, &mut mi);
            let (mut dpi, mut y) = (96, 96);
            GetDpiForMonitor(h, MDT_EFFECTIVE_DPI, &mut dpi, &mut y);
            let mut work = rect(mi.rcWork);
            let pad = 6.max((dpi as f32 / 16.).round() as i32);
            if work.top == mi.rcMonitor.top && work.height > pad + 120 {
                work.top += pad;
                work.height -= pad;
            }
            Monitor {
                work,
                bounds: rect(mi.rcMonitor),
                dpi,
            }
        }
    }
    pub fn monitor_from_point(p: PhysicalPoint) -> Monitor {
        unsafe {
            monitor(MonitorFromPoint(
                POINT { x: p.x, y: p.y },
                MONITOR_DEFAULTTONEAREST,
            ))
        }
    }
    pub fn monitor_from_rect(r: PhysicalRect) -> Monitor {
        unsafe {
            monitor(MonitorFromRect(
                &RECT {
                    left: r.left,
                    top: r.top,
                    right: r.right(),
                    bottom: r.bottom(),
                },
                MONITOR_DEFAULTTONEAREST,
            ))
        }
    }
    pub fn process_name(hwnd: isize) -> String {
        unsafe {
            let mut pid = 0;
            GetWindowThreadProcessId(hwnd as HWND, &mut pid);
            let h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
            if h.is_null() {
                return String::new();
            }
            let mut buf = [0u16; 2048];
            let mut len = buf.len() as u32;
            let ok = QueryFullProcessImageNameW(h, 0, buf.as_mut_ptr(), &mut len);
            CloseHandle(h);
            if ok == 0 {
                return String::new();
            }
            process_stem(&String::from_utf16_lossy(&buf[..len as usize]))
        }
    }
    pub fn snapshot() -> Foreground {
        unsafe {
            let h = GetForegroundWindow();
            let mut fg = Foreground::default();
            if h.is_null() {
                return fg;
            }
            fg.hwnd = h as isize;
            GetWindowThreadProcessId(h, &mut fg.process_id);
            fg.is_own_window = fg.process_id == std::process::id();
            fg.process_name = process_name(fg.hwnd);
            let mut buf = [0u16; 256];
            let n = GetClassNameW(h, buf.as_mut_ptr(), 256);
            fg.class_name = String::from_utf16_lossy(&buf[..n as usize]);
            let n = GetWindowTextW(h, buf.as_mut_ptr(), 256);
            fg.title = String::from_utf16_lossy(&buf[..n as usize]);
            let mut r = std::mem::zeroed();
            if GetWindowRect(h, &mut r) != 0 {
                fg.bounds = rect(r);
                let mut state = 0;
                let d3d = SHQueryUserNotificationState(&mut state) == 0
                    && state == QUNS_RUNNING_D3D_FULL_SCREEN;
                fg.is_fullscreen = fullscreen(
                    &fg.class_name,
                    GetWindowLongW(h, GWL_STYLE) as _,
                    d3d,
                    fg.bounds,
                    monitor(MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST)).bounds,
                );
            }
            fg
        }
    }
    pub fn is_system_dark_theme() -> bool {
        unsafe {
            let mut value = 1u32;
            RegGetValueW(
                HKEY_CURRENT_USER,
                crate::wide(r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")
                    .as_ptr(),
                crate::wide("AppsUseLightTheme").as_ptr(),
                RRF_RT_REG_DWORD,
                null_mut(),
                (&mut value as *mut u32).cast(),
                &mut 4,
            ) == 0
                && value == 0
        }
    }
    pub fn caret_rect() -> Option<PhysicalRect> {
        unsafe {
            let mut info: GUITHREADINFO = std::mem::zeroed();
            info.cbSize = size_of::<GUITHREADINFO>() as _;
            if GetGUIThreadInfo(0, &mut info) == 0 || info.hwndCaret.is_null() {
                return None;
            }
            let mut r = rect(info.rcCaret);
            let mut p = POINT {
                x: r.left,
                y: r.top,
            };
            if ClientToScreen(info.hwndCaret, &mut p) == 0 {
                return None;
            }
            r.left = p.x;
            r.top = p.y;
            Some(r)
        }
    }
}
#[cfg(not(windows))]
mod platform {
    use super::*;
    pub fn snapshot() -> Foreground {
        Foreground::default()
    }
    pub fn process_name(_: isize) -> String {
        String::new()
    }
    pub fn monitor_from_rect(_: PhysicalRect) -> Monitor {
        Monitor::default()
    }
    pub fn monitor_from_point(_: PhysicalPoint) -> Monitor {
        Monitor::default()
    }
    pub fn is_system_dark_theme() -> bool {
        false
    }
    pub fn caret_rect() -> Option<PhysicalRect> {
        None
    }
}
pub use platform::*;

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn startallback_safe() {
        let r = PhysicalRect {
            left: -1920,
            top: 0,
            width: 1920,
            height: 1080,
        };
        assert!(fullscreen("game", 0, false, r, r));
        for style in [0xc00000, 0x1000000] {
            assert!(!fullscreen("editor", style, false, r, r));
            assert!(fullscreen("game", style, true, r, r))
        }
        assert!(!fullscreen("WorkerW", 0, true, r, r));
        assert!(!fullscreen(
            "game",
            0,
            false,
            PhysicalRect { height: 1079, ..r },
            r
        ));
    }
    #[test]
    fn browser_and_terminal() {
        assert!(is_browser(r"C:\Apps\MsEdge.EXE"));
        assert!(!is_browser("msedgewebview2"));
        assert!(is_terminal("unknown", "PuTTY"));
        assert!(is_password_manager("KeePassXC.exe"));
    }
}
