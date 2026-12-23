using System.Text;
using InkReader.App.Services;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.Core.Rules;
using InkReader.Core.Toc;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>
/// 目录规则与阅读联动（CHG-20261223-01）：
/// 打开书时按「全局 + 本书规则」建立索引与缓存指纹；修改目录规则后后台重建当前书索引，
/// 保持原文阅读位置、重映射书签、刷新目录并清空搜索结果；本书规则只对当前书生效且优先于全局规则。
/// </summary>
public sealed class ReaderTocRulesTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();
    private readonly TtsService _tts = new();

    public void Dispose() => _host.Dispose();

    private string WriteBracketBook(string name)
    {
        string path = Path.Combine(_host.Dir, name + ".txt");
        var sb = new StringBuilder();
        for (int c = 1; c <= 3; c++)
        {
            if (c > 1) sb.AppendLine();
            sb.AppendLine($"【{c}】{(c == 1 ? "起风" : c == 2 ? "落雨" : "归人")}");
            for (int p = 0; p < 5; p++)
                sb.AppendLine($"第{c}章第{p + 1}段，晨雾未散，少年{c}缓步而行，村落升起炊烟，他抬头看见云层聚拢。");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    private static TocRule BracketRule(string id, string template, string name = "方括号章节") => new()
    {
        Id = id,
        Name = name,
        Kind = TocRuleKind.Chapter,
        Pattern = @"^【(?<num>\d+)】(?<title>.+)$",
        TitleTemplate = template,
        Enabled = true,
        Origin = RuleOrigin.Custom,
    };

    private async Task<(ReaderViewModel Reader, SettingsViewModel Settings)> CreateReaderAsync()
    {
        var settings = await _host.CreateSettingsAsync();
        var reader = new ReaderViewModel(_host.Library, settings, _tts, _host.Messenger);
        return (reader, settings);
    }

    private static string[] Titles(ReaderViewModel reader)
        => reader.Chapters.Select(c => c.Title).ToArray();

    [Fact]
    public async Task 打开书时应用全局目录规则_缓存按规则指纹失效重建()
    {
        string path = WriteBracketBook("格式书");
        var (reader, settings) = await CreateReaderAsync();
        var toc = settings.Toc;

        // 默认内置规则识别不到【N】标题：无题书 → 虚拟分章「全文」
        Assert.True(await reader.OpenBookAsync(path));
        Assert.Equal("全文", Assert.Single(reader.Chapters).Title);
        Assert.True(toc.HasBook);
        Assert.Equal("已识别 1 章 · 0 卷", toc.BookSummaryText);
        Assert.Equal("章节 · 未命中", toc.GlobalRules.First(r => r.Rule.Id == BuiltinTocRules.ChineseChapterId).Meta);
        await reader.CloseBookAsync();

        // 新建全局自建规则：识别【N】标题并套用模板
        await toc.SaveRuleAsync(null, BracketRule("toc.custom.bracket", "第${num}章 ${title}"), RuleScope.Global);
        Assert.Contains("规则已保存", _host.Toasts);
        Assert.Null(reader.PendingTocRebuild);   // 未打开书：不触发重建

        Assert.True(await reader.OpenBookAsync(path));
        Assert.Equal(new[] { "第1章 起风", "第2章 落雨", "第3章 归人" }, Titles(reader));
        Assert.Equal("已识别 3 章 · 0 卷", toc.BookSummaryText);
        Assert.Equal("章节 · 未命中", toc.GlobalRules.First(r => r.Rule.Id == BuiltinTocRules.ChineseChapterId).Meta);
        Assert.Equal("章节 · 已识别 3 章", toc.GlobalRules.First(r => r.Rule.Id == "toc.custom.bracket").Meta);
        await reader.CloseBookAsync();

        // 同样的规则再打开：命中缓存（指纹未变）
        _host.ClearToasts();
        Assert.True(await reader.OpenBookAsync(path));
        Assert.Contains(_host.Toasts, t => t.Contains("章节索引缓存命中", StringComparison.Ordinal));
        Assert.Equal(new[] { "第1章 起风", "第2章 落雨", "第3章 归人" }, Titles(reader));
        await reader.CloseBookAsync();

        // 修改规则模板 → 旧缓存按指纹失效并重建，标题按新模板生成
        var rule = toc.GlobalRules.First(r => r.Rule.Id == "toc.custom.bracket").Rule;
        var updated = rule.Clone();
        updated.TitleTemplate = "第${num}回 ${title}";
        _host.ClearToasts();
        await toc.SaveRuleAsync(rule, updated, RuleScope.Global);
        _host.ClearToasts();
        Assert.True(await reader.OpenBookAsync(path));
        Assert.Equal(new[] { "第1回 起风", "第2回 落雨", "第3回 归人" }, Titles(reader));
        Assert.Contains(_host.Toasts, t => t.StartsWith("索引完成", StringComparison.Ordinal));
        Assert.DoesNotContain(_host.Toasts, t => t.Contains("章节索引缓存命中", StringComparison.Ordinal));
        await reader.CloseBookAsync();
    }

    [Fact]
    public async Task 本书目录规则只对当前书生效且优先于全局规则_重开后保留()
    {
        string pathA = WriteBracketBook("本书规则甲");
        string pathB = WriteBracketBook("本书规则乙");
        var (reader, settings) = await CreateReaderAsync();
        var toc = settings.Toc;
        await toc.SaveRuleAsync(null, BracketRule("toc.custom.global", "第${num}章 ${title}", "全局方括号"), RuleScope.Global);

        // 书 A：全局规则生效
        Assert.True(await reader.OpenBookAsync(pathA));
        Assert.Equal(new[] { "第1章 起风", "第2章 落雨", "第3章 归人" }, Titles(reader));

        // 在本书页签新建规则（仅当前书，命中第 2 章且优先于全局规则）
        toc.IsBookTab = true;
        toc.NewRuleCommand.Execute(null);
        Assert.True(toc.Editor.IsScopeBook);
        toc.Editor.Name = "本书第二章";
        toc.Editor.Pattern = @"^【2】(?<title>.+)$";
        toc.Editor.TitleTemplate = "本书章 · ${title}";
        Assert.True(await toc.Editor.SaveAsync());
        var pending = reader.PendingTocRebuild;
        Assert.NotNull(pending);
        await pending!;

        Assert.Equal(new[] { "第1章 起风", "本书章 · 落雨", "第3章 归人" }, Titles(reader));
        Assert.True(toc.BookRules[0].ShowBookTag);
        Assert.Equal("章节 · 未命中", toc.GlobalRules.First(r => r.Rule.Id == BuiltinTocRules.ChineseChapterId).Meta);
        Assert.Equal("章节 · 已识别 2 章", toc.GlobalRules.First(r => r.Rule.Id == "toc.custom.global").Meta);
        Assert.Equal("章节 · 已识别 1 章", toc.BookRules[0].Meta);
        await reader.CloseBookAsync();

        // 书 B：不加载书 A 的本书规则，只按全局规则识别
        Assert.True(await reader.OpenBookAsync(pathB));
        Assert.Equal(new[] { "第1章 起风", "第2章 落雨", "第3章 归人" }, Titles(reader));
        Assert.Empty(toc.BookRules);
        Assert.Equal("本书规则乙", toc.BookTitle);
        await reader.CloseBookAsync();

        // 再打开书 A：本书规则随书载入并继续优先生效
        Assert.True(await reader.OpenBookAsync(pathA));
        Assert.Equal(new[] { "第1章 起风", "本书章 · 落雨", "第3章 归人" }, Titles(reader));
        Assert.Single(toc.BookRules);
        Assert.Equal("本书第二章", toc.BookRules[0].Name);
        await reader.CloseBookAsync();
    }

    [Fact]
    public async Task 修改目录规则后台重建_保持原文位置与书签_清空搜索并提示()
    {
        string path = _host.WriteBook("重建书");
        var (reader, settings) = await CreateReaderAsync();
        var toc = settings.Toc;
        Assert.True(await reader.OpenBookAsync(path));
        long bookId = (await _host.Library.GetShelfAsync()).Single().Id;
        await reader.SetPagerSpecAsync(TestHost.Spec(width: 360, height: 220, fontSize: 18));
        Assert.Equal(3, reader.Chapters.Count);
        Assert.NotNull(reader.CurrentPage);

        // 翻到第二章第二页并添加书签（锚定到中途页，而不是章首）
        long secondChapterStart = reader.Session.Book!.Index.Chapters[1].CharOffset;
        await reader.Session.GoToChapterAsync(1);
        Assert.True(await reader.Session.NextPageAsync());
        var page = reader.CurrentPage!;
        Assert.Equal(1, page.ChapterIndex);
        long anchor = page.GlobalOffset;
        Assert.True(anchor > secondChapterStart, "应停在第二章中途的页");
        await reader.AddBookmarkCommand.ExecuteAsync(null);
        var bookmark = Assert.Single(reader.Bookmarks);
        Assert.Equal(anchor, bookmark.GlobalOffset);
        Assert.Equal("第二章 风云", bookmark.Title);

        // 做一次搜索留下结果
        reader.Search.Keyword = "少年";
        await reader.Search.SearchCommand.ExecuteAsync(null);
        Assert.NotEmpty(reader.Search.Results);

        // 停用内置「中文章节」：当前书仅能虚拟分章（全文），后台重建后位置、书签、搜索都对齐
        var chinese = toc.GlobalRules.First(r => r.Rule.Id == BuiltinTocRules.ChineseChapterId).Rule;
        _host.ClearToasts();
        await toc.SetRuleEnabledAsync(chinese, false);
        var pending = reader.PendingTocRebuild;
        Assert.NotNull(pending);
        await pending!;

        Assert.Equal("全文", Assert.Single(reader.Chapters).Title);
        Assert.Empty(reader.TocGroups);
        Assert.NotNull(reader.CurrentPage);
        Assert.Equal(0, reader.CurrentPage!.ChapterIndex);
        Assert.True(reader.CurrentPage.GlobalOffset <= anchor && anchor < reader.CurrentPage.GlobalEndOffset);
        // 书签按全局字符偏移从旧索引重映射到新索引并写回仓储
        var remapped = Assert.Single(reader.Bookmarks);
        Assert.Equal(anchor, remapped.GlobalOffset);
        Assert.Equal("全文", remapped.Title);
        var stored = Assert.Single(await _host.Library.GetBookmarksAsync(bookId));
        Assert.Equal(remapped.Id, stored.Id);
        Assert.Equal(0, stored.ChapterIndex);
        Assert.Equal(anchor, stored.CharOffset);
        // 搜索清空并提示目录规则已变更
        Assert.Empty(reader.Search.Results);
        Assert.Equal(SearchViewModel.IndexChangedStatus, reader.Search.StatusText);
        // 提示与摘要
        Assert.Contains("正在重新识别目录…", _host.Toasts);
        Assert.Contains("目录已更新：1 章 · 0 卷", _host.Toasts);
        Assert.Equal("已识别 1 章 · 0 卷", toc.BookSummaryText);
        Assert.False(toc.IsRebuilding);

        // 重新启用：恢复 3 章与章名，仍停在原文锚点，书签回到第二章原来的章内偏移
        _host.ClearToasts();
        // 重建以「重建前页首字符」为锚点：此时页首是 270（全文章第 3 页），不再是原来的 378
        long beforeBackOffset = reader.CurrentPage!.GlobalOffset;
        Assert.True(beforeBackOffset < anchor);
        await toc.SetRuleEnabledAsync(chinese, true);
        var pendingBack = reader.PendingTocRebuild;
        Assert.NotNull(pendingBack);
        await pendingBack!;

        Assert.Equal(new[] { "第一章 启程", "第二章 风云", "第三章 归途" }, Titles(reader));
        Assert.Equal(secondChapterStart, reader.Session.Book!.Index.Chapters[1].CharOffset);
        Assert.NotNull(reader.CurrentPage);
        Assert.Equal(1, reader.CurrentPage!.ChapterIndex);
        // 重建前页首字符仍在重建后当前页的可见范围内（章节边界变化后页码可变，原文位置不变）
        Assert.True(reader.CurrentPage.GlobalOffset <= beforeBackOffset
                    && beforeBackOffset < reader.CurrentPage.GlobalEndOffset,
            $"offset={reader.CurrentPage.GlobalOffset} end={reader.CurrentPage.GlobalEndOffset} beforeBack={beforeBackOffset}");
        var restored = Assert.Single(reader.Bookmarks);
        Assert.Equal(remapped.Id, restored.Id);
        Assert.Equal(anchor, restored.GlobalOffset);
        Assert.Equal("第二章 风云", restored.Title);
        stored = Assert.Single(await _host.Library.GetBookmarksAsync(bookId));
        Assert.Equal(1, stored.ChapterIndex);
        Assert.Equal(anchor - secondChapterStart, stored.CharOffset);
        Assert.Contains("目录已更新：3 章 · 0 卷", _host.Toasts);
        Assert.Equal("已识别 3 章 · 0 卷", toc.BookSummaryText);
        await reader.CloseBookAsync();
    }

    [Fact]
    public async Task 未打开书时修改目录规则不触发重建_下次打开按新规则建索引()
    {
        string path = WriteBracketBook("离线规则书");
        var (reader, settings) = await CreateReaderAsync();
        var toc = settings.Toc;

        await toc.SaveRuleAsync(null, BracketRule("toc.custom.offline", "章${num}·${title}", "离线规则"), RuleScope.Global);
        Assert.Null(reader.PendingTocRebuild);

        Assert.True(await reader.OpenBookAsync(path));
        Assert.Equal(new[] { "章1·起风", "章2·落雨", "章3·归人" }, Titles(reader));
        await reader.CloseBookAsync();
    }
}
