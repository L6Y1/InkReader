using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.App.ViewModels.Speech;
using InkReader.Speech;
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
    public void 展开时列出全部音色并只标一个当前()
    {
        var picker = new VoicePickerViewModel(Catalog);

        picker.Open("402002", _ => { }, _ => { });

        Assert.True(picker.IsOpen);
        Assert.Equal(Catalog.Voices.Count, picker.Options.Count);
        var current = Assert.Single(picker.Options, o => o.IsCurrent);
        Assert.Equal("402002", current.Id);
        Assert.Equal(Catalog.NameOf("402002"), current.Name);
    }

    [Fact]
    public void 按音色名或描述筛选且不区分大小写()
    {
        var picker = new VoicePickerViewModel(Catalog);
        picker.Open(Catalog.NarratorVoiceId, _ => { }, _ => { });

        picker.Filter = "云大渊";
        var byName = Assert.Single(picker.Options);
        Assert.Equal("403015", byName.Id);

        picker.Filter = "童";
        Assert.NotEmpty(picker.Options);
        Assert.All(picker.Options, o => Assert.Contains("童", o.Name + o.Description));

        picker.Filter = "没有这个音色";
        Assert.Empty(picker.Options);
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
        Assert.Equal(Catalog.Voices.Count, picker.Options.Count);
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
        Assert.Equal(speech.Catalog.Voices.Count, narrator.Picker.Options.Count);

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
