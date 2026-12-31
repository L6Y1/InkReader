using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;

namespace InkReader.App.ViewModels.Settings;

/// <summary>正文字体管理弹窗中的分类筛选。</summary>
public enum FontFilterCategory { All, Preset, Imported, System }

/// <summary>待导入列表中的一条候选状态。</summary>
public enum PendingFontStatus { Ready, Duplicate, Invalid }

/// <summary>字体导入弹窗中的一行候选文件。</summary>
public sealed partial class PendingFontImportVm : ObservableObject
{
    public required string SourcePath { get; init; }
    public required string OriginalFileName { get; init; }
    public required FontInspectResult Inspect { get; init; }
    public required PendingFontStatus Status { get; init; }
    public required string StatusText { get; init; }
    public required string DetailText { get; init; }

    public bool IsReady => Status == PendingFontStatus.Ready;
    public bool IsDuplicate => Status == PendingFontStatus.Duplicate;
    public bool IsInvalid => Status == PendingFontStatus.Invalid;

    [ObservableProperty]
    private bool _isChecked;
}

/// <summary>
/// 正文字体设置弹窗与字体导入弹窗的统一视图模型。
/// 两个弹窗均为居中模态，导入弹窗叠在字体设置弹窗之上，Esc 逐级关闭。
/// </summary>
public sealed partial class FontManagerViewModel : ObservableObject
{
    private readonly SettingsStore _store;
    private readonly IMessenger _messenger;
    private readonly IReadOnlyList<FontOptionVm> _presets;
    private readonly Action<FontOptionVm> _onApplyFont;
    private readonly Func<FontOptionVm> _getActiveFont;
    private readonly string? _fontsDirOverride;
    private readonly Func<IReadOnlyList<FontOptionVm>>? _systemFontsLoader;

    private readonly List<ImportedFontRecord> _records = [];
    private readonly List<FontOptionVm> _importedOptions = [];
    private List<FontOptionVm>? _systemOptions;
    private bool _syncingCategory;

    public FontManagerViewModel(
        SettingsStore store,
        IMessenger messenger,
        IReadOnlyList<FontOptionVm> presets,
        Func<FontOptionVm> getActiveFont,
        Action<FontOptionVm> onApplyFont,
        string? fontsDirOverride = null,
        Func<IReadOnlyList<FontOptionVm>>? systemFontsLoader = null)
    {
        _store = store;
        _messenger = messenger;
        _presets = presets;
        _getActiveFont = getActiveFont;
        _onApplyFont = onApplyFont;
        _fontsDirOverride = fontsDirOverride;
        _systemFontsLoader = systemFontsLoader;
    }

    public ObservableCollection<FontOptionVm> FilteredFonts { get; } = [];

    public ObservableCollection<PendingFontImportVm> PendingItems { get; } = [];

    public IReadOnlyList<ImportedFontRecord> ImportedRecords => _records;

    public IReadOnlyList<FontOptionVm> ImportedOptions => _importedOptions;

    // ---- 弹窗显隐 ----

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private bool _isImportOpen;

    partial void OnIsOpenChanged(bool value)
    {
        if (value)
        {
            EnsureSystemFontsLoaded();
            PreviewFont = _getActiveFont();
            RebuildFilteredList();
            OnPropertyChanged(nameof(ActiveFontName));
        }
        else if (IsImportOpen)
        {
            IsImportOpen = false;
        }
    }

    // ---- 搜索与筛选 ----

    [ObservableProperty]
    private string _searchText = string.Empty;

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchText));
        RebuildFilteredList();
    }

    public bool HasSearchText => !string.IsNullOrEmpty(SearchText);

    private FontFilterCategory _category = FontFilterCategory.All;

    public FontFilterCategory Category => _category;

    [ObservableProperty] private bool _isCategoryAll = true;
    [ObservableProperty] private bool _isCategoryPreset;
    [ObservableProperty] private bool _isCategoryImported;
    [ObservableProperty] private bool _isCategorySystem;

    partial void OnIsCategoryAllChanged(bool value) => SetCategory(value, FontFilterCategory.All);
    partial void OnIsCategoryPresetChanged(bool value) => SetCategory(value, FontFilterCategory.Preset);
    partial void OnIsCategoryImportedChanged(bool value) => SetCategory(value, FontFilterCategory.Imported);
    partial void OnIsCategorySystemChanged(bool value) => SetCategory(value, FontFilterCategory.System);

    private void SetCategory(bool selected, FontFilterCategory cat)
    {
        if (!selected || _syncingCategory || _category == cat) return;
        _category = cat;
        OnPropertyChanged(nameof(Category));
        RebuildFilteredList();
    }

    public void SelectCategory(FontFilterCategory cat)
    {
        _syncingCategory = true;
        try
        {
            _category = cat;
            IsCategoryAll = cat == FontFilterCategory.All;
            IsCategoryPreset = cat == FontFilterCategory.Preset;
            IsCategoryImported = cat == FontFilterCategory.Imported;
            IsCategorySystem = cat == FontFilterCategory.System;
        }
        finally
        {
            _syncingCategory = false;
        }
        OnPropertyChanged(nameof(Category));
        RebuildFilteredList();
    }

    // ---- 预览与计数 ----

    [ObservableProperty]
    private FontOptionVm? _previewFont;

    public string PreviewDisplayName => (PreviewFont ?? _getActiveFont()).DisplayName;
    public string PreviewSourceLabel => (PreviewFont ?? _getActiveFont()).SourceLabel;
    public FontFamily PreviewFontFamily => (PreviewFont ?? _getActiveFont()).PreviewFontFamily;
    public string ActiveFontName => _getActiveFont().DisplayName;

    partial void OnPreviewFontChanged(FontOptionVm? value)
    {
        OnPropertyChanged(nameof(PreviewDisplayName));
        OnPropertyChanged(nameof(PreviewSourceLabel));
        OnPropertyChanged(nameof(PreviewFontFamily));
    }

    public int ImportedCount => _importedOptions.Count;
    public string ImportedTabLabel => ImportedCount > 0 ? $"已导入 ({ImportedCount})" : "已导入";
    public string ListSummaryText => $"共 {FilteredFonts.Count} 款字体";
    public bool IsListEmpty => FilteredFonts.Count == 0;
    public bool IsPendingEmpty => PendingItems.Count == 0;

    public int ValidPendingCount => PendingItems.Count(p => p.IsReady && p.IsChecked);
    public bool CanConfirmImport => ValidPendingCount > 0;
    public string ConfirmImportText => ValidPendingCount > 0 ? $"确认导入 ({ValidPendingCount})" : "确认导入";
    public string PendingSummaryText => PendingItems.Count == 0
        ? "尚未选择文件"
        : $"已添加 {PendingItems.Count} 个文件，可导入 {ValidPendingCount} 个";

    // ---- 持久化与解析 ----

    /// <summary>启动加载已导入字体清单并清理孤儿文件；返回解析出的已导入字体列表。</summary>
    public IReadOnlyList<FontOptionVm> LoadCustomFonts(string? json)
    {
        _records.Clear();
        _importedOptions.Clear();

        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<List<ImportedFontRecord>>(json);
                if (parsed is not null)
                {
                    foreach (var rec in parsed)
                    {
                        if (string.IsNullOrWhiteSpace(rec.Id) || string.IsNullOrWhiteSpace(rec.FileName))
                            continue;
                        _records.Add(rec);
                        _importedOptions.Add(BodyFontResolver.ToOptionVm(rec, _fontsDirOverride));
                    }
                }
            }
            catch (JsonException)
            {
                // 脏 JSON 不阻塞启动，视为空列表
            }
        }

        BodyFontResolver.CleanupOrphanFiles(_records, _fontsDirOverride);
        NotifyCountsAndSelection();
        if (IsOpen) RebuildFilteredList();
        return _importedOptions;
    }

    /// <summary>按持久化键名查找字体（顺序：内置推荐 → 已导入 → 系统字体）。</summary>
    public FontOptionVm? FindFontBySettingName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        var preset = _presets.FirstOrDefault(f => f.Name == name);
        if (preset is not null) return preset;

        var imported = _importedOptions.FirstOrDefault(f => f.Name == name);
        if (imported is not null) return imported;

        // 仅在不是预设且不是 imported: 前缀时才扫描系统字体，保持无自定义字体时启动零额外开销
        if (!name.StartsWith("imported:", StringComparison.Ordinal))
        {
            EnsureSystemFontsLoaded();
            return _systemOptions?.FirstOrDefault(f =>
                string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(f.FamilyName, name, StringComparison.OrdinalIgnoreCase));
        }

        return null;
    }

    /// <summary>同步所有可见选项的选中态。</summary>
    public void SyncSelection(FontOptionVm active)
    {
        foreach (var f in _importedOptions)
            f.IsSelected = ReferenceEquals(f, active) || f.Name == active.Name;
        if (_systemOptions is not null)
        {
            foreach (var f in _systemOptions)
                f.IsSelected = ReferenceEquals(f, active) || f.Name == active.Name;
        }
        PreviewFont = active;
        OnPropertyChanged(nameof(ActiveFontName));
        OnPropertyChanged(nameof(PreviewDisplayName));
        OnPropertyChanged(nameof(PreviewSourceLabel));
        OnPropertyChanged(nameof(PreviewFontFamily));
    }

    // ---- 命令 ----

    [RelayCommand]
    public void Open() => IsOpen = true;

    [RelayCommand]
    public void Close()
    {
        IsImportOpen = false;
        IsOpen = false;
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void SelectFont(FontOptionVm? font)
    {
        if (font is null) return;
        _onApplyFont(font);
        PreviewFont = font;
    }

    public void SetPreviewFont(FontOptionVm? font)
    {
        if (font is not null) PreviewFont = font;
    }

    [RelayCommand]
    private void RequestDeleteImported(FontOptionVm? font)
    {
        if (font is null || !font.IsImported || font.ImportedId is null) return;
        _messenger.Send(new Messages.Confirm(
            "删除已导入字体？",
            $"将从墨阅中移除「{font.DisplayName}」的本地副本，原始文件不受影响。",
            "删除",
            () => _ = DeleteImportedAsync(font.ImportedId)));
    }

    public async Task DeleteImportedAsync(string importedId)
    {
        int idx = _records.FindIndex(r => r.Id == importedId);
        if (idx < 0) return;

        var record = _records[idx];
        var option = _importedOptions.FirstOrDefault(o => o.ImportedId == importedId);
        bool wasActive = option is not null && _getActiveFont().Name == option.Name;

        // 若删除的是当前正文字体，先切回默认字体以释放界面引用
        if (wasActive)
            _onApplyFont(_presets[0]);

        _records.RemoveAt(idx);
        if (option is not null) _importedOptions.Remove(option);

        await SaveRecordsAsync();
        BodyFontResolver.TryDeleteFontFile(record.FileName, _fontsDirOverride);

        NotifyCountsAndSelection();
        RebuildFilteredList();
        _messenger.Send(new Messages.Toast($"已移除字体「{record.DisplayName}」"));
    }

    // ---- 导入弹窗 ----

    [RelayCommand]
    public void OpenImport()
    {
        PendingItems.Clear();
        NotifyPendingState();
        IsImportOpen = true;
    }

    [RelayCommand]
    public void CloseImport()
    {
        IsImportOpen = false;
        PendingItems.Clear();
        NotifyPendingState();
    }

    /// <summary>向待导入队列添加文件（支持多选和拖放，自动检测重复与损坏）。</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        var knownFamilies = _records
            .Select(r => r.FamilyName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var queuedPaths = PendingItems
            .Select(p => p.SourcePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var queuedFamilies = PendingItems
            .Where(p => p.IsReady)
            .Select(p => p.Inspect.FamilyName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;
            string fullPath;
            try { fullPath = Path.GetFullPath(rawPath); }
            catch { fullPath = rawPath; }

            if (!queuedPaths.Add(fullPath)) continue;

            var inspect = BodyFontResolver.InspectFontFile(fullPath);
            PendingFontStatus status;
            string statusText;
            string detail;
            bool isChecked = false;

            if (!inspect.IsValid)
            {
                status = PendingFontStatus.Invalid;
                statusText = "无法导入";
                detail = inspect.Error ?? "不支持或损坏";
            }
            else if (knownFamilies.Contains(inspect.FamilyName) || queuedFamilies.Contains(inspect.FamilyName))
            {
                status = PendingFontStatus.Duplicate;
                statusText = "已存在";
                detail = inspect.DisplayName;
            }
            else
            {
                status = PendingFontStatus.Ready;
                statusText = "可导入";
                detail = inspect.DisplayName == inspect.FamilyName
                    ? inspect.FamilyName
                    : $"{inspect.DisplayName}（{inspect.FamilyName}）";
                isChecked = true;
                queuedFamilies.Add(inspect.FamilyName);
            }

            var vm = new PendingFontImportVm
            {
                SourcePath = fullPath,
                OriginalFileName = inspect.OriginalFileName,
                Inspect = inspect,
                Status = status,
                StatusText = statusText,
                DetailText = detail,
                IsChecked = isChecked,
            };
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PendingFontImportVm.IsChecked))
                    NotifyPendingState();
            };
            PendingItems.Add(vm);
        }

        NotifyPendingState();
    }

    [RelayCommand]
    private void RemovePending(PendingFontImportVm? item)
    {
        if (item is null) return;
        PendingItems.Remove(item);
        NotifyPendingState();
    }

    [RelayCommand]
    public async Task ConfirmImportAsync()
    {
        var targets = PendingItems.Where(p => p.IsReady && p.IsChecked).ToList();
        if (targets.Count == 0) return;

        var added = new List<FontOptionVm>();
        int failed = 0;

        foreach (var item in targets)
        {
            try
            {
                var record = BodyFontResolver.ImportFontFile(item.SourcePath, item.Inspect, _fontsDirOverride);
                _records.Add(record);
                var vm = BodyFontResolver.ToOptionVm(record, _fontsDirOverride);
                _importedOptions.Add(vm);
                added.Add(vm);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                failed++;
                App.WriteCrashLog("ImportFont", ex);
            }
        }

        if (added.Count > 0)
        {
            await SaveRecordsAsync();
            NotifyCountsAndSelection();
            SelectCategory(FontFilterCategory.Imported);
            if (added.Count == 1)
            {
                _onApplyFont(added[0]);
                _messenger.Send(new Messages.Toast($"已导入并切换为「{added[0].DisplayName}」"));
            }
            else
            {
                PreviewFont = added[0];
                string tail = failed > 0 ? $"（{failed} 个失败）" : string.Empty;
                _messenger.Send(new Messages.Toast($"已导入 {added.Count} 款字体{tail}"));
            }
        }
        else if (failed > 0)
        {
            _messenger.Send(new Messages.Toast($"导入失败（{failed} 个文件无法复制）"));
        }

        CloseImport();
    }

    /// <summary>Esc 优先关闭导入弹窗，其次关闭字体设置弹窗。</summary>
    public bool HandleEscape()
    {
        if (IsImportOpen) { CloseImport(); return true; }
        if (IsOpen) { Close(); return true; }
        return false;
    }

    // ---- 内部辅助 ----

    private void EnsureSystemFontsLoaded()
    {
        if (_systemOptions is not null) return;
        if (_systemFontsLoader is not null)
        {
            _systemOptions = _systemFontsLoader().ToList();
            return;
        }
        var presetNames = _presets.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _systemOptions = BodyFontResolver.LoadSystemFonts(presetNames).ToList();
    }

    private void RebuildFilteredList()
    {
        EnsureSystemFontsLoaded();
        IEnumerable<FontOptionVm> source = _category switch
        {
            FontFilterCategory.Preset => _presets,
            FontFilterCategory.Imported => _importedOptions,
            FontFilterCategory.System => _systemOptions ?? [],
            _ => _presets.Concat(_importedOptions).Concat(_systemOptions ?? []),
        };

        string q = SearchText.Trim();
        if (q.Length > 0)
        {
            source = source.Where(f =>
                f.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || f.FamilyName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || f.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var active = _getActiveFont();
        FilteredFonts.Clear();
        foreach (var item in source)
        {
            item.IsSelected = ReferenceEquals(item, active) || item.Name == active.Name;
            FilteredFonts.Add(item);
        }

        OnPropertyChanged(nameof(ListSummaryText));
        OnPropertyChanged(nameof(IsListEmpty));
    }

    private void NotifyCountsAndSelection()
    {
        OnPropertyChanged(nameof(ImportedCount));
        OnPropertyChanged(nameof(ImportedTabLabel));
        OnPropertyChanged(nameof(ActiveFontName));
    }

    private void NotifyPendingState()
    {
        OnPropertyChanged(nameof(IsPendingEmpty));
        OnPropertyChanged(nameof(ValidPendingCount));
        OnPropertyChanged(nameof(CanConfirmImport));
        OnPropertyChanged(nameof(ConfirmImportText));
        OnPropertyChanged(nameof(PendingSummaryText));
    }

    private async Task SaveRecordsAsync()
    {
        string json = JsonSerializer.Serialize(_records);
        await _store.SaveAsync(SettingsStore.KeyCustomFonts, json);
    }
}
