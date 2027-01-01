//! The dispatcher is the sole JSON-RPC writer. Query ids are not RPC ids; either
//! may be a string or a number. Only validated, complete responses get a cache TTL.
use super::*;
use margin_protocols::{
    pipe_ipc::MAX_LINE_BYTES,
    winshun::{self as rpc, Method, QueryPlan},
};
use std::io::{BufRead, Read};

pub(super) struct Bridge {
    out: std::fs::File,
    queries: HashMap<Value, Pending>,
    last: Option<Handoff>,
}
struct Pending {
    id: Value,
    source: String,
    target: String,
    extra: Vec<Value>,
    cancel: CancellationToken,
    last_delta: Option<TranslationDelta>,
    last_sent: Option<Instant>,
}
impl Drop for Bridge {
    fn drop(&mut self) {
        for p in self.queries.values() {
            p.cancel.cancel();
        }
    }
}
impl Bridge {
    pub(super) fn start(bus: Bus) -> io::Result<Self> {
        let (mut input, out) = crate::native_host::streams()?;
        thread::Builder::new()
            .name("margin-winshun".into())
            .spawn(move || {
                loop {
                    let mut line = String::new();
                    match input
                        .by_ref()
                        .take(MAX_LINE_BYTES as u64 + 1)
                        .read_line(&mut line)
                    {
                        Err(_) | Ok(0) => break,
                        Ok(n) if n > MAX_LINE_BYTES => break,
                        Ok(_) => (),
                    }
                    if line.trim().is_empty() {
                        continue;
                    }
                    let start = Instant::now();
                    match rpc::parse_line(&line) {
                        Ok(request) => {
                            let stop = request.method == "shutdown";
                            bus.post(move |h| h.rpc(request, start));
                            if stop {
                                return;
                            }
                        }
                        Err(_) => {
                            bus.post(|h| h.send_rpc(rpc::error(Value::Null, -32700, "Parse error")))
                        }
                    }
                }
                bus.post(Host::quit);
            })?;
        Ok(Self {
            out,
            queries: HashMap::new(),
            last: None,
        })
    }
}
impl Host {
    fn send_rpc(&mut self, msg: Value) {
        if let Some(plugin) = &mut self.plugin {
            if let Err(e) = rpc::write_line(&mut plugin.out, &msg) {
                if e.kind() == io::ErrorKind::InvalidInput {
                    if let Some(id) = msg.get("id") {
                        let _ = rpc::write_line(
                            &mut plugin.out,
                            &rpc::error(id.clone(), -32603, "Response too large"),
                        );
                    }
                } else {
                    self.quit();
                }
            }
        }
    }
    pub(super) fn notify_hotkeys(&mut self) {
        let k = &self.settings.desktop.hotkeys;
        self.send_rpc(rpc::hotkeys(&[
            k.region_translate.clone(),
            k.direct_selection.clone(),
            k.quick_window.clone(),
            k.input_quick_translate.clone(),
        ]));
    }
    fn rpc(&mut self, req: rpc::RpcRequest, start: Instant) {
        let method = req.decode();
        let id = req.id;
        let mut reply = json!({});
        match method {
            Ok(Method::Initialize(_)) => {
                if let Some(id) = id {
                    self.send_rpc(rpc::initialize_result(id));
                }
                self.notify_hotkeys();
                return;
            }
            Ok(Method::Query(q)) => {
                if let Some(id) = id {
                    self.query(id, q, start);
                }
                return;
            }
            Ok(Method::Cancel(c)) => self.cancel_query(&c.query_id),
            Ok(Method::Execute(e)) => {
                let action = e.effective_action().to_ascii_lowercase();
                let handoff = e.handoff().or_else(|| self.plugin.as_ref()?.last.clone());
                reply = if self.action(&action, handoff, e.text.clone()) {
                    json!({"effects":[{"type":"hide"}]})
                } else {
                    e.copy_effects()
                };
            }
            Ok(Method::TrayAction(a)) => {
                let handoff = self.plugin.as_ref().and_then(|b| b.last.clone());
                self.action(&a.id, handoff, String::new());
            }
            Ok(Method::TrayMenu(_)) => {
                reply = rpc::tray_menu(
                    &self.settings.desktop.hotkeys,
                    !self.settings.desktop.paused_hooks,
                )
            }
            Ok(Method::SettingsOpen(_)) => self.studio(None),
            Ok(Method::Shutdown(_)) => {
                if let Some(id) = id {
                    self.send_rpc(rpc::result(id, reply));
                }
                self.quit();
                return;
            }
            Ok(Method::Details(params)) => {
                reply = json!({"text":params["item"]["copy"].as_str().unwrap_or_default()})
            }
            Ok(Method::Appearance(_)) => self.apply_theme(dark_mode(self.settings.ui_color_mode)),
            Ok(Method::SettingsChanged(_)) => self.changed(),
            Ok(Method::Partial(_)) | Err(_) => {
                if let Some(id) = id {
                    self.send_rpc(rpc::error(
                        id,
                        -32601,
                        "Method not found or invalid parameters",
                    ));
                }
                return;
            }
        }
        if let Some(id) = id {
            self.send_rpc(rpc::result(id, reply));
        }
    }
    fn action(&mut self, action: &str, data: Option<Handoff>, text: String) -> bool {
        match action {
            "hub-region" => {
                let bus = self.bus.clone();
                self.tasks.spawn(async move {
                    tokio::time::sleep(Duration::from_millis(120)).await;
                    bus.post(Host::region);
                });
            }
            "region" => self.region(),
            "hub-quick" | "quick" => self.quick(None),
            "hub-settings" | "settings" | "setup" | "error" => self.studio(None),
            "toggle-hooks" | "hub-toggle" => self.toggle(),
            "open-quick" => self.quick(Some(data.map_or(text, |d| d.source))),
            "open-card" | "last-card" => {
                if let Some(d) = data {
                    self.handoff(d)
                } else {
                    self.quick(Some(text))
                }
            }
            _ => return false,
        }
        true
    }
    fn cancel_query(&mut self, key: &Value) {
        if let Some(p) = self.plugin.as_mut().and_then(|b| b.queries.remove(key)) {
            p.cancel.cancel();
            self.send_rpc(rpc::query_result(p.id, vec![]));
        }
    }
    fn query(&mut self, id: Value, q: rpc::Query, start: Instant) {
        let key = if q.query_id.is_null() {
            id.clone()
        } else {
            q.query_id.clone()
        };
        self.cancel_query(&key);
        let route = margin_core::resolve_provider_for_scene(&self.settings, Scene::Launcher, None)
            .map(|p| p.name.as_str())
            .unwrap_or("未配置");
        let d = &self.settings.desktop;
        let (source, extra) = match q.plan(&d.hotkeys, route, !d.paused_hooks) {
            Some(QueryPlan::Items(items)) => {
                self.send_rpc(rpc::query_result(id, items));
                return;
            }
            Some(QueryPlan::Translate { source, append_hub }) => (
                source,
                if append_hub {
                    rpc::control_hub_items("", &d.hotkeys, route, !d.paused_hooks)
                } else {
                    vec![]
                },
            ),
            None => {
                self.send_rpc(rpc::query_result(id, vec![]));
                return;
            }
        };
        if !q.query_id.is_null() {
            self.send_rpc(rpc::progress(key.clone(), route));
        }
        let mut r = self.request(Scene::Launcher, source.clone());
        if !translations::auto_target(&r.target_lang) {
            r.target_lang = margin_core::resolve_bidirectional_target(
                &source,
                &self.settings.target_lang,
                &self.settings.input.target_lang,
            );
        }
        translations::resolve_target(&mut r);
        let cancel = CancellationToken::new();
        let Some(plugin) = self.plugin.as_mut() else {
            return;
        };
        if plugin.queries.len() >= 16 {
            self.send_rpc(rpc::query_result(id, vec![]));
            return;
        }
        plugin.queries.insert(
            key.clone(),
            Pending {
                id,
                source,
                target: r.target_lang.clone(),
                extra,
                cancel: cancel.clone(),
                last_delta: None,
                last_sent: None,
            },
        );
        let events = self.bus.clone();
        let stream = cancel.clone();
        let query_id = key.clone();
        let callback = Arc::new(move |d: TranslationDelta| {
            let k = query_id.clone();
            let token = stream.clone();
            events.post(move |h| {
                if !token.is_cancelled() {
                    h.partial(k, d);
                }
            });
        });
        let engine = self.engine.clone();
        let bus = self.bus.clone();
        self.tasks.spawn(async move {
            r.deadline_ms =
                Some(rpc::QUERY_BUDGET_MS.saturating_sub(start.elapsed().as_millis() as u64));
            let result = engine.translate(r, cancel.clone(), Some(callback)).await;
            bus.post(move |h| {
                if !cancel.is_cancelled() {
                    h.finish_query(key, result);
                }
            });
        });
    }
    fn partial(&mut self, key: Value, d: TranslationDelta) {
        let Some(p) = self.plugin.as_mut().and_then(|b| b.queries.get_mut(&key)) else {
            return;
        };
        p.last_delta = Some(d);
        if p.last_sent
            .is_some_and(|t| t.elapsed() < Duration::from_millis(rpc::PARTIAL_THROTTLE_MS))
        {
            return;
        }
        p.last_sent = Some(Instant::now());
        let d = p.last_delta.as_ref().unwrap();
        let item = rpc::translation_item(
            &p.source,
            &d.accumulated_text,
            &p.target,
            &d.provider_label,
            true,
        );
        self.send_rpc(rpc::partial(key, vec![item]));
    }
    fn finish_query(&mut self, key: Value, result: Result<TranslationResult, MarginError>) {
        let Some(plugin) = self.plugin.as_mut() else {
            return;
        };
        let Some(p) = plugin.queries.remove(&key) else {
            return;
        };
        let translated = match result {
            Ok(t) => Ok((t.translated_text, t.provider_label, t.partial)),
            Err(e) => {
                if let Some(d) = p
                    .last_delta
                    .filter(|d| !d.accumulated_text.trim().is_empty())
                {
                    Ok((d.accumulated_text, d.provider_label, true))
                } else {
                    Err(e)
                }
            }
        };
        let row = match translated {
            Ok((translated, route, partial)) => {
                let item =
                    rpc::translation_item(&p.source, &translated, &p.target, &route, partial);
                plugin.last = Some(Handoff {
                    source: p.source,
                    translated,
                    target_lang: p.target,
                    route,
                    partial,
                });
                item
            }
            Err(e) => {
                json!({"id":"error","title":"翻译失败 · 打开 Margin Studio","subtitle":margin_core::redact_error(&e.message),"valid":true,"icon":"icon.png"})
            }
        };
        let mut items = vec![row];
        items.extend(p.extra);
        self.send_rpc(rpc::query_result(p.id, items));
        self.changed();
    }
}
