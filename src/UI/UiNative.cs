using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MarginDesktop.Contracts;
using Forms = System.Windows.Forms;

namespace MarginDesktop.UI {
  // Non-rude Win32 & Per-Monitor DPI v2 window helpers for Margin Desktop.
  // - WS_EX_NOACTIVATE for passive toolbars (zero focus steal).
  // - StartAllBack top auto-hide taskbar safe: never pins topmost unless user pins,
  //   keeps top edge clear of top taskbar trigger strip, uses one-shot Present().
  // - Exact 4-edge + 4-corner native WM_NCHITTEST resize for borderless layered WPF windows.
  // - Smart non-overlapping placement next to screen-region Rect (right or bottom edge).
  public static class UiNative {
    public static bool AnimationsEnabled = true;

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeRect {
      public int Left;
      public int Top;
      public int Right;
      public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativePoint {
      public int X;
      public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MinMaxInfo {
      public NativePoint Reserved;
      public NativePoint MaxSize;
      public NativePoint MaxPosition;
      public NativePoint MinTrackSize;
      public NativePoint MaxTrackSize;
    }

    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out NativeRect r);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out NativePoint p);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);

    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_NOACTIVATE = 0x08000000;
    const uint SWP_NOSIZE = 0x0001;
    const uint SWP_NOMOVE = 0x0002;
    const uint SWP_NOZORDER = 0x0004;
    const uint SWP_NOACTIVATE = 0x0010;
    const uint SWP_NOOWNERZORDER = 0x0200;

    public static IntPtr Handle(Window w) {
      return new WindowInteropHelper(w).EnsureHandle();
    }

    public static void ApplyToolWindowStyle(Window w, bool noActivate) {
      IntPtr h = Handle(w);
      int style = GetWindowLong(h, GWL_EXSTYLE);
      style |= WS_EX_TOOLWINDOW;
      if (noActivate) style |= WS_EX_NOACTIVATE;
      SetWindowLong(h, GWL_EXSTYLE, style);
    }

    public static bool ContainsScreenPoint(Window w, int x, int y) {
      if (w == null || !w.IsVisible) return false;
      NativeRect r;
      if (!GetWindowRect(Handle(w), out r)) return false;
      return x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;
    }

    public static double Scale(Window w) {
      try {
        IntPtr h = Handle(w);
        if (h != IntPtr.Zero) {
          uint dpi = GetDpiForWindow(h);
          if (dpi > 0) return dpi / 96.0;
        }
      } catch (EntryPointNotFoundException) { }
      var source = PresentationSource.FromVisual(w);
      if (source != null && source.CompositionTarget != null) {
        return source.CompositionTarget.TransformToDevice.M11;
      }
      return 1.0;
    }

    // Reserve a small top clearance when a monitor's working area starts at the very top
    // (common with StartAllBack top auto-hide taskbar) so floating cards never block trigger strip.
    static System.Drawing.Rectangle SafeWorkArea(Forms.Screen screen, double scale) {
      var area = screen.WorkingArea;
      var bounds = screen.Bounds;
      int topMargin = (area.Top == bounds.Top) ? Math.Max(6, (int)Math.Round(6 * scale)) : 0;
      if (topMargin > 0 && area.Height > topMargin + 120) {
        return new System.Drawing.Rectangle(area.Left, area.Top + topMargin, area.Width, area.Height - topMargin);
      }
      return area;
    }

    // One-shot native raise that leaves an unpinned window in the normal z-order band
    // (so StartAllBack auto-hide taskbar and fullscreen apps are never blocked).
    public static void Present(Window w, bool activate) {
      if (w == null) return;
      if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
      if (!w.IsVisible) w.Show();
      IntPtr h = Handle(w);
      bool pinned = w.Topmost;
      const uint flags = SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
      SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, flags); // HWND_TOPMOST
      if (!pinned) SetWindowPos(h, new IntPtr(-2), 0, 0, 0, 0, flags); // HWND_NOTOPMOST
      if (activate) w.Activate();
    }

    public static void PresentNoActivate(Window w) {
      if (w == null) return;
      if (!w.IsVisible) w.Show();
      IntPtr h = Handle(w);
      const uint flags = SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
      SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, flags);
    }

    public static void PlaceToolbar(Window w, PhysicalPoint pt, double shadowGutterDip) {
      PlaceToolbar(w, pt.X, pt.Y, shadowGutterDip);
    }

    public static void PlaceBesideRect(Window w, PhysicalRect rect, double shadowGutterDip) {
      PlaceBesideRect(w, new System.Drawing.Rectangle(rect.Left, rect.Top, Math.Max(1, rect.Width), Math.Max(1, rect.Height)), shadowGutterDip);
    }

    public static void PlaceAtPoint(Window w, PhysicalPoint pt, bool centered) {
      PlaceAtPoint(w, pt.X, pt.Y, centered);
    }

    public static void PlaceToolbar(Window w, int physicalX, int physicalY, double shadowGutterDip) {
      IntPtr h = Handle(w);
      w.WindowStartupLocation = WindowStartupLocation.Manual;
      SetWindowPos(h, IntPtr.Zero, physicalX, physicalY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
      w.UpdateLayout();
      double scale = Scale(w);
      var screen = Forms.Screen.FromPoint(new System.Drawing.Point(physicalX, physicalY));
      var area = SafeWorkArea(screen, scale);
      FitToWorkArea(w, area);
      NativeRect actual;
      GetWindowRect(h, out actual);
      int width = actual.Right - actual.Left;
      int height = actual.Bottom - actual.Top;
      int gap = Math.Max(4, (int)Math.Round(8 * scale));
      int shadow = Math.Max(0, (int)Math.Round(shadowGutterDip * scale));
      int nx = physicalX - width + shadow;
      int ny = physicalY + gap - shadow;
      if (ny + height > area.Bottom - gap) ny = physicalY - height - gap + shadow;
      int minX = area.Left + gap;
      int minY = area.Top + gap;
      int maxX = Math.Max(minX, area.Right - width - gap);
      int maxY = Math.Max(minY, area.Bottom - height - gap);
      nx = Math.Max(minX, Math.Min(nx, maxX));
      ny = Math.Max(minY, Math.Min(ny, maxY));
      SetWindowPos(h, IntPtr.Zero, nx, ny, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    // Pure geometry calculation for anchoring a ResultCard beside a selected screen Rect
    // (physical pixels). Preference order:
    //   1. Right edge of selection rect (top-aligned)
    //   2. Bottom edge of selection rect (left-aligned)
    //   3. Left edge of selection rect (top-aligned)
    //   4. Top edge of selection rect (left-aligned)
    //   5. Fallback clamped inside safe work area (only when selection fills nearly entire monitor)
    public static NativePoint ComputeAnchorBesideRect(
      System.Drawing.Rectangle workArea,
      System.Drawing.Rectangle selectionRect,
      int cardWidth,
      int cardHeight,
      int gapPx,
      int shadowPx) {
      int minX = workArea.Left + gapPx - shadowPx;
      int minY = workArea.Top + gapPx - shadowPx;
      int maxX = Math.Max(minX, workArea.Right - cardWidth - gapPx + shadowPx);
      int maxY = Math.Max(minY, workArea.Bottom - cardHeight - gapPx + shadowPx);
      int visibleCardW = Math.Max(1, cardWidth - shadowPx * 2);
      int visibleCardH = Math.Max(1, cardHeight - shadowPx * 2);

      // 1. Right of selection
      if (selectionRect.Right + gapPx + visibleCardW <= workArea.Right - gapPx) {
        int rx = selectionRect.Right + gapPx - shadowPx;
        int ry = Clamp(selectionRect.Top - shadowPx, minY, maxY);
        return new NativePoint { X = rx, Y = ry };
      }

      // 2. Below selection
      if (selectionRect.Bottom + gapPx + visibleCardH <= workArea.Bottom - gapPx) {
        int bx = Clamp(selectionRect.Left - shadowPx, minX, maxX);
        int by = selectionRect.Bottom + gapPx - shadowPx;
        return new NativePoint { X = bx, Y = by };
      }

      // 3. Left of selection
      if (selectionRect.Left - gapPx - visibleCardW >= workArea.Left + gapPx) {
        int lx = selectionRect.Left - gapPx - cardWidth + shadowPx;
        int ly = Clamp(selectionRect.Top - shadowPx, minY, maxY);
        return new NativePoint { X = lx, Y = ly };
      }

      // 4. Above selection
      if (selectionRect.Top - gapPx - visibleCardH >= workArea.Top + gapPx) {
        int tx = Clamp(selectionRect.Left - shadowPx, minX, maxX);
        int ty = selectionRect.Top - gapPx - cardHeight + shadowPx;
        return new NativePoint { X = tx, Y = ty };
      }

      // 5. Fallback: pick whichever side has the most free space
      int spaceRight = workArea.Right - selectionRect.Right;
      int spaceBottom = workArea.Bottom - selectionRect.Bottom;
      int spaceLeft = selectionRect.Left - workArea.Left;
      if (spaceRight >= spaceBottom && spaceRight >= spaceLeft) {
        return new NativePoint { X = maxX, Y = Clamp(selectionRect.Top - shadowPx, minY, maxY) };
      }
      if (spaceBottom >= spaceLeft) {
        return new NativePoint { X = Clamp(selectionRect.Left - shadowPx, minX, maxX), Y = maxY };
      }
      return new NativePoint { X = minX, Y = Clamp(selectionRect.Top - shadowPx, minY, maxY) };
    }

    public static void PlaceBesideRect(Window w, System.Drawing.Rectangle physicalRect, double shadowGutterDip) {
      IntPtr h = Handle(w);
      w.WindowStartupLocation = WindowStartupLocation.Manual;
      int centerX = physicalRect.Left + physicalRect.Width / 2;
      int centerY = physicalRect.Top + physicalRect.Height / 2;
      SetWindowPos(h, IntPtr.Zero, centerX, centerY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
      w.UpdateLayout();
      double scale = Scale(w);
      var screen = Forms.Screen.FromPoint(new System.Drawing.Point(centerX, centerY));
      var area = SafeWorkArea(screen, scale);
      FitToWorkArea(w, area);
      NativeRect actual;
      GetWindowRect(h, out actual);
      int width = actual.Right - actual.Left;
      int height = actual.Bottom - actual.Top;
      int gap = Math.Max(8, (int)Math.Round(12 * scale));
      int shadow = Math.Max(0, (int)Math.Round(shadowGutterDip * scale));
      NativePoint pos = ComputeAnchorBesideRect(area, physicalRect, width, height, gap, shadow);
      SetWindowPos(h, IntPtr.Zero, pos.X, pos.Y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public static void PlaceAtPoint(Window w, int physicalX, int physicalY, bool centered) {
      IntPtr h = Handle(w);
      w.WindowStartupLocation = WindowStartupLocation.Manual;
      SetWindowPos(h, IntPtr.Zero, physicalX, physicalY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
      w.UpdateLayout();
      double scale = Scale(w);
      var screen = Forms.Screen.FromPoint(new System.Drawing.Point(physicalX, physicalY));
      var area = SafeWorkArea(screen, scale);
      FitToWorkArea(w, area);
      NativeRect actual;
      GetWindowRect(h, out actual);
      int width = actual.Right - actual.Left;
      int height = actual.Bottom - actual.Top;
      int gap = Math.Max(8, (int)Math.Round(10 * scale));
      int nx = centered ? area.Left + (area.Width - width) / 2 : physicalX + gap;
      int ny = centered ? area.Top + (area.Height - height) / 2 : physicalY + gap + 4;
      if (!centered && ny + height > area.Bottom - gap) ny = physicalY - height - gap;
      nx = Clamp(nx, area.Left + gap, Math.Max(area.Left + gap, area.Right - width - gap));
      ny = Clamp(ny, area.Top + gap, Math.Max(area.Top + gap, area.Bottom - height - gap));
      SetWindowPos(h, IntPtr.Zero, nx, ny, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public static void KeepOnScreen(Window w) {
      IntPtr h = Handle(w);
      NativeRect r;
      if (!GetWindowRect(h, out r)) return;
      double scale = Scale(w);
      var screen = Forms.Screen.FromRectangle(new System.Drawing.Rectangle(r.Left, r.Top, Math.Max(1, r.Right - r.Left), Math.Max(1, r.Bottom - r.Top)));
      var area = SafeWorkArea(screen, scale);
      FitToWorkArea(w, area);
      GetWindowRect(h, out r);
      int width = r.Right - r.Left;
      int height = r.Bottom - r.Top;
      int x = Clamp(r.Left, area.Left, Math.Max(area.Left, area.Right - width));
      int y = Clamp(r.Top, area.Top, Math.Max(area.Top, area.Bottom - height));
      SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    static void FitToWorkArea(Window w, System.Drawing.Rectangle area) {
      double scale = Scale(w);
      if (scale <= 0) scale = 1.0;
      double maxW = Math.Max(w.MinWidth, area.Width / scale - 16);
      double maxH = Math.Max(w.MinHeight, area.Height / scale - 16);
      if (!double.IsNaN(w.Width) && w.Width > maxW) w.Width = maxW;
      if (!double.IsNaN(w.Height) && w.Height > maxH) w.Height = maxH;
      w.UpdateLayout();
    }

    static int Clamp(int value, int min, int max) {
      if (max < min) return min;
      return value < min ? min : (value > max ? max : value);
    }

    // ---- Native 4-edge + 4-corner Resize for Borderless Layered WPF Windows ----
    public static void EnableResize(Window w, double shadowGutterDip, Action onResize) {
      new ResizeFrame(w, shadowGutterDip, onResize);
    }

    public static int ResizeHitTest(NativeRect r, int x, int y, double scale, double shadowGutterDip) {
      if (x < r.Left || x >= r.Right || y < r.Top || y >= r.Bottom) return 0; // HTNOWHERE
      int edge = Math.Max(1, (int)Math.Ceiling((Math.Max(0, shadowGutterDip) + 5) * scale));
      int corner = Math.Max(edge, (int)Math.Ceiling((Math.Max(0, shadowGutterDip) + 12) * scale));
      bool left = x < r.Left + edge, right = x >= r.Right - edge;
      bool top = y < r.Top + edge, bottom = y >= r.Bottom - edge;
      bool nearLeft = x < r.Left + corner, nearRight = x >= r.Right - corner;
      bool nearTop = y < r.Top + corner, nearBottom = y >= r.Bottom - corner;
      if ((left && nearTop) || (top && nearLeft)) return 13; // HTTOPLEFT
      if ((right && nearTop) || (top && nearRight)) return 14; // HTTOPRIGHT
      if ((left && nearBottom) || (bottom && nearLeft)) return 16; // HTBOTTOMLEFT
      if ((right && nearBottom) || (bottom && nearRight)) return 17; // HTBOTTOMRIGHT
      return left ? 10 : right ? 11 : top ? 12 : bottom ? 15 : 1; // HTCLIENT
    }

    sealed class ResizeFrame {
      readonly Window Window;
      readonly double Gutter;
      readonly Action OnResize;
      HwndSource Source;
      readonly HwndSourceHook Hook;

      internal ResizeFrame(Window window, double gutter, Action onResize) {
        Window = window;
        Gutter = gutter;
        OnResize = onResize;
        Hook = WndProc;
        // Alpha-1 keeps layered shadow gutter hit-testable for WM_NCHITTEST.
        if (window.AllowsTransparency) window.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        window.SourceInitialized += SourceInitialized;
        window.Closed += Closed;
        Source = PresentationSource.FromVisual(window) as HwndSource;
        if (Source != null) Source.AddHook(Hook);
      }

      void SourceInitialized(object sender, EventArgs e) {
        if (Source != null) return;
        Source = HwndSource.FromHwnd(Handle(Window));
        if (Source != null) Source.AddHook(Hook);
      }

      void Closed(object sender, EventArgs e) {
        if (Source != null) Source.RemoveHook(Hook);
        Source = null;
        Window.SourceInitialized -= SourceInitialized;
        Window.Closed -= Closed;
      }

      bool CanResize {
        get {
          return Window.WindowState == WindowState.Normal &&
            (Window.ResizeMode == ResizeMode.CanResize || Window.ResizeMode == ResizeMode.CanResizeWithGrip);
        }
      }

      IntPtr WndProc(IntPtr hwnd, int message, IntPtr wp, IntPtr lp, ref bool handled) {
        if (message == 0x0084) { // WM_NCHITTEST
          NativeRect bounds;
          if (!GetWindowRect(hwnd, out bounds)) return IntPtr.Zero;
          long packed = lp.ToInt64();
          int x = unchecked((short)(packed & 0xffff));
          int y = unchecked((short)((packed >> 16) & 0xffff));
          int hit = ResizeHitTest(bounds, x, y, Scale(Window), Gutter);
          handled = true;
          return new IntPtr(CanResize ? hit : (hit == 0 ? 0 : 1));
        }
        if (message == 0x0020 && CanResize) { // WM_SETCURSOR
          int hit = (int)(lp.ToInt64() & 0xffff);
          int cursor = hit == 10 || hit == 11 ? 32644 : hit == 12 || hit == 15 ? 32645 : hit == 13 || hit == 17 ? 32642 : hit == 14 || hit == 16 ? 32643 : 0;
          if (cursor != 0) {
            SetCursor(LoadCursor(IntPtr.Zero, new IntPtr(cursor)));
            handled = true;
            return new IntPtr(1);
          }
        }
        if (message == 0x0024 && lp != IntPtr.Zero) { // WM_GETMINMAXINFO
          var info = (MinMaxInfo)Marshal.PtrToStructure(lp, typeof(MinMaxInfo));
          double scale = Scale(Window);
          info.MinTrackSize.X = Math.Max(1, (int)Math.Ceiling(Window.MinWidth * scale));
          info.MinTrackSize.Y = Math.Max(1, (int)Math.Ceiling(Window.MinHeight * scale));
          if (!double.IsInfinity(Window.MaxWidth)) info.MaxTrackSize.X = Math.Max(info.MinTrackSize.X, (int)Math.Floor(Window.MaxWidth * scale));
          if (!double.IsInfinity(Window.MaxHeight)) info.MaxTrackSize.Y = Math.Max(info.MinTrackSize.Y, (int)Math.Floor(Window.MaxHeight * scale));
          Marshal.StructureToPtr(info, lp, false);
          handled = true;
        }
        if (message == 0x0214 && CanResize && OnResize != null) OnResize(); // WM_SIZING
        return IntPtr.Zero;
      }
    }

    // ---- Tactile Show/Hide Transitions ----
    sealed class MotionState {
      internal int Generation;
      internal bool Hiding;
      internal TranslateTransform Translation;
      internal FrameworkElement Content;
    }

    static readonly Dictionary<Window, MotionState> Motions = new Dictionary<Window, MotionState>();

    static MotionState GetMotion(Window window) {
      MotionState state;
      if (Motions.TryGetValue(window, out state)) return state;
      state = new MotionState();
      Motions[window] = state;
      window.Closed += delegate { Motions.Remove(window); };
      return state;
    }

    static TranslateTransform EnsureTranslation(Window window, MotionState state) {
      var content = window.Content as FrameworkElement;
      if (content == null) return null;
      if (state.Content == content && state.Translation != null) return state.Translation;
      var group = new TransformGroup();
      if (content.RenderTransform != null && content.RenderTransform != Transform.Identity) group.Children.Add(content.RenderTransform);
      state.Translation = new TranslateTransform();
      group.Children.Add(state.Translation);
      content.RenderTransform = group;
      state.Content = content;
      return state.Translation;
    }

    static bool ShouldAnimate(bool animate) {
      return animate && AnimationsEnabled && SystemParameters.ClientAreaAnimation;
    }

    public static void ShowAnimated(Window window, bool animate) {
      if (window == null) return;
      var state = GetMotion(window);
      bool visible = window.IsVisible;
      if (visible && !state.Hiding) {
        if (!ShouldAnimate(animate)) {
          state.Generation++;
          window.BeginAnimation(UIElement.OpacityProperty, null);
          window.Opacity = 1;
          if (state.Translation != null) { state.Translation.BeginAnimation(TranslateTransform.YProperty, null); state.Translation.Y = 0; }
        }
        return;
      }
      double opacity = visible ? window.Opacity : 0;
      double offset = visible && state.Translation != null ? state.Translation.Y : 4;
      state.Generation++;
      state.Hiding = false;
      window.IsHitTestVisible = true;
      window.BeginAnimation(UIElement.OpacityProperty, null);
      var translation = EnsureTranslation(window, state);
      if (translation != null) translation.BeginAnimation(TranslateTransform.YProperty, null);
      if (!ShouldAnimate(animate)) {
        window.Opacity = 1;
        if (translation != null) translation.Y = 0;
        if (!visible) window.Show();
        return;
      }
      window.Opacity = opacity;
      if (translation != null) translation.Y = offset;
      if (!visible) window.Show();
      var duration = new Duration(TimeSpan.FromMilliseconds(140));
      var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
      window.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(opacity, 1, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
      window.Opacity = 1;
      if (translation != null) {
        translation.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offset, 0, duration) { EasingFunction = easing, FillBehavior = FillBehavior.Stop });
        translation.Y = 0;
      }
    }

    public static void HideAnimated(Window window, bool animate) {
      if (window == null) return;
      var state = GetMotion(window);
      if (state.Hiding && ShouldAnimate(animate)) return;
      double opacity = window.Opacity;
      int generation = ++state.Generation;
      state.Hiding = true;
      window.IsHitTestVisible = false;
      window.BeginAnimation(UIElement.OpacityProperty, null);
      if (state.Translation != null) { state.Translation.BeginAnimation(TranslateTransform.YProperty, null); state.Translation.Y = 0; }
      if (!window.IsVisible || !ShouldAnimate(animate)) {
        window.Hide();
        window.Opacity = 1;
        state.Hiding = false;
        return;
      }
      var fade = new DoubleAnimation(opacity, 0, new Duration(TimeSpan.FromMilliseconds(95))) { FillBehavior = FillBehavior.HoldEnd };
      fade.Completed += delegate {
        if (state.Generation != generation || !state.Hiding) return;
        window.Hide();
        window.BeginAnimation(UIElement.OpacityProperty, null);
        window.Opacity = 1;
        state.Hiding = false;
      };
      window.BeginAnimation(UIElement.OpacityProperty, fade);
    }
  }
}
