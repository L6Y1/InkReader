using System.Windows.Controls;

namespace InkReader.App.Views.Drawer;

/// <summary>抽屉 · 全文搜索页签。</summary>
public partial class SearchPanelView : UserControl
{
    public SearchPanelView()
    {
        InitializeComponent();
    }

    internal void FocusSearchBox()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }
}
