using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InkReader.App.Controls;
using InkReader.App.Services;
using InkReader.App.Text;
using InkReader.App.Themes;
using InkReader.Core.IO;
using InkReader.Core.Paging;
using InkReader.Core.Search;
using InkReader.Data.Models;
using InkReader.Data.Services;
using Microsoft.Win32;

namespace InkReader.App;

// ---- 视图模型 ----

/// <summary>目录条目视图模型（IsCurrent 驱动抽屉高亮）。</summary>
public sealed class ChapterItemVm
{
    public int Index { get; init; }
    public required string Title { get; init; }
    public bool IsCurrent { get; set; }
}

/// <summary>书架卡片视图模型：2:3 渐变封面（书籍 id 哈希取色）+ 竖排书名。</summary>
public sealed class ShelfItemVm
{
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string VerticalTitle { get; init; }
    public required Brush CoverBrush { get; init; }
    public double BarWidth { get; init; }
    public required BookRecord Book { get; init; }
}

/// <summary>书签视图模型（GlobalOffset 为全书字符偏移，跳转直接重排定位）。</summary>
public sealed class BookmarkVm
{
    public required long Id { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required long GlobalOffset { get; init; }
}

/// <summary>搜索结果视图模型。</summary>
public sealed class SearchResultVm
{
    public required string ChapterTitle { get; init; }
    public required string Excerpt { get; init; }
    public required long GlobalOffset { get; init; }
    public required int KeywordLength { get; init; }
}

/// <summary>
/// 主窗口（UI v2「墨·纸·印」）：令牌化主题 + 卡片书架 + 自动隐藏 chrome + 抽屉浮层。
/// 功能逻辑继承 M3/M4：断点续读 / 全文搜索 / 书签 / TTS / 章节索引缓存。
/// </summary>
public partial class MainWindow : Window
{
    private const double MinFontSize = 12;
    private const double MaxFontSize = 36;

    private const string KeyTheme = "reader.theme";
    private const string KeyFontSize = "reader.font_size";
    private const string KeyLineSpacing = "reader.line_spacing";
    private const string KeyIndent = "reader.indent_chars";
    private const string KeyFontFamily = "reader.font_family";
    private const string KeyTtsRate = "reader.tts_rate";

    private readonly LibraryService _library = LibraryService.OpenDefault();
    private readonly TtsService _tts = new();

    private BookContext? _ctx;
    private long _bookId;
    private string _bookFileName = string.Empty;
    private WpfTextPager? _pager;
    private double _lastPagerWidth, _lastPagerHeight, _lastPagerDpi, _lastLineSpacing;
    private FontFamily? _lastFontFamily;
    private int _lastIndent;
    private readonly Dictionary<int, IReadOnlyList<PageSlice>> _chapterPages = new();
    private readonly ObservableCollection<ChapterItemVm> _chapterItems = [];
    private int _currentChapter;
    private int _currentPage;
    private bool _suppressChapterSelection;
    private bool _loadingSettings = true;

    private ReaderTheme _theme = ReaderThemes.Paper;

    /// <summary>搜索/书签跳转后的待消费高亮（全书字符坐标）。</summary>
    private (long Global, int Length)? _pendingHighlight;

    // 进度防抖落盘
    private readonly DispatcherTimer _progressTimer;

    // 搜索取消令牌（新搜索取消旧任务）
    private CancellationTokenSource? _searchCts;

    // TTS 朗读循环
    private bool _ttsActive;
    private CancellationTokenSource? _ttsCts;

    // ---- chrome 自动隐藏 ----
    private readonly DispatcherTimer _chromeTimer;
    private bool _chromePinned;
    private bool _chromeVisible;

    // ---- 抽屉 ----
    private bool _drawerOpen;

    // ---- toast ----
    private readonly DispatcherTimer _toastTimer;

    // 书架原始数据（过滤用）
    private List<BookRecord> _shelfBooks = [];

    public MainWindow()
    {
        InitializeComponent();

        _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _progressTimer.Tick += async (_, _) =>
        {
            _progressTimer.Stop();
            await FlushProgressAsync();
        };

        _chromeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2800) };
        _chromeTimer.Tick += (_, _) => HideChrome();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            FadeToast(0, () => Toast.Visibility = Visibility.Collapsed);
        };

        Loaded += OnLoaded;
        Closed += OnClosed;
        SizeChanged += (_, _) => InvalidatePager();
        PreviewKeyDown += OnPreviewKeyDown;
        Drop += OnFileDrop;
        MouseMove += OnRootMouseMove;
    }

    // ---- 启动 / 关闭 ----

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        BuildThemePanel();

        string? fontFamily = await _library.GetSettingAsync<string>(KeyFontFamily);
        if (!string.IsNullOrWhiteSpace(fontFamily))
            SelectComboItem(FontCombo, fontFamily);

        double? fontSize = await _library.GetSettingAsync<double>(KeyFontSize);
        FontSizeSlider.Value = fontSize is > 0 ? Math.Clamp(fontSize.Value, MinFontSize, MaxFontSize) : 19;

        double? spacing = await _library.GetSettingAsync<double>(KeyLineSpacing);
        LineSpacingSlider.Value = spacing is > 0 ? Math.Clamp(spacing.Value, 1.2, 2.2) : 1.7;

        int? indent = await _library.GetSettingAsync<int>(KeyIndent);
        IndentCombo.SelectedIndex = indent == 0 ? 0 : 1;

        int? rate = await _library.GetSettingAsync<int>(KeyTtsRate);
        TtsRateSlider.Value = Math.Clamp(rate ?? 0, -10, 10);

        string? themeName = await _library.GetSettingAsync<string>(KeyTheme);
        themeName = themeName switch
        {
            "dark" => ReaderThemes.Night.Name,   // M3 遗留值迁移
            "light" => ReaderThemes.Paper.Name,
            _ => themeName,
        };
        _theme = ReaderThemes.Find(themeName);
        SyncThemePanel();
        ApplyTheme();

        _loadingSettings = false;
        ApplyTypesetting();
        await RefreshShelfAsync();
    }

    private async void OnClosed(object? sender, EventArgs e)
    {
        StopTts();
        _searchCts?.Cancel();
        _progressTimer.Stop();
        await FlushProgressAsync();
        _tts.Dispose();
        await _library.DisposeAsync();
    }

    private async Task RefreshShelfAsync()
    {
        _shelfBooks = await _library.GetShelfAsync();
        ApplyShelfFilter();
        UpdateContinueCard();
    }

    private void ApplyShelfFilter()
    {
        string filter = ShelfSearch.Text.Trim();
        var vms = _shelfBooks
            .Where(b => filter.Length == 0 || b.Title.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(CreateShelfVm)
            .ToList();
        BookGrid.ItemsSource = vms;
        ShelfCount.Text = $"· {vms.Count} 本";
        bool empty = vms.Count == 0;
        ShelfEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ShelfEmptyText.Text = _shelfBooks.Count == 0
            ? "书架还是空的，导入一本 TXT 开始阅读"
            : "没有匹配的书籍";
    }

    private void OnShelfFilterChanged(object sender, TextChangedEventArgs e) => ApplyShelfFilter();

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

    private static ShelfItemVm CreateShelfVm(BookRecord b)
    {
        var (top, bottom) = CoverPalette[Math.Abs(b.Id.GetHashCode()) % CoverPalette.Length];
        var brush = new LinearGradientBrush(top, bottom, 158) { StartPoint = new Point(0.2, 0), EndPoint = new Point(0.8, 1) };
        double pct = b.Progress?.Percent ?? 0;
        return new ShelfItemVm
        {
            Title = b.Title,
            Subtitle = b.Progress is { } p
                ? $"{p.Percent:0}% · 最近 {b.LastReadAt!.Value.LocalDateTime:MM-dd HH:mm}"
                : "未读",
            VerticalTitle = string.Join("\n", b.Title.Take(8)),
            CoverBrush = brush,
            BarWidth = 146 * Math.Clamp(pct, 0, 100) / 100.0,
            Book = b,
        };
    }

    private void UpdateContinueCard()
    {
        var recent = _shelfBooks.FirstOrDefault(b => b.Progress is { } p && p.Percent > 0 && p.Percent < 100);
        if (recent == null) { ContinueCard.Visibility = Visibility.Collapsed; return; }

        ContinueCard.Visibility = Visibility.Visible;
        ContinueCard.Tag = recent;
        var (top, bottom) = CoverPalette[Math.Abs(recent.Id.GetHashCode()) % CoverPalette.Length];
        ContinueCover.Background = new LinearGradientBrush(top, bottom, 160)
            { StartPoint = new Point(0.2, 0), EndPoint = new Point(0.8, 1) };
        ContinueCoverTitle.Text = string.Join("\n", recent.Title.Take(5));
        ContinueTitle.Text = recent.Title;
        var p = recent.Progress!;
        ContinueMeta.Text = $"上次读到 {p.Percent:0.0}% · {recent.LastReadAt!.Value.LocalDateTime:MM-dd HH:mm}";
        ContinueBar.Width = 260 * Math.Clamp(p.Percent, 0, 100) / 100.0;
        ContinuePct.Text = $"全书 {p.Percent:0}%";
    }

    private async void OnCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ShelfItemVm vm })
            await OpenBookAsync(vm.Book.FilePath);
    }

    private async void OnContinueClick(object sender, RoutedEventArgs e)
    {
        if (ContinueCard.Tag is BookRecord b) await OpenBookAsync(b.FilePath);
    }

    // ---- 主题与排版 ----

    private void BuildThemePanel()
    {
        ThemePanel.Children.Clear();
        foreach (var t in ReaderThemes.All)
        {
            var chip = new Border
            {
                Width = 56, Height = 44, CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(t.Background),
                BorderBrush = new SolidColorBrush(t.Border), BorderThickness = new Thickness(2),
                Tag = t.Name,
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 10, 8),
            };
            var strip = new Border
            {
                Height = 8, CornerRadius = new CornerRadius(0, 0, 6, 6),
                Background = new SolidColorBrush(t.Accent),
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            chip.Child = strip;
            chip.MouseLeftButtonUp += (_, _) =>
            {
                if (_loadingSettings || (string?)chip.Tag == _theme.Name) return;
                _theme = ReaderThemes.Find((string)chip.Tag);
                SyncThemePanel();
                ApplyTheme();
                _ = _library.SaveSettingAsync(KeyTheme, _theme.Name);
                ShowToast($"主题：{_theme.Name}");
            };
            ThemePanel.Children.Add(chip);
        }
    }

    private void SyncThemePanel()
    {
        foreach (var child in ThemePanel.Children.OfType<Border>())
        {
            bool on = Equals(child.Tag, _theme.Name);
            child.BorderBrush = on ? _theme.AccentBrush : new SolidColorBrush(_theme.Border);
        }
        ThemeNameLabel.Text = _theme.Name;
    }

    private void OnCycleTheme(object sender, RoutedEventArgs e)
    {
        int idx = Array.IndexOf(ReaderThemes.All.ToArray(), _theme);
        _theme = ReaderThemes.All[(idx + 1) % ReaderThemes.All.Count];
        SyncThemePanel();
        ApplyTheme();
        _ = _library.SaveSettingAsync(KeyTheme, _theme.Name);
        ShowToast($"主题：{_theme.Name}");
    }

    /// <summary>令牌写入 Application.Resources，DynamicResource 全控件热联动。</summary>
    private void ApplyTheme()
    {
        ReaderThemes.ApplyToApp(_theme);
        Page.Background = _theme.BackgroundBrush;
        Page.Foreground = _theme.ForegroundBrush;
        Page.HighlightBrush = _theme.AccentSoftBrush;
    }

    private void OnFontSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FontSizeLabel == null) return; // XAML 加载期 Maximum 调整会提前触发
        FontSizeLabel.Text = $"{e.NewValue:0}";
        if (_loadingSettings) return;
        ApplyTypesetting();
        _ = _library.SaveSettingAsync(KeyFontSize, e.NewValue);
    }

    private void OnLineSpacingChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LineSpacingLabel == null) return;
        LineSpacingLabel.Text = $"{e.NewValue:0.00}";
        if (_loadingSettings) return;
        ApplyTypesetting();
        _ = _library.SaveSettingAsync(KeyLineSpacing, e.NewValue);
    }

    private void OnIndentChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings) return;
        ApplyTypesetting();
        _ = _library.SaveSettingAsync(KeyIndent, IndentCombo.SelectedIndex == 0 ? 0 : 2);
    }

    private void OnFontChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings) return;
        ApplyTypesetting();
        string name = FontCombo.Text.Trim();
        if (name.Length > 0) _ = _library.SaveSettingAsync(KeyFontFamily, name);
    }

    private void OnTtsRateChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TtsRateLabel == null) return;
        TtsRateLabel.Text = $"{e.NewValue:0}";
        _tts.Rate = (int)e.NewValue;
        if (!_loadingSettings) _ = _library.SaveSettingAsync(KeyTtsRate, (int)e.NewValue);
    }

    private static void SelectComboItem(ComboBox combo, string value)
    {
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            if (Equals(item.Content, value)) { combo.SelectedItem = item; return; }
        }
        combo.Text = value; // 自定义字体名
    }

    private void ApplyTypesetting()
    {
        Page.FontSize = FontSizeSlider.Value;
        Page.LineSpacing = LineSpacingSlider.Value;
        Page.ParagraphIndentChars = IndentCombo.SelectedIndex == 0 ? 0 : 2;
        string fontName = FontCombo.Text.Trim();
        if (fontName.Length > 0) Page.FontFamily = new FontFamily(fontName);
        InvalidatePager();
    }

    private void OnFontIncrease(object sender, RoutedEventArgs e)
    {
        if (FontSizeSlider.Value < MaxFontSize) FontSizeSlider.Value += 1;
    }

    private void OnFontDecrease(object sender, RoutedEventArgs e)
    {
        if (FontSizeSlider.Value > MinFontSize) FontSizeSlider.Value -= 1;
    }

    // ---- 书架交互 ----

    private async void OnShelfRemove(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: Button btn } } &&
            btn.DataContext is ShelfItemVm vm)
        {
            await _library.RemoveFromShelfAsync(vm.Book.Id);
            await RefreshShelfAsync();
            ShowToast($"已将《{vm.Book.Title}》移出书架");
        }
    }

    private void OnBackToShelf(object sender, RoutedEventArgs e)
    {
        StopTts();
        CloseDrawer();
        ReaderPanel.Visibility = Visibility.Collapsed;
        ShelfPanel.Visibility = Visibility.Visible;
        _ = RefreshShelfAsync();
    }

    // ---- 打开文件 ----

    private async void OnOpenClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "TXT 小说 (*.txt)|*.txt|所有文件 (*.*)|*.*" };
        if (dlg.ShowDialog(this) == true) await OpenBookAsync(dlg.FileName);
    }

    private async void OnFileDrop(object sender, DragEventArgs e)
    {
        var files = (string[])e.Data.GetData(DataFormats.FileDrop);
        if (files.Length > 0) await OpenBookAsync(files[0]);
    }

    private async Task OpenBookAsync(string path)
    {
        StopTts();
        ImportButton.IsEnabled = false;
        ShowToast("正在打开…");
        bool fromCache;
        try
        {
            var progress = new Progress<float>(_ => { });
            var (ctx, bookId, cached) = await _library.OpenBookAsync(path, progress);
            _ctx = ctx;
            _bookId = bookId;
            fromCache = cached;
        }
        catch (Exception ex)
        {
            ShowToast("打开失败：" + ex.Message);
            ImportButton.IsEnabled = true;
            return;
        }
        ImportButton.IsEnabled = true;
        _bookFileName = Path.GetFileNameWithoutExtension(path);

        _chapterPages.Clear();
        _pager = null;
        _currentChapter = 0;
        _currentPage = 0;
        _pendingHighlight = null;

        _chapterItems.Clear();
        foreach (var c in _ctx.Index.Chapters)
            _chapterItems.Add(new ChapterItemVm { Index = c.Index, Title = $"{c.Index + 1}. {c.Title}" });
        ChapterList.ItemsSource = _chapterItems;

        await LoadBookmarksAsync();

        Title = $"{Path.GetFileName(path)} - 墨阅 InkReader";
        ShelfPanel.Visibility = Visibility.Collapsed;
        ReaderPanel.Visibility = Visibility.Visible;

        // 恢复上次进度（文件若被修改，FindChapterByCharOffset 会自动夹取到合法章节）
        var saved = await _library.LoadProgressAsync(_bookId);
        if (saved != null)
        {
            var chapters = _ctx.Index.Chapters;
            int idx = Math.Clamp(saved.ChapterIndex, 0, chapters.Count - 1);
            long global = chapters[idx].CharOffset + Math.Clamp(saved.ChapterCharOffset, 0, chapters[idx].CharLength);
            await RepaginateAsync(global);
        }
        else
        {
            await LoadChapterAsync(0, firstPage: true);
        }
        await RefreshShelfAsync();

        ShowToast(fromCache ? "章节索引缓存命中，秒开" : "索引完成");
        _chromePinned = false;
        ShowChrome();
    }

    // ---- 分页器与页缓存 ----

    private WpfTextPager EnsurePager()
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double width = Math.Max(1, Page.ContentWidth);
        double height = Math.Max(1, Page.ActualHeight - Page.PagePadding.Top - Page.PagePadding.Bottom);

        if (_pager == null ||
            width != _lastPagerWidth || height != _lastPagerHeight ||
            dpi != _lastPagerDpi || Page.FontSize != _pager.FontSize ||
            Page.LineSpacing != _lastLineSpacing || Page.FontFamily != _lastFontFamily ||
            Page.ParagraphIndentChars != _lastIndent)
        {
            _pager = new WpfTextPager(Page.FontFamily, Page.FontSize, Page.LineSpacing,
                width, height, dpi, Page.ParagraphIndentChars);
            _lastPagerWidth = width;
            _lastPagerHeight = height;
            _lastPagerDpi = dpi;
            _lastLineSpacing = Page.LineSpacing;
            _lastFontFamily = Page.FontFamily;
            _lastIndent = Page.ParagraphIndentChars;
            _chapterPages.Clear();
        }
        return _pager;
    }

    private void InvalidatePager()
    {
        if (_ctx == null) return;
        _pager = null;
        _chapterPages.Clear();
        long offset = CurrentGlobalOffset();
        _ = RepaginateAsync(offset);
    }

    private long CurrentGlobalOffset()
    {
        if (_ctx == null) return 0;
        if (_chapterPages.TryGetValue(_currentChapter, out var pages) && pages.Count > 0)
        {
            var slice = pages[Math.Clamp(_currentPage, 0, pages.Count - 1)];
            return _ctx.Index.Chapters[_currentChapter].CharOffset + slice.StartCharOffset;
        }
        return _ctx.Index.Chapters[_currentChapter].CharOffset;
    }

    private async Task RepaginateAsync(long globalOffset)
    {
        if (_ctx == null) return;
        int idx = _ctx.Index.FindChapterByCharOffset(globalOffset);
        await LoadChapterAsync(idx, firstPage: true);

        var pages = _chapterPages[idx];
        long local = globalOffset - _ctx.Index.Chapters[idx].CharOffset;
        int p = 0;
        for (; p < pages.Count - 1; p++)
            if (pages[p].StartCharOffset + pages[p].Text.Length > local) break;
        _currentPage = p;
        RenderPage();
    }

    private async Task LoadChapterAsync(int index, bool firstPage)
    {
        if (_ctx == null || index < 0 || index >= _ctx.Index.Chapters.Count) return;
        _currentChapter = index;

        if (!_chapterPages.TryGetValue(index, out var pages))
        {
            string text = await _ctx.LoadChapterTextAsync(index);
            pages = EnsurePager().Paginate(text, index);
            _chapterPages[index] = pages;
        }

        if (firstPage) _currentPage = 0;

        for (int i = 0; i < _chapterItems.Count; i++)
            _chapterItems[i].IsCurrent = i == index;
        ChapterList.Items.Refresh();
        _suppressChapterSelection = true;
        ChapterList.SelectedIndex = index;
        if (ChapterList.Items.Count > index)
            ChapterList.ScrollIntoView(ChapterList.Items[index]);
        _suppressChapterSelection = false;

        RenderPage();
    }

    private void RenderPage()
    {
        if (_ctx == null) return;
        if (!_chapterPages.TryGetValue(_currentChapter, out var pages) || pages.Count == 0) return;

        _currentPage = Math.Clamp(_currentPage, 0, pages.Count - 1);
        var slice = pages[_currentPage];
        Page.PageText = slice.Text;
        Page.PageStartsMidParagraph = slice.StartsMidParagraph;
        Page.PageLines = WpfTextPager.GetLayout(slice);
        Page.HeaderText = _currentPage == 0 ? _ctx.Index.Chapters[_currentChapter].Title : string.Empty;

        var ch = _ctx.Index.Chapters[_currentChapter];
        long pageStartGlobal = ch.CharOffset + slice.StartCharOffset;

        if (_pendingHighlight is { } h)
        {
            long rel = h.Global - pageStartGlobal;
            if (rel >= 0 && rel < slice.Text.Length)
            {
                Page.HighlightStart = (int)rel;
                Page.HighlightLength = Math.Min(h.Length, slice.Text.Length - (int)rel);
            }
            else
            {
                Page.HighlightStart = -1;
            }
            _pendingHighlight = null;
        }
        else
        {
            Page.HighlightStart = -1;
        }

        long global = pageStartGlobal;
        double pct = _ctx.Index.TotalChars > 0 ? global * 100.0 / _ctx.Index.TotalChars : 0;

        // chrome 信息
        ReaderTitle.Text = $"{_bookFileName} · {ch.Title}";
        BottomChapter.Text = ch.Title;
        PageInfo.Text = $"{_currentPage + 1}/{pages.Count} 页 · {pct:0.0}%";
        ProgressSlider.Value = pct;

        ScheduleProgressSave();
    }

    // ---- 进度保存（防抖） ----

    private void ScheduleProgressSave()
    {
        if (_ctx == null) return;
        _progressTimer.Stop();
        _progressTimer.Start();
    }

    private async Task FlushProgressAsync()
    {
        if (_ctx == null) return;
        var chapters = _ctx.Index.Chapters;
        var ch = chapters[_currentChapter];
        double pct = _ctx.Index.TotalChars > 0 ? CurrentGlobalOffset() * 100.0 / _ctx.Index.TotalChars : 0;
        long local = CurrentGlobalOffset() - ch.CharOffset;
        await _library.SaveProgressAsync(_bookId,
            new ProgressSnapshot(_currentChapter, local, pct, DateTimeOffset.UtcNow));
    }

    // ---- 翻页 / 翻章 ----

    private async Task NextPageAsync()
    {
        if (_ctx == null) return;
        _pendingHighlight = null;
        if (_chapterPages.TryGetValue(_currentChapter, out var pages) && _currentPage < pages.Count - 1)
        {
            _currentPage++;
            RenderPage();
        }
        else if (_currentChapter < _ctx.Index.Chapters.Count - 1)
        {
            await LoadChapterAsync(_currentChapter + 1, firstPage: true);
        }
    }

    private async Task PrevPageAsync()
    {
        if (_ctx == null) return;
        _pendingHighlight = null;
        if (_currentPage > 0)
        {
            _currentPage--;
            RenderPage();
        }
        else if (_currentChapter > 0)
        {
            int prev = _currentChapter - 1;
            await LoadChapterAsync(prev, firstPage: false);
            _currentPage = _chapterPages[prev].Count - 1;
            RenderPage();
        }
    }

    private async void OnZoneNextPage(object sender, MouseButtonEventArgs e) => await NextPageAsync();
    private async void OnZonePrevPage(object sender, MouseButtonEventArgs e) => await PrevPageAsync();

    private async void OnChapterSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressChapterSelection || _ctx == null || ChapterList.SelectedIndex < 0) return;
        _pendingHighlight = null;
        await LoadChapterAsync(ChapterList.SelectedIndex, firstPage: true);
    }

    /// <summary>底栏进度条拖动结束：按全书百分比跳转到最近字符偏移。</summary>
    private async void OnProgressDragCompleted(object sender, MouseButtonEventArgs e)
    {
        if (_ctx == null || _ctx.Index.TotalChars <= 0) return;
        double pct = ProgressSlider.Value;
        long target = Math.Clamp((long)(_ctx.Index.TotalChars * pct / 100.0), 0, _ctx.Index.TotalChars - 1);
        _pendingHighlight = null;
        await RepaginateAsync(target);
        ShowChrome();
    }

    // ---- chrome 自动隐藏（§3.5） ----

    private void OnRootMouseMove(object sender, MouseEventArgs e)
    {
        if (ReaderPanel.Visibility != Visibility.Visible) return;
        Point p = e.GetPosition(ReaderPanel);
        if (p.Y < 70 || p.Y > ReaderPanel.ActualHeight - 66 || _drawerOpen)
            ShowChrome();
    }

    private void ShowChrome()
    {
        _chromeTimer.Stop();
        if (_chromeVisible && ReaderPanel.Cursor != Cursors.None) return;

        _chromeVisible = true;
        ReaderPanel.Cursor = Cursors.Arrow;
        ChromeTop.IsHitTestVisible = true;
        ChromeBottom.IsHitTestVisible = true;
        FadeChrome(1);

        if (!_chromePinned && !_drawerOpen)
            _chromeTimer.Start();
    }

    private void HideChrome()
    {
        if (_chromePinned || _drawerOpen) return;
        _chromeVisible = false;
        ReaderPanel.Cursor = Cursors.None;
        FadeChrome(0);
        // 淡出期间仍接受命中，动画结束后由 Opacity=0 配合 HitTest 关闭
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (!_chromeVisible) { ChromeTop.IsHitTestVisible = false; ChromeBottom.IsHitTestVisible = false; }
        };
        t.Start();
    }

    private void FadeChrome(double to)
    {
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(200)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        ChromeTop.BeginAnimation(OpacityProperty, anim);
        ChromeBottom.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(200)));
    }

    // ---- 抽屉（覆盖浮层，250ms 推入） ----

    private void OnToggleDrawer(object sender, RoutedEventArgs e)
    {
        if (_drawerOpen) CloseDrawer(); else OpenDrawer(null);
    }

    private void OnCloseDrawer(object sender, MouseButtonEventArgs e) => CloseDrawer();

    private void OpenDrawer(int? tabIndex)
    {
        _drawerOpen = true;
        if (tabIndex.HasValue)
            SetSeg(tabIndex.Value);
        Scrim.Visibility = Visibility.Visible;
        Scrim.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
        var slide = new DoubleAnimation(0, TimeSpan.FromMilliseconds(250))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        DrawerTransform.BeginAnimation(TranslateTransform.XProperty, slide);
        ShowChrome();
    }

    private void CloseDrawer()
    {
        if (!_drawerOpen) return;
        _drawerOpen = false;
        Scrim.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)));
        DrawerTransform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(-330, TimeSpan.FromMilliseconds(220))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(230) };
        t.Tick += (_, _) => { t.Stop(); if (!_drawerOpen) Scrim.Visibility = Visibility.Collapsed; };
        t.Start();
        if (!_chromePinned) _chromeTimer.Start();
    }

    private void SetSeg(int tabIndex)
    {
        (SegToc.IsChecked, SegBm.IsChecked, SegSearch.IsChecked, SegSet.IsChecked) = tabIndex switch
        {
            1 => (false, true, false, false),
            2 => (false, false, true, false),
            3 => (false, false, false, true),
            _ => (true, false, false, false),
        };
    }

    private void OnSegChecked(object sender, RoutedEventArgs e)
    {
        // XAML 加载期 IsChecked 赋值即触发 Checked，此时后续命名控件可能尚未实例化；
        // 且面板初始 Visibility 已在 XAML 中显式声明，加载期事件可直接忽略。
        if (PanelToc is null) return;
        PanelToc.Visibility = SegToc.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelBm.Visibility = SegBm.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelSearch.Visibility = SegSearch.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelSet.Visibility = SegSet.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnBookmarkTab(object sender, RoutedEventArgs e) => OpenDrawer(1);

    private void OnSearchTab(object sender, RoutedEventArgs e)
    {
        OpenDrawer(2);
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnSettingsTab(object sender, RoutedEventArgs e) => OpenDrawer(3);

    // ---- 书签 ----

    private async Task LoadBookmarksAsync()
    {
        var bookmarks = await _library.GetBookmarksAsync(_bookId);
        var vms = bookmarks.Select(b =>
        {
            var ch = _ctx!.Index.Chapters[Math.Clamp(b.ChapterIndex, 0, _ctx.Index.Chapters.Count - 1)];
            double pct = _ctx.Index.TotalChars > 0
                ? (ch.CharOffset + b.CharOffset) * 100.0 / _ctx.Index.TotalChars : 0;
            return new BookmarkVm
            {
                Id = b.Id,
                Title = ch.Title,
                Subtitle = $"{pct:0.0}% · {(b.Excerpt is { } ex ? ex : "")}",
                GlobalOffset = ch.CharOffset + b.CharOffset,
            };
        }).ToList();
        BookmarkList.ItemsSource = vms;
        BookmarkEmpty.Visibility = vms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnAddBookmark(object sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        var ch = _ctx.Index.Chapters[_currentChapter];
        long global = CurrentGlobalOffset();
        string excerpt = CurrentPagePlainText();
        await _library.AddBookmarkAsync(_bookId, _currentChapter, global - ch.CharOffset, excerpt, null);
        await LoadBookmarksAsync();
        ShowToast("已在当前位置添加书签");
    }

    private string CurrentPagePlainText()
    {
        if (!_chapterPages.TryGetValue(_currentChapter, out var pages) || pages.Count == 0) return string.Empty;
        string t = pages[Math.Clamp(_currentPage, 0, pages.Count - 1)].Text;
        string flat = t.Replace("\r", " ").Replace("\n", " ").Trim();
        return flat.Length > 60 ? flat[..60] + "…" : flat;
    }

    private async void OnBookmarkJump(object sender, MouseButtonEventArgs e)
    {
        if (BookmarkList.SelectedItem is not BookmarkVm vm) return;
        _pendingHighlight = (vm.GlobalOffset, 1);
        await RepaginateAsync(vm.GlobalOffset);
    }

    private async void OnBookmarkRemove(object sender, RoutedEventArgs e)
    {
        if (BookmarkList.SelectedItem is not BookmarkVm vm) return;
        await _library.RemoveBookmarkAsync(vm.Id);
        await LoadBookmarksAsync();
    }

    // ---- 搜索 ----

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) RunSearch();
    }

    private async void RunSearch()
    {
        if (_ctx == null) return;
        string kw = SearchBox.Text.Trim();
        if (kw.Length == 0) return;

        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        var results = new ObservableCollection<SearchResultVm>();
        SearchList.ItemsSource = results;
        SearchStatus.Text = "搜索中…";

        var book = _ctx;
        var chapters = book.Index.Chapters;
        try
        {
            await Task.Run(async () =>
            {
                var searcher = new StreamSearcher();
                var batch = new List<SearchResultVm>();
                await foreach (var hit in searcher.SearchAsync(book, kw).WithCancellation(cts.Token))
                {
                    batch.Add(new SearchResultVm
                    {
                        ChapterTitle = $"{hit.ChapterIndex + 1}. {chapters[hit.ChapterIndex].Title}",
                        Excerpt = hit.Excerpt,
                        GlobalOffset = hit.GlobalCharOffset,
                        KeywordLength = kw.Length,
                    });
                    if (batch.Count >= 50)
                    {
                        var toAdd = batch;
                        batch = new List<SearchResultVm>();
                        await Dispatcher.InvokeAsync(() =>
                        {
                            foreach (var r in toAdd) results.Add(r);
                            SearchStatus.Text = $"已找到 {results.Count} 条…";
                        });
                    }
                }
                if (batch.Count > 0)
                {
                    var toAdd = batch;
                    await Dispatcher.InvokeAsync(() =>
                    {
                        foreach (var r in toAdd) results.Add(r);
                    });
                }
            }, cts.Token);

            if (!cts.IsCancellationRequested)
                SearchStatus.Text = $"共 {results.Count} 条结果";
        }
        catch (OperationCanceledException) { /* 被新搜索取代 */ }
        catch (Exception ex)
        {
            SearchStatus.Text = "搜索失败：" + ex.Message;
        }
    }

    private async void OnSearchResultJump(object sender, MouseButtonEventArgs e)
    {
        if (SearchList.SelectedItem is not SearchResultVm vm) return;
        _pendingHighlight = (vm.GlobalOffset, vm.KeywordLength);
        await RepaginateAsync(vm.GlobalOffset);
    }

    // ---- TTS 朗读 ----

    private async void OnTtsToggle(object sender, RoutedEventArgs e)
    {
        if (_ttsActive) { StopTts(); return; }
        if (_ctx == null) return;

        _ttsActive = true;
        _ttsCts = new CancellationTokenSource();
        UpdateTtsButtons();
        ShowToast("朗读开始");
        try
        {
            await TtsReadLoopAsync(_ttsCts.Token);
        }
        catch (OperationCanceledException) { /* 正常停止 */ }
        finally
        {
            _ttsActive = false;
            UpdateTtsButtons();
        }
    }

    private async Task TtsReadLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _ttsActive && _ctx != null)
        {
            string text = CurrentPagePlainTextForSpeech();
            if (text.Length == 0) break;

            await _tts.SpeakUntilEndAsync(text, ct);
            if (ct.IsCancellationRequested || !_ttsActive) break;

            bool advanced = await Dispatcher.InvokeAsync(TryAdvancePageAsync).Task.Unwrap();
            if (!advanced) { ShowToast("全书朗读完毕"); break; }
        }
    }

    private string CurrentPagePlainTextForSpeech()
    {
        if (_ctx == null) return string.Empty;
        if (!_chapterPages.TryGetValue(_currentChapter, out var pages) || pages.Count == 0) return string.Empty;
        return pages[Math.Clamp(_currentPage, 0, pages.Count - 1)].Text;
    }

    private async Task<bool> TryAdvancePageAsync()
    {
        if (_ctx == null) return false;
        if (_chapterPages.TryGetValue(_currentChapter, out var pages) && _currentPage < pages.Count - 1)
        {
            _currentPage++;
            RenderPage();
            return true;
        }
        if (_currentChapter < _ctx.Index.Chapters.Count - 1)
        {
            await LoadChapterAsync(_currentChapter + 1, firstPage: true);
            return true;
        }
        return false;
    }

    private void OnTtsPauseToggle(object sender, RoutedEventArgs e)
    {
        if (_tts.IsPaused) { _tts.Resume(); TtsPauseButton.Content = "暂停 / 继续"; }
        else { _tts.Pause(); TtsPauseButton.Content = "已暂停 · 点击继续"; }
    }

    private void StopTts()
    {
        if (!_ttsActive) return;
        _ttsActive = false;
        _ttsCts?.Cancel();
        _tts.StopAll();
        UpdateTtsButtons();
    }

    private void UpdateTtsButtons()
    {
        TtsPauseButton.IsEnabled = _ttsActive;
        if (!_ttsActive) TtsPauseButton.Content = "暂停 / 继续";
    }

    // ---- toast ----

    private void ShowToast(string msg)
    {
        ToastText.Text = msg;
        if (Toast.Visibility != Visibility.Visible)
        {
            Toast.Visibility = Visibility.Visible;
            FadeToast(1, null);
        }
        else
        {
            FadeToast(1, null);
        }
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void FadeToast(double to, Action? done)
    {
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(200));
        if (done != null) anim.Completed += (_, _) => done();
        Toast.BeginAnimation(OpacityProperty, anim);
    }

    // ---- 键盘 ----

    private async void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        bool readerVisible = ReaderPanel.Visibility == Visibility.Visible;

        // 阅读器内非翻页键唤醒 chrome；T 锁定
        if (readerVisible)
        {
            bool isPageKey = e.Key is Key.Right or Key.Left or Key.Space or Key.PageUp or Key.PageDown
                or Key.Add or Key.Subtract or Key.OemPlus or Key.OemMinus;
            if (!isPageKey)
            {
                ShowChrome();
                if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.None)
                {
                    _chromePinned = !_chromePinned;
                    ShowToast(_chromePinned ? "工具栏已锁定" : "工具栏恢复自动隐藏");
                    e.Handled = true;
                    return;
                }
            }
        }

        switch (e.Key)
        {
            case Key.Right or Key.Space or Key.PageDown when readerVisible:
                await NextPageAsync();
                e.Handled = true;
                break;
            case Key.Left or Key.PageUp when readerVisible:
                await PrevPageAsync();
                e.Handled = true;
                break;
            case Key.O when (Keyboard.Modifiers & ModifierKeys.Control) != 0:
                OnOpenClick(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.F when (Keyboard.Modifiers & ModifierKeys.Control) != 0:
                if (readerVisible) OnSearchTab(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.Add or Key.OemPlus:
                OnFontIncrease(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.Subtract or Key.OemMinus:
                OnFontDecrease(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.Escape when readerVisible:
                if (_drawerOpen) { CloseDrawer(); e.Handled = true; break; }
                StopTts();
                OnBackToShelf(this, new RoutedEventArgs());
                e.Handled = true;
                break;
        }
    }
}
