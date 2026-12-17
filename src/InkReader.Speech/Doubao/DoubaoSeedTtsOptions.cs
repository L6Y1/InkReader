namespace InkReader.Speech.Doubao;

/// <summary>
/// 豆包 3.0 语音合成的连接参数。API Key 只放进 <c>X-Api-Key</c> 请求头，
/// 不写日志、不进异常消息。
/// </summary>
public sealed record DoubaoSeedTtsOptions(
    string ApiKey,
    string Host = "voice.cn-beijing.volces.com",
    string ModelId = "doubao-seed-tts-3.0",
    string OutputFormat = "mp3",
    int SampleRate = 24000,
    int BitRate = 64000)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
}
