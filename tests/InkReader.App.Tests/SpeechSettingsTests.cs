using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.Speech;

namespace InkReader.App.Tests;

/// <summary>
/// 朗读设置的持久化：密钥只落密文、只回显末 4 位；角色映射按书保存；朗读方式默认离线。
/// </summary>
public sealed class SpeechSettingsTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();

    private async Task<(SpeechSettingsStore Speech, SettingsStore Store)> CreateAsync()
    {
        var store = _host.CreateStore();
        var values = await store.LoadAsync();
        var speech = new SpeechSettingsStore(store, _host.Library);
        speech.Load(values);
        return (speech, store);
    }

    [Fact]
    public async Task 缺省是系统朗读且没有密钥()
    {
        var (speech, _) = await CreateAsync();

        Assert.Equal(TtsReadMode.System, speech.Mode);
        Assert.False(speech.IsCloudConfigured);
        Assert.False(speech.HasAiService);
        Assert.Null(speech.TencentSecretIdMask);
        Assert.Null(speech.AiApiKeyMask);
        Assert.Equal(speech.Catalog.NarratorVoiceId, speech.NarratorVoiceId);
        Assert.Equal(speech.Catalog.MaleVoiceId, speech.MaleVoiceId);
        Assert.Equal(speech.Catalog.FemaleVoiceId, speech.FemaleVoiceId);
    }

    [Fact]
    public async Task 密钥只存密文且界面只显示末四位()
    {
        var (speech, _) = await CreateAsync();

        await speech.SetTencentSecretAsync("AKIDexample8f21", "secretKey-8f21");

        Assert.True(speech.IsCloudConfigured);
        Assert.Equal("已保存 · ****8f21", speech.TencentSecretIdMask);

        string? stored = await _host.Library.GetSettingAsync<string>(SettingsStore.KeySecretTencentId);
        Assert.NotNull(stored);
        Assert.DoesNotContain("AKIDexample", stored);
        Assert.NotEqual("AKIDexample8f21", stored);

        // 重开程序（重新读库）仍然可用
        var (reloaded, _) = await CreateAsync();
        Assert.True(reloaded.IsCloudConfigured);
        Assert.Equal("AKIDexample8f21", reloaded.TencentSecretId);
    }

    [Fact]
    public async Task 朗读方式变更会通知并持久化()
    {
        var (speech, _) = await CreateAsync();
        int changes = 0;
        speech.ModeChanged += (_, _) => changes++;

        await speech.SetModeAsync(TtsReadMode.Cloud);

        Assert.Equal(TtsReadMode.Cloud, speech.Mode);
        Assert.Equal(1, changes);

        var (reloaded, _) = await CreateAsync();
        Assert.Equal(TtsReadMode.Cloud, reloaded.Mode);
    }

    [Fact]
    public async Task 重复设置同一种方式不重复通知()
    {
        var (speech, _) = await CreateAsync();
        await speech.SetModeAsync(TtsReadMode.Cloud);
        int changes = 0;
        speech.ModeChanged += (_, _) => changes++;

        await speech.SetModeAsync(TtsReadMode.Cloud);

        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task 角色音色按书保存并补上旁白默认()
    {
        var (speech, _) = await CreateAsync();

        await speech.SetRoleVoiceAsync(bookId: 42, "林晚", "402000");
        await speech.SetRoleVoiceAsync(bookId: 42, "沈知白", "403015");

        var map = await speech.GetEffectiveRoleVoicesAsync(42);
        Assert.Equal("402000", map["林晚"]);
        Assert.Equal("403015", map["沈知白"]);
        Assert.Equal(speech.NarratorVoiceId, map[SpeechScript.NarratorSpeaker]);

        // 另一本书不受影响
        Assert.Empty(await speech.GetRoleVoicesAsync(bookId: 43));

        var (reloaded, _) = await CreateAsync();
        Assert.Equal("402000", (await reloaded.GetRoleVoicesAsync(42))["林晚"]);
    }

    [Fact]
    public async Task 目录里没有的音色落回默认值()
    {
        var (speech, _) = await CreateAsync();

        await speech.SetRoleVoiceAsync(bookId: 7, "林晚", "已经下架的音色");

        Assert.Equal(speech.Catalog.NarratorVoiceId, (await speech.GetRoleVoicesAsync(7))["林晚"]);
    }

    [Fact]
    public async Task 自动分配的音色写回本书映射并且不再改动()
    {
        var (speech, _) = await CreateAsync();

        // 第一次朗读：分配器给出音色，这里负责记住
        var first = await speech.RememberRoleVoicesAsync(9,
        [
            new RoleVoice(SpeechScript.NarratorSpeaker, RoleGender.Unknown, speech.NarratorVoiceId),
            new RoleVoice("林晚", RoleGender.Female, "403019"),
            new RoleVoice("沈知白", RoleGender.Male, "403016"),
            new RoleVoice("神秘人", RoleGender.Unknown, speech.NarratorVoiceId),   // 性别未知不记
        ]);

        Assert.Equal("403019", first["林晚"]);
        Assert.Equal("403016", first["沈知白"]);
        Assert.False(first.ContainsKey("神秘人"));

        // 重开程序：映射还在，下一章就算候选变了也不会换音色
        var (reloaded, _) = await CreateAsync();
        var map = await reloaded.GetRoleVoicesAsync(9);
        Assert.Equal("403019", map["林晚"]);
        Assert.Equal("403016", map["沈知白"]);

        var second = await reloaded.RememberRoleVoicesAsync(9,
        [
            new RoleVoice("林晚", RoleGender.Female, "403020"),
            new RoleVoice("沈知白", RoleGender.Male, "403021"),
        ]);
        Assert.Equal("403019", second["林晚"]);   // 已有映射不被覆盖
        Assert.Equal("403016", second["沈知白"]);
    }

    [Fact]
    public async Task 默认音色持久化()
    {
        var (speech, _) = await CreateAsync();

        await speech.SetDefaultVoiceAsync(VoiceGender.Male, "403016");
        await speech.SetDefaultVoiceAsync(VoiceGender.Female, "403020");

        var (reloaded, _) = await CreateAsync();
        Assert.Equal("403016", reloaded.MaleVoiceId);
        Assert.Equal("403020", reloaded.FemaleVoiceId);
    }

    [Fact]
    public async Task 选预设会带出地址与模型名()
    {
        var (speech, _) = await CreateAsync();

        await speech.SetPresetAsync(AiServicePresets.Find("deepseek"));

        Assert.Equal("deepseek", speech.AiPresetId);
        Assert.Equal("https://api.deepseek.com/v1", speech.AiBaseUrl);
        Assert.Equal("deepseek-chat", speech.AiModel);
    }

    [Fact]
    public async Task 填了AI服务地址密钥模型才算配置好()
    {
        var (speech, _) = await CreateAsync();

        await speech.SetAiAsync("https://api.deepseek.com/v1", "deepseek-chat", null);
        Assert.False(speech.HasAiService);

        await speech.SetAiAsync("https://api.deepseek.com/v1", "deepseek-chat", "sk-test");
        Assert.True(speech.HasAiService);
        Assert.Equal("已保存 · ****test", speech.AiApiKeyMask);
    }

    public void Dispose() => _host.Dispose();
}
