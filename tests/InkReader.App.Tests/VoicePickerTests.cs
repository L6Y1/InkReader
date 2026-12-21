using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.App.ViewModels.Speech;
using InkReader.Speech;
using InkReader.Speech.Doubao;
using InkReader.Speech.Tencent;

namespace InkReader.App.Tests;

/// <summary>
/// 音色选择器（规范 v2.4 §3.8）：朗读页签的角色行与设置 · 朗读的默认音色行共用，
/// 所以「列出全部音色、标出当前、按名字或描述筛选、选中与试听交给回调」只在这里验一次。
/// </summary>
public sealed class VoicePickerTests
{
    private static readonly VoiceCatalog Catalog = TencentVoiceCatalog.Create();

    [Fact]
    public void 展开时默认停在当前音色所在档并只标一个当前()
    {
        var picker = new VoicePickerViewModel(Catalog);

        picker.Open("402002", _ => { }, _ => { });   // 402002 在超自然 2.0

        Assert.True(picker.IsOpen);
        Assert.Equal(TencentVoiceCatalog.TierSuper2, picker.SelectedTierId);
        Assert.Equal(Catalog.VoicesIn(TencentVoiceCatalog.TierSuper2).Count, picker.Options.Count);
        Assert.Equal(5, picker.TierChips.Count);   // 全部 / 2.0 / 1.0 / 大模型 / 精品
        Assert.True(picker.HasTierFilter);
        Assert.Single(picker.TierChips, c => c.IsSelected && c.Id == TencentVoiceCatalog.TierSuper2);
        var current = Assert.Single(picker.Options, o => o.IsCurrent);
        Assert.Equal("402002", current.Id);
        Assert.Equal(Catalog.NameOf("402002"), current.Name);
    }

    [Fact]
    public void 按音色名或描述筛选且不区分大小写()
    {
        var picker = new VoicePickerViewModel(Catalog);
        picker.Open(Catalog.NarratorVoiceId, _ => { }, _ => { });   // 默认 2.0 档

        picker.Filter = "云大渊";
        var byName = Assert.Single(picker.Options);
        Assert.Equal("403015", byName.Id);

        picker.Filter = "童";
        Assert.NotEmpty(picker.Options);
        Assert.All(picker.Options, o => Assert.Contains("童", o.Name + o.Description));

        picker.Filter = "没有这个音色";
        Assert.Empty(picker.Options);
        Assert.Equal("本档位没有匹配的音色", picker.EmptyText);
    }

    [Fact]
    public void 重新展开会清掉上次的筛选()
    {
        var picker = new VoicePickerViewModel(Catalog);
        picker.Open(null, _ => { }, _ => { });
        picker.Filter = "云大渊";
        Assert.Single(picker.Options);

        picker.Open(null, _ => { }, _ => { });

        Assert.Equal(string.Empty, picker.Filter);
        // 没有当前音色、也没传设置档位：停默认档（超自然 2.0）
        Assert.Equal(TencentVoiceCatalog.TierSuper2, picker.SelectedTierId);
        Assert.Equal(Catalog.VoicesIn(TencentVoiceCatalog.TierSuper2).Count, picker.Options.Count);
    }

    [Fact]
    public void 切到全部档位时跨档列出且元信息带档位短名()
    {
        var picker = new VoicePickerViewModel(Catalog);
        picker.Open("402002", _ => { }, _ => { });
        Assert.Equal("超自然 2.0 · 23 个音色 · 约 2.5 元/万字", picker.TierSummary);

        picker.SelectTierCommand.Execute(picker.TierChips.First(c => c.Id == "all"));

        Assert.Equal("all", picker.SelectedTierId);
        Assert.Equal(49, picker.Options.Count);
        Assert.Equal("全部档位 · 49 个音色 · 按音色所属档位计费", picker.TierSummary);
        var premium = picker.Options.First(o => o.Id == "101030");
        Assert.Equal("精品 · 通用男声 · 中 · 16k", premium.Description);
        var large = picker.Options.First(o => o.Id == "501000");
        Assert.StartsWith("大模型 · ", large.Description);
        Assert.Contains(picker.TierChips, c => c.Label == "精品" && c.IsSelected == false);
    }

    [Fact]
    public void 切到单档时说明行与元信息跟着换()
    {
        var picker = new VoicePickerViewModel(Catalog);
        picker.Open("402002", _ => { }, _ => { });

        picker.SelectTierCommand.Execute(picker.TierChips.First(c => c.Label == "大模型"));

        Assert.Equal(TencentVoiceCatalog.TierLarge, picker.SelectedTierId);
        Assert.Equal(8, picker.Options.Count);
        Assert.Equal("大模型 · 8 个音色 · 约 1.2 元/万字起", picker.TierSummary);
        Assert.Contains(picker.Options, o => o.Id == "501000");
        Assert.DoesNotContain(picker.Options, o => o.Description.StartsWith("大模型 · ", StringComparison.Ordinal));
        Assert.All(picker.Options, o => Assert.Equal(TencentVoiceCatalog.TierLarge, Catalog.Find(o.Id)!.TierId));
    }

    [Fact]
    public void 单档没有结果时可一键在全部档位里搜并保留关键字()
    {
        var picker = new VoicePickerViewModel(Catalog);
        picker.Open("402002", _ => { }, _ => { });   // 2.0 档

        picker.Filter = "智斌";

        Assert.Empty(picker.Options);
        Assert.True(picker.IsEmpty);
        Assert.True(picker.CanSearchAllTiers);
        Assert.Equal("本档位没有匹配的音色", picker.EmptyText);

        picker.SearchAllTiersCommand.Execute(null);

        Assert.Equal("all", picker.SelectedTierId);
        Assert.Equal("智斌", picker.Filter);   // 关键字保留
        var hit = Assert.Single(picker.Options);
        Assert.Equal("501000", hit.Id);
        Assert.Contains("大模型", hit.Description);
        Assert.False(picker.CanSearchAllTiers);

        picker.Filter = "没有这个音色";
        Assert.Equal("没有匹配的音色", picker.EmptyText);
        Assert.False(picker.CanSearchAllTiers);
    }

    [Fact]
    public void 打开时没有当前音色取设置里的当前档位()
    {
        var picker = new VoicePickerViewModel(Catalog);

        picker.Open(null, _ => { }, _ => { }, currentTierId: TencentVoiceCatalog.TierLarge);

        Assert.Equal(TencentVoiceCatalog.TierLarge, picker.SelectedTierId);
        Assert.Equal(8, picker.Options.Count);
    }

    [Fact]
    public void 收起后断开回调并清空列表()
    {
        var picker = new VoicePickerViewModel(Catalog);
        string? selected = null;
        picker.Open(null, id => selected = id, _ => { });
        var option = picker.Options[0];

        picker.Close();
        picker.SelectCommand.Execute(option);

        Assert.False(picker.IsOpen);
        Assert.Empty(picker.Options);
        Assert.Empty(picker.TierChips);
        Assert.False(picker.HasTierFilter);
        Assert.Null(selected);   // 收起后回调已断开，不会再去改音色
    }

    [Fact]
    public void 选中与试听把音色交给宿主回调()
    {
        var picker = new VoicePickerViewModel(Catalog);
        string? selected = null;
        string? trialed = null;
        picker.Open(null, id => selected = id, id => trialed = id);
        var option = picker.Options[2];

        picker.SelectCommand.Execute(option);
        picker.TrialCommand.Execute(option);

        Assert.Equal(option.Id, selected);
        Assert.Equal(option.Id, trialed);
    }

    [Fact]
    public async Task 点默认音色行展开选择器并写回所选音色()
    {
        using var host = await TestHost.CreateAsync();
        var (panel, speech) = await CreatePanelAsync(host);

        var narrator = panel.DefaultSlots[0];
        panel.ToggleDefaultVoicePickerCommand.Execute(narrator);
        Assert.True(narrator.IsExpanded);
        Assert.True(narrator.Picker.IsOpen);
        Assert.Equal(TencentVoiceCatalog.TierSuper2, narrator.Picker.SelectedTierId);
        Assert.Equal(speech.Catalog.VoicesIn(TencentVoiceCatalog.TierSuper2).Count, narrator.Picker.Options.Count);

        var other = narrator.Picker.Options.First(o => !o.IsCurrent);
        string maleBefore = speech.MaleVoiceId;
        narrator.Picker.SelectCommand.Execute(other);
        await host.WaitUntilAsync(() => Task.FromResult(speech.NarratorVoiceId == other.Id));

        Assert.Equal(other.Id, speech.NarratorVoiceId);
        Assert.Equal(other.Name, narrator.VoiceName);
        Assert.False(narrator.IsExpanded);
        Assert.False(narrator.Picker.IsOpen);
        Assert.Equal(maleBefore, speech.MaleVoiceId);   // 只改被点的那一行
        Assert.Equal(other.Id, panel.NarratorVoiceId);
    }

    [Fact]
    public async Task 默认音色的试听发一条试听消息由阅读页播放()
    {
        using var host = await TestHost.CreateAsync();
        var (panel, _) = await CreatePanelAsync(host);
        Messages.PreviewVoice? received = null;
        host.Messenger.Register<Messages.PreviewVoice>(this, (_, message) => received = message);

        var male = panel.DefaultSlots[1];
        panel.ToggleDefaultVoicePickerCommand.Execute(male);
        var option = male.Picker.Options[0];
        male.Picker.TrialCommand.Execute(option);

        await host.WaitUntilAsync(() => Task.FromResult(received is not null));
        Assert.Equal(option.Id, received?.VoiceId);
    }

    [Fact]
    public void 默认音色行的头像取标签首字()
    {
        DefaultVoiceSlotVm[] slots =
        [
            new("旁白", VoiceGender.Unspecified, Catalog),
            new("男声", VoiceGender.Male, Catalog),
            new("女声", VoiceGender.Female, Catalog),
        ];

        Assert.Equal(["旁", "男", "女"], slots.Select(s => s.Initial));
    }

    private static VoiceCatalog DoubaoCatalog() => DoubaoVoiceCatalog.Create(
    [
        new("multi_male_qingcang_v3_uranus_bigtts", "擎苍", VoiceGender.Male, "有声阅读 · 男 · 中年", AgeGroup.Middle, TierId: DoubaoVoiceCatalog.TierId),
        new("multi_male_xuanyijieshuo_v3_uranus_bigtts", "悬疑解说", VoiceGender.Male, "有声阅读 · 男 · 青年", AgeGroup.Young, TierId: DoubaoVoiceCatalog.TierId),
        new("multi_female_wenroushunv_v3_uranus_bigtts", "温柔淑女", VoiceGender.Female, "通用场景 · 女 · 青年", AgeGroup.Young, TierId: DoubaoVoiceCatalog.TierId),
        new("multi_male_silang_v3_uranus_bigtts", "四郎", VoiceGender.Male, "角色扮演 · 男 · 青年", AgeGroup.Young, TierId: DoubaoVoiceCatalog.TierId),
    ]);

    [Fact]
    public void 单档平台不显示档位胶囊但保留说明行且可搜索()
    {
        var picker = new VoicePickerViewModel(DoubaoCatalog());

        picker.Open(null, _ => { }, _ => { });

        Assert.True(picker.IsOpen);
        Assert.Empty(picker.TierChips);
        Assert.False(picker.HasTierFilter);
        Assert.True(picker.ShowTierSummary);
        Assert.Equal("豆包 3.0 · 4 个音色 · 约 1.47 元/万字符", picker.TierSummary);
        Assert.Equal(4, picker.Options.Count);
        Assert.Equal(
            ["有声阅读 · 男 · 中年", "有声阅读 · 男 · 青年", "通用场景 · 女 · 青年", "角色扮演 · 男 · 青年"],
            picker.Options.Select(o => o.Description));

        picker.Filter = "角色扮演";
        var hit = Assert.Single(picker.Options);
        Assert.Equal("四郎", hit.Name);
        Assert.Equal("角色扮演 · 男 · 青年", hit.Description);

        picker.Filter = "儿童";
        Assert.Empty(picker.Options);
        Assert.True(picker.IsEmpty);
        Assert.Equal("没有匹配的音色", picker.EmptyText);
        Assert.False(picker.CanSearchAllTiers);

        picker.Close();
        Assert.False(picker.ShowTierSummary);
        Assert.False(picker.HasTierFilter);
    }

    [Fact]
    public void 目录按需读取切换平台后展开中的选择器读到新目录()
    {
        var doubao = DoubaoCatalog();
        VoiceCatalog current = Catalog;
        var picker = new VoicePickerViewModel(() => current);
        picker.Open(null, _ => { }, _ => { });
        Assert.Equal(5, picker.TierChips.Count);
        Assert.Equal(23, picker.Options.Count);

        current = doubao;
        picker.OnCatalogChanged();

        Assert.Empty(picker.TierChips);
        Assert.False(picker.HasTierFilter);
        Assert.True(picker.ShowTierSummary);
        Assert.Equal("豆包 3.0 · 4 个音色 · 约 1.47 元/万字符", picker.TierSummary);
        Assert.Equal(4, picker.Options.Count);
    }

    [Fact]
    public void 槽内紧凑形态隐藏档位胶囊与说明且之后能恢复()
    {
        var picker = new VoicePickerViewModel(Catalog);

        // 设置页默认音色槽内（chips:false）：VM 仍生成胶囊，供朗读页签选择子页复用，但紧凑形态不渲染
        picker.Open("402002", _ => { }, _ => { }, showTierChips: false);

        Assert.True(picker.IsOpen);
        Assert.Equal(5, picker.TierChips.Count);
        Assert.False(picker.HasTierFilter);
        Assert.False(picker.ShowTierSummary);
        Assert.Equal(Catalog.VoicesIn(TencentVoiceCatalog.TierSuper2).Count, picker.Options.Count);
        Assert.Single(picker.Options, o => o.IsCurrent && o.Id == "402002");

        // 朗读页签子页以默认形态打开：胶囊与说明恢复
        picker.Open("402002", _ => { }, _ => { });
        Assert.True(picker.HasTierFilter);
        Assert.True(picker.ShowTierSummary);

        // 紧凑打开 → 关闭 → 默认形态再打开：不残留紧凑标记
        picker.Open("402002", _ => { }, _ => { }, showTierChips: false);
        Assert.False(picker.HasTierFilter);
        picker.Close();
        picker.Open("402002", _ => { }, _ => { });
        Assert.True(picker.HasTierFilter);
        Assert.True(picker.ShowTierSummary);
    }

    [Fact]
    public void 试听状态只标当前项并在结束消息到达后复位()
    {
        var messenger = new WeakReferenceMessenger();
        var picker = new VoicePickerViewModel(() => Catalog, messenger);
        picker.Open(Catalog.NarratorVoiceId, _ => { }, _ => { });
        var target = picker.Options.First(o => !o.IsCurrent);

        picker.TrialCommand.Execute(target);

        Assert.True(target.IsTrialPlaying);
        Assert.Single(picker.Options, o => o.IsTrialPlaying);

        // 换一个试听：上一项复位，只留当前项
        var other = picker.Options.First(o => !ReferenceEquals(o, target));
        picker.TrialCommand.Execute(other);
        Assert.False(target.IsTrialPlaying);
        Assert.True(other.IsTrialPlaying);
        Assert.Single(picker.Options, o => o.IsTrialPlaying);

        // 试听结束（自然播完 / 被打断 / 失败都会发）：对应项复位
        messenger.Send(new Messages.PreviewVoiceEnded(other.Id));
        Assert.False(other.IsTrialPlaying);
        Assert.DoesNotContain(picker.Options, o => o.IsTrialPlaying);
    }

    private static async Task<(VoiceSettingsViewModel Panel, SpeechSettingsStore Speech)> CreatePanelAsync(TestHost host)
    {
        var store = host.CreateStore();
        var values = await store.LoadAsync();
        var speech = new SpeechSettingsStore(store, host.Library);
        speech.Load(values);
        var settings = new SettingsViewModel(store, new TtsService(), host.Messenger, speech);
        return (settings.VoicePanel!, speech);
    }
}
