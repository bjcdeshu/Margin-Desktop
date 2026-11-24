using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;

namespace MarginDesktop.UI {
  // Bound color holder so sealed WPF Styles/ControlTemplates update live on theme switch.
  public sealed class ThemeColor : INotifyPropertyChanged {
    public Color Value { get; private set; }
    public event PropertyChangedEventHandler PropertyChanged;

    public void Set(string hex) {
      Value = (Color)ColorConverter.ConvertFromString(hex);
      var handler = PropertyChanged;
      if (handler != null) handler(this, new PropertyChangedEventArgs("Value"));
    }
  }

  // Numeric theme value that sealed effects/styles can bind to (e.g. shadow opacity).
  public sealed class ThemeNumber : INotifyPropertyChanged {
    public double Value { get; private set; }
    public event PropertyChangedEventHandler PropertyChanged;

    public ThemeNumber(double value) {
      Value = value;
    }

    public void Set(double value) {
      Value = value;
      var handler = PropertyChanged;
      if (handler != null) handler(this, new PropertyChangedEventArgs("Value"));
    }
  }

  public static class Theme {
    static readonly Dictionary<string, ThemeColor> Colors = new Dictionary<string, ThemeColor>();

    public static SolidColorBrush Brush(string key, string initialHex) {
      ThemeColor color;
      if (!Colors.TryGetValue(key, out color)) {
        color = new ThemeColor();
        color.Set(initialHex);
        Colors[key] = color;
      }
      var brush = new SolidColorBrush();
      BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty, new Binding("Value") { Source = color });
      return brush;
    }

    public static void Set(string key, string hex) {
      ThemeColor color;
      if (Colors.TryGetValue(key, out color)) {
        color.Set(hex);
      }
    }

    public static Color GetColor(string key, Color fallback) {
      ThemeColor color;
      return Colors.TryGetValue(key, out color) ? color.Value : fallback;
    }
  }
}
