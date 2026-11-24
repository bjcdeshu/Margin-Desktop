using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using MarginDesktop.Contracts;
using Drawing = System.Drawing;
using DrawingImaging = System.Drawing.Imaging;

namespace MarginDesktop.UI {
  public sealed class RegionCaptureEventArgs : EventArgs {
    public readonly Drawing.Rectangle PhysicalRect;
    public readonly PhysicalRect ContractRect;
    public readonly byte[] PngBytes;
    public readonly int PixelWidth;
    public readonly int PixelHeight;

    public RegionCaptureEventArgs(Drawing.Rectangle physicalRect, byte[] pngBytes, int pixelWidth, int pixelHeight) {
      PhysicalRect = physicalRect;
      ContractRect = PhysicalRect.IsEmpty
        ? new PhysicalRect(0, 0, 0, 0)
        : new PhysicalRect(physicalRect.Left, physicalRect.Top, physicalRect.Right, physicalRect.Bottom);
      PngBytes = pngBytes;
      PixelWidth = pixelWidth;
      PixelHeight = pixelHeight;
    }
  }

  // Alt+S Screen-Region Direct Translate Overlay.
  // - Captures frozen physical-pixel virtual screen with ZERO clipboard mutation.
  // - Subtle warm-charcoal dim veil with Excluded cutout for the active selection.
  // - Precision crosshair + crisp vermilion/terracotta frame + live pixel size badge.
  // - Esc / Right-Click cancels immediately.
  // - Mouse-Up IMMEDIATELY fires RegionSelected with ZERO extra toolbar click!
  public sealed class RegionOverlayWindow {
    public event EventHandler<RegionCaptureEventArgs> RegionSelected;
    public event EventHandler Cancelled;

    const int SM_XVIRTUALSCREEN = 76;
    const int SM_YVIRTUALSCREEN = 77;
    const int SM_CXVIRTUALSCREEN = 78;
    const int SM_CYVIRTUALSCREEN = 79;

    Window Overlay;
    Canvas Surface;
    System.Windows.Shapes.Path VeilPath;
    Rectangle SelectionFrame;
    Line CrossH;
    Line CrossV;
    Border SizeBadge;
    TextBlock SizeBadgeText;
    Border HintPill;

    Drawing.Bitmap FrozenBitmap;
    Drawing.Rectangle VirtualBounds;
    double ScaleX = 1.0;
    double ScaleY = 1.0;

    HwndSource OverlaySource;
    HwndSourceHook OverlayHook;

    bool IsDragging;
    bool Completed;
    Point DragStartDip;
    Point DragCurrentDip;
    UiNative.NativePoint DragStartPhysical;
    UiNative.NativePoint DragEndPhysical;
    bool HasPhysicalDragStart;

    public bool IsActive { get { return Overlay != null && Overlay.IsVisible; } }

    public void BeginCapture() {
      CloseInternal(false);
      Completed = false;
      IsDragging = false;

      int vx = UiNative.GetSystemMetrics(SM_XVIRTUALSCREEN);
      int vy = UiNative.GetSystemMetrics(SM_YVIRTUALSCREEN);
      int vw = UiNative.GetSystemMetrics(SM_CXVIRTUALSCREEN);
      int vh = UiNative.GetSystemMetrics(SM_CYVIRTUALSCREEN);
      if (vw <= 0 || vh <= 0) {
        vw = (int)SystemParameters.PrimaryScreenWidth;
        vh = (int)SystemParameters.PrimaryScreenHeight;
        vx = 0;
        vy = 0;
      }
      VirtualBounds = new Drawing.Rectangle(vx, vy, vw, vh);

      // Freeze screen in-memory before showing overlay (zero clipboard touch).
      FrozenBitmap = CaptureVirtualScreen(VirtualBounds);
      BitmapSource frozenSource = ToFrozenBitmapSource(FrozenBitmap);

      Overlay = new Window {
        Title = "Margin Desktop · 区域框选直译",
        WindowStyle = WindowStyle.None,
        AllowsTransparency = false,
        ResizeMode = ResizeMode.NoResize,
        ShowInTaskbar = false,
        Topmost = true,
        ShowActivated = true,
        Cursor = Cursors.Cross,
        Background = Brushes.Black,
        WindowStartupLocation = WindowStartupLocation.Manual,
        Left = 0,
        Top = 0,
        Width = 100,
        Height = 100,
        UseLayoutRounding = true,
        SnapsToDevicePixels = true
      };

      var root = new Grid { ClipToBounds = true };
      var bgImage = new Image {
        Source = frozenSource,
        Stretch = Stretch.Fill,
        SnapsToDevicePixels = true,
        IsHitTestVisible = false
      };
      RenderOptions.SetBitmapScalingMode(bgImage, BitmapScalingMode.NearestNeighbor);
      root.Children.Add(bgImage);

      Surface = new Canvas { Background = Brushes.Transparent, IsHitTestVisible = true };

      // Warm-charcoal dim veil (cutout reveals full-brightness selected region).
      VeilPath = new System.Windows.Shapes.Path {
        Fill = new SolidColorBrush(Color.FromArgb(0x6E, 0x16, 0x14, 0x11)),
        IsHitTestVisible = false
      };
      Surface.Children.Add(VeilPath);

      var crossBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xE6, 0x95, 0x73));
      CrossH = new Line { Stroke = crossBrush, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false };
      CrossV = new Line { Stroke = crossBrush, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false };
      Surface.Children.Add(CrossH);
      Surface.Children.Add(CrossV);

      SelectionFrame = new Rectangle {
        Stroke = new SolidColorBrush(Color.FromRgb(0xD9, 0x6B, 0x43)),
        StrokeThickness = 1.5,
        Fill = Brushes.Transparent,
        Visibility = Visibility.Collapsed,
        SnapsToDevicePixels = true,
        IsHitTestVisible = false
      };
      Surface.Children.Add(SelectionFrame);

      SizeBadgeText = new TextBlock {
        FontFamily = PaperTheme.MonoFont,
        FontSize = 11.5,
        Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xFE, 0xFA))
      };
      SizeBadge = new Border {
        Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1C, 0x19, 0x14)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x70, 0xDC, 0x84, 0x60)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(8, 3, 8, 3),
        Child = SizeBadgeText,
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false
      };
      Surface.Children.Add(SizeBadge);

      var hintRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      hintRow.Children.Add(new Border {
        Width = 3, Height = 12, CornerRadius = new CornerRadius(1.5),
        Background = new SolidColorBrush(Color.FromRgb(0xDC, 0x84, 0x60)),
        Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center
      });
      hintRow.Children.Add(new TextBlock {
        Text = "拖拽框选屏幕区域，松开鼠标立即直译  ·  Esc 或右键取消",
        FontFamily = PaperTheme.UiFont,
        FontSize = 12.5,
        Foreground = new SolidColorBrush(Color.FromRgb(0xF6, 0xF1, 0xE6)),
        VerticalAlignment = VerticalAlignment.Center
      });
      HintPill = new Border {
        Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x1A, 0x18, 0x15)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xEC, 0xE4, 0xD2)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(18),
        Padding = new Thickness(14, 7, 16, 7),
        Child = hintRow,
        IsHitTestVisible = false
      };
      Surface.Children.Add(HintPill);

      root.Children.Add(Surface);
      Overlay.Content = root;

      Overlay.SourceInitialized += delegate {
        IntPtr hwnd = UiNative.Handle(Overlay);
        UiNative.ApplyToolWindowStyle(Overlay, false);
        OverlaySource = HwndSource.FromHwnd(hwnd);
        if (OverlaySource != null) {
          OverlayHook = OverlayWndProc;
          OverlaySource.AddHook(OverlayHook);
        }
        // Position spanning full physical virtual screen directly via Win32.
        UiNative.SetWindowPos(hwnd, new IntPtr(-1), VirtualBounds.Left, VirtualBounds.Top, VirtualBounds.Width, VirtualBounds.Height, 0x0040);
      };

      Overlay.Loaded += delegate {
        UpdateMetrics();
        PositionHintPill();
        UpdateVeil(Rect.Empty);
        Overlay.Activate();
        Overlay.Focus();
      };

      Overlay.PreviewKeyDown += OnKeyDown;
      Overlay.MouseLeftButtonDown += OnMouseDown;
      Overlay.MouseMove += OnMouseMove;
      Overlay.MouseLeftButtonUp += OnMouseUp;
      Overlay.MouseRightButtonDown += delegate(object s, MouseButtonEventArgs e) {
        e.Handled = true;
        CancelCapture();
      };
      Overlay.Deactivated += delegate {
        if (!Completed) CancelCapture();
      };

      Overlay.Show();
      Overlay.Activate();
    }

    public void CancelCapture() {
      if (Completed) return;
      Completed = true;
      CloseInternal(true);
    }

    void UpdateMetrics() {
      if (Overlay == null) return;
      double dipW = Math.Max(1.0, Overlay.ActualWidth);
      double dipH = Math.Max(1.0, Overlay.ActualHeight);
      ScaleX = VirtualBounds.Width / dipW;
      ScaleY = VirtualBounds.Height / dipH;
    }

    void PositionHintPill() {
      if (Overlay == null || HintPill == null) return;
      HintPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
      double pw = HintPill.DesiredSize.Width;
      double ph = HintPill.DesiredSize.Height;

      // Center pill near top-center of the monitor containing the mouse cursor.
      UiNative.NativePoint cursor;
      UiNative.GetCursorPos(out cursor);
      var screen = System.Windows.Forms.Screen.FromPoint(new Drawing.Point(cursor.X, cursor.Y)).Bounds;
      double monitorLeftDip = (screen.Left - VirtualBounds.Left) / ScaleX;
      double monitorTopDip = (screen.Top - VirtualBounds.Top) / ScaleY;
      double monitorWidthDip = screen.Width / ScaleX;
      Canvas.SetLeft(HintPill, Math.Round(monitorLeftDip + (monitorWidthDip - pw) * 0.5));
      Canvas.SetTop(HintPill, Math.Round(monitorTopDip + 28));
      CrossH.X1 = 0;
      CrossH.X2 = Overlay.ActualWidth;
      CrossV.Y1 = 0;
      CrossV.Y2 = Overlay.ActualHeight;
      double cx = (cursor.X - VirtualBounds.Left) / ScaleX;
      double cy = (cursor.Y - VirtualBounds.Top) / ScaleY;
      CrossH.Y1 = CrossH.Y2 = cy;
      CrossV.X1 = CrossV.X2 = cx;
    }

    void OnKeyDown(object sender, KeyEventArgs e) {
      if (e.Key == Key.Escape) {
        e.Handled = true;
        CancelCapture();
      }
    }

    IntPtr OverlayWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) {
      if (msg == 0x02E0) { // WM_DPICHANGED: keep full physical virtual screen bounds intact across mixed-DPI monitors
        UiNative.SetWindowPos(hwnd, IntPtr.Zero, VirtualBounds.Left, VirtualBounds.Top, VirtualBounds.Width, VirtualBounds.Height, 0x0014);
        UpdateMetrics();
        handled = true;
        return IntPtr.Zero;
      }
      return IntPtr.Zero;
    }

    void OnMouseDown(object sender, MouseButtonEventArgs e) {
      if (Completed) return;
      UpdateMetrics();
      IsDragging = true;
      HasPhysicalDragStart = UiNative.GetCursorPos(out DragStartPhysical);
      DragEndPhysical = DragStartPhysical;
      DragStartDip = e.GetPosition(Surface);
      DragCurrentDip = DragStartDip;
      Surface.CaptureMouse();
      HintPill.Visibility = Visibility.Collapsed;
      CrossH.Visibility = Visibility.Collapsed;
      CrossV.Visibility = Visibility.Collapsed;
      SelectionFrame.Visibility = Visibility.Visible;
      SizeBadge.Visibility = Visibility.Visible;
      UpdateSelectionVisual();
    }

    void OnMouseMove(object sender, MouseEventArgs e) {
      if (Completed) return;
      Point pos = e.GetPosition(Surface);
      if (!IsDragging) {
        CrossH.Y1 = CrossH.Y2 = pos.Y;
        CrossV.X1 = CrossV.X2 = pos.X;
        return;
      }
      UiNative.GetCursorPos(out DragEndPhysical);
      DragCurrentDip = pos;
      UpdateSelectionVisual();
    }

    void OnMouseUp(object sender, MouseButtonEventArgs e) {
      if (!IsDragging || Completed) return;
      IsDragging = false;
      Surface.ReleaseMouseCapture();
      DragCurrentDip = e.GetPosition(Surface);
      bool hasEndPhysical = UiNative.GetCursorPos(out DragEndPhysical);

      int pxLeft;
      int pxTop;
      int pxWidth;
      int pxHeight;
      if (HasPhysicalDragStart && hasEndPhysical) {
        int x1 = DragStartPhysical.X - VirtualBounds.Left;
        int y1 = DragStartPhysical.Y - VirtualBounds.Top;
        int x2 = DragEndPhysical.X - VirtualBounds.Left;
        int y2 = DragEndPhysical.Y - VirtualBounds.Top;
        pxLeft = Math.Min(x1, x2);
        pxTop = Math.Min(y1, y2);
        pxWidth = Math.Abs(x2 - x1);
        pxHeight = Math.Abs(y2 - y1);
      } else {
        Rect dipRect = NormalizeRect(DragStartDip, DragCurrentDip);
        pxLeft = (int)Math.Round(dipRect.Left * ScaleX);
        pxTop = (int)Math.Round(dipRect.Top * ScaleY);
        pxWidth = (int)Math.Round(dipRect.Width * ScaleX);
        pxHeight = (int)Math.Round(dipRect.Height * ScaleY);
      }

      pxLeft = Math.Max(0, Math.Min(VirtualBounds.Width - 1, pxLeft));
      pxTop = Math.Max(0, Math.Min(VirtualBounds.Height - 1, pxTop));
      pxWidth = Math.Min(VirtualBounds.Width - pxLeft, pxWidth);
      pxHeight = Math.Min(VirtualBounds.Height - pxTop, pxHeight);

      if (pxWidth < 8 || pxHeight < 8) {
        CancelCapture();
        return;
      }

      Completed = true;
      byte[] pngBytes = CropToPng(FrozenBitmap, new Drawing.Rectangle(pxLeft, pxTop, pxWidth, pxHeight));
      var physicalScreenRect = new Drawing.Rectangle(
        VirtualBounds.Left + pxLeft,
        VirtualBounds.Top + pxTop,
        pxWidth,
        pxHeight);

      CloseInternal(false);

      var handler = RegionSelected;
      if (handler != null && pngBytes != null && pngBytes.Length > 0) {
        handler(this, new RegionCaptureEventArgs(physicalScreenRect, pngBytes, pxWidth, pxHeight));
      }
    }

    void UpdateSelectionVisual() {
      Rect r = NormalizeRect(DragStartDip, DragCurrentDip);
      Canvas.SetLeft(SelectionFrame, r.Left);
      Canvas.SetTop(SelectionFrame, r.Top);
      SelectionFrame.Width = Math.Max(1, r.Width);
      SelectionFrame.Height = Math.Max(1, r.Height);

      UpdateVeil(r);

      int pw = (int)Math.Round(r.Width * ScaleX);
      int ph = (int)Math.Round(r.Height * ScaleY);
      SizeBadgeText.Text = string.Format("{0} × {1} px · 松开直译", pw, ph);
      SizeBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
      double badgeW = SizeBadge.DesiredSize.Width;
      double badgeH = SizeBadge.DesiredSize.Height;
      double bx = r.Left;
      double by = r.Top - badgeH - 8;
      if (by < 8) by = r.Bottom + 8;
      if (bx + badgeW > Overlay.ActualWidth - 8) bx = Overlay.ActualWidth - badgeW - 8;
      Canvas.SetLeft(SizeBadge, Math.Max(8, bx));
      Canvas.SetTop(SizeBadge, Math.Max(8, by));
    }

    void UpdateVeil(Rect cutout) {
      if (Overlay == null || VeilPath == null) return;
      var full = new RectangleGeometry(new Rect(0, 0, Math.Max(1, Overlay.ActualWidth), Math.Max(1, Overlay.ActualHeight)));
      if (cutout.IsEmpty || cutout.Width < 1 || cutout.Height < 1) {
        VeilPath.Data = full;
      } else {
        VeilPath.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(cutout));
      }
    }

    static Rect NormalizeRect(Point a, Point b) {
      double x = Math.Min(a.X, b.X);
      double y = Math.Min(a.Y, b.Y);
      return new Rect(x, y, Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
    }

    void CloseInternal(bool raiseCancelled) {
      if (OverlaySource != null && OverlayHook != null) {
        try { OverlaySource.RemoveHook(OverlayHook); } catch { }
      }
      OverlaySource = null;
      OverlayHook = null;
      HasPhysicalDragStart = false;
      if (Overlay != null) {
        var win = Overlay;
        Overlay = null;
        try { win.Close(); } catch { }
      }
      if (FrozenBitmap != null) {
        FrozenBitmap.Dispose();
        FrozenBitmap = null;
      }
      if (raiseCancelled) {
        var handler = Cancelled;
        if (handler != null) handler(this, EventArgs.Empty);
      }
    }

    static Drawing.Bitmap CaptureVirtualScreen(Drawing.Rectangle bounds) {
      var bmp = new Drawing.Bitmap(Math.Max(1, bounds.Width), Math.Max(1, bounds.Height), DrawingImaging.PixelFormat.Format32bppArgb);
      using (var g = Drawing.Graphics.FromImage(bmp)) {
        g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, Drawing.CopyPixelOperation.SourceCopy);
      }
      return bmp;
    }

    static byte[] CropToPng(Drawing.Bitmap source, Drawing.Rectangle crop) {
      if (source == null || crop.Width <= 0 || crop.Height <= 0) return null;
      using (var cropped = new Drawing.Bitmap(crop.Width, crop.Height, DrawingImaging.PixelFormat.Format32bppArgb)) {
        using (var g = Drawing.Graphics.FromImage(cropped)) {
          g.DrawImage(source, new Drawing.Rectangle(0, 0, crop.Width, crop.Height), crop, Drawing.GraphicsUnit.Pixel);
        }
        using (var ms = new MemoryStream()) {
          cropped.Save(ms, DrawingImaging.ImageFormat.Png);
          return ms.ToArray();
        }
      }
    }

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr hObject);

    static BitmapSource ToFrozenBitmapSource(Drawing.Bitmap bitmap) {
      IntPtr hBitmap = bitmap.GetHbitmap();
      try {
        BitmapSource src = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        src.Freeze();
        return src;
      } finally {
        DeleteObject(hBitmap);
      }
    }
  }
}
