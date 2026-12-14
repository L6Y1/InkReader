namespace InkReader.Speech.Analysis;

/// <summary>
/// OpenAI 兼容接口的连接参数。混元、DeepSeek、Kimi 和自建 vLLM 都是同一套请求格式，
/// 只要换 <see cref="BaseUrl"/> 与 <see cref="Model"/>。
/// </summary>
public sealed record OpenAiCompatibleOptions(
    string BaseUrl,
    string ApiKey,
    string Model,
    int MaxTokens = 8192)
{
    public bool IsConfigured
        => !string.IsNullOrWhiteSpace(BaseUrl)
           && !string.IsNullOrWhiteSpace(ApiKey)
           && !string.IsNullOrWhiteSpace(Model);
}
