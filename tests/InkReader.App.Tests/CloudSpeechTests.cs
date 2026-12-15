using System.Text;
using InkReader.App.Services.Speech;
using InkReader.Speech;

namespace InkReader.App.Tests;

/// <summary>
/// 云端朗读的播放队列与设置：用假播放器和假平台验证暂停 / 续播 / 跳句 / 换音色 / 缓存，
/// 不需要声卡、不联网。
/// </summary>
public sealed class CloudSpeechTests : IDisposable
{
    private readonly string _cacheDir = Path.Combine(Path.GetTempPath(), "inkreader-cloud-" + Guid.NewGuid().ToString("N"));

    private sealed class FakePlayer : IAudioPlayer
    {
        private TaskCompletionSource? _gate;

        public List<string> Played { get; } = [];

        public List<string> Events { get; } = [];

        public bool Blocking { get; set; }

        public Action<FakePlayer, string>? OnPlay { get; set; }

        public bool IsPlaying { get; private set; }

        public Task PlayAsync(byte[] data, CancellationToken ct = default)
        {
            string text = Encoding.UTF8.GetString(data);
            Played.Add(text);
            IsPlaying = true;
            OnPlay?.Invoke(this, text);
            if (!Blocking) { IsPlaying = false; return Task.CompletedTask; }
            _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => _gate.TrySetResult());
            return _gate.Task;
        }

        public void Release()
        {
            IsPlaying = false;
            _gate?.TrySetResult();
        }

        public void Pause()
        {
            Events.Add("pause");
        }

        public void Resume()
        {
            Events.Add("resume");
        }

        public void Stop()
        {
            Events.Add("stop");
            Release();
        }

        public void Dispose() => Release();
    }

    private sealed class FakeTts : ITtsProvider
    {
        public List<SynthesisRequest> Requests { get; } = [];

        public string Id => "fake";

        public string DisplayName => "假平台";

        public int MaxTextLength => 150;

        public VoiceCatalog Catalog { get; } = new(
            "fake", "假平台",
            [
                new VoiceInfo("n", "旁白音", VoiceGender.Unspecified, "旁白"),
                new VoiceInfo("m", "男声", VoiceGender.Male, "男"),
                new VoiceInfo("f", "女声", VoiceGender.Female, "女"),
            ],
            narratorVoiceId: "n", maleVoiceId: "m", femaleVoiceId: "f");

        public Task<SynthesizedAudio> SynthesizeAsync(SynthesisRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(new SynthesizedAudio(Encoding.UTF8.GetBytes(request.Text), "audio/mpeg"));
        }
    }

    private sealed class MemoryCache : ISpeechCache
    {
        private readonly Dictionary<string, byte[]> _audio = [];
        private readonly Dictionary<string, string> _analysis = [];

        public Task<byte[]?> GetAudioAsync(string key, CancellationToken ct = default)
            => Task.FromResult(_audio.TryGetValue(key, out var data) ? data : null);

        public Task PutAudioAsync(string key, byte[] data, CancellationToken ct = default)
        {
            _audio[key] = data;
            return Task.CompletedTask;
        }

        public Task<string?> GetAnalysisAsync(string key, CancellationToken ct = default)
            => Task.FromResult(_analysis.TryGetValue(key, out var json) ? json : null);

        public Task PutAnalysisAsync(string key, string json, CancellationToken ct = default)
        {
            _analysis[key] = json;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken ct = default)
        {
            _audio.Clear();
            _analysis.Clear();
            return Task.CompletedTask;
        }

        public long GetSizeBytes() => 0;
    }

    private static SpokenLine[] Lines() =>
    [
        new(0, SpeechScript.NarratorSpeaker, "n", "第一句。", 0),
        new(1, "林晚", "f", "第二句。", 5),
        new(2, "沈知白", "m", "第三句。", 10),
        new(3, SpeechScript.NarratorSpeaker, "n", "第四句。", 15),
    ];

    private static (CloudSpeechService Service, FakePlayer Player, FakeTts Tts) Create(ISpeechCache? cache = null)
    {
        var tts = new FakeTts();
        var services = new SpeechServices(tts, null, cache ?? new MemoryCache());
        var player = new FakePlayer();
        return (new CloudSpeechService(services, player), player, tts);
    }

    [Fact]
    public async Task 按顺序逐句播放()
    {
        var (service, player, _) = Create();

        bool completed = await service.SpeakAsync(Lines(), 0, 0, CancellationToken.None);

        Assert.True(completed);
        Assert.Equal(["第一句。", "第二句。", "第三句。", "第四句。"], player.Played);
        Assert.Equal(3, service.CurrentIndex);
        Assert.False(service.IsSpeaking);
    }

    [Fact]
    public async Task 从指定句开始()
    {
        var (service, player, _) = Create();

        await service.SpeakAsync(Lines(), 2, 0, CancellationToken.None);

        Assert.Equal(["第三句。", "第四句。"], player.Played);
    }

    [Fact]
    public async Task 播放中点下一句会跳过当前句()
    {
        var (service, player, _) = Create();
        player.OnPlay = (p, _) =>
        {
            if (p.Played.Count == 2) service.SkipTo(3);   // 播到第二句时点「下一句」
        };

        bool completed = await service.SpeakAsync(Lines(), 0, 0, CancellationToken.None);

        Assert.True(completed);
        Assert.Equal(["第一句。", "第二句。", "第四句。"], player.Played);
    }

    [Fact]
    public async Task 暂停与继续作用在播放器上()
    {
        var (service, player, _) = Create();
        player.Blocking = true;

        var task = service.SpeakAsync(Lines(), 0, 0, CancellationToken.None);
        await WaitUntilAsync(() => player.Played.Count == 1);

        service.Pause();
        Assert.True(service.IsPaused);
        Assert.Contains("pause", player.Events);

        service.Resume();
        Assert.False(service.IsPaused);
        Assert.Contains("resume", player.Events);

        player.Release();
        await WaitUntilAsync(() => player.Played.Count == 2);
        player.Release();
        await WaitUntilAsync(() => player.Played.Count == 3);
        player.Release();
        await WaitUntilAsync(() => player.Played.Count == 4);
        player.Release();
        Assert.True(await task);
    }

    [Fact]
    public async Task 播放中换音色只影响后面的句子()
    {
        var (service, player, tts) = Create();
        player.OnPlay = (p, text) =>
        {
            if (text == "第一句。") service.SetVoiceForSpeaker("林晚", "n");
        };

        await service.SpeakAsync(Lines(), 0, 0, CancellationToken.None);

        var 林晚请求 = tts.Requests.Where(r => r.Text == "第二句。").ToList();
        // 预取可能已用旧音色合成过一次，真正播的这一句必须用新音色
        Assert.NotEmpty(林晚请求);
        Assert.Equal("n", 林晚请求[^1].VoiceId);
        // 已经播完的第一句与别的角色不受影响
        Assert.Equal("n", tts.Requests.First(r => r.Text == "第一句。").VoiceId);
        Assert.Equal("m", tts.Requests.First(r => r.Text == "第三句。").VoiceId);
    }

    [Fact]
    public async Task 对白情感随播放队列传给合成旁白不带()
    {
        var (service, player, tts) = Create();
        SpokenLine[] lines =
        [
            new(0, SpeechScript.NarratorSpeaker, "n", "第一句。", 0),
            new(1, "林晚", "f", "第二句。", 5, SpeechEmotion.Angry, 150),
            new(2, "沈知白", "m", "第三句。", 10, SpeechEmotion.Sad, 60),
        ];

        await service.SpeakAsync(lines, 0, 0, CancellationToken.None);

        Assert.Equal(["第一句。", "第二句。", "第三句。"], player.Played);
        var narrator = tts.Requests.Single(r => r.Text == "第一句。");
        Assert.Equal(SpeechEmotion.Unspecified, narrator.Emotion);
        var lin = tts.Requests.Single(r => r.Text == "第二句。");
        Assert.Equal((SpeechEmotion.Angry, 150), (lin.Emotion, lin.EmotionIntensity));
        var shen = tts.Requests.Single(r => r.Text == "第三句。");
        Assert.Equal((SpeechEmotion.Sad, 60), (shen.Emotion, shen.EmotionIntensity));
    }

    [Fact]
    public async Task 第二次播放同一批句子命中缓存不再请求平台()
    {
        var cache = new MemoryCache();
        var tts = new FakeTts();

        await new CloudSpeechService(new SpeechServices(tts, null, cache), new FakePlayer())
            .SpeakAsync(Lines(), 0, 0, CancellationToken.None);
        int calls = tts.Requests.Count;

        var secondPlayer = new FakePlayer();
        await new CloudSpeechService(new SpeechServices(tts, null, cache), secondPlayer)
            .SpeakAsync(Lines(), 0, 0, CancellationToken.None);

        Assert.Equal(calls, tts.Requests.Count);
        Assert.Equal(4, secondPlayer.Played.Count);
    }

    [Fact]
    public async Task 取消后一句都不播()
    {
        var (service, player, _) = Create();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.SpeakAsync(Lines(), 0, 0, cts.Token));
        Assert.Empty(player.Played);
        Assert.False(service.IsSpeaking);
    }

    [Fact]
    public async Task 试听不改变当前队列()
    {
        var (service, player, tts) = Create();

        await service.PreviewAsync("f", 0, CancellationToken.None);

        Assert.Single(player.Played);
        Assert.Single(tts.Requests);
        Assert.Equal("f", tts.Requests[0].VoiceId);
        Assert.Null(service.CurrentLine);
    }

    [Fact]
    public async Task 每句真正开始播放时才发出播放通知且跳过的句子不通知()
    {
        var (service, player, _) = Create();
        var playing = new List<string>();
        service.LinePlaying += (_, _) => playing.Add(service.CurrentLine!.Text);
        player.OnPlay = (p, _) =>
        {
            if (p.Played.Count == 2) service.SkipTo(3);   // 播到第二句时点「下一句」
        };

        await service.SpeakAsync(Lines(), 0, 0, CancellationToken.None);

        Assert.Equal(["第一句。", "第二句。", "第四句。"], playing);
    }

    [Fact]
    public async Task 换一批句子开始时通知里不再带上一批的末句()
    {
        var (service, _, _) = Create();
        await service.SpeakAsync(Lines(), 0, 0, CancellationToken.None);
        Assert.Equal("第四句。", service.CurrentLine?.Text);

        var seen = new List<(string? Line, int Index, bool Speaking)>();
        service.Changed += (_, _) => seen.Add((service.CurrentLine?.Text, service.CurrentIndex, service.IsSpeaking));
        service.ChapterIndex = 1;

        await service.SpeakAsync([new(0, SpeechScript.NarratorSpeaker, "n", "新章第一句。", 0)], 0, 0,
            CancellationToken.None);

        // 第一条通知（这一批已经开始、还没开口）不能带着上一章的末句和新章的章序号
        Assert.Null(seen[0].Line);
        Assert.Equal(0, seen[0].Index);
        Assert.Equal("新章第一句。", seen.First(s => s.Line is not null).Line);
    }

    public void Dispose()
    {
        try { Directory.Delete(_cacheDir, recursive: true); } catch (IOException) { }
    }

    // 全量验证时四个测试程序集并行跑，合成与播放都是线程池上的任务，
    // 3 秒在负载高时会偶发超时（曾出现「暂停与继续」等到第 4 句时超时）。
    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(10);
        }
        Assert.True(condition(), "等待条件超时");
    }
}
