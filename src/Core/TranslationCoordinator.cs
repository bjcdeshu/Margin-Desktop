using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MarginDesktop.Core
{
    public sealed class TranslationJobRequest
    {
        public string RequestId { get; set; }
        public string Scene { get; set; }
        public string Action { get; set; }
        public string ExplicitProviderId { get; set; }
        public string ExplicitModel { get; set; }
        public string FromLang { get; set; }
        public string ToLang { get; set; }
        public string SourceText { get; set; }
        public byte[] ImagePngBytes { get; set; }
        public bool UseVision { get; set; }
        public bool Stream { get; set; }
        public bool BypassCache { get; set; }
        public string ContextTitle { get; set; }
        public Action<string> OnRouteResolved { get; set; }
        public Action<string> OnCleanDelta { get; set; }
        public Action<string, string> OnProgressSnapshot { get; set; }
        public CancellationToken CancellationToken { get; set; }

        public TranslationJobRequest()
        {
            RequestId = Guid.NewGuid().ToString("N");
            Scene = "selection";
            Action = "translate";
            FromLang = "auto";
            ToLang = "auto";
            Stream = true;
            BypassCache = false;
        }
    }

    public sealed class TranslationJobResult
    {
        public bool Ok { get; set; }
        public string RequestId { get; set; }
        public string ProviderId { get; set; }
        public string ProviderName { get; set; }
        public string Model { get; set; }
        public string RouteDisplay { get; set; }
        public string TranslatedText { get; set; }
        public bool FromCache { get; set; }
        public MarginDesktop.Contracts.CacheHitKind CacheHit { get; set; }
        public string ResolvedTargetLang { get; set; }
        public DiagnosticSnapshotData Diagnostic { get; set; }
        public string ErrorMessage { get; set; }
        public bool IsTruncated { get; set; }
    }

    public sealed class TranslationCoordinator : IDisposable
    {
        private const int MaxTransientRetries = 2;
        private static readonly HashSet<int> TransientHttpStatuses = new HashSet<int> { 408, 429, 500, 502, 503, 504 };
        private static readonly Regex CjkDetectRe = new Regex(@"[\u3040-\u30FF\u3400-\u4DBF\u4E00-\u9FFF]", RegexOptions.Compiled);
        private static readonly Regex SecretPatternRe = new Regex(@"\b(?:sk-[A-Za-z0-9_-]{8,}|dplx_[A-Za-z0-9_-]{6,})\b|(?:Bearer\s+)\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly SettingsStore _settingsStore;
        private readonly TranslationCache _cache;
        private readonly ProviderExecutionPool _pool;
        private readonly HttpClient _customHttpClient;
        private readonly int _retryBaseDelayMs;
        private bool _disposed;

        public TranslationCoordinator(
            SettingsStore settingsStore,
            TranslationCache cache = null,
            ProviderExecutionPool pool = null,
            HttpClient customHttpClient = null,
            int retryBaseDelayMs = 500)
        {
            if (settingsStore == null) throw new ArgumentNullException("settingsStore");
            _settingsStore = settingsStore;
            _cache = cache ?? new TranslationCache(settingsStore.DataDirectory);
            _pool = pool ?? new ProviderExecutionPool();
            _customHttpClient = customHttpClient;
            _retryBaseDelayMs = Math.Max(0, retryBaseDelayMs);
        }

        public SettingsStore SettingsStore
        {
            get { return _settingsStore; }
        }

        public TranslationCache Cache
        {
            get { return _cache; }
        }

        public ProviderExecutionPool Pool
        {
            get { return _pool; }
        }

        public static string ResolveEffectiveTargetLanguage(string requestedToLang, string sourceText, DesktopSettingsData settings)
        {
            string configuredDefault = (settings != null &&
                                        !string.IsNullOrWhiteSpace(settings.TargetLang) &&
                                        !string.Equals(settings.TargetLang.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
                ? settings.TargetLang.Trim()
                : "zh-CN";

            if (!string.IsNullOrWhiteSpace(requestedToLang) &&
                !string.Equals(requestedToLang.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
            {
                return MarginConfigImporter.NormalizeLang(requestedToLang.Trim(), configuredDefault);
            }

            // Smart auto direction: if source is predominantly CJK and default target is Chinese, flip to English!
            if (!string.IsNullOrWhiteSpace(sourceText) && IsPredominantlyCjk(sourceText))
            {
                if (configuredDefault.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                {
                    return "en";
                }
            }
            return configuredDefault;
        }

        public static string ResolveInputQuickTargetLanguage(string sourceText, DesktopSettingsData settings)
        {
            var inp = (settings != null && settings.Input != null) ? settings.Input : new InputTranslateData();
            string primary = (!string.IsNullOrWhiteSpace(inp.TargetLang) && !string.Equals(inp.TargetLang.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
                ? inp.TargetLang.Trim()
                : "en";
            string fallback = (!string.IsNullOrWhiteSpace(inp.FallbackTargetLang) && !string.Equals(inp.FallbackTargetLang.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
                ? inp.FallbackTargetLang.Trim()
                : "zh-CN";

            if (IsPredominantlyCjk(sourceText))
            {
                return primary.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "en" : primary;
            }
            // Source is English / non-CJK: if primary target is English, flip to fallback (e.g. zh-CN)
            if (primary.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            {
                return fallback;
            }
            return primary;
        }

        public static bool IsPredominantlyCjk(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            int cjkCount = 0;
            int asciiLetters = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((c >= '\u3040' && c <= '\u30FF') || (c >= '\u3400' && c <= '\u4DBF') || (c >= '\u4E00' && c <= '\u9FFF'))
                {
                    cjkCount++;
                }
                else if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))
                {
                    asciiLetters++;
                }
            }
            return cjkCount > 0 && (cjkCount * 3 >= asciiLetters);
        }

        public async Task<TranslationJobResult> ExecuteAsync(TranslationJobRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            DesktopSettingsData settings = _settingsStore.GetSnapshot();
            var effectiveGlossary = GlossaryEngine.ResolveEffectiveGlossary(settings);

            string effectiveScene = request.UseVision ? "image" : (request.Scene ?? "selection");
            string providerId = BuiltinCatalog.ResolveProviderIdForScene(effectiveScene, settings, request.ExplicitProviderId);

            ProviderConfigData provider;
            if (!settings.Providers.TryGetValue(providerId, out provider) || provider == null)
            {
                provider = BuiltinCatalog.CreateDefaultGoogleFreeProvider();
                providerId = provider.Id;
            }

            string effectiveModel = !string.IsNullOrWhiteSpace(request.ExplicitModel)
                ? request.ExplicitModel.Trim()
                : ((request.UseVision && !string.IsNullOrWhiteSpace(settings.DedicatedVisionModel) && provider.Id == settings.DedicatedVisionProviderId)
                    ? settings.DedicatedVisionModel.Trim()
                    : provider.Model);

            string routeDisplay = string.Format("{0} · {1}", provider.Name, effectiveModel);
            if (request.OnRouteResolved != null)
            {
                try { request.OnRouteResolved(routeDisplay); } catch { }
            }

            string toLang = ResolveEffectiveTargetLanguage(request.ToLang, request.SourceText, settings);
            string fromLang = string.IsNullOrWhiteSpace(request.FromLang) ? (settings.SourceLang ?? "auto") : request.FromLang;

            if (request.UseVision && request.ImagePngBytes != null && request.ImagePngBytes.Length > 0)
            {
                return await ExecuteVisionInternalAsync(request, settings, provider, effectiveModel, routeDisplay, fromLang, toLang, effectiveGlossary).ConfigureAwait(false);
            }

            string srcText = request.SourceText ?? "";
            if (string.IsNullOrWhiteSpace(srcText))
            {
                return new TranslationJobResult
                {
                    Ok = true,
                    RequestId = request.RequestId,
                    ProviderId = provider.Id,
                    ProviderName = provider.Name,
                    Model = effectiveModel,
                    RouteDisplay = routeDisplay,
                    TranslatedText = "",
                    FromCache = false
                };
            }

            bool isAi = BuiltinCatalog.IsVisionCapableProtocol(provider.Protocol);
            AssistantConfigData assistant = null;
            if (isAi && !string.IsNullOrWhiteSpace(provider.AssistantId))
            {
                settings.Assistants.TryGetValue(provider.AssistantId, out assistant);
            }
            else if (isAi && settings.Assistants.ContainsKey("builtin-yaml"))
            {
                // Default to Margin's fast editorial YAML assistant when none specified
                assistant = settings.Assistants["builtin-yaml"];
            }

            string resolvedEndpoint = string.Equals(provider.Protocol, "deeplx", StringComparison.OrdinalIgnoreCase)
                ? EndpointResolver.ResolveDeepLxEndpoints(provider)[0]
                : EndpointResolver.ResolveEndpointForProvider(provider);

            string codecId = !isAi
                ? "single-text"
                : ((string.Equals(request.Action, "explain", StringComparison.OrdinalIgnoreCase) || string.Equals(request.Action, "summarize", StringComparison.OrdinalIgnoreCase))
                    ? "markdown"
                    : ((PromptEngine.IsSingleItemDesktopDirectScene(effectiveScene) && PromptEngine.IsBuiltinOrEmptyAssistant(assistant))
                        ? "direct-plain"
                        : (assistant != null ? assistant.Codec : "json-batch")));

            bool useCache = !request.BypassCache &&
                            !string.Equals(effectiveScene, "input", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(effectiveScene, "service-test", StringComparison.OrdinalIgnoreCase);

            string cacheKey = null;
            if (useCache)
            {
                cacheKey = TranslationCache.MakeCacheKey(new CacheKeyInput
                {
                    ProviderId = provider.Id,
                    Protocol = provider.Protocol,
                    Endpoint = resolvedEndpoint,
                    Model = effectiveModel,
                    AssistantId = provider.AssistantId,
                    CodecId = codecId,
                    Scene = effectiveScene,
                    Action = request.Action ?? "translate",
                    FromLang = fromLang,
                    ToLang = toLang,
                    TemperaturePolicy = provider.TemperaturePolicy,
                    ThinkingPolicy = provider.ThinkingPolicy,
                    Assistant = assistant,
                    Glossary = effectiveGlossary,
                    DomainOrTitle = request.ContextTitle,
                    SourceText = srcText
                });

                string cachedValue;
                MarginDesktop.Contracts.CacheHitKind hitKind;
                if (_cache.TryGet(cacheKey, out cachedValue, out hitKind) && !string.IsNullOrEmpty(cachedValue))
                {
                    if (request.OnCleanDelta != null)
                    {
                        try { request.OnCleanDelta(cachedValue); } catch { }
                    }
                    if (request.OnProgressSnapshot != null)
                    {
                        try { request.OnProgressSnapshot(cachedValue, cachedValue); } catch { }
                    }
                    return new TranslationJobResult
                    {
                        Ok = true,
                        RequestId = request.RequestId,
                        ProviderId = provider.Id,
                        ProviderName = provider.Name,
                        Model = effectiveModel,
                        RouteDisplay = routeDisplay,
                        TranslatedText = cachedValue,
                        FromCache = true,
                        CacheHit = hitKind,
                        ResolvedTargetLang = toLang
                    };
                }
            }

            TranslationJobResult liveResult;
            if (!isAi)
            {
                liveResult = await ExecuteNonAiMtAsync(request, provider, effectiveModel, routeDisplay, fromLang, toLang, effectiveGlossary).ConfigureAwait(false);
            }
            else
            {
                liveResult = await ExecuteSelfHealingAiTextAsync(request, provider, effectiveModel, routeDisplay, assistant, fromLang, toLang, effectiveGlossary).ConfigureAwait(false);
            }

            if (liveResult.Ok && !liveResult.IsTruncated && useCache && cacheKey != null && !string.IsNullOrEmpty(liveResult.TranslatedText))
            {
                _cache.Put(cacheKey, liveResult.TranslatedText, false);
            }

            return liveResult;
        }

        public async Task<TranslationJobResult> TestProviderConnectionAsync(string providerId, string modelOverride, CancellationToken cancellationToken)
        {
            var req = new TranslationJobRequest
            {
                Scene = "service-test",
                Action = "translate",
                ExplicitProviderId = providerId,
                ExplicitModel = string.IsNullOrWhiteSpace(modelOverride) ? null : modelOverride,
                FromLang = "en",
                ToLang = "zh-CN",
                SourceText = "Quiet paper makes bilingual reading effortless.",
                Stream = false,
                BypassCache = true,
                CancellationToken = cancellationToken
            };
            return await ExecuteAsync(req).ConfigureAwait(false);
        }

        private async Task<TranslationJobResult> ExecuteNonAiMtAsync(
            TranslationJobRequest request,
            ProviderConfigData provider,
            string effectiveModel,
            string routeDisplay,
            string fromLang,
            string toLang,
            IList<GlossaryEntryData> glossary)
        {
            var sw = Stopwatch.StartNew();
            var protectedBatch = GlossaryEngine.ProtectGlossaryTokens(
                new string[] { request.SourceText },
                glossary,
                request.ContextTitle);
            string protectedText = protectedBatch.Texts[0];

            bool isDeepLx = string.Equals(provider.Protocol, "deeplx", StringComparison.OrdinalIgnoreCase);
            List<string> deeplxEndpoints = isDeepLx ? EndpointResolver.ResolveDeepLxEndpoints(provider) : null;
            string googleEndpoint = !isDeepLx ? EndpointResolver.ResolveEndpointForProvider(provider) : null;

            int attempts = 0;
            int transientRetries = 0;
            string currentEndpoint = isDeepLx ? deeplxEndpoints[0] : googleEndpoint;

            while (true)
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                attempts++;
                string apiKey = _pool.AcquireApiKey(provider.Id, provider.ApiKeys);
                if (isDeepLx)
                {
                    currentEndpoint = _pool.AcquireEndpoint(provider.Id, deeplxEndpoints);
                }

                AiCallResponse mtResp = null;
                Exception caughtError = null;

                try
                {
                    mtResp = await _pool.ExecuteScheduledAsync(provider, request.CancellationToken, async delegate
                    {
                        if (isDeepLx)
                        {
                            return await ProviderClients.ExecuteDeepLxAsync(
                                provider, currentEndpoint, apiKey, protectedText, fromLang, toLang, 18000, request.CancellationToken, _customHttpClient).ConfigureAwait(false);
                        }
                        return await ProviderClients.ExecuteGoogleWebAsync(
                            provider, currentEndpoint, protectedText, fromLang, toLang, 18000, request.CancellationToken, _customHttpClient).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (request.CancellationToken.IsCancellationRequested) throw;
                    caughtError = new TimeoutException("Translation request timed out.");
                }
                catch (Exception ex)
                {
                    caughtError = ex;
                }

                if (caughtError == null && mtResp != null)
                {
                    string restored = GlossaryEngine.RestoreGlossaryTokens(mtResp.Content, protectedBatch.PlaceholderMap);
                    if (request.OnCleanDelta != null && restored.Length > 0)
                    {
                        try { request.OnCleanDelta(restored); } catch { }
                    }

                    var diag = BuildDiagnostic(
                        request.Scene, "single-text", provider, effectiveModel, currentEndpoint,
                        "omitted-default", null, false, mtResp.HttpStatus, "ok", false, attempts, sw.ElapsedMilliseconds, null);

                    return new TranslationJobResult
                    {
                        Ok = true,
                        RequestId = request.RequestId,
                        ProviderId = provider.Id,
                        ProviderName = provider.Name,
                        Model = effectiveModel,
                        RouteDisplay = routeDisplay,
                        TranslatedText = restored,
                        FromCache = false,
                        Diagnostic = diag
                    };
                }

                var httpEx = caughtError as ProviderHttpException;
                bool shouldRetry = false;
                if (httpEx != null)
                {
                    if (httpEx.StatusCode == 429)
                    {
                        _pool.MarkKeyRateLimited(provider.Id, httpEx.UsedApiKey);
                    }
                    if (isDeepLx && (httpEx.StatusCode == 429 || httpEx.StatusCode >= 500))
                    {
                        _pool.MarkEndpointUnhealthy(provider.Id, currentEndpoint);
                    }
                    if (TransientHttpStatuses.Contains(httpEx.StatusCode) && transientRetries < MaxTransientRetries)
                    {
                        transientRetries++;
                        shouldRetry = true;
                    }
                }
                else
                {
                    if (isDeepLx)
                    {
                        _pool.MarkEndpointUnhealthy(provider.Id, currentEndpoint);
                    }
                    bool isTimeout = caughtError is TimeoutException;
                    int maxNetRetries = isTimeout ? (isDeepLx && deeplxEndpoints.Count > 1 ? 1 : 0) : MaxTransientRetries;
                    if (transientRetries < maxNetRetries)
                    {
                        transientRetries++;
                        shouldRetry = true;
                    }
                }

                if (shouldRetry)
                {
                    int waitMs = transientRetries == 1 ? _retryBaseDelayMs : (_retryBaseDelayMs * 3);
                    if (waitMs > 0)
                    {
                        await Task.Delay(waitMs, request.CancellationToken).ConfigureAwait(false);
                    }
                    continue;
                }

                int? errStatus = httpEx != null ? (int?)httpEx.StatusCode : null;
                string sanitized = SanitizeErrorMessage(caughtError, provider);
                var failDiag = BuildDiagnostic(
                    request.Scene, "single-text", provider, effectiveModel, currentEndpoint,
                    "omitted-default", null, false, errStatus,
                    ClassifyDiagnosticKind(false, errStatus, false), false, attempts, sw.ElapsedMilliseconds, sanitized);

                return new TranslationJobResult
                {
                    Ok = false,
                    RequestId = request.RequestId,
                    ProviderId = provider.Id,
                    ProviderName = provider.Name,
                    Model = effectiveModel,
                    RouteDisplay = routeDisplay,
                    ErrorMessage = sanitized,
                    Diagnostic = failDiag
                };
            }
        }

        private async Task<TranslationJobResult> ExecuteSelfHealingAiTextAsync(
            TranslationJobRequest request,
            ProviderConfigData provider,
            string effectiveModel,
            string routeDisplay,
            AssistantConfigData assistant,
            string fromLang,
            string toLang,
            IList<GlossaryEntryData> glossary)
        {
            var protectedBatch = GlossaryEngine.ProtectGlossaryTokens(
                new string[] { request.SourceText },
                glossary,
                request.ContextTitle);

            EncodedPromptResult encoded = PromptEngine.BuildPrompt(
                request.Scene,
                request.Action,
                fromLang,
                toLang,
                request.SourceText,
                assistant,
                glossary,
                request.ContextTitle);

            bool useStream = request.Stream && !string.Equals(provider.Stream, "off", StringComparison.OrdinalIgnoreCase);

            return await RunSelfHealingAiLoopAsync(
                request,
                provider,
                effectiveModel,
                routeDisplay,
                assistant,
                encoded,
                null,
                useStream,
                protectedBatch.PlaceholderMap).ConfigureAwait(false);
        }

        private async Task<TranslationJobResult> ExecuteVisionInternalAsync(
            TranslationJobRequest request,
            DesktopSettingsData settings,
            ProviderConfigData provider,
            string effectiveModel,
            string routeDisplay,
            string fromLang,
            string toLang,
            IList<GlossaryEntryData> glossary)
        {
            if (!BuiltinCatalog.IsVisionCapableProtocol(provider.Protocol))
            {
                return new TranslationJobResult
                {
                    Ok = false,
                    RequestId = request.RequestId,
                    ProviderId = provider.Id,
                    ProviderName = provider.Name,
                    Model = effectiveModel,
                    RouteDisplay = routeDisplay,
                    ErrorMessage = string.Format("当前通道「{0}」不支持多模态视觉输入；请在设置中配置支持视觉的 OpenAI 兼容或 Claude 模型。", provider.Name)
                };
            }

            string imageDataUrl = "data:image/png;base64," + Convert.ToBase64String(request.ImagePngBytes);
            EncodedPromptResult encoded = PromptEngine.BuildVisionPrompt(fromLang, toLang, glossary);
            bool useStream = request.Stream && !string.Equals(provider.Stream, "off", StringComparison.OrdinalIgnoreCase);

            return await RunSelfHealingAiLoopAsync(
                request,
                provider,
                effectiveModel,
                routeDisplay,
                null,
                encoded,
                imageDataUrl,
                useStream,
                null).ConfigureAwait(false);
        }

        private async Task<TranslationJobResult> RunSelfHealingAiLoopAsync(
            TranslationJobRequest request,
            ProviderConfigData provider,
            string effectiveModel,
            string routeDisplay,
            AssistantConfigData assistant,
            EncodedPromptResult encoded,
            string imageDataUrl,
            bool useStream,
            Dictionary<int, string> placeholderMap)
        {
            var sw = Stopwatch.StartNew();
            string resolvedEndpoint = EndpointResolver.ResolveEndpointForProvider(provider);
            string capabilityKey = TemperatureGuard.MakeCapabilityKey(resolvedEndpoint, effectiveModel);
            ModelCapabilityRecord cachedCap = _settingsStore.GetModelCapability(capabilityKey);

            var resolvedTemp = TemperatureGuard.ResolveEffectiveTemperature(
                effectiveModel,
                provider.TemperaturePolicy,
                assistant,
                cachedCap);

            double? currentTemperature = resolvedTemp.Value;
            string currentTrace = resolvedTemp.Trace;
            bool omitReasoningEffort = (cachedCap != null && cachedCap.SupportsReasoningEffort.HasValue && !cachedCap.SupportsReasoningEffort.Value);
            bool disallowReasoningNone = (cachedCap != null && cachedCap.DisallowsReasoningEffortNone.HasValue && cachedCap.DisallowsReasoningEffortNone.Value);

            if (string.Equals(provider.Protocol, "anthropic-messages", StringComparison.OrdinalIgnoreCase) &&
                provider.ThinkingPolicy != null &&
                string.Equals(provider.ThinkingPolicy.Mode, "enabled", StringComparison.OrdinalIgnoreCase) &&
                currentTemperature.HasValue)
            {
                currentTemperature = null;
                currentTrace = "omitted-reasoning-guard";
            }

            int attempts = 0;
            int transientRetries = 0;
            bool strippedTemperature = false;
            bool downgradedReasoningNone = false;
            bool strippedReasoningEffort = false;
            bool recoveredUnsupportedParam = false;

            while (true)
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                attempts++;

                var streamTracker = new StreamingTextTracker(
                    encoded.CodecId,
                    encoded.IsDirectMarkdown,
                    assistant != null ? assistant.Separator : "%%");

                int deltasEmittedThisAttempt = 0;
                Action<string> onRawDelta = null;
                if (useStream)
                {
                    onRawDelta = delegate(string rawChunk)
                    {
                        deltasEmittedThisAttempt++;
                        string incDelta;
                        string cleanSoFar = streamTracker.PushRawDelta(rawChunk, out incDelta);
                        if (!string.IsNullOrEmpty(incDelta))
                        {
                            string restoredDelta = placeholderMap != null
                                ? GlossaryEngine.RestoreGlossaryTokens(incDelta, placeholderMap)
                                : incDelta;
                            string restoredSoFar = placeholderMap != null
                                ? GlossaryEngine.RestoreGlossaryTokens(cleanSoFar, placeholderMap)
                                : cleanSoFar;
                            if (request.OnCleanDelta != null)
                            {
                                try { request.OnCleanDelta(restoredDelta); } catch { }
                            }
                            if (request.OnProgressSnapshot != null)
                            {
                                try { request.OnProgressSnapshot(restoredSoFar, restoredDelta); } catch { }
                            }
                        }
                    };
                }

                string apiKey = _pool.AcquireApiKey(provider.Id, provider.ApiKeys);
                if (string.IsNullOrEmpty(apiKey) && CoreContractBridge.HasUndecryptableKey(provider.ApiKeys))
                {
                    string undecryptableErr = string.Format("通道「{0}」的 API Key 为跨设备 DPAPI 密文，请在设置中重新填写 Key。", provider.Name);
                    var keyDiag = BuildDiagnostic(
                        request.Scene, encoded.CodecId, provider, effectiveModel, resolvedEndpoint,
                        currentTrace, currentTemperature, useStream, null, "auth-error", false,
                        attempts, sw.ElapsedMilliseconds, undecryptableErr);
                    return new TranslationJobResult
                    {
                        Ok = false,
                        RequestId = request.RequestId,
                        ProviderId = provider.Id,
                        ProviderName = provider.Name,
                        Model = effectiveModel,
                        RouteDisplay = routeDisplay,
                        ErrorMessage = undecryptableErr,
                        Diagnostic = keyDiag
                    };
                }

                bool sentReasoningProbe = false;
                string sentReasoningValue = null;
                if (string.Equals(provider.Protocol, "openai-chat", StringComparison.OrdinalIgnoreCase))
                {
                    ProviderClients.BuildOpenAiRequestBody(
                        provider, effectiveModel, request.Scene, request.Action ?? "translate", "", "", null,
                        currentTemperature, omitReasoningEffort, disallowReasoningNone, useStream,
                        out sentReasoningProbe, out sentReasoningValue);
                }

                AiCallResponse callResp = null;
                Exception caughtError = null;

                try
                {
                    callResp = await _pool.ExecuteScheduledAsync(provider, request.CancellationToken, async delegate
                    {
                        var callParams = new AiCallParameters
                        {
                            Provider = provider,
                            Scene = request.Scene,
                            Action = request.Action ?? "translate",
                            Endpoint = resolvedEndpoint,
                            ApiKey = apiKey,
                            ModelOverride = effectiveModel,
                            SystemPrompt = encoded.SystemPrompt,
                            UserPrompt = encoded.UserPrompt,
                            ImageDataUrl = imageDataUrl,
                            EffectiveTemperature = currentTemperature,
                            OmitReasoningEffort = omitReasoningEffort,
                            DisallowReasoningEffortNone = disallowReasoningNone,
                            Stream = useStream,
                            OnRawDelta = onRawDelta,
                            CancellationToken = request.CancellationToken
                        };

                        if (string.Equals(provider.Protocol, "anthropic-messages", StringComparison.OrdinalIgnoreCase))
                        {
                            return await ProviderClients.ExecuteAnthropicMessagesAsync(callParams, _customHttpClient).ConfigureAwait(false);
                        }
                        return await ProviderClients.ExecuteOpenAiChatAsync(callParams, _customHttpClient).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (request.CancellationToken.IsCancellationRequested) throw;
                    caughtError = new TimeoutException("AI provider connection timed out.");
                }
                catch (Exception ex)
                {
                    caughtError = ex;
                }

                if (caughtError == null && callResp != null)
                {
                    string decoded = PromptEngine.DecodeSingleItemOutput(
                        encoded.CodecId,
                        encoded.IsDirectMarkdown,
                        callResp.Content,
                        assistant);

                    if (placeholderMap != null && placeholderMap.Count > 0)
                    {
                        decoded = GlossaryEngine.RestoreGlossaryTokens(decoded, placeholderMap);
                    }

                    if (!useStream && request.OnCleanDelta != null && !string.IsNullOrEmpty(decoded))
                    {
                        try { request.OnCleanDelta(decoded); } catch { }
                    }

                    string kind = ClassifyDiagnosticKind(true, callResp.HttpStatus, recoveredUnsupportedParam);
                    var diag = BuildDiagnostic(
                        request.Scene, encoded.CodecId, provider, effectiveModel, resolvedEndpoint,
                        currentTrace, currentTemperature, useStream, callResp.HttpStatus, kind, false,
                        attempts, sw.ElapsedMilliseconds, null);

                    return new TranslationJobResult
                    {
                        Ok = true,
                        RequestId = request.RequestId,
                        ProviderId = provider.Id,
                        ProviderName = provider.Name,
                        Model = effectiveModel,
                        RouteDisplay = routeDisplay,
                        TranslatedText = decoded,
                        FromCache = false,
                        Diagnostic = diag
                    };
                }

                var httpEx = caughtError as ProviderHttpException;
                var truncEx = caughtError as ProviderTruncatedException;
                bool retryImmediately = false;
                int sleepBeforeRetryMs = 0;

                if (httpEx != null)
                {
                    // Defense 4b: Self-healing reasoning_effort step-down ("none" -> "low" -> omit) on HTTP 400/422 + persist capability cache
                    string reStep = sentReasoningProbe
                        ? TemperatureGuard.ClassifyReasoningEffortRetryStep(httpEx.StatusCode, httpEx.ResponseBody, sentReasoningValue)
                        : null;

                    if (reStep == "downgrade-to-low" && !downgradedReasoningNone)
                    {
                        downgradedReasoningNone = true;
                        disallowReasoningNone = true;
                        recoveredUnsupportedParam = true;
                        _settingsStore.RecordModelCapability(capabilityKey, null, null, httpEx.StatusCode, true);
                        retryImmediately = true;
                    }
                    else if ((reStep == "omit" || (reStep == "downgrade-to-low" && downgradedReasoningNone)) && !strippedReasoningEffort)
                    {
                        strippedReasoningEffort = true;
                        omitReasoningEffort = true;
                        recoveredUnsupportedParam = true;
                        _settingsStore.RecordModelCapability(capabilityKey, null, false, httpEx.StatusCode, true);
                        retryImmediately = true;
                    }
                    // Defense 4a: Strip temperature SECOND on HTTP 400/422 + persist capability cache
                    else if (!strippedTemperature &&
                             TemperatureGuard.ShouldStripTemperatureAndRetry(httpEx.StatusCode, httpEx.ResponseBody, currentTemperature.HasValue))
                    {
                        strippedTemperature = true;
                        currentTemperature = null;
                        currentTrace = "retried-after-400";
                        recoveredUnsupportedParam = true;
                        _settingsStore.RecordModelCapability(capabilityKey, false, null, httpEx.StatusCode);
                        retryImmediately = true;
                    }
                    else
                    {
                        if (httpEx.StatusCode == 429)
                        {
                            _pool.MarkKeyRateLimited(provider.Id, httpEx.UsedApiKey);
                        }
                        if (TransientHttpStatuses.Contains(httpEx.StatusCode) &&
                            transientRetries < MaxTransientRetries &&
                            deltasEmittedThisAttempt == 0)
                        {
                            transientRetries++;
                            retryImmediately = true;
                            sleepBeforeRetryMs = transientRetries == 1 ? _retryBaseDelayMs : (_retryBaseDelayMs * 3);
                        }
                    }
                }
                else if (truncEx != null)
                {
                    // Only retry premature network EOF when no partial streaming chunks were emitted yet;
                    // never retry max_tokens / length / content_filter / refusal truncations.
                    if (string.Equals(truncEx.Reason, "premature-eof", StringComparison.OrdinalIgnoreCase) &&
                        transientRetries < MaxTransientRetries &&
                        deltasEmittedThisAttempt == 0)
                    {
                        transientRetries++;
                        retryImmediately = true;
                        sleepBeforeRetryMs = transientRetries == 1 ? _retryBaseDelayMs : (_retryBaseDelayMs * 3);
                    }
                }
                else
                {
                    bool isTimeout = caughtError is TimeoutException;
                    if (!isTimeout && transientRetries < MaxTransientRetries && deltasEmittedThisAttempt == 0)
                    {
                        transientRetries++;
                        retryImmediately = true;
                        sleepBeforeRetryMs = transientRetries == 1 ? _retryBaseDelayMs : (_retryBaseDelayMs * 3);
                    }
                }

                if (retryImmediately)
                {
                    if (sleepBeforeRetryMs > 0)
                    {
                        await Task.Delay(sleepBeforeRetryMs, request.CancellationToken).ConfigureAwait(false);
                    }
                    continue;
                }

                if (truncEx != null)
                {
                    int? truncStatus = truncEx.HttpStatus > 0 ? (int?)truncEx.HttpStatus : null;
                    bool isPrematureEof = string.Equals(truncEx.Reason, "premature-eof", StringComparison.OrdinalIgnoreCase);
                    string truncErr = string.Format("模型输出被截断 ({0})，未写入缓存，请重试或精简内容。", truncEx.Reason);
                    var truncDiag = BuildDiagnostic(
                        request.Scene, encoded.CodecId, provider, effectiveModel, resolvedEndpoint,
                        currentTrace, currentTemperature, useStream, truncStatus,
                        isPrematureEof ? "network-error" : "invalid-response",
                        isPrematureEof,
                        attempts, sw.ElapsedMilliseconds, truncErr);

                    return new TranslationJobResult
                    {
                        Ok = false,
                        IsTruncated = true,
                        RequestId = request.RequestId,
                        ProviderId = provider.Id,
                        ProviderName = provider.Name,
                        Model = effectiveModel,
                        RouteDisplay = routeDisplay,
                        ErrorMessage = truncErr,
                        Diagnostic = truncDiag
                    };
                }

                int? statusVal = httpEx != null ? (int?)httpEx.StatusCode : null;
                string sanitizedErr = SanitizeErrorMessage(caughtError, provider);
                var failDiag = BuildDiagnostic(
                    request.Scene, encoded.CodecId, provider, effectiveModel, resolvedEndpoint,
                    currentTrace, currentTemperature, useStream, statusVal,
                    ClassifyDiagnosticKind(false, statusVal, recoveredUnsupportedParam),
                    statusVal.HasValue && TransientHttpStatuses.Contains(statusVal.Value),
                    attempts, sw.ElapsedMilliseconds, sanitizedErr);

                return new TranslationJobResult
                {
                    Ok = false,
                    RequestId = request.RequestId,
                    ProviderId = provider.Id,
                    ProviderName = provider.Name,
                    Model = effectiveModel,
                    RouteDisplay = routeDisplay,
                    ErrorMessage = sanitizedErr,
                    Diagnostic = failDiag
                };
            }
        }

        public static string SanitizeErrorMessage(Exception ex, ProviderConfigData provider)
        {
            if (ex == null) return "Unknown error.";
            var httpEx = ex as ProviderHttpException;
            string raw;
            if (httpEx != null)
            {
                string detail = (httpEx.ResponseBody ?? "").Trim();
                if (LooksLikeHtmlErrorPage(detail))
                {
                    if (httpEx.StatusCode == 429)
                    {
                        raw = "HTTP 429: 请求过于频繁（当前网络出口触发上游限流，请稍后重试或在设置中切换 AI 模型通道）";
                    }
                    else if (httpEx.StatusCode == 401 || httpEx.StatusCode == 403)
                    {
                        raw = string.Format("HTTP {0}: 请求被上游网关拦截（请检查 API Key 或网络出口权限）", httpEx.StatusCode);
                    }
                    else
                    {
                        raw = string.Format("HTTP {0}: 上游网关返回 HTML 错误页（请稍后重试或检查网络设置）", httpEx.StatusCode);
                    }
                }
                else
                {
                    detail = Regex.Replace(detail, @"\s+", " ").Trim();
                    if (detail.Length > 240) detail = detail.Substring(0, 240) + "...";
                    raw = string.Format("HTTP {0}: {1}", httpEx.StatusCode, detail.Length > 0 ? detail : httpEx.Message);
                }
            }
            else
            {
                raw = ex.Message ?? ex.GetType().Name;
            }

            if (provider != null && provider.ApiKeys != null)
            {
                for (int i = 0; i < provider.ApiKeys.Count; i++)
                {
                    string k = provider.ApiKeys[i];
                    if (!string.IsNullOrWhiteSpace(k) && k.Length >= 4)
                    {
                        raw = raw.Replace(k, DpapiSecretProtector.RedactedPlaceholder);
                    }
                }
            }
            return SecretPatternRe.Replace(raw, DpapiSecretProtector.RedactedPlaceholder);
        }

        private static bool LooksLikeHtmlErrorPage(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return false;
            return Regex.IsMatch(body, @"^\s*(?:<!DOCTYPE\s+html|<html\b|<head\b|<body\b)", RegexOptions.IgnoreCase) ||
                   (body.IndexOf("<html", StringComparison.OrdinalIgnoreCase) >= 0 && body.IndexOf("</html>", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static string ClassifyDiagnosticKind(bool ok, int? status, bool recovered)
        {
            if (ok)
            {
                return recovered ? "unsupported-param-recovered" : "ok";
            }
            if (status.HasValue)
            {
                int s = status.Value;
                if (s == 401 || s == 403) return "auth-error";
                if (s == 429) return "rate-limit";
                if (s == 400 || s == 422) return "bad-request";
                if (s >= 500) return "upstream-error";
            }
            return "network-error";
        }

        private static DiagnosticSnapshotData BuildDiagnostic(
            string scene,
            string codec,
            ProviderConfigData provider,
            string model,
            string resolvedEndpoint,
            string tempTrace,
            double? tempSent,
            bool stream,
            int? httpStatus,
            string kind,
            bool retryable,
            int attempts,
            long latencyMs,
            string sanitizedError)
        {
            string origin = "";
            string path = "";
            Uri uri;
            if (!string.IsNullOrWhiteSpace(resolvedEndpoint) && Uri.TryCreate(resolvedEndpoint, UriKind.Absolute, out uri))
            {
                string portPart = uri.IsDefaultPort ? "" : (":" + uri.Port.ToString(CultureInfo.InvariantCulture));
                origin = uri.Scheme + "://" + uri.Host + portPart;
                path = uri.AbsolutePath;
            }

            return new DiagnosticSnapshotData
            {
                Time = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Scene = scene ?? "selection",
                Codec = codec ?? "json-batch",
                ProviderId = provider != null ? provider.Id : "unknown",
                Preset = provider != null ? provider.Preset : "custom",
                Protocol = provider != null ? provider.Protocol : "openai-chat",
                EndpointOrigin = origin,
                EndpointPath = path,
                Model = model ?? "",
                TemperatureTrace = tempTrace ?? "omitted-default",
                TemperatureSent = tempSent,
                ThinkingMode = (provider != null && provider.ThinkingPolicy != null) ? provider.ThinkingPolicy.Mode : "provider-default",
                Stream = stream,
                HttpStatus = httpStatus,
                Kind = kind ?? "ok",
                Retryable = retryable,
                Attempts = attempts,
                LatencyMs = latencyMs,
                SanitizedError = sanitizedError
            };
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _cache.Dispose();
        }
    }
}
