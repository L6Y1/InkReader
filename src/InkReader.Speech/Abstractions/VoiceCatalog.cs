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
/// </summary>
public sealed record VoiceInfo(
    string Id,
    string Name,
    VoiceGender Gender,
    string Scene,
    AgeGroup Age = AgeGroup.Unspecified,
    bool SupportsTrial = true)
{
    /// <summary>列表里的第二行文字，例如「磁性男声 · 中/英 · 24k」。</summary>
    public string Description => Scene;
}

/// <summary>
/// 一个语音平台的音色目录。目录归平台实现所有：新增平台或平台新增音色都只改实现，
/// 界面按 <see cref="Voices"/> 展示，不硬编码任何音色 Id。
/// </summary>
public sealed class VoiceCatalog
{
    private readonly Dictionary<string, VoiceInfo> _byId;

    public VoiceCatalog(
        string providerId,
        string providerName,
        IReadOnlyList<VoiceInfo> voices,
        string narratorVoiceId,
        string maleVoiceId,
        string femaleVoiceId)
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
    }

    public string ProviderId { get; }

    public string ProviderName { get; }

    public IReadOnlyList<VoiceInfo> Voices { get; }

    public string NarratorVoiceId { get; }

    public string MaleVoiceId { get; }

    public string FemaleVoiceId { get; }

    public VoiceInfo? Find(string? voiceId)
        => voiceId is not null && _byId.TryGetValue(voiceId, out var voice) ? voice : null;

    /// <summary>按性别取默认音色；未知性别用旁白音色，保证永远有一个可用的 Id。</summary>
    public string DefaultFor(VoiceGender gender) => gender switch
    {
        VoiceGender.Male => MaleVoiceId,
        VoiceGender.Female => FemaleVoiceId,
        _ => NarratorVoiceId,
    };

    /// <summary>把目录里不存在的 Id（换平台、旧配置）落回一个有效音色。</summary>
    public string Coerce(string? voiceId, VoiceGender fallbackGender = VoiceGender.Unspecified)
        => Find(voiceId) is { } voice ? voice.Id : DefaultFor(fallbackGender);

    /// <summary>界面显示用的名字；Id 无效时返回「未选择」。</summary>
    public string NameOf(string? voiceId) => Find(voiceId)?.Name ?? "未选择";
}
