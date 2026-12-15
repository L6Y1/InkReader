using System.Text;

namespace InkReader.Speech.Tests;

/// <summary>
/// 验收标准 10：用假平台实现跑通「分析 → 断句 → 分配音色 → 合成 → 播放队列」，
/// 调用方只接触 <see cref="ITtsProvider"/> / <see cref="ITextAnalysisProvider"/>。
/// </summary>
public class SpeechPipelineTests : IDisposable
{
    private const string Chapter =
        "江面上的雾是半夜起的。\n" +
        "「你当真以为，那封信是我写的？」林晚问。\n" +
        "「我不知道你在说什么。」沈知白答。\n" +
        "雾更浓了，船灯只剩一团昏黄。";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "inkreader-pipeline-" + Guid.NewGuid().ToString("N"));

    private sealed class FakeTts : ITtsProvider
    {
        public List<SynthesisRequest> Requests { get; } = [];

        public string Id => "fake-tts";

        public string DisplayName => "假语音平台";

        public int MaxTextLength => 150;

        public VoiceCatalog Catalog { get; } = new(
            "fake-tts", "假语音平台",
            [
                new VoiceInfo("narrator", "旁白音", VoiceGender.Unspecified, "旁白"),
                new VoiceInfo("male", "男声", VoiceGender.Male, "男"),
                new VoiceInfo("female", "女声", VoiceGender.Female, "女"),
                new VoiceInfo("female2", "女声二", VoiceGender.Female, "女"),
            ],
            narratorVoiceId: "narrator",
            maleVoiceId: "male",
            femaleVoiceId: "female");

        public Task<SynthesizedAudio> SynthesizeAsync(SynthesisRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(new SynthesizedAudio(Encoding.UTF8.GetBytes(request.Text), "audio/mpeg"));
        }
    }

    private sealed class FakeAnalysis(Exception? failure = null) : ITextAnalysisProvider
    {
        public int Calls { get; private set; }

        public string Id => "fake-analysis:model";

        public string DisplayName => "假分析服务";

        public Task<SpeechScript> AnalyzeAsync(AnalysisRequest request, CancellationToken ct = default)
        {
            Calls++;
            if (failure is not null) throw failure;
            return Task.FromResult(new SpeechScript(
                [
                    new SpeechRole("林晚", RoleGender.Female, AgeGroup.Young),
                    new SpeechRole("沈知白", RoleGender.Male, AgeGroup.Young),
                ],
                [
                    new SpeechSegment(SpeechScript.NarratorSpeaker, "江面上的雾是半夜起的。", 0),
                    new SpeechSegment("林晚", "你当真以为，那封信是我写的？", 13),
                    new SpeechSegment("沈知白", "我不知道你在说什么。", 30),
                    new SpeechSegment(SpeechScript.NarratorSpeaker, "雾更浓了，船灯只剩一团昏黄。", 43),
                ]));
        }
    }

    [Fact]
    public async Task 全流程跑通且第二次朗读全部命中缓存()
    {
        var tts = new FakeTts();
        var analysis = new FakeAnalysis();
        var cache = new FileSpeechCache(_root);
        var services = new SpeechServices(tts, analysis, cache);
        var mapping = new Dictionary<string, string> { ["林晚"] = "female2" };

        var script = await services.GetScriptAsync(Chapter, []);
        var lines = services.CreateBuilder().Build(script, mapping);

        Assert.Equal(4, lines.Count);
        Assert.Equal(3, lines.Select(l => l.VoiceId).Distinct().Count());
        Assert.Equal("female2", lines.Single(l => l.Speaker == "林晚").VoiceId);
        Assert.Equal("male", lines.Single(l => l.Speaker == "沈知白").VoiceId);
        Assert.Equal("narrator", lines.First().VoiceId);

        foreach (var line in lines)
        {
            var audio = await services.GetAudioAsync(line.Text, line.VoiceId, 0);
            Assert.Equal(line.Text, Encoding.UTF8.GetString(audio.Data));
        }
        Assert.All(tts.Requests, r => Assert.True(r.Text.Length <= tts.MaxTextLength));

        int ttsCalls = tts.Requests.Count;
        int analysisCalls = analysis.Calls;

        // 第二次朗读：新的服务实例、同一个缓存目录 → 不再调用任何平台
        var again = new SpeechServices(tts, analysis, cache);
        var script2 = await again.GetScriptAsync(Chapter, []);
        var lines2 = again.CreateBuilder().Build(script2, mapping);
        foreach (var line in lines2)
            await again.GetAudioAsync(line.Text, line.VoiceId, 0);

        Assert.Equal(analysisCalls, analysis.Calls);
        Assert.Equal(ttsCalls, tts.Requests.Count);
        Assert.Equal(lines.Select(l => l.Text), lines2.Select(l => l.Text));
    }

    [Fact]
    public async Task 语速不同不复用音频缓存()
    {
        var tts = new FakeTts();
        var services = new SpeechServices(tts, new FakeAnalysis(), new FileSpeechCache(_root));

        await services.GetAudioAsync("你好。", "narrator", 0);
        await services.GetAudioAsync("你好。", "narrator", 3);

        Assert.Equal(2, tts.Requests.Count);
    }

    [Fact]
    public async Task 未配置分析服务时整章按旁白朗读()
    {
        var services = new SpeechServices(new FakeTts(), null, new FileSpeechCache(_root));

        var script = await services.GetScriptAsync(Chapter, []);

        Assert.Equal(SpeechScript.NarratorSpeaker, Assert.Single(script.Segments).Speaker);
        Assert.Equal(Chapter, script.Segments[0].Text);
    }

    [Fact]
    public async Task 分析服务异常时降级为旁白而不是让朗读停摆()
    {
        var services = new SpeechServices(new FakeTts(), new FakeAnalysis(new InvalidOperationException("模型超时")),
            new FileSpeechCache(_root));

        var script = await services.GetScriptAsync(Chapter, []);

        Assert.Equal(SpeechScript.NarratorSpeaker, Assert.Single(script.Segments).Speaker);
    }

    [Fact]
    public async Task 分析服务的认证错误向上抛不降级()
    {
        var services = new SpeechServices(new FakeTts(),
            new FakeAnalysis(new SpeechException(SpeechErrorKind.Auth, "密钥无效")),
            new FileSpeechCache(_root));

        var ex = await Assert.ThrowsAsync<SpeechException>(() => services.GetScriptAsync(Chapter, []));

        Assert.Equal(SpeechErrorKind.Auth, ex.Kind);
    }

    [Fact]
    public async Task 分析结果没区分角色而降级时不把旁白结果写进缓存()
    {
        var analysis = new FakeAnalysis(new SpeechException(SpeechErrorKind.Analysis, "没有区分出角色与旁白"));
        var services = new SpeechServices(new FakeTts(), analysis, new FileSpeechCache(_root));

        var first = await services.GetScriptAsync(Chapter, []);
        var second = await services.GetScriptAsync(Chapter, []);

        Assert.Equal(SpeechScript.NarratorSpeaker, Assert.Single(first.Segments).Speaker);
        Assert.Equal(2, analysis.Calls);   // 第二次仍重新请求分析，没有命中坏缓存
        Assert.Equal(SpeechScript.NarratorSpeaker, Assert.Single(second.Segments).Speaker);
    }

    [Fact]
    public async Task 空章节返回空脚本不报错()
    {
        var services = new SpeechServices(new FakeTts(), new FakeAnalysis(), new FileSpeechCache(_root));

        var script = await services.GetScriptAsync("   ", []);

        Assert.Empty(script.Segments);
        Assert.Empty(services.CreateBuilder().Build(script));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }
}
