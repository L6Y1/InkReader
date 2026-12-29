using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.Core.Settings;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>
/// 设置面板的界面状态（规范 v2.9 / v3.0）：
/// 朗读设置二级页签（语音服务 / 音色与缓存）的切换与抽屉直达、页眉页脚「显示」开关与内容模式分离、
/// 默认音色槽的手风琴与派生文案。
/// </summary>
public sealed class SettingsPanelsTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();
    private readonly TtsService _tts = new();

    private SpeechSettingsStore CreateSpeechStore()
    {
        var store = _host.CreateStore();
        var speech = new SpeechSettingsStore(store, _host.Library);
        speech.Load(new SettingsStore.Values());
        return speech;
    }

    // ---- 朗读设置二级页签 ----

    [Fact]
    public void 朗读设置默认在语音服务页签且可切换到音色与缓存()
    {
        var settings = new SettingsViewModel(_host.CreateStore(), _tts, _host.Messenger, CreateSpeechStore());
        settings.Load(new SettingsStore.Values());
        Assert.NotNull(settings.VoicePanel);

        Assert.True(settings.IsVoiceServiceTab);
        Assert.False(settings.IsVoiceVoicesTab);

        settings.OpenVoicePanel(SettingsViewModel.VoiceTab.Voices);
        Assert.True(settings.IsVoiceOpen);
        Assert.False(settings.IsVoiceServiceTab);
        Assert.True(settings.IsVoiceVoicesTab);

        // 再点一次同页签是幂等的
        settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Voices);
        Assert.True(settings.IsVoiceVoicesTab);

        settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Service);
        Assert.True(settings.IsVoiceServiceTab);
        Assert.False(settings.IsVoiceVoicesTab);

        // 默认参数回到语音服务
        settings.OpenVoicePanel(SettingsViewModel.VoiceTab.Voices);
        settings.OpenVoicePanel();
        Assert.True(settings.IsVoiceOpen);
        Assert.True(settings.IsVoiceServiceTab);
        Assert.False(settings.IsVoiceVoicesTab);
    }

    [Fact]
    public void 二级页签选择只改呈现不改变当前页面()
    {
        var settings = new SettingsViewModel(_host.CreateStore(), _tts, _host.Messenger, CreateSpeechStore());
        settings.Load(new SettingsStore.Values());

        settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Voices);
        Assert.True(settings.IsHomeOpen);
        Assert.False(settings.IsVoiceOpen);
        Assert.True(settings.IsVoiceVoicesTab);

        settings.CloseSubPage();
        Assert.True(settings.IsHomeOpen);
        // 关闭二级面板不清空已选页签
        Assert.True(settings.IsVoiceVoicesTab);
    }

    [Fact]
    public async Task 抽屉导航voice与voices直达对应二级页签()
    {
        var store = _host.CreateStore();
        var speech = new SpeechSettingsStore(store, _host.Library);
        var shell = new ShellViewModel(_host.Library, store, _tts, speech, new NoopDialog(), _host.Messenger);
        await shell.InitializeAsync();

        _host.Messenger.Send(new Messages.OpenDrawer(DrawerTab.Settings, "voices"));
        Assert.True(shell.IsDrawerOpen);
        Assert.True(shell.IsSettingsTab);
        Assert.True(shell.Settings.IsVoiceOpen);
        Assert.True(shell.Settings.IsVoiceVoicesTab);
        Assert.False(shell.Settings.IsVoiceServiceTab);

        _host.Messenger.Send(new Messages.OpenDrawer(DrawerTab.Settings, "voice"));
        Assert.True(shell.Settings.IsVoiceOpen);
        Assert.True(shell.Settings.IsVoiceServiceTab);
        Assert.False(shell.Settings.IsVoiceVoicesTab);

        // 显式进入设置但没指定二级面板：回到设置首页
        _host.Messenger.Send(new Messages.OpenDrawer(DrawerTab.Settings));
        Assert.True(shell.Settings.IsHomeOpen);
        Assert.False(shell.Settings.IsVoiceOpen);
    }

    // ---- 页眉页脚：显示开关与内容模式分离 ----

    [Fact]
    public void 关闭页眉显示会隐藏但记住原内容模式并在再打开时恢复()
    {
        var heads = new RunningHeadSettings(_host.CreateStore());
        heads.Load(RunningHeadFoot.Default
            .WithHead(RunningHeadMode.Custom)
            .WithHeadCustom("第 {page} 页 · {book}")
            .WithFoot(RunningFootMode.PageOnly));

        Assert.True(heads.IsHeadShown);
        Assert.False(heads.IsHeadHidden);
        Assert.True(heads.IsHeadCustomMode);
        Assert.Equal(RunningHeadMode.Custom, heads.Model.Head);

        // 关闭「显示」：整块隐藏，但内容模式与自定义模板都记得
        heads.IsHeadShown = false;
        Assert.True(heads.IsHeadHidden);
        Assert.Equal(RunningHeadMode.Hidden, heads.Model.Head);
        Assert.True(heads.IsHeadCustomMode);
        Assert.True(heads.IsHeadCustom);
        Assert.Equal("第 {page} 页 · {book}", heads.Model.HeadCustom);
        Assert.Equal(RunningFootMode.PageOnly, heads.Model.Foot);

        // 再打开：回到原来的自定义模式
        heads.IsHeadShown = true;
        Assert.False(heads.IsHeadHidden);
        Assert.Equal(RunningHeadMode.Custom, heads.Model.Head);
        Assert.True(heads.IsHeadCustomMode);

        // 旧口径 IsHeadHidden 仍等价于显示开关取反
        heads.IsHeadHidden = true;
        Assert.False(heads.IsHeadShown);
        Assert.Equal(RunningHeadMode.Hidden, heads.Model.Head);
        heads.IsHeadHidden = false;
        Assert.True(heads.IsHeadShown);
        Assert.Equal(RunningHeadMode.Custom, heads.Model.Head);
    }

    [Fact]
    public void 隐藏期间切换内容模式只记住选择不改写隐藏状态()
    {
        var heads = new RunningHeadSettings(_host.CreateStore());
        heads.Load(RunningHeadFoot.Default.WithFoot(RunningFootMode.PageAndProgress));

        heads.IsFootShown = false;
        Assert.Equal(RunningFootMode.Hidden, heads.Model.Foot);
        Assert.False(heads.IsFootShown);

        // 隐藏期间点「仅页码」：模型仍是隐藏，选择被记住，选中态立即反映
        heads.IsFootPageOnly = true;
        Assert.Equal(RunningFootMode.Hidden, heads.Model.Foot);
        Assert.True(heads.IsFootPageOnly);
        Assert.False(heads.IsFootPageAndProgress);
        Assert.True(heads.IsFootCustomMode == false);

        // 重新显示后落到刚选的模式
        heads.IsFootShown = true;
        Assert.Equal(RunningFootMode.PageOnly, heads.Model.Foot);
        Assert.True(heads.IsFootPageOnly);

        // 页眉同理：隐藏期间点自定义，显示后进入自定义
        heads.IsHeadShown = false;
        heads.IsHeadCustom = true;
        Assert.Equal(RunningHeadMode.Hidden, heads.Model.Head);
        Assert.True(heads.IsHeadCustomMode);
        heads.IsHeadShown = true;
        Assert.Equal(RunningHeadMode.Custom, heads.Model.Head);
    }

    [Fact]
    public async Task 页眉页脚字号单选互斥且恢复默认会重新显示()
    {
        var heads = new RunningHeadSettings(_host.CreateStore());
        heads.Load(RunningHeadFoot.Default.WithHead(RunningHeadMode.Hidden).WithFoot(RunningFootMode.Hidden));
        Assert.False(heads.IsHeadShown);
        Assert.False(heads.IsFootShown);

        heads.IsSize12 = true;
        Assert.True(heads.IsSize12);
        Assert.False(heads.IsSize11);
        Assert.False(heads.IsSize10);
        Assert.Equal(12, heads.Model.FontSize);

        await heads.ResetToDefaultAsync();
        Assert.True(heads.IsHeadShown);
        Assert.True(heads.IsFootShown);
        Assert.Equal(RunningHeadMode.Chapter, heads.Model.Head);
        Assert.Equal(RunningFootMode.PageAndProgress, heads.Model.Foot);
        Assert.Equal(RunningHeadFoot.DefaultFontSize, heads.Model.FontSize);
    }

    // ---- 默认音色槽（音色与缓存页签） ----

    [Fact]
    public void 默认音色槽同一时间只展开一个并在收起后复位缓存提示()
    {
        var speech = CreateSpeechStore();
        var panel = new VoiceSettingsViewModel(speech, _host.Messenger);
        panel.Reload();

        Assert.False(panel.HasExpandedSlot);
        Assert.All(panel.DefaultSlots, s => Assert.False(s.IsExpanded));
        var first = panel.DefaultSlots[0];
        var second = panel.DefaultSlots[1];
        Assert.True(first.IsEnabled);
        Assert.NotEmpty(first.VoiceName);

        panel.ToggleDefaultVoicePickerCommand.Execute(first);
        Assert.True(panel.HasExpandedSlot);
        Assert.True(first.IsExpanded);
        Assert.True(first.ChevronUp);
        Assert.NotNull(panel.ExpandedSlot);
        // 槽内是紧凑形态：不显示档位胶囊与档位说明
        Assert.False(first.Picker.ShowTierSummary);

        // 展开另一行：上一行自动收起
        panel.ToggleDefaultVoicePickerCommand.Execute(second);
        Assert.True(panel.HasExpandedSlot);
        Assert.False(first.IsExpanded);
        Assert.False(first.ChevronUp);
        Assert.True(second.IsExpanded);
        Assert.Same(second, panel.ExpandedSlot);

        // 再点同一行收起
        panel.ToggleDefaultVoicePickerCommand.Execute(second);
        Assert.False(panel.HasExpandedSlot);
        Assert.False(second.IsExpanded);
        Assert.Null(panel.ExpandedSlot);
    }

    [Fact]
    public void 缓存卡副行与槽底部文案随状态更新()
    {
        var speech = CreateSpeechStore();
        var panel = new VoiceSettingsViewModel(speech, _host.Messenger);
        panel.Reload();

        // Reload 会立即量一次缓存大小；再点刷新仍是同一副行格式
        Assert.StartsWith("已用 ", panel.CacheSummaryText);
        panel.RefreshCacheSizeCommand.Execute(null);
        Assert.StartsWith("已用 ", panel.CacheSummaryText);
        Assert.EndsWith(" · 清空后需重新合成", panel.CacheSummaryText);
        Assert.DoesNotContain("计算中", panel.CacheSummaryText);

        var slot = panel.DefaultSlots[0];
        Assert.Equal($"已选 {slot.VoiceName} · 点击任意一行即可切换", slot.FootText);
        var notes = new List<string?>();
        slot.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DefaultVoiceSlotVm.FootText)) notes.Add(slot.FootText);
        };
        slot.VoiceName = "测试音色";
        Assert.Equal("已选 测试音色 · 点击任意一行即可切换", slot.FootText);
        Assert.Single(notes);
    }

    private sealed class NoopDialog : IDialogService
    {
        public IReadOnlyList<string> PickTxtFiles() => [];
    }

    public void Dispose() => _host.Dispose();
}
