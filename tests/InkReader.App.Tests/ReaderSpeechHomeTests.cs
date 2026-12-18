using System.Text;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.Core.Settings;
using InkReader.Speech.Doubao;
using InkReader.Speech.Tencent;

namespace InkReader.App.Tests;

/// <summary>
/// 朗读页签四态（规范 v2.9 决策 1A / UI-01 / UI-04）：未配置（配置清单）/ 就绪未开始 / 系统朗读未开始 / 播放中。
/// 只测阅读页视图模型的派生状态与命令，不联网、不播放。
/// </summary>
public sealed class ReaderSpeechHomeTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();
    private SpeechSettingsStore? _speech;

    private async Task<(ReaderViewModel Reader, SpeechSettingsStore Speech)> CreateAsync()
    {
        var store = _host.CreateStore();
        var values = await store.LoadAsync();
        _speech = new SpeechSettingsStore(store, _host.Library);
        _speech.Load(values);
        var settings = new SettingsViewModel(store, new TtsService(), _host.Messenger, _speech);
        var reader = new ReaderViewModel(_host.Library, settings, new TtsService(), _host.Messenger, _speech);
        string path = Path.Combine(_host.Dir, "朗读四态书.txt");
        File.WriteAllText(path, "第一章 启程\n山雨欲来时，薄雾漫过渡口。\n他抽着烟，没说话。\n", new UTF8Encoding(false));
        await reader.OpenBookAsync(path);
        await reader.SetPagerSpecAsync(TestHost.Spec());
        return (reader, _speech);
    }

    [Fact]
    public async Task 默认系统朗读落在系统未开始态()
    {
        var (reader, _) = await CreateAsync();

        Assert.Equal(SpeechHomePhase.System, reader.SpeechPhase);
        Assert.True(reader.IsSpeechSystemView);
        Assert.False(reader.IsSpeechUnconfiguredView);
        Assert.False(reader.IsSpeechReadyView);
        Assert.False(reader.IsSpeechPlayingView);
        Assert.Equal("未开始", reader.SpeechPillText);
        Assert.False(reader.IsSpeechPillOk);
        Assert.False(reader.IsSpeechPillWarn);
        Assert.Equal("系统朗读", reader.SpeechServiceTitle);
        Assert.Equal("使用系统自带语音，无需配置", reader.SpeechServiceSubtitle);
        Assert.Equal("系统朗读使用整页单一音色，不区分角色；切换到 AI 分角色后可按角色指定音色。", reader.SpeechPlayNote);
    }

    [Fact]
    public async Task AI分角色缺配置时列出清单并随保存密钥转为就绪()
    {
        var (reader, speech) = await CreateAsync();
        await speech.SetModeAsync(TtsReadMode.Cloud);

        // 腾讯云未填密钥：未配置态，清单一项，主按钮是去完成设置而非开始朗读
        Assert.Equal(SpeechHomePhase.Unconfigured, reader.SpeechPhase);
        Assert.True(reader.IsSpeechUnconfiguredView);
        Assert.Equal("待配置", reader.SpeechPillText);
        Assert.True(reader.IsSpeechPillWarn);
        Assert.False(reader.IsSpeechPillOk);
        Assert.Equal("AI 分角色 · 腾讯云", reader.SpeechServiceTitle);
        Assert.Equal("还需要 1 项配置才能开始", reader.SpeechServiceSubtitle);
        Assert.Equal(1, reader.SpeechChecklistLeft);
        Assert.Equal("开始前还差 1 项", reader.SpeechChecklistHead);
        var item = Assert.Single(reader.SpeechChecklist);
        Assert.Equal("SecretId / SecretKey", item.Title);
        Assert.False(item.IsOk);
        Assert.Equal("尚未填写", item.Subtitle);
        Assert.Equal("去填写", item.ActionText);
        Assert.True(item.HasAction);
        Assert.False(item.HasWaitText);
        Assert.True(item.IsWarnDot);
        Assert.False(item.IsOkDot);
        Assert.False(item.IsMuteDot);

        // 未配置态直接触发开始（旧入口）：仍走原有错误路径，不启动播放
        await reader.StartSpeechCommand.ExecuteAsync(null);
        Assert.False(reader.IsTtsActive);
        Assert.True(reader.HasSpeechError);
        Assert.True(reader.SpeechErrorCanOpenSettings);
        Assert.Equal(SpeechHomePhase.Unconfigured, reader.SpeechPhase);

        // 保存腾讯云密钥：清单刷新为完成，进入就绪态
        await speech.SetTencentSecretAsync("id-1234", "key-5678");
        Assert.Equal(SpeechHomePhase.Ready, reader.SpeechPhase);
        Assert.True(reader.IsSpeechReadyView);
        Assert.Equal("已就绪", reader.SpeechPillText);
        Assert.True(reader.IsSpeechPillOk);
        Assert.False(reader.IsSpeechPillWarn);
        Assert.Equal("AI 分角色 · 腾讯云", reader.SpeechServiceTitle);
        Assert.Equal("超自然 2.0 · 23 个音色可用 · 默认音色已设置", reader.SpeechServiceSubtitle);
        Assert.Equal(0, reader.SpeechChecklistLeft);
        var done = Assert.Single(reader.SpeechChecklist);
        Assert.True(done.IsOk);
        Assert.Equal("已保存 · ****1234 / ****5678", done.Subtitle);
        Assert.False(done.HasAction);
        Assert.True(done.IsOkDot);
        Assert.False(done.IsWarnDot);

        // 书籍信息卡：当前书、当前页、进度与上次读到
        Assert.Equal(reader.BookTitle, reader.SpeechBookTitle);
        Assert.Equal(reader.ChapterTitle, reader.SpeechBookChapter);
        Assert.Equal($"第 1 / {reader.CurrentPage!.PageCount} 页 · 全书 {reader.ProgressPercent:0}%", reader.SpeechBookMeta);
        Assert.Equal(reader.ProgressPercent, reader.SpeechBookProgress);
        Assert.Equal("上次读到：第 1 页", reader.SpeechLastReadText);
        Assert.Equal("点按角色行或「换音色」可更换音色；图钉用于固定或取消固定，最多固定 8 个角色。", reader.SpeechPlayNote);
    }

    [Fact]
    public async Task 豆包平台清单按APIKey与目录状态逐项给出()
    {
        var (reader, speech) = await CreateAsync();
        await speech.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        await speech.SetModeAsync(TtsReadMode.Cloud);

        Assert.Equal(SpeechHomePhase.Unconfigured, reader.SpeechPhase);
        Assert.Equal("AI 分角色 · 豆包 3.0", reader.SpeechServiceTitle);
        Assert.Equal("还需要 2 项配置才能开始", reader.SpeechServiceSubtitle);
        Assert.Equal(2, reader.SpeechChecklistLeft);
        Assert.Equal("开始前还差 2 项", reader.SpeechChecklistHead);
        Assert.Equal(2, reader.SpeechChecklist.Count);

        var key = reader.SpeechChecklist[0];
        Assert.Equal("API Key", key.Title);
        Assert.False(key.IsOk);
        Assert.Equal("尚未填写", key.Subtitle);
        Assert.Equal("去填写", key.ActionText);
        Assert.True(key.IsWarnDot);

        var dir = reader.SpeechChecklist[1];
        Assert.Equal("音色目录", dir.Title);
        Assert.False(dir.IsOk);
        Assert.Equal("保存 API Key 后自动获取", dir.Subtitle);
        Assert.Equal("待获取", dir.WaitText);
        Assert.True(dir.HasWaitText);
        Assert.False(dir.HasAction);
        Assert.True(dir.IsMuteDot);
        Assert.False(dir.IsWarnDot);

        // 只保存 API Key（未填 AccessKey / SecretKey，不触发拉取）
        await speech.SetDoubaoSecretAsync("key-7c3e", null, null);
        Assert.Equal(SpeechHomePhase.Unconfigured, reader.SpeechPhase);
        Assert.Equal(1, reader.SpeechChecklistLeft);
        Assert.Equal("开始前还差 1 项", reader.SpeechChecklistHead);
        Assert.Equal("还需要 1 项配置才能开始", reader.SpeechServiceSubtitle);
        var keySaved = reader.SpeechChecklist[0];
        Assert.True(keySaved.IsOk);
        Assert.Equal("已保存 · ****7c3e", keySaved.Subtitle);
        Assert.False(keySaved.HasAction);
        var dirWaiting = reader.SpeechChecklist[1];
        Assert.False(dirWaiting.IsOk);
        Assert.Equal("填写 AccessKey 与 SecretKey 并保存后自动获取", dirWaiting.Subtitle);
        Assert.Equal("待获取", dirWaiting.WaitText);
        Assert.True(dirWaiting.IsMuteDot);
    }

    [Fact]
    public async Task 播放中徽标与副行随朗读状态变化()
    {
        var (reader, speech) = await CreateAsync();
        await speech.SetModeAsync(TtsReadMode.Cloud);
        await speech.SetTencentSecretAsync("id-1234", "key-5678");
        int pageNo = reader.CurrentPage!.PageIndex + 1;

        // AI 分角色播放中：第 N 页 · 第 2 / 4 段 · 约剩 8 分钟
        reader.IsTtsActive = true;
        reader.TtsLineIndex = 1;
        reader.TtsLineCount = 4;

        Assert.Equal(SpeechHomePhase.Playing, reader.SpeechPhase);
        Assert.True(reader.IsSpeechPlayingView);
        Assert.Equal("正在朗读", reader.SpeechPillText);
        Assert.True(reader.IsSpeechPillOk);
        Assert.False(reader.IsSpeechPillWarn);
        Assert.Equal("AI 分角色 · 腾讯云", reader.SpeechServiceTitle);
        Assert.Equal($"第 {pageNo} 页 · 第 2 / 4 段 · 约剩 8 分钟", reader.SpeechServiceSubtitle);

        // 暂停：徽标回到中性
        reader.IsTtsPaused = true;
        Assert.Equal("已暂停", reader.SpeechPillText);
        Assert.False(reader.IsSpeechPillOk);
        Assert.False(reader.IsSpeechPillWarn);

        // 报错（合成失败 / 额度用尽）：徽标转 warn
        reader.HasSpeechError = true;
        Assert.Equal("合成失败", reader.SpeechPillText);
        Assert.True(reader.IsSpeechPillWarn);
        Assert.False(reader.IsSpeechPillOk);

        // 分析中：仍在播放中态，徽标「正在分析」
        reader.HasSpeechError = false;
        reader.IsTtsPaused = false;
        reader.IsAnalyzingSpeech = true;
        Assert.Equal("正在分析", reader.SpeechPillText);
        Assert.True(reader.IsSpeechPillOk);
        reader.IsAnalyzingSpeech = false;

        // 停止后回到就绪态
        reader.IsTtsActive = false;
        reader.TtsLineCount = 0;
        Assert.Equal(SpeechHomePhase.Ready, reader.SpeechPhase);
        Assert.Equal("已就绪", reader.SpeechPillText);

        // 系统朗读播放中：整页单一音色，副行不带剩余分钟
        await speech.SetModeAsync(TtsReadMode.System);
        reader.IsTtsActive = true;
        Assert.Equal(SpeechHomePhase.Playing, reader.SpeechPhase);
        Assert.Equal("系统朗读", reader.SpeechServiceTitle);
        Assert.Equal($"第 {pageNo} 页 · 整页单一音色", reader.SpeechServiceSubtitle);
        Assert.Equal("系统朗读中", reader.SpeechPillText);
        Assert.True(reader.IsSpeechPillOk);
        Assert.Equal("系统朗读使用整页单一音色，不区分角色；切换到 AI 分角色后可按角色指定音色。", reader.SpeechPlayNote);
    }

    [Theory]
    [InlineData(4, 1, 8)]
    [InlineData(4, 0, 10)]
    [InlineData(4, 3, 3)]
    [InlineData(0, 0, 1)]
    public void 剩余分钟按每段约2_6分钟估算且至少1分钟(int count, int index, int expected)
        => Assert.Equal(expected, ReaderViewModel.EstimateRemainMinutes(count, index));

    [Fact]
    public async Task 命令在朗读方式间切换并发送抽屉导航消息()
    {
        var (reader, speech) = await CreateAsync();
        await speech.SetModeAsync(TtsReadMode.Cloud);

        reader.GoSpeechSettingsCommand.Execute(null);
        Assert.Equal(new Messages.OpenDrawer(DrawerTab.Settings, "voice"), _host.Drawers.Last());

        reader.ChangeSpeechTierCommand.Execute(null);
        Assert.Equal(new Messages.OpenDrawer(DrawerTab.Settings, "voices"), _host.Drawers.Last());

        // 系统朗读说明卡「切换到 AI 分角色」/ 就绪态「切换为系统朗读」
        await reader.SwitchToAiSpeechCommand.ExecuteAsync(null);
        Assert.Equal(TtsReadMode.Cloud, speech.Mode);
        Assert.True(reader.IsCloudMode);

        await reader.SwitchToSystemSpeechCommand.ExecuteAsync(null);
        Assert.Equal(TtsReadMode.System, speech.Mode);
        Assert.False(reader.IsCloudMode);
        Assert.Equal(SpeechHomePhase.System, reader.SpeechPhase);

        // 播放中「结束」：停止朗读回到系统未开始态
        reader.IsTtsActive = true;
        Assert.Equal(SpeechHomePhase.Playing, reader.SpeechPhase);
        reader.StopSpeechCommand.Execute(null);
        Assert.False(reader.IsTtsActive);
        Assert.Equal(SpeechHomePhase.System, reader.SpeechPhase);

        // 已处于播放态时「开始朗读」不重复启动
        reader.IsTtsActive = true;
        await reader.StartSpeechCommand.ExecuteAsync(null);
        Assert.True(reader.IsTtsActive);
        reader.IsTtsActive = false;
    }

    public void Dispose() => _host.Dispose();
}
