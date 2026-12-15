namespace InkReader.Speech.Tencent;

/// <summary>
/// 腾讯云语音合成的音色目录（规范 v2.6 §3.11）：平台 → 档位 → 音色。
///
/// 四档走的是同一个接口（TextToVoice），只按 VoiceType 号段区分模型，
/// 差别在音色池、单价与采样率上限（精品只到 16k）。平台 Id 保持
/// tencent-supernatural-2.0 不变——它是音频缓存键的一部分，改名等于让已合成的缓存全部失效。
///
/// 只收能读普通话正文的音色：广粤 / 港粤、川韵等方言与纯英文、助手音色都不收录。
/// 年龄标签按官方「推荐场景」标注，用来给角色挑音色。
/// </summary>
public static class TencentVoiceCatalog
{
    public const string ProviderId = "tencent-supernatural-2.0";

    public const string TierSuper2 = "super2";
    public const string TierSuper1 = "super1";
    public const string TierLarge = "large";
    public const string TierPremium = "premium";

    /// <summary>官方音色列表（2026-12-08 版）：四档共 49 个，2.0 23 / 1.0 6 / 大模型 8 / 精品 12。</summary>
    public static VoiceCatalog Create()
    {
        var voices = new List<VoiceInfo>
        {
            // ---- 超自然 2.0（VoiceType 402000–404004）· 23 个 ----
            // 男声，按年龄从童声排到老年
            V("403008", "云小洋", VoiceGender.Male, "机灵男童 · 中/英 · 24k", AgeGroup.Child, TierSuper2),
            V("403003", "云小天", VoiceGender.Male, "青春校园男声 · 中/英 · 24k", AgeGroup.Teen, TierSuper2),
            V("403016", "云小驰", VoiceGender.Male, "活力男声 · 中/英 · 24k", AgeGroup.Young, TierSuper2),
            V("402002", "云大围", VoiceGender.Male, "磁性男声 · 中/英 · 24k", AgeGroup.Young, TierSuper2),
            V("403002", "云小帅", VoiceGender.Male, "解说男声 · 中/英 · 24k", AgeGroup.Young, TierSuper2),
            V("403009", "云嘉尔", VoiceGender.Male, "慵懒男声 · 中/英 · 24k", AgeGroup.Young, TierSuper2),
            V("403012", "云嘉辉", VoiceGender.Male, "激情解说男声 · 中/英 · 24k", AgeGroup.Young, TierSuper2),
            V("403010", "云嘉和", VoiceGender.Male, "温和男声 · 中/英 · 24k", AgeGroup.Middle, TierSuper2),
            V("403004", "云大川", VoiceGender.Male, "活力男老师 · 中/英 · 24k", AgeGroup.Middle, TierSuper2),
            V("403021", "云大岩", VoiceGender.Male, "稳重男声 · 中/英 · 24k", AgeGroup.Middle, TierSuper2),
            V("403015", "云大渊", VoiceGender.Male, "宽厚男声 · 中/英 · 24k", AgeGroup.Senior, TierSuper2),

            // 女声
            V("403000", "云小朵", VoiceGender.Female, "特色女童声 · 中/英 · 24k", AgeGroup.Child, TierSuper2),
            V("403019", "云小柚", VoiceGender.Female, "俏皮女声 · 中/英 · 24k", AgeGroup.Teen, TierSuper2),
            V("403020", "云小灵", VoiceGender.Female, "活泼女声 · 中/英 · 24k", AgeGroup.Teen, TierSuper2),
            V("403013", "云小璇", VoiceGender.Female, "活力女青年 · 中/英 · 24k", AgeGroup.Young, TierSuper2),
            V("402001", "云小团", VoiceGender.Female, "温柔甜美女声 · 中/英 · 24k", AgeGroup.Young, TierSuper2),
            V("402000", "云晓芙", VoiceGender.Female, "聊天女声 · 中/英 · 24k", AgeGroup.Young, TierSuper2),
            V("403001", "云小和", VoiceGender.Female, "聊天女声 · 中/英 · 24k", AgeGroup.Young, TierSuper2),
            V("403014", "云佳洁", VoiceGender.Female, "轻熟姐姐 · 中/英 · 24k", AgeGroup.Middle, TierSuper2),
            V("403005", "云雅琴", VoiceGender.Female, "沉稳女老师 · 中/英 · 24k", AgeGroup.Middle, TierSuper2),
            V("403017", "云嘉言", VoiceGender.Female, "干练女声 · 中/英 · 24k", AgeGroup.Middle, TierSuper2),
            V("403011", "云嘉瑜", VoiceGender.Female, "情感解说女声 · 中/英 · 24k", AgeGroup.Middle, TierSuper2),
            V("403018", "云佳宁", VoiceGender.Female, "柔和女声 · 中/英 · 24k", AgeGroup.Senior, TierSuper2),

            // ---- 超自然 1.0（VoiceType 502xxx）· 6 个 ----
            V("502001", "智小柔", VoiceGender.Female, "聊天女声 · 中/英 · 24k", AgeGroup.Young, TierSuper1),
            V("502003", "智小敏", VoiceGender.Female, "聊天女声 · 中/英 · 24k", AgeGroup.Young, TierSuper1),
            V("502004", "智小满", VoiceGender.Female, "营销女声 · 中/英 · 24k", AgeGroup.Young, TierSuper1),
            V("502005", "智小解", VoiceGender.Male, "解说男声 · 中/英 · 24k", AgeGroup.Middle, TierSuper1),
            V("502006", "智小悟", VoiceGender.Male, "聊天男声 · 中/英 · 24k", AgeGroup.Middle, TierSuper1),
            V("502007", "智小虎", VoiceGender.Male, "聊天童声 · 中/英 · 24k", AgeGroup.Child, TierSuper1),

            // ---- 大模型（VoiceType 501xxx）· 8 个 ----
            V("501000", "智斌", VoiceGender.Male, "阅读男声 · 中/英 · 24k", AgeGroup.Middle, TierLarge),
            V("501003", "智宇", VoiceGender.Male, "阅读男声 · 中 · 24k", AgeGroup.Young, TierLarge),
            V("501005", "飞镜", VoiceGender.Male, "聊天男声 · 中 · 24k", AgeGroup.Young, TierLarge),
            V("501006", "千嶂", VoiceGender.Male, "聊天男声 · 中 · 24k", AgeGroup.Middle, TierLarge),
            V("501007", "浅草", VoiceGender.Male, "聊天男声 · 中 · 24k", AgeGroup.Young, TierLarge),
            V("501001", "智兰", VoiceGender.Female, "资讯女声 · 中 · 24k", AgeGroup.Middle, TierLarge),
            V("501002", "智菊", VoiceGender.Female, "阅读女声 · 中 · 24k", AgeGroup.Young, TierLarge),
            V("501004", "月华", VoiceGender.Female, "聊天女声 · 中 · 24k", AgeGroup.Young, TierLarge),

            // ---- 精品（VoiceType 101xxx）· 12 个，采样率只到 16k ----
            V("101030", "智柯", VoiceGender.Male, "通用男声 · 中 · 16k", AgeGroup.Middle, TierPremium, 16000),
            V("101054", "智友", VoiceGender.Male, "通用男声 · 中 · 16k", AgeGroup.Young, TierPremium, 16000),
            V("101004", "智云", VoiceGender.Male, "通用男声 · 中 · 16k", AgeGroup.Middle, TierPremium, 16000),
            V("101013", "智辉", VoiceGender.Male, "新闻男声 · 中 · 16k", AgeGroup.Middle, TierPremium, 16000),
            V("101021", "智瑞", VoiceGender.Male, "新闻男声 · 中 · 16k", AgeGroup.Young, TierPremium, 16000),
            V("101015", "智萌", VoiceGender.Male, "男童声 · 中 · 16k", AgeGroup.Child, TierPremium, 16000),
            V("101055", "智付", VoiceGender.Female, "通用女声 · 中 · 16k", AgeGroup.Middle, TierPremium, 16000),
            V("101027", "智梅", VoiceGender.Female, "通用女声 · 中 · 16k", AgeGroup.Middle, TierPremium, 16000),
            V("101026", "智希", VoiceGender.Female, "通用女声 · 中 · 16k", AgeGroup.Young, TierPremium, 16000),
            V("101011", "智燕", VoiceGender.Female, "新闻女声 · 中 · 16k", AgeGroup.Middle, TierPremium, 16000),
            V("101001", "智瑜", VoiceGender.Female, "情感女声 · 中 · 16k", AgeGroup.Young, TierPremium, 16000),
            V("101016", "智甜", VoiceGender.Female, "女童声 · 中 · 16k", AgeGroup.Child, TierPremium, 16000),
        };

        return new VoiceCatalog(
            ProviderId,
            "腾讯云 · 超自然 2.0",
            voices,
            narratorVoiceId: "403015",
            maleVoiceId: "402002",
            femaleVoiceId: "402001",
            tiers: Tiers,
            defaultTierId: TierSuper2);
    }

    /// <summary>
    /// 四档的定义：顺序即界面顺序（超自然 2.0 / 超自然 1.0 / 大模型 / 精品）。
    /// 预设三项为「旁白 / 男声 / 女声」，切换档位时用来替换仍停在旧档预设上的默认音色。
    /// </summary>
    public static IReadOnlyList<VoiceTierInfo> Tiers { get; } =
    [
        new(TierSuper2, "超自然 2.0", "2.0", "约 2.5 元/万字", 75,
            "最新一代，默认",
            NarratorVoiceId: "403015", MaleVoiceId: "402002", FemaleVoiceId: "402001"),
        new(TierSuper1, "超自然 1.0", "1.0", "约 6.5 元/万字", 195,
            "拟人度最高（带呼吸与气口），价格也最高",
            NarratorVoiceId: "502005", MaleVoiceId: "502006", FemaleVoiceId: "502001"),
        new(TierLarge, "大模型", "大模型", "约 1.2 元/万字起", 36,
            "语气自然，有「阅读男声 / 阅读女声」，性价比档",
            NarratorVoiceId: "501000", MaleVoiceId: "501003", FemaleVoiceId: "501002"),
        new(TierPremium, "精品", "精品", "约 0.3 元/万字", 9,
            "经典音色、最省；采样率只到 16k",
            NarratorVoiceId: "101030", MaleVoiceId: "101054", FemaleVoiceId: "101001", MaxSampleRate: 16000),
    ];

    private static VoiceInfo V(
        string id, string name, VoiceGender gender, string scene, AgeGroup age, string tier, int maxSampleRate = 24000)
        => new(id, name, gender, scene, age, TierId: tier, MaxSampleRate: maxSampleRate);
}
