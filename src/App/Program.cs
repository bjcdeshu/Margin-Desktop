using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MarginDesktop.Contracts;
using MarginDesktop.Core;
using MarginDesktop.UI;
using MarginDesktop.WinSystem;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace MarginDesktop.App
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            ConfigureRuntimeDefaults();

            if (args == null)
            {
                args = new string[0];
            }

            // 1. Deterministic Synthetic UI Preview Renderer: --demo-screenshots <dir>
            string demoDir = FindOptionValue(args, "--demo-screenshots");
            if (demoDir != null)
            {
                return RunDemoScreenshotsMode(demoDir);
            }

            // 1b. Export Crisp PNG Brand Icons for WinShun Plugin Packaging: --export-plugin-icons <dir>
            string iconOutDir = FindOptionValue(args, "--export-plugin-icons");
            if (iconOutDir != null)
            {
                return RunExportPluginIconsMode(iconOutDir);
            }

            // 2. Standalone In-Process Self-Test: --self-test
            if (HasFlag(args, "--self-test"))
            {
                return RunCliSelfTestMode();
            }

            bool winshunMode = ShouldEnableWinShunMode(args);

            // 3. Single-Instance Mutex & NamedPipe IPC (scoped per DataDirectory so isolated test dirs never collide with live user instance!)
            string dataDir = SettingsStore.ResolveDataDirectory();
            string instanceHash = ComputeShortPathHash(dataDir);
            string mutexName = @"Local\MarginDesktop.Instance." + instanceHash;
            string pipeName = "MarginDesktop.Pipe." + instanceHash;

            string cliPipeCommand = winshunMode ? null : ResolvePipeCommandFromArgs(args);

            bool createdNew = false;
            bool ownsMutex = false;
            Mutex instanceMutex = null;
            try
            {
                instanceMutex = new Mutex(true, mutexName, out createdNew);
                ownsMutex = createdNew;
            }
            catch
            {
                createdNew = false;
                ownsMutex = false;
            }

            if (!createdNew)
            {
                if (winshunMode)
                {
                    // Hand off cleanly from any running standalone tray instance so WinShun owns the single resident host!
                    TrySendPipeCommand(pipeName, CliPipeCommands.Quit, 1200);
                    if (instanceMutex != null)
                    {
                        try
                        {
                            ownsMutex = instanceMutex.WaitOne(2500);
                        }
                        catch (AbandonedMutexException)
                        {
                            ownsMutex = true;
                        }
                        catch
                        {
                            ownsMutex = false;
                        }
                    }
                }
                else
                {
                    string cmdToSend = cliPipeCommand ?? CliPipeCommands.Quick;
                    bool delivered = TrySendPipeCommand(pipeName, cmdToSend, 1500);
                    if (instanceMutex != null)
                    {
                        try { instanceMutex.Dispose(); } catch { }
                    }
                    return (delivered || cmdToSend == CliPipeCommands.Quit) ? 0 : 1;
                }
            }

            // If --quit was invoked when no instance was running, exit cleanly without launching UI!
            if (cliPipeCommand == CliPipeCommands.Quit)
            {
                if (ownsMutex && instanceMutex != null)
                {
                    try { instanceMutex.ReleaseMutex(); } catch { }
                }
                if (instanceMutex != null)
                {
                    try { instanceMutex.Dispose(); } catch { }
                }
                return 0;
            }

            Stream winshunIn = null;
            Stream winshunOut = null;
            if (winshunMode)
            {
                try
                {
                    winshunIn = Console.OpenStandardInput();
                    winshunOut = Console.OpenStandardOutput();
                    // Silence Console.Out so only WinShunPluginBridge writes newline-delimited JSON-RPC 2.0 on stdout!
                    Console.SetOut(TextWriter.Null);
                }
                catch
                {
                }
            }

            try
            {
                var coordinator = new MarginAppHost(dataDir, pipeName, cliPipeCommand, winshunMode, winshunIn, winshunOut);
                return coordinator.Run();
            }
            finally
            {
                if (instanceMutex != null)
                {
                    if (ownsMutex)
                    {
                        try { instanceMutex.ReleaseMutex(); } catch { }
                    }
                    try { instanceMutex.Dispose(); } catch { }
                }
            }
        }

        private static void ConfigureRuntimeDefaults()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
                ServicePointManager.DefaultConnectionLimit = 32;
                ServicePointManager.Expect100Continue = false;
            }
            catch
            {
            }
        }

        private static int RunDemoScreenshotsMode(string outputDir)
        {
            EnsureUtf8StdOut();
            try
            {
                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                List<string> files = UiPreviewRunner.RenderAll(outputDir);
                for (int i = 0; i < files.Count; i++)
                {
                    Console.Out.WriteLine(files[i]);
                }
                Console.Out.Flush();
                app.Shutdown(0);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Demo screenshots failed: " + ex);
                return 1;
            }
        }

        private static int RunCliSelfTestMode()
        {
            EnsureUtf8StdOut();
            string tempDir = Path.Combine(Path.GetTempPath(), "MarginDesktopSelfTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                var store = new SettingsStore(tempDir);

                const string secretKey = "dpapi-selftest-probe-998877";
                string sampleV2 = "{\"schemaVersion\":2,\"targetLang\":\"zh-CN\",\"providers\":{\"openai-1\":{\"id\":\"openai-1\",\"name\":\"OpenAI Test\",\"preset\":\"openai\",\"protocol\":\"openai-chat\",\"enabled\":true,\"baseUrl\":\"https://api.openai.com/v1\",\"apiKeys\":[\"" + secretKey + "\"],\"model\":\"gpt-5-mini\"}},\"routing\":{\"webpage\":\"openai-1\"},\"glossary\":[{\"k\":\"KV Cache\",\"v\":\"\"}]}";
                var summary = store.ImportMarginJson(sampleV2);
                if (!summary.Ok) throw new InvalidOperationException("Margin v2 import failed.");

                string diskBytes = File.ReadAllText(store.SettingsFilePath, Encoding.UTF8);
                if (diskBytes.IndexOf(secretKey, StringComparison.Ordinal) >= 0)
                {
                    throw new InvalidOperationException("SECURITY VIOLATION: plaintext secret found on disk!");
                }

                var reloaded = new SettingsStore(tempDir).GetSnapshot();
                if (reloaded.Providers["openai-1"].ApiKeys[0] != secretKey)
                {
                    throw new InvalidOperationException("DPAPI roundtrip decryption mismatch.");
                }

                var ocrService = new ScreenCaptureOcrService();
                uint clipSeqBefore = Win32ClipboardSeq();
                byte[] testPng = CreateSelfTestBitmapPng("Margin Desktop OCR Ready");
                OcrRecognitionResultDto ocrRes = ocrService.RecognizePngAsync(testPng, "auto", CancellationToken.None).GetAwaiter().GetResult();
                uint clipSeqAfter = Win32ClipboardSeq();
                if (clipSeqBefore != clipSeqAfter)
                {
                    throw new InvalidOperationException("CLIPBOARD VIOLATION: OCR mutated system clipboard!");
                }
                if (!ocrRes.Ok || ocrRes.IsEmpty || ocrRes.Text.IndexOf("Margin", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    throw new InvalidOperationException("OCR recognition failed: " + ocrRes.Text);
                }

                var report = new Dictionary<string, object>(StringComparer.Ordinal);
                report["ok"] = true;
                report["dpapiZeroPlaintext"] = true;
                report["ocrText"] = ocrRes.Text;
                report["ocrElapsedMs"] = ocrRes.ElapsedMs;
                report["ocrLanguage"] = ocrRes.LanguageTag;
                report["clipboardUnchanged"] = true;
                Console.Out.WriteLine(JsonHelper.SerializeCompact(report));
                Console.Out.Flush();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Self-test failed: " + ex.Message);
                return 1;
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        [DllImport("user32.dll", EntryPoint = "GetClipboardSequenceNumber")]
        private static extern uint Win32ClipboardSeq();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        private static byte[] CreateSelfTestBitmapPng(string text)
        {
            using (var bmp = new Bitmap(560, 110, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.White);
                    using (var font = new Font("Segoe UI", 22f, System.Drawing.FontStyle.Regular))
                    {
                        g.DrawString(text, font, Brushes.Black, 18f, 32f);
                    }
                }
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }

        private static void EnsureUtf8StdOut()
        {
            try
            {
                Stream stdout = Console.OpenStandardOutput();
                if (stdout == null || stdout == Stream.Null)
                {
                    AttachConsole(-1);
                    stdout = Console.OpenStandardOutput();
                }
                if (stdout != null && stdout != Stream.Null)
                {
                    Console.SetOut(new StreamWriter(stdout, new UTF8Encoding(false)) { AutoFlush = true });
                }
            }
            catch
            {
            }
        }

        private static bool ShouldEnableWinShunMode(string[] args)
        {
            if (HasFlag(args, "--winshun"))
            {
                return true;
            }
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WS_PLUGIN_DIR")))
            {
                return true;
            }
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                if (!string.IsNullOrEmpty(baseDir) &&
                    File.Exists(Path.Combine(baseDir, "plugin.json")) &&
                    Console.IsInputRedirected)
                {
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        private static int RunExportPluginIconsMode(string outDir)
        {
            EnsureUtf8StdOut();
            try
            {
                if (string.IsNullOrWhiteSpace(outDir))
                {
                    throw new ArgumentException("Missing output directory for --export-plugin-icons.");
                }
                Directory.CreateDirectory(outDir);
                string lightPath = Path.Combine(outDir, "icon.png");
                string darkPath = Path.Combine(outDir, "icon.dark.png");
                File.WriteAllBytes(lightPath, RenderPluginBrandIconPng(128, false));
                File.WriteAllBytes(darkPath, RenderPluginBrandIconPng(128, true));
                Console.Out.WriteLine(lightPath);
                Console.Out.WriteLine(darkPath);
                Console.Out.Flush();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Export plugin icons failed: " + ex.Message);
                return 1;
            }
        }

        private static byte[] RenderPluginBrandIconPng(int size, bool darkVariant)
        {
            using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);

                    float pad = Math.Max(2f, size * 0.055f);
                    float w = size - pad * 2f;
                    float h = size - pad * 2f;
                    float r = Math.Max(4f, size * 0.21f);

                    Color sheetFill = darkVariant ? Color.FromArgb(255, 0x22, 0x1F, 0x1B) : Color.FromArgb(255, 0xFF, 0xFE, 0xFA);
                    Color sheetBorder = darkVariant ? Color.FromArgb(255, 0x48, 0x41, 0x38) : Color.FromArgb(255, 0xB8, 0xAC, 0x95);
                    Color ruleColor = darkVariant ? Color.FromArgb(255, 0xDF, 0x6B, 0x42) : Color.FromArgb(255, 0xC8, 0x5A, 0x32);
                    Color inkMain = darkVariant ? Color.FromArgb(255, 0xF2, 0xEC, 0xE1) : Color.FromArgb(255, 0x22, 0x1D, 0x17);
                    Color inkSoft = darkVariant ? Color.FromArgb(255, 0xA4, 0x9B, 0x8C) : Color.FromArgb(255, 0x80, 0x76, 0x65);

                    using (var sheetPath = CreateRoundedRectPath(pad, pad, w, h, r))
                    {
                        using (var fill = new SolidBrush(sheetFill))
                        {
                            g.FillPath(fill, sheetPath);
                        }
                        using (var pen = new Pen(sheetBorder, Math.Max(1.5f, size * 0.04f)))
                        {
                            g.DrawPath(pen, sheetPath);
                        }
                    }

                    float ruleX = pad + w * 0.26f;
                    float ruleW = Math.Max(3f, size * 0.105f);
                    float ruleTop = pad + h * 0.16f;
                    float ruleH = h * 0.68f;
                    using (var ruleBrush = new SolidBrush(ruleColor))
                    using (var rulePath = CreateRoundedRectPath(ruleX, ruleTop, ruleW, ruleH, ruleW * 0.45f))
                    {
                        g.FillPath(ruleBrush, rulePath);
                    }

                    float barX = ruleX + ruleW + Math.Max(3f, size * 0.10f);
                    float barH = Math.Max(3f, size * 0.09f);
                    float maxBarW = Math.Max(4f, (pad + w - Math.Max(4f, size * 0.14f)) - barX);

                    using (var mainBrush = new SolidBrush(inkMain))
                    using (var softBrush = new SolidBrush(inkSoft))
                    using (var p1 = CreateRoundedRectPath(barX, pad + h * 0.27f, maxBarW, barH, barH * 0.45f))
                    using (var p2 = CreateRoundedRectPath(barX, pad + h * 0.46f, maxBarW * 0.74f, barH, barH * 0.45f))
                    using (var p3 = CreateRoundedRectPath(barX, pad + h * 0.65f, maxBarW * 0.88f, barH, barH * 0.45f))
                    {
                        g.FillPath(mainBrush, p1);
                        g.FillPath(softBrush, p2);
                        g.FillPath(mainBrush, p3);
                    }
                }

                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }

        private static System.Drawing.Drawing2D.GraphicsPath CreateRoundedRectPath(float x, float y, float width, float height, float radius)
        {
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(width, height));
            if (d <= 0.1f)
            {
                path.AddRectangle(new RectangleF(x, y, width, height));
                return path;
            }
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + width - d, y, d, d, 270, 90);
            path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
            path.AddArc(x, y + height - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static bool HasFlag(string[] args, string flag)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static string FindOptionValue(string[] args, string optionName)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], optionName, StringComparison.OrdinalIgnoreCase))
                {
                    return (i + 1 < args.Length) ? args[i + 1] : "";
                }
                if (args[i] != null && args[i].StartsWith(optionName + "=", StringComparison.OrdinalIgnoreCase))
                {
                    return args[i].Substring(optionName.Length + 1);
                }
            }
            return null;
        }

        private static string ResolvePipeCommandFromArgs(string[] args)
        {
            if (HasFlag(args, "--quit") || HasFlag(args, "--exit")) return CliPipeCommands.Quit;
            if (HasFlag(args, "--region")) return CliPipeCommands.Region;
            if (HasFlag(args, "--quick")) return CliPipeCommands.Quick;
            if (HasFlag(args, "--settings")) return CliPipeCommands.Settings;
            if (HasFlag(args, "--simulate-triple-space")) return "simulate-triple-space";
            return null;
        }

        private static bool TrySendPipeCommand(string pipeName, string command, int timeoutMs)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out))
                {
                    client.Connect(timeoutMs);
                    using (var writer = new StreamWriter(client, new UTF8Encoding(false)))
                    {
                        writer.WriteLine(command);
                        writer.Flush();
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static string ComputeShortPathHash(string path)
        {
            string norm = (path ?? "").Trim().Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(norm));
                var sb = new StringBuilder(12);
                for (int i = 0; i < 6; i++)
                {
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                }
                return sb.ToString();
            }
        }
    }

    internal sealed class MarginAppHost : IWinShunHostActions
    {
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

        private delegate void WinEventDelegate(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hwnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(
            uint eventMin,
            uint eventMax,
            IntPtr hmodWinEventProc,
            WinEventDelegate lpfnWinEventProc,
            uint idProcess,
            uint idThread,
            uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        private static readonly Regex SecretTripwireRe = new Regex(
            @"-----BEGIN [A-Z ]*PRIVATE KEY-----|\b(?:sk-[A-Za-z0-9_-]{24,}|gh[pousr]_[A-Za-z0-9]{30,})\b",
            RegexOptions.Compiled);

        private readonly string _dataDirectory;
        private readonly string _pipeName;
        private readonly string _startupCommand;
        private readonly bool _winshunHosted;
        private readonly Stream _winshunStdIn;
        private readonly Stream _winshunStdOut;

        // Rooted WinEvent delegate so GC never collects it
        private readonly WinEventDelegate _winEventProc;
        private IntPtr _winEventHook;

        private Application _app;
        private SettingsStore _settingsStore;
        private TranslationCoordinator _coordinator;
        private TranslationEngineAdapter _engine;
        private ForegroundGuard _foregroundGuard;
        private ScreenCaptureOcrService _ocrService;
        private HookService _hookService;
        private HotkeyService _hotkeyService;
        private SelectionExtractor _selectionExtractor;
        private InputQuickTranslator _inputTranslator;
        private WindowPreferences _windowPrefs;
        private ThemeWatcher _themeWatcher;
        private TrayController _tray;
        private WinShunPluginBridge _winshunBridge;

        // Lazily instantiated UI surfaces for ~20-30MB cold resident memory!
        private SelectionToolbarWindow _toolbar;
        private DispatcherTimer _toolbarAutoHideTimer;
        private InputStatusPillWindow _inputStatusPill;
        private RegionOverlayWindow _regionOverlay;
        private ResultCardWindow _resultCard;
        private QuickTranslateWindow _quickWindow;
        private SettingsWindow _settingsWindow;

        private readonly Dictionary<string, ITranslationSession> _activeSessions = new Dictionary<string, ITranslationSession>(StringComparer.Ordinal);
        private CancellationTokenSource _pipeServerCts;
        private CancellationTokenSource _selectionExtractCts;
        private CancellationTokenSource _inputQuickCts;

        private string _pendingSelectionText;
        private PhysicalPoint _pendingSelectionPoint;
        private PhysicalPoint _activeInputPillAnchor;
        private volatile bool _inputCancelNotified;
        private volatile bool _inputPasteSuccessShown;
        private string _lastToolbarFingerprint;
        private long _lastToolbarShownAtMs;
        private IntPtr _lastPassiveHwnd;
        private string _lastPassiveText;
        private uint _lastSmartClipboardSeq;
        private bool _smartClipboardEnabled = true;
        private bool _selectionAutoToolbar = true;
        private volatile bool _cachedHooksEnabled = true;
        private volatile string _cachedRouteLabel = "Google Free · gtx";
        private volatile string[] _cachedRegisteredHotkeys = new string[0];
        private HashSet<string> _glossaryKeysAtSettingsOpen;
        private Dictionary<string, object> _lastHotkeyStatusMap;
        private int _lastHotkeyConflictCount;
        private InputTranslateTelemetrySnapshot _lastInputTelemetry;
        private readonly object _statusFileLock = new object();
        private readonly int _ownProcessId = System.Diagnostics.Process.GetCurrentProcess().Id;
        private bool _shuttingDown;

        public MarginAppHost(
            string dataDirectory,
            string pipeName,
            string startupCommand,
            bool winshunHosted,
            Stream winshunStdIn,
            Stream winshunStdOut)
        {
            _dataDirectory = dataDirectory;
            _pipeName = pipeName;
            _startupCommand = startupCommand;
            _winshunHosted = winshunHosted;
            _winshunStdIn = winshunStdIn;
            _winshunStdOut = winshunStdOut;
            _winEventProc = OnForegroundWindowChanged;
        }

        public int Run()
        {
            _app = new Application();
            _app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e)
            {
                e.Handled = true;
            };
            _app.SessionEnding += delegate
            {
                if (_windowPrefs != null) _windowPrefs.Flush();
                if (_coordinator != null) _coordinator.Cache.Flush();
            };

            _app.Startup += OnStartup;
            return _app.Run();
        }

        private void OnStartup(object sender, StartupEventArgs e)
        {
            _settingsStore = new SettingsStore(_dataDirectory);
            _coordinator = new TranslationCoordinator(_settingsStore);
            _engine = new TranslationEngineAdapter(_coordinator);
            _foregroundGuard = new ForegroundGuard(delegate { return _settingsStore.GetSnapshot(); });
            _ocrService = new ScreenCaptureOcrService();
            _hookService = new HookService();
            _hotkeyService = new HotkeyService();
            _selectionExtractor = new SelectionExtractor(_hookService);
            _inputTranslator = new InputQuickTranslator(_foregroundGuard, _hookService, _engine);
            _inputTranslator.TelemetryRecorded += delegate(InputTranslateTelemetrySnapshot tel)
            {
                _lastInputTelemetry = tel;
                RefreshRuntimeStatusFromCurrentSettings();
            };
            _inputTranslator.PhaseBTranslationStarting += delegate(PhysicalPoint anchor, string text)
            {
                _activeInputPillAnchor = anchor;
                EnsureInputStatusPill().ShowTranslating(anchor, text);
            };
            _inputTranslator.PasteCommitted += delegate(PhysicalPoint anchor)
            {
                _inputPasteSuccessShown = true;
                PostUi(delegate
                {
                    if (!_shuttingDown)
                    {
                        EnsureInputStatusPill().ShowSuccess(anchor, "已译写 · Ctrl+Z 撤回", 1300);
                    }
                });
            };
            _windowPrefs = new WindowPreferences(Path.Combine(_dataDirectory, "window-state.json"));

            _lastSmartClipboardSeq = GetClipboardSequenceNumber();

            _themeWatcher = new ThemeWatcher(
                _app.Dispatcher,
                delegate
                {
                    DesktopSettingsData snap = _settingsStore.GetSnapshot();
                    string mode = snap.UiColorMode ?? "system";
                    if (mode == "paper") return "light";
                    if (mode == "night") return "dark";
                    return mode;
                },
                PaperTheme.Apply);

            if (!_winshunHosted)
            {
                _tray = new TrayController();
                _tray.RegionTranslateRequested += delegate { BeginRegionCapture(); };
                _tray.QuickTranslateRequested += delegate { OpenQuickTranslateWindow(); };
                _tray.ShowLastResultRequested += delegate { EnsureResultCard().ShowExisting(); };
                _tray.SettingsRequested += delegate { OpenSettingsWindow(); };
                _tray.EnabledToggled += OnTrayEnabledToggled;
                _tray.ExitRequested += delegate { ShutdownCleanly(); };
            }

            _hookService.MouseSelectionCompleted += OnMouseSelectionCompleted;
            _hookService.PointerPressed += OnGlobalPointerPressed;
            _hookService.TripleSpaceTriggered += OnTripleSpaceTriggered;
            _hookService.EscapePressed += OnGlobalEscapePressed;
            _hotkeyService.HotkeyTriggered += OnHotkeyTriggered;

            _hookService.Start();
            ApplyRuntimeSettings(_settingsStore.GetSnapshot(), false);

            if (_winshunHosted && _winshunStdIn != null && _winshunStdOut != null)
            {
                _winshunBridge = new WinShunPluginBridge(this, _winshunStdIn, _winshunStdOut, true);
                _winshunBridge.Start();
            }

            // Event-driven foreground watcher (0% idle CPU!) to suspend/resume Alt+D & Alt+I on browsers
            _winEventHook = SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND,
                EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _winEventProc,
                0,
                0,
                WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            SyncBrowserHotkeyYieldState();

            _pipeServerCts = new CancellationTokenSource();
            Task.Run(delegate { return RunPipeServerLoopAsync(_pipeServerCts.Token); });

            _app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
            {
                if (!string.IsNullOrEmpty(_startupCommand))
                {
                    ExecutePipeCommand(_startupCommand);
                }
                GC.Collect(2, GCCollectionMode.Optimized, false);
            }));
        }

        private void OnForegroundWindowChanged(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hwnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime)
        {
            if (_shuttingDown) return;
            SyncBrowserHotkeyYieldState();
        }

        private void SyncBrowserHotkeyYieldState()
        {
            if (_shuttingDown || _hotkeyService == null || _foregroundGuard == null) return;
            DesktopSettingsData snap = _settingsStore.GetSnapshot();
            bool yieldEnabled = snap.Boundaries == null || snap.Boundaries.BrowserAutoYield;
            if (!yieldEnabled)
            {
                _hotkeyService.SetBrowserYieldSuspended(false);
                return;
            }
            ForegroundAppSnapshot fg = _foregroundGuard.GetForegroundSnapshot();
            bool isBrowser = _foregroundGuard.IsYieldedBrowserProcess(fg.ProcessName);
            _hotkeyService.SetBrowserYieldSuspended(isBrowser);
            if (isBrowser)
            {
                HideToolbarIfVisible();
            }
        }

        private void ApplyRuntimeSettings(DesktopSettingsData s, bool notifyHotkeyConflicts)
        {
            if (s == null) return;

            _selectionAutoToolbar = s.Selection == null || !string.Equals(s.Selection.TriggerMode, "off", StringComparison.OrdinalIgnoreCase);
            bool globalSel = s.Selection == null || s.Selection.Enabled;
            bool tripleSpace = s.Input == null || (s.Input.Enabled && s.Input.TripleSpaceTrigger);

            _hookService.SelectionHookEnabled = globalSel;
            _hookService.TripleSpaceHookEnabled = tripleSpace;
            _cachedHooksEnabled = globalSel || tripleSpace;
            if (s.Input != null && s.Input.TripleSpaceWindowMs >= 200)
            {
                _hookService.TripleSpaceWindowMs = s.Input.TripleSpaceWindowMs;
            }

            if (_tray != null)
            {
                _tray.UpdateEnabledState(globalSel || tripleSpace);
            }

            DesktopHotkeysData hk = s.Hotkeys ?? new DesktopHotkeysData();
            string errRegion;
            string errDirect;
            string errQuick;
            string errInput;
            string regGesture = hk.ScreenRegion ?? "Alt+S";
            string dirGesture = hk.DirectSelection ?? "Alt+D";
            string qckGesture = hk.QuickWindow ?? "Ctrl+Alt+T";
            string inpGesture = hk.InputTranslate ?? "Alt+I";

            bool okRegion = _hotkeyService.RegisterOrUpdate(HotkeySlot.RegionTranslate, regGesture, out errRegion);
            if (!okRegion && notifyHotkeyConflicts && !string.IsNullOrEmpty(errRegion) && _tray != null)
            {
                _tray.ShowBalloon("Margin Desktop", errRegion);
            }
            bool okDirect = _hotkeyService.RegisterOrUpdate(HotkeySlot.DirectSelection, dirGesture, out errDirect);
            if (!okDirect && notifyHotkeyConflicts && !string.IsNullOrEmpty(errDirect) && _tray != null)
            {
                _tray.ShowBalloon("Margin Desktop", errDirect);
            }
            bool okQuick = _hotkeyService.RegisterOrUpdate(HotkeySlot.QuickWindow, qckGesture, out errQuick);
            if (!okQuick && notifyHotkeyConflicts && !string.IsNullOrEmpty(errQuick) && _tray != null)
            {
                _tray.ShowBalloon("Margin Desktop", errQuick);
            }
            bool okInput = _hotkeyService.RegisterOrUpdate(HotkeySlot.InputQuickTranslate, inpGesture, out errInput);
            if (!okInput && notifyHotkeyConflicts && !string.IsNullOrEmpty(errInput) && _tray != null)
            {
                _tray.ShowBalloon("Margin Desktop", errInput);
            }

            var registeredList = new List<string>(4);
            if (okRegion && !string.IsNullOrWhiteSpace(regGesture)) registeredList.Add(regGesture);
            if (okDirect && !string.IsNullOrWhiteSpace(dirGesture)) registeredList.Add(dirGesture);
            if (okQuick && !string.IsNullOrWhiteSpace(qckGesture)) registeredList.Add(qckGesture);
            if (okInput && !string.IsNullOrWhiteSpace(inpGesture)) registeredList.Add(inpGesture);
            _cachedRegisteredHotkeys = registeredList.ToArray();
            if (_winshunBridge != null)
            {
                _winshunBridge.NotifyHotkeys(_cachedRegisteredHotkeys);
            }

            SyncBrowserHotkeyYieldState();

            if (_themeWatcher != null)
            {
                _themeWatcher.Refresh();
            }

            string routeLabel = ResolveDefaultRouteLabel(s);
            _cachedRouteLabel = routeLabel;
            if (_resultCard != null)
            {
                _resultCard.ConfigureDefaults(s.TargetLang ?? "zh-CN", routeLabel, 14.5);
            }
            if (_quickWindow != null)
            {
                _quickWindow.ConfigureDefaults(s.TargetLang ?? "zh-CN", routeLabel, 14.5);
            }

            WriteRuntimeStatusSnapshot(
                s,
                regGesture, okRegion, errRegion,
                dirGesture, okDirect, errDirect,
                qckGesture, okQuick, errQuick,
                inpGesture, okInput, errInput);
        }

        private void WriteRuntimeStatusSnapshot(
            DesktopSettingsData s,
            string regGesture, bool okRegion, string errRegion,
            string dirGesture, bool okDirect, string errDirect,
            string qckGesture, bool okQuick, string errQuick,
            string inpGesture, bool okInput, string errInput)
        {
            var hkMap = new Dictionary<string, object>(StringComparer.Ordinal);
            hkMap["RegionTranslate"] = BuildHotkeyStatusEntry(regGesture, okRegion, errRegion);
            hkMap["DirectSelection"] = BuildHotkeyStatusEntry(dirGesture, okDirect, errDirect);
            hkMap["QuickWindow"] = BuildHotkeyStatusEntry(qckGesture, okQuick, errQuick);
            hkMap["InputQuickTranslate"] = BuildHotkeyStatusEntry(inpGesture, okInput, errInput);
            int conflictCount = (okRegion ? 0 : 1) + (okDirect ? 0 : 1) + (okQuick ? 0 : 1) + (okInput ? 0 : 1);

            _lastHotkeyStatusMap = hkMap;
            _lastHotkeyConflictCount = conflictCount;
            WriteRuntimeStatusInternal(s, hkMap, conflictCount);
        }

        private void RefreshRuntimeStatusFromCurrentSettings()
        {
            if (_settingsStore == null) return;
            DesktopSettingsData s = _settingsStore.GetSnapshot();
            WriteRuntimeStatusInternal(s, _lastHotkeyStatusMap, _lastHotkeyConflictCount);
        }

        private void WriteRuntimeStatusInternal(DesktopSettingsData s, Dictionary<string, object> hkMap, int conflictCount)
        {
            if (s == null) return;
            lock (_statusFileLock)
            {
                try
                {
                    Directory.CreateDirectory(_dataDirectory);
                    var status = new Dictionary<string, object>(StringComparer.Ordinal);
                    status["pid"] = _ownProcessId;
                    status["hostMode"] = _winshunHosted ? "winshun" : "standalone";
                    status["standaloneTrayVisible"] = _tray != null;
                    status["updatedAtUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                    status["hookServiceRunning"] = _hookService != null && _hookService.IsRunning;
                    status["selectionHookEnabled"] = _hookService != null && _hookService.SelectionHookEnabled;
                    status["tripleSpaceHookEnabled"] = _hookService != null && _hookService.TripleSpaceHookEnabled;
                    status["tripleSpaceTriggerCount"] = _hookService != null ? _hookService.TripleSpaceTriggerCount : 0;
                    status["browserAutoYield"] = s.Boundaries == null || s.Boundaries.BrowserAutoYield;
                    status["tripleSpaceSafetyBlacklist"] = s.Boundaries == null || s.Boundaries.TripleSpaceSafetyBlacklist;
                    status["activeSelectionChannel"] = BuiltinCatalog.ResolveProviderIdForScene("selection", s);
                    status["activeVisionChannel"] = BuiltinCatalog.ResolveProviderIdForScene("image", s);

                    if (hkMap != null)
                    {
                        status["hotkeys"] = hkMap;
                        status["hotkeyConflictCount"] = conflictCount;
                    }

                    InputTranslateTelemetrySnapshot tel = _lastInputTelemetry;
                    if (tel != null)
                    {
                        var telMap = new Dictionary<string, object>(StringComparer.Ordinal);
                        telMap["updatedAtUtc"] = tel.UpdatedAtUtc ?? "";
                        telMap["trigger"] = tel.Trigger ?? "";
                        telMap["stage"] = tel.Stage ?? "";
                        telMap["ok"] = tel.Ok;
                        telMap["suppressionReason"] = tel.SuppressionReason ?? "";
                        telMap["fgProcess"] = tel.ForegroundProcess ?? "";
                        telMap["fgClass"] = tel.ForegroundClass ?? "";
                        telMap["extractionMethod"] = tel.ExtractionMethod ?? "";
                        telMap["rawDraftLength"] = tel.RawDraftLength;
                        telMap["cleanDraftLength"] = tel.CleanDraftLength;
                        telMap["latencyMs"] = tel.LatencyMs;
                        status["lastTripleSpaceOutcome"] = telMap;
                    }

                    string statusPath = Path.Combine(_dataDirectory, "runtime-status.json");
                    File.WriteAllText(statusPath, JsonHelper.SerializePretty(status), new UTF8Encoding(false));
                }
                catch
                {
                }
            }
        }

        private static Dictionary<string, object> BuildHotkeyStatusEntry(string gesture, bool ok, string err)
        {
            var d = new Dictionary<string, object>(StringComparer.Ordinal);
            d["gesture"] = gesture ?? "";
            d["registered"] = ok;
            d["error"] = err ?? "";
            return d;
        }

        private static string ResolveDefaultRouteLabel(DesktopSettingsData s)
        {
            string id = BuiltinCatalog.ResolveProviderIdForScene("selection", s);
            ProviderConfigData p;
            if (s.Providers != null && s.Providers.TryGetValue(id, out p) && p != null)
            {
                return string.Format("{0} · {1}", p.Name, p.Model);
            }
            return "Google Free · gtx";
        }

        private void OnTrayEnabledToggled(object sender, bool enabled)
        {
            DesktopSettingsData next = _settingsStore.GetSnapshot();
            next.Selection.Enabled = enabled;
            next.Input.Enabled = enabled;
            _settingsStore.Save(next, false);
            ApplyRuntimeSettings(next, false);
            if (!enabled)
            {
                HideToolbarIfVisible();
            }
        }

        private void OnGlobalPointerPressed(object sender, PointerDownOutsideEventArgs e)
        {
            if (_shuttingDown) return;
            CancelActiveInputTranslateByUserInterrupt();
            _app.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_toolbar != null && _toolbar.IsVisible && !_toolbar.ContainsScreenPoint(e.Point.X, e.Point.Y))
                {
                    HideToolbarIfVisible();
                }
            }));
        }

        private void OnGlobalEscapePressed(object sender, EventArgs e)
        {
            if (_shuttingDown) return;
            CancelActiveInputTranslateByUserInterrupt();
        }

        private void CancelActiveInputTranslateByUserInterrupt()
        {
            if (_inputTranslator == null || !_inputTranslator.IsBusy) return;
            CancellationTokenSource cts = _inputQuickCts;
            if (cts != null && !cts.IsCancellationRequested)
            {
                _inputCancelNotified = true;
                try { cts.Cancel(); } catch { }
                PostUi(delegate
                {
                    if (!_shuttingDown)
                    {
                        EnsureInputStatusPill().ShowFailure(_activeInputPillAnchor, "译写已取消", 900);
                    }
                });
            }
        }

        private InputStatusPillWindow EnsureInputStatusPill()
        {
            if (_inputStatusPill == null)
            {
                _inputStatusPill = new InputStatusPillWindow();
            }
            return _inputStatusPill;
        }

        private bool IsPointInsideOwnMarginWindows(PhysicalPoint pt)
        {
            if (_toolbar != null && _toolbar.IsVisible && _toolbar.ContainsScreenPoint(pt.X, pt.Y))
            {
                return true;
            }
            if (_resultCard != null && UiNative.ContainsScreenPoint(_resultCard.Window, pt.X, pt.Y))
            {
                return true;
            }
            if (_quickWindow != null && UiNative.ContainsScreenPoint(_quickWindow.Window, pt.X, pt.Y))
            {
                return true;
            }
            if (_settingsWindow != null && UiNative.ContainsScreenPoint(_settingsWindow.Window, pt.X, pt.Y))
            {
                return true;
            }
            return false;
        }

        private void OnMouseSelectionCompleted(object sender, MouseSelectionCompletedEventArgs e)
        {
            if (_shuttingDown || !_selectionAutoToolbar) return;
            if (_inputTranslator != null && _inputTranslator.ShouldSuppressPassiveSelection) return;

            _app.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_inputTranslator != null && _inputTranslator.ShouldSuppressPassiveSelection) return;
                if (_regionOverlay != null && _regionOverlay.IsActive) return;
                if (IsPointInsideOwnMarginWindows(e.UpPoint)) return;

                GuardEvaluation eval = _foregroundGuard.Evaluate(DesktopTriggerKind.SelectionToolbar, false);
                if (!eval.Allowed)
                {
                    return;
                }
                if (eval.Foreground != null && eval.Foreground.ProcessId == _ownProcessId)
                {
                    return;
                }

                DesktopSettingsData snap = _settingsStore.GetSnapshot();
                // NEVER simulate Ctrl+C in terminal emulators or password managers, or on non-selection clicks/scrolls in WeChat!
                bool unsafeChord = eval.Foreground != null && _foregroundGuard.IsUnsafeForSyntheticInputChords(eval.Foreground);
                string fgProc = eval.Foreground != null ? eval.Foreground.ProcessName : "";
                bool dragAllowsClip = SelectionExtractor.ShouldAllowPassiveClipboardFallbackForDrag(fgProc, e.DownPoint, e.UpPoint, e.IsMultiClick);
                bool allowClip = !unsafeChord && dragAllowsClip && snap.Boundaries != null && snap.Boundaries.ClipboardFallback;

                IntPtr fgHwnd = eval.Foreground != null ? eval.Foreground.Hwnd : IntPtr.Zero;
                CancelPreviousSelectionExtract();
                var cts = new CancellationTokenSource();
                _selectionExtractCts = cts;
                Task.Run(delegate { return ExtractAndPresentSelectionToolbarAsync(fgHwnd, e.DownPoint, e.UpPoint, allowClip, snap, cts.Token); });
            }));
        }

        private void PostUi(Action action)
        {
            if (_app == null || _app.Dispatcher == null) return;
            var op = _app.Dispatcher.BeginInvoke(action);
            GC.KeepAlive(op);
        }

        private async Task ExtractAndPresentSelectionToolbarAsync(
            IntPtr fgHwnd,
            PhysicalPoint downPoint,
            PhysicalPoint upPoint,
            bool allowClipboardFallback,
            DesktopSettingsData snap,
            CancellationToken ct)
        {
            // Small 35ms settle so target application finishes updating selection highlight
            await Task.Delay(35, ct).ConfigureAwait(false);
            SelectionExtractResultDto extracted = await _selectionExtractor.ExtractAsync(upPoint, allowClipboardFallback, true, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || !extracted.Ok || string.IsNullOrWhiteSpace(extracted.Text))
            {
                return;
            }
            if (SecretTripwireRe.IsMatch(extracted.Text))
            {
                return;
            }

            PostUi(delegate
            {
                if (_shuttingDown || ct.IsCancellationRequested) return;

                if (SelectionExtractor.ShouldSuppressStalePassiveSelection(
                        extracted, fgHwnd, downPoint, upPoint, _lastPassiveHwnd, _lastPassiveText))
                {
                    return;
                }

                string fp = extracted.Text + "|" + upPoint.X.ToString(CultureInfo.InvariantCulture) + "," + upPoint.Y.ToString(CultureInfo.InvariantCulture);
                long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (_toolbar != null && _toolbar.IsVisible && fp == _lastToolbarFingerprint && (nowMs - _lastToolbarShownAtMs) < 450)
                {
                    return;
                }

                _lastPassiveHwnd = fgHwnd;
                _lastPassiveText = extracted.Text;
                _pendingSelectionText = extracted.Text;
                _pendingSelectionPoint = upPoint;
                _lastToolbarFingerprint = fp;
                _lastToolbarShownAtMs = nowMs;

                if (snap.Selection != null && string.Equals(snap.Selection.TriggerMode, "instant", StringComparison.OrdinalIgnoreCase))
                {
                    StartSelectionCardTranslation(extracted.Text, upPoint, TranslationActionKind.Translate);
                }
                else
                {
                    SelectionToolbarWindow tb = EnsureToolbar();
                    tb.ShowAt(upPoint);
                    StartToolbarAutoHideTimer();
                }
            });
        }

        private void OnHotkeyTriggered(object sender, HotkeyTriggeredEventArgs e)
        {
            if (_shuttingDown) return;
            switch (e.Slot)
            {
                case HotkeySlot.RegionTranslate:
                    BeginRegionCapture();
                    break;
                case HotkeySlot.QuickWindow:
                    OpenQuickTranslateWindow();
                    break;
                case HotkeySlot.DirectSelection:
                    TriggerDirectSelectionTranslate(e.Cursor);
                    break;
                case HotkeySlot.InputQuickTranslate:
                    TriggerInputQuickTranslate(false);
                    break;
            }
        }

        private void OnTripleSpaceTriggered(object sender, EventArgs e)
        {
            if (_shuttingDown) return;
            _app.Dispatcher.BeginInvoke(new Action(delegate
            {
                TriggerInputQuickTranslate(true);
            }));
        }

        private void TriggerInputQuickTranslate(bool byTripleSpace)
        {
            if (_inputTranslator.IsBusy) return;

            DesktopTriggerKind trigKind = byTripleSpace ? DesktopTriggerKind.InputTripleSpace : DesktopTriggerKind.InputHotkey;
            GuardEvaluation preEval = _foregroundGuard.Evaluate(trigKind, false);
            if (!preEval.Allowed)
            {
                return;
            }

            if (byTripleSpace && preEval.Foreground != null)
            {
                IntPtr fgHwnd = preEval.Foreground.Hwnd;
                bool hasWitness = _hookService != null && _hookService.HasRecentTypingWitness(fgHwnd, 60000);
                if (!InputQuickTranslator.HasEditableFocusOrCaretForTripleSpace(preEval.Foreground, fgHwnd, hasWitness))
                {
                    return;
                }
            }

            if (_inputQuickCts != null)
            {
                try { _inputQuickCts.Cancel(); _inputQuickCts.Dispose(); } catch { }
            }

            _inputCancelNotified = false;
            _inputPasteSuccessShown = false;
            PhysicalPoint initialAnchor = InputQuickTranslator.ResolveInputStatusAnchorPoint(preEval.Foreground);
            _activeInputPillAnchor = initialAnchor;
            EnsureInputStatusPill().ShowTranslating(initialAnchor, "正在译写… · Esc 取消");

            var cts = new CancellationTokenSource();
            _inputQuickCts = cts;
            Task.Run(async delegate
            {
                InputQuickTranslateResultDto res = await _inputTranslator.TranslateFocusedInputAsync(byTripleSpace, cts.Token).ConfigureAwait(false);
                InputTranslateTelemetrySnapshot tel = _inputTranslator.LastTelemetry;
                string stage = tel != null ? (tel.Stage ?? "") : "";

                PostUi(delegate
                {
                    if (_shuttingDown) return;
                    if (res != null && res.Ok)
                    {
                        if (!_inputPasteSuccessShown)
                        {
                            EnsureInputStatusPill().ShowSuccess(_activeInputPillAnchor, "已译写 · Ctrl+Z 撤回", 1300);
                        }
                        return;
                    }

                    if (_inputCancelNotified || stage == "cancelled-by-user" || stage == "user-activity-aborted")
                    {
                        EnsureInputStatusPill().ShowFailure(_activeInputPillAnchor, "译写已取消", 900);
                        return;
                    }

                    if (stage == "focus-changed-during-translate" ||
                        stage == "control-bounds-changed-aborted" ||
                        stage == "paste-modifiers-or-focus-aborted")
                    {
                        EnsureInputStatusPill().ShowFailure(_activeInputPillAnchor, res != null && !string.IsNullOrWhiteSpace(res.ErrorMessage) ? res.ErrorMessage : "焦点已切换，已取消替换", 1600);
                        return;
                    }

                    if (stage == "translation-failed" || stage == "clipboard-busy-paste" || stage == "ephemeral-write-failed")
                    {
                        string errMsg = (res != null && !string.IsNullOrWhiteSpace(res.ErrorMessage)) ? res.ErrorMessage.Trim() : "请求失败";
                        if (errMsg.Length > 42) errMsg = errMsg.Substring(0, 42) + "…";
                        EnsureInputStatusPill().ShowFailure(_activeInputPillAnchor, "译写失败：" + errMsg, 2200);
                        return;
                    }

                    // Silent Phase A guard skip (empty box, no trailing spaces, IDE multi-line code buffer, non-editable viewer)
                    EnsureInputStatusPill().HidePill();
                });
            });
        }

        private void TriggerDirectSelectionTranslate(PhysicalPoint cursor)
        {
            GuardEvaluation eval = _foregroundGuard.Evaluate(DesktopTriggerKind.DirectSelectionHotkey, false);
            if (!eval.Allowed)
            {
                return;
            }

            HideToolbarIfVisible();
            bool unsafeChord = eval.Foreground != null && _foregroundGuard.IsUnsafeForSyntheticInputChords(eval.Foreground);
            CancelPreviousSelectionExtract();
            var cts = new CancellationTokenSource();
            _selectionExtractCts = cts;

            Task.Run(async delegate
            {
                SelectionExtractResultDto res = await _selectionExtractor.ExtractAsync(cursor, !unsafeChord, false, cts.Token).ConfigureAwait(false);
                if (cts.IsCancellationRequested || !res.Ok || string.IsNullOrWhiteSpace(res.Text))
                {
                    return;
                }
                PhysicalPoint anchor = res.HasAnchorRect
                    ? new PhysicalPoint(res.AnchorRect.Right, res.AnchorRect.Bottom)
                    : cursor;
                PostUi(delegate
                {
                    StartSelectionCardTranslation(res.Text, anchor, TranslationActionKind.Translate);
                });
            });
        }

        private void BeginRegionCapture()
        {
            if (_shuttingDown) return;
            HideToolbarIfVisible();
            RegionOverlayWindow overlay = EnsureRegionOverlay();
            if (overlay.IsActive) return;
            overlay.BeginCapture();
        }

        private void OnRegionCaptured(object sender, RegionCaptureEventArgs e)
        {
            if (_shuttingDown || e == null || e.PngBytes == null || e.PngBytes.Length == 0)
            {
                return;
            }

            DesktopSettingsData s = _settingsStore.GetSnapshot();
            string runId = Guid.NewGuid().ToString("N");
            string targetLang = s.TargetLang ?? "zh-CN";

            ResultCardWindow card = EnsureResultCard();
            card.ConfigureDefaults(targetLang, ResolveDefaultRouteLabel(s), 14.5);
            card.BeginRunForRegion(runId, e.ContractRect, e.PngBytes, "", targetLang, "正在识别屏幕文字…", false);

            var ocrAndTranslateCts = new CancellationTokenSource();
            Task.Run(async delegate
            {
                OcrRecognitionResultDto ocr = await _ocrService.RecognizePngAsync(e.PngBytes, s.SourceLang ?? "auto", ocrAndTranslateCts.Token).ConfigureAwait(false);
                if (ocrAndTranslateCts.IsCancellationRequested) return;

                if (ocr.Ok && !ocr.IsEmpty)
                {
                    string ocrEngineLabel = string.Equals(ocr.LanguageTag, "pp-ocrv6", StringComparison.OrdinalIgnoreCase) ? "PP-OCRv6" : "OCR";
                    string ocrBadge = string.Format(CultureInfo.InvariantCulture, "{0} · {1}ms", ocrEngineLabel, ocr.ElapsedMs);
                    PostUi(delegate
                    {
                        if (card.ActiveRunId != runId) return;
                        card.UpdateOcrSourceText(runId, ocr.Text, ocrBadge);
                        card.UpdateOcrBadge(ocrBadge);
                        var req = new TranslationRequestDto
                        {
                            RequestId = runId,
                            Scene = TranslationScene.Selection,
                            Action = TranslationActionKind.Translate,
                            SourceText = ocr.Text,
                            ImagePng = null,
                            SourceLang = "auto",
                            TargetLang = targetLang,
                            PreferStream = true
                        };
                        StartEngineSessionForResultCard(req);
                    });
                    return;
                }

                // Empty OCR: automatically escalate to Multimodal Vision LLM if configured!
                string unavailableReason;
                if (_engine.SupportsVision(null, out unavailableReason))
                {
                    PostUi(delegate
                    {
                        if (card.ActiveRunId != runId) return;
                        card.UpdateOcrBadge("Vision LLM");
                        card.OnRouteStarted(runId, null, "离线 OCR 未检出常规印刷体，已自动升级至视觉大模型精翻…");
                        var visionReq = new TranslationRequestDto
                        {
                            RequestId = runId,
                            Scene = TranslationScene.Image,
                            Action = TranslationActionKind.VisionRefine,
                            SourceText = "",
                            ImagePng = e.PngBytes,
                            SourceLang = "auto",
                            TargetLang = targetLang,
                            PreferStream = true
                        };
                        StartEngineSessionForResultCard(visionReq);
                    });
                }
                else
                {
                    PostUi(delegate
                    {
                        card.FailRun(runId, "未在选区内识别到清晰文字。若为艺术字、公式或复杂图表，可在设置中配置多模态模型后点击「视觉精翻」。");
                    });
                }
            });
        }

        private void StartSelectionCardTranslation(string text, PhysicalPoint anchor, TranslationActionKind action)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            DesktopSettingsData s = _settingsStore.GetSnapshot();
            string runId = Guid.NewGuid().ToString("N");
            string targetLang = s.TargetLang ?? "zh-CN";

            ResultCardWindow card = EnsureResultCard();
            card.ConfigureDefaults(targetLang, ResolveDefaultRouteLabel(s), 14.5);
            card.BeginRunForPoint(runId, anchor, text, action, targetLang, "正在流式译写…");

            var req = new TranslationRequestDto
            {
                RequestId = runId,
                Scene = TranslationScene.Selection,
                Action = action,
                SourceText = text,
                SourceLang = "auto",
                TargetLang = targetLang,
                PreferStream = true
            };
            StartEngineSessionForResultCard(req);
        }

        private void StartEngineSessionForResultCard(TranslationRequestDto req)
        {
            CancelSessionIfPresent(req.RequestId);
            ITranslationSession session = _engine.CreateSession(req);
            _activeSessions[req.RequestId] = session;

            session.Progress += delegate(object s, TranslationStreamProgressEventArgs prog)
            {
                _app.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_resultCard != null) _resultCard.ApplyStreamProgress(prog);
                }));
            };
            session.Completed += delegate(object s, TranslationCompletedEventArgs done)
            {
                _app.Dispatcher.BeginInvoke(new Action(delegate
                {
                    _activeSessions.Remove(req.RequestId);
                    session.Dispose();
                    if (_resultCard != null) _resultCard.ApplyCompletedResult(done.Result);
                }));
            };
            session.Start();
        }

        private void OpenQuickTranslateWindow()
        {
            if (_shuttingDown) return;
            HideToolbarIfVisible();

            DesktopSettingsData s = _settingsStore.GetSnapshot();
            QuickTranslateWindow quick = EnsureQuickWindow();
            quick.ConfigureDefaults(s.TargetLang ?? "zh-CN", ResolveDefaultRouteLabel(s), 14.5);

            string freshText = null;
            byte[] freshImgPng = null;
            int imgW = 0;
            int imgH = 0;

            uint curSeq = GetClipboardSequenceNumber();
            if (_smartClipboardEnabled && curSeq != _lastSmartClipboardSeq)
            {
                _lastSmartClipboardSeq = curSeq;
                if (!ClipboardTransactionHelper.HasFormat("ExcludeClipboardContentFromMonitorProcessing"))
                {
                    try
                    {
                        if (Clipboard.ContainsImage())
                        {
                            BitmapSource bmp = Clipboard.GetImage();
                            if (bmp != null)
                            {
                                imgW = bmp.PixelWidth;
                                imgH = bmp.PixelHeight;
                                freshImgPng = EncodeBitmapSourceToPng(bmp);
                            }
                        }
                        else if (Clipboard.ContainsText())
                        {
                            string clipTxt = Clipboard.GetText();
                            if (!string.IsNullOrWhiteSpace(clipTxt) && clipTxt.Length <= 8000 && !SecretTripwireRe.IsMatch(clipTxt))
                            {
                                freshText = clipTxt.Trim();
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }

            quick.ShowWithSmartClipboard(freshText, freshImgPng, imgW, imgH);
        }

        private void HandleQuickWindowTranslateRequested(object sender, CardTranslateRequestEventArgs e)
        {
            if (e == null) return;
            QuickTranslateWindow quick = EnsureQuickWindow();

            // When translating a clipboard image without UseVision, run fast Win11 OCR first, then translate!
            if (!e.UseVision && e.ImagePng != null && e.ImagePng.Length > 0 && string.IsNullOrWhiteSpace(e.SourceText))
            {
                string runId = e.RunId;
                DesktopSettingsData s = _settingsStore.GetSnapshot();
                Task.Run(async delegate
                {
                    OcrRecognitionResultDto ocr = await _ocrService.RecognizePngAsync(e.ImagePng, s.SourceLang ?? "auto", CancellationToken.None).ConfigureAwait(false);
                    if (ocr.Ok && !ocr.IsEmpty)
                    {
                        string ocrEngineLabel = string.Equals(ocr.LanguageTag, "pp-ocrv6", StringComparison.OrdinalIgnoreCase) ? "PP-OCRv6" : "OCR";
                        string badge = string.Format(CultureInfo.InvariantCulture, "{0} · {1}ms", ocrEngineLabel, ocr.ElapsedMs);
                        PostUi(delegate
                        {
                            quick.UpdateOcrExtractedText(runId, ocr.Text, badge);
                            var req = new TranslationRequestDto
                            {
                                RequestId = runId,
                                Scene = TranslationScene.QuickWindow,
                                Action = TranslationActionKind.Translate,
                                SourceText = ocr.Text,
                                SourceLang = "auto",
                                TargetLang = string.IsNullOrWhiteSpace(e.TargetLanguage) ? "auto" : e.TargetLanguage,
                                PreferStream = true,
                                BypassCache = true
                            };
                            StartEngineSessionForQuickWindow(req);
                        });
                        return;
                    }

                    string reason;
                    if (_engine.SupportsVision(null, out reason))
                    {
                        PostUi(delegate
                        {
                            var vReq = e.ToTranslationRequestDto(TranslationScene.Image);
                            vReq.Action = TranslationActionKind.VisionRefine;
                            vReq.ImagePng = e.ImagePng;
                            StartEngineSessionForQuickWindow(vReq);
                        });
                    }
                    else
                    {
                        PostUi(delegate
                        {
                            quick.FailRun(runId, "图片中未识别到常规文字；请配置视觉大模型后点击「视觉精翻」。");
                        });
                    }
                });
                return;
            }

            TranslationRequestDto dto = e.ToTranslationRequestDto(TranslationScene.QuickWindow);
            dto.BypassCache = true;
            StartEngineSessionForQuickWindow(dto);
        }

        private void StartEngineSessionForQuickWindow(TranslationRequestDto req)
        {
            CancelSessionIfPresent(req.RequestId);
            ITranslationSession session = _engine.CreateSession(req);
            _activeSessions[req.RequestId] = session;

            session.Progress += delegate(object s, TranslationStreamProgressEventArgs prog)
            {
                _app.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_quickWindow != null) _quickWindow.ApplyStreamProgress(prog);
                }));
            };
            session.Completed += delegate(object s, TranslationCompletedEventArgs done)
            {
                _app.Dispatcher.BeginInvoke(new Action(delegate
                {
                    _activeSessions.Remove(req.RequestId);
                    session.Dispose();
                    if (_quickWindow != null) _quickWindow.ApplyCompletedResult(done.Result);
                }));
            };
            session.Start();
        }

        private void OpenSettingsWindow()
        {
            if (_shuttingDown) return;
            HideToolbarIfVisible();
            SettingsWindow sw = EnsureSettingsWindow();
            sw.LoadModel(BuildUiSettingsModel(null));
            sw.ShowStudio();
        }

        private static string NormalizeGlossaryDomain(string domain)
        {
            if (string.IsNullOrWhiteSpace(domain)) return null;
            string d = domain.Trim();
            return string.Equals(d, "general", StringComparison.OrdinalIgnoreCase) ? null : d;
        }

        private static string MakeGlossaryIdentityKey(string k, string domain)
        {
            string cleanK = (k ?? "").Trim().ToLowerInvariant();
            string cleanDom = (NormalizeGlossaryDomain(domain) ?? "").ToLowerInvariant();
            return cleanK + "@@" + cleanDom;
        }

        private void SnapshotGlossaryKeysForSettingsSession(DesktopSettingsData s)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (s != null && s.Glossary != null)
            {
                for (int i = 0; i < s.Glossary.Count; i++)
                {
                    var g = s.Glossary[i];
                    if (g != null && !string.IsNullOrWhiteSpace(g.K))
                    {
                        keys.Add(MakeGlossaryIdentityKey(g.K, g.Domain));
                    }
                }
            }
            _glossaryKeysAtSettingsOpen = keys;
        }

        private UiSettingsModel BuildUiSettingsModel(UiImportSummary lastImport)
        {
            DesktopSettingsData s = _settingsStore.GetSnapshot();
            SnapshotGlossaryKeysForSettingsSession(s);
            string activeTransId = BuiltinCatalog.ResolveProviderIdForScene("selection", s);
            ProviderConfigData activeTransProv;
            string activeTransModel = (s.Providers.TryGetValue(activeTransId, out activeTransProv) && activeTransProv != null)
                ? activeTransProv.Model
                : "gtx";

            string visionId = !string.IsNullOrWhiteSpace(s.DedicatedVisionProviderId)
                ? s.DedicatedVisionProviderId
                : ((s.Routing != null && s.Routing.Image != "inherit") ? s.Routing.Image : "");
            ProviderConfigData visionProv;
            string visionModel = !string.IsNullOrWhiteSpace(s.DedicatedVisionModel)
                ? s.DedicatedVisionModel
                : ((!string.IsNullOrEmpty(visionId) && s.Providers.TryGetValue(visionId, out visionProv) && visionProv != null) ? visionProv.Model : "");

            string uiTheme = "system";
            if (s.UiColorMode == "paper" || s.UiColorMode == "light") uiTheme = "light";
            else if (s.UiColorMode == "night" || s.UiColorMode == "dark") uiTheme = "dark";

            var m = new UiSettingsModel();
            m.ThemeMode = uiTheme;
            m.TargetLanguage = s.TargetLang ?? "zh-CN";
            m.ActiveTranslationChannelId = activeTransId;
            m.ActiveTranslationModel = activeTransModel;
            m.ActiveVisionChannelId = visionId ?? "";
            m.ActiveVisionModel = visionModel ?? "";

            m.GlobalSelectionEnabled = s.Selection == null || s.Selection.Enabled;
            m.SelectionToolbarAutoShow = s.Selection == null || !string.Equals(s.Selection.TriggerMode, "off", StringComparison.OrdinalIgnoreCase);
            m.InputTripleSpaceEnabled = s.Input == null || (s.Input.Enabled && s.Input.TripleSpaceTrigger);
            m.SmartClipboardAutoTranslate = _smartClipboardEnabled;

            DesktopHotkeysData hk = s.Hotkeys ?? new DesktopHotkeysData();
            m.RegionHotkey = hk.ScreenRegion ?? "Alt+S";
            m.DirectSelectionHotkey = hk.DirectSelection ?? "Alt+D";
            m.QuickWindowHotkey = hk.QuickWindow ?? "Ctrl+Alt+T";
            m.InputTranslateHotkey = hk.InputTranslate ?? "Alt+I";

            SmartBoundariesData bd = s.Boundaries ?? new SmartBoundariesData();
            m.BrowserAutoYield = bd.BrowserAutoYield;
            m.SuppressTripleSpaceInSensitiveApps = bd.TripleSpaceSafetyBlacklist;
            m.LaunchAtLoginSilentTray = bd.AutoStartInTray;
            if (bd.CustomBlockedProcesses != null && bd.CustomBlockedProcesses.Count > 0)
            {
                for (int i = 0; i < bd.CustomBlockedProcesses.Count; i++)
                {
                    if (!m.TripleSpaceBlacklist.Contains(bd.CustomBlockedProcesses[i]))
                    {
                        m.TripleSpaceBlacklist.Add(bd.CustomBlockedProcesses[i]);
                    }
                }
            }

            m.Channels = SettingsWindow.FromContractChannels(CoreContractBridge.BuildChannelSummaries(s));
            m.Glossary = SettingsWindow.FromContractGlossary(CoreContractBridge.BuildGlossaryDtos(s));
            m.LastImport = lastImport;
            return m;
        }

        private void OnUiSettingsSaved(UiSettingsModel uiModel)
        {
            if (uiModel == null) return;
            DesktopSettingsData next = _settingsStore.GetSnapshot();

            next.TargetLang = MarginConfigImporter.NormalizeLang(uiModel.TargetLanguage, "zh-CN");
            next.UiColorMode = uiModel.ThemeMode == "dark" ? "night" : (uiModel.ThemeMode == "light" ? "paper" : "system");
            _smartClipboardEnabled = uiModel.SmartClipboardAutoTranslate;

            next.Selection.Enabled = uiModel.GlobalSelectionEnabled;
            if (uiModel.SelectionToolbarAutoShow)
            {
                string prevTrigger = next.Selection != null ? next.Selection.TriggerMode : null;
                if (!string.Equals(prevTrigger, "instant", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(prevTrigger, "dot", StringComparison.OrdinalIgnoreCase))
                {
                    next.Selection.TriggerMode = "icon";
                }
            }
            else
            {
                next.Selection.TriggerMode = "off";
            }
            next.Input.Enabled = uiModel.InputTripleSpaceEnabled || !string.Equals(uiModel.InputTranslateHotkey, "关闭快捷键", StringComparison.OrdinalIgnoreCase);
            next.Input.TripleSpaceTrigger = uiModel.InputTripleSpaceEnabled;

            next.Hotkeys.ScreenRegion = uiModel.RegionHotkey;
            next.Hotkeys.DirectSelection = uiModel.DirectSelectionHotkey;
            next.Hotkeys.QuickWindow = uiModel.QuickWindowHotkey;
            next.Hotkeys.InputTranslate = uiModel.InputTranslateHotkey;

            next.Boundaries.BrowserAutoYield = uiModel.BrowserAutoYield;
            next.Boundaries.TripleSpaceSafetyBlacklist = uiModel.SuppressTripleSpaceInSensitiveApps;
            next.Boundaries.AutoStartInTray = uiModel.LaunchAtLoginSilentTray;
            next.Boundaries.CustomBlockedProcesses = uiModel.TripleSpaceBlacklist ?? new List<string>();

            // Sync channels added/updated in UI
            if (uiModel.Channels != null)
            {
                for (int i = 0; i < uiModel.Channels.Count; i++)
                {
                    UiChannelItem ch = uiModel.Channels[i];
                    if (ch == null || string.IsNullOrWhiteSpace(ch.Id)) continue;
                    ProviderConfigData existing;
                    if (!next.Providers.TryGetValue(ch.Id, out existing) || existing == null)
                    {
                        existing = new ProviderConfigData();
                        existing.Id = ch.Id;
                        existing.Preset = ch.Protocol == "anthropic-messages" ? "anthropic"
                            : (ch.Protocol == "deeplx" ? "deeplx"
                            : (ch.Protocol == "google-web" ? "google-free" : "openai"));
                        next.Providers[ch.Id] = existing;
                        if (!next.ProviderOrder.Contains(ch.Id))
                        {
                            next.ProviderOrder.Insert(0, ch.Id);
                        }
                    }
                    existing.Name = string.IsNullOrWhiteSpace(ch.Name) ? ch.Id : ch.Name;
                    existing.Protocol = string.IsNullOrWhiteSpace(ch.Protocol) ? "openai-chat" : ch.Protocol;
                    if (!string.IsNullOrWhiteSpace(ch.BaseUrl)) existing.BaseUrl = ch.BaseUrl.Trim();
                    if (!string.IsNullOrWhiteSpace(ch.Model)) existing.Model = ch.Model.Trim();
                    existing.Enabled = ch.Enabled;
                    if (!string.IsNullOrWhiteSpace(ch.NewRawApiKey))
                    {
                        existing.ApiKeys = MarginConfigImporter.SplitMultiValues(ch.NewRawApiKey);
                    }
                }
            }

            string prevSelectionChannelId = BuiltinCatalog.ResolveProviderIdForScene("selection", next);
            if (!string.IsNullOrWhiteSpace(uiModel.ActiveTranslationChannelId) &&
                next.Providers.ContainsKey(uiModel.ActiveTranslationChannelId))
            {
                if (!string.Equals(uiModel.ActiveTranslationChannelId, prevSelectionChannelId, StringComparison.OrdinalIgnoreCase))
                {
                    next.Routing.Webpage = uiModel.ActiveTranslationChannelId;
                    next.Routing.Selection = "inherit";
                }
                if (!string.IsNullOrWhiteSpace(uiModel.ActiveTranslationModel))
                {
                    next.Providers[uiModel.ActiveTranslationChannelId].Model = uiModel.ActiveTranslationModel.Trim();
                }
            }

            if (!string.IsNullOrWhiteSpace(uiModel.ActiveVisionChannelId) &&
                next.Providers.ContainsKey(uiModel.ActiveVisionChannelId))
            {
                next.Routing.Image = uiModel.ActiveVisionChannelId;
                next.DedicatedVisionProviderId = uiModel.ActiveVisionChannelId;
                next.DedicatedVisionModel = string.IsNullOrWhiteSpace(uiModel.ActiveVisionModel) ? null : uiModel.ActiveVisionModel.Trim();
            }
            else
            {
                next.Routing.Image = "inherit";
                next.DedicatedVisionProviderId = null;
                next.DedicatedVisionModel = null;
            }

            // Sync glossary edits while preserving Group/Note metadata, stripping "general" domain,
            // and keeping terms added concurrently via ResultCardWindow "+ 存术语" while Settings was open.
            var prevGlossaryList = new List<GlossaryEntryData>(next.Glossary ?? new List<GlossaryEntryData>());
            var prevGlossaryMap = new Dictionary<string, GlossaryEntryData>(StringComparer.Ordinal);
            for (int i = 0; i < prevGlossaryList.Count; i++)
            {
                var pg = prevGlossaryList[i];
                if (pg != null && !string.IsNullOrWhiteSpace(pg.K))
                {
                    string key = MakeGlossaryIdentityKey(pg.K, pg.Domain);
                    if (!prevGlossaryMap.ContainsKey(key))
                    {
                        prevGlossaryMap[key] = pg;
                    }
                }
            }

            var rebuiltGlossary = new List<GlossaryEntryData>();
            var rebuiltKeys = new HashSet<string>(StringComparer.Ordinal);
            var contractGlossary = SettingsWindow.ToContractGlossary(uiModel.Glossary);
            for (int i = 0; i < contractGlossary.Count; i++)
            {
                var g = contractGlossary[i];
                if (g == null || string.IsNullOrWhiteSpace(g.K)) continue;
                string normDom = NormalizeGlossaryDomain(g.Domain);
                string idKey = MakeGlossaryIdentityKey(g.K, normDom);
                GlossaryEntryData prevMatch;
                prevGlossaryMap.TryGetValue(idKey, out prevMatch);

                rebuiltGlossary.Add(new GlossaryEntryData
                {
                    K = g.K.Trim(),
                    V = g.V ?? "",
                    Domain = normDom,
                    CaseSensitive = g.CaseSensitive,
                    Enabled = g.Enabled,
                    Group = !string.IsNullOrWhiteSpace(g.Group) ? g.Group : (prevMatch != null ? prevMatch.Group : null),
                    Note = !string.IsNullOrWhiteSpace(g.Note) ? g.Note : (prevMatch != null ? prevMatch.Note : null)
                });
                rebuiltKeys.Add(idKey);
            }

            for (int i = 0; i < prevGlossaryList.Count; i++)
            {
                var pg = prevGlossaryList[i];
                if (pg == null || string.IsNullOrWhiteSpace(pg.K)) continue;
                string idKey = MakeGlossaryIdentityKey(pg.K, pg.Domain);
                if (!rebuiltKeys.Contains(idKey) &&
                    _glossaryKeysAtSettingsOpen != null &&
                    !_glossaryKeysAtSettingsOpen.Contains(idKey))
                {
                    var clone = pg.Clone();
                    clone.Domain = NormalizeGlossaryDomain(clone.Domain);
                    rebuiltGlossary.Insert(0, clone);
                    rebuiltKeys.Add(idKey);
                }
            }

            next.Glossary = rebuiltGlossary;
            SnapshotGlossaryKeysForSettingsSession(next);

            _settingsStore.Save(next, true);
            ApplyRuntimeSettings(next, true);
        }

        private SelectionToolbarWindow EnsureToolbar()
        {
            if (_toolbar == null)
            {
                _toolbar = new SelectionToolbarWindow();
                _toolbar.ActionKindChosen += delegate(TranslationActionKind kind)
                {
                    StopToolbarAutoHideTimer();
                    StartSelectionCardTranslation(_pendingSelectionText, _pendingSelectionPoint, kind);
                };
                _toolbar.SettingsRequested += delegate
                {
                    StopToolbarAutoHideTimer();
                    OpenSettingsWindow();
                };
            }
            return _toolbar;
        }

        private void StartToolbarAutoHideTimer()
        {
            if (_toolbarAutoHideTimer == null)
            {
                _toolbarAutoHideTimer = new DispatcherTimer();
                _toolbarAutoHideTimer.Interval = TimeSpan.FromMilliseconds(5500);
                _toolbarAutoHideTimer.Tick += delegate
                {
                    StopToolbarAutoHideTimer();
                    HideToolbarIfVisible();
                };
            }
            _toolbarAutoHideTimer.Stop();
            _toolbarAutoHideTimer.Start();
        }

        private void StopToolbarAutoHideTimer()
        {
            if (_toolbarAutoHideTimer != null)
            {
                _toolbarAutoHideTimer.Stop();
            }
        }

        private void HideToolbarIfVisible()
        {
            StopToolbarAutoHideTimer();
            if (_toolbar != null && _toolbar.IsVisible)
            {
                _toolbar.Hide(false);
            }
        }

        private RegionOverlayWindow EnsureRegionOverlay()
        {
            if (_regionOverlay == null)
            {
                _regionOverlay = new RegionOverlayWindow();
                _regionOverlay.RegionSelected += OnRegionCaptured;
            }
            return _regionOverlay;
        }

        private ResultCardWindow EnsureResultCard()
        {
            if (_resultCard == null)
            {
                _resultCard = new ResultCardWindow(_windowPrefs);
                _resultCard.TranslateRequested += delegate(object s, CardTranslateRequestEventArgs e)
                {
                    var req = e.ToTranslationRequestDto(e.UseVision ? TranslationScene.Image : TranslationScene.Selection);
                    req.BypassCache = true;
                    StartEngineSessionForResultCard(req);
                };
                _resultCard.CancelRequested += delegate(object s, string runId)
                {
                    CancelSessionIfPresent(runId);
                };
                _resultCard.GlossarySaved += delegate(object s, GlossarySaveRequestEventArgs e)
                {
                    _settingsStore.UpsertGlossaryTerm(e.SourceTerm, e.TargetTerm, e.Domain, false);
                };
                _resultCard.SettingsRequested += delegate
                {
                    OpenSettingsWindow();
                };
            }
            return _resultCard;
        }

        private QuickTranslateWindow EnsureQuickWindow()
        {
            if (_quickWindow == null)
            {
                _quickWindow = new QuickTranslateWindow(_windowPrefs);
                _quickWindow.TranslateRequested += HandleQuickWindowTranslateRequested;
                _quickWindow.CancelRequested += delegate(object s, string runId)
                {
                    CancelSessionIfPresent(runId);
                };
                _quickWindow.SettingsRequested += delegate
                {
                    OpenSettingsWindow();
                };
            }
            return _quickWindow;
        }

        private SettingsWindow EnsureSettingsWindow()
        {
            if (_settingsWindow == null)
            {
                _settingsWindow = new SettingsWindow(_windowPrefs);
                _settingsWindow.ImportMarginJsonHandler = delegate(string rawJson)
                {
                    MarginConfigImportSummaryDto dto = _settingsStore.ImportMarginJson(rawJson);
                    UiImportSummary uiSum = UiImportSummary.FromContract(dto);
                    if (dto.Ok)
                    {
                        ApplyRuntimeSettings(_settingsStore.GetSnapshot(), false);
                        _app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                        {
                            if (_settingsWindow != null)
                            {
                                _settingsWindow.LoadModel(BuildUiSettingsModel(uiSum));
                            }
                        }));
                    }
                    return uiSum;
                };
                _settingsWindow.TestConnectionHandler = delegate(string channelId, string modelOverride)
                {
                    DesktopSettingsData snap = _settingsStore.GetSnapshot();
                    if (string.IsNullOrWhiteSpace(channelId) || snap.Providers == null || !snap.Providers.ContainsKey(channelId))
                    {
                        return new ConnectionTestResult
                        {
                            Success = false,
                            LatencyMs = 0,
                            Message = "请先点击右下角「保存设置」后再测试新建通道。"
                        };
                    }

                    try
                    {
                        using (var cts = new CancellationTokenSource(18000))
                        {
                            TranslationResultDto res = Task.Run(delegate
                            {
                                return _engine.TestChannelAsync(channelId, modelOverride, cts.Token);
                            }).GetAwaiter().GetResult();

                            return new ConnectionTestResult
                            {
                                Success = res.Ok,
                                LatencyMs = res.Diagnostic != null ? res.Diagnostic.LatencyMs : 0,
                                Message = res.Ok ? "连通正常" : res.ErrorMessage
                            };
                        }
                    }
                    catch (Exception ex)
                    {
                        return new ConnectionTestResult
                        {
                            Success = false,
                            LatencyMs = 0,
                            Message = "连接测试异常：" + ex.Message
                        };
                    }
                };
                _settingsWindow.SettingsSaved += OnUiSettingsSaved;
                _settingsWindow.ThemePreviewChanged += delegate(string mode)
                {
                    if (mode == "dark") PaperTheme.Apply(true);
                    else if (mode == "light") PaperTheme.Apply(false);
                    else if (_themeWatcher != null) _themeWatcher.Refresh();
                };
            }
            return _settingsWindow;
        }

        private void CancelSessionIfPresent(string runId)
        {
            if (string.IsNullOrEmpty(runId)) return;
            ITranslationSession existing;
            if (_activeSessions.TryGetValue(runId, out existing))
            {
                _activeSessions.Remove(runId);
                existing.Cancel();
                existing.Dispose();
            }
        }

        private void CancelPreviousSelectionExtract()
        {
            if (_selectionExtractCts != null)
            {
                try { _selectionExtractCts.Cancel(); _selectionExtractCts.Dispose(); } catch { }
                _selectionExtractCts = null;
            }
        }

        private async Task RunPipeServerLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream server = null;
                bool failed = false;
                try
                {
                    server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await Task.Factory.FromAsync(server.BeginWaitForConnection, server.EndWaitForConnection, null).ConfigureAwait(false);
                    if (ct.IsCancellationRequested)
                    {
                        server.Dispose();
                        break;
                    }
                    string cmdLine;
                    using (var reader = new StreamReader(server, Encoding.UTF8))
                    {
                        cmdLine = await reader.ReadLineAsync().ConfigureAwait(false);
                    }
                    if (!string.IsNullOrWhiteSpace(cmdLine))
                    {
                        string trimmed = cmdLine.Trim();
                        PostUi(delegate { ExecutePipeCommand(trimmed); });
                    }
                }
                catch
                {
                    failed = true;
                }
                finally
                {
                    if (server != null)
                    {
                        try { server.Dispose(); } catch { }
                    }
                }

                if (failed && !ct.IsCancellationRequested)
                {
                    await Task.Delay(100).ConfigureAwait(false);
                }
            }
        }

        private void ExecutePipeCommand(string command)
        {
            if (_shuttingDown || string.IsNullOrWhiteSpace(command)) return;
            string cmd = command.Trim().ToLowerInvariant();
            if (cmd == CliPipeCommands.Quit)
            {
                ShutdownCleanly();
            }
            else if (cmd == CliPipeCommands.Region)
            {
                BeginRegionCapture();
            }
            else if (cmd == CliPipeCommands.Quick)
            {
                OpenQuickTranslateWindow();
            }
            else if (cmd == CliPipeCommands.Settings)
            {
                OpenSettingsWindow();
            }
            else if (cmd == "simulate-triple-space")
            {
                if (_hookService != null)
                {
                    if (_foregroundGuard != null)
                    {
                        ForegroundAppSnapshot fg = _foregroundGuard.GetForegroundSnapshot();
                        if (fg != null && fg.Hwnd != IntPtr.Zero)
                        {
                            _hookService.RecordTypingWitnessForTesting(fg.Hwnd);
                        }
                    }
                    int t0 = Environment.TickCount;
                    _hookService.SimulatePhysicalKeyForTesting(0x0100, 0x20, t0);
                    _hookService.SimulatePhysicalKeyForTesting(0x0101, 0x20, t0 + 40);
                    _hookService.SimulatePhysicalKeyForTesting(0x0100, 0x20, t0 + 180);
                    _hookService.SimulatePhysicalKeyForTesting(0x0101, 0x20, t0 + 220);
                    _hookService.SimulatePhysicalKeyForTesting(0x0100, 0x20, t0 + 360);
                    _hookService.SimulatePhysicalKeyForTesting(0x0101, 0x20, t0 + 400);
                }
            }
        }

        private static byte[] EncodeBitmapSourceToPng(BitmapSource source)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var ms = new MemoryStream())
            {
                encoder.Save(ms);
                return ms.ToArray();
            }
        }

        // =====================================================================
        // IWinShunHostActions Implementation (Thread-Safe Marshal to WPF UI)
        // =====================================================================

        ITranslationEngine IWinShunHostActions.Engine
        {
            get { return _engine; }
        }

        DesktopSettingsData IWinShunHostActions.GetSettingsSnapshot()
        {
            return _settingsStore != null ? _settingsStore.GetSnapshot() : new DesktopSettingsData();
        }

        string IWinShunHostActions.GetActiveRouteLabel()
        {
            return _cachedRouteLabel ?? "Margin";
        }

        bool IWinShunHostActions.AreHooksEnabled()
        {
            return _cachedHooksEnabled;
        }

        IList<string> IWinShunHostActions.GetRegisteredHotkeys()
        {
            return _cachedRegisteredHotkeys ?? new string[0];
        }

        void IWinShunHostActions.OpenQuickTranslate(string prefillText)
        {
            PostUi(delegate
            {
                if (_shuttingDown) return;
                if (!string.IsNullOrWhiteSpace(prefillText))
                {
                    HideToolbarIfVisible();
                    DesktopSettingsData s = _settingsStore.GetSnapshot();
                    QuickTranslateWindow quick = EnsureQuickWindow();
                    quick.ConfigureDefaults(s.TargetLang ?? "zh-CN", ResolveDefaultRouteLabel(s), 14.5);
                    quick.ShowWithSmartClipboard(prefillText.Trim(), null, 0, 0);
                }
                else
                {
                    OpenQuickTranslateWindow();
                }
            });
        }

        void IWinShunHostActions.OpenResultCardWithTranslation(string sourceText, string translatedText, string targetLang, string routeLabel)
        {
            PostUi(delegate
            {
                if (_shuttingDown) return;
                HideToolbarIfVisible();
                DesktopSettingsData s = _settingsStore.GetSnapshot();
                string effLang = !string.IsNullOrWhiteSpace(targetLang) ? targetLang : (s.TargetLang ?? "zh-CN");
                string effRoute = !string.IsNullOrWhiteSpace(routeLabel) ? routeLabel : ResolveDefaultRouteLabel(s);

                UiNative.NativePoint pt;
                if (!UiNative.GetCursorPos(out pt))
                {
                    pt.X = 520;
                    pt.Y = 320;
                }

                string runId = Guid.NewGuid().ToString("N");
                ResultCardWindow card = EnsureResultCard();
                card.ConfigureDefaults(effLang, effRoute, 14.5);
                card.BeginRunForPoint(runId, new PhysicalPoint(pt.X, pt.Y), sourceText ?? "", TranslationActionKind.Translate, effLang, "正在译写…");

                if (!string.IsNullOrWhiteSpace(translatedText))
                {
                    card.CompleteRun(runId, translatedText, effRoute, "已完成");
                }
                else if (!string.IsNullOrWhiteSpace(sourceText))
                {
                    var req = new TranslationRequestDto
                    {
                        RequestId = runId,
                        Scene = TranslationScene.Selection,
                        Action = TranslationActionKind.Translate,
                        SourceText = sourceText,
                        SourceLang = "auto",
                        TargetLang = effLang,
                        PreferStream = true
                    };
                    StartEngineSessionForResultCard(req);
                }
            });
        }

        void IWinShunHostActions.ShowLastResultCard()
        {
            PostUi(delegate
            {
                if (_shuttingDown) return;
                EnsureResultCard().ShowExisting();
            });
        }

        void IWinShunHostActions.BeginRegionCapture()
        {
            PostUi(BeginRegionCapture);
        }

        void IWinShunHostActions.OpenSettingsStudio()
        {
            PostUi(OpenSettingsWindow);
        }

        bool IWinShunHostActions.SetGlobalHooksEnabled(bool enabled)
        {
            _cachedHooksEnabled = enabled;
            PostUi(delegate
            {
                if (_shuttingDown) return;
                OnTrayEnabledToggled(this, enabled);
            });
            return enabled;
        }

        void IWinShunHostActions.ApplyHostAppearance(string theme)
        {
            PostUi(delegate
            {
                if (_shuttingDown || _settingsStore == null) return;
                DesktopSettingsData snap = _settingsStore.GetSnapshot();
                string mode = snap.UiColorMode ?? "system";
                if (string.Equals(mode, "system", StringComparison.OrdinalIgnoreCase))
                {
                    PaperTheme.Apply(string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase));
                }
            });
        }

        void IWinShunHostActions.RequestShutdown()
        {
            PostUi(ShutdownCleanly);
        }

        private void ShutdownCleanly()
        {
            if (_shuttingDown) return;
            _shuttingDown = true;

            StopToolbarAutoHideTimer();
            CancelPreviousSelectionExtract();

            if (_pipeServerCts != null)
            {
                try { _pipeServerCts.Cancel(); } catch { }
            }
            if (_inputQuickCts != null)
            {
                try { _inputQuickCts.Cancel(); } catch { }
            }

            foreach (var kv in new List<KeyValuePair<string, ITranslationSession>>(_activeSessions))
            {
                try { kv.Value.Cancel(); kv.Value.Dispose(); } catch { }
            }
            _activeSessions.Clear();

            if (_winEventHook != IntPtr.Zero)
            {
                try { UnhookWinEvent(_winEventHook); } catch { }
                _winEventHook = IntPtr.Zero;
            }
            GC.KeepAlive(_winEventProc);

            if (_winshunBridge != null)
            {
                try { _winshunBridge.Dispose(); } catch { }
            }
            if (_inputStatusPill != null)
            {
                try { _inputStatusPill.Dispose(); } catch { }
            }
            if (_hookService != null)
            {
                try { _hookService.Dispose(); } catch { }
            }
            if (_hotkeyService != null)
            {
                try { _hotkeyService.Dispose(); } catch { }
            }
            if (_themeWatcher != null)
            {
                try { _themeWatcher.Dispose(); } catch { }
            }
            if (_tray != null)
            {
                try { _tray.Dispose(); } catch { }
            }
            if (_windowPrefs != null)
            {
                try { _windowPrefs.Dispose(); } catch { }
            }
            if (_coordinator != null)
            {
                try { _coordinator.Dispose(); } catch { }
            }
            if (_ocrService != null)
            {
                try { _ocrService.Dispose(); } catch { }
            }

            _app.Shutdown(0);
        }
    }
}
