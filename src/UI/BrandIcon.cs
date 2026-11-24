using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace MarginDesktop.UI {
  // Procedural multi-DPI Margin Desktop brand icon generator:
  // Warm archival ivory paper sheet + signature vermilion/terracotta left margin line
  // + clean ink editorial glyph. Zero external .ico asset dependency!
  public sealed class BrandIcon : IDisposable {
    public ImageSource WindowImage { get; private set; }
    public Drawing.Icon TrayIcon { get; private set; }
    MemoryStream TrayStream;

    static BrandIcon CachedInstance;

    public static BrandIcon Create() {
      if (CachedInstance != null) return CachedInstance;
      var instance = new BrandIcon();
      instance.Build();
      CachedInstance = instance;
      return instance;
    }

    void Build() {
      byte[] icoBytes = BuildMultiResolutionIco(new int[] { 16, 24, 32, 48, 64 });
      using (var wpfStream = new MemoryStream(icoBytes, false)) {
        BitmapFrame frame = BitmapFrame.Create(wpfStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        frame.Freeze();
        WindowImage = frame;
      }
      TrayStream = new MemoryStream(icoBytes, false);
      TrayIcon = new Drawing.Icon(TrayStream, Forms.SystemInformation.SmallIconSize);
    }

    // Inline crisp WPF vector mark for window headers & settings studio masthead.
    public static FrameworkElement Mark(double size) {
      var grid = new Grid { Width = size, Height = size, SnapsToDevicePixels = true, IsHitTestVisible = false };
      double radius = Math.Max(3, Math.Round(size * 0.22));
      var sheet = new Border {
        Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xFE, 0xFA)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0xC9, 0xBE, 0xA8)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(radius)
      };
      grid.Children.Add(sheet);

      // Signature vermilion-terracotta left margin line
      double ruleX = Math.Round(size * 0.27);
      double ruleTop = Math.Round(size * 0.16);
      double ruleH = Math.Max(4, size - ruleTop * 2);
      var rule = new Border {
        Width = Math.Max(1.6, size * 0.10),
        Height = ruleH,
        CornerRadius = new CornerRadius(1),
        Background = new SolidColorBrush(Color.FromRgb(0xC8, 0x5A, 0x32)),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(ruleX, 0, 0, 0)
      };
      grid.Children.Add(rule);

      // Clean ink editorial lines to the right of the margin rule
      var lines = new StackPanel {
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(ruleX + Math.Max(3, size * 0.18), 0, 0, 0)
      };
      double lineH = Math.Max(1.3, size * 0.085);
      double gap = Math.Max(1.8, size * 0.11);
      var ink = new SolidColorBrush(Color.FromRgb(0x23, 0x1E, 0x18));
      var inkSoft = new SolidColorBrush(Color.FromRgb(0x7B, 0x71, 0x61));
      lines.Children.Add(new Border { Width = Math.Max(3, size * 0.38), Height = lineH, CornerRadius = new CornerRadius(0.6), Background = ink, Margin = new Thickness(0, 0, 0, gap), HorizontalAlignment = HorizontalAlignment.Left });
      lines.Children.Add(new Border { Width = Math.Max(2.5, size * 0.30), Height = lineH, CornerRadius = new CornerRadius(0.6), Background = inkSoft, Margin = new Thickness(0, 0, 0, gap), HorizontalAlignment = HorizontalAlignment.Left });
      lines.Children.Add(new Border { Width = Math.Max(3, size * 0.34), Height = lineH, CornerRadius = new CornerRadius(0.6), Background = ink, HorizontalAlignment = HorizontalAlignment.Left });
      grid.Children.Add(lines);
      return grid;
    }

    static byte[] BuildMultiResolutionIco(int[] sizes) {
      var pngFrames = new List<byte[]>();
      foreach (int size in sizes) {
        pngFrames.Add(RenderPngFrame(size));
      }
      using (var ms = new MemoryStream()) {
        using (var w = new BinaryWriter(ms)) {
          // ICONDIR header
          w.Write((ushort)0); // reserved
          w.Write((ushort)1); // type = icon
          w.Write((ushort)sizes.Length);
          int offset = 6 + sizes.Length * 16;
          for (int i = 0; i < sizes.Length; i++) {
            int s = sizes[i];
            w.Write((byte)(s >= 256 ? 0 : s));
            w.Write((byte)(s >= 256 ? 0 : s));
            w.Write((byte)0); // color palette
            w.Write((byte)0); // reserved
            w.Write((ushort)1); // color planes
            w.Write((ushort)32); // bpp
            w.Write(pngFrames[i].Length);
            w.Write(offset);
            offset += pngFrames[i].Length;
          }
          for (int i = 0; i < pngFrames.Count; i++) {
            w.Write(pngFrames[i]);
          }
          return ms.ToArray();
        }
      }
    }

    static byte[] RenderPngFrame(int size) {
      using (var bmp = new Drawing.Bitmap(size, size, Drawing.Imaging.PixelFormat.Format32bppArgb)) {
        using (var g = Drawing.Graphics.FromImage(bmp)) {
          g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
          g.PixelOffsetMode = Drawing2D.PixelOffsetMode.HighQuality;
          g.Clear(Drawing.Color.Transparent);

          float pad = Math.Max(0.75f, size * 0.05f);
          float w = size - pad * 2f;
          float h = size - pad * 2f;
          float r = Math.Max(2.2f, size * 0.21f);

          // Warm archival paper sheet
          using (var sheetPath = RoundedRect(pad, pad, w, h, r)) {
            using (var fill = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 0xFF, 0xFE, 0xFA))) {
              g.FillPath(fill, sheetPath);
            }
            using (var border = new Drawing.Pen(Drawing.Color.FromArgb(255, 0xB8, 0xAC, 0x95), Math.Max(1f, size * 0.045f))) {
              g.DrawPath(border, sheetPath);
            }
          }

          // Signature vermilion-terracotta left margin line
          float ruleX = pad + w * 0.26f;
          float ruleW = Math.Max(1.6f, size * 0.105f);
          float ruleTop = pad + h * 0.16f;
          float ruleH = h * 0.68f;
          using (var ruleBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 0xC8, 0x5A, 0x32))) {
            using (var rulePath = RoundedRect(ruleX, ruleTop, ruleW, ruleH, ruleW * 0.45f)) {
              g.FillPath(ruleBrush, rulePath);
            }
          }

          // Clean editorial ink text bars on the right side of the margin rule
          float barX = ruleX + ruleW + Math.Max(1.8f, size * 0.10f);
          float barH = Math.Max(1.4f, size * 0.09f);
          float maxBarW = Math.Max(2f, (pad + w - Math.Max(2f, size * 0.14f)) - barX);
          float y1 = pad + h * 0.27f;
          float y2 = pad + h * 0.46f;
          float y3 = pad + h * 0.65f;

          using (var inkBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 0x22, 0x1D, 0x17)))
          using (var mutedBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 0x80, 0x76, 0x65))) {
            FillPill(g, inkBrush, barX, y1, maxBarW, barH);
            FillPill(g, mutedBrush, barX, y2, maxBarW * 0.74f, barH);
            FillPill(g, inkBrush, barX, y3, maxBarW * 0.88f, barH);
          }
        }
        using (var ms = new MemoryStream()) {
          bmp.Save(ms, Drawing.Imaging.ImageFormat.Png);
          return ms.ToArray();
        }
      }
    }

    static void FillPill(Drawing.Graphics g, Drawing.Brush brush, float x, float y, float w, float h) {
      if (w <= 0.5f || h <= 0.5f) return;
      using (var path = RoundedRect(x, y, w, h, h * 0.45f)) {
        g.FillPath(brush, path);
      }
    }

    static Drawing2D.GraphicsPath RoundedRect(float x, float y, float width, float height, float radius) {
      var path = new Drawing2D.GraphicsPath();
      float d = Math.Min(radius * 2f, Math.Min(width, height));
      if (d <= 0.1f) {
        path.AddRectangle(new Drawing.RectangleF(x, y, width, height));
        return path;
      }
      path.AddArc(x, y, d, d, 180, 90);
      path.AddArc(x + width - d, y, d, d, 270, 90);
      path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
      path.AddArc(x, y + height - d, d, d, 90, 90);
      path.CloseFigure();
      return path;
    }

    public void Dispose() {
      if (TrayIcon != null) { TrayIcon.Dispose(); TrayIcon = null; }
      if (TrayStream != null) { TrayStream.Dispose(); TrayStream = null; }
    }
  }
}
