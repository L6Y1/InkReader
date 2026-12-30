using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace InkReader.App.Views;

/// <summary>
/// 阅读页 · 正文拖选、作者话折叠条轻点与右键「从这里开始听」。
/// </summary>
public partial class ReaderView
{
    internal const double SelectionDragThreshold = 4;

    private bool _selecting;
    private bool _selectionExtended;
    private bool _suppressTap;
    private int _selectionAnchor;
    private Point _selectionOrigin;
    private bool _speakSelectionShown;

    private int _pendingNote = -1;
    private Point _noteOrigin;

    private void OnPageMouseDown(object sender, MouseButtonEventArgs e)
    {
        _selecting = false;
        _selectionExtended = false;
        _suppressTap = false;
        _pendingNote = -1;
        HideSpeakSelection();

        if (_vm is not { IsBookOpen: true } || Page.PageLines is not { Count: > 0 }) return;

        Point point = e.GetPosition(Page);

        if (Page.TryHitNote(point, out int note))
        {
            Page.ClearSelection();
            _pendingNote = note;
            _noteOrigin = point;
            return;
        }

        if (!Page.TryHitText(point, out int index))
        {
            Page.ClearSelection();
            return;
        }

        Page.ClearSelection();
        _selecting = true;
        _selectionAnchor = index;
        _selectionOrigin = point;
    }

    private void OnPageMouseMove(object sender, MouseEventArgs e)
    {
        if (_pendingNote >= 0)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _pendingNote = -1;
            }
            else
            {
                Point p = e.GetPosition(Page);
                if (Math.Abs(p.X - _noteOrigin.X) >= SelectionDragThreshold ||
                    Math.Abs(p.Y - _noteOrigin.Y) >= SelectionDragThreshold)
                    _pendingNote = -1;
            }
            return;
        }
        if (!_selecting || e.LeftButton != MouseButtonState.Pressed) return;

        Point point = e.GetPosition(Page);
        if (!_selectionExtended)
        {
            double dx = Math.Abs(point.X - _selectionOrigin.X);
            double dy = Math.Abs(point.Y - _selectionOrigin.Y);
            if (dx < SelectionDragThreshold && dy < SelectionDragThreshold) return;
        }
        if (!Page.TryHitText(point, out int index)) return;

        _selectionExtended = true;
        int start = Math.Min(index, _selectionAnchor);
        int end = Math.Max(index, _selectionAnchor);
        if (end > start) Page.SetSelection(start, end - start);
        else Page.ClearSelection();
        HideSpeakSelection();
    }

    private void OnPageMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_pendingNote >= 0)
        {
            int note = _pendingNote;
            _pendingNote = -1;
            _suppressTap = true;
            _ = ToggleNoteSafeAsync(note);
            return;
        }
        if (!_selecting) return;
        _selecting = false;

        if (_selectionExtended) _suppressTap = true;
        else Page.ClearSelection();
    }

    private async Task ToggleNoteSafeAsync(int note)
    {
        try
        {
            if (_vm is not null) await _vm.Session.ToggleNoteAsync(note);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("Cleanup", ex);
        }
    }

    private void OnPageRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm is not { IsBookOpen: true } || !Page.HasSelection) return;

        bool inside = Page.TryHitText(e.GetPosition(Page), out int index) && Page.IsInSelection(index);
        if (!inside)
        {
            Page.ClearSelection();
            HideSpeakSelection();
            return;
        }

        ShowSpeakSelection();
        e.Handled = true;
    }

    private void ShowSpeakSelection()
    {
        SpeakSelectionButton.Visibility = Visibility.Visible;
        SpeakSelectionButton.UpdateLayout();

        Rect bounds = Page.SelectionBounds;
        if (bounds.IsEmpty) { HideSpeakSelection(); return; }

        Point topLeft = Page.TranslatePoint(bounds.TopLeft, ReaderPanel);
        Point bottomLeft = Page.TranslatePoint(bounds.BottomLeft, ReaderPanel);

        double w = SpeakSelectionButton.ActualWidth > 0 ? SpeakSelectionButton.ActualWidth : 172;
        double h = SpeakSelectionButton.ActualHeight > 0 ? SpeakSelectionButton.ActualHeight : 34;
        double x = Math.Clamp(topLeft.X, 6, Math.Max(6, ReaderPanel.ActualWidth - w - 6));
        const double ChromeBand = 70;
        double y = topLeft.Y - h - 8;
        if (y < ChromeBand) y = Math.Min(bottomLeft.Y + 8, Math.Max(6, ReaderPanel.ActualHeight - h - 6));
        SpeakSelectionButton.Margin = new Thickness(x, y, 0, 0);

        SpeakSelectionShift.Y = 6;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        SpeakSelectionButton.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        SpeakSelectionShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        _speakSelectionShown = true;
    }

    private void HideSpeakSelection()
    {
        if (!_speakSelectionShown) return;
        _speakSelectionShown = false;
        SpeakSelectionButton.Visibility = Visibility.Collapsed;
        SpeakSelectionButton.BeginAnimation(OpacityProperty, null);
        SpeakSelectionButton.Opacity = 0;
        SpeakSelectionShift.BeginAnimation(TranslateTransform.YProperty, null);
        SpeakSelectionShift.Y = 6;
    }

    private void OnSpeakSelectionClick(object sender, RoutedEventArgs e) => _ = SpeakSelectionAsync();

    internal async Task SpeakSelectionAsync()
    {
        if (_vm is null || !Page.HasSelection)
        {
            HideSpeakSelection();
            return;
        }

        long start = _vm.Session.CurrentPageRawOffset(Page.SelectionStart);
        HideSpeakSelection();
        Page.ClearSelection();
        await _vm.StartSpeechFromAsync(start);
    }

    internal bool SpeakSelectionShown => _speakSelectionShown;
    internal void ShowSpeakSelectionForProbe() => ShowSpeakSelection();
}
