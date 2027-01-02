use margin_contract::*;
use margin_core::{glossary::*, prompt::*, temperature::*, *};
use serde_json::{json, Value};
use std::{sync::Arc, time::Duration};
fn fixture(name: &str) -> Value {
    serde_json::from_str(match name {
        "routing" => include_str!("../../../contracts/fixtures/routing.json"),
        "migration" => include_str!("../../../contracts/fixtures/migration.json"),
        "codecs" => include_str!("../../../contracts/fixtures/codecs.json"),
        _ => unreachable!(),
    })
    .unwrap()
}
fn request() -> TranslationRequest {
    serde_json::from_value(
        json!({"runId":"run","scene":"selection","sourceText":"Use Alpha","targetLang":"zh-CN"}),
    )
    .unwrap()
}
#[test]
fn scene_routing_and_direct_plain_are_independent() {
    let f = fixture("routing");
    let mut s = default_desktop_settings();
    s.routing = serde_json::from_value(f["routing"].clone()).unwrap();
    for id in ["main", "read", "draft", "vision"] {
        let mut p = builtin_providers()["openai"].clone();
        p.id = id.into();
        p.assistant_id = Some("builtin-yaml".into());
        s.providers.insert(id.into(), p);
    }
    for case in f["cases"].as_array().unwrap() {
        let mut r = request();
        r.scene = serde_json::from_value(case[0].clone()).unwrap();
        assert_eq!(
            resolve_provider_for_scene(&s, r.scene, None).unwrap().id,
            case[1]
        );
        let prompt = PromptEngine::build(&s, &r, &GlossaryMatches::default());
        if r.scene == TranslationScene::Vision {
            assert_eq!(prompt.mode, PromptMode::Vision);
        } else {
            assert_eq!(prompt.mode, PromptMode::DirectPlain);
            assert_eq!(prompt.user, r.source_text);
            assert!(!prompt.system.contains("yaml"));
        }
    }
    assert_eq!(
        resolve_provider_for_scene(&s, TranslationScene::Launcher, Some("draft"))
            .unwrap()
            .id,
        "draft"
    );
    assert!(resolve_provider_for_scene(&s, TranslationScene::Selection, Some("missing")).is_err());
}
#[test]
fn bidirectional_web_threshold_and_scripts() {
    for case in fixture("routing")["directions"].as_array().unwrap() {
        let c = |i: usize| case[i].as_str().unwrap();
        assert_eq!(
            resolve_bidirectional_target(c(0), c(1), c(2)),
            c(3),
            "{case}"
        );
    }
}
#[test]
fn all_prompt_modes_inject_effective_style_and_terms() {
    let (mut s, _) = apply_import(
        &default_desktop_settings(),
        &fixture("migration")["v2"].to_string(),
        true,
        false,
    )
    .unwrap();
    let mut r = request();
    let matched = match_glossary(&r.source_text, &s.glossary, None);
    for (scene, action) in [
        (TranslationScene::Vision, TranslationAction::Translate),
        (TranslationScene::Launcher, TranslationAction::Explain),
        (TranslationScene::Selection, TranslationAction::Summarize),
        (TranslationScene::QuickWindow, TranslationAction::Translate),
    ] {
        r.scene = scene;
        r.action = action;
        let p = PromptEngine::build(&s, &r, &matched);
        assert!(p.system.contains("Alpha → 甲") && p.system.contains("Short sentences."));
    }
    s.desktop.inherit_web_style_guide = false;
    assert_eq!(effective_style_guide(&s), "");
    s.desktop.desktop_style_guide = Some("Formal".into());
    assert_eq!(effective_style_guide(&s), "Formal");
}
#[test]
fn v2_overlay_preserves_web_fields_without_touching_desktop() {
    let mut s = default_desktop_settings();
    s.desktop.browser_auto_yield = false;
    s.desktop.smart_clipboard_enabled = false;
    s.desktop.hotkeys.quick_window = "Alt+Q".into();
    let raw = fixture("migration")["v2"].to_string();
    let (merged, diff) = apply_import(&s, &raw, true, false).unwrap();
    assert_eq!(diff.providers_added, 2);
    assert!(!diff.has_secrets);
    assert_eq!(diff.routing_changed, 2);
    assert_eq!(diff.glossary_added, 1);
    assert_eq!(merged.desktop, s.desktop);
    assert_eq!(
        merged.providers["main"].thinking_policy,
        ThinkingPolicy::Low
    );
    assert_eq!(
        merged.providers["backup"].thinking_policy,
        ThinkingPolicy::Enabled {
            budget_tokens: Some(1500)
        }
    );
    assert_eq!(merged.providers["main"].max_subtitle_batch_count, Some(17));
    assert_eq!(merged.assistants["editor"].max_subtitle_batch_count, 13);
    assert_eq!(
        merged.providers["main"].fallback_provider_id.as_deref(),
        Some("backup")
    );
    assert_eq!(merged.ui_color_mode, UiColorMode::Night);
    assert_eq!(merged.prompt_system_version, Some(7));
    assert_eq!(merged.enabled_glossary_packs, ["dev-cloud-web"]);
    assert_eq!(merged.input.target_lang, "ja");
    assert_eq!(merged.selection, s.selection);
    assert_eq!(merged.routing.selection, "backup");
    let second = preview_import(&merged, &raw).unwrap();
    assert!(second.rows.iter().all(|r| r.kind == "same"));
}
#[test]
fn browser_sync_only_shares_input_languages_not_desktop_triggers() {
    let desktop = default_desktop_settings();
    let raw = json!({
        "schemaVersion": 2,
        "selection": {"enabled": false, "triggerMode": "off"},
        "input": {"enabled": false, "tripleSpaceTrigger": false, "tripleSpaceWindowMs": 99,
                  "targetLang": "ja", "fallbackTargetLang": "fr"}
    });
    let (merged, diff) = apply_import(&desktop, &raw.to_string(), true, false).unwrap();
    assert!(merged.selection.enabled);
    assert_eq!(merged.selection.trigger_mode, SelectionTriggerMode::Icon);
    assert!(merged.input.enabled && merged.input.triple_space_trigger);
    assert_eq!(
        merged.input.triple_space_window_ms,
        desktop.input.triple_space_window_ms
    );
    assert_eq!(merged.input.target_lang, "ja");
    assert_eq!(merged.input.fallback_target_lang, "fr");
    assert_eq!(diff.rows.len(), 2);
}
#[test]
fn browser_sync_requires_studio_for_credentials_and_destination_changes() {
    let (settings, _) = apply_import(
        &default_desktop_settings(),
        &fixture("migration")["v2"].to_string(),
        true,
        false,
    )
    .unwrap();
    let preview = |v: Value| preview_import(&settings, &v.to_string()).unwrap();
    let mut provider = serde_json::to_value(&settings.providers["main"]).unwrap();
    let sync = |p: &Value| preview(json!({"schemaVersion":2,"providers":{"main":p}}));
    assert!(!requires_studio_confirmation(&sync(&provider)));
    assert!(!requires_studio_confirmation(&preview(
        json!({"schemaVersion":2,"targetLang":"fr"})
    )));
    for payload in [
        json!({"schemaVersion":2,"providers":{"local":{"baseUrl":"http://localhost:9000","model":"test"}}}),
        json!({"schemaVersion":2,"routing":{"selection":"main"}}),
    ] {
        let diff = preview(payload);
        assert!(!diff.has_secrets && diff.endpoint_change_warnings.is_empty());
        assert!(requires_studio_confirmation(&diff));
    }
    provider["fallbackProviderId"] = Value::Null;
    let fallback = sync(&provider);
    assert_eq!(fallback.routing_changed, 1);
    assert!(requires_studio_confirmation(&fallback));
    for diff in [
        SyncPreviewDiff {
            has_secrets: true,
            ..Default::default()
        },
        SyncPreviewDiff {
            endpoint_change_warnings: vec!["changed".into()],
            ..Default::default()
        },
    ] {
        assert!(requires_studio_confirmation(&diff));
    }
}
#[test]
fn legacy_envelope_migration() {
    let (s, d) = apply_import(
        &default_desktop_settings(),
        &fixture("migration")["legacy"].to_string(),
        true,
        false,
    )
    .unwrap();
    assert_eq!(d.schema_version, 1);
    assert_eq!(s.routing.webpage, "translator");
    assert_eq!(s.routing.input, "other");
    assert_eq!(
        s.providers["translator"].thinking_policy,
        ThinkingPolicy::Disabled
    );
    assert_eq!(s.providers["translator"].max_subtitle_batch_count, Some(12));
    assert_eq!(
        s.providers["other"].thinking_policy,
        ThinkingPolicy::ProviderDefault
    );
    assert_eq!(s.providers["other"].endpoints.len(), 2);
    assert_eq!(s.assistants["author"].codec, PromptCodecId::Delimiter);
    assert_eq!(s.input.target_lang, "ko");
    assert!(s.input.enabled && s.input.triple_space_trigger);
    assert_eq!(s.selection, SelectionSettings::default());
    assert!(s
        .glossary
        .iter()
        .any(|e| e.k == "Margin" && e.v.is_empty() && e.domain.as_deref() == Some("example.test")));
}
#[test]
fn reject_future_versions_even_under_envelopes() {
    let s = default_desktop_settings();
    for raw in [
        fixture("migration")["future"].clone(),
        json!({"schemaVersion":4,"config":{"schemaVersion":2}}),
        json!({"config":{"schemaVersion":5}}),
    ] {
        let diff = preview_import(&s, &raw.to_string()).unwrap();
        assert!(!diff.unsupported_fields.is_empty());
        assert!(apply_import(&s, &raw.to_string(), true, true).is_err());
    }
}
#[test]
fn endpoint_or_protocol_change_never_inherits_secrets_without_consent() {
    let mut raw = fixture("migration")["v2"]["localConfig"]["config"].clone();
    let (mut current, _) =
        apply_import(&default_desktop_settings(), &raw.to_string(), true, false).unwrap();
    let p = current.providers.get_mut("main").unwrap();
    p.api_keys = vec!["synthetic-private".into()];
    p.extra_headers
        .insert("Authorization".into(), "synthetic-header".into());
    for keys in [json!([]), json!(["<REDACTED>"])] {
        raw["providers"]["main"]["apiKeys"] = keys;
        let (s, d) = apply_import(&current, &raw.to_string(), true, false).unwrap();
        assert_eq!(s.providers["main"], current.providers["main"]);
        assert!(d.endpoint_change_warnings.is_empty());
        assert!(!serde_json::to_string(&d).unwrap().contains("synthetic"));
        assert!(d.rows.iter().any(|r| r.category == "credentials"));
        let (s, _) = apply_import(&current, &raw.to_string(), false, true).unwrap();
        assert!(s.providers["main"].api_keys.is_empty());
        for (key, value) in [
            ("baseUrl", json!("https://elsewhere.test/v1")),
            ("protocol", json!("anthropic-messages")),
            ("endpoints", json!(["https://pool.test"])),
        ] {
            let mut changed = raw.clone();
            changed["providers"]["main"][key] = value;
            let r = changed.to_string();
            let preview = preview_import(&current, &r).unwrap();
            assert_eq!(preview.endpoint_change_warnings.len(), 1);
            assert_eq!(preview.providers_updated, 1);
            for preserve in [false, true] {
                let (s, diff) = apply_import(&current, &r, preserve, false).unwrap();
                assert_eq!(s.providers["main"], current.providers["main"]);
                assert_eq!(diff.providers_updated, 0);
                let (s, _) = apply_import(&current, &r, preserve, true).unwrap();
                let p = &s.providers["main"];
                assert_eq!(json!(p)[key], changed["providers"]["main"][key]);
                assert_eq!(!p.api_keys.is_empty(), preserve);
                assert_eq!(!p.extra_headers.is_empty(), preserve);
            }
        }
    }
}
#[test]
fn explicit_key_rotation_takes_precedence_over_preservation() {
    let mut raw = fixture("migration")["v2"]["localConfig"]["config"].clone();
    let (mut current, _) =
        apply_import(&default_desktop_settings(), &raw.to_string(), true, false).unwrap();
    let p = current.providers.get_mut("main").unwrap();
    p.api_keys = vec!["old-synthetic".into()];
    p.extra_headers
        .insert("Authorization".into(), "old-header".into());
    raw["providers"]["main"]["apiKeys"] = json!(["new-synthetic"]);
    raw["providers"]["main"]["extraHeaders"] = json!({"authorization":"new-header"});
    let (s, d) = apply_import(&current, &raw.to_string(), true, false).unwrap();
    let p = &s.providers["main"];
    assert_eq!(p.api_keys, ["new-synthetic"]);
    assert_eq!(p.extra_headers.len(), 1);
    assert_eq!(p.extra_headers["authorization"], "new-header");
    assert!(d.has_secrets);
    assert!(!json!(d).to_string().contains("new-"));
}
#[test]
fn domain_word_boundaries_case_and_mt_round_trip() {
    let terms:Vec<GlossaryEntry>=serde_json::from_value(json!([{"k":"rust","v":"Rust语言","domain":"*.example.test"},{"k":"SDK","caseSensitive":true},{"k":"new","v":"新"},{"k":"New York","v":"纽约"},{"k":"skip","enabled":false}])).unwrap();
    let text = "rust rusty SDK sdk New York skip <m-g id=\"1\"/>";
    let m = match_glossary(text, &terms, Some("https://sub.example.test/path"));
    assert_eq!(m.entries.len(), 3);
    assert!(m.prompt_block().contains("Keep Original"));
    assert_eq!(
        m.restore(&m.protected_text),
        "Rust语言 rusty SDK sdk 纽约 skip <m-g id=\"1\"/>"
    );
    assert_eq!(
        match_glossary("rust", &terms, Some("badexample.test"))
            .entries
            .len(),
        0
    );
    assert_ne!(
        compute_matched_glossary_signature(&m.entries),
        compute_matched_glossary_signature(&[])
    );
}
#[test]
fn disabled_user_term_overrides_pack() {
    let mut s = default_desktop_settings();
    s.glossary[0].enabled = false;
    let terms = effective_glossary(&s);
    let m = match_glossary("LLM GitHub", &terms, None);
    assert_eq!(m.entries.len(), 1);
    assert_eq!(m.entries[0].k, "GitHub");
}
#[test]
fn yaml_strict_alignment_and_zero_hit_recovery() {
    let f = fixture("codecs");
    for c in f["validYaml"].as_array().unwrap() {
        assert_eq!(decode_yaml(c[0].as_str().unwrap(), &[1]).unwrap()[0], c[1]);
    }
    for raw in f["invalidYaml"].as_array().unwrap() {
        assert_eq!(
            decode_yaml(raw.as_str().unwrap(), &[1])
                .expect_err(raw.as_str().unwrap())
                .code,
            ErrorCode::InvalidCodecOutput
        );
    }
    assert_eq!(
        decode_yaml("- id: 2\n  trans: b\n- id: 1\n  trans: a", &[91, 92]).unwrap(),
        ["a", "b"]
    );
}
#[test]
fn json_and_plain_reject_bad_envelopes() {
    assert_eq!(
        decode_json_batch(r#"[{"id":2,"trans":"B"},{"id":1,"trans":"A"}]"#, &[1, 2]).unwrap(),
        ["A", "B"]
    );
    for s in [
        "",
        "<think>only</think>",
        "<yaml>- id: 1\n  src: no</yaml>",
        r#"[{"id":"1x","trans":"bad"}]"#,
        r#"[{"id":1,"trans":""}]"#,
        "[]",
    ] {
        assert_eq!(
            decode_plain(s).unwrap_err().code,
            ErrorCode::InvalidCodecOutput
        );
    }
}
#[test]
fn delimiter_incremental_and_final_percent() {
    for c in fixture("codecs")["delimiter"].as_array().unwrap() {
        assert_eq!(
            json!(
                decode_delimiter(c[0].as_str().unwrap(), c[1].as_u64().unwrap() as usize).unwrap()
            ),
            c[2]
        );
    }
    assert_eq!(clean_delimiter_incremental("90%\n%"), "90%");
    assert_eq!(decode_delimiter("90 %", 1).unwrap()[0], "90 %");
    assert!(decode_delimiter("text\n%%\n%%\nthree", 3).is_err());
}
#[test]
fn temperature_precedence_and_learned_guard() {
    let mut p = builtin_providers()["openai"].clone();
    let assistants = builtin_assistants();
    let a = assistants.get("builtin-yaml");
    let mut caps = ModelCapabilityEntry::default();
    assert_eq!(resolve_temperature(&p, a, &caps), Some(0.3));
    p.model = "gpt-5.1".into();
    assert_eq!(resolve_temperature(&p, a, &caps), None);
    p.temperature_policy = TemperaturePolicy::Custom {
        value: 0.6,
        force_on_reasoning: true,
    };
    assert_eq!(resolve_temperature(&p, a, &caps), Some(0.6));
    caps.supports_temperature = Some(false);
    assert_eq!(resolve_temperature(&p, a, &caps), None);
    for model in ["o3", "gpt-10", "deepseek-reasoner", "x-codex", "qwq", "r1"] {
        assert!(is_reasoning_model(model));
    }
}
#[test]
fn reasoning_policies_and_steps() {
    let mut p = builtin_providers()["openai"].clone();
    p.model = "gpt-5".into();
    let mut map = ModelCapabilityMap::default();
    let effort = |p: &ProviderConfig, map: &ModelCapabilityMap| {
        resolve_reasoning_effort(
            p,
            TranslationScene::Launcher,
            TranslationAction::Translate,
            &map.get("x").cloned().unwrap_or_default(),
        )
    };
    assert_eq!(effort(&p, &map), Some("none"));
    p.thinking_policy = ThinkingPolicy::Low;
    assert_eq!(effort(&p, &map), Some("low"));
    p.thinking_policy = ThinkingPolicy::Disabled;
    assert!(!record_rejection(
        &mut map,
        "x",
        401,
        "reasoning_effort",
        false,
        Some("none")
    ));
    assert!(record_rejection(
        &mut map,
        "x",
        400,
        "invalid value reasoning_effort none",
        false,
        Some("none")
    ));
    assert_eq!(effort(&p, &map), Some("low"));
    assert!(record_rejection(
        &mut map,
        "x",
        422,
        "unknown parameter reasoning_effort",
        false,
        Some("low")
    ));
    assert_eq!(effort(&p, &map), None);
}
#[test]
fn opaque_cache_keys_and_l1_ttl_lru() {
    let s = default_desktop_settings();
    let p = &s.providers["google-free"];
    let mut r = request();
    let key = cache_key(p, &r, "a", "style", "2");
    assert_eq!(key.len(), 64);
    assert!(!key.contains(&r.source_text));
    r.action = TranslationAction::Explain;
    assert_ne!(key, cache_key(p, &r, "a", "style", "2"));
    let c = TranslationCache::default();
    c.put(&key, "expired", Duration::ZERO);
    assert_eq!(c.get(&key), None);
    for i in 0..2000 {
        c.put(&i.to_string(), "value", Duration::from_secs(60));
    }
    assert!(c.get("0").is_some());
    c.put("new", "value", Duration::from_secs(60));
    assert!(c.get("1").is_none());
}
#[test]
fn l2_expiry_not_reset_on_promotion() {
    struct Expired;
    impl PersistentCacheBackend for Expired {
        fn get(&self, _: &str) -> Option<(String, i64)> {
            Some(("old".into(), 0))
        }
        fn put(&self, _: &str, _: &str, _: i64) {}
        fn clear(&self) {}
    }
    let cache = TranslationCache::with_backend(Arc::new(Expired));
    assert_eq!(cache.get("key"), None);
}
#[test]
fn provider_view_and_errors_hide_secrets() {
    let mut p = builtin_providers()["openai"].clone();
    p.api_keys.push("sk-synthetic1234".into());
    p.base_url = "https://alice:pwd@example.test/private?token=hidden".into();
    let out = serde_json::to_string(&redacted_provider_view(&p, CircuitStateView::Closed)).unwrap();
    assert!(out.contains("sk-••••1234"));
    let err = redact_error(&format!(
        "{} sk-synthetic1234 Authorization: Bearer abcsecret",
        p.base_url
    ));
    for value in [
        "alice",
        "pwd",
        "private",
        "hidden",
        "synthetic",
        "abcsecret",
    ] {
        assert!(!out.contains(value) && !err.contains(value));
    }
}
