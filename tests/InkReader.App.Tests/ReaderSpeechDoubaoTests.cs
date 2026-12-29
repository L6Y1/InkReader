using System.Text;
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
/// 朗读页签与阅读页的豆包接入（规范 v2.8 §3.13）：
/// 缺 API Key 文案、目录为空时的常驻提示条与开始朗读守卫、角色行 toast、目录恢复后隐藏提示条、
/// 角标「豆包 3.0 · 24k」、「打开设置」直达设置 · 朗读二级面板并触发目录自动检查。
/// 只测视图模型与临时库，不联网、不播真实音频。
/// </summary>
public sealed class ReaderSpeechDoubaoTests : IDisposable
{
    private const string CatalogMissingText =
        "音色列表未获取：请先到「设置 · 朗读 › 在线服务」填写火山引擎 AccessKey 与 SecretKey 并刷新音色列表。";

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

    private sealed class EchoTts : ITtsProvider
    {
        public string Id => "fake";

        public string DisplayName => "假平台";

        public int MaxTextLength => 150;

        public VoiceCatalog Catalog { get; } = new(
            "fake", "假平台",
            [new VoiceInfo("n", "旁白音", VoiceGender.Unspecified, "旁白")],
            narratorVoiceId: "n", maleVoiceId: "n", femaleVoiceId: "n");

        public Task<SynthesizedAudio> SynthesizeAsync(SynthesisRequest request, CancellationToken ct = default)
            => Task.FromResult(new SynthesizedAudio(Encoding.UTF8.GetBytes(request.Text), "audio/mpeg"));
    }

    private sealed class NoCache : ISpeechCache
    {
        public Task<byte[]?> GetAudioAsync(string key, CancellationToken ct = default) => Task.FromResult<byte[]?>(null);

        public Task PutAudioAsync(string key, byte[] data, CancellationToken ct = default) => Task.CompletedTask;

        public Task<string?> GetAnalysisAsync(string key, CancellationToken ct = default) => Task.FromResult<string?>(null);

        public Task PutAnalysisAsync(string key, string json, CancellationToken ct = default) => Task.CompletedTask;

        public Task ClearAsync(CancellationToken ct = default) => Task.CompletedTask;

        public long GetSizeBytes() => 0;
    }

    private sealed class InstantPlayer : IAudioPlayer
    {
        public bool IsPlaying => false;

        public Task PlayAsync(byte[] data, CancellationToken ct = default) => Task.CompletedTask;

        public void Pause() { }

        public void Resume() { }

        public void Stop() { }

        public void Dispose() { }
    }

    private sealed class NoopDialog : IDialogService
    {
        public IReadOnlyList<string> PickTxtFiles() => [];
    }

    private async Task<(ReaderViewModel Reader, SpeechSettingsStore Speech, int[] ServicesCalls)> CreateReaderAsync(
        Func<CancellationToken, Task<IReadOnlyList<VoiceInfo>>>? fetch = null)
    {
        var store = _host.CreateStore();
        var values = await store.LoadAsync();
        int[] calls = [0];
        var speech = new SpeechSettingsStore(
            store,
            _host.Library,
            servicesFactory: () =>
            {
                calls[0]++;
                return new SpeechServices(new EchoTts(), null, new NoCache());
            },
            doubaoFetch: fetch ?? (_ => Task.FromResult(DoubaoVoices())));
        speech.Load(values);
        var settings = new SettingsViewModel(store, new TtsService(), _host.Messenger, speech);
        var reader = new ReaderViewModel(_host.Library, settings, new TtsService(), _host.Messenger, speech, new InstantPlayer());
        return (reader, speech, calls);
    }

    private string WriteShortBook(string name)
    {
        string path = Path.Combine(_host.Dir, name + ".txt");
        File.WriteAllText(path, "第一章 启程\n林晚说道。\n", new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public async Task 缺豆包APIKey时提示先填APIKey并可直达朗读设置()
    {
        var (reader, speech, calls) = await CreateReaderAsync();
        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        await speech.SetModeAsync(TtsReadMode.Cloud);
        await reader.OpenBookAsync(WriteShortBook("豆包语音书"));
        await reader.SetPagerSpecAsync(TestHost.Spec());

        Assert.True(reader.IsCloudMode);
        Assert.Equal("豆包 3.0 · 24k", reader.Speech.ProviderBadge);
        Assert.Equal("火山引擎 · 豆包 3.0", reader.Speech.ProviderName);
        Assert.True(reader.ShowCatalogMissing);
        Assert.Equal(CatalogMissingText, reader.CatalogMissingText);

        reader.IsTtsActive = true;
        await reader.ToggleTtsCommand.ExecuteAsync(null);

        Assert.False(reader.IsTtsActive);
        Assert.True(reader.HasSpeechError);
        Assert.Equal(
            "AI 分角色朗读需要先填写火山引擎豆包 3.0 的 API Key，请到「设置 · 朗读」里填写。",
            reader.SpeechErrorText);
        Assert.True(reader.SpeechErrorCanOpenSettings);
        Assert.False(reader.SpeechErrorCanRetry);
        Assert.Equal(0, calls[0]);

        reader.OpenVoiceSettingsCommand.Execute(null);
        Assert.Equal(new Messages.OpenDrawer(DrawerTab.Settings, "voice"), _host.Drawers.Last());
        reader.OpenSettingsCommand.Execute(null);
        Assert.Equal(new Messages.OpenDrawer(DrawerTab.Settings), _host.Drawers.Last());
    }

    [Fact]
    public async Task 目录为空时常驻提示条显示开始朗读不发请求角色行只提示不进子页()
    {
        IReadOnlyList<VoiceInfo> current = [];
        var (reader, speech, calls) = await CreateReaderAsync(_ => Task.FromResult(current));
        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        await speech.SetModeAsync(TtsReadMode.Cloud);
        await speech.SetDoubaoSecretAsync("api-key-1234", "AK-pair-5678", "SK-pair-9012");
        await speech.PendingDoubaoRefresh!;
        Assert.Equal(DoubaoDirectoryState.Ready, speech.DoubaoDirectory.State);
        Assert.Empty(speech.Catalog.Voices);
        await reader.OpenBookAsync(WriteShortBook("豆包语音书"));
        await reader.SetPagerSpecAsync(TestHost.Spec());

        Assert.True(reader.ShowCatalogMissing);
        Assert.Equal(CatalogMissingText, reader.CatalogMissingText);
        Assert.Equal("豆包 3.0 · 24k", reader.Speech.ProviderBadge);

        // 点开始朗读：不进入分析、不发出任何合成请求，不新增错误条
        reader.IsTtsActive = true;
        await reader.ToggleTtsCommand.ExecuteAsync(null);

        Assert.False(reader.IsTtsActive);
        Assert.False(reader.HasSpeechError);
        Assert.False(reader.IsAnalyzingSpeech);
        Assert.True(reader.ShowCatalogMissing);
        Assert.Equal(0, calls[0]);

        // 点角色行：入口禁用，不进子页，只 toast
        var panel = reader.Speech;
        panel.LoadRoster(
        [
            new SpeechRoleEntry(SpeechScript.NarratorSpeaker, RoleGender.Unknown, string.Empty, false, true),
            new SpeechRoleEntry("林晚", RoleGender.Female, string.Empty, false, true),
        ]);
        Assert.NotNull(panel.Narrator);
        panel.OpenRolePickerCommand.Execute(panel.TempGroup.Present[0]);

        Assert.Null(panel.PickingRole);
        Assert.False(panel.IsPickingVoice);
        Assert.False(panel.Picker.IsOpen);
        Assert.Equal("音色列表未获取，请先到「设置 · 朗读」刷新音色列表", _host.Toasts.Last());

        // 目录恢复：常驻提示条消失、可进子页、选择器为单档说明
        current = DoubaoVoices();
        Assert.True(await speech.RefreshDoubaoCatalogAsync());
        Assert.Equal(4, panel.Catalog.Voices.Count);
        Assert.False(reader.ShowCatalogMissing);
        Assert.Equal("豆包 3.0 · 24k", panel.ProviderBadge);

        panel.OpenRolePickerCommand.Execute(panel.TempGroup.Present[0]);
        Assert.NotNull(panel.PickingRole);
        Assert.True(panel.Picker.IsOpen);
        Assert.Empty(panel.Picker.TierChips);
        Assert.False(panel.Picker.HasTierFilter);
        Assert.True(panel.Picker.ShowTierSummary);
        Assert.Equal("豆包 3.0 · 4 个音色 · 约 1.47 元/万字符", panel.Picker.TierSummary);
        Assert.Equal(4, panel.Picker.Options.Count);
        panel.CloseRolePickerCommand.Execute(null);
        Assert.Null(panel.PickingRole);

        // 目录恢复后点开始朗读：通过前置校验、创建服务并完整读完（假合成、假播放器，不联网）
        reader.IsTtsActive = true;
        await reader.ToggleTtsCommand.ExecuteAsync(null);
        Assert.Equal(1, calls[0]);
        if (reader.PendingSpeechRun is { } run)
            Assert.Same(run, await Task.WhenAny(run, Task.Delay(3000)));
        Assert.False(reader.HasSpeechError);
        Assert.False(reader.IsTtsActive);
    }

    [Fact]
    public async Task 打开设置朗读二级会刷新面板并触发豆包目录自动检查()
    {
        DateTimeOffset nowUtc = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
        int fetches = 0;
        var store = _host.CreateStore();
        var speech = new SpeechSettingsStore(
            store,
            _host.Library,
            doubaoFetch: _ =>
            {
                fetches++;
                return Task.FromResult(DoubaoVoices());
            },
            utcNow: () => nowUtc);
        var shell = new ShellViewModel(_host.Library, store, new TtsService(), speech, new NoopDialog(), _host.Messenger);
        await shell.InitializeAsync();

        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        await speech.SetDoubaoSecretAsync("api-key-1234", "AK-pair-5678", "SK-pair-9012");
        await speech.PendingDoubaoRefresh!;
        Assert.Equal(1, fetches);
        Assert.Equal("已获取 4 个音色", shell.Settings.VoicePanel!.DirectoryTitle);

        // 缓存超过 24 小时：打开设置 · 朗读时自动重新拉取（24 小时内不重复请求）
        nowUtc = nowUtc.AddHours(25);
        _host.Messenger.Send(new Messages.OpenDrawer(DrawerTab.Settings, "voice"));

        Assert.True(shell.IsDrawerOpen);
        Assert.True(shell.IsSettingsTab);
        Assert.True(shell.Settings.IsVoiceOpen);
        Assert.False(shell.Settings.IsHomeOpen);
        Assert.NotNull(speech.PendingDoubaoRefresh);
        await speech.PendingDoubaoRefresh!;
        Assert.Equal(2, fetches);

        // 缓存新鲜时再次进入不再请求
        _host.Messenger.Send(new Messages.OpenDrawer(DrawerTab.Settings, "voice"));
        Assert.Equal(2, fetches);

        // 从设置首页点「朗读」也会触发同样的自动检查；切页签会回到设置首页
        shell.OpenDrawer(DrawerTab.Settings, "voice");
        Assert.True(shell.Settings.IsVoiceOpen);
        // 顶栏齿轮（不带 settingsPage）：即使已在设置 · 朗读二级，也回到设置首页
        shell.OpenDrawer(DrawerTab.Settings);
        Assert.True(shell.Settings.IsHomeOpen);
        Assert.False(shell.Settings.IsVoiceOpen);
        shell.OpenDrawer(DrawerTab.Settings, "voice");
        Assert.True(shell.Settings.IsVoiceOpen);
        shell.OpenDrawer(DrawerTab.Toc);
        Assert.True(shell.Settings.IsHomeOpen);
    }

    public void Dispose() => _host.Dispose();
}
