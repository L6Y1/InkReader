using System.Text;
using InkReader.Core.Chaptering;
using InkReader.Core.IO;
using Xunit;

namespace InkReader.Core.Tests;

public class ChapterIndexerTests
{
    private const string Sample =
        "楔子\n很久以前。\n\n第一章 启程\n天气晴朗。\n少年上路了。\n\n第二章 风云\n变故突生。\n\n第三章 归途\n回家。\n";

    [Fact]
    public void Headings_Recognized_TitlesAndOffsets()
    {
        using var tf = new TempFile();
        tf.WriteAllText(Sample, new UTF8Encoding(false));
        var ctx = BookLoader.Open(tf.Path);

        Assert.False(ctx.Index.IsVirtual);
        Assert.Equal(4, ctx.Index.Chapters.Count);
        Assert.Equal(new[] { "楔子", "第一章 启程", "第二章 风云", "第三章 归途" },
            ctx.Index.Chapters.Select(c => c.Title).ToArray());

        for (int i = 0; i < ctx.Index.Chapters.Count; i++)
        {
            var e = ctx.Index.Chapters[i];
            Assert.Equal(i, e.Index);
            Assert.True(e.ByteLength > 0, $"章节 {i} 字节长度应为正");
            Assert.True(e.CharLength > 0, $"章节 {i} 字符长度应为正");
        }
        // 偏移量单调递增且首章从 BOM 之后（=0）开始
        Assert.Equal(0, ctx.Index.Chapters[0].ByteOffset);
        for (int i = 1; i < ctx.Index.Chapters.Count; i++)
            Assert.True(ctx.Index.Chapters[i].ByteOffset > ctx.Index.Chapters[i - 1].ByteOffset);
    }

    [Fact]
    public async Task CrlfFile_CharOffsetsAreExact_NoDrift()
    {
        // 回归：CRLF 文件的 CharOffset 曾因按「每行+1 字符」累计而产生逐行漂移。
        // 用「全局偏移处取一个已知锚点字符」验证偏移精确性。
        string crlf = Sample.Replace("\n", "\r\n");
        using var tf = new TempFile();
        tf.WriteAllText(crlf, new UTF8Encoding(false));
        var ctx = BookLoader.Open(tf.Path);

        Assert.Equal(crlf.Length, ctx.Index.TotalChars);

        // 每章 CharOffset 应等于原文中该章标题的下标
        foreach (var c in ctx.Index.Chapters)
            Assert.Equal(crlf.IndexOf(c.Title, StringComparison.Ordinal), (int)c.CharOffset);

        // 全文重建仍逐字一致（按字节加载，验证字节偏移未受影响）
        var sb = new StringBuilder();
        foreach (var c in ctx.Index.Chapters)
            sb.Append(await ctx.LoadChapterTextAsync(c.Index));
        Assert.Equal(crlf, sb.ToString());
    }

    [Fact]
    public async Task Chapters_TileWholeFile_ReconstructionEqualsOriginal()
    {
        using var tf = new TempFile();
        tf.WriteAllText(Sample, new UTF8Encoding(false));
        var ctx = BookLoader.Open(tf.Path);

        var sb = new StringBuilder();
        foreach (var c in ctx.Index.Chapters)
            sb.Append(await ctx.LoadChapterTextAsync(c.Index));
        Assert.Equal(Sample, sb.ToString());
    }

    [Fact]
    public async Task LoadChapter_ReturnsExpectedContent()
    {
        using var tf = new TempFile();
        tf.WriteAllText(Sample, new UTF8Encoding(false));
        var ctx = BookLoader.Open(tf.Path);

        string ch1 = await ctx.LoadChapterTextAsync(1); // 第一章 启程
        Assert.StartsWith("第一章 启程", ch1);
        Assert.Contains("天气晴朗", ch1);

        string ch2 = await ctx.LoadChapterTextAsync(2); // 第二章 风云
        Assert.StartsWith("第二章 风云", ch2);
        Assert.Contains("变故突生", ch2);
    }

    [Fact]
    public void Gb18030File_IndexedCorrectly()
    {
        using var tf = new TempFile();
        tf.WriteAllText(Sample, Encoding.GetEncoding("GB18030"));
        var ctx = BookLoader.Open(tf.Path);
        Assert.Equal(4, ctx.Index.Chapters.Count);
        Assert.Equal("第二章 风云", ctx.Index.Chapters[2].Title);
    }

    [Fact]
    public async Task PreambleContent_CreatesPseudoChapter()
    {
        string preamble = "这是一段足够长的开篇引言，交代了世界背景与人物渊源，超过二十个字符。";
        string text = preamble + "\n\n第一章 启程\n正文开始。\n";
        using var tf = new TempFile();
        tf.WriteAllText(text, new UTF8Encoding(false));
        var ctx = BookLoader.Open(tf.Path);

        Assert.Equal(2, ctx.Index.Chapters.Count);
        Assert.Equal("开篇", ctx.Index.Chapters[0].Title);
        Assert.Contains(preamble, await ctx.LoadChapterTextAsync(0));
    }

    [Fact]
    public async Task NoHeadings_FallsBackToVirtualChapters()
    {
        var line = "这一行是没有任何章节标题的正文内容，用来测试虚拟分章逻辑。";
        var sb = new StringBuilder();
        while (sb.Length < 120_000) sb.AppendLine(line);
        string text = sb.ToString();

        using var tf = new TempFile();
        tf.WriteAllText(text, new UTF8Encoding(false));
        var ctx = BookLoader.Open(tf.Path);

        Assert.True(ctx.Index.IsVirtual);
        Assert.True(ctx.Index.Chapters.Count >= 3);
        Assert.All(ctx.Index.Chapters, c => Assert.True(c.IsVirtual));

        var sb2 = new StringBuilder();
        foreach (var c in ctx.Index.Chapters)
            sb2.Append(await ctx.LoadChapterTextAsync(c.Index));
        Assert.Equal(text, sb2.ToString());
    }

    [Fact]
    public void FindChapterByCharOffset_LocatesChapter()
    {
        using var tf = new TempFile();
        tf.WriteAllText(Sample, new UTF8Encoding(false));
        var ctx = BookLoader.Open(tf.Path);

        long posOfBianGu = Sample.IndexOf("变故", StringComparison.Ordinal);
        int chapter = ctx.Index.FindChapterByCharOffset(posOfBianGu);
        Assert.Equal(2, chapter); // 第二章 风云
    }
}
