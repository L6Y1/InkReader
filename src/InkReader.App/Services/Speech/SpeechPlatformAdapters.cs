using InkReader.Speech;
using InkReader.Speech.Doubao;
using InkReader.Speech.Tencent;

namespace InkReader.App.Services.Speech;

/// <summary>开始云端朗读前的平台校验结果：CanStart 为 false 时若 Error 非空则展示错误条，否则保留平台常驻提示条。</summary>
public readonly record struct CloudStartValidation(bool CanStart, SpeechException? Error);

/// <summary>未配置态配置清单条目（纯服务层数据，不含 WPF 绑定依赖）。</summary>
public sealed record SpeechChecklistEntry(
    string Title,
    string Subtitle,
    bool IsOk,
    bool IsWait = false,
    string WaitText = "",
    string ActionText = "");

/// <summary>
/// 语音平台适配器：将各平台的目录、默认音色、档位、凭据校验、清单生成、固定角色键与 provider 构造收口到一处。
/// 上层 <see cref="SpeechSettingsStore"/> 与视图模型不再散落平台布尔分支。
/// </summary>
internal interface ISpeechPlatformAdapter
{
    string ProviderId { get; }
    VoiceCatalog Catalog { get; }
    string TierId { get; }
    string NarratorVoiceId { get; }
    string MaleVoiceId { get; }
    string FemaleVoiceId { get; }
    bool IsCloudConfigured { get; }
    bool ShowCatalogMissingBanner { get; }
    bool IsReadyToRead { get; }
    CloudStartValidation ValidateCloudStart();
    string FormatReadySubtitle();
    IReadOnlyList<SpeechChecklistEntry> BuildChecklist();
    void Load(SettingsStore.Values values);
    void OnActivated();
    Task SetDefaultVoiceAsync(VoiceGender gender, string voiceId);
    Task<TierSwitchResult?> SetTierAsync(string tierId, Action notifyTierChanged);
    string FixedRolesStorageKey(long bookId);
    bool ValidateFixedRolesOnLoad { get; }
    bool SupportsLegacyRoleMigration { get; }
    string CoerceFixedRoleVoice(string voiceId);
    ITtsProvider CreateTtsProvider();
}

/// <summary>腾讯云四档静态目录平台适配器。</summary>
internal sealed class TencentSpeechPlatformAdapter : ISpeechPlatformAdapter
{
    private readonly SettingsStore _store;
    private readonly Func<(string? SecretId, string? SecretKey)> _getSecrets;
    private readonly VoiceCatalog _catalog = TencentVoiceCatalog.Create();

    private string _tierId;
    private string _narratorId;
    private string _maleId;
    private string _femaleId;

    public TencentSpeechPlatformAdapter(
        SettingsStore store,
        Func<(string? SecretId, string? SecretKey)> getSecrets)
    {
        _store = store;
        _getSecrets = getSecrets;
        _tierId = _catalog.DefaultTierId;
        _narratorId = _catalog.NarratorVoiceId;
        _maleId = _catalog.MaleVoiceId;
        _femaleId = _catalog.FemaleVoiceId;
    }

    public string ProviderId => TencentVoiceCatalog.ProviderId;
    public VoiceCatalog Catalog => _catalog;
    public string TierId => _tierId;
    public string NarratorVoiceId => _narratorId;
    public string MaleVoiceId => _maleId;
    public string FemaleVoiceId => _femaleId;

    private bool HasSecrets
    {
        get
        {
            var (secretId, secretKey) = _getSecrets();
            return !string.IsNullOrEmpty(secretId) && !string.IsNullOrEmpty(secretKey);
        }
    }

    public bool IsCloudConfigured => HasSecrets;
    public bool ShowCatalogMissingBanner => false;
    public bool IsReadyToRead => HasSecrets;

    public CloudStartValidation ValidateCloudStart()
        => HasSecrets
            ? new CloudStartValidation(true, null)
            : new CloudStartValidation(false, new SpeechException(
                SpeechErrorKind.NotConfigured,
                "AI 分角色朗读需要先填写腾讯云密钥，请到「设置 · 朗读」里填写。"));

    public string FormatReadySubtitle()
    {
        string tier = (_catalog.FindTier(_tierId)?.Name ?? string.Empty) + " · ";
        int count = _catalog.VoicesIn(_tierId).Count;
        return $"{tier}{count} 个音色可用 · 默认音色已设置";
    }

    public IReadOnlyList<SpeechChecklistEntry> BuildChecklist()
    {
        var (secretId, secretKey) = _getSecrets();
        bool ok = !string.IsNullOrEmpty(secretId) && !string.IsNullOrEmpty(secretKey);
        return
        [
            new SpeechChecklistEntry(
                "SecretId / SecretKey",
                ok ? JoinSecretMasks(secretId, secretKey) : "尚未填写",
                IsOk: ok,
                ActionText: ok ? string.Empty : "去填写"),
        ];
    }

    public void Load(SettingsStore.Values values)
    {
        // 历史配置没有档位键：按默认档（超自然 2.0）处理，旧默认音色与角色映射原样有效
        _tierId = _catalog.ResolveTierId(values.TtsTier);
        _narratorId = _catalog.Coerce(values.VoiceNarrator);
        _maleId = _catalog.Coerce(values.VoiceMale, VoiceGender.Male);
        _femaleId = _catalog.Coerce(values.VoiceFemale, VoiceGender.Female);
    }

    public void OnActivated() { }

    public Task SetDefaultVoiceAsync(VoiceGender gender, string voiceId)
    {
        string coerced = _catalog.Coerce(voiceId, gender);
        switch (gender)
        {
            case VoiceGender.Male:
                _maleId = coerced;
                return _store.SaveAsync(SettingsStore.KeyTtsVoiceMale, coerced);
            case VoiceGender.Female:
                _femaleId = coerced;
                return _store.SaveAsync(SettingsStore.KeyTtsVoiceFemale, coerced);
            default:
                _narratorId = coerced;
                return _store.SaveAsync(SettingsStore.KeyTtsVoiceNarrator, coerced);
        }
    }

    public async Task<TierSwitchResult?> SetTierAsync(string tierId, Action notifyTierChanged)
    {
        if (_catalog.FindTier(tierId) is not { } next) return null;
        VoiceTierInfo? old = _catalog.FindTier(_tierId);
        if (old is null || old.Id == next.Id) return new TierSwitchResult(next, [], false);

        var replaced = new List<string>();
        bool kept = false;

        if (_narratorId == old.NarratorVoiceId)
        {
            _narratorId = _catalog.Coerce(next.NarratorVoiceId, VoiceGender.Unspecified);
            await _store.SaveAsync(SettingsStore.KeyTtsVoiceNarrator, _narratorId);
            replaced.Add(_catalog.NameOf(_narratorId));
        }
        else kept = true;

        if (_maleId == old.MaleVoiceId)
        {
            _maleId = _catalog.Coerce(next.MaleVoiceId, VoiceGender.Male);
            await _store.SaveAsync(SettingsStore.KeyTtsVoiceMale, _maleId);
            replaced.Add(_catalog.NameOf(_maleId));
        }
        else kept = true;

        if (_femaleId == old.FemaleVoiceId)
        {
            _femaleId = _catalog.Coerce(next.FemaleVoiceId, VoiceGender.Female);
            await _store.SaveAsync(SettingsStore.KeyTtsVoiceFemale, _femaleId);
            replaced.Add(_catalog.NameOf(_femaleId));
        }
        else kept = true;

        _tierId = next.Id;
        await _store.SaveAsync(SettingsStore.KeyTtsTier, next.Id);
        notifyTierChanged();
        return new TierSwitchResult(next, replaced, kept);
    }

    public string FixedRolesStorageKey(long bookId) => SettingsStore.RoleFixedKey(bookId);
    public bool ValidateFixedRolesOnLoad => true;
    public bool SupportsLegacyRoleMigration => true;
    public string CoerceFixedRoleVoice(string voiceId) => _catalog.Coerce(voiceId);

    public ITtsProvider CreateTtsProvider()
    {
        var (secretId, secretKey) = _getSecrets();
        return new TencentTtsProvider(new TencentTtsOptions(secretId ?? string.Empty, secretKey ?? string.Empty));
    }

    /// <summary>两份密钥原文合成「已保存 · ****2d07 / ****9aB4」（只回显末 4 位）。</summary>
    private static string JoinSecretMasks(string? first, string? second)
    {
        static string Tail(string value) => value.Length <= 4 ? $"****{value}" : $"****{value[^4..]}";
        if (string.IsNullOrEmpty(first) || string.IsNullOrEmpty(second)) return "尚未填写";
        return $"已保存 · {Tail(first)} / {Tail(second)}";
    }
}

/// <summary>火山引擎 · 豆包 3.0 单档动态目录平台适配器。</summary>
internal sealed class DoubaoSpeechPlatformAdapter : ISpeechPlatformAdapter
{
    private readonly SettingsStore _store;
    private readonly DoubaoVoiceDirectory _directory;
    private readonly Func<string?> _getApiKey;
    private readonly Func<string?> _getApiKeyMask;
    private readonly Func<bool> _hasVolcKeys;
    private readonly Action<Task> _setPendingRefresh;

    private VoiceCatalog _catalog;
    private IReadOnlyList<VoiceInfo> _catalogVoices;
    private string _narratorSaved = string.Empty;
    private string _maleSaved = string.Empty;
    private string _femaleSaved = string.Empty;

    public DoubaoSpeechPlatformAdapter(
        SettingsStore store,
        DoubaoVoiceDirectory directory,
        Func<string?> getApiKey,
        Func<string?> getApiKeyMask,
        Func<bool> hasVolcKeys,
        Action<Task> setPendingRefresh)
    {
        _store = store;
        _directory = directory;
        _getApiKey = getApiKey;
        _getApiKeyMask = getApiKeyMask;
        _hasVolcKeys = hasVolcKeys;
        _setPendingRefresh = setPendingRefresh;
        _catalog = DoubaoVoiceCatalog.Create();
        _catalogVoices = _catalog.Voices;
    }

    public string ProviderId => DoubaoVoiceCatalog.ProviderId;
    public VoiceCatalog Catalog => _catalog;
    public string TierId => _catalog.DefaultTierId;
    public string NarratorVoiceId => Resolve(_narratorSaved, VoiceGender.Unspecified);
    public string MaleVoiceId => Resolve(_maleSaved, VoiceGender.Male);
    public string FemaleVoiceId => Resolve(_femaleSaved, VoiceGender.Female);

    private bool HasApiKey => !string.IsNullOrEmpty(_getApiKey());

    public bool IsCloudConfigured => HasApiKey;
    public bool ShowCatalogMissingBanner => _catalog.Voices.Count == 0;
    public bool IsReadyToRead => HasApiKey && _catalog.Voices.Count > 0;

    public CloudStartValidation ValidateCloudStart()
    {
        // 校验顺序：先 API Key，再音色目录（规范 v2.8 §3.13）
        if (!HasApiKey)
            return new CloudStartValidation(false, new SpeechException(
                SpeechErrorKind.NotConfigured,
                "AI 分角色朗读需要先填写火山引擎豆包 3.0 的 API Key，请到「设置 · 朗读」里填写。"));

        // 目录为空 / 未获取：不进入分析、不发任何请求，只保留常驻目录提示条，不新增第二条提示
        if (_catalog.Voices.Count == 0)
            return new CloudStartValidation(false, null);

        return new CloudStartValidation(true, null);
    }

    public string FormatReadySubtitle()
        => $"{_catalog.Voices.Count} 个音色可用 · 默认音色已设置";

    public IReadOnlyList<SpeechChecklistEntry> BuildChecklist()
    {
        bool hasKey = HasApiKey;
        return
        [
            new SpeechChecklistEntry(
                "API Key",
                hasKey ? _getApiKeyMask() ?? "已保存" : "尚未填写",
                IsOk: hasKey,
                ActionText: hasKey ? string.Empty : "去填写"),
            BuildDirectoryItem(hasKey),
        ];
    }

    private SpeechChecklistEntry BuildDirectoryItem(bool hasKey)
    {
        int count = _catalog.Voices.Count;
        switch (_directory.State)
        {
            case DoubaoDirectoryState.Loading:
                return _directory.HasCache
                    ? new SpeechChecklistEntry("音色目录", "正在更新音色列表…", IsOk: true)
                    : new SpeechChecklistEntry("音色目录", "正在获取音色列表…", IsOk: false, IsWait: true, WaitText: "获取中");
            case DoubaoDirectoryState.Ready:
                return count > 0
                    ? new SpeechChecklistEntry("音色目录", $"已获取 {count} 个音色", IsOk: true)
                    : new SpeechChecklistEntry("音色目录", "没有符合条件的音色", IsOk: false, ActionText: "重试");
            case DoubaoDirectoryState.Failed:
            {
                string reason = string.IsNullOrEmpty(_directory.FailureMessage) ? "请求失败，请稍后重试" : _directory.FailureMessage;
                return _directory.HasCache && count > 0
                    ? new SpeechChecklistEntry("音色目录", $"更新失败：{reason}（仍使用上次缓存）", IsOk: true, ActionText: "重试")
                    : new SpeechChecklistEntry("音色目录", $"获取失败：{reason}", IsOk: false, ActionText: "重试");
            }
            case DoubaoDirectoryState.Idle:
                return new SpeechChecklistEntry("音色目录", "已保存密钥，尚未获取音色列表", IsOk: false, ActionText: "去刷新");
            case DoubaoDirectoryState.Unconfigured:
            default:
                return new SpeechChecklistEntry(
                    "音色目录",
                    hasKey
                        ? "填写 AccessKey 与 SecretKey 并保存后自动获取"
                        : "保存 API Key 后自动获取",
                    IsOk: false,
                    IsWait: true,
                    WaitText: "待获取");
        }
    }

    public void Load(SettingsStore.Values values)
    {
        _narratorSaved = (values.DoubaoVoiceNarrator ?? string.Empty).Trim();
        _maleSaved = (values.DoubaoVoiceMale ?? string.Empty).Trim();
        _femaleSaved = (values.DoubaoVoiceFemale ?? string.Empty).Trim();
        _directory.Load(values.DoubaoVoicesCache, _hasVolcKeys());
        RebuildCatalog();
    }

    public void OnActivated()
    {
        if (!_hasVolcKeys() || !_directory.IsStale) return;
        _setPendingRefresh(_directory.EnsureFreshAsync());
    }

    public void RebuildCatalog()
    {
        IReadOnlyList<VoiceInfo> voices = _directory.Voices;
        if (ReferenceEquals(voices, _catalogVoices)) return;
        _catalog = DoubaoVoiceCatalog.Create(voices);
        _catalogVoices = voices;
    }

    public Task SetDefaultVoiceAsync(VoiceGender gender, string voiceId)
    {
        // 豆包目录为空或未获取时不写入（界面三行禁用，这里再兜一层）
        if (_catalog.Find(voiceId) is not { } voice) return Task.CompletedTask;
        switch (gender)
        {
            case VoiceGender.Male:
                _maleSaved = voice.Id;
                return _store.SaveAsync(SettingsStore.KeyDoubaoVoiceMale, voice.Id);
            case VoiceGender.Female:
                _femaleSaved = voice.Id;
                return _store.SaveAsync(SettingsStore.KeyDoubaoVoiceFemale, voice.Id);
            default:
                _narratorSaved = voice.Id;
                return _store.SaveAsync(SettingsStore.KeyDoubaoVoiceNarrator, voice.Id);
        }
    }

    public Task<TierSwitchResult?> SetTierAsync(string tierId, Action notifyTierChanged)
        => Task.FromResult<TierSwitchResult?>(null);

    public string FixedRolesStorageKey(long bookId) => SettingsStore.RoleFixedDoubaoKey(bookId);
    public bool ValidateFixedRolesOnLoad => false;
    public bool SupportsLegacyRoleMigration => false;
    public string CoerceFixedRoleVoice(string voiceId) => _catalog.Find(voiceId)?.Id ?? string.Empty;

    public ITtsProvider CreateTtsProvider()
        => new DoubaoSeedTtsProvider(new DoubaoSeedTtsOptions(_getApiKey() ?? string.Empty), catalog: _catalog);

    private string Resolve(string saved, VoiceGender gender)
        => string.IsNullOrEmpty(saved)
            ? _catalog.DefaultFor(gender)
            : _catalog.Coerce(saved, gender);
}
