using System.Text.Json;

namespace InkReader.Speech;

/// <summary>
/// 朗读服务的组合入口：分析 → 脚本 → 切片 → 合成，中间结果走缓存。
///
/// 这里没有任何平台分支：平台能力来自注入的 <see cref="ITtsProvider"/> 与
/// <see cref="ITextAnalysisProvider"/>，新增平台只改注册，不改本类。
/// </summary>
public sealed class SpeechServices
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public SpeechServices(ITtsProvider tts, ITextAnalysisProvider? analysis, ISpeechCache cache)
    {
        Tts = tts;
        Analysis = analysis;
        Cache = cache;
    }

    public ITtsProvider Tts { get; }

    public ITextAnalysisProvider? Analysis { get; }

    public ISpeechCache Cache { get; }

    /// <summary>按当前平台上限构造切片器。</summary>
    public SpeechScriptBuilder CreateBuilder() => new(Tts.Catalog, Tts.MaxTextLength);

    /// <summary>
    /// 取一章的朗读脚本。未配置分析服务时整章作为旁白；
    /// 分析服务的非业务异常（网络抖动、返回乱码）降级为整章旁白，避免朗读完全不可用。
    /// </summary>
    public async Task<SpeechScript> GetScriptAsync(
        string chapterText,
        IReadOnlyList<string> knownRoles,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(chapterText)) return SpeechScript.NarrateOnly(string.Empty);
        if (Analysis is null) return SpeechScript.NarrateOnly(chapterText);

        string key = $"analysis|{Analysis.Id}|{chapterText}";
        string? cached = await Cache.GetAnalysisAsync(key, ct).ConfigureAwait(false);
        if (cached is not null && TryReadCached(cached) is { } fromCache)
            return fromCache;

        SpeechScript script;
        try
        {
            script = await Analysis.AnalyzeAsync(new AnalysisRequest(chapterText, knownRoles), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SpeechException ex) when (ex.Kind != SpeechErrorKind.Analysis)
        {
            throw;
        }
        catch (Exception)
        {
            // 分析失败不阻塞朗读：退化成旁白单音色
            return SpeechScript.NarrateOnly(chapterText);
        }

        if (script.Segments.Count == 0) script = SpeechScript.NarrateOnly(chapterText);
        await Cache.PutAnalysisAsync(key, JsonSerializer.Serialize(ToCached(script), JsonOptions), ct)
            .ConfigureAwait(false);
        return script;
    }

    /// <summary>合成一句（不带情感，试听 / 旁白 / 旧调用方沿用）。</summary>
    public Task<SynthesizedAudio> GetAudioAsync(
        string text,
        string voiceId,
        int speedPercent,
        CancellationToken ct = default)
        => GetAudioAsync(text, voiceId, speedPercent, SpeechEmotion.Unspecified, Emotions.DefaultIntensity, ct);

    /// <summary>
    /// 合成一句（可带对白情感）；命中缓存直接返回音频字节。
    /// 情感有效（非未标注 / 中性）时缓存键追加情感类别与强度，中性句沿用旧键。
    /// </summary>
    public async Task<SynthesizedAudio> GetAudioAsync(
        string text,
        string voiceId,
        int speedPercent,
        SpeechEmotion emotion,
        int emotionIntensity = Emotions.DefaultIntensity,
        CancellationToken ct = default)
    {
        int intensity = Emotions.ClampIntensity(emotionIntensity);
        string key = AudioCacheKey(Tts.Id, text, voiceId, speedPercent, emotion, intensity);
        byte[]? cached = await Cache.GetAudioAsync(key, ct).ConfigureAwait(false);
        if (cached is { Length: > 0 }) return new SynthesizedAudio(cached, "audio/mpeg");

        var audio = await Tts.SynthesizeAsync(
                new SynthesisRequest(text, voiceId, speedPercent, emotion, intensity), ct)
            .ConfigureAwait(false);
        if (audio.Data.Length > 0)
            await Cache.PutAudioAsync(key, audio.Data, ct).ConfigureAwait(false);
        return audio;
    }

    /// <summary>音频缓存键：中性 / 未标注与旧键一致；有效情感追加 emotion 与强度。</summary>
    internal static string AudioCacheKey(
        string ttsId, string text, string voiceId, int speedPercent, SpeechEmotion emotion, int intensity)
    {
        string key = $"audio|{ttsId}|{voiceId}|{speedPercent}|{text}";
        if (!Emotions.IsExpressive(emotion)) return key;
        return $"{key}|emotion:{emotion.ToString().ToLowerInvariant()}:{Emotions.ClampIntensity(intensity)}";
    }

    // ---- 缓存里的 DTO：用数组而不是只读接口，避免反序列化时依赖集合类型的推断 ----
    // 年龄在缓存里仍写中文字符串：改过类型之后，早先缓存的分析结果还能直接读出来，不用重新花钱分析。
    // 情感在缓存里写中文标签；旧缓存没有这两个字段时按未标注 / 100 读回。

    private sealed record CachedRole(string Name, RoleGender Gender, string? AgeGroup);

    private sealed record CachedSegment(
        string Speaker,
        string Text,
        int ChapterOffset,
        string? Emotion = null,
        int? EmotionIntensity = null);

    private sealed record CachedScript(CachedRole[] Roles, CachedSegment[] Segments);

    private static CachedScript ToCached(SpeechScript script) => new(
        script.Roles.Select(r => new CachedRole(r.Name, r.Gender, AgeGroups.Label(r.Age))).ToArray(),
        script.Segments.Select(s => new CachedSegment(
            s.Speaker, s.Text, s.ChapterOffset,
            Emotions.IsExpressive(s.Emotion) || s.Emotion == SpeechEmotion.Neutral ? Emotions.Label(s.Emotion) : null,
            Emotions.IsExpressive(s.Emotion) ? Emotions.ClampIntensity(s.EmotionIntensity) : null)).ToArray());

    private static SpeechScript? TryReadCached(string json)
    {
        try
        {
            var cached = JsonSerializer.Deserialize<CachedScript>(json, JsonOptions);
            if (cached?.Segments is not { Length: > 0 }) return null;
            return new SpeechScript(
                cached.Roles?.Select(r => new SpeechRole(r.Name, r.Gender, AgeGroups.Parse(r.AgeGroup))).ToArray() ?? [],
                cached.Segments.Select(s =>
                {
                    var emotion = Emotions.Parse(s.Emotion);
                    return new SpeechSegment(
                        s.Speaker,
                        s.Text,
                        s.ChapterOffset,
                        emotion,
                        Emotions.IsExpressive(emotion)
                            ? Emotions.ClampIntensity(s.EmotionIntensity ?? Emotions.DefaultIntensity)
                            : Emotions.DefaultIntensity);
                }).ToArray());
        }
        catch (JsonException)
        {
            return null;   // 缓存格式变了：当作未命中重新分析
        }
    }
}
