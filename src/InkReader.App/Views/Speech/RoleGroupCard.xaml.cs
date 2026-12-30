using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace InkReader.App.Views.Speech;

/// <summary>角色组卡片（固定角色 / 临时角色复用）。</summary>
public partial class RoleGroupCard : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(RoleGroupCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SearchAutomationNameProperty = DependencyProperty.Register(
        nameof(SearchAutomationName), typeof(string), typeof(RoleGroupCard), new PropertyMetadata("搜索角色"));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string SearchAutomationName
    {
        get => (string)GetValue(SearchAutomationNameProperty);
        set => SetValue(SearchAutomationNameProperty, value);
    }

    public event EventHandler<ScrollChangedEventArgs>? ListScrollChanged;
    public event EventHandler<MouseWheelEventArgs>? ListBoundaryWheel;

    public RoleGroupCard()
    {
        InitializeComponent();
    }

    private void ListScroller_ScrollChanged(object sender, ScrollChangedEventArgs e)
        => ListScrollChanged?.Invoke(this, e);

    private void ListScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer scroller) return;
        bool atTop = scroller.VerticalOffset <= 0;
        bool atBottom = scroller.VerticalOffset >= scroller.ScrollableHeight - 0.5;
        if ((e.Delta > 0 && atTop) || (e.Delta < 0 && atBottom))
        {
            ListBoundaryWheel?.Invoke(this, e);
            e.Handled = true;
        }
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
        => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!SearchInput.IsVisible) return;
            SearchInput.Focus();
            SearchInput.CaretIndex = SearchInput.Text.Length;
        }));
}
