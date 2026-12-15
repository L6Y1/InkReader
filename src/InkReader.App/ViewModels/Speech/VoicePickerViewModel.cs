using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkReader.Speech;

namespace InkReader.App.ViewModels.Speech;

/// <summary>音色选择器里的一项。</summary>
public sealed record VoiceOptionVm(string Id, string Name, string Description, bool IsCurrent);

/// <summary>音色选择器顶部档位筛选的一枚胶囊（「全部」或某一档的短名）。</summary>
public partial class TierChipVm(string id, string label) : ObservableObject
{
    public const string AllId = "all";

    public string Id { get; } = id;

    public string Label { get; } = label;

    [ObservableProperty] private bool _isSelected;
}

/// <summary>
/// 就地展开的音色选择器：搜索 + 档位筛选 + 档位说明 + 固定高 240 的列表 + 试听（规范 v2.4 §3.8、v2.6 §3.11 B）。
///
/// 朗读页签的角色行与「设置 · 朗读」的默认音色行共用这一份，两处的差别只有
/// 「选中之后做什么」——由 <see cref="Open"/> 的回调注入，组件本身不认识角色与设置。
/// </summary>
public partial class VoicePickerViewModel : ObservableObject
{
    private readonly VoiceCatalog _catalog;
    private Action<string>? _onSelect;
    private Action<string>? _onTrial;
    private string? _currentVoiceId;
    private string _selectedTierId = TierChipVm.AllId;

    public VoicePickerViewModel(VoiceCatalog catalog) => _catalog = catalog;

    public ObservableCollection<VoiceOptionVm> Options { get; } = [];

    /// <summary>档位筛选胶囊：全部 / 2.0 / 1.0 / 大模型 / 精品。没有档位概念的平台为空。</summary>
    public ObservableCollection<TierChipVm> TierChips { get; } = [];

    public bool HasTierFilter => _catalog.HasTiers && TierChips.Count > 0;

    /// <summary>当前筛选的档位 Id，或「全部」。</summary>
    public string SelectedTierId => _selectedTierId;

    /// <summary>是否处于展开状态。收起时不保留列表，下次展开重新算。</summary>
    public bool IsOpen { get; private set; }

    [ObservableProperty]
    private string _filter = string.Empty;

    partial void OnFilterChanged(string value) => Refresh();

    /// <summary>档位说明行：单档「档位全名 · N 个音色 · 单价」；全部「全部档位 · N 个音色 · 按音色所属档位计费」。</summary>
    public string TierSummary
    {
        get
        {
            if (!_catalog.HasTiers) return string.Empty;
            if (_selectedTierId == TierChipVm.AllId)
                return $"全部档位 · {_catalog.Voices.Count} 个音色 · 按音色所属档位计费";
            return _catalog.FindTier(_selectedTierId) is { } tier
                ? tier.PickerSummary(_catalog.VoicesIn(tier.Id).Count)
                : string.Empty;
        }
    }

    public bool IsEmpty => IsOpen && Options.Count == 0;

    /// <summary>空态文案：全部档位下是「没有匹配的音色」，单档下是「本档位没有匹配的音色」。</summary>
    public string EmptyText => _selectedTierId == TierChipVm.AllId ? "没有匹配的音色" : "本档位没有匹配的音色";

    /// <summary>单档没有结果时给一个「在全部档位里搜」的按钮。</summary>
    public bool CanSearchAllTiers => IsEmpty && _selectedTierId != TierChipVm.AllId;

    /// <summary>
    /// 展开时调用：记住当前音色、接上选中 / 试听的回调，并清掉上次留下的筛选。
    /// <paramref name="currentTierId"/> 是设置里的当前档位——默认停在「当前音色所在档」，
    /// 没有当前音色时才用它。
    /// </summary>
    public void Open(
        string? currentVoiceId,
        Action<string> onSelect,
        Action<string> onTrial,
        string? currentTierId = null)
    {
        IsOpen = true;
        _onSelect = onSelect;
        _onTrial = onTrial;
        _currentVoiceId = currentVoiceId;
        _selectedTierId = _catalog.HasTiers
            ? _catalog.TierOf(currentVoiceId)?.Id ?? _catalog.ResolveTierId(currentTierId)
            : TierChipVm.AllId;
        BuildTierChips();
        Filter = string.Empty;   // 值没变时生成器不回调 OnFilterChanged，所以下面统一重算
        Refresh();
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
        Filter = string.Empty;
        OnPropertyChanged(nameof(HasTierFilter));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CanSearchAllTiers));
        OnPropertyChanged(nameof(TierSummary));
    }

    /// <summary>当前音色变了（别处改了音色），只重画列表里的「当前」标记。</summary>
    public void SetCurrent(string? voiceId)
    {
        _currentVoiceId = voiceId;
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
        if (_catalog.HasTiers)
        {
            TierChips.Add(new TierChipVm(TierChipVm.AllId, "全部"));
            foreach (var tier in _catalog.Tiers)
                TierChips.Add(new TierChipVm(tier.Id, tier.ShortName));
            foreach (var chip in TierChips) chip.IsSelected = chip.Id == _selectedTierId;
        }
        OnPropertyChanged(nameof(HasTierFilter));
    }

    private void Refresh()
    {
        Options.Clear();
        if (IsOpen)
        {
            string filter = Filter.Trim();
            bool all = !_catalog.HasTiers || _selectedTierId == TierChipVm.AllId;
            var voices = all ? _catalog.Voices : _catalog.VoicesIn(_selectedTierId);
            foreach (var voice in voices)
            {
                if (filter.Length > 0 && !Matches(voice, filter)) continue;
                Options.Add(new VoiceOptionVm(
                    voice.Id,
                    voice.Name,
                    _catalog.DescriptionIn(voice, showTier: all && _catalog.HasTiers),
                    voice.Id == _currentVoiceId));
            }
        }
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CanSearchAllTiers));
        OnPropertyChanged(nameof(TierSummary));
    }

    /// <summary>在当前筛选内搜：名称 + 元信息 + 档位短名（选「全部」即跨档搜）。</summary>
    private bool Matches(VoiceInfo voice, string filter)
        => voice.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
           || voice.Description.Contains(filter, StringComparison.OrdinalIgnoreCase)
           || (_catalog.TierOf(voice.Id)?.ShortName.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false);
}
