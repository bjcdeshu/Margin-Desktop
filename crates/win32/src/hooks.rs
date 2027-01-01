use margin_contract::{HotkeySettings, PhysicalPoint};
use std::{
    io,
    sync::{
        atomic::{AtomicU32, Ordering},
        mpsc::Receiver,
    },
};

static SYNTHETIC: AtomicU32 = AtomicU32::new(0);
#[must_use]
pub struct SyntheticInputScope(());
impl SyntheticInputScope {
    pub fn enter() -> Self {
        SYNTHETIC.fetch_add(1, Ordering::AcqRel);
        Self(())
    }
    pub fn active() -> bool {
        SYNTHETIC.load(Ordering::Acquire) != 0
    }
}
impl Drop for SyntheticInputScope {
    fn drop(&mut self) {
        SYNTHETIC.fetch_sub(1, Ordering::AcqRel);
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum HotkeySlot {
    RegionTranslate,
    QuickWindow,
    DirectSelection,
    InputQuickTranslate,
}
impl HotkeySlot {
    pub fn should_yield(self, enabled: bool, browser: bool) -> bool {
        enabled && browser && matches!(self, Self::DirectSelection | Self::InputQuickTranslate)
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum HookEvent {
    MouseDown {
        point: PhysicalPoint,
        button: u32,
        time: u32,
    },
    MouseUp {
        point: PhysicalPoint,
        button: u32,
        time: u32,
    },
    Scroll,
    KeyDown {
        vk: u32,
        time: u32,
        hwnd: isize,
    },
    KeyUp {
        vk: u32,
        time: u32,
        hwnd: isize,
    },
    HotkeyTriggered {
        slot: HotkeySlot,
        point: PhysicalPoint,
    },
    ForegroundChanged {
        hwnd: isize,
    },
    HotkeyUnavailable(HotkeySlot),
}
/// Win32 modifiers (without MOD_NOREPEAT) and virtual key.
pub fn parse_hotkey(text: &str) -> Option<(u32, u32)> {
    let (mut mods, mut vk) = (0, 0);
    for part in text.split('+') {
        let key = part.trim().to_ascii_uppercase();
        match key.as_str() {
            "CTRL" | "CONTROL" => mods |= 2,
            "ALT" | "OPTION" => mods |= 1,
            "SHIFT" => mods |= 4,
            "WIN" | "SUPER" | "META" => mods |= 8,
            _ if vk != 0 => return None,
            "SPACE" => vk = 32,
            "OEM3" | "~" | "\u{60}" => vk = 192,
            _ if key.len() == 1 && key.as_bytes()[0].is_ascii_alphanumeric() => {
                vk = key.as_bytes()[0] as u32
            }
            _ => {
                vk = 0x6f
                    + key
                        .strip_prefix('F')?
                        .parse::<u32>()
                        .ok()
                        .filter(|n| (1..=12).contains(n))?
            }
        }
    }
    (vk != 0 && mods != 0).then_some((mods, vk))
}
#[cfg(windows)]
mod platform {
    use super::*;
    use std::{
        cell::OnceCell,
        panic::catch_unwind,
        ptr::null_mut,
        sync::mpsc::{self, SyncSender},
        thread,
    };
    use windows_sys::Win32::{
        Foundation::*,
        System::{LibraryLoader::*, Threading::*},
        UI::{Accessibility::*, Input::KeyboardAndMouse::*, WindowsAndMessaging::*},
    };
    thread_local! {static EVENTS:OnceCell<SyncSender<HookEvent>>=const{OnceCell::new()};}
    const RELOAD: u32 = WM_APP + 1;
    const FOCUS: u32 = WM_APP + 2;
    fn emit(event: HookEvent) {
        EVENTS.with(|slot| {
            if let Some(tx) = slot.get() {
                let _ = tx.try_send(event);
            }
        })
    }
    unsafe extern "system" fn mouse(code: i32, w: WPARAM, l: LPARAM) -> LRESULT {
        if code < 0 || w as u32 == WM_MOUSEMOVE {
            return CallNextHookEx(null_mut(), code, w, l);
        }
        let _ = catch_unwind(|| {
            let m = &*(l as *const MSLLHOOKSTRUCT);
            if m.flags & LLMHF_INJECTED != 0 || SyntheticInputScope::active() {
                return;
            }
            let point = PhysicalPoint {
                x: m.pt.x,
                y: m.pt.y,
            };
            let time = m.time;
            match w as u32 {
                WM_LBUTTONDOWN | WM_RBUTTONDOWN | WM_MBUTTONDOWN | WM_XBUTTONDOWN => {
                    emit(HookEvent::MouseDown {
                        point,
                        time,
                        button: w as u32,
                    })
                }
                WM_LBUTTONUP | WM_RBUTTONUP | WM_MBUTTONUP | WM_XBUTTONUP => {
                    emit(HookEvent::MouseUp {
                        point,
                        time,
                        button: w as u32 - 1,
                    })
                }
                WM_MOUSEWHEEL | WM_MOUSEHWHEEL => emit(HookEvent::Scroll),
                _ => (),
            }
        });
        CallNextHookEx(null_mut(), code, w, l)
    }
    unsafe extern "system" fn keyboard(code: i32, w: WPARAM, l: LPARAM) -> LRESULT {
        let _ = catch_unwind(|| {
            if code < 0 || SyntheticInputScope::active() {
                return;
            }
            let k = &*(l as *const KBDLLHOOKSTRUCT);
            if k.flags & LLKHF_INJECTED != 0 {
                return;
            }
            let (vk, time, hwnd) = (k.vkCode, k.time, GetForegroundWindow() as isize);
            match w as u32 {
                WM_KEYDOWN | WM_SYSKEYDOWN => emit(HookEvent::KeyDown { vk, time, hwnd }),
                WM_KEYUP | WM_SYSKEYUP => emit(HookEvent::KeyUp { vk, time, hwnd }),
                _ => (),
            }
        });
        CallNextHookEx(null_mut(), code, w, l)
    }
    unsafe extern "system" fn focus(
        _: HWINEVENTHOOK,
        _: u32,
        h: HWND,
        _: i32,
        _: i32,
        _: u32,
        _: u32,
    ) {
        let _ = catch_unwind(|| {
            PostThreadMessageW(GetCurrentThreadId(), FOCUS, 0, 0);
            emit(HookEvent::ForegroundChanged { hwnd: h as isize });
        });
    }
    const SLOTS: [HotkeySlot; 4] = [
        HotkeySlot::RegionTranslate,
        HotkeySlot::QuickWindow,
        HotkeySlot::DirectSelection,
        HotkeySlot::InputQuickTranslate,
    ];
    type Keys = [Option<(u32, u32)>; 4];
    unsafe fn refresh(keys: &mut Keys, s: &HotkeySettings, enabled: bool) {
        let browser = enabled
            && crate::foreground::is_browser(&crate::foreground::process_name(
                GetForegroundWindow() as isize,
            ));
        let mut next = [
            &s.region_translate,
            &s.quick_window,
            &s.direct_selection,
            &s.input_quick_translate,
        ]
        .map(|v| parse_hotkey(v));
        // Release only changed slots. Release the entire delta before acquiring swapped keys.
        for (i, slot) in SLOTS.iter().enumerate() {
            if slot.should_yield(enabled, browser) {
                next[i] = None;
            }
            if keys[i] != next[i] && keys[i].take().is_some() {
                UnregisterHotKey(null_mut(), i as i32 + 1);
            }
        }
        for (i, slot) in SLOTS.iter().enumerate() {
            if keys[i].is_none() {
                if let Some((mods, vk)) = next[i] {
                    if RegisterHotKey(null_mut(), i as i32 + 1, mods | MOD_NOREPEAT, vk) != 0 {
                        keys[i] = next[i]
                    } else {
                        emit(HookEvent::HotkeyUnavailable(*slot))
                    }
                }
            }
        }
    }
    #[test]
    fn mouse_move_fast_path() {
        // Isolated callback overhead, without registering a global test hook.
        let sample: MSLLHOOKSTRUCT = unsafe { std::mem::zeroed() };
        let start = std::time::Instant::now();
        for _ in 0..20_000 {
            std::hint::black_box(unsafe {
                mouse(
                    0,
                    WM_MOUSEMOVE as usize,
                    (&sample as *const MSLLHOOKSTRUCT) as isize,
                )
            });
        }
        let avg = start.elapsed() / 20_000;
        eprintln!("Mean WM_MOUSEMOVE callback time {avg:?}");
        assert!(avg < std::time::Duration::from_micros(50));
    }
    pub struct HookService {
        id: u32,
        tx: SyncSender<(HotkeySettings, bool)>,
        join: Option<thread::JoinHandle<()>>,
    }
    impl HookService {
        pub fn start(
            mut settings: HotkeySettings,
            mut auto_yield: bool,
        ) -> io::Result<(Self, Receiver<HookEvent>)> {
            let (events, rx) = mpsc::sync_channel(512);
            let (tx, updates) = mpsc::sync_channel(16);
            let (ready, started) = mpsc::channel();
            let join =
                thread::Builder::new()
                    .name("margin-hooks".into())
                    .spawn(move || unsafe {
                        EVENTS.with(|e| {
                            let _ = e.set(events);
                        });
                        SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);
                        let mut msg: MSG = std::mem::zeroed();
                        PeekMessageW(&mut msg, null_mut(), 0, 0, PM_NOREMOVE);
                        let module = GetModuleHandleW(std::ptr::null());
                        let m = SetWindowsHookExW(WH_MOUSE_LL, Some(mouse), module, 0);
                        let k = SetWindowsHookExW(WH_KEYBOARD_LL, Some(keyboard), module, 0);
                        let f = SetWinEventHook(
                            EVENT_SYSTEM_FOREGROUND,
                            EVENT_SYSTEM_FOREGROUND,
                            null_mut(),
                            Some(focus),
                            0,
                            0,
                            WINEVENT_OUTOFCONTEXT,
                        );
                        let mut keys = [None; 4];
                        if m.is_null() || k.is_null() || f.is_null() {
                            let _ = ready.send(Err(io::Error::last_os_error()));
                        } else {
                            refresh(&mut keys, &settings, auto_yield);
                            if ready.send(Ok(GetCurrentThreadId())).is_ok() {
                                while GetMessageW(&mut msg, null_mut(), 0, 0) > 0 {
                                    match msg.message {
                                        RELOAD | FOCUS => {
                                            while let Ok(update) = updates.try_recv() {
                                                (settings, auto_yield) = update
                                            }
                                            refresh(&mut keys, &settings, auto_yield)
                                        }
                                        WM_HOTKEY => {
                                            if let Some(&slot) =
                                                SLOTS.get(msg.wParam.wrapping_sub(1))
                                            {
                                                if !SyntheticInputScope::active()
                                                    && keys[slot as usize].is_some()
                                                {
                                                    let mut p = std::mem::zeroed();
                                                    GetCursorPos(&mut p);
                                                    emit(HookEvent::HotkeyTriggered {
                                                        slot,
                                                        point: PhysicalPoint { x: p.x, y: p.y },
                                                    });
                                                }
                                            }
                                        }
                                        _ => {
                                            TranslateMessage(&msg);
                                            DispatchMessageW(&msg);
                                        }
                                    }
                                }
                            }
                        }
                        for (i, v) in keys.iter().enumerate() {
                            if v.is_some() {
                                UnregisterHotKey(null_mut(), i as i32 + 1);
                            }
                        }
                        if !k.is_null() {
                            UnhookWindowsHookEx(k);
                        }
                        if !m.is_null() {
                            UnhookWindowsHookEx(m);
                        }
                        if !f.is_null() {
                            UnhookWinEvent(f);
                        }
                    })?;
            Ok((
                Self {
                    id: started.recv().map_err(io::Error::other)??,
                    tx,
                    join: Some(join),
                },
                rx,
            ))
        }
        pub fn update_hotkeys(&self, s: HotkeySettings, enabled: bool) -> io::Result<()> {
            self.tx.try_send((s, enabled)).map_err(io::Error::other)?;
            if unsafe { PostThreadMessageW(self.id, RELOAD, 0, 0) } == 0 {
                return Err(io::Error::last_os_error());
            }
            Ok(())
        }
    }
    impl Drop for HookService {
        fn drop(&mut self) {
            unsafe {
                PostThreadMessageW(self.id, WM_QUIT, 0, 0);
            }
            if let Some(j) = self.join.take() {
                let _ = j.join();
            }
        }
    }
}
#[cfg(windows)]
pub use platform::HookService;
#[cfg(not(windows))]
pub struct HookService;
#[cfg(not(windows))]
impl HookService {
    pub fn start(_: HotkeySettings, _: bool) -> io::Result<(Self, Receiver<HookEvent>)> {
        crate::unsupported()
    }
    pub fn update_hotkeys(&self, _: HotkeySettings, _: bool) -> io::Result<()> {
        crate::unsupported()
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn parse() {
        assert_eq!(parse_hotkey("Ctrl + alt + t"), Some((3, 84)));
        assert_eq!(parse_hotkey("Win+F12"), Some((8, 123)));
        assert_eq!(parse_hotkey("Option+OEM3"), Some((1, 192)));
        for invalid in ["off", "Q", "Alt+Q+D", "Ctrl+F13", "Ctrl+"] {
            assert_eq!(parse_hotkey(invalid), None)
        }
    }
    #[test]
    fn yield_only_two_slots() {
        use HotkeySlot::*;
        for s in [
            RegionTranslate,
            QuickWindow,
            DirectSelection,
            InputQuickTranslate,
        ] {
            assert_eq!(
                s.should_yield(true, true),
                matches!(s, DirectSelection | InputQuickTranslate)
            );
            assert!(!s.should_yield(false, true));
            assert!(!s.should_yield(true, false));
        }
    }
    #[test]
    fn scoped() {
        let outer = SyntheticInputScope::enter();
        drop(SyntheticInputScope::enter());
        assert!(SyntheticInputScope::active());
        drop(outer);
        assert!(!SyntheticInputScope::active());
    }
}
