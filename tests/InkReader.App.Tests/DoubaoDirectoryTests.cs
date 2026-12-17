using InkReader.App.Services.Speech;
using InkReader.Speech;
using InkReader.Speech.Doubao;

namespace InkReader.App.Tests;

/// <summary>豆包音色目录状态机：缓存读写、24 小时过期、强制刷新、失败保留旧缓存、空结果覆盖、并发去重。</summary>
public class DoubaoDirectoryTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 16, 15, 5, 0, TimeSpan.Zero);

    private static VoiceInfo Voice(string id, string name, VoiceGender gender, string scene, AgeGroup age)
        => new(id, name, gender, scene, age, TierId: DoubaoVoiceCatalog.TierId);

    private static IReadOnlyList<VoiceInfo> Voices(params string[] ids)
        => ids.Length == 0
            ? []
            : ids.Select((id, index) => Voice(
                id,
                $"音色{index + 1}",
                index % 2 == 0 ? VoiceGender.Male : VoiceGender.Female,
                $"有声阅读 · {(index % 2 == 0 ? "男" : "女")} · 青年",
                AgeGroup.Young)).ToArray();

    private sealed class Clock(DateTimeOffset now)
    {
        public DateTimeOffset Now { get; set; } = now;

        public void Advance(TimeSpan by) => Now += by;
    }

    [Fact]
    public void 缓存序列化往返保留音色字段与时间()
    {
        var voices = new[]
        {
            Voice("multi_male_qingcang_v3_uranus_bigtts", "擎苍", VoiceGender.Male, "有声阅读 · 男 · 中年", AgeGroup.Middle),
            Voice("multi_female_wenroushunv_v3_uranus_bigtts", "温柔淑女", VoiceGender.Female, "通用场景 · 女 · 青年", AgeGroup.Young),
        };
        string json = DoubaoVoiceDirectory.SerializeCache(voices, T0);

        Assert.Contains("\"version\":1", json);
        Assert.Contains("\"fetchedAt\":\"2026-12-16T15:05:00+00:00\"", json);
        Assert.Contains("\"id\":\"multi_male_qingcang_v3_uranus_bigtts\"", json);

        var dir = new DoubaoVoiceDirectory();
        dir.Load(json, configured: true);

        Assert.Equal(DoubaoDirectoryState.Ready, dir.State);
        Assert.True(dir.HasCache);
        Assert.Equal(T0, dir.FetchedAt);
        Assert.Equal(2, dir.Voices.Count);
        Assert.Equal("擎苍", dir.Voices[0].Name);
        Assert.Equal(VoiceGender.Male, dir.Voices[0].Gender);
        Assert.Equal("有声阅读 · 男 · 中年", dir.Voices[0].Description);
        Assert.Equal(AgeGroup.Middle, dir.Voices[0].Age);
        Assert.Equal(DoubaoVoiceCatalog.TierId, dir.Voices[0].TierId);
        Assert.Equal(DoubaoVoiceCatalog.SampleRate, dir.Voices[0].MaxSampleRate);
        Assert.Equal("温柔淑女", dir.Voices[1].Name);
    }

    [Fact]
    public void 空结果缓存也能往返且表示已获取()
    {
        string json = DoubaoVoiceDirectory.SerializeCache([], T0);
        var dir = new DoubaoVoiceDirectory();
        dir.Load(json, configured: true);

        Assert.Equal(DoubaoDirectoryState.Ready, dir.State);
        Assert.True(dir.HasCache);
        Assert.False(dir.HasVoices);
        Assert.Empty(dir.Voices);
        Assert.Equal(T0, dir.FetchedAt);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"version":99,"fetchedAt":"2026-12-16T15:05:00+00:00","voices":[]}""")]
    [InlineData("""{"version":1,"voices":[]}""")]
    [InlineData("""{"version":1,"fetchedAt":"2026-12-16T15:05:00+00:00","voices":null}""")]
    [InlineData("")]
    [InlineData(null)]
    public void 缓存损坏或版本不符时按没有缓存处理(string? json)
    {
        var clock = new Clock(T0);
        var dir = new DoubaoVoiceDirectory(utcNow: () => clock.Now);
        dir.Load(json, configured: true);

        Assert.Equal(DoubaoDirectoryState.Idle, dir.State);
        Assert.False(dir.HasCache);
        Assert.Empty(dir.Voices);
        Assert.True(dir.IsStale);
    }

    [Fact]
    public async Task 无缓存时拉取成功后写入缓存且24小时内不重复请求()
    {
        var clock = new Clock(T0);
        int fetches = 0;
        var persisted = new List<string>();
        var dir = new DoubaoVoiceDirectory(
            _ =>
            {
                fetches++;
                return Task.FromResult(Voices("v1", "v2"));
            },
            () => clock.Now,
            json =>
            {
                persisted.Add(json);
                return Task.CompletedTask;
            });
        dir.Load(null, configured: true);
        Assert.Equal(DoubaoDirectoryState.Idle, dir.State);
        Assert.True(dir.IsStale);

        var states = new List<DoubaoDirectoryState>();
        dir.Changed += (_, _) => states.Add(dir.State);

        bool ok = await dir.EnsureFreshAsync();

        Assert.True(ok);
        Assert.Equal(1, fetches);
        Assert.Equal([DoubaoDirectoryState.Loading, DoubaoDirectoryState.Ready], states);
        Assert.Equal(DoubaoDirectoryState.Ready, dir.State);
        Assert.Equal(2, dir.Voices.Count);
        Assert.Equal(T0, dir.FetchedAt);
        Assert.Null(dir.FailureMessage);
        Assert.False(dir.IsStale);
        string saved = Assert.Single(persisted);

        // 23 小时 59 分内再次检查：不重复请求
        clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(59));
        Assert.False(await dir.EnsureFreshAsync());
        Assert.Equal(1, fetches);

        // 满 24 小时或缓存已过期：再次拉取（旧目录在拉取期间保持可用）
        Assert.False(dir.IsStale);   // 23h59m 仍新鲜
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(dir.IsStale);
        Assert.True(await dir.EnsureFreshAsync());
        Assert.Equal(2, fetches);
        Assert.Equal(clock.Now, dir.FetchedAt);
        Assert.Equal(2, persisted.Count);

        // 落盘内容能直接还原同一份目录
        var reloaded = new DoubaoVoiceDirectory(utcNow: () => clock.Now);
        reloaded.Load(saved, configured: true);
        Assert.Equal(DoubaoDirectoryState.Ready, reloaded.State);
        Assert.Equal(T0, reloaded.FetchedAt);
        Assert.Equal(2, reloaded.Voices.Count);
    }

    [Fact]
    public async Task 手动刷新在24小时内也强制重拉()
    {
        var clock = new Clock(T0);
        int fetches = 0;
        var dir = new DoubaoVoiceDirectory(
            _ =>
            {
                fetches++;
                return Task.FromResult(Voices("v1"));
            },
            () => clock.Now);
        dir.Load(null, configured: true);
        await dir.EnsureFreshAsync();
        Assert.Equal(1, fetches);

        bool ok = await dir.RefreshAsync();

        Assert.True(ok);
        Assert.Equal(2, fetches);
        Assert.Equal(DoubaoDirectoryState.Ready, dir.State);
    }

    [Fact]
    public async Task 拉取失败且没有旧缓存时记录原因并保持空目录()
    {
        var clock = new Clock(T0);
        var persisted = new List<string>();
        var dir = new DoubaoVoiceDirectory(
            _ => throw new SpeechException(SpeechErrorKind.Auth, "AccessKey 或 SecretKey 无效", "401"),
            () => clock.Now,
            json =>
            {
                persisted.Add(json);
                return Task.CompletedTask;
            });
        dir.Load(null, configured: true);

        bool ok = await dir.EnsureFreshAsync();

        Assert.False(ok);
        Assert.Equal(DoubaoDirectoryState.Failed, dir.State);
        Assert.Equal("AccessKey 或 SecretKey 无效", dir.FailureMessage);
        Assert.Empty(dir.Voices);
        Assert.False(dir.HasCache);
        Assert.Null(dir.FetchedAt);
        Assert.Empty(persisted);
        Assert.True(dir.IsStale);
    }

    [Fact]
    public async Task 拉取失败保留旧缓存且重试成功后清空失败原因()
    {
        var clock = new Clock(T0);
        int fetches = 0;
        bool fail = false;
        var persisted = new List<string>();
        var dir = new DoubaoVoiceDirectory(
            _ =>
            {
                fetches++;
                if (fail) throw new SpeechException(SpeechErrorKind.Network, "网络无法连接，请检查网络后重试", "dns");
                return Task.FromResult(fetches == 1 ? Voices("v1", "v2") : Voices("v1", "v2", "v3"));
            },
            () => clock.Now,
            json =>
            {
                persisted.Add(json);
                return Task.CompletedTask;
            });
        dir.Load(null, configured: true);
        await dir.EnsureFreshAsync();
        Assert.Equal(2, dir.Voices.Count);
        Assert.Single(persisted);

        clock.Advance(TimeSpan.FromHours(25));
        fail = true;
        bool ok = await dir.EnsureFreshAsync();

        Assert.False(ok);
        Assert.Equal(DoubaoDirectoryState.Failed, dir.State);
        Assert.Equal("网络无法连接，请检查网络后重试", dir.FailureMessage);
        Assert.Equal(2, dir.Voices.Count);        // 旧目录仍可用
        Assert.Equal(T0, dir.FetchedAt);          // 旧缓存时间不变
        Assert.True(dir.HasCache);
        Assert.Single(persisted);                 // 失败不写缓存

        fail = false;
        bool retried = await dir.RefreshAsync();

        Assert.True(retried);
        Assert.Equal(DoubaoDirectoryState.Ready, dir.State);
        Assert.Null(dir.FailureMessage);
        Assert.Equal(3, dir.Voices.Count);
        Assert.Equal(clock.Now, dir.FetchedAt);
        Assert.Equal(2, persisted.Count);
    }

    [Fact]
    public async Task 空结果覆盖缓存为空目录且不再触发拉取()
    {
        var clock = new Clock(T0);
        int fetches = 0;
        IReadOnlyList<VoiceInfo> current = Voices("v1", "v2");
        var persisted = new List<string>();
        var dir = new DoubaoVoiceDirectory(
            _ =>
            {
                fetches++;
                return Task.FromResult(current);
            },
            () => clock.Now,
            json =>
            {
                persisted.Add(json);
                return Task.CompletedTask;
            });
        dir.Load(null, configured: true);
        await dir.EnsureFreshAsync();
        Assert.Equal(2, dir.Voices.Count);

        current = [];
        clock.Advance(TimeSpan.FromHours(1));
        bool ok = await dir.RefreshAsync();

        Assert.True(ok);
        Assert.Equal(DoubaoDirectoryState.Ready, dir.State);
        Assert.Empty(dir.Voices);
        Assert.True(dir.HasCache);
        Assert.Equal(clock.Now, dir.FetchedAt);
        Assert.Null(dir.FailureMessage);

        // 空结果缓存已写入：重启后是「已获取 0 个音色」，24 小时内不重复请求
        string saved = persisted[^1];
        var reloaded = new DoubaoVoiceDirectory(utcNow: () => clock.Now);
        reloaded.Load(saved, configured: true);
        Assert.Equal(DoubaoDirectoryState.Ready, reloaded.State);
        Assert.Empty(reloaded.Voices);
        Assert.Equal(clock.Now, reloaded.FetchedAt);

        clock.Advance(TimeSpan.FromHours(1));
        Assert.False(await dir.EnsureFreshAsync());
        Assert.Equal(2, fetches);
    }

    [Fact]
    public async Task 同一时刻只跑一个拉取任务且并发调用共享结果()
    {
        int fetches = 0;
        var gate = new TaskCompletionSource<IReadOnlyList<VoiceInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dir = new DoubaoVoiceDirectory(_ =>
        {
            fetches++;
            return gate.Task;
        });
        dir.Load(null, configured: true);

        var first = dir.RefreshAsync();
        var second = dir.RefreshAsync();

        Assert.Same(first, second);
        Assert.Equal(1, fetches);
        Assert.Equal(DoubaoDirectoryState.Loading, dir.State);
        Assert.True(dir.IsRefreshing);

        gate.SetResult(Voices("v1", "v2"));
        Assert.True(await first);
        Assert.True(await second);
        Assert.Equal(DoubaoDirectoryState.Ready, dir.State);
        Assert.False(dir.IsRefreshing);
        Assert.Equal(2, dir.Voices.Count);

        // 上一次结束后新的刷新会重新拉取
        Assert.True(await dir.RefreshAsync());
        Assert.Equal(2, fetches);
    }

    [Fact]
    public async Task 未配置凭据时不发请求状态为未填写()
    {
        int fetches = 0;
        var persisted = new List<string>();
        var dir = new DoubaoVoiceDirectory(
            _ =>
            {
                fetches++;
                return Task.FromResult(Voices("v1"));
            },
            persist: json =>
            {
                persisted.Add(json);
                return Task.CompletedTask;
            });
        string cached = DoubaoVoiceDirectory.SerializeCache(Voices("v1"), T0);
        dir.Load(cached, configured: false);

        Assert.Equal(DoubaoDirectoryState.Unconfigured, dir.State);
        Assert.False(dir.IsConfigured);
        Assert.Empty(dir.Voices);
        Assert.False(dir.HasCache);
        Assert.False(await dir.EnsureFreshAsync());
        Assert.False(await dir.RefreshAsync());
        Assert.Equal(0, fetches);
        Assert.Empty(persisted);

        // 填好凭据后恢复为可拉取状态
        var states = new List<DoubaoDirectoryState>();
        dir.Changed += (_, _) => states.Add(dir.State);
        dir.SetConfigured(true);
        Assert.Equal(DoubaoDirectoryState.Idle, dir.State);
        Assert.Equal([DoubaoDirectoryState.Idle], states);
        Assert.True(await dir.EnsureFreshAsync());
        Assert.Equal(1, fetches);

        // 凭据被清空：状态回到未填写，不再拉取
        dir.SetConfigured(false);
        Assert.Equal(DoubaoDirectoryState.Unconfigured, dir.State);
        Assert.False(await dir.RefreshAsync());
        Assert.Equal(1, fetches);
    }

    [Fact]
    public async Task 过期缓存加载时先显示旧目录拉取期间仍可用()
    {
        var clock = new Clock(T0.AddHours(25));
        int fetches = 0;
        var gate = new TaskCompletionSource<IReadOnlyList<VoiceInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dir = new DoubaoVoiceDirectory(
            _ =>
            {
                fetches++;
                return gate.Task;
            },
            () => clock.Now);
        dir.Load(DoubaoVoiceDirectory.SerializeCache(Voices("v1", "v2"), T0), configured: true);

        Assert.Equal(DoubaoDirectoryState.Ready, dir.State);
        Assert.Equal(2, dir.Voices.Count);
        Assert.Equal(T0, dir.FetchedAt);
        Assert.True(dir.HasCache);
        Assert.True(dir.IsStale);

        var task = dir.EnsureFreshAsync();

        Assert.Equal(DoubaoDirectoryState.Loading, dir.State);
        Assert.True(dir.IsRefreshing);
        Assert.True(dir.HasCache);
        Assert.Equal(2, dir.Voices.Count);   // 有旧缓存时拉取期间仍可用
        Assert.Equal(1, fetches);

        gate.SetResult(Voices("n1", "n2", "n3"));
        Assert.True(await task);
        Assert.Equal(DoubaoDirectoryState.Ready, dir.State);
        Assert.Equal(3, dir.Voices.Count);
        Assert.Equal(clock.Now, dir.FetchedAt);
    }

    [Fact]
    public async Task 拉取被取消时恢复原状态且不记失败原因()
    {
        var dir = new DoubaoVoiceDirectory(ct =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Voices("v1"));
        });
        dir.Load(null, configured: true);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        bool ok = await dir.RefreshAsync(cts.Token);

        Assert.False(ok);
        Assert.Equal(DoubaoDirectoryState.Idle, dir.State);
        Assert.Null(dir.FailureMessage);
    }

    [Fact]
    public async Task 非业务异常归为通用失败原因()
    {
        var dir = new DoubaoVoiceDirectory(_ => throw new InvalidOperationException("boom"));
        dir.Load(null, configured: true);

        Assert.False(await dir.RefreshAsync());
        Assert.Equal(DoubaoDirectoryState.Failed, dir.State);
        Assert.Equal("请求失败，请稍后重试", dir.FailureMessage);
    }
}
