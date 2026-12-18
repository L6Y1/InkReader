using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.Speech;

namespace InkReader.App.ViewModels.Speech;

/// <summary>音色选择器里的一项。试听中（<see cref="IsTrialPlaying"/>）时试听按钮改为强调描边。</summary>
public partial class VoiceOptionVm : ObservableObject
{
    public VoiceOptionVm(string id, string name, string description, bool isCurrent)
    {
        Id = id;
        Name = name;
        Description = description;
        IsCurrent = isCurrent;
    }

    public string Id { get; }

    public string Name { get; }

    public string Description { get; }

    /// <summary>是否为当前音色：整行浅强调底 + 左竖条 + 勾选（规范 v2.9）。</summary>
    public bool IsCurrent { get; }

    [ObservableProperty] private bool _isTrialPlaying;
}

/// <summary>音色选择器顶部档位筛选的一枚胶囊（「全部」或某一档的短名）。</summary>
public partial class TierChipVm(string id, string label) : ObservableObject
{
    public const string AllId = "all";

    public string Id { get; } = id;

    public string Label { get; } = label;

    [ObservableProperty] private bool _isSelected;
}

/// <summary>
/// 就地展开的音色选择器：搜索 + 档位筛选 + 档位说明 + 固定高 240 的列表 + 试听
/// （规范 v2.4 §3.8、v2.6 §3.11 B、v2.8 §3.13）。
///
/// 朗读页签的角色行与「设置 · 朗读」的默认音色行共用这一份，两处的差别只有
/// 「选中之后做什么」——由 <see cref="Open"/> 的回调注入，组件本身不认识角色与设置。
/// 目录按需读取（<see cref="Func{VoiceCatalog}"/>）：切换平台或豆包目录拉取完成后，
/// 下一次展开 / 刷新就拿到当前目录。多档平台才显示档位胶囊；单档平台只保留档位说明行。
/// </summary>
public partial class VoicePickerViewModel : ObservableObject
{
    private readonly Func<VoiceCatalog> _catalogProvider;
    private Action<string>? _onSelect;
    private Action<string>? _onTrial;
    private string? _currentVoiceId;
    private string _selectedTierId = TierChipVm.AllId;
    private bool _showTierChips = true;

    public VoicePickerViewModel(VoiceCatalog catalog) : this(() => catalog) { }

    public VoicePickerViewModel(Func<VoiceCatalog> catalogProvider, IMessenger? messenger = null)
    {
        _catalogProvider = catalogProvider;
        if (messenger is not null)
        {
            // 试听播完（或被打断）后收起「试听中」描边；试听失败同样会收到这条消息
            messenger.Register<Messages.PreviewVoiceEnded>(this, (_, message) =>
            {
                foreach (var option in Options)
                {
                    if (option.Id == message.VoiceId) option.IsTrialPlaying = false;
                }
            });
        }
    }

    private VoiceCatalog Catalog => _catalogProvider();

    public ObservableCollection<VoiceOptionVm> Options { get; } = [];

    /// <summary>档位筛选胶囊：全部 / 2.0 / 1.0 / 大模型 / 精品。没有档位概念或只有一档的平台为空。</summary>
    public ObservableCollection<TierChipVm> TierChips { get; } = [];

    /// <summary>
    /// 胶囊行是否出现：只有 2 个及以上档位才需要选（豆包单档整行不出现）；
    /// 默认音色槽内的选择器为紧凑形态（原型 pickerHtml chips:false），不渲染胶囊行。
    /// </summary>
    public bool HasTierFilter => _showTierChips && Catalog.HasTierSelector && TierChips.Count > 0;

    /// <summary>档位说明行是否出现：有档位定义的平台始终显示（多档与单档都有），与胶囊行分开控制；紧凑形态不渲染。</summary>
    public bool ShowTierSummary => _showTierChips && IsOpen && Catalog.HasTiers;

    /// <summary>当前筛选的档位 Id，或「全部」。</summary>
    public string SelectedTierId => _selectedTierId;

    /// <summary>是否处于展开状态。收起时不保留列表，下次展开重新算。</summary>
    public bool IsOpen { get; private set; }

    [ObservableProperty]
    private string _filter = string.Empty;

    partial void OnFilterChanged(string value) => Refresh();

    /// <summary>
    /// 档位说明行：多档单档「档位全名 · N 个音色 · 单价」；多档全部「全部档位 · N 个音色 · 按音色所属档位计费」；
    /// 单档平台（豆包 3.0）固定为「豆包 3.0 · N 个音色 · 约 1.47 元/万字符」。
    /// </summary>
    public string TierSummary
    {
        get
        {
            var catalog = Catalog;
            if (!catalog.HasTiers) return string.Empty;
            if (!catalog.HasTierSelector)
            {
                var only = catalog.Tiers[0];
                return only.PickerSummary(catalog.VoicesIn(only.Id).Count);
            }
            if (_selectedTierId == TierChipVm.AllId)
                return $"全部档位 · {catalog.Voices.Count} 个音色 · 按音色所属档位计费";
            return catalog.FindTier(_selectedTierId) is { } tier
                ? tier.PickerSummary(catalog.VoicesIn(tier.Id).Count)
                : string.Empty;
        }
    }

    public bool IsEmpty => IsOpen && Options.Count == 0;

    /// <summary>空态文案：全部档位（含单档平台）下是「没有匹配的音色」，多档的单档下是「本档位没有匹配的音色」。</summary>
    public string EmptyText => _selectedTierId == TierChipVm.AllId ? "没有匹配的音色" : "本档位没有匹配的音色";

    /// <summary>单档没有结果时给一个「在全部档位里搜」的按钮；单档平台没有这个按钮。</summary>
    public bool CanSearchAllTiers => IsEmpty && Catalog.HasTierSelector && _selectedTierId != TierChipVm.AllId;

    /// <summary>
    /// 展开时调用：记住当前音色、接上选中 / 试听的回调，并清掉上次留下的筛选。
    /// <paramref name="currentTierId"/> 是设置里的当前档位——默认停在「当前音色所在档」，
    /// 没有当前音色时才用它。
    /// </summary>
    public void Open(
        string? currentVoiceId,
        Action<string> onSelect,
        Action<string> onTrial,
        string? currentTierId = null,
        bool showTierChips = true)
    {
        var catalog = Catalog;
        IsOpen = true;
        _onSelect = onSelect;
        _onTrial = onTrial;
        _currentVoiceId = currentVoiceId;
        _showTierChips = showTierChips;
        // 单档平台内部一律用「全部」，不建胶囊；多档平台默认停在当前音色所在档
        _selectedTierId = catalog.HasTierSelector
            ? catalog.TierOf(currentVoiceId)?.Id ?? catalog.ResolveTierId(currentTierId)
            : TierChipVm.AllId;
        BuildTierChips();
        Filter = string.Empty;   // 值没变时生成器不回调 OnFilterChanged，所以下面统一重算
        Refresh();
        OnPropertyChanged(nameof(ShowTierSummary));
    }

    /// <summary>收起：断开回调并清空列表，避免收起后还留着上一次的选中项。</summary>
    public void Close()
    {
        IsOpen = false;
        _onSelect = null;
        _onTrial = null;
        Options.Clear();
        TierChips.Clear();
        _selectedTierId = TierChipVm.AllId;
        _showTierChips = true;
        Filter = string.Empty;
        NotifyDerived();
    }

    /// <summary>当前音色变了（别处改了音色），只重画列表里的「当前」标记。</summary>
    public void SetCurrent(string? voiceId)
    {
        _currentVoiceId = voiceId;
        Refresh();
    }

    /// <summary>
    /// 目录变了（切换平台、豆包目录拉取完成）：展开中时按新目录重建胶囊与列表；
    /// 收起时只刷新派生属性，下次展开会读到新目录。
    /// </summary>
    public void OnCatalogChanged()
    {
        if (!IsOpen)
        {
            NotifyDerived();
            return;
        }
        var catalog = Catalog;
        if (!catalog.HasTierSelector || catalog.FindTier(_selectedTierId) is null)
        {
            _selectedTierId = catalog.HasTierSelector
                ? catalog.TierOf(_currentVoiceId)?.Id ?? catalog.ResolveTierId(null)
                : TierChipVm.AllId;
        }
        BuildTierChips();
        Refresh();
    }

    [RelayCommand]
    private void Select(VoiceOptionVm? voice)
    {
        if (voice is null) return;
        _onSelect?.Invoke(voice.Id);
    }

    [RelayCommand]
    private void Trial(VoiceOptionVm? voice)
    {
        if (voice is null) return;
        // 同一时间只有一个「试听中」的描边；播放结束（PreviewVoiceEnded）或重新筛选列表后复位
        foreach (var option in Options) option.IsTrialPlaying = ReferenceEquals(option, voice);
        _onTrial?.Invoke(voice.Id);
    }

    /// <summary>点档位胶囊：只改筛选，不改选中，关键字保留。</summary>
    [RelayCommand]
    private void SelectTier(TierChipVm? chip)
    {
        if (chip is null) return;
        SetTier(chip.Id);
    }

    /// <summary>单档没有结果时：切到「全部」并保留关键字，直接跨档搜。</summary>
    [RelayCommand]
    private void SearchAllTiers() => SetTier(TierChipVm.AllId);

    private void SetTier(string tierId)
    {
        if (_selectedTierId == tierId) return;
        _selectedTierId = tierId;
        foreach (var chip in TierChips) chip.IsSelected = chip.Id == tierId;
        Refresh();
    }

    private void BuildTierChips()
    {
        TierChips.Clear();
        var catalog = Catalog;
        if (catalog.HasTierSelector)
        {
            TierChips.Add(new TierChipVm(TierChipVm.AllId, "全部"));
            foreach (var tier in catalog.Tiers)
                TierChips.Add(new TierChipVm(tier.Id, tier.ShortName));
            foreach (var chip in TierChips) chip.IsSelected = chip.Id == _selectedTierId;
        }
        OnPropertyChanged(nameof(HasTierFilter));
    }

    private void Refresh()
    {
        Options.Clear();
        var catalog = Catalog;
        if (IsOpen)
        {
            string filter = Filter.Trim();
            bool all = !catalog.HasTierSelector || _selectedTierId == TierChipVm.AllId;
            var voices = all ? catalog.Voices : catalog.VoicesIn(_selectedTierId);
            foreach (var voice in voices)
            {
                if (filter.Length > 0 && !Matches(catalog, voice, filter)) continue;
                Options.Add(new VoiceOptionVm(
                    voice.Id,
                    voice.Name,
                    catalog.DescriptionIn(voice, showTier: all && catalog.HasTierSelector),
                    voice.Id == _currentVoiceId));
            }
        }
        NotifyDerived();
    }

    private void NotifyDerived()
    {
        OnPropertyChanged(nameof(HasTierFilter));
        OnPropertyChanged(nameof(ShowTierSummary));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CanSearchAllTiers));
        OnPropertyChanged(nameof(TierSummary));
    }

    /// <summary>在当前筛选内搜：名称 + 元信息 + 档位短名（选「全部」即跨档搜；单档平台没有档位短名可搜）。</summary>
    private static bool Matches(VoiceCatalog catalog, VoiceInfo voice, string filter)
        => voice.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
           || voice.Description.Contains(filter, StringComparison.OrdinalIgnoreCase)
           || (catalog.TierOf(voice.Id)?.ShortName.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false);
}
