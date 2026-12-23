using System.Text;
using InkReader.Core.Chaptering;
using InkReader.Core.IO;
using InkReader.Core.Rules;
using InkReader.Core.Toc;
using Xunit;

namespace InkReader.Core.Tests;

public class TocRulesTests
{
    private static ChapterIndex Index(string text, TocRuleEngine? rules = null)
    {
        using var tf = new TempFile();
        tf.WriteAllText(text, new UTF8Encoding(false));
        return BookLoader.Open(tf.Path, rules: rules).Index;
    }

    private static TocRule Rule(string id, string pattern, string template, TocRuleKind kind = TocRuleKind.Chapter) => new()
    {
        Id = id,
        Name = id,
        Kind = kind,
        Pattern = pattern,
        TitleTemplate = template,
        Enabled = true,
        Origin = RuleOrigin.Custom,
    };

    // ---- 内置目录规则库 ----

    [Fact]
    public void 内置目录规则五条且默认全部启用()
    {
        var rules = BuiltinTocRules.CreateDefaults();
        Assert.Equal(5, rules.Count);
        Assert.Equal(BuiltinTocRules.OrderedIds, rules.Select(r => r.Id));
        Assert.All(rules, r =>
        {
            Assert.True(r.Enabled);
            Assert.Equal(RuleOrigin.Builtin, r.Origin);
            Assert.False(string.IsNullOrEmpty(r.Name));
            Assert.False(string.IsNullOrEmpty(r.Pattern));
            Assert.False(string.IsNullOrEmpty(BuiltinTocRules.Describe(r.Id)));
        });
        Assert.Equal(1, rules.Count(r => r.Kind == TocRuleKind.Volume));
        Assert.Equal(TocRuleEngine.Default.Fingerprint, TocRuleEngine.Create(rules).Fingerprint);
    }

    [Theory]
    [InlineData("第一章 山边小村", "第一章 山边小村", ChapterUnit.Zhang, 1)]
    [InlineData("第一章山边小村", "第一章 山边小村", ChapterUnit.Zhang, 1)]
    [InlineData("第１２章 全角", "第１２章 全角", ChapterUnit.Zhang, 12)]
    [InlineData("第一百零三回 大写回目", "第一百零三回 大写回目", ChapterUnit.Hui, 103)]
    [InlineData("第二〇二话 逐位数字", "第二〇二话 逐位数字", ChapterUnit.Hua, 202)]
    [InlineData("第12.5章 解析失败仍是标题", "第12.5章 解析失败仍是标题", ChapterUnit.Zhang, null)]
    [InlineData("Chapter 12 Start", "Chapter 12 Start", null, 12)]
    [InlineData("番外 灯下", "番外 灯下", null, null)]
    [InlineData("===第一章 标题===", "第一章 标题", ChapterUnit.Zhang, 1)]
    public void 内置规则_识别章节与标题归一(string line, string title, ChapterUnit? unit, int? number)
    {
        Assert.True(TocRuleEngine.Default.TryMatch(line, out var result));
        Assert.Equal(TocRuleKind.Chapter, result.Kind);
        Assert.Equal(title, result.Title);
        Assert.Equal(unit, result.Unit);
        Assert.Equal(number, result.Number);
        Assert.Contains(result.RuleId, new[]
        {
            BuiltinTocRules.ChineseChapterId, BuiltinTocRules.EnglishChapterId,
            BuiltinTocRules.SpecialChapterId, BuiltinTocRules.VolumeLineChapterId,
        });
    }

    [Fact]
    public void 内置规则_同行卷章拆出卷前缀与归一后的章标题()
    {
        Assert.True(TocRuleEngine.Default.TryMatch("第五卷名震一方第六百四十八章至木灵婴", out var result));

        Assert.Equal(BuiltinTocRules.VolumeLineChapterId, result.RuleId);
        Assert.Equal(TocRuleKind.Chapter, result.Kind);
        Assert.Equal("第六百四十八章 至木灵婴", result.Title);
        Assert.Equal("第五卷名震一方", result.VolumeTitle);
        Assert.Equal(ChapterUnit.Juan, result.VolumeUnit);
        Assert.Equal(5, result.VolumeNumber);
        Assert.Equal(ChapterUnit.Zhang, result.Unit);
        Assert.Equal(648, result.Number);

        // 省略「第」的同行章标题也保留原样（不硬补「第」）
        Assert.True(TocRuleEngine.Default.TryMatch("第十卷魔界之战一千八百零五章一抓,一拳,一掌", out var second));
        Assert.Equal("一千八百零五章 一抓,一拳,一掌", second.Title);
        Assert.Equal("第十卷魔界之战", second.VolumeTitle);
        Assert.Equal(ChapterUnit.Juan, second.VolumeUnit);
        Assert.Equal(10, second.VolumeNumber);
        Assert.Equal(1805, second.Number);
    }

    [Theory]
    [InlineData("第一卷 启程", "第一卷 启程", ChapterUnit.Juan, 1)]
    [InlineData("===第一卷 启程===", "第一卷 启程", ChapterUnit.Juan, 1)]
    [InlineData("第12部 终局", "第12部 终局", ChapterUnit.Bu, 12)]
    [InlineData("第一卷（完）", "第一卷（完）", ChapterUnit.Juan, 1)]
    public void 内置规则_识别卷头(string line, string title, ChapterUnit unit, int number)
    {
        Assert.True(TocRuleEngine.Default.TryMatch(line, out var result));
        Assert.Equal(BuiltinTocRules.ChineseVolumeId, result.RuleId);
        Assert.Equal(TocRuleKind.Volume, result.Kind);
        Assert.Equal(title, result.Title);
        Assert.Equal(unit, result.Unit);
        Assert.Equal(number, result.Number);
        Assert.Null(result.VolumeTitle);
    }

    [Theory]
    [InlineData("请假条")]
    [InlineData("完本感言")]
    [InlineData("上架感言")]
    [InlineData("卷后语")]
    [InlineData("尾声里，她跌坐在许七安怀里。")]
    [InlineData("第一卷是京察风云！")]
    [InlineData("第三卷结束了。")]
    [InlineData("第二卷总结")]
    [InlineData("第九部完）")]
    [InlineData("===第九部总结兼请假===")]
    public void 内置规则_非正文文本与叙述句不认作标题(string line)
    {
        Assert.False(TocRuleEngine.Default.TryMatch(line, out _), $"不应识别为标题：{line}");
    }

    [Fact]
    public void 内置规则_四十字以上的行不参与匹配()
    {
        string longLine = "第一章 " + new string('长', 40);
        Assert.True(longLine.Length > 40);
        Assert.False(TocRuleEngine.Default.TryMatch(longLine, out _));
    }

    // ---- 自建规则：类型、模板、捕获组、锚定 ----

    [Fact]
    public void 自建章节规则_模板与捕获组生成标题与编号()
    {
        var rule = Rule("custom.bracket", @"^【(?<num>\d+)】(?<title>.+)$", "第${num}章 ${title}");
        var engine = TocRuleEngine.Create([rule]);

        Assert.True(engine.TryMatch("【1】起风", out var result));
        Assert.Equal("custom.bracket", result.RuleId);
        Assert.Equal("第1章 起风", result.Title);
        Assert.Equal(1, result.Number);
        Assert.Equal(TocRuleKind.Chapter, result.Kind);
        Assert.False(engine.TryMatch("普通的一行正文", out _));
        // 正则自动整行锚定：没写 ^ $ 也不会只匹配行内片段
        var bare = TocRuleEngine.Create([Rule("custom.bare", @"第\d+章.*", "${0}")]);
        Assert.True(bare.TryMatch("第3章被删了的写法", out var bareResult));
        Assert.Equal("第3章被删了的写法", bareResult.Title);
        Assert.False(bare.TryMatch("前缀 第3章 后缀", out _));   // 未覆盖整行：整行锚定下不匹配
    }

    [Fact]
    public void 自建规则_模板留空使用整行_空结果回落整行()
    {
        var whole = TocRuleEngine.Create([Rule("custom.whole", @"^\d+[、.．]\s*.+$", "")]);
        Assert.True(whole.TryMatch("12、雨夜", out var r1));
        Assert.Equal("12、雨夜", r1.Title);

        var emptyTemplate = TocRuleEngine.Create([Rule("custom.empty", @"^第(?<num>\d+)节\s*.*$", "${nomatch}")]);
        // ${nomatch} 未匹配时展开为空 → 回落整行原文
        Assert.True(emptyTemplate.TryMatch("第7节 归途", out var r2));
        Assert.Equal("第7节 归途", r2.Title);
    }

    [Fact]
    public void 自建卷规则_类型为卷且不进入章节()
    {
        using var tf = new TempFile();
        tf.WriteAllText("卷上：起风\n正文一。\n\n卷下：落雨\n正文二。\n", new UTF8Encoding(false));
        var engine = TocRuleEngine.Create([Rule("custom.vol", @"^卷(?<num>[上中下])：(?<title>.+)$", "卷${num} ${title}", TocRuleKind.Volume)]);
        var index = BookLoader.Open(tf.Path, rules: engine).Index;

        Assert.True(index.IsVirtual);   // 只有卷规则、没有章节标题 → 虚拟分章
        Assert.Empty(index.Groups);     // 没有章节时卷头不产生空分组
    }

    // ---- 匹配顺序与作用范围 ----

    [Fact]
    public void 匹配顺序_先命中先生效_书规则排在全局规则之前()
    {
        var global = TocProfiles.CreateDefaultGlobal();
        foreach (var r in global.Rules) r.Enabled = false;
        var globalCustom = Rule("custom.global", @"^【(?<num>\d+)】(?<title>.+)$", "全局·${title}");
        global.Rules.Add(globalCustom);
        var book = new TocBookProfile();
        book.Rules.Add(Rule("custom.book", @"^【(?<num>\d+)】(?<title>.+)$", "本书·${title}"));

        var active = TocProfiles.ResolveActive(global, book);
        Assert.Equal(new[] { "custom.book", "custom.global" }, active.Select(r => r.Id));

        var engine = TocRuleEngine.Create(active);
        Assert.True(engine.TryMatch("【1】起风", out var result));
        Assert.Equal("custom.book", result.RuleId);
        Assert.Equal("本书·起风", result.Title);

        // 另一本书没有本书规则：落到全局自建规则
        var other = TocRuleEngine.Create(TocProfiles.ResolveActive(global, new TocBookProfile()));
        Assert.True(other.TryMatch("【1】起风", out var otherResult));
        Assert.Equal("custom.global", otherResult.RuleId);
        Assert.Equal("全局·起风", otherResult.Title);
    }

    [Fact]
    public void 全局规则内_内置规则先于全局自建规则()
    {
        var global = TocProfiles.CreateDefaultGlobal();
        global.Rules.Add(Rule("custom.ch", @"^第一章.*$", "自定义标题"));
        var engine = TocRuleEngine.Create(TocProfiles.ResolveActive(global, null));

        Assert.True(engine.TryMatch("第一章 晨雾", out var result));
        Assert.Equal(BuiltinTocRules.ChineseChapterId, result.RuleId);
        Assert.Equal("第一章 晨雾", result.Title);
    }

    [Fact]
    public void 自建规则不受内置防误判保护约束_内置守卫只随内置规则()
    {
        Assert.False(TocRuleEngine.Default.TryMatch("尾声里，她跌坐在许七安怀里。", out _));
        var custom = TocRuleEngine.Create([Rule("custom.epilogue", @"^尾声里.*。$", "")]);
        Assert.True(custom.TryMatch("尾声里，她跌坐在许七安怀里。", out var result));
        Assert.Equal("尾声里，她跌坐在许七安怀里。", result.Title);
    }

    [Fact]
    public void 非法正则与超时规则在运行期被跳过_不影响后续规则()
    {
        var engine = TocRuleEngine.Create([
            Rule("custom.bad", "([a-z", ""),
            Rule("custom.slow", "^(a+)+$", ""),
            Rule("custom.good", @"^第(?<num>\d+)章\s*(?<title>.*)$", "第${num}章 ${title}"),
        ]);

        Assert.True(engine.TryMatch("第2章 风起", out var result));
        Assert.Equal("custom.good", result.RuleId);
        Assert.Equal("第2章 风起", result.Title);
        Assert.Equal(2, engine.Rules.Count);   // 非法正则规则不进入快照
    }

    [Fact]
    public void 禁用规则不参与匹配也不影响指纹()
    {
        var enabled = Rule("custom.a", @"^A(?<title>.+)$", "A${title}");
        var disabled = Rule("custom.b", @"^B(?<title>.+)$", "B${title}");
        disabled.Enabled = false;

        string fp1 = TocRuleEngine.Create([enabled, disabled]).Fingerprint;
        disabled.Pattern = @"^完全改过的正则$";
        disabled.TitleTemplate = "改过";
        string fp2 = TocRuleEngine.Create([enabled, disabled]).Fingerprint;
        Assert.Equal(fp1, fp2);

        var engine = TocRuleEngine.Create([enabled, disabled]);
        Assert.False(engine.TryMatch("B雨夜", out _));

        disabled.Enabled = true;
        Assert.NotEqual(fp1, TocRuleEngine.Create([enabled, disabled]).Fingerprint);
        enabled.TitleTemplate = "A·${title}";
        Assert.NotEqual(fp1, TocRuleEngine.Create([enabled]).Fingerprint);
    }

    // ---- 测试区 ----

    [Fact]
    public void 测试区_逐行识别预览与状态()
    {
        var rule = Rule("custom.ch", @"^第(?<num>\d+)章\s*(?<title>.+)$", "第${num}章 ${title}");
        var result = TocRuleTester.Test(rule, "第1章 起风\n普通一行\n第2章 落雨\n");
        Assert.Equal(TocRuleTestStatus.Ok, result.Status);
        Assert.Equal(2, result.MatchCount);
        Assert.Equal("章节 · 第1章 起风\n章节 · 第2章 落雨", result.Preview);

        var none = TocRuleTester.Test(rule, "没有命中。");
        Assert.Equal(TocRuleTestStatus.NoMatch, none.Status);
        Assert.Equal(0, none.MatchCount);
        Assert.Equal(string.Empty, none.Preview);

        Assert.Equal(TocRuleTestStatus.EmptySample, TocRuleTester.Test(rule, "").Status);

        var invalid = TocRuleTester.Test(Rule("x", "([a-z", ""), "abc");
        Assert.Equal(TocRuleTestStatus.InvalidPattern, invalid.Status);
        Assert.Contains("无效", invalid.Error);

        var volume = TocRuleTester.Test(Rule("v", @"^卷(?<title>.+)$", "", TocRuleKind.Volume), "卷启程");
        Assert.Equal("卷 · 卷启程", volume.Preview);
    }

    [Fact]
    public void 测试区_灾难性回溯返回超时_非法模板返回模板错误()
    {
        var slow = TocRuleTester.Test(Rule("slow", "^(a+)+$", ""), new string('a', 38) + "b");
        Assert.Equal(TocRuleTestStatus.Timeout, slow.Status);
        Assert.Equal("匹配超时，请简化规则", slow.Error);

        var badTemplate = TocRuleTester.Test(Rule("tpl", @"^(?<num>\d+)$", "${undefined_group}"), "12");
        Assert.Equal(TocRuleTestStatus.InvalidTemplate, badTemplate.Status);
        Assert.StartsWith("标题模板无效", badTemplate.Error);
    }

    // ---- 配置 ----

    [Fact]
    public void 配置_默认五条启用_容错与持久化()
    {
        var profile = TocProfiles.CreateDefaultGlobal();
        Assert.Equal(5, profile.Rules.Count);
        Assert.All(profile.Rules, r => Assert.True(r.Enabled));

        profile.Rules[0].Enabled = false;
        profile.Rules[0].Name = "改过的中文章节";
        profile.Rules.Add(Rule("custom.1", @"^【(?<num>\d+)】(?<title>.+)$", "第${num}章 ${title}"));
        string json = TocProfiles.SaveGlobal(profile);

        var loaded = TocProfiles.LoadGlobal(json);
        Assert.Equal(6, loaded.Rules.Count);
        Assert.False(loaded.Rules[0].Enabled);
        Assert.Equal("改过的中文章节", loaded.Rules[0].Name);
        Assert.Equal("custom.1", loaded.Rules[5].Id);
        Assert.Equal(RuleOrigin.Custom, loaded.Rules[5].Origin);
        for (int i = 0; i < BuiltinTocRules.Count; i++)
            Assert.Equal(BuiltinTocRules.OrderedIds[i], loaded.Rules[i].Id);

        var fallback = TocProfiles.LoadGlobal("{bad");
        Assert.Equal(5, fallback.Rules.Count);
        Assert.All(fallback.Rules, r => Assert.True(r.Enabled));

        // 内置规则的类型固定：即使存储里写错也会被纠正
        string tampered = json.Replace("\"Kind\":\"Chapter\"", "\"Kind\":\"Volume\"");
        var fixedUp = TocProfiles.LoadGlobal(tampered);
        Assert.Equal(BuiltinTocRules.CreateDefault(BuiltinTocRules.ChineseChapterId).Kind, fixedUp.Rules[0].Kind);
    }

    [Fact]
    public void 配置_恢复内置默认保留自建与本书规则_LiveReload()
    {
        var global = TocProfiles.CreateDefaultGlobal();
        global.Rules[0].Enabled = false;
        global.Rules[0].Name = "被改过";
        global.Rules.Add(Rule("custom.keep", @"^X$", ""));
        var book = new TocBookProfile();
        book.Rules.Add(Rule("custom.book", @"^Y$", ""));

        TocProfiles.ResetBuiltinsToEnabled(global);

        Assert.Equal(6, global.Rules.Count);
        Assert.All(global.Rules.Take(5), r => Assert.True(r.Enabled));
        Assert.Equal(BuiltinTocRules.CreateDefault(BuiltinTocRules.ChineseChapterId).Name, global.Rules[0].Name);
        Assert.Equal("custom.keep", global.Rules[5].Id);
        Assert.Single(book.Rules);

        string bookJson = TocProfiles.SaveBook(book);
        var loadedBook = TocProfiles.LoadBook(bookJson);
        Assert.Single(loadedBook.Rules);
        Assert.Equal(RuleOrigin.Custom, loadedBook.Rules[0].Origin);
        Assert.Empty(TocProfiles.LoadBook("{bad").Rules);
    }

    // ---- 索引：规则指纹与命中统计 ----

    [Fact]
    public void 索引记录规则指纹与逐规则命中数()
    {
        string text =
            "第一卷 启程\n\n" +
            "第一章 晨雾\n正文一。\n\n" +
            "第二章 风起\n正文二。\n\n" +
            "番外 灯下\n正文三。\n";
        var index = Index(text);

        Assert.Equal(TocRuleEngine.Default.Fingerprint, index.RulesFingerprint);
        Assert.Equal(2, index.RuleHits[BuiltinTocRules.ChineseChapterId]);
        Assert.Equal(1, index.RuleHits[BuiltinTocRules.ChineseVolumeId]);
        Assert.Equal(1, index.RuleHits[BuiltinTocRules.SpecialChapterId]);
        Assert.DoesNotContain(BuiltinTocRules.EnglishChapterId, index.RuleHits.Keys);
    }

    [Fact]
    public void 自定义规则改变目录结构与指纹_命中数对应规则()
    {
        string text = "【1】起风\n正文一，足够长的正文内容用来避免空章。\n\n【2】落雨\n正文二，足够长的正文内容用来避免空章。\n";
        var custom = Rule("custom.bracket", @"^【(?<num>\d+)】(?<title>.+)$", "第${num}章 ${title}");
        var engine = TocRuleEngine.Create([custom]);
        var index = Index(text, engine);

        Assert.False(index.IsVirtual);
        Assert.Equal(new[] { "第1章 起风", "第2章 落雨" }, index.Chapters.Select(c => c.Title).ToArray());
        Assert.Equal(2, index.RuleHits["custom.bracket"]);
        Assert.Equal(engine.Fingerprint, index.RulesFingerprint);
        Assert.NotEqual(TocRuleEngine.Default.Fingerprint, index.RulesFingerprint);

        // 默认引擎识别不到【N】标题：按无标题书虚拟分章，指纹为默认规则
        var defaultIndex = Index(text);
        Assert.True(defaultIndex.IsVirtual);
        Assert.Empty(defaultIndex.RuleHits);
    }
}
