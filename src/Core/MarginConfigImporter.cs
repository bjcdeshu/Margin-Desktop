using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MarginDesktop.Core
{
    public static class MarginConfigImporter
    {
        private static readonly HashSet<string> ValidCodecs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "yaml", "delimiter", "json-batch", "single-text"
        };

        private static readonly HashSet<string> ValidProtocols = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "openai-chat", "anthropic-messages", "deeplx", "google-web"
        };

        private static readonly HashSet<string> UnsupportedProprietaryMtIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bing", "baidu", "deepl", "volc", "tencent", "caiyun", "youdao",
            "papago", "yandex", "niutrans", "transmart", "azure", "amazon",
            "ibm", "sogou", "alibaba"
        };

        private static readonly Dictionary<string, string> KnownOapiCompatEndpoints = BuildKnownOapiCompatEndpoints();

        private static readonly HashSet<string> OapiCompatHints = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ai", "custom", "custom-ai", "oapi", "openai-compatible", "openrouter",
            "siliconflow", "siliconcloud", "groq", "moonshot", "kimi", "qwen",
            "dashscope", "yi", "doubao", "ark", "ollama", "xai", "grok", "mistral",
            "gemini-openai", "azure-openai"
        };

        private static Dictionary<string, string> BuildKnownOapiCompatEndpoints()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            d["openrouter"] = "https://openrouter.ai/api/v1/chat/completions";
            d["siliconflow"] = "https://api.siliconflow.cn/v1/chat/completions";
            d["siliconcloud"] = "https://api.siliconflow.cn/v1/chat/completions";
            d["groq"] = "https://api.groq.com/openai/v1/chat/completions";
            d["moonshot"] = "https://api.moonshot.cn/v1/chat/completions";
            d["kimi"] = "https://api.moonshot.cn/v1/chat/completions";
            d["ollama"] = "http://127.0.0.1:11434/v1/chat/completions";
            d["xai"] = "https://api.x.ai/v1/chat/completions";
            d["grok"] = "https://api.x.ai/v1/chat/completions";
            d["mistral"] = "https://api.mistral.ai/v1/chat/completions";
            return d;
        }

        public static List<string> SplitMultiValues(object raw)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            PushMultiValue(raw, result, seen);
            return result;
        }

        private static void PushMultiValue(object raw, List<string> result, HashSet<string> seen)
        {
            if (raw == null)
            {
                return;
            }
            var str = raw as string;
            if (str != null)
            {
                string[] parts = str.Split(new char[] { ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    string trimmed = parts[i].Trim();
                    if (trimmed.Length > 0 && seen.Add(trimmed))
                    {
                        result.Add(trimmed);
                    }
                }
                return;
            }
            var list = JsonHelper.AsList(raw);
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    PushMultiValue(list[i], result, seen);
                }
            }
        }

        private static int ToPositiveInt(object raw, int fallback)
        {
            if (raw == null)
            {
                return fallback;
            }
            double val;
            if (!JsonHelper.TryGetDoubleValue(raw, out val) || val < 1.0)
            {
                return fallback;
            }
            return (int)Math.Floor(val);
        }

        private static Dictionary<string, object> UnwrapEnvelopeIfNeeded(Dictionary<string, object> root, List<ImportAuditEntry> audit)
        {
            string[] knownKeys = new string[]
            {
                "schemaVersion", "providers", "channels", "routing", "routes", "services",
                "translationServices", "userTranslationServices", "customAiAssistants",
                "aiAssistants", "generalRule", "terms", "glossary", "targetLanguage", "enableInputTranslation"
            };

            for (int i = 0; i < knownKeys.Length; i++)
            {
                if (root.ContainsKey(knownKeys[i]))
                {
                    return root;
                }
            }

            string[] wrappers = new string[] { "userCustomConfig", "localConfig", "config" };
            for (int i = 0; i < wrappers.Length; i++)
            {
                object candObj;
                if (root.TryGetValue(wrappers[i], out candObj))
                {
                    var cand = JsonHelper.AsDict(candObj);
                    if (cand != null)
                    {
                        for (int k = 0; k < knownKeys.Length; k++)
                        {
                            if (cand.ContainsKey(knownKeys[k]))
                            {
                                audit.Add(new ImportAuditEntry
                                {
                                    Level = "info",
                                    Code = "unwrapped-storage-envelope",
                                    Message = string.Format("Unwrapped nested configuration object from \"{0}\".", wrappers[i])
                                });
                                return cand;
                            }
                        }
                    }
                }
            }
            return root;
        }

        public static string NormalizeLang(string raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }
            string s = raw.Trim();
            string lower = s.ToLowerInvariant();
            if (lower == "zh" || lower == "zh-cn" || lower == "zh-hans") return "zh-CN";
            if (lower == "zh-tw" || lower == "zh-hk" || lower == "zh-hant") return "zh-TW";
            if (lower == "auto") return "auto";
            return s;
        }

        private static string NormalizeInterfaceLang(string raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }
            string lower = raw.Trim().ToLowerInvariant();
            if (lower == "en" || lower.StartsWith("en-", StringComparison.Ordinal)) return "en";
            if (lower == "zh" || lower.StartsWith("zh-", StringComparison.Ordinal) || lower.StartsWith("zh_", StringComparison.Ordinal)) return "zh-CN";
            return fallback;
        }

        private static string DetectAssistantCodec(Dictionary<string, object> raw)
        {
            string explicitCodec = JsonHelper.GetNonEmptyString(raw, "codec");
            if (explicitCodec != null && ValidCodecs.Contains(explicitCodec))
            {
                return explicitCodec.ToLowerInvariant();
            }

            string combinedPrompts = string.Join("\n", new string[]
            {
                JsonHelper.GetString(raw, "prompt", ""),
                JsonHelper.GetString(raw, "multiplePrompt", ""),
                JsonHelper.GetString(raw, "inputPrompt", ""),
                JsonHelper.GetString(raw, "selectionPrompt", ""),
                JsonHelper.GetString(raw, "subtitlePrompt", ""),
                JsonHelper.GetString(raw, "systemPrompt", ""),
                JsonHelper.GetString(raw, "multipleSystemPrompt", "")
            });

            object envObj;
            var envDict = raw.TryGetValue("env", out envObj) ? JsonHelper.AsDict(envObj) : null;
            bool hasYaml = Regex.IsMatch(combinedPrompts, @"\{\{\s*yaml\s*\}\}|</?yaml>", RegexOptions.IgnoreCase) ||
                           (envDict != null && (envDict.ContainsKey("imt_yaml_item") || envDict.ContainsKey("imt_subtitle_yaml_item")));
            if (hasYaml)
            {
                return "yaml";
            }

            string sep = JsonHelper.GetNonEmptyString(raw, "translationTextSeparator") ?? JsonHelper.GetString(raw, "separator", "");
            if (combinedPrompts.IndexOf("%%", StringComparison.Ordinal) >= 0 ||
                sep.IndexOf("%%", StringComparison.Ordinal) >= 0 ||
                JsonHelper.GetNonEmptyString(raw, "multiplePrompt") != null)
            {
                return "delimiter";
            }

            return "json-batch";
        }

        private static AssistantConfigData NormalizeAssistant(
            string fallbackId,
            Dictionary<string, object> raw,
            List<ImportAuditEntry> audit,
            ref int normalizedFields)
        {
            string id = JsonHelper.GetNonEmptyString(raw, "id") ?? fallbackId;
            string name = JsonHelper.GetNonEmptyString(raw, "name") ?? id;
            string codec = DetectAssistantCodec(raw);

            int defaultBatch = codec == "yaml" ? 17 : (codec == "delimiter" ? 6 : 8);
            int defaultChars = codec == "yaml" ? 4096 : 1800;

            object rawMaxBatch;
            if (!raw.TryGetValue("maxBatchCount", out rawMaxBatch) || rawMaxBatch == null)
            {
                raw.TryGetValue("maxTextGroupLengthPerRequest", out rawMaxBatch);
            }
            int maxBatchCount = ToPositiveInt(rawMaxBatch, defaultBatch);

            object rawSubBatch;
            if (!raw.TryGetValue("maxSubtitleBatchCount", out rawSubBatch) || rawSubBatch == null)
            {
                raw.TryGetValue("maxTextGroupLengthPerRequestForSubtitle", out rawSubBatch);
            }
            int maxSubtitleBatch = ToPositiveInt(rawSubBatch, maxBatchCount);

            object rawMaxChars;
            if (!raw.TryGetValue("maxCharsPerBatch", out rawMaxChars) || rawMaxChars == null)
            {
                raw.TryGetValue("maxTextLengthPerRequest", out rawMaxChars);
            }
            int maxCharsPerBatch = ToPositiveInt(rawMaxChars, defaultChars);

            bool enableRichHtml = true;
            if (raw.ContainsKey("enableRichHtml"))
            {
                enableRichHtml = JsonHelper.GetBool(raw, "enableRichHtml", true);
            }
            else if (raw.ContainsKey("enableRichTranslate"))
            {
                enableRichHtml = JsonHelper.GetBool(raw, "enableRichTranslate", true);
            }

            TemperaturePolicyData tempPolicy = TemperaturePolicyData.Omit();
            object tpObj;
            object tempObj;
            object typoObj;
            if (raw.TryGetValue("temperaturePolicy", out tpObj) && JsonHelper.AsDict(tpObj) != null)
            {
                tempPolicy = TemperatureGuard.NormalizeTemperaturePolicy(tpObj);
            }
            else if (raw.TryGetValue("temperature", out tempObj) && tempObj != null && Convert.ToString(tempObj, CultureInfo.InvariantCulture).Trim().Length > 0)
            {
                tempPolicy = TemperatureGuard.NormalizeTemperaturePolicy(tempObj);
            }
            else if (raw.TryGetValue("temperatre", out typoObj) && typoObj != null && Convert.ToString(typoObj, CultureInfo.InvariantCulture).Trim().Length > 0)
            {
                tempPolicy = TemperatureGuard.NormalizeTemperaturePolicy(typoObj);
                normalizedFields++;
                audit.Add(new ImportAuditEntry
                {
                    Level = "normalized",
                    Code = "assistant-temperatre-typo",
                    Message = string.Format("Normalized typo \"temperatre\" on assistant \"{0}\".", id)
                });
            }

            string separator = JsonHelper.GetString(raw, "translationTextSeparator", null);
            if (string.IsNullOrEmpty(separator))
            {
                separator = JsonHelper.GetString(raw, "separator", null);
            }
            if (string.IsNullOrEmpty(separator))
            {
                separator = "\n\n%%\n\n";
            }

            string systemPrompt = JsonHelper.GetString(raw, "systemPrompt", "");
            string multiplePrompt = JsonHelper.GetString(raw, "multiplePrompt", null);
            string rawPrompt = JsonHelper.GetString(raw, "prompt", "");
            string prompt = !string.IsNullOrEmpty(rawPrompt) ? rawPrompt : (multiplePrompt ?? "");

            var ast = new AssistantConfigData();
            ast.Id = id;
            ast.Name = name;
            ast.Codec = codec;
            ast.EnableRichHtml = enableRichHtml;
            ast.TemperaturePolicy = tempPolicy;
            ast.MaxBatchCount = maxBatchCount;
            ast.MaxSubtitleBatchCount = maxSubtitleBatch;
            ast.MaxCharsPerBatch = maxCharsPerBatch;
            ast.Separator = separator;
            ast.SystemPrompt = systemPrompt;
            ast.Prompt = prompt;
            ast.MultipleSystemPrompt = JsonHelper.GetString(raw, "multipleSystemPrompt", null);
            ast.MultiplePrompt = multiplePrompt;
            ast.InputPrompt = JsonHelper.GetString(raw, "inputPrompt", null);
            ast.SelectionPrompt = JsonHelper.GetString(raw, "selectionPrompt", null);
            ast.SubtitlePrompt = JsonHelper.GetString(raw, "subtitlePrompt", null);

            object rawEnvObj;
            var rawEnv = raw.TryGetValue("env", out rawEnvObj) ? JsonHelper.AsDict(rawEnvObj) : null;
            if (rawEnv != null)
            {
                foreach (var kv in rawEnv)
                {
                    if (kv.Value != null)
                    {
                        ast.Env[kv.Key] = Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
                    }
                }
            }
            return ast;
        }

        private sealed class ResolvedKind
        {
            public string Preset;
            public string Protocol;
            public string DefaultBaseUrl;
        }

        private static ResolvedKind ResolveProviderKind(string serviceId, Dictionary<string, object> rawSvc)
        {
            string rawPreset = JsonHelper.GetNonEmptyString(rawSvc, "preset");
            string rawProtocol = JsonHelper.GetNonEmptyString(rawSvc, "protocol");
            if (rawPreset != null && BuiltinCatalog.IsValidPreset(rawPreset) &&
                rawProtocol != null && ValidProtocols.Contains(rawProtocol))
            {
                string normPreset = rawPreset.ToLowerInvariant();
                return new ResolvedKind
                {
                    Preset = normPreset,
                    Protocol = rawProtocol.ToLowerInvariant(),
                    DefaultBaseUrl = BuiltinCatalog.GetPreset(normPreset).DefaultEndpoint
                };
            }

            string ext = (JsonHelper.GetNonEmptyString(rawSvc, "extends") ?? "").ToLowerInvariant();
            string type = (JsonHelper.GetNonEmptyString(rawSvc, "type") ?? "").ToLowerInvariant();
            string idLower = (serviceId ?? "").ToLowerInvariant();
            string hint = ext.Length > 0 ? ext : (type.Length > 0 ? type : idLower);

            if (hint == "google-free" || hint == "google" || idLower == "google-free" || idLower == "google")
            {
                return new ResolvedKind
                {
                    Preset = "google-free",
                    Protocol = "google-web",
                    DefaultBaseUrl = BuiltinCatalog.GetPreset("google-free").DefaultEndpoint
                };
            }
            if (hint == "deeplx" || hint.StartsWith("deeplx-", StringComparison.Ordinal) || idLower == "deeplx" || idLower.StartsWith("deeplx-", StringComparison.Ordinal))
            {
                return new ResolvedKind
                {
                    Preset = "deeplx",
                    Protocol = "deeplx",
                    DefaultBaseUrl = BuiltinCatalog.GetPreset("deeplx").DefaultEndpoint
                };
            }
            if (hint == "claude" || hint == "anthropic" || hint.StartsWith("claude-", StringComparison.Ordinal) || hint.StartsWith("anthropic-", StringComparison.Ordinal) ||
                idLower.StartsWith("claude-", StringComparison.Ordinal) || idLower.StartsWith("anthropic-", StringComparison.Ordinal))
            {
                return new ResolvedKind
                {
                    Preset = "anthropic",
                    Protocol = "anthropic-messages",
                    DefaultBaseUrl = BuiltinCatalog.GetPreset("anthropic").DefaultEndpoint
                };
            }
            if (hint == "zhipu" || hint == "chatglm" || hint == "glm" || hint.StartsWith("zhipu-", StringComparison.Ordinal) || idLower.StartsWith("zhipu-", StringComparison.Ordinal))
            {
                return new ResolvedKind
                {
                    Preset = "zhipu",
                    Protocol = "openai-chat",
                    DefaultBaseUrl = BuiltinCatalog.GetPreset("zhipu").DefaultEndpoint
                };
            }
            if (hint == "deepseek" || hint.StartsWith("deepseek-", StringComparison.Ordinal) || idLower.StartsWith("deepseek-", StringComparison.Ordinal))
            {
                return new ResolvedKind
                {
                    Preset = "deepseek",
                    Protocol = "openai-chat",
                    DefaultBaseUrl = BuiltinCatalog.GetPreset("deepseek").DefaultEndpoint
                };
            }
            if (hint == "openai" || hint.StartsWith("openai-", StringComparison.Ordinal) || idLower.StartsWith("openai-", StringComparison.Ordinal))
            {
                return new ResolvedKind
                {
                    Preset = "openai",
                    Protocol = "openai-chat",
                    DefaultBaseUrl = BuiltinCatalog.GetPreset("openai").DefaultEndpoint
                };
            }
            if (OapiCompatHints.Contains(hint))
            {
                string knownEp;
                if (!KnownOapiCompatEndpoints.TryGetValue(hint, out knownEp))
                {
                    knownEp = BuiltinCatalog.GetPreset("custom").DefaultEndpoint;
                }
                return new ResolvedKind
                {
                    Preset = "custom",
                    Protocol = "openai-chat",
                    DefaultBaseUrl = knownEp
                };
            }

            string explicitUrl = JsonHelper.GetNonEmptyString(rawSvc, "apiUrl") ?? JsonHelper.GetNonEmptyString(rawSvc, "baseUrl");
            bool hasSignals = explicitUrl != null ||
                              JsonHelper.GetNonEmptyString(rawSvc, "APIKEY") != null ||
                              JsonHelper.GetNonEmptyString(rawSvc, "apiKey") != null ||
                              (rawSvc.ContainsKey("apiKeys") && SplitMultiValues(rawSvc["apiKeys"]).Count > 0) ||
                              JsonHelper.GetNonEmptyString(rawSvc, "model") != null ||
                              rawSvc.ContainsKey("customModels");

            if (UnsupportedProprietaryMtIds.Contains(hint) && explicitUrl == null)
            {
                return null;
            }
            if (hasSignals)
            {
                if (explicitUrl != null && Regex.IsMatch(explicitUrl, @"anthropic\.com|/v1/messages\b", RegexOptions.IgnoreCase))
                {
                    return new ResolvedKind
                    {
                        Preset = "anthropic",
                        Protocol = "anthropic-messages",
                        DefaultBaseUrl = BuiltinCatalog.GetPreset("anthropic").DefaultEndpoint
                    };
                }
                return new ResolvedKind
                {
                    Preset = "custom",
                    Protocol = "openai-chat",
                    DefaultBaseUrl = BuiltinCatalog.GetPreset("custom").DefaultEndpoint
                };
            }
            return null;
        }

        private static bool ShouldSkipUnconfiguredLegacyService(Dictionary<string, object> rawSvc, ResolvedKind kind)
        {
            bool hasAnyKeyOrEndpoint =
                JsonHelper.GetNonEmptyString(rawSvc, "APIKEY") != null ||
                JsonHelper.GetNonEmptyString(rawSvc, "apiKey") != null ||
                (rawSvc.ContainsKey("apiKeys") && SplitMultiValues(rawSvc["apiKeys"]).Count > 0) ||
                JsonHelper.GetNonEmptyString(rawSvc, "apiUrl") != null ||
                JsonHelper.GetNonEmptyString(rawSvc, "baseUrl") != null ||
                JsonHelper.GetNonEmptyString(rawSvc, "url") != null ||
                (rawSvc.ContainsKey("endpoints") && SplitMultiValues(rawSvc["endpoints"]).Count > 0);

            if (rawSvc.ContainsKey("visible") && !JsonHelper.GetBool(rawSvc, "visible", true) && !hasAnyKeyOrEndpoint)
            {
                return true;
            }

            bool requiresKey = BuiltinCatalog.GetPreset(kind.Preset).RequiresApiKey;
            if (requiresKey && !hasAnyKeyOrEndpoint)
            {
                bool hasCustomModelOrAst =
                    JsonHelper.GetNonEmptyString(rawSvc, "model") != null ||
                    (rawSvc.ContainsKey("customModels") && SplitMultiValues(rawSvc["customModels"]).Count > 0) ||
                    (rawSvc.ContainsKey("models") && SplitMultiValues(rawSvc["models"]).Count > 0) ||
                    JsonHelper.GetNonEmptyString(rawSvc, "assistantId") != null;
                if (!hasCustomModelOrAst)
                {
                    return true;
                }
            }
            return false;
        }

        private static TemperaturePolicyData ResolveProviderTemperature(
            string serviceId,
            string model,
            string preset,
            Dictionary<string, object> rawSvc,
            List<ImportAuditEntry> audit,
            ref int normalizedFields)
        {
            object tpObj;
            if (rawSvc.TryGetValue("temperaturePolicy", out tpObj) && JsonHelper.AsDict(tpObj) != null)
            {
                return TemperatureGuard.NormalizeTemperaturePolicy(tpObj);
            }

            object bcObj;
            var bc = rawSvc.TryGetValue("bodyConfigs", out bcObj) ? JsonHelper.AsDict(bcObj) : null;
            double bcTemp;
            if (preset == "zhipu" && bc != null && bc.ContainsKey("temperature") &&
                JsonHelper.TryGetDoubleValue(bc["temperature"], out bcTemp) && Math.Abs(bcTemp - 0.01) < 0.0001)
            {
                normalizedFields++;
                audit.Add(new ImportAuditEntry
                {
                    Level = "normalized",
                    Code = "provider-zhipu-legacy-temp-stripped",
                    Message = string.Format("Stripped legacy Zhipu hardcoded bodyConfigs.temperature (0.01) on provider \"{0}\".", serviceId)
                });
            }

            object rawTemp = null;
            bool hasTemp = rawSvc.TryGetValue("temperature", out rawTemp) && rawTemp != null;
            if (!hasTemp)
            {
                object typoTemp;
                if (rawSvc.TryGetValue("temperatre", out typoTemp) && typoTemp != null && Convert.ToString(typoTemp, CultureInfo.InvariantCulture).Trim().Length > 0)
                {
                    normalizedFields++;
                    audit.Add(new ImportAuditEntry
                    {
                        Level = "normalized",
                        Code = "provider-temperatre-typo",
                        Message = string.Format("Normalized typo \"temperatre\" -> temperaturePolicy on provider \"{0}\".", serviceId)
                    });
                    return TemperatureGuard.NormalizeTemperaturePolicy(typoTemp);
                }
            }

            if (rawTemp == null || Convert.ToString(rawTemp, CultureInfo.InvariantCulture).Trim().Length == 0)
            {
                return TemperaturePolicyData.Omit();
            }

            double numTemp;
            bool isZeroNum = JsonHelper.TryGetDoubleValue(rawTemp, out numTemp) && Math.Abs(numTemp) < 0.000001;
            if ((rawTemp is string && ((string)rawTemp).Trim() == "0") || (isZeroNum && TemperatureGuard.IsStrictTemperatureModel(model)))
            {
                normalizedFields++;
                audit.Add(new ImportAuditEntry
                {
                    Level = "normalized",
                    Code = "provider-legacy-zero-temperature-omitted",
                    Message = string.Format("Normalized legacy default temperature 0 -> omit on provider \"{0}\" ({1}).", serviceId, model)
                });
                return TemperaturePolicyData.Omit();
            }

            return TemperatureGuard.NormalizeTemperaturePolicy(rawTemp);
        }

        private static ThinkingPolicyData ResolveThinkingPolicy(Dictionary<string, object> rawSvc)
        {
            object tpObj;
            var tp = rawSvc.TryGetValue("thinkingPolicy", out tpObj) ? JsonHelper.AsDict(tpObj) : null;
            if (tp != null)
            {
                string mode = JsonHelper.GetString(tp, "mode", "provider-default");
                if (string.Equals(mode, "disabled", StringComparison.OrdinalIgnoreCase))
                {
                    return new ThinkingPolicyData { Mode = "disabled" };
                }
                if (string.Equals(mode, "enabled", StringComparison.OrdinalIgnoreCase))
                {
                    object btRaw;
                    int bt = tp.TryGetValue("budgetTokens", out btRaw) ? ToPositiveInt(btRaw, 0) : 0;
                    return new ThinkingPolicyData { Mode = "enabled", BudgetTokens = bt > 0 ? (int?)bt : null };
                }
                return new ThinkingPolicyData { Mode = "provider-default" };
            }

            object bcObj;
            var bc = rawSvc.TryGetValue("bodyConfigs", out bcObj) ? JsonHelper.AsDict(bcObj) : null;
            if (bc != null)
            {
                if (bc.ContainsKey("enable_thinking") && !JsonHelper.GetBool(bc, "enable_thinking", true))
                {
                    return new ThinkingPolicyData { Mode = "disabled" };
                }
                object tObj;
                var tDict = bc.TryGetValue("thinking", out tObj) ? JsonHelper.AsDict(tObj) : null;
                if (tDict != null)
                {
                    string tType = JsonHelper.GetString(tDict, "type", "");
                    if (string.Equals(tType, "disabled", StringComparison.OrdinalIgnoreCase))
                    {
                        return new ThinkingPolicyData { Mode = "disabled" };
                    }
                    if (string.Equals(tType, "enabled", StringComparison.OrdinalIgnoreCase))
                    {
                        object bRaw;
                        int budget = tDict.TryGetValue("budget_tokens", out bRaw) ? ToPositiveInt(bRaw, 0) : 0;
                        return new ThinkingPolicyData { Mode = "enabled", BudgetTokens = budget > 0 ? (int?)budget : null };
                    }
                }
            }
            return new ThinkingPolicyData { Mode = "provider-default" };
        }

        private static ProviderConfigData NormalizeProvider(
            string serviceId,
            Dictionary<string, object> rawSvc,
            ResolvedKind kind,
            Dictionary<string, AssistantConfigData> knownAssistants,
            List<ImportAuditEntry> audit,
            ref int normalizedFields)
        {
            var presetMeta = BuiltinCatalog.GetPreset(kind.Preset);
            string name = JsonHelper.GetNonEmptyString(rawSvc, "name") ?? presetMeta.Label;
            bool enabled = true;
            if (rawSvc.ContainsKey("enabled"))
            {
                enabled = JsonHelper.GetBool(rawSvc, "enabled", true);
            }
            else if (rawSvc.ContainsKey("visible"))
            {
                enabled = JsonHelper.GetBool(rawSvc, "visible", true);
            }

            List<string> rawApiKeys;
            if (rawSvc.ContainsKey("apiKeys") && JsonHelper.AsList(rawSvc["apiKeys"]) != null)
            {
                rawApiKeys = SplitMultiValues(rawSvc["apiKeys"]);
            }
            else if (rawSvc.ContainsKey("APIKEY"))
            {
                rawApiKeys = SplitMultiValues(rawSvc["APIKEY"]);
            }
            else if (rawSvc.ContainsKey("apiKey"))
            {
                rawApiKeys = SplitMultiValues(rawSvc["apiKey"]);
            }
            else if (rawSvc.ContainsKey("token"))
            {
                rawApiKeys = SplitMultiValues(rawSvc["token"]);
            }
            else
            {
                rawApiKeys = new List<string>();
            }

            var cleanKeys = new List<string>();
            for (int i = 0; i < rawApiKeys.Count; i++)
            {
                string unpacked = DpapiSecretProtector.Unprotect(rawApiKeys[i]);
                if (!string.IsNullOrWhiteSpace(unpacked) &&
                    !string.Equals(unpacked, DpapiSecretProtector.RedactedPlaceholder, StringComparison.OrdinalIgnoreCase))
                {
                    cleanKeys.Add(unpacked.Trim());
                }
            }

            string baseUrl;
            var endpoints = new List<string>();
            if (kind.Protocol == "deeplx")
            {
                List<string> parsedEps;
                if (rawSvc.ContainsKey("endpoints") && JsonHelper.AsList(rawSvc["endpoints"]) != null)
                {
                    parsedEps = SplitMultiValues(rawSvc["endpoints"]);
                }
                else
                {
                    object uRaw = null;
                    if (!rawSvc.TryGetValue("url", out uRaw) || uRaw == null)
                    {
                        if (!rawSvc.TryGetValue("apiUrl", out uRaw) || uRaw == null)
                        {
                            rawSvc.TryGetValue("baseUrl", out uRaw);
                        }
                    }
                    parsedEps = SplitMultiValues(uRaw);
                }
                if (parsedEps.Count == 0)
                {
                    parsedEps.Add(kind.DefaultBaseUrl);
                }
                for (int i = 0; i < parsedEps.Count; i++)
                {
                    endpoints.Add(DpapiSecretProtector.Unprotect(parsedEps[i]));
                }
                baseUrl = endpoints[0];
            }
            else
            {
                string rawBase = JsonHelper.GetNonEmptyString(rawSvc, "apiUrl") ??
                                 JsonHelper.GetNonEmptyString(rawSvc, "baseUrl") ??
                                 kind.DefaultBaseUrl;
                baseUrl = DpapiSecretProtector.Unprotect(rawBase);
            }

            string explicitModel = JsonHelper.GetNonEmptyString(rawSvc, "model") ?? "";
            var mergedModels = new List<string>();
            var modelSeen = new HashSet<string>(StringComparer.Ordinal);
            PushMultiValue(explicitModel, mergedModels, modelSeen);
            if (rawSvc.ContainsKey("customModels")) PushMultiValue(rawSvc["customModels"], mergedModels, modelSeen);
            if (rawSvc.ContainsKey("models")) PushMultiValue(rawSvc["models"], mergedModels, modelSeen);

            string model = explicitModel.Length > 0 ? explicitModel : (mergedModels.Count > 0 ? mergedModels[0] : presetMeta.DefaultModel);
            if (mergedModels.Count == 0)
            {
                mergedModels.Add(model);
            }
            else if (!modelSeen.Contains(model))
            {
                mergedModels.Insert(0, model);
            }

            string rawAssistantId = JsonHelper.GetNonEmptyString(rawSvc, "assistantId");
            string assistantId = (rawAssistantId != null && (rawAssistantId != "default" || knownAssistants.ContainsKey("default")))
                ? rawAssistantId
                : null;

            bool enableContext = JsonHelper.GetBool(rawSvc, "enableAIContext", JsonHelper.GetBool(rawSvc, "enableContext", false));
            bool enableRichHtml = rawSvc.ContainsKey("enableRichHtml")
                ? JsonHelper.GetBool(rawSvc, "enableRichHtml", true)
                : JsonHelper.GetBool(rawSvc, "enableRichTranslate", true);

            string stream;
            object rawStream;
            if (rawSvc.TryGetValue("stream", out rawStream) && rawStream != null)
            {
                if ((rawStream is bool && (bool)rawStream) || string.Equals(Convert.ToString(rawStream, CultureInfo.InvariantCulture), "on", StringComparison.OrdinalIgnoreCase))
                {
                    stream = "on";
                }
                else if ((rawStream is bool && !(bool)rawStream) || string.Equals(Convert.ToString(rawStream, CultureInfo.InvariantCulture), "off", StringComparison.OrdinalIgnoreCase))
                {
                    stream = "off";
                }
                else
                {
                    stream = (kind.Protocol == "deeplx" || kind.Protocol == "google-web") ? "off" : "auto";
                }
            }
            else
            {
                stream = (kind.Protocol == "deeplx" || kind.Protocol == "google-web") ? "off" : "auto";
            }

            int defaultRps = (kind.Protocol == "google-web" || kind.Protocol == "deeplx") ? 15 : 10;
            object rawRps = null;
            if (!rawSvc.TryGetValue("rateLimitRps", out rawRps) || rawRps == null)
            {
                if (!rawSvc.TryGetValue("limit", out rawRps) || rawRps == null)
                {
                    rawSvc.TryGetValue("maxRequestsPerSecond", out rawRps);
                }
            }
            int rateLimitRps = ToPositiveInt(rawRps, defaultRps);

            object rawConc = null;
            if (!rawSvc.TryGetValue("maxConcurrency", out rawConc) || rawConc == null)
            {
                rawSvc.TryGetValue("concurrency", out rawConc);
            }
            int maxConcurrency = ToPositiveInt(rawConc, 4);

            var p = new ProviderConfigData();
            p.Id = serviceId;
            p.Name = name;
            p.Preset = kind.Preset;
            p.Protocol = kind.Protocol;
            p.Enabled = enabled;
            p.BaseUrl = baseUrl;
            p.Endpoints = endpoints;
            p.ApiKeys = cleanKeys;
            p.Model = model;
            p.Models = mergedModels;
            p.AssistantId = assistantId;
            p.EnableContext = enableContext;
            p.EnableRichHtml = enableRichHtml;
            p.Stream = stream;
            p.RateLimitRps = rateLimitRps;
            p.MaxConcurrency = maxConcurrency;
            p.TemperaturePolicy = ResolveProviderTemperature(serviceId, model, kind.Preset, rawSvc, audit, ref normalizedFields);
            p.ThinkingPolicy = ResolveThinkingPolicy(rawSvc);

            object rawBatch = null;
            if (rawSvc.TryGetValue("maxBatchCount", out rawBatch) || rawSvc.TryGetValue("maxTextGroupLengthPerRequest", out rawBatch))
            {
                int mb = ToPositiveInt(rawBatch, 0);
                if (mb > 0) p.MaxBatchCount = mb;
            }
            object rawChars = null;
            if (rawSvc.TryGetValue("maxCharsPerBatch", out rawChars) || rawSvc.TryGetValue("maxTextLengthPerRequest", out rawChars))
            {
                int mc = ToPositiveInt(rawChars, 0);
                if (mc > 0) p.MaxCharsPerBatch = mc;
            }

            object rawHeaders = null;
            if (!rawSvc.TryGetValue("extraHeaders", out rawHeaders) || rawHeaders == null)
            {
                if (!rawSvc.TryGetValue("customHeaders", out rawHeaders) || rawHeaders == null)
                {
                    rawSvc.TryGetValue("headers", out rawHeaders);
                }
            }
            var headersDict = JsonHelper.AsDict(rawHeaders);
            if (headersDict != null)
            {
                foreach (var kv in headersDict)
                {
                    if (kv.Key.IndexOf(".remove", StringComparison.OrdinalIgnoreCase) >= 0 || kv.Value == null)
                    {
                        continue;
                    }
                    p.ExtraHeaders[kv.Key] = DpapiSecretProtector.Unprotect(Convert.ToString(kv.Value, CultureInfo.InvariantCulture));
                }
            }
            return p;
        }

        private static List<GlossaryEntryData> ParseGlossaryEntries(object rawTerms, List<ImportAuditEntry> audit)
        {
            var deduped = new Dictionary<string, GlossaryEntryData>(StringComparer.Ordinal);
            var order = new List<string>();

            Action<object, string> pushOne = delegate(object item, string groupDomain)
            {
                var dict = JsonHelper.AsDict(item);
                if (dict == null) return;
                string k = JsonHelper.GetNonEmptyString(dict, "k") ??
                           JsonHelper.GetNonEmptyString(dict, "key") ??
                           JsonHelper.GetNonEmptyString(dict, "source");
                if (k == null) return;

                string v = "";
                object vObj;
                if (dict.TryGetValue("v", out vObj) && vObj != null) v = Convert.ToString(vObj, CultureInfo.InvariantCulture);
                else if (dict.TryGetValue("value", out vObj) && vObj != null) v = Convert.ToString(vObj, CultureInfo.InvariantCulture);
                else if (dict.TryGetValue("target", out vObj) && vObj != null) v = Convert.ToString(vObj, CultureInfo.InvariantCulture);

                string domain = JsonHelper.GetNonEmptyString(dict, "domain") ?? groupDomain;
                bool cs = dict.ContainsKey("caseSensitive") && JsonHelper.GetBool(dict, "caseSensitive", false);
                bool enabled = !dict.ContainsKey("enabled") || JsonHelper.GetBool(dict, "enabled", true);

                var entry = new GlossaryEntryData
                {
                    K = k,
                    V = v ?? "",
                    Domain = domain,
                    CaseSensitive = cs,
                    Enabled = enabled,
                    Group = JsonHelper.GetNonEmptyString(dict, "group"),
                    Note = JsonHelper.GetNonEmptyString(dict, "note")
                };

                string dedupKey = k + "::" + (domain ?? "") + "::" + (cs ? "1" : "0");
                if (!deduped.ContainsKey(dedupKey))
                {
                    order.Add(dedupKey);
                }
                deduped[dedupKey] = entry;
            };

            Action<object, string> ingestCollection = null;
            ingestCollection = delegate(object collection, string groupDomain)
            {
                var list = JsonHelper.AsList(collection);
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var tuple = JsonHelper.AsList(list[i]);
                        if (tuple != null && tuple.Count >= 1)
                        {
                            var pairDict = new Dictionary<string, object>(StringComparer.Ordinal);
                            pairDict["k"] = tuple[0];
                            pairDict["v"] = tuple.Count >= 2 ? tuple[1] : "";
                            pushOne(pairDict, groupDomain);
                        }
                        else
                        {
                            pushOne(list[i], groupDomain);
                        }
                    }
                    return;
                }

                var dict = JsonHelper.AsDict(collection);
                if (dict != null)
                {
                    foreach (var kv in dict)
                    {
                        var sVal = kv.Value as string;
                        if (sVal != null)
                        {
                            var pairDict = new Dictionary<string, object>(StringComparer.Ordinal);
                            pairDict["k"] = kv.Key;
                            pairDict["v"] = sVal;
                            pushOne(pairDict, groupDomain);
                        }
                        else
                        {
                            var sub = JsonHelper.AsDict(kv.Value);
                            if (sub != null)
                            {
                                var merged = new Dictionary<string, object>(sub, StringComparer.Ordinal);
                                if (!merged.ContainsKey("k")) merged["k"] = kv.Key;
                                pushOne(merged, groupDomain);
                            }
                        }
                    }
                }
            };

            if (JsonHelper.AsList(rawTerms) != null)
            {
                ingestCollection(rawTerms, null);
            }
            else
            {
                var termsDict = JsonHelper.AsDict(rawTerms);
                if (termsDict != null)
                {
                    object dataObj;
                    if (termsDict.TryGetValue("data", out dataObj) && JsonHelper.AsList(dataObj) != null)
                    {
                        var groups = JsonHelper.AsList(dataObj);
                        for (int i = 0; i < groups.Count; i++)
                        {
                            var grp = JsonHelper.AsDict(groups[i]);
                            if (grp == null) continue;
                            if ((grp.ContainsKey("active") && !JsonHelper.GetBool(grp, "active", true)) ||
                                (grp.ContainsKey("enabled") && !JsonHelper.GetBool(grp, "enabled", true)))
                            {
                                continue;
                            }
                            string gDomain = JsonHelper.GetNonEmptyString(grp, "domain") ?? JsonHelper.GetNonEmptyString(grp, "urlPattern");
                            object subCol = null;
                            if (!grp.TryGetValue("glossaries", out subCol) || subCol == null)
                            {
                                if (!grp.TryGetValue("terms", out subCol) || subCol == null)
                                {
                                    grp.TryGetValue("items", out subCol);
                                }
                            }
                            ingestCollection(subCol, gDomain);
                        }
                    }
                    else if (termsDict.ContainsKey("glossaries") && JsonHelper.AsList(termsDict["glossaries"]) != null)
                    {
                        ingestCollection(termsDict["glossaries"], JsonHelper.GetNonEmptyString(termsDict, "domain"));
                    }
                    else
                    {
                        ingestCollection(termsDict, null);
                    }
                }
            }

            var outList = new List<GlossaryEntryData>(order.Count);
            for (int i = 0; i < order.Count; i++)
            {
                outList.Add(deduped[order[i]]);
            }
            return outList;
        }

        private static string SelectFallbackWebpageProvider(Dictionary<string, ProviderConfigData> providers, List<string> order)
        {
            for (int i = 0; i < order.Count; i++)
            {
                ProviderConfigData p;
                if (providers.TryGetValue(order[i], out p) && p.Enabled && p.Id != "google-free")
                {
                    return p.Id;
                }
            }
            for (int i = 0; i < order.Count; i++)
            {
                ProviderConfigData p;
                if (providers.TryGetValue(order[i], out p) && p.Enabled)
                {
                    return p.Id;
                }
            }
            if (providers.ContainsKey("google-free")) return "google-free";
            foreach (var kv in providers) return kv.Key;
            return "google-free";
        }

        private static void CollectProviderEntriesFromObjectOrList(
            object rawContainer,
            Dictionary<string, Dictionary<string, object>> targetMap,
            List<string> targetOrder)
        {
            if (rawContainer == null) return;
            var dict = JsonHelper.AsDict(rawContainer);
            if (dict != null)
            {
                foreach (var kv in dict)
                {
                    var pDict = JsonHelper.AsDict(kv.Value);
                    if (pDict == null) continue;
                    string id = JsonHelper.GetNonEmptyString(pDict, "id") ?? kv.Key;
                    if (!targetMap.ContainsKey(id))
                    {
                        targetOrder.Add(id);
                    }
                    targetMap[id] = pDict;
                }
                return;
            }
            var list = JsonHelper.AsList(rawContainer);
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var pDict = JsonHelper.AsDict(list[i]);
                    if (pDict == null) continue;
                    string id = JsonHelper.GetNonEmptyString(pDict, "id") ?? ("channel-" + (i + 1).ToString(CultureInfo.InvariantCulture));
                    if (!targetMap.ContainsKey(id))
                    {
                        targetOrder.Add(id);
                    }
                    targetMap[id] = pDict;
                }
            }
        }

        public static ConfigImportResultData ImportJson(string jsonText, DesktopSettingsData baseSettings = null)
        {
            if (string.IsNullOrWhiteSpace(jsonText))
            {
                throw new ArgumentException("Configuration JSON input is empty.");
            }
            var rootObj = JsonHelper.DeserializeObject(jsonText);
            if (rootObj == null)
            {
                throw new FormatException("Invalid configuration JSON: root value must be a JSON object.");
            }

            var result = new ConfigImportResultData();
            var raw = UnwrapEnvelopeIfNeeded(rootObj, result.Audit);
            var settings = baseSettings != null ? baseSettings.Clone() : BuiltinCatalog.CreateDefaultSettings();

            int schemaVer = JsonHelper.GetInt(raw, "schemaVersion", 0);
            bool looksLikeV2 = schemaVer == 2 || raw.ContainsKey("providers") || raw.ContainsKey("channels") || raw.ContainsKey("routing") || raw.ContainsKey("routes");

            if (looksLikeV2)
            {
                ImportV2(raw, settings, result);
            }
            else
            {
                ImportLegacyV1(raw, settings, result);
            }

            PopulateSummaryFields(settings, result);
            result.Settings = settings;
            return result;
        }

        private static void ImportV2(Dictionary<string, object> raw, DesktopSettingsData settings, ConfigImportResultData result)
        {
            int normalized = 0;
            string uiMode = JsonHelper.GetNonEmptyString(raw, "uiColorMode");
            if (uiMode == "paper" || uiMode == "night" || uiMode == "system" || uiMode == "light" || uiMode == "dark")
            {
                settings.UiColorMode = uiMode == "light" ? "paper" : (uiMode == "dark" ? "night" : uiMode);
            }
            settings.InterfaceLang = NormalizeInterfaceLang(JsonHelper.GetString(raw, "interfaceLang", null), settings.InterfaceLang);
            settings.SourceLang = NormalizeLang(JsonHelper.GetString(raw, "sourceLang", null), settings.SourceLang);
            settings.TargetLang = NormalizeLang(JsonHelper.GetString(raw, "targetLang", null), settings.TargetLang);

            var nextAssistants = BuiltinCatalog.CreateBuiltinAssistants();
            if (settings.Assistants != null)
            {
                foreach (var kv in settings.Assistants)
                {
                    nextAssistants[kv.Key] = kv.Value.Clone();
                }
            }
            int astImported = 0;
            object rawAstObj;
            if (raw.TryGetValue("assistants", out rawAstObj))
            {
                var astDict = JsonHelper.AsDict(rawAstObj);
                if (astDict != null)
                {
                    foreach (var kv in astDict)
                    {
                        var itemDict = JsonHelper.AsDict(kv.Value);
                        if (itemDict == null) continue;
                        var ast = NormalizeAssistant(kv.Key, itemDict, result.Audit, ref normalized);
                        nextAssistants[ast.Id] = ast;
                        astImported++;
                    }
                }
                else
                {
                    var astList = JsonHelper.AsList(rawAstObj);
                    if (astList != null)
                    {
                        for (int i = 0; i < astList.Count; i++)
                        {
                            var itemDict = JsonHelper.AsDict(astList[i]);
                            if (itemDict == null) continue;
                            var ast = NormalizeAssistant("custom-" + (i + 1).ToString(CultureInfo.InvariantCulture), itemDict, result.Audit, ref normalized);
                            nextAssistants[ast.Id] = ast;
                            astImported++;
                        }
                    }
                }
            }
            settings.Assistants = nextAssistants;
            result.AssistantsImported = astImported;

            var rawProvMap = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            var discoveredOrder = new List<string>();
            if (raw.ContainsKey("providers")) CollectProviderEntriesFromObjectOrList(raw["providers"], rawProvMap, discoveredOrder);
            if (raw.ContainsKey("channels")) CollectProviderEntriesFromObjectOrList(raw["channels"], rawProvMap, discoveredOrder);

            var prevProviderOrder = settings.ProviderOrder != null
                ? new List<string>(settings.ProviderOrder)
                : new List<string>();

            var nextProviders = new Dictionary<string, ProviderConfigData>(StringComparer.Ordinal);
            if (settings.Providers != null)
            {
                foreach (var kv in settings.Providers)
                {
                    if (kv.Value != null)
                    {
                        nextProviders[kv.Key] = kv.Value.Clone();
                    }
                }
            }

            int provImported = 0;
            bool hasRedacted = false;

            for (int i = 0; i < discoveredOrder.Count; i++)
            {
                string id = discoveredOrder[i];
                var rawProv = rawProvMap[id];
                var kind = ResolveProviderKind(id, rawProv);
                if (kind == null) continue;
                var provider = NormalizeProvider(id, rawProv, kind, settings.Assistants, result.Audit, ref normalized);
                if ((provider.BaseUrl != null && provider.BaseUrl.IndexOf(DpapiSecretProtector.RedactedPlaceholder, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    HasRedactedEndpoint(provider.Endpoints) ||
                    HasRedactedKeyInRaw(rawProv))
                {
                    hasRedacted = true;
                }
                nextProviders[id] = provider;
                provImported++;
            }

            if (!nextProviders.ContainsKey("google-free"))
            {
                nextProviders["google-free"] = BuiltinCatalog.CreateDefaultGoogleFreeProvider();
            }
            settings.Providers = nextProviders;
            result.ProvidersImported = provImported;
            result.HasRedactedSecrets = hasRedacted;

            var finalOrder = new List<string>();
            if (raw.ContainsKey("providerOrder"))
            {
                var explicitOrder = SplitMultiValues(raw["providerOrder"]);
                for (int i = 0; i < explicitOrder.Count; i++)
                {
                    if (settings.Providers.ContainsKey(explicitOrder[i]) && !finalOrder.Contains(explicitOrder[i]))
                    {
                        finalOrder.Add(explicitOrder[i]);
                    }
                }
            }
            for (int i = 0; i < discoveredOrder.Count; i++)
            {
                if (settings.Providers.ContainsKey(discoveredOrder[i]) && !finalOrder.Contains(discoveredOrder[i]))
                {
                    finalOrder.Add(discoveredOrder[i]);
                }
            }
            for (int i = 0; i < prevProviderOrder.Count; i++)
            {
                if (settings.Providers.ContainsKey(prevProviderOrder[i]) && !finalOrder.Contains(prevProviderOrder[i]))
                {
                    finalOrder.Add(prevProviderOrder[i]);
                }
            }
            foreach (var kv in settings.Providers)
            {
                if (!finalOrder.Contains(kv.Key))
                {
                    finalOrder.Add(kv.Key);
                }
            }
            settings.ProviderOrder = finalOrder;

            if (hasRedacted)
            {
                result.Audit.Add(new ImportAuditEntry
                {
                    Level = "warning",
                    Code = "redacted-secrets-detected",
                    Message = "Imported a redacted Margin shareable config (<REDACTED> tokens present); re-enter private API keys if needed."
                });
            }

            if (raw.ContainsKey("glossary"))
            {
                settings.Glossary = ParseGlossaryEntries(raw["glossary"], result.Audit);
                result.GlossaryEntriesImported = settings.Glossary.Count;
            }
            else if (raw.ContainsKey("terms"))
            {
                settings.Glossary = ParseGlossaryEntries(raw["terms"], result.Audit);
                result.GlossaryEntriesImported = settings.Glossary.Count;
            }

            if (raw.ContainsKey("enabledGlossaryPacks") && JsonHelper.AsList(raw["enabledGlossaryPacks"]) != null)
            {
                settings.EnabledGlossaryPacks = SplitMultiValues(raw["enabledGlossaryPacks"]);
            }

            object rawInpObj;
            var inp = raw.TryGetValue("input", out rawInpObj) ? JsonHelper.AsDict(rawInpObj) : null;
            if (inp != null)
            {
                if (inp.ContainsKey("enabled")) settings.Input.Enabled = JsonHelper.GetBool(inp, "enabled", settings.Input.Enabled);
                if (inp.ContainsKey("tripleSpaceTrigger")) settings.Input.TripleSpaceTrigger = JsonHelper.GetBool(inp, "tripleSpaceTrigger", settings.Input.TripleSpaceTrigger);
                if (inp.ContainsKey("tripleSpaceWindowMs")) settings.Input.TripleSpaceWindowMs = ToPositiveInt(inp["tripleSpaceWindowMs"], settings.Input.TripleSpaceWindowMs);
                settings.Input.TargetLang = NormalizeLang(JsonHelper.GetString(inp, "targetLang", null), settings.Input.TargetLang);
                settings.Input.FallbackTargetLang = NormalizeLang(JsonHelper.GetString(inp, "fallbackTargetLang", null), settings.Input.FallbackTargetLang);
            }

            object rawSelObj;
            var sel = raw.TryGetValue("selection", out rawSelObj) ? JsonHelper.AsDict(rawSelObj) : null;
            if (sel != null)
            {
                if (sel.ContainsKey("enabled")) settings.Selection.Enabled = JsonHelper.GetBool(sel, "enabled", settings.Selection.Enabled);
                string tm = JsonHelper.GetNonEmptyString(sel, "triggerMode");
                if (tm == "off" || tm == "icon" || tm == "dot" || tm == "instant")
                {
                    settings.Selection.TriggerMode = tm;
                }
            }

            object routingObj = null;
            if (!raw.TryGetValue("routing", out routingObj) || routingObj == null)
            {
                if (!raw.TryGetValue("routes", out routingObj) || routingObj == null)
                {
                    raw.TryGetValue("services", out routingObj);
                }
            }
            var rDict = JsonHelper.AsDict(routingObj);
            if (rDict != null)
            {
                string webId = JsonHelper.GetNonEmptyString(rDict, "webpage") ?? JsonHelper.GetNonEmptyString(rDict, "default");
                settings.Routing.Webpage = (webId != null && webId != "inherit" && settings.Providers.ContainsKey(webId))
                    ? webId
                    : SelectFallbackWebpageProvider(settings.Providers, settings.ProviderOrder);

                settings.Routing.Input = ResolveV2SceneRoute(rDict, "input", settings.Providers);
                settings.Routing.Subtitle = ResolveV2SceneRoute(rDict, "subtitle", settings.Providers);
                settings.Routing.Hover = ResolveV2SceneRoute(rDict, "hover", settings.Providers);
                settings.Routing.Selection = ResolveV2SceneRoute(rDict, "selection", settings.Providers);
                settings.Routing.Pdf = ResolveV2SceneRoute(rDict, "pdf", settings.Providers);
                settings.Routing.Image = ResolveV2SceneRoute(rDict, "image", settings.Providers);
            }
            else
            {
                settings.Routing.Webpage = SelectFallbackWebpageProvider(settings.Providers, settings.ProviderOrder);
            }

            result.NormalizedFields = normalized;
            result.Audit.Insert(0, new ImportAuditEntry
            {
                Level = "info",
                Code = "margin-v2-import",
                Message = string.Format("Imported Margin v2 configuration ({0} providers, {1} assistants, {2} glossary entries).",
                    result.ProvidersImported, result.AssistantsImported, result.GlossaryEntriesImported)
            });
        }

        private static string ResolveV2SceneRoute(Dictionary<string, object> rDict, string scene, Dictionary<string, ProviderConfigData> providers)
        {
            string val = JsonHelper.GetNonEmptyString(rDict, scene);
            if (val == null && scene == "image")
            {
                val = JsonHelper.GetNonEmptyString(rDict, "vision");
            }
            if (val == null || string.Equals(val, "inherit", StringComparison.OrdinalIgnoreCase))
            {
                return "inherit";
            }
            return providers.ContainsKey(val) ? val : "inherit";
        }

        private static void ImportLegacyV1(Dictionary<string, object> raw, DesktopSettingsData settings, ConfigImportResultData result)
        {
            int normalized = 0;
            var rawAssistants = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            var astOrder = new List<string>();
            if (raw.ContainsKey("aiAssistants")) CollectProviderEntriesFromObjectOrList(raw["aiAssistants"], rawAssistants, astOrder);
            if (raw.ContainsKey("customAiAssistants")) CollectProviderEntriesFromObjectOrList(raw["customAiAssistants"], rawAssistants, astOrder);

            int astImported = 0;
            for (int i = 0; i < astOrder.Count; i++)
            {
                string id = astOrder[i];
                var rawAst = rawAssistants[id];
                if (JsonHelper.GetBool(rawAst, "isDeleted", false)) continue;
                var ast = NormalizeAssistant(id, rawAst, result.Audit, ref normalized);
                settings.Assistants[ast.Id] = ast;
                astImported++;
            }
            result.AssistantsImported = astImported;

            int provImported = 0;
            var importedOrder = new List<string>();
            object tsObj;
            var tsDict = raw.TryGetValue("translationServices", out tsObj) ? JsonHelper.AsDict(tsObj) : null;
            if (tsDict != null)
            {
                foreach (var kv in tsDict)
                {
                    var rawEntry = JsonHelper.AsDict(kv.Value);
                    if (rawEntry == null || JsonHelper.GetBool(rawEntry, "isDeleted", false)) continue;
                    var kind = ResolveProviderKind(kv.Key, rawEntry);
                    if (kind == null) continue;
                    if (ShouldSkipUnconfiguredLegacyService(rawEntry, kind)) continue;
                    var provider = NormalizeProvider(kv.Key, rawEntry, kind, settings.Assistants, result.Audit, ref normalized);
                    settings.Providers[kv.Key] = provider;
                    if (!importedOrder.Contains(kv.Key)) importedOrder.Add(kv.Key);
                    provImported++;
                }
            }

            if (!settings.Providers.ContainsKey("google-free"))
            {
                settings.Providers["google-free"] = BuiltinCatalog.CreateDefaultGoogleFreeProvider();
            }

            var finalOrder = new List<string>(importedOrder);
            for (int i = 0; i < settings.ProviderOrder.Count; i++)
            {
                string existingId = settings.ProviderOrder[i];
                if (settings.Providers.ContainsKey(existingId) && !finalOrder.Contains(existingId))
                {
                    finalOrder.Add(existingId);
                }
            }
            foreach (var kv in settings.Providers)
            {
                if (!finalOrder.Contains(kv.Key)) finalOrder.Add(kv.Key);
            }
            settings.ProviderOrder = finalOrder;
            result.ProvidersImported = provImported;

            object utsObj;
            var uts = raw.TryGetValue("userTranslationServices", out utsObj) ? JsonHelper.AsDict(utsObj) : new Dictionary<string, object>(StringComparer.Ordinal);
            string utsWeb = JsonHelper.GetNonEmptyString(uts, "translationService");
            string topWeb = JsonHelper.GetNonEmptyString(raw, "translationService");
            string webCandidate = utsWeb ?? topWeb;
            ProviderConfigData webProv;
            if (webCandidate != null && webCandidate != "inherit" && settings.Providers.TryGetValue(webCandidate, out webProv) && webProv.Enabled)
            {
                settings.Routing.Webpage = webCandidate;
            }
            else if (topWeb != null && topWeb != "inherit" && settings.Providers.TryGetValue(topWeb, out webProv) && webProv.Enabled)
            {
                settings.Routing.Webpage = topWeb;
            }
            else
            {
                settings.Routing.Webpage = SelectFallbackWebpageProvider(settings.Providers, settings.ProviderOrder);
            }

            settings.Routing.Input = ResolveLegacySceneRoute(uts, raw, settings.Providers, "inputTranslationService");
            settings.Routing.Subtitle = ResolveLegacySceneRoute(uts, raw, settings.Providers, "subtitleTranslateService", "subtitleTranslationService");
            settings.Routing.Hover = ResolveLegacySceneRoute(uts, raw, settings.Providers, "mouseHoverTranslationService", "hoverTranslationService");
            settings.Routing.Selection = ResolveLegacySceneRoute(uts, raw, settings.Providers, "selectionTranslationService");
            settings.Routing.Pdf = ResolveLegacySceneRoute(uts, raw, settings.Providers, "pdfTranslationService", "pdfTranslateService");
            settings.Routing.Image = ResolveLegacySceneRoute(uts, raw, settings.Providers, "imageTranslationService", "clientImageTranslationService");

            settings.TargetLang = NormalizeLang(JsonHelper.GetString(raw, "targetLanguage", JsonHelper.GetString(raw, "targetLang", null)), settings.TargetLang);
            settings.SourceLang = NormalizeLang(JsonHelper.GetString(raw, "sourceLanguage", JsonHelper.GetString(raw, "sourceLang", null)), settings.SourceLang);
            settings.InterfaceLang = NormalizeInterfaceLang(JsonHelper.GetString(raw, "interfaceLanguage", JsonHelper.GetString(raw, "interfaceLang", null)), settings.InterfaceLang);

            if (raw.ContainsKey("enableInputTranslation"))
            {
                settings.Input.Enabled = JsonHelper.GetBool(raw, "enableInputTranslation", settings.Input.Enabled);
            }
            object irObj;
            var inputRule = raw.TryGetValue("inputRule", out irObj) ? JsonHelper.AsDict(irObj) : null;
            if (inputRule != null)
            {
                string irLang = JsonHelper.GetNonEmptyString(inputRule, "targetLanguage") ?? JsonHelper.GetNonEmptyString(inputRule, "targetLang");
                if (irLang != null)
                {
                    settings.Input.TargetLang = NormalizeLang(irLang, settings.Input.TargetLang);
                }
            }

            object rawGlossary = null;
            if (!raw.TryGetValue("terms", out rawGlossary) || rawGlossary == null)
            {
                raw.TryGetValue("glossary", out rawGlossary);
            }
            if (rawGlossary != null)
            {
                settings.Glossary = ParseGlossaryEntries(rawGlossary, result.Audit);
                result.GlossaryEntriesImported = settings.Glossary.Count;
            }

            result.NormalizedFields = normalized;
            result.Audit.Insert(0, new ImportAuditEntry
            {
                Level = "info",
                Code = "legacy-v1-import",
                Message = string.Format("Imported legacy v1 configuration ({0} providers, {1} assistants, {2} glossary entries).",
                    result.ProvidersImported, result.AssistantsImported, result.GlossaryEntriesImported)
            });
        }

        private static string ResolveLegacySceneRoute(
            Dictionary<string, object> uts,
            Dictionary<string, object> raw,
            Dictionary<string, ProviderConfigData> providers,
            params string[] keys)
        {
            string chosen = null;
            for (int i = 0; i < keys.Length; i++)
            {
                chosen = JsonHelper.GetNonEmptyString(uts, keys[i]);
                if (chosen != null) break;
            }
            if (chosen == null)
            {
                for (int i = 0; i < keys.Length; i++)
                {
                    chosen = JsonHelper.GetNonEmptyString(raw, keys[i]);
                    if (chosen != null) break;
                }
            }
            if (chosen == null || string.Equals(chosen, "inherit", StringComparison.OrdinalIgnoreCase))
            {
                return "inherit";
            }
            ProviderConfigData p;
            return (providers.TryGetValue(chosen, out p) && p.Enabled) ? chosen : "inherit";
        }

        private static bool HasRedactedEndpoint(List<string> endpoints)
        {
            if (endpoints == null) return false;
            for (int i = 0; i < endpoints.Count; i++)
            {
                if (endpoints[i] != null && endpoints[i].IndexOf(DpapiSecretProtector.RedactedPlaceholder, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasRedactedKeyInRaw(Dictionary<string, object> rawProv)
        {
            if (rawProv == null || !rawProv.ContainsKey("apiKeys")) return false;
            var rawKeys = SplitMultiValues(rawProv["apiKeys"]);
            for (int i = 0; i < rawKeys.Count; i++)
            {
                if (string.Equals(rawKeys[i], DpapiSecretProtector.RedactedPlaceholder, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static void PopulateSummaryFields(DesktopSettingsData settings, ConfigImportResultData result)
        {
            int keyCount = 0;
            foreach (var kv in settings.Providers)
            {
                if (kv.Value.ApiKeys != null)
                {
                    keyCount += kv.Value.ApiKeys.Count;
                }
            }
            result.MaskedKeyCount = keyCount;

            string textProvId = BuiltinCatalog.ResolveProviderIdForScene("selection", settings);
            ProviderConfigData textProv;
            if (settings.Providers.TryGetValue(textProvId, out textProv))
            {
                result.ResolvedTextChannelSummary = string.Format("{0} ({1})", textProv.Name, textProv.Model);
            }

            string visionProvId = BuiltinCatalog.ResolveProviderIdForScene("image", settings);
            ProviderConfigData visionProv;
            if (settings.Providers.TryGetValue(visionProvId, out visionProv))
            {
                result.ResolvedVisionChannelSummary = BuiltinCatalog.IsVisionCapableProtocol(visionProv.Protocol)
                    ? string.Format("{0} ({1})", visionProv.Name, visionProv.Model)
                    : "Win11 Offline OCR + " + visionProv.Name;
            }
        }
    }
}
