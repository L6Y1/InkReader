using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using InkReader.App.ViewModels.Settings;
using InkReader.Core.Settings;

namespace InkReader.App.Views.Settings;

/// <summary>
/// 排版二级面板的视图后置：只做视觉与布局（纸面预览、页签切换、字体网格列宽），
/// 不承载业务状态。纸面预览按规范 v3.0 的比例（左右边距 / 正文上下边距 0.2，页眉页脚字号 0.9）
/// 把当前排版缩到抽屉里的小纸面上，任何改动即时反映。
/// </summary>
public partial class TypographyPanelView : UserControl
{
    /// <summary>预览用的示例书页数据（与原型 phfContent 的假数据同口径，与真实书籍无关）。</summary>
    private const string SampleBook = "长夜行舟";
    private const string SampleChapter = "第二十章 寒江独钓";
    private const int SamplePage = 10;
    private const int SamplePageCount = 42;
    private const string SampleProgress = "62%";

    private const string SampleP1 = "山雨欲来时，薄雾漫过渡口，把整条江都藏了起来。";
    private const string SampleP2 = "他抽着烟，没说话。";

    /// <summary>左右边距 / 正文上下边距的缩放比（PV_SCALE）。</summary>
    private const double PvScale = 0.2;

    private const double FontGridGap = 6;

    private SettingsViewModel? _vm;
    private bool _hooked;

    public TypographyPanelView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Hook();
        ApplyTab();
        // 容器生成与首次布局完成后再分配字体网格列宽和绘制预览
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            UpdateFontGridWidths();
            RenderPreview();
        }));
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Unhook();

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Unhook();
        if (IsLoaded) Hook();
    }

    // ---- 数据监听 ----

    private void Hook()
    {
        if (_hooked) return;
        _vm = DataContext as SettingsViewModel;
        if (_vm is null) return;
        _hooked = true;
        _vm.PropertyChanged += OnSourceChanged;
        _vm.Typography.PropertyChanged += OnSourceChanged;
        _vm.Running.PropertyChanged += OnSourceChanged;
    }

    private void Unhook()
    {
        if (!_hooked || _vm is null) return;
        _hooked = false;
        _vm.PropertyChanged -= OnSourceChanged;
        _vm.Typography.PropertyChanged -= OnSourceChanged;
        _vm.Running.PropertyChanged -= OnSourceChanged;
    }

    private void OnSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 重新进入排版页时页签复位到「正文」（原型：默认落在正文，重新进入时复位）
        if (e.PropertyName == nameof(SettingsViewModel.IsTypographyOpen) && _vm?.IsTypographyOpen == true)
        {
            if (TypoTabText is not null) TypoTabText.IsChecked = true;
            ApplyTab();
        }
        QueueRender();
    }

    private bool _renderQueued;

    /// <summary>同一轮里多处属性同时变化时只重绘一次（预览只读当前值，合并无副作用）。</summary>
    private void QueueRender()
    {
        if (_renderQueued) return;
        _renderQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            _renderQueued = false;
            RenderPreview();
        }));
    }

    // ---- 页签与字体网格 ----

    private void OnTypoTabChecked(object sender, RoutedEventArgs e)
    {
        // XAML 初始化期间首个页签的 Checked 会先于后面的元素构造触发
        if (TypoTextPane is null || TypoPagePane is null) return;
        ApplyTab();
    }

    private void ApplyTab()
    {
        if (TypoTextPane is null || TypoPagePane is null) return;
        bool page = TypoTabPage.IsChecked == true;
        TypoTextPane.Visibility = page ? Visibility.Collapsed : Visibility.Visible;
        TypoPagePane.Visibility = page ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPanelSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        RenderPreview();
    }

    private void OnFontListSizeChanged(object sender, SizeChangedEventArgs e) => UpdateFontGridWidths();

    /// <summary>
    /// 正文字体两列网格（原型 .font-grid：1fr 1fr，gap 6）：宽度按容器宽分配；
    /// 条目数为奇数时最后一项通栏。
    /// </summary>
    private void UpdateFontGridWidths()
    {
        if (FontListPanel is null) return;
        double width = FontListPanel.ActualWidth;
        if (width <= 0) return;

        var buttons = new List<Button>();
        CollectFontButtons(FontListPanel, buttons);
        int count = buttons.Count;
        if (count == 0) return;

        double half = Math.Max(0, (width - FontGridGap) / 2);
        for (int i = 0; i < count; i++)
        {
            var button = buttons[i];
            bool lastOdd = count % 2 == 1 && i == count - 1;
            if (lastOdd)
            {
                button.Width = width;
                button.Margin = new Thickness(0, 0, 0, FontGridGap);
            }
            else
            {
                bool leftColumn = i % 2 == 0;
                button.Width = half;
                button.Margin = new Thickness(0, 0, leftColumn ? FontGridGap : 0, FontGridGap);
            }
        }
    }

    private static void CollectFontButtons(DependencyObject root, List<Button> result)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button { Name: "FontItemButton" } button)
                result.Add(button);
            else
                CollectFontButtons(child, result);
        }
    }

    // ---- 纸面预览 ----

    /// <summary>按原型 renderTypoPreview 的公式重绘纸面预览；面板隐藏（宽为 0）时跳过。</summary>
    private void RenderPreview()
    {
        if (!_hooked || _vm is null) return;
        if (PvHead is null || PvBody is null || PvFootBand is null) return;
        double width = TypoPreview.ActualWidth;
        if (width <= 0) return;

        var typo = _vm.Typography;
        var running = _vm.Running;
        var model = typo.Model;

        double ml = Math.Round(typo.BodyMl * PvScale);
        double mr = Math.Round(typo.BodyMr * PvScale);
        double hf = running.Model.FontSize * 0.9;

        // 页眉：显示开关关闭 = 整块（含分隔线）收起
        PvHeadBand.Visibility = running.IsHeadShown ? Visibility.Visible : Visibility.Collapsed;
        PvHead.Text = HeadText(running);
        PvHead.FontSize = hf;
        PvHead.Margin = new Thickness(ml, 0, mr, 0);
        PvHead.HorizontalAlignment = model.HeadAlign switch
        {
            HeadAlign.Center => HorizontalAlignment.Center,
            HeadAlign.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Left,
        };
        PvHeadBand.Margin = new Thickness(0, Math.Round(typo.HeadMt * 0.18), 0, 0);
        PvHeadGap.Height = Math.Max(2, Math.Round(typo.HeadMb * 0.25));
        PvHeadDiv.Visibility = typo.HeadDivider ? Visibility.Visible : Visibility.Collapsed;
        PvHeadDiv.Width = DividerWidth(width, typo.HeadLen, typo.HeadMl, typo.HeadMr);

        // 正文：字号 0.68 倍，内缩同页眉页脚；字体 / 字重 / 行距 / 段距 / 缩进即时反映
        double bodyFont = _vm.FontSize * 0.68;
        PvBody.Padding = new Thickness(ml, Math.Round(typo.BodyMt * PvScale), mr, Math.Round(typo.BodyMb * PvScale));
        var family = new FontFamily(_vm.SelectedFont.Stack);
        var weight = FontWeight.FromOpenTypeWeight(Math.Clamp(typo.FontWeight, 1, 999));
        double lineHeight = bodyFont * _vm.LineSpacing;
        // 统一 2 字缩进：预览按 2 个全角空格表现段首缩进；保持原文缩进：不额外添加空白
        string indent = _vm.IndentMode == ParagraphIndentMode.UniformTwoChars ? "　　" : string.Empty;

        ApplyBodyText(PvBodyP1, PvBodyP2, family, weight, bodyFont, lineHeight);
        PvBodyP1.Text = indent + SampleP1;
        PvBodyP2.Text = indent + SampleP2;
        PvBodyP1.Margin = new Thickness(0, 0, 0, Math.Round(bodyFont * typo.ParaSpacing));
        PvBodyP2.Margin = new Thickness(0);

        // 页脚：对齐四档（两侧分列 = 双列，其余单行）
        PvFootBand.Visibility = running.IsFootShown ? Visibility.Visible : Visibility.Collapsed;
        PvFootBand.Margin = new Thickness(ml, 0, mr, Math.Max(5, Math.Round(typo.FootMb * 0.16)));
        PvFootGap.Height = Math.Max(2, Math.Round(typo.FootMt * 0.25));
        PvFootDiv.Visibility = typo.FootDivider ? Visibility.Visible : Visibility.Collapsed;
        PvFootDiv.Width = DividerWidth(width, typo.FootLen, typo.FootMl, typo.FootMr);
        PvFootSingle.FontSize = hf;
        PvFootLeft.FontSize = hf;
        PvFootRight.FontSize = hf;
        RenderFootText(running, model.FootAlign);
    }

    private static void ApplyBodyText(TextBlock p1, TextBlock p2, FontFamily family, FontWeight weight,
        double fontSize, double lineHeight)
    {
        foreach (var block in new[] { p1, p2 })
        {
            block.FontFamily = family;
            block.FontWeight = weight;
            block.FontSize = fontSize;
            block.LineHeight = lineHeight;
            block.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        }
    }

    private static double DividerWidth(double width, double lenPercent, double ml, double mr)
    {
        double byLen = width * lenPercent / 100.0;
        double byGap = width - 2 * Math.Max(ml, mr) * PvScale;
        return Math.Max(0, Math.Min(byLen, byGap));
    }

    /// <summary>页眉示例文字：按记住的内容模式（含关闭显示期间）取章节名 / 书名·章节 / 自定义模板。</summary>
    private static string HeadText(RunningHeadSettings running)
    {
        if (running.IsHeadCustom)
            return Fill(running.HeadCustom);
        if (running.IsHeadBookChapter)
            return $"{SampleBook} · {SampleChapter}";
        return SampleChapter;
    }

    private static string Fill(string template)
        => RunningHeadFoot.FillPlaceholders(template, SampleBook, SampleChapter, SamplePage, SamplePageCount, SampleProgress);

    private void RenderFootText(RunningHeadSettings running, FootAlign align)
    {
        string pagePart = $"本章 {SamplePage} / {SamplePageCount} 页";
        string progressPart = $"全书 {SampleProgress}";

        bool split = align == FootAlign.Split;
        PvFootSplitHost.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        PvFootSingleHost.Visibility = split ? Visibility.Collapsed : Visibility.Visible;

        if (split)
        {
            PvFootLeft.Text = running.IsFootCustom
                ? string.Empty
                : string.Join(" ", new[]
                {
                    running.IsFootPageAndProgress || running.IsFootPageOnly ? pagePart : string.Empty,
                    running.IsFootPageAndProgress || running.IsFootProgressOnly ? progressPart : string.Empty,
                }.Where(s => s.Length > 0));
            PvFootRight.Text = string.Empty;
            return;
        }

        PvFootSingle.HorizontalAlignment = align switch
        {
            FootAlign.Center => HorizontalAlignment.Center,
            FootAlign.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Left,
        };
        if (running.IsFootCustom)
        {
            PvFootSingle.Text = Fill(running.FootCustom);
            return;
        }

        string single = string.Join(" · ", new[]
        {
            running.IsFootPageAndProgress || running.IsFootPageOnly ? pagePart : string.Empty,
            running.IsFootPageAndProgress || running.IsFootProgressOnly ? progressPart : string.Empty,
        }.Where(s => s.Length > 0));
        PvFootSingle.Text = single;
    }
}
