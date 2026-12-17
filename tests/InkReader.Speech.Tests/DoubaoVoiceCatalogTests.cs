using InkReader.Speech.Doubao;
using InkReader.Speech.Tencent;

namespace InkReader.Speech.Tests;

public class DoubaoVoiceCatalogTests
{
    private static VoiceInfo Voice(string id, string name, VoiceGender gender, string scene, AgeGroup age)
        => new(id, name, gender, scene, age, TierId: DoubaoVoiceCatalog.TierId);

    [Fact]
    public void 平台常量与单档定义符合设计()
    {
        var catalog = DoubaoVoiceCatalog.Create();

        Assert.Equal("doubao-seed-tts-3.0", catalog.ProviderId);
        Assert.Equal("火山引擎 · 豆包 3.0", catalog.ProviderName);
        Assert.Equal("豆包 3.0", catalog.ProviderShortName);
        Assert.Equal(["seed-tts-3.0"], catalog.Tiers.Select(t => t.Id));
        Assert.Equal("seed-tts-3.0", catalog.DefaultTierId);
        Assert.True(catalog.HasTiers);
        Assert.False(catalog.HasTierSelector);   // 单档：不显示档位选择

        var tier = Assert.Single(catalog.Tiers);
        Assert.Equal("豆包 3.0", tier.Name);
        Assert.Equal("3.0", tier.ShortName);
        Assert.Equal("约 1.47 元/万字符", tier.PriceText);
        Assert.Equal(88, tier.BookCostYuan);
        Assert.Equal("按输入字符计费，汉字 1 字 = 2 计费字符", tier.Blurb);
        Assert.Equal("291 个音色 · 约 1.47 元/万字符（30 万字的书约 88 元）· 按输入字符计费，汉字 1 字 = 2 计费字符", tier.Summary(291));
        Assert.Equal("豆包 3.0 · 291 个音色 · 约 1.47 元/万字符", tier.PickerSummary(291));
        Assert.Equal(24000, tier.MaxSampleRate);
    }

    [Fact]
    public void 目录为空时不抛异常且保留档位定义与空默认()
    {
        var catalog = DoubaoVoiceCatalog.Create([]);

        Assert.Empty(catalog.Voices);
        Assert.Single(catalog.Tiers);                       // 档位定义保留，供设置页说明行使用
        Assert.Equal("seed-tts-3.0", catalog.DefaultTierId);
        Assert.Equal(string.Empty, catalog.NarratorVoiceId);
        Assert.Equal(string.Empty, catalog.MaleVoiceId);
        Assert.Equal(string.Empty, catalog.FemaleVoiceId);
        Assert.Equal(string.Empty, catalog.DefaultFor(VoiceGender.Unspecified));
        Assert.Equal(string.Empty, catalog.DefaultFor(VoiceGender.Male));
        Assert.Equal(string.Empty, catalog.DefaultFor(VoiceGender.Female));
        Assert.Equal(string.Empty, catalog.DefaultFor(VoiceGender.Male, "seed-tts-3.0"));
        Assert.Equal(string.Empty, catalog.Coerce("multi_male_qingcang_v3_uranus_bigtts"));
        Assert.Equal("未选择", catalog.NameOf(null));
        Assert.Equal("未选择", catalog.NameOf("multi_male_qingcang_v3_uranus_bigtts"));
        Assert.Equal("未选择", catalog.NameWithTier("multi_male_qingcang_v3_uranus_bigtts", "seed-tts-3.0"));
        Assert.Empty(catalog.VoicesIn("seed-tts-3.0"));
        Assert.Empty(catalog.VoicesIn(null));
        Assert.Null(catalog.Find("multi_male_qingcang_v3_uranus_bigtts"));
    }

    [Fact]
    public void 默认三项命中目录时取擎苍悬疑解说温柔淑女()
    {
        var catalog = DoubaoVoiceCatalog.Create(
        [
            Voice("multi_female_wenroushunv_v3_uranus_bigtts", "温柔淑女", VoiceGender.Female, "通用场景 · 女 · 青年", AgeGroup.Young),
            Voice("multi_male_xuanyijieshuo_v3_uranus_bigtts", "悬疑解说", VoiceGender.Male, "有声阅读 · 男 · 青年", AgeGroup.Young),
            Voice("multi_male_qingcang_v3_uranus_bigtts", "擎苍", VoiceGender.Male, "有声阅读 · 男 · 中年", AgeGroup.Middle),
        ]);

        Assert.Equal("multi_male_qingcang_v3_uranus_bigtts", catalog.NarratorVoiceId);
        Assert.Equal("multi_male_xuanyijieshuo_v3_uranus_bigtts", catalog.MaleVoiceId);
        Assert.Equal("multi_female_wenroushunv_v3_uranus_bigtts", catalog.FemaleVoiceId);
        Assert.Equal(catalog.NarratorVoiceId, catalog.DefaultFor(VoiceGender.Unspecified));
        Assert.Equal(catalog.MaleVoiceId, catalog.DefaultFor(VoiceGender.Male));
        Assert.Equal(catalog.FemaleVoiceId, catalog.DefaultFor(VoiceGender.Female));
        Assert.Equal(catalog.NarratorVoiceId, catalog.DefaultFor(VoiceGender.Unspecified, "seed-tts-3.0"));
        Assert.Equal(catalog.MaleVoiceId, catalog.DefaultFor(VoiceGender.Male, "seed-tts-3.0"));
        Assert.Equal(catalog.FemaleVoiceId, catalog.DefaultFor(VoiceGender.Female, "seed-tts-3.0"));
        Assert.Equal(3, catalog.VoicesIn("seed-tts-3.0").Count);
        Assert.Equal(3, catalog.VoicesIn(null).Count);
    }

    [Fact]
    public void 目录缺少预设时按性别回落到第一个可用音色()
    {
        var catalog = DoubaoVoiceCatalog.Create(
        [
            Voice("f1", "女一", VoiceGender.Female, "通用场景 · 女 · 青年", AgeGroup.Young),
            Voice("m1", "男一", VoiceGender.Male, "角色扮演 · 男 · 青年", AgeGroup.Young),
            Voice("m2", "男二", VoiceGender.Male, "角色扮演 · 男 · 中年", AgeGroup.Middle),
        ]);

        Assert.Equal("f1", catalog.NarratorVoiceId);   // 旁白没有预设：取目录第一个
        Assert.Equal("m1", catalog.MaleVoiceId);       // 男声预设缺失：第一个男声
        Assert.Equal("f1", catalog.FemaleVoiceId);     // 女声预设缺失：第一个女声
        Assert.Equal("m1", catalog.DefaultFor(VoiceGender.Male, "seed-tts-3.0"));
        Assert.Equal("f1", catalog.DefaultFor(VoiceGender.Female, "seed-tts-3.0"));
        Assert.Equal("f1", catalog.DefaultFor(VoiceGender.Unspecified, "seed-tts-3.0"));
    }

    [Fact]
    public void 单档平台音色名与描述不带档位后缀()
    {
        var catalog = DoubaoVoiceCatalog.Create(
        [
            Voice("m1", "擎苍", VoiceGender.Male, "有声阅读 · 男 · 中年", AgeGroup.Middle),
        ]);

        Assert.Equal("擎苍", catalog.NameWithTier("m1", "seed-tts-3.0"));
        Assert.Equal("擎苍", catalog.NameWithTier("m1", "别的档位"));   // 单档平台任何情况都不带后缀
        Assert.Equal("有声阅读 · 男 · 中年", catalog.DescriptionIn(catalog.Find("m1")!, showTier: true));
        Assert.Equal("有声阅读 · 男 · 中年", catalog.DescriptionIn(catalog.Find("m1")!, showTier: false));
        Assert.Equal("m1", catalog.Coerce("m1"));
        Assert.Equal("m1", catalog.Coerce("不存在的音色", VoiceGender.Male));   // 未知音色回落到默认男声
    }

    [Fact]
    public void 腾讯云目录仍是多档短名腾讯云()
    {
        var catalog = TencentVoiceCatalog.Create();

        Assert.Equal("腾讯云", catalog.ProviderShortName);
        Assert.True(catalog.HasTiers);
        Assert.True(catalog.HasTierSelector);
        Assert.Equal("云大渊", catalog.NameWithTier("403015", "super2"));
        Assert.Equal("智斌 · 大模型", catalog.NameWithTier("501000", "super2"));
    }

    [Theory]
    [InlineData("少年/少女", AgeGroup.Teen)]
    [InlineData("少女", AgeGroup.Teen)]
    [InlineData("少年", AgeGroup.Teen)]
    [InlineData("青年", AgeGroup.Young)]
    [InlineData("中年", AgeGroup.Middle)]
    [InlineData("老年", AgeGroup.Senior)]
    [InlineData("儿童", AgeGroup.Child)]
    public void 年龄标签解析覆盖少年与少女(string text, AgeGroup expected)
        => Assert.Equal(expected, AgeGroups.Parse(text));
}
