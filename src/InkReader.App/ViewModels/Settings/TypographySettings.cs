using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkReader.App.Services;
using InkReader.Core.Settings;
using Typography = InkReader.Core.Settings.Typography;

namespace InkReader.App.ViewModels.Settings;

/// <summary>正文字体的可选方案。Name 是保存到设置中的值，Stack 供渲染使用。</summary>
public static class BodyFonts
{
    public static readonly InkReader.App.ViewModels.FontOptionVm[] All =
    [
        new() { Name = "LXGW WenKai", Stack = "LXGW WenKai, KaiTi, STKaiti, serif", DisplayName = "霞鹜文楷" },
        new() { Name = "KaiTi", Stack = "KaiTi, STKaiti, serif", DisplayName = "楷体" },
        new() { Name = "SimSun", Stack = "SimSun, Source Han Serif SC, STSong, serif", DisplayName = "宋体" },
        new() { Name = "Microsoft YaHei UI", Stack = "Microsoft YaHei UI, system-ui, sans-serif", DisplayName = "微软雅黑" },
        new() { Name = "DengXian", Stack = "DengXian, system-ui, sans-serif", DisplayName = "等线" },
    ];

    public static int IndexOf(string? name)
    {
        int index = Array.FindIndex(All, f => f.Name == name);
        return index < 0 ? 0 : index;
    }
}

/// <summary>
/// 排版二级面板中的版面设置：对齐、页眉页脚边距、分隔线、正文边距、字距、段距、字重。
/// 每个属性的变化立即作用到界面；滑块类的值在停止变化后保存。
/// </summary>
public partial class TypographySettings : ObservableObject
{
    private readonly SettingsStore _store;
    private bool _initializing;

    public TypographySettings(SettingsStore store) => _store = store;

    /// <summary>当前的排版设置。启动时由 <see cref="Load"/> 填入。</summary>
    public Typography Model { get; } = new();

    public void Load(Typography model)
    {
        _initializing = true;
        try
        {
            var m = model;
            HeadAlign = m.HeadAlign;
            FootAlign = m.FootAlign;
            HeadMt = m.HeadMt;
            HeadMb = m.HeadMb;
            FootMt = m.FootMt;
            FootMb = m.FootMb;
            HeadDivider = m.HeadDivider;
            HeadLen = m.HeadLen;
            HeadMl = m.HeadMl;
            HeadMr = m.HeadMr;
            FootDivider = m.FootDivider;
            FootLen = m.FootLen;
            FootMl = m.FootMl;
            FootMr = m.FootMr;
            BodyMt = m.BodyMt;
            BodyMb = m.BodyMb;
            BodyMl = m.BodyMl;
            BodyMr = m.BodyMr;
            LetterSpacing = m.LetterSpacing;
            ParaSpacing = m.ParaSpacing;
            FontWeight = m.FontWeight;
            IsWeight300 = m.FontWeight == 300;
            IsWeight400 = m.FontWeight == 400;
            IsWeight500 = m.FontWeight == 500;
            IsWeight600 = m.FontWeight == 600;
        }
        finally
        {
            _initializing = false;
        }
        OnPropertyChanged(string.Empty);
    }

    /// <summary>恢复默认值并保存全部排版设置。</summary>
    public async Task ResetToDefaultAsync()
    {
        var fresh = new Typography();
        CopyInto(Model, fresh);
        Load(fresh);
        await _store.SaveTypographyAsync(Model);
    }

    private static void CopyInto(Typography target, Typography source)
    {
        target.HeadAlign = source.HeadAlign;
        target.FootAlign = source.FootAlign;
        target.HeadMt = source.HeadMt;
        target.HeadMb = source.HeadMb;
        target.FootMt = source.FootMt;
        target.FootMb = source.FootMb;
        target.HeadDivider = source.HeadDivider;
        target.HeadLen = source.HeadLen;
        target.HeadMl = source.HeadMl;
        target.HeadMr = source.HeadMr;
        target.FootDivider = source.FootDivider;
        target.FootLen = source.FootLen;
        target.FootMl = source.FootMl;
        target.FootMr = source.FootMr;
        target.BodyMt = source.BodyMt;
        target.BodyMb = source.BodyMb;
        target.BodyMl = source.BodyMl;
        target.BodyMr = source.BodyMr;
        target.LetterSpacing = source.LetterSpacing;
        target.ParaSpacing = source.ParaSpacing;
        target.FontWeight = source.FontWeight;
    }

    // ---- 对齐 ----

    [ObservableProperty] private HeadAlign _headAlign;
    [ObservableProperty] private FootAlign _footAlign;

    [ObservableProperty] private bool _isHeadLeft;
    [ObservableProperty] private bool _isHeadCenter;
    [ObservableProperty] private bool _isHeadRight;

    partial void OnIsHeadLeftChanged(bool value) => SetHeadAlign(value, HeadAlign.Left);
    partial void OnIsHeadCenterChanged(bool value) => SetHeadAlign(value, HeadAlign.Center);
    partial void OnIsHeadRightChanged(bool value) => SetHeadAlign(value, HeadAlign.Right);

    private void SetHeadAlign(bool selected, HeadAlign align)
    {
        if (!selected || _initializing || Model.HeadAlign == align) return;
        Model.HeadAlign = align;
        _store.SaveDetached(Typography.KeyHeadAlign, Typography.ToId(align));
    }

    [ObservableProperty] private bool _isFootSplit;
    [ObservableProperty] private bool _isFootLeft;
    [ObservableProperty] private bool _isFootCenter;
    [ObservableProperty] private bool _isFootRight;

    partial void OnIsFootSplitChanged(bool value) => SetFootAlign(value, FootAlign.Split);
    partial void OnIsFootLeftChanged(bool value) => SetFootAlign(value, FootAlign.Left);
    partial void OnIsFootCenterChanged(bool value) => SetFootAlign(value, FootAlign.Center);
    partial void OnIsFootRightChanged(bool value) => SetFootAlign(value, FootAlign.Right);

    private void SetFootAlign(bool selected, FootAlign align)
    {
        if (!selected || _initializing || Model.FootAlign == align) return;
        Model.FootAlign = align;
        _store.SaveDetached(Typography.KeyFootAlign, Typography.ToId(align));
    }

    // ---- 页眉页脚边距与分隔线 ----

    [ObservableProperty] private double _headMt;
    [ObservableProperty] private double _headMb;
    [ObservableProperty] private double _footMt;
    [ObservableProperty] private double _footMb;

    partial void OnHeadMtChanged(double value) => ApplyWhole(Typography.KeyHeadMt, v => Model.HeadMt = v, value);
    partial void OnHeadMbChanged(double value) => ApplyWhole(Typography.KeyHeadMb, v => Model.HeadMb = v, value);
    partial void OnFootMtChanged(double value) => ApplyWhole(Typography.KeyFootMt, v => Model.FootMt = v, value);
    partial void OnFootMbChanged(double value) => ApplyWhole(Typography.KeyFootMb, v => Model.FootMb = v, value);

    [ObservableProperty] private bool _headDivider;
    [ObservableProperty] private bool _footDivider;

    partial void OnHeadDividerChanged(bool value) => ApplyDivider(Typography.KeyHeadDivider, v => Model.HeadDivider = v, value);
    partial void OnFootDividerChanged(bool value) => ApplyDivider(Typography.KeyFootDivider, v => Model.FootDivider = v, value);

    [ObservableProperty] private double _headLen;
    [ObservableProperty] private double _headMl;
    [ObservableProperty] private double _headMr;
    [ObservableProperty] private double _footLen;
    [ObservableProperty] private double _footMl;
    [ObservableProperty] private double _footMr;

    partial void OnHeadLenChanged(double value) => ApplyWhole(Typography.KeyHeadLen, v => Model.HeadLen = v, value);
    partial void OnHeadMlChanged(double value) => ApplyWhole(Typography.KeyHeadMl, v => Model.HeadMl = v, value);
    partial void OnHeadMrChanged(double value) => ApplyWhole(Typography.KeyHeadMr, v => Model.HeadMr = v, value);
    partial void OnFootLenChanged(double value) => ApplyWhole(Typography.KeyFootLen, v => Model.FootLen = v, value);
    partial void OnFootMlChanged(double value) => ApplyWhole(Typography.KeyFootMl, v => Model.FootMl = v, value);
    partial void OnFootMrChanged(double value) => ApplyWhole(Typography.KeyFootMr, v => Model.FootMr = v, value);

    // ---- 正文边距、字距、段距、字重 ----

    [ObservableProperty] private double _bodyMt;
    [ObservableProperty] private double _bodyMb;
    [ObservableProperty] private double _bodyMl;
    [ObservableProperty] private double _bodyMr;

    partial void OnBodyMtChanged(double value) => ApplyWhole(Typography.KeyBodyMt, v => Model.BodyMt = v, value);
    partial void OnBodyMbChanged(double value) => ApplyWhole(Typography.KeyBodyMb, v => Model.BodyMb = v, value);
    partial void OnBodyMlChanged(double value) => ApplyWhole(Typography.KeyBodyMl, v => Model.BodyMl = v, value);
    partial void OnBodyMrChanged(double value) => ApplyWhole(Typography.KeyBodyMr, v => Model.BodyMr = v, value);

    [ObservableProperty] private double _letterSpacing;
    [ObservableProperty] private double _paraSpacing;

    partial void OnLetterSpacingChanged(double value)
        => ApplyDecimal(Typography.KeyLetterSpacing, v => Model.LetterSpacing = v, value);
    partial void OnParaSpacingChanged(double value)
        => ApplyDecimal(Typography.KeyParaSpacing, v => Model.ParaSpacing = v, value);

    [ObservableProperty] private int _fontWeight;

    partial void OnFontWeightChanged(int value)
    {
        if (_initializing) return;
        Model.FontWeight = value;
        _store.SaveDetached(Typography.KeyFontWeight, SettingsStore.FormatWhole(value));
        OnPropertyChanged(nameof(IsWeight300));
        OnPropertyChanged(nameof(IsWeight400));
        OnPropertyChanged(nameof(IsWeight500));
        OnPropertyChanged(nameof(IsWeight600));
    }

    [ObservableProperty] private bool _isWeight300;
    [ObservableProperty] private bool _isWeight400;
    [ObservableProperty] private bool _isWeight500;
    [ObservableProperty] private bool _isWeight600;

    partial void OnIsWeight300Changed(bool value) => SetWeight(value, 300);
    partial void OnIsWeight400Changed(bool value) => SetWeight(value, 400);
    partial void OnIsWeight500Changed(bool value) => SetWeight(value, 500);
    partial void OnIsWeight600Changed(bool value) => SetWeight(value, 600);

    private void SetWeight(bool selected, int weight)
    {
        if (!selected || _initializing || Model.FontWeight == weight) return;
        FontWeight = weight;
    }

    // ---- 保存 ----

    /// <summary>整数滑块：取整后写入模型，停止变化后保存。</summary>
    private void ApplyWhole(string key, Action<double> assign, double value)
    {
        if (_initializing) return;
        double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        assign(rounded);
        _store.SaveLater(key, SettingsStore.FormatWhole(rounded));
    }

    /// <summary>两位小数滑块：写入模型，停止变化后保存。</summary>
    private void ApplyDecimal(string key, Action<double> assign, double value)
    {
        if (_initializing) return;
        double rounded = Math.Round(value, 2);
        assign(rounded);
        _store.SaveLater(key, SettingsStore.FormatDecimal(rounded));
    }

    /// <summary>分隔线显隐：立即保存。</summary>
    private void ApplyDivider(string key, Action<bool> assign, bool value)
    {
        if (_initializing) return;
        assign(value);
        _store.SaveDetached(key, value ? "1" : "0");
    }
}

/// <summary>
/// 页眉页脚：显示内容、字号和自定义模板。界面通过 <see cref="Model"/> 读取当前设置。
/// </summary>
public partial class RunningHeadSettings : ObservableObject
{
    private readonly SettingsStore _store;
    private bool _initializing;

    /// <summary>关闭「显示」时记住的内容模式（决策 2·B：显示开关与内容模式分离，隐藏期间保留原内容）。</summary>
    private RunningHeadMode _headContent = RunningHeadMode.Chapter;
    private RunningFootMode _footContent = RunningFootMode.PageAndProgress;

    public RunningHeadSettings(SettingsStore store) => _store = store;

    public RunningHeadFoot Model { get; private set; } = RunningHeadFoot.Default;

    public void Load(RunningHeadFoot model)
    {
        _initializing = true;
        try
        {
            _headContent = model.Head == RunningHeadMode.Hidden ? RunningHeadMode.Chapter : model.Head;
            _footContent = model.Foot == RunningFootMode.Hidden ? RunningFootMode.PageAndProgress : model.Foot;
            IsHeadShown = model.Head != RunningHeadMode.Hidden;
            IsFootShown = model.Foot != RunningFootMode.Hidden;
            IsHeadChapter = _headContent == RunningHeadMode.Chapter;
            IsHeadBookChapter = _headContent == RunningHeadMode.BookAndChapter;
            IsHeadCustom = _headContent == RunningHeadMode.Custom;
            IsFootPageAndProgress = _footContent == RunningFootMode.PageAndProgress;
            IsFootPageOnly = _footContent == RunningFootMode.PageOnly;
            IsFootProgressOnly = _footContent == RunningFootMode.ProgressOnly;
            IsFootCustom = _footContent == RunningFootMode.Custom;
            IsSize10 = Math.Abs(model.FontSize - 10) < 0.01;
            IsSize11 = Math.Abs(model.FontSize - 11) < 0.01;
            IsSize12 = Math.Abs(model.FontSize - 12) < 0.01;
            HeadCustom = model.HeadCustom;
            FootCustom = model.FootCustom;
            Model = model;
        }
        finally
        {
            _initializing = false;
        }
        OnPropertyChanged(string.Empty);
        OnPropertyChanged(nameof(IsHeadHidden));
        OnPropertyChanged(nameof(IsFootHidden));
    }

    /// <summary>恢复默认值并保存。</summary>
    public async Task ResetToDefaultAsync()
    {
        Load(RunningHeadFoot.Default);
        await SaveAsync();
    }

    /// <summary>页眉「显示」开关（决策 2·B）：关闭 = 整块（含分隔线）不渲染，原内容模式保留。</summary>
    [ObservableProperty] private bool _isHeadShown = true;

    /// <summary>页脚「显示」开关（决策 2·B）。</summary>
    [ObservableProperty] private bool _isFootShown = true;

    partial void OnIsHeadShownChanged(bool value)
    {
        OnPropertyChanged(nameof(IsHeadHidden));
        if (_initializing) return;
        ApplyHeadShow(value);
    }

    partial void OnIsFootShownChanged(bool value)
    {
        OnPropertyChanged(nameof(IsFootHidden));
        if (_initializing) return;
        ApplyFootShow(value);
    }

    /// <summary>旧口径的隐藏标记（页眉）：等价于「显示」开关的取反，保留给既有调用方与探针。</summary>
    public bool IsHeadHidden
    {
        get => !IsHeadShown;
        set
        {
            if (IsHeadShown != !value) IsHeadShown = !value;
        }
    }

    /// <summary>旧口径的隐藏标记（页脚）。</summary>
    public bool IsFootHidden
    {
        get => !IsFootShown;
        set
        {
            if (IsFootShown != !value) IsFootShown = !value;
        }
    }

    private void ApplyHeadShow(bool show)
    {
        var target = show ? _headContent : RunningHeadMode.Hidden;
        if (Model.Head == target) return;
        Model = Model.WithHead(target);
        RefreshModeFlags();
        _ = SaveAsync();
    }

    private void ApplyFootShow(bool show)
    {
        var target = show ? _footContent : RunningFootMode.Hidden;
        if (Model.Foot == target) return;
        Model = Model.WithFoot(target);
        RefreshModeFlags();
        _ = SaveAsync();
    }

    [ObservableProperty] private bool _isHeadChapter;
    [ObservableProperty] private bool _isHeadBookChapter;
    [ObservableProperty] private bool _isHeadCustom;

    partial void OnIsHeadChapterChanged(bool value) => SetHead(value, RunningHeadMode.Chapter);
    partial void OnIsHeadBookChapterChanged(bool value) => SetHead(value, RunningHeadMode.BookAndChapter);
    partial void OnIsHeadCustomChanged(bool value) => SetHead(value, RunningHeadMode.Custom);

    [ObservableProperty] private bool _isFootPageAndProgress;
    [ObservableProperty] private bool _isFootPageOnly;
    [ObservableProperty] private bool _isFootProgressOnly;
    [ObservableProperty] private bool _isFootCustom;

    partial void OnIsFootPageAndProgressChanged(bool value) => SetFoot(value, RunningFootMode.PageAndProgress);
    partial void OnIsFootPageOnlyChanged(bool value) => SetFoot(value, RunningFootMode.PageOnly);
    partial void OnIsFootProgressOnlyChanged(bool value) => SetFoot(value, RunningFootMode.ProgressOnly);
    partial void OnIsFootCustomChanged(bool value) => SetFoot(value, RunningFootMode.Custom);

    [ObservableProperty] private bool _isSize10;
    [ObservableProperty] private bool _isSize11;
    [ObservableProperty] private bool _isSize12;

    partial void OnIsSize10Changed(bool value) => SetSize(value, 10);
    partial void OnIsSize11Changed(bool value) => SetSize(value, 11);
    partial void OnIsSize12Changed(bool value) => SetSize(value, 12);

    [ObservableProperty] private string _headCustom = string.Empty;
    [ObservableProperty] private string _footCustom = string.Empty;

    partial void OnHeadCustomChanged(string value)
    {
        if (_initializing || Model.Head != RunningHeadMode.Custom) return;
        Model = Model.WithHeadCustom(value);
        _store.SaveDetached(SettingsStore.KeyPageHeadCustom, Model.HeadCustom);
    }

    partial void OnFootCustomChanged(string value)
    {
        if (_initializing || Model.Foot != RunningFootMode.Custom) return;
        Model = Model.WithFootCustom(value);
        _store.SaveDetached(SettingsStore.KeyPageFootCustom, Model.FootCustom);
    }

    /// <summary>页眉当前是否为自定义内容（自定义模板输入框据此显示；隐藏期间仍按记住的内容模式判断）。</summary>
    public bool IsHeadCustomMode => _headContent == RunningHeadMode.Custom;

    /// <summary>页脚当前是否为自定义内容。</summary>
    public bool IsFootCustomMode => _footContent == RunningFootMode.Custom;

    private void SetHead(bool selected, RunningHeadMode mode)
    {
        if (!selected || _initializing || mode == RunningHeadMode.Hidden) return;
        if (_headContent == mode) return;
        _headContent = mode;
        if (Model.Head != RunningHeadMode.Hidden)
        {
            Model = Model.WithHead(mode);
            _ = SaveAsync();
        }
        RefreshModeFlags();
    }

    private void SetFoot(bool selected, RunningFootMode mode)
    {
        if (!selected || _initializing || mode == RunningFootMode.Hidden) return;
        if (_footContent == mode) return;
        _footContent = mode;
        if (Model.Foot != RunningFootMode.Hidden)
        {
            Model = Model.WithFoot(mode);
            _ = SaveAsync();
        }
        RefreshModeFlags();
    }

    private void SetSize(bool selected, double size)
    {
        if (!selected || _initializing) return;
        if (Math.Abs(Model.FontSize - size) < 0.01) return;
        Model = Model.WithFontSize(size);
        RefreshModeFlags();
        _ = SaveAsync();
    }

    /// <summary>页眉或页脚的模式变化后，同步各项选中状态和派生属性。</summary>
    private void RefreshModeFlags()
    {
        _initializing = true;
        IsHeadShown = Model.Head != RunningHeadMode.Hidden;
        IsFootShown = Model.Foot != RunningFootMode.Hidden;
        IsHeadChapter = _headContent == RunningHeadMode.Chapter;
        IsHeadBookChapter = _headContent == RunningHeadMode.BookAndChapter;
        IsHeadCustom = _headContent == RunningHeadMode.Custom;
        IsFootPageAndProgress = _footContent == RunningFootMode.PageAndProgress;
        IsFootPageOnly = _footContent == RunningFootMode.PageOnly;
        IsFootProgressOnly = _footContent == RunningFootMode.ProgressOnly;
        IsFootCustom = _footContent == RunningFootMode.Custom;
        IsSize10 = Math.Abs(Model.FontSize - 10) < 0.01;
        IsSize11 = Math.Abs(Model.FontSize - 11) < 0.01;
        IsSize12 = Math.Abs(Model.FontSize - 12) < 0.01;
        _initializing = false;
        OnPropertyChanged(nameof(Model));
        OnPropertyChanged(nameof(IsHeadCustomMode));
        OnPropertyChanged(nameof(IsFootCustomMode));
        OnPropertyChanged(nameof(IsHeadHidden));
        OnPropertyChanged(nameof(IsFootHidden));
    }

    internal async Task SaveAsync()
    {
        try
        {
            await _store.SaveAsync(SettingsStore.KeyPageHeader, RunningHeadFoot.ToId(Model.Head));
            await _store.SaveAsync(SettingsStore.KeyPageFooter, RunningHeadFoot.ToId(Model.Foot));
            await _store.SaveAsync(SettingsStore.KeyPageHfFontSize, Model.FontSize);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("RunningHeadSettings", ex);
        }
    }
}

/// <summary>点击区的九宫格编辑器：点一下轮转到下一个动作，可以恢复默认。</summary>
public partial class TapZonesSettings : ObservableObject
{
    private readonly SettingsStore _store;

    public TapZonesSettings(SettingsStore store)
    {
        _store = store;
        Cells = Enumerable.Range(0, TapZoneMap.CellCount).Select(i => new TapZoneCellVm { Index = i }).ToList();
        Map = TapZoneMap.Default;
    }

    /// <summary>当前的点击区映射。变化时发出 <see cref="MapChanged"/>。</summary>
    public TapZoneMap Map { get; private set; }

    /// <summary>映射发生变化。阅读页据此重建九宫格。</summary>
    public event EventHandler? MapChanged;

    public IReadOnlyList<TapZoneCellVm> Cells { get; }

    public void Load(TapZoneMap map) => Apply(map);

    [RelayCommand]
    private async Task CycleCellAsync(TapZoneCellVm? cell)
    {
        if (cell is null) return;
        await SetMapAsync(Map.Next(cell.Index));
    }

    [RelayCommand]
    private async Task ResetAsync()
    {
        if (Map.ToStorage().SequenceEqual(TapZoneMap.Default.ToStorage())) return;
        await SetMapAsync(TapZoneMap.Default);
    }

    internal async Task SetMapAsync(TapZoneMap map)
    {
        Apply(map);
        await _store.SaveAsync(SettingsStore.KeyTapZones, Map.ToStorage());
    }

    private void Apply(TapZoneMap map)
    {
        Map = map;
        foreach (var cell in Cells)
        {
            (cell.IconKey, cell.Label) = Look(map[cell.Index]);
            cell.IsBound = map.IsBound(cell.Index);
        }
        OnPropertyChanged(nameof(Map));
        MapChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>动作对应的图标资源键和界面名称。</summary>
    public static (string IconKey, string Label) Look(TapAction action) => action switch
    {
        TapAction.PrevPage => ("Ico.ChevL", "上一页"),
        TapAction.NextPage => ("Ico.ChevR", "下一页"),
        TapAction.ToggleChrome => ("Ico.Bars", "上下边栏"),
        TapAction.AddBookmark => ("Ico.BookmarkPlus", "添加书签"),
        _ => ("Ico.Slash", "无动作"),
    };
}
