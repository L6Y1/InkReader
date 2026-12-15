using System.Text;
using System.Text.Json;
using InkReader.Speech.Analysis;
using InkReader.Speech.Tencent;

namespace InkReader.Speech.Tests;

/// <summary>
/// 对白情感分析与合成参数：解析、切片继承、请求体、缓存键与腾讯云不支持情感的降级。
/// </summary>
public class SpeechEmotionTests
{
    private const string Chapter = "雾起了。\n你竟然骗我！\n我不知道。";

    private sealed class MemoryCache : ISpeechCache
    {
        public Dictionary<string, byte[]> Audio { get; } = [];

        public Dictionary<string, string> Analysis { get; } = [];

        public Task<byte[]?> GetAudioAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Audio.TryGetValue(key, out var data) ? data : null);

        public Task PutAudioAsync(string key, byte[] data, CancellationToken ct = default)
        {
            Audio[key] = data;
            return Task.CompletedTask;
        }

        public Task<string?> GetAnalysisAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Analysis.TryGetValue(key, out var json) ? json : null);

        public Task PutAnalysisAsync(string key, string json, CancellationToken ct = default)
        {
            Analysis[key] = json;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken ct = default)
        {
            Audio.Clear();
            Analysis.Clear();
            return Task.CompletedTask;
        }

        public long GetSizeBytes() => 0;
    }

    private sealed class FakeTts : ITtsProvider
    {
        public List<SynthesisRequest> Requests { get; } = [];

        public string Id => "fake-tts";

        public string DisplayName => "假平台";

        public int MaxTextLength => 150;

        public VoiceCatalog Catalog { get; } = new(
            "fake-tts", "假平台",
            [new VoiceInfo("narrator", "旁白音", VoiceGender.Unspecified, "旁白")],
            narratorVoiceId: "narrator", maleVoiceId: "narrator", femaleVoiceId: "narrator");

        public Task<SynthesizedAudio> SynthesizeAsync(SynthesisRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(new SynthesizedAudio(Encoding.UTF8.GetBytes(request.Text), "audio/mpeg"));
        }
    }

    private sealed class FakeAnalysis(SpeechScript script, string id = "fake-analysis:v5") : ITextAnalysisProvider
    {
        public int Calls { get; private set; }

        public string Id { get; } = id;

        public string DisplayName => "假分析";

        public Task<SpeechScript> AnalyzeAsync(AnalysisRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(script);
        }
    }

    private static OpenAiCompatibleAnalysisProvider Provider(StubHandler handler)
        => new(new OpenAiCompatibleOptions("https://example.com/v1/", "sk-test", "test-model"),
            new HttpClient(handler));

    private static TencentTtsProvider Tencent(StubHandler handler)
        => new(new TencentTtsOptions("AKIDTEST", "secret"), new HttpClient(handler));

    private static HttpResponseMessage AudioOk()
        => StubHandler.Json("""{"Response":{"Audio":"AQID","SessionId":"s","RequestId":"r"}}""");

    private static SpeechScript ScriptWithDialogueEmotion() => new(
        [
            new SpeechRole("林晚", RoleGender.Female, AgeGroup.Young),
            new SpeechRole("沈知白", RoleGender.Male, AgeGroup.Young),
        ],
        [
            new SpeechSegment(SpeechScript.NarratorSpeaker, "雾起了。", 0),
            new SpeechSegment("林晚", "你竟然骗我！", 4, SpeechEmotion.Angry, 150),
            new SpeechSegment("沈知白", "我不知道。", 11, SpeechEmotion.Sad, 60),
        ]);

    [Theory]
    [InlineData("高兴", SpeechEmotion.Happy)]
    [InlineData("开心", SpeechEmotion.Happy)]
    [InlineData("happy", SpeechEmotion.Happy)]
    [InlineData("悲伤", SpeechEmotion.Sad)]
    [InlineData("生气", SpeechEmotion.Angry)]
    [InlineData("愤怒", SpeechEmotion.Angry)]
    [InlineData("恐惧", SpeechEmotion.Fear)]
    [InlineData("厌恶", SpeechEmotion.Disgusted)]
    [InlineData("惊讶", SpeechEmotion.Surprised)]
    [InlineData("震惊", SpeechEmotion.Surprised)]
    [InlineData("平静", SpeechEmotion.Peaceful)]
    [InlineData("兴奋", SpeechEmotion.Excited)]
    [InlineData("撒娇", SpeechEmotion.Coquettish)]
    [InlineData("傲娇", SpeechEmotion.Tsundere)]
    [InlineData("中性", SpeechEmotion.Neutral)]
    [InlineData("neutral", SpeechEmotion.Neutral)]
    [InlineData("困惑", SpeechEmotion.Unspecified)]
    [InlineData("", SpeechEmotion.Unspecified)]
    [InlineData(null, SpeechEmotion.Unspecified)]
    public void 情感类别解析支持中文标签与云端别名(string? text, SpeechEmotion expected)
        => Assert.Equal(expected, Emotions.Parse(text));

    [Theory]
    [InlineData("轻", 60)]
    [InlineData("中", 100)]
    [InlineData("强", 150)]
    [InlineData("120", 120)]
    [InlineData("999", 200)]
    [InlineData("1", 50)]
    [InlineData(null, 100)]
    [InlineData("爆表", 100)]
    public void 强度档位映射到云端区间(string? text, int expected)
        => Assert.Equal(expected, Emotions.ParseIntensity(text));

    [Fact]
    public void 旁白与中性都视为不带情感参数()
    {
        Assert.False(Emotions.IsExpressive(SpeechEmotion.Unspecified));
        Assert.False(Emotions.IsExpressive(SpeechEmotion.Neutral));
        Assert.True(Emotions.IsExpressive(SpeechEmotion.Angry));
        Assert.Null(TencentTtsProvider.TencentEmotionCategory(SpeechEmotion.Neutral));
        Assert.Null(TencentTtsProvider.TencentEmotionCategory(SpeechEmotion.Unspecified));
        Assert.Equal("amaze", TencentTtsProvider.TencentEmotionCategory(SpeechEmotion.Surprised));
        Assert.Equal("sajiao", TencentTtsProvider.TencentEmotionCategory(SpeechEmotion.Coquettish));
        Assert.Equal("aojiao", TencentTtsProvider.TencentEmotionCategory(SpeechEmotion.Tsundere));
    }

    [Fact]
    public void 旁白强制丢弃模型误标的情感()
    {
        Assert.Equal((SpeechEmotion.Unspecified, 100),
            OpenAiCompatibleAnalysisProvider.NormalizeEmotion(SpeechScript.NarratorSpeaker, "生气", "强"));
        Assert.Equal((SpeechEmotion.Angry, 150),
            OpenAiCompatibleAnalysisProvider.NormalizeEmotion("林晚", "生气", "强"));
        Assert.Equal((SpeechEmotion.Unspecified, 100),
            OpenAiCompatibleAnalysisProvider.NormalizeEmotion("林晚", "困惑", "超强"));
        Assert.Equal((SpeechEmotion.Neutral, 100),
            OpenAiCompatibleAnalysisProvider.NormalizeEmotion("林晚", "中性", "强"));
    }

    [Fact]
    public async Task 分析结果给对白保留情感旁白强制未标注且提示词要求情感()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json("""
            {"choices":[{"message":{"content":"{\"roles\":[{\"name\":\"林晚\",\"gender\":\"女\",\"age\":\"青年\"},{\"name\":\"沈知白\",\"gender\":\"男\",\"age\":\"青年\"}],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"雾起了。\",\"emotion\":\"高兴\",\"intensity\":\"强\"},{\"speaker\":\"林晚\",\"text\":\"你竟然骗我！\",\"emotion\":\"生气\",\"intensity\":\"强\"},{\"speaker\":\"沈知白\",\"text\":\"我不知道。\",\"emotion\":\"中性\"}]}"}}]}
            """));

        var provider = Provider(handler);
        var script = await provider.AnalyzeAsync(new AnalysisRequest(Chapter, []));

        Assert.StartsWith("openai-compatible:v5:", provider.Id);
        Assert.Equal(SpeechEmotion.Unspecified, script.Segments[0].Emotion);
        Assert.Equal(100, script.Segments[0].EmotionIntensity);
        Assert.Equal(SpeechEmotion.Angry, script.Segments[1].Emotion);
        Assert.Equal(150, script.Segments[1].EmotionIntensity);
        Assert.Equal(SpeechEmotion.Neutral, script.Segments[2].Emotion);
        Assert.Equal(100, script.Segments[2].EmotionIntensity);

        var request = Assert.Single(handler.Requests);
        Assert.Contains("emotion", request.Body);
        Assert.Contains("intensity", request.Body);
        Assert.Contains("\\u60C5\\u611F", request.Body);   // 提示词里的「情感」
    }

    [Fact]
    public void 切句后每句继承所属段情感且旁白始终不带()
    {
        var builder = new SpeechScriptBuilder(new FakeTts().Catalog, maxTextLength: 8);
        var script = new SpeechScript(
            [new SpeechRole("林晚", RoleGender.Female), new SpeechRole("沈知白", RoleGender.Male)],
            [
                new SpeechSegment(SpeechScript.NarratorSpeaker, "雾起了。", 0),
                new SpeechSegment("林晚", "你竟然骗我！你明明答应过我！", 4, SpeechEmotion.Angry, 150),
                new SpeechSegment("沈知白", "我不知道。", 16, SpeechEmotion.Sad, 60),
            ]);
        var lines = builder.Build(script, new Dictionary<string, string>
        {
            [SpeechScript.NarratorSpeaker] = "narrator",
            ["林晚"] = "narrator",
            ["沈知白"] = "narrator",
        });

        // 切句器把对白切成多句时，每句仍带同一情感；旁白没有情感
        Assert.Equal(4, lines.Count);
        Assert.Equal("你竟然骗我！", lines[1].Text);
        Assert.Equal("你明明答应过我！", lines[2].Text);
        Assert.All(lines.Where(l => l.Speaker == "林晚"),
            l => Assert.Equal((SpeechEmotion.Angry, 150), (l.Emotion, l.EmotionIntensity)));
        Assert.All(lines.Where(l => l.Speaker == "沈知白"),
            l => Assert.Equal((SpeechEmotion.Sad, 60), (l.Emotion, l.EmotionIntensity)));
        Assert.All(lines.Where(l => l.Speaker == SpeechScript.NarratorSpeaker),
            l => Assert.Equal((SpeechEmotion.Unspecified, 100), (l.Emotion, l.EmotionIntensity)));
    }

    [Fact]
    public async Task 整链路从分析到合成请求携带对白情感()
    {
        var tts = new FakeTts();
        var services = new SpeechServices(tts, new FakeAnalysis(ScriptWithDialogueEmotion()), new MemoryCache());
        string chapter = "雾起了。\n你竟然骗我！\n我不知道。";

        var script = await services.GetScriptAsync(chapter, []);
        var lines = services.CreateBuilder().Build(script, new Dictionary<string, string>
        {
            ["林晚"] = "narrator",
            ["沈知白"] = "narrator",
        });
        foreach (var line in lines)
            await services.GetAudioAsync(line.Text, line.VoiceId, 0, line.Emotion, line.EmotionIntensity);

        var narrator = tts.Requests.Single(r => r.Text == "雾起了。");
        Assert.Equal(SpeechEmotion.Unspecified, narrator.Emotion);
        var lin = tts.Requests.Single(r => r.Text == "你竟然骗我！");
        Assert.Equal((SpeechEmotion.Angry, 150), (lin.Emotion, lin.EmotionIntensity));
        var shen = tts.Requests.Single(r => r.Text == "我不知道。");
        Assert.Equal((SpeechEmotion.Sad, 60), (shen.Emotion, shen.EmotionIntensity));
    }

    [Fact]
    public async Task 合成缓存键区分情感与强度中性沿用旧键()
    {
        var tts = new FakeTts();
        var cache = new MemoryCache();
        var services = new SpeechServices(tts, null, cache);

        await services.GetAudioAsync("你好。", "narrator", 0);
        await services.GetAudioAsync("你好。", "narrator", 0, SpeechEmotion.Neutral);
        Assert.Single(tts.Requests);
        Assert.Contains("audio|fake-tts|narrator|0|你好。", cache.Audio.Keys);

        await services.GetAudioAsync("你好。", "narrator", 0, SpeechEmotion.Angry, 150);
        await services.GetAudioAsync("你好。", "narrator", 0, SpeechEmotion.Angry, 150);
        await services.GetAudioAsync("你好。", "narrator", 0, SpeechEmotion.Angry, 60);
        await services.GetAudioAsync("你好。", "narrator", 0, SpeechEmotion.Happy, 150);

        Assert.Equal(4, tts.Requests.Count);
        Assert.Equal((SpeechEmotion.Angry, 150),
            (tts.Requests[1].Emotion, tts.Requests[1].EmotionIntensity));
        Assert.Equal((SpeechEmotion.Angry, 60),
            (tts.Requests[2].Emotion, tts.Requests[2].EmotionIntensity));
        Assert.Equal((SpeechEmotion.Happy, 150),
            (tts.Requests[3].Emotion, tts.Requests[3].EmotionIntensity));
        Assert.Equal(4, cache.Audio.Count);
    }

    [Fact]
    public async Task 分析缓存往返保留情感且分析版本升级后重新分析()
    {
        var cache = new MemoryCache();
        var first = new FakeAnalysis(ScriptWithDialogueEmotion(), "openai-compatible:v5:test-model");
        var services = new SpeechServices(new FakeTts(), first, cache);

        var script1 = await services.GetScriptAsync(Chapter, []);
        Assert.Equal(1, first.Calls);
        Assert.Equal(SpeechEmotion.Angry, script1.Segments[1].Emotion);
        Assert.Equal(150, script1.Segments[1].EmotionIntensity);

        // 第二次（新服务实例、同一个缓存）：分析命中缓存，情感字段读回一致
        var second = new FakeAnalysis(ScriptWithDialogueEmotion(), "openai-compatible:v5:test-model");
        var services2 = new SpeechServices(new FakeTts(), second, cache);
        var script2 = await services2.GetScriptAsync(Chapter, []);

        Assert.Equal(0, second.Calls);
        Assert.Equal(SpeechEmotion.Angry, script2.Segments[1].Emotion);
        Assert.Equal(150, script2.Segments[1].EmotionIntensity);
        Assert.Equal(SpeechEmotion.Sad, script2.Segments[2].Emotion);
        Assert.Equal(60, script2.Segments[2].EmotionIntensity);
        Assert.Equal(SpeechEmotion.Unspecified, script2.Segments[0].Emotion);

        // 分析版本升级（v5 → v6）：缓存键变化，重新分析一次
        var upgraded = new FakeAnalysis(ScriptWithDialogueEmotion(), "openai-compatible:v6:test-model");
        var services3 = new SpeechServices(new FakeTts(), upgraded, cache);
        await services3.GetScriptAsync(Chapter, []);
        Assert.Equal(1, upgraded.Calls);
    }

    [Fact]
    public async Task 旧缓存格式没有情感字段时按未标注读回()
    {
        var cache = new MemoryCache();
        var services = new SpeechServices(new FakeTts(),
            new FakeAnalysis(ScriptWithDialogueEmotion(), "openai-compatible:v5:test-model"), cache);

        // 模拟同版本下早先写入、没有 Emotion 字段的分析缓存
        const string key = "analysis|openai-compatible:v5:test-model|" + Chapter;
        cache.Analysis[key] = """
            {"Roles":[{"Name":"林晚","Gender":2,"AgeGroup":"青年"}],"Segments":[{"Speaker":"旁白","Text":"雾起了。","ChapterOffset":0},{"Speaker":"林晚","Text":"你竟然骗我！","ChapterOffset":4}]}
            """;

        var script = await services.GetScriptAsync(Chapter, []);

        Assert.Equal(2, script.Segments.Count);
        Assert.All(script.Segments, s =>
        {
            Assert.Equal(SpeechEmotion.Unspecified, s.Emotion);
            Assert.Equal(100, s.EmotionIntensity);
        });
    }

    [Fact]
    public async Task 对白情感提交EmotionCategory与EmotionIntensity旁白与中性不传()
    {
        var handler = new StubHandler((_, _) => AudioOk());
        var provider = Tencent(handler);

        await provider.SynthesizeAsync(new SynthesisRequest("你竟然骗我！", "402002", 0, SpeechEmotion.Angry, 150));
        await provider.SynthesizeAsync(new SynthesisRequest("雾起了。", "402002", 0, SpeechEmotion.Neutral, 150));
        await provider.SynthesizeAsync(new SynthesisRequest("我不知道。", "402002"));

        Assert.Equal(3, handler.Requests.Count);
        using (var doc = JsonDocument.Parse(handler.Requests[0].Body))
        {
            var root = doc.RootElement;
            Assert.Equal("angry", root.GetProperty("EmotionCategory").GetString());
            Assert.Equal(150, root.GetProperty("EmotionIntensity").GetInt32());
            Assert.Equal(402002, root.GetProperty("VoiceType").GetInt32());
            Assert.Equal("mp3", root.GetProperty("Codec").GetString());
        }
        using (var doc = JsonDocument.Parse(handler.Requests[1].Body))
        {
            Assert.False(doc.RootElement.TryGetProperty("EmotionCategory", out _));
            Assert.False(doc.RootElement.TryGetProperty("EmotionIntensity", out _));
        }
        using (var doc = JsonDocument.Parse(handler.Requests[2].Body))
        {
            Assert.False(doc.RootElement.TryGetProperty("EmotionCategory", out _));
            Assert.False(doc.RootElement.TryGetProperty("EmotionIntensity", out _));
        }
    }

    [Fact]
    public async Task 情感强度越界时夹到云端区间()
    {
        var handler = new StubHandler((_, _) => AudioOk());
        var provider = Tencent(handler);

        await provider.SynthesizeAsync(new SynthesisRequest("你竟然骗我！", "402002", 0, SpeechEmotion.Happy, 999));
        await provider.SynthesizeAsync(new SynthesisRequest("你竟然骗我！", "402002", 0, SpeechEmotion.Happy, 1));

        int IntensityOf(int index)
        {
            using var doc = JsonDocument.Parse(handler.Requests[index].Body);
            return doc.RootElement.GetProperty("EmotionIntensity").GetInt32();
        }
        Assert.Equal(200, IntensityOf(0));
        Assert.Equal(50, IntensityOf(1));
    }

    [Fact]
    public async Task 情感参数被平台拒绝时去掉情感重试一次并记住该音色()
    {
        var handler = new StubHandler((_, body) =>
            body.Contains("EmotionCategory", StringComparison.Ordinal)
                ? StubHandler.Json("""{"Response":{"Error":{"Code":"InvalidParameterValue.EmotionCategory","Message":"voice does not support emotion"},"RequestId":"r"}}""")
                : AudioOk());
        var provider = Tencent(handler);

        var audio = await provider.SynthesizeAsync(
            new SynthesisRequest("你竟然骗我！", "402002", 0, SpeechEmotion.Angry, 150));

        Assert.Equal([1, 2, 3], audio.Data);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("EmotionCategory", handler.Requests[0].Body);
        using (var doc = JsonDocument.Parse(handler.Requests[1].Body))
        {
            Assert.False(doc.RootElement.TryGetProperty("EmotionCategory", out _));
            Assert.False(doc.RootElement.TryGetProperty("EmotionIntensity", out _));
            Assert.Equal("你竟然骗我！", doc.RootElement.GetProperty("Text").GetString());
        }

        // 同一音色记住了不支持：下一次直接不带情感，不再浪费一次失败请求
        await provider.SynthesizeAsync(new SynthesisRequest("你竟然骗我！", "402002", 0, SpeechEmotion.Angry, 150));
        Assert.Equal(3, handler.Requests.Count);
        Assert.DoesNotContain("EmotionCategory", handler.Requests[2].Body);

        // 其他音色仍先尝试带情感
        await provider.SynthesizeAsync(new SynthesisRequest("你竟然骗我！", "502001", 0, SpeechEmotion.Sad, 100));
        Assert.Equal(5, handler.Requests.Count);
        Assert.Contains("EmotionCategory", handler.Requests[3].Body);
        Assert.DoesNotContain("EmotionCategory", handler.Requests[4].Body);
    }
}
