//! The hook consumer forwards only dismissal events through observe(). The STA never calls tao.
use super::{
    glass::{Geometry, Glass},
    pill::Pill,
    region::Region,
    theme::*,
    toolbar,
};
use margin_contract::{
    InputPillMode, NativeOverlayCommand as Command, NativeOverlayEvent as Event,
    PhysicalPoint as Point, PhysicalRect as Rect,
};
use margin_win32::{
    foreground::{is_system_dark_theme, monitor_from_point},
    hooks::HookEvent,
};
use std::{
    io,
    ptr::{null, null_mut},
    sync::{
        mpsc::{self, Receiver, Sender},
        Arc,
    },
    thread,
    time::Instant,
};
use windows::Win32::System::WinRT::*;
use windows_sys::Win32::{
    Foundation::*,
    Graphics::Gdi::*,
    System::{LibraryLoader::*, Threading::*},
    UI::{Controls::WM_MOUSELEAVE, HiDpi::*, Input::KeyboardAndMouse::*, WindowsAndMessaging::*},
};
const WAKE: u32 = WM_APP + 41;
const PAINT: u32 = WM_APP + 42;
const CANCEL: u32 = WM_APP + 43;
const CLASS: *const u16 = windows_sys::w!("Margin.Native.V2");
enum Work {
    Command(Command),
    Outside(Point),
    Escape,
}
struct Pump {
    id: u32,
    tx: Sender<Work>,
    thread: Option<thread::JoinHandle<()>>,
}
impl Drop for Pump {
    fn drop(&mut self) {
        unsafe {
            PostThreadMessageW(self.id, WM_QUIT, 0, 0);
        }
        if let Some(j) = self.thread.take() {
            let _ = j.join();
        }
    }
}
#[derive(Clone)]
pub struct NativeOverlay(Arc<Pump>);
impl NativeOverlay {
    pub fn start() -> io::Result<(Self, Receiver<Event>)> {
        let (tx, rx) = mpsc::channel();
        let (events, out) = mpsc::channel();
        let (ready, started) = mpsc::channel();
        let thread = thread::Builder::new()
            .name("margin-overlay-sta".into())
            .spawn(move || unsafe {
                SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
                if let Err(e) = RoInitialize(RO_INIT_SINGLETHREADED) {
                    let _ = ready.send(Err(io::Error::other(e)));
                    return;
                }
                let queue = CreateDispatcherQueueController(DispatcherQueueOptions {
                    dwSize: size_of::<DispatcherQueueOptions>() as _,
                    threadType: DQTYPE_THREAD_CURRENT,
                    apartmentType: DQTAT_COM_NONE,
                })
                .ok();
                let mut msg: MSG = std::mem::zeroed();
                PeekMessageW(&mut msg, null_mut(), 0, 0, PM_NOREMOVE);
                match State::new(events) {
                    Err(e) => {
                        let _ = ready.send(Err(e));
                    }
                    Ok(mut state) => {
                        if ready.send(Ok(GetCurrentThreadId())).is_ok() {
                            while GetMessageW(&mut msg, null_mut(), 0, 0) > 0 {
                                if msg.hwnd.is_null() && msg.message == WAKE {
                                    while let Ok(work) = rx.try_recv() {
                                        state.work(work)
                                    }
                                } else if !state.handle(&msg) {
                                    TranslateMessage(&msg);
                                    DispatchMessageW(&msg);
                                }
                            }
                        }
                    }
                }
                drop(queue);
                RoUninitialize();
            })?;
        let id = started.recv().map_err(io::Error::other)??;
        Ok((
            Self(Arc::new(Pump {
                id,
                tx,
                thread: Some(thread),
            })),
            out,
        ))
    }
    fn post(&self, w: Work) -> io::Result<()> {
        self.0.tx.send(w).map_err(|_| io::ErrorKind::BrokenPipe)?;
        if unsafe { PostThreadMessageW(self.0.id, WAKE, 0, 0) } == 0 {
            return Err(io::Error::last_os_error());
        }
        Ok(())
    }
    pub fn send(&self, c: Command) -> io::Result<()> {
        self.post(Work::Command(c))
    }
    pub fn observe(&self, event: &HookEvent) {
        let work = match event {
            HookEvent::MouseDown { point, .. } => Work::Outside(*point),
            HookEvent::Scroll | HookEvent::ForegroundChanged { .. } => {
                Work::Command(Command::HideToolbar)
            }
            HookEvent::KeyDown { vk: 27, .. } => Work::Escape,
            _ => return,
        };
        let _ = self.post(work);
    }
}
fn point(l: LPARAM) -> Point {
    Point {
        x: l as i16 as i32,
        y: (l >> 16) as i16 as i32,
    }
}
const REGION: isize = -1;
const PILL: isize = -2;
unsafe extern "system" fn wndproc(h: HWND, msg: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    std::panic::catch_unwind(|| {
        let kind = GetWindowLongPtrW(h, GWLP_USERDATA);
        match msg {
            WM_MOUSEACTIVATE if kind != REGION => MA_NOACTIVATE as _,
            WM_NCHITTEST if kind == PILL => HTTRANSPARENT as _,
            WM_NCHITTEST if kind > 0 => {
                let mut rect = std::mem::zeroed();
                GetWindowRect(h, &mut rect);
                let p = point(l);
                let scale = kind as f32 / 96.;
                let pad = (SHADOW_MARGIN * scale).round() as i32;
                if toolbar::hit_test(
                    (p.x - rect.left - pad) as f32 / scale,
                    (p.y - rect.top - pad) as f32 / scale,
                )
                .is_some()
                {
                    HTCLIENT as _
                } else {
                    HTTRANSPARENT as _
                }
            }
            WM_SETCURSOR => {
                SetCursor(LoadCursorW(
                    null_mut(),
                    if kind == REGION { IDC_CROSS } else { IDC_HAND },
                ));
                1
            }
            WM_ERASEBKGND => 1,
            WM_PAINT => {
                ValidateRect(h, null());
                if kind == REGION {
                    PostMessageW(h, PAINT, 0, 0);
                }
                0
            }
            WM_ACTIVATE if kind == REGION && w & 0xffff == 0 => {
                PostMessageW(h, CANCEL, 0, 0);
                0
            }
            WM_CLOSE => {
                PostMessageW(h, CANCEL, 0, 0);
                0
            }
            _ => DefWindowProcW(h, msg, w, l),
        }
    })
    .unwrap_or_default()
}
struct Popup(HWND);
impl Popup {
    fn new(kind: isize) -> io::Result<Self> {
        unsafe {
            let mut style = WS_EX_TOPMOST | WS_EX_TOOLWINDOW;
            if kind != REGION {
                style |= WS_EX_NOACTIVATE | WS_EX_NOREDIRECTIONBITMAP
            }
            if kind == PILL {
                style |= WS_EX_TRANSPARENT | WS_EX_LAYERED
            }
            let h = CreateWindowExW(
                style,
                CLASS,
                null(),
                WS_POPUP,
                0,
                0,
                1,
                1,
                null_mut(),
                null_mut(),
                GetModuleHandleW(null()),
                null(),
            );
            if h.is_null() {
                return Err(io::Error::last_os_error());
            }
            SetWindowLongPtrW(h, GWLP_USERDATA, kind);
            Ok(Self(h))
        }
    }
    // This is a separate common-control window. The toolbar never paints text.
    fn tooltip(owner: HWND, g: Geometry) -> Option<Self> {
        use windows_sys::Win32::UI::Controls::*;
        unsafe {
            InitCommonControlsEx(&INITCOMMONCONTROLSEX {
                dwSize: size_of::<INITCOMMONCONTROLSEX>() as _,
                dwICC: ICC_WIN95_CLASSES,
            });
            let tip = CreateWindowExW(
                WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                TOOLTIPS_CLASSW,
                null(),
                WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX,
                0,
                0,
                0,
                0,
                owner,
                null_mut(),
                GetModuleHandleW(null()),
                null(),
            );
            if tip.is_null() {
                return None;
            }
            for delay in [TTDT_INITIAL, TTDT_RESHOW] {
                SendMessageW(tip, TTM_SETDELAYTIME, delay as _, 450);
            }
            let hints = [
                windows_sys::w!("翻译"),
                windows_sys::w!("解释"),
                windows_sys::w!("总结"),
                windows_sys::w!("设置"),
            ];
            for (i, x) in toolbar::CENTERS.into_iter().enumerate() {
                let mut info: TTTOOLINFOW = std::mem::zeroed();
                info.cbSize = size_of::<TTTOOLINFOW>() as _;
                info.hwnd = owner;
                info.uId = i + 1;
                info.lpszText = hints[i].cast_mut();
                info.rect = RECT {
                    left: g.pad() + g.px(x - 14.),
                    top: g.pad(),
                    right: g.pad() + g.px(x + 14.),
                    bottom: g.pad() + g.px(g.h),
                };
                SendMessageW(tip, TTM_ADDTOOLW, 0, (&info as *const TTTOOLINFOW) as _);
            }
            Some(Self(tip))
        }
    }
    fn hide(&self) {
        unsafe {
            KillTimer(self.0, 1);
            ShowWindow(self.0, SW_HIDE);
        }
    }
}
impl Drop for Popup {
    fn drop(&mut self) {
        unsafe {
            DestroyWindow(self.0);
        }
    }
}
struct Panel {
    glass: Glass,
    g: Geometry,
    rect: Rect,
    started: Instant,
    timeout: Option<u64>,
    pill: Option<Pill>,
    tooltip: Option<Popup>,
    hover: Option<usize>,
    pressed: Option<usize>,
    animate: bool,
}
impl Panel {
    fn hit(&self, p: Point) -> Option<usize> {
        let pad = self.g.pad();
        toolbar::hit_test(
            (p.x - pad) as f32 / self.g.scale,
            (p.y - pad) as f32 / self.g.scale,
        )
    }
    fn draw(&mut self) -> bool {
        let elapsed = self.started.elapsed().as_secs_f32();
        let mut alpha = if self.animate {
            1. - (1. - elapsed / 0.14).max(0.).powi(3)
        } else {
            1.
        };
        if let Some(end) = self.timeout {
            let remaining = end as f32 / 1000. - elapsed;
            if remaining <= 0. {
                return false;
            }
            if self.animate {
                alpha = alpha.min(remaining / 0.18)
            }
        }
        self.glass
            .draw(alpha, |c| match &self.pill {
                Some(p) => p.draw(c, if self.animate { elapsed } else { 0. }),
                None => toolbar::draw(c, self.hover, self.pressed),
            })
            .is_ok()
    }
}
struct State {
    events: Sender<Event>,
    dark: bool,
    animate: bool,
    toolbar: Option<Panel>,
    pill: Option<Panel>,
    capture: Option<Region>,
    bar: Popup,
    status: Popup,
    region: Popup,
}
impl State {
    fn new(events: Sender<Event>) -> io::Result<Self> {
        unsafe {
            let class = WNDCLASSW {
                lpfnWndProc: Some(wndproc),
                hInstance: GetModuleHandleW(null()),
                lpszClassName: CLASS,
                ..std::mem::zeroed()
            };
            if RegisterClassW(&class) == 0 && GetLastError() != ERROR_CLASS_ALREADY_EXISTS {
                return Err(io::Error::last_os_error());
            }
            let mut animate = 1i32;
            SystemParametersInfoW(
                SPI_GETCLIENTAREAANIMATION,
                0,
                (&mut animate as *mut i32).cast(),
                0,
            );
            Ok(Self {
                events,
                dark: is_system_dark_theme(),
                animate: animate != 0,
                toolbar: None,
                pill: None,
                capture: None,
                bar: Popup::new(96)?,
                status: Popup::new(PILL)?,
                region: Popup::new(REGION)?,
            })
        }
    }
    fn hide_bar(&mut self) {
        if self.toolbar.take().is_some() {
            unsafe {
                if GetCapture() == self.bar.0 {
                    ReleaseCapture();
                }
            }
            self.bar.hide();
        }
    }
    fn hide_pill(&mut self) {
        self.pill = None;
        self.status.hide();
    }
    fn show_panel(&mut self, anchor: Point, s: Rect, pill: Option<Pill>, timeout: Option<u64>) {
        let m = monitor_from_point(anchor);
        let area = m.work;
        let status = pill.is_some();
        let (hwnd, w, h, r) = if let Some(ref p) = pill {
            self.hide_pill();
            (self.status.0, p.width, PILL_H, PILL_R)
        } else {
            self.hide_bar();
            (self.bar.0, TOOLBAR_W, TOOLBAR_H, TOOLBAR_R)
        };
        let g = Geometry {
            w,
            h,
            r,
            scale: m.scale(),
        };
        let gap = g.px(if status { 8. } else { 7. });
        let top = s.top - gap - g.px(h);
        let y = if top < area.top + if status { 0 } else { g.px(44.) } {
            s.bottom() + gap
        } else {
            top
        };
        let x = s.left - g.px(if status { 4. } else { 8. });
        let left = x.clamp(area.left, (area.right() - g.px(w)).max(area.left));
        let top = y.clamp(area.top, (area.bottom() - g.px(h)).max(area.top));
        let rect = Rect {
            left,
            top,
            width: g.px(w),
            height: g.px(h),
        };
        let (width, height) = g.size();
        unsafe {
            if !status {
                SetWindowLongPtrW(hwnd, GWLP_USERDATA, m.dpi.max(96) as isize);
            }
            SetWindowPos(
                hwnd,
                HWND_TOPMOST,
                left - g.pad(),
                top - g.pad(),
                width,
                height,
                SWP_NOACTIVATE,
            );
            let mut panel = Panel {
                glass: Glass::new(hwnd, g, self.dark),
                g,
                rect,
                started: Instant::now(),
                timeout,
                pill,
                tooltip: if status {
                    None
                } else {
                    Popup::tooltip(hwnd, g)
                },
                hover: None,
                pressed: None,
                animate: self.animate,
            };
            if !panel.draw() {
                return;
            }
            ShowWindow(hwnd, SW_SHOWNOACTIVATE);
            if self.animate || timeout.is_some() {
                SetTimer(hwnd, 1, if status { 33 } else { 16 }, None);
            }
            if status {
                self.pill = Some(panel)
            } else {
                self.toolbar = Some(panel)
            }
        }
    }
    fn work(&mut self, w: Work) {
        match w {
            Work::Outside(p) => {
                if let Some(b) = &self.toolbar {
                    let r = b.rect;
                    if p.x < r.left || p.x >= r.right() || p.y < r.top || p.y >= r.bottom() {
                        self.hide_bar()
                    }
                }
            }
            Work::Escape => {
                self.hide_bar();
                self.finish(false)
            }
            Work::Command(cmd) => match cmd {
                Command::SetTheme { dark } => {
                    self.dark = dark;
                    for (panel, hwnd) in [
                        (&mut self.toolbar, self.bar.0),
                        (&mut self.pill, self.status.0),
                    ] {
                        if let Some(p) = panel {
                            p.glass.retheme(dark, hwnd);
                            p.draw();
                        }
                    }
                }
                Command::ShowToolbar {
                    anchor,
                    selection_rect,
                } => {
                    let rect = if selection_rect.width <= 0 || selection_rect.height <= 0 {
                        Rect {
                            left: anchor.x,
                            top: anchor.y,
                            ..Default::default()
                        }
                    } else {
                        selection_rect
                    };
                    self.show_panel(anchor, rect, None, None);
                }
                Command::ShowInputPill {
                    anchor,
                    mode,
                    text,
                    key_hint,
                    auto_dismiss_ms,
                } => {
                    if let Ok(p) = Pill::new(mode, &text, key_hint.as_deref()) {
                        let timeout = auto_dismiss_ms.or(match mode {
                            InputPillMode::Done => Some(2400),
                            InputPillMode::Error => Some(3200),
                            _ => None,
                        });
                        self.show_panel(
                            anchor,
                            Rect {
                                left: anchor.x,
                                top: anchor.y,
                                ..Default::default()
                            },
                            Some(p),
                            timeout,
                        );
                    }
                }
                Command::HideToolbar => self.hide_bar(),
                Command::HideInputPill => self.hide_pill(),
                Command::StartRegionCapture => {
                    if self.capture.is_some() {
                        return;
                    }
                    self.hide_bar();
                    self.hide_pill();
                    unsafe {
                        windows_sys::Win32::Graphics::Dwm::DwmFlush();
                    }
                    if let Some(region) = Region::freeze() {
                        let r = region.bounds();
                        let h = self.region.0;
                        self.capture = Some(region);
                        unsafe {
                            SetWindowPos(
                                h,
                                HWND_TOPMOST,
                                r.left,
                                r.top,
                                r.width,
                                r.height,
                                SWP_SHOWWINDOW,
                            );
                            SetForegroundWindow(h);
                            SetFocus(h);
                        }
                        self.paint(true);
                    } else {
                        let _ = self.events.send(Event::RegionCancelled);
                    }
                }
                Command::CancelRegionCapture => self.finish(false),
            },
        }
    }
    fn paint(&mut self, full: bool) {
        if let Some(region) = &mut self.capture {
            region.paint(self.region.0, full)
        }
    }
    fn finish(&mut self, commit: bool) {
        if let Some(r) = self.capture.take() {
            unsafe {
                ReleaseCapture();
            }
            self.region.hide();
            let result = if commit {
                r.finish()
            } else {
                drop(r);
                None
            };
            let _ = self.events.send(result.unwrap_or(Event::RegionCancelled));
        }
    }
    fn handle(&mut self, msg: &MSG) -> bool {
        let h = msg.hwnd;
        let p = point(msg.lParam);
        if h == self.region.0 && self.capture.is_some() {
            match msg.message {
                WM_KEYDOWN | WM_SYSKEYDOWN if msg.wParam == VK_ESCAPE as usize => {
                    self.finish(false)
                }
                CANCEL | WM_RBUTTONDOWN => self.finish(false),
                PAINT => self.paint(true),
                WM_MOUSEMOVE => {
                    let mut latest = p;
                    unsafe {
                        let mut next = std::mem::zeroed();
                        // Check the unfiltered head first: a filtered peek alone could
                        // jump over a pending release, cancellation or key press.
                        while PeekMessageW(&mut next, null_mut(), 0, 0, PM_NOREMOVE) != 0
                            && next.hwnd == h
                            && next.message == WM_MOUSEMOVE
                            && PeekMessageW(&mut next, h, WM_MOUSEMOVE, WM_MOUSEMOVE, PM_REMOVE)
                                != 0
                        {
                            // WM_QUIT bypasses message filters even during a drag.
                            if next.message == WM_QUIT {
                                PostQuitMessage(next.wParam as i32);
                                break;
                            }
                            latest = point(next.lParam);
                        }
                    }
                    if let Some(r) = &mut self.capture {
                        r.update(latest, false);
                    }
                    self.paint(false);
                }
                WM_LBUTTONDOWN | WM_LBUTTONUP => {
                    let down = msg.message == WM_LBUTTONDOWN;
                    if down {
                        unsafe {
                            SetCapture(h);
                        }
                    }
                    if let Some(r) = &mut self.capture {
                        r.update(p, down);
                    }
                    if msg.message == WM_LBUTTONUP {
                        self.finish(true)
                    } else {
                        self.paint(false)
                    }
                }
                _ => return false,
            }
            return true;
        }
        if h == self.status.0 && msg.message == WM_TIMER {
            if self.pill.as_mut().is_some_and(|p| !p.draw()) {
                self.hide_pill()
            }
            return true;
        }
        if h == self.bar.0 {
            let Some(b) = &mut self.toolbar else {
                return false;
            };
            if let Some(tip) = &b.tooltip {
                use windows_sys::Win32::UI::Controls::{TTM_POP, TTM_RELAYEVENT};
                unsafe {
                    match msg.message {
                        WM_MOUSEMOVE => {
                            SendMessageW(tip.0, TTM_RELAYEVENT, 0, (msg as *const MSG) as _);
                        }
                        WM_MOUSELEAVE | WM_LBUTTONDOWN => {
                            SendMessageW(tip.0, TTM_POP, 0, 0);
                        }
                        _ => (),
                    }
                }
            }
            match msg.message {
                WM_TIMER => {
                    b.draw();
                    if b.started.elapsed().as_millis() >= 140 {
                        unsafe {
                            KillTimer(h, 1);
                        }
                    }
                }
                WM_MOUSEWHEEL | WM_MOUSEHWHEEL | CANCEL => self.hide_bar(),
                WM_MOUSEMOVE => {
                    let hover = b.hit(p);
                    if b.hover != hover {
                        b.hover = hover;
                        b.draw();
                    }
                    unsafe {
                        TrackMouseEvent(&mut TRACKMOUSEEVENT {
                            cbSize: size_of::<TRACKMOUSEEVENT>() as _,
                            dwFlags: TME_LEAVE,
                            hwndTrack: h,
                            dwHoverTime: 0,
                        });
                    }
                }
                WM_MOUSELEAVE => {
                    b.hover = None;
                    b.draw();
                }
                WM_LBUTTONDOWN => {
                    b.hover = b.hit(p);
                    b.pressed = b.hover;
                    unsafe {
                        SetCapture(h);
                    }
                    b.draw();
                }
                WM_LBUTTONUP => {
                    unsafe {
                        ReleaseCapture();
                    }
                    let action = b
                        .pressed
                        .take()
                        .filter(|i| Some(*i) == b.hit(p))
                        .and_then(toolbar::action);
                    self.hide_bar();
                    if let Some(e) = action {
                        let _ = self.events.send(e);
                    }
                }
                _ => return false,
            }
            return true;
        }
        false
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn render_hidden_micro_surfaces() {
        unsafe {
            RoInitialize(RO_INIT_SINGLETHREADED).unwrap();
        }
        {
            let _queue = unsafe {
                CreateDispatcherQueueController(DispatcherQueueOptions {
                    dwSize: size_of::<DispatcherQueueOptions>() as _,
                    threadType: DQTYPE_THREAD_CURRENT,
                    apartmentType: DQTAT_COM_NONE,
                })
            }
            .ok();
            let state = State::new(mpsc::channel().0).unwrap();
            let g = Geometry {
                w: TOOLBAR_W,
                h: TOOLBAR_H,
                r: TOOLBAR_R,
                scale: 1.5,
            };
            let _tip = Popup::tooltip(state.bar.0, g).unwrap();
            let mut glass = Glass::new(state.bar.0, g, true);
            glass.draw(1., |c| toolbar::draw(c, Some(2), None)).unwrap();
            eprintln!("Composition active: {}", glass.composed());
            glass.force_opaque();
            glass.draw(1., |c| toolbar::draw(c, None, None)).unwrap();
            let p = Pill::new(InputPillMode::Done, "", None).unwrap();
            let mut pill = Glass::new(
                state.status.0,
                Geometry {
                    w: p.width,
                    h: PILL_H,
                    r: PILL_R,
                    scale: 1.5,
                },
                false,
            );
            pill.draw(1., |c| p.draw(c, 0.)).unwrap();
            pill.force_opaque();
            pill.draw(1., |c| p.draw(c, 0.)).unwrap();
        }
        unsafe {
            RoUninitialize();
        }
    }
    #[test]
    fn standalone_sta_lifecycle() {
        let (overlay, _) = NativeOverlay::start().unwrap();
        overlay.send(Command::SetTheme { dark: true }).unwrap();
        overlay.send(Command::HideToolbar).unwrap();
        drop(overlay)
    }
}
