using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MarginDesktop.Contracts;
using Drawing = System.Drawing;
using T = MarginDesktop.UI.PaperTheme;

namespace MarginDesktop.UI {
  public sealed class GlossarySaveRequestEventArgs : EventArgs {
    public readonly string SourceTerm;
    public readonly string TargetTerm;
    public readonly string Domain;

    public GlossarySaveRequestEventArgs(string sourceTerm, string targetTerm, string domain) {
      SourceTerm = sourceTerm ?? "";
      TargetTerm = targetTerm ?? "";
      Domain = domain ?? "";
    }

    public GlossaryTermDto ToGlossaryTermDto() {
      return new GlossaryTermDto {
        K = SourceTerm,
        V = TargetTerm,
        Domain = Domain,
        Enabled = true,
        CaseSensitive = false
      };
    }
  }

  public sealed class CardTranslateRequestEventArgs : EventArgs {
    public readonly string RunId;
    public readonly string SourceText;
    public readonly byte[] ImagePng;
    public readonly string Action;
    public readonly string TargetLanguage;
    public readonly bool UseVision;

    public CardTranslateRequestEventArgs(string runId, string sourceText, byte[] imagePng, string action, string targetLanguage, bool useVision) {
      RunId = runId;
      SourceText = sourceText ?? "";
      ImagePng = imagePng;
      Action = action ?? "translate";
      TargetLanguage = targetLanguage ?? "auto";
      UseVision = useVision;
    }

    public TranslationRequestDto ToTranslationRequestDto(TranslationScene scene) {
      TranslationActionKind kind = UseVision ? TranslationActionKind.VisionRefine
        : (Action == "explain" ? TranslationActionKind.Explain
        : (Action == "summarize" ? TranslationActionKind.Summarize : TranslationActionKind.Translate));
      return new TranslationRequestDto {
        RequestId = RunId,
        Scene = UseVision ? TranslationScene.Image : scene,
        Action = kind,
        SourceText = SourceText,
        ImagePng = UseVision ? ImagePng : null,
        SourceLang = "auto",
        TargetLang = string.IsNullOrWhiteSpace(TargetLanguage) ? "auto" : TargetLanguage,
        PreferStream = true,
        BypassCache = false
      };
    }
  }

  // Compact Quiet Paper translation card anchored next to a screen-region Rect or cursor.
  // Features:
  // - Right-edge / bottom-edge anchoring avoiding selection overlap
  // - Streaming text -> safe Markdown rendering
  // - Collapsible source + inline cropped image thumbnail preview
  // - "+ 存术语" inline popover (supports empty target "" for original-word preservation)
  // - "视觉精翻" pill button for 1-click Multimodal Vision re-translation on in-memory PNG
  // - Pin, Opacity (20%-100%), Copy, Stop, Retry, 4-edge & 4-corner smooth resize, Esc dismiss
  public sealed class ResultCardWindow {
    public const double Gutter = 10;

    public readonly Window Window;
    public event EventHandler<CardTranslateRequestEventArgs> TranslateRequested;
    public event EventHandler<string> CancelRequested;
    public event EventHandler<GlossarySaveRequestEventArgs> GlossarySaved;
    public event EventHandler SettingsRequested;

    readonly ResourceDictionary Resources;
    readonly WindowPreferences Preferences;
    readonly StringBuilder Buffer = new StringBuilder();
    readonly DispatcherTimer RenderTimer;
    readonly DispatcherTimer CopyTimer;
    readonly DispatcherTimer ToastTimer;

    // Header controls
    ContentControl ActionIcon;
    TextBlock TitleText;
    Border SourceModeBadge;
    TextBlock SourceModeBadgeText;
    LanguagePicker Language;
    Button PinButton;
    OpacityControl Transparency;

    // Collapsible source controls
    Button SourceToggle;
    TextBlock SourceLabel;
    TextBlock SourceSummary;
    ContentControl SourceChevron;
    Border SourceBox;
    Image SourceThumb;
    Border SourceThumbWrap;
    TextBox SourceTextBox;

    // Reading surface
    ScrollViewer Scroller;
    RichTextBox ResultBox;
    FrameworkElement EmptyHost;
    FrameworkElement Skeleton;
    Border ErrorBlock;
    TextBlock ErrorText;
    TextBlock EmptyText;
    Border PartialAlert;
    TextBlock PartialAlertText;
    Run StreamingRun;

    // Footer & Margin feature controls
    Button RouteButton;
    TextBlock RouteText;
    Ellipse StatusDot;
    TextBlock StatusText;
    Button VisionRefineButton;
    Button SaveTermButton;
    Button StopButton;
    Button RetryButton;
    Button CopyButton;

    // Inline "+ 存术语" popover
    Popup GlossaryPopup;
    TextBox TermSourceBox;
    TextBox TermTargetBox;
    TextBox TermDomainBox;
    TextBlock TermHintText;

    // State
    string CurrentRunId;
    string CurrentAction = "translate";
    string CurrentSourceText = "";
    byte[] CurrentImagePng;
    bool CurrentIsVisionRun;
    string RunLanguage;
    bool Busy;
    string Outcome;
    bool Pinned;
    bool Moved;
    bool Resized;
    bool HasPosition;
    bool SourceExpanded;
    bool SkeletonRunning;
    bool DotRunning;
    string CopyStateKey;
    double FontSizeSetting = 14.5;

    public bool IsVisible { get { return Window.IsVisible; } }
    public string ActiveRunId { get { return CurrentRunId; } }
    public string CurrentAnswer { get { return Buffer.ToString(); } }
    public bool IsGlossaryPopupOpen { get { return GlossaryPopup != null && GlossaryPopup.IsOpen; } }

    public ResultCardWindow(WindowPreferences preferences) {
      Preferences = preferences;
      Resources = PaperStyles.Resources();
      Window = PaperStyles.CreateWindowBase(496, 368, false, false);
      Window.Title = "Margin Desktop · 译文卡片";
      Window.MinWidth = 360;
      Window.MinHeight = 230;
      Window.ResizeMode = ResizeMode.CanResize;
      PaperStyles.Prepare(Window, Resources);

      BuildLayout();
      BuildGlossaryPopover();

      if (Preferences != null) {
        var saved = Preferences.Get("result");
        if (saved != null) {
          Window.Width = Math.Max(Window.MinWidth, saved.Width);
          Window.Height = Math.Max(Window.MinHeight, saved.Height);
          Transparency.SetPercent(saved.Opacity);
          Resized = true;
        }
      }

      Transparency.Changed += delegate { SavePrefs(); };
      Window.SizeChanged += delegate { if (Resized && Window.IsVisible) SavePrefs(); };
      UiNative.EnableResize(Window, Gutter, delegate {
        Resized = true;
        Window.Dispatcher.BeginInvoke(new Action(SavePrefs));
      });

      Window.PreviewKeyDown += OnPreviewKeyDown;
      Window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
        e.Cancel = true;
        CloseCard();
      };

      RenderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
      RenderTimer.Tick += delegate { RenderTimer.Stop(); Paint(false); };

      CopyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
      CopyTimer.Tick += delegate { CopyTimer.Stop(); SetCopied(false); };

      ToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
      ToastTimer.Tick += delegate { ToastTimer.Stop(); UpdateUiState(); };

      ResetDocument();
      UpdateUiState();
    }

    void BuildLayout() {
      var root = new DockPanel { LastChildFill = true };

      // 1. Header
      var header = new DockPanel { Height = 44, Margin = new Thickness(14, 0, 8, 0), LastChildFill = true, Background = Brushes.Transparent };
      var windowControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      PinButton = PaperStyles.IconButton(Glyphs.Pin, TogglePin, "固定在最前", 14);
      Transparency = new OpacityControl(Window, Resources);
      var minimize = PaperStyles.IconButton(Glyphs.Minimize, delegate { Window.WindowState = WindowState.Minimized; }, "最小化", 10);
      var close = PaperStyles.IconButton(Glyphs.Close, CloseCard, "关闭 · Esc", 10);
      windowControls.Children.Add(PinButton);
      windowControls.Children.Add(Transparency.Button);
      windowControls.Children.Add(new Border { Width = 6 });
      windowControls.Children.Add(minimize);
      windowControls.Children.Add(close);
      DockPanel.SetDock(windowControls, Dock.Right);
      header.Children.Add(windowControls);

      var caption = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      var rule = PaperStyles.MarginAccentRule(16);
      rule.Margin = new Thickness(0, 0, 9, 0);
      caption.Children.Add(rule);

      ActionIcon = new ContentControl {
        Content = Glyphs.Icon(Glyphs.Translate, 14, T.InkSecondary),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 6, 0),
        Focusable = false,
        IsTabStop = false
      };
      caption.Children.Add(ActionIcon);

      TitleText = PaperStyles.Strong("翻译", T.Title);
      caption.Children.Add(TitleText);

      SourceModeBadgeText = new TextBlock { FontSize = 10.5, Foreground = T.Bronze, FontFamily = T.StrongFont, FontWeight = FontWeights.Medium };
      SourceModeBadge = new Border {
        Background = T.BronzeTint,
        CornerRadius = new CornerRadius(9),
        Padding = new Thickness(6, 1.5, 6, 1.5),
        Margin = new Thickness(8, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = SourceModeBadgeText,
        Visibility = Visibility.Collapsed
      };
      caption.Children.Add(SourceModeBadge);

      Language = new LanguagePicker("自动中英互译", Resources);
      Language.UsePaper(true, "译为");
      Language.Margin = new Thickness(6, 0, 0, 0);
      Language.ValueChanged += delegate { UpdateUiState(); };
      caption.Children.Add(Language);

      header.Children.Add(caption);
      header.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
        if (e.ChangedButton == MouseButton.Left) {
          Moved = true;
          try { Window.DragMove(); } catch { }
          UiNative.KeepOnScreen(Window);
        }
      };
      DockPanel.SetDock(header, Dock.Top);
      root.Children.Add(header);

      // 2. Collapsible source summary row
      var summary = new Grid();
      summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      summary.ColumnDefinitions.Add(new ColumnDefinition());
      summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      SourceLabel = PaperStyles.Text("原文", T.Meta, T.Muted);
      SourceLabel.Margin = new Thickness(0, 0, 8, 0);
      summary.Children.Add(SourceLabel);
      SourceSummary = PaperStyles.Text("", T.Meta, T.Muted);
      Grid.SetColumn(SourceSummary, 1);
      summary.Children.Add(SourceSummary);
      SourceChevron = new ContentControl {
        Content = Glyphs.Icon(Glyphs.Down, 10, T.Muted),
        Margin = new Thickness(8, 1, 0, 0),
        Focusable = false,
        IsHitTestVisible = false
      };
      Grid.SetColumn(SourceChevron, 2);
      summary.Children.Add(SourceChevron);

      SourceToggle = PaperStyles.Plain(summary, ToggleSource, "展开 / 收起原文");
      SourceToggle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
      SourceToggle.Padding = new Thickness(8, 0, 10, 0);
      SourceToggle.Height = 28;
      SourceToggle.Margin = new Thickness(12, 0, 12, 2);
      DockPanel.SetDock(SourceToggle, Dock.Top);
      root.Children.Add(SourceToggle);

      // 3. Footer (two-tier safe layout: pill actions + route/status)
      var footerContainer = new StackPanel();
      footerContainer.Children.Add(PaperStyles.Hairline());

      var footer = new DockPanel { Height = 44, Margin = new Thickness(12, 0, 10, 2), LastChildFill = true };
      var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

      VisionRefineButton = PaperStyles.PillAccent(Glyphs.Vision, "视觉精翻", OnVisionRefineClicked, "使用多模态视觉大模型对原截图直接精翻（无需重新框选）");
      VisionRefineButton.Margin = new Thickness(0, 0, 6, 0);
      VisionRefineButton.Visibility = Visibility.Collapsed;
      actions.Children.Add(VisionRefineButton);

      SaveTermButton = PaperStyles.PillSubtle(Glyphs.Glossary, "+ 存术语", ToggleGlossaryPopover, "保存术语映射（译法留空则保留英文原词）");
      SaveTermButton.Margin = new Thickness(0, 0, 4, 0);
      actions.Children.Add(SaveTermButton);

      StopButton = PaperStyles.Plain(PaperStyles.Label(Glyphs.Stop, "停止", 10), StopRun, "停止生成");
      RetryButton = PaperStyles.TextButton(Glyphs.Retry, "重试", RetryCurrent, "重新生成");
      CopyButton = PaperStyles.TextButton(Glyphs.Copy, "复制", CopyAnswer, "复制译文");
      actions.Children.Add(StopButton);
      actions.Children.Add(RetryButton);
      actions.Children.Add(CopyButton);

      DockPanel.SetDock(actions, Dock.Right);
      footer.Children.Add(actions);

      RouteText = PaperStyles.Text("Google Free", T.Caption, T.Muted);
      RouteText.MaxWidth = 140;
      RouteButton = PaperStyles.Plain(RouteText, delegate {
        var handler = SettingsRequested;
        if (handler != null) handler(this, EventArgs.Empty);
      }, "查看通道 / 打开 Margin Studio");
      RouteButton.Padding = new Thickness(6, 0, 6, 0);
      DockPanel.SetDock(RouteButton, Dock.Left);
      footer.Children.Add(RouteButton);

      StatusDot = new Ellipse { Width = 6, Height = 6, Fill = T.Accent, Margin = new Thickness(2, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
      StatusText = PaperStyles.Text("", T.Caption, T.Muted);
      var statusRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
      statusRow.Children.Add(StatusDot);
      statusRow.Children.Add(StatusText);
      footer.Children.Add(statusRow);

      footerContainer.Children.Add(footer);
      DockPanel.SetDock(footerContainer, Dock.Bottom);
      root.Children.Add(footerContainer);

      // 4. Main Reading Surface
      var flow = new StackPanel { Margin = new Thickness(18, 6, 18, 12) };

      // Collapsible source box (optional image thumbnail + OCR / selected text)
      var sourceStack = new StackPanel();
      SourceThumb = new Image { MaxHeight = 96, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
      RenderOptions.SetBitmapScalingMode(SourceThumb, BitmapScalingMode.HighQuality);
      SourceThumbWrap = new Border {
        CornerRadius = new CornerRadius(6),
        BorderBrush = T.Line,
        BorderThickness = new Thickness(1),
        Background = T.Surface,
        Padding = new Thickness(3),
        Margin = new Thickness(0, 0, 0, 8),
        HorizontalAlignment = HorizontalAlignment.Left,
        Child = SourceThumb,
        Visibility = Visibility.Collapsed
      };
      sourceStack.Children.Add(SourceThumbWrap);

      SourceTextBox = new TextBox {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Foreground = T.InkSecondary,
        FontSize = T.Body,
        Padding = new Thickness(0)
      };
      TextBlock.SetLineHeight(SourceTextBox, 20);
      TextBlock.SetLineStackingStrategy(SourceTextBox, LineStackingStrategy.BlockLineHeight);
      sourceStack.Children.Add(SourceTextBox);

      SourceBox = new Border {
        Background = T.Sunken,
        BorderBrush = T.Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 10, 12, 10),
        Margin = new Thickness(0, 0, 0, 12),
        Child = sourceStack,
        Visibility = Visibility.Collapsed
      };
      flow.Children.Add(SourceBox);

      ResultBox = new RichTextBox {
        IsReadOnly = true,
        IsDocumentEnabled = false,
        IsUndoEnabled = false,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Foreground = T.Ink,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Padding = new Thickness(0),
        Margin = new Thickness(-4, 0, -4, 0)
      };
      TextOptions.SetTextFormattingMode(ResultBox, T.ReadingFormatting);

      var resultHost = new Grid { MinHeight = 36 };
      resultHost.Children.Add(ResultBox);
      resultHost.Children.Add(BuildEmptyState());
      flow.Children.Add(resultHost);

      PartialAlert = PaperStyles.MakeAlert(out PartialAlertText);
      PartialAlert.Margin = new Thickness(0, 12, 0, 0);
      flow.Children.Add(PartialAlert);

      Scroller = new ScrollViewer {
        Content = flow,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false,
        CanContentScroll = false
      };
      root.Children.Add(Scroller);
      PaperStyles.ForwardWheel(ResultBox, Scroller);
      PaperStyles.ForwardWheel(SourceTextBox, Scroller);

      Window.Content = PaperStyles.Shell(root, 12, Gutter, false);
    }

    FrameworkElement BuildEmptyState() {
      var host = new Grid { VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
      var bars = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
      foreach (double share in new double[] { 0.98, 0.86, 0.60 }) {
        var bar = new Border {
          Height = 10,
          CornerRadius = new CornerRadius(5),
          Background = T.Skeleton,
          Margin = new Thickness(0, 0, 0, 12),
          HorizontalAlignment = HorizontalAlignment.Left
        };
        double ratio = share;
        host.SizeChanged += delegate { bar.Width = Math.Max(48, host.ActualWidth * ratio); };
        bars.Children.Add(bar);
      }
      Skeleton = bars;
      host.Children.Add(bars);

      ErrorBlock = PaperStyles.MakeAlert(out ErrorText);
      ErrorBlock.Margin = new Thickness(0, 2, 0, 0);
      host.Children.Add(ErrorBlock);

      EmptyText = new TextBlock { FontSize = T.Body, Foreground = T.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
      host.Children.Add(EmptyText);

      EmptyHost = host;
      return host;
    }

    void BuildGlossaryPopover() {
      var panel = new StackPanel { Width = 296 };
      panel.Resources.MergedDictionaries.Add(Resources);

      var headerRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
      var closePop = PaperStyles.IconButton(Glyphs.Close, delegate { GlossaryPopup.IsOpen = false; }, "关闭", 10);
      closePop.Width = 24;
      closePop.Height = 24;
      DockPanel.SetDock(closePop, Dock.Right);
      headerRow.Children.Add(closePop);

      var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      var mark = PaperStyles.MarginAccentRule(13);
      mark.Margin = new Thickness(0, 0, 7, 0);
      titleRow.Children.Add(mark);
      titleRow.Children.Add(PaperStyles.Strong("存入 Margin 术语表", 13));
      headerRow.Children.Add(titleRow);
      panel.Children.Add(headerRow);

      panel.Children.Add(PaperStyles.Text("原文术语 (k)", T.Caption, T.Muted));
      TermSourceBox = new TextBox { Margin = new Thickness(0, 4, 0, 8), MinHeight = 30, Padding = new Thickness(8, 5, 8, 5), FontSize = 12.5 };
      panel.Children.Add(TermSourceBox);

      panel.Children.Add(PaperStyles.Text("目标译法 (v · 留空 \"\" 即保留英文原词)", T.Caption, T.Muted));
      TermTargetBox = new TextBox { Margin = new Thickness(0, 4, 0, 8), MinHeight = 30, Padding = new Thickness(8, 5, 8, 5), FontSize = 12.5 };
      panel.Children.Add(TermTargetBox);

      panel.Children.Add(PaperStyles.Text("限定域名/应用（可选，留空=全局生效）", T.Caption, T.Muted));
      TermDomainBox = new TextBox { Margin = new Thickness(0, 4, 0, 8), MinHeight = 28, Padding = new Thickness(8, 4, 8, 4), FontSize = 12 };
      TermDomainBox.ToolTip = "留空对所有应用与站点生效；填写域名或进程名则仅在匹配上下文生效";
      panel.Children.Add(TermDomainBox);

      TermHintText = PaperStyles.Text("留空目标译法将自动套用 Margin「保留原词」保护规则。", T.Caption, T.Muted, true);
      TermHintText.Margin = new Thickness(0, 0, 0, 10);
      panel.Children.Add(TermHintText);

      var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
      var cancelBtn = PaperStyles.Outline("取消", delegate { GlossaryPopup.IsOpen = false; }, "取消");
      cancelBtn.Height = 28;
      cancelBtn.Padding = new Thickness(12, 0, 12, 0);
      cancelBtn.FontSize = 12;
      var saveBtn = PaperStyles.Primary("保存术语", CommitGlossaryTerm, "保存到 Margin 术语表");
      saveBtn.Height = 28;
      saveBtn.Padding = new Thickness(12, 0, 12, 0);
      saveBtn.FontSize = 12;
      saveBtn.Margin = new Thickness(8, 0, 0, 0);
      btnRow.Children.Add(cancelBtn);
      btnRow.Children.Add(saveBtn);
      panel.Children.Add(btnRow);

      var face = new Border { Padding = new Thickness(14, 12, 14, 12), Child = panel };
      var shell = PaperStyles.Shell(face, 10, 10, true);
      shell.Face.Background = T.Overlay;

      GlossaryPopup = new Popup {
        PlacementTarget = SaveTermButton,
        Placement = PlacementMode.Top,
        HorizontalOffset = -140,
        VerticalOffset = -4,
        AllowsTransparency = true,
        StaysOpen = false,
        PopupAnimation = SystemParameters.ClientAreaAnimation ? PopupAnimation.Fade : PopupAnimation.None,
        Child = shell
      };
      panel.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
        if (e.Key == Key.Escape) { GlossaryPopup.IsOpen = false; SaveTermButton.Focus(); e.Handled = true; }
        else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { CommitGlossaryTerm(); e.Handled = true; }
      };
    }

    void ToggleGlossaryPopover() {
      if (GlossaryPopup.IsOpen) {
        GlossaryPopup.IsOpen = false;
        return;
      }
      string candidate = ExtractCandidateTerm();
      TermSourceBox.Text = candidate;
      TermTargetBox.Text = "";
      TermDomainBox.Text = "";
      TermHintText.Foreground = T.Muted;
      TermHintText.Text = "目标译法留空将保留英文原词；域名/应用留空则全局生效。";
      GlossaryPopup.IsOpen = true;
      TermSourceBox.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate {
        if (GlossaryPopup.IsOpen) {
          TermSourceBox.Focus();
          TermSourceBox.SelectAll();
        }
      }));
    }

    string ExtractCandidateTerm() {
      string selected = "";
      try {
        if (!string.IsNullOrWhiteSpace(SourceTextBox.SelectedText)) selected = SourceTextBox.SelectedText.Trim();
        else if (ResultBox.Selection != null && !ResultBox.Selection.IsEmpty) selected = ResultBox.Selection.Text.Trim();
      } catch { }
      if (!string.IsNullOrEmpty(selected) && selected.Length <= 64) return selected;
      string clean = Regex.Replace(CurrentSourceText ?? "", @"\s+", " ").Trim();
      if (clean.Length <= 36) return clean;
      // Pick first English/technical token if present
      var m = Regex.Match(clean, @"[A-Za-z][A-Za-z0-9_\-\.]{2,32}");
      return m.Success ? m.Value : clean.Substring(0, Math.Min(24, clean.Length));
    }

    void CommitGlossaryTerm() {
      string k = (TermSourceBox.Text ?? "").Trim();
      string v = (TermTargetBox.Text ?? "").Trim();
      string domain = (TermDomainBox.Text ?? "").Trim();
      if (string.IsNullOrEmpty(k)) {
        TermHintText.Foreground = T.Danger;
        TermHintText.Text = "请填写原文术语 (k)。";
        TermSourceBox.Focus();
        return;
      }
      GlossaryPopup.IsOpen = false;
      var handler = GlossarySaved;
      if (handler != null) handler(this, new GlossarySaveRequestEventArgs(k, v, domain));

      StatusText.Foreground = T.Success;
      StatusText.Text = string.IsNullOrEmpty(v)
        ? string.Format("已存术语：{0}（保留原词）", k)
        : string.Format("已存术语：{0} → {1}", k, v);
      StatusText.Visibility = Visibility.Visible;
      ToastTimer.Stop();
      ToastTimer.Start();
    }

    public void OpenGlossaryPopoverForDemo(string sourceTerm, string targetTerm, string domain) {
      TermSourceBox.Text = sourceTerm ?? "";
      TermTargetBox.Text = targetTerm ?? "";
      TermDomainBox.Text = domain ?? "ai";
      GlossaryPopup.IsOpen = true;
    }

    public void ConfigureDefaults(string defaultTargetLanguage, string routeLabel, double fontSize) {
      if (!string.IsNullOrWhiteSpace(defaultTargetLanguage) && !Busy) {
        Language.SetValue(defaultTargetLanguage);
      }
      if (!string.IsNullOrWhiteSpace(routeLabel)) RouteText.Text = routeLabel;
      if (fontSize >= 11 && fontSize <= 24) FontSizeSetting = fontSize;
    }

    public void BeginRunForRegion(string runId, PhysicalRect physicalRect, byte[] imagePng, string ocrText, string targetLanguage, string statusHint, bool isVisionRun) {
      var rect = new Drawing.Rectangle(physicalRect.Left, physicalRect.Top, Math.Max(1, physicalRect.Width), Math.Max(1, physicalRect.Height));
      BeginRunForRegion(runId, rect, imagePng, ocrText, targetLanguage, statusHint, isVisionRun);
    }

    public void BeginRunForPoint(string runId, PhysicalPoint pt, string sourceText, TranslationActionKind action, string targetLanguage, string statusHint) {
      string act = action == TranslationActionKind.Explain ? "explain" : (action == TranslationActionKind.Summarize ? "summarize" : "translate");
      BeginRunForPoint(runId, pt.X, pt.Y, sourceText, act, targetLanguage, statusHint);
    }

    public void BeginRunForRegion(string runId, Drawing.Rectangle physicalRect, byte[] imagePng, string ocrText, string targetLanguage, string statusHint, bool isVisionRun) {
      PrepareRun(runId, ocrText, imagePng, "translate", targetLanguage, statusHint, isVisionRun, true);
      ShowAnchoredToRect(physicalRect);
    }

    public void BeginRunForPoint(string runId, int physicalX, int physicalY, string sourceText, string action, string targetLanguage, string statusHint) {
      PrepareRun(runId, sourceText, null, action, targetLanguage, statusHint, false, false);
      ShowAnchoredToPoint(physicalX, physicalY);
    }

    public void BeginRunWithImageAtPoint(string runId, int physicalX, int physicalY, byte[] imagePng, string ocrText, string targetLanguage, string statusHint, bool isVisionRun) {
      PrepareRun(runId, ocrText, imagePng, "translate", targetLanguage, statusHint, isVisionRun, true);
      ShowAnchoredToPoint(physicalX, physicalY);
    }

    void PrepareRun(string runId, string sourceText, byte[] imagePng, string action, string targetLanguage, string statusHint, bool isVisionRun, bool fromImage) {
      RenderTimer.Stop();
      GlossaryPopup.IsOpen = false;
      CurrentRunId = runId;
      CurrentAction = string.IsNullOrWhiteSpace(action) ? "translate" : action;
      CurrentSourceText = sourceText ?? "";
      CurrentImagePng = imagePng;
      CurrentIsVisionRun = isVisionRun;
      Busy = true;
      Outcome = null;
      Buffer.Clear();
      ResetDocument();

      if (!string.IsNullOrWhiteSpace(targetLanguage)) Language.SetValue(targetLanguage);
      Language.AutoLabel = CurrentAction == "translate" ? "自动中英互译" : "默认语言";
      RunLanguage = Language.Value;

      ActionIcon.Content = Glyphs.Icon(isVisionRun ? Glyphs.Vision : (fromImage ? Glyphs.Camera : Glyphs.ActionGlyph(CurrentAction)), 14, isVisionRun ? T.AccentText : T.InkSecondary);
      TitleText.Text = isVisionRun ? "视觉精翻" : (fromImage ? "框选直译" : (CurrentAction == "explain" ? "解释" : CurrentAction == "summarize" ? "总结" : "翻译"));

      if (fromImage) {
        SourceModeBadgeText.Text = isVisionRun ? "Vision LLM" : (string.IsNullOrWhiteSpace(statusHint) ? "OCR" : statusHint);
        SourceModeBadge.Visibility = Visibility.Visible;
      } else {
        SourceModeBadge.Visibility = Visibility.Collapsed;
      }

      SetSourceDisplay(CurrentSourceText, CurrentImagePng);
      StatusText.Text = string.IsNullOrWhiteSpace(statusHint) ? "正在连接…" : statusHint;
      UpdateUiState();
    }

    public void UpdateOcrSourceText(string runId, string ocrText, string statusHint) {
      if (CurrentRunId != runId) return;
      CurrentSourceText = ocrText ?? "";
      SetSourceDisplay(CurrentSourceText, CurrentImagePng);
      if (!string.IsNullOrWhiteSpace(statusHint)) StatusText.Text = statusHint;
      UpdateUiState();
    }

    void SetSourceDisplay(string text, byte[] png) {
      SourceTextBox.Text = text ?? "";
      string compact = Regex.Replace(text ?? "", @"\s+", " ").Trim();
      if (compact.Length > 160) compact = compact.Substring(0, 160) + "…";
      SourceSummary.Text = compact.Length > 0 ? compact : (png != null && png.Length > 0 ? "[屏幕截图区域]" : "");
      SourceLabel.Text = SourceExpanded ? "收起原文" : (png != null && png.Length > 0 ? "截图原文" : "原文");

      if (png != null && png.Length > 0) {
        BitmapImage bmp = DecodePng(png);
        if (bmp != null) {
          SourceThumb.Source = bmp;
          SourceThumbWrap.Visibility = Visibility.Visible;
        } else {
          SourceThumbWrap.Visibility = Visibility.Collapsed;
        }
      } else {
        SourceThumb.Source = null;
        SourceThumbWrap.Visibility = Visibility.Collapsed;
      }
    }

    public void OnRouteStarted(string runId, string routeDisplay, string statusHint) {
      if (CurrentRunId != runId) return;
      if (!string.IsNullOrWhiteSpace(routeDisplay)) RouteText.Text = routeDisplay;
      StatusText.Text = string.IsNullOrWhiteSpace(statusHint) ? "正在流式译写…" : statusHint;
      UpdateUiState();
    }

    public void SetStreamingSnapshot(string runId, string textSoFar, string routeDisplay) {
      if (CurrentRunId != runId) return;
      if (!string.IsNullOrWhiteSpace(routeDisplay)) RouteText.Text = routeDisplay;
      Buffer.Clear();
      if (!string.IsNullOrEmpty(textSoFar)) Buffer.Append(textSoFar);
      if (!RenderTimer.IsEnabled) RenderTimer.Start();
    }

    public void ApplyStreamProgress(TranslationStreamProgressEventArgs e) {
      if (e == null || CurrentRunId != e.RequestId) return;
      if (!string.IsNullOrEmpty(e.TextSoFar)) {
        SetStreamingSnapshot(e.RequestId, e.TextSoFar, e.RouteLabel);
      } else if (!string.IsNullOrEmpty(e.Delta)) {
        if (!string.IsNullOrWhiteSpace(e.RouteLabel)) RouteText.Text = e.RouteLabel;
        AppendDelta(e.RequestId, e.Delta);
      }
    }

    public void ApplyCompletedResult(TranslationResultDto result) {
      if (result == null || CurrentRunId != result.RequestId) return;
      string route = FormatRouteLabel(result.Diagnostic);
      if (result.Ok) {
        CompleteRun(result.RequestId, result.TranslatedText, route, "已完成");
      } else if (result.ErrorKind == TranslationErrorKind.Cancelled) {
        StopRun();
      } else {
        FailRun(result.RequestId, string.IsNullOrWhiteSpace(result.ErrorMessage) ? "翻译请求失败" : result.ErrorMessage);
      }
    }

    static string FormatRouteLabel(TranslationDiagnosticDto diag) {
      if (diag == null) return "";
      if (!string.IsNullOrWhiteSpace(diag.ProviderName) && !string.IsNullOrWhiteSpace(diag.Model)) {
        return diag.ProviderName + " · " + diag.Model;
      }
      return !string.IsNullOrWhiteSpace(diag.Model) ? diag.Model : (diag.ProviderName ?? "");
    }

    public void AppendDelta(string runId, string deltaText) {
      if (CurrentRunId != runId || string.IsNullOrEmpty(deltaText)) return;
      Buffer.Append(deltaText);
      if (!RenderTimer.IsEnabled) RenderTimer.Start();
    }

    public void ScrollToTop() {
      if (Scroller != null) Scroller.ScrollToTop();
    }

    public void UpdateOcrBadge(string badgeText) {
      if (!string.IsNullOrWhiteSpace(badgeText)) {
        SourceModeBadgeText.Text = badgeText;
        SourceModeBadge.Visibility = Visibility.Visible;
      }
    }

    public void CompleteRun(string runId, string finalText, string routeDisplay, string statusHint) {
      if (CurrentRunId != runId) return;
      RenderTimer.Stop();
      Busy = false;
      Outcome = "done";
      if (!string.IsNullOrEmpty(finalText)) {
        Buffer.Clear();
        Buffer.Append(finalText);
      }
      if (!string.IsNullOrWhiteSpace(routeDisplay)) RouteText.Text = routeDisplay;
      Paint(true);
      StatusText.Text = string.IsNullOrWhiteSpace(statusHint) ? "已完成" : statusHint;
      UpdateUiState();
    }

    public void FailRun(string runId, string errorMessage) {
      if (CurrentRunId != runId) return;
      RenderTimer.Stop();
      Busy = false;
      Outcome = "failed";
      Paint(true);
      StatusText.Text = string.IsNullOrWhiteSpace(errorMessage) ? "翻译请求失败，请检查模型或网络。" : errorMessage;
      UpdateUiState();
    }

    void OnVisionRefineClicked() {
      if (CurrentImagePng == null || CurrentImagePng.Length == 0) return;
      TriggerNewRequest(true);
    }

    void RetryCurrent() {
      TriggerNewRequest(CurrentIsVisionRun);
    }

    void TriggerNewRequest(bool useVision) {
      if (!useVision && string.IsNullOrWhiteSpace(CurrentSourceText) && (CurrentImagePng == null || CurrentImagePng.Length == 0)) return;
      StopRunSilent();
      string nextId = Guid.NewGuid().ToString("N");
      CurrentRunId = nextId;
      CurrentIsVisionRun = useVision;
      Busy = true;
      Outcome = null;
      RunLanguage = Language.Value;
      Buffer.Clear();
      ResetDocument();

      if (useVision) {
        ActionIcon.Content = Glyphs.Icon(Glyphs.Vision, 14, T.AccentText);
        TitleText.Text = "视觉精翻";
        SourceModeBadgeText.Text = "Vision LLM";
        SourceModeBadge.Visibility = Visibility.Visible;
        StatusText.Text = "正在调用多模态视觉模型精翻…";
      } else {
        StatusText.Text = "正在重新生成…";
      }
      UpdateUiState();

      var handler = TranslateRequested;
      if (handler != null) {
        handler(this, new CardTranslateRequestEventArgs(nextId, CurrentSourceText, CurrentImagePng, CurrentAction, Language.Value, useVision));
      }
    }

    public void StopRun() {
      bool wasBusy = Busy;
      StopRunSilent();
      if (wasBusy) {
        Outcome = "stopped";
        Paint(true);
        StatusText.Text = "已停止";
        UpdateUiState();
      }
    }

    void StopRunSilent() {
      if (Busy && !string.IsNullOrEmpty(CurrentRunId)) {
        var handler = CancelRequested;
        if (handler != null) handler(this, CurrentRunId);
      }
      Busy = false;
      RenderTimer.Stop();
    }

    void ShowAnchoredToRect(Drawing.Rectangle physicalRect) {
      if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
      bool wasVisible = Window.IsVisible && HasPosition;
      UiNative.ShowAnimated(Window, true);
      Window.UpdateLayout();
      if (!wasVisible || (!Pinned && !Moved)) {
        UiNative.PlaceBesideRect(Window, physicalRect, Gutter);
        HasPosition = true;
      } else {
        UiNative.KeepOnScreen(Window);
      }
      UiNative.Present(Window, true);
    }

    void ShowAnchoredToPoint(int physicalX, int physicalY) {
      if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
      bool wasVisible = Window.IsVisible && HasPosition;
      UiNative.ShowAnimated(Window, true);
      Window.UpdateLayout();
      if (!wasVisible || (!Pinned && !Moved)) {
        UiNative.PlaceAtPoint(Window, physicalX, physicalY, false);
        HasPosition = true;
      } else {
        UiNative.KeepOnScreen(Window);
      }
      UiNative.Present(Window, true);
    }

    public void ShowExisting() {
      if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
      UiNative.ShowAnimated(Window, true);
      Window.UpdateLayout();
      if (!HasPosition) {
        UiNative.NativePoint pt;
        UiNative.GetCursorPos(out pt);
        UiNative.PlaceAtPoint(Window, pt.X, pt.Y, true);
        HasPosition = true;
      } else {
        UiNative.KeepOnScreen(Window);
      }
      UiNative.Present(Window, true);
    }

    public void CloseCard() {
      SavePrefs();
      if (Preferences != null) Preferences.Flush();
      Language.ClosePopup();
      Transparency.Close();
      GlossaryPopup.IsOpen = false;
      StopRunSilent();
      UiNative.HideAnimated(Window, true);
      Moved = false;
      HasPosition = false;
    }

    public void ToggleSource() {
      SourceExpanded = !SourceExpanded;
      SourceBox.Visibility = SourceExpanded ? Visibility.Visible : Visibility.Collapsed;
      SourceSummary.Visibility = SourceExpanded ? Visibility.Hidden : Visibility.Visible;
      SourceLabel.Text = SourceExpanded ? "收起原文" : (CurrentImagePng != null && CurrentImagePng.Length > 0 ? "截图原文" : "原文");
      SourceChevron.Content = Glyphs.Icon(SourceExpanded ? Glyphs.Up : Glyphs.Down, 10, T.Muted);
    }

    void TogglePin() {
      Pinned = !Pinned;
      Window.Topmost = Pinned;
      PinButton.Content = Glyphs.Icon(Pinned ? Glyphs.Pinned : Glyphs.Pin, 14);
      if (Pinned) PinButton.Foreground = T.AccentText;
      else PinButton.ClearValue(Control.ForegroundProperty);
      PinButton.Background = Pinned ? T.Hover : Brushes.Transparent;
      PinButton.ToolTip = Pinned ? "取消固定" : "固定在最前";
    }

    void CopyAnswer() {
      if (Buffer.Length == 0) return;
      try {
        Clipboard.SetText(Buffer.ToString());
        SetCopied(true);
        CopyTimer.Stop();
        CopyTimer.Start();
      } catch {
        StatusText.Text = "剪贴板忙，请重试";
      }
    }

    void SetCopied(bool copied) {
      string key = copied ? "copied" : "copy";
      if (key == CopyStateKey) return;
      CopyStateKey = key;
      CopyButton.Content = PaperStyles.Label(copied ? Glyphs.Check : Glyphs.Copy, copied ? "已复制" : "复制", 13);
      if (copied) CopyButton.Foreground = T.Success;
      else CopyButton.ClearValue(Control.ForegroundProperty);
    }

    void SavePrefs() {
      if (Preferences == null || Window.WindowState != WindowState.Normal) return;
      Preferences.Update("result", Window.Width, Window.Height, Transparency.Percent);
    }

    void OnPreviewKeyDown(object sender, KeyEventArgs e) {
      if (GlossaryPopup.IsOpen) {
        if (e.Key == Key.Escape) { GlossaryPopup.IsOpen = false; SaveTermButton.Focus(); e.Handled = true; }
        return;
      }
      if (Transparency.IsPopupOpen) {
        if (e.Key == Key.Escape) { Transparency.Close(); Transparency.Button.Focus(); e.Handled = true; }
        return;
      }
      if (Language.IsPopupOpen) {
        if (e.Key == Key.Escape) { Language.ClosePopup(); Language.Focus(); e.Handled = true; }
        return;
      }
      if (e.Key == Key.Escape) {
        if (Busy) StopRun();
        else CloseCard();
        e.Handled = true;
      } else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0) {
        RetryCurrent();
        e.Handled = true;
      }
    }

    void ResetDocument() {
      var doc = MarkdownView.NewDocument(FontSizeSetting);
      StreamingRun = new Run("");
      doc.Blocks.Add(new Paragraph(StreamingRun) { Margin = new Thickness(0) });
      ResultBox.Document = doc;
    }

    void Paint(bool markdown) {
      bool atBottom = Scroller.VerticalOffset + Scroller.ViewportHeight >= Scroller.ExtentHeight - 30;
      string answer = Buffer.ToString();
      if (!markdown) {
        if (StreamingRun == null) ResetDocument();
        StreamingRun.Text = answer;
      } else {
        ResultBox.Document = MarkdownView.Render(answer, FontSizeSetting);
        StreamingRun = null;
      }
      if (atBottom) Scroller.ScrollToEnd();
      UpdateUiState();
    }

    void UpdateUiState() {
      bool hasAnswer = Buffer.Length > 0;
      bool hasImage = CurrentImagePng != null && CurrentImagePng.Length > 0;
      bool failed = Outcome == "failed";
      bool langChanged = hasAnswer && !Busy && RunLanguage != null && !string.Equals(RunLanguage, Language.Value, StringComparison.OrdinalIgnoreCase);

      Language.IsEnabled = !Busy;
      StopButton.Visibility = Busy ? Visibility.Visible : Visibility.Collapsed;
      CopyButton.Visibility = hasAnswer && !Busy ? Visibility.Visible : Visibility.Collapsed;
      CopyButton.IsEnabled = hasAnswer;

      // Show "视觉精翻" whenever request came from a screen-region crop or clipboard image
      VisionRefineButton.Visibility = hasImage && !Busy ? Visibility.Visible : Visibility.Collapsed;
      VisionRefineButton.IsEnabled = hasImage && !Busy;

      SaveTermButton.Visibility = !Busy ? Visibility.Visible : Visibility.Collapsed;

      RetryButton.Visibility = !Busy && (hasAnswer || failed || langChanged) ? Visibility.Visible : Visibility.Collapsed;
      RetryButton.Content = PaperStyles.Label(Glyphs.Retry, langChanged ? ("以 " + Language.DisplayName + " 重译") : "重试", 13);
      if (langChanged) RetryButton.Foreground = T.AccentText;
      else RetryButton.ClearValue(Control.ForegroundProperty);

      StatusDot.Visibility = Busy ? Visibility.Visible : Visibility.Collapsed;
      SetPulse(StatusDot, Busy, ref DotRunning, 0.32);

      if (!ToastTimer.IsEnabled) {
        StatusText.Foreground = failed ? T.Danger : T.Muted;
        bool quiet = Outcome == "done" || failed || string.IsNullOrEmpty(StatusText.Text);
        StatusText.Visibility = quiet ? Visibility.Collapsed : Visibility.Visible;
      }

      EmptyHost.Visibility = hasAnswer ? Visibility.Collapsed : Visibility.Visible;
      Skeleton.Visibility = !hasAnswer && Busy ? Visibility.Visible : Visibility.Collapsed;
      SetPulse(Skeleton, !hasAnswer && Busy, ref SkeletonRunning, 0.45);

      bool showErrorBlock = failed && !hasAnswer;
      ErrorBlock.Visibility = showErrorBlock ? Visibility.Visible : Visibility.Collapsed;
      ErrorText.Text = StatusText.Text;

      PartialAlert.Visibility = failed && hasAnswer ? Visibility.Visible : Visibility.Collapsed;
      PartialAlertText.Text = StatusText.Text;

      bool showIdle = !hasAnswer && !Busy && !showErrorBlock;
      EmptyText.Visibility = showIdle ? Visibility.Visible : Visibility.Collapsed;
      if (showIdle) EmptyText.Text = Outcome == "stopped" ? "已停止生成。" : "准备就绪";
    }

    static void SetPulse(UIElement element, bool on, ref bool running, double low) {
      bool animate = on && UiNative.AnimationsEnabled && SystemParameters.ClientAreaAnimation;
      if (animate == running) return;
      running = animate;
      if (!animate) {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 1.0;
        return;
      }
      element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, low, new Duration(TimeSpan.FromMilliseconds(720))) {
        AutoReverse = true,
        RepeatBehavior = RepeatBehavior.Forever,
        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
      });
    }

    static BitmapImage DecodePng(byte[] pngBytes) {
      try {
        var bmp = new BitmapImage();
        using (var ms = new MemoryStream(pngBytes, false)) {
          bmp.BeginInit();
          bmp.CacheOption = BitmapCacheOption.OnLoad;
          bmp.StreamSource = ms;
          bmp.EndInit();
        }
        bmp.Freeze();
        return bmp;
      } catch {
        return null;
      }
    }
  }
}
