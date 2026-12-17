using System.Net;
using System.Text;
using System.Text.Json;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.Speech;
using InkReader.Speech.Analysis;

namespace InkReader.App.Tests;

/// <summary>
/// 换章衔接（BUG-12）：从一章末尾读起，读完本章自动进入下一章时——
/// 下一章的分析与第一句音频在本章播放期间就准备好（不重复分析、不在换章后现合成）；
/// 下一章开口时页面跟随翻到新章当前句所在页，且不会被上一章末句的陈旧位置带偏。
/// </summary>
public sealed class ReaderSpeechChapterTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();

    private const string Ch1A = "第一章第一句。";
    private const string Ch1B = "第一章第二句。";
    private const string Ch2A = "第二章第一句。";
    private const string Ch2B = "第二章第二句。";

    private static readonly string TwoChapterBook =
        "第一章 启程\n" + Ch1A + "\n" + Ch1B + "\n\n" +
        "第二章 风云\n" + Ch2A + "\n" + Ch2B + "\n";

    private const string Ch1Narr = "第一章旁白句。";
    private const string Ch1Role = "林晚第一章对白。";
    private const string Ch2Narr = "第二章旁白句。";
    private const string Ch2Role = "林晚第二章对白。";

    private static readonly string RoleBook =
        "第一章 启程\n" + Ch1Narr + "\n" + Ch1Role + "\n\n" +
        "第二章 风云\n" + Ch2Narr + "\n" + Ch2Role + "\n";

    /// <summary>把合成文本原样当音频返回；记录每次合成请求（含音色），供断言线程安全地读取。</summary>
    private sealed class ManualPlayer : IAudioPlayer
    {
        private readonly object _lock = new();
        private readonly List<string> _played = [];
        private TaskCompletionSource? _gate;

        public bool IsPlaying { get; private set; }

        public IReadOnlyList<string> Played
        {
            get { lock (_lock) return _played.ToArray(); }
        }

        public async Task PlayAsync(byte[] data, CancellationToken ct = default)
        {
            string text = Encoding.UTF8.GetString(data);
            lock (_lock) _played.Add(text);
            IsPlaying = true;
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock) _gate = gate;
            using var reg = ct.Register(() => gate.TrySetResult());
            try { await gate.Task.ConfigureAwait(false); }
            finally { IsPlaying = false; }
        }

        public void Release()
        {
            lock (_lock) _gate?.TrySetResult();
        }

        public async Task WaitPlayedAsync(int count, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                lock (_lock)
                    if (_played.Count >= count) return;
                await Task.Delay(10);
            }
            lock (_lock)
                Assert.True(_played.Count >= count, $"等待第 {count} 句开始播放超时（已播 {_played.Count} 句）");
        }

        public void Pause() { }

        public void Resume() { }

        public void Stop() => Release();

        public void Dispose() => Release();
    }

    private sealed class RecordingTts : ITtsProvider
    {
        private readonly object _lock = new();
        private readonly List<SynthesisRequest> _requests = [];

        public IReadOnlyList<SynthesisRequest> Requests
        {
            get { lock (_lock) return _requests.ToArray(); }
        }

        public string Id => "fake";

        public string DisplayName => "假平台";

        public int MaxTextLength => 150;

        // 与设置门面共用同一份真实目录：改角色音色会走设置门面的 Coerce 校验，目录不一致会被落回默认音色
        public VoiceCatalog Catalog { get; } = InkReader.Speech.Tencent.TencentVoiceCatalog.Create();

        public Task<SynthesizedAudio> SynthesizeAsync(SynthesisRequest request, CancellationToken ct = default)
        {
            lock (_lock) _requests.Add(request);
            return Task.FromResult(new SynthesizedAudio(Encoding.UTF8.GetBytes(request.Text), "audio/mpeg"));
        }
    }

    private sealed class MemoryCache : ISpeechCache
    {
        private readonly object _lock = new();
        private readonly Dictionary<string, byte[]> _audio = [];
        private readonly Dictionary<string, string> _analysis = [];

        public Task<byte[]?> GetAudioAsync(string key, CancellationToken ct = default)
        {
            lock (_lock) return Task.FromResult(_audio.TryGetValue(key, out var data) ? data : null);
        }

        public Task PutAudioAsync(string key, byte[] data, CancellationToken ct = default)
        {
            lock (_lock) _audio[key] = data;
            return Task.CompletedTask;
        }

        public Task<string?> GetAnalysisAsync(string key, CancellationToken ct = default)
        {
            lock (_lock) return Task.FromResult(_analysis.TryGetValue(key, out var json) ? json : null);
        }

        public Task PutAnalysisAsync(string key, string json, CancellationToken ct = default)
        {
            lock (_lock) _analysis[key] = json;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken ct = default)
        {
            lock (_lock) { _audio.Clear(); _analysis.Clear(); }
            return Task.CompletedTask;
        }

        public long GetSizeBytes() => 0;
    }

    private sealed class FakeAnalysis(Func<AnalysisRequest, CancellationToken, Task<SpeechScript>>? handler = null)
        : ITextAnalysisProvider
    {
        private readonly object _lock = new();
        private readonly List<string> _requests = [];
        private int _completed;

        public string Id => "fake-analysis";

        public string DisplayName => "假分析";

        public int Completed => Volatile.Read(ref _completed);

        public IReadOnlyList<string> Requests
        {
            get { lock (_lock) return _requests.ToArray(); }
        }

        public async Task<SpeechScript> AnalyzeAsync(AnalysisRequest request, CancellationToken ct = default)
        {
            lock (_lock) _requests.Add(request.Text);
            SpeechScript script = handler is null
                ? NarrateBody(request.Text)
                : await handler(request, ct).ConfigureAwait(false);
            Interlocked.Increment(ref _completed);
            return script;
        }
    }

    /// <summary>把正文每一行当作旁白段（第一章标题行除外），偏移指回原文。</summary>
    private static SpeechScript NarrateBody(string chapterText)
    {
        var segments = new List<SpeechSegment>();
        string[] rawLines = chapterText.Replace("\r", string.Empty).Split('\n');
        int cursor = 0;
        bool title = true;
        foreach (string raw in rawLines)
        {
            int at = chapterText.IndexOf(raw, cursor, StringComparison.Ordinal);
            if (at >= 0) cursor = at + raw.Length;
            string line = raw.Trim();
            if (title) { title = false; continue; }
            if (line.Length == 0) continue;
            segments.Add(new SpeechSegment(SpeechScript.NarratorSpeaker, line, at));
        }
        return new SpeechScript([], segments);
    }

    /// <summary>以「林晚」开头的行归给林晚，其余为旁白。</summary>
    private static SpeechScript NarrateWithRole(string chapterText)
    {
        const string role = "林晚";
        var segments = new List<SpeechSegment>();
        string[] rawLines = chapterText.Replace("\r", string.Empty).Split('\n');
        int cursor = 0;
        bool title = true;
        foreach (string raw in rawLines)
        {
            int at = chapterText.IndexOf(raw, cursor, StringComparison.Ordinal);
            if (at >= 0) cursor = at + raw.Length;
            string line = raw.Trim();
            if (title) { title = false; continue; }
            if (line.Length == 0) continue;
            string speaker = line.StartsWith(role, StringComparison.Ordinal) ? role : SpeechScript.NarratorSpeaker;
            segments.Add(new SpeechSegment(speaker, line, at));
        }
        return new SpeechScript([new SpeechRole(role, RoleGender.Female, AgeGroup.Young)], segments);
    }

    private async Task<(ReaderViewModel Reader, RecordingTts Tts, FakeAnalysis Analysis)> CreateAsync(
        ManualPlayer player, string bookText, FakeAnalysis? analysis = null)
    {
        var tts = new RecordingTts();
        analysis ??= new FakeAnalysis();
        var store = _host.CreateStore();
        var values = await store.LoadAsync();
        var speech = new SpeechSettingsStore(store, _host.Library,
            () => new SpeechServices(tts, analysis, new MemoryCache()));
        speech.Load(values);
        await speech.SetTencentSecretAsync("secret-id", "secret-key");
        await speech.SetModeAsync(TtsReadMode.Cloud);

        var settings = new SettingsViewModel(store, new TtsService(), _host.Messenger, speech);
        var reader = new ReaderViewModel(_host.Library, settings, new TtsService(), _host.Messenger, speech, player);

        string path = Path.Combine(_host.Dir, "换章书.txt");
        File.WriteAllText(path, bookText, new UTF8Encoding(false));
        await reader.OpenBookAsync(path);
        await reader.SetPagerSpecAsync(TestHost.Spec());
        return (reader, tts, analysis);
    }

    [Fact]
    public async Task 从第一章末句读起时下一章开口页面跟到下一章()
    {
        var player = new ManualPlayer();
        var (reader, _, _) = await CreateAsync(player, TwoChapterBook);
        var page = reader.CurrentPage!;
        int index = page.Slice.Text.IndexOf(Ch1B, StringComparison.Ordinal);
        Assert.True(index > 0);

        await reader.StartSpeechFromAsync(page.GlobalOffset + index);
        await player.WaitPlayedAsync(1);
        Assert.Equal(Ch1B, player.Played[^1]);

        player.Release();   // 读完第一章，自动进入第二章
        await player.WaitPlayedAsync(2);
        Assert.Equal(Ch2A, player.Played[^1]);

        await WaitUntilAsync(() => reader.CurrentPage is { ChapterIndex: 1 });
        Assert.Equal(1, reader.CurrentPage!.ChapterIndex);
        Assert.Equal(0, reader.CurrentPage.PageIndex);
        Assert.Contains(Ch2A, reader.CurrentPage.Slice.Text);
        await reader.ToggleTtsCommand.ExecuteAsync(null);   // 停止朗读
    }

    [Fact]
    public async Task 下一章分析在播放期间完成且第一句等本章末句开口才合成()
    {
        var ch2AnalysisStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ch2Analysis = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var analysis = new FakeAnalysis(async (request, ct) =>
        {
            if (request.Text.Contains(Ch2A, StringComparison.Ordinal))
            {
                ch2AnalysisStarted.TrySetResult();
                await ch2Analysis.Task.WaitAsync(ct);
            }
            return NarrateBody(request.Text);
        });
        var player = new ManualPlayer();
        var (reader, tts, _) = await CreateAsync(player, TwoChapterBook, analysis);

        await reader.ToggleTtsCommand.ExecuteAsync(null);   // 从第一章第一句开始
        await player.WaitPlayedAsync(1);
        Assert.Equal(Ch1A, player.Played[^1]);

        // 第一章第一句还在播，下一章的分析已经在后台开始
        await ch2AnalysisStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, analysis.Requests.Count);

        // 分析还没回来，下一章第一句不能提前合成
        Assert.DoesNotContain(tts.Requests, r => r.Text == Ch2A);

        // 放行分析：仍在第一章第一句播放期间，合成仍要等最后一句开口
        ch2Analysis.TrySetResult();
        await WaitUntilAsync(() => analysis.Completed == 2);
        await Task.Delay(80);
        Assert.DoesNotContain(tts.Requests, r => r.Text == Ch2A);

        // 本章第一句读完 → 最后一句开口 → 这时才合成下一章第一句
        player.Release();
        await player.WaitPlayedAsync(2);
        Assert.Equal(Ch1B, player.Played[^1]);
        await WaitUntilAsync(() => tts.Requests.Any(r => r.Text == Ch2A));
        Assert.Equal(1, tts.Requests.Count(r => r.Text == Ch2A));

        // 读完最后一句 → 下一章第一句直接播：不重新分析、不重新合成，页面跟到下一章
        player.Release();
        await player.WaitPlayedAsync(3);
        Assert.Equal(Ch2A, player.Played[^1]);
        Assert.Equal(2, analysis.Requests.Count);
        Assert.Equal(1, tts.Requests.Count(r => r.Text == Ch2A));
        await WaitUntilAsync(() => reader.CurrentPage is { ChapterIndex: 1 });
        await reader.ToggleTtsCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task 预取之后改了角色音色下一章用新音色且已合成的第一句仍命中缓存()
    {
        const string f1 = "403013";   // 云小璇（女声）
        const string f2 = "402000";   // 云晓芙（女声）
        var analysis = new FakeAnalysis((request, _) => Task.FromResult(NarrateWithRole(request.Text)));
        var player = new ManualPlayer();
        var (reader, tts, _) = await CreateAsync(player, RoleBook, analysis);
        await reader.PinFixedRoleAsync("林晚", f1);   // 固定角色：改音色与预取快照都按本书固定表

        await reader.ToggleTtsCommand.ExecuteAsync(null);
        await player.WaitPlayedAsync(1);
        Assert.Equal(Ch1Narr, player.Played[^1]);

        player.Release();
        await player.WaitPlayedAsync(2);   // 第一章最后一句（林晚）开口 → 下一章预取开始
        Assert.Equal(Ch1Role, player.Played[^1]);
        await WaitUntilAsync(() => tts.Requests.Any(r => r.Text == Ch2Narr));

        // 预取完成后、读完本章之前改固定角色的音色：固定表变化，下一章不能沿用旧快照
        await reader.ApplyRoleVoiceAsync("林晚", f2);

        player.Release();                  // 读完第一章 → 第二章旁白开口
        await player.WaitPlayedAsync(3);
        Assert.Equal(Ch2Narr, player.Played[^1]);
        player.Release();                  // 第二章旁白读完 → 林晚那句开口
        await player.WaitPlayedAsync(4);
        Assert.Equal(Ch2Role, player.Played[^1]);

        // 林晚在下一章用新音色；旁白第一句沿用预取时已合成的缓存，不重复合成
        Assert.Equal(f2, tts.Requests.Last(r => r.Text == Ch2Role).VoiceId);
        Assert.Equal(1, tts.Requests.Count(r => r.Text == Ch2Narr));
        await reader.ToggleTtsCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task 预取下一章失败时到换章处才报错且不重复调用分析()
    {
        var analysis = new FakeAnalysis((request, _) =>
        {
            if (request.Text.Contains(Ch2A, StringComparison.Ordinal))
                throw new SpeechException(SpeechErrorKind.Auth, "密钥无效");
            return Task.FromResult(NarrateBody(request.Text));
        });
        var player = new ManualPlayer();
        var (reader, _, _) = await CreateAsync(player, TwoChapterBook, analysis);

        await reader.ToggleTtsCommand.ExecuteAsync(null);
        await player.WaitPlayedAsync(1);
        player.Release();
        await player.WaitPlayedAsync(2);

        // 第一章还在播：预取失败不打断本章
        await Task.Delay(80);
        Assert.False(reader.HasSpeechError);

        // 读完最后一句到换章处才报错
        player.Release();
        await WaitUntilAsync(() => reader.HasSpeechError);
        Assert.Contains("密钥无效", reader.SpeechErrorText);
        Assert.False(reader.IsTtsActive);
        Assert.Equal(2, analysis.Requests.Count);
    }

    [Fact]
    public async Task 固定角色沿用保存音色且未出场固定角色也进朗读面板()
    {
        const string fixedVoice = "403019";
        var analysis = new FakeAnalysis((request, _) => Task.FromResult(NarrateWithRole(request.Text)));
        var player = new ManualPlayer();
        var (reader, tts, _) = await CreateAsync(player, RoleBook, analysis);
        await reader.PinFixedRoleAsync("林晚", fixedVoice);
        await reader.PinFixedRoleAsync("周伯", "403015");

        await reader.ToggleTtsCommand.ExecuteAsync(null);
        await player.WaitPlayedAsync(1);
        await WaitUntilAsync(() => tts.Requests.Any(r => r.Text == Ch1Role));

        var fixedGroup = reader.Speech.FixedGroup;
        var lin = Assert.Single(fixedGroup.Present);
        Assert.Equal("林晚", lin.Speaker);
        Assert.Equal(fixedVoice, lin.VoiceId);
        Assert.True(lin.IsFixed);
        Assert.Contains("女声", lin.Subtitle);

        var missing = Assert.Single(fixedGroup.Missing);
        Assert.Equal("周伯", missing.Speaker);
        Assert.Equal("403015", missing.VoiceId);
        Assert.True(missing.IsMissing);
        Assert.True(missing.IsFixed);
        Assert.False(missing.IsPresent);
        Assert.False(missing.IsCurrent);
        Assert.Equal(0, reader.Speech.TempGroup.Total);
        Assert.NotNull(reader.Speech.Narrator);
        Assert.False(reader.Speech.Narrator!.HasPin);
        Assert.False(reader.Speech.Narrator.IsFixed);
        Assert.Equal(reader.Speech.VoiceLabel(reader.Speech.Narrator.VoiceId), reader.Speech.Narrator.Subtitle);

        // 固定角色保存的跨档 / 显式音色原样用于朗读，不被自动分配替换
        Assert.Equal(fixedVoice, tts.Requests.Last(r => r.Text == Ch1Role).VoiceId);
        await reader.ToggleTtsCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task 临时角色改音色不落固定表固定角色改音色写回()
    {
        const string f1 = "403013";
        const string f2 = "402000";
        var analysis = new FakeAnalysis((request, _) => Task.FromResult(NarrateWithRole(request.Text)));
        var player = new ManualPlayer();
        var (reader, _, _) = await CreateAsync(player, RoleBook, analysis);
        long bookId = (await _host.Library.GetShelfAsync()).Single().Id;

        async Task<IReadOnlyList<FixedRoleVoice>> SavedAsync()
        {
            var store = _host.CreateStore();
            var check = new SpeechSettingsStore(store, _host.Library);
            check.Load(await store.LoadAsync());
            return await check.GetFixedRolesAsync(bookId);
        }

        await reader.ToggleTtsCommand.ExecuteAsync(null);
        await player.WaitPlayedAsync(1);

        await reader.ApplyRoleVoiceAsync("林晚", f1);           // 临时角色：只改本章队列
        Assert.Empty(await SavedAsync());

        await reader.PinFixedRoleAsync("林晚", f1);              // 设为固定：写入固定表
        Assert.Equal(f1, Assert.Single(await SavedAsync()).VoiceId);

        await reader.ApplyRoleVoiceAsync("林晚", f2);           // 固定角色改音色：写回固定表
        Assert.Equal(f2, Assert.Single(await SavedAsync()).VoiceId);

        await reader.RemoveFixedRoleAsync("林晚");               // 删除固定：从固定表移除
        Assert.Empty(await SavedAsync());

        await reader.ToggleTtsCommand.ExecuteAsync(null);
    }

    /// <summary>
    /// 换章分析的真实提供器桩：按用户消息里的正文区分章节，记录每次请求的用户消息，返回给定 content。
    /// </summary>
    private sealed class StubAnalysisHttp(Func<string, string> respond) : HttpMessageHandler
    {
        private readonly object _lock = new();
        private readonly List<string> _users = [];

        public IReadOnlyList<string> Users
        {
            get { lock (_lock) return _users.ToArray(); }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            string user;
            using (var document = JsonDocument.Parse(body))
                user = document.RootElement.GetProperty("messages")[1].GetProperty("content").GetString() ?? string.Empty;
            lock (_lock) _users.Add(user);
            string payload = JsonSerializer.Serialize(new
            {
                choices = new[] { new { message = new { content = respond(user) } } },
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
        }
    }

    /// <summary>
    /// BUG-15 回归：从章末起读时，下一章的分析解析失败一次（模型输出不是 JSON）——
    /// 旧实现不重试、直接静默降级成整章旁白，角色面板只有旁白；
    /// 修复后重试一次得到正常分角色结果，下一章角色照常出现在面板里、按角色音色朗读。
    /// </summary>
    [Fact]
    public async Task 从章末角色句起读时下一章分析失败一次仍分析出角色()
    {
        const string ch1Json = """{"roles":[{"name":"林晚","gender":"女","age":"青年"}],"segments":[{"speaker":"旁白","text":"第一章旁白句。"},{"speaker":"林晚","text":"林晚第一章对白。"}]}""";
        const string ch2Bad = "抱歉，我无法完成这个任务。";
        const string ch2Json = """{"roles":[{"name":"林晚","gender":"女","age":"青年"}],"segments":[{"speaker":"旁白","text":"第二章旁白句。"},{"speaker":"林晚","text":"林晚第二章对白。"}]}""";
        int ch2Calls = 0;
        var http = new StubAnalysisHttp(user => user.Contains("第二章旁白句", StringComparison.Ordinal)
            ? (Interlocked.Increment(ref ch2Calls) == 1 ? ch2Bad : ch2Json)
            : ch1Json);
        var analysis = new OpenAiCompatibleAnalysisProvider(
            new OpenAiCompatibleOptions("https://example.com/v1", "sk-test", "test-model"), new HttpClient(http));

        var tts = new RecordingTts();
        var player = new ManualPlayer();
        var store = _host.CreateStore();
        var values = await store.LoadAsync();
        var speech = new SpeechSettingsStore(store, _host.Library,
            () => new SpeechServices(tts, analysis, new MemoryCache()));
        speech.Load(values);
        await speech.SetTencentSecretAsync("secret-id", "secret-key");
        await speech.SetModeAsync(TtsReadMode.Cloud);
        var settings = new SettingsViewModel(store, new TtsService(), _host.Messenger, speech);
        var reader = new ReaderViewModel(_host.Library, settings, new TtsService(), _host.Messenger, speech, player);
        string path = Path.Combine(_host.Dir, "换章书.txt");
        File.WriteAllText(path, RoleBook, new UTF8Encoding(false));
        await reader.OpenBookAsync(path);
        await reader.SetPagerSpecAsync(TestHost.Spec());

        var page = reader.CurrentPage!;
        int index = page.Slice.Text.IndexOf(Ch1Role, StringComparison.Ordinal);
        Assert.True(index >= 0, "第一页应包含第一章林晚对白：" + page.Slice.Text);

        await reader.StartSpeechFromAsync(page.GlobalOffset + index);
        await player.WaitPlayedAsync(1);
        Assert.Equal(Ch1Role, player.Played[^1]);

        player.Release();
        await player.WaitPlayedAsync(2);
        Assert.Equal(Ch2Narr, player.Played[^1]);
        player.Release();
        await player.WaitPlayedAsync(3);
        Assert.Equal(Ch2Role, player.Played[^1]);

        // 第一章 1 次 + 第二章失败重试 1 次 = 3 次分析请求
        Assert.Equal(3, http.Users.Count);
        Assert.Contains(reader.Speech.TempGroup.Present, r => r.Speaker == "林晚");
        await reader.ToggleTtsCommand.ExecuteAsync(null);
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
