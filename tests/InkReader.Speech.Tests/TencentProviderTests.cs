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
    public async Task 精品音色请求采样率压到16k其余保持24k()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(
            """{"Response":{"Audio":"AQID","SessionId":"s","RequestId":"r"}}"""));
        var provider = Provider(handler);

        await provider.SynthesizeAsync(new SynthesisRequest("你好。", "101030"));
        await provider.SynthesizeAsync(new SynthesisRequest("你好。", "501000"));
        await provider.SynthesizeAsync(new SynthesisRequest("你好。", "502005"));

        Assert.Equal(3, handler.Requests.Count);
        int RateOf(int index)
        {
            using var doc = JsonDocument.Parse(handler.Requests[index].Body);
            return doc.RootElement.GetProperty("SampleRate").GetInt32();
        }
        Assert.Equal(16000, RateOf(0));   // 精品：上限 16k，不沿用设置的 24k
        Assert.Equal(24000, RateOf(1));   // 大模型
        Assert.Equal(24000, RateOf(2));   // 超自然 1.0
    }

    [Fact]
    public async Task 额度用尽时的提示点名当前音色档位()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(
            """{"Response":{"Error":{"Code":"FailedOperation.NoFreeAmount","Message":"no free amount"},"RequestId":"r"}}"""));
        var provider = Provider(handler);

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            provider.SynthesizeAsync(new SynthesisRequest("你好。", "101030")));

        Assert.Equal(SpeechErrorKind.Quota, ex.Kind);
        Assert.Contains("「精品」档的额度用完了", ex.Message);
        Assert.Contains("设置 · 朗读 › 音色档位", ex.Message);
        Assert.True(ex.CanOpenSettings);
        Assert.True(ex.CanRetry);
    }

    [Fact]
    public void 额度错误没有档位信息时用通用提示()
    {
        var ex = TencentTtsProvider.MapError("FailedOperation.NoFreeAmount", "detail");

        Assert.Equal(SpeechErrorKind.Quota, ex.Kind);
        Assert.Contains("余额不足", ex.Message);
    }

    [Fact]
    public void 音色目录覆盖四档音色且每档有预设与性别年龄覆盖()
    {
        var catalog = TencentVoiceCatalog.Create();

        // 2026-12-08 官方音色列表：四档共 49 个（2.0 23 / 1.0 6 / 大模型 8 / 精品 12），方言与纯英文不收录
        Assert.Equal(49, catalog.Voices.Count);
        Assert.Equal("tencent-supernatural-2.0", catalog.ProviderId);
        Assert.Equal(["super2", "super1", "large", "premium"], catalog.Tiers.Select(t => t.Id));
        Assert.Equal("super2", catalog.DefaultTierId);
        Assert.Equal(23, catalog.VoicesIn("super2").Count);
        Assert.Equal(6, catalog.VoicesIn("super1").Count);
        Assert.Equal(8, catalog.VoicesIn("large").Count);
        Assert.Equal(12, catalog.VoicesIn("premium").Count);
        Assert.NotNull(catalog.Find(catalog.NarratorVoiceId));
        Assert.NotNull(catalog.Find(catalog.MaleVoiceId));
        Assert.NotNull(catalog.Find(catalog.FemaleVoiceId));
        Assert.All(catalog.Voices, v => Assert.Equal(6, v.Id.Length));
        Assert.All(catalog.Voices, v => Assert.NotEqual(VoiceGender.Unspecified, v.Gender));
        Assert.All(catalog.Voices, v => Assert.NotEqual(AgeGroup.Unspecified, v.Age));
        Assert.Equal(catalog.Voices.Count, catalog.Voices.Select(v => v.Id).Distinct().Count());
        Assert.All(catalog.Voices, v => Assert.NotEqual(string.Empty, v.TierId));

        // 每档的「旁白 / 男声 / 女声」预设都必须在本档目录里，且性别对得上
        foreach (var tier in catalog.Tiers)
        {
            var voices = catalog.VoicesIn(tier.Id);
            Assert.Contains(voices, v => v.Id == tier.NarratorVoiceId);
            Assert.Contains(voices, v => v.Id == tier.MaleVoiceId && v.Gender == VoiceGender.Male);
            Assert.Contains(voices, v => v.Id == tier.FemaleVoiceId && v.Gender == VoiceGender.Female);

            // 每个性别都要有青年 / 中年可挑，否则「按年龄分配」在这些角色上会失效
            foreach (var gender in new[] { VoiceGender.Male, VoiceGender.Female })
            {
                var ages = voices.Where(v => v.Gender == gender).Select(v => v.Age).ToHashSet();
                Assert.True(ages.Contains(AgeGroup.Young) || ages.Contains(AgeGroup.Middle),
                    $"{tier.Name} 缺少 {gender} 的青年 / 中年音色");
            }
        }

        // 精品档采样率上限 16k，其余三档 24k
        Assert.All(catalog.VoicesIn("premium"), v => Assert.Equal(16000, v.MaxSampleRate));
        Assert.All(catalog.Voices.Where(v => v.TierId != "premium"), v => Assert.Equal(24000, v.MaxSampleRate));
        Assert.Equal(16000, catalog.FindTier("premium")!.MaxSampleRate);
    }

    [Fact]
    public void 跨档音色名带档位短名同档不带()
    {
        var catalog = TencentVoiceCatalog.Create();

        Assert.Equal("云大渊", catalog.NameWithTier("403015", "super2"));
        Assert.Equal("智斌 · 大模型", catalog.NameWithTier("501000", "super2"));
        Assert.Equal("智斌", catalog.NameWithTier("501000", "large"));
        Assert.Equal("智柯 · 精品", catalog.NameWithTier("101030", "super2"));
        Assert.Equal("未选择", catalog.NameWithTier("不存在", "super2"));

        // 选择器里选「全部」时元信息带短名，单档时不带
        Assert.Equal("大模型 · 阅读男声 · 中/英 · 24k",
            catalog.DescriptionIn(catalog.Find("501000")!, showTier: true));
        Assert.Equal("阅读男声 · 中/英 · 24k",
            catalog.DescriptionIn(catalog.Find("501000")!, showTier: false));
    }
}
