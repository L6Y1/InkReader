using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels;
using InkReader.Speech;

namespace InkReader.App.ViewModels.Speech;

/// <summary>
/// 朗读页签的视图模型（规范 v2.7 §3.12）：旁白 / 固定角色 / 临时角色三组，组内搜索与固定操作，
/// 以及与角色列表互斥的「音色选择」子页。播放本身由 <see cref="ReaderViewModel"/> 驱动，
/// 这里只负责「选谁用什么音色」的展示与交互状态。
/// </summary>
public partial class SpeechPanelViewModel : ObservableObject
{
    private const string FixedEmptyText = "还没有固定角色：点临时角色右侧的图钉，把当前音色按本书保存。";
    private const string TempEmptyText = "本章角色都已设为固定。";
    private const string PickNoteInPlay = "选定音色后自动返回角色列表，下一句起生效；试听会先停下正在进行的朗读；Esc 返回角色列表。";
    private const string PickNoteMissing = "该角色本章未出场：选定后只保存音色，下次出场时使用；Esc 返回角色列表。";
    private const string CatalogMissingToast = "音色列表未获取，请先到「设置 · 朗读」刷新音色列表";

    private readonly ReaderViewModel _reader;
    private readonly SpeechSettingsStore? _settings;
    private readonly IMessenger? _messenger;
    private readonly VoiceCatalog _staticCatalog;
    private readonly List<RoleVoiceVm> _roles = [];
    private string? _currentSpeaker;
    private bool _isPaused;

    public SpeechPanelViewModel(ReaderViewModel reader, SpeechSettingsStore? settings, IMessenger? messenger = null)
    {
        _reader = reader;
        _settings = settings;
        _messenger = messenger;
        _staticCatalog = InkReader.Speech.Tencent.TencentVoiceCatalog.Create();
        Picker = new VoicePickerViewModel(() => Catalog, messenger);
        FixedGroup = new RoleGroupViewModel("固定角色", FixedEmptyText, splitMissing: true);
        TempGroup = new RoleGroupViewModel("临时角色", TempEmptyText, splitMissing: false);
    }

    /// <summary>当前平台的音色目录（按需读取：切换平台或豆包目录拉取完成后立即反映新目录）。</summary>
    public VoiceCatalog Catalog => _settings?.Catalog ?? _staticCatalog;

    public RoleGroupViewModel FixedGroup { get; }

    public RoleGroupViewModel TempGroup { get; }

    /// <summary>音色选择子页里的共用选择器（与设置 · 朗读同一个组件）。</summary>
    public VoicePickerViewModel Picker { get; }

    [ObservableProperty]
    private RoleVoiceVm? _narrator;

    partial void OnNarratorChanged(RoleVoiceVm? value)
    {
        foreach (var role in _roles)
            role.IsCurrent = role.Speaker == _currentSpeaker && role.IsPresent;
        OnPropertyChanged(nameof(HasRoles));
    }

    /// <summary>至少有一行角色（旁白或固定 / 临时角色）时显示三张面板与底注。</summary>
    public bool HasRoles => Narrator is not null || FixedGroup.HasMembers || TempGroup.HasMembers;

    public string ProviderName => Catalog.ProviderName;

    /// <summary>
    /// 状态行右侧的平台角标只在「AI 分角色」时显示：系统朗读用本地系统音色，与云平台 / 采样率无关（12-17 BUG-18）。
    /// </summary>
    public bool ShowProviderBadge => _reader.IsCloudMode;

    /// <summary>朗读方式切换（系统 / AI 分角色）后刷新角标显隐。</summary>
    public void OnModeChanged() => OnPropertyChanged(nameof(ShowProviderBadge));

    /// <summary>
    /// 状态行右侧的平台与采样率角标（规范 v2.6 §3.11 C、v2.8 §3.13）：角色可以跨档，
    /// 角标不再替整张角色表报一个档位，只报平台短名与采样率，如「腾讯云 · 24k」「豆包 3.0 · 24k」。
    /// </summary>
    public string ProviderBadge
    {
        get
        {
            string shortName = Catalog.ProviderShortName;
            if (shortName.Length == 0) shortName = Catalog.ProviderName;
            return $"{shortName} · 24k";
        }
    }

    /// <summary>界面显示的音色名：跨档时带「 · 档位短名」，同档原名。</summary>
    public string VoiceLabel(string? voiceId)
        => _settings is not null ? _settings.VoiceLabel(voiceId) : Catalog.NameOf(voiceId);

    // ---- 音色选择子页 ----

    [ObservableProperty]
    private RoleVoiceVm? _pickingRole;

    partial void OnPickingRoleChanged(RoleVoiceVm? value)
    {
        OnPropertyChanged(nameof(IsPickingVoice));
        OnPropertyChanged(nameof(PickingInitial));
        OnPropertyChanged(nameof(PickingName));
        OnPropertyChanged(nameof(PickingSubtitle));
        OnPropertyChanged(nameof(PickNote));
    }

    public bool IsPickingVoice => PickingRole is not null;

    public string PickingInitial => PickingRole?.Initial ?? string.Empty;

    public string PickingName => PickingRole?.Speaker ?? string.Empty;

    /// <summary>子页当前角色卡副行：`固定角色 · [本章未出场 · ]当前 音色` / `临时角色 · 当前 音色` / `旁白 · 当前 音色`。</summary>
    public string PickingSubtitle
    {
        get
        {
            if (PickingRole is not { } role) return string.Empty;
            string kind = role.IsNarrator ? "旁白" : role.IsFixed ? "固定角色" : "临时角色";
            string missing = role.IsFixed && !role.IsPresent ? " · 本章未出场" : string.Empty;
            return $"{kind}{missing} · 当前 {VoiceLabel(role.VoiceId)}";
        }
    }

    public string PickNote => PickingRole is { IsFixed: true, IsPresent: false } ? PickNoteMissing : PickNoteInPlay;

    /// <summary>点角色行：进入该角色的音色选择子页；不改音色，直到在子页里选定。目录为空时不进子页，只提示。</summary>
    [RelayCommand]
    private void OpenRolePicker(RoleVoiceVm? role)
    {
        if (role is null) return;
        if (Catalog.Voices.Count == 0)
        {
            SendToast(CatalogMissingToast);
            return;
        }
        PickingRole = role;
        Picker.Open(
            role.VoiceId,
            voiceId => _ = ApplyPickedVoiceAsync(role, voiceId),
            OnTrialVoice,
            _settings?.TierId);
    }

    /// <summary>返回角色列表：不改音色、不弹 toast（焦点与滚动由视图恢复）。</summary>
    [RelayCommand]
    private void CloseRolePicker()
    {
        if (PickingRole is null) return;
        PickingRole = null;
        Picker.Close();
    }

    private async Task ApplyPickedVoiceAsync(RoleVoiceVm role, string voiceId)
    {
        try
        {
            bool saved = role.IsFixed && !role.IsPresent;
            await _reader.ApplyRoleVoiceAsync(role.Speaker, voiceId);
            PickingRole = null;
            Picker.Close();
            UpdateVoice(role.Speaker, voiceId);
            SendToast($"{role.Speaker} → {VoiceLabel(voiceId)} · {(saved ? "已保存" : "下一句生效")}");
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("SpeechPick", ex);
        }
    }

    /// <summary>试听：先让阅读页停下正在进行的朗读；只更新朗读状态，不重画音色列表与当前音色位置。</summary>
    private void OnTrialVoice(string voiceId)
    {
        bool wasActive = _reader.IsTtsActive;
        var voice = Catalog.Find(voiceId);
        string label = voice is null ? Catalog.NameOf(voiceId) : $"{voice.Name} · {voice.Description}";
        SendToast($"试听：{label}{(wasActive ? " · 已停止朗读" : string.Empty)}");
        _ = _reader.TrialVoiceAsync(voiceId);
    }

    // ---- 角色表与分组 ----

    /// <summary>章节角色表就绪后刷新三张面板：搜索词清空、子页收起、分组重新排序。</summary>
    public void LoadRoster(IReadOnlyList<SpeechRoleEntry> entries)
    {
        ClosePickerSilently();

        _roles.Clear();
        foreach (var entry in entries)
        {
            bool narrator = entry.Speaker == SpeechScript.NarratorSpeaker;
            var role = new RoleVoiceVm
            {
                Speaker = entry.Speaker,
                Gender = entry.Gender,
                IsNarrator = narrator,
                IsPresent = entry.IsPresent,
                IsFixed = entry.IsFixed,
                VoiceId = entry.VoiceId,
                IsCurrent = entry.Speaker == _currentSpeaker && entry.IsPresent,
                StateLabel = _isPaused ? "已暂停" : "正在读",
            };
            ApplyVoiceText(role);
            _roles.Add(role);
        }

        Narrator = _roles.FirstOrDefault(r => r.IsNarrator);
        RebuildGroups(clearQueries: true);
        OnPropertyChanged(nameof(HasRoles));
    }

    /// <summary>当前朗读句的说话人（暂停时右侧状态改为「已暂停」）。</summary>
    public void SetCurrentSpeaker(string speaker, bool paused = false)
    {
        _currentSpeaker = speaker;
        _isPaused = paused;
        foreach (var role in _roles)
        {
            role.IsCurrent = role.Speaker == speaker && role.IsPresent;
            if (role.Speaker == speaker) role.StateLabel = paused ? "已暂停" : "正在读";
        }
    }

    /// <summary>播放中改了音色：只改显示，音频队列由阅读页更新。</summary>
    public void UpdateVoice(string speaker, string voiceId)
    {
        var role = _roles.FirstOrDefault(r => r.Speaker == speaker);
        if (role is null) return;
        role.VoiceId = voiceId;
        ApplyVoiceText(role);
        if (ReferenceEquals(PickingRole, role))
        {
            Picker.SetCurrent(voiceId);
            OnPropertyChanged(nameof(PickingSubtitle));
        }
    }

    /// <summary>档位切换后刷新所有角色行的跨档后缀（音色本身不变）。</summary>
    public void RefreshTierLabels()
    {
        foreach (var role in _roles)
        {
            ApplyVoiceText(role);
            if (ReferenceEquals(PickingRole, role))
            {
                Picker.SetCurrent(role.VoiceId);
                OnPropertyChanged(nameof(PickingSubtitle));
            }
        }
    }

    /// <summary>切档位：关闭子页、清空两组搜索词、刷新跨档后缀（当前章已显示的临时音色不变）。</summary>
    public void OnTierChanged()
    {
        ClosePickerSilently();
        RefreshTierLabels();
        FixedGroup.ClearQueryCommand.Execute(null);
        TempGroup.ClearQueryCommand.Execute(null);
    }

    /// <summary>
    /// 平台切换或豆包目录（拉取开始 / 成功 / 失败）变化：收起音色选择子页，按新目录重刷角标与角色行音色名。
    /// 正在进行的朗读不打断；当前章已显示的临时角色音色不变，只更新显示。
    /// </summary>
    public void OnCatalogChanged()
    {
        ClosePickerSilently();
        Picker.OnCatalogChanged();
        RefreshTierLabels();
        OnPropertyChanged(nameof(ProviderName));
        OnPropertyChanged(nameof(ProviderBadge));
    }

    /// <summary>离开朗读页签 / 关闭抽屉：收起子页并清空组内搜索词。</summary>
    public void OnLeavingPanel()
    {
        ClosePickerSilently();
        FixedGroup.ClearQueryCommand.Execute(null);
        TempGroup.ClearQueryCommand.Execute(null);
    }

    public void Clear()
    {
        ClosePickerSilently();
        _roles.Clear();
        _currentSpeaker = null;
        _isPaused = false;
        Narrator = null;
        FixedGroup.Load([]);
        TempGroup.Load([]);
        OnPropertyChanged(nameof(HasRoles));
    }

    // ---- 设为固定 / 删除固定 ----

    [RelayCommand]
    private async Task ToggleFixedAsync(RoleVoiceVm? role)
    {
        if (role is null || role.IsNarrator) return;
        try
        {
            if (!role.IsFixed)
            {
                await _reader.PinFixedRoleAsync(role.Speaker, role.VoiceId);
                role.IsFixed = true;
                FixedGroup.ClearQueryCommand.Execute(null);
                RebuildGroups(clearQueries: false);
                SendToast($"已设为固定角色：{role.Speaker} · {VoiceLabel(role.VoiceId)}");
            }
            else
            {
                await _reader.RemoveFixedRoleAsync(role.Speaker);
                string name = role.Speaker;
                if (role.IsPresent)
                {
                    role.IsFixed = false;
                    TempGroup.ClearQueryCommand.Execute(null);
                    RebuildGroups(clearQueries: false);
                }
                else
                {
                    _roles.Remove(role);
                    RebuildGroups(clearQueries: false);
                }
                SendToast($"已删除固定角色：{name}");
            }
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("SpeechFixed", ex);
        }
    }

    private void RebuildGroups(bool clearQueries)
    {
        var fixedRoles = _roles.Where(r => !r.IsNarrator && r.IsFixed).ToList();
        var tempRoles = _roles.Where(r => !r.IsNarrator && !r.IsFixed && r.IsPresent).ToList();
        if (clearQueries)
        {
            FixedGroup.Load(fixedRoles);
            TempGroup.Load(tempRoles);
        }
        else
        {
            // 固定 / 删除只是把行移组：保留两组的滚动位置与搜索词（联动清词由上面按需触发）
            FixedGroup.SetSource(fixedRoles, resetToTop: false);
            TempGroup.SetSource(tempRoles, resetToTop: false);
        }
    }

    private void ApplyVoiceText(RoleVoiceVm role)
    {
        role.VoiceName = VoiceLabel(role.VoiceId);
        role.Subtitle = role.IsNarrator
            ? role.VoiceName
            : $"{role.VoiceName} · {GenderLabel(role)}";
    }

    private string GenderLabel(RoleVoiceVm role)
    {
        if (role.Gender == RoleGender.Male) return "男声";
        if (role.Gender == RoleGender.Female) return "女声";
        // 未出场的固定角色没有分析性别，按保存音色自身的性别显示；仍未知时沿用旧口径「旁白」
        return Catalog.Find(role.VoiceId)?.Gender switch
        {
            VoiceGender.Male => "男声",
            VoiceGender.Female => "女声",
            _ => "旁白",
        };
    }

    private void ClosePickerSilently()
    {
        if (PickingRole is null) return;
        PickingRole = null;
        Picker.Close();
    }

    private void SendToast(string text) => _messenger?.Send(new Messages.Toast(text));
}
