using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Speech;

namespace InkReader.App.Views;

/// <summary>
/// 朗读页签（规范 v2.7 §3.12）：状态行、当前段、控制行、三张角色面板与音色选择子页。
/// 内容与交互全部由视图模型的命令驱动；这里只做视觉层的事——互斥两页切换时的滚动与焦点、
/// 组内搜索清除按钮的焦点归还、Esc 逐级退出（先收子页，再清搜索词）。
/// 约束：只读写视图模型的属性、调用视图模型的命令，不引用数据层。
/// </summary>
public partial class SpeechPanelView : UserControl
{
    private SpeechPanelViewModel? _speech;
    private bool _isPicking;

    // 进入子页前角色列表页的滚动位置，返回时恢复
    private double _homeOffset;
    private double _fixedOffset;
    private double _tempOffset;

    // 进入子页的角色名，返回后把焦点还给这一行
    private string? _returnSpeaker;

    public SpeechPanelView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => Attach(e.NewValue as ReaderViewModel);
    }

    private void Attach(ReaderViewModel? reader)
    {
        if (_speech is not null)
        {
            _speech.PropertyChanged -= OnSpeechPropertyChanged;
            _speech.FixedGroup.ResetScrollRequested -= OnFixedResetScroll;
            _speech.TempGroup.ResetScrollRequested -= OnTempResetScroll;
        }
        _speech = reader?.Speech;
        if (_speech is null) return;
        _speech.PropertyChanged += OnSpeechPropertyChanged;
        _speech.FixedGroup.ResetScrollRequested += OnFixedResetScroll;
        _speech.TempGroup.ResetScrollRequested += OnTempResetScroll;
        _isPicking = _speech.IsPickingVoice;
    }

    // ---- 角色列表页 ↔ 音色选择子页 ----

    private void OnSpeechPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SpeechPanelViewModel.IsPickingVoice)) return;
        bool picking = _speech?.IsPickingVoice == true;
        if (picking == _isPicking) return;
        _isPicking = picking;
        if (picking) EnterPickPage();
        else LeavePickPage();
    }

    /// <summary>进入子页：记住角色列表页的滚动位置与来源角色，子页从顶栏开始显示、焦点落在返回按钮。</summary>
    private void EnterPickPage()
    {
        _homeOffset = SpeechHomeScroll.VerticalOffset;
        _fixedOffset = SpeechFixedListScroller.VerticalOffset;
        _tempOffset = SpeechTempListScroller.VerticalOffset;
        _returnSpeaker = _speech?.PickingRole?.Speaker;

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_speech?.IsPickingVoice != true) return;
            SpeechPickScroll.ScrollToTop();
            SpeechPickBack.Focus();
        }));
    }

    /// <summary>
    /// 返回角色列表：恢复进入前的滚动位置，并把焦点还给来源角色行（该行不在列表里时落到第一个可聚焦元素）。
    /// 离开朗读页签 / 切档导致的强制关闭不抢焦点。
    /// </summary>
    private void LeavePickPage()
    {
        string? speaker = _returnSpeaker;
        _returnSpeaker = null;

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_speech?.IsPickingVoice == true) return;
            RestoreHomeViewport();
            if (!IsVisible) return;
            if (FindRoleRow(speaker) is { } row)
            {
                row.BringIntoView();
                row.Focus();
            }
            else
            {
                FocusFirstFocusable();
            }
        }));
    }

    private void RestoreHomeViewport()
    {
        SpeechHomeScroll.ScrollToVerticalOffset(_homeOffset);
        SpeechFixedListScroller.ScrollToVerticalOffset(_fixedOffset);
        SpeechTempListScroller.ScrollToVerticalOffset(_tempOffset);
    }

    private void FixedList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!_isPicking) _fixedOffset = SpeechFixedListScroller.VerticalOffset;
    }

    private void TempList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!_isPicking) _tempOffset = SpeechTempListScroller.VerticalOffset;
    }

    // ---- 组内搜索 ----

    /// <summary>输入或清空搜索词后本组回到顶部；列表本身就地更新，不影响其它内容的滚动位置。</summary>
    private void OnFixedResetScroll() => ResetListScroll(SpeechFixedListScroller);

    private void OnTempResetScroll() => ResetListScroll(SpeechTempListScroller);

    private void ResetListScroll(ScrollViewer scroller)
        => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_isPicking) return;
            scroller.ScrollToTop();
        }));

    private void FixedClear_Click(object sender, RoutedEventArgs e) => FocusSearchInput(SpeechFixedSearchInput);

    private void TempClear_Click(object sender, RoutedEventArgs e) => FocusSearchInput(SpeechTempSearchInput);

    private void FocusSearchInput(TextBox input)
        => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!input.IsVisible) return;
            input.Focus();
            input.CaretIndex = input.Text.Length;
        }));

    // ---- Esc：子页内返回角色列表，搜索框内清空（不关闭抽屉），其余交给抽屉的逐级退出 ----

    private void SpeechPanel_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        if (_speech?.IsPickingVoice == true)
        {
            _speech.CloseRolePickerCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is TextBox { Text.Length: > 0 } box)
        {
            if (ReferenceEquals(box, SpeechFixedSearchInput))
            {
                _speech?.FixedGroup.ClearQueryCommand.Execute(null);
                e.Handled = true;
            }
            else if (ReferenceEquals(box, SpeechTempSearchInput))
            {
                _speech?.TempGroup.ClearQueryCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    /// <summary>组内列表滚到边界后把滚轮交还给抽屉内容，避免指针停在列表上时整页滚不动。</summary>
    private void GroupList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer scroller) return;
        bool atTop = scroller.VerticalOffset <= 0;
        bool atBottom = scroller.VerticalOffset >= scroller.ScrollableHeight - 0.5;
        if ((e.Delta > 0 && atTop) || (e.Delta < 0 && atBottom))
        {
            SpeechHomeScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = MouseWheelEvent,
                Source = SpeechHomeScroll,
            });
            e.Handled = true;
        }
    }

    // ---- 焦点落点查找 ----

    private Button? FindRoleRow(string? speaker)
    {
        if (string.IsNullOrEmpty(speaker)) return null;
        foreach (var host in new[] { SpeechFixedPresentList, SpeechFixedMissingList, SpeechTempList })
        {
            foreach (var button in Descendants<Button>(host))
            {
                if ((button.Tag as string) == speaker && button.IsVisible)
                    return button;
            }
        }
        return null;
    }

    private void FocusFirstFocusable()
    {
        foreach (var control in Descendants<Control>(SpeechHomeScroll))
        {
            if (control.Focusable && control.IsEnabled && control.IsVisible && control.Focus())
                return;
        }
        SpeechHomeScroll.Focus();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
