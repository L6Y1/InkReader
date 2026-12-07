using System.Windows;
using System.Windows.Media;

namespace InkReader.App.Themes;

/// <summary>
/// 阅读主题 v2：9 个语义化设计令牌（对应 UI 设计规范 v2 第 2.1 节）。
/// 切换主题 = 把这些令牌写入 Application.Resources 的 Ink.* 键，
/// 全部控件经 DynamicResource 热联动。
/// </summary>
/// <param name="Background">页面底色 --bg</param>
/// <param name="Surface">浮层面板 --surface</param>
/// <param name="Surface2">凹陷面 / hover --surface-2</param>
/// <param name="Border">边框 --border</param>
/// <param name="Text">正文 --text</param>
/// <param name="Text2">次要文字 --text-2</param>
/// <param name="Accent">强调 --accent</param>
/// <param name="AccentSoft">强调半透明底 --accent-soft（A 通道）</param>
/// <param name="OnAccent">主按钮上的文字色（月白等浅强调色用深色字）</param>
public record ReaderTheme(
    string Name,
    Color Background, Color Surface, Color Surface2, Color Border,
    Color Text, Color Text2, Color Accent,
    byte AccentSoftAlpha,
    Color OnAccent)
{
    public SolidColorBrush BackgroundBrush { get; } = new(Background);
    public SolidColorBrush SurfaceBrush { get; } = new(Surface);
    public SolidColorBrush Surface2Brush { get; } = new(Surface2);
    public SolidColorBrush BorderBrush2 { get; } = new(Border);
    public SolidColorBrush ForegroundBrush { get; } = new(Text);
    public SolidColorBrush Text2Brush { get; } = new(Text2);
    public SolidColorBrush AccentBrush { get; } = new(Accent);
    public SolidColorBrush OnAccentBrush { get; } = new(OnAccent);

    /// <summary>当前章节高亮 / 搜索命中 / 选中态等半透明强调底色。</summary>
    public SolidColorBrush AccentSoftBrush { get; } =
        new(Color.FromArgb(AccentSoftAlpha, Accent.R, Accent.G, Accent.B));
}

public static class ReaderThemes
{
    public static readonly ReaderTheme Paper = new("纸白",
        C(0xF7, 0xF5, 0xEF), C(0xFF, 0xFF, 0xFF), C(0xEF, 0xEB, 0xE0), C(0xE3, 0xDE, 0xCF),
        C(0x23, 0x21, 0x1C), C(0x6E, 0x6A, 0x5E), C(0xC2, 0x4E, 0x32),
        0x21, C(0xFF, 0xFF, 0xFF));

    public static readonly ReaderTheme EyeCare = new("护眼",
        C(0xD9, 0xEB, 0xD6), C(0xEA, 0xF4, 0xE6), C(0xDD, 0xEA, 0xD8), C(0xC9, 0xDC, 0xC4),
        C(0x25, 0x33, 0x1F), C(0x5B, 0x70, 0x52), C(0x2F, 0x6B, 0x4F),
        0x24, C(0xFF, 0xFF, 0xFF));

    public static readonly ReaderTheme Parchment = new("羊皮纸",
        C(0xF5, 0xEF, 0xDF), C(0xFC, 0xF8, 0xEC), C(0xEB, 0xE3, 0xCC), C(0xE0, 0xD5, 0xB8),
        C(0x3F, 0x35, 0x27), C(0x7C, 0x6F, 0x58), C(0x9A, 0x74, 0x30),
        0x26, C(0xFF, 0xFF, 0xFF));

    public static readonly ReaderTheme Night = new("夜间",
        C(0x19, 0x1B, 0x1E), C(0x20, 0x23, 0x29), C(0x26, 0x2A, 0x31), C(0x2E, 0x32, 0x3A),
        C(0xC0, 0xC4, 0xCB), C(0x8A, 0x8F, 0x98), C(0x7F, 0xA6, 0xD4),
        0x29, C(0x14, 0x18, 0x1F));

    /// <summary>品牌印章色：恒为朱砂，不随主题。</summary>
    public static readonly Color Seal = C(0xC2, 0x4E, 0x32);

    public static IReadOnlyList<ReaderTheme> All { get; } = new[] { Paper, EyeCare, Parchment, Night };

    public static ReaderTheme Find(string? name)
        => All.FirstOrDefault(t => t.Name == name) ?? Paper;

    /// <summary>把主题令牌写入 Application.Resources（DynamicResource 自动热联动）。</summary>
    public static void ApplyToApp(ReaderTheme theme)
    {
        var res = Application.Current.Resources;
        res["Ink.Bg"] = theme.BackgroundBrush;
        res["Ink.Surface"] = theme.SurfaceBrush;
        res["Ink.Surface2"] = theme.Surface2Brush;
        res["Ink.Border"] = theme.BorderBrush2;
        res["Ink.Text"] = theme.ForegroundBrush;
        res["Ink.Text2"] = theme.Text2Brush;
        res["Ink.Accent"] = theme.AccentBrush;
        res["Ink.AccentSoft"] = theme.AccentSoftBrush;
        res["Ink.OnAccent"] = theme.OnAccentBrush;
    }

    private static Color C(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
}
