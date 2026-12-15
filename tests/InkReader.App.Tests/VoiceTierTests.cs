using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.Speech;
using InkReader.Speech.Tencent;

namespace InkReader.App.Tests;

/// <summary>
/// 音色档位（规范 v2.6 §3.11）：目录三层、设置页四选一与说明行、
/// 切档只换未手改的默认音色、跨档音色名带档位短语。
/// </summary>
public sealed class VoiceTierTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();

    private async Task<(VoiceSettingsViewModel Panel, SpeechSettingsStore Speech)> CreatePanelAsync()
    {
        var store = _host.CreateStore();
        var values = await store.LoadAsync();
        var speech = new SpeechSettingsStore(store, _host.Library);
        speech.Load(values);
        var settings = new SettingsViewModel(store, new TtsService(), _host.Messenger, speech);
        return (settings.VoicePanel!, speech);
    }

    [Fact]
    public async Task 设置面板有四档且默认选中超自然二点零()
    {
        var (panel, _) = await CreatePanelAsync();

        Assert.True(panel.HasTiers);
        Assert.Equal(
            ["超自然 2.0", "超自然 1.0", "大模型", "精品"],
            panel.TierOptions.Select(t => t.Name));
        Assert.Single(panel.TierOptions, t => t.IsSelected && t.Id == TencentVoiceCatalog.TierSuper2);
        Assert.Equal(
            "23 个音色 · 约 2.5 元/万字（30 万字的书约 75 元）· 最新一代，默认",
            panel.TierSummary);
        Assert.Equal(["云大渊", "云大围", "云小团"], panel.DefaultSlots.Select(s => s.VoiceName));
    }

    [Fact]
    public async Task 切档把未改的默认音色换成新档预设并更新说明与提示()
    {
        var (panel, speech) = await CreatePanelAsync();

        await panel.SelectTierCommand.ExecuteAsync(
            panel.TierOptions.First(t => t.Id == TencentVoiceCatalog.TierLarge));

        Assert.Equal(TencentVoiceCatalog.TierLarge, speech.TierId);
        Assert.Equal(["智斌", "智宇", "智菊"], panel.DefaultSlots.Select(s => s.VoiceName));
        Assert.Equal(
            ["501000", "501003", "501002"],
            [speech.NarratorVoiceId, speech.MaleVoiceId, speech.FemaleVoiceId]);
        Assert.Equal(
            "8 个音色 · 约 1.2 元/万字起（30 万字的书约 36 元）· 语气自然，有「阅读男声 / 阅读女声」，性价比档",
            panel.TierSummary);
        Assert.False(panel.TierOptions.Single(t => t.Id == TencentVoiceCatalog.TierSuper2).IsSelected);
        Assert.True(panel.TierOptions.Single(t => t.Id == TencentVoiceCatalog.TierLarge).IsSelected);
        Assert.Contains("音色档位：大模型 · 默认音色换成 智斌 / 智宇 / 智菊", _host.Toasts);
    }

    [Fact]
    public async Task 手动改过的默认音色切档时保留并带跨档短语()
    {
        var (panel, _) = await CreatePanelAsync();
        var narrator = panel.DefaultSlots[0];

        // 手动把旁白改成「大模型」的智斌（跨档）
        panel.ToggleDefaultVoicePickerCommand.Execute(narrator);
        narrator.Picker.SelectTierCommand.Execute(narrator.Picker.TierChips.First(c => c.Id == "all"));
        narrator.Picker.SelectCommand.Execute(narrator.Picker.Options.First(o => o.Id == "501000"));
        Assert.True(await _host.WaitUntilAsync(() => Task.FromResult(narrator.VoiceName == "智斌 · 大模型")));

        // 从 2.0 切到 1.0：旁白保留（且仍带跨档短语），男声 / 女声换成 1.0 预设
        await panel.SelectTierCommand.ExecuteAsync(
            panel.TierOptions.First(t => t.Id == TencentVoiceCatalog.TierSuper1));

        Assert.Equal("智斌 · 大模型", panel.DefaultSlots[0].VoiceName);
        Assert.Equal("智小悟", panel.DefaultSlots[1].VoiceName);
        Assert.Equal("智小柔", panel.DefaultSlots[2].VoiceName);
        Assert.Contains("音色档位：超自然 1.0 · 已手动改过的默认音色保留", _host.Toasts);
    }

    [Fact]
    public async Task 切到音色所在档后跨档短语消失()
    {
        var (panel, speech) = await CreatePanelAsync();
        await speech.SetDefaultVoiceAsync(VoiceGender.Male, "501003");   // 手动改成大模型智宇
        panel.Reload();
        Assert.Equal("智宇 · 大模型", panel.DefaultSlots[1].VoiceName);

        await panel.SelectTierCommand.ExecuteAsync(
            panel.TierOptions.First(t => t.Id == TencentVoiceCatalog.TierLarge));

        Assert.Equal(["智斌", "智宇", "智菊"], panel.DefaultSlots.Select(s => s.VoiceName));
        Assert.EndsWith("已手动改过的默认音色保留", _host.Toasts.Last());
    }

    public void Dispose() => _host.Dispose();
}
