using System.Windows;
using System.Windows.Controls;

namespace InkReader.App.Controls;

/// <summary>
/// 书架网格：等价于 CSS <c>grid-template-columns: repeat(auto-fill, minmax(MinItemWidth, 1fr))</c>。
/// 先按可用宽度算出列数与列宽（列均分剩余空间），再按行排列；
/// 因此窗口变宽时卡片会一起变宽，而不是像 WrapPanel 那样留出大片空白。
/// </summary>
public sealed class AutoFillPanel : Panel
{
    public static readonly DependencyProperty MinItemWidthProperty = DependencyProperty.Register(
        nameof(MinItemWidth), typeof(double), typeof(AutoFillPanel),
        new FrameworkPropertyMetadata(150d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ColumnSpacingProperty = DependencyProperty.Register(
        nameof(ColumnSpacing), typeof(double), typeof(AutoFillPanel),
        new FrameworkPropertyMetadata(24d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty RowSpacingProperty = DependencyProperty.Register(
        nameof(RowSpacing), typeof(double), typeof(AutoFillPanel),
        new FrameworkPropertyMetadata(28d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>单列最小宽度（CSS minmax 的下界）。</summary>
    public double MinItemWidth
    {
        get => (double)GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    /// <summary>列间距（CSS column-gap）。</summary>
    public double ColumnSpacing
    {
        get => (double)GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    /// <summary>行间距（CSS row-gap）。</summary>
    public double RowSpacing
    {
        get => (double)GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = Children.Count;
        if (count == 0) return new Size(0, 0);

        double width = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
            ? MinItemWidth
            : availableSize.Width;

        int columns = ColumnCount(width);
        double itemWidth = ItemWidth(width, columns);

        double total = 0;
        for (int start = 0; start < count; start += columns)
        {
            double rowHeight = 0;
            for (int c = 0; c < columns && start + c < count; c++)
            {
                var child = Children[start + c];
                child.Measure(new Size(itemWidth, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            }
            total += rowHeight;
            if (start + columns < count) total += RowSpacing;
        }
        return new Size(width, total);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = Children.Count;
        if (count == 0) return finalSize;

        double width = finalSize.Width > 0 ? finalSize.Width : MinItemWidth;
        int columns = ColumnCount(width);
        double itemWidth = ItemWidth(width, columns);

        double y = 0;
        for (int start = 0; start < count; start += columns)
        {
            double rowHeight = 0;
            for (int c = 0; c < columns && start + c < count; c++)
                rowHeight = Math.Max(rowHeight, Children[start + c].DesiredSize.Height);

            for (int c = 0; c < columns && start + c < count; c++)
            {
                Children[start + c].Arrange(new Rect(
                    c * (itemWidth + ColumnSpacing), y, itemWidth, rowHeight));
            }
            y += rowHeight + RowSpacing;
        }
        return finalSize;
    }

    private int ColumnCount(double width)
    {
        if (width <= 0) return 1;
        int n = (int)Math.Floor((width + ColumnSpacing) / (MinItemWidth + ColumnSpacing));
        return Math.Max(1, n);
    }

    private double ItemWidth(double width, int columns)
        => Math.Max(MinItemWidth, (width - ColumnSpacing * (columns - 1)) / columns);
}
