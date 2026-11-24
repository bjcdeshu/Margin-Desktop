using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MarginDesktop.Core
{
    public sealed class EncodedPromptResult
    {
        public string CodecId { get; set; }
        public string SystemPrompt { get; set; }
        public string UserPrompt { get; set; }
        public bool IsDirectMarkdown { get; set; }
    }

    public sealed class StreamingTextTracker
    {
        private readonly string _codecId;
        private readonly bool _isDirectMarkdown;
        private readonly string _separatorToken;
        private readonly StringBuilder _rawBuffer;
        private string _lastCleanText;

        public StreamingTextTracker(string codecId, bool isDirectMarkdown, string separatorToken = "%%")
        {
            _codecId = codecId ?? "yaml";
            _isDirectMarkdown = isDirectMarkdown;
            _separatorToken = string.IsNullOrWhiteSpace(separatorToken) ? "%%" : separatorToken.Trim();
            _rawBuffer = new StringBuilder(512);
            _lastCleanText = "";
        }

        public string PushRawDelta(string rawDelta, out string incrementalDelta)
        {
            incrementalDelta = "";
            if (string.IsNullOrEmpty(rawDelta))
            {
                return _lastCleanText;
            }
            _rawBuffer.Append(rawDelta);

            string visible = PromptEngine.ExtractStreamableVisibleText(_rawBuffer.ToString());
            if (string.IsNullOrEmpty(visible))
            {
                return _lastCleanText;
            }

            string currentClean;
            if (string.Equals(_codecId, "direct-plain", StringComparison.OrdinalIgnoreCase))
            {
                string trimmedVis = visible.TrimStart();
                if (trimmedVis.StartsWith("<yaml", StringComparison.OrdinalIgnoreCase))
                {
                    currentClean = PromptEngine.ExtractStreamingYamlSingleTrans(visible);
                }
                else if (trimmedVis.StartsWith("[{", StringComparison.Ordinal))
                {
                    currentClean = PromptEngine.ExtractStreamingJsonSingleTrans(visible);
                }
                else if (trimmedVis.Length > 0 && trimmedVis.Length < 5 && "<yaml".StartsWith(trimmedVis, StringComparison.OrdinalIgnoreCase))
                {
                    return _lastCleanText;
                }
                else
                {
                    currentClean = trimmedVis;
                }
            }
            else if (_isDirectMarkdown)
            {
                currentClean = visible.TrimStart();
            }
            else if (string.Equals(_codecId, "yaml", StringComparison.OrdinalIgnoreCase))
            {
                currentClean = PromptEngine.ExtractStreamingYamlSingleTrans(visible);
            }
            else if (string.Equals(_codecId, "json-batch", StringComparison.OrdinalIgnoreCase))
            {
                currentClean = PromptEngine.ExtractStreamingJsonSingleTrans(visible);
            }
            else
            {
                currentClean = PromptEngine.CleanPartialDelimiterTrans(visible, _separatorToken);
            }

            if (string.IsNullOrEmpty(currentClean) || currentClean == _lastCleanText)
            {
                return _lastCleanText;
            }

            if (currentClean.StartsWith(_lastCleanText, StringComparison.Ordinal))
            {
                incrementalDelta = currentClean.Substring(_lastCleanText.Length);
            }
            else
            {
                incrementalDelta = currentClean;
            }
            _lastCleanText = currentClean;
            return _lastCleanText;
        }

        public string RawBuffer
        {
            get { return _rawBuffer.ToString(); }
        }
    }

    public static class PromptEngine
    {
        public const string DefaultJsonBatchSystemPrompt =
            "You are Margin, a senior bilingual editor translating into {{to}} with accuracy, idiomatic rhythm, and authentic register (\"信达雅\").\n" +
            "1. Idiomatic Prose: Restructure long clauses, nested modifiers, and passive constructions into clean, natural, rhythmic {{to}} prose with zero translationese.\n" +
            "2. Domain & Register: Match tone and terminology to any provided Document Title, Context Summary, and Style Guide.\n" +
            "3. Markup & Token Integrity: Preserve inline <m0>...</m0> HTML tags, <m-g id=\"N\"/> and <m_term_N> placeholders, @handles, #hashtags, URLs, Markdown formatting, and code/CLI identifiers verbatim.\n" +
            "4. Glossary Obedience: Strictly obey any provided Keep-Original terms and Required Term Mappings.\n" +
            "5. JSON Contract: Respond ONLY with a valid JSON array of objects `[{\"id\":1,\"trans\":\"...\"}]` with no commentary or extra fields.";

        private static readonly Regex PlaceholderRe = new Regex(@"\{\{\s*([A-Za-z0-9_.-]+)\s*\}\}", RegexOptions.Compiled);
        private static readonly Regex CompleteThinkBlockRe = new Regex(@"<think\b[^>]*>[\s\S]*?<\/think>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex OpenThinkBlockRe = new Regex(@"<think\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex NeedsYamlQuoteRe = new Regex(
            @"(?:^\s|\s$|\n|:[ \t]|:$|[ \t]#|^[-?:,\[\]{}#&*!|>'""%@`]|^(?:true|false|null|yes|no|on|off|~|[-+]?\d+(?:\.\d+)?)$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly HashSet<string> PrunableVars = new HashSet<string>(StringComparer.Ordinal)
        {
            "title", "summary", "prevContext", "prev_context", "threadContext", "thread_context",
            "styleGuide", "style_guide", "domain", "url", "terms",
            "keepOriginalInstruction", "glossaryMappingInstruction", "glossaryInstruction"
        };

        public static string StripThinkingBlocks(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string withoutComplete = CompleteThinkBlockRe.Replace(raw, "");
            if (OpenThinkBlockRe.IsMatch(withoutComplete) &&
                !Regex.IsMatch(withoutComplete, @"<\/think>", RegexOptions.IgnoreCase))
            {
                return Regex.Replace(withoutComplete, @"<think\b[^>]*>[\s\S]*$", "", RegexOptions.IgnoreCase).Trim();
            }
            return withoutComplete.Trim();
        }

        public static string ExtractStreamableVisibleText(string rawBuffer)
        {
            if (string.IsNullOrEmpty(rawBuffer)) return "";
            string cleaned = CompleteThinkBlockRe.Replace(rawBuffer, "");
            Match openMatch = OpenThinkBlockRe.Match(cleaned);
            if (openMatch.Success)
            {
                return cleaned.Substring(0, openMatch.Index);
            }
            return cleaned;
        }

        public static string InterpolateTemplate(string template, Dictionary<string, string> vars)
        {
            if (string.IsNullOrEmpty(template)) return "";
            return PlaceholderRe.Replace(template, delegate(Match m)
            {
                string key = m.Groups[1].Value;
                string val;
                if (vars != null && vars.TryGetValue(key, out val))
                {
                    return val ?? "";
                }
                return "";
            });
        }

        public static EncodedPromptResult BuildPrompt(
            string scene,
            string action,
            string fromLang,
            string toLang,
            string sourceText,
            AssistantConfigData assistant,
            IList<GlossaryEntryData> glossary,
            string domainOrTitle = null)
        {
            string normAction = string.IsNullOrWhiteSpace(action) ? "translate" : action.Trim().ToLowerInvariant();
            string toName = BuiltinCatalog.GetEnglishLanguageName(toLang);
            string fromName = (string.IsNullOrWhiteSpace(fromLang) || string.Equals(fromLang, "auto", StringComparison.OrdinalIgnoreCase))
                ? "Auto Detect"
                : BuiltinCatalog.GetEnglishLanguageName(fromLang);

            var glossaryVars = GlossaryEngine.BuildGlossaryPromptVars(
                new string[] { sourceText ?? "" },
                glossary,
                domainOrTitle);

            // Explain & Summarize actions use direct clean Markdown streaming
            if (normAction == "explain")
            {
                string gBlock = glossaryVars.GlossaryInstruction.Length > 0
                    ? ("\n\n" + glossaryVars.GlossaryInstruction)
                    : "";
                return new EncodedPromptResult
                {
                    CodecId = "markdown",
                    IsDirectMarkdown = true,
                    SystemPrompt = string.Format(
                        "You are Margin Desktop, a concise technical and editorial reading assistant. Explain the user-selected passage clearly in {0} using structured Markdown (key meaning, terminology/nuance, and concise takeaway). Keep technical identifiers verbatim.{1}",
                        toName, gBlock),
                    UserPrompt = sourceText ?? ""
                };
            }

            if (normAction == "summarize")
            {
                string gBlock = glossaryVars.GlossaryInstruction.Length > 0
                    ? ("\n\n" + glossaryVars.GlossaryInstruction)
                    : "";
                return new EncodedPromptResult
                {
                    CodecId = "markdown",
                    IsDirectMarkdown = true,
                    SystemPrompt = string.Format(
                        "You are Margin Desktop, a crisp editorial summarizer. Summarize the core points of the passage in {0} using concise bullet points with zero filler.{1}",
                        toName, gBlock),
                    UserPrompt = sourceText ?? ""
                };
            }

            // Optimization A: Zero-wrapper DirectPlain Codec for Single-Item Desktop Translation!
            // Bypasses builtin-yaml (and its `thinking:` essay field!) / json-batch / delimiter wrappers on desktop single-item scenes
            // unless the user explicitly configured a custom non-builtin assistant.
            if (IsSingleItemDesktopDirectScene(scene) && IsBuiltinOrEmptyAssistant(assistant))
            {
                string gBlock = glossaryVars.GlossaryInstruction.Length > 0
                    ? ("\n\n" + glossaryVars.GlossaryInstruction)
                    : "";
                bool isInput = string.Equals(scene, "input", StringComparison.OrdinalIgnoreCase) || normAction == "input";
                string directSys = isInput
                    ? string.Format(
                        "You are Margin Desktop Input Translator. Rewrite and translate the user's draft into concise, natural, idiomatic, native-speaker {0} ready to send directly in chat or email. Preserve @mentions, #hashtags, URLs, Markdown, and inline code/identifiers verbatim. Output ONLY the translated text itself — NO explanations, NO quotes, NO YAML/JSON/XML tags, and NO introductory text.{1}",
                        toName, gBlock)
                    : string.Format(
                        "You are Margin Desktop, a senior bilingual translator rendering text into accurate, natural, idiomatic {0} (\"信达雅\") with zero translationese. Preserve Markdown structure, line breaks, code/CLI identifiers, numbers, URLs, and inline tags verbatim. Output ONLY the translated text itself — NO explanations, NO dictionary notes, NO YAML/JSON/XML wrappers, and NO surrounding code fences.{1}",
                        toName, gBlock);

                return new EncodedPromptResult
                {
                    CodecId = "direct-plain",
                    IsDirectMarkdown = true,
                    SystemPrompt = directSys,
                    UserPrompt = sourceText ?? ""
                };
            }

            string codecId = assistant != null && !string.IsNullOrWhiteSpace(assistant.Codec)
                ? assistant.Codec.Trim().ToLowerInvariant()
                : "json-batch";

            var vars = BuildExpandedVariables(fromName, toName, sourceText ?? "", assistant, glossaryVars, domainOrTitle);

            if (codecId == "yaml")
            {
                string itemTpl = (assistant != null && assistant.Env != null && assistant.Env.ContainsKey("imt_yaml_item"))
                    ? assistant.Env["imt_yaml_item"]
                    : "- id: {{id}}\n  src: |-\n    {{text}}";
                vars["yaml"] = FormatYamlItemRow(itemTpl, 1, sourceText ?? "");

                var effAst = assistant ?? BuiltinCatalog.CreateBuiltinAssistants()["builtin-yaml"];
                string userTpl = SelectSceneTemplate(effAst, scene, normAction);
                return new EncodedPromptResult
                {
                    CodecId = "yaml",
                    IsDirectMarkdown = false,
                    SystemPrompt = InterpolateTemplate(effAst.SystemPrompt, vars).Trim(),
                    UserPrompt = InterpolateTemplate(userTpl, vars).Trim()
                };
            }

            if (codecId == "delimiter")
            {
                vars["text"] = sourceText ?? "";
                var effAst = assistant ?? BuiltinCatalog.CreateBuiltinAssistants()["builtin-delimiter"];
                string userTpl = SelectSceneTemplate(effAst, scene, normAction);
                return new EncodedPromptResult
                {
                    CodecId = "delimiter",
                    IsDirectMarkdown = false,
                    SystemPrompt = InterpolateTemplate(effAst.SystemPrompt, vars).Trim(),
                    UserPrompt = InterpolateTemplate(userTpl, vars).Trim()
                };
            }

            // Default: json-batch
            var itemObj = new Dictionary<string, object>(StringComparer.Ordinal);
            itemObj["id"] = 1;
            itemObj["text"] = sourceText ?? "";
            string jsonPayload = JsonHelper.SerializeCompact(new object[] { itemObj });
            vars["json"] = jsonPayload;
            vars["text"] = jsonPayload;

            string sysPrompt;
            string usrPrompt;
            if (assistant != null && (!string.IsNullOrWhiteSpace(assistant.SystemPrompt) || !string.IsNullOrWhiteSpace(assistant.Prompt)))
            {
                sysPrompt = InterpolateTemplate(assistant.SystemPrompt, vars).Trim();
                string tpl = SelectSceneTemplate(assistant, scene, normAction);
                usrPrompt = InterpolateTemplate(tpl, vars).Trim();
                if (usrPrompt.IndexOf(sourceText ?? "", StringComparison.Ordinal) < 0)
                {
                    usrPrompt = (usrPrompt.Length > 0 ? (usrPrompt + "\n") : "") + jsonPayload;
                }
            }
            else
            {
                sysPrompt = InterpolateTemplate(DefaultJsonBatchSystemPrompt, vars);
                if (string.Equals(scene, "input", StringComparison.OrdinalIgnoreCase) || normAction == "input")
                {
                    sysPrompt += string.Format("\nScene Hint (Outbound Input): Rewrite and translate into concise, idiomatic, native-speaker {0} ready to post or send directly, preserving @mentions, #hashtags, URLs, Markdown, and inline code verbatim.", toName);
                }
                else if (string.Equals(scene, "selection", StringComparison.OrdinalIgnoreCase))
                {
                    sysPrompt += string.Format("\nScene Hint (Selection): Render the selected phrase or passage into crisp, contextually accurate {0} without dictionary notes or explanations.", toName);
                }
                usrPrompt = (glossaryVars.GlossaryInstruction.Length > 0 ? (glossaryVars.GlossaryInstruction + "\n") : "") +
                            string.Format("Translate into {0}:\n{1}", toName, jsonPayload);
            }

            return new EncodedPromptResult
            {
                CodecId = "json-batch",
                IsDirectMarkdown = false,
                SystemPrompt = sysPrompt,
                UserPrompt = usrPrompt
            };
        }

        public static EncodedPromptResult BuildVisionPrompt(
            string fromLang,
            string toLang,
            IList<GlossaryEntryData> glossary)
        {
            string toName = BuiltinCatalog.GetEnglishLanguageName(toLang);
            string fromClause = (string.IsNullOrWhiteSpace(fromLang) || string.Equals(fromLang, "auto", StringComparison.OrdinalIgnoreCase))
                ? "any source language"
                : BuiltinCatalog.GetEnglishLanguageName(fromLang);

            var applicable = new List<ResolvedGlossaryMatchData>();
            if (glossary != null)
            {
                for (int i = 0; i < glossary.Count && applicable.Count < 40; i++)
                {
                    var g = glossary[i];
                    if (GlossaryEngine.IsGlossaryEntryApplicable(g, null))
                    {
                        applicable.Add(new ResolvedGlossaryMatchData
                        {
                            Entry = g,
                            Key = g.K.Trim(),
                            Target = GlossaryEngine.ResolveGlossaryTarget(g),
                            HasDomain = !string.IsNullOrWhiteSpace(g.Domain)
                        });
                    }
                }
            }

            string gList = GlossaryEngine.FormatGlossaryListForPrompt(applicable);
            string gLine = gList.Length > 0 ? ("\nRequired Glossary (preserve exact target terms): " + gList) : "";

            return new EncodedPromptResult
            {
                CodecId = "markdown",
                IsDirectMarkdown = true,
                SystemPrompt = string.Format(
                    "You are Margin Desktop Vision, a precision visual document, UI, PDF, and manga translator. " +
                    "Accurately read every visible text block, formula, table, or speech bubble in the image and translate from {0} into natural, idiomatic {1}. " +
                    "Preserve code identifiers, numbers, and layout hierarchy cleanly in readable Markdown. Output ONLY the translated text without meta-commentary.",
                    fromClause, toName),
                UserPrompt = string.Format("Read and translate all visible text in this image into {0}.{1}", toName, gLine)
            };
        }

        private static string SelectSceneTemplate(AssistantConfigData ast, string scene, string normAction)
        {
            if ((string.Equals(scene, "input", StringComparison.OrdinalIgnoreCase) || normAction == "input") &&
                !string.IsNullOrWhiteSpace(ast.InputPrompt))
            {
                return ast.InputPrompt;
            }
            if (string.Equals(scene, "selection", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(ast.SelectionPrompt))
            {
                return ast.SelectionPrompt;
            }
            return ast.Prompt ?? "";
        }

        private static Dictionary<string, string> BuildExpandedVariables(
            string fromName,
            string toName,
            string sourceText,
            AssistantConfigData assistant,
            GlossaryPromptVarsData glossaryVars,
            string title)
        {
            var vars = new Dictionary<string, string>(StringComparer.Ordinal);
            vars["from"] = fromName;
            vars["from_lang"] = fromName;
            vars["to"] = toName;
            vars["to_lang"] = toName;
            vars["content_type"] = "text";
            vars["title"] = (title ?? "").Trim();
            vars["imt_title"] = (title ?? "").Trim();
            vars["summary"] = "";
            vars["imt_summary"] = "";
            vars["prevContext"] = "";
            vars["threadContext"] = "";
            vars["styleGuide"] = "";
            vars["imt_terms"] = glossaryVars.ImtTerms;
            vars["imt_terms_with_domain"] = glossaryVars.ImtTermsWithDomain;
            vars["imt_terms_without_domain"] = glossaryVars.ImtTermsWithoutDomain;
            vars["keepOriginalInstruction"] = glossaryVars.KeepOriginalInstruction;
            vars["glossaryMappingInstruction"] = glossaryVars.GlossaryMappingInstruction;
            vars["glossaryInstruction"] = glossaryVars.GlossaryInstruction;
            vars["terms"] = glossaryVars.Terms;
            vars["text"] = sourceText;

            var effectiveEnv = new Dictionary<string, string>(StringComparer.Ordinal);
            effectiveEnv["title_prompt"] = "Document Title: {{imt_title}}\n";
            effectiveEnv["summary_prompt"] = "Context Summary: {{imt_summary}}\n";
            effectiveEnv["thread_prompt"] = "Thread / Post Topic: {{threadContext}}\n";
            effectiveEnv["context_window_prompt"] = "Preceding Context: {{prevContext}}\n";
            effectiveEnv["style_prompt"] = "Style Guide: {{styleGuide}}\n";
            effectiveEnv["glossary_prompt"] = "{{glossaryInstruction}}\n";
            effectiveEnv["terms_prompt"] = "Required Glossary: {{imt_terms}}\n";

            if (assistant != null && assistant.Env != null)
            {
                foreach (var kv in assistant.Env)
                {
                    if (kv.Key != "imt_yaml_item" && kv.Key != "imt_subtitle_yaml_item")
                    {
                        effectiveEnv[kv.Key] = kv.Value ?? "";
                    }
                }
            }

            foreach (var kv in effectiveEnv)
            {
                string tpl = kv.Value ?? "";
                var matches = PlaceholderRe.Matches(tpl);
                bool hasPrunable = false;
                bool anyNonEmpty = false;
                for (int i = 0; i < matches.Count; i++)
                {
                    string refName = matches[i].Groups[1].Value;
                    if (refName.StartsWith("imt_", StringComparison.Ordinal) || PrunableVars.Contains(refName))
                    {
                        hasPrunable = true;
                        string vVal;
                        if (vars.TryGetValue(refName, out vVal) && !string.IsNullOrWhiteSpace(vVal))
                        {
                            anyNonEmpty = true;
                        }
                    }
                }
                if (hasPrunable && !anyNonEmpty)
                {
                    vars[kv.Key] = "";
                }
                else
                {
                    vars[kv.Key] = InterpolateTemplate(tpl, vars);
                }
            }

            return vars;
        }

        public static string FormatYamlItemRow(string itemTemplate, int id, string rawText)
        {
            string normalizedText = (rawText ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            string pre = itemTemplate.Replace("{{id}}", id.ToString(CultureInfo.InvariantCulture));
            Match blockMatch = Regex.Match(pre, @":\s*[|>][-+]?\d*[ \t]*\r?\n([ \t]*)\{\{\s*(?:yaml_)?text\s*\}\}", RegexOptions.Multiline);
            if (blockMatch.Success)
            {
                string indent = blockMatch.Groups[1].Value;
                if (indent.Length == 0) indent = "    ";
                string[] lines = normalizedText.Split('\n');
                var sb = new StringBuilder(normalizedText.Length + lines.Length * 4);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (i > 0) sb.Append('\n');
                    if (i == 0)
                    {
                        if (blockMatch.Groups[1].Value.Length == 0) sb.Append(indent);
                        sb.Append(lines[i]);
                    }
                    else if (lines[i].Length > 0)
                    {
                        sb.Append(indent).Append(lines[i]);
                    }
                }
                return Regex.Replace(pre, @"\{\{\s*(?:yaml_)?text\s*\}\}", delegate(Match _) { return sb.ToString(); });
            }

            string flow = (normalizedText.Length == 0 || NeedsYamlQuoteRe.IsMatch(normalizedText))
                ? JsonHelper.EscapeJsonString(normalizedText)
                : normalizedText;
            return Regex.Replace(pre, @"\{\{\s*(?:yaml_)?text\s*\}\}", delegate(Match _) { return flow; });
        }

        public static bool IsBuiltinOrEmptyAssistant(AssistantConfigData assistant)
        {
            if (assistant == null || string.IsNullOrWhiteSpace(assistant.Id))
            {
                return true;
            }
            return assistant.Id.Trim().StartsWith("builtin-", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSingleItemDesktopDirectScene(string scene)
        {
            if (string.IsNullOrWhiteSpace(scene)) return false;
            string s = scene.Trim().ToLowerInvariant();
            return s == "input" ||
                   s == "selection" ||
                   s == "ocr" ||
                   s == "quick" ||
                   s == "quickwindow" ||
                   s == "quick-window" ||
                   s == "hover" ||
                   s == "service-test";
        }

        public static string DecodeSingleItemOutput(string codecId, bool isDirectMarkdown, string rawOutput, AssistantConfigData assistant = null)
        {
            string stripped = StripThinkingBlocks(rawOutput);
            if (string.IsNullOrWhiteSpace(stripped))
            {
                return "";
            }
            if (string.Equals(codecId, "direct-plain", StringComparison.OrdinalIgnoreCase))
            {
                if (stripped.StartsWith("<yaml", StringComparison.OrdinalIgnoreCase))
                {
                    string y = DecodeYamlSingleItem(stripped);
                    if (!string.IsNullOrWhiteSpace(y)) return y;
                }
                if (stripped.StartsWith("[{", StringComparison.Ordinal))
                {
                    string j = DecodeJsonSingleItem(stripped);
                    if (!string.IsNullOrWhiteSpace(j)) return j;
                }
                return UnfenceIfWrapped(stripped);
            }
            if (isDirectMarkdown)
            {
                return UnfenceIfWrapped(stripped);
            }

            if (string.Equals(codecId, "yaml", StringComparison.OrdinalIgnoreCase))
            {
                string yamlDecoded = DecodeYamlSingleItem(stripped);
                if (!string.IsNullOrWhiteSpace(yamlDecoded))
                {
                    return yamlDecoded;
                }
            }
            else if (string.Equals(codecId, "json-batch", StringComparison.OrdinalIgnoreCase))
            {
                string jsonDecoded = DecodeJsonSingleItem(stripped);
                if (!string.IsNullOrWhiteSpace(jsonDecoded))
                {
                    return jsonDecoded;
                }
            }
            else if (string.Equals(codecId, "delimiter", StringComparison.OrdinalIgnoreCase))
            {
                string token = (assistant != null && !string.IsNullOrWhiteSpace(assistant.Separator)) ? assistant.Separator.Trim() : "%%";
                return CleanPartialDelimiterTrans(stripped, token);
            }

            // Graceful fallback if an OpenAI-compatible gateway returned plain translated prose directly
            string fallbackYaml = DecodeYamlSingleItem(stripped);
            if (!string.IsNullOrWhiteSpace(fallbackYaml)) return fallbackYaml;
            string fallbackJson = DecodeJsonSingleItem(stripped);
            if (!string.IsNullOrWhiteSpace(fallbackJson)) return fallbackJson;
            return UnfenceIfWrapped(stripped);
        }

        public static string DecodeYamlSingleItem(string stripped)
        {
            string body = ExtractCleanYamlPayload(stripped);
            if (string.IsNullOrWhiteSpace(body)) return "";

            string[] lines = body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                Match transMatch = Regex.Match(lines[i], @"^[ \t]*(?:-\s+)?(?:trans|translation|target)\s*:\s*(.*)$");
                if (!transMatch.Success) continue;

                string rest = transMatch.Groups[1].Value.Trim();
                Match blockInd = Regex.Match(rest, @"^([|>])([-+]?)\d*$");
                if (blockInd.Success)
                {
                    var blockLines = new List<string>();
                    int contentIndent = -1;
                    for (int k = i + 1; k < lines.Length; k++)
                    {
                        string nl = lines[k];
                        if (nl.Trim().Length == 0)
                        {
                            blockLines.Add("");
                            continue;
                        }
                        if (Regex.IsMatch(nl, @"^[ \t]*-\s+id\s*:") || Regex.IsMatch(nl.Trim(), @"^<\/yaml\b", RegexOptions.IgnoreCase))
                        {
                            break;
                        }
                        int lead = CountLeadingSpaces(nl);
                        if (contentIndent < 0) contentIndent = lead;
                        blockLines.Add(nl.Length >= contentIndent ? nl.Substring(contentIndent) : nl.TrimStart());
                    }
                    return string.Join("\n", blockLines.ToArray()).Trim();
                }

                var contLines = new List<string>();
                contLines.Add(UnquoteYamlScalar(rest));
                for (int k = i + 1; k < lines.Length; k++)
                {
                    string nl = lines[k];
                    string nt = nl.Trim();
                    if (nt.Length == 0)
                    {
                        contLines.Add("");
                        continue;
                    }
                    if (nt == "---" || nt == "..." || nt.StartsWith("```", StringComparison.Ordinal) ||
                        Regex.IsMatch(nt, @"^<\/yaml\b", RegexOptions.IgnoreCase) ||
                        Regex.IsMatch(nl, @"^[ \t]*-\s+id\s*:") ||
                        Regex.IsMatch(nl, @"^[ \t]+(?:id|thinking|thought|src|source)\s*:"))
                    {
                        break;
                    }
                    contLines.Add(nt);
                }
                return string.Join("\n", contLines.ToArray()).Trim();
            }
            return "";
        }

        public static string ExtractStreamingYamlSingleTrans(string visible)
        {
            string partial = DecodeYamlSingleItem(visible);
            return CleanPartialStreamingTrans(partial);
        }

        public static string DecodeJsonSingleItem(string stripped)
        {
            string body = UnfenceIfWrapped(stripped);
            int firstBr = body.IndexOf('[');
            int lastBr = body.LastIndexOf(']');
            string candidate = (firstBr >= 0 && lastBr > firstBr) ? body.Substring(firstBr, lastBr - firstBr + 1) : body;

            try
            {
                object parsed = JsonHelper.Deserialize(candidate);
                var list = JsonHelper.AsList(parsed);
                if (list != null && list.Count > 0)
                {
                    var first = JsonHelper.AsDict(list[0]);
                    if (first != null)
                    {
                        string t = JsonHelper.GetString(first, "trans",
                            JsonHelper.GetString(first, "translation",
                            JsonHelper.GetString(first, "target",
                            JsonHelper.GetString(first, "text", null))));
                        if (t != null) return t;
                    }
                }
                var obj = JsonHelper.AsDict(parsed);
                if (obj != null)
                {
                    string t = JsonHelper.GetString(obj, "trans",
                        JsonHelper.GetString(obj, "translation", null));
                    if (t != null) return t;
                }
            }
            catch
            {
            }

            return ExtractStreamingJsonSingleTrans(body);
        }

        public static string ExtractStreamingJsonSingleTrans(string visible)
        {
            if (string.IsNullOrEmpty(visible)) return "";
            Match keyMatch = Regex.Match(visible, @"""(?:trans|translation|target)""\s*:\s*""");
            if (!keyMatch.Success) return "";

            int startIdx = keyMatch.Index + keyMatch.Length;
            var sb = new StringBuilder();
            bool escaped = false;
            for (int i = startIdx; i < visible.Length; i++)
            {
                char c = visible[i];
                if (escaped)
                {
                    escaped = false;
                    switch (c)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 < visible.Length)
                            {
                                int code;
                                if (int.TryParse(visible.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                {
                                    sb.Append((char)code);
                                    i += 4;
                                }
                            }
                            else
                            {
                                return sb.ToString();
                            }
                            break;
                        default: sb.Append(c); break;
                    }
                    continue;
                }
                if (c == '\\')
                {
                    escaped = true;
                    continue;
                }
                if (c == '"')
                {
                    break;
                }
                sb.Append(c);
            }
            return CleanPartialStreamingTrans(sb.ToString());
        }

        public static string CleanPartialDelimiterTrans(string rawSegment, string coreToken = "%%")
        {
            if (string.IsNullOrEmpty(rawSegment)) return "";
            string token = string.IsNullOrWhiteSpace(coreToken) ? "%%" : coreToken.Trim();
            string escaped = Regex.Escape(token);
            string s = Regex.Replace(rawSegment, @"^(?:\s*" + escaped + @"\s*)+", "");
            s = Regex.Replace(s, @"(?:\s*" + escaped + @"\s*)+$", "");
            for (int len = token.Length - 1; len >= 1; len--)
            {
                string pfx = Regex.Escape(token.Substring(0, len));
                if (Regex.IsMatch(s, @"\s*" + pfx + "$"))
                {
                    s = Regex.Replace(s, @"\s*" + pfx + "$", "");
                    break;
                }
            }
            return CleanPartialStreamingTrans(s);
        }

        public static string CleanPartialStreamingTrans(string rawTrans)
        {
            if (string.IsNullOrEmpty(rawTrans)) return "";
            string s = rawTrans;
            if (Regex.IsMatch(s, @"^[ \t]*[|>][-+]?\d*[ \t]*$")) return "";
            s = Regex.Replace(s, @"^[ \t]*[|>][-+]?\d*[ \t]+", "");
            s = Regex.Replace(s, @"\r?\n[ \t]*(?:`{1,3}|\.\.\.|---)[ \t]*$", "");
            s = Regex.Replace(s, @"<(?:\/?[A-Za-z][A-Za-z0-9_-]*[^<>]*|\/)?$", "");
            return s.Trim();
        }

        private static string ExtractCleanYamlPayload(string stripped)
        {
            MatchCollection closed = Regex.Matches(stripped, @"<yaml\b[^>]*>([\s\S]*?)<\/yaml>", RegexOptions.IgnoreCase);
            if (closed.Count > 0)
            {
                return UnfenceIfWrapped(closed[closed.Count - 1].Groups[1].Value.Trim());
            }
            Match unclosed = Regex.Match(stripped, @"<yaml\b[^>]*>([\s\S]*)$", RegexOptions.IgnoreCase);
            if (unclosed.Success)
            {
                return UnfenceIfWrapped(unclosed.Groups[1].Value.Trim());
            }
            return UnfenceIfWrapped(stripped);
        }

        private static string UnfenceIfWrapped(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string trimmed = text.Trim();
            Match m = Regex.Match(trimmed, @"^```(?:yaml|yml|json|markdown|md)?[ \t]*\r?\n([\s\S]*?)(?:\r?\n[ \t]*```[ \t]*)?$", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : trimmed;
        }

        private static string UnquoteYamlScalar(string raw)
        {
            string trimmed = (raw ?? "").Trim();
            if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[trimmed.Length - 1] == '"')
            {
                try
                {
                    var decoded = JsonHelper.Deserialize(trimmed) as string;
                    if (decoded != null) return decoded;
                }
                catch { }
                return trimmed.Substring(1, trimmed.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\");
            }
            if (trimmed.Length >= 2 && trimmed[0] == '\'' && trimmed[trimmed.Length - 1] == '\'')
            {
                return trimmed.Substring(1, trimmed.Length - 2).Replace("''", "'");
            }
            return trimmed;
        }

        private static int CountLeadingSpaces(string s)
        {
            int c = 0;
            while (c < s.Length && (s[c] == ' ' || s[c] == '\t')) c++;
            return c;
        }
    }
}
