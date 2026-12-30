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
/// 全部持久化读写统一经 <see cref="SettingsStore"/> 完成，不直接依赖数据层。
/// 各语音平台的目录、默认音色、档位、凭据校验、清单与固定角色分区规则收敛在
/// <see cref="ISpeechPlatformAdapter"/> 实现内；运行期 provider 通过 <see cref="SpeechProviderRegistry"/> 解析。
/// </summary>
public sealed class SpeechSettingsStore
{
    private readonly SettingsStore _store;
    private readonly SecretProtector _protector = new();
    private readonly Func<SpeechServices>? _servicesFactory;
    private readonly Dictionary<(string ProviderId, long BookId), List<FixedRoleVoice>> _fixedCache = [];
    private readonly Dictionary<string, ISpeechPlatformAdapter> _platforms = new(StringComparer.Ordinal);

    private readonly DoubaoVoiceDirectory _directory;
    private readonly TencentSpeechPlatformAdapter _tencent;
    private readonly DoubaoSpeechPlatformAdapter _doubao;

    private string _providerId = TencentVoiceCatalog.ProviderId;

    public SpeechSettingsStore(
        SettingsStore store,
        Func<SpeechServices>? servicesFactory = null,
        Func<CancellationToken, Task<IReadOnlyList<VoiceInfo>>>? doubaoFetch = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _store = store;
        _servicesFactory = servicesFactory;
        _directory = new DoubaoVoiceDirectory(
            doubaoFetch ?? (ct => new VolcSpeakerClient(new VolcSpeakerOptions(
                VolcAccessKey ?? string.Empty, VolcSecretKey ?? string.Empty)).ListVoicesAsync(ct)),
            utcNow,
            json => _store.SaveAsync(SettingsStore.KeyDoubaoVoicesCache, json));
        _directory.Changed += OnDirectoryChanged;

        _tencent = new TencentSpeechPlatformAdapter(_store, () => (TencentSecretId, TencentSecretKey));
        _doubao = new DoubaoSpeechPlatformAdapter(
            _store,
            _directory,
            () => DoubaoApiKey,
            () => DoubaoApiKeyMask,
            () => HasVolcKeys,
            task => PendingDoubaoRefresh = task);

        _platforms[_tencent.ProviderId] = _tencent;
        _platforms[_doubao.ProviderId] = _doubao;
    }

    private ISpeechPlatformAdapter CurrentPlatform
        => _platforms.TryGetValue(_providerId, out var adapter) ? adapter : _tencent;

    /// <summary>当前平台的音色目录：腾讯云是静态四档目录，豆包是按运行时拉取结果构造的单档目录。</summary>
    public VoiceCatalog Catalog => CurrentPlatform.Catalog;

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
    public string NarratorVoiceId => CurrentPlatform.NarratorVoiceId;

    public string MaleVoiceId => CurrentPlatform.MaleVoiceId;

    public string FemaleVoiceId => CurrentPlatform.FemaleVoiceId;

    /// <summary>当前音色档位：腾讯云为所选档（默认超自然 2.0）；豆包固定为唯一一档「3.0」。</summary>
    public string TierId => CurrentPlatform.TierId;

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
    public bool IsCloudConfigured => CurrentPlatform.IsCloudConfigured;

    /// <summary>当前平台是否需要显示常驻音色目录缺失提示条。</summary>
    public bool ShowCatalogMissingBanner => CurrentPlatform.ShowCatalogMissingBanner;

    /// <summary>当前平台是否已具备开始 AI 分角色朗读的全部条件。</summary>
    public bool IsReadyToRead => CurrentPlatform.IsReadyToRead;

    /// <summary>校验当前平台是否允许启动云端朗读。</summary>
    public CloudStartValidation ValidateCloudStart() => CurrentPlatform.ValidateCloudStart();

    /// <summary>就绪态服务行副行文案。</summary>
    public string FormatReadySubtitle() => CurrentPlatform.FormatReadySubtitle();

    /// <summary>未配置态配置清单条目。</summary>
    public IReadOnlyList<SpeechChecklistEntry> BuildChecklist() => CurrentPlatform.BuildChecklist();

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

        foreach (var adapter in _platforms.Values)
            adapter.Load(values);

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
        CurrentPlatform.OnActivated();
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
        => CurrentPlatform.SetDefaultVoiceAsync(gender, voiceId);

    /// <summary>
    /// 切换音色档位（规范 v2.6 §3.11 A，仅腾讯云；豆包只有一档，返回 null）：
    /// - 只把**仍停在旧档预设上**的默认音色换成新档预设；已经手动改过的保留（哪怕它正好是新档音色）；
    /// - 按性别套用的角色映射、书里已单独选过的角色都不动（映射里存的是音色 Id，跨档也有效）；
    /// - 不打断正在进行的朗读——音频缓存键本来就含 voiceId，切档不重新分析、不清缓存。
    /// 返回这一跳实际换了哪些默认音色、有没有保留项，供界面拼 toast。
    /// </summary>
    public Task<TierSwitchResult?> SetTierAsync(string tierId)
        => CurrentPlatform.SetTierAsync(tierId, () => TierChanged?.Invoke(this, EventArgs.Empty));

    // ---- 每本书的固定角色表（按平台分区） ----

    /// <summary>
    /// 一本书里用户显式保存的固定角色（角色名已归一化，音色 Id 已校验），按加入顺序排列。
    /// 只有「设为固定」与「给固定角色改音色」写入，「删除固定角色」移除；临时角色只在章节内存里，不落库。
    /// 切到豆包时只返回豆包平台的固定角色；豆包平台的键不做旧数据迁移，也不因目录尚未加载而丢弃已保存项。
    /// </summary>
    public async Task<IReadOnlyList<FixedRoleVoice>> GetFixedRolesAsync(long bookId, CancellationToken ct = default)
    {
        var adapter = CurrentPlatform;
        var cacheKey = (adapter.ProviderId, bookId);
        if (_fixedCache.TryGetValue(cacheKey, out var cached)) return cached;

        string[]? rows = await _store.GetSettingAsync<string[]>(adapter.FixedRolesStorageKey(bookId), ct);
        List<FixedRoleVoice> list;
        if (rows is null && adapter.SupportsLegacyRoleMigration)
        {
            // 固定表键不存在 = 旧版本数据：只把旧映射里手动选过音色的角色迁成固定角色，
            // 纯自动分配留下的映射不再永久锁定；迁移完写回空表 / 迁移结果作为一次性标记。
            list = await MigrateLegacyRolesAsync(bookId, ct);
            await SaveFixedRolesAsync(adapter, bookId, list, ct);
        }
        else
        {
            list = rows is null
                ? new List<FixedRoleVoice>()
                : ParseFixedRoles(rows, adapter.Catalog, adapter.ValidateFixedRolesOnLoad);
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

        var adapter = CurrentPlatform;
        string coerced = adapter.CoerceFixedRoleVoice(voiceId);
        if (coerced.Length == 0) return;   // 目录为空 / 音色不在当前目录：不写入

        var list = new List<FixedRoleVoice>(await GetFixedRolesAsync(bookId, ct));
        int index = list.FindIndex(r => r.Speaker == name);
        if (index >= 0)
            list[index] = new FixedRoleVoice(name, coerced);
        else
            list.Add(new FixedRoleVoice(name, coerced));
        await SaveFixedRolesAsync(adapter, bookId, list, ct);
    }

    /// <summary>删除固定角色及其保存音色。返回是否真的移除了。</summary>
    public async Task<bool> RemoveFixedRoleAsync(long bookId, string role, CancellationToken ct = default)
    {
        string name = SpeechScriptBuilder.Normalize(role);
        if (name.Length == 0) return false;

        var adapter = CurrentPlatform;
        var list = new List<FixedRoleVoice>(await GetFixedRolesAsync(bookId, ct));
        if (list.RemoveAll(r => r.Speaker == name) == 0) return false;
        await SaveFixedRolesAsync(adapter, bookId, list, ct);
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

    private static List<FixedRoleVoice> ParseFixedRoles(IEnumerable<string> rows, VoiceCatalog catalog, bool validate)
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
            if (validate && catalog.Find(voiceId) is null) continue;
            if (!seen.Add(name)) continue;
            list.Add(new FixedRoleVoice(name, voiceId));
        }
        return list;
    }

    private async Task<List<FixedRoleVoice>> MigrateLegacyRolesAsync(long bookId, CancellationToken ct)
    {
        string[] legacyRows = await _store.GetSettingAsync<string[]>(SettingsStore.RoleVoicesKey(bookId), ct) ?? [];
        string[] manualRows = await _store.GetSettingAsync<string[]>(SettingsStore.RoleManualKey(bookId), ct) ?? [];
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
            if (_tencent.Catalog.Find(voiceId) is null) continue;
            migrated.Add(new FixedRoleVoice(name, voiceId));
        }
        return migrated;
    }

    private async Task SaveFixedRolesAsync(
        ISpeechPlatformAdapter adapter, long bookId, List<FixedRoleVoice> list, CancellationToken ct)
    {
        _fixedCache[(adapter.ProviderId, bookId)] = list;
        await _store.SaveAsync(
            adapter.FixedRolesStorageKey(bookId),
            list.Select(r => $"{r.Speaker}={r.VoiceId}").ToArray(),
            ct);
    }

    // ---- 豆包目录通知 ----

    private void OnDirectoryChanged(object? sender, EventArgs e)
    {
        _doubao.RebuildCatalog();
        if (IsDoubaoProvider) CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- 平台注册表与服务组装 ----

    /// <summary>按当前设置构建朗读平台注册表（注册全部已接入的 TTS 平台与已配置的 AI 分析服务）。</summary>
    public SpeechProviderRegistry CreateRegistry()
    {
        var registry = new SpeechProviderRegistry();
        foreach (var adapter in _platforms.Values)
            registry.RegisterTts(adapter.CreateTtsProvider());
        if (HasAiService)
            registry.RegisterAnalysis(new OpenAiCompatibleAnalysisProvider(
                new OpenAiCompatibleOptions(AiBaseUrl, AiApiKey!, AiModel)));
        return registry;
    }

    /// <summary>按当前设置创建一套朗读服务：通过 <see cref="SpeechProviderRegistry"/> 解析当前平台与分析服务。</summary>
    public SpeechServices CreateServices()
    {
        if (_servicesFactory is not null) return _servicesFactory();

        var registry = CreateRegistry();
        ITtsProvider tts = registry.GetTts(_providerId)!;
        ITextAnalysisProvider? analysis = HasAiService ? registry.GetAnalysis(null) : null;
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
