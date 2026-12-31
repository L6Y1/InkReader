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
/// 朗读页签：主视图与音色选择子页互斥切换时的滚动与焦点管理、组内搜索与 Esc 逐级退出。
/// </summary>
public partial class SpeechPanelView : UserControl
{
    private SpeechPanelViewModel? _speech;
    private bool _isPicking;

    private double _homeOffset;
    private double _fixedOffset;
    private double _tempOffset;
    private string? _returnSpeaker;

    // 转发子控件命名元素，保持 UiProbe.Speech.cs 既有访问契约
    internal ScrollViewer SpeechFixedListScroller => FixedGroupCard.ListScroller;
    internal TextBlock SpeechFixedCountLabel => FixedGroupCard.CountLabel;
    internal TextBox SpeechFixedSearchInput => FixedGroupCard.SearchInput;
    internal ItemsControl SpeechFixedPresentList => FixedGroupCard.PresentList;
    internal ItemsControl SpeechFixedMissingList => FixedGroupCard.MissingList;
    internal Grid SpeechFixedDivider => FixedGroupCard.MissingDivider;
    internal TextBlock SpeechFixedEmpty => FixedGroupCard.EmptyLabel;

    internal ScrollViewer SpeechTempListScroller => TempGroupCard.ListScroller;
    internal TextBlock SpeechTempCountLabel => TempGroupCard.CountLabel;
    internal TextBox SpeechTempSearchInput => TempGroupCard.SearchInput;
    internal ItemsControl SpeechTempList => TempGroupCard.PresentList;
    internal TextBlock SpeechTempEmpty => TempGroupCard.EmptyLabel;

    internal ScrollViewer SpeechPickScroll => PickSubPage.PickScroll;
    internal Button SpeechPickBack => PickSubPage.PickBack;
    internal TextBlock SpeechPickName => PickSubPage.PickName;
    internal TextBlock SpeechPickSub => PickSubPage.PickSub;
    internal VoicePickerView SpeechPickPicker => PickSubPage.PickPicker;
    internal TextBlock SpeechPickNote => PickSubPage.PickNote;

    public SpeechPanelView()
    {
        InitializeComponent();
        FixedGroupCard.ListScrollChanged += (_, _) => { if (!_isPicking) _fixedOffset = FixedGroupCard.ListScroller.VerticalOffset; };
        TempGroupCard.ListScrollChanged += (_, _) => { if (!_isPicking) _tempOffset = TempGroupCard.ListScroller.VerticalOffset; };
        FixedGroupCard.ListBoundaryWheel += ForwardWheelToHome;
        TempGroupCard.ListBoundaryWheel += ForwardWheelToHome;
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

    private void OnSpeechPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SpeechPanelViewModel.IsPickingVoice)) return;
        bool picking = _speech?.IsPickingVoice == true;
        if (picking == _isPicking) return;
        _isPicking = picking;
        if (picking) EnterPickPage();
        else LeavePickPage();
    }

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

    private void OnFixedResetScroll() => ResetListScroll(SpeechFixedListScroller);
    private void OnTempResetScroll() => ResetListScroll(SpeechTempListScroller);

    private void ResetListScroll(ScrollViewer scroller)
        => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_isPicking) return;
            scroller.ScrollToTop();
        }));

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

    private void ForwardWheelToHome(object? sender, MouseWheelEventArgs e)
    {
        SpeechHomeScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = MouseWheelEvent,
            Source = SpeechHomeScroll,
        });
    }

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
