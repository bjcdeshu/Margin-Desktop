# Margin Desktop — Systems Architecture & Native Engineering Specification

**Margin Desktop** (`C:/workspace/Antigravity/Margin-Desktop`) is a standalone, single-process, ultra-lightweight native Windows 11 C# WPF tray utility that 100% decouples desktop translation from `dsh-selection-assistant` while sharing configuration schemas, provider protocols, prompt codecs, temperature self-healing, and domain glossaries with the browser extension **Margin** (`v2.3.7`).

---

## 1. Hard Runtime Targets & Non-Goals

| Dimension | Budget / Rule |
|---|---|
| **Process Topology** | Strictly **1 process** (`MarginDesktop.exe`, `0` child processes — zero Electron, WebView2, Node.js, or Python helpers) |
| **Memory & Idle Budget** | Single x64 `.NET 4.8` WPF process (~70–76 MB working set cold tray with lazy window creation vs ~200+ MB multi-process Electron/Node); `0.0%` (`0.00 ms`) idle CPU & GPU |
| **Display & Shell Safety** | Windows 11 Pro x64, `2560x1440 @ 240Hz` WOLED (`PerMonitorV2` DPI), `StartAllBack` top auto-hide taskbar safe |
| **Compiler Toolchain** | Stock Windows `.NET Framework 4.8` `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` (`4.8.9221.0`, **C# 5 syntax**), zero NuGet / `dotnet` SDK / external binary downloads |
| **Secret Security** | Windows DPAPI (`ProtectedData.Protect`, `DataProtectionScope.CurrentUser`) for all API keys, auth headers, and secret DeepLX URLs — zero plaintext secrets on disk |

---

## 2. Module Ownership & Namespace Architecture

> **CRITICAL NAMESPACE RULE**: Never declare `namespace MarginDesktop.System`! Inside any `MarginDesktop.*` file, a sibling `MarginDesktop.System` namespace shadows `global::System` (`System.IO`, `System.Text`, `System.Windows`). Files under `src/System/` MUST use `namespace MarginDesktop.WinSystem` (or `MarginDesktop.Platform`).

```text
Margin-Desktop/
├── ARCHITECTURE.md                  # Systems architecture & verified build/WinRT spec (@fable-arch)
├── README.md / RUN.md               # Quickstart, hotkeys & verification guide (@core-sys)
├── scripts/
│   ├── build.ps1                    # Zero-dependency stock csc.exe + WinRT .winmd build (@core-sys)
│   └── verify.ps1                   # Deterministic unit, OCR, DPAPI, DPI & footprint suite (@core-sys)
├── src/
│   ├── Contracts/
│   │   └── Contracts.cs             # Pure BCL C# 5 interfaces, DTOs & events (MarginDesktop.Contracts) (@fable-arch)
│   ├── Core/                        # 100% Margin-compatible brain (MarginDesktop.Core) (@core-sys)
│   │   ├── CoreModels.cs            # DPAPI protector, config models & cloning
│   │   ├── BuiltinCatalog.cs        # Presets, languages, builtin YAML/single prompts
│   │   ├── JsonHelper.cs            # Dependency-free JSON parser/serializer (no 2MB cap)
│   │   ├── MarginConfigImporter.cs  # Margin v2 (schemaVersion:2) + Legacy v1 JSON importer
│   │   ├── SettingsStore.cs         # Atomic DPAPI persistence (%APPDATA%\MarginDesktop / MARGIN_DESKTOP_DATA_DIR)
│   │   ├── TemperatureGuard.cs      # 4-layer temperature & reasoning_effort guard + capability cache
│   │   ├── GlossaryEngine.cs        # Domain matching, v:"" keep-original & <m-g id="N"/> MT placeholders
│   │   ├── TranslationCache.cs      # L1 LRU (2,000) + L2 disk (10,000, 30d TTL, matched-glossary signature)
│   │   └── Providers/               # openai-chat (SSE+Vision), anthropic-messages (SSE+Vision), deeplx, google-web
│   ├── System/                      # 240Hz-safe Win32 hooks, OCR & clipboard (MarginDesktop.WinSystem) (@core-sys)
│   │   ├── HookService.cs           # Dedicated Win32 pump thread (<0.05ms callback, zero sync/UIA/alloc)
│   │   ├── HotkeyService.cs         # RegisterHotKey (Alt+S, Alt+D, Ctrl+Alt+T, Alt+I) + dynamic browser yield
│   │   ├── ForegroundGuard.cs       # Browser auto-yield + Triple-Space terminal/IDE/password/fullscreen guard
│   │   ├── ScreenCaptureOcrService.cs # In-memory Per-Monitor DPI v2 capture + Win11 Windows.Media.Ocr
│   │   ├── SelectionExtractor.cs    # UIA TextPattern/ValuePattern + sequence-guarded clipboard fallback
│   │   └── InputQuickTranslator.cs  # Triple-Space / Alt+I clipboard-guarded Ctrl+A -> Ctrl+V undoable replace
│   ├── UI/                          # Pure WPF Quiet Paper surfaces (MarginDesktop.UI) (@opus-ui)
│   │   ├── DesignTokens.cs, Theme.cs, ThemeWatcher.cs, PaperStyles.cs, ControlStyles.cs
│   │   ├── Glyphs.cs, BrandIcon.cs, MarkdownView.cs, LanguagePicker.cs, OpacityControl.cs
│   │   ├── UiNative.cs, WindowPreferences.cs, TrayController.cs
│   │   ├── RegionOverlayWindow.cs   # Alt+S physical-pixel freeze veil -> Mouse-Up zero-click direct translate
│   │   ├── ResultCardWindow.cs      # Right/Bottom non-overlapping card + "+ 存术语" + "视觉精翻"
│   │   ├── SelectionToolbarWindow.cs # WS_EX_NOACTIVATE floating pill (翻译 / 解释 / 总结)
│   │   ├── QuickTranslateWindow.cs  # Ctrl+Alt+T split view + smart clipboard text/image auto-translate
│   │   ├── SettingsWindow.cs        # Margin Desktop Studio (1-click Margin JSON import, channels, boundaries)
│   │   └── UiPreviewRunner.cs       # Deterministic Light/Dark synthetic PNG renderer
│   └── App/                         # Entry point, single-instance IPC & wiring (MarginDesktop.App) (@core-sys)
│       ├── Program.cs               # Mutex + NamedPipe CLI, TargetFrameworkAttribute, TLS1.2 & service wiring
│       ├── app.manifest             # PerMonitorV2,PerMonitor DPI awareness + Win10/11 compatibility GUID
│       └── app.config               # supportedRuntime v4.8 + WPF Per-Monitor DPI switch
└── tests/                           # Standalone test runner compiled to dist/MarginDesktopTests.exe (@core-sys)
```

---

## 3. Verified Stock Windows 11 `csc.exe` + WinRT `OcrEngine` Recipe

### 3.1 Exact Compiler Flags (Empirically Verified on Host)
Stock Windows 11 ships `.NET Framework 4.8` `csc.exe` (`4.8.9221.0`) WITHOUT `dotnet` SDK and WITHOUT a unified `Windows.winmd` SDK file. Instead, Windows 11 provides split WinRT metadata under `C:\Windows\System32\WinMetadata\*.winmd`.

```powershell
$fw    = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$winmd = "C:\Windows\System32\WinMetadata"

& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /utf8output `
  "/win32manifest:src\App\app.manifest" `
  "/out:dist\MarginDesktop.exe" `
  "/r:$fw\System.dll" `
  "/r:$fw\System.Core.dll" `
  "/r:$fw\System.Drawing.dll" `
  "/r:$fw\System.Security.dll" `
  "/r:$fw\System.Net.Http.dll" `
  "/r:$fw\System.Web.Extensions.dll" `
  "/r:$fw\System.Runtime.Serialization.dll" `
  "/r:$fw\System.Windows.Forms.dll" `
  "/r:$fw\System.Xml.dll" `
  "/r:$fw\System.Xaml.dll" `
  "/r:$fw\WPF\WindowsBase.dll" `
  "/r:$fw\WPF\PresentationCore.dll" `
  "/r:$fw\WPF\PresentationFramework.dll" `
  "/r:$fw\WPF\UIAutomationClient.dll" `
  "/r:$fw\WPF\UIAutomationTypes.dll" `
  "/r:$fw\System.Runtime.dll" `
  "/r:$fw\System.Runtime.InteropServices.WindowsRuntime.dll" `
  "/r:$fw\System.Runtime.WindowsRuntime.dll" `
  "/r:$winmd\Windows.Foundation.winmd" `
  "/r:$winmd\Windows.Globalization.winmd" `
  "/r:$winmd\Windows.Graphics.winmd" `
  "/r:$winmd\Windows.Media.winmd" `
  "/r:$winmd\Windows.Storage.winmd" `
  $sourceFiles
```

### 3.2 Mandatory WinRT Async Bridge (`WinRtAsync.AsTask<T>`)
Because `System.Runtime.WindowsRuntime.dll` binds `AsTask()` / `GetAwaiter()` / `AsStreamForWrite()` against the SDK's unified `Windows, Version=255.255.255.255` assembly rather than split `Windows.Foundation.winmd`, calling `await engine.RecognizeAsync(...)` or `.AsStreamForWrite()` directly fails with `CS0012` / `CS4028` on stock Windows.

Bridge `IAsyncOperation<T>` directly via `.Completed` + `DataWriter` (verified compiling cleanly and executing OCR in **29ms**):

```csharp
internal static class WinRtAsync
{
    public static Task<T> AsTask<T>(Windows.Foundation.IAsyncOperation<T> op)
    {
        TaskCompletionSource<T> tcs = new TaskCompletionSource<T>();
        op.Completed = delegate(Windows.Foundation.IAsyncOperation<T> info, Windows.Foundation.AsyncStatus status)
        {
            try
            {
                if (status == Windows.Foundation.AsyncStatus.Completed) tcs.TrySetResult(info.GetResults());
                else if (status == Windows.Foundation.AsyncStatus.Error) tcs.TrySetException(info.ErrorCode ?? new Exception("WinRT async error"));
                else tcs.TrySetCanceled();
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        };
        return tcs.Task;
    }
}
```
- **In-memory Bitmap -> `SoftwareBitmap`**: Write `pngBytes` to `InMemoryRandomAccessStream` using `Windows.Storage.Streams.DataWriter` (`WriteBytes`, `StoreAsync`, `FlushAsync`, `DetachStream`), seek to `0`, decode via `BitmapDecoder.CreateAsync(ras)` -> `GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)`, and dispose `SoftwareBitmap` after `engine.RecognizeAsync(softBmp)`.
- **Installed OCR Language Selection**: Host languages are `en-GB`, `ja`, `zh-Hans-CN` (`en-US` is NOT installed!). Prefix-match `OcrEngine.AvailableRecognizerLanguages` (`zh*`, `en*`, `ja*`) and fall back to `OcrEngine.TryCreateFromUserProfileLanguages()`.
- **CJK Spacing Normalization**: `Windows.Media.Ocr` separates individual CJK characters as distinct `OcrWord` tokens and joins `OcrLine.Text` with spaces (`"今 天 天 气"`). Reconstruct lines from `line.Words`, omitting artificial spaces between adjacent CJK characters while keeping single spaces around Latin/numeric words.

### 3.3 `.NET Framework 4.8` Quirks & C# 5 Rules
1. **TargetFrameworkAttribute & `.exe.config`**: Raw `csc.exe` omits `TargetFrameworkAttribute` unless explicitly declared once in `Program.cs`:
   ```csharp
   [assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
   ```
   Also copy `src/App/app.config` to `dist/MarginDesktop.exe.config` (`<supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8"/>`). Without this, WPF falls back to `.NET 4.0` system-DPI quirks and `HttpClient` defaults to legacy TLS!
2. **Networking Initialization**: At startup in `Program.cs`, set:
   - `ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;` (TLS 1.2 + TLS 1.3 when available)
   - `ServicePointManager.DefaultConnectionLimit = 32;` (prevents `.NET` 2-connection-per-host stall during concurrent SSE streams)
   - `ServicePointManager.Expect100Continue = false;`
3. **Strict C# 5 Syntax**: No `$""` string interpolation, no `?.` null-conditional, no `out var`, no `nameof(...)`, no expression-bodied properties/methods (`=>`), no auto-property initializers (`{ get; set; } = ...`), and **no `await` inside `catch` or `finally` blocks** (capture state in `catch`, then `await` after the `catch` block).

---

## 4. 240Hz-Safe Input Hooks, Hotkeys & Smart Boundaries

### 4.1 `<0.05ms` Dedicated Win32 Hook Thread (`HookService`)
- Spawns a dedicated background thread (`IsBackground = true`, `ThreadPriority.AboveNormal`) running its own native Win32 `GetMessage` / `DispatchMessage` loop installing `WH_MOUSE_LL` and `WH_KEYBOARD_LL`.
- **GC Pinning**: Store `LowLevelMouseProc` and `LowLevelKeyboardProc` delegates in `private readonly` instance fields rooted by the singleton `HookService` (never pass inline lambdas to `SetWindowsHookEx` or GC will collect the callback and crash the process).
- **Zero-Allocation Fast Path (`<0.05ms`)**:
  - `WH_MOUSE_LL`: Immediately call `CallNextHookEx` on `WM_MOUSEMOVE` (`0x0200`) with zero managed work! Only inspect `WM_LBUTTONDOWN`, `WM_LBUTTONUP`, `WM_RBUTTONDOWN`, `WM_MBUTTONDOWN`, reading `POINT` via `Marshal.ReadInt32(lParam, 0)` / `Marshal.ReadInt32(lParam, 4)` (avoid boxing `Marshal.PtrToStructure`) and posting lightweight structs to `ThreadPool.UnsafeQueueUserWorkItem` / lock-free queue before calling `CallNextHookEx`.
  - `WH_KEYBOARD_LL`: Ignore `LLKHF_INJECTED` (`(flags & 0x10) != 0`) and synthetic input scopes (`BeginSyntheticInputScope`) so our own `SendInput` (`Ctrl+C`, `Ctrl+A`, `Ctrl+V`) never self-triggers! Track `VK_SPACE` (`0x20`) key-up timestamps (`tripleSpaceWindowMs`, default `600ms`); reset counter on any non-space key or mouse click. Never swallow `VK_SPACE` inside the hook.

### 4.2 Foreground App & Fullscreen Guard (`ForegroundGuard`)
| Trigger | Browser Foreground (`chrome`, `msedge`, `brave`, `vivaldi`, `arc`, `firefox`) | Terminals / IDEs / Password Managers / Password Fields / Fullscreen Games | Normal Desktop Apps (PDF, WeChat, Feishu, TG, Discord, Notion, Notepad, Word) |
|---|---|---|---|
| **Passive Selection Toolbar** | **Auto-Yield (Suppressed)** — Browser Margin handles web DOM natively | Allowed (except Fullscreen Games & Password Managers) | **Active** |
| **`Triple-Space` Input** | **Auto-Yield (Suppressed)** — Browser Margin handles web inputs natively | **Suppressed** (Safety Blacklist + UIA `IsPassword` + Fullscreen) | **Active** |
| **`Alt+I` Input Hotkey** | **Auto-Yield (Unregistered / Suppressed)** | Suppressed on Password Fields & Fullscreen Games | **Active** |
| **`Alt+D` Direct Selection** | **Auto-Yield** when Browser Auto-Yield is ON (preserves browser `Alt+D` address bar!) | Allowed (except Fullscreen Games) | **Active** |
| **`Alt+S` Screen Region OCR** | **ALWAYS ACTIVE** (essential for canvas, video frames, unselectable web images) | **ALWAYS ACTIVE** | **ALWAYS ACTIVE** |
| **`Ctrl+Alt+T` Quick Window** | **ALWAYS ACTIVE** | **ALWAYS ACTIVE** | **ALWAYS ACTIVE** |

- **True Fullscreen Classifier (StartAllBack Safe)**: On a top auto-hide taskbar display, `rcWork == rcMonitor`, and normal maximized windows overhang `rcMonitor` by ~8px resize borders. Classify a window as fullscreen ONLY when:
  1. Not desktop shell (`Progman`, `WorkerW`, `Shell_TrayWnd`, `Shell_SecondaryTrayWnd`), AND
  2. Window covers `rcMonitor` (`Left <= mon.Left && Top <= mon.Top && Right >= mon.Right && Bottom >= mon.Bottom`) **AND** lacks `WS_CAPTION` (`(style & 0x00C00000) == 0`), OR `SHQueryUserNotificationState` reports `QUNS_RUNNING_D3D_FULL_SCREEN` (`3`).

### 4.3 `StartAllBack` Top Auto-Hide Taskbar & Per-Monitor DPI v2 Rules
1. **Never Block Top Auto-Hide Reveal Strip**: Never leave a persistent `Topmost` window touching `y <= mon.Top + 2` when hidden. Clamp `SelectionToolbarWindow` and `ResultCardWindow` inside `WorkingArea` with at least `8px * scale` margin from monitor edges.
2. **Non-Activating Toolbar & Non-Rude Card Presentation**:
   - `SelectionToolbarWindow`: `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` (`ShowActivated = false`) so selecting text never steals focus or closes IME/menus.
   - `ResultCardWindow`: Anchors to the **Right edge** (`rect.Right + gap, rect.Top`) of the selected screen `PhysicalRect` if room permits on that monitor, otherwise **Bottom edge** (`rect.Left, rect.Bottom + gap`), falling back to Left/Top so the card **NEVER overlaps** the user's selected region! Uses one-shot `SetWindowPos(HWND_TOPMOST) -> SetWindowPos(HWND_NOTOPMOST)` (unless Pinned) so it rises cleanly without permanently fighting `StartAllBack` z-order.
   - `RegionOverlayWindow`: Freezes the virtual screen into memory *before* showing the overlay, uses `AllowsTransparency = false` for instant 240Hz GPU blit, and **closes/destroys the HWND immediately** on Mouse-Up, `Esc`, or Right-Click (zero extra toolbar click!).

---

## 5. End-to-End Pipelines

### 5.1 `Alt+S` Screen-Region Direct Translate + `视觉精翻`
1. User presses `Alt+S` -> `RegionOverlayWindow.BeginCapture()` snapshots physical virtual screen via `CopyFromScreen` purely in memory (** clipboard sequence number unchanged!**).
2. On Mouse-Up (`>= 6x6 px`), `RegionOverlayWindow` closes immediately and emits `RegionCaptureEventArgs(PhysicalRect, PngBytes, PixelWidth, PixelHeight)`.
3. `ResultCardWindow` opens immediately beside `PhysicalRect` showing loading state + retained `PngBytes` (enabling the **`视觉精翻`** button).
4. `ScreenCaptureOcrService.RecognizePngAsync(PngBytes)` runs Win11 `OcrEngine` (`~25–60ms`):
   - **Non-empty OCR text**: Updates card source preview + streams text translation through active `selection`/`image` channel into `ResultCardWindow`.
   - **Empty OCR text**: If a Multimodal Vision channel (`openai-chat` or `anthropic-messages` with API key) is configured, automatically escalates to Vision LLM on `PngBytes`; otherwise displays a friendly hint (`未识别到清晰文字；配置多模态渠道后可点「视觉精翻」识别复杂排版`).
5. Clicking **`视觉精翻`** at any time re-runs Multimodal Vision LLM (`TranslateImage` prompt with glossary injection) on the exact in-memory `PngBytes` without touching the screen or clipboard!

### 5.2 `Triple-Space` & `Alt+I` Undo-Preserving Input Quick-Translate
1. Triggered by 3 consecutive `Space` presses within `600ms` or `Alt+I` in a permitted app.
2. **Modifier Hygiene**: Wait up to `250ms` for physical `Alt`/`Ctrl`/`Shift` release (injecting harmless `0xE8` mask tap if `Alt` was held so menu bars/KeyTips do not activate).
3. **Snapshot User Clipboard**: Capture current clipboard formats (`Text`/`UnicodeText`/`Bitmap`/`Png`/`FileDrop`) + sequence number.
4. **Extract & Strip**: Read input text (preferring UIA `ValuePattern`/`TextPattern` when unambiguous, else guarded `Ctrl+A` -> `Ctrl+C` inside `BeginSyntheticInputScope()`); strip trailing spaces; if triggered by `Triple-Space`, verify draft is non-empty.
5. **Bidirectional Language Detection**: If draft is predominantly CJK (`>= 20%` Han/Kana/Hangul), translate into `input.targetLang` (default `en`); otherwise translate into `input.fallbackTargetLang` / global `targetLang` (default `zh-CN`).
6. **Single-Step Undoable Replacement**: Verify foreground `HWND` has not changed -> write translated text to clipboard stamped with `ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory = 0`, `CanUploadToCloudClipboard = 0` -> send `Ctrl+A` then `Ctrl+V` -> after `120ms` settle delay, restore user's original clipboard snapshot (also stamped with history-exclusion markers). Pressing **`Ctrl+Z`** in the target app cleanly reverts the `Ctrl+V` paste back to the original draft!

### 5.3 Margin Brain, DPAPI Encryption & Self-Healing
- **Margin v2 & Legacy v1 Importer**: Parses Margin v2 (`schemaVersion: 2`: `providers`, `providerOrder`, `routing`, `assistants`, `glossary`, `input`, `selection`) and Legacy v1 (`userTranslationServices`, `translationServices`, `customAiAssistants`, `terms`, `generalRule`), unwrapping `userCustomConfig`/`localConfig`/`config` envelopes.
- **Redacted Export Merge**: If an imported provider contains `<REDACTED>` or empty `apiKeys` while `SettingsStore` already holds encrypted keys for that `provider.Id`, preserve the existing encrypted secrets instead of overwriting them.
- **DPAPI At-Rest Encryption**: `SettingsStore` encrypts every `apiKeys[i]`, sensitive `extraHeaders`, and token-bearing `baseUrl`/`endpoints` with `ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser)` prefixed with `dpapi:v1:`. Zero plaintext API keys ever touch `%APPDATA%\MarginDesktop\settings.json`.
- **4-Layer Temperature Guard**:
  1. Default `omit` (`null`/empty never serializes `temperature: 0`).
  2. Strict reasoning guard (`o1..o9`, `gpt-5*`, `gpt-6*`, `*codex*`, `*reasoner*`, `*thinking*`, `r1`, `qwq`, plus Anthropic extended thinking) omits `temperature` automatically.
  3. `(origin, model)` capability cache (`model-capabilities.json`) omits `temperature` / `reasoning_effort` once learned unsupported.
  4. HTTP `400`/`422` transparent self-healing retry: strips `reasoning_effort` first, then `temperature`, records capability, and retries immediately.
- **Multi-Key Pool & Zero-Config Fallback**: Comma/newline keys rotate round-robin with `30s` per-key cooldown on HTTP `429`. Built-in `google-free` (`translate.googleapis.com/translate_a/single?client=gtx`) guarantees out-of-the-box translation on Minute 0.
- **Glossary (`v: ""`) & L1/L2 Cache**: AI channels inject `Keep-Original Terms` (`v: ""`) and `Required Term Mappings` (`v != ""`) into prompt variables; MT channels (`google-free`, `deeplx`) wrap matched terms in `<m-g id="N"/>` XML placeholders and restore post-translation. Cache keys hash only matched glossary entries (`computeMatchedGlossarySignature`), backed by 2,000-entry L1 LRU + 10,000-entry / 30-day L2 disk cache.
