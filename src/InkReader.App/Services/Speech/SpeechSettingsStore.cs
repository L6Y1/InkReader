using System.IO;
using InkReader.Speech;
using InkReader.Speech.Analysis;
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
/// 朗读相关设置的读写门面：朗读方式、在线服务与密钥、默认音色、每本书的固定角色表。
/// 密钥只以 DPAPI 密文落盘；明文仅在本对象里保留一份，用于签名。
/// </summary>
public sealed class SpeechSettingsStore
{
    private readonly SettingsStore _store;
    private readonly Data.Services.LibraryService _library;
    private readonly SecretProtector _protector = new();
    private readonly Func<SpeechServices>? _servicesFactory;
    private readonly Dictionary<long, List<FixedRoleVoice>> _fixedCache = [];

    public SpeechSettingsStore(
        SettingsStore store,
        Data.Services.LibraryService library,
        Func<SpeechServices>? servicesFactory = null)
    {
        _store = store;
        _library = library;
        _servicesFactory = servicesFactory;
        Catalog = TencentVoiceCatalog.Create();
        TierId = Catalog.DefaultTierId;
        NarratorVoiceId = Catalog.NarratorVoiceId;
        MaleVoiceId = Catalog.MaleVoiceId;
        FemaleVoiceId = Catalog.FemaleVoiceId;
    }

    /// <summary>默认平台的音色目录（设置里配默认音色、朗读面板展示都靠它）。</summary>
    public VoiceCatalog Catalog { get; }

    public TtsReadMode Mode { get; private set; } = TtsReadMode.System;

    /// <summary>朗读方式被改掉。阅读页据此切换顶栏按钮的行为。</summary>
    public event EventHandler? ModeChanged;

    public string ProviderId { get; private set; } = TencentVoiceCatalog.ProviderId;

    public string AiPresetId { get; private set; } = AiServicePresets.DefaultId;

    public string AiBaseUrl { get; private set; } = AiServicePresets.Find(AiServicePresets.DefaultId).BaseUrl;

    public string AiModel { get; private set; } = AiServicePresets.Find(AiServicePresets.DefaultId).Model;

    public string NarratorVoiceId { get; private set; }

    public string MaleVoiceId { get; private set; }

    public string FemaleVoiceId { get; private set; }

    /// <summary>当前音色档位（规范 v2.6 §3.11）：默认超自然 2.0，与升级前行为一致。</summary>
    public string TierId { get; private set; }

    public VoiceTierInfo? Tier => Catalog.FindTier(TierId);

    /// <summary>档位被切走（设置页切换后触发）。阅读页据此刷新角色行与卡片上的跨档后缀。</summary>
    public event EventHandler? TierChanged;

    /// <summary>界面显示的音色名：跨档时带「 · 档位短名」，同档原名。</summary>
    public string VoiceLabel(string? voiceId) => Catalog.NameWithTier(voiceId, TierId);

    /// <summary>DM 密文的原文（只在内存里）。</summary>
    public string? TencentSecretId { get; private set; }

    public string? TencentSecretKey { get; private set; }

    public string? AiApiKey { get; private set; }

    public bool HasTencentSecret
        => !string.IsNullOrEmpty(TencentSecretId) && !string.IsNullOrEmpty(TencentSecretKey);

    public bool HasAiService
        => !string.IsNullOrEmpty(AiApiKey)
           && !string.IsNullOrWhiteSpace(AiBaseUrl)
           && !string.IsNullOrWhiteSpace(AiModel);

    /// <summary>云端朗读能不能开始：密钥齐全才算配置好（AI 服务缺了只影响分角色）。</summary>
    public bool IsCloudConfigured => HasTencentSecret;

    public string? TencentSecretIdMask => MaskPlain(TencentSecretId);

    public string? AiApiKeyMask => MaskPlain(AiApiKey);

    /// <summary>界面上的掩码文字：<c>已保存 · ****8f21</c>。</summary>
    private static string? MaskPlain(string? plain)
        => string.IsNullOrEmpty(plain) ? null : $"已保存 · ****{(plain.Length <= 4 ? plain : plain[^4..])}";

    public void Load(SettingsStore.Values values)
    {
        Mode = string.Equals(values.TtsMode, "cloud", StringComparison.OrdinalIgnoreCase)
            ? TtsReadMode.Cloud
            : TtsReadMode.System;
        ProviderId = string.IsNullOrWhiteSpace(values.TtsProvider)
            ? TencentVoiceCatalog.ProviderId
            : values.TtsProvider;

        AiPresetId = AiServicePresets.Find(values.AiPreset).Id;
        AiBaseUrl = values.AiBaseUrl ?? AiServicePresets.Find(AiPresetId).BaseUrl;
        AiModel = values.AiModel ?? AiServicePresets.Find(AiPresetId).Model;

        // 历史配置没有这个键：按默认档（超自然 2.0）处理，旧默认音色与角色映射原样有效
        TierId = Catalog.ResolveTierId(values.TtsTier);

        TencentSecretId = _protector.Unprotect(values.SecretTencentId);
        TencentSecretKey = _protector.Unprotect(values.SecretTencentKey);
        AiApiKey = _protector.Unprotect(values.SecretAiKey);

        NarratorVoiceId = Catalog.Coerce(values.VoiceNarrator);
        MaleVoiceId = Catalog.Coerce(values.VoiceMale, VoiceGender.Male);
        FemaleVoiceId = Catalog.Coerce(values.VoiceFemale, VoiceGender.Female);
    }

    public async Task SetModeAsync(TtsReadMode mode)
    {
        bool changed = Mode != mode;
        Mode = mode;
        await _store.SaveAsync(SettingsStore.KeyTtsMode, mode == TtsReadMode.Cloud ? "cloud" : "system");
        if (changed) ModeChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task SetProviderAsync(string providerId)
    {
        ProviderId = providerId;
        return _store.SaveAsync(SettingsStore.KeyTtsProvider, providerId);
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

    public Task SetDefaultVoiceAsync(VoiceGender gender, string voiceId)
    {
        string coerced = Catalog.Coerce(voiceId, gender);
        switch (gender)
        {
            case VoiceGender.Male:
                MaleVoiceId = coerced;
                return _store.SaveAsync(SettingsStore.KeyTtsVoiceMale, coerced);
            case VoiceGender.Female:
                FemaleVoiceId = coerced;
                return _store.SaveAsync(SettingsStore.KeyTtsVoiceFemale, coerced);
            default:
                NarratorVoiceId = coerced;
                return _store.SaveAsync(SettingsStore.KeyTtsVoiceNarrator, coerced);
        }
    }

    /// <summary>
    /// 切换音色档位（规范 v2.6 §3.11 A）：
    /// - 只把**仍停在旧档预设上**的默认音色换成新档预设；已经手动改过的保留（哪怕它正好是新档音色）；
    /// - 按性别套用的角色映射、书里已单独选过的角色都不动（映射里存的是音色 Id，跨档也有效）；
    /// - 不打断正在进行的朗读——音频缓存键本来就含 voiceId，切档不重新分析、不清缓存。
    /// 返回这一跳实际换了哪些默认音色、有没有保留项，供界面拼 toast。
    /// </summary>
    public async Task<TierSwitchResult?> SetTierAsync(string tierId)
    {
        if (Catalog.FindTier(tierId) is not { } next) return null;
        VoiceTierInfo? old = Tier;
        if (old is null || old.Id == next.Id) return new TierSwitchResult(next, [], false);

        var replaced = new List<string>();
        bool kept = false;

        if (NarratorVoiceId == old.NarratorVoiceId)
        {
            NarratorVoiceId = Catalog.Coerce(next.NarratorVoiceId, VoiceGender.Unspecified);
            await _store.SaveAsync(SettingsStore.KeyTtsVoiceNarrator, NarratorVoiceId);
            replaced.Add(Catalog.NameOf(NarratorVoiceId));
        }
        else kept = true;

        if (MaleVoiceId == old.MaleVoiceId)
        {
            MaleVoiceId = Catalog.Coerce(next.MaleVoiceId, VoiceGender.Male);
            await _store.SaveAsync(SettingsStore.KeyTtsVoiceMale, MaleVoiceId);
            replaced.Add(Catalog.NameOf(MaleVoiceId));
        }
        else kept = true;

        if (FemaleVoiceId == old.FemaleVoiceId)
        {
            FemaleVoiceId = Catalog.Coerce(next.FemaleVoiceId, VoiceGender.Female);
            await _store.SaveAsync(SettingsStore.KeyTtsVoiceFemale, FemaleVoiceId);
            replaced.Add(Catalog.NameOf(FemaleVoiceId));
        }
        else kept = true;

        TierId = next.Id;
        await _store.SaveAsync(SettingsStore.KeyTtsTier, next.Id);
        TierChanged?.Invoke(this, EventArgs.Empty);
        return new TierSwitchResult(next, replaced, kept);
    }

    // ---- 每本书的固定角色表 ----

    /// <summary>
    /// 一本书里用户显式保存的固定角色（角色名已归一化，音色 Id 已校验），按加入顺序排列。
    /// 只有「设为固定」与「给固定角色改音色」写入，「删除固定角色」移除；临时角色只在章节内存里，不落库。
    /// </summary>
    public async Task<IReadOnlyList<FixedRoleVoice>> GetFixedRolesAsync(long bookId, CancellationToken ct = default)
    {
        if (_fixedCache.TryGetValue(bookId, out var cached)) return cached;

        string[]? rows = await _library.GetSettingAsync<string[]>(SettingsStore.RoleFixedKey(bookId), ct);
        List<FixedRoleVoice> list;
        if (rows is null)
        {
            // 固定表键不存在 = 旧版本数据：只把旧映射里手动选过音色的角色迁成固定角色，
            // 纯自动分配留下的映射不再永久锁定；迁移完写回空表 / 迁移结果作为一次性标记。
            list = await MigrateLegacyRolesAsync(bookId, ct);
            await SaveFixedRolesAsync(bookId, list, ct);
        }
        else
        {
            list = ParseFixedRoles(rows);
            _fixedCache[bookId] = list;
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

        var list = new List<FixedRoleVoice>(await GetFixedRolesAsync(bookId, ct));
        string coerced = Catalog.Coerce(voiceId);
        int index = list.FindIndex(r => r.Speaker == name);
        if (index >= 0)
            list[index] = new FixedRoleVoice(name, coerced);
        else
            list.Add(new FixedRoleVoice(name, coerced));
        await SaveFixedRolesAsync(bookId, list, ct);
    }

    /// <summary>删除固定角色及其保存音色。返回是否真的移除了。</summary>
    public async Task<bool> RemoveFixedRoleAsync(long bookId, string role, CancellationToken ct = default)
    {
        string name = SpeechScriptBuilder.Normalize(role);
        if (name.Length == 0) return false;

        var list = new List<FixedRoleVoice>(await GetFixedRolesAsync(bookId, ct));
        if (list.RemoveAll(r => r.Speaker == name) == 0) return false;
        await SaveFixedRolesAsync(bookId, list, ct);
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

    private List<FixedRoleVoice> ParseFixedRoles(IEnumerable<string> rows)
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
            if (Catalog.Find(voiceId) is null) continue;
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
            if (Catalog.Find(voiceId) is null) continue;
            migrated.Add(new FixedRoleVoice(name, voiceId));
        }
        return migrated;
    }

    private async Task SaveFixedRolesAsync(long bookId, List<FixedRoleVoice> list, CancellationToken ct)
    {
        _fixedCache[bookId] = list;
        await _library.SaveSettingAsync(
            SettingsStore.RoleFixedKey(bookId),
            list.Select(r => $"{r.Speaker}={r.VoiceId}").ToArray(),
            ct);
    }

    // ---- 平台实例 ----

    /// <summary>按当前设置创建一套朗读服务。缺省平台是腾讯云超自然 2.0。</summary>
    public SpeechServices CreateServices()
    {
        if (_servicesFactory is not null) return _servicesFactory();

        var tts = new TencentTtsProvider(new TencentTtsOptions(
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
