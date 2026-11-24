using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MarginDesktop.UI {
  // System icon fonts (Windows 11 Segoe Fluent Icons / Windows 10 MDL2) with pure vector fallbacks.
  // Zero network icon/font downloads.
  public static class Glyphs {
    public static readonly FontFamily Family = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

    public const string Translate = "\uE8C1";
    public const string Explain = "\uE82F";
    public const string Summarize = "\uEA37";
    public const string Copy = "\uE8C8";
    public const string Paste = "\uE77F";
    public const string Clear = "\uE75C";
    public const string Pin = "\uE718";
    public const string Pinned = "\uE842";
    public const string Retry = "\uE72C";
    public const string Stop = "\uE73B";
    public const string Settings = "\uE713";
    public const string Close = "\uE8BB";
    public const string Minimize = "\uE921";
    public const string Down = "\uE70D";
    public const string Up = "\uE70E";
    public const string Check = "\uE73E";
    public const string Warning = "\uE7BA";
    public const string Info = "\uE946";
    public const string Vision = "\uE7B3";     // Eye / Vision refine
    public const string Sparkle = "\uE734";    // Star / AI
    public const string Glossary = "\uE8F1";   // Library / Glossary
    public const string Add = "\uE710";
    public const string Trash = "\uE74D";
    public const string Search = "\uE721";
    public const string Import = "\uE8B5";
    public const string Camera = "\uE722";
    public const string Image = "\uEB9F";
    public const string Shield = "\uEA18";
    public const string Keyboard = "\uE765";
    public const string Plug = "\uE703";

    static readonly Dictionary<string, string> VectorPaths = new Dictionary<string, string> {
      { Translate, "M3,5 L13,5 M8,2 L8,5 M5,5 C6,9 9,12 12,13 M11,5 C10,9 7,12 3,14 M13,21 L17,10 L21,21 M14.5,17 L19.5,17" },
      { Explain, "M6,3 L18,3 Q21,3 21,6 L21,15 Q21,18 18,18 L9,18 L4,21 L4,17 Q3,16 3,14 L3,6 Q3,3 6,3 M8,8 L16,8 M8,12 L14,12" },
      { Summarize, "M7,3 L17,3 Q19,3 19,5 L19,19 Q19,21 17,21 L7,21 Q5,21 5,19 L5,5 Q5,3 7,3 M9,8 L15,8 M9,12 L15,12 M9,16 L13,16" },
      { Copy, "M8,7 L8,4 Q8,2 10,2 L19,2 Q21,2 21,4 L21,14 Q21,16 19,16 L16,16 M5,7 L14,7 Q16,7 16,9 L16,19 Q16,21 14,21 L5,21 Q3,21 3,19 L3,9 Q3,7 5,7" },
      { Paste, "M8,5 L5,5 Q3,5 3,7 L3,19 Q3,21 5,21 L19,21 Q21,21 21,19 L21,7 Q21,5 19,5 L16,5 M9,2 L15,2 Q16,2 16,3 L16,6 L8,6 L8,3 Q8,2 9,2 M8,11 L16,11 M8,15 L14,15" },
      { Clear, "M9,20 L3,14 Q2,13 3,12 L12,3 Q13,2 14,3 L21,10 Q22,11 21,12 L13,20 Z M7,8 L16,17 M9,20 L22,20" },
      { Pin, "M8,3 L16,3 L15,9 L19,13 L5,13 L9,9 Z M12,13 L12,21" },
      { Pinned, "M8,3 L16,3 L15,9 L19,13 L13,13 M8,10 L5,13 L9,13 M12,16 L12,21 M3,3 L21,21" },
      { Retry, "M20,8 A8,8 0 0 0 6,5 L3,8 M3,3 L3,8 L8,8 M4,16 A8,8 0 0 0 18,19 L21,16 M16,16 L21,16 L21,21" },
      { Stop, "M6,5 L18,5 Q19,5 19,6 L19,18 Q19,19 18,19 L6,19 Q5,19 5,18 L5,6 Q5,5 6,5" },
      { Settings, "M12,8 A4,4 0 1 0 12,16 A4,4 0 1 0 12,8 M12,2 L12,5 M12,19 L12,22 M2,12 L5,12 M19,12 L22,12 M4.9,4.9 L7.1,7.1 M16.9,16.9 L19.1,19.1 M19.1,4.9 L16.9,7.1 M7.1,16.9 L4.9,19.1" },
      { Close, "M6,6 L18,18 M18,6 L6,18" },
      { Minimize, "M5,12 L19,12" },
      { Down, "M7,10 L12,15 L17,10" },
      { Up, "M7,14 L12,9 L17,14" },
      { Check, "M4,12 L9,17 L20,6" },
      { Warning, "M12,3 L22,20 L2,20 Z M12,9 L12,14 M12,17 L12.1,17" },
      { Info, "M12,2 A10,10 0 1 0 12,22 A10,10 0 1 0 12,2 M12,10 L12,16 M12,7 L12.1,7" },
      { Vision, "M2,12 C5,6 9,4 12,4 C15,4 19,6 22,12 C19,18 15,20 12,20 C9,20 5,18 2,12 Z M12,9 A3,3 0 1 0 12,15 A3,3 0 1 0 12,9" },
      { Sparkle, "M12,2 L14.5,9.5 L22,12 L14.5,14.5 L12,22 L9.5,14.5 L2,12 L9.5,9.5 Z" },
      { Glossary, "M5,4 L18,4 Q20,4 20,6 L20,20 L7,20 Q5,20 5,18 Z M8,8 L16,8 M8,12 L14,12" },
      { Add, "M12,5 L12,19 M5,12 L19,12" },
      { Trash, "M4,6 L20,6 M9,6 L9,4 L15,4 L15,6 M6,6 L7,20 L17,20 L18,6" },
      { Search, "M10.5,4 A6.5,6.5 0 1 0 10.5,17 A6.5,6.5 0 1 0 10.5,4 M15.5,15.5 L20.5,20.5" },
      { Import, "M12,3 L12,15 M7,10 L12,15 L17,10 M4,18 L4,20 L20,20 L20,18" },
      { Camera, "M3,7 L7,7 L9,4 L15,4 L17,7 L21,7 L21,19 L3,19 Z M12,10 A3.5,3.5 0 1 0 12,17 A3.5,3.5 0 1 0 12,10" },
      { Image, "M3,5 L21,5 L21,19 L3,19 Z M5,16 L10,11 L14,15 L17,12 L19,16" },
      { Shield, "M12,2 L20,5 L20,11 C20,16.5 16.5,20 12,22 C7.5,20 4,16.5 4,11 L4,5 Z" },
      { Keyboard, "M3,6 L21,6 L21,18 L3,18 Z M7,10 L8,10 M11,10 L13,10 M16,10 L17,10 M8,14 L16,14" },
      { Plug, "M9,3 L9,8 M15,3 L15,8 M6,8 L18,8 L18,12 C18,15.3 15.3,18 12,18 C8.7,18 6,15.3 6,12 Z M12,18 L12,22" }
    };

    static GlyphTypeface[] Faces;

    static bool Available(string glyph) {
      if (string.IsNullOrEmpty(glyph)) return false;
      if (Faces == null) {
        var found = new List<GlyphTypeface>();
        foreach (string name in new string[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }) {
          GlyphTypeface face;
          try {
            if (new Typeface(new FontFamily(name), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out face)) {
              found.Add(face);
            }
          } catch { }
        }
        Faces = found.ToArray();
      }
      foreach (var face in Faces) {
        if (face.CharacterToGlyphMap.ContainsKey(glyph[0])) return true;
      }
      return false;
    }

    public static string ActionGlyph(string action) {
      if (action == "explain") return Explain;
      if (action == "summarize") return Summarize;
      return Translate;
    }

    public static FrameworkElement Icon(string glyph, double size, Brush color) {
      if (!Available(glyph)) {
        return VectorIcon(glyph, size, color);
      }
      var text = new TextBlock {
        Text = glyph,
        FontFamily = Family,
        FontSize = size,
        IsHitTestVisible = false,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        LineHeight = size,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight
      };
      TextOptions.SetTextFormattingMode(text, TextFormattingMode.Display);
      if (color != null) text.Foreground = color;
      return text;
    }

    public static FrameworkElement Icon(string glyph, double size) {
      return Icon(glyph, size, null);
    }

    public static FrameworkElement Icon(string glyph) {
      return Icon(glyph, 16, null);
    }

    static FrameworkElement VectorIcon(string glyph, double size, Brush stroke) {
      string geometry;
      if (!VectorPaths.TryGetValue(glyph ?? "", out geometry)) geometry = VectorPaths[Info];
      var path = new Path {
        Data = Geometry.Parse(geometry),
        StrokeThickness = 1.65,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round,
        Fill = Brushes.Transparent,
        SnapsToDevicePixels = false,
        IsHitTestVisible = false
      };
      if (stroke != null) path.Stroke = stroke;
      else path.SetBinding(Shape.StrokeProperty, new Binding("Foreground") {
        RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Control), 1),
        FallbackValue = PaperTheme.InkSecondary
      });
      var canvas = new Canvas { Width = 24, Height = 24, IsHitTestVisible = false };
      canvas.Children.Add(path);
      return new Viewbox {
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        Child = canvas,
        IsHitTestVisible = false,
        VerticalAlignment = VerticalAlignment.Center
      };
    }

    // Precision opacity droplet drawn at final 16-DIP size.
    public static FrameworkElement Droplet(Brush color) {
      var path = new Path {
        Data = Geometry.Parse("M8,1.8 C6.9,4.1 3.8,7 3.8,9.9 A4.2,4.2 0 0 0 12.2,9.9 C12.2,7 9.1,4.1 8,1.8 Z M6,10.2 A2.1,2.1 0 0 0 8,12.2"),
        StrokeThickness = 1.15,
        StrokeLineJoin = PenLineJoin.Round,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        Fill = Brushes.Transparent,
        IsHitTestVisible = false
      };
      if (color != null) path.Stroke = color;
      else path.SetBinding(Shape.StrokeProperty, new Binding("Foreground") {
        RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Control), 1),
        FallbackValue = PaperTheme.InkSecondary
      });
      var canvas = new Canvas { Width = 16, Height = 16, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
      canvas.Children.Add(path);
      return canvas;
    }

    public static FrameworkElement Droplet() {
      return Droplet(null);
    }
  }
}
