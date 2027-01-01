//! Times are monotonic milliseconds. Hook callers must filter injected input.
use margin_contract::{DesktopSettings, PhysicalPoint, SelectionTriggerMode};
use std::collections::HashMap;
mod geometry;
mod lifecycle;
pub use geometry::*;
pub use lifecycle::*;

pub const TRIPLE_SPACE_WINDOW_MS: u64 = 600;
pub const WITNESS_TTL_MS: u64 = 60_000;
#[derive(Debug)]
pub struct TripleSpaceFsm {
    hwnd: isize,
    armed: bool,
    taps: u8,
    last_ms: u64,
    first_ms: u64,
    window_ms: u64,
    witness: HashMap<isize, u64>,
}
impl Default for TripleSpaceFsm {
    fn default() -> Self {
        Self::new(TRIPLE_SPACE_WINDOW_MS)
    }
}
impl TripleSpaceFsm {
    pub fn new(window_ms: u64) -> Self {
        Self {
            hwnd: 0,
            armed: false,
            taps: 0,
            last_ms: 0,
            first_ms: 0,
            window_ms: window_ms.clamp(600, 950),
            witness: HashMap::new(),
        }
    }
    pub fn reset(&mut self) {
        self.armed = false;
        self.taps = 0;
        self.hwnd = 0;
    }
    pub fn mouse_click(&mut self) {
        self.reset()
    }
    pub fn non_space_key(&mut self) {
        self.reset()
    }
    pub fn space_down(&mut self, hwnd: isize, now_ms: u64) {
        if self.hwnd != hwnd || now_ms < self.last_ms {
            self.reset()
        };
        self.hwnd = hwnd;
        self.armed = hwnd != 0;
    }
    pub fn space_up(&mut self, hwnd: isize, now_ms: u64) -> bool {
        if self.hwnd != hwnd {
            self.reset();
            return false;
        }
        if !std::mem::take(&mut self.armed) {
            return false;
        }
        // v1 measures inter-tap time on releases (not the autorepeating key downs).
        if self.taps == 0
            || now_ms < self.last_ms
            || now_ms - self.last_ms > self.window_ms
            || now_ms - self.first_ms > 1400.max(2 * self.window_ms)
        {
            self.taps = 0;
            self.first_ms = now_ms;
        }
        self.last_ms = now_ms;
        self.taps += 1;
        if self.taps == 3 {
            self.reset();
            true
        } else {
            false
        }
    }
    pub fn record_typing_witness(&mut self, hwnd: isize, now_ms: u64) {
        if hwnd != 0 {
            self.witness
                .retain(|_, t| now_ms.saturating_sub(*t) <= WITNESS_TTL_MS);
            self.witness.insert(hwnd, now_ms);
        }
    }
    pub fn has_recent_typing_witness(&self, hwnd: isize, now_ms: u64) -> bool {
        self.witness
            .get(&hwnd)
            .is_some_and(|&t| now_ms >= t && now_ms - t <= WITNESS_TTL_MS)
    }
    pub fn forget_window(&mut self, hwnd: isize) {
        self.witness.remove(&hwnd);
        if self.hwnd == hwnd {
            self.reset()
        }
    }
}
pub fn is_edit_or_ime_witness_key(vk: u32, ctrl: bool, shift: bool, alt: bool) -> bool {
    if alt {
        return false;
    }
    if ctrl {
        return matches!(vk, 0x56 | 0x58 | 0x5a);
    }
    (shift && vk == 0x2d)
        || matches!(vk,0xe5|0xe7|8|0x2e|13|0x30..=0x39|0x41..=0x5a|0x60..=0x6f|0xba..=0xc0|0xdb..=0xdf|0xe2)
}
fn sentinel(c: char) -> bool {
    matches!(c, '\r' | '\n' | '\0' | '\u{200b}'..='\u{200d}' | '\u{feff}')
}
/// Use *after* a physical triple. Editors may consume one space while committing IME.
pub fn strip_and_verify_triple_space_draft(raw: &str) -> Option<&str> {
    let raw = raw.trim_end_matches(sentinel);
    if raw
        .chars()
        .rev()
        .take_while(|c| matches!(c, ' ' | '\u{a0}' | '\u{3000}' | '\u{2000}'..='\u{200a}'))
        .take(2)
        .count()
        < 2
    {
        return None;
    }
    let draft = raw
        .trim_end_matches(|c: char| c.is_whitespace() || sentinel(c))
        .trim();
    (!draft.is_empty()).then_some(draft)
}
#[derive(Default, Debug, Clone)]
pub struct ForegroundContext {
    pub hwnd: isize,
    pub process_name: String,
    pub window_class: String,
    pub own_window: bool,
    pub fullscreen: bool,
    pub password_field: bool,
    pub integrated_terminal: bool,
    pub custom_blocked: bool,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum TriggerKind {
    TripleSpace,
    InputHotkey,
    SelectionToolbar,
    Region,
    Quick,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum TriggerDecision {
    Allow,
    OwnWindow,
    Unavailable,
    Disabled,
    BrowserYield,
    Fullscreen,
    PasswordManager,
    PasswordField,
    Terminal,
    CustomBlocked,
}
fn stem(name: &str) -> String {
    let s = name
        .trim()
        .rsplit(['/', '\\'])
        .next()
        .unwrap_or_default()
        .to_ascii_lowercase();
    s.strip_suffix(".exe").unwrap_or(&s).trim().into()
}
fn listed(name: &str, list: &str) -> bool {
    list.split('|').any(|n| n.eq_ignore_ascii_case(name.trim()))
}
impl ForegroundContext {
    pub fn classify(&self, kind: TriggerKind, s: &DesktopSettings) -> TriggerDecision {
        classify_trigger(self, kind, s)
    }
    /// Only explicit UIA denials are final. Pattern-less containers need a typing witness.
    pub fn editable(&self, uia: Option<bool>, witness: bool) -> bool {
        if self.hwnd == 0 || self.password_field || self.integrated_terminal {
            return false;
        }
        let shell = listed(
            &self.window_class,
            concat!(
            "CabinetWClass|ExploreWClass|Progman|WorkerW|Shell_TrayWnd|Shell_SecondaryTrayWnd|",
            "ImagePreviewWnd|VideoPlayerWnd|CefWebViewWnd|WxPlayerWindow|AudioWnd|",
            "ScreenRecorderWnd|MsgPreviewWnd|FileListMgrWnd|FavNoteWnd|SNSWnd|WeChatLoginWndForPC"
        ),
        );
        uia.unwrap_or(!shell && witness)
    }
}
pub fn classify_trigger(
    f: &ForegroundContext,
    k: TriggerKind,
    s: &DesktopSettings,
) -> TriggerDecision {
    use TriggerDecision::*;
    use TriggerKind::*;
    if matches!(k, Region | Quick) {
        return Allow;
    }
    if f.hwnd == 0 {
        return Unavailable;
    }
    if f.own_window {
        return OwnWindow;
    }
    if match k {
        SelectionToolbar => {
            s.desktop.paused_hooks
                || !s.selection.enabled
                || s.selection.trigger_mode == SelectionTriggerMode::Off
        }
        TripleSpace => s.desktop.paused_hooks || !s.input.enabled || !s.input.triple_space_trigger,
        InputHotkey => !s.input.enabled,
        _ => false,
    } {
        return Disabled;
    }
    let p = stem(&f.process_name);
    if s.desktop.browser_auto_yield
        && listed(&p, "chrome|msedge|brave|vivaldi|arc|firefox|opera|zen")
    {
        return BrowserYield;
    }
    if f.fullscreen {
        return Fullscreen;
    }
    if p.starts_with("keepass") || listed(&p, "1password|bitwarden|enpass|dashlane|roboform") {
        return PasswordManager;
    }
    if f.password_field {
        return PasswordField;
    }
    if k != SelectionToolbar && f.custom_blocked {
        return CustomBlocked;
    }
    let guard_terminal =
        k == InputHotkey || (k == TripleSpace && s.desktop.suppress_triple_space_in_sensitive_apps);
    let terminal = f.integrated_terminal
        || listed(
            &p,
            concat!(
                "windowsterminal|wt|powershell|pwsh|cmd|conhost|wsl|wslhost|bash|",
                "mintty|wezterm|wezterm-gui|alacritty|hyper|tabby|warp"
            ),
        )
        || listed(
            &f.window_class,
            "ConsoleWindowClass|CASCADIA_HOSTING_WINDOW_CLASS|mintty|PuTTY|VirtualConsoleClass",
        );
    if guard_terminal && terminal {
        return Terminal;
    }
    Allow
}
pub fn should_abort_ide_code_buffer(process: &str, draft: &str) -> bool {
    let ide = listed(
        &stem(process),
        concat!(
            "code|code - insiders|antigravity|cursor|windsurf|zed|devenv|idea64|rider64|",
            "pycharm64|webstorm64|goland64|clion64|rustrover64|sublime_text|notepad++|nvim-qt"
        ),
    );
    if !ide || draft.trim().is_empty() {
        return false;
    }
    let cjk = |c| matches!(c, '\u{3040}'..='\u{30ff}' | '\u{3400}'..='\u{4dbf}' | '\u{4e00}'..='\u{9fff}');
    draft.matches('\n').count() >= 12
        || (draft.encode_utf16().count() > 1200 && !draft.chars().any(cjk))
}

#[derive(Default, Debug)]
pub struct SelectionDragFsm {
    focus: isize,
    down: Option<(PhysicalPoint, u64)>,
    last_click: Option<(PhysicalPoint, u64)>,
    generation: u64,
}
impl SelectionDragFsm {
    pub fn focus_changed(&mut self, hwnd: isize) {
        if self.focus != hwnd {
            self.generation += 1;
            self.focus = hwnd;
            self.down = None;
            self.last_click = None;
        }
    }
    pub fn generation(&self) -> u64 {
        self.generation
    }
    pub fn is_current(&self, hwnd: isize, generation: u64) -> bool {
        hwnd != 0 && self.focus == hwnd && self.generation == generation
    }
    pub fn mouse_down(&mut self, hwnd: isize, point: PhysicalPoint, now_ms: u64) {
        self.focus_changed(hwnd);
        self.generation += 1;
        self.down = Some((point, now_ms));
    }
    pub fn mouse_up(
        &mut self,
        hwnd: isize,
        point: PhysicalPoint,
        now_ms: u64,
        is_wechat: bool,
    ) -> bool {
        self.focus_changed(hwnd);
        let Some((p, t)) = self.down.take() else {
            return false;
        };
        if hwnd == 0 || now_ms < t {
            return false;
        }
        let dx = p.x.abs_diff(point.x);
        let dy = p.y.abs_diff(point.y);
        let multi = self.last_click.is_some_and(|(prev, time)| {
            t.saturating_sub(time) <= 500 && prev.x.abs_diff(p.x) <= 6 && prev.y.abs_diff(p.y) <= 6
        });
        if dx < 5 && dy < 5 {
            self.last_click = Some((point, now_ms));
            return false;
        }
        self.last_click = None;
        !multi && (!is_wechat || (dx >= 16 && (dx >= 32 || dy <= dx * 4)))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn editable_unknown_requires_witness_outside_shell() {
        let mut f = ForegroundContext {
            hwnd: 1,
            window_class: "Chrome_WidgetWin_1".into(),
            ..Default::default()
        };
        assert!(f.editable(None, true));
        assert!(!f.editable(None, false));
        assert!(!f.editable(Some(false), true));
        f.window_class = "Shell_TrayWnd".into();
        assert!(!f.editable(None, true));
        assert!(f.editable(Some(true), false));
        f.integrated_terminal = true;
        assert!(!f.editable(Some(true), true));
    }
    #[test]
    fn paired() {
        let mut f = TripleSpaceFsm::default();
        for t in 0..10 {
            f.space_down(1, t)
        }
        assert!(!f.space_up(1, 10));
        assert!(!f.space_up(1, 11));
        for t in [610, 1210] {
            f.space_down(1, t);
            assert_eq!(f.space_up(1, t), t == 1210)
        }
        for t in [0, 601, 602] {
            f.space_down(1, t);
            assert!(!f.space_up(1, t))
        }
        f.mouse_click();
        f.space_down(1, 603);
        assert!(!f.space_up(1, 603));
        f.non_space_key();
        f.space_down(1, 604);
        assert!(!f.space_up(2, 604));
    }
    #[test]
    fn witness() {
        let mut f = TripleSpaceFsm::default();
        f.record_typing_witness(4, 5);
        f.record_typing_witness(5, 6);
        assert!(f.has_recent_typing_witness(4, 60005));
        assert!(!f.has_recent_typing_witness(4, 60006));
        assert!(is_edit_or_ime_witness_key(0xe5, false, false, false));
        assert!(!is_edit_or_ime_witness_key(0x43, true, false, false));
        assert_eq!(
            strip_and_verify_triple_space_draft(" 文本　 \u{200b}\r\n"),
            Some("文本")
        );
        for bad in ["    ", "ab ", "ab   x", "a\t\t\t"] {
            assert!(strip_and_verify_triple_space_draft(bad).is_none())
        }
    }
    #[test]
    fn drag() {
        let mut f = SelectionDragFsm::default();
        let p = PhysicalPoint { x: 1, y: 2 };
        for (x, y, want) in [(16, 2, false), (17, 2, true), (17, 90, false)] {
            f.mouse_down(1, p, 0);
            assert_eq!(f.mouse_up(1, PhysicalPoint { x, y }, 30, true), want)
        }
        for t in [50, 100] {
            f.mouse_down(1, p, t);
            assert!(!f.mouse_up(1, p, t + 5, true));
        }
        f.mouse_down(1, p, 150);
        assert!(!f.mouse_up(1, PhysicalPoint { x: 50, y: 2 }, 165, true));
        f.mouse_down(1, p, 800);
        let g = f.generation();
        f.focus_changed(2);
        assert!(!f.is_current(1, g));
        assert!(!f.mouse_up(1, PhysicalPoint { x: 50, y: 2 }, 825, true));
    }
    #[test]
    fn guard() {
        let s: DesktopSettings = serde_json::from_str("{}").unwrap();
        for (p, d) in [
            ("chrome.exe", TriggerDecision::BrowserYield),
            ("KeePassXC.exe", TriggerDecision::PasswordManager),
            ("pwsh", TriggerDecision::Terminal),
            ("Code.exe", TriggerDecision::Allow),
        ] {
            let f = ForegroundContext {
                hwnd: 1,
                process_name: p.into(),
                ..Default::default()
            };
            assert_eq!(f.classify(TriggerKind::InputHotkey, &s), d);
        }
    }
}
