using System.Text.Json;
using System.Text.Json.Serialization;
using InkReader.Speech;
using InkReader.Speech.Doubao;

namespace InkReader.App.Services.Speech;

/// <summary>豆包音色目录的六态（不含「拉取中是否有旧缓存」，由调用方结合 <see cref="DoubaoVoiceDirectory.HasCache"/> 判断）。</summary>
public enum DoubaoDirectoryState
{
    /// <summary>未填 AccessKey / SecretKey。</summary>
    Unconfigured,

    /// <summary>已填凭据，尚未拉取，也没有缓存。</summary>
    Idle,

    /// <summary>正在拉取（可能保留着旧缓存）。</summary>
    Loading,

    /// <summary>已获取（含 0 个音色的空结果）。</summary>
    Ready,

    /// <summary>获取失败（可能保留着旧缓存）。</summary>
    Failed,
}

/// <summary>
/// 豆包 3.0 音色目录的缓存与拉取状态机。
///
/// 职责：
/// <list type="bullet">
/// <item>把上次成功拉取的音色列表与时间（UTC）序列化成 JSON 缓存在设置里，重启后直接可用；</item>
/// <item>24 小时内不重复请求；手动刷新 / 保存新密钥时强制重拉；</item>
/// <item>成功（含空结果）覆盖缓存；失败保留旧缓存（旧列表仍可用），只记录失败原因；</item>
/// <item>同一时刻只跑一个拉取任务，并发调用共享同一个结果。</item>
/// </list>
/// 拉取函数、时钟与缓存落盘函数都可注入，测试不联网。
/// </summary>
public sealed class DoubaoVoiceDirectory
{
    public const int CacheVersion = 1;

    /// <summary>缓存有效期：超过 24 小时视为过期，需要重新拉取。</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Func<CancellationToken, Task<IReadOnlyList<VoiceInfo>>>? _fetch;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<string, Task>? _persist;
    private readonly object _gate = new();
    private Task<bool>? _inflight;
    private bool _configured;

    public DoubaoVoiceDirectory(
        Func<CancellationToken, Task<IReadOnlyList<VoiceInfo>>>? fetch = null,
        Func<DateTimeOffset>? utcNow = null,
        Func<string, Task>? persist = null)
    {
        _fetch = fetch;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _persist = persist;
    }

    /// <summary>状态、目录、失败原因或缓存时间发生变化。</summary>
    public event EventHandler? Changed;

    public DoubaoDirectoryState State { get; private set; } = DoubaoDirectoryState.Unconfigured;

    /// <summary>当前可用的音色：最近一次成功拉取的结果；从未成功过为空表。</summary>
    public IReadOnlyList<VoiceInfo> Voices { get; private set; } = [];

    /// <summary>最近一次成功拉取的时间（UTC）；从未成功过为 null。</summary>
    public DateTimeOffset? FetchedAt { get; private set; }

    /// <summary>最近一次拉取失败的可读原因；成功后清空。</summary>
    public string? FailureMessage { get; private set; }

    /// <summary>有成功拉取的缓存（即使缓存是 0 个音色的空结果）。</summary>
    public bool HasCache => FetchedAt is not null;

    /// <summary>目录里至少有一个可用音色。</summary>
    public bool HasVoices => Voices.Count > 0;

    public bool IsConfigured => _configured;

    /// <summary>没有缓存或缓存超过 24 小时。</summary>
    public bool IsStale
    {
        get
        {
            if (FetchedAt is not { } fetched) return true;
            return _utcNow().ToUniversalTime() - fetched >= MaxAge;
        }
    }

    public bool IsRefreshing => State == DoubaoDirectoryState.Loading;

    /// <summary>启动时读入缓存与凭据状态（不发事件）。</summary>
    public void Load(string? cacheJson, bool configured)
    {
        _configured = configured;
        FailureMessage = null;
        if (!configured)
        {
            Voices = [];
            FetchedAt = null;
            State = DoubaoDirectoryState.Unconfigured;
            return;
        }

        var (voices, fetchedAt) = ParseCache(cacheJson);
        Voices = voices;
        FetchedAt = fetchedAt;
        State = fetchedAt is null ? DoubaoDirectoryState.Idle : DoubaoDirectoryState.Ready;
    }

    /// <summary>凭据是否齐全。未填时状态为 <see cref="DoubaoDirectoryState.Unconfigured"/>，拉取直接跳过。</summary>
    public void SetConfigured(bool configured)
    {
        bool changed;
        lock (_gate)
        {
            if (_configured == configured) return;
            _configured = configured;
            changed = true;
        }
        if (!changed) return;
        if (!configured)
        {
            State = DoubaoDirectoryState.Unconfigured;
            FailureMessage = null;
        }
        else if (State == DoubaoDirectoryState.Unconfigured)
        {
            State = FetchedAt is null ? DoubaoDirectoryState.Idle : DoubaoDirectoryState.Ready;
        }
        RaiseChanged();
    }

    /// <summary>
    /// 缓存缺失或超过 24 小时才拉取；已有新鲜缓存时不发请求，返回 false。
    /// 未配置凭据时也不发请求。
    /// </summary>
    public Task<bool> EnsureFreshAsync(CancellationToken ct = default)
    {
        if (!IsConfigured) return Task.FromResult(false);
        if (FetchedAt is not null && !IsStale) return Task.FromResult(false);
        return RefreshAsync(ct);
    }

    /// <summary>
    /// 强制重新拉取（手动刷新 / 保存新密钥）。同一时刻只跑一个拉取任务，
    /// 并发调用返回同一个任务；已有旧缓存时先保持旧目录可用，成功后整体替换。
    /// 返回是否成功。
    /// </summary>
    public Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        if (!IsConfigured || _fetch is null) return Task.FromResult(false);

        TaskCompletionSource<bool> tcs;
        lock (_gate)
        {
            if (_inflight is not null) return _inflight;
            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _inflight = tcs.Task;
            State = DoubaoDirectoryState.Loading;
            FailureMessage = null;
        }
        RaiseChanged();
        _ = FetchAsync(tcs, ct);
        return tcs.Task;
    }

    private async Task FetchAsync(TaskCompletionSource<bool> tcs, CancellationToken ct)
    {
        bool ok;
        try
        {
            IReadOnlyList<VoiceInfo> fetched = await _fetch!(ct);
            IReadOnlyList<VoiceInfo> voices = fetched?.ToArray() ?? [];
            DateTimeOffset now = _utcNow().ToUniversalTime();
            string json = SerializeCache(voices, now);

            Voices = voices;
            FetchedAt = now;
            FailureMessage = null;
            State = DoubaoDirectoryState.Ready;

            if (_persist is not null)
            {
                try
                {
                    await _persist(json);
                }
                catch (Exception)
                {
                    // 缓存写盘失败不影响本次目录使用；下次启动会重新拉取
                }
            }
            ok = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            FailureMessage = null;
            State = FetchedAt is not null ? DoubaoDirectoryState.Ready : DoubaoDirectoryState.Idle;
            ok = false;
        }
        catch (SpeechException ex)
        {
            FailureMessage = ex.Message;
            State = DoubaoDirectoryState.Failed;
            ok = false;
        }
        catch (Exception)
        {
            FailureMessage = "请求失败，请稍后重试";
            State = DoubaoDirectoryState.Failed;
            ok = false;
        }

        lock (_gate) { _inflight = null; }
        RaiseChanged();
        tcs.TrySetResult(ok);
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    // ---- 缓存 JSON：version + fetchedAt(UTC) + voices[{id,name,gender,scene,age}] ----

    private sealed record DoubaoVoiceCacheDto(int Version, DateTimeOffset FetchedAt, DoubaoVoiceEntryDto?[]? Voices);

    private sealed record DoubaoVoiceEntryDto(string? Id, string? Name, VoiceGender Gender, string? Scene, AgeGroup Age);

    public static string SerializeCache(IReadOnlyList<VoiceInfo> voices, DateTimeOffset fetchedAt)
    {
        var dto = new DoubaoVoiceCacheDto(
            CacheVersion,
            fetchedAt.ToUniversalTime(),
            voices.Select(v => new DoubaoVoiceEntryDto(v.Id, v.Name, v.Gender, v.Scene, v.Age)).ToArray());
        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    internal static (IReadOnlyList<VoiceInfo> Voices, DateTimeOffset? FetchedAt) ParseCache(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return ([], null);
        try
        {
            var dto = JsonSerializer.Deserialize<DoubaoVoiceCacheDto>(json, JsonOptions);
            if (dto is null || dto.Version != CacheVersion || dto.Voices is null || dto.FetchedAt == default)
                return ([], null);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var voices = new List<VoiceInfo>();
            foreach (var entry in dto.Voices)
            {
                if (entry is null) continue;
                string id = (entry.Id ?? string.Empty).Trim();
                if (id.Length == 0 || !seen.Add(id)) continue;
                string name = string.IsNullOrWhiteSpace(entry.Name) ? id : entry.Name.Trim();
                string scene = entry.Scene ?? string.Empty;
                voices.Add(new VoiceInfo(
                    id,
                    name,
                    entry.Gender,
                    scene,
                    entry.Age,
                    SupportsTrial: true,
                    TierId: DoubaoVoiceCatalog.TierId,
                    MaxSampleRate: DoubaoVoiceCatalog.SampleRate));
            }
            return (voices, dto.FetchedAt.ToUniversalTime());
        }
        catch (JsonException)
        {
            return ([], null);   // 缓存损坏：当作没有缓存，下次重新拉取
        }
    }
}
