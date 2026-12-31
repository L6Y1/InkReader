using InkReader.App.Themes;

namespace InkReader.App.ViewModels;

/// <summary>视图模型之间、视图模型和外壳之间传递的请求。发送方不关心由谁处理。</summary>
public static class Messages
{
    /// <summary>在窗口底部显示一条提示消息。</summary>
    public sealed record Toast(string Text);

    /// <summary>
    /// 打开抽屉并切到指定的页签。<paramref name="SettingsPage"/> 是设置页签下要直达的二级面板：
    /// 目前只有 <c>"voice"</c>（设置 · 朗读），为空时保持设置首页。
    /// </summary>
    public sealed record OpenDrawer(DrawerTab Tab, string? SettingsPage = null);

    /// <summary>显示确认框；用户点击确认 / 取消后分别执行 OnOk / OnCancel。</summary>
    public sealed record Confirm(string Title, string Body, string OkText, Action OnOk, Action? OnCancel = null);

    /// <summary>请求打开一本书；可选指定直达的章节下标（从该章开头打开）。</summary>
    public sealed record OpenBook(string FilePath, int? ChapterIndex = null);

    /// <summary>请求批量导入多个 TXT 文件。</summary>
    public sealed record ImportFiles(IReadOnlyList<string> Paths);

    /// <summary>一本书已经打开，阅读页可以显示。参数是窗口标题。</summary>
    public sealed record ReaderOpened(string WindowTitle);

    /// <summary>请求从阅读页返回书架。</summary>
    public sealed record BackToShelf;

    /// <summary>请求打开书籍详情页。</summary>
    public sealed record OpenBookDetail(Data.Models.BookRecord Book);

    /// <summary>请求关闭书籍详情页，返回书架。</summary>
    public sealed record CloseBookDetail;

    /// <summary>
    /// 试听一个音色。播放器归阅读页所有（设置 · 朗读里的试听按钮发这条消息），
    /// 设置页不另起一个播放器，否则正在朗读时会两路声音叠在一起。
    /// </summary>
    public sealed record PreviewVoice(string VoiceId);

    /// <summary>试听播放结束（自然播完或被打断）。音色选择器据此收起「试听中」的描边状态。</summary>
    public sealed record PreviewVoiceEnded(string VoiceId);
}

/// <summary>抽屉的页签。</summary>
public enum DrawerTab
{
    None,
    Toc,
    Bookmarks,
    Search,
    Tts,
    Settings,
}
