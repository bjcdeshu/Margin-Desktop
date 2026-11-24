using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MarginDesktop.Contracts;
using MarginDesktop.Core;

namespace MarginDesktop.App
{
    public interface IWinShunHostActions
    {
        ITranslationEngine Engine { get; }
        DesktopSettingsData GetSettingsSnapshot();
        string GetActiveRouteLabel();
        bool AreHooksEnabled();
        IList<string> GetRegisteredHotkeys();
        void OpenQuickTranslate(string prefillText);
        void OpenResultCardWithTranslation(string sourceText, string translatedText, string targetLang, string routeLabel);
        void ShowLastResultCard();
        void BeginRegionCapture();
        void OpenSettingsStudio();
        bool SetGlobalHooksEnabled(bool enabled);
        void ApplyHostAppearance(string theme);
        void RequestShutdown();
    }

    /// <summary>
    /// Native WinShun (Win顺) resident plugin JSON-RPC 2.0 stdio bridge.
    /// Speaks newline-delimited UTF-8 JSON-RPC 2.0 on stdin/stdout with zero non-protocol bytes,
    /// sub-millisecond trayMenu / control-hub responses, streaming query/partial translation updates,
    /// query cancellation, and deterministic shutdown on RPC "shutdown" or stdin EOF.
    /// </summary>
    public sealed class WinShunPluginBridge : IDisposable
    {
        // Keep query budget safely under WinShun's 10,000ms resident timeout ceiling.
        private const int QueryBudgetMs = 8800;
        private const long PartialThrottleMs = 160;

        private static readonly Regex WhitespaceCollapseRe = new Regex(@"\s+", RegexOptions.Compiled);

        private readonly IWinShunHostActions _host;
        private readonly StreamReader _reader;
        private readonly StreamWriter _writer;
        private readonly bool _allowFailsafeProcessExit;
        private readonly object _writeLock = new object();
        private readonly object _queryLock = new object();
        private readonly Dictionary<string, CancellationTokenSource> _inflightQueries = new Dictionary<string, CancellationTokenSource>(StringComparer.Ordinal);

        private Thread _readerThread;
        private volatile bool _disposed;
        private volatile bool _shutdownInitiated;

        // Cached most recent launcher translation for Ctrl+Enter / Shift+Enter quick handoff
        private readonly object _lastTransLock = new object();
        private string _lastSourceText = "";
        private string _lastTranslatedText = "";
        private string _lastTargetLang = "zh-CN";
        private string _lastRouteLabel = "";

        public WinShunPluginBridge(
            IWinShunHostActions host,
            Stream inputStream,
            Stream outputStream,
            bool allowFailsafeProcessExit)
        {
            if (host == null) throw new ArgumentNullException("host");
            if (inputStream == null) throw new ArgumentNullException("inputStream");
            if (outputStream == null) throw new ArgumentNullException("outputStream");

            _host = host;
            _allowFailsafeProcessExit = allowFailsafeProcessExit;
            _reader = new StreamReader(inputStream, new UTF8Encoding(false), false, 4096, true);
            _writer = new StreamWriter(outputStream, new UTF8Encoding(false), 4096, true);
            _writer.NewLine = "\n";
            _writer.AutoFlush = false;
        }

        public void Start()
        {
            if (_readerThread != null) return;
            _readerThread = new Thread(ReadLoop);
            _readerThread.Name = "MarginDesktop.WinShunRpcReader";
            _readerThread.IsBackground = true;
            _readerThread.Start();
        }

        public void NotifyHotkeys(IList<string> hotkeys)
        {
            if (_disposed || _shutdownInitiated) return;
            var clean = new List<object>();
            if (hotkeys != null)
            {
                for (int i = 0; i < hotkeys.Count; i++)
                {
                    string hk = hotkeys[i];
                    if (!string.IsNullOrWhiteSpace(hk) &&
                        !string.Equals(hk.Trim(), "关闭快捷键", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(hk.Trim(), "off", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(hk.Trim(), "none", StringComparison.OrdinalIgnoreCase))
                    {
                        clean.Add(hk.Trim());
                    }
                }
            }

            var p = new Dictionary<string, object>(StringComparer.Ordinal);
            p["keys"] = clean;
            SendNotification("winshun/hotkeys", p);
        }

        public void LogInfo(string text)
        {
            if (_disposed || _shutdownInitiated || string.IsNullOrWhiteSpace(text)) return;
            var p = new Dictionary<string, object>(StringComparer.Ordinal);
            p["level"] = "info";
            p["text"] = text;
            SendNotification("winshun/log", p);
        }

        private void ReadLoop()
        {
            try
            {
                while (!_disposed && !_shutdownInitiated)
                {
                    string line = _reader.ReadLine();
                    if (line == null)
                    {
                        // Host closed stdin (plugin disabled or WinShun exited) -> exit cleanly with 0 orphans!
                        InitiateHostShutdown();
                        return;
                    }

                    string trimmed = line.Trim();
                    if (trimmed.Length == 0)
                    {
                        continue;
                    }

                    DispatchMessage(trimmed);
                }
            }
            catch
            {
                if (!_disposed && !_shutdownInitiated)
                {
                    InitiateHostShutdown();
                }
            }
        }

        private void DispatchMessage(string jsonLine)
        {
            Dictionary<string, object> msg = null;
            try
            {
                msg = JsonHelper.DeserializeObject(jsonLine);
            }
            catch
            {
                return;
            }
            if (msg == null) return;

            bool hasId = msg.ContainsKey("id");
            object rpcId = hasId ? msg["id"] : null;
            string method = JsonHelper.GetString(msg, "method", "");
            Dictionary<string, object> p = msg.ContainsKey("params") ? JsonHelper.AsDict(msg["params"]) : null;

            if (string.IsNullOrEmpty(method))
            {
                if (hasId)
                {
                    SendError(rpcId, -32600, "Invalid Request");
                }
                return;
            }

            try
            {
                switch (method)
                {
                    case "initialize":
                        HandleInitialize(rpcId, hasId, p);
                        break;

                    case "query":
                        HandleQuery(rpcId, hasId, p);
                        break;

                    case "cancel":
                        HandleCancel(rpcId, hasId, p);
                        break;

                    case "action":
                        HandleAction(rpcId, hasId, p);
                        break;

                    case "trayMenu":
                        HandleTrayMenu(rpcId, hasId);
                        break;

                    case "menu":
                        HandleMenuClick(rpcId, hasId, p);
                        break;

                    case "showSettings":
                    case "openSettings":
                        _host.OpenSettingsStudio();
                        if (hasId) SendResult(rpcId, new Dictionary<string, object>(StringComparer.Ordinal));
                        break;

                    case "details":
                        HandleDetails(rpcId, hasId, p);
                        break;

                    case "appearance":
                        HandleAppearance(rpcId, hasId, p);
                        break;

                    case "settingsChanged":
                        if (hasId) SendResult(rpcId, new Dictionary<string, object>(StringComparer.Ordinal));
                        break;

                    case "shutdown":
                        CancelAllInflightQueries();
                        if (hasId)
                        {
                            SendResult(rpcId, new Dictionary<string, object>(StringComparer.Ordinal));
                        }
                        InitiateHostShutdown();
                        break;

                    default:
                        if (hasId)
                        {
                            SendError(rpcId, -32601, "Method not found: " + method);
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                if (hasId)
                {
                    SendError(rpcId, -32603, "Internal error: " + SanitizeSingleLine(ex.Message));
                }
            }
        }

        private void HandleInitialize(object rpcId, bool hasId, Dictionary<string, object> p)
        {
            string theme = ExtractTheme(p);
            if (!string.IsNullOrEmpty(theme))
            {
                _host.ApplyHostAppearance(theme);
            }

            if (hasId)
            {
                var res = new Dictionary<string, object>(StringComparer.Ordinal);
                res["protocolVersion"] = "1";
                res["name"] = "Margin Desktop";
                SendResult(rpcId, res);
            }

            NotifyHotkeys(_host.GetRegisteredHotkeys());
            LogInfo("Margin Desktop resident bridge ready");
        }

        private void HandleAppearance(object rpcId, bool hasId, Dictionary<string, object> p)
        {
            string theme = ExtractTheme(p);
            if (!string.IsNullOrEmpty(theme))
            {
                _host.ApplyHostAppearance(theme);
            }
            if (hasId)
            {
                SendResult(rpcId, new Dictionary<string, object>(StringComparer.Ordinal));
            }
        }

        private static string ExtractTheme(Dictionary<string, object> p)
        {
            if (p == null) return "";
            string direct = JsonHelper.GetString(p, "theme", "");
            if (string.Equals(direct, "dark", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(direct, "light", StringComparison.OrdinalIgnoreCase))
            {
                return direct.ToLowerInvariant();
            }
            if (p.ContainsKey("appearance"))
            {
                Dictionary<string, object> app = JsonHelper.AsDict(p["appearance"]);
                string nested = JsonHelper.GetString(app, "theme", "");
                if (string.Equals(nested, "dark", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(nested, "light", StringComparison.OrdinalIgnoreCase))
                {
                    return nested.ToLowerInvariant();
                }
            }
            return "";
        }

        private void HandleQuery(object rpcId, bool hasId, Dictionary<string, object> p)
        {
            if (!hasId) return;

            object rawQueryId = (p != null && p.ContainsKey("queryId")) ? p["queryId"] : null;
            string queryKey = rawQueryId != null ? (Convert.ToString(rawQueryId, CultureInfo.InvariantCulture) ?? "") : "";
            string command = JsonHelper.GetString(p, "command", "tr");
            string text = JsonHelper.GetString(p, "text", "");

            if (string.Equals(command, "m", StringComparison.OrdinalIgnoreCase))
            {
                HandleControlHubQuery(rpcId, rawQueryId, queryKey, text);
                return;
            }

            HandleTranslateQuery(rpcId, rawQueryId, queryKey, text, false);
        }

        private void HandleControlHubQuery(object rpcId, object rawQueryId, string queryKey, string rawText)
        {
            string q = (rawText ?? "").Trim();
            List<object> allHubItems = BuildControlHubItems();
            if (q.Length == 0)
            {
                var res = new Dictionary<string, object>(StringComparer.Ordinal);
                res["items"] = allHubItems;
                res["cache"] = 0;
                SendResult(rpcId, res);
                return;
            }

            var matched = FilterControlHubItems(q);
            if (matched.Count > 0)
            {
                var res = new Dictionary<string, object>(StringComparer.Ordinal);
                res["items"] = matched;
                res["cache"] = 0;
                SendResult(rpcId, res);
                return;
            }

            // Unmatched text under `m <sentence>`: translate directly and append hub actions underneath!
            HandleTranslateQuery(rpcId, rawQueryId, queryKey, q, true);
        }

        private List<object> BuildControlHubItems()
        {
            DesktopSettingsData snap = _host.GetSettingsSnapshot();
            DesktopHotkeysData hk = (snap != null && snap.Hotkeys != null) ? snap.Hotkeys : new DesktopHotkeysData();
            string quickHk = !string.IsNullOrWhiteSpace(hk.QuickWindow) ? hk.QuickWindow : "Ctrl+Alt+T";
            string regionHk = !string.IsNullOrWhiteSpace(hk.ScreenRegion) ? hk.ScreenRegion : "Alt+S";
            string routeLabel = _host.GetActiveRouteLabel();
            bool hooksEnabled = _host.AreHooksEnabled();

            var items = new List<object>(4);
            items.Add(MakeHubItem(
                "hub-quick",
                string.Format(CultureInfo.InvariantCulture, "打开快捷翻译窗 ({0})", quickHk),
                string.Format(CultureInfo.InvariantCulture, "双栏对照译写与剪贴板图文直译 · 当前通道：{0}", routeLabel)));

            items.Add(MakeHubItem(
                "hub-region",
                string.Format(CultureInfo.InvariantCulture, "屏幕框选直译 / 视觉精翻 ({0})", regionHk),
                "内存零剪贴板污染截图 · Win11 离线 OCR + 多模态大模型精翻"));

            items.Add(MakeHubItem(
                "hub-settings",
                "打开 Margin Studio 设置与配置导入",
                "管理 AI 通道、DPAPI 加密密钥、领域术语表与浏览器自动避让"));

            items.Add(MakeHubItem(
                "hub-toggle",
                hooksEnabled ? "暂停 桌面划词与三击空格" : "恢复 桌面划词与三击空格",
                hooksEnabled
                    ? "当前状态：运行中（浏览器自动避让与终端/密码框安全黑名单已开启）"
                    : "当前状态：已暂停被动划词与三击空格（Alt+S 框选与搜索框翻译仍可用）"));

            return items;
        }

        private List<object> FilterControlHubItems(string query)
        {
            string q = (query ?? "").Trim().ToLowerInvariant();
            List<object> all = BuildControlHubItems();
            var matched = new List<object>();

            string[] keywords = new string[]
            {
                "quick window 快捷 窗口 翻译窗 双栏 ctrl+alt+t",
                "region capture ocr vision 框选 截图 屏幕 视觉 alt+s",
                "settings studio config import 设置 配置 导入 术语 通道 模型",
                "toggle pause resume enable disable 暂停 恢复 开关 划词 空格 triple"
            };

            for (int i = 0; i < all.Count && i < keywords.Length; i++)
            {
                var d = all[i] as Dictionary<string, object>;
                string title = JsonHelper.GetString(d, "title", "").ToLowerInvariant();
                string sub = JsonHelper.GetString(d, "subtitle", "").ToLowerInvariant();
                if (title.IndexOf(q, StringComparison.Ordinal) >= 0 ||
                    sub.IndexOf(q, StringComparison.Ordinal) >= 0 ||
                    keywords[i].IndexOf(q, StringComparison.Ordinal) >= 0)
                {
                    matched.Add(all[i]);
                }
            }
            return matched;
        }

        private static Dictionary<string, object> MakeHubItem(string id, string title, string subtitle)
        {
            var item = new Dictionary<string, object>(StringComparer.Ordinal);
            item["id"] = id;
            item["title"] = title;
            item["subtitle"] = subtitle;
            item["icon"] = "icon.png";
            item["valid"] = true;
            return item;
        }

        private void HandleTranslateQuery(object rpcId, object rawQueryId, string queryKey, string rawText, bool appendHubItems)
        {
            string sourceText = (rawText ?? "").Trim();
            string routeLabel = _host.GetActiveRouteLabel();

            if (sourceText.Length == 0)
            {
                var emptyItems = new List<object>(3);
                var hint = new Dictionary<string, object>(StringComparer.Ordinal);
                hint["id"] = "empty";
                hint["title"] = "输入要翻译的词句或段落…";
                hint["subtitle"] = string.Format(CultureInfo.InvariantCulture, "当前通道：{0} · Enter 复制译文 · Ctrl+Enter 展开译文卡片", routeLabel);
                hint["icon"] = "icon.png";
                hint["valid"] = false;
                emptyItems.Add(hint);

                List<object> hub = BuildControlHubItems();
                if (hub.Count >= 2)
                {
                    emptyItems.Add(hub[0]);
                    emptyItems.Add(hub[1]);
                }

                var emptyRes = new Dictionary<string, object>(StringComparer.Ordinal);
                emptyRes["items"] = emptyItems;
                emptyRes["cache"] = 0;
                SendResult(rpcId, emptyRes);
                return;
            }

            CancellationTokenSource cts = RegisterQueryCts(queryKey);
            Task worker = Task.Run(async delegate
            {
                string latestPartialText = "";
                string latestRoute = routeLabel;
                try
                {
                    if (rawQueryId != null && !cts.IsCancellationRequested)
                    {
                        var progParams = new Dictionary<string, object>(StringComparer.Ordinal);
                        progParams["queryId"] = rawQueryId;
                        progParams["text"] = "Margin 正在译写 · " + routeLabel;
                        SendNotification("winshun/progress", progParams);

                        var workingRow = new Dictionary<string, object>(StringComparer.Ordinal);
                        workingRow["id"] = "working";
                        workingRow["title"] = "正在流式译写…";
                        workingRow["subtitle"] = string.Format(CultureInfo.InvariantCulture, "{0} · 原文：{1}", routeLabel, TruncateOneLine(sourceText, 64));
                        workingRow["icon"] = "icon.png";
                        workingRow["valid"] = false;
                        SendPartialItems(rawQueryId, new List<object> { workingRow });
                    }

                    var sw = Stopwatch.StartNew();
                    long lastPartialAtMs = -PartialThrottleMs;

                    var req = new TranslationRequestDto
                    {
                        RequestId = Guid.NewGuid().ToString("N"),
                        Scene = TranslationScene.QuickWindow,
                        Action = TranslationActionKind.Translate,
                        SourceText = sourceText,
                        SourceLang = "auto",
                        TargetLang = "auto",
                        PreferStream = true,
                        BypassCache = false
                    };

                    TranslationResultDto result = await _host.Engine.TranslateAsync(
                        req,
                        delegate(TranslationStreamProgressEventArgs prog)
                        {
                            if (prog == null || cts.IsCancellationRequested) return;
                            if (!string.IsNullOrWhiteSpace(prog.RouteLabel))
                            {
                                latestRoute = prog.RouteLabel;
                            }
                            if (string.IsNullOrWhiteSpace(prog.TextSoFar)) return;
                            latestPartialText = prog.TextSoFar;

                            if (rawQueryId != null)
                            {
                                long nowMs = sw.ElapsedMilliseconds;
                                if ((nowMs - lastPartialAtMs) >= PartialThrottleMs)
                                {
                                    lastPartialAtMs = nowMs;
                                    var partialItem = BuildTranslationItem(sourceText, prog.TextSoFar, "auto", latestRoute + " · 流式生成中…", true);
                                    SendPartialItems(rawQueryId, new List<object> { partialItem });
                                }
                            }
                        },
                        cts.Token).ConfigureAwait(false);

                    if (_shutdownInitiated || _disposed)
                    {
                        return;
                    }

                    // If user cancelled via keystroke update in WinShun, return clean empty items immediately.
                    if (result.ErrorKind == TranslationErrorKind.Cancelled && string.IsNullOrWhiteSpace(latestPartialText))
                    {
                        var cancelledPayload = new Dictionary<string, object>(StringComparer.Ordinal);
                        cancelledPayload["items"] = new List<object>();
                        cancelledPayload["cache"] = 0;
                        SendResult(rpcId, cancelledPayload);
                        return;
                    }

                    if (result.Ok && !string.IsNullOrWhiteSpace(result.TranslatedText))
                    {
                        string finalRoute = FormatDiagnosticRoute(result.Diagnostic, latestRoute);
                        string targetLang = !string.IsNullOrWhiteSpace(result.ResolvedTargetLang) ? result.ResolvedTargetLang : "zh-CN";
                        RememberLastTranslation(sourceText, result.TranslatedText, targetLang, finalRoute);

                        string subtitle = string.Format(
                            CultureInfo.InvariantCulture,
                            "{0} · Enter 复制译文 · Ctrl+Enter 译文卡片 · Shift+Enter 快捷窗",
                            finalRoute);

                        var items = new List<object>();
                        items.Add(BuildTranslationItem(sourceText, result.TranslatedText, targetLang, subtitle, false));
                        if (appendHubItems)
                        {
                            List<object> hub = BuildControlHubItems();
                            for (int i = 0; i < hub.Count; i++)
                            {
                                items.Add(hub[i]);
                            }
                        }

                        var okPayload = new Dictionary<string, object>(StringComparer.Ordinal);
                        okPayload["items"] = items;
                        okPayload["cache"] = 60;
                        SendResult(rpcId, okPayload);
                        return;
                    }

                    // If budget expired mid-stream after partial text arrived, still deliver the partial translation rather than failing!
                    if (!string.IsNullOrWhiteSpace(latestPartialText))
                    {
                        RememberLastTranslation(sourceText, latestPartialText, "auto", latestRoute);
                        var partialFallbackItems = new List<object>();
                        partialFallbackItems.Add(BuildTranslationItem(
                            sourceText,
                            latestPartialText,
                            "auto",
                            latestRoute + " · 已返回部分流式译文（Ctrl+Enter 在卡片中继续完整翻译）",
                            false));
                        var fallbackPayload = new Dictionary<string, object>(StringComparer.Ordinal);
                        fallbackPayload["items"] = partialFallbackItems;
                        fallbackPayload["cache"] = 0;
                        SendResult(rpcId, fallbackPayload);
                        return;
                    }

                    var errItem = new Dictionary<string, object>(StringComparer.Ordinal);
                    errItem["id"] = "error";
                    errItem["title"] = "翻译暂不可用：" + SanitizeSingleLine(result.ErrorMessage ?? "请求未成功");
                    errItem["subtitle"] = "按 Enter 打开 Margin Studio 检查模型通道或网络设置";
                    errItem["icon"] = "icon.png";
                    errItem["valid"] = true;

                    var errPayload = new Dictionary<string, object>(StringComparer.Ordinal);
                    errPayload["items"] = new List<object> { errItem };
                    errPayload["cache"] = 0;
                    SendResult(rpcId, errPayload);
                }
                catch (Exception ex)
                {
                    var exItem = new Dictionary<string, object>(StringComparer.Ordinal);
                    exItem["id"] = "error";
                    exItem["title"] = "翻译异常：" + SanitizeSingleLine(ex.Message);
                    exItem["subtitle"] = "按 Enter 打开 Margin Studio 设置";
                    exItem["icon"] = "icon.png";
                    exItem["valid"] = true;

                    var exPayload = new Dictionary<string, object>(StringComparer.Ordinal);
                    exPayload["items"] = new List<object> { exItem };
                    exPayload["cache"] = 0;
                    SendResult(rpcId, exPayload);
                }
                finally
                {
                    UnregisterQueryCts(queryKey, cts);
                }
            });
            GC.KeepAlive(worker);
        }

        private static Dictionary<string, object> BuildTranslationItem(
            string sourceText,
            string translatedText,
            string targetLang,
            string subtitle,
            bool isStreamingPartial)
        {
            string cleanTranslated = (translatedText ?? "").Trim();
            var data = new Dictionary<string, object>(StringComparer.Ordinal);
            data["source"] = sourceText ?? "";
            data["translated"] = cleanTranslated;
            data["targetLang"] = targetLang ?? "zh-CN";
            data["route"] = subtitle ?? "";

            var actions = new List<object>(2);
            var actCard = new Dictionary<string, object>(StringComparer.Ordinal);
            actCard["id"] = "open-card";
            actCard["title"] = "在译文卡片中展开";
            actCard["key"] = "Ctrl+Enter";
            actions.Add(actCard);

            var actQuick = new Dictionary<string, object>(StringComparer.Ordinal);
            actQuick["id"] = "open-quick";
            actQuick["title"] = "在快捷翻译窗打开";
            actQuick["key"] = "Shift+Enter";
            actions.Add(actQuick);

            // Use id = "t" and non-empty "copy" so WinShun's TranslateText pipeline ("translate": "tr")
            // and multi-line preview panel recognize this row natively!
            var item = new Dictionary<string, object>(StringComparer.Ordinal);
            item["id"] = isStreamingPartial ? "t-partial" : "t";
            item["title"] = FormatDisplayTitle(cleanTranslated);
            item["subtitle"] = subtitle ?? "";
            item["copy"] = cleanTranslated;
            item["icon"] = "icon.png";
            item["valid"] = true;
            item["actions"] = actions;
            item["data"] = data;
            return item;
        }

        private void SendPartialItems(object rawQueryId, List<object> items)
        {
            if (_disposed || _shutdownInitiated || rawQueryId == null) return;
            var p = new Dictionary<string, object>(StringComparer.Ordinal);
            p["queryId"] = rawQueryId;
            p["items"] = items;
            p["replace"] = true;
            SendNotification("query/partial", p);
        }

        private void HandleCancel(object rpcId, bool hasId, Dictionary<string, object> p)
        {
            if (p != null && p.ContainsKey("queryId") && p["queryId"] != null)
            {
                string key = Convert.ToString(p["queryId"], CultureInfo.InvariantCulture) ?? "";
                CancelQueryKey(key);
            }
            if (hasId)
            {
                SendResult(rpcId, new Dictionary<string, object>(StringComparer.Ordinal));
            }
        }

        private void HandleAction(object rpcId, bool hasId, Dictionary<string, object> p)
        {
            string actionId = JsonHelper.GetString(p, "action", "");
            string queryText = JsonHelper.GetString(p, "text", "");
            Dictionary<string, object> itemDict = (p != null && p.ContainsKey("item")) ? JsonHelper.AsDict(p["item"]) : null;
            string itemId = JsonHelper.GetString(itemDict, "id", "");
            Dictionary<string, object> dataDict = (itemDict != null && itemDict.ContainsKey("data")) ? JsonHelper.AsDict(itemDict["data"]) : null;

            string effective = (!string.IsNullOrEmpty(actionId) &&
                                !string.Equals(actionId, "default", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(actionId, "enter", StringComparison.OrdinalIgnoreCase))
                ? actionId
                : itemId;

            var effects = new List<object>();

            if (string.Equals(effective, "open-card", StringComparison.OrdinalIgnoreCase))
            {
                string src;
                string trans;
                string lang;
                string route;
                ResolveTranslationContext(dataDict, itemDict, queryText, out src, out trans, out lang, out route);
                _host.OpenResultCardWithTranslation(src, trans, lang, route);
                effects.Add(MakeHideEffect());
            }
            else if (string.Equals(effective, "open-quick", StringComparison.OrdinalIgnoreCase))
            {
                string src;
                string trans;
                string lang;
                string route;
                ResolveTranslationContext(dataDict, itemDict, queryText, out src, out trans, out lang, out route);
                _host.OpenQuickTranslate(src);
                effects.Add(MakeHideEffect());
            }
            else if (string.Equals(effective, "hub-quick", StringComparison.OrdinalIgnoreCase))
            {
                _host.OpenQuickTranslate(null);
                effects.Add(MakeHideEffect());
            }
            else if (string.Equals(effective, "hub-region", StringComparison.OrdinalIgnoreCase))
            {
                // Return "hide" effect first and wait 120ms so WinShun's launcher cloaks before capturing screen pixels!
                Task delayed = Task.Run(async delegate
                {
                    await Task.Delay(120).ConfigureAwait(false);
                    if (!_disposed && !_shutdownInitiated)
                    {
                        _host.BeginRegionCapture();
                    }
                });
                GC.KeepAlive(delayed);
                effects.Add(MakeHideEffect());
            }
            else if (string.Equals(effective, "hub-settings", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(effective, "error", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(effective, "setup", StringComparison.OrdinalIgnoreCase))
            {
                _host.OpenSettingsStudio();
                effects.Add(MakeHideEffect());
            }
            else if (string.Equals(effective, "hub-toggle", StringComparison.OrdinalIgnoreCase))
            {
                bool nextState = _host.SetGlobalHooksEnabled(!_host.AreHooksEnabled());
                effects.Add(MakeNotifyEffect(nextState ? "已恢复 Margin 桌面划词与三击空格" : "已暂停 Margin 桌面划词与三击空格"));
                effects.Add(MakeHideEffect());
            }
            else
            {
                // Default / "copy" / "t"
                string copyText = JsonHelper.GetString(itemDict, "copy", "");
                if (string.IsNullOrEmpty(copyText) && dataDict != null)
                {
                    copyText = JsonHelper.GetString(dataDict, "translated", "");
                }
                if (!string.IsNullOrEmpty(copyText))
                {
                    var copyEff = new Dictionary<string, object>(StringComparer.Ordinal);
                    copyEff["type"] = "copy";
                    copyEff["text"] = copyText;
                    effects.Add(copyEff);
                }
                effects.Add(MakeHideEffect());
            }

            if (hasId)
            {
                var res = new Dictionary<string, object>(StringComparer.Ordinal);
                res["effects"] = effects;
                SendResult(rpcId, res);
            }
        }

        private void HandleTrayMenu(object rpcId, bool hasId)
        {
            if (!hasId) return;

            DesktopSettingsData snap = _host.GetSettingsSnapshot();
            DesktopHotkeysData hk = (snap != null && snap.Hotkeys != null) ? snap.Hotkeys : new DesktopHotkeysData();
            string regHk = !string.IsNullOrWhiteSpace(hk.ScreenRegion) ? hk.ScreenRegion : "Alt+S";
            string quickHk = !string.IsNullOrWhiteSpace(hk.QuickWindow) ? hk.QuickWindow : "Ctrl+Alt+T";
            bool hooksOn = _host.AreHooksEnabled();

            var items = new List<object>(7);
            items.Add(MakeTrayItem("region", "屏幕框选直译 / OCR\t" + regHk, null));
            items.Add(MakeTrayItem("quick", "打开快捷翻译窗\t" + quickHk, null));
            items.Add(MakeTrayItem("last-card", "显示上次译文卡片", null));
            items.Add(new Dictionary<string, object>(StringComparer.Ordinal)); // separator
            items.Add(MakeTrayItem("toggle-hooks", "启用桌面划词与三击空格", hooksOn));
            items.Add(new Dictionary<string, object>(StringComparer.Ordinal)); // separator
            items.Add(MakeTrayItem("settings", "Margin Studio 设置与配置导入…", null));

            var res = new Dictionary<string, object>(StringComparer.Ordinal);
            res["items"] = items;
            SendResult(rpcId, res);
        }

        private static Dictionary<string, object> MakeTrayItem(string id, string title, bool? isChecked)
        {
            var d = new Dictionary<string, object>(StringComparer.Ordinal);
            d["id"] = id;
            d["title"] = title;
            if (isChecked.HasValue)
            {
                d["checked"] = isChecked.Value;
            }
            return d;
        }

        private void HandleMenuClick(object rpcId, bool hasId, Dictionary<string, object> p)
        {
            string id = JsonHelper.GetString(p, "id", "");
            switch (id)
            {
                case "region":
                    _host.BeginRegionCapture();
                    break;
                case "quick":
                    _host.OpenQuickTranslate(null);
                    break;
                case "last-card":
                    _host.ShowLastResultCard();
                    break;
                case "toggle-hooks":
                    _host.SetGlobalHooksEnabled(!_host.AreHooksEnabled());
                    break;
                case "settings":
                    _host.OpenSettingsStudio();
                    break;
            }
            if (hasId)
            {
                SendResult(rpcId, new Dictionary<string, object>(StringComparer.Ordinal));
            }
        }

        private void HandleDetails(object rpcId, bool hasId, Dictionary<string, object> p)
        {
            if (!hasId) return;
            Dictionary<string, object> itemDict = (p != null && p.ContainsKey("item")) ? JsonHelper.AsDict(p["item"]) : null;
            string copy = JsonHelper.GetString(itemDict, "copy", "");
            var res = new Dictionary<string, object>(StringComparer.Ordinal);
            res["text"] = copy;
            SendResult(rpcId, res);
        }

        private void RememberLastTranslation(string source, string translated, string targetLang, string route)
        {
            lock (_lastTransLock)
            {
                _lastSourceText = source ?? "";
                _lastTranslatedText = translated ?? "";
                _lastTargetLang = targetLang ?? "zh-CN";
                _lastRouteLabel = route ?? "";
            }
        }

        private void ResolveTranslationContext(
            Dictionary<string, object> dataDict,
            Dictionary<string, object> itemDict,
            string fallbackQueryText,
            out string source,
            out string translated,
            out string targetLang,
            out string route)
        {
            source = JsonHelper.GetString(dataDict, "source", "");
            translated = JsonHelper.GetString(dataDict, "translated", "");
            targetLang = JsonHelper.GetString(dataDict, "targetLang", "");
            route = JsonHelper.GetString(dataDict, "route", "");

            if (string.IsNullOrEmpty(translated) && itemDict != null)
            {
                translated = JsonHelper.GetString(itemDict, "copy", "");
            }

            lock (_lastTransLock)
            {
                if (string.IsNullOrEmpty(source)) source = !string.IsNullOrWhiteSpace(fallbackQueryText) ? fallbackQueryText.Trim() : _lastSourceText;
                if (string.IsNullOrEmpty(translated)) translated = _lastTranslatedText;
                if (string.IsNullOrEmpty(targetLang)) targetLang = _lastTargetLang;
                if (string.IsNullOrEmpty(route)) route = _lastRouteLabel;
            }
        }

        private CancellationTokenSource RegisterQueryCts(string queryKey)
        {
            var cts = new CancellationTokenSource(QueryBudgetMs);
            if (string.IsNullOrEmpty(queryKey))
            {
                return cts;
            }
            CancellationTokenSource prev = null;
            lock (_queryLock)
            {
                if (_inflightQueries.TryGetValue(queryKey, out prev))
                {
                    _inflightQueries.Remove(queryKey);
                }
                _inflightQueries[queryKey] = cts;
            }
            if (prev != null)
            {
                try { prev.Cancel(); prev.Dispose(); } catch { }
            }
            return cts;
        }

        private void UnregisterQueryCts(string queryKey, CancellationTokenSource cts)
        {
            if (!string.IsNullOrEmpty(queryKey))
            {
                lock (_queryLock)
                {
                    CancellationTokenSource cur;
                    if (_inflightQueries.TryGetValue(queryKey, out cur) && object.ReferenceEquals(cur, cts))
                    {
                        _inflightQueries.Remove(queryKey);
                    }
                }
            }
            try { cts.Dispose(); } catch { }
        }

        private void CancelQueryKey(string queryKey)
        {
            if (string.IsNullOrEmpty(queryKey)) return;
            CancellationTokenSource cts = null;
            lock (_queryLock)
            {
                if (_inflightQueries.TryGetValue(queryKey, out cts))
                {
                    _inflightQueries.Remove(queryKey);
                }
            }
            if (cts != null)
            {
                try { cts.Cancel(); cts.Dispose(); } catch { }
            }
        }

        private void CancelAllInflightQueries()
        {
            List<CancellationTokenSource> list;
            lock (_queryLock)
            {
                list = new List<CancellationTokenSource>(_inflightQueries.Values);
                _inflightQueries.Clear();
            }
            for (int i = 0; i < list.Count; i++)
            {
                try { list[i].Cancel(); list[i].Dispose(); } catch { }
            }
        }

        private void InitiateHostShutdown()
        {
            if (_shutdownInitiated) return;
            _shutdownInitiated = true;
            CancelAllInflightQueries();

            try
            {
                _host.RequestShutdown();
            }
            catch
            {
            }

            if (_allowFailsafeProcessExit)
            {
                Task exitGuard = Task.Run(async delegate
                {
                    await Task.Delay(1100).ConfigureAwait(false);
                    Environment.Exit(0);
                });
                GC.KeepAlive(exitGuard);
            }
        }

        private static Dictionary<string, object> MakeHideEffect()
        {
            var d = new Dictionary<string, object>(StringComparer.Ordinal);
            d["type"] = "hide";
            return d;
        }

        private static Dictionary<string, object> MakeNotifyEffect(string text)
        {
            var d = new Dictionary<string, object>(StringComparer.Ordinal);
            d["type"] = "notify";
            d["text"] = text ?? "";
            return d;
        }

        private static string FormatDiagnosticRoute(TranslationDiagnosticDto diag, string fallback)
        {
            if (diag != null)
            {
                string prov = diag.ProviderName ?? "";
                string model = diag.Model ?? "";
                string label = (!string.IsNullOrWhiteSpace(prov) && !string.IsNullOrWhiteSpace(model))
                    ? (prov + " · " + model)
                    : (!string.IsNullOrWhiteSpace(model) ? model : prov);
                if (!string.IsNullOrWhiteSpace(label))
                {
                    if (diag.CacheHit != CacheHitKind.None)
                    {
                        return label + " (缓存秒回)";
                    }
                    if (diag.LatencyMs > 0)
                    {
                        return string.Format(CultureInfo.InvariantCulture, "{0} ({1}ms)", label, diag.LatencyMs);
                    }
                    return label;
                }
            }
            return string.IsNullOrWhiteSpace(fallback) ? "Margin" : fallback;
        }

        private static string FormatDisplayTitle(string text)
        {
            string collapsed = SanitizeSingleLine(text);
            if (collapsed.Length > 180)
            {
                return collapsed.Substring(0, 180) + "…";
            }
            return collapsed;
        }

        private static string TruncateOneLine(string text, int maxChars)
        {
            string s = SanitizeSingleLine(text);
            return s.Length > maxChars ? (s.Substring(0, maxChars) + "…") : s;
        }

        private static string SanitizeSingleLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            return WhitespaceCollapseRe.Replace(text.Trim(), " ");
        }

        private void SendResult(object id, object resultObj)
        {
            var env = new Dictionary<string, object>(StringComparer.Ordinal);
            env["jsonrpc"] = "2.0";
            env["id"] = id;
            env["result"] = resultObj ?? new Dictionary<string, object>(StringComparer.Ordinal);
            WriteRawJsonLine(env);
        }

        private void SendError(object id, int code, string message)
        {
            var err = new Dictionary<string, object>(StringComparer.Ordinal);
            err["code"] = code;
            err["message"] = message ?? "Error";

            var env = new Dictionary<string, object>(StringComparer.Ordinal);
            env["jsonrpc"] = "2.0";
            env["id"] = id;
            env["error"] = err;
            WriteRawJsonLine(env);
        }

        private void SendNotification(string method, Dictionary<string, object> p)
        {
            var env = new Dictionary<string, object>(StringComparer.Ordinal);
            env["jsonrpc"] = "2.0";
            env["method"] = method;
            env["params"] = p ?? new Dictionary<string, object>(StringComparer.Ordinal);
            WriteRawJsonLine(env);
        }

        private void WriteRawJsonLine(Dictionary<string, object> payload)
        {
            if (_disposed) return;
            string compact = JsonHelper.SerializeCompact(payload);
            lock (_writeLock)
            {
                if (_disposed) return;
                try
                {
                    _writer.Write(compact);
                    _writer.Write('\n');
                    _writer.Flush();
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CancelAllInflightQueries();
            lock (_writeLock)
            {
                try { _writer.Flush(); } catch { }
                try { _writer.Dispose(); } catch { }
            }
            try { _reader.Dispose(); } catch { }
        }
    }
}
