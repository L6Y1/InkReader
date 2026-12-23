using System.Security.Cryptography;
using System.Text;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.Text;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.Core.Replacement;
using InkReader.Core.Settings;
using InkReader.Speech;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>
/// 阅读 / 搜索 / 朗读与净化的联动（规范 §3.15 D / E）：
/// 水印与导航行不显示不读、折叠条分页与展开收起、作者话搜索可见并自动展开、
/// 被删命中不出现在搜索结果、规则变化后重排并清空搜索、朗读脚本偏移映射回原文。
/// </summary>
public sealed class ReaderCleanupTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();

    private const string Watermark = "天才一秒记住本站地址：www.biquge.cc";
    private const string Nav = "上一章 返回目录 下一章";
    private const string NoteLine = "PS：今天两更，求月票！";
    private const string BodyBefore = "少年缓步而行，晨雾未散。";
    private const string BodyAfter = "远处钟声响起，夜色渐深。";

    private static readonly string CleanupBook =
        "第一章 启程（求月票）\n" +
        BodyBefore + "\n" +
        Watermark + "\n" +
        Nav + "\n" +
        "少年继续赶路，风声渐起，远方灯火微明。\n" +
        BodyAfter + "\n" +
        NoteLine + "\n" +
        "PS：明天有事请假一天。\n";

    public void Dispose() => _host.Dispose();

    private async Task<(ReaderViewModel Reader, SettingsViewModel Settings, string Path)> OpenAsync(
        string bookText, PagerSpec? spec = null, string fileName = "净化书.txt")
    {
        var settings = await _host.CreateSettingsAsync();
        await settings.Replacement.EnableSelectedAsync();
        var reader = new ReaderViewModel(_host.Library, settings, new TtsService(), _host.Messenger);
        string path = Path.Combine(_host.Dir, fileName);
        File.WriteAllText(path, bookText, new UTF8Encoding(false));
        Assert.True(await reader.OpenBookAsync(path));
        await reader.SetPagerSpecAsync(spec ?? TestHost.Spec());
        Assert.NotNull(reader.CurrentPage);
        return (reader, settings, path);
    }

    private static IReadOnlyList<VisualLine> Lines(ReaderPage page) => WpfTextPager.GetLayout(page.Slice)!;

    [Fact]
    public async Task 打开书_删除的文本不显示_标题清洗_作者话折叠为条()
    {
        var (reader, _, path) = await OpenAsync(CleanupBook);
        byte[] originalBytes = File.ReadAllBytes(path);
        var page = reader.CurrentPage!;

        // 被删除的水印行与导航行不在可见正文里
        Assert.DoesNotContain(Watermark, page.Slice.Text);
        Assert.DoesNotContain(Nav, page.Slice.Text);
        Assert.DoesNotContain("biquge", page.Slice.Text);
        Assert.Contains(BodyBefore, page.Slice.Text);
        Assert.Contains(BodyAfter, page.Slice.Text);

        // 标题只做显示清洗：页眉、目录与当前页标题去掉了求月票后缀
        Assert.Equal("第一章 启程", page.ChapterTitle);
        Assert.Equal("第一章 启程", reader.HeaderText);
        Assert.Equal("第一章 启程", reader.Chapters[0].Title);

        // 作者话在净化文本里保留原文、在视觉行里替换为折叠条（文案与字符数）
        var lines = Lines(page);
        var bar = Assert.Single(lines, l => l.Kind == VisualLineKind.NoteBar);
        Assert.StartsWith("▸ 作者话 · ", bar.Text);
        Assert.EndsWith(" 字 · 点按展开", bar.Text);
        Assert.Equal(-1, bar.SourceStart);
        Assert.Equal(0, bar.Note);
        Assert.True(bar.IsNoteToggle);
        Assert.False(bar.IsSelectableText);
        Assert.DoesNotContain(lines, l => l.Text.Contains("PS："));
        Assert.True(bar.ParagraphEnd);   // 折叠条之后保留段间距

        // 原文文件不被修改
        Assert.Equal(originalBytes, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task 打开书不等待后台统计扫描_页面先可用_统计随后就绪()
    {
        var settings = await _host.CreateSettingsAsync();
        await settings.Replacement.EnableSelectedAsync();
        var reader = new ReaderViewModel(_host.Library, settings, new TtsService(), _host.Messenger);

        // 大书（800 章）：全书统计扫描要明显久于打开流程，用来验证打开书不等扫描
        var sb = new StringBuilder();
        for (int c = 1; c <= 800; c++)
        {
            if (c > 1) sb.Append('\n');
            sb.Append($"第{c}章 标题\n");
            for (int p = 0; p < 8; p++)
                sb.Append($"少年{p}缓步而行，晨雾未散，村落升起炊烟，他抬头看见云层聚拢，雨意将至。\n");
            sb.Append("PS：今天两更，求月票！\n");
        }
        string path = Path.Combine(_host.Dir, "大部头.txt");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));

        // 预热索引缓存，让「打开」本身只做分页
        _ = await _host.Library.OpenBookAsync(path);

        Assert.True(await reader.OpenBookAsync(path));

        // 打开书返回时后台扫描仍在跑：旧实现会 await 全书扫描，返回时扫描已完成
        Assert.NotNull(settings.Replacement.PendingScan);
        Assert.False(settings.Replacement.PendingScan!.IsCompleted, "打开书不应等待全书统计扫描");
        Assert.True(reader.IsBookOpen);

        await reader.SetPagerSpecAsync(TestHost.Spec());
        Assert.NotNull(reader.CurrentPage);

        // 扫描在后台完成，统计结果随后就绪
        await settings.Replacement.PendingScan;
        Assert.Equal("800", settings.Replacement.AuthorNotesText);
        Assert.Equal(0, int.Parse(settings.Replacement.DeletedLinesText));
    }

    [Fact]
    public void 扫描节流_相邻进度合并_末章必定转发()
    {
        var forwarded = new List<ReplacementScanProgress>();
        var throttle = new ScanProgressThrottle(new SyncProgress(forwarded.Add));

        throttle.Report(new ReplacementScanProgress(1, 3));
        throttle.Report(new ReplacementScanProgress(2, 3));
        throttle.Report(new ReplacementScanProgress(3, 3));

        Assert.True(forwarded.Count is >= 1 and <= 2);
        Assert.Equal(new ReplacementScanProgress(3, 3), forwarded[^1]);
    }

    private sealed class SyncProgress(Action<ReplacementScanProgress> onReport) : IProgress<ReplacementScanProgress>
    {
        public void Report(ReplacementScanProgress value) => onReport(value);
    }

    [Fact]
    public async Task 折叠条_展开与收起_以页首原文偏移锚定不跳回章首()
    {
        var sb = new StringBuilder("第一章 启程\n");
        for (int i = 0; i < 14; i++) sb.Append($"前半段第{i}句，少年沿着山路缓缓而上，松涛阵阵。\n");
        for (int i = 0; i < 14; i++) sb.Append($"后半段第{i}句，远处灯火渐明，风从山谷吹来。\n");
        sb.Append(NoteLine + "\n");
        sb.Append("PS：明天有事请假一天。\n");

        var spec = TestHost.Spec(width: 360, height: 220, fontSize: 18);
        var (reader, _, _) = await OpenAsync(sb.ToString(), spec, "折叠书.txt");

        // 翻到折叠条所在的页
        for (int guard = 0; guard < 20 && !Lines(reader.CurrentPage!).Any(l => l.Kind == VisualLineKind.NoteBar); guard++)
            Assert.True(await reader.Session.NextPageAsync());
        var foldedPage = reader.CurrentPage!;
        Assert.Contains(Lines(foldedPage), l => l.Kind == VisualLineKind.NoteBar);
        long anchor = foldedPage.GlobalOffset;
        Assert.True(anchor > 0, "应停在中途的页，而不是章首");

        // 展开：标题条 + 小字号正文，高度切换后仍停在同一页首字符
        Assert.True(await reader.Session.ToggleNoteAsync(0));
        Assert.True(reader.Session.IsNoteExpanded(0, 0));
        var expandedPage = reader.CurrentPage!;
        var expandedLines = Lines(expandedPage);
        var header = Assert.Single(expandedLines, l => l.Kind == VisualLineKind.NoteHeader);
        Assert.StartsWith("▾ 作者话 · ", header.Text);
        Assert.EndsWith(" 字 · 点按收起", header.Text);
        var noteLines = expandedLines.Where(l => l.Kind == VisualLineKind.NoteBody).ToList();
        Assert.NotEmpty(noteLines);
        Assert.Contains(noteLines, l => l.Text.Contains("PS：今天两更"));
        Assert.All(noteLines, l => Assert.Equal(0, l.Note));
        Assert.All(noteLines, l => Assert.True(l.SourceStart >= 0));
        Assert.Equal(anchor, expandedPage.GlobalOffset);

        // 展开后的作者话正文进入朗读可见正文
        string spokenExpanded = reader.Session.CurrentPageSpokenText();
        Assert.Contains("PS：今天两更", spokenExpanded);
        Assert.DoesNotContain("点按收起", spokenExpanded);

        // 收起：回到折叠条，作者话正文不再读
        Assert.True(await reader.Session.ToggleNoteAsync(0));
        Assert.False(reader.Session.IsNoteExpanded(0, 0));
        var refolded = reader.CurrentPage!;
        Assert.Equal(anchor, refolded.GlobalOffset);
        Assert.Contains(Lines(refolded), l => l.Kind == VisualLineKind.NoteBar);
        Assert.DoesNotContain(Lines(refolded), l => l.Text.Contains("PS："));
        Assert.DoesNotContain("PS：", reader.Session.CurrentPageSpokenText());
    }

    [Fact]
    public async Task 朗读可见正文_跳过折叠作者话与折叠条文案_偏移换算一致()
    {
        var (reader, _, _) = await OpenAsync(CleanupBook);
        var page = reader.CurrentPage!;
        var session = reader.Session;

        string spoken = session.CurrentPageSpokenText();
        Assert.DoesNotContain("PS：", spoken);
        Assert.DoesNotContain("点按展开", spoken);
        Assert.DoesNotContain("作者话", spoken);
        Assert.DoesNotContain("biquge", spoken);
        Assert.Contains(BodyBefore, spoken);
        Assert.Contains(BodyAfter, spoken);

        // 原文偏移 → 可见正文下标：常规正文一一对应
        int cleanAfter = page.Slice.Text.IndexOf(BodyAfter, StringComparison.Ordinal);
        Assert.True(cleanAfter > 0);
        long rawAfter = session.CurrentPageRawOffset(cleanAfter);
        Assert.Equal(spoken.IndexOf(BodyAfter, StringComparison.Ordinal), session.CurrentPageSpokenOffset(rawAfter));

        // 落在折叠作者话内的原文偏移：顺延到折叠块之后（作者话在章末，即顺延到页末正文结束处）
        int cleanNote = page.Slice.Text.IndexOf("PS：", StringComparison.Ordinal);
        Assert.True(cleanNote > 0);
        long rawNote = session.CurrentPageRawOffset(cleanNote);
        int fromNote = session.CurrentPageSpokenOffset(rawNote);
        Assert.InRange(fromNote, spoken.TrimEnd().Length, spoken.Length);
        Assert.Equal(string.Empty, spoken[fromNote..].Trim());
        Assert.DoesNotContain("PS：", spoken[fromNote..]);

        // 页首之前的起点：从页首可见正文开始
        Assert.Equal(0, session.CurrentPageSpokenOffset(page.GlobalOffset - 50));

        // 展开作者话后：作者话正文可读，偏移按可见正文计算
        Assert.True(await session.ToggleNoteAsync(0));
        string spokenExpanded = session.CurrentPageSpokenText();
        Assert.Contains("PS：今天两更", spokenExpanded);
        int expandedPageNote = reader.CurrentPage!.Slice.Text.IndexOf("PS：", StringComparison.Ordinal);
        long rawExpandedNote = session.CurrentPageRawOffset(expandedPageNote);
        Assert.Equal(spokenExpanded.IndexOf("PS：今天两更", StringComparison.Ordinal),
            session.CurrentPageSpokenOffset(rawExpandedNote));
    }

    [Fact]
    public async Task 搜索_被删文本不可见_作者话可见_点击命中自动展开并高亮()
    {
        var (reader, settings, _) = await OpenAsync(CleanupBook);
        var search = reader.Search;

        // 只出现在被删水印行里的关键词：0 处，不分组、不提示
        search.Keyword = "biquge";
        await search.SearchCommand.ExecuteAsync(null);
        Assert.Empty(search.Results);
        Assert.Contains("「biquge」共 0 处", search.StatusText);

        // 作者话文本在搜索中可见（折叠态也照常列出），章名用清洗后的标题
        search.Keyword = "今天两更";
        await search.SearchCommand.ExecuteAsync(null);
        var hit = Assert.Single(search.Results);
        Assert.Equal("第一章 启程", hit.ChapterTitle);
        Assert.Contains("今天两更", hit.Excerpt);

        // 点击命中：自动展开该处作者话并定位高亮命中词
        Assert.False(reader.Session.IsNoteExpanded(0, 0));
        await reader.JumpToSearchResultCommand.ExecuteAsync(hit);
        Assert.True(reader.Session.IsNoteExpanded(0, 0));
        var page = reader.CurrentPage!;
        Assert.True(page.HighlightLength == "今天两更".Length);
        Assert.True(page.HighlightStart >= 0);
        Assert.Equal("今天两更",
            page.Slice.Text.Substring(page.HighlightStart, page.HighlightLength));
        Assert.Contains(Lines(page), l => l.Kind == VisualLineKind.NoteBody && l.Text.Contains("今天两更"));

        // 保留在正文里的关键词照常命中
        search.Keyword = "少年继续赶路";
        await search.SearchCommand.ExecuteAsync(null);
        Assert.Single(search.Results);
        Assert.Equal("第一章 启程", search.Results[0].ChapterTitle);
    }

    [Fact]
    public async Task 净化设置变化_清空搜索结果提示重新搜索_当前章重排并保持位置_标题还原()
    {
        var spec = TestHost.Spec(width: 360, height: 220, fontSize: 18);
        var (reader, settings, _) = await OpenAsync(CleanupBook, spec);
        var search = reader.Search;
        search.Keyword = "少年";
        await search.SearchCommand.ExecuteAsync(null);
        Assert.NotEmpty(search.Results);

        // 关闭总开关：搜索作废、正文恢复原样（水印与作者话不再折叠）、标题还原
        await settings.Replacement.SetMasterAsync(false);
        Assert.Empty(search.Results);
        Assert.Equal(SearchViewModel.ReplacementChangedStatus, search.StatusText);
        Assert.True(await _host.WaitUntilAsync(async () =>
        {
            await Task.Delay(20);
            return reader.CurrentPage?.Slice.Text.Contains(Watermark) == true;
        }));
        Assert.Equal("第一章 启程（求月票）", reader.CurrentPage!.ChapterTitle);
        Assert.Equal("第一章 启程（求月票）", reader.Chapters[0].Title);
        Assert.Equal("第一章 启程（求月票）", reader.HeaderText);
        var rawPage = reader.CurrentPage!;
        Assert.DoesNotContain(Lines(rawPage), l => l.Kind is VisualLineKind.NoteBar or VisualLineKind.NoteHeader);
        Assert.Contains(Lines(rawPage), l => l.Text.Contains("PS：今天两更"));
        Assert.False(reader.Session.IsNoteExpanded(0, 0));

        // 重新打开总开关：再次净化，仍停在同一原文位置
        await settings.Replacement.SetMasterAsync(true);
        Assert.True(await _host.WaitUntilAsync(async () =>
        {
            await Task.Delay(20);
            return reader.CurrentPage?.Slice.Text.Contains(Watermark) == false;
        }));
        Assert.Equal("第一章 启程", reader.CurrentPage!.ChapterTitle);
        Assert.Equal(rawPage.GlobalOffset, reader.CurrentPage.GlobalOffset);
        Assert.DoesNotContain(Watermark, reader.CurrentPage.Slice.Text);

        // 只改规则（停用作者话折叠）：当前页不再出现折叠条，作者话按正文显示
        var noteRule = settings.Replacement.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.AuthorNoteId).Rule;
        await settings.Replacement.SetRuleEnabledAsync(noteRule, false);
        Assert.True(await _host.WaitUntilAsync(async () =>
        {
            await Task.Delay(20);
            return reader.CurrentPage is { } p && Lines(p).All(l => l.Kind is not (VisualLineKind.NoteBar or VisualLineKind.NoteHeader));
        }));
        Assert.Contains(Lines(reader.CurrentPage!), l => l.Text.Contains("PS：今天两更"));
    }

    // ---- 朗读脚本：净化文本、折叠作者话与原文偏移映射 --------------------------

    [Fact]
    public void 朗读文本_折叠作者话剔除_展开保留_偏移映射回原文()
    {
        var engine = ReplacementEngine.Create(BuiltinReplacementRules.CreateDefaults().Select(r =>
        {
            r.Enabled = true;
            return r;
        }));
        string raw = "标题\n正文甲。\n" + Watermark + "\n正文乙。\n" + NoteLine + "\n";
        var cleaned = engine.CleanChapter(raw);

        // 折叠态：水印与作者话都不进朗读文本
        var folded = SpokenChapterText.Create(cleaned, _ => false);
        Assert.DoesNotContain("biquge", folded.Text);
        Assert.DoesNotContain("PS：", folded.Text);
        Assert.Contains("正文甲。", folded.Text);
        Assert.Contains("正文乙。", folded.Text);

        int spokenStart = folded.Text.IndexOf("正文乙。", StringComparison.Ordinal);
        int rawStart = raw.IndexOf("正文乙。", StringComparison.Ordinal);
        Assert.Equal(rawStart, folded.RawStartAt(spokenStart));
        Assert.Equal(rawStart + "正文乙。".Length, folded.RawEndAt(spokenStart + "正文乙。".Length));

        // 展开态：作者话正文按原顺序保留
        var expanded = SpokenChapterText.Create(cleaned, _ => true);
        Assert.Contains(NoteLine, expanded.Text);
        int noteSpoken = expanded.Text.IndexOf(NoteLine, StringComparison.Ordinal);
        int noteRaw = raw.IndexOf(NoteLine, StringComparison.Ordinal);
        Assert.Equal(noteRaw, expanded.RawStartAt(noteSpoken));
        Assert.Equal(noteRaw + NoteLine.Length, expanded.RawEndAt(noteSpoken + NoteLine.Length));

        // 脚本偏移 → 原文偏移：一句位于作者话前后的文字，各映射回对应原文位置
        int aSpoken = folded.Text.IndexOf("正文甲。", StringComparison.Ordinal);
        int bSpoken = folded.Text.IndexOf("正文乙。", StringComparison.Ordinal);
        var lines = new[]
        {
            new SpokenLine(0, SpeechScript.NarratorSpeaker, "v", "正文甲。", aSpoken),
            new SpokenLine(1, SpeechScript.NarratorSpeaker, "v", "正文乙。", bSpoken),
            new SpokenLine(2, SpeechScript.NarratorSpeaker, "v", "未知位置", -1),
        };
        var mapped = ReaderViewModel.MapLinesToRaw(lines, folded);
        Assert.Equal(raw.IndexOf("正文甲。", StringComparison.Ordinal), mapped[0].ChapterOffset);
        Assert.Equal(raw.IndexOf("正文甲。", StringComparison.Ordinal) + "正文甲。".Length, mapped[0].EndOffset);
        Assert.Equal(rawStart, mapped[1].ChapterOffset);
        Assert.Equal(rawStart + "正文乙。".Length, mapped[1].EndOffset);
        Assert.Equal(-1, mapped[2].ChapterOffset);
        Assert.Equal(-1, mapped[2].EndOffset);
    }

    [Fact]
    public async Task 云端朗读_脚本不含被删文本与折叠作者话_展开后重新分析()
    {
        var player = new BlockingPlayer();
        var (reader, analysis, _) = await CreateCloudReaderAsync(player, CleanupBook);

        await reader.ToggleTtsCommand.ExecuteAsync(null);
        await player.WaitPlayedAsync(1);

        // 送入脚本分析的正文已经去掉水印行、导航行与折叠态作者话
        Assert.Single(analysis.Requests);
        string request = analysis.Requests[0];
        Assert.DoesNotContain("biquge", request);
        Assert.DoesNotContain(Nav, request);
        Assert.DoesNotContain("PS：", request);
        Assert.DoesNotContain("作者话", request);
        Assert.Contains(BodyBefore, request);

        Assert.Equal(BodyBefore, player.Played[0]);
        player.Release();
        await player.WaitPlayedAsync(2);
        const string middle = "少年继续赶路，风声渐起，远方灯火微明。";
        Assert.Equal(middle, player.Played[1]);
        player.Release();
        await player.WaitPlayedAsync(3);
        Assert.Equal(BodyAfter, player.Played[2]);   // 折叠的作者话被整段跳过，直接接回后文
        Assert.All(player.Played, t => Assert.DoesNotContain("PS：", t));
        Assert.All(player.Played, t => Assert.DoesNotContain("biquge", t));
        await reader.ToggleTtsCommand.ExecuteAsync(null);

        // 展开作者话后再读：重新分析，作者话正文进入脚本并可读
        Assert.True(await reader.Session.ToggleNoteAsync(0));
        int baseline = player.Played.Count;
        await reader.ToggleTtsCommand.ExecuteAsync(null);
        Assert.True(await _host.WaitUntilAsync(async () =>
        {
            await Task.Delay(20);
            return analysis.Requests.Count >= 2 && analysis.Requests[^1].Contains("PS：今天两更", StringComparison.Ordinal);
        }));
        for (int i = 0; i < 8 && !player.Played.Skip(baseline).Contains(NoteLine); i++)
        {
            await player.WaitPlayedAsync(baseline + i + 1);
            await Task.Delay(30);   // 等播放器挂上本次播放的闸门
            player.Release();
        }
        Assert.Contains(NoteLine, player.Played.Skip(baseline));
        await reader.ToggleTtsCommand.ExecuteAsync(null);
    }

    // ---- 云端朗读测试夹具 ------------------------------------------------------

    private sealed class BlockingPlayer : IAudioPlayer
    {
        private readonly object _lock = new();
        private readonly List<string> _played = [];
        private TaskCompletionSource? _gate;

        public bool IsPlaying { get; private set; }

        public IReadOnlyList<string> Played
        {
            get { lock (_lock) return _played.ToArray(); }
        }

        public async Task PlayAsync(byte[] data, CancellationToken ct = default)
        {
            string text = Encoding.UTF8.GetString(data);
            lock (_lock) _played.Add(text);
            IsPlaying = true;
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock) _gate = gate;
            using var reg = ct.Register(() => gate.TrySetResult());
            try { await gate.Task.ConfigureAwait(false); }
            finally { IsPlaying = false; }
        }

        public void Release()
        {
            lock (_lock) _gate?.TrySetResult();
        }

        public async Task WaitPlayedAsync(int count, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                lock (_lock)
                    if (_played.Count >= count) return;
                await Task.Delay(10);
            }
            lock (_lock)
                Assert.True(_played.Count >= count, $"等待第 {count} 句播放超时（已播 {_played.Count} 句）");
        }

        public void Pause() { }
        public void Resume() { }
        public void Stop() => Release();
        public void Dispose() => Release();
    }

    private sealed class RecordingTts : ITtsProvider
    {
        public string Id => "fake";
        public string DisplayName => "假平台";
        public int MaxTextLength => 150;
        public VoiceCatalog Catalog { get; } = InkReader.Speech.Tencent.TencentVoiceCatalog.Create();

        public Task<SynthesizedAudio> SynthesizeAsync(SynthesisRequest request, CancellationToken ct = default)
            => Task.FromResult(new SynthesizedAudio(Encoding.UTF8.GetBytes(request.Text), "audio/mpeg"));
    }

    private sealed class MemoryCache : ISpeechCache
    {
        private readonly Dictionary<string, byte[]> _audio = [];
        private readonly Dictionary<string, string> _analysis = [];

        public Task<byte[]?> GetAudioAsync(string key, CancellationToken ct = default)
            => Task.FromResult(_audio.TryGetValue(key, out var data) ? data : null);

        public Task PutAudioAsync(string key, byte[] data, CancellationToken ct = default)
        {
            _audio[key] = data;
            return Task.CompletedTask;
        }

        public Task<string?> GetAnalysisAsync(string key, CancellationToken ct = default)
            => Task.FromResult(_analysis.TryGetValue(key, out var json) ? json : null);

        public Task PutAnalysisAsync(string key, string json, CancellationToken ct = default)
        {
            _analysis[key] = json;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken ct = default)
        {
            _audio.Clear();
            _analysis.Clear();
            return Task.CompletedTask;
        }

        public long GetSizeBytes() => 0;
    }

    private sealed class RecordingAnalysis : ITextAnalysisProvider
    {
        private readonly object _lock = new();
        private readonly List<string> _requests = [];

        public string Id => "fake-analysis";
        public string DisplayName => "假分析";

        public IReadOnlyList<string> Requests
        {
            get { lock (_lock) return _requests.ToArray(); }
        }

        public Task<SpeechScript> AnalyzeAsync(AnalysisRequest request, CancellationToken ct = default)
        {
            lock (_lock) _requests.Add(request.Text);
            return Task.FromResult(NarrateBody(request.Text));
        }

        private static SpeechScript NarrateBody(string chapterText)
        {
            var segments = new List<SpeechSegment>();
            string[] rawLines = chapterText.Replace("\r", string.Empty).Split('\n');
            int cursor = 0;
            bool firstLine = true;
            foreach (string raw in rawLines)
            {
                int at = chapterText.IndexOf(raw, cursor, StringComparison.Ordinal);
                if (at >= 0) cursor = at + raw.Length;
                string line = raw.Trim();
                if (firstLine) { firstLine = false; continue; }
                if (line.Length == 0) continue;
                segments.Add(new SpeechSegment(SpeechScript.NarratorSpeaker, line, at));
            }
            return new SpeechScript([], segments);
        }
    }

    private async Task<(ReaderViewModel Reader, RecordingAnalysis Analysis, SpeechSettingsStore Speech)> CreateCloudReaderAsync(
        IAudioPlayer player, string bookText)
    {
        var tts = new RecordingTts();
        var analysis = new RecordingAnalysis();
        var store = _host.CreateStore();
        var values = await store.LoadAsync();
        var speech = new SpeechSettingsStore(store, _host.Library,
            () => new SpeechServices(tts, analysis, new MemoryCache()));
        speech.Load(values);
        await speech.SetTencentSecretAsync("secret-id", "secret-key");
        await speech.SetModeAsync(TtsReadMode.Cloud);

        var settings = new SettingsViewModel(store, new TtsService(), _host.Messenger, speech);
        await settings.Replacement.EnableSelectedAsync();
        var reader = new ReaderViewModel(_host.Library, settings, new TtsService(), _host.Messenger, speech, player);

        string path = Path.Combine(_host.Dir, "云端净化书.txt");
        File.WriteAllText(path, bookText, new UTF8Encoding(false));
        Assert.True(await reader.OpenBookAsync(path));
        await reader.SetPagerSpecAsync(TestHost.Spec());
        return (reader, analysis, speech);
    }
}
