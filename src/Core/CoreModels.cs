using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MarginDesktop.Core
{
    public static class DpapiSecretProtector
    {
        public const string Prefix = "dpapi:v1:";
        public const string RedactedPlaceholder = "<REDACTED>";

        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MarginDesktop.DPAPI.v1.SecretKeyScope");

        private static readonly Regex SensitiveHeaderNameRe = new Regex(
            @"^(?:authorization|proxy-authorization|x-api-key|api-key|x-goog-api-key|x-auth-token|x-access-token|cookie|set-cookie)$|(?:api[-_]?key|auth|token|secret|password|credential)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SensitiveHeaderValueRe = new Regex(
            @"^\s*(?:Bearer|Basic|Token|Digest)\s+\S+|\b(?:sk-[A-Za-z0-9_-]{8,}|dplx_[A-Za-z0-9_-]{6,})\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SensitiveUrlSignalRe = new Regex(
            @"(?:https?://[^/\s@]+@|[?&](?:key|api[-_]?key|x[-_]?api[-_]?key|token|access[-_]?token|auth|auth[-_]?key|auth[-_]?token|secret|password)=|\b(?:sk-[A-Za-z0-9_-]{8,}|dplx_[A-Za-z0-9_-]{6,})\b)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SafeDeepLxSegmentRe = new Regex(
            @"^(?:translate|dl|api|deeplx|deepl|service|proxy|v\d+)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsProtected(string value)
        {
            return !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);
        }

        public static string Protect(string plaintext)
        {
            if (string.IsNullOrEmpty(plaintext))
            {
                return string.Empty;
            }
            if (IsProtected(plaintext))
            {
                return plaintext;
            }
            byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext);
            byte[] cipherBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
            Array.Clear(plainBytes, 0, plainBytes.Length);
            return Prefix + Convert.ToBase64String(cipherBytes);
        }

        public static bool TryUnprotect(string protectedOrPlain, out string plaintext)
        {
            plaintext = string.Empty;
            if (string.IsNullOrEmpty(protectedOrPlain))
            {
                return true;
            }
            if (!IsProtected(protectedOrPlain))
            {
                plaintext = protectedOrPlain;
                return true;
            }
            string b64 = protectedOrPlain.Substring(Prefix.Length);
            try
            {
                byte[] cipherBytes = Convert.FromBase64String(b64);
                byte[] plainBytes = ProtectedData.Unprotect(cipherBytes, Entropy, DataProtectionScope.CurrentUser);
                plaintext = Encoding.UTF8.GetString(plainBytes);
                Array.Clear(plainBytes, 0, plainBytes.Length);
                return true;
            }
            catch
            {
                // Preserve undecryptable dpapi:v1: blob intact so foreign-machine backups are never silently wiped on save!
                plaintext = protectedOrPlain;
                return false;
            }
        }

        public static bool IsUndecryptableBlob(string value)
        {
            if (!IsProtected(value))
            {
                return false;
            }
            string unused;
            return !TryUnprotect(value, out unused);
        }

        public static string Unprotect(string protectedOrPlain)
        {
            string plain;
            TryUnprotect(protectedOrPlain, out plain);
            return plain;
        }

        public static bool IsSensitiveHeader(string headerName, string headerValue)
        {
            if (!string.IsNullOrWhiteSpace(headerName) && SensitiveHeaderNameRe.IsMatch(headerName.Trim()))
            {
                return true;
            }
            if (!string.IsNullOrWhiteSpace(headerValue) && SensitiveHeaderValueRe.IsMatch(headerValue))
            {
                return true;
            }
            return false;
        }

        public static bool UrlContainsSecret(string rawUrl, bool isDeepLx)
        {
            if (string.IsNullOrWhiteSpace(rawUrl) || IsProtected(rawUrl))
            {
                return false;
            }
            if (rawUrl.IndexOf(RedactedPlaceholder, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }
            if (SensitiveUrlSignalRe.IsMatch(rawUrl))
            {
                return true;
            }
            if (isDeepLx)
            {
                Uri parsed;
                string normalized = rawUrl.IndexOf("://", StringComparison.Ordinal) >= 0 ? rawUrl : ("https://" + rawUrl);
                if (Uri.TryCreate(normalized, UriKind.Absolute, out parsed))
                {
                    string[] segments = parsed.AbsolutePath.Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < segments.Length; i++)
                    {
                        if (!SafeDeepLxSegmentRe.IsMatch(segments[i]))
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        public static string MaskSecret(string secret)
        {
            if (string.IsNullOrWhiteSpace(secret))
            {
                return string.Empty;
            }
            string s = secret.Trim();
            if (s == RedactedPlaceholder)
            {
                return RedactedPlaceholder;
            }
            if (IsUndecryptableBlob(s))
            {
                return "跨设备密文（需重填 Key）";
            }
            if (s.Length <= 8)
            {
                return "••••••••";
            }
            return s.Substring(0, 4) + "••••" + s.Substring(s.Length - 4);
        }
    }

    public sealed class TemperaturePolicyData
    {
        public string Mode { get; set; }
        public double? Value { get; set; }
        public bool ForceOnReasoning { get; set; }

        public TemperaturePolicyData()
        {
            Mode = "omit";
            Value = null;
            ForceOnReasoning = false;
        }

        public static TemperaturePolicyData Omit()
        {
            return new TemperaturePolicyData();
        }

        public static TemperaturePolicyData Custom(double val, bool forceOnReasoning = false)
        {
            var p = new TemperaturePolicyData();
            p.Mode = "custom";
            p.Value = val;
            p.ForceOnReasoning = forceOnReasoning;
            return p;
        }

        public TemperaturePolicyData Clone()
        {
            var copy = new TemperaturePolicyData();
            copy.Mode = Mode;
            copy.Value = Value;
            copy.ForceOnReasoning = ForceOnReasoning;
            return copy;
        }
    }

    public sealed class ThinkingPolicyData
    {
        public string Mode { get; set; }
        public int? BudgetTokens { get; set; }

        public ThinkingPolicyData()
        {
            Mode = "provider-default";
            BudgetTokens = null;
        }

        public ThinkingPolicyData Clone()
        {
            var copy = new ThinkingPolicyData();
            copy.Mode = Mode;
            copy.BudgetTokens = BudgetTokens;
            return copy;
        }
    }

    public sealed class ModelCapabilityRecord
    {
        public bool? SupportsTemperature { get; set; }
        public bool? SupportsReasoningEffort { get; set; }
        public bool? DisallowsReasoningEffortNone { get; set; }
        public int? LearnedFromStatus { get; set; }
        public long UpdatedAt { get; set; }
    }

    public sealed class ProviderConfigData
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Preset { get; set; }
        public string Protocol { get; set; }
        public bool Enabled { get; set; }
        public string BaseUrl { get; set; }
        public List<string> Endpoints { get; set; }
        public List<string> ApiKeys { get; set; }
        public string Model { get; set; }
        public List<string> Models { get; set; }
        public string AssistantId { get; set; }
        public bool EnableContext { get; set; }
        public bool EnableRichHtml { get; set; }
        public string Stream { get; set; }
        public int RateLimitRps { get; set; }
        public int MaxConcurrency { get; set; }
        public int? MaxBatchCount { get; set; }
        public int? MaxSubtitleBatchCount { get; set; }
        public int? MaxCharsPerBatch { get; set; }
        public TemperaturePolicyData TemperaturePolicy { get; set; }
        public ThinkingPolicyData ThinkingPolicy { get; set; }
        public Dictionary<string, string> ExtraHeaders { get; set; }

        public ProviderConfigData()
        {
            Id = "";
            Name = "";
            Preset = "openai";
            Protocol = "openai-chat";
            Enabled = true;
            BaseUrl = "";
            Endpoints = new List<string>();
            ApiKeys = new List<string>();
            Model = "";
            Models = new List<string>();
            EnableContext = false;
            EnableRichHtml = true;
            Stream = "auto";
            RateLimitRps = 10;
            MaxConcurrency = 4;
            TemperaturePolicy = TemperaturePolicyData.Omit();
            ThinkingPolicy = new ThinkingPolicyData();
            ExtraHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public ProviderConfigData Clone()
        {
            var c = new ProviderConfigData();
            c.Id = Id;
            c.Name = Name;
            c.Preset = Preset;
            c.Protocol = Protocol;
            c.Enabled = Enabled;
            c.BaseUrl = BaseUrl;
            c.Endpoints = new List<string>(Endpoints ?? new List<string>());
            c.ApiKeys = new List<string>(ApiKeys ?? new List<string>());
            c.Model = Model;
            c.Models = new List<string>(Models ?? new List<string>());
            c.AssistantId = AssistantId;
            c.EnableContext = EnableContext;
            c.EnableRichHtml = EnableRichHtml;
            c.Stream = Stream;
            c.RateLimitRps = RateLimitRps;
            c.MaxConcurrency = MaxConcurrency;
            c.MaxBatchCount = MaxBatchCount;
            c.MaxSubtitleBatchCount = MaxSubtitleBatchCount;
            c.MaxCharsPerBatch = MaxCharsPerBatch;
            c.TemperaturePolicy = TemperaturePolicy != null ? TemperaturePolicy.Clone() : TemperaturePolicyData.Omit();
            c.ThinkingPolicy = ThinkingPolicy != null ? ThinkingPolicy.Clone() : new ThinkingPolicyData();
            c.ExtraHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (ExtraHeaders != null)
            {
                foreach (var kv in ExtraHeaders)
                {
                    c.ExtraHeaders[kv.Key] = kv.Value;
                }
            }
            return c;
        }
    }

    public sealed class AssistantConfigData
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Codec { get; set; }
        public bool EnableRichHtml { get; set; }
        public TemperaturePolicyData TemperaturePolicy { get; set; }
        public int MaxBatchCount { get; set; }
        public int MaxSubtitleBatchCount { get; set; }
        public int MaxCharsPerBatch { get; set; }
        public string Separator { get; set; }
        public string SystemPrompt { get; set; }
        public string Prompt { get; set; }
        public string MultipleSystemPrompt { get; set; }
        public string MultiplePrompt { get; set; }
        public string InputPrompt { get; set; }
        public string SelectionPrompt { get; set; }
        public string SubtitlePrompt { get; set; }
        public Dictionary<string, string> Env { get; set; }

        public AssistantConfigData()
        {
            Id = "";
            Name = "";
            Codec = "yaml";
            EnableRichHtml = true;
            TemperaturePolicy = TemperaturePolicyData.Omit();
            MaxBatchCount = 17;
            MaxSubtitleBatchCount = 17;
            MaxCharsPerBatch = 4096;
            Separator = "\n\n%%\n\n";
            SystemPrompt = "";
            Prompt = "";
            Env = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        public AssistantConfigData Clone()
        {
            var c = new AssistantConfigData();
            c.Id = Id;
            c.Name = Name;
            c.Codec = Codec;
            c.EnableRichHtml = EnableRichHtml;
            c.TemperaturePolicy = TemperaturePolicy != null ? TemperaturePolicy.Clone() : TemperaturePolicyData.Omit();
            c.MaxBatchCount = MaxBatchCount;
            c.MaxSubtitleBatchCount = MaxSubtitleBatchCount;
            c.MaxCharsPerBatch = MaxCharsPerBatch;
            c.Separator = Separator;
            c.SystemPrompt = SystemPrompt;
            c.Prompt = Prompt;
            c.MultipleSystemPrompt = MultipleSystemPrompt;
            c.MultiplePrompt = MultiplePrompt;
            c.InputPrompt = InputPrompt;
            c.SelectionPrompt = SelectionPrompt;
            c.SubtitlePrompt = SubtitlePrompt;
            c.Env = new Dictionary<string, string>(StringComparer.Ordinal);
            if (Env != null)
            {
                foreach (var kv in Env)
                {
                    c.Env[kv.Key] = kv.Value;
                }
            }
            return c;
        }
    }

    public sealed class GlossaryEntryData
    {
        public string K { get; set; }
        public string V { get; set; }
        public string Domain { get; set; }
        public bool CaseSensitive { get; set; }
        public bool Enabled { get; set; }
        public string Group { get; set; }
        public string Note { get; set; }

        public GlossaryEntryData()
        {
            K = "";
            V = "";
            Domain = null;
            CaseSensitive = false;
            Enabled = true;
            Group = null;
            Note = null;
        }

        public GlossaryEntryData Clone()
        {
            var c = new GlossaryEntryData();
            c.K = K;
            c.V = V;
            c.Domain = Domain;
            c.CaseSensitive = CaseSensitive;
            c.Enabled = Enabled;
            c.Group = Group;
            c.Note = Note;
            return c;
        }
    }

    public sealed class SceneRoutingData
    {
        public string Webpage { get; set; }
        public string Input { get; set; }
        public string Subtitle { get; set; }
        public string Hover { get; set; }
        public string Selection { get; set; }
        public string Pdf { get; set; }
        public string Image { get; set; }

        public SceneRoutingData()
        {
            Webpage = "google-free";
            Input = "inherit";
            Subtitle = "inherit";
            Hover = "inherit";
            Selection = "inherit";
            Pdf = "inherit";
            Image = "inherit";
        }

        public string GetSceneValue(string scene)
        {
            if (string.Equals(scene, "input", StringComparison.OrdinalIgnoreCase)) return Input;
            if (string.Equals(scene, "subtitle", StringComparison.OrdinalIgnoreCase)) return Subtitle;
            if (string.Equals(scene, "hover", StringComparison.OrdinalIgnoreCase)) return Hover;
            if (string.Equals(scene, "selection", StringComparison.OrdinalIgnoreCase)) return Selection;
            if (string.Equals(scene, "pdf", StringComparison.OrdinalIgnoreCase)) return Pdf;
            if (string.Equals(scene, "image", StringComparison.OrdinalIgnoreCase)) return Image;
            return Webpage;
        }

        public SceneRoutingData Clone()
        {
            var c = new SceneRoutingData();
            c.Webpage = Webpage;
            c.Input = Input;
            c.Subtitle = Subtitle;
            c.Hover = Hover;
            c.Selection = Selection;
            c.Pdf = Pdf;
            c.Image = Image;
            return c;
        }
    }

    public sealed class InputTranslateData
    {
        public bool Enabled { get; set; }
        public bool TripleSpaceTrigger { get; set; }
        public int TripleSpaceWindowMs { get; set; }
        public string TargetLang { get; set; }
        public string FallbackTargetLang { get; set; }

        public InputTranslateData()
        {
            Enabled = true;
            TripleSpaceTrigger = true;
            TripleSpaceWindowMs = 650;
            TargetLang = "en";
            FallbackTargetLang = "zh-CN";
        }

        public InputTranslateData Clone()
        {
            var c = new InputTranslateData();
            c.Enabled = Enabled;
            c.TripleSpaceTrigger = TripleSpaceTrigger;
            c.TripleSpaceWindowMs = TripleSpaceWindowMs;
            c.TargetLang = TargetLang;
            c.FallbackTargetLang = FallbackTargetLang;
            return c;
        }
    }

    public sealed class SelectionTranslateData
    {
        public bool Enabled { get; set; }
        public string TriggerMode { get; set; }

        public SelectionTranslateData()
        {
            Enabled = true;
            TriggerMode = "icon";
        }

        public SelectionTranslateData Clone()
        {
            var c = new SelectionTranslateData();
            c.Enabled = Enabled;
            c.TriggerMode = TriggerMode;
            return c;
        }
    }

    public sealed class DesktopHotkeysData
    {
        public string ScreenRegion { get; set; }
        public string DirectSelection { get; set; }
        public string QuickWindow { get; set; }
        public string InputTranslate { get; set; }

        public DesktopHotkeysData()
        {
            ScreenRegion = "Alt+S";
            DirectSelection = "Alt+D";
            QuickWindow = "Ctrl+Alt+T";
            InputTranslate = "Alt+I";
        }

        public DesktopHotkeysData Clone()
        {
            var c = new DesktopHotkeysData();
            c.ScreenRegion = ScreenRegion;
            c.DirectSelection = DirectSelection;
            c.QuickWindow = QuickWindow;
            c.InputTranslate = InputTranslate;
            return c;
        }
    }

    public sealed class SmartBoundariesData
    {
        public bool BrowserAutoYield { get; set; }
        public bool TripleSpaceSafetyBlacklist { get; set; }
        public bool ClipboardFallback { get; set; }
        public bool AutoStartInTray { get; set; }
        public List<string> CustomBlockedProcesses { get; set; }

        public SmartBoundariesData()
        {
            BrowserAutoYield = true;
            TripleSpaceSafetyBlacklist = true;
            ClipboardFallback = true;
            AutoStartInTray = false;
            CustomBlockedProcesses = new List<string>();
        }

        public SmartBoundariesData Clone()
        {
            var c = new SmartBoundariesData();
            c.BrowserAutoYield = BrowserAutoYield;
            c.TripleSpaceSafetyBlacklist = TripleSpaceSafetyBlacklist;
            c.ClipboardFallback = ClipboardFallback;
            c.AutoStartInTray = AutoStartInTray;
            c.CustomBlockedProcesses = new List<string>(CustomBlockedProcesses ?? new List<string>());
            return c;
        }
    }

    public sealed class DesktopSettingsData
    {
        public int SchemaVersion { get; set; }
        public string UiColorMode { get; set; }
        public string InterfaceLang { get; set; }
        public string SourceLang { get; set; }
        public string TargetLang { get; set; }
        public SceneRoutingData Routing { get; set; }
        public Dictionary<string, ProviderConfigData> Providers { get; set; }
        public List<string> ProviderOrder { get; set; }
        public Dictionary<string, AssistantConfigData> Assistants { get; set; }
        public List<GlossaryEntryData> Glossary { get; set; }
        public List<string> EnabledGlossaryPacks { get; set; }
        public InputTranslateData Input { get; set; }
        public SelectionTranslateData Selection { get; set; }
        public DesktopHotkeysData Hotkeys { get; set; }
        public SmartBoundariesData Boundaries { get; set; }
        public string DedicatedVisionProviderId { get; set; }
        public string DedicatedVisionModel { get; set; }

        public DesktopSettingsData()
        {
            SchemaVersion = 2;
            UiColorMode = "system";
            InterfaceLang = "zh-CN";
            SourceLang = "auto";
            TargetLang = "zh-CN";
            Routing = new SceneRoutingData();
            Providers = new Dictionary<string, ProviderConfigData>(StringComparer.Ordinal);
            ProviderOrder = new List<string>();
            Assistants = new Dictionary<string, AssistantConfigData>(StringComparer.Ordinal);
            Glossary = new List<GlossaryEntryData>();
            EnabledGlossaryPacks = new List<string>();
            Input = new InputTranslateData();
            Selection = new SelectionTranslateData();
            Hotkeys = new DesktopHotkeysData();
            Boundaries = new SmartBoundariesData();
            DedicatedVisionProviderId = null;
            DedicatedVisionModel = null;
        }

        public DesktopSettingsData Clone()
        {
            var c = new DesktopSettingsData();
            c.SchemaVersion = SchemaVersion;
            c.UiColorMode = UiColorMode;
            c.InterfaceLang = InterfaceLang;
            c.SourceLang = SourceLang;
            c.TargetLang = TargetLang;
            c.Routing = Routing != null ? Routing.Clone() : new SceneRoutingData();
            c.Providers = new Dictionary<string, ProviderConfigData>(StringComparer.Ordinal);
            if (Providers != null)
            {
                foreach (var kv in Providers)
                {
                    c.Providers[kv.Key] = kv.Value.Clone();
                }
            }
            c.ProviderOrder = new List<string>(ProviderOrder ?? new List<string>());
            c.Assistants = new Dictionary<string, AssistantConfigData>(StringComparer.Ordinal);
            if (Assistants != null)
            {
                foreach (var kv in Assistants)
                {
                    c.Assistants[kv.Key] = kv.Value.Clone();
                }
            }
            c.Glossary = new List<GlossaryEntryData>();
            if (Glossary != null)
            {
                for (int i = 0; i < Glossary.Count; i++)
                {
                    c.Glossary.Add(Glossary[i].Clone());
                }
            }
            c.EnabledGlossaryPacks = new List<string>(EnabledGlossaryPacks ?? new List<string>());
            c.Input = Input != null ? Input.Clone() : new InputTranslateData();
            c.Selection = Selection != null ? Selection.Clone() : new SelectionTranslateData();
            c.Hotkeys = Hotkeys != null ? Hotkeys.Clone() : new DesktopHotkeysData();
            c.Boundaries = Boundaries != null ? Boundaries.Clone() : new SmartBoundariesData();
            c.DedicatedVisionProviderId = DedicatedVisionProviderId;
            c.DedicatedVisionModel = DedicatedVisionModel;
            return c;
        }
    }

    public sealed class ImportAuditEntry
    {
        public string Level { get; set; }
        public string Code { get; set; }
        public string Message { get; set; }
    }

    public sealed class ConfigImportResultData
    {
        public DesktopSettingsData Settings { get; set; }
        public List<ImportAuditEntry> Audit { get; set; }
        public int ProvidersImported { get; set; }
        public int AssistantsImported { get; set; }
        public int GlossaryEntriesImported { get; set; }
        public int MaskedKeyCount { get; set; }
        public int NormalizedFields { get; set; }
        public string ResolvedTextChannelSummary { get; set; }
        public string ResolvedVisionChannelSummary { get; set; }
        public bool HasRedactedSecrets { get; set; }

        public ConfigImportResultData()
        {
            Audit = new List<ImportAuditEntry>();
            ResolvedTextChannelSummary = "";
            ResolvedVisionChannelSummary = "";
        }
    }

    public sealed class DiagnosticSnapshotData
    {
        public string Time { get; set; }
        public string Scene { get; set; }
        public string Codec { get; set; }
        public string ProviderId { get; set; }
        public string Preset { get; set; }
        public string Protocol { get; set; }
        public string EndpointOrigin { get; set; }
        public string EndpointPath { get; set; }
        public string Model { get; set; }
        public string TemperatureTrace { get; set; }
        public double? TemperatureSent { get; set; }
        public string ThinkingMode { get; set; }
        public bool Stream { get; set; }
        public int? HttpStatus { get; set; }
        public string Kind { get; set; }
        public bool Retryable { get; set; }
        public int Attempts { get; set; }
        public long LatencyMs { get; set; }
        public string SanitizedError { get; set; }
    }
}
