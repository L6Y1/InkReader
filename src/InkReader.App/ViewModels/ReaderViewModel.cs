using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.Text;
using InkReader.App.ViewModels.Settings;
using InkReader.App.ViewModels.Speech;
using InkReader.Core.Chaptering;
using InkReader.Core.EncodingDetection;
using InkReader.Core.IO;
using InkReader.Core.Settings;
using InkReader.Data.Models;
using InkReader.Data.Services;
using InkReader.Speech;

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
    private readonly SpeechSettingsStore? _speechSettings;

    private CancellationTokenSource? _ttsCts;
    private bool _ttsActive;

    // 云端分角色朗读
    private IAudioPlayer? _audioPlayer;
    private CloudSpeechService? _cloud;
    private CancellationTokenSource? _cloudCts;
    private SpokenLine[] _cloudLines = [];

    private long _bookId;

    /// <summary>当前打开的书在书库中的 ID；未打开书时为 0。</summary>
    public long CurrentBookId => _bookId;

    private long? _resumeOffset;
    private PagerSpec? _pagerSpec;
    private bool _suppressChapterSelection;
    private bool _suppressCleanupReload;
    private (long Global, int Chapter, int Page)? _jumpBackFrom;
    private (long Global, int Chapter, int Page)? _dragStart;
    private CancellationTokenSource? _tocRebuildCts;
    private int _tocRebuildGeneration;

    public ReaderViewModel(
        LibraryService library,
        SettingsViewModel settings,
        TtsService tts,
        IMessenger messenger,
        SpeechSettingsStore? speechSettings = null,
        IAudioPlayer? audioPlayer = null)
    {
        _library = library;
        _settings = settings;
        _tts = tts;
        _messenger = messenger;
        _speechSettings = speechSettings;
        _audioPlayer = audioPlayer;

        Session = new ReaderSession(WpfChapterPager.Create);
        // 净化只在阅读会话加载章节时发生：规则或总开关变化后由 Cleanup.Changed 触发重排
        Session.ChapterCleaner = raw => _settings.Replacement.CleanChapter(raw);
        Session.TitleCleaner = raw => _settings.Replacement.CleanTitle(raw);
        Session.Changed += OnSessionChanged;

        Search = new SearchViewModel(() => Session.Book, () => _settings.Replacement.Engine, ChapterDisplayTitle);
        _settings.Replacement.Changed += OnCleanupChanged;
        _settings.Toc.Changed += OnTocRulesChanged;
        Speech = new SpeechPanelViewModel(this, speechSettings, messenger);
        _isCloudMode = speechSettings?.Mode == TtsReadMode.Cloud;
        if (speechSettings is not null)
        {
            speechSettings.ModeChanged += (_, _) => IsCloudMode = speechSettings.Mode == TtsReadMode.Cloud;
            // 换档只影响「显示上是否带跨档后缀」与之后的新角色自动分配，不打断正在进行的朗读
            speechSettings.TierChanged += (_, _) => OnTierChanged();
            // 切换平台 / 豆包目录拉取完成：刷新角标、角色音色名与常驻目录提示条
            speechSettings.CatalogChanged += (_, _) => OnCatalogChanged();
        }

        _progressTimer = new DispatcherTimer { Interval = ProgressSaveDelay };
        _progressTimer.Tick += OnProgressTimerTick;

        _settings.Running.PropertyChanged += OnSettingsChanged;
        _settings.Typography.PropertyChanged += OnSettingsChanged;

        // 设置 · 朗读里的试听：播放器归阅读页，设置页只发消息，避免两个播放器抢声
        _messenger.Register<Messages.PreviewVoice>(this, (_, message) => _ = PreviewVoiceAsync(message.VoiceId));

        InitSpeechHome();
    }

    public ReaderSession Session { get; }

    public SearchViewModel Search { get; }

    public SettingsViewModel Settings => _settings;

    public ObservableCollection<ChapterItemVm> Chapters { get; } = [];

    /// <summary>目录列表的展示行：有卷分组时为「卷头 + 展开组的章节」，平铺时就是全部章节。</summary>
    public ObservableCollection<object> TocItems { get; } = [];

    private readonly List<TocGroupVm> _tocGroups = [];
    private readonly HashSet<int> _collapsedGroups = [];

    /// <summary>本书的卷分组（无分组时为空）。折叠状态只在本次打开期间保留。</summary>
    public IReadOnlyList<TocGroupVm> TocGroups => _tocGroups;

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
        RefreshRunningTexts(CurrentPage);
        NotifySpeechHome();
    }

    partial void OnIsBookOpenChanged(bool value) => OnPropertyChanged(nameof(BookTitleLabel));

    // ---- 进度条与回退提示 ----

    /// <summary>正在拖动进度条。拖动过程中页码只预览目标百分比，不跳页。</summary>
    [ObservableProperty]
    private bool _isDraggingProgress;

    [ObservableProperty]
    private double _previewPercent;

    partial void OnIsDraggingProgressChanged(bool value) => RefreshDerived(CurrentPage);

    partial void OnPreviewPercentChanged(double value) => RefreshDerived(CurrentPage);

    [ObservableProperty]
    private bool _jumpBackVisible;

    [ObservableProperty]
    private string _jumpBackText = string.Empty;

    // ---- 朗读 ----

    /// <summary>
    /// 这一次朗读的起点（全局字符偏移）。null = 从当前页第一句开始（顶栏喇叭的默认行为）；
    /// 选中文字「从这里开始听」会把它设成选区起点，读起来之后立刻清空，下一次点击仍按默认走。
    /// </summary>
    private long? _speechStartGlobal;

    /// <summary>最近一次朗读实际使用的起点（测试与探针观察用；默认 = 当前页起点）。</summary>
    internal long LastSpeechStart { get; private set; }

    [ObservableProperty]
    private bool _isTtsActive;

    /// <summary>朗读已暂停。</summary>
    [ObservableProperty]
    private bool _isTtsPaused;

    /// <summary>当前朗读方式是否为「AI 分角色」（设置里的选择，随设置变化）。</summary>
    [ObservableProperty]
    private bool _isCloudMode;

    /// <summary>正在分析本章（云端朗读的准备工作）。</summary>
    [ObservableProperty]
    private bool _isAnalyzingSpeech;

    [ObservableProperty]
    private bool _hasSpeechError;

    [ObservableProperty]
    private string _speechErrorText = string.Empty;

    [ObservableProperty]
    private bool _speechErrorCanRetry;

    [ObservableProperty]
    private bool _speechErrorCanOpenSettings;

    /// <summary>当前朗读的角色名。</summary>
    [ObservableProperty]
    private string _ttsSpeaker = string.Empty;

    [ObservableProperty]
    private string _ttsVoiceName = string.Empty;

    /// <summary>当前句的前 40 字，朗读面板的卡片用。</summary>
    [ObservableProperty]
    private string _ttsLinePreview = string.Empty;

    [ObservableProperty]
    private int _ttsLineIndex;

    [ObservableProperty]
    private int _ttsLineCount;

    public string TtsPauseText => IsTtsPaused ? "已暂停 · 点击继续" : "暂停 / 继续";

    public bool IsSpeechPlaying => IsTtsActive && !IsAnalyzingSpeech && !IsTtsPaused;

    /// <summary>状态行文字：在线 · 平台 · 第 N / M 句。</summary>
    public string SpeechStageText
    {
        get
        {
            if (IsAnalyzingSpeech) return "正在分析本章…";
            if (!IsTtsActive) return IsCloudMode ? "AI 分角色 · 未开始" : "系统朗读（离线）";
            string progress = TtsLineCount > 0 ? $" · 第 {TtsLineIndex + 1} / {TtsLineCount} 句" : string.Empty;
            string paused = IsTtsPaused ? "已暂停" : "在线";
            return paused + progress;
        }
    }

    partial void OnIsTtsPausedChanged(bool value)
    {
        OnPropertyChanged(nameof(TtsPauseText));
        OnPropertyChanged(nameof(IsSpeechPlaying));
        OnPropertyChanged(nameof(SpeechStageText));
        NotifySpeechHome();
    }

    partial void OnIsTtsActiveChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSpeechPlaying));
        OnPropertyChanged(nameof(SpeechStageText));
        NotifySpeechHome();
    }

    partial void OnIsAnalyzingSpeechChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSpeechPlaying));
        OnPropertyChanged(nameof(SpeechStageText));
        NotifySpeechHome();
    }

    partial void OnIsCloudModeChanged(bool value)
    {
        OnPropertyChanged(nameof(SpeechStageText));
        OnPropertyChanged(nameof(ShowCatalogMissing));
        Speech.OnModeChanged();
        NotifySpeechHome();
    }

    /// <summary>
    /// 朗读页签的常驻目录提示条（规范 v2.8 §3.13）：豆包平台 + AI 分角色 + 音色目录为空 / 未获取。
    /// 与错误提示条分开：目录未获取时点「开始朗读」不新增错误条，继续只显示这一条。
    /// </summary>
    public bool ShowCatalogMissing
        => IsCloudMode
           && _speechSettings is { IsDoubaoProvider: true } settings
           && settings.Catalog.Voices.Count == 0;

    public string CatalogMissingText { get; } =
        "音色列表未获取：请先到「设置 · 朗读 › 在线服务」填写火山引擎 AccessKey 与 SecretKey 并刷新音色列表。";

    partial void OnTtsLineIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SpeechStageText));
        NotifySpeechHome();
    }

    partial void OnTtsLineCountChanged(int value)
    {
        OnPropertyChanged(nameof(SpeechStageText));
        NotifySpeechHome();
    }

    public SpeechPanelViewModel Speech { get; }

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

    /// <summary>点击卷头：收起 / 展开该组；只增删该组的章节行，不改变当前章和阅读位置。</summary>
    [RelayCommand]
    private void ToggleTocGroup(TocGroupVm? group)
    {
        if (group is null) return;
        int pos = TocItems.IndexOf(group);
        if (pos < 0) return;

        if (group.IsExpanded)
        {
            group.IsExpanded = false;
            _collapsedGroups.Add(group.GroupIndex);
            while (pos + 1 < TocItems.Count
                   && TocItems[pos + 1] is ChapterItemVm next
                   && next.GroupIndex == group.GroupIndex)
                TocItems.RemoveAt(pos + 1);
        }
        else
        {
            group.IsExpanded = true;
            _collapsedGroups.Remove(group.GroupIndex);
            int insertAt = pos + 1;
            int end = Math.Min(group.StartChapter + group.ChapterCount, Chapters.Count);
            for (int i = group.StartChapter; i < end; i++)
                TocItems.Insert(insertAt++, Chapters[i]);
        }

        SyncTocSelection();
    }

    /// <summary>目录行折叠状态变化后，把选中项同步回当前章（当前章被收起时清空选中）。</summary>
    private void SyncTocSelection()
    {
        int current = Session.Current?.ChapterIndex ?? -1;
        bool visible = current >= 0 && current < Chapters.Count && IsChapterVisibleInToc(current);
        _suppressChapterSelection = true;
        SelectedChapter = visible ? Chapters[current] : null;
        _suppressChapterSelection = false;
    }

    private bool IsChapterVisibleInToc(int chapterIndex)
        => chapterIndex >= 0 && chapterIndex < Chapters.Count
           && (Chapters[chapterIndex].GroupIndex < 0
               || !_collapsedGroups.Contains(Chapters[chapterIndex].GroupIndex));

    /// <summary>按索引的分组信息搭建目录展示行；没有卷分组的书直接平铺。</summary>
    private void BuildToc()
    {
        TocItems.Clear();
        _tocGroups.Clear();
        _collapsedGroups.Clear();

        var index = Session.Book?.Index;
        if (index is null) return;
        if (!index.HasGroups)
        {
            foreach (var chapter in Chapters) TocItems.Add(chapter);
            return;
        }

        foreach (var source in index.Groups)
        {
            var group = new TocGroupVm
            {
                GroupIndex = source.Index,
                // 卷名同样只做显示清洗；隐含分组是切出来的占位块，不套标题规则
                Title = source.IsImplicit ? source.Title : CleanTitleForDisplay(source.Title),
                IsImplicit = source.IsImplicit,
                StartChapter = source.StartChapter,
                ChapterCount = source.ChapterCount,
            };
            _tocGroups.Add(group);
            TocItems.Add(group);
            int end = Math.Min(source.StartChapter + source.ChapterCount, Chapters.Count);
            for (int i = source.StartChapter; i < end; i++)
                TocItems.Add(Chapters[i]);
        }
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
        Speech.Clear();
        ClearSpeechError();
        IsBusy = true;
        CancelTocRebuild();
        _messenger.Send(new Messages.Toast("正在打开…"));

        long bookId = 0;
        bool fromCache = false;
        bool opened;
        string bookTitle = Path.GetFileNameWithoutExtension(path);
        try
        {
            opened = await Session.OpenAsync(async token =>
            {
                // 先登记书籍拿到 id，再载入本书目录规则并构建引擎；缓存指纹与章节索引都用它
                var (ctx, id, cached) = await _library.OpenBookAsync(path, null, token,
                    id => _settings.Toc.PrepareForBookAsync(id, bookTitle));
                bookId = id;
                fromCache = cached;
                return ctx;
            });
        }
        catch (Exception ex)
        {
            _settings.Toc.DetachBook();
            _messenger.Send(new Messages.Toast("打开失败：" + ex.Message));
            IsBusy = false;
            return false;
        }
        if (!opened)
        {
            _settings.Toc.DetachBook();
            IsBusy = false;
            return false;
        }
        IsBusy = false;
        _bookId = bookId;
        _resumeOffset = null;
        _jumpBackFrom = null;
        HideJumpBack();

        BookTitle = bookTitle;

        // 先挂载当前书的净化配置（本书规则与忽略表），再建目录、加载书签与分页：
        // 挂载会触发 Cleanup.Changed，此处由 _suppressCleanupReload 挡掉，避免和打开流程竞争
        _suppressCleanupReload = true;
        try
        {
            if (Session.IsOpen && Session.Book is { } context)
                await _settings.Replacement.AttachBookAsync(_bookId, context, BookTitle);
        }
        finally
        {
            _suppressCleanupReload = false;
        }
        if (!Session.IsOpen)
        {
            if (_settings.Replacement.BookId == _bookId) _settings.Replacement.DetachBook();
            _settings.Toc.DetachBook();
            return false;   // 打开过程中用户已经返回书架
        }

        _settings.Toc.BindIndex(_bookId, Session.Book?.Index);
        RebuildChapterListFromSession();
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
        _messenger.Send(new Messages.Toast(
            (fromCache ? "章节索引缓存命中，秒开" : "索引完成") + _settings.Replacement.OpenToastSuffix));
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
        Speech.Clear();
        ClearSpeechError();
        CancelTocRebuild();
        Search.Cancel();
        _progressTimer.Stop();
        await FlushProgressAsync();
        Session.Close();
        IsBookOpen = false;
        Chapters.Clear();
        TocItems.Clear();
        _tocGroups.Clear();
        _collapsedGroups.Clear();
        Bookmarks.Clear();
        _resumeOffset = null;
        HideJumpBack();
        _settings.Replacement.DetachBook();
        _settings.Toc.DetachBook();
    }

    /// <summary>程序退出之前调用：保存进度并释放朗读引擎。</summary>
    public async Task ShutdownAsync()
    {
        await CloseBookAsync();
        _tts.Dispose();
        _audioPlayer?.Dispose();
        _audioPlayer = null;
    }

    // ---- 会话变化 ----

    private void OnSessionChanged(object? sender, EventArgs e) => ApplyCurrentPage();

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => RefreshDerived(CurrentPage);

    /// <summary>把会话的当前页转换成界面上的各项内容。</summary>
    private void ApplyCurrentPage()
    {
        var page = Session.Current;
        OnPropertyChanged(nameof(BookTitleLabel));

        int chapter = page?.ChapterIndex ?? -1;
        for (int i = 0; i < Chapters.Count; i++)
            Chapters[i].IsCurrent = i == chapter;
        UpdateChapterEstimates();

        _suppressChapterSelection = true;
        SelectedChapter = chapter >= 0 && chapter < Chapters.Count && IsChapterVisibleInToc(chapter)
            ? Chapters[chapter] : null;
        _suppressChapterSelection = false;

        ProgressPercent = page?.Percent ?? 0;

        // 派生文本要先算好再发布 CurrentPage：界面收到 CurrentPage 的通知就立刻渲染，
        // 那一刻读到的 HeaderText、页眉页脚必须已经是这一页的，否则跳章后
        // 正文换成新章、章标题还停在上一个跳转过的章。
        RefreshDerived(page);
        CurrentPage = page;
        // ChapterTitle 由 CurrentPage 派生，通知必须排在赋值之后，否则顶栏读到的是上一章
        OnPropertyChanged(nameof(ChapterTitle));
        NotifySpeechHome();
        ScheduleProgressSave();
    }

    /// <summary>重新计算依赖当前页和设置的文字。</summary>
    private void RefreshDerived(ReaderPage? page)
    {
        HeaderText = page is { PageIndex: 0 } ? page.ChapterTitle : string.Empty;
        PageInfoText = IsDraggingProgress
            ? $"目标 {PreviewPercent:0}%"
            : page is null ? string.Empty : $"{page.PageIndex + 1} / {page.PageCount} · {page.Percent:0}%";
        OnPropertyChanged(nameof(IsFootSplit));
        RefreshRunningTexts(page);
    }

    private void RefreshRunningTexts(ReaderPage? page)
    {
        var running = _settings.Running.Model;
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
        string title = CleanTitleForDisplay(chapters[chapterIndex].Title).Trim();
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
        // 跳书签只是换位置：高亮只用于搜索命中，别留下一个字的底色（BUG-06）
        return Session.SeekToOffsetAsync(bookmark.GlobalOffset);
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
            int chapterIndex = Math.Clamp(b.ChapterIndex, 0, book.Index.Chapters.Count - 1);
            var chapter = book.Index.Chapters[chapterIndex];
            double percent = book.Index.TotalChars > 0
                ? (chapter.CharOffset + b.CharOffset) * 100.0 / book.Index.TotalChars : 0;
            Bookmarks.Add(new BookmarkVm
            {
                Id = b.Id,
                Title = ChapterDisplayTitle(chapterIndex),
                Excerpt = b.Excerpt is { Length: > 0 } excerpt ? CollapseSpaces(excerpt) : "（无摘要）",
                Meta = $"{percent:0}% · {b.CreatedAt.LocalDateTime:MM-dd HH:mm}",
                GlobalOffset = chapter.CharOffset + b.CharOffset,
            });
        }
    }

    // ---- 净化联动 ----

    /// <summary>
    /// 章节在书签、搜索结果中的展示标题：与目录一致，先按当前规则清洗卷名与章名
    /// （只改显示，不改章节定位）；未分卷或隐含分组时只显示章名。
    /// </summary>
    private string ChapterDisplayTitle(int chapterIndex)
    {
        var index = Session.Book?.Index;
        if (index is null || chapterIndex < 0 || chapterIndex >= index.Chapters.Count) return string.Empty;
        var chapter = index.Chapters[chapterIndex];
        string title = CleanTitleForDisplay(chapter.Title);
        if (chapter.GroupIndex >= 0 && chapter.GroupIndex < index.Groups.Count)
        {
            var group = index.Groups[chapter.GroupIndex];
            if (!group.IsImplicit && !string.IsNullOrEmpty(group.Title))
                return CleanTitleForDisplay(group.Title) + " · " + title;
        }
        return title;
    }

    /// <summary>标题显示清洗：结果为空或全空白时退回原标题，避免出现空目录行。</summary>
    private string CleanTitleForDisplay(string? rawTitle)
    {
        string raw = rawTitle ?? string.Empty;
        if (raw.Length == 0) return string.Empty;
        string cleaned = _settings.Replacement.CleanTitle(raw);
        return string.IsNullOrWhiteSpace(cleaned) ? raw : cleaned;
    }

    private void OnCleanupChanged(object? sender, EventArgs e)
    {
        if (_suppressCleanupReload || !Session.IsOpen) return;
        _ = ApplyCleanupChangedAsync();
    }

    /// <summary>
    /// 净化规则或总开关变化：搜索结果作废并提示重新搜索，当前章按新规则重排并保持原文位置，
    /// 目录 / 书签 / 搜索结果的章名随之刷新。异常只记日志，不向 UI 冒泡。
    /// </summary>
    private async Task ApplyCleanupChangedAsync()
    {
        try
        {
            Search.OnCleanupChanged();
            await Session.ReloadCleanupAsync();
            if (!Session.IsOpen) return;
            RefreshChapterTitles();
            await LoadBookmarksAsync();
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("Cleanup", ex);
        }
    }

    // ---- 目录规则联动 ----

    /// <summary>目录重建任务（测试与探针对齐时序用）。</summary>
    internal Task? PendingTocRebuild { get; private set; }

    private void OnTocRulesChanged(object? sender, EventArgs e)
    {
        if (!Session.IsOpen || Session.Book is null) return;
        PendingTocRebuild = DebounceRebuildTocAsync();
    }

    /// <summary>取消正在进行的目录重建（打开新书 / 关闭书时调用）。</summary>
    private void CancelTocRebuild()
    {
        _tocRebuildGeneration++;
        _tocRebuildCts?.Cancel();
        _tocRebuildCts = null;
    }

    /// <summary>按当前索引重建目录展示行（打开书与索引重建共用）。</summary>
    private void RebuildChapterListFromSession()
    {
        Chapters.Clear();
        foreach (var chapter in Session.Chapters)
            Chapters.Add(new ChapterItemVm
            {
                Index = chapter.Index,
                Title = CleanTitleForDisplay(chapter.Title),
                GroupIndex = chapter.GroupIndex,
            });
        BuildToc();
    }

    private async Task DebounceRebuildTocAsync()
    {
        int generation = ++_tocRebuildGeneration;
        _tocRebuildCts?.Cancel();
        var cts = new CancellationTokenSource();
        _tocRebuildCts = cts;
        try
        {
            await Task.Delay(250, cts.Token);
            if (generation != _tocRebuildGeneration) return;
            await RebuildTocAsync(generation, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // 更新的规则变化 / 切书 / 关书：本次重建作废
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("TocRules", ex);
        }
        finally
        {
            if (ReferenceEquals(_tocRebuildCts, cts)) _tocRebuildCts = null;
            cts.Dispose();
        }
    }

    /// <summary>
    /// 目录规则变化后按新规则在后台重建当前书的索引：期间旧目录仍可阅读，
    /// 完成后按全局原文偏移恢复阅读位置、重映射书签并刷新目录、书签与搜索提示。
    /// </summary>
    private async Task RebuildTocAsync(int generation, CancellationToken ct)
    {
        if (_bookId <= 0 || !Session.IsOpen || Session.Book is not { } oldBook) return;
        long bookId = _bookId;
        long anchor = Session.Current?.GlobalOffset ?? 0;
        var engine = _settings.Toc.Engine;
        var detection = new EncodingDetectionResult(oldBook.Encoding, oldBook.Encoding.WebName,
            oldBook.BomLength > 0, oldBook.BomLength, "规则重建");

        _settings.Toc.SetRebuilding(true);
        _messenger.Send(new Messages.Toast("正在重新识别目录…"));

        BookContext newBook;
        try
        {
            newBook = await _library.ReindexBookAsync(bookId, oldBook.FilePath, detection, engine, null, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("TocRules", ex);
            if (generation == _tocRebuildGeneration && _bookId == bookId)
            {
                _settings.Toc.SetRebuilding(false);
                _messenger.Send(new Messages.Toast("重新识别失败：" + ex.Message));
            }
            return;
        }

        if (generation != _tocRebuildGeneration || !Session.IsOpen || _bookId != bookId) return;

        // 书签按全局字符偏移从旧索引重映射到新索引并写回
        var oldIndex = oldBook.Index;
        var newIndex = newBook.Index;
        foreach (var bookmark in await _library.GetBookmarksAsync(bookId, ct))
        {
            if (bookmark.ChapterIndex < 0 || bookmark.ChapterIndex >= oldIndex.Chapters.Count) continue;
            long global = oldIndex.Chapters[bookmark.ChapterIndex].CharOffset + bookmark.CharOffset;
            global = Math.Clamp(global, 0, Math.Max(0, newIndex.TotalChars));
            int chapter = newIndex.FindChapterByCharOffset(global);
            long local = Math.Max(0, global - newIndex.Chapters[chapter].CharOffset);
            if (chapter != bookmark.ChapterIndex || local != bookmark.CharOffset)
                await _library.UpdateBookmarkPositionAsync(bookmark.Id, chapter, local, ct);
        }

        await Session.ReplaceIndexAsync(newBook, anchor);
        if (!Session.IsOpen || _bookId != bookId) return;

        RebuildChapterListFromSession();
        await LoadBookmarksAsync();
        Search.OnIndexChanged(SearchViewModel.IndexChangedStatus);
        _settings.Toc.BindIndex(bookId, newIndex);

        _progressTimer.Stop();
        await FlushProgressAsync();

        int volumes = newIndex.Groups.Count(g => !g.IsImplicit);
        _messenger.Send(new Messages.Toast($"目录已更新：{newIndex.Chapters.Count} 章 · {volumes} 卷"));
    }

    /// <summary>规则变化后刷新目录里的章名与卷名（只通知显示标题，不动章节定位）。</summary>
    private void RefreshChapterTitles()
    {
        var chapters = Session.Chapters;
        for (int i = 0; i < Chapters.Count && i < chapters.Count; i++)
            Chapters[i].Title = CleanTitleForDisplay(chapters[i].Title);

        var index = Session.Book?.Index;
        if (index is null) return;
        foreach (var group in _tocGroups)
        {
            if (group.GroupIndex < 0 || group.GroupIndex >= index.Groups.Count) continue;
            var source = index.Groups[group.GroupIndex];
            group.Title = source.IsImplicit ? source.Title : CleanTitleForDisplay(source.Title);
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
    private Task ToggleTtsAsync()
    {
        if (_ttsActive)
        {
            StopTts();
            return Task.CompletedTask;
        }
        if (!Session.IsOpen)
        {
            // 顶栏是 ToggleButton：按下时它已经把自己的 IsChecked 置为 true，
            // 没有书可读时要把它推回去，否则按钮看起来是「正在朗读」。
            IsTtsActive = false;
            return Task.CompletedTask;
        }

        IsCloudMode = _speechSettings?.Mode == TtsReadMode.Cloud;
        if (IsCloudMode)
        {
            // 云端朗读的进度与音色都在抽屉里，开始朗读时自动切到朗读页签
            _messenger.Send(new Messages.OpenDrawer(DrawerTab.Tts));
            PendingSpeechRun = StartCloudReadingAsync();
            return Task.CompletedTask;
        }

        ClearSpeechError();
        _ttsActive = true;
        _ttsCts = new CancellationTokenSource();
        IsTtsActive = true;
        _messenger.Send(new Messages.Toast("朗读开始"));
        PendingSpeechRun = RunSystemReadingAsync(_ttsCts.Token);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 从页面里某个字符位置开始朗读（选中文字 → 右键「从这里开始听」）。
    /// 正在读就先停再起一轮；起点交给启动路径消费：系统朗读裁掉页内前半段，
    /// 云端朗读按句找到包含该位置的句子。下一次点顶栏喇叭仍是「当前页第一句」。
    /// </summary>
    public async Task StartSpeechFromAsync(long globalOffset)
    {
        if (!Session.IsOpen) return;

        if (_ttsActive) StopTts();
        _speechStartGlobal = Math.Max(0, globalOffset);
        await ToggleTtsAsync();
    }

    /// <summary>按全局起点裁掉页内前半段（系统朗读从选中处开口）。页外或页首返回原文。</summary>
    internal static string TrimToStart(string pageText, long pageGlobal, long startGlobal)
    {
        if (string.IsNullOrEmpty(pageText)) return pageText;
        int local = (int)Math.Clamp(startGlobal - pageGlobal, 0, pageText.Length);
        return pageText[local..];
    }

    /// <summary>
    /// 把朗读脚本里的偏移（朗读文本坐标）映射回原文坐标：起点取所在可见段的开头、
    /// 终点取所在可见段的结尾（被删除 / 折叠的区间不并入）。偏移未知的句子保持 -1。
    /// </summary>
    internal static SpokenLine[] MapLinesToRaw(IEnumerable<SpokenLine> lines, SpokenChapterText spoken)
    {
        var mapped = new List<SpokenLine>();
        foreach (var line in lines)
        {
            if (line.ChapterOffset < 0)
            {
                mapped.Add(line with { ChapterOffset = -1, ChapterEndOffset = -1 });
                continue;
            }
            int start = Math.Clamp(line.ChapterOffset, 0, spoken.Text.Length);
            int end = Math.Clamp(line.ChapterOffset + line.Text.Length, start, spoken.Text.Length);
            mapped.Add(line with
            {
                ChapterOffset = spoken.RawStartAt(start),
                ChapterEndOffset = spoken.RawEndAt(end),
            });
        }
        return mapped.ToArray();
    }

    /// <summary>
    /// 正在进行的朗读循环。命令本身只负责启动和停止，不能 await 整个循环：
    /// AsyncRelayCommand 在执行期间 CanExecute 为 false，顶栏的朗读按钮会被禁用，
    /// 用户没法再点一次停止。任务留在这里，供测试和探针对齐时序。
    /// </summary>
    internal Task? PendingSpeechRun { get; private set; }

    /// <summary>系统朗读循环。异常与状态回写都收在这里，不向命令冒泡。</summary>
    private async Task RunSystemReadingAsync(CancellationToken ct)
    {
        try
        {
            await TtsReadLoopAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("Tts", ex);
            _messenger.Send(new Messages.Toast("朗读中断：" + ex.Message));
        }
        finally
        {
            // 停止后立刻重新开始朗读时，旧循环可能比新的启动更晚结束。
            // 只有当前这轮仍是「在用的那一轮」才回写状态，避免把新朗读关掉。
            if (_ttsCts is { } cts && cts.Token == ct)
            {
                _ttsCts = null;
                cts.Dispose();
                _ttsActive = false;
                IsTtsActive = false;
                IsTtsPaused = false;
            }
        }
    }

    private async Task TtsReadLoopAsync(CancellationToken ct)
    {
        // 起点只对第一页生效：顶栏喇叭没有指定起点，就是「当前页第一句」
        long? startGlobal = _speechStartGlobal;
        _speechStartGlobal = null;
        LastSpeechStart = startGlobal ?? Session.Current?.GlobalOffset ?? 0;

        while (!ct.IsCancellationRequested && _ttsActive && Session.IsOpen)
        {
            // 只读当前页的可见正文：被删除的片段不在净化文本里，折叠态作者话与折叠条文案不读
            string text = Session.CurrentPageSpokenText();

            if (startGlobal is { } start && Session.Current is { } page)
            {
                // 起点是原文全局偏移；换算成页内可见正文下标再裁掉前半段
                int local = start <= page.GlobalOffset ? 0 : Session.CurrentPageSpokenOffset(start);
                text = TrimToLocal(text, local);
                startGlobal = null;
            }

            // 整页都是折叠态作者话（只剩折叠条）时没有可读正文，直接翻到下一页
            if (text.Length > 0)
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

    /// <summary>从页内可见正文的指定下标开始保留（系统朗读从选中处开口）。</summary>
    internal static string TrimToLocal(string pageText, int localIndex)
    {
        if (string.IsNullOrEmpty(pageText)) return pageText;
        int local = Math.Clamp(localIndex, 0, pageText.Length);
        return pageText[local..];
    }

    // ---- 云端分角色朗读 ----

    /// <summary>
    /// 一章准备好的朗读材料：脚本、角色表、逐句队列，以及生成它们时用的角色映射与档位快照。
    /// 快照留着是为了在换章时发现「预取之后用户改过音色或档位」，此时按当前设置重建。
    /// </summary>
    private sealed record ChapterPlan(
        int Index,
        SpeechScript Script,
        IReadOnlyList<RoleVoice> Roster,
        SpokenLine[] Lines,
        IReadOnlyDictionary<string, string> RoleVoices,
        string TierId,
        IReadOnlyList<FixedRoleVoice> FixedRoles,
        SpokenChapterText Spoken);

    /// <summary>
    /// 把「分析角色表 + 本书固定角色表」合成面板条目：旁白与本章出场角色按分析顺序在前，
    /// 本章未出场的固定角色按固定表顺序追加在后（只展示、不参与朗读）。
    /// </summary>
    private static List<SpeechRoleEntry> BuildRoleEntries(
        IReadOnlyList<RoleVoice> roster,
        IReadOnlyList<FixedRoleVoice> fixedRoles)
    {
        var fixedNames = fixedRoles.Select(r => r.Speaker).ToHashSet(StringComparer.Ordinal);
        var presentNames = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<SpeechRoleEntry>();
        foreach (var role in roster)
        {
            string speaker = SpeechScriptBuilder.Normalize(role.Speaker);
            presentNames.Add(speaker);
            bool narrator = speaker == SpeechScript.NarratorSpeaker;
            entries.Add(new SpeechRoleEntry(
                speaker,
                role.Gender,
                role.VoiceId,
                !narrator && fixedNames.Contains(speaker),
                IsPresent: true));
        }
        foreach (var fixedRole in fixedRoles)
        {
            if (presentNames.Contains(fixedRole.Speaker)) continue;
            entries.Add(new SpeechRoleEntry(
                fixedRole.Speaker,
                RoleGender.Unknown,
                fixedRole.VoiceId,
                IsFixed: true,
                IsPresent: false));
        }
        return entries;
    }

    /// <summary>两份角色映射是否相同（与遍历顺序无关）。</summary>
    private static bool SameRoleVoices(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (role, voiceId) in a)
            if (!b.TryGetValue(role, out var other) || !string.Equals(voiceId, other, StringComparison.Ordinal))
                return false;
        return true;
    }

    /// <summary>AI 分角色朗读：按章分析 → 切片 → 逐句合成播放；读完一章自动进入下一章。</summary>
    private async Task StartCloudReadingAsync()
    {
        // 先把起点消费掉：这一轮无论能不能读起来（没开书、没填密钥），都不该把起点留给下一次
        long? pendingStart = _speechStartGlobal;
        _speechStartGlobal = null;

        if (_speechSettings is null || Session.Book is not { } book)
        {
            IsTtsActive = false;
            return;
        }

        if (_speechSettings.IsDoubaoProvider)
        {
            // 校验顺序：先 API Key，再音色目录（规范 v2.8 §3.13）
            if (!_speechSettings.HasDoubaoApiKey)
            {
                ShowSpeechError(new SpeechException(SpeechErrorKind.NotConfigured,
                    "AI 分角色朗读需要先填写火山引擎豆包 3.0 的 API Key，请到「设置 · 朗读」里填写。"));
                IsTtsActive = false;
                return;
            }
            if (_speechSettings.Catalog.Voices.Count == 0)
            {
                // 目录为空 / 未获取：不进入分析、不发任何请求，只保留常驻目录提示条，不新增第二条提示
                ClearSpeechError();
                IsTtsActive = false;
                return;
            }
        }
        else if (!_speechSettings.HasTencentSecret)
        {
            ShowSpeechError(new SpeechException(SpeechErrorKind.NotConfigured,
                "AI 分角色朗读需要先填写腾讯云密钥，请到「设置 · 朗读」里填写。"));
            IsTtsActive = false;
            return;
        }

        ClearSpeechError();
        _ttsActive = true;
        IsTtsActive = true;
        IsTtsPaused = false;
        IsAnalyzingSpeech = true;
        _cloudCts = new CancellationTokenSource();
        var cts = _cloudCts;
        var ct = cts.Token;
        CloudSpeechService? cloud = null;

        // 起点与章节在第一个 await 之前取下来：分析/读库要几百毫秒，这期间用户可能又翻了页，
        // 晚取就会把「上次选中的位置」当成这一轮的起点
        int startChapter = Session.ChapterIndex;
        long startGlobal = pendingStart ?? Session.Current?.GlobalOffset ?? 0;
        LastSpeechStart = startGlobal;

        try
        {
            var services = _speechSettings.CreateServices();
            cloud = new CloudSpeechService(services, EnsurePlayer());
            cloud.Changed += OnCloudChanged;
            _cloud = cloud;

            var builder = services.CreateBuilder();
            var fixedRoles = await _speechSettings.GetFixedRolesAsync(_bookId, ct);
            IReadOnlyDictionary<string, string> roleVoices =
                await _speechSettings.GetEffectiveRoleVoicesAsync(_bookId, ct);
            var knownRoles = new List<string>();
            int chapterCount = Session.Chapters.Count;

            // 准备一章：读文本 → 取脚本（未命中缓存时调用分析）→ 角色表与逐句队列。
            // 只依赖传入的固定角色快照 / 映射与档位、不写库，因此可以在后台提前为下一章调用。
            async Task<ChapterPlan?> PlanAsync(
                int index,
                IReadOnlyList<FixedRoleVoice> fixedSnapshot,
                IReadOnlyDictionary<string, string> roles,
                IReadOnlyList<string> known)
            {
                if (index < 0 || index >= chapterCount) return null;
                string raw = await book.LoadChapterTextAsync(index, ct);
                // 只把可见正文送进脚本：被删除的片段已不在净化文本里，折叠态作者话整段剔除
                // （折叠条文案不读，展开的作者话照常读）；脚本偏移随后映射回原文坐标
                var spoken = SpokenChapterText.Create(
                    _settings.Replacement.CleanChapter(raw), note => Session.IsNoteExpanded(index, note));
                var script = await services.GetScriptAsync(spoken.Text, known, ct);
                string tier = _speechSettings.TierId;
                var roster = builder.BuildRoster(script, roles, tier);
                var lines = MapLinesToRaw(builder.Build(script, roster), spoken);
                return new ChapterPlan(index, script, roster, lines, roles, tier, fixedSnapshot, spoken);
            }

            // 预取下一章：脚本分析（AI 调用）与本章播放并行；第一句的合成等本章最后一句开始播放再做，
            // 保持「同一时刻只有一个合成请求」。失败先记下来，等真的读到下一章再按正常路径报错。
            async Task<(ChapterPlan? Plan, Exception? Error)> PrefetchNextAsync(
                int index,
                IReadOnlyList<FixedRoleVoice> fixedSnapshot,
                IReadOnlyDictionary<string, string> roles,
                IReadOnlyList<string> known,
                Task lastLinePlaying)
            {
                try
                {
                    var plan = await PlanAsync(index, fixedSnapshot, roles, known);
                    if (plan is null || plan.Lines.Length == 0) return (plan, null);

                    await lastLinePlaying.WaitAsync(ct);
                    var first = plan.Lines[0];
                    try
                    {
                        await services.GetAudioAsync(
                            first.Text, first.VoiceId, (int)Math.Round(Settings.Voice.Rate),
                            first.Emotion, first.EmotionIntensity, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        // 停止朗读时正常取消
                    }
                    catch (Exception)
                    {
                        // 合成失败不在这里报错：正式播放时会按正常路径重试并给出提示
                    }
                    return (plan, null);
                }
                catch (OperationCanceledException)
                {
                    return (null, null);
                }
                catch (Exception ex)
                {
                    return (null, ex);
                }
            }

            Task<(ChapterPlan? Plan, Exception? Error)>? prefetch = null;

            for (int chapter = startChapter; chapter < chapterCount; chapter++)
            {
                ct.ThrowIfCancellationRequested();

                ChapterPlan? plan = null;
                if (prefetch is not null)
                {
                    // 预取还没完成（例如从章末起读、下一章的准备没跟上）：进入「分析中」状态，
                    // 免得这段等待表现成「状态显示在线，却半天没有声音」
                    if (!prefetch.IsCompleted) IsAnalyzingSpeech = true;
                    var (prepared, prefetchError) = await prefetch;
                    prefetch = null;
                    if (prefetchError is not null) throw prefetchError;
                    if (prepared is { } fetched)
                    {
                        // 预取之后用户可能改了角色音色或档位：与快照不一致就按当前设置重建，
                        // 否则下一章会沿用改之前的音色
                        var latest = await _speechSettings.GetEffectiveRoleVoicesAsync(_bookId, ct);
                        var latestFixed = await _speechSettings.GetFixedRolesAsync(_bookId, ct);
                        string tierNow = _speechSettings.TierId;
                        if (tierNow == fetched.TierId && SameRoleVoices(latest, fetched.RoleVoices))
                        {
                            plan = fetched;
                        }
                        else
                        {
                            // 固定表新增 / 删除 / 改了音色、或切过档：按最新快照重建角色表与队列
                            var roster = builder.BuildRoster(fetched.Script, latest, tierNow);
                            plan = fetched with
                            {
                                Roster = roster,
                                // 预取时已经把偏移映射回原文，这里重建队列要沿用同一份朗读文本映射
                                Lines = MapLinesToRaw(builder.Build(fetched.Script, roster), fetched.Spoken),
                                RoleVoices = latest,
                                TierId = tierNow,
                                FixedRoles = latestFixed,
                            };
                        }
                    }
                }
                if (plan is null)
                {
                    fixedRoles = await _speechSettings.GetFixedRolesAsync(_bookId, ct);
                    roleVoices = await _speechSettings.GetEffectiveRoleVoicesAsync(_bookId, ct);
                    plan = await PlanAsync(chapter, fixedRoles, roleVoices, knownRoles);
                }
                if (plan is null) break;

                foreach (var role in plan.Script.Roles)
                    if (!knownRoles.Contains(role.Name)) knownRoles.Add(role.Name);

                // 固定角色沿用保存音色、不参与自动分配；临时角色每章按当前档位、性别与年龄重新分配，
                // 只在当前章内存里生效，不写入固定表
                roleVoices = plan.RoleVoices;
                fixedRoles = plan.FixedRoles;
                _cloudLines = plan.Lines;
                Speech.LoadRoster(BuildRoleEntries(plan.Roster, plan.FixedRoles));
                if (_cloudLines.Length == 0) continue;

                int startLine = 0;
                if (chapter == startChapter)
                {
                    long local = startGlobal - Session.Chapters[chapter].CharOffset;
                    startLine = FindStartLine(_cloudLines, local);
                    if (startLine >= _cloudLines.Length) continue;   // 本章已读完，接着读下一章
                }

                IsAnalyzingSpeech = false;
                cloud.ChapterIndex = chapter;

                // 本章最后一句真正开始播放时打开闸门，下一章第一句的预取合成从这时才开始
                var speaker = cloud;
                var lastLinePlaying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnLinePlaying(object? sender, EventArgs e)
                {
                    if (speaker.CurrentIndex >= speaker.LineCount - 1)
                        lastLinePlaying.TrySetResult();
                }

                speaker.LinePlaying += OnLinePlaying;
                try
                {
                    if (chapter + 1 < chapterCount)
                    {
                        prefetch = PrefetchNextAsync(chapter + 1,
                            fixedRoles, roleVoices, knownRoles.ToArray(), lastLinePlaying.Task);
                    }

                    bool completed = await cloud.SpeakAsync(_cloudLines, startLine,
                        (int)Math.Round(Settings.Voice.Rate), ct);
                    if (!completed) return;
                }
                finally
                {
                    speaker.LinePlaying -= OnLinePlaying;
                }
            }

            if (!ct.IsCancellationRequested)
                _messenger.Send(new Messages.Toast("全书朗读完毕"));
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (SpeechException ex)
        {
            ShowSpeechError(ex);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("CloudTts", ex);
            ShowSpeechError(new SpeechException(SpeechErrorKind.Server, "朗读失败：" + ex.Message));
        }
        finally
        {
            if (cloud is not null && ReferenceEquals(_cloud, cloud))
            {
                cloud.Changed -= OnCloudChanged;
                _cloud = null;
            }

            // 停止后立刻重新开始朗读时，旧的一轮也可能走到这里；
            // 只有它仍然是当前这一轮，才回写状态。
            if (ReferenceEquals(_cloudCts, cts))
            {
                _cloudCts = null;
                _ttsActive = false;
                IsTtsActive = false;
                IsTtsPaused = false;
                IsAnalyzingSpeech = false;
            }
            cts.Dispose();
        }
    }

    /// <summary>
    /// 起点位置在队列里的位置：第一句「结束位置越过起点」的句子。
    /// 偏移未知（-1，模型改了字、定位失败）的句子不能当作命中：老写法一遇到 -1 就返回第 0 句，
    /// 「从这里开始听」于是永远从本章第一句读起（12-14 的线上现象）。
    /// 起点在第一个已知段之前（含页首）时仍从第一句读——宁可重读，也不要把开头几句跳掉。
    /// </summary>
    private static int FindStartLine(IReadOnlyList<SpokenLine> lines, long localOffset)
    {
        int firstKnown = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].ChapterOffset < 0) continue;
            firstKnown = i;
            break;
        }

        // 全章都没有可用位置：只能从第一句读
        if (firstKnown < 0) return 0;
        // 起点落在第一个已知段之前：无法证明前面那些未知段在起点之后，从第一句读
        if (localOffset < lines[firstKnown].ChapterOffset) return 0;

        int reached = firstKnown;
        for (int i = firstKnown; i < lines.Count; i++)
        {
            if (lines[i].ChapterOffset < 0) continue;
            if (lines[i].EndOffset > localOffset) return i;
            reached = i + 1;                                // 已知段都在起点之前 → 下一句
        }
        return Math.Min(reached, lines.Count);
    }

    /// <summary>换档后刷新角色行与当前句卡片上的跨档后缀（正在读的那一句照常读，不中断）。</summary>
    private void OnTierChanged()
    {
        Speech.OnTierChanged();
        if (_cloud?.CurrentLine is { } line) TtsVoiceName = Speech.VoiceLabel(line.VoiceId);
        NotifySpeechHome();
    }

    /// <summary>切换平台或豆包目录变化：刷新朗读页签的角标、角色音色名与常驻目录提示条。</summary>
    private void OnCatalogChanged()
    {
        Speech.OnCatalogChanged();
        OnPropertyChanged(nameof(ShowCatalogMissing));
        if (_cloud?.CurrentLine is { } line) TtsVoiceName = Speech.VoiceLabel(line.VoiceId);
        RebuildSpeechChecklist();
    }

    /// <summary>离开朗读页签或关闭抽屉：收起音色选择子页并清空组内搜索词（规范 v2.7 §3.12 E）。</summary>
    public void LeaveSpeechPanel() => Speech.OnLeavingPanel();

    /// <summary>播放进度变化：更新卡片，并把页码跟到当前句所在页（只前进，不回退重读）。</summary>
    private void OnCloudChanged(object? sender, EventArgs e)
    {
        if (_cloud is not { CurrentLine: { } line } cloud) return;

        TtsSpeaker = line.Speaker;
        TtsVoiceName = Speech.VoiceLabel(line.VoiceId);
        TtsLinePreview = line.Text.Length <= 40 ? line.Text : line.Text[..40] + "…";
        TtsLineIndex = cloud.CurrentIndex;
        TtsLineCount = cloud.LineCount;
        IsTtsPaused = cloud.IsPaused;
        Speech.SetCurrentSpeaker(line.Speaker, cloud.IsPaused);
        _ = FollowLineAsync(cloud.ChapterIndex, line);
    }

    private async Task FollowLineAsync(int chapter, SpokenLine line)
    {
        try
        {
            if (line.ChapterOffset < 0) return;
            if (Session.Current is not { } page) return;
            if (chapter < 0 || chapter >= Session.Chapters.Count) return;

            // 一律按全书位置比较，不要求当前页和这句同章：换章后的第一句本来就在下一页（下一章），
            // 当前页还在上一章，按同章判断会把跨章跟随整个挡掉（BUG-12）
            long global = Session.Chapters[chapter].CharOffset + line.ChapterOffset;
            // 页末用原文覆盖范围的终点：净化后页内可见字数少了，不能再用可见文本长度当原文终点
            long pageEnd = page.GlobalEndOffset > page.GlobalOffset
                ? page.GlobalEndOffset
                : page.GlobalOffset + page.Slice.Text.Length;
            if (!ShouldFollowLine(global, pageEnd))
                return;

            HideJumpBack();
            await Session.SeekToOffsetAsync(global);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("SpeechFollow", ex);
        }
    }

    /// <summary>
    /// 朗读跟随只在「这一句已经越过当前页末尾」时翻页，绝不往回拽。
    /// 老写法是「这一句不在当前页就跳」——于是用户翻到别的页后，下一句一开口就把页面拉回原处，
    /// 这时再点顶栏朗读，用的就是被拉回的那一页，看起来像「没有从当前页开始读」（12-14 复验）。
    /// 越过页末才跟随，同时满足两件事：朗读自己推进时翻页；用户往后或往前翻时页面都留在用户手上。
    /// </summary>
    internal static bool ShouldFollowLine(long lineGlobal, long pageEnd)
        => lineGlobal >= pageEnd;

    [RelayCommand]
    private void ToggleTtsPause()
    {
        if (!IsTtsActive) return;

        if (IsCloudMode && _cloud is not null)
        {
            if (_cloud.IsPaused) _cloud.Resume();
            else _cloud.Pause();
            IsTtsPaused = _cloud.IsPaused;
            return;
        }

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

    [RelayCommand]
    private void NextSpeechLine()
    {
        if (_cloud is null) return;
        _cloud.SkipTo(_cloud.CurrentIndex + 1);
    }

    [RelayCommand]
    private void PreviousSpeechLine()
    {
        if (_cloud is null) return;
        _cloud.SkipTo(Math.Max(0, _cloud.CurrentIndex - 1));
    }

    [RelayCommand]
    private Task RetrySpeechAsync()
    {
        ClearSpeechError();
        if (IsTtsActive) return Task.CompletedTask;
        PendingSpeechRun = StartCloudReadingAsync();
        return Task.CompletedTask;
    }

    /// <summary>
    /// 改角色音色（规范 v2.7 §3.12）：旁白写默认音色；固定角色写回本书固定表；
    /// 临时角色只改当前章内存里的队列，不落库。只影响尚未播放的句子（当前句不打断）。
    /// </summary>
    public async Task ApplyRoleVoiceAsync(string speaker, string voiceId)
    {
        if (_speechSettings is null) return;
        if (speaker == SpeechScript.NarratorSpeaker)
            await _speechSettings.SetDefaultVoiceAsync(VoiceGender.Unspecified, voiceId);
        else if (await _speechSettings.IsFixedRoleAsync(_bookId, speaker))
            await _speechSettings.SetFixedRoleVoiceAsync(_bookId, speaker, voiceId);

        _cloud?.SetVoiceForSpeaker(speaker, voiceId);
    }

    /// <summary>临时角色设为固定：把角色名与当前显示的音色按本书保存（当前章队列不变）。</summary>
    public async Task PinFixedRoleAsync(string speaker, string voiceId)
    {
        if (_speechSettings is null) return;
        await _speechSettings.SetFixedRoleVoiceAsync(_bookId, speaker, voiceId);
    }

    /// <summary>删除固定角色：从本书固定表移除；当前章队列不变，下一章按临时角色重新分配。</summary>
    public async Task RemoveFixedRoleAsync(string speaker)
    {
        if (_speechSettings is null) return;
        await _speechSettings.RemoveFixedRoleAsync(_bookId, speaker);
    }

    /// <summary>试听一个音色：合成一句样例播放，不改变任何映射。正在云端朗读时先停下。</summary>
    public async Task TrialVoiceAsync(string voiceId)
    {
        if (_speechSettings is null) return;

        // 试听要独占播放器：云端朗读还挂在同一句的 PlayAsync 上，不停下来就会两路叠音，
        // 也分不清听到的是试听还是正文。停下后要不要接着读由用户自己决定。
        if (_cloud is not null) StopTts();

        try
        {
            ClearSpeechError();
            var services = _speechSettings.CreateServices();
            int speed = (int)Math.Round(Settings.Voice.Rate);
            var audio = await services.GetAudioAsync(CloudSpeechService.PreviewText, voiceId, speed);
            await EnsurePlayer().PlayAsync(audio.Data);
        }
        catch (SpeechException ex)
        {
            ShowSpeechError(ex);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("SpeechTrial", ex);
        }
        finally
        {
            // 试听结束（播完 / 被下一次试听替换 / 失败）：通知音色选择器收起「试听中」状态
            _messenger.Send(new Messages.PreviewVoiceEnded(voiceId));
        }
    }

    private IAudioPlayer EnsurePlayer() => _audioPlayer ??= new WaveOutAudioPlayer();

    /// <summary>
    /// 设置 · 朗读里的试听。与页签试听走同一条路径（同样会先停下正在进行的朗读），
    /// 但设置页看不到朗读页签上的提示条，失败改用 toast 说明原因。
    /// </summary>
    public async Task PreviewVoiceAsync(string voiceId)
    {
        await TrialVoiceAsync(voiceId);
        if (HasSpeechError) _messenger.Send(new Messages.Toast(SpeechErrorText));
    }

    private void ShowSpeechError(SpeechException ex)
    {
        HasSpeechError = true;
        SpeechErrorText = ex.Message;
        SpeechErrorCanRetry = ex.CanRetry;
        SpeechErrorCanOpenSettings = ex.CanOpenSettings;
        if (ex.Detail is { Length: > 0 } detail)
            App.WriteCrashLog("Speech", new InvalidOperationException($"{ex.Kind}: {detail}"));
    }

    private void ClearSpeechError()
    {
        HasSpeechError = false;
        SpeechErrorText = string.Empty;
        SpeechErrorCanRetry = false;
        SpeechErrorCanOpenSettings = false;
    }

    private void StopTts()
    {
        // 起点是「这一次起读」的，停止就作废：留着会让下一次点顶栏沿用上次选中的位置
        _speechStartGlobal = null;

        // 先摘下引用再取消：取消会让播放循环立刻走到 finally 并把 _cloud 置空，
        // 若等取消后才读字段，快速「开始 → 停止」时 cloud 可能已被抢成 null，player.Stop() 就不会被调用
        var cloud = _cloud;
        _cloud = null;
        if (cloud is not null) cloud.Changed -= OnCloudChanged;

        // CTS 由正在跑的那一轮循环在 finally 里释放：这里只取消并断开引用，
        // 避免在还有 await 挂着的时候就把 CTS 释放掉。
        _cloudCts?.Cancel();
        _cloudCts = null;

        cloud?.Stop();

        _ttsActive = false;
        _ttsCts?.Cancel();
        _tts.StopAll();
        IsTtsActive = false;
        IsTtsPaused = false;
        IsAnalyzingSpeech = false;
    }

    // ---- 抽屉页签 ----

    [RelayCommand]
    private void OpenBookmarks() => _messenger.Send(new Messages.OpenDrawer(DrawerTab.Bookmarks));

    [RelayCommand]
    private void OpenSearch() => _messenger.Send(new Messages.OpenDrawer(DrawerTab.Search));

    /// <summary>顶栏齿轮：打开设置页签首页。</summary>
    [RelayCommand]
    private void OpenSettings() => _messenger.Send(new Messages.OpenDrawer(DrawerTab.Settings));

    /// <summary>朗读页签提示条的「打开设置」：打开设置并直达「朗读」二级面板。</summary>
    [RelayCommand]
    private void OpenVoiceSettings() => _messenger.Send(new Messages.OpenDrawer(DrawerTab.Settings, "voice"));

    // ---- 返回书架 ----

    [RelayCommand]
    private void BackToShelf() => _messenger.Send(new Messages.BackToShelf());
}
