using System;
using Forms = System.Windows.Forms;

namespace MarginDesktop.UI {
  // System tray controller powered by procedural BrandIcon (zero external .ico asset).
  // Cleanly clears Visible before Dispose so no ghost tray icon remains on exit.
  public sealed class TrayController : IDisposable {
    public event EventHandler RegionTranslateRequested;
    public event EventHandler QuickTranslateRequested;
    public event EventHandler ShowLastResultRequested;
    public event EventHandler SettingsRequested;
    public event EventHandler<bool> EnabledToggled;
    public event EventHandler ExitRequested;

    readonly BrandIcon IconAsset;
    Forms.NotifyIcon Tray;
    Forms.ToolStripMenuItem ToggleEnabledItem;
    bool CurrentEnabled = true;
    bool Disposed;

    public TrayController() {
      IconAsset = BrandIcon.Create();
      Tray = new Forms.NotifyIcon {
        Icon = IconAsset.TrayIcon,
        Text = "Margin Desktop · 桌面划词与框选直译",
        Visible = true
      };

      var menu = new Forms.ContextMenuStrip();
      menu.Items.Add("框选屏幕直译 (Alt+S)", null, delegate {
        var h = RegionTranslateRequested;
        if (h != null) h(this, EventArgs.Empty);
      });
      menu.Items.Add("快捷翻译窗口 (Ctrl+Alt+T)", null, delegate {
        var h = QuickTranslateRequested;
        if (h != null) h(this, EventArgs.Empty);
      });
      menu.Items.Add("显示上次译文卡片", null, delegate {
        var h = ShowLastResultRequested;
        if (h != null) h(this, EventArgs.Empty);
      });
      menu.Items.Add(new Forms.ToolStripSeparator());

      ToggleEnabledItem = new Forms.ToolStripMenuItem("启用全局划词与三击空格译写") { Checked = true };
      ToggleEnabledItem.Click += delegate {
        CurrentEnabled = !CurrentEnabled;
        UpdateEnabledState(CurrentEnabled);
        var h = EnabledToggled;
        if (h != null) h(this, CurrentEnabled);
      };
      menu.Items.Add(ToggleEnabledItem);

      menu.Items.Add("Margin Studio 设置与配置导入", null, delegate {
        var h = SettingsRequested;
        if (h != null) h(this, EventArgs.Empty);
      });
      menu.Items.Add(new Forms.ToolStripSeparator());
      menu.Items.Add("退出 Margin Desktop", null, delegate {
        var h = ExitRequested;
        if (h != null) h(this, EventArgs.Empty);
      });

      Tray.ContextMenuStrip = menu;
      Tray.DoubleClick += delegate {
        var h = QuickTranslateRequested;
        if (h != null) h(this, EventArgs.Empty);
      };
    }

    public void UpdateEnabledState(bool enabled) {
      CurrentEnabled = enabled;
      if (ToggleEnabledItem != null) {
        ToggleEnabledItem.Checked = enabled;
        ToggleEnabledItem.Text = enabled ? "已启用划词与三击空格（点击暂停）" : "已暂停划词与三击空格（点击恢复）";
      }
      if (Tray != null) {
        Tray.Text = enabled
          ? "Margin Desktop · 运行中 (Alt+S 框选 / Ctrl+Alt+T 快捷)"
          : "Margin Desktop · 已暂停划词 (Alt+S 仍可用)";
      }
    }

    public void ShowBalloon(string title, string message) {
      if (Disposed || Tray == null) return;
      try {
        Tray.ShowBalloonTip(2600, title ?? "Margin Desktop", message ?? "", Forms.ToolTipIcon.Info);
      } catch { }
    }

    public void Dispose() {
      if (Disposed) return;
      Disposed = true;
      if (Tray != null) {
        try { Tray.Visible = false; } catch { }
        try {
          if (Tray.ContextMenuStrip != null) Tray.ContextMenuStrip.Dispose();
        } catch { }
        try { Tray.Dispose(); } catch { }
        Tray = null;
      }
    }
  }
}
