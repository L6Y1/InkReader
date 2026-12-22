using System.Text;
using InkReader.Core.Cleanup;
using InkReader.Core.IO;
using InkReader.Core.Search;
using Xunit;

namespace InkReader.Core.Tests;

public class CleanupTests
{
    private static List<CleanupRule> AllBuiltins()
    {
        var rules = BuiltinCleanupRules.CreateDefaults();
        foreach (var r in rules) r.Enabled = true;
        return rules;
    }

    private static CleanupEngine Engine(params string[] ids)
    {
        var all = BuiltinCleanupRules.CreateDefaults();
        var picked = new List<CleanupRule>();
        foreach (var r in all)
        {
            if (ids.Length == 0 || ids.Contains(r.Id)) { r.Enabled = true; picked.Add(r); }
        }
        return CleanupEngine.Create(picked);
    }

    // ---- 默认与恒等 ----

    [Fact]
    public void 内置规则共七条且默认全部停用()
    {
        var rules = BuiltinCleanupRules.CreateDefaults();
        Assert.Equal(7, rules.Count);
        Assert.All(rules, r => Assert.False(r.Enabled));
        Assert.All(rules, r => Assert.Equal(CleanupRuleKind.Builtin, r.Kind));
        Assert.All(rules, r => Assert.Equal(CleanupScope.Global, r.Scope));
        Assert.Equal(7, rules.Select(r => r.Id).Distinct().Count());
        Assert.All(rules, r => Assert.False(string.IsNullOrEmpty(BuiltinCleanupRules.Describe(r.Id))));
    }

    [Fact]
    public void 没有启用规则时输出与原文逐字一致()
    {
        var engine = CleanupEngine.Create(BuiltinCleanupRules.CreateDefaults());
        const string raw = "第一章 启程（求月票）\n天才一秒记住本站地址：www.biquge.cc\n他走了（abc.top），然后停下。\n";
        var cleaned = engine.CleanChapter(raw);
        Assert.Equal(raw, cleaned.Text);
        Assert.True(cleaned.Map.IsIdentity);
        Assert.Empty(cleaned.Notes);
        Assert.Empty(cleaned.RuleHits);
        Assert.Equal("第一章 启程（求月票）", engine.CleanTitle("第一章 启程（求月票）").Title);
    }

    // ---- 整行规则 ----

    [Fact]
    public void 站点水印与导航行整行删除且不残留空行()
    {
        var engine = Engine();
        const string raw =
            "第一段正文。\n" +
            "天才一秒记住本站地址：www.biquge.cc\n" +
            "第二段正文。\n" +
            "上一章 返回目录 下一章\n" +
            "第三段正文。\n";
        var cleaned = engine.CleanChapter(raw);
        Assert.Equal("第一段正文。\n第二段正文。\n第三段正文。\n", cleaned.Text);
        Assert.Equal(2, cleaned.DeletedLines);
        Assert.Equal(1, cleaned.RuleHits[BuiltinCleanupRules.WatermarkId]);
        Assert.Equal(1, cleaned.RuleHits[BuiltinCleanupRules.NavigationId]);
        Assert.DoesNotContain("biquge", cleaned.Text);
        Assert.DoesNotContain("上一章", cleaned.Text);
    }

    [Fact]
    public void 翻页残句被删除()
    {
        var engine = Engine();
        const string raw = "正文一句（本章未完，点击下一页继续阅读）。\n";
        var cleaned = engine.CleanChapter(raw);
        Assert.Equal("正文一句。\n", cleaned.Text);
        Assert.Equal(1, cleaned.InlineHits);
        Assert.Equal(1, cleaned.RuleHits[BuiltinCleanupRules.PageBreakId]);
    }

    [Fact]
    public void 匹配前归一化全角字符与零宽字符()
    {
        var engine = Engine();
        // 全角域名 + 零宽字符：整行规则仍能命中
        string raw = "请记住\u200B本站地址：ｗｗｗ．ｂｉｑｕｇｅ．ｃｃ\n正文保留。\n";
        var cleaned = engine.CleanChapter(raw);
        Assert.Equal("正文保留。\n", cleaned.Text);
        Assert.Equal(1, cleaned.DeletedLines);

        // 全角 ＰＳ 开头的作者话也能识别
        var noteEngine = Engine(BuiltinCleanupRules.AuthorNoteId);
        var note = noteEngine.CleanChapter("正文。\nＰＳ：求月票！\n");
        Assert.Single(note.Notes);
    }

    // ---- 行内规则与标点修复 ----

    [Fact]
    public void 行内站名注入删除后前后文连贯()
    {
        var engine = Engine(BuiltinCleanupRules.InlineDomainId);
        var cleaned = engine.CleanChapter("他走了（abc.top），然后停下。\n");
        Assert.Equal("他走了，然后停下。\n", cleaned.Text);
        Assert.Equal(1, cleaned.InlineHits);
    }

    [Fact]
    public void 行内删除后不残留句首逗号与双逗号()
    {
        var engine = Engine(BuiltinCleanupRules.InlineDomainId);

        // 删除点在句首：后面的逗号一并去掉
        var a = engine.CleanChapter("（abc.top），他没回头。\n");
        Assert.Equal("他没回头。\n", a.Text);

        // 中文逗号 + 半角逗号：去掉重复的那个
        var b = engine.CleanChapter("他走了，（abc.top）,然后停下。\n");
        Assert.Equal("他走了，然后停下。\n", b.Text);
    }

    [Fact]
    public void 逗号后删除接句号时逗号让位()
    {
        var engine = Engine(BuiltinCleanupRules.InlineDomainId);
        var cleaned = engine.CleanChapter("他走了，（abc.top）。\n");
        Assert.Equal("他走了。\n", cleaned.Text);
    }

    [Fact]
    public void 行内删除不残留双空格()
    {
        var engine = Engine(BuiltinCleanupRules.InlineDomainId);
        var cleaned = engine.CleanChapter("他走了 （abc.top） 然后停下。\n");
        Assert.DoesNotContain("  ", cleaned.Text);
        Assert.Contains("他走了", cleaned.Text);
        Assert.Contains("然后停下。", cleaned.Text);
    }

    [Fact]
    public void 行内域名删除保留其他原文且偏移回指原文()
    {
        var engine = Engine(BuiltinCleanupRules.InlineDomainId);
        const string raw = "开头文字。\n他说（abc.la）好，继续走。\n结尾。\n";
        var cleaned = engine.CleanChapter(raw);
        Assert.Equal("开头文字。\n他说好，继续走。\n结尾。\n", cleaned.Text);
        Assert.Equal(1, cleaned.InlineHits);

        // 净化文本中的「好」指回原文的「好」
        int cleanIdx = cleaned.Text.IndexOf("好", StringComparison.Ordinal);
        int rawIdx = raw.IndexOf("好", StringComparison.Ordinal);
        Assert.Equal(rawIdx, cleaned.Map.ToRaw(cleanIdx));
        Assert.Equal(cleanIdx, cleaned.Map.ToClean(rawIdx));

        // 被删除区间内的原文下标标记为已删除，且与新文本无交集
        int deletedStart = raw.IndexOf("（abc.la）", StringComparison.Ordinal);
        Assert.True(cleaned.Map.IsDeleted(deletedStart));
        Assert.True(cleaned.Map.IsDeleted(deletedStart + 3));
        Assert.True(cleaned.Map.IntersectsDeleted(deletedStart, deletedStart + 8));
        Assert.False(cleaned.Map.IntersectsDeleted(rawIdx, rawIdx + 1));
    }

    // ---- 重复段落折叠 ----

    [Fact]
    public void 重复段落只合并连续重复且达到最小长度的段落()
    {
        var engine = Engine(BuiltinCleanupRules.DuplicateId);
        const string longPara = "这是一段足够长的重复段落内容，用来测试折叠。";
        string raw =
            "开头。\n" +
            longPara + "\n" +
            "\n" +
            longPara + "\n" +
            longPara + "\n" +
            "哈哈哈\n哈哈哈\n" +
            "中间段落。\n" +
            longPara + "\n" +
            "结尾。\n";
        var cleaned = engine.CleanChapter(raw);
        Assert.Equal(2, cleaned.DuplicateParagraphs);
        Assert.Equal(2, cleaned.RuleHits[BuiltinCleanupRules.DuplicateId]);
        // 连续重复只保留第一份；非连续的同文段落保留；短段不合并
        Assert.Equal(2, CountOccurrences(cleaned.Text, longPara));
        Assert.Equal(2, CountOccurrences(cleaned.Text, "哈哈哈"));
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0, pos = 0;
        while ((pos = text.IndexOf(value, pos, StringComparison.Ordinal)) >= 0) { count++; pos += value.Length; }
        return count;
    }

    // ---- 作者话 ----

    [Fact]
    public void 作者话从首段命中起直到章末合并为一处_中间正文样段落一并归入()
    {
        var engine = Engine(BuiltinCleanupRules.AuthorNoteId);
        const string raw =
            "正文一。\n" +
            "PS：感谢盟主打赏。会加更的。\n" +
            "这章六千字其中三千字是正常更新，另外三千字是盟主加更。\n" +
            "PS：明天早上的更新留到晚上。\n";
        var cleaned = engine.CleanChapter(raw);
        var note = Assert.Single(cleaned.Notes);
        Assert.Equal(3, note.Paragraphs.Count);
        Assert.Equal(0, note.Index);
        Assert.Equal("PS：感谢盟主打赏。会加更的。", raw[note.Paragraphs[0].Start..note.Paragraphs[0].End]);
        Assert.Equal("这章六千字其中三千字是正常更新，另外三千字是盟主加更。", raw[note.Paragraphs[1].Start..note.Paragraphs[1].End]);
        Assert.Equal("PS：明天早上的更新留到晚上。", raw[note.Paragraphs[2].Start..note.Paragraphs[2].End]);
        Assert.Equal(raw.IndexOf("PS：", StringComparison.Ordinal), note.Start);
        Assert.Equal(raw.TrimEnd().Length, note.End);
        Assert.Equal(raw[note.Start..note.End].Count(c => !char.IsWhiteSpace(c)), note.CharCount);
        Assert.Equal(raw, cleaned.Text);      // 作者话只是折叠，不删除
        Assert.Equal(1, cleaned.RuleHits[BuiltinCleanupRules.AuthorNoteId]);

        // PS 之后紧接正文样叙述、最后再出现 PS：按「开头即到章末」属于同一处作者话
        var mid = engine.CleanChapter("正文一。\nPS：感谢支持。\n正文二。\n作者有话说：今天两更。\n正文三。\n");
        var single = Assert.Single(mid.Notes);
        Assert.Equal(4, single.Paragraphs.Count);
        Assert.Equal(mid.Text.TrimEnd().Length, single.End);
    }

    [Theory]
    [InlineData("ps：今天字数最少一万。")]
    [InlineData("PS：今天字数最少一万。")]
    [InlineData("Ps: 今天字数最少一万。")]
    [InlineData("P.S. 今天字数最少一万。")]
    [InlineData("ps 今天字数最少一万。")]
    [InlineData("求月票。")]
    [InlineData("感谢“小海豚的翎小晨”、“大哥带我飞”四位大佬的打赏。")]
    [InlineData("今天请假一天，做细纲！")]
    [InlineData("请假条")]
    public void 作者话识别兼容PS大小写与常见变体(string line)
    {
        var engine = Engine(BuiltinCleanupRules.AuthorNoteId);
        var cleaned = engine.CleanChapter("正文一。\n" + line + "\n正文二。\n");

        var note = Assert.Single(cleaned.Notes);
        // 命中段与它后面直到章末的段落同属一处作者话
        Assert.Equal(2, note.Paragraphs.Count);
        Assert.Equal(line, cleaned.Text[note.Paragraphs[0].Start..note.Paragraphs[0].End]);
        Assert.Equal(cleaned.Text.TrimEnd().Length, note.End);
        Assert.Equal(1, cleaned.RuleHits[BuiltinCleanupRules.AuthorNoteId]);
    }

    [Theory]
    [InlineData("请假之后，许七安坐在马背上，小跑着往许府方向去。")]
    [InlineData("PSP 游戏很好玩，少年低头摆弄着掌机。")]
    [InlineData("作者：黑夜弥天")]
    [InlineData("月票和推荐票都投给我吧。")]
    public void 正文段落不误判为作者话(string line)
    {
        var engine = Engine(BuiltinCleanupRules.AuthorNoteId);
        var cleaned = engine.CleanChapter("正文一。\n" + line + "\n正文二。\n");

        Assert.Empty(cleaned.Notes);
        Assert.False(cleaned.RuleHits.ContainsKey(BuiltinCleanupRules.AuthorNoteId));
    }

    [Fact]
    public void 卷尾总结从起始段起连同其后段落合并到章末为一处作者话()
    {
        var engine = Engine(BuiltinCleanupRules.AuthorNoteId);
        const string raw =
            "正文一。\n" +
            "求月票。\n" +
            "迟来的卷尾总结和更新问题。\n" +
            "第一卷结束了，想一想，还是写一章总结吧。\n" +
            "第二卷，国士无双。\n";
        var cleaned = engine.CleanChapter(raw);

        var note = Assert.Single(cleaned.Notes);
        Assert.Equal(4, note.Paragraphs.Count);
        Assert.Equal("求月票。", raw[note.Paragraphs[0].Start..note.Paragraphs[0].End]);
        Assert.Equal("第二卷，国士无双。", raw[note.Paragraphs[^1].Start..note.Paragraphs[^1].End]);
        Assert.Equal(raw.IndexOf("求月票。", StringComparison.Ordinal), note.Start);
        Assert.Equal(raw.TrimEnd().Length, note.End);
        Assert.Equal(raw[note.Start..note.End].Count(c => !char.IsWhiteSpace(c)), note.CharCount);
        Assert.Equal(1, cleaned.RuleHits[BuiltinCleanupRules.AuthorNoteId]);
        Assert.Equal(raw, cleaned.Text);
    }

    [Fact]
    public void 感言类整章作者话从标题段到章末合并为一处()
    {
        var engine = Engine(BuiltinCleanupRules.AuthorNoteId);
        const string raw =
            "上架感言\n" +
            "这本书终于上架了。\n" +
            "感谢大家一路支持。\n";
        var cleaned = engine.CleanChapter(raw);

        var note = Assert.Single(cleaned.Notes);
        Assert.Equal(3, note.Paragraphs.Count);
        Assert.Equal(0, note.Start);
        Assert.Equal(raw.TrimEnd().Length, note.End);
    }

    [Fact]
    public void 月末总结与第X卷总结作为尾注连同后续段落合并为一处()
    {
        var engine = Engine(BuiltinCleanupRules.AuthorNoteId);
        const string raw =
            "正文一。\n" +
            "ps：提前祝大家儿童节快乐啊。\n" +
            "月末总结\n" +
            "月末总结。\n" +
            "转眼一个月过去了。\n" +
            "然后说说剧情，第一卷京察风云，主场就是京城官场。\n";
        var cleaned = engine.CleanChapter(raw);

        var note = Assert.Single(cleaned.Notes);
        Assert.Equal(5, note.Paragraphs.Count);
        Assert.Equal("ps：提前祝大家儿童节快乐啊。", raw[note.Paragraphs[0].Start..note.Paragraphs[0].End]);
        Assert.Equal(raw.TrimEnd().Length, note.End);
        Assert.Equal(1, cleaned.RuleHits[BuiltinCleanupRules.AuthorNoteId]);

        var volume = engine.CleanChapter("正文二。\n第二卷总结\n这一卷写了很久。\n");
        var volumeNote = Assert.Single(volume.Notes);
        Assert.Equal(2, volumeNote.Paragraphs.Count);
        Assert.Equal(volume.Text.TrimEnd().Length, volumeNote.End);
    }

    [Theory]
    [InlineData("第一卷是京察风云！")]
    [InlineData("第三卷结束了。")]
    public void 以第X卷开头的叙述句不误判为作者话(string line)
    {
        var engine = Engine(BuiltinCleanupRules.AuthorNoteId);
        var cleaned = engine.CleanChapter("正文一。\n" + line + "\n正文二。\n");
        Assert.Empty(cleaned.Notes);
    }

    [Theory]
    [InlineData("月末总结")]
    [InlineData("第二卷总结")]
    public void 月度与卷尾总结标题识别为尾注作者话(string line)
    {
        var engine = Engine(BuiltinCleanupRules.AuthorNoteId);
        var cleaned = engine.CleanChapter("正文一。\n" + line + "\n后续总结正文。\n");
        var note = Assert.Single(cleaned.Notes);
        Assert.Equal(2, note.Paragraphs.Count);
        Assert.Equal(cleaned.Text.TrimEnd().Length, note.End);
    }

    [Fact]
    public void 旧版保存的作者话规则自动升级_用户自定义正则不被覆盖()
    {
        // 旧版默认值：修订号 0（旧版 JSON 没有该字段）
        var legacy = CleanupProfiles.CreateDefaultGlobal();
        legacy.BuiltinRevision = 0;
        legacy.Rules.First(r => r.Id == BuiltinCleanupRules.AuthorNoteId).Pattern =
            BuiltinCleanupRules.LegacyAuthorNotePattern;
        string legacyJson = CleanupProfiles.SaveGlobal(legacy)
            .Replace("\"BuiltinRevision\":0,", string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("BuiltinRevision", legacyJson, StringComparison.Ordinal);

        var upgraded = CleanupProfiles.LoadGlobal(legacyJson);
        Assert.Equal(BuiltinCleanupRules.DefaultAuthorNotePattern,
            upgraded.Rules.First(r => r.Id == BuiltinCleanupRules.AuthorNoteId).Pattern);
        Assert.Equal(BuiltinCleanupRules.CurrentRevision, upgraded.BuiltinRevision);

        // 修订 2 的默认值（上一版保存）也升级到当前默认
        var rev2 = CleanupProfiles.CreateDefaultGlobal();
        rev2.BuiltinRevision = 2;
        rev2.Rules.First(r => r.Id == BuiltinCleanupRules.AuthorNoteId).Pattern =
            BuiltinCleanupRules.Revision2AuthorNotePattern;
        var upgraded2 = CleanupProfiles.LoadGlobal(CleanupProfiles.SaveGlobal(rev2));
        Assert.Equal(BuiltinCleanupRules.DefaultAuthorNotePattern,
            upgraded2.Rules.First(r => r.Id == BuiltinCleanupRules.AuthorNoteId).Pattern);
        Assert.Equal(BuiltinCleanupRules.CurrentRevision, upgraded2.BuiltinRevision);

        // 用户改过作者话正则：保留自定义，不被新版默认值覆盖
        var custom = CleanupProfiles.CreateDefaultGlobal();
        custom.BuiltinRevision = 0;
        const string mine = @"^\s*作者君：";
        custom.Rules.First(r => r.Id == BuiltinCleanupRules.AuthorNoteId).Pattern = mine;
        var kept = CleanupProfiles.LoadGlobal(CleanupProfiles.SaveGlobal(custom));
        Assert.Equal(mine, kept.Rules.First(r => r.Id == BuiltinCleanupRules.AuthorNoteId).Pattern);
        Assert.Equal(BuiltinCleanupRules.CurrentRevision, kept.BuiltinRevision);
    }

    // ---- 标题清洗 ----

    [Theory]
    [InlineData("第1234章 夜雨（求月票）", "第1234章 夜雨")]
    [InlineData("第12章 启程(二合一)", "第12章 启程")]
    [InlineData("第3章 开始【求订阅】", "第3章 开始")]
    [InlineData("第4章 风波 第2更", "第4章 风波 第2更")]
    public void 标题求票与更新后缀被清除(string input, string expected)
    {
        var engine = Engine(BuiltinCleanupRules.TitleSuffixId);
        var result = engine.CleanTitle(input);
        Assert.Equal(expected, result.Title);
        Assert.Equal(expected != input, result.Changed);
        if (expected != input) Assert.True(result.MatchCount >= 1);
    }

    [Fact]
    public void 标题清洗保留未匹配的全角字符与零宽字符()
    {
        var engine = Engine(BuiltinCleanupRules.TitleSuffixId);
        var result = engine.CleanTitle("第1章 ＡＢＣ　夜雨（求月票）");
        Assert.Equal("第1章 ＡＢＣ　夜雨", result.Title);
        Assert.True(result.Changed);

        var unchanged = engine.CleanTitle("第2章 平静的一天");
        Assert.Equal("第2章 平静的一天", unchanged.Title);
        Assert.False(unchanged.Changed);
        Assert.Equal(0, unchanged.MatchCount);
    }

    // ---- 配置与作用域 ----

    [Fact]
    public void 配置可往返保存并容错缺省()
    {
        var profile = CleanupProfiles.CreateDefaultGlobal();
        Assert.Equal(CleanupConfirmState.Pending, profile.Confirmation);
        Assert.False(profile.MasterEnabled);
        Assert.Equal(7, profile.Rules.Count);

        profile.Confirmation = CleanupConfirmState.Confirmed;
        profile.MasterEnabled = true;
        profile.Rules[0].Enabled = true;
        profile.Rules[0].Name = "改过的名称";
        profile.Rules.Add(new CleanupRule
        {
            Id = "custom.1", Name = "自建", Kind = CleanupRuleKind.Custom, Target = CleanupTarget.Body,
            Scope = CleanupScope.Global, Pattern = "本书由[^\\n]{0,20}首发", Replacement = "", Enabled = true,
        });
        string json = CleanupProfiles.SaveGlobal(profile);
        var loaded = CleanupProfiles.LoadGlobal(json);
        Assert.Equal(CleanupConfirmState.Confirmed, loaded.Confirmation);
        Assert.True(loaded.MasterEnabled);
        Assert.Equal("改过的名称", loaded.Rules[0].Name);
        Assert.True(loaded.Rules[0].Enabled);
        Assert.Equal(8, loaded.Rules.Count);
        Assert.Equal("custom.1", loaded.Rules[7].Id);
        // 内置规则顺序固定为定义顺序
        for (int i = 0; i < BuiltinCleanupRules.Count; i++)
            Assert.Equal(BuiltinCleanupRules.OrderedIds[i], loaded.Rules[i].Id);

        // 空 / 坏 JSON 回到默认
        Assert.Equal(7, CleanupProfiles.LoadGlobal(null).Rules.Count);
        Assert.Equal(CleanupConfirmState.Pending, CleanupProfiles.LoadGlobal("{bad").Confirmation);
    }

    [Fact]
    public void 生效规则遵守总开关与作用域()
    {
        var global = CleanupProfiles.CreateDefaultGlobal();
        var book = new CleanupBookProfile();
        global.Rules[0].Enabled = true;

        // 总开关关闭：任何规则都不生效
        Assert.Empty(CleanupProfiles.ResolveActive(global, book, 1));

        global.MasterEnabled = true;
        Assert.Single(CleanupProfiles.ResolveActive(global, book, 1));

        // 仅当前书的自建规则绑定书籍 id
        global.Rules.Add(new CleanupRule
        {
            Id = "custom.book", Name = "仅本书", Kind = CleanupRuleKind.Custom, Scope = CleanupScope.Book,
            BookId = 1, Pattern = "^广告$", Enabled = true,
        });
        book.Rules.Add(new CleanupRule
        {
            Id = "learned.1", Name = "本书水印", Kind = CleanupRuleKind.Learned, Scope = CleanupScope.Book,
            Pattern = "^水印$", Enabled = true,
        });

        Assert.Equal(3, CleanupProfiles.ResolveActive(global, book, 1).Count);
        Assert.Equal(2, CleanupProfiles.ResolveActive(global, book, 2).Count);  // 书 2 不生效仅书 1 的规则，也不含书 1 的本书规则
        Assert.Equal(7, CleanupProfiles.RulesForBook(global, 2).Count);          // 书 2 看不到绑定书 1 的自建规则（仅 7 条内置）
        Assert.Equal(8, CleanupProfiles.RulesForBook(global, 1).Count);
    }

    [Fact]
    public void 恢复内置默认会重置七条并启用且保留自建规则()
    {
        var profile = CleanupProfiles.CreateDefaultGlobal();
        profile.Rules[0].Enabled = true;
        profile.Rules[0].Name = "被改过";
        profile.Rules.Add(new CleanupRule { Id = "custom.1", Name = "自建", Kind = CleanupRuleKind.Custom, Enabled = true });
        profile.Confirmation = CleanupConfirmState.Skipped;

        CleanupProfiles.ResetBuiltinsToEnabled(profile);
        Assert.Equal(CleanupConfirmState.Confirmed, profile.Confirmation);
        Assert.Equal(8, profile.Rules.Count);
        Assert.All(profile.Rules.Take(7), r => Assert.True(r.Enabled));
        Assert.Equal(BuiltinCleanupRules.CreateDefault(BuiltinCleanupRules.WatermarkId).Name, profile.Rules[0].Name);
        Assert.Equal("custom.1", profile.Rules[7].Id);
    }

    // ---- 规则测试区 ----

    [Fact]
    public void 规则测试区返回匹配数与替换预览()
    {
        var rule = new CleanupRule
        {
            Id = "custom.t", Name = "自建", Kind = CleanupRuleKind.Custom, Target = CleanupTarget.Body,
            Pattern = "本书由[^\\n]{0,20}首发", Replacement = "", Enabled = true,
        };
        var result = CleanupRuleTester.Test(rule, "本书由某某小说网首发\n正文。");
        Assert.Equal(CleanupRuleTestStatus.Ok, result.Status);
        Assert.Equal(1, result.MatchCount);
        Assert.Equal("正文。", result.Preview.Replace("\n", string.Empty).Trim());

        var none = CleanupRuleTester.Test(rule, "没有命中。");
        Assert.Equal(CleanupRuleTestStatus.NoMatch, none.Status);
        Assert.Equal("没有命中。", none.Preview);

        var empty = CleanupRuleTester.Test(rule, "");
        Assert.Equal(CleanupRuleTestStatus.EmptySample, empty.Status);

        var invalid = CleanupRuleTester.Test(WithPattern(rule, "([a-z"), "abc");
        Assert.Equal(CleanupRuleTestStatus.InvalidPattern, invalid.Status);
        Assert.Contains("无效", invalid.Error);

        var blank = CleanupRuleTester.Test(WithPattern(rule, ""), "abc");
        Assert.Equal(CleanupRuleTestStatus.InvalidPattern, blank.Status);
    }

    private static CleanupRule WithPattern(CleanupRule rule, string pattern)
    {
        var clone = rule.Clone();
        clone.Pattern = pattern;
        return clone;
    }

    [Fact]
    public void 规则测试区对灾难性回溯返回超时()
    {
        var rule = new CleanupRule
        {
            Id = "custom.slow", Name = "慢规则", Kind = CleanupRuleKind.Custom,
            Pattern = "^(a+)+$", Replacement = "", Enabled = true,
        };
        var result = CleanupRuleTester.Test(rule, new string('a', 40) + "b");
        Assert.Equal(CleanupRuleTestStatus.Timeout, result.Status);
        Assert.Equal("匹配超时，请简化规则", result.Error);
    }

    [Fact]
    public void 规则测试区对作者话与重复段落内置规则给出折叠预览()
    {
        var note = BuiltinCleanupRules.CreateDefault(BuiltinCleanupRules.AuthorNoteId);
        note.Enabled = true;
        var noteResult = CleanupRuleTester.Test(note, "正文。\nPS：求月票！\n");
        Assert.Equal(CleanupRuleTestStatus.Ok, noteResult.Status);
        Assert.Contains("作者话", noteResult.Preview);
        Assert.Contains("点按展开", noteResult.Preview);

        var dup = BuiltinCleanupRules.CreateDefault(BuiltinCleanupRules.DuplicateId);
        string p = "这是一段足够长的重复段落，用来测试折叠。";
        var dupResult = CleanupRuleTester.Test(dup, p + "\n" + p + "\n");
        Assert.Equal(CleanupRuleTestStatus.Ok, dupResult.Status);
        Assert.Equal(1, dupResult.MatchCount);
        Assert.Equal(p + "\n", dupResult.Preview.Replace("\r", string.Empty));
    }

    // ---- 搜索过滤 ----

    [Fact]
    public async Task 搜索过滤被删除区间的命中但保留作者话命中()
    {
        string text =
            "第一章 启程（求月票）\n" +
            "天才一秒记住本站地址：www.biquge.cc\n" +
            "月票和推荐票都投给我吧。\n" +
            "PS：求月票，感谢支持！\n" +
            "正文里没有那个词。\n";
        using var tf = new TempFile();
        tf.WriteAllText(text, new UTF8Encoding(false));
        var book = BookLoader.Open(tf.Path);
        var engine = Engine();

        var searcher = new StreamSearcher();
        var hits = new List<SearchHit>();
        await foreach (var hit in searcher.SearchAsync(book, "月票", cleanup: engine)) hits.Add(hit);

        // 标题后缀与作者话中的「月票」保留，被删除水印行里的「一秒记住」不含月票；
        // 含「月票」的正文与作者话行都应命中：标题 1 + 正文 1 + 作者话 1 = 3
        Assert.Equal(3, hits.Count);
        Assert.All(hits, h => Assert.Equal("月票", text.Substring((int)h.GlobalCharOffset, 2)));

        var domainHits = new List<SearchHit>();
        await foreach (var hit in searcher.SearchAsync(book, "biquge", cleanup: engine)) domainHits.Add(hit);
        Assert.Empty(domainHits);

        // 不传净化引擎时保持原行为（命中水印行）
        var rawHits = new List<SearchHit>();
        await foreach (var hit in searcher.SearchAsync(book, "biquge")) rawHits.Add(hit);
        Assert.Single(rawHits);
    }

    // ---- 后台扫描 ----

    [Fact]
    public async Task 扫描统计与候选水印()
    {
        var sb = new StringBuilder();
        const string watermark = "天才一秒记住本站地址：www.biquge.cc";
        for (int c = 1; c <= 5; c++)
        {
            sb.AppendLine($"第{c}章 标题（求月票）");
            sb.AppendLine(watermark);
            sb.AppendLine("少年缓步而行，晨雾未散，村落升起炊烟，他抬头看见云层聚拢，雨意将至。");
            sb.AppendLine("少年缓步而行，晨雾未散，村落升起炊烟，他抬头看见云层聚拢，雨意将至。");
            sb.AppendLine("他走了（abc.top），然后停下。");
            sb.AppendLine("PS：求月票，感谢书友们的推荐票！");
            sb.AppendLine();
        }
        using var tf = new TempFile();
        tf.WriteAllText(sb.ToString(), new UTF8Encoding(false));
        var book = BookLoader.Open(tf.Path);
        var engine = Engine();

        var progress = new List<CleanupScanProgress>();
        var report = await CleanupBookScanner.ScanAsync(book, engine,
            progress: new SyncProgress<CleanupScanProgress>(progress.Add));

        Assert.Equal(5, report.Chapters);
        Assert.Equal(5, report.DeletedLines);       // 每章一行水印
        Assert.Equal(5, report.InlineHits);          // 每章一处行内站名
        Assert.Equal(5, report.DuplicateParagraphs); // 每章一段重复正文
        Assert.Equal(5, report.AuthorNotes);         // 每章一处作者话
        Assert.Equal(5, report.TitleCleaned);        // 每章标题清除（求月票）
        Assert.Equal(5, report.RuleHits[BuiltinCleanupRules.WatermarkId]);
        Assert.Equal(5, report.RuleHits[BuiltinCleanupRules.TitleSuffixId]);
        Assert.Equal(5, progress.Count);
        Assert.Equal(5, progress[^1].Done);

        // 水印行已被启用的整行规则处理，不再作为候选；章首章题每章不同不成候选
        Assert.DoesNotContain(report.Candidates, c => c.Text.Contains("biquge"));

        // 停用水印规则后学习到候选水印
        var noWatermarkRule = Engine(BuiltinCleanupRules.InlineDomainId, BuiltinCleanupRules.AuthorNoteId);
        var learned = await CleanupBookScanner.ScanAsync(book, noWatermarkRule);
        var candidate = Assert.Single(learned.Candidates, c => c.Text == watermark);
        Assert.Equal(5, candidate.Chapters);
        Assert.Equal(5, candidate.TotalChapters);

        // 忽略后不再返回
        var ignored = await CleanupBookScanner.ScanAsync(book, noWatermarkRule,
            [CleanupBookScanner.CandidateKey(watermark)]);
        Assert.DoesNotContain(ignored.Candidates, c => c.Text == watermark);
    }

    [Fact]
    public async Task 候选水印学习跳过章末作者话_继续向内识别真正水印行()
    {
        const string tailWatermark = "书友群 627183 欢迎加入";
        var sb = new StringBuilder();
        for (int c = 1; c <= 5; c++)
        {
            sb.AppendLine($"第{c}章 标题");
            sb.AppendLine($"少年缓步而行，第{c}章的正文各不相同，晨雾未散，村落升起炊烟。");
            sb.AppendLine(tailWatermark);
            sb.AppendLine("PS：求月票，感谢支持！");
            sb.AppendLine("作者有话说：明天有事请假一天。");
            sb.AppendLine();
        }
        using var tf = new TempFile();
        tf.WriteAllText(sb.ToString(), new UTF8Encoding(false));
        var book = BookLoader.Open(tf.Path);
        var report = await CleanupBookScanner.ScanAsync(book, Engine());

        var candidate = Assert.Single(report.Candidates, c => c.Text == tailWatermark);
        Assert.Equal(5, candidate.Chapters);
        Assert.DoesNotContain(report.Candidates, c => c.Text.StartsWith("PS：", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Candidates, c => c.Text.StartsWith("作者有话说", StringComparison.Ordinal));
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
