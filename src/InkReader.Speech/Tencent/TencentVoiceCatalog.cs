namespace InkReader.Speech.Tencent;

/// <summary>
/// 腾讯云超自然大模型音色 2.0 的目录（VoiceType 402000–403021）。
/// 音色清单归平台实现所有，界面不硬编码；新增音色只改这里。
/// </summary>
public static class TencentVoiceCatalog
{
    public const string ProviderId = "tencent-supernatural-2.0";

    public static VoiceCatalog Create() => new(
        ProviderId,
        "腾讯云 · 超自然 2.0",
        [
            new VoiceInfo("403015", "云大渊", VoiceGender.Male, "宽厚男声 · 中/英 · 24k"),
            new VoiceInfo("402002", "云大围", VoiceGender.Male, "磁性男声 · 中/英 · 24k"),
            new VoiceInfo("403021", "云大岩", VoiceGender.Male, "稳重男声 · 中/英 · 24k"),
            new VoiceInfo("403016", "云小驰", VoiceGender.Male, "活力男声 · 中/英 · 24k"),
            new VoiceInfo("402001", "云小团", VoiceGender.Female, "温柔甜美女声 · 中/英 · 24k"),
            new VoiceInfo("402000", "云晓芙", VoiceGender.Female, "聊天女声 · 中/英 · 24k"),
            new VoiceInfo("403019", "云小柚", VoiceGender.Female, "俏皮女声 · 中/英 · 24k"),
            new VoiceInfo("403020", "云小灵", VoiceGender.Female, "活泼女声 · 中/英 · 24k"),
            new VoiceInfo("403018", "云佳宁", VoiceGender.Female, "柔和女声 · 中/英 · 24k"),
            new VoiceInfo("403017", "云嘉言", VoiceGender.Female, "干练女声 · 中/英 · 24k"),
        ],
        narratorVoiceId: "403015",
        maleVoiceId: "402002",
        femaleVoiceId: "402001");
}
