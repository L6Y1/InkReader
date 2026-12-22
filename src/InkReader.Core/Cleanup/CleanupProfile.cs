using System.Text.Json;
using System.Text.Json.Serialization;

namespace InkReader.Core.Cleanup;

/// <summary>全部书籍共用的净化配置：确认状态、总开关、内置与自建规则。</summary>
public sealed class CleanupGlobalProfile
{
    public CleanupConfirmState Confirmation { get; set; } = CleanupConfirmState.Pending;
    public bool MasterEnabled { get; set; }

    /// <summary>内置规则默认值修订号；0 表示旧版数据（没有该字段）。</summary>
    public int BuiltinRevision { get; set; }
    public List<CleanupRule> Rules { get; set; } = BuiltinCleanupRules.CreateDefaults();
}

/// <summary>某本书专属的净化配置：本书学习规则与已忽略的候选水印。</summary>
public sealed class CleanupBookProfile
{
    public List<CleanupRule> Rules { get; set; } = [];
    public List<string> Ignored { get; set; } = [];
}

/// <summary>
/// 净化配置的读写与解析。存储格式为 JSON 字符串，枚举写为名称便于排查；
/// 读取时容错：缺失的内置规则补回默认值，顺序固定为「内置 → 本书学习 → 自建」。
/// </summary>
public static class CleanupProfiles
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() },
    };

    public static CleanupGlobalProfile CreateDefaultGlobal() => new()
    {
        Confirmation = CleanupConfirmState.Pending,
        MasterEnabled = false,
        BuiltinRevision = BuiltinCleanupRules.CurrentRevision,
        Rules = BuiltinCleanupRules.CreateDefaults(),
    };

    public static CleanupGlobalProfile LoadGlobal(string? json)
    {
        CleanupGlobalProfile? stored = null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try { stored = JsonSerializer.Deserialize<CleanupGlobalProfile>(json, JsonOptions); }
            catch (JsonException) { stored = null; }
        }

        var profile = CreateDefaultGlobal();
        if (stored is null) return profile;

        profile.Confirmation = stored.Confirmation;
        profile.MasterEnabled = stored.MasterEnabled;

        var storedById = new Dictionary<string, CleanupRule>(StringComparer.Ordinal);
        foreach (var rule in stored.Rules ?? [])
        {
            if (string.IsNullOrEmpty(rule.Id)) continue;
            storedById[rule.Id] = rule;
        }

        // 内置规则：按固定顺序，缺失的补默认值；旧值只取可编辑字段，类型与范围固定
        var builtins = new List<CleanupRule>(BuiltinCleanupRules.Count);
        foreach (string id in BuiltinCleanupRules.OrderedIds)
        {
            var rule = storedById.TryGetValue(id, out var saved) ? saved : BuiltinCleanupRules.CreateDefault(id);
            var defaults = BuiltinCleanupRules.CreateDefault(id);
            rule.Id = id;
            rule.Kind = CleanupRuleKind.Builtin;
            rule.Scope = CleanupScope.Global;
            rule.Target = defaults.Target;
            if (string.IsNullOrWhiteSpace(rule.Name)) rule.Name = defaults.Name;
            if (rule.Pattern is null) rule.Pattern = defaults.Pattern;
            if (rule.Replacement is null) rule.Replacement = defaults.Replacement;
            builtins.Add(rule);
        }

        // 旧版默认规则升级：修订 1 / 2 的作者话规则只覆盖部分前缀，升级为新默认；
        // 用户自己改过的正则（不等于旧默认值）保持不动，只把修订号推到当前。
        if (stored.BuiltinRevision < BuiltinCleanupRules.CurrentRevision)
        {
            foreach (var rule in builtins)
            {
                if (rule.Id == BuiltinCleanupRules.AuthorNoteId
                    && (rule.Pattern == BuiltinCleanupRules.LegacyAuthorNotePattern
                        || rule.Pattern == BuiltinCleanupRules.Revision2AuthorNotePattern))
                {
                    rule.Pattern = BuiltinCleanupRules.DefaultAuthorNotePattern;
                }
            }
        }

        // 自建规则按保存顺序追加；误存为内置 / 学习类型的条目忽略
        var customs = new List<CleanupRule>();
        foreach (var rule in stored.Rules ?? [])
        {
            if (string.IsNullOrEmpty(rule.Id) || BuiltinCleanupRules.IsBuiltinId(rule.Id)) continue;
            if (rule.Kind != CleanupRuleKind.Custom) continue;
            rule.Scope = rule.Scope == CleanupScope.Book ? CleanupScope.Book : CleanupScope.Global;
            if (rule.Scope == CleanupScope.Global) rule.BookId = 0;
            rule.Target = rule.Target == CleanupTarget.Title ? CleanupTarget.Title : CleanupTarget.Body;
            rule.Name ??= string.Empty;
            rule.Pattern ??= string.Empty;
            rule.Replacement ??= string.Empty;
            customs.Add(rule);
        }

        profile.Rules = [.. builtins, .. customs];
        profile.BuiltinRevision = BuiltinCleanupRules.CurrentRevision;
        return profile;
    }

    public static string SaveGlobal(CleanupGlobalProfile profile)
        => JsonSerializer.Serialize(profile, JsonOptions);

    public static CleanupBookProfile LoadBook(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new CleanupBookProfile();
        CleanupBookProfile? stored;
        try { stored = JsonSerializer.Deserialize<CleanupBookProfile>(json, JsonOptions); }
        catch (JsonException) { return new CleanupBookProfile(); }
        if (stored is null) return new CleanupBookProfile();

        var profile = new CleanupBookProfile();
        foreach (var rule in stored.Rules ?? [])
        {
            if (string.IsNullOrEmpty(rule.Id) || BuiltinCleanupRules.IsBuiltinId(rule.Id)) continue;
            rule.Kind = CleanupRuleKind.Learned;
            rule.Scope = CleanupScope.Book;
            rule.Target = CleanupTarget.Body;
            rule.Name ??= string.Empty;
            rule.Pattern ??= string.Empty;
            rule.Replacement ??= string.Empty;
            profile.Rules.Add(rule);
        }
        profile.Ignored = [.. (stored.Ignored ?? []).Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal)];
        return profile;
    }

    public static string SaveBook(CleanupBookProfile profile)
        => JsonSerializer.Serialize(profile, JsonOptions);

    /// <summary>
    /// 当前书可见的全局配置规则：内置 7 条 + 全部书籍自建规则 + 绑定到本书的仅本书自建规则。
    /// 绑定到其他书的仅本书规则不显示。
    /// </summary>
    public static List<CleanupRule> RulesForBook(CleanupGlobalProfile global, long bookId)
    {
        var list = new List<CleanupRule>();
        foreach (var rule in global.Rules)
        {
            if (rule.Kind == CleanupRuleKind.Learned) continue;
            if (rule.Scope == CleanupScope.Book && rule.Kind == CleanupRuleKind.Custom && rule.BookId != bookId) continue;
            list.Add(rule);
        }
        return list;
    }

    /// <summary>
    /// 当前生效的规则：总开关关闭时为空；否则为已启用的全局规则（内置 / 全部书籍自建）
    /// 加上绑定当前书的仅本书自建规则与本书学习规则。
    /// </summary>
    public static List<CleanupRule> ResolveActive(CleanupGlobalProfile global, CleanupBookProfile? book, long bookId)
    {
        var active = new List<CleanupRule>();
        if (!global.MasterEnabled) return active;
        foreach (var rule in global.Rules)
        {
            if (!rule.Enabled) continue;
            if (rule.Kind == CleanupRuleKind.Learned) continue;
            if (rule.Scope == CleanupScope.Book)
            {
                if (rule.Kind != CleanupRuleKind.Custom || rule.BookId != bookId) continue;
            }
            active.Add(rule);
        }
        if (book is not null)
        {
            foreach (var rule in book.Rules)
            {
                if (!rule.Enabled) continue;
                if (rule.Kind != CleanupRuleKind.Learned && rule.Scope != CleanupScope.Book) continue;
                active.Add(rule);
            }
        }
        return active;
    }

    /// <summary>把内置 7 条恢复为默认值并启用（自建规则与本书规则不受影响）。</summary>
    public static void ResetBuiltinsToEnabled(CleanupGlobalProfile profile)
    {
        var customs = profile.Rules.Where(r => !BuiltinCleanupRules.IsBuiltinId(r.Id)
                                               && r.Kind == CleanupRuleKind.Custom).ToList();
        var builtins = BuiltinCleanupRules.CreateDefaults();
        foreach (var rule in builtins) rule.Enabled = true;
        profile.Rules = [.. builtins, .. customs];
        profile.Confirmation = CleanupConfirmState.Confirmed;
        profile.BuiltinRevision = BuiltinCleanupRules.CurrentRevision;
    }
}
