using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MarginDesktop.Core
{
    public sealed class ProviderHttpException : Exception
    {
        public int StatusCode { get; private set; }
        public string ResponseBody { get; private set; }
        public string Endpoint { get; private set; }
        public string UsedApiKey { get; private set; }

        public ProviderHttpException(int statusCode, string responseBody, string endpoint, string usedApiKey)
            : base(string.Format("HTTP {0} from {1}", statusCode, endpoint))
        {
            StatusCode = statusCode;
            ResponseBody = responseBody ?? "";
            Endpoint = endpoint ?? "";
            UsedApiKey = usedApiKey;
        }
    }

    public sealed class ProviderTruncatedException : Exception
    {
        public string Reason { get; private set; }
        public string Protocol { get; private set; }
        public int HttpStatus { get; private set; }

        public ProviderTruncatedException(string reason, string protocol, int httpStatus)
            : base(string.Format("Provider response truncated ({0}, protocol={1}, status={2}).", reason, protocol, httpStatus))
        {
            Reason = reason ?? "premature-eof";
            Protocol = protocol ?? "";
            HttpStatus = httpStatus;
        }
    }

    public sealed class AiCallParameters
    {
        public ProviderConfigData Provider { get; set; }
        public string Scene { get; set; }
        public string Action { get; set; }
        public string Endpoint { get; set; }
        public string ApiKey { get; set; }
        public string ModelOverride { get; set; }
        public string SystemPrompt { get; set; }
        public string UserPrompt { get; set; }
        public string ImageDataUrl { get; set; }
        public double? EffectiveTemperature { get; set; }
        public bool OmitReasoningEffort { get; set; }
        public bool DisallowReasoningEffortNone { get; set; }
        public bool Stream { get; set; }
        public Action<string> OnRawDelta { get; set; }
        public int ConnectTimeoutMs { get; set; }
        public int StreamIdleTimeoutMs { get; set; }
        public CancellationToken CancellationToken { get; set; }

        public AiCallParameters()
        {
            ConnectTimeoutMs = 25000;
            StreamIdleTimeoutMs = 45000;
        }
    }

    public sealed class AiCallResponse
    {
        public string Content { get; set; }
        public int HttpStatus { get; set; }
        public bool SentReasoningEffort { get; set; }
    }

    public static class ProviderClients
    {
        public const string AnthropicApiVersion = "2023-06-01";
        public const int DefaultGoogleWebMaxChars = 2800;

        private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

        private static HttpClient CreateDefaultHttpClient()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)0x00000C00;
                ServicePointManager.DefaultConnectionLimit = 32;
            }
            catch
            {
            }

            var handler = new HttpClientHandler();
            handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            var client = new HttpClient(handler);
            client.Timeout = Timeout.InfiniteTimeSpan; // Managed per-request via CancellationTokenSource
            return client;
        }

        public static Dictionary<string, object> BuildOpenAiRequestBody(
            ProviderConfigData provider,
            string model,
            string scene,
            string systemPrompt,
            string userPrompt,
            string imageDataUrl,
            double? effectiveTemperature,
            bool omitReasoningEffort,
            bool stream,
            out bool sentReasoningEffort)
        {
            string unusedEffortVal;
            return BuildOpenAiRequestBody(
                provider, model, scene, "translate", systemPrompt, userPrompt, imageDataUrl,
                effectiveTemperature, omitReasoningEffort, false, stream, out sentReasoningEffort, out unusedEffortVal);
        }

        public static Dictionary<string, object> BuildOpenAiRequestBody(
            ProviderConfigData provider,
            string model,
            string scene,
            string action,
            string systemPrompt,
            string userPrompt,
            string imageDataUrl,
            double? effectiveTemperature,
            bool omitReasoningEffort,
            bool disallowReasoningEffortNone,
            bool stream,
            out bool sentReasoningEffort,
            out string sentReasoningEffortValue)
        {
            sentReasoningEffort = false;
            sentReasoningEffortValue = null;
            var messages = new List<object>();

            if (!string.IsNullOrWhiteSpace(systemPrompt))
            {
                var sysMsg = new Dictionary<string, object>(StringComparer.Ordinal);
                sysMsg["role"] = "system";
                sysMsg["content"] = systemPrompt;
                messages.Add(sysMsg);
            }

            var userMsg = new Dictionary<string, object>(StringComparer.Ordinal);
            userMsg["role"] = "user";
            if (!string.IsNullOrWhiteSpace(imageDataUrl))
            {
                var textPart = new Dictionary<string, object>(StringComparer.Ordinal);
                textPart["type"] = "text";
                textPart["text"] = userPrompt ?? "";

                var urlObj = new Dictionary<string, object>(StringComparer.Ordinal);
                urlObj["url"] = imageDataUrl;

                var imgPart = new Dictionary<string, object>(StringComparer.Ordinal);
                imgPart["type"] = "image_url";
                imgPart["image_url"] = urlObj;

                userMsg["content"] = new object[] { textPart, imgPart };
            }
            else
            {
                userMsg["content"] = userPrompt ?? "";
            }
            messages.Add(userMsg);

            var body = new Dictionary<string, object>(StringComparer.Ordinal);
            body["model"] = model;
            body["messages"] = messages;

            // Layer 1: Omit temperature key completely unless finite custom value resolved!
            if (effectiveTemperature.HasValue && !double.IsNaN(effectiveTemperature.Value) && !double.IsInfinity(effectiveTemperature.Value))
            {
                body["temperature"] = effectiveTemperature.Value;
            }

            if (stream)
            {
                body["stream"] = true;
            }

            ApplyOpenAiThinkingPolicy(
                body, provider, model, scene, action,
                omitReasoningEffort, disallowReasoningEffortNone,
                out sentReasoningEffort, out sentReasoningEffortValue);
            return body;
        }

        private static void ApplyOpenAiThinkingPolicy(
            Dictionary<string, object> body,
            ProviderConfigData provider,
            string model,
            string scene,
            string action,
            bool omitReasoningEffort,
            bool disallowReasoningEffortNone,
            out bool sentReasoningEffort,
            out string sentReasoningEffortValue)
        {
            sentReasoningEffort = false;
            sentReasoningEffortValue = null;
            var thinking = provider != null && provider.ThinkingPolicy != null
                ? provider.ThinkingPolicy
                : new ThinkingPolicyData();
            string mode = thinking.Mode ?? "provider-default";
            string mTrim = (model ?? "").Trim();
            string normAct = string.IsNullOrWhiteSpace(action) ? "translate" : action.Trim().ToLowerInvariant();
            bool isExplainOrSummarize = normAct == "explain" || normAct == "summarize";
            string zeroOrLowEffort = disallowReasoningEffortNone ? "low" : "none";

            bool isZhipu = (provider != null && string.Equals(provider.Preset, "zhipu", StringComparison.OrdinalIgnoreCase)) ||
                           mTrim.StartsWith("glm-", StringComparison.OrdinalIgnoreCase);
            bool isOpenAiReasoning = Regex.IsMatch(mTrim, @"^(?:o[1-9]|gpt-(?:[5-9]|\d{2,}))(?:[-._]|$)", RegexOptions.IgnoreCase);
            bool isQwen = Regex.IsMatch(mTrim, @"\b(?:qwen|qwq)", RegexOptions.IgnoreCase);

            // Fast interactive path for Input Quick-Translate (Triple-Space & Alt+I):
            // Send "none" (falling back to "low" -> omit if endpoint rejects "none") for 0 reasoning_tokens!
            if (string.Equals(scene, "input", StringComparison.OrdinalIgnoreCase))
            {
                if (isZhipu)
                {
                    var t = new Dictionary<string, object>(StringComparer.Ordinal);
                    t["type"] = "disabled";
                    body["thinking"] = t;
                }
                else if (TemperatureGuard.IsOpenAiLightReasoningModel(mTrim) || isOpenAiReasoning)
                {
                    if (!omitReasoningEffort)
                    {
                        body["reasoning_effort"] = zeroOrLowEffort;
                        sentReasoningEffort = true;
                        sentReasoningEffortValue = zeroOrLowEffort;
                    }
                }
                else if (isQwen)
                {
                    body["enable_thinking"] = false;
                }
                return;
            }

            if (string.Equals(mode, "provider-default", StringComparison.OrdinalIgnoreCase))
            {
                if (!omitReasoningEffort && (TemperatureGuard.IsOpenAiLightReasoningModel(mTrim) || isOpenAiReasoning))
                {
                    if (isExplainOrSummarize)
                    {
                        body["reasoning_effort"] = "low";
                        sentReasoningEffort = true;
                        sentReasoningEffortValue = "low";
                    }
                    else if (normAct == "translate" && PromptEngine.IsSingleItemDesktopDirectScene(scene))
                    {
                        body["reasoning_effort"] = zeroOrLowEffort;
                        sentReasoningEffort = true;
                        sentReasoningEffortValue = zeroOrLowEffort;
                    }
                }
                return;
            }

            if (string.Equals(mode, "disabled", StringComparison.OrdinalIgnoreCase))
            {
                if (isZhipu)
                {
                    var t = new Dictionary<string, object>(StringComparer.Ordinal);
                    t["type"] = "disabled";
                    body["thinking"] = t;
                }
                else if (isOpenAiReasoning)
                {
                    if (!omitReasoningEffort)
                    {
                        string eff = isExplainOrSummarize ? "low" : zeroOrLowEffort;
                        body["reasoning_effort"] = eff;
                        sentReasoningEffort = true;
                        sentReasoningEffortValue = eff;
                    }
                }
                else if (isQwen)
                {
                    body["enable_thinking"] = false;
                }
                else
                {
                    var t = new Dictionary<string, object>(StringComparer.Ordinal);
                    t["type"] = "disabled";
                    body["thinking"] = t;
                }
                return;
            }

            if (string.Equals(mode, "enabled", StringComparison.OrdinalIgnoreCase))
            {
                // On single-item desktop translate (selection/ocr/quick), still prefer "none" (or "low" on explain/summarize)
                // while keeping "medium" for batch webpage mode!
                if (isOpenAiReasoning && PromptEngine.IsSingleItemDesktopDirectScene(scene))
                {
                    if (!omitReasoningEffort)
                    {
                        string eff = isExplainOrSummarize ? "low" : zeroOrLowEffort;
                        body["reasoning_effort"] = eff;
                        sentReasoningEffort = true;
                        sentReasoningEffortValue = eff;
                    }
                    return;
                }

                if (isZhipu)
                {
                    var t = new Dictionary<string, object>(StringComparer.Ordinal);
                    t["type"] = "enabled";
                    body["thinking"] = t;
                }
                else if (isOpenAiReasoning)
                {
                    if (!omitReasoningEffort)
                    {
                        body["reasoning_effort"] = "medium";
                        sentReasoningEffort = true;
                        sentReasoningEffortValue = "medium";
                    }
                }
                else if (isQwen)
                {
                    body["enable_thinking"] = true;
                    if (thinking.BudgetTokens.HasValue && thinking.BudgetTokens.Value > 0)
                    {
                        body["thinking_budget"] = thinking.BudgetTokens.Value;
                    }
                }
                else
                {
                    var t = new Dictionary<string, object>(StringComparer.Ordinal);
                    t["type"] = "enabled";
                    if (thinking.BudgetTokens.HasValue && thinking.BudgetTokens.Value > 0)
                    {
                        t["budget_tokens"] = thinking.BudgetTokens.Value;
                    }
                    body["thinking"] = t;
                }
            }
        }

        public static async Task<AiCallResponse> ExecuteOpenAiChatAsync(AiCallParameters p, HttpClient customClient = null)
        {
            HttpClient client = customClient ?? SharedHttpClient;
            string model = !string.IsNullOrWhiteSpace(p.ModelOverride) ? p.ModelOverride : p.Provider.Model;
            bool sentReasoningEffort;
            string sentReasoningVal;
            var body = BuildOpenAiRequestBody(
                p.Provider, model, p.Scene, p.Action ?? "translate", p.SystemPrompt, p.UserPrompt, p.ImageDataUrl,
                p.EffectiveTemperature, p.OmitReasoningEffort, p.DisallowReasoningEffortNone, p.Stream,
                out sentReasoningEffort, out sentReasoningVal);

            string jsonPayload = JsonHelper.SerializeCompact(body);

            using (var req = new HttpRequestMessage(HttpMethod.Post, p.Endpoint))
            {
                req.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                if (p.Stream)
                {
                    req.Headers.TryAddWithoutValidation("Accept", "text/event-stream");
                }
                if (!string.IsNullOrWhiteSpace(p.ApiKey))
                {
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + p.ApiKey);
                }
                ApplyExtraHeaders(req, p.Provider.ExtraHeaders);

                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(p.CancellationToken))
                {
                    connectCts.CancelAfter(p.ConnectTimeoutMs);
                    HttpResponseMessage response = await client.SendAsync(
                        req,
                        p.Stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                        connectCts.Token).ConfigureAwait(false);

                    using (response)
                    {
                        int status = (int)response.StatusCode;
                        if (!response.IsSuccessStatusCode)
                        {
                            string errBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            throw new ProviderHttpException(status, errBody, p.Endpoint, p.ApiKey);
                        }

                        if (!p.Stream)
                        {
                            string rawText = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            var json = JsonHelper.DeserializeObject(rawText);
                            if (json == null)
                            {
                                throw new InvalidDataException("Invalid JSON response from OpenAI-compatible endpoint.");
                            }
                            if (json.ContainsKey("error") && !json.ContainsKey("choices"))
                            {
                                throw new ProviderHttpException(502, JsonHelper.SerializeCompact(json["error"]), p.Endpoint, p.ApiKey);
                            }
                            string nonStreamFinish = ExtractOpenAiFinishReason(json);
                            if (nonStreamFinish == "length" || nonStreamFinish == "content_filter")
                            {
                                throw new ProviderTruncatedException(nonStreamFinish, "openai-chat", status);
                            }
                            string content = ExtractOpenAiNonStreamContent(json);
                            return new AiCallResponse { Content = content, HttpStatus = status, SentReasoningEffort = sentReasoningEffort };
                        }

                        // Switch from connect timeout to per-chunk SSE idle timeout
                        var fullSb = new StringBuilder(512);
                        string streamFinishReason = null;
                        SseStreamSummary sseSummary;
                        using (Stream bodyStream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            sseSummary = await SseStreamReader.ReadAsync(bodyStream, delegate(SseFrame frame)
                            {
                                string trimmed = (frame.Data ?? "").Trim();
                                if (trimmed.Length == 0) return false;
                                var parsed = JsonHelper.DeserializeObject(trimmed);
                                if (parsed == null) return false;
                                if (parsed.ContainsKey("error") && parsed["error"] != null)
                                {
                                    throw new ProviderHttpException(502, JsonHelper.SerializeCompact(parsed["error"]), p.Endpoint, p.ApiKey);
                                }
                                string fr = ExtractOpenAiFinishReason(parsed);
                                if (!string.IsNullOrEmpty(fr))
                                {
                                    streamFinishReason = fr;
                                }
                                string deltaText = ExtractOpenAiStreamDelta(parsed);
                                if (!string.IsNullOrEmpty(deltaText))
                                {
                                    fullSb.Append(deltaText);
                                    if (p.OnRawDelta != null) p.OnRawDelta(deltaText);
                                }
                                return false;
                            }, p.CancellationToken, p.StreamIdleTimeoutMs).ConfigureAwait(false);
                        }

                        if (streamFinishReason == "length" || streamFinishReason == "content_filter")
                        {
                            throw new ProviderTruncatedException(streamFinishReason, "openai-chat", status);
                        }
                        bool hasTerminalStop = sseSummary.SawDone ||
                                               streamFinishReason == "stop" ||
                                               streamFinishReason == "end_turn" ||
                                               streamFinishReason == "stop_sequence";
                        if (!hasTerminalStop)
                        {
                            throw new ProviderTruncatedException("premature-eof", "openai-chat", status);
                        }

                        return new AiCallResponse
                        {
                            Content = fullSb.ToString(),
                            HttpStatus = status,
                            SentReasoningEffort = sentReasoningEffort
                        };
                    }
                }
            }
        }

        private static string ExtractOpenAiFinishReason(Dictionary<string, object> json)
        {
            if (json == null || !json.ContainsKey("choices")) return null;
            var choices = JsonHelper.AsList(json["choices"]);
            if (choices == null || choices.Count == 0) return null;
            var first = JsonHelper.AsDict(choices[0]);
            return first != null ? JsonHelper.GetNonEmptyString(first, "finish_reason") : null;
        }

        private static string ExtractOpenAiNonStreamContent(Dictionary<string, object> json)
        {
            if (!json.ContainsKey("choices")) return "";
            var choices = JsonHelper.AsList(json["choices"]);
            if (choices == null || choices.Count == 0) return "";
            var first = JsonHelper.AsDict(choices[0]);
            if (first == null) return "";
            object msgObj;
            var msg = first.TryGetValue("message", out msgObj) ? JsonHelper.AsDict(msgObj) : null;
            if (msg != null && msg.ContainsKey("content"))
            {
                return ExtractOpenAiContentField(msg["content"]);
            }
            return JsonHelper.GetString(first, "text", "");
        }

        private static string ExtractOpenAiStreamDelta(Dictionary<string, object> parsed)
        {
            if (!parsed.ContainsKey("choices")) return "";
            var choices = JsonHelper.AsList(parsed["choices"]);
            if (choices == null || choices.Count == 0) return "";
            var first = JsonHelper.AsDict(choices[0]);
            if (first == null) return "";
            object deltaObj;
            var delta = first.TryGetValue("delta", out deltaObj) ? JsonHelper.AsDict(deltaObj) : null;
            if (delta != null && delta.ContainsKey("content"))
            {
                return ExtractOpenAiContentField(delta["content"]);
            }
            return JsonHelper.GetString(first, "text", "");
        }

        private static string ExtractOpenAiContentField(object content)
        {
            if (content == null) return "";
            var s = content as string;
            if (s != null) return s;
            var list = JsonHelper.AsList(content);
            if (list != null)
            {
                var sb = new StringBuilder();
                for (int i = 0; i < list.Count; i++)
                {
                    var partStr = list[i] as string;
                    if (partStr != null)
                    {
                        sb.Append(partStr);
                    }
                    else
                    {
                        var partDict = JsonHelper.AsDict(list[i]);
                        if (partDict != null)
                        {
                            sb.Append(JsonHelper.GetString(partDict, "text", ""));
                        }
                    }
                }
                return sb.ToString();
            }
            return "";
        }

        public static Dictionary<string, object> BuildAnthropicRequestBody(
            ProviderConfigData provider,
            string model,
            string systemPrompt,
            string userPrompt,
            string imageDataUrl,
            double? effectiveTemperature,
            bool stream,
            string scene = null)
        {
            var thinking = provider != null && provider.ThinkingPolicy != null
                ? provider.ThinkingPolicy
                : new ThinkingPolicyData();
            bool isInputScene = string.Equals(scene, "input", StringComparison.OrdinalIgnoreCase);
            bool thinkingEnabled = !isInputScene && string.Equals(thinking.Mode, "enabled", StringComparison.OrdinalIgnoreCase);
            int budget = (thinkingEnabled && thinking.BudgetTokens.HasValue && thinking.BudgetTokens.Value > 0)
                ? thinking.BudgetTokens.Value
                : 2048;
            int maxTokens = thinkingEnabled ? Math.Max(8192, budget + 8192) : 8192;

            var contentBlocks = new List<object>();
            if (!string.IsNullOrWhiteSpace(imageDataUrl))
            {
                contentBlocks.Add(BuildAnthropicImageBlock(imageDataUrl));
            }
            var textBlock = new Dictionary<string, object>(StringComparer.Ordinal);
            textBlock["type"] = "text";
            textBlock["text"] = userPrompt ?? "";
            contentBlocks.Add(textBlock);

            var userMsg = new Dictionary<string, object>(StringComparer.Ordinal);
            userMsg["role"] = "user";
            userMsg["content"] = contentBlocks;

            var body = new Dictionary<string, object>(StringComparer.Ordinal);
            body["model"] = model;
            body["max_tokens"] = maxTokens;
            body["messages"] = new object[] { userMsg };

            if (!string.IsNullOrWhiteSpace(systemPrompt))
            {
                body["system"] = systemPrompt;
            }

            if (!thinkingEnabled && effectiveTemperature.HasValue && !double.IsNaN(effectiveTemperature.Value))
            {
                body["temperature"] = effectiveTemperature.Value;
            }

            if (thinkingEnabled)
            {
                var tObj = new Dictionary<string, object>(StringComparer.Ordinal);
                tObj["type"] = "enabled";
                tObj["budget_tokens"] = budget;
                body["thinking"] = tObj;
            }

            if (stream)
            {
                body["stream"] = true;
            }
            return body;
        }

        private static Dictionary<string, object> BuildAnthropicImageBlock(string imageDataUrl)
        {
            Match m = Regex.Match((imageDataUrl ?? "").Trim(), @"^data:([^;,]+);base64,([\s\S]+)$", RegexOptions.IgnoreCase);
            var block = new Dictionary<string, object>(StringComparer.Ordinal);
            block["type"] = "image";
            var src = new Dictionary<string, object>(StringComparer.Ordinal);
            if (m.Success)
            {
                src["type"] = "base64";
                src["media_type"] = m.Groups[1].Value.ToLowerInvariant();
                src["data"] = Regex.Replace(m.Groups[2].Value, @"\s+", "");
            }
            else
            {
                src["type"] = "url";
                src["url"] = imageDataUrl;
            }
            block["source"] = src;
            return block;
        }

        public static async Task<AiCallResponse> ExecuteAnthropicMessagesAsync(AiCallParameters p, HttpClient customClient = null)
        {
            HttpClient client = customClient ?? SharedHttpClient;
            string model = !string.IsNullOrWhiteSpace(p.ModelOverride) ? p.ModelOverride : p.Provider.Model;
            var body = BuildAnthropicRequestBody(
                p.Provider, model, p.SystemPrompt, p.UserPrompt, p.ImageDataUrl, p.EffectiveTemperature, p.Stream, p.Scene);

            string jsonPayload = JsonHelper.SerializeCompact(body);

            using (var req = new HttpRequestMessage(HttpMethod.Post, p.Endpoint))
            {
                req.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                req.Headers.TryAddWithoutValidation("anthropic-version", AnthropicApiVersion);
                if (p.Stream)
                {
                    req.Headers.TryAddWithoutValidation("Accept", "text/event-stream");
                }
                if (!string.IsNullOrWhiteSpace(p.ApiKey))
                {
                    req.Headers.TryAddWithoutValidation("x-api-key", p.ApiKey);
                }
                ApplyExtraHeaders(req, p.Provider.ExtraHeaders);

                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(p.CancellationToken))
                {
                    connectCts.CancelAfter(p.ConnectTimeoutMs);
                    HttpResponseMessage response = await client.SendAsync(
                        req,
                        p.Stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                        connectCts.Token).ConfigureAwait(false);

                    using (response)
                    {
                        int status = (int)response.StatusCode;
                        if (!response.IsSuccessStatusCode)
                        {
                            string errBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            throw new ProviderHttpException(status, errBody, p.Endpoint, p.ApiKey);
                        }

                        if (!p.Stream)
                        {
                            string rawText = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            var json = JsonHelper.DeserializeObject(rawText);
                            if (json == null)
                            {
                                throw new InvalidDataException("Invalid JSON response from Anthropic endpoint.");
                            }
                            if (JsonHelper.GetString(json, "type", "") == "error" || json.ContainsKey("error"))
                            {
                                throw new ProviderHttpException(502, rawText, p.Endpoint, p.ApiKey);
                            }
                            string stopReason = JsonHelper.GetNonEmptyString(json, "stop_reason");
                            if (stopReason == "max_tokens" || stopReason == "refusal")
                            {
                                throw new ProviderTruncatedException(stopReason, "anthropic-messages", status);
                            }
                            var blocks = json.ContainsKey("content") ? JsonHelper.AsList(json["content"]) : null;
                            var sb = new StringBuilder();
                            if (blocks != null)
                            {
                                for (int i = 0; i < blocks.Count; i++)
                                {
                                    var b = JsonHelper.AsDict(blocks[i]);
                                    if (b != null && JsonHelper.GetString(b, "type", "") == "text")
                                    {
                                        sb.Append(JsonHelper.GetString(b, "text", ""));
                                    }
                                }
                            }
                            return new AiCallResponse { Content = sb.ToString(), HttpStatus = status, SentReasoningEffort = false };
                        }

                        var fullSb = new StringBuilder(512);
                        string streamStopReason = null;
                        bool sawMessageStop = false;
                        SseStreamSummary antSummary;
                        using (Stream bodyStream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            antSummary = await SseStreamReader.ReadAsync(bodyStream, delegate(SseFrame frame)
                            {
                                if (frame.EventName == "message_stop")
                                {
                                    sawMessageStop = true;
                                }
                                string trimmed = (frame.Data ?? "").Trim();
                                if (trimmed.Length == 0) return sawMessageStop;
                                var parsed = JsonHelper.DeserializeObject(trimmed);
                                if (parsed == null) return sawMessageStop;

                                string evType = JsonHelper.GetString(parsed, "type", frame.EventName ?? "");
                                if (evType == "error")
                                {
                                    throw new ProviderHttpException(502, trimmed, p.Endpoint, p.ApiKey);
                                }
                                var deltaObj = parsed.ContainsKey("delta") ? JsonHelper.AsDict(parsed["delta"]) : null;
                                var msgObj = parsed.ContainsKey("message") ? JsonHelper.AsDict(parsed["message"]) : null;
                                string candStop = (deltaObj != null ? JsonHelper.GetNonEmptyString(deltaObj, "stop_reason") : null) ??
                                                  JsonHelper.GetNonEmptyString(parsed, "stop_reason") ??
                                                  (msgObj != null ? JsonHelper.GetNonEmptyString(msgObj, "stop_reason") : null);
                                if (candStop != null)
                                {
                                    streamStopReason = candStop;
                                }
                                if (evType == "message_stop" || sawMessageStop)
                                {
                                    sawMessageStop = true;
                                    return true;
                                }
                                if (evType == "content_block_delta" && deltaObj != null)
                                {
                                    if (JsonHelper.GetString(deltaObj, "type", "") == "text_delta")
                                    {
                                        string txt = JsonHelper.GetString(deltaObj, "text", "");
                                        if (txt.Length > 0)
                                        {
                                            fullSb.Append(txt);
                                            if (p.OnRawDelta != null) p.OnRawDelta(txt);
                                        }
                                    }
                                }
                                return false;
                            }, p.CancellationToken, p.StreamIdleTimeoutMs).ConfigureAwait(false);
                        }

                        if (streamStopReason == "max_tokens" || streamStopReason == "refusal")
                        {
                            throw new ProviderTruncatedException(streamStopReason, "anthropic-messages", status);
                        }
                        bool antTerminal = sawMessageStop ||
                                           antSummary.SawDone ||
                                           streamStopReason == "end_turn" ||
                                           streamStopReason == "stop_sequence" ||
                                           streamStopReason == "stop";
                        if (!antTerminal)
                        {
                            throw new ProviderTruncatedException("premature-eof", "anthropic-messages", status);
                        }

                        return new AiCallResponse { Content = fullSb.ToString(), HttpStatus = status, SentReasoningEffort = false };
                    }
                }
            }
        }

        public static string MapToDeepLxLang(string code, bool isTarget)
        {
            string c = (code ?? "").Trim();
            if (string.Equals(c, "auto", StringComparison.OrdinalIgnoreCase) || c.Length == 0)
            {
                return isTarget ? "ZH" : "auto";
            }
            if (string.Equals(c, "zh-CN", StringComparison.OrdinalIgnoreCase) || string.Equals(c, "zh", StringComparison.OrdinalIgnoreCase)) return "ZH";
            if (string.Equals(c, "zh-TW", StringComparison.OrdinalIgnoreCase)) return "ZH-HANT";
            int dash = c.IndexOf('-');
            string basePart = (dash > 0 ? c.Substring(0, dash) : c).ToUpperInvariant();
            return (basePart == "AUTO" && isTarget) ? "ZH" : basePart;
        }

        public static async Task<AiCallResponse> ExecuteDeepLxAsync(
            ProviderConfigData provider,
            string endpoint,
            string apiKey,
            string payloadText,
            string fromLang,
            string toLang,
            int timeoutMs,
            CancellationToken cancellationToken,
            HttpClient customClient = null)
        {
            HttpClient client = customClient ?? SharedHttpClient;
            var payload = new Dictionary<string, object>(StringComparer.Ordinal);
            payload["text"] = payloadText ?? "";
            payload["source_lang"] = MapToDeepLxLang(fromLang, false);
            payload["target_lang"] = MapToDeepLxLang(toLang, true);

            using (var req = new HttpRequestMessage(HttpMethod.Post, endpoint))
            {
                req.Content = new StringContent(JsonHelper.SerializeCompact(payload), Encoding.UTF8, "application/json");
                if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
                }
                if (provider != null) ApplyExtraHeaders(req, provider.ExtraHeaders);

                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    cts.CancelAfter(timeoutMs);
                    using (HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false))
                    {
                        int status = (int)resp.StatusCode;
                        string rawBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (!resp.IsSuccessStatusCode)
                        {
                            throw new ProviderHttpException(status, rawBody, endpoint, apiKey);
                        }
                        var json = JsonHelper.DeserializeObject(rawBody);
                        if (json == null)
                        {
                            throw new InvalidDataException("Invalid JSON response from DeepLX endpoint.");
                        }
                        int innerCode = JsonHelper.GetInt(json, "code", 200);
                        if (innerCode >= 400)
                        {
                            throw new ProviderHttpException(innerCode, rawBody, endpoint, apiKey);
                        }

                        string translated = JsonHelper.GetNonEmptyString(json, "data");
                        if (translated == null && json.ContainsKey("alternatives"))
                        {
                            var alts = JsonHelper.AsList(json["alternatives"]);
                            if (alts != null && alts.Count > 0 && alts[0] is string) translated = (string)alts[0];
                        }
                        if (translated == null && json.ContainsKey("translations"))
                        {
                            var trs = JsonHelper.AsList(json["translations"]);
                            if (trs != null && trs.Count > 0)
                            {
                                var tr0 = JsonHelper.AsDict(trs[0]);
                                if (tr0 != null) translated = JsonHelper.GetString(tr0, "text", null);
                            }
                        }
                        if (translated == null)
                        {
                            translated = JsonHelper.GetString(json, "text", null);
                        }
                        if (translated == null)
                        {
                            if (string.IsNullOrWhiteSpace(payloadText)) translated = "";
                            else throw new InvalidDataException("DeepLX response missing translated data field.");
                        }
                        return new AiCallResponse { Content = translated, HttpStatus = status };
                    }
                }
            }
        }

        public static async Task<AiCallResponse> ExecuteGoogleWebAsync(
            ProviderConfigData provider,
            string endpoint,
            string payloadText,
            string fromLang,
            string toLang,
            int timeoutMs,
            CancellationToken cancellationToken,
            HttpClient customClient = null)
        {
            if (string.IsNullOrWhiteSpace(payloadText))
            {
                return new AiCallResponse { Content = "", HttpStatus = 200 };
            }

            string sl = (string.IsNullOrWhiteSpace(fromLang) || string.Equals(fromLang, "auto", StringComparison.OrdinalIgnoreCase))
                ? "auto"
                : fromLang.Trim();
            string tl = (string.IsNullOrWhiteSpace(toLang) || string.Equals(toLang, "auto", StringComparison.OrdinalIgnoreCase))
                ? "zh-CN"
                : toLang.Trim();

            var pieces = SplitOversizedForGoogleWeb(payloadText, DefaultGoogleWebMaxChars);
            var sb = new StringBuilder(payloadText.Length + 32);
            int lastStatus = 200;

            for (int i = 0; i < pieces.Count; i++)
            {
                string piece = pieces[i];
                if (string.IsNullOrWhiteSpace(piece))
                {
                    sb.Append(piece);
                    continue;
                }
                AiCallResponse single = await FetchSingleGoogleChunkAsync(provider, endpoint, sl, tl, piece, timeoutMs, cancellationToken, customClient).ConfigureAwait(false);
                lastStatus = single.HttpStatus;
                if (sb.Length > 0 && single.Content.Length > 0 && !char.IsWhiteSpace(sb[sb.Length - 1]) && !char.IsWhiteSpace(single.Content[0]))
                {
                    if (!IsCjkChar(sb[sb.Length - 1]) && !IsCjkChar(single.Content[0]))
                    {
                        sb.Append(' ');
                    }
                }
                sb.Append(single.Content.Trim());
            }

            return new AiCallResponse { Content = sb.ToString(), HttpStatus = lastStatus };
        }

        private static async Task<AiCallResponse> FetchSingleGoogleChunkAsync(
            ProviderConfigData provider,
            string endpoint,
            string sl,
            string tl,
            string chunkText,
            int timeoutMs,
            CancellationToken cancellationToken,
            HttpClient customClient)
        {
            HttpClient client = customClient ?? SharedHttpClient;
            string sep = endpoint.Contains("?") ? "&" : "?";
            string fullUrl = string.Format(
                CultureInfo.InvariantCulture,
                "{0}{1}client=gtx&sl={2}&tl={3}&dt=t&q={4}",
                endpoint,
                sep,
                Uri.EscapeDataString(sl),
                Uri.EscapeDataString(tl),
                Uri.EscapeDataString(chunkText));

            using (var req = new HttpRequestMessage(HttpMethod.Get, fullUrl))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) MarginDesktop/2.3.7");
                if (provider != null) ApplyExtraHeaders(req, provider.ExtraHeaders);

                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    cts.CancelAfter(timeoutMs);
                    using (HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false))
                    {
                        int status = (int)resp.StatusCode;
                        string rawBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (!resp.IsSuccessStatusCode)
                        {
                            throw new ProviderHttpException(status, rawBody, endpoint, null);
                        }
                        object parsed = JsonHelper.Deserialize(rawBody);
                        string translated = ParseGoogleGtxResponse(parsed);
                        return new AiCallResponse { Content = translated, HttpStatus = status };
                    }
                }
            }
        }

        public static string ParseGoogleGtxResponse(object rawJson)
        {
            var rootList = JsonHelper.AsList(rawJson);
            if (rootList == null || rootList.Count == 0)
            {
                throw new InvalidDataException("Unexpected Google Translate response root structure.");
            }
            var sentences = JsonHelper.AsList(rootList[0]);
            if (sentences == null)
            {
                throw new InvalidDataException("Unexpected Google Translate sentences structure.");
            }
            var sb = new StringBuilder();
            for (int i = 0; i < sentences.Count; i++)
            {
                var tuple = JsonHelper.AsList(sentences[i]);
                if (tuple != null && tuple.Count > 0 && tuple[0] is string)
                {
                    sb.Append((string)tuple[0]);
                }
            }
            return sb.ToString();
        }

        public static List<string> SplitOversizedForGoogleWeb(string text, int maxEncodedChars)
        {
            int limit = Math.Max(200, maxEncodedChars);
            var outPieces = new List<string>();
            if (string.IsNullOrEmpty(text) || MeasureGoogleEncodedLength(text) <= limit)
            {
                outPieces.Add(text ?? "");
                return outPieces;
            }

            // Tokenize keeping <m-g .../> / <m0> tags intact while scanning character/sentence boundaries
            MatchCollection tokens = Regex.Matches(text, @"<\/?m(?:-g\b[^>]*|\d+|_term_\d+)\/?>|[\s\S]");
            var current = new StringBuilder();
            int currentEncoded = 0;
            int lastBreakCharIdx = -1;

            for (int i = 0; i < tokens.Count; i++)
            {
                string tok = tokens[i].Value;
                int tokCost = MeasureGoogleEncodedLength(tok);

                if (current.Length > 0 && currentEncoded + tokCost > limit)
                {
                    if (lastBreakCharIdx > 0 && lastBreakCharIdx >= current.Length / 4)
                    {
                        string full = current.ToString();
                        string head = full.Substring(0, lastBreakCharIdx);
                        string tail = full.Substring(lastBreakCharIdx);
                        outPieces.Add(head);
                        current.Clear();
                        current.Append(tail).Append(tok);
                        currentEncoded = MeasureGoogleEncodedLength(current.ToString());
                    }
                    else
                    {
                        outPieces.Add(current.ToString());
                        current.Clear();
                        current.Append(tok);
                        currentEncoded = tokCost;
                    }
                    lastBreakCharIdx = IsSentenceBreakToken(tok) ? current.Length : -1;
                    continue;
                }

                current.Append(tok);
                currentEncoded += tokCost;
                if (IsSentenceBreakToken(tok) || (tok == " " && currentEncoded >= limit / 2))
                {
                    lastBreakCharIdx = current.Length;
                }
            }

            if (current.Length > 0)
            {
                outPieces.Add(current.ToString());
            }
            return outPieces;
        }

        private static int MeasureGoogleEncodedLength(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            return Math.Max(s.Length, Uri.EscapeDataString(s).Length);
        }

        private static bool IsSentenceBreakToken(string tok)
        {
            if (string.IsNullOrEmpty(tok) || tok.Length != 1) return false;
            char c = tok[0];
            return c == '\n' || c == '.' || c == '!' || c == '?' || c == ';' ||
                   c == '。' || c == '！' || c == '？' || c == '；';
        }

        private static bool IsCjkChar(char c)
        {
            return (c >= '\u3000' && c <= '\u30FF') ||
                   (c >= '\u3400' && c <= '\u4DBF') ||
                   (c >= '\u4E00' && c <= '\u9FFF') ||
                   (c >= '\uFF00' && c <= '\uFFEF');
        }

        private static void ApplyExtraHeaders(HttpRequestMessage req, Dictionary<string, string> extraHeaders)
        {
            if (extraHeaders == null || extraHeaders.Count == 0) return;
            foreach (var kv in extraHeaders)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
                if (string.Equals(kv.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                req.Headers.TryAddWithoutValidation(kv.Key.Trim(), kv.Value);
            }
        }
    }
}
