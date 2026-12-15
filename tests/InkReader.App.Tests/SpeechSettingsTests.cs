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
    public async Task 档位缺省为超自然二点零且切换后持久化()
    {
        var (speech, _) = await CreateAsync();
        Assert.Equal("super2", speech.TierId);
        Assert.Equal("超自然 2.0", speech.Tier?.Name);
        // 旧配置没有档位值：默认音色照常读入，不迁移
        Assert.Equal("403015", speech.NarratorVoiceId);
        Assert.Equal("云大渊", speech.VoiceLabel("403015"));
        Assert.Equal("智斌 · 大模型", speech.VoiceLabel("501000"));   // 跨档带短语

        var (reloaded, _) = await CreateAsync();
        await reloaded.SetTierAsync("premium");

        Assert.Equal("精品", reloaded.Tier?.Name);
        Assert.Equal("101030", reloaded.NarratorVoiceId);
        Assert.Equal("101054", reloaded.MaleVoiceId);
        Assert.Equal("101001", reloaded.FemaleVoiceId);
        Assert.Equal("智斌 · 大模型", reloaded.VoiceLabel("501000"));  // 非当前档仍带短语
        Assert.Equal("智柯", reloaded.VoiceLabel("101030"));           // 同档不带

        var (again, _) = await CreateAsync();
        Assert.Equal("premium", again.TierId);
        Assert.Equal("101030", again.NarratorVoiceId);
    }

    [Fact]
    public async Task 切档只换未手改的默认音色并保留手改项()
    {
        var (speech, _) = await CreateAsync();
        await speech.SetDefaultVoiceAsync(VoiceGender.Male, "403016");   // 手动改男声
        int changes = 0;
        speech.TierChanged += (_, _) => changes++;

        var result = await speech.SetTierAsync("large");

        Assert.NotNull(result);
        Assert.True(result!.KeptManual);
        Assert.Equal("音色档位：大模型 · 已手动改过的默认音色保留", result.ToastText);
        Assert.Equal("403016", speech.MaleVoiceId);          // 手动项保留
        Assert.Equal("501000", speech.NarratorVoiceId);      // 其余换成大模型预设
        Assert.Equal("501002", speech.FemaleVoiceId);
        Assert.Equal(1, changes);

        // 同档再选一次：不保存、不重复通知
        var same = await speech.SetTierAsync("large");
        Assert.NotNull(same);
        Assert.False(same!.KeptManual);
        Assert.Empty(same.ReplacedNames);
        Assert.Equal(1, changes);

        // 切回 2.0：男声仍是手动值（不等于旧档大模型的预设 501003），旁白 / 女声换回 2.0 预设
        await speech.SetTierAsync("super2");
        Assert.Equal("403016", speech.MaleVoiceId);
        Assert.Equal("403015", speech.NarratorVoiceId);
        Assert.Equal("402001", speech.FemaleVoiceId);
        Assert.Equal("super2", speech.TierId);
    }

    [Fact]
    public async Task 选不存在的档位不改变当前设置()
    {
        var (speech, _) = await CreateAsync();

        var result = await speech.SetTierAsync("不存在的档位");

        Assert.Null(result);
        Assert.Equal("super2", speech.TierId);
        Assert.Equal("403015", speech.NarratorVoiceId);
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

    [Fact]
    public async Task 切档后旧档自动分配的音色按新档重挑并写回()
    {
        var (speech, _) = await CreateAsync();
        await speech.RememberRoleVoicesAsync(9,
        [
            new RoleVoice(SpeechScript.NarratorSpeaker, RoleGender.Unknown, speech.NarratorVoiceId),
            new RoleVoice("林晚", RoleGender.Female, "403019"),   // 超自然 2.0 自动分配
        ]);
        Assert.Equal("403019", (await speech.GetRoleVoicesAsync(9))["林晚"]);

        await speech.SetTierAsync("premium");

        // 旧档自动分配不再作为显式映射锁定，分配器会按当前档位重挑
        var effective = await speech.GetEffectiveRoleVoicesAsync(9);
        Assert.False(effective.ContainsKey("林晚"));

        var builder = new SpeechScriptBuilder(speech.Catalog);
        var script = new SpeechScript(
            [new SpeechRole("林晚", RoleGender.Female, AgeGroup.Young)],
            [new SpeechSegment("林晚", "你好。", 0)]);
        var roster = builder.BuildRoster(script, effective, speech.TierId);
        var picked = roster.Single(r => r.Speaker == "林晚");

        Assert.Equal("premium", speech.Catalog.TierOf(picked.VoiceId)?.Id);

        var remembered = await speech.RememberRoleVoicesAsync(9, roster);
        Assert.Equal(picked.VoiceId, remembered["林晚"]);

        var (reloaded, _) = await CreateAsync();
        Assert.Equal(picked.VoiceId, (await reloaded.GetRoleVoicesAsync(9))["林晚"]);
    }

    [Fact]
    public async Task 手动选过的跨档音色切档后原样保留()
    {
        var (speech, _) = await CreateAsync();
        await speech.SetRoleVoiceAsync(9, "林晚", "403019");   // 手动选了超自然 2.0 的音色
        await speech.SetTierAsync("premium");

        var effective = await speech.GetEffectiveRoleVoicesAsync(9);
        Assert.Equal("403019", effective["林晚"]);

        var builder = new SpeechScriptBuilder(speech.Catalog);
        var script = new SpeechScript(
            [new SpeechRole("林晚", RoleGender.Female, AgeGroup.Young)],
            [new SpeechSegment("林晚", "你好。", 0)]);
        var roster = builder.BuildRoster(script, effective, speech.TierId);
        Assert.Equal("403019", roster.Single(r => r.Speaker == "林晚").VoiceId);

        await speech.RememberRoleVoicesAsync(9, roster);

        var (reloaded, _) = await CreateAsync();
        var map = await reloaded.GetRoleVoicesAsync(9);
        Assert.Equal("403019", map["林晚"]);
        Assert.Equal("403019", (await reloaded.GetEffectiveRoleVoicesAsync(9))["林晚"]);
    }

    public void Dispose() => _host.Dispose();
}
