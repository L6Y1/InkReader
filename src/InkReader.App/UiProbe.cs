#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InkReader.Core.Settings;

namespace InkReader.App;

/// <summary>
/// 仅调试版：把关键界面状态自渲染成 PNG，用于与 docs/ui-v2 原型逐像素比对。
/// 由环境变量 INKREADER_PROBE=&lt;输出目录&gt; 触发，发布版本不包含。
/// </summary>
public partial class MainWindow
{
    internal async Task ProbeAsync(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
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
                var vm = new ShelfItemVm
                {
                    Title = rec.Title,
                    Subtitle = $"{pct:0}% · 最近今天 12:{i:10}",
                    VerticalTitle = rec.Title,
                    CoverSubtitle = WordCountShort(rec.TotalChars),
                    CoverBrush = CreateShelfVm(rec).CoverBrush,
                    Percent = pct,
                    Book = rec,
                };
                fakes.Add(vm);
            }
            BookGrid.ItemsSource = fakes;
            ShelfCount.Text = $"· {fakes.Count} 本";
            await Task.Delay(400);
            Snap(dir, "00-shelf-grid.png");
            await RefreshShelfAsync();

            var book = _shelfBooks.FirstOrDefault();
            if (book == null) return;

            await OpenBookAsync(book.FilePath);
            FontSizeSlider.Value = 19;   // 与原型默认字号（19）对齐后再比对
            LhNormal.IsChecked = true;   // 与原型默认行距（1.7）对齐
            if (_ctx != null && _ctx.Index.Chapters.Count > 3)
                await LoadChapterAsync(3, firstPage: true);   // 取一章正文，检查满页排版
            await Task.Delay(700);
            Snap(dir, "03-reader-light.png");
            await DumpTapZonesAsync(dir);
            await Task.Delay(300);
            File.WriteAllText(Path.Combine(dir, "diag.txt"),
                $"Page.FontSize={Page.FontSize} LineSpacing={Page.LineSpacing} ActualH={Page.ActualHeight} ContentW={Page.ContentWidth}\n" +
                $"pager.LineHeight={_pager?.LineHeight} pages={(_chapterPages.TryGetValue(_currentChapter, out var ps) ? ps.Count : -1)}\n" +
                $"lines={Page.PageLines?.Count} indent={Page.ParagraphIndentChars} gapEms={Page.ParagraphGapEms}\n" +
                $"view={Page.DebugMetrics} firstLine=\"{(Page.PageLines is { Count: > 0 } l ? l[0].Text : "")}\"\n" +
                $"win={ActualWidth}x{ActualHeight} shelfBody={ShelfBody.ActualWidth} contCard={ContinueCard.ActualWidth} width={ContinueCard.Width} max={ContinueCard.MaxWidth}");

            OpenDrawer(0);
            await Task.Delay(550);
            Snap(dir, "04-drawer-toc.png");

            OpenDrawer(2);
            await Task.Delay(450);
            SearchBox.Text = "灯";
            RunSearch();
            await Task.Delay(1600);
            Snap(dir, "05-drawer-search.png");

            OpenDrawer(3);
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
            CloseDrawer();
            await Task.Delay(500);
            Snap(dir, "08-reader-night.png");

            SetThemeForProbe("纸白");
            await Task.Delay(300);
            CloseDrawer();

            // 书签面板
            OnAddBookmark(this, new RoutedEventArgs());
            await Task.Delay(400);
            OpenDrawer(1);
            await Task.Delay(500);
            Snap(dir, "09-drawer-bookmarks.png");
            if (BookmarkList.Items.Count > 1) BookmarkList.SelectedIndex = 1;   // 覆盖选中态（强调底）对比度
            SetThemeForProbe("夜间");
            await Task.Delay(350);
            Snap(dir, "09b-drawer-bookmarks-night.png");
            OpenDrawer(0);
            await Task.Delay(450);
            Snap(dir, "09c-drawer-toc-night.png");
            CheckListContrast(dir);
            SetThemeForProbe("纸白");
            CloseDrawer();
            await Task.Delay(400);

            // 回到书架：检查继续阅读卡（浅色）
            OnBackToShelf(this, new RoutedEventArgs());
            await Task.Delay(700);
            Snap(dir, "10-shelf-continue.png");
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(dir, "probe-error.txt"), ex.ToString());
        }
    }

    /// <summary>
    /// 回归守卫：列表文字必须走当前主题的 text 令牌。
    /// 曾经因为 ListBox 主题默认样式把 Foreground 设成系统黑，夜间主题出现黑底黑字。
    /// </summary>
    private void CheckListContrast(string dir)
    {
        var lines = new List<string>();
        foreach (var (name, list) in new (string, System.Windows.Controls.ListBox)[]
                 { ("目录", ChapterList), ("书签", BookmarkList), ("搜索", SearchList) })
        {
            string fg = Brush(list.Foreground);
            string itemFg = list.ItemContainerGenerator.ContainerFromIndex(0) is System.Windows.Controls.ListBoxItem row
                ? Brush(row.Foreground) : "n/a";
            bool ok = list.Foreground is SolidColorBrush b && b.Color != Colors.Black;
            lines.Add($"{name,-4} ListBox={fg} item={itemFg} theme.Text={Brush(_theme.ForegroundBrush)} ok={ok}");
        }
        File.WriteAllLines(Path.Combine(dir, "diag-contrast.txt"), lines);
    }

    private static string Brush(Brush? b) => b is SolidColorBrush s ? s.Color.ToString() : b?.ToString() ?? "null";

    /// <summary>
    /// 点击区自检：九宫格结构 + 默认映射 + 正中格「开合上下边栏」与左右列翻页实际生效。
    /// 之前的翻页热区是写死的左右两块，改成可配置九宫格后容易悄悄退化，这里留一道守卫。
    /// </summary>
    private async Task DumpTapZonesAsync(string dir)
    {
        var lines = new List<string>
        {
            $"map      = {string.Join(",", _tapZones.ToStorage())}",
            $"cells    = {TapZoneGrid.Children.Count} rows={TapZoneGrid.RowDefinitions.Count} cols={TapZoneGrid.ColumnDefinitions.Count}",
        };

        for (int i = 0; i < TapZoneGrid.Children.Count; i++)
        {
            if (TapZoneGrid.Children[i] is not Grid cell) continue;
            string action = TapZoneMap.ToId(_tapZones[i]);
            string cursor = cell.Cursor?.ToString() ?? "inherit";
            lines.Add($"{i}:{action} cursor={cursor} hint={cell.Children.Count}");
        }

        // 正中格默认开合边栏：连点两次应回到原状态
        bool before = _chromeVisible;
        if (TapZoneGrid.Children.Count > 4 && TapZoneGrid.Children[4] is Grid center)
        {
            OnTapZoneUp(center, null!);
            bool opened = _chromeVisible;
            OnTapZoneUp(center, null!);
            lines.Add($"center tap: {before} -> {opened} -> {_chromeVisible}");
        }

        // 右列下一页 → 左列上一页：页码应 +1 后回到原页
        if (_ctx != null && TapZoneGrid.Children[2] is Grid right && TapZoneGrid.Children[0] is Grid left)
        {
            int chapter = _currentChapter, page = _currentPage;
            OnTapZoneUp(right, null!);
            await Task.Delay(250);
            lines.Add($"next tap: ch{chapter}p{page} -> ch{_currentChapter}p{_currentPage}");
            OnTapZoneUp(left, null!);
            await Task.Delay(250);
            lines.Add($"prev tap: ch{_currentChapter}p{_currentPage} (expect ch{chapter}p{page})");
        }

        // 持久化往返：改一格动作 → 从库里读回 → 恢复默认（避免污染本机配置）
        await SetTapZoneAsync(_tapZones.Next(4));   // chrome → bookmark
        string[]? saved = await _library.GetSettingAsync<string[]>(KeyTapZones);
        await SetTapZoneAsync(TapZoneMap.Default);
        lines.Add($"persist  = {string.Join(",", saved ?? [])} (index4 expect bookmark)");

        File.WriteAllLines(Path.Combine(dir, "diag-tapzones.txt"), lines);
    }

    private void SetThemeForProbe(string name)
    {
        _theme = Themes.ReaderThemes.Find(name);
        SyncThemePanel();
        ApplyTheme();
    }

    private void Snap(string dir, string file)
    {
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Ceiling(RootGrid.ActualWidth * dpi.DpiScaleX);
        int h = (int)Math.Ceiling(RootGrid.ActualHeight * dpi.DpiScaleY);
        if (w <= 0 || h <= 0) return;

        var bmp = new RenderTargetBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bmp.Render(RootGrid);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(dir, file));
        encoder.Save(fs);
    }
}
#endif
