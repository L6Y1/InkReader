using System.Text;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.Speech;
using InkReader.Speech.Tencent;

namespace InkReader.App.Tests;

/// <summary>阅读页与云端朗读的接线：未配置时的提示、朗读方式的默认值、顶栏按钮的启停。</summary>
public sealed class ReaderSpeechTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();

    private async Task<(ReaderViewModel Reader, SpeechSettingsStore Speech)> CreateAsync(
        Func<SpeechServices>? servicesFactory = null, IAudioPlayer? player = null)
    {
        var store = _host.CreateStore();
        var values = await store.LoadAsync();
        var speech = new SpeechSettingsStore(store, _host.Library, servicesFactory);
        speech.Load(values);
        var settings = new SettingsViewModel(store, new TtsService(), _host.Messenger, speech);
        var reader = new ReaderViewModel(_host.Library, settings, new TtsService(), _host.Messenger, speech, player);
        return (reader, speech);
    }

    /// <summary>把合成文本原样当音频返回，播放器再把它当一句话播出去。</summary>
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

    /// <summary>一直播到被取消或 Stop 为止，用来观察「正在朗读」这段时间按钮的状态。</summary>
    private sealed class BlockingPlayer : IAudioPlayer
    {
        private TaskCompletionSource? _gate;

        public int Played { get; private set; }

        public List<string> Events { get; } = [];

        public bool IsPlaying { get; private set; }

        public Task PlayAsync(byte[] data, CancellationToken ct = default)
        {
            Played++;
            IsPlaying = true;
            _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => _gate.TrySetResult());
            return _gate.Task;
        }

        public void Pause() => Events.Add("pause");

        public void Resume() => Events.Add("resume");

        public void Stop()
        {
            Events.Add("stop");
            Release();
        }

        public void Release()
        {
            IsPlaying = false;
            _gate?.TrySetResult();
        }

        public void Dispose() => Release();
    }

    [Fact]
    public async Task 缺省按系统朗读且朗读方式跟随设置()
    {
        var (reader, speech) = await CreateAsync();

        Assert.False(reader.IsCloudMode);
        Assert.False(reader.Speech.ShowProviderBadge);

        await speech.SetModeAsync(TtsReadMode.Cloud);

        Assert.True(reader.IsCloudMode);
        Assert.True(reader.Speech.ShowProviderBadge);
        Assert.Contains("分角色", reader.SpeechStageText);
        Assert.Equal("腾讯云 · 24k", reader.Speech.ProviderBadge);

        await speech.SetModeAsync(TtsReadMode.System);

        Assert.False(reader.Speech.ShowProviderBadge);
    }

    [Fact]
    public async Task 云端朗读未配置密钥时给出可去设置的提示()
    {
        var (reader, speech) = await CreateAsync();
        await speech.SetModeAsync(TtsReadMode.Cloud);
        await reader.OpenBookAsync(_host.WriteBook("语音书"));
        await reader.SetPagerSpecAsync(TestHost.Spec());

        // 顶栏是 ToggleButton：点下去先把自己的 IsChecked（= IsTtsActive）置为 true
        reader.IsTtsActive = true;
        await reader.ToggleTtsCommand.ExecuteAsync(null);

        Assert.False(reader.IsTtsActive);
        Assert.True(reader.HasSpeechError);
        Assert.Contains("密钥", reader.SpeechErrorText);
        Assert.True(reader.SpeechErrorCanOpenSettings);
        Assert.Contains(_host.Drawers, d => d.Tab == DrawerTab.Tts);
    }

    [Fact]
    public async Task 朗读开始后顶栏按钮可以再次点击停止()
    {
        var player = new BlockingPlayer();
        var (reader, speech) = await CreateAsync(
            () => new SpeechServices(new EchoTts(), null, new NoCache()), player);
        await speech.SetTencentSecretAsync("secret-id", "secret-key");
        await speech.SetModeAsync(TtsReadMode.Cloud);
        await reader.OpenBookAsync(_host.WriteBook("语音书"));
        await reader.SetPagerSpecAsync(TestHost.Spec());

        var start = reader.ToggleTtsCommand.ExecuteAsync(null);

        // 命令必须立刻返回。如果它 await 整个朗读循环，AsyncRelayCommand 会一直
        // 处于执行中，CanExecute 变成 false，顶栏按钮被禁用，就没法再点一次停止。
        Assert.Same(start, await Task.WhenAny(start, Task.Delay(3000)));
        await WaitUntilAsync(() => reader.IsTtsActive && player.Played > 0);
        Assert.NotNull(reader.PendingSpeechRun);
        Assert.True(reader.ToggleTtsCommand.CanExecute(null));

        await reader.ToggleTtsCommand.ExecuteAsync(null);

        Assert.False(reader.IsTtsActive);
        Assert.Contains("stop", player.Events);
    }

    [Fact]
    public async Task 试听音色会先停掉正在进行的云端朗读()
    {
        var player = new BlockingPlayer();
        var (reader, speech) = await CreateAsync(
            () => new SpeechServices(new EchoTts(), null, new NoCache()), player);
        await speech.SetTencentSecretAsync("secret-id", "secret-key");
        await speech.SetModeAsync(TtsReadMode.Cloud);
        await reader.OpenBookAsync(_host.WriteBook("语音书"));
        await reader.SetPagerSpecAsync(TestHost.Spec());

        await reader.ToggleTtsCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => reader.IsTtsActive && player.Played > 0);

        // 试听会先停朗读，再合成并播放样例句：播放器上应先后出现「停止」与第二次播放
        var trial = reader.TrialVoiceAsync("n");
        await WaitUntilAsync(() => player.Events.Contains("stop") && player.Played >= 2);

        Assert.False(reader.IsTtsActive);
        Assert.False(reader.IsTtsPaused);

        player.Release();
        await trial;
    }

    [Fact]
    public async Task 启动读入云端设置后朗读页签状态与平台角标一致()
    {
        // 复现启动顺序：设置还没读入就建好阅读页，随后 SettingsViewModel.LoadAsync 才把库里的
        // 「AI 分角色」读进 SpeechSettingsStore。阅读页必须跟着更新，不能停在「系统朗读（离线）」。
        var store = _host.CreateStore();
        await store.SaveAsync(SettingsStore.KeyTtsMode, "cloud");
        await store.SaveAsync(SettingsStore.KeyTtsProvider, TencentVoiceCatalog.ProviderId);

        var speech = new SpeechSettingsStore(store, _host.Library);
        var settings = new SettingsViewModel(store, new TtsService(), _host.Messenger, speech);
        var reader = new ReaderViewModel(_host.Library, settings, new TtsService(), _host.Messenger, speech);
        Assert.False(reader.IsCloudMode);

        await settings.LoadAsync();

        Assert.True(reader.IsCloudMode);
        Assert.Equal("AI 分角色 · 未开始", reader.SpeechStageText);
        Assert.Equal("腾讯云 · 24k", reader.Speech.ProviderBadge);
        Assert.True(reader.Speech.ShowProviderBadge);
    }

    [Fact]
    public async Task 系统朗读时不打开朗读页签()
    {
        var (reader, _) = await CreateAsync();
        await reader.OpenBookAsync(_host.WriteBook("语音书"));
        await reader.SetPagerSpecAsync(TestHost.Spec());

        Assert.False(reader.IsCloudMode);
        Assert.Equal("系统朗读（离线）", reader.SpeechStageText);
        Assert.False(reader.Speech.ShowProviderBadge);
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

    public void Dispose() => _host.Dispose();
}
