namespace InkReader.Core.Cleanup;

/// <summary>规则作用对象：章节正文，或章节标题（仅显示用）。</summary>
public enum CleanupTarget
{
    Body,
    Title,
}

/// <summary>规则适用范围：全部书籍，还是仅当前这本书。</summary>
public enum CleanupScope
{
    Global,
    Book,
}

/// <summary>规则来源：内置、本书学习（候选水印）或用户自建。</summary>
public enum CleanupRuleKind
{
    Builtin,
    Learned,
    Custom,
}

/// <summary>规则形态，用于规则列表的 meta 文案（整行 / 行内 / 整段 / 后缀）。</summary>
public enum CleanupRuleShape
{
    Line,
    Inline,
    Paragraph,
    Suffix,
}

/// <summary>内置规则的确认状态：待确认 / 已确认 / 已暂不启用。</summary>
public enum CleanupConfirmState
{
    Pending,
    Confirmed,
    Skipped,
}

/// <summary>
/// 一条净化规则。内置规则来自 <see cref="BuiltinCleanupRules"/>，可编辑但不可删除；
/// 本书学习规则只对生成它的那本书生效；自建规则可选全部书籍或仅当前书。
/// </summary>
public sealed class CleanupRule
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public CleanupTarget Target { get; set; } = CleanupTarget.Body;
    public CleanupScope Scope { get; set; } = CleanupScope.Global;
    public CleanupRuleKind Kind { get; set; } = CleanupRuleKind.Custom;
    public string Pattern { get; set; } = string.Empty;
    public string Replacement { get; set; } = string.Empty;
    public bool Enabled { get; set; }

    /// <summary>适用范围为「仅当前书」的自建规则所绑定的书籍 id；0 表示未绑定（全部书籍）。</summary>
    public long BookId { get; set; }

    /// <summary>展示与分页使用的形态。</summary>
    public CleanupRuleShape Shape => CleanupRuleShapes.Of(this);

    /// <summary>是否为「重复段落折叠」内置规则（程序化折叠，不需要正则）。</summary>
    public bool IsDuplicateFolder
        => Kind == CleanupRuleKind.Builtin && Id == BuiltinCleanupRules.DuplicateId;

    /// <summary>是否为「作者话折叠」内置规则（正则用于识别，折叠为程序化处理）。</summary>
    public bool IsAuthorNoteFolder
        => Kind == CleanupRuleKind.Builtin && Id == BuiltinCleanupRules.AuthorNoteId;

    public CleanupRule Clone() => (CleanupRule)MemberwiseClone();
}

/// <summary>规则形态判定：内置按编号，本书学习固定整行，自建按作用对象与是否首尾锚定。</summary>
public static class CleanupRuleShapes
{
    public static CleanupRuleShape Of(CleanupRule rule)
    {
        if (rule.Target == CleanupTarget.Title) return CleanupRuleShape.Suffix;
        if (rule.Kind == CleanupRuleKind.Learned) return CleanupRuleShape.Line;
        if (rule.Kind == CleanupRuleKind.Builtin)
        {
            return rule.Id switch
            {
                BuiltinCleanupRules.InlineDomainId => CleanupRuleShape.Inline,
                BuiltinCleanupRules.PageBreakId => CleanupRuleShape.Inline,
                BuiltinCleanupRules.DuplicateId => CleanupRuleShape.Paragraph,
                BuiltinCleanupRules.AuthorNoteId => CleanupRuleShape.Paragraph,
                BuiltinCleanupRules.TitleSuffixId => CleanupRuleShape.Suffix,
                _ => CleanupRuleShape.Line,
            };
        }
        return IsWholeLineAnchored(rule.Pattern) ? CleanupRuleShape.Line : CleanupRuleShape.Inline;
    }

    /// <summary>自建正文规则：正则首尾都锚定整行时按整行删除 / 替换，否则在行内匹配。</summary>
    private static bool IsWholeLineAnchored(string pattern)
    {
        string p = (pattern ?? string.Empty).Trim();
        return p.Length >= 2 && p[0] == '^' && p[^1] == '$';
    }
}
