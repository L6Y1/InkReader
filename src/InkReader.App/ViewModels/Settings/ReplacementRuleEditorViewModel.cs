using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkReader.Core.Replacement;
using InkReader.Core.Rules;

namespace InkReader.App.ViewModels.Settings;

/// <summary>
/// 替换净化的规则编辑界面（设置 › 替换净化 › 规则行 / 新建，面板内三级视图）。
/// 维护表单字段、校验、测试区（150ms 防抖，单次匹配 200ms 超时）、未保存修改跟踪，
/// 以及保存 / 删除 / 恢复此规则默认值的命令。持久化与引擎重建统一由 <see cref="ReplacementViewModel"/> 完成。
/// </summary>
public partial class ReplacementRuleEditorViewModel : ObservableObject
{
    /// <summary>示例输入变化后延迟多久计算测试结果（毫秒）。</summary>
    internal const int TestDebounceMs = 150;

    public const string EmptyExampleHint = "输入示例文本后即时显示匹配数与替换结果";

    private readonly ReplacementViewModel _owner;

    private ReplacementRule? _target;     // null = 新建
    private bool _isNew;
    private bool _loading;
    private bool _syncingTarget;
    private bool _syncingScope;
    private bool _testTimedOut;
    private CancellationTokenSource? _testCts;
    private (string Name, ReplacementTarget Target, string Pattern, string Replacement, RuleScope Scope) _baseline;

    public ReplacementRuleEditorViewModel(ReplacementViewModel owner) => _owner = owner;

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
    private RuleTestState _testState = RuleTestState.Info;

    /// <summary>最近一次测试结果（测试与诊断）。</summary>
    internal ReplacementRuleTestResult? LastTestResult { get; private set; }

    /// <summary>正在等待防抖的测试任务（测试用于对齐时序）。</summary>
    internal Task? PendingTest { get; private set; }

    // ---- 派生属性 ----------------------------------------------------------

    /// <summary>编辑的是内置规则（显示「恢复此规则默认值」，作用对象固定）。</summary>
    public bool IsBuiltinRule => _target is { Kind: ReplacementRuleKind.Builtin };

    /// <summary>仅自建规则可删除。</summary>
    public bool CanDelete => _target is { Kind: ReplacementRuleKind.Custom };

    /// <summary>自建规则（或新建）的「作用于」可选；内置与本书学习规则固定。</summary>
    public bool CanEditTarget => _target is null || _target.Kind == ReplacementRuleKind.Custom;

    /// <summary>自建规则（或新建）的「适用范围」可选；内置固定全局，本书学习 / 本书自建固定本书。</summary>
    public bool CanEditScope => _target is null || _target.Kind == ReplacementRuleKind.Custom;

    /// <summary>只有打开了书才能把规则放在本书配置；未打开书时「仅当前书」禁用。</summary>
    public bool CanSelectBookScope => _owner.HasBook;

    /// <summary>「仅当前书」选项是否可用（自建 / 新建且已打开书）。</summary>
    public bool IsBookScopeEnabled => CanEditScope && CanSelectBookScope;

    public string SaveButtonText => _isNew ? "创建规则" : "保存规则";

    public string DeleteConfirmBody => _target is null
        ? string.Empty
        : _owner.IsRuleInBookProfile(_target)
            ? $"「{_target.Name}」将从当前书籍移除。"
            : $"「{_target.Name}」将从所有书籍移除。";

    public string TargetHint => IsTitleTarget
        ? "只改目录、页眉、书签和搜索显示的标题，不改章节定位。"
        : "对章节正文生效；整行或行内由规则匹配决定。";

    public string ScopeHint
    {
        get
        {
            if (IsScopeBook && !CanSelectBookScope) return "先打开一本书，才能把规则保存为本书规则。";
            return _target?.Kind switch
            {
                ReplacementRuleKind.Builtin => "内置规则对所有书籍生效。",
                ReplacementRuleKind.Learned => "本书学习的规则只对当前书生效。",
                _ => string.Empty,
            };
        }
    }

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
                     && (IsTitleTarget ? ReplacementTarget.Title : ReplacementTarget.Body) == b.Target
                     && string.Equals(Pattern, b.Pattern, StringComparison.Ordinal)
                     && string.Equals(Replacement, b.Replacement, StringComparison.Ordinal)
                     && (IsScopeBook ? RuleScope.Book : RuleScope.Global) == b.Scope);
        }
    }

    // ---- 打开与关闭 --------------------------------------------------------

    /// <summary>打开已有规则（字段带入该规则当前值）。<paramref name="inBookProfile"/> 表示规则存放在本书配置。</summary>
    public void Open(ReplacementRule rule, bool inBookProfile)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var scope = rule.Kind switch
        {
            ReplacementRuleKind.Learned => RuleScope.Book,
            ReplacementRuleKind.Builtin => RuleScope.Global,
            _ => inBookProfile ? RuleScope.Book : RuleScope.Global,
        };
        Load(rule.Name, rule.Target, rule.Pattern, rule.Replacement, scope, rule, isNew: false, "编辑规则");
    }

    /// <summary>打开空白表单（默认适用范围跟随当前页签：全局页签 → 全部书籍，本书页签 → 仅当前书）。</summary>
    public void OpenNew(bool preferBookScope)
        => Load(string.Empty, ReplacementTarget.Body, string.Empty, string.Empty,
            preferBookScope && _owner.HasBook ? RuleScope.Book : RuleScope.Global,
            null, isNew: true, "新建规则");

    private void Load(string name, ReplacementTarget target, string pattern, string replacement, RuleScope scope,
        ReplacementRule? rule, bool isNew, string title)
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
        _owner.RequestConfirm("放弃未保存的修改？", "当前规则有尚未保存的修改，返回后将丢失。", "放弃", Close);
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

    private void SetTarget(ReplacementTarget target)
    {
        _syncingTarget = true;
        try
        {
            IsBodyTarget = target == ReplacementTarget.Body;
            IsTitleTarget = target == ReplacementTarget.Title;
        }
        finally
        {
            _syncingTarget = false;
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

    /// <summary>字段变化后的统一处理：保存可用性、未保存标记，并在有示例时重新跑测试区。</summary>
    private void OnFieldChanged()
    {
        if (_loading) return;
        UpdateCanSave();
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(TargetHint));
        OnPropertyChanged(nameof(ScopeHint));
        OnPropertyChanged(nameof(HasScopeHint));
        OnPropertyChanged(nameof(DeleteConfirmBody));
        OnPropertyChanged(nameof(IsBookScopeEnabled));
        if (IsOpen && !string.IsNullOrEmpty(Example)) ScheduleTest();
    }

    // ---- 测试区 ------------------------------------------------------------

    private void ResetTest()
    {
        _testTimedOut = false;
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
        var result = ReplacementRuleTester.Test(draft, sample);
        LastTestResult = result;
        switch (result.Status)
        {
            case ReplacementRuleTestStatus.Ok:
                _testTimedOut = false;
                ShowPreview = true;
                Preview = result.Preview;
                TestState = RuleTestState.Ok;
                TestStatusText = $"匹配 {result.MatchCount} 处";
                break;
            case ReplacementRuleTestStatus.NoMatch:
                _testTimedOut = false;
                ShowPreview = true;
                Preview = result.Preview;
                TestState = RuleTestState.Info;
                TestStatusText = "没有匹配";
                break;
            case ReplacementRuleTestStatus.Timeout:
                _testTimedOut = true;
                ShowPreview = false;
                Preview = string.Empty;
                TestState = RuleTestState.Error;
                TestStatusText = "匹配超时，请简化规则";
                break;
            case ReplacementRuleTestStatus.InvalidPattern:
                _testTimedOut = false;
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
                       && !_testTimedOut;
        if (CanSave != canSave) CanSave = canSave;
    }

    private bool ValidatePattern(string? pattern)
    {
        if (PatternOptional) return true;
        if (string.IsNullOrWhiteSpace(pattern)) return false;
        return RegexSafety.TryCompile(pattern, out _, out _);
    }

    // ---- 保存、删除、恢复此规则默认值 ------------------------------------------

    /// <summary>按当前表单生成规则对象（不修改原规则）。</summary>
    private ReplacementRule BuildDraft()
    {
        var draft = _target?.Clone() ?? new ReplacementRule
        {
            Id = "custom." + Guid.NewGuid().ToString("N"),
            Kind = ReplacementRuleKind.Custom,
            Target = ReplacementTarget.Body,
        };
        draft.Name = (Name ?? string.Empty).Trim();
        draft.Pattern = Pattern ?? string.Empty;
        draft.Replacement = Replacement ?? string.Empty;
        if (CanEditTarget)
            draft.Target = IsTitleTarget ? ReplacementTarget.Title : ReplacementTarget.Body;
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
        var scope = IsScopeBook ? RuleScope.Book : RuleScope.Global;
        Close();
        await _owner.SaveRuleAsync(original, draft, scope);
        return true;
    }

    /// <summary>删除规则：仅自建规则，先弹确认框「删除规则？」。</summary>
    public void RequestDelete()
    {
        if (_target is not { Kind: ReplacementRuleKind.Custom } rule) return;
        var target = rule;
        string body = DeleteConfirmBody;
        _owner.RequestConfirm("删除规则？", body, "删除",
            () => _ = RunSafelyAsync(async () =>
            {
                Close();
                await _owner.DeleteRuleAsync(target);
            }));
    }

    /// <summary>内置规则：把编辑器字段恢复为内置初始值（未保存状态，不自动保存）。</summary>
    public void RestoreBuiltinDefault()
    {
        if (_target is not { Kind: ReplacementRuleKind.Builtin } rule) return;
        var defaults = BuiltinReplacementRules.CreateDefault(rule.Id);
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
        catch (Exception ex) { App.WriteCrashLog("Replacement", ex); }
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
