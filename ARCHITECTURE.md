# Margin Desktop v2.0 — Rust Hybrid Systems Architecture

## 1. Design Philosophy

> **The resident translation daemon must stay 100% functional without constructing any WebView2 controller, ONNX Runtime session, or full-screen graphics buffer at idle.**

Margin Desktop v2.0 cleanly splits responsibilities across **4 portable crates** (tested natively on both Linux CI and Windows) and **5 Windows adapter crates** compiled into a single `MarginDesktop.exe` binary with embedded `web-ui/dist/` assets.

## 2. Workspace & Crate Boundaries

| Crate | Platform | Unsafe Policy | Responsibility |
|---|---|---|---|
| `margin-contract` | Portable | `#![forbid(unsafe_code)]` | Frozen DTOs, Margin v2 schema, IPC `WebToHostMessage` / `HostToWebMessage`, errors |
| `margin-core` | Portable | `#![forbid(unsafe_code)]` | v2/v1 importer & `Preview -> Confirm` diff, glossary (`v: ""` keep-original + MT `<m-g>`), 15% CJK/Kana/Hangul detector, DirectPlain/YAML/Delimiter codecs, 4-layer temperature/thinking guard, opaque SHA-256 cache keys |
| `margin-engine` | Portable | `#![forbid(unsafe_code)]` | Async `reqwest`+`tokio` coordinator, `ProviderPool` circuit breaker (`Closed -> Cooling -> HalfOpen`), `Retry-After` (`30–300s`), 403 challenge vs auth distinction, `fallbackProviderId` cycle-safe chains, deadlines |
| `margin-protocols` | Portable | `#![forbid(unsafe_code)]` | WinShun JSON-RPC 2.0, Chrome Native Messaging 32-bit LE framing, Named Pipe IPC, deterministic `TripleSpaceFsm`, `SelectionDragFsm`, `AnchorGeometry`, `SurfaceLifecycleFsm` |
| `margin-storage-win` | Windows | Isolated Win32 DPAPI | v1-compatible `dpapi:v1:` (`CryptProtectData`/`CryptUnprotectData`), atomic `ReplaceFileW` persistence + stale `.tmp.*` recovery, non-destructive `v1 -> v2/` migration, DPAPI-encrypted L2 cache |
| `margin-ocr-win` | Windows | Isolated ORT v14 ABI | WinShun `onnxruntime.dll` + `PP-OCRv6_{det,rec}_tiny.onnx` (6,906-entry vocab, disabled arena/spinning, configurable idle session unload), `Windows.Media.Ocr` WinRT fallback, single-owner worker |
| `margin-win32` | Windows | Audited Win32/COM | Dedicated 240Hz `GetMessageW` hook thread (`WH_MOUSE_LL`, `WH_KEYBOARD_LL`, `RegisterHotKey`), StartAllBack-safe `ForegroundGuard`, MTA UIA worker, STA clipboard snapshot + undo-preserving `Ctrl+A -> Ctrl+V` (280ms WeChat/Qt settle), fail-closed Mutex + Named Pipe |
| `margin-ui-win` | Windows | Audited D2D1/DComp/wry | Isolated Native Overlay STA (Direct2D1/Composition optical glass icon-only `124×32 DIP` `SelectionToolbar`, `26 DIP` click-through `InputStatusPill`, zero-retention `RegionOverlay`) + Main STA (`tao` + on-demand `wry` WebView2 with `DisposeIfGeneration` idle teardown + embedded `margin://app/` assets + tray) |
| `margin-app` | Windows | Composition root | 4 executable roles (`chrome-extension://` Native Host / `--winshun` / CLI pipe client / standalone), bounded 2-worker Tokio runtime, bounded opaque image store, graceful shutdown |

## 3. Isolated Execution Domains

```text
MarginDesktop.exe
├── Main STA (tao + wry WebView2 + Tray)     # ResultCard (non-activating), QuickTranslate, Studio; idle teardown 180s / 60s
├── Native Overlay STA (Win32 + D2D1/DComp)  # Icon-only SelectionToolbar, 26 DIP InputStatusPill, Alt+S RegionOverlay
├── Dedicated Hook Thread (GetMessageW)      # <0.05ms WM_MOUSEMOVE fast path, LLKHF_INJECTED & panic guards
├── MTA UIA Worker                           # Bounded 250ms TextPattern/ValuePattern/IsPassword/caret queries
├── STA Clipboard Worker                     # Serialized snapshot/copy/replace transactions with privacy markers
├── Single-Owner OCR Worker                  # PP-OCRv6 ORT v14 with idle session drop + WinRT fallback
└── Bounded Tokio Runtime (2 workers)        # Async translation, circuit breaker, Named Pipe & WinShun/Native I/O
```

## 4. Storage Layout & Rollback Safety

- **Legacy v1 (untouched for rollback)**: `%APPDATA%\MarginDesktop\settings.json`
- **v2 Active Settings**: `%APPDATA%\MarginDesktop\v2\{settings.json, capabilities.json, migration-state.json}`
- **v2 Local Runtime & Cache**: `%LOCALAPPDATA%\MarginDesktop\{cache\l2.dpapi.json, WebView2\, runtime-status.json}`
- **Test Isolation**: Set `MARGIN_DESKTOP_DATA_DIR=<temp_dir>` to isolate all files, Mutex, Named Pipe, and WebView2 profile completely.
