using InkReader.Core.Chaptering;
using InkReader.Core.IO;
using InkReader.Core.Paging;
using InkReader.Core.Settings;

namespace InkReader.App.ViewModels;

/// <summary>分页参数：版心尺寸和影响分页的排版设置。任何一项变化都需要重新分页。</summary>
public sealed record PagerSpec(
    double Width,
    double Height,
    double Dpi,
    string FontStack,
    double FontSize,
    double LineSpacing,
    ParagraphIndentMode IndentMode,
    int Weight,
    double ParagraphGapPx,
    double LetterSpacingPx,
    double FirstPageReserve);

/// <summary>一章文本的分页器。界面层提供基于文字实际度量的实现，测试中使用固定页数的实现。</summary>
public interface IChapterPager
{
    IReadOnlyList<PageSlice> Paginate(string chapterText, int chapterIndex, string? skipLeadingTitle);
}

/// <summary>阅读位置变化后发布给界面和订阅方的当前页快照。</summary>
public sealed record ReaderPage(
    int ChapterIndex,
    string ChapterTitle,
    int PageIndex,
    int PageCount,
    PageSlice Slice,
    double Percent,
    int HighlightStart,
    int HighlightLength)
{
    /// <summary>本页第一个字符在全书中的偏移。</summary>
    public long GlobalOffset { get; init; }
}

/// <summary>需要保存的阅读位置：章序号、章内偏移和全书百分比。</summary>
public readonly record struct ReadingPosition(int ChapterIndex, long ChapterCharOffset, double Percent);

/// <summary>
/// 阅读会话：统一管理当前书、当前章、当前页、页缓存和进行中的加载。
///
/// 每次操作开始时把操作序号加一并取消上一次尚未完成的操作；异步加载结束后先比较操作序号，
/// 序号不一致说明已经有更新的操作，这次的结果直接丢弃。章序号和页序号只在加载成功之后修改，
/// 因此快速跳章或换书时，旧操作的结果不会覆盖新的状态。
///
/// 本类不引用任何控件，只依赖 InkReader.Core。
/// </summary>
public sealed class ReaderSession
{
    /// <summary>页缓存最多保留的章数。</summary>
    public const int CacheCapacity = 7;

    private readonly Func<PagerSpec, IChapterPager> _pagerFactory;
    private readonly LruCache<int, IReadOnlyList<PageSlice>> _pages = new(CacheCapacity);

    private BookContext? _ctx;
    private PagerSpec? _spec;
    private IChapterPager? _pager;
    private int _chapter;
    private int _page;
    private int _generation;
    private CancellationTokenSource? _cts;
    private (long Global, int Length)? _pendingHighlight;
    private double _charsPerPage;

    public ReaderSession(Func<PagerSpec, IChapterPager> pagerFactory)
        => _pagerFactory = pagerFactory;

    /// <summary>当前页发生变化。事件在调用操作的线程上触发。</summary>
    public event EventHandler? Changed;

    public bool IsOpen => _ctx != null;

    public BookContext? Book => _ctx;

    public int ChapterIndex => _chapter;

    public int PageIndex => _page;

    /// <summary>最近一次分页得到的每页字符数，用于估算其他章的页数；尚未分页时为 0。</summary>
    public double CharsPerPage => _charsPerPage;

    /// <summary>最近一次发布的当前页；尚未打开书时为 null。</summary>
    public ReaderPage? Current { get; private set; }

    public IReadOnlyList<ChapterEntry> Chapters => _ctx?.Index.Chapters ?? [];

    /// <summary>当前使用的分页器，用于诊断；尚未分页时为 null。</summary>
    internal IChapterPager? Pager => _pager;

    /// <summary>页缓存中的章数，用于测试和诊断。</summary>
    public int CachedChapterCount => _pages.Count;

    /// <summary>当前阅读位置，用于保存进度。</summary>
    public ReadingPosition? Position
    {
        get
        {
            if (_ctx is null || Current is null) return null;
            var chapter = _ctx.Index.Chapters[_chapter];
            return new ReadingPosition(_chapter, Current.GlobalOffset - chapter.CharOffset, Current.Percent);
        }
    }

    /// <summary>
    /// 打开书。<paramref name="openBook"/> 由调用方提供（负责登记书架和章节索引）。
    /// 打开完成后停留在第一章的第一页，由调用方再定位到上次的阅读位置。
    /// </summary>
    public async Task<bool> OpenAsync(
        Func<CancellationToken, Task<BookContext>> openBook,
        CancellationToken ct = default)
    {
        int generation = Begin();
        BookContext ctx;
        try
        {
            ctx = await openBook(_cts!.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (!IsCurrent(generation))
        {
            return false;   // 已经有更新的操作，这次打开被取消
        }
        if (!IsCurrent(generation))
            return false;
        if (ct.IsCancellationRequested) return false;

        _ctx = ctx;
        ResetContent();
        // 新书的版心尚未测量，清掉旧参数，等待调用方按新视图尺寸重新设置
        _spec = null;
        _pager = null;
        return true;
    }

    public void Close()
    {
        Begin();
        _ctx = null;
        ResetContent();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 更新分页参数并重新分页。参数没有变化时不做任何事。
    /// 分页后停留在原来的阅读位置。
    /// </summary>
    public async Task RepaginateAsync(PagerSpec spec)
    {
        if (_ctx is null || spec == _spec) return;
        long? resume = Current?.GlobalOffset;

        int generation = Begin();
        _spec = spec;
        _pager = _pagerFactory(spec);
        _pages.Clear();
        _charsPerPage = 0;
        Current = null;

        if (resume is { } offset)
            await SeekCoreAsync(offset, null, generation);
        else
            await ShowChapterAsync(0, 0, generation);
    }

    public async Task<bool> NextPageAsync()
    {
        if (_ctx is null) return false;
        int generation = Begin();
        var pages = await LoadPagesAsync(_chapter, generation);
        if (pages is null) return false;

        if (_page < pages.Count - 1)
        {
            _page++;
            Publish();
            return true;
        }
        if (_chapter < _ctx.Index.Chapters.Count - 1)
        {
            await ShowChapterAsync(_chapter + 1, 0, generation);
            return true;
        }
        Publish();
        return false;
    }

    public async Task<bool> PrevPageAsync()
    {
        if (_ctx is null) return false;
        int generation = Begin();
        var pages = await LoadPagesAsync(_chapter, generation);
        if (pages is null) return false;

        if (_page > 0)
        {
            _page--;
            Publish();
            return true;
        }
        if (_chapter > 0)
        {
            await ShowChapterAsync(_chapter - 1, int.MaxValue, generation);
            return true;
        }
        Publish();
        return false;
    }

    public Task GoToChapterAsync(int index)
    {
        if (_ctx is null || index < 0 || index >= _ctx.Index.Chapters.Count) return Task.CompletedTask;
        int generation = Begin();
        return ShowChapterAsync(index, 0, generation);
    }

    /// <summary>
    /// 按全书偏移定位；<paramref name="highlightLength"/> 大于 0 时定位后高亮目标位置。
    ///
    /// 长度是调用方「要不要高亮」的唯一开关：恢复进度、进度条跳页、回退提示、朗读跟随
    /// 都只给偏移，落点在页首时不能给第一个字画上高亮（看起来像被选中）。
    /// 所以这里先把非正数折算成 null 再往下传，不能让 0 变成「高亮 1 个字」。
    /// </summary>
    public Task SeekToOffsetAsync(long globalOffset, int highlightLength = 0)
    {
        if (_ctx is null) return Task.CompletedTask;
        int generation = Begin();
        return SeekCoreAsync(globalOffset, highlightLength > 0 ? highlightLength : null, generation);
    }

    /// <summary>当前页的纯文本（书签摘要和朗读使用）。</summary>
    public string CurrentPageText()
        => Current?.Slice.Text ?? string.Empty;

    private async Task SeekCoreAsync(long globalOffset, int? highlightLength, int generation)
    {
        if (_ctx is null) return;
        var index = _ctx.Index.Chapters.Count > 0
            ? _ctx.Index.FindChapterByCharOffset(globalOffset)
            : 0;
        _pendingHighlight = highlightLength is { } length ? (globalOffset, Math.Max(length, 1)) : null;

        var pages = await LoadPagesAsync(index, generation);
        if (pages is null) return;

        _chapter = index;
        long local = globalOffset - _ctx.Index.Chapters[index].CharOffset;
        int page = 0;
        for (; page < pages.Count - 1; page++)
            if (pages[page].StartCharOffset + pages[page].Text.Length > local) break;
        _page = pages.Count > 0 ? page : 0;
        Publish();
    }

    private async Task ShowChapterAsync(int index, int page, int generation)
    {
        var pages = await LoadPagesAsync(index, generation);
        if (pages is null) return;
        _chapter = index;
        _page = pages.Count > 0 ? Math.Clamp(page, 0, pages.Count - 1) : 0;
        Publish();
    }

    private async Task<IReadOnlyList<PageSlice>?> LoadPagesAsync(int index, int generation)
    {
        if (_ctx is null) return null;
        if (_pages.TryGet(index, out var cached)) return cached;

        string text;
        try
        {
            text = await _ctx.LoadChapterTextAsync(index, _cts!.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (!IsCurrent(generation))
        {
            return null;   // 已经有更新的操作，这次加载被取消
        }
        if (!IsCurrent(generation)) return null;

        var pages = EnsurePager().Paginate(text, index, _ctx.Index.Chapters[index].Title);
        _pages.Add(index, pages);
        if (pages.Count > 0 && text.Length > 0)
            _charsPerPage = text.Length / (double)pages.Count;
        return pages;
    }

    private IChapterPager EnsurePager()
    {
        if (_spec is null)
            throw new InvalidOperationException("分页参数尚未设置，无法分页。");
        return _pager ??= _pagerFactory(_spec);
    }

    private void Publish()
    {
        if (_ctx is null || !_pages.TryGet(_chapter, out var pages) || pages.Count == 0)
        {
            Current = null;
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        _page = Math.Clamp(_page, 0, pages.Count - 1);
        PageSlice slice = pages[_page];
        ChapterEntry chapter = _ctx.Index.Chapters[_chapter];
        long pageStart = chapter.CharOffset + slice.StartCharOffset;

        int highlightStart = -1, highlightLength = 0;
        if (_pendingHighlight is { } highlight)
        {
            long relative = highlight.Global - pageStart;
            if (relative >= 0 && relative < slice.Text.Length)
            {
                highlightStart = (int)relative;
                highlightLength = Math.Min(highlight.Length, slice.Text.Length - highlightStart);
            }
            _pendingHighlight = null;
        }

        double percent = _ctx.Index.TotalChars > 0 ? pageStart * 100.0 / _ctx.Index.TotalChars : 0;
        Current = new ReaderPage(
            _chapter,
            chapter.Title,
            _page,
            pages.Count,
            slice,
            percent,
            highlightStart,
            highlightLength)
        {
            GlobalOffset = pageStart,
        };
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private int Begin()
    {
        _generation++;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        return _generation;
    }

    private bool IsCurrent(int generation) => generation == _generation;

    private void ResetContent()
    {
        _pages.Clear();
        _charsPerPage = 0;
        _pendingHighlight = null;
        _chapter = 0;
        _page = 0;
        Current = null;
    }
}
