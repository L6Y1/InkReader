using System.Text;
using System.Text.Json;

namespace InkReader.Speech.Doubao;

/// <summary>
/// 火山引擎 OpenAPI ListSpeakers 的连接参数。AccessKey / SecretKey 只用于签名，
/// 不写日志、不进异常消息。
/// </summary>
public sealed record VolcSpeakerOptions(
    string AccessKey,
    string SecretKey,
    string Host = "open.volcengineapi.com",
    string Region = "cn-beijing",
    string Service = "speech_saas_prod",
    string Action = "ListSpeakers",
    string Version = "2025-05-20",
    string ResourceId = "seed-tts-3.0",
    int PageSize = 100,
    int MaxPages = 60)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(AccessKey) && !string.IsNullOrWhiteSpace(SecretKey);
}

/// <summary>ListSpeakers 返回的一条原始音色记录（筛选前的字段）。</summary>
internal sealed record VolcRawSpeaker(
    string Id,
    string Name,
    string Gender,
    string Age,
    IReadOnlyList<string> Languages,
    IReadOnlyList<string> Categories);

/// <summary>
/// 火山引擎语音大模型「音色列表」客户端：带 OpenAPI V4 签名翻页拉全 ListSpeakers，
/// 再按本地口径筛选成单档音色目录。
///
/// 筛选口径（2026-12-16 实测 1820 个里命中 291 个）：
/// <list type="bullet">
/// <item><c>Languages</c> 含精确 <c>zh</c>（方言 zh-CN-x-* 不算）；</item>
/// <item><c>Categories</c> 含「有声阅读」「通用场景」「角色扮演」之一；</item>
/// <item>目录顺序：有声阅读 → 通用场景 → 角色扮演，同场景内保持接口返回顺序。</item>
/// </list>
/// 异常消息按目录上下文给出可读原因（直接显示在设置页状态卡上），原始错误码只进 Detail。
/// </summary>
public sealed class VolcSpeakerClient
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>场景优先级：同时命中多个场景时按此顺序取第一个；也是目录排序键。</summary>
    private static readonly string[] Scenes = ["有声阅读", "通用场景", "角色扮演"];

    private readonly VolcSpeakerOptions _options;
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _utcNow;

    public VolcSpeakerClient(VolcSpeakerOptions options, HttpClient? http = null, Func<DateTimeOffset>? utcNow = null)
    {
        _options = options;
        _http = http ?? SharedHttp;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<IReadOnlyList<VoiceInfo>> ListVoicesAsync(CancellationToken ct = default)
    {
        if (!_options.IsConfigured)
            throw new SpeechException(SpeechErrorKind.NotConfigured,
                "还没有填写火山引擎 AccessKey 与 SecretKey，请到「设置 · 朗读」里填写。", "missing-volc-keys");

        var collected = new List<VolcRawSpeaker>();
        int maxPages = Math.Max(1, _options.MaxPages);
        for (int page = 1; page <= maxPages; page++)
        {
            var (speakers, total) = await FetchPageAsync(page, ct).ConfigureAwait(false);
            if (speakers.Count == 0) break;
            collected.AddRange(speakers);
            if (total > 0 && collected.Count >= total) break;
        }
        return BuildCatalogVoices(collected);
    }

    private async Task<(IReadOnlyList<VolcRawSpeaker> Speakers, int Total)> FetchPageAsync(int page, CancellationToken ct)
    {
        var query = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Action"] = _options.Action,
            ["Version"] = _options.Version,
        };
        string queryString = VolcOpenApiSigner.BuildQueryString(query);
        string payload = JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["ResourceIDs"] = new[] { _options.ResourceId },
            ["Page"] = page,
            ["Limit"] = _options.PageSize,
        });

        VolcSignature signature = VolcOpenApiSigner.Sign(
            _options.AccessKey, _options.SecretKey, _options.Host, _options.Service, _options.Region,
            "POST", "/", payload, query, _utcNow());

        using var message = new HttpRequestMessage(HttpMethod.Post, $"https://{_options.Host}/?{queryString}");
        message.Headers.Host = _options.Host;
        message.Headers.TryAddWithoutValidation("X-Date", signature.XDate);
        message.Headers.TryAddWithoutValidation("X-Content-Sha256", signature.XContentSha256);
        message.Headers.TryAddWithoutValidation("Authorization", signature.Authorization);
        message.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        string body;
        try
        {
            using var response = await _http.SendAsync(message, ct).ConfigureAwait(false);
            body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw MapHttpError((int)response.StatusCode, body);
        }
        catch (SpeechException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SpeechException(SpeechErrorKind.Network, "网络无法连接，请检查网络后重试", "timeout");
        }
        catch (HttpRequestException ex)
        {
            throw new SpeechException(SpeechErrorKind.Network, "网络无法连接，请检查网络后重试", ex.Message, ex);
        }

        return ParsePage(body);
    }

    private static (IReadOnlyList<VolcRawSpeaker> Speakers, int Total) ParsePage(string body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new SpeechException(SpeechErrorKind.Server, "请求失败，请稍后重试", "invalid-json: " + Truncate(body, 160), ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new SpeechException(SpeechErrorKind.Server, "请求失败，请稍后重试", "invalid-root");

            if (TryReadError(root, out string? code, out string? message))
                throw MapApiError(code, message);

            if (!root.TryGetProperty("Result", out var result) || result.ValueKind != JsonValueKind.Object)
                throw new SpeechException(SpeechErrorKind.Server, "请求失败，请稍后重试", "missing-result");

            int total = 0;
            if (result.TryGetProperty("Total", out var totalElement) && totalElement.ValueKind == JsonValueKind.Number
                && totalElement.TryGetInt32(out int parsedTotal))
                total = parsedTotal;

            var speakers = new List<VolcRawSpeaker>();
            if (result.TryGetProperty("Speakers", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    string id = (GetString(item, "VoiceType") ?? string.Empty).Trim();
                    if (id.Length == 0) continue;
                    speakers.Add(new VolcRawSpeaker(
                        id,
                        GetString(item, "Name") ?? id,
                        GetString(item, "Gender") ?? string.Empty,
                        GetString(item, "Age") ?? string.Empty,
                        ReadLanguages(item),
                        ReadCategories(item)));
                }
            }
            return (speakers, total);
        }
    }

    /// <summary>本地筛选 + 排序 + 生成 <see cref="VoiceInfo"/>（单档 seed-tts-3.0）。</summary>
    internal static IReadOnlyList<VoiceInfo> BuildCatalogVoices(IReadOnlyList<VolcRawSpeaker> raw)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var matched = new List<(VoiceInfo Voice, int SceneRank, int Order)>();
        for (int i = 0; i < raw.Count; i++)
        {
            var speaker = raw[i];
            if (!seen.Add(speaker.Id)) continue;
            if (!speaker.Languages.Any(l => string.Equals(l.Trim(), "zh", StringComparison.OrdinalIgnoreCase))) continue;

            string? scene = Scenes.FirstOrDefault(
                s => speaker.Categories.Any(c => string.Equals(c.Trim(), s, StringComparison.Ordinal)));
            if (scene is null) continue;

            VoiceGender gender = speaker.Gender.Trim() switch
            {
                "男" or "male" or "Male" => VoiceGender.Male,
                "女" or "female" or "Female" => VoiceGender.Female,
                _ => VoiceGender.Unspecified,
            };
            AgeGroup age = AgeGroups.Parse(speaker.Age);
            string name = CleanName(speaker.Name, speaker.Id);
            string description = BuildDescription(scene, gender, age);
            var voice = new VoiceInfo(
                speaker.Id,
                name,
                gender,
                description,
                age,
                SupportsTrial: true,
                TierId: DoubaoVoiceCatalog.TierId,
                MaxSampleRate: DoubaoVoiceCatalog.SampleRate);
            matched.Add((voice, Array.IndexOf(Scenes, scene), i));
        }

        return matched
            .OrderBy(x => x.SceneRank)
            .ThenBy(x => x.Order)
            .Select(x => x.Voice)
            .ToArray();
    }

    /// <summary>音色名去掉接口自带的后缀「 3.0」（如「擎苍 3.0」→「擎苍」）。</summary>
    internal static string CleanName(string? name, string fallbackId)
    {
        string value = (name ?? string.Empty).Trim();
        if (value.Length > 4 && value.EndsWith(" 3.0", StringComparison.Ordinal))
            value = value[..^4].TrimEnd();
        else if (value.Length > 4 && value.EndsWith("\u30003.0", StringComparison.Ordinal))
            value = value[..^4].TrimEnd();
        return value.Length > 0 ? value : fallbackId;
    }

    private static string BuildDescription(string scene, VoiceGender gender, AgeGroup age)
    {
        var parts = new List<string>(3) { scene };
        string genderText = gender switch
        {
            VoiceGender.Male => "男",
            VoiceGender.Female => "女",
            _ => string.Empty,
        };
        if (genderText.Length > 0) parts.Add(genderText);
        string ageText = AgeGroups.Label(age);
        if (ageText.Length > 0) parts.Add(ageText);
        return string.Join(" · ", parts);
    }

    private static IReadOnlyList<string> ReadLanguages(JsonElement speaker)
    {
        if (!speaker.TryGetProperty("Languages", out var languages) || languages.ValueKind != JsonValueKind.Array)
            return [];
        var values = new List<string>();
        foreach (var item in languages.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                if (item.GetString() is { Length: > 0 } text) values.Add(text);
            }
            else if (item.ValueKind == JsonValueKind.Object && GetString(item, "Language") is { Length: > 0 } language)
            {
                values.Add(language);
            }
        }
        return values;
    }

    private static IReadOnlyList<string> ReadCategories(JsonElement speaker)
    {
        if (!speaker.TryGetProperty("Categories", out var categories) || categories.ValueKind != JsonValueKind.Array)
            return [];
        var values = new List<string>();
        foreach (var entry in categories.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.String)
            {
                if (entry.GetString() is { Length: > 0 } text) values.Add(text);
            }
            else if (entry.ValueKind == JsonValueKind.Object
                     && entry.TryGetProperty("Categories", out var inner)
                     && inner.ValueKind == JsonValueKind.Array)
            {
                foreach (var name in inner.EnumerateArray())
                    if (name.ValueKind == JsonValueKind.String && name.GetString() is { Length: > 0 } text)
                        values.Add(text);
            }
        }
        return values;
    }

    private static bool TryReadError(JsonElement root, out string? code, out string? message)
    {
        code = null;
        message = null;
        if (root.ValueKind != JsonValueKind.Object) return false;

        JsonElement error = default;
        bool found = false;
        if (root.TryGetProperty("ResponseMetadata", out var meta) && meta.ValueKind == JsonValueKind.Object
            && meta.TryGetProperty("Error", out var metaError) && metaError.ValueKind == JsonValueKind.Object)
        {
            error = metaError;
            found = true;
        }
        else if (root.TryGetProperty("Error", out var upper) && upper.ValueKind == JsonValueKind.Object)
        {
            error = upper;
            found = true;
        }
        else if (root.TryGetProperty("error", out var lower) && lower.ValueKind == JsonValueKind.Object)
        {
            error = lower;
            found = true;
        }
        if (!found) return false;

        code = GetString(error, "Code") ?? GetString(error, "code");
        message = GetString(error, "Message") ?? GetString(error, "message");
        return code is not null || message is not null;
    }

    /// <summary>HTTP 非 2xx（OpenAPI 网关错误）：优先按状态码映射，其次按业务错误码。</summary>
    internal static SpeechException MapHttpError(int statusCode, string body)
    {
        string? code = null;
        string? message = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            TryReadError(document.RootElement, out code, out message);
        }
        catch (JsonException)
        {
            // 非 JSON 错误正文：只按状态码映射
        }

        string detail = string.IsNullOrEmpty(code)
            ? $"http {statusCode}: {Truncate(body.Trim(), 160)}"
            : $"{code}: {message}";

        return statusCode switch
        {
            401 => new SpeechException(SpeechErrorKind.Auth, "AccessKey 或 SecretKey 无效", detail),
            403 => new SpeechException(SpeechErrorKind.Auth, "账号没有语音合成权限", detail),
            429 => new SpeechException(SpeechErrorKind.RateLimited, "请求过于频繁，请稍后重试", detail),
            >= 500 => new SpeechException(SpeechErrorKind.Server, "服务暂时不可用，请稍后重试", detail),
            _ when !string.IsNullOrEmpty(code) => MapApiError(code, message),
            _ => new SpeechException(SpeechErrorKind.BadRequest, "请求失败，请稍后重试", detail),
        };
    }

    /// <summary>HTTP 200 但 ResponseMetadata 里带业务错误时的映射。</summary>
    internal static SpeechException MapApiError(string? code, string? message)
    {
        string normalized = (code ?? string.Empty).Trim().ToLowerInvariant();
        string detail = string.IsNullOrEmpty(message) ? (string.IsNullOrEmpty(code) ? "error" : code) : $"{code}: {message}";

        if (normalized.Contains("accesskey", StringComparison.Ordinal)
            || normalized.Contains("credential", StringComparison.Ordinal)
            || normalized.Contains("signature", StringComparison.Ordinal)
            || normalized.Contains("authorization", StringComparison.Ordinal))
            return new SpeechException(SpeechErrorKind.Auth, "AccessKey 或 SecretKey 无效", detail);
        if (normalized.Contains("accessdenied", StringComparison.Ordinal)
            || normalized.Contains("forbidden", StringComparison.Ordinal)
            || normalized.Contains("permission", StringComparison.Ordinal)
            || normalized.Contains("unauthorized", StringComparison.Ordinal))
            return new SpeechException(SpeechErrorKind.Auth, "账号没有语音合成权限", detail);
        if (normalized.Contains("limit", StringComparison.Ordinal)
            || normalized.Contains("throttl", StringComparison.Ordinal))
            return new SpeechException(SpeechErrorKind.RateLimited, "请求过于频繁，请稍后重试", detail);
        if (normalized.Contains("internal", StringComparison.Ordinal))
            return new SpeechException(SpeechErrorKind.Server, "服务暂时不可用，请稍后重试", detail);
        return new SpeechException(SpeechErrorKind.BadRequest, "请求失败，请稍后重试", detail);
    }

    private static string? GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string Truncate(string text, int max = 200)
        => text.Length <= max ? text : text[..max] + "…";
}
