using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels.Speech;
using InkReader.Speech;
using InkReader.Speech.Doubao;
using InkReader.Speech.Tencent;

namespace InkReader.App.ViewModels.Settings;

/// <summary>
/// 设置 · 朗读：朗读方式、在线服务（AI 分析服务 / 语音平台 / 语音合成凭据）、豆包目录状态、
/// 音色档位、默认音色、缓存。
///
/// 密钥输入框是只写的：保存后只显示末 4 位，界面上拿不到明文。
/// 语音平台（规范 v2.8 §3.13）：腾讯云四档静态目录 / 火山引擎豆包 3.0 单档动态目录；
/// 两平台的凭据、默认音色、固定角色互不覆盖，界面按当前平台与目录状态刷新。
/// </summary>
public partial class VoiceSettingsViewModel : ObservableObject
{
    private const string TencentProviderHint = "四档音色，按档位计价；需要腾讯云语音合成密钥。";
    private const string DoubaoProviderHint = "单档 3.0 音色，运行时从官方接口拉取音色目录；按输入字符计费。";

    private const string TencentDefaultVoiceHint =
        "当前档位的默认音色；没有单独指定音色的角色按性别与年龄套用。点一行展开，可搜索、试听，也可以选用其他档位的音色。";
    private const string DoubaoDefaultVoiceHint =
        "当前平台的默认音色；没有单独指定音色的角色按性别与年龄套用。点一行展开，可搜索、试听。";
    private const string DoubaoDefaultVoiceHintEmpty =
        "音色列表为空：没有符合筛选条件的音色，可在「在线服务」点「刷新」重试。";
    private const string DoubaoDefaultVoiceHintMissing =
        "音色列表未获取：填写 AccessKey 与 SecretKey 并保存后会自动拉取。";

    private readonly SpeechSettingsStore _settings;
    private readonly IMessenger _messenger;
    private readonly Func<DateTimeOffset> _localNow;
    private bool _syncing;

    public VoiceSettingsViewModel(SpeechSettingsStore settings, IMessenger messenger, Func<DateTimeOffset>? localNow = null)
    {
        _settings = settings;
        _messenger = messenger;
        _localNow = localNow ?? (() => DateTimeOffset.Now);
        Presets = new ObservableCollection<AiPresetOption>(
            AiServicePresets.All.Select(p => new AiPresetOption(p.Id, p.Name)));
        TierOptions = new ObservableCollection<TierOptionVm>(
            settings.Catalog.Tiers.Select(t => new TierOptionVm(t.Id, t.Name, t.ShortName)));
        DefaultSlots = new ObservableCollection<DefaultVoiceSlotVm>(
        [
            new DefaultVoiceSlotVm("旁白", VoiceGender.Unspecified, () => _settings.Catalog, messenger),
            new DefaultVoiceSlotVm("男声", VoiceGender.Male, () => _settings.Catalog, messenger),
            new DefaultVoiceSlotVm("女声", VoiceGender.Female, () => _settings.Catalog, messenger),
        ]);
        _settings.CatalogChanged += OnCatalogChanged;
        _settings.ProviderChanged += OnProviderChanged;
        SyncFromSettings();
        RefreshCacheSize();
    }

    /// <summary>保存在线服务成功（校验通过并写库）。视图据此清空全部只写密码框。</summary>
    public event EventHandler? Saved;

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

    /// <summary>朗读方式下方的说明（规范 v2.9 固定文案）。</summary>
    public string ModeHint => "系统朗读离线可用、整页单一音色；AI 分角色需要联网与密钥。";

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

    // ---- 语音平台（规范 v2.8 §3.13） ----

    /// <summary>当前平台是腾讯云（分段控件左项，TwoWay 绑定）。</summary>
    [ObservableProperty] private bool _isTencentProvider = true;

    /// <summary>当前平台是火山引擎 · 豆包 3.0（分段控件右项，TwoWay 绑定）。</summary>
    [ObservableProperty] private bool _isDoubaoProvider;

    partial void OnIsTencentProviderChanged(bool value)
    {
        if (value && !_syncing) _ = ApplyProviderAsync(TencentVoiceCatalog.ProviderId);
    }

    partial void OnIsDoubaoProviderChanged(bool value)
    {
        if (value && !_syncing) _ = ApplyProviderAsync(DoubaoVoiceCatalog.ProviderId);
    }

    /// <summary>切换语音平台：点击即生效并写库（不需要点「保存在线服务」），完成后 toast。</summary>
    [RelayCommand]
    private Task SelectProviderAsync(string? providerId)
        => ApplyProviderAsync(SpeechSettingsStore.NormalizeProviderId(providerId));

    private async Task ApplyProviderAsync(string providerId)
    {
        if (_settings.ProviderId == providerId) return;
        _syncing = true;
        try
        {
            IsTencentProvider = string.Equals(providerId, TencentVoiceCatalog.ProviderId, StringComparison.Ordinal);
            IsDoubaoProvider = !IsTencentProvider;
        }
        finally
        {
            _syncing = false;
        }
        await _settings.SetProviderAsync(providerId);
        _messenger.Send(new Messages.Toast(IsTencentProvider ? "语音平台：腾讯云" : $"语音平台：{DoubaoVoiceCatalog.DisplayName}"));
    }

    /// <summary>平台说明（语音平台分段下方的一行小字）。</summary>
    public string ProviderHint => IsDoubaoProvider ? DoubaoProviderHint : TencentProviderHint;

    // ---- 音色档位（规范 v2.6 §3.11 A、v2.8 §3.13） ----

    /// <summary>档位分段项：腾讯云四档，豆包只有一档（不显示分段控件，仅保留在目录里供说明行使用）。</summary>
    public ObservableCollection<TierOptionVm> TierOptions { get; }

    public bool HasTiers => TierOptions.Count > 0;

    /// <summary>是否显示档位分段控件：只有 2 个及以上档位才显示，豆包单档不显示。</summary>
    public bool ShowTierSelector => _settings.Catalog.HasTierSelector;

    /// <summary>
    /// 选中档的说明行：腾讯云为「音色数 · 单价（30 万字的书约 N 元）· 一句话」；
    /// 豆包为单档说明，目录为空 / 未获取时首位换成「未获取音色列表」。
    /// </summary>
    public string TierSummary
    {
        get
        {
            if (_settings.Tier is not { } tier) return string.Empty;
            int count = _settings.Catalog.VoicesIn(tier.Id).Count;
            if (_settings.IsDoubaoProvider && count == 0)
                return $"未获取音色列表 · {tier.PriceText}（30 万字的书约 {tier.BookCostYuan} 元）· {tier.Blurb}";
            return tier.Summary(count);
        }
    }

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
        var tiers = _settings.Catalog.Tiers;
        bool same = TierOptions.Count == tiers.Count
                    && TierOptions.Select(t => t.Id).SequenceEqual(tiers.Select(t => t.Id));
        if (!same)
        {
            TierOptions.Clear();
            foreach (var tier in tiers) TierOptions.Add(new TierOptionVm(tier.Id, tier.Name, tier.ShortName));
        }
        foreach (var item in TierOptions) item.IsSelected = item.Id == _settings.TierId;
        OnPropertyChanged(nameof(HasTiers));
        OnPropertyChanged(nameof(ShowTierSelector));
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
    [ObservableProperty] private string _aiBaseUrl = "https://api.hunyuan.cloud.tencent.com/v1";
    [ObservableProperty] private string _aiModel = "hunyuan-lite";

    /// <summary>只写：输入新密钥后点保存；为空表示不修改。</summary>
    [ObservableProperty] private string _aiKeyInput = string.Empty;

    [ObservableProperty] private string _tencentSecretIdInput = string.Empty;
    [ObservableProperty] private string _tencentSecretKeyInput = string.Empty;

    // 豆包平台三项凭据（只写）：API Key 用于合成，AccessKey / SecretKey 用于拉取音色列表
    [ObservableProperty] private string _doubaoApiKeyInput = string.Empty;
    [ObservableProperty] private string _volcAccessKeyInput = string.Empty;
    [ObservableProperty] private string _volcSecretKeyInput = string.Empty;

    [ObservableProperty] private string _tencentMaskText = "未填写";
    [ObservableProperty] private string _aiKeyMaskText = "未填写";
    [ObservableProperty] private string _doubaoApiKeyMaskText = "未填写";
    [ObservableProperty] private string _volcAccessKeyMaskText = "未填写";
    [ObservableProperty] private string _volcSecretKeyMaskText = "未填写";

    public bool HasTencentSecret => _settings.HasTencentSecret;

    public bool HasAiService => _settings.HasAiService;

    public bool HasDoubaoApiKey => _settings.HasDoubaoApiKey;

    public bool HasVolcKeys => _settings.HasVolcKeys;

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
        string? secretId = NullIfEmpty(TencentSecretIdInput);
        string? secretKey = NullIfEmpty(TencentSecretKeyInput);
        string? apiKey = NullIfEmpty(DoubaoApiKeyInput);
        string? volcAccess = NullIfEmpty(VolcAccessKeyInput);
        string? volcSecret = NullIfEmpty(VolcSecretKeyInput);

        if (IsDoubaoProvider)
        {
            // 火山引擎 AccessKey 与 SecretKey 必须成对：只填一项时不保存豆包凭据，输入保留方便补全
            if ((volcAccess is null) != (volcSecret is null))
            {
                _messenger.Send(new Messages.Toast("火山引擎的 AccessKey 与 SecretKey 需要一起填写"));
                return;
            }
            await _settings.SetAiAsync(AiBaseUrl, AiModel, NullIfEmpty(AiKeyInput));
            if (apiKey is not null || volcAccess is not null)
                await _settings.SetDoubaoSecretAsync(apiKey, volcAccess, volcSecret);
        }
        else
        {
            await _settings.SetAiAsync(AiBaseUrl, AiModel, NullIfEmpty(AiKeyInput));
            if (secretId is not null || secretKey is not null)
            {
                if (secretId is null || secretKey is null)
                {
                    _messenger.Send(new Messages.Toast("腾讯云的 SecretId 与 SecretKey 需要一起填写"));
                    return;
                }
                await _settings.SetTencentSecretAsync(secretId, secretKey);
            }
        }

        AiKeyInput = string.Empty;
        TencentSecretIdInput = string.Empty;
        TencentSecretKeyInput = string.Empty;
        DoubaoApiKeyInput = string.Empty;
        VolcAccessKeyInput = string.Empty;
        VolcSecretKeyInput = string.Empty;
        SyncFromSettings();
        _messenger.Send(new Messages.Toast("在线朗读设置已保存"));
        Saved?.Invoke(this, EventArgs.Empty);
    }

    // ---- 豆包目录状态卡（规范 v2.8 §3.13；仅豆包平台显示） ----

    /// <summary>目录状态卡是否显示（仅当前平台为豆包）。</summary>
    public bool ShowDirectoryCard => IsDoubaoProvider;

    public string DirectoryTitle => BuildDirectoryCard().Title;

    public string DirectoryDetail => BuildDirectoryCard().Detail;

    public bool HasDirectoryDetail => DirectoryDetail.Length > 0;

    public string DirectoryActionText => BuildDirectoryCard().ActionText;

    public bool DirectoryActionEnabled => BuildDirectoryCard().ActionEnabled;

    public bool ShowDirectoryAction => BuildDirectoryCard().ShowAction;

    /// <summary>失败状态（主行用 --danger）。</summary>
    public bool DirectoryIsError => BuildDirectoryCard().IsError;

    /// <summary>主行用 --text2 的弱化状态（尚未填写凭据 / 尚未拉取）。</summary>
    public bool DirectoryIsMuted => BuildDirectoryCard().IsMuted;

    private (string Title, string Detail, string ActionText, bool ActionEnabled, bool ShowAction, bool IsError, bool IsMuted) BuildDirectoryCard()
    {
        var dir = _settings.DoubaoDirectory;
        int count = dir.Voices.Count;
        string time = dir.FetchedAt is { } fetched ? FormatFetchedAt(fetched) : string.Empty;
        switch (dir.State)
        {
            case DoubaoDirectoryState.Unconfigured:
                return ("音色列表未获取", "填写 AccessKey 与 SecretKey 并保存后自动拉取", string.Empty, false, false, false, true);
            case DoubaoDirectoryState.Idle:
                return ("音色列表未获取", "点击「刷新」获取音色列表", "刷新", true, true, false, true);
            case DoubaoDirectoryState.Loading:
                return dir.HasCache
                    ? ("正在更新音色列表…", $"仍可用 {time} 的 {count} 个音色", "刷新", false, true, false, false)
                    : ("正在获取音色列表…", string.Empty, "刷新", false, true, false, false);
            case DoubaoDirectoryState.Ready:
                return count == 0
                    ? ("已获取 0 个音色", "没有符合「中文 · 有声阅读 / 通用场景 / 角色扮演」的音色；可稍后点「刷新」重试", "刷新", true, true, false, false)
                    : ($"已获取 {count} 个音色", $"{time} 更新 · 中文 · 有声阅读 / 通用场景 / 角色扮演", "刷新", true, true, false, false);
            case DoubaoDirectoryState.Failed:
                string reason = string.IsNullOrEmpty(dir.FailureMessage) ? "请求失败，请稍后重试" : dir.FailureMessage;
                return dir.HasCache
                    ? ($"音色列表更新失败：{reason}", $"仍使用 {time} 的 {count} 个音色", "重试", true, true, true, false)
                    : ($"音色列表获取失败：{reason}", "请检查密钥后重试", "重试", true, true, true, false);
            default:
                return ("音色列表未获取", string.Empty, "刷新", true, true, false, true);
        }
    }

    /// <summary>时间格式 MM-dd HH:mm，非当年带年份（如 2025-12-16 23:05）；按界面本地时区显示。</summary>
    private string FormatFetchedAt(DateTimeOffset utc)
    {
        var now = _localNow();
        var local = utc.ToOffset(now.Offset);
        return local.Year == now.Year ? local.ToString("MM-dd HH:mm") : local.ToString("yyyy-MM-dd HH:mm");
    }

    /// <summary>手动刷新 / 重试：立即进入拉取中，成功后 toast「音色列表已更新：N 个音色」；失败只更新状态卡。</summary>
    [RelayCommand]
    private async Task RefreshDoubaoAsync()
    {
        bool ok = await _settings.RefreshDoubaoCatalogAsync();
        if (ok)
            _messenger.Send(new Messages.Toast($"音色列表已更新：{_settings.DoubaoDirectory.Voices.Count} 个音色"));
    }

    private void NotifyDirectoryCard()
    {
        OnPropertyChanged(nameof(ShowDirectoryCard));
        OnPropertyChanged(nameof(DirectoryTitle));
        OnPropertyChanged(nameof(DirectoryDetail));
        OnPropertyChanged(nameof(HasDirectoryDetail));
        OnPropertyChanged(nameof(DirectoryActionText));
        OnPropertyChanged(nameof(DirectoryActionEnabled));
        OnPropertyChanged(nameof(ShowDirectoryAction));
        OnPropertyChanged(nameof(DirectoryIsError));
        OnPropertyChanged(nameof(DirectoryIsMuted));
    }

    // ---- 默认音色 ----

    /// <summary>旁白 / 男声 / 女声三行，顺序固定（旁白恒在第一项）。</summary>
    public ObservableCollection<DefaultVoiceSlotVm> DefaultSlots { get; }

    /// <summary>默认音色说明文字：按平台与豆包目录状态切换。</summary>
    public string DefaultVoiceHint
    {
        get
        {
            if (_settings.IsTencentProvider) return TencentDefaultVoiceHint;
            var dir = _settings.DoubaoDirectory;
            if (dir.Voices.Count > 0) return DoubaoDefaultVoiceHint;
            // Ready 且 0 个音色 = 拉取成功但没有符合筛选条件的音色；其余（未填 / 未拉取 / 拉取失败）都算未获取
            return dir.State == DoubaoDirectoryState.Ready ? DoubaoDefaultVoiceHintEmpty : DoubaoDefaultVoiceHintMissing;
        }
    }

    /// <summary>当前展开音色选择器的行；同一时间只有一个（手风琴，规范 v2.9 决策 3·A）。</summary>
    [ObservableProperty]
    private DefaultVoiceSlotVm? _expandedSlot;

    partial void OnExpandedSlotChanged(DefaultVoiceSlotVm? value) => OnPropertyChanged(nameof(HasExpandedSlot));

    /// <summary>有音色槽展开：缓存块暂时收起，改显示「缓存设置已暂时收起，完成选择后恢复」。</summary>
    public bool HasExpandedSlot => ExpandedSlot is not null;

    public string? NarratorVoiceId => DefaultSlots[0].VoiceId;

    public string? MaleVoiceId => DefaultSlots[1].VoiceId;

    public string? FemaleVoiceId => DefaultSlots[2].VoiceId;

    /// <summary>点一行：就地展开 / 收起音色选择器（与朗读页签同一个组件）。禁用行（豆包目录为空）不展开、不提示。</summary>
    [RelayCommand]
    private void ToggleDefaultVoicePicker(DefaultVoiceSlotVm? slot)
    {
        if (slot is null || !slot.IsEnabled) return;
        bool expand = !slot.IsExpanded;
        CloseAllPickers();
        slot.IsExpanded = expand;
        ExpandedSlot = expand ? slot : null;
        if (expand) OpenPicker(slot);
    }

    /// <summary>音频槽内的选择器为紧凑形态（原型 pickerHtml chips:false）：不渲染档位胶囊与说明行。</summary>
    private void OpenPicker(DefaultVoiceSlotVm slot)
        => slot.Picker.Open(
            slot.VoiceId,
            voiceId => _ = ApplyDefaultVoiceAsync(slot, voiceId),
            voiceId => _messenger.Send(new Messages.PreviewVoice(voiceId)),
            _settings.TierId,
            showTierChips: false);

    /// <summary>选中就写库并收起：默认音色没有「预览」一说，选完即为生效值。</summary>
    private async Task ApplyDefaultVoiceAsync(DefaultVoiceSlotVm slot, string voiceId)
    {
        await _settings.SetDefaultVoiceAsync(slot.Gender, voiceId);
        SyncSlot(slot, voiceId);
        CloseAllPickers();
        NotifyVoiceIds();
        _messenger.Send(new Messages.Toast($"{slot.Label}默认音色：{slot.VoiceName}"));
    }

    private void SyncSlot(DefaultVoiceSlotVm slot, string voiceId)
    {
        slot.VoiceId = voiceId;
        slot.VoiceName = _settings.VoiceLabel(voiceId);   // 跨档带「 · 档位短名」；空目录 / 无音色时为「未选择」
        slot.Picker.SetCurrent(voiceId);
    }

    private void CloseAllPickers()
    {
        foreach (var item in DefaultSlots)
        {
            item.IsExpanded = false;
            item.Picker.Close();
        }
        ExpandedSlot = null;
    }

    private void NotifyVoiceIds()
    {
        OnPropertyChanged(nameof(NarratorVoiceId));
        OnPropertyChanged(nameof(MaleVoiceId));
        OnPropertyChanged(nameof(FemaleVoiceId));
    }

    // ---- 缓存 ----

    [ObservableProperty] private string _cacheSizeText = "计算中…";

    partial void OnCacheSizeTextChanged(string value) => OnPropertyChanged(nameof(CacheSummaryText));

    /// <summary>缓存卡副行：已用容量 + 清空提示（原型 .cache-row span）。</summary>
    public string CacheSummaryText => $"已用 {CacheSizeText} · 清空后需重新合成";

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

    private void OnCatalogChanged(object? sender, EventArgs e)
    {
        // 平台切换或豆包目录（拉取中 / 成功 / 失败 / 清除）变化：刷新全部派生内容与三行默认音色
        SyncFromSettings();
    }

    private void OnProviderChanged(object? sender, EventArgs e)
    {
        // 换平台：两套目录、默认音色、目录状态都换了，已展开的选择器收起
        CloseAllPickers();
        SyncFromSettings();
    }

    private void SyncFromSettings()
    {
        _syncing = true;
        try
        {
            IsSystemMode = _settings.Mode == TtsReadMode.System;
            IsCloudMode = _settings.Mode == TtsReadMode.Cloud;
            IsTencentProvider = _settings.IsTencentProvider;
            IsDoubaoProvider = _settings.IsDoubaoProvider;
            SelectedPresetId = _settings.AiPresetId;
            foreach (var item in Presets) item.IsSelected = item.Id == SelectedPresetId;
            AiBaseUrl = _settings.AiBaseUrl;
            AiModel = _settings.AiModel;

            // 豆包目录为空或未获取时三行默认音色整体禁用（显示「未选择」）；恢复后重新可用
            bool slotsEnabled = !_settings.IsDoubaoProvider || _settings.Catalog.Voices.Count > 0;
            if (!slotsEnabled) CloseAllPickers();
            foreach (var slot in DefaultSlots) slot.IsEnabled = slotsEnabled;

            SyncSlot(DefaultSlots[0], _settings.NarratorVoiceId);
            SyncSlot(DefaultSlots[1], _settings.MaleVoiceId);
            SyncSlot(DefaultSlots[2], _settings.FemaleVoiceId);
            foreach (var slot in DefaultSlots) slot.Picker.OnCatalogChanged();
            SyncTiers();
        }
        finally
        {
            _syncing = false;
        }

        NotifyVoiceIds();

        TencentMaskText = _settings.TencentSecretIdMask ?? "未填写";
        AiKeyMaskText = _settings.AiApiKeyMask ?? "未填写";
        DoubaoApiKeyMaskText = _settings.DoubaoApiKeyMask ?? "未填写";
        VolcAccessKeyMaskText = _settings.VolcAccessKeyMask ?? "未填写";
        VolcSecretKeyMaskText = _settings.VolcSecretKeyMask ?? "未填写";
        OnPropertyChanged(nameof(ModeHint));
        OnPropertyChanged(nameof(ProviderName));
        OnPropertyChanged(nameof(ProviderHint));
        OnPropertyChanged(nameof(HasTencentSecret));
        OnPropertyChanged(nameof(HasAiService));
        OnPropertyChanged(nameof(HasDoubaoApiKey));
        OnPropertyChanged(nameof(HasVolcKeys));
        OnPropertyChanged(nameof(DefaultVoiceHint));
        NotifyDirectoryCard();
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

/// <summary>音色档位的一项（超自然 2.0 / 超自然 1.0 / 大模型 / 精品，或豆包唯一的 3.0 档）。</summary>
public partial class TierOptionVm(string id, string name, string shortName) : ObservableObject
{
    public string Id { get; } = id;

    public string Name { get; } = name;

    /// <summary>档位短名（分段控件上的标签，规范 v2.9：2.0 / 1.0 / 大模型 / 精品）。</summary>
    public string ShortName { get; } = shortName;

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
/// 与朗读页签的角色行是同一个组件。豆包目录为空 / 未获取时整行禁用。
/// </summary>
public partial class DefaultVoiceSlotVm : ObservableObject
{
    public DefaultVoiceSlotVm(string label, VoiceGender gender, VoiceCatalog catalog)
        : this(label, gender, () => catalog)
    {
    }

    public DefaultVoiceSlotVm(string label, VoiceGender gender, Func<VoiceCatalog> catalogProvider,
        IMessenger? messenger = null)
    {
        Label = label;
        Gender = gender;
        Picker = new VoicePickerViewModel(catalogProvider, messenger);
    }

    public string Label { get; }

    /// <summary>圆形头像里的字：取标签第一个字（旁 / 男 / 女），与朗读页签的角色行一致。</summary>
    public string Initial => Label.Length == 0 ? "？" : Label[..1];

    /// <summary>写回哪个默认音色；旁白是 <see cref="VoiceGender.Unspecified"/>。</summary>
    public VoiceGender Gender { get; }

    public VoicePickerViewModel Picker { get; }

    [ObservableProperty] private string? _voiceId;

    [ObservableProperty] private string _voiceName = string.Empty;

    partial void OnVoiceNameChanged(string value) => OnPropertyChanged(nameof(FootText));

    /// <summary>展开体底部的一行：已选 {音色名} · 点击任意一行即可切换（原型 .slot-foot）。</summary>
    public string FootText => $"已选 {VoiceName} · 点击任意一行即可切换";

    [ObservableProperty] private bool _isExpanded;

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(ChevronUp));

    /// <summary>槽头箭头：未展开为下箭头（ChevD 样式用 180° 旋转表达，见视图）。</summary>
    public bool ChevronUp => IsExpanded;

    /// <summary>是否可以展开选择器：腾讯云恒为 true，豆包目录为空 / 未获取时为 false。</summary>
    [ObservableProperty] private bool _isEnabled = true;
}
