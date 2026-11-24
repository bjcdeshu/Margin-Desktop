using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MarginDesktop.Core
{
    public sealed class ResolvedTemperatureResult
    {
        public double? Value { get; set; }
        public string Trace { get; set; }
    }

    public static class TemperatureGuard
    {
        private static readonly Regex StrictModelPrefixRe = new Regex(
            @"^(?:o[1-9](?:[-._]|$)|gpt-(?:[5-9]|\d{2,})(?:[-._]|$))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex StrictModelKeywordRe = new Regex(
            @"(?:codex|reasoner|thinking|\br1\b|\bqwq\b)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex UnsupportedTempErrorRe = new Regex(
            @"\btemperature\b|only the default \(1\) value is supported",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ExplicitOtherUnsupportedParamRe = new Regex(
            @"""param""\s*:\s*""(?:reasoning_effort|reasoningEffort|thinking|enable_thinking|thinking_budget)""|(?:unsupported|unknown|unrecognized)[_\s-]?parameter['"":\s]+(?:reasoning_effort|reasoningEffort|thinking|enable_thinking|thinking_budget)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex UnsupportedReasoningEffortErrorRe = new Regex(
            @"\breasoning[_\s-]?effort\b|\breasoningEffort\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex UnsupportedParameterReasoningEffortRe = new Regex(
            @"(?:unsupported|unknown|unrecognized)[_\s-]?parameter['"":\s]+(?:reasoning_effort|reasoningEffort)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex InvalidNoneValueErrorRe = new Regex(
            @"['""]none['""]|invalid[_\s-]?value|supported\s+values",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsStrictTemperatureModel(string model)
        {
            if (string.IsNullOrWhiteSpace(model))
            {
                return false;
            }
            string m = model.Trim();
            return StrictModelPrefixRe.IsMatch(m) || StrictModelKeywordRe.IsMatch(m);
        }

        public static bool IsOpenAiLightReasoningModel(string model)
        {
            if (string.IsNullOrWhiteSpace(model))
            {
                return false;
            }
            string m = model.Trim();
            if (m.IndexOf("codex", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }
            return StrictModelPrefixRe.IsMatch(m);
        }

        public static TemperaturePolicyData NormalizeTemperaturePolicy(object rawTemp, bool forceOnReasoning = false)
        {
            if (rawTemp == null)
            {
                return TemperaturePolicyData.Omit();
            }

            var existing = rawTemp as TemperaturePolicyData;
            if (existing != null)
            {
                if (string.Equals(existing.Mode, "custom", StringComparison.OrdinalIgnoreCase) && existing.Value.HasValue)
                {
                    return TemperaturePolicyData.Custom(ClampTemperature(existing.Value.Value), existing.ForceOnReasoning || forceOnReasoning);
                }
                return TemperaturePolicyData.Omit();
            }

            var obj = JsonHelper.AsDict(rawTemp);
            if (obj != null)
            {
                string mode = JsonHelper.GetString(obj, "mode", "omit");
                if (string.Equals(mode, "omit", StringComparison.OrdinalIgnoreCase))
                {
                    return TemperaturePolicyData.Omit();
                }
                if (string.Equals(mode, "custom", StringComparison.OrdinalIgnoreCase))
                {
                    object rawVal;
                    double parsedObjVal;
                    if (obj.TryGetValue("value", out rawVal) && JsonHelper.TryGetDoubleValue(rawVal, out parsedObjVal))
                    {
                        bool force = JsonHelper.GetBool(obj, "forceOnReasoning", false) || forceOnReasoning;
                        return TemperaturePolicyData.Custom(ClampTemperature(parsedObjVal), force);
                    }
                    return TemperaturePolicyData.Omit();
                }
            }

            string str = Convert.ToString(rawTemp, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(str))
            {
                return TemperaturePolicyData.Omit();
            }
            double parsed;
            if (!JsonHelper.TryGetDoubleValue(rawTemp, out parsed))
            {
                return TemperaturePolicyData.Omit();
            }
            return TemperaturePolicyData.Custom(ClampTemperature(parsed), forceOnReasoning);
        }

        public static double ClampTemperature(double val)
        {
            double clamped = Math.Max(0.0, Math.Min(2.0, val));
            return Math.Round(clamped * 1000.0) / 1000.0;
        }

        public static string MakeCapabilityKey(string endpointOrOrigin, string model)
        {
            string origin = (endpointOrOrigin ?? "").Trim();
            if (origin.Length > 0)
            {
                string normalized = (origin.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                     origin.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    ? origin
                    : ("https://" + origin);
                Uri uri;
                if (Uri.TryCreate(normalized, UriKind.Absolute, out uri))
                {
                    string portPart = uri.IsDefaultPort ? "" : (":" + uri.Port.ToString(CultureInfo.InvariantCulture));
                    origin = (uri.Scheme + "://" + uri.Host + portPart).ToLowerInvariant();
                }
                else
                {
                    origin = origin.ToLowerInvariant();
                }
            }
            string normModel = (model ?? "").Trim().ToLowerInvariant();
            return origin + "::" + normModel;
        }

        public static ResolvedTemperatureResult ResolveEffectiveTemperature(
            string model,
            TemperaturePolicyData providerPolicy,
            AssistantConfigData assistant,
            ModelCapabilityRecord cachedCapability)
        {
            if (cachedCapability != null && cachedCapability.SupportsTemperature.HasValue && !cachedCapability.SupportsTemperature.Value)
            {
                return new ResolvedTemperatureResult { Value = null, Trace = "omitted-capability-cache" };
            }

            bool strictModel = IsStrictTemperatureModel(model);

            if (providerPolicy != null &&
                string.Equals(providerPolicy.Mode, "custom", StringComparison.OrdinalIgnoreCase) &&
                providerPolicy.Value.HasValue)
            {
                if (strictModel && !providerPolicy.ForceOnReasoning)
                {
                    return new ResolvedTemperatureResult { Value = null, Trace = "omitted-reasoning-guard" };
                }
                return new ResolvedTemperatureResult { Value = providerPolicy.Value.Value, Trace = "sent-provider-custom" };
            }

            if (assistant != null &&
                assistant.TemperaturePolicy != null &&
                string.Equals(assistant.TemperaturePolicy.Mode, "custom", StringComparison.OrdinalIgnoreCase) &&
                assistant.TemperaturePolicy.Value.HasValue)
            {
                if (strictModel)
                {
                    return new ResolvedTemperatureResult { Value = null, Trace = "omitted-reasoning-guard" };
                }
                return new ResolvedTemperatureResult { Value = assistant.TemperaturePolicy.Value.Value, Trace = "sent-assistant-custom" };
            }

            return new ResolvedTemperatureResult { Value = null, Trace = "omitted-default" };
        }

        public static bool ShouldStripReasoningEffortAndRetry(
            int httpStatus,
            string errorBodyText,
            bool sentPayloadHadReasoningEffort)
        {
            if (!sentPayloadHadReasoningEffort)
            {
                return false;
            }
            if (httpStatus != 400 && httpStatus != 422)
            {
                return false;
            }
            return UnsupportedReasoningEffortErrorRe.IsMatch(errorBodyText ?? "");
        }

        // Returns "downgrade-to-low", "omit", or null when HTTP 400/422 is unrelated to reasoning_effort.
        public static string ClassifyReasoningEffortRetryStep(
            int httpStatus,
            string errorBodyText,
            string sentEffortValue)
        {
            if (string.IsNullOrEmpty(sentEffortValue))
            {
                return null;
            }
            if (httpStatus != 400 && httpStatus != 422)
            {
                return null;
            }
            string body = errorBodyText ?? "";
            if (!UnsupportedReasoningEffortErrorRe.IsMatch(body))
            {
                return null;
            }

            if (string.Equals(sentEffortValue, "none", StringComparison.OrdinalIgnoreCase))
            {
                // If endpoint explicitly says the parameter reasoning_effort itself is unknown/unsupported (and not 'none' invalid value),
                // omit directly in 1 step; otherwise step down "none" -> "low"!
                if (UnsupportedParameterReasoningEffortRe.IsMatch(body) && !InvalidNoneValueErrorRe.IsMatch(body))
                {
                    return "omit";
                }
                return "downgrade-to-low";
            }

            return "omit";
        }

        public static bool ShouldStripTemperatureAndRetry(
            int httpStatus,
            string errorBodyText,
            bool sentPayloadHadTemperature)
        {
            if (!sentPayloadHadTemperature)
            {
                return false;
            }
            if (httpStatus != 400 && httpStatus != 422)
            {
                return false;
            }
            string body = errorBodyText ?? "";
            if (ExplicitOtherUnsupportedParamRe.IsMatch(body))
            {
                return false;
            }
            return UnsupportedTempErrorRe.IsMatch(body);
        }
    }
}
