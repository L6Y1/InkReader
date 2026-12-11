using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.Data.Models;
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
    public required BookRecord Book { get; init; }
}

/// <summary>书架：书籍列表、筛选、继续阅读和移出书架。</summary>
public partial class ShelfViewModel : ObservableObject
{
    private readonly LibraryService _library;
    private readonly IDialogService _dialog;
    private readonly IMessenger _messenger;
    private List<BookRecord> _books = [];

    public ShelfViewModel(LibraryService library, IDialogService dialog, IMessenger messenger)
    {
        _library = library;
        _dialog = dialog;
        _messenger = messenger;
    }

    public ObservableCollection<ShelfItemVm> Books { get; } = [];

    /// <summary>正在导入或打开文件，导入按钮此时不可用。</summary>
    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _filter = string.Empty;

    [ObservableProperty]
    private string _shelfCountText = string.Empty;

    [ObservableProperty]
    private string _emptyText = "书架还是空的，导入一本 TXT 开始阅读";

    /// <summary>筛选后没有可显示的书，书架显示空状态。</summary>
    [ObservableProperty]
    private bool _isEmpty;

    /// <summary>继续阅读卡片；没有正在阅读的书时为 null。</summary>
    [ObservableProperty]
    private ContinueCardVm? _continue;

    public bool HasContinue => Continue is not null;

    partial void OnContinueChanged(ContinueCardVm? value) => OnPropertyChanged(nameof(HasContinue));

    partial void OnFilterChanged(string value) => ApplyFilter();

    public async Task RefreshAsync()
    {
        _books = await _library.GetShelfAsync();
        ApplyFilter();
        UpdateContinueCard();
    }

    /// <summary>按书名筛选并刷新列表。</summary>
    private void ApplyFilter()
    {
        string filter = Filter.Trim();
        var visible = _books
            .Where(b => filter.Length == 0 || b.Title.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(CreateShelfVm)
            .ToList();

        Books.Clear();
        foreach (var vm in visible)
            Books.Add(vm);
        ShelfCountText = $"· {visible.Count} 本";
        IsEmpty = visible.Count == 0;
        EmptyText = _books.Count == 0
            ? "书架还是空的，导入一本 TXT 开始阅读"
            : "没有匹配的书籍";
    }

    private void UpdateContinueCard()
    {
        var recent = _books.FirstOrDefault(b => b.Progress is { } p && p.Percent > 0 && p.Percent < 100);
        if (recent is null)
        {
            Continue = null;
            return;
        }

        var progress = recent.Progress!;
        double percent = Math.Clamp(progress.Percent, 0, 100);
        Continue = new ContinueCardVm
        {
            Title = DisplayTitle(recent.Title),
            CoverTitle = DisplayTitle(recent.Title),
            Meta = $"上次读到 {RecentLabel(recent.LastReadAt!.Value)}",
            Summary = $"全书 {progress.Percent:0}% · {WordCount(recent.TotalChars)}",
            PercentText = $"{progress.Percent:0}%",
            Percent = percent,
            CoverBrush = CoverBrushFor(recent.Id),
            Book = recent,
        };
    }

    // ---- 命令 ----

    [RelayCommand]
    private void Import()
    {
        string? path = _dialog.PickTxtFile();
        if (path is not null)
            _messenger.Send(new Messages.OpenBook(path));
    }

    [RelayCommand]
    private void OpenBook(ShelfItemVm? vm)
    {
        if (vm is not null)
            _messenger.Send(new Messages.OpenBook(vm.Book.FilePath));
    }

    [RelayCommand]
    private void ContinueReading()
    {
        if (Continue is { } card)
            _messenger.Send(new Messages.OpenBook(card.Book.FilePath));
    }

    [RelayCommand]
    private async Task RemoveAsync(ShelfItemVm? vm)
    {
        if (vm is null) return;
        await _library.RemoveFromShelfAsync(vm.Book.Id);
        await RefreshAsync();
        _messenger.Send(new Messages.Toast($"已将《{DisplayTitle(vm.Book.Title)}》移出书架"));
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

    private static LinearGradientBrush CoverBrushFor(long id)
    {
        var (top, bottom) = CoverPalette[Math.Abs(id.GetHashCode()) % CoverPalette.Length];
        return new LinearGradientBrush(top, bottom, 158)
        {
            StartPoint = new System.Windows.Point(0.2, 0),
            EndPoint = new System.Windows.Point(0.8, 1),
        };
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
