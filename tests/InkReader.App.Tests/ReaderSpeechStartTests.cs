using System.Text;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.Speech;

namespace InkReader.App.Tests;

/// <summary>
/// 朗读起点（规范 v2.5 §3.10）：顶栏喇叭默认从**当前页第一句**开始；
/// 选中文字「从这里开始听」则从选中处开口，下一次点顶栏仍回到页首。
/// </summary>
public sealed class ReaderSpeechStartTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();

    private const string FirstSentence = "第一句，清早的渡口还没人。";

    private const string SecondSentence = "第二句，船桨搁在石阶上。";

    /// <summary>三句各不相同，才分得清「从页首读」和「从选中处读」。</summary>
    private const string BookText =
        "第一章 起听\n" + FirstSentence + "\n" + SecondSentence + "\n第三句，远处传来钟声。\n";

    /// <summary>把合成文本记下来当音频返回：起点对不对，看第一条请求的文本就知道。</summary>
    private sealed class RecordingTts : ITtsProvider
    {
        public List<string> Texts { get; } = [];

        public string Id => "fake";

        public string DisplayName => "假平台";

        public int MaxTextLength => 150;

        public VoiceCatalog Catalog { get; } = new(
            "fake", "假平台",
            [new VoiceInfo("n", "旁白音", VoiceGender.Unspecified, "旁白")],
            narratorVoiceId: "n", maleVoiceId: "n", femaleVoiceId: "n");

        public Task<SynthesizedAudio> SynthesizeAsync(SynthesisRequest request, CancellationToken ct = default)
        {
            lock (Texts) Texts.Add(request.Text);
            return Task.FromResult(new SynthesizedAudio(Encoding.UTF8.GetBytes(request.Text), "audio/mpeg"));
        }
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

    /// <summary>播一句就挂住：起点确认后由测试 Stop，不让朗读循环跑完。</summary>
    private sealed class HoldPlayer : IAudioPlayer
    {
        private TaskCompletionSource? _gate;

        public int Played { get; private set; }

        public bool IsPlaying { get; private set; }

        public Task PlayAsync(byte[] data, CancellationToken ct = default)
        {
            Played++;
            IsPlaying = true;
            _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => _gate.TrySetResult());
            return _gate.Task;
        }

        public void Pause() { }

        public void Resume() { }

        public void Stop()
        {
            IsPlaying = false;
            _gate?.TrySetResult();
        }

        public void Dispose() => Stop();
    }

    /// <summary>
    /// 第一段位置未知（-1）、后面几段已知：这是真实分析缓存里最常见的形状
    /// （模型把第一段的空白改了字，定位失败）。老写法一遇到 -1 就把第 0 句当成起点。
    /// </summary>
    private sealed class LaggingAnalysis : ITextAnalysisProvider
    {
        public string Id => "lagging-fake";

        public string DisplayName => "定位会失败的假分析";

        public Task<SpeechScript> AnalyzeAsync(AnalysisRequest request, CancellationToken ct = default)
        {
            string text = request.Text;
            SpeechScript script = new([],
            [
                new SpeechSegment(SpeechScript.NarratorSpeaker, FirstSentence, -1),
                new SpeechSegment(SpeechScript.NarratorSpeaker, SecondSentence,
                    text.IndexOf(SecondSentence, StringComparison.Ordinal)),
                new SpeechSegment(SpeechScript.NarratorSpeaker, "第三句，远处传来钟声。",
                    text.IndexOf("第三句", StringComparison.Ordinal)),
            ]);
            return Task.FromResult(script);
        }
    }

    /// <summary>多页章节：翻页场景要真的能翻出第二页。</summary>
    private static readonly string LongBook = BuildLongBook();

    private static string BuildLongBook()
    {
        var sb = new StringBuilder("第一章 长夜\n");
        for (int i = 0; i < 12; i++)
            sb.Append(FirstSentence).Append('\n').Append(SecondSentence).Append('\n');
        return sb.ToString();
    }

    /// <summary>每句「播」一小会儿再结束：让朗读真的往下推进，好在推进过程中翻页。</summary>
    private sealed class PacedPlayer(int delayMs) : IAudioPlayer
    {
        public bool IsPlaying { get; private set; }

        public async Task PlayAsync(byte[] data, CancellationToken ct = default)
        {
            IsPlaying = true;
            try { await Task.Delay(delayMs, ct); }
            catch (OperationCanceledException) { }
            finally { IsPlaying = false; }
        }

        public void Pause() { }

        public void Resume() { }

        public void Stop() { }

        public void Dispose() { }
    }

    private async Task<(ReaderViewModel Reader, RecordingTts Tts)> CreateReadingAsync(
        ITextAnalysisProvider? analysis = null, string? bookText = null, PagerSpec? spec = null,
        IAudioPlayer? player = null)
    {
        var tts = new RecordingTts();
        var store = _host.CreateStore();
        var values = await store.LoadAsync();
        var speech = new SpeechSettingsStore(store, _host.Library,
            () => new SpeechServices(tts, analysis, new NoCache()));
        speech.Load(values);
        await speech.SetTencentSecretAsync("secret-id", "secret-key");
        await speech.SetModeAsync(TtsReadMode.Cloud);

        var settings = new SettingsViewModel(store, new TtsService(), _host.Messenger, speech);
        var reader = new ReaderViewModel(_host.Library, settings, new TtsService(), _host.Messenger,
            speech, player ?? new HoldPlayer());

        string path = Path.Combine(_host.Dir, "起听书.txt");
        File.WriteAllText(path, bookText ?? BookText, new UTF8Encoding(false));
        await reader.OpenBookAsync(path);
        await reader.SetPagerSpecAsync(spec ?? TestHost.Spec());
        return (reader, tts);
    }

    [Fact]
    public async Task 顶栏喇叭从当前页第一句开始()
    {
        var (reader, tts) = await CreateReadingAsync();
        var page = reader.CurrentPage!;

        await reader.ToggleTtsCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => tts.Texts.Count > 0);

        Assert.Equal(page.GlobalOffset, reader.LastSpeechStart);
        Assert.Contains(tts.Texts, t => t.StartsWith("第一句"));
        await reader.ToggleTtsCommand.ExecuteAsync(null);   // 停止
    }

    [Fact]
    public async Task 选中处开口时从选中的句子读起()
    {
        var (reader, tts) = await CreateReadingAsync();
        var page = reader.CurrentPage!;
        int index = page.Slice.Text.IndexOf(SecondSentence, StringComparison.Ordinal);
        Assert.True(index > 0);

        await reader.StartSpeechFromAsync(page.GlobalOffset + index);
        await WaitUntilAsync(() => tts.Texts.Count > 0);

        Assert.Equal(page.GlobalOffset + index, reader.LastSpeechStart);
        // 预取会先合成下一句，所以只看「有没有」：选中的句子被合成过，页首那句没有
        Assert.Contains(tts.Texts, t => t.StartsWith("第二句"));
        Assert.DoesNotContain(tts.Texts, t => t.StartsWith("第一句"));
        await reader.ToggleTtsCommand.ExecuteAsync(null);   // 停止
    }

    [Fact]
    public async Task 从选中处读完后再点顶栏仍从页首开始()
    {
        var (reader, tts) = await CreateReadingAsync();
        var page = reader.CurrentPage!;
        int index = page.Slice.Text.IndexOf(SecondSentence, StringComparison.Ordinal);

        await reader.StartSpeechFromAsync(page.GlobalOffset + index);
        await WaitUntilAsync(() => tts.Texts.Count > 0);
        await reader.ToggleTtsCommand.ExecuteAsync(null);   // 停止

        tts.Texts.Clear();
        await reader.ToggleTtsCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => tts.Texts.Count > 0);

        Assert.Equal(page.GlobalOffset, reader.LastSpeechStart);
        Assert.Contains(tts.Texts, t => t.StartsWith("第一句"));
        await reader.ToggleTtsCommand.ExecuteAsync(null);   // 停止
    }

    [Fact]
    public async Task 前一段位置未知时仍从选中的句子读起()
    {
        var (reader, tts) = await CreateReadingAsync(new LaggingAnalysis());
        var page = reader.CurrentPage!;
        int index = page.Slice.Text.IndexOf(SecondSentence, StringComparison.Ordinal);
        Assert.True(index > 0);

        await reader.StartSpeechFromAsync(page.GlobalOffset + index);
        await WaitUntilAsync(() => tts.Texts.Count > 0);

        // 起点必须是选中的第二句；第一句位置未知，不能被当成「就是这里」
        Assert.Contains(tts.Texts, t => t.StartsWith("第二句"));
        Assert.DoesNotContain(tts.Texts, t => t.StartsWith("第一句"));
        await reader.ToggleTtsCommand.ExecuteAsync(null);   // 停止
    }

    [Fact]
    public async Task 位置未知时点顶栏仍从页首第一句开始()
    {
        var (reader, tts) = await CreateReadingAsync(new LaggingAnalysis());
        var page = reader.CurrentPage!;

        await reader.ToggleTtsCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => tts.Texts.Count > 0);

        // 起点在第一个已知段之前（页首）：宁可重读，也不能把开头跳掉
        Assert.Equal(page.GlobalOffset, reader.LastSpeechStart);
        Assert.Contains(tts.Texts, t => t.StartsWith("第一句"));
        await reader.ToggleTtsCommand.ExecuteAsync(null);   // 停止
    }

    [Fact]
    public async Task 朗读中翻页后点顶栏从翻到的页开始读()
    {
        var (reader, tts) = await CreateReadingAsync(bookText: LongBook, spec: TestHost.Spec(height: 260));
        var page0 = reader.CurrentPage!;

        // 先从页首读起，并在播放中停住
        await reader.ToggleTtsCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => tts.Texts.Count > 0);

        // 翻页：用户想看后面的内容，朗读仍在继续
        await reader.NextPageCommand.ExecuteAsync(null);
        var page1 = reader.CurrentPage!;
        Assert.True(page1.GlobalOffset > page0.GlobalOffset, "样书需要至少两页");

        // 顶栏第一次点是停止，第二次点才是「从这里读」
        await reader.ToggleTtsCommand.ExecuteAsync(null);
        tts.Texts.Clear();
        await reader.ToggleTtsCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => tts.Texts.Count > 0);

        Assert.Equal(page1.GlobalOffset, reader.LastSpeechStart);
        await reader.ToggleTtsCommand.ExecuteAsync(null);   // 停止
    }

    [Fact]
    public async Task 朗读推进中翻页不会被拽回()
    {
        var (reader, _) = await CreateReadingAsync(bookText: LongBook, spec: TestHost.Spec(height: 260),
            player: new PacedPlayer(150));
        var page0 = reader.CurrentPage!;

        await reader.ToggleTtsCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => reader.IsTtsActive);

        // 用户往后翻一页：朗读还在前面那一句上（下一句一开口就把页面拽回去，是 12-14 的现象）
        await reader.NextPageCommand.ExecuteAsync(null);
        var flipped = reader.CurrentPage!;
        Assert.True(flipped.GlobalOffset > page0.GlobalOffset, "样书需要至少两页");

        await Task.Delay(400);   // 等过至少一次「换句」

        Assert.Equal(flipped.GlobalOffset, reader.CurrentPage!.GlobalOffset);
        await reader.ToggleTtsCommand.ExecuteAsync(null);   // 停止
    }

    [Theory]
    [InlineData(100, 200, false)]   // 本句就在当前页里
    [InlineData(50, 200, false)]    // 本句在当前页之前（用户往回翻了）：不往回拽
    [InlineData(199, 200, false)]   // 本句还没越过页末
    [InlineData(200, 200, true)]    // 正好越过页末：跟着翻
    [InlineData(260, 200, true)]    // 已经越过页末：跟着翻
    public void 朗读跟随只向后推进不往回拽(long lineGlobal, long pageEnd, bool expected)
        => Assert.Equal(expected, ReaderViewModel.ShouldFollowLine(lineGlobal, pageEnd));

    [Theory]
    [InlineData(0)]        // 起点在页首：原样
    [InlineData(-5)]       // 起点在页外（上一页）：原样
    [InlineData(4)]        // 起点在页内：裁掉前面
    [InlineData(999)]      // 起点在页外（下一页）：空
    public void 按全局起点裁掉页内前半段(long start)
    {
        const string text = "零一二三四五六七八九";

        string trimmed = ReaderViewModel.TrimToStart(text, 0, start);

        Assert.Equal(text[Math.Clamp((int)start, 0, text.Length)..], trimmed);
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
