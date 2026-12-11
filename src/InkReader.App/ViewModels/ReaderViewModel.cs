using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.App.Text;
using InkReader.App.ViewModels.Settings;
using InkReader.Core.Chaptering;
using InkReader.Core.Settings;
using InkReader.Data.Models;
using InkReader.Data.Services;

namespace InkReader.App.ViewModels;

/// <summary>
/// 阅读页：当前页、目录、书签、进度条、回退提示和朗读状态。
/// 阅读位置由 <see cref="ReaderSession"/> 管理，本类把会话的状态转换成界面显示的内容，
/// 并负责保存进度、维护书签和驱动朗读。
/// </summary>
public partial class ReaderViewModel : ObservableObject
{
    private static readonly TimeSpan ProgressSaveDelay = TimeSpan.FromMilliseconds(1500);

    private readonly LibraryService _library;
    private readonly SettingsViewModel _settings;
    private readonly TtsService _tts;
    private readonly IMessenger _messenger;
    private readonly DispatcherTimer _progressTimer;

    private CancellationTokenSource? _ttsCts;
    private bool _ttsActive;
    private long _bookId;
    private long? _resumeOffset;
    private PagerSpec? _pagerSpec;
    private bool _suppressChapterSelection;
    private (long Global, int Chapter, int Page)? _jumpBackFrom;
    private (long Global, int Chapter, int Page)? _dragStart;

    public ReaderViewModel(
        LibraryService library,
        SettingsViewModel settings,
        TtsService tts,
        IMessenger messenger)
    {
        _library = library;
        _settings = settings;
        _tts = tts;
        _messenger = messenger;

        Session = new ReaderSession(WpfChapterPager.Create);
        Session.Changed += OnSessionChanged;

        Search = new SearchViewModel(() => Session.Book);

        _progressTimer = new DispatcherTimer { Interval = ProgressSaveDelay };
        _progressTimer.Tick += OnProgressTimerTick;

        _settings.Running.PropertyChanged += OnSettingsChanged;
        _settings.Typography.PropertyChanged += OnSettingsChanged;
    }

    public ReaderSession Session { get; }

    public SearchViewModel Search { get; }

    public SettingsViewModel Settings => _settings;

    public ObservableCollection<ChapterItemVm> Chapters { get; } = [];

    public ObservableCollection<BookmarkVm> Bookmarks { get; } = [];

    // ---- 当前书与当前页 ----

    /// <summary>书名（不含扩展名）。</summary>
    [ObservableProperty]
    private string _bookTitle = string.Empty;

    /// <summary>是否已经打开一本书。界面据此显示阅读页。</summary>
    [ObservableProperty]
    private bool _isBookOpen;

    /// <summary>正在打开文件，导入按钮此时不可用。</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>当前页；尚未分页时为 null。</summary>
    [ObservableProperty]
    private ReaderPage? _currentPage;

    /// <summary>版心上方显示的章标题，只在每章第一页显示。</summary>
    [ObservableProperty]
    private string _headerText = string.Empty;

    /// <summary>进度条的值（全书百分比）。</summary>
    [ObservableProperty]
    private double _progressPercent;

    /// <summary>底栏的页码文字。</summary>
    [ObservableProperty]
    private string _pageInfoText = string.Empty;

    [ObservableProperty]
    private string _runningHeadText = string.Empty;

    [ObservableProperty]
    private string _runningFootLeftText = string.Empty;

    [ObservableProperty]
    private string _runningFootRightText = string.Empty;

    [ObservableProperty]
    private string _runningFootSingleText = string.Empty;

    /// <summary>页脚是否左右分列（左页码、右进度）。其余对齐方式由单行承接。</summary>
    public bool IsFootSplit => _settings.Typography.Model.FootAlign == FootAlign.Split;

    /// <summary>当前章的序号文字，例如「第四章」。</summary>
    public string ChapterTitle => CurrentPage?.ChapterTitle ?? string.Empty;

    /// <summary>顶栏标题中书名后面的分隔。</summary>
    public string BookTitleLabel => IsBookOpen ? BookTitle + " · " : string.Empty;

    partial void OnBookTitleChanged(string value)
    {
        OnPropertyChanged(nameof(BookTitleLabel));
        RefreshRunningTexts();
    }

    partial void OnIsBookOpenChanged(bool value) => OnPropertyChanged(nameof(BookTitleLabel));

    // ---- 进度条与回退提示 ----

    /// <summary>正在拖动进度条。拖动过程中页码只预览目标百分比，不跳页。</summary>
    [ObservableProperty]
    private bool _isDraggingProgress;

    [ObservableProperty]
    private double _previewPercent;

    partial void OnIsDraggingProgressChanged(bool value) => RefreshDerived();

    partial void OnPreviewPercentChanged(double value) => RefreshDerived();

    [ObservableProperty]
    private bool _jumpBackVisible;

    [ObservableProperty]
    private string _jumpBackText = string.Empty;

    // ---- 朗读 ----

    [ObservableProperty]
    private bool _isTtsActive;

    /// <summary>朗读已暂停。</summary>
    [ObservableProperty]
    private bool _isTtsPaused;

    public string TtsPauseText => IsTtsPaused ? "已暂停 · 点击继续" : "暂停 / 继续";

    partial void OnIsTtsPausedChanged(bool value) => OnPropertyChanged(nameof(TtsPauseText));

    // ---- 目录与书签 ----

    [ObservableProperty]
    private ChapterItemVm? _selectedChapter;

    [ObservableProperty]
    private BookmarkVm? _selectedBookmark;

    partial void OnSelectedChapterChanged(ChapterItemVm? value)
    {
        if (_suppressChapterSelection || value is null) return;
        PendingChapterJump = JumpToChapterAsync(value.Index);
    }

    /// <summary>
    /// 目录里选中章之后正在进行的跳章任务。绑定触发的跳章无法等待，
    /// 这里留下任务供测试和探针对齐时序；跳章失败时写崩溃日志。
    /// </summary>
    internal Task? PendingChapterJump { get; private set; }

    private async Task JumpToChapterAsync(int index)
    {
        try { await Session.GoToChapterAsync(index); }
        catch (Exception ex) { App.WriteCrashLog("Chapter", ex); }
    }

    // ---- 打开与关闭 ----

    /// <summary>
    /// 打开一本书并显示阅读页。打开过程中如果有新的操作，旧书的打开结果会被丢弃。
    /// </summary>
    public async Task<bool> OpenBookAsync(string path)
    {
        StopTts();
        IsBusy = true;
        _messenger.Send(new Messages.Toast("正在打开…"));

        long bookId = 0;
        bool fromCache = false;
        bool opened;
        try
        {
            opened = await Session.OpenAsync(async token =>
            {
                var (ctx, id, cached) = await _library.OpenBookAsync(path, null, token);
                bookId = id;
                fromCache = cached;
                return ctx;
            });
        }
        catch (Exception ex)
        {
            _messenger.Send(new Messages.Toast("打开失败：" + ex.Message));
            IsBusy = false;
            return false;
        }
        if (!opened)
        {
            IsBusy = false;
            return false;
        }
        IsBusy = false;
        _bookId = bookId;
        _resumeOffset = null;
        _jumpBackFrom = null;
        HideJumpBack();

        BookTitle = Path.GetFileNameWithoutExtension(path);
        Chapters.Clear();
        foreach (var chapter in Session.Chapters)
            Chapters.Add(new ChapterItemVm { Index = chapter.Index, Title = chapter.Title });
        await LoadBookmarksAsync();
        if (!Session.IsOpen) return false;   // 打开过程中用户已经返回书架

        IsBookOpen = true;
        _messenger.Send(new Messages.ReaderOpened($"{Path.GetFileName(path)} - 墨阅 InkReader"));

        // 恢复上次进度：文件被修改时，按偏移查找章节会自动落在合法的章内
        var saved = await _library.LoadProgressAsync(_bookId);
        if (!Session.IsOpen) return false;
        if (saved is not null)
        {
            var chapters = Session.Chapters;
            int index = Math.Clamp(saved.ChapterIndex, 0, Math.Max(0, chapters.Count - 1));
            long local = Math.Clamp(saved.ChapterCharOffset, 0, chapters[index].CharLength);
            _resumeOffset = chapters[index].CharOffset + local;
        }

        await RepaginateAsync();
        _messenger.Send(new Messages.Toast(fromCache ? "章节索引缓存命中，秒开" : "索引完成"));
        return true;
    }

    /// <summary>更新分页参数（版心尺寸或排版变化），分页后停留在原来的阅读位置。</summary>
    public async Task SetPagerSpecAsync(PagerSpec spec)
    {
        if (spec == _pagerSpec && Session.IsOpen && Session.Current is not null) return;
        _pagerSpec = spec;
        await RepaginateAsync();
    }

    private async Task RepaginateAsync()
    {
        if (_pagerSpec is not { } spec || !Session.IsOpen) return;
        await Session.RepaginateAsync(spec);
        if (_resumeOffset is { } resume)
        {
            _resumeOffset = null;
            await Session.SeekToOffsetAsync(resume);
        }
    }

    /// <summary>返回书架之前调用：停止朗读、取消搜索并保存进度。</summary>
    public async Task CloseBookAsync()
    {
        StopTts();
        Search.Cancel();
        _progressTimer.Stop();
        await FlushProgressAsync();
        Session.Close();
        IsBookOpen = false;
        Chapters.Clear();
        Bookmarks.Clear();
        _resumeOffset = null;
        HideJumpBack();
    }

    /// <summary>程序退出之前调用：保存进度并释放朗读引擎。</summary>
    public async Task ShutdownAsync()
    {
        await CloseBookAsync();
        _tts.Dispose();
    }

    // ---- 会话变化 ----

    private void OnSessionChanged(object? sender, EventArgs e) => ApplyCurrentPage();

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => RefreshDerived();

    /// <summary>把会话的当前页转换成界面上的各项内容。</summary>
    private void ApplyCurrentPage()
    {
        var page = Session.Current;
        bool hasPages = page is not null;
        CurrentPage = page;
        OnPropertyChanged(nameof(ChapterTitle));
        OnPropertyChanged(nameof(BookTitleLabel));

        int chapter = page?.ChapterIndex ?? -1;
        for (int i = 0; i < Chapters.Count; i++)
            Chapters[i].IsCurrent = i == chapter;
        UpdateChapterEstimates();

        _suppressChapterSelection = true;
        SelectedChapter = chapter >= 0 && chapter < Chapters.Count ? Chapters[chapter] : null;
        _suppressChapterSelection = false;

        ProgressPercent = page?.Percent ?? 0;
        RefreshDerived();
        ScheduleProgressSave();
    }

    /// <summary>重新计算依赖当前页和设置的文字。</summary>
    private void RefreshDerived()
    {
        var page = CurrentPage;
        HeaderText = page is { PageIndex: 0 } ? page.ChapterTitle : string.Empty;
        PageInfoText = IsDraggingProgress
            ? $"目标 {PreviewPercent:0}%"
            : page is null ? string.Empty : $"{page.PageIndex + 1} / {page.PageCount} · {page.Percent:0}%";
        OnPropertyChanged(nameof(IsFootSplit));
        RefreshRunningTexts();
    }

    private void RefreshRunningTexts()
    {
        var running = _settings.Running.Model;
        var page = CurrentPage;
        string chapter = page?.ChapterTitle ?? string.Empty;
        int pageNo = page is null ? 0 : page.PageIndex + 1;
        int pageCount = page?.PageCount ?? 0;
        string progress = $"{ProgressPercent:0}%";

        RunningHeadText = running.Head switch
        {
            RunningHeadMode.Chapter => chapter,
            RunningHeadMode.BookAndChapter => $"{BookTitle} · {chapter}",
            RunningHeadMode.Custom => FillTemplate(running.HeadCustom, chapter, pageNo, pageCount, progress),
            _ => string.Empty,
        };

        string pagePart = running.FootShowsPage && pageCount > 0 ? $"本章 {pageNo} / {pageCount} 页" : string.Empty;
        string progressPart = running.FootShowsProgress ? $"全书 {progress}" : string.Empty;

        if (IsFootSplit)
        {
            RunningFootLeftText = pagePart;
            RunningFootRightText = progressPart;
            RunningFootSingleText = string.Empty;
        }
        else
        {
            RunningFootLeftText = string.Empty;
            RunningFootRightText = string.Empty;
            RunningFootSingleText = running.Foot == RunningFootMode.Custom
                ? FillTemplate(running.FootCustom, chapter, pageNo, pageCount, progress)
                : string.Join(" · ", new[] { pagePart, progressPart }.Where(s => s.Length > 0));
        }
    }

    /// <summary>占位符填充：进度与底栏进度条同源；页码取本章第 N / 共 M。</summary>
    private string FillTemplate(string template, string chapter, int pageNo, int pageCount, string progress)
        => RunningHeadFoot.FillPlaceholders(template, BookTitle, chapter, pageNo, pageCount, progress);

    /// <summary>用已分页章节的「每页字符数」估算其余章节的页数（目录右侧的数字）。</summary>
    private void UpdateChapterEstimates()
    {
        double charsPerPage = Session.CharsPerPage;
        if (charsPerPage <= 0) return;
        var chapters = Session.Chapters;
        foreach (var item in Chapters)
        {
            long length = chapters.Count > item.Index ? chapters[item.Index].CharLength : 0;
            string estimate = $"{Math.Max(1, (int)Math.Ceiling(length / charsPerPage))} 页";
            if (item.PageCount != estimate)
                item.PageCount = estimate;
        }
    }

    // ---- 进度保存（防抖） ----

    private void ScheduleProgressSave()
    {
        if (!Session.IsOpen) return;
        _progressTimer.Stop();
        _progressTimer.Start();
    }

    private void OnProgressTimerTick(object? sender, EventArgs e)
    {
        _progressTimer.Stop();
        _ = FlushProgressSafelyAsync();
    }

    private async Task FlushProgressSafelyAsync()
    {
        try { await FlushProgressAsync(); }
        catch (Exception ex) { App.WriteCrashLog("Progress", ex); }
    }

    private async Task FlushProgressAsync()
    {
        if (!Session.IsOpen || Session.Position is not { } position) return;
        await _library.SaveProgressAsync(_bookId,
            new ProgressSnapshot(position.ChapterIndex, position.ChapterCharOffset, position.Percent, DateTimeOffset.UtcNow));
    }

    // ---- 翻页与跳转 ----

    // 用户主动翻页或跳转之后，不再回到上次保存的阅读位置
    [RelayCommand]
    private async Task NextPageAsync()
    {
        HideJumpBack();
        _resumeOffset = null;
        await Session.NextPageAsync();
    }

    [RelayCommand]
    private async Task PrevPageAsync()
    {
        HideJumpBack();
        _resumeOffset = null;
        await Session.PrevPageAsync();
    }

    [RelayCommand]
    private Task GoToChapterAsync(ChapterItemVm? chapter)
    {
        if (chapter is null) return Task.CompletedTask;
        _resumeOffset = null;
        return Session.GoToChapterAsync(chapter.Index);
    }

    /// <summary>拖动开始：记录拖动前的位置，作为回退提示的目标。</summary>
    [RelayCommand]
    private void BeginSeek()
    {
        if (CurrentPage is not { } page) return;
        _dragStart = (page.GlobalOffset, page.ChapterIndex, page.PageIndex);
        IsDraggingProgress = true;
    }

    /// <summary>拖动过程中更新预览的百分比。</summary>
    public void PreviewSeek(double percent) => PreviewPercent = percent;

    /// <summary>拖动结束，跳到目标百分比。</summary>
    [RelayCommand]
    private async Task CommitSeekAsync(double? percent)
    {
        IsDraggingProgress = false;
        if (percent is { } value)
            await SeekCoreAsync(value, _dragStart);
        _dragStart = null;
    }

    /// <summary>点击进度条：跳到目标百分比，回退目标是点击前的位置。</summary>
    [RelayCommand]
    private Task SeekToPercentAsync(double? percent)
    {
        if (CurrentPage is not { } page) return Task.CompletedTask;
        return SeekCoreAsync(percent ?? 0, (page.GlobalOffset, page.ChapterIndex, page.PageIndex));
    }

    /// <summary>按全书百分比跳页；落点与起点不同时显示回退提示。</summary>
    private async Task SeekCoreAsync(double percent, (long Global, int Chapter, int Page)? from)
    {
        if (!Session.IsOpen || Session.Book is not { } book || book.Index.TotalChars <= 0) return;
        _resumeOffset = null;
        long target = Math.Clamp((long)(book.Index.TotalChars * percent / 100.0), 0, book.Index.TotalChars - 1);
        await Session.SeekToOffsetAsync(target);

        var page = Session.Current;
        if (page is not null && from is { } start && (page.ChapterIndex != start.Chapter || page.PageIndex != start.Page))
            ShowJumpBack(start);
    }

    [RelayCommand]
    private async Task JumpBackAsync()
    {
        if (_jumpBackFrom is not { } from) return;
        HideJumpBack();
        await Session.SeekToOffsetAsync(from.Global);
    }

    [RelayCommand]
    private void HideJumpBack()
    {
        JumpBackVisible = false;
        _jumpBackFrom = null;
    }

    /// <summary>走查探针：直接显示一条回到指定位置的回退提示。</summary>
    internal void ShowJumpBack(long global, int chapter, int page) => ShowJumpBack((global, chapter, page));

    private void ShowJumpBack((long Global, int Chapter, int Page) from)
    {
        _jumpBackFrom = from;
        JumpBackText = $"回到{ChapterOrdinalLabel(from.Chapter)} 第 {from.Page + 1} 页";
        JumpBackVisible = true;
    }

    /// <summary>回退提示文字里的章序号：章标题的首个词形如「第二十四章」时直接使用，否则按章序数生成。</summary>
    private string ChapterOrdinalLabel(int chapterIndex)
    {
        var chapters = Session.Chapters;
        if (chapterIndex < 0 || chapterIndex >= chapters.Count)
            return $"第 {chapterIndex + 1} 章";
        string title = chapters[chapterIndex].Title.Trim();
        int space = title.IndexOf(' ');
        string head = space > 0 ? title[..space] : title;
        return head.StartsWith("第", StringComparison.Ordinal) && head.EndsWith("章", StringComparison.Ordinal)
            ? head : $"第 {chapterIndex + 1} 章";
    }

    // ---- 书签 ----

    [RelayCommand]
    private async Task AddBookmarkAsync()
    {
        if (Session.Current is not { } page || Session.Book is not { } book) return;
        var chapter = book.Index.Chapters[page.ChapterIndex];
        long local = page.GlobalOffset - chapter.CharOffset;
        await _library.AddBookmarkAsync(_bookId, page.ChapterIndex, local, CurrentPagePlainText(), null);
        await LoadBookmarksAsync();
        _messenger.Send(new Messages.Toast("已在当前位置添加书签"));
    }

    [RelayCommand]
    private async Task RemoveBookmarkAsync(BookmarkVm? bookmark)
    {
        if (bookmark is null) return;
        await _library.RemoveBookmarkAsync(bookmark.Id);
        await LoadBookmarksAsync();
    }

    [RelayCommand]
    private Task JumpToBookmarkAsync(BookmarkVm? bookmark)
    {
        if (bookmark is null) return Task.CompletedTask;
        HideJumpBack();
        return Session.SeekToOffsetAsync(bookmark.GlobalOffset, 1);
    }

    [RelayCommand]
    private Task JumpToSearchResultAsync(SearchResultVm? result)
    {
        if (result is null) return Task.CompletedTask;
        HideJumpBack();
        return Session.SeekToOffsetAsync(result.GlobalOffset, result.KeywordLength);
    }

    private async Task LoadBookmarksAsync()
    {
        var book = Session.Book;
        Bookmarks.Clear();
        if (book is null) return;

        var bookmarks = await _library.GetBookmarksAsync(_bookId);
        foreach (var b in bookmarks)
        {
            var chapter = book.Index.Chapters[Math.Clamp(b.ChapterIndex, 0, book.Index.Chapters.Count - 1)];
            double percent = book.Index.TotalChars > 0
                ? (chapter.CharOffset + b.CharOffset) * 100.0 / book.Index.TotalChars : 0;
            Bookmarks.Add(new BookmarkVm
            {
                Id = b.Id,
                Title = chapter.Title,
                Excerpt = b.Excerpt is { Length: > 0 } excerpt ? CollapseSpaces(excerpt) : "（无摘要）",
                Meta = $"{percent:0}% · {b.CreatedAt.LocalDateTime:MM-dd HH:mm}",
                GlobalOffset = chapter.CharOffset + b.CharOffset,
            });
        }
    }

    /// <summary>当前页的纯文本，用作书签摘要；重复的章标题和多余空白被去掉，最长 60 个字符。</summary>
    private string CurrentPagePlainText()
    {
        string text = Session.CurrentPageText();
        if (text.Length == 0) return string.Empty;
        string flat = CollapseSpaces(text.Replace("\r", " ").Replace("\n", " "));
        string title = CurrentPage?.ChapterTitle.Trim() ?? string.Empty;
        if (title.Length > 0 && flat.StartsWith(title, StringComparison.Ordinal))
            flat = flat[title.Length..].Trim();
        return flat.Length > 60 ? flat[..60] + "…" : flat;
    }

    /// <summary>摘要里的连续空白（换行 + 全角缩进）压成单个空格，避免行中出现大缺口。</summary>
    public static string CollapseSpaces(string text)
        => Regex.Replace(text ?? string.Empty, @"[ \t\u3000\u00A0]{2,}", " ").Trim();

    // ---- 朗读 ----

    [RelayCommand]
    private async Task ToggleTtsAsync()
    {
        if (_ttsActive)
        {
            StopTts();
            return;
        }
        if (!Session.IsOpen) return;

        _ttsActive = true;
        _ttsCts = new CancellationTokenSource();
        IsTtsActive = true;
        _messenger.Send(new Messages.Toast("朗读开始"));
        try
        {
            await TtsReadLoopAsync(_ttsCts.Token);
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        finally
        {
            _ttsActive = false;
            IsTtsActive = false;
            IsTtsPaused = false;
        }
    }

    private async Task TtsReadLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _ttsActive && Session.IsOpen)
        {
            string text = Session.CurrentPageText();
            if (text.Length == 0) break;

            await _tts.SpeakUntilEndAsync(text, ct);
            if (ct.IsCancellationRequested || !_ttsActive) break;

            HideJumpBack();
            bool advanced = await Session.NextPageAsync();
            if (!advanced)
            {
                _messenger.Send(new Messages.Toast("全书朗读完毕"));
                break;
            }
        }
    }

    [RelayCommand]
    private void ToggleTtsPause()
    {
        if (!IsTtsActive) return;
        if (_tts.IsPaused)
        {
            _tts.Resume();
            IsTtsPaused = false;
        }
        else
        {
            _tts.Pause();
            IsTtsPaused = true;
        }
    }

    private void StopTts()
    {
        if (!_ttsActive) return;
        _ttsActive = false;
        _ttsCts?.Cancel();
        _tts.StopAll();
        IsTtsActive = false;
        IsTtsPaused = false;
    }

    // ---- 抽屉页签 ----

    [RelayCommand]
    private void OpenBookmarks() => _messenger.Send(new Messages.OpenDrawer(DrawerTab.Bookmarks));

    [RelayCommand]
    private void OpenSearch() => _messenger.Send(new Messages.OpenDrawer(DrawerTab.Search));

    [RelayCommand]
    private void OpenSettings() => _messenger.Send(new Messages.OpenDrawer(DrawerTab.Settings));

    // ---- 返回书架 ----

    [RelayCommand]
    private void BackToShelf() => _messenger.Send(new Messages.BackToShelf());
}
