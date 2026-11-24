using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MarginDesktop.Contracts;
using Microsoft.Win32;
using T = MarginDesktop.UI.PaperTheme;

namespace MarginDesktop.UI {
  public sealed class UiChannelItem {
    public string Id;
    public string Name;
    public string Protocol;
    public string BaseUrl;
    public string Model;
    public string MaskedKey;
    public bool Enabled;
    public bool SupportsVision;
    public string NewRawApiKey; // Only populated when user enters a new key in UI
  }

  public sealed class UiGlossaryItem {
    public string K;
    public string V; // Empty "" preserves original English term untranslated
    public string Domain;
    public bool Enabled;
    public bool CaseSensitive;
  }

  public sealed class UiImportSummary {
    public bool Success;
    public string Message;
    public int ChannelCount;
    public int GlossaryCount;
    public int PreserveTermCount;
    public string TranslationModelSummary;
    public string VisionModelSummary;
    public List<string> ChannelLines;
    public List<string> Warnings;
    public bool HasRedactedSecrets;
    public bool EncryptedWithDpapi;

    public UiImportSummary() {
      ChannelLines = new List<string>();
      Warnings = new List<string>();
    }

    public static UiImportSummary FromContract(MarginConfigImportSummaryDto dto) {
      if (dto == null) return new UiImportSummary { Success = false, Message = "导入结果为空" };
      return new UiImportSummary {
        Success = dto.Ok,
        Message = dto.SummaryMessage ?? "",
        ChannelCount = dto.ProvidersImported,
        GlossaryCount = dto.GlossaryImported,
        PreserveTermCount = dto.KeepOriginalTermCount,
        TranslationModelSummary = dto.ActiveTranslationSummary ?? "",
        VisionModelSummary = dto.ActiveVisionSummary ?? "",
        ChannelLines = dto.ChannelSummaries != null ? new List<string>(dto.ChannelSummaries) : new List<string>(),
        Warnings = dto.Warnings != null ? new List<string>(dto.Warnings) : new List<string>(),
        HasRedactedSecrets = dto.HasRedactedSecrets,
        EncryptedWithDpapi = dto.EncryptedWithDpapi
      };
    }
  }

  public sealed class UiSettingsModel {
    public string ThemeMode = "system"; // "system" | "light" | "dark"
    public string TargetLanguage = "zh-CN";
    public string ActiveTranslationChannelId = "google-free";
    public string ActiveTranslationModel = "google-free";
    public string ActiveVisionChannelId = "";
    public string ActiveVisionModel = "";

    public bool GlobalSelectionEnabled = true;
    public bool SelectionToolbarAutoShow = true;
    public bool InputTripleSpaceEnabled = true;
    public bool SmartClipboardAutoTranslate = true;

    public string RegionHotkey = "Alt+S";
    public string DirectSelectionHotkey = "Alt+D";
    public string QuickWindowHotkey = "Ctrl+Alt+T";
    public string InputTranslateHotkey = "Alt+I";

    // Smart Boundaries
    public bool BrowserAutoYield = true;
    public bool SuppressTripleSpaceInSensitiveApps = true;
    public bool LaunchAtLoginSilentTray = false;
    public List<string> BrowserProcessNames = new List<string> { "chrome", "msedge", "brave", "vivaldi", "arc", "firefox" };
    public List<string> TripleSpaceBlacklist = new List<string> { "WindowsTerminal.exe", "powershell.exe", "pwsh.exe", "cmd.exe", "wezterm-gui.exe", "alacritty.exe", "mintty.exe", "KeePass.exe", "1Password.exe" };

    public List<UiChannelItem> Channels = new List<UiChannelItem>();
    public List<UiGlossaryItem> Glossary = new List<UiGlossaryItem>();
    public UiImportSummary LastImport;
  }

  public sealed class ConnectionTestResult {
    public bool Success;
    public string Message;
    public int LatencyMs;
  }

  // Margin Desktop Studio — Quiet Paper Tabbed Settings Window.
  public sealed class SettingsWindow {
    public const double Gutter = 10;

    public readonly Window Window;
    public event Action<UiSettingsModel> SettingsSaved;
    public event Action<string> ThemePreviewChanged;

    // Synchronous or async delegates injected by App coordinator
    public Func<string, UiImportSummary> ImportMarginJsonHandler;
    public Func<string, string, ConnectionTestResult> TestConnectionHandler;

    readonly ResourceDictionary Resources;
    readonly WindowPreferences Preferences;
    UiSettingsModel Model;

    TabControl Tabs;
    TextBlock FooterStatus;

    // Import tab controls
    TextBox PasteJsonBox;
    Border ImportSummaryCard;
    StackPanel ImportSummaryBody;

    // Channels tab controls
    ComboBox ActiveChannelCombo;
    TextBox ActiveModelBox;
    ComboBox VisionChannelCombo;
    TextBox VisionModelBox;
    StackPanel ChannelListPanel;
    TextBlock TestStatusText;
    Border TestStatusBadge;
    Button TestConnectionButton;
    int TestProbeGeneration;
    TextBox NewChanNameBox;
    ComboBox NewChanProtoCombo;
    TextBox NewChanUrlBox;
    TextBox NewChanModelBox;
    PasswordBox NewChanKeyBox;

    // Hotkeys & Appearance tab controls
    LanguagePicker TargetLanguagePicker;
    ComboBox ThemeCombo;
    CheckBox SelectionEnabledCheck;
    CheckBox AutoToolbarCheck;
    CheckBox SmartClipboardCheck;
    CheckBox TripleSpaceCheck;
    ComboBox RegionHotkeyCombo;
    ComboBox DirectHotkeyCombo;
    ComboBox QuickHotkeyCombo;
    ComboBox InputHotkeyCombo;

    // Smart Boundaries tab controls
    CheckBox BrowserYieldCheck;
    CheckBox SensitiveBlacklistCheck;
    CheckBox LaunchAtLoginCheck;
    TextBox BlacklistBox;

    // Glossary tab controls
    TextBox GlossarySearchBox;
    TextBlock GlossaryCountText;
    TextBox NewTermKBox;
    TextBox NewTermVBox;
    TextBox NewTermDomainBox;
    StackPanel GlossaryListPanel;

    bool IsHydrating;

    public bool IsVisible { get { return Window.IsVisible; } }

    public SettingsWindow(WindowPreferences preferences) {
      Preferences = preferences;
      Resources = PaperStyles.Resources();
      Window = PaperStyles.CreateWindowBase(840, 620, false, true);
      Window.Title = "Margin Desktop Studio · 设置";
      Window.MinWidth = 680;
      Window.MinHeight = 500;
      Window.ResizeMode = ResizeMode.CanResize;
      Window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
      PaperStyles.Prepare(Window, Resources);

      Model = CreateDefaultModel();
      BuildLayout();

      if (Preferences != null) {
        var saved = Preferences.Get("settings");
        if (saved != null) {
          Window.Width = Math.Max(Window.MinWidth, saved.Width);
          Window.Height = Math.Max(Window.MinHeight, saved.Height);
        }
      }

      UiNative.EnableResize(Window, Gutter, delegate {
        Window.Dispatcher.BeginInvoke(new Action(SaveWindowSize));
      });
      Window.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
        if (e.Key != Key.Escape) return;
        if (TargetLanguagePicker != null && TargetLanguagePicker.IsPopupOpen) {
          TargetLanguagePicker.ClosePopup();
          TargetLanguagePicker.Focus();
        } else {
          CloseWindow();
        }
        e.Handled = true;
      };
      Window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
        e.Cancel = true;
        CloseWindow();
      };

      LoadModel(Model);
    }

    public static UiSettingsModel CreateDefaultModel() {
      var m = new UiSettingsModel();
      m.Channels.Add(new UiChannelItem {
        Id = "google-free",
        Name = "Google Free（零配置内置通道）",
        Protocol = "google-web",
        BaseUrl = "https://translate.googleapis.com",
        Model = "google-free",
        MaskedKey = "无需 API Key",
        Enabled = true,
        SupportsVision = false
      });
      return m;
    }

    void BuildLayout() {
      var root = new Grid();

      Tabs = new TabControl();
      Tabs.SetResourceReference(FrameworkElement.StyleProperty, "PSettingsTabs");
      Tabs.SetValue(AutomationProperties.NameProperty, "Margin Studio 分类");

      Tabs.Items.Add(MakeTab(Glyphs.Import, "配置导入", BuildImportPage()));
      Tabs.Items.Add(MakeTab(Glyphs.Plug, "通道与模型", BuildChannelsPage()));
      Tabs.Items.Add(MakeTab(Glyphs.Keyboard, "快捷键与外观", BuildHotkeysPage()));
      Tabs.Items.Add(MakeTab(Glyphs.Shield, "智能边界", BuildBoundariesPage()));
      Tabs.Items.Add(MakeTab(Glyphs.Glossary, "术语表", BuildGlossaryPage()));

      root.Children.Add(Tabs);

      // Footer bar
      var footerWrap = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(196, 0, 0, 0) };
      footerWrap.Children.Add(PaperStyles.Hairline());
      var footer = new DockPanel { Height = 56, Margin = new Thickness(24, 0, 20, 0), LastChildFill = true };
      var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      var cancelBtn = PaperStyles.Outline("取消", CloseWindow, "关闭设置");
      var saveBtn = PaperStyles.Primary("保存设置", CommitAndSave, "保存全部设置并立即生效");
      saveBtn.Margin = new Thickness(8, 0, 0, 0);
      saveBtn.MinWidth = 84;
      buttons.Children.Add(cancelBtn);
      buttons.Children.Add(saveBtn);
      DockPanel.SetDock(buttons, Dock.Right);
      footer.Children.Add(buttons);

      FooterStatus = PaperStyles.Text("", T.Meta, T.Muted);
      footer.Children.Add(FooterStatus);
      footerWrap.Children.Add(footer);
      root.Children.Add(footerWrap);

      // Top-right close icon
      var closeBtn = PaperStyles.IconButton(Glyphs.Close, CloseWindow, "关闭 Margin Studio", 10);
      closeBtn.HorizontalAlignment = HorizontalAlignment.Right;
      closeBtn.VerticalAlignment = VerticalAlignment.Top;
      closeBtn.Margin = new Thickness(0, 10, 10, 0);
      root.Children.Add(closeBtn);

      root.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
        if (e.ChangedButton == MouseButton.Left && e.GetPosition(root).Y < 52) {
          try { Window.DragMove(); } catch { }
          UiNative.KeepOnScreen(Window);
        }
      };

      Window.Content = PaperStyles.Shell(root, 12, Gutter, false);
    }

    TabItem MakeTab(string glyph, string title, StackPanel pageContent) {
      var headerRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      var icon = Glyphs.Icon(glyph, 14, T.InkSecondary);
      icon.Margin = new Thickness(0, 0, 9, 0);
      headerRow.Children.Add(icon);
      headerRow.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });

      var scroller = new ScrollViewer {
        Content = pageContent,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        CanContentScroll = false,
        Focusable = false
      };
      var item = new TabItem { Header = headerRow, Content = scroller };
      item.SetValue(AutomationProperties.NameProperty, title);
      return item;
    }

    StackPanel CreatePage(string eyebrow, string title, string subtitle) {
      var page = new StackPanel { Margin = new Thickness(28, 22, 26, 28) };
      var eyeRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) };
      eyeRow.Children.Add(PaperStyles.Text(eyebrow, 10.5, T.AccentText));
      eyeRow.Children.Add(new Border { Width = 24, Height = 1, Background = T.AccentBorder, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center });
      page.Children.Add(eyeRow);

      var heading = PaperStyles.SerifHeading(title, T.PageTitle);
      heading.Margin = new Thickness(0, 0, 0, 4);
      page.Children.Add(heading);

      if (!string.IsNullOrEmpty(subtitle)) {
        var desc = PaperStyles.Text(subtitle, T.Meta, T.Muted, true);
        desc.Margin = new Thickness(0, 0, 0, 8);
        page.Children.Add(desc);
      }
      return page;
    }

    StackPanel CreateGroup(StackPanel page, string label) {
      if (!string.IsNullOrEmpty(label)) {
        var head = PaperStyles.Text(label, 11.5, T.Muted);
        head.FontFamily = T.StrongFont;
        head.FontWeight = FontWeights.SemiBold;
        head.Margin = new Thickness(2, 16, 0, 7);
        page.Children.Add(head);
      }
      var rows = new StackPanel();
      page.Children.Add(new Border {
        Background = T.Surface,
        BorderBrush = T.Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Child = rows,
        SnapsToDevicePixels = true
      });
      return rows;
    }

    void AddRow(StackPanel rows, string title, string description, FrameworkElement control) {
      if (rows.Children.Count > 0) rows.Children.Add(PaperStyles.Hairline());
      var grid = new Grid { MinHeight = 52, Margin = new Thickness(16, 10, 16, 10) };
      grid.ColumnDefinitions.Add(new ColumnDefinition());
      grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

      var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
      text.Children.Add(PaperStyles.Text(title, T.Body, T.Ink));
      if (!string.IsNullOrEmpty(description)) {
        var help = PaperStyles.Text(description, T.Meta, T.Muted, true);
        help.Margin = new Thickness(0, 2, 0, 0);
        text.Children.Add(help);
      }
      grid.Children.Add(text);
      control.VerticalAlignment = VerticalAlignment.Center;
      Grid.SetColumn(control, 1);
      grid.Children.Add(control);
      rows.Children.Add(grid);
    }

    void AddStackedRow(StackPanel rows, string title, string description, FrameworkElement control) {
      if (rows.Children.Count > 0) rows.Children.Add(PaperStyles.Hairline());
      var panel = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
      panel.Children.Add(PaperStyles.Text(title, T.Body, T.Ink));
      if (!string.IsNullOrEmpty(description)) {
        var help = PaperStyles.Text(description, T.Meta, T.Muted, true);
        help.Margin = new Thickness(0, 2, 0, 8);
        panel.Children.Add(help);
      } else {
        control.Margin = new Thickness(0, 6, 0, 0);
      }
      panel.Children.Add(control);
      rows.Children.Add(panel);
    }

    // ---- TAB 1: 一键导入浏览器 Margin 配置 JSON ----
    StackPanel BuildImportPage() {
      var page = CreatePage("MARGIN SYNC · 01", "一键导入浏览器 Margin 配置", "直接复用浏览器扩展 Margin (v2 / v1) 导出的通道、模型路由与领域术语表；所有 API Key 将自动通过 Windows DPAPI 本机加密。");

      var cardRows = CreateGroup(page, "导入方式");

      var fileBtn = PaperStyles.Primary(PaperStyles.Label(Glyphs.Import, "选择 Margin JSON 文件…", 13), OnPickImportFile, "从磁盘选择浏览器 Margin 导出的 JSON 配置文件");
      AddRow(cardRows, "从文件一键导入", "支持 Margin v2.x 与 v1.x 导出格式，自动识别翻译模型、视觉模型与术语库。", fileBtn);

      PasteJsonBox = new TextBox {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Height = 64,
        FontFamily = T.MonoFont,
        FontSize = 11.5
      };
      var pastePanel = new StackPanel();
      pastePanel.Children.Add(PasteJsonBox);
      var pasteActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
      var clearPaste = PaperStyles.Plain("清空", delegate { PasteJsonBox.Clear(); }, "清空输入框");
      var importPasteBtn = PaperStyles.Outline("解析并导入粘贴的 JSON", OnImportPastedJson, "解析上方 JSON 并合并到 Margin Desktop");
      importPasteBtn.Margin = new Thickness(8, 0, 0, 0);
      pasteActions.Children.Add(clearPaste);
      pasteActions.Children.Add(importPasteBtn);
      pastePanel.Children.Add(pasteActions);
      AddStackedRow(cardRows, "或直接粘贴 Margin 配置 JSON", "在浏览器 Margin → 迁移与诊断 → 复制配置 JSON 后粘贴到下方。", pastePanel);

      ImportSummaryBody = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
      ImportSummaryCard = new Border {
        Background = T.Sunken,
        BorderBrush = T.AccentBorder,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Margin = new Thickness(0, 14, 0, 0),
        Child = ImportSummaryBody,
        Visibility = Visibility.Collapsed
      };
      page.Children.Add(ImportSummaryCard);

      return page;
    }

    // ---- TAB 2: 通道与模型 ----
    StackPanel BuildChannelsPage() {
      var page = CreatePage("PROVIDERS & MODELS · 02", "翻译与视觉模型通道", "内置 Google Free 零配置免费通道，也可绑定 OpenAI / DeepSeek / Anthropic / 智谱等高速模型及独立多模态视觉模型。");

      var routing = CreateGroup(page, "当前生效路由");
      ActiveChannelCombo = new ComboBox { Width = 250 };
      ActiveChannelCombo.SelectionChanged += delegate {
        if (IsHydrating) return;
        var item = ActiveChannelCombo.SelectedItem as ComboBoxItem;
        if (item != null) {
          var ch = item.Tag as UiChannelItem;
          if (ch != null) {
            Model.ActiveTranslationChannelId = ch.Id;
            if (!string.IsNullOrWhiteSpace(ch.Model)) ActiveModelBox.Text = ch.Model;
          }
        }
      };
      AddRow(routing, "主翻译通道", "用于框选 OCR 直译、划词直译、快捷翻译与三击空格译写。", ActiveChannelCombo);

      ActiveModelBox = new TextBox { Width = 250 };
      AddRow(routing, "主翻译模型 ID", "如 deepseek-chat、gpt-4.1-mini 或 google-free。", ActiveModelBox);

      VisionChannelCombo = new ComboBox { Width = 250 };
      VisionChannelCombo.SelectionChanged += delegate {
        if (IsHydrating) return;
        var item = VisionChannelCombo.SelectedItem as ComboBoxItem;
        if (item != null) {
          var ch = item.Tag as UiChannelItem;
          if (ch != null) {
            Model.ActiveVisionChannelId = ch.Id;
            if (!string.IsNullOrWhiteSpace(ch.Model)) VisionModelBox.Text = ch.Model;
          }
        }
      };
      AddRow(routing, "多模态视觉通道（视觉精翻）", "用于译文卡片一键「视觉精翻」对原截图直接深度理解。", VisionChannelCombo);

      VisionModelBox = new TextBox { Width = 250 };
      AddRow(routing, "视觉模型 ID", "如 gpt-4o、claude-sonnet-4-5、gemini-2.5-flash 等多模态模型。", VisionModelBox);

      var testRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      TestStatusText = new TextBlock { FontSize = 11.5, Foreground = T.Muted, VerticalAlignment = VerticalAlignment.Center };
      TestStatusBadge = new Border {
        Background = T.Sunken,
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(8, 3, 8, 3),
        Margin = new Thickness(0, 0, 8, 0),
        Child = TestStatusText,
        Visibility = Visibility.Collapsed
      };
      TestConnectionButton = PaperStyles.Outline("测试主通道连通性", OnTestConnection, "发送轻量探测请求验证接口与密钥可用性");
      testRow.Children.Add(TestStatusBadge);
      testRow.Children.Add(TestConnectionButton);
      AddRow(routing, "连接诊断", "验证当前主翻译通道的 Endpoint、API Key 与模型响应延迟。", testRow);

      var listGroup = CreateGroup(page, "已配置通道（API Key 仅脱敏展示）");
      ChannelListPanel = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
      listGroup.Children.Add(ChannelListPanel);

      // Quick add channel
      var addGroup = CreateGroup(page, "新增自定义通道");
      var addForm = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
      var row1 = new Grid { Margin = new Thickness(0, 0, 0, 8) };
      row1.ColumnDefinitions.Add(new ColumnDefinition());
      row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
      row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
      NewChanNameBox = new TextBox();
      NewChanNameBox.ToolTip = "通道名称，例如 DeepSeek";
      NewChanProtoCombo = new ComboBox();
      NewChanProtoCombo.Items.Add("openai-chat");
      NewChanProtoCombo.Items.Add("anthropic-messages");
      NewChanProtoCombo.Items.Add("deeplx");
      NewChanProtoCombo.SelectedIndex = 0;
      row1.Children.Add(LabeledField("通道名称", NewChanNameBox));
      var protoWrap = LabeledField("协议类型", NewChanProtoCombo);
      Grid.SetColumn(protoWrap, 2);
      row1.Children.Add(protoWrap);
      addForm.Children.Add(row1);

      NewChanUrlBox = new TextBox();
      NewChanUrlBox.ToolTip = "例如 https://api.deepseek.com/v1";
      addForm.Children.Add(LabeledField("Base URL", NewChanUrlBox));

      var row2 = new Grid { Margin = new Thickness(0, 8, 0, 10) };
      row2.ColumnDefinitions.Add(new ColumnDefinition());
      row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
      row2.ColumnDefinitions.Add(new ColumnDefinition());
      NewChanModelBox = new TextBox();
      NewChanKeyBox = new PasswordBox();
      row2.Children.Add(LabeledField("默认模型 ID", NewChanModelBox));
      var keyWrap = LabeledField("API Key（保存时 DPAPI 加密）", NewChanKeyBox);
      Grid.SetColumn(keyWrap, 2);
      row2.Children.Add(keyWrap);
      addForm.Children.Add(row2);

      var addBtn = PaperStyles.Outline("+ 添加通道到列表", OnAddChannel, "添加并加密此通道");
      addBtn.HorizontalAlignment = HorizontalAlignment.Right;
      addForm.Children.Add(addBtn);
      addGroup.Children.Add(addForm);

      return page;
    }

    // ---- TAB 3: 快捷键与外观 ----
    StackPanel BuildHotkeysPage() {
      var page = CreatePage("HOTKEYS & APPEARANCE · 03", "快捷键、语言与外观", "所有全局热键均采用轻量级原生消息捕获，240Hz 显示器零卡顿。");

      var hotkeys = CreateGroup(page, "核心快捷键");
      RegionHotkeyCombo = MakeHotkeyCombo("Alt+S", "Ctrl+Alt+S", "Alt+Shift+S");
      AddRow(hotkeys, "屏幕区域框选直译", "框选任意屏幕区域，松开鼠标立即本地 OCR 并侧边流式翻译（零剪贴板污染）。", RegionHotkeyCombo);

      DirectHotkeyCombo = MakeHotkeyCombo("Alt+D", "Ctrl+Alt+D", "Alt+Shift+D");
      AddRow(hotkeys, "划词一键直译", "直接取词并弹出 Quiet Paper 翻译卡片。", DirectHotkeyCombo);

      QuickHotkeyCombo = MakeHotkeyCombo("Ctrl+Alt+T", "Ctrl+Shift+T", "Alt+Shift+T");
      AddRow(hotkeys, "快捷翻译窗", "呼出分栏翻译窗；若剪贴板有新文本或图片，自动预览并即刻开翻。", QuickHotkeyCombo);

      InputHotkeyCombo = MakeHotkeyCombo("Alt+I", "Ctrl+Alt+I", "关闭");
      AddRow(hotkeys, "输入框原位译写", "在微信/飞书/Discord/邮件等桌面输入框原位译写，支持 Ctrl+Z 撤销还原。", InputHotkeyCombo);

      var behavior = CreateGroup(page, "交互触发");
      SelectionEnabledCheck = new CheckBox();
      AddRow(behavior, "启用桌面全局划词", "关闭后暂停鼠标划词浮条；Alt+S 框选与 Ctrl+Alt+T 快捷窗不受影响。", SelectionEnabledCheck);

      AutoToolbarCheck = new CheckBox();
      AddRow(behavior, "选中文字自动弹出轻量浮条", "采用 WS_EX_NOACTIVATE 非激活窗口，绝不抢占焦点。", AutoToolbarCheck);

      TripleSpaceCheck = new CheckBox();
      AddRow(behavior, "输入框连按三次空格原位译写", "桌面聊天软件打完中文连按三次空格自动译为目标语言，保留 Ctrl+Z 撤销。", TripleSpaceCheck);

      SmartClipboardCheck = new CheckBox();
      AddRow(behavior, "快捷窗自动识别最新剪贴板", "打开 Ctrl+Alt+T 时自动检测新复制的文字或截图并立即翻译。", SmartClipboardCheck);

      var look = CreateGroup(page, "语言与主题");
      TargetLanguagePicker = new LanguagePicker("自动中英互译", Resources);
      TargetLanguagePicker.UsePaper(false, null);
      TargetLanguagePicker.Width = 220;
      AddRow(look, "默认目标语言", "支持中英互译或指定任意 35+ 种语言。", TargetLanguagePicker);

      ThemeCombo = new ComboBox { Width = 190 };
      ThemeCombo.Items.Add("跟随 Windows 系统");
      ThemeCombo.Items.Add("浅色纸面 (Quiet Paper)");
      ThemeCombo.Items.Add("深色夜间 (Warm Night)");
      ThemeCombo.SelectionChanged += delegate {
        if (IsHydrating) return;
        string mode = ThemeCombo.SelectedIndex == 2 ? "dark" : ThemeCombo.SelectedIndex == 1 ? "light" : "system";
        Model.ThemeMode = mode;
        var h = ThemePreviewChanged;
        if (h != null) h(mode);
      };
      AddRow(look, "界面外观主题", "实时同步 Windows 深浅色切换，零 WebView2、零外部字体请求。", ThemeCombo);

      return page;
    }

    // ---- TAB 4: 智能边界与系统 ----
    StackPanel BuildBoundariesPage() {
      var page = CreatePage("SMART BOUNDARIES · 04", "智能边界与系统驻留", "自动区分浏览器、代码编辑器、终端与全屏游戏，做到「该出手时毫秒响应，该安静时彻底隐身」。");

      var guard = CreateGroup(page, "应用礼让与防误触");
      BrowserYieldCheck = new CheckBox();
      AddRow(guard, "前台为 Chrome/Edge 时自动礼让浏览器 Margin", "检测到 Chrome、Edge、Brave、Firefox 等浏览器位于前台时，自动暂停桌面划词浮条、三击空格与 Alt+I，避免与浏览器 Margin 重复触发；Alt+S 框选直译与 Ctrl+Alt+T 仍全天候可用。", BrowserYieldCheck);

      SensitiveBlacklistCheck = new CheckBox();
      AddRow(guard, "终端 / IDE / 密码框 / 全屏游戏禁用三击空格", "在终端、代码编辑器、密码输入控件或全屏独占游戏中自动屏蔽三击空格，杜绝误译。", SensitiveBlacklistCheck);

      BlacklistBox = new TextBox {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Height = 112,
        FontFamily = T.MonoFont,
        FontSize = 12
      };
      AddStackedRow(guard, "三击空格屏蔽进程名单（每行一个可执行文件名）", "不区分大小写，如 WindowsTerminal.exe、Code.exe、Antigravity.exe。", BlacklistBox);

      var startup = CreateGroup(page, "启动与托盘");
      LaunchAtLoginCheck = new CheckBox();
      AddRow(startup, "开机静默常驻系统托盘", "写入当前用户 HKCU\\...\\Run 注册表项，开机无弹窗静默启动，待机 0% CPU。", LaunchAtLoginCheck);

      return page;
    }

    // ---- TAB 5: 术语表工作室 ----
    StackPanel BuildGlossaryPage() {
      var page = CreatePage("GLOSSARY STUDIO · 05", "领域术语表与原词保护", "与浏览器 Margin 共享术语规则：目标译法留空 \"\" 代表「保留英文原词不翻译」（如 Transformer、RAG、KV Cache）。");

      var addGroup = CreateGroup(page, "快速新增术语");
      var addPanel = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
      var grid = new Grid();
      grid.ColumnDefinitions.Add(new ColumnDefinition());
      grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
      grid.ColumnDefinitions.Add(new ColumnDefinition());
      grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
      grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });
      grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
      grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

      NewTermKBox = new TextBox { ToolTip = "原文术语 k，例如 KV Cache" };
      NewTermVBox = new TextBox { ToolTip = "目标译法 v；留空 \"\" 表示保留原词" };
      NewTermDomainBox = new TextBox { Text = "", ToolTip = "限定域名或应用（留空=全局生效）" };
      var addBtn = PaperStyles.Primary("+ 添加", OnAddGlossaryTerm, "添加到术语表");
      addBtn.VerticalAlignment = VerticalAlignment.Bottom;

      grid.Children.Add(LabeledField("原文术语 (k)", NewTermKBox));
      var vWrap = LabeledField("译法 (留空=保留原词)", NewTermVBox); Grid.SetColumn(vWrap, 2); grid.Children.Add(vWrap);
      var dWrap = LabeledField("限定域名(留空=全局)", NewTermDomainBox); Grid.SetColumn(dWrap, 4); grid.Children.Add(dWrap);
      Grid.SetColumn(addBtn, 6); grid.Children.Add(addBtn);
      addPanel.Children.Add(grid);
      addGroup.Children.Add(addPanel);

      var listHeader = new DockPanel { Margin = new Thickness(2, 16, 2, 8), LastChildFill = true };
      GlossaryCountText = PaperStyles.Text("共 0 条术语", T.Meta, T.Muted);
      DockPanel.SetDock(GlossaryCountText, Dock.Right);
      listHeader.Children.Add(GlossaryCountText);

      var searchHost = new Grid { Width = 250, HorizontalAlignment = HorizontalAlignment.Left };
      GlossarySearchBox = new TextBox { Height = 30, Padding = new Thickness(28, 4, 9, 4), FontSize = 12.5 };
      GlossarySearchBox.ToolTip = "搜索原文、译法或领域";
      var searchIcon = Glyphs.Icon(Glyphs.Search, 12, T.Muted);
      searchIcon.HorizontalAlignment = HorizontalAlignment.Left;
      searchIcon.VerticalAlignment = VerticalAlignment.Center;
      searchIcon.Margin = new Thickness(10, 0, 0, 0);
      var searchHint = new TextBlock {
        Text = "搜索原文、译法或领域…",
        FontSize = 12,
        Foreground = T.Muted,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(29, 0, 0, 0),
        IsHitTestVisible = false
      };
      GlossarySearchBox.TextChanged += delegate {
        searchHint.Visibility = string.IsNullOrEmpty(GlossarySearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RenderGlossaryList();
      };
      searchHost.Children.Add(GlossarySearchBox);
      searchHost.Children.Add(searchIcon);
      searchHost.Children.Add(searchHint);
      listHeader.Children.Add(searchHost);
      page.Children.Add(listHeader);

      GlossaryListPanel = new StackPanel();
      page.Children.Add(new Border {
        Background = T.Surface,
        BorderBrush = T.Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Child = GlossaryListPanel
      });

      return page;
    }

    static StackPanel LabeledField(string label, FrameworkElement control) {
      var s = new StackPanel();
      var t = PaperStyles.Text(label, 11.5, T.Muted);
      t.Margin = new Thickness(0, 0, 0, 4);
      s.Children.Add(t);
      s.Children.Add(control);
      return s;
    }

    static ComboBox MakeHotkeyCombo(params string[] items) {
      var cb = new ComboBox { Width = 176 };
      foreach (string it in items) cb.Items.Add(it);
      cb.SelectedIndex = 0;
      return cb;
    }

    static void SelectComboValue(ComboBox combo, string value) {
      for (int i = 0; i < combo.Items.Count; i++) {
        if (string.Equals(Convert.ToString(combo.Items[i]), value, StringComparison.OrdinalIgnoreCase)) {
          combo.SelectedIndex = i;
          return;
        }
      }
      if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    public void LoadModel(UiSettingsModel model) {
      Model = model ?? CreateDefaultModel();
      IsHydrating = true;
      try {
        TargetLanguagePicker.SetValue(Model.TargetLanguage);
        ThemeCombo.SelectedIndex = Model.ThemeMode == "dark" || Model.ThemeMode == "night" ? 2
          : (Model.ThemeMode == "light" || Model.ThemeMode == "paper" ? 1 : 0);

        SelectionEnabledCheck.IsChecked = Model.GlobalSelectionEnabled;
        AutoToolbarCheck.IsChecked = Model.SelectionToolbarAutoShow;
        TripleSpaceCheck.IsChecked = Model.InputTripleSpaceEnabled;
        SmartClipboardCheck.IsChecked = Model.SmartClipboardAutoTranslate;

        SelectComboValue(RegionHotkeyCombo, Model.RegionHotkey);
        SelectComboValue(DirectHotkeyCombo, Model.DirectSelectionHotkey);
        SelectComboValue(QuickHotkeyCombo, Model.QuickWindowHotkey);
        SelectComboValue(InputHotkeyCombo, Model.InputTranslateHotkey);

        BrowserYieldCheck.IsChecked = Model.BrowserAutoYield;
        SensitiveBlacklistCheck.IsChecked = Model.SuppressTripleSpaceInSensitiveApps;
        LaunchAtLoginCheck.IsChecked = Model.LaunchAtLoginSilentTray;
        BlacklistBox.Text = string.Join(Environment.NewLine, Model.TripleSpaceBlacklist ?? new List<string>());

        RefreshChannelControls();
        RenderGlossaryList();
        RenderImportSummary(Model.LastImport);
      } finally {
        IsHydrating = false;
      }
    }

    void RefreshChannelControls() {
      ActiveChannelCombo.Items.Clear();
      VisionChannelCombo.Items.Clear();

      var noneVision = new ComboBoxItem { Content = "未指定（使用主翻译通道）", Tag = null };
      VisionChannelCombo.Items.Add(noneVision);

      int activeIdx = 0;
      int visionIdx = 0;
      for (int i = 0; i < Model.Channels.Count; i++) {
        var ch = Model.Channels[i];
        var item1 = new ComboBoxItem { Content = string.Format("{0} ({1})", ch.Name, ch.Protocol), Tag = ch };
        ActiveChannelCombo.Items.Add(item1);
        if (string.Equals(ch.Id, Model.ActiveTranslationChannelId, StringComparison.OrdinalIgnoreCase)) activeIdx = i;

        var item2 = new ComboBoxItem { Content = string.Format("{0} ({1})", ch.Name, ch.Protocol), Tag = ch };
        VisionChannelCombo.Items.Add(item2);
        if (string.Equals(ch.Id, Model.ActiveVisionChannelId, StringComparison.OrdinalIgnoreCase)) visionIdx = i + 1;
      }

      if (ActiveChannelCombo.Items.Count > 0) ActiveChannelCombo.SelectedIndex = activeIdx;
      VisionChannelCombo.SelectedIndex = visionIdx;
      ActiveModelBox.Text = Model.ActiveTranslationModel ?? "";
      VisionModelBox.Text = Model.ActiveVisionModel ?? "";

      ChannelListPanel.Children.Clear();
      foreach (var ch in Model.Channels) {
        if (ChannelListPanel.Children.Count > 0) {
          var sep = PaperStyles.Hairline();
          sep.Margin = new Thickness(0, 8, 0, 8);
          ChannelListPanel.Children.Add(sep);
        }
        var row = new DockPanel { LastChildFill = true };
        var badges = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        badges.Children.Add(PaperStyles.Badge(ch.Protocol ?? "openai-chat", T.Sunken, T.Muted));
        var keyBadge = PaperStyles.Badge(string.IsNullOrEmpty(ch.MaskedKey) ? "未配置 Key" : ch.MaskedKey, T.BronzeTint, T.Bronze);
        keyBadge.Margin = new Thickness(6, 0, 0, 0);
        badges.Children.Add(keyBadge);
        DockPanel.SetDock(badges, Dock.Right);
        row.Children.Add(badges);

        var info = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(PaperStyles.Strong(ch.Name ?? ch.Id, T.Body));
        if (!string.IsNullOrEmpty(ch.Model)) {
          var mod = PaperStyles.Text("  ·  " + ch.Model, T.Meta, T.AccentText);
          titleRow.Children.Add(mod);
        }
        info.Children.Add(titleRow);
        info.Children.Add(PaperStyles.Text(ch.BaseUrl ?? "", T.Caption, T.Muted));
        row.Children.Add(info);
        ChannelListPanel.Children.Add(row);
      }
    }

    void RenderImportSummary(UiImportSummary summary) {
      ImportSummaryBody.Children.Clear();
      if (summary == null) {
        ImportSummaryCard.Visibility = Visibility.Collapsed;
        return;
      }
      ImportSummaryCard.Visibility = Visibility.Visible;

      var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
      if (summary.EncryptedWithDpapi) {
        var dpapi = PaperStyles.Badge("DPAPI 本机加密 · 零明文落盘", T.SuccessTint, T.Success);
        DockPanel.SetDock(dpapi, Dock.Right);
        head.Children.Add(dpapi);
      }
      var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      var icon = Glyphs.Icon(summary.Success ? Glyphs.Check : Glyphs.Warning, 14, summary.Success ? T.Success : T.Danger);
      icon.Margin = new Thickness(0, 0, 6, 0);
      titleRow.Children.Add(icon);
      titleRow.Children.Add(PaperStyles.Strong(summary.Message ?? (summary.Success ? "导入成功" : "导入失败"), T.Body));
      head.Children.Add(titleRow);
      ImportSummaryBody.Children.Add(head);

      var metrics = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
      AddMetricChip(metrics, string.Format("通道：{0} 个", summary.ChannelCount));
      AddMetricChip(metrics, string.Format("翻译模型：{0}", string.IsNullOrEmpty(summary.TranslationModelSummary) ? "默认" : summary.TranslationModelSummary));
      AddMetricChip(metrics, string.Format("视觉模型：{0}", string.IsNullOrEmpty(summary.VisionModelSummary) ? "自动继承" : summary.VisionModelSummary));
      AddMetricChip(metrics, string.Format("术语：{0} 条（原词保留 {1} 条）", summary.GlossaryCount, summary.PreserveTermCount));
      ImportSummaryBody.Children.Add(metrics);

      if (summary.ChannelLines != null && summary.ChannelLines.Count > 0) {
        foreach (string line in summary.ChannelLines) {
          var rowText = PaperStyles.Text("•  " + line, T.Caption, T.InkSecondary);
          rowText.FontFamily = T.MonoFont;
          rowText.Margin = new Thickness(2, 2, 0, 2);
          ImportSummaryBody.Children.Add(rowText);
        }
      }

      if (summary.HasRedactedSecrets || (summary.Warnings != null && summary.Warnings.Count > 0)) {
        var warnList = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        if (summary.HasRedactedSecrets) {
          warnList.Children.Add(PaperStyles.Text("提示：检测到脱敏占位符 (<REDACTED>)，已有同名通道已保留原 DPAPI 密钥，新通道请在「通道与模型」补充 API Key。", T.Caption, T.Bronze, true));
        }
        if (summary.Warnings != null) {
          foreach (string w in summary.Warnings) {
            if (!string.IsNullOrWhiteSpace(w)) warnList.Children.Add(PaperStyles.Text("• " + w, T.Caption, T.Danger, true));
          }
        }
        ImportSummaryBody.Children.Add(warnList);
      }
    }

    static void AddMetricChip(Panel host, string text) {
      var chip = PaperStyles.Badge(text, T.Surface, T.InkSecondary);
      chip.BorderBrush = T.Line;
      chip.BorderThickness = new Thickness(1);
      chip.Margin = new Thickness(0, 0, 6, 6);
      host.Children.Add(chip);
    }

    void RenderGlossaryList() {
      GlossaryListPanel.Children.Clear();
      string q = (GlossarySearchBox.Text ?? "").Trim().ToLowerInvariant();
      int total = Model.Glossary.Count;
      int preserved = Model.Glossary.Count(delegate(UiGlossaryItem g) { return string.IsNullOrEmpty(g.V); });
      GlossaryCountText.Text = string.Format("共 {0} 条 · 其中 {1} 条原词保留", total, preserved);

      var filtered = Model.Glossary.Where(delegate(UiGlossaryItem g) {
        if (string.IsNullOrEmpty(q)) return true;
        return (g.K ?? "").ToLowerInvariant().Contains(q)
          || (g.V ?? "").ToLowerInvariant().Contains(q)
          || (g.Domain ?? "").ToLowerInvariant().Contains(q);
      }).ToList();

      if (filtered.Count == 0) {
        var empty = PaperStyles.Text(total == 0 ? "暂无术语条目。点击上方新增，或在译文卡片中一键「+ 存术语」。" : "未找到匹配的术语。", T.Meta, T.Muted, true);
        empty.Margin = new Thickness(16, 18, 16, 18);
        GlossaryListPanel.Children.Add(empty);
        return;
      }

      foreach (var item in filtered) {
        if (GlossaryListPanel.Children.Count > 0) GlossaryListPanel.Children.Add(PaperStyles.Hairline());
        var current = item;
        var row = new DockPanel { Margin = new Thickness(14, 9, 10, 9), LastChildFill = true };

        var delBtn = PaperStyles.IconButton(Glyphs.Trash, delegate {
          Model.Glossary.Remove(current);
          RenderGlossaryList();
        }, "删除此术语", 13);
        delBtn.Foreground = T.Muted;
        DockPanel.SetDock(delBtn, Dock.Right);
        row.Children.Add(delBtn);

        if (!string.IsNullOrWhiteSpace(current.Domain)) {
          var dom = PaperStyles.Badge(current.Domain, T.Sunken, T.Muted);
          dom.Margin = new Thickness(0, 0, 8, 0);
          DockPanel.SetDock(dom, Dock.Right);
          row.Children.Add(dom);
        }

        var pair = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        pair.Children.Add(PaperStyles.Strong(current.K, T.Body));
        if (string.IsNullOrEmpty(current.V)) {
          var keep = PaperStyles.Badge("保留原词 (v: \"\")", T.AccentTint, T.AccentText);
          keep.Margin = new Thickness(10, 0, 0, 0);
          pair.Children.Add(keep);
        } else {
          var arrow = PaperStyles.Text("  →  ", T.Meta, T.Muted);
          pair.Children.Add(arrow);
          pair.Children.Add(PaperStyles.Text(current.V, T.Body, T.InkSecondary));
        }
        row.Children.Add(pair);
        GlossaryListPanel.Children.Add(row);
      }
    }

    void OnPickImportFile() {
      var dlg = new OpenFileDialog {
        Title = "选择浏览器 Margin 导出的配置 JSON",
        Filter = "Margin 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*"
      };
      if (dlg.ShowDialog(Window) == true) {
        try {
          string json = File.ReadAllText(dlg.FileName, Encoding.UTF8);
          RunImportJson(json);
        } catch (Exception ex) {
          RenderImportSummary(new UiImportSummary { Success = false, Message = "读取文件失败：" + ex.Message });
        }
      }
    }

    void OnImportPastedJson() {
      string json = (PasteJsonBox.Text ?? "").Trim();
      if (string.IsNullOrEmpty(json)) {
        FooterStatus.Foreground = T.Danger;
        FooterStatus.Text = "请先粘贴 Margin 导出的 JSON 内容。";
        return;
      }
      RunImportJson(json);
    }

    void RunImportJson(string json) {
      if (ImportMarginJsonHandler == null) {
        RenderImportSummary(new UiImportSummary { Success = false, Message = "未连接到配置导入核心服务。" });
        return;
      }
      UiImportSummary summary = ImportMarginJsonHandler(json);
      Model.LastImport = summary;
      RenderImportSummary(summary);
      if (summary != null && summary.Success) {
        FooterStatus.Foreground = T.Success;
        FooterStatus.Text = "已成功导入 Margin 配置并同步加密存储。";
      }
    }

    void OnTestConnection() {
      var handler = TestConnectionHandler;
      if (handler == null) {
        TestStatusBadge.Visibility = Visibility.Visible;
        TestStatusText.Foreground = T.Muted;
        TestStatusText.Text = "测试服务未连接";
        return;
      }

      string channelId = Model != null ? Model.ActiveTranslationChannelId : "";
      string modelId = (ActiveModelBox.Text ?? "").Trim();
      int gen = ++TestProbeGeneration;

      if (TestConnectionButton != null) TestConnectionButton.IsEnabled = false;
      TestStatusBadge.Visibility = Visibility.Visible;
      TestStatusBadge.Background = T.Sunken;
      TestStatusText.Foreground = T.Muted;
      TestStatusText.Text = "正在探测…";

      Task.Run(delegate {
        ConnectionTestResult res = null;
        try {
          res = handler(channelId, modelId);
        } catch (Exception ex) {
          res = new ConnectionTestResult { Success = false, Message = "探测异常：" + ex.Message };
        }
        try {
          Window.Dispatcher.BeginInvoke(new Action(delegate {
            if (gen != TestProbeGeneration) return;
            if (TestConnectionButton != null) TestConnectionButton.IsEnabled = true;
            if (res != null && res.Success) {
              TestStatusBadge.Background = T.SuccessTint;
              TestStatusText.Foreground = T.Success;
              TestStatusText.Text = string.Format("✓ 连通正常 · {0}ms", res.LatencyMs);
            } else {
              TestStatusBadge.Background = T.DangerTint;
              TestStatusText.Foreground = T.Danger;
              TestStatusText.Text = res != null && !string.IsNullOrEmpty(res.Message) ? res.Message : "连接失败";
            }
          }));
        } catch { }
      });
    }

    void OnAddChannel() {
      string name = (NewChanNameBox.Text ?? "").Trim();
      string url = (NewChanUrlBox.Text ?? "").Trim();
      string model = (NewChanModelBox.Text ?? "").Trim();
      string rawKey = NewChanKeyBox.Password ?? "";
      string proto = Convert.ToString(NewChanProtoCombo.SelectedItem ?? "openai-chat");
      if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) {
        FooterStatus.Foreground = T.Danger;
        FooterStatus.Text = "请填写通道名称和 Base URL。";
        return;
      }
      string id = "custom-" + Guid.NewGuid().ToString("N").Substring(0, 8);
      Model.Channels.Add(new UiChannelItem {
        Id = id,
        Name = name,
        Protocol = proto,
        BaseUrl = url,
        Model = model,
        MaskedKey = MaskKey(rawKey),
        NewRawApiKey = rawKey,
        Enabled = true,
        SupportsVision = proto == "openai-chat" || proto == "anthropic-messages"
      });
      NewChanNameBox.Clear();
      NewChanUrlBox.Clear();
      NewChanModelBox.Clear();
      NewChanKeyBox.Clear();
      RefreshChannelControls();
      FooterStatus.Foreground = T.Success;
      FooterStatus.Text = "已添加通道（点击「保存设置」后 DPAPI 加密落盘）。";
    }

    void OnAddGlossaryTerm() {
      string k = (NewTermKBox.Text ?? "").Trim();
      string v = (NewTermVBox.Text ?? "").Trim();
      string domain = (NewTermDomainBox.Text ?? "").Trim();
      if (string.IsNullOrEmpty(k)) {
        FooterStatus.Foreground = T.Danger;
        FooterStatus.Text = "请填写原文术语 (k)。";
        return;
      }
      var existing = Model.Glossary.FirstOrDefault(delegate(UiGlossaryItem g) { return string.Equals(g.K, k, StringComparison.OrdinalIgnoreCase); });
      if (existing != null) {
        existing.V = v;
        existing.Domain = domain;
        existing.Enabled = true;
      } else {
        Model.Glossary.Insert(0, new UiGlossaryItem { K = k, V = v, Domain = domain, Enabled = true });
      }
      NewTermKBox.Clear();
      NewTermVBox.Clear();
      RenderGlossaryList();
      FooterStatus.Foreground = T.Success;
      FooterStatus.Text = string.IsNullOrEmpty(v) ? ("已添加原词保护术语：" + k) : ("已添加术语：" + k + " → " + v);
    }

    void CommitAndSave() {
      Model.TargetLanguage = TargetLanguagePicker.Value;
      Model.ThemeMode = ThemeCombo.SelectedIndex == 2 ? "dark" : (ThemeCombo.SelectedIndex == 1 ? "light" : "system");
      Model.ActiveTranslationModel = (ActiveModelBox.Text ?? "").Trim();
      Model.ActiveVisionModel = (VisionModelBox.Text ?? "").Trim();

      Model.GlobalSelectionEnabled = SelectionEnabledCheck.IsChecked == true;
      Model.SelectionToolbarAutoShow = AutoToolbarCheck.IsChecked == true;
      Model.InputTripleSpaceEnabled = TripleSpaceCheck.IsChecked == true;
      Model.SmartClipboardAutoTranslate = SmartClipboardCheck.IsChecked == true;

      Model.RegionHotkey = Convert.ToString(RegionHotkeyCombo.SelectedItem ?? "Alt+S");
      Model.DirectSelectionHotkey = Convert.ToString(DirectHotkeyCombo.SelectedItem ?? "Alt+D");
      Model.QuickWindowHotkey = Convert.ToString(QuickHotkeyCombo.SelectedItem ?? "Ctrl+Alt+T");
      Model.InputTranslateHotkey = Convert.ToString(InputHotkeyCombo.SelectedItem ?? "Alt+I");

      Model.BrowserAutoYield = BrowserYieldCheck.IsChecked == true;
      Model.SuppressTripleSpaceInSensitiveApps = SensitiveBlacklistCheck.IsChecked == true;
      Model.LaunchAtLoginSilentTray = LaunchAtLoginCheck.IsChecked == true;

      Model.TripleSpaceBlacklist = (BlacklistBox.Text ?? "")
        .Replace("\r", "")
        .Split('\n')
        .Select(delegate(string s) { return s.Trim(); })
        .Where(delegate(string s) { return s.Length > 0; })
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

      SaveWindowSize();
      var handler = SettingsSaved;
      if (handler != null) handler(Model);

      FooterStatus.Foreground = T.Success;
      FooterStatus.Text = "设置已保存并生效。";
    }

    public void SelectTab(int index) {
      if (Tabs != null && index >= 0 && index < Tabs.Items.Count) {
        Tabs.SelectedIndex = index;
      }
    }

    public void ShowStudio() {
      UiNative.ShowAnimated(Window, true);
      Window.UpdateLayout();
      UiNative.Present(Window, true);
    }

    public void CloseWindow() {
      SaveWindowSize();
      if (Preferences != null) Preferences.Flush();
      if (TargetLanguagePicker != null) TargetLanguagePicker.ClosePopup();
      UiNative.HideAnimated(Window, true);
    }

    void SaveWindowSize() {
      if (Preferences == null || Window.WindowState != WindowState.Normal) return;
      Preferences.Update("settings", Window.Width, Window.Height, 100);
    }

    public static List<UiChannelItem> FromContractChannels(IEnumerable<ChannelSummaryDto> channels) {
      var list = new List<UiChannelItem>();
      if (channels == null) return list;
      foreach (var c in channels) {
        if (c == null) continue;
        list.Add(new UiChannelItem {
          Id = c.Id,
          Name = c.Name,
          Protocol = c.Protocol,
          BaseUrl = c.BaseUrl,
          Model = c.Model,
          MaskedKey = c.MaskedKey,
          Enabled = c.Enabled,
          SupportsVision = c.SupportsVision
        });
      }
      return list;
    }

    public static List<UiGlossaryItem> FromContractGlossary(IEnumerable<GlossaryTermDto> terms) {
      var list = new List<UiGlossaryItem>();
      if (terms == null) return list;
      foreach (var g in terms) {
        if (g == null) continue;
        list.Add(new UiGlossaryItem {
          K = g.K ?? "",
          V = g.V ?? "",
          Domain = g.Domain ?? "",
          Enabled = g.Enabled,
          CaseSensitive = g.CaseSensitive
        });
      }
      return list;
    }

    public static List<GlossaryTermDto> ToContractGlossary(IEnumerable<UiGlossaryItem> items) {
      var list = new List<GlossaryTermDto>();
      if (items == null) return list;
      foreach (var g in items) {
        if (g == null || string.IsNullOrWhiteSpace(g.K)) continue;
        list.Add(new GlossaryTermDto {
          K = g.K.Trim(),
          V = g.V ?? "",
          Domain = g.Domain ?? "",
          Enabled = g.Enabled,
          CaseSensitive = g.CaseSensitive
        });
      }
      return list;
    }

    public static string MaskKey(string raw) {
      if (string.IsNullOrWhiteSpace(raw)) return "无需 API Key";
      string s = raw.Trim();
      if (s.Length <= 8) return "••••" + s.Substring(Math.Max(0, s.Length - 2));
      return s.Substring(0, 3) + "••••" + s.Substring(s.Length - 4);
    }
  }
}
