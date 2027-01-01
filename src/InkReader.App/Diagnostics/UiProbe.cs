#if DEBUG
using System.Globalization;
using System.IO;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InkReader.App.Views;
using InkReader.App.Views.Settings;
using InkReader.App.Services;
using InkReader.App.Services.Speech;
using InkReader.App.Text;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;
using InkReader.App.ViewModels.Speech;
using InkReader.Core.Replacement;
using InkReader.Core.Rules;
using InkReader.Core.Toc;
using InkReader.Core.Settings;
using InkReader.Speech;
using InkReader.Speech.Doubao;
using InkReader.Speech.Tencent;
using InkReader.Data.Services;
using PathShape = System.Windows.Shapes.Path;
using Typo = InkReader.Core.Settings.Typography;
using Controls = InkReader.App.Controls;

namespace InkReader.App.Diagnostics;

/// <summary>
/// 仅调试版：把关键界面状态自渲染成 PNG，并逐项核对界面约束，用于与 docs/design/prototype 原型比对。
/// 由环境变量 INKREADER_PROBE=&lt;输出目录&gt; 触发，发布版本不包含。
/// 可选 INKREADER_PROBE_ONLY=&lt;逗号分隔切片名&gt;（未设置 / 空白 / all 为全量 14 个切片）只运行指定切片。
///
/// 探针是独立的类：状态从视图模型的公开属性读取，控件几何从视图暴露的内部元素读取，
/// 不依赖任何窗口的私有成员。跑完后关闭窗口，让程序沿正常的退出流程保存状态。
/// </summary>
internal sealed partial class UiProbe(MainWindow window, ShellViewModel shell, LibraryService library, SettingsStore store)
{
    private readonly MainWindow _window = window;
    private readonly ShellViewModel _shell = shell;
    private readonly LibraryService _library = library;
    private readonly SettingsStore _store = store;

    /// <summary>探针切片元数据：名称与产出的诊断文件（与 tools/verify.sh 中的切片清单同步维护）。</summary>
    internal sealed record ProbeSliceInfo(string Name, string[] DiagFiles);

    /// <summary>全部切片。默认（未设 INKREADER_PROBE_ONLY）按本表顺序执行，覆盖全部 14 个诊断文件。</summary>
    internal static readonly ProbeSliceInfo[] AllSlices =
    [
        new("reader", ["diag.txt"]),
        new("tapzones", ["diag-tapzones.txt"]),
        new("chrome", ["diag-chrome.txt"]),
        new("bottom", ["diag-bottom.txt"]),
        new("running", ["diag-running.txt"]),
        new("typo", ["diag-typo.txt"]),
        new("jumpback", ["diag-jumpback.txt"]),
        new("tts", ["diag-tts.txt"]),
        new("voice", ["diag-voice.txt"]),
        new("select", ["diag-select.txt"]),
        new("toc", ["diag-toc.txt", "diag-contrast.txt"]),
        new("cleanup", ["diag-cleanup.txt"]),
        new("toc-rules", ["diag-toc-rules.txt"]),
        new("shelf", ["diag-shelf.txt"]),
    ];

    private ReaderViewModel Reader => _shell.Reader;
    private SettingsViewModel Settings => _shell.Settings;
    private ShelfViewModel Shelf => _shell.Shelf;

    private Views.ShelfView ShelfView => _window.ShelfView;
    private Views.ReaderView ReaderView => _window.ReaderView;
    private Views.DrawerView Drawer => _window.DrawerView;
    private Controls.PageView Page => ReaderView.Page;
    private System.Windows.Controls.ScrollViewer PanelSet => Drawer.PanelSetHost.PanelSet;
    private TypographyPanelView SubTypo => Drawer.PanelSetHost.SubTypo;
    private TocRulesPanelView SubToc => Drawer.PanelSetHost.SubToc;
    private ReplacementPanelView SubReplace => Drawer.PanelSetHost.SubReplace;

    /// <summary>
    /// 探针模式下假 ListSpeakers 的返回实现：默认返回 12 个假音色；
    /// 失败 / 拉取中路径的断言临时替换它（如抛 <see cref="SpeechException"/> 或挂起等待放行）。
    /// </summary>
    internal static Func<CancellationToken, Task<IReadOnlyList<VoiceInfo>>> DoubaoFetch { get; set; }
        = _ => Task.FromResult(ProbeDoubaoVoices());

    /// <summary>
    /// 探针模式下的朗读设置存储：给豆包目录拉取注入确定性的假 ListSpeakers 与固定时钟，
    /// 走查探针因此不会发出真实网络请求，也不会碰正式库与正式缓存（ISS-002）。
    /// </summary>
    internal static SpeechSettingsStore CreateSpeechSettings(SettingsStore store)
        => new(
            store,
            doubaoFetch: ct => DoubaoFetch(ct),
            utcNow: () => new DateTimeOffset(2026, 12, 16, 15, 5, 0, TimeSpan.Zero));

    /// <summary>探针用假音色目录：12 个音色覆盖三类场景、三种性别与儿童 / 少年 / 青年 / 中年 / 老年。</summary>
    private static IReadOnlyList<VoiceInfo> ProbeDoubaoVoices()
    {
        static VoiceInfo V(string id, string name, VoiceGender gender, string scene, AgeGroup age)
            => new(id, name, gender, scene, age, TierId: DoubaoVoiceCatalog.TierId);

        return
        [
            V("multi_male_qingcang_v3_uranus_bigtts", "擎苍", VoiceGender.Male, "有声阅读 · 男 · 中年", AgeGroup.Middle),
            V("multi_male_xuanyijieshuo_v3_uranus_bigtts", "悬疑解说", VoiceGender.Male, "有声阅读 · 男 · 青年", AgeGroup.Young),
            V("multi_female_wenroushunv_v3_uranus_bigtts", "温柔淑女", VoiceGender.Female, "通用场景 · 女 · 青年", AgeGroup.Young),
            V("multi_male_silang_v3_uranus_bigtts", "四郎", VoiceGender.Male, "角色扮演 · 男 · 青年", AgeGroup.Young),
            V("multi_female_xiaohe_v3_uranus_bigtts", "小何", VoiceGender.Female, "角色扮演 · 女 · 青年", AgeGroup.Young),
            V("multi_male_laozhou_v3_uranus_bigtts", "老周", VoiceGender.Male, "角色扮演 · 男 · 老年", AgeGroup.Senior),
            V("multi_male_ache_v3_uranus_bigtts", "阿澈", VoiceGender.Male, "有声阅读 · 男 · 少年", AgeGroup.Teen),
            V("multi_female_xiaoya_v3_uranus_bigtts", "小芽", VoiceGender.Female, "通用场景 · 女 · 儿童", AgeGroup.Child),
            V("multi_female_yunshu_v3_uranus_bigtts", "云舒", VoiceGender.Female, "有声阅读 · 女 · 青年", AgeGroup.Young),
            V("multi_male_moyan_v3_uranus_bigtts", "墨言", VoiceGender.Male, "通用场景 · 男 · 青年", AgeGroup.Young),
            V("multi_female_ama_v3_uranus_bigtts", "阿嬷", VoiceGender.Female, "角色扮演 · 女 · 老年", AgeGroup.Senior),
            V("multi_male_xingye_v3_uranus_bigtts", "星野", VoiceGender.Male, "角色扮演 · 男 · 少年", AgeGroup.Teen),
        ];
    }

    /// <summary>等上一条提示自动淡出（显示 2.2 秒 + 250ms 淡出）后再截图，免得旧提示混进画面。</summary>
    private async Task WaitToastGoneAsync()
    {
        for (int i = 0; i < 40 && _shell.IsToastVisible; i++) await Task.Delay(100);
        await Task.Delay(300);
    }

    /// <summary>
    /// 解析 INKREADER_PROBE_ONLY：未设置 / 空白 / all 为全部切片；否则按逗号分隔切片名（忽略大小写、去重、保持给定顺序）。
    /// 含未知名称时抛出带可用切片列表的异常。
    /// </summary>
    private static List<ProbeSliceInfo> ParseSlices(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw.Trim(), "all", StringComparison.OrdinalIgnoreCase))
            return AllSlices.ToList();

        string[] names = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0)
            throw new InvalidOperationException(
                $"INKREADER_PROBE_ONLY 未给出有效切片名（原值：\"{raw}\"）。可用切片：{string.Join(", ", AllSlices.Select(s => s.Name))}");

        var selected = new List<ProbeSliceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
        {
            var slice = AllSlices.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (slice is null)
                throw new InvalidOperationException(
                    $"INKREADER_PROBE_ONLY 包含未知切片：\"{name}\"。可用切片：{string.Join(", ", AllSlices.Select(s => s.Name))}");
            if (seen.Add(slice.Name)) selected.Add(slice);
        }
        return selected;
    }

    internal async Task RunAsync(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var slices = ParseSlices(Environment.GetEnvironmentVariable("INKREADER_PROBE_ONLY"));

            // 回归守卫：启动后必须停在书架页，阅读页隐藏。
            // 外壳把两个视图的 DataContext 换成了子视图模型，页面的显隐只能绑窗口的 DataContext；
            // 写错时绑定静默失败，阅读页（默认 Visible）会盖在书架上（BUG-03）。
            if (ShelfView.Visibility != Visibility.Visible || ReaderView.Visibility != Visibility.Collapsed)
            {
                throw new InvalidOperationException(
                    $"启动页错误：书架={ShelfView.Visibility}，阅读页={ReaderView.Visibility}"
                    + "（期望 Visible / Collapsed）");
            }

            // 无论跑全量还是部分切片，都先把测试书准备到临时库与书架
            await ProbeTestData.SeedAsync(_library, dir);
            await Shelf.RefreshAsync();

            foreach (var slice in slices)
            {
                await ResetForSliceAsync();
                await SetupForSliceAsync(slice.Name);
                try
                {
                    await RunSliceBodyAsync(slice.Name, dir);
                }
                finally
                {
                    await TeardownSliceAsync();
                }
            }
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(dir, "probe-error.txt"), ex.ToString());
        }
        finally
        {
            // 探针是无值守的（tools/verify.sh 同步等进程退出）：跑完必须关窗，
            // 否则验证脚本会一直等在这里，diag 断言永远没机会执行。
            // 走窗口的正常关闭流程：先保存阅读位置和设置，再退出。
            _window.Close();
        }
    }

    /// <summary>各切片前统一复位的非集合设置键（写成 JSON null，Load 时按未设置回默认；迁移标记键保留不动）。</summary>
    private static readonly string[] SliceResetScalarKeys =
    [
        SettingsStore.KeyTheme, SettingsStore.KeyFontSize, SettingsStore.KeyLineSpacing,
        SettingsStore.KeyIndent, SettingsStore.KeyFontFamily, SettingsStore.KeyCustomFonts, SettingsStore.KeyTtsRate,
        SettingsStore.KeyTapZones,
        SettingsStore.KeyPageHeader, SettingsStore.KeyPageFooter, SettingsStore.KeyPageHfFontSize,
        SettingsStore.KeyPageHeadCustom, SettingsStore.KeyPageFootCustom,
        SettingsStore.KeyTtsMode, SettingsStore.KeyTtsProvider,
        SettingsStore.KeyAiPreset, SettingsStore.KeyAiBaseUrl, SettingsStore.KeyAiModel,
        SettingsStore.KeySecretTencentId, SettingsStore.KeySecretTencentKey, SettingsStore.KeySecretAiKey,
        SettingsStore.KeySecretDoubaoApiKey, SettingsStore.KeySecretVolcAccessKey, SettingsStore.KeySecretVolcSecretKey,
        SettingsStore.KeyTtsVoiceNarrator, SettingsStore.KeyTtsVoiceMale, SettingsStore.KeyTtsVoiceFemale,
        SettingsStore.KeyTtsTier, SettingsStore.KeyDoubaoVoicesCache,
        SettingsStore.KeyDoubaoVoiceNarrator, SettingsStore.KeyDoubaoVoiceMale, SettingsStore.KeyDoubaoVoiceFemale,
        SettingsStore.KeyTocGlobal,
        SettingsStore.KeyShelfSorts,
        SettingsStore.KeyShelfCardWidths,
        SettingsStore.KeyReplacementMaster, SettingsStore.KeyReplacementGlobal,
        SettingsStore.LegacyKeyCleanupMaster, SettingsStore.LegacyKeyCleanupGlobal,
    ];

    /// <summary>
    /// 切片公共复位：不依赖上一个切片留下的界面或设置现场。关书时 CloseBookAsync 会停止朗读、清空角色与语音错误、
    /// 卸载本书净化与目录规则；再把临时库中的设置键清成 null 并重新 Load 到现有视图模型，回到首次启动初态。
    /// </summary>
    private async Task ResetForSliceAsync()
    {
        _shell.ConfirmCancelCommand.Execute(null);
        Settings.FontManager.Close();
        Settings.Toc.Editor.Close();
        Settings.Replacement.Editor.Close();
        Settings.CloseSubPage();
        _shell.CloseDrawer();
        ReaderView.PinChrome(false);

        if (_shell.IsReaderOpen || Reader.IsBookOpen)
        {
            await _shell.CloseReaderCommand.ExecuteAsync(null);
            if (Reader.IsBookOpen) await Reader.CloseBookAsync();
            await Task.Delay(200);
        }
        Reader.IsTtsActive = false;
        Reader.Speech.Clear();

        // 先复位豆包假数据源并等掉残留的目录刷新任务，避免迟到的回调在清键后又把缓存写回临时库
        DoubaoFetch = _ => Task.FromResult(ProbeDoubaoVoices());
        if (Settings.SpeechSettings?.PendingDoubaoRefresh is { } pendingRefresh)
        {
            try { await pendingRefresh.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch { /* 上一个切片遗留拉取的失败不影响本切片初态 */ }
        }

        // 先落库并作废所有未触发的防抖保存，防止复位后旧防抖又把改动写回来
        await _store.FlushAsync();

        foreach (string key in SliceResetScalarKeys)
            await _library.SaveSettingAsync<string?>(key, null);
        foreach (string key in Typo.StorageKeys)
            await _library.SaveSettingAsync<string?>(key, null);

        foreach (var b in await _library.GetShelfAsync())
        {
            foreach (string key in new[]
            {
                SettingsStore.TocBookKey(b.Id),
                SettingsStore.ReplacementBookKey(b.Id),
                SettingsStore.LegacyCleanupBookKey(b.Id),
                SettingsStore.RoleVoicesKey(b.Id),
                SettingsStore.RoleManualKey(b.Id),
                SettingsStore.RoleFixedKey(b.Id),
                SettingsStore.RoleFixedDoubaoKey(b.Id),
            })
            {
                await _library.SaveSettingAsync<string?>(key, null);
            }
        }

        await Settings.LoadAsync();
        Settings.Toc.IsGlobalTab = true;
        Settings.Replacement.IsGlobalTab = true;
        Settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Service);
        SetThemeForProbe("纸白");
        await _store.FlushAsync();

        Reader.Search.Keyword = string.Empty;
        Reader.HideJumpBackCommand.Execute(null);
        _shell.BookDetail.CloseCoverPreviewCommand.Execute(null);
        if (_shell.IsDetailOpen)
            _shell.BookDetail.BackCommand.Execute(null);
        Shelf.CancelShelfNameDialogCommand.Execute(null);
        Shelf.ClosePopupsCommand.Execute(null);
        Shelf.Filter = string.Empty;
        Shelf.CardWidth = ShelfViewModel.DefaultCardWidth;
        await Shelf.SelectShelfAsync(null);
        foreach (var s in await _library.ListShelvesAsync())
            await _library.DeleteShelfAsync(s.Id);
        await Shelf.RefreshAsync();
        await Task.Delay(200);
        _window.UpdateLayout();
    }

    /// <summary>按测试书标题在书架里找书：书架按最后阅读时间倒序，跨切片后 FirstOrDefault 不一定是主测试书。</summary>
    private Data.Models.BookRecord? FindShelfBook(string title)
        => Shelf.Books.FirstOrDefault(b => b.Title == title)?.Book;

    /// <summary>打开主测试书《灯下漫记》并定位到指定章首（默认第 4 章满页正文，与原全量走查前半段现场一致）。</summary>
    private async Task OpenMainBookAsync(int chapterIndex = 3)
    {
        var book = FindShelfBook(ProbeTestData.MainBookTitle)
                   ?? throw new InvalidOperationException("书架未找到主测试书：" + ProbeTestData.MainBookTitle);
        await _shell.OpenBookAsync(book.FilePath);
        Settings.FontSize = 19;                    // 与原型默认字号（19）对齐后再比对
        Settings.IsSpacingNormal = true;          // 与原型默认行距（1.7）对齐
        if (chapterIndex >= 0 && chapterIndex < Reader.Chapters.Count)
            await Reader.GoToChapterCommand.ExecuteAsync(Reader.Chapters[chapterIndex]);
        await Task.Delay(700);
        ReaderView.ShowChrome();
        await Task.Delay(250);
        _window.UpdateLayout();
    }

    /// <summary>各切片的专属前置（公共复位已完成：未开书、纸白主题、抽屉关闭、规则与语音配置为默认）。</summary>
    private async Task SetupForSliceAsync(string name)
    {
        switch (name)
        {
            case "reader":
                // reader 段自己从书架主题截图开始
                break;
            case "shelf":
                // shelf 段从「全部书籍」初态开始，自行构造自定义书架
                break;
            case "toc":
                // 原基线进入 toc 时位于第 1 章首页（typo ⑧ 恢复默认还原到已保存进度 ch0p0），
                // DumpTocScrollAsync ⑨ 也明确按「首屏以内的章」验证回到原章后目录停在顶部。
                await OpenMainBookAsync(0);
                break;
            case "bottom":
                // 原流程 bottom 紧跟 chrome（chrome 会锁定并显示工具栏，由 bottom 在中段解锁）
                await OpenMainBookAsync();
                ReaderView.PinChrome(true);
                ReaderView.ShowChrome();
                await Task.Delay(300);
                break;
            case "running":
                // 原流程 running 紧跟 bottom（bottom 已解锁并早已收起工具栏，页眉页脚透明度稳定在 1）；
                // running ③ 断言隐去时 head=1，因此先把工具栏收起并等淡入落定再进断言。
                await OpenMainBookAsync();
                ReaderView.PinChrome(false);
                ReaderView.HideChrome(force: true);
                await Task.Delay(500);
                break;
            case "jumpback":
            case "select":
                // 原基线中这两段紧跟 typo ⑧ 的进度还原之后，现场为第 1 章首页（ch0p0）。
                await OpenMainBookAsync(0);
                break;
            case "tapzones":
            case "chrome":
            case "typo":
            case "tts":
            case "voice":
                await OpenMainBookAsync();
                break;
            case "cleanup":
            {
                // 净化段第 ① 项要求打开书落在第 1 章（含「（求月票）」标题）：重置本书阅读进度到章首
                if (FindShelfBook(ProbeTestData.CleanupBookTitle) is { } book)
                {
                    await _library.SaveProgressAsync(
                        book.Id, new Data.Models.ProgressSnapshot(0, 0, 0, DateTimeOffset.Now));
                }
                break;
            }
            case "toc-rules":
            {
                // 目录规则段第 ⑤ 项断言规则测试书的书签数恰好为 1：同进程重复运行时先清掉旧书签
                if (FindShelfBook(ProbeTestData.TocRuleBookTitle) is { } book)
                {
                    foreach (var bm in await _library.GetBookmarksAsync(book.Id))
                        await _library.RemoveBookmarkAsync(bm.Id);
                }
                break;
            }
            default:
                throw new InvalidOperationException("未知切片：" + name);
        }
    }

    private async Task RunSliceBodyAsync(string name, string dir)
    {
        switch (name)
        {
            case "reader": await DumpReaderBaseAsync(dir); break;
            case "tapzones": await DumpTapZonesAsync(dir); break;
            case "chrome": await DumpChromeTrigger(dir); break;
            case "bottom": await DumpBottomBar(dir); break;
            case "running": await DumpRunningBands(dir); break;
            case "typo": await DumpTypoPanelAsync(dir); break;
            case "jumpback": await DumpJumpBackAsync(dir); break;
            case "tts": await DumpTtsCombinedAsync(dir); break;
            case "voice": await DumpVoiceSettingsAsync(dir); break;
            case "select": await DumpSelectionAsync(dir); break;
            case "toc": await DumpTocAndDrawersAsync(dir); break;
            case "cleanup": await DumpCleanupAsync(dir); break;
            case "toc-rules": await DumpTocRulesAsync(dir); break;
            case "shelf": await DumpShelfAsync(dir); break;
            default: throw new InvalidOperationException("未知切片：" + name);
        }
    }

    /// <summary>每个切片跑完后的收尾（放在 finally）：关掉残留弹层与抽屉、解锁工具栏、停掉仍在进行的朗读并还原纸白主题。</summary>
    private async Task TeardownSliceAsync()
    {
        try
        {
            Settings.Toc.Editor.Close();
            Settings.Replacement.Editor.Close();
            Settings.CloseSubPage();
            _shell.CloseDrawer();
            ReaderView.PinChrome(false);
            if (Reader.IsTtsActive) await Reader.CloseBookAsync();
            SetThemeForProbe("纸白");
            DoubaoFetch = _ => Task.FromResult(ProbeDoubaoVoices());
            await _store.FlushAsync();
            await Task.Delay(150);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("UiProbe.Teardown", ex);
        }
    }

    private void SetThemeForProbe(string name)
        => Settings.PreviewTheme(Themes.ReaderThemes.Find(name));

    private static string Brush(Brush? b) => b is SolidColorBrush s ? s.Color.ToString() : b?.ToString() ?? "null";

    /// <summary>半透明强调色叠在底色的实际合成色，用于核对选中态对比度。</summary>
    private static Color Blend(Color fg, Color bg, double alpha)
        => Color.FromRgb(
            (byte)Math.Round(fg.R * alpha + bg.R * (1 - alpha)),
            (byte)Math.Round(fg.G * alpha + bg.G * (1 - alpha)),
            (byte)Math.Round(fg.B * alpha + bg.B * (1 - alpha)));

    private static double Contrast(Color a, Color b)
    {
        static double L(Color c)
        {
            double f(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * f(c.R) + 0.7152 * f(c.G) + 0.0722 * f(c.B);
        }
        double hi = Math.Max(L(a), L(b)), lo = Math.Min(L(a), L(b));
        return (hi + 0.05) / (lo + 0.05);
    }

    private (int Chapter, int Page) Position
        => (Reader.CurrentPage?.ChapterIndex ?? -1, Reader.CurrentPage?.PageIndex ?? -1);

    private async Task NextPageAsync()
    {
        await Reader.NextPageCommand.ExecuteAsync(null);
        await Task.Delay(200);
    }

    private async Task PrevPageAsync()
    {
        await Reader.PrevPageCommand.ExecuteAsync(null);
        await Task.Delay(200);
    }

    private void Snap(string dir, string file)
    {
        _window.UpdateLayout();
        SnapElement(dir, file, _window.RootGrid);
    }

    /// <summary>Popup 是独立视觉根，主窗 RenderTargetBitmap 截不到；单独渲染 Popup 子树用于核对浮层样式。</summary>
    private static void SnapPopup(string dir, string file, Popup popup)
    {
        if (popup.Child is FrameworkElement child) SnapElement(dir, file, child);
    }

    private static void SnapElement(string dir, string file, FrameworkElement element)
    {
        element.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(element);
        int w = (int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX);
        int h = (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY);
        if (w <= 0 || h <= 0) return;

        var bmp = new RenderTargetBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bmp.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(dir, file));
        encoder.Save(fs);
    }

    /// <summary>在视觉子树里找第一个指定类型的子元素（DataTemplate 里的控件没有 x:Name 句柄）。</summary>
    private static T? FindDescendantByName<T>(DependencyObject? root, string name) where T : FrameworkElement
    {
        if (root is null) return null;
        if (root is T match && match.Name == name) return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (FindDescendantByName<T>(VisualTreeHelper.GetChild(root, i), name) is { } found) return found;
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null) return null;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) return hit;
            if (FindDescendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>node 是否落在 ancestor 的视觉子树里（点命中测试用）。</summary>
    private static bool IsWithinVisual(DependencyObject node, DependencyObject ancestor)
    {
        while (node is Visual)
        {
            if (ReferenceEquals(node, ancestor)) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(30);
        }
        return condition();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) yield return hit;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    /// <summary>
    /// 全书绝对页码估算：前面的章取目录右侧的估算页数，加当前章内页序。
    /// 规范 v2.3 起回退提示改用章内页码，仅探针拿它做对照，用来证明文案里的页码确实不是全书绝对页码。
    /// </summary>
    private int AbsolutePageOf(int chapterIndex, int pageInChapter)
    {
        int abs = 0;
        for (int c = 0; c < chapterIndex && c < Reader.Chapters.Count; c++)
        {
            if (int.TryParse(Reader.Chapters[c].PageCount?.Replace(" 页", ""), out int est)) abs += est;
        }
        return abs + pageInChapter + 1;
    }
}
#endif

