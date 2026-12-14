using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkReader.Speech;

namespace InkReader.App.ViewModels.Speech;

/// <summary>音色选择器里的一项。</summary>
public sealed record VoiceOptionVm(string Id, string Name, string Description, bool IsCurrent);

/// <summary>
/// 就地展开的音色选择器：搜索 + 固定高 240 的列表 + 试听（规范 v2.4 §3.8）。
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

    public VoicePickerViewModel(VoiceCatalog catalog) => _catalog = catalog;

    public ObservableCollection<VoiceOptionVm> Options { get; } = [];

    /// <summary>是否处于展开状态。收起时不保留列表，下次展开重新算。</summary>
    public bool IsOpen { get; private set; }

    [ObservableProperty]
    private string _filter = string.Empty;

    partial void OnFilterChanged(string value) => Refresh();

    /// <summary>
    /// 展开时调用：记住当前音色、接上选中 / 试听的回调，并清掉上次留下的筛选。
    /// </summary>
    public void Open(string? currentVoiceId, Action<string> onSelect, Action<string> onTrial)
    {
        IsOpen = true;
        _onSelect = onSelect;
        _onTrial = onTrial;
        _currentVoiceId = currentVoiceId;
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
        Filter = string.Empty;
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

    private void Refresh()
    {
        Options.Clear();
        if (!IsOpen) return;

        string filter = Filter.Trim();
        var items = _catalog.Voices
            .Where(v => filter.Length == 0
                        || v.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || v.Description.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(v => new VoiceOptionVm(v.Id, v.Name, v.Description, v.Id == _currentVoiceId));

        foreach (var item in items) Options.Add(item);
    }
}
