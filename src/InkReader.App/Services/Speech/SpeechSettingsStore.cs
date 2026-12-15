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
/// 朗读相关设置的读写门面：朗读方式、在线服务与密钥、默认音色、每本书的角色映射。
/// 密钥只以 DPAPI 密文落盘；明文仅在本对象里保留一份，用于签名。
/// </summary>
public sealed class SpeechSettingsStore
{
    private readonly SettingsStore _store;
    private readonly Data.Services.LibraryService _library;
    private readonly SecretProtector _protector = new();
    private readonly Func<SpeechServices>? _servicesFactory;
    private readonly Dictionary<long, Dictionary<string, string>> _roleCache = [];
    private readonly Dictionary<long, HashSet<string>> _manualCache = [];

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

    // ---- 每本书的角色 → 音色 ----

    public async Task<IReadOnlyDictionary<string, string>> GetRoleVoicesAsync(long bookId, CancellationToken ct = default)
    {
        if (_roleCache.TryGetValue(bookId, out var cached)) return cached;

        string[] rows = await _library.GetSettingAsync<string[]>(SettingsStore.RoleVoicesKey(bookId), ct)
                        ?? [];
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string row in rows)
        {
            int split = row.IndexOf('=');
            if (split <= 0 || split == row.Length - 1) continue;
            string role = SpeechScriptBuilder.Normalize(row[..split]);
            string voiceId = row[(split + 1)..].Trim();
            if (role.Length > 0 && Catalog.Find(voiceId) is not null)
                map[role] = voiceId;
        }
        _roleCache[bookId] = map;
        return map;
    }

    /// <summary>手动选过音色的角色集合；旧数据没有这份记录时视为自动分配，切档后可重挑。</summary>
    private async Task<HashSet<string>> GetManualRolesAsync(long bookId, CancellationToken ct = default)
    {
        if (_manualCache.TryGetValue(bookId, out var cached)) return cached;

        string[] rows = await _library.GetSettingAsync<string[]>(SettingsStore.RoleManualKey(bookId), ct)
                        ?? [];
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (string row in rows)
        {
            string name = SpeechScriptBuilder.Normalize(row);
            if (name.Length > 0) set.Add(name);
        }
        _manualCache[bookId] = set;
        return set;
    }

    private async Task SaveManualRolesAsync(long bookId, HashSet<string> manual, CancellationToken ct)
    {
        _manualCache[bookId] = manual;
        await _library.SaveSettingAsync(SettingsStore.RoleManualKey(bookId), manual.ToArray(), ct);
    }

    /// <summary>
    /// 筛出可以当显式映射交给分配器的角色：手动选过的一律保留（跨档也不动）；
    /// 自动分配、但音色属于其他档位的映射不再锁死，留给分配器在当前所选档位里重挑。
    /// </summary>
    private Dictionary<string, string> FilterForCurrentTier(
        IReadOnlyDictionary<string, string> map, HashSet<string> manual)
    {
        var effective = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (role, voiceId) in map)
        {
            if (manual.Contains(role))
            {
                effective[role] = voiceId;
                continue;
            }
            if (Catalog.TierOf(voiceId) is { } tier
                && !string.Equals(tier.Id, TierId, StringComparison.Ordinal))
                continue;
            effective[role] = voiceId;
        }
        return effective;
    }

    public async Task SetRoleVoiceAsync(long bookId, string role, string? voiceId, CancellationToken ct = default)
    {
        string name = SpeechScriptBuilder.Normalize(role);
        if (name.Length == 0) return;

        var map = new Dictionary<string, string>(
            await GetRoleVoicesAsync(bookId, ct), StringComparer.Ordinal);
        var manual = new HashSet<string>(await GetManualRolesAsync(bookId, ct), StringComparer.Ordinal);
        if (voiceId is null)
        {
            map.Remove(name);
            manual.Remove(name);
        }
        else
        {
            map[name] = Catalog.Coerce(voiceId);
            manual.Add(name);
        }

        _roleCache[bookId] = map;
        await _library.SaveSettingAsync(
            SettingsStore.RoleVoicesKey(bookId),
            map.Select(kv => $"{kv.Key}={kv.Value}").ToArray(),
            ct);
        await SaveManualRolesAsync(bookId, manual, ct);
    }

    /// <summary>本书映射 + 旁白（映射里可能没有旁白，用设置里的默认值补上）。</summary>
    public async Task<Dictionary<string, string>> GetEffectiveRoleVoicesAsync(long bookId, CancellationToken ct = default)
    {
        var map = new Dictionary<string, string>(
            await GetRoleVoicesAsync(bookId, ct), StringComparer.Ordinal);
        var effective = FilterForCurrentTier(map, await GetManualRolesAsync(bookId, ct));
        effective.TryAdd(SpeechScript.NarratorSpeaker, NarratorVoiceId);
        return effective;
    }

    /// <summary>
    /// 把自动分配出来的音色记进本书映射，并返回合并后的映射（含旁白）。
    ///
    /// 记下来是为了稳定：同一本书里一个角色第一次被分配到某个音色后，换章、重启都还是它，
    /// 不会因为下一章多了几个角色就被挤到别的音色上。性别未知的角色不记（这次只是落回旁白音色，
    /// 后面的章节判断出性别后还要重新分配）。用户事后在朗读页签里改，走的是同一条映射，直接覆盖。
    ///
    /// 音色档位是「优先来源」：当前所选档位的音色优先进入自动分配；旧版本自动分配落到其他档位的
    /// 映射不再锁死，切档后按新档位的重挑结果覆盖（手动选过的跨档音色仍原样保留）。
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> RememberRoleVoicesAsync(
        long bookId,
        IReadOnlyList<RoleVoice> roster,
        CancellationToken ct = default)
    {
        var map = new Dictionary<string, string>(
            await GetRoleVoicesAsync(bookId, ct), StringComparer.Ordinal);
        var manual = await GetManualRolesAsync(bookId, ct);
        bool changed = false;
        foreach (var role in roster)
        {
            string name = SpeechScriptBuilder.Normalize(role.Speaker);
            if (name.Length == 0 || name == SpeechScript.NarratorSpeaker) continue;
            if (manual.Contains(name)) continue;
            if (role.Gender == RoleGender.Unknown) continue;
            if (Catalog.Find(role.VoiceId) is null) continue;

            if (!map.TryGetValue(name, out var existing))
            {
                map[name] = role.VoiceId;
                changed = true;
                continue;
            }
            if (string.Equals(existing, role.VoiceId, StringComparison.Ordinal)) continue;

            // 旧档自动分配的映射：跟随当前档位换成重挑后的音色；本档已有映射保持不动
            if (Catalog.TierOf(existing) is { } oldTier
                && !string.Equals(oldTier.Id, TierId, StringComparison.Ordinal))
            {
                map[name] = role.VoiceId;
                changed = true;
            }
        }

        if (changed)
        {
            _roleCache[bookId] = map;
            await _library.SaveSettingAsync(
                SettingsStore.RoleVoicesKey(bookId),
                map.Select(kv => $"{kv.Key}={kv.Value}").ToArray(),
                ct);
        }

        var effective = FilterForCurrentTier(map, manual);
        effective.TryAdd(SpeechScript.NarratorSpeaker, NarratorVoiceId);
        return effective;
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
