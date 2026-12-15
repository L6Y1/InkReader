using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels.Speech;
using InkReader.Speech;

namespace InkReader.App.ViewModels.Settings;

/// <summary>
/// 设置 · 朗读：朗读方式、在线服务与密钥、默认音色、缓存。
/// 密钥输入框是只写的：保存后只显示末 4 位，界面上拿不到明文。
/// </summary>
public partial class VoiceSettingsViewModel : ObservableObject
{
    private readonly SpeechSettingsStore _settings;
    private readonly IMessenger _messenger;
    private bool _syncing;

    public VoiceSettingsViewModel(SpeechSettingsStore settings, IMessenger messenger)
    {
        _settings = settings;
        _messenger = messenger;
        Presets = new ObservableCollection<AiPresetOption>(
            AiServicePresets.All.Select(p => new AiPresetOption(p.Id, p.Name)));
        TierOptions = new ObservableCollection<TierOptionVm>(
            settings.Catalog.Tiers.Select(t => new TierOptionVm(t.Id, t.Name)));
        DefaultSlots = new ObservableCollection<DefaultVoiceSlotVm>(
        [
            new DefaultVoiceSlotVm("旁白", VoiceGender.Unspecified, settings.Catalog),
            new DefaultVoiceSlotVm("男声", VoiceGender.Male, settings.Catalog),
            new DefaultVoiceSlotVm("女声", VoiceGender.Female, settings.Catalog),
        ]);
        SyncFromSettings();
        RefreshCacheSize();
    }

    public ObservableCollection<AiPresetOption> Presets { get; }

    public string ProviderName => _settings.Catalog.ProviderName;

    // ---- 朗读方式 ----

    [ObservableProperty] private bool _isSystemMode = true;
    [ObservableProperty] private bool _isCloudMode;

    partial void OnIsSystemModeChanged(bool value)
    {
        if (value && !_syncing) _ = SetModeAsync(TtsReadMode.System);
    }

    partial void OnIsCloudModeChanged(bool value)
    {
        if (value && !_syncing) _ = SetModeAsync(TtsReadMode.Cloud);
    }

    public string ModeHint => IsCloudMode
        ? "顶栏喇叭开始朗读时会自动打开朗读页签，按角色切换音色。"
        : "使用 Windows 自带的离线语音，整页一个音色，不需要联网。";

    private async Task SetModeAsync(TtsReadMode mode)
    {
        _syncing = true;
        try
        {
            IsSystemMode = mode == TtsReadMode.System;
            IsCloudMode = mode == TtsReadMode.Cloud;
        }
        finally
        {
            _syncing = false;
        }
        OnPropertyChanged(nameof(ModeHint));
        await _settings.SetModeAsync(mode);
        _messenger.Send(new Messages.Toast(mode == TtsReadMode.Cloud ? "朗读方式：AI 分角色" : "朗读方式：系统朗读"));
    }

    // ---- 音色档位（规范 v2.6 §3.11 A） ----

    /// <summary>四档音色（超自然 2.0 / 超自然 1.0 / 大模型 / 精品），由目录带出。</summary>
    public ObservableCollection<TierOptionVm> TierOptions { get; }

    public bool HasTiers => TierOptions.Count > 0;

    /// <summary>选中档的说明行：音色数 · 单价（30 万字的书约 N 元）· 一句话。</summary>
    public string TierSummary
        => _settings.Tier is { } tier
            ? tier.Summary(_settings.Catalog.VoicesIn(tier.Id).Count)
            : string.Empty;

    /// <summary>点档位：换默认音色（只换仍停在旧档预设上的）并保存，不打断正在进行的朗读。</summary>
    [RelayCommand]
    private async Task SelectTierAsync(TierOptionVm? option)
    {
        if (option is null || option.Id == _settings.TierId) return;
        var result = await _settings.SetTierAsync(option.Id);
        if (result is null) return;
        SyncTiers();
        RefreshSlotLabels();
        NotifyVoiceIds();
        _messenger.Send(new Messages.Toast(result.ToastText));
    }

    private void SyncTiers()
    {
        foreach (var item in TierOptions) item.IsSelected = item.Id == _settings.TierId;
        OnPropertyChanged(nameof(TierSummary));
    }

    /// <summary>档位变了，三行默认音色的显示名要重算（跨档后缀随当前档位变化）。</summary>
    private void RefreshSlotLabels()
    {
        SyncSlot(DefaultSlots[0], _settings.NarratorVoiceId);
        SyncSlot(DefaultSlots[1], _settings.MaleVoiceId);
        SyncSlot(DefaultSlots[2], _settings.FemaleVoiceId);
    }

    // ---- 在线服务 ----

    [ObservableProperty] private string _selectedPresetId = AiServicePresets.DefaultId;
    [ObservableProperty] private string _aiBaseUrl = string.Empty;
    [ObservableProperty] private string _aiModel = string.Empty;

    /// <summary>只写：输入新密钥后点保存；为空表示不修改。</summary>
    [ObservableProperty] private string _aiKeyInput = string.Empty;

    [ObservableProperty] private string _tencentSecretIdInput = string.Empty;
    [ObservableProperty] private string _tencentSecretKeyInput = string.Empty;

    [ObservableProperty] private string _tencentMaskText = "未填写";
    [ObservableProperty] private string _aiKeyMaskText = "未填写";

    public bool HasTencentSecret => _settings.HasTencentSecret;

    public bool HasAiService => _settings.HasAiService;

    /// <summary>点预设：刷新地址与模型名，并保存。</summary>
    [RelayCommand]
    private async Task SelectPresetAsync(AiPresetOption? option)
    {
        if (option is null || option.Id == SelectedPresetId && option.IsSelected) return;
        foreach (var item in Presets) item.IsSelected = item.Id == option.Id;
        SelectedPresetId = option.Id;
        await ApplyPresetAsync(AiServicePresets.Find(option.Id));
    }

    private async Task ApplyPresetAsync(AiServicePreset preset)
    {
        await _settings.SetPresetAsync(preset);
        _syncing = true;
        try
        {
            AiBaseUrl = _settings.AiBaseUrl;
            AiModel = _settings.AiModel;
        }
        finally
        {
            _syncing = false;
        }
    }

    [RelayCommand]
    private async Task SaveServiceAsync()
    {
        await _settings.SetAiAsync(AiBaseUrl, AiModel, NullIfEmpty(AiKeyInput));
        string? secretId = NullIfEmpty(TencentSecretIdInput);
        string? secretKey = NullIfEmpty(TencentSecretKeyInput);
        if (secretId is not null || secretKey is not null)
        {
            if (secretId is null || secretKey is null)
            {
                _messenger.Send(new Messages.Toast("腾讯云的 SecretId 与 SecretKey 需要一起填写"));
                return;
            }
            await _settings.SetTencentSecretAsync(secretId, secretKey);
        }

        AiKeyInput = string.Empty;
        TencentSecretIdInput = string.Empty;
        TencentSecretKeyInput = string.Empty;
        SyncFromSettings();
        _messenger.Send(new Messages.Toast("在线朗读设置已保存"));
    }

    // ---- 默认音色 ----

    /// <summary>旁白 / 男声 / 女声三行，顺序固定（旁白恒在第一项）。</summary>
    public ObservableCollection<DefaultVoiceSlotVm> DefaultSlots { get; }

    /// <summary>当前展开音色选择器的行；同一时间只有一个。</summary>
    [ObservableProperty]
    private DefaultVoiceSlotVm? _expandedSlot;

    public string? NarratorVoiceId => DefaultSlots[0].VoiceId;

    public string? MaleVoiceId => DefaultSlots[1].VoiceId;

    public string? FemaleVoiceId => DefaultSlots[2].VoiceId;

    /// <summary>点一行：就地展开 / 收起音色选择器（与朗读页签同一个组件）。</summary>
    [RelayCommand]
    private void ToggleDefaultVoicePicker(DefaultVoiceSlotVm? slot)
    {
        if (slot is null) return;
        bool expand = !slot.IsExpanded;
        foreach (var item in DefaultSlots)
        {
            item.IsExpanded = false;
            item.Picker.Close();
        }
        slot.IsExpanded = expand;
        ExpandedSlot = expand ? slot : null;
        if (expand) OpenPicker(slot);
    }

    private void OpenPicker(DefaultVoiceSlotVm slot)
        => slot.Picker.Open(
            slot.VoiceId,
            voiceId => _ = ApplyDefaultVoiceAsync(slot, voiceId),
            voiceId => _messenger.Send(new Messages.PreviewVoice(voiceId)),
            _settings.TierId);

    /// <summary>选中就写库并收起：默认音色没有「预览」一说，选完即为生效值。</summary>
    private async Task ApplyDefaultVoiceAsync(DefaultVoiceSlotVm slot, string voiceId)
    {
        await _settings.SetDefaultVoiceAsync(slot.Gender, voiceId);
        SyncSlot(slot, voiceId);
        foreach (var item in DefaultSlots)
        {
            item.IsExpanded = false;
            item.Picker.Close();
        }
        ExpandedSlot = null;
        NotifyVoiceIds();
        _messenger.Send(new Messages.Toast($"{slot.Label}默认音色：{slot.VoiceName}"));
    }

    private void SyncSlot(DefaultVoiceSlotVm slot, string voiceId)
    {
        slot.VoiceId = voiceId;
        slot.VoiceName = _settings.VoiceLabel(voiceId);   // 跨档带「 · 档位短名」
        slot.Picker.SetCurrent(voiceId);
    }

    private void NotifyVoiceIds()
    {
        OnPropertyChanged(nameof(NarratorVoiceId));
        OnPropertyChanged(nameof(MaleVoiceId));
        OnPropertyChanged(nameof(FemaleVoiceId));
    }

    // ---- 缓存 ----

    [ObservableProperty] private string _cacheSizeText = "计算中…";

    [RelayCommand]
    private void RefreshCacheSize()
    {
        long bytes = new FileSpeechCache(SpeechPaths.CacheRoot).GetSizeBytes();
        CacheSizeText = bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
            _ => $"{bytes / 1024.0 / 1024.0:0.#} MB",
        };
    }

    [RelayCommand]
    private void ClearCache()
        => _messenger.Send(new Messages.Confirm(
            "清空朗读缓存？",
            "已合成的音频和已分析的分段会被删除，下次朗读同一章需要重新合成。",
            "清空",
            () => _ = ClearCacheCoreAsync()));

    private async Task ClearCacheCoreAsync()
    {
        await new FileSpeechCache(SpeechPaths.CacheRoot).ClearAsync();
        RefreshCacheSize();
        _messenger.Send(new Messages.Toast("朗读缓存已清空"));
    }

    // ---- 状态 ----

    private void SyncFromSettings()
    {
        _syncing = true;
        try
        {
            IsSystemMode = _settings.Mode == TtsReadMode.System;
            IsCloudMode = _settings.Mode == TtsReadMode.Cloud;
            SelectedPresetId = _settings.AiPresetId;
            foreach (var item in Presets) item.IsSelected = item.Id == SelectedPresetId;
            AiBaseUrl = _settings.AiBaseUrl;
            AiModel = _settings.AiModel;
            SyncSlot(DefaultSlots[0], _settings.NarratorVoiceId);
            SyncSlot(DefaultSlots[1], _settings.MaleVoiceId);
            SyncSlot(DefaultSlots[2], _settings.FemaleVoiceId);
            SyncTiers();
        }
        finally
        {
            _syncing = false;
        }

        NotifyVoiceIds();

        TencentMaskText = _settings.TencentSecretIdMask ?? "未填写";
        AiKeyMaskText = _settings.AiApiKeyMask ?? "未填写";
        OnPropertyChanged(nameof(ModeHint));
        OnPropertyChanged(nameof(TierSummary));
        OnPropertyChanged(nameof(HasTencentSecret));
        OnPropertyChanged(nameof(HasAiService));
    }

    /// <summary>设置从数据库读入之后调用，刷新面板上的全部内容。</summary>
    public void Reload()
    {
        SyncFromSettings();
        RefreshCacheSize();
    }

    private static string? NullIfEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>音色档位的一项（超自然 2.0 / 超自然 1.0 / 大模型 / 精品）。</summary>
public partial class TierOptionVm(string id, string name) : ObservableObject
{
    public string Id { get; } = id;

    public string Name { get; } = name;

    [ObservableProperty] private bool _isSelected;
}

/// <summary>AI 预设的一项。</summary>
public partial class AiPresetOption(string id, string name) : ObservableObject
{
    public string Id { get; } = id;

    public string Name { get; } = name;

    [ObservableProperty] private bool _isSelected;
}

/// <summary>
/// 默认音色里的一行：旁白 / 男声 / 女声。点行就地展开音色选择器，
/// 与朗读页签的角色行是同一个组件。
/// </summary>
public partial class DefaultVoiceSlotVm : ObservableObject
{
    public DefaultVoiceSlotVm(string label, VoiceGender gender, VoiceCatalog catalog)
    {
        Label = label;
        Gender = gender;
        Picker = new VoicePickerViewModel(catalog);
    }

    public string Label { get; }

    /// <summary>圆形头像里的字：取标签第一个字（旁 / 男 / 女），与朗读页签的角色行一致。</summary>
    public string Initial => Label.Length == 0 ? "？" : Label[..1];

    /// <summary>写回哪个默认音色；旁白是 <see cref="VoiceGender.Unspecified"/>。</summary>
    public VoiceGender Gender { get; }

    public VoicePickerViewModel Picker { get; }

    [ObservableProperty] private string? _voiceId;

    [ObservableProperty] private string _voiceName = string.Empty;

    [ObservableProperty] private bool _isExpanded;
}
