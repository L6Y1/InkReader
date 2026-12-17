using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using InkReader.Speech.Doubao;

namespace InkReader.Speech.Tests;

public class DoubaoProviderTests
{
    private const string OkStream =
        "{\"event\":\"ready\",\"session_id\":\"s1\"}\n" +
        "{\"event\":\"audio\",\"audio\":\"AQID\"}\n" +
        "{\"event\":\"audio\",\"audio\":\"BAU=\"}\n" +
        "{\"event\":\"alignment\",\"text\":\"ignored\"}\n" +
        "{\"event\":\"final\",\"is_final\":true,\"reason\":\"TTS_STREAM_FINAL_REASON_CLOSED\"}\n";

    private static DoubaoSeedTtsProvider Provider(
        StubHandler handler,
        string apiKey = "test-api-key",
        VoiceCatalog? catalog = null,
        DoubaoRequestBuilder? builder = null)
        => new(new DoubaoSeedTtsOptions(apiKey), catalog, new HttpClient(handler), builder);

    private static HttpResponseMessage StreamResponse(string body, int chunkSize = 0, HttpStatusCode status = HttpStatusCode.OK)
    {
        HttpContent content = chunkSize > 0
            ? new StreamContent(new ChunkedStream(Encoding.UTF8.GetBytes(body), chunkSize))
            : new StringContent(body, Encoding.UTF8, "text/plain");
        content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "utf-8" };
        return new HttpResponseMessage(status) { Content = content };
    }

    private static HttpResponseMessage ErrorResponse(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Theory]
    [InlineData(-10, 0.5)]
    [InlineData(-5, 0.71)]
    [InlineData(-1, 0.93)]
    [InlineData(0, 1.0)]
    [InlineData(1, 1.07)]
    [InlineData(5, 1.41)]
    [InlineData(10, 2.0)]
    [InlineData(30, 2.0)]
    [InlineData(-30, 0.5)]
    public void 语速刻度按对称倍率映射到接口区间(int percent, double expected)
        => Assert.Equal(expected, DoubaoSpeechSpeed.Map(percent));

    [Theory]
    [InlineData("text_too_long", "validation_error", 400, SpeechErrorKind.TextTooLong)]
    [InlineData("invalid_voice_id", "validation_error", 400, SpeechErrorKind.BadRequest)]
    [InlineData("invalid_voice_settings", "validation_error", 400, SpeechErrorKind.BadRequest)]
    [InlineData("missing_required_field", "validation_error", 400, SpeechErrorKind.BadRequest)]
    [InlineData("malformed_json", "invalid_request", 400, SpeechErrorKind.BadRequest)]
    [InlineData("invalid_api_key", "authentication_error", 401, SpeechErrorKind.Auth)]
    [InlineData("missing_api_key", "authentication_error", 401, SpeechErrorKind.Auth)]
    [InlineData("insufficient_credits", "payment_required", 402, SpeechErrorKind.Quota)]
    [InlineData("voice_access_denied", "authorization_error", 403, SpeechErrorKind.Auth)]
    [InlineData("model_access_denied", "authorization_error", 403, SpeechErrorKind.Auth)]
    [InlineData("voice_not_found", "not_found", 404, SpeechErrorKind.BadRequest)]
    [InlineData("model_not_found", "not_found", 404, SpeechErrorKind.BadRequest)]
    [InlineData("rate_limit_exceeded", "rate_limit_error", 429, SpeechErrorKind.RateLimited)]
    [InlineData("concurrent_limit_exceeded", "rate_limit_error", 429, SpeechErrorKind.RateLimited)]
    [InlineData("internal_error", "internal_error", 500, SpeechErrorKind.Server)]
    [InlineData(null, "authentication_error", 0, SpeechErrorKind.Auth)]
    [InlineData(null, "validation_error", 0, SpeechErrorKind.BadRequest)]
    [InlineData("something_new", null, 0, SpeechErrorKind.Server)]
    [InlineData(null, null, 401, SpeechErrorKind.Auth)]
    [InlineData(null, null, 402, SpeechErrorKind.Quota)]
    [InlineData(null, null, 429, SpeechErrorKind.RateLimited)]
    [InlineData(null, null, 503, SpeechErrorKind.Server)]
    [InlineData(null, null, 400, SpeechErrorKind.BadRequest)]
    public void 错误码与状态映射到提示类别(string? code, string? type, int status, SpeechErrorKind expected)
        => Assert.Equal(expected, DoubaoSeedTtsProvider.MapError(code, type, status, "detail").Kind);

    [Fact]
    public async Task 请求包含鉴权头与合成参数且多段音频按序拼接()
    {
        var handler = new StubHandler((_, _) => StreamResponse(OkStream));
        var provider = Provider(handler);

        var audio = await provider.SynthesizeAsync(new SynthesisRequest("你好。", "multi_male_qingcang_v3_uranus_bigtts", 5));

        Assert.Equal([1, 2, 3, 4, 5], audio.Data);
        Assert.Equal("audio/mpeg", audio.ContentType);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(
            "https://voice.cn-beijing.volces.com/api/v3/text-to-speech/multi_male_qingcang_v3_uranus_bigtts/streaming",
            request.Url);
        Assert.Equal("test-api-key", request.Headers["X-Api-Key"]);
        Assert.StartsWith("application/json", request.Headers["Content-Type"]);
        Assert.False(string.IsNullOrEmpty(request.Headers["X-Request-Id"]));

        using var body = JsonDocument.Parse(request.Body);
        var root = body.RootElement;
        Assert.Equal("你好。", root.GetProperty("text").GetString());
        Assert.Equal("doubao-seed-tts-3.0", root.GetProperty("model_id").GetString());
        var format = root.GetProperty("output_format");
        Assert.Equal("mp3", format.GetProperty("format").GetString());
        Assert.Equal(24000, format.GetProperty("sample_rate").GetInt32());
        Assert.Equal(64000, format.GetProperty("bit_rate").GetInt32());
        var voice = root.GetProperty("voice_settings");
        Assert.Equal(1.41, voice.GetProperty("speed").GetDouble(), 2);
        Assert.False(root.GetProperty("enable_inline_tag").GetBoolean());
    }

    [Fact]
    public async Task 纯文本合成不发送情感指令与行内标签()
    {
        var handler = new StubHandler((_, _) => StreamResponse(OkStream));
        var provider = Provider(handler);

        await provider.SynthesizeAsync(new SynthesisRequest("你好。", "voice", 0));
        await provider.SynthesizeAsync(new SynthesisRequest("你好。", "voice", 0, SpeechEmotion.Angry, 150));

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(handler.Requests[0].Body, handler.Requests[1].Body);   // 有效情感也不改变请求体（本期忽略）

        using var body = JsonDocument.Parse(handler.Requests[1].Body);
        var root = body.RootElement;
        var voice = root.GetProperty("voice_settings");
        Assert.Single(voice.EnumerateObject());                              // 只有 speed
        Assert.False(voice.TryGetProperty("instructions", out _));
        Assert.False(root.GetProperty("enable_inline_tag").GetBoolean());
        Assert.False(root.TryGetProperty("emotion", out _));
        Assert.False(root.TryGetProperty("emoji", out _));
        Assert.Equal("你好。", root.GetProperty("text").GetString());
    }

    [Fact]
    public async Task 情感扩展点只需替换请求构造器且provider行为不变()
    {
        var handler = new StubHandler((_, _) => StreamResponse(OkStream));
        var provider = Provider(handler, builder: new EmotionReadyBuilder());

        var audio = await provider.SynthesizeAsync(
            new SynthesisRequest("你好。", "voice", 0, SpeechEmotion.Angry, 150));

        Assert.Equal([1, 2, 3, 4, 5], audio.Data);
        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        var root = body.RootElement;
        Assert.Equal("<emotion:angry>你好。", root.GetProperty("text").GetString());
        Assert.True(root.GetProperty("enable_inline_tag").GetBoolean());
        var voice = root.GetProperty("voice_settings");
        var instructions = voice.GetProperty("instructions");
        Assert.Equal(JsonValueKind.Array, instructions.ValueKind);
        Assert.Equal("生气", Assert.Single(instructions.EnumerateArray()).GetString());
    }

    /// <summary>演示后续接情感时只覆写 <see cref="DoubaoRequestBuilder"/>：文本加标签、voice_settings 加指令。</summary>
    private sealed class EmotionReadyBuilder : DoubaoRequestBuilder
    {
        public override string BuildText(SynthesisRequest request)
            => Emotions.IsExpressive(request.Emotion)
                ? $"<emotion:{request.Emotion.ToString().ToLowerInvariant()}>{request.Text}"
                : request.Text;

        public override Dictionary<string, object?> BuildVoiceSettings(SynthesisRequest request)
        {
            var settings = base.BuildVoiceSettings(request);
            if (Emotions.IsExpressive(request.Emotion))
                settings["instructions"] = new[] { Emotions.Label(request.Emotion) };
            return settings;
        }

        public override bool EnableInlineTag => true;
    }

    [Fact]
    public async Task 分块到达的半行与多行JSONL都能正确解析()
    {
        // 一条 chunk 里放多行 + 一行被拆成多个小块到达
        string stream = "{\"event\":\"ready\",\"session_id\":\"s1\"}\n" +
                        "{\"event\":\"audio\",\"audio\":\"AQID\"}\n{\"event\":\"audio\",\"audio\":\"BAU=\"}\n" +
                        "{\"event\":\"final\",\"is_final\":true,\"reason\":\"TTS_STREAM_FINAL_REASON_CLOSED\"}";
        var handler = new StubHandler((_, _) => StreamResponse(stream, chunkSize: 5));
        var provider = Provider(handler);

        var audio = await provider.SynthesizeAsync(new SynthesisRequest("你好。", "voice"));

        Assert.Equal([1, 2, 3, 4, 5], audio.Data);
    }

    [Fact]
    public async Task 流中途error事件按错误码抛出且丢弃已收音频()
    {
        string stream =
            "{\"event\":\"ready\",\"session_id\":\"s1\"}\n" +
            "{\"event\":\"audio\",\"audio\":\"AQID\"}\n" +
            "{\"event\":\"error\",\"error\":{\"type\":\"rate_limit_error\",\"code\":\"rate_limit_exceeded\",\"message\":\"slow down\",\"request_id\":\"r\"}}\n";
        var handler = new StubHandler((_, _) => StreamResponse(stream));
        var provider = Provider(handler, apiKey: "super-secret-api-key");

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            provider.SynthesizeAsync(new SynthesisRequest("你好。", "voice")));

        Assert.Equal(SpeechErrorKind.RateLimited, ex.Kind);
        Assert.True(ex.CanRetry);
        Assert.Contains("rate_limit_exceeded", ex.Detail);
        Assert.DoesNotContain("super-secret-api-key", ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 缺少final的流中断按网络错误处理()
    {
        string stream =
            "{\"event\":\"ready\",\"session_id\":\"s1\"}\n" +
            "{\"event\":\"audio\",\"audio\":\"AQID\"}\n";
        var handler = new StubHandler((_, _) => StreamResponse(stream));
        var provider = Provider(handler);

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            provider.SynthesizeAsync(new SynthesisRequest("你好。", "voice")));

        Assert.Equal(SpeechErrorKind.Network, ex.Kind);
        Assert.True(ex.CanRetry);
        Assert.Contains("中断", ex.Message);
    }

    [Fact]
    public async Task final原因不是CLOSED时按未完整结束处理()
    {
        string stream =
            "{\"event\":\"audio\",\"audio\":\"AQID\"}\n" +
            "{\"event\":\"final\",\"is_final\":true,\"reason\":\"TTS_STREAM_FINAL_REASON_ERROR\"}\n";
        var handler = new StubHandler((_, _) => StreamResponse(stream));

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            Provider(handler).SynthesizeAsync(new SynthesisRequest("你好。", "voice")));

        Assert.Equal(SpeechErrorKind.Network, ex.Kind);
    }

    [Fact]
    public async Task final没有任何音频时报服务端错误()
    {
        var handler = new StubHandler((_, _) => StreamResponse(
            "{\"event\":\"final\",\"is_final\":true,\"reason\":\"TTS_STREAM_FINAL_REASON_CLOSED\"}\n"));

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            Provider(handler).SynthesizeAsync(new SynthesisRequest("你好。", "voice")));

        Assert.Equal(SpeechErrorKind.Server, ex.Kind);
        Assert.Contains("没有返回音频", ex.Message);
    }

    [Fact]
    public async Task 无法识别的行与损坏的base64报服务端错误()
    {
        var badJson = new StubHandler((_, _) => StreamResponse("not-json\n"));
        var ex1 = await Assert.ThrowsAsync<SpeechException>(() =>
            Provider(badJson).SynthesizeAsync(new SynthesisRequest("你好。", "voice")));
        Assert.Equal(SpeechErrorKind.Server, ex1.Kind);

        var badBase64 = new StubHandler((_, _) => StreamResponse("{\"event\":\"audio\",\"audio\":\"!!!\"}\n"));
        var ex2 = await Assert.ThrowsAsync<SpeechException>(() =>
            Provider(badBase64).SynthesizeAsync(new SynthesisRequest("你好。", "voice")));
        Assert.Equal(SpeechErrorKind.Server, ex2.Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "{\"event\":\"error\",\"error\":{\"type\":\"authentication_error\",\"code\":\"invalid_api_key\",\"message\":\"bad key\"}}", SpeechErrorKind.Auth)]
    [InlineData(HttpStatusCode.PaymentRequired, "{\"event\":\"error\",\"error\":{\"type\":\"payment_required\",\"code\":\"insufficient_credits\",\"message\":\"no credits\"}}", SpeechErrorKind.Quota)]
    [InlineData(HttpStatusCode.TooManyRequests, "{\"event\":\"error\",\"error\":{\"type\":\"rate_limit_error\",\"code\":\"rate_limit_exceeded\",\"message\":\"slow\"}}", SpeechErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.BadRequest, "{\"event\":\"error\",\"error\":{\"type\":\"validation_error\",\"code\":\"text_too_long\",\"message\":\"too long\"}}", SpeechErrorKind.TextTooLong)]
    [InlineData(HttpStatusCode.BadRequest, "{\"event\":\"error\",\"error\":{\"type\":\"validation_error\",\"code\":\"invalid_voice_id\",\"message\":\"bad voice\"}}", SpeechErrorKind.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden, "{\"error\":{\"code\":\"forbidden\",\"message\":\"no\"}}", SpeechErrorKind.Auth)]
    [InlineData(HttpStatusCode.InternalServerError, "{\"error\":{\"code\":\"internal_error\",\"type\":\"internal_error\",\"message\":\"boom\"}}", SpeechErrorKind.Server)]
    public async Task HTTP错误正文按错误码映射且不泄露密钥(HttpStatusCode status, string body, SpeechErrorKind expected)
    {
        var handler = new StubHandler((_, _) => ErrorResponse(status, body));
        var provider = Provider(handler, apiKey: "super-secret-api-key");

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            provider.SynthesizeAsync(new SynthesisRequest("你好。", "voice")));

        Assert.Equal(expected, ex.Kind);
        Assert.DoesNotContain("super-secret-api-key", ex.ToString(), StringComparison.Ordinal);
        Assert.NotEmpty(ex.Message);
    }

    [Fact]
    public async Task 非JSON错误正文按状态码兜底()
    {
        var handler = new StubHandler((_, _) => ErrorResponse(HttpStatusCode.BadGateway, "<html>bad gateway</html>"));
        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            Provider(handler).SynthesizeAsync(new SynthesisRequest("你好。", "voice")));

        Assert.Equal(SpeechErrorKind.Server, ex.Kind);
        Assert.Contains("http 502", ex.Detail);
    }

    [Fact]
    public async Task 未填APIKey时不发请求()
    {
        var handler = new StubHandler((_, _) => throw new InvalidOperationException("不应发出请求"));
        var provider = Provider(handler, apiKey: "  ");

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            provider.SynthesizeAsync(new SynthesisRequest("你好。", "voice")));

        Assert.Equal(SpeechErrorKind.NotConfigured, ex.Kind);
        Assert.True(ex.CanOpenSettings);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task 超过单次上限在本地就报错()
    {
        var handler = new StubHandler((_, _) => throw new InvalidOperationException("不应发出请求"));
        var provider = Provider(handler);

        Assert.Equal(10000, provider.MaxTextLength);
        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            provider.SynthesizeAsync(new SynthesisRequest(new string('字', 10001), "voice")));

        Assert.Equal(SpeechErrorKind.TextTooLong, ex.Kind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task 空文本直接返回空音频且不发请求()
    {
        var handler = new StubHandler((_, _) => throw new InvalidOperationException("不应发出请求"));

        var audio = await Provider(handler).SynthesizeAsync(new SynthesisRequest("   ", "voice"));

        Assert.Empty(audio.Data);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task 空音色在本地按参数错误处理()
    {
        var handler = new StubHandler((_, _) => throw new InvalidOperationException("不应发出请求"));

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            Provider(handler).SynthesizeAsync(new SynthesisRequest("你好。", " ")));

        Assert.Equal(SpeechErrorKind.BadRequest, ex.Kind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task 网络失败归为网络错误且可重试()
    {
        var handler = new StubHandler((_, _) => throw new HttpRequestException("dns"));
        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            Provider(handler).SynthesizeAsync(new SynthesisRequest("你好。", "voice")));

        Assert.Equal(SpeechErrorKind.Network, ex.Kind);
        Assert.True(ex.CanRetry);
    }

    [Fact]
    public async Task 超时归为网络错误()
    {
        var handler = new StubHandler((_, _) => throw new TaskCanceledException("timeout"));
        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            Provider(handler).SynthesizeAsync(new SynthesisRequest("你好。", "voice")));

        Assert.Equal(SpeechErrorKind.Network, ex.Kind);
        Assert.Contains("超时", ex.Message);
    }

    [Fact]
    public async Task 音色Id按路径段编码()
    {
        var handler = new StubHandler((_, _) => StreamResponse(OkStream));

        await Provider(handler).SynthesizeAsync(new SynthesisRequest("你好。", "voice/a b"));

        Assert.Contains("/text-to-speech/voice%2Fa%20b/streaming", Assert.Single(handler.Requests).Url);
    }

    [Fact]
    public void 提供商暴露平台常量与传入的目录()
    {
        var catalog = DoubaoVoiceCatalog.Create();
        var provider = new DoubaoSeedTtsProvider(new DoubaoSeedTtsOptions("key"), catalog);

        Assert.Equal("doubao-seed-tts-3.0", provider.Id);
        Assert.Equal("火山引擎 · 豆包 3.0", provider.DisplayName);
        Assert.Equal(10000, provider.MaxTextLength);
        Assert.Same(catalog, provider.Catalog);
    }

    /// <summary>按固定块大小吐字节的只读流，用来模拟响应分块到达（半行 / 多行）。</summary>
    private sealed class ChunkedStream(byte[] data, int chunkSize) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => data.Length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int remaining = data.Length - _position;
            if (remaining <= 0) return 0;
            int take = Math.Min(Math.Min(count, chunkSize), remaining);
            Buffer.BlockCopy(data, _position, buffer, offset, take);
            _position += take;
            return take;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int remaining = data.Length - _position;
            if (remaining <= 0) return ValueTask.FromResult(0);
            int take = Math.Min(Math.Min(buffer.Length, chunkSize), remaining);
            data.AsSpan(_position, take).CopyTo(buffer.Span);
            _position += take;
            return ValueTask.FromResult(take);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
