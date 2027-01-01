use super::*;
use base64::{engine::general_purpose::STANDARD, Engine};
use clipboard::ClipboardContent;
use margin_core::{redact_error, resolve_provider_for_scene};

fn ocr_scene(text: &str, opted_in: bool, can_vision: bool) -> Option<Scene> {
    if !text.trim().is_empty() {
        Some(Scene::RegionOcr)
    } else if opted_in && can_vision {
        Some(Scene::Vision)
    } else {
        None
    }
}

pub(super) fn auto_target(target: &str) -> bool {
    target.trim().is_empty() || target.trim().eq_ignore_ascii_case("auto")
}

pub(super) fn resolve_target(r: &mut TranslationRequest) {
    if auto_target(&r.target_lang) {
        // Empty (image-only Vision) has no language evidence and uses the primary target.
        r.target_lang = margin_core::resolve_bidirectional_target(&r.source_text, "zh-CN", "en");
    }
}

fn build_request(
    settings: &DesktopSettings,
    scene: Scene,
    source_text: String,
) -> TranslationRequest {
    TranslationRequest {
        run_id: image_store::token(),
        scene,
        action: TranslationAction::Translate,
        source_text,
        source_lang: settings.source_lang.clone(),
        target_lang: settings.target_lang.clone(),
        explicit_provider_id: None,
        image_png_base64: None,
        prefer_stream: true,
        bypass_cache: false,
        deadline_ms: None,
    }
}

impl Host {
    pub(super) fn request(&self, scene: Scene, source_text: String) -> TranslationRequest {
        build_request(&self.settings, scene, source_text)
    }
    fn can_vision(&self) -> bool {
        resolve_provider_for_scene(&self.settings, Scene::Vision, None).is_ok_and(|p| {
            margin_engine::pool::fallback_chain(&self.settings, p, Scene::Vision)
                .iter()
                .any(|p| {
                    p.supports_vision
                        && matches!(
                            p.protocol,
                            WireProtocol::OpenaiChat | WireProtocol::AnthropicMessages
                        )
                })
        })
    }
    pub(super) fn cancel(&mut self, id: SurfaceId) {
        self.runs.cancel(id, || self.ocr.cancel());
    }
    fn begin(&mut self, id: SurfaceId, run_id: &str) -> CancellationToken {
        self.cancel(id);
        let token = CancellationToken::new();
        self.runs.active.insert(id, (run_id.into(), token.clone()));
        token
    }
    pub(super) fn failed(&self, id: SurfaceId, run_id: String, e: MarginError) {
        self.push(
            id,
            Out::ResultRunFailed {
                run_id,
                code: e.code,
                message: redact_error(&e.message),
                can_vision: self.can_vision(),
                retryable: e.retryable,
            },
        );
    }
    fn started(&self, r: &TranslationRequest, image: Option<&Image>, ocr_badge: Option<String>) {
        self.push(
            ResultCard,
            Out::ResultRunStarted {
                run_id: r.run_id.clone(),
                scene: r.scene,
                action: r.action,
                source_text: r.source_text.clone(),
                target_lang: r.target_lang.clone(),
                ocr_badge,
                image_token: image.map(|i| i.token.clone()),
                image_data_url: image.map(|i| i.preview.clone()),
                image_width: image.map(|i| i.width),
                image_height: image.map(|i| i.height),
                can_vision: self.can_vision(),
            },
        );
    }
    pub(super) fn select_card(
        &mut self,
        text: String,
        rect: PhysicalRect,
        action: TranslationAction,
    ) {
        self.show(ResultCard, Some(rect));
        self.images.clear(ResultCard);
        let mut r = self.request(Scene::Selection, text);
        r.action = action;
        self.started(&r, None, None);
        self.translate(ResultCard, r, None);
    }
    pub(super) fn handoff(&mut self, data: Handoff) {
        self.show(ResultCard, None);
        self.cancel(ResultCard);
        self.images.clear(ResultCard);
        let mut r = self.request(Scene::Launcher, data.source);
        r.target_lang = data.target_lang;
        resolve_target(&mut r);
        self.started(&r, None, None);
        if data.partial {
            self.translate(ResultCard, r, None);
        } else {
            self.push(
                ResultCard,
                Out::ResultRunCompleted {
                    run_id: r.run_id,
                    resolved_target_lang: Some(r.target_lang),
                    translated_text: data.translated,
                    provider_label: data.route,
                    elapsed_ms: 0,
                    cached: false,
                    failover_from: None,
                    fallback_note: None,
                },
            );
        }
    }
    pub(super) fn translate(
        &mut self,
        id: SurfaceId,
        mut r: TranslationRequest,
        image_token: Option<String>,
    ) {
        resolve_target(&mut r);
        let cancel = self.begin(id, &r.run_id);
        let png = if r.scene == Scene::Vision {
            let Some(image) = image_token
                .as_deref()
                .and_then(|key| self.images.get(id, key))
            else {
                self.cancel(id);
                self.failed(
                    id,
                    r.run_id,
                    MarginError::new(ErrorCode::VisionUnsupported, "图片已失效，请重新附加。"),
                );
                return;
            };
            Some(image.png.clone())
        } else {
            None
        };
        let engine = self.engine.clone();
        let bus = self.bus.clone();
        let events = bus.clone();
        let stream = cancel.clone();
        let callback = Arc::new(move |d: TranslationDelta| {
            let token = stream.clone();
            events.post(move |h| {
                if !token.is_cancelled() {
                    h.push(
                        id,
                        Out::ResultRunDelta {
                            run_id: d.run_id,
                            accumulated_text: d.accumulated_text,
                            provider_label: d.provider_label,
                            failover_from: d.failover_from,
                        },
                    );
                }
            });
        });
        self.tasks.spawn(async move {
            if let Some(bytes) = png {
                r.image_png_base64 = Some(STANDARD.encode(bytes));
            }
            let run_id = r.run_id.clone();
            let resolved_target = r.target_lang.clone();
            let result = engine.translate(r, cancel.clone(), Some(callback)).await;
            bus.post(move |h| {
                if cancel.is_cancelled() {
                    return;
                }
                h.runs.active.remove(&id);
                match result {
                    Ok(t) => h.push(
                        id,
                        Out::ResultRunCompleted {
                            run_id,
                            resolved_target_lang: Some(resolved_target),
                            translated_text: t.translated_text,
                            provider_label: t.provider_label,
                            elapsed_ms: t.elapsed_ms,
                            cached: t.cached,
                            failover_from: t.failover_from,
                            fallback_note: t.fallback_note.map(|s| redact_error(&s)),
                        },
                    ),
                    Err(e) => h.failed(id, run_id, e),
                }
                h.changed();
            });
        });
    }
    fn quick_snapshot(&self, text: String, image: Option<&Image>, ocr_badge: Option<String>) {
        // Quick's autoTrigger sends exactly one RunTranslate back, with its own run id.
        let auto_trigger = !text.trim().is_empty();
        self.push(
            QuickTranslate,
            Out::QuickInitSnapshot {
                text,
                target_lang: self.settings.target_lang.clone(),
                image_token: image.map(|i| i.token.clone()),
                image_data_url: image.map(|i| i.preview.clone()),
                image_width: image.map(|i| i.width),
                image_height: image.map(|i| i.height),
                ocr_badge,
                auto_trigger,
                can_vision: self.can_vision(),
            },
        );
    }
    pub(super) fn quick(&mut self, explicit: Option<String>) {
        self.show(QuickTranslate, None);
        self.cancel(QuickTranslate);
        let seq = unsafe { GetClipboardSequenceNumber() };
        if explicit.is_some()
            || !self.settings.desktop.smart_clipboard_enabled
            || !self.clipboard_seq.should_read(seq)
        {
            self.quick_snapshot(explicit.unwrap_or_default(), None, None);
            return;
        }
        let bus = self.bus.clone();
        let token = self.begin(QuickTranslate, "clipboard");
        self.tasks.spawn_blocking(move || {
            let content = clipboard::read_clipboard_text_or_png();
            bus.post(move |h| {
                if token.is_cancelled() {
                    return;
                }
                h.runs.active.remove(&QuickTranslate);
                if content.is_ok() {
                    h.clipboard_seq = ClipboardSequence(seq);
                }
                match content {
                    Ok(ClipboardContent::Png(bytes)) => h.attach(QuickTranslate, bytes),
                    Ok(ClipboardContent::Text(text)) => h.quick_snapshot(text, None, None),
                    _ => h.quick_snapshot(String::new(), None, None),
                }
            });
        });
    }
    pub(super) fn attach(&mut self, id: SurfaceId, bytes: Vec<u8>) {
        let request = self.request(Scene::RegionOcr, String::new());
        let token = self.begin(id, &request.run_id);
        self.runs.recognizing.insert(id);
        if id == ResultCard {
            self.started(&request, None, Some("本地识别中…".into()));
        }
        self.images.clear(id);
        let bus = self.bus.clone();
        let opted_in = self.settings.desktop.auto_vision_on_empty_ocr;
        let decoding = self.decoding.clone();
        self.tasks.spawn(async move {
            // Serialize large decoded frames across surfaces and drop superseded jobs before decoding.
            let permit = tokio::select! {
                _ = token.cancelled() => return,
                p = decoding.acquire_owned() => p,
            };
            let image = tokio::task::spawn_blocking(move || {
                let _permit = permit;
                Image::decode(id, bytes)
            })
            .await
            .unwrap_or_default();
            bus.post(move |h| {
                if !token.is_cancelled() {
                    h.recognize(id, request, image, token, opted_in);
                }
            });
        });
    }
    fn recognize(
        &mut self,
        id: SurfaceId,
        request: TranslationRequest,
        image: Option<Image>,
        token: CancellationToken,
        opted_in: bool,
    ) {
        let Some(image) = image.filter(|i| self.images.insert(i.clone())) else {
            self.cancel(id);
            let message = "无法读取图片，请使用较小的 PNG 图片。";
            if id == QuickTranslate {
                self.quick_snapshot(String::new(), None, None);
                self.toast(id, message);
            } else {
                self.failed(
                    id,
                    request.run_id,
                    MarginError::new(ErrorCode::OcrUnavailable, message),
                );
            }
            return;
        };
        if id == ResultCard {
            self.started(&request, Some(&image), Some("本地识别中…".into()));
        }
        let ocr = self.ocr.clone();
        let bus = self.bus.clone();
        self.tasks.spawn_blocking(move || {
            if token.is_cancelled() {
                return;
            }
            let output = ocr.recognize_png(&image.png).ok();
            bus.post(move |h| {
                if token.is_cancelled() {
                    return;
                }
                h.runs.recognizing.remove(&id);
                h.runs.active.remove(&id);
                h.ocr_result(id, request, image, output, opted_in);
                h.changed();
            });
        });
    }
    fn ocr_result(
        &mut self,
        id: SurfaceId,
        mut r: TranslationRequest,
        image: Image,
        output: Option<margin_ocr_win::OcrOutput>,
        opted_in: bool,
    ) {
        let badge = output
            .as_ref()
            .map(|o| format!("{} · {} ms", o.engine_label, o.elapsed_ms));
        r.source_text = output.map(|o| o.text.trim().to_owned()).unwrap_or_default();
        if id == QuickTranslate {
            self.quick_snapshot(r.source_text, Some(&image), badge);
            return;
        }
        let scene = ocr_scene(
            &r.source_text,
            opted_in && self.settings.desktop.auto_vision_on_empty_ocr,
            self.can_vision(),
        );
        r.scene = scene.unwrap_or(Scene::RegionOcr);
        self.started(&r, Some(&image), badge);
        if scene.is_none() {
            self.failed(
                id,
                r.run_id,
                MarginError::new(
                    ErrorCode::OcrUnavailable,
                    "未识别到清晰文字；点击下方「视觉精翻」可将截图交由视觉大模型识别",
                ),
            );
        } else {
            self.translate(id, r, Some(image.token));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn input_requests_prefer_streaming_but_keep_input_language_policy() {
        let settings = margin_core::default_desktop_settings();
        let r = build_request(&settings, Scene::Input, "hello".into());
        assert!(r.prefer_stream);
        assert_eq!(r.scene, Scene::Input);
    }
    #[test]
    fn resolve_auto_for_every_text_scene_and_image_only_vision() {
        let settings = margin_core::default_desktop_settings();
        for scene in [
            Scene::QuickWindow,
            Scene::Selection,
            Scene::Launcher,
            Scene::RegionOcr,
            Scene::Vision,
        ] {
            for (text, target, expected) in [
                ("你好", " Auto ", "en"),
                ("hello", "AUTO", "zh-CN"),
                ("你好", "  ", "en"),
                ("", "auto", "zh-CN"),
                ("hello", "fr", "fr"),
            ] {
                let mut r = build_request(&settings, scene, text.into());
                r.target_lang = target.into();
                resolve_target(&mut r);
                assert_eq!(r.target_lang, expected);
            }
        }
    }
    #[test]
    fn quick_ignores_pre_start_and_unavailable_clipboards() {
        let mut seq = ClipboardSequence(42);
        assert!(!seq.should_read(42));
        assert!(!seq.should_read(0));
        assert!(seq.should_read(43));
        let mut unknown = ClipboardSequence(0);
        assert!(!unknown.should_read(99));
        assert!(unknown.should_read(100));
    }
    #[test]
    fn local_ocr_never_uploads_without_opt_in_and_capability() {
        assert_eq!(
            ocr_scene(
                "  ",
                DesktopPreferences::default().auto_vision_on_empty_ocr,
                true
            ),
            None
        );
        assert_eq!(ocr_scene("", true, false), None);
        assert_eq!(ocr_scene("", true, true), Some(Scene::Vision));
        assert_eq!(ocr_scene("hello", true, true), Some(Scene::RegionOcr));
    }
}
