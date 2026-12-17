using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InkReader.Speech.Doubao;

namespace InkReader.Speech.Tests;

public class VolcSpeakerClientTests
{
    private static readonly DateTimeOffset FixedNow = new(2025, 3, 29, 18, 9, 37, TimeSpan.Zero);

    private static VolcSpeakerClient Client(
        StubHandler handler,
        string accessKey = "AKTEST",
        string secretKey = "SKTEST",
        int maxPages = 60,
        int pageSize = 100)
    {
        var options = new VolcSpeakerOptions(
            accessKey, secretKey, MaxPages: maxPages, PageSize: pageSize);
        return new VolcSpeakerClient(options, new HttpClient(handler), () => FixedNow);
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string Sha256Hex(string text)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void 签名固定向量与规范请求格式一致()
    {
        // 用合成测试键锁定规范请求、StringToSign 与派生密钥链（GET 空 body / POST JSON body）
        const string accessKey = "TEST-ACCESS-KEY-0001";
        const string secretKey = "TEST-SECRET-KEY-0001";
        var getQuery = new Dictionary<string, string>
        {
            ["Action"] = "QueryBalanceAcct",
            ["Version"] = "2022-01-01",
        };
        var getSig = VolcOpenApiSigner.Sign(
            accessKey, secretKey,
            "billing.volcengineapi.com", "billing", "cn-beijing",
            "GET", "/", string.Empty, getQuery, FixedNow,
            ["host", "x-date"]);
        Assert.EndsWith("Signature=dcd524342c9d10a3cd8450733fb7f3ad99ef1754d09dfa55dd985f58c93c27d9", getSig.Authorization);
        Assert.Equal("20250329T180937Z", getSig.XDate);
        Assert.Equal(Sha256Hex(string.Empty), getSig.XContentSha256);

        var postQuery = new Dictionary<string, string>
        {
            ["Action"] = "ListBill",
            ["Version"] = "2022-01-01",
        };
        string postBody = "{\"Limit\":10,\"BillPeriod\":\"2023-08\"}";
        var postSig = VolcOpenApiSigner.Sign(
            accessKey, secretKey,
            "billing.volcengineapi.com", "billing", "cn-beijing",
            "POST", "/", postBody, postQuery, FixedNow,
            ["host", "x-date"]);
        Assert.EndsWith("Signature=227ad9d97bd0769cbe1a453d85d71d7cfec5d489f886339d72fd357cbfd3cc41", postSig.Authorization);
        Assert.Equal(Sha256Hex(postBody), postSig.XContentSha256);
    }

    [Fact]
    public void 生产签名格式包含内容哈希与完整凭据范围()
    {
        var query = new Dictionary<string, string> { ["Version"] = "2025-05-20", ["Action"] = "ListSpeakers" };
        var signature = VolcOpenApiSigner.Sign(
            "AKID", "secret", "open.volcengineapi.com", "speech_saas_prod", "cn-beijing",
            "POST", "/", "{\"Page\":1}", query, FixedNow);

        Assert.StartsWith("HMAC-SHA256 Credential=AKID/20250329/cn-beijing/speech_saas_prod/request, ", signature.Authorization);
        Assert.Contains("SignedHeaders=host;x-content-sha256;x-date, Signature=", signature.Authorization);
        Assert.Matches(@"Signature=[0-9a-f]{64}$", signature.Authorization);
        Assert.Equal("20250329T180937Z", signature.XDate);
        Assert.Equal(Sha256Hex("{\"Page\":1}"), signature.XContentSha256);
    }

    [Fact]
    public void 规范查询串按名排序并做RFC3986编码()
    {
        string query = VolcOpenApiSigner.BuildQueryString(new Dictionary<string, string>
        {
            ["Version"] = "2025-05-20",
            ["Action"] = "ListSpeakers",
            ["Name"] = "a b/c~",
        });

        Assert.Equal("Action=ListSpeakers&Name=a%20b%2Fc~&Version=2025-05-20", query);
        Assert.Equal(string.Empty, VolcOpenApiSigner.BuildQueryString(null));
    }

    [Fact]
    public async Task 翻页拉全直到累计达到Total()
    {
        var handler = new StubHandler((_, body) =>
        {
            using var doc = JsonDocument.Parse(body);
            int page = doc.RootElement.GetProperty("Page").GetInt32();
            return page == 1
                ? Json("""
                    {"ResponseMetadata":{"RequestId":"r1"},"Result":{"Total":3,"Speakers":[
                      {"VoiceType":"v1","Name":"甲 3.0","Gender":"男","Age":"青年","Languages":[{"Language":"zh"}],"Categories":[{"Categories":["有声阅读"]}]},
                      {"VoiceType":"v2","Name":"乙 3.0","Gender":"女","Age":"青年","Languages":[{"Language":"zh"}],"Categories":[{"Categories":["通用场景"]}]}
                    ]}}
                    """)
                : Json("""
                    {"ResponseMetadata":{"RequestId":"r2"},"Result":{"Total":3,"Speakers":[
                      {"VoiceType":"v3","Name":"丙 3.0","Gender":"男","Age":"中年","Languages":[{"Language":"zh"}],"Categories":[{"Categories":["角色扮演"]}]}
                    ]}}
                    """);
        });

        var voices = await Client(handler).ListVoicesAsync();

        Assert.Equal(["甲", "乙", "丙"], voices.Select(v => v.Name));
        Assert.Equal(2, handler.Requests.Count);

        var first = handler.Requests[0];
        Assert.Equal("https://open.volcengineapi.com/?Action=ListSpeakers&Version=2025-05-20", first.Url);
        Assert.StartsWith("HMAC-SHA256 Credential=AKTEST/20250329/cn-beijing/speech_saas_prod/request, ", first.Headers["Authorization"]);
        Assert.Contains("SignedHeaders=host;x-content-sha256;x-date", first.Headers["Authorization"]);
        Assert.Equal("20250329T180937Z", first.Headers["X-Date"]);
        Assert.Equal(Sha256Hex(first.Body), first.Headers["X-Content-Sha256"]);
        Assert.StartsWith("application/json", first.Headers["Content-Type"]);
        Assert.Equal("open.volcengineapi.com", first.Headers["Host"]);

        using var body1 = JsonDocument.Parse(first.Body);
        Assert.Equal("seed-tts-3.0", Assert.Single(body1.RootElement.GetProperty("ResourceIDs").EnumerateArray()).GetString());
        Assert.Equal(1, body1.RootElement.GetProperty("Page").GetInt32());
        Assert.Equal(100, body1.RootElement.GetProperty("Limit").GetInt32());

        using var body2 = JsonDocument.Parse(handler.Requests[1].Body);
        Assert.Equal(2, body2.RootElement.GetProperty("Page").GetInt32());
    }

    [Fact]
    public async Task 按精确zh与三类场景筛选并按场景优先级排序()
    {
        var speakers = new[]
        {
            Speaker("role_male_young", "四郎 3.0", "男", "青年", ["zh"], ["角色扮演"]),
            Speaker("general_female_young", "温柔淑女 3.0", "女", "青年", ["zh"], ["通用场景"]),
            Speaker("dialect", "方言 3.0", "男", "青年", ["zh-CN-x-dongbei"], ["有声阅读"]),
            Speaker("other_scene", "多语种 3.0", "女", "青年", ["zh"], ["多语种"]),
            Speaker("read_male_middle", "擎苍 3.0", "男", "中年", ["zh", "en"], ["有声阅读"]),
            Speaker("read_second", "悬疑解说 3.0", "男", "少年/少女", ["zh"], ["其他", "有声阅读"]),
            Speaker("english_only", "Dacey 3.0", "女", "青年", ["en"], ["角色扮演"]),
            Speaker("general_second", "小何 3.0", "女", "少年/少女", ["zh"], ["通用场景"]),
        };
        string body = BuildResponse(speakers, total: speakers.Length);
        var handler = new StubHandler((_, _) => Json(body));

        var voices = await Client(handler).ListVoicesAsync();

        // 精确 zh + 三类之一：排除方言、多语种场景、纯英文；顺序 有声阅读 → 通用场景 → 角色扮演，同场景保持接口顺序
        Assert.Equal(
            ["擎苍", "悬疑解说", "温柔淑女", "小何", "四郎"],
            voices.Select(v => v.Name));
        Assert.Equal(
            [
                "有声阅读 · 男 · 中年",
                "有声阅读 · 男 · 少年",
                "通用场景 · 女 · 青年",
                "通用场景 · 女 · 少年",
                "角色扮演 · 男 · 青年",
            ],
            voices.Select(v => v.Description));
        Assert.Equal(
            [AgeGroup.Middle, AgeGroup.Teen, AgeGroup.Young, AgeGroup.Teen, AgeGroup.Young],
            voices.Select(v => v.Age));
        Assert.Equal(
            [VoiceGender.Male, VoiceGender.Male, VoiceGender.Female, VoiceGender.Female, VoiceGender.Male],
            voices.Select(v => v.Gender));
        Assert.All(voices, v =>
        {
            Assert.Equal("seed-tts-3.0", v.TierId);
            Assert.Equal(24000, v.MaxSampleRate);
            Assert.True(v.SupportsTrial);
        });
        Assert.Single(handler.Requests);   // 一页拿全后不再翻页
    }

    [Fact]
    public async Task 跨页同名音色只保留第一个且空页提前结束()
    {
        int call = 0;
        var handler = new StubHandler((_, _) =>
        {
            call++;
            return call switch
            {
                1 => Json("""
                    {"ResponseMetadata":{},"Result":{"Total":5,"Speakers":[
                      {"VoiceType":"dup","Name":"重复 3.0","Gender":"男","Age":"青年","Languages":[{"Language":"zh"}],"Categories":[{"Categories":["有声阅读"]}]}
                    ]}}
                    """),
                2 => Json("""
                    {"ResponseMetadata":{},"Result":{"Total":5,"Speakers":[
                      {"VoiceType":"dup","Name":"重复 3.0","Gender":"男","Age":"青年","Languages":[{"Language":"zh"}],"Categories":[{"Categories":["有声阅读"]}]},
                      {"VoiceType":"b","Name":"乙 3.0","Gender":"女","Age":"老年","Languages":[{"Language":"zh"}],"Categories":[{"Categories":["角色扮演"]}]}
                    ]}}
                    """),
                _ => Json("""{"ResponseMetadata":{},"Result":{"Total":5,"Speakers":[]}}"""),
            };
        });

        var voices = await Client(handler).ListVoicesAsync();

        Assert.Equal(["重复", "乙"], voices.Select(v => v.Name));
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task 页数达到上限时停止防止死循环()
    {
        var handler = new StubHandler((_, _) => Json("""
            {"ResponseMetadata":{},"Result":{"Total":9999,"Speakers":[
              {"VoiceType":"v","Name":"甲 3.0","Gender":"男","Age":"青年","Languages":[{"Language":"zh"}],"Categories":[{"Categories":["有声阅读"]}]}
            ]}}
            """));

        var voices = await Client(handler, maxPages: 3).ListVoicesAsync();

        Assert.Single(voices);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task 返回零个音色时得到空目录而不是报错()
    {
        var handler = new StubHandler((_, _) => Json("""{"ResponseMetadata":{},"Result":{"Total":0,"Speakers":[]}}"""));

        var voices = await Client(handler).ListVoicesAsync();

        Assert.Empty(voices);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task 未填AccessKey或SecretKey时不发请求()
    {
        var handler = new StubHandler((_, _) => throw new InvalidOperationException("不应发出请求"));

        var ex1 = await Assert.ThrowsAsync<SpeechException>(() => Client(handler, accessKey: "", secretKey: "").ListVoicesAsync());
        var ex2 = await Assert.ThrowsAsync<SpeechException>(() => Client(handler, accessKey: "AK", secretKey: " ").ListVoicesAsync());

        Assert.Equal(SpeechErrorKind.NotConfigured, ex1.Kind);
        Assert.Equal(SpeechErrorKind.NotConfigured, ex2.Kind);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "AccessKey 或 SecretKey 无效", SpeechErrorKind.Auth)]
    [InlineData(HttpStatusCode.Forbidden, "账号没有语音合成权限", SpeechErrorKind.Auth)]
    [InlineData(HttpStatusCode.TooManyRequests, "请求过于频繁，请稍后重试", SpeechErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, "服务暂时不可用，请稍后重试", SpeechErrorKind.Server)]
    [InlineData(HttpStatusCode.BadRequest, "请求失败，请稍后重试", SpeechErrorKind.BadRequest)]
    public async Task HTTP错误按状态码映射为可读原因(HttpStatusCode status, string expectedMessage, SpeechErrorKind expectedKind)
    {
        var handler = new StubHandler((_, _) => Json(
            """{"ResponseMetadata":{"RequestId":"r","Error":{"Code":"InvalidParameter","Message":"bad"}}}""", status));

        var ex = await Assert.ThrowsAsync<SpeechException>(() =>
            Client(handler, accessKey: "AK-SECRET-VALUE", secretKey: "SK-SECRET-VALUE").ListVoicesAsync());

        Assert.Equal(expectedKind, ex.Kind);
        Assert.Equal(expectedMessage, ex.Message);
        Assert.DoesNotContain("AK-SECRET-VALUE", ex.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SK-SECRET-VALUE", ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 成功响应里带业务错误按错误码映射()
    {
        var handler = new StubHandler((_, _) => Json("""
            {"ResponseMetadata":{"Error":{"Code":"InvalidAccessKey","Message":"bad key"}}}
            """));

        var ex = await Assert.ThrowsAsync<SpeechException>(() => Client(handler).ListVoicesAsync());

        Assert.Equal(SpeechErrorKind.Auth, ex.Kind);
        Assert.Equal("AccessKey 或 SecretKey 无效", ex.Message);
    }

    [Fact]
    public async Task 网络失败与超时归为网络原因()
    {
        var failing = new StubHandler((_, _) => throw new HttpRequestException("dns"));
        var ex1 = await Assert.ThrowsAsync<SpeechException>(() => Client(failing).ListVoicesAsync());
        Assert.Equal(SpeechErrorKind.Network, ex1.Kind);
        Assert.Equal("网络无法连接，请检查网络后重试", ex1.Message);

        var timingOut = new StubHandler((_, _) => throw new TaskCanceledException("timeout"));
        var ex2 = await Assert.ThrowsAsync<SpeechException>(() => Client(timingOut).ListVoicesAsync());
        Assert.Equal(SpeechErrorKind.Network, ex2.Kind);
        Assert.Equal("网络无法连接，请检查网络后重试", ex2.Message);
    }

    [Fact]
    public async Task 无法解析的响应体报请求失败()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>oops</html>", Encoding.UTF8, "text/html"),
        });

        var ex = await Assert.ThrowsAsync<SpeechException>(() => Client(handler).ListVoicesAsync());

        Assert.Equal(SpeechErrorKind.Server, ex.Kind);
        Assert.Equal("请求失败，请稍后重试", ex.Message);
    }

    [Fact]
    public void 名称清理只去掉尾部版本后缀()
    {
        Assert.Equal("擎苍", VolcSpeakerClient.CleanName("擎苍 3.0", "fallback"));
        Assert.Equal("四郎", VolcSpeakerClient.CleanName("四郎 3.0 ", "fallback"));
        Assert.Equal("小何", VolcSpeakerClient.CleanName("小何\u30003.0", "fallback"));
        Assert.Equal("Dacey", VolcSpeakerClient.CleanName("Dacey 3.0", "fallback"));
        Assert.Equal("3.0", VolcSpeakerClient.CleanName("3.0", "fallback"));
        Assert.Equal("fallback", VolcSpeakerClient.CleanName("   ", "fallback"));
    }

    private static object Speaker(
        string id, string name, string gender, string age, string[] languages, string[] categories)
        => new
        {
            VoiceType = id,
            Name = name,
            Gender = gender,
            Age = age,
            Languages = languages.Select(l => new { Language = l }).ToArray(),
            Categories = categories.Select(c => new { Categories = new[] { c } }).ToArray(),
        };

    private static string BuildResponse(object[] speakers, int total)
        => JsonSerializer.Serialize(new
        {
            ResponseMetadata = new { RequestId = "r" },
            Result = new { Total = total, Speakers = speakers },
        });
}
