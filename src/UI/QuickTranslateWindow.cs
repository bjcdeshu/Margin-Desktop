using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MarginDesktop.Contracts;
using T = MarginDesktop.UI.PaperTheme;

namespace MarginDesktop.UI {
  // Ctrl+Alt+T Responsive Quiet Paper Quick Translate Window.
  // - Wide (>= 680 DIP) side-by-side split / Narrow stacked split preserving Input caret & undo.
  // - Smart Clipboard Auto-Translate: fresh clipboard text OR clipboard image (with crisp thumbnail)
  //   auto-populates and immediately starts translating without extra Ctrl+V + Ctrl+Enter!
  // - Supports 1-click "视觉精翻" when translating a clipboard image.
  public sealed class QuickTranslateWindow {
    public const double Gutter = 10;

    public readonly Window Window;
    public event EventHandler<CardTranslateRequestEventArgs> TranslateRequested;
    public event EventHandler<string> CancelRequested;
    public event EventHandler SettingsRequested;

    readonly ResourceDictionary Resources;
    readonly WindowPreferences Preferences;
    readonly StringBuilder Buffer = new StringBuilder();
    readonly DispatcherTimer RenderTimer;
    readonly DispatcherTimer CopyTimer;

    // Header
    Button PinButton;
    OpacityControl Transparency;

    // Split panes
    Grid Panes;
    Border SourcePane;
    Border ResultPane;
    Border Divider;
    int LayoutMode = -1;

    // Source controls (text + smart clipboard image card)
    TextBox InputBox;
    FrameworkElement InputPlaceholder;
    Border ImageCard;
    Image ClipboardThumb;
    TextBlock ImageMetaText;
    Border ClipboardAutoBanner;
    TextBlock ClipboardAutoBannerText;
    TextBlock CountText;
    Button TranslateButton;
    Button StopButton;

    // Result controls
    LanguagePicker Language;
    Button VisionRefineButton;
    RichTextBox ResultBox;
    FrameworkElement EmptyHost;
    FrameworkElement Skeleton;
    Border ErrorBlock;
    TextBlock ErrorText;
    TextBlock EmptyText;
    Border PartialAlert;
    TextBlock PartialAlertText;
    Button RouteButton;
    TextBlock RouteText;
    Ellipse StatusDot;
    TextBlock StatusText;
    Button RetryButton;
    Button CopyButton;
    Run StreamingRun;

    // State
    string CurrentRunId;
    byte[] CurrentImagePng;
    bool CurrentIsVisionRun;
    string RunLanguage;
    bool Busy;
    string Outcome;
    bool Pinned;
    bool Resized;
    bool HasPosition;
    bool SkeletonRunning;
    bool DotRunning;
    string CopyStateKey;
    double FontSizeSetting = 14.5;
    int MaxChars = 12000;

    public bool IsVisible { get { return Window.IsVisible; } }
    public string ActiveRunId { get { return CurrentRunId; } }
    public string InputText { get { return InputBox.Text; } }
    public string CurrentAnswer { get { return Buffer.ToString(); } }

    public QuickTranslateWindow(WindowPreferences preferences) {
      Preferences = preferences;
      Resources = PaperStyles.Resources();
      Window = PaperStyles.CreateWindowBase(780, 496, false, true);
      Window.Title = "Margin Desktop · 快捷翻译";
      Window.MinWidth = 460;
      Window.MinHeight = 380;
      Window.ResizeMode = ResizeMode.CanResize;
      PaperStyles.Prepare(Window, Resources);

      BuildLayout();

      if (Preferences != null) {
        var saved = Preferences.Get("quick");
        if (saved != null) {
          Window.Width = Math.Max(Window.MinWidth, saved.Width);
          Window.Height = Math.Max(Window.MinHeight, saved.Height);
          Transparency.SetPercent(saved.Opacity);
          Resized = true;
        }
      }

      Transparency.Changed += delegate { SavePrefs(); };
      Window.SizeChanged += delegate {
        ArrangePanes();
        if (Resized && Window.IsVisible) SavePrefs();
      };
      UiNative.EnableResize(Window, Gutter, delegate {
        Resized = true;
        Window.Dispatcher.BeginInvoke(new Action(SavePrefs));
      });

      Window.PreviewKeyDown += OnPreviewKeyDown;
      Window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
        e.Cancel = true;
        CloseWindow();
      };

      RenderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
      RenderTimer.Tick += delegate { RenderTimer.Stop(); Paint(false); };

      CopyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
      CopyTimer.Tick += delegate { CopyTimer.Stop(); SetCopied(false); };

      ResetDocument();
      ArrangePanes();
      UpdateUiState();
    }

    void BuildLayout() {
      var root = new DockPanel { LastChildFill = true };

      // 1. Header
      var header = new DockPanel { Height = 46, Margin = new Thickness(16, 0, 10, 0), LastChildFill = true, Background = Brushes.Transparent };
      var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      PinButton = PaperStyles.IconButton(Glyphs.Pin, TogglePin, "固定在最前", 14);
      Transparency = new OpacityControl(Window, Resources);
      var settingsBtn = PaperStyles.IconButton(Glyphs.Settings, delegate {
        var handler = SettingsRequested;
        if (handler != null) handler(this, EventArgs.Empty);
      }, "打开 Margin Studio 设置", 14);
      var minimize = PaperStyles.IconButton(Glyphs.Minimize, delegate { Window.WindowState = WindowState.Minimized; }, "最小化", 10);
      var close = PaperStyles.IconButton(Glyphs.Close, CloseWindow, "关闭 · Esc", 10);

      controls.Children.Add(PinButton);
      controls.Children.Add(Transparency.Button);
      controls.Children.Add(settingsBtn);
      controls.Children.Add(new Border { Width = 6 });
      controls.Children.Add(minimize);
      controls.Children.Add(close);
      DockPanel.SetDock(controls, Dock.Right);
      header.Children.Add(controls);

      var caption = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      var mark = BrandIcon.Mark(20);
      mark.Margin = new Thickness(0, 0, 9, 0);
      caption.Children.Add(mark);
      caption.Children.Add(PaperStyles.SerifHeading("Margin 快捷翻译", 15));
      var shortcutBadge = PaperStyles.Badge("Ctrl+Alt+T", T.Sunken, T.Muted);
      shortcutBadge.Margin = new Thickness(10, 0, 0, 0);
      caption.Children.Add(shortcutBadge);
      header.Children.Add(caption);

      header.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
        if (e.ChangedButton == MouseButton.Left) {
          try { Window.DragMove(); } catch { }
          UiNative.KeepOnScreen(Window);
        }
      };
      DockPanel.SetDock(header, Dock.Top);
      root.Children.Add(header);

      var topRule = PaperStyles.Hairline();
      DockPanel.SetDock(topRule, Dock.Top);
      root.Children.Add(topRule);

      // 2. Source Pane
      var source = new DockPanel { LastChildFill = true };
      var sourceHead = new DockPanel { Height = 40, Margin = new Thickness(16, 0, 8, 0), LastChildFill = true };
      var sourceTools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      sourceTools.Children.Add(PaperStyles.IconButton(Glyphs.Paste, PasteFromClipboard, "粘贴文字或图片", 14));
      sourceTools.Children.Add(PaperStyles.IconButton(Glyphs.Clear, ClearAll, "清空原文与译文", 14));
      DockPanel.SetDock(sourceTools, Dock.Right);
      sourceHead.Children.Add(sourceTools);

      var sourceTitleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      sourceTitleRow.Children.Add(PaperStyles.Text("原文 / 剪贴板", T.Meta, T.Muted));
      ClipboardAutoBannerText = new TextBlock { FontSize = 11, Foreground = T.Bronze, VerticalAlignment = VerticalAlignment.Center };
      ClipboardAutoBanner = new Border {
        Background = T.BronzeTint,
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(7, 2, 7, 2),
        Margin = new Thickness(8, 0, 0, 0),
        Child = ClipboardAutoBannerText,
        Visibility = Visibility.Collapsed
      };
      sourceTitleRow.Children.Add(ClipboardAutoBanner);
      sourceHead.Children.Add(sourceTitleRow);
      DockPanel.SetDock(sourceHead, Dock.Top);
      source.Children.Add(sourceHead);

      var sourceFoot = new DockPanel { Height = 50, Margin = new Thickness(16, 0, 12, 0), LastChildFill = true };
      var submitHost = new Grid { VerticalAlignment = VerticalAlignment.Center };
      var translateContent = new StackPanel { Orientation = Orientation.Horizontal };
      translateContent.Children.Add(new TextBlock { Text = "翻译", VerticalAlignment = VerticalAlignment.Center });
      translateContent.Children.Add(new TextBlock { Text = "Ctrl ↵", FontSize = T.Caption, Opacity = 0.78, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center });
      TranslateButton = PaperStyles.Primary(translateContent, delegate { Submit(false); }, "开始翻译 · Ctrl+Enter");
      StopButton = PaperStyles.Outline(PaperStyles.Label(Glyphs.Stop, "停止", 10), StopRun, "停止生成");
      submitHost.Children.Add(TranslateButton);
      submitHost.Children.Add(StopButton);
      DockPanel.SetDock(submitHost, Dock.Right);
      sourceFoot.Children.Add(submitHost);

      CountText = PaperStyles.Text("0 / " + MaxChars + " 字", T.Caption, T.Muted);
      sourceFoot.Children.Add(CountText);
      DockPanel.SetDock(sourceFoot, Dock.Bottom);
      source.Children.Add(sourceFoot);

      // Source body: text input + optional clipboard image thumbnail card
      var sourceBody = new DockPanel { Margin = new Thickness(16, 2, 12, 0), LastChildFill = true };

      // Image thumbnail card (shown when clipboard holds an image)
      var imgStack = new DockPanel { LastChildFill = true };
      var imgBar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
      var clearImgBtn = PaperStyles.Plain("移除图片", ClearImageOnly, "清除图片，改回文本输入");
      clearImgBtn.Height = 24;
      clearImgBtn.FontSize = 11.5;
      DockPanel.SetDock(clearImgBtn, Dock.Right);
      imgBar.Children.Add(clearImgBtn);

      var imgTagRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      var imgIcon = Glyphs.Icon(Glyphs.Image, 13, T.AccentText);
      imgIcon.Margin = new Thickness(0, 0, 6, 0);
      imgTagRow.Children.Add(imgIcon);
      ImageMetaText = PaperStyles.Text("剪贴板图片", T.Caption, T.InkSecondary);
      imgTagRow.Children.Add(ImageMetaText);
      imgBar.Children.Add(imgTagRow);
      DockPanel.SetDock(imgBar, Dock.Top);
      imgStack.Children.Add(imgBar);

      ClipboardThumb = new Image { MaxHeight = 132, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
      RenderOptions.SetBitmapScalingMode(ClipboardThumb, BitmapScalingMode.HighQuality);
      var thumbFrame = new Border {
        Background = T.Surface,
        BorderBrush = T.Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(4),
        Child = ClipboardThumb
      };
      imgStack.Children.Add(thumbFrame);

      ImageCard = new Border {
        Background = T.Surface,
        BorderBrush = T.AccentBorder,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(9),
        Padding = new Thickness(10, 8, 10, 10),
        Margin = new Thickness(0, 0, 0, 10),
        Child = imgStack,
        Visibility = Visibility.Collapsed
      };
      DockPanel.SetDock(ImageCard, Dock.Top);
      sourceBody.Children.Add(ImageCard);

      InputBox = new TextBox {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Foreground = T.Ink,
        FontSize = FontSizeSetting,
        Padding = new Thickness(0),
        IsUndoEnabled = true
      };
      InputBox.SetValue(AutomationProperties.NameProperty, "待翻译文字");
      TextOptions.SetTextFormattingMode(InputBox, T.ReadingFormatting);
      TextBlock.SetLineHeight(InputBox, Math.Round(FontSizeSetting * 1.55));
      TextBlock.SetLineStackingStrategy(InputBox, LineStackingStrategy.MaxHeight);
      InputBox.TextChanged += delegate {
        CountText.Text = InputBox.Text.Length + " / " + MaxChars + " 字";
        InputPlaceholder.Visibility = InputBox.Text.Length == 0 && CurrentImagePng == null ? Visibility.Visible : Visibility.Collapsed;
        UpdateUiState();
      };

      var placeholder = new StackPanel { IsHitTestVisible = false, Margin = new Thickness(2, 2, 0, 0) };
      placeholder.Children.Add(new TextBlock { Text = "输入或粘贴要翻译的文字 / 截图", FontSize = FontSizeSetting, Foreground = T.Muted, TextWrapping = TextWrapping.Wrap });
      placeholder.Children.Add(new TextBlock { Text = "打开时会自动识别最新剪贴板文本或图片并直译 · Ctrl+Enter 手动提交", FontSize = T.Meta, Foreground = T.Faint, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
      InputPlaceholder = placeholder;

      var inputHost = new Grid();
      inputHost.Children.Add(InputBox);
      inputHost.Children.Add(InputPlaceholder);
      sourceBody.Children.Add(inputHost);
      source.Children.Add(sourceBody);
      SourcePane = new Border { Background = T.Sunken, Child = source };

      // 3. Result Pane
      var result = new DockPanel { LastChildFill = true };
      var resultHead = new DockPanel { Height = 40, Margin = new Thickness(10, 0, 10, 0), LastChildFill = false };
      Language = new LanguagePicker("自动中英互译", Resources);
      Language.UsePaper(true, "译为");
      Language.VerticalAlignment = VerticalAlignment.Center;
      Language.ValueChanged += delegate { UpdateUiState(); };
      resultHead.Children.Add(Language);

      VisionRefineButton = PaperStyles.PillAccent(Glyphs.Vision, "视觉精翻", delegate { Submit(true); }, "使用多模态视觉大模型对剪贴板图片直接精翻");
      VisionRefineButton.VerticalAlignment = VerticalAlignment.Center;
      VisionRefineButton.Visibility = Visibility.Collapsed;
      DockPanel.SetDock(VisionRefineButton, Dock.Right);
      resultHead.Children.Add(VisionRefineButton);

      DockPanel.SetDock(resultHead, Dock.Top);
      result.Children.Add(resultHead);

      var resultFoot = new DockPanel { Height = 50, Margin = new Thickness(12, 0, 12, 0), LastChildFill = true };
      var resultActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      RetryButton = PaperStyles.TextButton(Glyphs.Retry, "重试", delegate { Submit(CurrentIsVisionRun); }, "重新生成");
      CopyButton = PaperStyles.TextButton(Glyphs.Copy, "复制", CopyAnswer, "复制译文");
      resultActions.Children.Add(RetryButton);
      resultActions.Children.Add(CopyButton);
      DockPanel.SetDock(resultActions, Dock.Right);
      resultFoot.Children.Add(resultActions);

      RouteText = PaperStyles.Text("Google Free", T.Caption, T.Muted);
      RouteText.MaxWidth = 170;
      RouteButton = PaperStyles.Plain(RouteText, delegate {
        var handler = SettingsRequested;
        if (handler != null) handler(this, EventArgs.Empty);
      }, "打开 Margin Studio 选择通道与模型");
      RouteButton.Padding = new Thickness(6, 0, 6, 0);
      DockPanel.SetDock(RouteButton, Dock.Left);
      resultFoot.Children.Add(RouteButton);

      StatusDot = new Ellipse { Width = 6, Height = 6, Fill = T.Accent, Margin = new Thickness(2, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
      StatusText = PaperStyles.Text("等待输入", T.Caption, T.Muted);
      var statusRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
      statusRow.Children.Add(StatusDot);
      statusRow.Children.Add(StatusText);
      resultFoot.Children.Add(statusRow);

      DockPanel.SetDock(resultFoot, Dock.Bottom);
      result.Children.Add(resultFoot);

      PartialAlert = PaperStyles.MakeAlert(out PartialAlertText);
      PartialAlert.Margin = new Thickness(16, 4, 14, 4);
      DockPanel.SetDock(PartialAlert, Dock.Bottom);
      result.Children.Add(PartialAlert);

      ResultBox = new RichTextBox {
        IsReadOnly = true,
        IsDocumentEnabled = false,
        IsUndoEnabled = false,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Foreground = T.Ink,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Padding = new Thickness(0),
        Margin = new Thickness(-4, 0, 0, 0)
      };
      TextOptions.SetTextFormattingMode(ResultBox, T.ReadingFormatting);

      var resultHost = new Grid { Margin = new Thickness(16, 4, 12, 0) };
      resultHost.Children.Add(ResultBox);
      resultHost.Children.Add(BuildEmptyState());
      result.Children.Add(resultHost);
      ResultPane = new Border { Background = T.Surface, Child = result };

      Divider = PaperStyles.Hairline(true);
      Panes = new Grid();
      Panes.Children.Add(SourcePane);
      Panes.Children.Add(Divider);
      Panes.Children.Add(ResultPane);
      root.Children.Add(Panes);

      Window.Content = PaperStyles.Shell(root, 12, Gutter, false);
    }

    FrameworkElement BuildEmptyState() {
      var host = new Grid { VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
      var bars = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
      foreach (double share in new double[] { 0.96, 0.88, 0.56 }) {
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

    void ArrangePanes() {
      double width = Window.ActualWidth > 0 ? Window.ActualWidth : Window.Width;
      int nextLayout = width < 680 ? 1 : 0;
      if (nextLayout == LayoutMode) return;
      LayoutMode = nextLayout;
      Panes.RowDefinitions.Clear();
      Panes.ColumnDefinitions.Clear();
      if (LayoutMode == 0) {
        Panes.ColumnDefinitions.Add(new ColumnDefinition());
        Panes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Panes.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetRow(SourcePane, 0); Grid.SetColumn(SourcePane, 0);
        Grid.SetRow(Divider, 0); Grid.SetColumn(Divider, 1);
        Grid.SetRow(ResultPane, 0); Grid.SetColumn(ResultPane, 2);
        Divider.Width = 1; Divider.Height = double.NaN;
        SourcePane.CornerRadius = new CornerRadius(0, 0, 0, 11);
        ResultPane.CornerRadius = new CornerRadius(0, 0, 11, 0);
      } else {
        Panes.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Panes.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Panes.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(SourcePane, 0); Grid.SetColumn(SourcePane, 0);
        Grid.SetRow(Divider, 1); Grid.SetColumn(Divider, 0);
        Grid.SetRow(ResultPane, 2); Grid.SetColumn(ResultPane, 0);
        Divider.Height = 1; Divider.Width = double.NaN;
        SourcePane.CornerRadius = new CornerRadius(0);
        ResultPane.CornerRadius = new CornerRadius(0, 0, 11, 11);
      }
    }

    public void ConfigureDefaults(string defaultTargetLanguage, string routeLabel, double fontSize) {
      if (!string.IsNullOrWhiteSpace(defaultTargetLanguage) && !Busy) Language.SetValue(defaultTargetLanguage);
      if (!string.IsNullOrWhiteSpace(routeLabel)) RouteText.Text = routeLabel;
      if (fontSize >= 11 && fontSize <= 24) {
        FontSizeSetting = fontSize;
        InputBox.FontSize = fontSize;
      }
    }

    // Smart Clipboard Auto-Translate entry point for Ctrl+Alt+T!
    // If fresh clipboard text OR image is passed, immediately renders preview and starts translating.
    public void ShowWithSmartClipboard(string freshClipboardText, byte[] freshClipboardImagePng, int imgWidth, int imgHeight) {
      ShowCenteredOrExisting();

      if (freshClipboardImagePng != null && freshClipboardImagePng.Length > 0) {
        SetClipboardImage(freshClipboardImagePng, imgWidth, imgHeight, "已自动识别剪贴板图片");
        InputBox.Text = "";
        Submit(false);
        return;
      }

      if (!string.IsNullOrWhiteSpace(freshClipboardText)) {
        ClearImageOnly();
        string text = freshClipboardText.Length > MaxChars ? freshClipboardText.Substring(0, MaxChars) : freshClipboardText;
        InputBox.Text = text;
        InputBox.CaretIndex = InputBox.Text.Length;
        ClipboardAutoBannerText.Text = "已自动识别剪贴板文本";
        ClipboardAutoBanner.Visibility = Visibility.Visible;
        Submit(false);
        return;
      }

      ClipboardAutoBanner.Visibility = Visibility.Collapsed;
      InputBox.Focus();
    }

    public void SetClipboardImage(byte[] pngBytes, int pixelWidth, int pixelHeight, string bannerLabel) {
      CurrentImagePng = pngBytes;
      BitmapImage bmp = DecodePng(pngBytes);
      if (bmp != null) {
        ClipboardThumb.Source = bmp;
        int w = pixelWidth > 0 ? pixelWidth : bmp.PixelWidth;
        int h = pixelHeight > 0 ? pixelHeight : bmp.PixelHeight;
        ImageMetaText.Text = string.Format("剪贴板图片 · {0} × {1} px", w, h);
        ImageCard.Visibility = Visibility.Visible;
        InputPlaceholder.Visibility = Visibility.Collapsed;
      }
      if (!string.IsNullOrWhiteSpace(bannerLabel)) {
        ClipboardAutoBannerText.Text = bannerLabel;
        ClipboardAutoBanner.Visibility = Visibility.Visible;
      }
      UpdateUiState();
    }

    public void UpdateOcrExtractedText(string runId, string ocrText, string statusHint) {
      if (CurrentRunId != runId) return;
      if (!string.IsNullOrWhiteSpace(ocrText)) {
        InputBox.Text = ocrText;
      }
      if (!string.IsNullOrWhiteSpace(statusHint)) StatusText.Text = statusHint;
      UpdateUiState();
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
      string route = "";
      if (result.Diagnostic != null) {
        route = !string.IsNullOrWhiteSpace(result.Diagnostic.ProviderName) && !string.IsNullOrWhiteSpace(result.Diagnostic.Model)
          ? (result.Diagnostic.ProviderName + " · " + result.Diagnostic.Model)
          : (!string.IsNullOrWhiteSpace(result.Diagnostic.Model) ? result.Diagnostic.Model : (result.Diagnostic.ProviderName ?? ""));
      }
      if (result.Ok) {
        CompleteRun(result.RequestId, result.TranslatedText, route, "已完成");
      } else if (result.ErrorKind == TranslationErrorKind.Cancelled) {
        StopRun();
      } else {
        FailRun(result.RequestId, string.IsNullOrWhiteSpace(result.ErrorMessage) ? "翻译失败" : result.ErrorMessage);
      }
    }

    public void AppendDelta(string runId, string deltaText) {
      if (CurrentRunId != runId || string.IsNullOrEmpty(deltaText)) return;
      Buffer.Append(deltaText);
      if (!RenderTimer.IsEnabled) RenderTimer.Start();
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
      StatusText.Text = string.IsNullOrWhiteSpace(errorMessage) ? "翻译失败，请检查模型配置或网络。" : errorMessage;
      UpdateUiState();
    }

    public void Submit(bool useVision) {
      bool hasImage = CurrentImagePng != null && CurrentImagePng.Length > 0;
      string text = InputBox.Text ?? "";
      if (!hasImage && string.IsNullOrWhiteSpace(text)) {
        StatusText.Text = "请先输入或粘贴文字/图片";
        UpdateUiState();
        return;
      }
      if (text.Length > MaxChars) {
        StatusText.Text = "输入字数超出上限，请分段翻译";
        UpdateUiState();
        return;
      }

      StopRunSilent();
      string nextId = Guid.NewGuid().ToString("N");
      CurrentRunId = nextId;
      CurrentIsVisionRun = useVision && hasImage;
      Busy = true;
      Outcome = null;
      RunLanguage = Language.Value;
      Buffer.Clear();
      ResetDocument();

      StatusText.Text = CurrentIsVisionRun ? "正在调用视觉大模型精翻…" : (hasImage && string.IsNullOrWhiteSpace(text) ? "正在 OCR 识别图片并直译…" : "正在翻译…");
      UpdateUiState();

      var handler = TranslateRequested;
      if (handler != null) {
        handler(this, new CardTranslateRequestEventArgs(nextId, text, CurrentImagePng, "translate", Language.Value, CurrentIsVisionRun));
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

    void PasteFromClipboard() {
      try {
        if (Clipboard.ContainsImage()) {
          BitmapSource src = Clipboard.GetImage();
          if (src != null) {
            byte[] png = EncodeBitmapSourceToPng(src);
            if (png != null && png.Length > 0) {
              SetClipboardImage(png, src.PixelWidth, src.PixelHeight, "已粘贴剪贴板图片");
              Submit(false);
              return;
            }
          }
        }
        if (Clipboard.ContainsText()) {
          string text = Clipboard.GetText();
          if (!string.IsNullOrWhiteSpace(text)) {
            ClearImageOnly();
            InputBox.Text = text.Length > MaxChars ? text.Substring(0, MaxChars) : text;
            InputBox.CaretIndex = InputBox.Text.Length;
            InputBox.Focus();
            StatusText.Text = "已粘贴文字，按 Ctrl+Enter 翻译";
            UpdateUiState();
            return;
          }
        }
        StatusText.Text = "剪贴板为空";
      } catch {
        StatusText.Text = "剪贴板暂时忙，请重试";
      }
    }

    void ClearImageOnly() {
      CurrentImagePng = null;
      CurrentIsVisionRun = false;
      ClipboardThumb.Source = null;
      ImageCard.Visibility = Visibility.Collapsed;
      InputPlaceholder.Visibility = InputBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
      UpdateUiState();
    }

    public void ClearAll() {
      StopRunSilent();
      ClearImageOnly();
      ClipboardAutoBanner.Visibility = Visibility.Collapsed;
      InputBox.Clear();
      Buffer.Clear();
      ResetDocument();
      Outcome = null;
      RunLanguage = null;
      StatusText.Text = "等待输入";
      UpdateUiState();
    }

    void ShowCenteredOrExisting() {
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

    public void CloseWindow() {
      SavePrefs();
      if (Preferences != null) Preferences.Flush();
      Language.ClosePopup();
      Transparency.Close();
      StopRunSilent();
      UiNative.HideAnimated(Window, true);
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
      Preferences.Update("quick", Window.Width, Window.Height, Transparency.Percent);
    }

    void OnPreviewKeyDown(object sender, KeyEventArgs e) {
      if (Transparency.IsPopupOpen) {
        if (e.Key == Key.Escape) { Transparency.Close(); Transparency.Button.Focus(); e.Handled = true; }
        return;
      }
      if (Language.IsPopupOpen) {
        if (e.Key == Key.Escape) { Language.ClosePopup(); Language.Focus(); e.Handled = true; }
        return;
      }
      if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && Clipboard.ContainsImage()) {
        e.Handled = true;
        PasteFromClipboard();
        return;
      }
      if (e.Key == Key.Escape) {
        if (Busy) StopRun();
        else CloseWindow();
        e.Handled = true;
      } else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0) {
        Submit(false);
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
      bool atBottom = ResultBox.VerticalOffset + ResultBox.ViewportHeight >= ResultBox.ExtentHeight - 30;
      string answer = Buffer.ToString();
      if (!markdown) {
        if (StreamingRun == null) ResetDocument();
        StreamingRun.Text = answer;
      } else {
        ResultBox.Document = MarkdownView.Render(answer, FontSizeSetting);
        StreamingRun = null;
      }
      if (atBottom) ResultBox.ScrollToEnd();
      UpdateUiState();
    }

    void UpdateUiState() {
      bool hasAnswer = Buffer.Length > 0;
      bool hasImage = CurrentImagePng != null && CurrentImagePng.Length > 0;
      bool hasInput = !string.IsNullOrWhiteSpace(InputBox.Text) || hasImage;
      bool failed = Outcome == "failed";
      bool langChanged = hasAnswer && !Busy && RunLanguage != null && !string.Equals(RunLanguage, Language.Value, StringComparison.OrdinalIgnoreCase);

      TranslateButton.Visibility = Busy ? Visibility.Collapsed : Visibility.Visible;
      TranslateButton.IsEnabled = !Busy && hasInput;
      StopButton.Visibility = Busy ? Visibility.Visible : Visibility.Collapsed;
      Language.IsEnabled = !Busy;

      VisionRefineButton.Visibility = hasImage && !Busy ? Visibility.Visible : Visibility.Collapsed;

      CopyButton.Visibility = hasAnswer && !Busy ? Visibility.Visible : Visibility.Collapsed;
      CopyButton.IsEnabled = hasAnswer;

      RetryButton.Visibility = !Busy && hasInput && (hasAnswer || failed || langChanged) ? Visibility.Visible : Visibility.Collapsed;
      RetryButton.Content = PaperStyles.Label(Glyphs.Retry, langChanged ? ("以 " + Language.DisplayName + " 重译") : "重试", 13);
      if (langChanged) RetryButton.Foreground = T.AccentText;
      else RetryButton.ClearValue(Control.ForegroundProperty);

      StatusDot.Visibility = Busy ? Visibility.Visible : Visibility.Collapsed;
      SetPulse(StatusDot, Busy, ref DotRunning, 0.32);

      StatusText.Foreground = failed ? T.Danger : T.Muted;
      bool quiet = (Outcome == "done" && StatusText.Text == "已完成") || failed || string.IsNullOrEmpty(StatusText.Text) || StatusText.Text == "等待输入";
      StatusText.Visibility = quiet ? Visibility.Collapsed : Visibility.Visible;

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
      if (showIdle) EmptyText.Text = Outcome == "stopped" ? "已停止生成。" : "译文会显示在这里";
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

    static byte[] EncodeBitmapSourceToPng(BitmapSource source) {
      try {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using (var ms = new MemoryStream()) {
          encoder.Save(ms);
          return ms.ToArray();
        }
      } catch {
        return null;
      }
    }
  }
}
