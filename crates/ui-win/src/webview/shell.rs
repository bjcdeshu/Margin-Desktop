use super::{
    window_state::{
        resolve_window_bounds, selected_work_area, WindowBounds, WindowSize, WindowState,
    },
    *,
};
use margin_contract::{PhysicalPoint, WebToHostMessage as FromWeb};
use margin_protocols::interaction::{compute_result_card_anchor, SurfaceLifecycleFsm};
use margin_win32::foreground::{is_system_dark_theme, monitor_from_point, monitor_from_rect};
use std::{
    borrow::Cow,
    collections::HashMap,
    time::{Duration, Instant},
};
use tao::{
    dpi::{LogicalSize, PhysicalPosition, PhysicalSize},
    event::{Event, WindowEvent},
    event_loop::{ControlFlow, EventLoop, EventLoopBuilder, EventLoopProxy, EventLoopWindowTarget},
    platform::{
        run_return::EventLoopExtRunReturn,
        windows::{WindowBuilderExtWindows, WindowExtWindows},
    },
    window::{Window, WindowBuilder},
};
use windows_sys::Win32::{
    Foundation::HWND,
    Graphics::Dwm::*,
    UI::{Input::KeyboardAndMouse::ReleaseCapture, WindowsAndMessaging::*},
};
use wry::{
    http::{Request, Response},
    WebContext, WebView, WebViewBuilder, WebViewBuilderExtWindows,
};
type Target = EventLoopWindowTarget<Signal>;
#[derive(Debug)]
pub(super) enum Signal {
    Command(UiCommand),
    Tray(TrayAction),
    Incoming(SurfaceId, u64, Box<FromWeb>),
}
#[derive(Clone)]
pub struct UiProxy(EventLoopProxy<Signal>);
impl UiProxy {
    pub fn send(&self, c: UiCommand) -> io::Result<()> {
        self.0
            .send_event(Signal::Command(c))
            .map_err(|_| io::ErrorKind::BrokenPipe.into())
    }
}
struct Sta;
impl Drop for Sta {
    fn drop(&mut self) {
        unsafe { windows::Win32::System::Com::CoUninitialize() }
    }
}
pub struct Shell {
    events: EventLoop<Signal>,
    dir: PathBuf,
    winshun: bool,
    _sta: Sta,
}

fn asset_response(req: Request<Vec<u8>>) -> Response<Cow<'static, [u8]>> {
    let uri = req.uri();
    let ok = req.method() == "GET"
        && uri.scheme_str() == Some("margin")
        && uri.authority().is_some_and(|a| a.as_str() == "app");
    let found = if ok { asset(uri.path()) } else { None };
    let (mime, body) = found.unwrap_or(("text/plain", b"Not Found"));
    Response::builder()
        .status(if found.is_some() { 200 } else { 404 })
        .header("Content-Type", mime)
        .header("Content-Security-Policy", CSP)
        .header("X-Content-Type-Options", "nosniff")
        // Vite emits only content-hashed files under /assets/. Never cache
        // bootstrap HTML or errors (including misses for old chunk names).
        .header(
            "Cache-Control",
            if found.is_some() && uri.path().starts_with("/assets/") {
                "public, max-age=31536000, immutable"
            } else {
                "no-store"
            },
        )
        .header("Referrer-Policy", "no-referrer")
        .body(Cow::Borrowed(body))
        .unwrap()
}
// DWM uses COLORREF (BGR); WebView2 takes opaque RGBA.
fn chrome_colors(dark: bool) -> (i32, (u8, u8, u8, u8)) {
    if dark {
        (0x00322B26, (19, 22, 30, 255))
    } else {
        (0x00DDD5CD, (242, 244, 248, 255))
    }
}
fn initial_dark(pending: &[HostToWebMessage]) -> bool {
    pending
        .iter()
        .rev()
        .find_map(|msg| match msg {
            HostToWebMessage::ThemeChanged { dark, .. } => Some(*dark),
            _ => None,
        })
        .unwrap_or_else(is_system_dark_theme)
}
fn theme(hwnd: HWND, dark: bool) {
    unsafe {
        for (attr, value) in [
            (DWMWA_USE_IMMERSIVE_DARK_MODE, dark as i32),
            (DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_ROUND),
            (DWMWA_SYSTEMBACKDROP_TYPE, DWMSBT_NONE),
            (DWMWA_BORDER_COLOR, chrome_colors(dark).0),
        ] {
            DwmSetWindowAttribute(hwnd, attr as _, (&value as *const i32).cast(), 4);
        }
    }
}
fn pick_import(hwnd: HWND) -> io::Result<Option<String>> {
    use windows::{
        core::w,
        Win32::{
            Foundation::{ERROR_CANCELLED, HWND as WindowHandle},
            System::Com::*,
            UI::Shell::*,
        },
    };
    unsafe {
        let dialog: IFileOpenDialog = CoCreateInstance(&FileOpenDialog, None, CLSCTX_INPROC_SERVER)
            .map_err(io::Error::other)?;
        dialog
            .SetOptions(
                FOS_FILEMUSTEXIST | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR | FOS_DONTADDTORECENT,
            )
            .map_err(io::Error::other)?;
        dialog
            .SetFileTypes(&[Common::COMDLG_FILTERSPEC {
                pszName: w!("JSON"),
                pszSpec: w!("*.json"),
            }])
            .map_err(io::Error::other)?;
        if let Err(e) = dialog.Show(WindowHandle(hwnd)) {
            if e.code() == ERROR_CANCELLED.to_hresult() {
                return Ok(None);
            }
            return Err(io::Error::other(e));
        }
        let name = dialog
            .GetResult()
            .and_then(|v| v.GetDisplayName(SIGDN_FILESYSPATH))
            .map_err(io::Error::other)?;
        let path = name.to_string();
        CoTaskMemFree(Some(name.0.cast()));
        let path = path.map_err(io::Error::other)?;
        use std::io::Read;
        let mut text = String::new();
        let limit = 16 * 1024 * 1024;
        std::fs::File::open(path)?
            .take(limit + 1)
            .read_to_string(&mut text)?;
        if text.len() > limit as usize {
            return Err(io::ErrorKind::FileTooLarge.into());
        }
        Ok(Some(text.trim_start_matches('\u{feff}').to_string()))
    }
}
struct Layout {
    name: &'static str,
    default: (u32, u32),
    min: (u32, u32),
    bias: i32,
}
impl Layout {
    fn for_surface(id: SurfaceId) -> Self {
        let (name, default, min, bias) = match id {
            SurfaceId::ResultCard => ("result-card", (500, 360), (380, 220), 0),
            SurfaceId::QuickTranslate => ("quick-translate", (880, 460), (680, 380), 42),
            SurfaceId::Studio => ("studio", (960, 640), (860, 560), 48),
        };
        Self {
            name,
            default,
            min,
            bias,
        }
    }

    fn card_sizes(
        &self,
        work: PhysicalRect,
        scale: f32,
        saved: Option<WindowSize>,
    ) -> (WindowSize, WindowSize) {
        let px = |n: u32| (n as f32 * scale).round() as u32;
        let max_width = (work.width - px(16) as i32).max(1) as u32;
        let max_height = (i64::from(work.height) * 85 / 100).max(1) as u32;
        let min = WindowSize {
            width: px(self.min.0).min(max_width),
            height: px(self.min.1).min(max_height),
        };
        let size = saved.unwrap_or_else(|| WindowSize {
            width: px(self.default.0),
            height: px(self.default.1),
        });
        (
            min,
            WindowSize {
                width: size.width.clamp(min.width, max_width),
                height: size.height.clamp(min.height, max_height),
            },
        )
    }

    fn place(&self, window: &Window, saved: Option<WindowBounds>) {
        let mut cursor = unsafe { std::mem::zeroed() };
        unsafe { GetCursorPos(&mut cursor) };
        let active = monitor_from_point(PhysicalPoint {
            x: cursor.x,
            y: cursor.y,
        });
        // Tao's Windows backend uses EnumDisplayMonitors. Resolve work areas (not
        // full display sizes) with the same taskbar inset as the cursor monitor.
        let monitors: Vec<_> = window
            .available_monitors()
            .map(|m| {
                let p = m.position();
                monitor_from_point(PhysicalPoint { x: p.x, y: p.y })
            })
            .collect();
        let areas: Vec<_> = monitors.iter().map(|m| m.work).collect();
        let work = selected_work_area(saved, active.work, &areas);
        if work.width <= 0 || work.height <= 0 {
            return;
        }
        let scale = monitors
            .iter()
            .find(|m| m.work == work)
            .copied()
            .unwrap_or(active)
            .scale();
        let b = resolve_window_bounds(
            saved,
            self.default,
            self.min,
            active.work,
            scale,
            &areas,
            self.bias,
        );
        // Move first: WM_DPICHANGED may resize a window crossing between monitors.
        let pos = PhysicalPosition::new(b.x, b.y);
        window.set_outer_position(pos);
        window.set_min_inner_size(Some(LogicalSize::new(
            f64::from(self.min.0).min(f64::from(work.width) / f64::from(scale)),
            f64::from(self.min.1).min(f64::from(work.height) / f64::from(scale)),
        )));
        let size = PhysicalSize::new(b.width, b.height);
        window.set_inner_size(size);
        // Tao 0.30 can add non-client padding to a shadowed borderless window.
        // Keep the shadow, but don't let that padding accumulate on every reopen.
        if window.outer_size() != size || window.outer_position().ok() != Some(pos) {
            unsafe {
                SetWindowPos(
                    window.hwnd() as HWND,
                    std::ptr::null_mut(),
                    b.x,
                    b.y,
                    b.width as i32,
                    b.height as i32,
                    SWP_NOACTIVATE | SWP_NOZORDER,
                );
            }
        }
    }
}

struct View {
    web: WebView,
    _context: WebContext,
    window: Window,
    generation: u64,
    ready: bool,
    pending: Vec<HostToWebMessage>,
    deadline: Option<Instant>,
    pinned: bool,
}
impl View {
    fn create(
        target: &Target,
        proxy: EventLoopProxy<Signal>,
        dir: PathBuf,
        id: SurfaceId,
        generation: u64,
        dark: bool,
        saved: Option<WindowBounds>,
    ) -> Result<Self, Box<dyn std::error::Error>> {
        let layout = Layout::for_surface(id);
        let name = layout.name;
        let card = id == SurfaceId::ResultCard;
        let window = WindowBuilder::new()
            .with_title("Margin Desktop")
            .with_visible(false)
            .with_focused(false)
            .with_decorations(false)
            .with_skip_taskbar(card)
            .with_resizable(true)
            .with_inner_size(LogicalSize::new(layout.default.0, layout.default.1))
            .with_min_inner_size(LogicalSize::new(layout.min.0, layout.min.1))
            .build(target)?;
        let hwnd = window.hwnd() as HWND;
        if card {
            unsafe {
                SetWindowLongW(
                    hwnd,
                    GWL_EXSTYLE,
                    GetWindowLongW(hwnd, GWL_EXSTYLE)
                        | (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) as i32,
                );
            }
        } else {
            layout.place(&window, saved);
        }
        theme(hwnd, dark);
        let url = format!("margin://app/index.html?surface={name}&generation={generation}");
        let origin = url.replacen("margin://", "https://margin.", 1);
        let source = origin.clone();
        let mut context = WebContext::new(Some(dir));
        let web = WebViewBuilder::with_web_context(&mut context)
            .with_visible(false)
            .with_focused(false)
            .with_background_color(chrome_colors(dark).1)
            .with_custom_protocol("margin".into(), |_, req| asset_response(req))
            .with_https_scheme(true)
            .with_devtools(cfg!(debug_assertions))
            .with_new_window_req_handler(|_| false)
            .with_download_started_handler(|_, _| false)
            .with_navigation_handler(move |s| s == origin)
            .with_ipc_handler(move |req| {
                if req.uri().to_string() != source || req.body().len() > 32 * 1024 * 1024 {
                    return;
                }
                if let Ok(m) = serde_json::from_str(req.body()) {
                    let _ = proxy.send_event(Signal::Incoming(id, generation, Box::new(m)));
                }
            })
            .with_url(&url)
            .build(&window)?;
        Ok(Self {
            web,
            _context: context,
            window,
            generation,
            ready: false,
            pending: vec![],
            deadline: None,
            pinned: false,
        })
    }
    fn hwnd(&self) -> HWND {
        self.window.hwnd() as HWND
    }
    fn remember(&self, id: SurfaceId, state: &mut WindowState) {
        if self.deadline.is_some() || !self.window.is_visible() || self.window.is_minimized() {
            return;
        }
        // Query both together: queued startup/DPI events can carry stale coordinates.
        let size = self.window.outer_size();
        if id == SurfaceId::ResultCard {
            state.record_card_size(WindowSize {
                width: size.width,
                height: size.height,
            });
        } else if let Ok(pos) = self.window.outer_position() {
            state.record(
                id,
                WindowBounds {
                    x: pos.x,
                    y: pos.y,
                    width: size.width,
                    height: size.height,
                },
            );
        }
    }
    fn show(&mut self, id: SurfaceId, anchor: Option<PhysicalRect>, state: &WindowState) {
        let was_hidden = self.deadline.take().is_some();
        let hwnd = self.hwnd();
        if id == SurfaceId::ResultCard {
            let r = anchor.unwrap_or_else(|| unsafe {
                let mut p = std::mem::zeroed();
                GetCursorPos(&mut p);
                PhysicalRect {
                    left: p.x,
                    top: p.y,
                    width: 1,
                    height: 1,
                }
            });
            let m = monitor_from_rect(r);
            let (min, size) =
                Layout::for_surface(id).card_sizes(m.work, m.scale(), state.get_card_size());
            let (w, h) = (size.width as i32, size.height as i32);
            let gap = (8. * m.scale()).round() as i32;
            let PhysicalPoint { x, y } = compute_result_card_anchor(m.work, r, w, h, gap, 0);
            self.window.set_outer_position(PhysicalPosition::new(x, y));
            self.window
                .set_min_inner_size(Some(PhysicalSize::new(min.width, min.height)));
            self.window
                .set_inner_size(PhysicalSize::new(size.width, size.height));
            unsafe {
                SetWindowPos(
                    hwnd,
                    HWND_TOPMOST,
                    x,
                    y,
                    w,
                    h,
                    SWP_NOACTIVATE | SWP_SHOWWINDOW,
                );
                if !self.pinned {
                    SetWindowPos(
                        hwnd,
                        HWND_NOTOPMOST,
                        0,
                        0,
                        0,
                        0,
                        SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE,
                    );
                }
            }
            let _ = self.web.set_visible(true);
        } else {
            if was_hidden {
                Layout::for_surface(id).place(&self.window, state.get(id));
            }
            self.window.set_minimized(false);
            self.window.set_visible(true);
            let _ = self.web.set_visible(true);
            unsafe {
                SetForegroundWindow(hwnd);
            }
            let _ = self.web.focus();
        }
    }
    fn push(&mut self, msg: HostToWebMessage) -> io::Result<()> {
        if let HostToWebMessage::ThemeChanged { dark, .. } = &msg {
            theme(self.hwnd(), *dark);
            let _ = self.web.set_background_color(chrome_colors(*dark).1);
        }
        if !self.ready {
            // Deltas contain the entire translation so a cold controller needs only the last consecutive delta.
            if let (
                Some(HostToWebMessage::ResultRunDelta { run_id: a, .. }),
                HostToWebMessage::ResultRunDelta { run_id: b, .. },
            ) = (self.pending.last(), &msg)
            {
                if a == b {
                    self.pending.pop();
                }
            }
            self.pending.push(msg);
            return Ok(());
        }
        let json = serde_json::to_string(&msg)?;
        self.web
            .evaluate_script(&format!(
                "window.__marginReceive(JSON.parse({}));",
                serde_json::to_string(&json)?
            ))
            .map_err(|e| io::Error::other(e.to_string()))
    }
    fn ready(&mut self) -> io::Result<()> {
        self.ready = true;
        for m in std::mem::take(&mut self.pending) {
            self.push(m)?
        }
        Ok(())
    }
}
struct State {
    views: HashMap<SurfaceId, View>,
    lifecycle: SurfaceLifecycleFsm,
    windows: WindowState,
    start: Instant,
}
impl State {
    fn now(&self) -> u64 {
        self.start.elapsed().as_millis() as u64
    }
    fn hide(&mut self, id: SurfaceId, cb: &mut impl FnMut(UiEvent)) {
        let now = self.now();
        if let Some(v) = self.views.get_mut(&id) {
            if v.deadline.is_some() {
                return;
            }
            v.remember(id, &mut self.windows);
            self.windows.flush();
            self.lifecycle.hide(id, now);
            v.deadline =
                Some(Instant::now() + Duration::from_millis(self.lifecycle.idle_delay_ms(id)));
            let _ = v.web.set_visible(false);
            unsafe {
                ShowWindow(v.hwnd(), SW_HIDE);
            }
            if id != SurfaceId::ResultCard {
                v.window.set_visible(false)
            }
            cb(UiEvent::Closed(id));
        }
    }
    fn incoming(&mut self, id: SurfaceId, g: u64, msg: FromWeb, cb: &mut impl FnMut(UiEvent)) {
        let Some(v) = self.views.get_mut(&id).filter(|v| v.generation == g) else {
            return;
        };
        match msg {
            FromWeb::UiReady {
                surface,
                generation,
            } => {
                if surface != id || generation != g {
                    return;
                }
                if let Err(e) = v.ready() {
                    cb(UiEvent::Error(id, e.to_string()))
                }
            }
            FromWeb::CloseSurface { surface } => {
                if surface == id {
                    self.hide(id, cb)
                }
                return;
            }
            FromWeb::MinimizeSurface { surface } => {
                if surface == id {
                    v.window.set_minimized(true)
                }
                return;
            }
            FromWeb::TogglePin { surface, pinned } => {
                if surface != id {
                    return;
                }
                v.pinned = pinned;
                if id == SurfaceId::ResultCard {
                    unsafe {
                        SetWindowPos(
                            v.hwnd(),
                            if pinned { HWND_TOPMOST } else { HWND_NOTOPMOST },
                            0,
                            0,
                            0,
                            0,
                            SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE,
                        );
                    }
                } else {
                    v.window.set_always_on_top(pinned);
                }
            }
            FromWeb::StartDragSurface { surface } | FromWeb::StartResizeSurface { surface } => {
                if surface == id {
                    let hit = if matches!(msg, FromWeb::StartResizeSurface { .. }) {
                        HTBOTTOMRIGHT
                    } else {
                        HTCAPTION
                    };
                    unsafe {
                        ReleaseCapture();
                        let mut cursor = std::mem::zeroed();
                        GetCursorPos(&mut cursor);
                        let position = (cursor.x as u16 as u32) | ((cursor.y as u16 as u32) << 16);
                        SendMessageW(v.hwnd(), WM_NCLBUTTONDOWN, hit as _, position as isize);
                    }
                }
                return;
            }
            FromWeb::PickImportFile => {
                if id == SurfaceId::Studio {
                    match pick_import(v.hwnd()) {
                        Ok(Some(raw_json)) => cb(UiEvent::Message(
                            id,
                            Box::new(FromWeb::PreviewImportJson { raw_json }),
                        )),
                        Err(e) => cb(UiEvent::Error(id, e.to_string())),
                        _ => (),
                    }
                }
                return;
            }
            _ => (),
        }
        cb(UiEvent::Message(id, Box::new(msg)))
    }
    fn reap(&mut self) {
        if self.windows.flush_at.is_some_and(|at| at <= Instant::now()) {
            self.windows.flush();
        }
        for (id, generation) in self.lifecycle.due(self.now()) {
            if self.lifecycle.dispose_if_generation(id, generation) {
                self.windows.flush();
                self.views.remove(&id);
                self.lifecycle.disposed(id, generation);
            }
        }
    }
}
impl Shell {
    pub fn new(winshun: bool, data_dir: PathBuf) -> io::Result<Self> {
        use windows::Win32::System::Com::*;
        unsafe {
            CoInitializeEx(None, COINIT_APARTMENTTHREADED)
                .ok()
                .map_err(io::Error::other)?;
        }
        let sta = Sta;
        let dir = if data_dir.as_os_str().is_empty() {
            webview_dir()?
        } else {
            data_dir.join("WebView2")
        };
        Ok(Self {
            events: EventLoopBuilder::with_user_event().build(),
            winshun,
            dir,
            _sta: sta,
        })
    }
    pub fn proxy(&self) -> UiProxy {
        UiProxy(self.events.create_proxy())
    }
    pub fn run(mut self, mut callback: impl FnMut(UiEvent)) -> io::Result<()> {
        let proxy = self.events.create_proxy();
        let _tray = if self.winshun {
            None
        } else {
            Some(super::tray::create(proxy.clone()).map_err(|e| io::Error::other(e.to_string()))?)
        };
        let mut state = State {
            views: HashMap::new(),
            lifecycle: SurfaceLifecycleFsm::default(),
            windows: WindowState::load(&self.dir),
            start: Instant::now(),
        };
        // The first snapshot may arrive from an engine worker before the first Show.
        // Never resurrect a disposed controller in response to late stream output.
        let mut early: HashMap<SurfaceId, Vec<HostToWebMessage>> = HashMap::new();
        self.events.run_return(|event, target, flow| {
            match event {
                Event::UserEvent(Signal::Tray(a)) => callback(UiEvent::Tray(a)),
                Event::UserEvent(Signal::Incoming(id, g, m)) => {
                    state.incoming(id, g, *m, &mut callback)
                }
                Event::UserEvent(Signal::Command(c)) => match c {
                    UiCommand::SetIdleTimeouts { web_ms, studio_ms } => {
                        state.lifecycle.set_idle_timeouts(web_ms, studio_ms);
                    }
                    UiCommand::Quit => {
                        for (&id, view) in &state.views {
                            view.remember(id, &mut state.windows);
                        }
                        state.windows.flush();
                        *flow = ControlFlow::Exit;
                        return;
                    }
                    UiCommand::Show(id, anchor) => {
                        let saved = state.windows.get(id);
                        if let std::collections::hash_map::Entry::Vacant(entry) =
                            state.views.entry(id)
                        {
                            let generation = state.lifecycle.begin_create(id);
                            let pending = early.remove(&id).unwrap_or_default();
                            match View::create(
                                target,
                                proxy.clone(),
                                self.dir.clone(),
                                id,
                                generation,
                                initial_dark(&pending),
                                saved,
                            ) {
                                Ok(mut view) => {
                                    for message in pending {
                                        if let Err(e) = view.push(message) {
                                            callback(UiEvent::Error(id, e.to_string()));
                                        }
                                    }
                                    entry.insert(view);
                                    state.lifecycle.created(id, generation);
                                }
                                Err(e) => callback(UiEvent::Error(id, e.to_string())),
                            }
                        } else {
                            state.lifecycle.show(id);
                        }
                        if let Some(v) = state.views.get_mut(&id) {
                            v.show(id, anchor, &state.windows)
                        }
                    }
                    UiCommand::Hide(id) => {
                        early.remove(&id);
                        state.hide(id, &mut callback)
                    }
                    UiCommand::Push(id, msg) => {
                        if let Some(v) = state.views.get_mut(&id) {
                            if let Err(e) = v.push(*msg) {
                                callback(UiEvent::Error(id, e.to_string()))
                            }
                        } else if state.lifecycle.generation(id) == 0
                            || matches!(*msg, HostToWebMessage::ThemeChanged { .. })
                        {
                            let pending = early.entry(id).or_default();
                            if pending.len() < 64 {
                                pending.push(*msg);
                            }
                        }
                    }
                },
                Event::WindowEvent {
                    window_id,
                    event:
                        event @ (WindowEvent::CloseRequested
                        | WindowEvent::Moved(_)
                        | WindowEvent::Resized(_)),
                    ..
                } => {
                    if let Some((&id, view)) =
                        state.views.iter().find(|(_, v)| v.window.id() == window_id)
                    {
                        if matches!(event, WindowEvent::CloseRequested) {
                            state.hide(id, &mut callback);
                        } else {
                            view.remember(id, &mut state.windows);
                        }
                    }
                }
                Event::MainEventsCleared => state.reap(),
                _ => (),
            }
            *flow = state
                .views
                .values()
                .filter_map(|v| v.deadline)
                .chain(state.windows.flush_at)
                .min()
                .map_or(ControlFlow::Wait, ControlFlow::WaitUntil);
        });
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    #[ignore = "Requires a built web-ui/dist and WebView2 Runtime"]
    fn hidden_controllers_ready_replay_and_dispose() {
        use tao::platform::windows::EventLoopBuilderExtWindows;
        use windows::Win32::System::Com::*;
        assert!(ASSETS.iter().any(|(key, _, _)| key.ends_with(".js")));
        unsafe {
            CoInitializeEx(None, COINIT_APARTMENTTHREADED).ok().unwrap();
        }
        let _sta = Sta;
        let mut events = EventLoopBuilder::<Signal>::with_user_event()
            .with_any_thread(true)
            .build();
        let dir = PathBuf::from(env!("OUT_DIR")).join("webview-smoke-profile");
        let mut state = State {
            views: HashMap::new(),
            lifecycle: SurfaceLifecycleFsm::default(),
            windows: WindowState::load(&dir),
            start: Instant::now(),
        };
        for id in [
            SurfaceId::ResultCard,
            SurfaceId::QuickTranslate,
            SurfaceId::Studio,
        ] {
            let generation = state.lifecycle.begin_create(id);
            let saved = (id != SurfaceId::ResultCard).then(|| {
                let m = monitor_from_point(PhysicalPoint { x: 0, y: 0 });
                let layout = Layout::for_surface(id);
                resolve_window_bounds(None, layout.default, layout.min, m.work, m.scale(), &[], 25)
            });
            let mut view = View::create(
                &events,
                events.create_proxy(),
                dir.clone(),
                id,
                generation,
                true,
                saved,
            )
            .unwrap();
            if let Some(b) = saved {
                let check_bounds = || {
                    assert!(!view.window.is_visible());
                    assert_eq!(
                        view.window.outer_position().unwrap(),
                        PhysicalPosition::new(b.x, b.y)
                    );
                    assert_eq!(
                        view.window.outer_size(),
                        PhysicalSize::new(b.width, b.height)
                    );
                };
                check_bounds();
                Layout::for_surface(id).place(&view.window, saved);
                check_bounds();
            }
            view.push(HostToWebMessage::ThemeChanged {
                dark: true,
                mode: margin_contract::UiColorMode::Night,
            })
            .unwrap();
            assert!(!view.ready);
            state.views.insert(id, view);
            assert!(state.lifecycle.created(id, generation));
            state.incoming(
                id,
                generation,
                FromWeb::UiReady {
                    surface: id,
                    generation: generation + 1,
                },
                &mut |_| panic!("stale ready accepted"),
            );
        }
        let deadline = Instant::now() + Duration::from_secs(12);
        events.run_return(|evt, _, flow| {
            if let Event::UserEvent(Signal::Incoming(id, g, m)) = evt {
                state.incoming(id, g, *m, &mut |evt| eprintln!("{evt:?}"))
            }
            *flow = if Instant::now() >= deadline || state.views.values().all(|v| v.ready) {
                ControlFlow::Exit
            } else {
                ControlFlow::WaitUntil(deadline)
            };
        });
        for (&id, v) in &state.views {
            assert!(v.ready && v.pending.is_empty(), "{id:?} never acknowledged");
        }
        for id in [
            SurfaceId::ResultCard,
            SurfaceId::QuickTranslate,
            SurfaceId::Studio,
        ] {
            state.hide(id, &mut |_| {});
        }
        state.start -= Duration::from_secs(61);
        state.reap();
        assert_eq!(state.views.len(), 2);
        state.start -= Duration::from_secs(120);
        state.reap();
        assert!(state.views.is_empty());
    }

    #[test]
    fn card_size_scales_defaults_but_clamps_saved_physical_pixels() {
        let layout = Layout::for_surface(SurfaceId::ResultCard);
        let work = PhysicalRect {
            left: -1600,
            top: -50,
            width: 1600,
            height: 1000,
        };
        let (min, default) = layout.card_sizes(work, 1.5, None);
        assert_eq!(
            min,
            WindowSize {
                width: 570,
                height: 330
            }
        );
        assert_eq!(
            default,
            WindowSize {
                width: 750,
                height: 540
            }
        );
        let saved = WindowSize {
            width: 810,
            height: 450,
        };
        assert_eq!(layout.card_sizes(work, 1.5, Some(saved)).1, saved);
        let tiny = PhysicalRect {
            width: 400,
            height: 300,
            ..work
        };
        let (min, size) = layout.card_sizes(tiny, 1.5, Some(saved));
        assert_eq!(
            min,
            WindowSize {
                width: 376,
                height: 255
            }
        );
        assert_eq!(size, min);
    }

    #[test]
    fn chrome_uses_colorref_borders_and_opaque_webview_backgrounds() {
        for (dark, border, surface) in [
            (true, [0x26, 0x2b, 0x32, 0], (19, 22, 30, 255)),
            (false, [0xcd, 0xd5, 0xdd, 0], (242, 244, 248, 255)),
        ] {
            let pending = [HostToWebMessage::ThemeChanged {
                dark,
                mode: margin_contract::UiColorMode::System,
            }];
            assert_eq!(initial_dark(&pending), dark);
            let (colorref, rgba) = chrome_colors(dark);
            assert_eq!(colorref.to_le_bytes(), border);
            assert_eq!(rgba, surface);
        }
    }
    #[test]
    fn protocol_origin_and_csp() {
        for (url, status) in [
            ("margin://app/index.html?surface=studio", 200),
            ("margin://attacker/index.html", 404),
            ("margin://app/assets/missing.js", 404),
            ("margin://app/../index.html", 404),
            ("https://margin.app/index.html", 404),
        ] {
            let response = asset_response(Request::get(url).body(vec![]).unwrap());
            assert_eq!(response.status(), status);
            assert_eq!(response.headers()["Content-Security-Policy"], CSP);
            assert_eq!(response.headers()["Cache-Control"], "no-store");
        }
        for (path, _, bytes) in ASSETS.iter().filter(|(p, _, _)| p.starts_with("/assets/")) {
            let response = asset_response(
                Request::get(format!("margin://app{path}"))
                    .body(vec![])
                    .unwrap(),
            );
            assert_eq!(
                response.headers()["Cache-Control"],
                "public, max-age=31536000, immutable"
            );
            assert_eq!(response.body().as_ref(), *bytes);
        }
    }
}
