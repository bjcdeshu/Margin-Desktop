using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using DrawingImaging = System.Drawing.Imaging;

namespace MarginDesktop.UI {
  // Deterministic synthetic PNG screenshot generator for all Margin Desktop Quiet Paper surfaces.
  public static class UiPreviewRunner {
    public static List<string> RenderAll(string outputDir) {
      if (string.IsNullOrWhiteSpace(outputDir)) throw new ArgumentException("outputDir is required.");
      string fullDir = Path.GetFullPath(outputDir);
      Directory.CreateDirectory(fullDir);

      bool prevAnim = UiNative.AnimationsEnabled;
      bool prevDark = PaperTheme.IsDark;
      UiNative.AnimationsEnabled = false;

      var created = new List<string>();
      byte[] sampleImagePng = CreateSyntheticSampleCardPng();

      try {
        foreach (bool dark in new bool[] { false, true }) {
          string suffix = dark ? "dark" : "light";
          PaperTheme.Apply(dark);

          // 1. ResultCardWindow (with OCR + cropped thumbnail + "+ 存术语" + "视觉精翻")
          var card = new ResultCardWindow(null);
          card.Window.ShowInTaskbar = false;
          card.Window.Width = 528;
          card.Window.Height = 496;
          card.ConfigureDefaults("zh-CN", "DeepSeek · deepseek-chat", 14.5);
          card.BeginRunForRegion(
            "demo-region",
            new Drawing.Rectangle(100, 100, 320, 140),
            sampleImagePng,
            "KV Cache quantization reduces memory bandwidth pressure during long-context autoregressive decoding while preserving Transformer attention fidelity.",
            "zh-CN",
            "OCR · 42ms",
            false);
          card.ToggleSource();
          card.CompleteRun(
            "demo-region",
            "**KV Cache** 量化可在长上下文自回归解码阶段显著降低显存带宽压力，同时保持 **Transformer** 注意力机制的精度。\n\n- 适用场景：超长上下文推理与高并发批处理\n- 术语保护：`KV Cache`、`Transformer` 已按 Margin 术语表保留原词",
            "DeepSeek · deepseek-chat",
            "已完成");
          card.ScrollToTop();
          created.Add(CaptureWindowOffscreen(card.Window, Path.Combine(fullDir, "result-card-" + suffix + ".png"), dark));
          ForceClose(card.Window);

          // 2. QuickTranslateWindow (smart clipboard image + OCR + Markdown split view)
          var quick = new QuickTranslateWindow(null);
          quick.Window.ShowInTaskbar = false;
          quick.Window.Width = 796;
          quick.Window.Height = 496;
          quick.ConfigureDefaults("zh-CN", "OpenAI · gpt-4.1-mini", 14.5);
          quick.SetClipboardImage(sampleImagePng, 520, 220, "已自动识别剪贴板图片");
          quick.Submit(false);
          quick.UpdateOcrExtractedText(quick.ActiveRunId, "Zero-copy IPC pipeline keeps idle CPU at 0.0% and resident memory under 30 MB on Windows 11 240Hz displays.", "OCR 38ms");
          quick.CompleteRun(
            quick.ActiveRunId,
            "零拷贝进程间通信管道可在 **Windows 11 240Hz** 显示环境下将空闲 CPU 占用保持在 `0.0%`，常驻内存控制在 **30 MB** 以内。\n\n> 提示：点击右上角 **视觉精翻** 可将原图直接送入多模态视觉大模型深度解析公式与图表。",
            "OpenAI · gpt-4.1-mini",
            "已完成");
          created.Add(CaptureWindowOffscreen(quick.Window, Path.Combine(fullDir, "quick-translate-" + suffix + ".png"), dark));
          ForceClose(quick.Window);

          // 3. SelectionToolbarWindow (non-activating pill)
          var toolbar = new SelectionToolbarWindow();
          created.Add(CaptureWindowOffscreen(toolbar.Window, Path.Combine(fullDir, "selection-toolbar-" + suffix + ".png"), dark));
          ForceClose(toolbar.Window);

          // 3b. InputStatusPillWindow (non-activating input quick-translate micro-pill)
          if (!dark) {
            var pill = new InputStatusPillWindow();
            pill.SetStateForPreview("正在译写… · Esc 取消");
            created.Add(CaptureWindowOffscreen(pill.Window, Path.Combine(fullDir, "input-status-pill-light.png"), dark));
            pill.Dispose();
          }

          // 4. SettingsWindow (Margin Studio — Import Summary tab)
          var settings = new SettingsWindow(null);
          settings.Window.ShowInTaskbar = false;
          settings.Window.Width = 840;
          settings.Window.Height = 620;
          settings.LoadModel(BuildSampleSettingsModel(dark));
          settings.SelectTab(0);
          created.Add(CaptureWindowOffscreen(settings.Window, Path.Combine(fullDir, "settings-studio-" + suffix + ".png"), dark));

          if (!dark) {
            settings.SelectTab(4); // Glossary Studio tab
            created.Add(CaptureWindowOffscreen(settings.Window, Path.Combine(fullDir, "settings-glossary-light.png"), dark));
          }
          ForceClose(settings.Window);
        }
      } finally {
        UiNative.AnimationsEnabled = prevAnim;
        PaperTheme.Apply(prevDark);
      }

      return created;
    }

    static UiSettingsModel BuildSampleSettingsModel(bool dark) {
      var m = new UiSettingsModel {
        ThemeMode = dark ? "dark" : "light",
        TargetLanguage = "zh-CN",
        ActiveTranslationChannelId = "deepseek-main",
        ActiveTranslationModel = "deepseek-chat",
        ActiveVisionChannelId = "openai-vision",
        ActiveVisionModel = "gpt-4o",
        BrowserAutoYield = true,
        SuppressTripleSpaceInSensitiveApps = true,
        LaunchAtLoginSilentTray = true
      };
      m.Channels.Add(new UiChannelItem {
        Id = "deepseek-main",
        Name = "DeepSeek 主通道",
        Protocol = "openai-chat",
        BaseUrl = "https://api.deepseek.com/v1",
        Model = "deepseek-chat",
        MaskedKey = "sk-••••9c4f",
        Enabled = true,
        SupportsVision = false
      });
      m.Channels.Add(new UiChannelItem {
        Id = "openai-vision",
        Name = "OpenAI Vision 精翻",
        Protocol = "openai-chat",
        BaseUrl = "https://api.openai.com/v1",
        Model = "gpt-4o",
        MaskedKey = "sk-••••7a12",
        Enabled = true,
        SupportsVision = true
      });
      m.Channels.Add(new UiChannelItem {
        Id = "google-free",
        Name = "Google Free（零配置内置通道）",
        Protocol = "google-web",
        BaseUrl = "https://translate.googleapis.com",
        Model = "google-free",
        MaskedKey = "无需 API Key",
        Enabled = true,
        SupportsVision = false
      });
      m.Glossary.Add(new UiGlossaryItem { K = "KV Cache", V = "", Domain = "ai", Enabled = true });
      m.Glossary.Add(new UiGlossaryItem { K = "Transformer", V = "", Domain = "ai", Enabled = true });
      m.Glossary.Add(new UiGlossaryItem { K = "prompt injection", V = "提示词注入", Domain = "security", Enabled = true });
      m.Glossary.Add(new UiGlossaryItem { K = "Zero-copy IPC", V = "零拷贝进程间通信", Domain = "systems", Enabled = true });
      m.LastImport = new UiImportSummary {
        Success = true,
        Message = "已同步浏览器 Margin v2.3.7 配置",
        ChannelCount = 3,
        GlossaryCount = 4,
        PreserveTermCount = 2,
        TranslationModelSummary = "DeepSeek · deepseek-chat",
        VisionModelSummary = "OpenAI · gpt-4o",
        EncryptedWithDpapi = true,
        ChannelLines = new List<string> {
          "DeepSeek 主通道  [openai-chat]  Key: sk-••••9c4f  Model: deepseek-chat",
          "OpenAI Vision 精翻  [openai-chat]  Key: sk-••••7a12  Model: gpt-4o",
          "Google Free  [google-web]  内置零配置兜底"
        }
      };
      return m;
    }

    static string CaptureWindowOffscreen(Window window, string pngPath, bool dark) {
      window.WindowStartupLocation = WindowStartupLocation.Manual;
      window.ShowActivated = false;
      window.Topmost = false;
      window.Left = -24000;
      window.Top = -24000;
      window.Show();
      PumpDispatcher();
      window.UpdateLayout();
      PumpDispatcher();

      double scale = 1.5;
      double dipW = Math.Max(1, window.ActualWidth > 0 ? window.ActualWidth : window.Width);
      double dipH = Math.Max(1, window.ActualHeight > 0 ? window.ActualHeight : window.Height);
      int pad = 20;
      int pixelW = (int)Math.Ceiling((dipW + pad * 2) * scale);
      int pixelH = (int)Math.Ceiling((dipH + pad * 2) * scale);

      var rtb = new RenderTargetBitmap(pixelW, pixelH, 96.0 * scale, 96.0 * scale, PixelFormats.Pbgra32);
      var dv = new DrawingVisual();
      using (var dc = dv.RenderOpen()) {
        // Warm studio backdrop so window edges & shadows inspect cleanly in both Light & Dark modes.
        var bg = new SolidColorBrush(dark ? Color.FromRgb(0x0E, 0x0D, 0x0B) : Color.FromRgb(0xEC, 0xE7, 0xDC));
        dc.DrawRectangle(bg, null, new Rect(0, 0, dipW + pad * 2, dipH + pad * 2));
        var content = window.Content as Visual;
        if (content != null) {
          var brush = new VisualBrush(content) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
          dc.DrawRectangle(brush, null, new Rect(pad, pad, dipW, dipH));
        }
      }
      rtb.Render(dv);

      var encoder = new PngBitmapEncoder();
      encoder.Frames.Add(BitmapFrame.Create(rtb));
      using (var fs = new FileStream(pngPath, FileMode.Create, FileAccess.Write, FileShare.None)) {
        encoder.Save(fs);
      }
      return pngPath;
    }

    static void ForceClose(Window window) {
      if (window == null) return;
      try { window.Hide(); } catch { }
      try {
        window.Closing += delegate(object s, System.ComponentModel.CancelEventArgs e) { e.Cancel = false; };
        window.Close();
      } catch { }
    }

    static void PumpDispatcher() {
      var frame = new DispatcherFrame();
      Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new DispatcherOperationCallback(delegate(object arg) {
        ((DispatcherFrame)arg).Continue = false;
        return null;
      }), frame);
      Dispatcher.PushFrame(frame);
    }

    // Generates a crisp synthetic technical card bitmap for realistic thumbnail previews.
    static byte[] CreateSyntheticSampleCardPng() {
      using (var bmp = new Drawing.Bitmap(520, 220, DrawingImaging.PixelFormat.Format32bppArgb)) {
        using (var g = Drawing.Graphics.FromImage(bmp)) {
          g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
          g.TextRenderingHint = Drawing.Text.TextRenderingHint.ClearTypeGridFit;
          g.Clear(Drawing.Color.FromArgb(255, 0x1E, 0x20, 0x24));

          using (var accent = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 0xDC, 0x84, 0x60))) {
            g.FillRectangle(accent, 18, 22, 4, 176);
          }
          using (var headFont = new Drawing.Font("Segoe UI", 13f, Drawing.FontStyle.Bold))
          using (var bodyFont = new Drawing.Font("Consolas", 10.5f, Drawing.FontStyle.Regular))
          using (var white = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 0xEC, 0xE4, 0xD2)))
          using (var muted = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 0xA8, 0xB0, 0xBA))) {
            g.DrawString("Margin Architecture · Captured Region", headFont, white, 34, 24);
            g.DrawString("KV Cache quantization reduces memory bandwidth\npressure during long-context autoregressive decoding\nwhile preserving Transformer attention fidelity.", bodyFont, muted, new Drawing.RectangleF(34, 62, 462, 130));
          }
        }
        using (var ms = new MemoryStream()) {
          bmp.Save(ms, DrawingImaging.ImageFormat.Png);
          return ms.ToArray();
        }
      }
    }
  }
}
