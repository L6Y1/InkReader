using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkReader.Core.Rules;
using InkReader.Core.Toc;

namespace InkReader.App.ViewModels.Settings;

/// <summary>
/// 目录规则的规则编辑界面（设置 › 目录规则 › 规则行 / 新建，面板内三级视图）。
/// 维护表单字段（名称 / 类型 / 整行正则 / 标题模板 / 适用范围）、校验、测试区
/// （逐行识别预览，150ms 防抖，单次匹配 200ms 超时）、未保存修改跟踪与保存 / 删除 / 恢复默认命令。
/// 持久化与引擎重建统一由 <see cref="TocRulesViewModel"/> 完成。
/// </summary>
public partial class TocRuleEditorViewModel : ObservableObject
{
    /// <summary>示例输入变化后延迟多久计算测试结果（毫秒）。</summary>
    internal const int TestDebounceMs = 150;

    public const string EmptyExampleHint = "粘贴几行文本，每行按标题规则独立识别";

    private readonly TocRulesViewModel _toc;

    private TocRule? _target;     // null = 新建
    private bool _isNew;
    private string _newGuid = string.Empty;
    private bool _loading;
    private bool _syncingKind;
    private bool _syncingScope;
    private bool _testError;
    private CancellationTokenSource? _testCts;
    private (string Name, TocRuleKind Kind, string Pattern, string TitleTemplate, RuleScope Scope) _baseline;

    public TocRuleEditorViewModel(TocRulesViewModel toc) => _toc = toc;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _editorTitle = "编辑规则";

    [ObservableProperty]
    private string _name = string.Empty;

    /// <summary>整行正则（多行输入，按单行正则处理，引擎自动整行锚定）。</summary>
    [ObservableProperty]
    private string _pattern = string.Empty;

    /// <summary>标题模板（可空；支持 $1 / ${name}）。</summary>
    [ObservableProperty]
    private string _titleTemplate = string.Empty;

    [ObservableProperty]
    private string _example = string.Empty;

    [ObservableProperty]
    private bool _isChapterKind = true;

    [ObservableProperty]
    private bool _isVolumeKind;

    [ObservableProperty]
    private bool _isScopeGlobal = true;

    [ObservableProperty]
    private bool _isScopeBook;

    [ObservableProperty]
    private bool _canSave;

    [ObservableProperty]
    private bool _showPreview;

    [ObservableProperty]
    private string _preview = string.Empty;

    [ObservableProperty]
    private string _testStatusText = EmptyExampleHint;

    [ObservableProperty]
    private RuleTestState _testState = RuleTestState.Info;

    /// <summary>最近一次测试结果（测试与诊断）。</summary>
    internal TocRuleTestResult? LastTestResult { get; private set; }

    /// <summary>正在等待防抖的测试任务（测试用于对齐时序）。</summary>
    internal Task? PendingTest { get; private set; }

    // ---- 派生属性 ----------------------------------------------------------

    public bool IsBuiltinRule => _target is { Origin: RuleOrigin.Builtin };

    public bool CanDelete => _target is { Origin: RuleOrigin.Custom };

    /// <summary>内置规则的类型固定，自建规则（或新建）可选章节 / 卷。</summary>
    public bool CanEditKind => _target is null || _target.Origin == RuleOrigin.Custom;

    public bool CanEditScope => _target is null || _target.Origin == RuleOrigin.Custom;

    public bool CanSelectBookScope => _toc.HasBook;

    /// <summary>「仅当前书」选项是否可用（自建 / 新建且已打开书）。</summary>
    public bool IsBookScopeEnabled => CanEditScope && CanSelectBookScope;

    public string SaveButtonText => _isNew ? "创建规则" : "保存规则";

    public string DeleteConfirmBody => _target is null
        ? string.Empty
        : _toc.IsRuleInBookProfile(_target)
            ? $"「{_target.Name}」将从当前书籍移除。"
            : $"「{_target.Name}」将从所有书籍移除。";

    public string KindHint => IsVolumeKind
        ? "作为目录中的卷分组头，不进入可阅读章节。"
        : "作为目录中的章节条目；正则可用 volume 捕获组表示同行卷前缀。";

    public string KindFixedHint => CanEditKind ? string.Empty : "内置规则的类型固定，不可修改。";

    public bool HasKindFixedHint => KindFixedHint.Length > 0;

    public string ScopeHint
    {
        get
        {
            if (IsScopeBook && !CanSelectBookScope) return "先打开一本书，才能为当前书添加规则。";
            return _target?.Origin switch
            {
                RuleOrigin.Builtin => "内置规则对所有书籍生效。",
                _ when _target is not null && _toc.IsRuleInBookProfile(_target) => "本书规则只对当前书生效。",
                _ => string.Empty,
            };
        }
    }

    public bool HasScopeHint => ScopeHint.Length > 0;

    public bool HasUnsavedChanges => IsDirty;

    private bool IsDirty
    {
        get
        {
            if (!IsOpen || _loading) return false;
            var b = _baseline;
            return !(string.Equals(Name, b.Name, StringComparison.Ordinal)
                     && (IsVolumeKind ? TocRuleKind.Volume : TocRuleKind.Chapter) == b.Kind
                     && string.Equals(Pattern, b.Pattern, StringComparison.Ordinal)
                     && string.Equals(TitleTemplate, b.TitleTemplate, StringComparison.Ordinal)
                     && (IsScopeBook ? RuleScope.Book : RuleScope.Global) == b.Scope);
        }
    }

    // ---- 打开与关闭 --------------------------------------------------------

    /// <summary>打开已有规则（字段带入该规则当前值）。<paramref name="inBookProfile"/> 表示规则存放在本书配置。</summary>
    public void Open(TocRule rule, bool inBookProfile)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var scope = rule.Origin == RuleOrigin.Builtin ? RuleScope.Global
            : inBookProfile ? RuleScope.Book : RuleScope.Global;
        Load(rule.Name, rule.Kind, rule.Pattern, rule.TitleTemplate, scope, rule, isNew: false, "编辑规则");
    }

    /// <summary>打开空白表单（类型默认章节，适用范围跟随当前页签）。</summary>
    public void OpenNew(bool preferBookScope)
        => Load(string.Empty, TocRuleKind.Chapter, string.Empty, string.Empty,
            preferBookScope && _toc.HasBook ? RuleScope.Book : RuleScope.Global,
            null, isNew: true, "新建规则");

    private void Load(string name, TocRuleKind kind, string pattern, string template, RuleScope scope,
        TocRule? rule, bool isNew, string title)
    {
        _testCts?.Cancel();
        _target = rule;
        _isNew = isNew;
        _newGuid = Guid.NewGuid().ToString("N");
        _loading = true;
        try
        {
            EditorTitle = title;
            Name = name;
            Pattern = pattern;
            TitleTemplate = template;
            Example = string.Empty;
            SetKind(kind);
            SetScope(scope);
        }
        finally
        {
            _loading = false;
        }
        _baseline = (Name, kind, Pattern, TitleTemplate, scope);
        ResetTest();
        IsOpen = true;
        OnPropertyChanged(string.Empty);
    }

    public void Close()
    {
        _testCts?.Cancel();
        _testCts = null;
        if (!IsOpen) return;
        IsOpen = false;
        _target = null;
        _isNew = false;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>返回 / Esc：无未保存修改直接回规则列表；有修改弹确认框「放弃未保存的修改？」。</summary>
    public void RequestClose()
    {
        if (!IsOpen) return;
        if (!IsDirty)
        {
            Close();
            return;
        }
        _toc.RequestConfirm("放弃未保存的修改？", "当前规则有尚未保存的修改，返回后将丢失。", "放弃", Close);
    }

    // ---- 字段变化 ----------------------------------------------------------

    partial void OnNameChanged(string value) => OnFieldChanged();

    partial void OnPatternChanged(string value)
    {
        _testError = false;
        OnFieldChanged();
    }

    partial void OnTitleTemplateChanged(string value)
    {
        _testError = false;
        OnFieldChanged();
    }

    partial void OnExampleChanged(string value)
    {
        if (_loading) return;
        if (string.IsNullOrEmpty(value))
        {
            _testCts?.Cancel();
            ResetTest();
            return;
        }
        ScheduleTest();
    }

    partial void OnIsChapterKindChanged(bool value) => OnKindToggled(value, wantsVolume: false);

    partial void OnIsVolumeKindChanged(bool value) => OnKindToggled(value, wantsVolume: true);

    partial void OnIsScopeGlobalChanged(bool value) => OnScopeToggled(value, wantsBook: false);

    partial void OnIsScopeBookChanged(bool value) => OnScopeToggled(value, wantsBook: true);

    private void OnKindToggled(bool selected, bool wantsVolume)
    {
        if (!selected || _syncingKind || _loading) return;
        if (!CanEditKind)
        {
            // 内置规则的类型固定：把选中态拨回规则原本的类型，避免两个单选框同时选中
            _syncingKind = true;
            try
            {
                var kind = _target?.Kind ?? TocRuleKind.Chapter;
                IsChapterKind = kind == TocRuleKind.Chapter;
                IsVolumeKind = kind == TocRuleKind.Volume;
            }
            finally
            {
                _syncingKind = false;
            }
            return;
        }
        if (IsVolumeKind == wantsVolume && IsChapterKind == !wantsVolume) return;
        _syncingKind = true;
        try
        {
            IsChapterKind = !wantsVolume;
            IsVolumeKind = wantsVolume;
        }
        finally
        {
            _syncingKind = false;
        }
        OnFieldChanged();
    }

    private void OnScopeToggled(bool selected, bool wantsBook)
    {
        if (!selected || _syncingScope || _loading) return;
        if (wantsBook && !CanSelectBookScope)
        {
            // 未打开书时不允许选中「仅当前书」：把选中态拨回「全部书籍」
            _syncingScope = true;
            try
            {
                IsScopeGlobal = true;
                IsScopeBook = false;
            }
            finally
            {
                _syncingScope = false;
            }
            OnPropertyChanged(nameof(ScopeHint));
            OnPropertyChanged(nameof(HasScopeHint));
            return;
        }
        if (IsScopeBook == wantsBook && IsScopeGlobal == !wantsBook) return;
        _syncingScope = true;
        try
        {
            IsScopeGlobal = !wantsBook;
            IsScopeBook = wantsBook;
        }
        finally
        {
            _syncingScope = false;
        }
        OnFieldChanged();
    }

    private void SetKind(TocRuleKind kind)
    {
        _syncingKind = true;
        try
        {
            IsChapterKind = kind == TocRuleKind.Chapter;
            IsVolumeKind = kind == TocRuleKind.Volume;
        }
        finally
        {
            _syncingKind = false;
        }
    }

    private void SetScope(RuleScope scope)
    {
        _syncingScope = true;
        try
        {
            IsScopeGlobal = scope == RuleScope.Global;
            IsScopeBook = scope == RuleScope.Book;
        }
        finally
        {
            _syncingScope = false;
        }
    }

    private void OnFieldChanged()
    {
        if (_loading) return;
        UpdateCanSave();
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(KindHint));
        OnPropertyChanged(nameof(ScopeHint));
        OnPropertyChanged(nameof(HasScopeHint));
        OnPropertyChanged(nameof(DeleteConfirmBody));
        OnPropertyChanged(nameof(IsBookScopeEnabled));
        if (IsOpen && !string.IsNullOrEmpty(Example)) ScheduleTest();
    }

    // ---- 测试区 ------------------------------------------------------------

    private void ResetTest()
    {
        _testError = false;
        LastTestResult = null;
        ShowPreview = false;
        Preview = string.Empty;
        TestState = RuleTestState.Info;
        TestStatusText = EmptyExampleHint;
        UpdateCanSave();
    }

    private void ScheduleTest()
    {
        _testCts?.Cancel();
        var cts = new CancellationTokenSource();
        _testCts = cts;
        PendingTest = RunTestAfterDelayAsync(cts.Token);
    }

    private async Task RunTestAfterDelayAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TestDebounceMs, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (ct.IsCancellationRequested || !IsOpen) return;
        RunTestNow();
    }

    /// <summary>立即计算一次测试区结果（防抖到期时调用；测试可直接调用以免等待）。</summary>
    public void RunTestNow()
    {
        string sample = Example ?? string.Empty;
        if (sample.Length == 0)
        {
            ResetTest();
            return;
        }

        var draft = BuildDraft();
        draft.Enabled = true;
        var result = TocRuleTester.Test(draft, sample);
        LastTestResult = result;
        switch (result.Status)
        {
            case TocRuleTestStatus.Ok:
                _testError = false;
                ShowPreview = true;
                Preview = result.Preview;
                TestState = RuleTestState.Ok;
                TestStatusText = $"识别 {result.MatchCount} 行";
                break;
            case TocRuleTestStatus.NoMatch:
                _testError = false;
                ShowPreview = false;
                Preview = string.Empty;
                TestState = RuleTestState.Info;
                TestStatusText = "没有匹配";
                break;
            case TocRuleTestStatus.Timeout:
                _testError = true;
                ShowPreview = false;
                Preview = string.Empty;
                TestState = RuleTestState.Error;
                TestStatusText = result.Error ?? "匹配超时，请简化规则";
                break;
            case TocRuleTestStatus.InvalidTemplate:
                _testError = true;
                ShowPreview = false;
                Preview = string.Empty;
                TestState = RuleTestState.Error;
                TestStatusText = result.Error ?? "标题模板无效";
                break;
            case TocRuleTestStatus.InvalidPattern:
                _testError = true;
                ShowPreview = false;
                Preview = string.Empty;
                TestState = RuleTestState.Error;
                TestStatusText = result.Error ?? "正则表达式无效";
                break;
            default:
                ResetTest();
                return;
        }
        UpdateCanSave();
    }

    private void UpdateCanSave()
    {
        bool canSave = !string.IsNullOrWhiteSpace(Name)
                       && ValidatePattern(Pattern)
                       && !_testError;
        if (CanSave != canSave) CanSave = canSave;
    }

    private static bool ValidatePattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return false;
        return RegexSafety.TryCompileWholeLine(pattern, out _, out _);
    }

    // ---- 保存、删除、恢复此规则默认值 ------------------------------------------

    private string NewRuleId()
    {
        bool book = IsScopeBook && _toc.HasBook;
        return book ? $"toc.book.{_toc.BookId}.{_newGuid}" : $"toc.custom.{_newGuid}";
    }

    /// <summary>按当前表单生成规则对象（不修改原规则）。</summary>
    private TocRule BuildDraft()
    {
        var draft = _target?.Clone() ?? new TocRule
        {
            Id = NewRuleId(),
            Origin = RuleOrigin.Custom,
            Kind = TocRuleKind.Chapter,
        };
        draft.Name = (Name ?? string.Empty).Trim();
        draft.Pattern = Pattern ?? string.Empty;
        draft.TitleTemplate = (TitleTemplate ?? string.Empty).Trim();
        if (CanEditKind)
            draft.Kind = IsVolumeKind ? TocRuleKind.Volume : TocRuleKind.Chapter;
        return draft;
    }

    /// <summary>保存：写入并启用规则、返回列表并 toast「规则已保存」。</summary>
    public async Task<bool> SaveAsync()
    {
        if (!IsOpen || !CanSave) return false;
        _testCts?.Cancel();
        var draft = BuildDraft();
        draft.Enabled = true;
        var original = _target;
        var scope = IsScopeBook ? RuleScope.Book : RuleScope.Global;
        Close();
        await _toc.SaveRuleAsync(original, draft, scope);
        return true;
    }

    /// <summary>删除规则：仅自建规则，先弹确认框「删除规则？」。</summary>
    public void RequestDelete()
    {
        if (_target is not { Origin: RuleOrigin.Custom } rule) return;
        var target = rule;
        string body = DeleteConfirmBody;
        _toc.RequestConfirm("删除规则？", body, "删除",
            () => _ = RunSafelyAsync(async () =>
            {
                Close();
                await _toc.DeleteRuleAsync(target);
            }));
    }

    /// <summary>内置规则：把编辑器字段恢复为内置初始值（未保存状态，不自动保存）。</summary>
    public void RestoreBuiltinDefault()
    {
        if (_target is not { Origin: RuleOrigin.Builtin } rule) return;
        var defaults = BuiltinTocRules.CreateDefault(rule.Id);
        _loading = true;
        try
        {
            Name = defaults.Name;
            Pattern = defaults.Pattern;
            TitleTemplate = defaults.TitleTemplate;
        }
        finally
        {
            _loading = false;
        }
        _testError = false;
        UpdateCanSave();
        OnPropertyChanged(nameof(HasUnsavedChanges));
        if (string.IsNullOrEmpty(Example)) ResetTest();
        else ScheduleTest();
    }

    private static async Task RunSafelyAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { App.WriteCrashLog("TocRules", ex); }
    }

    // ---- 命令 --------------------------------------------------------------

    [RelayCommand]
    private void Back() => RequestClose();

    [RelayCommand]
    private void Save() => _ = RunSafelyAsync(async () => { await SaveAsync(); });

    [RelayCommand]
    private void Delete() => RequestDelete();

    [RelayCommand]
    private void RestoreDefault() => RestoreBuiltinDefault();
}
