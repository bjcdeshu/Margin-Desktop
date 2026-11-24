using System;
using System.Collections.Generic;

namespace MarginDesktop.Core
{
    public sealed class ProviderPresetInfo
    {
        public string Preset { get; set; }
        public string Label { get; set; }
        public string Protocol { get; set; }
        public string DefaultEndpoint { get; set; }
        public string DefaultModel { get; set; }
        public string[] SuggestedModels { get; set; }
        public bool RequiresApiKey { get; set; }
    }

    public sealed class GlossaryPackInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Badge { get; set; }
        public string Description { get; set; }
        public bool DefaultEnabled { get; set; }
        public List<GlossaryEntryData> Entries { get; set; }
    }

    public static class BuiltinCatalog
    {
        public static readonly string[] DefaultEnabledGlossaryPackIds = new string[]
        {
            "ai-agent-infra",
            "dev-cloud-web",
            "screenwriting-narrative",
            "gaming-tech-culture"
        };

        private static readonly Dictionary<string, string> LanguageEnglishNames = BuildLanguageNames();
        private static readonly Dictionary<string, ProviderPresetInfo> Presets = BuildPresets();
        private static readonly List<GlossaryPackInfo> GlossaryPacks = BuildGlossaryPacks();

        private static Dictionary<string, string> BuildLanguageNames()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            d["auto"] = "Auto Detect";
            d["zh-CN"] = "Simplified Chinese";
            d["zh-TW"] = "Traditional Chinese";
            d["en"] = "English";
            d["ja"] = "Japanese";
            d["ko"] = "Korean";
            d["fr"] = "French";
            d["de"] = "German";
            d["es"] = "Spanish";
            d["ru"] = "Russian";
            d["pt"] = "Portuguese";
            d["it"] = "Italian";
            d["ar"] = "Arabic";
            d["vi"] = "Vietnamese";
            d["th"] = "Thai";
            return d;
        }

        public static string GetEnglishLanguageName(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return "Simplified Chinese";
            }
            string name;
            if (LanguageEnglishNames.TryGetValue(code.Trim(), out name))
            {
                return name;
            }
            return code.Trim();
        }

        private static Dictionary<string, ProviderPresetInfo> BuildPresets()
        {
            var d = new Dictionary<string, ProviderPresetInfo>(StringComparer.OrdinalIgnoreCase);
            d["openai"] = new ProviderPresetInfo
            {
                Preset = "openai",
                Label = "OpenAI / Compatible Gateway",
                Protocol = "openai-chat",
                DefaultEndpoint = "https://api.openai.com/v1/chat/completions",
                DefaultModel = "gpt-4.1-mini",
                SuggestedModels = new string[] { "gpt-6-luna", "gpt-5.6-luna", "gpt-5.4-mini", "gpt-4.1-mini" },
                RequiresApiKey = true
            };
            d["deepseek"] = new ProviderPresetInfo
            {
                Preset = "deepseek",
                Label = "DeepSeek / Compatible",
                Protocol = "openai-chat",
                DefaultEndpoint = "https://api.deepseek.com/v1/chat/completions",
                DefaultModel = "deepseek-chat",
                SuggestedModels = new string[] { "deepseek-chat", "deepseek-reasoner", "gpt-5.3-codex-spark" },
                RequiresApiKey = true
            };
            d["zhipu"] = new ProviderPresetInfo
            {
                Preset = "zhipu",
                Label = "Zhipu GLM (智谱清言)",
                Protocol = "openai-chat",
                DefaultEndpoint = "https://open.bigmodel.cn/api/paas/v4/chat/completions",
                DefaultModel = "glm-4-air",
                SuggestedModels = new string[] { "glm-4-air", "glm-4.6", "glm-4.7", "glm-4-flash" },
                RequiresApiKey = true
            };
            d["anthropic"] = new ProviderPresetInfo
            {
                Preset = "anthropic",
                Label = "Anthropic Claude",
                Protocol = "anthropic-messages",
                DefaultEndpoint = "https://api.anthropic.com/v1/messages",
                DefaultModel = "claude-sonnet-4-5",
                SuggestedModels = new string[] { "claude-sonnet-4-5", "claude-haiku-4-5" },
                RequiresApiKey = true
            };
            d["deeplx"] = new ProviderPresetInfo
            {
                Preset = "deeplx",
                Label = "DeepLX",
                Protocol = "deeplx",
                DefaultEndpoint = "http://127.0.0.1:1188/translate",
                DefaultModel = "deeplx",
                SuggestedModels = new string[] { "deeplx" },
                RequiresApiKey = false
            };
            d["google-free"] = new ProviderPresetInfo
            {
                Preset = "google-free",
                Label = "Google Translate (Free)",
                Protocol = "google-web",
                DefaultEndpoint = "https://translate.googleapis.com/translate_a/single",
                DefaultModel = "gtx",
                SuggestedModels = new string[] { "gtx" },
                RequiresApiKey = false
            };
            d["custom"] = new ProviderPresetInfo
            {
                Preset = "custom",
                Label = "Custom OpenAI-Compatible",
                Protocol = "openai-chat",
                DefaultEndpoint = "https://api.openai.com/v1/chat/completions",
                DefaultModel = "gpt-4.1-mini",
                SuggestedModels = new string[0],
                RequiresApiKey = true
            };
            return d;
        }

        public static ProviderPresetInfo GetPreset(string preset)
        {
            ProviderPresetInfo info;
            if (!string.IsNullOrWhiteSpace(preset) && Presets.TryGetValue(preset.Trim(), out info))
            {
                return info;
            }
            return Presets["openai"];
        }

        public static bool IsValidPreset(string preset)
        {
            return !string.IsNullOrWhiteSpace(preset) && Presets.ContainsKey(preset.Trim());
        }

        public static Dictionary<string, AssistantConfigData> CreateBuiltinAssistants()
        {
            var map = new Dictionary<string, AssistantConfigData>(StringComparer.Ordinal);

            var yaml = new AssistantConfigData();
            yaml.Id = "builtin-yaml";
            yaml.Name = "Margin 信达雅精译 (Fast Editorial <yaml>)";
            yaml.Codec = "yaml";
            yaml.EnableRichHtml = true;
            yaml.TemperaturePolicy = TemperaturePolicyData.Custom(0.3);
            yaml.MaxBatchCount = 17;
            yaml.MaxSubtitleBatchCount = 17;
            yaml.MaxCharsPerBatch = 4096;
            yaml.Separator = "\n\n%%\n\n";
            yaml.SystemPrompt = string.Join("\n", new string[]
            {
                "You are Margin, a senior bilingual editor translating into {{to}} with accuracy, idiomatic rhythm, and authentic register (\"信达雅\").",
                "1. Idiomatic Prose: Restructure English long clauses, nested modifiers, and passive constructions into clean, natural, rhythmic {{to}} prose with zero translationese.",
                "2. Domain & Register: Match tone and terminology to any provided Document Title, Context Summary, and Style Guide.",
                "3. Markup & Token Integrity: Preserve inline <m0>...</m0> HTML wrapper tags, <m-g id=\"N\"/> and <m_term_N> placeholders, @handles, #hashtags, URLs, Markdown formatting, and code/CLI identifiers verbatim.",
                "4. Glossary Obedience: Strictly obey any provided glossary rules—preserve Keep-Original terms in exact source spelling and apply Required Term Mappings verbatim.",
                "5. Fast YAML Contract: Respond ONLY inside a single <yaml>...</yaml> block where each item has `- id: <number>` and `  trans: <translation>` ONLY. Never include a `thinking` field, preamble, or trailing commentary."
            });
            yaml.Prompt = "{{title_prompt}}{{summary_prompt}}{{thread_prompt}}{{context_window_prompt}}{{style_prompt}}{{glossary_prompt}}Translate into {{to}}:\n<yaml>\n{{yaml}}\n</yaml>";
            yaml.InputPrompt = "{{glossary_prompt}}Rewrite and translate the user draft into concise, idiomatic, native-speaker {{to}} ready to post or send directly (e.g. on X, GitHub issues/PRs, or chat). Preserve @mentions, #hashtags, URLs, Markdown, and inline code verbatim. Output ONLY `- id: 1` and `trans` inside <yaml>:\n<yaml>\n{{yaml}}\n</yaml>";
            yaml.SelectionPrompt = "{{title_prompt}}{{style_prompt}}{{glossary_prompt}}Translate the selected text into crisp, contextually accurate {{to}}. Render phrases and sentences naturally in context without dictionary notes or explanations. Output ONLY `- id` and `trans` inside <yaml>:\n<yaml>\n{{yaml}}\n</yaml>";
            yaml.SubtitlePrompt = "{{title_prompt}}{{sub_summary_prompt}}{{style_prompt}}{{glossary_prompt}}Translate each video subtitle cue into natural, spoken {{to}} with concise on-screen pacing. Output ONLY `- id` and `trans` inside <yaml>:\n<yaml>\n{{yaml}}\n</yaml>";
            yaml.Env["imt_yaml_item"] = "- id: {{id}}\n  src: |-\n    {{text}}";
            yaml.Env["imt_subtitle_yaml_item"] = "- id: {{id}}\n  src: {{text}}";
            yaml.Env["imt_source_field"] = "src";
            yaml.Env["imt_trans_field"] = "trans";
            yaml.Env["title_prompt"] = "Document Title: {{title}}\n";
            yaml.Env["summary_prompt"] = "Context Summary: {{summary}}\n";
            yaml.Env["thread_prompt"] = "Thread / Post Topic (context only — do NOT translate): {{threadContext}}\n";
            yaml.Env["context_window_prompt"] = "Preceding Context (for pronoun/tone continuity only — do NOT translate): {{prevContext}}\n";
            yaml.Env["style_prompt"] = "Style Guide: {{styleGuide}}\n";
            yaml.Env["glossary_prompt"] = "{{glossaryInstruction}}\n";
            yaml.Env["terms_prompt"] = "Required Glossary: {{imt_terms}}\n";
            map[yaml.Id] = yaml;

            var yamlThinking = yaml.Clone();
            yamlThinking.Id = "builtin-yaml-thinking";
            yamlThinking.Name = "泛用翻译大师 · 思考精修 (Aloxaf <yaml>)";
            yamlThinking.SystemPrompt = string.Join("\n", new string[]
            {
                "You are a meticulous literary and technical editor translating into {{to}} using two-step structured reflection.",
                "1. First note key register, syntax restructuring, and glossary/markup constraints briefly in `thinking`, then write idiomatic, publication-grade {{to}} in `trans`.",
                "2. Preserve all inline <m0>...</m0> tags, <m-g id=\"N\"/> and <m_term_N> placeholders, @handles, #hashtags, URLs, and code identifiers verbatim.",
                "3. Strictly obey any provided Keep-Original terms, Required Term Mappings, Document Title, Context Summary, and Style Guide.",
                "4. Respond ONLY inside a <yaml>...</yaml> block using `- id: <number>`, `  thinking: <brief editorial note>`, and `  trans: <final translation>`."
            });
            yamlThinking.Prompt = "{{title_prompt}}{{summary_prompt}}{{thread_prompt}}{{context_window_prompt}}{{style_prompt}}{{glossary_prompt}}Translate into {{to}} with brief `thinking` and polished `trans`:\n<yaml>\n{{yaml}}\n</yaml>";
            yamlThinking.InputPrompt = "{{glossary_prompt}}Translate the user draft into idiomatic, native-speaker {{to}}. Respond inside <yaml> with `id: 1`, brief `thinking`, and `trans`:\n<yaml>\n{{yaml}}\n</yaml>";
            yamlThinking.SelectionPrompt = "{{title_prompt}}{{style_prompt}}{{glossary_prompt}}Translate the selected passage into crisp, contextually accurate {{to}}. Respond inside <yaml> with `id`, brief `thinking`, and `trans`:\n<yaml>\n{{yaml}}\n</yaml>";
            map[yamlThinking.Id] = yamlThinking;

            var delim = new AssistantConfigData();
            delim.Id = "builtin-delimiter";
            delim.Name = "极速流式直译 (%%)";
            delim.Codec = "delimiter";
            delim.EnableRichHtml = true;
            delim.TemperaturePolicy = TemperaturePolicyData.Omit();
            delim.MaxBatchCount = 6;
            delim.MaxSubtitleBatchCount = 12;
            delim.MaxCharsPerBatch = 1800;
            delim.Separator = "\n\n%%\n\n";
            delim.SystemPrompt = "You are Margin, a fast editorial translator into {{to}}. Restructure source sentences into clean, idiomatic {{to}} prose with zero translationese. Preserve `%%` paragraph separators, inline <m0>...</m0> tags, <m-g id=\"N\"/> and <m_term_N> placeholders, @handles, #hashtags, URLs, and code verbatim. Strictly obey any provided Keep-Original and Term Mapping rules, and output ONLY the translated text.";
            delim.Prompt = "{{title_prompt}}{{thread_prompt}}{{context_window_prompt}}{{style_prompt}}{{glossary_prompt}}{{text}}";
            delim.InputPrompt = "{{glossary_prompt}}Rewrite and translate into concise, native-speaker {{to}} ready to send or post (preserving @mentions, #hashtags, URLs, and code verbatim; output ONLY the translation):\n{{text}}";
            delim.SelectionPrompt = "{{title_prompt}}{{style_prompt}}{{glossary_prompt}}Translate the selected text into crisp, natural {{to}} (output ONLY the translation):\n{{text}}";
            delim.SubtitlePrompt = "{{title_prompt}}{{sub_summary_prompt}}{{style_prompt}}{{glossary_prompt}}Translate each subtitle cue into natural spoken {{to}}, keeping exact `%%` cue boundaries:\n{{text}}";
            delim.Env["title_prompt"] = "Title: {{title}}\n";
            delim.Env["style_prompt"] = "Style Guide: {{styleGuide}}\n";
            delim.Env["glossary_prompt"] = "{{glossaryInstruction}}\n";
            delim.Env["terms_prompt"] = "Glossary: {{imt_terms}}\n";
            map[delim.Id] = delim;

            return map;
        }

        public static IList<GlossaryPackInfo> GetBuiltinGlossaryPacks()
        {
            return GlossaryPacks;
        }

        private static void AddKeepTerms(List<GlossaryEntryData> target, string group, bool caseSensitive, params string[] terms)
        {
            for (int i = 0; i < terms.Length; i++)
            {
                target.Add(new GlossaryEntryData
                {
                    K = terms[i],
                    V = "",
                    Group = group,
                    CaseSensitive = caseSensitive,
                    Enabled = true
                });
            }
        }

        private static void AddMappedTerm(List<GlossaryEntryData> target, string group, string k, string v)
        {
            target.Add(new GlossaryEntryData
            {
                K = k,
                V = v,
                Group = group,
                CaseSensitive = false,
                Enabled = true
            });
        }

        private static List<GlossaryPackInfo> BuildGlossaryPacks()
        {
            var packs = new List<GlossaryPackInfo>();

            var aiEntries = new List<GlossaryEntryData>();
            AddKeepTerms(aiEntries, "ai-agent-infra", false,
                "LLM", "LLMs", "Agent", "Agents", "Subagent", "Subagents", "Swarm", "MCP",
                "Skill", "Skills", "System Prompt", "Prompt", "Token", "Tokens", "RAG",
                "LoRA", "QLoRA", "Transformer", "vLLM", "SGLang", "KV Cache", "CUDA",
                "NVLink", "HBM", "CoWoS", "SOTA", "RLHF", "DPO", "GRPO", "MoE", "FlashAttention");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Context Window", "上下文窗口");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Fine-tuning", "微调");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Post-training", "后训练");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Pre-training", "预训练");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Test-time Compute", "测试时算力");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Chain-of-Thought", "思维链");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Hallucination", "幻觉");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Quantization", "量化");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Distillation", "蒸馏");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Guardrails", "安全护栏");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Tool Calling", "工具调用");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Function Calling", "函数调用");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Inference", "推理");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Speculative Decoding", "投机解码");
            AddMappedTerm(aiEntries, "ai-agent-infra", "Context Engineering", "上下文工程");
            packs.Add(new GlossaryPackInfo
            {
                Id = "ai-agent-infra",
                Name = "AI · 大模型与算力基建",
                Badge = "AI / Infra",
                Description = "大模型、Agent 编排、推理引擎与 GPU 算力硬件核心术语。",
                DefaultEnabled = true,
                Entries = aiEntries
            });

            var devEntries = new List<GlossaryEntryData>();
            AddKeepTerms(devEntries, "dev-cloud-web", false,
                "GitHub", "GitHub Actions", "Pull Request", "Rebase", "Worktree", "CI/CD",
                "Webhook", "Endpoint", "WebSocket", "gRPC", "GraphQL", "Shadow DOM",
                "Docker", "Kubernetes", "Cloudflare", "Turnstile", "OAuth", "JWT");
            AddKeepTerms(devEntries, "dev-cloud-web", true,
                "PR", "Issue", "Commit", "SSE", "DOM", "SSR", "CSR", "IAM", "ADC");
            AddMappedTerm(devEntries, "dev-cloud-web", "Rate Limit", "速率限制");
            AddMappedTerm(devEntries, "dev-cloud-web", "Cold Start", "冷启动");
            AddMappedTerm(devEntries, "dev-cloud-web", "Idempotency", "幂等性");
            AddMappedTerm(devEntries, "dev-cloud-web", "Throughput", "吞吐量");
            AddMappedTerm(devEntries, "dev-cloud-web", "Backpressure", "背压");
            AddMappedTerm(devEntries, "dev-cloud-web", "Open Source", "开源");
            AddMappedTerm(devEntries, "dev-cloud-web", "Deadlock", "死锁");
            AddMappedTerm(devEntries, "dev-cloud-web", "Race Condition", "竞态条件");
            AddMappedTerm(devEntries, "dev-cloud-web", "Reverse Proxy", "反向代理");
            packs.Add(new GlossaryPackInfo
            {
                Id = "dev-cloud-web",
                Name = "开发 · GitHub 与云原生",
                Badge = "Dev / Cloud",
                Description = "GitHub 协作流、现代 Web 架构、API 协议与云原生高频工程词汇。",
                DefaultEnabled = true,
                Entries = devEntries
            });

            var narrativeEntries = new List<GlossaryEntryData>();
            AddMappedTerm(narrativeEntries, "screenwriting-narrative", "Logline", "一句话故事梗概");
            AddMappedTerm(narrativeEntries, "screenwriting-narrative", "Beat Sheet", "节拍表");
            AddMappedTerm(narrativeEntries, "screenwriting-narrative", "Story Beat", "叙事节拍");
            AddMappedTerm(narrativeEntries, "screenwriting-narrative", "Opening Hook", "开篇钩子");
            AddMappedTerm(narrativeEntries, "screenwriting-narrative", "Cliffhanger", "卡点悬念");
            AddMappedTerm(narrativeEntries, "screenwriting-narrative", "Plot Twist", "剧情反转");
            AddMappedTerm(narrativeEntries, "screenwriting-narrative", "Character Arc", "人物弧光");
            AddMappedTerm(narrativeEntries, "screenwriting-narrative", "Worldbuilding", "世界观设定");
            AddMappedTerm(narrativeEntries, "screenwriting-narrative", "Screenplay", "剧本");
            AddMappedTerm(narrativeEntries, "screenwriting-narrative", "Subtext", "潜台词");
            AddMappedTerm(narrativeEntries, "screenwriting-narrative", "Foreshadowing", "伏笔");
            packs.Add(new GlossaryPackInfo
            {
                Id = "screenwriting-narrative",
                Name = "影视叙事 · 短剧与网文创作",
                Badge = "Narrative",
                Description = "剧作结构、叙事节拍、人物弧光与创作专业术语。",
                DefaultEnabled = true,
                Entries = narrativeEntries
            });

            var gameEntries = new List<GlossaryEntryData>();
            AddKeepTerms(gameEntries, "gaming-tech-culture", false,
                "DLC", "NPC", "FPS", "RPG", "MMORPG", "Roguelike", "TL;DR", "LGTM", "WIP", "Steam");
            AddKeepTerms(gameEntries, "gaming-tech-culture", true, "GOAT", "FOMO");
            AddMappedTerm(gameEntries, "gaming-tech-culture", "Soulslike", "类魂");
            AddMappedTerm(gameEntries, "gaming-tech-culture", "Speedrun", "速通");
            AddMappedTerm(gameEntries, "gaming-tech-culture", "Hitbox", "判定框");
            AddMappedTerm(gameEntries, "gaming-tech-culture", "Cooldown", "冷却时间");
            AddMappedTerm(gameEntries, "gaming-tech-culture", "Early Access", "抢先体验");
            AddMappedTerm(gameEntries, "gaming-tech-culture", "Patch Notes", "更新日志");
            AddMappedTerm(gameEntries, "gaming-tech-culture", "Parry", "弹反");
            packs.Add(new GlossaryPackInfo
            {
                Id = "gaming-tech-culture",
                Name = "游戏动作 · 科技社区热词",
                Badge = "Gaming / Culture",
                Description = "游戏机制与 X / Hacker News / GitHub 社区高频缩写。",
                DefaultEnabled = true,
                Entries = gameEntries
            });

            return packs;
        }

        public static ProviderConfigData CreateDefaultGoogleFreeProvider()
        {
            var p = new ProviderConfigData();
            p.Id = "google-free";
            p.Name = "Google Translate (Free)";
            p.Preset = "google-free";
            p.Protocol = "google-web";
            p.Enabled = true;
            p.BaseUrl = Presets["google-free"].DefaultEndpoint;
            p.Model = "gtx";
            p.Models = new List<string> { "gtx" };
            p.EnableContext = false;
            p.EnableRichHtml = true;
            p.Stream = "off";
            p.RateLimitRps = 15;
            p.MaxConcurrency = 4;
            p.MaxBatchCount = 12;
            p.MaxSubtitleBatchCount = 16;
            p.MaxCharsPerBatch = 3200;
            p.TemperaturePolicy = TemperaturePolicyData.Omit();
            p.ThinkingPolicy = new ThinkingPolicyData();
            return p;
        }

        public static DesktopSettingsData CreateDefaultSettings()
        {
            var s = new DesktopSettingsData();
            s.SchemaVersion = 2;
            s.UiColorMode = "system";
            s.InterfaceLang = "zh-CN";
            s.SourceLang = "auto";
            s.TargetLang = "zh-CN";

            var googleFree = CreateDefaultGoogleFreeProvider();
            s.Providers["google-free"] = googleFree;
            s.ProviderOrder.Add("google-free");
            s.Routing = new SceneRoutingData();
            s.Assistants = CreateBuiltinAssistants();

            s.Glossary.Add(new GlossaryEntryData { K = "LLM", V = "", Enabled = true });
            s.Glossary.Add(new GlossaryEntryData { K = "LLMs", V = "", Enabled = true });
            s.EnabledGlossaryPacks.AddRange(DefaultEnabledGlossaryPackIds);

            return s;
        }

        public static string ResolveProviderIdForScene(
            string scene,
            DesktopSettingsData settings,
            string explicitProviderId = null)
        {
            if (settings == null || settings.Providers == null || settings.Providers.Count == 0)
            {
                return "google-free";
            }

            if (!string.IsNullOrWhiteSpace(explicitProviderId))
            {
                ProviderConfigData explicitProv;
                if (settings.Providers.TryGetValue(explicitProviderId.Trim(), out explicitProv))
                {
                    if (string.Equals(scene, "service-test", StringComparison.OrdinalIgnoreCase) || explicitProv.Enabled)
                    {
                        return explicitProv.Id;
                    }
                }
            }

            if (string.Equals(scene, "image", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(settings.DedicatedVisionProviderId))
            {
                ProviderConfigData visionProv;
                if (settings.Providers.TryGetValue(settings.DedicatedVisionProviderId.Trim(), out visionProv) && visionProv.Enabled)
                {
                    return visionProv.Id;
                }
            }

            string fallbackId = null;
            if (settings.ProviderOrder != null)
            {
                for (int i = 0; i < settings.ProviderOrder.Count; i++)
                {
                    ProviderConfigData ordered;
                    if (settings.Providers.TryGetValue(settings.ProviderOrder[i], out ordered) && ordered.Enabled)
                    {
                        fallbackId = ordered.Id;
                        break;
                    }
                }
            }
            if (fallbackId == null)
            {
                foreach (var kv in settings.Providers)
                {
                    if (kv.Value.Enabled)
                    {
                        fallbackId = kv.Key;
                        break;
                    }
                }
            }
            if (fallbackId == null)
            {
                fallbackId = settings.Providers.ContainsKey("google-free") ? "google-free" : "google-free";
            }

            var routing = settings.Routing ?? new SceneRoutingData();
            if (string.Equals(scene, "service-test", StringComparison.OrdinalIgnoreCase))
            {
                ProviderConfigData webProv;
                if (!string.IsNullOrWhiteSpace(routing.Webpage) &&
                    settings.Providers.TryGetValue(routing.Webpage, out webProv) &&
                    webProv.Enabled)
                {
                    return webProv.Id;
                }
                return fallbackId;
            }

            string configured = routing.GetSceneValue(scene);
            string targetId = (string.IsNullOrWhiteSpace(configured) || string.Equals(configured, "inherit", StringComparison.OrdinalIgnoreCase))
                ? routing.Webpage
                : configured;

            ProviderConfigData candidate;
            if (!string.IsNullOrWhiteSpace(targetId) &&
                settings.Providers.TryGetValue(targetId, out candidate) &&
                candidate.Enabled)
            {
                if (string.Equals(scene, "image", StringComparison.OrdinalIgnoreCase) &&
                    !IsVisionCapableProtocol(candidate.Protocol))
                {
                    string aiVisionId = FindFirstEnabledVisionProvider(settings);
                    if (aiVisionId != null)
                    {
                        return aiVisionId;
                    }
                }
                return candidate.Id;
            }

            ProviderConfigData webFallback;
            if (!string.IsNullOrWhiteSpace(routing.Webpage) &&
                settings.Providers.TryGetValue(routing.Webpage, out webFallback) &&
                webFallback.Enabled)
            {
                if (string.Equals(scene, "image", StringComparison.OrdinalIgnoreCase) &&
                    !IsVisionCapableProtocol(webFallback.Protocol))
                {
                    string aiVisionId = FindFirstEnabledVisionProvider(settings);
                    if (aiVisionId != null)
                    {
                        return aiVisionId;
                    }
                }
                return webFallback.Id;
            }

            return fallbackId;
        }

        public static bool IsVisionCapableProtocol(string protocol)
        {
            return string.Equals(protocol, "openai-chat", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(protocol, "anthropic-messages", StringComparison.OrdinalIgnoreCase);
        }

        private static string FindFirstEnabledVisionProvider(DesktopSettingsData settings)
        {
            if (settings.ProviderOrder != null)
            {
                for (int i = 0; i < settings.ProviderOrder.Count; i++)
                {
                    ProviderConfigData p;
                    if (settings.Providers.TryGetValue(settings.ProviderOrder[i], out p) &&
                        p.Enabled &&
                        IsVisionCapableProtocol(p.Protocol))
                    {
                        return p.Id;
                    }
                }
            }
            foreach (var kv in settings.Providers)
            {
                if (kv.Value.Enabled && IsVisionCapableProtocol(kv.Value.Protocol))
                {
                    return kv.Key;
                }
            }
            return null;
        }
    }
}
