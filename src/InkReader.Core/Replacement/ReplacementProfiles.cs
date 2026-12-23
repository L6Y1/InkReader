using System.Text.Json;
using System.Text.Json.Serialization;

namespace InkReader.Core.Replacement;

/// <summary>全部书籍共用的替换净化配置：确认状态、总开关、内置 7 条与全局自建规则。</summary>
public sealed class ReplacementGlobalProfile
{
    public ReplacementConfirmState Confirmation { get; set; } = ReplacementConfirmState.Pending;
    public bool MasterEnabled { get; set; }

    /// <summary>内置规则默认值修订号；0 表示旧版数据（没有该字段）。</summary>
    public int BuiltinRevision { get; set; }
    public List<ReplacementRule> Rules { get; set; } = BuiltinReplacementRules.CreateDefaults();
}

/// <summary>某本书专属的替换净化配置：本书学习规则、本书自建规则与已忽略的候选水印。</summary>
public sealed class ReplacementBookProfile
{
    public List<ReplacementRule> Rules { get; set; } = [];
    public List<string> Ignored { get; set; } = [];
}

/// <summary>
/// 替换净化配置的读写与解析。全局与本书分开保存：规则属于全局还是本书由所在配置决定。
/// 读取容错：缺失的内置规则补回默认值，顺序固定为「内置 → 全局自建」；本书为「学习 → 本书自建」。
/// </summary>
public static class ReplacementProfiles
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() },
    };

    public static ReplacementGlobalProfile CreateDefaultGlobal() => new()
    {
        Confirmation = ReplacementConfirmState.Pending,
        MasterEnabled = false,
        BuiltinRevision = BuiltinReplacementRules.CurrentRevision,
        Rules = BuiltinReplacementRules.CreateDefaults(),
    };

    public static ReplacementGlobalProfile LoadGlobal(string? json)
    {
        ReplacementGlobalProfile? stored = null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try { stored = JsonSerializer.Deserialize<ReplacementGlobalProfile>(json, JsonOptions); }
            catch (JsonException) { stored = null; }
        }

        var profile = CreateDefaultGlobal();
        if (stored is null) return profile;

        profile.Confirmation = stored.Confirmation;
        profile.MasterEnabled = stored.MasterEnabled;

        var storedById = new Dictionary<string, ReplacementRule>(StringComparer.Ordinal);
        foreach (var rule in stored.Rules ?? [])
        {
            if (string.IsNullOrEmpty(rule.Id)) continue;
            storedById[rule.Id] = rule;
        }

        // 内置规则：按固定顺序，缺失的补默认值；旧值只取可编辑字段，类型与来源固定
        var builtins = new List<ReplacementRule>(BuiltinReplacementRules.Count);
        foreach (string id in BuiltinReplacementRules.OrderedIds)
        {
            var defaults = BuiltinReplacementRules.CreateDefault(id);
            var rule = storedById.TryGetValue(id, out var saved) ? saved : defaults;
            rule.Id = id;
            rule.Kind = ReplacementRuleKind.Builtin;
            rule.Target = defaults.Target;
            if (string.IsNullOrWhiteSpace(rule.Name)) rule.Name = defaults.Name;
            rule.Pattern ??= defaults.Pattern;
            rule.Replacement ??= defaults.Replacement;
            builtins.Add(rule);
        }

        // 旧版默认规则升级：修订 1 / 2 / 3 的作者话规则只覆盖部分非正文前缀，升级为新默认；
        // 用户自己改过的正则（不等于旧默认值）保持不动，只把修订号推到当前。
        if (stored.BuiltinRevision < BuiltinReplacementRules.CurrentRevision)
        {
            foreach (var rule in builtins)
            {
                if (rule.Id == BuiltinReplacementRules.AuthorNoteId
                    && (rule.Pattern == BuiltinReplacementRules.LegacyAuthorNotePattern
                        || rule.Pattern == BuiltinReplacementRules.Revision2AuthorNotePattern
                        || rule.Pattern == BuiltinReplacementRules.Revision3AuthorNotePattern))
                {
                    rule.Pattern = BuiltinReplacementRules.DefaultAuthorNotePattern;
                }
            }
        }

        // 全局自建规则按保存顺序追加；误存为内置 / 学习类型的条目忽略
        var customs = new List<ReplacementRule>();
        foreach (var rule in stored.Rules ?? [])
        {
            if (string.IsNullOrEmpty(rule.Id) || BuiltinReplacementRules.IsBuiltinId(rule.Id)) continue;
            if (rule.Kind != ReplacementRuleKind.Custom) continue;
            rule.Target = rule.Target == ReplacementTarget.Title ? ReplacementTarget.Title : ReplacementTarget.Body;
            rule.Name ??= string.Empty;
            rule.Pattern ??= string.Empty;
            rule.Replacement ??= string.Empty;
            customs.Add(rule);
        }

        profile.Rules = [.. builtins, .. customs];
        profile.BuiltinRevision = BuiltinReplacementRules.CurrentRevision;
        return profile;
    }

    public static string SaveGlobal(ReplacementGlobalProfile profile)
        => JsonSerializer.Serialize(profile, JsonOptions);

    public static ReplacementBookProfile LoadBook(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new ReplacementBookProfile();
        ReplacementBookProfile? stored;
        try { stored = JsonSerializer.Deserialize<ReplacementBookProfile>(json, JsonOptions); }
        catch (JsonException) { return new ReplacementBookProfile(); }
        if (stored is null) return new ReplacementBookProfile();

        var profile = new ReplacementBookProfile();
        foreach (var rule in stored.Rules ?? [])
        {
            if (string.IsNullOrEmpty(rule.Id) || BuiltinReplacementRules.IsBuiltinId(rule.Id)) continue;
            // 本书配置里只可能是学习规则或本书自建规则；其他来源按自建处理
            if (rule.Kind != ReplacementRuleKind.Learned) rule.Kind = ReplacementRuleKind.Custom;
            rule.Target = ReplacementTarget.Body;
            rule.Name ??= string.Empty;
            rule.Pattern ??= string.Empty;
            rule.Replacement ??= string.Empty;
            profile.Rules.Add(rule);
        }
        profile.Ignored = [.. (stored.Ignored ?? []).Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal)];
        return profile;
    }

    public static string SaveBook(ReplacementBookProfile profile)
        => JsonSerializer.Serialize(profile, JsonOptions);

    /// <summary>全局页签的规则列表：内置 7 条（固定顺序）→ 全局自建（创建顺序）。</summary>
    public static List<ReplacementRule> RulesForGlobalTab(ReplacementGlobalProfile global) => [.. global.Rules];

    /// <summary>本书页签的规则列表：本书学习 → 本书自建（保持保存顺序）。</summary>
    public static List<ReplacementRule> RulesForBookTab(ReplacementBookProfile book) => [.. book.Rules];

    /// <summary>
    /// 当前生效的规则：总开关关闭时为空；否则为本书规则（启用：学习 → 自建）
    /// 加上全局规则（启用：内置 → 自建）。本书规则优先于全局规则执行。
    /// </summary>
    public static List<ReplacementRule> ResolveActive(ReplacementGlobalProfile global, ReplacementBookProfile? book)
    {
        var active = new List<ReplacementRule>();
        if (!global.MasterEnabled) return active;
        if (book is not null)
        {
            foreach (var rule in book.Rules)
                if (rule.Enabled) active.Add(rule);
        }
        foreach (var rule in global.Rules)
        {
            if (rule.Kind == ReplacementRuleKind.Learned) continue;
            if (rule.Enabled) active.Add(rule);
        }
        return active;
    }

    /// <summary>把内置 7 条恢复为默认值并启用（全局自建与本书规则不受影响）。</summary>
    public static void ResetBuiltinsToEnabled(ReplacementGlobalProfile profile)
    {
        var customs = profile.Rules.Where(r => !BuiltinReplacementRules.IsBuiltinId(r.Id)
                                               && r.Kind == ReplacementRuleKind.Custom).ToList();
        var builtins = BuiltinReplacementRules.CreateDefaults();
        foreach (var rule in builtins) rule.Enabled = true;
        profile.Rules = [.. builtins, .. customs];
        profile.Confirmation = ReplacementConfirmState.Confirmed;
        profile.BuiltinRevision = BuiltinReplacementRules.CurrentRevision;
    }
}
