# Margin Desktop v2.0

**Margin Desktop** is the native Windows 11 desktop translation companion for [**Margin**](https://github.com/bjcdeshu/Margin) (`v2.4.6+`). Built as a **Rust Hybrid single executable** (`MarginDesktop.exe`), it pairs a lightweight Rust resident daemon with **thread-isolated Direct2D1 / Windows.UI.Composition optical-glass micro-surfaces** and **on-demand `wry` WebView2 main surfaces** that share the exact **Quiet Paper × Optical Glass** design language of the browser extension.

---

## Key Capabilities

1. **Dual-Mode Single Binary (`WinShun` Resident Plugin + Standalone App)**
   - **WinShun (`Win顺`) native plugin (`margin.desktop`)**: Runs eagerly under `WinShunPluginHost.exe` with zero extra tray icon, streaming `tr` / `fy` / `mtr` launcher translation (`id: "t"` + `copy` compatible with `winshun.capture`), and `m` control center.
   - **Standalone Windows mode**: Double-click `MarginDesktop.exe` or launch via the Start Menu shortcut for native tray control and single-instance Named Pipe IPC (`--quick`, `--region`, `--settings`, `--status`, `--quit`).

2. **Idle-Zero Dual-Canvas Hybrid Architecture**
   - **Idle resident core**: Runs with **zero WebView2 controllers, zero active OCR sessions, and zero retained full-screen bitmaps**.
   - **3 `<10ms` Native Direct2D1 / Composition Micro-Surfaces (isolated STA thread)**:
     - **Icon-Only `SelectionToolbar`** (`124 × 32 DIP`, `WS_EX_NOACTIVATE`, zero text labels — Translate / Explain / Summarize + Settings).
     - **`26 DIP` Click-Through `InputStatusPill`** (single breathing indicator dot / green check, never blocks mouse or IME).
     - **`Alt+S` `RegionOverlay`** (240Hz physical-pixel screen freeze with zero clipboard pollution and immediate full-screen bitmap release).
   - **3 Rich On-Demand WebView2 Main Surfaces (`ResultCard`, `QuickTranslate`, `Margin Studio`)**:
     - Served strictly from allowlisted embedded assets (`margin://app/`) with zero runtime npm dependencies and strict CSP.
     - Non-activating `ResultCard` anchored beside the selection/snip rectangle; warm keep-alive (`180s` / `60s`) followed by automatic `DisposeIfGeneration` teardown.

3. **Full `Margin v2.4.6` Engine Parity & Privacy Boundaries**
   - **Circuit Breaker & Failover**: Per-key 429 rotation, `Retry-After` parsing (`30–300s`, default `90s`), 403 challenge vs auth-denial distinction, explicit `fallbackProviderId` chains with cycle detection, and absolute request deadlines (`8.8s` launcher budget).
   - **DirectPlain Fast Path & Self-Healing**: Decoupled `TranslationScene` vs `RoutingSlot` guarantees `QuickWindow` and `WinShun` launcher always use `DirectPlain`; 4-layer temperature & `thinkingPolicy` (`low` / `provider-default` / `disabled` / `enabled`) guard with automatic 400/422 step-down.
   - **Local OCR + Explicit Vision Consent**: Discovers WinShun's `PP-OCRv6` (`onnxruntime.dll` ORT API v14) with automatic idle session unloading (`240s` default) + Windows 11 `Windows.Media.Ocr` fallback. Failed local OCR never silently uploads screenshots unless explicitly opted in.
   - **DPAPI Everywhere**: All API keys, sensitive headers, tokenized URLs, and persisted L2 translation cache entries are encrypted at rest via Windows DPAPI (`CurrentUser`), seamlessly migrating legacy `v1.2.0` (`dpapi:v1:`) secrets while leaving `v1` files intact for rollback.
   - **One-Click Browser Sync**: Supports both safe `Preview -> Confirm` Margin v2/v1 JSON import (flagging endpoint changes before reusing local credentials) and optional Chrome Native Messaging (`com.margin.desktop`).

---

## Repository Layout

```text
Margin-Desktop/
├── Cargo.toml                 # 9-crate Rust workspace (4 portable + 5 Windows)
├── product.md                 # Product & Stitch Loop engineering contract
├── ARCHITECTURE.md            # v2.0 Rust Hybrid systems specification
├── RUN.md                     # Build, WinShun deployment, CLI & verification guide
├── contracts/                 # Compatibility manifest & synthetic test fixtures
├── crates/
│   ├── contract/              # [Portable] Frozen DTOs, Config v2 schema & IPC wire types
│   ├── core/                  # [Portable] Importer, glossary, lang detect, codecs, cache keys
│   ├── engine/                # [Portable] Async reqwest+tokio coordinator & v2.4.2 circuit breaker
│   ├── protocols/             # [Portable] WinShun RPC, Chrome framing, Pipe IPC, interaction FSMs
│   ├── storage-win/           # [Windows] DPAPI v1-compat secrets, atomic writes, encrypted L2 cache
│   ├── ocr-win/               # [Windows] WinShun PP-OCRv6 ORT v14 (idle unload) + WinRT fallback
│   ├── win32/                 # [Windows] 240Hz hooks, ForegroundGuard, UIA, safe clipboard, IPC
│   ├── ui-win/                # [Windows] Native D2D1/Composition overlays + on-demand wry WebView2
│   └── app/                   # [Windows] MarginDesktop.exe 4-role composition root
├── web-ui/                    # Zero-runtime-dep TypeScript + CSS embedded UI (Vitest + Vite)
├── plugin/                    # WinShun plugin.json manifest & icons
└── scripts/                   # cargo_env.ps1, build.ps1, package-winshun.ps1, verify.ps1
```

See [RUN.md](./RUN.md) for build & installation commands and [ARCHITECTURE.md](./ARCHITECTURE.md) for runtime internals.
