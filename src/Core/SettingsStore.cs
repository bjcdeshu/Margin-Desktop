using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using MarginDesktop.Contracts;
using Microsoft.Win32;

namespace MarginDesktop.Core
{
    public sealed class SettingsStore : ISettingsService
    {
        public const string DataDirEnvVar = "MARGIN_DESKTOP_DATA_DIR";
        private const string AutoStartRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "MarginDesktop";

        private readonly object _syncLock = new object();
        private readonly string _dataDirectory;
        private readonly string _settingsFilePath;
        private readonly string _capabilitiesFilePath;

        private DesktopSettingsData _current;
        private Dictionary<string, ModelCapabilityRecord> _capabilities;

        public event EventHandler SettingsChanged;

        public SettingsStore(string explicitDataDirectory = null)
        {
            _dataDirectory = ResolveDataDirectory(explicitDataDirectory);
            _settingsFilePath = Path.Combine(_dataDirectory, "settings.json");
            _capabilitiesFilePath = Path.Combine(_dataDirectory, "model-capabilities.json");
            _capabilities = new Dictionary<string, ModelCapabilityRecord>(StringComparer.Ordinal);
            _current = LoadFromDiskInternal();
            LoadCapabilitiesInternal();
        }

        public string DataDirectory
        {
            get { return _dataDirectory; }
        }

        public string SettingsFilePath
        {
            get { return _settingsFilePath; }
        }

        public string CapabilitiesFilePath
        {
            get { return _capabilitiesFilePath; }
        }

        public static string ResolveDataDirectory(string explicitDirectory = null)
        {
            if (!string.IsNullOrWhiteSpace(explicitDirectory))
            {
                return Path.GetFullPath(explicitDirectory.Trim());
            }
            string envDir = Environment.GetEnvironmentVariable(DataDirEnvVar);
            if (!string.IsNullOrWhiteSpace(envDir))
            {
                return Path.GetFullPath(envDir.Trim());
            }
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "MarginDesktop");
        }

        public DesktopSettingsData GetSnapshot()
        {
            lock (_syncLock)
            {
                return _current.Clone();
            }
        }

        public void Save(DesktopSettingsData nextSettings, bool syncRegistryAutoStart = false)
        {
            if (nextSettings == null)
            {
                throw new ArgumentNullException("nextSettings");
            }

            DesktopSettingsData cleanClone = nextSettings.Clone();
            EnsureGoogleFreeFallback(cleanClone);

            lock (_syncLock)
            {
                Directory.CreateDirectory(_dataDirectory);
                var diskObject = SerializeSettingsWithDpapi(cleanClone);
                string json = JsonHelper.SerializePretty(diskObject);
                WriteFileAtomically(_settingsFilePath, json);
                _current = cleanClone;
            }

            if (syncRegistryAutoStart)
            {
                TrySyncAutoStartRegistry(cleanClone.Boundaries != null && cleanClone.Boundaries.AutoStartInTray);
            }

            RaiseSettingsChanged();
        }

        public ConfigImportResultData ImportAndSaveMarginJson(string rawJson)
        {
            DesktopSettingsData baseSnapshot = GetSnapshot();
            ConfigImportResultData imported = MarginConfigImporter.ImportJson(rawJson, baseSnapshot);

            // Preserve existing DPAPI secrets for matching provider IDs when importing a <REDACTED> shareable config
            foreach (var kv in imported.Settings.Providers)
            {
                ProviderConfigData nextProv = kv.Value;
                ProviderConfigData prevProv;
                if (baseSnapshot.Providers != null && baseSnapshot.Providers.TryGetValue(kv.Key, out prevProv) && prevProv != null)
                {
                    if ((nextProv.ApiKeys == null || nextProv.ApiKeys.Count == 0) &&
                        prevProv.ApiKeys != null && prevProv.ApiKeys.Count > 0)
                    {
                        nextProv.ApiKeys = new List<string>(prevProv.ApiKeys);
                    }
                    if (!string.IsNullOrEmpty(nextProv.BaseUrl) &&
                        nextProv.BaseUrl.IndexOf(DpapiSecretProtector.RedactedPlaceholder, StringComparison.OrdinalIgnoreCase) >= 0 &&
                        !string.IsNullOrEmpty(prevProv.BaseUrl) &&
                        prevProv.BaseUrl.IndexOf(DpapiSecretProtector.RedactedPlaceholder, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        nextProv.BaseUrl = prevProv.BaseUrl;
                    }
                    if (nextProv.Endpoints != null && prevProv.Endpoints != null && prevProv.Endpoints.Count > 0)
                    {
                        bool anyRedactedEp = false;
                        for (int i = 0; i < nextProv.Endpoints.Count; i++)
                        {
                            if (nextProv.Endpoints[i] != null &&
                                nextProv.Endpoints[i].IndexOf(DpapiSecretProtector.RedactedPlaceholder, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                anyRedactedEp = true;
                                break;
                            }
                        }
                        if (anyRedactedEp)
                        {
                            nextProv.Endpoints = new List<string>(prevProv.Endpoints);
                        }
                    }
                }
            }

            // Preserve desktop-specific hotkeys & smart boundaries across browser config imports
            imported.Settings.Hotkeys = baseSnapshot.Hotkeys.Clone();
            imported.Settings.Boundaries = baseSnapshot.Boundaries.Clone();

            // Write pre-import backup (already DPAPI-encrypted on disk) before replacing settings.json
            lock (_syncLock)
            {
                try
                {
                    if (File.Exists(_settingsFilePath))
                    {
                        File.Copy(_settingsFilePath, _settingsFilePath + ".bak", true);
                    }
                }
                catch
                {
                }
            }

            Save(imported.Settings, false);
            return imported;
        }

        public MarginConfigImportSummaryDto ImportMarginJson(string rawJson)
        {
            try
            {
                ConfigImportResultData res = ImportAndSaveMarginJson(rawJson);
                return CoreContractBridge.BuildImportSummaryDto(res);
            }
            catch (Exception ex)
            {
                var fail = new MarginConfigImportSummaryDto();
                fail.Ok = false;
                fail.Format = ImportedConfigFormat.Unknown;
                fail.SummaryMessage = "导入失败：" + ex.Message;
                fail.EncryptedWithDpapi = false;
                return fail;
            }
        }

        public string ExportMarginJson(bool includeSecrets)
        {
            return CoreContractBridge.ExportMarginV2Json(GetSnapshot(), includeSecrets);
        }

        public void RemoveGlossaryTerm(string sourceTerm, string domain)
        {
            if (string.IsNullOrWhiteSpace(sourceTerm)) return;
            string cleanK = sourceTerm.Trim();
            string cleanDomain = (domain ?? "").Trim();

            DesktopSettingsData next = GetSnapshot();
            bool removed = false;
            for (int i = next.Glossary.Count - 1; i >= 0; i--)
            {
                var g = next.Glossary[i];
                if (string.Equals(g.K, cleanK, StringComparison.OrdinalIgnoreCase) &&
                    (cleanDomain.Length == 0 || string.Equals(g.Domain ?? "", cleanDomain, StringComparison.OrdinalIgnoreCase)))
                {
                    next.Glossary.RemoveAt(i);
                    removed = true;
                }
            }
            if (removed)
            {
                Save(next, false);
            }
        }

        public void UpsertGlossaryTerm(string sourceTerm, string targetTerm, string domain = null, bool caseSensitive = false)
        {
            if (string.IsNullOrWhiteSpace(sourceTerm))
            {
                return;
            }
            string cleanK = sourceTerm.Trim();
            string cleanV = (targetTerm ?? "").Trim();
            string cleanDomain = string.IsNullOrWhiteSpace(domain) ? null : domain.Trim();
            if (string.Equals(cleanDomain, "general", StringComparison.OrdinalIgnoreCase))
            {
                cleanDomain = null;
            }

            DesktopSettingsData next = GetSnapshot();
            bool updated = false;
            for (int i = 0; i < next.Glossary.Count; i++)
            {
                var existing = next.Glossary[i];
                bool sameKey = caseSensitive
                    ? string.Equals(existing.K, cleanK, StringComparison.Ordinal)
                    : string.Equals(existing.K, cleanK, StringComparison.OrdinalIgnoreCase);
                bool sameDomain = string.Equals(existing.Domain ?? "", cleanDomain ?? "", StringComparison.OrdinalIgnoreCase);
                if (sameKey && sameDomain)
                {
                    existing.K = cleanK;
                    existing.V = cleanV;
                    existing.Domain = cleanDomain;
                    existing.CaseSensitive = caseSensitive;
                    existing.Enabled = true;
                    updated = true;
                    break;
                }
            }

            if (!updated)
            {
                next.Glossary.Insert(0, new GlossaryEntryData
                {
                    K = cleanK,
                    V = cleanV,
                    Domain = cleanDomain,
                    CaseSensitive = caseSensitive,
                    Enabled = true
                });
            }

            Save(next, false);
        }

        public ModelCapabilityRecord GetModelCapability(string capabilityKey)
        {
            if (string.IsNullOrWhiteSpace(capabilityKey))
            {
                return null;
            }
            lock (_syncLock)
            {
                ModelCapabilityRecord rec;
                if (_capabilities.TryGetValue(capabilityKey, out rec))
                {
                    return new ModelCapabilityRecord
                    {
                        SupportsTemperature = rec.SupportsTemperature,
                        SupportsReasoningEffort = rec.SupportsReasoningEffort,
                        DisallowsReasoningEffortNone = rec.DisallowsReasoningEffortNone,
                        LearnedFromStatus = rec.LearnedFromStatus,
                        UpdatedAt = rec.UpdatedAt
                    };
                }
                return null;
            }
        }

        public void RecordModelCapability(
            string capabilityKey,
            bool? supportsTemperature,
            bool? supportsReasoningEffort,
            int learnedFromStatus,
            bool? disallowsReasoningEffortNone = null)
        {
            if (string.IsNullOrWhiteSpace(capabilityKey))
            {
                return;
            }
            lock (_syncLock)
            {
                ModelCapabilityRecord rec;
                if (!_capabilities.TryGetValue(capabilityKey, out rec))
                {
                    rec = new ModelCapabilityRecord();
                    _capabilities[capabilityKey] = rec;
                }
                if (supportsTemperature.HasValue)
                {
                    rec.SupportsTemperature = supportsTemperature.Value;
                }
                if (supportsReasoningEffort.HasValue)
                {
                    rec.SupportsReasoningEffort = supportsReasoningEffort.Value;
                }
                if (disallowsReasoningEffortNone.HasValue)
                {
                    rec.DisallowsReasoningEffortNone = disallowsReasoningEffortNone.Value;
                }
                rec.LearnedFromStatus = learnedFromStatus;
                rec.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                SaveCapabilitiesInternal();
            }
        }

        public static bool TrySyncAutoStartRegistry(bool enable, string executablePath = null)
        {
            // Never mutate user's HKCU Run when running under an isolated test data directory unless explicit exe is provided
            if (executablePath == null && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DataDirEnvVar)))
            {
                return false;
            }
            try
            {
                string exe = executablePath;
                if (string.IsNullOrWhiteSpace(exe))
                {
                    var entry = System.Reflection.Assembly.GetEntryAssembly();
                    exe = entry != null ? entry.Location : System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                }
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegistryPath, true))
                {
                    if (key == null) return false;
                    if (enable)
                    {
                        key.SetValue(AutoStartValueName, "\"" + exe + "\" --tray", RegistryValueKind.String);
                    }
                    else
                    {
                        key.DeleteValue(AutoStartValueName, false);
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private DesktopSettingsData LoadFromDiskInternal()
        {
            try
            {
                if (!File.Exists(_settingsFilePath))
                {
                    return BuiltinCatalog.CreateDefaultSettings();
                }
                string rawText = File.ReadAllText(_settingsFilePath, Encoding.UTF8);
                var root = JsonHelper.DeserializeObject(rawText);
                if (root == null)
                {
                    TryBackupCorruptSettingsFile();
                    return BuiltinCatalog.CreateDefaultSettings();
                }
                return DeserializeSettingsWithDpapi(root);
            }
            catch
            {
                TryBackupCorruptSettingsFile();
                return BuiltinCatalog.CreateDefaultSettings();
            }
        }

        private void TryBackupCorruptSettingsFile()
        {
            try
            {
                if (File.Exists(_settingsFilePath))
                {
                    string backupPath = Path.Combine(
                        _dataDirectory,
                        "settings.corrupt-" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) + ".json");
                    File.Copy(_settingsFilePath, backupPath, true);
                }
            }
            catch
            {
            }
        }

        private static void EnsureGoogleFreeFallback(DesktopSettingsData settings)
        {
            if (settings.Providers == null)
            {
                settings.Providers = new Dictionary<string, ProviderConfigData>(StringComparer.Ordinal);
            }
            if (!settings.Providers.ContainsKey("google-free"))
            {
                settings.Providers["google-free"] = BuiltinCatalog.CreateDefaultGoogleFreeProvider();
            }
            if (settings.ProviderOrder == null)
            {
                settings.ProviderOrder = new List<string>();
            }
            foreach (var kv in settings.Providers)
            {
                if (!settings.ProviderOrder.Contains(kv.Key))
                {
                    settings.ProviderOrder.Add(kv.Key);
                }
            }
        }

        private static Dictionary<string, object> SerializeSettingsWithDpapi(DesktopSettingsData s)
        {
            var root = new Dictionary<string, object>(StringComparer.Ordinal);
            root["schemaVersion"] = 2;
            root["uiColorMode"] = s.UiColorMode ?? "system";
            root["interfaceLang"] = s.InterfaceLang ?? "zh-CN";
            root["sourceLang"] = s.SourceLang ?? "auto";
            root["targetLang"] = s.TargetLang ?? "zh-CN";

            var routing = s.Routing ?? new SceneRoutingData();
            var rDict = new Dictionary<string, object>(StringComparer.Ordinal);
            rDict["webpage"] = routing.Webpage ?? "google-free";
            rDict["input"] = routing.Input ?? "inherit";
            rDict["subtitle"] = routing.Subtitle ?? "inherit";
            rDict["hover"] = routing.Hover ?? "inherit";
            rDict["selection"] = routing.Selection ?? "inherit";
            rDict["pdf"] = routing.Pdf ?? "inherit";
            rDict["image"] = routing.Image ?? "inherit";
            root["routing"] = rDict;

            var providersDict = new Dictionary<string, object>(StringComparer.Ordinal);
            if (s.Providers != null)
            {
                foreach (var kv in s.Providers)
                {
                    var p = kv.Value;
                    bool isDeepLx = string.Equals(p.Protocol, "deeplx", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(p.Preset, "deeplx", StringComparison.OrdinalIgnoreCase);

                    var pDict = new Dictionary<string, object>(StringComparer.Ordinal);
                    pDict["id"] = p.Id;
                    pDict["name"] = p.Name;
                    pDict["preset"] = p.Preset;
                    pDict["protocol"] = p.Protocol;
                    pDict["enabled"] = p.Enabled;

                    string storedBaseUrl = p.BaseUrl ?? "";
                    if (DpapiSecretProtector.UrlContainsSecret(storedBaseUrl, isDeepLx))
                    {
                        storedBaseUrl = DpapiSecretProtector.Protect(storedBaseUrl);
                    }
                    pDict["baseUrl"] = storedBaseUrl;

                    if (p.Endpoints != null && p.Endpoints.Count > 0)
                    {
                        var epList = new List<string>(p.Endpoints.Count);
                        for (int i = 0; i < p.Endpoints.Count; i++)
                        {
                            string ep = p.Endpoints[i] ?? "";
                            if (DpapiSecretProtector.UrlContainsSecret(ep, isDeepLx))
                            {
                                ep = DpapiSecretProtector.Protect(ep);
                            }
                            epList.Add(ep);
                        }
                        pDict["endpoints"] = epList;
                    }

                    // Encrypt EVERY API key via Windows DPAPI (CurrentUser); NEVER write plaintext keys!
                    var encryptedKeys = new List<string>();
                    if (p.ApiKeys != null)
                    {
                        for (int i = 0; i < p.ApiKeys.Count; i++)
                        {
                            if (!string.IsNullOrWhiteSpace(p.ApiKeys[i]))
                            {
                                encryptedKeys.Add(DpapiSecretProtector.Protect(p.ApiKeys[i].Trim()));
                            }
                        }
                    }
                    pDict["encryptedApiKeys"] = encryptedKeys;

                    pDict["model"] = p.Model ?? "";
                    pDict["models"] = p.Models ?? new List<string>();
                    if (!string.IsNullOrWhiteSpace(p.AssistantId))
                    {
                        pDict["assistantId"] = p.AssistantId;
                    }
                    pDict["enableContext"] = p.EnableContext;
                    pDict["enableRichHtml"] = p.EnableRichHtml;
                    pDict["stream"] = p.Stream ?? "auto";
                    pDict["rateLimitRps"] = p.RateLimitRps;
                    pDict["maxConcurrency"] = p.MaxConcurrency;
                    if (p.MaxBatchCount.HasValue) pDict["maxBatchCount"] = p.MaxBatchCount.Value;
                    if (p.MaxSubtitleBatchCount.HasValue) pDict["maxSubtitleBatchCount"] = p.MaxSubtitleBatchCount.Value;
                    if (p.MaxCharsPerBatch.HasValue) pDict["maxCharsPerBatch"] = p.MaxCharsPerBatch.Value;

                    pDict["temperaturePolicy"] = SerializeTemperaturePolicy(p.TemperaturePolicy);
                    pDict["thinkingPolicy"] = SerializeThinkingPolicy(p.ThinkingPolicy);

                    if (p.ExtraHeaders != null && p.ExtraHeaders.Count > 0)
                    {
                        var hDict = new Dictionary<string, object>(StringComparer.Ordinal);
                        foreach (var hkv in p.ExtraHeaders)
                        {
                            string hv = hkv.Value ?? "";
                            if (DpapiSecretProtector.IsSensitiveHeader(hkv.Key, hv))
                            {
                                hv = DpapiSecretProtector.Protect(hv);
                            }
                            hDict[hkv.Key] = hv;
                        }
                        pDict["extraHeaders"] = hDict;
                    }

                    providersDict[kv.Key] = pDict;
                }
            }
            root["providers"] = providersDict;
            root["providerOrder"] = s.ProviderOrder ?? new List<string>();

            var astDict = new Dictionary<string, object>(StringComparer.Ordinal);
            if (s.Assistants != null)
            {
                foreach (var kv in s.Assistants)
                {
                    var a = kv.Value;
                    var aDict = new Dictionary<string, object>(StringComparer.Ordinal);
                    aDict["id"] = a.Id;
                    aDict["name"] = a.Name;
                    aDict["codec"] = a.Codec;
                    aDict["enableRichHtml"] = a.EnableRichHtml;
                    aDict["temperaturePolicy"] = SerializeTemperaturePolicy(a.TemperaturePolicy);
                    aDict["maxBatchCount"] = a.MaxBatchCount;
                    aDict["maxSubtitleBatchCount"] = a.MaxSubtitleBatchCount;
                    aDict["maxCharsPerBatch"] = a.MaxCharsPerBatch;
                    aDict["separator"] = a.Separator;
                    aDict["systemPrompt"] = a.SystemPrompt ?? "";
                    aDict["prompt"] = a.Prompt ?? "";
                    if (a.MultipleSystemPrompt != null) aDict["multipleSystemPrompt"] = a.MultipleSystemPrompt;
                    if (a.MultiplePrompt != null) aDict["multiplePrompt"] = a.MultiplePrompt;
                    if (a.InputPrompt != null) aDict["inputPrompt"] = a.InputPrompt;
                    if (a.SelectionPrompt != null) aDict["selectionPrompt"] = a.SelectionPrompt;
                    if (a.SubtitlePrompt != null) aDict["subtitlePrompt"] = a.SubtitlePrompt;
                    var envDict = new Dictionary<string, object>(StringComparer.Ordinal);
                    if (a.Env != null)
                    {
                        foreach (var ekv in a.Env) envDict[ekv.Key] = ekv.Value;
                    }
                    aDict["env"] = envDict;
                    astDict[kv.Key] = aDict;
                }
            }
            root["assistants"] = astDict;

            var glossaryList = new List<object>();
            if (s.Glossary != null)
            {
                for (int i = 0; i < s.Glossary.Count; i++)
                {
                    var g = s.Glossary[i];
                    var gDict = new Dictionary<string, object>(StringComparer.Ordinal);
                    gDict["k"] = g.K ?? "";
                    gDict["v"] = g.V ?? "";
                    if (!string.IsNullOrWhiteSpace(g.Domain)) gDict["domain"] = g.Domain;
                    if (g.CaseSensitive) gDict["caseSensitive"] = true;
                    if (!g.Enabled) gDict["enabled"] = false;
                    if (!string.IsNullOrWhiteSpace(g.Group)) gDict["group"] = g.Group;
                    if (!string.IsNullOrWhiteSpace(g.Note)) gDict["note"] = g.Note;
                    glossaryList.Add(gDict);
                }
            }
            root["glossary"] = glossaryList;
            root["enabledGlossaryPacks"] = s.EnabledGlossaryPacks ?? new List<string>();

            var inp = s.Input ?? new InputTranslateData();
            var inpDict = new Dictionary<string, object>(StringComparer.Ordinal);
            inpDict["enabled"] = inp.Enabled;
            inpDict["tripleSpaceTrigger"] = inp.TripleSpaceTrigger;
            inpDict["tripleSpaceWindowMs"] = inp.TripleSpaceWindowMs;
            inpDict["targetLang"] = inp.TargetLang ?? "en";
            inpDict["fallbackTargetLang"] = inp.FallbackTargetLang ?? "zh-CN";
            root["input"] = inpDict;

            var sel = s.Selection ?? new SelectionTranslateData();
            var selDict = new Dictionary<string, object>(StringComparer.Ordinal);
            selDict["enabled"] = sel.Enabled;
            selDict["triggerMode"] = sel.TriggerMode ?? "icon";
            root["selection"] = selDict;

            var hk = s.Hotkeys ?? new DesktopHotkeysData();
            var hkDict = new Dictionary<string, object>(StringComparer.Ordinal);
            hkDict["screenRegion"] = hk.ScreenRegion ?? "Alt+S";
            hkDict["directSelection"] = hk.DirectSelection ?? "Alt+D";
            hkDict["quickWindow"] = hk.QuickWindow ?? "Ctrl+Alt+T";
            hkDict["inputTranslate"] = hk.InputTranslate ?? "Alt+I";
            root["hotkeys"] = hkDict;

            var bd = s.Boundaries ?? new SmartBoundariesData();
            var bdDict = new Dictionary<string, object>(StringComparer.Ordinal);
            bdDict["browserAutoYield"] = bd.BrowserAutoYield;
            bdDict["tripleSpaceSafetyBlacklist"] = bd.TripleSpaceSafetyBlacklist;
            bdDict["clipboardFallback"] = bd.ClipboardFallback;
            bdDict["autoStartInTray"] = bd.AutoStartInTray;
            bdDict["ideTripleSpaceUnlockedV2"] = true;
            bdDict["customBlockedProcesses"] = bd.CustomBlockedProcesses ?? new List<string>();
            root["boundaries"] = bdDict;

            if (!string.IsNullOrWhiteSpace(s.DedicatedVisionProviderId))
            {
                root["dedicatedVisionProviderId"] = s.DedicatedVisionProviderId;
            }
            if (!string.IsNullOrWhiteSpace(s.DedicatedVisionModel))
            {
                root["dedicatedVisionModel"] = s.DedicatedVisionModel;
            }

            return root;
        }

        private static Dictionary<string, object> SerializeTemperaturePolicy(TemperaturePolicyData tp)
        {
            var d = new Dictionary<string, object>(StringComparer.Ordinal);
            if (tp != null && string.Equals(tp.Mode, "custom", StringComparison.OrdinalIgnoreCase) && tp.Value.HasValue)
            {
                d["mode"] = "custom";
                d["value"] = tp.Value.Value;
                if (tp.ForceOnReasoning) d["forceOnReasoning"] = true;
            }
            else
            {
                d["mode"] = "omit";
            }
            return d;
        }

        private static Dictionary<string, object> SerializeThinkingPolicy(ThinkingPolicyData tp)
        {
            var d = new Dictionary<string, object>(StringComparer.Ordinal);
            string mode = tp != null ? (tp.Mode ?? "provider-default") : "provider-default";
            d["mode"] = mode;
            if (tp != null && mode == "enabled" && tp.BudgetTokens.HasValue && tp.BudgetTokens.Value > 0)
            {
                d["budgetTokens"] = tp.BudgetTokens.Value;
            }
            return d;
        }

        private static DesktopSettingsData DeserializeSettingsWithDpapi(Dictionary<string, object> root)
        {
            // Normalize encryptedApiKeys -> apiKeys in a cloned dictionary so MarginConfigImporter can normalize cleanly
            var prepared = new Dictionary<string, object>(root, StringComparer.Ordinal);
            object provsObj;
            var provsDict = root.TryGetValue("providers", out provsObj) ? JsonHelper.AsDict(provsObj) : null;
            if (provsDict != null)
            {
                var unpackedProviders = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in provsDict)
                {
                    var pDict = JsonHelper.AsDict(kv.Value);
                    if (pDict == null) continue;
                    var pCopy = new Dictionary<string, object>(pDict, StringComparer.Ordinal);
                    var decryptedKeys = new List<string>();
                    if (pCopy.ContainsKey("encryptedApiKeys"))
                    {
                        var encList = MarginConfigImporter.SplitMultiValues(pCopy["encryptedApiKeys"]);
                        for (int i = 0; i < encList.Count; i++)
                        {
                            string plain = DpapiSecretProtector.Unprotect(encList[i]);
                            if (!string.IsNullOrWhiteSpace(plain)) decryptedKeys.Add(plain);
                        }
                        pCopy.Remove("encryptedApiKeys");
                    }
                    else if (pCopy.ContainsKey("apiKeys"))
                    {
                        var rawList = MarginConfigImporter.SplitMultiValues(pCopy["apiKeys"]);
                        for (int i = 0; i < rawList.Count; i++)
                        {
                            string plain = DpapiSecretProtector.Unprotect(rawList[i]);
                            if (!string.IsNullOrWhiteSpace(plain)) decryptedKeys.Add(plain);
                        }
                    }
                    pCopy["apiKeys"] = decryptedKeys;
                    unpackedProviders[kv.Key] = pCopy;
                }
                prepared["providers"] = unpackedProviders;
            }

            string reserialized = JsonHelper.SerializeCompact(prepared);
            var imported = MarginConfigImporter.ImportJson(reserialized);
            var settings = imported.Settings;

            object hkObj;
            var hkDict = root.TryGetValue("hotkeys", out hkObj) ? JsonHelper.AsDict(hkObj) : null;
            if (hkDict != null)
            {
                settings.Hotkeys.ScreenRegion = JsonHelper.GetString(hkDict, "screenRegion", settings.Hotkeys.ScreenRegion);
                settings.Hotkeys.DirectSelection = JsonHelper.GetString(hkDict, "directSelection", settings.Hotkeys.DirectSelection);
                settings.Hotkeys.QuickWindow = JsonHelper.GetString(hkDict, "quickWindow", settings.Hotkeys.QuickWindow);
                settings.Hotkeys.InputTranslate = JsonHelper.GetString(hkDict, "inputTranslate", settings.Hotkeys.InputTranslate);
            }

            object bdObj;
            var bdDict = root.TryGetValue("boundaries", out bdObj) ? JsonHelper.AsDict(bdObj) : null;
            if (bdDict != null)
            {
                if (bdDict.ContainsKey("browserAutoYield")) settings.Boundaries.BrowserAutoYield = JsonHelper.GetBool(bdDict, "browserAutoYield", true);
                if (bdDict.ContainsKey("tripleSpaceSafetyBlacklist")) settings.Boundaries.TripleSpaceSafetyBlacklist = JsonHelper.GetBool(bdDict, "tripleSpaceSafetyBlacklist", true);
                if (bdDict.ContainsKey("clipboardFallback")) settings.Boundaries.ClipboardFallback = JsonHelper.GetBool(bdDict, "clipboardFallback", true);
                if (bdDict.ContainsKey("autoStartInTray")) settings.Boundaries.AutoStartInTray = JsonHelper.GetBool(bdDict, "autoStartInTray", false);
                if (bdDict.ContainsKey("customBlockedProcesses"))
                {
                    var loadedBlocked = MarginConfigImporter.SplitMultiValues(bdDict["customBlockedProcesses"]);
                    if (!JsonHelper.GetBool(bdDict, "ideTripleSpaceUnlockedV2", false) && loadedBlocked != null)
                    {
                        var migratedBlocked = new List<string>(loadedBlocked.Count);
                        for (int i = 0; i < loadedBlocked.Count; i++)
                        {
                            string entry = (loadedBlocked[i] ?? "").Trim();
                            string stem = entry.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                                ? entry.Substring(0, entry.Length - 4).Trim()
                                : entry;
                            if (string.Equals(stem, "code", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(stem, "antigravity", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(stem, "cursor", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(stem, "devenv", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(stem, "idea64", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(stem, "rider64", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                            migratedBlocked.Add(entry);
                        }
                        loadedBlocked = migratedBlocked;
                    }
                    settings.Boundaries.CustomBlockedProcesses = loadedBlocked;
                }
            }

            settings.DedicatedVisionProviderId = JsonHelper.GetNonEmptyString(root, "dedicatedVisionProviderId");
            settings.DedicatedVisionModel = JsonHelper.GetNonEmptyString(root, "dedicatedVisionModel");
            return settings;
        }

        private void LoadCapabilitiesInternal()
        {
            try
            {
                if (!File.Exists(_capabilitiesFilePath)) return;
                string raw = File.ReadAllText(_capabilitiesFilePath, Encoding.UTF8);
                var dict = JsonHelper.DeserializeObject(raw);
                if (dict == null) return;
                foreach (var kv in dict)
                {
                    var recDict = JsonHelper.AsDict(kv.Value);
                    if (recDict == null) continue;
                    var rec = new ModelCapabilityRecord();
                    if (recDict.ContainsKey("supportsTemperature") && recDict["supportsTemperature"] is bool)
                    {
                        rec.SupportsTemperature = (bool)recDict["supportsTemperature"];
                    }
                    if (recDict.ContainsKey("supportsReasoningEffort") && recDict["supportsReasoningEffort"] is bool)
                    {
                        rec.SupportsReasoningEffort = (bool)recDict["supportsReasoningEffort"];
                    }
                    if (recDict.ContainsKey("disallowsReasoningEffortNone") && recDict["disallowsReasoningEffortNone"] is bool)
                    {
                        rec.DisallowsReasoningEffortNone = (bool)recDict["disallowsReasoningEffortNone"];
                    }
                    if (recDict.ContainsKey("learnedFromStatus"))
                    {
                        rec.LearnedFromStatus = JsonHelper.GetInt(recDict, "learnedFromStatus", 400);
                    }
                    rec.UpdatedAt = JsonHelper.GetLong(recDict, "updatedAt", 0L);
                    _capabilities[kv.Key] = rec;
                }
            }
            catch
            {
            }
        }

        private void SaveCapabilitiesInternal()
        {
            try
            {
                Directory.CreateDirectory(_dataDirectory);
                var outDict = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in _capabilities)
                {
                    var r = new Dictionary<string, object>(StringComparer.Ordinal);
                    if (kv.Value.SupportsTemperature.HasValue) r["supportsTemperature"] = kv.Value.SupportsTemperature.Value;
                    if (kv.Value.SupportsReasoningEffort.HasValue) r["supportsReasoningEffort"] = kv.Value.SupportsReasoningEffort.Value;
                    if (kv.Value.DisallowsReasoningEffortNone.HasValue) r["disallowsReasoningEffortNone"] = kv.Value.DisallowsReasoningEffortNone.Value;
                    if (kv.Value.LearnedFromStatus.HasValue) r["learnedFromStatus"] = kv.Value.LearnedFromStatus.Value;
                    r["updatedAt"] = kv.Value.UpdatedAt;
                    outDict[kv.Key] = r;
                }
                WriteFileAtomically(_capabilitiesFilePath, JsonHelper.SerializePretty(outDict));
            }
            catch
            {
            }
        }

        internal static void WriteFileAtomically(string targetPath, string content)
        {
            string dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string tempPath = targetPath + ".tmp." + Guid.NewGuid().ToString("N");
            File.WriteAllText(tempPath, content, new UTF8Encoding(false));
            if (File.Exists(targetPath))
            {
                try
                {
                    File.Replace(tempPath, targetPath, null);
                    return;
                }
                catch
                {
                    File.Delete(targetPath);
                }
            }
            File.Move(tempPath, targetPath);
        }

        private void RaiseSettingsChanged()
        {
            var handler = SettingsChanged;
            if (handler != null)
            {
                try { handler(this, EventArgs.Empty); } catch { }
            }
        }
    }
}
