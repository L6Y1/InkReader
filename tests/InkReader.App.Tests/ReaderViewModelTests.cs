using InkReader.App.Services;
using InkReader.App.ViewModels;
using InkReader.Core.IO;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>
/// 阅读页：打开、翻页、跳章、进度条与回退提示、书签和进度保存。
/// 版心设得很小，保证一章有足够多的页。使用临时数据库和临时样书。
/// </summary>
public sealed class ReaderViewModelTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();
    private readonly TtsService _tts = new();

    /// <summary>每页大约两行的小版心。</summary>
    private static PagerSpec SmallPage => TestHost.Spec(width: 240, height: 120, fontSize: 18);

    private async Task<ReaderViewModel> CreateAsync()
    {
        var settings = await _host.CreateSettingsAsync();
        return new ReaderViewModel(_host.Library, settings, _tts, _host.Messenger);
    }

    private static async Task OpenSmallAsync(ReaderViewModel vm, string path)
    {
        Assert.True(await vm.OpenBookAsync(path));
        await vm.SetPagerSpecAsync(SmallPage);
        Assert.NotNull(vm.CurrentPage);
    }

    [Fact]
    public async Task OpenBook_ShowsFirstPageWithChapterHeader()
    {
        string path = _host.WriteBook("测试书");
        var vm = await CreateAsync();

        Assert.False(vm.IsBookOpen);
        await OpenSmallAsync(vm, path);

        Assert.True(vm.IsBookOpen);
        Assert.False(vm.IsBusy);
        Assert.Equal("测试书", vm.BookTitle);
        Assert.Equal(3, vm.Chapters.Count);
        Assert.Equal(0, vm.CurrentPage!.ChapterIndex);
        Assert.Equal(0, vm.CurrentPage.PageIndex);
        Assert.Equal("第一章 启程", vm.CurrentPage.ChapterTitle);
        Assert.Equal("第一章 启程", vm.HeaderText);
        Assert.True(vm.CurrentPage.PageCount >= 3, $"小版心应有多页，实际 {vm.CurrentPage.PageCount}");
        Assert.Equal($"1 / {vm.CurrentPage.PageCount} · {vm.CurrentPage.Percent:0}%", vm.PageInfoText);
        Assert.Equal(0, vm.ProgressPercent, 6);
        Assert.Same(vm.Chapters[0], vm.SelectedChapter);
        Assert.True(vm.Chapters[0].IsCurrent);
        Assert.Contains("测试书.txt - 墨阅 InkReader", _host.OpenedTitles);
        Assert.Contains(_host.Toasts, t => t.StartsWith("索引完成"));
    }

    [Fact]
    public async Task OpenBook_MissingFile_ReportsFailureWithoutOpening()
    {
        var vm = await CreateAsync();

        Assert.False(await vm.OpenBookAsync(Path.Combine(_host.Dir, "不存在.txt")));

        Assert.False(vm.IsBookOpen);
        Assert.False(vm.IsBusy);
        Assert.Null(vm.CurrentPage);
        Assert.Contains(_host.Toasts, t => t.StartsWith("打开失败"));
        Assert.Empty(_host.OpenedTitles);
    }

    [Fact]
    public async Task NextPageCommand_AdvancesAndHidesChapterHeader()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书"));

        await vm.NextPageCommand.ExecuteAsync(null);

        Assert.Equal(0, vm.CurrentPage!.ChapterIndex);
        Assert.Equal(1, vm.CurrentPage.PageIndex);
        Assert.Equal(string.Empty, vm.HeaderText);
        Assert.StartsWith("2 / ", vm.PageInfoText);

        await vm.PrevPageCommand.ExecuteAsync(null);

        Assert.Equal(0, vm.CurrentPage!.PageIndex);
        Assert.Equal("第一章 启程", vm.HeaderText);
    }

    [Fact]
    public async Task NextPageCommand_CrossesIntoNextChapter()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书"));
        int firstChapterPages = vm.CurrentPage!.PageCount;

        for (int i = 1; i < firstChapterPages; i++)
            await vm.NextPageCommand.ExecuteAsync(null);
        await vm.NextPageCommand.ExecuteAsync(null);

        Assert.Equal(1, vm.CurrentPage!.ChapterIndex);
        Assert.Equal(0, vm.CurrentPage.PageIndex);
        Assert.Equal("第二章 风云", vm.HeaderText);
        Assert.Same(vm.Chapters[1], vm.SelectedChapter);
        Assert.True(vm.Chapters[1].IsCurrent);
        Assert.False(vm.Chapters[0].IsCurrent);
    }

    [Fact]
    public async Task GoToChapterCommand_MovesAndEstimatesPageCounts()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书"));
        Assert.EndsWith(" 页", vm.Chapters[0].PageCount);

        await vm.GoToChapterCommand.ExecuteAsync(vm.Chapters[2]);

        Assert.Equal(2, vm.CurrentPage!.ChapterIndex);
        Assert.Equal("第三章 归途", vm.CurrentPage.ChapterTitle);
        Assert.Same(vm.Chapters[2], vm.SelectedChapter);
    }

    /// <summary>
    /// 界面在 CurrentPage 变化时立刻渲染章标题（PageView.HeaderText = vm.HeaderText）。
    /// 如果 HeaderText 在 CurrentPage 之后才更新，正文已是新章、标题还停在上一个跳转过的章，
    /// 表现就是点第 7 章、正文显示第 7 章、大标题却是第 6 章。
    /// </summary>
    [Fact]
    public async Task CurrentPage通知时章标题已经是新章的()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书"));

        var headings = new List<string>();
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ReaderViewModel.CurrentPage))
                headings.Add(vm.HeaderText);
        }

        vm.PropertyChanged += OnChanged;
        try
        {
            await vm.GoToChapterCommand.ExecuteAsync(vm.Chapters[2]);
        }
        finally
        {
            vm.PropertyChanged -= OnChanged;
        }

        Assert.NotEmpty(headings);
        Assert.Equal("第三章 归途", headings[^1]);
        Assert.Equal("第三章 归途", vm.ChapterTitle);   // 顶栏的章节名
    }

    [Fact]
    public async Task SelectedChapter_SetByInterface_JumpsToChapter()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书"));

        // 界面通过双向绑定写这个属性，跳章是异步的
        vm.SelectedChapter = vm.Chapters[1];
        await (vm.PendingChapterJump ?? Task.CompletedTask);

        Assert.Equal(1, vm.CurrentPage!.ChapterIndex);
    }

    [Fact]
    public async Task SeekToPercentCommand_ShowsJumpBackAndJumpBackReturns()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书", paragraphsPerChapter: 12));
        Assert.False(vm.JumpBackVisible);

        await vm.SeekToPercentCommand.ExecuteAsync(50.0);

        Assert.Equal(1, vm.CurrentPage!.ChapterIndex);   // 三章等长，50% 落在第二章
        Assert.Equal(vm.CurrentPage.Percent, vm.ProgressPercent, 6);

        // 落点是目标所在那一页的页首，所以百分比会比 50% 略小：页首到页尾应覆盖 50%
        var landed = vm.CurrentPage;
        double pageWidth = landed.Slice.Text.Length * 100.0 / vm.Session.Book!.Index.TotalChars;
        Assert.True(
            vm.ProgressPercent <= 50.0 && vm.ProgressPercent + pageWidth > 50.0,
            $"落点应覆盖 50%：页首 {vm.ProgressPercent:0.##}%，页宽 {pageWidth:0.##}%");
        Assert.True(vm.JumpBackVisible);
        Assert.StartsWith("回到第一章", vm.JumpBackText);

        await vm.JumpBackCommand.ExecuteAsync(null);

        Assert.Equal(0, vm.CurrentPage!.ChapterIndex);
        Assert.Equal(0, vm.CurrentPage.PageIndex);
        Assert.False(vm.JumpBackVisible);
    }

    [Fact]
    public async Task SeekToPercentCommand_SamePage_HidesJumpBack()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书"));

        await vm.SeekToPercentCommand.ExecuteAsync(0.0);

        Assert.False(vm.JumpBackVisible);
        Assert.Equal(0, vm.CurrentPage!.PageIndex);
    }

    [Fact]
    public async Task JumpBackHint_DisappearsAfterPaging()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书", paragraphsPerChapter: 12));
        await vm.SeekToPercentCommand.ExecuteAsync(50.0);
        Assert.True(vm.JumpBackVisible);

        await vm.NextPageCommand.ExecuteAsync(null);

        Assert.False(vm.JumpBackVisible);
    }

    [Fact]
    public async Task DragPreview_ShowsTargetPercentInPageInfo()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书"));
        string before = vm.PageInfoText;

        vm.BeginSeekCommand.Execute(null);
        Assert.True(vm.IsDraggingProgress);
        vm.PreviewSeek(73.4);
        Assert.Equal("目标 73%", vm.PageInfoText);

        // 取消拖动（没有给出目标百分比）：回到原来的页码
        await vm.CommitSeekCommand.ExecuteAsync(null);
        Assert.False(vm.IsDraggingProgress);
        Assert.Equal(before, vm.PageInfoText);
        Assert.Equal(0, vm.CurrentPage!.PageIndex);
    }

    [Fact]
    public async Task SetPagerSpecAsync_ChangedLayout_KeepsReadingPosition()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书"));
        await vm.NextPageCommand.ExecuteAsync(null);
        await vm.NextPageCommand.ExecuteAsync(null);
        long offset = vm.CurrentPage!.GlobalOffset;
        int pagesBefore = vm.CurrentPage.PageCount;

        await vm.SetPagerSpecAsync(TestHost.Spec(width: 900, height: 700, fontSize: 18));

        // 版心变大后分页位置会移动：停在与原来同一个字符所在的那一页
        var page = vm.CurrentPage!;
        Assert.Equal(0, page.ChapterIndex);
        Assert.InRange(offset, page.GlobalOffset, page.GlobalOffset + page.Slice.Text.Length);
        Assert.True(page.PageCount < pagesBefore, "版心变大后页数应减少");
    }

    [Fact]
    public async Task AddBookmarkCommand_AddsBookmarkForCurrentPage()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书"));
        await vm.NextPageCommand.ExecuteAsync(null);
        long offset = vm.CurrentPage!.GlobalOffset;

        await vm.AddBookmarkCommand.ExecuteAsync(null);

        var bookmark = Assert.Single(vm.Bookmarks);
        Assert.Equal("第一章 启程", bookmark.Title);
        Assert.Equal(offset, bookmark.GlobalOffset);
        Assert.Contains(" · ", bookmark.Meta);
        Assert.Contains("已在当前位置添加书签", _host.Toasts);

        await vm.RemoveBookmarkCommand.ExecuteAsync(bookmark);
        Assert.Empty(vm.Bookmarks);
    }

    [Fact]
    public async Task JumpToBookmarkCommand_SeeksToBookmark()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书"));
        await vm.NextPageCommand.ExecuteAsync(null);
        await vm.AddBookmarkCommand.ExecuteAsync(null);
        await vm.SeekToPercentCommand.ExecuteAsync(100.0);
        Assert.NotEqual(0, vm.CurrentPage!.ChapterIndex);

        await vm.JumpToBookmarkCommand.ExecuteAsync(vm.Bookmarks[0]);

        Assert.Equal(0, vm.CurrentPage!.ChapterIndex);
        Assert.Equal(1, vm.CurrentPage.PageIndex);
        Assert.False(vm.JumpBackVisible);
        // 跳书签只换位置，不留高亮（BUG-06）
        Assert.Equal(-1, vm.CurrentPage.HighlightStart);
        Assert.Equal(0, vm.CurrentPage.HighlightLength);
    }

    [Fact]
    public async Task CloseBookAsync_SavesProgressAndClearsThePage()
    {
        string path = _host.WriteBook("书");
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, path);
        await vm.GoToChapterCommand.ExecuteAsync(vm.Chapters[1]);
        await vm.NextPageCommand.ExecuteAsync(null);
        long expected = vm.CurrentPage!.GlobalOffset;
        long bookId = (await _host.Library.GetShelfAsync()).Single().Id;

        await vm.CloseBookAsync();

        Assert.False(vm.IsBookOpen);
        Assert.Null(vm.CurrentPage);
        Assert.Empty(vm.Chapters);
        Assert.Equal(string.Empty, vm.PageInfoText);

        var saved = await _host.Library.LoadProgressAsync(bookId);
        Assert.NotNull(saved);
        var book = BookLoader.Open(path);
        long savedGlobal = book.Index.Chapters[saved!.ChapterIndex].CharOffset + saved.ChapterCharOffset;
        Assert.Equal(expected, savedGlobal);
        Assert.InRange(saved.Percent, 0, 100);
    }

    [Fact]
    public async Task OpenBook_Again_ResumesSavedPosition()
    {
        string path = _host.WriteBook("书", paragraphsPerChapter: 12);
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, path);
        await vm.GoToChapterCommand.ExecuteAsync(vm.Chapters[2]);
        await vm.NextPageCommand.ExecuteAsync(null);
        long expected = vm.CurrentPage!.GlobalOffset;
        await vm.CloseBookAsync();

        await OpenSmallAsync(vm, path);

        Assert.Equal(2, vm.CurrentPage!.ChapterIndex);
        Assert.Equal(1, vm.CurrentPage.PageIndex);
        Assert.Equal(expected, vm.CurrentPage.GlobalOffset);
        // 恢复进度只是定位；留在页首的 1 个字高亮看起来像第一个字被选中（BUG-06）
        Assert.Equal(-1, vm.CurrentPage.HighlightStart);
        Assert.Equal(0, vm.CurrentPage.HighlightLength);
    }

    [Fact]
    public async Task OpenBook_OtherBook_DoesNotKeepThePreviousPosition()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("甲"));
        await vm.SeekToPercentCommand.ExecuteAsync(80.0);
        Assert.NotEqual(0, vm.CurrentPage!.ChapterIndex);

        await OpenSmallAsync(vm, _host.WriteBook("乙"));

        Assert.Equal("乙", vm.BookTitle);
        Assert.Equal(0, vm.CurrentPage!.ChapterIndex);
        Assert.Equal(0, vm.CurrentPage.PageIndex);
        Assert.False(vm.JumpBackVisible);
    }

    [Fact]
    public async Task RapidChapterJumps_EndOnTheLastRequestedChapter()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书", paragraphsPerChapter: 12));

        // 连续三次跳章，中间不等待上一次完成。命令本身不允许并发执行，
        // 所以这里直接调用会话，检查的是显示出来的位置是最后一次操作的位置
        Task first = vm.Session.GoToChapterAsync(1);
        Task second = vm.Session.GoToChapterAsync(2);
        Task third = vm.Session.GoToChapterAsync(0);
        await Task.WhenAll(first, second, third);

        Assert.Equal(0, vm.CurrentPage!.ChapterIndex);
        Assert.Equal("第一章 启程", vm.CurrentPage.ChapterTitle);
        Assert.Same(vm.Chapters[0], vm.SelectedChapter);
    }

    [Fact]
    public async Task PageTurnRightAfterSeek_KeepsTheSeekThenAdvancesOnce()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书", paragraphsPerChapter: 12));

        // 跳到中点后立刻翻页，再翻一页，核对定位没有被翻页丢掉、也没有多翻
        await vm.SeekToPercentCommand.ExecuteAsync(60.0);
        Assert.Equal(1, vm.CurrentPage!.ChapterIndex);

        await vm.NextPageCommand.ExecuteAsync(null);
        var mid = vm.CurrentPage!;

        await vm.NextPageCommand.ExecuteAsync(null);
        var end = vm.CurrentPage!;

        // 只前进一页：同章的下一页，或者正好是下一章的第一页（跨章是正常翻页）
        bool sameChapterNext = end.ChapterIndex == mid.ChapterIndex && end.PageIndex == mid.PageIndex + 1;
        bool nextChapterFirst = end.ChapterIndex == mid.ChapterIndex + 1 && end.PageIndex == 0;
        Assert.True(sameChapterNext || nextChapterFirst,
            $"应前进一页，实际从第 {mid.ChapterIndex + 1} 章第 {mid.PageIndex + 1} 页"
            + $"到第 {end.ChapterIndex + 1} 章第 {end.PageIndex + 1} 页");
        Assert.True(end.Percent > mid.Percent, "翻页后进度应前进");
        Assert.False(vm.JumpBackVisible);
    }

    [Fact]
    public async Task DrawerCommands_RequestTheMatchingTab()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书"));

        vm.OpenBookmarksCommand.Execute(null);
        vm.OpenSearchCommand.Execute(null);
        vm.OpenSettingsCommand.Execute(null);

        Assert.Equal(
            new[] { DrawerTab.Bookmarks, DrawerTab.Search, DrawerTab.Settings },
            _host.Drawers.Select(d => d.Tab).ToArray());
        // 顶栏设置按钮打开设置页签首页，不带二级面板参数
        Assert.All(_host.Drawers, d => Assert.Null(d.SettingsPage));
    }

    [Fact]
    public async Task OpenVoiceSettingsCommand_RequestsSettingsVoicePage()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书"));

        vm.OpenVoiceSettingsCommand.Execute(null);

        Assert.Equal(new Messages.OpenDrawer(DrawerTab.Settings, "voice"), _host.Drawers.Last());
    }

    [Fact]
    public async Task BackToShelfCommand_SendsBackToShelf()
    {
        var vm = await CreateAsync();
        await OpenSmallAsync(vm, _host.WriteBook("书"));

        vm.BackToShelfCommand.Execute(null);

        Assert.Equal(1, _host.BackToShelfCount);
    }

    [Theory]
    [InlineData("  甲\r\n乙　　丙  ", "甲\r\n乙 丙")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public static void CollapseSpaces_FlattensRunsOfSpaces(string? text, string expected)
        => Assert.Equal(expected, ReaderViewModel.CollapseSpaces(text!));

    public void Dispose()
    {
        _tts.Dispose();
        _host.Dispose();
    }
}
