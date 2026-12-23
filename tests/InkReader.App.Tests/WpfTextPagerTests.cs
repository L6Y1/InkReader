using System.Windows.Media;
using InkReader.App.Text;
using InkReader.Core.Paging;
using InkReader.Core.Settings;

namespace InkReader.App.Tests;

public class WpfTextPagerTests
{
    private static readonly FontFamily TestFont = new("Microsoft YaHei UI, DengXian, SimSun");
    private const double PixelsPerDip = 1.0;

    private static WpfTextPager CreatePager(double fontSize = 18, double lineSpacing = 1.45,
        double maxWidth = 700, double contentHeight = 600,
        ParagraphIndentMode indentMode = ParagraphIndentMode.UniformTwoChars)
        => new(TestFont, fontSize, lineSpacing, maxWidth, contentHeight, PixelsPerDip, indentMode);

    private static string BuildChapter(int chars = 12000)
    {
        var sb = new System.Text.StringBuilder();
        while (sb.Length < chars)
            sb.Append("少年缓步而行，晨雾未散，村落升起炊烟。他抬起头看见云层聚拢，雨意将至。")
              .AppendLine();
        return sb.ToString();
    }

    [Fact]
    public void Paginate_SkipLeadingTitle_DecoratedHeadingLineNotLaidOut()
    {
        // 装饰标题：正文首行是「===第一章 标题===」，与页首标题重复，不再排版进正文
        var pager = CreatePager();
        string chapter = "===第一章 晨雾===\n正文一，晨雾未散。\n\n正文二。\n";
        var pages = pager.Paginate(chapter, 0, "===第一章 晨雾===");

        var lines = pages.SelectMany(p => WpfTextPager.GetLayout(p) ?? []).Select(l => l.Text).ToList();
        Assert.DoesNotContain(lines, t => t.Contains("===", StringComparison.Ordinal));
        Assert.Contains(lines, t => t.Contains("正文一", StringComparison.Ordinal));
        Assert.Contains(lines, t => t.Contains("正文二", StringComparison.Ordinal));
    }

    [Fact]
    public void Paginate_PagesCoverWholeChapter()
    {
        string chapter = BuildChapter();
        var pager = CreatePager();
        var pages = pager.Paginate(chapter, 0);

        Assert.NotEmpty(pages);
        Assert.Equal(chapter, string.Concat(pages.Select(p => p.Text)));
        for (int i = 0; i < pages.Count; i++)
        {
            Assert.Equal(i, pages[i].PageIndex);
            Assert.Equal(pages.Take(i).Sum(p => p.Text.Length), pages[i].StartCharOffset);
        }
    }

    [Fact]
    public void Paginate_LongChapter_ProducesMultiplePages()
    {
        var pager = CreatePager();
        var pages = pager.Paginate(BuildChapter(12000), 0);
        Assert.True(pages.Count >= 10, $"应产生多页，实际 {pages.Count}");
        Assert.All(pages.Skip(1), p => Assert.NotEqual(0, p.Text.Length));
    }

    [Fact]
    public void Paginate_EachPageFitsContentHeight()
    {
        double contentHeight = 600;
        var pager = CreatePager(contentHeight: contentHeight);
        string chapter = BuildChapter();
        var pages = pager.Paginate(chapter, 0);

        var typeface = new Typeface(TestFont, System.Windows.FontStyles.Normal,
            System.Windows.FontWeights.Normal, System.Windows.FontStretches.Normal);
        // 行高语义与 CSS line-height 对齐：字号 × 倍数（段间距默认 0，此处不计）
        double lineHeight = 18 * 1.45;

        foreach (var page in pages)
        {
            // 用与渲染层一致的折行逻辑复核：每页渲染行数 × 行高不得超过页高
            double used = 0;
            int offset = 0, paragraphIndex = 0;
            while (offset < page.Text.Length)
            {
                int nl = page.Text.IndexOf('\n', offset);
                string para = nl >= 0 ? page.Text[offset..nl] : page.Text[offset..];
                double indent = paragraphIndex == 0 && page.StartsMidParagraph ? 0 : pager.IndentWidth;
                int lines = TextLayoutEngine.WrapParagraph(para, typeface, 18, PixelsPerDip, 700, indent).Count;
                used += lines * lineHeight;
                offset += para.Length + (nl >= 0 ? 1 : 0);
                paragraphIndex++;
            }
            Assert.True(used <= contentHeight + 0.5,
                $"页 {page.PageIndex} 高度 {used:0} 超出页高 {contentHeight}");
        }
    }

    [Fact]
    public void Paginate_PageBreakMidParagraph_SetsFlag()
    {
        // 一个超长段落（无换行），必然跨页续接
        string longParagraph = string.Join("", Enumerable.Repeat("这是一段极长且没有换行符的正文，用来测试跨页续接标志位。", 200));
        var pager = CreatePager();
        var pages = pager.Paginate(longParagraph, 0);

        Assert.False(pages[0].StartsMidParagraph);
        Assert.All(pages.Skip(1), p => Assert.True(p.StartsMidParagraph));
    }

    [Fact]
    public void WrapParagraph_AvoidsClosingPunctuationAtLineStart()
    {
        var typeface = new Typeface(TestFont, System.Windows.FontStyles.Normal,
            System.Windows.FontWeights.Normal, System.Windows.FontStretches.Normal);
        // 构造：填充至接近行宽后紧跟一个句号
        string para = string.Concat(Enumerable.Repeat("填充字数测试", 60)) + "。";
        var lines = TextLayoutEngine.WrapParagraph(para, typeface, 18, PixelsPerDip, 360);
        foreach (var line in lines.Skip(1))
            Assert.False(line.Length > 0 && "，。；：？！、".Contains(line[0]),
                $"行首出现收尾标点：{line[..Math.Min(8, line.Length)]}");
    }

    [Fact]
    public void Paginate_EmptyChapter_SingleEmptyPage()
    {
        var pager = CreatePager();
        var pages = pager.Paginate(string.Empty, 0);
        var page = Assert.Single(pages);
        Assert.Equal(string.Empty, page.Text);
    }

    [Fact]
    public void Paginate_UniformIndent_RemovesOriginalLeadingWhitespaceAndAppliesTwoChars()
    {
        // 每段自带的缩进各不相同：两个全角空格、四个半角空格、Tab、无空白
        string chapter = "　　第一段正文。\n    第二段正文。\n\t第三段正文。\n第四段正文。";
        var pager = CreatePager();
        var pages = pager.Paginate(chapter, 0);
        var lines = WpfTextPager.GetLayout(Assert.Single(pages))!;

        Assert.Equal(4, lines.Count);
        foreach (var line in lines)
        {
            Assert.Equal(2 * 18, line.Indent, 3);
            Assert.False(line.Text.Length > 0 && char.IsWhiteSpace(line.Text[0]),
                $"统一缩进模式不应保留段首空白：\"{line.Text}\"");
        }
        Assert.Equal("第一段正文。", lines[0].Text);
        Assert.Equal("第二段正文。", lines[1].Text);
        Assert.Equal("第三段正文。", lines[2].Text);
        Assert.Equal("第四段正文。", lines[3].Text);

        // 页切片仍是完整原文（朗读 / 书签 / 全书偏移依赖原文下标）
        Assert.Equal(chapter, string.Concat(pages.Select(p => p.Text)));
        Assert.Equal(chapter.IndexOf('第'), lines[0].SourceStart);
        Assert.Equal(chapter.IndexOf("第二段", StringComparison.Ordinal), lines[1].SourceStart);
    }

    [Fact]
    public void Paginate_SourceIndent_KeepsOriginalWhitespaceWithoutExtraIndent()
    {
        string chapter = "　　第一段正文。\n    第二段正文。\n第三段正文。";
        var pager = CreatePager(indentMode: ParagraphIndentMode.Source);
        var pages = pager.Paginate(chapter, 0);
        var lines = WpfTextPager.GetLayout(Assert.Single(pages))!;

        Assert.Equal(3, lines.Count);
        Assert.All(lines, line => Assert.Equal(0, line.Indent, 6));
        Assert.Equal("　　第一段正文。", lines[0].Text);
        Assert.Equal("    第二段正文。", lines[1].Text);
        Assert.Equal("第三段正文。", lines[2].Text);
        Assert.Equal(chapter, string.Concat(pages.Select(p => p.Text)));
    }

    [Fact]
    public void Paginate_UniformIndent_TrimsOnlyFirstLineAndContinuesWithoutIndent()
    {
        // 段落足够长以折成多行：只有视觉首行缩进 2 字，续行缩进 0
        string paragraph = "　　" + string.Concat(Enumerable.Repeat("这是用来验证折行续行不缩进的正文。", 12));
        var pager = CreatePager(maxWidth: 300, contentHeight: 600);
        var pages = pager.Paginate(paragraph, 0);
        var lines = WpfTextPager.GetLayout(pages[0])!;

        Assert.True(lines.Count > 1, "应折成多行");
        Assert.Equal(2 * 18, lines[0].Indent, 3);
        Assert.False(char.IsWhiteSpace(lines[0].Text[0]));
        Assert.All(lines.Skip(1), line => Assert.Equal(0, line.Indent, 6));
        Assert.Equal(paragraph.TrimStart(), string.Concat(lines.Select(l => l.Text)));
    }

    [Fact]
    public void Paginate_UniformIndent_PageBreakAtTrimmedParagraphKeepsSliceContinuous()
    {
        // 每段一行（宽 700 足够容纳短句），页高 36 = 2 行；第 3 段带原文缩进且正好在页首切页
        string chapter = "甲段。\n乙段。\n　　丙段。\n　　丁段。";
        var pager = CreatePager(fontSize: 18, lineSpacing: 1.0, maxWidth: 700, contentHeight: 36,
            indentMode: ParagraphIndentMode.UniformTwoChars);
        var pages = pager.Paginate(chapter, 0);

        Assert.Equal(2, pages.Count);
        Assert.Equal(chapter, string.Concat(pages.Select(p => p.Text)));
        Assert.StartsWith("　　丙段。", pages[1].Text);
        var lines = WpfTextPager.GetLayout(pages[1])!;
        // 页首段落的视觉行跳过原文缩进，但源坐标指回页内的「丙」字（下标 2）
        Assert.Equal("丙段。", lines[0].Text);
        Assert.Equal(2 * 18, lines[0].Indent, 3);
        Assert.Equal(2, lines[0].SourceStart);
        Assert.Equal("丁段。", lines[1].Text);
        Assert.Equal(2 * 18, lines[1].Indent, 3);
        Assert.Equal(pages[1].Text.IndexOf("丁段", StringComparison.Ordinal), lines[1].SourceStart);
    }
}
