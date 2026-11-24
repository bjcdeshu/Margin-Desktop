# Margin Desktop — 编译、运行与验证指南 (RUN.md)

## 1. 环境要求

- **操作系统**：Windows 10 / Windows 11 64-bit（推荐 Windows 11，已内置 `Windows.Media.Ocr` 离线识别引擎与 `.NET Framework 4.8`）。
- **外部依赖**：**零外部依赖**（无需安装 `.NET SDK`、Visual Studio、Node.js、npm 或 NuGet 包；直接使用系统自带 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` 编译）。

---

## 2. 一键编译

在 PowerShell 中执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File C:\workspace\Antigravity\Margin-Desktop\scripts\build.ps1
```

编译产物位于 `dist/` 目录：
- `dist\MarginDesktop.exe` + `dist\MarginDesktop.exe.config`：主程序（单进程托盘常驻应用）。
- `dist\MarginDesktopTests.exe` + `dist\MarginDesktopTests.exe.config`：自动化单元与集成测试套件。

---

## 3. 作为 Win顺 (`WinShun`) 原生常驻插件打包与安装（推荐）

执行打包与安装脚本即可生成 `dist\margin.desktop-1.2.0.wsplugin` 并一键安装到 `%LOCALAPPDATA%\WinShun\plugins\margin.desktop\`（同时自动关闭旧独立托盘进程，确保零重复托盘与零快捷键冲突）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File C:\workspace\Antigravity\Margin-Desktop\scripts\package-winshun.ps1 -Install
```

- **首次启用确认**：若首次在 `Win顺` 中安装本地插件，打开 **Win顺 设置 → 插件 → Margin 翻译与划词 (`margin.desktop`)** 点击开启并确认权限，即可由 `WinShunPluginHost.exe` 自动常驻拉起（`start: "eager"`）。
- **Win顺 搜索框指令**：
  - `tr <文本>` / `fy <文本>` / `mtr <文本>`：实时流式翻译（`Enter` 复制译文、`Ctrl+Enter` 展开译文卡片、`Shift+Enter` 打开快捷翻译窗）。
  - `m` / `margin`：Margin 控制中心（一键呼出快捷窗、屏幕框选 OCR/视觉精翻、Margin Studio 设置、暂停/恢复桌面划词与三击空格）。
- **托盘与设置联动**：右键 `Win顺` 托盘图标 → **Margin 翻译** 子菜单即可执行全部桌面操作。

---

## 4. 独立运行模式与命令行参数

若未安装 `Win顺`，直接双击 `dist\MarginDesktop.exe` 或在终端运行即可作为独立系统托盘应用常驻：

```powershell
# 独立托盘常驻模式（若已有实例运行则自动唤醒快捷翻译窗）
.\dist\MarginDesktop.exe

# Win顺 (WinShun) JSON-RPC 2.0 常驻插件模式（或同目录存在 plugin.json 且重定向 stdin 时自动识别）
.\dist\MarginDesktop.exe --winshun

# 通过单实例 NamedPipe IPC 向运行中的实例发送指令：
.\dist\MarginDesktop.exe --region             # 立即进入 Alt+S 屏幕框选直译
.\dist\MarginDesktop.exe --quick              # 打开 Ctrl+Alt+T 快捷翻译窗
.\dist\MarginDesktop.exe --settings           # 打开 Margin Desktop Studio 设置与配置导入面板
.\dist\MarginDesktop.exe --quit               # 优雅退出运行中的实例并清理图标与钩子

# 诊断、图标导出与预览渲染工具：
.\dist\MarginDesktop.exe --self-test                  # 运行内建 DPAPI 零明文与 Win11 离线 OCR 自检
.\dist\MarginDesktop.exe --export-plugin-icons <目录> # 导出高清浅色/深色插件 PNG 图标
.\dist\MarginDesktop.exe --demo-screenshots <输出目录>  # 离线生成全套浅色/深色 Quiet Paper UI 预览图
```

---

## 5. 默认全局快捷键

| 快捷键 | 功能 | 浏览器（Chrome/Edge）前台行为 |
|---|---|---|
| **`Alt + S`** | **屏幕框选直译**（优先启用 `PP-OCRv6` 离线高精度识别，回退 Win11 OCR，支持「视觉精翻」） | **始终可用**（用于翻译网页 Canvas、视频帧、不可选图片） |
| **`Ctrl + Alt + T`** | **快捷翻译窗口**（自动识别新复制的剪贴板文字或图片） | **始终可用** |
| **`Alt + D`** | **划词直译**（跳过浮条，直接弹出译文卡片） | 自动礼让浏览器原生地址栏快捷键 |
| **`Alt + I`** | **输入框显式原位译写**（微型胶囊提示，`Esc`/点击即取消，保留 `Ctrl+Z` 撤销栈） | 自动礼让浏览器端 Margin 扩展 |
| **连按三次空格** | **桌面输入框极速译写**（正向击键/IME 见证防误触 + DirectPlain 零 YAML 流式直译；终端/密码框/长代码自动安全避让） | 自动礼让浏览器端 Margin 扩展 |
| **鼠标划词** | **Quiet Paper 悬浮工具条**（翻译 / 解释 / 总结，不抢焦点） | 自动礼让浏览器端 Margin 扩展 |

---

## 6. 导入浏览器 Margin 配置与数据目录

1. 在浏览器打开 **Margin 扩展设置 → 备份与迁移 → 导出配置 JSON**（勾选包含密钥备份以便一键同步渠道 Key，或导入脱敏配置后在桌面端补充 Key）。
2. 在 **Win顺 托盘菜单 → Margin 翻译 → Margin Studio 设置**（或独立托盘图标右键菜单）中选择 JSON 文件或直接粘贴导入。
3. **存储位置**：
   - 默认目录：`%APPDATA%\MarginDesktop\`（包含 DPAPI 加密后的 `settings.json`、`model-capabilities.json`、`translation-cache.json`、`runtime-status.json` 与 `window-state.json`，插件模式与独立模式完全共享）。
   - 隔离测试覆盖：设置环境变量 `MARGIN_DESKTOP_DATA_DIR=<自定义路径>` 可完全隔离配置、缓存与单实例管道，不触碰日常用户配置。

---

## 7. 全量自动化验证

运行以下命令可执行完整的编译、**14 组核心单元/集成测试**（含本地 Mock 服务 4 层 Temperature 自愈、`DirectPlain` 零 YAML 直译协议与 `reasoning_effort: "none" → "low" → omit` 阶梯自愈、429 多 Key 轮询、DPAPI 磁盘零明文扫描、术语保护与缓存精准失效、`PP-OCRv6` 中英数混排与深色 UI 识别零剪贴板污染、正向击键/IME 见证防误触与微信 4.2 安全粘贴、以及 **WinShun 常驻插件 JSON-RPC 2.0 全生命周期集成测试**）、UI 离线截图渲染及真实常驻进程内存/`--quit` 退出审计：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File C:\workspace\Antigravity\Margin-Desktop\scripts\verify.ps1
```
