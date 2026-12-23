using System.Text;
using InkReader.Core.Chaptering;
using InkReader.Core.IO;
using InkReader.Core.Toc;
using Xunit;

namespace InkReader.Core.Tests;

public class ChapterStructureTests
{
    private static ChapterIndex Index(string text)
    {
        using var tf = new TempFile();
        tf.WriteAllText(text, new UTF8Encoding(false));
        return BookLoader.Open(tf.Path).Index;
    }

    [Theory]
    [InlineData("一二三", 123)]
    [InlineData("一〇二", 102)]
    [InlineData("二〇二四", 2024)]
    [InlineData("十二", 12)]
    [InlineData("二十", 20)]
    [InlineData("一百零二", 102)]
    [InlineData("一千二百三十四", 1234)]
    [InlineData("两千零一十", 2010)]
    [InlineData("两万零五", 20005)]
    [InlineData("一万零三", 10003)]
    [InlineData("壹佰零贰", 102)]
    [InlineData("廿一", 21)]
    [InlineData("卅", 30)]
    [InlineData("０１２", 12)]
    [InlineData("123", 123)]
    [InlineData("零", 0)]
    public void Numerals_Parse(string raw, int expected)
    {
        Assert.True(ChapterNumerals.TryParse(raw, out int value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("12.5")]
    [InlineData("1-2")]
    [InlineData("")]
    [InlineData("abc")]
    public void Numerals_Invalid_ReturnFalse(string raw)
    {
        Assert.False(ChapterNumerals.TryParse(raw, out _));
    }

    [Fact]
    public void Headings_RecognizeUnitsNumeralsAndSpecialEntries()
    {
        string text =
            "第一卷 启程\n\n" +
            "第1章 开始\n正文。\n\n" +
            "第１２章 全角\n正文。\n\n" +
            "第一百零三回 大写回目\n正文。\n\n" +
            "第壹佰零肆章 大写数字\n正文。\n\n" +
            "第二〇二话 逐位数字\n正文。\n\n" +
            "第12.5章 解析失败仍是标题\n正文。\n\n" +
            "番外 灯下\n正文。\n\n" +
            "请假条\n正文。\n\n" +
            "完本感言\n正文。\n";

        var index = Index(text);

        // 请假条 / 完本感言 属于非正文文本（由替换净化的作者话折叠识别），不再作为目录章节
        Assert.Equal(new[]
        {
            "第1章 开始", "第１２章 全角", "第一百零三回 大写回目", "第壹佰零肆章 大写数字",
            "第二〇二话 逐位数字", "第12.5章 解析失败仍是标题", "番外 灯下",
        }, index.Chapters.Select(c => c.Title).ToArray());
        Assert.Equal(1, index.Chapters[0].Number);
        Assert.Equal(12, index.Chapters[1].Number);
        Assert.Equal(103, index.Chapters[2].Number);
        Assert.Equal(ChapterUnit.Hui, index.Chapters[2].Unit);
        Assert.Equal(104, index.Chapters[3].Number);
        Assert.Equal(202, index.Chapters[4].Number);
        Assert.Equal(ChapterUnit.Hua, index.Chapters[4].Unit);
        Assert.Null(index.Chapters[5].Number);
        Assert.Equal(ChapterUnit.Zhang, index.Chapters[5].Unit);
        Assert.Null(index.Chapters[6].Number);
        Assert.Null(index.Chapters[6].Unit);

        Assert.Single(index.Groups);
        Assert.Equal("第一卷 启程", index.Groups[0].Title);
        Assert.False(index.Groups[0].IsImplicit);
        Assert.Equal(7, index.Groups[0].ChapterCount);
        Assert.All(index.Chapters, c => Assert.Equal(0, c.GroupIndex));
    }

    [Fact]
    public async Task FullVolumes_GroupChapters_AndExcludeVolumeHeadingsFromBody()
    {
        string text =
            "第一卷 雾起\n\n" +
            "第一章 甲\n卷一正文一。\n\n" +
            "第二章 乙\n卷一正文二。\n\n" +
            "第二卷 山雨\n" +
            "第三章 丙\n卷二正文。\n";

        var index = Index(text);

        Assert.True(index.HasGroups);
        Assert.Equal(2, index.Groups.Count);
        Assert.Equal(new[] { "第一卷 雾起", "第二卷 山雨" }, index.Groups.Select(g => g.Title).ToArray());
        Assert.Equal(new[] { 0, 2 }, index.Groups.Select(g => g.StartChapter).ToArray());
        Assert.Equal(new[] { 2, 1 }, index.Groups.Select(g => g.ChapterCount).ToArray());
        Assert.Equal(3, index.Chapters.Count);
        Assert.Equal(new[] { "第一章 甲", "第二章 乙", "第三章 丙" }, index.Chapters.Select(c => c.Title).ToArray());
        Assert.Equal(new[] { 0, 0, 1 }, index.Chapters.Select(c => c.GroupIndex).ToArray());

        Assert.Equal("第一卷 雾起 · 第一章 甲", index.QualifiedTitle(0));
        Assert.Equal("第二卷 山雨 · 第三章 丙", index.QualifiedTitle(2));

        // 卷头行不进入可阅读正文：上一卷最后一章到卷头为止，下一章从自身标题开始
        using var tf = new TempFile();
        tf.WriteAllText(text, new UTF8Encoding(false));
        var ctx = BookLoader.Open(tf.Path);
        string ch2 = await ctx.LoadChapterTextAsync(1);
        Assert.Contains("卷一正文二", ch2);
        Assert.DoesNotContain("第二卷 山雨", ch2);
        string ch3 = await ctx.LoadChapterTextAsync(2);
        Assert.StartsWith("第三章 丙", ch3);
    }

    [Fact]
    public void PartialVolumes_LeadingChapters_GoToImplicitGroup_AndKeepOrder()
    {
        string text =
            "楔子\n开篇正文。\n\n" +
            "第一章 未分卷甲\n正文。\n\n" +
            "第二章 未分卷乙\n正文。\n\n" +
            "第一卷 正卷\n\n" +
            "第三章 卷一甲\n正文。\n\n" +
            "第四章 卷一乙\n正文。\n\n" +
            "第二卷 卷二\n\n" +
            "第五章 卷二甲\n正文。\n";

        var index = Index(text);

        Assert.Equal(3, index.Groups.Count);
        Assert.True(index.Groups[0].IsImplicit);
        Assert.Equal("未分卷", index.Groups[0].Title);
        Assert.Equal(3, index.Groups[0].ChapterCount);
        Assert.Equal("第一卷 正卷", index.Groups[1].Title);
        Assert.Equal("第二卷 卷二", index.Groups[2].Title);
        Assert.Equal(new[] { 0, 0, 0, 1, 1, 2 }, index.Chapters.Select(c => c.GroupIndex).ToArray());
        Assert.Equal(6, index.Chapters.Count);

        // 未分卷章节不加卷名前缀；原文卷分组加前缀
        Assert.Equal("第一章 未分卷甲", index.QualifiedTitle(1));
        Assert.Equal("第一卷 正卷 · 第三章 卷一甲", index.QualifiedTitle(3));
    }

    [Fact]
    public void EmptyVolumes_ProduceNoGroup_AndDoNotShiftChapterOwnership()
    {
        string text =
            "第一卷 空卷甲\n\n" +
            "第二卷 空卷乙\n\n" +
            "第一卷 实体\n\n" +
            "第一章 甲\n正文。\n\n" +
            "第三卷 末尾空卷\n";

        var index = Index(text);

        Assert.Single(index.Groups);
        Assert.Equal("第一卷 实体", index.Groups[0].Title);
        Assert.Equal(0, index.Groups[0].StartChapter);
        Assert.Equal(1, index.Groups[0].ChapterCount);
        Assert.Equal("第一卷 实体 · 第一章 甲", index.QualifiedTitle(0));
    }

    [Fact]
    public void NoVolumes_StayFlat_NoGroups()
    {
        var index = Index("第一章 甲\n正文。\n\n第二章 乙\n正文。\n");
        Assert.False(index.HasGroups);
        Assert.Empty(index.Groups);
        Assert.All(index.Chapters, c => Assert.Equal(-1, c.GroupIndex));
        Assert.Equal("第一章 甲", index.QualifiedTitle(0));
    }

    [Fact]
    public void DuplicateTitles_AreKept_InFileOrder_WithDistinctIndexes()
    {
        string text =
            "第一卷 甲\n\n" +
            "第一章 无题\n正文一。\n\n" +
            "番外\n正文二。\n\n" +
            "番外\n正文三。\n\n" +
            "第一章 无题\n正文四。\n";

        var index = Index(text);

        Assert.Equal(4, index.Chapters.Count);
        Assert.Equal(new[] { "第一章 无题", "番外", "番外", "第一章 无题" },
            index.Chapters.Select(c => c.Title).ToArray());
        Assert.Equal(new[] { 0, 1, 2, 3 }, index.Chapters.Select(c => c.Index).ToArray());
        Assert.Equal(1, index.Chapters[0].Number);
        Assert.Null(index.Chapters[1].Number);
        Assert.Null(index.Chapters[2].Number);
        Assert.Equal(1, index.Chapters[3].Number);
        Assert.All(index.Chapters, c => Assert.True(c.CharLength > 0));
    }

    [Fact]
    public void VolumeHeadingFollowedImmediatelyByChapter_WithoutBlankLine_IsRecognized()
    {
        string text = "第一卷 起\n第一章 甲\n正文。\n\n第二章 乙\n正文。\n";
        var index = Index(text);
        Assert.Single(index.Groups);
        Assert.Equal(2, index.Chapters.Count);
        Assert.Equal("第一章 甲", index.Chapters[0].Title);
        Assert.Equal("第二章 乙", index.Chapters[1].Title);
    }

    [Fact]
    public void CombinedVolumeAndChapterHeading_OnSameLine_SplitsIntoVolumeAndChapter()
    {
        string text =
            "第一卷 雾起\n\n" +
            "第一章 甲\n正文一。\n\n" +
            "第二卷 山雨第六百四十八章至木灵婴\n正文二。\n\n" +
            "第六百四十九章预兆\n正文三。\n\n" +
            "第二卷 山雨第六百五十章灭族（上）\n正文四。\n";

        var index = Index(text);

        Assert.Equal(2, index.Groups.Count);
        Assert.Equal(new[] { "第一卷 雾起", "第二卷 山雨" }, index.Groups.Select(g => g.Title).ToArray());
        Assert.Equal(new[] { "第一章 甲", "第六百四十八章 至木灵婴", "第六百四十九章 预兆", "第六百五十章 灭族（上）" },
            index.Chapters.Select(c => c.Title).ToArray());
        Assert.Equal(new[] { 0, 1, 1, 1 }, index.Chapters.Select(c => c.GroupIndex).ToArray());
        Assert.Equal(new[] { 1, 648, 649, 650 }, index.Chapters.Select(c => c.Number!.Value).ToArray());
        Assert.Equal("第二卷 山雨 · 第六百四十八章 至木灵婴", index.QualifiedTitle(1));
    }

    [Fact]
    public void MissingChapterMarker_AfterSameVolumePrefix_IsRescuedAsChapter_AndRepeatedVolumeHeadersKeepOneGroup()
    {
        string text =
            "第十卷 魔界之战\n\n" +
            "第一千八百七十四章 甲\n正文一。\n\n" +
            "第十卷 魔界之战1875\n正文二。\n\n" +
            "第十卷 魔界之战人魔之战（二）\n正文三。\n\n" +
            "第十卷\n\n" +
            "第一千八百七十五章 乙\n正文四。\n";

        var index = Index(text);

        Assert.Single(index.Groups);
        Assert.Equal("第十卷 魔界之战", index.Groups[0].Title);
        Assert.Equal(4, index.Groups[0].ChapterCount);
        Assert.Equal(new[] { "第一千八百七十四章 甲", "1875", "人魔之战（二）", "第一千八百七十五章 乙" },
            index.Chapters.Select(c => c.Title).ToArray());
        Assert.All(index.Chapters, c => Assert.Equal(0, c.GroupIndex));
        Assert.All(index.Chapters, c => Assert.True(c.CharLength > 0));
    }

    [Fact]
    public void SentenceLikeVolumeLines_AreNotHeadings_ShortChapterTitleWithPeriodIsKept()
    {
        string text =
            "第一卷 雾起\n\n" +
            "第一章 甲\n正文一。\n\n" +
            "    第三卷内容至此，也修炼完成。\n\n" +
            "第一部作品以男性视角写成。\n\n" +
            "第一千一百三十九章神念附灵。\n正文二。\n";

        var index = Index(text);

        Assert.Single(index.Groups);
        Assert.Equal("第一卷 雾起", index.Groups[0].Title);
        Assert.Equal(new[] { "第一章 甲", "第一千一百三十九章 神念附灵。" },
            index.Chapters.Select(c => c.Title).ToArray());
        Assert.Equal(new[] { 0, 0 }, index.Chapters.Select(c => c.GroupIndex).ToArray());
    }

    [Fact]
    public void ChapterTitles_NormalizeSingleSpace_BetweenNumberAndTitle()
    {
        string text =
            "第一卷 原样卷头\n\n" +
            "第一章山边小村\n正文一。\n\n" +
            "第二章　　全角与多个空格\n正文二。\n\n" +
            "第三章\n正文三。\n\n" +
            "第四章 已有单个空格\n正文四。\n\n" +
            "第五章   半角多个空格\n正文五。\n\n" +
            "番外 灯下\n正文六。\n";

        var index = Index(text);

        Assert.Equal(new[] { "第一卷 原样卷头" }, index.Groups.Select(g => g.Title).ToArray());
        Assert.Equal(new[]
        {
            "第一章 山边小村", "第二章 全角与多个空格", "第三章",
            "第四章 已有单个空格", "第五章 半角多个空格", "番外 灯下",
        }, index.Chapters.Select(c => c.Title).ToArray());
    }

    [Theory]
    [InlineData("尾声里，她跌坐在许七安怀里。")]
    [InlineData("番外对后记是一种补充。")]
    [InlineData("番外会有的，至于内容大家可以期待一下。")]
    [InlineData("请假条：今天有事，请假一天。")]
    [InlineData("请假条")]
    [InlineData("完本感言")]
    [InlineData("上架感言")]
    [InlineData("卷后语")]
    [InlineData("第一卷是京察风云！")]
    [InlineData("第三卷结束了。")]
    [InlineData("第二卷总结")]
    [InlineData("第二卷，国士无双。")]
    [InlineData("第四卷——逐鹿中原，写到这里就结束了。")]
    [InlineData("第九部完）")]
    [InlineData("第十部完）")]
    [InlineData("===第九部总结兼请假===")]
    [InlineData("===十月总结兼求月票（章节已更）===")]
    public void SentencesStartingWithHeadingWords_AreNotHeadings(string line)
    {
        Assert.False(TocRuleEngine.Default.TryMatch(line, out _), $"不应识别为标题：{line}");
    }

    [Theory]
    [InlineData("尾声")]
    [InlineData("尾声（上）")]
    [InlineData("番外一:劫后")]
    [InlineData("番外 灯下")]
    [InlineData("第一卷 启程")]
    [InlineData("第一卷（完）")]
    [InlineData("第三卷")]
    [InlineData("第二卷(完)")]
    public void RealHeadings_StillRecognized(string line)
    {
        Assert.True(TocRuleEngine.Default.TryMatch(line, out _), $"应识别为标题：{line}");
    }

    [Fact]
    public void ProseSentencesAndVolumeTailNotes_DoNotCreateFakeChaptersOrGroups()
    {
        string text =
            "第一章 启程\n正文。\n\n" +
            "尾声里，她跌坐在许七安怀里。\n\n" +
            "番外对后记是一种补充。\n\n" +
            "第一卷是京察风云！\n\n" +
            "第三卷结束了。\n\n" +
            "月末总结\n\n" +
            "月末总结。\n\n" +
            "第二章 风云\n正文。\n";
        var index = Index(text);

        Assert.Equal(new[] { "第一章 启程", "第二章 风云" }, index.Chapters.Select(c => c.Title).ToArray());
        Assert.Empty(index.Groups);
    }

    [Fact]
    public void DecoratedHeadings_AreRecognized_WithDecorationsStripped()
    {
        // 标题两侧带 ===、*** 等装饰符的写法
        string text =
            "===第一章 晨雾===\n正文一。\n\n" +
            "===第二章 风起===\n正文二。\n\n" +
            "***第十章 星标标题***\n正文三。\n\n" +
            "### 第二十章 井号标题 ###\n正文四。\n\n" +
            "===第一百七十章 远方的来信（周一求推荐票月票）===\n正文五。\n";

        var index = Index(text);

        Assert.Equal(new[]
        {
            "第一章 晨雾", "第二章 风起", "第十章 星标标题",
            "第二十章 井号标题", "第一百七十章 远方的来信（周一求推荐票月票）",
        }, index.Chapters.Select(c => c.Title).ToArray());
        Assert.Equal(new[] { 1, 2, 10, 20, 170 }, index.Chapters.Select(c => c.Number!.Value).ToArray());
        Assert.Empty(index.Groups);
    }

    [Fact]
    public void DecoratedVolumeHeading_IsRecognized_AndDecoratedNotesAreNot()
    {
        string text =
            "===第一卷 启程===\n\n" +
            "===第一章 晨雾===\n正文一。\n\n" +
            "===第九部总结兼请假===\n总结正文。\n\n" +
            "===十月总结兼求月票（章节已更）===\n其他正文。\n\n" +
            "===一段旧事（一）===\n番外正文。\n\n" +
            "===第二章 风起===\n正文二。\n\n" +
            "===上架感言===\n感言正文。\n";

        var index = Index(text);

        Assert.Single(index.Groups);
        Assert.Equal("第一卷 启程", index.Groups[0].Title);
        // 「上架感言」属于非正文文本（由替换净化的作者话折叠识别），不再收为目录章节；卷尾总结、月度总结、普通番外不是标题
        Assert.Equal(new[] { "第一章 晨雾", "第二章 风起" },
            index.Chapters.Select(c => c.Title).ToArray());
        Assert.All(index.Chapters, c => Assert.Equal(0, c.GroupIndex));
    }

    [Fact]
    public void VolumeEndMarkers_AreNotVolumeHeadings()
    {
        // 「第X部完）」是部尾标记，不是卷头；也不能把前文拆出伪分组
        string text =
            "第一卷 启程\n\n" +
            "===第一章 晨雾===\n正文一。\n\n" +
            "第九部完）\n\n" +
            "===第九部总结和请假===\n总结正文。\n\n" +
            "===第二章 风起===\n正文二。\n\n" +
            "第十部完）\n\n" +
            "===第三章 继续===\n正文三。\n";

        var index = Index(text);

        Assert.Single(index.Groups);
        Assert.Equal("第一卷 启程", index.Groups[0].Title);
        Assert.Equal(new[] { "第一章 晨雾", "第二章 风起", "第三章 继续" },
            index.Chapters.Select(c => c.Title).ToArray());
        Assert.All(index.Chapters, c => Assert.Equal(0, c.GroupIndex));
    }

    [Fact]
    public async Task InlineRepeatedTitleLine_AfterDecoratedHeading_DoesNotSplitChapter()
    {
        // 装饰标题后紧跟一行重复的纯标题：不拆成两章，章节从重复标题行开始，
        // 正文不再夹带重复标题，装饰标题行也不残留到上一章末尾
        string text =
            "===第一章 启程===\n\n" +
            "第一章 启程\n\n" +
            "少年背起行囊，沿着山路缓缓而上，晨雾未散，远处传来鸡鸣。\n\n" +
            "===第二章 风云===\n\n" +
            "第二章 风云\n\n" +
            "天色渐暗，风雨欲来，村口的灯火一盏盏亮起。\n";

        using var tf = new TempFile();
        tf.WriteAllText(text, new UTF8Encoding(false));
        var book = BookLoader.Open(tf.Path);
        var index = book.Index;

        Assert.Equal(new[] { "第一章 启程", "第二章 风云" }, index.Chapters.Select(c => c.Title).ToArray());
        string c0 = await book.LoadChapterTextAsync(0);
        Assert.StartsWith("第一章 启程", c0.TrimStart());
        Assert.DoesNotContain("===", c0);
        Assert.Contains("少年背起行囊", c0);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(c0, "第一章 启程"));
        string c1 = await book.LoadChapterTextAsync(1);
        Assert.StartsWith("第二章 风云", c1.TrimStart());
        Assert.DoesNotContain("===", c1);
    }

    [Fact]
    public async Task InsertedForeignChapter_BetweenConsecutiveNumbers_IsRemoved()
    {
        // 站点把另一本书的推广章节（「第一章 试读章节」）插进连续编号之间：整段不属于本书
        string foreignBody = LongBody("外");
        string text =
            "===第一百六十四章 远行===\n\n" +
            "正文甲，旅人沿着官道缓缓前行。\n\n" +
            "推荐大神作家：某某\n\n" +
            "第一章 试读章节\n\n" +
            foreignBody + "\n" +
            "===第一百六十五章 渡口===\n\n" +
            "正文乙，船夫在渡口等候。\n\n" +
            "===第一百六十六章 夜雨===\n\n" +
            "正文丙，夜雨落在瓦檐上。\n";

        using var tf = new TempFile();
        tf.WriteAllText(text, new UTF8Encoding(false));
        var book = BookLoader.Open(tf.Path);
        var index = book.Index;

        Assert.Equal(new[] { "第一百六十四章 远行", "第一百六十五章 渡口", "第一百六十六章 夜雨" },
            index.Chapters.Select(c => c.Title).ToArray());
        Assert.Equal(new[] { 164, 165, 166 }, index.Chapters.Select(c => c.Number!.Value).ToArray());
        string c0 = await book.LoadChapterTextAsync(0);
        Assert.Contains("正文甲", c0);
        Assert.DoesNotContain("试读章节", c0);
        Assert.DoesNotContain(foreignBody.Split('\n')[0], c0);
        Assert.Contains("正文乙", await book.LoadChapterTextAsync(1));
    }

    [Fact]
    public void LegitRestartAtPartBoundary_IsKept()
    {
        // 分卷 / 分部重新从第一章编号属于正常结构：第一章后面接第二章而不是上一部末章 + 1，不当作外来插入章节
        string text =
            "===第二百一十三章 归途===\n上一部正文。\n\n" +
            "===第一章 新程===\n" + LongBody("新一部") + "\n" +
            "===第二章 风起===\n" + LongBody("二章") + "\n";

        var index = Index(text);

        Assert.Equal(new[] { "第二百一十三章 归途", "第一章 新程", "第二章 风起" },
            index.Chapters.Select(c => c.Title).ToArray());
        Assert.Equal(new[] { 213, 1, 2 }, index.Chapters.Select(c => c.Number!.Value).ToArray());
    }

    private static string LongBody(string tag, int lines = 5)
    {
        // 以 tag 为种子生成足够长、同 tag 完全一致、不同 tag 互不相似的正文
        uint h = 2166136261;
        foreach (char c in tag) { h ^= c; h *= 16777619; }
        const string pool = "天地玄黄宇宙洪荒日月盈昃辰宿列张寒来暑往秋收冬藏闰余成岁律吕调阳云腾致雨露结为霜金生丽水玉出昆冈剑号巨阙珠称夜光果珍李柰菜重芥姜海咸河淡鳞潜羽翔龙师火帝鸟官人皇始制文字乃服衣裳推位让国有虞陶唐";
        var sb = new StringBuilder();
        for (int i = 0; i < lines; i++)
        {
            sb.Append(tag).Append('：');
            for (int k = 0; k < 45; k++)
            {
                h ^= h << 13; h ^= h >> 17; h ^= h << 5;
                sb.Append(pool[(int)(h % (uint)pool.Length)]);
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    [Fact]
    public async Task DuplicateChapterBlock_OutOfPlaceCopy_Dropped_AndCutFromPreviousChapter()
    {
        // 模拟真实书里的拼接错误：第一卷末尾（第227章后）插进了一份下一卷的第一章副本，
        // 真正的位置在第228章之后。副本正文与原章几乎相同（仅标点差异）。
        string dupA = "第一章 监正的馈赠（大章求月票）\n" + LongBody("副本");
        string dupB = "第一章 监正的馈赠(大章求月票)\n" + LongBody("副本").Replace('：', '，');
        string text =
            "第227章 备胎们的回信\n" + LongBody("甲") + "\n" +
            dupA + "\n" +
            "第228章 抚恤金\n" + LongBody("乙") + "\n" +
            dupB + "\n" +
            "第二章 诈尸\n" + LongBody("丙");

        using var tf = new TempFile();
        tf.WriteAllText(text, new UTF8Encoding(false));
        var book = BookLoader.Open(tf.Path);
        var index = book.Index;

        Assert.Equal(new[] { "第227章 备胎们的回信", "第228章 抚恤金", "第一章 监正的馈赠(大章求月票)", "第二章 诈尸" },
            index.Chapters.Select(c => c.Title).ToArray());
        Assert.Equal(new[] { 227, 228, 1, 2 }, index.Chapters.Select(c => c.Number!.Value).ToArray());
        Assert.Equal(new[] { 0, 1, 2, 3 }, index.Chapters.Select(c => c.Index).ToArray());

        // 插错位置的副本整段不归入前后章节（第227章在后面副本处截断，第228章不包含副本）
        string c0 = await book.LoadChapterTextAsync(0);
        string c1 = await book.LoadChapterTextAsync(1);
        string c2 = await book.LoadChapterTextAsync(2);
        Assert.Contains("甲", c0);
        Assert.DoesNotContain("副本", c0);
        Assert.DoesNotContain("抚恤金", c0);
        Assert.Contains("乙", c1);
        Assert.DoesNotContain("副本", c1);
        Assert.Contains("副本", c2);
        Assert.Contains("第二章 诈尸", await book.LoadChapterTextAsync(3));
    }

    [Fact]
    public async Task DuplicateChapterBlock_BackToBack_OnlyOneCopyKept()
    {
        string copy = "第三章 夜雨\n" + LongBody("夜雨");
        string copy2 = "第三章 夜雨\n" + LongBody("夜雨").Replace('。', '！');
        string text =
            "第一章 启程\n" + LongBody("甲") + "\n" +
            "第二章 风云\n" + LongBody("乙") + "\n" +
            copy + "\n" +
            copy2 + "\n" +
            "第四章 归途\n" + LongBody("丙");

        using var tf = new TempFile();
        tf.WriteAllText(text, new UTF8Encoding(false));
        var book = BookLoader.Open(tf.Path);
        var index = book.Index;

        Assert.Equal(new[] { "第一章 启程", "第二章 风云", "第三章 夜雨", "第四章 归途" },
            index.Chapters.Select(c => c.Title).ToArray());
        Assert.Contains("夜雨", await book.LoadChapterTextAsync(2));
        Assert.DoesNotContain("夜雨", await book.LoadChapterTextAsync(1));   // 第二章在重复的第三章前截断
        Assert.Contains("丙", await book.LoadChapterTextAsync(3));
    }

    [Fact]
    public void SameTitleChapters_WithDifferentBodies_AreAllKept()
    {
        // 同名章节（如分卷后重新从第一章开始）正文不同，不能误判为重复副本
        string text =
            "第一卷 甲\n\n" +
            "第一章 启程\n" + LongBody("甲一") + "\n" +
            "第二章 风云\n" + LongBody("甲二") + "\n" +
            "第二卷 乙\n\n" +
            "第一章 启程\n" + LongBody("乙一") + "\n" +
            "第二章 风云\n" + LongBody("乙二");

        var index = Index(text);

        Assert.Equal(new[] { "第一章 启程", "第二章 风云", "第一章 启程", "第二章 风云" },
            index.Chapters.Select(c => c.Title).ToArray());
        Assert.Equal(2, index.Groups.Count);
        Assert.Equal(new[] { 0, 0, 1, 1 }, index.Chapters.Select(c => c.GroupIndex).ToArray());
        Assert.All(index.Chapters, c => Assert.True(c.CharLength > 100));
    }

    [Fact]
    public void ArabicAndChineseNumbers_MixedInOneBook_AllRecognized()
    {
        string text =
            "第1章 甲\n正文。\n\n" +
            "第2章 乙\n正文。\n\n" +
            "第三章 丙\n正文。\n\n" +
            "第十回 丁\n正文。\n\n" +
            "第１１节 戊\n正文。\n";
        var index = Index(text);
        Assert.Equal(new[] { 1, 2, 3, 10, 11 }, index.Chapters.Select(c => c.Number!.Value).ToArray());
        Assert.Equal(new[] { ChapterUnit.Zhang, ChapterUnit.Zhang, ChapterUnit.Zhang, ChapterUnit.Hui, ChapterUnit.Jie },
            index.Chapters.Select(c => c.Unit!.Value).ToArray());
    }
}
