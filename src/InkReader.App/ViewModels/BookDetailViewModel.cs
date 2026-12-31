using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.App.ViewModels.Settings;
using InkReader.Core.Chaptering;
using InkReader.Data.Models;
using InkReader.Data.Services;

namespace InkReader.App.ViewModels;

/// <summary>
/// 书籍详情页视图模型：元数据编辑与自动保存、封面修改/查看大图/取消恢复默认、
/// 后台目录加载与点击跳章、删除书籍（二次确认并清理托管封面）。
/// </summary>
public sealed partial class BookDetailViewModel : ObservableObject
{
    private readonly LibraryService _library;
    private readonly SettingsViewModel _settings;
    private readonly IDialogService _dialog;
    private readonly IMessenger _messenger;
    private readonly Func<Task>? _refreshShelf;

    private readonly List<TocGroupVm> _tocGroups = [];
    private readonly List<ChapterItemVm> _allChapters = [];
    private CancellationTokenSource? _tocCts;
    private string _savedAuthor = string.Empty;
    private string _savedDescription = string.Empty;

    public BookDetailViewModel(
        LibraryService library,
        SettingsViewModel settings,
        IDialogService dialog,
        IMessenger messenger,
        Func<Task>? refreshShelf = null)
    {
        _library = library;
        _settings = settings;
        _dialog = dialog;
        _messenger = messenger;
        _refreshShelf = refreshShelf;
    }

    public BookRecord? Book { get; private set; }

    /// <summary>供单元测试与探针对齐异步时序。</summary>
    public Task? PendingTocLoad { get; private set; }
    public Task? PendingMetadataSave { get; private set; }
    public Task? PendingBookDeletion { get; private set; }

    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _verticalTitle = string.Empty;
    [ObservableProperty] private string _coverSubtitle = string.Empty;
    [ObservableProperty] private Brush _coverBrush = Brushes.SlateGray;
    [ObservableProperty] private ImageSource? _coverImage;
    [ObservableProperty] private bool _isCoverPreviewOpen;

    public bool HasCustomCover => CoverImage is not null;

    partial void OnCoverImageChanged(ImageSource? value) => OnPropertyChanged(nameof(HasCustomCover));

    [ObservableProperty] private string _author = string.Empty;
    [ObservableProperty] private string _description = string.Empty;

    [ObservableProperty] private string _wordCountText = string.Empty;
    [ObservableProperty] private string _progressText = string.Empty;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _lastReadText = string.Empty;
    [ObservableProperty] private string _addedAtText = string.Empty;
    [ObservableProperty] private string _readButtonText = "开始阅读";

    [ObservableProperty] private string _tocSummaryText = string.Empty;
    [ObservableProperty] private bool _isTocLoading;
    [ObservableProperty] private string _tocErrorText = string.Empty;

    public bool HasTocError => TocErrorText.Length > 0;

    partial void OnTocErrorTextChanged(string value) => OnPropertyChanged(nameof(HasTocError));

    public ObservableCollection<object> TocItems { get; } = [];

    public void LoadBook(BookRecord book, Brush coverBrush, string verticalTitle, string coverSubtitle)
    {
        CancelPendingToc();

        Book = book;
        Title = ShelfViewModel.DisplayTitle(book.Title);
        VerticalTitle = verticalTitle;
        CoverSubtitle = coverSubtitle;
        CoverBrush = coverBrush;
        CoverImage = BookCoverHelper.LoadCoverImage(book.CoverPath);
        IsCoverPreviewOpen = false;

        _savedAuthor = book.Author?.Trim() ?? string.Empty;
        _savedDescription = book.Description?.Trim() ?? string.Empty;
        Author = _savedAuthor;
        Description = _savedDescription;

        double pct = book.Progress is { } p ? Math.Clamp(p.Percent, 0, 100) : 0;
        ProgressPercent = pct;
        WordCountText = ShelfViewModel.WordCount(book.TotalChars);
        ProgressText = book.Progress is not null && pct > 0 ? $"{pct:0}%" : "未读";
        LastReadText = book.LastReadAt is { } last ? ShelfViewModel.RecentLabel(last) : "尚未阅读";
        AddedAtText = book.AddedAt.LocalDateTime.ToString("yyyy-MM-dd");
        ReadButtonText = book.Progress is not null && pct > 0 ? "继续阅读" : "开始阅读";

        TocItems.Clear();
        _tocGroups.Clear();
        _allChapters.Clear();
        TocSummaryText = string.Empty;
        TocErrorText = string.Empty;

        var cts = new CancellationTokenSource();
        _tocCts = cts;
        PendingTocLoad = LoadTocAsync(book, cts.Token);
    }

    private void CancelPendingToc()
    {
        _tocCts?.Cancel();
        _tocCts?.Dispose();
        _tocCts = null;
    }

    private async Task LoadTocAsync(BookRecord book, CancellationToken ct)
    {
        IsTocLoading = true;
        TocErrorText = string.Empty;
        try
        {
            if (!File.Exists(book.FilePath))
            {
                if (!ct.IsCancellationRequested)
                    TocErrorText = "找不到原 TXT 文件，无法加载目录";
                return;
            }

            var tocRules = await _settings.Toc.PrepareForBookAsync(book.Id, Title);
            if (ct.IsCancellationRequested) return;

            var index = await _library.LoadOrBuildChapterIndexAsync(book.Id, book.FilePath, tocRules, ct);
            if (ct.IsCancellationRequested || Book?.Id != book.Id) return;

            BuildTocFromIndex(index, book.Progress?.ChapterIndex ?? -1);
        }
        catch (OperationCanceledException)
        {
            // 切换书籍或返回书架时取消属正常路径
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("BookDetail.LoadToc", ex);
            if (!ct.IsCancellationRequested)
                TocErrorText = "目录加载失败：" + ex.Message;
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsTocLoading = false;
        }
    }

    private void BuildTocFromIndex(ChapterIndex index, int currentChapter)
    {
        _tocGroups.Clear();
        _allChapters.Clear();

        if (index.HasGroups)
        {
            foreach (var source in index.Groups)
            {
                _tocGroups.Add(new TocGroupVm
                {
                    GroupIndex = source.Index,
                    Title = source.Title,
                    IsImplicit = source.IsImplicit,
                    StartChapter = source.StartChapter,
                    ChapterCount = source.ChapterCount,
                    IsExpanded = true,
                });
            }
        }

        for (int i = 0; i < index.Chapters.Count; i++)
        {
            var ch = index.Chapters[i];
            _allChapters.Add(new ChapterItemVm
            {
                Index = i,
                GroupIndex = index.HasGroups ? ch.GroupIndex : -1,
                Title = ch.Title,
                IsCurrent = currentChapter >= 0 && i == currentChapter,
                PageCount = string.Empty,
            });
        }

        TocSummaryText = index.HasGroups
            ? $"共 {_allChapters.Count} 章 · {_tocGroups.Count} 卷"
            : $"共 {_allChapters.Count} 章";
        RebuildVisibleToc();
    }

    private void RebuildVisibleToc()
    {
        TocItems.Clear();
        if (_tocGroups.Count == 0)
        {
            foreach (var ch in _allChapters) TocItems.Add(ch);
            return;
        }

        foreach (var group in _tocGroups)
        {
            TocItems.Add(group);
            if (!group.IsExpanded) continue;
            foreach (var ch in _allChapters)
                if (ch.GroupIndex == group.GroupIndex)
                    TocItems.Add(ch);
        }
    }

    // ---- 元数据自动保存 ----

    [RelayCommand]
    private void SaveMetadata()
    {
        PendingMetadataSave = SaveMetadataCoreAsync();
    }

    public async Task FlushPendingMetadataAsync()
    {
        PendingMetadataSave = SaveMetadataCoreAsync();
        await PendingMetadataSave;
    }

    private async Task SaveMetadataCoreAsync()
    {
        if (Book is not { } current) return;
        string trimmedAuthor = Author.Trim();
        string trimmedDesc = Description.Trim();
        if (string.Equals(trimmedAuthor, _savedAuthor, StringComparison.Ordinal)
            && string.Equals(trimmedDesc, _savedDescription, StringComparison.Ordinal))
            return;

        string? authorVal = trimmedAuthor.Length > 0 ? trimmedAuthor : null;
        string? descVal = trimmedDesc.Length > 0 ? trimmedDesc : null;
        try
        {
            await _library.UpdateBookMetadataAsync(current.Id, authorVal, descVal);
            _savedAuthor = trimmedAuthor;
            _savedDescription = trimmedDesc;
            Book = current with { Author = authorVal, Description = descVal };
            if (_refreshShelf is not null) await _refreshShelf();
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("BookDetail.SaveMetadata", ex);
            _messenger.Send(new Messages.Toast("保存失败：" + ex.Message));
        }
    }

    // ---- 封面操作：悬浮「修改」（取消选择则换回默认封面）与「查看大图」 ----

    [RelayCommand]
    private async Task ChangeCoverAsync()
    {
        if (Book is not { } current) return;
        string? picked = _dialog.PickImageFile();
        string? oldPath = current.CoverPath;

        if (string.IsNullOrWhiteSpace(picked))
        {
            // 用户未选中图片时换回默认封面（无单独「恢复默认」按钮）
            if (string.IsNullOrWhiteSpace(oldPath)) return;
            try
            {
                await _library.UpdateBookCoverAsync(current.Id, null);
                BookCoverHelper.TryDeleteManagedCover(oldPath, _library.CoversDirectory);
                Book = current with { CoverPath = null };
                CoverImage = null;
                if (_refreshShelf is not null) await _refreshShelf();
                _messenger.Send(new Messages.Toast("已恢复默认封面"));
            }
            catch (Exception ex)
            {
                App.WriteCrashLog("BookDetail.ResetCover", ex);
                _messenger.Send(new Messages.Toast("恢复默认封面失败：" + ex.Message));
            }
            return;
        }

        try
        {
            string managedPath = BookCoverHelper.CopyToManagedCovers(picked, _library.CoversDirectory, current.Id);
            await _library.UpdateBookCoverAsync(current.Id, managedPath);
            if (!string.Equals(oldPath, managedPath, StringComparison.OrdinalIgnoreCase))
                BookCoverHelper.TryDeleteManagedCover(oldPath, _library.CoversDirectory);

            Book = current with { CoverPath = managedPath };
            CoverImage = BookCoverHelper.LoadCoverImage(managedPath);
            if (_refreshShelf is not null) await _refreshShelf();
            _messenger.Send(new Messages.Toast("已更新书籍封面"));
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("BookDetail.ChangeCover", ex);
            _messenger.Send(new Messages.Toast("更换封面失败：" + ex.Message));
        }
    }

    [RelayCommand]
    private void OpenCoverPreview() => IsCoverPreviewOpen = true;

    [RelayCommand]
    private void CloseCoverPreview() => IsCoverPreviewOpen = false;

    // ---- 导航与操作 ----

    [RelayCommand]
    private void Back()
    {
        SaveMetadata();
        CancelPendingToc();
        IsCoverPreviewOpen = false;
        _messenger.Send(new Messages.CloseBookDetail());
    }

    [RelayCommand]
    private void ContinueReading()
    {
        if (Book is null) return;
        SaveMetadata();
        CancelPendingToc();
        IsCoverPreviewOpen = false;
        _messenger.Send(new Messages.OpenBook(Book.FilePath));
    }

    [RelayCommand]
    private void OpenChapter(ChapterItemVm? chapter)
    {
        if (Book is null || chapter is null) return;
        SaveMetadata();
        CancelPendingToc();
        IsCoverPreviewOpen = false;
        _messenger.Send(new Messages.OpenBook(Book.FilePath, chapter.Index));
    }

    [RelayCommand]
    private void ToggleTocGroup(TocGroupVm? group)
    {
        if (group is null) return;
        group.IsExpanded = !group.IsExpanded;
        RebuildVisibleToc();
    }

    [RelayCommand]
    private void DeleteBook()
    {
        if (Book is not { } current) return;
        string name = Title;
        long bookId = current.Id;
        _messenger.Send(new Messages.Confirm(
            "从书库删除",
            $"确定将《{name}》从书库删除吗？\n阅读进度、书签和自定义封面会一并清除，原 TXT 文件不会被删除。",
            "删除",
            () => PendingBookDeletion = DeleteBookConfirmedAsync(bookId)));
    }

    private async Task DeleteBookConfirmedAsync(long bookId)
    {
        try
        {
            CancelPendingToc();
            IsCoverPreviewOpen = false;
            await _library.RemoveFromShelfAsync(bookId);
            _messenger.Send(new Messages.CloseBookDetail());
            if (_refreshShelf is not null) await _refreshShelf();
            _messenger.Send(new Messages.Toast("已从书库删除"));
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("BookDetail.DeleteBook", ex);
            _messenger.Send(new Messages.Toast("删除失败：" + ex.Message));
        }
    }
}
