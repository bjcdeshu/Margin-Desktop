using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MarginDesktop.UI {
  public sealed class LanguageOption {
    public readonly string Value;
    public readonly string Name;
    public readonly string NativeName;
    public readonly string SearchNames;

    public LanguageOption(string value, string name, string nativeName, string aliases) {
      Value = value;
      Name = name;
      NativeName = nativeName;
      SearchNames = name + " " + value + " " + nativeName + " " + aliases;
    }

    public bool Matches(string query) {
      foreach (string word in (query ?? "").Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)) {
        if (CultureInfo.InvariantCulture.CompareInfo.IndexOf(SearchNames, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) < 0) return false;
      }
      return true;
    }
  }

  public static class LanguageCatalog {
    // Codes align with Margin browser extension (`zh-CN`, `zh-TW`, `en`, `ja`, `ko`, etc.)
    // while gracefully recognizing display names as aliases.
    public static readonly LanguageOption[] All = new LanguageOption[] {
      new LanguageOption("zh-CN", "简体中文", "Chinese (Simplified)", "简体中文 普通话 汉语 Mandarin zh"),
      new LanguageOption("zh-TW", "繁体中文", "Chinese (Traditional)", "繁體中文 國語 zh-HK"),
      new LanguageOption("en", "英语", "English", "English 英文"),
      new LanguageOption("ja", "日语", "日本語 · Japanese", "日本語 日文"),
      new LanguageOption("ko", "韩语", "한국어 · Korean", "한국어 朝鲜语"),
      new LanguageOption("fr", "法语", "Français", "French"),
      new LanguageOption("de", "德语", "Deutsch", "German"),
      new LanguageOption("es", "西班牙语", "Español", "Spanish"),
      new LanguageOption("it", "意大利语", "Italiano", "Italian"),
      new LanguageOption("pt", "葡萄牙语", "Português", "Portuguese"),
      new LanguageOption("pt-BR", "葡萄牙语（巴西）", "Português do Brasil", "Brazilian Portuguese"),
      new LanguageOption("ru", "俄语", "Русский", "Russian"),
      new LanguageOption("ar", "阿拉伯语", "العربية", "Arabic"),
      new LanguageOption("hi", "印地语", "हिन्दी", "Hindi"),
      new LanguageOption("vi", "越南语", "Tiếng Việt", "Vietnamese"),
      new LanguageOption("th", "泰语", "ไทย", "Thai"),
      new LanguageOption("id", "印度尼西亚语", "Bahasa Indonesia", "Indonesian 印尼语"),
      new LanguageOption("ms", "马来语", "Bahasa Melayu", "Malay"),
      new LanguageOption("tr", "土耳其语", "Türkçe", "Turkish"),
      new LanguageOption("nl", "荷兰语", "Nederlands", "Dutch"),
      new LanguageOption("pl", "波兰语", "Polski", "Polish"),
      new LanguageOption("uk", "乌克兰语", "Українська", "Ukrainian"),
      new LanguageOption("sv", "瑞典语", "Svenska", "Swedish"),
      new LanguageOption("da", "丹麦语", "Dansk", "Danish"),
      new LanguageOption("no", "挪威语", "Norsk", "Norwegian nb"),
      new LanguageOption("fi", "芬兰语", "Suomi", "Finnish"),
      new LanguageOption("cs", "捷克语", "Čeština", "Czech"),
      new LanguageOption("el", "希腊语", "Ελληνικά", "Greek"),
      new LanguageOption("he", "希伯来语", "עברית", "Hebrew"),
      new LanguageOption("fa", "波斯语", "فارسی", "Persian Farsi"),
      new LanguageOption("bn", "孟加拉语", "বাংলা", "Bengali"),
      new LanguageOption("ta", "泰米尔语", "தமிழ்", "Tamil"),
      new LanguageOption("ro", "罗马尼亚语", "Română", "Romanian"),
      new LanguageOption("hu", "匈牙利语", "Magyar", "Hungarian"),
      new LanguageOption("bg", "保加利亚语", "Български", "Bulgarian"),
      new LanguageOption("hr", "克罗地亚语", "Hrvatski", "Croatian"),
      new LanguageOption("sk", "斯洛伐克语", "Slovenčina", "Slovak"),
      new LanguageOption("yue", "粤语", "廣東話 · Cantonese", "广东话 白话"),
      new LanguageOption("la", "拉丁语", "Latina", "Latin")
    };

    public static LanguageOption Find(string value) {
      if (string.IsNullOrWhiteSpace(value)) return null;
      string v = value.Trim();
      // Normalize legacy friendly names to Margin language codes
      if (v == "简体中文") v = "zh-CN";
      else if (v == "繁體中文" || v == "繁体中文") v = "zh-TW";
      else if (string.Equals(v, "English", StringComparison.OrdinalIgnoreCase)) v = "en";
      else if (v == "日本語" || string.Equals(v, "Japanese", StringComparison.OrdinalIgnoreCase)) v = "ja";
      else if (v == "한국어" || string.Equals(v, "Korean", StringComparison.OrdinalIgnoreCase)) v = "ko";
      return All.FirstOrDefault(delegate(LanguageOption option) {
        return string.Equals(option.Value, v, StringComparison.OrdinalIgnoreCase);
      });
    }

    public static bool ValidValue(string value) {
      return !string.IsNullOrWhiteSpace(value) && value.Length <= 80 && !value.Any(char.IsControl);
    }
  }

  public sealed class LanguagePicker : Button {
    readonly Popup Flyout;
    readonly TextBox Search;
    readonly ListBox Choices;
    readonly TextBlock Caption;
    readonly TextBlock Empty;
    readonly Button Custom;
    string CurrentValue = "auto";
    string CurrentAutoLabel;
    Window Owner;
    Grid TriggerGrid;
    TextBlock Arrow;
    TextBlock PrefixText;
    Border Edge;

    public string DisplayName { get { return Caption.Text; } }
    public string Value { get { return CurrentValue; } }
    public bool IsPopupOpen { get { return Flyout.IsOpen; } }
    public event Action<string> ValueChanged;

    public string Prefix {
      set {
        if (PrefixText != null) {
          PrefixText.Text = value ?? "";
          PrefixText.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
        }
      }
    }

    public string AutoLabel {
      get { return CurrentAutoLabel; }
      set {
        CurrentAutoLabel = value ?? "自动中英互译";
        UpdateCaption();
        if (Flyout != null && Flyout.IsOpen) Filter();
      }
    }

    public LanguagePicker(string autoLabel, ResourceDictionary resources) {
      if (resources != null) Resources.MergedDictionaries.Add(resources);
      CurrentAutoLabel = autoLabel ?? "自动中英互译";
      Style = TryFindResource(typeof(Button)) as Style;
      MinHeight = 30;
      Padding = new Thickness(10, 4, 9, 4);
      Margin = new Thickness(0);
      HorizontalContentAlignment = HorizontalAlignment.Stretch;
      VerticalContentAlignment = VerticalAlignment.Center;
      SetResourceReference(BackgroundProperty, "Soft");
      SetValue(AutomationProperties.NameProperty, "目标语言");

      var trigger = new Grid();
      trigger.ColumnDefinitions.Add(new ColumnDefinition());
      trigger.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      Caption = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
      var arrow = new TextBlock { Text = Glyphs.Down, FontFamily = Glyphs.Family, FontSize = 10, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
      arrow.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
      Grid.SetColumn(arrow, 1);
      trigger.Children.Add(Caption);
      trigger.Children.Add(arrow);
      Content = trigger;
      TriggerGrid = trigger;
      Arrow = arrow;

      var body = new StackPanel { Width = 292, UseLayoutRounding = true, SnapsToDevicePixels = true };
      TextOptions.SetTextFormattingMode(body, TextFormattingMode.Display);
      TextElement.SetFontFamily(body, PaperTheme.UiFont);

      var searchRow = new Grid { Margin = new Thickness(0, 0, 0, 7) };
      Search = new TextBox { MaxLength = 80, MinHeight = 32, Padding = new Thickness(9, 5, 9, 5), FontSize = 13 };
      Search.SetValue(AutomationProperties.NameProperty, "搜索语言");
      var hint = new TextBlock { Text = "搜索语言或代码（如 zh-CN / en / ja）…", Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, FontSize = 12 };
      hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
      searchRow.Children.Add(Search);
      searchRow.Children.Add(hint);
      body.Children.Add(searchRow);

      Choices = new ListBox { MaxHeight = 270, BorderThickness = new Thickness(0), Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch };
      Choices.SetValue(AutomationProperties.NameProperty, "语言列表");
      ScrollViewer.SetHorizontalScrollBarVisibility(Choices, ScrollBarVisibility.Disabled);
      ScrollViewer.SetVerticalScrollBarVisibility(Choices, ScrollBarVisibility.Auto);
      Choices.ItemContainerStyle = ChoiceStyle();
      body.Children.Add(Choices);

      Empty = new TextBlock { Text = "未找到匹配语言，可使用下方自定义语言。", FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 10, 8, 10) };
      Empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
      body.Children.Add(Empty);

      Custom = new Button { HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(8, 6, 8, 6), FontSize = 12 };
      Custom.Click += delegate { Commit(Search.Text.Trim()); };
      body.Children.Add(Custom);

      var edge = new Border { Padding = new Thickness(6), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Child = body };
      if (resources != null) edge.Resources.MergedDictionaries.Add(resources);
      edge.SetResourceReference(Border.BackgroundProperty, "POverlay");
      edge.SetResourceReference(Border.BorderBrushProperty, "PLine");
      Edge = edge;

      var shadow = new Border {
        CornerRadius = new CornerRadius(10),
        IsHitTestVisible = false,
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = 0.16 }
      };
      shadow.SetResourceReference(Border.BackgroundProperty, "POverlay");
      var host = new Grid { Margin = new Thickness(8, 2, 8, 14) };
      host.Children.Add(shadow);
      host.Children.Add(Edge);

      Flyout = new Popup { PlacementTarget = this, Placement = PlacementMode.Bottom, HorizontalOffset = -8, VerticalOffset = 2, AllowsTransparency = true, StaysOpen = false, Child = host };
      Flyout.Opened += delegate {
        Search.Text = "";
        Filter();
        Search.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate {
          if (Flyout.IsOpen) { Search.Focus(); Keyboard.Focus(Search); }
        }));
      };
      Search.TextChanged += delegate { hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Filter(); };
      Search.PreviewKeyDown += SearchKeyDown;
      Choices.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
        if (e.Key == Key.Enter || e.Key == Key.Space) { CommitSelected(); e.Handled = true; }
      };
      Choices.PreviewMouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) {
        var item = ItemsControl.ContainerFromElement(Choices, e.OriginalSource as DependencyObject) as ListBoxItem;
        if (item != null) { Commit((string)item.Tag); e.Handled = true; }
      };
      body.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
        if (e.Key == Key.Escape) { ClosePopup(); Focus(); e.Handled = true; }
      };
      Click += delegate { Flyout.IsOpen = !Flyout.IsOpen; };
      PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
        if (e.Key == Key.Down || e.Key == Key.F4) { Flyout.IsOpen = true; e.Handled = true; }
      };
      IsEnabledChanged += delegate { if (!IsEnabled) ClosePopup(); };
      Loaded += delegate { AttachOwner(); };
      Unloaded += delegate { ClosePopup(); DetachOwner(); };
      UpdateCaption();
    }

    public void UsePaper(bool chip, string prefix) {
      Arrow.Text = Glyphs.Down;
      Arrow.FontFamily = Glyphs.Family;
      Arrow.FontSize = 10;
      Arrow.Margin = new Thickness(6, 1, 0, 0);
      Caption.FontSize = 12.5;
      if (chip) {
        TriggerGrid.Children.Clear();
        PrefixText = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        PrefixText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(PrefixText);
        row.Children.Add(Caption);
        row.Children.Add(Arrow);
        Content = row;
        Prefix = prefix;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        Padding = new Thickness(7, 0, 7, 0);
        MinHeight = 28;
        Height = 28;
        HorizontalAlignment = HorizontalAlignment.Left;
        HorizontalContentAlignment = HorizontalAlignment.Left;
      } else {
        SetResourceReference(BackgroundProperty, "PSurface");
        SetResourceReference(BorderBrushProperty, "PLineStrong");
        BorderThickness = new Thickness(1);
        Padding = new Thickness(11, 0, 12, 0);
        MinHeight = 32;
        Height = 32;
      }
    }

    static Style ChoiceStyle() {
      var style = new Style(typeof(ListBoxItem));
      style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(9, 6, 9, 6)));
      style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
      var template = new ControlTemplate(typeof(ListBoxItem));
      var border = new FrameworkElementFactory(typeof(Border));
      border.Name = "ChoiceBorder";
      border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
      border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
      border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
      var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
      border.AppendChild(presenter);
      template.VisualTree = border;
      var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
      hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Hover"), "ChoiceBorder"));
      template.Triggers.Add(hover);
      var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
      selected.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Hover"), "ChoiceBorder"));
      template.Triggers.Add(selected);
      style.Setters.Add(new Setter(Control.TemplateProperty, template));
      return style;
    }

    void Filter() {
      string query = Search.Text.Trim();
      Choices.Items.Clear();
      var automatic = new LanguageOption("auto", CurrentAutoLabel, "", "auto automatic 自动 默认 中英互译");
      if (automatic.Matches(query)) AddChoice(automatic);
      foreach (var option in LanguageCatalog.All) {
        if (option.Matches(query)) AddChoice(option);
      }
      var existing = LanguageCatalog.Find(CurrentValue);
      if (CurrentValue != "auto" && existing == null) {
        var custom = new LanguageOption(CurrentValue, CurrentValue, "自定义语言", "custom");
        if (custom.Matches(query)) AddChoice(custom);
      }
      Empty.Visibility = Choices.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
      Custom.Visibility = LanguageCatalog.ValidValue(query) ? Visibility.Visible : Visibility.Collapsed;
      Custom.Content = new TextBlock { Text = "使用自定义语言：" + query, TextTrimming = TextTrimming.CharacterEllipsis };
      if (Choices.Items.Count > 0) {
        ListBoxItem selected = Choices.Items.Cast<ListBoxItem>().FirstOrDefault(delegate(ListBoxItem item) { return (string)item.Tag == CurrentValue; });
        Choices.SelectedItem = selected ?? Choices.Items[0];
        Choices.ScrollIntoView(Choices.SelectedItem);
      }
    }

    void AddChoice(LanguageOption option) {
      var label = new StackPanel();
      var title = new TextBlock { Text = option.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
      title.SetResourceReference(TextBlock.ForegroundProperty, option.Value == CurrentValue ? "Accent" : "Ink");
      label.Children.Add(title);
      if (option.NativeName.Length > 0) {
        var subtitle = new TextBlock { Text = option.NativeName, FontSize = 11, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        label.Children.Add(subtitle);
      }
      var item = new ListBoxItem { Content = label, Tag = option.Value };
      Choices.Items.Add(item);
    }

    void SearchKeyDown(object sender, KeyEventArgs e) {
      if (e.Key == Key.Down || e.Key == Key.Up) {
        if (Choices.Items.Count > 0) {
          int next = Choices.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
          Choices.SelectedIndex = Math.Max(0, Math.Min(Choices.Items.Count - 1, next));
          Choices.ScrollIntoView(Choices.SelectedItem);
        }
        e.Handled = true;
      } else if (e.Key == Key.Enter) {
        if (Choices.Items.Count > 0) CommitSelected();
        else Commit(Search.Text.Trim());
        e.Handled = true;
      }
    }

    void CommitSelected() {
      var item = Choices.SelectedItem as ListBoxItem;
      if (item != null) Commit((string)item.Tag);
    }

    void Commit(string value) {
      if (!LanguageCatalog.ValidValue(value)) return;
      SetValue(value);
      ClosePopup();
      Focus();
    }

    public void SetValue(string value) {
      string next = LanguageCatalog.ValidValue(value) ? value.Trim() : "auto";
      var found = LanguageCatalog.Find(next);
      if (found != null) next = found.Value;
      bool changed = !string.Equals(next, CurrentValue, StringComparison.OrdinalIgnoreCase);
      CurrentValue = next;
      UpdateCaption();
      var handler = ValueChanged;
      if (changed && handler != null) handler(CurrentValue);
    }

    void UpdateCaption() {
      var option = LanguageCatalog.Find(CurrentValue);
      Caption.Text = CurrentValue == "auto" ? CurrentAutoLabel : (option != null ? option.Name : CurrentValue);
      ToolTip = Caption.Text + " · 点击切换目标语言";
    }

    public void ClosePopup() {
      Flyout.IsOpen = false;
    }

    void AttachOwner() {
      var owner = Window.GetWindow(this);
      if (owner == Owner) return;
      DetachOwner();
      Owner = owner;
      if (Owner == null) return;
      Owner.LocationChanged += OwnerMoved;
      Owner.SizeChanged += OwnerSized;
      Owner.IsVisibleChanged += OwnerVisible;
      Owner.Closed += OwnerClosed;
    }

    void DetachOwner() {
      if (Owner == null) return;
      Owner.LocationChanged -= OwnerMoved;
      Owner.SizeChanged -= OwnerSized;
      Owner.IsVisibleChanged -= OwnerVisible;
      Owner.Closed -= OwnerClosed;
      Owner = null;
    }

    void OwnerMoved(object sender, EventArgs e) { ClosePopup(); }
    void OwnerSized(object sender, SizeChangedEventArgs e) { ClosePopup(); }
    void OwnerVisible(object sender, DependencyPropertyChangedEventArgs e) { if (Owner != null && !Owner.IsVisible) ClosePopup(); }
    void OwnerClosed(object sender, EventArgs e) { ClosePopup(); DetachOwner(); }
  }
}
