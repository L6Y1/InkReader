using System.Text;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.App.ViewModels.Speech;
using InkReader.Speech;

namespace InkReader.App.Tests;

/// <summary>
/// 朗读页签（规范 v2.7 §3.12）：旁白 / 固定角色 / 临时角色三组、组内搜索与计数、固定与删除联动、
/// 以及音色选择子页的进入 / 返回 / 选定（含未出场固定角色只保存）。
/// 只测视图模型与临时库，不联网、不播放。
/// </summary>
public sealed class SpeechPanelTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();
    private SpeechSettingsStore? _speech;
    private long _bookId;

    private async Task<(ReaderViewModel Reader, SpeechPanelViewModel Panel)> CreateAsync()
    {
        var store = _host.CreateStore();
        var values = await store.LoadAsync();
        _speech = new SpeechSettingsStore(store, _host.Library);
        _speech.Load(values);
        var settings = new SettingsViewModel(store, new TtsService(), _host.Messenger, _speech);
        var reader = new ReaderViewModel(_host.Library, settings, new TtsService(), _host.Messenger, _speech);
        string path = Path.Combine(_host.Dir, "角色面板书.txt");
        File.WriteAllText(path, "第一章 启程\n林晚说道。\n", new UTF8Encoding(false));
        await reader.OpenBookAsync(path);
        _bookId = (await _host.Library.GetShelfAsync()).Single().Id;
        return (reader, reader.Speech);
    }

    private SpeechSettingsStore CatalogOwner => _speech!;

    private List<SpeechRoleEntry> BaseEntries()
    {
        var catalog = CatalogOwner.Catalog;
        return
        [
            new SpeechRoleEntry(SpeechScript.NarratorSpeaker, RoleGender.Unknown, catalog.NarratorVoiceId, false, true),
            new SpeechRoleEntry("林晚", RoleGender.Female, "403019", false, true),
            new SpeechRoleEntry("沈知白", RoleGender.Male, "402002", true, true),
            new SpeechRoleEntry("周伯", RoleGender.Unknown, "403015", true, false),
        ];
    }

    private async Task<IReadOnlyList<FixedRoleVoice>> SavedFixedAsync()
    {
        var store = _host.CreateStore();
        var check = new SpeechSettingsStore(store, _host.Library);
        check.Load(await store.LoadAsync());
        return await check.GetFixedRolesAsync(_bookId);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(10);
        }
        Assert.True(condition(), "等待条件超时");
    }

    [Fact]
    public async Task 角色按旁白固定临时分组且当前说话人只有一个()
    {
        var (_, panel) = await CreateAsync();
        panel.LoadRoster(BaseEntries());

        Assert.True(panel.HasRoles);
        Assert.NotNull(panel.Narrator);
        Assert.False(panel.Narrator!.HasPin);
        Assert.False(panel.Narrator.IsFixed);
        Assert.Equal(panel.VoiceLabel(panel.Narrator.VoiceId), panel.Narrator.Subtitle);

        Assert.Equal("沈知白", Assert.Single(panel.FixedGroup.Present).Speaker);
        Assert.Equal("周伯", Assert.Single(panel.FixedGroup.Missing).Speaker);
        Assert.Equal("林晚", Assert.Single(panel.TempGroup.Present).Speaker);
        Assert.Equal("2", panel.FixedGroup.CountText);
        Assert.Equal("1", panel.TempGroup.CountText);
        Assert.True(panel.FixedGroup.ShowDivider);
        Assert.Equal("本章未出场 · 1", panel.FixedGroup.DividerText);
        Assert.False(panel.TempGroup.ShowDivider);

        var lin = panel.TempGroup.Present[0];
        var shen = panel.FixedGroup.Present[0];
        var zhou = panel.FixedGroup.Missing[0];
        Assert.True(shen.IsFixed);
        Assert.Contains("男声", shen.Subtitle);
        Assert.Contains("女声", lin.Subtitle);
        Assert.True(zhou.IsMissing);
        Assert.True(zhou.IsMissing && !zhou.IsPresent && zhou.IsFixed);

        // 当前朗读角色：全场只有一个是当前，未出场的固定角色永远不会被标成正在读
        panel.SetCurrentSpeaker("林晚");
        Assert.True(lin.IsCurrent);
        Assert.Equal("正在读", lin.StateLabel);
        Assert.False(shen.IsCurrent);
        panel.SetCurrentSpeaker("沈知白", paused: true);
        Assert.False(lin.IsCurrent);
        Assert.True(shen.IsCurrent);
        Assert.Equal("已暂停", shen.StateLabel);
        panel.SetCurrentSpeaker("周伯");
        Assert.DoesNotContain(new[] { panel.Narrator!, lin, shen, zhou }, r => r.IsCurrent);
    }

    [Fact]
    public async Task 组内搜索只筛角色名并更新计数与空态()
    {
        var (_, panel) = await CreateAsync();
        var entries = BaseEntries();
        entries.Add(new SpeechRoleEntry("Alice", RoleGender.Female, "403019", false, true));
        panel.LoadRoster(entries);

        // 固定组：去首尾空白、按出勤拆段、命中 / 总数、分隔行随命中数变化
        panel.FixedGroup.Query = " 沈 ";
        Assert.Equal("沈", panel.FixedGroup.Keyword);
        Assert.Equal(1, panel.FixedGroup.MatchCount);
        Assert.Equal("1 / 2", panel.FixedGroup.CountText);
        Assert.False(panel.FixedGroup.ShowDivider);
        Assert.False(panel.FixedGroup.ShowEmpty);

        // 只匹配角色名：不匹配性别、音色名等副行信息
        panel.FixedGroup.Query = "女";
        Assert.True(panel.FixedGroup.ShowEmpty);
        Assert.Equal("没有匹配的固定角色", panel.FixedGroup.EmptyText);
        Assert.Equal("0 / 2", panel.FixedGroup.CountText);

        // 忽视拉丁字母大小写；临时组搜索互不影响
        panel.TempGroup.Query = "ali";
        Assert.Equal(1, panel.TempGroup.MatchCount);
        Assert.Equal("1 / 2", panel.TempGroup.CountText);
        Assert.Equal("Alice", Assert.Single(panel.TempGroup.Present).Speaker);

        // 清空命令恢复总数与全部成员
        panel.FixedGroup.ClearQueryCommand.Execute(null);
        panel.TempGroup.ClearQueryCommand.Execute(null);
        Assert.Equal(string.Empty, panel.FixedGroup.Query);
        Assert.Equal("2", panel.FixedGroup.CountText);
        Assert.Equal("2", panel.TempGroup.CountText);
        Assert.True(panel.FixedGroup.ShowDivider);

        // 无匹配的未出场角色：分隔行 K 随命中数变
        panel.FixedGroup.Query = "周";
        Assert.Single(panel.FixedGroup.Missing);
        Assert.Equal("本章未出场 · 1", panel.FixedGroup.DividerText);
        Assert.Equal("1 / 2", panel.FixedGroup.CountText);

        // 重新载入角色表：搜索词清空
        panel.LoadRoster(BaseEntries());
        Assert.Equal(string.Empty, panel.FixedGroup.Query);
        Assert.Equal(string.Empty, panel.TempGroup.Query);
    }

    [Fact]
    public async Task 空态文案在固定和临时都为0时显示且高度不变()
    {
        var (_, panel) = await CreateAsync();
        panel.LoadRoster(
        [
            new SpeechRoleEntry(SpeechScript.NarratorSpeaker, RoleGender.Unknown, CatalogOwner.Catalog.NarratorVoiceId, false, true),
        ]);

        Assert.True(panel.HasRoles);
        Assert.Equal(0, panel.FixedGroup.Total);
        Assert.True(panel.FixedGroup.ShowEmpty);
        Assert.Equal("还没有固定角色：点临时角色右侧的图钉，把当前音色按本书保存。", panel.FixedGroup.EmptyText);
        Assert.False(panel.FixedGroup.HasMembers);
        Assert.Equal(0, panel.TempGroup.Total);
        Assert.True(panel.TempGroup.ShowEmpty);
        Assert.Equal("本章角色都已设为固定。", panel.TempGroup.EmptyText);

        panel.Clear();
        Assert.False(panel.HasRoles);
        Assert.Null(panel.Narrator);
    }

    [Fact]
    public async Task 设为固定清固定组搜索词删除固定清临时组搜索词()
    {
        var (_, panel) = await CreateAsync();
        await CatalogOwner.SetFixedRoleVoiceAsync(_bookId, "沈知白", "402002");
        await CatalogOwner.SetFixedRoleVoiceAsync(_bookId, "周伯", "403015");
        panel.LoadRoster(BaseEntries());
        var lin = panel.TempGroup.Present[0];

        // 设为固定：移到固定组出场段（分隔行之前），清空固定组搜索词，临时组搜索词不动
        panel.FixedGroup.Query = "沈";
        panel.TempGroup.Query = "林";
        await panel.ToggleFixedCommand.ExecuteAsync(lin);

        Assert.True(lin.IsFixed);
        Assert.Equal("删除固定角色", lin.PinTooltip);
        Assert.Equal(string.Empty, panel.FixedGroup.Query);
        Assert.Equal("林", panel.TempGroup.Query);
        Assert.Equal(["林晚", "沈知白"], panel.FixedGroup.Present.Select(r => r.Speaker).ToArray());
        Assert.Single(panel.FixedGroup.Missing);
        Assert.Equal(0, panel.TempGroup.Total);
        Assert.Equal("本章角色都已设为固定。", panel.TempGroup.EmptyText);
        Assert.Contains($"已设为固定角色：林晚 · {panel.VoiceLabel(lin.VoiceId)}", _host.Toasts.Last());
        Assert.Equal("林晚", Assert.Single(await SavedFixedAsync(), r => r.Speaker == "林晚").Speaker);

        // 删除本章出场的固定角色：落回临时组、清空临时组搜索词，固定组搜索词不动
        panel.FixedGroup.Query = "沈";
        await panel.ToggleFixedCommand.ExecuteAsync(lin);

        Assert.False(lin.IsFixed);
        Assert.Equal("设为固定角色", lin.PinTooltip);
        Assert.Equal("沈", panel.FixedGroup.Query);
        Assert.Equal(string.Empty, panel.TempGroup.Query);
        Assert.Equal(["林晚"], panel.TempGroup.Present.Select(r => r.Speaker).ToArray());
        Assert.Single(panel.FixedGroup.Present);
        Assert.Contains("已删除固定角色：林晚", _host.Toasts.Last());
        Assert.DoesNotContain(await SavedFixedAsync(), r => r.Speaker == "林晚");

        // 删除本章未出场的固定角色：行消失、分隔行消失，保留固定组搜索词
        panel.FixedGroup.Query = "周";
        var zhou = panel.FixedGroup.Missing[0];
        await panel.ToggleFixedCommand.ExecuteAsync(zhou);

        Assert.Equal("周", panel.FixedGroup.Query);
        Assert.Empty(panel.FixedGroup.Missing);
        Assert.False(panel.FixedGroup.ShowDivider);
        Assert.True(panel.FixedGroup.ShowEmpty);
        Assert.Equal("没有匹配的固定角色", panel.FixedGroup.EmptyText);
        Assert.Equal(1, panel.TempGroup.Total);
        Assert.Contains("已删除固定角色：周伯", _host.Toasts.Last());
        Assert.DoesNotContain(await SavedFixedAsync(), r => r.Speaker == "周伯");
    }

    [Fact]
    public async Task 进入子页返回不改音色选定临时角色只改本章并自动返回()
    {
        var (_, panel) = await CreateAsync();
        panel.LoadRoster(BaseEntries());
        var lin = panel.TempGroup.Present[0];
        int beforeToasts = _host.Toasts.Count;

        panel.OpenRolePickerCommand.Execute(lin);
        Assert.True(panel.IsPickingVoice);
        Assert.True(panel.Picker.IsOpen);
        Assert.Equal("林晚", panel.PickingName);
        Assert.Equal($"临时角色 · 当前 {panel.VoiceLabel(lin.VoiceId)}", panel.PickingSubtitle);
        Assert.Equal("选定音色后自动返回角色列表，下一句起生效；试听会先停下正在进行的朗读；Esc 返回角色列表。",
            panel.PickNote);

        // 返回：不改音色、不弹 toast、关闭选择器
        panel.CloseRolePickerCommand.Execute(null);
        Assert.False(panel.IsPickingVoice);
        Assert.False(panel.Picker.IsOpen);
        Assert.Equal("403019", lin.VoiceId);
        Assert.Equal(beforeToasts, _host.Toasts.Count);

        // 未出场固定角色：副行带「本章未出场」，底部说明换成只保存
        var zhou = panel.FixedGroup.Missing[0];
        panel.OpenRolePickerCommand.Execute(zhou);
        Assert.Equal($"固定角色 · 本章未出场 · 当前 {panel.VoiceLabel(zhou.VoiceId)}", panel.PickingSubtitle);
        Assert.Equal("该角色本章未出场：选定后只保存音色，下次出场时使用；Esc 返回角色列表。", panel.PickNote);
        panel.CloseRolePickerCommand.Execute(null);

        // 选定临时角色的新音色：自动返回、只改本章内存、不写入固定表
        panel.OpenRolePickerCommand.Execute(lin);
        var option = panel.Picker.Options.First(o => !o.IsCurrent);
        panel.Picker.SelectCommand.Execute(option);
        await WaitUntilAsync(() => !panel.IsPickingVoice);

        Assert.False(panel.Picker.IsOpen);
        Assert.Equal(option.Id, lin.VoiceId);
        Assert.Equal($"林晚 → {panel.VoiceLabel(option.Id)} · 下一句生效", _host.Toasts.Last());
        Assert.False(await CatalogOwner.IsFixedRoleAsync(_bookId, "林晚"));
        Assert.DoesNotContain(await SavedFixedAsync(), r => r.Speaker == "林晚");
    }

    [Fact]
    public async Task 固定角色与旁白选音色分别写回固定表和默认旁白()
    {
        var (_, panel) = await CreateAsync();
        await CatalogOwner.SetFixedRoleVoiceAsync(_bookId, "沈知白", "402002");
        await CatalogOwner.SetFixedRoleVoiceAsync(_bookId, "周伯", "403015");
        panel.LoadRoster(BaseEntries());
        var shen = panel.FixedGroup.Present[0];
        var zhou = panel.FixedGroup.Missing[0];
        var narrator = panel.Narrator!;

        // 未出场固定角色：选定后只保存（toast 用「已保存」）
        panel.OpenRolePickerCommand.Execute(zhou);
        var zhouOption = panel.Picker.Options.First(o => !o.IsCurrent);
        panel.Picker.SelectCommand.Execute(zhouOption);
        await WaitUntilAsync(() => !panel.IsPickingVoice);

        Assert.Contains($"周伯 → {panel.VoiceLabel(zhouOption.Id)} · 已保存", _host.Toasts.Last());
        Assert.Equal(zhouOption.Id, zhou.VoiceId);
        Assert.Equal(zhouOption.Id, Assert.Single(await SavedFixedAsync(), r => r.Speaker == "周伯").VoiceId);

        // 本章出场的固定角色：写回固定表，toast 用「下一句生效」
        panel.OpenRolePickerCommand.Execute(shen);
        var shenOption = panel.Picker.Options.First(o => !o.IsCurrent);
        panel.Picker.SelectCommand.Execute(shenOption);
        await WaitUntilAsync(() => !panel.IsPickingVoice);

        Assert.Contains($"沈知白 → {panel.VoiceLabel(shenOption.Id)} · 下一句生效", _host.Toasts.Last());
        Assert.Equal(shenOption.Id, shen.VoiceId);
        Assert.Equal(shenOption.Id, Assert.Single(await SavedFixedAsync(), r => r.Speaker == "沈知白").VoiceId);

        // 旁白：写默认旁白音色（与设置共用），不进固定表
        panel.OpenRolePickerCommand.Execute(narrator);
        Assert.Equal($"旁白 · 当前 {panel.VoiceLabel(narrator.VoiceId)}", panel.PickingSubtitle);
        var narratorOption = panel.Picker.Options.First(o => !o.IsCurrent);
        panel.Picker.SelectCommand.Execute(narratorOption);
        await WaitUntilAsync(() => !panel.IsPickingVoice);

        Assert.Equal(narratorOption.Id, CatalogOwner.NarratorVoiceId);
        Assert.Equal(narratorOption.Id, narrator.VoiceId);
        Assert.DoesNotContain(await SavedFixedAsync(), r => r.Speaker == SpeechScript.NarratorSpeaker);
    }

    [Fact]
    public async Task 切档离开页签重新载入都会收起子页并清空搜索词()
    {
        var (_, panel) = await CreateAsync();
        panel.LoadRoster(BaseEntries());

        panel.FixedGroup.Query = "沈";
        panel.TempGroup.Query = "林";
        panel.OpenRolePickerCommand.Execute(panel.TempGroup.Present[0]);
        Assert.True(panel.IsPickingVoice);

        // 切换音色档位：收起子页、清空两组搜索词、刷新跨档后缀
        await CatalogOwner.SetTierAsync("premium");
        Assert.False(panel.IsPickingVoice);
        Assert.False(panel.Picker.IsOpen);
        Assert.Equal(string.Empty, panel.FixedGroup.Query);
        Assert.Equal(string.Empty, panel.TempGroup.Query);
        Assert.Contains("·", panel.FixedGroup.Present[0].Subtitle);

        // 离开朗读页签：同样收起子页并清空搜索词
        panel.FixedGroup.Query = "沈";
        panel.TempGroup.Query = "林";
        panel.OpenRolePickerCommand.Execute(panel.TempGroup.Present[0]);
        panel.OnLeavingPanel();
        Assert.False(panel.IsPickingVoice);
        Assert.Equal(string.Empty, panel.FixedGroup.Query);
        Assert.Equal(string.Empty, panel.TempGroup.Query);

        // 重新分析 / 换章重新载入角色表：子页关闭、搜索词清空
        panel.TempGroup.Query = "林";
        panel.OpenRolePickerCommand.Execute(panel.TempGroup.Present[0]);
        panel.LoadRoster(BaseEntries());
        Assert.False(panel.IsPickingVoice);
        Assert.Equal(string.Empty, panel.TempGroup.Query);
    }

    public void Dispose() => _host.Dispose();
}
