using System.Windows;
using InkReader.App.Themes;

namespace InkReader.App.Services;

/// <summary>
/// 应用主题：把主题令牌写入应用资源，并通知视图更新需要直接使用主题画刷的控件。
/// </summary>
public static class ThemeService
{
    /// <summary>当前生效的主题。</summary>
    public static ReaderTheme CurrentTheme { get; private set; } = ReaderThemes.Paper;

    /// <summary>主题已经切换。参数是新的主题。</summary>
    public static event EventHandler<ReaderTheme>? ThemeChanged;

    public static void Apply(ReaderTheme theme)
    {
        CurrentTheme = theme;
        // 没有应用程序对象时（单元测试）只发布事件，不写资源
        if (Application.Current is not null)
            ReaderThemes.ApplyToApp(theme);
        ThemeChanged?.Invoke(null, theme);
    }
}
