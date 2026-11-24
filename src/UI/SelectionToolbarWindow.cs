using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using MarginDesktop.Contracts;
using T = MarginDesktop.UI.PaperTheme;

namespace MarginDesktop.UI {
  // Non-activating floating Quiet Paper pill on mouse text selection:
  // [ Margin rule | 翻译 | 解释 | 总结 | 设置 ]
  // Uses WS_EX_NOACTIVATE so it NEVER steals focus from the user's app.
  public sealed class SelectionToolbarWindow {
    public const double Gutter = 8;

    public readonly Window Window;
    public event Action<string> ActionChosen;
    public event Action<TranslationActionKind> ActionKindChosen;
    public event Action SettingsRequested;

    readonly ResourceDictionary Resources;

    public SelectionToolbarWindow() {
      Resources = PaperStyles.Resources();
      Window = PaperStyles.CreateWindowBase(260, 48, true, false);
      Window.Title = "Margin Desktop · 划词浮条";
      Window.Topmost = true;
      PaperStyles.Prepare(Window, Resources);

      var row = new StackPanel {
        Orientation = Orientation.Horizontal,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(4, 3, 4, 3),
        Background = Brushes.Transparent
      };

      // Signature Margin vermilion-terracotta accent bar + tactile drag handle
      var grip = new Border {
        Width = 14,
        Height = 28,
        Background = Brushes.Transparent,
        Cursor = Cursors.SizeAll,
        ToolTip = "拖动浮条",
        Child = BuildMarginHandle()
      };
      grip.SetValue(AutomationProperties.NameProperty, "拖动浮条");
      grip.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
        e.Handled = true;
        TryDrag();
      };
      row.Children.Add(grip);

      row.Children.Add(PaperStyles.ToolbarButton(Glyphs.Translate, "翻译", delegate { RaiseAction("translate"); }, "翻译所选文字"));
      row.Children.Add(PaperStyles.ToolbarButton(Glyphs.Explain, "解释", delegate { RaiseAction("explain"); }, "解释所选概念"));
      row.Children.Add(PaperStyles.ToolbarButton(Glyphs.Summarize, "总结", delegate { RaiseAction("summarize"); }, "提炼重点总结"));

      row.Children.Add(new Border {
        Width = 1,
        Height = 16,
        Background = T.Line,
        Margin = new Thickness(4, 0, 3, 0),
        VerticalAlignment = VerticalAlignment.Center
      });

      var settings = PaperStyles.IconButton(Glyphs.Settings, delegate {
        var handler = SettingsRequested;
        if (handler != null) handler();
      }, "打开 Margin Studio 设置", 14);
      settings.Foreground = T.Muted;
      row.Children.Add(settings);

      row.MouseLeftButtonDown += delegate { TryDrag(); };

      var shell = PaperStyles.Shell(row, 11, Gutter, true);
      Window.Content = shell;
      shell.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
      Window.Width = Math.Ceiling(shell.DesiredSize.Width);
      Window.Height = Math.Ceiling(shell.DesiredSize.Height);
    }

    static UIElement BuildMarginHandle() {
      var grid = new Grid { Width = 10, Height = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
      grid.Children.Add(new Border {
        Width = 2.5,
        Height = 14,
        CornerRadius = new CornerRadius(1.25),
        Background = T.MarginRule,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
      });
      return grid;
    }

    void RaiseAction(string action) {
      Hide(false);
      var handler = ActionChosen;
      if (handler != null) handler(action);
      var kindHandler = ActionKindChosen;
      if (kindHandler != null) {
        TranslationActionKind kind = action == "explain" ? TranslationActionKind.Explain
          : (action == "summarize" ? TranslationActionKind.Summarize : TranslationActionKind.Translate);
        kindHandler(kind);
      }
    }

    void TryDrag() {
      try { Window.DragMove(); } catch { }
    }

    public bool IsVisible { get { return Window.IsVisible; } }

    public void ShowAt(PhysicalPoint pt) {
      ShowAt(pt.X, pt.Y);
    }

    public void ShowAt(int physicalX, int physicalY) {
      UiNative.ShowAnimated(Window, true);
      Window.UpdateLayout();
      UiNative.PlaceToolbar(Window, physicalX, physicalY, Gutter);
      UiNative.PresentNoActivate(Window);
    }

    public void Hide(bool animate) {
      UiNative.HideAnimated(Window, animate);
    }

    public bool ContainsScreenPoint(int x, int y) {
      return UiNative.ContainsScreenPoint(Window, x, y);
    }
  }
}
