using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using InkReader.App.ViewModels;

namespace InkReader.App.Views.BookDetail;

/// <summary>
/// 书籍详情页视图：纯视觉交互（顶栏拖动、点击章节跳转）。
/// </summary>
public partial class BookDetailView : UserControl
{
    private ChapterItemVm? _pressedChapter;

    public BookDetailView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => _pressedChapter = null;
    }

    private void OnTopBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && IsInteractiveInTopBar(src)) return;
        Services.WindowChromeHelper.BeginDragOrToggleMaximize(this, e);
    }

    private static bool IsInteractiveInTopBar(DependencyObject source)
    {
        var cur = source;
        while (cur is not null)
        {
            if (cur is ButtonBase or TextBox) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void OnMetadataLostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is BookDetailViewModel vm)
            vm.SaveMetadataCommand.Execute(null);
    }

    private void OnAuthorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (DataContext is BookDetailViewModel vm)
            vm.SaveMetadataCommand.Execute(null);
        Keyboard.ClearFocus();
    }

    private ChapterItemVm? FindChapterFromSource(object? originalSource)
    {
        if (originalSource is not DependencyObject src) return null;
        var cur = src;
        while (cur is not null && cur != DetailChapterList)
        {
            if (cur is ListBoxItem { DataContext: ChapterItemVm chapter })
                return chapter;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    private void OnChapterListMouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressedChapter = FindChapterFromSource(e.OriginalSource);
    }

    private void OnChapterListMouseUp(object sender, MouseButtonEventArgs e)
    {
        var pressed = _pressedChapter;
        _pressedChapter = null;
        if (pressed is null || DataContext is not BookDetailViewModel vm) return;
        var released = FindChapterFromSource(e.OriginalSource);
        if (ReferenceEquals(pressed, released))
            vm.OpenChapterCommand.Execute(released);
    }
}
