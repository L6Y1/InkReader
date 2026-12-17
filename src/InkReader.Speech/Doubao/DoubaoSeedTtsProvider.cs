using System.Text;
using System.Text.Json;

namespace InkReader.Speech.Doubao;

/// <summary>
/// 豆包 3.0（Seed TTS 3.0）单向流式 HTTP 合成接口的实现。
///
/// 只做「一次请求合成一段」：切片、排队、缓存都在上层。单次上限 10000 字符，超限在本地就报错，
/// 不发请求。响应是 JSONL 事件流（ready / audio / alignment / final / error），逐行读取，
/// 把所有 audio 片段的 Base64 解码后按序拼接；必须读到 <c>final</c> 才算完整音频，
/// 流中途断开按网络错误处理（可重试）。对白情感不在这里处理——那是 <see cref="DoubaoRequestBuilder"/> 的职责。
/// </summary>
public sealed class DoubaoSeedTtsProvider : ITtsProvider
{
    private const string FinalClosed = "TTS_STREAM_FINAL_REASON_CLOSED";

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(60) };

    private readonly DoubaoSeedTtsOptions _options;
    private readonly HttpClient _http;
    private readonly DoubaoRequestBuilder _builder;

    public DoubaoSeedTtsProvider(
        DoubaoSeedTtsOptions options,
        VoiceCatalog? catalog = null,
        HttpClient? http = null,
        DoubaoRequestBuilder? requestBuilder = null)
    {
        _options = options;
        _http = http ?? SharedHttp;
        _builder = requestBuilder ?? new DoubaoRequestBuilder();
        Catalog = catalog ?? DoubaoVoiceCatalog.Create();
    }

    public string Id => DoubaoVoiceCatalog.ProviderId;

    public string DisplayName => DoubaoVoiceCatalog.DisplayName;

    public VoiceCatalog Catalog { get; }

    public int MaxTextLength => DoubaoVoiceCatalog.MaxTextLength;

    public async Task<SynthesizedAudio> SynthesizeAsync(SynthesisRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Text)) return new SynthesizedAudio([], "audio/mpeg");
        if (request.Text.Length > MaxTextLength)
            throw new SpeechException(SpeechErrorKind.TextTooLong,
                $"这一段有 {request.Text.Length} 字，超过平台单次上限 {MaxTextLength} 字。",
                "local-check");
        if (!_options.IsConfigured)
            throw new SpeechException(SpeechErrorKind.NotConfigured,
                "还没有填写火山引擎豆包 3.0 的 API Key，请到「设置 · 朗读」里填写。", "missing-api-key");
        if (string.IsNullOrWhiteSpace(request.VoiceId))
            throw new SpeechException(SpeechErrorKind.BadRequest,
                "当前音色不可用，请在朗读面板里重新选择。", "voice=empty");

        string payload = _builder.BuildPayload(request, _options);
        string url = $"https://{_options.Host}/api/v3/text-to-speech/{Uri.EscapeDataString(request.VoiceId)}/streaming";

        using var message = new HttpRequestMessage(HttpMethod.Post, url);
        message.Headers.TryAddWithoutValidation("X-Api-Key", _options.ApiKey);
        message.Headers.TryAddWithoutValidation("X-Request-Id", Guid.NewGuid().ToString("N"));
        message.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        try
        {
            using var response = await _http
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                throw MapHttpError((int)response.StatusCode, body);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return await ReadStreamAsync(reader, ct).ConfigureAwait(false);
        }
        catch (SpeechException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SpeechException(SpeechErrorKind.Network, "语音合成请求超时，请检查网络后重试。", "timeout");
        }
        catch (HttpRequestException ex)
        {
            throw new SpeechException(SpeechErrorKind.Network, "网络连接失败，请检查网络后重试。", ex.Message, ex);
        }
        catch (IOException ex)
        {
            throw new SpeechException(SpeechErrorKind.Network, "语音合成连接中断，音频不完整，请重试。", ex.Message, ex);
        }
    }

    /// <summary>逐行读 JSONL 事件流：audio 解码拼接，error 立即抛出，收到 final 才算完整。</summary>
    private static async Task<SynthesizedAudio> ReadStreamAsync(StreamReader reader, CancellationToken ct)
    {
        using var audio = new MemoryStream();
        bool finished = false;

        while (true)
        {
            string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) break;
            line = line.Trim();
            if (line.Length == 0) continue;

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line);
            }
            catch (JsonException ex)
            {
                throw new SpeechException(SpeechErrorKind.Server, "语音合成服务返回了无法识别的内容。",
                    Truncate(line), ex);
            }

            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new SpeechException(SpeechErrorKind.Server, "语音合成服务返回了无法识别的内容。", Truncate(line));

                string? eventName = GetString(root, "event");
                switch (eventName)
                {
                    case "audio":
                        AppendAudio(root, audio);
                        break;
                    case "error":
                        throw MapStreamError(root);
                    case "final":
                        finished = IsStreamComplete(root);
                        if (!finished)
                            throw new SpeechException(SpeechErrorKind.Network, "语音合成连接中断，音频不完整，请重试。",
                                $"final:{GetString(root, "reason") ?? "unknown"}");
                        break;
                    default:
                        // ready / alignment 以及未来新增的事件：忽略
                        break;
                }
            }

            if (finished) break;
        }

        if (!finished)
            throw new SpeechException(SpeechErrorKind.Network, "语音合成连接中断，音频不完整，请重试。",
                "stream-ended-without-final");
        if (audio.Length == 0)
            throw new SpeechException(SpeechErrorKind.Server, "语音合成没有返回音频，请重试。", "empty-audio");
        return new SynthesizedAudio(audio.ToArray(), "audio/mpeg");
    }

    private static void AppendAudio(JsonElement root, MemoryStream audio)
    {
        string? base64 = GetString(root, "audio");
        if (string.IsNullOrEmpty(base64)) return;
        byte[] chunk;
        try
        {
            chunk = Convert.FromBase64String(base64);
        }
        catch (FormatException ex)
        {
            throw new SpeechException(SpeechErrorKind.Server, "语音合成返回的音频数据损坏。", "base64", ex);
        }
        audio.Write(chunk, 0, chunk.Length);
    }

    private static bool IsStreamComplete(JsonElement root)
    {
        bool isFinal = true;
        if (root.TryGetProperty("is_final", out var flag))
        {
            isFinal = flag.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => true,
            };
        }
        string? reason = GetString(root, "reason");
        bool reasonOk = string.IsNullOrEmpty(reason) || string.Equals(reason, FinalClosed, StringComparison.Ordinal);
        return isFinal && reasonOk;
    }

    private static SpeechException MapStreamError(JsonElement root)
    {
        ReadErrorFields(root, out string? code, out string? type, out string? message);
        return MapError(code, type, 0, message);
    }

    internal static SpeechException MapHttpError(int statusCode, string body)
    {
        string? code = null;
        string? type = null;
        string? message = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            ReadErrorFields(document.RootElement, out code, out type, out message);
        }
        catch (JsonException)
        {
            // 非 JSON 错误正文：只按状态码映射，正文片段只进 Detail
        }
        if (code is null && type is null && message is null)
            message = Truncate(body.Trim(), 160);
        return MapError(code, type, statusCode, message);
    }

    /// <summary>
    /// 错误码 → 用户能看懂的提示。按 <c>code</c> 判断（其次 <c>type</c>，最后 HTTP 状态兜底），
    /// 不看 <c>message</c> 文案；原始码只进 Detail（写崩溃日志）。
    /// </summary>
    internal static SpeechException MapError(string? code, string? type, int statusCode, string? message = null)
    {
        string normalizedCode = (code ?? string.Empty).Trim().ToLowerInvariant();
        string normalizedType = (type ?? string.Empty).Trim().ToLowerInvariant();
        string detail = BuildDetail(code, type, statusCode, message);

        if (normalizedCode == "text_too_long")
            return new SpeechException(SpeechErrorKind.TextTooLong, "这一段太长，已超过平台单次上限。", detail);

        if (normalizedCode is "invalid_api_key" or "missing_api_key" or "invalid_authorization_header" or "unauthorized"
            || normalizedType == "authentication_error")
            return new SpeechException(SpeechErrorKind.Auth, "豆包 3.0 的 API Key 无效或已过期，请到设置里重新填写。", detail);

        if (normalizedCode == "insufficient_credits" || normalizedType == "payment_required")
            return new SpeechException(SpeechErrorKind.Quota, "火山引擎账户余额不足或尚未开通语音合成服务，请到火山引擎控制台检查。", detail);

        if (normalizedCode is "forbidden" or "insufficient_permissions" or "voice_access_denied" or "model_access_denied"
            || normalizedType == "authorization_error")
            return new SpeechException(SpeechErrorKind.Auth, "当前账号没有使用该音色或语音合成服务的权限，请到火山引擎控制台检查。", detail);

        if (normalizedCode is "voice_not_found" or "model_not_found" or "pronunciation_dictionary_not_found"
            || normalizedType == "not_found")
            return new SpeechException(SpeechErrorKind.BadRequest, "当前音色不可用，请在朗读面板里重新选择。", detail);

        if (normalizedCode is "rate_limit_exceeded" or "concurrent_limit_exceeded" || normalizedType == "rate_limit_error")
            return new SpeechException(SpeechErrorKind.RateLimited, "请求过于频繁，请稍后重试。", detail);

        if (normalizedCode == "internal_error" || normalizedType == "internal_error")
            return new SpeechException(SpeechErrorKind.Server, "语音合成服务暂时不可用，请稍后重试。", detail);

        if (normalizedType is "validation_error" or "invalid_request")
            return new SpeechException(SpeechErrorKind.BadRequest, "语音合成参数不合法，请换一个音色再试。", detail);

        // 没有可识别的 code / type 时按 HTTP 状态兜底
        return statusCode switch
        {
            400 or 404 or 413 or 422 => new SpeechException(SpeechErrorKind.BadRequest, "语音合成参数不合法，请换一个音色再试。", detail),
            401 or 403 => new SpeechException(SpeechErrorKind.Auth, "豆包 3.0 的 API Key 无效或已过期，请到设置里重新填写。", detail),
            402 => new SpeechException(SpeechErrorKind.Quota, "火山引擎账户余额不足或尚未开通语音合成服务，请到火山引擎控制台检查。", detail),
            429 => new SpeechException(SpeechErrorKind.RateLimited, "请求过于频繁，请稍后重试。", detail),
            _ => new SpeechException(SpeechErrorKind.Server, "语音合成服务暂时不可用，请稍后重试。", detail),
        };
    }

    /// <summary>从错误响应 / 事件里取 code / type / message：兼容流式 error 事件与 OpenAPI 风格错误体。</summary>
    private static void ReadErrorFields(JsonElement root, out string? code, out string? type, out string? message)
    {
        code = null;
        type = null;
        message = null;
        if (root.ValueKind != JsonValueKind.Object) return;

        JsonElement source = root;
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            source = error;
        else if (root.TryGetProperty("Error", out var upper) && upper.ValueKind == JsonValueKind.Object)
            source = upper;
        else if (root.TryGetProperty("ResponseMetadata", out var meta) && meta.ValueKind == JsonValueKind.Object
                 && meta.TryGetProperty("Error", out var metaError) && metaError.ValueKind == JsonValueKind.Object)
            source = metaError;

        code = GetString(source, "code") ?? GetString(source, "Code");
        type = GetString(source, "type") ?? GetString(source, "Type");
        message = GetString(source, "message") ?? GetString(source, "Message");
    }

    private static string BuildDetail(string? code, string? type, int statusCode, string? message)
    {
        string head = (code ?? string.Empty).Trim();
        string typeText = (type ?? string.Empty).Trim();
        if (head.Length == 0) head = typeText;
        else if (typeText.Length > 0 && !string.Equals(head, typeText, StringComparison.OrdinalIgnoreCase))
            head = $"{head} ({typeText})";
        if (head.Length == 0) head = statusCode > 0 ? $"http {statusCode}" : "error";
        string body = Truncate((message ?? string.Empty).Trim(), 160);
        return body.Length == 0 ? head : $"{head}: {body}";
    }

    private static string? GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string Truncate(string text, int max = 200)
        => text.Length <= max ? text : text[..max] + "…";
}
