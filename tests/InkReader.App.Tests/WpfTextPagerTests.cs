using System.Windows.Media;
using InkReader.App.Text;
using InkReader.Core.Paging;

namespace InkReader.App.Tests;

public class WpfTextPagerTests
{
    private static readonly FontFamily TestFont = new("Microsoft YaHei UI, DengXian, SimSun");
    private const double PixelsPerDip = 1.0;

    private static WpfTextPager CreatePager(double fontSize = 18, double lineSpacing = 1.45,
        double maxWidth = 700, double contentHeight = 600, int indentChars = 2)
        => new(TestFont, fontSize, lineSpacing, maxWidth, contentHeight, PixelsPerDip, indentChars);

    private static string BuildChapter(int chars = 12000)
    {
        var sb = new System.Text.StringBuilder();
        while (sb.Length < chars)
            sb.Append("少年缓步而行，晨雾未散，村落升起炊烟。他抬起头看见云层聚拢，雨意将至。")
              .AppendLine();
        return sb.ToString();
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
        double lineHeight = TextLayoutEngine.SampleLineHeight(typeface, 18, PixelsPerDip) * 1.45;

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
}
