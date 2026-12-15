using InkReader.Speech;

namespace InkReader.App.Services.Speech;

/// <summary>
/// 云端朗读的播放队列：逐句取音频（下一句提前合成）→ 播放 → 等播完再取下一句。
/// 语速变化只影响之后合成的句子，已经在播的句子不打断。
/// </summary>
public sealed class CloudSpeechService(SpeechServices services, IAudioPlayer player) : IDisposable
{
    /// <summary>试听用的固定短句。</summary>
    public const string PreviewText = "江面上的雾是半夜起的，船灯只剩一团昏黄。";

    private SpokenLine[] _lines = [];
    private int? _skipTo;

    public event EventHandler? Changed;

    /// <summary>
    /// 一句的音频已经取到、即将交给播放器。下一章的预取合成等到本章最后一句的这个时刻再开始：
    /// 此时本章不再有下一句的预取在飞，整条链路仍然只有一个合成请求。
    /// </summary>
    public event EventHandler? LinePlaying;

    public SpokenLine? CurrentLine { get; private set; }

    public int CurrentIndex { get; private set; }

    public int LineCount { get; private set; }

    public bool IsPaused { get; private set; }

    public bool IsSpeaking { get; private set; }

    /// <summary>
    /// 当前播放队列所属的章序号，用于播放跟随。调用方在 <see cref="SpeakAsync"/> 之前设成这批句子所在的章；
    /// 批次开始时 <see cref="CurrentLine"/> 会被清空，所以通知里带出的句子与这里的章序号始终属于同一章。
    /// </summary>
    public int ChapterIndex { get; set; }

    /// <summary>
    /// 播放一组句子。<paramref name="startIndex"/> 之前的不读。
    /// 返回 true 表示整组读完；被取消或停止返回 false。
    /// </summary>
    public async Task<bool> SpeakAsync(
        IReadOnlyList<SpokenLine> lines,
        int startIndex,
        int speedPercent,
        CancellationToken ct)
    {
        if (lines.Count == 0) return true;
        _lines = lines as SpokenLine[] ?? lines.ToArray();
        _skipTo = null;
        LineCount = _lines.Length;
        // 新一批句子还没开口：清掉上一批的当前句，免得开头的通知拿「新的一章 + 上一句的章内偏移」拼出错误位置
        CurrentIndex = 0;
        CurrentLine = null;
        IsSpeaking = true;
        IsPaused = false;
        RaiseChanged();

        try
        {
            int i = Math.Clamp(startIndex, 0, _lines.Length - 1);
            while (i < _lines.Length)
            {
                // 上一句播放期间点过「上一句 / 下一句」：直接跳到目标句
                if (_skipTo is { } jump)
                {
                    _skipTo = null;
                    i = Math.Clamp(jump, 0, _lines.Length - 1);
                }

                ct.ThrowIfCancellationRequested();
                CurrentIndex = i;
                CurrentLine = _lines[i];
                RaiseChanged();

                // 下一句在后台先合成，本句播完时通常已经在缓存里
                Task? prefetch = i + 1 < _lines.Length
                    ? PrefetchAsync(_lines[i + 1], speedPercent, ct)
                    : null;

                var audio = await services.GetAudioAsync(
                        _lines[i].Text, _lines[i].VoiceId, speedPercent,
                        _lines[i].Emotion, _lines[i].EmotionIntensity, ct)
                    .ConfigureAwait(true);
                if (ct.IsCancellationRequested) return false;

                if (_skipTo is null)
                {
                    LinePlaying?.Invoke(this, EventArgs.Empty);
                    await player.PlayAsync(audio.Data, ct).ConfigureAwait(true);
                }
                if (ct.IsCancellationRequested) return false;

                if (prefetch is not null) await prefetch.ConfigureAwait(true);
                if (_skipTo is null) i++;
            }
            return true;
        }
        finally
        {
            IsSpeaking = false;
            IsPaused = false;
            RaiseChanged();
        }
    }

    /// <summary>跳到指定句（上一句 / 下一句）。播放中的这一句立即截断。</summary>
    public void SkipTo(int index)
    {
        if (!IsSpeaking) return;
        _skipTo = Math.Max(0, index);
        player.Stop();
    }

    /// <summary>改音色：只影响还没播的句子，当前句不打断。</summary>
    public void SetVoiceForSpeaker(string speaker, string voiceId)
    {
        bool changed = false;
        for (int i = 0; i < _lines.Length; i++)
        {
            if (_lines[i].Speaker != speaker || _lines[i].VoiceId == voiceId) continue;
            _lines[i] = _lines[i] with { VoiceId = voiceId };
            changed = true;
        }
        if (changed) RaiseChanged();
    }

    public void Pause()
    {
        if (!IsSpeaking || IsPaused) return;
        player.Pause();
        IsPaused = true;
        RaiseChanged();
    }

    public void Resume()
    {
        if (!IsPaused) return;
        player.Resume();
        IsPaused = false;
        RaiseChanged();
    }

    public void Stop()
    {
        player.Stop();
        IsPaused = false;
    }

    /// <summary>试听一个音色：合成一句样例并播放；期间再点别的音色会先停旧的。</summary>
    public async Task PreviewAsync(string voiceId, int speedPercent, CancellationToken ct)
    {
        Stop();
        var audio = await services.GetAudioAsync(PreviewText, voiceId, speedPercent, ct).ConfigureAwait(true);
        await player.PlayAsync(audio.Data, ct).ConfigureAwait(true);
    }

    /// <summary>预取失败不影响主流程：下一句真正要播时会再取一次并正常报错。</summary>
    private async Task PrefetchAsync(SpokenLine line, int speedPercent, CancellationToken ct)
    {
        try
        {
            await services.GetAudioAsync(
                    line.Text, line.VoiceId, speedPercent, line.Emotion, line.EmotionIntensity, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 停止朗读时正常取消
        }
        catch (Exception)
        {
            // 留给主流程重试与提示
        }
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public void Dispose() => player.Dispose();
}
