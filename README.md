# Margin Desktop

**Margin Desktop** 是一款专为 Windows 11 打造的原生单进程（Single-Process）轻量级桌面划词、框选 OCR 与原位译写工具。它采用**双模单文件架构（Dual-Mode Binary）**：既可作为 **Win顺 (`WinShun`) 原生常驻插件 (`margin.desktop`)** 无缝融合进启动器搜索框与统一托盘（零多余托盘图标），也可作为独立 `.exe` 单独运行；并与浏览器端双语精译扩展 **Margin (v2.3.7)** 100% 共享配置生态、渠道协议、4 层 Temperature 自愈机制与领域术语表，彻底脱离 Electron / WebView2 / Node.js 进程树。

---

## 核心特性

1. **Win顺 (`WinShun`) 原生常驻插件融合 & 独立双模运行**
   - **原生常驻插件 (`margin.desktop`)**：通过 JSON-RPC 2.0 常驻协议由 `WinShunPluginHost.exe` 托管生命周期，自动隐藏独立托盘图标，将快捷菜单与设置入口挂载到 `Win顺` 托盘子菜单与插件设置面板，随 `Win顺` 退出零孤儿进程。
   - **搜索框直译与控制中心**：在 `Win顺` 搜索框输入 `tr <文本>` / `fy <文本>` / `mtr <文本>` 即可流式调用 Margin 渠道与术语表实时互译（`Enter` 复制译文、`Ctrl+Enter` 展开译文卡片、`Shift+Enter` 打开双栏快捷窗）；输入 `m` / `margin` 即刻呼出 Margin 控制中心（快捷翻译窗、屏幕框选 OCR/视觉精翻、Studio 设置、一键暂停/恢复划词与三击空格）。
   - **零重配共享大脑**：插件模式与独立模式共享 `%APPDATA%\MarginDesktop\` 配置库（DPAPI 加密密钥、模型能力缓存与双层翻译缓存无缝互通）。

2. **极致轻盈的原生架构**
   - 仅使用 Windows 11 系统自带 `.NET Framework 4.8` 编译器（`csc.exe`）与原生 WPF + WinRT `Windows.Media.Ocr` 编译为独立可执行文件 `dist/MarginDesktop.exe`（约 `588 KB`）。
   - **0 子进程**（零 Chromium / WebView2 / Node 伴生进程），实测 64-bit `.NET 4.8` WPF 冷启动常驻 `WorkingSet ~76 MB / Private ~70 MB`（空闲 CPU `0.00 ms`），相比传统双进程 Electron/Node 方案显著减负。
   - 原生支持 `PerMonitorV2` 多显示器异构缩放、`2560×1440 @ 240Hz` 高刷显示器无卡顿低延迟钩子（`<0.05ms` 独立消息泵线程），以及 `StartAllBack` 顶部自动隐藏任务栏防遮挡。

3. **与浏览器 Margin 无缝协同（零双弹窗礼让）**
   - **一键导入浏览器 Margin 配置 JSON**：完整支持 Margin v2（`schemaVersion: 2`）及兼容 v1 备份配置，自动继承 `openai-chat`、`anthropic-messages`、`deeplx`、`google-web` 渠道、自定义提示词助手与领域术语表。
   - **零配置开箱即用**：内置 `google-free` 通道，首次启动尚未导入任何 API Key 时即可立即使用划词、框选 OCR 与快捷窗翻译。
   - **浏览器前台自动礼让（默认开启）**：当 `Chrome` / `Edge` / `Brave` / `Vivaldi` / `Arc` / `Firefox` 处于前台时，自动静默让出被动划词浮条、`Alt+D`、`Alt+I` 与三击空格，交由浏览器内的 **Margin 扩展** 原生接管网页 DOM；而 `Alt+S` 屏幕框选直译与 `Ctrl+Alt+T` 快捷窗在任何场景下始终可用（轻松攻克网页 Canvas、视频画面与图片文字）。

4. **全场景桌面翻译工作流**
   - **`Alt+S` 屏幕框选直译 + `PP-OCRv6` 高精度引擎 + `视觉精翻`**：纯内存冻结截屏（**零剪贴板污染**）→ 松开鼠标零点击直译 → 优先挂载本机 `Win顺` 的 **`PP-OCRv6` (`onnxruntime.dll` + `PP-OCRv6_det/rec_tiny.onnx`)** 高精度离线识别引擎（精准应对中英数混排与深色 UI，未安装时自动回退 Win11 `Windows.Media.Ocr`），流式译入右侧/下方不遮挡选区的 **Quiet Paper** 纸感卡片；遇到公式、图表或复杂排版，点击卡片上的 **「视觉精翻」** 即可对同一内存截图调用多模态视觉大模型深度重译。
   - **鼠标划词浮条 & `Alt+D` 划词直译**：无焦点抢占（`WS_EX_NOACTIVATE`）纸感浮条，一键触发 **翻译 / 解释 / 总结**；支持卡片内 **「+ 存术语」**（含 `v: ""` 保留英文原词不翻译）。
   - **`Ctrl+Alt+T` 快捷翻译窗**：支持双栏对照输入，打开时若检测到新复制的剪贴板文本或剪贴板图片（自动展示缩略图），即刻自动识别并开始翻译。
   - **连按三次空格 / `Alt+I` 输入框原位译写 + 正向输入见证（Typing & IME Witness）**：在微信 4.2、Antigravity / Cursor / VS Code 对话框、飞书、Telegram、Discord、邮件与记事本中输完草稿连按三次空格，即刻弹出无焦点抢占的 **Quiet Paper 微型状态胶囊**（`正在译写… · Esc 取消` → `Ctrl+V` 落盘瞬间切换为 `已译写 · Ctrl+Z 撤回`）；单句翻译采用 **DirectPlain 零 YAML 包裹流式直译协议**，对 OpenAI 推理模型（如 `gpt-6*` / `gpt-5*` / `o1..o9`）优先下发 `reasoning_effort: "none"` 极速零思考策略（遇不兼容网关自动按 `"none" → "low" → omit` 阶梯自愈并缓存）；三击空格触发采用**正向编辑与输入法击键见证（Typing & IME Witness）+ UIA 可编辑焦点双重正交判定**，无需维护播放器/阅读器黑名单即可在视频播放、PDF 阅读与普通浏览窗口中 `<1ms` 零副作用静默放行，仅对终端（含 `wsl` / `xterm`）、IDE 多行代码缓冲区、密码管理器与密码框保留硬安全边界。

5. **本机安全与自愈可靠性**
   - **Windows DPAPI 本机密钥加密**：所有导入或新增的 API Key、敏感请求头及私有 DeepLX Token URL 均经 `ProtectedData.Protect(..., DataProtectionScope.CurrentUser)`（`dpapi:v1:`）加密后写入 `%APPDATA%\MarginDesktop\settings.json`，**磁盘零明文密钥**。
   - **4 层 Temperature 与 Reasoning Effort 阶梯自愈**：默认省略 `temperature`；推理模型（`gpt-5*`、`gpt-6*`、`o1..o9`、`*reasoner*`、`*codex*`、`*thinking*`）自动拦截温度参数，单句翻译自动尝试 `reasoning_effort: "none"` 并支持 HTTP `400`/`422` 下的 `"none" → "low" → omit` 及 `temperature` 自动剥离透明重试，持久化记忆 `(origin, model)` 能力缓存。
   - **多 Key 轮询与两级缓存**：支持逗号/换行分隔多 Key 池与 HTTP `429` 单 Key 30 秒冷却自动切换；内置 L1 内存 LRU（2,000 条）+ L2 磁盘持久化缓存（10,000 条，30 天 TTL，仅按实际命中的术语签名精准失效）。

---

## 目录结构

```text
Margin-Desktop/
├── ARCHITECTURE.md          # 系统架构、WinRT 编译桥接与安全边界规范
├── README.md                # 项目概览与核心特性说明
├── RUN.md                   # 编译、Win顺插件安装、命令行参数与验收指南
├── plugin/                  # Win顺 (WinShun) 常驻插件清单 (plugin.json)、图标与说明
├── scripts/
│   ├── build.ps1            # 零外部依赖原生编译脚本 (生成 dist/MarginDesktop.exe)
│   ├── package-winshun.ps1  # 打包 .wsplugin 并支持 -Install 一键部署至 Win顺插件目录
│   └── verify.ps1           # 全量自动化 14 组单元/集成测试、UI 渲染与常驻内存验收脚本
├── src/
│   ├── Contracts/           # 跨模块契约接口与 DTO (MarginDesktop.Contracts)
│   ├── Core/                # Margin v2/v1 导入、DPAPI 存储、4 协议引擎、术语保护与缓存
│   ├── System/              # 240Hz 低延迟钩子、前台礼让守卫、PP-OCRv6/Win11 OCR 与剪贴板事务
│   ├── UI/                  # Quiet Paper 原生 WPF 纸感界面体系（浅色/深色/跟随系统）
│   └── App/                 # 双模宿主入口 (独立托盘 + WinShunPluginBridge JSON-RPC 2.0)
└── tests/                   # 独立自包含测试套件 (编译为 dist/MarginDesktopTests.exe)
```

快速上手与命令行用法请参阅 [RUN.md](./RUN.md)，深度架构细节请参阅 [ARCHITECTURE.md](./ARCHITECTURE.md)。
