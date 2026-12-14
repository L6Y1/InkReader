using System.Net;
using System.Text.Json;
using InkReader.Speech.Tencent;

namespace InkReader.Speech.Tests;

public class TencentProviderTests
{
    private static TencentTtsProvider Provider(StubHandler handler, string secretId = "AKIDTEST", string secretKey = "secret")
        => new(new TencentTtsOptions(secretId, secretKey), new HttpClient(handler));

    [Theory]
    [InlineData(-10, -2.0)]
    [InlineData(-5, -1.0)]
    [InlineData(0, 0.0)]
    [InlineData(5, 1.0)]
    [InlineData(10, 2.0)]
    [InlineData(30, 2.0)]
    public void 语速刻度映射到接口区间(int percent, double expected)
        => Assert.Equal(expected, TencentTtsProvider.MapSpeed(percent));

    [Theory]
    [InlineData("AuthFailure.SignatureFailure", SpeechErrorKind.Auth)]
    [InlineData("AuthFailure.SecretIdNotFound", SpeechErrorKind.Auth)]
    [InlineData("LimitExceeded", SpeechErrorKind.RateLimited)]
    [InlineData("FailedOperation.TextTooLong", SpeechErrorKind.TextTooLong)]
    [InlineData("FailedOperation.NoFreeAmount", SpeechErrorKind.Quota)]
    [InlineData("InvalidParameterValue", SpeechErrorKind.BadRequest)]
    [InlineData("InternalError", SpeechErrorKind.Server)]
    public void 错误码映射到提示类别(string code, SpeechErrorKind expected)
        => Assert.Equal(expected, TencentTtsProvider.MapError(code, "detail").Kind);

    [Fact]
    public async Task 请求包含签名与合成参数且返回音频字节()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(
            """{"Response":{"Audio":"AQID","SessionId":"s","RequestId":"r"}}"""));
        var provider = Provider(handler);

        var audio = await provider.SynthesizeAsync(new SynthesisRequest("你好。", "402002", 5));

        Assert.Equal([1, 2, 3], audio.Data);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://tts.tencentcloudapi.com/", request.Url);
        Assert.Equal("TextToVoice", request.Headers["X-TC-Action"]);
        Assert.StartsWith("TC3-HMAC-SHA256 Credential=AKIDTEST/", request.Headers["Authorization"]);
        Assert.Contains("SignedHeaders=content-type;host", request.Headers["Authorization"]);
        Assert.Equal("application/json; charset=utf-8", request.Headers["Content-Type"]);

        using var body = JsonDocument.Parse(request.Body);
        var root = body.RootElement;
        Assert.Equal("你好。", root.GetProperty("Text").GetString());
        Assert.Equal(402002, root.GetProperty("VoiceType").GetInt32());
        Assert.Equal(1, root.GetProperty("Speed").GetDouble());
        Assert.Equal(24000, root.GetProperty("SampleRate").GetInt32());
        Assert.Equal("mp3", root.GetProperty("Codec").GetString());
        Assert.Equal(1, root.GetProperty("ModelType").GetInt32());
    }

    [Fact]
    public async Task 未填密钥时不发请求()
    {
        var handler = new StubHandler((_, _) => throw new InvalidOperationException("不应发出请求"));
        var provider = Provider(handler, secretId: "", secretKey: "");

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            provider.SynthesizeAsync(new SynthesisRequest("你好。", "402002")));

        Assert.Equal(SpeechErrorKind.NotConfigured, ex.Kind);
        Assert.True(ex.CanOpenSettings);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task 超过单次上限在本地就报错()
    {
        var handler = new StubHandler((_, _) => throw new InvalidOperationException("不应发出请求"));
        var provider = Provider(handler);

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            provider.SynthesizeAsync(new SynthesisRequest(new string('字', 151), "402002")));

        Assert.Equal(SpeechErrorKind.TextTooLong, ex.Kind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task 接口返回错误时抛可读提示且不泄露密钥()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(
            """{"Response":{"Error":{"Code":"AuthFailure.SignatureFailure","Message":"signature mismatch"},"RequestId":"r"}}"""));
        var provider = Provider(handler);

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            provider.SynthesizeAsync(new SynthesisRequest("你好。", "402002")));

        Assert.Equal(SpeechErrorKind.Auth, ex.Kind);
        Assert.Contains("密钥", ex.Message);
        Assert.DoesNotContain("secret", ex.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task 网络失败归为网络错误()
    {
        var handler = new StubHandler((_, _) => throw new HttpRequestException("dns"));
        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            Provider(handler).SynthesizeAsync(new SynthesisRequest("你好。", "402002")));

        Assert.Equal(SpeechErrorKind.Network, ex.Kind);
        Assert.True(ex.CanRetry);
    }

    [Fact]
    public async Task 非整数音色Id按参数错误处理()
    {
        var handler = new StubHandler((_, _) => throw new InvalidOperationException("不应发出请求"));
        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            Provider(handler).SynthesizeAsync(new SynthesisRequest("你好。", "云大渊")));

        Assert.Equal(SpeechErrorKind.BadRequest, ex.Kind);
    }

    [Fact]
    public void 签名对固定输入稳定且随内容变化()
    {
        string first = TencentTc3Signer.Authorization(
            "AKID", "secret", "tts.tencentcloudapi.com", "tts", "TextToVoice",
            """{"Text":"甲"}""", 1734000000, "application/json; charset=utf-8");
        string again = TencentTc3Signer.Authorization(
            "AKID", "secret", "tts.tencentcloudapi.com", "tts", "TextToVoice",
            """{"Text":"甲"}""", 1734000000, "application/json; charset=utf-8");
        string other = TencentTc3Signer.Authorization(
            "AKID", "secret", "tts.tencentcloudapi.com", "tts", "TextToVoice",
            """{"Text":"乙"}""", 1734000000, "application/json; charset=utf-8");

        Assert.Equal(first, again);
        Assert.NotEqual(first, other);
        Assert.Matches(@"Credential=AKID/\d{4}-\d{2}-\d{2}/tts/tc3_request", first);
        Assert.Matches(@"Signature=[0-9a-f]{64}$", first);
    }

    [Fact]
    public void 音色目录覆盖普通话超自然二点零音色且每个音色都有性别与年龄()
    {
        var catalog = TencentVoiceCatalog.Create();

        // 2026-12-14 按官方音色列表补全：普通话 2.0 音色 23 个，方言与助手音色不收录
        Assert.Equal(23, catalog.Voices.Count);
        Assert.Equal("tencent-supernatural-2.0", catalog.ProviderId);
        Assert.NotNull(catalog.Find(catalog.NarratorVoiceId));
        Assert.NotNull(catalog.Find(catalog.MaleVoiceId));
        Assert.NotNull(catalog.Find(catalog.FemaleVoiceId));
        Assert.All(catalog.Voices, v => Assert.Equal(6, v.Id.Length));
        Assert.All(catalog.Voices, v => Assert.NotEqual(VoiceGender.Unspecified, v.Gender));
        Assert.All(catalog.Voices, v => Assert.NotEqual(AgeGroup.Unspecified, v.Age));
        Assert.Equal(catalog.Voices.Count, catalog.Voices.Select(v => v.Id).Distinct().Count());

        // 每个性别都要有童声到老年可挑，否则「按年龄分配」在这些角色上会失效
        foreach (var gender in new[] { VoiceGender.Male, VoiceGender.Female })
        {
            var ages = catalog.Voices.Where(v => v.Gender == gender).Select(v => v.Age).ToHashSet();
            Assert.Contains(AgeGroup.Child, ages);
            Assert.Contains(AgeGroup.Young, ages);
            Assert.Contains(AgeGroup.Middle, ages);
        }
    }
}
