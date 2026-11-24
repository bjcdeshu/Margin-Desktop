using System.Windows.Media;

namespace MarginDesktop.UI {
  // Margin Desktop · "Quiet Paper" / "Unbow Warm Editorial" Design Tokens.
  // Warm archival paper surfaces, crisp hairline structure, vermilion-terracotta
  // margin line & burnished amber accent. Every text/surface pair >= 4.5:1 AA.
  public static class PaperTheme {
    public static readonly SolidColorBrush Ink = Theme.Brush("PaperInk", "#1C1914");
    public static readonly SolidColorBrush InkSecondary = Theme.Brush("PaperInk2", "#4B453B");
    public static readonly SolidColorBrush Muted = Theme.Brush("PaperMuted", "#6F685B");
    public static readonly SolidColorBrush Faint = Theme.Brush("PaperFaint", "#8D8576");

    public static readonly SolidColorBrush Canvas = Theme.Brush("PaperCanvas", "#F8F6F0");
    public static readonly SolidColorBrush Surface = Theme.Brush("PaperSurface", "#FFFEFA");
    public static readonly SolidColorBrush Sunken = Theme.Brush("PaperSunken", "#F4F1E9");
    public static readonly SolidColorBrush Overlay = Theme.Brush("PaperOverlay", "#FFFEFA");
    public static readonly SolidColorBrush Hover = Theme.Brush("PaperHover", "#1278684C");
    public static readonly SolidColorBrush Pressed = Theme.Brush("PaperPressed", "#2178684C");

    public static readonly SolidColorBrush Line = Theme.Brush("PaperLine", "#E6E0D3");
    public static readonly SolidColorBrush LineStrong = Theme.Brush("PaperLineStrong", "#D4CCB9");
    public static readonly SolidColorBrush Edge = Theme.Brush("PaperEdge", "#DFD8C8");

    // Signature Margin vermilion-terracotta accent & burnished amber tint.
    public static readonly SolidColorBrush Accent = Theme.Brush("PaperAccent", "#C85A32");
    public static readonly SolidColorBrush AccentText = Theme.Brush("PaperAccentText", "#A84723");
    public static readonly SolidColorBrush AccentStrong = Theme.Brush("PaperAccentStrong", "#B64F29");
    public static readonly SolidColorBrush AccentTint = Theme.Brush("PaperAccentTint", "#1CC85A32");
    public static readonly SolidColorBrush AccentBorder = Theme.Brush("PaperAccentBorder", "#4DC85A32");
    public static readonly SolidColorBrush MarginRule = Theme.Brush("PaperMarginRule", "#C85A32");
    public static readonly SolidColorBrush OnAccent = Theme.Brush("PaperOnAccent", "#FFFEFA");

    // Secondary bronze/gold editorial tint for vision/smart badges.
    public static readonly SolidColorBrush Bronze = Theme.Brush("PaperBronze", "#8C5A21");
    public static readonly SolidColorBrush BronzeTint = Theme.Brush("PaperBronzeTint", "#1A9A6324");

    public static readonly SolidColorBrush Danger = Theme.Brush("PaperDanger", "#B53D2A");
    public static readonly SolidColorBrush DangerTint = Theme.Brush("PaperDangerTint", "#16B53D2A");
    public static readonly SolidColorBrush Success = Theme.Brush("PaperSuccess", "#2B7A4B");
    public static readonly SolidColorBrush SuccessTint = Theme.Brush("PaperSuccessTint", "#182B7A4B");
    public static readonly SolidColorBrush Skeleton = Theme.Brush("PaperSkeleton", "#EBE6DA");

    public static readonly ThemeNumber ShadowKey = new ThemeNumber(0.09);
    public static readonly ThemeNumber ShadowAmbient = new ThemeNumber(0.11);

    // Local Windows system font stacks only — zero network font requests.
    public static readonly FontFamily UiFont = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
    public static readonly FontFamily StrongFont = new FontFamily("Segoe UI, Microsoft YaHei UI");
    public static readonly FontFamily SerifFont = new FontFamily("Georgia, Cambria, Songti SC, SimSun, Microsoft YaHei UI");
    public static readonly FontFamily MonoFont = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");
    public static readonly TextFormattingMode ReadingFormatting = TextFormattingMode.Ideal;

    public const double Caption = 11;
    public const double Meta = 12;
    public const double Body = 13;
    public const double Title = 14;
    public const double SectionTitle = 16;
    public const double PageTitle = 20;
    public const double ReadingLineHeight = 1.62;

    public static bool IsDark { get; private set; }

    // Prevent beforefieldinit: Apply may be called before any static brush is touched.
    static PaperTheme() { }

    public static void Apply(bool dark) {
      IsDark = dark;
      Theme.Set("PaperInk", dark ? "#ECE4D2" : "#1C1914");
      Theme.Set("PaperInk2", dark ? "#CCC3B0" : "#4B453B");
      Theme.Set("PaperMuted", dark ? "#A49B88" : "#6F685B");
      Theme.Set("PaperFaint", dark ? "#7D7565" : "#8D8576");

      Theme.Set("PaperCanvas", dark ? "#151411" : "#F8F6F0");
      Theme.Set("PaperSurface", dark ? "#1D1B17" : "#FFFEFA");
      Theme.Set("PaperSunken", dark ? "#141310" : "#F4F1E9");
      Theme.Set("PaperOverlay", dark ? "#25221D" : "#FFFEFA");
      Theme.Set("PaperHover", dark ? "#16ECE4D2" : "#1278684C");
      Theme.Set("PaperPressed", dark ? "#24ECE4D2" : "#2178684C");

      Theme.Set("PaperLine", dark ? "#2C2822" : "#E6E0D3");
      Theme.Set("PaperLineStrong", dark ? "#3D372E" : "#D4CCB9");
      Theme.Set("PaperEdge", dark ? "#332E26" : "#DFD8C8");

      Theme.Set("PaperAccent", dark ? "#DC8460" : "#C85A32");
      Theme.Set("PaperAccentText", dark ? "#E69573" : "#A84723");
      Theme.Set("PaperAccentStrong", dark ? "#C86A45" : "#B64F29");
      Theme.Set("PaperAccentTint", dark ? "#2BDC8460" : "#1CC85A32");
      Theme.Set("PaperAccentBorder", dark ? "#59DC8460" : "#4DC85A32");
      Theme.Set("PaperMarginRule", dark ? "#DC8460" : "#C85A32");
      Theme.Set("PaperOnAccent", dark ? "#171411" : "#FFFEFA");

      Theme.Set("PaperBronze", dark ? "#DDB16F" : "#8C5A21");
      Theme.Set("PaperBronzeTint", dark ? "#24DDB16F" : "#1A9A6324");

      Theme.Set("PaperDanger", dark ? "#E8877A" : "#B53D2A");
      Theme.Set("PaperDangerTint", dark ? "#20E8877A" : "#16B53D2A");
      Theme.Set("PaperSuccess", dark ? "#80C796" : "#2B7A4B");
      Theme.Set("PaperSuccessTint", dark ? "#2080C796" : "#182B7A4B");
      Theme.Set("PaperSkeleton", dark ? "#2A2721" : "#EBE6DA");

      ShadowKey.Set(dark ? 0.40 : 0.09);
      ShadowAmbient.Set(dark ? 0.48 : 0.11);
    }
  }
}
