using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.Themes;
using InkReader.App.ViewModels.Settings;
using InkReader.Data.Services;

namespace InkReader.App.ViewModels;

/// <summary>
/// 外壳：书架和阅读页的切换、抽屉、提示消息、确认框和窗口标题。
/// </summary>
public partial class ShellViewModel : ObservableObject
{
    private readonly LibraryService _library;
    private readonly SettingsStore _store;
    private readonly TtsService _tts;
    private readonly IMessenger _messenger;
    private Action? _confirmAction;
    private Action? _confirmCancelAction;

    public ShellViewModel(
        LibraryService library,
        SettingsStore store,
        TtsService tts,
        SpeechSettingsStore speech,
        IDialogService dialog,
        IMessenger messenger)
    {
        _library = library;
        _store = store;
        _tts = tts;
        _messenger = messenger;

        Settings = new SettingsViewModel(store, tts, messenger, speech);
        Shelf = new ShelfViewModel(library, dialog, messenger, store);
        BookDetail = new BookDetailViewModel(library, Settings, dialog, messenger, () => Shelf.RefreshAsync());
        Reader = new ReaderViewModel(library, Settings, tts, messenger, speech);

        _messenger.Register<Messages.Toast>(this, (_, message) => ShowToast(message.Text));
        _messenger.Register<Messages.OpenBook>(this, (_, message) => _ = OpenBookAsync(message.FilePath, message.ChapterIndex));
        _messenger.Register<Messages.OpenBookDetail>(this, (_, message) => _ = OpenBookDetailAsync(message.Book));
        _messenger.Register<Messages.CloseBookDetail>(this, (_, _) =>
        {
            if (!IsDetailOpen) return;
            IsDetailOpen = false;
            if (!IsReaderOpen) WindowTitle = DefaultWindowTitle;
        });
        _messenger.Register<Messages.ImportFiles>(this, (_, message) => _ = RunImportAsync(message.Paths));
        _messenger.Register<Messages.ReaderOpened>(this, (_, message) =>
        {
            WindowTitle = message.WindowTitle;
            IsDetailOpen = false;
            IsReaderOpen = true;
            _ = Shelf.RefreshAsync();
        });
        _messenger.Register<Messages.BackToShelf>(this, (_, _) => _ = CloseReaderAsync());
        _messenger.Register<Messages.OpenDrawer>(this, (_, message) => OpenDrawer(message.Tab, message.SettingsPage));
        _messenger.Register<Messages.Confirm>(this, (_, message) => AskConfirm(
            message.Title, message.Body, message.OkText, message.OnOk, message.OnCancel));
    }

    public const string DefaultWindowTitle = "墨阅 InkReader";

    public ShelfViewModel Shelf { get; }

    public BookDetailViewModel BookDetail { get; }

    public ReaderViewModel Reader { get; }

    public SettingsViewModel Settings { get; }

    /// <summary>启动：读入设置并刷新书架。</summary>
    public async Task InitializeAsync()
    {
        await Settings.LoadAsync();
        await Shelf.RefreshAsync();
    }

    // ---- 页面切换 ----

    /// <summary>正在显示阅读页（已经打开一本书）。</summary>
    [ObservableProperty]
    private bool _isReaderOpen;

    /// <summary>正在显示书籍详情页。</summary>
    [ObservableProperty]
    private bool _isDetailOpen;

    /// <summary>书架页是否可见（未开阅读页且未开详情页）。</summary>
    public bool IsShelfVisible => !IsReaderOpen && !IsDetailOpen;

    partial void OnIsReaderOpenChanged(bool value) => OnPropertyChanged(nameof(IsShelfVisible));
    partial void OnIsDetailOpenChanged(bool value) => OnPropertyChanged(nameof(IsShelfVisible));

    [ObservableProperty]
    private string _windowTitle = DefaultWindowTitle;

    /// <summary>打开一本书；阅读页在书打开之后显示。</summary>
    public async Task<bool> OpenBookAsync(string path, int? chapterIndex = null)
    {
        Shelf.IsBusy = true;
        try
        {
            bool opened = await Reader.OpenBookAsync(path, chapterIndex);
            if (opened && Shelf.CurrentShelfId is { } shelfId && Reader.CurrentBookId > 0)
            {
                await _library.AddBookToShelfAsync(shelfId, Reader.CurrentBookId);
                await Shelf.RefreshAsync();
            }
            return opened;
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("OpenBook", ex);
            ShowToast("打开失败：" + ex.Message);
            return false;
        }
        finally
        {
            Shelf.IsBusy = false;
        }
    }

    private async Task OpenBookDetailAsync(Data.Models.BookRecord fallbackBook)
    {
        var book = await _library.FindBookByIdAsync(fallbackBook.Id) ?? fallbackBook;
        BookDetail.LoadBook(
            book,
            ShelfViewModel.CoverBrushFor(book.Id),
            ShelfViewModel.DisplayTitle(book.Title),
            ShelfViewModel.WordCountShort(book.TotalChars));
        IsDetailOpen = true;
        WindowTitle = $"{ShelfViewModel.DisplayTitle(book.Title)} · {DefaultWindowTitle}";
    }

    /// <summary>关闭当前的书，回到书架。</summary>
    [RelayCommand]
    private async Task CloseReaderAsync()
    {
        if (!IsReaderOpen) return;
        CloseDrawer();
        await Reader.CloseBookAsync();
        IsReaderOpen = false;
        WindowTitle = DefaultWindowTitle;
        await Shelf.RefreshAsync();
    }

    /// <summary>程序退出之前调用：保存阅读位置、详情页元数据与尚未写入的设置，释放资源。</summary>
    public async Task ShutdownAsync()
    {
        if (IsDetailOpen) await BookDetail.FlushPendingMetadataAsync();
        await Reader.ShutdownAsync();
        await _store.FlushAsync();
        _tts.Dispose();
        await _library.DisposeAsync();
    }

    // ---- 抽屉 ----

    private DrawerTab _tab = DrawerTab.Toc;

    /// <summary>抽屉是否展开。</summary>
    [ObservableProperty]
    private bool _isDrawerOpen;

    partial void OnIsDrawerOpenChanged(bool value)
    {
        if (!value && _tab == DrawerTab.Tts) Reader.LeaveSpeechPanel();
        NotifyTabs();
    }

    public bool IsTocTab => IsDrawerOpen && _tab == DrawerTab.Toc;
    public bool IsBookmarksTab => IsDrawerOpen && _tab == DrawerTab.Bookmarks;
    public bool IsSearchTab => IsDrawerOpen && _tab == DrawerTab.Search;
    public bool IsTtsTab => IsDrawerOpen && _tab == DrawerTab.Tts;
    public bool IsSettingsTab => IsDrawerOpen && _tab == DrawerTab.Settings;

    public bool IsTocPanelVisible => IsTocTab;
    public bool IsBookmarksPanelVisible => IsBookmarksTab;
    public bool IsSearchPanelVisible => IsSearchTab;
    public bool IsTtsPanelVisible => IsTtsTab;
    public bool IsSettingsPanelVisible => IsSettingsTab;

    [ObservableProperty] private bool _tocTabSelected;
    [ObservableProperty] private bool _bookmarksTabSelected;
    [ObservableProperty] private bool _searchTabSelected;
    [ObservableProperty] private bool _ttsTabSelected;
    [ObservableProperty] private bool _settingsTabSelected;

    // 用户在分段控件里点选页签（同步回写分段控件时不重复处理）
    partial void OnTocTabSelectedChanged(bool value) { if (value && !_syncingTabs) SetTab(DrawerTab.Toc); }
    partial void OnBookmarksTabSelectedChanged(bool value) { if (value && !_syncingTabs) SetTab(DrawerTab.Bookmarks); }
    partial void OnSearchTabSelectedChanged(bool value) { if (value && !_syncingTabs) SetTab(DrawerTab.Search); }
    partial void OnTtsTabSelectedChanged(bool value) { if (value && !_syncingTabs) SetTab(DrawerTab.Tts); }
    partial void OnSettingsTabSelectedChanged(bool value) { if (value && !_syncingTabs) SetTab(DrawerTab.Settings); }

    private void SetTab(DrawerTab tab)
    {
        if (tab == _tab) return;
        if (_tab == DrawerTab.Tts) Reader.LeaveSpeechPanel();
        _tab = tab;
        Settings.CloseSubPage();
        NotifyTabs();
    }

    /// <summary>页签状态变化：刷新面板的可见性，并把分段控件里选中的那一段同步过来。</summary>
    private void NotifyTabs()
    {
        OnPropertyChanged(nameof(IsTocTab));
        OnPropertyChanged(nameof(IsBookmarksTab));
        OnPropertyChanged(nameof(IsSearchTab));
        OnPropertyChanged(nameof(IsTtsTab));
        OnPropertyChanged(nameof(IsSettingsTab));
        OnPropertyChanged(nameof(IsTocPanelVisible));
        OnPropertyChanged(nameof(IsBookmarksPanelVisible));
        OnPropertyChanged(nameof(IsSearchPanelVisible));
        OnPropertyChanged(nameof(IsTtsPanelVisible));
        OnPropertyChanged(nameof(IsSettingsPanelVisible));

        _syncingTabs = true;
        try
        {
            TocTabSelected = IsTocTab;
            BookmarksTabSelected = IsBookmarksTab;
            SearchTabSelected = IsSearchTab;
            TtsTabSelected = IsTtsTab;
            SettingsTabSelected = IsSettingsTab;
        }
        finally
        {
            _syncingTabs = false;
        }
    }

    private bool _syncingTabs;

    /// <summary>
    /// 展开抽屉并切到指定的页签；不指定页签时保留当前的页签。
    /// <paramref name="settingsPage"/> 为 <c>"voice"</c> 时直达设置 · 朗读二级面板（朗读页签的「打开设置」）。
    /// </summary>
    public void OpenDrawer(DrawerTab? tab = null, string? settingsPage = null)
    {
        if (tab is { } next && next != _tab)
        {
            _tab = next;
            Settings.CloseSubPage();
        }
        // 显式进入设置且未指定二级面板（如顶栏齿轮）一律回到设置首页；只有 settingsPage = voice / voices 才直达朗读设置。
        if (_tab == DrawerTab.Settings)
        {
            if (string.Equals(settingsPage, "voice", StringComparison.Ordinal))
                Settings.OpenVoicePanel(SettingsViewModel.VoiceTab.Service);
            else if (string.Equals(settingsPage, "voices", StringComparison.Ordinal))
                Settings.OpenVoicePanel(SettingsViewModel.VoiceTab.Voices);
            else
                Settings.CloseSubPage();
        }
        NotifyTabs();
        IsDrawerOpen = true;
    }

    [RelayCommand]
    public void CloseDrawer() => IsDrawerOpen = false;

    [RelayCommand]
    private void ToggleDrawer()
    {
        if (IsDrawerOpen) CloseDrawer();
        else OpenDrawer();
    }

    /// <summary>Ctrl+F：打开抽屉的搜索页签。</summary>
    [RelayCommand]
    private void OpenSearch() => OpenDrawer(DrawerTab.Search);

    /// <summary>Ctrl+O：选择并导入一个或多个 TXT 文件。</summary>
    [RelayCommand]
    private void Import() => Shelf.ImportCommand.Execute(null);

    // ---- 提示消息 ----

    [ObservableProperty]
    private string _toastMessage = string.Empty;

    /// <summary>提示消息是否处于显示状态。淡出动画结束后由界面调用 <see cref="HideToast"/>。</summary>
    [ObservableProperty]
    private bool _isToastVisible;

    public void ShowToast(string message)
    {
        ToastMessage = message;
        IsToastVisible = true;
    }

    /// <summary>界面上的提示消息开始淡出之后调用。</summary>
    public void HideToast() => IsToastVisible = false;

    // ---- 确认框 ----

    [ObservableProperty]
    private bool _isConfirmVisible;

    [ObservableProperty]
    private string _confirmTitle = string.Empty;

    [ObservableProperty]
    private string _confirmBody = string.Empty;

    [ObservableProperty]
    private string _confirmOkText = string.Empty;

    private void AskConfirm(string title, string body, string okText, Action onOk, Action? onCancel)
    {
        ConfirmTitle = title;
        ConfirmBody = body;
        ConfirmOkText = okText;
        _confirmAction = onOk;
        _confirmCancelAction = onCancel;
        IsConfirmVisible = true;
    }

    [RelayCommand]
    private void ConfirmOk()
    {
        Action? action = _confirmAction;
        IsConfirmVisible = false;
        _confirmAction = null;
        _confirmCancelAction = null;
        action?.Invoke();
    }

    [RelayCommand]
    private void ConfirmCancel()
    {
        Action? cancel = _confirmCancelAction;
        IsConfirmVisible = false;
        _confirmAction = null;
        _confirmCancelAction = null;
        cancel?.Invoke();
    }

    // ---- Esc：分级退出。确认框 → 字体导入/设置弹窗 → 三级规则编辑 → 二级面板 → 抽屉 → 阅读页 ----

    [RelayCommand]
    private void Escape()
    {
        if (IsConfirmVisible) { ConfirmCancel(); return; }
        if (Settings.FontManager.HandleEscape()) return;
        if (IsDrawerOpen && IsSettingsTab && Settings.HandleEscape()) return;
        if (IsDrawerOpen && IsSettingsTab && !Settings.IsHomeOpen) { Settings.CloseSubPage(); return; }
        if (IsDrawerOpen) { CloseDrawer(); return; }
        if (IsReaderOpen) { _ = CloseReaderAsync(); return; }
        if (IsDetailOpen)
        {
            if (BookDetail.IsCoverPreviewOpen)
            {
                BookDetail.CloseCoverPreviewCommand.Execute(null);
                return;
            }
            BookDetail.BackCommand.Execute(null);
        }
    }
}
