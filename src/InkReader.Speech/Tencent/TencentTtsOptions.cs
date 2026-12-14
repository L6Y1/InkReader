namespace InkReader.Speech.Tencent;

/// <summary>
/// 腾讯云语音合成（基础合成 TextToVoice）的连接参数。
/// 密钥只在这里被签名使用，不写日志、不进异常消息。
/// </summary>
public sealed record TencentTtsOptions(
    string SecretId,
    string SecretKey,
    string Region = "ap-guangzhou",
    string Host = "tts.tencentcloudapi.com",
    int SampleRate = 24000,
    string Codec = "mp3",
    int Volume = 0)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(SecretId) && !string.IsNullOrWhiteSpace(SecretKey);
}
