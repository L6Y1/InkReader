namespace InkReader.Speech;

/// <summary>音色性别。用于给未在本书映射里出现的角色挑默认音色。</summary>
public enum VoiceGender
{
    Unspecified,
    Male,
    Female,
}

/// <summary>
/// 一个音色。<see cref="Id"/> 是平台自己的标识（腾讯云是 VoiceType 数字），
/// 界面只按 Id 取用与保存，不解释它的含义。
/// <see cref="Age"/> 是「这个音色适合演多大」，用来给不同年龄的角色挑音色。
/// <see cref="TierId"/> 是所属音色档位（如腾讯云超自然 2.0 / 精品）；
/// <see cref="MaxSampleRate"/> 是请求该音色时采样率的上限（精品只到 16k）。
/// </summary>
public sealed record VoiceInfo(
    string Id,
    string Name,
    VoiceGender Gender,
    string Scene,
    AgeGroup Age = AgeGroup.Unspecified,
    bool SupportsTrial = true,
    string TierId = "",
    int MaxSampleRate = 24000)
{
    /// <summary>列表里的第二行文字，例如「磁性男声 · 中/英 · 24k」。</summary>
    public string Description => Scene;
}

/// <summary>
/// 一个音色档位（规范 v2.6 §3.11）：同一平台下的某一代 / 某一类合成模型。
/// 档位不是另一个平台——它们共用同一套接口，差别只在音色池、单价与采样率上限。
/// 音色数、单价、30 万字估算都由目录带出，界面不写死。
/// </summary>
public sealed record VoiceTierInfo(
    string Id,
    string Name,
    string ShortName,
    string PriceText,
    int BookCostYuan,
    string Blurb,
    string NarratorVoiceId,
    string MaleVoiceId,
    string FemaleVoiceId,
    int MaxSampleRate = 24000)
{
    /// <summary>设置 · 朗读里的档位说明行：音色数 · 单价（30 万字的书约 N 元）· 一句话。</summary>
    public string Summary(int voiceCount)
        => $"{voiceCount} 个音色 · {PriceText}（30 万字的书约 {BookCostYuan} 元）· {Blurb}";

    /// <summary>音色选择器的档位说明行：档位全名 · 音色数 · 单价。</summary>
    public string PickerSummary(int voiceCount)
        => $"{Name} · {voiceCount} 个音色 · {PriceText}";
}

/// <summary>
/// 一个语音平台的音色目录。目录归平台实现所有：新增平台、新增档位或新增音色都只改实现，
/// 界面按 <see cref="Voices"/> / <see cref="Tiers"/> 展示，不硬编码任何音色 Id。
///
/// 目录允许为空：运行时拉取音色的平台（如豆包 3.0）在尚未获取到列表时就是空目录，
/// 所有查询都要能安全返回而不抛异常。单档平台（只有一个档位定义）即使目录为空也保留档位定义，
/// 用来展示单价说明；但 <see cref="HasTierSelector"/> 为 false，界面不显示档位选择。
/// </summary>
public sealed class VoiceCatalog
{
    private readonly Dictionary<string, VoiceInfo> _byId;
    private readonly Dictionary<string, VoiceTierInfo> _tierById;

    public VoiceCatalog(
        string providerId,
        string providerName,
        IReadOnlyList<VoiceInfo> voices,
        string narratorVoiceId,
        string maleVoiceId,
        string femaleVoiceId,
        IReadOnlyList<VoiceTierInfo>? tiers = null,
        string? defaultTierId = null,
        string? providerShortName = null)
    {
        ProviderId = providerId;
        ProviderName = providerName;
        ProviderShortName = string.IsNullOrWhiteSpace(providerShortName)
            ? providerName.Split('·')[0].Trim()
            : providerShortName.Trim();
        Voices = voices;
        NarratorVoiceId = narratorVoiceId;
        MaleVoiceId = maleVoiceId;
        FemaleVoiceId = femaleVoiceId;
        _byId = voices
            .GroupBy(v => v.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // 多档平台：某档一个可用音色都没有时，这一档不出现（chip 与分段项都由目录生成）。
        // 单档平台（只有一份档位定义）：无论目录是否为空都保留该档，供说明行展示单价与计费口径。
        var declared = tiers ?? [];
        _tiers = declared.Count == 1
            ? [declared[0]]
            : declared
                .Where(t => voices.Any(v => string.Equals(v.TierId, t.Id, StringComparison.Ordinal)))
                .ToArray();
        _tierById = _tiers.ToDictionary(t => t.Id, StringComparer.Ordinal);
        DefaultTierId = defaultTierId is not null && _tierById.ContainsKey(defaultTierId)
            ? defaultTierId
            : _tiers.FirstOrDefault()?.Id ?? string.Empty;
    }

    private readonly VoiceTierInfo[] _tiers;

    public string ProviderId { get; }

    public string ProviderName { get; }

    /// <summary>平台短名（角标用），如腾讯云「腾讯云」、豆包「豆包 3.0」。</summary>
    public string ProviderShortName { get; }

    public IReadOnlyList<VoiceInfo> Voices { get; }

    public string NarratorVoiceId { get; }

    public string MaleVoiceId { get; }

    public string FemaleVoiceId { get; }

    /// <summary>有档位定义（多档平台或单档平台）。没有档位概念的平台是空表。</summary>
    public IReadOnlyList<VoiceTierInfo> Tiers => _tiers;

    /// <summary>默认档位的 Id（如腾讯云的「超自然 2.0」）；没有档位时为空串。</summary>
    public string DefaultTierId { get; }

    /// <summary>平台有档位概念（至少一份档位定义）。</summary>
    public bool HasTiers => _tiers.Length > 0;

    /// <summary>
    /// 是否显示档位选择（分段控件 / 选择器胶囊行）：只有 2 个及以上档位才需要选。
    /// 单档平台（豆包 3.0）为 false，界面只显示档位说明行，不带档位短名。
    /// </summary>
    public bool HasTierSelector => _tiers.Length > 1;

    public VoiceInfo? Find(string? voiceId)
        => voiceId is not null && _byId.TryGetValue(voiceId, out var voice) ? voice : null;

    public VoiceTierInfo? FindTier(string? tierId)
        => tierId is not null && _tierById.TryGetValue(tierId, out var tier) ? tier : null;

    /// <summary>把档位 Id（可能是旧配置或空值）落回一个有效档位；没有档位时返回空串。</summary>
    public string ResolveTierId(string? tierId)
        => FindTier(tierId)?.Id ?? DefaultTierId;

    /// <summary>某个音色所属的档位；没有档位概念时返回 null。</summary>
    public VoiceTierInfo? TierOf(string? voiceId)
        => Find(voiceId) is { TierId.Length: > 0 } voice ? FindTier(voice.TierId) : null;

    /// <summary>
    /// 某个档位下的全部音色。没有档位概念的平台传 null 返回全部；多档平台档位未知返回空；
    /// 单档平台（传 null 或未知档位）返回全部音色。
    /// </summary>
    public IReadOnlyList<VoiceInfo> VoicesIn(string? tierId)
    {
        if (!HasTiers) return Voices;
        if (FindTier(tierId) is not { } tier) return HasTierSelector ? [] : Voices;
        return Voices.Where(v => string.Equals(v.TierId, tier.Id, StringComparison.Ordinal)).ToArray();
    }

    /// <summary>按性别取默认音色；未知性别用旁白音色，保证永远有一个可用的 Id。</summary>
    public string DefaultFor(VoiceGender gender) => gender switch
    {
        VoiceGender.Male => MaleVoiceId,
        VoiceGender.Female => FemaleVoiceId,
        _ => NarratorVoiceId,
    };

    /// <summary>
    /// 取某一档的默认音色（旁白 / 男声 / 女声）；该档的预设不在当前目录里（目录是运行时拉取的，
    /// 可能少几个音色）或没有该档时回落到全局默认，空目录时回落为空串。
    /// </summary>
    public string DefaultFor(VoiceGender gender, string? tierId)
    {
        if (FindTier(tierId) is { } tier)
        {
            string preset = gender switch
            {
                VoiceGender.Male => tier.MaleVoiceId,
                VoiceGender.Female => tier.FemaleVoiceId,
                _ => tier.NarratorVoiceId,
            };
            if (Find(preset) is not null) return preset;
        }
        return DefaultFor(gender);
    }

    /// <summary>把目录里不存在的 Id（换平台、旧配置）落回一个有效音色。</summary>
    public string Coerce(string? voiceId, VoiceGender fallbackGender = VoiceGender.Unspecified)
        => Find(voiceId) is { } voice ? voice.Id : DefaultFor(fallbackGender);

    /// <summary>界面显示用的名字；Id 无效时返回「未选择」。</summary>
    public string NameOf(string? voiceId) => Find(voiceId)?.Name ?? "未选择";

    /// <summary>
    /// 界面显示用的音色名：多档平台跨档时后面带「 · 档位短名」（如「智斌 · 大模型」），同档保持原名。
    /// <paramref name="currentTierId"/> 是设置里的当前档位；没有档位概念或单档平台原样返回音色名。
    /// </summary>
    public string NameWithTier(string? voiceId, string? currentTierId)
    {
        if (Find(voiceId) is not { } voice) return "未选择";
        if (HasTierSelector && TierOf(voice.Id) is { } tier && !string.Equals(tier.Id, currentTierId, StringComparison.Ordinal))
            return $"{voice.Name} · {tier.ShortName}";
        return voice.Name;
    }

    /// <summary>选择器里该音色的第二行文字：多档平台选「全部」时元信息前带档位短名，其余不带。</summary>
    public string DescriptionIn(VoiceInfo voice, bool showTier)
    {
        if (!showTier || !HasTierSelector) return voice.Description;
        return TierOf(voice.Id) is { } tier ? $"{tier.ShortName} · {voice.Description}" : voice.Description;
    }
}
