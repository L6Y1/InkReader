using System.Text.RegularExpressions;
using InkReader.Core.Chaptering;
using InkReader.Core.Rules;

namespace InkReader.Core.Toc;

/// <summary>目录规则类型：章节条目，或卷 / 部分组头。</summary>
public enum TocRuleKind
{
    Chapter,
    Volume,
}

/// <summary>内置目录规则的防误判保护（不落盘，按内置规则 id 关联）。自建规则不做额外过滤。</summary>
public enum TocRuleGuard
{
    None,
    /// <summary>标题尾部像正文叙述句时不切章（如「尾声里，她跌坐在许七安怀里。」）。</summary>
    ChapterSentence,
    /// <summary>卷头是正文叙述句、卷尾标记或总结 / 感言类标题时不建卷分组。</summary>
    VolumeSentence,
}

/// <summary>
/// 一条目录规则：判断一行（去首尾空白与两侧装饰符、40 字以内）是否为章节 / 卷标题，并给出显示标题。
/// 规则归属（全局 / 本书）由所在配置决定，规则对象本身不保存范围。
/// </summary>
public sealed class TocRule
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public TocRuleKind Kind { get; set; } = TocRuleKind.Chapter;

    /// <summary>整行正则；引擎自动整行锚定（\A(?:…)\z）。</summary>
    public string Pattern { get; set; } = string.Empty;

    /// <summary>标题模板：空表示使用整行原文；支持 $1 / ${name} 捕获组引用，结果去首尾空白。</summary>
    public string TitleTemplate { get; set; } = string.Empty;

    public bool Enabled { get; set; }
    public RuleOrigin Origin { get; set; } = RuleOrigin.Custom;

    public TocRule Clone() => (TocRule)MemberwiseClone();
}

/// <summary>单行匹配结果：规则 id、类型、显示标题、编号 / 单位与同行卷前缀信息。</summary>
public readonly record struct TocMatchResult(
    string RuleId,
    TocRuleKind Kind,
    string Title,
    ChapterUnit? Unit = null,
    int? Number = null,
    string? VolumeTitle = null,
    ChapterUnit? VolumeUnit = null,
    int? VolumeNumber = null)
{
    public ChapterHeadingInfo ToHeading() => Kind == TocRuleKind.Volume
        ? new ChapterHeadingInfo(true, Unit, Number, Title)
        : new ChapterHeadingInfo(false, Unit, Number, Title, VolumeTitle, VolumeUnit, VolumeNumber);
}

/// <summary>
/// 目录规则的内置语义助手：去两侧装饰符与叙述句 / 卷尾标记判定（原 ChapterHeadingParser 的语义迁到这里）。
/// </summary>
public static class TocRuleGuards
{
    /// <summary>
    /// 去掉标题两侧的装饰符并去首尾空白（如「===第一章 标题===」「***第十章***」「## 第二十章 ##」）。
    /// 只处理成对出现在两侧、或单侧连续两个及以上的装饰符，避免把「- 第一章」这类正文列表符号当成装饰。
    /// </summary>
    public static string StripDecoration(string line)
    {
        string t = (line ?? string.Empty).Trim();
        int start = 0;
        int end = t.Length;
        while (start < end && IsDecorationChar(t[start])) start++;
        while (end > start && IsDecorationChar(t[end - 1])) end--;
        if (start == 0 && end == t.Length) return t;
        if (start == end) return t; // 整行都是装饰符
        bool bothSides = start > 0 && end < t.Length;
        if (!bothSides && start < 2 && t.Length - end < 2) return t;
        return t[start..end].Trim();
    }

    private static bool IsDecorationChar(char c) => c is '=' or '*' or '#' or '~' or '_' or '-' or '－' or '—' or '─';

    /// <summary>内置规则的防误判判定：按捕获组之后的尾部文本判断，不通过则拒绝该行。</summary>
    public static bool Accept(TocRuleGuard guard, string text, Match match)
    {
        switch (guard)
        {
            case TocRuleGuard.ChapterSentence:
            {
                string? tail = TailAfter(text, match, "unit", "kw");
                return tail is null || !LooksLikeSentence(tail);
            }
            case TocRuleGuard.VolumeSentence:
            {
                string? tail = TailAfter(text, match, "unit");
                return tail is null || !LooksLikeVolumeSentence(tail);
            }
            default:
                return true;
        }
    }

    /// <summary>取第一个成功捕获组之后的原文尾部；没有任何指定组时返回 null（不做判定）。</summary>
    private static string? TailAfter(string text, Match match, params string[] groupNames)
    {
        foreach (string name in groupNames)
        {
            var group = match.Groups[name];
            if (!group.Success) continue;
            int end = group.Index + group.Length;
            return end <= text.Length ? text[end..] : string.Empty;
        }
        return null;
    }

    /// <summary>标题尾部像是正文句子：含句号且尾部较长（或带句内标点）。短标题保留原文（如「神念附灵。」）。</summary>
    private static bool LooksLikeSentence(string tail)
    {
        if (tail.IndexOf('。') < 0) return false;
        string t = tail.TrimEnd();
        if (t.Length > 8) return true;
        return t.Contains('，') || t.Contains('；') || t.Contains('：');
    }

    /// <summary>
    /// 卷 / 部行实为正文叙述句或卷尾作者话：以「是」起句、以句末标点收尾，
    /// 或卷后缀为「总结 / 感言 / 小结 / 汇报 / 后记」（如「第二卷总结」）时不算卷头。
    /// </summary>
    private static bool LooksLikeVolumeSentence(string tail)
    {
        string t = tail.Trim();
        if (t.Length == 0) return false;
        if (LooksLikeSentence(tail)) return true;
        if (t[0] == '是') return true;
        if (IsVolumeEndMarker(t)) return true;
        if (t.StartsWith("总结", StringComparison.Ordinal)
            || t.StartsWith("感言", StringComparison.Ordinal)
            || t.StartsWith("小结", StringComparison.Ordinal)
            || t.StartsWith("汇报", StringComparison.Ordinal)
            || t.StartsWith("后记", StringComparison.Ordinal))
            return true;
        return t[^1] is '。' or '！' or '!' or '？' or '?';
    }

    /// <summary>
    /// 卷尾标记行（如「第X部完）」「第X部完结」「第X卷 结束」）：卷后缀本身只是「完 / 完结 / 结束 / 终」，
    /// 不是卷名，不能建卷分组。带括号的卷名（「第一卷（完）」「第二卷(完)」）仍算卷头。
    /// </summary>
    private static bool IsVolumeEndMarker(string t)
    {
        if (t[0] is not ('完' or '终' or '结'))
            return false;
        string s = t.TrimEnd('）', ')', '】', ']', '》', '」', '。', '.', '！', '!', '…', '~', '～', ' ', '\u3000');
        return s is "完" or "完结" or "结束" or "终" or "终了" or "完本";
    }
}
