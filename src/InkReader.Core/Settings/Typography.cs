namespace InkReader.Core.Settings;

/// <summary>页眉对齐（规范 v2.2 §4.3 排版·页眉：居左 / 居中 / 居右）。</summary>
public enum HeadAlign
{
    /// <summary>居左（默认）。</summary>
    Left = 0,

    /// <summary>居中。</summary>
    Center,

    /// <summary>居右。</summary>
    Right,
}

/// <summary>页脚对齐（规范 v2.2 §4.3 排版·页脚：含「两侧分列」）。</summary>
public enum FootAlign
{
    /// <summary>两侧分列（默认：页码靠左、进度靠右）。</summary>
    Split = 0,

    /// <summary>居左。</summary>
    Left,

    /// <summary>居中。</summary>
    Center,

    /// <summary>居右。</summary>
    Right,
}

/// <summary>
/// 排版自定义面板的版面类设置（规范 v2.2 §4.3：对齐 / 边距 / 分隔线 / 字距 / 段距 / 字重）。
/// 内容模式、页眉脚字号与自定义模板在 <see cref="RunningHeadFoot"/>；字号、行距、
/// 段首缩进与正文字体沿用 reader.* 既有键。全部项即时作用于版心。
/// 持久化一律为字符串（数值用 InvariantCulture），缺失、未知、越界逐项回退默认。
/// </summary>
public sealed class Typography
{
    // ---- 取值范围（与原型控件 min/max/step 一致；12-10 边距改为窗口基准几何后放宽） ----

    /// <summary>页眉上边距 / 页脚下边距上限（px，距窗口边）。</summary>
    public const double BandEdgeMarginMax = 160;

    /// <summary>页眉下边距 / 页脚上边距上限（px，距分隔线）。</summary>
    public const double BandGapMarginMax = 64;

    /// <summary>分隔线左右间距上限（px，线两侧的最小留白）。</summary>
    public const double DividerGapMax = 400;

    /// <summary>分隔线长度百分比上限（%）。</summary>
    public const double DividerLenMax = 100;

    /// <summary>正文上下边距上限（px）。</summary>
    public const double BodyTbMarginMax = 64;

    /// <summary>正文左右边距上限（px，默认 202；窗口基准，窗口变宽时行长随之变宽）。</summary>
    public const double BodyLrMarginMax = 400;

    /// <summary>字间距上限（em）。</summary>
    public const double LetterSpacingMax = 0.30;

    /// <summary>段落间距上限（em）。</summary>
    public const double ParaSpacingMax = 2.0;

    /// <summary>字重档位（细 / 常规 / 适中 / 半粗）。</summary>
    public static readonly int[] WeightTiers = [300, 400, 500, 600];

    // ---- 存储键 ----

    public const string KeyHeadAlign = "page.headAlign";
    public const string KeyFootAlign = "page.footAlign";
    public const string KeyHeadMt = "page.headMt";
    public const string KeyHeadMb = "page.headMb";
    public const string KeyFootMt = "page.footMt";
    public const string KeyFootMb = "page.footMb";
    public const string KeyHeadDivider = "page.headDivider";
    public const string KeyHeadLen = "page.headLen";
    public const string KeyHeadMl = "page.headMl";
    public const string KeyHeadMr = "page.headMr";
    public const string KeyFootDivider = "page.footDivider";
    public const string KeyFootLen = "page.footLen";
    public const string KeyFootMl = "page.footMl";
    public const string KeyFootMr = "page.footMr";

    /// <summary>旧键：页眉页脚共用一条线（线长 = 窗口宽 − 左右边距）。只读，仅作迁移源。</summary>
    public const string LegacyKeyDivider = "page.divider";

    public const string LegacyKeyHfMl = "page.hfMl";
    public const string LegacyKeyHfMr = "page.hfMr";
    public const string KeyBodyMt = "typo.bodyMt";
    public const string KeyBodyMb = "typo.bodyMb";
    public const string KeyBodyMl = "typo.bodyMl";
    public const string KeyBodyMr = "typo.bodyMr";
    public const string KeyLetterSpacing = "reader.letter_spacing";
    public const string KeyParaSpacing = "reader.para_spacing";
    public const string KeyFontWeight = "reader.font_weight";

    /// <summary>全部存储键（加载 / 重置 / 持久化按此遍历）。</summary>
    public static readonly string[] StorageKeys =
    [
        KeyHeadAlign, KeyFootAlign, KeyHeadMt, KeyHeadMb, KeyFootMt, KeyFootMb,
        KeyHeadDivider, KeyHeadLen, KeyHeadMl, KeyHeadMr,
        KeyFootDivider, KeyFootLen, KeyFootMl, KeyFootMr,
        KeyBodyMt, KeyBodyMb, KeyBodyMl, KeyBodyMr,
        KeyLetterSpacing, KeyParaSpacing, KeyFontWeight,
    ];

    /// <summary>旧键（不再写回，只在加载时读一次做兼容；见 <see cref="FromStorage"/>）。</summary>
    public static readonly string[] LegacyKeys = [LegacyKeyDivider, LegacyKeyHfMl, LegacyKeyHfMr];

    // ---- 状态（字段初始值即默认快照，new Typography() == 恢复默认） ----

    /// <summary>页眉对齐（默认居左）。</summary>
    public HeadAlign HeadAlign { get; set; }

    /// <summary>页脚对齐（默认两侧分列）。</summary>
    public FootAlign FootAlign { get; set; }

    /// <summary>页眉上边距（px，文字距窗口顶；默认 58，沿用 5% 带子里原先的观感）。</summary>
    public double HeadMt { get; set; } = 58;

    /// <summary>页眉下边距（px，文字距分隔线；线隐藏时即距正文。默认 12）。</summary>
    public double HeadMb { get; set; } = 12;

    /// <summary>页脚上边距（px，文字距分隔线；线隐藏时即距正文。默认 12）。</summary>
    public double FootMt { get; set; } = 12;

    /// <summary>页脚下边距（px，文字距窗口底；默认 86，含原版心页边距 84）。</summary>
    public double FootMb { get; set; } = 86;

    /// <summary>
    /// 分隔线长度模型（规范 v2.2 §3.7）：线是独立元素，长度按**窗口宽 W** 计算、**恒水平居中**——
    /// <c>L = min(W × 长度%, W − 2 × max(左间距, 右间距))</c>，两侧实际空白 = (W − L) / 2。
    /// 居中在数学上要求两侧空白相等，所以左右间距取较大者生效（较小一侧被抬高），
    /// 间距是硬下限、百分比是期望长度；默认 100% + 202/202 ⇒ L = W − 404，与旧模型逐像素一致。
    /// 页眉线、页脚线各自一套显隐 / 长度 / 间距，默认取值相同。
    /// </summary>
    public bool HeadDivider { get; set; } = true;

    /// <summary>页眉分隔线长度（占窗口宽的百分比，默认 100）。</summary>
    public double HeadLen { get; set; } = 100;

    /// <summary>页眉分隔线左侧最小留白（px，默认 202）。</summary>
    public double HeadMl { get; set; } = 202;

    public double HeadMr { get; set; } = 202;

    /// <summary>页脚分隔线显隐（默认显示）。</summary>
    public bool FootDivider { get; set; } = true;

    /// <summary>页脚分隔线长度（占窗口宽的百分比，默认 100）。</summary>
    public double FootLen { get; set; } = 100;

    /// <summary>页脚分隔线左侧最小留白（px，默认 202）。</summary>
    public double FootMl { get; set; } = 202;

    public double FootMr { get; set; } = 202;

    /// <summary>
    /// 正文上边距（px，默认 10）：正文首行距页眉块下缘（有分隔线即距线）。
    /// 线隐藏时页眉文字→正文 = <see cref="HeadMb"/> + 本值，两者是相邻的两段留白，不会互相顶替。
    /// </summary>
    public double BodyMt { get; set; } = 10;

    /// <summary>正文下边距（px，默认 10）：正文末行距页脚块上缘（有分隔线即距线）。</summary>
    public double BodyMb { get; set; } = 10;

    /// <summary>
    /// 正文左边距（px，默认 202）：文字距阅读区左缘。行宽 = 阅读区宽 − 左右边距（上限 72em），
    /// 所以它和右边距一起直接决定行长，窗口拉宽/拉窄时行长跟着变。
    /// 默认 202 与分隔线左右默认同值：默认窗口下正文与发丝线两端对齐。
    /// </summary>
    public double BodyMl { get; set; } = 202;

    /// <summary>正文右边距（px，默认 202）。</summary>
    public double BodyMr { get; set; } = 202;

    /// <summary>字间距（em，默认 0）。</summary>
    public double LetterSpacing { get; set; }

    /// <summary>段落间距（em，默认 0.55，与 v1.2 基线一致）。</summary>
    public double ParaSpacing { get; set; } = 0.55;

    /// <summary>字重（OpenType 数值，默认 400）。</summary>
    public int FontWeight { get; set; } = 400;

    /// <summary>当前值 → 持久化行（字符串，InvariantCulture）。</summary>
    public IReadOnlyDictionary<string, string> ToStorage() => new Dictionary<string, string>
    {
        [KeyHeadAlign] = ToId(HeadAlign),
        [KeyFootAlign] = ToId(FootAlign),
        [KeyHeadMt] = Format(HeadMt),
        [KeyHeadMb] = Format(HeadMb),
        [KeyFootMt] = Format(FootMt),
        [KeyFootMb] = Format(FootMb),
        [KeyHeadDivider] = HeadDivider ? "1" : "0",
        [KeyHeadLen] = Format(HeadLen),
        [KeyHeadMl] = Format(HeadMl),
        [KeyHeadMr] = Format(HeadMr),
        [KeyFootDivider] = FootDivider ? "1" : "0",
        [KeyFootLen] = Format(FootLen),
        [KeyFootMl] = Format(FootMl),
        [KeyFootMr] = Format(FootMr),
        [KeyBodyMt] = Format(BodyMt),
        [KeyBodyMb] = Format(BodyMb),
        [KeyBodyMl] = Format(BodyMl),
        [KeyBodyMr] = Format(BodyMr),
        [KeyLetterSpacing] = Format(LetterSpacing),
        [KeyParaSpacing] = Format(ParaSpacing),
        [KeyFontWeight] = FontWeight.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// 从持久化行恢复：只认 <see cref="StorageKeys"/> 里的键，
    /// 缺失 / 未知 / 越界逐项回退默认，配置损坏不阻塞启动。
    /// </summary>
    public static Typography FromStorage(IEnumerable<KeyValuePair<string, string?>> rows)
    {
        var typo = new Typography();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        double? legacyMl = null, legacyMr = null;
        bool? legacyDivider = null;
        foreach (var (key, value) in rows)
        {
            if (value is null) continue;
            seen.Add(key);
            switch (key)
            {
                case KeyHeadAlign:
                    if (TryParseHeadAlign(value, out var ha)) typo.HeadAlign = ha;
                    break;
                case KeyFootAlign:
                    if (TryParseFootAlign(value, out var fa)) typo.FootAlign = fa;
                    break;
                case KeyHeadMt:
                    typo.HeadMt = ParseClamp(value, BandEdgeMarginMax, 58);
                    break;
                case KeyHeadMb:
                    typo.HeadMb = ParseClamp(value, BandGapMarginMax, 12);
                    break;
                case KeyFootMt:
                    typo.FootMt = ParseClamp(value, BandGapMarginMax, 12);
                    break;
                case KeyFootMb:
                    typo.FootMb = ParseClamp(value, BandEdgeMarginMax, 86);
                    break;
                case KeyHeadDivider:
                    typo.HeadDivider = IsOn(value);
                    break;
                case KeyHeadLen:
                    typo.HeadLen = ParseClamp(value, DividerLenMax, 100);
                    break;
                case KeyHeadMl:
                    typo.HeadMl = ParseClamp(value, DividerGapMax, 202);
                    break;
                case KeyHeadMr:
                    typo.HeadMr = ParseClamp(value, DividerGapMax, 202);
                    break;
                case KeyFootDivider:
                    typo.FootDivider = IsOn(value);
                    break;
                case KeyFootLen:
                    typo.FootLen = ParseClamp(value, DividerLenMax, 100);
                    break;
                case KeyFootMl:
                    typo.FootMl = ParseClamp(value, DividerGapMax, 202);
                    break;
                case KeyFootMr:
                    typo.FootMr = ParseClamp(value, DividerGapMax, 202);
                    break;
                case LegacyKeyDivider:
                    legacyDivider = IsOn(value);
                    break;
                case LegacyKeyHfMl:
                    legacyMl = ParseClamp(value, DividerGapMax, 202);
                    break;
                case LegacyKeyHfMr:
                    legacyMr = ParseClamp(value, DividerGapMax, 202);
                    break;
                case KeyBodyMt:
                    typo.BodyMt = ParseClamp(value, BodyTbMarginMax, 10);
                    break;
                case KeyBodyMb:
                    typo.BodyMb = ParseClamp(value, BodyTbMarginMax, 10);
                    break;
                case KeyBodyMl:
                    typo.BodyMl = ParseClamp(value, BodyLrMarginMax, 202);
                    break;
                case KeyBodyMr:
                    typo.BodyMr = ParseClamp(value, BodyLrMarginMax, 202);
                    break;
                case KeyLetterSpacing:
                    typo.LetterSpacing = ParseClamp(value, LetterSpacingMax, 0);
                    break;
                case KeyParaSpacing:
                    typo.ParaSpacing = ParseClamp(value, ParaSpacingMax, 0.55);
                    break;
                case KeyFontWeight:
                    typo.FontWeight = SnapWeight(value);
                    break;
            }
        }

        // 旧键（上下共用一套）只补「没写过新键」的那一侧：升级后与旧 UI 逐像素一致
        if (legacyMl is { } lml)
        {
            if (!seen.Contains(KeyHeadMl)) typo.HeadMl = lml;
            if (!seen.Contains(KeyFootMl)) typo.FootMl = lml;
        }
        if (legacyMr is { } lmr)
        {
            if (!seen.Contains(KeyHeadMr)) typo.HeadMr = lmr;
            if (!seen.Contains(KeyFootMr)) typo.FootMr = lmr;
        }
        if (legacyDivider is { } ldiv)
        {
            if (!seen.Contains(KeyHeadDivider)) typo.HeadDivider = ldiv;
            if (!seen.Contains(KeyFootDivider)) typo.FootDivider = ldiv;
        }
        return typo;
    }

    /// <summary>
    /// 分隔线长度（px，窗口基准）：<c>min(W × 长度%, W − 2 × max(左间距, 右间距))</c>。
    /// 线恒水平居中，所以两侧实际留白都是 (W − L) / 2——左右间距不等时取较大者生效。
    /// </summary>
    public static double DividerLength(double windowWidth, double lenPercent, double leftGap, double rightGap)
        => Math.Max(0, Math.Min(windowWidth * Math.Clamp(lenPercent, 0, DividerLenMax) / 100,
                                windowWidth - 2 * Math.Max(leftGap, rightGap)));

    /// <summary>对齐 → 存储 id。</summary>
    public static string ToId(HeadAlign align) => align switch
    {
        HeadAlign.Center => "center",
        HeadAlign.Right => "right",
        _ => "left",
    };

    /// <summary>对齐 → 存储 id。</summary>
    public static string ToId(FootAlign align) => align switch
    {
        FootAlign.Split => "split",
        FootAlign.Left => "left",
        FootAlign.Center => "center",
        _ => "right",
    };

    public static bool TryParseHeadAlign(string? id, out HeadAlign align)
    {
        switch (id?.Trim().ToLowerInvariant())
        {
            case "left":
            case "flex-start":
                align = HeadAlign.Left;
                return true;
            case "center":
                align = HeadAlign.Center;
                return true;
            case "right":
            case "flex-end":
                align = HeadAlign.Right;
                return true;
            default:
                align = HeadAlign.Left;
                return false;
        }
    }

    public static bool TryParseFootAlign(string? id, out FootAlign align)
    {
        switch (id?.Trim().ToLowerInvariant())
        {
            case "split":
            case "space-between":
                align = FootAlign.Split;
                return true;
            case "left":
            case "flex-start":
                align = FootAlign.Left;
                return true;
            case "center":
                align = FootAlign.Center;
                return true;
            case "right":
            case "flex-end":
                align = FootAlign.Right;
                return true;
            default:
                align = FootAlign.Split;
                return false;
        }
    }

    /// <summary>字重就近吸附到 300 / 400 / 500 / 600 四档，非法值回退 400。</summary>
    public static int SnapWeight(string? value)
    {
        if (!int.TryParse(value?.Trim(), out int w) || !int.IsPositive(w)) return 400;
        int best = 400, bestDist = int.MaxValue;
        foreach (int tier in WeightTiers)
        {
            int dist = Math.Abs(tier - w);
            if (dist < bestDist) { bestDist = dist; best = tier; }
        }
        return best;
    }

    private static bool IsOn(string value) => value.Trim() is "1" or "true" or "on";

    private static double ParseClamp(string value, double max, double fallback)
    {
        if (!double.TryParse(value.Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double v) ||
            !double.IsFinite(v)) return fallback;
        return Math.Clamp(v, 0, max);
    }

    private static string Format(double v)
        => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}
