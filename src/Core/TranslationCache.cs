using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MarginDesktop.Core
{
    public sealed class CacheKeyInput
    {
        public string ProviderId { get; set; }
        public string Protocol { get; set; }
        public string Endpoint { get; set; }
        public string Model { get; set; }
        public string AssistantId { get; set; }
        public string CodecId { get; set; }
        public string Scene { get; set; }
        public string Action { get; set; }
        public string FromLang { get; set; }
        public string ToLang { get; set; }
        public TemperaturePolicyData TemperaturePolicy { get; set; }
        public ThinkingPolicyData ThinkingPolicy { get; set; }
        public AssistantConfigData Assistant { get; set; }
        public IList<GlossaryEntryData> Glossary { get; set; }
        public string DomainOrTitle { get; set; }
        public string SourceText { get; set; }
    }

    public sealed class TranslationCache : IDisposable
    {
        public const int DefaultL1Capacity = 2000;
        public const int DefaultL2Capacity = 10000;
        public static readonly long DefaultTtlMs = 30L * 24L * 60L * 60L * 1000L; // 30 days

        private sealed class L2Entry
        {
            public string Key;
            public string Value;
            public long UpdatedAt;
            public long ExpiresAt;
        }

        private readonly object _lock = new object();
        private readonly int _l1Max;
        private readonly int _l2Max;
        private readonly long _ttlMs;
        private readonly string _l2FilePath;
        private readonly Func<long> _nowFn;

        private readonly Dictionary<string, LinkedListNode<KeyValuePair<string, string>>> _l1Map;
        private readonly LinkedList<KeyValuePair<string, string>> _l1List;
        private readonly Dictionary<string, L2Entry> _l2Records;
        private bool _l2Dirty;
        private bool _disposed;

        public TranslationCache(
            string dataDirectory,
            int l1MaxEntries = DefaultL1Capacity,
            int l2MaxEntries = DefaultL2Capacity,
            long? ttlMs = null,
            Func<long> nowFn = null)
        {
            _l1Max = Math.Max(16, l1MaxEntries);
            _l2Max = Math.Max(16, l2MaxEntries);
            _ttlMs = ttlMs.HasValue ? Math.Max(1L, ttlMs.Value) : DefaultTtlMs;
            _l2FilePath = string.IsNullOrWhiteSpace(dataDirectory) ? null : Path.Combine(dataDirectory, "translation-cache.json");
            _nowFn = nowFn ?? DefaultNowMs;

            _l1Map = new Dictionary<string, LinkedListNode<KeyValuePair<string, string>>>(StringComparer.Ordinal);
            _l1List = new LinkedList<KeyValuePair<string, string>>();
            _l2Records = new Dictionary<string, L2Entry>(StringComparer.Ordinal);

            LoadL2FromDisk();
        }

        private static long DefaultNowMs()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        public static string MakeCacheKey(CacheKeyInput input)
        {
            if (input == null) throw new ArgumentNullException("input");

            string gSig = (input.Glossary != null && input.Glossary.Count > 0)
                ? GlossaryEngine.ComputeMatchedGlossarySignature(new string[] { input.SourceText ?? "" }, input.Glossary, input.DomainOrTitle)
                : "g0";

            string pSig = ComputePromptFingerprint(input.Assistant, input.Scene, input.Action, input.CodecId);
            string epSig = NormalizeEndpointSig(input.Endpoint);
            string tempSig = ComputeTempSig(input.Protocol, input.Model, input.TemperaturePolicy, input.Assistant, input.ThinkingPolicy);
            string thinkSig = ComputeThinkingSig(input.Protocol, input.ThinkingPolicy);

            var parts = new object[]
            {
                input.ProviderId ?? "",
                input.Protocol ?? "",
                epSig,
                input.Model ?? "",
                input.AssistantId ?? (input.Assistant != null ? input.Assistant.Id : "-"),
                input.CodecId ?? "",
                input.Scene ?? "selection",
                input.Action ?? "translate",
                input.FromLang ?? "auto",
                input.ToLang ?? "zh-CN",
                tempSig,
                thinkSig,
                gSig,
                pSig,
                input.SourceText ?? ""
            };
            return JsonHelper.SerializeCompact(parts);
        }

        private static string ComputePromptFingerprint(AssistantConfigData ast, string scene, string action, string codecId)
        {
            if (ast == null)
            {
                return FnvHash("p", (scene ?? "") + "::" + (action ?? "translate") + "::" + (codecId ?? "json-batch"));
            }
            var sb = new StringBuilder(256);
            sb.Append(scene ?? "").Append('\u0001')
              .Append(action ?? "translate").Append('\u0001')
              .Append(codecId ?? ast.Codec ?? "").Append('\u0001')
              .Append(ast.SystemPrompt ?? "").Append('\u0001')
              .Append(ast.Prompt ?? "").Append('\u0001')
              .Append(ast.InputPrompt ?? "").Append('\u0001')
              .Append(ast.SelectionPrompt ?? "").Append('\u0001')
              .Append(ast.Separator ?? "");
            return FnvHash("p", sb.ToString());
        }

        private static string NormalizeEndpointSig(string endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return "e0";
            Uri uri;
            if (Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out uri))
            {
                string portPart = uri.IsDefaultPort ? "" : (":" + uri.Port.ToString(CultureInfo.InvariantCulture));
                string origin = (uri.Scheme + "://" + uri.Host + portPart).ToLowerInvariant();
                return origin + "#" + FnvHash("e", uri.AbsolutePath);
            }
            return FnvHash("e", endpoint.Trim());
        }

        private static string ComputeTempSig(
            string protocol,
            string model,
            TemperaturePolicyData providerPolicy,
            AssistantConfigData assistant,
            ThinkingPolicyData thinking)
        {
            if (string.Equals(protocol, "deeplx", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(protocol, "google-web", StringComparison.OrdinalIgnoreCase))
            {
                return "t:none";
            }
            if (string.Equals(protocol, "anthropic-messages", StringComparison.OrdinalIgnoreCase) &&
                thinking != null &&
                string.Equals(thinking.Mode, "enabled", StringComparison.OrdinalIgnoreCase))
            {
                return "t:omit";
            }
            var resolved = TemperatureGuard.ResolveEffectiveTemperature(model, providerPolicy, assistant, null);
            return resolved.Value.HasValue
                ? ("t:" + resolved.Value.Value.ToString("G15", CultureInfo.InvariantCulture))
                : "t:omit";
        }

        private static string ComputeThinkingSig(string protocol, ThinkingPolicyData thinking)
        {
            if (string.Equals(protocol, "deeplx", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(protocol, "google-web", StringComparison.OrdinalIgnoreCase))
            {
                return "k:none";
            }
            if (thinking == null || string.IsNullOrWhiteSpace(thinking.Mode)) return "k:provider-default";
            if (string.Equals(thinking.Mode, "disabled", StringComparison.OrdinalIgnoreCase)) return "k:disabled";
            if (string.Equals(thinking.Mode, "enabled", StringComparison.OrdinalIgnoreCase))
            {
                return "k:enabled:" + (thinking.BudgetTokens.HasValue ? thinking.BudgetTokens.Value.ToString(CultureInfo.InvariantCulture) : "");
            }
            return "k:provider-default";
        }

        private static string FnvHash(string prefix, string input)
        {
            if (string.IsNullOrEmpty(input)) return prefix + "0";
            uint h1 = 2166136261u;
            uint h2 = 2166136261u ^ 0x9e3779b9u;
            for (int i = 0; i < input.Length; i++)
            {
                uint c = input[i];
                h1 ^= c;
                h1 = unchecked(h1 * 16777619u);
                h2 ^= c;
                h2 = unchecked(h2 * 16777619u + 0x85ebca6bu);
            }
            return string.Format(CultureInfo.InvariantCulture, "{0}{1:x8}_{2:x8}", prefix, h1, h2);
        }

        public bool TryGet(string key, out string translated)
        {
            MarginDesktop.Contracts.CacheHitKind hitKind;
            return TryGet(key, out translated, out hitKind);
        }

        public bool TryGet(string key, out string translated, out MarginDesktop.Contracts.CacheHitKind hitKind)
        {
            translated = null;
            hitKind = MarginDesktop.Contracts.CacheHitKind.None;
            if (string.IsNullOrEmpty(key)) return false;

            long now = _nowFn();
            lock (_lock)
            {
                LinkedListNode<KeyValuePair<string, string>> l1Node;
                if (_l1Map.TryGetValue(key, out l1Node))
                {
                    _l1List.Remove(l1Node);
                    _l1List.AddLast(l1Node);
                    translated = l1Node.Value.Value;
                    hitKind = MarginDesktop.Contracts.CacheHitKind.MemoryL1;
                    return true;
                }

                L2Entry l2;
                if (_l2Records.TryGetValue(key, out l2))
                {
                    if (l2.ExpiresAt <= now)
                    {
                        _l2Records.Remove(key);
                        _l2Dirty = true;
                        return false;
                    }
                    l2.UpdatedAt = now;
                    PromoteToL1Unsafe(key, l2.Value);
                    translated = l2.Value;
                    hitKind = MarginDesktop.Contracts.CacheHitKind.DiskL2;
                    return true;
                }
            }
            return false;
        }

        public void Put(string key, string value, bool persistImmediately = false)
        {
            if (string.IsNullOrEmpty(key) || value == null) return;

            long now = _nowFn();
            lock (_lock)
            {
                PromoteToL1Unsafe(key, value);

                _l2Records[key] = new L2Entry
                {
                    Key = key,
                    Value = value,
                    UpdatedAt = now,
                    ExpiresAt = now + _ttlMs
                };
                PruneL2Unsafe(now);
                _l2Dirty = true;

                if (persistImmediately)
                {
                    SaveL2ToDiskUnsafe();
                }
            }
        }

        public void EvictL1OnlyForTesting()
        {
            lock (_lock)
            {
                _l1Map.Clear();
                _l1List.Clear();
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _l1Map.Clear();
                _l1List.Clear();
                _l2Records.Clear();
                _l2Dirty = true;
                SaveL2ToDiskUnsafe();
            }
        }

        public int L1Count
        {
            get { lock (_lock) { return _l1Map.Count; } }
        }

        public int L2Count
        {
            get
            {
                long now = _nowFn();
                lock (_lock)
                {
                    PruneExpiredL2Unsafe(now);
                    return _l2Records.Count;
                }
            }
        }

        public void Flush()
        {
            lock (_lock)
            {
                if (_l2Dirty)
                {
                    SaveL2ToDiskUnsafe();
                }
            }
        }

        private void PromoteToL1Unsafe(string key, string value)
        {
            LinkedListNode<KeyValuePair<string, string>> existing;
            if (_l1Map.TryGetValue(key, out existing))
            {
                _l1List.Remove(existing);
                var updated = new LinkedListNode<KeyValuePair<string, string>>(new KeyValuePair<string, string>(key, value));
                _l1List.AddLast(updated);
                _l1Map[key] = updated;
                return;
            }

            if (_l1Map.Count >= _l1Max && _l1List.First != null)
            {
                var oldest = _l1List.First;
                _l1List.RemoveFirst();
                _l1Map.Remove(oldest.Value.Key);
            }

            var node = new LinkedListNode<KeyValuePair<string, string>>(new KeyValuePair<string, string>(key, value));
            _l1List.AddLast(node);
            _l1Map[key] = node;
        }

        private void PruneExpiredL2Unsafe(long now)
        {
            var expired = new List<string>();
            foreach (var kv in _l2Records)
            {
                if (kv.Value.ExpiresAt <= now)
                {
                    expired.Add(kv.Key);
                }
            }
            for (int i = 0; i < expired.Count; i++)
            {
                _l2Records.Remove(expired[i]);
                _l2Dirty = true;
            }
        }

        private void PruneL2Unsafe(long now)
        {
            PruneExpiredL2Unsafe(now);
            if (_l2Records.Count <= _l2Max) return;

            var list = new List<L2Entry>(_l2Records.Values);
            list.Sort(delegate(L2Entry a, L2Entry b) { return a.UpdatedAt.CompareTo(b.UpdatedAt); });
            int excess = _l2Records.Count - _l2Max;
            for (int i = 0; i < excess && i < list.Count; i++)
            {
                _l2Records.Remove(list[i].Key);
            }
        }

        private void LoadL2FromDisk()
        {
            if (string.IsNullOrEmpty(_l2FilePath) || !File.Exists(_l2FilePath)) return;
            try
            {
                string raw = File.ReadAllText(_l2FilePath, Encoding.UTF8);
                var root = JsonHelper.DeserializeObject(raw);
                if (root == null || !root.ContainsKey("entries")) return;
                var list = JsonHelper.AsList(root["entries"]);
                if (list == null) return;
                long now = _nowFn();
                for (int i = 0; i < list.Count; i++)
                {
                    var d = JsonHelper.AsDict(list[i]);
                    if (d == null) continue;
                    string k = JsonHelper.GetString(d, "k", null);
                    string v = JsonHelper.GetString(d, "v", null);
                    long exp = JsonHelper.GetLong(d, "exp", 0L);
                    long upd = JsonHelper.GetLong(d, "upd", now);
                    if (string.IsNullOrEmpty(k) || v == null || exp <= now) continue;
                    _l2Records[k] = new L2Entry { Key = k, Value = v, UpdatedAt = upd, ExpiresAt = exp };
                }
                PruneL2Unsafe(now);
            }
            catch
            {
            }
        }

        private void SaveL2ToDiskUnsafe()
        {
            if (string.IsNullOrEmpty(_l2FilePath)) return;
            try
            {
                var items = new List<object>(_l2Records.Count);
                foreach (var kv in _l2Records)
                {
                    var item = new Dictionary<string, object>(StringComparer.Ordinal);
                    item["k"] = kv.Value.Key;
                    item["v"] = kv.Value.Value;
                    item["upd"] = kv.Value.UpdatedAt;
                    item["exp"] = kv.Value.ExpiresAt;
                    items.Add(item);
                }
                var root = new Dictionary<string, object>(StringComparer.Ordinal);
                root["version"] = 1;
                root["entries"] = items;
                SettingsStore.WriteFileAtomically(_l2FilePath, JsonHelper.SerializeCompact(root));
                _l2Dirty = false;
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Flush();
        }
    }
}
