using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using InkReader.App.ViewModels;
using PathShape = System.Windows.Shapes.Path;

namespace InkReader.App.Views;

/// <summary>
/// 阅读页 · 九宫格点击区生成、悬停箭头提示与动作派发。
/// </summary>
public partial class ReaderView
{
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
                Background = Brushes.Transparent,
                Tag = i,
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

        var style = new Style(typeof(Border));
        style.Setters.Add(new Setter(UIElement.OpacityProperty, 0d));
        var hover = new DataTrigger
        {
            Value = true,
            Binding = new System.Windows.Data.Binding("IsMouseOver")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(
                    System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Grid), 1),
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
            _suppressTap = false;
            return;
        }
        if (sender is not Grid { Tag: int index }) return;
        _ = TapZoneAsync(index);
    }

    internal async Task TapZoneAsync(int index)
    {
        if (_vm is null) return;
        if (!IsVisible || Window.GetWindow(this)?.DataContext is ShellViewModel { IsDrawerOpen: true } || !_vm.IsBookOpen)
            return;

        switch (_vm.Settings.TapZones.Map[index])
        {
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
}
