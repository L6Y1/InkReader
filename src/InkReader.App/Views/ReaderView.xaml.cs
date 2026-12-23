using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InkReader.App.Controls;
using InkReader.App.Text;
using InkReader.App.ViewModels;
using PathShape = System.Windows.Shapes.Path;

namespace InkReader.App.Views;

/// <summary>
/// 阅读页视图。阅读位置、目录、书签和朗读都在 <see cref="ReaderViewModel"/> 里，
/// 这里只负责纯视觉的部分：
/// 工具栏和底栏的显隐与锁定、翻页和回退提示的动画、进度条的拖动与点击定位、
/// 页眉页脚和分隔线随窗口变化的布局、把当前页交给版心控件绘制。
/// 约束：只读写视图模型的属性、调用视图模型的命令，不引用数据层的类型。
/// </summary>
public partial class ReaderView : UserControl
{
    /// <summary>T 键：锁定或解除锁定工具栏。锁定状态只属于本视图，所以命令定义在这里。</summary>
    public static readonly RoutedUICommand ToggleChromeLockCommand =
        new("锁定工具栏", "ToggleChromeLock", typeof(ReaderView));

    static ReaderView()
    {
        CommandManager.RegisterClassCommandBinding(typeof(ReaderView),
            new CommandBinding(ToggleChromeLockCommand, OnToggleChromeLockExecuted));
    }

    // ---- chrome 显隐：指针位置驱动 + 点击区锁定 ----
    private readonly DispatcherTimer _chromeHideDelay;
    private bool _chromePinned;   // 点击区或 T 键锁定：指针移开不收起，只能再次点击 / 再按 T 收起
    private bool _chromeVisible;

    /// <summary>指针离开唤出范围后延迟多久收起（留一点容错，斜穿角落时不闪断）。</summary>
    private static readonly TimeSpan ChromeHideDelay = TimeSpan.FromMilliseconds(320);

    /// <summary>非指针路径（键盘、开书、关抽屉）唤出后的停留时长，避免刚出现就消失。</summary>
    internal static readonly TimeSpan ChromeWakeGrace = TimeSpan.FromMilliseconds(2400);

    // 唤出范围 = 顶/底贴边整宽带（甩到窗口边缘最省力）+ 胶囊包围盒外扩一圈容错
    private const double ChromeEdgeBand = 10;
    private const double ChromeHullPadX = 24;
    private const double ChromeHullPadY = 12;

    // 底栏进度条宽度 = 版面可用宽 × 该比例（随窗口大小走，不随文字长短走）
    internal const double BottomProgressRatio = 0.48;
    internal const double BottomProgressMin = 160;    // 再窄就没法拖了
    internal const double BottomProgressMax = 500;    // 版心 40em ≈ 808px，滑块别越过它太远
    internal const double BottomSlotWidth = 120;      // 页码定宽槽（XAML 同值）：胶囊长度不随页码呼吸

    // ---- 回退提示（规范 v2.2 §3.5 跳转回退） ----
    private readonly DispatcherTimer _jumpBackTimer;

    // ---- 选中文字（规范 v2.5 §3.10）：拖选后右键「从这里开始听」 ----

    /// <summary>超过这个位移才算拖选：轻点、手抖仍然是九宫格翻页。</summary>
    internal const double SelectionDragThreshold = 4;

    private bool _selecting;          // 左键按在正文上，可能进入拖选
    private bool _selectionExtended;  // 本次拖动真的拉出了选区
    private bool _suppressTap;        // 本次点击是拖选 / 作者话折叠条轻点，不执行九宫格动作
    private int _selectionAnchor;     // 起点字符下标（页内源坐标）
    private Point _selectionOrigin;   // 起点（PageView 坐标）
    private bool _speakSelectionShown;

    // 作者话折叠条：按下时记下序号，抬起仍是轻点才切换展开（拖出阈值即作废）
    private int _pendingNote = -1;
    private Point _noteOrigin;

    private ReaderViewModel? _vm;

    public ReaderView()
    {
        InitializeComponent();

        _chromeHideDelay = new DispatcherTimer { Interval = ChromeHideDelay };
        _chromeHideDelay.Tick += (_, _) => { _chromeHideDelay.Stop(); HideChrome(); };

        // 回退提示 8s 自动消失（规范 v2.2：8 秒未操作自动消失）
        _jumpBackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _jumpBackTimer.Tick += (_, _) => _vm?.HideJumpBackCommand.Execute(null);

        // 进度条拖动起止：拖动中页码槽只预览「目标 x%」，松手才真正跳页。
        // 用 Thumb 事件而非 PreviewMouseUp：键盘微调不误触提交，与「普通翻页即消」不冲突。
        ProgressSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnProgressDragStarted));
        ProgressSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnProgressDragCommitted));
        // 点击定位挂在底栏胶囊上而不是滑块上：热区 = 整条胶囊（含细轨上下留白），
        // 不必精确点中 4px 轨道；点在圆头 thumb 上则放行给原生拖动。
        // 必须挂 Preview 且挂在 Slider 的祖先上——Slider 自己开着 IsMoveToPointEnabled 时，
        // 它的类处理器会在预览阶段改值并 e.Handled = true，挂在 Slider 上的实例处理器收不到（pitfalls 23）。
        ChromeBottom.PreviewMouseLeftButtonDown += OnBottomBarClicked;

        DataContextChanged += (_, _) => Attach(DataContext as ReaderViewModel);
        Page.SizeChanged += (_, _) =>
        {
            _ = PushSpecAsync();    // 版心高度变了，页数要重算
            UpdateRunningBands();   // 版心宽度变了，页眉页脚发丝线要跟着等宽
        };
        ReaderPanel.SizeChanged += (_, _) =>
        {
            UpdateBottomBarMetrics();
            UpdateRunningBands();   // 窗口宽变了：页眉页脚文字宽 + 分隔线长度都要重算（窗口基准）
        };
        MouseMove += OnRootMouseMove;
        MouseLeave += OnRootMouseLeave;

        // 选中文字：九宫格热区盖在正文上，所以拖选必须从热区这一层接进来
        // （正文控件收不到鼠标）。左键拖 = 选区，轻点 = 原来的翻页；
        // 右键落在选区里 = 浮出「从这里开始听」。
        TapZoneGrid.PreviewMouseLeftButtonDown += OnPageMouseDown;
        TapZoneGrid.PreviewMouseMove += OnPageMouseMove;
        TapZoneGrid.PreviewMouseLeftButtonUp += OnPageMouseUp;
        TapZoneGrid.PreviewMouseRightButtonDown += OnPageRightButtonDown;
    }

    /// <summary>探针读取：工具栏此刻是否可见。</summary>
    internal bool ChromeVisible => _chromeVisible;

    /// <summary>探针读取：工具栏是否处于锁定状态。</summary>
    internal bool ChromePinned => _chromePinned;

    /// <summary>探针写入：测量和截图期间锁定或解除锁定工具栏。</summary>
    internal void PinChrome(bool pinned) => _chromePinned = pinned;

    /// <summary>把键盘焦点放到阅读区，翻页快捷键从这里开始生效。</summary>
    internal void FocusReader()
    {
        Focus();
        Keyboard.Focus(this);
    }

    // ---- 视图模型 ----

    private void Attach(ReaderViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnReaderPropertyChanged;
            _vm.Settings.Typography.PropertyChanged -= OnSettingsPropertyChanged;
            _vm.Settings.Running.PropertyChanged -= OnSettingsPropertyChanged;
            _vm.Settings.TapZones.MapChanged -= OnTapZoneMapChanged;
            _vm.Settings.TypesettingChanged -= OnTypesettingChanged;
        }

        _vm = vm;
        if (vm is null) return;

        vm.PropertyChanged += OnReaderPropertyChanged;
        vm.Settings.Typography.PropertyChanged += OnSettingsPropertyChanged;
        vm.Settings.Running.PropertyChanged += OnSettingsPropertyChanged;
        vm.Settings.TapZones.MapChanged += OnTapZoneMapChanged;
        vm.Settings.TypesettingChanged += OnTypesettingChanged;

        ApplySettingsToPage();
        BuildTapZones();
    }

    private void OnReaderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ReaderViewModel.IsBookOpen):
                if (_vm?.IsBookOpen == true)
                {
                    // 阅读器刚从 Collapsed 转为可见时 PageView 尚无实际高度，
                    // 必须先完成一次布局，否则分页器会按 1px 高度切页（每页一行）。
                    UpdateLayout();
                    FocusReader();
                    _chromePinned = false;
                    _ = PushSpecAsync();
                    ShowChrome(ChromeWakeGrace);
                }
                break;
            case nameof(ReaderViewModel.CurrentPage):
                RenderPage();
                break;
            case nameof(ReaderViewModel.ProgressPercent):
                if (_vm is { IsDraggingProgress: false })
                    ProgressSlider.Value = _vm.ProgressPercent;
                break;
            case nameof(ReaderViewModel.JumpBackVisible):
                if (_vm?.JumpBackVisible == true) ShowJumpBackCore();
                else HideJumpBackCore();
                break;
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => ApplySettingsAndRepaginate();

    private void OnTypesettingChanged(object? sender, EventArgs e)
        => ApplySettingsAndRepaginate();

    private void OnTapZoneMapChanged(object? sender, EventArgs e)
        => BuildTapZones();

    private void ApplySettingsAndRepaginate()
    {
        ApplySettingsToPage();
        _ = PushSpecAsync();
    }

    /// <summary>把设置首页和排版面板里的各项落到版心控件。</summary>
    private void ApplySettingsToPage()
    {
        if (_vm is null) return;
        var settings = _vm.Settings;
        var typo = settings.Typography.Model;

        Page.FontSize = settings.FontSize;
        Page.LineSpacing = settings.LineSpacing;
        Page.ParagraphIndentMode = settings.IndentMode;
        Page.FontFamily = new FontFamily(settings.SelectedFont.Stack);
        Page.LetterSpacingEms = typo.LetterSpacing;
        Page.ParagraphGapEms = typo.ParaSpacing;
        Page.FontWeight = typo.FontWeight switch
        {
            300 => FontWeights.Light,
            500 => FontWeights.Medium,
            600 => FontWeights.SemiBold,
            _ => FontWeights.Normal,
        };
        Page.PagePadding = new Thickness(typo.BodyMl, typo.BodyMt, typo.BodyMr, typo.BodyMb);

        ApplyRunningLayout();
    }

    /// <summary>页眉页脚：字号、显隐、对齐、四个几何边距和分隔线显隐。</summary>
    private void ApplyRunningLayout()
    {
        if (_vm is null) return;
        var typo = _vm.Settings.Typography.Model;
        var running = _vm.Settings.Running.Model;

        RunningHeadText.FontSize = running.FontSize;
        RunningFootLeft.FontSize = running.FontSize;
        RunningFootRight.FontSize = running.FontSize;
        RunningFootSingle.FontSize = running.FontSize;

        // 隐藏即整块收起（连分隔线一起）：正文上下边界随之外移，行数变多 —— 这是几何边距的必然结果
        HeadHost.Visibility = running.HeadVisible ? Visibility.Visible : Visibility.Collapsed;
        FootHost.Visibility = running.FootVisible ? Visibility.Visible : Visibility.Collapsed;

        // 对齐：页眉三档；页脚四档（两侧分列 = 双列布局，其余由单行承接）
        RunningHeadText.HorizontalAlignment = typo.HeadAlign switch
        {
            Core.Settings.HeadAlign.Center => HorizontalAlignment.Center,
            Core.Settings.HeadAlign.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Left,
        };
        bool split = typo.FootAlign == Core.Settings.FootAlign.Split;
        RunningFootLeft.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        RunningFootRight.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        RunningFootSingle.Visibility = split ? Visibility.Collapsed : Visibility.Visible;
        RunningFootSingle.HorizontalAlignment = typo.FootAlign switch
        {
            Core.Settings.FootAlign.Center => HorizontalAlignment.Center,
            Core.Settings.FootAlign.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Left,
        };

        // 四个边距：上/下用 Margin，中间那道间隔用固定高的空行 —— 线隐藏时间隔照样生效，
        // 于是「文字→分隔线」与「文字→正文」自动是同一个量（规范 v2.2 §4.3）。
        HeadTextRow.Margin = new Thickness(0, typo.HeadMt, 0, 0);
        HeadGap.Height = typo.HeadMb;
        FootGap.Height = typo.FootMt;
        FootTextRow.Margin = new Thickness(0, 0, 0, typo.FootMb);

        // 分隔线：上下各自独立显隐；长度按窗口宽算、恒居中（见 UpdateDividerGeometry）
        HeadDivider.Visibility = typo.HeadDivider ? Visibility.Visible : Visibility.Collapsed;
        FootDivider.Visibility = typo.FootDivider ? Visibility.Visible : Visibility.Collapsed;

        UpdateRunningBands();
        // 块高变化会改正文区高度 → Page.SizeChanged 里 PushSpecAsync 负责重排
    }

    // ---- 分页参数 ----

    /// <summary>
    /// 按版心的实际尺寸和当前排版生成分页参数，交给视图模型重新分页。
    /// 参数没有变化时视图模型不做任何事；分页后停留在原来的阅读位置。
    /// </summary>
    private async Task PushSpecAsync()
    {
        if (_vm is null || !_vm.IsBookOpen) return;

        // 兜底：窗口未完成布局时强制测量一次
        if (Page.ActualHeight < Page.PagePadding.Top + Page.PagePadding.Bottom + 40)
            Page.UpdateLayout();

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        // 首页为章标题预留空间：标题行高 + 1.6em 留白，与 PageView.OnRender 同口径
        var displayTypeface = new Typeface(Page.DisplayFontFamily,
            FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        double firstPageReserve =
            TextLayoutEngine.SampleLineHeight(displayTypeface, Page.FontSize * 1.25, dpi)
            + Page.FontSize * 1.6;

        var spec = new PagerSpec(
            Math.Max(1, Page.ContentWidth),
            Math.Max(1, Page.ActualHeight - Page.PagePadding.Top - Page.PagePadding.Bottom),
            dpi,
            _vm.Settings.SelectedFont.Stack,
            Page.FontSize,
            Page.LineSpacing,
            Page.ParagraphIndentMode,
            Page.FontWeight.ToOpenTypeWeight(),
            Page.FontSize * Page.ParagraphGapEms,
            Page.FontSize * Page.LetterSpacingEms,
            firstPageReserve);

        await _vm.SetPagerSpecAsync(spec);
    }

    // ---- 页眉页脚与分隔线的布局 ----

    /// <summary>
    /// 页眉/页脚文字拉成版心宽（对齐基准与正文一致）；分隔线走窗口基准的独立长度模型，
    /// 二者不是同一个量：正文撞上 72em 上限后线仍按窗口宽算，这是「线按窗口、正文按边距」的必然结果。
    /// </summary>
    private void UpdateRunningBands()
    {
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
        if (_vm is null) return;
        var typo = _vm.Settings.Typography.Model;
        double w = ReaderPanel.ActualWidth;
        if (w <= 1) return;   // 尚未布局，等 SizeChanged 再同步
        HeadDivider.Width = Core.Settings.Typography.DividerLength(w, typo.HeadLen, typo.HeadMl, typo.HeadMr);
        FootDivider.Width = Core.Settings.Typography.DividerLength(w, typo.FootLen, typo.FootMl, typo.FootMr);
    }

    // ---- 点击区（九宫格动作映射：左列上一页 / 右列下一页 / 正中开合边栏，可自定义） ----

    /// <summary>
    /// 阅读页九宫格热区：3 行 × 3 列等分版心，索引 = 行 * 3 + 列。
    /// 上一页/下一页格额外带悬停浮出的圆形箭头（沿用 v2 原型的观感）。
    /// </summary>
    private void BuildTapZones()
    {
        if (_vm is null) return;
        var map = _vm.Settings.TapZones.Map;

        TapZoneGrid.RowDefinitions.Clear();
        TapZoneGrid.ColumnDefinitions.Clear();
        for (int c = 0; c < Core.Settings.TapZoneMap.Columns; c++)
            TapZoneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < Core.Settings.TapZoneMap.Rows; r++)
            TapZoneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        TapZoneGrid.Children.Clear();
        for (int i = 0; i < Core.Settings.TapZoneMap.CellCount; i++)
        {
            var cell = new Grid
            {
                Background = Brushes.Transparent,   // 透明底也要参与命中测试
                Tag = i,
                // 九个格子统一 Hand：翻页热区原本就覆盖整页宽度，保持一致的指针观感
                Cursor = Cursors.Hand,
            };
            Grid.SetRow(cell, i / Core.Settings.TapZoneMap.Columns);
            Grid.SetColumn(cell, i % Core.Settings.TapZoneMap.Columns);

            Core.Settings.TapAction action = map[i];
            if (action is Core.Settings.TapAction.PrevPage or Core.Settings.TapAction.NextPage)
                cell.Children.Add(CreatePageHint(action == Core.Settings.TapAction.PrevPage));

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
            Binding = new System.Windows.Data.Binding("IsMouseOver")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Grid), 1),
            },
        };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.95d));
        style.Triggers.Add(hover);
        hint.Style = style;
        return hint;
    }

    private void OnTapZoneUp(object sender, MouseButtonEventArgs e)
    {
        if (_suppressTap)
        {
            _suppressTap = false;   // 本次点击是拖选，不翻页
            return;
        }
        if (sender is not Grid { Tag: int index }) return;
        _ = TapZoneAsync(index);
    }

    /// <summary>点击阅读页九宫格：按该格映射执行动作。</summary>
    internal async Task TapZoneAsync(int index)
    {
        if (_vm is null) return;
        // 抽屉展开时内容区一律收起抽屉（Scrim 会先吃掉点击，这里再兜一层）
        if (!IsVisible || Window.GetWindow(this)?.DataContext is ShellViewModel { IsDrawerOpen: true } || !_vm.IsBookOpen)
            return;

        switch (_vm.Settings.TapZones.Map[index])
        {
            // 翻页不碰边栏状态：点击区唤出的边栏只能靠再次点击中心格收起。
            // 旧实现在这里 HideChrome(force) 顺手把 _chromePinned 清掉，「锁定」变成一次性。
            case Core.Settings.TapAction.PrevPage:
                await _vm.PrevPageCommand.ExecuteAsync(null);
                break;
            case Core.Settings.TapAction.NextPage:
                await _vm.NextPageCommand.ExecuteAsync(null);
                break;
            case Core.Settings.TapAction.ToggleChrome:
                ToggleChromeByTap();
                break;
            case Core.Settings.TapAction.AddBookmark:
                await _vm.AddBookmarkCommand.ExecuteAsync(null);
                break;
        }
    }

    // ---- 选中文字与「从这里开始听」（规范 v2.5 §3.10） ----

    private void OnPageMouseDown(object sender, MouseButtonEventArgs e)
    {
        _selecting = false;
        _selectionExtended = false;
        _suppressTap = false;
        _pendingNote = -1;
        HideSpeakSelection();

        if (_vm is not { IsBookOpen: true } || Page.PageLines is not { Count: > 0 }) return;

        Point point = e.GetPosition(Page);

        // 作者话折叠条 / 展开标题条：按下只记序号，抬起仍是轻点才切换展开；不进入拖选、不翻页
        if (Page.TryHitNote(point, out int note))
        {
            Page.ClearSelection();
            _pendingNote = note;
            _noteOrigin = point;
            return;
        }

        if (!Page.TryHitText(point, out int index))
        {
            Page.ClearSelection();   // 点在正文外：按普通点击处理，顺手清掉选中
            return;
        }

        Page.ClearSelection();
        _selecting = true;
        _selectionAnchor = index;
        _selectionOrigin = point;
    }

    private void OnPageMouseMove(object sender, MouseEventArgs e)
    {
        if (_pendingNote >= 0)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _pendingNote = -1;
            }
            else
            {
                Point p = e.GetPosition(Page);
                if (Math.Abs(p.X - _noteOrigin.X) >= SelectionDragThreshold ||
                    Math.Abs(p.Y - _noteOrigin.Y) >= SelectionDragThreshold)
                    _pendingNote = -1;   // 从折叠条上拖走：不算轻点
            }
            return;
        }
        if (!_selecting || e.LeftButton != MouseButtonState.Pressed) return;

        Point point = e.GetPosition(Page);
        if (!_selectionExtended)
        {
            double dx = Math.Abs(point.X - _selectionOrigin.X);
            double dy = Math.Abs(point.Y - _selectionOrigin.Y);
            if (dx < SelectionDragThreshold && dy < SelectionDragThreshold) return;   // 还是「轻点」
        }
        if (!Page.TryHitText(point, out int index)) return;

        _selectionExtended = true;
        int start = Math.Min(index, _selectionAnchor);
        int end = Math.Max(index, _selectionAnchor);
        if (end > start) Page.SetSelection(start, end - start);
        else Page.ClearSelection();
        HideSpeakSelection();
    }

    private void OnPageMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_pendingNote >= 0)
        {
            int note = _pendingNote;
            _pendingNote = -1;
            _suppressTap = true;   // 折叠条轻点已由这里处理，九宫格不再响应
            _ = ToggleNoteSafeAsync(note);
            return;
        }
        if (!_selecting) return;
        _selecting = false;

        if (_selectionExtended) _suppressTap = true;   // 这次是拖选，别当成翻页
        else Page.ClearSelection();
    }

    /// <summary>切换作者话展开 / 收起（异常写崩溃日志，不让 UI 事件线程中断）。</summary>
    private async Task ToggleNoteSafeAsync(int note)
    {
        try
        {
            if (_vm is not null) await _vm.Session.ToggleNoteAsync(note);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("Cleanup", ex);
        }
    }

    /// <summary>右键：落在选区里才浮出操作按钮；落在选区外等于「取消选中」。</summary>
    private void OnPageRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm is not { IsBookOpen: true } || !Page.HasSelection) return;

        bool inside = Page.TryHitText(e.GetPosition(Page), out int index) && Page.IsInSelection(index);
        if (!inside)
        {
            Page.ClearSelection();
            HideSpeakSelection();
            return;
        }

        ShowSpeakSelection();
        e.Handled = true;
    }

    /// <summary>浮出「从这里开始听」：贴在选区包围盒上方，上方放不下（或压顶栏）就落到下方。</summary>
    private void ShowSpeakSelection()
    {
        SpeakSelectionButton.Visibility = Visibility.Visible;
        SpeakSelectionButton.UpdateLayout();

        Rect bounds = Page.SelectionBounds;
        if (bounds.IsEmpty) { HideSpeakSelection(); return; }

        Point topLeft = Page.TranslatePoint(bounds.TopLeft, ReaderPanel);
        Point bottomLeft = Page.TranslatePoint(bounds.BottomLeft, ReaderPanel);

        double w = SpeakSelectionButton.ActualWidth > 0 ? SpeakSelectionButton.ActualWidth : 172;
        double h = SpeakSelectionButton.ActualHeight > 0 ? SpeakSelectionButton.ActualHeight : 34;
        double x = Math.Clamp(topLeft.X, 6, Math.Max(6, ReaderPanel.ActualWidth - w - 6));
        // 上方要放得下「不出窗口 + 不压顶栏胶囊」：顶栏贴顶悬浮，按钮浮在它上面会糊成一条
        const double ChromeBand = 70;
        double y = topLeft.Y - h - 8;
        if (y < ChromeBand) y = Math.Min(bottomLeft.Y + 8, Math.Max(6, ReaderPanel.ActualHeight - h - 6));
        SpeakSelectionButton.Margin = new Thickness(x, y, 0, 0);

        SpeakSelectionShift.Y = 6;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        SpeakSelectionButton.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        SpeakSelectionShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        _speakSelectionShown = true;
    }

    private void HideSpeakSelection()
    {
        if (!_speakSelectionShown) return;
        _speakSelectionShown = false;
        SpeakSelectionButton.Visibility = Visibility.Collapsed;
        SpeakSelectionButton.BeginAnimation(OpacityProperty, null);
        SpeakSelectionButton.Opacity = 0;
        SpeakSelectionShift.BeginAnimation(TranslateTransform.YProperty, null);
        SpeakSelectionShift.Y = 6;
    }

    private void OnSpeakSelectionClick(object sender, RoutedEventArgs e) => _ = SpeakSelectionAsync();

    /// <summary>点「从这里开始听」：选区起点换算成全局偏移，交给视图模型从那里开始读。</summary>
    internal async Task SpeakSelectionAsync()
    {
        if (_vm is null || !Page.HasSelection)
        {
            HideSpeakSelection();
            return;
        }

        long start = _vm.Session.CurrentPageRawOffset(Page.SelectionStart);
        HideSpeakSelection();
        Page.ClearSelection();
        await _vm.StartSpeechFromAsync(start);
    }

    /// <summary>探针：选区与按钮的状态（真实点击路径之外只读这几项）。</summary>
    internal bool SpeakSelectionShown => _speakSelectionShown;

    /// <summary>探针：按真实右键路径等价的入口浮出按钮（选区已由探针设好）。</summary>
    internal void ShowSpeakSelectionForProbe() => ShowSpeakSelection();

    // ---- 当前页 ----

    private void RenderPage()
    {
        var page = _vm?.CurrentPage;
        if (page is null) return;

        // 翻页即丢掉选中与「从这里开始听」：选区坐标是页内的，跨页没有意义
        Page.ClearSelection();
        HideSpeakSelection();

        Page.PageText = page.Slice.Text;
        Page.PageStartsMidParagraph = page.Slice.StartsMidParagraph;
        Page.PageLines = WpfChapterPager.Layout(page.Slice);
        Page.HeaderText = _vm!.HeaderText;
        Page.HighlightStart = page.HighlightStart;
        Page.HighlightLength = page.HighlightLength;

        if (_vm.IsDraggingProgress is false)
            ProgressSlider.Value = page.Percent;
        UpdateRunningBands();
        PlayPageFlip();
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

    // ---- 底栏进度条：拖动预览 → 松手跳页 → 回退提示（规范 v2.2 §3.5 跳转回退） ----

    /// <summary>拖动开始：视图模型记录拖动前位置（回退目标），进入预览态。</summary>
    private void OnProgressDragStarted(object sender, DragStartedEventArgs e)
        => _vm?.BeginSeekCommand.Execute(null);

    /// <summary>拖动过程中：页码槽只预览目标百分比，不真正翻页。</summary>
    private void OnProgressValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_vm is { IsDraggingProgress: true })
            _vm.PreviewSeek(e.NewValue);
    }

    /// <summary>松手：按全书百分比跳转；目标页 ≠ 拖动前页时浮出回退提示。</summary>
    private void OnProgressDragCommitted(object sender, DragCompletedEventArgs e)
        => _ = CommitDragAsync();

    private async Task CommitDragAsync()
    {
        if (_vm is null) return;
        await _vm.CommitSeekCommand.ExecuteAsync(ProgressSlider.Value);
        ShowChrome(ChromeWakeGrace);   // 松手后让底栏停留片刻，便于确认落点
    }

    /// <summary>
    /// 底栏点击定位：点胶囊里进度条那一段的任意位置都跳到该处百分比，落点逻辑与拖动松手
    /// 完全一致（同一条 <see cref="SeekAtBarPointAsync"/>）。按在圆头 thumb 上则放行，
    /// 交给原生拖动；点在页码槽 / 左内边距（进度条横向范围之外）不接管。
    /// </summary>
    private void OnBottomBarClicked(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || _vm.IsDraggingProgress) return;
        if (IsInsideThumb(e.OriginalSource as DependencyObject)) return;
        if (ProgressSlider.Template.FindName("PART_Track", ProgressSlider) is not Track track) return;

        Point pt = e.GetPosition(track);
        if (pt.X < 0 || pt.X > track.ActualWidth) return;

        e.Handled = true;   // 拦下 Track 里 RepeatButton 的 LargeChange 命令，统一走下面的定位
        _ = SeekAtBarPointAsync(pt);
    }

    /// <summary>按「进度条内的一点」定位：点击处理器与探针共用这条入口。</summary>
    internal async Task SeekAtBarPointAsync(Point pointInTrack)
    {
        if (_vm is null) return;
        double pct = PercentAtPoint(pointInTrack);
        ProgressSlider.Value = pct;   // 滑块先跟到点位（此时不在拖动，不触发「目标 x%」预览）
        await _vm.SeekToPercentCommand.ExecuteAsync(pct);
        ShowChrome(ChromeWakeGrace);
    }

    /// <summary>把轨道内的一个点换算成百分比（含 thumb 半宽的端点校正），点击定位的唯一换算入口。</summary>
    internal double PercentAtPoint(Point pointInTrack)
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

    // ---- 回退提示 ----

    private void ShowJumpBackCore()
    {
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

    private void HideJumpBackCore()
    {
        if (JumpBack.Visibility != Visibility.Visible) return;
        _jumpBackTimer.Stop();
        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        anim.Completed += (_, _) =>
        {
            if (JumpBack.Opacity == 0) JumpBack.Visibility = Visibility.Collapsed;
        };
        JumpBack.BeginAnimation(OpacityProperty, anim);
    }

    // ---- chrome 显隐（§3.5）：指针进唤出范围就露出、离开就收起；点击区唤出的则锁定 ----

    private void OnRootMouseMove(object sender, MouseEventArgs e)
    {
        if (!IsVisible) return;

        if (InChromeTrigger(e.GetPosition(ReaderPanel)))
        {
            _chromeHideDelay.Stop();
            ShowChrome();
        }
        else if (_chromeVisible && !_chromePinned && !IsDrawerOpen
                 && Mouse.LeftButton != MouseButtonState.Pressed)
        {
            // 按住左键途中不排收起：拖进度条时指针必然离开底栏包围盒，
            // 否则一拖就把正在操作的滑块连同整条底栏收掉了
            _chromeHideDelay.Interval = ChromeHideDelay;
            _chromeHideDelay.Start();
        }
    }

    private bool IsDrawerOpen => Window.GetWindow(this)?.DataContext is ShellViewModel { IsDrawerOpen: true };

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
        if (!IsVisible || _chromePinned || IsDrawerOpen) return;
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
    internal bool InChromeTrigger(Point p)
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
        if (!IsVisible || !ReaderPanel.IsMouseOver) return false;
        return InChromeTrigger(Mouse.GetPosition(ReaderPanel));
    }

    /// <summary>
    /// 显示上下边栏。<paramref name="grace"/> 是指针不在唤出范围内时的停留时长：
    /// 键盘、开书等非指针路径给长一些，指针路径走 <see cref="ChromeHideDelay"/>。
    /// </summary>
    internal void ShowChrome(TimeSpan? grace = null)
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
        if (_chromePinned || IsDrawerOpen || PointerInChromeTrigger()) return;

        _chromeHideDelay.Interval = grace ?? ChromeHideDelay;
        _chromeHideDelay.Start();
    }

    internal void HideChrome(bool force = false)
    {
        _chromeHideDelay.Stop();
        if (!force && (_chromePinned || IsDrawerOpen)) return;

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
    internal void ToggleChromeByTap()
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

    private static void OnToggleChromeLockExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (sender is not ReaderView view) return;
        view._chromePinned = !view._chromePinned;
        // 解除锁定后计时器不会自动接上（上一句 ShowChrome 时 pinned 还是 true），这里补排一次
        if (view._chromePinned) view.ShowChrome();
        else if (!view.PointerInChromeTrigger()) view.ShowChrome(ChromeWakeGrace);
        if (Window.GetWindow(view)?.DataContext is ShellViewModel shell)
            shell.ShowToast(view._chromePinned ? "工具栏已锁定" : "工具栏恢复自动隐藏");
        e.Handled = true;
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
}
