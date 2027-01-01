use super::*;

#[tokio::test]
async fn expired_circuit_allows_one_probe_and_cancellation_does_not_wedge_it() {
    let pool = ProviderPool::new();
    let mut p = margin_core::builtin_providers().remove("openai").unwrap();
    p.rate_limit_rps = 0.;
    let first = pool.acquire(&p).await.unwrap();
    first.finish(Some(&http_error(403, "captcha", None)), 1);
    assert!(matches!(
        pool.circuit(&p.id),
        CircuitStateView::Cooling { .. }
    ));
    // Expire only this provider without sleeping for the real minimum 30s.
    pool.inner.lock().unwrap().get_mut(&p.id).unwrap().circuit = Circuit::Cooling {
        until_ms: 0,
        reason: "403",
    };
    let probe = pool.acquire(&p).await.unwrap();
    assert_eq!(pool.circuit(&p.id), CircuitStateView::HalfOpen);
    assert_eq!(
        pool.acquire(&p).await.err().unwrap().code,
        ErrorCode::ProviderCooling
    );
    drop(probe);
    let probe = pool.acquire(&p).await.unwrap();
    probe.finish(None, 15);
    assert_eq!(pool.circuit(&p.id), CircuitStateView::Closed);
}

#[tokio::test]
async fn queued_acquisition_wakes_on_challenge() {
    let pool = ProviderPool::new();
    let mut p = margin_core::builtin_providers().remove("openai").unwrap();
    p.max_concurrency = 1;
    p.rate_limit_rps = 0.;
    let first = pool.acquire(&p).await.unwrap();
    let second = pool.acquire(&p);
    tokio::pin!(second);
    assert!(futures_util::poll!(&mut second).is_pending());
    first.finish(Some(&http_error(403, "challenge", None)), 1);
    assert_eq!(second.await.err().unwrap().code, ErrorCode::ProviderCooling);
}
