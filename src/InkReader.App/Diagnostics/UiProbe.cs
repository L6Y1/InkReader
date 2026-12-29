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
internal sealed class UiProbe(MainWindow window, ShellViewModel shell, LibraryService library, SettingsStore store)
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
    internal static SpeechSettingsStore CreateSpeechSettings(SettingsStore store, LibraryService library)
        => new(
            store,
            library,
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
        SettingsStore.KeyIndent, SettingsStore.KeyFontFamily, SettingsStore.KeyTtsRate,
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
        Shelf.CancelShelfNameDialogCommand.Execute(null);
        Shelf.ClosePopupsCommand.Execute(null);
        Shelf.Filter = string.Empty;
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

    /// <summary>reader 切片：书架与主题基础截图、默认书第 4 章满页排版与跳章章名一致性（diag.txt）。</summary>
    private async Task DumpReaderBaseAsync(string dir)
    {
        SetThemeForProbe("纸白");
        await Task.Delay(700);
        Snap(dir, "01-shelf-light.png");

        SetThemeForProbe("夜间");
        await Task.Delay(350);
        Snap(dir, "02-shelf-night.png");
        SetThemeForProbe("纸白");
        await Task.Delay(250);

        // 合成 8 本书，检查网格列宽 / 间距 / 卡片比例（与原型书架子网格比对）
        var demo = new[]
        {
            ("长夜行舟", "沈孤鸿", 62), ("山河故人", "顾青衫", 31), ("拾遗录", "温不器", 88),
            ("雾中楼台", "白鹭洲", 5), ("剑与秤", "陆停云", 47), ("春山旧事", "苏篆", 100),
            ("纸上江湖", "丁一舟", 12), ("南巷书店", "陈晚灯", 74),
        };
        var fakes = new List<ShelfItemVm>();
        for (int i = 0; i < demo.Length; i++)
        {
            var rec = new Data.Models.BookRecord(i + 100, demo[i].Item1 + ".txt", demo[i].Item1,
                1024 * 1024, 3_600_000 + i * 120_000, "UTF-8",
                DateTimeOffset.Now, DateTimeOffset.Now.AddHours(-i), null);
            double pct = demo[i].Item3;
            fakes.Add(new ShelfItemVm
            {
                Title = rec.Title,
                Subtitle = $"{pct:0}% · 最近今天 12:{i:10}",
                VerticalTitle = rec.Title,
                CoverSubtitle = ShelfViewModel.WordCountShort(rec.TotalChars),
                CoverBrush = ShelfViewModel.CreateShelfVm(rec).CoverBrush,
                Percent = pct,
                Book = rec,
            });
        }
        ShelfView.ShowProbeBooks(fakes, $"· {fakes.Count} 本");
        await Task.Delay(400);
        Snap(dir, "00-shelf-grid.png");
        await Shelf.RefreshAsync();
        ShelfView.RestoreBooks();

        await OpenMainBookAsync();
        // 跳章后正文与章标题必须同属一章：正文来自 CurrentPage，章标题是版心控件的 HeaderText
        string heading = Reader.CurrentPage?.ChapterTitle ?? "";
        string headingCheck = Page.HeaderText == heading
            ? "OK"
            : $"FAIL header=\"{Page.HeaderText}\" chapter=\"{heading}\"";
        Snap(dir, "03-reader-light.png");
        var page = Reader.CurrentPage;
        File.WriteAllText(Path.Combine(dir, "diag.txt"),
            $"Page.FontSize={Page.FontSize} LineSpacing={Page.LineSpacing} ActualH={Page.ActualHeight} ContentW={Page.ContentWidth}\n" +
            $"pager.LineHeight={(Reader.Session.Pager as Text.WpfChapterPager)?.LineHeight} pages={page?.PageCount}\n" +
            $"lines={Page.PageLines?.Count} indent={Page.ParagraphIndentMode} gapEms={Page.ParagraphGapEms}\n" +
            $"view={Page.DebugMetrics} firstLine=\"{(Page.PageLines is { Count: > 0 } l ? l[0].Text : "")}\"\n" +
            $"win={_window.ActualWidth}x{_window.ActualHeight} shelfBody={ShelfView.ShelfBody.ActualWidth} contCard={ShelfView.ContinueCard.ActualWidth} width={ShelfView.ContinueCard.Width} max={ShelfView.ContinueCard.MaxWidth}\n" +
            $"chapterHeader={headingCheck}\n" +
            $"highlight={Page.HighlightStart}/{Page.HighlightLength}");
    }

    /// <summary>toc 切片：目录滚动与卷分组守卫（diag-toc.txt）、抽屉各页签与夜间截图、列表对比度（diag-contrast.txt）。</summary>
    private async Task DumpTocAndDrawersAsync(string dir)
    {
        _shell.CloseDrawer();
        await Task.Delay(350);
        await DumpTocScrollAsync(dir);

        _shell.OpenDrawer(DrawerTab.Toc);
        await Task.Delay(550);
        Snap(dir, "04-drawer-toc.png");

        _shell.OpenDrawer(DrawerTab.Search);
        await Task.Delay(450);
        Reader.Search.Keyword = "灯";
        await Reader.Search.SearchCommand.ExecuteAsync(null);
        await Task.Delay(1600);
        Snap(dir, "05-drawer-search.png");

        _shell.OpenDrawer(DrawerTab.Settings);
        await Task.Delay(450);
        Snap(dir, "06-drawer-settings.png");
        PanelSet.ScrollToEnd();          // 点击区在设置面板底部
        await Task.Delay(300);
        Snap(dir, "06b-drawer-settings-zones.png");
        PanelSet.ScrollToTop();

        SetThemeForProbe("夜间");
        await Task.Delay(350);
        Snap(dir, "07-drawer-settings-night.png");
        PanelSet.ScrollToEnd();
        await Task.Delay(300);
        Snap(dir, "07b-drawer-settings-zones-night.png");
        PanelSet.ScrollToTop();
        _shell.CloseDrawer();
        await Task.Delay(500);
        Snap(dir, "08-reader-night.png");

        SetThemeForProbe("纸白");
        await Task.Delay(300);
        _shell.CloseDrawer();

        // 书签面板
        await Reader.AddBookmarkCommand.ExecuteAsync(null);
        await Task.Delay(400);
        _shell.OpenDrawer(DrawerTab.Bookmarks);
        await Task.Delay(500);
        Snap(dir, "09-drawer-bookmarks.png");
        if (Drawer.BookmarkList.Items.Count > 1) Drawer.BookmarkList.SelectedIndex = 1;   // 覆盖选中态（强调底）对比度
        SetThemeForProbe("夜间");
        await Task.Delay(350);
        Snap(dir, "09b-drawer-bookmarks-night.png");
        _shell.OpenDrawer(DrawerTab.Toc);
        await Task.Delay(450);
        Snap(dir, "09c-drawer-toc-night.png");
        CheckListContrast(dir);
        SetThemeForProbe("纸白");
        _shell.CloseDrawer();
        await Task.Delay(400);

        // 回到书架：检查继续阅读卡（浅色）
        await _shell.CloseReaderCommand.ExecuteAsync(null);
        await Task.Delay(700);
        Snap(dir, "10-shelf-continue.png");
    }

    private void SetThemeForProbe(string name)
        => Settings.PreviewTheme(Themes.ReaderThemes.Find(name));

    /// <summary>
    /// 回归守卫：列表文字必须走当前主题的 text 令牌。
    /// 曾经因为 ListBox 主题默认样式把 Foreground 设成系统黑，夜间主题出现黑底黑字。
    /// </summary>
    private void CheckListContrast(string dir)
    {
        var lines = new List<string>();
        foreach (var (name, list) in new (string, System.Windows.Controls.ListBox)[]
                 { ("目录", Drawer.ChapterList), ("书签", Drawer.BookmarkList), ("搜索", Drawer.SearchList) })
        {
            string fg = Brush(list.Foreground);
            string itemFg = list.ItemContainerGenerator.ContainerFromIndex(0) is System.Windows.Controls.ListBoxItem row
                ? Brush(row.Foreground) : "n/a";
            bool ok = list.Foreground is SolidColorBrush b && b.Color != Colors.Black;
            lines.Add($"{name,-4} ListBox={fg} item={itemFg} theme.Text={Brush(Settings.Theme.ForegroundBrush)} ok={ok}");
        }
        File.WriteAllLines(Path.Combine(dir, "diag-contrast.txt"), lines);
    }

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

    /// <summary>
    /// 目录守卫（CHG-20261221-01 / -03）：
    /// ① 打开目录、从其它页签切到目录、滚走后重开时，当前章行完整可见且不被吸顶卷头遮挡，视口顶部显示当前章所属卷的卷头；
    /// ② 滚动时吸顶卷头跟随视口顶部所属卷切换，真实卷头到顶时由真实卷头接管（不出现两行卷头）；
    /// ③ 点击卷头（列表内与吸顶共用命令）收起当前卷：章节行隐藏、当前章选中清空但阅读位置不变，再点恢复；
    /// ④ 回到首屏以内的章时目录停在顶部；检查结束后恢复原阅读位置。
    /// </summary>
    private async Task DumpTocScrollAsync(string dir)
    {
        var lines = new List<string>();
        var list = Drawer.ChapterList;
        var sticky = Drawer.TocStickyHeader;
        var start = Position;
        // 最后一卷的第一章：首屏之外，用于验证打开定位、卷头吸顶与收起当前卷
        int target = Reader.TocGroups.Count > 0
            ? Math.Min(Reader.TocGroups[^1].StartChapter, Reader.Chapters.Count - 1)
            : Math.Min(20, Reader.Chapters.Count - 1);

        _shell.CloseDrawer();
        await Task.Delay(300);
        await Reader.GoToChapterCommand.ExecuteAsync(Reader.Chapters[target]);
        await Task.Delay(350);

        // ① 打开抽屉进入目录：当前章必须完整可见，顶部是当前章所属卷的卷头
        _shell.OpenDrawer(DrawerTab.Toc);
        await Task.Delay(500);
        lines.Add(DescribeToc("① 打开目录", target, expectScrolled: true));

        // ② 滚动到第二卷中间：吸顶卷头切换为第二卷
        int mid = Math.Max(0, target - 5);   // 第 16 章：仍在第二卷内
        ScrollToRow(mid, extra: 10);
        await Task.Delay(350);
        lines.Add(DescribeSticky("② 滚到第二卷中段", mid, expectVisible: true));

        // ③ 真实卷头到达视口顶部：吸顶层隐藏，由真实卷头接管（不出现两行卷头）
        var lastGroup = Reader.TocGroups.Count > 0 ? Reader.TocGroups[^1] : null;
        if (lastGroup is not null)
        {
            ScrollToOffset(RowTop(TocPos(lastGroup)));
            await Task.Delay(300);
            // 像素虚拟化混合行高时未实现的卷头按章节行高估算，落点会偏几像素：
            // 按卷头容器的真实位置校正到视口顶部，等价于用户把卷头正好滚到顶
            for (int k = 0; k < 4; k++)
            {
                if (list.ItemContainerGenerator.ContainerFromItem(lastGroup) is not ListBoxItem topRow) break;
                double y = topRow.TranslatePoint(new Point(0, 0), list).Y;
                if (Math.Abs(y) <= 1.5) break;
                ScrollToc(sv => sv.ScrollToVerticalOffset(sv.VerticalOffset + y));
                await Task.Delay(200);
            }
            bool handoff = sticky.Visibility != Visibility.Visible && RealHeaderAtTop(lastGroup);
            lines.Add($"③ 真实卷头接管: sticky={sticky.Visibility} 真实卷头在顶={RealHeaderAtTop(lastGroup)} "
                      + $"{(handoff ? "OK" : "FAIL")}");

            // ④ 两卷交界处：略滚过卷头，吸顶卷头已切换为最后一卷
            ScrollToc(sv => sv.ScrollToVerticalOffset(sv.VerticalOffset + 12));
            await Task.Delay(350);
            lines.Add(DescribeSticky("④ 两卷交界吸顶", Reader.Chapters[lastGroup.StartChapter].Index, expectVisible: true));
            Snap(dir, "04c-drawer-toc-boundary.png");

            // ⑤ 收起当前卷（列表内卷头按钮与吸顶卷头绑定同一个命令）：章节行隐藏、选中清空、
            //    阅读位置不变；卷头落在视口底部，上方由前面展开卷的章节填满，顶部吸顶仍有卷头
            var groupButton = list.ItemContainerGenerator.ContainerFromItem(lastGroup) is ListBoxItem groupRow
                ? FindDescendant<Button>(groupRow) : null;
            var currentChapter = Reader.Chapters[target];
            int beforeChapter = Position.Chapter;
            bool wiring = groupButton is not null && groupButton.Command is not null
                          && groupButton.CommandParameter == lastGroup
                          && sticky.Command is not null && sticky.CommandParameter == lastGroup
                          && ReferenceEquals(groupButton.Command, sticky.Command);
            groupButton?.Command?.Execute(groupButton.CommandParameter);
            await Task.Delay(450);
            bool collapsedBottom = GroupHeaderAtBottom(lastGroup);
            bool stickyEarlier = sticky.Visibility == Visibility.Visible
                                 && sticky.Content is TocGroupVm topGroup
                                 && topGroup.GroupIndex < lastGroup.GroupIndex;
            bool hidden = !Reader.TocItems.Contains(currentChapter)
                          && lastGroup is { IsExpanded: false, IsCollapsed: true }
                          && Reader.SelectedChapter is null
                          && Reader.Chapters[target].IsCurrent
                          && Position.Chapter == beforeChapter
                          && collapsedBottom && stickyEarlier;
            lines.Add($"⑤ 收起当前卷: 命令接通={wiring} 行隐藏={!Reader.TocItems.Contains(currentChapter)} "
                      + $"展开={lastGroup?.IsExpanded} "
                      + $"选中={(Reader.SelectedChapter is null ? "null" : Reader.SelectedChapter.Index.ToString())} "
                      + $"当前章={Position.Chapter} 卷头在底={collapsedBottom} "
                      + $"顶部卷头={(sticky.Content as TocGroupVm)?.Title ?? "隐藏"} "
                      + $"{(wiring && hidden ? "OK" : "FAIL")}");
            Snap(dir, "04b-drawer-toc-collapsed.png");

            // ⑥ 再点卷头展开：章节行回来、当前章重新选中
            var collapsedButton = list.ItemContainerGenerator.ContainerFromItem(lastGroup) is ListBoxItem collapsedRow
                ? FindDescendant<Button>(collapsedRow) : null;
            collapsedButton?.Command?.Execute(collapsedButton.CommandParameter);
            await Task.Delay(450);
            bool restored = lastGroup is { IsExpanded: true }
                            && Reader.TocItems.Contains(currentChapter)
                            && ReferenceEquals(Reader.SelectedChapter, currentChapter);
            lines.Add($"⑥ 再点展开: 展开={lastGroup?.IsExpanded} 行恢复={Reader.TocItems.Contains(currentChapter)} "
                      + $"选中={(Reader.SelectedChapter?.Index.ToString() ?? "null")} {(restored ? "OK" : "FAIL")}");

            // ⑥b 连续收起：第二卷收起（第一卷展开 → 第二卷贴底、上方由第一卷章节填满），
            //     再收起第三卷（第二卷已收起 → 第三卷贴底、第二卷卷头紧贴其上方、第一卷章节继续填充）
            if (Reader.TocGroups.Count >= 3)
            {
                var firstGroup = Reader.TocGroups[0];
                var secondGroup = Reader.TocGroups[1];
                var lastGroupVm = lastGroup!;
                Reader.ToggleTocGroupCommand.Execute(secondGroup);
                await Task.Delay(450);
                bool secondBottom = GroupHeaderAtBottom(secondGroup)
                                    && sticky.Visibility == Visibility.Visible
                                    && ReferenceEquals(sticky.Content, firstGroup);
                Reader.ToggleTocGroupCommand.Execute(lastGroupVm);
                await Task.Delay(450);
                double? secondAbove = GroupHeaderBottom(secondGroup);
                double? lastTop = GroupHeaderTop(lastGroupVm);
                bool stacked = lastGroupVm is { IsExpanded: false }
                               && secondGroup is { IsExpanded: false }
                               && GroupHeaderAtBottom(lastGroupVm)
                               && secondAbove is not null && lastTop is not null
                               && Math.Abs(secondAbove.Value - lastTop.Value) <= 1.5
                               && sticky.Visibility == Visibility.Visible
                               && ReferenceEquals(sticky.Content, firstGroup)
                               && Reader.SelectedChapter is null;
                lines.Add($"⑥b 连续收起: 第二卷贴底={secondBottom} 第三卷贴底={GroupHeaderAtBottom(lastGroupVm)} "
                          + $"第二卷紧贴第三卷上方={(secondAbove is not null && lastTop is not null && Math.Abs(secondAbove.Value - lastTop.Value) <= 1.5)} "
                          + $"顶部卷头={(sticky.Content as TocGroupVm)?.Title ?? "隐藏"} "
                          + $"{(secondBottom && stacked ? "OK" : "FAIL")}");

                // 恢复两次展开，供后续 ⑦ 定位当前章
                Reader.ToggleTocGroupCommand.Execute(secondGroup);
                await Task.Delay(300);
                Reader.ToggleTocGroupCommand.Execute(lastGroupVm);
                await Task.Delay(350);

                // ⑥b2 依次收起第一、二、三卷：全部收起后只剩三行卷头，从顶部开始依次紧贴排列；
                //      上方不留白、列表不再可滚动（不会滚出上下空白）
                Reader.ToggleTocGroupCommand.Execute(firstGroup);
                await Task.Delay(400);
                bool firstTopAligned = GroupHeaderTop(firstGroup) is { } ft && Math.Abs(ft) <= 1.5;
                Reader.ToggleTocGroupCommand.Execute(secondGroup);
                await Task.Delay(400);
                bool secondStacked = GroupHeaderBottom(firstGroup) is { } fb1
                                     && GroupHeaderTop(secondGroup) is { } st1
                                     && Math.Abs(fb1 - st1) <= 1.5;
                Reader.ToggleTocGroupCommand.Execute(lastGroupVm);
                await Task.Delay(400);
                bool allStacked = lastGroupVm is { IsExpanded: false }
                                  && secondGroup is { IsExpanded: false }
                                  && firstGroup is { IsExpanded: false }
                                  && GroupHeaderTop(firstGroup) is { } ft2 && Math.Abs(ft2) <= 1.5
                                  && GroupHeaderBottom(firstGroup) is { } fb2
                                  && GroupHeaderTop(secondGroup) is { } st2
                                  && Math.Abs(fb2 - st2) <= 1.5
                                  && GroupHeaderBottom(secondGroup) is { } fb3
                                  && GroupHeaderTop(lastGroupVm) is { } st3
                                  && Math.Abs(fb3 - st3) <= 1.5
                                  && sticky.Visibility != Visibility.Visible
                                  && Reader.TocItems.All(item => item is TocGroupVm)
                                  && TocScrollableHeight() < 0.5;
                lines.Add($"⑥b2 全部收起(顶部无留白): 第一卷在顶={firstTopAligned} 第二卷紧贴第一卷={secondStacked} "
                          + $"三卷依次紧贴且不可滚动={allStacked} 可滚={TocScrollableHeight():0} "
                          + $"{(firstTopAligned && secondStacked && allStacked ? "OK" : "FAIL")}");

                Snap(dir, "04e-drawer-toc-all-collapsed.png");

                // 恢复全部展开，供后续 ⑥c / ⑦
                Reader.ToggleTocGroupCommand.Execute(firstGroup);
                await Task.Delay(250);
                Reader.ToggleTocGroupCommand.Execute(secondGroup);
                await Task.Delay(250);
                Reader.ToggleTocGroupCommand.Execute(lastGroupVm);
                await Task.Delay(350);
            }

            // ⑥c 滚到列表最底：最后一章贴住视口底边，顶部吸顶与视口顶部实际内容一致，页面不露空白
            ScrollToc(sv => sv.ScrollToEnd());
            await Task.Delay(300);
            ScrollToc(sv => sv.ScrollToEnd());
            await Task.Delay(400);
            var lastChapter = Reader.Chapters[^1];
            double endOffset = FindDescendant<ScrollViewer>(list)?.VerticalOffset ?? -1;
            bool endOk = RowAtBottom(lastChapter) && TopContentMatchesSticky(endOffset);
            lines.Add($"⑥c 滚到列表末尾: 最后一章贴底={RowAtBottom(lastChapter)} "
                      + $"顶部={(TopContentMatchesSticky(endOffset) ? "正确" : "错误")} "
                      + $"顶部卷头={(sticky.Content as TocGroupVm)?.Title ?? "隐藏"} {(endOk ? "OK" : "FAIL")}");
            Snap(dir, "04d-drawer-toc-end.png");
        }

        // ⑦ 先把目录滚回顶部，再切到其它页签，然后切回目录：同样回到当前章
        ScrollToc(sv => sv.ScrollToTop());
        await Task.Delay(200);
        bool topFirst = (FindDescendant<ScrollViewer>(list)?.VerticalOffset ?? -1) < 0.5;
        _shell.OpenDrawer(DrawerTab.Search);
        await Task.Delay(350);
        _shell.TocTabSelected = true;   // 等价于点击分段控件的「目录」
        await Task.Delay(500);
        lines.Add(DescribeToc($"⑦ 切到目录(切之前已滚回顶部={topFirst})", target, expectScrolled: true));

        // ⑧ 在目录里手动滚回顶部后关闭抽屉，再重新打开：仍回到当前章
        ScrollToc(sv => sv.ScrollToTop());
        await Task.Delay(200);
        _shell.CloseDrawer();
        await Task.Delay(350);
        _shell.OpenDrawer(DrawerTab.Toc);
        await Task.Delay(500);
        lines.Add(DescribeToc("⑧ 滚走后重开", target, expectScrolled: true));

        // ⑨ 恢复：回到原来的章（首屏以内），目录停在顶部且当前章可见
        _shell.CloseDrawer();
        await Task.Delay(300);
        await Reader.GoToChapterCommand.ExecuteAsync(Reader.Chapters[start.Chapter]);
        await Task.Delay(350);
        _shell.OpenDrawer(DrawerTab.Toc);
        await Task.Delay(500);
        lines.Add(DescribeToc($"⑨ 回到第 {start.Chapter + 1} 章", start.Chapter, expectScrolled: false));
        _shell.CloseDrawer();
        await Task.Delay(350);
        var end = Position;
        lines.Add($"位置恢复: ch{end.Chapter}p{end.Page} (expect ch{start.Chapter}p{start.Page}) "
                  + $"{(end == start ? "OK" : "FAIL")}");

        File.WriteAllLines(Path.Combine(dir, "diag-toc.txt"), lines);

        void ScrollToc(Action<ScrollViewer> action)
        {
            if (FindDescendant<ScrollViewer>(list) is { } sv) action(sv);
        }

        void ScrollToOffset(double offset)
        {
            if (FindDescendant<ScrollViewer>(list) is not { } sv) return;
            sv.ScrollToVerticalOffset(Math.Clamp(offset, 0, Math.Max(0, sv.ScrollableHeight)));
        }

        void ScrollToRow(int chapterIndex, double extra)
        {
            if (chapterIndex < 0 || chapterIndex >= Reader.Chapters.Count) return;
            int pos = Reader.TocItems.IndexOf(Reader.Chapters[chapterIndex]);
            if (pos >= 0) ScrollToOffset(RowTop(pos) + extra);
        }

        int TocPos(object item) => Reader.TocItems.IndexOf(item);

        double RowTop(int tocPosition)
        {
            double y = 0;
            for (int i = 0; i < tocPosition && i < Reader.TocItems.Count; i++)
            {
                y += Reader.TocItems[i] switch
                {
                    TocGroupVm => 34,
                    _ => 38,
                };
            }
            return y;
        }

        int GroupIndexOfChapter(int chapterIndex)
            => chapterIndex >= 0 && chapterIndex < Reader.Chapters.Count
                ? Reader.Chapters[chapterIndex].GroupIndex : -1;

        TocGroupVm? GroupOf(int chapterIndex)
        {
            int g = GroupIndexOfChapter(chapterIndex);
            return g >= 0 && g < Reader.TocGroups.Count ? Reader.TocGroups[g] : null;
        }

        bool RealHeaderAtTop(TocGroupVm group)
        {
            if (list.ItemContainerGenerator.ContainerFromItem(group) is not ListBoxItem row) return false;
            var p = row.TranslatePoint(new Point(0, 0), list);
            return Math.Abs(p.Y) < 1.5;
        }

        double? GroupHeaderTop(TocGroupVm group)
            => list.ItemContainerGenerator.ContainerFromItem(group) is ListBoxItem row
                ? row.TranslatePoint(new Point(0, 0), list).Y
                : null;

        double? GroupHeaderBottom(TocGroupVm group)
            => list.ItemContainerGenerator.ContainerFromItem(group) is ListBoxItem row
                ? row.TranslatePoint(new Point(0, 0), list).Y + row.ActualHeight
                : null;

        bool GroupHeaderAtBottom(TocGroupVm group)
        {
            if (list.ItemContainerGenerator.ContainerFromItem(group) is not ListBoxItem row) return false;
            var p = row.TranslatePoint(new Point(0, 0), list);
            return p.Y >= -0.5 && Math.Abs(p.Y + row.ActualHeight - list.ActualHeight) <= 1.5;
        }

        bool RowAtBottom(ChapterItemVm chapter)
        {
            if (list.ItemContainerGenerator.ContainerFromItem(chapter) is not ListBoxItem row) return false;
            var p = row.TranslatePoint(new Point(0, 0), list);
            double stickyHeight = sticky.Visibility == Visibility.Visible ? sticky.ActualHeight : 0;
            return p.Y >= stickyHeight - 0.5
                   && Math.Abs(p.Y + row.ActualHeight - list.ActualHeight) <= 1.5;
        }

        double TocScrollableHeight()
            => FindDescendant<ScrollViewer>(list) is { } sv ? sv.ScrollableHeight : 0;

        /// <summary>
        /// 吸顶卷头必须与视口顶部实际所在的行一致（用已实现容器的真实位置判断，避免虚拟化估算偏差）；
        /// 视口顶恰好落在真实卷头上时由真实卷头接管。顶部行未实现或已滚出内容区都算错误。
        /// </summary>
        bool TopContentMatchesSticky(double offset)
        {
            var items = Reader.TocItems;
            if (items.Count == 0) return true;
            int idx = -1;
            double y = 0;
            for (int i = 0; i < items.Count; i++)
            {
                if (list.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem row) continue;
                double ry = row.TranslatePoint(new Point(0, 0), list).Y;
                if (ry <= 1.5 && ry + row.ActualHeight > 1.5)
                {
                    idx = i;
                    y = ry;
                    break;
                }
            }
            if (idx < 0) return false;   // 视口顶部没有真实行：滚动越界或空白
            if (items[idx] is TocGroupVm header)
            {
                if (Math.Abs(y) <= 1.5)
                    return sticky.Visibility != Visibility.Visible && RealHeaderAtTop(header);
                return sticky.Visibility == Visibility.Visible && ReferenceEquals(sticky.Content, header);
            }
            if (items[idx] is ChapterItemVm ch && ch.GroupIndex >= 0
                && ch.GroupIndex < Reader.TocGroups.Count)
                return sticky.Visibility == Visibility.Visible
                       && ReferenceEquals(sticky.Content, Reader.TocGroups[ch.GroupIndex]);
            return true;
        }

        string DescribeSticky(string label, int chapterIndex, bool expectVisible)
        {
            var expected = GroupOf(chapterIndex);
            bool visible = sticky.Visibility == Visibility.Visible;
            var content = sticky.Content as TocGroupVm;
            bool ok = expected is null
                ? !visible
                : expectVisible
                    ? visible && ReferenceEquals(content, expected)
                    : !visible;
            return $"{label}: 期望={expected?.Title ?? "无"} 吸顶={(visible ? content?.Title ?? "?" : "隐藏")} "
                   + $"{(ok ? "OK" : "FAIL")}";
        }

        string DescribeToc(string label, int expectedChapter, bool expectScrolled)
        {
            var scroller = FindDescendant<ScrollViewer>(list);
            double offset = scroller?.VerticalOffset ?? -1;
            double viewport = list.ActualHeight;
            bool visible = false;
            double rowTop = 0, rowBottom = 0;
            if (list.SelectedItem is ChapterItemVm selected
                && list.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem row)
            {
                var p = row.TranslatePoint(new Point(0, 0), list);
                rowTop = p.Y;
                rowBottom = p.Y + row.ActualHeight;
                double stickyHeight = sticky.Visibility == Visibility.Visible ? sticky.ActualHeight : 0;
                visible = rowTop >= stickyHeight - 0.5 && rowBottom <= viewport + 0.5;
            }
            int index = (list.SelectedItem as ChapterItemVm)?.Index ?? -1;
            bool offsetOk = expectScrolled ? offset > 0 : offset < 0.5;
            bool topOk = TopContentMatchesSticky(offset);
            double total = RowTop(Reader.TocItems.Count);
            // 虚拟化像素滚动的可滚动高度按已实现行估算，滚动器自身可能多出 2px 余量，留 4px 容差
            bool noBlank = offset <= Math.Max(0, total - viewport) + 4;
            bool ok = index == expectedChapter && visible && offsetOk && topOk && noBlank;
            return $"{label}: 选中={index}(expect {expectedChapter}) offset={offset:0} 视口高={viewport:0} "
                   + $"当前行=[{rowTop:0},{rowBottom:0}] 可见={(visible ? "是" : "否")} "
                   + $"顶部={(topOk ? "正确" : "错误")} 无空白={(noBlank ? "是" : "否")} {(ok ? "OK" : "FAIL")}";
        }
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

    /// <summary>
    /// 点击区自检：九宫格结构 + 默认映射 + 正中格「开合上下边栏」与左右列翻页实际生效。
    /// 之前的翻页热区是写死的左右两块，改成可配置九宫格后容易悄悄退化，这里留一道守卫。
    /// </summary>
    private async Task DumpTapZonesAsync(string dir)
    {
        var map = Settings.TapZones.Map;
        var grid = ReaderView.TapZoneGrid;
        var lines = new List<string>
        {
            $"map      = {string.Join(",", map.ToStorage())}",
            $"cells    = {grid.Children.Count} rows={grid.RowDefinitions.Count} cols={grid.ColumnDefinitions.Count}",
        };

        for (int i = 0; i < grid.Children.Count; i++)
        {
            if (grid.Children[i] is not Grid cell) continue;
            string action = TapZoneMap.ToId(map[i]);
            string cursor = cell.Cursor?.ToString() ?? "inherit";
            lines.Add($"{i}:{action} cursor={cursor} hint={cell.Children.Count}");
        }

        // 正中格默认开合边栏：连点两次应回到原状态
        bool before = ReaderView.ChromeVisible;
        if (grid.Children.Count > 4)
        {
            await ReaderView.TapZoneAsync(4);
            bool opened = ReaderView.ChromeVisible;
            await ReaderView.TapZoneAsync(4);
            lines.Add($"center tap: {before} -> {opened} -> {ReaderView.ChromeVisible}");
        }

        // 右列下一页 → 左列上一页：页码应 +1 后回到原页
        if (Reader.IsBookOpen)
        {
            var (chapter, page) = Position;
            await ReaderView.TapZoneAsync(2);
            await Task.Delay(250);
            var after = Position;
            lines.Add($"next tap: ch{chapter}p{page} -> ch{after.Chapter}p{after.Page}");
            await ReaderView.TapZoneAsync(0);
            await Task.Delay(250);
            after = Position;
            lines.Add($"prev tap: ch{after.Chapter}p{after.Page} (expect ch{chapter}p{page})");
        }

        // 锁定语义：正中格唤出（锁定）后翻页，边栏不得被收起、锁定不得被清掉
        if (grid.Children.Count > 4)
        {
            await ReaderView.TapZoneAsync(4);          // 唤出并锁定
            bool pinnedBefore = ReaderView.ChromePinned;
            bool visibleBefore = ReaderView.ChromeVisible;
            await ReaderView.TapZoneAsync(2);          // 翻一页
            await Task.Delay(250);
            lines.Add($"pin+flip: pinned {pinnedBefore}->{ReaderView.ChromePinned}, visible {visibleBefore}->{ReaderView.ChromeVisible}"
                      + " (expect True->True, True->True)");
            await ReaderView.TapZoneAsync(4);          // 再次点击正中格收起
            await Task.Delay(250);
            lines.Add($"pin released: pinned={ReaderView.ChromePinned} visible={ReaderView.ChromeVisible} (expect False False)");

            // 翻回原页：探针不应改变阅读位置，否则后续截图会漂移
            await ReaderView.TapZoneAsync(0);
            await Task.Delay(250);
        }

        // 持久化往返：改一格动作 → 从库里读回 → 恢复默认（避免污染本机配置）
        await Settings.TapZones.SetMapAsync(map.Next(4));   // chrome → bookmark
        string[]? saved = await _library.GetSettingAsync<string[]>(SettingsStore.KeyTapZones);
        await Settings.TapZones.SetMapAsync(TapZoneMap.Default);
        lines.Add($"persist  = {string.Join(",", saved ?? [])} (index4 expect bookmark)");

        File.WriteAllLines(Path.Combine(dir, "diag-tapzones.txt"), lines);
    }

    /// <summary>
    /// 朗读页签（规范 v2.7 §3.12）：5 个页签单行不截断、三张角色面板与固定高 176 / 组内搜索 /
    /// 固定与删除 / 音色选择子页（与设置共用的选择器固定高 240）/ 未配置密钥时可去设置。
    /// 播放态用视图模型属性模拟，不联网、不出声；固定表的改动用临时库，结束后恢复。
    /// </summary>
    private async Task DumpTtsPanelAsync(List<string> lines, string dir)
    {
        _shell.OpenDrawer(DrawerTab.Tts);
        await Task.Delay(450);
        var panel = Drawer.PanelTts;

        // ① 5 个页签在抽屉宽度内单行放下
        var seg = Drawer.SegBar;
        double maxRight = 0;
        foreach (var child in seg.Children.OfType<FrameworkElement>())
        {
            var pt = child.TranslatePoint(new Point(child.ActualWidth, 0), seg);
            maxRight = Math.Max(maxRight, pt.X);
        }
        bool fit = seg.Children.Count == 5 && maxRight <= seg.ActualWidth + 0.5;
        lines.Add($"① 页签: 段数={seg.Children.Count} 最右={maxRight:0} 可用={seg.ActualWidth:0} {(fit ? "OK" : "FAIL")}");

        // ② 未开始（系统朗读）：四态里的「系统朗读未开始」——显示「开始朗读」与切换 AI 卡，还没有角色；
        //    平台角标不显示（系统音色与云平台无关，BUG-18）；状态徽标「未开始」
        await Settings.SpeechSettings!.SetModeAsync(TtsReadMode.System);
        await Task.Delay(200);
        bool idle = panel.SpeechStartButton.Visibility == Visibility.Visible
                    && Reader.SpeechPhase == SpeechHomePhase.System
                    && panel.SpeechSystemPane.Visibility == Visibility.Visible
                    && panel.SpeechSwitchAiButton.Visibility == Visibility.Visible
                    && panel.SpeechPillLabel.Text == "未开始"
                    && panel.SpeechStageLabel.Text == "使用系统自带语音，无需配置"
                    && !Reader.Speech.HasRoles
                    && Reader.Speech.FixedGroup.Total == 0
                    && Reader.Speech.TempGroup.Total == 0
                    && panel.SpeechProviderBadge.Visibility != Visibility.Visible;
        lines.Add($"② 未开始(系统朗读): 阶段={Reader.SpeechPhase} 开始按钮={panel.SpeechStartButton.Visibility} 切换AI卡={panel.SpeechSwitchAiButton.Visibility} "
                  + $"徽标=「{panel.SpeechPillLabel.Text}」 服务行=「{panel.SpeechStageLabel.Text}」 有角色={Reader.Speech.HasRoles} "
                  + $"平台角标={panel.SpeechProviderBadge.Visibility} {(idle ? "OK" : "FAIL")}");
        Snap(dir, "14-drawer-tts-idle.png");

        // ③ 播放态（模拟）：四态里的「播放中」——三张角色面板（旁白 / 固定角色 / 临时角色）+ 固定高 176 + 搜索 + 固定操作
        var catalog = Reader.Speech.Catalog;
        await Settings.SpeechSettings!.SetModeAsync(TtsReadMode.Cloud);
        Reader.Speech.LoadRoster(
        [
            new SpeechRoleEntry(SpeechScript.NarratorSpeaker, RoleGender.Unknown, catalog.NarratorVoiceId, IsFixed: false, IsPresent: true),
            new SpeechRoleEntry("林晚", RoleGender.Female, "403019", IsFixed: false, IsPresent: true),
            new SpeechRoleEntry("沈知白", RoleGender.Male, "402002", IsFixed: true, IsPresent: true),
            new SpeechRoleEntry("周伯", RoleGender.Unknown, catalog.NarratorVoiceId, IsFixed: true, IsPresent: false),
        ]);
        Reader.Speech.SetCurrentSpeaker("林晚");
        Reader.IsTtsActive = true;
        Reader.TtsSpeaker = "林晚";
        Reader.TtsVoiceName = catalog.NameOf("403019");
        Reader.TtsLinePreview = "你当真以为，那封信是我写的？那你把砚台底下压着的东西，当什么。";
        Reader.TtsLineIndex = 1;
        Reader.TtsLineCount = 4;
        await Task.Delay(250);

        var tempRole = Reader.Speech.TempGroup.Present[0];
        // 播放中副行：第 N 页 · 第 2 / 4 段 · 约剩 8 分钟（(4-1)×2.6≈7.8 向上取整）
        int remain = ReaderViewModel.EstimateRemainMinutes(4, 1);
        bool panelsOk = Reader.Speech.HasRoles
                        && Reader.SpeechPhase == SpeechHomePhase.Playing
                        && panel.SpeechPlayingPane.Visibility == Visibility.Visible
                        && panel.SpeechPillLabel.Text == "正在朗读"
                        && panel.SpeechStageLabel.Text == $"第 {Reader.CurrentPage?.PageIndex + 1 ?? 0} 页 · 第 2 / 4 段 · 约剩 {remain} 分钟"
                        && remain == 8
                        && panel.SpeechPlayNote.Visibility == Visibility.Visible
                        && panel.SpeechStopButton.Visibility == Visibility.Visible
                        && panel.SpeechPauseButton.Visibility == Visibility.Visible
                        && Reader.Speech.Narrator is not null
                        && Reader.Speech.FixedGroup.Present.Count == 1
                        && Reader.Speech.FixedGroup.Missing.Count == 1
                        && Reader.Speech.TempGroup.Present.Count == 1
                        && panel.SpeechFixedDivider.Visibility == Visibility.Visible
                        && panel.SpeechFixedCountLabel.Text == "2"
                        && panel.SpeechTempCountLabel.Text == "1"
                        && tempRole.IsCurrent
                        && panel.SpeechProviderBadge.Visibility == Visibility.Visible;
        bool heightsOk = Math.Abs(panel.SpeechFixedListScroller.ActualHeight - 176) < 1.5
                         && Math.Abs(panel.SpeechTempListScroller.ActualHeight - 176) < 1.5;
        lines.Add($"③ 角色面板: 阶段={Reader.SpeechPhase} 徽标=「{panel.SpeechPillLabel.Text}」 服务副行=「{panel.SpeechStageLabel.Text}」 "
                  + $"固定出场={Reader.Speech.FixedGroup.Present.Count} 未出场={Reader.Speech.FixedGroup.Missing.Count} "
                  + $"临时={Reader.Speech.TempGroup.Present.Count} 计数={panel.SpeechFixedCountLabel.Text}/{panel.SpeechTempCountLabel.Text} "
                  + $"当前角色={tempRole.IsCurrent} 角标={panel.SpeechProviderBadge.Visibility} "
                  + $"列表高={panel.SpeechFixedListScroller.ActualHeight:0}/{panel.SpeechTempListScroller.ActualHeight:0} "
                  + $"{(panelsOk && heightsOk ? "OK" : "FAIL")}");

        // 组内搜索：只筛本组、计数变「命中 / 总数」、无命中给文案且高度不变、清空恢复
        Reader.Speech.FixedGroup.Query = "沈";
        await Task.Delay(120);
        string searchCount = panel.SpeechFixedCountLabel.Text;
        bool searchOk = Reader.Speech.FixedGroup.Present.Count == 1
                        && Reader.Speech.FixedGroup.Missing.Count == 0
                        && searchCount == "1 / 2"
                        && panel.SpeechFixedDivider.Visibility != Visibility.Visible
                        && (panel.SpeechFixedPresentList.Tag as string) == "沈";
        Reader.Speech.FixedGroup.Query = "无此人";
        await Task.Delay(120);
        bool noMatchOk = Reader.Speech.FixedGroup.ShowEmpty
                         && panel.SpeechFixedEmpty.Visibility == Visibility.Visible
                         && panel.SpeechFixedEmpty.Text == "没有匹配的固定角色"
                         && Math.Abs(panel.SpeechFixedListScroller.ActualHeight - 176) < 1.5;
        Reader.Speech.FixedGroup.Query = string.Empty;
        await Task.Delay(120);
        lines.Add($"④ 组内搜索: 命中计数={searchCount} 无命中={panel.SpeechFixedEmpty.Text} "
                  + $"搜索联动={(searchOk && noMatchOk ? "OK" : "FAIL")}");

        // 固定 / 删除固定：临时角色移入固定组出场段，删除后落回临时组
        await Reader.Speech.ToggleFixedCommand.ExecuteAsync(tempRole);
        await Task.Delay(150);
        bool pinOk = tempRole.IsFixed
                     && Reader.Speech.FixedGroup.Present.Count == 2
                     && Reader.Speech.FixedGroup.Missing.Count == 1
                     && Reader.Speech.FixedGroup.CountText == "3"
                     && Reader.Speech.TempGroup.Total == 0
                     && Reader.Speech.TempGroup.EmptyText == "本章角色都已设为固定。"
                     && tempRole.PinTooltip == "删除固定角色";
        await Reader.Speech.ToggleFixedCommand.ExecuteAsync(tempRole);
        await Task.Delay(150);
        bool unpinOk = !tempRole.IsFixed
                       && Reader.Speech.FixedGroup.Total == 2
                       && Reader.Speech.TempGroup.Total == 1
                       && tempRole.PinTooltip == "设为固定角色";
        lines.Add($"⑤ 固定/删除: 设为固定={Reader.Speech.FixedGroup.Total} 删除后临时={Reader.Speech.TempGroup.Total} "
                  + $"{(pinOk && unpinOk ? "OK" : "FAIL")}");
        Snap(dir, "14b-drawer-tts-playing.png");

        SetThemeForProbe("夜间");
        await Task.Delay(350);
        Snap(dir, "14c-drawer-tts-night.png");
        SetThemeForProbe("纸白");
        await Task.Delay(250);

        // ⑥ 音色选择子页：与角色列表互斥、共用选择器固定高 228、选定自动返回并只改本章临时音色
        Reader.Speech.OpenRolePickerCommand.Execute(tempRole);
        await Task.Delay(350);
        int expectedOptions = catalog.VoicesIn(catalog.ResolveTierId(Settings.SpeechSettings!.TierId)).Count;
        var picker = panel.SpeechPickPicker;
        bool pickOpen = Reader.Speech.IsPickingVoice
                        && panel.SpeechHomeScroll.Visibility != Visibility.Visible
                        && panel.SpeechPickScroll.Visibility == Visibility.Visible
                        && panel.SpeechPickName.Text == "林晚"
                        && panel.SpeechPickSub.Text == $"临时角色 · 当前 {Reader.Speech.VoiceLabel(tempRole.VoiceId)}"
                        && panel.SpeechPickNote.Text.StartsWith("选定音色后自动返回角色列表")
                        && Reader.Speech.Picker.Options.Count == expectedOptions
                        && Reader.Speech.Picker.TierChips.Count == catalog.Tiers.Count + 1
                        && Reader.Speech.Picker.HasTierFilter
                        && Reader.Speech.Picker.ShowTierSummary
                        && picker.TierChipList.Visibility == Visibility.Visible
                        && Reader.Speech.Picker.Options.Count(o => o.IsCurrent) == 1
                        && Math.Abs(picker.VoiceListScroller.ActualHeight - 228) < 1.5;
        lines.Add($"⑥ 选择子页: 列表页可见={panel.SpeechHomeScroll.Visibility} 子页可见={panel.SpeechPickScroll.Visibility} "
                  + $"角色={panel.SpeechPickName.Text} 副行=\"{panel.SpeechPickSub.Text}\" 可选音色={Reader.Speech.Picker.Options.Count} "
                  + $"列表高={picker.VoiceListScroller.ActualHeight:0} {(pickOpen ? "OK" : "FAIL")}");
        Snap(dir, "14e-drawer-tts-pick.png");

        var picked = Reader.Speech.Picker.Options.First(o => !o.IsCurrent);
        Reader.Speech.Picker.SelectCommand.Execute(picked);
        await Task.Delay(300);
        bool pickSelectOk = !Reader.Speech.IsPickingVoice
                            && panel.SpeechHomeScroll.Visibility == Visibility.Visible
                            && panel.SpeechPickScroll.Visibility != Visibility.Visible
                            && tempRole.VoiceId == picked.Id
                            && Reader.Speech.TempGroup.Present.Count == 1;
        lines.Add($"⑦ 选定音色: 临时角色音色={tempRole.VoiceId} 期望={picked.Id} 返回列表={panel.SpeechHomeScroll.Visibility} "
                  + $"{(pickSelectOk ? "OK" : "FAIL")}");

        // ⑧ 未配置密钥：走一次真实的「开始朗读」，应出提示条与「打开设置」，不启动播放；
        //    四态应落在「未配置」（清单：SecretId / SecretKey 尚未填写；主按钮是去完成设置而非开始朗读）
        Reader.IsTtsActive = false;
        Reader.Speech.Clear();
        await Task.Delay(120);
        await Reader.ToggleTtsCommand.ExecuteAsync(null);
        await Task.Delay(350);
        bool nokeyChecklistOk = Reader.SpeechPhase == SpeechHomePhase.Unconfigured
                                && panel.SpeechUnconfiguredPane.Visibility == Visibility.Visible
                                && panel.SpeechGoSetupButton.IsVisible
                                && !panel.SpeechStartButton.IsVisible
                                && panel.SpeechPillLabel.Text == "待配置"
                                && Reader.SpeechChecklist.Count == 1
                                && Reader.SpeechChecklist[0].Title == "SecretId / SecretKey"
                                && !Reader.SpeechChecklist[0].IsOk
                                && Reader.SpeechChecklistLeft == 1
                                && panel.SpeechChecklistHead.Text == "开始前还差 1 项"
                                && panel.SpeechStageLabel.Text == "还需要 1 项配置才能开始";
        bool nokeyOk = Reader.HasSpeechError
                       && Reader.SpeechErrorCanOpenSettings
                       && panel.SpeechSettingsButton.IsVisible
                       && !Reader.IsTtsActive
                       && Reader.TtsLineCount == 4;
        lines.Add($"⑧ 未配置: 阶段={Reader.SpeechPhase} 清单={Reader.SpeechChecklist.Count} 行=「{panel.SpeechChecklistHead.Text}」 "
                  + $"主按钮=去设置:{panel.SpeechGoSetupButton.IsVisible} 徽标=「{panel.SpeechPillLabel.Text}」 服务副行=「{panel.SpeechStageLabel.Text}」 "
                  + $"HasError={Reader.HasSpeechError} 可去设置={Reader.SpeechErrorCanOpenSettings} "
                  + $"按钮={panel.SpeechSettingsButton.IsVisible} 播放中={Reader.IsTtsActive} 段数={Reader.TtsLineCount} "
                  + $"{(nokeyOk && nokeyChecklistOk ? "OK" : "FAIL")}");
        Snap(dir, "14d-drawer-tts-nokey.png");

        // ⑨ 豆包平台，未填密钥、目录为空：角标换豆包、常驻目录提示条出现，点「开始朗读」先报缺 API Key 不新增第二条
        await Settings.SpeechSettings!.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        await Task.Delay(350);
        bool doubaoBadgeOk = Reader.Speech.ProviderBadge == "豆包 3.0 · 24k"
                             && Reader.Speech.ProviderName == DoubaoVoiceCatalog.DisplayName
                             && Reader.ShowCatalogMissing
                             && panel.SpeechCatalogMissingBanner.Visibility == Visibility.Visible
                             && panel.SpeechCatalogMissingLabel.Text == Reader.CatalogMissingText
                             && panel.SpeechCatalogSettingsButton.Visibility == Visibility.Visible
                             && Reader.SpeechPhase == SpeechHomePhase.Unconfigured
                             && Reader.SpeechChecklist.Count == 2
                             && Reader.SpeechChecklistLeft == 2
                             && panel.SpeechChecklistHead.Text == "开始前还差 2 项"
                             && panel.SpeechStageLabel.Text == "还需要 2 项配置才能开始";
        lines.Add($"⑨ 豆包目录未获取: 阶段={Reader.SpeechPhase} 清单={Reader.SpeechChecklist.Count} 行=「{panel.SpeechChecklistHead.Text}」 "
                  + $"角标=\"{Reader.Speech.ProviderBadge}\" 平台=\"{Reader.Speech.ProviderName}\" "
                  + $"常驻提示条={panel.SpeechCatalogMissingBanner.Visibility} 文案=「{panel.SpeechCatalogMissingLabel.Text}」 "
                  + $"打开设置按钮={panel.SpeechCatalogSettingsButton.Visibility} "
                  + $"{(doubaoBadgeOk ? "OK" : "FAIL")}");

        await Reader.ToggleTtsCommand.ExecuteAsync(null);
        await Task.Delay(350);
        const string missingApiKeyText = "AI 分角色朗读需要先填写火山引擎豆包 3.0 的 API Key，请到「设置 · 朗读」里填写。";
        bool doubaoNoKeyOk = Reader.HasSpeechError
                             && Reader.SpeechErrorText == missingApiKeyText
                             && Reader.SpeechErrorCanOpenSettings
                             && panel.SpeechErrorLabel.Visibility == Visibility.Visible
                             && panel.SpeechErrorLabel.Text == missingApiKeyText
                             && panel.SpeechSettingsButton.Visibility == Visibility.Visible
                             && !Reader.IsTtsActive
                             && Reader.ShowCatalogMissing
                             && panel.SpeechCatalogMissingBanner.Visibility == Visibility.Visible;
        lines.Add($"⑩ 豆包缺 API Key: HasError={Reader.HasSpeechError} 文案=「{Reader.SpeechErrorText}」 "
                  + $"错误条={panel.SpeechErrorLabel.Visibility} 去设置={panel.SpeechSettingsButton.Visibility} "
                  + $"提示条={panel.SpeechCatalogMissingBanner.Visibility} 播放中={Reader.IsTtsActive} "
                  + $"{(doubaoNoKeyOk ? "OK" : "FAIL")}");
        await WaitToastGoneAsync();
        Snap(dir, "14f-drawer-tts-doubao-missing.png");

        // ⑪ 目录为空时点角色行：不进子页，只 toast 提示去刷新音色列表
        Reader.Speech.LoadRoster(
        [
            new SpeechRoleEntry(SpeechScript.NarratorSpeaker, RoleGender.Unknown, string.Empty, IsFixed: false, IsPresent: true),
            new SpeechRoleEntry("林晚", RoleGender.Female, "multi_female_xiaohe_v3_uranus_bigtts", IsFixed: false, IsPresent: true),
        ]);
        await Task.Delay(150);
        var doubaoRole = Reader.Speech.TempGroup.Present[0];
        Reader.Speech.OpenRolePickerCommand.Execute(doubaoRole);
        await Task.Delay(200);
        const string missingCatalogToast = "音色列表未获取，请先到「设置 · 朗读」刷新音色列表";
        bool roleToastOk = !Reader.Speech.IsPickingVoice
                           && panel.SpeechHomeScroll.Visibility == Visibility.Visible
                           && _shell.ToastMessage == missingCatalogToast;
        lines.Add($"⑪ 角色行(目录空): 进子页={Reader.Speech.IsPickingVoice} 列表页={panel.SpeechHomeScroll.Visibility} "
                  + $"toast=「{_shell.ToastMessage}」 {(roleToastOk ? "OK" : "FAIL")}");

        // ⑫ 顶栏齿轮打开设置首页；朗读页签「打开设置」直达「设置 · 朗读」二级面板（携 settingsPage = voice）
        Reader.OpenSettingsCommand.Execute(null);
        await Task.Delay(400);
        bool gearHomeOk = _shell.IsSettingsTab && Settings.IsHomeOpen && !Settings.IsVoiceOpen;
        Reader.OpenVoiceSettingsCommand.Execute(null);
        await Task.Delay(500);
        var subVoice = Drawer.PanelSetHost.SubVoice;
        bool voiceDirectOk = _shell.IsSettingsTab && Settings.IsVoiceOpen
                             && Settings.VoicePanel is { IsDoubaoProvider: true }
                             && subVoice.DoubaoCredentials.Visibility == Visibility.Visible
                             && subVoice.DoubaoDirectoryCard.Visibility == Visibility.Visible;
        lines.Add($"⑫ 打开设置: 顶栏齿轮首页={gearHomeOk} 设置页签={_shell.IsSettingsTab} 朗读二级={Settings.IsVoiceOpen} "
                  + $"豆包平台={Settings.VoicePanel?.IsDoubaoProvider} 凭据区={subVoice.DoubaoCredentials.Visibility} "
                  + $"目录卡={subVoice.DoubaoDirectoryCard.Visibility} {(gearHomeOk && voiceDirectOk ? "OK" : "FAIL")}");

        Settings.BackToHomeCommand.Execute(null);
        _shell.CloseDrawer();
        await Task.Delay(200);

        // 还原：平台回到腾讯云、朗读方式回到系统朗读，面板回到空态，不影响后续截图
        await Settings.SpeechSettings!.SetProviderAsync(TencentVoiceCatalog.ProviderId);
        await Settings.SpeechSettings.SetModeAsync(TtsReadMode.System);
        Reader.IsTtsActive = false;
        Reader.Speech.Clear();
        _shell.CloseDrawer();
        await Task.Delay(300);
    }

    /// <summary>正文选中与「从这里开始听」（规范 v2.5 §3.10）：命中换算、选区、右键按钮、朗读起点。</summary>
    private async Task DumpSelectionAsync(string dir)
    {
        var lines = new List<string>();
        var page = Reader.CurrentPage;
        if (page is null || Page.PageLines is not { Count: > 0 } visibleLines)
        {
            lines.Add("① 当前页: 缺页或没有视觉行 FAIL");
            File.WriteAllLines(Path.Combine(dir, "diag-select.txt"), lines);
            return;
        }
        var firstLine = visibleLines[0];

        // ① 命中换算：行首 = 该行起点；第 5 个字 = 行首 + 4（x 用与绘制同口径的宽度算）。
        // 源坐标含章标题，所以期望值都以 SourceStart 为基准，不做「页内 0」的假设
        double lineLeft = Page.TextAreaLeft + firstLine.Indent;
        double lineTop = Page.TextAreaTop;
        bool hit0 = Page.TryHitText(new Point(lineLeft + 1, lineTop + 10), out int at0);
        double x5 = lineLeft + Page.MeasureWidth(firstLine.Text[..4]) + 2;
        bool hit4 = Page.TryHitText(new Point(x5, lineTop + 10), out int at4);
        int lineStart = firstLine.SourceStart;
        lines.Add($"① 命中: 行首={at0} 第5字={at4} 期望={lineStart}/{lineStart + 4} "
                  + $"{(hit0 && at0 == lineStart && hit4 && at4 == lineStart + 4 ? "OK" : "FAIL")}");

        // ② 选中 + 右键浮出按钮（右键路径的命中测试在这里走同一套换算）
        int selStart = firstLine.SourceStart;
        Page.SetSelection(selStart, 6);
        ReaderView.ShowSpeakSelectionForProbe();
        await Task.Delay(350);
        bool selectionOk = Page.HasSelection && Page.SelectedText.Length == 6
                           && Page.IsInSelection(selStart) && !Page.IsInSelection(selStart + 6);
        bool buttonOk = ReaderView.SpeakSelectionShown
                        && ReaderView.SpeakSelectionButton.Visibility == Visibility.Visible;
        lines.Add($"② 选区: 选中=\"{Page.SelectedText}\" 长度={Page.SelectedText.Length} "
                  + $"右键按钮={ReaderView.SpeakSelectionButton.Visibility} "
                  + $"{(selectionOk && buttonOk ? "OK" : "FAIL")}");
        Snap(dir, "16-select-speak.png");

        // ③ 点「从这里开始听」：起点 = 页首 + 选区下标；选区与按钮都收起
        await ReaderView.SpeakSelectionAsync();
        await Task.Delay(400);
        bool startedOk = Reader.IsTtsActive
                         && Reader.LastSpeechStart == page.GlobalOffset + selStart
                         && !Page.HasSelection
                         && !ReaderView.SpeakSelectionShown;
        lines.Add($"③ 从选中处起读: 起点={Reader.LastSpeechStart} 期望={page.GlobalOffset + selStart} "
                  + $"朗读中={Reader.IsTtsActive} 选区={Page.HasSelection} 按钮={ReaderView.SpeakSelectionButton.Visibility} "
                  + $"{(startedOk ? "OK" : "FAIL")}");

        // ④ 顶栏喇叭：回到「当前页第一句」，起点 = 页首
        await Reader.ToggleTtsCommand.ExecuteAsync(null);   // 停下刚才那一轮
        await Task.Delay(300);
        await Reader.ToggleTtsCommand.ExecuteAsync(null);   // 顶栏默认起点
        await Task.Delay(400);
        bool defaultOk = Reader.IsTtsActive && Reader.LastSpeechStart == page.GlobalOffset;
        lines.Add($"④ 顶栏默认: 起点={Reader.LastSpeechStart} 期望={page.GlobalOffset} "
                  + $"{(defaultOk ? "OK" : "FAIL")}");

        await Reader.ToggleTtsCommand.ExecuteAsync(null);   // 收尾：停止朗读，后续探针不受影响
        await Task.Delay(200);
        File.WriteAllLines(Path.Combine(dir, "diag-select.txt"), lines);
    }

    /// <summary>设置 · 朗读（规范 v2.4 §3.9）：两组模式、在线服务与密钥、默认音色、缓存。</summary>
    private async Task DumpVoiceSettingsAsync(string dir)
    {
        var lines = new List<string>();
        _shell.OpenDrawer(DrawerTab.Settings);
        await Task.Delay(300);
        Settings.OpenVoiceCommand.Execute(null);
        await Task.Delay(500);
        PanelSet.ScrollToTop();
        var voice = Drawer.PanelSetHost.SubVoice;
        Snap(dir, "15-settings-voice.png");

        var panel = Settings.VoicePanel!;
        // v2.9 二级页签：默认落在「语音服务」，朗读方式 / 在线服务 / 凭据 / 目录卡都在这一页
        bool tabsOk = Settings.IsVoiceServiceTab && !Settings.IsVoiceVoicesTab
                      && voice.VoiceTabService.IsChecked == true
                      && voice.VoiceServicePane.Visibility == Visibility.Visible
                      && voice.VoiceVoicesPane.Visibility == Visibility.Collapsed
                      && voice.ModeHintLabel.Text == "系统朗读离线可用、整页单一音色；AI 分角色需要联网与密钥。";
        bool mode = panel.IsSystemMode && !panel.IsCloudMode;
        bool voices = panel.DefaultSlots.Count == 3
                      && panel.DefaultSlots.All(s => s.VoiceName.Length > 0)
                      && panel.NarratorVoiceId is { Length: > 0 };
        bool presets = panel.Presets.Count == AiServicePresets.All.Count;
        bool cloudHidden = voice.CloudBlock.Visibility == Visibility.Collapsed;
        lines.Add($"① 面板: 系统方式={panel.IsSystemMode} 云端方式={panel.IsCloudMode} 页签=服务:{Settings.IsVoiceServiceTab}/音色:{Settings.IsVoiceVoicesTab} "
                  + $"服务页={voice.VoiceServicePane.Visibility} 音色页={voice.VoiceVoicesPane.Visibility} 说明=「{voice.ModeHintLabel.Text}」 "
                  + $"默认音色项={panel.DefaultSlots.Count} 预设项={panel.Presets.Count} "
                  + $"在线服务块={voice.CloudBlock.Visibility} "
                  + $"{(mode && voices && presets && cloudHidden && tabsOk ? "OK" : "FAIL")}");
        lines.Add($"② 密钥: 腾讯云={panel.TencentMaskText} AI={panel.AiKeyMaskText} "
                  + $"{(panel.TencentMaskText.Length > 0 && panel.AiKeyMaskText.Length > 0 ? "OK" : "FAIL")}");

        // 切到 AI 分角色：在线服务 / 默认音色 / 缓存这一块才出现
        panel.IsCloudMode = true;
        await Task.Delay(500);
        bool cloudShown = voice.CloudBlock.Visibility == Visibility.Visible;
        lines.Add($"③ AI 分角色: 在线服务块={voice.CloudBlock.Visibility} "
                  + $"{(cloudShown ? "OK" : "FAIL")}");

        voice.SaveServiceButton.BringIntoView();
        await Task.Delay(400);
        Snap(dir, "15b-settings-voice-service.png");

        // 切到「音色与缓存」页签：音色档位 / 播放语速 / 默认音色 / 缓存都在这一页
        Settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Voices);
        await Task.Delay(350);
        bool voicesTabOk = Settings.IsVoiceVoicesTab && !Settings.IsVoiceServiceTab
                           && voice.VoiceTabVoices.IsChecked == true
                           && voice.VoiceVoicesPane.Visibility == Visibility.Visible
                           && voice.VoiceServicePane.Visibility == Visibility.Collapsed;
        lines.Add($"③b 页签切换: 音色与缓存={Settings.IsVoiceVoicesTab} 音色页={voice.VoiceVoicesPane.Visibility} "
                  + $"服务页={voice.VoiceServicePane.Visibility} {(voicesTabOk ? "OK" : "FAIL")}");

        // 默认音色：三行「旁白 / 男声 / 女声」，槽头 44 高显示当前音色；点行就地展开与朗读页签
        // 同一个音色选择器（搜索 + 固定高 228 的列表 + 试听，槽内不显示档位胶囊与说明行）。
        voice.DefaultVoiceList.BringIntoView();
        await Task.Delay(400);
        Snap(dir, "15d-settings-voice-voices.png");
        bool slotsOk = panel.DefaultSlots.Count == 3
                       && panel.DefaultSlots.All(s => s.VoiceName.Length > 0);
        // 槽头 44 高（标题 + 当前音色 + 展开箭头），与原型 v2.9 .slot 一致；容器还含 1px 边框与 8 间距
        var firstSlotRow = voice.DefaultVoiceList.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement;
        double slotRowHeight = FindDescendantByName<FrameworkElement>(firstSlotRow, "SlotHead")?.ActualHeight ?? 0;
        bool slotStyleOk = Math.Abs(slotRowHeight - 44) < 1.5
                           && panel.DefaultSlots.All(s => s.Initial.Length == 1);
        lines.Add($"④ 默认音色行: {string.Join(" / ", panel.DefaultSlots.Select(s => $"{s.Label}={s.VoiceName}"))} "
                  + $"槽头高={slotRowHeight:0} 头像字={string.Join("", panel.DefaultSlots.Select(s => s.Initial))} "
                  + $"{(slotsOk && slotStyleOk ? "OK" : "FAIL")}");

        // 展开旁白行：选择器出现，列表高固定 228，无档位胶囊与说明行，当前音色只标一个；槽展开时缓存块收起
        var narrator = panel.DefaultSlots[0];
        panel.ToggleDefaultVoicePickerCommand.Execute(narrator);
        await Task.Delay(500);
        var slotRow = voice.DefaultVoiceList.ItemContainerGenerator.ContainerFromIndex(0);
        var slotPickerView = FindDescendant<VoicePickerView>(slotRow);
        double slotPickerHeight = slotPickerView?.VoiceListScroller.ActualHeight ?? 0;
        int slotOptions = narrator.Picker.Options.Count;
        var pickCatalog = Settings.SpeechSettings!.Catalog;
        int expectedInTier = pickCatalog.VoicesIn(pickCatalog.DefaultTierId).Count;
        bool chipsOk = narrator.Picker.TierChips.Count == pickCatalog.Tiers.Count + 1
                       && narrator.Picker.SelectedTierId == pickCatalog.DefaultTierId
                       && !narrator.Picker.HasTierFilter
                       && !narrator.Picker.ShowTierSummary
                       && slotPickerView?.TierChipList.Visibility == Visibility.Collapsed
                       && slotPickerView?.VoicePickerTierSummary.Visibility == Visibility.Collapsed;
        bool slotPickerOk = narrator.IsExpanded && narrator.Picker.IsOpen
                            && slotOptions == expectedInTier
                            && chipsOk
                            && narrator.FootText == $"已选 {narrator.VoiceName} · 点击任意一行即可切换"
                            && voice.FoldedNote.Visibility == Visibility.Visible
                            && narrator.Picker.Options.Count(o => o.IsCurrent) == 1
                            && Math.Abs(slotPickerHeight - 228) < 1.5;
        lines.Add($"⑤ 默认音色选择器: 展开={narrator.IsExpanded} 音色项={slotOptions} 期望={expectedInTier} "
                  + $"档位胶囊={narrator.Picker.TierChips.Count} 当前档={narrator.Picker.SelectedTierId} "
                  + $"胶囊行={slotPickerView?.TierChipList.Visibility} 说明行={slotPickerView?.VoicePickerTierSummary.Visibility} "
                  + $"槽脚=「{narrator.FootText}」 收起提示={voice.FoldedNote.Visibility} "
                  + $"当前标记={narrator.Picker.Options.Count(o => o.IsCurrent)} 列表高={slotPickerHeight:0} "
                  + $"{(slotPickerOk ? "OK" : "FAIL")}");
        voice.DefaultVoiceList.BringIntoView();
        await Task.Delay(400);
        Snap(dir, "15e-settings-voice-picker.png");

        // 点列表里另一个音色：写库、行上的名字随之变化、选择器收起
        string beforeVoice = Settings.SpeechSettings!.NarratorVoiceId;
        var other = narrator.Picker.Options.First(o => !o.IsCurrent);
        narrator.Picker.SelectCommand.Execute(other);
        await Task.Delay(500);
        bool appliedOk = narrator.VoiceId == other.Id
                         && narrator.VoiceName == other.Name
                         && panel.NarratorVoiceId == other.Id
                         && Settings.SpeechSettings!.NarratorVoiceId == other.Id
                         && !narrator.IsExpanded
                         && voice.FoldedNote.Visibility == Visibility.Collapsed;
        lines.Add($"⑥ 选中默认音色: 行=\"{narrator.Label}={narrator.VoiceName}\" VM={panel.NarratorVoiceId} "
                  + $"存储={Settings.SpeechSettings!.NarratorVoiceId} 收起={!narrator.IsExpanded} "
                  + $"{(appliedOk ? "OK" : "FAIL")}");

        // 还原旁白音色，后面的探针与再次运行都从默认值开始
        await Settings.SpeechSettings.SetDefaultVoiceAsync(VoiceGender.Unspecified, beforeVoice);
        panel.Reload();
        await Task.Delay(300);

        // ⑦ 音色档位（规范 v2.6 §3.11 A）：四档四选一、说明行、切档换默认音色并 toast；切回原档恢复
        voice.TierSegList.BringIntoView();
        // 上一步「选中默认音色」的 toast 会自动挂 2 秒多，等它淡出再截图，免得 toast 文字与已还原的默认行对不上
        for (int i = 0; i < 30 && _shell.IsToastVisible; i++) await Task.Delay(100);
        await Task.Delay(120);
        Snap(dir, "15f-settings-voice-tiers.png");
        bool tierInit = panel.TierOptions.Count == 4
                        && panel.TierOptions[0].IsSelected
                        && Settings.SpeechSettings.TierId == "super2"
                        && panel.TierSummary.StartsWith("23 个音色 · 约 2.5 元/万字", StringComparison.Ordinal);
        var largeOption = panel.TierOptions.First(t => t.Id == "large");
        await panel.SelectTierCommand.ExecuteAsync(largeOption);
        await Task.Delay(400);
        bool tierSwitched = Settings.SpeechSettings.TierId == "large"
                            && largeOption.IsSelected
                            && panel.TierSummary.StartsWith("8 个音色 · 约 1.2 元/万字起", StringComparison.Ordinal)
                            && panel.DefaultSlots.Select(s => s.VoiceName).SequenceEqual(["智斌", "智宇", "智菊"]);
        // 选择器在档位切换后默认停在当前档：展开旁白行看「大模型」筛选（8 项）
        panel.ToggleDefaultVoicePickerCommand.Execute(panel.DefaultSlots[0]);
        await Task.Delay(350);
        bool tierPicker = panel.DefaultSlots[0].Picker.SelectedTierId == "large"
                          && panel.DefaultSlots[0].Picker.Options.Count == 8
                          && panel.DefaultSlots[0].Picker.TierSummary == "大模型 · 8 个音色 · 约 1.2 元/万字起";
        panel.ToggleDefaultVoicePickerCommand.Execute(panel.DefaultSlots[0]);   // 收起
        await Task.Delay(200);
        Snap(dir, "15g-settings-voice-tier-large.png");
        lines.Add($"⑦ 音色档位: 四档={panel.TierOptions.Count} 初始={tierInit} 切到大模型={tierSwitched} "
                  + $"默认行={string.Join(" / ", panel.DefaultSlots.Select(s => s.VoiceName))} "
                  + $"选择器停新档={tierPicker} "
                  + $"{(tierInit && tierSwitched && tierPicker ? "OK" : "FAIL")}");
        // 切回默认档，后续探针与再次运行从默认开始
        await panel.SelectTierCommand.ExecuteAsync(panel.TierOptions.First(t => t.Id == "super2"));
        await Task.Delay(300);
        lines.Add($"⑧ 还原档位: {Settings.SpeechSettings.TierId} 默认行="
                  + $"{string.Join(" / ", panel.DefaultSlots.Select(s => s.VoiceName))} "
                  + $"{(Settings.SpeechSettings.TierId == "super2" && panel.DefaultSlots.Select(s => s.VoiceName).SequenceEqual(["云大渊", "云大围", "云小团"]) ? "OK" : "FAIL")}");

        SetThemeForProbe("夜间");
        await Task.Delay(300);
        Snap(dir, "15c-settings-voice-night.png");
        SetThemeForProbe("纸白");
        await Task.Delay(200);

        // ⑨ 豆包平台（规范 v2.8 §3.13）：切平台 → 凭据区互换、目录状态卡「未获取」、默认音色三行禁用、
        //    单档不显示档位分段只留说明行
        Settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Service);
        await Task.Delay(350);
        PanelSet.ScrollToTop();
        await panel.SelectProviderCommand.ExecuteAsync(DoubaoVoiceCatalog.ProviderId);
        await Task.Delay(450);
        const string missingTierSummary =
            "未获取音色列表 · 约 1.47 元/万字符（30 万字的书约 88 元）· 按输入字符计费，汉字 1 字 = 2 计费字符";
        bool doubaoUnconfigured = panel.IsDoubaoProvider && !panel.IsTencentProvider
                                  && panel.ProviderName == DoubaoVoiceCatalog.DisplayName
                                  && panel.ProviderHint == "单档 3.0 音色，运行时从官方接口拉取音色目录；按输入字符计费。"
                                  && voice.TencentCredentials.Visibility == Visibility.Collapsed
                                  && voice.DoubaoCredentials.Visibility == Visibility.Visible
                                  && voice.DoubaoDirectoryCard.Visibility == Visibility.Visible
                                  && panel.DirectoryTitle == "音色列表未获取"
                                  && panel.DirectoryDetail == "填写 AccessKey 与 SecretKey 并保存后自动拉取"
                                  && !panel.ShowDirectoryAction
                                  && panel.DirectoryIsMuted && !panel.DirectoryIsError
                                  && panel.DefaultSlots.Count == 3
                                  && panel.DefaultSlots.All(s => !s.IsEnabled && s.VoiceName == "未选择")
                                  && panel.DefaultVoiceHint == "音色列表未获取：填写 AccessKey 与 SecretKey 并保存后会自动拉取。"
                                  && panel.TierSummary == missingTierSummary
                                  && !panel.ShowTierSelector
                                  && voice.TierSegHost.Visibility == Visibility.Collapsed
                                  && voice.TierSummaryLabel.Visibility == Visibility.Visible
                                  && _shell.ToastMessage == "语音平台：火山引擎 · 豆包 3.0";
        // 禁用行点了不展开
        panel.ToggleDefaultVoicePickerCommand.Execute(panel.DefaultSlots[0]);
        await Task.Delay(150);
        bool disabledRowOk = panel.DefaultSlots.All(s => !s.IsExpanded) && !panel.DefaultSlots[0].Picker.IsOpen;
        string dividerDetail = DividerGeometry(voice, out bool dividersOk);
        lines.Add($"⑨ 豆包未配置: 平台={panel.ProviderName} 凭据区={voice.TencentCredentials.Visibility}/{voice.DoubaoCredentials.Visibility} "
                  + $"目录卡={voice.DoubaoDirectoryCard.Visibility} 标题=「{panel.DirectoryTitle}」 次行=「{panel.DirectoryDetail}」 "
                  + $"操作={panel.ShowDirectoryAction} 默认行={string.Join(" / ", panel.DefaultSlots.Select(s => $"{s.VoiceName}:{s.IsEnabled}"))} "
                  + $"禁用行不展开={disabledRowOk} 分段={voice.TierSegHost.Visibility} 说明=「{panel.TierSummary}」 "
                  + $"toast=「{_shell.ToastMessage}」 {(doubaoUnconfigured && disabledRowOk ? "OK" : "FAIL")}");
        lines.Add($"⑩ 分组分隔线: {dividerDetail} {(dividersOk ? "OK" : "FAIL")}");

        await Task.Delay(150);
        voice.SaveServiceButton.BringIntoView();
        await Task.Delay(400);
        Snap(dir, "15h-settings-voice-doubao.png");

        // ⑪ 凭据成对校验：只填 AccessKey → toast 提醒、不清空输入、不写库；补全后保存 → 掩码回显、密码框清空、自动拉取目录
        const string apiKey = "doubao-probe-api-key-0001";
        const string accessKey = "AKLTprobe-access-key-0001";
        const string secretKey = "probe-secret-key-0002";
        voice.DoubaoApiKeyBox.Password = apiKey;
        voice.VolcAccessKeyBox.Password = accessKey;
        await Task.Delay(100);
        bool wiringOk = panel.DoubaoApiKeyInput == apiKey && panel.VolcAccessKeyInput == accessKey;
        await panel.SaveServiceCommand.ExecuteAsync(null);
        await Task.Delay(200);
        bool pairRejected = !panel.HasDoubaoApiKey && !panel.HasVolcKeys
                            && panel.DoubaoApiKeyMaskText == "未填写"
                            && panel.VolcAccessKeyMaskText == "未填写"
                            && voice.DoubaoApiKeyBox.Password == apiKey
                            && voice.VolcAccessKeyBox.Password == accessKey
                            && voice.VolcSecretKeyBox.Password.Length == 0
                            && _shell.ToastMessage == "火山引擎的 AccessKey 与 SecretKey 需要一起填写";
        lines.Add($"⑪ 成对校验: 输入联动={wiringOk} 拒绝保存={pairRejected} 保留输入={voice.DoubaoApiKeyBox.Password.Length > 0}/{voice.VolcAccessKeyBox.Password.Length > 0} "
                  + $"toast=「{_shell.ToastMessage}」 {(wiringOk && pairRejected ? "OK" : "FAIL")}");

        voice.VolcSecretKeyBox.Password = secretKey;
        await Task.Delay(80);
        await panel.SaveServiceCommand.ExecuteAsync(null);
        if (Settings.SpeechSettings!.PendingDoubaoRefresh is { } pendingFirst) await pendingFirst;
        await Task.Delay(300);
        const string expectedDetail = "12-16 23:05 更新 · 中文 · 有声阅读 / 通用场景 / 角色扮演";
        bool saveOk = panel.HasDoubaoApiKey && panel.HasVolcKeys
                      && panel.DoubaoApiKeyMaskText == "已保存 · ****0001"
                      && panel.VolcAccessKeyMaskText == "已保存 · ****0001"
                      && panel.VolcSecretKeyMaskText == "已保存 · ****0002"
                      && voice.DoubaoApiKeyBox.Password.Length == 0
                      && voice.VolcAccessKeyBox.Password.Length == 0
                      && voice.VolcSecretKeyBox.Password.Length == 0
                      && Settings.SpeechSettings.DoubaoDirectory.State == DoubaoDirectoryState.Ready
                      && panel.DirectoryTitle == "已获取 12 个音色"
                      && panel.DirectoryDetail == expectedDetail
                      && panel.HasDirectoryDetail
                      && panel.DirectoryActionText == "刷新"
                      && panel.DirectoryActionEnabled && panel.ShowDirectoryAction
                      && !panel.DirectoryIsError && !panel.DirectoryIsMuted
                      && Settings.SpeechSettings.Catalog.Voices.Count == 12
                      && panel.DefaultSlots.All(s => s.IsEnabled)
                      && panel.DefaultSlots.Select(s => s.VoiceName).SequenceEqual(["擎苍", "悬疑解说", "温柔淑女"])
                      && panel.DefaultVoiceHint == "当前平台的默认音色；没有单独指定音色的角色按性别与年龄套用。点一行展开，可搜索、试听。"
                      && panel.TierSummary.StartsWith("12 个音色 · 约 1.47 元/万字符（30 万字的书约 88 元）", StringComparison.Ordinal)
                      && panel.TierSummary.EndsWith("按输入字符计费，汉字 1 字 = 2 计费字符", StringComparison.Ordinal)
                      && panel.TierOptions.Count == 1
                      && voice.TierSegHost.Visibility == Visibility.Collapsed
                      && _shell.ToastMessage == "在线朗读设置已保存";
        lines.Add($"⑫ 保存并拉取: 掩码={panel.DoubaoApiKeyMaskText}/{panel.VolcAccessKeyMaskText}/{panel.VolcSecretKeyMaskText} "
                  + $"密码框已清空={voice.DoubaoApiKeyBox.Password.Length == 0 && voice.VolcAccessKeyBox.Password.Length == 0 && voice.VolcSecretKeyBox.Password.Length == 0} "
                  + $"状态={Settings.SpeechSettings.DoubaoDirectory.State} 标题=「{panel.DirectoryTitle}」 次行=「{panel.DirectoryDetail}」 "
                  + $"按钮=「{panel.DirectoryActionText}」:{panel.DirectoryActionEnabled} 默认行={string.Join(" / ", panel.DefaultSlots.Select(s => $"{s.VoiceName}:{s.IsEnabled}"))} "
                  + $"档位说明=「{panel.TierSummary}」 toast=「{_shell.ToastMessage}」 {(saveOk ? "OK" : "FAIL")}");

        voice.DoubaoDirectoryCard.BringIntoView();
        await Task.Delay(400);
        Snap(dir, "15i-settings-voice-doubao-ready.png");

        // ⑬ 手动刷新：拉取中保留旧缓存（标题「正在更新音色列表…」、次行「仍可用 …」、按钮禁用）→ 放行后成功 toast
        var gate = new TaskCompletionSource<IReadOnlyList<VoiceInfo>>();
        DoubaoFetch = _ => gate.Task;
        panel.RefreshDoubaoCommand.Execute(null);
        await Task.Delay(250);
        bool loadingOk = Settings.SpeechSettings.DoubaoDirectory.State == DoubaoDirectoryState.Loading
                         && panel.DirectoryTitle == "正在更新音色列表…"
                         && panel.DirectoryDetail == "仍可用 12-16 23:05 的 12 个音色"
                         && panel.DirectoryActionText == "刷新"
                         && !panel.DirectoryActionEnabled && panel.ShowDirectoryAction
                         && !panel.DirectoryIsError && !panel.DirectoryIsMuted
                         && Settings.SpeechSettings.Catalog.Voices.Count == 12
                         && panel.DefaultSlots.All(s => s.IsEnabled);
        lines.Add($"⑬ 拉取中(有缓存): 状态={Settings.SpeechSettings.DoubaoDirectory.State} 标题=「{panel.DirectoryTitle}」 "
                  + $"次行=「{panel.DirectoryDetail}」 按钮=「{panel.DirectoryActionText}」:{panel.DirectoryActionEnabled} "
                  + $"{(loadingOk ? "OK" : "FAIL")}");

        DoubaoFetch = _ => Task.FromResult(ProbeDoubaoVoices());
        gate.SetResult(ProbeDoubaoVoices());
        if (Settings.SpeechSettings.PendingDoubaoRefresh is { } pendingRefresh) await pendingRefresh;
        await Task.Delay(250);
        bool refreshedOk = Settings.SpeechSettings.DoubaoDirectory.State == DoubaoDirectoryState.Ready
                           && panel.DirectoryTitle == "已获取 12 个音色"
                           && panel.DirectoryActionEnabled
                           && _shell.ToastMessage == "音色列表已更新：12 个音色";
        lines.Add($"⑭ 手动刷新成功: 状态={Settings.SpeechSettings.DoubaoDirectory.State} 标题=「{panel.DirectoryTitle}」 "
                  + $"toast=「{_shell.ToastMessage}」 {(refreshedOk ? "OK" : "FAIL")}");

        // ⑮ 拉取失败（有旧缓存）：标题显示失败原因（错误色）、旧目录仍可用、按钮变「重试」；重试成功恢复
        DoubaoFetch = _ => Task.FromException<IReadOnlyList<VoiceInfo>>(
            new SpeechException(SpeechErrorKind.Auth, "AccessKey 或 SecretKey 无效"));
        await panel.RefreshDoubaoCommand.ExecuteAsync(null);
        await Task.Delay(300);
        bool failedOk = Settings.SpeechSettings.DoubaoDirectory.State == DoubaoDirectoryState.Failed
                        && panel.DirectoryTitle == "音色列表更新失败：AccessKey 或 SecretKey 无效"
                        && panel.DirectoryDetail == "仍使用 12-16 23:05 的 12 个音色"
                        && panel.DirectoryActionText == "重试"
                        && panel.DirectoryActionEnabled && panel.ShowDirectoryAction
                        && panel.DirectoryIsError && !panel.DirectoryIsMuted
                        && Settings.SpeechSettings.Catalog.Voices.Count == 12
                        && panel.DefaultSlots.All(s => s.IsEnabled)
                        && panel.TierSummary.StartsWith("12 个音色 · 约 1.47 元/万字符", StringComparison.Ordinal);
        lines.Add($"⑮ 拉取失败(有缓存): 状态={Settings.SpeechSettings.DoubaoDirectory.State} 标题=「{panel.DirectoryTitle}」 "
                  + $"次行=「{panel.DirectoryDetail}」 按钮=「{panel.DirectoryActionText}」 错误色={panel.DirectoryIsError} 弱化={panel.DirectoryIsMuted} "
                  + $"保留音色={Settings.SpeechSettings.Catalog.Voices.Count} {(failedOk ? "OK" : "FAIL")}");

        await WaitToastGoneAsync();
        voice.DoubaoDirectoryCard.BringIntoView();
        await Task.Delay(350);
        Snap(dir, "15k-settings-voice-doubao-fail.png");

        DoubaoFetch = _ => Task.FromResult(ProbeDoubaoVoices());
        await panel.RefreshDoubaoCommand.ExecuteAsync(null);
        await Task.Delay(250);
        bool retryOk = Settings.SpeechSettings.DoubaoDirectory.State == DoubaoDirectoryState.Ready
                       && panel.DirectoryTitle == "已获取 12 个音色"
                       && !panel.DirectoryIsError
                       && _shell.ToastMessage == "音色列表已更新：12 个音色";
        lines.Add($"⑯ 重试成功: 状态={Settings.SpeechSettings.DoubaoDirectory.State} 标题=「{panel.DirectoryTitle}」 "
                  + $"toast=「{_shell.ToastMessage}」 {(retryOk ? "OK" : "FAIL")}");

        // ⑰ 单档选择器：默认音色行就地展开 → 无档位胶囊、槽内也不显示说明行（说明仍保留在 VM 供设置页档位行使用）、
        //    12 个音色按目录顺序、描述不带档位短名、搜索按场景命中、空态无「在全部档位里搜」、选中写库收起
        Settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Voices);
        await Task.Delay(350);
        voice.DefaultVoiceList.BringIntoView();
        await Task.Delay(250);
        panel.ToggleDefaultVoicePickerCommand.Execute(narrator);
        await Task.Delay(450);
        var doubaoSlotRow = voice.DefaultVoiceList.ItemContainerGenerator.ContainerFromIndex(0);
        var doubaoPickerView = FindDescendant<VoicePickerView>(doubaoSlotRow);
        int doubaoCount = narrator.Picker.Options.Count;
        bool dbChipsOk = narrator.Picker.TierChips.Count == 0
                         && !narrator.Picker.HasTierFilter
                         && !narrator.Picker.ShowTierSummary
                         && doubaoPickerView?.TierChipList.Visibility == Visibility.Collapsed
                         && doubaoPickerView?.VoicePickerTierSummary.Visibility == Visibility.Collapsed;
        string[] expectedDoubaoNames = ["擎苍", "悬疑解说", "温柔淑女", "四郎", "小何", "老周", "阿澈", "小芽", "云舒", "墨言", "阿嬷", "星野"];
        bool pickerInitOk = narrator.IsExpanded && narrator.Picker.IsOpen
                            && doubaoCount == 12
                            && narrator.Picker.Options.Select(o => o.Name).SequenceEqual(expectedDoubaoNames)
                            && narrator.Picker.Options[0].Description == "有声阅读 · 男 · 中年"
                            && narrator.Picker.Options.All(o => !o.Description.Contains("3.0", StringComparison.Ordinal))
                            && narrator.Picker.Options.Count(o => o.IsCurrent) == 1
                            && narrator.Picker.TierSummary == "豆包 3.0 · 12 个音色 · 约 1.47 元/万字符"
                            && Math.Abs((doubaoPickerView?.VoiceListScroller.ActualHeight ?? 0) - 228) < 1.5;
        lines.Add($"⑰ 单档选择器: 展开={narrator.IsExpanded} 音色项={doubaoCount} 胶囊={narrator.Picker.TierChips.Count} "
                  + $"胶囊行={doubaoPickerView?.TierChipList.Visibility} 说明行={doubaoPickerView?.VoicePickerTierSummary.Visibility} "
                  + $"说明=「{narrator.Picker.TierSummary}」 首项={narrator.Picker.Options.FirstOrDefault()?.Name}/{narrator.Picker.Options.FirstOrDefault()?.Description} "
                  + $"当前标记={narrator.Picker.Options.Count(o => o.IsCurrent)} 列表高={doubaoPickerView?.VoiceListScroller.ActualHeight:0} "
                  + $"{(dbChipsOk && pickerInitOk ? "OK" : "FAIL")}");
        await WaitToastGoneAsync();
        voice.DefaultVoiceList.BringIntoView();
        await Task.Delay(400);
        Snap(dir, "15j-settings-voice-doubao-picker.png");

        narrator.Picker.Filter = "角色扮演";
        await Task.Delay(180);
        string[] rolePlayNames = [.. narrator.Picker.Options.Select(o => o.Name)];
        bool filterOk = rolePlayNames.SequenceEqual(["四郎", "小何", "老周", "阿嬷", "星野"])
                        && narrator.Picker.Options.All(o => o.Description.StartsWith("角色扮演", StringComparison.Ordinal));
        narrator.Picker.Filter = "不存在的音色";
        await Task.Delay(180);
        bool emptyOk = narrator.Picker.IsEmpty
                       && narrator.Picker.EmptyText == "没有匹配的音色"
                       && !narrator.Picker.CanSearchAllTiers
                       && doubaoPickerView?.SearchAllTiersButton.Visibility == Visibility.Collapsed;
        lines.Add($"⑱ 豆包选择器搜索: 角色扮演命中={string.Join("/", rolePlayNames)} 无结果文案=「{narrator.Picker.EmptyText}」 "
                  + $"跨档搜索={narrator.Picker.CanSearchAllTiers} 按钮={doubaoPickerView?.SearchAllTiersButton.Visibility} "
                  + $"{(filterOk && emptyOk ? "OK" : "FAIL")}");

        narrator.Picker.Filter = string.Empty;
        await Task.Delay(180);
        var yunshu = narrator.Picker.Options.First(o => o.Name == "云舒");
        narrator.Picker.SelectCommand.Execute(yunshu);
        await Task.Delay(400);
        bool pickOk = narrator.VoiceId == "multi_female_yunshu_v3_uranus_bigtts"
                      && narrator.VoiceName == "云舒"
                      && panel.NarratorVoiceId == "multi_female_yunshu_v3_uranus_bigtts"
                      && Settings.SpeechSettings.NarratorVoiceId == "multi_female_yunshu_v3_uranus_bigtts"
                      && !narrator.IsExpanded
                      && _shell.ToastMessage == "旁白默认音色：云舒";
        lines.Add($"⑲ 豆包选中默认音色: 行=「{narrator.Label}={narrator.VoiceName}」 存储={Settings.SpeechSettings.NarratorVoiceId} "
                  + $"收起={!narrator.IsExpanded} toast=「{_shell.ToastMessage}」 {(pickOk ? "OK" : "FAIL")}");

        // 还原豆包旁白默认音色为擎苍（后面的探针与再次运行从预设开始）
        await Settings.SpeechSettings.SetDefaultVoiceAsync(VoiceGender.Unspecified, DoubaoVoiceCatalog.DefaultNarratorVoiceId);
        panel.Reload();
        await Task.Delay(250);

        // ⑳ 切回腾讯云（语音服务页签）：凭据区恢复、豆包凭据区与目录状态卡收起；两条分隔线保持可见。
        //    再切到「音色与缓存」页签核对四档分段恢复可见。
        Settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Service);
        await Task.Delay(250);
        await panel.SelectProviderCommand.ExecuteAsync(TencentVoiceCatalog.ProviderId);
        await Task.Delay(450);
        bool backOk = panel.IsTencentProvider && !panel.IsDoubaoProvider
                      && panel.ProviderHint == "四档音色，按档位计价；需要腾讯云语音合成密钥。"
                      && voice.TencentCredentials.Visibility == Visibility.Visible
                      && voice.DoubaoCredentials.Visibility == Visibility.Collapsed
                      && voice.DoubaoDirectoryCard.Visibility == Visibility.Collapsed
                      && !panel.ShowDirectoryCard
                      && panel.ShowTierSelector
                      && panel.TierOptions.Count == 4
                      && panel.TierOptions[0].IsSelected
                      && panel.TierSummary.StartsWith("23 个音色 · 约 2.5 元/万字", StringComparison.Ordinal)
                      && panel.DefaultSlots.All(s => s.IsEnabled)
                      && panel.DefaultSlots.Select(s => s.VoiceName).SequenceEqual(["云大渊", "云大围", "云小团"])
                      && panel.DefaultVoiceHint.StartsWith("当前档位的默认音色", StringComparison.Ordinal)
                      && voice.DividerTop.IsVisible && voice.DividerPlatform.IsVisible
                      && _shell.ToastMessage == "语音平台：腾讯云";
        Settings.SelectVoiceTab(SettingsViewModel.VoiceTab.Voices);
        await Task.Delay(300);
        bool tierSegBack = voice.TierSegHost.Visibility == Visibility.Visible && panel.ShowTierSelector;
        lines.Add($"⑳ 切回腾讯云: 平台={panel.ProviderName} 档位分段={voice.TierSegHost.Visibility}/显示={panel.ShowTierSelector} "
                  + $"档位数={panel.TierOptions.Count} 说明=「{panel.TierSummary}」 默认行={string.Join(" / ", panel.DefaultSlots.Select(s => s.VoiceName))} "
                  + $"豆包卡={voice.DoubaoDirectoryCard.Visibility} 分隔线={voice.DividerTop.IsVisible}/{voice.DividerPlatform.IsVisible} "
                  + $"分段恢复={tierSegBack} toast=「{_shell.ToastMessage}」 {(backOk && tierSegBack ? "OK" : "FAIL")}");

        // 还原为系统朗读，后面的探针按默认方式继续
        panel.IsSystemMode = true;
        await Task.Delay(300);

        Settings.BackToHomeCommand.Execute(null);
        await Task.Delay(200);
        _shell.CloseDrawer();
        await Task.Delay(250);
        File.WriteAllLines(Path.Combine(dir, "diag-voice.txt"), lines);
    }

    /// <summary>
    /// tts 切片：先跑朗读页签守卫（①–⑫），再显式准备豆包凭据与 12 个音色目录缓存跑豆包就绪态守卫（⑬–⑯），
    /// 最后合并一次写出 diag-tts.txt，不依赖 voice 切片先跑。
    /// </summary>
    private async Task DumpTtsCombinedAsync(string dir)
    {
        var lines = new List<string>();
        await DumpTtsPanelAsync(lines, dir);

        // 原流程里豆包就绪态承接「设置 · 朗读」探针写入的豆包凭据与目录缓存（假 ListSpeakers + 固定时钟）。
        // 合并进 tts 切片后在这里自备同一初态，使 tts 可独立或与任意切片组合运行。
        var speechSettings = Settings.SpeechSettings!;
        await speechSettings.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        await speechSettings.SetDoubaoSecretAsync(
            "doubao-probe-api-key-0001",
            "AKLTprobe-access-key-0001",
            "probe-secret-key-0002");
        if (speechSettings.PendingDoubaoRefresh is { } pending) await pending;
        await speechSettings.SetDefaultVoiceAsync(VoiceGender.Unspecified, DoubaoVoiceCatalog.DefaultNarratorVoiceId);
        await speechSettings.SetDefaultVoiceAsync(VoiceGender.Male, DoubaoVoiceCatalog.DefaultMaleVoiceId);
        await speechSettings.SetDefaultVoiceAsync(VoiceGender.Female, DoubaoVoiceCatalog.DefaultFemaleVoiceId);
        Settings.VoicePanel?.Reload();
        Settings.CloseSubPage();
        _shell.CloseDrawer();
        await Task.Delay(250);

        await DumpDoubaoTtsAsync(lines, dir);
        File.WriteAllLines(Path.Combine(dir, "diag-tts.txt"), lines);
    }

    /// <summary>
    /// 朗读页签 · 豆包目录就绪态（规范 v2.8 §3.13）：承接上方自备的豆包凭据与目录缓存，
    /// 核对角标、常驻目录提示条隐藏、角色行音色名，以及单档音色选择子页（无档位胶囊、保留说明行、
    /// 12 个音色按目录顺序、场景搜索命中、空态无「在全部档位里搜」、选定即生效）。
    /// 结束后还原为腾讯云 + 系统朗读，后续探针不受影响。
    /// </summary>
    private async Task DumpDoubaoTtsAsync(List<string> lines, string dir)
    {
        _shell.OpenDrawer(DrawerTab.Tts);
        await Task.Delay(350);
        var panel = Drawer.PanelTts;
        var speechSettings = Settings.SpeechSettings!;
        await speechSettings.SetProviderAsync(DoubaoVoiceCatalog.ProviderId);
        await speechSettings.SetModeAsync(TtsReadMode.Cloud);
        await Task.Delay(400);
        await WaitToastGoneAsync();

        Reader.Speech.LoadRoster(
        [
            new SpeechRoleEntry(SpeechScript.NarratorSpeaker, RoleGender.Unknown, speechSettings.NarratorVoiceId, IsFixed: false, IsPresent: true),
            new SpeechRoleEntry("林晚", RoleGender.Female, speechSettings.FemaleVoiceId, IsFixed: false, IsPresent: true),
        ]);
        await Task.Delay(200);
        var role = Reader.Speech.TempGroup.Present[0];
        bool readyOk = Reader.Speech.ProviderBadge == "豆包 3.0 · 24k"
                       && Reader.Speech.ProviderName == DoubaoVoiceCatalog.DisplayName
                       && Reader.SpeechPhase == SpeechHomePhase.Ready
                       && panel.SpeechReadyPane.Visibility == Visibility.Visible
                       && panel.SpeechReadyStartButton.IsVisible
                       && !panel.SpeechStartButton.IsVisible
                       && panel.SpeechPillLabel.Text == "已就绪"
                       && panel.SpeechStageLabel.Text == "12 个音色可用 · 默认音色已设置"
                       && panel.SpeechBookCard.IsVisible
                       && !Reader.ShowCatalogMissing
                       && panel.SpeechCatalogMissingBanner.Visibility == Visibility.Collapsed
                       && Reader.Speech.Narrator?.VoiceName == "擎苍"
                       && role.VoiceId == DoubaoVoiceCatalog.DefaultFemaleVoiceId
                       && role.VoiceName == "温柔淑女"
                       && role.Subtitle == "温柔淑女 · 女声";
        lines.Add($"⑬ 豆包目录就绪: 阶段={Reader.SpeechPhase} 徽标=「{panel.SpeechPillLabel.Text}」 就绪页={panel.SpeechReadyPane.Visibility} "
                  + $"开始按钮={panel.SpeechReadyStartButton.Visibility} 服务副行=「{panel.SpeechStageLabel.Text}」 书籍卡={panel.SpeechBookCard.Visibility} "
                  + $"角标=\"{Reader.Speech.ProviderBadge}\" 平台=\"{Reader.Speech.ProviderName}\" "
                  + $"提示条={panel.SpeechCatalogMissingBanner.Visibility} 常驻已隐藏={!Reader.ShowCatalogMissing} "
                  + $"旁白=「{Reader.Speech.Narrator?.VoiceName}」 临时行=「{role.Subtitle}」 {(readyOk ? "OK" : "FAIL")}");
        Snap(dir, "14g-drawer-tts-doubao.png");

        // ⑭ 音色选择子页：单档没有档位胶囊、保留说明行；12 个音色、描述不带档位短名、当前只标一个、列表固定高 228
        Reader.Speech.OpenRolePickerCommand.Execute(role);
        await Task.Delay(450);
        var picker = panel.SpeechPickPicker;
        var p = Reader.Speech.Picker;
        bool pickOpen = Reader.Speech.IsPickingVoice
                        && panel.SpeechHomeScroll.Visibility != Visibility.Visible
                        && panel.SpeechPickScroll.Visibility == Visibility.Visible
                        && panel.SpeechPickName.Text == "林晚"
                        && panel.SpeechPickSub.Text == "临时角色 · 当前 温柔淑女"
                        && p.TierChips.Count == 0
                        && !p.HasTierFilter
                        && picker.TierChipList.Visibility == Visibility.Collapsed
                        && picker.VoicePickerTierSummary.Visibility == Visibility.Visible
                        && p.TierSummary == "豆包 3.0 · 12 个音色 · 约 1.47 元/万字符"
                        && p.Options.Count == 12
                        && p.Options.Count(o => o.IsCurrent) == 1
                        && p.Options[0].Name == "擎苍"
                        && p.Options[0].Description == "有声阅读 · 男 · 中年"
                        && p.Options.All(o => !o.Description.Contains("3.0", StringComparison.Ordinal))
                        && Math.Abs(picker.VoiceListScroller.ActualHeight - 228) < 1.5;
        lines.Add($"⑭ 豆包选择子页: 子页可见={panel.SpeechPickScroll.Visibility} 角色=「{panel.SpeechPickName.Text}」 副行=「{panel.SpeechPickSub.Text}」 "
                  + $"档位胶囊={p.TierChips.Count} 胶囊行={picker.TierChipList.Visibility} 说明行={picker.VoicePickerTierSummary.Visibility} "
                  + $"说明=「{p.TierSummary}」 可选音色={p.Options.Count} 当前标记={p.Options.Count(o => o.IsCurrent)} "
                  + $"列表高={picker.VoiceListScroller.ActualHeight:0} {(pickOpen ? "OK" : "FAIL")}");
        Snap(dir, "14h-drawer-tts-doubao-pick.png");

        // ⑮ 搜索：场景词命中角色扮演 5 个；无结果时空态文案「没有匹配的音色」且不出现「在全部档位里搜」
        p.Filter = "角色扮演";
        await Task.Delay(180);
        string[] hits = [.. p.Options.Select(o => o.Name)];
        bool filterOk = hits.SequenceEqual(["四郎", "小何", "老周", "阿嬷", "星野"])
                        && p.Options.All(o => o.Description.StartsWith("角色扮演", StringComparison.Ordinal));
        p.Filter = "不存在的音色";
        await Task.Delay(180);
        bool emptyOk = p.IsEmpty
                       && p.EmptyText == "没有匹配的音色"
                       && !p.CanSearchAllTiers
                       && picker.SearchAllTiersButton.Visibility == Visibility.Collapsed
                       && Math.Abs(picker.VoiceListScroller.ActualHeight - 228) < 1.5;
        p.Filter = string.Empty;
        await Task.Delay(180);
        lines.Add($"⑮ 豆包选择器搜索: 角色扮演命中={string.Join("/", hits)} 无结果文案=「{p.EmptyText}」 "
                  + $"跨档搜索={p.CanSearchAllTiers} 按钮={picker.SearchAllTiersButton.Visibility} "
                  + $"清空恢复={p.Options.Count} {(filterOk && emptyOk && p.Options.Count == 12 ? "OK" : "FAIL")}");

        // ⑯ 选定音色：写回角色行（不带档位后缀）、自动返回列表、toast 报角色与生效时机
        var chosen = p.Options.First(o => o.Name == "小何");
        p.SelectCommand.Execute(chosen);
        await Task.Delay(350);
        bool selectOk = !Reader.Speech.IsPickingVoice
                        && panel.SpeechHomeScroll.Visibility == Visibility.Visible
                        && panel.SpeechPickScroll.Visibility != Visibility.Visible
                        && role.VoiceId == "multi_female_xiaohe_v3_uranus_bigtts"
                        && role.VoiceName == "小何"
                        && role.Subtitle == "小何 · 女声"
                        && _shell.ToastMessage == "林晚 → 小何 · 下一句生效";
        lines.Add($"⑯ 豆包选定音色: 临时角色=「{role.Subtitle}」 音色={role.VoiceId} 返回列表={panel.SpeechHomeScroll.Visibility} "
                  + $"toast=「{_shell.ToastMessage}」 {(selectOk ? "OK" : "FAIL")}");

        // 还原：平台回到腾讯云、朗读方式回到系统朗读，面板回到空态，后续探针不受影响
        await speechSettings.SetProviderAsync(TencentVoiceCatalog.ProviderId);
        await speechSettings.SetModeAsync(TtsReadMode.System);
        Reader.IsTtsActive = false;
        Reader.Speech.Clear();
        _shell.CloseDrawer();
        await Task.Delay(300);
    }

    /// <summary>朗读设置「语音服务」页的分组分隔线几何与交互属性（规范 v2.9）：1px 高、不可聚焦不参与命中。</summary>
    private static string DividerGeometry(VoicePanelView host, out bool ok)
    {
        var parts = new List<string>();
        bool all = true;
        // 窗口开着 UseLayoutRounding：1 DIP 的线在非 100% 缩放下会被舍入到整物理像素，高度略大于 1（至多 1 + 1/缩放）
        double scale = VisualTreeHelper.GetDpi(host).DpiScaleY;
        // (名称, 线, 自身边距 左/上/右/下, 相对 host 的左边距, 相对 host 的宽度内缩)
        foreach (var (name, line, left, top, right, bottom, originX, inset) in new[]
                 {
                     ("上", host.DividerTop, 12.0, 2.0, 12.0, 12.0, 12.0, 24.0),
                     // 组内分隔线在「在线服务」分组里：自身左右 6，分组再缩进 6 → 相对 host 12（原型 .set-div.in-group）
                     ("平台", host.DividerPlatform, 6.0, 12.0, 6.0, 12.0, 12.0, 24.0),
                 })
        {
            var margin = line.Margin;
            var origin = line.TranslatePoint(new Point(0, 0), host);
            // 开启 UseLayoutRounding 时 1 DIP 的线在非 100% 缩放下会舍入成整物理像素：
            // 125% 时可能是 1px（0.8 DIP）或 2px（1.6 DIP），所以下界放到 1 个物理像素
            bool fits = line.Height == 1
                        && line.ActualHeight >= 1 / scale - 0.01
                        && line.ActualHeight <= 1 + 1 / scale + 0.01
                        && Math.Abs(margin.Left - left) < 0.01 && Math.Abs(margin.Right - right) < 0.01
                        && Math.Abs(margin.Top - top) < 0.01 && Math.Abs(margin.Bottom - bottom) < 0.01
                        && Math.Abs(origin.X - originX) < 1.0
                        && Math.Abs(line.ActualWidth - (host.ActualWidth - inset)) < 0.6
                        && !line.Focusable && !line.IsHitTestVisible
                        && line.SnapsToDevicePixels && line.IsVisible;
            all &= fits;
            parts.Add($"{name}(高={line.ActualHeight:0.##}/请求={line.Height:0.##} 宽={line.ActualWidth:0}/{host.ActualWidth - inset:0} X={origin.X:0.#} "
                      + $"边距={margin.Left:0},{margin.Top:0},{margin.Right:0},{margin.Bottom:0} 可见={line.IsVisible} 命中={line.IsHitTestVisible} {(fits ? "ok" : "bad")})");
        }
        ok = all;
        return $"缩放={scale:0.##} " + string.Join(" ", parts);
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

    /// <summary>
    /// chrome 唤出范围的几何回归守卫。P1 的原始缺陷是「整页宽 × 64px」判定，
    /// 页面左右空白处也会弹出边栏；这里固定验算左侧/右侧空白不再命中。
    /// </summary>
    private async Task DumpChromeTrigger(string dir)
    {
        // 测量期间锁定工具栏：不锁定的话，320ms 的自动收起会在测量和截图进行到一半时开始，
        // 位置、命中结果和截图都会随运行时机变化。截完底栏后由 DumpBottomBar 解除锁定。
        ReaderView.PinChrome(true);
        ReaderView.ShowChrome();   // 让胶囊回到未位移状态，量到的是真实视觉位置
        await Task.Delay(300);   // 等 250ms 上浮动画落定，否则量到中途的 Y

        var panel = ReaderView.ReaderPanel;
        var lines = new List<string>
        {
            $"panel  = {panel.ActualWidth:0}x{panel.ActualHeight:0}",
        };

        foreach ((string name, FrameworkElement bar) in new (string, FrameworkElement)[]
                 { ("top", ReaderView.ChromeTop), ("bottom", ReaderView.ChromeBottom) })
        {
            Point o = bar.TranslatePoint(new Point(0, 0), panel);
            lines.Add($"{name,-6} = x{o.X:0} y{o.Y:0} w{bar.ActualWidth:0} h{bar.ActualHeight:0}");
        }

        Point top = ReaderView.ChromeTop.TranslatePoint(new Point(0, 0), panel);
        double cx = top.X + ReaderView.ChromeTop.ActualWidth / 2;
        double cy = top.Y + ReaderView.ChromeTop.ActualHeight / 2;
        double w = panel.ActualWidth, h = panel.ActualHeight;

        (string Name, double X, double Y, bool Expect)[] cases =
        [
            ("左侧空白",     20,      30,     false),   // 旧实现此处 y<64 会误弹出
            ("右侧空白",     w - 20,  30,     false),
            ("顶栏胶囊中心", cx,      cy,     true),
            ("顶部边缘带",   cx,      4,      true),
            ("底部边缘带",   cx,      h - 4,  true),
            ("页面正中",     cx,      h / 2,  false),
        ];

        foreach (var c in cases)
        {
            bool actual = ReaderView.InChromeTrigger(new Point(c.X, c.Y));
            lines.Add($"{c.Name}: ({c.X:0},{c.Y:0}) -> {actual} (expect {c.Expect}) "
                      + $"{(actual == c.Expect ? "OK" : "FAIL")}");
        }

        File.WriteAllLines(Path.Combine(dir, "diag-chrome.txt"), lines);
    }

    /// <summary>
    /// 底栏几何守卫。六条硬约束：
    /// ① 进度条宽度 = (版面宽 − 底栏左右边距) × BottomProgressRatio，只随窗口走；
    /// ② 底栏背景框整体在版面里居中，且**紧贴内容**——框里除了内边距不该有闲置空白；
    /// ③ 页码长度不定但封顶槽宽，且内容左对齐——位数变多只向右长，起笔不动；
    /// ④ 页码长短不改变底栏背景框长度、也不挪动滑块（槽定宽，框贴合内容）；
    /// ⑤ 章节名已从底栏移除，XAML 里不许再挂回来；
    /// ⑥ 点击定位（规范 v2.3）：换算正确 + 接线没被吃掉 + 真按点位跳页；
    /// 另测已读段填充（DecreaseRepeatButton）宽度是否与 Value 成比例。
    /// </summary>
    private async Task DumpBottomBar(string dir)
    {
        var panel = ReaderView.ReaderPanel;
        var bar = ReaderView.ChromeBottom;
        var slider = ReaderView.ProgressSlider;
        var pageInfo = ReaderView.PageInfo;

        string page = pageInfo.Text;
        double value = slider.Value;

        double bl = bar.BorderThickness.Left, br = bar.BorderThickness.Right;
        double avail = panel.ActualWidth - bar.Margin.Left - bar.Margin.Right;
        double expect = Math.Clamp(Math.Round(avail * Views.ReaderView.BottomProgressRatio),
                                   Views.ReaderView.BottomProgressMin, Views.ReaderView.BottomProgressMax);
        double slot = Views.ReaderView.BottomSlotWidth;

        var lines = new List<string>
        {
            $"panel={panel.ActualWidth:0} bar=w{bar.ActualWidth:0} avail={avail:0}"
        };

        // ① 比例宽度
        _window.UpdateLayout();
        double sw = slider.ActualWidth;
        lines.Add($"ratio: slider={sw:0} expect={expect:0} "
                  + $"{(Math.Abs(sw - expect) < 0.5 ? "OK" : "FAIL")} "
                  + $"(={sw / avail:P1} of avail)");

        // ② 底栏整体在版面里居中
        Point bp = bar.TranslatePoint(new Point(0, 0), panel);
        double panelLeft = bp.X;
        double panelRight = panel.ActualWidth - (bp.X + bar.ActualWidth);
        lines.Add($"框居中: left={panelLeft:0.0} right={panelRight:0.0} "
                  + $"{(Math.Abs(panelLeft - panelRight) < 1 ? "OK" : "FAIL")}");

        // ②b 框贴合内容：左侧不该有闲置空白，框长 = 内边距 + 滑块 + 间距 + 页码槽
        Point sp = slider.TranslatePoint(new Point(0, 0), bar);
        double leftGap = sp.X - bl - bar.Padding.Left;
        double wantBar = bl + br + bar.Padding.Left + bar.Padding.Right
                         + sw + pageInfo.Margin.Left + slot;
        lines.Add($"贴内容: 左闲置={leftGap:0.0} (expect 0) "
                  + $"{(Math.Abs(leftGap) < 1 ? "OK" : "FAIL")}  "
                  + $"框长={bar.ActualWidth:0} expect={wantBar:0} "
                  + $"{(Math.Abs(bar.ActualWidth - wantBar) < 1 ? "OK" : "FAIL")}");

        // ③ 页码：四种长度下底栏长度与滑块位置都不变、页码左边缘不动
        //    前三条是现实里会出现的最长形态（不许被省略号截断），第四条是离谱长度
        //    （必须被定宽槽封顶走省略号，这才叫「有最大长度」）
        string[] cases =
        [
            "1 / 2 · 0%", "3 / 42 · 62%", "12 / 108 · 100%", "12345 / 123456789 · 100%",
        ];
        var sliders = new List<double>();
        var bars = new List<double>();
        var lefts = new List<double>();
        var widths = new List<double>();
        var sliderX = new List<double>();
        foreach (var text in cases)
        {
            pageInfo.Text = text;
            // 先放开定宽槽量文本自然宽度（判断会不会触发省略号），再恢复定宽
            pageInfo.Width = double.NaN;
            _window.UpdateLayout();
            widths.Add(pageInfo.ActualWidth);
            pageInfo.Width = slot;
            _window.UpdateLayout();
            sliders.Add(slider.ActualWidth);
            bars.Add(bar.ActualWidth);
            lefts.Add(pageInfo.TranslatePoint(new Point(0, 0), bar).X);
            sliderX.Add(slider.TranslatePoint(new Point(0, 0), panel).X);
            lines.Add($"page \"{text}\": 文本自然宽={widths[^1]:0}/{slot:0} "
                      + $"left={lefts[^1]:0.0} bar={bars[^1]:0} sliderX={sliderX[^1]:0.0}");
        }

        bool stable = sliders.All(v => Math.Abs(v - sliders[0]) < 0.5)
                      && bars.All(v => Math.Abs(v - bars[0]) < 0.5);
        bool anchored = lefts.All(v => Math.Abs(v - lefts[0]) < 0.5);
        bool noClip = widths.Take(3).All(v => v <= slot + 0.5);
        bool growsRight = widths[2] > widths[0] + 0.5;   // 长文本确实更宽，说明是左对齐而非右对齐
        bool capWorks = widths[3] > slot + 0.5;   // 离谱长度确实超出槽宽，会走省略号
        bool sliderStill = sliderX.All(v => Math.Abs(v - sliderX[0]) < 0.5);
        lines.Add($"框长不变: {(stable ? "OK" : "FAIL")}  "
                  + $"起笔不动: {(anchored ? "OK" : "FAIL")}  "
                  + $"现实形态不截断: {(noClip ? "OK" : "FAIL")}  "
                  + $"向右生长: {(growsRight ? "OK" : "FAIL")}  "
                  + $"超长封顶: {(capWorks ? "OK" : "FAIL")}  "
                  + $"滑块不挪: {(sliderStill ? "OK" : "FAIL")}");

        // ③b 页码必须紧贴在进度条右侧 18px，且右槽不越出底栏内区
        double wantLeft = sp.X + sw + pageInfo.Margin.Left;
        double pageRight = lefts[0] + slot;
        bool adjacent = Math.Abs(lefts[0] - wantLeft) < 1.5;
        // 非 100% 缩放下 UseLayoutRounding 会把整框收整到物理像素（125% 时 680 的框被收 1 DIP），
        // 定宽页码槽的右缘因此最多越过内区 1 DIP；留 1 DIP + 0.1 的容差
        bool inside = pageRight <= bar.ActualWidth - br - bar.Padding.Right + 1.1;
        lines.Add($"贴右: left={lefts[0]:0.0} want={wantLeft:0.0} {(adjacent ? "OK" : "FAIL")}  "
                  + $"不越界: 右={pageRight:0.0} 内右={bar.ActualWidth - br - bar.Padding.Right:0.0} "
                  + $"{(inside ? "OK" : "FAIL")}");

        // ④ 章节名已移除：底栏里不该再解析出 BottomChapter
        lines.Add($"无章节名: {(bar.FindName("BottomChapter") == null ? "OK" : "FAIL")}");

        // ⑤ 已读段填充：宽度应 ≈ (value-min)/(max-min) × (轨道宽 - thumb 宽)
        pageInfo.Text = cases[1];   // 用「常见」文本截图，极长形态由上一步的数值断言覆盖
        slider.Value = 62;
        _window.UpdateLayout();
        slider.ApplyTemplate();
        var track = slider.Template?.FindName("PART_Track", slider) as Track;
        if (track == null)
        {
            lines.Add("fill: PART_Track not found (FAIL)");
        }
        else
        {
            double trackW = track.ActualWidth, thumbW = track.Thumb?.ActualWidth ?? 0;
            double fill = track.DecreaseRepeatButton?.ActualWidth ?? -1;
            double want = (slider.Value - slider.Minimum)
                          / (slider.Maximum - slider.Minimum)
                          * (trackW - thumbW);
            lines.Add($"fill: track={trackW:0} thumb={thumbW:0} fill={fill:0} "
                      + $"expect={want:0} {(Math.Abs(fill - want) < 2 ? "OK" : "FAIL")}");

            // ⑥a 点击落点换算（规范 v2.3）：轨道 25% / 75% 处点下去应得到约 25 / 75。
            //    点击定位走的就是 PercentAtPoint → Track.ValueFromPoint 这一条换算路径。
            double span = trackW - thumbW;
            double at25 = ReaderView.PercentAtPoint(new Point(thumbW / 2 + span * 0.25, track.ActualHeight / 2));
            double at75 = ReaderView.PercentAtPoint(new Point(thumbW / 2 + span * 0.75, track.ActualHeight / 2));
            lines.Add($"点击落点: 25%→{at25:0.0} 75%→{at75:0.0} "
                      + $"{(Math.Abs(at25 - 25) < 2 && Math.Abs(at75 - 75) < 2 ? "OK" : "FAIL")}");
        }
        Snap(dir, "11-bottom-bar.png");   // 62% 下的底栏形态，供人眼确认填充与居中
        ReaderView.PinChrome(false);

        // ⑥b 点击定位接线（规范 v2.3）。只量换算不够——第一版换算全对却点不动：
        //     隐式 Slider 样式 IsMoveToPointEnabled=True，其类处理器在预览阶段改值并
        //     e.Handled = true，挂在 Slider 上的实例处理器根本收不到事件。所以三条一起看：
        //     属性已关 / 点位能命中进度条（没被浮层盖住）/ 按点位跳页真的生效。
        var clickTrack = slider.Template?.FindName("PART_Track", slider) as Track;
        bool moveToPointOff = !slider.IsMoveToPointEnabled;
        bool hotZone = false;
        if (clickTrack != null)
        {
            Point onTrack = slider.TranslatePoint(
                new Point(clickTrack.ActualWidth / 2, slider.ActualHeight / 2), panel);
            hotZone = panel.InputHitTest(onTrack) is DependencyObject hit
                      && IsWithinVisual(hit, slider);
        }
        var origin = Position;
        long offset0 = Reader.CurrentPage?.GlobalOffset ?? 0;
        if (clickTrack != null)
        {
            // 70% 处「点一下」：走的就是底栏点击的内核（同一条 SeekAtBarPointAsync）
            await ReaderView.SeekAtBarPointAsync(new Point(clickTrack.ActualWidth * 0.7, clickTrack.ActualHeight / 2));
            await Task.Delay(500);
        }
        double clickedValue = slider.Value;
        var landed = Position;
        bool moved = landed != origin;
        bool seekOk = clickTrack != null && Math.Abs(clickedValue - 70) < 3 && moved;
        lines.Add($"⑥ 点击定位: moveToPointOff={(moveToPointOff ? "OK" : "FAIL")} "
                  + $"热区命中={(hotZone ? "OK" : "FAIL")} "
                  + $"70%处→value={clickedValue:0.0} 落点=ch{landed.Chapter}p{landed.Page}(原 ch{origin.Chapter}p{origin.Page}) "
                  + $"{(seekOk ? "OK" : "FAIL")}");

        // 还原阅读位置与回退提示，别把探针的位移留给后面的守卫
        Reader.HideJumpBackCommand.Execute(null);
        await Reader.Session.SeekToOffsetAsync(offset0);
        await Task.Delay(400);
        var restored = Position;
        bool backOk = restored == origin;
        lines.Add($"还原: ch{restored.Chapter}p{restored.Page} (expect ch{origin.Chapter}p{origin.Page}) {(backOk ? "OK" : "FAIL")}");

        // 页码槽的文字在测试期间被改写过，这里把绑定接回去，再由视图模型的值恢复
        pageInfo.Width = slot;
        pageInfo.SetBinding(System.Windows.Controls.TextBlock.TextProperty,
            new Binding("PageInfoText") { Mode = BindingMode.OneWay });
        slider.Value = value;
        _window.UpdateLayout();
        lines.Add($"restored: page=\"{pageInfo.Text}\" value={slider.Value:0.0}");

        File.WriteAllLines(Path.Combine(dir, "diag-bottom.txt"), lines);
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

    /// <summary>
    /// 页眉页脚守卫（规范 v2.2 §3.7 / §4.3「窗口基准的几何边距」）。六条硬约束：
    /// ① 三块纵向几何：页眉块贴窗口顶、正文紧随、页脚块贴窗口底，三块高之和 = 阅读区高；
    /// ② 文字宽 = 版心宽；分隔线宽 = 窗口宽 − 左右边距，且都画在朝向正文的一侧；
    /// ③ chrome 浮现时淡出、隐去时恢复；
    /// ④ 页码随翻页实时更新，进度与底栏滑块同源；翻页后必须翻回原页（探针不得改变阅读位置）；
    /// ⑤ 隐藏页眉/页脚整块收起，正文顶上来（重排，正文变高）；
    /// ⑥ 字号三档生效并持久化；结束时恢复默认，避免污染本机配置。
    /// </summary>
    private async Task DumpRunningBands(string dir)
    {
        var lines = new List<string>();
        _window.UpdateLayout();

        var panel = ReaderView.ReaderPanel;
        var headText = ReaderView.RunningHeadText;
        var footLeft = ReaderView.RunningFootLeft;
        var footRight = ReaderView.RunningFootRight;
        var running = Settings.Running;
        var typo = Settings.Typography.Model;

        // ① 三块纵向几何
        double hostH = ReaderView.PageHost.ActualHeight;
        double headH = ReaderView.HeadHost.ActualHeight;
        double bodyH = Page.ActualHeight;
        double footH = ReaderView.FootHost.ActualHeight;
        double frameH = panel.ActualHeight;
        double headTop = ReaderView.HeadHost.TranslatePoint(new Point(0, 0), _window).Y;
        double footBottom = ReaderView.FootHost.TranslatePoint(new Point(0, 0), _window).Y + footH;
        bool geoOk = Math.Abs(headTop) < 0.6 && Math.Abs(headH + bodyH + footH - hostH) < 0.6
                     && Math.Abs(footBottom - frameH) < 1.0;
        lines.Add($"① 几何: 阅读区={hostH:0}/{frameH:0} 页眉块={headH:0} 正文={bodyH:0} 页脚块={footH:0} "
                  + $"页眉顶={headTop:0.0} 页脚底={footBottom:0.0} {(geoOk ? "OK" : "FAIL")}");

        // ② 文字宽 = 版心宽；分隔线宽 = min(窗口宽 × 长度%, 窗口宽 − 2 × max(左, 右)) 且恒居中；线在朝正文一侧
        double cw = Page.ContentWidth;
        double panelLeft = panel.TranslatePoint(new Point(0, 0), _window).X;
        double divLeft = ReaderView.HeadDivider.TranslatePoint(new Point(0, 0), _window).X - panelLeft;
        double divW = ReaderView.HeadDivider.ActualWidth;
        double expectW = Typo.DividerLength(panel.ActualWidth, typo.HeadLen, typo.HeadMl, typo.HeadMr);
        double headDivY = ReaderView.HeadDivider.TranslatePoint(new Point(0, 0), _window).Y;
        double bodyTop = Page.TranslatePoint(new Point(0, 0), _window).Y;
        double footDivY = ReaderView.FootDivider.TranslatePoint(new Point(0, 0), _window).Y;
        double bodyBottom = bodyTop + Page.ActualHeight;
        bool widthOk = Math.Abs(ReaderView.HeadTextRow.ActualWidth - cw) < 1
                       && Math.Abs(ReaderView.FootTextRow.ActualWidth - cw) < 1;
        double expectLeft = (panel.ActualWidth - expectW) / 2;   // 恒居中 ⇒ 两侧留白相等
        bool lineOk = Math.Abs(divW - expectW) < 1 && Math.Abs(divLeft - expectLeft) < 1
                      && headDivY <= bodyTop - 0.5 && footDivY + ReaderView.FootDivider.ActualHeight >= bodyBottom + 0.5;
        lines.Add($"② 宽度: 文字={ReaderView.HeadTextRow.ActualWidth:0}/{ReaderView.FootTextRow.ActualWidth:0} 版心={cw:0} "
                  + $"{(widthOk ? "OK" : "FAIL")}  线宽={divW:0} expect={expectW:0} 线左={divLeft:0}/{expectLeft:0} "
                  + $"线位 上={headDivY:0.0}≤{bodyTop:0.0} 下={footDivY:0.0}≥{bodyBottom:0.0} "
                  + $"{(lineOk ? "OK" : "FAIL")}");

        // ③ chrome 联动（200ms 淡入淡出，等 350ms 落定再量）。
        //    量「浮现」那一侧必须先锁定 chrome：否则 320ms 后它会自动收起，
        //    页眉页脚正在淡回，量到的就是中途值（曾误报 FAIL）。
        ReaderView.HideChrome(force: true);
        await Task.Delay(350);
        double headHidden = ReaderView.HeadHost.Opacity, footHidden = ReaderView.FootHost.Opacity;
        Snap(dir, "12-running-bands.png");   // chrome 隐去时的常驻形态，供人眼确认
        ReaderView.PinChrome(true);
        ReaderView.ShowChrome();
        await Task.Delay(350);
        double headShown = ReaderView.HeadHost.Opacity;
        bool chromeStillUp = ReaderView.ChromeVisible;
        ReaderView.PinChrome(false);
        bool fadeOk = Math.Abs(headHidden - 1) < 0.05 && Math.Abs(footHidden - 1) < 0.05
                      && Math.Abs(headShown) < 0.05 && chromeStillUp;
        lines.Add($"③ chrome 联动: 隐去 head={headHidden:0.00} foot={footHidden:0.00} (expect 1)  "
                  + $"浮现 head={headShown:0.00} (expect 0) chrome 仍在={chromeStillUp}  {(fadeOk ? "OK" : "FAIL")}");

        // ④ 文本、进度同源、翻页更新（翻完必须翻回原页）
        string headTextValue = headText.Text;
        string leftBefore = footLeft.Text;
        string rightText = footRight.Text;
        string expectRight = $"全书 {ReaderView.ProgressSlider.Value:0}%";
        var before = Position;
        await NextPageAsync();
        string leftAfter = footLeft.Text;
        await PrevPageAsync();
        bool pageRestored = Position == before;
        lines.Add($"④ 文本: 页眉=\"{headTextValue}\" 页脚左=\"{leftBefore}\" 页脚右=\"{rightText}\"");
        lines.Add($"   进度同源: {(rightText == expectRight ? "OK" : "FAIL")} (expect \"{expectRight}\")");
        lines.Add($"   翻页更新: \"{leftBefore}\" -> \"{leftAfter}\" {(leftAfter != leftBefore ? "OK" : "FAIL")}  "
                  + $"翻回原页: {(pageRestored ? "OK" : "FAIL")}");

        // ④b 不得误截断、左右不得重叠
        var mHead = headText.DebugMetrics;
        var mLeft = footLeft.DebugMetrics;
        var mRight = footRight.DebugMetrics;
        bool noTrim = mHead is { Trimmed: false } && mLeft is { Trimmed: false } && mRight is { Trimmed: false };
        bool noOverlap = footLeft.ActualWidth == 0 || footRight.ActualWidth == 0
                         || footLeft.ActualWidth + footRight.ActualWidth <= ReaderView.FootTextRow.ActualWidth + 0.5;
        lines.Add($"④b 截断/重叠: head={(mHead?.Trimmed ?? false ? "TRIM" : "none")} "
                  + $"left={(mLeft?.Trimmed ?? false ? "TRIM" : "none")} right={(mRight?.Trimmed ?? false ? "TRIM" : "none")} "
                  + $"{(noTrim ? "OK" : "FAIL")}  左右不重叠: {(noOverlap ? "OK" : "FAIL")}");
        lines.Add($"    实际绘制: 页眉=\"{mHead?.Shown}\" 左=\"{mLeft?.Shown}\" 右=\"{mRight?.Shown}\"");

        // ⑤ 隐藏即整块收起、正文顶上来（块高可变，允许重排）
        double bodyBeforeH = Page.ActualHeight;
        running.IsHeadHidden = true;
        running.IsFootHidden = true;
        await running.SaveAsync();
        _window.UpdateLayout();
        double bodyAfterH = Page.ActualHeight;
        bool hideOk = ReaderView.HeadHost.Visibility == Visibility.Collapsed
                      && ReaderView.FootHost.Visibility == Visibility.Collapsed
                      && bodyAfterH > bodyBeforeH + 1;
        lines.Add($"⑤ 隐藏: head={ReaderView.HeadHost.Visibility} foot={ReaderView.FootHost.Visibility} "
                  + $"正文高 {bodyBeforeH:0}->{bodyAfterH:0}（应变大） {(hideOk ? "OK" : "FAIL")}");

        // ⑥ 字号三档 + 持久化往返
        var sizes = new List<string>();
        foreach (double size in new[] { 10d, 11d, 12d })
        {
            if (size == 10) running.IsSize10 = true;
            else if (size == 11) running.IsSize11 = true;
            else running.IsSize12 = true;
            await running.SaveAsync();
            sizes.Add($"{size:0}->{headText.FontSize:0}/{footLeft.FontSize:0}/{footRight.FontSize:0}");
        }
        double? savedSize = await _library.GetSettingAsync<double>(SettingsStore.KeyPageHfFontSize);
        bool sizeOk = Math.Abs(headText.FontSize - 12) < 0.01
                      && savedSize.HasValue && Math.Abs(savedSize.Value - 12) < 0.01;
        lines.Add($"⑥ 字号: {string.Join("  ", sizes)}  持久化={savedSize:0} {(sizeOk ? "OK" : "FAIL")}");

        // 恢复默认：探针不得污染本机配置
        running.Load(RunningHeadFoot.Default);
        await running.SaveAsync();
        ReaderView.HideChrome(force: true);
        await Task.Delay(300);
        var model = running.Model;
        lines.Add($"restored: head={model.Head} foot={model.Foot} size={model.FontSize:0} "
                  + $"页眉=\"{headText.Text}\" 页脚左=\"{footLeft.Text}\" 页脚右=\"{footRight.Text}\"");
        ReaderView.ShowChrome();

        File.WriteAllLines(Path.Combine(dir, "diag-running.txt"), lines);
    }

    /// <summary>
    /// 排版自定义面板守卫（规范 v2.2 §4.3）。七条硬约束：
    /// ① 一级 → 二级导航：排版入口打开后一级隐、二级显，其余二级不串台；
    /// ② 页眉对齐三档 / 页脚对齐四档（两侧分列 = 双列，其余由单行承接）；
    /// ③ 分隔线开关直接改发丝线厚度；
    /// ④ 页眉脚边距落到 Padding、正文四向边距落到 PagePadding，且版心宽随之收窄；
    /// ⑤ 字距进「分页 + 渲染」同口径：最宽行（自然宽 + 字距 × 字数）仍不越版心；
    /// ⑥ 字重四档落到 Page.FontWeight；
    /// ⑦ 恢复默认必须先过二次确认：取消不落地、确认后全部回初始值。
    /// 结尾恢复默认并退出二级面板，探针不污染本机配置。
    /// </summary>
    private async Task DumpTypoPanelAsync(string dir)
    {
        var lines = new List<string>();
        _window.UpdateLayout();
        var typo = Settings.Typography;
        var running = Settings.Running;
        var panel = ReaderView.ReaderPanel;

        // ① 一级 → 二级
        _shell.OpenDrawer(DrawerTab.Settings);
        await Task.Delay(300);
        Settings.OpenTypographyCommand.Execute(null);
        _window.UpdateLayout();
        var settingsPanel = Drawer.PanelSetHost;
        bool navOk = settingsPanel.SetHome.Visibility == Visibility.Collapsed
                     && settingsPanel.SubTypo.Visibility == Visibility.Visible
                     && settingsPanel.SubVoice.Visibility == Visibility.Collapsed
                     && settingsPanel.SubTap.Visibility == Visibility.Collapsed;
        lines.Add($"① 导航: 一级={settingsPanel.SetHome.Visibility} 排版={settingsPanel.SubTypo.Visibility} "
                  + $"朗读={settingsPanel.SubVoice.Visibility} 点击区={settingsPanel.SubTap.Visibility} {(navOk ? "OK" : "FAIL")}");

        // ①a 排版页默认落在「正文」页签；切到「页面」页签后页眉页脚与正文边距设置才可见
        _window.UpdateLayout();
        bool defaultTextTab = SubTypo.TypoTabText.IsChecked == true
                              && SubTypo.TypoTextPane.Visibility == Visibility.Visible
                              && SubTypo.TypoPagePane.Visibility == Visibility.Collapsed;
        // ①c 纸面预览（v3.0）：正文预览字号 = 正文字号 × 0.68，页眉页脚预览字号 = 页眉字号 × 0.9
        double pvBodySize = SubTypo.PvBodyP1.FontSize;
        double pvHeadSize = SubTypo.PvHead.FontSize;
        bool previewOk = SubTypo.TypoPreview.Visibility == Visibility.Visible
                         && SubTypo.PvHeadBand.Visibility == Visibility.Visible
                         && SubTypo.PvFootBand.Visibility == Visibility.Visible
                         && Math.Abs(pvBodySize - Settings.FontSize * 0.68) < 0.05
                         && Math.Abs(pvHeadSize - running.Model.FontSize * 0.9) < 0.05;
        lines.Add($"①a 页签/预览: 默认正文页签={defaultTextTab} 预览正文={pvBodySize:0.0}({Settings.FontSize * 0.68:0.0}) "
                  + $"预览页眉={pvHeadSize:0.0}({running.Model.FontSize * 0.9:0.0}) 预览页眉带={SubTypo.PvHeadBand.Visibility} "
                  + $"预览页脚带={SubTypo.PvFootBand.Visibility} {(defaultTextTab && previewOk ? "OK" : "FAIL")}");
        SubTypo.TypoTabPage.IsChecked = true;
        await Task.Delay(250);
        _window.UpdateLayout();
        bool pageTabShown = SubTypo.TypoPagePane.Visibility == Visibility.Visible
                            && SubTypo.TypoTextPane.Visibility == Visibility.Collapsed;
        lines.Add($"①a2 切到页面页签: 页面={SubTypo.TypoPagePane.Visibility} 正文={SubTypo.TypoTextPane.Visibility} "
                  + $"{(pageTabShown ? "OK" : "FAIL")}");

        // ①b 分段不越界：页脚/页眉内容各 4 段（页码·进度 / 页码 / 进度 / 自定义），最右段不能挤出分段槽
        _window.UpdateLayout();
        double maxRight = 0;
        var footSeg = SubTypo.FootSeg;
        foreach (var child in footSeg.Children.OfType<FrameworkElement>())
        {
            var pt = child.TranslatePoint(new Point(child.ActualWidth, 0), footSeg);
            maxRight = Math.Max(maxRight, pt.X);
        }
        bool noClip = footSeg.Children.Count == 4 && maxRight <= footSeg.ActualWidth + 0.5;
        lines.Add($"①b 页脚分段: 段数={footSeg.Children.Count} 最右={maxRight:0} "
                  + $"可用={footSeg.ActualWidth:0} {(noClip ? "OK" : "FAIL")}");

        // ② 对齐
        typo.IsHeadCenter = true;
        await Task.Delay(80);
        var headAlign = ReaderView.RunningHeadText.HorizontalAlignment;
        typo.IsFootLeft = true;
        await Task.Delay(80);
        bool footSingle = ReaderView.RunningFootSingle.Visibility == Visibility.Visible
                          && ReaderView.RunningFootLeft.Visibility == Visibility.Collapsed
                          && ReaderView.RunningFootRight.Visibility == Visibility.Collapsed;
        string singleText = ReaderView.RunningFootSingle.Text;
        typo.IsFootRight = true;
        await Task.Delay(80);
        var footAlign = ReaderView.RunningFootSingle.HorizontalAlignment;
        typo.IsFootSplit = true;
        await Task.Delay(80);
        bool footSplit = ReaderView.RunningFootLeft.Visibility == Visibility.Visible
                         && ReaderView.RunningFootRight.Visibility == Visibility.Visible
                         && ReaderView.RunningFootSingle.Visibility == Visibility.Collapsed;
        bool alignOk = headAlign == HorizontalAlignment.Center && footSingle
                       && footAlign == HorizontalAlignment.Right && footSplit;
        lines.Add($"② 对齐: 页眉居中={headAlign} 页脚居左单行={footSingle}(\"{singleText}\") "
                  + $"页脚居右={footAlign} 回分列={footSplit} {(alignOk ? "OK" : "FAIL")}");

        // ③ 分隔线开关（独立 Rectangle，不再靠 Border 厚度）
        typo.HeadDivider = false;
        typo.FootDivider = false;
        await Task.Delay(120);
        _window.UpdateLayout();
        bool noLine = ReaderView.HeadDivider.Visibility == Visibility.Collapsed
                      && ReaderView.FootDivider.Visibility == Visibility.Collapsed;
        // 线关掉后，下/上边距必须变成「页眉文字→正文」「正文→页脚文字」的间距（同量，不能凭空多出 1px 的线）；
        // 正文自带上下留白（PagePadding），所以文字侧还要再加上它，量的才是真正的字间距离
        double bodyTopY = Page.TranslatePoint(new Point(0, 0), _window).Y;
        double bodyBottomY = bodyTopY + Page.ActualHeight;
        double headTextBottomY = ReaderView.RunningHeadText.TranslatePoint(new Point(0, 0), _window).Y
                                 + ReaderView.RunningHeadText.ActualHeight;
        double footTextTopY = ReaderView.RunningFootLeft.TranslatePoint(new Point(0, 0), _window).Y;
        var paperNoLine = Page.PagePadding;
        double gapHeadNoLine = bodyTopY + paperNoLine.Top - headTextBottomY;
        double gapFootNoLine = footTextTopY - (bodyBottomY - paperNoLine.Bottom);
        var m = typo.Model;
        double expectHeadGap = m.HeadMb + m.BodyMt;
        double expectFootGap = m.FootMt + m.BodyMb;
        bool gapOk = Math.Abs(gapHeadNoLine - expectHeadGap) < 1
                     && Math.Abs(gapFootNoLine - expectFootGap) < 1;
        typo.HeadDivider = true;
        typo.FootDivider = true;
        await Task.Delay(120);
        bool lineBack = ReaderView.HeadDivider.Visibility == Visibility.Visible
                        && ReaderView.FootDivider.Visibility == Visibility.Visible;
        lines.Add($"③ 分隔线: 关={noLine} 开={lineBack} 无线时间距 眉→文={gapHeadNoLine:0.0}/{expectHeadGap:0}"
                  + $"(下边距{m.HeadMb:0}+正文留白{m.BodyMt:0}) "
                  + $"文→脚={gapFootNoLine:0.0}/{expectFootGap:0} {(gapOk ? "OK" : "FAIL")} "
                  + $"{(noLine && lineBack && gapOk ? "OK" : "FAIL")}");

        // ④a 边距是几何距离（窗口基准）：文字距顶 / 文字→线 / 线→文字 / 文字→底 / 线距左右边
        typo.HeadMt = 34;
        typo.HeadMb = 18;
        typo.FootMt = 12;
        typo.FootMb = 40;
        // 分隔线：页眉 100% + 左 60 / 右 24（居中 ⇒ 取 60 生效，两侧各 60）；
        // 页脚 50% + 202/202（百分比先撞线：L = W × 50%），用来验「上下各自独立」
        typo.HeadLen = 100;
        typo.HeadMl = 60;
        typo.HeadMr = 24;
        typo.FootLen = 50;
        typo.FootMl = 202;
        typo.FootMr = 202;
        await Task.Delay(250);
        _window.UpdateLayout();
        double headTopY = ReaderView.RunningHeadText.TranslatePoint(new Point(0, 0), _window).Y;
        double headBottomY = headTopY + ReaderView.RunningHeadText.ActualHeight;
        double headDivTopY = ReaderView.HeadDivider.TranslatePoint(new Point(0, 0), _window).Y;
        double footDivTopY = ReaderView.FootDivider.TranslatePoint(new Point(0, 0), _window).Y;
        double footTopY = ReaderView.RunningFootLeft.TranslatePoint(new Point(0, 0), _window).Y;
        double footBottomY = footTopY + ReaderView.RunningFootLeft.ActualHeight;
        double windowW = panel.ActualWidth;
        double hDivLeft = ReaderView.HeadDivider.TranslatePoint(new Point(0, 0), _window).X
                          - panel.TranslatePoint(new Point(0, 0), _window).X;
        double hDivRightGap = windowW - (hDivLeft + ReaderView.HeadDivider.ActualWidth);
        double fDivLeft = ReaderView.FootDivider.TranslatePoint(new Point(0, 0), _window).X
                          - panel.TranslatePoint(new Point(0, 0), _window).X;
        double fDivRightGap = windowW - (fDivLeft + ReaderView.FootDivider.ActualWidth);
        double hDivExpect = Math.Max(0, Math.Min(windowW, windowW - 2 * 60));       // 100% 撞间距上限 → W − 120
        double fDivExpect = Math.Max(0, Math.Min(windowW * 0.5, windowW - 404));    // 50% 先撞线 → W / 2
        double gapHead = headDivTopY - headBottomY;
        double gapFoot = footTopY - (footDivTopY + ReaderView.FootDivider.ActualHeight);
        double gapBottom = panel.ActualHeight - footBottomY;
        // 居中守卫：左右间距不等（60 / 24）也必须两侧留白相等，取较大者生效
        bool geoOk = Math.Abs(headTopY - 34) < 1 && Math.Abs(gapHead - 18) < 1
                     && Math.Abs(gapFoot - 12) < 1 && Math.Abs(gapBottom - 40) < 1
                     && Math.Abs(ReaderView.HeadDivider.ActualWidth - hDivExpect) < 1
                     && Math.Abs(hDivLeft - hDivRightGap) < 1 && Math.Abs(hDivLeft - 60) < 1
                     && Math.Abs(ReaderView.FootDivider.ActualWidth - fDivExpect) < 1
                     && Math.Abs(fDivLeft - fDivRightGap) < 1;
        lines.Add($"④a 边距几何: 页眉顶={headTopY:0.0}(34) 眉→线={gapHead:0.0}(18) "
                  + $"线→脚={gapFoot:0.0}(12) 脚→底={gapBottom:0.0}(40) "
                  + $"眉线宽={ReaderView.HeadDivider.ActualWidth:0}/{hDivExpect:0} 两侧={hDivLeft:0.0}/{hDivRightGap:0.0} "
                  + $"脚线宽={ReaderView.FootDivider.ActualWidth:0}/{fDivExpect:0} 两侧={fDivLeft:0.0}/{fDivRightGap:0.0} "
                  + $"{(geoOk ? "OK" : "FAIL")}");

        // ④a2 上下线各自独立：只关页脚线，页眉线必须还在；线长随窗口宽变化（非固定 px）
        typo.FootDivider = false;
        await Task.Delay(150);
        bool footOff = ReaderView.FootDivider.Visibility == Visibility.Collapsed
                       && ReaderView.HeadDivider.Visibility == Visibility.Visible;
        typo.FootDivider = true;
        _window.Width += 120;
        await Task.Delay(450);
        _window.UpdateLayout();
        double w2 = panel.ActualWidth;
        double hDivAfter = ReaderView.HeadDivider.ActualWidth;
        bool lenFollows = Math.Abs(hDivAfter - Math.Max(0, Math.Min(w2, w2 - 120))) < 1.5
                          && w2 - windowW > 100;
        _window.Width -= 120;
        await Task.Delay(450);
        _window.UpdateLayout();
        lines.Add($"④a2 线各自独立: 只关页脚线 页眉线在={footOff} 窗口 {windowW:0}->{w2:0} "
                  + $"眉线宽 {ReaderView.HeadDivider.ActualWidth:0}->{hDivAfter:0} "
                  + $"{(footOff && lenFollows ? "OK" : "FAIL")}");

        // ④b 正文边距 → PagePadding 与版心宽（版心宽受 40em 上限约束，故按 min 求期望；四向都要落到内边距）
        // ④a2 改过窗口宽，等布局落定再取基线（曾因量到过渡帧的版心而误报）
        await Task.Delay(200);
        _window.UpdateLayout();
        double cwBefore = Page.ContentWidth;
        typo.BodyMt = 16;
        typo.BodyMb = 18;
        typo.BodyMl = 24;
        typo.BodyMr = 16;
        await Task.Delay(300);
        double cwAfter = Page.ContentWidth;
        var paper = Page.PagePadding;
        double cwExpect = Math.Min(Math.Max(1, Page.ActualWidth - paper.Left - paper.Right),
                                   Page.FontSize * Page.MaxContentEms);
        // 边距一旦生效，行长必须跟着变宽（收窄边距 = 放宽行长），这是「边距无用」的回归守卫
        bool bodyOk = Math.Abs(paper.Left - 24) < 0.01 && Math.Abs(paper.Top - 16) < 0.01
                      && Math.Abs(paper.Right - 16) < 0.01 && Math.Abs(paper.Bottom - 18) < 0.01
                      && Math.Abs(cwAfter - cwExpect) < 1.0 && cwAfter > cwBefore + 100;
        lines.Add($"④b 正文边距: padding=({paper.Left:0},{paper.Top:0},{paper.Right:0},{paper.Bottom:0})"
                  + $"(24,16,16,18) "
                  + $"版心 {cwBefore:0}->{cwAfter:0} expect={cwExpect:0} {(bodyOk ? "OK" : "FAIL")}");

        // ④c 窗口变宽 → 行长等量变宽（版心不再钉死 40em，只有撞上 72em 上限才封顶）
        typo.BodyMl = 202;
        typo.BodyMr = 202;
        await Task.Delay(350);
        double winW1 = Page.ActualWidth, cwW1 = Page.ContentWidth;
        _window.Width += 160;
        await Task.Delay(450);
        _window.UpdateLayout();
        double winW2 = Page.ActualWidth, cwW2 = Page.ContentWidth;
        var sidePaper = Page.PagePadding;
        double cwW2Expect = Math.Min(Math.Max(1, winW2 - sidePaper.Left - sidePaper.Right),
                                     Page.FontSize * Page.MaxContentEms);
        bool resizeOk = winW2 - winW1 > 150 && cwW2 - cwW1 > 150
                        && Math.Abs(cwW2 - cwW2Expect) < 1.5;
        _window.Width -= 160;
        await Task.Delay(450);
        _window.UpdateLayout();
        lines.Add($"④c 窗口响应: 阅读区 {winW1:0}->{winW2:0} 版心 {cwW1:0}->{cwW2:0} "
                  + $"expect={cwW2Expect:0} {(resizeOk ? "OK" : "FAIL")}");

        // ⑤ 字距：与分页器同口径（自然宽 + 字距 × 字符数）量最宽行
        typo.LetterSpacing = 0.12;
        await Task.Delay(400);
        double spacingEms = Page.LetterSpacingEms;
        double spacingPx = Page.FontSize * spacingEms;
        var tf = new Typeface(Page.FontFamily, FontStyles.Normal, Page.FontWeight, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(_window).PixelsPerDip;
        double widest = 0;
        string widestLine = string.Empty;
        var pageLines = Page.PageLines ?? [];
        foreach (var line in pageLines)
        {
            double w = line.Indent
                + TextLayoutEngine.Measure(line.Text, tf, Page.FontSize, dpi, spacingPx);
            if (w > widest) { widest = w; widestLine = line.Text; }
        }
        // 容差一个字宽：折行的「避头」规则会让收尾标点随上一行多带一个字符（刻意溢出），
        // 逐字符推进的度量与整行度量也会有细微差；超出整字宽才是真的越界。
        bool spacingOk = Math.Abs(spacingEms - 0.12) < 0.005
                         && (pageLines.Count == 0 || widest <= Page.ContentWidth + Page.FontSize);
        lines.Add($"⑤ 字距: ems={spacingEms:0.00} px={spacingPx:0.00} 行数={pageLines.Count} "
                  + $"最宽行={widest:0} 版心={Page.ContentWidth:0} 溢出={widest - Page.ContentWidth:0.0} "
                  + $"\"{widestLine}\" {(spacingOk ? "OK" : "FAIL")}");

        // ⑥ 字重
        typo.IsWeight600 = true;
        await Task.Delay(150);
        var heavy = Page.FontWeight;
        typo.IsWeight400 = true;
        await Task.Delay(150);
        var normal = Page.FontWeight;
        bool weightOk = heavy == FontWeights.SemiBold && normal == FontWeights.Normal;
        lines.Add($"⑥ 字重: 半粗={heavy} 常规={normal} {(weightOk ? "OK" : "FAIL")}");

        // ⑥b 段首缩进方式：统一 2 字（默认）/ 保持原文，界面选中、提示与版心缩进同步生效
        bool defaultIndentUi = SubTypo.IndentUniform.IsChecked == true && SubTypo.IndentSource.IsChecked == false;
        VisualLine? firstUniform = Page.PageLines is { Count: > 0 } ul ? ul[0] : null;
        bool uniformApplied = Settings.IndentMode == ParagraphIndentMode.UniformTwoChars
                              && Page.ParagraphIndentMode == ParagraphIndentMode.UniformTwoChars
                              && firstUniform is { } uLine
                              && Math.Abs(uLine.Indent - Page.FontSize * 2) < 0.5;
        int uniformChanges = 0;
        EventHandler onTypesetting = (_, _) => uniformChanges++;
        Settings.TypesettingChanged += onTypesetting;
        Settings.IsIndentSource = true;
        await Task.Delay(500);
        Settings.TypesettingChanged -= onTypesetting;
        _window.UpdateLayout();
        VisualLine? firstSource = Page.PageLines is { Count: > 0 } sl ? sl[0] : null;
        bool sourceUi = SubTypo.IndentSource.IsChecked == true && SubTypo.IndentUniform.IsChecked == false;
        bool sourceApplied = Settings.IndentMode == ParagraphIndentMode.Source
                             && Page.ParagraphIndentMode == ParagraphIndentMode.Source
                             && firstSource is { } sLine
                             && Math.Abs(sLine.Indent) < 0.01
                             && uniformChanges > 0;
        bool indentHintOk = !string.IsNullOrWhiteSpace(SubTypo.IndentHint.Text);
        // 两段不越界：最右一段的右边界不能挤出分段槽
        _window.UpdateLayout();
        double indentMaxRight = 0;
        foreach (var child in SubTypo.IndentSeg.Children.OfType<FrameworkElement>())
        {
            var pt = child.TranslatePoint(new Point(child.ActualWidth, 0), SubTypo.IndentSeg);
            indentMaxRight = Math.Max(indentMaxRight, pt.X);
        }
        // 容差按 1 物理像素（1 / DpiScale）：面板加宽后 UniformGrid 分列按物理像素向上舍入会让最右段略大于槽宽
        bool indentSegOk = SubTypo.IndentSeg.Children.Count == 2
                           && indentMaxRight <= SubTypo.IndentSeg.ActualWidth + 1 / dpi + 0.01;
        lines.Add($"⑥b 段首缩进: 默认统一={defaultIndentUi} 统一生效={uniformApplied}(首行缩进={firstUniform?.Indent:0.0}) "
                  + $"切原文={sourceUi} 原文生效={sourceApplied}(首行缩进={firstSource?.Indent:0.0}) 事件={uniformChanges} "
                  + $"提示={indentHintOk} 分段={SubTypo.IndentSeg.Children.Count} 最右={indentMaxRight:0.00}/{SubTypo.IndentSeg.ActualWidth:0.00} "
                  + $"{(defaultIndentUi && uniformApplied && sourceUi && sourceApplied && indentHintOk && indentSegOk ? "OK" : "FAIL")}");

        // ⑦ 自定义模板：占位符即时填充（输入即渲染）
        running.IsHeadCustom = true;
        await Task.Delay(150);
        running.HeadCustom = "{章节}·第{本章页码}页";
        await Task.Delay(250);
        string customText = ReaderView.RunningHeadText.Text;
        bool customOk = SubTypo.HeadCustomRow.Visibility == Visibility.Visible
                        && customText.Length > 0 && !customText.Contains('{');
        lines.Add($"⑦ 自定义: row={SubTypo.HeadCustomRow.Visibility} 页眉=\"{customText}\" {(customOk ? "OK" : "FAIL")}");

        // ⑧ 恢复默认：取消不落地 → 确认后全回初始
        typo.LetterSpacing = 0.2;
        await Task.Delay(150);
        Settings.RequestResetCommand.Execute(null);
        await Task.Delay(300);
        bool overlayShown = _window.ConfirmOverlay.Visibility == Visibility.Visible;
        _shell.ConfirmCancelCommand.Execute(null);
        await Task.Delay(300);
        bool cancelKept = _window.ConfirmOverlay.Visibility == Visibility.Collapsed
                          && Math.Abs(Page.LetterSpacingEms - 0.2) < 0.005;
        Settings.RequestResetCommand.Execute(null);
        await Task.Delay(250);
        _shell.ConfirmOkCommand.Execute(null);
        await Task.Delay(600);
        m = typo.Model;
        bool resetOk = Math.Abs(Page.LetterSpacingEms) < 0.005
                       && Math.Abs(Page.ParagraphGapEms - 0.55) < 0.005
                       && m.HeadAlign == HeadAlign.Left && m.FootAlign == FootAlign.Split
                       && m.HeadDivider && m.FootDivider && m.FontWeight == 400
                       && Math.Abs(m.HeadMt - 58) < 0.01 && Math.Abs(m.HeadMb - 12) < 0.01
                       && Math.Abs(m.FootMt - 12) < 0.01
                       && Math.Abs(m.HeadLen - 100) < 0.01 && Math.Abs(m.FootLen - 100) < 0.01
                       && Math.Abs(m.HeadMl - 202) < 0.01 && Math.Abs(m.HeadMr - 202) < 0.01
                       && Math.Abs(m.BodyMt - 10) < 0.01 && Math.Abs(m.BodyMb - 10) < 0.01
                       && Math.Abs(m.BodyMl - 202) < 0.01 && Math.Abs(m.BodyMr - 202) < 0.01
                       && Math.Abs(Page.PagePadding.Left - 202) < 0.01
                       && Math.Abs(Page.PagePadding.Right - 202) < 0.01
                       && Math.Abs(Page.PagePadding.Top - 10) < 0.01
                       && Math.Abs(Page.PagePadding.Bottom - 10) < 0.01
                       && Settings.IndentMode == ParagraphIndentMode.UniformTwoChars
                       && Page.ParagraphIndentMode == ParagraphIndentMode.UniformTwoChars
                       && SubTypo.IndentUniform.IsChecked == true;
        lines.Add($"⑧ 恢复默认: 确认框={overlayShown} 取消不落地={cancelKept} 全回初始={resetOk} "
                  + $"{(overlayShown && cancelKept && resetOk ? "OK" : "FAIL")}");
        Snap(dir, "13-typo-panel.png");

        // 切回「正文」页签留一张预览截图（字号 / 行距 / 字体 / 字重 / 字距 / 段距）
        SubTypo.TypoTabText.IsChecked = true;
        await Task.Delay(300);
        _window.UpdateLayout();
        bool backTextTab = SubTypo.TypoTextPane.Visibility == Visibility.Visible
                           && SubTypo.TypoPagePane.Visibility == Visibility.Collapsed;
        lines.Add($"⑨ 正文页签: 可见={SubTypo.TypoTextPane.Visibility} 页面={SubTypo.TypoPagePane.Visibility} {(backTextTab ? "OK" : "FAIL")}");
        Snap(dir, "13b-typo-panel-text.png");
        PanelSet.ScrollToEnd();
        await Task.Delay(250);
        Snap(dir, "13c-typo-panel-paragraph.png");
        PanelSet.ScrollToTop();

        // 收尾：二级 → 一级 → 关抽屉；再兜一次默认，确保配置不被探针改写
        Settings.CloseSubPage();
        _shell.CloseDrawer();
        await Task.Delay(300);
        var rm = running.Model;
        lines.Add($"restored: head={rm.Head} foot={rm.Foot} "
                  + $"headAlign={m.HeadAlign} footAlign={m.FootAlign} weight={m.FontWeight}");

        File.WriteAllLines(Path.Combine(dir, "diag-typo.txt"), lines);
    }

    /// <summary>
    /// 进度拖动回退提示守卫（规范 v2.2 §3.5 / v2.3）。四条硬约束：
    /// ① 出现：浮层可见、文案含「回到」、水平居中且距底 76px；
    /// ② 页码：文案里的「第 N 页」是章内页码（N = 章内页序 + 1），不是全书绝对页码；
    /// ③ 点击：回到记录位置（此处即原地不动）并自行隐去；
    /// ④ 普通翻页：提示立即消失，探针不改变阅读位置。
    /// </summary>
    private async Task DumpJumpBackAsync(string dir)
    {
        var lines = new List<string>();
        var jumpBack = ReaderView.JumpBack;
        var panel = ReaderView.ReaderPanel;
        var start = Position;
        int chapter = start.Chapter, page = start.Page;

        // 制造「拖动前 ≠ 落点」的场景，再翻回原页
        await NextPageAsync();
        var movedPos = Position;
        int movedChapter = movedPos.Chapter, movedPage = movedPos.Page;
        await PrevPageAsync();
        bool backHome = Position == start;
        var home = Position;
        lines.Add($"铺垫: 翻页到 ch{movedChapter}p{movedPage} 后翻回 ch{home.Chapter}p{home.Page} "
                  + $"{(backHome ? "OK" : "FAIL")}");

        long offset = Reader.CurrentPage?.GlobalOffset ?? 0;
        Reader.ShowJumpBack(offset, chapter, page);
        await Task.Delay(400);
        string text = jumpBack.Content as string ?? string.Empty;
        Point jb = jumpBack.TranslatePoint(new Point(0, 0), panel);
        double center = jb.X + jumpBack.ActualWidth / 2;
        double bottomGap = panel.ActualHeight - (jb.Y + jumpBack.ActualHeight);
        bool shown = jumpBack.Visibility == Visibility.Visible && jumpBack.Opacity > 0.9
                     && text.Contains("回到");
        bool geometry = Math.Abs(center - panel.ActualWidth / 2) < 1.5
                        && Math.Abs(bottomGap - 76) < 1.5;
        lines.Add($"① 出现: {jumpBack.Visibility} opacity={jumpBack.Opacity:0.00} text=\"{text}\" "
                  + $"{(shown ? "OK" : "FAIL")}");

        // 页码口径（规范 v2.3）：取章内第几页（= 底栏 x / y 的 x），不是全书绝对页码
        int localPage = page + 1;
        int absPage = AbsolutePageOf(chapter, page);
        bool pageOk = text.Contains($"第 {localPage} 页", StringComparison.Ordinal)
                      && (absPage == localPage || !text.Contains($"第 {absPage} 页", StringComparison.Ordinal));
        lines.Add($"   页码: 章内=第 {localPage} 页 全书绝对={absPage} {(pageOk ? "OK" : "FAIL")}");
        lines.Add($"   几何: 中线={center:0.0}/{panel.ActualWidth / 2:0.0} 距底={bottomGap:0} (expect 76) "
                  + $"{(geometry ? "OK" : "FAIL")}");

        // ② 点击回退（此处记录位置就是当前页，等价于原地不动）
        await Reader.JumpBackCommand.ExecuteAsync(null);
        await Task.Delay(700);
        var afterClick = Position;
        bool clickOk = afterClick == start && jumpBack.Visibility == Visibility.Collapsed;
        lines.Add($"② 点击: ch{afterClick.Chapter}p{afterClick.Page} (expect ch{chapter}p{page}) "
                  + $"隐藏={jumpBack.Visibility} {(clickOk ? "OK" : "FAIL")}");

        // ③ 普通翻页后立即消失（先翻一页再翻回，避免从首页跨章）
        Reader.ShowJumpBack(offset, movedChapter, movedPage);
        await Task.Delay(350);
        bool wasShown = jumpBack.Visibility == Visibility.Visible;
        await NextPageAsync();
        await Task.Delay(450);
        bool hidden = jumpBack.Visibility == Visibility.Collapsed;
        await PrevPageAsync();
        await Task.Delay(300);
        var end = Position;
        bool positionOk = end == start;
        lines.Add($"③ 翻页隐藏: 出现={wasShown} 翻页后={jumpBack.Visibility} {(wasShown && hidden ? "OK" : "FAIL")}  "
                  + $"位置未漂移={(positionOk ? "OK" : "FAIL")} (ch{end.Chapter}p{end.Page})");

        File.WriteAllLines(Path.Combine(dir, "diag-jumpback.txt"), lines);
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
    /// <summary>
    /// 替换净化（原正文净化）走查（CHG-20261223-01 / 规范 §3.15 / §3.16）：
    /// ① 未确认：打开测试书不净化、提示 7 条替换净化规则待确认、入口带「待确认」药丸、目录规则入口存在；
    /// ② 二级面板：全局规则 | 本书规则页签、确认卡（全局）、本书页签有书空态、暂不启用 / 重新选择、总开关警告；
    /// ③ 启用所选：统计、全局规则列表（7 条内置 meta）；本书页签候选水印启用 / 忽略（本书规则）；
    /// ④ 规则编辑：内置规则预览 / 无效正则 / 超时 / 恢复默认 / 放弃修改；本书新建 / 保存 / 删除；恢复内置默认；
    /// ⑤ 总开关关闭：正文还原、规则保留、位置保持；夜间主题截图；重开后确认状态与本书规则保留。
    /// </summary>
    private async Task DumpCleanupAsync(string dir)
    {
        var lines = new List<string>();
        var cleanup = Settings.Replacement;
        var panel = SubReplace;
        var sp = Drawer.PanelSetHost;
        void Add(string label, bool ok, string detail) => lines.Add($"{label}: {detail} {(ok ? "OK" : "FAIL")}");

        var book = Shelf.Books.FirstOrDefault(b => b.Title == ProbeTestData.CleanupBookTitle)?.Book;
        if (book is null)
        {
            lines.Add($"① 打开测试书: 未在书架找到净化测试书 FAIL");
            File.WriteAllLines(Path.Combine(dir, "diag-cleanup.txt"), lines);
            return;
        }
        bool opened = await _shell.OpenBookAsync(book.FilePath);
        await Task.Delay(900);
        _window.UpdateLayout();
        string openToast = _shell.ToastMessage;
        bool pendingState = cleanup.IsPendingConfirmation && cleanup.ShowConfirmCard
                            && cleanup.OpenToastSuffix == " · 7 条替换净化规则待确认";
        bool pendingToastOk = openToast.Contains("7 条替换净化规则待确认", StringComparison.Ordinal);
        var firstPage = Reader.CurrentPage;
        var rawLines = Page.PageLines ?? [];
        bool rawUntouched = firstPage is not null
                            && firstPage.Slice.Text.Contains(ProbeTestData.CleanupWatermarkLine, StringComparison.Ordinal)
                            && rawLines.All(l => l.Kind is not (VisualLineKind.NoteBar or VisualLineKind.NoteHeader or VisualLineKind.NoteBody))
                            && !cleanup.Engine.HasBodyRules
                            && Reader.CurrentPage!.ChapterTitle.Contains("（求月票）", StringComparison.Ordinal);
        Add("① 打开测试书", opened && pendingState && pendingToastOk,
            $"opened={opened} 章节={Reader.Chapters.Count} 待确认={cleanup.IsPendingConfirmation} 后缀=\"{cleanup.OpenToastSuffix}\" toast=\"{openToast}\"");
        Add("① 未确认不净化", rawUntouched,
            $"水印在正文={firstPage?.Slice.Text.Contains(ProbeTestData.CleanupWatermarkLine)} 章名=\"{Reader.CurrentPage?.ChapterTitle}\"");

        // ---- ② 设置入口：目录规则 + 替换净化（副标题 + 待确认药丸） ----
        _shell.OpenDrawer(DrawerTab.Settings);
        await Task.Delay(500);
        _window.UpdateLayout();
        var home = sp.SetHome;
        var homeTexts = Descendants<TextBlock>(home.SetLinkReplace).Select(t => t.Text).ToList();
        var tocTexts = Descendants<TextBlock>(home.SetLinkToc).Select(t => t.Text).ToList();
        var pill = Descendants<TextBlock>(home.SetLinkReplace).FirstOrDefault(t => t.Text == "待确认");
        bool entryOk = home.SetLinkReplace.IsVisible && homeTexts.Contains("替换净化")
                       && homeTexts.Contains("水印 · 广告 · 作者话 · 标题后缀")
                       && pill is { IsVisible: true }
                       && home.SetLinkToc.IsVisible && tocTexts.Contains("目录规则")
                       && home.SetLinkReplace.ActualHeight >= 44;
        Add("② 设置入口", entryOk,
            $"替换净化=[{string.Join("|", homeTexts)}] 药丸={pill?.IsVisible} 目录规则=[{string.Join("|", tocTexts)}] 高={home.SetLinkReplace.ActualHeight:0}");
        Snap(dir, "17-replace-home-pending.png");

        // ---- ③ 二级面板 + 页签 ----
        Settings.OpenReplacementCommand.Execute(null);
        await Task.Delay(450);
        _window.UpdateLayout();
        double replaceTabWidthWithBar = panel.ReplaceTabHost.ActualWidth;
        bool replaceBarWhenLong = PanelSet.ComputedVerticalScrollBarVisibility == Visibility.Visible;
        bool navOk = sp.SetHome.Visibility == Visibility.Collapsed
                     && sp.SubReplace.Visibility == Visibility.Visible
                     && sp.SubToc.Visibility == Visibility.Collapsed
                     && sp.SubTypo.Visibility == Visibility.Collapsed
                     && sp.SubVoice.Visibility == Visibility.Collapsed
                     && sp.SubTap.Visibility == Visibility.Collapsed;
        var confirmItems = cleanup.ConfirmItems;
        bool confirmUi = cleanup.IsGlobalTab && panel.ReplaceTabGlobal.IsChecked == true
                         && panel.ConfirmCard.Visibility == Visibility.Visible
                         && panel.ConfirmList.Items.Count == 7
                         && confirmItems.Count == 7 && confirmItems.All(i => i.IsChecked)
                         && panel.EnableSelectedButton.Content as string == "启用所选（7 条）"
                         && panel.EnableSelectedButton.IsEnabled
                         && panel.MasterSwitch.IsChecked == false
                         && panel.StatsCard.Visibility == Visibility.Collapsed
                         && panel.CandidatesCard.Visibility == Visibility.Collapsed
                         && panel.GlobalRuleList.Items.Count == 7
                         && cleanup.GlobalRules.All(r => !r.IsEnabled)
                         && cleanup.EnabledCountText == "已启用 0 / 7";
        bool confirmNames = confirmItems.Any(i => i.Name == "站点水印 / 广告整行")
                            && confirmItems.Any(i => i.Name == "作者话折叠")
                            && confirmItems.Any(i => i.Name == "标题求票与更新后缀");
        Add("③ 二级面板导航", navOk, $"首页={sp.SetHome.Visibility} 替换净化={sp.SubReplace.Visibility} 目录规则={sp.SubToc.Visibility} 排版={sp.SubTypo.Visibility}");
        Add("③ 待确认卡与全局页签", confirmUi && confirmNames,
            $"卡={panel.ConfirmCard.Visibility} 项={panel.ConfirmList.Items.Count} 规则行={panel.GlobalRuleList.Items.Count} 计数={cleanup.EnabledCountText}");
        await WaitToastGoneAsync();
        Snap(dir, "17b-replace-confirm.png");

        // 本书规则页签（已打开书：空列表 + 可新建）
        cleanup.IsBookTab = true;
        await Task.Delay(300);
        _window.UpdateLayout();
        bool bookTabOk = cleanup.IsBookTab && !cleanup.IsGlobalTab && panel.ReplaceTabBook.IsChecked == true
                         && panel.BookTabHint.Visibility == Visibility.Collapsed
                         && cleanup.BookRules.Count == 0 && panel.BookRuleList.IsVisible
                         && cleanup.BookScopeHintText.Contains(ProbeTestData.CleanupBookTitle, StringComparison.Ordinal)
                         && cleanup.EnabledCountText == "已启用 0 / 0"
                         && !panel.CandidatesCard.IsVisible;
        Add("③ 本书规则页签", bookTabOk,
            $"页签={cleanup.IsBookTab} 本书规则={cleanup.BookRules.Count} 提示=\"{cleanup.BookScopeHintText}\" 计数={cleanup.EnabledCountText}");
        double replaceTabWidthNoBar = panel.ReplaceTabHost.ActualWidth;
        bool replaceBarWhenShort = PanelSet.ComputedVerticalScrollBarVisibility == Visibility.Visible;
        bool replaceTabWidthStable = replaceBarWhenLong && !replaceBarWhenShort
                                     && Math.Abs(replaceTabWidthWithBar - replaceTabWidthNoBar) < 0.5
                                     && Math.Abs(replaceTabWidthWithBar - (PanelSet.ActualWidth - 12)) < 1;
        Add("③ 页签宽度不随滚动条变化", replaceTabWidthStable,
            $"滚动条 全局={replaceBarWhenLong} 本书={replaceBarWhenShort} 页签宽 全局={replaceTabWidthWithBar:0.#} 本书={replaceTabWidthNoBar:0.#} 滚动区宽={PanelSet.ActualWidth:0.#}");
        cleanup.IsGlobalTab = true;
        await Task.Delay(300);
        _window.UpdateLayout();

        // 勾选联动
        confirmItems[6].IsChecked = false;
        await Task.Delay(60);
        string text6 = panel.EnableSelectedButton.Content as string ?? string.Empty;
        foreach (var item in confirmItems) item.IsChecked = false;
        await Task.Delay(60);
        string text0 = panel.EnableSelectedButton.Content as string ?? string.Empty;
        bool disabled0 = !panel.EnableSelectedButton.IsEnabled;
        foreach (var item in confirmItems) item.IsChecked = true;
        await Task.Delay(60);
        string text7 = panel.EnableSelectedButton.Content as string ?? string.Empty;
        Add("③ 勾选联动", text6 == "启用所选（6 条）" && text0 == "启用所选（0 条）" && disabled0 && text7 == "启用所选（7 条）",
            $"一项未选=\"{text6}\" 全未选=\"{text0}\" 禁用={disabled0} 全选=\"{text7}\"");

        // 暂不启用 → 弱提示只收确认卡，规则列表仍可见 → 总开关开但无启用规则警告
        cleanup.SkipConfirmationCommand.Execute(null);
        bool skipped = await WaitUntilAsync(() => cleanup.IsConfirmationSkipped && !cleanup.IsPendingConfirmation, 3000);
        await Task.Delay(450);
        _window.UpdateLayout();
        bool skipUi = skipped && cleanup.ShowSkippedHint
                      && panel.SkippedHint.Visibility == Visibility.Visible
                      && panel.ConfirmCard.Visibility == Visibility.Collapsed
                      && panel.GlobalRuleList.IsVisible
                      && cleanup.GlobalRules.Count == 7 && cleanup.GlobalRules.All(r => !r.IsEnabled)
                      && panel.StatsCard.Visibility == Visibility.Collapsed
                      && _shell.ToastMessage == "内置规则已暂不启用";
        Add("④ 暂不启用", skipUi,
            $"弱提示={panel.SkippedHint.Visibility} 确认卡={panel.ConfirmCard.Visibility} 规则列表={panel.GlobalRuleList.IsVisible} 计数={cleanup.EnabledCountText} toast=\"{_shell.ToastMessage}\"");
        await WaitToastGoneAsync();
        Snap(dir, "17c-replace-skipped.png");

        cleanup.ReopenConfirmationCommand.Execute(null);
        bool reopened = await WaitUntilAsync(() => cleanup.IsPendingConfirmation && cleanup.ShowConfirmCard, 3000);
        await Task.Delay(400);
        _window.UpdateLayout();
        bool reopenUi = reopened && panel.ConfirmCard.Visibility == Visibility.Visible
                        && panel.SkippedHint.Visibility == Visibility.Collapsed
                        && cleanup.ConfirmItems.All(i => i.IsChecked);
        Add("④ 重新选择", reopenUi, $"重新展开={reopened} 确认卡={panel.ConfirmCard.Visibility} 全选={cleanup.ConfirmItems.All(i => i.IsChecked)}");

        await cleanup.SetMasterAsync(true);
        await Task.Delay(250);
        _window.UpdateLayout();
        var warnText = Descendants<TextBlock>(panel).FirstOrDefault(t => t.Text == "还没有启用的规则，净化不会生效");
        bool warnUi = cleanup.IsMasterEnabled && cleanup.ShowMasterWarning
                      && warnText is { IsVisible: true }
                      && panel.StatsCard.Visibility == Visibility.Collapsed
                      && cleanup.GlobalRules.All(r => !r.IsEnabled) && !cleanup.ShowStatsCard;
        Add("④ 总开关警告", warnUi, $"警告={warnText?.IsVisible} 统计卡={panel.StatsCard.Visibility} 计数={cleanup.EnabledCountText}");
        await WaitToastGoneAsync();
        Snap(dir, "17d-replace-warning.png");
        await cleanup.SetMasterAsync(false);
        await Task.Delay(250);

        // ---- ⑤ 确认启用：跳到第 3 章再确认，验证重排后保持原文偏移 ----
        await Reader.GoToChapterCommand.ExecuteAsync(Reader.Chapters[2]);
        await Task.Delay(800);
        _window.UpdateLayout();
        long anchor = Reader.CurrentPage!.GlobalOffset;
        int anchorChapter = Reader.CurrentPage.ChapterIndex;
        bool beforeConfirm = Reader.CurrentPage.ChapterTitle.Contains("（求月票）", StringComparison.Ordinal)
                             && Reader.CurrentPage.Slice.Text.Contains(ProbeTestData.CleanupWatermarkLine, StringComparison.Ordinal);
        await cleanup.EnableSelectedAsync();
        if (cleanup.PendingScan is { } scan0) await scan0;
        bool reloaded = await WaitUntilAsync(() => Reader.CurrentPage is { } p
            && !p.Slice.Text.Contains(ProbeTestData.CleanupWatermarkLine, StringComparison.Ordinal), 5000);
        bool toastEnabled = _shell.ToastMessage == "已启用 7 条净化规则";
        await Task.Delay(400);
        _window.UpdateLayout();
        var afterPage = Reader.CurrentPage!;
        bool anchorOk = reloaded && afterPage.GlobalOffset == anchor && afterPage.ChapterIndex == anchorChapter;
        bool titleOk = afterPage.ChapterTitle == "第三章 旧信" && Reader.HeaderText == "第三章 旧信"
                       && Reader.Chapters[2].Title == "第三章 旧信"
                       && Reader.Chapters.All(c => !c.Title.Contains("求月票", StringComparison.Ordinal));
        Add("⑤ 启用所选", beforeConfirm && reloaded && toastEnabled && cleanup.IsMasterEnabled
            && !cleanup.IsPendingConfirmation && panel.ConfirmCard.Visibility == Visibility.Collapsed,
            $"确认前原始={beforeConfirm} 重排={reloaded} toast=\"{_shell.ToastMessage}\" 总开关={cleanup.IsMasterEnabled}");
        Add("⑤ 重排锚定与标题清洗", anchorOk && titleOk,
            $"原文偏移 {anchor}->{afterPage.GlobalOffset} 章 {anchorChapter}->{afterPage.ChapterIndex} 章名=\"{afterPage.ChapterTitle}\" 页眉=\"{Reader.HeaderText}\"");

        // 管理态：统计、全局规则列表（7 条内置 meta）
        await WaitToastGoneAsync();
        PanelSet.ScrollToTop();
        await Task.Delay(250);
        _window.UpdateLayout();
        bool managedBar = PanelSet.ComputedVerticalScrollBarVisibility == Visibility.Visible;
        double managedTabWidth = panel.ReplaceTabHost.ActualWidth;
        Add("⑥ 管理态页签宽度稳定", managedBar && Math.Abs(managedTabWidth - replaceTabWidthWithBar) < 0.5,
            $"滚动条={managedBar} 页签宽={managedTabWidth:0.#} 期望={replaceTabWidthWithBar:0.#}");
        string summary = cleanup.SummaryLineText;
        bool statsUi = panel.StatsCard.Visibility == Visibility.Visible
                       && cleanup.ShowStatsGrid
                       && cleanup.DeletedLinesText == "16" && cleanup.InlineHitsText == "16"
                       && cleanup.DuplicateParagraphsText == "8" && cleanup.AuthorNotesText == "8"
                       && summary == "标题清洗 8 处 · 候选水印 2 条"
                       && cleanup.BookTitle == ProbeTestData.CleanupBookTitle;
        Add("⑥ 本书统计", statsUi,
            $"四项={cleanup.DeletedLinesText}/{cleanup.InlineHitsText}/{cleanup.DuplicateParagraphsText}/{cleanup.AuthorNotesText} 汇总=\"{summary}\" 候选卡(全局页签)={panel.CandidatesCard.Visibility}");

        var metas = cleanup.GlobalRules.ToDictionary(r => r.Rule.Id, r => r.Meta);
        string[] expectIds = [.. BuiltinReplacementRules.OrderedIds];
        bool orderOk = cleanup.GlobalRules.Count == 7 && cleanup.GlobalRules.Select(r => r.Rule.Id).SequenceEqual(expectIds);
        bool tagsOk = cleanup.GlobalRules.All(r => r.ShowBuiltinTag && !r.ShowBookTag && !r.ShowCustomTag && r.IsEnabled);
        bool metaOk = metas[BuiltinReplacementRules.WatermarkId] == "正文 · 整行 · 已命中 8 处"
                      && metas[BuiltinReplacementRules.NavigationId] == "正文 · 整行 · 已命中 8 处"
                      && metas[BuiltinReplacementRules.InlineDomainId] == "正文 · 行内 · 已命中 8 处"
                      && metas[BuiltinReplacementRules.PageBreakId] == "正文 · 行内 · 已命中 8 处"
                      && metas[BuiltinReplacementRules.DuplicateId] == "正文 · 整段 · 已命中 8 处"
                      && metas[BuiltinReplacementRules.AuthorNoteId] == "正文 · 整段 · 已折叠 8 处"
                      && metas[BuiltinReplacementRules.TitleSuffixId] == "标题 · 后缀 · 已命中 8 处";
        bool countOk = cleanup.EnabledCountText == "已启用 7 / 7" && panel.GlobalRuleList.Items.Count == 7;
        Add("⑥ 全局规则列表", orderOk && tagsOk && metaOk && countOk,
            $"顺序={orderOk} 标签={tagsOk} 计数={cleanup.EnabledCountText} 行数={panel.GlobalRuleList.Items.Count}");
        Snap(dir, "18-replace-managed.png");
        PanelSet.ScrollToEnd();
        await Task.Delay(300);
        _window.UpdateLayout();
        lines.Add($"⑥ 规则列表底部: 恢复默认按钮可见={panel.ResetBuiltinsButton.IsVisible}");
        Snap(dir, "18b-replace-rules.png");
        PanelSet.ScrollToTop();
        await Task.Delay(200);

        // ---- ⑦ 内置规则编辑：预览 / 恢复默认 / 无效正则 / 超时 / 放弃修改 ----
        var editor = cleanup.Editor;
        var watermarkDefault = BuiltinReplacementRules.CreateDefault(BuiltinReplacementRules.WatermarkId);
        cleanup.EditRuleCommand.Execute(cleanup.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.WatermarkId));
        await Task.Delay(350);
        _window.UpdateLayout();
        bool builtinEditorUi = cleanup.IsOpenEditor && editor.IsOpen
                               && !panel.ConfirmCard.IsVisible
                               && panel.RuleNameBox.Text == watermarkDefault.Name
                               && panel.RulePatternBox.Text == watermarkDefault.Pattern
                               && panel.TargetBody.IsChecked == true && !panel.TargetBody.IsEnabled
                               && panel.ScopeGlobal.IsChecked == true && !panel.ScopeGlobal.IsEnabled
                               && panel.EditorSaveButton.Content as string == "保存规则" && panel.EditorSaveButton.IsEnabled
                               && panel.RestoreRuleButton.IsVisible && !panel.EditorDeleteButton.IsVisible
                               && panel.EditorTestStatus.Text == ReplacementRuleEditorViewModel.EmptyExampleHint;
        Add("⑦ 内置规则编辑", builtinEditorUi,
            $"名称=\"{panel.RuleNameBox.Text}\" 作用=正文({panel.TargetBody.IsEnabled}) 范围=全部({panel.ScopeGlobal.IsEnabled}) 保存=\"{panel.EditorSaveButton.Content}\"");
        editor.Example = "天才一秒记住本站地址：www.biquge.cc\n这是一行普通正文。";
        await WaitUntilAsync(() => editor.TestStatusText == "匹配 1 处", 2000);
        await Task.Delay(120);
        _window.UpdateLayout();
        bool previewOk = editor.ShowPreview && editor.TestState == RuleTestState.Ok
                         && editor.Preview.Contains("这是一行普通正文", StringComparison.Ordinal)
                         && !editor.Preview.Contains("biquge", StringComparison.Ordinal)
                         && panel.EditorTestStatus.Text == "匹配 1 处";
        Add("⑦ 测试区预览", previewOk, $"状态=\"{panel.EditorTestStatus.Text}\"({editor.TestState}) 预览=\"{editor.Preview.Replace("\n", "\\n")}\"");
        Snap(dir, "19-replace-editor-builtin.png");

        editor.Name = "改过的水印规则";
        await Task.Delay(80);
        bool dirtyBefore = editor.HasUnsavedChanges;
        editor.RestoreBuiltinDefault();
        await Task.Delay(120);
        _window.UpdateLayout();
        bool restoreRuleOk = dirtyBefore && editor.Name == watermarkDefault.Name
                             && editor.Pattern == watermarkDefault.Pattern && !editor.HasUnsavedChanges;
        Add("⑦ 恢复此规则默认值", restoreRuleOk, $"改动标记={dirtyBefore} 恢复后=\"{editor.Name}\" 脏={editor.HasUnsavedChanges}");

        editor.Pattern = "([a-z";
        await WaitUntilAsync(() => editor.TestStatusText.StartsWith("正则表达式无效", StringComparison.Ordinal), 2000);
        await Task.Delay(150);
        _window.UpdateLayout();
        bool invalidOk = editor.TestState == RuleTestState.Error && !editor.ShowPreview && !editor.CanSave
                         && !panel.EditorSaveButton.IsEnabled;
        Add("⑦ 无效正则", invalidOk, $"状态=\"{panel.EditorTestStatus.Text}\" 可保存={editor.CanSave}");

        editor.Pattern = "^(a+)+$";
        editor.Example = new string('a', 40) + "b";
        bool timedOut = await WaitUntilAsync(() => editor.TestStatusText == "匹配超时，请简化规则", 6000);
        await Task.Delay(150);
        _window.UpdateLayout();
        Add("⑦ 匹配超时", timedOut && editor.TestState == RuleTestState.Error && !editor.ShowPreview && !editor.CanSave,
            $"状态=\"{panel.EditorTestStatus.Text}\" 可保存={editor.CanSave}");
        Snap(dir, "19b-replace-editor-timeout.png");

        editor.Name = "临时改名";
        await Task.Delay(80);
        bool backHandled = cleanup.HandleEditorBack();
        await Task.Delay(400);
        _window.UpdateLayout();
        bool unsavedConfirm = backHandled && _window.ConfirmOverlay.Visibility == Visibility.Visible
                             && _window.ConfirmTitle.Text == "放弃未保存的修改？";
        _shell.ConfirmOkCommand.Execute(null);
        bool closedWithoutSave = await WaitUntilAsync(() => !editor.IsOpen && cleanup.IsListOpen, 2000);
        await Task.Delay(250);
        _window.UpdateLayout();
        bool discardOk = unsavedConfirm && closedWithoutSave
                         && cleanup.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.WatermarkId).Name == watermarkDefault.Name;
        Add("⑦ 放弃未保存修改", discardOk, $"确认框={unsavedConfirm} 回列表={closedWithoutSave}");

        // ---- ⑧ 本书规则页签：候选水印启用 / 忽略；本书新建 / 删除自建规则 ----
        cleanup.IsBookTab = true;
        await Task.Delay(300);
        _window.UpdateLayout();
        var candA = cleanup.Candidates.FirstOrDefault(c => c.Text == ProbeTestData.CleanupCandidateStart);
        var candB = cleanup.Candidates.FirstOrDefault(c => c.Text == ProbeTestData.CleanupCandidateEnd);
        bool candidateUi = panel.CandidatesCard.Visibility == Visibility.Visible
                           && cleanup.Candidates.Count == 2 && cleanup.CandidateCountText == "2 条"
                           && candA is { Meta: "出现于 8 / 8 章" } && candB is { Meta: "出现于 8 / 8 章" };
        Add("⑧ 候选水印（本书页签）", candidateUi, $"卡={panel.CandidatesCard.Visibility} 数量={cleanup.Candidates.Count}");
        Snap(dir, "18c-replace-book-tab.png");
        if (candA is not null && candB is not null)
        {
            await cleanup.EnableCandidateAsync(candA);
            await Task.Delay(350);
            _window.UpdateLayout();
            var learnedRow = cleanup.BookRules.LastOrDefault();
            bool learnedOk = cleanup.Candidates.Count == 1 && cleanup.BookRules.Count == 1
                             && learnedRow is { ShowBookTag: true, ShowBuiltinTag: false, ShowCustomTag: false }
                             && learnedRow.Name == "本书水印 · " + ProbeTestData.CleanupCandidateStart
                             && learnedRow.Rule.Kind == ReplacementRuleKind.Learned
                             && learnedRow.Meta == "正文 · 整行 · 已命中 8 处"
                             && cleanup.DeletedLinesText == "24" && cleanup.EnabledCountText == "已启用 1 / 1"
                             && cleanup.SummaryLineText == "标题清洗 8 处 · 候选水印 1 条"
                             && _shell.ToastMessage == "已启用本书水印规则";
            Add("⑧ 启用候选水印（本书规则）", learnedOk,
                $"规则=\"{learnedRow?.Name}\" 标签 仅本书={learnedRow?.ShowBookTag} meta=\"{learnedRow?.Meta}\" 计数={cleanup.EnabledCountText} 汇总=\"{cleanup.SummaryLineText}\"");
            candB = cleanup.Candidates.FirstOrDefault(c => c.Text == ProbeTestData.CleanupCandidateEnd) ?? candB;
            await cleanup.IgnoreCandidateAsync(candB);
            await Task.Delay(300);
            _window.UpdateLayout();
            bool ignoreOk = cleanup.Candidates.Count == 0 && !cleanup.ShowCandidatesCard
                            && cleanup.BookProfile.Ignored.Contains(ReplacementBookScanner.CandidateKey(ProbeTestData.CleanupCandidateEnd))
                            && cleanup.SummaryLineText == "标题清洗 8 处";
            Add("⑧ 忽略候选水印", ignoreOk, $"候选={cleanup.Candidates.Count} 卡={panel.CandidatesCard.Visibility} 汇总=\"{cleanup.SummaryLineText}\"");
        }

        // 本书页签新建自建规则 → 保存 → 删除
        cleanup.NewRuleCommand.Execute(null);
        await Task.Delay(300);
        _window.UpdateLayout();
        PanelSet.ScrollToTop();
        await Task.Delay(200);
        _window.UpdateLayout();
        bool newEditorUi = editor.IsOpen && editor.EditorTitle == "新建规则" && editor.SaveButtonText == "创建规则"
                           && !editor.CanSave && editor.IsScopeBook && !editor.IsScopeGlobal
                           && panel.ScopeBook.IsEnabled && !panel.EditorDeleteButton.IsVisible && !panel.RestoreRuleButton.IsVisible;
        Add("⑧ 本书新建规则空态", newEditorUi,
            $"标题=\"{editor.EditorTitle}\" 默认仅当前书={editor.IsScopeBook} 范围可选={panel.ScopeBook.IsEnabled}");
        editor.Name = "屏蔽求收藏";
        editor.Pattern = "[（(]求收藏[）)]";
        await Task.Delay(80);
        editor.Example = "少年抬头（求收藏），继续赶路。";
        await WaitUntilAsync(() => editor.TestStatusText == "匹配 1 处", 2000);
        await Task.Delay(100);
        bool newPreviewOk = editor.CanSave && editor.ShowPreview && editor.Preview == "少年抬头，继续赶路。";
        bool saved = await editor.SaveAsync();
        if (cleanup.PendingScan is { } scan1) await scan1;
        await Task.Delay(300);
        _window.UpdateLayout();
        var customRow = cleanup.BookRules.LastOrDefault();
        bool customSaved = saved && newPreviewOk && !editor.IsOpen && cleanup.BookRules.Count == 2
                           && customRow is { ShowCustomTag: true, ShowBookTag: true, ShowBuiltinTag: false, IsEnabled: true }
                           && customRow.Name == "屏蔽求收藏"
                           && customRow.Meta == "正文 · 行内 · 未命中"
                           && cleanup.EnabledCountText == "已启用 2 / 2"
                           && _shell.ToastMessage == "规则已保存";
        Add("⑧ 新建并保存本书规则", customSaved,
            $"保存={saved} 预览=\"{editor.Preview}\" 本书规则={cleanup.BookRules.Count} 末行=\"{customRow?.Name}\" meta=\"{customRow?.Meta}\" 计数={cleanup.EnabledCountText}");
        cleanup.EditRuleCommand.Execute(customRow);
        await Task.Delay(350);
        _window.UpdateLayout();
        editor.RequestDelete();
        await Task.Delay(300);
        _window.UpdateLayout();
        bool deleteConfirm = _window.ConfirmOverlay.Visibility == Visibility.Visible
                             && _window.ConfirmTitle.Text == "删除规则？"
                             && _window.ConfirmBody.Text == "「屏蔽求收藏」将从当前书籍移除。";
        _shell.ConfirmOkCommand.Execute(null);
        bool deleted = await WaitUntilAsync(() => cleanup.BookRules.Count == 1, 3000);
        if (cleanup.PendingScan is { } scan2) await scan2;
        await Task.Delay(300);
        bool deleteOk = deleteConfirm && deleted && !editor.IsOpen && _shell.ToastMessage == "规则已删除";
        Add("⑧ 删除本书自建规则", deleteOk, $"确认框={deleteConfirm} 已删除={deleted} 剩余={cleanup.BookRules.Count}");

        // 全局页签：恢复内置默认（取消 → 确认）
        cleanup.IsGlobalTab = true;
        await Task.Delay(300);
        _window.UpdateLayout();
        cleanup.RequestResetBuiltins();
        await Task.Delay(350);
        _window.UpdateLayout();
        bool resetConfirm = _window.ConfirmOverlay.Visibility == Visibility.Visible && _window.ConfirmTitle.Text == "恢复内置规则默认？";
        _shell.ConfirmCancelCommand.Execute(null);
        await Task.Delay(350);
        cleanup.RequestResetBuiltins();
        await Task.Delay(300);
        _shell.ConfirmOkCommand.Execute(null);
        bool resetDone = await WaitUntilAsync(() => _shell.ToastMessage == "内置规则已恢复默认"
            && cleanup.GlobalRules.Count == 7 && cleanup.GlobalRules.All(r => r.IsEnabled), 4000);
        if (cleanup.PendingScan is { } scan3) await scan3;
        await Task.Delay(300);
        _window.UpdateLayout();
        Add("⑧ 恢复内置规则默认", resetConfirm && resetDone && cleanup.IsMasterEnabled && cleanup.EnabledCountText == "已启用 7 / 7",
            $"确认框={resetConfirm} 重置={resetDone} toast=\"{_shell.ToastMessage}\" 计数={cleanup.EnabledCountText}");

        // ---- ⑨ 总开关关闭：正文还原、规则保留、位置保持、搜索清空 ----
        long anchor2 = Reader.CurrentPage!.GlobalOffset;
        int anchorChapter2 = Reader.CurrentPage.ChapterIndex;
        cleanup.ToggleMasterCommand.Execute(null);
        bool masterOff = await WaitUntilAsync(() => !cleanup.IsMasterEnabled && !cleanup.ShowStatsCard, 3000);
        bool offReload = await WaitUntilAsync(() => Reader.CurrentPage is { } p
            && p.Slice.Text.Contains(ProbeTestData.CleanupWatermarkLine, StringComparison.Ordinal)
            && p.ChapterTitle.Contains("（求月票）", StringComparison.Ordinal), 5000);
        await Task.Delay(400);
        _window.UpdateLayout();
        var waterMeta = cleanup.GlobalRules.First(r => r.Rule.Id == BuiltinReplacementRules.WatermarkId).Meta;
        bool offUi = masterOff && offReload
                     && panel.MasterSwitch.IsChecked == false
                     && panel.StatsCard.Visibility == Visibility.Collapsed
                     && cleanup.GlobalRules.Count == 7 && cleanup.EnabledCountText == "已启用 7 / 7"
                     && !cleanup.ShowMasterWarning
                     && cleanup.DeletedLinesText == "24" && cleanup.InlineHitsText == "16"
                     && waterMeta == "正文 · 整行 · 已命中 8 处"
                     && Reader.CurrentPage!.GlobalOffset == anchor2
                     && Reader.CurrentPage.ChapterIndex == anchorChapter2;
        Add("⑨ 关闭总开关", offUi,
            $"总开关={panel.MasterSwitch.IsChecked} 统计卡={panel.StatsCard.Visibility} 规则保留={cleanup.EnabledCountText} 统计保留={cleanup.DeletedLinesText}/{cleanup.InlineHitsText} 偏移 {anchor2}->{Reader.CurrentPage?.GlobalOffset}");
        Snap(dir, "18d-replace-master-off.png");
        await cleanup.SetMasterAsync(true);
        if (cleanup.PendingScan is { } scan4) await scan4;
        await Task.Delay(350);

        // ---- ⑩ 阅读页：章节净化结果、折叠条外观与热区、展开 / 收起 ----
        _shell.CloseDrawer();
        await Task.Delay(450);
        await Reader.GoToChapterCommand.ExecuteAsync(Reader.Chapters[0]);
        await Task.Delay(800);
        _window.UpdateLayout();

        string raw0 = await Reader.Session.Book!.LoadChapterTextAsync(0);
        var cleaned0 = cleanup.CleanChapter(raw0);
        int dupCount = cleaned0.Text.Split(ProbeTestData.CleanupDuplicatePara).Length - 1;
        bool chapterOk = cleaned0.Text.Contains(ProbeTestData.CleanupInlineClean, StringComparison.Ordinal)
                         && cleaned0.Text.Contains(ProbeTestData.CleanupPageBreakClean, StringComparison.Ordinal)
                         && !cleaned0.Text.Contains(ProbeTestData.CleanupWatermarkLine, StringComparison.Ordinal)
                         && !cleaned0.Text.Contains(ProbeTestData.CleanupNavLine, StringComparison.Ordinal)
                         && !cleaned0.Text.Contains("biquge", StringComparison.Ordinal)
                         && !cleaned0.Text.Contains("本章未完", StringComparison.Ordinal)
                         && !cleaned0.Text.Contains(ProbeTestData.CleanupCandidateStart, StringComparison.Ordinal)
                         && dupCount == 1 && cleaned0.Notes.Count == 1 && cleaned0.Notes[0].CharCount == ProbeTestData.CleanupNoteChars
                         && cleaned0.Text.Contains(ProbeTestData.CleanupNotePs, StringComparison.Ordinal)
                         && cleaned0.Text.Contains(ProbeTestData.CleanupNoteAuthor, StringComparison.Ordinal);
        Add("⑩ 章节净化结果", chapterOk,
            $"行内接回={cleaned0.Text.Contains(ProbeTestData.CleanupInlineClean)} 翻页残句清={cleaned0.Text.Contains(ProbeTestData.CleanupPageBreakClean)} "
            + $"水印/导航/域名/候选行已删={!cleaned0.Text.Contains("biquge") && !cleaned0.Text.Contains(ProbeTestData.CleanupNavLine) && !cleaned0.Text.Contains(ProbeTestData.CleanupCandidateStart)} "
            + $"重复段次数={dupCount} 作者话={cleaned0.Notes.Count} 字数={cleaned0.Notes.FirstOrDefault()?.CharCount}");

        var cleanPage0 = Reader.CurrentPage!;
        bool page0Title = cleanPage0.ChapterIndex == 0 && cleanPage0.ChapterTitle == "第一章 雾港"
                          && Reader.HeaderText == "第一章 雾港" && Page.HeaderText == "第一章 雾港";
        Add("⑩ 首屏标题清洗", page0Title,
            $"章={cleanPage0.ChapterIndex} 当前页标题=\"{cleanPage0.ChapterTitle}\" 页眉=\"{Reader.HeaderText}\" 控件页眉=\"{Page.HeaderText}\"");

        // 翻到含折叠条的那一页（中途页，验证展开 / 收起不跳回章首）
        int noteGuard = 0;
        while (noteGuard++ < 30 && !(Page.PageLines ?? []).Any(l => l.Kind == VisualLineKind.NoteBar))
        {
            await Reader.NextPageCommand.ExecuteAsync(null);
            await Task.Delay(380);
            _window.UpdateLayout();
        }
        var foldedLines = Page.PageLines ?? [];
        int barIndex = -1;
        for (int i = 0; i < foldedLines.Count; i++)
            if (foldedLines[i].Kind == VisualLineKind.NoteBar) { barIndex = i; break; }
        long noteAnchor = Reader.CurrentPage!.GlobalOffset;
        string expectBar = $"▸ 作者话 · {ProbeTestData.CleanupNoteChars} 字 · 点按展开";
        bool foldedBarOk = barIndex >= 0
                           && foldedLines[barIndex].Text == expectBar
                           && foldedLines[barIndex].IsNoteToggle && !foldedLines[barIndex].IsSelectableText
                           && foldedLines.All(l => l.Kind != VisualLineKind.NoteBody)
                           && foldedLines.All(l => !l.Text.Contains("PS：今天两更", StringComparison.Ordinal)
                                                   && !l.Text.Contains("作者有话说", StringComparison.Ordinal))
                           && noteAnchor > 0;
        string spokenFold = Reader.Session.CurrentPageSpokenText();
        bool spokenFoldOk = !spokenFold.Contains("PS：", StringComparison.Ordinal)
                            && !spokenFold.Contains("点按展开", StringComparison.Ordinal)
                            && !spokenFold.Contains("作者话", StringComparison.Ordinal)
                            && !spokenFold.Contains(ProbeTestData.CleanupWatermarkLine, StringComparison.Ordinal)
                            && spokenFold.Length > 0;
        string noteBg = Brush(Page.NoteBackgroundBrush);
        string noteFg = Brush(Page.NoteForegroundBrush);
        bool brushOk = noteBg == Brush(Settings.Theme.Surface2Brush) && noteFg == Brush(Settings.Theme.Text2Brush);
        Add("⑩ 折叠条外观", foldedBarOk,
            $"页={Reader.CurrentPage.PageIndex}/{Reader.CurrentPage.PageCount} 偏移={noteAnchor} 条=\"{foldedLines.ElementAtOrDefault(barIndex).Text}\" "
            + $"期望=\"{expectBar}\" 可选中={foldedLines.ElementAtOrDefault(barIndex).IsSelectableText} 可见作者话行={foldedLines.Any(l => l.Text.Contains("PS："))}");
        Add("⑩ 折叠态朗读跳过", spokenFoldOk,
            $"读数长度={spokenFold.Length} 含作者话={spokenFold.Contains("PS：")} 含折叠条文案={spokenFold.Contains("点按展开")}");
        Add("⑩ 折叠条主题令牌", brushOk, $"底={noteBg}({Brush(Settings.Theme.Surface2Brush)}) 字={noteFg}({Brush(Settings.Theme.Text2Brush)})");

        // 热区：折叠条中心命中切换、不产生选中；横向只在版心内；热区至少 32 高
        double lineHeight = Page.FontSize * Page.LineSpacing;
        double paraGap = Page.FontSize * Page.ParagraphGapEms;
        double lp = Page.TextAreaTop;
        double barTop = 0, barHeight = 0;
        for (int i = 0; i < foldedLines.Count; i++)
        {
            var line = foldedLines[i];
            double h = line.Kind switch
            {
                VisualLineKind.NoteBar or VisualLineKind.NoteHeader => WpfTextPager.NoteBarHeightFor(lineHeight),
                VisualLineKind.NoteBody => WpfTextPager.NoteBodyLineHeightFor(lineHeight),
                _ => lineHeight,
            };
            if (i == barIndex) { barTop = lp; barHeight = h; break; }
            lp += h;
            if (line.ParagraphEnd) lp += paraGap;
        }
        double barMid = barTop + barHeight / 2;
        double hitX = Page.TextAreaLeft + 2;
        bool barHit = Page.TryHitNote(new Point(hitX, barMid), out int hitNote) && hitNote == 0;
        bool barTextHit = Page.TryHitText(new Point(hitX, barMid), out _);
        bool outOfColumn = !Page.TryHitNote(new Point(Page.TextAreaLeft + Page.ContentWidth + 20, barMid), out _);
        bool barHeightOk = barHeight >= 32;
        Add("⑩ 折叠条热区", barHit && !barTextHit && outOfColumn && barHeightOk,
            $"命中={barHit}(note={hitNote}) 选中={barTextHit} 版心外={outOfColumn} 条高={barHeight:0.0}(≥32) 版心宽={Page.ContentWidth:0}");

        Snap(dir, "20-reader-note-folded.png");

        // 展开：标题条 + 小字号正文；页首原文偏移不变；朗读包含展开后的作者话
        bool toggledOpen = await Reader.Session.ToggleNoteAsync(0);
        await Task.Delay(600);
        _window.UpdateLayout();
        var expLines = Page.PageLines ?? [];
        int headerIndex = -1, bodyIndex = -1;
        for (int i = 0; i < expLines.Count; i++)
        {
            if (expLines[i].Kind == VisualLineKind.NoteHeader) headerIndex = i;
            if (expLines[i].Kind == VisualLineKind.NoteBody && expLines[i].Text.Contains("PS：今天两更", StringComparison.Ordinal)) bodyIndex = i;
        }
        string expectHeader = $"▾ 作者话 · {ProbeTestData.CleanupNoteChars} 字 · 点按收起";
        string spokenExpanded = Reader.Session.CurrentPageSpokenText();
        bool expandedOk = toggledOpen && Reader.Session.IsNoteExpanded(0, 0)
                          && Reader.CurrentPage!.GlobalOffset == noteAnchor && headerIndex >= 0 && bodyIndex >= 0
                          && expLines[headerIndex].Text == expectHeader
                          && expLines.Any(l => l.Kind == VisualLineKind.NoteBody && l.Note == 0)
                          && expLines.All(l => l.Kind != VisualLineKind.NoteBar)
                          && spokenExpanded.Contains("PS：今天两更", StringComparison.Ordinal)
                          && !spokenExpanded.Contains("点按收起", StringComparison.Ordinal);
        Add("⑩ 展开作者话", expandedOk,
            $"展开={Reader.Session.IsNoteExpanded(0, 0)} 偏移 {noteAnchor}->{Reader.CurrentPage?.GlobalOffset} "
            + $"标题条=\"{expLines.ElementAtOrDefault(headerIndex).Text}\" 作者话行={bodyIndex >= 0} 朗读含作者话={spokenExpanded.Contains("PS：今天两更")}");
        Snap(dir, "20b-reader-note-expanded.png");

        // 收起：回到折叠条，偏移不变，朗读重新跳过作者话
        bool toggledClose = await Reader.Session.ToggleNoteAsync(0);
        await Task.Delay(600);
        _window.UpdateLayout();
        var refoldLines = Page.PageLines ?? [];
        string spokenRefold = Reader.Session.CurrentPageSpokenText();
        bool refoldOk = toggledClose && !Reader.Session.IsNoteExpanded(0, 0)
                        && Reader.CurrentPage!.GlobalOffset == noteAnchor
                        && refoldLines.Any(l => l.Kind == VisualLineKind.NoteBar)
                        && refoldLines.All(l => l.Kind != VisualLineKind.NoteBody)
                        && !spokenRefold.Contains("PS：", StringComparison.Ordinal);
        Add("⑩ 收起作者话", refoldOk,
            $"收起={!Reader.Session.IsNoteExpanded(0, 0)} 偏移={Reader.CurrentPage?.GlobalOffset} "
            + $"折叠条回位={refoldLines.Any(l => l.Kind == VisualLineKind.NoteBar)} 朗读跳过作者话={!spokenRefold.Contains("PS：")}");

        // ---- ⑪ 搜索：被删词 0 处、作者话命中可见并自动展开高亮 ----
        _shell.OpenDrawer(DrawerTab.Search);
        await Task.Delay(450);
        var search = Reader.Search;
        var deletedOnly = new[] { "biquge", "返回目录", "本章未完", "天才一秒记住", ProbeTestData.CleanupCandidateStart };
        var zeroDetails = new List<string>();
        bool allZero = true;
        foreach (string kw in deletedOnly)
        {
            search.Keyword = kw;
            await search.SearchCommand.ExecuteAsync(null);
            await Task.Delay(180);
            bool zero = search.Results.Count == 0 && search.StatusText.Contains("共 0 处", StringComparison.Ordinal);
            allZero &= zero;
            zeroDetails.Add($"\"{kw}\"={search.Results.Count}({search.StatusText.Split('·')[0].Trim()})");
        }
        search.Keyword = "biquge";
        await search.SearchCommand.ExecuteAsync(null);
        await Task.Delay(300);
        Add("⑪ 被删词搜索为空", allZero, string.Join(" ", zeroDetails));
        Snap(dir, "21-search-deleted-empty.png");

        search.Keyword = "今天两更";
        await search.SearchCommand.ExecuteAsync(null);
        await Task.Delay(350);
        int noteHits = search.Results.Count;
        bool noteHitOk = noteHits == ProbeTestData.CleanupBookChapters
                         && search.Results.All(r => !r.ChapterTitle.Contains("求月票", StringComparison.Ordinal)
                                                    && r.ChapterTitle.StartsWith("第", StringComparison.Ordinal)
                                                    && r.Excerpt.Contains("今天两更", StringComparison.Ordinal))
                         && search.StatusText.Contains($"共 {noteHits} 处", StringComparison.Ordinal);
        Add("⑪ 作者话命中可见", noteHitOk,
            $"结果={noteHits} 状态=\"{search.StatusText}\" 首条=\"{search.Results.FirstOrDefault()?.ChapterTitle}\" "
            + $"摘要含命中={search.Results.FirstOrDefault()?.Excerpt.Contains("今天两更")} 标题均清洗={search.Results.All(r => !r.ChapterTitle.Contains("求月票"))}");
        Snap(dir, "21b-search-note-results.png");

        var hit = search.Results.FirstOrDefault();
        if (hit is not null)
        {
            await Reader.JumpToSearchResultCommand.ExecuteAsync(hit);
            await Task.Delay(700);
            _shell.CloseDrawer();
            await Task.Delay(500);
            _window.UpdateLayout();
            var hitPage = Reader.CurrentPage!;
            var hitLines = Page.PageLines ?? [];
            bool highlightOk = hitPage.ChapterIndex == 0 && Reader.Session.IsNoteExpanded(0, 0)
                               && hitPage.HighlightStart >= 0 && hitPage.HighlightLength == "今天两更".Length
                               && hitPage.Slice.Text.Substring(hitPage.HighlightStart, hitPage.HighlightLength) == "今天两更"
                               && hitLines.Any(l => l.Kind == VisualLineKind.NoteHeader)
                               && hitLines.Any(l => l.Kind == VisualLineKind.NoteBody && l.Text.Contains("今天两更", StringComparison.Ordinal));
            Add("⑪ 点击命中自动展开高亮", highlightOk,
                $"章={hitPage.ChapterIndex} 展开={Reader.Session.IsNoteExpanded(0, 0)} "
                + $"高亮={hitPage.HighlightStart}/{hitPage.HighlightLength} "
                + $"文本=\"{hitPage.Slice.Text.Substring(Math.Max(0, hitPage.HighlightStart), hitPage.HighlightLength)}\" "
                + $"作者话行={hitLines.Any(l => l.Kind == VisualLineKind.NoteBody)}");
            Snap(dir, "21c-search-note-expanded.png");
        }
        else
        {
            Add("⑪ 点击命中自动展开高亮", false, "无命中");
        }

        // ---- ⑫ 夜间主题的折叠条，并回到替换净化面板（供下方夜间面板截图） ----
        _shell.CloseDrawer();
        await Task.Delay(450);
        await Reader.Session.ToggleNoteAsync(0);   // 收起展开态，回到折叠条
        await Task.Delay(500);
        SetThemeForProbe("夜间");
        await Task.Delay(500);
        _window.UpdateLayout();
        string nightBg = Brush(Page.NoteBackgroundBrush);
        string nightFg = Brush(Page.NoteForegroundBrush);
        bool nightNoteOk = nightBg == Brush(Settings.Theme.Surface2Brush)
                           && nightFg == Brush(Settings.Theme.Text2Brush)
                           && nightBg != noteBg
                           && (Page.PageLines ?? []).Any(l => l.Kind == VisualLineKind.NoteBar);
        Add("⑫ 夜间折叠条", nightNoteOk,
            $"折叠条底={nightBg}(日{noteBg}) 字={nightFg} 折叠条在={((Page.PageLines ?? []).Any(l => l.Kind == VisualLineKind.NoteBar))}");
        Snap(dir, "22b-reader-note-night.png");
        SetThemeForProbe("纸白");
        await Task.Delay(400);
        _shell.OpenDrawer(DrawerTab.Settings);
        await Task.Delay(450);
        Settings.OpenReplacementCommand.Execute(null);
        await Task.Delay(450);
        _window.UpdateLayout();

        // ---- ⑬ 夜间主题 + 重新打开：确认状态与本书规则保留 ----
        await WaitToastGoneAsync();
        SetThemeForProbe("夜间");
        await Task.Delay(500);
        PanelSet.ScrollToTop();
        await Task.Delay(250);
        _window.UpdateLayout();
        Snap(dir, "22-replace-panel-night.png");
        SetThemeForProbe("纸白");
        await Task.Delay(350);

        _shell.CloseDrawer();
        await Task.Delay(250);
        await _shell.CloseReaderCommand.ExecuteAsync(null);
        await Task.Delay(350);

        var reopenBook = Shelf.Books.FirstOrDefault(b => b.Title == ProbeTestData.CleanupBookTitle)?.Book;
        if (reopenBook is not null)
        {
            bool reopenDone = await _shell.OpenBookAsync(reopenBook.FilePath);
            var reopenScan = cleanup.PendingScan;
            if (reopenScan is not null) await reopenScan;
            await Task.Delay(300);
            _window.UpdateLayout();
            bool reopenOk = reopenDone && Reader.CurrentPage is not null
                            && cleanup.BookTitle == ProbeTestData.CleanupBookTitle
                            && cleanup.AuthorNotesText == "8"
                            && cleanup.GlobalRules.Count == 7 && cleanup.BookRules.Count == 1
                            && !Reader.CurrentPage.Slice.Text.Contains(ProbeTestData.CleanupWatermarkLine, StringComparison.Ordinal);
            Add("⑬ 启用后重新打开", reopenOk,
                $"打开={reopenDone} 作者话统计={cleanup.AuthorNotesText} 全局规则={cleanup.GlobalRules.Count} 本书规则={cleanup.BookRules.Count}");
            _shell.CloseDrawer();
            await Task.Delay(200);
            await _shell.CloseReaderCommand.ExecuteAsync(null);
            await Task.Delay(300);
        }

        lines.Add($"restored: theme={Settings.Theme.Name} drawerOpen={_shell.IsDrawerOpen} readerOpen={Reader.IsBookOpen}");
        File.WriteAllLines(Path.Combine(dir, "diag-cleanup.txt"), lines);
    }

    /// <summary>
    /// 目录规则走查（CHG-20261223-01 / 规范 §3.16）：
    /// ① 未打开书：面板两页签、5 条内置默认启用且无命中统计、本书页签只有弱提示；
    /// ② 有书：当前书识别摘要与逐规则命中 meta；
    /// ③ 内置规则编辑：类型固定、测试区命中预览 / 无效正则 / 超时、放弃修改；
    /// ④ 全局自建规则：识别【N】标题格式；打开规则测试书按新规则建立目录（全局生效、缓存指纹失效重建）；
    /// ⑤ 本书自建规则：仅当前书生效且优先于全局规则；保存触发后台重建，阅读位置与书签保持、搜索提示清空；
    /// 停用本书规则后重建回全局结果；删除规则并清理现场。
    /// </summary>
    private async Task DumpTocRulesAsync(string dir)
    {
        var lines = new List<string>();
        var toc = Settings.Toc;
        var panel = SubToc;
        var sp = Drawer.PanelSetHost;
        void Add(string label, bool ok, string detail) => lines.Add($"{label}: {detail} {(ok ? "OK" : "FAIL")}");

        // ---- ① 未打开书 ----
        _shell.OpenDrawer(DrawerTab.Settings);
        await Task.Delay(500);
        Settings.OpenTocCommand.Execute(null);
        await Task.Delay(450);
        _window.UpdateLayout();
        bool noBookNav = sp.SubToc.Visibility == Visibility.Visible && sp.SubReplace.Visibility == Visibility.Collapsed
                         && sp.SetHome.Visibility == Visibility.Collapsed;
        double tocTabWidthGlobal = panel.TocTabHost.ActualWidth;
        bool tocTabWidthFillsViewport = Math.Abs(tocTabWidthGlobal - (PanelSet.ActualWidth - 12)) < 1;
        bool noBookGlobal = toc.IsGlobalTab && panel.TocTabGlobal.IsChecked == true
                            && panel.TocGlobalRuleList.Items.Count == 5
                            && toc.GlobalRules.Count == 5
                            && toc.GlobalRules.All(r => r.IsEnabled && r.ShowBuiltinTag)
                            && toc.EnabledCountText == "已启用 5 / 5"
                            && toc.GlobalRules.All(r => r.Meta.EndsWith("打开书籍后统计", StringComparison.Ordinal))
                            && toc.BookRules.Count == 0 && panel.TocBookBlock.Visibility == Visibility.Collapsed;
        toc.IsBookTab = true;
        await Task.Delay(250);
        _window.UpdateLayout();
        bool noBookBookTab = toc.IsBookTab && toc.ShowBookTabHint && panel.TocBookTabHint.IsVisible
                             && !panel.TocBookRuleList.IsVisible && !toc.ShowRulesList
                             && toc.EnabledCountText == "已启用 0 / 0";
        double tocTabWidthBook = panel.TocTabHost.ActualWidth;
        toc.IsGlobalTab = true;
        await Task.Delay(200);
        _window.UpdateLayout();
        Add("① 未打开书", noBookNav && noBookGlobal && noBookBookTab,
            $"导航={noBookNav} 全局={noBookGlobal}(行数={panel.TocGlobalRuleList.Items.Count} 计数={toc.EnabledCountText}) 本书提示={noBookBookTab}");
        Add("①b 页签宽度稳定", tocTabWidthFillsViewport && Math.Abs(tocTabWidthGlobal - tocTabWidthBook) < 0.5,
            $"全局={tocTabWidthGlobal:0.#} 本书={tocTabWidthBook:0.#} 滚动区宽={PanelSet.ActualWidth:0.#}");
        Snap(dir, "23-toc-rules-global-nobook.png");

        // ---- ② 打开净化测试书（8 章无卷）：当前书识别统计 ----
        _shell.CloseDrawer();
        await Task.Delay(250);
        var cleanupBook = Shelf.Books.FirstOrDefault(b => b.Title == ProbeTestData.CleanupBookTitle)?.Book;
        bool opened = cleanupBook is not null && await _shell.OpenBookAsync(cleanupBook.FilePath);
        await Task.Delay(800);
        _window.UpdateLayout();
        bool statsOk = opened && toc.HasBook && toc.BookTitle == ProbeTestData.CleanupBookTitle
                       && toc.BookSummaryText == "已识别 8 章 · 0 卷"
                       && toc.GlobalRules.First(r => r.Rule.Id == BuiltinTocRules.ChineseChapterId).Meta == "章节 · 已识别 8 章"
                       && toc.GlobalRules.First(r => r.Rule.Id == BuiltinTocRules.ChineseVolumeId).Meta == "卷 · 未命中";
        Add("② 当前书识别统计", statsOk,
            $"书=\"{toc.BookTitle}\" 摘要=\"{toc.BookSummaryText}\" 中文章节=\"{toc.GlobalRules.First(r => r.Rule.Id == BuiltinTocRules.ChineseChapterId).Meta}\"");

        _shell.OpenDrawer(DrawerTab.Settings);
        await Task.Delay(450);
        Settings.OpenTocCommand.Execute(null);
        await Task.Delay(450);
        _window.UpdateLayout();
        bool bookBlockUi = panel.TocBookBlock.IsVisible && panel.TocBookSummary.Text == "已识别 8 章 · 0 卷";
        Add("② 面板有书状态", bookBlockUi, $"书块={panel.TocBookBlock.IsVisible} 摘要=\"{panel.TocBookSummary.Text}\"");
        Snap(dir, "23b-toc-rules-global.png");

        // ---- ③ 内置规则编辑：类型固定、测试区预览 / 无效正则 / 超时 / 放弃修改 ----
        var editor = toc.Editor;
        string chineseId = BuiltinTocRules.ChineseChapterId;
        toc.EditRuleCommand.Execute(toc.GlobalRules.First(r => r.Rule.Id == chineseId));
        await Task.Delay(350);
        _window.UpdateLayout();
        bool builtinUi = toc.IsOpenEditor && editor.IsBuiltinRule && !editor.CanEditKind && !editor.CanEditScope
                         && panel.TocKindChapter.IsChecked == true && !panel.TocKindChapter.IsEnabled && !panel.TocKindVolume.IsEnabled
                         && panel.TocScopeGlobal.IsChecked == true && !panel.TocScopeGlobal.IsEnabled && !panel.TocScopeBook.IsEnabled
                         && panel.TocEditorNameBox.Text == "中文章节"
                         && panel.TocTestStatus.Text == TocRuleEditorViewModel.EmptyExampleHint;
        editor.Example = "第一章 晨雾\n他抬头看了看天。\n===第二章 风起===\n尾声里，她跌坐在许七安怀里。";
        await WaitUntilAsync(() => editor.TestStatusText == "识别 2 行", 2000);
        await Task.Delay(150);
        _window.UpdateLayout();
        bool previewOk = editor.TestState == RuleTestState.Ok && editor.ShowPreview
                         && editor.Preview == "章节 · 第一章 晨雾\n章节 · 第二章 风起"
                         && panel.TocTestStatus.Text == "识别 2 行";
        editor.Pattern = "([a-z";
        await WaitUntilAsync(() => editor.TestStatusText.StartsWith("正则表达式无效", StringComparison.Ordinal), 2000);
        await Task.Delay(150);
        _window.UpdateLayout();
        bool invalidOk = editor.TestState == RuleTestState.Error && !editor.ShowPreview && !editor.CanSave
                         && !panel.TocSaveButton.IsEnabled;
        editor.Pattern = "^(a+)+$";
        editor.Example = new string('a', 38) + "b\n";
        bool timedOut = await WaitUntilAsync(() => editor.TestStatusText == "匹配超时，请简化规则", 6000);
        Add("③ 内置规则编辑与测试区", builtinUi && previewOk && invalidOk && timedOut,
            $"内置固定={builtinUi} 预览ok={previewOk} 无效正则={invalidOk} 超时={timedOut} 状态=\"{editor.TestStatusText}\"");
        Snap(dir, "24-toc-editor-invalid.png");
        bool backConfirm = toc.HandleEditorBack();
        await Task.Delay(300);
        _shell.ConfirmOkCommand.Execute(null);
        bool closed = await WaitUntilAsync(() => !editor.IsOpen && toc.IsListOpen, 2000);
        Add("③ 放弃未保存修改", backConfirm && closed, $"确认框={backConfirm} 回列表={closed}");

        // ---- ④ 全局自建规则：识别【N】标题格式；打开规则测试书按新规则建立目录 ----
        toc.NewRuleCommand.Execute(null);
        await Task.Delay(300);
        _window.UpdateLayout();
        bool newGlobalDefault = editor.IsOpen && editor.IsScopeGlobal && !editor.IsScopeBook
                                && editor.IsChapterKind && editor.SaveButtonText == "创建规则" && !editor.CanSave;
        editor.Name = "方括号章节";
        editor.Pattern = @"^【(?<num>\d+)】(?<title>.+)$";
        editor.TitleTemplate = "第${num}章 ${title}";
        await Task.Delay(100);
        editor.Example = "【1】起风\n普通的一行正文";
        await WaitUntilAsync(() => editor.TestStatusText == "识别 1 行", 2000);
        await Task.Delay(120);
        _window.UpdateLayout();
        bool newPreview = editor.CanSave && editor.ShowPreview && editor.Preview == "章节 · 第1章 起风";
        bool savedGlobal = await editor.SaveAsync();
        // 保存提示必须先于后台重建的「正在重新识别目录…」读取：书已打开时重建会在 250ms 防抖后立刻开始
        bool savedToast = _shell.ToastMessage == "规则已保存";
        await Task.Delay(350);
        _window.UpdateLayout();
        var globalCustomRow = toc.GlobalRules.LastOrDefault();
        string globalRuleId = globalCustomRow?.Rule.Id ?? string.Empty;
        bool globalRuleOk = savedGlobal && newGlobalDefault && newPreview && toc.IsGlobalTab
                            && toc.GlobalRules.Count == 6
                            && globalCustomRow is { ShowCustomTag: true, ShowBookTag: false, IsEnabled: true }
                            && globalCustomRow.Name == "方括号章节"
                            && globalCustomRow.Meta == "章节 · 未命中"
                            && toc.EnabledCountText == "已启用 6 / 6"
                            && savedToast;
        Add("④ 新建全局规则", globalRuleOk,
            $"预览ok={newPreview} 默认={newGlobalDefault} 保存={savedGlobal} 全局页签={toc.IsGlobalTab} 全局规则={toc.GlobalRules.Count} "
            + $"末行=\"{globalCustomRow?.Name}\" 标签={globalCustomRow?.ShowCustomTag}/{globalCustomRow?.ShowBookTag}/{globalCustomRow?.IsEnabled} "
            + $"meta=\"{globalCustomRow?.Meta}\" 计数={toc.EnabledCountText} 保存提示={savedToast}");
        Snap(dir, "24b-toc-editor-new.png");
        var pendingAfterGlobal = Reader.PendingTocRebuild;
        if (pendingAfterGlobal is not null) await pendingAfterGlobal;

        _shell.CloseDrawer();
        await Task.Delay(250);
        await _shell.CloseReaderCommand.ExecuteAsync(null);
        await Task.Delay(350);

        var ruleBook = Shelf.Books.FirstOrDefault(b => b.Title == ProbeTestData.TocRuleBookTitle)?.Book;
        if (ruleBook is null)
        {
            Add("④ 打开规则测试书", false, "书架未找到目录规则测试书");
            File.WriteAllLines(Path.Combine(dir, "diag-toc-rules.txt"), lines);
            return;
        }
        bool openedRuleBook = await _shell.OpenBookAsync(ruleBook.FilePath);
        await Task.Delay(900);
        _window.UpdateLayout();
        var ruleGlobalRow = toc.GlobalRules.FirstOrDefault(r => r.Rule.Id == globalRuleId);
        bool globalApplied = openedRuleBook && Reader.Chapters.Count == 3
                             && Reader.Chapters[0].Title == "第1章 起风"
                             && Reader.Chapters[1].Title == "第2章 落雨"
                             && Reader.Chapters[2].Title == "第3章 归人"
                             && toc.BookSummaryText == "已识别 3 章 · 0 卷"
                             && ruleGlobalRow?.Meta == "章节 · 已识别 3 章";
        Add("④ 打开规则测试书（全局规则生效）", globalApplied,
            $"打开={openedRuleBook} 章=[{string.Join("|", Reader.Chapters.Select(c => c.Title))}] 摘要=\"{toc.BookSummaryText}\" 规则=\"{ruleGlobalRow?.Meta}\"");

        // ---- ⑤ 本书自建规则：仅当前书生效且优先于全局；保存触发重建并保持位置 / 书签 / 搜索提示 ----
        _shell.OpenDrawer(DrawerTab.Settings);
        await Task.Delay(450);
        Settings.OpenTocCommand.Execute(null);
        await Task.Delay(450);
        _window.UpdateLayout();
        toc.IsBookTab = true;
        await Task.Delay(300);
        _window.UpdateLayout();
        bool emptyBookTab = toc.BookRules.Count == 0 && panel.TocBookRuleList.IsVisible && toc.ShowRulesEmpty;
        toc.NewRuleCommand.Execute(null);
        await Task.Delay(300);
        _window.UpdateLayout();
        bool newBookDefault = editor.IsOpen && editor.IsScopeBook && !editor.IsScopeGlobal
                              && editor.TitleTemplate.Length == 0;
        editor.Name = "本书落雨章";
        editor.Pattern = @"^【2】(?<title>.+)$";
        editor.TitleTemplate = "本书章 · ${title}";
        await Task.Delay(100);
        editor.Example = "【2】落雨";
        await WaitUntilAsync(() => editor.TestStatusText == "识别 1 行", 2000);
        await Task.Delay(120);
        bool bookPreview = editor.CanSave && editor.ShowPreview && editor.Preview == "章节 · 本书章 · 落雨";
        Add("⑤ 本书新建规则", emptyBookTab && newBookDefault && bookPreview,
            $"本书空态={emptyBookTab} 默认仅当前书={newBookDefault} 预览=\"{editor.Preview}\"");

        // 保存前：定位到第 2 章并加一条书签；搜索「落雨」留结果，验证重建后清空提示
        await Reader.Session.GoToChapterAsync(1);
        await Task.Delay(500);
        long anchor = Reader.CurrentPage!.GlobalOffset;
        await Reader.AddBookmarkCommand.ExecuteAsync(null);
        await Task.Delay(150);
        long bookmarkOffset = Reader.Bookmarks.FirstOrDefault()?.GlobalOffset ?? -1;
        var search = Reader.Search;
        search.Keyword = "落雨";
        await search.SearchCommand.ExecuteAsync(null);
        await Task.Delay(300);
        int hitsBefore = search.Results.Count;

        bool savedBook = await editor.SaveAsync();
        var pendingRebuild = Reader.PendingTocRebuild;
        if (pendingRebuild is not null) await pendingRebuild;
        await Task.Delay(400);
        _window.UpdateLayout();
        bool keepsPosition = Reader.CurrentPage is { } np && np.GlobalOffset <= anchor && anchor < np.GlobalEndOffset;
        bool bookApplied = savedBook && toc.IsBookTab && toc.BookRules.Count == 1
                           && toc.BookRules[0] is { ShowCustomTag: true, ShowBookTag: true, IsEnabled: true }
                           && toc.BookRules[0].Meta == "章节 · 已识别 1 章"
                           && toc.GlobalRules.First(r => r.Rule.Id == globalRuleId).Meta == "章节 · 已识别 2 章"
                           && Reader.Chapters.Count == 3
                           && Reader.Chapters[0].Title == "第1章 起风"
                           && Reader.Chapters[1].Title == "本书章 · 落雨"
                           && Reader.Chapters[2].Title == "第3章 归人"
                           && Reader.Bookmarks.Count == 1 && Reader.Bookmarks[0].GlobalOffset == bookmarkOffset
                           && keepsPosition
                           && search.Results.Count == 0 && search.StatusText == SearchViewModel.IndexChangedStatus;
        Add("⑤ 本书规则优先与重建", bookApplied && hitsBefore > 0,
            $"保存={savedBook} 本书规则={toc.BookRules.Count}(\"{toc.BookRules.FirstOrDefault()?.Meta}\") 全局规则=\"{toc.GlobalRules.First(r => r.Rule.Id == globalRuleId).Meta}\" "
            + $"章=[{string.Join("|", Reader.Chapters.Select(c => c.Title))}] 偏移={anchor}->{Reader.CurrentPage?.GlobalOffset} 书签={bookmarkOffset}->{Reader.Bookmarks.FirstOrDefault()?.GlobalOffset} "
            + $"搜索 {hitsBefore}->{search.Results.Count}/\"{search.StatusText}\"");
        Snap(dir, "24c-toc-rules-book-tab.png");

        // 停用本书规则 → 重建回全局规则结果
        await toc.SetRuleEnabledAsync(toc.BookRules[0].Rule, false);
        var pendingOff = Reader.PendingTocRebuild;
        if (pendingOff is not null) await pendingOff;
        await Task.Delay(350);
        _window.UpdateLayout();
        bool disabledOk = Reader.Chapters.Count == 3 && Reader.Chapters[1].Title == "第2章 落雨"
                          && toc.GlobalRules.First(r => r.Rule.Id == globalRuleId).Meta == "章节 · 已识别 3 章"
                          && toc.BookRules[0].Meta == "章节 · 已停用";
        Add("⑤ 停用本书规则后重建", disabledOk,
            $"章2=\"{Reader.Chapters.ElementAtOrDefault(1)?.Title}\" 全局规则=\"{toc.GlobalRules.First(r => r.Rule.Id == globalRuleId).Meta}\" 本书规则=\"{toc.BookRules[0].Meta}\"");

        // 清理：删除本书规则与全局自建规则
        toc.EditRuleCommand.Execute(toc.BookRules[0]);
        await Task.Delay(300);
        editor.RequestDelete();
        await Task.Delay(250);
        _window.UpdateLayout();
        bool delBookConfirm = _window.ConfirmTitle.Text == "删除规则？"
                              && _window.ConfirmBody.Text == "「本书落雨章」将从当前书籍移除。";
        _shell.ConfirmOkCommand.Execute(null);
        await WaitUntilAsync(() => toc.BookRules.Count == 0, 3000);
        var pendingDelBook = Reader.PendingTocRebuild;
        if (pendingDelBook is not null) await pendingDelBook;
        await Task.Delay(350);
        _window.UpdateLayout();
        toc.IsGlobalTab = true;
        await Task.Delay(300);
        _window.UpdateLayout();
        var gRow = toc.GlobalRules.FirstOrDefault(r => r.Rule.Id == globalRuleId);
        bool delGlobal = false;
        if (gRow is not null)
        {
            toc.EditRuleCommand.Execute(gRow);
            await Task.Delay(300);
            editor.RequestDelete();
            await Task.Delay(250);
            _window.UpdateLayout();
            delGlobal = _window.ConfirmBody.Text == "「方括号章节」将从所有书籍移除。";
            _shell.ConfirmOkCommand.Execute(null);
            await WaitUntilAsync(() => toc.GlobalRules.Count == 5, 3000);
            var pendingDelGlobal = Reader.PendingTocRebuild;
            if (pendingDelGlobal is not null) await pendingDelGlobal;
            await Task.Delay(350);
        }
        Add("⑥ 删除自建目录规则", delBookConfirm && delGlobal && toc.GlobalRules.Count == 5 && toc.BookRules.Count == 0,
            $"本书确认框={delBookConfirm} 全局确认框={delGlobal} 全局规则={toc.GlobalRules.Count} 本书规则={toc.BookRules.Count}");

        // 恢复内置默认按钮确认框存在（截图用）+ 夜间面板
        toc.RequestResetBuiltins();
        await Task.Delay(300);
        _window.UpdateLayout();
        _shell.ConfirmCancelCommand.Execute(null);
        await Task.Delay(300);
        SetThemeForProbe("夜间");
        await Task.Delay(500);
        PanelSet.ScrollToTop();
        await Task.Delay(250);
        _window.UpdateLayout();
        Snap(dir, "24d-toc-rules-night.png");
        SetThemeForProbe("纸白");
        await Task.Delay(300);

        _shell.CloseDrawer();
        await Task.Delay(200);
        await _shell.CloseReaderCommand.ExecuteAsync(null);
        await Task.Delay(300);
        lines.Add($"restored: theme={Settings.Theme.Name} drawerOpen={_shell.IsDrawerOpen} readerOpen={Reader.IsBookOpen}");
        File.WriteAllLines(Path.Combine(dir, "diag-toc-rules.txt"), lines);
    }

    /// <summary>
    /// 多书架与排序切片（CHG-20261224-01，v3.7.1）：
    /// ① 初始「全部书籍」与标签漫游焦点；② 新建书架与名称校验；③ 管理菜单、重命名与删除确认取消；
    /// ④ 排序弹层、五种字段与按书架独立持久化；⑤ 当前书架上下文（搜索、继续阅读、空态）；
    /// ⑥ 书籍归属子菜单与两种移除语义；⑦ 四主题排序分段对比度；⑧ 连续右键跟随；
    /// ⑨ 轻遮罩右键穿透；⑩ 多书架单行折叠与「更多」弹层；⑭ 常驻「管理书架」入口的体验一致性。
    /// </summary>
    private async Task DumpShelfAsync(string dir)
    {
        var lines = new List<string>();
        void Add(string label, bool ok, string detail) => lines.Add($"{label}: {detail} {(ok ? "OK" : "FAIL")}");

        static List<Button> TabButtons(Panel strip) => strip.Children.OfType<Button>().ToList();
        static bool RovingFocusOk(Panel strip)
        {
            var buttons = TabButtons(strip);
            var tabs = buttons.Where(b => b.DataContext is ShelfTabVm).ToList();
            var more = buttons.Where(b => b.DataContext is not ShelfTabVm).ToList();
            return tabs.Count > 0
                   && tabs.Count(b => b.IsTabStop) == 1
                   && tabs.Single(b => b.IsTabStop).DataContext is ShelfTabVm { IsSelected: true }
                   && more.Count <= 1
                   && more.All(b => b.IsTabStop);
        }

        ShelfView.RestoreBooks();
        Shelf.ClosePopupsCommand.Execute(null);
        Shelf.CancelShelfNameDialogCommand.Execute(null);
        Shelf.Filter = string.Empty;
        await Shelf.RefreshAsync();
        await WaitToastGoneAsync();
        _window.UpdateLayout();

        // ---- ① 初始「全部书籍」与漫游焦点 ----
        bool initialOk = Shelf.CurrentShelfId is null
                         && Shelf.CurrentShelfName == "全部书籍"
                         && Shelf.ShelfTabs.Count == 1
                         && Shelf.ShelfTabs[0].IsSelected
                         && RovingFocusOk(ShelfView.ShelfTabStrip)
                         && Shelf.Books.Count == 5
                         && ShelfView.ShelfCount.Text == "· 5 本"
                         && ShelfView.CurrentShelfTitle.Text == "全部书籍"
                         && ShelfView.ShelfMoreButton.Visibility == Visibility.Collapsed
                         && ShelfView.ShelfNameDialogOverlay.Visibility == Visibility.Collapsed;
        Add("① 初始全部书籍与漫游焦点", initialOk,
            $"标题=\"{ShelfView.CurrentShelfTitle.Text}\" 数量=\"{ShelfView.ShelfCount.Text}\" "
            + $"标签={Shelf.ShelfTabs.Count} 标签按钮={TabButtons(ShelfView.ShelfTabStrip).Count} "
            + $"选中={Shelf.ShelfTabs[0].IsSelected} 单Tab可达={RovingFocusOk(ShelfView.ShelfTabStrip)}");
        Snap(dir, "25-shelf-tabs.png");

        // ---- ② 新建书架：内置名拒绝 + 创建并自动切换 + 自定义空态 ----
        Shelf.OpenNewShelfDialogCommand.Execute(null);
        await Task.Delay(150);
        bool dialogOpen = Shelf.IsShelfNameDialogOpen
                          && ShelfView.ShelfNameDialogOverlay.Visibility == Visibility.Visible
                          && ShelfView.ShelfNameDialogCard.Visibility == Visibility.Visible;
        Shelf.ShelfNameDialog!.Name = "全部书籍";
        await Shelf.SubmitShelfNameCommand.ExecuteAsync(null);
        await Task.Delay(120);
        bool nameRejected = Shelf.IsShelfNameDialogOpen
                            && Shelf.ShelfNameDialog!.ErrorText == "「全部书籍」是内置名称，请换一个名称"
                            && Shelf.ShelfTabs.Count == 1;
        Snap(dir, "25b-shelf-name-dialog.png");

        Shelf.ShelfNameDialog!.Name = "夜读";
        await Shelf.SubmitShelfNameCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => Shelf.CurrentShelfName == "夜读" && Shelf.ShelfTabs.Count == 2);
        await Task.Delay(200);
        _window.UpdateLayout();
        long? nightId = Shelf.CurrentShelfId;
        bool created = dialogOpen && nameRejected && nightId is not null
                       && Shelf.Books.Count == 0
                       && Shelf.IsImportEmpty && !Shelf.HasContinue
                       && Shelf.EmptyText == "「夜读」里还没有书，导入一本 TXT 开始阅读"
                       && ShelfView.ShelfEmptyImport.Visibility == Visibility.Visible
                       && ShelfView.ShelfEmptyText.Text == Shelf.EmptyText
                       && ShelfView.ShelfMoreButton.Visibility == Visibility.Visible
                       && ShelfView.ShelfTabStrip.Children.OfType<Button>().Count() == 3
                       && RovingFocusOk(ShelfView.ShelfTabStrip);
        Add("② 新建书架与名称校验", created,
            $"对话框={dialogOpen} 内置名拒绝={nameRejected} 当前=\"{Shelf.CurrentShelfName}\" "
            + $"空态=\"{Shelf.EmptyText}\" 管理按钮={ShelfView.ShelfMoreButton.Visibility} "
            + $"单Tab可达={RovingFocusOk(ShelfView.ShelfTabStrip)} "
            + $"TabStop=[{string.Join(",", TabButtons(ShelfView.ShelfTabStrip).Select(b => b.IsTabStop))}] "
            + $"IsSelected=[{string.Join(",", Shelf.ShelfTabs.Select(t => t.IsSelected))}]");
        await WaitToastGoneAsync();
        Snap(dir, "25c-shelf-empty.png");

        // ---- ③ 管理菜单：重命名、删除确认取消与执行 ----
        Shelf.OpenShelfMenuCommand.Execute(null);
        await Task.Delay(180);
        bool menuOk = Shelf.IsShelfMenuOpen && ShelfView.ShelfMenuPopup.IsOpen
                      && ShelfView.ShelfMoreButton.Visibility == Visibility.Visible
                      && ShelfView.ShelfClickCapture.Visibility == Visibility.Visible
                      && Shelf.ShelfMenuTargetId == nightId;
        Snap(dir, "25d-shelf-menu.png");
        SnapPopup(dir, "25d-shelf-menu-popup.png", ShelfView.ShelfMenuPopup);

        Shelf.OpenRenameShelfDialogCommand.Execute(null);
        await Task.Delay(150);
        Shelf.ShelfNameDialog!.Name = "深夜书架";
        await Shelf.SubmitShelfNameCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => Shelf.CurrentShelfName == "深夜书架");
        await Task.Delay(150);
        bool renamed = menuOk && Shelf.CurrentShelfName == "深夜书架"
                       && ShelfView.CurrentShelfTitle.Text == "深夜书架"
                       && Shelf.ShelfTabs[1].Name == "深夜书架"
                       && !Shelf.IsShelfNameDialogOpen;

        Shelf.OpenShelfMenuCommand.Execute(null);
        await Task.Delay(120);
        Shelf.RequestDeleteShelfCommand.Execute(null);
        await WaitUntilAsync(() => _shell.IsConfirmVisible);
        string deleteTitle = _shell.ConfirmTitle;
        _shell.ConfirmCancelCommand.Execute(null);
        await Task.Delay(150);
        bool cancelOk = deleteTitle == "删除书架「深夜书架」？"
                        && Shelf.CurrentShelfId == nightId
                        && Shelf.ShelfTabs.Count == 2
                        && Shelf.PendingShelfDeletion is null;

        Shelf.OpenShelfMenuCommand.Execute(null);
        await Task.Delay(120);
        Shelf.RequestDeleteShelfCommand.Execute(null);
        await WaitUntilAsync(() => _shell.IsConfirmVisible);
        _shell.ConfirmOkCommand.Execute(null);
        if (Shelf.PendingShelfDeletion is { } pendingDelete) await pendingDelete;
        await Task.Delay(150);
        bool deleted = cancelOk && renamed && Shelf.CurrentShelfId is null
                       && Shelf.CurrentShelfName == "全部书籍"
                       && Shelf.ShelfTabs.Count == 1
                       && Shelf.Books.Count == 5
                       && RovingFocusOk(ShelfView.ShelfTabStrip);
        Add("③ 管理菜单与删除确认", deleted,
            $"菜单={menuOk} 重命名={renamed} 取消标题=\"{deleteTitle}\" 取消保留={cancelOk} "
            + $"删除后=\"{Shelf.CurrentShelfName}\" 书库={Shelf.Books.Count}本");

        // ---- ④ 排序弹层、五种字段与升降序 ----
        await WaitToastGoneAsync();
        Shelf.ToggleSortPopupCommand.Execute(null);
        await Task.Delay(200);
        var sortButtons = Descendants<Button>(ShelfView.SortOptionList).ToList();
        bool sortOpen = Shelf.IsSortPopupOpen && ShelfView.SortPopup.IsOpen
                        && sortButtons.Count == 5
                        && ShelfView.ShelfClickCapture.Visibility == Visibility.Visible;
        Snap(dir, "25e-shelf-sort.png");
        SnapPopup(dir, "25e-shelf-sort-popup.png", ShelfView.SortPopup);

        Shelf.SelectSortFieldCommand.Execute(ShelfSortField.Title);
        await Task.Delay(150);
        string titleAsc = string.Join(",", Shelf.Books.Select(b => b.Title));
        string expectAsc = string.Join(",", Shelf.Books.Select(b => b.Title)
            .OrderBy(t => t, Comparer<string>.Create((x, y) => string.Compare(x, y,
                CultureInfo.CurrentCulture, CompareOptions.IgnoreCase))));
        bool titleAscOk = titleAsc == expectAsc
                          && Shelf.CurrentSort.Field == ShelfSortField.Title
                          && Shelf.CurrentSort.Direction == ShelfSortDirection.Ascending
                          && Shelf.SortButtonText == "排序：书名 · 升序";

        Shelf.ToggleSortPopupCommand.Execute(null);
        await Task.Delay(120);
        Shelf.SelectSortDirectionCommand.Execute(ShelfSortDirection.Descending);
        await Task.Delay(150);
        string titleDesc = string.Join(",", Shelf.Books.Select(b => b.Title));
        string expectDesc = string.Join(",", expectAsc.Split(',').Reverse());
        string? sortsRaw = await _library.GetSettingAsync<string>(SettingsStore.KeyShelfSorts);
        bool titleDescOk = titleDesc == expectDesc
                           && Shelf.CurrentSort.Direction == ShelfSortDirection.Descending
                           && Shelf.SortButtonText == "排序：书名 · 降序"
                           && sortsRaw is not null && sortsRaw.Contains("\"all\":\"2:1\"");

        Shelf.ToggleSortPopupCommand.Execute(null);
        await Task.Delay(180);
        bool checkMarkOk = Descendants<Button>(ShelfView.SortOptionList)
            .Count(b => Equals(b.Tag, true)) == 1
            && (AutomationProperties.GetName(Descendants<Button>(ShelfView.SortOptionList)
                .SingleOrDefault(b => Equals(b.Tag, true))!) ?? string.Empty).Contains("书名");
        Shelf.ClosePopupsCommand.Execute(null);
        Add("④ 排序弹层与持久化", sortOpen && titleAscOk && titleDescOk && checkMarkOk,
            $"弹层={sortOpen} 字段数={sortButtons.Count} 升序=[{titleAsc}] 降序=[{titleDesc}] "
            + $"期望升序=[{expectAsc}] 按钮=\"{Shelf.SortButtonText}\" 勾选同步={checkMarkOk} 存储={sortsRaw}");

        // ---- ⑤ 当前书架上下文：独立排序、搜索、继续阅读 ----
        Shelf.OpenNewShelfDialogCommand.Execute(null);
        await Task.Delay(120);
        Shelf.ShelfNameDialog!.Name = "夜读";
        await Shelf.SubmitShelfNameCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => Shelf.CurrentShelfName == "夜读");
        long customId = Shelf.CurrentShelfId ?? throw new InvalidOperationException("新建自定义书架后当前书架为空");

        // 单独跑 shelf 切片时前面没有打开过书，这里稳定地给一本测试书写入在读进度
        var seedBooks = await _library.GetShelfAsync();
        await _library.SaveProgressAsync(seedBooks[0].Id,
            new Data.Models.ProgressSnapshot(0, 0, 40, DateTimeOffset.Now));

        var allShelfBooks = await _library.GetShelfAsync();
        var progressBook = allShelfBooks.FirstOrDefault(b => b.Progress is { Percent: > 0 and < 100 })
                           ?? throw new InvalidOperationException("测试书缺少在读书，无法验证继续阅读卡");
        var plainBook = allShelfBooks.First(b => b.Id != progressBook.Id && b.Progress is null);
        await _library.AddBookToShelfAsync(customId, progressBook.Id);
        await _library.AddBookToShelfAsync(customId, plainBook.Id);
        await Shelf.RefreshAsync();
        await Task.Delay(200);
        _window.UpdateLayout();

        bool scopedContinue = Shelf.HasContinue
                              && Shelf.Continue?.Book.Id == progressBook.Id
                              && ShelfView.ContinueCard.Visibility == Visibility.Visible
                              && ShelfView.ContinueTitle.Text == ShelfViewModel.DisplayTitle(progressBook.Title)
                              && Shelf.Books.Count == 2
                              && ShelfView.ShelfCount.Text == "· 2 本"
                              && Shelf.CurrentSort.Field == ShelfSortField.LastRead
                              && Shelf.CurrentSort.Direction == ShelfSortDirection.Descending
                              && Shelf.SortButtonText == "排序：最近阅读 · 降序";
        await WaitToastGoneAsync();
        Snap(dir, "25f-shelf-custom.png");

        Shelf.Filter = "不存在的书名";
        await Task.Delay(150);
        bool noMatch = Shelf.IsNoMatch && !Shelf.IsImportEmpty && !Shelf.HasContinue
                       && Shelf.Books.Count == 0
                       && ShelfView.ShelfNoMatch.Visibility == Visibility.Visible
                       && ShelfView.ShelfEmptyImport.Visibility == Visibility.Collapsed
                       && ShelfView.ContinueCard.Visibility == Visibility.Collapsed
                       && Shelf.EmptyText == "没有匹配的书籍";

        await Shelf.SelectShelfAsync(null);
        await Task.Delay(180);
        bool switchClears = Shelf.Filter == string.Empty && Shelf.Books.Count == 5
                            && Shelf.CurrentSort.Field == ShelfSortField.Title
                            && Shelf.CurrentSort.Direction == ShelfSortDirection.Descending;
        await Shelf.SelectShelfAsync(customId);
        await Task.Delay(180);
        bool sortIndependent = Shelf.CurrentShelfId == customId
                               && Shelf.CurrentSort.Field == ShelfSortField.LastRead
                               && Shelf.CurrentSort.Direction == ShelfSortDirection.Descending;
        Add("⑤ 当前书架上下文与排序独立", scopedContinue && noMatch && switchClears && sortIndependent,
            $"继续=\"{Shelf.Continue?.Title}\"(期望={ShelfViewModel.DisplayTitle(progressBook.Title)}) "
            + $"数量=\"{ShelfView.ShelfCount.Text}\" 无匹配={noMatch} 切换清搜索={switchClears} "
            + $"全部书籍排序={ShelfSortField.Title}/降序 自定义排序独立={sortIndependent}");

        // ---- ⑥ 书籍归属子菜单与两种移除语义 ----
        var customBook = Shelf.Books.First(b => b.Book.Id == plainBook.Id);
        await Shelf.OpenBookMenuCommand.ExecuteAsync(customBook);
        await Task.Delay(180);
        bool bookMenuOk = Shelf.IsBookMenuOpen && ShelfView.BookMenuPopup.IsOpen
                          && Shelf.ShowRemoveFromCurrentShelf
                          && Shelf.RemoveFromCurrentShelfText == "移出「夜读」"
                          && ShelfView.RemoveFromCurrentShelfMenuItem.Visibility == Visibility.Visible
                          && Shelf.BookMenuShelves.Count == 1
                          && Shelf.BookMenuShelves[0].IsMember;
        Shelf.IsBookSubmenuOpen = true;
        await Task.Delay(180);
        bool submenuOk = Shelf.IsBookSubmenuOpen && ShelfView.BookSubmenuPopup.IsOpen
                         && Descendants<Button>(ShelfView.BookShelfList).Count() == 1;
        Snap(dir, "25g-shelf-book-submenu.png");
        SnapPopup(dir, "25g-shelf-book-menu-popup.png", ShelfView.BookMenuPopup);
        SnapPopup(dir, "25g-shelf-book-submenu-popup.png", ShelfView.BookSubmenuPopup);

        await Shelf.ToggleBookShelfCommand.ExecuteAsync(customId);
        await Task.Delay(200);
        int customCountAfterRemove = Shelf.Books.Count;
        var booksAfterRemove = await _library.GetShelfAsync();
        int libraryCountAfterRemove = booksAfterRemove.Count;
        bool removeOnlyMembership = libraryCountAfterRemove == 5
                                    && !await _library.IsBookInShelfAsync(customId, plainBook.Id)
                                    && booksAfterRemove.Single(b => b.Id == plainBook.Id).Progress is null
                                    && customCountAfterRemove == 1;

        await Shelf.SelectShelfAsync(null);
        await Task.Delay(150);
        var allBook = Shelf.Books.First(b => b.Book.Id == plainBook.Id);
        await Shelf.OpenBookMenuCommand.ExecuteAsync(allBook);
        await Task.Delay(180);
        bool allBooksMenu = Shelf.IsBookMenuOpen && !Shelf.ShowRemoveFromCurrentShelf
                            && ShelfView.RemoveFromCurrentShelfMenuItem.Visibility == Visibility.Collapsed
                            && ShelfView.DeleteBookMenuItem.Visibility == Visibility.Visible;
        Snap(dir, "25h-shelf-book-menu.png");

        Shelf.DeleteBookCommand.Execute(allBook);
        await WaitUntilAsync(() => _shell.IsConfirmVisible);
        string deleteBookTitle = _shell.ConfirmTitle;
        _shell.ConfirmCancelCommand.Execute(null);
        await Task.Delay(150);
        bool deleteBookCancelled = deleteBookTitle == $"从书库删除《{ShelfViewModel.DisplayTitle(plainBook.Title)}》？"
                                   && Shelf.PendingBookDeletion is null
                                   && (await _library.GetShelfAsync()).Count == 5;
        Shelf.ClosePopupsCommand.Execute(null);
        Add("⑥ 归属子菜单与两种移除", bookMenuOk && submenuOk && removeOnlyMembership && allBooksMenu && deleteBookCancelled,
            $"书籍菜单={bookMenuOk} 子菜单={submenuOk} 移出后书库={libraryCountAfterRemove}本 "
            + $"自定义书架={customCountAfterRemove}本 全部书籍菜单无移出={allBooksMenu} "
            + $"删除确认取消=\"{deleteBookTitle}\"");

        // ---- ⑦ 夜间主题与四主题分段对比度 ----
        SetThemeForProbe("夜间");
        await Task.Delay(400);
        Shelf.ToggleSortPopupCommand.Execute(null);
        await Task.Delay(200);
        SnapPopup(dir, "25j-shelf-sort-night-popup.png", ShelfView.SortPopup);
        Shelf.ClosePopupsCommand.Execute(null);
        Snap(dir, "25i-shelf-night.png");

        var ratios = new List<string>();
        bool contrastOk = true;
        foreach (var theme in Themes.ReaderThemes.All)
        {
            var selected = Blend(theme.Accent, theme.Surface2, theme.AccentSoftAlpha / 255.0);
            double textRatio = Contrast(theme.Text, selected);
            double borderRatio = Contrast(theme.Accent, theme.Surface2);
            contrastOk &= textRatio >= 4.5 && borderRatio >= 3.0;
            ratios.Add($"{theme.Name}:文{textRatio:0.0}/框{borderRatio:0.0}");
        }
        Add("⑦ 四主题排序分段对比度", contrastOk, string.Join(" ", ratios));
        SetThemeForProbe("纸白");
        await Task.Delay(250);

        // ---- ⑧ 连续右键不同书卡：菜单必须跟随当前卡片，不滞留上一次位置 ----
        await Shelf.SelectShelfAsync(null);
        await Task.Delay(180);
        var cards = Descendants<Button>(ShelfView.BookGrid)
            .Where(b => b.Tag is long).Take(2).ToList();
        bool placementOk = cards.Count == 2;
        var placements = new List<string>();
        foreach (var card in cards)
        {
            long bookId = (long)card.Tag;
            ShelfView.OpenBookMenuForProbe(card, Shelf.Books.First(b => b.Book.Id == bookId));
            await WaitUntilAsync(() => Shelf.IsBookMenuOpen && ShelfView.BookMenuPopup.IsOpen, 2000);
            await Task.Delay(150);
            var cardPos = card.PointToScreen(new Point(0, 0));
            var target = ShelfView.LastBookMenuOpenTarget;
            bool near = ReferenceEquals(target, card);
            placementOk &= near;
            string targetTag = target is Button tb ? tb.Tag?.ToString() ?? "?" : target?.GetType().Name ?? "null";
            placements.Add($"卡{card.Tag}:{cardPos.X:0},{cardPos.Y:0}->目标{targetTag}({near})");
        }
        Shelf.ClosePopupsCommand.Execute(null);
        Add("⑧ 连续右键菜单跟随当前卡片", placementOk, string.Join(" | ", placements));

        // ---- ⑧b 右键位置：菜单左上角精确对齐鼠标点击位置（无 8px 偏移） ----
        {
            var card0 = cards[0];
            long bookId0 = (long)card0.Tag;
            Point clickInCard = new Point(16, 16);
            ShelfView.OpenBookMenuForProbe(card0, Shelf.Books.First(b => b.Book.Id == bookId0), clickInCard);
            await WaitUntilAsync(() => Shelf.IsBookMenuOpen && ShelfView.BookMenuPopup.IsOpen, 2000);
            await Task.Delay(150);
            Point expected = card0.PointToScreen(clickInCard);
            Point? actual = ShelfView.BookMenuScreenTopLeft();
            bool posOk = actual is { } a && Math.Abs(a.X - expected.X) <= 2 && Math.Abs(a.Y - expected.Y) <= 2;
            Add("⑧b 书籍菜单左上角对齐鼠标点击位置", posOk,
                $"卡{card0.Tag} 期望={expected.X:0},{expected.Y:0} 实际={(actual is { } ax ? $"{ax.X:0},{ax.Y:0}" : "null")}");
            Shelf.ClosePopupsCommand.Execute(null);
        }

        // ---- ⑧c 标签右键管理菜单左上角同样对齐鼠标点击位置 ----
        {
            var customTab = Shelf.ShelfTabs.FirstOrDefault(t => t.Id is not null);
            var tabButton = customTab is null ? null : Descendants<Button>(ShelfView.ShelfTabStrip)
                .FirstOrDefault(b => Equals(b.Tag, customTab.Id));
            if (customTab is not null && tabButton is not null)
            {
                Point clickInTab = new Point(12, 10);
                ShelfView.OpenShelfMenuForProbe(tabButton, customTab, clickInTab);
                await WaitUntilAsync(() => Shelf.IsShelfMenuOpen && ShelfView.ShelfMenuPopup.IsOpen, 2000);
                await Task.Delay(150);
                Point expected = tabButton.PointToScreen(clickInTab);
                Point? actual = ShelfView.ShelfMenuScreenTopLeft();
                bool tabPosOk = actual is { } a && Math.Abs(a.X - expected.X) <= 2 && Math.Abs(a.Y - expected.Y) <= 2;
                Add("⑧c 书架管理菜单左上角对齐鼠标点击位置", tabPosOk,
                    $"标签={customTab.Name} 期望={expected.X:0},{expected.Y:0} 实际={(actual is { } ax ? $"{ax.X:0},{ax.Y:0}" : "null")}");
                Shelf.ClosePopupsCommand.Execute(null);
            }
        }

        // ---- ⑨ 菜单打开时直接右键另一张书卡：轻遮罩不能吞掉右键 ----
        if (cards.Count == 2)
        {
            long firstId = (long)cards[0].Tag, secondId = (long)cards[1].Tag;
            ShelfView.OpenBookMenuForProbe(cards[0], Shelf.Books.First(b => b.Book.Id == firstId));
            await WaitUntilAsync(() => Shelf.IsBookMenuOpen && ShelfView.BookMenuPopup.IsOpen, 2000);
            await Task.Delay(150);
            var center = cards[1].TransformToVisual(_window).Transform(new Point(cards[1].ActualWidth / 2, cards[1].ActualHeight / 2));
            var hit = _window.InputHitTest(center) as DependencyObject;
            var capturePoint = cards[1].TransformToVisual(ShelfView.ShelfPanel)
                .Transform(new Point(cards[1].ActualWidth / 2, cards[1].ActualHeight / 2));
            if (ReferenceEquals(hit, ShelfView.ShelfClickCapture))
                ShelfView.CaptureRightClickForProbe(capturePoint);
            await WaitUntilAsync(() => ReferenceEquals(ShelfView.LastBookMenuOpenTarget, cards[1]), 2000);
            await Task.Delay(150);
            bool switched = ReferenceEquals(ShelfView.LastBookMenuOpenTarget, cards[1]);
            Point expectedCapture = ShelfView.ShelfPanel.PointToScreen(capturePoint);
            Point? actualCapture = ShelfView.BookMenuScreenTopLeft();
            bool capturePosOk = actualCapture is { } a
                                && Math.Abs(a.X - expectedCapture.X) <= 2
                                && Math.Abs(a.Y - expectedCapture.Y) <= 2;
            string openTag = ShelfView.LastBookMenuOpenTarget is Button tb ? tb.Tag?.ToString() ?? "?" : "null";
            Add("⑨ 菜单打开时右键另一张书卡", switched && capturePosOk,
                $"命中={hit?.GetType().Name ?? "null"} 目标={openTag} 期望={secondId} "
                + $"点击={expectedCapture.X:0},{expectedCapture.Y:0} "
                + $"菜单={(actualCapture is { } ac ? $"{ac.X:0},{ac.Y:0}" : "null")}");
        }
        Shelf.ClosePopupsCommand.Execute(null);
        Shelf.ClosePopupsCommand.Execute(null);
        Shelf.CancelShelfNameDialogCommand.Execute(null);

        // ---- ⑩ 多书架单行折叠与「更多」弹层（v3.7.1） ----
        await Shelf.SelectShelfAsync(null);
        foreach (var old in await _library.ListShelvesAsync())
            await _library.DeleteShelfAsync(old.Id);
        var createdShelves = new List<long>();
        for (int i = 1; i <= 20; i++)
            createdShelves.Add((await _library.CreateShelfAsync($"测试书架{i:00}")).Id);
        await Shelf.RefreshAsync();
        await Task.Delay(250);
        _window.UpdateLayout();

        var visibleButtons = TabButtons(ShelfView.ShelfTabStrip);
        var moreButton = visibleButtons.FirstOrDefault(b => b.DataContext is not ShelfTabVm);
        double barHeight = ShelfView.ShelfTabBar.ActualHeight;
        int totalTabs = Shelf.ShelfTabs.Count;
        bool singleLine = moreButton is not null
                          && Math.Abs(barHeight - 34) < 0.5
                          && visibleButtons.Count < totalTabs
                          && RovingFocusOk(ShelfView.ShelfTabStrip);
        Snap(dir, "25k-shelf-many-tabs.png");

        // 走真实按钮点击路径（Click → OpenMoreShelves），而非直接调 OpenMoreShelvesForProbe
        moreButton?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Task.Delay(200);
        int moreItemsCount = ShelfView.MoreShelfList.Items.Count;
        string moreTitle = ShelfView.MoreShelvesTitle.Text;
        bool vmOpenAfter = Shelf.IsMoreShelvesOpen;
        bool popOpenAfter = ShelfView.MoreShelvesPopup.IsOpen;
        var capAfter = ShelfView.ShelfClickCapture.Visibility;
        bool moreOpen = Shelf.IsMoreShelvesOpen
                        && ShelfView.MoreShelvesPopup.IsOpen
                        && moreItemsCount == 20
                        && moreTitle == "全部书架（20）"
                        && ShelfView.ShelfClickCapture.Visibility == Visibility.Visible;
        Point? popTopLeft = ShelfView.MoreShelvesScreenTopLeft();
        double expectedPopRight = -1, expectedPopTop = -1, actualPopRight = -1;
        bool belowButton = false;
        if (moreButton is not null && popTopLeft is { } mp)
        {
            var moreDpi = VisualTreeHelper.GetDpi(moreButton);
            Point btnEnd = moreButton.PointToScreen(new Point(moreButton.ActualWidth, moreButton.ActualHeight));
            expectedPopRight = btnEnd.X;
            expectedPopTop = btnEnd.Y + 6 * moreDpi.DpiScaleY;
            actualPopRight = mp.X + 232 * moreDpi.DpiScaleX;
            belowButton = Math.Abs(actualPopRight - expectedPopRight) <= 2 * moreDpi.DpiScaleX
                          && Math.Abs(mp.Y - expectedPopTop) <= 2 * moreDpi.DpiScaleY;
        }
        SnapPopup(dir, "25l-shelf-more-popup.png", ShelfView.MoreShelvesPopup);

        Shelf.MoreShelfFilter = "07";
        await Task.Delay(150);
        bool filtered = ShelfView.MoreShelfList.Items.Count == 1
                        && ShelfView.MoreShelvesTitle.Text == "全部书架 · 命中 1 / 20";

        long targetId = createdShelves[6];
        Shelf.SelectShelfTabCommand.Execute(Shelf.ShelfTabs.First(t => t.Id == targetId));
        await WaitUntilAsync(() => Shelf.CurrentShelfId == targetId && !Shelf.IsMoreShelvesOpen, 2000);
        await Task.Delay(200);
        _window.UpdateLayout();
        bool switchedMore = Shelf.CurrentShelfId == targetId
                            && TabButtons(ShelfView.ShelfTabStrip).Any(b => Equals(b.Tag, targetId))
                            && RovingFocusOk(ShelfView.ShelfTabStrip)
                            && Math.Abs(ShelfView.ShelfTabBar.ActualHeight - 34) < 0.5;
        Snap(dir, "25m-shelf-many-current.png");

        // ---- ⑩b 窗口位置 / 尺寸变化后「更多」弹层仍锚定按钮下方且不越过工作区 ----
        {
            double origLeft = _window.Left, origTop = _window.Top;
            double origWidth = _window.Width, origHeight = _window.Height;
            _window.Left = 120; _window.Top = 60;
            _window.Width = 1080; _window.Height = 720;
            await Task.Delay(300);
            _window.UpdateLayout();
            var movedMoreButton = TabButtons(ShelfView.ShelfTabStrip)
                .FirstOrDefault(b => b.DataContext is not ShelfTabVm);
            movedMoreButton?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await WaitUntilAsync(() => Shelf.IsMoreShelvesOpen && ShelfView.MoreShelvesPopup.IsOpen, 2000);
            await Task.Delay(250);
            Point? movedPop = ShelfView.MoreShelvesScreenTopLeft();
            bool movedBelow = false;
            string movedInfo = "no-button";
            if (movedMoreButton is not null && movedPop is { } mpa)
            {
                var mdpi = VisualTreeHelper.GetDpi(movedMoreButton);
                Point mEnd = movedMoreButton.PointToScreen(
                    new Point(movedMoreButton.ActualWidth, movedMoreButton.ActualHeight));
                double mRight = mpa.X + 232 * mdpi.DpiScaleX;
                double mTop = mEnd.Y + 6 * mdpi.DpiScaleY;
                double workBottom = SystemParameters.WorkArea.Bottom * mdpi.DpiScaleY;
                double popBottom = mpa.Y + ShelfView.MoreShelvesPopup.Child!.RenderSize.Height * mdpi.DpiScaleY;
                movedBelow = Math.Abs(mRight - mEnd.X) <= 2 * mdpi.DpiScaleX
                             && Math.Abs(mpa.Y - mTop) <= 2 * mdpi.DpiScaleY
                             && popBottom <= workBottom;
                movedInfo = $"按钮右={mEnd.X:0} 弹层右={mRight:0} 期望顶={mTop:0} 实际顶={mpa.Y:0} "
                            + $"弹层底={popBottom:0} 工作区底={workBottom:0}";
            }
            Add("⑩b 窗口位置变化后更多弹层仍锚定按钮下方", movedBelow, movedInfo);
            _window.Left = origLeft; _window.Top = origTop;
            _window.Width = origWidth; _window.Height = origHeight;
            await Task.Delay(200);
            bool closedOnWindowMove = !Shelf.IsMoreShelvesOpen && !ShelfView.MoreShelvesPopup.IsOpen;
            Add("⑩c 移动或缩放窗口时自动关闭更多弹层", closedOnWindowMove,
                $"IsMoreShelvesOpen={Shelf.IsMoreShelvesOpen} Popup.IsOpen={ShelfView.MoreShelvesPopup.IsOpen}");
        }

        // ---- ⑬ 固定高度 + 内部滚动条 + 批量删除书架 ----
        {
            _shell.ConfirmCancelCommand.Execute(null);
            await Task.Delay(100);
            var moreBtn = TabButtons(ShelfView.ShelfTabStrip)
                .FirstOrDefault(b => b.DataContext is not ShelfTabVm);
            moreBtn?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await WaitUntilAsync(() => Shelf.IsMoreShelvesOpen && ShelfView.MoreShelvesPopup.IsOpen, 2000);
            await Task.Delay(200);
            double popHeightDip = ShelfView.MoreShelvesPopup.Child!.RenderSize.Height;
            bool fixedHeight = Math.Abs(popHeightDip - 320) <= 1
                               && ShelfView.MoreShelfScroll.ExtentHeight > ShelfView.MoreShelfScroll.ViewportHeight;
            SnapPopup(dir, "25o-shelf-more-fixed.png", ShelfView.MoreShelvesPopup);

            Shelf.ToggleMoreShelvesBatchModeCommand.Execute(null);
            await Task.Delay(150);
            var batchItems = Descendants<Button>(ShelfView.MoreShelfList)
                .Where(b => b.DataContext is ShelfTabVm { IsAllBooks: false }).ToList();
            int beforeShelves = (await _library.ListShelvesAsync()).Count;
            int beforeBooks = (await _library.GetShelfAsync()).Count;
            batchItems[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            batchItems[1].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(120);
            bool batchSelected = Shelf.IsMoreShelvesBatchMode
                                 && Shelf.BatchSelectedCount == 2
                                 && Shelf.BatchDeleteText == "删除所选（2）";
            SnapPopup(dir, "25p-shelf-more-batch.png", ShelfView.MoreShelvesPopup);

            Shelf.DeleteSelectedShelvesCommand.Execute(null);
            await WaitUntilAsync(() => _shell.IsConfirmVisible, 2000);
            bool popupClosedOnConfirm = !Shelf.IsMoreShelvesOpen && !ShelfView.MoreShelvesPopup.IsOpen;
            string batchConfirmTitle = _shell.ConfirmTitle;
            _shell.ConfirmOkCommand.Execute(null);
            if (Shelf.PendingBatchDeletion is { } pendingBatch) await pendingBatch;
            await Task.Delay(150);
            int afterShelves = (await _library.ListShelvesAsync()).Count;
            int afterBooks = (await _library.GetShelfAsync()).Count;
            bool batchDeleted = popupClosedOnConfirm
                                && batchConfirmTitle == "删除选中的 2 个书架？"
                                && afterShelves == beforeShelves - 2
                                && afterBooks == beforeBooks
                                && !Shelf.IsMoreShelvesBatchMode;
            Add("⑬ 更多弹层固定高度滚动与批量删除书架", fixedHeight && batchSelected && batchDeleted,
                $"固定高={fixedHeight}({popHeightDip:0}px,内容={ShelfView.MoreShelfScroll.ExtentHeight:0}/视口={ShelfView.MoreShelfScroll.ViewportHeight:0}) "
                + $"勾选={batchSelected}({Shelf.BatchSelectedCount}) "
                + $"删除={batchDeleted}({beforeShelves}→{afterShelves}架,书{beforeBooks}→{afterBooks}本,确认=\"{batchConfirmTitle}\")");
        }

        var remainingShelfIds = (await _library.ListShelvesAsync()).Select(s => s.Id).ToHashSet();
        foreach (long id in createdShelves.Where(remainingShelfIds.Contains))
            await _library.DeleteShelfAsync(id);
        await Shelf.SelectShelfAsync(null);
        await Shelf.RefreshAsync();
        await Task.Delay(150);
        Add("⑩ 多书架单行折叠与更多弹层", singleLine && moreOpen && belowButton && filtered && switchedMore,
            $"单行={singleLine} 高={barHeight:0} 可见={visibleButtons.Count}/{totalTabs} "
            + $"弹层={moreOpen}(vm={vmOpenAfter}/pop={popOpenAfter}/"
            + $"cap={capAfter}/{moreItemsCount}项,标题=\"{moreTitle}\") "
            + $"按钮下方={belowButton}(按钮右={expectedPopRight:0},期望顶={expectedPopTop:0},"
            + $"弹层右={actualPopRight:0},实际顶={(popTopLeft is { } p ? p.Y : -1):0}) "
            + $"搜索={filtered} 切换={switchedMore}");

        // ---- ⑪ 夜间 + 窄宽 + 自定义书架标题行：左边距一致、不横向偏移、⋯ 图标清晰 ----
        SetThemeForProbe("夜间");
        _window.Width = 760;
        await Task.Delay(250);
        var narrow = await _library.CreateShelfAsync("测试1");
        await Shelf.SelectShelfAsync(narrow.Id);
        await Task.Delay(250);
        _window.UpdateLayout();
        var sv = Descendants<ScrollViewer>(ShelfView)
            .FirstOrDefault(s => s.VerticalScrollBarVisibility == ScrollBarVisibility.Auto);
        var titlePos = ShelfView.CurrentShelfTitle.TransformToVisual(_window).Transform(new Point(0, 0));
        var barPos = ShelfView.ShelfTabBar.TransformToVisual(_window).Transform(new Point(0, 0));
        var moreIcon = Descendants<System.Windows.Shapes.Path>(ShelfView.ShelfMoreButton).FirstOrDefault();
        bool nightTitleOk = sv is not null
                            && Math.Abs(sv.HorizontalOffset) < 0.5
                            && Math.Abs(titlePos.X - 40) < 0.5
                            && Math.Abs(titlePos.X - barPos.X) < 0.5
                            && ShelfView.CurrentShelfTitle.Text == "测试1"
                            && moreIcon is not null
                            && moreIcon.StrokeThickness >= 2.4
                            && Brush(moreIcon.Stroke) == Brush(Settings.Theme.ForegroundBrush);
        Add("⑪ 夜间窄宽自定义书架标题行对齐与 ⋯ 可见性", nightTitleOk,
            $"水平偏移={sv?.HorizontalOffset:0} 标题X={titlePos.X:0} 切换条X={barPos.X:0} "
            + $"标题=\"{ShelfView.CurrentShelfTitle.Text}\" ⋯描边={moreIcon?.StrokeThickness:0.0} "
            + $"⋯色={Brush(moreIcon?.Stroke)} 主题文字={Brush(Settings.Theme.ForegroundBrush)}");

        Snap(dir, "25n-shelf-night-narrow-title.png");

        var titleCenter = ShelfView.CurrentShelfTitle.TransformToVisual(_window)
            .Transform(new Point(0, ShelfView.CurrentShelfTitle.ActualHeight / 2.0)).Y;
        var countCenter = ShelfView.ShelfCount.TransformToVisual(_window)
            .Transform(new Point(0, ShelfView.ShelfCount.ActualHeight / 2.0)).Y;
        var moreCenter = ShelfView.ShelfMoreButton.TransformToVisual(_window)
            .Transform(new Point(0, ShelfView.ShelfMoreButton.ActualHeight / 2.0)).Y;
        bool alignOk = Math.Abs(titleCenter - countCenter) <= 2
                       && Math.Abs(titleCenter - moreCenter) <= 2
                       && Math.Abs(countCenter - moreCenter) <= 2;
        Add("⑫ 书架名 / 书本数 / 管理按钮垂直居中对齐", alignOk,
            $"书名中心Y={titleCenter:0.0} 数量中心Y={countCenter:0.0} 管理中心Y={moreCenter:0.0} "
            + $"最大差={Math.Max(Math.Abs(titleCenter - countCenter), Math.Max(Math.Abs(titleCenter - moreCenter), Math.Abs(countCenter - moreCenter))):0.0}px");
        await _library.DeleteShelfAsync(narrow.Id);
        await Shelf.SelectShelfAsync(null);
        _window.Width = 1180;
        SetThemeForProbe("纸白");
        await Task.Delay(200);

        // ---- ⑭ 方案 A 常驻入口：不满一排显示「管理书架」，同样可打开弹层并批量删除 ----
        {
            await _library.CreateShelfAsync("管理测试甲");
            await _library.CreateShelfAsync("管理测试乙");
            await Shelf.RefreshAsync();
            await Task.Delay(220);
            _window.UpdateLayout();

            var tabsNow = TabButtons(ShelfView.ShelfTabStrip);
            int tabsBefore = tabsNow.Count, shelfTabsBefore = Shelf.ShelfTabs.Count;
            var manageBtn = tabsNow.FirstOrDefault(b => b.DataContext is not ShelfTabVm);
            string manageName = manageBtn is not null ? AutomationProperties.GetName(manageBtn) : "";
            string? manageText = (manageBtn?.Content as StackPanel)?
                .Children.OfType<TextBlock>().FirstOrDefault()?.Text;
            bool manageVisible = manageBtn is not null
                                 && manageText == "管理书架"
                                 && manageName == "管理书架（全部自定义书架，可批量删除）"
                                 && tabsBefore == shelfTabsBefore + 1
                                 && Math.Abs(ShelfView.ShelfTabBar.ActualHeight - 34) < 0.5;
            Snap(dir, "25q-shelf-manage-bar.png");

            manageBtn?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await WaitUntilAsync(() => Shelf.IsMoreShelvesOpen && ShelfView.MoreShelvesPopup.IsOpen, 2000);
            await Task.Delay(150);
            int manageItemsCount = ShelfView.MoreShelfList.Items.Count;
            bool manageOpen = Shelf.IsMoreShelvesOpen && manageItemsCount == 2;
            SnapPopup(dir, "25q-shelf-manage-popup.png", ShelfView.MoreShelvesPopup);

            Shelf.ToggleMoreShelvesBatchModeCommand.Execute(null);
            await Task.Delay(120);
            var batchItems = Descendants<Button>(ShelfView.MoreShelfList)
                .Where(b => b.DataContext is ShelfTabVm { IsAllBooks: false }).ToList();
            batchItems[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            batchItems[1].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Shelf.DeleteSelectedShelvesCommand.Execute(null);
            await WaitUntilAsync(() => _shell.IsConfirmVisible, 2000);
            bool managePopupClosed = !Shelf.IsMoreShelvesOpen && !ShelfView.MoreShelvesPopup.IsOpen;
            string manageDeleteTitle = _shell.ConfirmTitle;
            _shell.ConfirmOkCommand.Execute(null);
            if (Shelf.PendingBatchDeletion is { } pendingManage) await pendingManage;
            await Task.Delay(180);
            _window.UpdateLayout();
            int afterManageDelete = (await _library.ListShelvesAsync()).Count;
            var afterBtn = TabButtons(ShelfView.ShelfTabStrip)
                .FirstOrDefault(b => b.DataContext is not ShelfTabVm);
            bool manageDeleted = managePopupClosed
                                 && manageDeleteTitle == "删除选中的 2 个书架？"
                                 && afterManageDelete == 0
                                 && afterBtn is not null
                                 && AutomationProperties.GetName(afterBtn) == "管理书架（全部自定义书架，可批量删除）";
            Add("⑭ 不满一排常驻管理入口与批量删除", manageVisible && manageOpen && manageDeleted,
                $"入口={manageVisible}({manageText}/{manageName},可见={tabsBefore}/{shelfTabsBefore}) "
                + $"弹层={manageOpen}({manageItemsCount}项) "
                + $"删除={manageDeleted}(确认=\"{manageDeleteTitle}\",剩余{afterManageDelete}架)");
        }

        // ---- ⑯ 拖动单本加入书架与长按多选分离 ----
        {
            var dragFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var pressDown = typeof(ShelfView).GetMethod("OnBookCardPressDown", dragFlags)!;
            async Task LongPressAsync(Button card, int holdMs)
            {
                pressDown.Invoke(ShelfView, [card, new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
                    Source = card,
                }]);
                await Task.Delay(holdMs);
                card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
                    Source = card,
                });
                card.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await Task.Delay(80);
            }

            Shelf.ClosePopupsCommand.Execute(null);
            await Shelf.SelectShelfAsync(null);
            await Shelf.RefreshAsync();
            await Task.Delay(150);
            _window.UpdateLayout();

            long bookA = Shelf.Books[0].Book.Id, bookB = Shelf.Books[1].Book.Id;
            var dropA = await _library.CreateShelfAsync("拖放甲");
            var dropB = await _library.CreateShelfAsync("拖放乙");
            await Shelf.RefreshAsync();
            await Task.Delay(150);
            _window.UpdateLayout();
            Button FindDropTab(long id) => ShelfView.ShelfTabStrip.Children.OfType<Button>()
                .First(b => Equals(b.Tag, id));

            // 1. 单本拖放：仅加入被拖那本，不进入多选
            ShelfView.DropBookOnTabForProbe(FindDropTab(dropA.Id), bookA);
            if (Shelf.PendingSingleBookDrop is { } drop1) await drop1;
            await Task.Delay(100);
            bool singleDrop = (await _library.GetShelfIdsForBookAsync(bookA)).Contains(dropA.Id)
                              && !(await _library.GetShelfIdsForBookAsync(bookB)).Contains(dropA.Id)
                              && !Shelf.IsBookBatchMode
                              && _shell.ToastMessage.Contains("已将《");

            // 2. 连续第二次单本拖放（回归「拖后无法再拖」）
            ShelfView.DropBookOnTabForProbe(FindDropTab(dropB.Id), bookB);
            if (Shelf.PendingSingleBookDrop is { } drop2) await drop2;
            await Task.Delay(100);
            bool secondDrop = (await _library.GetShelfIdsForBookAsync(bookB)).Contains(dropB.Id)
                              && !Shelf.IsBookBatchMode;

            // 3. 长按 380ms（阈值 350ms）进入多选并默认勾选长按书
            var pressCard = Descendants<Button>(ShelfView.BookGrid).First();
            await LongPressAsync(pressCard, 380);
            bool longBatch = Shelf.IsBookBatchMode && Shelf.BookBatchSelectedCount == 1
                             && Shelf.Books[0].IsBatchSelected;
            Shelf.ToggleBookBatchSelectionCommand.Execute(Shelf.Books[1]);
            bool twoSelected = Shelf.BookBatchSelectedCount == 2;
            long selectedA = Shelf.Books[0].Book.Id, selectedB = Shelf.Books[1].Book.Id;

            // 4. 多选态内拖动：全部已勾选书籍一起加入目标书架，完成后自动退出多选并清空勾选
            var dropC = await _library.CreateShelfAsync("拖放丙");
            await Shelf.RefreshAsync();
            await Task.Delay(150);
            _window.UpdateLayout();
            ShelfView.DropBookOnTabForProbe(FindDropTab(dropC.Id), selectedA, includeBatchSelection: true);
            if (Shelf.PendingSingleBookDrop is { } drop3) await drop3;
            await Task.Delay(100);
            bool batchDrag = (await _library.GetShelfIdsForBookAsync(selectedA)).Contains(dropC.Id)
                             && (await _library.GetShelfIdsForBookAsync(selectedB)).Contains(dropC.Id)
                             && !Shelf.IsBookBatchMode && Shelf.BookBatchSelectedCount == 0
                             && ShelfView.BookBatchBar.Visibility == Visibility.Collapsed
                             && _shell.ToastMessage.Contains("已将 2 本书加入");

            // 5. 退出多选后仍可继续拖到折叠区入口：明确降级提示
            var moreEntry = (Button)typeof(ShelfView).GetField("_moreShelvesButton", dragFlags)!.GetValue(ShelfView)!;
            ShelfView.DropBookOnTabForProbe(moreEntry, bookA);
            bool collapsedHint = _shell.ToastMessage == "折叠的书架请在「复制到书架」中选择";

            foreach (var s in new[] { dropA, dropB, dropC })
                await _library.DeleteShelfAsync(s.Id);
            await Shelf.RefreshAsync();
            await Task.Delay(100);
            Add("⑯ 拖放与长按多选分离（多选拖全部后退出）",
                singleDrop && secondDrop && longBatch && twoSelected && batchDrag && collapsedHint,
                $"单本={singleDrop} 连续={secondDrop} 长按={longBatch} 勾选={twoSelected} "
                + $"多选拖全部并退出={batchDrag}(模式={Shelf.IsBookBatchMode},已选={Shelf.BookBatchSelectedCount}) "
                + $"折叠提示={collapsedHint}");
        }

        // ---- ⑰ 长按触发滚动条从无到有时不闪动（浮层滚动条不占布局宽度） ----
        {
            Shelf.ClosePopupsCommand.Execute(null);
            Shelf.ExitBookBatchModeCommand.Execute(null);
            await Shelf.RefreshAsync();
            await Task.Delay(150);
            double originalH = _window.Height;
            // 增高窗口直到无垂直滚动条，再略降 20px：使进多选（底部留白 +48）后刚好出现滚动条
            for (int i = 0; i < 40
                 && ShelfView.ShelfScrollViewer.ComputedVerticalScrollBarVisibility == Visibility.Visible; i++)
            {
                _window.Height += 20;
                await Task.Delay(40);
                _window.UpdateLayout();
            }
            _window.Height = Math.Max(760, _window.Height - 20);
            await Task.Delay(120);
            _window.UpdateLayout();
            var visBefore = ShelfView.ShelfScrollViewer.ComputedVerticalScrollBarVisibility;
            double vwBefore = ShelfView.ShelfScrollViewer.ViewportWidth;
            double bodyWBefore = ShelfView.ShelfBody.ActualWidth;
            double gridWBefore = ShelfView.BookGrid.ActualWidth;

            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var pressDown = typeof(ShelfView).GetMethod("OnBookCardPressDown", flags)!;
            var card = Descendants<Button>(ShelfView.BookGrid).First();
            pressDown.Invoke(ShelfView, [card, new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
                Source = card,
            }]);
            await Task.Delay(380);
            card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
                Source = card,
            });
            await Task.Delay(120);
            var visAfter = ShelfView.ShelfScrollViewer.ComputedVerticalScrollBarVisibility;
            double vwAfter = ShelfView.ShelfScrollViewer.ViewportWidth;
            double bodyWAfter = ShelfView.ShelfBody.ActualWidth;
            double gridWAfter = ShelfView.BookGrid.ActualWidth;
            bool scrollbarAppeared = visBefore != Visibility.Visible && visAfter == Visibility.Visible;
            bool stable = Math.Abs(vwAfter - vwBefore) < 0.5
                          && Math.Abs(bodyWAfter - bodyWBefore) < 0.5
                          && Math.Abs(gridWAfter - gridWBefore) < 0.5;
            Add("⑰ 长按触发滚动条出现不闪动", scrollbarAppeared && stable,
                $"滚动条={visBefore}→{visAfter} 宽度={vwBefore:F0}→{vwAfter:F0}/"
                + $"{bodyWBefore:F0}→{bodyWAfter:F0}/{gridWBefore:F0}→{gridWAfter:F0} 窗高={_window.Height:F0}");
            Shelf.ExitBookBatchModeCommand.Execute(null);
            _window.Height = originalH;
            await Task.Delay(150);
        }

        // ---- ⑮ 长按书籍启动多选：批量复制多目标 / 移出本书架 / 从书库删除，完成后自动退出 ----
        {
            // 走真实按钮入口（ButtonAutomationPeer.Invoke 会执行 Command），而不是只转发 ClickEvent
            static void Invoke(Button button)
                => ((System.Windows.Automation.Provider.IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
            // 长按手势：把 MouseButtonEventArgs 投递到 ShelfView 的真实长按处理器，保持 520ms 按住时长
            var pressFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var pressDownMethod = typeof(ShelfView).GetMethod("OnBookCardPressDown", pressFlags)!;
            async Task PressCardAsync(Button card)
            {
                var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
                    Source = card,
                };
                pressDownMethod.Invoke(ShelfView, [card, down]);
                await Task.Delay(520);
                card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
                    Source = card,
                });
                // 真实 Button 在长按松手时仍会发一次 Click，必须被抑制而不能反选默认勾选的书
                card.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await Task.Delay(120);
            }
            Shelf.ClosePopupsCommand.Execute(null);
            await Task.Delay(100);
            var copyA = await _library.CreateShelfAsync("批量目标甲");
            var copyB = await _library.CreateShelfAsync("批量目标乙");
            var hostC = await _library.CreateShelfAsync("归属宿主");
            await Shelf.RefreshAsync();
            long bookA = Shelf.Books[0].Book.Id, bookB = Shelf.Books[1].Book.Id;
            await _library.AddBookToShelfAsync(hostC.Id, bookA);
            await _library.AddBookToShelfAsync(hostC.Id, bookB);
            await _library.AddBookToShelfAsync(copyA.Id, bookA); // 已存在，复制时应幂等跳过
            await Shelf.RefreshAsync();
            await Task.Delay(200);
            _window.UpdateLayout();

            // 长按首张书卡 520ms（真实 PreviewMouseLeftButtonDown → DispatcherTimer → Tick）
            // 同时采样布局宽度：浮层滚动条出现不得改变视口 / 主体 / 书卡容器宽度（否则会重排闪动）
            double vwBefore = ShelfView.ShelfScrollViewer.ViewportWidth;
            double bodyWBefore = ShelfView.ShelfBody.ActualWidth;
            double gridWBefore = ShelfView.BookGrid.ActualWidth;
            var firstCard = Descendants<Button>(ShelfView.BookGrid).First();
            await PressCardAsync(firstCard);
            double vwAfter = ShelfView.ShelfScrollViewer.ViewportWidth;
            double bodyWAfter = ShelfView.ShelfBody.ActualWidth;
            double gridWAfter = ShelfView.BookGrid.ActualWidth;
            bool noLayoutShift = Math.Abs(vwAfter - vwBefore) < 0.5
                                 && Math.Abs(bodyWAfter - bodyWBefore) < 0.5
                                 && Math.Abs(gridWAfter - gridWBefore) < 0.5;
            bool longPressStarted = Shelf.IsBookBatchMode
                                    && Shelf.BookBatchSelectedCount == 1
                                    && Shelf.Books[0].IsBatchSelected
                                    && ShelfView.BookBatchBar.Visibility == Visibility.Visible
                                    && !Reader.IsBookOpen;
            string longPressDetail = $"已选 {Shelf.BookBatchSelectedCount} 本(长按书选中={Shelf.Books[0].IsBatchSelected})/阅读={Reader.IsBookOpen}";
            string layoutDetail = $"视口={vwBefore:F0}→{vwAfter:F0},主体={bodyWBefore:F0}→{bodyWAfter:F0},书卡区={gridWBefore:F0}→{gridWAfter:F0},"
                                  + $"滚动条={ShelfView.ShelfScrollViewer.ComputedVerticalScrollBarVisibility}";
            Snap(dir, "25r-shelf-book-batch.png");

            Shelf.ToggleBookBatchSelectionCommand.Execute(Shelf.Books[1]);
            bool multiSelected = Shelf.BookBatchSelectedCount == 2
                                 && Shelf.Books.Count(b => b.IsBatchSelected) == 2
                                 && Shelf.BookBatchCountText == "已选 2 本"
                                 && !Shelf.CanRemoveSelectedBooks;

            // 走真实按钮打开复制目标弹层，一次勾选 2 个目标
            Invoke(ShelfView.BookBatchCopy);
            await WaitUntilAsync(() => Shelf.IsCopyTargetOpen && ShelfView.CopyTargetPopup.IsOpen, 2000);
            await Task.Delay(160);
            var targetRows = Descendants<Button>(ShelfView.CopyTargetList)
                .Where(b => b.DataContext is ShelfTabVm { IsAllBooks: false }).ToList();
            Invoke(targetRows[0]);
            Invoke(targetRows[1]);
            await Task.Delay(100);
            bool targetsChosen = Shelf.CopyTargetSelectedCount == 2
                                 && Shelf.CopyTargetConfirmText == "复制（2 本）";
            string targetDetail = $"已选 {Shelf.CopyTargetSelectedCount} 个";
            SnapPopup(dir, "25r-shelf-copy-target.png", ShelfView.CopyTargetPopup);

            // 校核复制弹层锚点：右边缘对齐「复制到书架」按钮、下方或上方 6px，且不超出工作区
            var copyBtn = ShelfView.BookBatchCopy;
            var copyPop = (FrameworkElement)ShelfView.CopyTargetPopup.Child;
            var copyDpi = VisualTreeHelper.GetDpi(copyBtn);
            var btnScreen = copyBtn.PointToScreen(new Point(0, 0));
            DependencyObject popRoot = copyPop;
            while (VisualTreeHelper.GetParent(popRoot) is { } parentNode) popRoot = parentNode;
            var popScreen = ((Visual)popRoot).PointToScreen(new Point(0, 0));
            double rightOffset = (popScreen.X + copyPop.ActualWidth * copyDpi.DpiScaleX)
                                 - (btnScreen.X + copyBtn.ActualWidth * copyDpi.DpiScaleX);
            double belowGap = (popScreen.Y - (btnScreen.Y + copyBtn.ActualHeight * copyDpi.DpiScaleY)) / copyDpi.DpiScaleY;
            double aboveGap = (btnScreen.Y - (popScreen.Y + copyPop.ActualHeight * copyDpi.DpiScaleY)) / copyDpi.DpiScaleY;
            bool copyPopupAligned = Math.Abs(rightOffset) <= 1.5 * copyDpi.DpiScaleX
                                    && (Math.Abs(belowGap - 6) < 1.5 || Math.Abs(aboveGap - 6) < 1.5)
                                    && popScreen.Y >= 0
                                    && popScreen.Y + copyPop.ActualHeight * copyDpi.DpiScaleY
                                       <= SystemParameters.WorkArea.Bottom * copyDpi.DpiScaleY;
            string copyPopupDetail = $"右偏={rightOffset / copyDpi.DpiScaleX:F1}px,下距={belowGap:F1}/上距={aboveGap:F1} "
                                     + $"btn=({btnScreen.X:F0},{btnScreen.Y:F0},{copyBtn.ActualWidth:F0}x{copyBtn.ActualHeight:F0}) "
                                     + $"pop=({popScreen.X:F0},{popScreen.Y:F0},{copyPop.ActualWidth:F0}x{copyPop.ActualHeight:F0}) "
                                     + $"dpi={copyDpi.DpiScaleX:F2} workBot={SystemParameters.WorkArea.Bottom:F0}";

            Invoke(ShelfView.CopyTargetOk);
            if (Shelf.PendingBookBatchCopy is { } pendingCopy) await pendingCopy;
            await Task.Delay(150);
            bool copyDone = !Shelf.IsBookBatchMode && !Shelf.IsCopyTargetOpen
                            && Shelf.BookBatchSelectedCount == 0
                            && (await _library.GetShelfIdsForBookAsync(bookB)).Contains(copyA.Id)
                            && (await _library.GetShelfIdsForBookAsync(bookB)).Contains(copyB.Id)
                            && _shell.ToastMessage.Contains("跳过 1 项已存在");
            int booksAfterCopy = (await _library.GetShelfAsync()).Count;

            // 矮窗口：底部空间不足时复制弹层应翻到按钮上方 6px，右边缘仍与按钮对齐
            double originalWindowHeight = _window.Height;
            _window.Height = 700;
            await Task.Delay(150);
            _window.UpdateLayout();
            var flipCard = Descendants<Button>(ShelfView.BookGrid).First();
            await PressCardAsync(flipCard);
            Invoke(ShelfView.BookBatchCopy);
            await WaitUntilAsync(() => Shelf.IsCopyTargetOpen && ShelfView.CopyTargetPopup.IsOpen, 2000);
            await Task.Delay(120);
            var flipBtn = ShelfView.BookBatchCopy;
            var flipPop = (FrameworkElement)ShelfView.CopyTargetPopup.Child;
            var flipDpi = VisualTreeHelper.GetDpi(flipBtn);
            var flipBtnScreen = flipBtn.PointToScreen(new Point(0, 0));
            DependencyObject flipRoot = flipPop;
            while (VisualTreeHelper.GetParent(flipRoot) is { } parentFlip) flipRoot = parentFlip;
            var flipPopScreen = ((Visual)flipRoot).PointToScreen(new Point(0, 0));
            double flipRight = (flipPopScreen.X + flipPop.ActualWidth * flipDpi.DpiScaleX)
                               - (flipBtnScreen.X + flipBtn.ActualWidth * flipDpi.DpiScaleX);
            double flipBelow = (flipPopScreen.Y - (flipBtnScreen.Y + flipBtn.ActualHeight * flipDpi.DpiScaleY)) / flipDpi.DpiScaleY;
            double flipAbove = (flipBtnScreen.Y - (flipPopScreen.Y + flipPop.ActualHeight * flipDpi.DpiScaleY)) / flipDpi.DpiScaleY;
            bool flipAligned = Math.Abs(flipRight) <= 1.5 * flipDpi.DpiScaleX
                               && (Math.Abs(flipBelow - 6) < 1.5 || Math.Abs(flipAbove - 6) < 1.5)
                               && flipPopScreen.Y >= 0
                               && flipPopScreen.Y + flipPop.ActualHeight * flipDpi.DpiScaleY
                                  <= SystemParameters.WorkArea.Bottom * flipDpi.DpiScaleY;
            SnapPopup(dir, "25r-shelf-copy-target-flip.png", ShelfView.CopyTargetPopup);
            Shelf.ExitBookBatchModeCommand.Execute(null);
            _window.Height = originalWindowHeight;
            await Task.Delay(150);
            _window.UpdateLayout();

            // 切到归属宿主书架，长按多选后「移出本书架」
            await Shelf.SelectShelfAsync(hostC.Id);
            await Task.Delay(200);
            _window.UpdateLayout();
            var hostCard = Descendants<Button>(ShelfView.BookGrid).First();
            await PressCardAsync(hostCard);
            Shelf.ToggleSelectAllVisibleBooksCommand.Execute(null);
            bool removeReady = Shelf.IsBookBatchMode && Shelf.BookBatchSelectedCount == 2
                               && Shelf.BookBatchRemoveText == "移出「归属宿主」"
                               && ShelfView.BookBatchRemove.IsEnabled;
            Invoke(ShelfView.BookBatchRemove);
            if (Shelf.PendingBookBatchRemoval is { } pendingRemove) await pendingRemove;
            await Task.Delay(150);
            bool removeDone = !Shelf.IsBookBatchMode && Shelf.Books.Count == 0
                              && (await _library.GetShelfAsync()).Count == booksAfterCopy;

            // 回到全部书籍，长按多选后「从书库删除…」，取消确认保留多选态，再确认删除
            await Shelf.SelectShelfAsync(null);
            await Task.Delay(200);
            _window.UpdateLayout();
            var deleteCard = Descendants<Button>(ShelfView.BookGrid).First();
            await PressCardAsync(deleteCard);
            Shelf.ToggleBookBatchSelectionCommand.Execute(Shelf.Books[1]);
            Invoke(ShelfView.BookBatchDelete);
            await WaitUntilAsync(() => _shell.IsConfirmVisible, 2000);
            string batchDeleteTitle = _shell.ConfirmTitle;
            _shell.ConfirmCancelCommand.Execute(null);
            await Task.Delay(100);
            bool cancelKeepsMode = Shelf.IsBookBatchMode && Shelf.BookBatchSelectedCount == 2;
            Invoke(ShelfView.BookBatchDelete);
            await WaitUntilAsync(() => _shell.IsConfirmVisible, 2000);
            _shell.ConfirmOkCommand.Execute(null);
            if (Shelf.PendingBookBatchDeletion is { } pendingBookBatchDelete) await pendingBookBatchDelete;
            await Task.Delay(150);
            bool deleteDone = batchDeleteTitle == "从书库删除选中的 2 本书？"
                              && cancelKeepsMode && !Shelf.IsBookBatchMode
                              && (await _library.GetShelfAsync()).Count == booksAfterCopy - 2
                              && _shell.ToastMessage.Contains("已从书库删除 2 本书");

            foreach (var s in new[] { copyA, copyB, hostC })
                await _library.DeleteShelfAsync(s.Id);
            await Shelf.RefreshAsync();
            Add("⑮ 长按启动书籍多选与批量复制移出删除",
                longPressStarted && noLayoutShift && multiSelected && targetsChosen && copyPopupAligned && flipAligned && copyDone
                && removeReady && removeDone && deleteDone,
                $"长按={longPressStarted}({longPressDetail}) "
                + $"无闪动={noLayoutShift}({layoutDetail}) "
                + $"多选={multiSelected} 目标={targetsChosen}({targetDetail},定位={copyPopupAligned}:{copyPopupDetail}) "
                + $"矮窗={flipAligned}(右偏={flipRight / flipDpi.DpiScaleX:F1}px,下距={flipBelow:F1}/上距={flipAbove:F1},窗高={originalWindowHeight:F0}) "
                + $"复制={copyDone} 移出={removeReady && removeDone} 删除={deleteDone}(确认=\"{batchDeleteTitle}\",取消保留={cancelKeepsMode})");
        }

        // ---- ⑱ 多选导入与文件夹拖放建架（含超长取消） ----
        {
            string probeImportDir = Path.Combine(dir, "probe-import");
            var createdShelfIds = new List<long>();
            var beforeBookIds = (await _library.GetShelfAsync()).Select(b => b.Id).ToHashSet();
            try
            {
                Directory.CreateDirectory(probeImportDir);
                string looseA = Path.Combine(probeImportDir, "探针多选甲.txt");
                string looseB = Path.Combine(probeImportDir, "探针多选乙.txt");
                File.WriteAllText(looseA, "第一章 甲\r\n探针正文甲。\r\n");
                File.WriteAllText(looseB, "第一章 乙\r\n探针正文乙。\r\n");

                string validFolder = Path.Combine(probeImportDir, "探针合集");
                string subFolder = Path.Combine(validFolder, "子目录");
                Directory.CreateDirectory(subFolder);
                File.WriteAllText(Path.Combine(subFolder, "探针子卷.txt"), "第一章 子卷\r\n正文。\r\n");

                string longFolder = Path.Combine(probeImportDir, new string('长', 21));
                Directory.CreateDirectory(longFolder);
                File.WriteAllText(Path.Combine(longFolder, "不应导入.txt"), "第一章 取消\r\n正文。\r\n");

                await Shelf.SelectShelfAsync(null);
                await _shell.ImportDroppedPathsAsync([looseA, looseB]);
                bool multiOk = !Reader.IsBookOpen
                               && Shelf.Books.Any(b => b.Title == "探针多选甲")
                               && Shelf.Books.Any(b => b.Title == "探针多选乙")
                               && _shell.ToastMessage.Contains("已导入 2 本书");

                await _shell.ImportDroppedPathsAsync([validFolder]);
                var validShelf = await _library.FindShelfByNameAsync("探针合集");
                if (validShelf is not null) createdShelfIds.Add(validShelf.Id);
                bool folderOk = !Reader.IsBookOpen
                                && validShelf is not null
                                && Shelf.CurrentShelfId == validShelf.Id
                                && Shelf.Books.Any(b => b.Title == "探针子卷")
                                && _shell.ToastMessage.Contains("已新建书架「探针合集」");

                int countBeforeLong = (await _library.GetShelfAsync()).Count;
                await _shell.ImportDroppedPathsAsync([longFolder]);
                bool longRejected = await _library.FindShelfByNameAsync(new string('长', 21)) is null
                                    && (await _library.GetShelfAsync()).Count == countBeforeLong
                                    && _shell.ToastMessage.Contains("超过 20 个字")
                                    && _shell.ToastMessage.Contains("已取消导入");

                Add("⑱ 多选导入与文件夹拖放建架（含超长取消）",
                    multiOk && folderOk && longRejected,
                    $"多选={multiOk} 文件夹建架={folderOk} 超长取消={longRejected} 末条Toast=\"{_shell.ToastMessage}\"");
            }
            finally
            {
                foreach (long sid in createdShelfIds)
                    await _library.DeleteShelfAsync(sid);
                foreach (var book in (await _library.GetShelfAsync()).Where(b => !beforeBookIds.Contains(b.Id)))
                    await _library.RemoveFromShelfAsync(book.Id);
                await Shelf.SelectShelfAsync(null);
                await Shelf.RefreshAsync();
                try { if (Directory.Exists(probeImportDir)) Directory.Delete(probeImportDir, recursive: true); } catch { }
            }
        }

        File.WriteAllLines(Path.Combine(dir, "diag-shelf.txt"), lines);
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
