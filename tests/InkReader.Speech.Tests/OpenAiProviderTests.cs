using System.Net;
using InkReader.Speech.Analysis;

namespace InkReader.Speech.Tests;

public class OpenAiProviderTests
{
    private const string Chapter = "江面上的雾是半夜起的。\n「你当真以为，那封信是我写的？」林晚说。\n「我不知道你在说什么。」沈知白答。";

    private static OpenAiCompatibleAnalysisProvider Provider(StubHandler handler)
        => new(new OpenAiCompatibleOptions("https://example.com/v1/", "sk-test", "test-model"),
            new HttpClient(handler));

    [Fact]
    public void 去掉围栏并截取第一个对象()
    {
        string json = OpenAiCompatibleAnalysisProvider.ExtractJson("好的：\n```json\n{\"a\":1}\n```\n以上。");
        Assert.Equal("{\"a\":1}", json);
    }

    [Fact]
    public async Task 解析角色表与分段并回填原文偏移()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json("""
            {"choices":[{"message":{"content":"```json\n{\"roles\":[{\"name\":\"林晚\",\"gender\":\"女\",\"age\":\"青年\"},{\"name\":\"沈知白\",\"gender\":\"男\",\"age\":\"青年\"}],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"江面上的雾是半夜起的。\"},{\"speaker\":\"林晚\",\"text\":\"你当真以为，那封信是我写的？\"},{\"speaker\":\"沈知白\",\"text\":\"我不知道你在说什么。\"}]}\n```"}}]}
            """));

        var script = await Provider(handler).AnalyzeAsync(new AnalysisRequest(Chapter, []));

        Assert.Equal(2, script.Roles.Count);
        Assert.Equal(RoleGender.Female, script.Roles.Single(r => r.Name == "林晚").Gender);
        Assert.Equal(RoleGender.Male, script.Roles.Single(r => r.Name == "沈知白").Gender);
        Assert.Equal(3, script.Segments.Count);

        foreach (var segment in script.Segments)
        {
            Assert.True(segment.ChapterOffset >= 0, $"{segment.Speaker} 没有定位到原文");
            Assert.Equal(segment.Text, Chapter.Substring(segment.ChapterOffset, segment.Text.Length));
        }
    }

    [Fact]
    public async Task 模型吃掉缩进与空行时仍能定位到原文()
    {
        // 原文有全角缩进与空行；模型返回的段把缩进和空行都压掉了，逐字比较必然失败
        const string text = "第一章 雾起\n\n　　江面上的雾是半夜起的。\n\n　　他抬头看了看天色。\n";
        var handler = new StubHandler((_, _) => StubHandler.Json("""
            {"choices":[{"message":{"content":"{\"roles\":[],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"第一章 雾起 江面上的雾是半夜起的。\"},{\"speaker\":\"旁白\",\"text\":\"他抬头看了看天色。\"}]}"}}]}
            """));

        var script = await Provider(handler).AnalyzeAsync(new AnalysisRequest(text, []));

        Assert.Equal(2, script.Segments.Count);
        Assert.Equal(0, script.Segments[0].ChapterOffset);
        // 定位到「他」这个字，而不是「　　」或空行上
        Assert.Equal(text.IndexOf("他抬头", StringComparison.Ordinal), script.Segments[1].ChapterOffset);
    }

    [Fact]
    public async Task 模型改写段尾时用段首定位()
    {
        const string text = "江面上的雾是半夜起的。\n\n他抬头看了看天色。天已经大亮了。";
        var handler = new StubHandler((_, _) => StubHandler.Json("""
            {"choices":[{"message":{"content":"{\"roles\":[],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"江面上的雾是半夜起的。\"},{\"speaker\":\"旁白\",\"text\":\"他抬头看了看天色。天色已经亮透了。\"}]}"}}]}
            """));

        var script = await Provider(handler).AnalyzeAsync(new AnalysisRequest(text, []));

        Assert.Equal(text.IndexOf("他抬头", StringComparison.Ordinal), script.Segments[1].ChapterOffset);
    }

    [Fact]
    public async Task 请求带上模型与系统提示()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(
            """{"choices":[{"message":{"content":"{\"roles\":[],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"你好。\"}]}"}}]}"""));

        await Provider(handler).AnalyzeAsync(new AnalysisRequest("你好。", ["林晚"]));

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://example.com/v1/chat/completions", request.Url);
        Assert.Equal("Bearer sk-test", request.Headers["Authorization"]);
        Assert.Contains("\"model\":\"test-model\"", request.Body);
        Assert.Contains("\"role\":\"system\"", request.Body);
        Assert.Contains("\"role\":\"user\"", request.Body);
        Assert.Contains("\\u6797\\u665A", request.Body);   // 「林晚」被 JSON 转义后仍在请求里
    }

    [Theory]
    [InlineData("叙述")]
    [InlineData("narrator")]
    [InlineData("")]
    public async Task 旁白的各种写法都归一化(string speaker)
    {
        string content = $"{{\"roles\":[],\"segments\":[{{\"speaker\":\"{speaker}\",\"text\":\"你好。\"}}]}}";
        var handler = new StubHandler((_, _) => StubHandler.Json(
            "{\"choices\":[{\"message\":{\"content\":" + System.Text.Json.JsonSerializer.Serialize(content) + "}}]}"));

        var script = await Provider(handler).AnalyzeAsync(new AnalysisRequest("你好。", []));

        Assert.Equal(SpeechScript.NarratorSpeaker, Assert.Single(script.Segments).Speaker);
    }

    [Fact]
    public async Task 密钥无效时抛认证错误且可去设置()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json("{\"error\":\"bad key\"}", HttpStatusCode.Unauthorized));

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            Provider(handler).AnalyzeAsync(new AnalysisRequest("你好。", [])));

        Assert.Equal(SpeechErrorKind.Auth, ex.Kind);
        Assert.True(ex.CanOpenSettings);
    }

    [Fact]
    public async Task 返回不是JSON时抛分析错误交给上层降级()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(
            """{"choices":[{"message":{"content":"抱歉，我无法完成这个任务。"}}]}"""));

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            Provider(handler).AnalyzeAsync(new AnalysisRequest("你好。", [])));

        Assert.Equal(SpeechErrorKind.Analysis, ex.Kind);
    }

    [Fact]
    public async Task 未配置时不发请求()
    {
        var handler = new StubHandler((_, _) => throw new InvalidOperationException("不应发出请求"));
        var provider = new OpenAiCompatibleAnalysisProvider(
            new OpenAiCompatibleOptions("", "", ""), new HttpClient(handler));

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            provider.AnalyzeAsync(new AnalysisRequest("你好。", [])));

        Assert.Equal(SpeechErrorKind.NotConfigured, ex.Kind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task 分段文字在原文找不到时偏移置负一但仍可朗读()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(
            """{"choices":[{"message":{"content":"{\"roles\":[],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"原文里没有这句。\"}]}"}}]}"""));

        var script = await Provider(handler).AnalyzeAsync(new AnalysisRequest("完全不同的正文。", []));

        Assert.Equal(-1, Assert.Single(script.Segments).ChapterOffset);
    }

    [Fact]
    public async Task 模型把对白全标成旁白时重试一次并采用第二次结果()
    {
        int calls = 0;
        var handler = new StubHandler((_, _) => calls++ == 0
            ? StubHandler.Json("""
                {"choices":[{"message":{"content":"{\"roles\":[{\"name\":\"林晚\",\"gender\":\"女\"},{\"name\":\"沈知白\",\"gender\":\"男\"}],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"江面上的雾是半夜起的。\\n「你当真以为，那封信是我写的？」林晚说。\\n「我不知道你在说什么。」沈知白答。\"}]}"}}]}
                """)
            : StubHandler.Json("""
                {"choices":[{"message":{"content":"{\"roles\":[{\"name\":\"林晚\",\"gender\":\"女\"},{\"name\":\"沈知白\",\"gender\":\"男\"}],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"江面上的雾是半夜起的。\"},{\"speaker\":\"林晚\",\"text\":\"你当真以为，那封信是我写的？\"},{\"speaker\":\"沈知白\",\"text\":\"我不知道你在说什么。\"}]}"}}]}
                """));

        var script = await Provider(handler).AnalyzeAsync(new AnalysisRequest(Chapter, []));

        Assert.Equal(2, handler.Requests.Count);
        using var body = System.Text.Json.JsonDocument.Parse(handler.Requests[1].Body);
        string? retryUser = body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString();
        Assert.Contains("上一次输出把所有对白都标成了旁白", retryUser);
        Assert.Equal(2, script.Segments.Count(s => s.Speaker != SpeechScript.NarratorSpeaker));
        Assert.Equal(2, script.Roles.Count);
    }

    [Fact]
    public async Task 连续三次全标成旁白时按分析失败抛出且不返回坏结果()
    {
        string lazy = """
            {"choices":[{"message":{"content":"{\"roles\":[{\"name\":\"林晚\",\"gender\":\"女\"}],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"江面上的雾是半夜起的。\\n「你当真以为，那封信是我写的？」林晚说。\"}]}"}}]}
            """;
        var handler = new StubHandler((_, _) => StubHandler.Json(lazy));

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            Provider(handler).AnalyzeAsync(new AnalysisRequest(Chapter, [])));

        Assert.Equal(SpeechErrorKind.Analysis, ex.Kind);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task 已知角色只保留本章正文里出现过的名字()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json("""
            {"choices":[{"message":{"content":"{\"roles\":[{\"name\":\"林晚\",\"gender\":\"女\"}],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"江面上的雾是半夜起的。\"},{\"speaker\":\"林晚\",\"text\":\"你当真以为，那封信是我写的？\"},{\"speaker\":\"旁白\",\"text\":\"林晚说。\"},{\"speaker\":\"旁白\",\"text\":\"「我不知道你在说什么。」沈知白答。\"}]}"}}]}
            """));

        await Provider(handler).AnalyzeAsync(new AnalysisRequest(Chapter, ["林晚", "周伯", "女子"]));

        var request = Assert.Single(handler.Requests);
        using var body = System.Text.Json.JsonDocument.Parse(request.Body);
        string user = body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
        Assert.Contains("林晚", user);
        Assert.DoesNotContain("周伯", user);
        Assert.DoesNotContain("女子", user);
    }

    [Fact]
    public async Task 返回内容不是JSON时重试且重试不再带已知角色()
    {
        int calls = 0;
        var handler = new StubHandler((_, _) => calls++ == 0
            ? StubHandler.Json("""{"choices":[{"message":{"content":"抱歉，我无法完成这个任务。"}}]}""")
            : StubHandler.Json("""
                {"choices":[{"message":{"content":"{\"roles\":[{\"name\":\"林晚\",\"gender\":\"女\"}],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"江面上的雾是半夜起的。\"},{\"speaker\":\"林晚\",\"text\":\"你当真以为，那封信是我写的？\"},{\"speaker\":\"旁白\",\"text\":\"林晚说。\"},{\"speaker\":\"旁白\",\"text\":\"「我不知道你在说什么。」沈知白答。\"}]}"}}]}
                """));

        var script = await Provider(handler).AnalyzeAsync(new AnalysisRequest(Chapter, ["林晚"]));

        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains(script.Segments, s => s.Speaker == "林晚");

        string UserOf(int index)
        {
            using var body = System.Text.Json.JsonDocument.Parse(handler.Requests[index].Body);
            return body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
        }

        Assert.Contains("已知角色：林晚", UserOf(0));
        string retryUser = UserOf(1);
        Assert.Contains("已知角色：（暂无）", retryUser);
        Assert.DoesNotContain("林晚", retryUser.Split("章节正文：")[0]);
        Assert.Contains("上一次输出把所有对白都标成了旁白", retryUser);
    }

    [Fact]
    public async Task 单条旁白吞掉整章的塌缩结果按退化重试()
    {
        int calls = 0;
        var handler = new StubHandler((_, _) => calls++ == 0
            ? StubHandler.Json("""
                {"choices":[{"message":{"content":"{\"roles\":[{\"name\":\"林晚\",\"gender\":\"女\"},{\"name\":\"沈知白\",\"gender\":\"男\"}],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"江面上的雾是半夜起的。\\n「你当真以为，那封信是我写的？」林晚说。\\n「我不知道你在说什么。」沈知白答。\"},{\"speaker\":\"林晚\",\"text\":\"你当真以为，那封信是我写的？\"}]}"}}]}
                """)
            : StubHandler.Json("""
                {"choices":[{"message":{"content":"{\"roles\":[{\"name\":\"林晚\",\"gender\":\"女\"},{\"name\":\"沈知白\",\"gender\":\"男\"}],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"江面上的雾是半夜起的。\"},{\"speaker\":\"林晚\",\"text\":\"你当真以为，那封信是我写的？\"},{\"speaker\":\"旁白\",\"text\":\"林晚说。\"},{\"speaker\":\"沈知白\",\"text\":\"「我不知道你在说什么。」\"},{\"speaker\":\"旁白\",\"text\":\"沈知白答。\"}]}"}}]}
                """));

        var script = await Provider(handler).AnalyzeAsync(new AnalysisRequest(Chapter, []));

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(2, script.Segments.Count(s => s.Speaker != SpeechScript.NarratorSpeaker));
    }

    [Fact]
    public void 塌缩判定只针对含引号对白的章节()
    {
        const string text = "江面上的雾是半夜起的。\n「你当真以为，那封信是我写的？」林晚说。";
        var collapsed = new SpeechScript(
            [new SpeechRole("林晚", RoleGender.Female)],
            [
                new SpeechSegment(SpeechScript.NarratorSpeaker, text, 0),
                new SpeechSegment("林晚", "你当真以为，那封信是我写的？", 12),
            ]);
        var good = new SpeechScript(
            [new SpeechRole("林晚", RoleGender.Female)],
            [
                new SpeechSegment(SpeechScript.NarratorSpeaker, "江面上的雾是半夜起的。", 0),
                new SpeechSegment("林晚", "你当真以为，那封信是我写的？", 12),
                new SpeechSegment(SpeechScript.NarratorSpeaker, "林晚说。", 27),
            ]);

        Assert.True(OpenAiCompatibleAnalysisProvider.LooksCollapsed(collapsed, text));
        Assert.False(OpenAiCompatibleAnalysisProvider.LooksCollapsed(good, text));
        Assert.False(OpenAiCompatibleAnalysisProvider.LooksCollapsed(collapsed, "江面上的雾是半夜起的。他抬头看了看天色。"));
    }

    [Fact]
    public async Task 正文有引号对白但模型一条角色段都没给时也重试()
    {
        int calls = 0;
        var handler = new StubHandler((_, _) => calls++ == 0
            ? StubHandler.Json(
                """{"choices":[{"message":{"content":"{\"roles\":[],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"江面上的雾是半夜起的。\\n「你当真以为，那封信是我写的？」林晚说。\"}]}"}}]}""")
            : StubHandler.Json("""
                {"choices":[{"message":{"content":"{\"roles\":[{\"name\":\"林晚\",\"gender\":\"女\"}],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"江面上的雾是半夜起的。\"},{\"speaker\":\"林晚\",\"text\":\"你当真以为，那封信是我写的？\"},{\"speaker\":\"旁白\",\"text\":\"林晚说。\"}]}"}}]}
                """));

        var script = await Provider(handler).AnalyzeAsync(new AnalysisRequest(Chapter, []));

        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains(script.Segments, s => s.Speaker == "林晚");
    }

    [Fact]
    public async Task 纯旁白章节不触发重试()
    {
        const string text = "江面上的雾是半夜起的。他抬头看了看天色。";
        var handler = new StubHandler((_, _) => StubHandler.Json(
            """{"choices":[{"message":{"content":"{\"roles\":[],\"segments\":[{\"speaker\":\"旁白\",\"text\":\"江面上的雾是半夜起的。他抬头看了看天色。\"}]}"}}]}"""));

        var script = await Provider(handler).AnalyzeAsync(new AnalysisRequest(text, []));

        Assert.Single(handler.Requests);
        Assert.Equal(SpeechScript.NarratorSpeaker, Assert.Single(script.Segments).Speaker);
    }

    [Fact]
    public void 未注入HttpClient时默认复用共享实例()
    {
        var opts = new OpenAiCompatibleOptions("https://example.com/v1/", "sk-test", "test-model");
        var first = new OpenAiCompatibleAnalysisProvider(opts);
        var second = new OpenAiCompatibleAnalysisProvider(opts);
        using var customHttp = new HttpClient();
        var custom = new OpenAiCompatibleAnalysisProvider(opts, customHttp);

        Assert.Same(first.HttpClient, second.HttpClient);
        Assert.Same(customHttp, custom.HttpClient);
        Assert.NotSame(first.HttpClient, custom.HttpClient);
    }
}
