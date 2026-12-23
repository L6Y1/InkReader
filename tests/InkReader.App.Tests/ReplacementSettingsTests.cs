using System.Text;
using InkReader.App.Services;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.Core.Replacement;
using InkReader.Core.Rules;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>
/// 替换净化设置（原正文净化，规范 §3.15 改名与分组 / §3.16）：全局规则 | 本书规则两页签、
/// 内置规则确认流程、总开关、规则开关与编辑校验、测试区、恢复默认、候选水印（本书规则、忽略表）、
/// 旧 cleanup.* 配置迁移、持久化与设置页三级导航。
/// </summary>
public sealed class ReplacementSettingsTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();

    public void Dispose() => _host.Dispose();

    private async Task<ReplacementViewModel> CreateAsync(SettingsStore? store = null)
    {
        var vm = new ReplacementViewModel(store ?? _host.CreateStore(), _host.Messenger);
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

    private async Task AttachBookAsync(ReplacementViewModel vm, string path, string title = "水印书")
    {
        var (ctx, bookId, _) = await _host.Library.OpenBookAsync(path);
        await vm.AttachBookAsync(bookId, ctx, title);
        if (vm.PendingScan is { } scan) await scan;
    }

    [Fact]
    public async Task 首次启动_内置规则待确认_全局页签默认_总开关关且引擎为空()
    {
        var vm = await CreateAsync();

        Assert.True(vm.IsGlobalTab);
        Assert.False(vm.IsBookTab);
        Assert.True(vm.IsPendingConfirmation);
        Assert.True(vm.ShowConfirmCard);
        Assert.Equal(7, vm.ConfirmItems.Count);
        Assert.All(vm.ConfirmItems, i => Assert.True(i.IsChecked));
        Assert.Equal("启用所选（7 条）", vm.EnableSelectedText);
        Assert.True(vm.CanEnableSelected);
        Assert.False(vm.IsMasterEnabled);
        Assert.False(vm.Engine.HasBodyRules);
        Assert.Equal(" · 7 条替换净化规则待确认", vm.OpenToastSuffix);
        Assert.False(vm.ShowStatsCard);
        Assert.Equal(7, vm.TotalRuleCount);
        Assert.Equal(0, vm.EnabledRuleCount);
        Assert.Equal("已启用 0 / 7", vm.EnabledCountText);
        Assert.Equal(7, vm.GlobalRules.Count);
        Assert.Empty(vm.BookRules);

        // 未打开书时本书页签：只有弱提示，没有规则列表与新建入口
        vm.IsBookTab = true;
        Assert.True(vm.ShowBookTabHint);
        Assert.False(vm.ShowRulesList);
        Assert.True(vm.ShowSkippedHint == false);
        Assert.Equal("已启用 0 / 0", vm.EnabledCountText);
    }

    [Fact]
    public async Task 取消勾选后启用所选_按勾选启用并持久化_确认卡消失()
    {
        var vm = await CreateAsync();
        vm.ConfirmItems.First(i => i.Id == BuiltinReplacementRules.AuthorNoteId).IsChecked = false;
        Assert.Equal("启用所选（6 条）", vm.EnableSelectedText);

        await vm.EnableSelectedAsync();

        Assert.False(vm.IsPendingConfirmation);
        Assert.False(vm.ShowConfirmCard);
        Assert.True(vm.IsMasterEnabled);
        Assert.True(vm.Engine.HasBodyRules);
        Assert.Equal(string.Empty, vm.OpenToastSuffix);
        Assert.Contains("已启用 6 条净化规则", _host.Toasts);
        Assert.Equal("已启用 6 / 7", vm.EnabledCountText);
        var noteRule = vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.AuthorNoteId);
        Assert.False(noteRule.IsEnabled);
        Assert.True(vm.ShowStatsCard);
        Assert.True(vm.ShowNoBookNotice);   // 未打开书：卡片只显示提示
        Assert.False(vm.ShowStatsGrid);

        // 重新载入：确认状态、总开关与逐条勾选都落库
        var reloaded = await CreateAsync();
        Assert.False(reloaded.IsPendingConfirmation);
        Assert.True(reloaded.IsMasterEnabled);
        Assert.False(reloaded.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.AuthorNoteId).Rule.Enabled);
        Assert.True(reloaded.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.WatermarkId).Rule.Enabled);
        Assert.Equal("已启用 6 / 7", reloaded.EnabledCountText);
    }

    [Fact]
    public async Task 暂不启用_只收起确认卡_规则列表仍保留_弱提示可重新选择()
    {
        var vm = await CreateAsync();

        await vm.SkipConfirmationAsync();

        Assert.True(vm.IsConfirmationSkipped);
        Assert.False(vm.ShowConfirmCard);
        Assert.True(vm.ShowSkippedHint);
        Assert.True(vm.ShowRulesList);           // 规则列表与新建入口保留
        Assert.True(vm.ShowNewRule);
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
        Assert.All(vm.GlobalRules, r => Assert.True(r.Rule.Enabled));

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
        Assert.Equal("正文 · 整行 · 已命中 3 处", vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.WatermarkId).Meta);

        await vm.SetMasterAsync(false);

        // 关闭后统计卡与候选卡不显示，但上一次统计与各规则命中数保留（不变成「统计中…」）
        Assert.False(vm.ShowStatsCard);
        Assert.False(vm.ShowCandidatesCard);
        Assert.Equal("3", vm.DeletedLinesText);
        Assert.Equal("正文 · 整行 · 已命中 3 处", vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.WatermarkId).Meta);

        await vm.SetMasterAsync(true);
        Assert.True(vm.ShowStatsCard);
        Assert.Equal("3", vm.DeletedLinesText);
        Assert.Equal("正文 · 整行 · 已命中 3 处", vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.WatermarkId).Meta);
    }

    [Fact]
    public async Task 总开关开但没有启用规则_出现警告且不统计()
    {
        var vm = await CreateAsync();
        await vm.EnableSelectedAsync();
        foreach (var row in vm.GlobalRules.ToList())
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
        var rule = vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.AuthorNoteId).Rule;

        await vm.SetRuleEnabledAsync(rule, false);

        var cleaned = vm.CleanChapter("第一章 启程\n正文。\nPS：求月票！\n后续正文。");
        Assert.Empty(cleaned.Notes);
        Assert.Contains("PS：求月票！", cleaned.Text);
        Assert.Equal("已启用 6 / 7", vm.EnabledCountText);
        Assert.Equal("正文 · 整段 · 已停用", vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.AuthorNoteId).Meta);
    }

    [Fact]
    public async Task 候选水印_启用生成本书规则_忽略记入本书()
    {
        string path = WriteWatermarkBook();
        var vm = await CreateAsync();
        await vm.EnableSelectedAsync();
        await AttachBookAsync(vm, path);
        vm.IsBookTab = true;

        // 内置整行水印规则会先把示例行整行删掉；停用它，让候选水印按原文统计出来
        var watermark = vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.WatermarkId).Rule;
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

        // 换一本没有忽略记录的书，启用候选 → 生成本书学习规则并落库（只出现在本书页签）
        string other = WriteWatermarkBook("水印书二");
        await AttachBookAsync(vm, other, "水印书二");
        var second = Assert.Single(vm.Candidates);
        await vm.EnableCandidateAsync(second);

        Assert.Empty(vm.Candidates);
        Assert.Contains("已启用本书水印规则", _host.Toasts);
        var learned = vm.BookRules.Last();
        Assert.True(learned.ShowBookTag);
        Assert.False(learned.ShowBuiltinTag);
        Assert.False(learned.ShowCustomTag);
        Assert.StartsWith("本书水印 · ", learned.Name);
        Assert.Equal(ReplacementRuleKind.Learned, learned.Rule.Kind);
        Assert.Equal("正文 · 整行 · 已命中 3 处", learned.Meta);
        Assert.Equal("已启用 1 / 1", vm.EnabledCountText);

        // 全局页签看不到本书学习规则
        vm.IsGlobalTab = true;
        Assert.DoesNotContain(vm.GlobalRules, r => r.Rule.Kind == ReplacementRuleKind.Learned);
        Assert.Equal("已启用 6 / 7", vm.EnabledCountText);

        // 重新挂载本书：学习规则、忽略表与候选状态都持久化
        var reloaded = await CreateAsync();
        await AttachBookAsync(reloaded, other, "水印书二");
        Assert.Contains(reloaded.BookRules, r => r.Rule.Kind == ReplacementRuleKind.Learned);
        Assert.Empty(reloaded.Candidates);
    }

    [Fact]
    public async Task 全局与本书分组_新建默认归属当前页签_改适用范围移动规则()
    {
        string path = WriteWatermarkBook();
        var vm = await CreateAsync();
        await AttachBookAsync(vm, path);

        // 全局页签新建：默认全部书籍，存进全局配置
        vm.NewRuleCommand.Execute(null);
        Assert.True(vm.Editor.IsScopeGlobal);
        Assert.False(vm.Editor.IsScopeBook);
        vm.Editor.Name = "全局屏蔽";
        vm.Editor.Pattern = "全局词";
        Assert.True(await vm.Editor.SaveAsync());
        Assert.Contains(vm.GlobalRules, r => r.Rule.Name == "全局屏蔽" && r.ShowCustomTag && !r.ShowBookTag);
        Assert.DoesNotContain(vm.BookRules, r => r.Rule.Name == "全局屏蔽");

        // 本书页签新建：默认仅当前书，存进本书配置
        vm.IsBookTab = true;
        vm.NewRuleCommand.Execute(null);
        Assert.True(vm.Editor.IsScopeBook);
        Assert.False(vm.Editor.IsScopeGlobal);
        vm.Editor.Name = "本书屏蔽";
        vm.Editor.Pattern = "本书词";
        Assert.True(await vm.Editor.SaveAsync());
        var bookRow = vm.BookRules.First(r => r.Rule.Name == "本书屏蔽");
        Assert.True(bookRow.ShowCustomTag);
        Assert.True(bookRow.ShowBookTag);
        Assert.DoesNotContain(vm.GlobalRules, r => r.Rule.Name == "本书屏蔽");

        // 生效顺序：本书规则（自建）先于全局规则（内置 → 自建）；先打开总开关
        await vm.SetMasterAsync(true);
        var active = vm.Engine.Rules;
        Assert.True(active.Count >= 2);
        Assert.Equal("本书屏蔽", active[0].Name);
        Assert.Equal("全局屏蔽", active[^1].Name);

        // 把本书自建规则改回全部书籍：从本书配置移到全局配置
        vm.Editor.Open(bookRow.Rule, inBookProfile: true);
        vm.Editor.IsScopeGlobal = true;
        Assert.True(await vm.Editor.SaveAsync());
        Assert.DoesNotContain(vm.BookRules, r => r.Rule.Name == "本书屏蔽");
        Assert.Contains(vm.GlobalRules, r => r.Rule.Name == "本书屏蔽");

        // 持久化分家：新 Store 重载后全局规则在全局页签，本书无规则
        var reloaded = await CreateAsync();
        await AttachBookAsync(reloaded, path);
        Assert.Contains(reloaded.GlobalRules, r => r.Rule.Name == "全局屏蔽");
        Assert.Contains(reloaded.GlobalRules, r => r.Rule.Name == "本书屏蔽");
        Assert.Empty(reloaded.BookRules);
        // 未打开书时「仅当前书」不可选
        var fresh = await CreateAsync();
        fresh.NewRuleCommand.Execute(null);
        Assert.False(fresh.Editor.IsBookScopeEnabled);
        Assert.False(fresh.Editor.CanSelectBookScope);
    }

    [Fact]
    public async Task 自建规则_新建校验_测试区状态_保存并启用()
    {
        var vm = await CreateAsync();
        var editor = vm.Editor;
        editor.OpenNew(preferBookScope: false);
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
        Assert.False(editor.IsBookScopeEnabled);   // 未打开书不能选仅当前书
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
        Assert.Equal(ReplacementRuleEditorViewModel.EmptyExampleHint, editor.TestStatusText);
        editor.Example = "本书由某某首发";
        editor.RunTestNow();
        Assert.Equal(RuleTestState.Ok, editor.TestState);
        Assert.Equal("匹配 1 处", editor.TestStatusText);
        Assert.True(editor.ShowPreview);
        Assert.DoesNotContain("首发", editor.Preview);

        // 示例清空：测试区复位，预览隐藏
        editor.Example = string.Empty;
        Assert.False(editor.ShowPreview);
        Assert.Equal(ReplacementRuleEditorViewModel.EmptyExampleHint, editor.TestStatusText);

        // 无匹配
        editor.Example = "这句话里没有那个词";
        editor.RunTestNow();
        Assert.Equal(RuleTestState.Info, editor.TestState);
        Assert.Equal("没有匹配", editor.TestStatusText);
        Assert.True(editor.ShowPreview);
        Assert.Equal("这句话里没有那个词", editor.Preview);

        // 无效正则：错误文案、隐藏预览、无法保存
        editor.Pattern = "(";
        Assert.False(editor.CanSave);
        editor.RunTestNow();
        Assert.Equal(RuleTestState.Error, editor.TestState);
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
        var custom = vm.GlobalRules.Last();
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
        Assert.Contains(reloaded.GlobalRules, r => r.Rule.Kind == ReplacementRuleKind.Custom && r.Rule.Name == "屏蔽首发站" && r.Rule.Enabled);
    }

    [Fact]
    public async Task 编辑内置规则_字段固定_恢复此规则默认值_未保存返回弹确认()
    {
        var vm = await CreateAsync();
        await vm.EnableSelectedAsync();
        var rule = vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.TitleSuffixId).Rule;
        var defaults = BuiltinReplacementRules.CreateDefault(rule.Id);
        var editor = vm.Editor;

        editor.Open(rule, inBookProfile: false);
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
        Assert.Equal(defaults.Name, vm.GlobalRules.First(r => r.Rule.Id == rule.Id).Name);   // 未写入

        // 没有修改时返回直接回到列表，不再弹确认
        int before = _host.Confirms.Count;
        editor.Open(rule, inBookProfile: false);
        Assert.True(vm.HandleEditorBack());
        Assert.False(editor.IsOpen);
        Assert.Equal(before, _host.Confirms.Count);

        // 恢复此规则默认值：字段回到内置初始值（未保存）
        editor.Open(rule, inBookProfile: false);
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
        var rule = new ReplacementRule
        {
            Id = "custom.test",
            Name = "临时规则",
            Target = ReplacementTarget.Body,
            Kind = ReplacementRuleKind.Custom,
            Pattern = "广告",
            Replacement = string.Empty,
            Enabled = true,
        };
        await vm.SaveRuleAsync(null, rule, RuleScope.Global);
        var stored = vm.GlobalRules.First(r => r.Rule.Id == "custom.test").Rule;

        vm.Editor.Open(stored, inBookProfile: false);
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
            return vm.GlobalRules.All(r => r.Rule.Id != "custom.test");
        }));
        Assert.Contains("规则已删除", _host.Toasts);
        Assert.DoesNotContain(vm.CleanChapter("这里有广告内容").Text, "广告");

        // 内置规则没有删除入口
        var builtin = vm.GlobalRules.First(r => r.Rule.Kind == ReplacementRuleKind.Builtin).Rule;
        vm.Editor.Open(builtin, inBookProfile: false);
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
        var watermark = vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.WatermarkId).Rule;
        var defaults = BuiltinReplacementRules.CreateDefault(watermark.Id);

        // 改坏内置规则并停用另一条，再建一条全局自建规则
        vm.Editor.Open(watermark, inBookProfile: false);
        vm.Editor.Name = "我的水印规则";
        await vm.Editor.SaveAsync();
        var nav = vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.NavigationId).Rule;
        await vm.SetRuleEnabledAsync(nav, false);
        await vm.SaveRuleAsync(null, new ReplacementRule
        {
            Id = "custom.keep",
            Name = "保留的自建",
            Target = ReplacementTarget.Body,
            Kind = ReplacementRuleKind.Custom,
            Pattern = "广告",
            Replacement = string.Empty,
            Enabled = true,
        }, RuleScope.Global);

        vm.RequestResetBuiltins();
        var confirm = Assert.Single(_host.Confirms);
        Assert.Equal("恢复内置规则默认？", confirm.Title);
        Assert.Equal("恢复默认", confirm.OkText);
        _host.AcceptLastConfirm();

        Assert.True(await _host.WaitUntilAsync(async () =>
        {
            await Task.Delay(15);
            return vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.WatermarkId).Name == defaults.Name;
        }));
        Assert.Contains("内置规则已恢复默认", _host.Toasts);
        Assert.Equal(defaults.Pattern, vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.WatermarkId).Rule.Pattern);
        Assert.True(vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.NavigationId).Rule.Enabled);
        Assert.Contains(vm.GlobalRules, r => r.Rule.Id == "custom.keep");
        Assert.True(vm.IsMasterEnabled);
        Assert.False(vm.IsPendingConfirmation);
    }

    [Fact]
    public async Task 旧版净化配置迁移_全局与仅本书自建规则拆分到对应页签()
    {
        // 旧版 cleanup.global：7 条内置（作者话为修订 3 默认正则、水印启用）+ 一条全局自建 + 一条绑定书 1 的仅本书自建
        string legacyGlobal =
            "{\"Confirmation\":\"Confirmed\",\"MasterEnabled\":true,\"BuiltinRevision\":3,\"Rules\":["
            + "{\"Id\":\"builtin.watermark\",\"Name\":\"站点水印 / 广告整行\",\"Target\":\"Body\",\"Scope\":\"Global\",\"Kind\":\"Builtin\",\"Pattern\":\"x\",\"Replacement\":\"\",\"Enabled\":true,\"BookId\":0},"
            + "{\"Id\":\"builtin.author-note\",\"Name\":\"作者话折叠\",\"Target\":\"Body\",\"Scope\":\"Global\",\"Kind\":\"Builtin\",\"Pattern\":" + System.Text.Json.JsonSerializer.Serialize(BuiltinReplacementRules.Revision3AuthorNotePattern) + ",\"Replacement\":\"\",\"Enabled\":true,\"BookId\":0},"
            + "{\"Id\":\"custom.global\",\"Name\":\"旧全局自建\",\"Target\":\"Body\",\"Scope\":\"Global\",\"Kind\":\"Custom\",\"Pattern\":\"全局广告\",\"Replacement\":\"\",\"Enabled\":true,\"BookId\":0},"
            + "{\"Id\":\"custom.book1\",\"Name\":\"旧仅本书自建\",\"Target\":\"Body\",\"Scope\":\"Book\",\"Kind\":\"Custom\",\"Pattern\":\"本书广告\",\"Replacement\":\"\",\"Enabled\":true,\"BookId\":1}"
            + "]}";
        string legacyBook1 =
            "{\"Rules\":[{\"Id\":\"learned.1.abc\",\"Name\":\"本书水印 · 旧\",\"Target\":\"Body\",\"Scope\":\"Book\",\"Kind\":\"Learned\",\"Pattern\":\"^旧水印$\",\"Replacement\":\"\",\"Enabled\":true,\"BookId\":1}],\"Ignored\":[\"忽略键\"]}";
        var store = _host.CreateStore();
        await store.SaveAsync("cleanup.global", legacyGlobal);
        await store.SaveAsync("cleanup.master", "1");
        await store.SaveAsync("cleanup.book.1", legacyBook1);

        var vm = await CreateAsync(store);

        // 全局：内置水印保留启用、修订 3 作者话升级到新默认（含请假条 / 卷后语）、全局自建迁入、仅本书自建不留在全局
        Assert.False(vm.IsPendingConfirmation);
        Assert.True(vm.IsMasterEnabled);
        Assert.Contains(vm.GlobalRules, r => r.Rule.Id == BuiltinReplacementRules.WatermarkId && r.Rule.Enabled);
        Assert.Contains(vm.GlobalRules, r => r.Name == "旧全局自建" && r.ShowCustomTag);
        Assert.DoesNotContain(vm.GlobalRules, r => r.Name == "旧仅本书自建");
        var note = vm.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.AuthorNoteId).Rule;
        Assert.Equal(BuiltinReplacementRules.DefaultAuthorNotePattern, note.Pattern);
        var cleanedNote = vm.CleanChapter("正文。\n卷后语：感谢大家支持。");
        Assert.Single(cleanedNote.Notes);

        // 本书 1：学习规则 + 忽略表 + 旧全局里绑定本书的自建规则一起迁入本书配置
        string path = WriteWatermarkBook("迁移书");
        var (ctx, bookId, _) = await _host.Library.OpenBookAsync(path);
        // 旧配置按书 id=1 绑定：直接调用迁移方法验证绑定书 1 的自建规则被收入（AttachBook 用真实 bookId）
        ReplacementLegacyMigration.LoadGlobal(legacyGlobal, out var bookCustoms);
        Assert.True(bookCustoms.TryGetValue(bookId, out var bookCustomRules));
        Assert.Single(bookCustomRules!);
        Assert.Equal("旧仅本书自建", bookCustomRules![0].Name);

        await vm.AttachBookAsync(bookId, ctx, "迁移书");
        if (vm.PendingScan is { } scan) await scan;

        // 本书配置：旧 cleanup.book.{id} 的学习规则 + 旧全局里绑定本书的自建规则 + 忽略表
        Assert.Equal(2, vm.BookRules.Count);
        Assert.Contains(vm.BookRules, r => r.Rule.Kind == ReplacementRuleKind.Learned && r.Name == "本书水印 · 旧" && r.ShowBookTag);
        Assert.Contains(vm.BookRules, r => r.Rule.Kind == ReplacementRuleKind.Custom && r.Name == "旧仅本书自建" && r.ShowCustomTag && r.ShowBookTag);
        Assert.Contains("忽略键", vm.BookProfile.Ignored);
        // 未打开的书不会错挂绑定到这本书的旧仅本书规则
        ReplacementLegacyMigration.LoadGlobal(legacyGlobal, out var bookCustoms2);
        Assert.All(bookCustoms2.Keys, k => Assert.Equal(bookId, k));

        // 直接验证旧书配置迁移：学习规则 + 忽略表
        var legacyProfile = ReplacementLegacyMigration.LoadBook(legacyBook1, bookCustomRules);
        Assert.Contains(legacyProfile.Rules, r => r.Kind == ReplacementRuleKind.Learned && r.Name == "本书水印 · 旧");
        Assert.Contains(legacyProfile.Rules, r => r.Kind == ReplacementRuleKind.Custom && r.Name == "旧仅本书自建");
        Assert.Contains("忽略键", legacyProfile.Ignored);

        // 迁移结果写回新键，后续不再读旧键
        Assert.NotNull(await store.GetSettingAsync<string>("replace.global"));
        Assert.Equal("1", await store.GetSettingAsync<string>("replace.master"));
        Assert.NotNull(await store.GetSettingAsync<string>($"replace.book.{bookId}"));
    }

    [Fact]
    public async Task 设置页_两个入口与三级编辑返回_Esc与返回条分级()
    {
        var settings = await _host.CreateSettingsAsync();
        Assert.True(settings.IsHomeOpen);
        Assert.True(settings.Replacement.IsPendingConfirmation);
        Assert.Equal(5, settings.Toc.GlobalRules.Count);

        // 目录规则面板导航
        settings.OpenTocCommand.Execute(null);
        Assert.True(settings.IsTocOpen);
        Assert.False(settings.IsHomeOpen);
        settings.Toc.NewRuleCommand.Execute(null);
        Assert.True(settings.IsTocEditorOpen);
        settings.Toc.Editor.Name = "草稿";
        Assert.True(settings.HandleEscape());
        var tocConfirm = Assert.Single(_host.Confirms);
        Assert.Equal("放弃未保存的修改？", tocConfirm.Title);
        Assert.Equal("放弃未保存的修改？", tocConfirm.Title);
        _host.AcceptLastConfirm();
        Assert.False(settings.Toc.IsOpenEditor);
        Assert.True(settings.IsTocOpen);
        Assert.False(settings.HandleEscape());
        settings.BackToHomeCommand.Execute(null);
        Assert.True(settings.IsHomeOpen);

        // 替换净化面板导航
        settings.OpenReplacementCommand.Execute(null);
        Assert.True(settings.IsReplacementOpen);
        Assert.False(settings.IsHomeOpen);
        Assert.False(settings.IsReplacementEditorOpen);

        // 进入规则编辑（三级视图）
        settings.Replacement.NewRuleCommand.Execute(null);
        Assert.True(settings.Replacement.IsOpenEditor);
        Assert.True(settings.IsReplacementEditorOpen);
        Assert.False(settings.Replacement.IsListOpen);

        // 有未保存修改：Esc 只弹确认框，不退出
        settings.Replacement.Editor.Name = "草稿";
        Assert.True(settings.HandleEscape());
        var confirm = _host.Confirms[^1];
        Assert.Equal("放弃未保存的修改？", confirm.Title);
        Assert.True(settings.IsReplacementEditorOpen);

        _host.AcceptLastConfirm();
        Assert.False(settings.Replacement.IsOpenEditor);
        Assert.True(settings.IsReplacementOpen);
        Assert.False(settings.IsReplacementEditorOpen);
        Assert.True(settings.Replacement.IsListOpen);

        // 列表态 Esc 交还外层关闭二级面板
        Assert.False(settings.HandleEscape());

        // 返回条：编辑态先回列表，列表态回设置首页
        settings.Replacement.NewRuleCommand.Execute(null);
        settings.BackToHomeCommand.Execute(null);
        Assert.False(settings.Replacement.IsOpenEditor);   // 无修改直接关闭编辑
        Assert.True(settings.IsReplacementOpen);
        settings.BackToHomeCommand.Execute(null);
        Assert.True(settings.IsHomeOpen);
        Assert.False(settings.IsReplacementOpen);

        // 切到其他设置页：编辑区自动收起，不弹确认框
        int confirmsBeforeClose = _host.Confirms.Count;
        settings.OpenReplacementCommand.Execute(null);
        settings.Replacement.NewRuleCommand.Execute(null);
        settings.Replacement.Editor.Name = "草稿";
        settings.CloseSubPage();
        Assert.True(settings.IsHomeOpen);
        Assert.False(settings.Replacement.IsOpenEditor);
        Assert.Equal(confirmsBeforeClose, _host.Confirms.Count);   // 切页直接收起编辑区，不再弹确认框

        // 确认内置规则后入口不再「待确认」
        await settings.Replacement.SkipConfirmationAsync();
        Assert.False(settings.Replacement.IsPendingConfirmation);
        Assert.True(settings.Replacement.ShowSkippedHint);
    }
}
