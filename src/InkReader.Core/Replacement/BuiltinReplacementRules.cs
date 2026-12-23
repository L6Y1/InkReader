namespace InkReader.Core.Replacement;

/// <summary>
/// 内置的 7 条替换净化规则（默认全部未确认、不生效）。名称、顺序与正则与设计规范一致；
/// 作者说 / 请假条 / 卷后语等非正文文本统一由「作者话折叠」规则的正则识别并折叠。
/// </summary>
public static class BuiltinReplacementRules
{
    public const string WatermarkId = "builtin.watermark";
    public const string NavigationId = "builtin.nav";
    public const string InlineDomainId = "builtin.inline-domain";
    public const string PageBreakId = "builtin.page-break";
    public const string DuplicateId = "builtin.duplicate";
    public const string AuthorNoteId = "builtin.author-note";
    public const string TitleSuffixId = "builtin.title-suffix";

    /// <summary>7 条内置规则的对外顺序（也是规则列表中的固定排序）。</summary>
    public static readonly IReadOnlyList<string> OrderedIds =
    [
        WatermarkId,
        NavigationId,
        InlineDomainId,
        PageBreakId,
        DuplicateId,
        AuthorNoteId,
        TitleSuffixId,
    ];

    public const int Count = 7;

    /// <summary>内置规则默认值的当前修订号；旧配置按此迁移（见 ReplacementProfiles.LoadGlobal）。</summary>
    public const int CurrentRevision = 4;

    /// <summary>
    /// 卷末 / 卷尾 / 卷后类非正文标题词表（作者话正则与引擎的尾注起始正则共用同一份）。
    /// </summary>
    public const string TailNoteTermsPattern =
        "月末总结|月初总结|月末小结|月度总结|季度总结|年度总结|年终总结|半年总结|卷末总结|本卷总结|第[0-9０-９零〇○一二两三四五六七八九十百千万亿两]+[卷部](?:总结|感言|小结|汇报)|卷尾总结|卷尾感言|卷后语|卷尾语|卷末语|卷后记|卷尾记|卷末记|卷后闲话|卷尾闲话|卷末闲话|卷后说明|卷尾说明|卷末说明|卷末感言|卷后总结|卷尾小记|卷末小记|写在卷末|写在卷尾|完本感言|完结感言|上架感言|新书感言|完本总结|完结总结|番外说明|完结说明|新书说明|更新说明|更新问题|关于更新|更新通知|单章说明|加更说明|月票总结|码字总结";

    /// <summary>
    /// 作者话识别正则（作用于归一化后的段落）：PS 不论大小写，覆盖作者说 / 求票 / 感谢 / 请假条 / 请假 /
    /// 卷后语 / 卷尾总结 / 完本感言等非正文文本。
    /// </summary>
    public const string DefaultAuthorNotePattern =
        @"(?i)^\s*(?:p\.?\s*s\.?(?=\s|[:：.．]|$)|作者有话说|作者的话|作者说|作者君有话说|求月票|求推荐票|求推荐|求订阅|求收藏|求打赏|求首订|求保底|感谢.*?(?:打赏|月票|推荐票|订阅)|请假条|请假申请|请假通知|(?:今天|明天|今日|明日)?请假(?:一天|两天|三天|几?更|一下|通知|说明)?(?:[，,。.！!～~…：:].*)?$|"
        + TailNoteTermsPattern + ")";

    /// <summary>修订 1 的作者话默认值，仅用于升级旧版保存的配置。</summary>
    public const string LegacyAuthorNotePattern =
        @"^\s*(?:PS|PS：|作者有话说|作者的话|求月票|求推荐票|求订阅|感谢.*打赏)";

    /// <summary>修订 2 的作者话默认值（大小写不敏感与常见前缀），仅用于升级旧版保存的配置。</summary>
    public const string Revision2AuthorNotePattern =
        @"(?i)^\s*(?:p\.?\s*s\.?(?=\s|[:：.．]|$)|作者有话说|作者的话|作者说|求月票|求推荐票|求推荐|求订阅|求收藏|求打赏|求首订|求保底|感谢.*?(?:打赏|月票|推荐票|订阅)|请假条|(?:今天|明天|今日|明日)?请假(?:一天|两天|三天|几?更|一下|通知|说明)?(?:[，,。.！!～~…：:].*)?$|卷尾总结|卷尾感言|完本感言|完结感言|上架感言|新书感言|完本总结|完结总结|更新说明|更新问题|关于更新|更新通知|单章说明|加更说明|月票总结|码字总结|番外说明|完结说明|新书说明)";

    /// <summary>修订 3 的作者话默认值（加入月末总结 / 第X卷总结等），仅用于升级旧版保存的配置。</summary>
    public const string Revision3AuthorNotePattern =
        @"(?i)^\s*(?:p\.?\s*s\.?(?=\s|[:：.．]|$)|作者有话说|作者的话|作者说|求月票|求推荐票|求推荐|求订阅|求收藏|求打赏|求首订|求保底|感谢.*?(?:打赏|月票|推荐票|订阅)|请假条|(?:今天|明天|今日|明日)?请假(?:一天|两天|三天|几?更|一下|通知|说明)?(?:[，,。.！!～~…：:].*)?$|月末总结|月初总结|月末小结|月度总结|季度总结|年度总结|年终总结|半年总结|卷末总结|本卷总结|第[0-9０-９零〇○一二两三四五六七八九十百千万亿两]+[卷部](?:总结|感言|小结|汇报)|卷尾总结|卷尾感言|完本感言|完结感言|上架感言|新书感言|完本总结|完结总结|更新说明|更新问题|关于更新|更新通知|单章说明|加更说明|月票总结|码字总结|番外说明|完结说明|新书说明)";

    /// <summary>内置规则确认卡上的单行说明。</summary>
    public static string Describe(string id) => id switch
    {
        WatermarkId => "整行删除含域名、站点名或「请记住本站」等水印的行",
        NavigationId => "整行删除「上一章 / 目录 / 下一章 / 加入书签」等导航行",
        InlineDomainId => "删除句子中的括号站名或域名，接回前后文",
        PageBreakId => "删除「本章未完，点击下一页继续阅读」等翻页残句",
        DuplicateId => "连续重复且达到最小长度的段落只保留一份",
        AuthorNoteId => "把作者说、PS、请假条、卷后语、卷尾总结等非正文文本折叠为一行，点按可展开",
        TitleSuffixId => "清除标题里的求月票、二合一、第 N 更等后缀",
        _ => string.Empty,
    };

    /// <summary>生成 7 条内置规则的初始实例（停用状态，等待用户确认）。</summary>
    public static List<ReplacementRule> CreateDefaults()
    {
        var list = new List<ReplacementRule>(Count);
        foreach (string id in OrderedIds) list.Add(CreateDefault(id));
        return list;
    }

    public static ReplacementRule CreateDefault(string id)
    {
        var rule = new ReplacementRule
        {
            Id = id,
            Kind = ReplacementRuleKind.Builtin,
            Enabled = false,
        };
        switch (id)
        {
            case WatermarkId:
                rule.Name = "站点水印 / 广告整行";
                rule.Target = ReplacementTarget.Body;
                rule.Pattern = @"^[^\n]{0,40}(?:笔趣阁|请记住本站|一秒记住|www\.|https?://|[a-z0-9-]+\.(?:com|cc|net))[^\n]{0,40}$";
                rule.Replacement = "";
                break;
            case NavigationId:
                rule.Name = "站点导航行";
                rule.Target = ReplacementTarget.Body;
                rule.Pattern = @"^\s*(?:上一章|下一章|返回目录|加入书签)(?:\s*(?:上一章|下一章|返回目录|加入书签))*\s*$";
                rule.Replacement = "";
                break;
            case InlineDomainId:
                rule.Name = "行内域名 / 站名注入";
                rule.Target = ReplacementTarget.Body;
                rule.Pattern = @"[【\[（(]\s*(?:(?:https?://)?(?:www\.)?[a-z0-9-]+\.(?:com|cc|net|la|vip|top|xyz)|笔趣[^】\]）)]{0,8})\s*[】\]）)]";
                rule.Replacement = "";
                break;
            case PageBreakId:
                rule.Name = "翻页残句";
                rule.Target = ReplacementTarget.Body;
                rule.Pattern = @"[（(]?本章未完[，,]?\s*点击下一页继续阅读[）)]?";
                rule.Replacement = "";
                break;
            case DuplicateId:
                rule.Name = "重复段落折叠";
                rule.Target = ReplacementTarget.Body;
                rule.Pattern = "";
                rule.Replacement = "";
                break;
            case AuthorNoteId:
                rule.Name = "作者话折叠";
                rule.Target = ReplacementTarget.Body;
                rule.Pattern = DefaultAuthorNotePattern;
                rule.Replacement = "";
                break;
            case TitleSuffixId:
                rule.Name = "标题求票与更新后缀";
                rule.Target = ReplacementTarget.Title;
                rule.Pattern = @"[（(【\[]\s*(?:求月票|求订阅|二合一|第?\d+更)[^）)】\]]{0,8}[）)】\]]\s*$";
                rule.Replacement = "";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(id), id, "未知的内置规则编号");
        }
        return rule;
    }

    public static bool IsBuiltinId(string? id)
        => id is not null && OrderedIds.Contains(id, StringComparer.Ordinal);
}
