using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services.Speech;
using InkReader.Speech;

namespace InkReader.App.ViewModels.Speech;

/// <summary>朗读页签里的一个角色。当前朗读的角色同时用竖条与文字色标识（不只靠颜色）。</summary>
public partial class RoleVoiceVm : ObservableObject
{
    public required string Speaker { get; init; }

    public required RoleGender Gender { get; init; }

    public bool IsNarrator => Speaker == SpeechScript.NarratorSpeaker;

    /// <summary>圆形头像里的字：取角色名第一个字。</summary>
    public string Initial => Speaker.Length == 0 ? "？" : Speaker[..1];

    public string GenderLabel => Gender switch
    {
        RoleGender.Male => "男声",
        RoleGender.Female => "女声",
        _ => "旁白",
    };

    [ObservableProperty]
    private string _voiceId = string.Empty;

    [ObservableProperty]
    private string _voiceName = string.Empty;

    [ObservableProperty]
    private bool _isCurrent;

    [ObservableProperty]
    private bool _isExpanded;
}

/// <summary>音色选择器里的一项。</summary>
public sealed record VoiceOptionVm(string Id, string Name, string Description, bool IsCurrent);

/// <summary>
/// 朗读页签的视图模型：角色列表、就地展开的音色选择器、试听。
/// 播放本身由 <see cref="ReaderViewModel"/> 驱动，这里只负责「选谁用什么音色」。
/// </summary>
public partial class SpeechPanelViewModel : ObservableObject
{
    private readonly ReaderViewModel _reader;
    private readonly SpeechSettingsStore? _settings;

    public SpeechPanelViewModel(ReaderViewModel reader, SpeechSettingsStore? settings)
    {
        _reader = reader;
        _settings = settings;
        Catalog = settings?.Catalog ?? InkReader.Speech.Tencent.TencentVoiceCatalog.Create();
    }

    public VoiceCatalog Catalog { get; }

    public ObservableCollection<RoleVoiceVm> Roles { get; } = [];

    public ObservableCollection<VoiceOptionVm> Voices { get; } = [];

    /// <summary>当前展开音色选择器的角色；同一时间只有一个。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExpandedRole))]
    private RoleVoiceVm? _expandedRole;

    public bool HasExpandedRole => ExpandedRole is not null;

    [ObservableProperty]
    private string _voiceFilter = string.Empty;

    public bool HasRoles => Roles.Count > 0;

    public string ProviderName => Catalog.ProviderName;

    /// <summary>状态行右侧的平台与采样率角标（音色目录只由平台提供，这里取显示名）。</summary>
    public string ProviderBadge
    {
        get
        {
            string shortName = Catalog.ProviderName.Split('·').LastOrDefault()?.Trim() ?? Catalog.ProviderName;
            return $"{shortName} · 24k";
        }
    }

    /// <summary>本章角色表就绪后刷新列表；正在朗读的角色保持高亮。</summary>
    public void LoadRoster(IReadOnlyList<RoleVoice> roster)
    {
        string? current = Roles.FirstOrDefault(r => r.IsCurrent)?.Speaker;
        string? expanded = ExpandedRole?.Speaker;

        var rebuilt = roster.Select(r => new RoleVoiceVm
        {
            Speaker = r.Speaker,
            Gender = r.Gender,
            VoiceId = r.VoiceId,
            VoiceName = Catalog.NameOf(r.VoiceId),
            IsCurrent = r.Speaker == current,
            IsExpanded = r.Speaker == expanded,
        }).ToList();

        Roles.Clear();
        foreach (var role in rebuilt) Roles.Add(role);
        ExpandedRole = rebuilt.FirstOrDefault(r => r.IsExpanded);
        OnPropertyChanged(nameof(HasRoles));
        RefreshVoices();
    }

    public void SetCurrentSpeaker(string speaker)
    {
        foreach (var role in Roles)
            role.IsCurrent = role.Speaker == speaker;
    }

    /// <summary>播放中改了音色：只改显示，音频队列由阅读页更新。</summary>
    public void UpdateVoice(string speaker, string voiceId)
    {
        var role = Roles.FirstOrDefault(r => r.Speaker == speaker);
        if (role is null) return;
        role.VoiceId = voiceId;
        role.VoiceName = Catalog.NameOf(voiceId);
        RefreshVoices();
    }

    public void Clear()
    {
        Roles.Clear();
        Voices.Clear();
        ExpandedRole = null;
        OnPropertyChanged(nameof(HasRoles));
    }

    partial void OnVoiceFilterChanged(string value) => RefreshVoices();

    /// <summary>点角色行：就地展开 / 收起音色选择器。</summary>
    [RelayCommand]
    private void TogglePicker(RoleVoiceVm? role)
    {
        if (role is null) return;
        bool expand = !role.IsExpanded;
        foreach (var item in Roles) item.IsExpanded = false;
        role.IsExpanded = expand;
        ExpandedRole = expand ? role : null;
        VoiceFilter = string.Empty;
        RefreshVoices();
    }

    [RelayCommand]
    private async Task SelectVoiceAsync(VoiceOptionVm? voice)
    {
        if (voice is null || ExpandedRole is not { } role) return;
        var target = role;
        await _reader.ApplyRoleVoiceAsync(target.Speaker, voice.Id);
        UpdateVoice(target.Speaker, voice.Id);
        foreach (var item in Roles) item.IsExpanded = false;
        ExpandedRole = null;
        RefreshVoices();
    }

    [RelayCommand]
    private async Task TrialVoiceAsync(VoiceOptionVm? voice)
    {
        if (voice is null) return;
        await _reader.TrialVoiceAsync(voice.Id);
    }

    private void RefreshVoices()
    {
        Voices.Clear();
        if (ExpandedRole is not { } role) return;

        string filter = VoiceFilter.Trim();
        var items = Catalog.Voices
            .Where(v => filter.Length == 0
                        || v.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || v.Description.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(v => new VoiceOptionVm(v.Id, v.Name, v.Description, v.Id == role.VoiceId));

        foreach (var item in items) Voices.Add(item);
    }
}
