using System.Windows;

namespace InkReader.App.Views;

/// <summary>
/// 阅读页 · 页眉页脚布局与独立分隔线几何计算。
/// </summary>
public partial class ReaderView
{
    private void ApplyRunningLayout()
    {
        if (_vm is null) return;
        var typo = _vm.Settings.Typography.Model;
        var running = _vm.Settings.Running.Model;

        RunningHeadText.FontSize = running.FontSize;
        RunningFootLeft.FontSize = running.FontSize;
        RunningFootRight.FontSize = running.FontSize;
        RunningFootSingle.FontSize = running.FontSize;

        HeadHost.Visibility = running.HeadVisible ? Visibility.Visible : Visibility.Collapsed;
        FootHost.Visibility = running.FootVisible ? Visibility.Visible : Visibility.Collapsed;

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

        HeadTextRow.Margin = new Thickness(0, typo.HeadMt, 0, 0);
        HeadGap.Height = typo.HeadMb;
        FootGap.Height = typo.FootMt;
        FootTextRow.Margin = new Thickness(0, 0, 0, typo.FootMb);

        HeadDivider.Visibility = typo.HeadDivider ? Visibility.Visible : Visibility.Collapsed;
        FootDivider.Visibility = typo.FootDivider ? Visibility.Visible : Visibility.Collapsed;

        UpdateRunningBands();
    }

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

    private void UpdateDividerGeometry()
    {
        if (_vm is null) return;
        var typo = _vm.Settings.Typography.Model;
        double w = ReaderPanel.ActualWidth;
        if (w <= 1) return;
        HeadDivider.Width = Core.Settings.Typography.DividerLength(w, typo.HeadLen, typo.HeadMl, typo.HeadMr);
        FootDivider.Width = Core.Settings.Typography.DividerLength(w, typo.FootLen, typo.FootMl, typo.FootMr);
    }
}
