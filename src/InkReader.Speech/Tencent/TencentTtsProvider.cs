using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace InkReader.Speech.Tencent;

/// <summary>
/// 腾讯云基础语音合成（TextToVoice）的实现。
///
/// 只做「一次请求合成一段」：切片、排队、缓存都在上层。单次中文上限 150 字，
/// 超限在本地就报错，不发请求（省一次往返，也避免计费）。
/// </summary>
public sealed class TencentTtsProvider : ITtsProvider
{
    /// <summary>接口要求 Content-Type 与签名里的 canonical header 完全一致。</summary>
    private const string ContentType = "application/json; charset=utf-8";

    private const string Action = "TextToVoice";
    private const string Version = "2019-08-23";
    private const string Service = "tts";

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(40) };

    private readonly TencentTtsOptions _options;
    private readonly HttpClient _http;

    /// <summary>已确认不接受情感参数的音色：之后对该音色直接不带情感，避免每次朗读都失败一次再重试。</summary>
    private readonly ConcurrentDictionary<string, byte> _emotionUnsupported = new(StringComparer.Ordinal);

    public TencentTtsProvider(TencentTtsOptions options, HttpClient? http = null)
    {
        _options = options;
        _http = http ?? SharedHttp;
        Catalog = TencentVoiceCatalog.Create();
    }

    public string Id => TencentVoiceCatalog.ProviderId;

    public string DisplayName => "腾讯云 · 超自然 2.0";

    public VoiceCatalog Catalog { get; }

    /// <summary>基础合成接口的中文上限。</summary>
    public int MaxTextLength => 150;

    public async Task<SynthesizedAudio> SynthesizeAsync(SynthesisRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Text)) return new SynthesizedAudio([], "audio/mpeg");
        if (request.Text.Length > MaxTextLength)
            throw new SpeechException(SpeechErrorKind.TextTooLong,
                $"这一段有 {request.Text.Length} 字，超过平台单次上限 {MaxTextLength} 字。",
                "local-check");
        if (!_options.IsConfigured)
            throw new SpeechException(SpeechErrorKind.NotConfigured,
                "还没有填写腾讯云密钥，请到「设置 · 朗读」里填写。", "missing-secret");

        int voiceType = ParseVoiceType(request.VoiceId);
        // 采样率取小：精品音色最高只支持 16k，不能沿用设置里的 24k，否则会被平台拒绝
        int sampleRate = Math.Min(_options.SampleRate, Catalog.Find(request.VoiceId)?.MaxSampleRate ?? _options.SampleRate);

        // 腾讯云 EmotionCategory 仅多情感音色支持：先带情感请求；平台明确报情感参数不合法时
        // 去掉情感重试一次并记住该音色，朗读不中断，后续同一音色不再反复失败。
        bool sendEmotion = TencentEmotionCategory(request.Emotion) is not null
                           && !_emotionUnsupported.ContainsKey(request.VoiceId);
        while (true)
        {
            string payload = BuildPayload(request, voiceType, sampleRate, sendEmotion);
            try
            {
                return await SendAsync(payload, request, ct).ConfigureAwait(false);
            }
            catch (SpeechException ex) when (sendEmotion
                                             && ex.Kind is SpeechErrorKind.BadRequest or SpeechErrorKind.Server
                                             && IsEmotionRejected(ex.Detail))
            {
                _emotionUnsupported.TryAdd(request.VoiceId, 0);
                sendEmotion = false;
            }
        }
    }

    /// <summary>情感枚举 → 腾讯云 EmotionCategory；未标注 / 中性返回 null（不提交情感参数）。</summary>
    internal static string? TencentEmotionCategory(SpeechEmotion emotion) => emotion switch
    {
        SpeechEmotion.Happy => "happy",
        SpeechEmotion.Sad => "sad",
        SpeechEmotion.Angry => "angry",
        SpeechEmotion.Fear => "fear",
        SpeechEmotion.Disgusted => "disgusted",
        SpeechEmotion.Surprised => "amaze",
        SpeechEmotion.Peaceful => "peaceful",
        SpeechEmotion.Excited => "exciting",
        SpeechEmotion.Coquettish => "sajiao",
        SpeechEmotion.Tsundere => "aojiao",
        _ => null,
    };

    internal static bool IsEmotionRejected(string? detail)
        => !string.IsNullOrEmpty(detail)
           && (detail.Contains("Emotion", StringComparison.OrdinalIgnoreCase)
               || detail.Contains("情感", StringComparison.Ordinal));

    private string BuildPayload(SynthesisRequest request, int voiceType, int sampleRate, bool includeEmotion)
    {
        var payload = new Dictionary<string, object?>
        {
            ["Text"] = request.Text,
            ["SessionId"] = Guid.NewGuid().ToString("N"),
            ["VoiceType"] = voiceType,
            ["Volume"] = _options.Volume,
            ["Speed"] = MapSpeed(request.SpeedPercent),
            ["SampleRate"] = sampleRate,
            ["Codec"] = _options.Codec,
            ["PrimaryLanguage"] = 1,
            ["ModelType"] = 1,
        };
        if (includeEmotion && TencentEmotionCategory(request.Emotion) is { } category)
        {
            payload["EmotionCategory"] = category;
            payload["EmotionIntensity"] = Emotions.ClampIntensity(request.EmotionIntensity);
        }
        return JsonSerializer.Serialize(payload);
    }

    private async Task<SynthesizedAudio> SendAsync(string payload, SynthesisRequest request, CancellationToken ct)
    {
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string authorization = TencentTc3Signer.Authorization(
            _options.SecretId, _options.SecretKey, _options.Host, Service, Action,
            payload, timestamp, ContentType);

        using var message = new HttpRequestMessage(HttpMethod.Post, $"https://{_options.Host}/");
        message.Headers.Host = _options.Host;
        message.Headers.TryAddWithoutValidation("Authorization", authorization);
        message.Headers.TryAddWithoutValidation("X-TC-Action", Action);
        message.Headers.TryAddWithoutValidation("X-TC-Version", Version);
        message.Headers.TryAddWithoutValidation("X-TC-Timestamp", timestamp.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(_options.Region))
            message.Headers.TryAddWithoutValidation("X-TC-Region", _options.Region);
        message.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        string body;
        try
        {
            using var response = await _http.SendAsync(message, ct).ConfigureAwait(false);
            body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new SpeechException(SpeechErrorKind.Server,
                    "语音合成服务暂时不可用，请稍后重试。",
                    $"http {(int)response.StatusCode} {Truncate(body)}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SpeechException(SpeechErrorKind.Network, "语音合成请求超时，请检查网络后重试。", "timeout");
        }
        catch (HttpRequestException ex)
        {
            throw new SpeechException(SpeechErrorKind.Network, "网络连接失败，请检查网络后重试。", ex.Message, ex);
        }

        string? tierName = Catalog.TierOf(request.VoiceId)?.Name;
        return ParseBody(body, tierName);
    }

    /// <summary>语速刻度 -10～10 线性映射到接口的 -2～2（接口默认 0）。</summary>
    internal static double MapSpeed(int speedPercent)
    {
        double clamped = Math.Clamp(speedPercent, -10, 10) * 0.2;
        return Math.Round(clamped, 1);
    }

    private static int ParseVoiceType(string voiceId)
    {
        if (int.TryParse(voiceId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value > 0)
            return value;
        throw new SpeechException(SpeechErrorKind.BadRequest,
            "当前音色不可用，请在朗读面板里重新选择。", $"voice={voiceId}");
    }

    private static SynthesizedAudio ParseBody(string body, string? tierName = null)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new SpeechException(SpeechErrorKind.Server, "语音合成服务返回了无法识别的内容。",
                Truncate(body), ex);
        }

        using (document)
        {
            if (!document.RootElement.TryGetProperty("Response", out var response))
                throw new SpeechException(SpeechErrorKind.Server, "语音合成服务返回了无法识别的内容。",
                    Truncate(body));

            if (response.TryGetProperty("Error", out var error))
            {
                string code = error.TryGetProperty("Code", out var c) ? c.GetString() ?? string.Empty : string.Empty;
                string message = error.TryGetProperty("Message", out var m) ? m.GetString() ?? string.Empty : string.Empty;
                throw MapError(code, message, tierName);
            }

            if (!response.TryGetProperty("Audio", out var audio) || audio.GetString() is not { Length: > 0 } base64)
                throw new SpeechException(SpeechErrorKind.Server, "语音合成没有返回音频，请重试。", Truncate(body));

            byte[] data;
            try
            {
                data = Convert.FromBase64String(base64);
            }
            catch (FormatException ex)
            {
                throw new SpeechException(SpeechErrorKind.Server, "语音合成返回的音频数据损坏。", "base64", ex);
            }
            return new SynthesizedAudio(data, "audio/mpeg");
        }
    }

    /// <summary>
    /// 错误码 → 用户能看懂的提示。原始码只进 Detail（写崩溃日志）。
    /// <paramref name="tierName"/> 是本次请求所用音色的档位名（如「精品」），额度类错误要拿它点名哪一档没钱了。
    /// </summary>
    internal static SpeechException MapError(string code, string message, string? tierName = null)
    {
        string detail = string.IsNullOrEmpty(message) ? code : $"{code}: {message}";
        if (code.Contains("TextTooLong", StringComparison.OrdinalIgnoreCase))
            return new SpeechException(SpeechErrorKind.TextTooLong, "这一段太长，已超过平台单次上限。", detail);
        if (code.Contains("AuthFailure", StringComparison.OrdinalIgnoreCase)
            || code.Contains("Signature", StringComparison.OrdinalIgnoreCase)
            || code.Contains("SecretId", StringComparison.OrdinalIgnoreCase)
            || code.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase))
            return new SpeechException(SpeechErrorKind.Auth, "腾讯云密钥无效或已过期，请到设置里重新填写。", detail);
        if (code.Contains("LimitExceeded", StringComparison.OrdinalIgnoreCase)
            || code.Contains("RequestLimit", StringComparison.OrdinalIgnoreCase))
            return new SpeechException(SpeechErrorKind.RateLimited, "请求太频繁，稍等几秒再试。", detail);
        if (code.Contains("ResourceInsufficient", StringComparison.OrdinalIgnoreCase)
            || code.Contains("NoFreeAmount", StringComparison.OrdinalIgnoreCase)
            || code.Contains("ResourceUnavailable", StringComparison.OrdinalIgnoreCase)
            || code.Contains("UserNotRegistered", StringComparison.OrdinalIgnoreCase))
        {
            string text = string.IsNullOrEmpty(tierName)
                ? "腾讯云账户余额不足或尚未开通语音合成服务。"
                : $"「{tierName}」档的额度用完了（免费额度或资源包）。可在「设置 · 朗读 › 音色档位」换一档，或到腾讯云控制台续购。";
            return new SpeechException(SpeechErrorKind.Quota, text, detail);
        }
        if (code.Contains("InvalidParameter", StringComparison.OrdinalIgnoreCase))
            return new SpeechException(SpeechErrorKind.BadRequest, "语音合成参数不合法，请换一个音色再试。", detail);
        return new SpeechException(SpeechErrorKind.Server, "语音合成失败，请稍后重试。", detail);
    }

    private static string Truncate(string text, int max = 200)
        => text.Length <= max ? text : text[..max] + "…";
}
