using System.Windows.Media;
using InkReader.App.Services;
using InkReader.App.ViewModels;
using Xunit;

namespace InkReader.App.Tests;

public sealed class BookDetailAndCardSizeTests
{
    private sealed class FakeDialogService : IDialogService
    {
        public string? NextImagePath { get; set; }
        public IReadOnlyList<string> PickTxtFiles() => [];
        public string? PickImageFile() => NextImagePath;
    }

    [Fact]
    public async Task ShelfCardWidth_PersistsIndependentlyPerShelf()
    {
        using var host = await TestHost.CreateAsync();
        var store = host.CreateStore();
        var shelf = new ShelfViewModel(host.Library, new FakeDialogService(), host.Messenger, store);
        await shelf.RefreshAsync();

        var custom = await host.Library.CreateShelfAsync("悬疑");
        await shelf.RefreshAsync();

        shelf.CardWidth = ShelfViewModel.LargeCardWidth;
        if (shelf.PendingCardWidthSave is { } s1) await s1;

        await shelf.SelectShelfAsync(custom.Id);
        Assert.Equal(ShelfViewModel.DefaultCardWidth, shelf.CardWidth);
        shelf.CardWidth = 180;
        if (shelf.PendingCardWidthSave is { } s2) await s2;

        // 重建 VM 验证重启后仍独立保留
        var reloaded = new ShelfViewModel(host.Library, new FakeDialogService(), host.Messenger, host.CreateStore());
        await reloaded.RefreshAsync();
        Assert.Equal(ShelfViewModel.LargeCardWidth, reloaded.CardWidth);

        await reloaded.SelectShelfAsync(custom.Id);
        Assert.Equal(180, reloaded.CardWidth);
    }

    [Fact]
    public async Task BookDetail_SavesMetadata_LoadsToc_JumpsToChapter_AndDeletesBook()
    {
        using var host = await TestHost.CreateAsync();
        var settings = await host.CreateSettingsAsync();
        var dialog = new FakeDialogService();
        string path = host.WriteBook("详情样书");
        var imported = await host.Library.ImportBookAsync(path);
        var book = (await host.Library.FindBookByIdAsync(imported.BookId))!;

        var vm = new BookDetailViewModel(host.Library, settings, dialog, host.Messenger);
        vm.LoadBook(book, Brushes.SlateGray, "详情样书", "1千");
        if (vm.PendingTocLoad is { } tocTask) await tocTask;

        Assert.Equal(3, vm.TocItems.OfType<ChapterItemVm>().Count());

        vm.Author = "作者甲";
        vm.Description = "简介内容";
        await vm.FlushPendingMetadataAsync();

        var saved = await host.Library.FindBookByIdAsync(book.Id);
        Assert.Equal("作者甲", saved!.Author);
        Assert.Equal("简介内容", saved.Description);

        // 点击第 2 章应发送带 ChapterIndex 的 OpenBook 消息
        var ch2 = vm.TocItems.OfType<ChapterItemVm>().ElementAt(1);
        vm.OpenChapterCommand.Execute(ch2);
        Assert.Single(host.OpenBooks);
        Assert.Equal(ch2.Index, host.OpenBooks[0].ChapterIndex);

        // 更换封面取消（返回 null）时恢复默认封面，不残留旧托管文件
        string tempImg = Path.Combine(host.Dir, "cover.bmp");
        File.WriteAllBytes(tempImg, CreateMinimalBmp());
        dialog.NextImagePath = tempImg;
        await vm.ChangeCoverCommand.ExecuteAsync(null);
        string? managedPath = (await host.Library.FindBookByIdAsync(book.Id))!.CoverPath;
        Assert.NotNull(managedPath);
        Assert.True(File.Exists(managedPath));

        dialog.NextImagePath = null;
        await vm.ChangeCoverCommand.ExecuteAsync(null);
        Assert.Null((await host.Library.FindBookByIdAsync(book.Id))!.CoverPath);
        Assert.False(File.Exists(managedPath));

        // 大图预览开关
        vm.OpenCoverPreviewCommand.Execute(null);
        Assert.True(vm.IsCoverPreviewOpen);
        vm.CloseCoverPreviewCommand.Execute(null);
        Assert.False(vm.IsCoverPreviewOpen);

        // 删除书籍需二次确认
        vm.DeleteBookCommand.Execute(null);
        Assert.Single(host.Confirms);
        host.AcceptLastConfirm();
        if (vm.PendingBookDeletion is { } delTask) await delTask;
        Assert.Null(await host.Library.FindBookByIdAsync(book.Id));
        Assert.True(File.Exists(path));
    }

    private static byte[] CreateMinimalBmp()
    {
        // 1x1 24-bit BMP（58 字节）
        return
        [
            0x42, 0x4D, 0x3A, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x36, 0x00, 0x00, 0x00, 0x28, 0x00, 0x00, 0x00, 0x01, 0x00,
            0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x18, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0x13, 0x0B,
            0x00, 0x00, 0x13, 0x0B, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x33, 0x66, 0x99, 0x00,
        ];
    }
}
