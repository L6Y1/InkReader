namespace InkReader.Speech.Tencent;

/// <summary>
/// 腾讯云超自然大模型音色 2.0 的目录（VoiceType 402000–404004）。
/// 音色清单归平台实现所有，界面不硬编码；新增音色只改这里。
///
/// 只收普通话（中/英）音色：广粤 / 港粤（404000–404002）、川韵（404003/404004）
/// 用方言读正文会跑调，助手音色（YunLeo / YunMia）不是讲故事的语气，都不收录。
/// 年龄标签按官方「推荐场景」标注，用来给角色挑音色；2.0 没有专属老年男声，
/// 最接近的是宽厚的云大渊，所以老年男角色的候选会落到中年男声上。
/// </summary>
public static class TencentVoiceCatalog
{
    public const string ProviderId = "tencent-supernatural-2.0";

    public static VoiceCatalog Create() => new(
        ProviderId,
        "腾讯云 · 超自然 2.0",
        [
            // 男声，按年龄从童声排到老年
            new VoiceInfo("403008", "云小洋", VoiceGender.Male, "机灵男童 · 中/英 · 24k", AgeGroup.Child),
            new VoiceInfo("403003", "云小天", VoiceGender.Male, "青春校园男声 · 中/英 · 24k", AgeGroup.Teen),
            new VoiceInfo("403016", "云小驰", VoiceGender.Male, "活力男声 · 中/英 · 24k", AgeGroup.Young),
            new VoiceInfo("402002", "云大围", VoiceGender.Male, "磁性男声 · 中/英 · 24k", AgeGroup.Young),
            new VoiceInfo("403002", "云小帅", VoiceGender.Male, "解说男声 · 中/英 · 24k", AgeGroup.Young),
            new VoiceInfo("403009", "云嘉尔", VoiceGender.Male, "慵懒男声 · 中/英 · 24k", AgeGroup.Young),
            new VoiceInfo("403012", "云嘉辉", VoiceGender.Male, "激情解说男声 · 中/英 · 24k", AgeGroup.Young),
            new VoiceInfo("403010", "云嘉和", VoiceGender.Male, "温和男声 · 中/英 · 24k", AgeGroup.Middle),
            new VoiceInfo("403004", "云大川", VoiceGender.Male, "活力男老师 · 中/英 · 24k", AgeGroup.Middle),
            new VoiceInfo("403021", "云大岩", VoiceGender.Male, "稳重男声 · 中/英 · 24k", AgeGroup.Middle),
            new VoiceInfo("403015", "云大渊", VoiceGender.Male, "宽厚男声 · 中/英 · 24k", AgeGroup.Senior),

            // 女声
            new VoiceInfo("403000", "云小朵", VoiceGender.Female, "特色女童声 · 中/英 · 24k", AgeGroup.Child),
            new VoiceInfo("403019", "云小柚", VoiceGender.Female, "俏皮女声 · 中/英 · 24k", AgeGroup.Teen),
            new VoiceInfo("403020", "云小灵", VoiceGender.Female, "活泼女声 · 中/英 · 24k", AgeGroup.Teen),
            new VoiceInfo("403013", "云小璇", VoiceGender.Female, "活力女青年 · 中/英 · 24k", AgeGroup.Young),
            new VoiceInfo("402001", "云小团", VoiceGender.Female, "温柔甜美女声 · 中/英 · 24k", AgeGroup.Young),
            new VoiceInfo("402000", "云晓芙", VoiceGender.Female, "聊天女声 · 中/英 · 24k", AgeGroup.Young),
            new VoiceInfo("403001", "云小和", VoiceGender.Female, "聊天女声 · 中/英 · 24k", AgeGroup.Young),
            new VoiceInfo("403014", "云佳洁", VoiceGender.Female, "轻熟姐姐 · 中/英 · 24k", AgeGroup.Middle),
            new VoiceInfo("403005", "云雅琴", VoiceGender.Female, "沉稳女老师 · 中/英 · 24k", AgeGroup.Middle),
            new VoiceInfo("403017", "云嘉言", VoiceGender.Female, "干练女声 · 中/英 · 24k", AgeGroup.Middle),
            new VoiceInfo("403011", "云嘉瑜", VoiceGender.Female, "情感解说女声 · 中/英 · 24k", AgeGroup.Middle),
            new VoiceInfo("403018", "云佳宁", VoiceGender.Female, "柔和女声 · 中/英 · 24k", AgeGroup.Senior),
        ],
        narratorVoiceId: "403015",
        maleVoiceId: "402002",
        femaleVoiceId: "402001");
}
