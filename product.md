# Margin Desktop v2.0 — Product & Engineering Contract

## Product Identity

**Margin Desktop** is the native Windows 11 desktop translation companion for **Margin** (`bjcdeshu/Margin`). It runs as a single dual-mode Rust executable (`MarginDesktop.exe`):
- **WinShun (`Win顺`) resident plugin (`margin.desktop`)** — primary mode with `tr`/`fy`/`mtr` streaming launcher translation, `m` control hub, `winshun.capture` integration, shared `PP-OCRv6` runtime discovery, and unified tray.
- **Standalone Windows utility** — direct launch with native system tray, Start Menu shortcut, and single-instance Named Pipe IPC.

## Architecture Invariants (Route ④ — Rust Hybrid)

1. **Zero Idle Bloat**: Resident daemon operates with **zero WebView2 controllers, zero OCR sessions, and zero full-screen bitmaps** at idle (target cold resident working set `10–18 MiB`).
2. **Thread-Isolated Dual Rendering**:
   - **Native Overlay STA (Direct2D1 + Windows.UI.Composition)**: Icon-only optical-glass `SelectionToolbar` (`WS_EX_NOACTIVATE`, zero text labels), `26 DIP` click-through `InputStatusPill`, and `Alt+S` physical-pixel frozen `RegionOverlay`.
   - **Main STA (`tao` + on-demand `wry` WebView2)**: `ResultCard` (non-activating), `QuickTranslate`, and `Margin Studio` sharing embedded static assets from `web-ui/dist/`, with warm keep-alive (`180s` / `60s`) and automatic `DisposeIfGeneration` teardown.
3. **Visual Grammar (A-Track Optical Glass × B-Track Quiet Paper)**:
   - A-track shells use porcelain `#F4F5F9`/`#FFFFFF` (light) and WOLED obsidian `#0A0C10`/`#151821` (dark) with subtle frost specular edges and zero stacked 1px boxes.
   - B-track reading bodies use Quiet Paper `#FFFEFA` (light) / `#1D1B17` (dark) with burnished amber `#9A6324` / `#DDB16F` accents.
   - `SimSun` / `宋体` and brick terracotta `#C85A32` / `#DC8460` are strictly prohibited everywhere.
4. **Margin Web v2.4.6 Engine Parity**:
   - Explicit separation between `TranslationScene` and `RoutingSlot` so `QuickWindow` and `Launcher` always use `DirectPlain`.
   - Provider cooldown circuit breaker (`Closed -> Cooling -> HalfOpen`), `Retry-After` parsing (`30–300s`, `90s` default), challenge-403 vs auth-403 distinction, explicit `fallbackProviderId` chain, and absolute deadlines.
   - 4-layer temperature guard, `thinkingPolicy` (`low`/`provider-default`/`disabled`/`enabled`), hardened YAML/JSON/delimiter codecs, and matched-glossary cache signatures.
5. **Cross-Platform Testability & Stitch Loop Gates**:
   - Portable crates (`margin-contract`, `margin-core`, `margin-engine`, `margin-protocols`) and `web-ui/` MUST build and pass 100% natively on Linux CI (`cargo fmt --check`, `cargo clippy -- -D warnings`, `cargo test --workspace`, `npm run typecheck`, `npm test`, `npm run build`).
   - Windows CI validates full MSVC compilation, Windows adapter tests, embedded asset completeness, and `.wsplugin` packaging.
   - Never weaken input safety (Typing/IME witness, WeChat 4.2 safe paste, terminal/password guards) or replace Windows verification with stubs.
