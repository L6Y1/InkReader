namespace InkReader.Speech.Doubao;

/// <summary>
/// 火山引擎 · 豆包 3.0（Seed TTS 3.0）语音平台的目录定义。
///
/// 与腾讯云不同，豆包音色目录不在应用里写死：运行时由 <see cref="VolcSpeakerClient"/> 调
/// ListSpeakers 拉取并筛选后传进 <see cref="Create"/>。这里只固定平台常量、单档「3.0」的
/// 说明与默认三项（旁白 / 男声 / 女声）预设；目录为空时也保留档位定义，供设置页展示单价说明。
/// 平台 Id 参与音频缓存键，定下后不要改。
/// </summary>
public static class DoubaoVoiceCatalog
{
    public const string ProviderId = "doubao-seed-tts-3.0";
    public const string DisplayName = "火山引擎 · 豆包 3.0";
    public const string ProviderShortName = "豆包 3.0";

    public const string TierId = "seed-tts-3.0";
    public const string TierName = "豆包 3.0";
    public const string TierShortName = "3.0";
    public const string PriceText = "约 1.47 元/万字符";
    public const int BookCostYuan = 88;
    public const string Blurb = "按输入字符计费，汉字 1 字 = 2 计费字符";

    public const string DefaultNarratorVoiceId = "multi_male_qingcang_v3_uranus_bigtts";
    public const string DefaultMaleVoiceId = "multi_male_xuanyijieshuo_v3_uranus_bigtts";
    public const string DefaultFemaleVoiceId = "multi_female_wenroushunv_v3_uranus_bigtts";

    /// <summary>Seed TTS 3.0 单次请求的文本上限（字符）。</summary>
    public const int MaxTextLength = 10000;

    /// <summary>合成输出统一 mp3 / 24 kHz（当前所有豆包音色的采样率上限）。</summary>
    public const int SampleRate = 24000;

    /// <summary>平台唯一的一档定义：顺序即界面顺序（也只有这一项）。</summary>
    public static IReadOnlyList<VoiceTierInfo> Tiers { get; } =
    [
        new(TierId, TierName, TierShortName, PriceText, BookCostYuan, Blurb,
            NarratorVoiceId: DefaultNarratorVoiceId,
            MaleVoiceId: DefaultMaleVoiceId,
            FemaleVoiceId: DefaultFemaleVoiceId,
            MaxSampleRate: SampleRate),
    ];

    /// <summary>
    /// 用运行时拉取到的音色构造单档目录；允许空列表（尚未获取 / 拉取失败 / 空结果）。
    /// 默认三项优先用擎苍 / 悬疑解说 / 温柔淑女，目录里没有时按性别回落到第一个可用音色，
    /// 空目录时三项都为空串（界面显示「未选择」）。
    /// </summary>
    public static VoiceCatalog Create(IReadOnlyList<VoiceInfo>? voices = null)
    {
        IReadOnlyList<VoiceInfo> list = voices ?? [];
        return new VoiceCatalog(
            ProviderId,
            DisplayName,
            list,
            narratorVoiceId: ResolveDefault(list, DefaultNarratorVoiceId, VoiceGender.Unspecified),
            maleVoiceId: ResolveDefault(list, DefaultMaleVoiceId, VoiceGender.Male),
            femaleVoiceId: ResolveDefault(list, DefaultFemaleVoiceId, VoiceGender.Female),
            tiers: Tiers,
            defaultTierId: TierId,
            providerShortName: ProviderShortName);
    }

    private static string ResolveDefault(IReadOnlyList<VoiceInfo> voices, string preferred, VoiceGender gender)
    {
        if (voices.Any(v => string.Equals(v.Id, preferred, StringComparison.Ordinal))) return preferred;
        if (gender == VoiceGender.Unspecified) return voices.FirstOrDefault()?.Id ?? string.Empty;
        return (voices.FirstOrDefault(v => v.Gender == gender) ?? voices.FirstOrDefault())?.Id ?? string.Empty;
    }
}
