using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkReader.Core.Cleanup;

namespace InkReader.App.ViewModels.Settings;

/// <summary>测试区状态行的语义色。</summary>
public enum CleanupTestState
{
    Info,
    Ok,
    Error,
}

/// <summary>
/// 规则编辑界面（设置 › 正文净化 › 规则行 / 新建，面板内三级视图）。
/// 维护表单字段、校验、测试区（150ms 防抖，单次匹配 200ms 超时）、未保存修改跟踪，
/// 以及保存 / 删除 / 恢复此规则默认值的命令。持久化与引擎重建统一由 <see cref="CleanupViewModel"/> 完成。
/// </summary>
public partial class CleanupRuleEditorViewModel : ObservableObject
{
    /// <summary>示例输入变化后延迟多久计算测试结果（毫秒）。</summary>
    internal const int TestDebounceMs = 150;

    public const string EmptyExampleHint = "输入示例文本后即时显示匹配数与替换结果";

    private readonly CleanupViewModel _cleanup;

    private CleanupRule? _target;     // null = 新建
    private bool _isNew;
    private bool _loading;
    private bool _syncingTarget;
    private bool _syncingScope;
    private bool _testTimedOut;
    private CancellationTokenSource? _testCts;
    private (string Name, CleanupTarget Target, string Pattern, string Replacement, CleanupScope Scope) _baseline;

    public CleanupRuleEditorViewModel(CleanupViewModel cleanup) => _cleanup = cleanup;

    /// <summary>三级编辑视图是否打开。</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>返回条标题：「编辑规则」或「新建规则」。</summary>
    [ObservableProperty]
    private string _editorTitle = "编辑规则";

    [ObservableProperty]
    private string _name = string.Empty;

    /// <summary>匹配正则（多行输入，按单行正则处理）。</summary>
    [ObservableProperty]
    private string _pattern = string.Empty;

    [ObservableProperty]
    private string _replacement = string.Empty;

    /// <summary>测试区的示例文本。</summary>
    [ObservableProperty]
    private string _example = string.Empty;

    [ObservableProperty]
    private bool _isBodyTarget = true;

    [ObservableProperty]
    private bool _isTitleTarget;

    [ObservableProperty]
    private bool _isScopeGlobal = true;

    [ObservableProperty]
    private bool _isScopeBook;

    [ObservableProperty]
    private bool _canSave;

    /// <summary>测试区预览是否可见（无匹配 / 有匹配时可见；示例为空、无效正则与超时时隐藏）。</summary>
    [ObservableProperty]
    private bool _showPreview;

    /// <summary>替换结果预览文本。</summary>
    [ObservableProperty]
    private string _preview = string.Empty;

    /// <summary>测试区状态行文字。</summary>
    [ObservableProperty]
    private string _testStatusText = EmptyExampleHint;

    /// <summary>测试区状态行语义（Ok 用成功色，Error 用危险色，Info 用次要色）。</summary>
    [ObservableProperty]
    private CleanupTestState _testState = CleanupTestState.Info;

    /// <summary>最近一次测试结果（测试与诊断）。</summary>
    internal CleanupRuleTestResult? LastTestResult { get; private set; }

    /// <summary>正在等待防抖的测试任务（测试用于对齐时序）。</summary>
    internal Task? PendingTest { get; private set; }

    // ---- 派生属性 ----------------------------------------------------------

    /// <summary>编辑的是内置规则（显示「恢复此规则默认值」，作用对象固定）。</summary>
    public bool IsBuiltinRule => _target is { Kind: CleanupRuleKind.Builtin };

    /// <summary>仅自建规则可删除。</summary>
    public bool CanDelete => _target is { Kind: CleanupRuleKind.Custom };

    /// <summary>自建规则（或新建）的「作用于」可选；内置与本书学习规则固定。</summary>
    public bool CanEditTarget => _target is null || _target.Kind == CleanupRuleKind.Custom;

    /// <summary>自建规则（或新建）的「适用范围」可选；内置固定全部书籍，本书学习固定仅当前书。</summary>
    public bool CanEditScope => _target is null || _target.Kind == CleanupRuleKind.Custom;

    public string SaveButtonText => _isNew ? "创建规则" : "保存规则";

    public string DeleteConfirmBody => _target is null ? string.Empty : $"「{_target.Name}」将从所有书籍移除。";

    public string TargetHint => IsTitleTarget
        ? "只改目录、页眉、书签和搜索显示的标题，不改章节定位。"
        : "对章节正文生效；整行或行内由规则匹配决定。";

    public string ScopeHint => _target?.Kind switch
    {
        CleanupRuleKind.Builtin => "内置规则对所有书籍生效。",
        CleanupRuleKind.Learned => "本书学习的规则只对当前书生效。",
        _ => string.Empty,
    };

    public bool HasScopeHint => ScopeHint.Length > 0;

    /// <summary>「重复段落折叠」由程序识别，不需要正则（匹配框可为空）。</summary>
    public bool PatternOptional => _target?.IsDuplicateFolder == true;

    /// <summary>是否有尚未保存的字段修改（返回 / Esc 时据此决定是否弹确认框）。</summary>
    public bool HasUnsavedChanges => IsDirty;

    private bool IsDirty
    {
        get
        {
            if (!IsOpen || _loading) return false;
            var b = _baseline;
            return !(string.Equals(Name, b.Name, StringComparison.Ordinal)
                     && (IsTitleTarget ? CleanupTarget.Title : CleanupTarget.Body) == b.Target
                     && string.Equals(Pattern, b.Pattern, StringComparison.Ordinal)
                     && string.Equals(Replacement, b.Replacement, StringComparison.Ordinal)
                     && (IsScopeBook ? CleanupScope.Book : CleanupScope.Global) == b.Scope);
        }
    }

    // ---- 打开与关闭 --------------------------------------------------------

    /// <summary>打开已有规则（字段带入该规则当前值）。</summary>
    public void Open(CleanupRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        Load(rule.Name, rule.Target, rule.Pattern, rule.Replacement, rule.Scope, rule, isNew: false, "编辑规则");
    }

    /// <summary>打开空白表单（名称、正则为空，作用于正文，适用范围全部书籍，替换为空，保存后启用）。</summary>
    public void OpenNew()
        => Load(string.Empty, CleanupTarget.Body, string.Empty, string.Empty, CleanupScope.Global, null, isNew: true, "新建规则");

    private void Load(string name, CleanupTarget target, string pattern, string replacement, CleanupScope scope,
        CleanupRule? rule, bool isNew, string title)
    {
        _testCts?.Cancel();
        _target = rule;
        _isNew = isNew;
        _loading = true;
        try
        {
            EditorTitle = title;
            Name = name;
            Pattern = pattern;
            Replacement = replacement;
            Example = string.Empty;
            SetTarget(target);
            SetScope(scope);
        }
        finally
        {
            _loading = false;
        }
        _baseline = (Name, target, Pattern, Replacement, scope);
        ResetTest();
        IsOpen = true;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>关闭编辑视图（不保存）。</summary>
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
        _cleanup.RequestConfirm("放弃未保存的修改？", "当前规则有尚未保存的修改，返回后将丢失。", "放弃", Close);
    }

    // ---- 字段变化 ----------------------------------------------------------

    partial void OnNameChanged(string value) => OnFieldChanged();

    partial void OnPatternChanged(string value)
    {
        _testTimedOut = false;
        OnFieldChanged();
    }

    partial void OnReplacementChanged(string value) => OnFieldChanged();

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

    partial void OnIsBodyTargetChanged(bool value) => OnTargetToggled(value, wantsTitle: false);

    partial void OnIsTitleTargetChanged(bool value) => OnTargetToggled(value, wantsTitle: true);

    partial void OnIsScopeGlobalChanged(bool value) => OnScopeToggled(value, wantsBook: false);

    partial void OnIsScopeBookChanged(bool value) => OnScopeToggled(value, wantsBook: true);

    private void OnTargetToggled(bool selected, bool wantsTitle)
    {
        // 取消选中不处理：同组 RadioButton 会先给原来那一项写 false
        if (!selected || _syncingTarget || _loading) return;
        if (IsTitleTarget == wantsTitle && IsBodyTarget == !wantsTitle) return;
        _syncingTarget = true;
        try
        {
            IsBodyTarget = !wantsTitle;
            IsTitleTarget = wantsTitle;
        }
        finally
        {
            _syncingTarget = false;
        }
        OnFieldChanged();
    }

    private void OnScopeToggled(bool selected, bool wantsBook)
    {
        if (!selected || _syncingScope || _loading) return;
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

    private void SetTarget(CleanupTarget target)
    {
        _syncingTarget = true;
        try
        {
            IsBodyTarget = target == CleanupTarget.Body;
            IsTitleTarget = target == CleanupTarget.Title;
        }
        finally
        {
            _syncingTarget = false;
        }
    }

    private void SetScope(CleanupScope scope)
    {
        _syncingScope = true;
        try
        {
            IsScopeGlobal = scope == CleanupScope.Global;
            IsScopeBook = scope == CleanupScope.Book;
        }
        finally
        {
            _syncingScope = false;
        }
    }

    /// <summary>字段变化后的统一处理：保存可用性、未保存标记，并在有示例时重新跑测试区。</summary>
    private void OnFieldChanged()
    {
        if (_loading) return;
        UpdateCanSave();
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(TargetHint));
        OnPropertyChanged(nameof(ScopeHint));
        OnPropertyChanged(nameof(HasScopeHint));
        if (IsOpen && !string.IsNullOrEmpty(Example)) ScheduleTest();
    }

    // ---- 测试区 ------------------------------------------------------------

    private void ResetTest()
    {
        _testTimedOut = false;
        LastTestResult = null;
        ShowPreview = false;
        Preview = string.Empty;
        TestState = CleanupTestState.Info;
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
        var result = CleanupRuleTester.Test(draft, sample);
        LastTestResult = result;
        switch (result.Status)
        {
            case CleanupRuleTestStatus.Ok:
                _testTimedOut = false;
                ShowPreview = true;
                Preview = result.Preview;
                TestState = CleanupTestState.Ok;
                TestStatusText = $"匹配 {result.MatchCount} 处";
                break;
            case CleanupRuleTestStatus.NoMatch:
                _testTimedOut = false;
                ShowPreview = true;
                Preview = result.Preview;
                TestState = CleanupTestState.Info;
                TestStatusText = "没有匹配";
                break;
            case CleanupRuleTestStatus.Timeout:
                _testTimedOut = true;
                ShowPreview = false;
                Preview = string.Empty;
                TestState = CleanupTestState.Error;
                TestStatusText = "匹配超时，请简化规则";
                break;
            case CleanupRuleTestStatus.InvalidPattern:
                _testTimedOut = false;
                ShowPreview = false;
                Preview = string.Empty;
                TestState = CleanupTestState.Error;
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
                       && !_testTimedOut;
        if (CanSave != canSave) CanSave = canSave;
    }

    private bool ValidatePattern(string? pattern)
    {
        if (PatternOptional) return true;
        if (string.IsNullOrWhiteSpace(pattern)) return false;
        try
        {
            _ = new Regex(pattern, RegexOptions.CultureInvariant, CleanupEngine.MatchTimeout);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    // ---- 保存、删除、恢复此规则默认值 ------------------------------------------

    /// <summary>按当前表单生成规则对象（不修改原规则）。</summary>
    private CleanupRule BuildDraft()
    {
        var draft = _target?.Clone() ?? new CleanupRule
        {
            Id = "custom." + Guid.NewGuid().ToString("N"),
            Kind = CleanupRuleKind.Custom,
            Target = CleanupTarget.Body,
            Scope = CleanupScope.Global,
        };
        draft.Name = (Name ?? string.Empty).Trim();
        draft.Pattern = Pattern ?? string.Empty;
        draft.Replacement = Replacement ?? string.Empty;
        if (CanEditTarget)
            draft.Target = IsTitleTarget ? CleanupTarget.Title : CleanupTarget.Body;
        if (CanEditScope)
        {
            draft.Scope = IsScopeBook ? CleanupScope.Book : CleanupScope.Global;
            draft.BookId = draft.Scope == CleanupScope.Book ? _cleanup.BookId : 0;
        }
        return draft;
    }

    /// <summary>保存：写入并启用该规则（内置同时标记已确认），返回列表并 toast「规则已保存」。</summary>
    public async Task<bool> SaveAsync()
    {
        if (!IsOpen || !CanSave) return false;
        _testCts?.Cancel();
        var draft = BuildDraft();
        draft.Enabled = true;
        var original = _target;
        Close();
        await _cleanup.SaveRuleAsync(original, draft);
        return true;
    }

    /// <summary>删除规则：仅自建规则，先弹确认框「删除规则？」。</summary>
    public void RequestDelete()
    {
        if (_target is not { Kind: CleanupRuleKind.Custom } rule) return;
        var target = rule;
        _cleanup.RequestConfirm("删除规则？", $"「{target.Name}」将从所有书籍移除。", "删除",
            () => _ = RunSafelyAsync(async () =>
            {
                Close();
                await _cleanup.DeleteRuleAsync(target);
            }));
    }

    /// <summary>内置规则：把编辑器字段恢复为内置初始值（未保存状态，不自动保存）。</summary>
    public void RestoreBuiltinDefault()
    {
        if (_target is not { Kind: CleanupRuleKind.Builtin } rule) return;
        var defaults = BuiltinCleanupRules.CreateDefault(rule.Id);
        _loading = true;
        try
        {
            Name = defaults.Name;
            Pattern = defaults.Pattern;
            Replacement = defaults.Replacement;
        }
        finally
        {
            _loading = false;
        }
        _testTimedOut = false;
        UpdateCanSave();
        OnPropertyChanged(nameof(HasUnsavedChanges));
        if (string.IsNullOrEmpty(Example))
        {
            ResetTest();
        }
        else
        {
            ScheduleTest();
        }
    }

    private static async Task RunSafelyAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { App.WriteCrashLog("Cleanup", ex); }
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
