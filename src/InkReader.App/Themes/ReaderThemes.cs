using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace InkReader.App.Themes;

/// <summary>
/// 阅读主题 v2：语义化设计令牌（对应 UI 设计规范 v2 第 2.1 / 2.4 节）。
/// 切换主题 = 把这些令牌写入 Application.Resources 的 Ink.* 键，
/// 全部控件经 DynamicResource 热联动。
/// </summary>
public record ReaderTheme
{
    public required string Name { get; init; }

    /// <summary>页面底色 --bg</summary>
    public required Color Background { get; init; }

    /// <summary>浮层面板 --surface</summary>
    public required Color Surface { get; init; }

    /// <summary>凹陷面 / hover --surface-2</summary>
    public required Color Surface2 { get; init; }

    /// <summary>边框 --border</summary>
    public required Color Border { get; init; }

    /// <summary>正文 --text</summary>
    public required Color Text { get; init; }

    /// <summary>次要文字 --text-2</summary>
    public required Color Text2 { get; init; }

    /// <summary>强调 --accent</summary>
    public required Color Accent { get; init; }

    /// <summary>强调半透明底的 A 通道（--accent-soft）。</summary>
    public required byte AccentSoftAlpha { get; init; }

    /// <summary>主按钮上的文字色（浅强调色用深色字保证对比度）。</summary>
    public required Color OnAccent { get; init; }

    /// <summary>抽屉遮罩色 --scrim。</summary>
    public required Color Scrim { get; init; }

    // ── v2.9 令牌：实心填充与语义色（主按钮 / 开关 / 滑块 / 状态提示） ──

    /// <summary>实心填充色 --accent-fill（夜间不用刺眼的浅蓝，单独压深）。</summary>
    public required Color AccentFill { get; init; }

    /// <summary>实心填充上的文字色 --on-fill。</summary>
    public required Color OnFill { get; init; }

    /// <summary>卡片底 --card。</summary>
    public required Color Card { get; init; }

    /// <summary>输入框 / 凹陷字段底 --field。</summary>
    public required Color Field { get; init; }

    /// <summary>滑杆 / 分段槽的轨道底 --track。</summary>
    public required Color Track { get; init; }

    /// <summary>滚动条滑块 --sb（含不透明度）。</summary>
    public required Color ScrollThumb { get; init; }

    /// <summary>成功 / 已就绪 --ok。</summary>
    public required Color Ok { get; init; }

    /// <summary>--ok-soft 的 A 通道。</summary>
    public required byte OkSoftAlpha { get; init; }

    /// <summary>警告 --warn。</summary>
    public required Color Warn { get; init; }

    /// <summary>--warn-soft 的 A 通道。</summary>
    public required byte WarnSoftAlpha { get; init; }

    /// <summary>危险 / 错误 --danger。</summary>
    public required Color Danger { get; init; }

    /// <summary>--danger-soft 的 A 通道。</summary>
    public required byte DangerSoftAlpha { get; init; }

    /// <summary>阴影颜色（暖墨 / 纯黑）。</summary>
    public required Color ShadowColor { get; init; }

    /// <summary>shadow-1 不透明度（0 1px 3px）。</summary>
    public required double Shadow1Opacity { get; init; }

    /// <summary>shadow-2 不透明度（0 12px 40px -12px）。</summary>
    public required double Shadow2Opacity { get; init; }

    private SolidColorBrush? _backgroundBrush, _surfaceBrush, _surface2Brush, _borderBrush;
    private SolidColorBrush? _foregroundBrush, _text2Brush, _accentBrush, _onAccentBrush, _accentSoftBrush;
    private SolidColorBrush? _selectionBrush;
    private SolidColorBrush? _accentFillBrush, _onFillBrush, _cardBrush, _fieldBrush, _trackBrush, _scrollThumbBrush;
    private SolidColorBrush? _okBrush, _okSoftBrush, _warnBrush, _warnSoftBrush, _dangerBrush, _dangerSoftBrush;

    public SolidColorBrush BackgroundBrush => _backgroundBrush ??= new SolidColorBrush(Background); // 缓存画刷（延迟创建，随主题实例复用）
    public SolidColorBrush SurfaceBrush => _surfaceBrush ??= new SolidColorBrush(Surface);
    public SolidColorBrush Surface2Brush => _surface2Brush ??= new SolidColorBrush(Surface2);
    public SolidColorBrush BorderBrush2 => _borderBrush ??= new SolidColorBrush(Border);
    public SolidColorBrush ForegroundBrush => _foregroundBrush ??= new SolidColorBrush(Text);
    public SolidColorBrush Text2Brush => _text2Brush ??= new SolidColorBrush(Text2);
    public SolidColorBrush AccentBrush => _accentBrush ??= new SolidColorBrush(Accent);
    public SolidColorBrush OnAccentBrush => _onAccentBrush ??= new SolidColorBrush(OnAccent);

    /// <summary>当前章节高亮 / 搜索命中 / 选中态等半透明强调底色。</summary>
    public SolidColorBrush AccentSoftBrush => _accentSoftBrush ??=
        new SolidColorBrush(Color.FromArgb(AccentSoftAlpha, Accent.R, Accent.G, Accent.B));

    /// <summary>
    /// 选中文字的底色（规范 v2.5 §3.10）：强调色取 24% 不透明度，
    /// 比 <see cref="AccentSoftBrush"/> 重一档，和搜索命中 / 朗读句的底色分得开。
    /// </summary>
    public SolidColorBrush SelectionBrush => _selectionBrush ??=
        new SolidColorBrush(Color.FromArgb(0x3D, Accent.R, Accent.G, Accent.B));

    public SolidColorBrush AccentFillBrush => _accentFillBrush ??= new SolidColorBrush(AccentFill);
    public SolidColorBrush OnFillBrush => _onFillBrush ??= new SolidColorBrush(OnFill);
    public SolidColorBrush CardBrush => _cardBrush ??= new SolidColorBrush(Card);
    public SolidColorBrush FieldBrush => _fieldBrush ??= new SolidColorBrush(Field);
    public SolidColorBrush TrackBrush => _trackBrush ??= new SolidColorBrush(Track);
    public SolidColorBrush ScrollThumbBrush => _scrollThumbBrush ??= new SolidColorBrush(ScrollThumb);
    public SolidColorBrush OkBrush => _okBrush ??= new SolidColorBrush(Ok);
    public SolidColorBrush OkSoftBrush => _okSoftBrush ??= Soft(Ok, OkSoftAlpha);
    public SolidColorBrush WarnBrush => _warnBrush ??= new SolidColorBrush(Warn);
    public SolidColorBrush WarnSoftBrush => _warnSoftBrush ??= Soft(Warn, WarnSoftAlpha);
    public SolidColorBrush DangerBrush => _dangerBrush ??= new SolidColorBrush(Danger);
    public SolidColorBrush DangerSoftBrush => _dangerSoftBrush ??= Soft(Danger, DangerSoftAlpha);

    private static SolidColorBrush Soft(Color c, byte alpha)
        => new(Color.FromArgb(alpha, c.R, c.G, c.B));
}

public static class ReaderThemes
{
    public static readonly ReaderTheme Paper = new()
    {
        Name = "纸白",
        Background = C(0xF7, 0xF5, 0xEF), Surface = C(0xFF, 0xFF, 0xFF), Surface2 = C(0xEF, 0xEB, 0xE0),
        Border = C(0xE3, 0xDE, 0xCF), Text = C(0x23, 0x21, 0x1C), Text2 = C(0x6E, 0x6A, 0x5E),
        Accent = C(0xC2, 0x4E, 0x32), AccentSoftAlpha = 0x21, OnAccent = C(0xFF, 0xFF, 0xFF),
        Scrim = Color.FromArgb(0x52, 0x1E, 0x19, 0x0F), ShadowColor = C(0x1E, 0x19, 0x0F),
        Shadow1Opacity = 0.06, Shadow2Opacity = 0.25,
        AccentFill = C(0xC2, 0x4E, 0x32), OnFill = C(0xFF, 0xFF, 0xFF),
        Card = C(0xFA, 0xF8, 0xF2), Field = C(0xF4, 0xF1, 0xE8), Track = C(0xE6, 0xE0, 0xD1),
        ScrollThumb = Color.FromArgb(0x73, 0x6E, 0x6A, 0x5E),
        Ok = C(0x33, 0x79, 0x4E), OkSoftAlpha = 0x1F,
        Warn = C(0x9A, 0x64, 0x14), WarnSoftAlpha = 0x21,
        Danger = C(0xB2, 0x3A, 0x2B), DangerSoftAlpha = 0x1A,
    };

    public static readonly ReaderTheme EyeCare = new()
    {
        Name = "护眼",
        Background = C(0xD9, 0xEB, 0xD6), Surface = C(0xEA, 0xF4, 0xE6), Surface2 = C(0xDD, 0xEA, 0xD8),
        Border = C(0xC9, 0xDC, 0xC4), Text = C(0x25, 0x33, 0x1F), Text2 = C(0x5B, 0x70, 0x52),
        Accent = C(0x2F, 0x6B, 0x4F), AccentSoftAlpha = 0x24, OnAccent = C(0xFF, 0xFF, 0xFF),
        Scrim = Color.FromArgb(0x57, 0x14, 0x23, 0x12), ShadowColor = C(0x14, 0x23, 0x12),
        Shadow1Opacity = 0.07, Shadow2Opacity = 0.28,
        AccentFill = C(0x2F, 0x6B, 0x4F), OnFill = C(0xFF, 0xFF, 0xFF),
        Card = C(0xE1, 0xEE, 0xDD), Field = C(0xDC, 0xEB, 0xD8), Track = C(0xC8, 0xDB, 0xC3),
        ScrollThumb = Color.FromArgb(0x73, 0x5B, 0x70, 0x52),
        Ok = C(0x2F, 0x6B, 0x4F), OkSoftAlpha = 0x21,
        Warn = C(0x8A, 0x64, 0x18), WarnSoftAlpha = 0x24,
        Danger = C(0xA3, 0x3B, 0x2A), DangerSoftAlpha = 0x1C,
    };

    public static readonly ReaderTheme Parchment = new()
    {
        Name = "羊皮纸",
        Background = C(0xF5, 0xEF, 0xDF), Surface = C(0xFC, 0xF8, 0xEC), Surface2 = C(0xEB, 0xE3, 0xCC),
        Border = C(0xE0, 0xD5, 0xB8), Text = C(0x3F, 0x35, 0x27), Text2 = C(0x7C, 0x6F, 0x58),
        Accent = C(0x9A, 0x74, 0x30), AccentSoftAlpha = 0x26, OnAccent = C(0xFF, 0xFF, 0xFF),
        Scrim = Color.FromArgb(0x57, 0x32, 0x28, 0x14), ShadowColor = C(0x32, 0x28, 0x14),
        Shadow1Opacity = 0.08, Shadow2Opacity = 0.28,
        AccentFill = C(0x9A, 0x74, 0x30), OnFill = C(0xFF, 0xFF, 0xFF),
        Card = C(0xF4, 0xEE, 0xDD), Field = C(0xEF, 0xE7, 0xD3), Track = C(0xDD, 0xD2, 0xB6),
        ScrollThumb = Color.FromArgb(0x73, 0x7C, 0x6F, 0x58),
        Ok = C(0x55, 0x70, 0x3A), OkSoftAlpha = 0x21,
        Warn = C(0x8E, 0x6A, 0x1E), WarnSoftAlpha = 0x24,
        Danger = C(0xA3, 0x40, 0x2D), DangerSoftAlpha = 0x1C,
    };

    public static readonly ReaderTheme Night = new()
    {
        Name = "夜间",
        Background = C(0x19, 0x1B, 0x1E), Surface = C(0x20, 0x23, 0x29), Surface2 = C(0x26, 0x2A, 0x31),
        Border = C(0x2E, 0x32, 0x3A), Text = C(0xC0, 0xC4, 0xCB), Text2 = C(0x8A, 0x8F, 0x98),
        Accent = C(0x7F, 0xA6, 0xD4), AccentSoftAlpha = 0x29, OnAccent = C(0x14, 0x18, 0x1F),
        Scrim = Color.FromArgb(0x80, 0x00, 0x00, 0x00), ShadowColor = C(0x00, 0x00, 0x00),
        Shadow1Opacity = 0.40, Shadow2Opacity = 0.60,
        // 夜间实心填充 #4A6FA4：对白字 5.12:1、对抽屉面 3.07:1（#3F5C80 对抽屉面仅 2.29:1，不达标）
        AccentFill = C(0x4A, 0x6F, 0xA4), OnFill = C(0xFF, 0xFF, 0xFF),
        Card = C(0x25, 0x29, 0x31), Field = C(0x1B, 0x1E, 0x23), Track = C(0x34, 0x3B, 0x46),
        ScrollThumb = Color.FromArgb(0x85, 0xA0, 0xAA, 0xB8),
        Ok = C(0x86, 0xC9, 0xA2), OkSoftAlpha = 0x24,
        Warn = C(0xE0, 0xB3, 0x6A), WarnSoftAlpha = 0x24,
        Danger = C(0xE2, 0x8C, 0x7D), DangerSoftAlpha = 0x1F,
    };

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
        res["Ink.Scrim"] = new SolidColorBrush(theme.Scrim);
        res["Ink.AccentFill"] = theme.AccentFillBrush;
        res["Ink.OnFill"] = theme.OnFillBrush;
        res["Ink.Card"] = theme.CardBrush;
        res["Ink.Field"] = theme.FieldBrush;
        res["Ink.Track"] = theme.TrackBrush;
        res["Ink.Sb"] = theme.ScrollThumbBrush;
        res["Ink.Ok"] = theme.OkBrush;
        res["Ink.OkSoft"] = theme.OkSoftBrush;
        res["Ink.Warn"] = theme.WarnBrush;
        res["Ink.WarnSoft"] = theme.WarnSoftBrush;
        res["Ink.Danger"] = theme.DangerBrush;
        res["Ink.DangerSoft"] = theme.DangerSoftBrush;
        res["Ink.Shadow1"] = MakeShadow(theme, 5, 1, theme.Shadow1Opacity);
        res["Ink.Shadow2"] = MakeShadow(theme, 32, 12, theme.Shadow2Opacity);
    }

    private static DropShadowEffect MakeShadow(ReaderTheme theme, double blur, double depth, double opacity)
    {
        var effect = new DropShadowEffect
        {
            Color = theme.ShadowColor,
            BlurRadius = blur,
            ShadowDepth = depth,
            Direction = 270,
            Opacity = opacity,
            RenderingBias = RenderingBias.Performance,
        };
        effect.Freeze();   // 冻结后可在多控件间共享
        return effect;
    }

    private static Color C(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
}
