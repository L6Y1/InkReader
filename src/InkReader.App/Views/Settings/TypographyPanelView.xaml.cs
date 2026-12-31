using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using InkReader.App.ViewModels.Settings;
using InkReader.Core.Settings;

namespace InkReader.App.Views.Settings;

/// <summary>
/// 排版二级面板：纸面预览与「正文 / 页面」页签切换；
/// 两个页签内容分别在 TypographyTextTab 与 TypographyPageTab。
/// </summary>
public partial class TypographyPanelView : UserControl
{
    private const string SampleBook = "长夜行舟";
    private const string SampleChapter = "第二十章 寒江独钓";
    private const int SamplePage = 10;
    private const int SamplePageCount = 42;
    private const string SampleProgress = "62%";

    private const string SampleP1 = "山雨欲来时，薄雾漫过渡口，把整条江都藏了起来。";
    private const string SampleP2 = "他抽着烟，没说话。";
    private const double PvScale = 0.2;

    private SettingsViewModel? _vm;
    private bool _hooked;
    private bool _renderQueued;

    // 转发子页签命名元素，保持 UiProbe.Typography.cs 既有访问契约
    internal UniformGrid IndentSeg => TypoTextPane.IndentSeg;
    internal RadioButton IndentUniform => TypoTextPane.IndentUniform;
    internal RadioButton IndentSource => TypoTextPane.IndentSource;
    internal TextBlock IndentHint => TypoTextPane.IndentHint;
    internal UniformGrid FootSeg => TypoPagePane.FootSeg;
    internal Grid HeadCustomRow => TypoPagePane.HeadCustomRow;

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
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            TypoTextPane.RefreshFontGrid();
            RenderPreview();
        }));
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Unhook();

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Unhook();
        if (IsLoaded) Hook();
    }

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
        if (e.PropertyName == nameof(SettingsViewModel.IsTypographyOpen) && _vm?.IsTypographyOpen == true)
        {
            if (TypoTabText is not null) TypoTabText.IsChecked = true;
            ApplyTab();
        }
        QueueRender();
    }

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

    private void OnTypoTabChecked(object sender, RoutedEventArgs e)
    {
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

        double bodyFont = _vm.FontSize * 0.68;
        PvBody.Padding = new Thickness(ml, Math.Round(typo.BodyMt * PvScale), mr, Math.Round(typo.BodyMb * PvScale));
        var family = new FontFamily(_vm.SelectedFont.Stack);
        var weight = FontWeight.FromOpenTypeWeight(Math.Clamp(typo.FontWeight, 1, 999));
        double lineHeight = bodyFont * _vm.LineSpacing;
        string indent = _vm.IndentMode == ParagraphIndentMode.UniformTwoChars ? "　　" : string.Empty;

        ApplyBodyText(PvBodyP1, PvBodyP2, family, weight, bodyFont, lineHeight);
        PvBodyP1.Text = indent + SampleP1;
        PvBodyP2.Text = indent + SampleP2;
        PvBodyP1.Margin = new Thickness(0, 0, 0, Math.Round(bodyFont * typo.ParaSpacing));
        PvBodyP2.Margin = new Thickness(0);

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

        PvFootSingle.Text = string.Join(" · ", new[]
        {
            running.IsFootPageAndProgress || running.IsFootPageOnly ? pagePart : string.Empty,
            running.IsFootPageAndProgress || running.IsFootProgressOnly ? progressPart : string.Empty,
        }.Where(s => s.Length > 0));
    }
}
