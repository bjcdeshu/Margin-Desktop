using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using MarginDesktop.Contracts;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using T = MarginDesktop.UI.PaperTheme;

namespace MarginDesktop.UI {
  // Ultra-lightweight, non-activating, click-through Quiet Paper micro-pill for
  // Triple-Space / Alt+I / Ctrl+Alt+I in-place input translation feedback.
  // - WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT: NEVER steals focus,
  //   NEVER interrupts Chinese IME composition, NEVER eats clicks.
  // - StartAllBack safe: clamps below top auto-hide strip and stays tiny & transient.
  // - Zero idle CPU/GPU: pulse animation runs ONLY while Translating & visible.
  public sealed class InputStatusPillWindow : IDisposable {
    public const double Gutter = 8;

    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_TRANSPARENT = 0x00000020;
    const int WS_EX_NOACTIVATE = 0x08000000;
    const uint SWP_NOSIZE = 0x0001;
    const uint SWP_NOZORDER = 0x0004;
    const uint SWP_NOACTIVATE = 0x0010;

    public readonly Window Window;

    readonly ResourceDictionary Resources;
    readonly DispatcherTimer AutoHideTimer;
    readonly Border AccentBar;
    readonly Grid IconHost;
    readonly Ellipse PulseDot;
    readonly ContentControl StateGlyph;
    readonly TextBlock StatusLabel;
    readonly WindowShell Shell;

    bool PulseRunning;
    bool Disposed;

    public bool IsVisible { get { return !Disposed && Window.IsVisible; } }

    public InputStatusPillWindow() {
      Resources = PaperStyles.Resources();
      Window = PaperStyles.CreateWindowBase(220, 44, true, false);
      Window.Title = "Margin Desktop · 译写状态";
      Window.Topmost = true;
      Window.ShowActivated = false;
      Window.Focusable = false;
      Window.IsHitTestVisible = false;
      PaperStyles.Prepare(Window, Resources);

      Window.SourceInitialized += delegate {
        IntPtr hwnd = UiNative.Handle(Window);
        int exStyle = UiNative.GetWindowLong(hwnd, GWL_EXSTYLE);
        exStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT;
        UiNative.SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
      };

      var row = new StackPanel {
        Orientation = Orientation.Horizontal,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(10, 6, 13, 6),
        IsHitTestVisible = false
      };

      AccentBar = new Border {
        Width = 2.5,
        Height = 13,
        CornerRadius = new CornerRadius(1.25),
        Background = T.MarginRule,
        Margin = new Thickness(0, 0, 8, 0),
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false
      };
      row.Children.Add(AccentBar);

      IconHost = new Grid {
        Width = 14,
        Height = 14,
        Margin = new Thickness(0, 0, 7, 0),
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false
      };

      PulseDot = new Ellipse {
        Width = 7,
        Height = 7,
        Fill = T.Accent,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Visible,
        IsHitTestVisible = false
      };
      IconHost.Children.Add(PulseDot);

      StateGlyph = new ContentControl {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
        Focusable = false,
        IsHitTestVisible = false
      };
      IconHost.Children.Add(StateGlyph);
      row.Children.Add(IconHost);

      StatusLabel = new TextBlock {
        Text = "正在译写… · Esc 取消",
        FontFamily = T.UiFont,
        FontSize = 12.5,
        Foreground = T.Ink,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxWidth = 340,
        IsHitTestVisible = false
      };
      row.Children.Add(StatusLabel);

      Shell = PaperStyles.Shell(row, 16, Gutter, true);
      Shell.IsHitTestVisible = false;
      Window.Content = Shell;

      AutoHideTimer = new DispatcherTimer(DispatcherPriority.Normal, Window.Dispatcher);
      AutoHideTimer.Tick += delegate {
        AutoHideTimer.Stop();
        HidePillInternal();
      };

      MeasureAndSize();
    }

    public void ShowTranslating(PhysicalPoint anchor, string statusText) {
      RunOnUiThread(delegate {
        if (Disposed) return;
        AutoHideTimer.Stop();
        string text = string.IsNullOrWhiteSpace(statusText) ? "正在译写… · Esc 取消" : statusText.Trim();
        AccentBar.Background = T.MarginRule;
        Shell.Face.BorderBrush = T.AccentBorder;
        PulseDot.Fill = T.Accent;
        PulseDot.Visibility = Visibility.Visible;
        StateGlyph.Visibility = Visibility.Collapsed;
        StatusLabel.Foreground = T.Ink;
        StatusLabel.Text = text;

        PresentAtAnchor(anchor, true);
      });
    }

    public void ShowSuccess(PhysicalPoint anchor, string text, int durationMs) {
      RunOnUiThread(delegate {
        if (Disposed) return;
        AutoHideTimer.Stop();
        string msg = string.IsNullOrWhiteSpace(text) ? "已译写 · Ctrl+Z 撤回" : text.Trim();
        AccentBar.Background = T.Success;
        Shell.Face.BorderBrush = T.Edge;
        PulseDot.Visibility = Visibility.Collapsed;
        SetPulse(false);
        StateGlyph.Content = Glyphs.Icon(Glyphs.Check, 12.5, T.Success);
        StateGlyph.Visibility = Visibility.Visible;
        StatusLabel.Foreground = T.Ink;
        StatusLabel.Text = msg;

        PresentAtAnchor(anchor, false);
        int delay = durationMs > 0 ? durationMs : 1300;
        AutoHideTimer.Interval = TimeSpan.FromMilliseconds(delay);
        AutoHideTimer.Start();
      });
    }

    public void ShowFailure(PhysicalPoint anchor, string text, int durationMs) {
      RunOnUiThread(delegate {
        if (Disposed) return;
        AutoHideTimer.Stop();
        string msg = string.IsNullOrWhiteSpace(text) ? "译写已取消" : text.Trim();
        AccentBar.Background = T.Danger;
        Shell.Face.BorderBrush = T.AccentBorder;
        PulseDot.Visibility = Visibility.Collapsed;
        SetPulse(false);
        StateGlyph.Content = Glyphs.Icon(Glyphs.Warning, 12.5, T.Danger);
        StateGlyph.Visibility = Visibility.Visible;
        StatusLabel.Foreground = T.Ink;
        StatusLabel.Text = msg;

        PresentAtAnchor(anchor, false);
        int delay = durationMs > 0 ? durationMs : 2200;
        AutoHideTimer.Interval = TimeSpan.FromMilliseconds(delay);
        AutoHideTimer.Start();
      });
    }

    internal void SetStateForPreview(string statusText) {
      if (Disposed) return;
      AutoHideTimer.Stop();
      SetPulse(false);
      AccentBar.Background = T.MarginRule;
      Shell.Face.BorderBrush = T.AccentBorder;
      PulseDot.Fill = T.Accent;
      PulseDot.Visibility = Visibility.Visible;
      StateGlyph.Visibility = Visibility.Collapsed;
      StatusLabel.Foreground = T.Ink;
      StatusLabel.Text = string.IsNullOrWhiteSpace(statusText) ? "正在译写… · Esc 取消" : statusText.Trim();
      MeasureAndSize();
    }

    public void HidePill() {
      RunOnUiThread(HidePillInternal);
    }

    void HidePillInternal() {
      if (Disposed) return;
      AutoHideTimer.Stop();
      SetPulse(false);
      UiNative.HideAnimated(Window, true);
    }

    void PresentAtAnchor(PhysicalPoint anchor, bool animatePulse) {
      MeasureAndSize();
      UiNative.ShowAnimated(Window, true);
      Window.UpdateLayout();
      PlaceNearAnchor(anchor);
      UiNative.PresentNoActivate(Window);
      SetPulse(animatePulse);
    }

    void MeasureAndSize() {
      Shell.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
      double w = Math.Ceiling(Shell.DesiredSize.Width);
      double h = Math.Ceiling(Shell.DesiredSize.Height);
      if (w > 20) Window.Width = w;
      if (h > 20) Window.Height = h;
    }

    void PlaceNearAnchor(PhysicalPoint anchor) {
      int ax = anchor.X;
      int ay = anchor.Y;
      if (ax == 0 && ay == 0) {
        UiNative.NativePoint cursor;
        if (UiNative.GetCursorPos(out cursor)) {
          ax = cursor.X;
          ay = cursor.Y;
        }
      }

      IntPtr hwnd = UiNative.Handle(Window);
      Window.WindowStartupLocation = WindowStartupLocation.Manual;
      // Move onto anchor monitor first so Per-Monitor DPI v2 scale settles before measuring.
      UiNative.SetWindowPos(hwnd, IntPtr.Zero, ax, ay, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
      Window.UpdateLayout();

      double scale = UiNative.Scale(Window);
      if (scale <= 0) scale = 1.0;

      var screen = Forms.Screen.FromPoint(new Drawing.Point(ax, ay));
      var area = screen.WorkingArea;
      var bounds = screen.Bounds;
      int topClearance = (area.Top == bounds.Top) ? Math.Max(8, (int)Math.Round(8 * scale)) : 0;
      if (topClearance > 0 && area.Height > topClearance + 100) {
        area = new Drawing.Rectangle(area.Left, area.Top + topClearance, area.Width, area.Height - topClearance);
      }

      UiNative.NativeRect actual;
      UiNative.GetWindowRect(hwnd, out actual);
      int width = Math.Max(1, actual.Right - actual.Left);
      int height = Math.Max(1, actual.Bottom - actual.Top);
      int gap = Math.Max(6, (int)Math.Round(10 * scale));
      int shadow = Math.Max(0, (int)Math.Round(Gutter * scale));

      // Float quietly above the caret/cursor line; flip below if near the top edge.
      int nx = ax - width / 2;
      int ny = ay - height - gap + shadow;
      if (ny < area.Top + gap - shadow) {
        ny = ay + gap + Math.Max(16, (int)Math.Round(20 * scale)) - shadow;
      }

      int minX = area.Left + gap - shadow;
      int maxX = Math.Max(minX, area.Right - width - gap + shadow);
      int minY = area.Top + gap - shadow;
      int maxY = Math.Max(minY, area.Bottom - height - gap + shadow);
      nx = Math.Max(minX, Math.Min(nx, maxX));
      ny = Math.Max(minY, Math.Min(ny, maxY));

      UiNative.SetWindowPos(hwnd, IntPtr.Zero, nx, ny, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    void SetPulse(bool on) {
      bool animate = on && UiNative.AnimationsEnabled && SystemParameters.ClientAreaAnimation;
      if (animate == PulseRunning) return;
      PulseRunning = animate;
      if (!animate) {
        PulseDot.BeginAnimation(UIElement.OpacityProperty, null);
        PulseDot.Opacity = 1.0;
        return;
      }
      PulseDot.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, 0.28, new Duration(TimeSpan.FromMilliseconds(620))) {
        AutoReverse = true,
        RepeatBehavior = RepeatBehavior.Forever,
        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
      });
    }

    void RunOnUiThread(Action action) {
      if (action == null || Disposed) return;
      if (Window.Dispatcher.CheckAccess()) {
        action();
      } else {
        try { Window.Dispatcher.BeginInvoke(action); } catch { }
      }
    }

    public void Dispose() {
      if (Disposed) return;
      Disposed = true;
      Action cleanup = delegate {
        AutoHideTimer.Stop();
        SetPulse(false);
        try { Window.Hide(); } catch { }
        try { Window.Close(); } catch { }
      };
      if (Window.Dispatcher.CheckAccess()) {
        cleanup();
      } else {
        try { Window.Dispatcher.BeginInvoke(cleanup); } catch { }
      }
    }
  }
}
