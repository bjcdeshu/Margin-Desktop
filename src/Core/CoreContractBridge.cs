using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MarginDesktop.Contracts;

namespace MarginDesktop.Core
{
    public sealed class TranslationEngineAdapter : ITranslationEngine
    {
        private readonly TranslationCoordinator _coordinator;

        public TranslationEngineAdapter(TranslationCoordinator coordinator)
        {
            if (coordinator == null) throw new ArgumentNullException("coordinator");
            _coordinator = coordinator;
        }

        public TranslationCoordinator Coordinator
        {
            get { return _coordinator; }
        }

        public ITranslationSession CreateSession(TranslationRequestDto request)
        {
            return new TranslationSessionImpl(this, request ?? new TranslationRequestDto());
        }

        public async Task<TranslationResultDto> TranslateAsync(
            TranslationRequestDto request,
            Action<TranslationStreamProgressEventArgs> onProgress,
            CancellationToken cancellationToken)
        {
            if (request == null) throw new ArgumentNullException("request");

            DesktopSettingsData settings = _coordinator.SettingsStore.GetSnapshot();
            string reqId = string.IsNullOrWhiteSpace(request.RequestId) ? Guid.NewGuid().ToString("N") : request.RequestId;
            bool useVision = request.Action == TranslationActionKind.VisionRefine ||
                             (request.ImagePng != null && request.ImagePng.Length > 0 && string.IsNullOrWhiteSpace(request.SourceText));

            string sceneName = MapSceneToString(request.Scene);
            string actionName = MapActionToString(request.Action);
            string currentRouteLabel = "";

            var jobReq = new TranslationJobRequest
            {
                RequestId = reqId,
                Scene = sceneName,
                Action = actionName,
                ExplicitProviderId = string.IsNullOrWhiteSpace(request.ProviderId) ? null : request.ProviderId,
                FromLang = string.IsNullOrWhiteSpace(request.SourceLang) ? "auto" : request.SourceLang,
                ToLang = string.IsNullOrWhiteSpace(request.TargetLang) ? "auto" : request.TargetLang,
                SourceText = request.SourceText ?? "",
                ImagePngBytes = request.ImagePng,
                UseVision = useVision,
                Stream = request.PreferStream,
                BypassCache = request.BypassCache,
                ContextTitle = request.ContextDomainOrApp,
                CancellationToken = cancellationToken,
                OnRouteResolved = delegate(string route)
                {
                    currentRouteLabel = route ?? "";
                },
                OnProgressSnapshot = delegate(string textSoFar, string incDelta)
                {
                    if (onProgress != null)
                    {
                        try
                        {
                            onProgress(new TranslationStreamProgressEventArgs(reqId, textSoFar, incDelta, currentRouteLabel));
                        }
                        catch { }
                    }
                }
            };

            TranslationJobResult jobRes = null;
            bool wasCancelled = false;
            Exception unexpected = null;

            try
            {
                jobRes = await _coordinator.ExecuteAsync(jobReq).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                wasCancelled = true;
            }
            catch (Exception ex)
            {
                unexpected = ex;
            }

            if (wasCancelled || cancellationToken.IsCancellationRequested)
            {
                return new TranslationResultDto
                {
                    Ok = false,
                    RequestId = reqId,
                    ErrorKind = TranslationErrorKind.Cancelled,
                    ErrorCode = "CANCELLED",
                    ErrorMessage = "已取消翻译",
                    Retryable = true
                };
            }

            if (unexpected != null)
            {
                return new TranslationResultDto
                {
                    Ok = false,
                    RequestId = reqId,
                    ErrorKind = TranslationErrorKind.NetworkError,
                    ErrorCode = "UNEXPECTED_ERROR",
                    ErrorMessage = unexpected.Message,
                    Retryable = true
                };
            }

            return ConvertToResultDto(reqId, request, settings, jobRes);
        }

        public bool SupportsVision(string providerIdOrNull, out string unavailableReason)
        {
            DesktopSettingsData settings = _coordinator.SettingsStore.GetSnapshot();
            string resolvedId = BuiltinCatalog.ResolveProviderIdForScene("image", settings, providerIdOrNull);
            ProviderConfigData prov;
            if (!settings.Providers.TryGetValue(resolvedId, out prov) || prov == null)
            {
                unavailableReason = "未找到可用的视觉翻译通道。";
                return false;
            }
            if (!BuiltinCatalog.IsVisionCapableProtocol(prov.Protocol))
            {
                unavailableReason = string.Format("当前通道「{0}」为纯文本机器翻译，请在设置中配置支持视觉的 OpenAI 或 Claude 模型。", prov.Name);
                return false;
            }
            var usableKeys = ProviderExecutionPool.NormalizeApiKeys(prov.ApiKeys);
            if (BuiltinCatalog.GetPreset(prov.Preset).RequiresApiKey && usableKeys.Count == 0)
            {
                unavailableReason = CoreContractBridge.HasUndecryptableKey(prov.ApiKeys)
                    ? string.Format("视觉通道「{0}」的 API Key 为跨设备密文，请在设置中重新填写 Key。", prov.Name)
                    : string.Format("视觉通道「{0}」尚未填写 API Key。", prov.Name);
                return false;
            }
            unavailableReason = string.Empty;
            return true;
        }

        public string ResolveTargetLanguage(TranslationScene scene, string sourceText)
        {
            DesktopSettingsData settings = _coordinator.SettingsStore.GetSnapshot();
            if (scene == TranslationScene.Input)
            {
                return TranslationCoordinator.ResolveInputQuickTargetLanguage(sourceText, settings);
            }
            return TranslationCoordinator.ResolveEffectiveTargetLanguage("auto", sourceText, settings);
        }

        public async Task<TranslationResultDto> TestChannelAsync(string providerId, string overrideModelOrNull, CancellationToken cancellationToken)
        {
            DesktopSettingsData settings = _coordinator.SettingsStore.GetSnapshot();
            var jobRes = await _coordinator.TestProviderConnectionAsync(providerId, overrideModelOrNull, cancellationToken).ConfigureAwait(false);
            var req = new TranslationRequestDto
            {
                RequestId = jobRes.RequestId ?? Guid.NewGuid().ToString("N"),
                Scene = TranslationScene.ServiceTest,
                Action = TranslationActionKind.Translate,
                SourceText = "Quiet paper makes bilingual reading effortless.",
                SourceLang = "en",
                TargetLang = "zh-CN",
                ProviderId = providerId
            };
            return ConvertToResultDto(req.RequestId, req, settings, jobRes);
        }

        private static TranslationResultDto ConvertToResultDto(
            string reqId,
            TranslationRequestDto req,
            DesktopSettingsData settings,
            TranslationJobResult jobRes)
        {
            var dto = new TranslationResultDto();
            dto.RequestId = reqId;
            dto.Ok = jobRes.Ok;
            dto.TranslatedText = jobRes.TranslatedText ?? "";
            dto.DetectedSourceLang = string.IsNullOrWhiteSpace(req.SourceLang) ? "auto" : req.SourceLang;
            dto.ResolvedTargetLang = !string.IsNullOrWhiteSpace(jobRes.ResolvedTargetLang)
                ? jobRes.ResolvedTargetLang
                : TranslationCoordinator.ResolveEffectiveTargetLanguage(req.TargetLang, req.SourceText, settings);

            var effectiveGlossary = GlossaryEngine.ResolveEffectiveGlossary(settings);
            var matched = GlossaryEngine.MatchGlossaryEntries(new string[] { req.SourceText ?? "" }, effectiveGlossary, req.ContextDomainOrApp);
            for (int i = 0; i < matched.Count; i++)
            {
                var e = matched[i].Entry;
                dto.MatchedGlossary.Add(new GlossaryTermDto
                {
                    K = e.K ?? "",
                    V = e.V ?? "",
                    Domain = e.Domain ?? "",
                    CaseSensitive = e.CaseSensitive,
                    Enabled = e.Enabled,
                    Group = e.Group ?? "",
                    Note = e.Note ?? ""
                });
            }

            var diag = new TranslationDiagnosticDto();
            diag.ProviderId = jobRes.ProviderId ?? "";
            diag.ProviderName = jobRes.ProviderName ?? "";
            diag.Model = jobRes.Model ?? "";
            diag.CacheHit = jobRes.CacheHit;
            if (jobRes.Diagnostic != null)
            {
                diag.Protocol = jobRes.Diagnostic.Protocol ?? "";
                diag.EndpointOrigin = jobRes.Diagnostic.EndpointOrigin ?? "";
                diag.HttpStatus = jobRes.Diagnostic.HttpStatus ?? 0;
                diag.Attempts = jobRes.Diagnostic.Attempts;
                diag.LatencyMs = (int)Math.Min(int.MaxValue, jobRes.Diagnostic.LatencyMs);
                diag.TemperatureTrace = jobRes.Diagnostic.TemperatureTrace ?? "omitted-default";
                diag.Streamed = jobRes.Diagnostic.Stream;
                diag.SanitizedError = jobRes.Diagnostic.SanitizedError ?? "";
            }
            dto.Diagnostic = diag;

            if (!jobRes.Ok)
            {
                dto.ErrorMessage = jobRes.ErrorMessage ?? "翻译请求失败";
                dto.Retryable = jobRes.Diagnostic != null && jobRes.Diagnostic.Retryable;
                dto.ErrorKind = ClassifyErrorKind(jobRes);
                dto.ErrorCode = dto.ErrorKind.ToString();
            }
            else
            {
                dto.ErrorKind = TranslationErrorKind.None;
            }

            return dto;
        }

        private static TranslationErrorKind ClassifyErrorKind(TranslationJobResult jobRes)
        {
            if (jobRes.IsTruncated || (jobRes.ErrorMessage != null && jobRes.ErrorMessage.Contains("被截断")))
            {
                return TranslationErrorKind.Truncated;
            }
            if (jobRes.ErrorMessage != null && jobRes.ErrorMessage.Contains("跨设备 DPAPI 密文"))
            {
                return TranslationErrorKind.NeedsSecret;
            }
            if (jobRes.ErrorMessage != null && jobRes.ErrorMessage.Contains("不支持多模态视觉"))
            {
                return TranslationErrorKind.VisionUnsupported;
            }
            if (jobRes.Diagnostic != null && jobRes.Diagnostic.HttpStatus.HasValue)
            {
                int s = jobRes.Diagnostic.HttpStatus.Value;
                if (s == 401 || s == 403) return TranslationErrorKind.AuthError;
                if (s == 429) return TranslationErrorKind.RateLimit;
                if (s == 400 || s == 422) return TranslationErrorKind.BadRequest;
                if (s >= 500) return TranslationErrorKind.UpstreamError;
            }
            if (jobRes.Diagnostic != null && string.Equals(jobRes.Diagnostic.Kind, "invalid-response", StringComparison.OrdinalIgnoreCase))
            {
                return TranslationErrorKind.InvalidResponse;
            }
            if (jobRes.ErrorMessage != null && jobRes.ErrorMessage.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return TranslationErrorKind.Timeout;
            }
            return TranslationErrorKind.NetworkError;
        }

        private static string MapSceneToString(TranslationScene scene)
        {
            switch (scene)
            {
                case TranslationScene.Input: return "input";
                case TranslationScene.Image: return "image";
                case TranslationScene.ServiceTest: return "service-test";
                case TranslationScene.QuickWindow: return "webpage";
                default: return "selection";
            }
        }

        private static string MapActionToString(TranslationActionKind action)
        {
            switch (action)
            {
                case TranslationActionKind.Explain: return "explain";
                case TranslationActionKind.Summarize: return "summarize";
                default: return "translate";
            }
        }

        private sealed class TranslationSessionImpl : ITranslationSession
        {
            private readonly TranslationEngineAdapter _engine;
            private readonly TranslationRequestDto _request;
            private readonly CancellationTokenSource _cts;
            private readonly TaskCompletionSource<TranslationResultDto> _tcs;
            private int _started;
            private volatile bool _completed;
            private bool _disposed;

            public event EventHandler<TranslationStreamProgressEventArgs> Progress;
            public event EventHandler<TranslationCompletedEventArgs> Completed;

            public TranslationSessionImpl(TranslationEngineAdapter engine, TranslationRequestDto request)
            {
                _engine = engine;
                _request = request;
                if (string.IsNullOrWhiteSpace(_request.RequestId))
                {
                    _request.RequestId = Guid.NewGuid().ToString("N");
                }
                _cts = new CancellationTokenSource();
                _tcs = new TaskCompletionSource<TranslationResultDto>();
            }

            public string RequestId { get { return _request.RequestId; } }
            public TranslationRequestDto Request { get { return _request; } }
            public bool IsCompleted { get { return _completed; } }
            public Task<TranslationResultDto> Completion { get { return _tcs.Task; } }

            public void Start()
            {
                if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
                {
                    return;
                }
                Task.Run(new Func<Task>(RunInternalAsync));
            }

            private async Task RunInternalAsync()
            {
                TranslationResultDto result = await _engine.TranslateAsync(_request, delegate(TranslationStreamProgressEventArgs prog)
                {
                    var pHandler = Progress;
                    if (pHandler != null)
                    {
                        try { pHandler(this, prog); } catch { }
                    }
                }, _cts.Token).ConfigureAwait(false);

                _completed = true;
                _tcs.TrySetResult(result);

                var cHandler = Completed;
                if (cHandler != null)
                {
                    try { cHandler(this, new TranslationCompletedEventArgs(result)); } catch { }
                }
            }

            public void Cancel()
            {
                try { _cts.Cancel(); } catch { }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                Cancel();
                _cts.Dispose();
            }
        }
    }

    public static class CoreContractBridge
    {
        public static MarginConfigImportSummaryDto BuildImportSummaryDto(ConfigImportResultData res)
        {
            var dto = new MarginConfigImportSummaryDto();
            dto.Ok = true;
            dto.Format = (res.Audit.Count > 0 && res.Audit[0].Code == "legacy-v1-import")
                ? ImportedConfigFormat.LegacyV1
                : ImportedConfigFormat.MarginV2;
            dto.ProvidersImported = res.ProvidersImported;
            dto.AssistantsImported = res.AssistantsImported;
            dto.GlossaryImported = res.GlossaryEntriesImported;
            dto.HasRedactedSecrets = res.HasRedactedSecrets;
            dto.EncryptedWithDpapi = true;
            dto.ActiveTranslationSummary = res.ResolvedTextChannelSummary ?? "";
            dto.ActiveVisionSummary = res.ResolvedVisionChannelSummary ?? "";

            int keepCount = 0;
            if (res.Settings != null && res.Settings.Glossary != null)
            {
                for (int i = 0; i < res.Settings.Glossary.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(res.Settings.Glossary[i].V))
                    {
                        keepCount++;
                    }
                }
            }
            dto.KeepOriginalTermCount = keepCount;

            if (res.Settings != null && res.Settings.ProviderOrder != null)
            {
                for (int i = 0; i < res.Settings.ProviderOrder.Count; i++)
                {
                    ProviderConfigData p;
                    if (res.Settings.Providers.TryGetValue(res.Settings.ProviderOrder[i], out p) && p != null)
                    {
                        string keyDesc = (p.ApiKeys != null && p.ApiKeys.Count > 0)
                            ? DpapiSecretProtector.MaskSecret(p.ApiKeys[0])
                            : (BuiltinCatalog.GetPreset(p.Preset).RequiresApiKey ? "未配置 Key" : "内置零配置");
                        dto.ChannelSummaries.Add(string.Format("{0}  [{1}]  Key: {2}  Model: {3}", p.Name, p.Protocol, keyDesc, p.Model));
                    }
                }
            }

            for (int i = 0; i < res.Audit.Count; i++)
            {
                if (res.Audit[i].Level == "warning")
                {
                    dto.Warnings.Add(res.Audit[i].Message);
                }
            }

            dto.SummaryMessage = dto.Format == ImportedConfigFormat.LegacyV1
                ? string.Format("已导入兼容 v1 配置（{0} 个通道，{1} 条术语）", dto.ProvidersImported, dto.GlossaryImported)
                : string.Format("已同步浏览器 Margin v2 配置（{0} 个通道，{1} 条术语）", dto.ProvidersImported, dto.GlossaryImported);
            return dto;
        }

        public static List<ChannelSummaryDto> BuildChannelSummaries(DesktopSettingsData settings)
        {
            var list = new List<ChannelSummaryDto>();
            if (settings == null || settings.Providers == null) return list;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (settings.ProviderOrder != null)
            {
                for (int i = 0; i < settings.ProviderOrder.Count; i++)
                {
                    ProviderConfigData p;
                    if (settings.Providers.TryGetValue(settings.ProviderOrder[i], out p) && p != null && seen.Add(p.Id))
                    {
                        list.Add(ToChannelSummary(p));
                    }
                }
            }
            foreach (var kv in settings.Providers)
            {
                if (seen.Add(kv.Key))
                {
                    list.Add(ToChannelSummary(kv.Value));
                }
            }
            return list;
        }

        private static readonly Regex SensitiveQueryKeyRe = new Regex(
            @"^(?:key|api[-_]?key|x[-_]?api[-_]?key|token|access[-_]?token|auth|auth[-_]?key|auth[-_]?token|secret|password)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SecretTokenValueRe = new Regex(
            @"^(?:sk-[A-Za-z0-9_-]{8,}|dplx_[A-Za-z0-9_-]{6,})$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex InlineSecretTokenRe = new Regex(
            @"\b(?:sk-[A-Za-z0-9_-]{8,}|dplx_[A-Za-z0-9_-]{6,})\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SafeDeepLxPathSegmentRe = new Regex(
            @"^(?:translate|dl|api|deeplx|deepl|service|proxy|v\d+)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ExplicitSchemeRe = new Regex(
            @"^[a-zA-Z][a-zA-Z0-9+.-]*://",
            RegexOptions.Compiled);

        public static bool HasUndecryptableKey(IList<string> rawKeys)
        {
            if (rawKeys == null) return false;
            for (int i = 0; i < rawKeys.Count; i++)
            {
                if (DpapiSecretProtector.IsUndecryptableBlob(rawKeys[i]))
                {
                    return true;
                }
            }
            return false;
        }

        private static ChannelSummaryDto ToChannelSummary(ProviderConfigData p)
        {
            bool reqKey = BuiltinCatalog.GetPreset(p.Preset).RequiresApiKey;
            var usableKeys = ProviderExecutionPool.NormalizeApiKeys(p.ApiKeys);
            bool hasUndecryptable = HasUndecryptableKey(p.ApiKeys);

            int keyCount = usableKeys.Count;
            string masked;
            SecretProtectionState secState;

            if (keyCount > 0)
            {
                masked = DpapiSecretProtector.MaskSecret(usableKeys[0]) + (keyCount > 1 ? string.Format(" (+{0})", keyCount - 1) : "");
                secState = !reqKey ? SecretProtectionState.NotRequired : SecretProtectionState.EncryptedPresent;
            }
            else if (hasUndecryptable)
            {
                masked = "跨设备密文（需重填 Key）";
                secState = SecretProtectionState.Undecryptable;
            }
            else
            {
                masked = reqKey ? "未配置 Key" : "无需 API Key";
                secState = !reqKey ? SecretProtectionState.NotRequired : SecretProtectionState.Missing;
            }

            return new ChannelSummaryDto
            {
                Id = p.Id,
                Name = p.Name,
                Preset = p.Preset,
                Protocol = p.Protocol,
                BaseUrl = p.BaseUrl ?? "",
                Model = p.Model ?? "",
                MaskedKey = masked,
                ApiKeyCount = keyCount,
                Enabled = p.Enabled,
                SupportsVision = BuiltinCatalog.IsVisionCapableProtocol(p.Protocol),
                SecretState = secState
            };
        }

        public static List<GlossaryTermDto> BuildGlossaryDtos(DesktopSettingsData settings)
        {
            var list = new List<GlossaryTermDto>();
            if (settings == null || settings.Glossary == null) return list;
            for (int i = 0; i < settings.Glossary.Count; i++)
            {
                var g = settings.Glossary[i];
                list.Add(new GlossaryTermDto
                {
                    K = g.K ?? "",
                    V = g.V ?? "",
                    Domain = g.Domain ?? "",
                    CaseSensitive = g.CaseSensitive,
                    Enabled = g.Enabled,
                    Group = g.Group ?? "",
                    Note = g.Note ?? ""
                });
            }
            return list;
        }

        public static string ExportMarginV2Json(DesktopSettingsData s, bool includeSecrets)
        {
            var root = new Dictionary<string, object>(StringComparer.Ordinal);
            root["schemaVersion"] = 2;
            root["uiColorMode"] = s.UiColorMode == "light" ? "paper" : (s.UiColorMode == "dark" ? "night" : (s.UiColorMode ?? "paper"));
            root["interfaceLang"] = s.InterfaceLang ?? "zh-CN";
            root["sourceLang"] = s.SourceLang ?? "auto";
            root["targetLang"] = s.TargetLang ?? "zh-CN";

            var r = s.Routing ?? new SceneRoutingData();
            var rDict = new Dictionary<string, object>(StringComparer.Ordinal);
            rDict["webpage"] = r.Webpage ?? "google-free";
            rDict["input"] = r.Input ?? "inherit";
            rDict["subtitle"] = r.Subtitle ?? "inherit";
            rDict["hover"] = r.Hover ?? "inherit";
            rDict["selection"] = r.Selection ?? "inherit";
            rDict["pdf"] = r.Pdf ?? "inherit";
            rDict["image"] = r.Image ?? "inherit";
            root["routing"] = rDict;

            var provs = new Dictionary<string, object>(StringComparer.Ordinal);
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
                    pDict["baseUrl"] = includeSecrets
                        ? (DpapiSecretProtector.IsUndecryptableBlob(p.BaseUrl) ? "" : (p.BaseUrl ?? ""))
                        : RedactUrlIfSensitive(p.BaseUrl ?? "", isDeepLx);

                    if (p.Endpoints != null && p.Endpoints.Count > 0)
                    {
                        var exportedEps = new List<string>(p.Endpoints.Count);
                        for (int i = 0; i < p.Endpoints.Count; i++)
                        {
                            string ep = p.Endpoints[i] ?? "";
                            exportedEps.Add(includeSecrets
                                ? (DpapiSecretProtector.IsUndecryptableBlob(ep) ? "" : ep)
                                : RedactUrlIfSensitive(ep, isDeepLx));
                        }
                        pDict["endpoints"] = exportedEps;
                    }

                    pDict["apiKeys"] = includeSecrets ? (object)ProviderExecutionPool.NormalizeApiKeys(p.ApiKeys) : new object[0];
                    pDict["model"] = p.Model ?? "";
                    pDict["models"] = p.Models ?? new List<string>();
                    pDict["enableContext"] = p.EnableContext;
                    pDict["enableRichHtml"] = p.EnableRichHtml;
                    pDict["stream"] = p.Stream ?? "auto";
                    pDict["rateLimitRps"] = p.RateLimitRps;
                    pDict["maxConcurrency"] = p.MaxConcurrency;

                    var tp = new Dictionary<string, object>(StringComparer.Ordinal);
                    if (p.TemperaturePolicy != null && p.TemperaturePolicy.Mode == "custom" && p.TemperaturePolicy.Value.HasValue)
                    {
                        tp["mode"] = "custom";
                        tp["value"] = p.TemperaturePolicy.Value.Value;
                    }
                    else
                    {
                        tp["mode"] = "omit";
                    }
                    pDict["temperaturePolicy"] = tp;

                    var kp = new Dictionary<string, object>(StringComparer.Ordinal);
                    kp["mode"] = p.ThinkingPolicy != null ? (p.ThinkingPolicy.Mode ?? "provider-default") : "provider-default";
                    pDict["thinkingPolicy"] = kp;

                    provs[kv.Key] = pDict;
                }
            }
            root["providers"] = provs;
            root["providerOrder"] = s.ProviderOrder ?? new List<string>();

            var gList = new List<object>();
            if (s.Glossary != null)
            {
                for (int i = 0; i < s.Glossary.Count; i++)
                {
                    var g = s.Glossary[i];
                    var gd = new Dictionary<string, object>(StringComparer.Ordinal);
                    gd["k"] = g.K ?? "";
                    gd["v"] = g.V ?? "";
                    if (!string.IsNullOrWhiteSpace(g.Domain)) gd["domain"] = g.Domain;
                    if (g.CaseSensitive) gd["caseSensitive"] = true;
                    if (!g.Enabled) gd["enabled"] = false;
                    if (!string.IsNullOrWhiteSpace(g.Group)) gd["group"] = g.Group;
                    if (!string.IsNullOrWhiteSpace(g.Note)) gd["note"] = g.Note;
                    gList.Add(gd);
                }
            }
            root["glossary"] = gList;
            root["enabledGlossaryPacks"] = s.EnabledGlossaryPacks ?? new List<string>();
            return JsonHelper.SerializePretty(root);
        }

        public static string RedactUrlIfSensitive(string url, bool isDeepLx)
        {
            if (string.IsNullOrWhiteSpace(url)) return "";
            if (DpapiSecretProtector.IsUndecryptableBlob(url)) return DpapiSecretProtector.RedactedPlaceholder;

            string trimmed = DpapiSecretProtector.Unprotect(url).Trim();
            if (trimmed.Length == 0) return "";
            if (string.Equals(trimmed, DpapiSecretProtector.RedactedPlaceholder, StringComparison.OrdinalIgnoreCase))
            {
                return DpapiSecretProtector.RedactedPlaceholder;
            }

            bool hadScheme = ExplicitSchemeRe.IsMatch(trimmed);
            string candidate = hadScheme ? trimmed : ("https://" + trimmed);
            Uri parsed;
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out parsed))
            {
                string fb = Regex.Replace(trimmed, @"://[^/\s@]+@", "://" + DpapiSecretProtector.RedactedPlaceholder + "@");
                fb = Regex.Replace(
                    fb,
                    @"([?&](?:key|api[-_]?key|x[-_]?api[-_]?key|token|access[-_]?token|auth|auth[-_]?key|auth[-_]?token|secret|password)=)[^&#\s]*",
                    "$1" + DpapiSecretProtector.RedactedPlaceholder,
                    RegexOptions.IgnoreCase);
                return InlineSecretTokenRe.Replace(fb, DpapiSecretProtector.RedactedPlaceholder);
            }

            bool treatAsDeepLx = isDeepLx ||
                                 (parsed.Host != null && parsed.Host.IndexOf("deeplx", StringComparison.OrdinalIgnoreCase) >= 0);

            var sb = new StringBuilder(trimmed.Length + 16);
            if (hadScheme)
            {
                sb.Append(parsed.Scheme);
                sb.Append("://");
            }
            if (!string.IsNullOrEmpty(parsed.UserInfo))
            {
                sb.Append(DpapiSecretProtector.RedactedPlaceholder);
                sb.Append('@');
            }
            sb.Append(parsed.Host);
            if (!parsed.IsDefaultPort)
            {
                sb.Append(':');
                sb.Append(parsed.Port.ToString(CultureInfo.InvariantCulture));
            }

            string rawPath = parsed.AbsolutePath ?? "";
            if (rawPath.Length > 0 && !(rawPath == "/" && !trimmed.EndsWith("/", StringComparison.Ordinal) && string.IsNullOrEmpty(parsed.Query) && string.IsNullOrEmpty(parsed.Fragment)))
            {
                string[] parts = rawPath.Split('/');
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i > 0) sb.Append('/');
                    string seg = parts[i];
                    if (seg.Length == 0) continue;

                    string unescaped = SafeUnescapeUriComponent(seg);
                    bool isSecretSeg = SecretTokenValueRe.IsMatch(unescaped) ||
                                       InlineSecretTokenRe.IsMatch(unescaped) ||
                                       (treatAsDeepLx &&
                                        !string.Equals(unescaped, DpapiSecretProtector.RedactedPlaceholder, StringComparison.OrdinalIgnoreCase) &&
                                        !SafeDeepLxPathSegmentRe.IsMatch(unescaped));
                    sb.Append(isSecretSeg ? DpapiSecretProtector.RedactedPlaceholder : seg);
                }
            }

            if (!string.IsNullOrEmpty(parsed.Query) && parsed.Query.StartsWith("?", StringComparison.Ordinal))
            {
                sb.Append('?');
                string[] qParts = parsed.Query.Substring(1).Split('&');
                for (int i = 0; i < qParts.Length; i++)
                {
                    if (i > 0) sb.Append('&');
                    string qp = qParts[i];
                    int eq = qp.IndexOf('=');
                    if (eq > 0)
                    {
                        string qk = qp.Substring(0, eq);
                        string qv = qp.Substring(eq + 1);
                        string qkDecoded = SafeUnescapeUriComponent(qk);
                        string qvDecoded = SafeUnescapeUriComponent(qv);
                        if (SensitiveQueryKeyRe.IsMatch(qkDecoded) ||
                            SecretTokenValueRe.IsMatch(qvDecoded) ||
                            InlineSecretTokenRe.IsMatch(qvDecoded))
                        {
                            sb.Append(qk);
                            sb.Append('=');
                            sb.Append(DpapiSecretProtector.RedactedPlaceholder);
                            continue;
                        }
                    }
                    sb.Append(InlineSecretTokenRe.Replace(qp, DpapiSecretProtector.RedactedPlaceholder));
                }
            }

            if (!string.IsNullOrEmpty(parsed.Fragment))
            {
                sb.Append(InlineSecretTokenRe.Replace(parsed.Fragment, DpapiSecretProtector.RedactedPlaceholder));
            }

            return sb.ToString();
        }

        private static string SafeUnescapeUriComponent(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            try
            {
                return Uri.UnescapeDataString(value);
            }
            catch
            {
                return value;
            }
        }
    }
}
