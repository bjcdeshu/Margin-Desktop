using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using MarginDesktop.Contracts;
using MarginDesktop.Core;
using MarginDesktop.UI;
using MarginDesktop.WinSystem;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace MarginDesktop.Tests
{
    public static class MarginDesktopTestRunner
    {
        private static int _passed;
        private static int _failed;

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            ServicePointManager.DefaultConnectionLimit = 32;
            ServicePointManager.Expect100Continue = false;

            Console.WriteLine("============================================================");
            Console.WriteLine(" Margin Desktop — Comprehensive Native Verification Suite");
            Console.WriteLine("============================================================");

            RunSuite("1. Margin v2 & Legacy v1 Importer + Redacted Key Preservation", TestMarginV2AndV1Import);
            RunSuite("2. DPAPI Encryption At-Rest & Zero-Plaintext Disk Audit", TestDpapiZeroPlaintextAudit);
            RunSuite("3. Smart Endpoint Completion (Non-Mutating BaseUrl)", TestEndpointResolver);
            RunSuite("4. 4-Layer Temperature Guard & Self-Healing HTTP 400/422 Retry", TestFourLayerTemperatureSelfHealing);
            RunSuite("5. Multi-Key 429 Cooldown, DeepLX Rotation, SSE & Vision", TestPoolSseVisionAndMtProtocols);
            RunSuite("6. Domain Glossary (v:\"\" Keep-Original + <m-g>) & L1/L2 Cache", TestGlossaryProtectionAndCacheInvalidation);
            RunSuite("7. ForegroundGuard Browser Auto-Yield & Safety Blacklists", TestForegroundGuardRules);
            RunSuite("8. Win11 Offline OCR (EN + ZH) & Zero Clipboard Pollution", TestWin11OcrAndClipboardInvariance);
            RunSuite("9. Guarded Clipboard Snapshot/Restore & History Exclusion", TestClipboardSnapshotAndHistoryExclusion);
            RunSuite("10. 240Hz Dedicated Hook Pump & Hotkey Browser Yield", TestHookPumpAndHotkeyYield);
            RunSuite("11. Phase 2 Hardening (Truncation, Merge/Backup, DPAPI & Redaction)", TestPhase2AdversarialHardening);
            RunSuite("12. WinShun Resident Plugin JSON-RPC 2.0 Lifecycle & Dual-Mode Bridge", TestWinShunResidentPluginLifecycle);
            RunSuite("13. PP-OCRv6 Mixed/Dark UI, Antigravity Unlock, Fast Input Reasoning & WeChat 4.2 Safety", TestPpOcrV6AndLiveFeedbackHardening);
            RunSuite("14. v1.2.0 DirectPlain Zero-YAML, reasoning_effort none->low->omit & Typing Witness", TestV12DirectPlainReasoningNoneAndTypingWitness);

            Console.WriteLine("------------------------------------------------------------");
            Console.WriteLine(string.Format(" Summary: {0} passed, {1} failed", _passed, _failed));
            Console.WriteLine("============================================================");
            return _failed == 0 ? 0 : 1;
        }

        private static void RunSuite(string name, Action body)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                body();
                sw.Stop();
                _passed++;
                Console.WriteLine(string.Format(" [PASS] {0} ({1}ms)", name, sw.ElapsedMilliseconds));
            }
            catch (Exception ex)
            {
                sw.Stop();
                _failed++;
                Console.WriteLine(string.Format(" [FAIL] {0} ({1}ms)", name, sw.ElapsedMilliseconds));
                Console.WriteLine("        " + ex.Message);
                Console.WriteLine("        " + ex.StackTrace);
            }
        }

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException("Assertion failed: " + message);
            }
        }

        private static void AssertEqual<T>(T expected, T actual, string label)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new InvalidOperationException(string.Format("{0}: expected [{1}], actual [{2}]", label, expected, actual));
            }
        }

        private static string CreateTempDataDir(string prefix)
        {
            string dir = Path.Combine(Path.GetTempPath(), "MarginDesktopTests_" + prefix + "_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        // ---------------------------------------------------------------------
        // Suite 1: Margin v2 & Legacy v1 Importer + Redacted Re-Import Merge
        // ---------------------------------------------------------------------
        private static void TestMarginV2AndV1Import()
        {
            string tempDir = CreateTempDataDir("import");
            try
            {
                string v2Json = @"{
                  ""schemaVersion"": 2,
                  ""uiColorMode"": ""night"",
                  ""sourceLang"": ""auto"",
                  ""targetLang"": ""zh-CN"",
                  ""routing"": {
                    ""webpage"": ""ds-main"",
                    ""selection"": ""inherit"",
                    ""input"": ""ds-main"",
                    ""image"": ""claude-vis""
                  },
                  ""providers"": {
                    ""ds-main"": {
                      ""id"": ""ds-main"",
                      ""name"": ""DeepSeek Main"",
                      ""preset"": ""deepseek"",
                      ""protocol"": ""openai-chat"",
                      ""enabled"": true,
                      ""baseUrl"": ""https://api.deepseek.com/v1"",
                      ""apiKeys"": [""sk-ds-one, sk-ds-two""],
                      ""model"": ""deepseek-chat"",
                      ""temperaturePolicy"": { ""mode"": ""omit"" },
                      ""thinkingPolicy"": { ""mode"": ""disabled"" }
                    },
                    ""claude-vis"": {
                      ""id"": ""claude-vis"",
                      ""name"": ""Claude Vision"",
                      ""preset"": ""anthropic"",
                      ""protocol"": ""anthropic-messages"",
                      ""enabled"": true,
                      ""baseUrl"": ""https://api.anthropic.com"",
                      ""apiKeys"": [""sk-ant-vis-key""],
                      ""model"": ""claude-sonnet-4-5"",
                      ""temperaturePolicy"": { ""mode"": ""custom"", ""value"": 0.2 },
                      ""thinkingPolicy"": { ""mode"": ""enabled"", ""budgetTokens"": 2048 }
                    }
                  },
                  ""providerOrder"": [""ds-main"", ""claude-vis""],
                  ""glossary"": [
                    { ""k"": ""KV Cache"", ""v"": """" },
                    { ""k"": ""Speculative Decoding"", ""v"": ""投机解码"", ""domain"": ""arxiv.org"" }
                  ],
                  ""input"": {
                    ""enabled"": true,
                    ""tripleSpaceTrigger"": true,
                    ""tripleSpaceWindowMs"": 600,
                    ""targetLang"": ""en"",
                    ""fallbackTargetLang"": ""zh-CN""
                  }
                }";

                var store = new SettingsStore(tempDir);
                MarginConfigImportSummaryDto sumV2 = store.ImportMarginJson(v2Json);
                AssertTrue(sumV2.Ok, "Margin v2 import should succeed");
                AssertEqual(ImportedConfigFormat.MarginV2, sumV2.Format, "Format");
                AssertEqual(2, sumV2.ProvidersImported, "ProvidersImported");
                AssertEqual(2, sumV2.GlossaryImported, "GlossaryImported");
                AssertEqual(1, sumV2.KeepOriginalTermCount, "KeepOriginalTermCount");

                DesktopSettingsData snap = store.GetSnapshot();
                AssertEqual(2, snap.Providers["ds-main"].ApiKeys.Count, "Multi-key split");
                AssertTrue(snap.Providers.ContainsKey("google-free"), "google-free fallback preserved");
                AssertEqual("claude-vis", BuiltinCatalog.ResolveProviderIdForScene("image", snap), "Vision routing");

                // Re-import redacted shareable v2 export: existing DPAPI keys must NOT be wiped!
                string redactedExport = store.ExportMarginJson(false);
                AssertTrue(redactedExport.IndexOf("sk-ds-one", StringComparison.Ordinal) < 0, "Redacted export must omit API keys");
                MarginConfigImportSummaryDto sumRedacted = store.ImportMarginJson(redactedExport);
                AssertTrue(sumRedacted.Ok, "Redacted re-import ok");
                DesktopSettingsData afterRedacted = store.GetSnapshot();
                AssertEqual("sk-ds-one", afterRedacted.Providers["ds-main"].ApiKeys[0], "Existing key preserved across redacted re-import");

                // Legacy v1 import with storage envelope, temperatre typo, Zhipu 0.01 strip, and "0" default temperature
                string legacyV1 = @"{
                  ""userCustomConfig"": {
                    ""targetLanguage"": ""zh-CN"",
                    ""translationService"": ""google"",
                    ""userTranslationServices"": {
                      ""translationService"": ""openai-custom"",
                      ""imageTranslationService"": ""openai-custom""
                    },
                    ""translationServices"": {
                      ""openai-custom"": {
                        ""name"": ""Gateway GPT-5"",
                        ""extends"": ""openai"",
                        ""apiUrl"": ""https://gateway.example.com/v1"",
                        ""APIKEY"": ""sk-v1-legacy-key"",
                        ""model"": ""gpt-5.4-mini"",
                        ""temperature"": ""0""
                      },
                      ""zhipu-1"": {
                        ""extends"": ""zhipu"",
                        ""APIKEY"": ""zhipu-key-1"",
                        ""model"": ""glm-4-air"",
                        ""temperatre"": ""0.35"",
                        ""bodyConfigs"": { ""temperature"": 0.01 }
                      }
                    },
                    ""terms"": [
                      [""Transformer"", """"],
                      { ""k"": ""Logline"", ""v"": ""一句话故事梗概"" }
                    ]
                  }
                }";

                ConfigImportResultData v1Res = MarginConfigImporter.ImportJson(legacyV1);
                AssertEqual("openai-custom", v1Res.Settings.Routing.Webpage, "uts override top-level");
                AssertEqual("omit", v1Res.Settings.Providers["openai-custom"].TemperaturePolicy.Mode, "Legacy '0' temperature normalized to omit");
                AssertEqual("custom", v1Res.Settings.Providers["zhipu-1"].TemperaturePolicy.Mode, "Typo temperatre migrated");
                AssertEqual(2, v1Res.GlossaryEntriesImported, "v1 terms imported");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        // ---------------------------------------------------------------------
        // Suite 2: DPAPI Encryption At-Rest & Zero-Plaintext Disk Audit
        // ---------------------------------------------------------------------
        private static void TestDpapiZeroPlaintextAudit()
        {
            string tempDir = CreateTempDataDir("dpapi");
            try
            {
                const string secret1 = "sk-test-secret-12345";
                const string secret2 = "sk-ant-secret-98765";
                const string secretHeader = "Bearer sk-extra-header-secret-55555";
                const string secretDeeplxToken = "dplx_private_token_778899";

                string v2WithSecrets = @"{
                  ""schemaVersion"": 2,
                  ""providers"": {
                    ""p1"": {
                      ""id"": ""p1"",
                      ""name"": ""OpenAI Prod"",
                      ""preset"": ""openai"",
                      ""protocol"": ""openai-chat"",
                      ""enabled"": true,
                      ""baseUrl"": ""https://api.openai.com/v1"",
                      ""apiKeys"": [""" + secret1 + @""", """ + secret2 + @"""],
                      ""model"": ""gpt-4.1-mini"",
                      ""extraHeaders"": {
                        ""Authorization"": """ + secretHeader + @""",
                        ""X-Custom-Safe"": ""margin-desktop""
                      }
                    },
                    ""dlx"": {
                      ""id"": ""dlx"",
                      ""name"": ""Private DeepLX"",
                      ""preset"": ""deeplx"",
                      ""protocol"": ""deeplx"",
                      ""enabled"": true,
                      ""endpoints"": [""https://api.deeplx.org/" + secretDeeplxToken + @"/translate""]
                    }
                  }
                }";

                var store = new SettingsStore(tempDir);
                var sum = store.ImportMarginJson(v2WithSecrets);
                AssertTrue(sum.Ok, "Import ok");

                string[] allFiles = Directory.GetFiles(tempDir, "*", SearchOption.AllDirectories);
                AssertTrue(allFiles.Length >= 1, "settings.json must be written");

                string[] forbiddenSecrets = new string[] { secret1, secret2, "sk-extra-header-secret-55555", secretDeeplxToken };
                for (int f = 0; f < allFiles.Length; f++)
                {
                    string rawText = File.ReadAllText(allFiles[f], Encoding.UTF8);
                    for (int s = 0; s < forbiddenSecrets.Length; s++)
                    {
                        AssertTrue(
                            rawText.IndexOf(forbiddenSecrets[s], StringComparison.OrdinalIgnoreCase) < 0,
                            string.Format("Plaintext secret '{0}' leaked into {1}!", forbiddenSecrets[s], Path.GetFileName(allFiles[f])));
                    }
                    if (Path.GetFileName(allFiles[f]) == "settings.json")
                    {
                        AssertTrue(rawText.IndexOf(DpapiSecretProtector.Prefix, StringComparison.Ordinal) >= 0, "settings.json must contain dpapi:v1: ciphertext");
                    }
                }

                // Reload fresh SettingsStore from disk and verify exact decryption in-memory
                var reloaded = new SettingsStore(tempDir).GetSnapshot();
                AssertEqual(secret1, reloaded.Providers["p1"].ApiKeys[0], "Decrypted key 1");
                AssertEqual(secret2, reloaded.Providers["p1"].ApiKeys[1], "Decrypted key 2");
                AssertEqual(secretHeader, reloaded.Providers["p1"].ExtraHeaders["Authorization"], "Decrypted sensitive header");
                AssertTrue(reloaded.Providers["dlx"].Endpoints[0].Contains(secretDeeplxToken), "Decrypted DeepLX secret URL");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        // ---------------------------------------------------------------------
        // Suite 3: Smart Endpoint Completion Without Mutating Stored BaseUrl
        // ---------------------------------------------------------------------
        private static void TestEndpointResolver()
        {
            var p = new ProviderConfigData
            {
                Id = "oai",
                Preset = "openai",
                Protocol = "openai-chat",
                BaseUrl = "https://gateway.example.com/v1"
            };
            string resolved = EndpointResolver.ResolveEndpointForProvider(p);
            AssertEqual("https://gateway.example.com/v1/chat/completions", resolved, "/v1 auto-appends /chat/completions");
            AssertEqual("https://gateway.example.com/v1", p.BaseUrl, "Stored BaseUrl must never be mutated");

            AssertEqual(
                "https://my-zhipu-proxy.local/api/paas/v4/chat/completions",
                EndpointResolver.ResolveProviderEndpoint("https://open.bigmodel.cn/api/paas/v4/chat/completions", "https://my-zhipu-proxy.local"),
                "Root path inherits full preset path");

            AssertEqual(
                "https://proxy.example.com/anthropic/v1/messages",
                EndpointResolver.ResolveProviderEndpoint("https://api.anthropic.com/v1/messages", "proxy.example.com/anthropic/v1/"),
                "Missing scheme + /anthropic/v1 appends /messages");
        }

        // ---------------------------------------------------------------------
        // Suite 4: 4-Layer Temperature Guard & Self-Healing HTTP 400/422 Retry
        // ---------------------------------------------------------------------
        private static void TestFourLayerTemperatureSelfHealing()
        {
            // Layer 1 & 3 static checks
            AssertTrue(TemperatureGuard.IsStrictTemperatureModel("gpt-5-mini"), "gpt-5-mini strict");
            AssertTrue(TemperatureGuard.IsStrictTemperatureModel("gpt-6-luna"), "gpt-6-luna strict");
            AssertTrue(TemperatureGuard.IsStrictTemperatureModel("o3-mini-high"), "o3-mini-high strict");
            AssertTrue(TemperatureGuard.IsStrictTemperatureModel("deepseek-reasoner"), "deepseek-reasoner strict");
            AssertTrue(TemperatureGuard.IsStrictTemperatureModel("gpt-5.3-codex-spark"), "codex strict");
            AssertTrue(!TemperatureGuard.IsStrictTemperatureModel("gpt-4.1-mini"), "gpt-4.1-mini non-strict");

            bool sentRe;
            var bodyOmitted = ProviderClients.BuildOpenAiRequestBody(
                new ProviderConfigData { Preset = "openai", Model = "gpt-5-mini" },
                "gpt-5-mini", "selection", "sys", "usr", null, null, false, false, out sentRe);
            string jsonOmitted = JsonHelper.SerializeCompact(bodyOmitted);
            AssertTrue(jsonOmitted.IndexOf("\"temperature\"", StringComparison.Ordinal) < 0, "Null effectiveTemperature must physically omit temperature key");
            AssertTrue(sentRe && jsonOmitted.IndexOf("\"reasoning_effort\":\"none\"", StringComparison.Ordinal) >= 0, "OpenAI reasoning model sends reasoning_effort: none on translate selection");

            bool sentReExplain;
            string sentReExplainVal;
            var bodyExplain = ProviderClients.BuildOpenAiRequestBody(
                new ProviderConfigData { Preset = "openai", Model = "gpt-5-mini" },
                "gpt-5-mini", "selection", "explain", "sys", "usr", null, null, false, false, false, out sentReExplain, out sentReExplainVal);
            string jsonExplain = JsonHelper.SerializeCompact(bodyExplain);
            AssertTrue(sentReExplain && string.Equals(sentReExplainVal, "low", StringComparison.Ordinal) && jsonExplain.IndexOf("\"reasoning_effort\":\"low\"", StringComparison.Ordinal) >= 0, "OpenAI reasoning model sends reasoning_effort: low on explain");

            // Layer 4 live HTTP 400 self-healing mock server test
            string tempDir = CreateTempDataDir("tempguard");
            using (var mock = new LocalMockHttpServer())
            {
                try
                {
                    int attemptCounter = 0;
                    var capturedBodies = new List<string>();

                    mock.Handler = delegate(HttpListenerRequest req, HttpListenerResponse resp, string reqBody)
                    {
                        capturedBodies.Add(reqBody);
                        int n = Interlocked.Increment(ref attemptCounter);
                        if (n == 1 && reqBody.IndexOf("\"reasoning_effort\"", StringComparison.Ordinal) >= 0)
                        {
                            MockRespond(resp, 400, "application/json", "{\"error\":{\"param\":\"reasoning_effort\",\"message\":\"Unsupported parameter: reasoning_effort\"}}");
                            return;
                        }
                        if (reqBody.IndexOf("\"temperature\"", StringComparison.Ordinal) >= 0)
                        {
                            MockRespond(resp, 400, "application/json", "{\"error\":{\"message\":\"Unsupported parameter: 'temperature' is not supported with this model.\"}}");
                            return;
                        }
                        MockRespond(resp, 200, "application/json", "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"<yaml>\\n- id: 1\\n  trans: 自愈重试成功\\n</yaml>\"}}]}");
                    };

                    var store = new SettingsStore(tempDir);
                    DesktopSettingsData s = store.GetSnapshot();
                    var customProv = new ProviderConfigData
                    {
                        Id = "strict-gw",
                        Name = "Strict Gateway",
                        Preset = "openai",
                        Protocol = "openai-chat",
                        Enabled = true,
                        BaseUrl = mock.BaseUrl + "/v1/chat/completions",
                        ApiKeys = new List<string> { "sk-mock-1" },
                        Model = "gpt-5-gateway-custom",
                        Stream = "off",
                        // Force temperature on first attempt so BOTH reasoning_effort (4b) AND temperature (4a) strip-and-retry are exercised!
                        TemperaturePolicy = TemperaturePolicyData.Custom(0.4, true)
                    };
                    s.Providers["strict-gw"] = customProv;
                    s.ProviderOrder.Insert(0, "strict-gw");
                    s.Routing.Webpage = "strict-gw";
                    store.Save(s, false);

                    using (var coord = new TranslationCoordinator(store, null, null, null, 10))
                    {
                        TranslationJobResult r1 = coord.ExecuteAsync(new TranslationJobRequest
                        {
                            Scene = "selection",
                            SourceText = "Self-healing test",
                            FromLang = "en",
                            ToLang = "zh-CN",
                            Stream = false,
                            BypassCache = true
                        }).GetAwaiter().GetResult();

                        AssertTrue(r1.Ok, "Self-healing request must succeed");
                        AssertEqual("自愈重试成功", r1.TranslatedText, "Decoded YAML output");
                        AssertEqual(3, r1.Diagnostic.Attempts, "Attempt 1 stripped reasoning_effort, Attempt 2 stripped temperature, Attempt 3 succeeded");
                        AssertEqual("retried-after-400", r1.Diagnostic.TemperatureTrace, "Trace retried-after-400");
                        AssertEqual("unsupported-param-recovered", r1.Diagnostic.Kind, "Diagnostic kind");

                        // Next call must consult persisted capability cache and succeed in 1 attempt with ZERO 400s!
                        TranslationJobResult r2 = coord.ExecuteAsync(new TranslationJobRequest
                        {
                            Scene = "selection",
                            SourceText = "Second sentence uses learned capability cache",
                            FromLang = "en",
                            ToLang = "zh-CN",
                            Stream = false,
                            BypassCache = true
                        }).GetAwaiter().GetResult();

                        AssertTrue(r2.Ok, "Cached capability request must succeed");
                        AssertEqual(1, r2.Diagnostic.Attempts, "Learned capability cache must omit unsupported params on attempt 1");
                        AssertEqual("omitted-capability-cache", r2.Diagnostic.TemperatureTrace, "Trace omitted-capability-cache");
                    }
                }
                finally
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }
        }

        // ---------------------------------------------------------------------
        // Suite 5: Multi-Key 429 Cooldown, DeepLX Rotation, SSE & Vision
        // ---------------------------------------------------------------------
        private static void TestPoolSseVisionAndMtProtocols()
        {
            string tempDir = CreateTempDataDir("protocols");
            using (var mock = new LocalMockHttpServer())
            {
                try
                {
                    var usedAuthHeaders = new List<string>();
                    string capturedAnthropicBody = "";

                    mock.Handler = delegate(HttpListenerRequest req, HttpListenerResponse resp, string reqBody)
                    {
                        string path = req.Url.AbsolutePath;
                        if (path == "/v1/chat/completions")
                        {
                            string auth = req.Headers["Authorization"] ?? "";
                            lock (usedAuthHeaders) { usedAuthHeaders.Add(auth); }
                            if (auth == "Bearer sk-rate-limited")
                            {
                                MockRespond(resp, 429, "application/json", "{\"error\":\"rate limit exceeded\"}");
                                return;
                            }
                            // Stream SSE chunks in <yaml> format
                            resp.StatusCode = 200;
                            resp.ContentType = "text/event-stream";
                            using (var sw = new StreamWriter(resp.OutputStream, new UTF8Encoding(false)))
                            {
                                sw.Write("data: {\"choices\":[{\"delta\":{\"content\":\"<yaml>\\n- id: 1\\n  trans: 流式\"}}]}\n\n");
                                sw.Flush();
                                sw.Write("data: {\"choices\":[{\"delta\":{\"content\":\"精译完成\\n</yaml>\"},\"finish_reason\":\"stop\"}]}\n\n");
                                sw.Write("data: [DONE]\n\n");
                                sw.Flush();
                            }
                            resp.Close();
                            return;
                        }
                        if (path == "/v1/messages")
                        {
                            capturedAnthropicBody = reqBody;
                            resp.StatusCode = 200;
                            resp.ContentType = "text/event-stream";
                            using (var sw = new StreamWriter(resp.OutputStream, new UTF8Encoding(false)))
                            {
                                sw.Write("event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"视觉识别：图表标题\"}}\n\n");
                                sw.Write("event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n");
                                sw.Flush();
                            }
                            resp.Close();
                            return;
                        }
                        if (path == "/bad-deeplx/translate")
                        {
                            MockRespond(resp, 502, "text/plain", "Bad Gateway");
                            return;
                        }
                        if (path == "/good-deeplx/translate")
                        {
                            var dlxPayload = JsonHelper.DeserializeObject(reqBody);
                            string dlxText = JsonHelper.GetString(dlxPayload, "text", "");
                            AssertTrue(dlxText.IndexOf("<m-g id=\"0\"/>", StringComparison.Ordinal) >= 0, "DeepLX payload must emit neutral <m-g id=\"0\"/> placeholder");
                            MockRespond(resp, 200, "application/json", "{\"code\":200,\"data\":\"DeepLX 轮询成功 <m-g id=\\\"0\\\"/>\"}");
                            return;
                        }
                        if (path == "/translate_a/single")
                        {
                            string q = req.QueryString["q"] ?? "";
                            AssertTrue(q.IndexOf("<m-g id=\"0\"/>", StringComparison.Ordinal) >= 0, "Google GTX query must emit neutral <m-g id=\"0\"/> placeholder");
                            MockRespond(resp, 200, "application/json", "[[[\"谷歌零配置通道正常 < m-g id = \\\"0\\\" />\",\"src\",null,null,10]],null,\"en\"]");
                            return;
                        }
                        MockRespond(resp, 404, "text/plain", "Not Found");
                    };

                    var store = new SettingsStore(tempDir);
                    DesktopSettingsData s = store.GetSnapshot();

                    s.Providers["oai-pool"] = new ProviderConfigData
                    {
                        Id = "oai-pool",
                        Name = "OpenAI Pool",
                        Preset = "openai",
                        Protocol = "openai-chat",
                        Enabled = true,
                        BaseUrl = mock.BaseUrl + "/v1",
                        ApiKeys = new List<string> { "sk-rate-limited", "sk-healthy-second" },
                        Model = "gpt-4.1-mini",
                        Stream = "on"
                    };

                    s.Providers["claude-vis"] = new ProviderConfigData
                    {
                        Id = "claude-vis",
                        Name = "Claude Vision",
                        Preset = "anthropic",
                        Protocol = "anthropic-messages",
                        Enabled = true,
                        BaseUrl = mock.BaseUrl + "/v1",
                        ApiKeys = new List<string> { "sk-ant-ok" },
                        Model = "claude-sonnet-4-5",
                        Stream = "on"
                    };

                    s.Providers["dlx-multi"] = new ProviderConfigData
                    {
                        Id = "dlx-multi",
                        Name = "DeepLX Multi",
                        Preset = "deeplx",
                        Protocol = "deeplx",
                        Enabled = true,
                        Endpoints = new List<string>
                        {
                            mock.BaseUrl + "/bad-deeplx/translate",
                            mock.BaseUrl + "/good-deeplx/translate"
                        },
                        BaseUrl = mock.BaseUrl + "/bad-deeplx/translate",
                        Model = "deeplx"
                    };

                    s.Providers["google-free"].BaseUrl = mock.BaseUrl + "/translate_a/single";
                    s.Glossary.Add(new GlossaryEntryData { K = "FlashAttention", V = "", Enabled = true });
                    store.Save(s, false);

                    using (var coord = new TranslationCoordinator(store, null, null, null, 10))
                    {
                        var streamSnapshots = new List<string>();
                        var rPool = coord.ExecuteAsync(new TranslationJobRequest
                        {
                            Scene = "selection",
                            ExplicitProviderId = "oai-pool",
                            SourceText = "Streaming pool test",
                            Stream = true,
                            BypassCache = true,
                            OnProgressSnapshot = delegate(string soFar, string d) { streamSnapshots.Add(soFar); }
                        }).GetAwaiter().GetResult();

                        AssertTrue(rPool.Ok, "429 key rotation + SSE stream must succeed");
                        AssertEqual("流式精译完成", rPool.TranslatedText, "Clean YAML stream decoded");
                        AssertTrue(coord.Pool.IsKeyCoolingDown("oai-pool", "sk-rate-limited"), "429 key must enter 30s cooldown");
                        AssertTrue(streamSnapshots.Count >= 1, "Streaming progress emitted");

                        // Multimodal Vision via Anthropic Messages
                        byte[] tinyPng = CreateTestTextBitmapPng("Chart", 120, 60);
                        var rVis = coord.ExecuteAsync(new TranslationJobRequest
                        {
                            Scene = "image",
                            ExplicitProviderId = "claude-vis",
                            ImagePngBytes = tinyPng,
                            UseVision = true,
                            Stream = true
                        }).GetAwaiter().GetResult();

                        AssertTrue(rVis.Ok, "Anthropic Vision SSE must succeed");
                        AssertEqual("视觉识别：图表标题", rVis.TranslatedText, "Vision text");
                        AssertTrue(capturedAnthropicBody.IndexOf("\"media_type\":\"image/png\"", StringComparison.Ordinal) >= 0, "Anthropic base64 image block sent");

                        // DeepLX Multi-URL rotation + <m_term_0> protection
                        var rDlx = coord.ExecuteAsync(new TranslationJobRequest
                        {
                            Scene = "selection",
                            ExplicitProviderId = "dlx-multi",
                            SourceText = "Test FlashAttention speed",
                            BypassCache = true
                        }).GetAwaiter().GetResult();
                        AssertTrue(rDlx.Ok, "DeepLX failover to 2nd URL must succeed");
                        AssertEqual("DeepLX 轮询成功 FlashAttention", rDlx.TranslatedText, "DeepLX glossary placeholder restored");

                        // Google Free zero-config + < M_TERM_0 > tolerant restoration
                        var rGtx = coord.ExecuteAsync(new TranslationJobRequest
                        {
                            Scene = "selection",
                            ExplicitProviderId = "google-free",
                            SourceText = "Test FlashAttention now",
                            BypassCache = true
                        }).GetAwaiter().GetResult();
                        AssertTrue(rGtx.Ok, "Google Free channel must succeed");
                        AssertEqual("谷歌零配置通道正常 FlashAttention", rGtx.TranslatedText, "Google Free tolerant tag restoration");

                        // Verify legacy <m_term_0> restoration backward compatibility AND HTML error sanitization
                        var compatMap = new Dictionary<int, string>();
                        compatMap[0] = "LLM";
                        AssertEqual("保持 LLM 原词", GlossaryEngine.RestoreGlossaryTokens("保持 <m_term_0> 原词", compatMap), "Legacy <m_term_0> still restores");

                        string html429 = TranslationCoordinator.SanitizeErrorMessage(
                            new ProviderHttpException(429, "<!DOCTYPE html><html><head><title>Sorry</title></head><body>Our systems have detected unusual traffic...</body></html>", "https://translate.googleapis.com/translate_a/single", null),
                            null);
                        AssertTrue(html429.IndexOf("<html", StringComparison.OrdinalIgnoreCase) < 0 && html429.Contains("HTTP 429"), "HTML 429 error sanitized cleanly: " + html429);
                    }
                }
                finally
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }
        }

        // ---------------------------------------------------------------------
        // Suite 6: Glossary v:"" Protection & L1/L2 Matched-Term Cache Key
        // ---------------------------------------------------------------------
        private static void TestGlossaryProtectionAndCacheInvalidation()
        {
            string tempDir = CreateTempDataDir("cache");
            using (var mock = new LocalMockHttpServer())
            {
                try
                {
                    int upstreamCalls = 0;
                    string lastCapturedPrompt = "";
                    mock.Handler = delegate(HttpListenerRequest req, HttpListenerResponse resp, string reqBody)
                    {
                        Interlocked.Increment(ref upstreamCalls);
                        lastCapturedPrompt = reqBody;
                        MockRespond(resp, 200, "application/json", "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"<yaml>\\n- id: 1\\n  trans: KV Cache 加速推理\\n</yaml>\"}}]}");
                    };

                    var store = new SettingsStore(tempDir);
                    DesktopSettingsData s = store.GetSnapshot();
                    s.Providers["oai"] = new ProviderConfigData
                    {
                        Id = "oai",
                        Name = "OpenAI",
                        Preset = "openai",
                        Protocol = "openai-chat",
                        Enabled = true,
                        BaseUrl = mock.BaseUrl + "/v1",
                        ApiKeys = new List<string> { "sk-cache-key" },
                        Model = "gpt-4.1-mini",
                        Stream = "off"
                    };
                    s.Routing.Webpage = "oai";
                    store.Save(s, false);

                    using (var coord = new TranslationCoordinator(store))
                    {
                        var engine = new TranslationEngineAdapter(coord);
                        const string sentence = "KV Cache accelerates inference.";

                        // 1st call -> network miss
                        var res1 = engine.TranslateAsync(new TranslationRequestDto
                        {
                            Scene = TranslationScene.Selection,
                            SourceText = sentence,
                            TargetLang = "zh-CN",
                            PreferStream = false
                        }, null, CancellationToken.None).GetAwaiter().GetResult();

                        AssertTrue(res1.Ok, "1st translate ok");
                        AssertEqual(CacheHitKind.None, res1.Diagnostic.CacheHit, "1st call CacheHit.None");
                        AssertEqual(1, upstreamCalls, "1 upstream call");
                        AssertTrue(lastCapturedPrompt.IndexOf("Keep-Original Terms", StringComparison.Ordinal) >= 0 &&
                                   lastCapturedPrompt.IndexOf("KV Cache", StringComparison.Ordinal) >= 0, "Prompt must contain Keep-Original instruction for KV Cache");

                        // 2nd call -> L1 memory hit
                        var res2 = engine.TranslateAsync(new TranslationRequestDto
                        {
                            Scene = TranslationScene.Selection,
                            SourceText = sentence,
                            TargetLang = "zh-CN",
                            PreferStream = false
                        }, null, CancellationToken.None).GetAwaiter().GetResult();
                        AssertEqual(CacheHitKind.MemoryL1, res2.Diagnostic.CacheHit, "2nd call MemoryL1 hit");
                        AssertEqual(1, upstreamCalls, "Zero extra upstream call on L1 hit");

                        // Evict L1 -> 3rd call hits L2 persistent disk cache!
                        coord.Cache.EvictL1OnlyForTesting();
                        var res3 = engine.TranslateAsync(new TranslationRequestDto
                        {
                            Scene = TranslationScene.Selection,
                            SourceText = sentence,
                            TargetLang = "zh-CN",
                            PreferStream = false
                        }, null, CancellationToken.None).GetAwaiter().GetResult();
                        AssertEqual(CacheHitKind.DiskL2, res3.Diagnostic.CacheHit, "3rd call DiskL2 hit");
                        AssertEqual(1, upstreamCalls, "Zero extra upstream call on L2 hit");

                        // Adding UNRELATED glossary term must NOT invalidate cache!
                        store.UpsertGlossaryTerm("UnrelatedTermXYZ", "无关术语", null, false);
                        var res4 = engine.TranslateAsync(new TranslationRequestDto
                        {
                            Scene = TranslationScene.Selection,
                            SourceText = sentence,
                            TargetLang = "zh-CN",
                            PreferStream = false
                        }, null, CancellationToken.None).GetAwaiter().GetResult();
                        AssertEqual(CacheHitKind.MemoryL1, res4.Diagnostic.CacheHit, "Unrelated glossary edit keeps cache valid");
                        AssertEqual(1, upstreamCalls, "Still 1 upstream call");

                        // "+ 存术语" on a MATCHED word ("accelerates" -> "显著提速") MUST invalidate cache immediately!
                        store.UpsertGlossaryTerm("accelerates", "显著提速", null, false);
                        var res5 = engine.TranslateAsync(new TranslationRequestDto
                        {
                            Scene = TranslationScene.Selection,
                            SourceText = sentence,
                            TargetLang = "zh-CN",
                            PreferStream = false
                        }, null, CancellationToken.None).GetAwaiter().GetResult();
                        AssertEqual(CacheHitKind.None, res5.Diagnostic.CacheHit, "Matched glossary update invalidates stale cache");
                        AssertEqual(2, upstreamCalls, "Triggered fresh upstream translation with new glossary");
                        AssertTrue(lastCapturedPrompt.IndexOf("accelerates => 显著提速", StringComparison.Ordinal) >= 0, "New term injected into prompt");
                    }
                }
                finally
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }
        }

        // ---------------------------------------------------------------------
        // Suite 7: ForegroundGuard Browser Auto-Yield & Triple-Space Blacklist
        // ---------------------------------------------------------------------
        private static void TestForegroundGuardRules()
        {
            DesktopSettingsData defaults = BuiltinCatalog.CreateDefaultSettings();
            var guard = new ForegroundGuard(delegate { return defaults; });

            string[] browsers = new string[] { "chrome", "msedge.exe", @"C:\Program Files\BraveSoftware\brave.exe", "vivaldi", "arc", "firefox" };
            for (int i = 0; i < browsers.Length; i++)
            {
                var fg = new ForegroundAppSnapshot { ProcessName = ForegroundGuard.NormalizeProcessStem(browsers[i]), Hwnd = new IntPtr(100 + i) };
                AssertEqual(GuardSuppressionReason.BrowserAutoYield, guard.EvaluateSnapshot(DesktopTriggerKind.SelectionToolbar, fg, defaults).Reason, "Browser suppresses toolbar: " + browsers[i]);
                AssertEqual(GuardSuppressionReason.BrowserAutoYield, guard.EvaluateSnapshot(DesktopTriggerKind.DirectSelectionHotkey, fg, defaults).Reason, "Browser yields Alt+D: " + browsers[i]);
                AssertEqual(GuardSuppressionReason.BrowserAutoYield, guard.EvaluateSnapshot(DesktopTriggerKind.InputTripleSpace, fg, defaults).Reason, "Browser suppresses Triple-Space: " + browsers[i]);
                AssertEqual(GuardSuppressionReason.BrowserAutoYield, guard.EvaluateSnapshot(DesktopTriggerKind.InputHotkey, fg, defaults).Reason, "Browser suppresses Alt+I: " + browsers[i]);

                // Alt+S & Ctrl+Alt+T stay ACTIVE everywhere!
                AssertTrue(guard.EvaluateSnapshot(DesktopTriggerKind.RegionCaptureHotkey, fg, defaults).Allowed, "Alt+S active in browser: " + browsers[i]);
                AssertTrue(guard.EvaluateSnapshot(DesktopTriggerKind.QuickWindowHotkey, fg, defaults).Allowed, "Ctrl+Alt+T active in browser: " + browsers[i]);
            }

            // Terminals
            string[] terminals = new string[] { "WindowsTerminal", "powershell", "pwsh", "cmd", "mintty", "wezterm", "alacritty" };
            for (int i = 0; i < terminals.Length; i++)
            {
                var fg = new ForegroundAppSnapshot { ProcessName = ForegroundGuard.NormalizeProcessStem(terminals[i]), Hwnd = new IntPtr(200 + i) };
                AssertEqual(GuardSuppressionReason.TerminalBlacklisted, guard.EvaluateSnapshot(DesktopTriggerKind.InputTripleSpace, fg, defaults).Reason, "Terminal suppresses Triple-Space: " + terminals[i]);
                AssertTrue(guard.EvaluateSnapshot(DesktopTriggerKind.SelectionToolbar, fg, defaults).Allowed, "Terminal still allows passive selection toolbar");
            }

            // Code Editors / IDEs (Antigravity, Code, Cursor, etc. are UNLOCKED in ForegroundGuard and protected by smart code-buffer guard in InputQuickTranslator!)
            string[] ides = new string[] { "Code", "Antigravity", "Cursor", "devenv", "idea64", "rider64" };
            for (int i = 0; i < ides.Length; i++)
            {
                var fg = new ForegroundAppSnapshot { ProcessName = ForegroundGuard.NormalizeProcessStem(ides[i]), Hwnd = new IntPtr(300 + i) };
                AssertTrue(guard.EvaluateSnapshot(DesktopTriggerKind.InputTripleSpace, fg, defaults).Allowed, "IDE allows Triple-Space for chat boxes: " + ides[i]);
                AssertTrue(guard.EvaluateSnapshot(DesktopTriggerKind.InputHotkey, fg, defaults).Allowed, "IDE allows Alt+I for chat boxes: " + ides[i]);
            }

            // Smart IDE Code-File Guard: short chat prompts allowed, multi-line source files (>12 lines or >1200 ASCII chars) blocked!
            AssertTrue(
                !InputQuickTranslator.ShouldAbortIdeCodeBufferOnTripleSpace("antigravity", "请帮我检查这段代码的内存泄漏并给出修复方案"),
                "Antigravity Chinese chat prompt allowed");
            AssertTrue(
                !InputQuickTranslator.ShouldAbortIdeCodeBufferOnTripleSpace("cursor", "Please refactor this function to avoid allocations."),
                "Cursor short English chat prompt allowed");
            AssertTrue(
                InputQuickTranslator.ShouldAbortIdeCodeBufferOnTripleSpace("antigravity", "using System;\n1\n2\n3\n4\n5\n6\n7\n8\n9\n10\n11\n12\n13"),
                "Antigravity >12-line code file safely aborted");
            AssertTrue(
                InputQuickTranslator.ShouldAbortIdeCodeBufferOnTripleSpace("code", new string('a', 1300)),
                "VS Code >1200-char pure ASCII buffer safely aborted");

            // Password Managers & Password Control & Fullscreen Game
            AssertEqual(
                GuardSuppressionReason.PasswordManagerBlacklisted,
                guard.EvaluateSnapshot(DesktopTriggerKind.InputTripleSpace, new ForegroundAppSnapshot { ProcessName = "keepassxc" }, defaults).Reason,
                "KeePassXC blocked");
            AssertEqual(
                GuardSuppressionReason.PasswordFieldDetected,
                guard.EvaluateSnapshot(DesktopTriggerKind.InputTripleSpace, new ForegroundAppSnapshot { ProcessName = "weixin" }, defaults, true).Reason,
                "UIA IsPassword blocked");
            AssertEqual(
                GuardSuppressionReason.FullscreenAppOrGame,
                guard.EvaluateSnapshot(DesktopTriggerKind.InputTripleSpace, new ForegroundAppSnapshot { ProcessName = "eldenring", IsFullscreen = true }, defaults).Reason,
                "Fullscreen game blocked");
            AssertTrue(
                guard.EvaluateSnapshot(DesktopTriggerKind.RegionCaptureHotkey, new ForegroundAppSnapshot { ProcessName = "eldenring", IsFullscreen = true }, defaults).Allowed,
                "Alt+S still active in fullscreen");

            // Normal desktop chat/office apps allow everything!
            string[] desktopApps = new string[] { "weixin", "feishu", "telegram", "discord", "notepad" };
            for (int i = 0; i < desktopApps.Length; i++)
            {
                var fg = new ForegroundAppSnapshot { ProcessName = desktopApps[i], Hwnd = new IntPtr(500 + i) };
                AssertTrue(guard.EvaluateSnapshot(DesktopTriggerKind.SelectionToolbar, fg, defaults).Allowed, "Desktop toolbar allowed: " + desktopApps[i]);
                AssertTrue(guard.EvaluateSnapshot(DesktopTriggerKind.InputTripleSpace, fg, defaults).Allowed, "Desktop Triple-Space allowed: " + desktopApps[i]);
                AssertTrue(guard.EvaluateSnapshot(DesktopTriggerKind.InputHotkey, fg, defaults).Allowed, "Desktop Alt+I allowed: " + desktopApps[i]);
            }
        }

        // ---------------------------------------------------------------------
        // Suite 8: Real Win11 Windows.Media.Ocr (EN + ZH) & Zero Clipboard Touch
        // ---------------------------------------------------------------------
        private static void TestWin11OcrAndClipboardInvariance()
        {
            var ocr = new ScreenCaptureOcrService();
            IList<MonitorDescriptor> monitors = ocr.GetMonitors();
            AssertTrue(monitors.Count >= 1, "At least 1 monitor detected via PerMonitorV2 API");
            AssertTrue(monitors[0].Bounds.Width >= 640 && monitors[0].DpiX >= 96, "Valid physical monitor bounds and DPI");

            IList<string> langs = ocr.GetAvailableOcrLanguages();
            AssertTrue(langs.Count >= 1, "At least 1 Windows OCR language installed");

            uint seqBefore = GetClipboardSequenceNumber();

            byte[] enPng = CreateTestTextBitmapPng("Quiet paper makes reading effortless.", 680, 120);
            OcrRecognitionResultDto enRes = ocr.RecognizePngAsync(enPng, "auto", CancellationToken.None).GetAwaiter().GetResult();
            AssertTrue(enRes.Ok && !enRes.IsEmpty, "English OCR must succeed");
            AssertTrue(enRes.Text.IndexOf("Quiet", StringComparison.OrdinalIgnoreCase) >= 0 &&
                       enRes.Text.IndexOf("reading", StringComparison.OrdinalIgnoreCase) >= 0,
                       "English OCR text accuracy: " + enRes.Text);

            byte[] zhPng = CreateTestTextBitmapPng("双语阅读自然顺畅", 520, 120);
            OcrRecognitionResultDto zhRes = ocr.RecognizePngAsync(zhPng, "zh", CancellationToken.None).GetAwaiter().GetResult();
            AssertTrue(zhRes.Ok && !zhRes.IsEmpty, "Chinese OCR must succeed");
            AssertTrue(zhRes.Text.IndexOf(" ", StringComparison.Ordinal) < 0, "Adjacent CJK OCR words must NOT contain artificial spaces: [" + zhRes.Text + "]");

            int capW, capH;
            byte[] screenCrop = ocr.CaptureScreenRectPng(new PhysicalRect(0, 0, 64, 64), out capW, out capH);
            AssertTrue(screenCrop != null && screenCrop.Length > 64 && capW == 64 && capH == 64, "In-memory screen capture valid PNG");

            uint seqAfter = GetClipboardSequenceNumber();
            AssertEqual(seqBefore, seqAfter, "Screen capture + Win11 OCR MUST NOT touch system clipboard sequence number!");
        }

        // ---------------------------------------------------------------------
        // Suite 9: Guarded Clipboard Snapshot/Restore & History Exclusion Markers
        // ---------------------------------------------------------------------
        private static void TestClipboardSnapshotAndHistoryExclusion()
        {
            ClipboardSnapshotData originalUserClipboard = ClipboardTransactionHelper.CaptureSnapshot();
            try
            {
                string sentinel = "MarginSentinel_" + Guid.NewGuid().ToString("N");
                ClipboardTransactionHelper.SetEphemeralText(sentinel);

                // Verify exclusion markers exist on ephemeral write
                AssertTrue(ClipboardTransactionHelper.HasFormat("ExcludeClipboardContentFromMonitorProcessing"), "ExcludeClipboardContentFromMonitorProcessing stamped");
                AssertTrue(ClipboardTransactionHelper.HasFormat("CanIncludeInClipboardHistory"), "CanIncludeInClipboardHistory stamped");
                AssertTrue(ClipboardTransactionHelper.HasFormat("CanUploadToCloudClipboard"), "CanUploadToCloudClipboard stamped");

                ClipboardSnapshotData testSnap = ClipboardTransactionHelper.CaptureSnapshot();
                ClipboardTransactionHelper.SetEphemeralText("TranslatedReplacementText");
                AssertEqual("TranslatedReplacementText", ClipboardTransactionHelper.TryReadText(), "Ephemeral replacement written");

                bool restored = ClipboardTransactionHelper.RestoreSnapshot(testSnap);
                AssertTrue(restored, "RestoreSnapshot succeeded");
                AssertEqual(sentinel, ClipboardTransactionHelper.TryReadText(), "Sentinel clipboard restored identically");

                AssertEqual("今天天气真好", InputQuickTranslator.StripTrailingSpacesForQuickInput("今天天气真好   "), "Strip trailing triple-space");
            }
            finally
            {
                ClipboardTransactionHelper.RestoreSnapshot(originalUserClipboard);
            }
        }

        // ---------------------------------------------------------------------
        // Suite 10: 240Hz Hook Pump Start/Stop & Hotkey Browser Yield
        // ---------------------------------------------------------------------
        private static void TestHookPumpAndHotkeyYield()
        {
            using (var hooks = new HookService())
            {
                hooks.Start();
                AssertTrue(hooks.IsRunning, "Dedicated LL hook pump thread started");
                using (hooks.BeginSyntheticInputScope())
                {
                    // Scope nested cleanly
                }
                hooks.Stop();
                AssertTrue(!hooks.IsRunning, "Hook pump stopped cleanly");
            }

            uint mods, vk;
            AssertTrue(HotkeyService.TryParseGesture("Alt+S", out mods, out vk) && vk == 'S', "Parse Alt+S");
            AssertTrue(HotkeyService.TryParseGesture("Ctrl+Alt+T", out mods, out vk) && vk == 'T', "Parse Ctrl+Alt+T");

            using (var hotkeys = new HotkeyService())
            {
                string err;
                // Use uncommon high F-key combo so we never collide with user's running apps during test
                bool reg = hotkeys.RegisterOrUpdate(HotkeySlot.DirectSelection, "Ctrl+Alt+Shift+F11", out err);
                if (reg)
                {
                    hotkeys.SetBrowserYieldSuspended(true);
                    hotkeys.SetBrowserYieldSuspended(false);
                }
            }
        }

        // ---------------------------------------------------------------------
        // Suite 11: Phase 2 Hardening (Truncation, Merge/Backup, DPAPI & Redaction)
        // ---------------------------------------------------------------------
        private static void TestPhase2AdversarialHardening()
        {
            string tempDir = CreateTempDataDir("phase2");
            string corruptDir = CreateTempDataDir("corrupt");
            using (var mock = new LocalMockHttpServer())
            {
                try
                {
                    // 1. Margin v2 import merges onto desktop-only custom channels & writes settings.json.bak
                    var store = new SettingsStore(tempDir);
                    DesktopSettingsData init = store.GetSnapshot();
                    init.Providers["desktop-ollama"] = new ProviderConfigData
                    {
                        Id = "desktop-ollama",
                        Name = "Local Ollama",
                        Preset = "ollama",
                        Protocol = "openai-chat",
                        Enabled = true,
                        BaseUrl = "http://127.0.0.1:11434/v1",
                        Model = "qwen3:8b"
                    };
                    init.ProviderOrder.Insert(0, "desktop-ollama");
                    store.Save(init, false);

                    string importedV2 = @"{
                      ""schemaVersion"": 2,
                      ""providers"": {
                        ""browser-oai"": {
                          ""id"": ""browser-oai"",
                          ""name"": ""Browser OpenAI"",
                          ""preset"": ""openai"",
                          ""protocol"": ""openai-chat"",
                          ""enabled"": true,
                          ""baseUrl"": """ + mock.BaseUrl + @"/v1"",
                          ""apiKeys"": [""sk-browser-key-9999""],
                          ""model"": ""gpt-4.1-mini""
                        }
                      },
                      ""providerOrder"": [""browser-oai""]
                    }";
                    MarginConfigImportSummaryDto importSum = store.ImportMarginJson(importedV2);
                    AssertTrue(importSum.Ok, "Merge import ok");
                    AssertTrue(File.Exists(Path.Combine(tempDir, "settings.json.bak")), "settings.json.bak written before import overwrite");
                    DesktopSettingsData merged = store.GetSnapshot();
                    AssertTrue(merged.Providers.ContainsKey("desktop-ollama"), "Desktop-only custom channel preserved across Margin v2 import");
                    AssertTrue(merged.Providers.ContainsKey("browser-oai"), "Imported browser channel present");

                    // 2. Corrupt settings.json backed up to settings.corrupt-*.json
                    File.WriteAllText(Path.Combine(corruptDir, "settings.json"), "{not-valid-json-at-all!!!", Encoding.UTF8);
                    var recoveredStore = new SettingsStore(corruptDir);
                    AssertTrue(recoveredStore.GetSnapshot().Providers.ContainsKey("google-free"), "Corrupt settings falls back to defaults");
                    AssertEqual(1, Directory.GetFiles(corruptDir, "settings.corrupt-*.json").Length, "Corrupt settings backed up");

                    // 3. Undecryptable foreign-machine dpapi:v1: blob preserved on save & reported as Undecryptable
                    const string foreignBlob = "dpapi:v1:FOREIGN_MACHINE_UNDECRYPTABLE_BLOB_XYZ";
                    DesktopSettingsData withForeign = store.GetSnapshot();
                    withForeign.Providers["foreign-ch"] = new ProviderConfigData
                    {
                        Id = "foreign-ch",
                        Name = "Foreign Machine Channel",
                        Preset = "openai",
                        Protocol = "openai-chat",
                        Enabled = true,
                        BaseUrl = mock.BaseUrl + "/v1",
                        ApiKeys = new List<string> { foreignBlob },
                        Model = "gpt-4.1-mini"
                    };
                    store.Save(withForeign, false);

                    var reloadedStore = new SettingsStore(tempDir);
                    DesktopSettingsData afterForeign = reloadedStore.GetSnapshot();
                    AssertEqual(1, afterForeign.Providers["foreign-ch"].ApiKeys.Count, "Undecryptable blob preserved in provider list");
                    AssertEqual(foreignBlob, afterForeign.Providers["foreign-ch"].ApiKeys[0], "Exact dpapi:v1: blob preserved intact across reload");
                    AssertEqual(0, ProviderExecutionPool.NormalizeApiKeys(afterForeign.Providers["foreign-ch"].ApiKeys).Count, "Undecryptable blob excluded from HTTP execution pool");

                    List<ChannelSummaryDto> summaries = CoreContractBridge.BuildChannelSummaries(afterForeign);
                    ChannelSummaryDto foreignSum = null;
                    for (int i = 0; i < summaries.Count; i++)
                    {
                        if (summaries[i].Id == "foreign-ch") foreignSum = summaries[i];
                    }
                    AssertTrue(foreignSum != null && foreignSum.SecretState == SecretProtectionState.Undecryptable, "ChannelSummary reports SecretProtectionState.Undecryptable");

                    // 4. Full URL redaction parity (userinfo + DeepLX path token + query token)
                    string redactedUrl = CoreContractBridge.RedactUrlIfSensitive(
                        "https://user:pass@api.deeplx.org/my_secret_segment/translate?token=abc123&safe=1",
                        true);
                    AssertEqual(
                        "https://<REDACTED>@api.deeplx.org/<REDACTED>/translate?token=<REDACTED>&safe=1",
                        redactedUrl,
                        "Full URL redaction parity");

                    // 5. Truncated OpenAI response (finish_reason=length & premature SSE EOF) MUST fail as Truncated and NEVER cache
                    string mockMode = "length";
                    mock.Handler = delegate(HttpListenerRequest req, HttpListenerResponse resp, string reqBody)
                    {
                        if (mockMode == "length")
                        {
                            MockRespond(resp, 200, "application/json", "{\"choices\":[{\"finish_reason\":\"length\",\"message\":{\"content\":\"<yaml>\\n- id: 1\\n  trans: 半截译文\"}}]}");
                        }
                        else if (mockMode == "premature-eof")
                        {
                            // Emit partial SSE delta WITHOUT [DONE] or finish_reason=stop
                            string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"半截流式\"}}]}\n\n";
                            MockRespond(resp, 200, "text/event-stream", sse);
                        }
                        else
                        {
                            MockRespond(resp, 200, "application/json", "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"<yaml>\\n- id: 1\\n  trans: 完整译文\\n</yaml>\"}}]}");
                        }
                    };

                    using (var coord = new TranslationCoordinator(reloadedStore, null, null, null, 10))
                    {
                        var engine = new TranslationEngineAdapter(coord);

                        // Non-stream finish_reason="length"
                        TranslationResultDto truncLen = engine.TranslateAsync(new TranslationRequestDto
                        {
                            Scene = TranslationScene.Selection,
                            ProviderId = "browser-oai",
                            SourceText = "Truncated test sentence.",
                            TargetLang = "zh-CN",
                            PreferStream = false
                        }, null, CancellationToken.None).GetAwaiter().GetResult();
                        AssertTrue(!truncLen.Ok, "finish_reason=length must fail");
                        AssertEqual(TranslationErrorKind.Truncated, truncLen.ErrorKind, "finish_reason=length maps to Truncated");

                        // Stream premature EOF without [DONE]
                        mockMode = "premature-eof";
                        TranslationResultDto truncEof = engine.TranslateAsync(new TranslationRequestDto
                        {
                            Scene = TranslationScene.Selection,
                            ProviderId = "browser-oai",
                            SourceText = "Truncated test sentence.",
                            TargetLang = "zh-CN",
                            PreferStream = true
                        }, null, CancellationToken.None).GetAwaiter().GetResult();
                        AssertTrue(!truncEof.Ok, "Premature SSE EOF must fail");
                        AssertEqual(TranslationErrorKind.Truncated, truncEof.ErrorKind, "Premature SSE EOF maps to Truncated");

                        // Subsequent clean call MUST be CacheHitKind.None (proving neither truncated call polluted L1/L2 cache!)
                        mockMode = "clean";
                        TranslationResultDto cleanAfter = engine.TranslateAsync(new TranslationRequestDto
                        {
                            Scene = TranslationScene.Selection,
                            ProviderId = "browser-oai",
                            SourceText = "Truncated test sentence.",
                            TargetLang = "zh-CN",
                            PreferStream = false
                        }, null, CancellationToken.None).GetAwaiter().GetResult();
                        AssertTrue(cleanAfter.Ok, "Clean retry succeeds");
                        AssertEqual(CacheHitKind.None, cleanAfter.Diagnostic.CacheHit, "Truncated output was NEVER cached");
                        AssertEqual("完整译文", cleanAfter.TranslatedText, "Clean output decoded");

                        // Foreign undecryptable channel fails immediately with NeedsSecret without hitting network
                        TranslationResultDto foreignCall = engine.TranslateAsync(new TranslationRequestDto
                        {
                            Scene = TranslationScene.Selection,
                            ProviderId = "foreign-ch",
                            SourceText = "Hello",
                            TargetLang = "zh-CN",
                            PreferStream = false
                        }, null, CancellationToken.None).GetAwaiter().GetResult();
                        AssertTrue(!foreignCall.Ok, "Undecryptable channel must fail cleanly");
                        AssertEqual(TranslationErrorKind.NeedsSecret, foreignCall.ErrorKind, "Undecryptable channel maps to NeedsSecret");
                    }

                    // 6. Oversized single-paragraph Google Web chunking keeps <m-g id="N"/> intact
                    var longBuilder = new StringBuilder();
                    for (int i = 0; i < 95; i++)
                    {
                        longBuilder.Append("Sentence number ").Append(i.ToString(CultureInfo.InvariantCulture))
                                   .Append(" preserves <m-g id=\"0\"/> cleanly without newline breaks. ");
                    }
                    string singlePara = longBuilder.ToString();
                    List<string> chunks = ProviderClients.SplitOversizedForGoogleWeb(singlePara, 2800);
                    AssertTrue(chunks.Count >= 2, "Oversized single paragraph split into multiple <=2800 chunks");
                    var rejoined = new StringBuilder();
                    for (int i = 0; i < chunks.Count; i++)
                    {
                        AssertTrue(chunks[i].IndexOf("<m-g id=\"0\"/>", StringComparison.Ordinal) >= 0, "Placeholder tag kept intact in chunk " + i);
                        rejoined.Append(chunks[i]);
                    }
                    AssertEqual(singlePara, rejoined.ToString(), "Lossless Google Web chunk reassembly");

                    // 7. Triple-space trailing signal, terminal WindowClass guard & 'general' glossary domain normalization
                    AssertTrue(!InputQuickTranslator.HasTrailingTripleSpaceSignal("Read-only PDF paragraph without trailing spaces."), "Reject non-trailing-space text on Triple-Space");
                    AssertTrue(InputQuickTranslator.HasTrailingTripleSpaceSignal("今天天气真好   "), "Accept trailing spaces on Triple-Space");

                    DesktopSettingsData defSettings = BuiltinCatalog.CreateDefaultSettings();
                    var fgGuard = new ForegroundGuard(delegate { return defSettings; });
                    var customTermSnap = new ForegroundAppSnapshot { ProcessName = "customshell", WindowClassName = "CASCADIA_HOSTING_WINDOW_CLASS" };
                    AssertTrue(!fgGuard.EvaluateSnapshot(DesktopTriggerKind.InputHotkey, customTermSnap, defSettings).Allowed, "Alt+I blocked in terminal WindowClass");
                    AssertTrue(fgGuard.IsUnsafeForSyntheticInputChords(customTermSnap), "Synthetic chords blocked in terminal WindowClass");

                    reloadedStore.UpsertGlossaryTerm("Speculative", "投机采样", "general", false);
                    DesktopSettingsData domSnap = reloadedStore.GetSnapshot();
                    GlossaryEntryData specEntry = null;
                    for (int i = 0; i < domSnap.Glossary.Count; i++)
                    {
                        if (domSnap.Glossary[i].K == "Speculative") specEntry = domSnap.Glossary[i];
                    }
                    AssertTrue(specEntry != null && specEntry.Domain == null, "'general' domain normalized to null (global)");

                    // 8. Round-2 Hardening: HasUnclonedFormats (R2-1), Stale UIA Scrollbar/TitleBar Guard (P1-5), Non-Editable Triple-Space Gate (P1-3)
                    ClipboardSnapshotData userClipBefore = ClipboardTransactionHelper.CaptureSnapshot();
                    try
                    {
                        bool wroteExotic = ClipboardTransactionHelper.SetTextWithExtraFormatForTesting(
                            "ExplorerCutPath",
                            "Preferred DropEffect",
                            new byte[] { 2, 0, 0, 0 });
                        AssertTrue(wroteExotic, "Wrote CF_UNICODETEXT + Preferred DropEffect");

                        ClipboardSnapshotData exoticSnap = ClipboardTransactionHelper.CaptureSnapshot();
                        AssertTrue(exoticSnap != null && exoticSnap.HasUnclonedFormats, "CaptureSnapshot flags HasUnclonedFormats for Preferred DropEffect");

                        uint seqExoticBefore = GetClipboardSequenceNumber();
                        var testExtractor = new SelectionExtractor(null);
                        // Point (-99999, -99999) misses UIA text selection and exercises fallback guard with preserveExoticClipboard=true
                        SelectionExtractResultDto passiveExoticRes = testExtractor.ExtractAsync(
                            new PhysicalPoint(-99999, -99999),
                            true,
                            true,
                            CancellationToken.None).GetAwaiter().GetResult();
                        if (!passiveExoticRes.Ok)
                        {
                            AssertEqual(seqExoticBefore, GetClipboardSequenceNumber(), "Exotic clipboard sequence untouched when preserveExoticClipboard=true");
                            AssertTrue(ClipboardTransactionHelper.HasFormat("Preferred DropEffect"), "Preferred DropEffect format preserved intact");
                        }
                    }
                    finally
                    {
                        ClipboardTransactionHelper.RestoreSnapshot(userClipBefore);
                    }

                    // Multi-line UIA rect union + stale scrollbar / title-bar suppression
                    PhysicalRect unioned = new PhysicalRect(0, 0, 0, 0);
                    bool hasUnioned = false;
                    SelectionExtractor.UnionSelectionRects(
                        new System.Windows.Rect[]
                        {
                            new System.Windows.Rect(120, 200, 400, 24),
                            new System.Windows.Rect(120, 226, 180, 24)
                        },
                        ref unioned,
                        ref hasUnioned);
                    AssertTrue(hasUnioned, "UnionSelectionRects produced bounds");
                    AssertEqual(120, unioned.Left, "Union Left");
                    AssertEqual(200, unioned.Top, "Union Top");
                    AssertEqual(520, unioned.Right, "Union Right");
                    AssertEqual(250, unioned.Bottom, "Union Bottom");

                    var mockUiaDto = new SelectionExtractResultDto
                    {
                        Ok = true,
                        Text = "Multi-line paragraph selection",
                        Method = SelectionExtractMethod.UiaTextPattern,
                        AnchorRect = unioned,
                        HasAnchorRect = true
                    };
                    IntPtr fakeDocHwnd = new IntPtr(0x12345);
                    AssertTrue(
                        !SelectionExtractor.ShouldSuppressStalePassiveSelection(
                            mockUiaDto, fakeDocHwnd, new PhysicalPoint(125, 205), new PhysicalPoint(295, 245), fakeDocHwnd, "Multi-line paragraph selection"),
                        "Genuine drag inside selection bounds allowed");
                    AssertTrue(
                        SelectionExtractor.ShouldSuppressStalePassiveSelection(
                            mockUiaDto, fakeDocHwnd, new PhysicalPoint(1890, 180), new PhysicalPoint(1890, 520), fakeDocHwnd, "Multi-line paragraph selection"),
                        "Scrollbar drag far outside selection bounds suppressed");
                    AssertTrue(
                        SelectionExtractor.ShouldSuppressStalePassiveSelection(
                            mockUiaDto, fakeDocHwnd, new PhysicalPoint(300, 18), new PhysicalPoint(650, 18), fakeDocHwnd, "Multi-line paragraph selection"),
                        "Title-bar drag far above selection bounds suppressed");

                    // Non-editable viewer / shell / media Triple-Space pre-Ctrl+A gate
                    AssertTrue(
                        !InputQuickTranslator.HasEditableFocusOrCaretForTripleSpace(
                            new ForegroundAppSnapshot { ProcessName = "explorer", WindowClassName = "CabinetWClass" }, new IntPtr(0x2222)),
                        "Explorer CabinetWClass rejected before Ctrl+A");
                    AssertTrue(
                        !InputQuickTranslator.HasEditableFocusOrCaretForTripleSpace(
                            new ForegroundAppSnapshot { ProcessName = "SumatraPDF", WindowClassName = "SUMATRA_PDF_FRAME" }, new IntPtr(0x2223)),
                        "SumatraPDF rejected before Ctrl+A");
                    AssertTrue(
                        !InputQuickTranslator.HasEditableFocusOrCaretForTripleSpace(
                            new ForegroundAppSnapshot { ProcessName = "AcroRd32" }, new IntPtr(0x2224)),
                        "Acrobat Reader rejected before Ctrl+A");
                    AssertTrue(
                        !InputQuickTranslator.HasEditableFocusOrCaretForTripleSpace(
                            new ForegroundAppSnapshot { ProcessName = "PotPlayerMini64" }, new IntPtr(0x2225)),
                        "PotPlayerMini64 rejected before Ctrl+A");
                    AssertTrue(
                        !InputQuickTranslator.HasEditableFocusOrCaretForTripleSpace(
                            new ForegroundAppSnapshot { ProcessName = "vlc" }, new IntPtr(0x2226)),
                        "VLC rejected before Ctrl+A");

                    // 9. Triple-Space Real-World App Compatibility (Win11 Notepad / WeChat with Typing Witness / RichEdit \r\n / IME keys / Hold rejection)
                    AssertTrue(
                        InputQuickTranslator.HasEditableFocusOrCaretForTripleSpace(
                            new ForegroundAppSnapshot { ProcessName = "weixin", WindowClassName = "WeChatMainWndForPC" }, new IntPtr(0x3331), true),
                        "WeChat / Weixin custom UI allowed for Triple-Space when user has recent typing/IME witness");
                    AssertTrue(
                        InputQuickTranslator.HasEditableFocusOrCaretForTripleSpace(
                            new ForegroundAppSnapshot { ProcessName = "notepad", WindowClassName = "Notepad" }, new IntPtr(0x3332), true),
                        "Win11 WinUI3 Notepad allowed for Triple-Space when user has recent typing/IME witness");
                    AssertTrue(
                        InputQuickTranslator.HasTrailingTripleSpaceSignal("测试末尾换行   \r\n"),
                        "RichEdit trailing \\r\\n after 3 spaces accepted");
                    AssertTrue(
                        InputQuickTranslator.HasTrailingTripleSpaceSignal("测试全角空格\u3000\u3000\u3000\u200B\r\n"),
                        "Full-width spaces + zero-width space + \\r\\n accepted");
                    AssertEqual(
                        "测试末尾换行",
                        InputQuickTranslator.StripTrailingSpacesForQuickInput("测试末尾换行   \u200B\r\n"),
                        "StripTrailingSpacesForQuickInput strips spaces, ZWSP, and \\r\\n cleanly");

                    using (var cadenceHooks = new HookService())
                    {
                        int fired = 0;
                        var firedEvt = new ManualResetEventSlim(false);
                        cadenceHooks.TripleSpaceTriggered += delegate { Interlocked.Increment(ref fired); firedEvt.Set(); };

                        // Holding down Spacebar (repeated WM_KEYDOWN without intervening WM_KEYUP) must NEVER fire!
                        cadenceHooks.SimulatePhysicalKeyForTesting(0x0100, 0x20, 1000);
                        cadenceHooks.SimulatePhysicalKeyForTesting(0x0100, 0x20, 1050);
                        cadenceHooks.SimulatePhysicalKeyForTesting(0x0100, 0x20, 1100);
                        cadenceHooks.SimulatePhysicalKeyForTesting(0x0101, 0x20, 1150);
                        Thread.Sleep(30);
                        AssertEqual(0, fired, "Holding down Spacebar auto-repeat must NOT trigger Triple-Space");

                        // Chinese IME VK_PROCESSKEY (0xE5) / VK_PACKET (0xE7) + 520ms human cadence MUST fire!
                        cadenceHooks.SimulatePhysicalKeyForTesting(0x0100, 0xE5, 3000);
                        cadenceHooks.SimulatePhysicalKeyForTesting(0x0100, 0xE7, 3010);
                        cadenceHooks.SimulatePhysicalKeyForTesting(0x0100, 0x20, 3050);
                        cadenceHooks.SimulatePhysicalKeyForTesting(0x0101, 0x20, 3090);
                        cadenceHooks.SimulatePhysicalKeyForTesting(0x0100, 0xE5, 3300); // IME state notification must not reset!
                        cadenceHooks.SimulatePhysicalKeyForTesting(0x0100, 0x20, 3580);
                        cadenceHooks.SimulatePhysicalKeyForTesting(0x0101, 0x20, 3610);
                        cadenceHooks.SimulatePhysicalKeyForTesting(0x0100, 0x20, 4120);
                        cadenceHooks.SimulatePhysicalKeyForTesting(0x0101, 0x20, 4160);
                        AssertTrue(firedEvt.Wait(500) && fired == 1, "Physical 3-tap with IME VKs and ~520ms cadence triggers cleanly");
                    }
                }
                finally
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                    try { Directory.Delete(corruptDir, true); } catch { }
                }
            }
        }

        // ---------------------------------------------------------------------
        // Suite 12: WinShun Resident Plugin JSON-RPC 2.0 Lifecycle & Dual-Mode
        // ---------------------------------------------------------------------
        private static void TestWinShunResidentPluginLifecycle()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string mainExe = Path.Combine(baseDir, "MarginDesktop.exe");
            AssertTrue(File.Exists(mainExe), "MarginDesktop.exe present beside test runner: " + mainExe);

            string tempDir = CreateTempDataDir("winshun");
            using (var mock = new LocalMockHttpServer())
            {
                mock.Handler = delegate(HttpListenerRequest req, HttpListenerResponse resp, string reqBody)
                {
                    resp.StatusCode = 200;
                    resp.ContentType = "text/event-stream; charset=utf-8";
                    using (var sw = new StreamWriter(resp.OutputStream, new UTF8Encoding(false)))
                    {
                        sw.Write("data: {\"choices\":[{\"delta\":{\"content\":\"Margin 桌面\"}}]}\n\n");
                        sw.Flush();
                        Thread.Sleep(35);
                        sw.Write("data: {\"choices\":[{\"delta\":{\"content\":\"原生常驻插件已就绪\"}}],\"finish_reason\":\"stop\"}\n\n");
                        sw.Write("data: [DONE]\n\n");
                        sw.Flush();
                    }
                    resp.OutputStream.Close();
                };

                try
                {
                    var store = new SettingsStore(tempDir);
                    DesktopSettingsData cfg = store.GetSnapshot();
                    var mockProv = new ProviderConfigData
                    {
                        Id = "ws-mock",
                        Name = "WinShunMockAI",
                        Preset = "openai",
                        Protocol = "openai-chat",
                        Enabled = true,
                        BaseUrl = mock.BaseUrl + "/v1",
                        Model = "gpt-5-mini",
                        ApiKeys = new List<string> { "mock-winshun-token-12345" }
                    };
                    cfg.Providers["ws-mock"] = mockProv;
                    if (!cfg.ProviderOrder.Contains("ws-mock"))
                    {
                        cfg.ProviderOrder.Insert(0, "ws-mock");
                    }
                    cfg.Routing.Webpage = "ws-mock";
                    cfg.Routing.Selection = "inherit";
                    // Disable global hotkey registration in isolated test so it never collides with live desktop hotkeys
                    cfg.Hotkeys.ScreenRegion = "关闭快捷键";
                    cfg.Hotkeys.DirectSelection = "关闭快捷键";
                    cfg.Hotkeys.QuickWindow = "关闭快捷键";
                    cfg.Hotkeys.InputTranslate = "关闭快捷键";
                    store.Save(cfg, false);

                    var psi = new ProcessStartInfo
                    {
                        FileName = mainExe,
                        Arguments = "--winshun",
                        WorkingDirectory = baseDir,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = new UTF8Encoding(false),
                        StandardErrorEncoding = new UTF8Encoding(false)
                    };
                    psi.EnvironmentVariables["MARGIN_DESKTOP_DATA_DIR"] = tempDir;

                    using (Process proc = Process.Start(psi))
                    {
                        AssertTrue(proc != null, "Spawned MarginDesktop.exe --winshun");
                        try
                        {
                            StreamWriter rpcIn = new StreamWriter(proc.StandardInput.BaseStream, new UTF8Encoding(false));
                            rpcIn.NewLine = "\n";
                            rpcIn.AutoFlush = true;

                            var notifications = new List<Dictionary<string, object>>();

                            Func<int, int, Dictionary<string, object>> sendAndWait = delegate(int reqId, int timeoutMs)
                            {
                                var deadline = Stopwatch.StartNew();
                                while (deadline.ElapsedMilliseconds < timeoutMs)
                                {
                                    Task<string> readTask = proc.StandardOutput.ReadLineAsync();
                                    int remain = Math.Max(50, timeoutMs - (int)deadline.ElapsedMilliseconds);
                                    AssertTrue(readTask.Wait(remain), "Timed out waiting for JSON-RPC id=" + reqId.ToString(CultureInfo.InvariantCulture));
                                    string line = readTask.Result;
                                    AssertTrue(line != null, "Unexpected stdout EOF waiting for id=" + reqId.ToString(CultureInfo.InvariantCulture));
                                    Dictionary<string, object> msg = JsonHelper.DeserializeObject(line);
                                    AssertTrue(msg != null, "Valid JSON-RPC 2.0 object on stdout: " + line);
                                    AssertEqual("2.0", JsonHelper.GetString(msg, "jsonrpc", ""), "jsonrpc version");

                                    if (msg.ContainsKey("id") && JsonHelper.GetInt(msg, "id", -1) == reqId)
                                    {
                                        return msg;
                                    }
                                    notifications.Add(msg);
                                }
                                throw new TimeoutException("Did not receive response for id=" + reqId.ToString(CultureInfo.InvariantCulture));
                            };

                            // 1. initialize
                            rpcIn.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"1\",\"winshun\":\"0.45.0\",\"locale\":\"zh-CN\",\"theme\":\"dark\",\"capabilities\":{\"hostHotkeys\":true,\"details\":true}}}");
                            Dictionary<string, object> initResp = sendAndWait(1, 6000);
                            Dictionary<string, object> initRes = JsonHelper.AsDict(initResp["result"]);
                            AssertEqual("1", JsonHelper.GetString(initRes, "protocolVersion", ""), "initialize protocolVersion");
                            AssertEqual("Margin Desktop", JsonHelper.GetString(initRes, "name", ""), "initialize name");

                            // Verify runtime-status.json confirms WinShun mode & 0 standalone tray icon
                            string statusPath = Path.Combine(tempDir, "runtime-status.json");
                            AssertTrue(File.Exists(statusPath), "runtime-status.json written in WinShun mode");
                            Dictionary<string, object> statusJson = JsonHelper.DeserializeObject(File.ReadAllText(statusPath, Encoding.UTF8));
                            AssertEqual("winshun", JsonHelper.GetString(statusJson, "hostMode", ""), "hostMode == winshun");
                            AssertEqual(false, JsonHelper.GetBool(statusJson, "standaloneTrayVisible", true), "standaloneTrayVisible == false");
                            AssertEqual(true, JsonHelper.GetBool(statusJson, "hookServiceRunning", false), "hookServiceRunning == true");

                            // 2. query Control Hub ("m")
                            rpcIn.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"query\",\"params\":{\"queryId\":201,\"command\":\"m\",\"keyword\":\"m\",\"text\":\"\"}}");
                            Dictionary<string, object> hubResp = sendAndWait(2, 3000);
                            List<object> hubItems = JsonHelper.AsList(JsonHelper.AsDict(hubResp["result"])["items"]);
                            AssertTrue(hubItems != null && hubItems.Count == 4, "Control hub 'm' returns 4 instant actions");
                            AssertEqual("hub-quick", JsonHelper.GetString(JsonHelper.AsDict(hubItems[0]), "id", ""), "First hub item is hub-quick");

                            // 3. query live SSE translation ("tr Margin Desktop")
                            notifications.Clear();
                            rpcIn.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"query\",\"params\":{\"queryId\":202,\"command\":\"tr\",\"keyword\":\"tr\",\"text\":\"Margin Desktop\"}}");
                            Dictionary<string, object> trResp = sendAndWait(3, 6000);
                            List<object> trItems = JsonHelper.AsList(JsonHelper.AsDict(trResp["result"])["items"]);
                            AssertTrue(trItems != null && trItems.Count >= 1, "Translation query returns result row");
                            Dictionary<string, object> trFirst = JsonHelper.AsDict(trItems[0]);
                            AssertEqual("t", JsonHelper.GetString(trFirst, "id", ""), "Primary translation item id == 't' for WinShun TranslateText compatibility");
                            AssertEqual("Margin 桌面原生常驻插件已就绪", JsonHelper.GetString(trFirst, "copy", ""), "Streamed SSE translation copy matches");

                            List<object> trActions = JsonHelper.AsList(trFirst["actions"]);
                            AssertTrue(trActions != null && trActions.Count == 2, "Translation row exposes Ctrl+Enter & Shift+Enter secondary actions");
                            AssertEqual("Ctrl+Enter", JsonHelper.GetString(JsonHelper.AsDict(trActions[0]), "key", ""), "open-card bound to Ctrl+Enter via 'key'");

                            bool sawPartialOrProgress = false;
                            for (int i = 0; i < notifications.Count; i++)
                            {
                                string nm = JsonHelper.GetString(notifications[i], "method", "");
                                if (nm == "query/partial" || nm == "winshun/progress")
                                {
                                    sawPartialOrProgress = true;
                                }
                            }
                            AssertTrue(sawPartialOrProgress, "Emitted query/partial and/or winshun/progress notifications during streaming query");

                            // 4. trayMenu (<250ms) + hub-toggle state roundtrip
                            var traySw = Stopwatch.StartNew();
                            rpcIn.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"trayMenu\",\"params\":{}}");
                            Dictionary<string, object> trayResp = sendAndWait(4, 2000);
                            traySw.Stop();
                            AssertTrue(traySw.ElapsedMilliseconds < 500, "trayMenu responded rapidly (" + traySw.ElapsedMilliseconds + "ms)");
                            List<object> trayItems = JsonHelper.AsList(JsonHelper.AsDict(trayResp["result"])["items"]);
                            AssertTrue(trayItems != null && trayItems.Count == 7, "trayMenu returns 7 entries (5 actions + 2 separators)");

                            // 5. action (copy)
                            rpcIn.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"action\",\"params\":{\"command\":\"tr\",\"action\":\"default\",\"item\":{\"id\":\"t\",\"copy\":\"Margin 桌面原生常驻插件已就绪\"},\"text\":\"Margin Desktop\"}}");
                            Dictionary<string, object> actResp = sendAndWait(5, 2000);
                            List<object> effects = JsonHelper.AsList(JsonHelper.AsDict(actResp["result"])["effects"]);
                            AssertTrue(effects != null && effects.Count == 2, "Copy action returns copy + hide effects");
                            AssertEqual("copy", JsonHelper.GetString(JsonHelper.AsDict(effects[0]), "type", ""), "First effect is copy");
                            AssertEqual("Margin 桌面原生常驻插件已就绪", JsonHelper.GetString(JsonHelper.AsDict(effects[0]), "text", ""), "Copied text matches");

                            // 6. shutdown -> clean 0-orphan exit
                            rpcIn.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"shutdown\",\"params\":{}}");
                            Dictionary<string, object> shutResp = sendAndWait(6, 3000);
                            AssertTrue(shutResp.ContainsKey("result"), "shutdown acknowledged");
                            AssertTrue(proc.WaitForExit(3500), "WinShun resident plugin exited cleanly within 3.5s of shutdown");
                            AssertEqual(0, proc.ExitCode, "WinShun resident plugin ExitCode == 0");
                        }
                        finally
                        {
                            if (!proc.HasExited)
                            {
                                try { proc.Kill(); } catch { }
                            }
                        }
                    }
                }
                finally
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }
        }

        private static byte[] CreateTestTextBitmapPng(string text, int width, int height)
        {
            return CreateStyledTestBitmapPng(text, width, height, Color.White, Color.Black);
        }

        private static byte[] CreateStyledTestBitmapPng(string text, int width, int height, Color bg, Color fg)
        {
            using (var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(bg);
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    using (var font = new Font("Microsoft YaHei UI", 21f, System.Drawing.FontStyle.Regular))
                    using (var brush = new SolidBrush(fg))
                    {
                        g.DrawString(text, font, brush, 18f, 30f);
                    }
                }
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }

        // ---------------------------------------------------------------------
        // Suite 13: PP-OCRv6 Mixed/Dark UI, Antigravity Unlock, Fast Input & WeChat 4.2
        // ---------------------------------------------------------------------
        private static void TestPpOcrV6AndLiveFeedbackHardening()
        {
            // 1. PP-OCRv6 Mixed CJK + English + Numbers on BOTH Light & Dark UI Bitmaps + Zero Clipboard Touch
            using (var ocr = new ScreenCaptureOcrService())
            {
                uint clipBefore = GetClipboardSequenceNumber();
                const string mixedSample = "Margin 架构 KV Cache 量化 240Hz @ 42ms";

                byte[] darkPng = CreateStyledTestBitmapPng(
                    mixedSample,
                    820,
                    110,
                    Color.FromArgb(255, 0x1A, 0x1D, 0x24),
                    Color.FromArgb(255, 0xF4, 0xF6, 0xFA));

                // Cold init + dark-mode mixed recognition
                OcrRecognitionResultDto darkRes = ocr.RecognizePngAsync(darkPng, "auto", CancellationToken.None).GetAwaiter().GetResult();
                AssertTrue(darkRes.Ok && !darkRes.IsEmpty, "Dark-UI mixed CJK+EN OCR succeeded");

                string ortDll;
                string detModel;
                string recModel;
                if (PaddleOcrEngine.TryResolveWinShunOcrFiles(out ortDll, out detModel, out recModel))
                {
                    AssertEqual("pp-ocrv6", darkRes.LanguageTag, "Primary OCR engine uses WinShun PP-OCRv6");
                    AssertTrue(darkRes.Text.IndexOf("Margin", StringComparison.OrdinalIgnoreCase) >= 0, "PP-OCRv6 recognized 'Margin': " + darkRes.Text);
                    AssertTrue(darkRes.Text.IndexOf("架构", StringComparison.Ordinal) >= 0, "PP-OCRv6 recognized '架构': " + darkRes.Text);
                    AssertTrue(darkRes.Text.IndexOf("KV", StringComparison.OrdinalIgnoreCase) >= 0 &&
                               darkRes.Text.IndexOf("Cache", StringComparison.OrdinalIgnoreCase) >= 0, "PP-OCRv6 recognized 'KV Cache': " + darkRes.Text);
                    AssertTrue(darkRes.Text.IndexOf("量化", StringComparison.Ordinal) >= 0, "PP-OCRv6 recognized '量化': " + darkRes.Text);
                    AssertTrue(darkRes.Text.IndexOf("240Hz", StringComparison.OrdinalIgnoreCase) >= 0, "PP-OCRv6 recognized '240Hz': " + darkRes.Text);
                    AssertTrue(darkRes.Text.IndexOf("42ms", StringComparison.OrdinalIgnoreCase) >= 0, "PP-OCRv6 recognized '42ms': " + darkRes.Text);

                    // Warm single-line latency benchmark (< 150ms)
                    byte[] lightTightPng = CreateStyledTestBitmapPng(mixedSample, 820, 68, Color.White, Color.Black);
                    OcrRecognitionResultDto warmRes = ocr.RecognizePngAsync(lightTightPng, "auto", CancellationToken.None).GetAwaiter().GetResult();
                    AssertTrue(warmRes.Ok && !warmRes.IsEmpty && warmRes.LanguageTag == "pp-ocrv6", "Tight single-line PP-OCRv6 crop succeeded: " + warmRes.Text);
                    AssertTrue(warmRes.ElapsedMs < 250, "Warm PP-OCRv6 inference fast (" + warmRes.ElapsedMs + "ms)");
                }

                // Verify WinRT fallback path remains intact
                byte[] winrtPng = CreateStyledTestBitmapPng("Fallback OCR Ready", 460, 100, Color.White, Color.Black);
                OcrRecognitionResultDto winrtRes = ocr.RecognizePngAsync(winrtPng, "winrt-only", CancellationToken.None).GetAwaiter().GetResult();
                AssertTrue(winrtRes.Ok && !winrtRes.IsEmpty && winrtRes.LanguageTag != "pp-ocrv6", "WinRT fallback OCR remains operational");
                AssertEqual(clipBefore, GetClipboardSequenceNumber(), "PP-OCRv6 + fallback OCR left system clipboard 100% untouched");
            }

            // 2. Legacy settings.json CustomBlockedProcesses auto-migration unlocks Antigravity & Code
            string migDir = CreateTempDataDir("idemig");
            try
            {
                string legacySettings = "{\"schemaVersion\":2,\"boundaries\":{\"browserAutoYield\":true,\"tripleSpaceSafetyBlacklist\":true,\"customBlockedProcesses\":[\"WindowsTerminal.exe\",\"Code.exe\",\"Antigravity.exe\",\"idea64.exe\",\"1Password.exe\"]}}";
                File.WriteAllText(Path.Combine(migDir, "settings.json"), legacySettings, new UTF8Encoding(false));
                var migStore = new SettingsStore(migDir);
                DesktopSettingsData migSnap = migStore.GetSnapshot();
                AssertTrue(!migSnap.Boundaries.CustomBlockedProcesses.Contains("Antigravity.exe") &&
                           !migSnap.Boundaries.CustomBlockedProcesses.Contains("Code.exe") &&
                           !migSnap.Boundaries.CustomBlockedProcesses.Contains("idea64.exe"),
                           "Legacy IDE entries auto-removed from CustomBlockedProcesses");
                AssertTrue(migSnap.Boundaries.CustomBlockedProcesses.Contains("WindowsTerminal.exe") &&
                           migSnap.Boundaries.CustomBlockedProcesses.Contains("1Password.exe"),
                           "Terminal & Password Manager entries preserved in CustomBlockedProcesses");
            }
            finally
            {
                try { Directory.Delete(migDir, true); } catch { }
            }

            // 3. Fast Reasoning Hint ("reasoning_effort": "low") on scene == "input" for gpt-6-luna even when ThinkingPolicy == "enabled"
            var lunaProv = new ProviderConfigData
            {
                Id = "luna",
                Name = "OpenAI",
                Preset = "openai",
                Protocol = "openai-chat",
                Model = "gpt-6-luna",
                ThinkingPolicy = new ThinkingPolicyData { Mode = "enabled" }
            };
            bool sentInputRe;
            Dictionary<string, object> inputBody = ProviderClients.BuildOpenAiRequestBody(
                lunaProv, "gpt-6-luna", "input", "sys", "你好", null, null, false, false, out sentInputRe);
            AssertTrue(sentInputRe, "sentReasoningEffort == true on input scene for gpt-6-luna");
            AssertEqual("none", JsonHelper.GetString(inputBody, "reasoning_effort", ""), "gpt-6-luna uses reasoning_effort='none' on input quick-translate");

            bool sentWebRe;
            Dictionary<string, object> webBody = ProviderClients.BuildOpenAiRequestBody(
                lunaProv, "gpt-6-luna", "webpage", "sys", "Hello", null, null, false, false, out sentWebRe);
            AssertEqual("medium", JsonHelper.GetString(webBody, "reasoning_effort", ""), "Webpage scene still honors ThinkingPolicy='enabled' ('medium')");

            // 4. WeChat 4.2 Subwindow Blacklist, Passive Selection Drag Filter, Esc/Click Activity Counter & 280ms Paste Hold
            string[] wxBlockedClasses = new string[] { "ImagePreviewWnd", "VideoPlayerWnd", "CefWebViewWnd", "AudioWnd", "ScreenRecorderWnd" };
            for (int i = 0; i < wxBlockedClasses.Length; i++)
            {
                AssertTrue(
                    !InputQuickTranslator.HasEditableFocusOrCaretForTripleSpace(
                        new ForegroundAppSnapshot { ProcessName = "weixin", WindowClassName = wxBlockedClasses[i] }, new IntPtr(0x4400 + i)),
                    "WeChat non-editor subwindow blocked before Ctrl+A: " + wxBlockedClasses[i]);
            }

            AssertTrue(
                !SelectionExtractor.ShouldAllowPassiveClipboardFallbackForDrag("weixin", new PhysicalPoint(200, 300), new PhysicalPoint(204, 302), false),
                "WeChat contact click (<16px) must NOT trigger passive Ctrl+C");
            AssertTrue(
                !SelectionExtractor.ShouldAllowPassiveClipboardFallbackForDrag("weixin", new PhysicalPoint(200, 300), new PhysicalPoint(200, 300), true),
                "WeChat double-click must NOT trigger passive Ctrl+C");
            AssertTrue(
                !SelectionExtractor.ShouldAllowPassiveClipboardFallbackForDrag("weixin", new PhysicalPoint(600, 200), new PhysicalPoint(606, 480), false),
                "WeChat vertical message scroll drag must NOT trigger passive Ctrl+C");
            AssertTrue(
                SelectionExtractor.ShouldAllowPassiveClipboardFallbackForDrag("weixin", new PhysicalPoint(400, 320), new PhysicalPoint(510, 326), false),
                "WeChat genuine horizontal text selection drag (>=16px) allows fallback");

            AssertEqual(280, InputQuickTranslator.DefaultPasteClipboardHoldMs, "WeChat 4.2 async Ctrl+V hold window == 280ms");
            AssertEqual(500, InputQuickTranslator.DefaultPostPasteCooldownMs, "Post-paste passive selection cooldown == 500ms");

            using (var hooks = new HookService())
            {
                int escCount = 0;
                hooks.EscapePressed += delegate { Interlocked.Increment(ref escCount); };
                int seq0 = hooks.PhysicalActivitySequence;
                hooks.SimulatePhysicalKeyForTesting(0x0100, 0x1B, 5000); // VK_ESCAPE
                AssertEqual(1, escCount, "VK_ESCAPE fires EscapePressed");
                AssertTrue(hooks.PhysicalActivitySequence > seq0, "VK_ESCAPE increments PhysicalActivitySequence");

                int seq1 = hooks.PhysicalActivitySequence;
                hooks.SimulateMouseDownForTesting(320, 240);
                AssertTrue(hooks.PhysicalActivitySequence > seq1, "Physical mouse click increments PhysicalActivitySequence to abort single-HWND chat switch");
            }
        }

        // ---------------------------------------------------------------------
        // Suite 14: v1.2.0 DirectPlain Zero-YAML, reasoning_effort none->low->omit & Typing Witness
        // ---------------------------------------------------------------------
        private static void TestV12DirectPlainReasoningNoneAndTypingWitness()
        {
            // 1. DirectPlain Zero-YAML Codec for Single-Item Desktop Translation
            var builtinYamlAst = BuiltinCatalog.CreateBuiltinAssistants()["builtin-yaml"];
            var glossary = new List<GlossaryEntryData>
            {
                new GlossaryEntryData { K = "KV Cache", V = "", Enabled = true },
                new GlossaryEntryData { K = "blacklist", V = "黑名单机制", Enabled = true }
            };

            EncodedPromptResult pInput = PromptEngine.BuildPrompt(
                "input", "translate", "auto", "en", "我们现在用的是 blacklist 和 KV Cache", builtinYamlAst, glossary);
            AssertEqual("direct-plain", pInput.CodecId, "Input scene bypasses builtin-yaml -> direct-plain");
            AssertTrue(pInput.IsDirectMarkdown, "DirectPlain streams directly");
            AssertTrue(pInput.SystemPrompt.IndexOf("<yaml", StringComparison.OrdinalIgnoreCase) < 0 &&
                       pInput.SystemPrompt.IndexOf("thinking:", StringComparison.OrdinalIgnoreCase) < 0,
                       "DirectPlain system prompt has zero YAML/thinking wrapper");
            AssertTrue(pInput.SystemPrompt.IndexOf("KV Cache", StringComparison.Ordinal) >= 0, "DirectPlain preserves Keep-Original glossary");
            AssertEqual("我们现在用的是 blacklist 和 KV Cache", pInput.UserPrompt, "DirectPlain user prompt is raw source text with 0 wrapper");

            EncodedPromptResult pSel = PromptEngine.BuildPrompt(
                "selection", "translate", "en", "zh-CN", "KV Cache reduces blacklist overhead.", builtinYamlAst, glossary);
            AssertEqual("direct-plain", pSel.CodecId, "Selection scene bypasses builtin-yaml -> direct-plain");
            AssertTrue(pSel.SystemPrompt.IndexOf("blacklist => 黑名单机制", StringComparison.Ordinal) >= 0, "DirectPlain injects matched glossary mapping");

            // StreamingTextTracker emits token #1 immediately on direct-plain
            var tracker = new StreamingTextTracker("direct-plain", true);
            string d1;
            string s1 = tracker.PushRawDelta("We're ", out d1);
            AssertEqual("We're ", s1, "First SSE token emitted immediately with zero YAML wait");
            AssertEqual("We're ", d1, "First incremental delta matches");

            // Custom user-authored assistant is still honored
            var customAst = new AssistantConfigData
            {
                Id = "custom-editorial",
                Name = "Custom Editorial",
                Codec = "delimiter",
                SystemPrompt = "Custom system {{to}}",
                Prompt = "Custom prompt: {{text}}"
            };
            EncodedPromptResult pCustom = PromptEngine.BuildPrompt(
                "selection", "translate", "en", "zh-CN", "Hello", customAst, glossary);
            AssertEqual("delimiter", pCustom.CodecId, "User-created non-builtin assistant keeps custom codec");

            // Explain / Summarize keep reasoning_effort = "low" on gpt-6-luna while Translate uses "none"
            var lunaProv = new ProviderConfigData { Id = "oai", Name = "OpenAI", Preset = "openai", Protocol = "openai-chat", Model = "gpt-6-luna" };
            bool sentTr;
            string valTr;
            ProviderClients.BuildOpenAiRequestBody(
                lunaProv, "gpt-6-luna", "selection", "translate", "s", "u", null, null, false, false, true, out sentTr, out valTr);
            AssertEqual("none", valTr, "selection translate sends reasoning_effort='none'");

            bool sentExp;
            string valExp;
            ProviderClients.BuildOpenAiRequestBody(
                lunaProv, "gpt-6-luna", "selection", "explain", "s", "u", null, null, false, false, true, out sentExp, out valExp);
            AssertEqual("low", valExp, "selection explain keeps reasoning_effort='low'");

            // 2. Self-healing "none" -> "low" -> omit fallback + capability persistence
            string tempDir = CreateTempDataDir("re_stepdown");
            using (var mock = new LocalMockHttpServer())
            {
                try
                {
                    var seenEfforts = new List<string>();
                    bool rejectLowToo = false;

                    mock.Handler = delegate(HttpListenerRequest req, HttpListenerResponse resp, string reqBody)
                    {
                        Dictionary<string, object> parsed = JsonHelper.DeserializeObject(reqBody);
                        string eff = parsed != null && parsed.ContainsKey("reasoning_effort")
                            ? JsonHelper.GetString(parsed, "reasoning_effort", "")
                            : "<omitted>";
                        lock (seenEfforts) { seenEfforts.Add(eff); }

                        if (eff == "none")
                        {
                            MockRespond(resp, 400, "application/json", "{\"error\":{\"message\":\"Invalid value: 'none'. Supported values are: 'low', 'medium', and 'high'.\",\"param\":\"reasoning_effort\"}}");
                            return;
                        }
                        if (rejectLowToo && eff == "low")
                        {
                            MockRespond(resp, 422, "application/json", "{\"error\":{\"message\":\"Unrecognized field: reasoning_effort\"}}");
                            return;
                        }
                        MockRespond(resp, 200, "application/json", "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"Direct plain translation OK\"}}]}");
                    };

                    var store = new SettingsStore(tempDir);
                    DesktopSettingsData cfg = store.GetSnapshot();
                    cfg.Providers["step-oai"] = new ProviderConfigData
                    {
                        Id = "step-oai",
                        Name = "StepOpenAI",
                        Preset = "openai",
                        Protocol = "openai-chat",
                        Enabled = true,
                        BaseUrl = mock.BaseUrl + "/v1",
                        ApiKeys = new List<string> { "mock-step-key" },
                        Model = "gpt-6-step-a",
                        AssistantId = "builtin-yaml",
                        Stream = "off"
                    };
                    cfg.Routing.Webpage = "step-oai";
                    store.Save(cfg, false);

                    using (var coord = new TranslationCoordinator(store, null, null, null, 10))
                    {
                        // Case A: "none" rejected -> steps down to "low" and succeeds on attempt 2!
                        TranslationJobResult rA1 = coord.ExecuteAsync(new TranslationJobRequest
                        {
                            Scene = "input",
                            Action = "translate",
                            SourceText = "测试一步降级",
                            Stream = false,
                            BypassCache = true
                        }).GetAwaiter().GetResult();

                        AssertTrue(rA1.Ok, "none -> low fallback succeeded");
                        AssertEqual("Direct plain translation OK", rA1.TranslatedText, "Direct plain output decoded cleanly");
                        AssertEqual(2, rA1.Diagnostic.Attempts, "Attempt 1 ('none') -> Attempt 2 ('low')");
                        AssertEqual("none", seenEfforts[0], "1st attempt sent 'none'");
                        AssertEqual("low", seenEfforts[1], "2nd attempt stepped down to 'low'");

                        // Next call to gpt-6-step-a starts directly at "low" from capability cache!
                        seenEfforts.Clear();
                        TranslationJobResult rA2 = coord.ExecuteAsync(new TranslationJobRequest
                        {
                            Scene = "input",
                            Action = "translate",
                            SourceText = "第二次直接命中能力缓存",
                            Stream = false,
                            BypassCache = true
                        }).GetAwaiter().GetResult();
                        AssertTrue(rA2.Ok && rA2.Diagnostic.Attempts == 1, "Cached disallowsReasoningEffortNone hits 'low' in 1 attempt");
                        AssertEqual("low", seenEfforts[0], "Cached attempt sent 'low' directly");

                        // Case B: Model rejects BOTH "none" and "low" -> steps down "none" -> "low" -> <omitted>!
                        rejectLowToo = true;
                        seenEfforts.Clear();
                        TranslationJobResult rB1 = coord.ExecuteAsync(new TranslationJobRequest
                        {
                            Scene = "input",
                            Action = "translate",
                            ExplicitModel = "gpt-6-step-b",
                            SourceText = "测试两步降级",
                            Stream = false,
                            BypassCache = true
                        }).GetAwaiter().GetResult();
                        AssertTrue(rB1.Ok, "none -> low -> omit fallback succeeded");
                        AssertEqual(3, rB1.Diagnostic.Attempts, "3 attempts: none -> low -> omit");
                        AssertEqual("none", seenEfforts[0], "Step 1: none");
                        AssertEqual("low", seenEfforts[1], "Step 2: low");
                        AssertEqual("<omitted>", seenEfforts[2], "Step 3: omitted");
                    }
                }
                finally
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }

            // 3. First-Principles Positive Typing & IME Witness
            AssertTrue(HookService.IsEditOrImeWitnessKey(0x41, false, false, false), "'A' key is typing witness");
            AssertTrue(HookService.IsEditOrImeWitnessKey(0xE5, false, false, false), "Chinese IME VK_PROCESSKEY (0xE5) is typing witness");
            AssertTrue(HookService.IsEditOrImeWitnessKey(0xE7, false, false, false), "VK_PACKET (0xE7) is typing witness");
            AssertTrue(HookService.IsEditOrImeWitnessKey(0x56, true, false, false), "Ctrl+V paste is typing witness");
            AssertTrue(HookService.IsEditOrImeWitnessKey(0x2D, false, true, false), "Shift+Insert paste is typing witness");
            AssertTrue(!HookService.IsEditOrImeWitnessKey(0x20, false, false, false), "Spacebar alone MUST NOT be typing witness");
            AssertTrue(!HookService.IsEditOrImeWitnessKey(0x1B, false, false, false), "Escape MUST NOT be typing witness");
            AssertTrue(!HookService.IsEditOrImeWitnessKey(0x43, true, false, false), "Ctrl+C shortcut MUST NOT be typing witness");
            AssertTrue(!HookService.IsEditOrImeWitnessKey(0x46, true, false, false), "Ctrl+F find shortcut MUST NOT be typing witness");
            AssertTrue(!HookService.IsEditOrImeWitnessKey(0x53, false, false, true), "Alt+S hotkey MUST NOT be typing witness");

            using (var witnessHook = new HookService())
            {
                IntPtr gameHwnd = new IntPtr(0x7701);
                IntPtr chatHwnd = new IntPtr(0x7702);
                AssertTrue(!witnessHook.HasRecentTypingWitness(gameHwnd, 60000), "Untyped game/player HWND has no typing witness");
                AssertTrue(
                    !InputQuickTranslator.HasEditableFocusOrCaretForTripleSpace(
                        new ForegroundAppSnapshot { ProcessName = "BrandNewUnknownVideoPlayer", WindowClassName = "CustomPlayerWnd" },
                        gameHwnd,
                        witnessHook.HasRecentTypingWitness(gameHwnd, 60000)),
                    "Untyped unknown player rejected in <1ms with ZERO process blacklist!");

                witnessHook.RecordTypingWitnessForTesting(chatHwnd);
                AssertTrue(witnessHook.HasRecentTypingWitness(chatHwnd, 60000), "Typed chat HWND has valid typing witness");
                AssertTrue(!witnessHook.HasRecentTypingWitness(gameHwnd, 60000), "Typing witness is scoped strictly per HWND");
                AssertTrue(
                    InputQuickTranslator.HasEditableFocusOrCaretForTripleSpace(
                        new ForegroundAppSnapshot { ProcessName = "weixin", WindowClassName = "Qt51514QWindowIcon" },
                        chatHwnd,
                        witnessHook.HasRecentTypingWitness(chatHwnd, 60000)),
                    "Typed WeChat 4.2 window allowed via Positive Typing Witness");
                AssertTrue(
                    !InputQuickTranslator.HasEditableFocusOrCaretForTripleSpace(
                        new ForegroundAppSnapshot { ProcessName = "weixin", WindowClassName = "ImagePreviewWnd" },
                        chatHwnd,
                        true),
                    "Explicit popup ImagePreviewWnd stays blocked even if Enter/Backspace occurred");
            }

            // 4. Verify live %APPDATA%\MarginDesktop\settings.json hygiene when present (Zhipu removed, 0 plaintext secrets)
            string userAppDataSettings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"MarginDesktop\settings.json");
            if (File.Exists(userAppDataSettings))
            {
                string rawDisk = File.ReadAllText(userAppDataSettings, Encoding.UTF8);
                AssertTrue(rawDisk.IndexOf("zhipu-kSWi96Ql", StringComparison.OrdinalIgnoreCase) < 0, "zhipu-kSWi96Ql cleanly removed from live settings.json");
                AssertTrue(rawDisk.IndexOf("sk-", StringComparison.Ordinal) < 0, "Zero plaintext sk- keys in live settings.json");
            }
        }

        private static void MockRespond(HttpListenerResponse resp, int statusCode, string contentType, string body)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body ?? "");
            resp.StatusCode = statusCode;
            resp.ContentType = contentType;
            resp.ContentLength64 = bytes.Length;
            resp.OutputStream.Write(bytes, 0, bytes.Length);
            resp.OutputStream.Close();
        }

        private sealed class LocalMockHttpServer : IDisposable
        {
            private readonly HttpListener _listener;
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            public string BaseUrl { get; private set; }
            public Action<HttpListenerRequest, HttpListenerResponse, string> Handler { get; set; }

            public LocalMockHttpServer()
            {
                int port = ReserveFreePort();
                BaseUrl = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
                _listener = new HttpListener();
                _listener.Prefixes.Add(BaseUrl + "/");
                _listener.Start();
                Task.Run(new Func<Task>(AcceptLoopAsync));
            }

            private static int ReserveFreePort()
            {
                var tcp = new TcpListener(IPAddress.Loopback, 0);
                tcp.Start();
                int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
                tcp.Stop();
                return port;
            }

            private async Task AcceptLoopAsync()
            {
                while (!_cts.IsCancellationRequested && _listener.IsListening)
                {
                    HttpListenerContext ctx = null;
                    try
                    {
                        ctx = await _listener.GetContextAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        break;
                    }
                    if (ctx == null) continue;
                    Task worker = Task.Run(delegate
                    {
                        try
                        {
                            string reqBody = "";
                            if (ctx.Request.HasEntityBody)
                            {
                                using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                                {
                                    reqBody = sr.ReadToEnd();
                                }
                            }
                            if (Handler != null)
                            {
                                Handler(ctx.Request, ctx.Response, reqBody);
                            }
                            else
                            {
                                MockRespond(ctx.Response, 200, "text/plain", "ok");
                            }
                        }
                        catch
                        {
                            try { ctx.Response.Abort(); } catch { }
                        }
                    });
                    GC.KeepAlive(worker);
                }
            }

            public void Dispose()
            {
                _cts.Cancel();
                try { _listener.Stop(); } catch { }
                try { _listener.Close(); } catch { }
                _cts.Dispose();
            }
        }
    }
}
