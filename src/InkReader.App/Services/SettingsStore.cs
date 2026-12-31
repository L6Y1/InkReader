using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using InkReader.Core.Settings;
using InkReader.Data.Services;
using Typo = InkReader.Core.Settings.Typography;

namespace InkReader.App.Services;

/// <summary>
/// 设置的读写入口。设置项的键名集中在这里，视图模型不直接接触键名和数据库。
/// 启动时一次读入全部设置，并执行旧版本数据的一次性迁移。
/// </summary>
public sealed class SettingsStore : IAsyncDisposable
{
    private readonly LibraryService _library;
    public const string KeyTheme = "reader.theme";
    public const string KeyFontSize = "reader.font_size";
    public const string KeyLineSpacing = "reader.line_spacing";
    public const string KeyIndent = "reader.indent_chars";
    public const string KeyFontFamily = "reader.font_family";
    public const string KeyCustomFonts = "reader.custom_fonts";
    public const string KeyTtsRate = "reader.tts_rate";
    public const string KeyTapZones = "reader.tap_zones";

    /// <summary>各书架独立排序选择（JSON 对象：键为 "all" 或书架 id，值为 ShelfSort.ToStorage()）。</summary>
    public const string KeyShelfSorts = "shelf.sorts";

    /// <summary>各书架独立书卡宽度（JSON 对象：键为 "all" 或书架 id，值为像素宽度）。</summary>
    public const string KeyShelfCardWidths = "shelf.card_widths";

    // ---- 朗读（云端分角色，v2.4） ----
    public const string KeyTtsMode = "reader.tts_mode";
    public const string KeyTtsProvider = "reader.tts_provider";
    public const string KeyAiPreset = "ai.preset";
    public const string KeyAiBaseUrl = "ai.base_url";
    public const string KeyAiModel = "ai.model";
    public const string KeySecretTencentId = "secret.tencent_id";
    public const string KeySecretTencentKey = "secret.tencent_key";
    public const string KeySecretAiKey = "secret.ai_key";
    public const string KeyTtsVoiceNarrator = "tts.voice.narrator";
    public const string KeyTtsVoiceMale = "tts.voice.male";
    public const string KeyTtsVoiceFemale = "tts.voice.female";

    // ---- 朗读 · 火山引擎豆包 3.0（规范 v2.8 §3.13），与腾讯云的键完全分开 ----
    /// <summary>豆包 3.0 API Key（DPAPI 密文），合成时放 X-Api-Key。</summary>
    public const string KeySecretDoubaoApiKey = "secret.doubao_api_key";

    /// <summary>火山引擎 AccessKey（DPAPI 密文），ListSpeakers 签名。</summary>
    public const string KeySecretVolcAccessKey = "secret.volc_access_key";

    /// <summary>火山引擎 Secret Key（DPAPI 密文），ListSpeakers 签名。</summary>
    public const string KeySecretVolcSecretKey = "secret.volc_secret_key";

    /// <summary>豆包音色目录缓存（JSON 字符串：fetchedAt UTC + 音色数组）。</summary>
    public const string KeyDoubaoVoicesCache = "tts.doubao.voices.cache";

    public const string KeyDoubaoVoiceNarrator = "tts.doubao.voice.narrator";
    public const string KeyDoubaoVoiceMale = "tts.doubao.voice.male";
    public const string KeyDoubaoVoiceFemale = "tts.doubao.voice.female";

    /// <summary>音色档位（规范 v2.6 §3.11）：缺省为超自然 2.0，与升级前的行为一致。</summary>
    public const string KeyTtsTier = "reader.tts_tier";

    /// <summary>旧版每本书的角色 → 音色映射（string[]，每项「角色=音色Id」）。仅用于迁入固定角色表。</summary>
    public static string RoleVoicesKey(long bookId) => $"tts.roles.{bookId}";

    /// <summary>
    /// 每本书在朗读页签里手动选过音色的角色名（string[]）。仅用于从旧版本一次性迁入固定角色表。
    /// </summary>
    public static string RoleManualKey(long bookId) => $"tts.roles.manual.{bookId}";

    /// <summary>
    /// 每本书的固定角色表（string[]，每项「角色=音色Id」，保持加入顺序）。
    /// 仅由「设为固定」「给固定角色改音色」写入，「删除固定角色」移除；临时角色不落库。
    /// </summary>
    public static string RoleFixedKey(long bookId) => $"tts.roles.fixed.{bookId}";

    /// <summary>豆包平台的每本书固定角色表：与腾讯云的 <see cref="RoleFixedKey"/> 完全分开，切平台不串用。</summary>
    public static string RoleFixedDoubaoKey(long bookId) => $"tts.roles.fixed.doubao.{bookId}";

    /// <summary>目录规则全局配置（JSON：内置修正号与全局规则）。</summary>
    public const string KeyTocGlobal = "toc.global";

    /// <summary>某本书的目录规则配置键（JSON：本书自建规则）。</summary>
    public static string TocBookKey(long bookId) => $"toc.book.{bookId}";

    /// <summary>替换净化总开关（"1" / "0"，与 replace.global 中的 MasterEnabled 同步写入）。</summary>
    public const string KeyReplacementMaster = "replace.master";

    /// <summary>替换净化全局配置（JSON：确认状态、总开关、内置与全局自建规则）。</summary>
    public const string KeyReplacementGlobal = "replace.global";

    /// <summary>某本书的替换净化配置键（JSON：本书学习规则、本书自建规则与已忽略的候选）。</summary>
    public static string ReplacementBookKey(long bookId) => $"replace.book.{bookId}";

    // 旧版「正文净化」存储键：只读一次做兼容迁移，不再写入（见 ReplacementViewModel.LoadAsync / AttachBookAsync）。

    public const string LegacyKeyCleanupMaster = "cleanup.master";
    public const string LegacyKeyCleanupGlobal = "cleanup.global";
    public static string LegacyCleanupBookKey(long bookId) => $"cleanup.book.{bookId}";

    public const string KeyPageHeader = "page.header";
    public const string KeyPageFooter = "page.footer";
    public const string KeyPageHfFontSize = "page.hfFontSize";
    public const string KeyPageHeadCustom = "page.headCustom";
    public const string KeyPageFootCustom = "page.footCustom";

    /// <summary>边距口径迁移标记：旧库的四向边距是 Border 内边距语义，升级后需换成几何距离默认值。</summary>
    public const string KeyTypoMarginsMigrated = "typo.margins.v3";

    /// <summary>正文留白迁移标记：正文上下边距默认从 0 改为 10px。</summary>
    public const string KeyTypoBodyMigrated = "typo.body.v4";

    /// <summary>正文行长迁移标记：左右边距默认从 0 改为 202（版心不再固定 40em，行长随窗口）。</summary>
    public const string KeyTypoBodySideMigrated = "typo.body.v5";

    /// <summary>分隔线迁移标记：旧的上下共用一套（page.divider / hfMl / hfMr）拆成上下两组各自独立。</summary>
    public const string KeyTypoDividerMigrated = "typo.divider.v6";

    /// <summary>滑块类设置停止变化多久后保存（毫秒）。</summary>
    public const int SaveDelayMs = 400;

    private readonly Dictionary<string, object> _pending = [];
    private readonly object _gate = new();

    /// <summary>
    /// 防抖等待的版本号。每次排队都加一，等到的版本号与当前不同就说明有更新的改动，
    /// 这一次不再写库（写法与 DispatcherTimer 的 Stop / Start 等价，但不依赖界面线程在运行）。
    /// </summary>
    private int _debounceVersion;

    /// <summary>创建本对象时的界面调度器；单元测试中不存在，此时写库留在当前线程。</summary>
    private readonly Dispatcher? _dispatcher = Application.Current?.Dispatcher;

    public SettingsStore(LibraryService library) => _library = library;

    private LibraryService library => _library;

    /// <summary>启动时读入的全部设置。</summary>
    public sealed class Values
    {
        public string? Theme { get; init; }
        public double? FontSize { get; init; }
        public double? LineSpacing { get; init; }
        public int? IndentChars { get; init; }
        public string? FontFamily { get; init; }
        public string? CustomFonts { get; init; }
        public int? TtsRate { get; init; }
        public string[]? TapZones { get; init; }

        public string? TtsMode { get; init; }
        public string? TtsProvider { get; init; }
        public string? AiPreset { get; init; }
        public string? AiBaseUrl { get; init; }
        public string? AiModel { get; init; }
        public string? SecretTencentId { get; init; }
        public string? SecretTencentKey { get; init; }
        public string? SecretAiKey { get; init; }
        public string? SecretDoubaoApiKey { get; init; }
        public string? SecretVolcAccessKey { get; init; }
        public string? SecretVolcSecretKey { get; init; }
        public string? VoiceNarrator { get; init; }
        public string? VoiceMale { get; init; }
        public string? VoiceFemale { get; init; }
        public string? TtsTier { get; init; }
        public string? DoubaoVoicesCache { get; init; }
        public string? DoubaoVoiceNarrator { get; init; }
        public string? DoubaoVoiceMale { get; init; }
        public string? DoubaoVoiceFemale { get; init; }
        public RunningHeadFoot Running { get; init; } = RunningHeadFoot.Default;
        public Typography Typo { get; init; } = new();
    }

    public async Task<Values> LoadAsync(CancellationToken ct = default)
    {
        var typoRows = new List<KeyValuePair<string, string?>>();
        foreach (string key in Typography.StorageKeys)
            typoRows.Add(new(key, await library.GetSettingAsync<string>(key, ct)));
        // 旧键只读一次：上下共用的分隔线配置由 FromStorage 兜底补进新键，随后被迁移写死
        foreach (string key in Typography.LegacyKeys)
            typoRows.Add(new(key, await library.GetSettingAsync<string>(key, ct)));
        var typo = Typography.FromStorage(typoRows);

        // 值类型一律按可空类型读：仓储在键不存在时返回 default，传 double 会得到 0，
        // 于是「库里没有」和「用户存了 0」分不出来（字号 0 会被当成最小值 14，见 BUG-05）
        var values = new Values
        {
            Theme = await library.GetSettingAsync<string>(KeyTheme, ct),
            FontSize = await library.GetSettingAsync<double?>(KeyFontSize, ct),
            LineSpacing = await library.GetSettingAsync<double?>(KeyLineSpacing, ct),
            IndentChars = await library.GetSettingAsync<int?>(KeyIndent, ct),
            FontFamily = await library.GetSettingAsync<string>(KeyFontFamily, ct),
            CustomFonts = await library.GetSettingAsync<string>(KeyCustomFonts, ct),
            TtsRate = await library.GetSettingAsync<int?>(KeyTtsRate, ct),
            TapZones = await library.GetSettingAsync<string[]>(KeyTapZones, ct),
            TtsMode = await library.GetSettingAsync<string>(KeyTtsMode, ct),
            TtsProvider = await library.GetSettingAsync<string>(KeyTtsProvider, ct),
            AiPreset = await library.GetSettingAsync<string>(KeyAiPreset, ct),
            AiBaseUrl = await library.GetSettingAsync<string>(KeyAiBaseUrl, ct),
            AiModel = await library.GetSettingAsync<string>(KeyAiModel, ct),
            SecretTencentId = await library.GetSettingAsync<string>(KeySecretTencentId, ct),
            SecretTencentKey = await library.GetSettingAsync<string>(KeySecretTencentKey, ct),
            SecretAiKey = await library.GetSettingAsync<string>(KeySecretAiKey, ct),
            SecretDoubaoApiKey = await library.GetSettingAsync<string>(KeySecretDoubaoApiKey, ct),
            SecretVolcAccessKey = await library.GetSettingAsync<string>(KeySecretVolcAccessKey, ct),
            SecretVolcSecretKey = await library.GetSettingAsync<string>(KeySecretVolcSecretKey, ct),
            VoiceNarrator = await library.GetSettingAsync<string>(KeyTtsVoiceNarrator, ct),
            VoiceMale = await library.GetSettingAsync<string>(KeyTtsVoiceMale, ct),
            VoiceFemale = await library.GetSettingAsync<string>(KeyTtsVoiceFemale, ct),
            TtsTier = await library.GetSettingAsync<string>(KeyTtsTier, ct),
            DoubaoVoicesCache = await library.GetSettingAsync<string>(KeyDoubaoVoicesCache, ct),
            DoubaoVoiceNarrator = await library.GetSettingAsync<string>(KeyDoubaoVoiceNarrator, ct),
            DoubaoVoiceMale = await library.GetSettingAsync<string>(KeyDoubaoVoiceMale, ct),
            DoubaoVoiceFemale = await library.GetSettingAsync<string>(KeyDoubaoVoiceFemale, ct),
            Running = RunningHeadFoot.FromStorage(
                await library.GetSettingAsync<string>(KeyPageHeader, ct),
                await library.GetSettingAsync<string>(KeyPageFooter, ct),
                await library.GetSettingAsync<double?>(KeyPageHfFontSize, ct),
                await library.GetSettingAsync<string>(KeyPageHeadCustom, ct),
                await library.GetSettingAsync<string>(KeyPageFootCustom, ct)),
            Typo = typo,
        };

        await MigrateLegacyMarginsAsync(typo, ct);
        await MigrateBodyMarginsAsync(typo, ct);
        await MigrateBodySideMarginsAsync(typo, ct);
        await MigrateDividerKeysAsync(typo, ct);
        return values;
    }

    // ---- 一次性迁移（与迁移前 MainWindow 中的实现一致） ----

    /// <summary>
    /// 一次性迁移（12-10 边距语义）：旧版的四个边距是 Border 内边距（默认 0 / 10 / 10 / 0），
    /// 左右两项是文字的左右内缩（默认 0）。改成「距窗口边 / 距分隔线」的几何距离后，
    /// 旧值 0 会把页眉贴到窗口顶、页脚贴到窗口底，故首次升级按新默认重写这六个键；
    /// 之后用户的调整照常保存，不再迁移。
    /// </summary>
    private async Task MigrateLegacyMarginsAsync(Typography typo, CancellationToken ct)
    {
        if (await library.GetSettingAsync<string>(KeyTypoMarginsMigrated, ct) is not null) return;

        var fresh = new Typography();
        typo.HeadMt = fresh.HeadMt;
        typo.HeadMb = fresh.HeadMb;
        typo.FootMt = fresh.FootMt;
        typo.FootMb = fresh.FootMb;
        typo.HeadMl = fresh.HeadMl;
        typo.HeadMr = fresh.HeadMr;
        typo.FootMl = fresh.FootMl;
        typo.FootMr = fresh.FootMr;

        await SaveTypographyAsync(typo, ct);
        await SaveAsync(KeyTypoMarginsMigrated, "1", ct);
    }

    /// <summary>
    /// 一次性迁移（12-10 正文留白）：正文上 / 下边距旧默认是 0（正文紧贴分隔线），新默认 10px。
    /// 只改写仍是旧默认 0 的项；非 0 说明用户自己调过，保持不动。
    /// </summary>
    private async Task MigrateBodyMarginsAsync(Typography typo, CancellationToken ct)
    {
        if (await library.GetSettingAsync<string>(KeyTypoBodyMigrated, ct) is not null) return;

        var fresh = new Typography();
        if (Math.Abs(typo.BodyMt) < 0.01) typo.BodyMt = fresh.BodyMt;
        if (Math.Abs(typo.BodyMb) < 0.01) typo.BodyMb = fresh.BodyMb;

        await SaveTypographyAsync(typo, ct);
        await SaveAsync(KeyTypoBodyMigrated, "1", ct);
    }

    /// <summary>
    /// 一次性迁移（12-10 行长模型）：版心不再钉死 40em，行宽 = 阅读区 − 左右边距，
    /// 左右边距默认从 0 改为 202（与分隔线默认同值，默认窗口下正文与线两端对齐）。
    /// 只改写仍是旧默认 0 的项；非 0 说明用户自己调过，保持不动。
    /// </summary>
    private async Task MigrateBodySideMarginsAsync(Typography typo, CancellationToken ct)
    {
        if (await library.GetSettingAsync<string>(KeyTypoBodySideMigrated, ct) is not null) return;

        var fresh = new Typography();
        if (Math.Abs(typo.BodyMl) < 0.01) typo.BodyMl = fresh.BodyMl;
        if (Math.Abs(typo.BodyMr) < 0.01) typo.BodyMr = fresh.BodyMr;

        await SaveTypographyAsync(typo, ct);
        await SaveAsync(KeyTypoBodySideMigrated, "1", ct);
    }

    /// <summary>
    /// 一次性迁移（12-10 分隔线拆组）：旧版上下共用一条线（page.divider / page.hfMl /
    /// page.hfMr，线长 = 窗口宽 − 左右边距）。拆成页眉 / 页脚两组后，把旧值同时写进两组的
    /// 间距与显隐、长度置 100：结果与升级前逐像素一致，之后两组各调各的。
    /// </summary>
    private async Task MigrateDividerKeysAsync(Typography typo, CancellationToken ct)
    {
        if (await library.GetSettingAsync<string>(KeyTypoDividerMigrated, ct) is not null) return;

        await SaveTypographyAsync(typo, ct);
        await SaveAsync(KeyTypoDividerMigrated, "1", ct);
    }

    // ---- 保存 ----

    /// <summary>读取一项原始设置（正文净化等 JSON 配置由调用方自行解析）。</summary>
    public async Task<T?> GetSettingAsync<T>(string key, CancellationToken ct = default)
        => await library.GetSettingAsync<T>(key, ct);

    /// <summary>立即保存一项设置。</summary>
    public async Task SaveAsync(string key, object value, CancellationToken ct = default)
    {
        switch (value)
        {
            case string s: await library.SaveSettingAsync(key, s, ct); break;
            case double d: await library.SaveSettingAsync(key, d, ct); break;
            case int i: await library.SaveSettingAsync(key, i, ct); break;
            case string[] a: await library.SaveSettingAsync(key, a, ct); break;
            default: throw new NotSupportedException($"不支持保存类型 {value.GetType().Name}");
        }
    }

    /// <summary>
    /// 保存滑块类设置：拖动过程中连续变化，停止变化 400 毫秒后只保存最后一次的值。
    /// 关闭程序时调用 <see cref="FlushAsync"/> 保存尚未写入的值。
    /// </summary>
    public void SaveLater(string key, object value)
    {
        int version;
        lock (_gate)
        {
            _pending[key] = value;
            version = ++_debounceVersion;
        }
        _ = DebounceAsync(version);
    }

    private async Task DebounceAsync(int version)
    {
        try
        {
            await Task.Delay(SaveDelayMs).ConfigureAwait(false);
            lock (_gate)
            {
                // 期间又有新的改动：交给更晚的那一次等待，这次直接退出
                if (version != _debounceVersion) return;
            }
            await ResumeOnDispatcherAsync().ConfigureAwait(false);
            await FlushAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("SettingsStore", ex);
        }
    }

    /// <summary>
    /// 写库回到界面线程执行：数据层的连接由界面线程创建，迁移前的防抖用的是 DispatcherTimer，
    /// 同样在界面线程写。单元测试中没有 Application 时留在当前线程。
    /// </summary>
    private Task ResumeOnDispatcherAsync()
        => _dispatcher is null || _dispatcher.CheckAccess()
            ? Task.CompletedTask
            : _dispatcher.InvokeAsync(() => { }).Task;

    /// <summary>立即写入全部尚未保存的设置。</summary>
    public async Task FlushAsync()
    {
        KeyValuePair<string, object>[] batch;
        lock (_gate)
        {
            _debounceVersion++;   // 作废还在等待的防抖
            if (_pending.Count == 0) return;
            batch = _pending.ToArray();
            _pending.Clear();
        }
        foreach (var (key, value) in batch)
            await SaveAsync(key, value).ConfigureAwait(false);
    }

    /// <summary>立即在后台保存一项设置，不等待保存完成；保存失败时写入崩溃日志。</summary>
    public void SaveDetached(string key, object value)
        => _ = SaveSafelyAsync(key, value);

    private async Task SaveSafelyAsync(string key, object value)
    {
        try { await SaveAsync(key, value); }
        catch (Exception ex) { App.WriteCrashLog("SettingsStore", ex); }
    }

    /// <summary>保存全部排版设置。</summary>
    public async Task SaveTypographyAsync(Typography typo, CancellationToken ct = default)
    {
        foreach (var (key, value) in typo.ToStorage())
            await library.SaveSettingAsync(key, value, ct);
    }

    /// <summary>把数值按原有格式写成不带小数点的字符串。</summary>
    public static string FormatWhole(double value)
        => value.ToString("0", CultureInfo.InvariantCulture);

    /// <summary>把数值按原有格式写成字符串，最多保留两位小数。</summary>
    public static string FormatDecimal(double value)
        => value.ToString("0.##", CultureInfo.InvariantCulture);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
