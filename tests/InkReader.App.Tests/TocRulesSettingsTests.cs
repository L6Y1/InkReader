using System.Text;
using InkReader.App.ViewModels.Settings;
using InkReader.Core.Chaptering;
using InkReader.Core.Rules;
using InkReader.Core.Toc;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>
/// 目录规则设置（规范 §3.16）：全局规则 | 本书规则两页签、5 条内置规则默认启用、
/// 当前书命中统计、测试区状态、编辑校验、恢复默认与持久化、本书规则归属与改适用范围移动。
/// </summary>
public sealed class TocRulesSettingsTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();

    public void Dispose() => _host.Dispose();

    private async Task<TocRulesViewModel> CreateAsync()
    {
        var vm = new TocRulesViewModel(_host.CreateStore(), _host.Messenger);
        await vm.LoadAsync();
        return vm;
    }

    private string WriteBook(string name, params string[] titles)
    {
        string path = Path.Combine(_host.Dir, name + ".txt");
        var sb = new StringBuilder();
        for (int i = 0; i < titles.Length; i++)
        {
            if (i > 0) sb.AppendLine();
            sb.AppendLine(titles[i]);
            sb.AppendLine($"第{i + 1}段正文，晨雾未散，少年缓步而行，村落升起炊烟。");
            sb.AppendLine($"第{i + 1}段收尾，他抬头看见云层聚拢，雨意将至，便加快了脚步。");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public async Task 默认五条内置规则全部启用_未打开书时只有全局页签有规则()
    {
        var vm = await CreateAsync();

        Assert.True(vm.IsGlobalTab);
        Assert.False(vm.HasBook);
        Assert.Equal(5, vm.GlobalRules.Count);
        Assert.Equal(BuiltinTocRules.OrderedIds, vm.GlobalRules.Select(r => r.Rule.Id));
        Assert.All(vm.GlobalRules, r =>
        {
            Assert.True(r.IsEnabled);
            Assert.True(r.ShowBuiltinTag);
            Assert.False(r.ShowCustomTag);
            Assert.False(r.ShowBookTag);
            Assert.EndsWith("打开书籍后统计", r.Meta);
        });
        Assert.Equal("章节 · 打开书籍后统计", vm.GlobalRules[0].Meta);
        Assert.Equal("卷 · 打开书籍后统计", vm.GlobalRules[2].Meta);
        Assert.Equal("已启用 5 / 5", vm.EnabledCountText);
        Assert.Equal(TocRuleEngine.Default.Fingerprint, vm.Engine.Fingerprint);
        Assert.False(vm.ShowBookBlock);
        Assert.Equal(string.Empty, vm.BookSummaryText);
        Assert.True(vm.ShowResetBuiltins);
        Assert.True(vm.ShowNewRule);

        // 本书页签：未打开书 → 只有弱提示，没有规则列表与新建入口
        vm.IsBookTab = true;
        Assert.False(vm.IsGlobalTab);
        Assert.True(vm.ShowBookTabHint);
        Assert.False(vm.ShowRulesList);
        Assert.False(vm.ShowNewRule);
        Assert.False(vm.ShowResetBuiltins);
        Assert.Empty(vm.BookRules);
        Assert.Equal("已启用 0 / 0", vm.EnabledCountText);
        Assert.Equal(0, vm.TotalRuleCount);
    }

    [Fact]
    public async Task 打开书后绑定索引_当前书摘要与逐规则命中_关闭书后复位()
    {
        string path = WriteBook("绑定书", "第一章 晨雾", "第二章 风起", "番外 灯下");
        var (ctx, bookId, _) = await _host.Library.OpenBookAsync(path);
        var vm = await CreateAsync();

        var engine = await vm.PrepareForBookAsync(bookId, "绑定书");
        Assert.Equal(TocRuleEngine.Default.Fingerprint, engine.Fingerprint);
        Assert.True(vm.HasBook);
        Assert.Equal("绑定书", vm.BookTitle);
        Assert.True(vm.ShowBookBlock);
        Assert.Equal("正在识别目录…", vm.BookSummaryText);
        Assert.Equal("章节 · 统计中…", vm.GlobalRules[0].Meta);

        vm.BindIndex(bookId, ctx.Index);
        Assert.Equal("已识别 3 章 · 0 卷", vm.BookSummaryText);
        Assert.Equal("章节 · 已识别 2 章", vm.GlobalRules[0].Meta);   // 中文章节
        Assert.Equal("章节 · 已识别 1 章", vm.GlobalRules[4].Meta);   // 特殊条目（番外）
        Assert.Equal("卷 · 未命中", vm.GlobalRules[2].Meta);
        Assert.Equal("章节 · 未命中", vm.GlobalRules[3].Meta);        // 英文章节
        Assert.True(vm.BookScopeHintText.Contains("《绑定书》", StringComparison.Ordinal));

        // 重新识别中：meta 与摘要切换文案
        vm.SetRebuilding(true);
        Assert.Equal("正在重新识别目录…", vm.BookSummaryText);
        Assert.Equal("章节 · 重新识别中…", vm.GlobalRules[0].Meta);
        vm.BindIndex(bookId, ctx.Index);
        Assert.Equal("已识别 3 章 · 0 卷", vm.BookSummaryText);

        // 关闭书：回到未打开书状态
        vm.DetachBook();
        Assert.False(vm.HasBook);
        Assert.Equal(string.Empty, vm.BookSummaryText);
        Assert.Equal("章节 · 打开书籍后统计", vm.GlobalRules[0].Meta);
        Assert.Empty(vm.BookRules);
        Assert.Equal(TocRuleEngine.Default.Fingerprint, vm.Engine.Fingerprint);
    }

    [Fact]
    public async Task 新建全局规则_编辑器校验_测试区状态_保存持久化并触发变化事件()
    {
        var vm = await CreateAsync();
        int changed = 0;
        vm.Changed += (_, _) => changed++;
        var editor = vm.Editor;

        vm.NewRuleCommand.Execute(null);
        Assert.True(editor.IsOpen);
        Assert.True(vm.IsOpenEditor);
        Assert.False(vm.IsListOpen);
        Assert.Equal("新建规则", editor.EditorTitle);
        Assert.Equal("创建规则", editor.SaveButtonText);
        Assert.True(editor.IsChapterKind);
        Assert.True(editor.IsScopeGlobal);
        Assert.False(editor.IsScopeBook);
        Assert.False(editor.IsBuiltinRule);
        Assert.False(editor.CanDelete);
        Assert.True(editor.CanEditKind);
        Assert.True(editor.CanEditScope);
        Assert.False(editor.CanSelectBookScope);
        Assert.False(editor.IsBookScopeEnabled);
        Assert.False(editor.CanSave);   // 名称、正则都为空
        Assert.Equal(TocRuleEditorViewModel.EmptyExampleHint, editor.TestStatusText);

        editor.Name = "方括号章节";
        Assert.False(editor.CanSave);   // 正则仍为空
        editor.Pattern = "([a-z";
        Assert.False(editor.CanSave);   // 非法正则
        Assert.Equal("作为目录中的章节条目；正则可用 volume 捕获组表示同行卷前缀。", editor.KindHint);

        // 类型切到卷：说明同步更新
        editor.IsVolumeKind = true;
        Assert.False(editor.IsChapterKind);
        Assert.Equal("作为目录中的卷分组头，不进入可阅读章节。", editor.KindHint);
        Assert.True(editor.HasUnsavedChanges);
        editor.IsChapterKind = true;

        // 有效正则 + 模板；测试区命中
        editor.Pattern = @"^【(?<num>\d+)】(?<title>.+)$";
        editor.TitleTemplate = "第${num}章 ${title}";
        Assert.True(editor.CanSave);

        editor.Example = "【1】起风\n普通的一行\n这是超过四十个字的行，用来确认过长的行不会被识别成标题，所以它不应该出现在命中预览里。";
        editor.RunTestNow();
        Assert.Equal(RuleTestState.Ok, editor.TestState);
        Assert.Equal("识别 1 行", editor.TestStatusText);
        Assert.True(editor.ShowPreview);
        Assert.Equal("章节 · 第1章 起风", editor.Preview);

        // 无匹配
        editor.Example = "普通的一行";
        editor.RunTestNow();
        Assert.Equal(RuleTestState.Info, editor.TestState);
        Assert.Equal("没有匹配", editor.TestStatusText);
        Assert.False(editor.ShowPreview);

        // 示例清空：复位
        editor.Example = string.Empty;
        Assert.Equal(TocRuleEditorViewModel.EmptyExampleHint, editor.TestStatusText);

        // 无效正则：错误文案、隐藏预览、无法保存
        editor.Pattern = "(";
        Assert.False(editor.CanSave);
        editor.Example = "任意一行";
        editor.RunTestNow();
        Assert.Equal(RuleTestState.Error, editor.TestState);
        Assert.StartsWith("正则表达式无效", editor.TestStatusText);
        Assert.False(editor.ShowPreview);

        // 模板引用不存在的捕获组：测试区报模板错误并禁止保存
        editor.Pattern = @"^【(?<num>\d+)】(?<title>.+)$";
        editor.TitleTemplate = "第${missing}章";
        editor.Example = "【1】起风";
        editor.RunTestNow();
        Assert.Equal(RuleTestState.Error, editor.TestState);
        Assert.StartsWith("标题模板无效", editor.TestStatusText);
        Assert.False(editor.CanSave);

        // 改回正确模板并保存
        editor.TitleTemplate = "第${num}章 ${title}";
        Assert.True(editor.CanSave);
        Assert.True(await editor.SaveAsync());

        Assert.False(editor.IsOpen);
        Assert.True(vm.IsListOpen);
        Assert.Equal(1, changed);
        Assert.Contains("规则已保存", _host.Toasts);
        var custom = vm.GlobalRules.Last();
        Assert.Equal("方括号章节", custom.Name);
        Assert.True(custom.ShowCustomTag);
        Assert.False(custom.ShowBookTag);
        Assert.True(custom.IsEnabled);
        Assert.Equal("章节 · 打开书籍后统计", custom.Meta);
        Assert.Equal(6, vm.GlobalRules.Count);
        Assert.Equal("已启用 6 / 6", vm.EnabledCountText);
        Assert.Equal(TocRuleKind.Chapter, custom.Rule.Kind);
        Assert.Equal("第${num}章 ${title}", custom.Rule.TitleTemplate);

        // 持久化：重新载入后自建规则仍在且启用
        var reloaded = await CreateAsync();
        Assert.Equal(6, reloaded.GlobalRules.Count);
        var persisted = reloaded.GlobalRules.Last();
        Assert.Equal("方括号章节", persisted.Name);
        Assert.True(persisted.Rule.Enabled);
        Assert.True(persisted.ShowCustomTag);
        Assert.Equal(RuleOrigin.Custom, persisted.Rule.Origin);
    }

    [Fact]
    public async Task 编辑内置规则_类型与范围固定_恢复此规则默认值_未保存返回弹确认()
    {
        var vm = await CreateAsync();
        var rule = vm.GlobalRules.First(r => r.Rule.Id == BuiltinTocRules.ChineseChapterId).Rule;
        var defaults = BuiltinTocRules.CreateDefault(rule.Id);
        var editor = vm.Editor;

        editor.Open(rule, inBookProfile: false);
        Assert.Equal("编辑规则", editor.EditorTitle);
        Assert.Equal("保存规则", editor.SaveButtonText);
        Assert.True(editor.IsBuiltinRule);
        Assert.False(editor.CanDelete);
        Assert.False(editor.CanEditKind);
        Assert.False(editor.CanEditScope);
        Assert.False(editor.IsBookScopeEnabled);
        Assert.Contains("类型固定", editor.KindFixedHint);
        Assert.Equal("内置规则对所有书籍生效。", editor.ScopeHint);
        Assert.True(editor.HasScopeHint);
        Assert.False(editor.HasUnsavedChanges);
        Assert.True(editor.CanSave);

        // 内置规则的类型固定：即使点选也不改变
        editor.IsVolumeKind = true;
        Assert.True(editor.IsChapterKind);
        Assert.False(editor.IsVolumeKind);

        // 内置卷规则同样固定：点选「章节」会被拨回「卷」，不会两个同时选中
        var volumeRule = vm.GlobalRules.First(r => r.Rule.Id == BuiltinTocRules.ChineseVolumeId).Rule;
        editor.Close();
        editor.Open(volumeRule, inBookProfile: false);
        Assert.False(editor.IsChapterKind);
        Assert.True(editor.IsVolumeKind);
        editor.IsChapterKind = true;
        Assert.False(editor.IsChapterKind);
        Assert.True(editor.IsVolumeKind);
        Assert.False(editor.HasUnsavedChanges);
        editor.Close();
        editor.Open(rule, inBookProfile: false);

        // 改了字段：未保存标记为真；返回弹「放弃未保存的修改？」
        editor.Name = "改过的名字";
        Assert.True(editor.HasUnsavedChanges);
        Assert.True(vm.HandleEditorBack());
        var confirm = Assert.Single(_host.Confirms);
        Assert.Equal("放弃未保存的修改？", confirm.Title);
        Assert.Equal("放弃", confirm.OkText);
        Assert.True(editor.IsOpen);
        _host.AcceptLastConfirm();
        Assert.False(editor.IsOpen);
        Assert.Equal(defaults.Name, vm.GlobalRules.First(r => r.Rule.Id == rule.Id).Name);

        // 没有修改时返回直接回列表，不再弹确认
        int before = _host.Confirms.Count;
        editor.Open(rule, inBookProfile: false);
        Assert.True(vm.HandleEditorBack());
        Assert.False(editor.IsOpen);
        Assert.Equal(before, _host.Confirms.Count);

        // 恢复此规则默认值：字段回到内置初始值（未保存）
        editor.Open(rule, inBookProfile: false);
        editor.Name = "改过的名字";
        editor.Pattern = "改过的正则";
        editor.TitleTemplate = "改过的模板";
        editor.RestoreBuiltinDefault();
        Assert.Equal(defaults.Name, editor.Name);
        Assert.Equal(defaults.Pattern, editor.Pattern);
        Assert.Equal(defaults.TitleTemplate, editor.TitleTemplate);
        Assert.False(editor.HasUnsavedChanges);
        Assert.True(editor.CanSave);
        editor.Close();
    }

    [Fact]
    public async Task 禁用与恢复内置默认_保留自建规则_删除自建规则需确认()
    {
        var vm = await CreateAsync();
        var chinese = vm.GlobalRules.First(r => r.Rule.Id == BuiltinTocRules.ChineseChapterId).Rule;
        await vm.SetRuleEnabledAsync(chinese, false);
        Assert.False(vm.GlobalRules.First(r => r.Rule.Id == BuiltinTocRules.ChineseChapterId).IsEnabled);
        Assert.Equal("章节 · 已停用", vm.GlobalRules.First(r => r.Rule.Id == BuiltinTocRules.ChineseChapterId).Meta);
        Assert.Equal("已启用 4 / 5", vm.EnabledCountText);
        Assert.DoesNotContain(vm.Engine.Rules, r => r.Id == BuiltinTocRules.ChineseChapterId);

        // 加一条全局自建规则
        await vm.SaveRuleAsync(null, new TocRule
        {
            Id = "toc.custom.keep",
            Name = "保留自建",
            Kind = TocRuleKind.Chapter,
            Pattern = @"^X(?<title>.+)$",
            TitleTemplate = "X${title}",
            Enabled = true,
        }, RuleScope.Global);
        Assert.Equal(6, vm.GlobalRules.Count);

        // 恢复内置默认：内置 5 条恢复并启用，自建保留；禁用状态不落回
        vm.RequestResetBuiltins();
        var confirm = Assert.Single(_host.Confirms);
        Assert.Equal("恢复内置规则默认？", confirm.Title);
        Assert.Contains("内置目录规则", confirm.Body);
        Assert.Equal("恢复默认", confirm.OkText);
        _host.AcceptLastConfirm();
        Assert.True(await _host.WaitUntilAsync(async () =>
        {
            await Task.Delay(15);
            return vm.GlobalRules.Take(5).All(r => r.IsEnabled && r.ShowBuiltinTag) && vm.GlobalRules.Count == 6;
        }));
        Assert.Contains("内置规则已恢复默认", _host.Toasts);
        Assert.Contains(vm.GlobalRules, r => r.Rule.Id == "toc.custom.keep");

        // 删除自建规则：先弹确认框（全局 → 所有书籍移除）
        var custom = vm.GlobalRules.First(r => r.Rule.Id == "toc.custom.keep").Rule;
        vm.Editor.Open(custom, inBookProfile: false);
        Assert.True(vm.Editor.CanDelete);
        vm.Editor.RequestDelete();
        var del = _host.Confirms[^1];
        Assert.Equal("删除规则？", del.Title);
        Assert.Equal("「保留自建」将从所有书籍移除。", del.Body);
        _host.AcceptLastConfirm();
        Assert.True(await _host.WaitUntilAsync(async () =>
        {
            await Task.Delay(15);
            return vm.GlobalRules.Count == 5 && !vm.Editor.IsOpen;
        }));
        Assert.Contains("规则已删除", _host.Toasts);

        // 内置规则不可删除
        var builtin = vm.GlobalRules.First().Rule;
        vm.Editor.Open(builtin, inBookProfile: false);
        Assert.False(vm.Editor.CanDelete);
        vm.Editor.RequestDelete();
        Assert.Equal(2, _host.Confirms.Count);
        vm.Editor.Close();
    }

    [Fact]
    public async Task 本书页签_默认归属仅当前书_规则优先于全局_改范围后移到全局_不可用时禁用()
    {
        string path = WriteBook("本书规则书", "第一章 晨雾", "第二章 风起");
        var (ctx, bookId, _) = await _host.Library.OpenBookAsync(path);
        var vm = await CreateAsync();
        await vm.PrepareForBookAsync(bookId, "本书规则书");
        vm.BindIndex(bookId, ctx.Index);
        int changed = 0;
        vm.Changed += (_, _) => changed++;

        // 本书页签新建：默认仅当前书
        vm.IsBookTab = true;
        vm.NewRuleCommand.Execute(null);
        var editor = vm.Editor;
        Assert.True(editor.IsScopeBook);
        Assert.False(editor.IsScopeGlobal);
        Assert.True(editor.IsBookScopeEnabled);
        Assert.Equal("作为目录中的章节条目；正则可用 volume 捕获组表示同行卷前缀。", editor.KindHint);
        editor.Name = "本书第二章";
        editor.Pattern = @"^第(?<num>[一二三四五六七八九十]+)章\s*(?<title>风起)$";
        editor.TitleTemplate = "本书 ${num} · ${title}";
        Assert.True(await editor.SaveAsync());

        Assert.Equal(1, changed);
        Assert.Single(vm.BookRules);
        var bookRow = vm.BookRules[0];
        Assert.Equal("本书第二章", bookRow.Name);
        Assert.True(bookRow.ShowCustomTag);
        Assert.True(bookRow.ShowBookTag);
        Assert.True(bookRow.Rule.Origin == RuleOrigin.Custom);
        Assert.DoesNotContain(vm.GlobalRules, r => r.Name == "本书第二章");
        // 本书自建规则排在引擎快照最前（优先于全局内置）
        Assert.Equal("本书第二章", vm.Engine.Rules[0].Name);
        Assert.True(vm.Engine.TryMatch("第二章 风起", out var matched));
        Assert.Equal("本书 二 · 风起", matched.Title);
        // 全局页签看不到本书规则
        Assert.Equal(5, vm.GlobalRules.Count);
        Assert.Equal("已启用 1 / 1", vm.EnabledCountText);

        // 书页签确认框文案：从当前书籍移除
        vm.Editor.Open(bookRow.Rule, inBookProfile: true);
        vm.Editor.RequestDelete();
        var del = _host.Confirms[^1];
        Assert.Equal("「本书第二章」将从当前书籍移除。", del.Body);
        _host.AcceptLastConfirm();
        Assert.True(await _host.WaitUntilAsync(async () =>
        {
            await Task.Delay(15);
            return vm.BookRules.Count == 0;
        }));
        Assert.Equal("已启用 0 / 0", vm.EnabledCountText);

        // 改回全局页签新建（全部书籍）→ 存全局；再把适用范围改成仅当前书 → 移到本书配置
        vm.IsGlobalTab = true;
        vm.NewRuleCommand.Execute(null);
        editor.Name = "跨范围规则";
        editor.Pattern = @"^【(?<num>\d+)】(?<title>.+)$";
        editor.TitleTemplate = "第${num}章 ${title}";
        Assert.True(await editor.SaveAsync());
        var globalRow = vm.GlobalRules.First(r => r.Name == "跨范围规则");
        Assert.True(globalRow.ShowCustomTag);
        Assert.False(globalRow.ShowBookTag);

        vm.Editor.Open(globalRow.Rule, inBookProfile: false);
        vm.Editor.IsScopeBook = true;
        Assert.True(await vm.Editor.SaveAsync());
        Assert.DoesNotContain(vm.GlobalRules, r => r.Name == "跨范围规则");
        Assert.Contains(vm.BookRules, r => r.Name == "跨范围规则" && r.ShowBookTag && r.ShowCustomTag);

        // 重新载入：全局配置不含本书规则，本书规则随 PrepareForBookAsync 载入
        var reloaded = await CreateAsync();
        Assert.DoesNotContain(reloaded.GlobalRules, r => r.Name == "跨范围规则");
        await reloaded.PrepareForBookAsync(bookId, "本书规则书");
        reloaded.IsBookTab = true;
        Assert.Contains(reloaded.BookRules, r => r.Name == "跨范围规则");
        Assert.Equal("已启用 1 / 1", reloaded.EnabledCountText);

        // 未打开书时「仅当前书」不可选
        var fresh = await CreateAsync();
        fresh.IsBookTab = true;
        fresh.IsGlobalTab = true;
        fresh.NewRuleCommand.Execute(null);
        Assert.False(fresh.Editor.CanSelectBookScope);
        Assert.False(fresh.Editor.IsBookScopeEnabled);
    }

    [Fact]
    public async Task 设置页_目录规则入口与修改后无书不触发重建()
    {
        var settings = await _host.CreateSettingsAsync();
        Assert.True(settings.IsHomeOpen);

        settings.OpenTocCommand.Execute(null);
        Assert.True(settings.IsTocOpen);
        Assert.False(settings.IsHomeOpen);
        Assert.Equal(5, settings.Toc.GlobalRules.Count);

        // 编辑态 Esc 只弹确认框，不退出二级面板
        settings.Toc.NewRuleCommand.Execute(null);
        settings.Toc.Editor.Name = "草稿";
        Assert.True(settings.HandleEscape());
        var confirm = Assert.Single(_host.Confirms);
        Assert.Equal("放弃未保存的修改？", confirm.Title);
        Assert.True(settings.IsTocEditorOpen);
        _host.AcceptLastConfirm();
        Assert.False(settings.IsTocEditorOpen);
        Assert.True(settings.IsTocOpen);
        Assert.False(settings.HandleEscape());

        // 返回条：编辑态先回列表，列表态回设置首页
        settings.Toc.NewRuleCommand.Execute(null);
        settings.BackToHomeCommand.Execute(null);
        Assert.False(settings.Toc.IsOpenEditor);
        Assert.True(settings.IsTocOpen);
        settings.BackToHomeCommand.Execute(null);
        Assert.True(settings.IsHomeOpen);
        Assert.False(settings.IsTocOpen);
    }
}
