using System.Text;
using InkReader.App.Services;
using InkReader.App.ViewModels;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>目录卷分组（CHG-20261221-03）：分组行构建、折叠 / 展开、当前章选中同步、书签卷名前缀。</summary>
public sealed class TocGroupsTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();
    private readonly TtsService _tts = new();

    private async Task<ReaderViewModel> OpenAsync(string text)
    {
        string path = Path.Combine(_host.Dir, Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        var settings = await _host.CreateSettingsAsync();
        var vm = new ReaderViewModel(_host.Library, settings, _tts, _host.Messenger);
        Assert.True(await vm.OpenBookAsync(path));
        await vm.SetPagerSpecAsync(TestHost.Spec(width: 700, height: 600, fontSize: 18));
        Assert.NotNull(vm.CurrentPage);
        return vm;
    }

    private static string Chapter(string title, string body = "正文内容。")
        => title + "\n" + body + "\n\n";

    private const string VolumeBook =
        "第一卷 雾起\n\n" +
        "第一章 甲\n正文一。\n\n" +
        "第二章 乙\n正文二。\n\n" +
        "第二卷 山雨\n\n" +
        "第三章 丙\n正文三。\n\n" +
        "第四章 丁\n正文四。\n\n" +
        "第三卷 长夜\n\n" +
        "第五章 戊\n正文五。\n";

    [Fact]
    public async Task VolumeBook_BuildsGroupsAndRows_WithChaptersInFileOrder()
    {
        var vm = await OpenAsync(VolumeBook);

        Assert.Equal(5, vm.Chapters.Count);
        Assert.Equal(new[] { "第一卷 雾起", "第二卷 山雨", "第三卷 长夜" },
            vm.TocGroups.Select(g => g.Title).ToArray());
        Assert.Equal(new[] { 0, 2, 4 }, vm.TocGroups.Select(g => g.StartChapter).ToArray());
        Assert.Equal(new[] { 2, 2, 1 }, vm.TocGroups.Select(g => g.ChapterCount).ToArray());
        Assert.All(vm.TocGroups, g => Assert.True(g.IsExpanded));

        // TocItems：卷头 + 章节交替平铺在一层列表里，没有额外补白行
        Assert.Equal(8, vm.TocItems.Count);
        Assert.IsType<TocGroupVm>(vm.TocItems[0]);
        Assert.Same(vm.Chapters[0], vm.TocItems[1]);
        Assert.Same(vm.Chapters[1], vm.TocItems[2]);
        Assert.IsType<TocGroupVm>(vm.TocItems[3]);
        Assert.Same(vm.Chapters[2], vm.TocItems[4]);
        Assert.Same(vm.Chapters[3], vm.TocItems[5]);
        Assert.IsType<TocGroupVm>(vm.TocItems[6]);
        Assert.Same(vm.Chapters[4], vm.TocItems[7]);
    }

    [Fact]
    public async Task FlatBook_HasNoGroups_AndRowsAreChaptersOnly()
    {
        var vm = await OpenAsync(Chapter("第一章 甲") + Chapter("第二章 乙") + Chapter("第三章 丙"));

        Assert.Empty(vm.TocGroups);
        Assert.Equal(3, vm.TocItems.Count);
        Assert.All(vm.TocItems, item => Assert.IsType<ChapterItemVm>(item));
        Assert.Same(vm.Chapters[0], vm.TocItems[0]);
    }

    [Fact]
    public async Task ToggleGroup_CollapsesAndExpandsRows_WithoutChangingReadingPosition()
    {
        var vm = await OpenAsync(VolumeBook);
        await vm.GoToChapterCommand.ExecuteAsync(vm.Chapters[2]);   // 第二卷 第三章
        var position = (vm.CurrentPage!.ChapterIndex, vm.CurrentPage.PageIndex);

        var group = vm.TocGroups[1];
        vm.ToggleTocGroupCommand.Execute(group);

        Assert.False(group.IsExpanded);
        Assert.True(group.IsCollapsed);
        Assert.Equal(6, vm.TocItems.Count);
        Assert.DoesNotContain(vm.Chapters[2], vm.TocItems);
        Assert.DoesNotContain(vm.Chapters[3], vm.TocItems);
        Assert.Contains(vm.Chapters[0], vm.TocItems);
        Assert.Null(vm.SelectedChapter);
        Assert.True(vm.Chapters[2].IsCurrent);
        Assert.Equal(position, (vm.CurrentPage!.ChapterIndex, vm.CurrentPage.PageIndex));

        vm.ToggleTocGroupCommand.Execute(group);

        Assert.True(group.IsExpanded);
        Assert.False(group.IsCollapsed);
        Assert.Equal(8, vm.TocItems.Count);
        Assert.Same(vm.Chapters[2], vm.TocItems[4]);
        Assert.Same(vm.Chapters[2], vm.SelectedChapter);
    }

    [Fact]
    public async Task CollapsingOtherGroup_KeepsCurrentSelection()
    {
        var vm = await OpenAsync(VolumeBook);
        await vm.GoToChapterCommand.ExecuteAsync(vm.Chapters[2]);

        vm.ToggleTocGroupCommand.Execute(vm.TocGroups[0]);

        Assert.Same(vm.Chapters[2], vm.SelectedChapter);
        Assert.True(vm.Chapters[2].IsCurrent);
        Assert.Equal(6, vm.TocItems.Count);
    }

    [Fact]
    public async Task TocRows_HaveNoSpacerRows_WhenAllGroupsCollapsed_AndExpandRestoresOrder()
    {
        var vm = await OpenAsync(VolumeBook);
        foreach (var group in vm.TocGroups) vm.ToggleTocGroupCommand.Execute(group);

        // 全部收起后只剩卷头行：不插入任何顶部 / 末尾补白，列表长度就是行高之和
        Assert.Equal(3, vm.TocItems.Count);
        Assert.All(vm.TocItems, item => Assert.IsType<TocGroupVm>(item));
        Assert.All(vm.TocGroups, g => Assert.False(g.IsExpanded));

        // 展开中间一卷：章节行插回该卷头之后、后续卷头之前
        vm.ToggleTocGroupCommand.Execute(vm.TocGroups[1]);
        Assert.Equal(5, vm.TocItems.Count);   // 三行卷头 + 第二卷两章
        Assert.Same(vm.TocGroups[0], vm.TocItems[0]);
        Assert.Same(vm.TocGroups[1], vm.TocItems[1]);
        Assert.Same(vm.Chapters[2], vm.TocItems[2]);
        Assert.Same(vm.Chapters[3], vm.TocItems[3]);
        Assert.Same(vm.TocGroups[2], vm.TocItems[4]);
    }

    [Fact]
    public async Task ReopenBook_ResetsCollapseState()
    {
        var vm = await OpenAsync(VolumeBook);
        string path = Path.Combine(_host.Dir, "reopen.txt");
        File.WriteAllText(path, VolumeBook, new UTF8Encoding(false));
        Assert.True(await vm.OpenBookAsync(path));
        vm.ToggleTocGroupCommand.Execute(vm.TocGroups[0]);
        Assert.Equal(6, vm.TocItems.Count);

        await vm.CloseBookAsync();
        Assert.Empty(vm.TocItems);
        Assert.Empty(vm.TocGroups);

        Assert.True(await vm.OpenBookAsync(path));
        Assert.All(vm.TocGroups, g => Assert.True(g.IsExpanded));
        Assert.Equal(3, vm.TocGroups.Count);
        Assert.Equal(8, vm.TocItems.Count);
    }

    [Fact]
    public async Task Bookmark_InExplicitVolume_UsesQualifiedTitle()
    {
        var vm = await OpenAsync(VolumeBook);
        await vm.GoToChapterCommand.ExecuteAsync(vm.Chapters[2]);   // 第二卷 · 第三章 丙
        await vm.AddBookmarkCommand.ExecuteAsync(null);

        var bookmark = Assert.Single(vm.Bookmarks);
        Assert.Equal("第二卷 山雨 · 第三章 丙", bookmark.Title);
    }

    [Fact]
    public async Task Bookmark_InImplicitGroup_AndFlatBook_KeepsPlainTitle()
    {
        string partial =
            "第一章 未分卷\n正文。\n\n" +
            "第一卷 正卷\n\n" +
            "第二章 卷一\n正文。\n";
        var vm = await OpenAsync(partial);
        Assert.True(vm.TocGroups[0].IsImplicit);
        Assert.Equal("未分卷", vm.TocGroups[0].Title);

        await vm.AddBookmarkCommand.ExecuteAsync(null);
        Assert.Equal("第一章 未分卷", Assert.Single(vm.Bookmarks).Title);

        await vm.GoToChapterCommand.ExecuteAsync(vm.Chapters[1]);
        await vm.AddBookmarkCommand.ExecuteAsync(null);
        Assert.Equal("第一卷 正卷 · 第二章 卷一", vm.Bookmarks[1].Title);
    }

    [Fact]
    public async Task DuplicateTitles_AreAllKept_AsSeparateRowsAndJumpTargets()
    {
        string text =
            "第一卷 甲\n\n" +
            Chapter("第一章 无题", "第一份正文。") +
            Chapter("番外", "第二份正文。") +
            Chapter("番外", "第三份正文。") +
            Chapter("第一章 无题", "第四份正文。");
        var vm = await OpenAsync(text);

        Assert.Equal(4, vm.Chapters.Count);
        Assert.Equal(new[] { "第一章 无题", "番外", "番外", "第一章 无题" },
            vm.Chapters.Select(c => c.Title).ToArray());
        Assert.Equal(4, vm.Chapters.Select(c => c.Index).Distinct().Count());

        vm.SelectedChapter = vm.Chapters[2];
        await vm.PendingChapterJump!;
        Assert.Equal(2, vm.CurrentPage!.ChapterIndex);
        Assert.Contains("第三份正文", vm.CurrentPage.Slice.Text);
    }

    public void Dispose()
    {
        _tts.Dispose();
        _host.Dispose();
    }
}
