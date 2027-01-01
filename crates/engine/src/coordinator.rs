use crate::{
    clients::{Call, CancellationToken, Clients},
    pool::{fallback_chain, ProviderPool},
};
use margin_contract::*;
use margin_core::{
    cache::{cache_key, TranslationCache, DEFAULT_TTL, PROTOCOL_REV},
    glossary::{compute_matched_glossary_signature, effective_glossary, match_glossary},
    prompt::{effective_style_guide, PromptEngine},
    redacted_provider_view, resolve_provider_for_scene,
};
use std::{
    sync::{Arc, RwLock},
    time::{Duration, Instant},
};

pub type DeltaCallback = Arc<dyn Fn(TranslationDelta) + Send + Sync>;
#[derive(Clone)]
pub struct TranslationCoordinator {
    settings: Arc<RwLock<Arc<DesktopSettings>>>,
    pool: ProviderPool,
    clients: Clients,
    cache: Arc<TranslationCache>,
}
impl TranslationCoordinator {
    pub fn new(settings: DesktopSettings) -> Self {
        Self {
            settings: Arc::new(RwLock::new(Arc::new(settings))),
            pool: ProviderPool::new(),
            clients: Clients::new(),
            cache: Arc::default(),
        }
    }
    pub fn with_cache(mut self, cache: TranslationCache) -> Self {
        self.cache = Arc::new(cache);
        self
    }
    pub fn update_settings(&self, settings: DesktopSettings) {
        *self.settings.write().unwrap() = Arc::new(settings);
    }
    fn snapshot(&self) -> Arc<DesktopSettings> {
        self.settings.read().unwrap().clone()
    }
    pub fn clear_cache(&self) {
        self.cache.clear();
    }
    pub fn capabilities(&self) -> ModelCapabilityMap {
        self.clients.capabilities()
    }
    pub fn set_capabilities(&self, map: ModelCapabilityMap) {
        self.clients.set_capabilities(map);
    }
    pub fn today_stats(&self) -> TodayStats {
        self.pool.today_stats()
    }
    pub fn health_cards(&self) -> Vec<ChannelHealthCard> {
        self.pool.health_cards(&self.snapshot())
    }
    pub fn provider_views(&self) -> Vec<RedactedProviderView> {
        let s = self.snapshot();
        let mut seen = std::collections::HashSet::new();
        s.provider_order
            .iter()
            .chain(s.providers.keys())
            .filter(|id| seen.insert(*id))
            .filter_map(|id| s.providers.get(id))
            .map(|p| redacted_provider_view(p, self.pool.circuit(&p.id)))
            .collect()
    }
    pub async fn test_provider(&self, provider_id: &str) -> Result<TranslationResult, MarginError> {
        self.translate(
            TranslationRequest {
                run_id: format!("test:{provider_id}"),
                scene: TranslationScene::ServiceTest,
                action: TranslationAction::Translate,
                source_text: "Hello".into(),
                source_lang: "en".into(),
                target_lang: "zh-CN".into(),
                explicit_provider_id: Some(provider_id.to_owned()),
                image_png_base64: None,
                prefer_stream: false,
                bypass_cache: true,
                deadline_ms: Some(12000),
            },
            CancellationToken::new(),
            None,
        )
        .await
    }
    pub async fn translate(
        &self,
        request: TranslationRequest,
        cancel: CancellationToken,
        on_delta: Option<DeltaCallback>,
    ) -> Result<TranslationResult, MarginError> {
        let start = Instant::now();
        let default_ms = if request.scene == TranslationScene::Launcher {
            8800
        } else {
            30000
        };
        let deadline = start
            .checked_add(Duration::from_millis(
                request.deadline_ms.unwrap_or(default_ms),
            ))
            .unwrap_or(start + Duration::from_secs(30));
        cancel.check(deadline)?;
        let s = self.snapshot();
        let scene = request.scene;
        let vision = scene == TranslationScene::Vision;
        if vision
            && request
                .image_png_base64
                .as_deref()
                .is_none_or(|s| s.trim().is_empty())
        {
            return Err(MarginError::new(
                ErrorCode::VisionUnsupported,
                "请先附加图片。",
            ));
        }
        if !vision && request.source_text.trim().is_empty() {
            return Err(MarginError::new(
                ErrorCode::InvalidCodecOutput,
                "请输入要翻译的文字。",
            ));
        }
        let first = resolve_provider_for_scene(&s, scene, request.explicit_provider_id.as_deref())?;
        let chain = fallback_chain(&s, first, scene);
        let terms = effective_glossary(&s);
        let matched = match_glossary(&request.source_text, &terms, None);
        let hits = matched.entries.len() as u32;
        let keep = matched
            .entries
            .iter()
            .filter(|e| e.v.trim().is_empty())
            .count() as u32;
        let signature = compute_matched_glossary_signature(&matched.entries);
        let prompt = PromptEngine::build(&s, &request, &matched);
        let mut last_error = None;
        let mut first_token_ms = None;
        let elapsed = || start.elapsed().as_millis() as u64;
        let persist = s.desktop.persist_encrypted_cache;
        let cacheable = scene != TranslationScene::ServiceTest && !vision;
        for (index, p) in chain.iter().enumerate() {
            cancel.check(deadline)?;
            let mt = matches!(p.protocol, WireProtocol::Deeplx | WireProtocol::GoogleWeb);
            if vision && (mt || !p.supports_vision) {
                last_error = Some(MarginError::new(
                    ErrorCode::VisionUnsupported,
                    "所选服务不支持图片，请配置支持视觉的服务。",
                ));
                continue;
            }
            if mt && request.action != TranslationAction::Translate {
                return Err(MarginError::new(
                    ErrorCode::NoProvider,
                    "解释和摘要需要 AI 服务，请切换至支持对话的模型。",
                ));
            }
            let failover_from = (index > 0).then(|| first.id.clone());
            let label = if p.name.is_empty() {
                p.id.clone()
            } else {
                p.name.clone()
            };
            let key = cache_key(
                p,
                &request,
                &signature,
                effective_style_guide(&s),
                PROTOCOL_REV,
            );
            let cached = if cacheable && !request.bypass_cache {
                let cache = self.cache.clone();
                let lookup = key.clone();
                cancel
                    .until(deadline, async {
                        Ok(
                            tokio::task::spawn_blocking(move || cache.lookup(&lookup, persist))
                                .await
                                .unwrap_or_default(),
                        )
                    })
                    .await?
            } else {
                None
            };
            let was_cached = cached.is_some();
            let text = if let Some(value) = cached {
                value
            } else {
                // A single monotonic deadline covers waiting, retries, SSE and every
                // provider. Reserve the final quarter for an explicitly configured backup.
                let until = if index + 1 < chain.len() {
                    deadline - deadline.saturating_duration_since(Instant::now()) / 4
                } else {
                    deadline
                };
                let assistant = p
                    .assistant_id
                    .as_ref()
                    .and_then(|id| s.assistants.get(id))
                    .or_else(|| s.assistants.get("builtin-yaml"));
                let mut rotations = 0;
                let outcome = loop {
                    let permit = match cancel.until(until, self.pool.acquire(p)).await {
                        Ok(lease) => lease,
                        Err(e) => break Err(e),
                    };
                    let call = Call {
                        provider: p,
                        assistant,
                        request: &request,
                        prompt: &prompt,
                        mt_text: &matched.protected_text,
                        endpoint: permit.endpoint(),
                        key: permit.key(),
                    };
                    let mut emit = |accumulated_text: String| {
                        first_token_ms.get_or_insert_with(elapsed);
                        if let Some(cb) = &on_delta {
                            cb(TranslationDelta {
                                run_id: request.run_id.clone(),
                                accumulated_text,
                                provider_id: p.id.clone(),
                                provider_label: label.clone(),
                                failover_from: failover_from.clone(),
                            });
                        }
                    };
                    let sent_at = Instant::now();
                    let response = self.clients.execute(call, until, &cancel, &mut emit).await;
                    let rotate = permit.finish(
                        response.as_ref().err(),
                        sent_at.elapsed().as_millis() as u64,
                    );
                    cancel.check(deadline)?;
                    rotations += 1;
                    if rotate
                        && first_token_ms.is_none()
                        && rotations < p.api_keys.len().max(p.endpoints.len()).min(16)
                    {
                        continue;
                    }
                    break response;
                };
                match outcome {
                    Ok(text) => {
                        if mt {
                            matched.restore(&text)
                        } else {
                            text
                        }
                    }
                    Err(mut error) => {
                        error.provider_id = Some(p.id.clone());
                        if !error.retryable || first_token_ms.is_some() {
                            return Err(error);
                        }
                        last_error = Some(error);
                        continue;
                    }
                }
            };
            cancel.check(deadline)?;
            if cacheable && !was_cached {
                let cache = self.cache.clone();
                let value = text.clone();
                cancel
                    .until(deadline, async {
                        let _ = tokio::task::spawn_blocking(move || {
                            cache.store(&key, &value, DEFAULT_TTL, persist)
                        })
                        .await;
                        Ok(())
                    })
                    .await?;
            }
            let elapsed_ms = elapsed();
            if scene != TranslationScene::ServiceTest {
                self.pool
                    .record_run(scene, elapsed_ms, hits, keep, index > 0);
            }
            return Ok(TranslationResult {
                run_id: request.run_id,
                translated_text: text,
                provider_id: p.id.clone(),
                provider_label: label,
                elapsed_ms,
                first_token_ms,
                cached: was_cached,
                partial: false,
                failover_from,
                fallback_note: last_error.map(|e| e.message),
                glossary_hits: hits,
            });
        }
        Err(last_error
            .unwrap_or_else(|| MarginError::new(ErrorCode::NoProvider, "没有可用的翻译服务。")))
    }
}
