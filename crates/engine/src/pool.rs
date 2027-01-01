use chrono::{DateTime, Local, Utc};
use margin_contract::*;
use std::{
    collections::{HashMap, HashSet, VecDeque},
    hash::{DefaultHasher, Hash, Hasher},
    sync::{Arc, Mutex},
    time::{Duration, Instant},
};
use tokio::sync::watch;

pub const MAX_PROVIDERS: usize = 4;

#[cfg(test)]
mod tests;

pub fn fallback_chain<'a>(
    s: &'a DesktopSettings,
    first: &'a ProviderConfig,
    scene: TranslationScene,
) -> Vec<&'a ProviderConfig> {
    let mut seen = HashSet::new();
    let mut chain = Vec::new();
    let mut next = Some(first);
    while let Some(p) = next {
        if !p.enabled || !seen.insert(&p.id) || chain.len() >= MAX_PROVIDERS {
            break;
        }
        chain.push(p);
        if scene == TranslationScene::ServiceTest {
            break;
        }
        next = p
            .fallback_provider_id
            .as_ref()
            .and_then(|id| s.providers.get(id));
    }
    chain
}
fn retry_delay(header: Option<&str>, now_ms: i64) -> Option<u64> {
    let raw = header?.trim();
    let delay = if !raw.is_empty() && raw.bytes().all(|c| c.is_ascii_digit() || c == b'.') {
        raw.parse::<f64>().ok()?
    } else {
        let date = DateTime::parse_from_rfc2822(raw).ok()?;
        (date.timestamp_millis() - now_ms) as f64 / 1000.
    };
    (delay.is_finite() && delay > 0.).then(|| delay.ceil().clamp(30., 300.) as u64)
}
pub fn parse_retry_after(header: Option<&str>) -> u64 {
    retry_delay(header, Utc::now().timestamp_millis()).unwrap_or(90)
}

pub fn http_error(status: u16, body: &str, retry_after: Option<&str>) -> MarginError {
    let hint = retry_delay(retry_after, Utc::now().timestamp_millis());
    let norm = body.to_ascii_lowercase().replace(['-', '_', ' '], "");
    let contains = |list: &[&str]| list.iter().any(|needle| norm.contains(needle));
    let auth = contains(&[
        "apikey",
        "invalidkey",
        "invalidtoken",
        "invalidcredentials",
        "unauthorized",
        "unauthorised",
        "authentication",
        "密钥无效",
        "鉴权失败",
    ]);
    let challenge = hint.is_some()
        || contains(&[
            "captcha",
            "cloudflare",
            "challenge",
            "turnstile",
            "waf",
            "rate",
            "cooldown",
            "bot",
            "riskcontrol",
            "humanverification",
            "风控",
            "人机验证",
            "验证码",
        ]);
    let (code, message) = match status {
        403 if !auth && challenge => (
            ErrorCode::ChallengeBlocked,
            "翻译服务触发风控，请稍后重试。",
        ),
        401 | 403 => (ErrorCode::AuthDenied, "服务拒绝访问，请检查密钥与权限。"),
        429 => (ErrorCode::RateLimited, "翻译服务请求过于频繁。"),
        408 | 504 => (ErrorCode::Timeout, "翻译服务响应超时。"),
        500..=599 => (ErrorCode::Network, "翻译服务暂不可用。"),
        _ => (
            ErrorCode::Internal,
            "服务拒绝了请求，请检查模型和接口配置。",
        ),
    };
    let mut e = MarginError::new(code, format!("{message} (HTTP {status})"));
    e.http_status = Some(status);
    if matches!(code, ErrorCode::RateLimited | ErrorCode::ChallengeBlocked) {
        e.retry_after_secs = Some(hint.unwrap_or(90));
    }
    e
}
fn cooling(ms: i64) -> MarginError {
    let mut e = MarginError::new(ErrorCode::ProviderCooling, "翻译服务冷却中，请稍后重试。");
    e.retry_after_secs = Some((ms.max(1) as u64).div_ceil(1000));
    e
}

// The pool must not retain old API keys/secret URLs after settings change.
fn identity(s: &str) -> u64 {
    let mut h = DefaultHasher::new();
    s.hash(&mut h);
    h.finish()
}
#[derive(Default)]
struct Rotation {
    cursor: usize,
    blocked: HashMap<u64, i64>,
}
impl Rotation {
    fn pick(&mut self, values: &[String], now: i64) -> Result<Option<usize>, MarginError> {
        self.blocked.retain(|_, until| *until > now);
        if values.is_empty() {
            return Ok(None);
        }
        let mut earliest = i64::MAX;
        for _ in 0..values.len() {
            let idx = self.cursor % values.len();
            self.cursor = (idx + 1) % values.len();
            match self.blocked.get(&identity(&values[idx])) {
                None => return Ok(Some(idx)),
                Some(until) => earliest = earliest.min(*until),
            }
        }
        Err(cooling(earliest - now))
    }
    fn block(&mut self, values: &[String], idx: usize, until: i64, now: i64) -> Option<i64> {
        self.blocked.insert(identity(&values[idx]), until);
        let earliest = values
            .iter()
            .map(|s| self.blocked.get(&identity(s)).copied().unwrap_or_default())
            .min()?;
        (earliest > now).then_some(earliest)
    }
}
#[derive(Default)]
enum Circuit {
    #[default]
    Closed,
    Cooling {
        until_ms: i64,
        reason: &'static str,
    },
    HalfOpen,
}
#[derive(Default)]
struct Bucket {
    circuit: Circuit,
    keys: Rotation,
    urls: Rotation,
    active: u32,
    next_start: Option<Instant>,
    latencies: VecDeque<u64>,
}
impl Bucket {
    fn state(&self, now: i64) -> CircuitStateView {
        match self.circuit {
            Circuit::Closed => CircuitStateView::Closed,
            Circuit::Cooling { until_ms, reason } if until_ms > now => CircuitStateView::Cooling {
                until_epoch_ms: until_ms,
                remaining_secs: ((until_ms - now) as u64).div_ceil(1000),
                reason: reason.into(),
            },
            _ => CircuitStateView::HalfOpen,
        }
    }
    fn check(&self, now: i64) -> Result<(), MarginError> {
        match self.circuit {
            Circuit::Cooling { until_ms, .. } if until_ms > now => Err(cooling(until_ms - now)),
            Circuit::HalfOpen => Err(cooling(1)),
            _ => Ok(()),
        }
    }
}
#[derive(Default)]
struct Day {
    date: Option<chrono::NaiveDate>,
    stats: TodayStats,
    total_ms: u64,
}
impl Day {
    fn current(&mut self) -> &mut Self {
        let today = Some(Local::now().date_naive());
        if today != self.date {
            *self = Self {
                date: today,
                ..Self::default()
            };
        }
        self
    }
}
#[derive(Default, Clone)]
pub struct ProviderPool {
    inner: Arc<Mutex<HashMap<String, Bucket>>>,
    changed: Arc<watch::Sender<()>>,
    day: Arc<Mutex<Day>>,
}

/// The probe and concurrency slot are leases, not flags owned by the HTTP
/// future. Dropping that future on a timeout or cancellation releases both.
pub struct Permit<'a> {
    pool: &'a ProviderPool,
    p: &'a ProviderConfig,
    key: Option<usize>,
    url: Option<usize>,
    probe: bool,
}
impl Permit<'_> {
    pub fn key(&self) -> Option<&str> {
        self.key.map(|i| self.p.api_keys[i].as_str())
    }
    pub fn endpoint(&self) -> &str {
        self.url.map_or(&self.p.base_url, |i| &self.p.endpoints[i])
    }
    /// Returns true only if a 429 left another eligible key/endpoint.
    pub fn finish(mut self, error: Option<&MarginError>, elapsed_ms: u64) -> bool {
        let now = Utc::now().timestamp_millis();
        let mut buckets = self.pool.inner.lock().unwrap();
        let b = buckets.get_mut(&self.p.id).unwrap();
        if b.latencies.len() == 16 {
            b.latencies.pop_front();
        }
        b.latencies.push_back(elapsed_ms);
        let probe = self.probe;
        self.probe = false;
        if let Some(e) = error {
            let until = now + (e.retry_after_secs.unwrap_or(90).clamp(30, 300) * 1000) as i64;
            let (until_ms, reason) = match e.code {
                ErrorCode::ChallengeBlocked => (until, "403 风控"),
                ErrorCode::RateLimited => {
                    let exhausted = if let Some(i) = self.key {
                        b.keys.block(&self.p.api_keys, i, until, now)
                    } else if let Some(i) = self.url {
                        b.urls.block(&self.p.endpoints, i, until, now)
                    } else {
                        Some(until)
                    };
                    if let Some(end) = exhausted {
                        (end, "429 限流")
                    } else {
                        if probe {
                            b.circuit = Circuit::Closed;
                        }
                        return matches!(b.circuit, Circuit::Closed);
                    }
                }
                _ if probe && e.retryable => (until, "探测失败"),
                _ => {
                    if probe {
                        b.circuit = Circuit::Closed;
                    }
                    return false;
                }
            };
            b.circuit = Circuit::Cooling { until_ms, reason };
        } else if probe {
            b.circuit = Circuit::Closed;
        }
        false
    }
}
impl Drop for Permit<'_> {
    fn drop(&mut self) {
        let mut lock = self.pool.inner.lock().unwrap();
        let bucket = lock.get_mut(&self.p.id).unwrap();
        bucket.active -= 1;
        if self.probe && matches!(bucket.circuit, Circuit::HalfOpen) {
            bucket.circuit = Circuit::Cooling {
                until_ms: 0,
                reason: "探测取消",
            };
        }
        self.pool.changed.send_replace(());
    }
}
impl ProviderPool {
    pub fn new() -> Self {
        Self::default()
    }
    pub async fn acquire<'a>(&'a self, p: &'a ProviderConfig) -> Result<Permit<'a>, MarginError> {
        let mut changed = self.changed.subscribe();
        loop {
            let wait = {
                let mut buckets = self.inner.lock().unwrap();
                let b = buckets.entry(p.id.clone()).or_default();
                let now = Utc::now().timestamp_millis();
                b.check(now)?;
                if b.active >= p.max_concurrency.max(1) {
                    None
                } else if let Some(next) = b.next_start.filter(|t| *t > Instant::now()) {
                    Some(next)
                } else {
                    let key = b.keys.pick(&p.api_keys, now)?;
                    let url = b.urls.pick(&p.endpoints, now)?;
                    let probe = matches!(b.circuit, Circuit::Cooling { .. });
                    if probe {
                        b.circuit = Circuit::HalfOpen;
                    }
                    b.active += 1;
                    b.next_start = (p.rate_limit_rps > 0.).then(|| {
                        Instant::now() + Duration::from_secs_f64(1. / p.rate_limit_rps.max(0.001))
                    });
                    return Ok(Permit {
                        pool: self,
                        p,
                        key,
                        url,
                        probe,
                    });
                }
            };
            if let Some(next) = wait {
                tokio::select! {_=tokio::time::sleep_until(next.into())=>{},_=changed.changed()=>{}}
            } else {
                let _ = changed.changed().await;
            }
        }
    }
    pub fn circuit(&self, id: &str) -> CircuitStateView {
        self.inner
            .lock()
            .unwrap()
            .get(id)
            .map_or(CircuitStateView::Closed, |b| {
                b.state(Utc::now().timestamp_millis())
            })
    }
    pub fn record_run(
        &self,
        scene: TranslationScene,
        elapsed: u64,
        hits: u32,
        keep: u32,
        failover: bool,
    ) {
        let mut guard = self.day.lock().unwrap();
        let day = guard.current();
        day.total_ms += elapsed;
        let stats = &mut day.stats;
        stats.total_runs += 1;
        stats.avg_latency_ms = Some(day.total_ms / stats.total_runs);
        stats.selection_runs += u64::from(scene == TranslationScene::Selection);
        stats.input_runs += u64::from(scene == TranslationScene::Input);
        stats.glossary_hits += u64::from(hits);
        stats.glossary_keep_original_hits += u64::from(keep);
        stats.failover_count += u64::from(failover);
    }
    pub fn today_stats(&self) -> TodayStats {
        self.day.lock().unwrap().current().stats.clone()
    }
    pub fn health_cards(&self, s: &DesktopSettings) -> Vec<ChannelHealthCard> {
        let buckets = self.inner.lock().unwrap();
        [
            ("主服务", TranslationScene::QuickWindow),
            ("划词", TranslationScene::Selection),
            ("输入", TranslationScene::Input),
            ("图片", TranslationScene::Vision),
        ]
        .into_iter()
        .filter_map(|(slot, scene)| {
            let p = margin_core::resolve_provider_for_scene(s, scene, None).ok()?;
            let b = buckets.get(&p.id);
            let circuit = b.map_or(CircuitStateView::Closed, |b| {
                b.state(Utc::now().timestamp_millis())
            });
            let recent: Vec<u64> = b
                .into_iter()
                .flat_map(|b| b.latencies.iter().copied())
                .collect();
            let mut sorted = recent.clone();
            sorted.sort_unstable();
            let status = match circuit {
                CircuitStateView::Cooling { .. } => "冷却中",
                CircuitStateView::HalfOpen => "探测中",
                CircuitStateView::Closed if recent.is_empty() => "待测试",
                CircuitStateView::Closed => "就绪",
            };
            Some(ChannelHealthCard {
                slot_label: slot.into(),
                provider_id: p.id.clone(),
                provider_name: p.name.clone(),
                model: p.model.clone(),
                fallback_label: p
                    .fallback_provider_id
                    .as_ref()
                    .and_then(|id| s.providers.get(id))
                    .map(|p| p.name.clone()),
                circuit,
                p50_ms: sorted.get(sorted.len().saturating_sub(1) / 2).copied(),
                recent_latencies_ms: recent,
                status_summary: status.into(),
            })
        })
        .collect()
    }
}
