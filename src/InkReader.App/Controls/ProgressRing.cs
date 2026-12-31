using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace InkReader.App.Controls;

/// <summary>
/// 环形进度（继续阅读卡的 34px 圆环，对应原型 <c>.ring</c> 的 conic-gradient）。
/// 轨道 4px、强调色弧、26px 镂空圆心，中心显示百分比文字。
/// </summary>
public sealed class ProgressRing : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(ProgressRing),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DiameterProperty = DependencyProperty.Register(
        nameof(Diameter), typeof(double), typeof(ProgressRing),
        new FrameworkPropertyMetadata(34d, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(ProgressRing),
        new FrameworkPropertyMetadata(4d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(ProgressRing),
        new FrameworkPropertyMetadata(Brushes.Gainsboro, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillBrushProperty = DependencyProperty.Register(
        nameof(FillBrush), typeof(Brush), typeof(ProgressRing),
        new FrameworkPropertyMetadata(Brushes.IndianRed, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TextBrushProperty = DependencyProperty.Register(
        nameof(TextBrush), typeof(Brush), typeof(ProgressRing),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>镂空圆心填充色（与面板底色一致，模拟圆环的洞）。</summary>
    public static readonly DependencyProperty HoleBrushProperty = DependencyProperty.Register(
        nameof(HoleBrush), typeof(Brush), typeof(ProgressRing),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(ProgressRing),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TextSizeProperty = DependencyProperty.Register(
        nameof(TextSize), typeof(double), typeof(ProgressRing),
        new FrameworkPropertyMetadata(9.5d, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Diameter
    {
        get => (double)GetValue(DiameterProperty);
        set => SetValue(DiameterProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush FillBrush
    {
        get => (Brush)GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    public Brush? TextBrush
    {
        get => (Brush?)GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    public Brush HoleBrush
    {
        get => (Brush)GetValue(HoleBrushProperty);
        set => SetValue(HoleBrushProperty, value);
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public double TextSize
    {
        get => (double)GetValue(TextSizeProperty);
        set => SetValue(TextSizeProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
        => new(Diameter, Diameter);

    protected override void OnRender(DrawingContext dc)
    {
        double d = Diameter;
        if (d <= 0) return;
        var center = new Point(d / 2, d / 2);
        double radius = (d - Thickness) / 2;
        var trackPen = new Pen(TrackBrush, Thickness);
        dc.DrawEllipse(null, trackPen, center, radius, radius);

        double pct = Math.Clamp(Value, 0, 100);
        if (pct > 0)
        {
            double sweep = pct * 3.6;               // 百分比 → 角度
            double angle = -90 + sweep;
            var end = new Point(
                center.X + radius * Math.Cos(angle * Math.PI / 180),
                center.Y + radius * Math.Sin(angle * Math.PI / 180));

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(
                    new Point(center.X, center.Y - radius), false, false);
                ctx.ArcTo(end, new Size(radius, radius), 0,
                    sweep > 180, SweepDirection.Clockwise, true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, new Pen(FillBrush, Thickness), geo);
        }

        // 镂空：与面板同色的实心圆，遮住轨道内侧，形成圆环
        dc.DrawEllipse(HoleBrush, null, center, radius - Thickness / 2, radius - Thickness / 2);

        if (!string.IsNullOrEmpty(Text))
        {
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var typeface = new Typeface(new FontFamily("Microsoft YaHei UI, PingFang SC"),
                FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var ft = new FormattedText(Text, CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, typeface, TextSize, TextBrush ?? FillBrush, dpi);
            dc.DrawText(ft, new Point(center.X - ft.Width / 2, center.Y - ft.Height / 2));
        }
    }
}
