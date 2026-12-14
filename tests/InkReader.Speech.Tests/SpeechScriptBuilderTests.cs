namespace InkReader.Speech.Tests;

public class SpeechScriptBuilderTests
{
    private static VoiceCatalog Catalog() => new(
        "test-platform", "测试平台",
        [
            new VoiceInfo("n1", "旁白音", VoiceGender.Unspecified, "旁白"),
            new VoiceInfo("m1", "男声", VoiceGender.Male, "男"),
            new VoiceInfo("f1", "女声", VoiceGender.Female, "女"),
            new VoiceInfo("f2", "另一个女声", VoiceGender.Female, "女"),
            new VoiceInfo("x1", "男声二号", VoiceGender.Male, "男"),
        ],
        narratorVoiceId: "n1",
        maleVoiceId: "m1",
        femaleVoiceId: "f1");

    private static SpeechScript Script() => new(
        [
            new SpeechRole("林晚", RoleGender.Female, AgeGroup.Young),
            new SpeechRole("沈知白", RoleGender.Male, AgeGroup.Young),
        ],
        [
            new SpeechSegment(SpeechScript.NarratorSpeaker, "江面上的雾是半夜起的。", 0),
            new SpeechSegment("林晚", "你当真以为，那封信是我写的？", 13),
            new SpeechSegment("沈知白", "我不知道你在说什么。", 27),
        ]);

    [Fact]
    public void 本书映射优先于性别默认()
    {
        var builder = new SpeechScriptBuilder(Catalog());
        var lines = builder.Build(Script(), new Dictionary<string, string> { ["林晚"] = "f2" });

        Assert.Equal("f2", lines.Single(l => l.Speaker == "林晚").VoiceId);
        Assert.Equal("m1", lines.Single(l => l.Speaker == "沈知白").VoiceId);
        Assert.Equal("n1", lines.Single(l => l.Speaker == SpeechScript.NarratorSpeaker).VoiceId);
    }

    [Fact]
    public void 未知角色按性别套默认未知性别用旁白音色()
    {
        var script = new SpeechScript(
            [new SpeechRole("老艄公", RoleGender.Male)],
            [new SpeechSegment("老艄公", "起船了——", 0), new SpeechSegment("神秘人", "别出声。", 6)]);

        var lines = new SpeechScriptBuilder(Catalog()).Build(script);

        Assert.Equal("m1", lines[0].VoiceId);
        Assert.Equal("n1", lines[1].VoiceId);
    }

    [Fact]
    public void 目录里没有的音色Id落回默认值()
    {
        var lines = new SpeechScriptBuilder(Catalog())
            .Build(Script(), new Dictionary<string, string> { ["林晚"] = "已下架的音色" });

        Assert.Equal("f1", lines.Single(l => l.Speaker == "林晚").VoiceId);
    }

    [Fact]
    public void 角色表旁白排第一且按出现顺序去重()
    {
        var script = new SpeechScript(
            [new SpeechRole("林晚", RoleGender.Female)],
            [
                new SpeechSegment(SpeechScript.NarratorSpeaker, "一。", 0),
                new SpeechSegment("林晚", "二。", 2),
                new SpeechSegment("林晚", "三。", 4),
                new SpeechSegment("沈知白", "四。", 6),
            ]);

        var roster = new SpeechScriptBuilder(Catalog()).BuildRoster(script);

        Assert.Equal([SpeechScript.NarratorSpeaker, "林晚", "沈知白"], roster.Select(r => r.Speaker));
        Assert.True(roster[0].IsNarrator);
        Assert.Equal(RoleGender.Female, roster[1].Gender);
    }

    [Fact]
    public void 长段落被切成多句且偏移递增()
    {
        string text = string.Concat(Enumerable.Repeat("这是一个需要分句的测试句子，", 30)) + "结束。";
        var script = new SpeechScript(
            [],
            [new SpeechSegment(SpeechScript.NarratorSpeaker, text, 100)]);

        var lines = new SpeechScriptBuilder(Catalog(), maxTextLength: 80).Build(script);

        Assert.True(lines.Count > 1);
        Assert.All(lines, l => Assert.True(l.Text.Length <= 80));
        Assert.Equal(100, lines[0].ChapterOffset);
        for (int i = 1; i < lines.Count; i++)
            Assert.True(lines[i].ChapterOffset > lines[i - 1].ChapterOffset);
        Assert.All(lines, l => Assert.Equal(l.Index, lines.ToList().IndexOf(l)));
    }

    [Fact]
    public void 空白与全角空格在角色名归一化时被去掉()
    {
        Assert.Equal("林晚", SpeechScriptBuilder.Normalize(" 林\u3000晚 "));
        Assert.Equal(string.Empty, SpeechScriptBuilder.Normalize(null));
    }
}
