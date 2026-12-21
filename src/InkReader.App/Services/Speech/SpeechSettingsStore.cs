using System.IO;
using InkReader.Speech;
using InkReader.Speech.Analysis;
using InkReader.Speech.Doubao;
using InkReader.Speech.Tencent;

namespace InkReader.App.Services.Speech;

/// <summary>朗读方式。缺省是系统朗读，升级后行为与之前一致。</summary>
public enum TtsReadMode
{
    System,
    Cloud,
}

/// <summary>AI 服务的预设。换供应商只需要换地址与模型名，请求格式不变。</summary>
public sealed record AiServicePreset(string Id, string Name, string BaseUrl, string Model);

public static class AiServicePresets
{
    public const string DefaultId = "hunyuan";

    public static IReadOnlyList<AiServicePreset> All { get; } =
    [
        new("hunyuan", "混元", "https://api.hunyuan.cloud.tencent.com/v1", "hunyuan-lite"),
        new("deepseek", "DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat"),
        new("kimi", "Kimi", "https://api.moonshot.cn/v1", "moonshot-v1-8k"),
        new("custom", "自定义", string.Empty, string.Empty),
    ];

    public static AiServicePreset Find(string? id)
        => All.FirstOrDefault(p => p.Id == id) ?? All[0];
}

/// <summary>
/// 朗读相关设置的读写门面：朗读方式、在线服务与密钥、语音平台、默认音色、每本书的固定角色表。
/// 密钥只以 DPAPI 密文落盘；明文仅在本对象里保留一份，用于签名与合成请求头。
///
/// 语音平台（规范 v2.8 §3.13）：
/// <list type="bullet">
/// <item>腾讯云：静态四档目录，沿用旧键（<c>tts.voice.*</c> / <c>tts.roles.fixed.{bookId}</c>）；</item>
/// <item>豆包 3.0：单档动态目录，由 <see cref="DoubaoDirectory"/> 拉取与缓存；默认音色与固定角色
/// 存在独立键（<c>tts.doubao.voice.*</c> / <c>tts.roles.fixed.doubao.{bookId}</c>），两平台互不覆盖。</item>
/// </list>
/// </summary>
public sealed class SpeechSettingsStore
{
    private readonly SettingsStore _store;
    private readonly Data.Services.LibraryService _library;
    private readonly SecretProtector _protector = new();
    private readonly Func<SpeechServices>? _servicesFactory;
    private readonly Dictionary<(string ProviderId, long BookId), List<FixedRoleVoice>> _fixedCache = [];

    private readonly VoiceCatalog _tencentCatalog = TencentVoiceCatalog.Create();
    private readonly DoubaoVoiceDirectory _directory;
    private VoiceCatalog _doubaoCatalog;
    private IReadOnlyList<VoiceInfo> _doubaoCatalogVoices;

    // 腾讯云分区（沿用旧键）
    private string _tencentNarratorId;
    private string _tencentMaleId;
    private string _tencentFemaleId;
    private string _tencentTierId;

    // 豆包分区：保存用户上次在豆包平台选定的音色 Id，显示时按当前豆包目录解析（目录为空时显示「未选择」）
    private string _doubaoNarratorSaved = string.Empty;
    private string _doubaoMaleSaved = string.Empty;
    private string _doubaoFemaleSaved = string.Empty;

    private string _providerId = TencentVoiceCatalog.ProviderId;

    public SpeechSettingsStore(
        SettingsStore store,
        Data.Services.LibraryService library,
        Func<SpeechServices>? servicesFactory = null,
        Func<CancellationToken, Task<IReadOnlyList<VoiceInfo>>>? doubaoFetch = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _store = store;
        _library = library;
        _servicesFactory = servicesFactory;
        _directory = new DoubaoVoiceDirectory(
            doubaoFetch ?? (ct => new VolcSpeakerClient(new VolcSpeakerOptions(
                VolcAccessKey ?? string.Empty, VolcSecretKey ?? string.Empty)).ListVoicesAsync(ct)),
            utcNow,
            json => _store.SaveAsync(SettingsStore.KeyDoubaoVoicesCache, json));
        _directory.Changed += OnDirectoryChanged;
        _doubaoCatalog = DoubaoVoiceCatalog.Create();
        _doubaoCatalogVoices = _doubaoCatalog.Voices;

        _tencentTierId = _tencentCatalog.DefaultTierId;
        _tencentNarratorId = _tencentCatalog.NarratorVoiceId;
        _tencentMaleId = _tencentCatalog.MaleVoiceId;
        _tencentFemaleId = _tencentCatalog.FemaleVoiceId;
    }

    /// <summary>当前平台的音色目录：腾讯云是静态四档目录，豆包是按运行时拉取结果构造的单档目录。</summary>
    public VoiceCatalog Catalog => IsDoubaoProvider ? _doubaoCatalog : _tencentCatalog;

    /// <summary>豆包目录状态机（缓存、拉取状态、失败原因）；设置页的目录状态卡与朗读页的提示条读它。</summary>
    public DoubaoVoiceDirectory DoubaoDirectory => _directory;

    public TtsReadMode Mode { get; private set; } = TtsReadMode.System;

    /// <summary>朗读方式被改掉。阅读页据此切换顶栏按钮的行为。</summary>
    public event EventHandler? ModeChanged;

    public string ProviderId => _providerId;

    public bool IsDoubaoProvider => string.Equals(_providerId, DoubaoVoiceCatalog.ProviderId, StringComparison.Ordinal);

    public bool IsTencentProvider => !IsDoubaoProvider;

    /// <summary>
    /// 当前平台的目录（或豆包目录状态）发生变化：切换平台、豆包拉取开始 / 成功 / 失败、凭据保存后触发。
    /// 设置页、音色选择器、朗读页据此刷新。
    /// </summary>
    public event EventHandler? CatalogChanged;

    /// <summary>语音平台本身切换了（腾讯云 ↔ 豆包）。</summary>
    public event EventHandler? ProviderChanged;

    public string AiPresetId { get; private set; } = AiServicePresets.DefaultId;

    public string AiBaseUrl { get; private set; } = AiServicePresets.Find(AiServicePresets.DefaultId).BaseUrl;

    public string AiModel { get; private set; } = AiServicePresets.Find(AiServicePresets.DefaultId).Model;

    /// <summary>当前平台的旁白默认音色；豆包目录为空时为空串（界面显示「未选择」）。</summary>
    public string NarratorVoiceId => IsDoubaoProvider
        ? ResolveDoubao(_doubaoNarratorSaved, VoiceGender.Unspecified)
        : _tencentNarratorId;

    public string MaleVoiceId => IsDoubaoProvider
        ? ResolveDoubao(_doubaoMaleSaved, VoiceGender.Male)
        : _tencentMaleId;

    public string FemaleVoiceId => IsDoubaoProvider
        ? ResolveDoubao(_doubaoFemaleSaved, VoiceGender.Female)
        : _tencentFemaleId;

    /// <summary>当前音色档位：腾讯云为所选档（默认超自然 2.0）；豆包固定为唯一一档「3.0」。</summary>
    public string TierId => IsDoubaoProvider ? _doubaoCatalog.DefaultTierId : _tencentTierId;

    public VoiceTierInfo? Tier => Catalog.FindTier(TierId);

    /// <summary>档位被切走（设置页切换后触发，仅腾讯云）。阅读页据此刷新角色行与卡片上的跨档后缀。</summary>
    public event EventHandler? TierChanged;

    /// <summary>界面显示的音色名：腾讯云多档跨档时带「 · 档位短名」，同档 / 单档 / 目录为空时按目录规则返回。</summary>
    public string VoiceLabel(string? voiceId) => Catalog.NameWithTier(voiceId, TierId);

    /// <summary>DPAPI 密文的原文（只在内存里）。</summary>
    public string? TencentSecretId { get; private set; }

    public string? TencentSecretKey { get; private set; }

    public string? AiApiKey { get; private set; }

    public string? DoubaoApiKey { get; private set; }

    public string? VolcAccessKey { get; private set; }

    public string? VolcSecretKey { get; private set; }

    public bool HasTencentSecret
        => !string.IsNullOrEmpty(TencentSecretId) && !string.IsNullOrEmpty(TencentSecretKey);

    public bool HasAiService
        => !string.IsNullOrEmpty(AiApiKey)
           && !string.IsNullOrWhiteSpace(AiBaseUrl)
           && !string.IsNullOrWhiteSpace(AiModel);

    /// <summary>豆包合成所需的 API Key 是否已填写。</summary>
    public bool HasDoubaoApiKey => !string.IsNullOrEmpty(DoubaoApiKey);

    /// <summary>火山引擎 AccessKey 与 SecretKey 是否成对填写（拉取音色目录所需）。</summary>
    public bool HasVolcKeys => !string.IsNullOrEmpty(VolcAccessKey) && !string.IsNullOrEmpty(VolcSecretKey);

    /// <summary>云端朗读能不能开始：当前平台的合成密钥齐全才算配置好（AI 服务缺了只影响分角色；豆包目录另行校验）。</summary>
    public bool IsCloudConfigured => IsDoubaoProvider ? HasDoubaoApiKey : HasTencentSecret;

    public string? TencentSecretIdMask => MaskPlain(TencentSecretId);

    public string? AiApiKeyMask => MaskPlain(AiApiKey);

    public string? DoubaoApiKeyMask => MaskPlain(DoubaoApiKey);

    public string? VolcAccessKeyMask => MaskPlain(VolcAccessKey);

    public string? VolcSecretKeyMask => MaskPlain(VolcSecretKey);

    /// <summary>最近一次自动 / 手动目录刷新任务（供测试与探针等待；界面不需要等待它）。</summary>
    public Task? PendingDoubaoRefresh { get; private set; }

    /// <summary>界面上的掩码文字：<c>已保存 · ****8f21</c>。</summary>
    private static string? MaskPlain(string? plain)
        => string.IsNullOrEmpty(plain) ? null : $"已保存 · ****{(plain.Length <= 4 ? plain : plain[^4..])}";

    /// <summary>平台 Id 只认识两个值；缺失 / 未知值一律落回腾讯云。</summary>
    public static string NormalizeProviderId(string? providerId)
        => string.Equals(providerId?.Trim(), DoubaoVoiceCatalog.ProviderId, StringComparison.OrdinalIgnoreCase)
            ? DoubaoVoiceCatalog.ProviderId
            : TencentVoiceCatalog.ProviderId;

    public void Load(SettingsStore.Values values)
    {
        // 启动时设置读入晚于阅读页 / 设置面板的创建：读入后要对比前后值补发事件，
        // 否则依赖事件的视图模型（如朗读页签的「朗读方式」状态行）会停在缺省值。
        TtsReadMode oldMode = Mode;
        string oldProvider = _providerId;
        string oldTier = TierId;
        IReadOnlyList<VoiceInfo> oldVoices = Catalog.Voices;

        Mode = string.Equals(values.TtsMode, "cloud", StringComparison.OrdinalIgnoreCase)
            ? TtsReadMode.Cloud
            : TtsReadMode.System;
        _providerId = NormalizeProviderId(values.TtsProvider);

        AiPresetId = AiServicePresets.Find(values.AiPreset).Id;
        AiBaseUrl = values.AiBaseUrl ?? AiServicePresets.Find(AiPresetId).BaseUrl;
        AiModel = values.AiModel ?? AiServicePresets.Find(AiPresetId).Model;

        TencentSecretId = _protector.Unprotect(values.SecretTencentId);
        TencentSecretKey = _protector.Unprotect(values.SecretTencentKey);
        AiApiKey = _protector.Unprotect(values.SecretAiKey);
        DoubaoApiKey = _protector.Unprotect(values.SecretDoubaoApiKey);
        VolcAccessKey = _protector.Unprotect(values.SecretVolcAccessKey);
        VolcSecretKey = _protector.Unprotect(values.SecretVolcSecretKey);

        // 历史配置没有档位键：按默认档（超自然 2.0）处理，旧默认音色与角色映射原样有效
        _tencentTierId = _tencentCatalog.ResolveTierId(values.TtsTier);
        _tencentNarratorId = _tencentCatalog.Coerce(values.VoiceNarrator);
        _tencentMaleId = _tencentCatalog.Coerce(values.VoiceMale, VoiceGender.Male);
        _tencentFemaleId = _tencentCatalog.Coerce(values.VoiceFemale, VoiceGender.Female);

        _doubaoNarratorSaved = (values.DoubaoVoiceNarrator ?? string.Empty).Trim();
        _doubaoMaleSaved = (values.DoubaoVoiceMale ?? string.Empty).Trim();
        _doubaoFemaleSaved = (values.DoubaoVoiceFemale ?? string.Empty).Trim();

        _directory.Load(values.DoubaoVoicesCache, HasVolcKeys);
        RebuildDoubaoCatalog();

        bool providerChanged = !string.Equals(_providerId, oldProvider, StringComparison.Ordinal);
        bool catalogChanged = providerChanged || !oldVoices.SequenceEqual(Catalog.Voices);
        bool tierChanged = !string.Equals(TierId, oldTier, StringComparison.Ordinal);
        if (Mode != oldMode) ModeChanged?.Invoke(this, EventArgs.Empty);
        if (catalogChanged) CatalogChanged?.Invoke(this, EventArgs.Empty);
        if (providerChanged) ProviderChanged?.Invoke(this, EventArgs.Empty);
        if (tierChanged) TierChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SetModeAsync(TtsReadMode mode)
    {
        bool changed = Mode != mode;
        Mode = mode;
        await _store.SaveAsync(SettingsStore.KeyTtsMode, mode == TtsReadMode.Cloud ? "cloud" : "system");
        if (changed) ModeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 切换语音平台（腾讯云 / 豆包 3.0）：即时生效并写库。不打断、不删除另一平台的任何配置。
    /// 切到豆包且已存有 AccessKey / SecretKey 时，若目录缓存缺失或超过 24 小时，立即在后台自动拉取。
    /// </summary>
    public async Task SetProviderAsync(string providerId)
    {
        string normalized = NormalizeProviderId(providerId);
        bool changed = !string.Equals(_providerId, normalized, StringComparison.Ordinal);
        _providerId = normalized;
        await _store.SaveAsync(SettingsStore.KeyTtsProvider, normalized);
        if (!changed) return;

        CatalogChanged?.Invoke(this, EventArgs.Empty);
        ProviderChanged?.Invoke(this, EventArgs.Empty);
        if (IsDoubaoProvider) RequestDoubaoAutoRefresh();
    }

    public Task SetPresetAsync(AiServicePreset preset)
    {
        AiPresetId = preset.Id;
        if (preset.Id != "custom")
        {
            AiBaseUrl = preset.BaseUrl;
            AiModel = preset.Model;
        }
        return SaveAiAsync();
    }

    public Task SetAiAsync(string baseUrl, string model, string? apiKey)
    {
        AiBaseUrl = baseUrl.Trim();
        AiModel = model.Trim();
        if (!string.IsNullOrEmpty(apiKey)) AiApiKey = apiKey;
        return SaveAiAsync();
    }

    public Task SetTencentSecretAsync(string? secretId, string? secretKey)
    {
        if (!string.IsNullOrEmpty(secretId)) TencentSecretId = secretId.Trim();
        if (!string.IsNullOrEmpty(secretKey)) TencentSecretKey = secretKey.Trim();
        return SaveSecretsAsync();
    }

    /// <summary>
    /// 保存豆包平台凭据：只更新非空项；API Key 用于合成，AccessKey / SecretKey 用于拉取目录。
    /// 成对保存（或更新）AccessKey / SecretKey 后立即在后台强制刷新目录（结果见 <see cref="PendingDoubaoRefresh"/>）。
    /// </summary>
    public async Task SetDoubaoSecretAsync(string? apiKey, string? accessKey, string? secretKey)
    {
        bool keysSupplied = false;
        if (!string.IsNullOrEmpty(apiKey)) DoubaoApiKey = apiKey.Trim();
        if (!string.IsNullOrEmpty(accessKey))
        {
            VolcAccessKey = accessKey.Trim();
            keysSupplied = true;
        }
        if (!string.IsNullOrEmpty(secretKey))
        {
            VolcSecretKey = secretKey.Trim();
            keysSupplied = true;
        }

        await SaveSecretsAsync();
        _directory.SetConfigured(HasVolcKeys);
        if (keysSupplied && HasVolcKeys)
            PendingDoubaoRefresh = _directory.RefreshAsync();
    }

    /// <summary>
    /// 打开设置 · 朗读 / 切到豆包平台时的自动检查：只有凭据齐全、且没有缓存或缓存超过 24 小时才拉取。
    /// 已有旧缓存时先按旧缓存可用，拉取期间状态卡显示「正在更新」。
    /// </summary>
    public Task EnsureDoubaoCatalogFreshAsync()
    {
        if (!IsDoubaoProvider || !HasVolcKeys) return Task.CompletedTask;
        if (!_directory.IsStale) return Task.CompletedTask;
        Task task = _directory.EnsureFreshAsync();
        PendingDoubaoRefresh = task;
        return task;
    }

    /// <summary>手动刷新 / 重试：无论缓存是否过期都强制重拉；未填 AccessKey / SecretKey 时不发请求。</summary>
    public Task<bool> RefreshDoubaoCatalogAsync()
    {
        if (!HasVolcKeys)
        {
            _directory.SetConfigured(false);
            return Task.FromResult(false);
        }
        Task<bool> task = _directory.RefreshAsync();
        PendingDoubaoRefresh = task;
        return task;
    }

    public Task SetDefaultVoiceAsync(VoiceGender gender, string voiceId)
    {
        if (IsDoubaoProvider)
        {
            // 豆包目录为空或未获取时不写入（界面三行禁用，这里再兜一层）
            if (_doubaoCatalog.Find(voiceId) is not { } voice) return Task.CompletedTask;
            switch (gender)
            {
                case VoiceGender.Male:
                    _doubaoMaleSaved = voice.Id;
                    return _store.SaveAsync(SettingsStore.KeyDoubaoVoiceMale, voice.Id);
                case VoiceGender.Female:
                    _doubaoFemaleSaved = voice.Id;
                    return _store.SaveAsync(SettingsStore.KeyDoubaoVoiceFemale, voice.Id);
                default:
                    _doubaoNarratorSaved = voice.Id;
                    return _store.SaveAsync(SettingsStore.KeyDoubaoVoiceNarrator, voice.Id);
            }
        }

        string coerced = _tencentCatalog.Coerce(voiceId, gender);
        switch (gender)
        {
            case VoiceGender.Male:
                _tencentMaleId = coerced;
                return _store.SaveAsync(SettingsStore.KeyTtsVoiceMale, coerced);
            case VoiceGender.Female:
                _tencentFemaleId = coerced;
                return _store.SaveAsync(SettingsStore.KeyTtsVoiceFemale, coerced);
            default:
                _tencentNarratorId = coerced;
                return _store.SaveAsync(SettingsStore.KeyTtsVoiceNarrator, coerced);
        }
    }

    /// <summary>
    /// 切换音色档位（规范 v2.6 §3.11 A，仅腾讯云；豆包只有一档，返回 null）：
    /// - 只把**仍停在旧档预设上**的默认音色换成新档预设；已经手动改过的保留（哪怕它正好是新档音色）；
    /// - 按性别套用的角色映射、书里已单独选过的角色都不动（映射里存的是音色 Id，跨档也有效）；
    /// - 不打断正在进行的朗读——音频缓存键本来就含 voiceId，切档不重新分析、不清缓存。
    /// 返回这一跳实际换了哪些默认音色、有没有保留项，供界面拼 toast。
    /// </summary>
    public async Task<TierSwitchResult?> SetTierAsync(string tierId)
    {
        if (IsDoubaoProvider) return null;
        if (_tencentCatalog.FindTier(tierId) is not { } next) return null;
        VoiceTierInfo? old = _tencentCatalog.FindTier(_tencentTierId);
        if (old is null || old.Id == next.Id) return new TierSwitchResult(next, [], false);

        var replaced = new List<string>();
        bool kept = false;

        if (_tencentNarratorId == old.NarratorVoiceId)
        {
            _tencentNarratorId = _tencentCatalog.Coerce(next.NarratorVoiceId, VoiceGender.Unspecified);
            await _store.SaveAsync(SettingsStore.KeyTtsVoiceNarrator, _tencentNarratorId);
            replaced.Add(_tencentCatalog.NameOf(_tencentNarratorId));
        }
        else kept = true;

        if (_tencentMaleId == old.MaleVoiceId)
        {
            _tencentMaleId = _tencentCatalog.Coerce(next.MaleVoiceId, VoiceGender.Male);
            await _store.SaveAsync(SettingsStore.KeyTtsVoiceMale, _tencentMaleId);
            replaced.Add(_tencentCatalog.NameOf(_tencentMaleId));
        }
        else kept = true;

        if (_tencentFemaleId == old.FemaleVoiceId)
        {
            _tencentFemaleId = _tencentCatalog.Coerce(next.FemaleVoiceId, VoiceGender.Female);
            await _store.SaveAsync(SettingsStore.KeyTtsVoiceFemale, _tencentFemaleId);
            replaced.Add(_tencentCatalog.NameOf(_tencentFemaleId));
        }
        else kept = true;

        _tencentTierId = next.Id;
        await _store.SaveAsync(SettingsStore.KeyTtsTier, next.Id);
        TierChanged?.Invoke(this, EventArgs.Empty);
        return new TierSwitchResult(next, replaced, kept);
    }

    // ---- 每本书的固定角色表（按平台分区） ----

    /// <summary>
    /// 一本书里用户显式保存的固定角色（角色名已归一化，音色 Id 已校验），按加入顺序排列。
    /// 只有「设为固定」与「给固定角色改音色」写入，「删除固定角色」移除；临时角色只在章节内存里，不落库。
    /// 切到豆包时只返回豆包平台的固定角色；豆包平台的键不做旧数据迁移，也不因目录尚未加载而丢弃已保存项。
    /// </summary>
    public async Task<IReadOnlyList<FixedRoleVoice>> GetFixedRolesAsync(long bookId, CancellationToken ct = default)
    {
        string platform = _providerId;
        bool isDoubao = IsDoubaoProvider;
        var cacheKey = (platform, bookId);
        if (_fixedCache.TryGetValue(cacheKey, out var cached)) return cached;

        if (isDoubao)
        {
            string[]? rows = await _library.GetSettingAsync<string[]>(SettingsStore.RoleFixedDoubaoKey(bookId), ct);
            List<FixedRoleVoice> doubaoList = rows is null
                ? new List<FixedRoleVoice>()
                : ParseFixedRoles(rows, validate: false);
            _fixedCache[cacheKey] = doubaoList;
            return doubaoList;
        }

        string[]? tencentRows = await _library.GetSettingAsync<string[]>(SettingsStore.RoleFixedKey(bookId), ct);
        List<FixedRoleVoice> list;
        if (tencentRows is null)
        {
            // 固定表键不存在 = 旧版本数据：只把旧映射里手动选过音色的角色迁成固定角色，
            // 纯自动分配留下的映射不再永久锁定；迁移完写回空表 / 迁移结果作为一次性标记。
            list = await MigrateLegacyRolesAsync(bookId, ct);
            await SaveFixedRolesAsync(platform, bookId, list, ct);
        }
        else
        {
            list = ParseFixedRoles(tencentRows, validate: true);
            _fixedCache[cacheKey] = list;
        }
        return list;
    }

    /// <summary>该角色在本书固定表里吗（角色名按分配器口径归一化）。</summary>
    public async Task<bool> IsFixedRoleAsync(long bookId, string role, CancellationToken ct = default)
    {
        string name = SpeechScriptBuilder.Normalize(role);
        if (name.Length == 0) return false;
        return (await GetFixedRolesAsync(bookId, ct)).Any(r => r.Speaker == name);
    }

    /// <summary>设为固定 / 给固定角色改音色：新增时追加到固定表末尾，已存在时只更新音色、保持位置。</summary>
    public async Task SetFixedRoleVoiceAsync(long bookId, string role, string voiceId, CancellationToken ct = default)
    {
        string name = SpeechScriptBuilder.Normalize(role);
        if (name.Length == 0 || name == SpeechScript.NarratorSpeaker) return;

        string platform = _providerId;
        bool isDoubao = IsDoubaoProvider;
        string coerced;
        if (isDoubao)
        {
            coerced = _doubaoCatalog.Find(voiceId)?.Id ?? string.Empty;
            if (coerced.Length == 0) return;   // 目录为空 / 音色不在当前目录：不写入
        }
        else
        {
            coerced = _tencentCatalog.Coerce(voiceId);
        }

        var list = new List<FixedRoleVoice>(await GetFixedRolesAsync(bookId, ct));
        int index = list.FindIndex(r => r.Speaker == name);
        if (index >= 0)
            list[index] = new FixedRoleVoice(name, coerced);
        else
            list.Add(new FixedRoleVoice(name, coerced));
        await SaveFixedRolesAsync(platform, bookId, list, ct);
    }

    /// <summary>删除固定角色及其保存音色。返回是否真的移除了。</summary>
    public async Task<bool> RemoveFixedRoleAsync(long bookId, string role, CancellationToken ct = default)
    {
        string name = SpeechScriptBuilder.Normalize(role);
        if (name.Length == 0) return false;

        string platform = _providerId;
        var list = new List<FixedRoleVoice>(await GetFixedRolesAsync(bookId, ct));
        if (list.RemoveAll(r => r.Speaker == name) == 0) return false;
        await SaveFixedRolesAsync(platform, bookId, list, ct);
        return true;
    }

    /// <summary>
    /// 交给分配器 / 预取快照的显式映射：固定角色原样保留（含跨档音色），再补上旁白的默认音色。
    /// 临时角色不在这里，由 <see cref="InkReader.Speech.RoleVoiceAssigner"/> 按当前档位、性别与年龄分配。
    /// </summary>
    public async Task<Dictionary<string, string>> GetEffectiveRoleVoicesAsync(long bookId, CancellationToken ct = default)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var role in await GetFixedRolesAsync(bookId, ct))
            map[role.Speaker] = role.VoiceId;
        map[SpeechScript.NarratorSpeaker] = NarratorVoiceId;
        return map;
    }

    private List<FixedRoleVoice> ParseFixedRoles(IEnumerable<string> rows, bool validate)
    {
        var list = new List<FixedRoleVoice>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string row in rows)
        {
            int split = row.IndexOf('=');
            if (split <= 0 || split == row.Length - 1) continue;
            string name = SpeechScriptBuilder.Normalize(row[..split]);
            string voiceId = row[(split + 1)..].Trim();
            if (name.Length == 0 || name == SpeechScript.NarratorSpeaker) continue;
            if (validate && _tencentCatalog.Find(voiceId) is null) continue;
            if (!seen.Add(name)) continue;
            list.Add(new FixedRoleVoice(name, voiceId));
        }
        return list;
    }

    private async Task<List<FixedRoleVoice>> MigrateLegacyRolesAsync(long bookId, CancellationToken ct)
    {
        string[] legacyRows = await _library.GetSettingAsync<string[]>(SettingsStore.RoleVoicesKey(bookId), ct) ?? [];
        string[] manualRows = await _library.GetSettingAsync<string[]>(SettingsStore.RoleManualKey(bookId), ct) ?? [];
        var manual = new HashSet<string>(
            manualRows.Select(SpeechScriptBuilder.Normalize).Where(n => n.Length > 0),
            StringComparer.Ordinal);
        var migrated = new List<FixedRoleVoice>();
        if (manual.Count == 0) return migrated;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string row in legacyRows)
        {
            int split = row.IndexOf('=');
            if (split <= 0 || split == row.Length - 1) continue;
            string name = SpeechScriptBuilder.Normalize(row[..split]);
            string voiceId = row[(split + 1)..].Trim();
            if (name.Length == 0 || name == SpeechScript.NarratorSpeaker) continue;
            if (!manual.Contains(name) || !seen.Add(name)) continue;
            if (_tencentCatalog.Find(voiceId) is null) continue;
            migrated.Add(new FixedRoleVoice(name, voiceId));
        }
        return migrated;
    }

    private async Task SaveFixedRolesAsync(string platform, long bookId, List<FixedRoleVoice> list, CancellationToken ct)
    {
        _fixedCache[(platform, bookId)] = list;
        bool isDoubao = string.Equals(platform, DoubaoVoiceCatalog.ProviderId, StringComparison.Ordinal);
        string key = isDoubao
            ? SettingsStore.RoleFixedDoubaoKey(bookId)
            : SettingsStore.RoleFixedKey(bookId);
        await _library.SaveSettingAsync(
            key,
            list.Select(r => $"{r.Speaker}={r.VoiceId}").ToArray(),
            ct);
    }

    // ---- 豆包目录与默认音色 ----

    private void OnDirectoryChanged(object? sender, EventArgs e)
    {
        RebuildDoubaoCatalog();
        if (IsDoubaoProvider) CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RebuildDoubaoCatalog()
    {
        IReadOnlyList<VoiceInfo> voices = _directory.Voices;
        if (ReferenceEquals(voices, _doubaoCatalogVoices)) return;
        _doubaoCatalog = DoubaoVoiceCatalog.Create(voices);
        _doubaoCatalogVoices = voices;
    }

    private string ResolveDoubao(string saved, VoiceGender gender)
        => string.IsNullOrEmpty(saved)
            ? _doubaoCatalog.DefaultFor(gender)
            : _doubaoCatalog.Coerce(saved, gender);

    private void RequestDoubaoAutoRefresh()
    {
        if (!HasVolcKeys) return;
        if (!_directory.IsStale) return;
        PendingDoubaoRefresh = _directory.EnsureFreshAsync();
    }

    // ---- 平台实例 ----

    /// <summary>按当前设置创建一套朗读服务：当前平台是豆包时创建豆包 provider（带当前目录），否则是腾讯云。</summary>
    public SpeechServices CreateServices()
    {
        if (_servicesFactory is not null) return _servicesFactory();

        ITtsProvider tts = IsDoubaoProvider
            ? new DoubaoSeedTtsProvider(
                new DoubaoSeedTtsOptions(DoubaoApiKey ?? string.Empty),
                catalog: _doubaoCatalog)
            : new TencentTtsProvider(new TencentTtsOptions(
                TencentSecretId ?? string.Empty,
                TencentSecretKey ?? string.Empty));

        ITextAnalysisProvider? analysis = HasAiService
            ? new OpenAiCompatibleAnalysisProvider(new OpenAiCompatibleOptions(AiBaseUrl, AiApiKey!, AiModel))
            : null;

        return new SpeechServices(tts, analysis, new FileSpeechCache(SpeechPaths.CacheRoot));
    }

    private async Task SaveAiAsync()
    {
        await _store.SaveAsync(SettingsStore.KeyAiPreset, AiPresetId);
        await _store.SaveAsync(SettingsStore.KeyAiBaseUrl, AiBaseUrl);
        await _store.SaveAsync(SettingsStore.KeyAiModel, AiModel);
        await SaveSecretsAsync();
    }

    private async Task SaveSecretsAsync()
    {
        await _store.SaveAsync(SettingsStore.KeySecretTencentId, _protector.Protect(TencentSecretId) ?? string.Empty);
        await _store.SaveAsync(SettingsStore.KeySecretTencentKey, _protector.Protect(TencentSecretKey) ?? string.Empty);
        await _store.SaveAsync(SettingsStore.KeySecretAiKey, _protector.Protect(AiApiKey) ?? string.Empty);
        await _store.SaveAsync(SettingsStore.KeySecretDoubaoApiKey, _protector.Protect(DoubaoApiKey) ?? string.Empty);
        await _store.SaveAsync(SettingsStore.KeySecretVolcAccessKey, _protector.Protect(VolcAccessKey) ?? string.Empty);
        await _store.SaveAsync(SettingsStore.KeySecretVolcSecretKey, _protector.Protect(VolcSecretKey) ?? string.Empty);
        // 凭据保存后「是否已配置」会变：朗读页签的未配置清单 / 就绪态与设置页的掩码据此刷新
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>切换档位的结果：换成哪个档、哪些默认音色被换成新档预设、是否保留了手动改过的项。</summary>
public sealed record TierSwitchResult(VoiceTierInfo Tier, IReadOnlyList<string> ReplacedNames, bool KeptManual)
{
    /// <summary>切档 toast 的文案（规范 v2.6 §3.11 A）。</summary>
    public string ToastText => KeptManual
        ? $"音色档位：{Tier.Name} · 已手动改过的默认音色保留"
        : $"音色档位：{Tier.Name} · 默认音色换成 {string.Join(" / ", ReplacedNames)}";
}

/// <summary>朗读相关文件的位置。探针运行时跟着探针目录走，不碰正式缓存。</summary>
public static class SpeechPaths
{
    public static string CacheRoot
    {
        get
        {
#if DEBUG
            if (Environment.GetEnvironmentVariable("INKREADER_PROBE") is { Length: > 0 } probeDir)
                return Path.Combine(probeDir, "speech-cache");
#endif
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "InkReader", "speech-cache");
        }
    }
}

/// <summary>一本书的固定角色：归一化后的角色名与保存的音色 Id。</summary>
public sealed record FixedRoleVoice(string Speaker, string VoiceId);
