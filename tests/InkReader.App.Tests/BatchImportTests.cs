using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels;
using InkReader.Data.Models;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>多选 TXT 与文件夹拖放导入编排。</summary>
public sealed class BatchImportTests : IDisposable
{
    private sealed class StubDialog : IDialogService
    {
        public IReadOnlyList<string> PickTxtFiles() => [];
    }

    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();

    public void Dispose() => _host.Dispose();

    private async Task<ShellViewModel> CreateShellAsync()
    {
        var store = _host.CreateStore();
        var speech = new SpeechSettingsStore(store, _host.Library);
        var shell = new ShellViewModel(_host.Library, store, new TtsService(), speech, new StubDialog(), _host.Messenger);
        await shell.InitializeAsync();
        return shell;
    }

    private string WriteFileIn(string dir, string fileName, string content = "第一章 开始\r\n正文内容。\r\n")
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, fileName);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task SingleTxt_OpensReaderDirectly()
    {
        var shell = await CreateShellAsync();
        string path = _host.WriteBook("单本直开");

        await shell.ImportDroppedPathsAsync([path]);

        Assert.True(shell.IsReaderOpen);
        Assert.Equal("单本直开", shell.Reader.BookTitle);
        Assert.False(shell.Shelf.IsBusy);
    }

    [Fact]
    public async Task MultipleTxt_ImportsToShelfWithoutOpeningReader()
    {
        var shell = await CreateShellAsync();
        string a = _host.WriteBook("批量甲");
        string b = _host.WriteBook("批量乙");

        await shell.ImportDroppedPathsAsync([a, b]);

        Assert.False(shell.IsReaderOpen);
        Assert.Equal(2, shell.Shelf.Books.Count);
        Assert.All(shell.Shelf.Books, bk => Assert.Equal("未读", bk.Subtitle));
        Assert.Contains("已导入 2 本书", shell.ToastMessage);
        Assert.False(shell.Shelf.IsBusy);
    }

    [Fact]
    public async Task MixedFiles_SkipsNonTxtAndReportsCount()
    {
        var shell = await CreateShellAsync();
        string a = _host.WriteBook("混入甲");
        string b = _host.WriteBook("混入乙");
        string img = WriteFileIn(_host.Dir, "cover.png", "not-txt");

        await shell.ImportDroppedPathsAsync([a, img, b]);

        Assert.False(shell.IsReaderOpen);
        Assert.Equal(2, shell.Shelf.Books.Count);
        Assert.Contains("已导入 2 本书", shell.ToastMessage);
        Assert.Contains("跳过 1 个非 TXT 文件", shell.ToastMessage);
    }

    [Fact]
    public async Task OnlyNonTxt_ShowsEmptyImportToast()
    {
        var shell = await CreateShellAsync();
        string img = WriteFileIn(_host.Dir, "note.md", "# hi");

        await shell.ImportDroppedPathsAsync([img]);

        Assert.Empty(shell.Shelf.Books);
        Assert.Equal("未找到可导入的 TXT 文件", shell.ToastMessage);
    }

    [Fact]
    public async Task LooseMultipleTxt_InCustomShelf_AddsBooksAndPreservesProgress()
    {
        var shell = await CreateShellAsync();
        var custom = await _host.Library.CreateShelfAsync("我的收藏");
        await shell.Shelf.RefreshAsync();
        await shell.Shelf.SelectShelfAsync(custom.Id);

        string existingPath = _host.WriteBook("旧书");
        var (_, existingId, _) = await _host.Library.OpenBookAsync(existingPath);
        await _host.Library.SaveProgressAsync(existingId, new ProgressSnapshot(1, 5, 35, DateTimeOffset.Now));
        var before = (await _host.Library.GetShelfAsync()).Single(b => b.Id == existingId);
        string newPath = _host.WriteBook("新书");

        await shell.ImportDroppedPathsAsync([existingPath, newPath]);

        Assert.False(shell.IsReaderOpen);
        Assert.Equal(2, shell.Shelf.Books.Count);
        Assert.Contains("已导入 2 本书到「我的收藏」", shell.ToastMessage);

        var after = (await _host.Library.GetShelfAsync()).Single(b => b.Id == existingId);
        Assert.Equal(before.LastReadAt, after.LastReadAt);
        Assert.Equal(35, after.Progress!.Percent, precision: 6);
    }

    [Fact]
    public async Task ValidFolder_CreatesShelfRecursivelyAndSelectsIt()
    {
        var shell = await CreateShellAsync();
        string folder = Path.Combine(_host.Dir, "玄幻合集");
        WriteFileIn(folder, "一.txt");
        WriteFileIn(Path.Combine(folder, "子目录"), "二.TXT");
        WriteFileIn(folder, "readme.md", "skip");

        await shell.ImportDroppedPathsAsync([folder]);

        Assert.False(shell.IsReaderOpen);
        Assert.Equal("玄幻合集", shell.Shelf.CurrentShelfName);
        Assert.Equal(2, shell.Shelf.Books.Count);
        Assert.Contains("已新建书架「玄幻合集」并导入 2 本书", shell.ToastMessage);
    }

    [Fact]
    public async Task FolderNameTooLong_CancelsImportWithoutCreatingShelf()
    {
        var shell = await CreateShellAsync();
        string longName = new('甲', 21);
        string folder = Path.Combine(_host.Dir, longName);
        WriteFileIn(folder, "被取消.txt");

        await shell.ImportDroppedPathsAsync([folder]);

        Assert.Empty(await _host.Library.ListShelvesAsync());
        Assert.Empty(await _host.Library.GetShelfAsync());
        Assert.Contains("超过 20 个字", shell.ToastMessage);
        Assert.Contains("已取消导入", shell.ToastMessage);
    }

    [Fact]
    public async Task FolderNameReserved_CancelsImportWithoutCreatingShelf()
    {
        var shell = await CreateShellAsync();
        string folder = Path.Combine(_host.Dir, "全部书籍");
        WriteFileIn(folder, "被拦截.txt");

        await shell.ImportDroppedPathsAsync([folder]);

        Assert.Empty(await _host.Library.ListShelvesAsync());
        Assert.Empty(await _host.Library.GetShelfAsync());
        Assert.Contains("内置名「全部书籍」", shell.ToastMessage);
    }

    [Fact]
    public async Task ExistingFolderName_ReusesShelfIdempotently()
    {
        var shell = await CreateShellAsync();
        var shelf = await _host.Library.CreateShelfAsync("SciFi");
        string folder = Path.Combine(_host.Dir, "scifi");
        string a = WriteFileIn(folder, "a.txt");
        WriteFileIn(folder, "b.txt");
        await _host.Library.ImportBookAsync(a);
        await _host.Library.AddBookToShelfAsync(shelf.Id, (await _host.Library.GetShelfAsync())[0].Id);

        await shell.ImportDroppedPathsAsync([folder]);

        Assert.Single(await _host.Library.ListShelvesAsync());
        Assert.Equal(shelf.Id, shell.Shelf.CurrentShelfId);
        Assert.Equal(2, shell.Shelf.Books.Count);
        Assert.Contains("已将 1 本书加入「SciFi」", shell.ToastMessage);
        Assert.Contains("跳过 1 本已存在", shell.ToastMessage);
    }

    [Fact]
    public async Task EmptyFolder_DoesNotCreateEmptyShelf()
    {
        var shell = await CreateShellAsync();
        string folder = Path.Combine(_host.Dir, "空目录");
        WriteFileIn(folder, "cover.jpg", "no txt");

        await shell.ImportDroppedPathsAsync([folder]);

        Assert.Empty(await _host.Library.ListShelvesAsync());
        Assert.Contains("未找到可导入的 TXT 文件", shell.ToastMessage);
    }

    [Fact]
    public async Task DroppingWhileReading_DoesNotInterruptCurrentBook()
    {
        var shell = await CreateShellAsync();
        string current = _host.WriteBook("正在阅读");
        await shell.OpenBookAsync(current);
        Assert.True(shell.IsReaderOpen);

        string folder = Path.Combine(_host.Dir, "待读");
        WriteFileIn(folder, "备选.txt");
        await shell.ImportDroppedPathsAsync([folder]);

        Assert.True(shell.IsReaderOpen);
        Assert.Equal("正在阅读", shell.Reader.BookTitle);
        Assert.Contains(await _host.Library.ListShelvesAsync(), s => s.Name == "待读");
        Assert.Contains("已新建书架「待读」并导入 1 本书", shell.ToastMessage);
    }
}
