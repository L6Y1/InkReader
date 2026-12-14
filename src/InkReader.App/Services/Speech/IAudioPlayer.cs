namespace InkReader.App.Services.Speech;

/// <summary>
/// 播放一段音频并等到它播完。抽象出来是为了让朗读队列可以用假播放器测试
/// （真实播放依赖声卡，测试机上不一定有）。
/// </summary>
public interface IAudioPlayer : IDisposable
{
    bool IsPlaying { get; }

    /// <summary>播放并等到结束或被取消；取消时正常返回，不抛异常。</summary>
    Task PlayAsync(byte[] data, CancellationToken ct = default);

    void Pause();

    void Resume();

    /// <summary>停止当前播放，使进行中的 <see cref="PlayAsync"/> 返回。</summary>
    void Stop();
}
