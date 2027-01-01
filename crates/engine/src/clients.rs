use crate::pool::http_error;
use futures_util::StreamExt;
use margin_contract::*;
use margin_core::{
    prompt::{clean_streaming_plain, decode_plain, Prompt},
    temperature::*,
};
use reqwest::{Client, RequestBuilder, Response};
use serde_json::{json, Value};
use std::{
    future::Future,
    sync::{Arc, Mutex},
    time::Instant,
};
use tokio::sync::watch;
use url::Url;

const MAX_BODY: usize = 8 * 1024 * 1024;
#[derive(Clone, Debug)]
pub struct CancellationToken(Arc<watch::Sender<bool>>);
impl Default for CancellationToken {
    fn default() -> Self {
        Self::new()
    }
}
impl CancellationToken {
    pub fn new() -> Self {
        Self(Arc::new(watch::channel(false).0))
    }
    pub fn cancel(&self) {
        self.0.send_replace(true);
    }
    pub fn is_cancelled(&self) -> bool {
        *self.0.borrow()
    }
    pub async fn cancelled(&self) {
        let mut rx = self.0.subscribe();
        let _ = rx.wait_for(|b| *b).await;
    }
    pub(crate) fn check(&self, deadline: Instant) -> Result<(), MarginError> {
        if self.is_cancelled() {
            Err(cancelled())
        } else if Instant::now() >= deadline {
            Err(timeout())
        } else {
            Ok(())
        }
    }
    pub(crate) async fn until<T>(
        &self,
        deadline: Instant,
        future: impl Future<Output = Result<T, MarginError>>,
    ) -> Result<T, MarginError> {
        self.check(deadline)?;
        tokio::select! {biased;
        _=self.cancelled()=>Err(cancelled()),
        _=tokio::time::sleep_until(deadline.into())=>Err(timeout()),
        result=future=>{self.check(deadline)?;result}
        }
    }
}
fn cancelled() -> MarginError {
    MarginError::new(ErrorCode::Cancelled, "已取消翻译。")
}
fn timeout() -> MarginError {
    MarginError::new(ErrorCode::Timeout, "翻译超时。")
}
fn network(_: reqwest::Error) -> MarginError {
    MarginError::new(ErrorCode::Network, "无法连接翻译服务或连接已中断。")
}
fn invalid() -> MarginError {
    MarginError::new(
        ErrorCode::InvalidCodecOutput,
        "翻译服务返回了空白或格式错误的译文。",
    )
}
fn bad_url() -> MarginError {
    MarginError::new(ErrorCode::NoProvider, "请检查翻译服务地址。")
}

pub fn resolve_endpoint(raw: &str, protocol: WireProtocol) -> Result<Url, MarginError> {
    let raw = raw.trim();
    if raw.is_empty() || raw.contains("<REDACTED>") {
        return Err(bad_url());
    }
    let mut url = if raw.contains("://") {
        Url::parse(raw)
    } else {
        Url::parse(&format!("https://{raw}"))
    }
    .map_err(|_| bad_url())?;
    if !matches!(url.scheme(), "http" | "https") || url.host_str().is_none() {
        return Err(bad_url());
    }
    let path = url.path().trim_end_matches('/');
    let suffix = match protocol {
        WireProtocol::OpenaiChat => "/chat/completions",
        WireProtocol::AnthropicMessages => "/messages",
        WireProtocol::Deeplx => "/translate",
        WireProtocol::GoogleWeb => "/translate_a/single",
    };
    if path.is_empty() {
        if matches!(
            protocol,
            WireProtocol::OpenaiChat | WireProtocol::AnthropicMessages
        ) {
            url.set_path(&format!("/v1{suffix}"));
        } else {
            url.set_path(suffix);
        }
    } else if path.ends_with("/v1")
        && matches!(
            protocol,
            WireProtocol::OpenaiChat | WireProtocol::AnthropicMessages
        )
    {
        url.set_path(&format!("{path}{suffix}"));
    }
    Ok(url)
}
fn deepl_lang(code: &str, target: bool) -> String {
    match code {
        "auto" if !target => "auto".into(),
        "auto" | "zh-CN" => "ZH".into(),
        "zh-TW" => "ZH-HANT".into(),
        _ => code.split('-').next().unwrap_or("en").to_ascii_uppercase(),
    }
}

pub struct Call<'a> {
    pub provider: &'a ProviderConfig,
    pub assistant: Option<&'a AssistantConfig>,
    pub request: &'a TranslationRequest,
    pub prompt: &'a Prompt,
    pub mt_text: &'a str,
    pub endpoint: &'a str,
    pub key: Option<&'a str>,
}
impl Call<'_> {
    fn payload(&self, caps: &ModelCapabilityEntry) -> Value {
        let r = self.request;
        let p = self.provider;
        let image = r
            .image_png_base64
            .as_deref()
            .filter(|_| r.scene == TranslationScene::Vision);
        let stream = match p.stream {
            StreamMode::Off => false,
            StreamMode::On => true,
            StreamMode::Auto => r.prefer_stream,
        };
        let system = &self.prompt.system;
        let text = &self.prompt.user;
        let mut body = json!({"model":p.model});
        if stream {
            body["stream"] = json!(true);
        }
        let temp = resolve_temperature(p, self.assistant, caps);
        if let Some(t) = temp {
            body["temperature"] = json!(t);
        }
        match p.protocol {
            WireProtocol::OpenaiChat => {
                let user = match image {
                    None => json!(text),
                    Some(data) => {
                        json!([{"type":"text","text":text},{"type":"image_url","image_url":{"url":format!("data:image/png;base64,{data}")}}])
                    }
                };
                body["messages"] =
                    json!([{"role":"system","content":system},{"role":"user","content":user}]);
                if let Some(e) = resolve_reasoning_effort(p, r.scene, r.action, caps) {
                    body["reasoning_effort"] = json!(e);
                } else if !is_openai_reasoning(&p.model) && p.thinking_policy != ThinkingPolicy::Low
                {
                    let model = p.model.to_ascii_lowercase();
                    let glm = p.preset == ProviderPreset::Zhipu || model.starts_with("glm");
                    let qwen = model.contains("qwen") || model.contains("qwq");
                    let policy = if r.scene == TranslationScene::Input && (glm || qwen) {
                        &ThinkingPolicy::Disabled
                    } else {
                        &p.thinking_policy
                    };
                    match policy {
                        ThinkingPolicy::Disabled if qwen => body["enable_thinking"] = json!(false),
                        ThinkingPolicy::Disabled => body["thinking"] = json!({"type":"disabled"}),
                        ThinkingPolicy::Enabled { budget_tokens } if qwen => {
                            body["enable_thinking"] = json!(true);
                            if let Some(n) = budget_tokens {
                                body["thinking_budget"] = json!(n);
                            }
                        }
                        ThinkingPolicy::Enabled { budget_tokens } => {
                            body["thinking"] = json!({"type":"enabled"});
                            if !glm {
                                if let Some(n) = budget_tokens {
                                    body["thinking"]["budget_tokens"] = json!(n);
                                }
                            }
                        }
                        _ => {}
                    }
                }
            }
            WireProtocol::AnthropicMessages => {
                let mut blocks = Vec::new();
                if let Some(data) = image {
                    blocks.push(json!({"type":"image","source":{"type":"base64","media_type":"image/png","data":data}}));
                }
                blocks.push(json!({"type":"text","text":text}));
                body["messages"] = json!([{"role":"user","content":blocks}]);
                body["system"] = json!(system);
                body["max_tokens"] = json!(8192);
                match p.thinking_policy {
                    ThinkingPolicy::Enabled { budget_tokens }
                        if r.scene != TranslationScene::Input =>
                    {
                        let budget = budget_tokens.unwrap_or(2048).max(1024);
                        body["thinking"] = json!({"type":"enabled","budget_tokens":budget});
                        body["max_tokens"] = json!(budget.saturating_add(8192));
                        body.as_object_mut().unwrap().remove("temperature");
                    }
                    ThinkingPolicy::Disabled => body["thinking"] = json!({"type":"disabled"}),
                    _ => {}
                }
            }
            WireProtocol::Deeplx => {
                return json!({"text":self.mt_text,"source_lang":deepl_lang(&r.source_lang,false),"target_lang":deepl_lang(&r.target_lang,true)})
            }
            WireProtocol::GoogleWeb => return Value::Null,
        }
        body
    }
    fn build(&self, http: &Client, url: Url, body: &Value) -> RequestBuilder {
        let p = self.provider;
        let mut req = if p.protocol == WireProtocol::GoogleWeb {
            http.get(url).query(&[
                ("client", "gtx"),
                ("sl", self.request.source_lang.as_str()),
                ("tl", self.request.target_lang.as_str()),
                ("dt", "t"),
                ("q", self.mt_text),
            ])
        } else {
            http.post(url).json(body)
        };
        if p.protocol == WireProtocol::AnthropicMessages {
            req = req.header("anthropic-version", "2023-06-01");
        }
        if let Some(key) = self.key.filter(|s| !s.trim().is_empty()) {
            let field = if p.protocol == WireProtocol::AnthropicMessages {
                "x-api-key"
            } else {
                "authorization"
            };
            if !p
                .extra_headers
                .keys()
                .any(|k| k.eq_ignore_ascii_case(field))
            {
                req = if field == "authorization" {
                    req.bearer_auth(key)
                } else {
                    req.header(field, key)
                };
            }
        }
        for (name, value) in &p.extra_headers {
            if !matches!(
                name.to_ascii_lowercase().as_str(),
                "host" | "content-length" | "transfer-encoding" | "connection"
            ) {
                req = req.header(name, value);
            }
        }
        req
    }
}

#[derive(Clone)]
pub struct Clients {
    http: Client,
    caps: Arc<Mutex<ModelCapabilityMap>>,
}
impl Default for Clients {
    fn default() -> Self {
        Self::new()
    }
}
impl Clients {
    pub fn new() -> Self {
        Self {
            http: Client::builder()
                .redirect(reqwest::redirect::Policy::none())
                .build()
                .expect("HTTP client initialization"),
            caps: Arc::default(),
        }
    }
    pub fn capabilities(&self) -> ModelCapabilityMap {
        self.caps.lock().unwrap().clone()
    }
    pub fn set_capabilities(&self, map: ModelCapabilityMap) {
        *self.caps.lock().unwrap() = map;
    }
    pub async fn execute(
        &self,
        call: Call<'_>,
        deadline: Instant,
        cancel: &CancellationToken,
        on_delta: &mut (dyn FnMut(String) + Send),
    ) -> Result<String, MarginError> {
        cancel
            .until(deadline, async {
                let protocol = call.provider.protocol;
                let url = resolve_endpoint(call.endpoint, protocol)?;
                let key = capability_key(url.as_str(), &call.provider.model);
                for attempt in 0..4 {
                    cancel.check(deadline)?;
                    let caps = self
                        .caps
                        .lock()
                        .unwrap()
                        .get(&key)
                        .cloned()
                        .unwrap_or_default();
                    let payload = call.payload(&caps);
                    let response = call
                        .build(&self.http, url.clone(), &payload)
                        .send()
                        .await
                        .map_err(network)?;
                    if !response.status().is_success() {
                        let status = response.status().as_u16();
                        let retry = response
                            .headers()
                            .get("retry-after")
                            .and_then(|h| h.to_str().ok())
                            .map(str::to_owned);
                        let raw = read_bytes(response, 65536).await.unwrap_or_default();
                        let body = String::from_utf8_lossy(&raw);
                        if attempt < 3
                            && record_rejection(
                                &mut self.caps.lock().unwrap(),
                                &key,
                                status,
                                &body,
                                payload.get("temperature").is_some(),
                                payload["reasoning_effort"].as_str(),
                            )
                        {
                            continue;
                        }
                        return Err(http_error(status, &body, retry.as_deref()));
                    }
                    let mime = response
                        .headers()
                        .get("content-type")
                        .and_then(|h| h.to_str().ok())
                        .unwrap_or_default()
                        .to_ascii_lowercase();
                    if mime.contains("text/event-stream")
                        || payload["stream"] == true && !mime.contains("json")
                    {
                        return read_sse(response, protocol, deadline, cancel, on_delta).await;
                    }
                    let bytes = read_bytes(response, MAX_BODY).await?;
                    return decode_response(&bytes, protocol);
                }
                Err(invalid())
            })
            .await
    }
}
async fn read_bytes(mut response: Response, limit: usize) -> Result<Vec<u8>, MarginError> {
    let mut out = Vec::new();
    while let Some(chunk) = response.chunk().await.map_err(network)? {
        if out.len() + chunk.len() > limit {
            if limit == MAX_BODY {
                return Err(invalid());
            }
            out.extend_from_slice(&chunk[..limit - out.len()]);
            break;
        }
        out.extend_from_slice(&chunk);
    }
    Ok(out)
}
fn decode_response(bytes: &[u8], protocol: WireProtocol) -> Result<String, MarginError> {
    let data: Value = serde_json::from_slice(bytes).map_err(|_| invalid())?;
    let text = match protocol {
        WireProtocol::OpenaiChat => {
            let content = &data["choices"][0]["message"]["content"];
            if let Some(parts) = content.as_array() {
                parts.iter().filter_map(|b| b["text"].as_str()).collect()
            } else {
                content.as_str().ok_or_else(invalid)?.to_owned()
            }
        }
        WireProtocol::AnthropicMessages => data["content"]
            .as_array()
            .ok_or_else(invalid)?
            .iter()
            .filter(|b| b["type"] == "text")
            .filter_map(|b| b["text"].as_str())
            .collect(),
        WireProtocol::GoogleWeb => data[0]
            .as_array()
            .ok_or_else(invalid)?
            .iter()
            .filter_map(|v| v[0].as_str())
            .collect(),
        WireProtocol::Deeplx => data["data"]
            .as_str()
            .or_else(|| data["translations"][0]["text"].as_str())
            .ok_or_else(invalid)?
            .to_owned(),
    };
    decode_plain(&text)
}

/// Frame on bytes, not lossy UTF-8 chunks. CRLFs and multi-byte characters may
/// both be split by the transport. Thinking/tool deltas never reach the UI.
async fn read_sse(
    response: Response,
    protocol: WireProtocol,
    deadline: Instant,
    cancel: &CancellationToken,
    on_delta: &mut (dyn FnMut(String) + Send),
) -> Result<String, MarginError> {
    let mut chunks = response.bytes_stream();
    let mut pending = Vec::new();
    let mut event = String::new();
    let mut text = String::new();
    let mut total = 0;
    let mut finished = false;
    while let Some(chunk) = chunks.next().await {
        let bytes = chunk.map_err(network)?;
        total += bytes.len();
        if total > MAX_BODY {
            return Err(invalid());
        }
        pending.extend_from_slice(&bytes);
        let mut start = 0;
        while let Some(pos) = pending[start..].iter().position(|b| *b == b'\n') {
            let line = std::str::from_utf8(&pending[start..start + pos])
                .map_err(|_| invalid())?
                .trim_end_matches('\r')
                .trim_start_matches('\u{feff}');
            start += pos + 1;
            if let Some(data) = line.strip_prefix("data:") {
                if !event.is_empty() {
                    event.push('\n');
                }
                event.push_str(data.trim_start());
                continue;
            }
            if !line.is_empty() || event.is_empty() {
                continue;
            }
            cancel.check(deadline)?;
            if event.trim() == "[DONE]" {
                return decode_plain(&text);
            }
            let data: Value = serde_json::from_str(&event).map_err(|_| invalid())?;
            event.clear();
            if data.get("error").is_some() || data["type"] == "error" {
                return Err(MarginError::new(ErrorCode::Network, "翻译流已中断。"));
            }
            let delta = match protocol {
                WireProtocol::OpenaiChat => {
                    let choice = &data["choices"][0];
                    finished |= choice["finish_reason"].as_str().is_some();
                    choice["delta"]["content"].as_str()
                }
                WireProtocol::AnthropicMessages => {
                    if data["type"] == "message_stop" {
                        return decode_plain(&text);
                    }
                    match data["type"].as_str() {
                        Some("content_block_delta") => data["delta"]["text"].as_str(),
                        Some("content_block_start") => data["content_block"]["text"].as_str(),
                        _ => None,
                    }
                }
                _ => return Err(invalid()),
            };
            if let Some(piece) = delta.filter(|t| !t.is_empty()) {
                text.push_str(piece);
                let clean = clean_streaming_plain(&text);
                if !clean.is_empty() {
                    on_delta(clean);
                }
            }
        }
        pending.drain(..start);
    }
    if finished
        || std::str::from_utf8(&pending).is_ok_and(|s| s.trim() == "data: [DONE]")
        || event.trim() == "[DONE]"
    {
        return decode_plain(&text);
    }
    if text.is_empty() {
        Err(invalid())
    } else {
        Err(MarginError::new(ErrorCode::Network, "翻译流意外中断。"))
    }
}
