using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace MarginDesktop.UI {
  // Compact Quiet Paper horizontal opacity slider popover (20% - 100%).
  public sealed class OpacityControl {
    public event Action<double> Changed;
    public readonly Button Button;
    readonly Window Owner;
    readonly Popup Flyout;
    readonly Slider Slider;
    readonly TextBlock ValueLabel;

    public double Percent { get { return Slider.Value; } }
    public bool IsPopupOpen { get { return Flyout.IsOpen; } }

    public OpacityControl(Window owner, ResourceDictionary resources) {
      Owner = owner;
      Button = PaperStyles.IconButton(Glyphs.Droplet(), Toggle, "透明度 · 100%");
      var panel = new StackPanel { Width = 208 };
      if (resources != null) panel.Resources.MergedDictionaries.Add(resources);

      var head = new DockPanel { LastChildFill = true, Margin = new Thickness(2, 0, 2, 4) };
      ValueLabel = PaperStyles.Text("100%", PaperTheme.Body, PaperTheme.Ink);
      DockPanel.SetDock(ValueLabel, Dock.Right);
      head.Children.Add(ValueLabel);
      head.Children.Add(PaperStyles.Text("窗口不透明度", PaperTheme.Meta, PaperTheme.Muted));
      panel.Children.Add(head);

      Slider = new Slider {
        Minimum = 20,
        Maximum = 100,
        Value = 100,
        Orientation = Orientation.Horizontal,
        Margin = new Thickness(0, 2, 0, 6),
        SmallChange = 1,
        LargeChange = 10,
        IsSnapToTickEnabled = false,
        IsMoveToPointEnabled = true
      };
      Slider.SetValue(AutomationProperties.NameProperty, "窗口不透明度");
      Slider.ValueChanged += delegate { OnSliderChanged(); };
      panel.Children.Add(Slider);

      var reset = PaperStyles.Plain("恢复 100%", delegate { Slider.Value = 100; }, "恢复完全不透明");
      reset.HorizontalAlignment = HorizontalAlignment.Right;
      reset.Margin = new Thickness(0, 0, -6, -2);
      panel.Children.Add(reset);

      Flyout = new Popup {
        PlacementTarget = Button,
        Placement = PlacementMode.Bottom,
        HorizontalOffset = -184,
        VerticalOffset = 2,
        AllowsTransparency = true,
        StaysOpen = false,
        PopupAnimation = SystemParameters.ClientAreaAnimation ? PopupAnimation.Fade : PopupAnimation.None
      };
      var face = new Border { Padding = new Thickness(14, 10, 14, 10), Child = panel };
      var shell = PaperStyles.Shell(face, 10, 10, true);
      shell.Face.Background = PaperTheme.Overlay;
      Flyout.Child = shell;

      Flyout.Opened += delegate { Slider.Focus(); };
      owner.IsVisibleChanged += delegate { if (!owner.IsVisible) Close(); };
      owner.LocationChanged += delegate { Close(); };
      owner.SizeChanged += delegate { Close(); };
      owner.Closed += delegate { Close(); };
      panel.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
        if (e.Key == Key.Escape) { Close(); Button.Focus(); e.Handled = true; }
      };
    }

    void Toggle() {
      Flyout.IsOpen = !Flyout.IsOpen;
    }

    void OnSliderChanged() {
      var shell = Owner.Content as WindowShell;
      if (shell != null) shell.SetContentOpacity(Slider.Value / 100.0);
      int pct = (int)Math.Round(Slider.Value);
      ValueLabel.Text = pct + "%";
      Button.ToolTip = "透明度 · " + pct + "% 不透明";
      var handler = Changed;
      if (handler != null) handler(Slider.Value);
    }

    public void Close() {
      Flyout.IsOpen = false;
    }

    public void SetPercent(double value) {
      Slider.Value = Math.Max(20, Math.Min(100, value));
    }
  }
}
