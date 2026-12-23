using InkReader.Core.Rules;

namespace InkReader.Core.Replacement;

/// <summary>规则作用对象：章节正文，或章节标题（仅显示用）。</summary>
public enum ReplacementTarget
{
    Body,
    Title,
}

/// <summary>规则来源：内置、本书学习（候选水印）或用户自建。</summary>
public enum ReplacementRuleKind
{
    Builtin,
    Learned,
    Custom,
}

/// <summary>规则形态，用于规则列表的 meta 文案（整行 / 行内 / 整段 / 后缀）。</summary>
public enum ReplacementRuleShape
{
    Line,
    Inline,
    Paragraph,
    Suffix,
}

/// <summary>内置规则的确认状态：待确认 / 已确认 / 已暂不启用。</summary>
public enum ReplacementConfirmState
{
    Pending,
    Confirmed,
    Skipped,
}

/// <summary>
/// 一条替换净化规则。内置规则来自 <see cref="BuiltinReplacementRules"/>，可编辑但不可删除；
/// 规则属于全局还是本书由所在配置决定（全局配置 / 本书配置），规则对象本身不保存范围。
/// </summary>
public sealed class ReplacementRule
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public ReplacementTarget Target { get; set; } = ReplacementTarget.Body;
    public ReplacementRuleKind Kind { get; set; } = ReplacementRuleKind.Custom;
    public string Pattern { get; set; } = string.Empty;
    public string Replacement { get; set; } = string.Empty;
    public bool Enabled { get; set; }

    /// <summary>展示与分页使用的形态。</summary>
    public ReplacementRuleShape Shape => ReplacementRuleShapes.Of(this);

    /// <summary>是否为「重复段落折叠」内置规则（程序化折叠，不需要正则）。</summary>
    public bool IsDuplicateFolder
        => Kind == ReplacementRuleKind.Builtin && Id == BuiltinReplacementRules.DuplicateId;

    /// <summary>是否为「作者话折叠」内置规则（正则用于识别，折叠为程序化处理）。</summary>
    public bool IsAuthorNoteFolder
        => Kind == ReplacementRuleKind.Builtin && Id == BuiltinReplacementRules.AuthorNoteId;

    public ReplacementRule Clone() => (ReplacementRule)MemberwiseClone();
}

/// <summary>规则形态判定：内置按编号，本书学习固定整行，自建按作用对象与是否首尾锚定。</summary>
public static class ReplacementRuleShapes
{
    public static ReplacementRuleShape Of(ReplacementRule rule)
    {
        if (rule.Target == ReplacementTarget.Title) return ReplacementRuleShape.Suffix;
        if (rule.Kind == ReplacementRuleKind.Learned) return ReplacementRuleShape.Line;
        if (rule.Kind == ReplacementRuleKind.Builtin)
        {
            return rule.Id switch
            {
                BuiltinReplacementRules.InlineDomainId => ReplacementRuleShape.Inline,
                BuiltinReplacementRules.PageBreakId => ReplacementRuleShape.Inline,
                BuiltinReplacementRules.DuplicateId => ReplacementRuleShape.Paragraph,
                BuiltinReplacementRules.AuthorNoteId => ReplacementRuleShape.Paragraph,
                BuiltinReplacementRules.TitleSuffixId => ReplacementRuleShape.Suffix,
                _ => ReplacementRuleShape.Line,
            };
        }
        return IsWholeLineAnchored(rule.Pattern) ? ReplacementRuleShape.Line : ReplacementRuleShape.Inline;
    }

    /// <summary>自建正文规则：正则首尾都锚定整行时按整行删除 / 替换，否则在行内匹配。</summary>
    private static bool IsWholeLineAnchored(string pattern)
    {
        string p = (pattern ?? string.Empty).Trim();
        return p.Length >= 2 && p[0] == '^' && p[^1] == '$';
    }
}
