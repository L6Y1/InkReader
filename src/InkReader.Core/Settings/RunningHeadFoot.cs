namespace InkReader.Core.Settings;

/// <summary>页眉内容模式（对应 UI 规范 v2 §3.7）。</summary>
public enum RunningHeadMode
{
    /// <summary>当前章节名（默认）。</summary>
    Chapter = 0,

    /// <summary>书名 · 章节名。</summary>
    BookAndChapter,

    /// <summary>隐藏页眉。</summary>
    Hidden,
}

/// <summary>页脚内容模式（对应 UI 规范 v2 §3.7）。</summary>
public enum RunningFootMode
{
    /// <summary>本章页码 + 全书进度（默认）。</summary>
    PageAndProgress = 0,

    /// <summary>仅本章页码。</summary>
    PageOnly,

    /// <summary>仅全书进度。</summary>
    ProgressOnly,

    /// <summary>隐藏页脚。</summary>
    Hidden,
}

/// <summary>
/// 阅读页页眉页脚（running head / foot）设置。
/// 以 id 字符串持久化（page.header / page.footer / page.hfFontSize），
/// 缺失、未知或越界的值逐项回退默认，配置损坏不阻塞启动。
/// </summary>
public sealed class RunningHeadFoot
{
    /// <summary>页眉页脚字号下限（规范 §3.7：10–12px）。</summary>
    public const double MinFontSize = 10;

    /// <summary>页眉页脚字号上限。</summary>
    public const double MaxFontSize = 12;

    /// <summary>默认字号（明显小于正文）。</summary>
    public const double DefaultFontSize = 11;

    /// <summary>默认：页眉显示章节名、页脚显示「本章页码 + 全书进度」、字号 11px。</summary>
    public static RunningHeadFoot Default { get; } =
        new(RunningHeadMode.Chapter, RunningFootMode.PageAndProgress, DefaultFontSize);

    private RunningHeadFoot(RunningHeadMode head, RunningFootMode foot, double fontSize)
    {
        Head = head;
        Foot = foot;
        FontSize = fontSize;
    }

    public RunningHeadMode Head { get; }

    public RunningFootMode Foot { get; }

    public double FontSize { get; }

    /// <summary>页眉是否绘制（隐藏时仍占 5% 竖向占比，正文高度不变）。</summary>
    public bool HeadVisible => Head != RunningHeadMode.Hidden;

    /// <summary>页脚是否绘制。</summary>
    public bool FootVisible => Foot != RunningFootMode.Hidden;

    /// <summary>页脚是否显示本章页码。</summary>
    public bool FootShowsPage => Foot is RunningFootMode.PageAndProgress or RunningFootMode.PageOnly;

    /// <summary>页脚是否显示全书进度。</summary>
    public bool FootShowsProgress => Foot is RunningFootMode.PageAndProgress or RunningFootMode.ProgressOnly;

    public RunningHeadFoot WithHead(RunningHeadMode mode) => new(mode, Foot, FontSize);

    public RunningHeadFoot WithFoot(RunningFootMode mode) => new(Head, mode, FontSize);

    public RunningHeadFoot WithFontSize(double size) => new(Head, Foot, SnapFontSize(size));

    /// <summary>
    /// 从持久化结果恢复：未知 id 与非法字号逐项回退默认值，
    /// 字号统一吸附到 10 / 11 / 12 三档（与设置面板一致，避免界面选中态与实际字号不符）。
    /// </summary>
    public static RunningHeadFoot FromStorage(string? head, string? foot, double? fontSize)
        => new(
            TryParseHead(head, out var h) ? h : Default.Head,
            TryParseFoot(foot, out var f) ? f : Default.Foot,
            fontSize is { } size && double.IsFinite(size) ? SnapFontSize(size) : Default.FontSize);

    /// <summary>把字号夹到 [10, 12] 并吸附到整数档。</summary>
    public static double SnapFontSize(double size)
    {
        if (!double.IsFinite(size)) return DefaultFontSize;
        double rounded = Math.Round(size, MidpointRounding.AwayFromZero);
        return Math.Clamp(rounded, MinFontSize, MaxFontSize);
    }

    /// <summary>页眉模式 → 存储 id。</summary>
    public static string ToId(RunningHeadMode mode) => mode switch
    {
        RunningHeadMode.Chapter => "chapter",
        RunningHeadMode.BookAndChapter => "bookchapter",
        _ => "none",
    };

    /// <summary>页脚模式 → 存储 id。</summary>
    public static string ToId(RunningFootMode mode) => mode switch
    {
        RunningFootMode.PageAndProgress => "full",
        RunningFootMode.PageOnly => "page",
        RunningFootMode.ProgressOnly => "progress",
        _ => "none",
    };

    /// <summary>存储 id → 页眉模式（大小写不敏感；未知值返回 false）。</summary>
    public static bool TryParseHead(string? id, out RunningHeadMode mode)
    {
        switch (id?.Trim().ToLowerInvariant())
        {
            case "chapter":
                mode = RunningHeadMode.Chapter;
                return true;
            case "bookchapter":
            case "book-chapter":
                mode = RunningHeadMode.BookAndChapter;
                return true;
            case "none":
            case "hidden":
                mode = RunningHeadMode.Hidden;
                return true;
            default:
                mode = Default.Head;
                return false;
        }
    }

    /// <summary>存储 id → 页脚模式（大小写不敏感；未知值返回 false）。</summary>
    public static bool TryParseFoot(string? id, out RunningFootMode mode)
    {
        switch (id?.Trim().ToLowerInvariant())
        {
            case "full":
                mode = RunningFootMode.PageAndProgress;
                return true;
            case "page":
                mode = RunningFootMode.PageOnly;
                return true;
            case "progress":
                mode = RunningFootMode.ProgressOnly;
                return true;
            case "none":
            case "hidden":
                mode = RunningFootMode.Hidden;
                return true;
            default:
                mode = Default.Foot;
                return false;
        }
    }
}
