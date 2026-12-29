using System.Text;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.Core.Settings;
using InkReader.Data.Services;

namespace InkReader.App.Tests;

/// <summary>
/// 视图模型测试的公共环境：临时目录里的数据库和样书，以及记录消息的Messenger。
/// 测试不接触生产数据库（%LOCALAPPDATA%\InkReader）。
/// </summary>
internal sealed class TestHost : IDisposable
{
    public string Dir { get; }
    public LibraryService Library { get; }
    public WeakReferenceMessenger Messenger { get; } = new();

    private readonly List<string> _toasts = [];
    private readonly List<Messages.OpenDrawer> _drawers = [];
    private readonly List<Messages.OpenBook> _openBooks = [];
    private readonly List<Messages.ImportFiles> _importFiles = [];
    private readonly List<string> _openedTitles = [];
    private readonly List<Messages.Confirm> _confirms = [];
    private int _backToShelf;

    private TestHost()
    {
        Dir = Path.Combine(Path.GetTempPath(), "inkreader-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Dir);
        Library = LibraryService.OpenAt(Path.Combine(Dir, "test.db"));

        Messenger.Register<Messages.Toast>(this, (_, m) => _toasts.Add(m.Text));
        Messenger.Register<Messages.OpenDrawer>(this, (_, m) => _drawers.Add(m));
        Messenger.Register<Messages.OpenBook>(this, (_, m) => _openBooks.Add(m));
        Messenger.Register<Messages.ImportFiles>(this, (_, m) => _importFiles.Add(m));
        Messenger.Register<Messages.ReaderOpened>(this, (_, m) => _openedTitles.Add(m.WindowTitle));
        Messenger.Register<Messages.BackToShelf>(this, (_, _) => _backToShelf++);
        Messenger.Register<Messages.Confirm>(this, (_, m) => _confirms.Add(m));
    }

    public static async Task<TestHost> CreateAsync()
    {
        var host = new TestHost();
        await host.Library.GetShelfAsync();   // 确认数据库可用
        return host;
    }

    public IReadOnlyList<string> Toasts => _toasts;

    /// <summary>清空已记录的 toast（用于断言某次操作之后才出现的提示）。</summary>
    public void ClearToasts() => _toasts.Clear();

    public IReadOnlyList<Messages.OpenDrawer> Drawers => _drawers;
    public IReadOnlyList<Messages.OpenBook> OpenBooks => _openBooks;
    public IReadOnlyList<Messages.ImportFiles> ImportFiles => _importFiles;
    public IReadOnlyList<string> OpenedTitles => _openedTitles;
    public int BackToShelfCount => _backToShelf;

    /// <summary>应用发出的二次确认请求（标题 / 正文 / 按钮文案 / 确认回调）。</summary>
    public IReadOnlyList<Messages.Confirm> Confirms => _confirms;

    /// <summary>点击最近一条确认框的确认按钮。</summary>
    public void AcceptLastConfirm()
    {
        var confirm = _confirms[^1];
        confirm.OnOk();
    }

    public SettingsStore CreateStore() => new(Library);

    public async Task<SettingsViewModel> CreateSettingsAsync()
    {
        var tts = new TtsService();
        var settings = new SettingsViewModel(CreateStore(), tts, Messenger);
        await settings.LoadAsync();
        return settings;
    }

    /// <summary>写一本样书：三章，每章一行标题加若干段正文。</summary>
    public string WriteBook(string name, int paragraphsPerChapter = 6)
    {
        string path = Path.Combine(Dir, name.EndsWith(".txt") ? name : name + ".txt");
        var sb = new StringBuilder();
        string[] titles = ["第一章 启程", "第二章 风云", "第三章 归途"];
        for (int c = 0; c < titles.Length; c++)
        {
            if (c > 0) sb.AppendLine();
            sb.AppendLine(titles[c]);
            for (int p = 0; p < paragraphsPerChapter; p++)
                sb.AppendLine("少年缓步而行，晨雾未散，村落升起炊烟，他抬头看见云层聚拢，雨意将至。");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    public static PagerSpec Spec(double width = 700, double height = 600, double fontSize = 18)
        => new(width, height, 1.0, "Microsoft YaHei UI", fontSize, 1.45,
            ParagraphIndentMode.UniformTwoChars, 400, 0, 0, 0);

    /// <summary>等待后台保存写入（保存是分离的异步任务，不等待完成）。</summary>
    public async Task<bool> WaitUntilAsync(Func<Task<bool>> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return true;
            await Task.Delay(20);
        }
        return await condition();
    }

    public void Dispose()
    {
        try { Library.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { /* 忽略清理失败 */ }
        try { Directory.Delete(Dir, recursive: true); } catch { /* 忽略清理失败 */ }
    }
}
