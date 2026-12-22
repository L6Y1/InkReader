using System.Text;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.Core.Cleanup;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>
/// 正文净化设置（规范 §3.15 B / C / F）：内置规则确认流程、总开关、规则开关与编辑校验、
/// 测试区、恢复默认、候选水印（仅本书、忽略表）、持久化与设置页三级导航。
/// </summary>
public sealed class CleanupSettingsTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();

    public void Dispose() => _host.Dispose();

    private async Task<CleanupViewModel> CreateAsync()
    {
        var vm = new CleanupViewModel(_host.CreateStore(), _host.Messenger);
        await vm.LoadAsync();
        return vm;
    }

    private string WriteWatermarkBook(string name = "水印书")
    {
        string path = Path.Combine(_host.Dir, name + ".txt");
        var sb = new StringBuilder();
        string[] titles = ["第一章 启程", "第二章 风云", "第三章 归途"];
        for (int c = 0; c < titles.Length; c++)
        {
            if (c > 0) sb.AppendLine();
            sb.AppendLine(titles[c]);
            sb.AppendLine("天才一秒记住本站地址：www.biquge.cc");
            sb.AppendLine($"少年{c + 1}缓步而行，晨雾未散，村落升起炊烟。");
            sb.AppendLine($"少年{c + 1}抬头看见云层聚拢，雨意将至，便加快了脚步。");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    private async Task AttachBookAsync(CleanupViewModel vm, string path, string title = "水印书")
    {
        var (ctx, bookId, _) = await _host.Library.OpenBookAsync(path);
        await vm.AttachBookAsync(bookId, ctx, title);
        if (vm.PendingScan is { } scan) await scan;
    }

    [Fact]
    public async Task 首次启动_内置规则待确认_总开关关且引擎为空()
    {
        var vm = await CreateAsync();

        Assert.True(vm.IsPendingConfirmation);
        Assert.True(vm.ShowConfirmCard);
        Assert.Equal(7, vm.ConfirmItems.Count);
        Assert.All(vm.ConfirmItems, i => Assert.True(i.IsChecked));
        Assert.Equal("启用所选（7 条）", vm.EnableSelectedText);
        Assert.True(vm.CanEnableSelected);
        Assert.False(vm.IsMasterEnabled);
        Assert.False(vm.Engine.HasBodyRules);
        Assert.Equal(" · 7 条正文净化规则待确认", vm.OpenToastSuffix);
        Assert.False(vm.ShowStatsCard);
        Assert.Equal(7, vm.TotalRuleCount);
        Assert.Equal(0, vm.EnabledRuleCount);
        Assert.Equal("已启用 0 / 7", vm.EnabledCountText);
    }

    [Fact]
    public async Task 取消勾选后启用所选_按勾选启用并持久化_确认卡消失()
    {
        var vm = await CreateAsync();
        vm.ConfirmItems.First(i => i.Id == BuiltinCleanupRules.AuthorNoteId).IsChecked = false;
        Assert.Equal("启用所选（6 条）", vm.EnableSelectedText);

        await vm.EnableSelectedAsync();

        Assert.False(vm.IsPendingConfirmation);
        Assert.False(vm.ShowConfirmCard);
        Assert.True(vm.IsMasterEnabled);
        Assert.True(vm.Engine.HasBodyRules);
        Assert.Equal(string.Empty, vm.OpenToastSuffix);
        Assert.Contains("已启用 6 条净化规则", _host.Toasts);
        Assert.Equal("已启用 6 / 7", vm.EnabledCountText);
        var noteRule = vm.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.AuthorNoteId);
        Assert.False(noteRule.IsEnabled);
        Assert.True(vm.ShowStatsCard);
        Assert.True(vm.ShowNoBookNotice);   // 未打开书：卡片只显示提示
        Assert.False(vm.ShowStatsGrid);

        // 重新载入：确认状态、总开关与逐条勾选都落库
        var reloaded = await CreateAsync();
        Assert.False(reloaded.IsPendingConfirmation);
        Assert.True(reloaded.IsMasterEnabled);
        Assert.False(reloaded.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.AuthorNoteId).Rule.Enabled);
        Assert.True(reloaded.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.WatermarkId).Rule.Enabled);
        Assert.Equal("已启用 6 / 7", reloaded.EnabledCountText);
    }

    [Fact]
    public async Task 暂不启用_全部内置停用_弱提示可重新选择()
    {
        var vm = await CreateAsync();

        await vm.SkipConfirmationAsync();

        Assert.True(vm.IsConfirmationSkipped);
        Assert.False(vm.ShowConfirmCard);
        Assert.True(vm.ShowSkippedHint);
        Assert.False(vm.ShowRulesPanel);
        Assert.False(vm.IsMasterEnabled);
        Assert.Equal(0, vm.EnabledRuleCount);
        Assert.False(vm.Engine.HasBodyRules);
        Assert.Contains("内置规则已暂不启用", _host.Toasts);
        Assert.Equal(string.Empty, vm.OpenToastSuffix);

        var reloaded = await CreateAsync();
        Assert.True(reloaded.IsConfirmationSkipped);
        Assert.False(reloaded.ShowConfirmCard);

        await vm.ReopenConfirmationAsync();

        Assert.True(vm.ShowConfirmCard);
        Assert.False(vm.ShowSkippedHint);
        Assert.True(vm.ShowRulesPanel);
        Assert.All(vm.ConfirmItems, i => Assert.True(i.IsChecked));
        Assert.Equal("启用所选（7 条）", vm.EnableSelectedText);

        await vm.EnableSelectedAsync();
        Assert.False(vm.IsPendingConfirmation);
        Assert.True(vm.IsMasterEnabled);
    }

    [Fact]
    public async Task 总开关_关闭后保留配置_正文恢复原样但不丢统计()
    {
        var vm = await CreateAsync();
        await vm.EnableSelectedAsync();
        await vm.SetMasterAsync(false);

        Assert.False(vm.IsMasterEnabled);
        Assert.False(vm.ShowStatsCard);
        Assert.False(vm.Engine.HasBodyRules);
        Assert.False(vm.IsPendingConfirmation);
        Assert.Equal(7, vm.EnabledRuleCount);   // 规则配置保留
        Assert.All(vm.Rules, r => Assert.True(r.Rule.Enabled));

        var reloaded = await CreateAsync();
        Assert.False(reloaded.IsMasterEnabled);
        Assert.Equal(7, reloaded.EnabledRuleCount);

        await vm.SetMasterAsync(true);
        Assert.True(vm.IsMasterEnabled);
        Assert.True(vm.Engine.HasBodyRules);
        Assert.True(vm.ShowStatsCard);
    }

    [Fact]
    public async Task 总开关关闭_统计与规则命中保留_重新打开后重扫()
    {
        string path = WriteWatermarkBook();
        var vm = await CreateAsync();
        await vm.EnableSelectedAsync();
        await AttachBookAsync(vm, path);
        Assert.Equal("3", vm.DeletedLinesText);
        Assert.Equal("正文 · 整行 · 已命中 3 处", vm.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.WatermarkId).Meta);

        await vm.SetMasterAsync(false);

        // 关闭后统计卡与候选卡不显示，但上一次统计与各规则命中数保留（不变成「统计中…」）
        Assert.False(vm.ShowStatsCard);
        Assert.False(vm.ShowCandidatesCard);
        Assert.Equal("3", vm.DeletedLinesText);
        Assert.Equal("正文 · 整行 · 已命中 3 处", vm.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.WatermarkId).Meta);

        await vm.SetMasterAsync(true);
        Assert.True(vm.ShowStatsCard);
        Assert.Equal("3", vm.DeletedLinesText);
        Assert.Equal("正文 · 整行 · 已命中 3 处", vm.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.WatermarkId).Meta);
    }

    [Fact]
    public async Task 总开关开但没有启用规则_出现警告且不统计()
    {
        var vm = await CreateAsync();
        await vm.EnableSelectedAsync();
        foreach (var row in vm.Rules.ToList())
            await vm.SetRuleEnabledAsync(row.Rule, false);

        Assert.True(vm.IsMasterEnabled);
        Assert.False(vm.HasEnabledRules);
        Assert.True(vm.ShowMasterWarning);
        Assert.False(vm.ShowStatsCard);
        Assert.False(vm.ShowCandidatesCard);
        Assert.False(vm.Engine.HasBodyRules);
        Assert.Equal("已启用 0 / 7", vm.EnabledCountText);
    }

    [Fact]
    public async Task 规则开关_停用作者话折叠后引擎不再折叠作者话()
    {
        var vm = await CreateAsync();
        await vm.EnableSelectedAsync();
        var rule = vm.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.AuthorNoteId).Rule;

        await vm.SetRuleEnabledAsync(rule, false);

        var cleaned = vm.CleanChapter("第一章 启程\n正文。\nPS：求月票！\n后续正文。");
        Assert.Empty(cleaned.Notes);
        Assert.Contains("PS：求月票！", cleaned.Text);
        Assert.Equal("已启用 6 / 7", vm.EnabledCountText);
        Assert.Equal("正文 · 整段 · 已停用", vm.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.AuthorNoteId).Meta);
    }

    [Fact]
    public async Task 候选水印_启用生成仅本书规则_忽略记入本书()
    {
        string path = WriteWatermarkBook();
        var vm = await CreateAsync();
        await vm.EnableSelectedAsync();
        await AttachBookAsync(vm, path);

        // 内置整行水印规则会先把示例行整行删掉；停用它，让候选水印按原文统计出来
        var watermark = vm.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.WatermarkId).Rule;
        await vm.SetRuleEnabledAsync(watermark, false);

        Assert.Equal("水印书", vm.BookTitle);
        Assert.True(vm.HasBook);
        Assert.True(vm.ShowStatsGrid);
        Assert.False(vm.ShowNoBookNotice);
        var candidate = Assert.Single(vm.Candidates);
        Assert.Contains("biquge", candidate.Text);
        Assert.True(vm.ShowCandidatesCard);
        Assert.Equal("1 条", vm.CandidateCountText);
        Assert.Equal("3 / 3", candidate.Meta.Replace("出现于 ", string.Empty).Replace(" 章", string.Empty));

        // 忽略：从列表移除并写入本书忽略表
        await vm.IgnoreCandidateAsync(candidate);
        Assert.Empty(vm.Candidates);
        Assert.False(vm.ShowCandidatesCard);
        Assert.Contains("已忽略该候选", _host.Toasts);
        Assert.Contains(candidate.Key, vm.BookProfile.Ignored);

        // 再加一条同类候选：重新扫一次，被忽略的键不再出现
        await vm.SetRuleEnabledAsync(watermark, true);
        await vm.SetRuleEnabledAsync(watermark, false);
        Assert.Empty(vm.Candidates);

        // 换一本没有忽略记录的书，启用候选 → 生成仅本书规则并落库
        string other = WriteWatermarkBook("水印书二");
        await AttachBookAsync(vm, other, "水印书二");
        var second = Assert.Single(vm.Candidates);
        await vm.EnableCandidateAsync(second);

        Assert.Empty(vm.Candidates);
        Assert.Contains("已启用本书水印规则", _host.Toasts);
        var learned = vm.Rules.Last();
        Assert.True(learned.ShowBookTag);
        Assert.False(learned.ShowBuiltinTag);
        Assert.False(learned.ShowCustomTag);
        Assert.StartsWith("本书水印 · ", learned.Name);
        Assert.Equal(CleanupScope.Book, learned.Rule.Scope);
        Assert.Equal(CleanupRuleKind.Learned, learned.Rule.Kind);
        Assert.Equal("正文 · 整行 · 已命中 3 处", learned.Meta);

        // 重新挂载本书：学习规则、忽略表与候选状态都持久化
        var reloaded = await CreateAsync();
        await AttachBookAsync(reloaded, other, "水印书二");
        Assert.Contains(reloaded.Rules, r => r.Rule.Kind == CleanupRuleKind.Learned && r.Rule.Scope == CleanupScope.Book);
        Assert.Empty(reloaded.Candidates);
    }

    [Fact]
    public async Task 自建规则_新建校验_测试区状态_保存并启用()
    {
        var vm = await CreateAsync();
        var editor = vm.Editor;
        editor.OpenNew();
        Assert.True(editor.IsOpen);
        Assert.True(vm.IsOpenEditor);
        Assert.False(vm.IsListOpen);
        Assert.Equal("新建规则", editor.EditorTitle);
        Assert.Equal("创建规则", editor.SaveButtonText);
        Assert.True(editor.IsBodyTarget);
        Assert.True(editor.IsScopeGlobal);
        Assert.False(editor.CanDelete);
        Assert.True(editor.CanEditTarget);
        Assert.True(editor.CanEditScope);
        Assert.False(editor.CanSave);   // 名称与正则都为空

        editor.Name = "屏蔽首发站";
        Assert.False(editor.CanSave);   // 正则仍为空
        editor.Pattern = "本书由[^\\n]{0,20}首发";
        Assert.True(editor.CanSave);
        Assert.Equal("对章节正文生效；整行或行内由规则匹配决定。", editor.TargetHint);
        Assert.False(editor.HasScopeHint);

        // 目标切到标题：说明同步更新，未保存标记为真
        editor.IsTitleTarget = true;
        Assert.False(editor.IsBodyTarget);
        Assert.Equal("只改目录、页眉、书签和搜索显示的标题，不改章节定位。", editor.TargetHint);
        Assert.True(editor.HasUnsavedChanges);
        editor.IsBodyTarget = true;

        // 测试区：匹配成功
        Assert.False(editor.ShowPreview);
        Assert.Equal(CleanupRuleEditorViewModel.EmptyExampleHint, editor.TestStatusText);
        editor.Example = "本书由某某首发";
        editor.RunTestNow();
        Assert.Equal(CleanupTestState.Ok, editor.TestState);
        Assert.Equal("匹配 1 处", editor.TestStatusText);
        Assert.True(editor.ShowPreview);
        Assert.DoesNotContain("首发", editor.Preview);

        // 示例清空：测试区复位，预览隐藏
        editor.Example = string.Empty;
        Assert.False(editor.ShowPreview);
        Assert.Equal(CleanupRuleEditorViewModel.EmptyExampleHint, editor.TestStatusText);

        // 无匹配
        editor.Example = "这句话里没有那个词";
        editor.RunTestNow();
        Assert.Equal(CleanupTestState.Info, editor.TestState);
        Assert.Equal("没有匹配", editor.TestStatusText);
        Assert.True(editor.ShowPreview);
        Assert.Equal("这句话里没有那个词", editor.Preview);

        // 无效正则：错误文案、隐藏预览、无法保存
        editor.Pattern = "(";
        Assert.False(editor.CanSave);
        editor.RunTestNow();
        Assert.Equal(CleanupTestState.Error, editor.TestState);
        Assert.StartsWith("正则表达式无效", editor.TestStatusText);
        Assert.False(editor.ShowPreview);

        // 改回有效正则并保存
        editor.Pattern = "本书由[^\\n]{0,20}首发";
        Assert.True(editor.CanSave);
        Assert.True(await editor.SaveAsync());

        Assert.False(editor.IsOpen);
        Assert.False(vm.IsOpenEditor);
        Assert.True(vm.IsListOpen);
        Assert.Contains("规则已保存", _host.Toasts);
        var custom = vm.Rules.Last();
        Assert.True(custom.ShowCustomTag);
        Assert.False(custom.ShowBookTag);
        Assert.True(custom.IsEnabled);
        // 未打开书：没有本书统计，规则 meta 停在「统计中…」；试验正则里没有整行锚点，引擎判为行内规则
        Assert.Equal("正文 · 行内 · 统计中…", custom.Meta);

        // 未确认前总开关仍关：规则生效要等总开关打开（或在内置确认卡里勾选确认）
        Assert.False(vm.IsMasterEnabled);
        await vm.SetMasterAsync(true);
        var cleaned = vm.CleanChapter("开头。\n本书由某某首发\n结尾。");
        Assert.DoesNotContain("本书由某某首发", cleaned.Text);
        Assert.Contains("开头。", cleaned.Text);
        Assert.Contains("结尾。", cleaned.Text);

        // 持久化：重新载入后自建规则仍在且启用
        var reloaded = await CreateAsync();
        Assert.Contains(reloaded.Rules, r => r.Rule.Kind == CleanupRuleKind.Custom && r.Rule.Name == "屏蔽首发站" && r.Rule.Enabled);
    }

    [Fact]
    public async Task 编辑内置规则_字段固定_恢复此规则默认值_未保存返回弹确认()
    {
        var vm = await CreateAsync();
        await vm.EnableSelectedAsync();
        var rule = vm.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.TitleSuffixId).Rule;
        var defaults = BuiltinCleanupRules.CreateDefault(rule.Id);
        var editor = vm.Editor;

        editor.Open(rule);
        Assert.Equal("编辑规则", editor.EditorTitle);
        Assert.Equal("保存规则", editor.SaveButtonText);
        Assert.True(editor.IsBuiltinRule);
        Assert.False(editor.CanDelete);
        Assert.False(editor.CanEditTarget);   // 内置规则作用对象固定
        Assert.False(editor.CanEditScope);
        Assert.Equal("内置规则对所有书籍生效。", editor.ScopeHint);
        Assert.True(editor.HasScopeHint);
        Assert.True(editor.IsTitleTarget);
        Assert.False(editor.HasUnsavedChanges);
        Assert.True(editor.CanSave);

        // 改了字段：未保存标记为真；返回 / Esc 弹「放弃未保存的修改？」
        editor.Name = "改过的名字";
        Assert.True(editor.HasUnsavedChanges);
        Assert.True(vm.HandleEditorBack());
        var confirm = Assert.Single(_host.Confirms);
        Assert.Equal("放弃未保存的修改？", confirm.Title);
        Assert.Equal("放弃", confirm.OkText);
        Assert.True(editor.IsOpen);   // 未确认前仍停留

        _host.AcceptLastConfirm();
        Assert.False(editor.IsOpen);
        Assert.Equal(defaults.Name, vm.Rules.First(r => r.Rule.Id == rule.Id).Name);   // 未写入

        // 没有修改时返回直接回到列表，不再弹确认
        int before = _host.Confirms.Count;
        editor.Open(rule);
        Assert.True(vm.HandleEditorBack());
        Assert.False(editor.IsOpen);
        Assert.Equal(before, _host.Confirms.Count);

        // 恢复此规则默认值：字段回到内置初始值（未保存）
        editor.Open(rule);
        editor.Name = "改过的名字";
        editor.Pattern = "改过的正则";
        editor.RestoreBuiltinDefault();
        Assert.Equal(defaults.Name, editor.Name);
        Assert.Equal(defaults.Pattern, editor.Pattern);
        Assert.Equal(defaults.Replacement, editor.Replacement);
        Assert.False(editor.HasUnsavedChanges);   // 规则本身即默认值：恢复后与打开时一致
        Assert.True(editor.CanSave);
        editor.Close();
    }

    [Fact]
    public async Task 删除自建规则_确认后移除并提示_内置规则不可删除()
    {
        var vm = await CreateAsync();
        var rule = new CleanupRule
        {
            Id = "custom.test",
            Name = "临时规则",
            Target = CleanupTarget.Body,
            Scope = CleanupScope.Global,
            Kind = CleanupRuleKind.Custom,
            Pattern = "广告",
            Replacement = string.Empty,
            Enabled = true,
        };
        await vm.SaveRuleAsync(null, rule);
        var stored = vm.Rules.First(r => r.Rule.Id == "custom.test").Rule;

        vm.Editor.Open(stored);
        Assert.True(vm.Editor.CanDelete);
        vm.Editor.RequestDelete();

        var confirm = Assert.Single(_host.Confirms);
        Assert.Equal("删除规则？", confirm.Title);
        Assert.Equal("「临时规则」将从所有书籍移除。", confirm.Body);
        Assert.Equal("删除", confirm.OkText);

        _host.AcceptLastConfirm();
        Assert.False(vm.Editor.IsOpen);
        Assert.True(await _host.WaitUntilAsync(async () =>
        {
            await Task.Delay(15);
            return vm.Rules.All(r => r.Rule.Id != "custom.test");
        }));
        Assert.Contains("规则已删除", _host.Toasts);
        Assert.DoesNotContain(vm.CleanChapter("这里有广告内容").Text, "广告");

        // 内置规则没有删除入口
        var builtin = vm.Rules.First(r => r.Rule.Kind == CleanupRuleKind.Builtin).Rule;
        vm.Editor.Open(builtin);
        Assert.False(vm.Editor.CanDelete);
        vm.Editor.RequestDelete();
        Assert.Single(_host.Confirms);
        vm.Editor.Close();
    }

    [Fact]
    public async Task 恢复内置规则默认_确认后重置并启用_保留自建与本书规则()
    {
        var vm = await CreateAsync();
        await vm.EnableSelectedAsync();
        var watermark = vm.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.WatermarkId).Rule;
        var defaults = BuiltinCleanupRules.CreateDefault(watermark.Id);

        // 改坏内置规则并停用另一条，再建一条自建规则
        vm.Editor.Open(watermark);
        vm.Editor.Name = "我的水印规则";
        await vm.Editor.SaveAsync();
        var nav = vm.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.NavigationId).Rule;
        await vm.SetRuleEnabledAsync(nav, false);
        await vm.SaveRuleAsync(null, new CleanupRule
        {
            Id = "custom.keep",
            Name = "保留的自建",
            Target = CleanupTarget.Body,
            Scope = CleanupScope.Global,
            Kind = CleanupRuleKind.Custom,
            Pattern = "广告",
            Replacement = string.Empty,
            Enabled = true,
        });

        vm.RequestResetBuiltins();
        var confirm = Assert.Single(_host.Confirms);
        Assert.Equal("恢复内置规则默认？", confirm.Title);
        Assert.Equal("恢复默认", confirm.OkText);
        _host.AcceptLastConfirm();

        Assert.True(await _host.WaitUntilAsync(async () =>
        {
            await Task.Delay(15);
            return vm.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.WatermarkId).Name == defaults.Name;
        }));
        Assert.Contains("内置规则已恢复默认", _host.Toasts);
        Assert.Equal(defaults.Pattern, vm.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.WatermarkId).Rule.Pattern);
        Assert.True(vm.Rules.First(r => r.Rule.Id == BuiltinCleanupRules.NavigationId).Rule.Enabled);
        Assert.Contains(vm.Rules, r => r.Rule.Id == "custom.keep");
        Assert.True(vm.IsMasterEnabled);
        Assert.False(vm.IsPendingConfirmation);
    }

    [Fact]
    public async Task 设置页_净化入口与三级编辑返回_Esc与返回条分级()
    {
        var settings = await _host.CreateSettingsAsync();
        Assert.True(settings.IsHomeOpen);
        Assert.True(settings.Cleanup.IsPendingConfirmation);

        settings.OpenCleanupCommand.Execute(null);
        Assert.True(settings.IsCleanupOpen);
        Assert.False(settings.IsHomeOpen);
        Assert.False(settings.IsCleanupEditorOpen);

        // 进入规则编辑（三级视图）
        settings.Cleanup.NewRuleCommand.Execute(null);
        Assert.True(settings.Cleanup.IsOpenEditor);
        Assert.True(settings.IsCleanupEditorOpen);
        Assert.False(settings.Cleanup.IsListOpen);

        // 有未保存修改：Esc 只弹确认框，不退出
        settings.Cleanup.Editor.Name = "草稿";
        Assert.True(settings.HandleEscape());
        var confirm = Assert.Single(_host.Confirms);
        Assert.Equal("放弃未保存的修改？", confirm.Title);
        Assert.True(settings.IsCleanupEditorOpen);

        _host.AcceptLastConfirm();
        Assert.False(settings.Cleanup.IsOpenEditor);
        Assert.True(settings.IsCleanupOpen);
        Assert.False(settings.IsCleanupEditorOpen);
        Assert.True(settings.Cleanup.IsListOpen);

        // 列表态 Esc 交还外层关闭二级面板
        Assert.False(settings.HandleEscape());

        // 返回条：编辑态先回列表，列表态回设置首页
        settings.Cleanup.NewRuleCommand.Execute(null);
        settings.BackToHomeCommand.Execute(null);
        Assert.False(settings.Cleanup.IsOpenEditor);   // 无修改直接关闭编辑
        Assert.True(settings.IsCleanupOpen);
        settings.BackToHomeCommand.Execute(null);
        Assert.True(settings.IsHomeOpen);
        Assert.False(settings.IsCleanupOpen);

        // 切到其他设置页：编辑区自动收起，不弹确认框
        settings.OpenCleanupCommand.Execute(null);
        settings.Cleanup.NewRuleCommand.Execute(null);
        settings.Cleanup.Editor.Name = "草稿";
        settings.CloseSubPage();
        Assert.True(settings.IsHomeOpen);
        Assert.False(settings.Cleanup.IsOpenEditor);
        Assert.Single(_host.Confirms);

        // 确认内置规则后入口不再「待确认」
        await settings.Cleanup.SkipConfirmationAsync();
        Assert.False(settings.Cleanup.IsPendingConfirmation);
        Assert.True(settings.Cleanup.ShowSkippedHint);
    }
}
