using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using InkReader.App.ViewModels;

namespace InkReader.App.Views.BookDetail;

/// <summary>
/// 书籍详情页视图：纯视觉交互（顶栏拖动、元数据「修改」按钮进入编辑 / 点击别处退出并保存、点击章节跳转）。
/// </summary>
public partial class BookDetailView : UserControl
{
    private ChapterItemVm? _pressedChapter;
    private TextBox? _editingBox;
    private bool _endingEdit;

    public BookDetailView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            _pressedChapter = null;
            if (!IsVisible) EndEditing();
        };
        // 预览鼠标按下：点在正在编辑的输入框内保持编辑，点其它任意位置（含空白处）退出编辑并自动保存
        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler(OnPreviewMouseDown), true);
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

    // ---- 元数据编辑态：默认只读不可点选，仅「修改」按钮可进入编辑 ----

    private void OnEditAuthorClick(object sender, RoutedEventArgs e) => BeginEditing(AuthorTextBox);

    private void OnEditDescriptionClick(object sender, RoutedEventArgs e) => BeginEditing(DescriptionTextBox);

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_editingBox is not { } box) return;
        if (e.OriginalSource is not DependencyObject source) return;
        if (IsWithin(source, box)) return; // 点在正在编辑的输入框内（含其滚动条）
        if (IsWithin(source, AuthorEditButton) || IsWithin(source, DescriptionEditButton)) return; // 「修改」按钮自行处理切换
        EndEditing();
    }

    private void BeginEditing(TextBox box)
    {
        if (!ReferenceEquals(_editingBox, box))
        {
            EndEditing(); // 切换字段：另一栏若在编辑，先提交并退回只读
            _editingBox = box;
            box.IsReadOnly = false;
            box.Focusable = true;
            box.IsHitTestVisible = true;
        }
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    private void EndEditing()
    {
        if (_editingBox is not { } box) return;
        _editingBox = null;
        _endingEdit = true;
        try
        {
            box.IsReadOnly = true;
            box.Focusable = false;
            box.IsHitTestVisible = false;
            if (box.IsKeyboardFocusWithin) Keyboard.ClearFocus();
        }
        finally
        {
            _endingEdit = false;
        }
        // 退出编辑即同步落一次保存；不依赖失焦事件的触发时序
        SaveMetadataNow();
    }

    private void OnMetadataLostFocus(object sender, RoutedEventArgs e)
    {
        if (_endingEdit) return; // 由 EndEditing 自己保存
        if (ReferenceEquals(sender, _editingBox))
            EndEditing(); // 编辑态失焦（Tab / 点到其他可聚焦控件）：退出编辑并保存
        else
            SaveMetadataNow();
    }

    private void OnMetadataPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true; // 编辑中按 Esc 取消编辑，不触发返回书架
        EndEditing();
    }

    private void OnAuthorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        EndEditing(); // 退出编辑并触发失焦保存
    }

    private void SaveMetadataNow()
    {
        if (DataContext is BookDetailViewModel vm)
            vm.SaveMetadataCommand.Execute(null);
    }

    private static bool IsWithin(DependencyObject source, DependencyObject ancestor)
    {
        DependencyObject? cur = source;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, ancestor)) return true;
            cur = cur is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(cur)
                : LogicalTreeHelper.GetParent(cur);
        }
        return false;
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
