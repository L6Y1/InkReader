using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.Themes;
using InkReader.Core.Settings;

namespace InkReader.App.ViewModels.Settings;

/// <summary>朗读设置：语速。</summary>
public partial class TtsSettings : ObservableObject
{
    private readonly SettingsStore _store;
    private readonly TtsService _tts;
    private bool _initializing;

    public TtsSettings(SettingsStore store, TtsService tts)
    {
        _store = store;
        _tts = tts;
    }

    /// <summary>语速，-10（慢）到 10（快）。</summary>
    [ObservableProperty]
    private double _rate;

    public string RateText => Rate.ToString("0");

    partial void OnRateChanged(double value)
    {
        OnPropertyChanged(nameof(RateText));
        _tts.Rate = (int)value;
        if (_initializing) return;
        _store.SaveDetached(SettingsStore.KeyTtsRate, (int)value);
    }

    public void Load(double? rate)
    {
        _initializing = true;
        Rate = Math.Clamp(rate ?? 0, -10, 10);
        _initializing = false;
    }
}

/// <summary>
/// 设置抽屉的视图模型：设置首页（主题、字号、行距、字体）和二级面板的导航。
/// 二级面板是排版、朗读和点击区。
/// </summary>
public partial class SettingsViewModel : ObservableObject
{
    public const double MinFontSize = 14;
    public const double MaxFontSize = 26;

    /// <summary>行距的三个档位。</summary>
    private static readonly double[] SpacingTiers = [1.4, 1.7, 2.0];

    private readonly SettingsStore _store;
    private readonly IMessenger _messenger;
    private readonly SpeechSettingsStore? _speech;
    private bool _initializing;

    public SettingsViewModel(SettingsStore store, TtsService tts, IMessenger messenger,
        SpeechSettingsStore? speech = null)
    {
        _store = store;
        _messenger = messenger;
        _speech = speech;
        Typography = new TypographySettings(store);
        Running = new RunningHeadSettings(store);
        TapZones = new TapZonesSettings(store);
        Voice = new TtsSettings(store, tts);
        if (speech is not null) VoicePanel = new VoiceSettingsViewModel(speech, messenger);
        Themes = ReaderThemes.All.Select(t => new ThemeItemVm
        {
            Theme = t,
            ChipBrush = ChipBrush(t),
        }).ToList();
    }

    public TypographySettings Typography { get; }

    public RunningHeadSettings Running { get; }

    public TapZonesSettings TapZones { get; }

    public TtsSettings Voice { get; }

    /// <summary>设置 · 朗读（朗读方式 / 在线服务与密钥 / 默认音色 / 缓存）。</summary>
    public VoiceSettingsViewModel? VoicePanel { get; }

    public SpeechSettingsStore? SpeechSettings => _speech;

    public IReadOnlyList<ThemeItemVm> Themes { get; }

    public IReadOnlyList<FontOptionVm> Fonts { get; } = BodyFonts.All;

    /// <summary>字号、行距、缩进或字体发生了变化，版心需要重新排版。</summary>
    public event EventHandler? TypesettingChanged;

    public async Task LoadAsync()
    {
        var values = await _store.LoadAsync();
        Load(values);
    }

    public void Load(SettingsStore.Values values)
    {
        _initializing = true;
        try
        {
            string? themeName = values.Theme switch
            {
                "dark" => ReaderThemes.Night.Name,   // M3 遗留值迁移
                "light" => ReaderThemes.Paper.Name,
                _ => values.Theme,
            };
            Theme = ReaderThemes.Find(themeName);
            foreach (var item in Themes)
                item.IsSelected = ReferenceEquals(item.Theme, Theme);

            FontSize = values.FontSize is { } size ? Math.Clamp(size, MinFontSize, MaxFontSize) : 19;

            // 旧版本的自由值（如 1.2、2.2）吸附到三档中最接近的一档；
            // 正好落在两档之间时取低的一档（1.55 吸附到 1.4）：距离先按 6 位小数比较，
            // 避免浮点误差让结果随机落在 1.4 或 1.7 上
            double spacing = values.LineSpacing is { } s && s > 0 ? Math.Clamp(s, 1.2, 2.2) : 1.7;
            _lineSpacing = SpacingTiers.MinBy(t => (Math.Round(Math.Abs(t - spacing), 6), t))!;
            IsSpacingCompact = Math.Abs(_lineSpacing - 1.4) < 0.001;
            IsSpacingNormal = Math.Abs(_lineSpacing - 1.7) < 0.001;
            IsSpacingLoose = Math.Abs(_lineSpacing - 2.0) < 0.001;

            IndentEnabled = values.IndentChars != 0;

            MarkSelectedFont(Fonts[BodyFonts.IndexOf(values.FontFamily)]);
        }
        finally
        {
            _initializing = false;
        }

        ThemeService.Apply(Theme);
        OnPropertyChanged(string.Empty);
        RaiseTypesettingChanged();

        Running.Load(values.Running);
        TapZones.Load(TapZoneMap.FromStorage(values.TapZones));
        Voice.Load(values.TtsRate);
        Typography.Load(values.Typo);
        _speech?.Load(values);
        VoicePanel?.Reload();
    }

    // ---- 主题 ----

    [ObservableProperty]
    private ReaderTheme _theme = ReaderThemes.Paper;

    public string ThemeName => Theme.Name;

    partial void OnThemeChanged(ReaderTheme value)
    {
        ThemeService.Apply(value);
        OnPropertyChanged(nameof(ThemeName));
    }

    [RelayCommand]
    private void SelectTheme(ThemeItemVm? item)
    {
        if (item is null || item.Theme.Name == Theme.Name) return;
        SetTheme(item.Theme);
    }

    [RelayCommand]
    private void CycleTheme()
    {
        int index = ReaderThemes.All.ToList().FindIndex(t => t.Name == Theme.Name);
        SetTheme(ReaderThemes.All[(index + 1) % ReaderThemes.All.Count]);
    }

    private void SetTheme(ReaderTheme theme)
    {
        Theme = theme;
        foreach (var item in Themes)
            item.IsSelected = ReferenceEquals(item.Theme, theme);
        _store.SaveDetached(SettingsStore.KeyTheme, theme.Name);
        _messenger.Send(new Messages.Toast($"主题：{theme.Name}"));
    }

    /// <summary>色块 = 上下两段硬切渐变（62% 底色 / 38% 强调色）。</summary>
    private static LinearGradientBrush ChipBrush(ReaderTheme t)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0),
            EndPoint = new System.Windows.Point(0, 1),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };
        brush.GradientStops.Add(new GradientStop(t.Background, 0));
        brush.GradientStops.Add(new GradientStop(t.Background, 0.62));
        brush.GradientStops.Add(new GradientStop(t.Accent, 0.62));
        brush.GradientStops.Add(new GradientStop(t.Accent, 1));
        return brush;
    }

    /// <summary>走查探针：切换主题并同步色卡的选中状态，不保存、不提示。</summary>
    internal void PreviewTheme(ReaderTheme theme)
    {
        Theme = theme;
        foreach (var item in Themes)
            item.IsSelected = ReferenceEquals(item.Theme, theme);
    }

    // ---- 字号 ----

    [ObservableProperty]
    private double _fontSize = 19;

    public string FontSizeText => FontSize.ToString("0");

    partial void OnFontSizeChanged(double value)
    {
        OnPropertyChanged(nameof(FontSizeText));
        if (_initializing) return;
        _store.SaveLater(SettingsStore.KeyFontSize, value);
        RaiseTypesettingChanged();
    }

    [RelayCommand]
    private void IncreaseFont()
    {
        if (FontSize < MaxFontSize) FontSize += 1;
    }

    [RelayCommand]
    private void DecreaseFont()
    {
        if (FontSize > MinFontSize) FontSize -= 1;
    }

    // ---- 行距与缩进 ----

    private double _lineSpacing = 1.7;

    /// <summary>行距倍数，只有 1.4、1.7、2.0 三档。</summary>
    public double LineSpacing => _lineSpacing;

    [ObservableProperty] private bool _isSpacingCompact;
    [ObservableProperty] private bool _isSpacingNormal = true;
    [ObservableProperty] private bool _isSpacingLoose;

    partial void OnIsSpacingCompactChanged(bool value) => SetSpacing(value, 1.4);
    partial void OnIsSpacingNormalChanged(bool value) => SetSpacing(value, 1.7);
    partial void OnIsSpacingLooseChanged(bool value) => SetSpacing(value, 2.0);

    private void SetSpacing(bool selected, double value)
    {
        // 取消选中不改变行距：绑定的 RadioButton 分组会先给原来那一项写 false
        if (!selected) return;

        // 三档互斥由视图模型保证，不只依赖 RadioButton 的分组
        if (value != 1.4) IsSpacingCompact = false;
        if (value != 1.7) IsSpacingNormal = false;
        if (value != 2.0) IsSpacingLoose = false;

        if (_initializing || Math.Abs(_lineSpacing - value) < 0.001) return;
        _lineSpacing = value;
        OnPropertyChanged(nameof(LineSpacing));
        _store.SaveDetached(SettingsStore.KeyLineSpacing, value);
        RaiseTypesettingChanged();
    }

    [ObservableProperty]
    private bool _indentEnabled = true;

    partial void OnIndentEnabledChanged(bool value)
    {
        if (_initializing) return;
        _store.SaveDetached(SettingsStore.KeyIndent, value ? 2 : 0);
        RaiseTypesettingChanged();
    }

    /// <summary>段首缩进的字符数。</summary>
    public int IndentChars => IndentEnabled ? 2 : 0;

    // ---- 字体 ----

    [RelayCommand]
    private void SelectFont(FontOptionVm? font)
    {
        if (font is null || ReferenceEquals(font, SelectedFont)) return;
        MarkSelectedFont(font);
        _store.SaveDetached(SettingsStore.KeyFontFamily, font.Name);
        RaiseTypesettingChanged();
    }

    private FontOptionVm _selectedFont = BodyFonts.All[0];

    /// <summary>
    /// 当前使用的正文字体。设置读入之前是列表中的第一种（默认字体），
    /// 所以界面在启动期间读取它总是有效的。
    /// </summary>
    public FontOptionVm SelectedFont => _selectedFont;

    /// <summary>记住当前字体，并把字体列表里的选中标记移到它上面。</summary>
    private void MarkSelectedFont(FontOptionVm font)
    {
        _selectedFont = font;
        foreach (var f in Fonts)
            f.IsSelected = ReferenceEquals(f, font);
    }

    // ---- 二级面板导航 ----

    public enum Page { Home, Typography, Voice, TapZones }

    private Page _page = Page.Home;

    public bool IsHomeOpen => _page == Page.Home;
    public bool IsTypographyOpen => _page == Page.Typography;
    public bool IsVoiceOpen => _page == Page.Voice;
    public bool IsTapZonesOpen => _page == Page.TapZones;

    [RelayCommand] private void OpenTypography() => ShowPage(Page.Typography);
    [RelayCommand]
    private void OpenVoice() => OpenVoicePanel();

    /// <summary>
    /// 打开设置 · 朗读二级面板（设置首页入口与朗读页签「打开设置」共用）：
    /// 先刷新面板（朗读页签里可能刚改过音色），再触发豆包目录的自动检查（凭据齐全且缓存缺失 / 过期才拉取）。
    /// </summary>
    public void OpenVoicePanel()
    {
        VoicePanel?.Reload();
        ShowPage(Page.Voice);
        _ = _speech?.EnsureDoubaoCatalogFreshAsync();
    }

    [RelayCommand] private void OpenTapZones() => ShowPage(Page.TapZones);
    [RelayCommand] private void BackToHome() => ShowPage(Page.Home);

    /// <summary>切换页签时回到设置首页。</summary>
    public void CloseSubPage() => ShowPage(Page.Home);

    private void ShowPage(Page page)
    {
        if (_page == page) return;
        _page = page;
        OnPropertyChanged(nameof(IsHomeOpen));
        OnPropertyChanged(nameof(IsTypographyOpen));
        OnPropertyChanged(nameof(IsVoiceOpen));
        OnPropertyChanged(nameof(IsTapZonesOpen));
    }

    // ---- 恢复默认排版 ----

    [RelayCommand]
    private void RequestReset()
        => _messenger.Send(new Messages.Confirm(
            "恢复默认排版？",
            "页眉页脚、分隔线、正文边距、字体与间距的全部排版设置将恢复初始状态。",
            "恢复默认",
            () => _ = ResetToDefaultAsync()));

    /// <summary>
    /// 全部排版项恢复初始值（含正文字体、行距和缩进），并保存。字号、主题和语速不在恢复范围内。
    /// </summary>
    public async Task ResetToDefaultAsync()
    {
        _initializing = true;
        try
        {
            MarkSelectedFont(Fonts[0]);
            IsSpacingCompact = false;
            IsSpacingNormal = true;
            IsSpacingLoose = false;
            _lineSpacing = 1.7;
            IndentEnabled = true;
        }
        finally
        {
            _initializing = false;
        }

        await Typography.ResetToDefaultAsync();
        await Running.ResetToDefaultAsync();
        await _store.SaveAsync(SettingsStore.KeyLineSpacing, 1.7);
        await _store.SaveAsync(SettingsStore.KeyIndent, 2);
        await _store.SaveAsync(SettingsStore.KeyFontFamily, BodyFonts.All[0].Name);
        RaiseTypesettingChanged();
        _messenger.Send(new Messages.Toast("排版已恢复默认"));
    }

    private void RaiseTypesettingChanged()
    {
        OnPropertyChanged(nameof(SelectedFont));
        OnPropertyChanged(nameof(IndentChars));
        TypesettingChanged?.Invoke(this, EventArgs.Empty);
    }
}
