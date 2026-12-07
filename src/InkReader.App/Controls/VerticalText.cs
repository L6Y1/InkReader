using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace InkReader.App.Controls;

/// <summary>
/// 竖排文字（封面书名 / 署名，对应原型 <c>writing-mode:vertical-rl</c> 的 upright 效果）。
/// 逐字绘制而非旋转整行，因此字始终正立，字距由 <see cref="Pitch"/> 精确控制
/// （Pitch = 字号 + letter-spacing，例如 17px 字号 + 4px 字距 = 21）。
/// </summary>
public sealed class VerticalText : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(VerticalText),
        new FrameworkPropertyMetadata(string.Empty,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontFamilyProperty = DependencyProperty.Register(
        nameof(FontFamily), typeof(FontFamily), typeof(VerticalText),
        new FrameworkPropertyMetadata(new FontFamily("Source Han Serif SC, SimSun, STSong"),
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty = DependencyProperty.Register(
        nameof(FontSize), typeof(double), typeof(VerticalText),
        new FrameworkPropertyMetadata(17d,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontWeightProperty = DependencyProperty.Register(
        nameof(FontWeight), typeof(FontWeight), typeof(VerticalText),
        new FrameworkPropertyMetadata(FontWeights.SemiBold,
            FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>每个字的行距（字号 + 字距）。</summary>
    public static readonly DependencyProperty PitchProperty = DependencyProperty.Register(
        nameof(Pitch), typeof(double), typeof(VerticalText),
        new FrameworkPropertyMetadata(21d,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(VerticalText),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontWeight FontWeight
    {
        get => (FontWeight)GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    public double Pitch
    {
        get => (double)GetValue(PitchProperty);
        set => SetValue(PitchProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    private string Glyphs => (Text ?? string.Empty).Replace("\r", "").Replace("\n", "");

    protected override Size MeasureOverride(Size availableSize)
    {
        double pitch = Math.Max(1, Pitch);
        double width = Math.Ceiling(FontSize * 1.12);
        double height = Glyphs.Length * pitch;
        if (!double.IsInfinity(availableSize.Height) && availableSize.Height > 0)
            height = Math.Min(height, availableSize.Height);
        return new Size(width, height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var glyphs = Glyphs;
        if (glyphs.Length == 0) return;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double pitch = Math.Max(1, Pitch);
        var typeface = new Typeface(FontFamily, FontStyles.Normal, FontWeight, FontStretches.Normal);
        var brush = Foreground ?? Brushes.White;
        double width = ActualWidth;

        // 高度不足时末尾补省略号（原型用多行截断，这里按可用行数收敛）
        int slots = ActualHeight > 0 ? (int)Math.Floor((ActualHeight + 0.5) / pitch) : glyphs.Length;
        if (slots <= 0) return;
        string shown = glyphs.Length <= slots
            ? glyphs
            : glyphs[..Math.Max(0, slots - 1)] + "…";

        double y = 0;
        foreach (char c in shown)
        {
            var ft = new FormattedText(c.ToString(), CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, typeface, FontSize, brush, dpi);
            dc.DrawText(ft, new Point((width - ft.Width) / 2, y + (pitch - ft.Height) / 2));
            y += pitch;
        }
    }
}
