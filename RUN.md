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

## 3. 启动与命令行参数

直接双击 `dist\MarginDesktop.exe` 或在终端运行即可静默驻留系统托盘：

```powershell
# 启动常驻托盘（若已有实例运行则自动唤醒快捷翻译窗）
.\dist\MarginDesktop.exe

# 通过单实例 NamedPipe IPC 向运行中的实例发送指令：
.\dist\MarginDesktop.exe --region             # 立即进入 Alt+S 屏幕框选直译
.\dist\MarginDesktop.exe --quick              # 打开 Ctrl+Alt+T 快捷翻译窗
.\dist\MarginDesktop.exe --settings           # 打开 Margin Desktop Studio 设置与配置导入面板
.\dist\MarginDesktop.exe --quit               # 优雅退出运行中的托盘实例并清理图标与钩子

# 诊断与预览渲染工具：
.\dist\MarginDesktop.exe --self-test          # 运行内建 DPAPI 零明文与 Win11 离线 OCR 自检
.\dist\MarginDesktop.exe --demo-screenshots <输出目录>  # 离线生成全套浅色/深色 Quiet Paper UI 预览图
```

---

## 4. 默认全局快捷键

| 快捷键 | 功能 | 浏览器（Chrome/Edge）前台行为 |
|---|---|---|
| **`Alt + S`** | **屏幕框选直译**（松开鼠标即刻离线 OCR 直译，卡片支持「视觉精翻」） | **始终可用**（用于翻译网页 Canvas、视频帧、不可选图片） |
| **`Ctrl + Alt + T`** | **快捷翻译窗口**（自动识别新复制的剪贴板文字或图片） | **始终可用** |
| **`Alt + D`** | **划词直译**（跳过浮条，直接弹出译文卡片） | 自动礼让浏览器原生地址栏快捷键 |
| **`Alt + I`** | **输入框显式原位译写**（保留 `Ctrl+Z` 撤销栈） | 自动礼让浏览器端 Margin 扩展 |
| **连按三次空格** | **桌面输入框极速译写**（终端/IDE/密码框/全屏游戏自动禁用） | 自动礼让浏览器端 Margin 扩展 |
| **鼠标划词** | **Quiet Paper 悬浮工具条**（翻译 / 解释 / 总结，不抢焦点） | 自动礼让浏览器端 Margin 扩展 |

---

## 5. 导入浏览器 Margin 配置与数据目录

1. 在浏览器打开 **Margin 扩展设置 → 备份与迁移 → 导出配置 JSON**（勾选包含密钥备份以便一键同步渠道 Key，或导入脱敏配置后在桌面端补充 Key）。
2. 右键系统托盘中的 **Margin Desktop** 图标 → 点击 **「Margin Studio 设置与配置导入」** → 选择 JSON 文件或直接粘贴导入。
3. **存储位置**：
   - 默认目录：`%APPDATA%\MarginDesktop\`（包含 DPAPI 加密后的 `settings.json`、`model-capabilities.json`、`translation-cache.json` 与 `window-state.json`）。
   - 隔离测试覆盖：设置环境变量 `MARGIN_DESKTOP_DATA_DIR=<自定义路径>` 可完全隔离配置、缓存与单实例管道，不触碰日常用户配置。

---

## 6. 全量自动化验证

运行以下命令可执行完整的编译、10 组核心单元/集成测试（含本地 Mock 服务 4 层 Temperature 自愈、429 多 Key 轮询、DPAPI 磁盘零明文扫描、术语保护与缓存精准失效、Win11 离线中英 OCR 零剪贴板污染）、UI 离线截图渲染及真实托盘进程内存/`--quit` 退出审计：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File C:\workspace\Antigravity\Margin-Desktop\scripts\verify.ps1
```
