use super::*;
use base64::{engine::general_purpose::STANDARD, Engine};
use margin_core::{importer::plan_import, preview_import, redact_error};
use margin_protocols::native_messaging::NativeHostRequest;

fn delete_term(entries: &mut Vec<GlossaryEntry>, k: &str, domain: Option<&str>) {
    // Omitted domain identifies the global entry, never a wildcard.
    entries.retain(|e| e.k != k || e.domain.as_deref() != domain);
}

fn patch_settings(s: &mut DesktopSettings, patch: DesktopSettingsPatch) {
    macro_rules! apply {
        ($dest:expr, $($key:ident),*) => {
            $(if let Some(value) = patch.$key { $dest.$key = value; })*
        };
    }
    apply!(s, ui_color_mode, target_lang, routing);
    apply!(
        s.desktop,
        browser_auto_yield,
        suppress_triple_space_in_sensitive_apps,
        smart_clipboard_enabled,
        auto_vision_on_empty_ocr,
        paused_hooks,
        start_with_windows,
        ocr_idle_unload_secs,
        webview_idle_dispose_secs,
        hotkeys
    );
    if let Some(value) = patch.desktop_style_guide {
        s.desktop.desktop_style_guide = value.filter(|s| !s.trim().is_empty());
    }
}

impl Host {
    pub(super) fn ui_event(&mut self, event: UiEvent) {
        match event {
            UiEvent::Tray(action) => match action {
                TrayAction::Quick => self.quick(None),
                TrayAction::Region => self.region(),
                TrayAction::Settings => self.studio(None),
                TrayAction::Quit => self.quit(),
                TrayAction::TogglePause => self.toggle(),
            },
            UiEvent::Message(id, msg) => {
                if self.visible.contains(&id) {
                    self.message(id, *msg);
                }
            }
            UiEvent::Closed(id) => {
                self.visible.remove(&id);
                self.cancel(id);
                if id == Studio {
                    self.pending_import = None;
                }
                self.changed();
            }
            // Avoid feeding a failed script evaluation back to the same controller.
            UiEvent::Error(id, _) => {
                self.cancel(id);
            }
        }
    }
    pub(super) fn toggle(&mut self) {
        let mut next = self.settings.clone();
        next.desktop.paused_hooks = !next.desktop.paused_hooks;
        let _ = self.commit(next);
    }
    fn commit(&mut self, next: DesktopSettings) -> Result<(), String> {
        self.commit_settings(next, None)
    }
    fn commit_settings(
        &mut self,
        next: DesktopSettings,
        import: Option<&HashSet<String>>,
    ) -> Result<(), String> {
        let prev = &self.settings.desktop;
        let d = &next.desktop;
        let reload = d.hotkeys != prev.hotkeys || d.browser_auto_yield != prev.browser_auto_yield;
        let autorun = self.plugin.is_none() && d.start_with_windows != prev.start_with_windows;
        let saved = match import {
            Some(replaced) => self.store.save_import(&next, replaced),
            None => self.store.save(&next),
        };
        if saved.is_err() {
            self.toast(Studio, "保存设置失败");
            return Err("保存设置失败".into());
        }
        if autorun
            && std::env::current_exe()
                .and_then(|exe| ipc::set_autostart(&exe, d.start_with_windows, false))
                .is_err()
        {
            let _ = self.store.save(&self.settings);
            self.toast(Studio, "无法更新开机启动设置");
            return Err("无法更新开机启动设置".into());
        }
        if d.ocr_idle_unload_secs != prev.ocr_idle_unload_secs {
            self.ocr = Arc::new(OcrWorker::new(d.ocr_idle_unload_secs));
        }
        if reload
            && self
                .hooks
                .update_hotkeys(d.hotkeys.clone(), d.browser_auto_yield)
                .is_err()
        {
            self.toast(Studio, "快捷键更新失败，请重启 Margin Desktop");
        }
        self.cancel_input();
        self.selection_cancel.cancel();
        self.selection = None;
        let _ = self.overlay.send(Overlay::HideToolbar);
        self.triple = TripleSpaceFsm::new(next.input.triple_space_window_ms.into());
        // A ticket authorizes only the settings diff the user actually previewed.
        self.pending_import = None;
        self.engine.update_settings(next.clone());
        self.settings = next;
        let _ = self.apply_idle_timeouts();
        if reload {
            self.notify_hotkeys();
        }
        self.apply_theme(dark_mode(self.settings.ui_color_mode));
        self.changed();
        Ok(())
    }
    fn apply_config(
        &mut self,
        raw: &str,
        preserve: bool,
        allow_change: bool,
    ) -> Result<SyncPreviewDiff, String> {
        let plan = plan_import(&self.settings, raw, preserve, allow_change)
            .map_err(|e| redact_error(&e.message))?;
        let mut next = plan.settings;
        next.desktop.last_sync_at_utc = Some(chrono::Utc::now().to_rfc3339());
        next.desktop.last_sync_web_version =
            serde_json::from_str::<Value>(raw).ok().and_then(|v| {
                v.get("webVersion")
                    .or_else(|| v.get("version"))?
                    .as_str()
                    .filter(|v| {
                        v.len() <= 32
                            && v.chars()
                                .all(|c| c.is_ascii_digit() || matches!(c, '.' | 'v' | '-'))
                    })
                    .map(str::to_owned)
            });
        self.commit_settings(next, Some(&plan.replaced_credentials))?;
        Ok(plan.diff)
    }
    pub(super) fn chrome(&mut self, message: Value) -> Value {
        let request = serde_json::from_value::<NativeHostRequest>(message);
        let (payload, apply) = match request {
            Ok(NativeHostRequest::Ping) => {
                return json!({"ok":true,"result":{"version":DESKTOP_VERSION,"schemaVersion":CONFIG_SCHEMA_VERSION}})
            }
            Ok(NativeHostRequest::PreviewSync { payload }) => (payload, false),
            Ok(NativeHostRequest::ApplySync { payload }) => (payload, true),
            Err(_) => return json!({"ok":false,"error":"未知同步请求"}),
        };
        let raw = match payload {
            Value::String(raw) => raw,
            v => v.to_string(),
        };
        let result = preview_import(&self.settings, &raw)
            .map_err(|e| redact_error(&e.message))
            .and_then(|diff| {
                if !apply {
                    return Ok(diff);
                }
                // Chrome cannot consent to moving existing credentials to a different endpoint.
                if diff.has_secrets || !diff.endpoint_change_warnings.is_empty() {
                    return Err("涉及凭据或通道地址变更，请在 Margin Studio 中预览并确认。".into());
                }
                self.apply_config(&raw, true, false)
            });
        match result {
            Ok(diff) => json!({"ok":true,"result":diff}),
            Err(error) => json!({"ok":false,"error":error}),
        }
    }
    fn message(&mut self, id: SurfaceId, msg: WebToHostMessage) {
        use WebToHostMessage::*;
        match msg {
            UiReady { .. } => {
                // A newly created controller starts unpinned; a warm hide/show retains its pin.
                if id == ResultCard {
                    self.card_pinned = false;
                }
                self.theme(id);
                self.changed();
            }
            CopyText { text } => {
                let bus = self.bus.clone();
                self.tasks.spawn_blocking(move || {
                    let copied = clipboard::copy_text(&text).is_ok();
                    let sequence = unsafe { GetClipboardSequenceNumber() };
                    bus.post(move |h| {
                        if copied {
                            h.clipboard_seq = ClipboardSequence(sequence)
                        } else {
                            h.toast(id, "无法写入剪贴板")
                        }
                    });
                });
            }
            CloseSurface { surface } => {
                if id == surface {
                    let _ = self.ui.send(UiCommand::Hide(id));
                }
            }
            TogglePin {
                surface: ResultCard,
                pinned,
            } if id == ResultCard => {
                self.card_pinned = pinned;
            }
            // Shell owns the native HWND and validates the originating surface. It also
            // converts a successful native file dialog into PreviewImportJson below.
            MinimizeSurface { .. }
            | StartDragSurface { .. }
            | TogglePin { .. }
            | PickImportFile => (),
            RunTranslate {
                run_id,
                scene,
                action,
                text,
                source_lang,
                target_lang,
                image_token,
                use_vision,
                bypass_cache,
            } => {
                if id == Studio {
                    return;
                }
                let scene = if use_vision {
                    Scene::Vision
                } else if id == QuickTranslate {
                    Scene::QuickWindow
                } else if matches!(scene, Scene::Selection | Scene::RegionOcr | Scene::Launcher) {
                    scene
                } else {
                    Scene::Selection
                };
                let request = TranslationRequest {
                    run_id,
                    scene,
                    action,
                    source_text: text,
                    source_lang,
                    target_lang,
                    explicit_provider_id: None,
                    image_png_base64: None,
                    prefer_stream: true,
                    bypass_cache,
                    deadline_ms: None,
                };
                self.translate(id, request, image_token);
            }
            CancelRun { run_id } => {
                if self
                    .runs
                    .active
                    .get(&id)
                    .is_some_and(|(key, _)| key == &run_id)
                {
                    self.cancel(id);
                }
            }
            PasteImageBase64 {
                surface,
                data_base64,
            } => {
                if id == surface && id == QuickTranslate {
                    let raw = data_base64
                        .strip_prefix("data:image/png;base64,")
                        .unwrap_or(&data_base64);
                    let bytes = (raw.len() <= image_store::MAX_BYTES * 4 / 3)
                        .then(|| STANDARD.decode(raw).ok())
                        .flatten()
                        .unwrap_or_default();
                    self.attach(id, bytes);
                }
            }
            ClearImageAttachment { surface } => {
                if surface == id {
                    if self.runs.recognizing.contains(&id)
                        || self
                            .runs
                            .active
                            .get(&id)
                            .is_some_and(|(key, _)| key == "clipboard")
                    {
                        self.cancel(id);
                    }
                    self.images.clear(id);
                }
            }
            SaveGlossaryTerm { mut entry } => {
                entry.k = entry.k.trim().into();
                if entry.k.is_empty() {
                    self.toast(id, "请输入术语");
                    return;
                }
                let mut next = self.settings.clone();
                if let Some(e) = next.glossary.iter_mut().find(|e| {
                    e.k == entry.k
                        && e.domain == entry.domain
                        && e.case_sensitive == entry.case_sensitive
                }) {
                    *e = entry;
                } else {
                    next.glossary.push(entry);
                }
                if self.commit(next).is_ok() {
                    self.push(
                        id,
                        Out::Toast {
                            level: "ok".into(),
                            message: "已保存术语".into(),
                        },
                    );
                }
            }
            OpenStudio { panel } => self.studio(panel),
            TriggerRegionCapture => self.region(),
            _ if id != Studio => (),
            DeleteGlossaryTerm { k, domain } => {
                let mut next = self.settings.clone();
                delete_term(&mut next.glossary, &k, domain.as_deref());
                let _ = self.commit(next);
            }
            UpdateSettings { patch } => {
                let mut next = self.settings.clone();
                patch_settings(&mut next, patch);
                let _ = self.commit(next);
            }
            UpdateProviderFallback {
                provider_id,
                fallback_provider_id,
                thinking_policy,
                enabled,
            } => {
                let mut next = self.settings.clone();
                if let Some(p) = next.providers.get_mut(&provider_id) {
                    p.fallback_provider_id = fallback_provider_id;
                    if let Some(policy) = thinking_policy {
                        p.thinking_policy = policy;
                    }
                    if let Some(flag) = enabled {
                        p.enabled = flag;
                    }
                    let _ = self.commit(next);
                }
            }
            TestProvider { provider_id } => {
                let engine = self.engine.clone();
                let bus = self.bus.clone();
                self.tasks.spawn(async move {
                    let start = Instant::now();
                    let result = engine.test_provider(&provider_id).await;
                    let latency_ms = start.elapsed().as_millis() as u64;
                    bus.post(move |h| {
                        h.push(
                            Studio,
                            Out::ProviderTestResult {
                                provider_id,
                                ok: result.is_ok(),
                                latency_ms,
                                message: result.map_or_else(
                                    |e| redact_error(&e.message),
                                    |_| "连接成功".into(),
                                ),
                            },
                        );
                        h.changed();
                    });
                });
            }
            PreviewImportJson { raw_json } => {
                self.pending_import = None;
                match preview_import(&self.settings, &raw_json) {
                    Ok(diff) => {
                        // The wire field is a single-use ticket, never the secret-bearing document.
                        let ticket = image_store::token();
                        self.pending_import = Some((ticket.clone(), raw_json));
                        self.push(
                            Studio,
                            Out::ImportPreviewReady {
                                diff,
                                raw_json: ticket,
                            },
                        );
                    }
                    Err(e) => self.push(
                        Studio,
                        Out::ImportApplied {
                            ok: false,
                            message: redact_error(&e.message),
                        },
                    ),
                }
            }
            ConfirmImportJson {
                raw_json,
                preserve_credentials,
                allow_endpoint_change,
            } => {
                let result = match self.pending_import.take() {
                    Some((ticket, raw)) if raw_json == ticket => {
                        self.apply_config(&raw, preserve_credentials, allow_endpoint_change)
                    }
                    _ => Err("预览已失效，请重新预览。".into()),
                };
                self.push(
                    Studio,
                    Out::ImportApplied {
                        ok: result.is_ok(),
                        message: result.map_or_else(|e| e, |_| "已应用配置".into()),
                    },
                );
            }
            ClearCache => {
                self.engine.clear_cache();
                self.changed();
                self.push(
                    Studio,
                    Out::Toast {
                        level: "ok".into(),
                        message: "已清空翻译缓存".into(),
                    },
                );
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn glossary_delete_is_scoped_including_global_terms() {
        let mut entries: Vec<GlossaryEntry> = serde_json::from_value(json!([
            {"k":"SDK"}, {"k":"SDK","domain":"a.test"}, {"k":"SDK","domain":"b.test"},
            {"k":"API","domain":"a.test"}
        ]))
        .unwrap();
        delete_term(&mut entries, "SDK", Some("a.test"));
        assert_eq!(entries.len(), 3);
        assert_eq!(entries[0].domain, None);
        delete_term(&mut entries, "SDK", None);
        assert_eq!(entries.len(), 2);
        assert_eq!(entries[0].domain.as_deref(), Some("b.test"));
        assert_eq!(entries[1].k, "API");
    }
    #[test]
    fn style_guide_empty_string_clears_and_omission_preserves() {
        let mut s = margin_core::default_desktop_settings();
        let mut apply = |v: Value| {
            patch_settings(&mut s, serde_json::from_value(v).unwrap());
            s.desktop.desktop_style_guide.clone()
        };
        assert_eq!(
            apply(json!({"desktopStyleGuide":"tone"})).as_deref(),
            Some("tone")
        );
        assert_eq!(apply(json!({})).as_deref(), Some("tone"));
        assert_eq!(apply(json!({"desktopStyleGuide":"  \t "})), None);
    }
}
