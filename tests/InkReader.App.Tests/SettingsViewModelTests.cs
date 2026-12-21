using InkReader.App.Services;
using InkReader.App.Themes;
using InkReader.App.ViewModels.Settings;
using InkReader.Core.Settings;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>设置抽屉的视图模型：读入迁移、三档行距、字号边界、主题和二级页面的切换。</summary>
public sealed class SettingsViewModelTests : IDisposable
{
    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();
    private readonly TtsService _tts = new();

    private SettingsViewModel Create()
    {
        var settings = new SettingsViewModel(_host.CreateStore(), _tts, _host.Messenger);
        settings.Load(new SettingsStore.Values());
        return settings;
    }

    private static SettingsStore.Values Values(
        string? theme = null, double? fontSize = null, double? lineSpacing = null,
        int? indent = null, string? font = null, int? ttsRate = null)
        => new()
        {
            Theme = theme,
            FontSize = fontSize,
            LineSpacing = lineSpacing,
            IndentChars = indent,
            FontFamily = font,
            TtsRate = ttsRate,
        };

    [Theory]
    [InlineData("dark", "夜间")]
    [InlineData("light", "纸白")]
    [InlineData(null, "纸白")]
    [InlineData("不存在的主题", "纸白")]
    public void Load_MapsLegacyAndUnknownThemeNames(string? stored, string expected)
    {
        var settings = Create();

        settings.Load(Values(theme: stored));

        Assert.Equal(expected, settings.Theme.Name);
        Assert.Equal(expected, settings.ThemeName);
        Assert.Single(settings.Themes, t => t.IsSelected);
        Assert.Same(settings.Theme, settings.Themes.Single(t => t.IsSelected).Theme);
    }

    [Theory]
    [InlineData(99.0, 26.0)]
    [InlineData(5.0, 14.0)]
    [InlineData(21.0, 21.0)]
    [InlineData(null, 19.0)]
    public void Load_ClampsFontSize(double? stored, double expected)
    {
        var settings = Create();
        settings.Load(Values(fontSize: stored));
        Assert.Equal(expected, settings.FontSize);
        Assert.Equal($"{expected:0} px", settings.FontSizeText);
    }

    [Theory]
    [InlineData(1.2, 1.2)]
    [InlineData(1.3, 1.3)]
    [InlineData(1.54, 1.5)]
    [InlineData(1.6, 1.6)]
    [InlineData(1.8, 1.8)]
    [InlineData(1.9, 1.9)]
    [InlineData(2.2, 2.2)]
    [InlineData(1.0, 1.2)]
    [InlineData(3.0, 2.6)]
    [InlineData(null, 1.7)]
    public void Load_ClampsAndRoundsLineSpacing(double? stored, double expected)
    {
        var settings = Create();
        settings.Load(Values(lineSpacing: stored));

        Assert.Equal(expected, settings.LineSpacing, 6);
        Assert.Equal(expected is 1.4, settings.IsSpacingCompact);
        Assert.Equal(expected is 1.7, settings.IsSpacingNormal);
        Assert.Equal(expected is 2.0, settings.IsSpacingLoose);
        Assert.Equal($"{expected:0.0} 倍", settings.LineSpacingText);
        Assert.Equal((int)Math.Round(expected * 10), settings.LineSpacingSlider);
    }

    [Fact]
    public void LineSpacingSlider_MapsContinuouslyAndTierButtonsAreShortcuts()
    {
        var settings = Create();

        // 滑杆 21 → 2.1 倍：连续值，不吸附到 2.0，三档快捷按钮均不选中
        settings.LineSpacingSlider = 21;
        Assert.Equal(2.1, settings.LineSpacing, 6);
        Assert.Equal("2.1 倍", settings.LineSpacingText);
        Assert.False(settings.IsSpacingCompact);
        Assert.False(settings.IsSpacingNormal);
        Assert.False(settings.IsSpacingLoose);

        // 恰为 1.4 / 1.7 / 2.0 时对应快捷档才高亮
        settings.LineSpacingSlider = 14;
        Assert.True(settings.IsSpacingCompact);
        settings.LineSpacingSlider = 17;
        Assert.True(settings.IsSpacingNormal);
        settings.LineSpacingSlider = 20;
        Assert.True(settings.IsSpacingLoose);

        // 快捷按钮仍把行距直接设到档位值
        settings.IsSpacingCompact = true;
        Assert.Equal(1.4, settings.LineSpacing, 6);
    }

    [Theory]
    [InlineData(2, ParagraphIndentMode.UniformTwoChars)]
    [InlineData(4, ParagraphIndentMode.UniformTwoChars)]
    [InlineData(null, ParagraphIndentMode.UniformTwoChars)]
    [InlineData(0, ParagraphIndentMode.Source)]
    public void Load_IndentModeFromStoredChars(int? stored, ParagraphIndentMode expected)
    {
        var settings = Create();
        settings.Load(Values(indent: stored));
        Assert.Equal(expected, settings.IndentMode);
        Assert.Equal(expected == ParagraphIndentMode.UniformTwoChars, settings.IsIndentUniform);
        Assert.Equal(expected == ParagraphIndentMode.Source, settings.IsIndentSource);
        Assert.False(string.IsNullOrWhiteSpace(settings.IndentModeHint));
    }

    [Fact]
    public void IndentRadios_AreMutuallyExclusiveAndNotify()
    {
        var settings = Create();
        int changes = 0;
        settings.TypesettingChanged += (_, _) => changes++;
        Assert.True(settings.IsIndentUniform);
        Assert.False(settings.IsIndentSource);

        settings.IsIndentSource = true;
        Assert.Equal(ParagraphIndentMode.Source, settings.IndentMode);
        Assert.True(settings.IsIndentSource);
        Assert.False(settings.IsIndentUniform);
        Assert.Equal(1, changes);
        Assert.Contains("原文", settings.IndentModeHint);

        // 绑定把原来选中的那一项写成 false：缩进方式不应因此改变
        settings.IsIndentUniform = false;
        Assert.Equal(ParagraphIndentMode.Source, settings.IndentMode);
        Assert.Equal(1, changes);

        settings.IsIndentUniform = true;
        Assert.Equal(ParagraphIndentMode.UniformTwoChars, settings.IndentMode);
        Assert.True(settings.IsIndentUniform);
        Assert.False(settings.IsIndentSource);
        Assert.Equal(2, changes);
        Assert.Contains("2 个字", settings.IndentModeHint);
    }

    [Fact]
    public async Task IndentMode_IsPersistedAsChars()
    {
        var settings = Create();

        settings.IsIndentSource = true;
        bool savedSource = await _host.WaitUntilAsync(async () =>
            await _host.Library.GetSettingAsync<int>(SettingsStore.KeyIndent) == 0);
        Assert.True(savedSource, "保持原文缩进应保存为 0");

        settings.IsIndentUniform = true;
        bool savedUniform = await _host.WaitUntilAsync(async () =>
            await _host.Library.GetSettingAsync<int>(SettingsStore.KeyIndent) == 2);
        Assert.True(savedUniform, "统一 2 字缩进应保存为 2");
    }

    [Theory]
    [InlineData(-3, -3)]
    [InlineData(15, 10)]
    [InlineData(-15, -10)]
    [InlineData(null, 0)]
    public void Load_ClampsTtsRate(int? stored, int expected)
    {
        var settings = Create();
        settings.Load(Values(ttsRate: stored));
        Assert.Equal(expected, settings.Voice.Rate);
        Assert.Equal((int)expected, _tts.Rate);
    }

    [Fact]
    public void Load_KnownFont_SelectsItUnknownFontFallsBackToFirst()
    {
        var settings = Create();
        string second = settings.Fonts[1].Name;

        settings.Load(Values(font: second));
        Assert.Same(settings.Fonts[1], settings.SelectedFont);
        Assert.Single(settings.Fonts, f => f.IsSelected);

        settings.Load(Values(font: "不存在的字体"));
        Assert.Same(settings.Fonts[0], settings.SelectedFont);
    }

    [Fact]
    public void BeforeLoad_SelectedFontIsTheDefaultAndNothingIsSaved()
    {
        // 视图在设置读入完成之前就会读取当前字体（BUG-02）
        var settings = new SettingsViewModel(_host.CreateStore(), _tts, _host.Messenger);

        Assert.Same(settings.Fonts[0], settings.SelectedFont);
    }

    [Fact]
    public void IncreaseFontCommand_StopsAtMaximum()
    {
        var settings = Create();
        settings.Load(Values(fontSize: SettingsViewModel.MaxFontSize - 1));

        settings.IncreaseFontCommand.Execute(null);
        Assert.Equal(SettingsViewModel.MaxFontSize, settings.FontSize);

        settings.IncreaseFontCommand.Execute(null);
        Assert.Equal(SettingsViewModel.MaxFontSize, settings.FontSize);
    }

    [Fact]
    public void DecreaseFontCommand_StopsAtMinimum()
    {
        var settings = Create();
        settings.Load(Values(fontSize: SettingsViewModel.MinFontSize + 1));

        settings.DecreaseFontCommand.Execute(null);
        Assert.Equal(SettingsViewModel.MinFontSize, settings.FontSize);

        settings.DecreaseFontCommand.Execute(null);
        Assert.Equal(SettingsViewModel.MinFontSize, settings.FontSize);
    }

    [Fact]
    public void IncreaseFontCommand_SavesDebouncedAndRaisesTypesettingChanged()
    {
        var settings = Create();
        int changes = 0;
        settings.TypesettingChanged += (_, _) => changes++;

        settings.IncreaseFontCommand.Execute(null);

        Assert.Equal(20, settings.FontSize);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task FontSizeChange_IsSavedAfterTheDebounce()
    {
        var settings = Create();
        settings.FontSize = 22;

        bool saved = await _host.WaitUntilAsync(async () =>
            await _host.Library.GetSettingAsync<double>(SettingsStore.KeyFontSize) == 22.0);

        Assert.True(saved, "字号应在防抖延迟后写库");
    }

    [Fact]
    public void SpacingRadios_AreMutuallyExclusive()
    {
        var settings = Create();
        Assert.True(settings.IsSpacingNormal);

        settings.IsSpacingLoose = true;

        Assert.Equal(2.0, settings.LineSpacing, 6);
        Assert.False(settings.IsSpacingNormal);
        Assert.False(settings.IsSpacingCompact);

        // 绑定把原来选中的那一项写成 false：行距不应因此改变
        settings.IsSpacingNormal = false;
        Assert.Equal(2.0, settings.LineSpacing, 6);

        settings.IsSpacingCompact = true;
        Assert.Equal(1.4, settings.LineSpacing, 6);
    }

    [Fact]
    public void SelectFontCommand_MarksOneFontAndRaisesTypesettingChanged()
    {
        var settings = Create();
        int changes = 0;
        settings.TypesettingChanged += (_, _) => changes++;
        var target = settings.Fonts[2];

        settings.SelectFontCommand.Execute(target);

        Assert.Same(target, settings.SelectedFont);
        Assert.Single(settings.Fonts, f => f.IsSelected);
        Assert.Equal(1, changes);

        // 再点一次当前字体：不变、不重排
        settings.SelectFontCommand.Execute(target);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task SelectThemeCommand_SwitchesThemeSavesAndToasts()
    {
        var settings = Create();
        var night = settings.Themes.Single(t => t.Theme == ReaderThemes.Night);

        settings.SelectThemeCommand.Execute(night);

        Assert.Same(ReaderThemes.Night, settings.Theme);
        Assert.True(night.IsSelected);
        Assert.Single(settings.Themes, t => t.IsSelected);
        Assert.Contains("主题：夜间", _host.Toasts);

        bool saved = await _host.WaitUntilAsync(async () =>
            await _host.Library.GetSettingAsync<string>(SettingsStore.KeyTheme) == "夜间");
        Assert.True(saved, "主题应保存到数据库");
    }

    [Fact]
    public void CycleThemeCommand_MovesToTheNextTheme()
    {
        var settings = Create();
        int count = ReaderThemes.All.Count;
        int start = ReaderThemes.All.ToList().IndexOf(settings.Theme);

        settings.CycleThemeCommand.Execute(null);

        Assert.Same(ReaderThemes.All[(start + 1) % count], settings.Theme);
        Assert.Contains(_host.Toasts, t => t.StartsWith("主题："));
    }

    [Fact]
    public void SubPages_OpenAndReturnHome()
    {
        var settings = Create();
        Assert.True(settings.IsHomeOpen);

        settings.OpenTypographyCommand.Execute(null);
        Assert.True(settings.IsTypographyOpen);
        Assert.False(settings.IsHomeOpen);

        settings.OpenVoiceCommand.Execute(null);
        Assert.True(settings.IsVoiceOpen);
        Assert.False(settings.IsTypographyOpen);

        settings.OpenTapZonesCommand.Execute(null);
        Assert.True(settings.IsTapZonesOpen);
        Assert.False(settings.IsVoiceOpen);

        settings.BackToHomeCommand.Execute(null);
        Assert.True(settings.IsHomeOpen);
        Assert.False(settings.IsTapZonesOpen);
    }

    [Fact]
    public void CloseSubPage_ReturnsToHome()
    {
        var settings = Create();
        settings.OpenVoiceCommand.Execute(null);

        settings.CloseSubPage();

        Assert.True(settings.IsHomeOpen);
    }

    [Fact]
    public async Task ResetToDefaultAsync_RestoresTypographyAndNotifies()
    {
        var settings = Create();
        settings.Load(Values(fontSize: 25, lineSpacing: 2.0, indent: 0, font: settings.Fonts[1].Name));
        await _host.Library.SaveSettingAsync(SettingsStore.KeyLineSpacing, 2.0);

        await settings.ResetToDefaultAsync();

        Assert.Equal(1.7, settings.LineSpacing, 6);
        Assert.True(settings.IsSpacingNormal);
        Assert.Equal(ParagraphIndentMode.UniformTwoChars, settings.IndentMode);
        Assert.True(settings.IsIndentUniform);
        Assert.False(settings.IsIndentSource);
        Assert.Same(settings.Fonts[0], settings.SelectedFont);
        Assert.Equal(19, settings.FontSize);   // 字号也随「恢复默认」回到初始值 19
        Assert.Equal("19 px", settings.FontSizeText);
        Assert.Equal(1.7, await _host.Library.GetSettingAsync<double>(SettingsStore.KeyLineSpacing));
        Assert.Equal(19.0, await _host.Library.GetSettingAsync<double>(SettingsStore.KeyFontSize));
        Assert.Equal(2, await _host.Library.GetSettingAsync<int>(SettingsStore.KeyIndent));
        Assert.Contains("排版已恢复默认", _host.Toasts);
    }

    [Fact]
    public async Task LoadAsync_WithEmptyDatabase_ProducesDefaults()
    {
        var settings = new SettingsViewModel(_host.CreateStore(), _tts, _host.Messenger);
        await settings.LoadAsync();

        Assert.Same(ReaderThemes.Paper, settings.Theme);
        Assert.Equal(19, settings.FontSize);
        Assert.Equal(1.7, settings.LineSpacing, 6);
        Assert.Equal(ParagraphIndentMode.UniformTwoChars, settings.IndentMode);
        Assert.True(settings.IsIndentUniform);
        Assert.Same(settings.Fonts[0], settings.SelectedFont);
    }

    public void Dispose()
    {
        _tts.Dispose();
        _host.Dispose();
    }
}
