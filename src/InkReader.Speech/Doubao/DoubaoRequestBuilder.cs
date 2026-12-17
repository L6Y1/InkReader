using System.Text.Json;

namespace InkReader.Speech.Doubao;

/// <summary>
/// 豆包 3.0 合成请求体的构造器：**对白情感扩展的唯一入口**。
///
/// 请求对象 <see cref="SynthesisRequest"/> 已经带着 <c>Emotion</c> 与 <c>EmotionIntensity</c>，
/// 音频缓存键也已经按有效情感区分；本期只做纯文本合成，所以这里：
/// <list type="bullet">
/// <item><see cref="BuildText"/> 原样返回文本（将来可在这里包行内情感标签或改写文本）；</item>
/// <item><see cref="BuildVoiceSettings"/> 只写 <c>speed</c>（将来可在这里加 <c>instructions</c> 等）；</item>
/// <item><see cref="EnableInlineTag"/> 固定为 false（不发送行内情感标签，显式关掉接口默认值）。</item>
/// </list>
/// 后续接入对白情感时只改这个类（及其子类 / 测试），provider 只负责传输、流解析与错误映射。
/// </summary>
public class DoubaoRequestBuilder
{
    /// <summary>送入接口的合成文本。本期纯文本：原样返回。</summary>
    public virtual string BuildText(SynthesisRequest request) => request.Text;

    /// <summary>接口的 <c>voice_settings</c>。本期只包含语速。</summary>
    public virtual Dictionary<string, object?> BuildVoiceSettings(SynthesisRequest request)
        => new(StringComparer.Ordinal)
        {
            ["speed"] = DoubaoSpeechSpeed.Map(request.SpeedPercent),
        };

    /// <summary>是否启用行内情感标签。豆包接口默认开启，本期显式关闭。</summary>
    public virtual bool EnableInlineTag => false;

    /// <summary>组装完整请求体（JSON）。</summary>
    public virtual string BuildPayload(SynthesisRequest request, DoubaoSeedTtsOptions options)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["text"] = BuildText(request),
            ["model_id"] = options.ModelId,
            ["output_format"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["format"] = options.OutputFormat,
                ["sample_rate"] = options.SampleRate,
                ["bit_rate"] = options.BitRate,
            },
            ["voice_settings"] = BuildVoiceSettings(request),
            ["enable_inline_tag"] = EnableInlineTag,
        };
        return JsonSerializer.Serialize(payload);
    }
}
