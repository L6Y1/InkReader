using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using InkReader.App.Controls;
using InkReader.App.Services;
using InkReader.App.Text;
using InkReader.App.Themes;
using InkReader.Core.IO;
using InkReader.Core.Paging;
using InkReader.Core.Search;
using InkReader.Core.Settings;
using Typo = InkReader.Core.Settings.Typography;
using InkReader.Data.Models;
using InkReader.Data.Services;
using Microsoft.Win32;
using PathShape = System.Windows.Shapes.Path;

namespace InkReader.App;

// ---- 视图模型 ----

/// <summary>目录条目视图模型（IsCurrent 驱动抽屉高亮，PageCount 为估算页数）。</summary>
public sealed class ChapterItemVm
{
    public int Index { get; init; }
    public required string Title { get; init; }
    public bool IsCurrent { get; set; }
    public string PageCount { get; set; } = string.Empty;
}

/// <summary>书架卡片视图模型：2:3 渐变封面（书籍 id 哈希取色）+ 竖排书名与字数。</summary>
public sealed class ShelfItemVm
{
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string VerticalTitle { get; init; }
    public required string CoverSubtitle { get; init; }
    public required Brush CoverBrush { get; init; }
    public double Percent { get; init; }
    public required BookRecord Book { get; init; }
}

/// <summary>书签视图模型（GlobalOffset 为全书字符偏移，跳转直接重排定位）。</summary>
public sealed class BookmarkVm
{
    public required long Id { get; init; }
    public required string Title { get; init; }
    public required string Excerpt { get; init; }
    public required string Meta { get; init; }
    public required long GlobalOffset { get; init; }
}

/// <summary>搜索结果视图模型（Keyword 供摘要高亮）。</summary>
public sealed class SearchResultVm
{
    public required string ChapterTitle { get; init; }
    public required string Excerpt { get; init; }
    public required string Keyword { get; init; }
    public required long GlobalOffset { get; init; }
    public required int KeywordLength { get; init; }
}

/// <summary>
/// 主窗口（UI v2「墨·纸·印」）：令牌化主题 + 卡片书架 + 自动隐藏 chrome + 抽屉浮层。
/// 视觉严格对齐 docs/design/prototype/index.html。
/// </summary>
public partial class MainWindow : Window
{
    private const double MinFontSize = 14;
    private const double MaxFontSize = 26;

    private const string KeyTheme = "reader.theme";
    private const string KeyFontSize = "reader.font_size";
    private const string KeyLineSpacing = "reader.line_spacing";
    private const string KeyIndent = "reader.indent_chars";
    private const string KeyFontFamily = "reader.font_family";
    private const string KeyTtsRate = "reader.tts_rate";
    private const string KeyTapZones = "reader.tap_zones";

    // 页眉页脚（UI 规范 v2 §3.7）
    private const string KeyPageHeader = "page.header";
    private const string KeyPageFooter = "page.footer";
    private const string KeyPageHfFontSize = "page.hfFontSize";
    private const string KeyPageHeadCustom = "page.headCustom";
    private const string KeyPageFootCustom = "page.footCustom";

    // 排版自定义面板（UI 规范 v2.2 §4.3）：键位集中在 Core 的 Typography.StorageKeys

    private readonly LibraryService _library = LibraryService.OpenDefault();
    private readonly TtsService _tts = new();

    private BookContext? _ctx;
    private long _bookId;
    private string _bookFileName = string.Empty;
    private WpfTextPager? _pager;
    private double _lastPagerWidth, _lastPagerHeight, _lastPagerDpi, _lastLineSpacing;
    private double _lastLetterSpacing, _lastParaSpacing;
    private FontFamily? _lastFontFamily;
    private FontWeight _lastFontWeight;
    private Thickness _lastPagePadding;
    private int _lastIndent;
    private readonly Dictionary<int, IReadOnlyList<PageSlice>> _chapterPages = new();
    private readonly ObservableCollection<ChapterItemVm> _chapterItems = [];
    private int _currentChapter;
    private int _currentPage;
    private bool _suppressChapterSelection;
    private bool _loadingSettings = true;

    private double _lineSpacing = 1.7;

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

    // ---- chrome 显隐：指针位置驱动 + 点击区锁定 ----
    private readonly DispatcherTimer _chromeHideDelay;
    private bool _chromePinned;   // 点击区或 T 键锁定：指针移开不收起，只能再次点击 / 再按 T 收起
    private bool _chromeVisible;

    /// <summary>指针离开唤出范围后延迟多久收起（留一点容错，斜穿角落时不闪断）。</summary>
    private static readonly TimeSpan ChromeHideDelay = TimeSpan.FromMilliseconds(320);

    /// <summary>非指针路径（键盘、开书、关抽屉）唤出后的停留时长，避免刚出现就消失。</summary>
    private static readonly TimeSpan ChromeWakeGrace = TimeSpan.FromMilliseconds(2400);

    // 唤出范围 = 顶/底贴边整宽带（甩到窗口边缘最省力）+ 胶囊包围盒外扩一圈容错
    private const double ChromeEdgeBand = 10;
    private const double ChromeHullPadX = 24;
    private const double ChromeHullPadY = 12;

    // 底栏进度条宽度 = 版面可用宽 × 该比例（随窗口大小走，不随文字长短走）
    private const double BottomProgressRatio = 0.48;
    private const double BottomProgressMin = 160;    // 再窄就没法拖了
    private const double BottomProgressMax = 500;    // 版心 40em ≈ 808px，滑块别越过它太远
    private const double BottomSlotWidth = 120;      // 页码定宽槽（XAML 同值）：胶囊长度不随页码呼吸

    // ---- 抽屉 ----
    private bool _drawerOpen;

    // ---- toast ----
    private readonly DispatcherTimer _toastTimer;

    // 书架原始数据（过滤用）
    private List<BookRecord> _shelfBooks = [];

    // 主题色卡（名称 / 外框 / 文字）；色块内层只在构建期用，不入列表
    private readonly List<(string Name, Border Chip, TextBlock Label)> _swatches = [];

    // ---- 点击区（九宫格动作映射） ----
    private TapZoneMap _tapZones = TapZoneMap.Default;
    private readonly List<(Button Cell, PathShape Icon, TextBlock Label)> _tapCells = [];

    // ---- 页眉页脚（running head / foot） ----
    private RunningHeadFoot _running = RunningHeadFoot.Default;

    // ---- 排版自定义面板（规范 v2.2 §4.3） ----
    private Typo _typo = new();

    /// <summary>边距口径迁移标记：旧库的四向边距是 Border 内边距语义，升级后需换成几何距离默认值。</summary>
    private const string KeyTypoMarginsMigrated = "typo.margins.v3";

    /// <summary>正文留白迁移标记：正文上下边距默认从 0 改为 10px。</summary>
    private const string KeyTypoBodyMigrated = "typo.body.v4";

    /// <summary>正文行长迁移标记：左右边距默认从 0 改为 202（版心不再固定 40em，行长随窗口）。</summary>
    private const string KeyTypoBodySideMigrated = "typo.body.v5";

    /// <summary>分隔线迁移标记：旧的上下共用一套（page.divider / hfMl / hfMr）拆成上下两组各自独立。</summary>
    private const string KeyTypoDividerMigrated = "typo.divider.v6";

    private int _fontIndex;
    private string? _subPanel;   // null = 设置一级；"typo" / "voice" / "tap" = 二级

    /// <summary>正文字体选项（规范 §4.3 同步基准表 5 项；Name 即持久化值，Stack 供渲染与「永」字预览）。</summary>
    private static readonly (string Name, string Stack)[] BodyFonts =
    [
        ("LXGW WenKai", "LXGW WenKai, KaiTi, STKaiti, serif"),
        ("KaiTi", "KaiTi, STKaiti, serif"),
        ("SimSun", "SimSun, Source Han Serif SC, STSong, serif"),
        ("Microsoft YaHei UI", "Microsoft YaHei UI, system-ui, sans-serif"),
        ("DengXian", "DengXian, system-ui, sans-serif"),
    ];

    // ---- 二次确认对话框（排版重置） ----
    private Action? _confirmAction;

    // ---- 进度拖动回退提示（规范 v2.2 §3.5 跳转回退） ----
    private readonly DispatcherTimer _jumpBackTimer;
    private (long Global, int Chapter, int Page)? _jumpBackFrom;   // 拖动前的阅读位置
    private bool _progressDragging;

    public MainWindow()
    {
        InitializeComponent();

        _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _progressTimer.Tick += async (_, _) =>
        {
            _progressTimer.Stop();
            await FlushProgressAsync();
        };

        _chromeHideDelay = new DispatcherTimer { Interval = ChromeHideDelay };
        _chromeHideDelay.Tick += (_, _) => { _chromeHideDelay.Stop(); HideChrome(); };

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            FadeToast(0, () => Toast.Visibility = Visibility.Collapsed);
        };

        // 回退提示 8s 自动消失（规范 v2.2：8 秒未操作自动消失）
        _jumpBackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _jumpBackTimer.Tick += (_, _) => HideJumpBack();

        // 进度条拖动起止：拖动中页码槽只预览「目标 x%」，松手才真正跳页。
        // 用 Thumb 事件而非 PreviewMouseUp：键盘微调不误触提交，与「普通翻页即消」不冲突。
        ProgressSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnProgressDragStarted));
        ProgressSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnProgressDragCommitted));
        // 点击定位挂在底栏胶囊上而不是滑块上：热区 = 整条胶囊（含细轨上下留白），
        // 不必精确点中 4px 轨道；点在圆头 thumb 上则放行给原生拖动。
        // 必须挂 Preview 且挂在 Slider 的祖先上——Slider 自己开着 IsMoveToPointEnabled 时，
        // 它的类处理器会在预览阶段改值并 e.Handled = true，挂在 Slider 上的实例处理器收不到（pitfalls 23）。
        ChromeBottom.PreviewMouseLeftButtonDown += OnBottomBarClicked;

        Loaded += OnLoaded;
        Closed += OnClosed;
        SizeChanged += (_, _) => InvalidatePagerIfResized();
        Page.SizeChanged += (_, _) =>
        {
            InvalidatePagerIfResized();
            UpdateRunningBands();   // 版心宽度变了，页眉页脚发丝线要跟着等宽
        };
        ReaderPanel.SizeChanged += (_, _) =>
        {
            UpdateBottomBarMetrics();
            UpdateRunningBands();   // 窗口宽变了：页眉页脚文字宽 + 分隔线长度都要重算（窗口基准）
        };
        PreviewKeyDown += OnPreviewKeyDown;
        Drop += OnFileDrop;
        MouseMove += OnRootMouseMove;
        MouseLeave += OnRootMouseLeave;

        BuildTapZones();       // 阅读页九宫格热区（按默认映射先建一份）
        BuildTapZonePanel();   // 设置面板里的九宫格编辑器
    }

    // ---- 启动 / 关闭 ----

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        BuildThemePanel();
        BuildFontList();

        string? fontFamily = await _library.GetSettingAsync<string>(KeyFontFamily);
        if (!string.IsNullOrWhiteSpace(fontFamily))
            SelectFontByName(fontFamily, save: false);

        double? fontSize = await _library.GetSettingAsync<double>(KeyFontSize);
        FontSizeSlider.Value = fontSize is > 0 ? Math.Clamp(fontSize.Value, MinFontSize, MaxFontSize) : 19;

        double? spacing = await _library.GetSettingAsync<double>(KeyLineSpacing);
        _lineSpacing = spacing is > 0 ? Math.Clamp(spacing.Value, 1.2, 2.2) : 1.7;
        SyncLineSpacingSeg();

        int? indent = await _library.GetSettingAsync<int>(KeyIndent);
        IndentToggle.IsChecked = indent != 0;

        // 排版自定义面板（规范 v2.2）：全部键位逐项回读，损坏项由模型回退默认
        var rows = new List<KeyValuePair<string, string?>>();
        foreach (string key in Typo.StorageKeys)
            rows.Add(new(key, await _library.GetSettingAsync<string>(key)));
        // 旧键只读一次：上下共用的分隔线配置由 FromStorage 兜底补进新键，随后被迁移写死
        foreach (string key in Typo.LegacyKeys)
            rows.Add(new(key, await _library.GetSettingAsync<string>(key)));
        _typo = Typo.FromStorage(rows);
        await MigrateLegacyMarginsAsync();
        await MigrateBodyMarginsAsync();
        await MigrateBodySideMarginsAsync();
        await MigrateDividerKeysAsync();

        int? rate = await _library.GetSettingAsync<int>(KeyTtsRate);
        TtsRateSlider.Value = Math.Clamp(rate ?? 0, -10, 10);
        TtsRateLabel.Text = $"{TtsRateSlider.Value:0}";   // 初值不触发 ValueChanged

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

        string[]? zones = await _library.GetSettingAsync<string[]>(KeyTapZones);
        _tapZones = TapZoneMap.FromStorage(zones);
        BuildTapZones();
        RefreshTapZonePanel();

        string? head = await _library.GetSettingAsync<string>(KeyPageHeader);
        string? foot = await _library.GetSettingAsync<string>(KeyPageFooter);
        double? hfSize = await _library.GetSettingAsync<double>(KeyPageHfFontSize);
        string? headCustom = await _library.GetSettingAsync<string>(KeyPageHeadCustom);
        string? footCustom = await _library.GetSettingAsync<string>(KeyPageFootCustom);
        _running = RunningHeadFoot.FromStorage(head, foot, hfSize, headCustom, footCustom);
        SyncRunningPanel();
        ApplyRunning();
        SyncTypoPanel();

        _loadingSettings = false;
        ApplyTypesetting();
        ApplyTypo();
        await RefreshShelfAsync();

#if DEBUG
        if (Environment.GetEnvironmentVariable("INKREADER_PROBE") is { Length: > 0 } probeDir)
            _ = ProbeAsync(probeDir);
#endif
    }

    /// <summary>
    /// 一次性迁移（12-10 边距语义）：旧版的四个边距是 Border 内边距（默认 0 / 10 / 10 / 0），
    /// 左右两项是文字的左右内缩（默认 0）。改成「距窗口边 / 距分隔线」的几何距离后，
    /// 旧值 0 会把页眉贴到窗口顶、页脚贴到窗口底，故首次升级按新默认重写这六个键；
    /// 之后用户的调整照常保存，不再迁移。
    /// </summary>
    private async Task MigrateLegacyMarginsAsync()
    {
        if (await _library.GetSettingAsync<string>(KeyTypoMarginsMigrated) is not null) return;

        var fresh = new Typo();
        _typo.HeadMt = fresh.HeadMt;
        _typo.HeadMb = fresh.HeadMb;
        _typo.FootMt = fresh.FootMt;
        _typo.FootMb = fresh.FootMb;
        _typo.HeadMl = fresh.HeadMl;
        _typo.HeadMr = fresh.HeadMr;
        _typo.FootMl = fresh.FootMl;
        _typo.FootMr = fresh.FootMr;

        var saved = _typo.ToStorage();
        foreach (string key in new[]
                 {
                     Typo.KeyHeadMt, Typo.KeyHeadMb, Typo.KeyFootMt, Typo.KeyFootMb,
                     Typo.KeyHeadMl, Typo.KeyHeadMr, Typo.KeyFootMl, Typo.KeyFootMr,
                 })
            await _library.SaveSettingAsync(key, saved[key]);
        await _library.SaveSettingAsync(KeyTypoMarginsMigrated, "1");
    }

    /// <summary>
    /// 一次性迁移（12-10 正文留白）：正文上 / 下边距旧默认是 0（正文紧贴分隔线），新默认 10px。
    /// 只改写仍是旧默认 0 的项；非 0 说明用户自己调过，保持不动。
    /// </summary>
    private async Task MigrateBodyMarginsAsync()
    {
        if (await _library.GetSettingAsync<string>(KeyTypoBodyMigrated) is not null) return;

        var fresh = new Typo();
        if (Math.Abs(_typo.BodyMt) < 0.01) _typo.BodyMt = fresh.BodyMt;
        if (Math.Abs(_typo.BodyMb) < 0.01) _typo.BodyMb = fresh.BodyMb;

        var saved = _typo.ToStorage();
        await _library.SaveSettingAsync(Typo.KeyBodyMt, saved[Typo.KeyBodyMt]);
        await _library.SaveSettingAsync(Typo.KeyBodyMb, saved[Typo.KeyBodyMb]);
        await _library.SaveSettingAsync(KeyTypoBodyMigrated, "1");
    }

    /// <summary>
    /// 一次性迁移（12-10 行长模型）：版心不再钉死 40em，行宽 = 阅读区 − 左右边距，
    /// 左右边距默认从 0 改为 202（与分隔线默认同值，默认窗口下正文与线两端对齐）。
    /// 只改写仍是旧默认 0 的项；非 0 说明用户自己调过，保持不动。
    /// </summary>
    private async Task MigrateBodySideMarginsAsync()
    {
        if (await _library.GetSettingAsync<string>(KeyTypoBodySideMigrated) is not null) return;

        var fresh = new Typo();
        if (Math.Abs(_typo.BodyMl) < 0.01) _typo.BodyMl = fresh.BodyMl;
        if (Math.Abs(_typo.BodyMr) < 0.01) _typo.BodyMr = fresh.BodyMr;

        var saved = _typo.ToStorage();
        await _library.SaveSettingAsync(Typo.KeyBodyMl, saved[Typo.KeyBodyMl]);
        await _library.SaveSettingAsync(Typo.KeyBodyMr, saved[Typo.KeyBodyMr]);
        await _library.SaveSettingAsync(KeyTypoBodySideMigrated, "1");
    }

    /// <summary>
    /// 一次性迁移（12-10 分隔线拆组）：旧版上下共用一条线（<c>page.divider</c> / <c>page.hfMl</c> /
    /// <c>page.hfMr</c>，线长 = 窗口宽 − 左右边距）。拆成页眉 / 页脚两组后，把旧值同时写进两组的
    /// 间距与显隐、长度置 100——结果与升级前逐像素一致，之后两组各调各的。
    /// </summary>
    private async Task MigrateDividerKeysAsync()
    {
        if (await _library.GetSettingAsync<string>(KeyTypoDividerMigrated) is not null) return;

        var saved = _typo.ToStorage();
        foreach (string key in new[]
                 {
                     Typo.KeyHeadDivider, Typo.KeyHeadLen, Typo.KeyHeadMl, Typo.KeyHeadMr,
                     Typo.KeyFootDivider, Typo.KeyFootLen, Typo.KeyFootMl, Typo.KeyFootMr,
                 })
            await _library.SaveSettingAsync(key, saved[key]);
        await _library.SaveSettingAsync(KeyTypoDividerMigrated, "1");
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

    private static LinearGradientBrush CoverBrushFor(long id)
    {
        var (top, bottom) = CoverPalette[Math.Abs(id.GetHashCode()) % CoverPalette.Length];
        return new LinearGradientBrush(top, bottom, 158)
        {
            StartPoint = new Point(0.2, 0),
            EndPoint = new Point(0.8, 1),
        };
    }

    /// <summary>竖排文本：逐字换行（配合 LineHeight 实现 letter-spacing 的竖排节奏）。</summary>
    private static string Vertical(string text, int maxChars, bool ellipsis = false)
    {
        if (text.Length <= maxChars) return string.Join("\n", text);
        string head = string.Join("\n", text.Take(maxChars));
        return ellipsis ? head + "\n…" : head;
    }

    /// <summary>封面备用署名：字数（窄版封面只放 3 字，避免与竖排书名挤在一起）。</summary>
    private static string WordCountShort(long chars)
        => chars >= 10000 ? $"{chars / 10000:0}万" : $"{chars / 1000.0:0.#}千";

    /// <summary>书架展示名：去掉 .txt 扩展名。</summary>
    private static string DisplayTitle(string title)
        => title.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? title[..^4] : title;

    private static string WordCount(long chars)
        => chars >= 10000 ? $"{chars / 10000.0:0.#}万字" : $"{chars}字";

    /// <summary>摘要里的连续空白（换行 + 全角缩进）压成单个空格，避免行中出现大缺口。</summary>
    private static string CollapseSpaces(string text)
        => System.Text.RegularExpressions.Regex.Replace(text ?? string.Empty, @"[ \t\u3000\u00A0]{2,}", " ").Trim();

    /// <summary>「今天 12:10 / 昨天 / 3 天前 / 12-07」——原型卡片副信息的时间写法。</summary>
    private static string RecentLabel(DateTimeOffset at)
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

    private static ShelfItemVm CreateShelfVm(BookRecord b)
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

    private void UpdateContinueCard()
    {
        var recent = _shelfBooks.FirstOrDefault(b => b.Progress is { } p && p.Percent > 0 && p.Percent < 100);
        if (recent == null) { ContinueCard.Visibility = Visibility.Collapsed; return; }

        ContinueCard.Visibility = Visibility.Visible;
        ContinueCard.Tag = recent;
        ContinueCover.Background = CoverBrushFor(recent.Id);
        ContinueCoverTitle.Text = DisplayTitle(recent.Title);

        var p = recent.Progress!;
        ContinueTitle.Text = DisplayTitle(recent.Title);
        ContinueMeta.Text = $"上次读到 {RecentLabel(recent.LastReadAt!.Value)}";
        ContinueRing.Value = Math.Clamp(p.Percent, 0, 100);
        ContinueRing.Text = $"{p.Percent:0}%";
        ContinuePct.Text = $"全书 {p.Percent:0}% · {WordCount(recent.TotalChars)}";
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

    /// <summary>主题色卡：44px 色块（上 --bg / 下 --accent 双段渐变）+ 名称，覆盖于 6px 内嵌边。</summary>
    private void BuildThemePanel()
    {
        ThemePanel.Children.Clear();
        _swatches.Clear();

        foreach (var t in ReaderThemes.All)
        {
            var fill = new Border
            {
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(6),
                Background = ThemeChipBrush(t),
            };
            var chip = new Border
            {
                Height = 44,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(2),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                Child = fill,
            };
            // 外框/文字随「当前主题」联动：未选中 = --border / --text-2，选中 = --accent
            chip.SetResourceReference(Border.BorderBrushProperty, "Ink.Border");
            var label = new TextBlock
            {
                Text = t.Name,
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 5, 0, 0),
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Ink.Text2");
            var cell = new StackPanel
            {
                Margin = new Thickness(0, 0, 10, 0),
                Tag = t.Name,
                Cursor = Cursors.Hand,   // 原型 .sw 整卡可点（含名称）
                Background = Brushes.Transparent,
            };
            cell.Children.Add(chip);
            cell.Children.Add(label);

            cell.MouseLeftButtonUp += (_, _) =>
            {
                if (_loadingSettings || (string)cell.Tag == _theme.Name) return;
                _theme = ReaderThemes.Find((string)cell.Tag);
                SyncThemePanel();
                ApplyTheme();
                _ = _library.SaveSettingAsync(KeyTheme, _theme.Name);
                ShowToast($"主题：{_theme.Name}");
            };

            _swatches.Add((t.Name, chip, label));
            ThemePanel.Children.Add(cell);
        }
    }

    /// <summary>色块 = 上下两段硬切渐变（62% 底色 / 38% 强调色）。</summary>
    private static LinearGradientBrush ThemeChipBrush(ReaderTheme t)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };
        brush.GradientStops.Add(new GradientStop(t.Background, 0));
        brush.GradientStops.Add(new GradientStop(t.Background, 0.62));
        brush.GradientStops.Add(new GradientStop(t.Accent, 0.62));
        brush.GradientStops.Add(new GradientStop(t.Accent, 1));
        return brush;
    }

    private void SyncThemePanel()
    {
        foreach (var (name, chip, label) in _swatches)
        {
            bool on = name == _theme.Name;
            // 只切换令牌，不写具体色值：换主题后 DynamicResource 自动重解析，
            // 未选中色卡永远跟随当前主题的边框色（否则夜间色卡自身深色边框会像被选中）。
            chip.SetResourceReference(Border.BorderBrushProperty, on ? "Ink.Accent" : "Ink.Border");
            label.SetResourceReference(TextBlock.ForegroundProperty, on ? "Ink.Accent" : "Ink.Text2");
            label.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
        ThemeNameLabel.Text = _theme.Name;
    }

    // ---- 点击区（九宫格动作映射：左列上一页 / 右列下一页 / 正中开合边栏，可自定义） ----

    /// <summary>动作对应的图标资源键与界面名称。</summary>
    private static (string Icon, string Label) TapActionLook(TapAction action) => action switch
    {
        TapAction.PrevPage => ("Ico.ChevL", "上一页"),
        TapAction.NextPage => ("Ico.ChevR", "下一页"),
        TapAction.ToggleChrome => ("Ico.Bars", "上下边栏"),
        TapAction.AddBookmark => ("Ico.BookmarkPlus", "添加书签"),
        _ => ("Ico.Slash", "无动作"),
    };

    /// <summary>
    /// 阅读页九宫格热区：3 行 × 3 列等分版心，索引 = 行 * 3 + 列。
    /// 上一页/下一页格额外带悬停浮出的圆形箭头（沿用 v2 原型的观感）。
    /// </summary>
    private void BuildTapZones()
    {
        TapZoneGrid.RowDefinitions.Clear();
        TapZoneGrid.ColumnDefinitions.Clear();
        for (int c = 0; c < TapZoneMap.Columns; c++)
            TapZoneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < TapZoneMap.Rows; r++)
            TapZoneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        TapZoneGrid.Children.Clear();
        for (int i = 0; i < TapZoneMap.CellCount; i++)
        {
            var cell = new Grid
            {
                Background = Brushes.Transparent,   // 透明底也要参与命中测试
                Tag = i,
                // 九个格子统一 Hand：翻页热区原本就覆盖整页宽度，保持一致的指针观感
                Cursor = Cursors.Hand,
            };
            Grid.SetRow(cell, i / TapZoneMap.Columns);
            Grid.SetColumn(cell, i % TapZoneMap.Columns);

            TapAction action = _tapZones[i];
            if (action is TapAction.PrevPage or TapAction.NextPage)
                cell.Children.Add(CreatePageHint(action == TapAction.PrevPage));

            cell.MouseLeftButtonUp += OnTapZoneUp;
            TapZoneGrid.Children.Add(cell);
        }
    }

    /// <summary>悬停提示：对应边缘浮出的 44px 圆形箭头（纯装饰，不参与命中测试）。</summary>
    private Border CreatePageHint(bool prev)
    {
        var icon = new PathShape
        {
            Width = 20,
            Height = 20,
            Data = (Geometry)FindResource(prev ? "Ico.ChevL" : "Ico.ChevR"),
            Style = (Style)FindResource("IconPath"),
        };
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Ink.Text2");

        var hint = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(22),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = prev ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(prev ? 36 : 0, 0, prev ? 0 : 36, 0),
            IsHitTestVisible = false,
            Child = icon,
        };
        hint.SetResourceReference(Border.BackgroundProperty, "Ink.Surface");
        hint.SetResourceReference(Border.BorderBrushProperty, "Ink.Border");

        // 悬停到本格才浮出（与原型一致：0 → 0.95）
        var style = new Style(typeof(Border));
        style.Setters.Add(new Setter(UIElement.OpacityProperty, 0d));
        var hover = new DataTrigger
        {
            Value = true,
            Binding = new Binding("IsMouseOver")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Grid), 1),
            },
        };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.95d));
        style.Triggers.Add(hover);
        hint.Style = style;
        return hint;
    }

    /// <summary>设置面板的九宫格编辑器：每格一个按钮，点一下轮转到下一个动作。</summary>
    private void BuildTapZonePanel()
    {
        TapZonePanel.Children.Clear();
        _tapCells.Clear();

        for (int i = 0; i < TapZoneMap.CellCount; i++)
        {
            int col = i % TapZoneMap.Columns;
            var icon = new PathShape
            {
                Width = 16,
                Height = 16,
                Style = (Style)FindResource("IconPath"),   // Stroke 跟随 Button.Foreground
            };
            var label = new TextBlock
            {
                FontSize = 10.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
            };
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(icon);
            content.Children.Add(label);

            var cell = new Button
            {
                Height = 52,
                Padding = new Thickness(0),
                Tag = i,
                Cursor = Cursors.Hand,
                Content = content,
                // 3 列等分，列间 6px 缝
                Margin = new Thickness(col == 0 ? 0 : 3, 0, col == 2 ? 0 : 3, 6),
            };
            cell.Click += OnTapZoneCellClick;

            _tapCells.Add((cell, icon, label));
            TapZonePanel.Children.Add(cell);
        }
    }

    /// <summary>按当前映射刷新编辑器：已绑定 = accent-soft 底 + 强调色，空置 = surface 底 + 次要文字。</summary>
    private void RefreshTapZonePanel()
    {
        for (int i = 0; i < _tapCells.Count; i++)
        {
            var (cell, icon, label) = _tapCells[i];
            var (iconKey, text) = TapActionLook(_tapZones[i]);
            bool bound = _tapZones.IsBound(i);

            icon.Data = (Geometry)FindResource(iconKey);
            label.Text = text;
            label.FontWeight = bound ? FontWeights.SemiBold : FontWeights.Normal;
            cell.SetResourceReference(Control.BackgroundProperty, bound ? "Ink.AccentSoft" : "Ink.Surface");
            cell.SetResourceReference(Control.ForegroundProperty, bound ? "Ink.Accent" : "Ink.Text2");
        }
    }

    private async void OnTapZoneCellClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int index }) return;
        await SetTapZoneAsync(_tapZones.Next(index));
    }

    private async void OnTapZoneReset(object sender, RoutedEventArgs e)
    {
        if (_tapZones.ToStorage().SequenceEqual(TapZoneMap.Default.ToStorage())) return;
        await SetTapZoneAsync(TapZoneMap.Default);
        ShowToast("点击区已恢复默认");
    }

    private async Task SetTapZoneAsync(TapZoneMap map)
    {
        _tapZones = map;
        BuildTapZones();
        RefreshTapZonePanel();
        await _library.SaveSettingAsync(KeyTapZones, _tapZones.ToStorage());
    }

    /// <summary>点击阅读页九宫格：按该格映射执行动作。</summary>
    private async void OnTapZoneUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Grid { Tag: int index }) return;
        // 抽屉展开时内容区一律收起抽屉（Scrim 会先吃掉点击，这里再兜一层）
        if (ReaderPanel.Visibility != Visibility.Visible || _drawerOpen || _ctx == null) return;

        switch (_tapZones[index])
        {
            // 翻页不碰边栏状态：点击区唤出的边栏只能靠再次点击中心格收起。
            // 旧实现在这里 HideChrome(force) 顺手把 _chromePinned 清掉，「锁定」变成一次性。
            case TapAction.PrevPage:
                await PrevPageAsync();
                break;
            case TapAction.NextPage:
                await NextPageAsync();
                break;
            case TapAction.ToggleChrome:
                ToggleChromeByTap();
                break;
            case TapAction.AddBookmark:
                await AddBookmarkAtCurrentAsync();
                break;
        }
    }

    // ---- 页眉页脚（UI 规范 v2 §3.7 + v2.2 §4.3，12-10 修订为窗口基准的几何边距），chrome 浮现时淡出 ----

    /// <summary>
    /// 把当前设置落到控件。四个边距都是**几何距离**，不是 Border 内边距：
    /// 页眉上边距 = 文字距窗口顶；下边距 = 文字距分隔线（线隐藏时即距正文）；
    /// 页脚上边距 = 文字距分隔线（同上）；下边距 = 文字距窗口底；
    /// 分隔线左右边距 = 线与窗口左右边的距离（两侧独立，线宽 = 窗口宽 − 左右边距）。
    /// </summary>
    private void ApplyRunning()
    {
        if (Page == null || HeadHost == null) return;

        RunningHeadText.FontSize = _running.FontSize;
        RunningFootLeft.FontSize = _running.FontSize;
        RunningFootRight.FontSize = _running.FontSize;
        RunningFootSingle.FontSize = _running.FontSize;

        // 隐藏即整块收起（连分隔线一起）：正文上下边界随之外移，行数变多 —— 这是几何边距的必然结果
        HeadHost.Visibility = _running.HeadVisible ? Visibility.Visible : Visibility.Collapsed;
        FootHost.Visibility = _running.FootVisible ? Visibility.Visible : Visibility.Collapsed;

        // 对齐：页眉三档；页脚四档（两侧分列 = 双列布局，其余由单行承接）
        RunningHeadText.HorizontalAlignment = _typo.HeadAlign switch
        {
            HeadAlign.Center => HorizontalAlignment.Center,
            HeadAlign.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Left,
        };
        bool split = _typo.FootAlign == FootAlign.Split;
        RunningFootLeft.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        RunningFootRight.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        RunningFootSingle.Visibility = split ? Visibility.Collapsed : Visibility.Visible;
        RunningFootSingle.HorizontalAlignment = _typo.FootAlign switch
        {
            FootAlign.Center => HorizontalAlignment.Center,
            FootAlign.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Left,
        };

        // 四个边距：上/下用 Margin，中间那道间隔用固定高的空行 —— 线隐藏时间隔照样生效，
        // 于是「文字→分隔线」与「文字→正文」自动是同一个量（规范 v2.2 §4.3）。
        HeadTextRow.Margin = new Thickness(0, _typo.HeadMt, 0, 0);
        HeadGap.Height = _typo.HeadMb;
        FootGap.Height = _typo.FootMt;
        FootTextRow.Margin = new Thickness(0, 0, 0, _typo.FootMb);

        // 分隔线：上下各自独立显隐；长度按窗口宽算、恒居中（见 UpdateDividerGeometry）
        HeadDivider.Visibility = _typo.HeadDivider ? Visibility.Visible : Visibility.Collapsed;
        FootDivider.Visibility = _typo.FootDivider ? Visibility.Visible : Visibility.Collapsed;

        UpdateRunningTexts();
        UpdateRunningBands();
        // 块高变化会改正文区高度 → Page.SizeChanged 里 InvalidatePagerIfResized 负责重排
    }

    /// <summary>
    /// 页眉页脚文本：页码随翻页实时更新，进度与底栏滑块同源；
    /// 自定义模板走占位符填充（中英文花括号均识别，输入即渲染）。
    /// </summary>
    private void UpdateRunningTexts()
    {
        if (RunningHeadText == null) return;
        if (_ctx == null)
        {
            RunningHeadText.Text = string.Empty;
            RunningFootLeft.Text = string.Empty;
            RunningFootRight.Text = string.Empty;
            RunningFootSingle.Text = string.Empty;
            return;
        }

        string chapter = _ctx.Index.Chapters[_currentChapter].Title;
        RunningHeadText.Text = _running.Head switch
        {
            RunningHeadMode.Chapter => chapter,
            RunningHeadMode.BookAndChapter => $"{_bookFileName} · {chapter}",
            RunningHeadMode.Custom => FillTemplate(_running.HeadCustom, chapter),
            _ => string.Empty,
        };

        int pageNo = 0, pageCount = 0;
        if (_chapterPages.TryGetValue(_currentChapter, out var pages) && pages.Count > 0)
        {
            pageCount = pages.Count;
            pageNo = Math.Clamp(_currentPage, 0, pages.Count - 1) + 1;
        }
        string pagePart = _running.FootShowsPage && pageCount > 0
            ? $"本章 {pageNo} / {pageCount} 页" : string.Empty;
        string progressPart = _running.FootShowsProgress
            ? $"全书 {ProgressSlider.Value:0}%" : string.Empty;

        if (_typo.FootAlign == FootAlign.Split)
        {
            RunningFootLeft.Text = pagePart;
            RunningFootRight.Text = progressPart;
            RunningFootSingle.Text = string.Empty;
        }
        else
        {
            RunningFootLeft.Text = string.Empty;
            RunningFootRight.Text = string.Empty;
            RunningFootSingle.Text = _running.Foot == RunningFootMode.Custom
                ? FillTemplate(_running.FootCustom, chapter)
                : string.Join(" · ", new[] { pagePart, progressPart }.Where(s => s.Length > 0));
        }
    }

    /// <summary>占位符填充：进度与底栏滑块同源；页码取本章第 N / 共 M。</summary>
    private string FillTemplate(string template, string chapter)
    {
        int pageNo = 0, pageCount = 0;
        if (_ctx != null && _chapterPages.TryGetValue(_currentChapter, out var pages) && pages.Count > 0)
        {
            pageCount = pages.Count;
            pageNo = Math.Clamp(_currentPage, 0, pageCount - 1) + 1;
        }
        return RunningHeadFoot.FillPlaceholders(template, _bookFileName, chapter,
            pageNo, pageCount, $"{ProgressSlider.Value:0}%");
    }

    /// <summary>
    /// 页眉/页脚文字拉成版心宽（对齐基准与正文一致）；分隔线走窗口基准的独立长度模型，
    /// 二者不是同一个量：正文撞上 72em 上限后线仍按窗口宽算，这是「线按窗口、正文按边距」的必然结果。
    /// </summary>
    private void UpdateRunningBands()
    {
        if (Page == null || RunningHeadText == null) return;
        double w = Page.ContentWidth;
        if (w > 1)
        {
            HeadTextRow.Width = w;
            FootTextRow.Width = w;
        }
        UpdateDividerGeometry();
    }

    /// <summary>
    /// 分隔线长度（规范 v2.2 §3.7）：线是独立元素，<c>L = min(W × 长度%, W − 2 × max(左, 右))</c>，
    /// <c>HorizontalAlignment=Center</c> 保证两侧空白相等（左右间距不等时较大者生效）。
    /// W 取 ReaderPanel 宽（窗口基准）；尺寸变化时由 ReaderPanel.SizeChanged 重新调用。
    /// </summary>
    private void UpdateDividerGeometry()
    {
        if (HeadDivider == null || FootDivider == null) return;
        double w = ReaderPanel.ActualWidth;
        if (w <= 1) return;   // 尚未布局，等 SizeChanged 再同步
        HeadDivider.Width = Typo.DividerLength(w, _typo.HeadLen, _typo.HeadMl, _typo.HeadMr);
        FootDivider.Width = Typo.DividerLength(w, _typo.FootLen, _typo.FootMl, _typo.FootMr);
    }

    /// <summary>设置面板选中态跟随当前设置（加载期在 _loadingSettings 保护下调用）。</summary>
    private void SyncRunningPanel()
    {
        if (HeadChapter == null) return;

        HeadChapter.IsChecked = _running.Head == RunningHeadMode.Chapter;
        HeadBookChapter.IsChecked = _running.Head == RunningHeadMode.BookAndChapter;
        HeadCustom.IsChecked = _running.Head == RunningHeadMode.Custom;
        HeadNone.IsChecked = _running.Head == RunningHeadMode.Hidden;
        HeadCustomRow.Visibility = _running.Head == RunningHeadMode.Custom
            ? Visibility.Visible : Visibility.Collapsed;
        // 只在文本真不同时回写：避免每次同步都重置输入光标（打字过程中不调本方法）
        if (!string.Equals(HeadCustomBox.Text, _running.HeadCustom, StringComparison.Ordinal))
            HeadCustomBox.Text = _running.HeadCustom;

        FootFull.IsChecked = _running.Foot == RunningFootMode.PageAndProgress;
        FootPage.IsChecked = _running.Foot == RunningFootMode.PageOnly;
        FootProgress.IsChecked = _running.Foot == RunningFootMode.ProgressOnly;
        FootCustom.IsChecked = _running.Foot == RunningFootMode.Custom;
        FootNone.IsChecked = _running.Foot == RunningFootMode.Hidden;
        FootCustomRow.Visibility = _running.Foot == RunningFootMode.Custom
            ? Visibility.Visible : Visibility.Collapsed;
        if (!string.Equals(FootCustomBox.Text, _running.FootCustom, StringComparison.Ordinal))
            FootCustomBox.Text = _running.FootCustom;

        PhSize10.IsChecked = Math.Abs(_running.FontSize - 10) < 0.01;
        PhSize11.IsChecked = Math.Abs(_running.FontSize - 11) < 0.01;
        PhSize12.IsChecked = Math.Abs(_running.FontSize - 12) < 0.01;
    }

    private async void OnRunningHeadChecked(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || sender is not RadioButton { Tag: string tag }) return;
        if (!RunningHeadFoot.TryParseHead(tag, out var mode)) return;
        await SetRunningAsync(_running.WithHead(mode));
        if (HeadCustomRow != null)
            HeadCustomRow.Visibility = mode == RunningHeadMode.Custom
                ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnRunningFootChecked(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || sender is not RadioButton { Tag: string tag }) return;
        if (!RunningHeadFoot.TryParseFoot(tag, out var mode)) return;
        await SetRunningAsync(_running.WithFoot(mode));
        if (FootCustomRow != null)
            FootCustomRow.Visibility = mode == RunningFootMode.Custom
                ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnRunningSizeChecked(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || sender is not RadioButton { Tag: string tag }) return;
        if (!double.TryParse(tag, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double size)) return;
        await SetRunningAsync(_running.WithFontSize(size));
    }

    /// <summary>自定义模板输入即渲染（规范 v2.2 §4.3）：每敲一个字符立即重填页眉/页脚。</summary>
    private void OnHeadCustomChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingSettings || _running.Head != RunningHeadMode.Custom) return;
        _running = _running.WithHeadCustom(HeadCustomBox.Text);
        UpdateRunningTexts();
        _ = _library.SaveSettingAsync(KeyPageHeadCustom, _running.HeadCustom);
    }

    private void OnFootCustomChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingSettings || _running.Foot != RunningFootMode.Custom) return;
        _running = _running.WithFootCustom(FootCustomBox.Text);
        UpdateRunningTexts();
        _ = _library.SaveSettingAsync(KeyPageFootCustom, _running.FootCustom);
    }

    private async Task SetRunningAsync(RunningHeadFoot next)
    {
        if (next.Head == _running.Head && next.Foot == _running.Foot &&
            next.HeadCustom == _running.HeadCustom && next.FootCustom == _running.FootCustom &&
            Math.Abs(next.FontSize - _running.FontSize) < 0.01) return;

        _running = next;
        ApplyRunning();

        await _library.SaveSettingAsync(KeyPageHeader, RunningHeadFoot.ToId(_running.Head));
        await _library.SaveSettingAsync(KeyPageFooter, RunningHeadFoot.ToId(_running.Foot));
        await _library.SaveSettingAsync(KeyPageHfFontSize, _running.FontSize);
    }

    private void OnCycleTheme(object sender, RoutedEventArgs e)
    {
        int idx = ReaderThemes.All.ToList().IndexOf(_theme);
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
        ContinueRing.TrackBrush = _theme.Surface2Brush;
        ContinueRing.FillBrush = _theme.AccentBrush;
        ContinueRing.HoleBrush = _theme.SurfaceBrush;
        UpdateReaderTitle();
    }

    private void OnFontSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FontSizeLabel == null) return; // XAML 加载期会提前触发
        FontSizeLabel.Text = $"{e.NewValue:0}";
        if (_loadingSettings) return;
        ApplyTypesetting();
        _ = _library.SaveSettingAsync(KeyFontSize, e.NewValue);
    }

    private void OnLineSpacingChecked(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || sender is not RadioButton { Tag: string tag }) return;
        if (!double.TryParse(tag, out double value)) return;
        _lineSpacing = value;
        ApplyTypesetting();
        _ = _library.SaveSettingAsync(KeyLineSpacing, value);
    }

    private void SyncLineSpacingSeg()
    {
        var target = new[] { (LhCompact, 1.4), (LhNormal, 1.7), (LhLoose, 2.0) }
            .OrderBy(p => Math.Abs(p.Item2 - _lineSpacing))
            .First();
        _lineSpacing = target.Item2;   // 旧版本 1.2/2.2 等自由值吸附到三档
        target.Item1.IsChecked = true;
    }

    private void OnIndentToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        ApplyTypesetting();
        _ = _library.SaveSettingAsync(KeyIndent, IndentToggle.IsChecked == true ? 2 : 0);
    }

    // ---- 排版自定义面板（规范 v2.2 §4.3）：正文字体选项列表 + 版面类设置 ----

    /// <summary>正文字体列表（原型 .font-list）：每行「名称 + 永字实时预览」，选中态 accent 边框 + soft 底。</summary>
    private void BuildFontList()
    {
        FontListPanel.Children.Clear();
        for (int i = 0; i < BodyFonts.Length; i++)
        {
            var (name, stack) = BodyFonts[i];
            var preview = new TextBlock
            {
                Text = "永",
                FontFamily = new FontFamily(stack),
                FontSize = 17,
                Margin = new Thickness(0, 0, 12, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            var label = new TextBlock { Text = FontDisplayName(name), FontSize = 13 };
            var row = new Button
            {
                Height = 36,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand,
                Content = new DockPanel { LastChildFill = false },
            };
            DockPanel.SetDock(preview, Dock.Right);
            var content = (DockPanel)row.Content;
            content.Children.Add(preview);
            content.Children.Add(label);
            row.Click += OnFontRowClick;
            FontListPanel.Children.Add(row);
        }
        RefreshFontList();
    }

    private static string FontDisplayName(string name) => name switch
    {
        "LXGW WenKai" => "霞鹜文楷",
        "KaiTi" => "楷体",
        "SimSun" => "宋体",
        "Microsoft YaHei UI" => "微软雅黑",
        _ => "等线",
    };

    private void RefreshFontList()
    {
        for (int i = 0; i < FontListPanel.Children.Count && i < BodyFonts.Length; i++)
        {
            var row = (Button)FontListPanel.Children[i];
            bool on = i == _fontIndex;
            row.SetResourceReference(Control.BackgroundProperty, on ? "Ink.AccentSoft" : "Ink.Surface");
            row.BorderBrush = null;
            if (on)
            {
                row.BorderThickness = new Thickness(1);
                row.SetResourceReference(Control.BorderBrushProperty, "Ink.Accent");
            }
            else
            {
                row.BorderThickness = new Thickness(1);
                row.SetResourceReference(Control.BorderBrushProperty, "Ink.Border");
            }
            row.SetResourceReference(Control.ForegroundProperty, on ? "Ink.Accent" : "Ink.Text");
            if (row.Content is DockPanel panel &&
                panel.Children.Count > 1 && panel.Children[1] is TextBlock label)
                label.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void OnFontRowClick(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        int index = FontListPanel.Children.IndexOf(sender as UIElement);
        if (index < 0 || index == _fontIndex) return;
        _fontIndex = index;
        RefreshFontList();
        ApplyTypesetting();
        _ = _library.SaveSettingAsync(KeyFontFamily, BodyFonts[_fontIndex].Name);
    }

    private void SelectFontByName(string name, bool save)
    {
        _fontIndex = Array.FindIndex(BodyFonts, f => f.Name == name);
        if (_fontIndex < 0) _fontIndex = 0;
        RefreshFontList();
        if (save) _ = _library.SaveSettingAsync(KeyFontFamily, BodyFonts[_fontIndex].Name);
    }

    private string SelectedFontStack()
        => BodyFonts[Math.Clamp(_fontIndex, 0, BodyFonts.Length - 1)].Stack;

    // ---- 排版面板：对齐 / 边距 / 分隔线 / 字距 / 段距 / 字重（全部即时作用于版心） ----

    private async void OnHeadAlignChecked(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || sender is not RadioButton { Tag: string tag }) return;
        if (!Typo.TryParseHeadAlign(tag, out var align)) return;
        _typo.HeadAlign = align;
        ApplyRunning();
        await _library.SaveSettingAsync(Typo.KeyHeadAlign, Typo.ToId(align));
    }

    private async void OnFootAlignChecked(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || sender is not RadioButton { Tag: string tag }) return;
        if (!Typo.TryParseFootAlign(tag, out var align)) return;
        _typo.FootAlign = align;
        ApplyRunning();
        await _library.SaveSettingAsync(Typo.KeyFootAlign, Typo.ToId(align));
    }

    /// <summary>页眉/页脚上下边距与分隔线左右内缩：一处 handler 按 Tag 分发（页眉页脚共用）。</summary>
    private async void OnTypoMarginChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingSettings || Page == null) return;
        double value = Math.Round(e.NewValue, MidpointRounding.AwayFromZero);
        string key = sender switch
        {
            Slider { Name: "HeadMtSlider" } => Typo.KeyHeadMt,
            Slider { Name: "HeadMbSlider" } => Typo.KeyHeadMb,
            Slider { Name: "FootMtSlider" } => Typo.KeyFootMt,
            Slider { Name: "FootMbSlider" } => Typo.KeyFootMb,
            _ => string.Empty,
        };
        switch (key)
        {
            case Typo.KeyHeadMt: _typo.HeadMt = value; break;
            case Typo.KeyHeadMb: _typo.HeadMb = value; break;
            case Typo.KeyFootMt: _typo.FootMt = value; break;
            case Typo.KeyFootMb: _typo.FootMb = value; break;
            default: return;
        }
        SetSliderLabels();
        ApplyRunning();
        await _library.SaveSettingAsync(key, value.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
    }

    private async void OnBodyMarginChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingSettings || Page == null) return;
        double value = Math.Round(e.NewValue, MidpointRounding.AwayFromZero);
        switch (sender)
        {
            case Slider { Name: "BodyMtSlider" }: _typo.BodyMt = value; break;
            case Slider { Name: "BodyMbSlider" }: _typo.BodyMb = value; break;
            case Slider { Name: "BodyMlSlider" }: _typo.BodyMl = value; break;
            case Slider { Name: "BodyMrSlider" }: _typo.BodyMr = value; break;
            default: return;
        }
        SetSliderLabels();
        ApplyTypo();
        await _library.SaveSettingAsync(((Slider)sender).Name == "BodyMtSlider" ? Typo.KeyBodyMt
            : ((Slider)sender).Name == "BodyMbSlider" ? Typo.KeyBodyMb
            : ((Slider)sender).Name == "BodyMlSlider" ? Typo.KeyBodyMl
            : Typo.KeyBodyMr, value.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>页眉 / 页脚分隔线的显隐各自独立（规范 v2.2 §3.7）。</summary>
    private async void OnDividerToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || Page == null) return;
        string key;
        switch (sender)
        {
            case ToggleButton { Name: "HeadDividerToggle" }:
                _typo.HeadDivider = HeadDividerToggle.IsChecked == true;
                key = Typo.KeyHeadDivider;
                break;
            case ToggleButton { Name: "FootDividerToggle" }:
                _typo.FootDivider = FootDividerToggle.IsChecked == true;
                key = Typo.KeyFootDivider;
                break;
            default:
                return;
        }
        ApplyRunning();
        await _library.SaveSettingAsync(key, sender is ToggleButton { IsChecked: true } ? "1" : "0");
    }

    /// <summary>
    /// 分隔线的长度（占窗口宽 %）与左右间距（线两侧最小留白）：一组 handler 按控件名分发，
    /// 页眉页脚各三个（规范 v2.2 §3.7「线恒居中，L = min(W × %, W − 2 × max(左, 右))」）。
    /// </summary>
    private async void OnDividerSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingSettings || Page == null) return;
        double value = Math.Round(e.NewValue, MidpointRounding.AwayFromZero);
        string key;
        switch (sender)
        {
            case Slider { Name: "HeadLenSlider" }: _typo.HeadLen = value; key = Typo.KeyHeadLen; break;
            case Slider { Name: "HeadMlSlider" }: _typo.HeadMl = value; key = Typo.KeyHeadMl; break;
            case Slider { Name: "HeadMrSlider" }: _typo.HeadMr = value; key = Typo.KeyHeadMr; break;
            case Slider { Name: "FootLenSlider" }: _typo.FootLen = value; key = Typo.KeyFootLen; break;
            case Slider { Name: "FootMlSlider" }: _typo.FootMl = value; key = Typo.KeyFootMl; break;
            case Slider { Name: "FootMrSlider" }: _typo.FootMr = value; key = Typo.KeyFootMr; break;
            default: return;
        }
        SetSliderLabels();
        ApplyRunning();
        await _library.SaveSettingAsync(key, value.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
    }

    private async void OnLetterSpacingChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingSettings || Page == null) return;
        _typo.LetterSpacing = Math.Round(e.NewValue, 2);
        LetterSpacingLabel.Text = $"{_typo.LetterSpacing:0.00}";
        ApplyTypo();
        await _library.SaveSettingAsync(Typo.KeyLetterSpacing, _typo.LetterSpacing.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
    }

    private async void OnParaSpacingChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingSettings || Page == null) return;
        _typo.ParaSpacing = Math.Round(e.NewValue, 2);
        ParaSpacingLabel.Text = $"{_typo.ParaSpacing:0.00}";
        ApplyTypo();
        await _library.SaveSettingAsync(Typo.KeyParaSpacing, _typo.ParaSpacing.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
    }

    private async void OnWeightChecked(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || Page == null) return;
        if (sender is not RadioButton { Tag: string tag } ||
            !int.TryParse(tag, out int weight)) return;
        _typo.FontWeight = Typo.SnapWeight(tag);
        ApplyTypo();
        await _library.SaveSettingAsync(Typo.KeyFontWeight,
            _typo.FontWeight.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>全部数值滑块的角标（值变了角标同步；SyncTypoPanel 里统一回写）。</summary>
    private void SetSliderLabels()
    {
        HeadMtLabel.Text = $"{_typo.HeadMt:0}";
        HeadMbLabel.Text = $"{_typo.HeadMb:0}";
        FootMtLabel.Text = $"{_typo.FootMt:0}";
        FootMbLabel.Text = $"{_typo.FootMb:0}";
        HeadLenLabel.Text = $"{_typo.HeadLen:0}%";
        HeadMlLabel.Text = $"{_typo.HeadMl:0}";
        HeadMrLabel.Text = $"{_typo.HeadMr:0}";
        FootLenLabel.Text = $"{_typo.FootLen:0}%";
        FootMlLabel.Text = $"{_typo.FootMl:0}";
        FootMrLabel.Text = $"{_typo.FootMr:0}";
        BodyMtLabel.Text = $"{_typo.BodyMt:0}";
        BodyMbLabel.Text = $"{_typo.BodyMb:0}";
        BodyMlLabel.Text = $"{_typo.BodyMl:0}";
        BodyMrLabel.Text = $"{_typo.BodyMr:0}";
        LetterSpacingLabel.Text = $"{_typo.LetterSpacing:0.00}";
        ParaSpacingLabel.Text = $"{_typo.ParaSpacing:0.00}";
    }

    /// <summary>控件选中态/数值回写（加载、重置、探针共用；_loadingSettings 期间不回写文本框）。</summary>
    private void SyncTypoPanel()
    {
        if (HaLeft == null) return;

        HaLeft.IsChecked = _typo.HeadAlign == HeadAlign.Left;
        HaCenter.IsChecked = _typo.HeadAlign == HeadAlign.Center;
        HaRight.IsChecked = _typo.HeadAlign == HeadAlign.Right;
        FaSplit.IsChecked = _typo.FootAlign == FootAlign.Split;
        FaLeft.IsChecked = _typo.FootAlign == FootAlign.Left;
        FaCenter.IsChecked = _typo.FootAlign == FootAlign.Center;
        FaRight.IsChecked = _typo.FootAlign == FootAlign.Right;

        HeadMtSlider.Value = _typo.HeadMt;
        HeadMbSlider.Value = _typo.HeadMb;
        FootMtSlider.Value = _typo.FootMt;
        FootMbSlider.Value = _typo.FootMb;
        HeadLenSlider.Value = _typo.HeadLen;
        HeadMlSlider.Value = _typo.HeadMl;
        HeadMrSlider.Value = _typo.HeadMr;
        FootLenSlider.Value = _typo.FootLen;
        FootMlSlider.Value = _typo.FootMl;
        FootMrSlider.Value = _typo.FootMr;
        BodyMtSlider.Value = _typo.BodyMt;
        BodyMbSlider.Value = _typo.BodyMb;
        BodyMlSlider.Value = _typo.BodyMl;
        BodyMrSlider.Value = _typo.BodyMr;
        LetterSpacingSlider.Value = _typo.LetterSpacing;
        ParaSpacingSlider.Value = _typo.ParaSpacing;
        HeadDividerToggle.IsChecked = _typo.HeadDivider;
        FootDividerToggle.IsChecked = _typo.FootDivider;

        Wt300.IsChecked = _typo.FontWeight == 300;
        Wt400.IsChecked = _typo.FontWeight == 400;
        Wt500.IsChecked = _typo.FontWeight == 500;
        Wt600.IsChecked = _typo.FontWeight == 600;

        // 自定义模板文本框由 SyncRunningPanel 统一回写（仅在与当前值不同时）
        SetSliderLabels();
        SyncRunningPanel();
    }

    // ---- 设置一级 / 二级导航（规范 v2.2 §4.3） ----

    private void OpenSub(string id)
    {
        SetHome.Visibility = Visibility.Collapsed;
        SubTypo.Visibility = id == "typo" ? Visibility.Visible : Visibility.Collapsed;
        SubVoice.Visibility = id == "voice" ? Visibility.Visible : Visibility.Collapsed;
        SubTap.Visibility = id == "tap" ? Visibility.Visible : Visibility.Collapsed;
        _subPanel = id;
        PanelSet.ScrollToTop();
    }

    private void CloseSub()
    {
        if (_subPanel == null || SetHome == null) return;   // XAML 加载期防御
        SetHome.Visibility = Visibility.Visible;
        SubTypo.Visibility = Visibility.Collapsed;
        SubVoice.Visibility = Visibility.Collapsed;
        SubTap.Visibility = Visibility.Collapsed;
        _subPanel = null;
        PanelSet.ScrollToTop();
    }

    private void OnOpenTypoSub(object sender, RoutedEventArgs e) => OpenSub("typo");

    private void OnOpenVoiceSub(object sender, RoutedEventArgs e) => OpenSub("voice");

    private void OnOpenTapSub(object sender, RoutedEventArgs e) => OpenSub("tap");

    private void OnBackToSetHome(object sender, RoutedEventArgs e) => CloseSub();

    // ---- 二次确认对话框（排版重置；遮罩 + 卡片，Esc / 点遮罩可取消，不用 MessageBox） ----

    private void AskConfirm(string title, string body, string okText, Action onOk)
    {
        ConfirmTitle.Text = title;
        ConfirmBody.Text = body;
        ConfirmOk.Content = okText;
        _confirmAction = onOk;
        ConfirmOverlay.Visibility = Visibility.Visible;
        ConfirmOverlay.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
        ConfirmCardScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        ConfirmCardScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void CloseConfirm()
    {
        if (ConfirmOverlay.Visibility != Visibility.Visible) return;
        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(150));
        anim.Completed += (_, _) =>
        {
            if (ConfirmOverlay.Opacity == 0) ConfirmOverlay.Visibility = Visibility.Collapsed;
        };
        ConfirmOverlay.BeginAnimation(OpacityProperty, anim);
        _confirmAction = null;
    }

    private void OnConfirmOk(object sender, RoutedEventArgs e)
    {
        Action? action = _confirmAction;
        CloseConfirm();
        action?.Invoke();
    }

    private void OnConfirmCancel(object sender, RoutedEventArgs e) => CloseConfirm();

    private void OnConfirmMaskClick(object sender, MouseButtonEventArgs e)
    {
        // 点在卡片外（遮罩本体）才取消；点卡片冒泡上来不算
        if (e.OriginalSource == ConfirmOverlay) CloseConfirm();
    }

    // ---- 恢复默认排版（全部排版项含正文字体回初始值，控件选中态同步） ----

    private void OnResetTypo(object sender, RoutedEventArgs e)
    {
        AskConfirm("恢复默认排版？",
            "页眉页脚、分隔线、正文边距、字体与间距的全部排版设置将恢复初始状态。",
            "恢复默认", ResetTypoToDefault);
    }

    private async void ResetTypoToDefault()
    {
        _typo = new Typo();
        _running = RunningHeadFoot.Default;
        _lineSpacing = 1.7;
        SelectFontByName(BodyFonts[0].Name, save: false);
        IndentToggle.IsChecked = true;

        SyncTypoPanel();
        SyncRunningPanel();
        ApplyRunning();
        ApplyTypesetting();
        ApplyTypo();

        await _library.SaveSettingAsync(KeyLineSpacing, _lineSpacing);
        await _library.SaveSettingAsync(KeyIndent, 2);
        await _library.SaveSettingAsync(KeyFontFamily, BodyFonts[0].Name);
        await _library.SaveSettingAsync(KeyPageHeader, RunningHeadFoot.ToId(_running.Head));
        await _library.SaveSettingAsync(KeyPageFooter, RunningHeadFoot.ToId(_running.Foot));
        await _library.SaveSettingAsync(KeyPageHfFontSize, _running.FontSize);
        await _library.SaveSettingAsync(KeyPageHeadCustom, _running.HeadCustom);
        await _library.SaveSettingAsync(KeyPageFootCustom, _running.FootCustom);
        foreach (var (key, value) in _typo.ToStorage())
            await _library.SaveSettingAsync(key, value);

        ShowToast("排版已恢复默认");
    }

    private void OnTtsRateChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TtsRateLabel == null) return;
        TtsRateLabel.Text = $"{e.NewValue:0}";
        _tts.Rate = (int)e.NewValue;
        if (!_loadingSettings) _ = _library.SaveSettingAsync(KeyTtsRate, (int)e.NewValue);
    }

    private void ApplyTypesetting()
    {
        if (Page == null) return;
        Page.FontSize = FontSizeSlider.Value;
        Page.LineSpacing = _lineSpacing;
        Page.ParagraphIndentChars = IndentToggle.IsChecked == true ? 2 : 0;
        Page.FontFamily = new FontFamily(SelectedFontStack());
        InvalidatePager();
        UpdateRunningBands();   // 字号变了，版心宽度（40em）跟着变，页眉页脚发丝线要重算
    }

    /// <summary>排版二级面板的版面类设置落到版心：字距 / 段距 / 字重 / 正文四向边距，改完重排。</summary>
    private void ApplyTypo()
    {
        if (Page == null) return;
        Page.LetterSpacingEms = _typo.LetterSpacing;
        Page.ParagraphGapEms = _typo.ParaSpacing;
        Page.FontWeight = _typo.FontWeight switch
        {
            300 => FontWeights.Light,
            500 => FontWeights.Medium,
            600 => FontWeights.SemiBold,
            _ => FontWeights.Normal,
        };
        Page.PagePadding = new Thickness(_typo.BodyMl, _typo.BodyMt, _typo.BodyMr, _typo.BodyMb);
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
            ShowToast($"已将《{DisplayTitle(vm.Book.Title)}》移出书架");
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
            _chapterItems.Add(new ChapterItemVm { Index = c.Index, Title = c.Title });
        ChapterList.ItemsSource = _chapterItems;

        await LoadBookmarksAsync();

        Title = $"{Path.GetFileName(path)} - 墨阅 InkReader";
        ShelfPanel.Visibility = Visibility.Collapsed;
        ReaderPanel.Visibility = Visibility.Visible;
        UpdateReaderTitle();

        // 阅读器刚从 Collapsed 转为可见时 PageView 尚无实际高度，
        // 必须先完成一次布局，否则分页器会按 1px 高度切页（每页一行）。
        Page.UpdateLayout();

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
        ShowChrome(grace: ChromeWakeGrace);
    }

    /// <summary>顶栏标题：书名（次要色）· 章节（正文色加粗），对应原型 rtitle + b。</summary>
    private void UpdateReaderTitle()
    {
        if (ReaderTitle == null) return;
        ReaderTitle.Inlines.Clear();
        if (_ctx == null)
        {
            ReaderTitle.Text = string.Empty;
            return;
        }
        var bookRun = new Run(_bookFileName + " · ");
        bookRun.SetResourceReference(TextElement.ForegroundProperty, "Ink.Text2");
        var chapterRun = new Run(_ctx.Index.Chapters[_currentChapter].Title)
        {
            FontWeight = FontWeights.SemiBold,
        };
        chapterRun.SetResourceReference(TextElement.ForegroundProperty, "Ink.Text");
        ReaderTitle.Inlines.Add(bookRun);
        ReaderTitle.Inlines.Add(chapterRun);
    }

    // ---- 分页器与页缓存 ----

    private WpfTextPager EnsurePager()
    {
        // 兜底：窗口未完成布局时强制测量一次
        if (Page.ActualHeight < Page.PagePadding.Top + Page.PagePadding.Bottom + 40)
            Page.UpdateLayout();

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double width = Math.Max(1, Page.ContentWidth);
        double height = Math.Max(1, Page.ActualHeight - Page.PagePadding.Top - Page.PagePadding.Bottom);

        if (_pager == null ||
            width != _lastPagerWidth || height != _lastPagerHeight ||
            dpi != _lastPagerDpi || Page.FontSize != _pager.FontSize ||
            Page.LineSpacing != _lastLineSpacing || Page.FontFamily != _lastFontFamily ||
            Page.ParagraphIndentChars != _lastIndent ||
            Page.LetterSpacingEms != _lastLetterSpacing ||
            Page.ParagraphGapEms != _lastParaSpacing ||
            Page.FontWeight != _lastFontWeight || Page.PagePadding != _lastPagePadding)
        {
            // 首页为章标题预留空间：标题行高 + 1.6em 留白，与 PageView.OnRender 同口径
            var displayTypeface = new Typeface(Page.DisplayFontFamily,
                FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            double firstPageReserve =
                TextLayoutEngine.SampleLineHeight(displayTypeface, Page.FontSize * 1.25, dpi)
                + Page.FontSize * 1.6;

            _pager = new WpfTextPager(Page.FontFamily, Page.FontSize, Page.LineSpacing,
                width, height, dpi, Page.ParagraphIndentChars,
                Page.FontSize * Page.ParagraphGapEms, firstPageReserve,
                Page.FontSize * Page.LetterSpacingEms, Page.FontWeight);
            _lastPagerWidth = width;
            _lastPagerHeight = height;
            _lastPagerDpi = dpi;
            _lastLineSpacing = Page.LineSpacing;
            _lastFontFamily = Page.FontFamily;
            _lastIndent = Page.ParagraphIndentChars;
            _lastLetterSpacing = Page.LetterSpacingEms;
            _lastParaSpacing = Page.ParagraphGapEms;
            _lastFontWeight = Page.FontWeight;
            _lastPagePadding = Page.PagePadding;
            _chapterPages.Clear();
        }
        return _pager;
    }

    /// <summary>仅在版心尺寸真的变化时重排（可见性切换、动画等不应触发）。</summary>
    private void InvalidatePagerIfResized()
    {
        if (_ctx == null || _pager == null) return;
        double w = Math.Max(1, Page.ContentWidth);
        double h = Math.Max(1, Page.ActualHeight - Page.PagePadding.Top - Page.PagePadding.Bottom);
        if (Math.Abs(w - _lastPagerWidth) < 0.5 && Math.Abs(h - _lastPagerHeight) < 0.5) return;
        InvalidatePager();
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
            pages = EnsurePager().Paginate(text, index, _ctx.Index.Chapters[index].Title);
            _chapterPages[index] = pages;
            UpdateChapterPageEstimates(text.Length, pages.Count);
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

        UpdateReaderTitle();
        RenderPage();
    }

    /// <summary>用已分页章节的实际「每页字符数」估算其余章节页数（目录右侧 11px 数字）。</summary>
    private void UpdateChapterPageEstimates(int chapterChars, int pageCount)
    {
        if (_ctx == null || pageCount <= 0 || chapterChars <= 0) return;
        double charsPerPage = chapterChars / (double)pageCount;
        if (charsPerPage <= 0) return;

        foreach (var item in _chapterItems)
        {
            int est = Math.Max(1, (int)Math.Ceiling(_ctx.Index.Chapters[item.Index].CharLength / charsPerPage));
            item.PageCount = $"{est} 页";
        }
        ChapterList.Items.Refresh();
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

        // chrome 信息（底栏只留进度条与页码，章节名不再显示）
        PageInfo.Text = $"{_currentPage + 1} / {pages.Count} · {pct:0}%";
        ProgressSlider.Value = pct;

        // 页眉页脚：页码实时更新，进度与底栏滑块同源
        UpdateRunningTexts();
        UpdateRunningBands();

        PlayPageFlip();
        ScheduleProgressSave();
    }

    /// <summary>翻页动效：250ms 位移 14px + 淡入（原型 .page-flip）。</summary>
    private void PlayPageFlip()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var slide = new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease };
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(250));
        PageShift.BeginAnimation(TranslateTransform.XProperty, slide);
        Page.BeginAnimation(OpacityProperty, fade);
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
        HideJumpBack();   // 普通翻页后回退提示立即消失（规范 v2.2 §3.5）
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
        HideJumpBack();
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

    private async void OnChapterSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressChapterSelection || _ctx == null || ChapterList.SelectedIndex < 0) return;
        _pendingHighlight = null;
        await LoadChapterAsync(ChapterList.SelectedIndex, firstPage: true);
    }

    // ---- 底栏进度条：拖动预览 → 松手跳页 → 回退提示（规范 v2.2 §3.5 跳转回退） ----

    /// <summary>拖动开始：记录拖动前位置（回退目标），进入预览态。</summary>
    private void OnProgressDragStarted(object sender, DragStartedEventArgs e)
    {
        if (_ctx == null) return;
        _progressDragging = true;
        _jumpBackFrom = (CurrentGlobalOffset(), _currentChapter, _currentPage);
    }

    /// <summary>拖动过程中：页码槽只预览目标百分比，不真正翻页。</summary>
    private void OnProgressValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_progressDragging || PageInfo == null) return;
        PageInfo.Text = $"目标 {e.NewValue:0}%";
    }

    /// <summary>松手：按全书百分比跳转；目标页 ≠ 拖动前页时浮出回退提示。</summary>
    private async void OnProgressDragCommitted(object sender, DragCompletedEventArgs e)
    {
        if (!_progressDragging) return;
        _progressDragging = false;
        var from = _jumpBackFrom;
        _jumpBackFrom = null;
        if (from is not { } f) return;
        await SeekToPercentAsync(ProgressSlider.Value, f);
    }

    /// <summary>
    /// 底栏点击定位：点胶囊里进度条那一段的任意位置都跳到该处百分比，落点逻辑与拖动松手
    /// 完全一致（同一个 <see cref="SeekToPercentAsync"/>）。按在圆头 thumb 上则放行，
    /// 交给原生拖动；点在页码槽 / 左内边距（进度条横向范围之外）不接管。
    /// </summary>
    private async void OnBottomBarClicked(object sender, MouseButtonEventArgs e)
    {
        if (_ctx == null || _progressDragging) return;
        if (IsInsideThumb(e.OriginalSource as DependencyObject)) return;
        if (ProgressSlider.Template.FindName("PART_Track", ProgressSlider) is not Track track) return;

        Point pt = e.GetPosition(track);
        if (pt.X < 0 || pt.X > track.ActualWidth) return;

        e.Handled = true;   // 拦下 Track 里 RepeatButton 的 LargeChange 命令，统一走下面的定位
        await TrySeekAtBarPointAsync(pt);
    }

    /// <summary>按「进度条内的一点」定位：点击处理器与探针共用这条入口。</summary>
    private async Task TrySeekAtBarPointAsync(Point pointInTrack)
    {
        var from = (CurrentGlobalOffset(), _currentChapter, _currentPage);
        double pct = PercentAtPoint(pointInTrack);
        ProgressSlider.Value = pct;   // 滑块先跟到点位（_progressDragging 为 false，不触发「目标 x%」预览）
        await SeekToPercentAsync(pct, from);
    }

    /// <summary>把轨道内的一个点换算成百分比（含 thumb 半宽的端点校正），点击定位的唯一换算入口。</summary>
    private double PercentAtPoint(Point pointInTrack)
    {
        if (ProgressSlider.Template.FindName("PART_Track", ProgressSlider) is not Track track)
            return ProgressSlider.Value;
        return Math.Clamp(track.ValueFromPoint(pointInTrack),
                          ProgressSlider.Minimum, ProgressSlider.Maximum);
    }

    /// <summary>命中滑块本体（圆头 thumb）时不接管点击：拖拽与点击定位不能同时生效。</summary>
    private bool IsInsideThumb(DependencyObject? node)
    {
        while (node is Visual && !ReferenceEquals(node, ChromeBottom))
        {
            if (node is Thumb) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    /// <summary>按全书百分比跳页；落点 ≠ 起点时浮出回退提示。拖动松手与点击轨道共用。</summary>
    private async Task SeekToPercentAsync(double pct, (long Global, int Chapter, int Page) from)
    {
        if (_ctx == null || _ctx.Index.TotalChars <= 0) return;
        long target = Math.Clamp((long)(_ctx.Index.TotalChars * pct / 100.0), 0, _ctx.Index.TotalChars - 1);
        _pendingHighlight = null;
        await RepaginateAsync(target);

        if (_ctx != null && (_currentChapter != from.Chapter || _currentPage != from.Page))
        {
            ShowJumpBack(from);
        }
        ShowChrome(grace: ChromeWakeGrace);   // 松手 / 点击后让底栏停留片刻，便于确认落点
    }

    /// <summary>回退提示文本里的章序号：章标题首 token 形如「第二十四章」；否则按章序数生成。</summary>
    private string ChapterOrdinalLabel(int chapterIndex)
    {
        if (_ctx == null || chapterIndex < 0 || chapterIndex >= _ctx.Index.Chapters.Count)
            return $"第 {chapterIndex + 1} 章";
        string title = _ctx.Index.Chapters[chapterIndex].Title.Trim();
        int sp = title.IndexOf(' ');
        string head = sp > 0 ? title[..sp] : title;
        return head.StartsWith("第", StringComparison.Ordinal) && head.EndsWith("章")
            ? head : $"第 {chapterIndex + 1} 章";
    }

    /// <summary>
    /// 全书绝对页码估算：前面的章取实际页数（未分页的用目录估算），加当前章内页序。
    /// 规范 v2.3 起回退提示改用章内页码，产品路径不再调用；仅探针拿它做对照，
    /// 用来证明文案里的页码确实不是全书绝对页码。
    /// </summary>
    private int AbsolutePageOf(int chapterIndex, int pageInChapter)
    {
        int abs = 0;
        for (int c = 0; c < chapterIndex && c < _chapterItems.Count; c++)
        {
            if (_chapterPages.TryGetValue(c, out var cp)) abs += cp.Count;
            else if (int.TryParse(_chapterItems[c].PageCount?.Replace(" 页", ""), out int est)) abs += est;
        }
        return abs + pageInChapter + 1;
    }

    private void ShowJumpBack((long Global, int Chapter, int Page) from)
    {
        _jumpBackFrom = from;
        // 页码取「章内第几页」（= 底栏「x / y」的 x），不是全书绝对页码：
        // 章序号已在文案里给出，再叠一个跨章累计的数会读成「第二十四章 第 218 页」这种莫名的数。
        JumpBack.Content = $"回到{ChapterOrdinalLabel(from.Chapter)} 第 {from.Page + 1} 页";
        if (JumpBack.Visibility != Visibility.Visible)
        {
            JumpBack.Visibility = Visibility.Visible;
            JumpBackShift.Y = 8;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        JumpBack.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(250)));
        JumpBackShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease });
        _jumpBackTimer.Stop();
        _jumpBackTimer.Start();   // 8s 未操作自动消失
    }

    private void HideJumpBack()
    {
        if (JumpBack == null || JumpBack.Visibility != Visibility.Visible) return;
        _jumpBackTimer.Stop();
        _jumpBackFrom = null;
        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        anim.Completed += (_, _) =>
        {
            if (JumpBack.Opacity == 0) JumpBack.Visibility = Visibility.Collapsed;
        };
        JumpBack.BeginAnimation(OpacityProperty, anim);
    }

    private async void OnJumpBackClick(object sender, RoutedEventArgs e)
    {
        if (_jumpBackFrom is not { } from) return;
        HideJumpBack();
        _pendingHighlight = null;
        await RepaginateAsync(from.Global);
    }

    // ---- chrome 显隐（§3.5）：指针进唤出范围就露出、离开就收起；点击区唤出的则锁定 ----

    private void OnRootMouseMove(object sender, MouseEventArgs e)
    {
        if (ReaderPanel.Visibility != Visibility.Visible) return;

        if (InChromeTrigger(e.GetPosition(ReaderPanel)))
        {
            _chromeHideDelay.Stop();
            ShowChrome();
        }
        else if (_chromeVisible && !_chromePinned && !_drawerOpen
                 && Mouse.LeftButton != MouseButtonState.Pressed)
        {
            // 按住左键途中不排收起：拖进度条时指针必然离开底栏包围盒，
            // 否则一拖就把正在操作的滑块连同整条底栏收掉了
            _chromeHideDelay.Interval = ChromeHideDelay;
            _chromeHideDelay.Start();
        }
    }

    /// <summary>
    /// 底栏背景框是「贴合内容」的（XAML：HorizontalAlignment=Center、无 MaxWidth），
    /// 滑块宽度不能从底栏量——改从阅读版面量：
    /// 宽度 = (版面宽 − 底栏左右边距 48) × BottomProgressRatio，随窗口缩放；
    /// 底栏自身长度 = 内边距 40 + 滑块 + 间距 18 + 页码槽 120，与页码长短无关。
    /// </summary>
    private void UpdateBottomBarMetrics()
    {
        double avail = ReaderPanel.ActualWidth
                       - ChromeBottom.Margin.Left - ChromeBottom.Margin.Right;
        if (avail <= 0) return;

        ProgressSlider.Width = Math.Clamp(Math.Round(avail * BottomProgressRatio),
                                          BottomProgressMin, BottomProgressMax);
    }

    /// <summary>指针整只移出窗口后不再有 MouseMove，这里兜底收起。</summary>
    private void OnRootMouseLeave(object sender, MouseEventArgs e)
    {
        if (ReaderPanel.Visibility != Visibility.Visible || _chromePinned || _drawerOpen) return;
        // 按住左键途中（拖进度条、按住按钮）不收起，否则鼠标一飘出窗口拖拽就断
        if (Mouse.LeftButton == MouseButtonState.Pressed) return;

        // 鼠标捕获或 ToolTip 弹层会让窗口误报 MouseLeave，指针实际仍在版面内时不动
        Point p = Mouse.GetPosition(ReaderPanel);
        if (p.X >= 0 && p.Y >= 0 && p.X <= ReaderPanel.ActualWidth && p.Y <= ReaderPanel.ActualHeight) return;

        _chromeHideDelay.Stop();
        HideChrome();
    }

    /// <summary>
    /// 唤出范围 = 顶/底贴边整宽带 + 顶栏/底栏胶囊的包围盒（外扩一圈）。
    /// 旧实现按「整页宽 × 64px」判定，隔着页面左右空白也会弹出边栏，属于误触发。
    /// </summary>
    private bool InChromeTrigger(Point p)
    {
        double w = ReaderPanel.ActualWidth, h = ReaderPanel.ActualHeight;
        if (w <= 0 || h <= 0) return false;
        if (p.Y <= ChromeEdgeBand || p.Y >= h - ChromeEdgeBand) return true;
        return InChromeHull(ChromeTop, p) || InChromeHull(ChromeBottom, p);
    }

    private bool InChromeHull(FrameworkElement bar, Point p)
    {
        if (bar.ActualWidth <= 0 || bar.ActualHeight <= 0) return false;
        Point origin = bar.TranslatePoint(new Point(0, 0), ReaderPanel);
        return new Rect(
            origin.X - ChromeHullPadX,
            origin.Y - ChromeHullPadY,
            bar.ActualWidth + ChromeHullPadX * 2,
            bar.ActualHeight + ChromeHullPadY * 2).Contains(p);
    }

    /// <summary>指针此刻是否停在唤出范围内（决定程序化唤出后要不要排收起）。</summary>
    private bool PointerInChromeTrigger()
    {
        if (ReaderPanel.Visibility != Visibility.Visible || !ReaderPanel.IsMouseOver) return false;
        return InChromeTrigger(Mouse.GetPosition(ReaderPanel));
    }

    /// <summary>
    /// 显示上下边栏。<paramref name="grace"/> 是指针不在唤出范围内时的停留时长：
    /// 键盘、开书等非指针路径给长一些，指针路径走 <see cref="ChromeHideDelay"/>。
    /// </summary>
    private void ShowChrome(TimeSpan? grace = null)
    {
        _chromeHideDelay.Stop();

        if (!_chromeVisible)
        {
            _chromeVisible = true;
            ChromeTop.IsHitTestVisible = true;
            ChromeBottom.IsHitTestVisible = true;
            FadeChrome(1);
        }

        // 锁定中或抽屉展开时不自动收起；指针仍在唤出范围内时由 MouseMove 继续续命
        if (_chromePinned || _drawerOpen || PointerInChromeTrigger()) return;

        _chromeHideDelay.Interval = grace ?? ChromeHideDelay;
        _chromeHideDelay.Start();
    }

    private void HideChrome(bool force = false)
    {
        _chromeHideDelay.Stop();
        if (!force && (_chromePinned || _drawerOpen)) return;

        _chromeVisible = false;
        // 不设 ReaderPanel.Cursor：光标按视觉树向上解析，面板级赋值会被所有没有自己
        // 光标的子元素继承（抽屉空白区、遮罩都会变成隐形光标）。九宫格各格自带 Hand，
        // 阅读区的光标只由它们决定。
        FadeChrome(0);
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (!_chromeVisible) { ChromeTop.IsHitTestVisible = false; ChromeBottom.IsHitTestVisible = false; }
        };
        t.Start();
    }

    /// <summary>
    /// 点击区里的「开合上下边栏」：唤出即锁定，此后指针移开也不会收起；
    /// 只有再次点击该格才收起。
    /// </summary>
    private void ToggleChromeByTap()
    {
        if (_chromePinned)
        {
            _chromePinned = false;
            HideChrome(force: true);
            return;
        }
        _chromePinned = true;
        ShowChrome();
    }

    /// <summary>200ms 透明度 + 顶栏上浮 12px / 底栏下沉 10px（原型 chrome 动效）。</summary>
    private void FadeChrome(double to)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(to, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
        ChromeTop.BeginAnimation(OpacityProperty, fade);
        ChromeBottom.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(200)));

        ChromeTopShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(to == 0 ? -12 : 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease });
        ChromeBottomShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(to == 0 ? 10 : 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease });

        // 页眉页脚与 chrome 互补：chrome 浮现时淡出、隐去时恢复（原型 #reader.chrome-on）
        double running = to == 0 ? 1 : 0;
        HeadHost.BeginAnimation(OpacityProperty,
            new DoubleAnimation(running, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        FootHost.BeginAnimation(OpacityProperty,
            new DoubleAnimation(running, TimeSpan.FromMilliseconds(200)));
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
        ShowChrome(grace: ChromeWakeGrace);   // 关抽屉回到阅读态，边栏多留一会儿再收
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
        // 面板初始 Visibility 已在 XAML 中显式声明，加载期事件可直接忽略。
        if (PanelToc is null) return;
        PanelToc.Visibility = SegToc.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelBm.Visibility = SegBm.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelSearch.Visibility = SegSearch.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelSet.Visibility = SegSet.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        // 切换页签自动回到一级（规范 v2.2 §4.3 二级导航）
        CloseSub();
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
                Excerpt = b.Excerpt is { Length: > 0 } ex ? CollapseSpaces(ex) : "（无摘要）",
                Meta = $"{pct:0}% · {b.CreatedAt.LocalDateTime:MM-dd HH:mm}",
                GlobalOffset = ch.CharOffset + b.CharOffset,
            };
        }).ToList();
        BookmarkList.ItemsSource = vms;
        BookmarkEmpty.Visibility = vms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnAddBookmark(object sender, RoutedEventArgs e) => await AddBookmarkAtCurrentAsync();

    /// <summary>在当前页添加书签（顶栏按钮与点击区「添加书签」共用）。</summary>
    private async Task AddBookmarkAtCurrentAsync()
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
        string t = pages[Math.Clamp(_currentPage, 0, pages.Count - 1)].Text.Replace("\r", " ");
        // 页文本首行可能是被隐藏的章标题，摘要里不再重复
        string title = _ctx?.Index.Chapters[_currentChapter].Title.Trim() ?? string.Empty;
        string flat = CollapseSpaces(t.Replace("\n", " "));
        if (title.Length > 0 && flat.StartsWith(title, StringComparison.Ordinal))
            flat = flat[title.Length..].Trim();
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
        var sw = System.Diagnostics.Stopwatch.StartNew();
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
                        ChapterTitle = chapters[hit.ChapterIndex].Title,
                        Excerpt = CollapseSpaces(hit.Excerpt),
                        Keyword = kw,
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
                            SearchStatus.Text = $"已找到 {results.Count} 处…";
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
                SearchStatus.Text = $"「{kw}」共 {results.Count} 处 · 流式搜索完成用时 {sw.Elapsed.TotalSeconds:0.0}s";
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
        if (_ctx == null) { TtsButton.IsChecked = false; return; }

        _ttsActive = true;
        _ttsCts = new CancellationTokenSource();
        TtsButton.IsChecked = true;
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
            TtsButton.IsChecked = false;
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
        TtsButton.IsChecked = false;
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
            ToastShift.Y = 16;
        }
        FadeToast(1, null);
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void FadeToast(double to, Action? done)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease };
        if (done != null) anim.Completed += (_, _) => done();
        Toast.BeginAnimation(OpacityProperty, anim);
        ToastShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(to == 0 ? 16 : 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease });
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
                ShowChrome(grace: ChromeWakeGrace);
                if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.None)
                {
                    _chromePinned = !_chromePinned;
                    // 解除锁定后计时器不会自动接上（上一句 ShowChrome 时 pinned 还是 true），这里补排一次
                    if (_chromePinned) ShowChrome();
                    else if (!PointerInChromeTrigger()) ShowChrome(grace: ChromeWakeGrace);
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
                // 分级退出（规范 v2.2 §4.3）：确认框 → 二级面板 → 抽屉 → 书架
                if (ConfirmOverlay.Visibility == Visibility.Visible) { CloseConfirm(); e.Handled = true; break; }
                if (_subPanel != null) { CloseSub(); e.Handled = true; break; }
                if (_drawerOpen) { CloseDrawer(); e.Handled = true; break; }
                StopTts();
                OnBackToShelf(this, new RoutedEventArgs());
                e.Handled = true;
                break;
        }
    }
}
