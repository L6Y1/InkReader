using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace InkReader.App.Views.Settings;

/// <summary>排版 · 正文页签（负责两列字体网格的等宽计算）。</summary>
public partial class TypographyTextTab : UserControl
{
    private const double FontGridGap = 6;

    public TypographyTextTab()
    {
        InitializeComponent();
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateFontGridWidths));
    }

    internal void RefreshFontGrid() => UpdateFontGridWidths();

    private void OnFontListSizeChanged(object sender, SizeChangedEventArgs e) => UpdateFontGridWidths();

    private void UpdateFontGridWidths()
    {
        if (FontListPanel is null) return;
        double width = FontListPanel.ActualWidth;
        if (width <= 0) return;

        var buttons = new List<Button>();
        CollectFontButtons(FontListPanel, buttons);
        int count = buttons.Count;
        if (count == 0) return;

        double half = Math.Max(0, Math.Floor((width - FontGridGap) / 2) - 0.5);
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
}
