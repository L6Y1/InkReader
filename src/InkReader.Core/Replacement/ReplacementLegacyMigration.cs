using System.Text.Json;
using System.Text.Json.Serialization;

namespace InkReader.Core.Replacement;

/// <summary>
/// 旧版「正文净化」配置（cleanup.global / cleanup.book.{bookId}）到替换净化新配置的一次性迁移。
/// 旧版把「仅当前书」的自建规则与全局规则混存在全局配置里（带 Scope / BookId），
/// 迁移时把它们拆到对应书籍的本书配置；旧键不被删除，之后不再读取。
/// </summary>
public static class ReplacementLegacyMigration
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed class LegacyRuleDto
    {
        public string Id { get; set; } = string.Empty;
        public string? Name { get; set; }
        public string? Target { get; set; }
        public string? Scope { get; set; }
        public string? Kind { get; set; }
        public string? Pattern { get; set; }
        public string? Replacement { get; set; }
        public bool Enabled { get; set; }
        public long BookId { get; set; }

        // 旧枚举以字符串保存（JsonStringEnumConverter）；未知值按默认处理
        public ReplacementTarget TargetEnum =>
            string.Equals(Target, nameof(ReplacementTarget.Title), StringComparison.OrdinalIgnoreCase)
                ? ReplacementTarget.Title : ReplacementTarget.Body;
    }

    private sealed class LegacyGlobalDto
    {
        public string? Confirmation { get; set; }
        public bool MasterEnabled { get; set; }
        public int BuiltinRevision { get; set; }
        public List<LegacyRuleDto>? Rules { get; set; }
    }

    private sealed class LegacyBookDto
    {
        public List<LegacyRuleDto>? Rules { get; set; }
        public List<string>? Ignored { get; set; }
    }

    /// <summary>
    /// 读取旧版 cleanup.global：返回新的全局配置；旧版中 Scope=Book 且 BookId&gt;0 的自建规则
    /// 通过 <paramref name="bookCustomRules"/> 按书籍 id 交给对应本书配置迁移。
    /// </summary>
    public static ReplacementGlobalProfile LoadGlobal(string? legacyJson,
        out Dictionary<long, List<ReplacementRule>> bookCustomRules)
    {
        bookCustomRules = [];
        if (string.IsNullOrWhiteSpace(legacyJson)) return ReplacementProfiles.CreateDefaultGlobal();

        LegacyGlobalDto? dto;
        try { dto = JsonSerializer.Deserialize<LegacyGlobalDto>(legacyJson, JsonOptions); }
        catch (JsonException) { dto = null; }
        if (dto is null) return ReplacementProfiles.CreateDefaultGlobal();

        var profile = ReplacementProfiles.CreateDefaultGlobal();
        profile.Confirmation = Enum.TryParse<ReplacementConfirmState>(dto.Confirmation, ignoreCase: true, out var state)
            ? state : ReplacementConfirmState.Pending;
        profile.MasterEnabled = dto.MasterEnabled;

        var stored = dto.Rules ?? [];
        var storedById = new Dictionary<string, LegacyRuleDto>(StringComparer.Ordinal);
        foreach (var rule in stored)
        {
            if (!string.IsNullOrEmpty(rule.Id)) storedById[rule.Id] = rule;
        }

        // 内置 7 条：保留旧开关与可编辑字段；旧默认作者话正则按修订号升级
        var builtins = new List<ReplacementRule>(BuiltinReplacementRules.Count);
        foreach (string id in BuiltinReplacementRules.OrderedIds)
        {
            var rule = BuiltinReplacementRules.CreateDefault(id);
            if (storedById.TryGetValue(id, out var saved))
            {
                if (!string.IsNullOrWhiteSpace(saved.Name)) rule.Name = saved.Name;
                rule.Pattern = saved.Pattern ?? rule.Pattern;
                rule.Replacement = saved.Replacement ?? rule.Replacement;
                rule.Enabled = saved.Enabled;
            }
            if (rule.Id == BuiltinReplacementRules.AuthorNoteId
                && dto.BuiltinRevision < BuiltinReplacementRules.CurrentRevision
                && (rule.Pattern == BuiltinReplacementRules.LegacyAuthorNotePattern
                    || rule.Pattern == BuiltinReplacementRules.Revision2AuthorNotePattern
                    || rule.Pattern == BuiltinReplacementRules.Revision3AuthorNotePattern))
            {
                rule.Pattern = BuiltinReplacementRules.DefaultAuthorNotePattern;
            }
            builtins.Add(rule);
        }

        // 自建规则：全局范围留在全局配置；仅本书且绑定书籍的按书分组
        var globalCustoms = new List<ReplacementRule>();
        foreach (var saved in stored)
        {
            if (string.IsNullOrEmpty(saved.Id) || BuiltinReplacementRules.IsBuiltinId(saved.Id)) continue;
            if (!string.Equals(saved.Kind, nameof(ReplacementRuleKind.Custom), StringComparison.OrdinalIgnoreCase)) continue;
            var rule = new ReplacementRule
            {
                Id = saved.Id,
                Name = saved.Name ?? string.Empty,
                Target = saved.TargetEnum,
                Kind = ReplacementRuleKind.Custom,
                Pattern = saved.Pattern ?? string.Empty,
                Replacement = saved.Replacement ?? string.Empty,
                Enabled = saved.Enabled,
            };
            bool bookScope = string.Equals(saved.Scope, "Book", StringComparison.OrdinalIgnoreCase) && saved.BookId > 0;
            if (bookScope)
            {
                if (!bookCustomRules.TryGetValue(saved.BookId, out var list))
                {
                    list = [];
                    bookCustomRules[saved.BookId] = list;
                }
                list.Add(rule);
            }
            else
            {
                globalCustoms.Add(rule);
            }
        }

        profile.Rules = [.. builtins, .. globalCustoms];
        profile.BuiltinRevision = BuiltinReplacementRules.CurrentRevision;
        return profile;
    }

    /// <summary>
    /// 读取旧版 cleanup.book.{bookId}：学习规则 → 本书规则（Kind=Learned），
    /// 再追加旧版全局配置里绑定到这本书的自建规则（Kind=Custom），并沿用忽略表。
    /// </summary>
    public static ReplacementBookProfile LoadBook(string? legacyBookJson,
        IReadOnlyList<ReplacementRule>? bookCustomRules = null)
    {
        var profile = new ReplacementBookProfile();
        if (!string.IsNullOrWhiteSpace(legacyBookJson))
        {
            LegacyBookDto? dto;
            try { dto = JsonSerializer.Deserialize<LegacyBookDto>(legacyBookJson, JsonOptions); }
            catch (JsonException) { dto = null; }
            if (dto is not null)
            {
                foreach (var saved in dto.Rules ?? [])
                {
                    if (string.IsNullOrEmpty(saved.Id) || BuiltinReplacementRules.IsBuiltinId(saved.Id)) continue;
                    profile.Rules.Add(new ReplacementRule
                    {
                        Id = saved.Id,
                        Name = saved.Name ?? string.Empty,
                        Target = ReplacementTarget.Body,
                        Kind = ReplacementRuleKind.Learned,
                        Pattern = saved.Pattern ?? string.Empty,
                        Replacement = saved.Replacement ?? string.Empty,
                        Enabled = saved.Enabled,
                    });
                }
                profile.Ignored = [.. (dto.Ignored ?? [])
                    .Where(s => !string.IsNullOrEmpty(s))
                    .Distinct(StringComparer.Ordinal)];
            }
        }
        if (bookCustomRules is not null)
        {
            foreach (var rule in bookCustomRules)
                profile.Rules.Add(rule.Clone());
        }
        return profile;
    }
}
