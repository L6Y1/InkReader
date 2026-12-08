using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using InkReader.App.Text;

namespace InkReader.App.Controls;

/// <summary>
/// 单行自绘文本：支持字距（letter-spacing）与超长省略号。
/// WPF 的 TextBlock 没有 letter-spacing，而页眉页脚规范要求 +0.5px 字距（UI 规范 v2 §3.7），
/// 因此这里用 FormattedText 逐字绘制：每字宽度 + 字距，超出可用宽度时尾部截断为「…」。
/// </summary>
public sealed class SpacedTextBlock : Control
{
    private const string Ellipsis = "…";

    static SpacedTextBlock()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(SpacedTextBlock),
            new FrameworkPropertyMetadata(typeof(SpacedTextBlock)));

        ForegroundProperty.OverrideMetadata(typeof(SpacedTextBlock),
            new FrameworkPropertyMetadata(Brushes.Black,
                FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));
        FontSizeProperty.OverrideMetadata(typeof(SpacedTextBlock),
            new FrameworkPropertyMetadata(11d,
                FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));
        FontFamilyProperty.OverrideMetadata(typeof(SpacedTextBlock),
            new FrameworkPropertyMetadata(new FontFamily("Microsoft YaHei UI, PingFang SC"),
                FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));
    }

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(SpacedTextBlock),
        new FrameworkPropertyMetadata(string.Empty,
            FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>字距（DPI 无关单位）：相邻两字之间额外插入的宽度，规范要求 0.5px。</summary>
    public static readonly DependencyProperty LetterSpacingProperty = DependencyProperty.Register(
        nameof(LetterSpacing), typeof(double), typeof(SpacedTextBlock),
        new FrameworkPropertyMetadata(0.5d,
            FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double LetterSpacing
    {
        get => (double)GetValue(LetterSpacingProperty);
        set => SetValue(LetterSpacingProperty, value);
    }

    /// <summary>诊断用：当前实际绘制的文本（截断后）与自然宽度。</summary>
    internal (string Shown, double NaturalWidth, bool Trimmed)? DebugMetrics { get; private set; }

    /// <summary>
    /// 父级在 Measure 阶段给的可用宽度。这是「真实约束」，渲染时必须用它判断是否截断：
    /// ActualWidth 会被布局系统取整到设备像素，自然宽度只要比它大零点几像素就会被误判为超宽，
    /// 把本来放得下的文本截成省略号（曾导致页脚「全书 0%」被截成「全书 0…」）。
    /// </summary>
    private double _availWidth = double.PositiveInfinity;

    protected override Size MeasureOverride(Size availableSize)
    {
        string text = Text ?? string.Empty;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = CreateTypeface();
        double natural = MeasureSpaced(text, typeface, dpi);
        double height = TextLayoutEngine.SampleLineHeight(typeface, FontSize, dpi);

        _availWidth = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : availableSize.Width;
        return new Size(Math.Min(natural, Math.Max(0, _availWidth)), height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        string text = Text ?? string.Empty;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = CreateTypeface();
        double natural = MeasureSpaced(text, typeface, dpi);

        if (text.Length == 0)
        {
            DebugMetrics = (string.Empty, 0, false);
            return;
        }

        // 用 Measure 阶段父级给的可用宽度判断截断（见 _availWidth 注释），不用 ActualWidth。
        double avail = double.IsInfinity(_availWidth) ? natural : _availWidth;
        string shown = natural <= avail + 0.01 ? text : TrimToFit(text, avail, typeface, dpi);
        DebugMetrics = (shown, natural, !ReferenceEquals(shown, text) && shown != text);

        var brush = Foreground ?? Brushes.Black;
        double x = 0;
        for (int i = 0; i < shown.Length; i++)
        {
            string ch = shown[i].ToString();
            var ft = TextLayoutEngine.Create(ch, typeface, FontSize, dpi, brush);
            dc.DrawText(ft, new Point(x, 0));
            x += TextLayoutEngine.Measure(ch, typeface, FontSize, dpi) + LetterSpacing;
        }
    }

    private Typeface CreateTypeface()
        => new(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    /// <summary>整串宽度 = 各字宽度之和 + 字距 × (字数 − 1)。</summary>
    private double MeasureSpaced(string text, Typeface typeface, double dpi)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        double sum = 0;
        foreach (char c in text)
            sum += TextLayoutEngine.Measure(c.ToString(), typeface, FontSize, dpi);
        return sum + LetterSpacing * (text.Length - 1);
    }

    /// <summary>二分找出能放进 <paramref name="avail"/> 的最大前缀，尾部补省略号。</summary>
    private string TrimToFit(string text, double avail, Typeface typeface, double dpi)
    {
        int lo = 0, hi = text.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            double w = MeasureSpaced(text[..mid] + Ellipsis, typeface, dpi);
            if (w <= avail) lo = mid; else hi = mid - 1;
        }
        return lo <= 0 ? string.Empty : text[..lo] + Ellipsis;
    }
}
