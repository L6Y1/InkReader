using InkReader.Core.Paging;
using Xunit;

namespace InkReader.Core.Tests;

public class PagingTests
{
    [Fact]
    public void CharsPerPagePager_CoversWholeText()
    {
        var pager = new CharsPerPagePager(100);
        string text = new string('甲', 60) + "\n" + new string('乙', 80) + "\n" + new string('丙', 50);
        var pages = pager.Paginate(text, chapterIndex: 7);

        Assert.NotEmpty(pages);
        Assert.Equal(string.Concat(pages.Select(p => p.Text)), text);
        Assert.All(pages, p =>
        {
            Assert.Equal(7, p.ChapterIndex);
            Assert.True(p.Text.Length > 0);
            Assert.True(p.Text.Length <= 100 + 240 + 1); // 目标 + 换行前瞻上限
        });
        // 页索引与起始偏移连续
        for (int i = 0; i < pages.Count; i++)
        {
            Assert.Equal(i, pages[i].PageIndex);
            Assert.Equal(pages.Take(i).Sum(p => p.Text.Length), pages[i].StartCharOffset);
        }
    }

    [Fact]
    public void CharsPerPagePager_EmptyText_SingleEmptyPage()
    {
        var pager = new CharsPerPagePager(100);
        var pages = pager.Paginate(string.Empty, 0);
        var page = Assert.Single(pages);
        Assert.Equal(string.Empty, page.Text);
    }

    [Fact]
    public void LruCache_EvictsLeastRecentlyUsed()
    {
        var cache = new LruCache<string, int>(2);
        cache.Add("a", 1);
        cache.Add("b", 2);
        Assert.True(cache.TryGet("a", out int a));  // a 变为最近使用
        Assert.Equal(1, a);

        cache.Add("c", 3);                          // 容量超限，淘汰 b
        Assert.Equal(2, cache.Count);
        Assert.False(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("c", out _));
    }

    [Fact]
    public void LruCache_UpdateExistingKey_Refreshes()
    {
        var cache = new LruCache<string, int>(2);
        cache.Add("a", 1);
        cache.Add("b", 2);
        cache.Add("a", 10); // 更新而非新增
        Assert.Equal(2, cache.Count);
        cache.Add("c", 3);  // 淘汰 b
        Assert.False(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("a", out int a));
        Assert.Equal(10, a);
    }
}
