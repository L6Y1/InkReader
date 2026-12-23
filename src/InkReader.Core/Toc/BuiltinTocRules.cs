using InkReader.Core.Rules;

namespace InkReader.Core.Toc;

/// <summary>
/// 内置目录规则库（5 条，默认全部启用）：正则 + 捕获组 + 标题模板，复现原有全部章节 / 卷识别能力。
/// 顺序固定为：中文章节 → 同行卷章 → 中文卷部 → 英文章节 → 特殊条目。
/// </summary>
public static class BuiltinTocRules
{
    public const string ChineseChapterId = "toc.chapter.cn";
    public const string VolumeLineChapterId = "toc.chapter.volume-line";
    public const string ChineseVolumeId = "toc.volume.cn";
    public const string EnglishChapterId = "toc.chapter.en";
    public const string SpecialChapterId = "toc.chapter.special";

    public static readonly IReadOnlyList<string> OrderedIds =
    [
        ChineseChapterId,
        VolumeLineChapterId,
        ChineseVolumeId,
        EnglishChapterId,
        SpecialChapterId,
    ];

    public const int Count = 5;

    /// <summary>内置默认值的当前修订号；旧配置可按此迁移（见 TocProfiles.LoadGlobal）。</summary>
    public const int CurrentRevision = 1;

    /// <summary>
    /// 数字字符类：阿拉伯数字（半角 / 全角）、中文小写与大写、〇 / 两 / 廿 / 卅；允许 . 与 - 以便把解析失败的编号也认作标题。
    /// </summary>
    public const string Numeral = @"[0-9０-９零〇○一二两三四五六七八九十百千万亿億壹贰叁肆伍陆柒捌玖拾佰仟廿卅.\-－]{1,15}";

    /// <summary>内置规则确认 / 说明文案（列表与编辑器提示使用）。</summary>
    public static string Describe(string id) => id switch
    {
        ChineseChapterId => "识别「第X章 / 回 / 节 / 话 / 篇 / 集」，章号与章名统一一个空格",
        VolumeLineChapterId => "识别卷前缀与章标题写在同一行（如「第五卷名震一方第六百四十八章…」）",
        ChineseVolumeId => "识别「第X卷 / 部」卷头，作为目录分组",
        EnglishChapterId => "识别「Chapter N」英文章节标题",
        SpecialChapterId => "识别楔子 / 序章 / 番外 / 尾声 / 后记等无编号条目",
        _ => string.Empty,
    };

    /// <summary>生成 5 条内置目录规则的初始实例（全部启用）。</summary>
    public static List<TocRule> CreateDefaults()
    {
        var list = new List<TocRule>(Count);
        foreach (string id in OrderedIds) list.Add(CreateDefault(id));
        return list;
    }

    public static TocRule CreateDefault(string id)
    {
        var rule = new TocRule
        {
            Id = id,
            Kind = TocRuleKind.Chapter,
            Origin = RuleOrigin.Builtin,
            Enabled = true,
            TitleTemplate = string.Empty,
        };
        switch (id)
        {
            case ChineseChapterId:
                rule.Name = "中文章节";
                rule.Pattern =
                    $@"^第(?<num>{Numeral})(?<unit>[章回节话篇集])\s*(?<title>.*?)\s*$";
                rule.TitleTemplate = "第${num}${unit} ${title}";
                break;
            case VolumeLineChapterId:
                rule.Name = "同行卷章";
                rule.Pattern =
                    $@"^(?<volume>第(?<vol_num>{Numeral})(?<vol_unit>[卷部])[^\n]*?)(?<lead>第?)(?<num>{Numeral})(?<unit>[章回节话篇集])\s*(?<title>.*?)\s*$";
                rule.TitleTemplate = "${lead}${num}${unit} ${title}";
                break;
            case ChineseVolumeId:
                rule.Name = "中文卷部";
                rule.Kind = TocRuleKind.Volume;
                rule.Pattern = $@"^第(?<num>{Numeral})(?<unit>[卷部])[^\n]{{0,30}}$";
                break;
            case EnglishChapterId:
                rule.Name = "英文章节";
                rule.Pattern = @"^(?<lead>(?:Chapter|CHAPTER|chapter)\s+)(?<num>\d+)\s*(?<title>.*?)\s*$";
                rule.TitleTemplate = "${lead}${num} ${title}";
                break;
            case SpecialChapterId:
                rule.Name = "特殊条目";
                // 请假条 / 完本感言 / 上架感言 属于非正文文本，由替换净化的「作者话折叠」识别
                rule.Pattern = @"^(?<kw>序章|序言|楔子|引子|尾声|后记|番外|终章|前传|外传|附录)[^\n]{0,20}$";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(id), id, "未知的内置目录规则编号");
        }
        return rule;
    }

    public static bool IsBuiltinId(string? id)
        => id is not null && OrderedIds.Contains(id, StringComparer.Ordinal);

    /// <summary>内置规则的防误判保护；自建规则返回 None。</summary>
    public static TocRuleGuard GuardOf(TocRule rule)
    {
        if (rule.Origin != RuleOrigin.Builtin) return TocRuleGuard.None;
        return rule.Id switch
        {
            ChineseChapterId => TocRuleGuard.ChapterSentence,
            VolumeLineChapterId => TocRuleGuard.None,
            ChineseVolumeId => TocRuleGuard.VolumeSentence,
            EnglishChapterId => TocRuleGuard.None,
            SpecialChapterId => TocRuleGuard.ChapterSentence,
            _ => TocRuleGuard.None,
        };
    }
}
