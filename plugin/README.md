# Margin 翻译与划词 (`margin.desktop`)

将 **Margin Desktop** 无缝嵌入 **Win顺 (`WinShun`)** 原生常驻插件宿主，无需额外维护独立系统托盘图标，即可共享 `%APPDATA%\MarginDesktop\` 中的翻译通道、DPAPI 加密密钥、领域术语表与双层缓存。

## 搜索框命令

- **`tr <文本>` / `fy <文本>` / `mtr <文本>`**
  - 在 Win顺 搜索框中实时调用已配置的 Margin AI / 翻译通道与术语表（中 ⇄ 英自动互译）。
  - **`Enter`**：立即复制完整译文并收起搜索框。
  - **`Ctrl+Enter`**：在「Margin 译文卡片」中展开流式渲染结果（支持 `+ 存术语` 与固定置顶）。
  - **`Shift+Enter`**：在「Margin 快捷翻译窗」中打开双栏对照视图。
- **`m` / `margin`（Margin 控制中心）**
  - 打开快捷翻译窗 (`Ctrl+Alt+T`)
  - 屏幕框选直译 / 视觉精翻 (`Alt+S`)
  - 打开 Margin Studio 设置与配置导入
  - 一键暂停 / 恢复桌面划词与连按三次空格

## 全局桌面能力（常驻随 Win顺 启动）

- **桌面全局划词浮条**与 **`Alt+D` 选中直译**（在 Chrome / Edge / Brave / Arc / Firefox 前台自动避让浏览器版 Margin）。
- **`Alt+S` 屏幕任意区域框选直译**：内存零剪贴板污染截图 + Win11 离线 OCR + 多模态大模型视觉精翻。
- **输入框连按三次空格 (`Triple-Space`) / `Ctrl+Alt+I`**：微信、飞书、Telegram、Discord、记事本输入框内原地秒译并支持 `Ctrl+Z` 一键撤回（终端、IDE、密码框与全屏游戏自动熔断保护）。
- **Win顺 托盘联动**：右键 Win顺 托盘图标 → **Margin 翻译** 即可快速调用所有桌面翻译功能或打开 **Margin Studio 设置**。
