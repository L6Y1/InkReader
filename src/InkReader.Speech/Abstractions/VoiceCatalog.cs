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
        string? defaultTierId = null)
    {
        if (voices.Count == 0) throw new ArgumentException("音色目录不能为空。", nameof(voices));
        ProviderId = providerId;
        ProviderName = providerName;
        Voices = voices;
        NarratorVoiceId = narratorVoiceId;
        MaleVoiceId = maleVoiceId;
        FemaleVoiceId = femaleVoiceId;
        _byId = voices
            .GroupBy(v => v.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // 某档一个可用音色都没有时，这一档不出现（chip 与分段项都由目录生成）
        _tiers = (tiers ?? [])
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

    public IReadOnlyList<VoiceInfo> Voices { get; }

    public string NarratorVoiceId { get; }

    public string MaleVoiceId { get; }

    public string FemaleVoiceId { get; }

    /// <summary>有可用音色的档位，按目录声明顺序。没有档位概念的平台是空表。</summary>
    public IReadOnlyList<VoiceTierInfo> Tiers => _tiers;

    /// <summary>默认档位的 Id（如腾讯云的「超自然 2.0」）；没有档位时为空串。</summary>
    public string DefaultTierId { get; }

    public bool HasTiers => _tiers.Length > 0;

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

    /// <summary>某一档的全部音色。没有档位概念的平台传 null 返回全部；有档位但档位未知返回空。</summary>
    public IReadOnlyList<VoiceInfo> VoicesIn(string? tierId)
    {
        if (!HasTiers) return Voices;
        if (FindTier(tierId) is not { } tier) return [];
        return Voices.Where(v => string.Equals(v.TierId, tier.Id, StringComparison.Ordinal)).ToArray();
    }

    /// <summary>按性别取默认音色；未知性别用旁白音色，保证永远有一个可用的 Id。</summary>
    public string DefaultFor(VoiceGender gender) => gender switch
    {
        VoiceGender.Male => MaleVoiceId,
        VoiceGender.Female => FemaleVoiceId,
        _ => NarratorVoiceId,
    };

    /// <summary>取某一档的默认音色（旁白 / 男声 / 女声）；该档没有这个槽时回落到全局默认。</summary>
    public string DefaultFor(VoiceGender gender, string? tierId)
    {
        if (FindTier(tierId) is not { } tier) return DefaultFor(gender);
        return gender switch
        {
            VoiceGender.Male => tier.MaleVoiceId,
            VoiceGender.Female => tier.FemaleVoiceId,
            _ => tier.NarratorVoiceId,
        };
    }

    /// <summary>把目录里不存在的 Id（换平台、旧配置）落回一个有效音色。</summary>
    public string Coerce(string? voiceId, VoiceGender fallbackGender = VoiceGender.Unspecified)
        => Find(voiceId) is { } voice ? voice.Id : DefaultFor(fallbackGender);

    /// <summary>界面显示用的名字；Id 无效时返回「未选择」。</summary>
    public string NameOf(string? voiceId) => Find(voiceId)?.Name ?? "未选择";

    /// <summary>
    /// 界面显示用的音色名：跨档时后面带「 · 档位短名」（如「智斌 · 大模型」），同档保持原名。
    /// <paramref name="currentTierId"/> 是设置里的当前档位；没有档位概念时原样返回音色名。
    /// </summary>
    public string NameWithTier(string? voiceId, string? currentTierId)
    {
        if (Find(voiceId) is not { } voice) return "未选择";
        if (HasTiers && TierOf(voice.Id) is { } tier && !string.Equals(tier.Id, currentTierId, StringComparison.Ordinal))
            return $"{voice.Name} · {tier.ShortName}";
        return voice.Name;
    }

    /// <summary>选择器里该音色的第二行文字：选「全部」时元信息前带档位短名，单档筛选时不带。</summary>
    public string DescriptionIn(VoiceInfo voice, bool showTier)
    {
        if (!showTier) return voice.Description;
        return TierOf(voice.Id) is { } tier ? $"{tier.ShortName} · {voice.Description}" : voice.Description;
    }
}
