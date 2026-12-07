using System.Speech.Synthesis;

namespace InkReader.App.Services;

/// <summary>
/// TTS 朗读服务（System.Speech 离线合成，免费）。
/// SpeakUntilEndAsync 返回即一段念完（或被取消）；由调用方翻页后喂下一段实现连续朗读。
/// </summary>
public sealed class TtsService : IDisposable
{
    private readonly SpeechSynthesizer _synth = new();

    public TtsService()
    {
        _synth.SetOutputToDefaultAudioDevice();
    }

    /// <summary>语速 -10（慢）～10（快）。</summary>
    public int Rate { get => _synth.Rate; set => _synth.Rate = Math.Clamp(value, -10, 10); }

    /// <summary>音量 0～100。</summary>
    public int Volume { get => _synth.Volume; set => _synth.Volume = Math.Clamp(value, 0, 100); }

    public bool IsPaused => _synth.State == SynthesizerState.Paused;
    public bool IsSpeaking => _synth.State == SynthesizerState.Speaking;

    /// <summary>
    /// 朗读一段文本；完成（或取消/停止）时返回 Task。
    /// 已暂停状态下会先恢复，保证调用方状态机简单。
    /// </summary>
    public Task SpeakUntilEndAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;
        if (_synth.State == SynthesizerState.Paused) _synth.Resume();

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? sender, SpeakCompletedEventArgs e)
        {
            _synth.SpeakCompleted -= Handler;
            tcs.TrySetResult(); // 正常念完与 StopAll 取消都走这里
        }
        _synth.SpeakCompleted += Handler;

        if (ct.CanBeCanceled)
        {
            ct.Register(() =>
            {
                _synth.SpeakAsyncCancelAll();
                tcs.TrySetResult();
            });
        }

        _synth.SpeakAsync(text);
        return tcs.Task;
    }

    public void Pause() { if (_synth.State == SynthesizerState.Speaking) _synth.Pause(); }

    public void Resume() { if (_synth.State == SynthesizerState.Paused) _synth.Resume(); }

    /// <summary>停止当前朗读并清空队列（触发 SpeakCompleted，使进行中的 SpeakUntilEndAsync 返回）。</summary>
    public void StopAll() => _synth.SpeakAsyncCancelAll();

    public void Dispose() => _synth.Dispose();
}
