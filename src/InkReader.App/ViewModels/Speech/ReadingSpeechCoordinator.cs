using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels.Settings;
using InkReader.Speech;

namespace InkReader.App.ViewModels.Speech;

/// <summary>
/// 阅读页朗读编排器：负责系统朗读循环、云端按章分析 / 下一章预取 / 角色快照比对、
/// 播放器生命周期、朗读跟随翻页以及试听互斥。
/// 视图模型 <see cref="ReaderViewModel"/> 只保留界面绑定状态并转发命令。
/// </summary>
internal sealed class ReadingSpeechCoordinator : IDisposable
{
    private readonly ReaderViewModel _reader;
    private readonly TtsService _tts;
    private readonly SpeechSettingsStore? _speechSettings;
    private readonly IMessenger _messenger;

    private IAudioPlayer? _audioPlayer;
    private CancellationTokenSource? _ttsCts;
    private bool _ttsActive;

    // 云端分角色朗读
    private CloudSpeechService? _cloud;
    private CancellationTokenSource? _cloudCts;
    private SpokenLine[] _cloudLines = [];

    /// <summary>
    /// 这一次朗读的起点（全局字符偏移）。null = 从当前页第一句开始（顶栏喇叭的默认行为）；
    /// 选中文字「从这里开始听」会把它设成选区起点，读起来之后立刻清空，下一次点击仍按默认走。
    /// </summary>
    private long? _speechStartGlobal;

    public ReadingSpeechCoordinator(
        ReaderViewModel reader,
        TtsService tts,
        SpeechSettingsStore? speechSettings,
        IMessenger messenger,
        IAudioPlayer? audioPlayer)
    {
        _reader = reader;
        _tts = tts;
        _speechSettings = speechSettings;
        _messenger = messenger;
        _audioPlayer = audioPlayer;
    }

    internal bool IsRunning => _ttsActive;

    /// <summary>最近一次朗读实际使用的起点（测试与探针观察用；默认 = 当前页起点）。</summary>
    internal long LastSpeechStart { get; private set; }

    /// <summary>
    /// 正在进行的朗读循环。命令本身只负责启动和停止，不能 await 整个循环：
    /// AsyncRelayCommand 在执行期间 CanExecute 为 false，顶栏的朗读按钮会被禁用，
    /// 用户没法再点一次停止。任务留在这里，供测试和探针对齐时序。
    /// </summary>
    internal Task? PendingSpeechRun { get; private set; }

    private ReaderSession Session => _reader.Session;
    private SettingsViewModel Settings => _reader.Settings;
    private SpeechPanelViewModel Speech => _reader.Speech;

    public Task ToggleAsync()
    {
        if (_ttsActive)
        {
            Stop();
            return Task.CompletedTask;
        }
        if (!Session.IsOpen)
        {
            // 顶栏是 ToggleButton：按下时它已经把自己的 IsChecked 置为 true，
            // 没有书可读时要把它推回去，否则按钮看起来是「正在朗读」。
            _reader.IsTtsActive = false;
            return Task.CompletedTask;
        }

        _reader.IsCloudMode = _speechSettings?.Mode == TtsReadMode.Cloud;
        if (_reader.IsCloudMode)
        {
            // 云端朗读的进度与音色都在抽屉里，开始朗读时自动切到朗读页签
            _messenger.Send(new Messages.OpenDrawer(DrawerTab.Tts));
            PendingSpeechRun = StartCloudReadingAsync();
            return Task.CompletedTask;
        }

        ClearError();
        _ttsActive = true;
        _ttsCts = new CancellationTokenSource();
        _reader.IsTtsActive = true;
        _messenger.Send(new Messages.Toast("朗读开始"));
        PendingSpeechRun = RunSystemReadingAsync(_ttsCts.Token);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 从页面里某个字符位置开始朗读（选中文字 → 右键「从这里开始听」）。
    /// 正在读就先停再起一轮；起点交给启动路径消费：系统朗读裁掉页内前半段，
    /// 云端朗读按句找到包含该位置的句子。下一次点顶栏喇叭仍是「当前页第一句」。
    /// </summary>
    public async Task StartFromAsync(long globalOffset)
    {
        if (!Session.IsOpen) return;

        if (_ttsActive) Stop();
        _speechStartGlobal = Math.Max(0, globalOffset);
        await ToggleAsync();
    }

    public void Stop()
    {
        // 起点是「这一次起读」的，停止就作废：留着会让下一次点顶栏沿用上次选中的位置
        _speechStartGlobal = null;

        // 先摘下引用再取消：取消会让播放循环立刻走到 finally 并把 _cloud 置空，
        // 若等取消后才读字段，快速「开始 → 停止」时 cloud 可能已被抢成 null，player.Stop() 就不会被调用
        var cloud = _cloud;
        _cloud = null;
        if (cloud is not null) cloud.Changed -= OnCloudChanged;

        // CTS 由正在跑的那一轮循环在 finally 里释放：这里只取消并断开引用，
        // 避免在还有 await 挂着的时候就把 CTS 释放掉。
        _cloudCts?.Cancel();
        _cloudCts = null;

        cloud?.Stop();

        _ttsActive = false;
        _ttsCts?.Cancel();
        _tts.StopAll();
        _reader.IsTtsActive = false;
        _reader.IsTtsPaused = false;
        _reader.IsAnalyzingSpeech = false;
    }

    public void TogglePause()
    {
        if (!_reader.IsTtsActive) return;

        if (_reader.IsCloudMode && _cloud is not null)
        {
            if (_cloud.IsPaused) _cloud.Resume();
            else _cloud.Pause();
            _reader.IsTtsPaused = _cloud.IsPaused;
            return;
        }

        if (_tts.IsPaused)
        {
            _tts.Resume();
            _reader.IsTtsPaused = false;
        }
        else
        {
            _tts.Pause();
            _reader.IsTtsPaused = true;
        }
    }

    public void NextLine()
    {
        if (_cloud is null) return;
        _cloud.SkipTo(_cloud.CurrentIndex + 1);
    }

    public void PreviousLine()
    {
        if (_cloud is null) return;
        _cloud.SkipTo(Math.Max(0, _cloud.CurrentIndex - 1));
    }

    public Task RetryAsync()
    {
        ClearError();
        if (_reader.IsTtsActive) return Task.CompletedTask;
        PendingSpeechRun = StartCloudReadingAsync();
        return Task.CompletedTask;
    }

    /// <summary>换档后刷新角色行与当前句卡片上的跨档后缀（正在读的那一句照常读，不中断）。</summary>
    public void OnTierChanged()
    {
        Speech.OnTierChanged();
        if (_cloud?.CurrentLine is { } line) _reader.TtsVoiceName = Speech.VoiceLabel(line.VoiceId);
    }

    /// <summary>切换平台或豆包目录变化：刷新朗读页签的角标与角色音色名。</summary>
    public void OnCatalogChanged()
    {
        Speech.OnCatalogChanged();
        if (_cloud?.CurrentLine is { } line) _reader.TtsVoiceName = Speech.VoiceLabel(line.VoiceId);
    }

    /// <summary>
    /// 改角色音色（规范 v2.7 §3.12）：旁白写默认音色；固定角色写回本书固定表；
    /// 临时角色只改当前章内存里的队列，不落库。只影响尚未播放的句子（当前句不打断）。
    /// </summary>
    public async Task ApplyRoleVoiceAsync(string speaker, string voiceId)
    {
        if (_speechSettings is null) return;
        if (speaker == SpeechScript.NarratorSpeaker)
            await _speechSettings.SetDefaultVoiceAsync(VoiceGender.Unspecified, voiceId);
        else if (await _speechSettings.IsFixedRoleAsync(_reader.CurrentBookId, speaker))
            await _speechSettings.SetFixedRoleVoiceAsync(_reader.CurrentBookId, speaker, voiceId);

        _cloud?.SetVoiceForSpeaker(speaker, voiceId);
    }

    /// <summary>临时角色设为固定：把角色名与当前显示的音色按本书保存（当前章队列不变）。</summary>
    public async Task PinFixedRoleAsync(string speaker, string voiceId)
    {
        if (_speechSettings is null) return;
        await _speechSettings.SetFixedRoleVoiceAsync(_reader.CurrentBookId, speaker, voiceId);
    }

    /// <summary>删除固定角色：从本书固定表移除；当前章队列不变，下一章按临时角色重新分配。</summary>
    public async Task RemoveFixedRoleAsync(string speaker)
    {
        if (_speechSettings is null) return;
        await _speechSettings.RemoveFixedRoleAsync(_reader.CurrentBookId, speaker);
    }

    /// <summary>试听一个音色：合成一句样例播放，不改变任何映射。正在云端朗读时先停下。</summary>
    public async Task TrialVoiceAsync(string voiceId)
    {
        if (_speechSettings is null) return;

        // 试听要独占播放器：云端朗读还挂在同一句的 PlayAsync 上，不停下来就会两路叠音，
        // 也分不清听到的是试听还是正文。停下后要不要接着读由用户自己决定。
        if (_cloud is not null) Stop();

        try
        {
            ClearError();
            var services = _speechSettings.CreateServices();
            int speed = (int)Math.Round(Settings.Voice.Rate);
            var audio = await services.GetAudioAsync(CloudSpeechService.PreviewText, voiceId, speed);
            await EnsurePlayer().PlayAsync(audio.Data);
        }
        catch (SpeechException ex)
        {
            ShowSpeechError(ex);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("SpeechTrial", ex);
        }
        finally
        {
            // 试听结束（播完 / 被下一次试听替换 / 失败）：通知音色选择器收起「试听中」状态
            _messenger.Send(new Messages.PreviewVoiceEnded(voiceId));
        }
    }

    /// <summary>
    /// 设置 · 朗读里的试听。与页签试听走同一条路径（同样会先停下正在进行的朗读），
    /// 但设置页看不到朗读页签上的提示条，失败改用 toast 说明原因。
    /// </summary>
    public async Task PreviewVoiceAsync(string voiceId)
    {
        await TrialVoiceAsync(voiceId);
        if (_reader.HasSpeechError) _messenger.Send(new Messages.Toast(_reader.SpeechErrorText));
    }

    public void ClearError()
    {
        _reader.HasSpeechError = false;
        _reader.SpeechErrorText = string.Empty;
        _reader.SpeechErrorCanRetry = false;
        _reader.SpeechErrorCanOpenSettings = false;
    }

    public void Dispose()
    {
        _tts.Dispose();
        _audioPlayer?.Dispose();
        _audioPlayer = null;
    }

    // ---- 系统朗读 ----

    /// <summary>系统朗读循环。异常与状态回写都收在这里，不向命令冒泡。</summary>
    private async Task RunSystemReadingAsync(CancellationToken ct)
    {
        try
        {
            await TtsReadLoopAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("Tts", ex);
            _messenger.Send(new Messages.Toast("朗读中断：" + ex.Message));
        }
        finally
        {
            // 停止后立刻重新开始朗读时，旧循环可能比新的启动更晚结束。
            // 只有当前这轮仍是「在用的那一轮」才回写状态，避免把新朗读关掉。
            if (_ttsCts is { } cts && cts.Token == ct)
            {
                _ttsCts = null;
                cts.Dispose();
                _ttsActive = false;
                _reader.IsTtsActive = false;
                _reader.IsTtsPaused = false;
            }
        }
    }

    private async Task TtsReadLoopAsync(CancellationToken ct)
    {
        // 起点只对第一页生效：顶栏喇叭没有指定起点，就是「当前页第一句」
        long? startGlobal = _speechStartGlobal;
        _speechStartGlobal = null;
        LastSpeechStart = startGlobal ?? Session.Current?.GlobalOffset ?? 0;

        while (!ct.IsCancellationRequested && _ttsActive && Session.IsOpen)
        {
            // 只读当前页的可见正文：被删除的片段不在净化文本里，折叠态作者话与折叠条文案不读
            string text = Session.CurrentPageSpokenText();

            if (startGlobal is { } start && Session.Current is { } page)
            {
                // 起点是原文全局偏移；换算成页内可见正文下标再裁掉前半段
                int local = start <= page.GlobalOffset ? 0 : Session.CurrentPageSpokenOffset(start);
                text = TrimToLocal(text, local);
                startGlobal = null;
            }

            // 整页都是折叠态作者话（只剩折叠条）时没有可读正文，直接翻到下一页
            if (text.Length > 0)
                await _tts.SpeakUntilEndAsync(text, ct);
            if (ct.IsCancellationRequested || !_ttsActive) break;

            _reader.HideJumpBackCommand.Execute(null);
            bool advanced = await Session.NextPageAsync();
            if (!advanced)
            {
                _messenger.Send(new Messages.Toast("全书朗读完毕"));
                break;
            }
        }
    }

    // ---- 云端分角色朗读 ----

    /// <summary>
    /// 一章准备好的朗读材料：脚本、角色表、逐句队列，以及生成它们时用的角色映射与档位快照。
    /// 快照留着是为了在换章时发现「预取之后用户改过音色或档位」，此时按当前设置重建。
    /// </summary>
    private sealed record ChapterPlan(
        int Index,
        SpeechScript Script,
        IReadOnlyList<RoleVoice> Roster,
        SpokenLine[] Lines,
        IReadOnlyDictionary<string, string> RoleVoices,
        string TierId,
        IReadOnlyList<FixedRoleVoice> FixedRoles,
        SpokenChapterText Spoken);

    /// <summary>AI 分角色朗读：按章分析 → 切片 → 逐句合成播放；读完一章自动进入下一章。</summary>
    private async Task StartCloudReadingAsync()
    {
        // 先把起点消费掉：这一轮无论能不能读起来（没开书、没填密钥），都不该把起点留给下一次
        long? pendingStart = _speechStartGlobal;
        _speechStartGlobal = null;

        if (_speechSettings is null || Session.Book is not { } book)
        {
            _reader.IsTtsActive = false;
            return;
        }

        // 平台专属校验收口在适配器中（腾讯云查密钥；豆包先查 API Key 再查目录，目录为空时不弹第二条错误）
        var check = _speechSettings.ValidateCloudStart();
        if (!check.CanStart)
        {
            if (check.Error is { } error) ShowSpeechError(error);
            else ClearError();
            _reader.IsTtsActive = false;
            return;
        }

        ClearError();
        _ttsActive = true;
        _reader.IsTtsActive = true;
        _reader.IsTtsPaused = false;
        _reader.IsAnalyzingSpeech = true;
        _cloudCts = new CancellationTokenSource();
        var cts = _cloudCts;
        var ct = cts.Token;
        CloudSpeechService? cloud = null;

        // 起点与章节在第一个 await 之前取下来：分析/读库要几百毫秒，这期间用户可能又翻了页，
        // 晚取就会把「上次选中的位置」当成这一轮的起点
        int startChapter = Session.ChapterIndex;
        long startGlobal = pendingStart ?? Session.Current?.GlobalOffset ?? 0;
        LastSpeechStart = startGlobal;
        long bookId = _reader.CurrentBookId;

        try
        {
            var services = _speechSettings.CreateServices();
            cloud = new CloudSpeechService(services, EnsurePlayer());
            cloud.Changed += OnCloudChanged;
            _cloud = cloud;

            var builder = services.CreateBuilder();
            var fixedRoles = await _speechSettings.GetFixedRolesAsync(bookId, ct);
            IReadOnlyDictionary<string, string> roleVoices =
                await _speechSettings.GetEffectiveRoleVoicesAsync(bookId, ct);
            var knownRoles = new List<string>();
            int chapterCount = Session.Chapters.Count;

            // 准备一章：读文本 → 取脚本（未命中缓存时调用分析）→ 角色表与逐句队列。
            // 只依赖传入的固定角色快照 / 映射与档位、不写库，因此可以在后台提前为下一章调用。
            async Task<ChapterPlan?> PlanAsync(
                int index,
                IReadOnlyList<FixedRoleVoice> fixedSnapshot,
                IReadOnlyDictionary<string, string> roles,
                IReadOnlyList<string> known)
            {
                if (index < 0 || index >= chapterCount) return null;
                string raw = await book.LoadChapterTextAsync(index, ct);
                // 只把可见正文送进脚本：被删除的片段已不在净化文本里，折叠态作者话整段剔除
                // （折叠条文案不读，展开的作者话照常读）；脚本偏移随后映射回原文坐标
                var spoken = SpokenChapterText.Create(
                    Settings.Replacement.CleanChapter(raw), note => Session.IsNoteExpanded(index, note));
                var script = await services.GetScriptAsync(spoken.Text, known, ct);
                string tier = _speechSettings.TierId;
                var roster = builder.BuildRoster(script, roles, tier);
                var lines = MapLinesToRaw(builder.Build(script, roster), spoken);
                return new ChapterPlan(index, script, roster, lines, roles, tier, fixedSnapshot, spoken);
            }

            // 预取下一章：脚本分析（AI 调用）与本章播放并行；第一句的合成等本章最后一句开始播放再做，
            // 保持「同一时刻只有一个合成请求」。失败先记下来，等真的读到下一章再按正常路径报错。
            async Task<(ChapterPlan? Plan, Exception? Error)> PrefetchNextAsync(
                int index,
                IReadOnlyList<FixedRoleVoice> fixedSnapshot,
                IReadOnlyDictionary<string, string> roles,
                IReadOnlyList<string> known,
                Task lastLinePlaying)
            {
                try
                {
                    var plan = await PlanAsync(index, fixedSnapshot, roles, known);
                    if (plan is null || plan.Lines.Length == 0) return (plan, null);

                    await lastLinePlaying.WaitAsync(ct);
                    var first = plan.Lines[0];
                    try
                    {
                        await services.GetAudioAsync(
                            first.Text, first.VoiceId, (int)Math.Round(Settings.Voice.Rate),
                            first.Emotion, first.EmotionIntensity, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        // 停止朗读时正常取消
                    }
                    catch (Exception)
                    {
                        // 合成失败不在这里报错：正式播放时会按正常路径重试并给出提示
                    }
                    return (plan, null);
                }
                catch (OperationCanceledException)
                {
                    return (null, null);
                }
                catch (Exception ex)
                {
                    return (null, ex);
                }
            }

            Task<(ChapterPlan? Plan, Exception? Error)>? prefetch = null;

            for (int chapter = startChapter; chapter < chapterCount; chapter++)
            {
                ct.ThrowIfCancellationRequested();

                ChapterPlan? plan = null;
                if (prefetch is not null)
                {
                    // 预取还没完成（例如从章末起读、下一章的准备没跟上）：进入「分析中」状态，
                    // 免得这段等待表现成「状态显示在线，却半天没有声音」
                    if (!prefetch.IsCompleted) _reader.IsAnalyzingSpeech = true;
                    var (prepared, prefetchError) = await prefetch;
                    prefetch = null;
                    if (prefetchError is not null) throw prefetchError;
                    if (prepared is { } fetched)
                    {
                        // 预取之后用户可能改了角色音色或档位：与快照不一致就按当前设置重建，
                        // 否则下一章会沿用改之前的音色
                        var latest = await _speechSettings.GetEffectiveRoleVoicesAsync(bookId, ct);
                        var latestFixed = await _speechSettings.GetFixedRolesAsync(bookId, ct);
                        string tierNow = _speechSettings.TierId;
                        if (tierNow == fetched.TierId && SameRoleVoices(latest, fetched.RoleVoices))
                        {
                            plan = fetched;
                        }
                        else
                        {
                            // 固定表新增 / 删除 / 改了音色、或切过档：按最新快照重建角色表与队列
                            var roster = builder.BuildRoster(fetched.Script, latest, tierNow);
                            plan = fetched with
                            {
                                Roster = roster,
                                // 预取时已经把偏移映射回原文，这里重建队列要沿用同一份朗读文本映射
                                Lines = MapLinesToRaw(builder.Build(fetched.Script, roster), fetched.Spoken),
                                RoleVoices = latest,
                                TierId = tierNow,
                                FixedRoles = latestFixed,
                            };
                        }
                    }
                }
                if (plan is null)
                {
                    fixedRoles = await _speechSettings.GetFixedRolesAsync(bookId, ct);
                    roleVoices = await _speechSettings.GetEffectiveRoleVoicesAsync(bookId, ct);
                    plan = await PlanAsync(chapter, fixedRoles, roleVoices, knownRoles);
                }
                if (plan is null) break;

                foreach (var role in plan.Script.Roles)
                    if (!knownRoles.Contains(role.Name)) knownRoles.Add(role.Name);

                // 固定角色沿用保存音色、不参与自动分配；临时角色每章按当前档位、性别与年龄重新分配，
                // 只在当前章内存里生效，不写入固定表
                roleVoices = plan.RoleVoices;
                fixedRoles = plan.FixedRoles;
                _cloudLines = plan.Lines;
                Speech.LoadRoster(BuildRoleEntries(plan.Roster, plan.FixedRoles));
                if (_cloudLines.Length == 0) continue;

                int startLine = 0;
                if (chapter == startChapter)
                {
                    long local = startGlobal - Session.Chapters[chapter].CharOffset;
                    startLine = FindStartLine(_cloudLines, local);
                    if (startLine >= _cloudLines.Length) continue;   // 本章已读完，接着读下一章
                }

                _reader.IsAnalyzingSpeech = false;
                cloud.ChapterIndex = chapter;

                // 本章最后一句真正开始播放时打开闸门，下一章第一句的预取合成从这时才开始
                var speaker = cloud;
                var lastLinePlaying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnLinePlaying(object? sender, EventArgs e)
                {
                    if (speaker.CurrentIndex >= speaker.LineCount - 1)
                        lastLinePlaying.TrySetResult();
                }

                speaker.LinePlaying += OnLinePlaying;
                try
                {
                    if (chapter + 1 < chapterCount)
                    {
                        prefetch = PrefetchNextAsync(chapter + 1,
                            fixedRoles, roleVoices, knownRoles.ToArray(), lastLinePlaying.Task);
                    }

                    bool completed = await cloud.SpeakAsync(_cloudLines, startLine,
                        (int)Math.Round(Settings.Voice.Rate), ct);
                    if (!completed) return;
                }
                finally
                {
                    speaker.LinePlaying -= OnLinePlaying;
                }
            }

            if (!ct.IsCancellationRequested)
                _messenger.Send(new Messages.Toast("全书朗读完毕"));
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (SpeechException ex)
        {
            ShowSpeechError(ex);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("CloudTts", ex);
            ShowSpeechError(new SpeechException(SpeechErrorKind.Server, "朗读失败：" + ex.Message));
        }
        finally
        {
            if (cloud is not null && ReferenceEquals(_cloud, cloud))
            {
                cloud.Changed -= OnCloudChanged;
                _cloud = null;
            }

            // 停止后立刻重新开始朗读时，旧的一轮也可能走到这里；
            // 只有它仍然是当前这一轮，才回写状态。
            if (ReferenceEquals(_cloudCts, cts))
            {
                _cloudCts = null;
                _ttsActive = false;
                _reader.IsTtsActive = false;
                _reader.IsTtsPaused = false;
                _reader.IsAnalyzingSpeech = false;
            }
            cts.Dispose();
        }
    }

    /// <summary>播放进度变化：更新卡片，并把页码跟到当前句所在页（只前进，不回退重读）。</summary>
    private void OnCloudChanged(object? sender, EventArgs e)
    {
        if (_cloud is not { CurrentLine: { } line } cloud) return;

        _reader.TtsSpeaker = line.Speaker;
        _reader.TtsVoiceName = Speech.VoiceLabel(line.VoiceId);
        _reader.TtsLinePreview = line.Text.Length <= 40 ? line.Text : line.Text[..40] + "…";
        _reader.TtsLineIndex = cloud.CurrentIndex;
        _reader.TtsLineCount = cloud.LineCount;
        _reader.IsTtsPaused = cloud.IsPaused;
        Speech.SetCurrentSpeaker(line.Speaker, cloud.IsPaused);
        _ = FollowLineAsync(cloud.ChapterIndex, line);
    }

    private async Task FollowLineAsync(int chapter, SpokenLine line)
    {
        try
        {
            if (line.ChapterOffset < 0) return;
            if (Session.Current is not { } page) return;
            if (chapter < 0 || chapter >= Session.Chapters.Count) return;

            // 一律按全书位置比较，不要求当前页和这句同章：换章后的第一句本来就在下一页（下一章），
            // 当前页还在上一章，按同章判断会把跨章跟随整个挡掉（BUG-12）
            long global = Session.Chapters[chapter].CharOffset + line.ChapterOffset;
            // 页末用原文覆盖范围的终点：净化后页内可见字数少了，不能再用可见文本长度当原文终点
            long pageEnd = page.GlobalEndOffset > page.GlobalOffset
                ? page.GlobalEndOffset
                : page.GlobalOffset + page.Slice.Text.Length;
            if (!ShouldFollowLine(global, pageEnd))
                return;

            _reader.HideJumpBackCommand.Execute(null);
            await Session.SeekToOffsetAsync(global);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("SpeechFollow", ex);
        }
    }

    private IAudioPlayer EnsurePlayer() => _audioPlayer ??= new WaveOutAudioPlayer();

    private void ShowSpeechError(SpeechException ex)
    {
        _reader.HasSpeechError = true;
        _reader.SpeechErrorText = ex.Message;
        _reader.SpeechErrorCanRetry = ex.CanRetry;
        _reader.SpeechErrorCanOpenSettings = ex.CanOpenSettings;
        if (ex.Detail is { Length: > 0 } detail)
            App.WriteCrashLog("Speech", new InvalidOperationException($"{ex.Kind}: {detail}"));
    }

    // ---- 静态纯逻辑辅助 ----

    /// <summary>按全局起点裁掉页内前半段（系统朗读从选中处开口）。页外或页首返回原文。</summary>
    internal static string TrimToStart(string pageText, long pageGlobal, long startGlobal)
    {
        if (string.IsNullOrEmpty(pageText)) return pageText;
        int local = (int)Math.Clamp(startGlobal - pageGlobal, 0, pageText.Length);
        return pageText[local..];
    }

    /// <summary>从页内可见正文的指定下标开始保留（系统朗读从选中处开口）。</summary>
    internal static string TrimToLocal(string pageText, int localIndex)
    {
        if (string.IsNullOrEmpty(pageText)) return pageText;
        int local = Math.Clamp(localIndex, 0, pageText.Length);
        return pageText[local..];
    }

    /// <summary>
    /// 把朗读脚本里的偏移（朗读文本坐标）映射回原文坐标：起点取所在可见段的开头、
    /// 终点取所在可见段的结尾（被删除 / 折叠的区间不并入）。偏移未知的句子保持 -1。
    /// </summary>
    internal static SpokenLine[] MapLinesToRaw(IEnumerable<SpokenLine> lines, SpokenChapterText spoken)
    {
        var mapped = new List<SpokenLine>();
        foreach (var line in lines)
        {
            if (line.ChapterOffset < 0)
            {
                mapped.Add(line with { ChapterOffset = -1, ChapterEndOffset = -1 });
                continue;
            }
            int start = Math.Clamp(line.ChapterOffset, 0, spoken.Text.Length);
            int end = Math.Clamp(line.ChapterOffset + line.Text.Length, start, spoken.Text.Length);
            mapped.Add(line with
            {
                ChapterOffset = spoken.RawStartAt(start),
                ChapterEndOffset = spoken.RawEndAt(end),
            });
        }
        return mapped.ToArray();
    }

    /// <summary>
    /// 朗读跟随只在「这一句已经越过当前页末尾」时翻页，绝不往回拽。
    /// 越过页末才跟随，同时满足两件事：朗读自己推进时翻页；用户往后或往前翻时页面都留在用户手上。
    /// </summary>
    internal static bool ShouldFollowLine(long lineGlobal, long pageEnd)
        => lineGlobal >= pageEnd;

    /// <summary>
    /// 把「分析角色表 + 本书固定角色表」合成面板条目：旁白与本章出场角色按分析顺序在前，
    /// 本章未出场的固定角色按固定表顺序追加在后（只展示、不参与朗读）。
    /// </summary>
    private static List<SpeechRoleEntry> BuildRoleEntries(
        IReadOnlyList<RoleVoice> roster,
        IReadOnlyList<FixedRoleVoice> fixedRoles)
    {
        var fixedNames = fixedRoles.Select(r => r.Speaker).ToHashSet(StringComparer.Ordinal);
        var presentNames = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<SpeechRoleEntry>();
        foreach (var role in roster)
        {
            string speaker = SpeechScriptBuilder.Normalize(role.Speaker);
            presentNames.Add(speaker);
            bool narrator = speaker == SpeechScript.NarratorSpeaker;
            entries.Add(new SpeechRoleEntry(
                speaker,
                role.Gender,
                role.VoiceId,
                !narrator && fixedNames.Contains(speaker),
                IsPresent: true));
        }
        foreach (var fixedRole in fixedRoles)
        {
            if (presentNames.Contains(fixedRole.Speaker)) continue;
            entries.Add(new SpeechRoleEntry(
                fixedRole.Speaker,
                RoleGender.Unknown,
                fixedRole.VoiceId,
                IsFixed: true,
                IsPresent: false));
        }
        return entries;
    }

    /// <summary>两份角色映射是否相同（与遍历顺序无关）。</summary>
    private static bool SameRoleVoices(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (role, voiceId) in a)
            if (!b.TryGetValue(role, out var other) || !string.Equals(voiceId, other, StringComparison.Ordinal))
                return false;
        return true;
    }

    /// <summary>
    /// 起点位置在队列里的位置：第一句「结束位置越过起点」的句子。
    /// 偏移未知（-1，模型改了字、定位失败）的句子不能当作命中；
    /// 起点在第一个已知段之前（含页首）时仍从第一句读。
    /// </summary>
    private static int FindStartLine(IReadOnlyList<SpokenLine> lines, long localOffset)
    {
        int firstKnown = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].ChapterOffset < 0) continue;
            firstKnown = i;
            break;
        }

        // 全章都没有可用位置：只能从第一句读
        if (firstKnown < 0) return 0;
        // 起点落在第一个已知段之前：无法证明前面那些未知段在起点之后，从第一句读
        if (localOffset < lines[firstKnown].ChapterOffset) return 0;

        int reached = firstKnown;
        for (int i = firstKnown; i < lines.Count; i++)
        {
            if (lines[i].ChapterOffset < 0) continue;
            if (lines[i].EndOffset > localOffset) return i;
            reached = i + 1;
        }
        return Math.Min(reached, lines.Count);
    }
}
