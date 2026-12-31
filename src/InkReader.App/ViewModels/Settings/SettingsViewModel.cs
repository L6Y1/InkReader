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
    public const double MinFontSize = 10;
    public const double MaxFontSize = 48;

    /// <summary>行距滑杆范围（0.1 步长，12–26 对应 1.2–2.6 倍；原型 v3.0 设置首页 · 常用）。</summary>
    public const double MinLineSpacing = 1.2;
    public const double MaxLineSpacing = 2.6;

    /// <summary>行距三档快捷值（与滑杆同源，选中时把滑杆拨到对应刻度）。</summary>
    private const double CompactSpacing = 1.4;
    private const double NormalSpacing = 1.7;
    private const double LooseSpacing = 2.0;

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
        Replacement = new ReplacementViewModel(store, messenger);
        Replacement.Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ReplacementRuleEditorViewModel.IsOpen) or "")
                OnPropertyChanged(nameof(IsReplacementEditorOpen));
        };
        Toc = new TocRulesViewModel(store, messenger);
        Toc.Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TocRuleEditorViewModel.IsOpen) or "")
                OnPropertyChanged(nameof(IsTocEditorOpen));
        };        if (speech is not null) VoicePanel = new VoiceSettingsViewModel(speech, messenger);
        FontManager = new FontManagerViewModel(
            store,
            messenger,
            Fonts,
            () => _selectedFont,
            ApplySelectedFont);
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

    /// <summary>设置 · 目录规则（全局 / 本书规则、当前书命中统计与规则编辑）。</summary>
    public TocRulesViewModel Toc { get; }

    /// <summary>设置 · 替换净化（原正文净化：全局 / 本书规则、确认、本书统计、候选水印）。</summary>
    public ReplacementViewModel Replacement { get; }

    /// <summary>设置 · 朗读（朗读方式 / 在线服务与密钥 / 默认音色 / 缓存）。</summary>
    public VoiceSettingsViewModel? VoicePanel { get; }

    public SpeechSettingsStore? SpeechSettings => _speech;

    public IReadOnlyList<ThemeItemVm> Themes { get; }

    public IReadOnlyList<FontOptionVm> Fonts { get; } = BodyFonts.All;

    /// <summary>正文字体设置与本地导入弹窗视图模型。</summary>
    public FontManagerViewModel FontManager { get; }

    /// <summary>当前正文字体是否为非内置预设（已导入或系统字体）。</summary>
    public bool IsCustomActiveFont => _selectedFont.Source != FontSourceKind.Preset;

    /// <summary>字号、行距、缩进或字体发生了变化，版心需要重新排版。</summary>
    public event EventHandler? TypesettingChanged;

    public async Task LoadAsync()
    {
        var values = await _store.LoadAsync();
        Load(values);
        await Replacement.LoadAsync();
        await Toc.LoadAsync();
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

            // 行距改为连续滑杆（1.2–2.6 倍，0.1 步长，规范 v3.0）：旧值 clamp 后保留，
            // 不再吸附三档；三档按钮只是把滑杆拨到 1.4 / 1.7 / 2.0 的快捷值
            double spacing = values.LineSpacing is { } s && s > 0 ? Math.Clamp(s, MinLineSpacing, MaxLineSpacing) : NormalSpacing;
            _lineSpacing = Math.Round(spacing, 1);
            SyncSpacingFlags();

            LoadIndentMode(values.IndentChars);

            FontManager.LoadCustomFonts(values.CustomFonts);
            var resolvedFont = FontManager.FindFontBySettingName(values.FontFamily) ?? Fonts[0];
            MarkSelectedFont(resolvedFont);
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

    /// <summary>字号显示值：带单位（原型 v3.0「19 px」）。</summary>
    public string FontSizeText => FontSize.ToString("0") + " px";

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

    private double _lineSpacing = NormalSpacing;

    /// <summary>行距倍数（1.2–2.6，0.1 步长）。设置首页滑杆与排版「紧凑 / 标准 / 宽松」同源。</summary>
    public double LineSpacing => _lineSpacing;

    /// <summary>设置首页行距滑杆的刻度（12–26，对应 1.2–2.6 倍）。</summary>
    public int LineSpacingSlider
    {
        get => (int)Math.Round(_lineSpacing * 10);
        set => SetLineSpacing(value / 10.0, debounce: true);
    }

    /// <summary>行距数值文本（原型 v3.0「1.7 倍」）。</summary>
    public string LineSpacingText => _lineSpacing.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " 倍";

    [ObservableProperty] private bool _isSpacingCompact;
    [ObservableProperty] private bool _isSpacingNormal = true;
    [ObservableProperty] private bool _isSpacingLoose;

    private bool _syncingSpacing;

    partial void OnIsSpacingCompactChanged(bool value) => SetSpacing(value, CompactSpacing);
    partial void OnIsSpacingNormalChanged(bool value) => SetSpacing(value, NormalSpacing);
    partial void OnIsSpacingLooseChanged(bool value) => SetSpacing(value, LooseSpacing);

    private void SetSpacing(bool selected, double value)
    {
        // 取消选中不改变行距：绑定的 RadioButton 分组会先给原来那一项写 false
        if (!selected || _syncingSpacing) return;
        SetLineSpacing(value, debounce: false);
    }

    /// <summary>
    /// 改行距（唯一入口）：夹到 [1.2, 2.6] 并按 0.1 取整；同步三档选中标记与滑杆；
    /// 滑杆拖动走防抖保存，点三档立即保存。
    /// </summary>
    public void SetLineSpacing(double value, bool debounce)
    {
        double next = Math.Round(Math.Clamp(value, MinLineSpacing, MaxLineSpacing), 1);
        bool changed = Math.Abs(_lineSpacing - next) > 0.0005;
        _lineSpacing = next;
        _syncingSpacing = true;
        try
        {
            IsSpacingCompact = Math.Abs(next - CompactSpacing) < 0.001;
            IsSpacingNormal = Math.Abs(next - NormalSpacing) < 0.001;
            IsSpacingLoose = Math.Abs(next - LooseSpacing) < 0.001;
        }
        finally
        {
            _syncingSpacing = false;
        }
        OnPropertyChanged(nameof(LineSpacing));
        OnPropertyChanged(nameof(LineSpacingSlider));
        OnPropertyChanged(nameof(LineSpacingText));
        if (_initializing || !changed) return;
        if (debounce) _store.SaveLater(SettingsStore.KeyLineSpacing, next);
        else _store.SaveDetached(SettingsStore.KeyLineSpacing, next);
        RaiseTypesettingChanged();
    }

    private void SyncSpacingFlags()
    {
        IsSpacingCompact = Math.Abs(_lineSpacing - CompactSpacing) < 0.001;
        IsSpacingNormal = Math.Abs(_lineSpacing - NormalSpacing) < 0.001;
        IsSpacingLoose = Math.Abs(_lineSpacing - LooseSpacing) < 0.001;
    }

    private ParagraphIndentMode _indentMode = ParagraphIndentMode.UniformTwoChars;
    private bool _syncingIndent;

    /// <summary>段首缩进方式：统一 2 字（默认）或保持原文缩进。</summary>
    public ParagraphIndentMode IndentMode => _indentMode;

    [ObservableProperty] private bool _isIndentUniform = true;
    [ObservableProperty] private bool _isIndentSource;

    /// <summary>段落卡底部的当前方式说明。</summary>
    public string IndentModeHint => _indentMode == ParagraphIndentMode.Source
        ? "按 TXT 原文自带的空白缩进渲染，不额外添加缩进"
        : "忽略原文段首空白，每段首行统一缩进 2 个字";

    partial void OnIsIndentUniformChanged(bool value) => SetIndentMode(value, ParagraphIndentMode.UniformTwoChars);
    partial void OnIsIndentSourceChanged(bool value) => SetIndentMode(value, ParagraphIndentMode.Source);

    /// <summary>读入存储值（2 / 非 0 / 缺失 = 统一 2 字，0 = 保持原文），不保存、不触发重排。</summary>
    private void LoadIndentMode(int? stored)
    {
        _indentMode = ParagraphIndent.FromStoredChars(stored);
        SyncIndentFlags();
    }

    private void SetIndentMode(bool selected, ParagraphIndentMode mode)
    {
        // 取消选中不改变方式：同组的 RadioButton 会先给原来那一项写 false
        if (!selected || _syncingIndent) return;
        if (_indentMode == mode) return;
        _indentMode = mode;
        SyncIndentFlags();
        OnPropertyChanged(nameof(IndentMode));
        OnPropertyChanged(nameof(IndentModeHint));
        if (_initializing) return;
        _store.SaveDetached(SettingsStore.KeyIndent, ParagraphIndent.ToStoredChars(mode));
        RaiseTypesettingChanged();
    }

    private void SyncIndentFlags()
    {
        _syncingIndent = true;
        try
        {
            IsIndentUniform = _indentMode == ParagraphIndentMode.UniformTwoChars;
            IsIndentSource = _indentMode == ParagraphIndentMode.Source;
        }
        finally
        {
            _syncingIndent = false;
        }
    }

    // ---- 字体 ----

    [RelayCommand]
    private void OpenFontManager() => FontManager.Open();

    [RelayCommand]
    private void SelectFont(FontOptionVm? font) => ApplySelectedFont(font);

    private void ApplySelectedFont(FontOptionVm? font)
    {
        if (font is null || ReferenceEquals(font, SelectedFont) || font.Name == SelectedFont.Name) return;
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
            f.IsSelected = ReferenceEquals(f, font) || f.Name == font.Name;
        FontManager.SyncSelection(font);
        OnPropertyChanged(nameof(SelectedFont));
        OnPropertyChanged(nameof(IsCustomActiveFont));
    }

    // ---- 二级面板导航 ----

    public enum Page { Home, Typography, Voice, TapZones, Toc, Replacement }

    /// <summary>设置 · 朗读设置的二级页签（规范 v2.9 决策 4·B：语音服务 / 音色与缓存）。</summary>
    public enum VoiceTab { Service, Voices }

    private Page _page = Page.Home;

    public bool IsHomeOpen => _page == Page.Home;
    public bool IsTypographyOpen => _page == Page.Typography;
    public bool IsVoiceOpen => _page == Page.Voice;
    public bool IsTapZonesOpen => _page == Page.TapZones;
    public bool IsTocOpen => _page == Page.Toc;
    public bool IsReplacementOpen => _page == Page.Replacement;

    /// <summary>目录规则的三级规则编辑视图正在显示（Esc 先退到规则列表）。</summary>
    public bool IsTocEditorOpen => _page == Page.Toc && Toc.IsOpenEditor;

    /// <summary>替换净化的三级规则编辑视图正在显示（Esc 先退到规则列表）。</summary>
    public bool IsReplacementEditorOpen => _page == Page.Replacement && Replacement.IsOpenEditor;

    [RelayCommand] private void OpenTypography() => ShowPage(Page.Typography);
    [RelayCommand]
    private void OpenVoice() => OpenVoicePanel();

    /// <summary>打开目录规则二级面板（进入时总是回到规则列表，不保留上次打开的编辑视图）。</summary>
    [RelayCommand]
    private void OpenToc()
    {
        if (Toc.IsOpenEditor) Toc.Editor.Close();
        ShowPage(Page.Toc);
    }

    /// <summary>打开替换净化二级面板（进入时总是回到规则列表，不保留上次打开的编辑视图）。</summary>
    [RelayCommand]
    private void OpenReplacement()
    {
        if (Replacement.IsOpenEditor) Replacement.Editor.Close();
        ShowPage(Page.Replacement);
    }

    /// <summary>
    /// 打开设置 · 朗读二级面板（设置首页入口与朗读页签「打开设置」共用）：
    /// 先刷新面板（朗读页签里可能刚改过音色），再触发豆包目录的自动检查（凭据齐全且缓存缺失 / 过期才拉取）。
    /// </summary>
    public void OpenVoicePanel(VoiceTab tab = VoiceTab.Service)
    {
        SelectVoiceTab(tab);
        VoicePanel?.Reload();
        ShowPage(Page.Voice);
        _ = _speech?.EnsureDoubaoCatalogFreshAsync();
    }

    [RelayCommand] private void OpenTapZones() => ShowPage(Page.TapZones);

    /// <summary>返回条：目录规则 / 替换净化在规则编辑打开时先回规则列表（不直接回设置首页）。</summary>
    [RelayCommand]
    private void BackToHome()
    {
        if (_page == Page.Toc && Toc.HandleEditorBack()) return;
        if (_page == Page.Replacement && Replacement.HandleEditorBack()) return;
        ShowPage(Page.Home);
    }

    // ---- 朗读设置二级页签（语音服务 / 音色与缓存，规范 v2.9 决策 4·B） ----

    private VoiceTab _voiceTab = VoiceTab.Service;
    private bool _syncingVoiceTab;

    [ObservableProperty] private bool _isVoiceServiceTab = true;
    [ObservableProperty] private bool _isVoiceVoicesTab;

    partial void OnIsVoiceServiceTabChanged(bool value) => OnVoiceTabToggled(value, VoiceTab.Service);
    partial void OnIsVoiceVoicesTabChanged(bool value) => OnVoiceTabToggled(value, VoiceTab.Voices);

    private void OnVoiceTabToggled(bool selected, VoiceTab tab)
    {
        // 取消选中不处理：同组的 RadioButton 会先给原来那一项写 false
        if (!selected || _syncingVoiceTab) return;
        _voiceTab = tab;
    }

    /// <summary>切换朗读设置的二级页签（只改呈现，不落库）。</summary>
    public void SelectVoiceTab(VoiceTab tab)
    {
        if (_voiceTab == tab) return;
        _voiceTab = tab;
        _syncingVoiceTab = true;
        try
        {
            IsVoiceServiceTab = tab == VoiceTab.Service;
            IsVoiceVoicesTab = tab == VoiceTab.Voices;
        }
        finally
        {
            _syncingVoiceTab = false;
        }
    }

    /// <summary>切换页签时回到设置首页（规则编辑区打开时一并收起，不弹确认框）。</summary>
    public void CloseSubPage()
    {
        if (_page == Page.Toc && Toc.IsOpenEditor) Toc.Editor.Close();
        if (_page == Page.Replacement && Replacement.IsOpenEditor) Replacement.Editor.Close();
        ShowPage(Page.Home);
    }

    /// <summary>
    /// Esc 分级退出的设置段：目录规则 / 替换净化的规则编辑打开时退到规则列表（可能弹「放弃未保存的修改？」）。
    /// 返回 true 表示已处理，调用方不要再关二级面板。
    /// </summary>
    public bool HandleEscape()
    {
        if (_page == Page.Toc && Toc.IsOpenEditor)
        {
            Toc.Editor.RequestClose();
            return true;
        }
        if (_page == Page.Replacement && Replacement.IsOpenEditor)
        {
            Replacement.Editor.RequestClose();
            return true;
        }
        return false;
    }

    private void ShowPage(Page page)
    {
        if (_page == page) return;
        _page = page;
        OnPropertyChanged(nameof(IsHomeOpen));
        OnPropertyChanged(nameof(IsTypographyOpen));
        OnPropertyChanged(nameof(IsVoiceOpen));
        OnPropertyChanged(nameof(IsTapZonesOpen));
        OnPropertyChanged(nameof(IsTocOpen));
        OnPropertyChanged(nameof(IsReplacementOpen));
        OnPropertyChanged(nameof(IsTocEditorOpen));
        OnPropertyChanged(nameof(IsReplacementEditorOpen));
    }

    // ---- 恢复默认排版 ----

    [RelayCommand]
    private void RequestReset()
        => _messenger.Send(new Messages.Confirm(
            "恢复默认排版？",
            "字号、行距、正文字体、段落间距，以及页眉页脚、分隔线与正文边距将恢复初始状态。",
            "恢复默认",
            () => _ = ResetToDefaultAsync()));

    /// <summary>
    /// 全部排版项恢复初始值（含字号 19、正文字体、行距和缩进），并保存。主题和语速不在恢复范围内。
    /// </summary>
    public async Task ResetToDefaultAsync()
    {
        _initializing = true;
        try
        {
            MarkSelectedFont(Fonts[0]);
            FontSize = 19;
            _lineSpacing = NormalSpacing;
            SyncSpacingFlags();
            _indentMode = ParagraphIndentMode.UniformTwoChars;
            SyncIndentFlags();
            OnPropertyChanged(nameof(LineSpacing));
            OnPropertyChanged(nameof(LineSpacingSlider));
            OnPropertyChanged(nameof(LineSpacingText));
            OnPropertyChanged(nameof(IndentMode));
            OnPropertyChanged(nameof(IndentModeHint));
        }
        finally
        {
            _initializing = false;
        }

        await Typography.ResetToDefaultAsync();
        await Running.ResetToDefaultAsync();
        await _store.SaveAsync(SettingsStore.KeyFontSize, 19.0);
        await _store.SaveAsync(SettingsStore.KeyLineSpacing, NormalSpacing);
        await _store.SaveAsync(SettingsStore.KeyIndent, ParagraphIndent.UniformChars);
        await _store.SaveAsync(SettingsStore.KeyFontFamily, BodyFonts.All[0].Name);
        RaiseTypesettingChanged();
        _messenger.Send(new Messages.Toast("排版已恢复默认"));
    }

    private void RaiseTypesettingChanged()
    {
        OnPropertyChanged(nameof(SelectedFont));
        OnPropertyChanged(nameof(IsCustomActiveFont));
        OnPropertyChanged(nameof(IndentMode));
        OnPropertyChanged(nameof(IndentModeHint));
        TypesettingChanged?.Invoke(this, EventArgs.Empty);
    }
}
