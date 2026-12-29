using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.Core.Chaptering;
using InkReader.Core.Rules;
using InkReader.Core.Toc;

namespace InkReader.App.ViewModels.Settings;

/// <summary>目录规则列表中的一行：名称、标签、meta 与启用开关。</summary>
public partial class TocRuleRowVm : ObservableObject
{
    private readonly Action<TocRuleRowVm, bool> _onToggled;
    private bool _silent;

    public TocRuleRowVm(TocRule rule, bool isBookScoped, Action<TocRuleRowVm, bool> onToggled)
    {
        Rule = rule;
        IsBookScoped = isBookScoped;
        _onToggled = onToggled;
        _isEnabled = rule.Enabled;
    }

    public TocRule Rule { get; }

    /// <summary>是否位于本书配置（本书自建规则显示「仅本书」标签）。</summary>
    public bool IsBookScoped { get; }

    public string Name => Rule.Name;

    public bool ShowBuiltinTag => Rule.Origin == RuleOrigin.Builtin;

    public bool ShowCustomTag => Rule.Origin == RuleOrigin.Custom;

    public bool ShowBookTag => IsBookScoped;

    [ObservableProperty]
    private bool _isEnabled;

    /// <summary>「章节 · 已识别 120 章」一类的固定格式说明。</summary>
    [ObservableProperty]
    private string _meta = string.Empty;

    partial void OnIsEnabledChanged(bool value)
    {
        if (_silent) return;
        _onToggled(this, value);
    }

    public void SetEnabledSilently(bool value)
    {
        _silent = true;
        try { IsEnabled = value; }
        finally { _silent = false; }
    }
}

/// <summary>
/// 设置 › 目录规则：全局规则 / 本书规则两页签、内置规则库（默认启用）、自建规则编辑、
/// 当前书命中统计与规则变化通知。索引重建由 <see cref="ReaderViewModel"/> 根据 <see cref="Changed"/> 执行，
/// 完成（或失败）后通过 <see cref="BindIndex"/> / <see cref="SetRebuilding"/> 回传状态。
/// </summary>
public partial class TocRulesViewModel : ObservableObject
{
    private readonly SettingsStore _store;
    private readonly IMessenger _messenger;

    private TocGlobalProfile _global = TocProfiles.CreateDefaultGlobal();
    private TocBookProfile _book = new();
    private long _bookId;
    private ChapterIndex? _index;
    private bool _isRebuilding;
    private bool _syncingTab;

    public TocRulesViewModel(SettingsStore store, IMessenger messenger)
    {
        _store = store;
        _messenger = messenger;
        Editor = new TocRuleEditorViewModel(this);
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(TocRuleEditorViewModel.IsOpen)) return;
            OnPropertyChanged(nameof(IsOpenEditor));
            OnPropertyChanged(nameof(IsListOpen));
        };
        RebuildEngine();
    }

    /// <summary>规则变化：当前书需要按新规则重建章节索引（未打开书时由阅读页忽略）。</summary>
    public event EventHandler? Changed;

    /// <summary>三级规则编辑（面板内视图）。</summary>
    public TocRuleEditorViewModel Editor { get; }

    /// <summary>当前生效的目录规则快照（本书规则 → 全局规则）。打开书与重建索引用它。</summary>
    public TocRuleEngine Engine { get; private set; } = TocRuleEngine.Default;

    /// <summary>按当前全局目录规则构建只读引擎（批量导入新书时使用，不改动当前已打开书籍状态）。</summary>
    public TocRuleEngine CreateGlobalEngine()
        => TocRuleEngine.Create(TocProfiles.ResolveActive(_global, new TocBookProfile()));

    public bool IsOpenEditor => Editor.IsOpen;

    public bool IsListOpen => !Editor.IsOpen;

    // ---- 页签 ---------------------------------------------------------------

    [ObservableProperty]
    private bool _isGlobalTab = true;

    [ObservableProperty]
    private bool _isBookTab;

    partial void OnIsGlobalTabChanged(bool value) => OnTabToggled(value, toBook: false);

    partial void OnIsBookTabChanged(bool value) => OnTabToggled(value, toBook: true);

    private void OnTabToggled(bool selected, bool toBook)
    {
        if (!selected || _syncingTab) return;
        if (IsBookTab == toBook && IsGlobalTab == !toBook) return;
        _syncingTab = true;
        try
        {
            IsGlobalTab = !toBook;
            IsBookTab = toBook;
        }
        finally
        {
            _syncingTab = false;
        }
        RefreshRows();
        OnPropertyChanged(string.Empty);
    }

    // ---- 状态 ---------------------------------------------------------------

    public TocGlobalProfile Global => _global;

    public TocBookProfile BookProfile => _book;

    public long BookId => _bookId;

    public string BookTitle { get; private set; } = string.Empty;

    public bool HasBook => _bookId > 0;

    /// <summary>当前书是否正在后台按新规则重建索引。</summary>
    public bool IsRebuilding => _isRebuilding;

    /// <summary>全局页签的规则行（内置 5 条 → 全局自建）。</summary>
    public ObservableCollection<TocRuleRowVm> GlobalRules { get; } = [];

    /// <summary>本书页签的规则行（本书自建）。</summary>
    public ObservableCollection<TocRuleRowVm> BookRules { get; } = [];

    public int TotalRuleCount => ActiveRules().Count;

    public int EnabledRuleCount => ActiveRules().Count(r => r.Enabled);

    public string EnabledCountText => $"已启用 {EnabledRuleCount} / {TotalRuleCount}";

    public string RulesEmptyText => "还没有本书规则";

    public bool ShowRulesEmpty => ActiveRules().Count == 0 && !ShowBookTabHint;

    public bool ShowBookTabHint => IsBookTab && !HasBook;

    public bool ShowRulesList => IsGlobalTab || HasBook;

    public bool ShowResetBuiltins => IsGlobalTab;

    public bool ShowNewRule => IsGlobalTab || HasBook;

    /// <summary>当前书信息块（打开书后才显示）。</summary>
    public bool ShowBookBlock => HasBook;

    /// <summary>当前书识别结果一句话：正在识别 / 已识别 N 章 · M 卷。</summary>
    public string BookSummaryText
    {
        get
        {
            if (!HasBook) return string.Empty;
            if (_isRebuilding) return "正在重新识别目录…";
            if (_index is null) return "正在识别目录…";
            int volumes = _index.Groups.Count(g => !g.IsImplicit);
            return $"已识别 {FormatCount(_index.Chapters.Count)} 章 · {FormatCount(volumes)} 卷";
        }
    }

    /// <summary>本书页签提示里的书名（空书名时回退为「当前书」）。</summary>
    public string BookHintTitle => string.IsNullOrWhiteSpace(BookTitle) ? "当前书" : $"《{BookTitle}》";

    /// <summary>本书页签说明行文案。</summary>
    public string BookScopeHintText => HasBook
        ? $"仅对{BookHintTitle}生效，匹配优先于全局规则。"
        : "打开一本书后可配置本书规则。";

    // ---- 加载与书籍挂载 -------------------------------------------------------

    /// <summary>加载全局目录规则配置（启动时调用一次）。</summary>
    public async Task LoadAsync()
    {
        string? json = await _store.GetSettingAsync<string>(SettingsStore.KeyTocGlobal);
        _global = TocProfiles.LoadGlobal(json);
        RebuildEngine();
        RefreshRows();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// 打开书时由 LibraryService 的规则解析器调用：载入本书目录规则、合成引擎并返回，
    /// 供本次索引（或缓存指纹校验）使用。不是打开书籍主流程的操作不应直接调用它。
    /// </summary>
    public async Task<TocRuleEngine> PrepareForBookAsync(long bookId, string bookTitle = "")
    {
        string? json = await _store.GetSettingAsync<string>(SettingsStore.TocBookKey(bookId));
        _bookId = bookId;
        BookTitle = bookTitle;
        _index = null;
        _isRebuilding = false;
        _book = TocProfiles.LoadBook(json);
        RebuildEngine();
        RefreshRows();
        OnPropertyChanged(string.Empty);
        return Engine;
    }

    /// <summary>索引就绪（打开完成或重建完成）后绑定当前书的索引，用于显示命中统计。</summary>
    public void BindIndex(long bookId, ChapterIndex? index)
    {
        if (_bookId != bookId) return;
        _index = index;
        _isRebuilding = false;
        RefreshRows();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>后台重建开始 / 结束：规则行 meta 与当前书摘要切换到「重新识别中…」。</summary>
    public void SetRebuilding(bool value)
    {
        if (_isRebuilding == value) return;
        _isRebuilding = value;
        RefreshRows();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>关闭书时调用：清空本书规则与统计，引擎退回仅全局规则。</summary>
    public void DetachBook()
    {
        _bookId = 0;
        BookTitle = string.Empty;
        _index = null;
        _isRebuilding = false;
        _book = new TocBookProfile();
        RebuildEngine();
        RefreshRows();
        OnPropertyChanged(string.Empty);
    }

    // ---- 规则操作 -----------------------------------------------------------

    /// <summary>切换一条规则的启用状态：保存到所在配置、重建引擎并通知阅读页。</summary>
    public async Task SetRuleEnabledAsync(TocRule rule, bool enabled)
    {
        if (rule.Enabled == enabled) return;
        rule.Enabled = enabled;
        await PersistOwnerAsync(rule);
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>保存规则编辑结果（<paramref name="original"/> 为 null 表示新建）；<paramref name="scope"/> 决定保存到全局还是本书配置。</summary>
    public async Task SaveRuleAsync(TocRule? original, TocRule updated, RuleScope scope)
    {
        bool persistGlobal = false, persistBook = false;

        if (original is null)
        {
            updated.Origin = RuleOrigin.Custom;
            if (scope == RuleScope.Book && HasBook)
            {
                _book.Rules.Add(updated);
                persistBook = true;
            }
            else
            {
                _global.Rules.Add(updated);
                persistGlobal = true;
            }
        }
        else if (_book.Rules.Contains(original))
        {
            int index = _book.Rules.IndexOf(original);
            if (original.Origin == RuleOrigin.Custom && scope == RuleScope.Global)
            {
                _book.Rules.RemoveAt(index);
                updated.Origin = RuleOrigin.Custom;
                _global.Rules.Add(updated);
                persistBook = true;
                persistGlobal = true;
            }
            else
            {
                _book.Rules[index] = updated;
                persistBook = true;
            }
        }
        else
        {
            int index = _global.Rules.IndexOf(original);
            if (index < 0) return;
            if (original.Origin == RuleOrigin.Custom && scope == RuleScope.Book && HasBook)
            {
                _global.Rules.RemoveAt(index);
                updated.Origin = RuleOrigin.Custom;
                _book.Rules.Add(updated);
                persistGlobal = true;
                persistBook = true;
            }
            else
            {
                _global.Rules[index] = updated;
                persistGlobal = true;
            }
        }

        if (persistGlobal) await PersistGlobalAsync();
        if (persistBook) await PersistBookAsync();
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
        _messenger.Send(new Messages.Toast("规则已保存"));
    }

    /// <summary>删除一条自建目录规则。</summary>
    public async Task DeleteRuleAsync(TocRule rule)
    {
        if (rule.Origin != RuleOrigin.Custom) return;
        bool persistGlobal = _global.Rules.Remove(rule);
        bool persistBook = _book.Rules.Remove(rule);
        if (persistGlobal) await PersistGlobalAsync();
        if (persistBook) await PersistBookAsync();
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
        _messenger.Send(new Messages.Toast("规则已删除"));
    }

    /// <summary>内置 5 条恢复默认并全部启用；全局自建与本书规则不受影响。</summary>
    public async Task ResetBuiltinsAsync()
    {
        TocProfiles.ResetBuiltinsToEnabled(_global);
        await PersistGlobalAsync();
        RebuildEngine();
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
        _messenger.Send(new Messages.Toast("内置规则已恢复默认"));
    }

    /// <summary>「恢复内置规则默认」确认框。</summary>
    public void RequestResetBuiltins()
        => _messenger.Send(new Messages.Confirm(
            "恢复内置规则默认？",
            "内置目录规则的名称、匹配与标题模板恢复初始值并重新启用；自建规则和本书规则不受影响。",
            "恢复默认",
            () => _ = RunSafelyAsync(ResetBuiltinsAsync)));

    public void RequestConfirm(string title, string body, string okText, Action onOk)
        => _messenger.Send(new Messages.Confirm(title, body, okText, onOk));

    public bool IsRuleInBookProfile(TocRule rule) => _book.Rules.Contains(rule);

    public static string FormatCount(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    // ---- 内部 ---------------------------------------------------------------

    private List<TocRule> ActiveRules()
        => IsBookTab ? TocProfiles.RulesForBookTab(_book) : TocProfiles.RulesForGlobalTab(_global);

    private void RebuildEngine()
        => Engine = TocRuleEngine.Create(TocProfiles.ResolveActive(_global, _book));

    private string BuildMeta(TocRule rule)
    {
        string kind = rule.Kind == TocRuleKind.Volume ? "卷" : "章节";
        if (!rule.Enabled) return $"{kind} · 已停用";
        if (!HasBook) return $"{kind} · 打开书籍后统计";
        if (_isRebuilding) return $"{kind} · 重新识别中…";
        if (_index is null) return $"{kind} · 统计中…";
        _index.RuleHits.TryGetValue(rule.Id, out int hits);
        if (hits <= 0) return $"{kind} · 未命中";
        return rule.Kind == TocRuleKind.Volume
            ? $"{kind} · 已识别 {FormatCount(hits)} 卷"
            : $"{kind} · 已识别 {FormatCount(hits)} 章";
    }

    private void RefreshRows()
    {
        RefreshRowsCore(GlobalRules, TocProfiles.RulesForGlobalTab(_global), isBookScoped: false);
        RefreshRowsCore(BookRules, TocProfiles.RulesForBookTab(_book), isBookScoped: true);
    }

    private void RefreshRowsCore(ObservableCollection<TocRuleRowVm> rows, List<TocRule> desired, bool isBookScoped)
    {
        bool sameSet = desired.Count == rows.Count;
        if (sameSet)
        {
            for (int i = 0; i < desired.Count; i++)
            {
                if (!ReferenceEquals(rows[i].Rule, desired[i]))
                {
                    sameSet = false;
                    break;
                }
            }
        }
        if (!sameSet)
        {
            rows.Clear();
            foreach (var rule in desired)
                rows.Add(new TocRuleRowVm(rule, isBookScoped, OnRowToggled));
        }
        for (int i = 0; i < desired.Count; i++)
        {
            var row = rows[i];
            row.SetEnabledSilently(desired[i].Enabled);
            row.Meta = BuildMeta(desired[i]);
        }
    }

    private void RefreshAll()
    {
        RefreshRows();
        OnPropertyChanged(string.Empty);
    }

    private void OnRowToggled(TocRuleRowVm row, bool enabled)
        => _ = RunSafelyAsync(() => SetRuleEnabledAsync(row.Rule, enabled));

    private async Task PersistOwnerAsync(TocRule rule)
    {
        if (_book.Rules.Contains(rule)) await PersistBookAsync();
        else await PersistGlobalAsync();
    }

    private async Task PersistGlobalAsync()
        => await _store.SaveAsync(SettingsStore.KeyTocGlobal, TocProfiles.SaveGlobal(_global));

    private async Task PersistBookAsync()
    {
        if (_bookId <= 0) return;
        await _store.SaveAsync(SettingsStore.TocBookKey(_bookId), TocProfiles.SaveBook(_book));
    }

    private static async Task RunSafelyAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { App.WriteCrashLog("TocRules", ex); }
    }

    // ---- 命令 ---------------------------------------------------------------

    [RelayCommand]
    private void NewRule() => Editor.OpenNew(IsBookTab);

    [RelayCommand]
    private void EditRule(TocRuleRowVm? row)
    {
        if (row is not null) Editor.Open(row.Rule, row.IsBookScoped);
    }

    [RelayCommand]
    private void ResetBuiltins() => RequestResetBuiltins();

    /// <summary>Esc / 返回条在规则编辑打开时调用：已处理（无修改直接回列表；有修改弹确认框）。</summary>
    public bool HandleEditorBack()
    {
        if (!Editor.IsOpen) return false;
        Editor.RequestClose();
        return true;
    }
}
