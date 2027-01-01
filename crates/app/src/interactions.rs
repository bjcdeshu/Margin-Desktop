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

const VK_ESCAPE: u32 = 0x1b;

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
            let focus = uia::focused_element().ok();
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
    fn pill(&self, anchor: PhysicalPoint, mode: InputPillMode) {
        let auto_dismiss_ms = (mode == InputPillMode::Done).then_some(2400);
        // NativeOverlay supplies the localized text/key pair and exact 26-DIP layout per mode.
        let _ = self.overlay.send(Overlay::ShowInputPill {
            anchor,
            mode,
            text: String::new(),
            key_hint: None,
            auto_dismiss_ms,
        });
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
        self.tasks.spawn_blocking(move || {
            // Give the editor one message cycle for the final key-up/IME commit.
            thread::sleep(Duration::from_millis(35));
            let Some(draft) = Draft::read(&fg, triple, witness, point, &token) else {
                return;
            };
            bus.post(move |h| {
                if !token.is_cancelled() && foreground::snapshot().hwnd == draft.hwnd {
                    h.translate_input(draft, token);
                }
            });
        });
    }
    fn translate_input(&self, draft: Draft, token: CancellationToken) {
        let anchor = draft.anchor;
        self.pill(anchor, InputPillMode::Translating);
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
                        h.pill(anchor, InputPillMode::Failover);
                    }
                });
            }
        });
        self.tasks.spawn(async move {
            let result = engine.translate(r, token.clone(), Some(delta)).await;
            if token.is_cancelled() {
                return;
            }
            let mut ok = false;
            if let Ok(t) = result {
                if t.failover_from.is_some() {
                    let cancel = token.clone();
                    bus.post(move |h| {
                        if !cancel.is_cancelled() {
                            h.pill(anchor, InputPillMode::Failover);
                        }
                    });
                }
                let cancel = token.clone();
                ok = tokio::task::spawn_blocking(move || draft.commit(t, cancel))
                    .await
                    .unwrap_or(false);
            }
            bus.post(move |h| {
                if !token.is_cancelled() {
                    h.pill(
                        anchor,
                        if ok {
                            InputPillMode::Done
                        } else {
                            InputPillMode::Error
                        },
                    );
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
    focus_class: Option<String>,
    original: Option<String>,
}
impl Draft {
    fn read(
        fg: &Foreground,
        triple: bool,
        witness: bool,
        point: PhysicalPoint,
        cancel: &CancellationToken,
    ) -> Option<Self> {
        let hwnd = fg.hwnd;
        if cancel.is_cancelled() || foreground::snapshot().hwnd != hwnd {
            return None;
        }
        let focus = uia::focused_element().ok();
        let context = ForegroundContext {
            hwnd,
            window_class: fg.class_name.clone(),
            password_field: focus.as_ref().is_some_and(|f| f.is_password),
            integrated_terminal: focus.as_ref().is_some_and(integrated_terminal),
            ..Default::default()
        };
        if !context.editable(focus.as_ref().map(|f| f.is_editable), witness)
            || cancel.is_cancelled()
        {
            return None;
        }
        let anchor = focus
            .as_ref()
            .and_then(|f| f.caret_rect)
            .or_else(foreground::caret_rect)
            .map(corner)
            .unwrap_or(point);
        let focus_class = focus.as_ref().map(|f| f.class_name.clone());
        let original = focus.and_then(|f| f.value).filter(|v| !v.is_empty());
        let raw = original.clone().or_else(|| {
            let cancel = cancel.clone();
            clipboard::extract_input_via_copy(hwnd, move || cancel.is_cancelled()).ok()
        })?;
        let text = if triple {
            strip_and_verify_triple_space_draft(&raw)?
        } else {
            raw.trim()
        };
        if text.is_empty()
            || text.len() > 65536
            || should_abort_ide_code_buffer(&fg.process_name, text)
        {
            return None;
        }
        Some(Self {
            hwnd,
            anchor,
            text: text.into(),
            focus_class,
            original,
        })
    }
    fn commit(self, result: TranslationResult, cancel: CancellationToken) -> bool {
        if cancel.is_cancelled()
            || result.partial
            || result.translated_text.trim().is_empty()
            || foreground::snapshot().hwnd != self.hwnd
        {
            return false;
        }
        // A tab or edit control can change without changing the enclosing HWND.
        match uia::focused_element() {
            Ok(f)
                if f.is_password
                    || !f.is_editable
                    || integrated_terminal(&f)
                    || self
                        .focus_class
                        .as_ref()
                        .is_some_and(|c| *c != f.class_name)
                    || (self.original.is_some() && self.original != f.value) =>
            {
                return false
            }
            Err(_) if self.focus_class.is_some() => return false,
            _ => (),
        }
        !cancel.is_cancelled()
            && foreground::snapshot().hwnd == self.hwnd
            && clipboard::safe_input_replace(
                &result.translated_text,
                self.hwnd,
                clipboard::DEFAULT_SETTLE_MS,
                move || cancel.is_cancelled(),
            )
            .is_ok()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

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
