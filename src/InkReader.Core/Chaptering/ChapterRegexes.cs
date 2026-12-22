using System.Text.RegularExpressions;

namespace InkReader.Core.Chaptering;

/// <summary>
/// 章节标题识别的正则集合：编号标题（章 / 回 / 节 / 话 / 篇 / 集 / 卷 / 部）、
/// 英文 Chapter N、无编号条目（楔子 / 序章 / 番外 / 请假条 / 完本感言 等）。
/// </summary>
public static class ChapterRegexes
{
    private const RegexOptions Options =
        RegexOptions.Compiled | RegexOptions.CultureInvariant;
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

    // 阿拉伯数字（半角 / 全角）、中文小写与大写、〇 / 两 / 廿 / 卅；允许 . 与 - 以便把解析失败的编号也认作标题
    private const string Numeral = @"[0-9０-９零〇○一二两三四五六七八九十百千万亿億壹贰叁肆伍陆柒捌玖拾佰仟廿卅.\-－]{1,15}";

    /// <summary>第X章 / 回 / 节 / 话 / 篇 / 集 / 卷 / 部（带可选标题后缀）。</summary>
    public static readonly Regex Numbered = new(
        $@"^第(?<num>{Numeral})(?<unit>[章回节话篇集卷部])[^\n]{{0,30}}$",
        Options, Timeout);

    /// <summary>
    /// 卷前缀之后内嵌的章节标记：第（可省略）Y 章 / 回 / 节 / 话 / 篇 / 集。
    /// 用于「第五卷名震一方第六百四十八章至木灵婴」「第十卷魔界之战一千八百零五章一抓,一拳,一掌」这类同行含卷与章的标题。
    /// </summary>
    public static readonly Regex EmbeddedChapter = new(
        $@"第?(?<num>{Numeral})(?<unit>[章回节话篇集])",
        Options, Timeout);

    /// <summary>Chapter N（英文，可选标题后缀）。</summary>
    public static readonly Regex EnglishChapter = new(
        @"^(?:Chapter|CHAPTER|chapter)\s+(?<num>\d+)[^\n]{0,30}$",
        Options, Timeout);

    /// <summary>无编号条目：楔子 / 序章 / 番外 / 请假条 / 完本感言 等。编号为 null，只按位置排序。</summary>
    public static readonly Regex Special = new(
        @"^(?<kw>序章|序言|楔子|引子|尾声|后记|番外|请假条|完本感言|上架感言|终章|前传|外传|附录)[^\n]{0,20}$",
        Options, Timeout);
}
