using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using T = MarginDesktop.UI.PaperTheme;

namespace MarginDesktop.UI {
  public sealed class WindowShell : Grid {
    public Border Face;

    public void SetContentOpacity(double value) {
      Opacity = Math.Max(0.2, Math.Min(1.0, value));
      // Subpixel ClearType is only crisp over an opaque content surface.
      if (Face != null) {
        RenderOptions.SetClearTypeHint(Face, Opacity >= 1.0 ? ClearTypeHint.Enabled : ClearTypeHint.Auto);
      }
    }
  }

  public static class PaperStyles {
    public static ResourceDictionary Resources() {
      var resources = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(ControlStyles.BuildMarkup());
      resources["PInk"] = T.Ink;
      resources["PInk2"] = T.InkSecondary;
      resources["PMuted"] = T.Muted;
      resources["PFaint"] = T.Faint;
      resources["PCanvas"] = T.Canvas;
      resources["PSurface"] = T.Surface;
      resources["PSunken"] = T.Sunken;
      resources["POverlay"] = T.Overlay;
      resources["PHover"] = T.Hover;
      resources["PPressed"] = T.Pressed;
      resources["PLine"] = T.Line;
      resources["PLineStrong"] = T.LineStrong;
      resources["PAccent"] = T.Accent;
      resources["PAccentText"] = T.AccentText;
      resources["PAccentStrong"] = T.AccentStrong;
      resources["PAccentTint"] = T.AccentTint;
      resources["PAccentBorder"] = T.AccentBorder;
      resources["PMarginRule"] = T.MarginRule;
      resources["POnAccent"] = T.OnAccent;
      resources["PBronze"] = T.Bronze;
      resources["PBronzeTint"] = T.BronzeTint;
      resources["PDanger"] = T.Danger;
      resources["PSuccess"] = T.Success;

      // Shared aliases for LanguagePicker / OpacityControl.
      resources["Ink"] = T.Ink;
      resources["Muted"] = T.Muted;
      resources["Surface"] = T.Overlay;
      resources["Soft"] = T.Sunken;
      resources["Line"] = T.Line;
      resources["Hover"] = T.Hover;
      resources["Accent"] = T.AccentText;
      resources["Tint"] = T.AccentTint;
      return resources;
    }

    public static void Prepare(Window window, ResourceDictionary resources) {
      window.Resources.MergedDictionaries.Add(resources);
      window.FontFamily = T.UiFont;
      window.FontSize = T.Body;
      window.Foreground = T.Ink;
      window.UseLayoutRounding = true;
      window.SnapsToDevicePixels = true;
      TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
      TextOptions.SetTextRenderingMode(window, TextRenderingMode.Auto);
      var icon = BrandIcon.Create();
      if (icon != null && icon.WindowImage != null) window.Icon = icon.WindowImage;
    }

    public static Window CreateWindowBase(double width, double height, bool noActivate, bool showInTaskbar) {
      var w = new Window {
        Width = width,
        Height = height,
        WindowStyle = WindowStyle.None,
        AllowsTransparency = true,
        Background = Brushes.Transparent,
        ShowInTaskbar = showInTaskbar,
        Topmost = false,
        ShowActivated = !noActivate,
        WindowStartupLocation = WindowStartupLocation.Manual,
        ResizeMode = ResizeMode.NoResize,
        FontFamily = T.UiFont,
        Foreground = T.Ink,
        UseLayoutRounding = true,
        SnapsToDevicePixels = true
      };
      w.SourceInitialized += delegate {
        if (!showInTaskbar) UiNative.ApplyToolWindowStyle(w, noActivate);
      };
      return w;
    }

    // Two empty shadow silhouettes keep WPF text completely outside DropShadowEffect.
    public static WindowShell Shell(UIElement child, double radius, double gutter, bool compact) {
      var shell = new WindowShell { Margin = new Thickness(gutter), UseLayoutRounding = true, SnapsToDevicePixels = true };
      var shadows = new Grid { IsHitTestVisible = false, CacheMode = new BitmapCache() };
      shadows.Children.Add(Silhouette(radius, compact ? 9 : 16, compact ? 2 : 4, T.ShadowAmbient));
      shadows.Children.Add(Silhouette(radius, compact ? 2 : 3, 1, T.ShadowKey));
      shell.Children.Add(shadows);
      shell.Face = new Border {
        Background = T.Surface,
        BorderBrush = T.Edge,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(radius),
        Child = child,
        UseLayoutRounding = true,
        SnapsToDevicePixels = true
      };
      shell.Children.Add(shell.Face);
      shell.SetContentOpacity(1.0);
      return shell;
    }

    public static WindowShell Shell(UIElement child, double radius, double gutter) {
      return Shell(child, radius, gutter, false);
    }

    static Border Silhouette(double radius, double blur, double depth, ThemeNumber strength) {
      var effect = new DropShadowEffect {
        BlurRadius = blur,
        ShadowDepth = depth,
        Direction = 270,
        Color = Colors.Black,
        RenderingBias = RenderingBias.Quality
      };
      BindingOperations.SetBinding(effect, DropShadowEffect.OpacityProperty, new Binding("Value") { Source = strength });
      return new Border { Background = T.Surface, CornerRadius = new CornerRadius(radius), IsHitTestVisible = false, Effect = effect };
    }

    public static TextBlock Text(string text, double size, Brush color, bool wrap) {
      var block = new TextBlock { Text = text ?? "", FontSize = size, Foreground = color, VerticalAlignment = VerticalAlignment.Center };
      if (wrap) {
        block.TextWrapping = TextWrapping.Wrap;
        block.LineHeight = Math.Round(size * 1.48);
        block.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
      } else {
        block.TextWrapping = TextWrapping.NoWrap;
        block.TextTrimming = TextTrimming.CharacterEllipsis;
      }
      return block;
    }

    public static TextBlock Text(string text, double size, Brush color) {
      return Text(text, size, color, false);
    }

    public static TextBlock Strong(string text, double size) {
      var block = Text(text, size, T.Ink, false);
      block.FontFamily = T.StrongFont;
      block.FontWeight = FontWeights.SemiBold;
      return block;
    }

    public static TextBlock SerifHeading(string text, double size) {
      var block = Text(text, size, T.Ink, false);
      block.FontFamily = T.SerifFont;
      block.FontWeight = FontWeights.Medium;
      return block;
    }

    public static Border Badge(string text, Brush background, Brush foreground) {
      var label = new TextBlock {
        Text = text ?? "",
        FontSize = 11,
        Foreground = foreground,
        FontFamily = T.StrongFont,
        FontWeight = FontWeights.Medium,
        VerticalAlignment = VerticalAlignment.Center
      };
      return new Border {
        Background = background,
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(7, 2, 7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = label
      };
    }

    static Button Make(string styleKey, object content, Action click, string help) {
      var button = new Button { Content = content };
      button.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
      if (help != null) {
        button.ToolTip = help;
        button.SetValue(AutomationProperties.NameProperty, help);
      }
      button.Click += delegate { if (click != null) click(); };
      return button;
    }

    public static Button IconButton(string glyph, Action click, string help, double glyphSize) {
      return Make("PIconButton", Glyphs.Icon(glyph, glyphSize), click, help);
    }

    public static Button IconButton(string glyph, Action click, string help) {
      return Make("PIconButton", Glyphs.Icon(glyph, 15), click, help);
    }

    public static Button IconButton(FrameworkElement icon, Action click, string help) {
      return Make("PIconButton", icon, click, help);
    }

    public static StackPanel Label(string glyph, string text, double glyphSize) {
      var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      var icon = Glyphs.Icon(glyph, glyphSize);
      icon.Margin = new Thickness(0, 0, 5, 0);
      row.Children.Add(icon);
      row.Children.Add(new TextBlock { Text = text ?? "", VerticalAlignment = VerticalAlignment.Center });
      return row;
    }

    public static Button TextButton(string glyph, string text, Action click, string help) {
      return Make("PTextButton", Label(glyph, text, 13), click, help);
    }

    public static Button Primary(object content, Action click, string help) {
      return Make("PPrimary", content, click, help);
    }

    public static Button Outline(object content, Action click, string help) {
      return Make("POutline", content, click, help);
    }

    public static Button Plain(object content, Action click, string help) {
      return Make("PTextButton", content, click, help);
    }

    public static Button PillAccent(string glyph, string text, Action click, string help) {
      return Make("PPillAccent", Label(glyph, text, 12), click, help);
    }

    public static Button PillSubtle(string glyph, string text, Action click, string help) {
      return Make("PPillSubtle", Label(glyph, text, 12), click, help);
    }

    public static Button ToolbarButton(string glyph, string text, Action click, string help) {
      var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      var icon = Glyphs.Icon(glyph, 14, T.InkSecondary);
      icon.Margin = new Thickness(0, 0, 5, 0);
      row.Children.Add(icon);
      row.Children.Add(new TextBlock { Text = text ?? "", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
      return Make("PToolbarButton", row, click, help);
    }

    public static Border Hairline(bool vertical) {
      var line = new Border { Background = T.Line, SnapsToDevicePixels = true, IsHitTestVisible = false };
      if (vertical) line.Width = 1;
      else line.Height = 1;
      return line;
    }

    public static Border Hairline() {
      return Hairline(false);
    }

    public static Border MarginAccentRule(double height) {
      return new Border {
        Width = 2.5,
        Height = height,
        CornerRadius = new CornerRadius(1.25),
        Background = T.MarginRule,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false
      };
    }

    public static Border MakeAlert(out TextBlock text) {
      text = new TextBlock {
        FontSize = T.Body,
        Foreground = T.Ink,
        TextWrapping = TextWrapping.Wrap,
        LineHeight = 20,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        VerticalAlignment = VerticalAlignment.Center
      };
      var row = new DockPanel { LastChildFill = true };
      var icon = Glyphs.Icon(Glyphs.Warning, 15, T.Danger);
      icon.Margin = new Thickness(0, 2, 10, 0);
      icon.VerticalAlignment = VerticalAlignment.Top;
      DockPanel.SetDock(icon, Dock.Left);
      row.Children.Add(icon);
      row.Children.Add(text);
      return new Border {
        Background = T.DangerTint,
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 9, 14, 9),
        Child = row,
        Visibility = Visibility.Collapsed
      };
    }

    public static void ForwardWheel(System.Windows.Controls.Primitives.TextBoxBase inner, ScrollViewer outer) {
      if (inner == null || outer == null) return;
      inner.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e) {
        bool up = e.Delta > 0;
        bool innerCanScroll = inner.ExtentHeight > inner.ViewportHeight + 1 &&
          (up ? inner.VerticalOffset > 0 : inner.VerticalOffset + inner.ViewportHeight < inner.ExtentHeight - 1);
        if (innerCanScroll) return;
        e.Handled = true;
        outer.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) {
          RoutedEvent = UIElement.MouseWheelEvent,
          Source = inner
        });
      };
    }
  }
}
