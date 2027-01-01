# Margin Desktop v2.0 — Build, Deploy & Verification Guide (`RUN.md`)

## 1. Prerequisites

- **Windows 11 x64** (WebView2 Runtime pre-installed; optional WinShun for `PP-OCRv6` & plugin hosting).
- **Rust toolchain** (`stable` x86_64-pc-windows-msvc + `rustfmt` + `clippy`; portable MSVC + Windows SDK auto-activated by `scripts/cargo_env.ps1`).
- **Node.js 22+** (for building the embedded zero-runtime-dep `web-ui/` bundle).

## 2. Build & Verify

```powershell
# Full verification: web-ui (typecheck + Vitest + build) + cargo fmt/clippy/test + Release EXE + live footprint/quit audit
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\verify.ps1

# Build Release dist\MarginDesktop.exe only
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1
```

## 3. Package & Deploy to WinShun (`Win顺`)

```powershell
# Build .wsplugin, deploy to %LOCALAPPDATA%\WinShun\plugins\margin.desktop\, and create Start Menu shortcut
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package-winshun.ps1 -Install -CreateStartMenuShortcut
```

- **WinShun Launcher**: `tr <text>` / `fy <text>` / `mtr <text>` for streaming translation; `m` / `margin` for Margin Control Hub.
- **Start Menu**: Open **Margin Desktop** anytime to jump straight into **Margin Studio** (routes to the running resident instance via Named Pipe IPC).

## 4. Executable Roles & CLI Arguments

```powershell
.\dist\MarginDesktop.exe                      # Standalone tray mode (or wakes running instance)
.\dist\MarginDesktop.exe --winshun            # WinShun JSON-RPC 2.0 resident plugin mode
.\dist\MarginDesktop.exe --quick              # Open Quick Translate split window
.\dist\MarginDesktop.exe --region             # Trigger Alt+S Screen Region OCR
.\dist\MarginDesktop.exe --settings           # Open Margin Studio operational dashboard
.\dist\MarginDesktop.exe --status             # Query live runtime status JSON via Named Pipe
.\dist\MarginDesktop.exe --quit               # Graceful shutdown (flushes cache & releases hooks)
.\dist\MarginDesktop.exe --register-native-host  # Register per-user Chrome Native Messaging manifest
```

## 5. Default Global Hotkeys

| Shortcut | Action | Browser Foreground (`browserAutoYield`) |
|---|---|---|
| **`Alt + S`** | Screen Region Capture (`PP-OCRv6` / WinRT + explicit `视觉精翻`) | Always active |
| **`Ctrl + Alt + T`** | Quick Translate Split Window (smart clipboard text & image) | Always active |
| **`Alt + D`** | Direct Selection Translate -> `ResultCard` | Auto-yields to browser Margin |
| **`Alt + I`** | Explicit Input Quick-Translate (undoable `Ctrl+Z`) | Auto-yields to browser Margin |
| **`Space × 3`** | Triple-Space Input Quick-Translate (Typing/IME Witness guarded) | Auto-yields to browser Margin |
| **Mouse Drag** | Icon-Only Optical-Glass `SelectionToolbar` (`124 × 32 DIP`) | Auto-yields to browser Margin |

## 6. Compatibility Matrix

| Desktop Release | Pinned Web Release | Config Schema | Status |
|---|---|---|---|
| `v2.0.0` (Rust Hybrid) | `Margin v2.4.6` (`f2f6ade`) | `schemaVersion: 2` (+ v1 migration) | Active |
| `v1.2.0` (C# WPF) | `Margin v2.3.7` (`9276727`) | `schemaVersion: 2` | Archived (`v1-csharp` / tag `v1.2.0`) |
