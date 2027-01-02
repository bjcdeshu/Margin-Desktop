//! The STA owns Shell. A single dispatcher owns all mutable application state;
//! hook, pipe, OCR and network workers post completions instead of sharing locks.
use crate::image_store::{self, Image, ImageStore};
use margin_contract::{
    HostToWebMessage as Out, NativeOverlayCommand as Overlay, SurfaceId::*,
    TranslationScene as Scene, *,
};
use margin_engine::{CancellationToken, TranslationCoordinator};
use margin_ocr_win::OcrWorker;
use margin_protocols::{
    interaction::{SelectionDragFsm, TripleSpaceFsm},
    winshun::Handoff,
};
use margin_storage_win::{EncryptedL2Cache, SettingsStore};
use margin_ui_win::{webview::UiProxy, NativeOverlay, Shell, TrayAction, UiCommand, UiEvent};
use margin_win32::{
    clipboard, foreground,
    hooks::{HookEvent, HookService},
    ipc::{self, Request},
};
use serde_json::{json, Value};
use std::{
    collections::{HashMap, HashSet},
    io,
    sync::{mpsc, Arc},
    thread,
    time::{Duration, Instant},
};
use tokio::runtime::{Builder, Handle};
use windows_sys::Win32::System::{
    DataExchange::GetClipboardSequenceNumber,
    ProcessStatus::{GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS},
    Threading::GetCurrentProcess,
};

#[path = "handlers.rs"]
mod handlers;
#[path = "interactions.rs"]
mod interactions;
#[path = "translations.rs"]
mod translations;
#[path = "winshun_host.rs"]
mod winshun_host;

type Job = Box<dyn FnOnce(&mut Host) + Send>;
#[derive(Clone)]
struct Bus(mpsc::Sender<Job>);
impl Bus {
    fn post(&self, job: impl FnOnce(&mut Host) + Send + 'static) {
        let _ = self.0.send(Box::new(job));
    }
}
// Never leave the tray/message loop alive without a dispatcher (including on unwind).
struct QuitShell(UiProxy);
impl Drop for QuitShell {
    fn drop(&mut self) {
        let _ = self.0.send(UiCommand::Quit);
    }
}

// A zero sequence can mean no clipboard access. Establish a baseline on
// the first successful query in that case, never consume an unknown history.
struct ClipboardSequence(u32);
impl ClipboardSequence {
    fn should_read(&mut self, current: u32) -> bool {
        if self.0 == 0 {
            self.0 = current;
        }
        current != 0 && current != self.0
    }
}

#[derive(Default)]
struct SurfaceRuns {
    active: HashMap<SurfaceId, (String, CancellationToken)>,
    recognizing: HashSet<SurfaceId>,
}
impl SurfaceRuns {
    fn cancel(&mut self, id: SurfaceId, cancel_ocr: impl FnOnce()) -> Option<String> {
        // Every generation owns a fresh token. Pending callbacks check that exact token.
        let cancelled = self.active.remove(&id).map(|(key, token)| {
            token.cancel();
            key
        });
        // The OCR worker generation is shared: don't invalidate another surface's job.
        if self.recognizing.remove(&id) && self.recognizing.is_empty() {
            cancel_ocr();
        }
        cancelled
    }
}

struct Host {
    bus: Bus,
    tasks: Handle,
    ui: UiProxy,
    visible: HashSet<SurfaceId>,
    overlay: NativeOverlay,
    hooks: HookService,
    plugin: Option<winshun_host::Bridge>,
    store: SettingsStore,
    settings: DesktopSettings,
    blocked: Vec<String>,
    engine: TranslationCoordinator,
    cache: Arc<EncryptedL2Cache>,
    capabilities: ModelCapabilityMap,
    ocr: Arc<OcrWorker>,
    card_pinned: bool,
    images: ImageStore,
    decoding: Arc<tokio::sync::Semaphore>,
    runs: SurfaceRuns,
    drag: SelectionDragFsm,
    triple: TripleSpaceFsm,
    modifiers: HashSet<u32>,
    witness_clock: Instant,
    selection: Option<(String, PhysicalRect)>,
    selection_cancel: CancellationToken,
    input: Option<CancellationToken>,
    capturing: bool,
    clipboard_seq: ClipboardSequence,
    pending_import: Option<(String, String)>,
    dark: bool,
    last_ocr_loaded: bool,
    stopping: bool,
}

pub fn run(store: SettingsStore, plugin: bool, startup: Option<Request>) -> io::Result<()> {
    // SAFETY: before creating any HWND, ensure all coordinates passed across threads are physical.
    unsafe {
        use windows_sys::Win32::UI::HiDpi::*;
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    }
    let settings = store.load()?;
    let capabilities = store.load_capabilities()?;
    let blocked = store.custom_blocked_processes()?;
    let cache = Arc::new(store.open_cache()?);
    let rt = Builder::new_multi_thread()
        .worker_threads(2)
        .max_blocking_threads(6)
        .enable_all()
        .thread_name("margin-engine")
        .build()?;
    let engine = TranslationCoordinator::new(settings.clone())
        .with_cache(margin_core::TranslationCache::with_backend(cache.clone()));
    engine.set_capabilities(capabilities.clone());
    let shell = Shell::new(plugin, store.local_dir().to_owned())?;
    let (overlay, events) = NativeOverlay::start()?;
    let (hooks, keys) = HookService::start(
        settings.desktop.hotkeys.clone(),
        settings.desktop.browser_auto_yield,
    )?;
    let (tx, rx) = mpsc::channel::<Job>();
    let bus = Bus(tx);
    let mut host = Host {
        bus: bus.clone(),
        tasks: rt.handle().clone(),
        ui: shell.proxy(),
        visible: HashSet::new(),
        overlay,
        hooks,
        plugin: if plugin {
            Some(winshun_host::Bridge::start(bus.clone())?)
        } else {
            None
        },
        triple: TripleSpaceFsm::new(settings.input.triple_space_window_ms.into()),
        ocr: Arc::new(OcrWorker::new(settings.desktop.ocr_idle_unload_secs)),
        dark: dark_mode(settings.ui_color_mode),
        settings,
        store,
        engine,
        capabilities,
        blocked,
        cache,
        decoding: Arc::new(tokio::sync::Semaphore::new(1)),
        images: ImageStore::default(),
        card_pinned: false,
        runs: SurfaceRuns::default(),
        drag: SelectionDragFsm::default(),
        modifiers: HashSet::new(),
        witness_clock: Instant::now(),
        selection: None,
        selection_cancel: CancellationToken::new(),
        input: None,
        capturing: false,
        clipboard_seq: ClipboardSequence(unsafe { GetClipboardSequenceNumber() }),
        pending_import: None,
        last_ocr_loaded: false,
        stopping: false,
    };
    host.apply_idle_timeouts()?;
    host.overlay.send(Overlay::SetTheme { dark: host.dark })?;
    host.store.save_runtime_status(&host.status())?;
    let pipe_bus = bus.clone();
    let server = ipc::serve(host.store.local_dir(), move |cmd| {
        let (reply, read) = mpsc::sync_channel(1);
        pipe_bus.post(move |h| {
            let _ = reply.send(h.command(cmd));
        });
        read.recv_timeout(Duration::from_secs(4))
            .unwrap_or_else(|_| json!({"ok":false,"error":"桌面端未响应"}))
    })?;
    let hooks_bus = bus.clone();
    let hook_pump = thread::spawn(move || {
        for event in keys {
            hooks_bus.post(move |h| h.hook(event))
        }
    });
    let overlay_bus = bus.clone();
    let overlay_pump = thread::spawn(move || {
        for event in events {
            overlay_bus.post(move |h| h.overlay_event(event))
        }
    });
    let dispatcher = thread::spawn(move || {
        let _quit_shell = QuitShell(host.ui.clone());
        if let Some(cmd) = startup {
            host.command(cmd);
        }
        let mut tick = Instant::now() + Duration::from_secs(2);
        while !host.stopping {
            if let Ok(job) = rx.recv_timeout(tick.saturating_duration_since(Instant::now())) {
                job(&mut host);
            }
            if Instant::now() >= tick {
                host.tick();
                tick = Instant::now() + Duration::from_secs(2);
            }
        }
        host.cancel_input();
        host.selection_cancel.cancel();
        for (_, cancel) in host.runs.active.values() {
            cancel.cancel();
        }
        host.ocr.cancel();
        drop(host.plugin.take());
        drop(host.hooks);
        drop(host.overlay);
        drop(rx);
        // Drop the runtime normally: in-flight blocking L2 writes and clipboard restores finish.
        drop(rt);
        drop(host.ocr);
        let _ = host.store.save_capabilities(&host.engine.capabilities());
    });
    let result = shell.run(|event| bus.post(move |h| h.ui_event(event)));
    bus.post(|h| h.stopping = true);
    drop(server);
    dispatcher
        .join()
        .map_err(|_| io::Error::other("dispatcher stopped"))?;
    let _ = hook_pump.join();
    let _ = overlay_pump.join();
    result
}

fn dark_mode(mode: UiColorMode) -> bool {
    match mode {
        UiColorMode::System => foreground::is_system_dark_theme(),
        UiColorMode::Night => true,
        UiColorMode::Paper => false,
    }
}
fn working_set_mb() -> f64 {
    // SAFETY: caller supplies the complete writable PROCESS_MEMORY_COUNTERS structure.
    unsafe {
        let mut info: PROCESS_MEMORY_COUNTERS = std::mem::zeroed();
        let cb = std::mem::size_of_val(&info) as u32;
        if GetProcessMemoryInfo(GetCurrentProcess(), &mut info, cb) == 0 {
            0.0
        } else {
            info.WorkingSetSize as f64 / 1048576.0
        }
    }
}
impl Host {
    fn command(&mut self, cmd: Request) -> Value {
        match cmd {
            Request::Quick => self.quick(None),
            Request::Region => self.region(),
            Request::Settings => self.studio(None),
            Request::Status => return json!(self.status()),
            Request::Quit => self.quit(),
            Request::ChromeSyncRelay(value) => return self.chrome(value),
        }
        json!({"ok":true})
    }
    fn quit(&mut self) {
        self.stopping = true;
    }
    fn region(&mut self) {
        self.cancel_input();
        self.selection_cancel.cancel();
        self.selection = None;
        // Key-up events (notably Alt from Alt+S) belong to the capture overlay.
        self.modifiers.clear();
        self.triple.reset();
        self.drag = SelectionDragFsm::default();
        self.capturing = self.overlay.send(Overlay::StartRegionCapture).is_ok();
    }
    fn show(&mut self, id: SurfaceId, anchor: Option<PhysicalRect>) {
        self.visible.insert(id);
        // Supply the persisted override before WebView2 paints its initial background.
        self.theme(id);
        let _ = self.ui.send(UiCommand::Show(id, anchor));
    }
    fn push(&self, id: SurfaceId, msg: Out) {
        if self.visible.contains(&id) {
            let _ = self.ui.send(UiCommand::Push(id, Box::new(msg)));
        }
    }
    fn toast(&self, id: SurfaceId, message: impl Into<String>) {
        self.push(
            id,
            Out::Toast {
                level: "error".into(),
                message: message.into(),
            },
        );
    }
    fn theme(&self, id: SurfaceId) {
        self.push(
            id,
            Out::ThemeChanged {
                dark: self.dark,
                mode: self.settings.ui_color_mode,
            },
        );
    }
    fn apply_idle_timeouts(&self) -> io::Result<()> {
        let d = &self.settings.desktop;
        // Bound imported values before the shell adds durations to a monotonic Instant.
        let ms = |seconds: u64| seconds.min(86_400) * 1000;
        self.ui.send(UiCommand::SetIdleTimeouts {
            web_ms: ms(d.webview_idle_dispose_secs),
            studio_ms: ms(d.studio_idle_dispose_secs),
        })
    }
    fn apply_theme(&mut self, dark: bool) {
        self.dark = dark;
        let _ = self.overlay.send(Overlay::SetTheme { dark });
        for &id in &self.visible {
            self.theme(id);
        }
    }
    fn status(&self) -> RuntimeStatusSnapshot {
        let (ocr_engine_label, ocr_loaded) = self.ocr.status();
        let hosted = self.plugin.is_some();
        let d = &self.settings.desktop;
        RuntimeStatusSnapshot {
            pid: std::process::id(),
            version: DESKTOP_VERSION.into(),
            host_mode: if hosted { "winshun" } else { "standalone" }.into(),
            connected_winshun: hosted,
            working_set_mb: working_set_mb(),
            ocr_engine_label,
            ocr_loaded,
            cache_bytes: self.cache.size_bytes(),
            hooks_active: !d.paused_hooks,
            hooks_paused: d.paused_hooks,
            browser_auto_yield: d.browser_auto_yield,
            updated_at_utc: chrono::Utc::now().to_rfc3339(),
        }
    }
    fn studio(&mut self, panel: Option<String>) {
        self.show(Studio, None);
        self.snapshot(panel);
    }
    fn snapshot(&self, active_panel: Option<String>) {
        if !self.visible.contains(&Studio) {
            return;
        }
        let s = &self.settings;
        self.push(
            Studio,
            Out::StudioSnapshot {
                runtime: self.status(),
                ui_color_mode: s.ui_color_mode,
                target_lang: s.target_lang.clone(),
                routing: s.routing.clone(),
                selection: s.selection.clone(),
                desktop: s.desktop.clone(),
                providers: self.engine.provider_views(),
                health_cards: self.engine.health_cards(),
                today_stats: self.engine.today_stats(),
                glossary: s.glossary.clone(),
                active_panel,
            },
        );
    }
    fn changed(&mut self) {
        let status = self.status();
        self.last_ocr_loaded = status.ocr_loaded;
        let _ = self.store.save_runtime_status(&status);
        let capabilities = self.engine.capabilities();
        if capabilities != self.capabilities && self.store.save_capabilities(&capabilities).is_ok()
        {
            self.capabilities = capabilities;
        }
        self.snapshot(None);
    }
    fn tick(&mut self) {
        self.images.expire();
        let dark = dark_mode(self.settings.ui_color_mode);
        if self.dark != dark {
            self.apply_theme(dark);
        }
        if self.ocr.status().1 != self.last_ocr_loaded {
            self.changed();
        } else {
            self.snapshot(None);
        }
    }
}
