use super::*;
use foreground::{Foreground, Trigger};
use margin_protocols::interaction::{
    is_edit_or_ime_witness_key, should_abort_ide_code_buffer, strip_and_verify_triple_space_draft,
    ForegroundContext,
};
use margin_win32::{
    hooks::HotkeySlot,
    uia::{self, FocusedElement},
};

#[path = "diag.rs"]
mod diag;
use diag::{Extract, InputLog, Stage};

const VK_ESCAPE: u32 = 0x1b;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum CommitError {
    Cancelled,
    FocusChanged,
    UnsafeTarget,
    ClipboardBusy,
    Interrupted,
    ClipboardExotic,
    PasteFailed,
    EmptyResult,
}
impl CommitError {
    fn clipboard(kind: io::ErrorKind, cancelled: bool) -> Self {
        if cancelled {
            return Self::Cancelled;
        }
        match kind {
            io::ErrorKind::PermissionDenied => Self::FocusChanged,
            io::ErrorKind::WouldBlock => Self::ClipboardBusy,
            io::ErrorKind::Interrupted => Self::Interrupted,
            io::ErrorKind::Unsupported | io::ErrorKind::FileTooLarge => Self::ClipboardExotic,
            _ => Self::PasteFailed,
        }
    }
    fn hint(self) -> &'static str {
        match self {
            Self::Cancelled => "已取消",
            Self::FocusChanged => "焦点已变",
            Self::UnsafeTarget => "目标不可编辑",
            Self::ClipboardBusy => "剪贴板占用",
            Self::Interrupted => "操作被中断",
            Self::ClipboardExotic => "剪贴板格式不支持",
            Self::PasteFailed => "粘贴失败",
            Self::EmptyResult => "译文不完整",
        }
    }
}

#[derive(Debug, Clone, Copy)]
enum ReadSkip {
    Cancelled,
    FocusChanged,
    NotEditable,
    Clipboard(CommitError),
    CopyFailed,
    MissingSignal,
    Empty,
    TooLong,
    CodeBuffer,
}

fn translation_hint(code: ErrorCode) -> &'static str {
    match code {
        ErrorCode::Cancelled => "已取消",
        ErrorCode::Timeout => "请求超时",
        ErrorCode::ProviderCooling => "通道冷却中",
        ErrorCode::AuthDenied => "认证失败",
        ErrorCode::RateLimited => "请求过于频繁",
        ErrorCode::Network => "网络异常",
        ErrorCode::NoProvider => "未配置通道",
        _ => "通道异常",
    }
}

fn input_pill(anchor: PhysicalPoint, mode: InputPillMode, hint: Option<&str>) -> Overlay {
    Overlay::ShowInputPill {
        anchor,
        mode,
        text: String::new(), // NativeOverlay supplies the localized label for each mode.
        key_hint: hint.map(str::to_owned),
        auto_dismiss_ms: match mode {
            InputPillMode::Done => Some(2400),
            InputPillMode::Error => Some(3200),
            _ => None,
        },
    }
}

// The result HWND doesn't activate, so its web view may never receive Escape.
fn escape_card(
    runs: &mut SurfaceRuns,
    pinned: bool,
    visible: bool,
    cancel_ocr: impl FnOnce(),
) -> (bool, Option<String>) {
    let run = runs.cancel(ResultCard, cancel_ocr);
    (visible && !pinned, run)
}

fn corner(r: PhysicalRect) -> PhysicalPoint {
    PhysicalPoint {
        x: r.left,
        y: r.bottom(),
    }
}
fn point_rect(p: PhysicalPoint) -> PhysicalRect {
    PhysicalRect {
        left: p.x,
        top: p.y,
        width: 1,
        height: 1,
    }
}
fn integrated_terminal(f: &FocusedElement) -> bool {
    let name = f.class_name.to_ascii_lowercase();
    name.contains("terminal") || name.contains("xterm") || name.contains("consolewindow")
}

impl Host {
    pub(super) fn hook(&mut self, event: HookEvent) {
        self.overlay.observe(&event);
        // The capture overlay also observes Escape; it must not shield a prior card run.
        if self.capturing && !matches!(event, HookEvent::KeyDown { vk: VK_ESCAPE, .. }) {
            return;
        }
        let witness_ms = self.witness_clock.elapsed().as_millis() as u64;
        match event {
            HookEvent::MouseDown {
                point,
                button,
                time,
            } => {
                self.selection_cancel.cancel();
                self.cancel_input();
                self.triple.mouse_click();
                if button == 0x201 {
                    self.drag
                        .mouse_down(foreground::snapshot().hwnd, point, time.into());
                }
            }
            HookEvent::MouseUp {
                point,
                button: 0x201,
                time,
            } => {
                let fg = foreground::snapshot();
                let wechat = matches!(
                    foreground::process_stem(&fg.process_name).as_str(),
                    "wechat" | "weixin" | "wechatappex"
                );
                if self.drag.mouse_up(fg.hwnd, point, time.into(), wechat) {
                    self.selection(fg, point, false);
                }
            }
            HookEvent::Scroll => {
                self.selection_cancel.cancel();
                self.selection = None;
            }
            HookEvent::ForegroundChanged { hwnd } => {
                self.drag.focus_changed(hwnd);
                self.triple.reset();
                self.cancel_input();
                self.selection_cancel.cancel();
                self.selection = None;
            }
            HookEvent::HotkeyTriggered { slot, point } => match slot {
                HotkeySlot::RegionTranslate => self.region(),
                HotkeySlot::QuickWindow => self.quick(None),
                HotkeySlot::DirectSelection => self.selection(foreground::snapshot(), point, true),
                HotkeySlot::InputQuickTranslate => {
                    let fg = foreground::snapshot();
                    let witness = self.triple.has_recent_typing_witness(fg.hwnd, witness_ms);
                    self.input_start(fg, false, witness, point)
                }
            },
            HookEvent::KeyDown { vk, time, hwnd } => {
                self.cancel_input();
                self.selection_cancel.cancel();
                if vk == VK_ESCAPE {
                    let (hide, cancelled) = escape_card(
                        &mut self.runs,
                        self.card_pinned,
                        self.visible.contains(&ResultCard),
                        || self.ocr.cancel(),
                    );
                    if hide {
                        let _ = self.ui.send(UiCommand::Hide(ResultCard));
                    } else if let Some(run_id) = cancelled {
                        // Finish the busy state on a pinned card without dismissing it.
                        self.failed(
                            ResultCard,
                            run_id,
                            MarginError::new(ErrorCode::Cancelled, "已取消。"),
                        );
                    }
                }
                if matches!(vk, 0x10..=0x12 | 0xa0..=0xa5 | 0x5b | 0x5c) {
                    self.modifiers.insert(vk);
                }
                if vk == 32 && self.modifiers.is_empty() {
                    self.triple.space_down(hwnd, time.into());
                    return;
                }
                self.triple.non_space_key();
                let held = |keys: &[u32]| keys.iter().any(|k| self.modifiers.contains(k));
                if is_edit_or_ime_witness_key(
                    vk,
                    held(&[0x11, 0xa2, 0xa3]),
                    held(&[0x10, 0xa0, 0xa1]),
                    held(&[0x12, 0xa4, 0xa5, 0x5b, 0x5c]),
                ) {
                    self.triple.record_typing_witness(hwnd, witness_ms);
                }
            }
            HookEvent::KeyUp { vk, time, hwnd } => {
                self.modifiers.remove(&vk);
                if vk == 32 && self.triple.space_up(hwnd, time.into()) {
                    let fg = foreground::snapshot();
                    let witness = self.triple.has_recent_typing_witness(hwnd, witness_ms);
                    if fg.hwnd == hwnd {
                        let r = fg.bounds;
                        self.input_start(
                            fg,
                            true,
                            witness,
                            PhysicalPoint {
                                x: r.left + r.width / 2,
                                y: r.bottom() - 48,
                            },
                        );
                    }
                }
            }
            HookEvent::HotkeyUnavailable(slot) => {
                self.toast(Studio, format!("快捷键冲突：{slot:?}"))
            }
            HookEvent::MouseUp { .. } => (),
        }
    }
    pub(super) fn overlay_event(&mut self, event: NativeOverlayEvent) {
        match event {
            NativeOverlayEvent::RegionCancelled => self.capturing = false,
            NativeOverlayEvent::RegionCaptured {
                rect, png_bytes, ..
            } => {
                self.capturing = false;
                self.show(ResultCard, Some(rect));
                self.attach(ResultCard, png_bytes);
            }
            NativeOverlayEvent::ToolbarAction { action } => {
                let _ = self.overlay.send(Overlay::HideToolbar);
                if let Some((text, rect)) = self.selection.take() {
                    self.select_card(text, rect, action);
                }
            }
            NativeOverlayEvent::ToolbarOpenSettings => {
                self.selection = None;
                self.studio(None);
            }
        }
    }
    fn selection(&mut self, fg: Foreground, point: PhysicalPoint, direct: bool) {
        let kind = if direct {
            Trigger::Direct
        } else {
            Trigger::Selection
        };
        if !fg.allows(kind, &self.settings, false, &self.blocked) {
            return;
        }
        self.selection_cancel.cancel();
        self.selection_cancel = CancellationToken::new();
        let token = self.selection_cancel.clone();
        let bus = self.bus.clone();
        let generation = self.drag.generation();
        self.tasks.spawn_blocking(move || {
            thread::sleep(Duration::from_millis(40));
            let hwnd = fg.hwnd;
            if token.is_cancelled() || foreground::snapshot().hwnd != hwnd {
                return;
            }
            let focus = uia::focused_element_with(uia::UiaQueryMask::Selection).ok();
            if token.is_cancelled() || focus.as_ref().is_some_and(|f| f.is_password) {
                return;
            }
            let rect = focus
                .as_ref()
                .and_then(|f| f.selection_rect)
                .unwrap_or_else(|| point_rect(point));
            let text = focus
                .and_then(|f| f.selected_text)
                .or_else(|| clipboard::extract_selection_via_copy(hwnd).ok());
            let Some(text) = text.filter(|s| !s.trim().is_empty()) else {
                return;
            };
            bus.post(move |h| {
                if token.is_cancelled()
                    || (!direct && !h.drag.is_current(hwnd, generation))
                    || foreground::snapshot().hwnd != hwnd
                {
                    return;
                }
                if direct || h.settings.selection.trigger_mode == SelectionTriggerMode::Instant {
                    h.select_card(text, rect, TranslationAction::Translate);
                } else {
                    h.selection = Some((text, rect));
                    let _ = h.overlay.send(Overlay::ShowToolbar {
                        anchor: point,
                        selection_rect: rect,
                    });
                }
            });
        });
    }
    pub(super) fn cancel_input(&mut self) {
        if let Some(token) = self.input.take() {
            token.cancel();
            let _ = self.overlay.send(Overlay::HideInputPill);
        }
    }
    fn pill(&self, anchor: PhysicalPoint, mode: InputPillMode, hint: Option<&str>) {
        let _ = self.overlay.send(input_pill(anchor, mode, hint));
    }
    fn input_start(&mut self, fg: Foreground, triple: bool, witness: bool, point: PhysicalPoint) {
        let trigger = if triple {
            Trigger::TripleSpace
        } else {
            Trigger::Input
        };
        if !fg.allows(trigger, &self.settings, false, &self.blocked) || fg.unsafe_for_chords() {
            return;
        }
        self.cancel_input();
        let token = CancellationToken::new();
        self.input = Some(token.clone());
        let bus = self.bus.clone();
        let mut log = InputLog::new(self.store.local_dir(), triple, &fg.process_name);
        self.tasks.spawn_blocking(move || {
            // Give the editor one message cycle for the final key-up/IME commit.
            thread::sleep(Duration::from_millis(35));
            let draft = match Draft::read(&fg, triple, witness, point, &token, &mut log) {
                Ok(draft) => draft,
                Err(reason) => {
                    log.record(Stage::ReadSkip(reason));
                    if let ReadSkip::Clipboard(error) = reason {
                        bus.post(move |h| {
                            if !token.is_cancelled() && foreground::snapshot().hwnd == fg.hwnd {
                                h.pill(point, InputPillMode::Error, Some(error.hint()));
                            }
                        });
                    }
                    return;
                }
            };
            bus.post(move |h| {
                if !token.is_cancelled() && foreground::snapshot().hwnd == draft.hwnd {
                    h.translate_input(draft, token, log);
                } else {
                    let reason = if token.is_cancelled() {
                        ReadSkip::Cancelled
                    } else {
                        ReadSkip::FocusChanged
                    };
                    h.tasks
                        .spawn_blocking(move || log.record(Stage::ReadSkip(reason)));
                }
            });
        });
    }
    fn translate_input(&self, draft: Draft, token: CancellationToken, log: InputLog) {
        let anchor = draft.anchor;
        self.pill(anchor, InputPillMode::Translating, None);
        let mut r = self.request(Scene::Input, draft.text.clone());
        r.target_lang = margin_core::resolve_bidirectional_target(
            &draft.text,
            &self.settings.input.target_lang,
            &self.settings.input.fallback_target_lang,
        );
        let engine = self.engine.clone();
        let bus = self.bus.clone();
        let stream = token.clone();
        let events = bus.clone();
        let delta = Arc::new(move |d: TranslationDelta| {
            if d.failover_from.is_some() {
                let cancel = stream.clone();
                events.post(move |h| {
                    if !cancel.is_cancelled() {
                        h.pill(anchor, InputPillMode::Failover, None);
                    }
                });
            }
        });
        self.tasks.spawn(async move {
            let result = engine.translate(r, token.clone(), Some(delta)).await;
            let (stage, hint) = match result {
                Err(e) => (Stage::TranslateErr(e.code), Some(translation_hint(e.code))),
                Ok(t) => {
                    if t.failover_from.is_some() {
                        let cancel = token.clone();
                        bus.post(move |h| {
                            if !cancel.is_cancelled() {
                                h.pill(anchor, InputPillMode::Failover, None);
                            }
                        });
                    }
                    let cancel = token.clone();
                    match tokio::task::spawn_blocking(move || draft.commit(t, cancel))
                        .await
                        .unwrap_or(Err(CommitError::PasteFailed))
                    {
                        Ok(()) => (Stage::Success, None),
                        Err(e) => (Stage::CommitErr(e), Some(e.hint())),
                    }
                }
            };
            tokio::task::spawn_blocking(move || log.record(stage));
            bus.post(move |h| {
                if !token.is_cancelled() {
                    let mode = if hint.is_some() {
                        InputPillMode::Error
                    } else {
                        InputPillMode::Done
                    };
                    h.pill(anchor, mode, hint);
                    h.changed();
                }
            });
        });
    }
}

struct Draft {
    hwnd: isize,
    anchor: PhysicalPoint,
    text: String,
}
impl Draft {
    fn read(
        fg: &Foreground,
        triple: bool,
        witness: bool,
        point: PhysicalPoint,
        cancel: &CancellationToken,
        log: &mut InputLog,
    ) -> Result<Self, ReadSkip> {
        let hwnd = fg.hwnd;
        if cancel.is_cancelled() {
            return Err(ReadSkip::Cancelled);
        }
        if foreground::snapshot().hwnd != hwnd {
            return Err(ReadSkip::FocusChanged);
        }
        let focus = uia::focused_element_with(uia::UiaQueryMask::Draft).ok();
        let context = ForegroundContext {
            hwnd,
            window_class: fg.class_name.clone(),
            password_field: focus.as_ref().is_some_and(|f| f.is_password),
            integrated_terminal: focus.as_ref().is_some_and(integrated_terminal),
            ..Default::default()
        };
        if cancel.is_cancelled() {
            return Err(ReadSkip::Cancelled);
        }
        if !context.editable(
            focus.as_ref().and_then(FocusedElement::editable_hint),
            witness,
        ) {
            return Err(ReadSkip::NotEditable);
        }
        let anchor = focus
            .as_ref()
            .and_then(|f| f.caret_rect)
            .or_else(foreground::caret_rect)
            .map(corner)
            .unwrap_or(point);
        // Some providers trim the UIA value. As in v1, retry via copy, but never
        // accept a triple-space draft unless one of the reads has the signal.
        let clean = |raw: &str| {
            if triple {
                strip_and_verify_triple_space_draft(raw).map(str::to_owned)
            } else {
                Some(raw.trim().to_owned()).filter(|v| !v.is_empty())
            }
        };
        let text = if let Some(text) = focus
            .as_ref()
            .and_then(|f| f.value.as_deref())
            .and_then(clean)
        {
            text
        } else {
            log.method = Extract::Clipboard;
            let token = cancel.clone();
            let raw = clipboard::extract_input_via_copy(hwnd, move || token.is_cancelled())
                .map_err(
                    |e| match CommitError::clipboard(e.kind(), cancel.is_cancelled()) {
                        CommitError::Cancelled => ReadSkip::Cancelled,
                        CommitError::FocusChanged => ReadSkip::FocusChanged,
                        CommitError::PasteFailed => ReadSkip::CopyFailed,
                        other => ReadSkip::Clipboard(other),
                    },
                )?;
            clean(&raw).ok_or(if triple {
                ReadSkip::MissingSignal
            } else {
                ReadSkip::Empty
            })?
        };
        if text.len() > 65536 {
            return Err(ReadSkip::TooLong);
        }
        if should_abort_ide_code_buffer(&fg.process_name, &text) {
            return Err(ReadSkip::CodeBuffer);
        }
        log.record(Stage::Translating);
        Ok(Self { hwnd, anchor, text })
    }

    fn verify_commit(
        &self,
        cancelled: bool,
        partial: bool,
        translated: &str,
        hwnd: isize,
        focus: impl FnOnce() -> io::Result<FocusedElement>,
    ) -> Result<(), CommitError> {
        if cancelled {
            return Err(CommitError::Cancelled);
        }
        if partial || translated.trim().is_empty() {
            return Err(CommitError::EmptyResult);
        }
        if hwnd != self.hwnd {
            return Err(CommitError::FocusChanged);
        }
        // Physical input already cancels the token. Only explicit unsafe UIA
        // evidence vetoes the commit, never a timeout, class change or normalized value.
        if focus().is_ok_and(|f| f.editable_hint() == Some(false) || integrated_terminal(&f)) {
            return Err(CommitError::UnsafeTarget);
        }
        Ok(())
    }
    fn commit(
        self,
        result: TranslationResult,
        cancel: CancellationToken,
    ) -> Result<(), CommitError> {
        self.verify_commit(
            cancel.is_cancelled(),
            result.partial,
            &result.translated_text,
            foreground::snapshot().hwnd,
            || uia::focused_element_with(uia::UiaQueryMask::Commit),
        )?;
        // The UIA probe can take 350 ms. Recheck before staging and inside the clipboard STA.
        if cancel.is_cancelled() {
            return Err(CommitError::Cancelled);
        }
        if foreground::snapshot().hwnd != self.hwnd {
            return Err(CommitError::FocusChanged);
        }
        let token = cancel.clone();
        clipboard::safe_input_replace(
            &result.translated_text,
            self.hwnd,
            clipboard::DEFAULT_SETTLE_MS,
            move || token.is_cancelled(),
        )
        .map_err(|e| CommitError::clipboard(e.kind(), cancel.is_cancelled()))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn commit_policy_only_rejects_explicit_unsafe_focus() {
        let d = Draft {
            hwnd: 7,
            anchor: PhysicalPoint { x: 0, y: 0 },
            text: "original".into(),
        };
        let check = |focus| d.verify_commit(false, false, "ok", 7, || focus);
        assert_eq!(check(Err(io::ErrorKind::TimedOut.into())), Ok(()));
        let custom = FocusedElement {
            is_enabled: true,
            class_name: "DifferentPane".into(),
            value: Some("normalized".into()),
            ..Default::default()
        };
        assert_eq!(check(Ok(custom.clone())), Ok(()));
        for f in [
            FocusedElement {
                is_password: true,
                ..custom.clone()
            },
            FocusedElement {
                is_enabled: false,
                ..custom.clone()
            },
            FocusedElement {
                is_read_only: true,
                ..custom.clone()
            },
            FocusedElement {
                is_non_text_control: true,
                ..custom.clone()
            },
            FocusedElement {
                class_name: "xterm".into(),
                ..custom
            },
        ] {
            assert_eq!(check(Ok(f)), Err(CommitError::UnsafeTarget));
        }
        for (cancelled, partial, text, hwnd, why) in [
            (true, false, "ok", 7, CommitError::Cancelled),
            (false, true, "part", 7, CommitError::EmptyResult),
            (false, false, "  ", 7, CommitError::EmptyResult),
            (false, false, "ok", 8, CommitError::FocusChanged),
        ] {
            assert_eq!(
                d.verify_commit(cancelled, partial, text, hwnd, || panic!(
                    "must not query UIA"
                )),
                Err(why)
            );
        }
    }

    #[test]
    fn error_pill_has_safe_reason_and_expires() {
        for (kind, expected) in [
            (io::ErrorKind::WouldBlock, CommitError::ClipboardBusy),
            (io::ErrorKind::Interrupted, CommitError::Interrupted),
            (io::ErrorKind::Unsupported, CommitError::ClipboardExotic),
            (io::ErrorKind::PermissionDenied, CommitError::FocusChanged),
            (io::ErrorKind::Other, CommitError::PasteFailed),
        ] {
            assert_eq!(CommitError::clipboard(kind, false), expected);
        }
        assert_eq!(
            CommitError::clipboard(io::ErrorKind::Interrupted, true),
            CommitError::Cancelled
        );
        for (hint, expected) in [
            (CommitError::ClipboardBusy.hint(), "剪贴板占用"),
            (CommitError::Interrupted.hint(), "操作被中断"),
            (CommitError::FocusChanged.hint(), "焦点已变"),
            (translation_hint(ErrorCode::Timeout), "请求超时"),
            (translation_hint(ErrorCode::ProviderCooling), "通道冷却中"),
            (translation_hint(ErrorCode::AuthDenied), "认证失败"),
            (translation_hint(ErrorCode::Internal), "通道异常"),
        ] {
            let pill = input_pill(
                PhysicalPoint { x: 0, y: 0 },
                InputPillMode::Error,
                Some(hint),
            );
            assert!(
                matches!(pill, Overlay::ShowInputPill { key_hint: Some(s), auto_dismiss_ms: Some(3200), .. } if s == expected)
            );
        }
    }

    #[test]
    fn escape_cancels_card_generation_but_not_quick_or_pin() {
        let mut runs = SurfaceRuns::default();
        let quick = CancellationToken::new();
        runs.active
            .insert(QuickTranslate, ("q".into(), quick.clone()));
        for pinned in [false, true] {
            let token = CancellationToken::new();
            runs.active
                .insert(ResultCard, ("card".into(), token.clone()));
            runs.recognizing.insert(ResultCard);
            let mut bumped = false;
            let (hide, run) = escape_card(&mut runs, pinned, true, || bumped = true);
            assert_eq!(hide, !pinned);
            assert_eq!(run.as_deref(), Some("card"));
            assert!(bumped && token.is_cancelled());
            assert!(!runs.active.contains_key(&ResultCard));
            assert!(!quick.is_cancelled());
        }
        let translation = CancellationToken::new();
        runs.active
            .insert(ResultCard, ("translate".into(), translation.clone()));
        assert_eq!(
            escape_card(&mut runs, false, true, || panic!("no OCR")),
            (true, Some("translate".into()))
        );
        assert!(translation.is_cancelled());
        runs.recognizing.extend([QuickTranslate, ResultCard]);
        assert_eq!(
            escape_card(&mut runs, false, false, || panic!("shared worker")),
            (false, None)
        );
        assert!(runs.recognizing.contains(&QuickTranslate));
    }
}
