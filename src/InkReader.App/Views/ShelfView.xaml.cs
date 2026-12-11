using System.Windows;
using System.Windows.Controls;
using InkReader.App.ViewModels;

namespace InkReader.App.Views;

/// <summary>
/// 书架视图。列表、筛选、继续阅读卡片全部由 <see cref="ShelfViewModel"/> 驱动，
/// 这里只保留给走查探针替换列表数据用的入口。
/// </summary>
public partial class ShelfView : UserControl
{
    public ShelfView()
    {
        InitializeComponent();
    }

    /// <summary>走查探针：用固定的一组书替换书架网格的内容，并写入分区头的数量。</summary>
    internal void ShowProbeBooks(System.Collections.IEnumerable items, string countText)
    {
        BookGrid.ItemsSource = items;
        ShelfCount.Text = countText;
    }

    /// <summary>走查探针：把书架网格重新接到视图模型的 Books 上。</summary>
    internal void RestoreBooks()
    {
        ShelfCount.ClearValue(TextBlock.TextProperty);
        BookGrid.SetBinding(ItemsControl.ItemsSourceProperty, new System.Windows.Data.Binding("Books"));
    }
}
