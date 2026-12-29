using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.App.ViewModels;
using InkReader.Data.Models;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>书架：列表、筛选、继续阅读卡片和命令发出的消息。</summary>
public sealed class ShelfViewModelTests : IDisposable
{
    private sealed class NoPickDialog : IDialogService
    {
        public IReadOnlyList<string> PickTxtFiles() => [];
    }

    private sealed class PickDialog(params string[] paths) : IDialogService
    {
        public IReadOnlyList<string> PickTxtFiles() => paths;
    }

    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();

    public void Dispose() => _host.Dispose();

    private ShelfViewModel CreateShelf(IDialogService? dialog = null)
        => new(_host.Library, dialog ?? new NoPickDialog(), _host.Messenger);

    /// <summary>登记两本书：第一本读到 40%，第二本未读。</summary>
    private async Task<(BookRecord Reading, BookRecord Unread)> SeedAsync()
    {
        string a = _host.WriteBook("甲书");
        string b = _host.WriteBook("乙书");
        var (ctxA, idA, _) = await _host.Library.OpenBookAsync(a);
        var (_, idB, _) = await _host.Library.OpenBookAsync(b);
        await _host.Library.SaveProgressAsync(idA, new ProgressSnapshot(1, 10, 40, DateTimeOffset.Now));

        var shelf = await _host.Library.GetShelfAsync();
        return (shelf.First(bk => bk.Id == idA), shelf.First(bk => bk.Id == idB));
    }

    [Fact]
    public async Task RefreshAsync_ListsBooksAndBuildsContinueCard()
    {
        var (reading, _) = await SeedAsync();
        var shelf = CreateShelf();

        await shelf.RefreshAsync();

        Assert.Equal(2, shelf.Books.Count);
        Assert.Contains(shelf.Books, b => b.Title == "甲书");
        Assert.Contains(shelf.Books, b => b.Title == "乙书");
        Assert.Equal("· 2 本", shelf.ShelfCountText);
        Assert.False(shelf.IsEmpty);

        // 只有读到一半的书才出现在继续阅读卡片上
        Assert.True(shelf.HasContinue);
        Assert.Equal("甲书", shelf.Continue!.Title);
        Assert.Equal("40%", shelf.Continue.PercentText);
        Assert.Equal(40, shelf.Continue.Percent, 6);
        Assert.Equal(reading.Id, shelf.Continue.Book.Id);
        Assert.StartsWith("上次读到 ", shelf.Continue.Meta);
    }

    [Fact]
    public async Task RefreshAsync_NoBookInProgress_HidesContinueCard()
    {
        string path = _host.WriteBook("丙书");
        await _host.Library.OpenBookAsync(path);
        var shelf = CreateShelf();

        await shelf.RefreshAsync();

        Assert.Null(shelf.Continue);
        Assert.False(shelf.HasContinue);
        Assert.Single(shelf.Books);
        Assert.Equal("未读", shelf.Books[0].Subtitle);
    }

    [Fact]
    public async Task RefreshAsync_EmptyShelf_ShowsEmptyState()
    {
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        Assert.Empty(shelf.Books);
        Assert.True(shelf.IsEmpty);
        Assert.Equal("书架还是空的，导入一本 TXT 开始阅读", shelf.EmptyText);
        Assert.Equal("· 0 本", shelf.ShelfCountText);
    }

    [Fact]
    public async Task Filter_NarrowsTheListCaseInsensitively()
    {
        await SeedAsync();
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        shelf.Filter = "甲";
        Assert.Equal("甲书", Assert.Single(shelf.Books).Title);
        Assert.Equal("· 1 本", shelf.ShelfCountText);
        Assert.False(shelf.IsEmpty);

        shelf.Filter = "   ";
        Assert.Equal(2, shelf.Books.Count);
    }

    [Fact]
    public async Task Filter_NoMatch_ShowsNoMatchState()
    {
        await SeedAsync();
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        shelf.Filter = "不存在的书名";

        Assert.Empty(shelf.Books);
        Assert.True(shelf.IsEmpty);
        Assert.Equal("没有匹配的书籍", shelf.EmptyText);
    }

    [Fact]
    public async Task OpenBookCommand_SendsOpenBookMessage()
    {
        var (_, unread) = await SeedAsync();
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        shelf.OpenBookCommand.Execute(shelf.Books.Single(b => b.Book.Id == unread.Id));

        var message = Assert.Single(_host.OpenBooks);
        Assert.Equal(unread.FilePath, message.FilePath);
    }

    [Fact]
    public async Task OpenBookCommand_WithoutBook_SendsNothing()
    {
        var shelf = CreateShelf();
        shelf.OpenBookCommand.Execute(null);
        Assert.Empty(_host.OpenBooks);
    }

    [Fact]
    public async Task ContinueReadingCommand_OpensTheBookInProgress()
    {
        var (reading, _) = await SeedAsync();
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        shelf.ContinueReadingCommand.Execute(null);

        Assert.Equal(reading.FilePath, Assert.Single(_host.OpenBooks).FilePath);
    }

    [Fact]
    public async Task ContinueReadingCommand_NoBookInProgress_SendsNothing()
    {
        var shelf = CreateShelf();
        shelf.ContinueReadingCommand.Execute(null);
        Assert.Empty(_host.OpenBooks);
    }

    [Fact]
    public async Task ImportCommand_PickedFile_SendsOpenBookMessage()
    {
        string path = _host.WriteBook("丁书");
        var shelf = CreateShelf(new PickDialog(path));

        shelf.ImportCommand.Execute(null);

        Assert.Equal(path, Assert.Single(_host.OpenBooks).FilePath);
    }

    [Fact]
    public async Task ImportCommand_DialogCancelled_SendsNothing()
    {
        var shelf = CreateShelf();
        shelf.ImportCommand.Execute(null);
        Assert.Empty(_host.OpenBooks);
        Assert.Empty(_host.ImportFiles);
    }

    [Fact]
    public async Task ImportCommand_MultiplePickedFiles_SendsImportFilesMessage()
    {
        string a = _host.WriteBook("戊书");
        string b = _host.WriteBook("己书");
        var shelf = CreateShelf(new PickDialog(a, b));

        shelf.ImportCommand.Execute(null);

        Assert.Empty(_host.OpenBooks);
        var message = Assert.Single(_host.ImportFiles);
        Assert.Equal([a, b], message.Paths);
    }

    [Fact]
    public async Task ImportCommand_WhileBusy_DoesNotOpenDialogOrSendMessage()
    {
        string a = _host.WriteBook("庚书");
        var shelf = CreateShelf(new PickDialog(a));
        shelf.IsBusy = true;

        shelf.ImportCommand.Execute(null);

        Assert.Empty(_host.OpenBooks);
        Assert.Empty(_host.ImportFiles);
    }

    [Fact]
    public async Task DeleteBookCommand_AsksConfirmThenDeletesFromLibraryAndNotifies()
    {
        var (_, unread) = await SeedAsync();
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        shelf.DeleteBookCommand.Execute(shelf.Books.Single(b => b.Book.Id == unread.Id));
        Assert.Empty(_host.Toasts);
        var confirm = Assert.Single(_host.Confirms);
        Assert.Equal("从书库删除《乙书》？", confirm.Title);
        Assert.Equal("删除", confirm.OkText);

        _host.AcceptLastConfirm();
        await shelf.PendingBookDeletion!;

        Assert.Equal("甲书", Assert.Single(shelf.Books).Title);
        Assert.DoesNotContain(await _host.Library.GetShelfAsync(), b => b.Id == unread.Id);
        Assert.Contains("已从书库删除《乙书》", _host.Toasts);
    }

    [Fact]
    public async Task DeleteBookCommand_WithoutBook_DoesNothing()
    {
        await SeedAsync();
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        shelf.DeleteBookCommand.Execute(null);

        Assert.Equal(2, shelf.Books.Count);
        Assert.Empty(_host.Toasts);
        Assert.Empty(_host.Confirms);
    }

    [Theory]
    [InlineData("书名.txt", "书名")]
    [InlineData("书名.TXT", "书名")]
    [InlineData("书名.txt.bak", "书名.txt.bak")]
    [InlineData("notes.txt", "notes")]
    public void DisplayTitle_StripsOnlyTheTxtExtension(string title, string expected)
        => Assert.Equal(expected, ShelfViewModel.DisplayTitle(title));

    [Theory]
    [InlineData(9500, "9.5千")]
    [InlineData(10000, "1万")]
    [InlineData(123456, "12万")]
    [InlineData(2500, "2.5千")]
    public void WordCountShort_UsesWanAndQian(long chars, string expected)
        => Assert.Equal(expected, ShelfViewModel.WordCountShort(chars));

    [Theory]
    [InlineData(9999, "9999字")]
    [InlineData(10000, "1万字")]
    [InlineData(12345, "1.2万字")]
    public void WordCount_UsesWanAndZi(long chars, string expected)
        => Assert.Equal(expected, ShelfViewModel.WordCount(chars));
}
