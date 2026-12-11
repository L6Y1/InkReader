using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InkReader.App.ViewModels;

namespace InkReader.App.Views;

/// <summary>
/// 提示消息视图：文字和显示状态来自 <see cref="ShellViewModel"/>，这里只负责淡入淡出的动画和 2.2 秒的自动消失。
/// </summary>
public partial class ToastView : UserControl
{
    private static readonly TimeSpan ShowDuration = TimeSpan.FromMilliseconds(2200);

    private readonly DispatcherTimer _timer;
    private ShellViewModel? _vm;
    private int _version;

    public ToastView()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = ShowDuration };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            int version = _version;
            Fade(0, () =>
            {
                // 淡出期间又来了新提示时，这一轮的收尾作废
                if (version != _version) return;
                Toast.Visibility = Visibility.Collapsed;
                _vm?.HideToast();
            });
        };
        DataContextChanged += (_, _) => Attach(DataContext as ShellViewModel);
    }

    private void Attach(ShellViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm is not null) _vm.PropertyChanged -= OnShellPropertyChanged;
        _vm = vm;
        if (vm is not null) vm.PropertyChanged += OnShellPropertyChanged;
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;
        // 连续两条提示时 ToastMessage 变化而 IsToastVisible 不变，两种变化都要重新计时
        if (e.PropertyName is nameof(ShellViewModel.IsToastVisible) or nameof(ShellViewModel.ToastMessage)
            && _vm.IsToastVisible)
            ShowCore();
    }

    private void ShowCore()
    {
        if (Toast.Visibility != Visibility.Visible)
        {
            Toast.Visibility = Visibility.Visible;
            ToastShift.Y = 16;
        }
        _version++;
        Fade(1, null);
        _timer.Stop();
        _timer.Start();
    }

    private void Fade(double to, Action? done)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease };
        if (done is not null) anim.Completed += (_, _) => done();
        Toast.BeginAnimation(OpacityProperty, anim);
        ToastShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(to == 0 ? 16 : 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease });
    }
}
