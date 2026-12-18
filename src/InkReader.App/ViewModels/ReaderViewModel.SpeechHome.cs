using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services.Speech;
using InkReader.Core.Settings;

namespace InkReader.App.ViewModels;

/// <summary>朗读页签未开始三态 + 播放中（规范 v2.9 决策 1A）：未配置 / 就绪未开始 / 系统朗读未开始 / 播放中。</summary>
public enum SpeechHomePhase
{
    /// <summary>AI 分角色但缺关键配置：显示配置清单，不出现可点击的开始按钮。</summary>
    Unconfigured,

    /// <summary>AI 分角色已配置、尚未开始。</summary>
    Ready,

    /// <summary>系统朗读、尚未开始。</summary>
    System,

    /// <summary>正在朗读（含分析中 / 暂停 / 报错）。</summary>
    Playing,
}

/// <summary>未配置态配置清单的一行（整表重建，不可变）。</summary>
public sealed record SpeechChecklistItemVm(
    string Title,
    string Subtitle,
    bool IsOk,
    bool IsWait = false,
    string WaitText = "",
    string ActionText = "")
{
    /// <summary>右侧「去填写 / 重试」弱按钮。</summary>
    public bool HasAction => ActionText.Length > 0;

    /// <summary>右侧等待文字（待获取 / 获取中）。</summary>
    public bool HasWaitText => !HasAction && WaitText.Length > 0;

    /// <summary>完成：圆点 green。</summary>
    public bool IsOkDot => IsOk;

    /// <summary>等待：圆点灰（半透明）。</summary>
    public bool IsMuteDot => !IsOk && IsWait;

    /// <summary>未完成：圆点 warn。</summary>
    public bool IsWarnDot => !IsOk && !IsWait;
}

/// <summary>
/// 阅读页 · 朗读页签四态（规范 v2.9 决策 1A / UI-01 / UI-04）的派生状态与命令。
/// 只根据既有朗读状态、朗读设置与进度派生，不改动原有朗读流程（<c>ToggleTtsCommand</c> 等语义不变）。
/// </summary>
public partial class ReaderViewModel
{
    private const string PlayNoteCloud = "点按角色行或「换音色」可更换音色；图钉用于固定或取消固定，最多固定 8 个角色。";
    private const string PlayNoteSystem = "系统朗读使用整页单一音色，不区分角色；切换到 AI 分角色后可按角色指定音色。";

    private int _speechChecklistLeft;

    /// <summary>未配置态的配置清单（按当前平台与目录状态生成）。</summary>
    public ObservableCollection<SpeechChecklistItemVm> SpeechChecklist { get; } = [];

    // ---- 四态判定 ----

    /// <summary>
    /// AI 分角色是否已具备开始条件：腾讯云要密钥齐全；豆包要 API Key 且音色目录非空
    /// （与 <see cref="StartCloudReadingAsync"/> 的校验顺序一致：先 API Key，再目录）。
    /// </summary>
    private bool IsAiSpeechConfigured
        => _speechSettings is { } settings
           && (settings.IsDoubaoProvider
               ? settings.HasDoubaoApiKey && settings.Catalog.Voices.Count > 0
               : settings.HasTencentSecret);

    public SpeechHomePhase SpeechPhase
        => IsTtsActive
            ? SpeechHomePhase.Playing
            : !IsCloudMode
                ? SpeechHomePhase.System
                : IsAiSpeechConfigured ? SpeechHomePhase.Ready : SpeechHomePhase.Unconfigured;

    public bool IsSpeechUnconfiguredView => SpeechPhase == SpeechHomePhase.Unconfigured;

    public bool IsSpeechReadyView => SpeechPhase == SpeechHomePhase.Ready;

    public bool IsSpeechSystemView => SpeechPhase == SpeechHomePhase.System;

    public bool IsSpeechPlayingView => SpeechPhase == SpeechHomePhase.Playing;

    // ---- 标题右侧状态徽标 ----

    public string SpeechPillText
    {
        get
        {
            switch (SpeechPhase)
            {
                case SpeechHomePhase.Unconfigured: return "待配置";
                case SpeechHomePhase.Ready: return "已就绪";
                case SpeechHomePhase.System: return "未开始";
                default:
                    if (HasSpeechError) return "合成失败";
                    if (IsAnalyzingSpeech) return "正在分析";
                    if (IsSpeechPlaying) return IsCloudMode ? "正在朗读" : "系统朗读中";
                    return "已暂停";
            }
        }
    }

    /// <summary>徽标绿色（已就绪 / 正在朗读 / 分析中）。</summary>
    public bool IsSpeechPillOk
        => SpeechPhase == SpeechHomePhase.Ready
           || (SpeechPhase == SpeechHomePhase.Playing && !HasSpeechError && (IsSpeechPlaying || IsAnalyzingSpeech));

    /// <summary>徽标黄色（待配置 / 合成失败）。</summary>
    public bool IsSpeechPillWarn
        => SpeechPhase == SpeechHomePhase.Unconfigured
           || (SpeechPhase == SpeechHomePhase.Playing && HasSpeechError);

    // ---- 服务行 ----

    /// <summary>服务行标题：「系统朗读」或「AI 分角色 · 腾讯云 / 豆包 3.0」。</summary>
    public string SpeechServiceTitle
    {
        get
        {
            if (SpeechPhase == SpeechHomePhase.System
                || (SpeechPhase == SpeechHomePhase.Playing && !IsCloudMode))
                return "系统朗读";
            string shortName = Speech.Catalog.ProviderShortName;
            if (shortName.Length == 0) shortName = Speech.Catalog.ProviderName;
            return $"AI 分角色 · {shortName}";
        }
    }

    /// <summary>服务行副行：按当前态给出配置进度 / 音色概况 / 播放进度。</summary>
    public string SpeechServiceSubtitle
    {
        get
        {
            switch (SpeechPhase)
            {
                case SpeechHomePhase.Unconfigured:
                    return $"还需要 {_speechChecklistLeft} 项配置才能开始";
                case SpeechHomePhase.Ready:
                {
                    if (_speechSettings is not { } settings) return string.Empty;
                    int count = settings.IsDoubaoProvider
                        ? settings.Catalog.Voices.Count
                        : settings.Catalog.VoicesIn(settings.TierId).Count;
                    string tier = settings.IsDoubaoProvider
                        ? string.Empty
                        : (settings.Tier?.Name ?? string.Empty) + " · ";
                    return $"{tier}{count} 个音色可用 · 默认音色已设置";
                }
                case SpeechHomePhase.System:
                    return "使用系统自带语音，无需配置";
                default:
                {
                    var parts = new List<string>();
                    if (CurrentPage is { } page) parts.Add($"第 {page.PageIndex + 1} 页");
                    if (TtsLineCount > 0) parts.Add($"第 {TtsLineIndex + 1} / {TtsLineCount} 段");
                    if (!IsCloudMode)
                    {
                        parts.Add("整页单一音色");
                    }
                    else if (TtsLineCount > 0)
                    {
                        parts.Add($"约剩 {EstimateRemainMinutes(TtsLineCount, TtsLineIndex)} 分钟");
                    }
                    else
                    {
                        parts.Add("正在准备本章…");
                    }
                    return string.Join(" · ", parts);
                }
            }
        }
    }

    /// <summary>播放中副行的剩余分钟估算（原型口径：每段约 2.6 分钟，至少 1 分钟）。</summary>
    internal static int EstimateRemainMinutes(int lineCount, int lineIndex)
        => Math.Max(1, (int)Math.Round((lineCount - lineIndex) * 2.6, MidpointRounding.AwayFromZero));

    // ---- 未配置态：配置清单 ----

    public int SpeechChecklistLeft => _speechChecklistLeft;

    public string SpeechChecklistHead => $"开始前还差 {_speechChecklistLeft} 项";

    /// <summary>按当前平台与目录状态重建配置清单，并通知全部朗读页签派生属性。</summary>
    private void RebuildSpeechChecklist()
    {
        SpeechChecklist.Clear();
        if (_speechSettings is { } settings)
        {
            if (settings.IsDoubaoProvider)
            {
                bool hasKey = settings.HasDoubaoApiKey;
                SpeechChecklist.Add(new SpeechChecklistItemVm(
                    "API Key",
                    hasKey ? settings.DoubaoApiKeyMask ?? "已保存" : "尚未填写",
                    IsOk: hasKey,
                    ActionText: hasKey ? string.Empty : "去填写"));
                SpeechChecklist.Add(BuildDoubaoDirectoryItem(settings));
            }
            else
            {
                bool ok = settings.HasTencentSecret;
                SpeechChecklist.Add(new SpeechChecklistItemVm(
                    "SecretId / SecretKey",
                    ok ? JoinSecretMasks(settings.TencentSecretId, settings.TencentSecretKey) : "尚未填写",
                    IsOk: ok,
                    ActionText: ok ? string.Empty : "去填写"));
            }
        }
        _speechChecklistLeft = SpeechChecklist.Count(i => !i.IsOk);
        NotifySpeechHome();
    }

    private static SpeechChecklistItemVm BuildDoubaoDirectoryItem(SpeechSettingsStore settings)
    {
        var dir = settings.DoubaoDirectory;
        int count = settings.Catalog.Voices.Count;
        switch (dir.State)
        {
            case DoubaoDirectoryState.Loading:
                return dir.HasCache
                    ? new SpeechChecklistItemVm("音色目录", "正在更新音色列表…", IsOk: true)
                    : new SpeechChecklistItemVm("音色目录", "正在获取音色列表…", IsOk: false, IsWait: true, WaitText: "获取中");
            case DoubaoDirectoryState.Ready:
                return count > 0
                    ? new SpeechChecklistItemVm("音色目录", $"已获取 {count} 个音色", IsOk: true)
                    : new SpeechChecklistItemVm("音色目录", "没有符合条件的音色", IsOk: false, ActionText: "重试");
            case DoubaoDirectoryState.Failed:
            {
                string reason = string.IsNullOrEmpty(dir.FailureMessage) ? "请求失败，请稍后重试" : dir.FailureMessage;
                return dir.HasCache && count > 0
                    ? new SpeechChecklistItemVm("音色目录", $"更新失败：{reason}（仍使用上次缓存）", IsOk: true, ActionText: "重试")
                    : new SpeechChecklistItemVm("音色目录", $"获取失败：{reason}", IsOk: false, ActionText: "重试");
            }
            case DoubaoDirectoryState.Idle:
                return new SpeechChecklistItemVm("音色目录", "已保存密钥，尚未获取音色列表", IsOk: false, ActionText: "去刷新");
            case DoubaoDirectoryState.Unconfigured:
            default:
                return new SpeechChecklistItemVm(
                    "音色目录",
                    settings.HasDoubaoApiKey
                        ? "填写 AccessKey 与 SecretKey 并保存后自动获取"
                        : "保存 API Key 后自动获取",
                    IsOk: false,
                    IsWait: true,
                    WaitText: "待获取");
        }
    }

    /// <summary>两份密钥原文合成「已保存 · ****2d07 / ****9aB4」（只回显末 4 位）。</summary>
    private static string JoinSecretMasks(string? first, string? second)
    {
        static string Tail(string value) => value.Length <= 4 ? $"****{value}" : $"****{value[^4..]}";
        if (string.IsNullOrEmpty(first) || string.IsNullOrEmpty(second)) return "尚未填写";
        return $"已保存 · {Tail(first)} / {Tail(second)}";
    }

    // ---- 就绪态：书籍信息卡 ----

    public string SpeechBookTitle => BookTitle;

    public string SpeechBookChapter => ChapterTitle;

    public string SpeechBookMeta
        => CurrentPage is { } page
            ? $"第 {page.PageIndex + 1} / {page.PageCount} 页 · 全书 {ProgressPercent:0}%"
            : $"全书 {ProgressPercent:0}%";

    public double SpeechBookProgress => ProgressPercent;

    /// <summary>上次读到的位置（无阅读时间记录，只报页码）。</summary>
    public string SpeechLastReadText
        => CurrentPage is { } page ? $"上次读到：第 {page.PageIndex + 1} 页" : "上次读到：尚未开始";

    // ---- 播放中底注 ----

    public string SpeechPlayNote => IsCloudMode ? PlayNoteCloud : PlayNoteSystem;

    // ---- 命令 ----

    /// <summary>未配置态「去完成设置」/ 清单行「去填写」：打开设置 · 朗读设置（语音服务页签）。</summary>
    [RelayCommand]
    private void GoSpeechSettings() => _messenger.Send(new Messages.OpenDrawer(DrawerTab.Settings, "voice"));

    /// <summary>合成失败条「换一档」：打开设置 · 朗读设置 › 音色与缓存页签。</summary>
    [RelayCommand]
    private void ChangeSpeechTier() => _messenger.Send(new Messages.OpenDrawer(DrawerTab.Settings, "voices"));

    /// <summary>就绪态「切换为系统朗读」。</summary>
    [RelayCommand]
    private Task SwitchToSystemSpeechAsync()
        => _speechSettings?.SetModeAsync(TtsReadMode.System) ?? Task.CompletedTask;

    /// <summary>系统朗读说明卡「切换到 AI 分角色」。</summary>
    [RelayCommand]
    private Task SwitchToAiSpeechAsync()
        => _speechSettings?.SetModeAsync(TtsReadMode.Cloud) ?? Task.CompletedTask;

    /// <summary>就绪态 / 系统朗读态的主按钮「开始朗读」：复用原有启动路径（不改 <see cref="ToggleTtsCommand"/> 的错误语义）。</summary>
    [RelayCommand]
    private Task StartSpeechAsync()
    {
        if (_ttsActive || IsTtsActive) return Task.CompletedTask;
        return ToggleTtsAsync();
    }

    /// <summary>播放中控制条「结束」。</summary>
    [RelayCommand]
    private void StopSpeech()
    {
        if (_ttsActive || IsTtsActive) StopTts();
    }

    // ---- 通知 ----

    /// <summary>启动时建一次清单（构造末尾调用）。</summary>
    private void InitSpeechHome() => RebuildSpeechChecklist();

    partial void OnHasSpeechErrorChanged(bool value) => NotifySpeechHome();

    /// <summary>朗读进程、设置或进度变化后通知朗读页签的全部派生属性。</summary>
    private void NotifySpeechHome()
    {
        OnPropertyChanged(nameof(SpeechPhase));
        OnPropertyChanged(nameof(IsSpeechUnconfiguredView));
        OnPropertyChanged(nameof(IsSpeechReadyView));
        OnPropertyChanged(nameof(IsSpeechSystemView));
        OnPropertyChanged(nameof(IsSpeechPlayingView));
        OnPropertyChanged(nameof(SpeechPillText));
        OnPropertyChanged(nameof(IsSpeechPillOk));
        OnPropertyChanged(nameof(IsSpeechPillWarn));
        OnPropertyChanged(nameof(SpeechServiceTitle));
        OnPropertyChanged(nameof(SpeechServiceSubtitle));
        OnPropertyChanged(nameof(SpeechChecklistLeft));
        OnPropertyChanged(nameof(SpeechChecklistHead));
        OnPropertyChanged(nameof(SpeechBookTitle));
        OnPropertyChanged(nameof(SpeechBookChapter));
        OnPropertyChanged(nameof(SpeechBookMeta));
        OnPropertyChanged(nameof(SpeechBookProgress));
        OnPropertyChanged(nameof(SpeechLastReadText));
        OnPropertyChanged(nameof(SpeechPlayNote));
    }
}
