namespace InkReader.Speech;

/// <summary>
/// 朗读缓存：分析结果与合成音频都按内容哈希存放。
/// 键由调用方给出（含平台、音色、语速、文本），实现负责哈希与落盘。
/// </summary>
public interface ISpeechCache
{
    Task<byte[]?> GetAudioAsync(string key, CancellationToken ct = default);

    Task PutAudioAsync(string key, byte[] data, CancellationToken ct = default);

    Task<string?> GetAnalysisAsync(string key, CancellationToken ct = default);

    Task PutAnalysisAsync(string key, string json, CancellationToken ct = default);

    Task ClearAsync(CancellationToken ct = default);

    /// <summary>缓存占用的字节数，设置面板显示用。</summary>
    long GetSizeBytes();
}
