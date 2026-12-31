using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.Speech;
using InkReader.Speech.Doubao;
using InkReader.Speech.Tencent;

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
        var speech = new SpeechSettingsStore(store);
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
    public async Task 读入设置时按前后差异补发变更通知且重复读入不重复通知()
    {
        var store = _host.CreateStore();
        await store.SaveAsync(SettingsStore.KeyTtsMode, "cloud");
        await store.SaveAsync(SettingsStore.KeyTtsProvider, DoubaoVoiceCatalog.ProviderId);
        var values = await store.LoadAsync();

        // 构造时是缺省值（系统朗读、腾讯云），模拟阅读页 / 设置面板先建好、设置后读入
        var speech = new SpeechSettingsStore(store);
        int mode = 0, provider = 0, catalog = 0, tier = 0;
        speech.ModeChanged += (_, _) => mode++;
        speech.ProviderChanged += (_, _) => provider++;
        speech.CatalogChanged += (_, _) => catalog++;
        speech.TierChanged += (_, _) => tier++;

        speech.Load(values);

        Assert.Equal(TtsReadMode.Cloud, speech.Mode);
        Assert.True(speech.IsDoubaoProvider);
        Assert.Equal(1, mode);
        Assert.Equal(1, provider);
        Assert.Equal(1, catalog);
        Assert.Equal(1, tier);

        // 同一份设置再读一次：值没变，不重复通知
        speech.Load(values);
        Assert.Equal(1, mode);
        Assert.Equal(1, provider);
        Assert.Equal(1, catalog);
        Assert.Equal(1, tier);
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
    public async Task 固定角色按书保存且顺序稳定并补上旁白默认()
    {
        var (speech, _) = await CreateAsync();

        await speech.SetFixedRoleVoiceAsync(bookId: 42, "林晚", "402000");
        await speech.SetFixedRoleVoiceAsync(bookId: 42, "沈知白", "403015");
        var snapshot = await speech.GetFixedRolesAsync(42);

        Assert.Equal(["林晚", "沈知白"], snapshot.Select(r => r.Speaker).ToArray());
        Assert.Equal(["402000", "403015"], snapshot.Select(r => r.VoiceId).ToArray());

        var map = await speech.GetEffectiveRoleVoicesAsync(42);
        Assert.Equal("402000", map["林晚"]);
        Assert.Equal("403015", map["沈知白"]);
        Assert.Equal(speech.NarratorVoiceId, map[SpeechScript.NarratorSpeaker]);

        // 更新已有固定角色的音色：保持原位置，不追加重复项；旧快照不被改写（供预取校验）
        await speech.SetFixedRoleVoiceAsync(42, "林晚", "403019");
        Assert.Equal(["林晚", "沈知白"], snapshot.Select(r => r.Speaker).ToArray());
        var updated = await speech.GetFixedRolesAsync(42);
        Assert.Equal(["林晚", "沈知白"], updated.Select(r => r.Speaker).ToArray());
        Assert.Equal("403019", updated[0].VoiceId);

        // 旁白不参与固定表；角色名按分配器口径归一化（去空白）
        await speech.SetFixedRoleVoiceAsync(42, SpeechScript.NarratorSpeaker, "403019");
        await speech.SetFixedRoleVoiceAsync(42, " 阿 福 ", "403015");
        Assert.DoesNotContain(await speech.GetFixedRolesAsync(42), r => r.Speaker == SpeechScript.NarratorSpeaker);
        Assert.Contains(await speech.GetFixedRolesAsync(42), r => r.Speaker == "阿福");

        // 另一本书不受影响
        Assert.Empty(await speech.GetFixedRolesAsync(43));

        var (reloaded, _) = await CreateAsync();
        var saved = await reloaded.GetFixedRolesAsync(42);
        Assert.Equal(["林晚", "沈知白", "阿福"], saved.Select(r => r.Speaker).ToArray());
        Assert.Equal("403019", saved[0].VoiceId);
    }

    [Fact]
    public async Task 目录里没有的音色落回默认值()
    {
        var (speech, _) = await CreateAsync();

        await speech.SetFixedRoleVoiceAsync(bookId: 7, "林晚", "已经下架的音色");

        Assert.Equal(speech.Catalog.NarratorVoiceId, (await speech.GetFixedRolesAsync(7))[0].VoiceId);
    }

    [Fact]
    public async Task 删除固定角色后不再作为显式映射交给分配器()
    {
        var (speech, _) = await CreateAsync();
        await speech.SetFixedRoleVoiceAsync(9, "林晚", "403019");
        await speech.SetFixedRoleVoiceAsync(9, "沈知白", "403016");
        Assert.True(await speech.IsFixedRoleAsync(9, "林晚"));

        Assert.True(await speech.RemoveFixedRoleAsync(9, "林晚"));
        Assert.False(await speech.RemoveFixedRoleAsync(9, "林晚"));
        Assert.False(await speech.IsFixedRoleAsync(9, "林晚"));
        Assert.True(await speech.IsFixedRoleAsync(9, "沈知白"));

        var effective = await speech.GetEffectiveRoleVoicesAsync(9);
        Assert.False(effective.ContainsKey("林晚"));
        Assert.Equal("403016", effective["沈知白"]);

        var (reloaded, _) = await CreateAsync();
        Assert.Equal(["沈知白"], (await reloaded.GetFixedRolesAsync(9)).Select(r => r.Speaker).ToArray());
    }

    [Fact]
    public async Task 旧映射只把手动选过的角色迁为固定角色()
    {
        await _host.Library.SaveSettingAsync(SettingsStore.RoleVoicesKey(5),
            new[] { "林晚=403019", "沈知白=403016", "周伯=403015" });
        await _host.Library.SaveSettingAsync(SettingsStore.RoleManualKey(5),
            new[] { "林晚", "周伯" });

        var (speech, _) = await CreateAsync();
        var migrated = await speech.GetFixedRolesAsync(5);

        // 只迁手动选过且在旧映射里有效的角色；纯自动分配的不再永久锁定
        Assert.Equal(["林晚", "周伯"], migrated.Select(r => r.Speaker).ToArray());
        Assert.Equal(["403019", "403015"], migrated.Select(r => r.VoiceId).ToArray());
        var storedFixed = await _host.Library.GetSettingAsync<string[]>(SettingsStore.RoleFixedKey(5));
        Assert.Equal(["林晚=403019", "周伯=403015"], storedFixed ?? []);

        // 固定表键已存在：之后旧映射再变化也不迁移，删掉的固定角色不会被旧数据带回
        await _host.Library.SaveSettingAsync(SettingsStore.RoleVoicesKey(5),
            new[] { "林晚=403019", "沈知白=403016", "周伯=403015", "阿福=403015" });
        await _host.Library.SaveSettingAsync(SettingsStore.RoleManualKey(5),
            new[] { "林晚", "周伯", "阿福" });
        var (reloaded, _) = await CreateAsync();
        Assert.Equal(["林晚", "周伯"], (await reloaded.GetFixedRolesAsync(5)).Select(r => r.Speaker).ToArray());
    }

    [Fact]
    public async Task 没有手动记录时旧自动映射不被锁定且写回空固定表()
    {
        await _host.Library.SaveSettingAsync(SettingsStore.RoleVoicesKey(6),
            new[] { "林晚=403019", "沈知白=403016" });

        var (speech, _) = await CreateAsync();
        var migrated = await speech.GetFixedRolesAsync(6);

        Assert.Empty(migrated);
        Assert.NotNull(await _host.Library.GetSettingAsync<string[]>(SettingsStore.RoleFixedKey(6)));
        var effective = await speech.GetEffectiveRoleVoicesAsync(6);
        Assert.Equal([SpeechScript.NarratorSpeaker], effective.Keys.ToArray());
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
    public async Task 切档后固定角色保留原音色而临时角色按新档自动分配()
    {
        var (speech, _) = await CreateAsync();
        await speech.SetFixedRoleVoiceAsync(9, "林晚", "403019");   // 超自然 2.0 手动保存

        await speech.SetTierAsync("premium");

        var effective = await speech.GetEffectiveRoleVoicesAsync(9);
        Assert.Equal("403019", effective["林晚"]);

        var builder = new SpeechScriptBuilder(speech.Catalog);
        var script = new SpeechScript(
            [
                new SpeechRole("林晚", RoleGender.Female, AgeGroup.Young),
                new SpeechRole("沈知白", RoleGender.Male, AgeGroup.Middle),
            ],
            [new SpeechSegment("林晚", "你好。", 0), new SpeechSegment("沈知白", "嗯。", 4)]);
        var roster = builder.BuildRoster(script, effective, speech.TierId);

        Assert.Equal("403019", roster.Single(r => r.Speaker == "林晚").VoiceId);   // 固定角色原样保留
        Assert.False(effective.ContainsKey("沈知白"));                             // 临时角色不进显式映射
        Assert.Equal("premium", speech.Catalog.TierOf(roster.Single(r => r.Speaker == "沈知白").VoiceId)?.Id);

        var (reloaded, _) = await CreateAsync();
        Assert.Equal("403019", (await reloaded.GetFixedRolesAsync(9))[0].VoiceId);
    }

    private static VoiceInfo DoubaoVoice(string id, string name, VoiceGender gender, string scene, AgeGroup age)
        => new(id, name, gender, scene, age, TierId: DoubaoVoiceCatalog.TierId);

    private static IReadOnlyList<VoiceInfo> DoubaoVoices() =>
    [
        DoubaoVoice("multi_male_qingcang_v3_uranus_bigtts", "擎苍", VoiceGender.Male, "有声阅读 · 男 · 中年", AgeGroup.Middle),
        DoubaoVoice("multi_male_xuanyijieshuo_v3_uranus_bigtts", "悬疑解说", VoiceGender.Male, "有声阅读 · 男 · 青年", AgeGroup.Young),
        DoubaoVoice("multi_female_wenroushunv_v3_uranus_bigtts", "温柔淑女", VoiceGender.Female, "通用场景 · 女 · 青年", AgeGroup.Young),
        DoubaoVoice("multi_male_silang_v3_uranus_bigtts", "四郎", VoiceGender.Male, "角色扮演 · 男 · 青年", AgeGroup.Young),
    ];

    private async Task<SpeechSettingsStore> CreateSpeechAsync(
        Func<CancellationToken, Task<IReadOnlyList<VoiceInfo>>>? doubaoFetch = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        var store = _host.CreateStore();
        var values = await store.LoadAsync();
        var speech = new SpeechSettingsStore(store, doubaoFetch: doubaoFetch, utcNow: utcNow);
        speech.Load(values);
        return speech;
    }

    [Fact]
    public async Task 豆包凭据只存密文且界面只显示末四位()
    {
        int fetches = 0;
        var speech = await CreateSpeechAsync(_ =>
        {
            fetches++;
            return Task.FromResult(DoubaoVoices());
        });

        await speech.SetDoubaoSecretAsync("doubao-api-key-1234", "AKLTexample5678", "SKsecret9abc");
        Assert.NotNull(speech.PendingDoubaoRefresh);
        await speech.PendingDoubaoRefresh!;

        Assert.Equal(1, fetches);
        Assert.True(speech.HasDoubaoApiKey);
        Assert.True(speech.HasVolcKeys);
        Assert.Equal("已保存 · ****1234", speech.DoubaoApiKeyMask);
        Assert.Equal("已保存 · ****5678", speech.VolcAccessKeyMask);
        Assert.Equal("已保存 · ****9abc", speech.VolcSecretKeyMask);

        string? storedApi = await _host.Library.GetSettingAsync<string>(SettingsStore.KeySecretDoubaoApiKey);
        string? storedAk = await _host.Library.GetSettingAsync<string>(SettingsStore.KeySecretVolcAccessKey);
        string? storedSk = await _host.Library.GetSettingAsync<string>(SettingsStore.KeySecretVolcSecretKey);
        Assert.NotNull(storedApi);
        Assert.NotNull(storedAk);
        Assert.NotNull(storedSk);
        Assert.DoesNotContain("doubao-api-key", storedApi);
        Assert.DoesNotContain("AKLTexample", storedAk);
        Assert.DoesNotContain("SKsecret", storedSk);

        // 重开程序（重新读库）仍可用，目录缓存也一起恢复
        var (reloaded, _) = await CreateAsync();
        Assert.Equal("doubao-api-key-1234", reloaded.DoubaoApiKey);
        Assert.Equal("AKLTexample5678", reloaded.VolcAccessKey);
        Assert.Equal("SKsecret9abc", reloaded.VolcSecretKey);
        Assert.Equal("已保存 · ****1234", reloaded.DoubaoApiKeyMask);
        Assert.Equal(DoubaoDirectoryState.Ready, reloaded.DoubaoDirectory.State);
        Assert.Equal(4, reloaded.DoubaoDirectory.Voices.Count);
    }

    [Fact]
    public async Task 豆包只填APIKey时不拉取目录()
    {
        int fetches = 0;
        var speech = await CreateSpeechAsync(_ =>
        {
            fetches++;
            return Task.FromResult(DoubaoVoices());
        });

        await speech.SetDoubaoSecretAsync("doubao-api-key-9999", null, null);

        Assert.Equal(0, fetches);
        Assert.Null(speech.PendingDoubaoRefresh);
        Assert.True(speech.HasDoubaoApiKey);
        Assert.False(speech.HasVolcKeys);
        Assert.Equal(DoubaoDirectoryState.Unconfigured, speech.DoubaoDirectory.State);
        Assert.Equal("已保存 · ****9999", speech.DoubaoApiKeyMask);
    }

    [Fact]
    public async Task 切换平台持久化并触发目录自动拉取与事件()
    {
        var protector = new SecretProtector();
        var store = _host.CreateStore();
        await store.SaveAsync(SettingsStore.KeySecretVolcAccessKey, protector.Protect("AK-test")!);
        await store.SaveAsync(SettingsStore.KeySecretVolcSecretKey, protector.Protect("SK-test")!);

        int fetches = 0;
        var values = await store.LoadAsync();
        var speech = new SpeechSettingsStore(
            store,
            doubaoFetch: _ =>
            {
                fetches++;
                return Task.FromResult(DoubaoVoices());
            });
        speech.Load(values);

        // 默认腾讯云，凭据已填但还没拉过目录
        Assert.Equal(TencentVoiceCatalog.ProviderId, speech.ProviderId);
        Assert.True(speech.IsTencentProvider);
        Assert.Equal("腾讯云", speech.Catalog.ProviderShortName);
        Assert.Equal(DoubaoDirectoryState.Idle, speech.DoubaoDirectory.State);

        int catalogChanged = 0;
        int providerChanged = 0;
        speech.CatalogChanged += (_, _) => catalogChanged++;
        speech.ProviderChanged += (_, _) => providerChanged++;

        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);

        Assert.NotNull(speech.PendingDoubaoRefresh);   // 无缓存：切到豆包立即自动拉取
        await speech.PendingDoubaoRefresh!;

        Assert.Equal(1, fetches);
        Assert.True(speech.IsDoubaoProvider);
        Assert.Equal(DoubaoVoiceCatalog.ProviderId, speech.ProviderId);
        Assert.Equal(DoubaoVoiceCatalog.ProviderId, speech.Catalog.ProviderId);
        Assert.Equal("火山引擎 · 豆包 3.0", speech.Catalog.ProviderName);
        Assert.Equal("豆包 3.0", speech.Catalog.ProviderShortName);
        Assert.Equal(4, speech.Catalog.Voices.Count);
        Assert.Equal(DoubaoDirectoryState.Ready, speech.DoubaoDirectory.State);
        Assert.Equal(1, providerChanged);
        Assert.True(catalogChanged >= 1);

        // 24 小时内再打开设置不重复请求
        await speech.EnsureDoubaoCatalogFreshAsync();
        Assert.Equal(1, fetches);

        // 重启后保持豆包平台与目录（读缓存，不请求）
        var (reloaded, _) = await CreateAsync();
        Assert.Equal(DoubaoVoiceCatalog.ProviderId, reloaded.ProviderId);
        Assert.True(reloaded.IsDoubaoProvider);
        Assert.Equal(4, reloaded.Catalog.Voices.Count);
        Assert.Equal(DoubaoDirectoryState.Ready, reloaded.DoubaoDirectory.State);

        // 切回腾讯云：目录恢复静态四档，不会再触发豆包拉取
        await reloaded.SetProviderAsync(TencentVoiceCatalog.ProviderId);
        Assert.True(reloaded.IsTencentProvider);
        Assert.Equal("腾讯云", reloaded.Catalog.ProviderShortName);
        Assert.Equal(49, reloaded.Catalog.Voices.Count);
        Assert.Equal(TencentVoiceCatalog.ProviderId, await _host.Library.GetSettingAsync<string>(SettingsStore.KeyTtsProvider));
    }

    [Fact]
    public async Task 未知平台Id落回腾讯云()
    {
        Assert.Equal(TencentVoiceCatalog.ProviderId, SpeechSettingsStore.NormalizeProviderId(null));
        Assert.Equal(TencentVoiceCatalog.ProviderId, SpeechSettingsStore.NormalizeProviderId("something-else"));
        Assert.Equal(DoubaoVoiceCatalog.ProviderId, SpeechSettingsStore.NormalizeProviderId("DOUBAO-SEED-TTS-3.0"));

        var speech = await CreateSpeechAsync();
        await speech.SetProviderAsync("不存在的平台");
        Assert.True(speech.IsTencentProvider);
        Assert.Equal(TencentVoiceCatalog.ProviderId, await _host.Library.GetSettingAsync<string>(SettingsStore.KeyTtsProvider));
    }

    [Fact]
    public async Task 平台隔离的默认音色互不覆盖()
    {
        var speech = await CreateSpeechAsync(_ => Task.FromResult(DoubaoVoices()));
        await speech.SetDoubaoSecretAsync("api-key-1234", "AK-test", "SK-test");
        await speech.PendingDoubaoRefresh!;

        // 腾讯云改男声
        await speech.SetDefaultVoiceAsync(VoiceGender.Male, "403016");
        Assert.Equal("403016", speech.MaleVoiceId);

        // 切到豆包：显示豆包自己的默认三项（擎苍 / 悬疑解说 / 温柔淑女）
        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        Assert.Equal("multi_male_qingcang_v3_uranus_bigtts", speech.NarratorVoiceId);
        Assert.Equal("multi_male_xuanyijieshuo_v3_uranus_bigtts", speech.MaleVoiceId);
        Assert.Equal("multi_female_wenroushunv_v3_uranus_bigtts", speech.FemaleVoiceId);
        Assert.Equal("擎苍", speech.VoiceLabel(speech.NarratorVoiceId));
        Assert.Equal("悬疑解说", speech.VoiceLabel(speech.MaleVoiceId));

        // 豆包改男声
        await speech.SetDefaultVoiceAsync(VoiceGender.Male, "multi_male_silang_v3_uranus_bigtts");
        Assert.Equal("multi_male_silang_v3_uranus_bigtts", speech.MaleVoiceId);
        Assert.Equal("四郎", speech.VoiceLabel(speech.MaleVoiceId));
        Assert.Equal("multi_male_silang_v3_uranus_bigtts", await _host.Library.GetSettingAsync<string>(SettingsStore.KeyDoubaoVoiceMale));

        // 切回腾讯云：腾讯云的男声原样还在
        await speech.SetProviderAsync(TencentVoiceCatalog.ProviderId);
        Assert.Equal("403016", speech.MaleVoiceId);
        Assert.Equal("403015", speech.NarratorVoiceId);
        Assert.Equal("402001", speech.FemaleVoiceId);
        Assert.Equal("403016", await _host.Library.GetSettingAsync<string>(SettingsStore.KeyTtsVoiceMale));

        // 再切回豆包并重启：豆包男声仍是四郎
        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        var (reloaded, _) = await CreateAsync();
        Assert.True(reloaded.IsDoubaoProvider);
        Assert.Equal("multi_male_silang_v3_uranus_bigtts", reloaded.MaleVoiceId);
        Assert.Equal("四郎", reloaded.VoiceLabel(reloaded.MaleVoiceId));
    }

    [Fact]
    public async Task 豆包目录为空时默认音色显示未选择且不写入()
    {
        var speech = await CreateSpeechAsync();
        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);

        Assert.True(speech.IsDoubaoProvider);
        Assert.Empty(speech.Catalog.Voices);
        Assert.Equal("seed-tts-3.0", speech.TierId);
        Assert.Equal("豆包 3.0", speech.Tier?.Name);
        Assert.Equal("0 个音色 · 约 1.47 元/万字符（30 万字的书约 88 元）· 按输入字符计费，汉字 1 字 = 2 计费字符", speech.Tier?.Summary(0));
        Assert.Equal(string.Empty, speech.NarratorVoiceId);
        Assert.Equal(string.Empty, speech.MaleVoiceId);
        Assert.Equal(string.Empty, speech.FemaleVoiceId);
        Assert.Equal("未选择", speech.VoiceLabel(speech.NarratorVoiceId));
        Assert.Equal("未选择", speech.VoiceLabel("multi_male_qingcang_v3_uranus_bigtts"));

        await speech.SetDefaultVoiceAsync(VoiceGender.Male, "multi_male_xuanyijieshuo_v3_uranus_bigtts");
        Assert.Equal(string.Empty, speech.MaleVoiceId);
        Assert.Null(await _host.Library.GetSettingAsync<string>(SettingsStore.KeyDoubaoVoiceMale));

        await speech.SetFixedRoleVoiceAsync(1, "林晚", "multi_female_wenroushunv_v3_uranus_bigtts");
        Assert.Empty(await speech.GetFixedRolesAsync(1));
        Assert.Null(await _host.Library.GetSettingAsync<string[]>(SettingsStore.RoleFixedDoubaoKey(1)));
    }

    [Fact]
    public async Task 固定角色按平台隔离且互不覆盖()
    {
        var speech = await CreateSpeechAsync(_ => Task.FromResult(DoubaoVoices()));
        await speech.SetDoubaoSecretAsync("api-key-1234", "AK-test", "SK-test");
        await speech.PendingDoubaoRefresh!;

        // 腾讯云固定角色
        await speech.SetFixedRoleVoiceAsync(42, "林晚", "403019");
        await speech.SetFixedRoleVoiceAsync(42, "沈知白", "403016");

        // 切到豆包：只看到豆包平台的固定角色（初始为空）
        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        Assert.Empty(await speech.GetFixedRolesAsync(42));
        await speech.SetFixedRoleVoiceAsync(42, "林晚", "multi_female_wenroushunv_v3_uranus_bigtts");
        await speech.SetFixedRoleVoiceAsync(42, "四郎", "multi_male_silang_v3_uranus_bigtts");

        Assert.Equal(["林晚=403019", "沈知白=403016"],
            await _host.Library.GetSettingAsync<string[]>(SettingsStore.RoleFixedKey(42)) ?? []);
        Assert.Equal(["林晚=multi_female_wenroushunv_v3_uranus_bigtts", "四郎=multi_male_silang_v3_uranus_bigtts"],
            await _host.Library.GetSettingAsync<string[]>(SettingsStore.RoleFixedDoubaoKey(42)) ?? []);

        var doubaoEffective = await speech.GetEffectiveRoleVoicesAsync(42);
        Assert.Equal("multi_female_wenroushunv_v3_uranus_bigtts", doubaoEffective["林晚"]);
        Assert.Equal("multi_male_silang_v3_uranus_bigtts", doubaoEffective["四郎"]);
        Assert.False(doubaoEffective.ContainsKey("沈知白"));
        Assert.Equal("multi_male_qingcang_v3_uranus_bigtts", doubaoEffective[SpeechScript.NarratorSpeaker]);

        // 切回腾讯云：原来的固定角色原样还在
        await speech.SetProviderAsync(TencentVoiceCatalog.ProviderId);
        var tencent = await speech.GetFixedRolesAsync(42);
        Assert.Equal(["林晚=403019", "沈知白=403016"], tencent.Select(r => $"{r.Speaker}={r.VoiceId}").ToArray());
        Assert.Equal("403015", (await speech.GetEffectiveRoleVoicesAsync(42))[SpeechScript.NarratorSpeaker]);

        // 再切回豆包：豆包固定角色仍生效
        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        Assert.Equal(["林晚", "四郎"], (await speech.GetFixedRolesAsync(42)).Select(r => r.Speaker).ToArray());

        // 豆包目录尚未加载（缓存缺失）时已保存的固定角色不被丢弃
        await _host.Library.SaveSettingAsync(SettingsStore.KeyDoubaoVoicesCache, string.Empty);
        var (reloaded, _) = await CreateAsync();
        Assert.True(reloaded.IsDoubaoProvider);
        Assert.Equal(DoubaoDirectoryState.Idle, reloaded.DoubaoDirectory.State);
        Assert.Empty(reloaded.Catalog.Voices);
        Assert.Equal(["林晚=multi_female_wenroushunv_v3_uranus_bigtts", "四郎=multi_male_silang_v3_uranus_bigtts"],
            (await reloaded.GetFixedRolesAsync(42)).Select(r => $"{r.Speaker}={r.VoiceId}").ToArray());
    }

    [Fact]
    public async Task 豆包CreatesServices返回带当前目录的豆包provider且与腾讯云隔离()
    {
        int fetches = 0;
        var speech = await CreateSpeechAsync(_ =>
        {
            fetches++;
            return Task.FromResult(DoubaoVoices());
        });
        await speech.SetDoubaoSecretAsync("api-key-1234", "AK-test", "SK-test");
        await speech.PendingDoubaoRefresh!;

        var tencentServices = speech.CreateServices();
        Assert.IsType<TencentTtsProvider>(tencentServices.Tts);
        Assert.Equal(TencentVoiceCatalog.ProviderId, tencentServices.Tts.Id);

        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        var doubaoServices = speech.CreateServices();
        var doubao = Assert.IsType<DoubaoSeedTtsProvider>(doubaoServices.Tts);
        Assert.Equal(DoubaoVoiceCatalog.ProviderId, doubao.Id);
        Assert.Equal(10000, doubao.MaxTextLength);
        Assert.Equal(4, doubao.Catalog.Voices.Count);
        Assert.Same(speech.Catalog, doubao.Catalog);
        Assert.NotEqual(tencentServices.Tts.Id, doubao.Id);   // 音频缓存键含平台 Id → 两平台天然隔离

        // 目录更新后重新创建的 provider 带的是新目录
        await speech.SetProviderAsync(TencentVoiceCatalog.ProviderId);
        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        Assert.Equal(1, fetches);   // 24 小时内切换不重复拉取
    }

    [Fact]
    public async Task 刷新目录会强制重拉并更新缓存()
    {
        int fetches = 0;
        IReadOnlyList<VoiceInfo> current = DoubaoVoices();
        var speech = await CreateSpeechAsync(_ =>
        {
            fetches++;
            return Task.FromResult(current);
        });
        await speech.SetDoubaoSecretAsync("api-key-1234", "AK-test", "SK-test");
        await speech.PendingDoubaoRefresh!;
        Assert.Equal(1, fetches);
        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        Assert.Equal(1, fetches);   // 缓存新鲜，切平台不重复拉取
        Assert.Equal(4, speech.Catalog.Voices.Count);

        current = DoubaoVoices().Take(2).ToArray();
        bool ok = await speech.RefreshDoubaoCatalogAsync();

        Assert.True(ok);
        Assert.Equal(2, fetches);
        Assert.Equal(2, speech.DoubaoDirectory.Voices.Count);
        Assert.Equal(2, speech.Catalog.Voices.Count);
        Assert.Equal(DoubaoDirectoryState.Ready, speech.DoubaoDirectory.State);

        var values = await _host.CreateStore().LoadAsync();
        string? cacheJson = values.DoubaoVoicesCache;
        Assert.NotNull(cacheJson);
        Assert.Contains("multi_male_qingcang_v3_uranus_bigtts", cacheJson);
    }

    [Fact]
    public async Task CreateRegistry同时注册全部平台并按当前平台解析TTS()
    {
        var (speech, _) = await CreateAsync();

        var registry = speech.CreateRegistry();
        Assert.NotNull(registry.GetTts(TencentVoiceCatalog.ProviderId));
        Assert.NotNull(registry.GetTts(DoubaoVoiceCatalog.ProviderId));
        Assert.Equal(TencentVoiceCatalog.ProviderId, speech.CreateServices().Tts.Id);

        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        Assert.Equal(DoubaoVoiceCatalog.ProviderId, speech.CreateServices().Tts.Id);
    }

    public void Dispose() => _host.Dispose();
}
