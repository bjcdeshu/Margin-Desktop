use chrono::Utc;
use margin_contract::*;
use margin_core::{builtin_providers, default_desktop_settings};
use margin_engine::{
    pool::{fallback_chain, http_error},
    *,
};
use serde_json::{json, Value};
use std::{
    sync::{Arc, Mutex},
    time::{Duration, Instant},
};
use tokio::{
    io::{AsyncReadExt, AsyncWriteExt},
    net::TcpListener,
};

struct Reply {
    status: u16,
    body: String,
    delay: Duration,
    sse: bool,
}
fn reply(status: u16, body: &str) -> Reply {
    Reply {
        status,
        body: body.into(),
        delay: Duration::ZERO,
        sse: false,
    }
}
fn success() -> Reply {
    reply(200, r#"{"choices":[{"message":{"content":"done"}}]}"#)
}
fn stalled() -> Reply {
    Reply {
        delay: Duration::from_secs(3),
        ..success()
    }
}
fn sse(body: &str) -> Reply {
    Reply {
        sse: true,
        ..reply(200, body)
    }
}
struct Server {
    url: String,
    requests: Arc<Mutex<Vec<String>>>,
}
impl Server {
    fn count(&self) -> usize {
        self.requests.lock().unwrap().len()
    }
    fn raw(&self, i: usize) -> String {
        self.requests.lock().unwrap()[i].clone()
    }
    fn body(&self, i: usize) -> Value {
        serde_json::from_str(self.raw(i).split_once("\r\n\r\n").unwrap().1).unwrap()
    }
}
/// A local HTTP server which records headers and the full request body before
/// responding. Concurrent connections allow a fallback while a primary stalls.
async fn server(responses: Vec<Reply>) -> Server {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let url = format!("http://{}", listener.local_addr().unwrap());
    let requests = Arc::new(Mutex::new(Vec::new()));
    let log = requests.clone();
    tokio::spawn(async move {
        for response in responses {
            let (mut stream, _) = listener.accept().await.unwrap();
            let mut buf = Vec::new();
            let mut chunk = [0; 4096];
            loop {
                let n = stream.read(&mut chunk).await.unwrap();
                if n == 0 {
                    break;
                }
                buf.extend_from_slice(&chunk[..n]);
                let s = String::from_utf8_lossy(&buf);
                if let Some((headers, body)) = s.split_once("\r\n\r\n") {
                    let len = headers
                        .lines()
                        .find_map(|line| {
                            line.to_ascii_lowercase()
                                .strip_prefix("content-length: ")?
                                .parse::<usize>()
                                .ok()
                        })
                        .unwrap_or_default();
                    if body.len() >= len {
                        break;
                    }
                }
            }
            log.lock().unwrap().push(String::from_utf8(buf).unwrap());
            tokio::spawn(async move {
                tokio::time::sleep(response.delay).await;
                let mime = if response.sse {
                    "text/event-stream"
                } else {
                    "application/json"
                };
                let head=format!("HTTP/1.1 {} Reply\r\nContent-Type: {mime}\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",response.status,response.body.len());
                let _ = stream.write_all(head.as_bytes()).await;
                for part in response.body.as_bytes().chunks(7) {
                    if stream.write_all(part).await.is_err() {
                        break;
                    }
                    tokio::task::yield_now().await;
                }
            });
        }
    });
    Server { url, requests }
}
fn settings(a: &Server, b: Option<&Server>) -> DesktopSettings {
    let mut s = default_desktop_settings();
    s.routing.webpage = "a".into();
    let mut p = builtin_providers()["openai"].clone();
    p.id = "a".into();
    p.base_url = a.url.clone();
    p.rate_limit_rps = 0.;
    p.name = "primary".into();
    if let Some(b) = b {
        let mut backup = p.clone();
        backup.id = "b".into();
        backup.base_url = b.url.clone();
        backup.name = "backup".into();
        s.providers.insert("b".into(), backup);
        p.fallback_provider_id = Some("b".into());
    }
    s.providers.insert("a".into(), p);
    s
}
fn request() -> TranslationRequest {
    serde_json::from_value(json!({"runId":"run","scene":"launcher","sourceText":"hello","targetLang":"zh-CN","deadlineMs":2500})).unwrap()
}
async fn run(c: &TranslationCoordinator) -> Result<TranslationResult, MarginError> {
    c.translate(request(), CancellationToken::new(), None).await
}
fn fixture() -> Value {
    serde_json::from_str(include_str!("../../../contracts/fixtures/cooldown.json")).unwrap()
}
#[test]
fn retry_after_bounds_and_http_date() {
    for c in fixture()["retryAfter"].as_array().unwrap() {
        assert_eq!(parse_retry_after(c[0].as_str()), c[1].as_u64().unwrap());
    }
    let date = (Utc::now() + chrono::Duration::seconds(120))
        .format("%a, %d %b %Y %H:%M:%S GMT")
        .to_string();
    assert!((119..=120).contains(&parse_retry_after(Some(&date))));
    assert_eq!(
        http_error(403, "", Some(&date)).code,
        ErrorCode::ChallengeBlocked
    );
}
#[test]
fn classify_auth_challenge_and_http_failures() {
    for c in fixture()["failures"].as_array().unwrap() {
        let e = http_error(
            c[0].as_u64().unwrap() as u16,
            c[1].as_str().unwrap(),
            c[2].as_str(),
        );
        assert_eq!(json!(e.code), c[3], "{c}");
    }
}
#[tokio::test]
async fn fallback_cycles_and_attempt_limit() {
    let a = server(vec![]).await;
    let mut s = settings(&a, Some(&a));
    s.providers.get_mut("b").unwrap().fallback_provider_id = Some("a".into());
    assert_eq!(
        fallback_chain(&s, &s.providers["a"], TranslationScene::Launcher).len(),
        2
    );
    assert_eq!(
        fallback_chain(&s, &s.providers["a"], TranslationScene::ServiceTest).len(),
        1
    );
    for i in 0..10 {
        let mut p = s.providers["a"].clone();
        p.id = i.to_string();
        p.fallback_provider_id = Some((i + 1).to_string());
        s.providers.insert(p.id.clone(), p);
    }
    assert_eq!(
        fallback_chain(&s, &s.providers["0"], TranslationScene::Selection).len(),
        pool::MAX_PROVIDERS
    );
}
#[tokio::test]
async fn all_keys_cooling_is_immediate_and_no_bad_reuse() {
    let mut p = builtin_providers()["openai"].clone();
    p.api_keys = vec!["synthetic-a".into(), "synthetic-b".into()];
    p.rate_limit_rps = 0.;
    let pool = ProviderPool::new();
    let limited = http_error(429, "", Some("45"));
    for i in 0..2 {
        let permit = pool.acquire(&p).await.unwrap();
        assert_eq!(permit.key(), Some(p.api_keys[i].as_str()));
        assert_eq!(permit.finish(Some(&limited), 5), i == 0);
    }
    let err = tokio::time::timeout(Duration::from_millis(100), pool.acquire(&p))
        .await
        .unwrap()
        .err()
        .unwrap();
    assert_eq!(err.code, ErrorCode::ProviderCooling);
    assert!(matches!(
        pool.circuit(&p.id),
        CircuitStateView::Cooling { .. }
    ));
}
#[tokio::test]
async fn per_endpoint_rotation_and_ring_buffer() {
    let mut s = default_desktop_settings();
    let p = s.providers.get_mut("google-free").unwrap();
    p.endpoints = vec!["https://one.test".into(), "https://two.test".into()];
    p.rate_limit_rps = 0.;
    let pool = ProviderPool::new();
    let first = pool.acquire(p).await.unwrap();
    assert_eq!(first.endpoint(), p.endpoints[0]);
    assert!(first.finish(Some(&http_error(429, "", None)), 123));
    for n in 1..=20 {
        let lease = pool.acquire(p).await.unwrap();
        assert_eq!(lease.endpoint(), p.endpoints[1]);
        lease.finish(None, n);
    }
    let card = &pool.health_cards(&s)[0];
    assert_eq!(card.recent_latencies_ms, (5..=20).collect::<Vec<_>>());
    assert_eq!(card.p50_ms, Some(12));
}
#[tokio::test]
async fn auth_is_terminal_and_does_not_trip() {
    let a = server(vec![reply(403, "invalid_api_key"), success()]).await;
    let b = server(vec![success()]).await;
    let c = TranslationCoordinator::new(settings(&a, Some(&b)));
    assert_eq!(run(&c).await.unwrap_err().code, ErrorCode::AuthDenied);
    assert_eq!(run(&c).await.unwrap().provider_id, "a");
    assert_eq!(b.count(), 0);
}
#[tokio::test]
async fn challenge_trips_and_fails_over_only_to_explicit_backup() {
    let a = server(vec![reply(403, "Cloudflare captcha")]).await;
    let b = server(vec![success(), success()]).await;
    let c = TranslationCoordinator::new(settings(&a, Some(&b)));
    let result = run(&c).await.unwrap();
    assert_eq!(result.provider_id, "b");
    assert_eq!(result.failover_from.as_deref(), Some("a"));
    assert!(matches!(
        c.health_cards()[0].circuit,
        CircuitStateView::Cooling { .. }
    ));
    assert_eq!(c.today_stats().failover_count, 1);
    assert!(run(&c).await.unwrap().cached);
    assert_eq!(a.count(), 1);
    assert_eq!(b.count(), 1);
}
#[tokio::test]
async fn no_implicit_google_or_vision_fallback() {
    let a = server(vec![reply(503, "busy")]).await;
    let b = server(vec![success()]).await;
    let mut s = settings(&a, None);
    s.providers.get_mut("google-free").unwrap().base_url = b.url.clone();
    s.providers.get_mut("a").unwrap().supports_vision = false;
    let c = TranslationCoordinator::new(s);
    assert_eq!(run(&c).await.unwrap_err().code, ErrorCode::Network);
    let mut r = request();
    r.scene = TranslationScene::Vision;
    r.image_png_base64 = Some("AA==".into());
    assert_eq!(
        c.translate(r, CancellationToken::new(), None)
            .await
            .unwrap_err()
            .code,
        ErrorCode::VisionUnsupported
    );
    assert_eq!(b.count(), 0);
}
#[tokio::test]
async fn service_test_never_switches() {
    let a = server(vec![reply(503, "busy")]).await;
    let b = server(vec![success()]).await;
    let c = TranslationCoordinator::new(settings(&a, Some(&b)));
    assert_eq!(
        c.test_provider("a").await.unwrap_err().code,
        ErrorCode::Network
    );
    assert_eq!(b.count(), 0);
    assert_eq!(c.today_stats().total_runs, 0);
}
#[tokio::test]
async fn http_429_rotates_keys_before_failover() {
    let a = server(vec![reply(429, "wait"), success()]).await;
    let b = server(vec![success()]).await;
    let mut s = settings(&a, Some(&b));
    s.providers.get_mut("a").unwrap().api_keys =
        vec!["synthetic-one".into(), "synthetic-two".into()];
    let c = TranslationCoordinator::new(s);
    assert_eq!(run(&c).await.unwrap().provider_id, "a");
    assert!(a.raw(0).contains("Bearer synthetic-one"));
    assert!(a.raw(1).contains("Bearer synthetic-two"));
    assert_eq!(b.count(), 0);
}
#[tokio::test]
async fn timeout_is_absolute_and_fallback_has_budget() {
    let a = server(vec![stalled(), stalled()]).await;
    let b = server(vec![success()]).await;
    let c = TranslationCoordinator::new(settings(&a, Some(&b)));
    let mut r = request();
    r.deadline_ms = Some(800);
    let start = Instant::now();
    assert_eq!(
        c.translate(r.clone(), CancellationToken::new(), None)
            .await
            .unwrap()
            .provider_id,
        "b"
    );
    assert!(start.elapsed() < Duration::from_secs(2));
    r.deadline_ms = Some(80);
    let c = TranslationCoordinator::new(settings(&a, None));
    assert_eq!(
        c.translate(r, CancellationToken::new(), None)
            .await
            .unwrap_err()
            .code,
        ErrorCode::Timeout
    );
}
#[tokio::test]
async fn cancelling_in_flight_never_hits_backup() {
    let a = server(vec![stalled()]).await;
    let b = server(vec![success()]).await;
    let c = TranslationCoordinator::new(settings(&a, Some(&b)));
    let cancel = CancellationToken::new();
    let token = cancel.clone();
    let task = tokio::spawn(async move { c.translate(request(), token, None).await });
    tokio::time::timeout(Duration::from_secs(2), async {
        while a.count() == 0 {
            tokio::task::yield_now().await;
        }
    })
    .await
    .unwrap();
    cancel.cancel();
    assert_eq!(task.await.unwrap().unwrap_err().code, ErrorCode::Cancelled);
    assert_eq!(b.count(), 0);
}
#[tokio::test]
async fn http_400_422_self_healing_learns_and_remembers() {
    let a = server(vec![
        reply(400, "unsupported temperature"),
        reply(422, "invalid value reasoning_effort 'none'"),
        reply(400, "unsupported parameter reasoning_effort"),
        success(),
        success(),
    ])
    .await;
    let mut s = settings(&a, None);
    let p = s.providers.get_mut("a").unwrap();
    p.model = "gpt-5.1".into();
    p.temperature_policy = TemperaturePolicy::Custom {
        value: 0.2,
        force_on_reasoning: true,
    };
    let c = TranslationCoordinator::new(s);
    let result = run(&c).await.unwrap();
    assert_eq!(result.translated_text, "done");
    assert_eq!(a.body(0)["temperature"], 0.2);
    assert!(a.body(1).get("temperature").is_none());
    assert_eq!(a.body(1)["reasoning_effort"], "none");
    assert_eq!(a.body(2)["reasoning_effort"], "low");
    assert!(a.body(3).get("reasoning_effort").is_none());
    let caps = c.capabilities();
    let entry = caps.values().next().unwrap();
    assert_eq!(entry.supports_reasoning_none, Some(false));
    assert_eq!(entry.supports_temperature, Some(false));
    assert_eq!(entry.supports_reasoning_effort, Some(false));
    c.test_provider("a").await.unwrap();
    assert!(a.body(4).get("reasoning_effort").is_none());
    assert!(a.body(4).get("temperature").is_none());
}

#[tokio::test]
async fn nonstreaming_ai_omits_stream_instead_of_sending_false() {
    for protocol in [WireProtocol::OpenaiChat, WireProtocol::AnthropicMessages] {
        let a = server(vec![if protocol == WireProtocol::OpenaiChat {
            success()
        } else {
            reply(200, r#"{"content":[{"type":"text","text":"done"}]}"#)
        }])
        .await;
        let mut s = settings(&a, None);
        let p = s.providers.get_mut("a").unwrap();
        p.protocol = protocol;
        p.stream = StreamMode::Off;
        let mut r = request();
        r.prefer_stream = true;
        TranslationCoordinator::new(s)
            .translate(r, CancellationToken::new(), None)
            .await
            .unwrap();
        assert!(a.body(0).get("stream").is_none());
    }
}

#[tokio::test]
async fn input_auto_stream_collects_the_full_result() {
    let a = server(vec![sse(concat!(
        r#"data: {"choices":[{"delta":{"content":"one"}}]}"#,
        "\n\n",
        r#"data: {"choices":[{"delta":{"content":"two"}}]}"#,
        "\n\ndata: [DONE]\n\n"
    ))])
    .await;
    let mut s = settings(&a, None);
    s.routing.input = "a".into();
    s.providers.get_mut("a").unwrap().stream = StreamMode::Auto;
    let mut r = request();
    r.scene = TranslationScene::Input;
    r.prefer_stream = true;
    let result = TranslationCoordinator::new(s)
        .translate(r, CancellationToken::new(), None)
        .await
        .unwrap();
    assert_eq!(a.body(0)["stream"], true);
    assert_eq!(result.translated_text, "onetwo");
    assert!(!result.partial);
}

#[tokio::test]
async fn openai_sse_utf8_streaming_and_cache() {
    let body="data: {\"choices\":[{\"delta\":{\"content\":\"完成\"}}]}\r\n\r\ndata: {\"choices\":[{\"delta\":{\"content\":\"90%\"}}]}\n\ndata: [DONE]\n\n";
    let a = server(vec![sse(body)]).await;
    let c = TranslationCoordinator::new(settings(&a, None));
    let mut r = request();
    r.prefer_stream = true;
    let seen = Arc::new(Mutex::new(Vec::new()));
    let log = seen.clone();
    let result = c
        .translate(
            r,
            CancellationToken::new(),
            Some(Arc::new(move |d| {
                log.lock().unwrap().push(d.accumulated_text)
            })),
        )
        .await
        .unwrap();
    assert_eq!(result.translated_text, "完成90%");
    assert_eq!(*seen.lock().unwrap(), ["完成", "完成90%"]);
    assert!(result.first_token_ms.is_some());
    assert_eq!(a.body(0)["messages"][1]["content"], "hello");
    assert_eq!(a.body(0)["stream"], true);
    assert!(run(&c).await.unwrap().cached);
    assert_eq!(a.count(), 1);
}
#[tokio::test]
async fn stream_failure_after_delta_cannot_fail_over() {
    let a = server(vec![sse(
        "data: {\"choices\":[{\"delta\":{\"content\":\"x\"}}]}\n\ndata: {\"error\":{}}\n\n",
    )])
    .await;
    let b = server(vec![success()]).await;
    let c = TranslationCoordinator::new(settings(&a, Some(&b)));
    let mut r = request();
    r.prefer_stream = true;
    let seen = Arc::new(Mutex::new(false));
    let log = seen.clone();
    let err = c
        .translate(
            r,
            CancellationToken::new(),
            Some(Arc::new(move |_| *log.lock().unwrap() = true)),
        )
        .await
        .unwrap_err();
    assert_eq!(err.code, ErrorCode::Network);
    assert!(*seen.lock().unwrap());
    assert_eq!(b.count(), 0);
}
#[tokio::test]
async fn explicit_vision_and_anthropic_thinking_stream() {
    let a=server(vec![success(),sse("event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"text\":\"vision\"}}\n\nevent: message_stop\ndata: {\"type\":\"message_stop\"}\n\n")]).await;
    let mut s = settings(&a, None);
    let c = TranslationCoordinator::new(s.clone());
    let mut r = request();
    r.scene = TranslationScene::Vision;
    r.source_text.clear();
    r.image_png_base64 = Some("AA==".into());
    c.translate(r.clone(), CancellationToken::new(), None)
        .await
        .unwrap();
    assert_eq!(
        a.body(0)["messages"][1]["content"][1]["image_url"]["url"],
        "data:image/png;base64,AA=="
    );
    let p = s.providers.get_mut("a").unwrap();
    p.protocol = WireProtocol::AnthropicMessages;
    p.thinking_policy = ThinkingPolicy::Enabled {
        budget_tokens: Some(1500),
    };
    c.update_settings(s);
    r.prefer_stream = true;
    let result = c
        .translate(r, CancellationToken::new(), None)
        .await
        .unwrap();
    assert_eq!(result.translated_text, "vision");
    assert_eq!(
        a.body(1)["messages"][0]["content"][0]["source"]["data"],
        "AA=="
    );
    assert_eq!(a.body(1)["thinking"]["budget_tokens"], 1500);
    assert!(a.body(1).get("temperature").is_none());
    assert!(a.raw(1).starts_with("POST /v1/messages "));
}
#[tokio::test]
async fn mt_google_and_deeplx_with_glossary() {
    let a = server(vec![
        reply(200, r#"[[["one ","x"],["two","y"]]]"#),
        reply(200, r#"{"data":"翻译 <m-g id=\"1\"/>"}"#),
    ])
    .await;
    let mut s = settings(&a, None);
    s.providers.get_mut("a").unwrap().protocol = WireProtocol::GoogleWeb;
    let c = TranslationCoordinator::new(s.clone());
    assert_eq!(run(&c).await.unwrap().translated_text, "one two");
    assert!(a
        .raw(0)
        .starts_with("GET /translate_a/single?client=gtx&sl=auto&tl=zh-CN&dt=t&q=hello "));
    s.providers.get_mut("a").unwrap().protocol = WireProtocol::Deeplx;
    c.update_settings(s);
    let mut r = request();
    r.source_text = "hello LLM".into();
    let result = c
        .translate(r, CancellationToken::new(), None)
        .await
        .unwrap();
    assert_eq!(result.translated_text, "翻译 LLM");
    assert_eq!(a.body(1)["text"], "hello <m-g id=\"1\"/>");
    assert_eq!(a.body(1)["target_lang"], "ZH");
    assert_eq!(c.today_stats().glossary_keep_original_hits, 1);
}
#[tokio::test]
async fn non_ai_action_is_rejected_without_transport() {
    let a = server(vec![success()]).await;
    let mut s = settings(&a, None);
    s.providers.get_mut("a").unwrap().protocol = WireProtocol::GoogleWeb;
    let c = TranslationCoordinator::new(s);
    for action in [TranslationAction::Explain, TranslationAction::Summarize] {
        let mut r = request();
        r.action = action;
        let err = c
            .translate(r, CancellationToken::new(), None)
            .await
            .unwrap_err();
        assert!(err.message.contains("需要 AI"));
    }
    assert_eq!(a.count(), 0);
}
