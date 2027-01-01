use crate::{
    atomic::{cleanup_stale_temps, write_atomic},
    dpapi, EncryptedL2Cache,
};
use margin_contract::{DesktopSettings, ModelCapabilityMap, ProviderConfig, RuntimeStatusSnapshot};
use serde::{de::DeserializeOwned, Serialize};
use serde_json::{json, Value};
use std::{
    collections::{BTreeMap, HashSet},
    env, fs, io,
    path::{Path, PathBuf},
    sync::{Arc, Mutex},
};

#[derive(Clone)]
enum Field {
    Key(usize),
    Header(String),
    Endpoint(usize),
    BaseUrl,
}

// Only the store sees these blobs. The masked baseline distinguishes a preference
// edit from a replacement of a partly readable key/endpoint list.
#[derive(Clone)]
struct ForeignProvider {
    masked: ProviderConfig,
    blobs: Vec<(Field, String)>,
}
impl ForeignProvider {
    fn restore(&mut self, current: &ProviderConfig, sealed: &mut ProviderConfig) -> bool {
        let old = &self.masked;
        // Never attach an opaque credential to a newly configured destination.
        if old.protocol != current.protocol
            || old.preset != current.preset
            || old.base_url != current.base_url
            || old.endpoints != current.endpoints
        {
            return false;
        }
        // Slots are in source order. Insertions reconstruct mixed readable/foreign arrays.
        self.blobs.retain(|(field, blob)| {
            match field {
                Field::Key(i) if old.api_keys == current.api_keys => {
                    sealed.api_keys.insert(*i, blob.clone())
                }
                Field::Header(name)
                    if current
                        .extra_headers
                        .get(name)
                        .is_some_and(String::is_empty) =>
                {
                    sealed.extra_headers.insert(name.clone(), blob.clone());
                }
                Field::Endpoint(i) => sealed.endpoints.insert(*i, blob.clone()),
                Field::BaseUrl => sealed.base_url.clone_from(blob),
                _ => return false,
            }
            true
        });
        !self.blobs.is_empty()
    }
}

type Foreign = BTreeMap<String, ForeignProvider>;

#[derive(Clone)]
pub struct SettingsStore {
    roaming: PathBuf,
    local: PathBuf,
    legacy: PathBuf,
    foreign: Arc<Mutex<Foreign>>,
}
impl std::fmt::Debug for SettingsStore {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("SettingsStore")
            .field("roaming", &self.roaming)
            .field("local", &self.local)
            .finish_non_exhaustive()
    }
}
fn read_json<T: DeserializeOwned>(path: &Path) -> io::Result<T> {
    let data = fs::read(path)?;
    serde_json::from_slice(data.strip_prefix(&[0xef, 0xbb, 0xbf]).unwrap_or(&data))
        .map_err(|_| io::Error::new(io::ErrorKind::InvalidData, "invalid settings document"))
}
fn save_json(path: &Path, v: &impl Serialize) -> io::Result<()> {
    write_atomic(path, &serde_json::to_vec_pretty(v)?)
}
fn data_dir(var: &str) -> io::Result<PathBuf> {
    env::var_os(var)
        .filter(|v| !v.is_empty())
        .map(|v| PathBuf::from(v).join("MarginDesktop"))
        .ok_or_else(|| io::Error::new(io::ErrorKind::NotFound, format!("missing {var}")))
}
impl SettingsStore {
    pub fn new() -> io::Result<Self> {
        if let Some(dir) = env::var_os("MARGIN_DESKTOP_DATA_DIR").filter(|p| !p.is_empty()) {
            return Self::at(&dir, &dir);
        }
        Self::at(data_dir("APPDATA")?, data_dir("LOCALAPPDATA")?)
    }
    /// Paths are app-specific roots, not the AppData parents. No environment mutation in tests.
    pub fn at(roaming_root: impl AsRef<Path>, local_root: impl AsRef<Path>) -> io::Result<Self> {
        let store = Self {
            roaming: roaming_root.as_ref().join("v2"),
            local: local_root.as_ref().into(),
            legacy: roaming_root.as_ref().join("settings.json"),
            foreign: Arc::default(),
        };
        for dir in [&store.roaming, &store.local, &store.local.join("cache")] {
            fs::create_dir_all(dir)?;
            cleanup_stale_temps(dir)?;
        }
        Ok(store)
    }
    pub fn roaming_dir(&self) -> &Path {
        &self.roaming
    }
    pub fn local_dir(&self) -> &Path {
        &self.local
    }
    pub fn load(&self) -> io::Result<DesktopSettings> {
        let mut foreign = self.foreign.lock().unwrap();
        let path = self.roaming.join("settings.json");
        if path.try_exists()? {
            let mut settings = read_json(&path)?;
            *foreign = unlock(&mut settings);
            return Ok(settings);
        }
        let state = self.roaming.join("migration-state.json");
        if !self.legacy.try_exists()? || state.try_exists()? {
            foreign.clear();
            return Ok(margin_core::default_desktop_settings());
        }
        let raw: Value = read_json(&self.legacy)?;
        let mut settings = migrate(raw.clone())?;
        let mut migrated = unlock(&mut settings);
        let unavailable: Vec<_> = migrated.keys().cloned().collect();
        // The canonical v2 file is the commit point. Never replace or edit v1, even
        // for a foreign-user profile or a partially written migration marker.
        self.save_sealed(&settings, &mut migrated, None)?;
        *foreign = migrated;
        save_json(
            &state,
            &json!({
                "from":"v1", "completedAtUtc":chrono::Utc::now().to_rfc3339(),
                "unavailableProviders":unavailable,
                "customBlockedProcesses":raw["boundaries"]["customBlockedProcesses"],
                "dedicatedVisionProviderId":raw["dedicatedVisionProviderId"],
                "dedicatedVisionModel":raw["dedicatedVisionModel"]
            }),
        )?;
        Ok(settings)
    }
    pub fn custom_blocked_processes(&self) -> io::Result<Vec<String>> {
        let p = self.roaming.join("migration-state.json");
        if !p.try_exists()? {
            return Ok(vec![]);
        }
        let state: Value = read_json(&p)?;
        Ok(state["customBlockedProcesses"]
            .as_array()
            .into_iter()
            .flatten()
            .filter_map(|s| s.as_str().map(String::from))
            .collect())
    }
    pub fn save(&self, s: &DesktopSettings) -> io::Result<()> {
        self.save_sealed(s, &mut self.foreign.lock().unwrap(), None)
    }
    /// Both Studio confirmation and Chrome ApplySync use this commit point.
    /// Preserve the original encrypted document byte-for-byte; fail closed on backup errors.
    pub fn save_import(&self, s: &DesktopSettings, replaced: &HashSet<String>) -> io::Result<()> {
        let mut foreign = self.foreign.lock().unwrap();
        match fs::read(self.roaming.join("settings.json")) {
            Ok(bytes) => write_atomic(&self.roaming.join("settings.json.bak"), &bytes)?,
            Err(e) if e.kind() == io::ErrorKind::NotFound => (),
            Err(e) => return Err(e),
        }
        self.save_sealed(s, &mut foreign, Some(replaced))
    }
    fn save_sealed(
        &self,
        s: &DesktopSettings,
        foreign: &mut Foreign,
        replaced: Option<&HashSet<String>>,
    ) -> io::Result<()> {
        let mut sealed = s.clone();
        for provider in sealed.providers.values_mut() {
            // Protect every URL and header: path segments and vendor-defined header
            // names may carry credentials even without an obvious token marker.
            for field in provider
                .api_keys
                .iter_mut()
                .chain(provider.extra_headers.values_mut())
                .chain(provider.endpoints.iter_mut())
                .chain(std::iter::once(&mut provider.base_url))
            {
                *field = dpapi::protect(field)?
            }
        }
        let mut remaining = foreign.clone();
        remaining.retain(|id, pending| {
            if replaced.is_some_and(|ids| ids.contains(id)) {
                return false;
            }
            sealed
                .providers
                .get_mut(id)
                .is_some_and(|p| pending.restore(&s.providers[id], p))
        });
        save_json(&self.roaming.join("settings.json"), &sealed)?;
        // Failed writes must not discard the only in-process copy of an opaque field.
        *foreign = remaining;
        Ok(())
    }
    pub fn load_capabilities(&self) -> io::Result<ModelCapabilityMap> {
        let p = self.roaming.join("capabilities.json");
        if !p.try_exists()? {
            return Ok(ModelCapabilityMap::default());
        }
        read_json(&p)
    }
    pub fn save_capabilities(&self, map: &ModelCapabilityMap) -> io::Result<()> {
        save_json(&self.roaming.join("capabilities.json"), map)
    }
    pub fn load_runtime_status(&self) -> io::Result<RuntimeStatusSnapshot> {
        read_json(&self.local.join("runtime-status.json"))
    }
    pub fn save_runtime_status(&self, s: &RuntimeStatusSnapshot) -> io::Result<()> {
        save_json(&self.local.join("runtime-status.json"), s)
    }
    pub fn open_cache(&self) -> io::Result<EncryptedL2Cache> {
        EncryptedL2Cache::open(self.local.join("cache/l2.dpapi.json"))
    }
}
fn unlock(s: &mut DesktopSettings) -> Foreign {
    let mut foreign = Foreign::new();
    for (id, p) in &mut s.providers {
        let mut blobs = Vec::new();
        let mut reveal = |field: Field, value: &mut String| match dpapi::unprotect(value) {
            Ok(plain) if !plain.trim_start().starts_with("dpapi:") => {
                *value = plain;
                true
            }
            _ => {
                blobs.push((field, std::mem::take(value)));
                false
            }
        };
        for (values, slot) in [
            (&mut p.api_keys, Field::Key as fn(usize) -> Field),
            (&mut p.endpoints, Field::Endpoint),
        ] {
            let mut index = 0;
            values.retain_mut(|value| {
                let readable = reveal(slot(index), value);
                let visible = !value.trim().is_empty();
                if visible || !readable {
                    index += 1;
                }
                visible
            });
        }
        for (name, value) in &mut p.extra_headers {
            reveal(Field::Header(name.clone()), value);
        }
        reveal(Field::BaseUrl, &mut p.base_url);
        if !blobs.is_empty() {
            p.enabled = false;
            foreign.insert(
                id.clone(),
                ForeignProvider {
                    masked: p.clone(),
                    blobs,
                },
            );
        }
    }
    foreign
}
fn migrate(mut raw: Value) -> io::Result<DesktopSettings> {
    match raw["uiColorMode"].as_str() {
        Some("dark") => raw["uiColorMode"] = json!("night"),
        Some("light") => raw["uiColorMode"] = json!("paper"),
        _ => {}
    }
    if let Some(providers) = raw.get_mut("providers").and_then(Value::as_object_mut) {
        for (id, row) in providers {
            let obj = row.as_object_mut().ok_or(io::ErrorKind::InvalidData)?;
            obj.insert("id".into(), json!(id));
            if let Some(keys) = obj.remove("encryptedApiKeys") {
                obj.insert("apiKeys".into(), keys);
            }
            if let Some(Value::String(keys)) = obj.get("apiKeys") {
                let values = json!(keys
                    .split([',', '\n', '\r', ';'])
                    .map(str::trim)
                    .collect::<Vec<_>>());
                obj.insert("apiKeys".into(), values);
            }
        }
    }
    let mut s: DesktopSettings = serde_json::from_value(raw.clone()).map_err(|_| {
        io::Error::new(
            io::ErrorKind::InvalidData,
            "invalid v1 settings; original retained",
        )
    })?;
    let h = &mut s.desktop.hotkeys;
    for (old, dst) in [
        ("screenRegion", &mut h.region_translate),
        ("directSelection", &mut h.direct_selection),
        ("quickWindow", &mut h.quick_window),
        ("inputTranslate", &mut h.input_quick_translate),
    ] {
        if let Some(val) = raw["hotkeys"][old].as_str() {
            *dst = val.to_string()
        }
    }
    let d = &mut s.desktop;
    for (old, dst) in [
        ("browserAutoYield", &mut d.browser_auto_yield),
        (
            "tripleSpaceSafetyBlacklist",
            &mut d.suppress_triple_space_in_sensitive_apps,
        ),
        ("clipboardFallback", &mut d.smart_clipboard_enabled),
        ("autoStartInTray", &mut d.start_with_windows),
    ] {
        if let Some(val) = raw["boundaries"][old].as_bool() {
            *dst = val
        }
    }
    if let Some(b) = raw["smartClipboardEnabled"].as_bool() {
        d.smart_clipboard_enabled = b
    }
    if let Some(id) = raw["dedicatedVisionProviderId"]
        .as_str()
        .filter(|id| !id.is_empty())
    {
        if let Some(p) = s.providers.get_mut(id) {
            s.routing.image = id.into();
            p.supports_vision = true;
        }
    }
    if !s.providers.contains_key("google-free") {
        if let Some(p) = margin_core::builtin_providers().remove("google-free") {
            s.providers.insert(p.id.clone(), p);
        }
    }
    for id in s.providers.keys() {
        if !s.provider_order.contains(id) {
            s.provider_order.push(id.clone())
        }
    }
    Ok(s)
}
#[cfg(all(test, windows))]
mod tests {
    use super::*;
    #[test]
    fn import_backup_is_exact_and_failure_prevents_overwrite() {
        let d = crate::tests::Dir::new();
        let store = SettingsStore::at(&d.0, &d.0).unwrap();
        let path = store.roaming.join("settings.json");
        let bak = store.roaming.join("settings.json.bak");
        let mut s: DesktopSettings = serde_json::from_value(json!({})).unwrap();
        store.save_import(&s, &HashSet::new()).unwrap();
        assert!(!bak.exists());
        let original = fs::read(&path).unwrap();
        s.target_lang = "fr".into();
        store.save_import(&s, &HashSet::new()).unwrap();
        assert_eq!(fs::read(&bak).unwrap(), original);
        let second = fs::read(&path).unwrap();
        s.target_lang = "de".into();
        store.save_import(&s, &HashSet::new()).unwrap();
        assert_eq!(fs::read(&bak).unwrap(), second);
        fs::remove_file(&bak).unwrap();
        fs::create_dir(&bak).unwrap();
        s.target_lang = "es".into();
        assert!(store.save_import(&s, &HashSet::new()).is_err());
        assert_eq!(store.load().unwrap().target_lang, "de");
    }

    #[test]
    fn foreign_fields_survive_preferences_but_not_rotation_or_deletion() {
        let d = crate::tests::Dir::new();
        let store = SettingsStore::at(&d.0, &d.0).unwrap();
        let path = store.roaming.join("settings.json");
        let local = dpapi::protect("local").unwrap();
        let blank = dpapi::protect("  ").unwrap();
        let raw = json!({"providers":{
            "p":{"id":"p", "apiKeys":[blank,"dpapi:v1:!a",local,"dpapi:v1:!b"],
            "baseUrl":"dpapi:v1:!url", "endpoints":["dpapi:v1:!pool"],
            "extraHeaders":{"X-Key":"dpapi:v1:!header","X-Remove":"dpapi:v1:!delete"}},
            "other":{"id":"other", "apiKeys":["dpapi:v1:!other"]}
        }});
        save_json(&path, &raw).unwrap();
        let mut s = store.load().unwrap();
        assert!(!json!(s).to_string().contains(dpapi::PREFIX));
        assert!(!s.providers["p"].enabled);
        assert_eq!(s.providers["p"].api_keys, ["local"]);
        s.desktop.paused_hooks = !s.desktop.paused_hooks;
        store.clone().save(&s).unwrap();
        store.save(&s).unwrap();
        let disk: Value = read_json(&path).unwrap();
        let p = &disk["providers"]["p"];
        assert_eq!(p["apiKeys"][0], "dpapi:v1:!a");
        assert_eq!(p["apiKeys"][2], "dpapi:v1:!b");
        assert_eq!(
            dpapi::unprotect(p["apiKeys"][1].as_str().unwrap()).unwrap(),
            "local"
        );
        for field in ["baseUrl", "endpoints", "extraHeaders"] {
            assert_eq!(p[field], raw["providers"]["p"][field]);
        }
        assert_eq!(store.load().unwrap(), s);
        let p = s.providers.get_mut("p").unwrap();
        p.api_keys = vec!["replacement".into()];
        p.extra_headers.insert("X-Key".into(), "replacement".into());
        p.extra_headers.remove("X-Remove");
        let removed = s.providers.remove("other").unwrap();
        store.save(&s).unwrap();
        s.providers.insert("other".into(), removed);
        store.save(&s).unwrap();
        let disk = fs::read_to_string(&path).unwrap();
        for marker in ["!a", "!b", "!header", "!delete", "!other", "replacement"] {
            assert!(!disk.contains(marker));
        }
        assert!(disk.contains("!url") && disk.contains("!pool"));
        assert_eq!(
            store.load().unwrap().providers["p"].api_keys,
            ["replacement"]
        );
    }

    #[test]
    fn failed_rotation_does_not_forget_foreign_keys() {
        use std::os::windows::fs::OpenOptionsExt;
        let d = crate::tests::Dir::new();
        let store = SettingsStore::at(&d.0, &d.0).unwrap();
        let path = store.roaming.join("settings.json");
        save_json(
            &path,
            &json!({"providers":{"p":{"id":"p","apiKeys":["dpapi:v1:!key"]}}}),
        )
        .unwrap();
        let current = store.load().unwrap();
        let mut rotated = current.clone();
        rotated.providers.get_mut("p").unwrap().api_keys = vec!["new".into()];
        let lock = fs::File::options()
            .read(true)
            .share_mode(0)
            .open(&path)
            .unwrap();
        assert!(store.save(&rotated).is_err());
        drop(lock);
        store.save(&current).unwrap();
        assert!(fs::read_to_string(path).unwrap().contains("dpapi:v1:!key"));
    }

    #[test]
    fn import_consent_cannot_reattach_hidden_credentials() {
        use margin_core::importer::plan_import;
        let d = crate::tests::Dir::new();
        let store = SettingsStore::at(&d.0, &d.0).unwrap();
        let path = store.roaming.join("settings.json");
        let original = json!({"providers":{
            "p":{"id":"p", "baseUrl":"https://old.test", "apiKeys":["dpapi:v1:!p"]},
            "other":{"id":"other", "apiKeys":["dpapi:v1:!other"]}
        }});
        for (url, preserve, allow, retained) in [
            ("https://new.test", false, false, true),
            ("https://new.test", false, true, false),
            ("https://new.test", true, true, false),
            ("https://old.test", false, true, false),
            ("https://old.test", true, false, true),
        ] {
            save_json(&path, &original).unwrap();
            let current = store.load().unwrap();
            let raw = json!({"schemaVersion":2,"providers":{"p":{"baseUrl":url,"apiKeys":[]}}});
            let plan = plan_import(&current, &raw.to_string(), preserve, allow).unwrap();
            store
                .save_import(&plan.settings, &plan.replaced_credentials)
                .unwrap();
            let disk = fs::read_to_string(&path).unwrap();
            assert_eq!(disk.contains("!p"), retained);
            assert!(disk.contains("!other"));
        }
    }

    #[test]
    fn rollback_and_protection() {
        let d = crate::tests::Dir::new();
        let store = SettingsStore::at(&d.0, &d.0).unwrap();
        let key = dpapi::protect("secret-key").unwrap();
        let legacy = json!({
            "providers":{
                "p":{"encryptedApiKeys":[key],"baseUrl":"https://api/?token=hidden",
                     "endpoints":["https://host/path-secret"],"extraHeaders":{"X-Private":"header-secret"}},
                "foreign":{"encryptedApiKeys":["dpapi:v1:xxxx"]}
            },
            "hotkeys":{"screenRegion":"Alt+R"},"uiColorMode":"dark",
            "boundaries":{"clipboardFallback":false,"browserAutoYield":false,"customBlockedProcesses":["test"]},
            "glossary":[{"k":"cat","v":"猫"}]
        });
        save_json(&store.legacy, &legacy).unwrap();
        let orig = fs::read(&store.legacy).unwrap();
        let s = store.load().unwrap();
        assert_eq!(s.providers["p"].api_keys, ["secret-key"]);
        assert!(!s.providers["foreign"].enabled && s.providers["foreign"].api_keys.is_empty());
        assert_eq!(s.desktop.hotkeys.region_translate, "Alt+R");
        assert_eq!(s.ui_color_mode, margin_contract::UiColorMode::Night);
        assert!(!s.desktop.smart_clipboard_enabled && !s.desktop.browser_auto_yield);
        assert_eq!(store.custom_blocked_processes().unwrap(), ["test"]);
        assert_eq!(s.glossary[0].v, "猫");
        assert_eq!(fs::read(&store.legacy).unwrap(), orig);
        let disk = fs::read_to_string(store.roaming.join("settings.json")).unwrap();
        for secret in [
            "secret-key",
            "header-secret",
            "path-secret",
            "hidden",
            key.as_str(),
        ] {
            assert!(!disk.contains(secret))
        }
        assert!(disk.contains("dpapi:v1:xxxx"));
        assert_eq!(store.load().unwrap(), s);
    }
}
