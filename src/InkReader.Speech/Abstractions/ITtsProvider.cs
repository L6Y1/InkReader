namespace InkReader.Speech;

/// <summary>
/// 一次合成请求。<paramref name="SpeedPercent"/> 沿用界面的 -10～10 语速刻度；
/// <paramref name="Emotion"/> 为未标注 / 中性时平台应省略情感参数。
/// </summary>
public sealed record SynthesisRequest(
    string Text,
    string VoiceId,
    int SpeedPercent = 0,
    SpeechEmotion Emotion = SpeechEmotion.Unspecified,
    int EmotionIntensity = Emotions.DefaultIntensity);

/// <summary>合成结果。音频字节由播放器消费，缓存按请求内容哈希索引。</summary>
public sealed record SynthesizedAudio(byte[] Data, string ContentType);

/// <summary>
/// 语音合成平台。新增平台只需要实现本接口并注册到 <see cref="SpeechProviderRegistry"/>：
/// 播放器、缓存、视图模型和界面都只依赖这里，不出现平台判断。
/// </summary>
public interface ITtsProvider
{
    /// <summary>稳定标识，参与缓存键，不随显示名变化。</summary>
    string Id { get; }

    string DisplayName { get; }

    /// <summary>平台提供的音色目录。</summary>
    VoiceCatalog Catalog { get; }

    /// <summary>单次请求允许的最大字符数（中文按字计）。切片器用它决定断句上限。</summary>
    int MaxTextLength { get; }

    Task<SynthesizedAudio> SynthesizeAsync(SynthesisRequest request, CancellationToken ct = default);
}
