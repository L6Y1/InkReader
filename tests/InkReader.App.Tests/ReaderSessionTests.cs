using InkReader.App.ViewModels;
using InkReader.Core.Replacement;
using InkReader.Core.IO;
using InkReader.Core.Paging;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>
/// 阅读会话：翻页、跳章、定位、缓存和进行中操作的取消。
/// 分页器换成固定字符数的实现，页数可以手算。
/// </summary>
public class ReaderSessionTests : IDisposable
{
    private const int PageSize = 100;

    /// <summary>把一章按固定字符数切成页，不带换行前瞻。</summary>
    private sealed class FixedPager : IChapterPager
    {
        public int Calls { get; private set; }

        /// <summary>最近一次分页传入的「正文首行重复标题」跳过行（供测试核对装饰标题也被识别）。</summary>
        public string? LastSkipTitle { get; private set; }

        public IReadOnlyList<PageSlice> Paginate(CleanedChapter chapter, int chapterIndex, string? skipLeadingTitle,
            IReadOnlySet<int>? expandedNotes = null)
        {
            Calls++;
            LastSkipTitle = skipLeadingTitle;
            string chapterText = chapter.Text;
            var pages = new List<PageSlice>();
            if (chapterText.Length == 0)
            {
                pages.Add(new PageSlice(chapterIndex, 0, 0, string.Empty));
                return pages;
            }
            for (int start = 0, index = 0; start < chapterText.Length; start += PageSize, index++)
            {
                int length = Math.Min(PageSize, chapterText.Length - start);
                // 页切片的 StartCharOffset 是原文坐标：净化下标经映射换回原文
                pages.Add(new PageSlice(chapterIndex, index, chapter.Map.ToRaw(start),
                    chapterText.Substring(start, length)));
            }
            return pages;
        }
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "inkreader-session-" + Guid.NewGuid().ToString("N"));
    private readonly List<FixedPager> _pagers = [];
    private int _changes;

    public ReaderSessionTests() => Directory.CreateDirectory(_dir);

    private ReaderSession CreateSession()
    {
        var session = new ReaderSession(_ =>
        {
            var pager = new FixedPager();
            _pagers.Add(pager);
            return pager;
        });
        session.Changed += (_, _) => _changes++;
        return session;
    }

    private static string Chinese(int number)
        => number switch
        {
            1 => "一", 2 => "二", 3 => "三", 4 => "四", 5 => "五",
            6 => "六", 7 => "七", 8 => "八", 9 => "九", 10 => "十",
            _ => number.ToString(),
        };

    /// <summary>写一本样书：默认四章（启程 / 风云 / 归途 / 终章），每章若干段正文。</summary>
    private BookContext OpenBook(string fileName, int paragraphsPerChapter, int chapterCount = 4)
    {
        var sb = new System.Text.StringBuilder();
        for (int c = 0; c < chapterCount; c++)
        {
            string title = c switch
            {
                0 => "第一章 启程",
                1 => "第二章 风云",
                2 => "第三章 归途",
                3 => "第四章 终章",
                _ => $"第{Chinese(c + 1)}章 第{c + 1}节",
            };
            if (c > 0) sb.AppendLine();
            sb.AppendLine(title);
            for (int p = 0; p < paragraphsPerChapter; p++)
                sb.AppendLine("少年缓步而行，晨雾未散，村落升起炊烟，他抬起头看见云层聚拢，雨意将至。");
        }
        string path = Path.Combine(_dir, fileName);
        File.WriteAllText(path, sb.ToString(), new System.Text.UTF8Encoding(false));
        return BookLoader.Open(path);
    }

    private static long PagesOf(BookContext book, int chapter)
        => (book.Index.Chapters[chapter].CharLength + PageSize - 1) / PageSize;

    /// <summary>打开书并设置版心，停留在第一章第一页。</summary>
    private static async Task<ReaderSession> OpenReadyAsync(ReaderSession session, BookContext book)
    {
        Assert.True(await session.OpenAsync(_ => Task.FromResult(book)));
        await session.RepaginateAsync(TestHost.Spec());
        Assert.NotNull(session.Current);
        return session;
    }

    [Fact]
    public async Task Repaginate_OpensFirstChapterFirstPage()
    {
        var session = CreateSession();
        var book = OpenBook("a.txt", 6);
        await session.OpenAsync(_ => Task.FromResult(book));

        // 版心尚未设置：没有当前页，也还没有分页
        Assert.Null(session.Current);
        Assert.Empty(_pagers);

        await session.RepaginateAsync(TestHost.Spec());

        var page = session.Current;
        Assert.NotNull(page);
        Assert.Equal(0, page.ChapterIndex);
        Assert.Equal(0, page.PageIndex);
        Assert.Equal("第一章 启程", page.ChapterTitle);
        Assert.Equal(PagesOf(book, 0), page.PageCount);
        Assert.Equal(0, page.GlobalOffset);
        Assert.Equal(0, page.Percent, 6);
        Assert.True(_changes >= 1);
    }

    [Fact]
    public async Task NextPage_CrossesIntoNextChapter()
    {
        var session = CreateSession();
        var book = OpenBook("a.txt", 6);
        await OpenReadyAsync(session, book);
        int pagesInFirst = session.Current!.PageCount;

        for (int i = 1; i < pagesInFirst; i++)
            Assert.True(await session.NextPageAsync());
        Assert.Equal(pagesInFirst - 1, session.PageIndex);
        Assert.Equal(0, session.ChapterIndex);

        Assert.True(await session.NextPageAsync());
        Assert.Equal(1, session.ChapterIndex);
        Assert.Equal(0, session.PageIndex);
        Assert.Equal("第二章 风云", session.Current!.ChapterTitle);
        Assert.Equal(book.Index.Chapters[1].CharOffset, session.Current.GlobalOffset);
    }

    [Fact]
    public async Task PrevPage_FromFirstPageOfChapter_GoesToLastPageOfPreviousChapter()
    {
        var session = CreateSession();
        await OpenReadyAsync(session, OpenBook("a.txt", 6));
        await session.GoToChapterAsync(2);
        Assert.Equal(2, session.ChapterIndex);

        Assert.True(await session.PrevPageAsync());

        Assert.Equal(1, session.ChapterIndex);
        Assert.Equal(session.Current!.PageCount - 1, session.PageIndex);
    }

    [Fact]
    public async Task PrevPage_AtStartOfBook_ReturnsFalse()
    {
        var session = CreateSession();
        await OpenReadyAsync(session, OpenBook("a.txt", 6));

        Assert.False(await session.PrevPageAsync());
        Assert.Equal((0, 0), (session.ChapterIndex, session.PageIndex));
    }

    [Fact]
    public async Task NextPage_AtEndOfBook_ReturnsFalse()
    {
        var session = CreateSession();
        await OpenReadyAsync(session, OpenBook("a.txt", 1));
        int last = session.Chapters.Count - 1;
        await session.GoToChapterAsync(last);
        for (int i = 1; i < session.Current!.PageCount; i++)
            Assert.True(await session.NextPageAsync());

        Assert.False(await session.NextPageAsync());
        Assert.Equal((last, session.Current!.PageCount - 1), (session.ChapterIndex, session.PageIndex));
    }

    [Fact]
    public async Task GoToChapter_OutsideRange_DoesNothing()
    {
        var session = CreateSession();
        await OpenReadyAsync(session, OpenBook("a.txt", 6));
        await session.GoToChapterAsync(3);

        await session.GoToChapterAsync(-1);
        Assert.Equal(3, session.ChapterIndex);
        await session.GoToChapterAsync(99);
        Assert.Equal(3, session.ChapterIndex);
    }

    [Fact]
    public async Task SeekToOffset_LocatesPageAndHighlights()
    {
        var session = CreateSession();
        var book = OpenBook("a.txt", 12);   // 每章约 400 字符，至少 4 页
        await OpenReadyAsync(session, book);
        var chapter = book.Index.Chapters[2];
        Assert.True(chapter.CharLength >= 300);
        long target = chapter.CharOffset + 250;   // 第 3 页的第 51 个字符

        await session.SeekToOffsetAsync(target, 5);

        var page = session.Current!;
        Assert.Equal(2, page.ChapterIndex);
        Assert.Equal(2, page.PageIndex);
        Assert.Equal(50, page.HighlightStart);
        Assert.Equal(5, page.HighlightLength);
        Assert.Equal(chapter.CharOffset + 200, page.GlobalOffset);
        Assert.Equal(page.GlobalOffset * 100.0 / book.Index.TotalChars, page.Percent, 6);

        // 高亮只作用于定位的那一页，翻页后不再出现
        await session.NextPageAsync();
        Assert.Equal(-1, session.Current!.HighlightStart);
    }

    [Fact]
    public async Task SeekToOffset_WithoutHighlightLength_DoesNotHighlight()
    {
        // 恢复阅读进度、进度条跳页、回退提示、朗读跟随都只给偏移、不给长度。
        // 这些路径不该留下任何高亮，否则落点在页首时会把第一个字画成被选中的样子。
        var session = CreateSession();
        var book = OpenBook("a.txt", 12);
        await OpenReadyAsync(session, book);
        long target = book.Index.Chapters[1].CharOffset + 150;

        await session.SeekToOffsetAsync(target);

        var page = session.Current!;
        Assert.Equal(1, page.ChapterIndex);
        Assert.Equal(-1, page.HighlightStart);
        Assert.Equal(0, page.HighlightLength);
    }

    [Fact]
    public async Task SeekToOffset_WithZeroHighlightLength_DoesNotHighlight()
    {
        var session = CreateSession();
        var book = OpenBook("a.txt", 12);
        await OpenReadyAsync(session, book);

        await session.SeekToOffsetAsync(book.Index.Chapters[1].CharOffset + 150, 0);

        Assert.Equal(-1, session.Current!.HighlightStart);
    }

    [Fact]
    public async Task SeekToOffset_OutsideAnyChapter_LandsInNearestChapter()
    {
        var session = CreateSession();
        var book = OpenBook("a.txt", 6);
        await OpenReadyAsync(session, book);

        await session.SeekToOffsetAsync(book.Index.TotalChars + 500);

        Assert.Equal(book.Index.Chapters.Count - 1, session.Current!.ChapterIndex);
    }

    [Fact]
    public async Task Repaginate_SameSpec_DoesNotPaginateAgain()
    {
        var session = CreateSession();
        await OpenReadyAsync(session, OpenBook("a.txt", 6));
        int paginations = _pagers.Sum(p => p.Calls);
        int changes = _changes;

        await session.RepaginateAsync(TestHost.Spec());

        Assert.Equal(paginations, _pagers.Sum(p => p.Calls));
        Assert.Equal(changes, _changes);
    }

    [Fact]
    public async Task Repaginate_ChangedSpec_KeepsReadingPosition()
    {
        var session = CreateSession();
        var book = OpenBook("a.txt", 6);
        await OpenReadyAsync(session, book);
        await session.NextPageAsync();
        await session.NextPageAsync();
        long offset = session.Current!.GlobalOffset;
        Assert.Equal(200, offset);

        // 版心变窄：页数变多，但仍停在原来的字符上
        await session.RepaginateAsync(TestHost.Spec() with { Width = 300, FontSize = 26 });

        Assert.Equal(offset, session.Current!.GlobalOffset);
        Assert.Equal(0, session.Current.ChapterIndex);
        Assert.Equal(2, _pagers.Count);   // 旧的分页器不再使用，新建了一个
    }

    [Fact]
    public async Task Repaginate_BeforeOpeningBook_DoesNothing()
    {
        var session = CreateSession();
        await session.RepaginateAsync(TestHost.Spec());
        Assert.Null(session.Current);
        Assert.Empty(_pagers);
    }

    [Fact]
    public async Task Cache_KeepsAtMostSevenChapters()
    {
        var session = CreateSession();
        var book = OpenBook("big.txt", 2, chapterCount: ReaderSession.CacheCapacity + 3);
        Assert.True(book.Index.Chapters.Count > ReaderSession.CacheCapacity);
        await OpenReadyAsync(session, book);

        for (int i = 1; i < book.Index.Chapters.Count; i++)
            await session.GoToChapterAsync(i);

        Assert.Equal(ReaderSession.CacheCapacity, session.CachedChapterCount);

        // 回到最早访问的章：缓存里已经没有它，重新分页后内容仍然正确
        await session.GoToChapterAsync(0);
        Assert.Equal(0, session.Current!.ChapterIndex);
        Assert.Equal("第一章 启程", session.Current.ChapterTitle);
        Assert.Equal(ReaderSession.CacheCapacity, session.CachedChapterCount);
    }

    [Fact]
    public async Task FirstPage_DecoratedHeadingLine_IsSkippedAsDuplicatedTitle()
    {
        string path = Path.Combine(_dir, "decorated.txt");
        File.WriteAllText(path,
            "===第一章 晨雾===\n正文一，晨雾未散。\n\n" +
            "===第二章 启程===\n正文二。\n", new System.Text.UTF8Encoding(false));
        var book = BookLoader.Open(path);
        Assert.Equal("第一章 晨雾", book.Index.Chapters[0].Title);

        var session = CreateSession();
        await OpenReadyAsync(session, book);
        Assert.Equal("===第一章 晨雾===", _pagers.Last().LastSkipTitle);

        await session.GoToChapterAsync(1);
        Assert.Equal("===第二章 启程===", _pagers.Last().LastSkipTitle);
    }

    [Fact]
    public async Task Position_ReportsChapterLocalOffset()
    {
        var session = CreateSession();
        var book = OpenBook("a.txt", 6);
        Assert.Null(session.Position);   // 尚未打开书

        await OpenReadyAsync(session, book);
        await session.NextPageAsync();

        var position = session.Position!.Value;
        Assert.Equal(0, position.ChapterIndex);
        Assert.Equal(100, position.ChapterCharOffset);
        Assert.Equal(session.Current!.Percent, position.Percent, 6);
    }

    [Fact]
    public async Task Open_WhileEarlierOpenInFlight_KeepsTheNewerBook()
    {
        var session = CreateSession();
        var slow = OpenBook("slow.txt", 6);
        var fast = OpenBook("fast.txt", 6);
        var gate = new TaskCompletionSource<BookContext>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<bool> first = session.OpenAsync(_ => gate.Task);
        Assert.False(session.IsOpen);   // 较早的打开还没有完成

        Assert.True(await session.OpenAsync(_ => Task.FromResult(fast)));
        await session.RepaginateAsync(TestHost.Spec());

        gate.SetResult(slow);   // 较早的打开这时才完成
        Assert.False(await first);

        Assert.Same(fast, session.Book);
        Assert.Equal(0, session.Current!.ChapterIndex);
        Assert.Equal(PagesOf(fast, 0), session.Current.PageCount);
    }

    [Fact]
    public async Task Open_ResetsPagerSpecOfPreviousBook()
    {
        var session = CreateSession();
        await OpenReadyAsync(session, OpenBook("a.txt", 6));
        await session.NextPageAsync();

        var other = OpenBook("b.txt", 3);
        Assert.True(await session.OpenAsync(_ => Task.FromResult(other)));

        Assert.Null(session.Current);
        Assert.Equal(0, session.CachedChapterCount);
        // 新书沿用上一本的版心参数时也必须重新分页（参数已被清空）
        await session.RepaginateAsync(TestHost.Spec());
        Assert.Equal(0, session.Current!.PageIndex);
        Assert.Equal(PagesOf(other, 0), session.Current.PageCount);
    }

    [Fact]
    public async Task Close_ClearsEverythingAndNotifies()
    {
        var session = CreateSession();
        await OpenReadyAsync(session, OpenBook("a.txt", 6));
        int changes = _changes;

        session.Close();

        Assert.False(session.IsOpen);
        Assert.Null(session.Current);
        Assert.Null(session.Position);
        Assert.Empty(session.Chapters);
        Assert.Equal(0, session.CachedChapterCount);
        Assert.Equal(changes + 1, _changes);

        // 关闭后的翻页请求不做任何事
        Assert.False(await session.NextPageAsync());
        await session.RepaginateAsync(TestHost.Spec());
        Assert.Null(session.Current);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* 忽略清理失败 */ }
    }
}
