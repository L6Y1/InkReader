using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.App.ViewModels;
using InkReader.Data.Models;
using InkReader.Data.Repositories;
using InkReader.Data.Services;

namespace InkReader.App.ViewModels;

/// <summary>继续阅读卡片上的内容。</summary>
public sealed class ContinueCardVm
{
    public required string Title { get; init; }
    public required string CoverTitle { get; init; }
    public required string Meta { get; init; }
    public required string Summary { get; init; }
    public required string PercentText { get; init; }
    public double Percent { get; init; }
    public required Brush CoverBrush { get; init; }
    public ImageSource? CoverImage { get; init; }
    public bool HasCustomCover => CoverImage is not null;
    public required BookRecord Book { get; init; }
}

/// <summary>
/// 书架：当前书架上下文、五种排序、搜索、继续阅读与书籍操作。
/// 自定义书架管理、归属与命名对话框见 <c>ShelfViewModel.Shelves.cs</c>。
/// </summary>
public partial class ShelfViewModel : ObservableObject
{
    private readonly LibraryService _library;
    private readonly IDialogService _dialog;
    private readonly IMessenger _messenger;
    private readonly SettingsStore? _store;

    private List<ShelfBookEntry> _entries = [];
    private bool _initialized;

    public ShelfViewModel(LibraryService library, IDialogService dialog, IMessenger messenger,
        SettingsStore? store = null)
    {
        _library = library;
        _dialog = dialog;
        _messenger = messenger;
        _store = store;
        for (var field = ShelfSortField.LastRead; field <= ShelfSortField.WordCount; field++)
            SortFieldOptions.Add(new ShelfSortOptionVm(field));
    }

    /// <summary>需要界面重新落焦时发出；视图代码后置订阅并执行纯视觉的焦点操作。</summary>
    public event EventHandler<ShelfFocusRequest>? FocusRequested;

    internal void RaiseFocus(ShelfFocusTarget target, object? argument = null)
        => FocusRequested?.Invoke(this, new ShelfFocusRequest(target, argument));

    public ObservableCollection<ShelfTabVm> ShelfTabs { get; } = [];

    public ObservableCollection<ShelfItemVm> Books { get; } = [];

    /// <summary>当前书架 id；null 表示内置「全部书籍」。</summary>
    public long? CurrentShelfId { get; private set; }

    public string CurrentShelfName => CurrentShelfId is null
        ? ShelfRepository.AllBooksName
        : ShelfTabs.FirstOrDefault(t => t.Id == CurrentShelfId)?.Name ?? ShelfRepository.AllBooksName;

    public bool IsCustomShelfCurrent => CurrentShelfId is not null;

    /// <summary>当前书架的排序选择与触发按钮文案。</summary>
    public ShelfSort CurrentSort { get; private set; } = ShelfSort.Default;

    public string SortButtonText => CurrentSort.ButtonText;
    public bool IsSortAscending => CurrentSort.Direction == ShelfSortDirection.Ascending;
    public bool IsSortDescending => CurrentSort.Direction == ShelfSortDirection.Descending;

    public ObservableCollection<ShelfSortOptionVm> SortFieldOptions { get; } = [];

    /// <summary>书卡自定义大小范围与快捷档位。</summary>
    public const double MinCardWidth = 110;
    public const double MaxCardWidth = 240;
    public const double DefaultCardWidth = 150;
    public const double CardWidthStep = 10;
    public const double SmallCardWidth = 120;
    public const double MediumCardWidth = 150;
    public const double LargeCardWidth = 195;

    private readonly Dictionary<string, double> _shelfCardWidths = [];
    private bool _suppressCardWidthSave;

    /// <summary>待执行的卡宽保存任务（供测试等待）。</summary>
    public Task? PendingCardWidthSave { get; private set; }

    /// <summary>当前书架的书卡宽度（110–240px，每个书架独立记忆）。</summary>
    [ObservableProperty]
    private double _cardWidth = DefaultCardWidth;

    public string CardSizeButtonText => $"{(int)Math.Round(CardWidth)} px";
    public string CardSizeValueText => $"{(int)Math.Round(CardWidth)} px";
    public bool IsCardSizeSmall => Math.Abs(CardWidth - SmallCardWidth) < 1;
    public bool IsCardSizeMedium => Math.Abs(CardWidth - MediumCardWidth) < 1;
    public bool IsCardSizeLarge => Math.Abs(CardWidth - LargeCardWidth) < 1;

    partial void OnCardWidthChanged(double value)
    {
        double clamped = Math.Clamp(Math.Round(value), MinCardWidth, MaxCardWidth);
        if (Math.Abs(clamped - value) > 0.01)
        {
            CardWidth = clamped;
            return;
        }
        _shelfCardWidths[SortKey(CurrentShelfId)] = clamped;
        OnPropertyChanged(nameof(CardSizeButtonText));
        OnPropertyChanged(nameof(CardSizeValueText));
        OnPropertyChanged(nameof(IsCardSizeSmall));
        OnPropertyChanged(nameof(IsCardSizeMedium));
        OnPropertyChanged(nameof(IsCardSizeLarge));
        if (!_suppressCardWidthSave)
            PendingCardWidthSave = SaveCardWidthsAsync();
    }

    /// <summary>弹层与菜单互斥，同一时刻最多打开一个。</summary>
    [ObservableProperty] private bool _isSortPopupOpen;
    [ObservableProperty] private bool _isCardSizePopupOpen;
    [ObservableProperty] private bool _isShelfMenuOpen;
    [ObservableProperty] private bool _isBookMenuOpen;
    [ObservableProperty] private bool _isBookSubmenuOpen;
    [ObservableProperty] private bool _isMoreShelvesOpen;
    [ObservableProperty] private string _moreShelfFilter = string.Empty;
    /// <summary>「更多」弹层批量删除书架模式。</summary>
    [ObservableProperty] private bool _isMoreShelvesBatchMode;

    public int BatchSelectedCount => ShelfTabs.Count(t => t.Id is not null && t.IsBatchSelected);
    public string BatchDeleteText => BatchSelectedCount > 0
        ? $"删除所选（{BatchSelectedCount}）"
        : "删除所选";

    /// <summary>批量删除确认后的待执行任务（供单元测试等待）。</summary>
    public Task? PendingBatchDeletion { get; set; }

    public bool IsAnyPopupOpen => IsSortPopupOpen || IsCardSizePopupOpen || IsShelfMenuOpen || IsBookMenuOpen
                                  || IsBookSubmenuOpen || IsMoreShelvesOpen || IsCopyTargetOpen;

    /// <summary>「更多」弹层数据源：全部自定义书架，按书名包含过滤。</summary>
    public IReadOnlyList<ShelfTabVm> MoreShelfTabs
    {
        get
        {
            string q = MoreShelfFilter.Trim();
            return ShelfTabs
                .Where(t => !t.IsAllBooks
                            && (q.Length == 0 || t.Name.Contains(q, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
    }

    public int MoreShelfTotalCount => Math.Max(0, ShelfTabs.Count - 1);

    public string MoreShelvesTitle => MoreShelfFilter.Trim().Length == 0
        ? $"全部书架（{MoreShelfTotalCount}）"
        : $"全部书架 · 命中 {MoreShelfTabs.Count} / {MoreShelfTotalCount}";

    /// <summary>正在导入或打开文件，导入按钮此时不可用。</summary>
    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _filter = string.Empty;

    [ObservableProperty]
    private string _shelfCountText = string.Empty;

    [ObservableProperty]
    private string _emptyText = "书架还是空的，导入一本 TXT 开始阅读";

    /// <summary>筛选后没有可显示的书。</summary>
    [ObservableProperty]
    private bool _isEmpty;

    /// <summary>有搜索词但没有匹配：只显示「没有匹配的书籍」。</summary>
    [ObservableProperty]
    private bool _isNoMatch;

    /// <summary>当前书架为空且没有搜索词：显示导入引导。</summary>
    [ObservableProperty]
    private bool _isImportEmpty;

    /// <summary>继续阅读卡片；没有在读书或正在搜索时为 null。</summary>
    [ObservableProperty]
    private ContinueCardVm? _continue;

    public bool HasContinue => Continue is not null;

    partial void OnContinueChanged(ContinueCardVm? value) => OnPropertyChanged(nameof(HasContinue));

    partial void OnIsSortPopupOpenChanged(bool value) => OnPropertyChanged(nameof(IsAnyPopupOpen));
    partial void OnIsCardSizePopupOpenChanged(bool value) => OnPropertyChanged(nameof(IsAnyPopupOpen));
    partial void OnIsShelfMenuOpenChanged(bool value) => OnPropertyChanged(nameof(IsAnyPopupOpen));
    partial void OnIsBookMenuOpenChanged(bool value) => OnPropertyChanged(nameof(IsAnyPopupOpen));
    partial void OnIsBookSubmenuOpenChanged(bool value) => OnPropertyChanged(nameof(IsAnyPopupOpen));
    partial void OnIsMoreShelvesOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsAnyPopupOpen));
        if (!value && IsMoreShelvesBatchMode)
            ClearBatchSelection();
    }

    partial void OnMoreShelfFilterChanged(string value)
    {
        OnPropertyChanged(nameof(MoreShelfTabs));
        OnPropertyChanged(nameof(MoreShelvesTitle));
    }

    partial void OnFilterChanged(string value)
    {
        ApplyFilter();
        UpdateContinueCard();
    }

    /// <summary>刷新当前书架的书籍、数量、空态与继续阅读卡；首次调用时初始化书架与排序。</summary>
    public async Task RefreshAsync()
    {
        if (!_initialized)
        {
            _initialized = true;
            await LoadShelvesAsync();
            await LoadSortsAsync();
            await LoadCardWidthsAsync();
            CurrentShelfId = null;
            ApplyCurrentSort();
            ApplyCurrentCardWidth();
        }
        else
        {
            await LoadShelvesAsync();
            if (CurrentShelfId is { } id && ShelfTabs.All(t => t.Id != id))
                await SelectShelfCoreAsync(null, closePopups: false);
            ApplyCurrentSort();
            ApplyCurrentCardWidth();
        }

        _entries = await _library.GetShelfEntriesAsync(CurrentShelfId);
        SortEntries();
        ApplyFilter();
        UpdateContinueCard();
    }

    /// <summary>按当前排序对全部条目排序，再按搜索词筛选；排序与筛选互不影响。</summary>
    internal void SortEntries()
        => _entries = ShelfSortComparer.Sort(_entries, CurrentSort);

    private void ApplyFilter()
    {
        string filter = Filter.Trim();
        var visible = _entries
            .Where(e => filter.Length == 0 || e.Book.Title.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(e => CreateShelfVm(e.Book))
            .ToList();

        Books.Clear();
        foreach (var vm in visible)
            Books.Add(vm);
        ShelfCountText = $"· {visible.Count} 本";
        IsEmpty = visible.Count == 0;
        IsNoMatch = IsEmpty && filter.Length > 0;
        IsImportEmpty = IsEmpty && filter.Length == 0;
        EmptyText = IsNoMatch
            ? "没有匹配的书籍"
            : CurrentShelfId is null
                ? "书架还是空的，导入一本 TXT 开始阅读"
                : $"「{CurrentShelfName}」里还没有书，导入一本 TXT 开始阅读";
        SyncBookBatchSelection();
    }

    private void UpdateContinueCard()
    {
        if (Filter.Trim().Length > 0)
        {
            Continue = null;
            return;
        }

        var recent = _entries
            .Where(e => e.Book.Progress is { } p && p.Percent > 0 && p.Percent < 100)
            .OrderByDescending(e => e.Book.LastReadAt ?? DateTimeOffset.MinValue)
            .ThenByDescending(e => e.JoinedAt)
            .ThenBy(e => e.Book.Id)
            .FirstOrDefault();
        if (recent is null)
        {
            Continue = null;
            return;
        }

        var progress = recent.Book.Progress!;
        double percent = Math.Clamp(progress.Percent, 0, 100);
        Continue = new ContinueCardVm
        {
            Title = DisplayTitle(recent.Book.Title),
            CoverTitle = DisplayTitle(recent.Book.Title),
            Meta = $"上次读到 {RecentLabel(recent.Book.LastReadAt ?? DateTimeOffset.Now)}",
            Summary = $"全书 {progress.Percent:0}% · {WordCount(recent.Book.TotalChars)}",
            PercentText = $"{progress.Percent:0}%",
            Percent = percent,
            CoverBrush = CoverBrushFor(recent.Book.Id),
            CoverImage = BookCoverHelper.LoadCoverImage(recent.Book.CoverPath),
            Book = recent.Book,
        };
    }

    // ---- 基础命令 ----

    [RelayCommand]
    private void Import()
    {
        if (IsBusy) return;
        var paths = _dialog.PickTxtFiles();
        if (paths.Count == 0) return;
        if (paths.Count == 1)
            _messenger.Send(new Messages.OpenBook(paths[0]));
        else
            _messenger.Send(new Messages.ImportFiles(paths));
    }

    [RelayCommand]
    private void OpenBook(ShelfItemVm? vm)
    {
        if (vm is not null)
            _messenger.Send(new Messages.OpenBook(vm.Book.FilePath));
    }

    [RelayCommand]
    private void OpenBookDetail(ShelfItemVm? vm)
    {
        if (vm is null) return;
        ClosePopups();
        _messenger.Send(new Messages.OpenBookDetail(vm.Book));
    }

    [RelayCommand]
    private void EnterBookBatchFromMenu(ShelfItemVm? vm)
    {
        if (vm is null) return;
        ClosePopups();
        EnterBookBatchModeCommand.Execute(vm);
    }

    [RelayCommand]
    private void ToggleCardSizePopup()
    {
        if (IsAnyPopupOpen && !IsCardSizePopupOpen) ClosePopups();
        IsCardSizePopupOpen = !IsCardSizePopupOpen;
    }

    [RelayCommand]
    private void SetCardSizePreset(double width)
    {
        CardWidth = width;
    }

    [RelayCommand]
    private void AdjustCardWidth(int delta)
    {
        CardWidth = Math.Clamp(CardWidth + delta, MinCardWidth, MaxCardWidth);
    }

    [RelayCommand]
    private void ContinueReading()
    {
        if (Continue is { } card)
            _messenger.Send(new Messages.OpenBook(card.Book.FilePath));
    }

    // ---- 文本与封面 ----

    /// <summary>封面色板（设计规范 §3.3：书籍 id 哈希取色）。</summary>
    private static readonly (Color Top, Color Bottom)[] CoverPalette =
    [
        (Color.FromRgb(0x3D, 0x5A, 0x80), Color.FromRgb(0x26, 0x37, 0x4F)), // 墨蓝
        (Color.FromRgb(0xB5, 0x54, 0x2D), Color.FromRgb(0x7E, 0x34, 0x18)), // 朱砂
        (Color.FromRgb(0x4E, 0x7A, 0x5A), Color.FromRgb(0x2F, 0x54, 0x39)), // 松绿
        (Color.FromRgb(0xA0, 0x78, 0x30), Color.FromRgb(0x6E, 0x50, 0x18)), // 赭石
        (Color.FromRgb(0x5E, 0x5A, 0x8E), Color.FromRgb(0x3B, 0x37, 0x66)), // 黛紫
        (Color.FromRgb(0x5C, 0x66, 0x70), Color.FromRgb(0x3A, 0x42, 0x49)), // 烟灰
    ];

    internal static LinearGradientBrush CoverBrushFor(long id)
    {
        var (top, bottom) = CoverPalette[Math.Abs(id.GetHashCode()) % CoverPalette.Length];
        var brush = new LinearGradientBrush(top, bottom, 158)
        {
            StartPoint = new System.Windows.Point(0.2, 0),
            EndPoint = new System.Windows.Point(0.8, 1),
        };
        brush.Freeze();
        return brush;
    }

    internal static ShelfItemVm CreateShelfVm(BookRecord b)
    {
        double pct = b.Progress?.Percent ?? 0;
        return new ShelfItemVm
        {
            Title = DisplayTitle(b.Title),
            Subtitle = b.Progress is { } p
                ? $"{p.Percent:0}% · {RecentLabel(b.LastReadAt!.Value)}"
                : "未读",
            VerticalTitle = DisplayTitle(b.Title),
            CoverSubtitle = WordCountShort(b.TotalChars),
            CoverBrush = CoverBrushFor(b.Id),
            CoverImage = BookCoverHelper.LoadCoverImage(b.CoverPath),
            Percent = Math.Clamp(pct, 0, 100),
            Book = b,
        };
    }

    /// <summary>封面上的字数（窄版封面只放 3 个字）。</summary>
    public static string WordCountShort(long chars)
        => chars >= 10000 ? $"{chars / 10000:0}万" : $"{chars / 1000.0:0.#}千";

    public static string WordCount(long chars)
        => chars >= 10000 ? $"{chars / 10000.0:0.#}万字" : $"{chars}字";

    /// <summary>书架展示名：去掉 .txt 扩展名。</summary>
    public static string DisplayTitle(string title)
        => title.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? title[..^4] : title;

    /// <summary>「今天 12:10 / 昨天 / 3 天前 / 12-07」：卡片副信息的时间写法。</summary>
    public static string RecentLabel(DateTimeOffset at)
    {
        var local = at.LocalDateTime;
        int days = (DateTime.Now.Date - local.Date).Days;
        return days switch
        {
            <= 0 => $"今天 {local:HH:mm}",
            1 => $"昨天 {local:HH:mm}",
            < 7 => $"{days} 天前",
            _ => local.ToString("MM-dd"),
        };
    }
}
