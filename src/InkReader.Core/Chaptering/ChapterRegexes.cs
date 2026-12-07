using System.Text.RegularExpressions;

namespace InkReader.Core.Chaptering;

/// <summary>章节标题识别正则集合。</summary>
public static class ChapterRegexes
{
    /// <summary>
    /// 默认章节模式：第X章/节/卷/回/集/部/篇、Chapter N、序章/楔子/尾声/后记/番外。
    /// 用户可在设置中替换为自定义模式。
    /// </summary>
    public const string DefaultPattern =
        @"^\s*(第[0-9一二三四五六七八九十百千万零两]{1,15}[章节卷回集部篇][^\n]{0,30}" +
        @"|Chapter\s+\d+.{0,30}" +
        @"|(序章|楔子|尾声|后记|番外)[^\n]{0,20})\s*$";

    public static Regex CreateDefault() => new(DefaultPattern,
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
}
