using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services.Speech;
using InkReader.Speech;

namespace InkReader.App.ViewModels.Settings;

/// <summary>设置里可选的一个音色（下拉框用）。</summary>
public sealed record DefaultVoiceOption(string Id, string Name);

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
        Voices = new ObservableCollection<DefaultVoiceOption>(
            settings.Catalog.Voices.Select(v => new DefaultVoiceOption(v.Id, v.Name)));
        SyncFromSettings();
        RefreshCacheSize();
    }

    public ObservableCollection<AiPresetOption> Presets { get; }

    public ObservableCollection<DefaultVoiceOption> Voices { get; }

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

    [ObservableProperty] private string? _narratorVoiceId;
    [ObservableProperty] private string? _maleVoiceId;
    [ObservableProperty] private string? _femaleVoiceId;

    partial void OnNarratorVoiceIdChanged(string? value)
    {
        if (!_syncing && value is not null) _ = _settings.SetDefaultVoiceAsync(VoiceGender.Unspecified, value);
    }

    partial void OnMaleVoiceIdChanged(string? value)
    {
        if (!_syncing && value is not null) _ = _settings.SetDefaultVoiceAsync(VoiceGender.Male, value);
    }

    partial void OnFemaleVoiceIdChanged(string? value)
    {
        if (!_syncing && value is not null) _ = _settings.SetDefaultVoiceAsync(VoiceGender.Female, value);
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
            NarratorVoiceId = _settings.NarratorVoiceId;
            MaleVoiceId = _settings.MaleVoiceId;
            FemaleVoiceId = _settings.FemaleVoiceId;
        }
        finally
        {
            _syncing = false;
        }

        TencentMaskText = _settings.TencentSecretIdMask ?? "未填写";
        AiKeyMaskText = _settings.AiApiKeyMask ?? "未填写";
        OnPropertyChanged(nameof(ModeHint));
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

/// <summary>AI 预设的一项。</summary>
public partial class AiPresetOption(string id, string name) : ObservableObject
{
    public string Id { get; } = id;

    public string Name { get; } = name;

    [ObservableProperty] private bool _isSelected;
}
