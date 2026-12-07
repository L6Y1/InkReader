using System.Windows;
using System.Windows.Controls;

namespace InkReader.App.Controls;

/// <summary>
/// 固定宽高比的容器（对应 CSS <c>aspect-ratio</c>）。
/// 宽度由父容器决定，高度 = 宽度 × Ratio；子元素被拉伸填满整块区域。
/// 书架封面用它保证 2:3 比例，且卡片宽度随窗口自适应时封面不变形。
/// </summary>
public sealed class AspectBox : Decorator
{
    public static readonly DependencyProperty RatioProperty = DependencyProperty.Register(
        nameof(Ratio), typeof(double), typeof(AspectBox),
        new FrameworkPropertyMetadata(1.5d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>高 / 宽。默认 1.5 = 2:3 竖版封面。</summary>
    public double Ratio
    {
        get => (double)GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        double width = double.IsInfinity(constraint.Width) || constraint.Width <= 0
            ? 150d
            : constraint.Width;
        double height = width * Ratio;
        Child?.Measure(new Size(width, height));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double width = finalSize.Width > 0 ? finalSize.Width : 150d;
        Child?.Arrange(new Rect(0, 0, width, width * Ratio));
        return new Size(width, width * Ratio);
    }
}
