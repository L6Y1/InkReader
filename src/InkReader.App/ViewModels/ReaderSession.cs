using InkReader.Core.Chaptering;
using InkReader.Core.Replacement;
using InkReader.Core.IO;
using InkReader.Core.Paging;
using InkReader.Core.Settings;
using InkReader.Core.Toc;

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
    /// <summary>
    /// 把一章（原文 + 净化后文本 + 映射）切分为页。
    /// <paramref name="skipLeadingTitle"/> 是清洗后的章标题：正文首段若与它相同则不再重复排版。
    /// <paramref name="expandedNotes"/> 是本章已展开的作者话序号集合；未包含的作者话排为折叠条。
    /// </summary>
    IReadOnlyList<PageSlice> Paginate(CleanedChapter chapter, int chapterIndex, string? skipLeadingTitle,
        IReadOnlySet<int>? expandedNotes = null);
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
    /// <summary>本页第一个可见字符在全书中的偏移（原文坐标）。</summary>
    public long GlobalOffset { get; init; }

    /// <summary>本页覆盖的原文结束位置（全书坐标，右开）。下一页的起点或本章末尾。</summary>
    public long GlobalEndOffset { get; init; }
}

/// <summary>需要保存的阅读位置：章序号、章内偏移（原文坐标）和全书百分比。</summary>
public readonly record struct ReadingPosition(int ChapterIndex, long ChapterCharOffset, double Percent);

/// <summary>
/// 阅读会话：统一管理当前书、当前章、当前页、页缓存和进行中的加载。
///
/// 每次操作开始时把操作序号加一并取消上一次尚未完成的操作；异步加载结束后先比较操作序号，
/// 序号不一致说明已经有更新的操作，这次的结果直接丢弃。章序号和页序号只在加载成功之后修改，
/// 因此快速跳章或换书时，旧操作的结果不会覆盖新的状态。
///
/// 净化：章节加载时先经 <see cref="ChapterCleaner"/> 得到净化文本与原文↔净化映射，再交给分页器。
/// 页切片 <see cref="PageSlice.StartCharOffset"/>、<see cref="ReaderPage.GlobalOffset"/>、
/// 进度、书签与朗读起点全部是原文坐标；<see cref="PageSlice.Text"/> 与视觉行内坐标是净化文本坐标。
/// 作者话展开状态仅保存在本会话内（按章 + 作者话序号），关闭或重新打开书即清空。
///
/// 本类不引用任何控件，只依赖 InkReader.Core。
/// </summary>
public sealed class ReaderSession
{
    /// <summary>页缓存最多保留的章数。</summary>
    public const int CacheCapacity = 7;

    /// <summary>一章的分页结果：净化后的章（含映射与作者话）和按它切出的页。</summary>
    private sealed record PagedChapter(CleanedChapter Source, IReadOnlyList<PageSlice> Pages);

    private readonly Func<PagerSpec, IChapterPager> _pagerFactory;
    private readonly LruCache<int, PagedChapter> _pages = new(CacheCapacity);
    private readonly Dictionary<int, HashSet<int>> _expandedNotes = [];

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

    /// <summary>章节正文净化器：输入原文，返回净化文本、映射与作者话。默认恒等（不净化）。</summary>
    public Func<string, CleanedChapter> ChapterCleaner { get; set; } = CleanedChapter.Identity;

    /// <summary>章节标题清洗器：只用于显示，不改章节定位。默认原样返回。</summary>
    public Func<string, string> TitleCleaner { get; set; } = static s => s;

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
            await SeekCoreAsync(offset, null, generation, allowNoteExpand: false);
        else
            await ShowChapterAsync(0, 0, generation);
    }

    /// <summary>
    /// 净化规则或总开关变化：清空全部页缓存与作者话展开状态（作者话分组可能已变），
    /// 重新分页当前章并停留在原来的原文位置。章节索引与分页参数不变，不重扫章节。
    /// </summary>
    /// <summary>
    /// 目录规则变化导致章节索引重建：换入新索引（新 BookContext），清空页缓存与作者话展开态，
    /// 按全局原文偏移重新定位到同一段原文并分页；分页参数不变。调用方负责书签与搜索结果的同步。
    /// </summary>
    public async Task ReplaceIndexAsync(BookContext newContext, long anchorGlobalOffset)
    {
        ArgumentNullException.ThrowIfNull(newContext);
        _ctx = newContext;
        _pages.Clear();
        _expandedNotes.Clear();
        _charsPerPage = 0;
        Current = null;
        if (_spec is null)
        {
            _chapter = 0;
            _page = 0;
            return;
        }
        int generation = Begin();
        await SeekCoreAsync(anchorGlobalOffset, null, generation, allowNoteExpand: false);
    }

    public async Task ReloadCleanupAsync()
    {
        if (_ctx is null) return;
        if (_spec is null || Current is null)
        {
            _pages.Clear();
            _expandedNotes.Clear();
            return;
        }
        long? anchor = Current.GlobalOffset;
        _pages.Clear();
        _expandedNotes.Clear();
        _charsPerPage = 0;
        Current = null;
        int generation = Begin();
        if (anchor is { } offset)
            await SeekCoreAsync(offset, null, generation, allowNoteExpand: false);
        else
            await ShowChapterAsync(_chapter, _page, generation);
    }

    public async Task<bool> NextPageAsync()
    {
        if (_ctx is null) return false;
        int generation = Begin();
        var pages = await LoadPagesAsync(_chapter, generation);
        if (pages is null) return false;

        if (_page < pages.Pages.Count - 1)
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
    /// 按全书原文偏移定位；<paramref name="highlightLength"/> 大于 0 时定位后高亮目标位置
    /// （搜索命中）。命中位于折叠态作者话内时会先自动展开该作者话再定位。
    ///
    /// 长度是调用方「要不要高亮」的唯一开关：恢复进度、进度条跳页、回退提示、朗读跟随
    /// 都只给偏移，落点在页首时不能给第一个字画上高亮（看起来像被选中）。
    /// 所以这里先把非正数折算成 null 再往下传，不能让 0 变成「高亮 1 个字」。
    /// </summary>
    public Task SeekToOffsetAsync(long globalOffset, int highlightLength = 0)
    {
        if (_ctx is null) return Task.CompletedTask;
        int generation = Begin();
        return SeekCoreAsync(globalOffset, highlightLength > 0 ? highlightLength : null, generation,
            allowNoteExpand: highlightLength > 0);
    }

    /// <summary>
    /// 切换当前章某处作者话的展开 / 收起，并以当前页首字符的原文偏移为锚点重排当前章，
    /// 不跳回章首。展开状态只保存在本次打开内。
    /// </summary>
    public async Task<bool> ToggleNoteAsync(int noteIndex)
    {
        if (_ctx is null || Current is null) return false;
        int chapter = _chapter;
        if (!_expandedNotes.TryGetValue(chapter, out var set))
        {
            set = [];
            _expandedNotes[chapter] = set;
        }
        if (!set.Add(noteIndex)) set.Remove(noteIndex);

        long anchor = Current.GlobalOffset;
        _pages.Remove(chapter);
        int generation = Begin();
        await SeekCoreAsync(anchor, null, generation, allowNoteExpand: false);
        return true;
    }

    /// <summary>某处作者话当前是否展开（测试与诊断）。</summary>
    public bool IsNoteExpanded(int chapterIndex, int noteIndex)
        => _expandedNotes.TryGetValue(chapterIndex, out var set) && set.Contains(noteIndex);

    /// <summary>当前页的纯文本（书签摘要使用；折叠态作者话的原文也在这段文本里）。</summary>
    public string CurrentPageText()
        => Current?.Slice.Text ?? string.Empty;

    /// <summary>
    /// 当前页的可见正文（系统朗读使用）：被删除的片段已不在净化文本里，
    /// 折叠态作者话的正文不读，折叠条文案也不读；展开的作者话正文照常读出。
    /// </summary>
    public string CurrentPageSpokenText()
    {
        var cur = Current;
        if (cur is null) return string.Empty;
        if (!_pages.TryGet(_chapter, out var paged)) return cur.Slice.Text;
        var source = paged.Source;
        if (source.Notes.Count == 0) return cur.Slice.Text;

        var slice = cur.Slice;
        int cleanStart = source.Map.ToClean(slice.StartCharOffset);
        int cleanEnd = cleanStart + slice.Text.Length;
        if (cleanEnd > source.Text.Length)
        {
            cleanStart = Math.Clamp(cleanStart, 0, source.Text.Length);
            cleanEnd = Math.Clamp(cleanEnd, cleanStart, source.Text.Length);
        }

        var expanded = _expandedNotes.TryGetValue(_chapter, out var set) ? set : null;
        var sb = new System.Text.StringBuilder(slice.Text.Length);
        int cursor = cleanStart;
        foreach (var note in source.Notes)
        {
            if (note.End <= cleanStart) continue;
            if (note.Start >= cleanEnd) break;
            if (expanded is not null && expanded.Contains(note.Index)) continue;
            int s = Math.Max(note.Start, cursor);
            int e = Math.Min(note.End, cleanEnd);
            if (e <= s) continue;
            if (s > cursor) sb.Append(source.Text, cursor, s - cursor);
            cursor = e;
        }
        if (cursor < cleanEnd) sb.Append(source.Text, cursor, cleanEnd - cursor);
        return sb.ToString();
    }

    /// <summary>
    /// 把全书原文偏移换算为 <see cref="CurrentPageSpokenText"/> 的下标：
    /// 落在折叠态作者话内的偏移顺延到该折叠块之后，其余按「跳过的作者话字符数」平移。
    /// 用于「从这里开始听」按原文起点裁剪当前页可见正文。
    /// </summary>
    public int CurrentPageSpokenOffset(long rawGlobal)
    {
        var cur = Current;
        if (cur is null || _ctx is null || !_pages.TryGet(_chapter, out var paged)) return 0;
        var chapter = _ctx.Index.Chapters[_chapter];
        var source = paged.Source;
        int pageStart = source.Map.ToClean(cur.Slice.StartCharOffset);
        int pageEnd = Math.Min(pageStart + cur.Slice.Text.Length, source.Text.Length);
        if (pageEnd <= pageStart) return 0;

        long localRaw = Math.Clamp(rawGlobal - chapter.CharOffset, 0, chapter.CharLength);
        int clean = Math.Clamp(source.Map.ToClean((int)Math.Min(localRaw, int.MaxValue)), pageStart, pageEnd);
        if (clean <= pageStart) return 0;

        var expanded = _expandedNotes.TryGetValue(_chapter, out var set) ? set : null;
        int visible = 0;
        int cursor = pageStart;
        foreach (var note in source.Notes)
        {
            if (note.End <= pageStart) continue;
            if (note.Start >= clean) break;
            if (expanded is not null && expanded.Contains(note.Index)) continue;
            int hiddenStart = Math.Max(note.Start, pageStart);
            if (hiddenStart > cursor) visible += Math.Max(0, Math.Min(hiddenStart, clean) - cursor);
            if (clean <= note.End)
                return visible;   // 目标落在折叠作者话内：顺延到折叠块之后
            cursor = Math.Max(cursor, note.End);
        }
        if (clean > cursor) visible += clean - cursor;
        return visible;
    }

    /// <summary>把当前页文本下标（净化文本坐标）换算为全书原文偏移。</summary>
    public long CurrentPageRawOffset(int pageTextIndex)
    {
        var cur = Current;
        if (cur is null || _ctx is null || !_pages.TryGet(_chapter, out var paged)) return 0;
        var chapter = _ctx.Index.Chapters[_chapter];
        int cleanStart = paged.Source.Map.ToClean(cur.Slice.StartCharOffset);
        int cleanIndex = Math.Clamp(cleanStart + pageTextIndex, 0, paged.Source.Text.Length);
        return chapter.CharOffset + paged.Source.Map.ToRaw(cleanIndex);
    }

    /// <summary>当前页覆盖的原文结束位置（全书坐标）。</summary>
    public long CurrentPageRawEnd
        => Current?.GlobalEndOffset ?? Current?.GlobalOffset ?? 0;

    private async Task SeekCoreAsync(long globalOffset, int? highlightLength, int generation, bool allowNoteExpand)
    {
        if (_ctx is null) return;
        var index = _ctx.Index.Chapters.Count > 0
            ? _ctx.Index.FindChapterByCharOffset(globalOffset)
            : 0;
        _pendingHighlight = highlightLength is { } length ? (globalOffset, Math.Max(length, 1)) : null;

        var paged = await LoadPagesAsync(index, generation);
        if (paged is null) return;

        // 搜索命中位于折叠态作者话内：先展开该作者话再重新分页，随后定位与高亮
        if (allowNoteExpand)
        {
            long localOffset = globalOffset - _ctx.Index.Chapters[index].CharOffset;
            if (TryFindNoteAt(paged.Source, localOffset, out int noteIndex) && !IsNoteExpanded(index, noteIndex))
            {
                if (!_expandedNotes.TryGetValue(index, out var set))
                {
                    set = [];
                    _expandedNotes[index] = set;
                }
                set.Add(noteIndex);
                _pages.Remove(index);
                paged = await LoadPagesAsync(index, generation);
                if (paged is null) return;
            }
        }

        var pages = paged.Pages;
        _chapter = index;
        long local = globalOffset - _ctx.Index.Chapters[index].CharOffset;
        int page = 0;
        for (; page < pages.Count - 1; page++)
            if (RawEndLocal(pages, page, _ctx.Index.Chapters[index].CharLength) > local) break;
        _page = pages.Count > 0 ? page : 0;
        Publish();
    }

    private static bool TryFindNoteAt(CleanedChapter chapter, long rawLocalOffset, out int noteIndex)
    {
        noteIndex = -1;
        if (chapter.Notes.Count == 0 || rawLocalOffset < 0) return false;
        foreach (var note in chapter.Notes)
        {
            int rawStart = chapter.Map.ToRaw(note.Start);
            int rawEnd = note.End > note.Start ? chapter.Map.ToRaw(note.End - 1) + 1 : rawStart;
            if (rawLocalOffset >= rawStart && rawLocalOffset < rawEnd)
            {
                noteIndex = note.Index;
                return true;
            }
        }
        return false;
    }

    private async Task ShowChapterAsync(int index, int page, int generation)
    {
        var paged = await LoadPagesAsync(index, generation);
        if (paged is null) return;
        _chapter = index;
        _page = paged.Pages.Count > 0 ? Math.Clamp(page, 0, paged.Pages.Count - 1) : 0;
        Publish();
    }

    private async Task<PagedChapter?> LoadPagesAsync(int index, int generation)
    {
        if (_ctx is null) return null;
        if (_pages.TryGet(index, out var cached)) return cached;

        string raw;
        try
        {
            raw = await _ctx.LoadChapterTextAsync(index, _cts!.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (!IsCurrent(generation))
        {
            return null;   // 已经有更新的操作，这次加载被取消
        }
        if (!IsCurrent(generation)) return null;

        CleanedChapter cleaned = ChapterCleaner(raw);
        if (!string.IsNullOrEmpty(raw) && cleaned.RawText.Length != raw.Length)
            cleaned = CleanedChapter.Identity(raw);   // 映射必须与原文一一对应，防御性兜底

        string displayTitle = _titleCleanerSafe(_ctx.Index.Chapters[index].Title);
        string? skipHeading = FindLeadingHeading(cleaned.Text, displayTitle);
        IReadOnlySet<int>? expanded = _expandedNotes.TryGetValue(index, out var set) ? set : null;

        var pages = EnsurePager().Paginate(cleaned, index, skipHeading, expanded);
        var paged = new PagedChapter(cleaned, pages);
        _pages.Add(index, paged);
        if (pages.Count > 0 && cleaned.Text.Length > 0)
            _charsPerPage = cleaned.Text.Length / (double)pages.Count;
        return paged;
    }

    private string _titleCleanerSafe(string rawTitle)
    {
        try
        {
            string title = TitleCleaner(rawTitle);
            return string.IsNullOrWhiteSpace(title) ? rawTitle : title;
        }
        catch
        {
            return rawTitle;
        }
    }

    /// <summary>
    /// 判断正文第一个非空段落是不是重复的章标题（原文首行常写成「第N章 标题（求月票）」，
    /// 标题显示清洗后与正文首行不完全相同，用标题清洗器比一次）。
    /// </summary>
    private string? FindLeadingHeading(string cleanedText, string displayTitle)
    {
        int start = 0;
        while (start < cleanedText.Length)
        {
            int nl = cleanedText.IndexOf('\n', start);
            int end = nl >= 0 ? nl : cleanedText.Length;
            int contentEnd = end > start && cleanedText[end - 1] == '\r' ? end - 1 : end;
            string line = cleanedText[start..contentEnd];
            if (line.Trim().Length > 0)
            {
                string trimmed = line.Trim();
                if (string.Equals(trimmed, displayTitle.Trim(), StringComparison.Ordinal))
                    return trimmed;
                if (string.Equals(_titleCleanerSafe(trimmed).Trim(), displayTitle.Trim(), StringComparison.Ordinal))
                    return trimmed;
                // 装饰标题（如「===第一章 标题===」）：去掉两侧装饰符后再与显示标题比较
                string bare = TocRuleGuards.StripDecoration(trimmed);
                if (!string.Equals(bare, trimmed, StringComparison.Ordinal)
                    && (string.Equals(bare, displayTitle.Trim(), StringComparison.Ordinal)
                        || string.Equals(_titleCleanerSafe(bare).Trim(), displayTitle.Trim(), StringComparison.Ordinal)))
                    return trimmed;
                return null;
            }
            if (nl < 0) break;
            start = nl + 1;
        }
        return null;
    }

    private static long RawEndLocal(IReadOnlyList<PageSlice> pages, int pageIndex, long chapterRawLength)
        => pageIndex + 1 < pages.Count ? pages[pageIndex + 1].StartCharOffset : chapterRawLength;

    private IChapterPager EnsurePager()
    {
        if (_spec is null)
            throw new InvalidOperationException("分页参数尚未设置，无法分页。");
        return _pager ??= _pagerFactory(_spec);
    }

    private void Publish()
    {
        if (_ctx is null || !_pages.TryGet(_chapter, out var paged) || paged.Pages.Count == 0)
        {
            Current = null;
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        var pages = paged.Pages;
        _page = Math.Clamp(_page, 0, pages.Count - 1);
        PageSlice slice = pages[_page];
        ChapterEntry chapter = _ctx.Index.Chapters[_chapter];
        long pageStart = chapter.CharOffset + slice.StartCharOffset;
        var map = paged.Source.Map;

        int highlightStart = -1, highlightLength = 0;
        if (_pendingHighlight is { } highlight)
        {
            long localRaw = highlight.Global - chapter.CharOffset;
            int rawStart = Math.Clamp((int)Math.Clamp(localRaw, int.MinValue, int.MaxValue), 0, map.Raw.Length);
            int rawEndIndex = Math.Clamp(rawStart + highlight.Length, rawStart, map.Raw.Length);
            int cleanStart = map.ToClean(slice.StartCharOffset);
            int cleanHs = map.ToClean(rawStart);
            int cleanHe = map.ToClean(rawEndIndex);
            int relative = cleanHs - cleanStart;
            if (relative >= 0 && relative < slice.Text.Length && cleanHe > cleanHs)
            {
                highlightStart = relative;
                highlightLength = Math.Min(cleanHe - cleanHs, slice.Text.Length - highlightStart);
            }
            _pendingHighlight = null;
        }

        double percent = _ctx.Index.TotalChars > 0 ? pageStart * 100.0 / _ctx.Index.TotalChars : 0;
        long rawEnd = chapter.CharOffset + RawEndLocal(pages, _page, chapter.CharLength);
        Current = new ReaderPage(
            _chapter,
            _titleCleanerSafe(chapter.Title),
            _page,
            pages.Count,
            slice,
            percent,
            highlightStart,
            highlightLength)
        {
            GlobalOffset = pageStart,
            GlobalEndOffset = rawEnd,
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
        _expandedNotes.Clear();
        _charsPerPage = 0;
        _pendingHighlight = null;
        _chapter = 0;
        _page = 0;
        Current = null;
    }
}
