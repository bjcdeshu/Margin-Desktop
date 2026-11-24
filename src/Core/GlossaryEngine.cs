using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MarginDesktop.Core
{
    public sealed class ResolvedGlossaryMatchData
    {
        public GlossaryEntryData Entry { get; set; }
        public string Key { get; set; }
        public string Target { get; set; }
        public bool HasDomain { get; set; }
    }

    public sealed class GlossaryPromptVarsData
    {
        public List<ResolvedGlossaryMatchData> Matched { get; set; }
        public string ImtTerms { get; set; }
        public string ImtTermsWithDomain { get; set; }
        public string ImtTermsWithoutDomain { get; set; }
        public string KeepOriginalInstruction { get; set; }
        public string GlossaryMappingInstruction { get; set; }
        public string GlossaryInstruction { get; set; }
        public string Terms { get; set; }
    }

    public sealed class ProtectedGlossaryBatchData
    {
        public List<string> Texts { get; set; }
        public Dictionary<int, string> PlaceholderMap { get; set; }
    }

    public static class GlossaryEngine
    {
        private static readonly Regex ProtectedInlineTagRe = new Regex(
            @"<\/?m(?:\d+|-g\b|_term_\d+)[^>]*>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex RestoreGlossaryTagRe = new Regex(
            @"(?:[<＜]\s*m_term_(\d+)\s*\/?[>＞]|[<＜]\s*m-g\s+id\s*=\s*[""'“”]?(\d+)[""'“”]?\s*(?:\/[>＞]|[>＞]\s*[<＜]\s*\/\s*m-g\s*[>＞]))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string ResolveGlossaryTarget(GlossaryEntryData entry)
        {
            if (entry == null) return "";
            string trimmedV = (entry.V ?? "").Trim();
            return trimmedV.Length > 0 ? trimmedV : (entry.K ?? "").Trim();
        }

        public static List<GlossaryEntryData> ResolveEffectiveGlossary(DesktopSettingsData settings)
        {
            if (settings == null)
            {
                return new List<GlossaryEntryData>();
            }

            var enabledPackSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (settings.EnabledGlossaryPacks != null && settings.EnabledGlossaryPacks.Count > 0)
            {
                for (int i = 0; i < settings.EnabledGlossaryPacks.Count; i++)
                {
                    enabledPackSet.Add(settings.EnabledGlossaryPacks[i]);
                }
            }
            else if (settings.EnabledGlossaryPacks == null)
            {
                for (int i = 0; i < BuiltinCatalog.DefaultEnabledGlossaryPackIds.Length; i++)
                {
                    enabledPackSet.Add(BuiltinCatalog.DefaultEnabledGlossaryPackIds[i]);
                }
            }

            var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var activeUser = new List<GlossaryEntryData>();

            if (settings.Glossary != null)
            {
                for (int i = 0; i < settings.Glossary.Count; i++)
                {
                    var rawEntry = settings.Glossary[i];
                    if (rawEntry == null || string.IsNullOrWhiteSpace(rawEntry.K)) continue;
                    string overrideKey = MakeOverrideKey(rawEntry.K, rawEntry.Domain);
                    claimed.Add(overrideKey);
                    if (!rawEntry.Enabled) continue;
                    activeUser.Add(rawEntry);
                }
            }

            var packs = BuiltinCatalog.GetBuiltinGlossaryPacks();
            for (int p = 0; p < packs.Count; p++)
            {
                var pack = packs[p];
                if (!enabledPackSet.Contains(pack.Id)) continue;
                for (int e = 0; e < pack.Entries.Count; e++)
                {
                    var entry = pack.Entries[e];
                    if (!entry.Enabled) continue;
                    string overrideKey = MakeOverrideKey(entry.K, entry.Domain);
                    if (claimed.Contains(overrideKey)) continue;
                    claimed.Add(overrideKey);
                    activeUser.Add(entry);
                }
            }

            return activeUser;
        }

        private static string MakeOverrideKey(string k, string domain)
        {
            return (k ?? "").Trim().ToLowerInvariant() + "@@" + (domain ?? "").Trim().ToLowerInvariant();
        }

        public static bool IsGlossaryEntryApplicable(GlossaryEntryData entry, string domainOrUrl)
        {
            if (entry == null || !entry.Enabled) return false;
            string key = (entry.K ?? "").Trim();
            if (key.Length == 0) return false;

            string domainPattern = (entry.Domain ?? "").Trim();
            if (domainPattern.Length == 0) return true;

            string rawTarget = (domainOrUrl ?? "").Trim();
            if (rawTarget.Length == 0) return false;

            return MatchesDomainGlob(rawTarget, domainPattern);
        }

        public static bool MatchesDomainGlob(string targetUrlOrDomain, string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern)) return true;
            if (string.IsNullOrWhiteSpace(targetUrlOrDomain)) return false;

            string host = ExtractHostOrLower(targetUrlOrDomain);
            string pat = pattern.Trim().ToLowerInvariant();
            if (pat == "*") return true;
            if (pat.StartsWith("*.", StringComparison.Ordinal))
            {
                string suffix = pat.Substring(2);
                return host == suffix || host.EndsWith("." + suffix, StringComparison.Ordinal);
            }
            if (pat.Contains("*") || pat.Contains("/"))
            {
                string normUrl = (targetUrlOrDomain.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                  targetUrlOrDomain.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    ? targetUrlOrDomain
                    : ("https://" + targetUrlOrDomain.TrimStart('/') + "/");
                string regexText = "^" + Regex.Escape(pattern.Trim()).Replace(@"\*", ".*") + "$";
                return Regex.IsMatch(normUrl, regexText, RegexOptions.IgnoreCase);
            }
            return host == pat || host.EndsWith("." + pat, StringComparison.Ordinal);
        }

        private static string ExtractHostOrLower(string raw)
        {
            string s = raw.Trim();
            Uri uri;
            string norm = (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                ? s
                : ("https://" + s);
            if (Uri.TryCreate(norm, UriKind.Absolute, out uri) && !string.IsNullOrEmpty(uri.Host))
            {
                return uri.Host.ToLowerInvariant();
            }
            return s.ToLowerInvariant();
        }

        private static bool IsAsciiWordChar(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_';
        }

        private static Regex BuildTermRegex(string key, bool caseSensitive)
        {
            string escaped = Regex.Escape(key);
            string prefix = (key.Length > 0 && IsAsciiWordChar(key[0])) ? "(?<![A-Za-z0-9_])" : "";
            string suffix = (key.Length > 0 && IsAsciiWordChar(key[key.Length - 1])) ? "(?![A-Za-z0-9_])" : "";
            RegexOptions opts = caseSensitive ? RegexOptions.CultureInvariant : (RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return new Regex(prefix + escaped + suffix, opts);
        }

        private sealed class CompiledItem
        {
            public GlossaryEntryData Entry;
            public string Key;
            public string Target;
            public bool HasDomain;
            public Regex Pattern;
            public int Order;
        }

        private sealed class SpanMatch
        {
            public int Start;
            public int End;
            public CompiledItem Item;
        }

        private static List<CompiledItem> CompileGlossary(IList<GlossaryEntryData> glossary, string domainOrUrl)
        {
            var items = new List<CompiledItem>();
            if (glossary == null || glossary.Count == 0) return items;

            for (int i = 0; i < glossary.Count; i++)
            {
                var entry = glossary[i];
                if (!IsGlossaryEntryApplicable(entry, domainOrUrl)) continue;
                string key = entry.K.Trim();
                items.Add(new CompiledItem
                {
                    Entry = entry,
                    Key = key,
                    Target = ResolveGlossaryTarget(entry),
                    HasDomain = !string.IsNullOrWhiteSpace(entry.Domain),
                    Pattern = BuildTermRegex(key, entry.CaseSensitive),
                    Order = i
                });
            }

            items.Sort(delegate(CompiledItem a, CompiledItem b)
            {
                int lenDiff = b.Key.Length - a.Key.Length;
                return lenDiff != 0 ? lenDiff : (a.Order - b.Order);
            });

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var deduped = new List<CompiledItem>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                string dk = it.Entry.CaseSensitive ? ("cs:" + it.Key) : ("ci:" + it.Key.ToLowerInvariant());
                if (seen.Add(dk))
                {
                    deduped.Add(it);
                }
            }
            return deduped;
        }

        private static List<SpanMatch> FindNonOverlappingMatches(string text, List<CompiledItem> compiled)
        {
            var matches = new List<SpanMatch>();
            if (string.IsNullOrEmpty(text) || compiled.Count == 0) return matches;

            var claimed = new bool[text.Length];
            var tagMatches = ProtectedInlineTagRe.Matches(text);
            for (int t = 0; t < tagMatches.Count; t++)
            {
                Match tm = tagMatches[t];
                for (int k = tm.Index; k < tm.Index + tm.Length && k < claimed.Length; k++)
                {
                    claimed[k] = true;
                }
            }

            for (int c = 0; c < compiled.Count; c++)
            {
                var item = compiled[c];
                var ms = item.Pattern.Matches(text);
                for (int mIdx = 0; mIdx < ms.Count; mIdx++)
                {
                    Match m = ms[mIdx];
                    int start = m.Index;
                    int end = start + m.Length;
                    if (end <= start) continue;

                    bool overlaps = false;
                    for (int k = start; k < end; k++)
                    {
                        if (claimed[k])
                        {
                            overlaps = true;
                            break;
                        }
                    }
                    if (!overlaps)
                    {
                        for (int k = start; k < end; k++) claimed[k] = true;
                        matches.Add(new SpanMatch { Start = start, End = end, Item = item });
                    }
                }
            }

            matches.Sort(delegate(SpanMatch a, SpanMatch b) { return a.Start - b.Start; });
            return matches;
        }

        public static List<ResolvedGlossaryMatchData> MatchGlossaryEntries(
            IList<string> texts,
            IList<GlossaryEntryData> glossary,
            string domainOrUrl = null)
        {
            var result = new List<ResolvedGlossaryMatchData>();
            if (texts == null || texts.Count == 0 || glossary == null || glossary.Count == 0)
            {
                return result;
            }
            var compiled = CompileGlossary(glossary, domainOrUrl);
            if (compiled.Count == 0) return result;

            var matchedSet = new HashSet<CompiledItem>();
            for (int i = 0; i < texts.Count; i++)
            {
                var spans = FindNonOverlappingMatches(texts[i], compiled);
                for (int s = 0; s < spans.Count; s++)
                {
                    matchedSet.Add(spans[s].Item);
                }
            }

            for (int i = 0; i < compiled.Count; i++)
            {
                var it = compiled[i];
                if (matchedSet.Contains(it))
                {
                    result.Add(new ResolvedGlossaryMatchData
                    {
                        Entry = it.Entry,
                        Key = it.Key,
                        Target = it.Target,
                        HasDomain = it.HasDomain
                    });
                }
            }
            return result;
        }

        public static string FormatGlossaryListForPrompt(IList<ResolvedGlossaryMatchData> matches)
        {
            if (matches == null || matches.Count == 0) return "";
            var parts = new string[matches.Count];
            for (int i = 0; i < matches.Count; i++)
            {
                parts[i] = string.Format("'{0}': '{1}'", matches[i].Key, matches[i].Target);
            }
            return string.Join(", ", parts);
        }

        public static GlossaryPromptVarsData BuildGlossaryPromptVars(
            IList<string> texts,
            IList<GlossaryEntryData> glossary,
            string domainOrUrl = null)
        {
            var matched = MatchGlossaryEntries(texts, glossary, domainOrUrl);
            var withDomain = new List<ResolvedGlossaryMatchData>();
            var withoutDomain = new List<ResolvedGlossaryMatchData>();
            var keepOrig = new List<string>();
            var mapped = new List<string>();

            for (int i = 0; i < matched.Count; i++)
            {
                var m = matched[i];
                if (m.HasDomain) withDomain.Add(m);
                else withoutDomain.Add(m);

                if (string.IsNullOrWhiteSpace(m.Entry.V))
                {
                    keepOrig.Add(m.Key);
                }
                else
                {
                    mapped.Add(m.Key + " => " + m.Target);
                }
            }

            string keepOriginalInstruction = keepOrig.Count > 0
                ? "Keep-Original Terms (preserve exact source spelling, do NOT translate): " + string.Join(", ", keepOrig.ToArray())
                : "";
            string glossaryMappingInstruction = mapped.Count > 0
                ? "Required Term Mappings (use exact target translation): " + string.Join("; ", mapped.ToArray())
                : "";

            string combined;
            if (keepOriginalInstruction.Length > 0 && glossaryMappingInstruction.Length > 0)
            {
                combined = keepOriginalInstruction + "\n" + glossaryMappingInstruction;
            }
            else
            {
                combined = keepOriginalInstruction.Length > 0 ? keepOriginalInstruction : glossaryMappingInstruction;
            }

            return new GlossaryPromptVarsData
            {
                Matched = matched,
                ImtTerms = FormatGlossaryListForPrompt(matched),
                ImtTermsWithDomain = FormatGlossaryListForPrompt(withDomain),
                ImtTermsWithoutDomain = FormatGlossaryListForPrompt(withoutDomain),
                KeepOriginalInstruction = keepOriginalInstruction,
                GlossaryMappingInstruction = glossaryMappingInstruction,
                GlossaryInstruction = combined,
                Terms = combined
            };
        }

        public static string ComputeMatchedGlossarySignature(
            IList<string> texts,
            IList<GlossaryEntryData> glossary,
            string domainOrUrl = null)
        {
            var matched = MatchGlossaryEntries(texts, glossary, domainOrUrl);
            if (matched.Count == 0) return "g0";

            var canonical = new List<ResolvedGlossaryMatchData>(matched);
            canonical.Sort(delegate(ResolvedGlossaryMatchData a, ResolvedGlossaryMatchData b)
            {
                int lc = string.Compare(a.Key.ToLowerInvariant(), b.Key.ToLowerInvariant(), StringComparison.Ordinal);
                if (lc != 0) return lc;
                int kc = string.Compare(a.Key, b.Key, StringComparison.Ordinal);
                if (kc != 0) return kc;
                return string.Compare(a.Target, b.Target, StringComparison.Ordinal);
            });

            uint h1 = 2166136261u;
            uint h2 = 2166136261u ^ 0x9e3779b9u;
            for (int i = 0; i < canonical.Count; i++)
            {
                var item = canonical[i];
                string token = item.Key + "\0" + item.Target + "\0" + (item.Entry.CaseSensitive ? "1" : "0") + "\u0001";
                for (int k = 0; k < token.Length; k++)
                {
                    uint ch = token[k];
                    h1 ^= ch;
                    h1 = unchecked(h1 * 16777619u);
                    h2 ^= ch;
                    h2 = unchecked(h2 * 1099511627u);
                }
            }
            return string.Format(CultureInfo.InvariantCulture, "g{0:x8}{1:x8}_{2}", h1, h2, canonical.Count);
        }

        public static ProtectedGlossaryBatchData ProtectGlossaryTokens(
            IList<string> texts,
            IList<GlossaryEntryData> glossary,
            string domainOrUrl = null)
        {
            var map = new Dictionary<int, string>();
            if (texts == null || texts.Count == 0)
            {
                return new ProtectedGlossaryBatchData { Texts = new List<string>(), PlaceholderMap = map };
            }
            var compiled = CompileGlossary(glossary, domainOrUrl);
            if (compiled.Count == 0)
            {
                return new ProtectedGlossaryBatchData { Texts = new List<string>(texts), PlaceholderMap = map };
            }

            var targetToId = new Dictionary<string, int>(StringComparer.Ordinal);
            int nextId = 0;
            var protectedTexts = new List<string>(texts.Count);

            for (int t = 0; t < texts.Count; t++)
            {
                string text = texts[t] ?? "";
                var spans = FindNonOverlappingMatches(text, compiled);
                if (spans.Count == 0)
                {
                    protectedTexts.Add(text);
                    continue;
                }

                var sb = new StringBuilder(text.Length + spans.Count * 12);
                int cursor = 0;
                for (int s = 0; s < spans.Count; s++)
                {
                    var span = spans[s];
                    if (span.Start > cursor)
                    {
                        sb.Append(text, cursor, span.Start - cursor);
                    }
                    int id;
                    if (!targetToId.TryGetValue(span.Item.Target, out id))
                    {
                        id = nextId++;
                        targetToId[span.Item.Target] = id;
                        map[id] = span.Item.Target;
                    }
                    sb.Append("<m-g id=\"").Append(id.ToString(CultureInfo.InvariantCulture)).Append("\"/>");
                    cursor = span.End;
                }
                if (cursor < text.Length)
                {
                    sb.Append(text, cursor, text.Length - cursor);
                }
                protectedTexts.Add(sb.ToString());
            }

            return new ProtectedGlossaryBatchData
            {
                Texts = protectedTexts,
                PlaceholderMap = map
            };
        }

        public static string RestoreGlossaryTokens(string translatedText, Dictionary<int, string> placeholderMap)
        {
            if (string.IsNullOrEmpty(translatedText) || placeholderMap == null || placeholderMap.Count == 0)
            {
                return translatedText ?? "";
            }
            return RestoreGlossaryTagRe.Replace(translatedText, delegate(Match m)
            {
                string rawId = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                int id;
                string replacement;
                if (int.TryParse(rawId, NumberStyles.Integer, CultureInfo.InvariantCulture, out id) &&
                    placeholderMap.TryGetValue(id, out replacement))
                {
                    return replacement;
                }
                return m.Value;
            });
        }

        public static List<GlossaryEntryData> ParseGlossaryBulkText(string text)
        {
            var deduped = new Dictionary<string, GlossaryEntryData>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            if (string.IsNullOrWhiteSpace(text))
            {
                return new List<GlossaryEntryData>();
            }

            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    continue;
                }

                string k;
                string v;
                int arrowIdx = trimmed.IndexOf("=>", StringComparison.Ordinal);
                if (arrowIdx >= 0)
                {
                    k = trimmed.Substring(0, arrowIdx).Trim();
                    v = trimmed.Substring(arrowIdx + 2).Trim();
                }
                else
                {
                    int eqIdx = trimmed.IndexOf('=');
                    if (eqIdx >= 0)
                    {
                        k = trimmed.Substring(0, eqIdx).Trim();
                        v = trimmed.Substring(eqIdx + 1).Trim();
                    }
                    else
                    {
                        k = trimmed;
                        v = "";
                    }
                }
                if (k.Length == 0) continue;

                string domain = null;
                Match domMatch = Regex.Match(v.Length > 0 ? v : k, @"^(.*?)\s+@([*A-Za-z0-9.-]+)$");
                if (domMatch.Success)
                {
                    if (v.Length > 0)
                    {
                        v = domMatch.Groups[1].Value.Trim();
                    }
                    else
                    {
                        k = domMatch.Groups[1].Value.Trim();
                    }
                    domain = domMatch.Groups[2].Value.Trim();
                }
                if (k.Length == 0) continue;

                string dk = k.ToLowerInvariant() + "@@" + (domain ?? "").ToLowerInvariant();
                if (!deduped.ContainsKey(dk)) order.Add(dk);
                deduped[dk] = new GlossaryEntryData { K = k, V = v, Domain = domain, Enabled = true };
            }

            var outList = new List<GlossaryEntryData>(order.Count);
            for (int i = 0; i < order.Count; i++) outList.Add(deduped[order[i]]);
            return outList;
        }
    }
}
