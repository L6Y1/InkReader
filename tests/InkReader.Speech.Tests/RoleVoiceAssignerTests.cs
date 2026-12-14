namespace InkReader.Speech.Tests;

public class RoleVoiceAssignerTests
{
    /// <summary>男声三档（童/青年/中年）、女声三档（少年/青年/老年），旁白不分性别。</summary>
    private static VoiceCatalog Catalog() => new(
        "test-platform", "测试平台",
        [
            new VoiceInfo("n1", "旁白", VoiceGender.Unspecified, "旁白"),
            new VoiceInfo("m_child", "男童", VoiceGender.Male, "男", AgeGroup.Child),
            new VoiceInfo("m_young", "青年男", VoiceGender.Male, "男", AgeGroup.Young),
            new VoiceInfo("m_middle", "中年男", VoiceGender.Male, "男", AgeGroup.Middle),
            new VoiceInfo("f_teen", "少女", VoiceGender.Female, "女", AgeGroup.Teen),
            new VoiceInfo("f_young", "青年女", VoiceGender.Female, "女", AgeGroup.Young),
            new VoiceInfo("f_senior", "老年女", VoiceGender.Female, "女", AgeGroup.Senior),
        ],
        narratorVoiceId: "n1",
        maleVoiceId: "m_young",
        femaleVoiceId: "f_young");

    [Fact]
    public void 男角色配男声女角色配女声()
    {
        var map = RoleVoiceAssigner.Assign(
            [
                new SpeechRole("沈知白", RoleGender.Male, AgeGroup.Young),
                new SpeechRole("林晚", RoleGender.Female, AgeGroup.Young),
            ],
            Catalog());

        Assert.Equal("m_young", map["沈知白"]);
        Assert.Equal("f_young", map["林晚"]);
        Assert.Equal(VoiceGender.Male, Catalog().Find(map["沈知白"])!.Gender);
        Assert.Equal(VoiceGender.Female, Catalog().Find(map["林晚"])!.Gender);
    }

    [Fact]
    public void 同性别角色尽量不重复()
    {
        var map = RoleVoiceAssigner.Assign(
            [
                new SpeechRole("甲", RoleGender.Male, AgeGroup.Young),
                new SpeechRole("乙", RoleGender.Male, AgeGroup.Young),
                new SpeechRole("丙", RoleGender.Female, AgeGroup.Young),
                new SpeechRole("丁", RoleGender.Female, AgeGroup.Young),
            ],
            Catalog());

        Assert.Equal(4, map.Values.Distinct().Count());
        Assert.Equal("m_young", map["甲"]);
        Assert.Equal("m_middle", map["乙"]);   // 青年男声已被先用掉，退一档到中年男声，不复用
        Assert.Equal("f_young", map["丙"]);
        Assert.Equal("f_teen", map["丁"]);
    }

    [Fact]
    public void 年龄优先于复用且不给老者配童声()
    {
        var map = RoleVoiceAssigner.Assign(
            [
                new SpeechRole("老丈", RoleGender.Male, AgeGroup.Senior),
                new SpeechRole("娃娃", RoleGender.Male, AgeGroup.Child),
                new SpeechRole("婆婆", RoleGender.Female, AgeGroup.Senior),
            ],
            Catalog());

        // 2.0 没有专属老年男声：落到最接近的中年男声，绝不能是童声
        Assert.Equal("m_middle", map["老丈"]);
        Assert.Equal("m_child", map["娃娃"]);
        Assert.Equal("f_senior", map["婆婆"]);
    }

    [Fact]
    public void 显式映射优先且照样占位()
    {
        var map = RoleVoiceAssigner.Assign(
            [
                new SpeechRole("林晚", RoleGender.Female, AgeGroup.Young),
                new SpeechRole("苏禾", RoleGender.Female, AgeGroup.Young),
            ],
            Catalog(),
            new Dictionary<string, string> { ["林晚"] = "f_senior" });

        Assert.Equal("f_senior", map["林晚"]);      // 用户选过的音色不因为年龄被改掉
        Assert.NotEqual("f_senior", map["苏禾"]);   // 已被占用，下一个女角色不重复
    }

    [Fact]
    public void 旁白音色不分配给角色()
    {
        var withMaleNarrator = new VoiceCatalog(
            "test-platform", "测试平台",
            [
                new VoiceInfo("m_young", "青年男", VoiceGender.Male, "男", AgeGroup.Young),
                new VoiceInfo("m_middle", "中年男", VoiceGender.Male, "男", AgeGroup.Middle),
            ],
            narratorVoiceId: "m_young",
            maleVoiceId: "m_young",
            femaleVoiceId: "m_young");

        var map = RoleVoiceAssigner.Assign(
            [new SpeechRole("沈知白", RoleGender.Male, AgeGroup.Young)],
            withMaleNarrator);

        Assert.Equal("m_middle", map["沈知白"]);
    }

    [Fact]
    public void 同性别音色用完后允许复用但绝不跨性别()
    {
        var map = RoleVoiceAssigner.Assign(
            [
                new SpeechRole("甲", RoleGender.Male, AgeGroup.Young),
                new SpeechRole("乙", RoleGender.Male, AgeGroup.Young),
                new SpeechRole("丙", RoleGender.Male, AgeGroup.Young),
                new SpeechRole("丁", RoleGender.Male, AgeGroup.Young),
                new SpeechRole("戊", RoleGender.Male, AgeGroup.Young),
            ],
            Catalog());

        Assert.Equal(5, map.Count);
        Assert.All(map.Values, id => Assert.StartsWith("m_", id));
        // 青年段只有两个男声，剩下的角色只能在段内复用：宁可重音，也不把童声配给青年
        Assert.Equal(2, map.Values.Distinct().Count());
    }

    [Fact]
    public void 同类角色里的第一个用设置里的默认音色()
    {
        var catalog = new VoiceCatalog(
            "test-platform", "测试平台",
            [
                new VoiceInfo("m_a", "男声甲", VoiceGender.Male, "男", AgeGroup.Young),
                new VoiceInfo("m_default", "默认男声", VoiceGender.Male, "男", AgeGroup.Young),
            ],
            narratorVoiceId: "n1",
            maleVoiceId: "m_default",
            femaleVoiceId: "f1");

        var map = RoleVoiceAssigner.Assign(
            [
                new SpeechRole("甲", RoleGender.Male, AgeGroup.Young),
                new SpeechRole("乙", RoleGender.Male, AgeGroup.Young),
            ],
            catalog);

        Assert.Equal("m_default", map["甲"]);   // 用户在设置里选的男声先给第一个男角色
        Assert.Equal("m_a", map["乙"]);         // 第二个换一个，不重复
    }

    [Fact]
    public void 性别未知不分配交给旁白音色()
    {
        var map = RoleVoiceAssigner.Assign(
            [new SpeechRole("神秘人", RoleGender.Unknown)],
            Catalog());

        Assert.False(map.ContainsKey("神秘人"));
    }

    [Fact]
    public void 同样输入得到同样分配()
    {
        SpeechRole[] roles =
        [
            new("甲", RoleGender.Male, AgeGroup.Young),
            new("乙", RoleGender.Female, AgeGroup.Teen),
            new("丙", RoleGender.Male, AgeGroup.Middle),
        ];

        var first = RoleVoiceAssigner.Assign(roles, Catalog());
        var second = RoleVoiceAssigner.Assign(roles, Catalog());

        Assert.Equal(first, second);
    }

    [Fact]
    public void 角色表与播放队列用同一套音色()
    {
        var script = new SpeechScript(
            [
                new SpeechRole("沈知白", RoleGender.Male, AgeGroup.Senior),
                new SpeechRole("林晚", RoleGender.Female, AgeGroup.Teen),
            ],
            [
                new SpeechSegment(SpeechScript.NarratorSpeaker, "雾起了。", 0),
                new SpeechSegment("沈知白", "别出声。", 4),
                new SpeechSegment("林晚", "谁在那儿？", 9),
                new SpeechSegment("神秘人", "……", 16),
            ]);

        var builder = new SpeechScriptBuilder(Catalog());
        var roster = builder.BuildRoster(script);
        var lines = builder.Build(script, roster);

        foreach (var role in roster.Where(r => !r.IsNarrator))
            Assert.Equal(role.VoiceId, lines.First(l => l.Speaker == role.Speaker).VoiceId);
        // 性别未知、也没进角色表的说话人落回旁白音色
        Assert.Equal("n1", lines.Single(l => l.Speaker == "神秘人").VoiceId);
        Assert.Equal("m_middle", roster.Single(r => r.Speaker == "沈知白").VoiceId);
    }
}
