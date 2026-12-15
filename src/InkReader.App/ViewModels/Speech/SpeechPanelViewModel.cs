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

    /// <summary>这一行的音色选择器（与设置 · 朗读共用同一个组件）。</summary>
    public required VoicePickerViewModel Picker { get; init; }
}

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

    /// <summary>当前展开音色选择器的角色；同一时间只有一个。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExpandedRole))]
    private RoleVoiceVm? _expandedRole;

    public bool HasExpandedRole => ExpandedRole is not null;

    public bool HasRoles => Roles.Count > 0;

    public string ProviderName => Catalog.ProviderName;

    /// <summary>
    /// 状态行右侧的平台与采样率角标（规范 v2.6 §3.11 C）：角色可以跨档，
    /// 角标不再替整张角色表报一个档位，只报平台与采样率，如「腾讯云 · 24k」。
    /// </summary>
    public string ProviderBadge
    {
        get
        {
            string shortName = Catalog.ProviderName.Split('·')[0].Trim();
            if (shortName.Length == 0) shortName = Catalog.ProviderName;
            return $"{shortName} · 24k";
        }
    }

    /// <summary>界面显示的音色名：跨档时带「 · 档位短名」，同档原名。</summary>
    public string VoiceLabel(string? voiceId)
        => _settings is not null ? _settings.VoiceLabel(voiceId) : Catalog.NameOf(voiceId);

    /// <summary>档位切换后刷新所有角色行的跨档后缀（音色本身不变）。</summary>
    public void RefreshTierLabels()
    {
        foreach (var role in Roles)
        {
            role.VoiceName = VoiceLabel(role.VoiceId);
            role.Picker.SetCurrent(role.VoiceId);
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
            VoiceName = VoiceLabel(r.VoiceId),
            IsCurrent = r.Speaker == current,
            IsExpanded = r.Speaker == expanded,
            Picker = new VoicePickerViewModel(Catalog),
        }).ToList();

        Roles.Clear();
        foreach (var role in rebuilt) Roles.Add(role);
        ExpandedRole = rebuilt.FirstOrDefault(r => r.IsExpanded);
        OnPropertyChanged(nameof(HasRoles));

        // 换章会重建角色行（选择器是行自己的），展开着的那一行要重新接上回调
        if (ExpandedRole is { } open) OpenPicker(open);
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
        role.VoiceName = VoiceLabel(voiceId);
        role.Picker.SetCurrent(voiceId);
    }

    public void Clear()
    {
        foreach (var role in Roles) role.Picker.Close();
        Roles.Clear();
        ExpandedRole = null;
        OnPropertyChanged(nameof(HasRoles));
    }

    /// <summary>点角色行：就地展开 / 收起音色选择器。</summary>
    [RelayCommand]
    private void TogglePicker(RoleVoiceVm? role)
    {
        if (role is null) return;
        bool expand = !role.IsExpanded;
        foreach (var item in Roles)
        {
            item.IsExpanded = false;
            item.Picker.Close();
        }
        role.IsExpanded = expand;
        ExpandedRole = expand ? role : null;
        if (expand) OpenPicker(role);
    }

    /// <summary>把这一行的选择器接上「改本书映射」与「试听」，并标出当前音色。</summary>
    private void OpenPicker(RoleVoiceVm role)
        => role.Picker.Open(
            role.VoiceId,
            voiceId => _ = ApplyVoiceAsync(role, voiceId),
            voiceId => _ = _reader.TrialVoiceAsync(voiceId),
            _settings?.TierId);

    private async Task ApplyVoiceAsync(RoleVoiceVm role, string voiceId)
    {
        await _reader.ApplyRoleVoiceAsync(role.Speaker, voiceId);
        UpdateVoice(role.Speaker, voiceId);
        role.IsExpanded = false;
        role.Picker.Close();
        ExpandedRole = null;
    }
}
