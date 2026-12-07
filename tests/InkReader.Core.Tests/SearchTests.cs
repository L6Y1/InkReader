using System.Text;
using InkReader.Core.IO;
using InkReader.Core.Search;
using Xunit;

namespace InkReader.Core.Tests;

public class SearchTests
{
    private const string Sample =
        "楔子\n很久以前。\n\n第一章 启程\n天气晴朗。\n少年上路了。\n\n第二章 风云\n变故突生。\n\n第三章 归途\n回家。\n";

    private static BookContext OpenBook(TempFile tf)
    {
        tf.WriteAllText(Sample, new UTF8Encoding(false));
        return BookLoader.Open(tf.Path);
    }

    [Fact]
    public async Task Search_FindsKeywordInCorrectChapter()
    {
        using var tf = new TempFile();
        var ctx = OpenBook(tf);
        var searcher = new StreamSearcher();

        var hits = new List<SearchHit>();
        await foreach (var h in searcher.SearchAsync(ctx, "变故"))
            hits.Add(h);

        var found = Assert.Single(hits);
        Assert.Equal(2, found.ChapterIndex);           // 第二章 风云
        Assert.Equal(Sample.IndexOf("变故", StringComparison.Ordinal), (int)found.GlobalCharOffset);
        Assert.Contains("变故", found.Excerpt);
    }

    [Fact]
    public async Task Search_NoMatch_ReturnsEmpty()
    {
        using var tf = new TempFile();
        var ctx = OpenBook(tf);
        var searcher = new StreamSearcher();

        var hits = new List<SearchHit>();
        await foreach (var hit in searcher.SearchAsync(ctx, "不存在的关键词"))
            hits.Add(hit);
        Assert.Empty(hits);
    }

    [Fact]
    public async Task Search_MultipleHits_AllReturned()
    {
        string text = "起点。\n又是起点。\n还是起点。\n";
        using var tf = new TempFile();
        tf.WriteAllText(text, new UTF8Encoding(false));
        var ctx = BookLoader.Open(tf.Path);
        var searcher = new StreamSearcher();

        int count = 0;
        await foreach (var _ in searcher.SearchAsync(ctx, "起点"))
            count++;
        Assert.Equal(3, count);
    }

    [Fact]
    public async Task Search_CancellationToken_StopsEarly()
    {
        using var tf = new TempFile();
        var ctx = OpenBook(tf);
        var searcher = new StreamSearcher();
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in searcher.SearchAsync(ctx, "变故", ignoreCase: true, cts.Token))
                cts.Cancel();
        });
    }
}
