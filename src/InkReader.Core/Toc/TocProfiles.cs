using System.Text.Json;
using System.Text.Json.Serialization;
using InkReader.Core.Rules;

namespace InkReader.Core.Toc;

/// <summary>全部书籍共用的目录规则配置：内置 5 条（固定顺序）→ 全局自建规则（创建顺序）。</summary>
public sealed class TocGlobalProfile
{
    public const int CurrentBuiltinRevision = BuiltinTocRules.CurrentRevision;

    /// <summary>内置规则默认值修订号；0 表示旧版数据（没有该字段）。</summary>
    public int BuiltinRevision { get; set; }

    public List<TocRule> Rules { get; set; } = BuiltinTocRules.CreateDefaults();
}

/// <summary>某本书专属的目录规则配置：本书自建规则（创建顺序）。</summary>
public sealed class TocBookProfile
{
    public List<TocRule> Rules { get; set; } = [];
}

/// <summary>
/// 目录规则的读写、列表拆分与执行顺序解析。存储为 JSON 字符串，枚举写为名称；
/// 读取容错：缺失的内置规则补回默认值（启用），类型固定为内置默认类型。
/// </summary>
public static class TocProfiles
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() },
    };

    public static TocGlobalProfile CreateDefaultGlobal() => new()
    {
        BuiltinRevision = BuiltinTocRules.CurrentRevision,
        Rules = BuiltinTocRules.CreateDefaults(),
    };

    public static TocGlobalProfile LoadGlobal(string? json)
    {
        TocGlobalProfile? stored = null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try { stored = JsonSerializer.Deserialize<TocGlobalProfile>(json, JsonOptions); }
            catch (JsonException) { stored = null; }
        }

        var profile = CreateDefaultGlobal();
        if (stored is null) return profile;

        var storedById = new Dictionary<string, TocRule>(StringComparer.Ordinal);
        foreach (var rule in stored.Rules ?? [])
        {
            if (string.IsNullOrEmpty(rule.Id)) continue;
            storedById[rule.Id] = rule;
        }

        // 内置规则：固定顺序、缺失补默认；可编辑字段沿用存储值，类型与来源固定
        var builtins = new List<TocRule>(BuiltinTocRules.Count);
        foreach (string id in BuiltinTocRules.OrderedIds)
        {
            var defaults = BuiltinTocRules.CreateDefault(id);
            var rule = storedById.TryGetValue(id, out var saved) ? saved : defaults;
            rule.Id = id;
            rule.Kind = defaults.Kind;
            rule.Origin = RuleOrigin.Builtin;
            if (string.IsNullOrWhiteSpace(rule.Name)) rule.Name = defaults.Name;
            rule.Pattern = rule.Pattern ?? defaults.Pattern;
            rule.TitleTemplate = rule.TitleTemplate ?? defaults.TitleTemplate;
            builtins.Add(rule);
        }

        // 自建规则按保存顺序追加；误存为内置 id 的条目忽略
        var customs = new List<TocRule>();
        foreach (var rule in stored.Rules ?? [])
        {
            if (string.IsNullOrEmpty(rule.Id) || BuiltinTocRules.IsBuiltinId(rule.Id)) continue;
            rule.Origin = RuleOrigin.Custom;
            rule.Kind = rule.Kind == TocRuleKind.Volume ? TocRuleKind.Volume : TocRuleKind.Chapter;
            rule.Name = rule.Name ?? string.Empty;
            rule.Pattern = rule.Pattern ?? string.Empty;
            rule.TitleTemplate = rule.TitleTemplate ?? string.Empty;
            customs.Add(rule);
        }

        profile.Rules = [.. builtins, .. customs];
        profile.BuiltinRevision = BuiltinTocRules.CurrentRevision;
        return profile;
    }

    public static string SaveGlobal(TocGlobalProfile profile) => JsonSerializer.Serialize(profile, JsonOptions);

    public static TocBookProfile LoadBook(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new TocBookProfile();
        TocBookProfile? stored;
        try { stored = JsonSerializer.Deserialize<TocBookProfile>(json, JsonOptions); }
        catch (JsonException) { return new TocBookProfile(); }
        if (stored is null) return new TocBookProfile();

        var profile = new TocBookProfile();
        foreach (var rule in stored.Rules ?? [])
        {
            if (string.IsNullOrEmpty(rule.Id) || BuiltinTocRules.IsBuiltinId(rule.Id)) continue;
            rule.Origin = RuleOrigin.Custom;
            rule.Kind = rule.Kind == TocRuleKind.Volume ? TocRuleKind.Volume : TocRuleKind.Chapter;
            rule.Name = rule.Name ?? string.Empty;
            rule.Pattern = rule.Pattern ?? string.Empty;
            rule.TitleTemplate = rule.TitleTemplate ?? string.Empty;
            profile.Rules.Add(rule);
        }
        return profile;
    }

    public static string SaveBook(TocBookProfile profile) => JsonSerializer.Serialize(profile, JsonOptions);

    /// <summary>全局页签的规则列表：内置（固定顺序）→ 全局自建（创建顺序）。</summary>
    public static List<TocRule> RulesForGlobalTab(TocGlobalProfile global) => [.. global.Rules];

    /// <summary>本书页签的规则列表：本书自建（创建顺序）。</summary>
    public static List<TocRule> RulesForBookTab(TocBookProfile book) => [.. book.Rules];

    /// <summary>
    /// 执行顺序（匹配优先级）：本书规则（启用，列表顺序）→ 全局规则（启用，内置 → 自建）。
    /// 先命中的规则生效。
    /// </summary>
    public static List<TocRule> ResolveActive(TocGlobalProfile global, TocBookProfile? book)
    {
        var active = new List<TocRule>();
        if (book is not null)
        {
            foreach (var rule in book.Rules)
                if (rule.Enabled) active.Add(rule);
        }
        foreach (var rule in global.Rules)
            if (rule.Enabled) active.Add(rule);
        return active;
    }

    /// <summary>内置 5 条恢复默认并全部启用；全局自建规则与本书规则不受影响。</summary>
    public static void ResetBuiltinsToEnabled(TocGlobalProfile profile)
    {
        var customs = profile.Rules
            .Where(r => !BuiltinTocRules.IsBuiltinId(r.Id) && r.Origin == RuleOrigin.Custom)
            .ToList();
        var builtins = BuiltinTocRules.CreateDefaults();
        foreach (var rule in builtins) rule.Enabled = true;
        profile.Rules = [.. builtins, .. customs];
        profile.BuiltinRevision = BuiltinTocRules.CurrentRevision;
    }
}
