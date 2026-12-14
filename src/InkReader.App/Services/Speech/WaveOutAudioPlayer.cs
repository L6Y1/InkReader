using System.IO;
using InkReader.Speech;
using NAudio.Wave;

namespace InkReader.App.Services.Speech;

/// <summary>
/// NAudio 播放器：把合成得到的 mp3 字节放进内存流播放。
/// 不落临时文件，也不依赖 WPF 的 MediaElement（后者对短音频的结束事件不稳定）。
/// </summary>
public sealed class WaveOutAudioPlayer : IAudioPlayer
{
    private readonly object _gate = new();
    private WaveOutEvent? _output;
    private Mp3FileReader? _reader;
    private MemoryStream? _stream;

    public bool IsPlaying
    {
        get
        {
            lock (_gate) return _output?.PlaybackState == PlaybackState.Playing;
        }
    }

    public async Task PlayAsync(byte[] data, CancellationToken ct = default)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        WaveOutEvent? output = null;
        try
        {
            lock (_gate)
            {
                Release();
                _stream = new MemoryStream(data, writable: false);
                try
                {
                    _reader = new Mp3FileReader(_stream);
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
                {
                    throw new SpeechException(SpeechErrorKind.Server, "合成出来的音频无法播放，请重试。", "mp3-decode", ex);
                }

                _output = output = new WaveOutEvent();
                _output.PlaybackStopped += (_, _) => completion.TrySetResult();
                _output.Init(_reader);
                _output.Play();
            }

            if (ct.CanBeCanceled)
            {
                ct.Register(() =>
                {
                    try { output.Stop(); } catch (ObjectDisposedException) { }
                    completion.TrySetResult();
                });
            }

            await completion.Task.ConfigureAwait(true);
        }
        finally
        {
            // 播放结束（或取消）后释放，下次播放重新创建；锁内释放避免与 Pause 竞争
            lock (_gate)
            {
                if (ReferenceEquals(_output, output)) Release();
            }
        }
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (_output?.PlaybackState == PlaybackState.Playing) _output.Pause();
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_output?.PlaybackState == PlaybackState.Paused) _output.Play();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            try { _output?.Stop(); } catch (ObjectDisposedException) { }
        }
    }

    public void Dispose()
    {
        lock (_gate) Release();
    }

    private void Release()
    {
        try { _output?.Dispose(); } catch (ObjectDisposedException) { }
        try { _reader?.Dispose(); } catch (ObjectDisposedException) { }
        try { _stream?.Dispose(); } catch (ObjectDisposedException) { }
        _output = null;
        _reader = null;
        _stream = null;
    }
}
