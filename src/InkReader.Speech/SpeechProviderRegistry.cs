namespace InkReader.Speech;

/// <summary>
/// 平台注册表。新增语音平台或分析服务 = 写一个实现 + 在这里注册一项，
/// 播放器、缓存、视图模型和界面都不需要改。
/// </summary>
public sealed class SpeechProviderRegistry
{
    private readonly Dictionary<string, ITtsProvider> _tts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ITextAnalysisProvider> _analysis = new(StringComparer.Ordinal);

    public SpeechProviderRegistry RegisterTts(ITtsProvider provider)
    {
        _tts[provider.Id] = provider;
        return this;
    }

    public SpeechProviderRegistry RegisterAnalysis(ITextAnalysisProvider provider)
    {
        _analysis[provider.Id] = provider;
        return this;
    }

    public IReadOnlyCollection<ITtsProvider> TtsProviders => _tts.Values;

    public IReadOnlyCollection<ITextAnalysisProvider> AnalysisProviders => _analysis.Values;

    /// <summary>按 Id 取平台；Id 为空或找不到时返回 <paramref name="fallback"/>，再不行取第一个注册项。</summary>
    public ITtsProvider? GetTts(string? id, ITtsProvider? fallback = null)
    {
        if (id is not null && _tts.TryGetValue(id, out var provider)) return provider;
        if (fallback is not null) return fallback;
        return _tts.Values.FirstOrDefault();
    }

    public ITextAnalysisProvider? GetAnalysis(string? id)
    {
        if (id is not null && _analysis.TryGetValue(id, out var provider)) return provider;
        return _analysis.Values.FirstOrDefault();
    }
}
