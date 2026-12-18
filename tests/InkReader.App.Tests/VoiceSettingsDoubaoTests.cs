using InkReader.App.Services.Speech;
using InkReader.App.ViewModels.Settings;
using InkReader.Speech;
using InkReader.Speech.Doubao;
using InkReader.Speech.Tencent;

namespace InkReader.App.Tests;

/// <summary>
/// 设置 · 朗读 › 在线服务 / 音色档位 / 默认音色（规范 v2.8 §3.13）：
/// 语音平台切换与 toast、豆包凭据成对校验、目录状态卡六态 + Idle、单档说明、默认音色禁用态与选择器随平台刷新。
/// 只测视图模型与临时库；拉取函数与时钟可注入，不联网。
/// </summary>
public sealed class VoiceSettingsDoubaoTests : IDisposable
{
    private static readonly DateTimeOffset FetchedUtc = new(2026, 12, 16, 15, 5, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LocalNow = new(2026, 12, 16, 23, 10, 0, TimeSpan.FromHours(8));
    private static readonly DateTimeOffset NextYearLocal = new(2027, 1, 2, 10, 0, 0, TimeSpan.FromHours(8));

    private const string MissingTierSummary =
        "未获取音色列表 · 约 1.47 元/万字符（30 万字的书约 88 元）· 按输入字符计费，汉字 1 字 = 2 计费字符";
    private const string DoubaoDefaultHintReady =
        "当前平台的默认音色；没有单独指定音色的角色按性别与年龄套用。点一行展开，可搜索、试听。";
    private const string DoubaoDefaultHintMissing =
        "音色列表未获取：填写 AccessKey 与 SecretKey 并保存后会自动拉取。";
    private const string DoubaoDefaultHintEmpty =
        "音色列表为空：没有符合筛选条件的音色，可在「在线服务」点「刷新」重试。";

    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();

    private static VoiceInfo Voice(string id, string name, VoiceGender gender, string scene, AgeGroup age)
        => new(id, name, gender, scene, age, TierId: DoubaoVoiceCatalog.TierId);

    private static IReadOnlyList<VoiceInfo> DoubaoVoices() =>
    [
        Voice("multi_male_qingcang_v3_uranus_bigtts", "擎苍", VoiceGender.Male, "有声阅读 · 男 · 中年", AgeGroup.Middle),
        Voice("multi_male_xuanyijieshuo_v3_uranus_bigtts", "悬疑解说", VoiceGender.Male, "有声阅读 · 男 · 青年", AgeGroup.Young),
        Voice("multi_female_wenroushunv_v3_uranus_bigtts", "温柔淑女", VoiceGender.Female, "通用场景 · 女 · 青年", AgeGroup.Young),
        Voice("multi_male_silang_v3_uranus_bigtts", "四郎", VoiceGender.Male, "角色扮演 · 男 · 青年", AgeGroup.Young),
    ];

    private async Task<(VoiceSettingsViewModel Panel, SpeechSettingsStore Speech)> CreateAsync(
        Func<CancellationToken, Task<IReadOnlyList<VoiceInfo>>>? fetch = null,
        Func<DateTimeOffset>? utcNow = null,
        Func<DateTimeOffset>? localNow = null)
    {
        var store = _host.CreateStore();
        var values = await store.LoadAsync();
        var speech = new SpeechSettingsStore(
            store,
            _host.Library,
            doubaoFetch: fetch ?? (_ => Task.FromResult(DoubaoVoices())),
            utcNow: utcNow ?? (() => FetchedUtc));
        speech.Load(values);
        var panel = new VoiceSettingsViewModel(speech, _host.Messenger, localNow ?? (() => LocalNow));
        return (panel, speech);
    }

    /// <summary>切到豆包、保存成对 AK/SK 并等首次拉取完成（目录为 <see cref="DoubaoVoices"/>）。</summary>
    private async Task<(VoiceSettingsViewModel Panel, SpeechSettingsStore Speech)> CreateDoubaoReadyAsync(
        IReadOnlyList<VoiceInfo>? voices = null,
        Func<DateTimeOffset>? localNow = null)
    {
        var (panel, speech) = await CreateAsync(
            _ => Task.FromResult(voices ?? DoubaoVoices()),
            localNow: localNow);
        await panel.SelectProviderCommand.ExecuteAsync(DoubaoVoiceCatalog.ProviderId);
        panel.DoubaoApiKeyInput = "api-key-1234";
        panel.VolcAccessKeyInput = "AK-pair-5678";
        panel.VolcSecretKeyInput = "SK-pair-9012";
        await panel.SaveServiceCommand.ExecuteAsync(null);
        await speech.PendingDoubaoRefresh!;
        return (panel, speech);
    }

    [Fact]
    public async Task 切换平台刷新文案与目录状态并提示toast()
    {
        var (panel, speech) = await CreateAsync();

        Assert.True(panel.IsTencentProvider);
        Assert.False(panel.IsDoubaoProvider);
        Assert.Equal("四档音色，按档位计价；需要腾讯云语音合成密钥。", panel.ProviderHint);
        Assert.True(panel.ShowTierSelector);
        Assert.False(panel.ShowDirectoryCard);
        Assert.StartsWith("当前档位的默认音色；", panel.DefaultVoiceHint);
        Assert.All(panel.DefaultSlots, s => Assert.True(s.IsEnabled));
        Assert.Equal(["云大渊", "云大围", "云小团"], panel.DefaultSlots.Select(s => s.VoiceName));

        await panel.SelectProviderCommand.ExecuteAsync(DoubaoVoiceCatalog.ProviderId);

        Assert.True(speech.IsDoubaoProvider);
        Assert.True(panel.IsDoubaoProvider);
        Assert.False(panel.IsTencentProvider);
        Assert.Contains("语音平台：火山引擎 · 豆包 3.0", _host.Toasts);
        Assert.Equal("单档 3.0 音色，运行时从官方接口拉取音色目录；按输入字符计费。", panel.ProviderHint);

        // 未填 AccessKey / SecretKey：目录状态卡弱化主行、无按钮
        Assert.True(panel.ShowDirectoryCard);
        Assert.Equal("音色列表未获取", panel.DirectoryTitle);
        Assert.Equal("填写 AccessKey 与 SecretKey 并保存后自动拉取", panel.DirectoryDetail);
        Assert.True(panel.HasDirectoryDetail);
        Assert.False(panel.ShowDirectoryAction);
        Assert.False(panel.DirectoryActionEnabled);
        Assert.False(panel.DirectoryIsError);
        Assert.True(panel.DirectoryIsMuted);

        // 单档不显示分段，只留说明行
        Assert.Equal(["豆包 3.0"], panel.TierOptions.Select(t => t.Name));
        Assert.True(panel.HasTiers);
        Assert.False(panel.ShowTierSelector);
        Assert.Equal(MissingTierSummary, panel.TierSummary);

        // 默认音色三行禁用并显示「未选择」
        Assert.Equal(DoubaoDefaultHintMissing, panel.DefaultVoiceHint);
        Assert.All(panel.DefaultSlots, s =>
        {
            Assert.False(s.IsEnabled);
            Assert.Equal("未选择", s.VoiceName);
        });
        Assert.Equal(["旁白", "男声", "女声"], panel.DefaultSlots.Select(s => s.Label));

        // 禁用行点击不展开、不弹 toast
        int toastsBefore = _host.Toasts.Count;
        panel.ToggleDefaultVoicePickerCommand.Execute(panel.DefaultSlots[0]);
        Assert.False(panel.DefaultSlots[0].IsExpanded);
        Assert.False(panel.DefaultSlots[0].Picker.IsOpen);
        Assert.Equal(toastsBefore, _host.Toasts.Count);

        // 切回腾讯云：四档、腾讯云默认音色与说明恢复
        await panel.SelectProviderCommand.ExecuteAsync(TencentVoiceCatalog.ProviderId);

        Assert.True(speech.IsTencentProvider);
        Assert.Contains("语音平台：腾讯云", _host.Toasts);
        Assert.True(panel.ShowTierSelector);
        Assert.False(panel.ShowDirectoryCard);
        Assert.Equal("四档音色，按档位计价；需要腾讯云语音合成密钥。", panel.ProviderHint);
        Assert.Equal(["云大渊", "云大围", "云小团"], panel.DefaultSlots.Select(s => s.VoiceName));
        Assert.All(panel.DefaultSlots, s => Assert.True(s.IsEnabled));
        Assert.Equal(
            "23 个音色 · 约 2.5 元/万字（30 万字的书约 75 元）· 最新一代，默认",
            panel.TierSummary);
        Assert.Equal(
            ["超自然 2.0", "超自然 1.0", "大模型", "精品"],
            panel.TierOptions.Select(t => t.Name));
    }

    [Fact]
    public async Task 豆包凭据成对校验失败时不清空输入也不保存()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<VoiceInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (panel, speech) = await CreateAsync(_ => gate.Task);
        await panel.SelectProviderCommand.ExecuteAsync(DoubaoVoiceCatalog.ProviderId);
        int saved = 0;
        panel.Saved += (_, _) => saved++;

        panel.DoubaoApiKeyInput = "api-key-1234";
        panel.VolcAccessKeyInput = "AK-only-5678";
        await panel.SaveServiceCommand.ExecuteAsync(null);

        Assert.Equal("火山引擎的 AccessKey 与 SecretKey 需要一起填写", _host.Toasts.Last());
        Assert.Null(speech.DoubaoApiKey);
        Assert.Null(speech.VolcAccessKey);
        Assert.Null(speech.VolcSecretKey);
        Assert.Equal("api-key-1234", panel.DoubaoApiKeyInput);
        Assert.Equal("AK-only-5678", panel.VolcAccessKeyInput);
        Assert.Equal(0, saved);
        Assert.Equal("未填写", panel.DoubaoApiKeyMaskText);
        Assert.Equal("未填写", panel.VolcAccessKeyMaskText);
        Assert.Equal("未填写", panel.VolcSecretKeyMaskText);
        Assert.Equal("音色列表未获取", panel.DirectoryTitle);
        Assert.Equal(DoubaoDirectoryState.Unconfigured, speech.DoubaoDirectory.State);

        // 补全 SecretKey 后保存成功：输入清空、掩码只回显末 4 位、立即进入拉取中
        panel.VolcSecretKeyInput = "SK-pair-9012";
        await panel.SaveServiceCommand.ExecuteAsync(null);

        Assert.Equal("在线朗读设置已保存", _host.Toasts.Last());
        Assert.Equal(1, saved);
        Assert.Equal(string.Empty, panel.DoubaoApiKeyInput);
        Assert.Equal(string.Empty, panel.VolcAccessKeyInput);
        Assert.Equal(string.Empty, panel.VolcSecretKeyInput);
        Assert.True(speech.HasDoubaoApiKey);
        Assert.True(speech.HasVolcKeys);
        Assert.Equal("已保存 · ****1234", panel.DoubaoApiKeyMaskText);
        Assert.Equal("已保存 · ****5678", panel.VolcAccessKeyMaskText);
        Assert.Equal("已保存 · ****9012", panel.VolcSecretKeyMaskText);
        Assert.DoesNotContain("api-key-1234", panel.DoubaoApiKeyMaskText);
        Assert.DoesNotContain("AK-pair-5678", panel.VolcAccessKeyMaskText);

        Assert.Equal("正在获取音色列表…", panel.DirectoryTitle);
        Assert.Equal(string.Empty, panel.DirectoryDetail);
        Assert.False(panel.HasDirectoryDetail);
        Assert.Equal("刷新", panel.DirectoryActionText);
        Assert.True(panel.ShowDirectoryAction);
        Assert.False(panel.DirectoryActionEnabled);
        Assert.False(panel.DirectoryIsError);
        Assert.False(panel.DirectoryIsMuted);

        gate.SetResult(DoubaoVoices());
        await speech.PendingDoubaoRefresh!;

        Assert.Equal("已获取 4 个音色", panel.DirectoryTitle);
        Assert.Equal("12-16 23:05 更新 · 中文 · 有声阅读 / 通用场景 / 角色扮演", panel.DirectoryDetail);
        Assert.Equal("刷新", panel.DirectoryActionText);
        Assert.True(panel.DirectoryActionEnabled);
        Assert.False(panel.DirectoryIsError);
        Assert.False(panel.DirectoryIsMuted);
        Assert.Equal(
            "4 个音色 · 约 1.47 元/万字符（30 万字的书约 88 元）· 按输入字符计费，汉字 1 字 = 2 计费字符",
            panel.TierSummary);
        Assert.Equal(DoubaoDefaultHintReady, panel.DefaultVoiceHint);
        Assert.All(panel.DefaultSlots, s => Assert.True(s.IsEnabled));
        Assert.Equal(["擎苍", "悬疑解说", "温柔淑女"], panel.DefaultSlots.Select(s => s.VoiceName));
    }

    [Fact]
    public async Task 只填APIKey可单独保存且不触发目录拉取()
    {
        int fetches = 0;
        var (panel, speech) = await CreateAsync(_ =>
        {
            fetches++;
            return Task.FromResult(DoubaoVoices());
        });
        await panel.SelectProviderCommand.ExecuteAsync(DoubaoVoiceCatalog.ProviderId);

        panel.DoubaoApiKeyInput = "api-key-only-1234";
        await panel.SaveServiceCommand.ExecuteAsync(null);

        Assert.Equal("在线朗读设置已保存", _host.Toasts.Last());
        Assert.True(speech.HasDoubaoApiKey);
        Assert.False(speech.HasVolcKeys);
        Assert.Equal(0, fetches);
        Assert.Null(speech.PendingDoubaoRefresh);
        Assert.Equal("已保存 · ****1234", panel.DoubaoApiKeyMaskText);
        Assert.Equal("未填写", panel.VolcAccessKeyMaskText);
        Assert.Equal("音色列表未获取", panel.DirectoryTitle);
        Assert.False(panel.ShowDirectoryAction);
    }

    [Fact]
    public async Task 手动刷新有旧缓存时显示正在更新并保留旧列表可用()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<VoiceInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        DateTimeOffset nowUtc = FetchedUtc;
        var (panel, speech) = await CreateAsync(_ => gate.Task, () => nowUtc);
        await panel.SelectProviderCommand.ExecuteAsync(DoubaoVoiceCatalog.ProviderId);
        panel.DoubaoApiKeyInput = "api-key-1234";
        panel.VolcAccessKeyInput = "AK-pair-5678";
        panel.VolcSecretKeyInput = "SK-pair-9012";
        await panel.SaveServiceCommand.ExecuteAsync(null);
        gate.SetResult(DoubaoVoices());
        await speech.PendingDoubaoRefresh!;
        Assert.Equal("已获取 4 个音色", panel.DirectoryTitle);
        int toasts = _host.Toasts.Count;

        // 手动刷新：有旧缓存 → 正在更新，旧列表仍可用，不 toast
        gate = new TaskCompletionSource<IReadOnlyList<VoiceInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task refresh = panel.RefreshDoubaoCommand.ExecuteAsync(null);

        Assert.Equal("正在更新音色列表…", panel.DirectoryTitle);
        Assert.Equal("仍可用 12-16 23:05 的 4 个音色", panel.DirectoryDetail);
        Assert.Equal("刷新", panel.DirectoryActionText);
        Assert.False(panel.DirectoryActionEnabled);
        Assert.True(panel.ShowDirectoryAction);
        Assert.False(panel.DirectoryIsError);
        Assert.True(panel.DefaultSlots[0].IsEnabled);
        Assert.Equal("擎苍", panel.DefaultSlots[0].VoiceName);
        Assert.Equal("4 个音色 · 约 1.47 元/万字符（30 万字的书约 88 元）· 按输入字符计费，汉字 1 字 = 2 计费字符", panel.TierSummary);
        Assert.Equal(toasts, _host.Toasts.Count);

        // 失败：保留旧缓存、原因与重试按钮，不 toast
        gate.SetException(new SpeechException(SpeechErrorKind.Network, "网络无法连接，请检查网络后重试"));
        await refresh;

        Assert.Equal("音色列表更新失败：网络无法连接，请检查网络后重试", panel.DirectoryTitle);
        Assert.Equal("仍使用 12-16 23:05 的 4 个音色", panel.DirectoryDetail);
        Assert.Equal("重试", panel.DirectoryActionText);
        Assert.True(panel.DirectoryActionEnabled);
        Assert.True(panel.DirectoryIsError);
        Assert.False(panel.DirectoryIsMuted);
        Assert.Equal(toasts, _host.Toasts.Count);
        Assert.True(panel.DefaultSlots[0].IsEnabled);
        Assert.Equal("擎苍", panel.DefaultSlots[0].VoiceName);
        Assert.Equal(DoubaoDefaultHintReady, panel.DefaultVoiceHint);

        // 重试成功：更新时间与音色数刷新，手动触发才 toast
        nowUtc = new DateTimeOffset(2026, 12, 16, 15, 30, 0, TimeSpan.Zero);
        gate = new TaskCompletionSource<IReadOnlyList<VoiceInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task retry = panel.RefreshDoubaoCommand.ExecuteAsync(null);
        Assert.Equal("正在更新音色列表…", panel.DirectoryTitle);
        gate.SetResult(DoubaoVoices().Take(3).ToArray());
        await retry;

        Assert.Equal("已获取 3 个音色", panel.DirectoryTitle);
        Assert.Equal("12-16 23:30 更新 · 中文 · 有声阅读 / 通用场景 / 角色扮演", panel.DirectoryDetail);
        Assert.Equal("刷新", panel.DirectoryActionText);
        Assert.True(panel.DirectoryActionEnabled);
        Assert.False(panel.DirectoryIsError);
        Assert.Equal("音色列表已更新：3 个音色", _host.Toasts.Last());
        Assert.Equal(["擎苍", "悬疑解说", "温柔淑女"], panel.DefaultSlots.Select(s => s.VoiceName));
    }

    [Fact]
    public async Task 获取失败无旧缓存时显示原因与重试()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<VoiceInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (panel, speech) = await CreateAsync(_ => gate.Task);
        await panel.SelectProviderCommand.ExecuteAsync(DoubaoVoiceCatalog.ProviderId);
        panel.VolcAccessKeyInput = "AK-bad-1234";
        panel.VolcSecretKeyInput = "SK-bad-5678";
        await panel.SaveServiceCommand.ExecuteAsync(null);

        gate.SetException(new SpeechException(SpeechErrorKind.Auth, "AccessKey 或 SecretKey 无效"));
        await speech.PendingDoubaoRefresh!;

        Assert.Equal("音色列表获取失败：AccessKey 或 SecretKey 无效", panel.DirectoryTitle);
        Assert.Equal("请检查密钥后重试", panel.DirectoryDetail);
        Assert.Equal("重试", panel.DirectoryActionText);
        Assert.True(panel.ShowDirectoryAction);
        Assert.True(panel.DirectoryActionEnabled);
        Assert.True(panel.DirectoryIsError);
        Assert.False(panel.DirectoryIsMuted);
        Assert.Equal(MissingTierSummary, panel.TierSummary);
        Assert.Equal(DoubaoDefaultHintMissing, panel.DefaultVoiceHint);
        Assert.All(panel.DefaultSlots, s =>
        {
            Assert.False(s.IsEnabled);
            Assert.Equal("未选择", s.VoiceName);
        });
    }

    [Fact]
    public async Task 拉取成功但零个音色时覆盖为空目录并禁用默认音色()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<VoiceInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (panel, speech) = await CreateAsync(_ => gate.Task);
        await panel.SelectProviderCommand.ExecuteAsync(DoubaoVoiceCatalog.ProviderId);
        panel.VolcAccessKeyInput = "AK-pair-5678";
        panel.VolcSecretKeyInput = "SK-pair-9012";
        await panel.SaveServiceCommand.ExecuteAsync(null);

        gate.SetResult([]);
        await speech.PendingDoubaoRefresh!;

        Assert.Equal("已获取 0 个音色", panel.DirectoryTitle);
        Assert.Equal("没有符合「中文 · 有声阅读 / 通用场景 / 角色扮演」的音色；可稍后点「刷新」重试", panel.DirectoryDetail);
        Assert.Equal("刷新", panel.DirectoryActionText);
        Assert.True(panel.DirectoryActionEnabled);
        Assert.False(panel.DirectoryIsError);
        Assert.False(panel.DirectoryIsMuted);
        Assert.Equal(MissingTierSummary, panel.TierSummary);
        Assert.Equal(DoubaoDefaultHintEmpty, panel.DefaultVoiceHint);
        Assert.All(panel.DefaultSlots, s =>
        {
            Assert.False(s.IsEnabled);
            Assert.Equal("未选择", s.VoiceName);
        });

        // 空结果后点刷新（重试）不因为「已获取」而误报禁用：按钮可用；禁用行仍不展开、不提示
        int toasts = _host.Toasts.Count;
        panel.ToggleDefaultVoicePickerCommand.Execute(panel.DefaultSlots[1]);
        Assert.False(panel.DefaultSlots[1].IsExpanded);
        Assert.Equal(toasts, _host.Toasts.Count);
    }

    [Fact]
    public async Task 跨年缓存时间带年份显示()
    {
        var (panel, _) = await CreateDoubaoReadyAsync(localNow: () => NextYearLocal);

        Assert.Equal("已获取 4 个音色", panel.DirectoryTitle);
        Assert.Equal("2026-12-16 23:05 更新 · 中文 · 有声阅读 / 通用场景 / 角色扮演", panel.DirectoryDetail);
    }

    [Fact]
    public async Task 豆包单档说明与默认音色选择器没有档位胶囊()
    {
        var (panel, speech) = await CreateDoubaoReadyAsync();

        Assert.Equal(["豆包 3.0"], panel.TierOptions.Select(t => t.Name));
        Assert.True(panel.HasTiers);
        Assert.False(panel.ShowTierSelector);
        Assert.Equal(
            "4 个音色 · 约 1.47 元/万字符（30 万字的书约 88 元）· 按输入字符计费，汉字 1 字 = 2 计费字符",
            panel.TierSummary);
        Assert.Equal(["擎苍", "悬疑解说", "温柔淑女"], panel.DefaultSlots.Select(s => s.VoiceName));

        var narrator = panel.DefaultSlots[0];
        Assert.True(narrator.IsEnabled);
        panel.ToggleDefaultVoicePickerCommand.Execute(narrator);

        Assert.True(narrator.IsExpanded);
        Assert.True(narrator.Picker.IsOpen);
        Assert.Empty(narrator.Picker.TierChips);
        Assert.False(narrator.Picker.HasTierFilter);
        // 槽内选择器（chips:false）不显示档位说明行；说明文案仍由 VM 提供给设置页档位行
        Assert.False(narrator.Picker.ShowTierSummary);
        Assert.Equal("豆包 3.0 · 4 个音色 · 约 1.47 元/万字符", narrator.Picker.TierSummary);
        Assert.Equal(4, narrator.Picker.Options.Count);
        Assert.Equal(
            ["有声阅读 · 男 · 中年", "有声阅读 · 男 · 青年", "通用场景 · 女 · 青年", "角色扮演 · 男 · 青年"],
            narrator.Picker.Options.Select(o => o.Description));
        Assert.Single(narrator.Picker.Options, o => o.IsCurrent && o.Name == "擎苍");

        // 搜场景：只剩角色扮演；无结果时是单档空态，没有「在全部档位里搜」
        narrator.Picker.Filter = "角色扮演";
        var hit = Assert.Single(narrator.Picker.Options);
        Assert.Equal("四郎", hit.Name);
        narrator.Picker.Filter = "没有这个音色";
        Assert.True(narrator.Picker.IsEmpty);
        Assert.Equal("没有匹配的音色", narrator.Picker.EmptyText);
        Assert.False(narrator.Picker.CanSearchAllTiers);

        // 选中即写库并收起
        narrator.Picker.Filter = "四郎";
        narrator.Picker.SelectCommand.Execute(narrator.Picker.Options.Single());
        Assert.True(await _host.WaitUntilAsync(() => Task.FromResult(speech.NarratorVoiceId == "multi_male_silang_v3_uranus_bigtts")));
        Assert.False(narrator.IsExpanded);
        Assert.False(narrator.Picker.IsOpen);
        Assert.Equal("四郎", narrator.VoiceName);
        Assert.Equal("旁白默认音色：四郎", _host.Toasts.Last());
    }

    [Fact]
    public async Task 切换平台时收起选择器且两平台默认音色互不覆盖()
    {
        var (panel, speech) = await CreateDoubaoReadyAsync();

        // 先在豆包平台把旁白改成四郎
        var narrator = panel.DefaultSlots[0];
        panel.ToggleDefaultVoicePickerCommand.Execute(narrator);
        narrator.Picker.Filter = "四郎";
        narrator.Picker.SelectCommand.Execute(narrator.Picker.Options.Single());
        Assert.True(await _host.WaitUntilAsync(() => Task.FromResult(speech.NarratorVoiceId == "multi_male_silang_v3_uranus_bigtts")));

        // 展开着选择器切回腾讯云：选择器收起、目录变回四档、默认音色是腾讯云自己的
        panel.ToggleDefaultVoicePickerCommand.Execute(narrator);
        Assert.True(narrator.Picker.IsOpen);
        await panel.SelectProviderCommand.ExecuteAsync(TencentVoiceCatalog.ProviderId);

        Assert.False(narrator.IsExpanded);
        Assert.False(narrator.Picker.IsOpen);
        Assert.Equal(["云大渊", "云大围", "云小团"], panel.DefaultSlots.Select(s => s.VoiceName));
        Assert.Equal("腾讯云", speech.Catalog.ProviderShortName);

        narrator.Picker.Open(narrator.VoiceId, _ => { }, _ => { });
        Assert.Equal(5, narrator.Picker.TierChips.Count);
        Assert.True(narrator.Picker.HasTierFilter);
        Assert.True(narrator.Picker.ShowTierSummary);
        Assert.Equal("超自然 2.0 · 23 个音色 · 约 2.5 元/万字", narrator.Picker.TierSummary);
        narrator.Picker.Close();

        // 再切回豆包：豆包上次选的「四郎」还在，选择器仍是单档
        await panel.SelectProviderCommand.ExecuteAsync(DoubaoVoiceCatalog.ProviderId);
        Assert.Equal(["四郎", "悬疑解说", "温柔淑女"], panel.DefaultSlots.Select(s => s.VoiceName));
        Assert.False(panel.ShowTierSelector);
        Assert.True(narrator.IsEnabled);

        panel.ToggleDefaultVoicePickerCommand.Execute(narrator);
        Assert.True(narrator.Picker.IsOpen);
        Assert.Empty(narrator.Picker.TierChips);
        Assert.False(narrator.Picker.HasTierFilter);
        Assert.Equal("豆包 3.0 · 4 个音色 · 约 1.47 元/万字符", narrator.Picker.TierSummary);
        Assert.Single(narrator.Picker.Options, o => o.IsCurrent && o.Name == "四郎");
    }

    public void Dispose() => _host.Dispose();
}
