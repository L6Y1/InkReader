using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using InkReader.App.ViewModels;

namespace InkReader.App.Views.Shelf;

/// <summary>「全部书架」弹层内容。</summary>
public partial class ShelfMoreShelvesContent : UserControl
{
    public event Action<Button, ShelfTabVm, Point>? ItemRightClicked;

    public ShelfMoreShelvesContent()
    {
        InitializeComponent();
    }

    private void OnItemClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not ShelfViewModel vm || sender is not Button { DataContext: ShelfTabVm tab }) return;
        if (vm.IsMoreShelvesBatchMode)
            vm.ToggleBatchSelectionCommand.Execute(tab);
        else
            vm.SelectShelfTabCommand.Execute(tab);
    }

    private void OnItemRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is Button { DataContext: ShelfTabVm tab } button)
        {
            e.Handled = true;
            ItemRightClicked?.Invoke(button, tab, e.GetPosition(button));
        }
    }
}
