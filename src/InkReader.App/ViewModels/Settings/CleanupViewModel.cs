using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.Core.Cleanup;
using InkReader.Core.IO;

namespace InkReader.App.ViewModels.Settings;

/// <summary>内置规则确认卡上的一行（勾选项）。</summary>
public partial class CleanupConfirmItemVm : ObservableObject
{
    private readonly Action _onChanged;

    public CleanupConfirmItemVm(CleanupRule rule, Action onChanged)
    {
        Rule = rule;
        _onChanged = onChanged;
    }

    public CleanupRule Rule { get; }
    public string Id => Rule.Id;
    public string Name => Rule.Name;
    public string Description => BuiltinCleanupRules.Describe(Rule.Id);

    /// <summary>是否勾选启用。默认全部勾选。</summary>
    [ObservableProperty]
    private bool _isChecked = true;

    partial void OnIsCheckedChanged(bool value) => _onChanged();
}

/// <summary>候选水印的一行（示例行 + 出现章数 + 启用 / 忽略）。</summary>
public sealed class CleanupCandidateVm
{
    public CleanupCandidateVm(CleanupCandidate candidate)
    {
        Key = CleanupBookScanner.CandidateKey(candidate.Text);
        Text = candidate.Text;
        DisplayText = CleanupViewModel.MiddleEllipsis(candidate.Text, 36);
        Meta = $"出现于 {CleanupViewModel.FormatCount(candidate.Chapters)} / {CleanupViewModel.FormatCount(candidate.TotalChapters)} 章";
    }

    /// <summary>候选的归一化键（用于忽略表与生成规则）。</summary>
    public string Key { get; }

    /// <summary>示例行原文（去首尾空白）。</summary>
    public string Text { get; }

    /// <summary>单行展示文本：过长时中间截断、保留首尾。</summary>
    public string DisplayText { get; }

    public string Meta { get; }
}

/// <summary>规则列表中的一行：名称、标签、meta 与启用开关。</summary>
public partial class CleanupRuleRowVm : ObservableObject
{
    private readonly Action<CleanupRuleRowVm, bool> _onToggled;
    private bool _silent;

    public CleanupRuleRowVm(CleanupRule rule, Action<CleanupRuleRowVm, bool> onToggled)
    {
        Rule = rule;
        _onToggled = onToggled;
        _isEnabled = rule.Enabled;
    }

    public CleanupRule Rule { get; }

    public string Name => Rule.Name;

    /// <summary>「内置」标签。</summary>
    public bool ShowBuiltinTag => Rule.Kind == CleanupRuleKind.Builtin;

    /// <summary>「自建」标签。</summary>
    public bool ShowCustomTag => Rule.Kind == CleanupRuleKind.Custom;

    /// <summary>「仅本书」标签（本书学习规则只显示它）。</summary>
    public bool ShowBookTag => Rule.Scope == CleanupScope.Book;

    [ObservableProperty]
    private bool _isEnabled;

    /// <summary>「正文 · 整行 · 已命中 12 处」一类的固定格式说明。</summary>
    [ObservableProperty]
    private string _meta = string.Empty;

    partial void OnIsEnabledChanged(bool value)
    {
        if (_silent) return;
        _onToggled(this, value);
    }

    /// <summary>由视图模型同步开关状态时使用，不回调切换命令。</summary>
    public void SetEnabledSilently(bool value)
    {
        _silent = true;
        try { IsEnabled = value; }
        finally { _silent = false; }
    }
}

/// <summary>
/// 设置 › 正文净化：规则配置、确认流程、本书统计与候选水印、后台扫描与持久化。
///
/// 对外只暴露三件事：
/// 1) <see cref="Engine"/> / <see cref="CleanChapter"/> / <see cref="CleanTitle"/> 供阅读与搜索使用；
/// 2) <see cref="Changed"/> 在生效规则或总开关变化时通知阅读页重排与搜索失效；
/// 3) 面板绑定用的属性与命令（规则列表、统计数字、确认卡、候选、编辑入口）。
/// </summary>
public partial class CleanupViewModel : ObservableObject
{
    private readonly SettingsStore _store;
    private readonly IMessenger _messenger;

    private CleanupGlobalProfile _global = CleanupProfiles.CreateDefaultGlobal();
    private CleanupBookProfile _book = new();
    private long _bookId;
    private BookContext? _bookContext;
    private CleanupBookReport? _report;
    private CancellationTokenSource? _scanCts;
    private int _scanGeneration;
    private bool _isScanning;
    private int _scanDone;
    private int _scanTotal;

    public CleanupViewModel(SettingsStore store, IMessenger messenger)
    {
        _store = store;
        _messenger = messenger;
        Editor = new CleanupRuleEditorViewModel(this);
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(CleanupRuleEditorViewModel.IsOpen)) return;
            OnPropertyChanged(nameof(IsOpenEditor));
            OnPropertyChanged(nameof(IsListOpen));
        };
        RefreshConfirmItems();
        RebuildEngine();
    }

    /// <summary>规则或总开关变化：当前文本需要按新规则重排，搜索结果需要清空。</summary>
    public event EventHandler? Changed;

    /// <summary>三级规则编辑（面板内视图）。</summary>
    public CleanupRuleEditorViewModel Editor { get; }

    /// <summary>当前生效的净化引擎快照（总开关关闭或没有启用规则时为空引擎）。</summary>
    public CleanupEngine Engine { get; private set; } = CleanupEngine.Empty;

    /// <summary>正在编辑规则（三级视图打开）。</summary>
    public bool IsOpenEditor => Editor.IsOpen;

    /// <summary>规则面板列表态（非编辑态）。</summary>
    public bool IsListOpen => !Editor.IsOpen;

    /// <summary>当前后台扫描任务（测试与诊断用）。</summary>
    internal Task? PendingScan { get; private set; }

    // ---- 供阅读 / 搜索使用 -------------------------------------------------

    /// <summary>净化一章正文。无生效规则时返回恒等结果。</summary>
    public CleanedChapter CleanChapter(string rawText) => Engine.CleanChapter(rawText);

    /// <summary>清洗章节标题（仅显示用）。</summary>
    public string CleanTitle(string? rawTitle)
    {
        if (string.IsNullOrEmpty(rawTitle)) return rawTitle ?? string.Empty;
        return Engine.CleanTitle(rawTitle).Title;
    }

    // ---- 状态 -------------------------------------------------------------

    public CleanupGlobalProfile Global => _global;

    public CleanupBookProfile BookProfile => _book;

    public long BookId => _bookId;

    public bool HasBook => _bookId > 0 && _bookContext is not null;

    /// <summary>内置规则尚未确认（首次升级）：入口显示「待确认」，打开书提示附带数量。</summary>
    public bool IsPendingConfirmation => _global.Confirmation == CleanupConfirmState.Pending;

    /// <summary>已选择「暂不启用」：确认卡收成弱提示。</summary>
    public bool IsConfirmationSkipped => _global.Confirmation == CleanupConfirmState.Skipped;

    /// <summary>打开 TXT 完成提示的追加文案；已确认 / 已跳过时为空。</summary>
    public string OpenToastSuffix => IsPendingConfirmation
        ? $" · {BuiltinCleanupRules.Count} 条正文净化规则待确认"
        : string.Empty;

    /// <summary>内置规则确认卡上的 7 个勾选项。</summary>
    public ObservableCollection<CleanupConfirmItemVm> ConfirmItems { get; } = [];

    /// <summary>当前书的规则行（内置 → 本书学习 → 自建）。</summary>
    public ObservableCollection<CleanupRuleRowVm> Rules { get; } = [];

    /// <summary>当前书的候选水印（已排除已忽略与已处理）。</summary>
    public ObservableCollection<CleanupCandidateVm> Candidates { get; } = [];

    public int CheckedCount => ConfirmItems.Count(i => i.IsChecked);

    public string EnableSelectedText => $"启用所选（{CheckedCount} 条）";

    /// <summary>确认卡标题右侧的规则条数。</summary>
    public string ConfirmCountText => $"{ConfirmItems.Count} 条";

    public bool CanEnableSelected => CheckedCount > 0;

    public int TotalRuleCount => VisibleRules().Count;

    public int EnabledRuleCount => VisibleRules().Count(r => r.Enabled);

    public string EnabledCountText => $"已启用 {EnabledRuleCount} / {TotalRuleCount}";

    public bool HasEnabledRules => EnabledRuleCount > 0;

    /// <summary>确认卡：仅「未确认」时显示。</summary>
    public bool ShowConfirmCard => IsPendingConfirmation;

    /// <summary>暂不启用弱提示：仅「已跳过」时显示。</summary>
    public bool ShowSkippedHint => IsConfirmationSkipped;

    /// <summary>规则列表与恢复默认：已确认或未确认时显示，「已跳过」时隐藏。</summary>
    public bool ShowRulesPanel => !IsConfirmationSkipped;

    /// <summary>总开关打开但没有任何启用规则时的警告行。</summary>
    public bool ShowMasterWarning => IsMasterEnabled && !HasEnabledRules;

    /// <summary>本书统计卡：总开关打开且至少有一条启用规则时显示。</summary>
    public bool ShowStatsCard => IsMasterEnabled && HasEnabledRules;

    public bool ShowStatsGrid => ShowStatsCard && HasBook;

    public bool ShowNoBookNotice => ShowStatsCard && !HasBook;

    public bool ShowCandidatesCard => ShowStatsCard && HasBook && Candidates.Count > 0;

    public string CandidateCountText => $"{Candidates.Count} 条";

    public string RulesEmptyText => "还没有规则";

    /// <summary>规则列表为空时显示的入口。</summary>
    public bool ShowRulesEmpty => ShowRulesPanel && Rules.Count == 0;

    // ---- 总开关 -----------------------------------------------------------

    /// <summary>「净化当前 TXT」总开关（默认关）。</summary>
    public bool IsMasterEnabled
    {
        get => _global.MasterEnabled;
        set
        {
            if (_global.MasterEnabled == value) return;
            _ = RunSafelyAsync(() => SetMasterAsync(value));
        }
    }

    /// <summary>打开 / 关闭总开关：立即生效并对当前页重排；关闭时保留规则配置、确认状态与统计。</summary>
    public async Task SetMasterAsync(bool enabled)
    {
        if (_global.MasterEnabled == enabled) return;
        _global.MasterEnabled = enabled;
        OnPropertyChanged(nameof(IsMasterEnabled));
        await PersistGlobalAsync();
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
        await RestartScanIfNeededAsync();
    }

    // ---- 内置规则确认 -------------------------------------------------------

    /// <summary>「启用所选（N 条）」：勾选项启用、未勾选项停用，总开关打开，标记已确认。</summary>
    public async Task EnableSelectedAsync()
    {
        var checkedIds = ConfirmItems.Where(i => i.IsChecked).Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        if (checkedIds.Count == 0) return;

        int enabled = 0;
        foreach (var rule in _global.Rules)
        {
            if (rule.Kind != CleanupRuleKind.Builtin) continue;
            rule.Enabled = checkedIds.Contains(rule.Id);
            if (rule.Enabled) enabled++;
        }
        _global.MasterEnabled = true;
        _global.Confirmation = CleanupConfirmState.Confirmed;
        RefreshConfirmItems();
        OnPropertyChanged(nameof(IsMasterEnabled));
        await PersistGlobalAsync();
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
        _messenger.Send(new Messages.Toast($"已启用 {enabled} 条净化规则"));
        await RestartScanIfNeededAsync();
    }

    /// <summary>「暂不启用」：全部内置停用、总开关保持关、标记已跳过。</summary>
    public async Task SkipConfirmationAsync()
    {
        foreach (var rule in _global.Rules)
            if (rule.Kind == CleanupRuleKind.Builtin) rule.Enabled = false;
        _global.MasterEnabled = false;
        _global.Confirmation = CleanupConfirmState.Skipped;
        await PersistGlobalAsync();
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
        _messenger.Send(new Messages.Toast("内置规则已暂不启用"));
    }

    /// <summary>点击「内置规则已暂不启用 · 重新选择 ›」：确认卡重新展开，勾选恢复全选。</summary>
    public async Task ReopenConfirmationAsync()
    {
        if (_global.Confirmation != CleanupConfirmState.Skipped) return;
        _global.Confirmation = CleanupConfirmState.Pending;
        _global.MasterEnabled = false;
        foreach (var rule in _global.Rules)
            if (rule.Kind == CleanupRuleKind.Builtin) rule.Enabled = false;
        RefreshConfirmItems(allChecked: true);
        await PersistGlobalAsync();
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ---- 规则开关、保存、删除、恢复默认 ----------------------------------------

    /// <summary>切换一条规则的启用状态并立即持久化、重建引擎、通知阅读页。</summary>
    public async Task SetRuleEnabledAsync(CleanupRule rule, bool enabled)
    {
        if (rule.Enabled == enabled) return;
        rule.Enabled = enabled;
        await PersistOwnerAsync(rule);
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
        await RestartScanIfNeededAsync();
    }

    /// <summary>保存规则编辑结果（<paramref name="original"/> 为 null 表示新建）。</summary>
    public async Task SaveRuleAsync(CleanupRule? original, CleanupRule updated)
    {
        bool editedBuiltin = false;
        if (original is null)
        {
            _global.Rules.Add(updated);
            await PersistGlobalAsync();
        }
        else if (_book.Rules.Contains(original))
        {
            int index = _book.Rules.IndexOf(original);
            _book.Rules[index] = updated;
            await PersistBookAsync();
        }
        else
        {
            int index = _global.Rules.IndexOf(original);
            if (index < 0) return;
            _global.Rules[index] = updated;
            editedBuiltin = original.Kind == CleanupRuleKind.Builtin;
            if (editedBuiltin) _global.Confirmation = CleanupConfirmState.Confirmed;
            await PersistGlobalAsync();
        }

        if (editedBuiltin) RefreshConfirmItems();
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
        _messenger.Send(new Messages.Toast("规则已保存"));
        await RestartScanIfNeededAsync();
    }

    /// <summary>删除一条自建规则。</summary>
    public async Task DeleteRuleAsync(CleanupRule rule)
    {
        if (rule.Kind != CleanupRuleKind.Custom) return;
        bool removed = _global.Rules.Remove(rule);
        if (removed) await PersistGlobalAsync();
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
        _messenger.Send(new Messages.Toast("规则已删除"));
        await RestartScanIfNeededAsync();
    }

    /// <summary>内置 7 条重置为默认并启用、标记已确认；总开关状态不变；自建与本书规则不受影响。</summary>
    public async Task ResetBuiltinsAsync()
    {
        CleanupProfiles.ResetBuiltinsToEnabled(_global);
        RefreshConfirmItems();
        await PersistGlobalAsync();
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
        _messenger.Send(new Messages.Toast("内置规则已恢复默认"));
        await RestartScanIfNeededAsync();
    }

    /// <summary>「恢复内置规则默认」确认框。</summary>
    public void RequestResetBuiltins()
        => _messenger.Send(new Messages.Confirm(
            "恢复内置规则默认？",
            "内置规则的名称、匹配与替换恢复初始值并重新启用；自建规则和本书规则不受影响。",
            "恢复默认",
            () => _ = RunSafelyAsync(ResetBuiltinsAsync)));

    // ---- 候选水印 -----------------------------------------------------------

    /// <summary>启用一条候选水印：生成仅当前书的「整行」规则并加入规则列表。</summary>
    public async Task EnableCandidateAsync(CleanupCandidateVm? candidate)
    {
        if (candidate is null || !HasBook) return;
        Candidates.Remove(candidate);

        var rule = new CleanupRule
        {
            Id = $"learned.{_bookId}.{Guid.NewGuid():N}",
            Name = "本书水印 · " + MiddleEllipsis(candidate.Text, 12),
            Target = CleanupTarget.Body,
            Scope = CleanupScope.Book,
            Kind = CleanupRuleKind.Learned,
            Pattern = "^" + Regex.Escape(candidate.Key) + "$",
            Replacement = string.Empty,
            Enabled = true,
            BookId = _bookId,
        };
        _book.Rules.Add(rule);
        await PersistBookAsync();
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
        _messenger.Send(new Messages.Toast("已启用本书水印规则"));
        await RestartScanIfNeededAsync();
    }

    /// <summary>忽略一条候选水印：记入本书忽略表，不再提示。</summary>
    public async Task IgnoreCandidateAsync(CleanupCandidateVm? candidate)
    {
        if (candidate is null) return;
        Candidates.Remove(candidate);
        if (!_book.Ignored.Contains(candidate.Key, StringComparer.Ordinal))
        {
            _book.Ignored.Add(candidate.Key);
            await PersistBookAsync();
        }
        OnPropertyChanged(string.Empty);
        _messenger.Send(new Messages.Toast("已忽略该候选"));
    }

    // ---- 当前书：挂载、扫描、卸载 --------------------------------------------

    /// <summary>加载全局净化配置（启动时调用一次）。</summary>
    public async Task LoadAsync()
    {
        string? json = await _store.GetSettingAsync<string>(SettingsStore.KeyCleanupGlobal);
        string? master = await _store.GetSettingAsync<string>(SettingsStore.KeyCleanupMaster);
        var global = CleanupProfiles.LoadGlobal(json);
        if (master is not null) global.MasterEnabled = master == "1";
        _global = global;
        RefreshConfirmItems();
        RebuildEngine();
        RefreshRows();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// 打开书之后调用：载入本书规则 / 忽略表，重建引擎并在后台开始统计。
    /// 不等待全书扫描：扫描只影响设置面板的统计展示，不能拖慢进入阅读页；
    /// 需要等扫描结束的调用方（测试 / 探针）自行 await <see cref="PendingScan"/>。
    /// </summary>
    public async Task AttachBookAsync(long bookId, BookContext context, string bookTitle)
    {
        CancelScan();
        _bookId = bookId;
        _bookContext = context;
        BookTitle = bookTitle;

        string? json = await _store.GetSettingAsync<string>(SettingsStore.CleanupBookKey(bookId));
        if (_bookId != bookId) return;   // 等待期间已经切到别的书

        _book = CleanupProfiles.LoadBook(json);
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
        PendingScan = ScanCoreAsync();
    }

    /// <summary>关闭书时调用：取消扫描并清空本书专属状态。</summary>
    public void DetachBook()
    {
        CancelScan();
        _bookId = 0;
        _bookContext = null;
        _book = new CleanupBookProfile();
        BookTitle = string.Empty;
        _report = null;
        Candidates.Clear();
        _isScanning = false;
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>重新执行本书统计（规则 / 总开关变化后调用；不满足统计条件时清空）。</summary>
    public async Task RestartScanIfNeededAsync()
    {
        var task = ScanCoreAsync();
        PendingScan = task;
        await task;
    }

    private async Task ScanCoreAsync()
    {
        CancelScan();

        if (!ShowStatsCard || _bookContext is not { } context)
        {
            // 总开关关闭时保留上一次统计结果与候选（界面不显示统计卡与候选卡），
            // 规则列表的命中数与统计不丢；重新打开总开关后再按新规则重扫。
            if (!IsMasterEnabled)
            {
                _isScanning = false;
                RefreshAll();
                return;
            }
            _report = null;
            Candidates.Clear();
            _isScanning = false;
            RefreshAll();
            return;
        }

        int generation = _scanGeneration;
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        var engine = Engine;
        var ignored = _book.Ignored.ToList();

        _report = null;
        Candidates.Clear();
        _isScanning = true;
        _scanDone = 0;
        _scanTotal = context.Index.Chapters.Count;
        RefreshAll();

        var uiProgress = new Progress<CleanupScanProgress>(p =>
        {
            if (generation != _scanGeneration) return;
            _scanDone = p.Done;
            _scanTotal = p.Total;
            OnPropertyChanged(nameof(FooterLineText));
        });
        // 后台扫描每章回调一次；整本大书可达上千章，节流后再投递到 UI 线程，
        // 避免进度通知洪峰占用 UI 线程、影响打开后的翻页与输入。
        var progress = new ScanProgressThrottle(uiProgress);

        try
        {
            var report = await Task.Run(
                () => CleanupBookScanner.ScanAsync(context, engine, ignored, progress, cts.Token), cts.Token);
            if (generation != _scanGeneration) return;

            _report = report;
            _isScanning = false;
            Candidates.Clear();
            foreach (var candidate in report.Candidates)
                Candidates.Add(new CleanupCandidateVm(candidate));
            RefreshAll();
        }
        catch (OperationCanceledException)
        {
            // 切书、关书或规则再次变化：本次结果作废
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("CleanupScan", ex);
            if (generation == _scanGeneration)
            {
                _isScanning = false;
                RefreshAll();
            }
        }
        finally
        {
            if (ReferenceEquals(_scanCts, cts)) _scanCts = null;
            cts.Dispose();
        }
    }

    private void CancelScan()
    {
        _scanGeneration++;
        _scanCts?.Cancel();
        _scanCts = null;
    }

    // ---- 本书统计展示 -------------------------------------------------------

    [ObservableProperty]
    private string _bookTitle = string.Empty;

    /// <summary>四项统计的数字文本（扫描中为「…」）。</summary>
    public string DeletedLinesText => StatText(r => r.DeletedLines);
    public string InlineHitsText => StatText(r => r.InlineHits);
    public string DuplicateParagraphsText => StatText(r => r.DuplicateParagraphs);
    public string AuthorNotesText => StatText(r => r.AuthorNotes);

    /// <summary>「标题清洗 N 处 · 候选水印 M 条」；为 0 的项省略。</summary>
    public string SummaryLineText
    {
        get
        {
            if (_isScanning || _report is null) return string.Empty;
            var parts = new List<string>(2);
            if (_report.TitleCleaned > 0) parts.Add($"标题清洗 {FormatCount(_report.TitleCleaned)} 处");
            if (Candidates.Count > 0) parts.Add($"候选水印 {Candidates.Count} 条");
            return string.Join(" · ", parts);
        }
    }

    public bool HasSummaryLine => SummaryLineText.Length > 0;

    /// <summary>
    /// 统计卡底部状态行：扫描中显示进度，扫描完无命中显示「未发现可净化的内容」；
    /// 有命中时留空（卡片底部另有固定的「原文文件未被修改」一行，避免重复显示）。
    /// </summary>
    public string FooterLineText
    {
        get
        {
            if (_isScanning)
                return _scanTotal > 0
                    ? $"正在统计当前书 {_scanDone} / {_scanTotal} 章…"
                    : "正在统计当前书…";
            if (_report is null) return string.Empty;
            if (_report.IsEmpty) return "未发现可净化的内容";
            return string.Empty;
        }
    }

    private string StatText(Func<CleanupBookReport, int> pick)
        => _isScanning || _report is null ? "…" : FormatCount(pick(_report));

    /// <summary>规则行的 meta：作用对象 · 形态 · 状态 / 命中。</summary>
    private string BuildMeta(CleanupRule rule)
    {
        string target = rule.Target == CleanupTarget.Title ? "标题" : "正文";
        string shape = rule.Shape switch
        {
            CleanupRuleShape.Line => "整行",
            CleanupRuleShape.Inline => "行内",
            CleanupRuleShape.Paragraph => "整段",
            _ => "后缀",
        };
        string status;
        if (!rule.Enabled)
        {
            status = "已停用";
        }
        else if (_isScanning || _report is null)
        {
            status = "统计中…";
        }
        else
        {
            _report.RuleHits.TryGetValue(rule.Id, out int hits);
            string verb = rule.IsAuthorNoteFolder ? "已折叠" : "已命中";
            status = hits > 0 ? $"{verb} {FormatCount(hits)} 处" : "未命中";
        }
        return $"{target} · {shape} · {status}";
    }

    // ---- 内部：引擎、列表与持久化 ----------------------------------------------

    private List<CleanupRule> VisibleRules()
    {
        var visible = CleanupProfiles.RulesForBook(_global, _bookId);
        var ordered = new List<CleanupRule>(visible.Count + _book.Rules.Count);
        foreach (string id in BuiltinCleanupRules.OrderedIds)
        {
            foreach (var rule in visible)
            {
                if (rule.Kind == CleanupRuleKind.Builtin && rule.Id == id)
                {
                    ordered.Add(rule);
                    break;
                }
            }
        }
        foreach (var rule in _book.Rules)
            if (rule.Kind == CleanupRuleKind.Learned) ordered.Add(rule);
        foreach (var rule in visible)
            if (rule.Kind == CleanupRuleKind.Custom) ordered.Add(rule);
        return ordered;
    }

    private void RebuildEngine()
        => Engine = CleanupEngine.Create(CleanupProfiles.ResolveActive(_global, _book, _bookId));

    private void RefreshConfirmItems(bool allChecked = true)
    {
        ConfirmItems.Clear();
        foreach (string id in BuiltinCleanupRules.OrderedIds)
        {
            var rule = _global.Rules.FirstOrDefault(r => r.Kind == CleanupRuleKind.Builtin && r.Id == id)
                       ?? BuiltinCleanupRules.CreateDefault(id);
            ConfirmItems.Add(new CleanupConfirmItemVm(rule, NotifyConfirmChanged) { IsChecked = allChecked });
        }
        NotifyConfirmChanged();
    }

    private void NotifyConfirmChanged()
    {
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(EnableSelectedText));
        OnPropertyChanged(nameof(CanEnableSelected));
    }

    /// <summary>规则行列表：规则集合不变时原地更新各行的开关与 meta（不打断开关控件），变了才重建。</summary>
    private void RefreshRows()
    {
        var desired = VisibleRules();
        bool sameSet = desired.Count == Rules.Count;
        if (sameSet)
        {
            for (int i = 0; i < desired.Count; i++)
            {
                if (!ReferenceEquals(Rules[i].Rule, desired[i]))
                {
                    sameSet = false;
                    break;
                }
            }
        }
        if (!sameSet)
        {
            Rules.Clear();
            foreach (var rule in desired)
                Rules.Add(new CleanupRuleRowVm(rule, OnRowToggled));
        }
        for (int i = 0; i < desired.Count; i++)
        {
            var row = Rules[i];
            row.SetEnabledSilently(desired[i].Enabled);
            row.Meta = BuildMeta(desired[i]);
        }
    }

    /// <summary>刷新规则行并通知全部派生属性（可见性、计数、统计文本、候选数）。</summary>
    private void RefreshAll()
    {
        RefreshRows();
        OnPropertyChanged(string.Empty);
    }

    private void OnRowToggled(CleanupRuleRowVm row, bool enabled)
        => _ = RunSafelyAsync(() => SetRuleEnabledAsync(row.Rule, enabled));

    private async Task PersistOwnerAsync(CleanupRule rule)
    {
        if (_book.Rules.Contains(rule)) await PersistBookAsync();
        else await PersistGlobalAsync();
    }

    private async Task PersistGlobalAsync()
    {
        await _store.SaveAsync(SettingsStore.KeyCleanupMaster, _global.MasterEnabled ? "1" : "0");
        await _store.SaveAsync(SettingsStore.KeyCleanupGlobal, CleanupProfiles.SaveGlobal(_global));
    }

    private async Task PersistBookAsync()
    {
        if (_bookId <= 0) return;
        await _store.SaveAsync(SettingsStore.CleanupBookKey(_bookId), CleanupProfiles.SaveBook(_book));
    }

    /// <summary>发送确认框请求（面板内确认统一走现有确认框）。</summary>
    public void RequestConfirm(string title, string body, string okText, Action onOk)
        => _messenger.Send(new Messages.Confirm(title, body, okText, onOk));

    /// <summary>中间截断保留首尾（候选示例与规则名用）。</summary>
    public static string MiddleEllipsis(string text, int maxChars)
    {
        text ??= string.Empty;
        if (maxChars < 3 || text.Length <= maxChars) return text;
        int head = (maxChars - 1) / 2;
        int tail = maxChars - 1 - head;
        return string.Concat(text.AsSpan(0, head), "…", text.AsSpan(text.Length - tail));
    }

    public static string FormatCount(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static async Task RunSafelyAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { App.WriteCrashLog("Cleanup", ex); }
    }

    // ---- 命令（XAML 绑定） ----------------------------------------------------

    [RelayCommand]
    private void EnableSelected() => _ = RunSafelyAsync(EnableSelectedAsync);

    [RelayCommand]
    private void SkipConfirmation() => _ = RunSafelyAsync(SkipConfirmationAsync);

    [RelayCommand]
    private void ReopenConfirmation() => _ = RunSafelyAsync(ReopenConfirmationAsync);

    [RelayCommand]
    private void ToggleMaster() => _ = RunSafelyAsync(() => SetMasterAsync(!IsMasterEnabled));

    [RelayCommand]
    private void ResetBuiltins() => RequestResetBuiltins();

    [RelayCommand]
    private void EnableCandidate(CleanupCandidateVm? candidate) => _ = RunSafelyAsync(() => EnableCandidateAsync(candidate));

    [RelayCommand]
    private void IgnoreCandidate(CleanupCandidateVm? candidate) => _ = RunSafelyAsync(() => IgnoreCandidateAsync(candidate));

    [RelayCommand]
    private void NewRule() => Editor.OpenNew();

    [RelayCommand]
    private void EditRule(CleanupRuleRowVm? row)
    {
        if (row is not null) Editor.Open(row.Rule);
    }

    /// <summary>Esc / 返回条在规则编辑打开时调用：已处理（无修改直接回列表；有修改弹确认框）。</summary>
    public bool HandleEditorBack()
    {
        if (!Editor.IsOpen) return false;
        Editor.RequestClose();
        return true;
    }
}

/// <summary>
/// 扫描进度节流：后台逐章回调时最多每 100ms 转发一次，最后一条必定转发；
/// 只在扫描线程上顺序调用，不需要加锁。
/// </summary>
internal sealed class ScanProgressThrottle(IProgress<CleanupScanProgress> inner) : IProgress<CleanupScanProgress>
{
    private static readonly long IntervalTicks = System.Diagnostics.Stopwatch.Frequency / 10;
    private long _lastForward;

    public void Report(CleanupScanProgress value)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (value.Done < value.Total && now - _lastForward < IntervalTicks) return;
        _lastForward = now;
        inner.Report(value);
    }
}
