#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InkReader.App.Text;
using InkReader.Core.Settings;
using Typo = InkReader.Core.Settings.Typography;

namespace InkReader.App;

/// <summary>
/// 仅调试版：把关键界面状态自渲染成 PNG，用于与 docs/design/prototype 原型逐像素比对。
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
            await DumpChromeTrigger(dir);
            await Task.Delay(30);
            await DumpBottomBar(dir);
            await DumpRunningBands(dir);
            await DumpTypoPanelAsync(dir);
            await DumpJumpBackAsync(dir);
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
        finally
        {
            // 探针是无值守的（tools/verify.sh 同步等进程退出）：跑完必须关窗，
            // 否则第 3 关门禁会一直挂在这里，diag 断言永远没机会执行。
            Application.Current?.Shutdown();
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

        // 锁定语义：正中格唤出（锁定）后翻页，边栏不得被收起、锁定不得被清掉
        if (TapZoneGrid.Children.Count > 4 && TapZoneGrid.Children[4] is Grid pinCell
            && TapZoneGrid.Children[2] is Grid flipCell)
        {
            OnTapZoneUp(pinCell, null!);          // 唤出并锁定
            bool pinnedBefore = _chromePinned;
            bool visibleBefore = _chromeVisible;
            OnTapZoneUp(flipCell, null!);         // 翻一页
            await Task.Delay(250);
            lines.Add($"pin+flip: pinned {pinnedBefore}->{_chromePinned}, visible {visibleBefore}->{_chromeVisible}"
                      + " (expect True->True, True->True)");
            OnTapZoneUp(pinCell, null!);          // 再次点击正中格收起
            await Task.Delay(250);
            lines.Add($"pin released: pinned={_chromePinned} visible={_chromeVisible} (expect False False)");

            // 翻回原页：探针不应改变阅读位置，否则后续截图会漂移
            if (TapZoneGrid.Children[0] is Grid backCell)
            {
                OnTapZoneUp(backCell, null!);
                await Task.Delay(250);
            }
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

    /// <summary>
    /// chrome 唤出范围的几何回归守卫。P1 的原始缺陷是「整页宽 × 64px」判定，
    /// 页面左右空白处也会弹出边栏；这里固定验算左侧/右侧空白不再命中。
    /// </summary>
    private async Task DumpChromeTrigger(string dir)
    {
        ShowChrome();   // 让胶囊回到未位移状态，量到的是真实视觉位置
        await Task.Delay(300);   // 等 250ms 上浮动画落定，否则量到中途的 Y

        var lines = new List<string>
        {
            $"panel  = {ReaderPanel.ActualWidth:0}x{ReaderPanel.ActualHeight:0}",
        };

        foreach ((string name, FrameworkElement bar) in new (string, FrameworkElement)[]
                 { ("top", ChromeTop), ("bottom", ChromeBottom) })
        {
            Point o = bar.TranslatePoint(new Point(0, 0), ReaderPanel);
            lines.Add($"{name,-6} = x{o.X:0} y{o.Y:0} w{bar.ActualWidth:0} h{bar.ActualHeight:0}");
        }

        Point top = ChromeTop.TranslatePoint(new Point(0, 0), ReaderPanel);
        double cx = top.X + ChromeTop.ActualWidth / 2;
        double cy = top.Y + ChromeTop.ActualHeight / 2;
        double w = ReaderPanel.ActualWidth, h = ReaderPanel.ActualHeight;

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
            bool actual = InChromeTrigger(new Point(c.X, c.Y));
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
        string page = PageInfo.Text;
        double value = ProgressSlider.Value;

        double bl = ChromeBottom.BorderThickness.Left, br = ChromeBottom.BorderThickness.Right;
        double avail = ReaderPanel.ActualWidth
                       - ChromeBottom.Margin.Left - ChromeBottom.Margin.Right;
        double expect = Math.Clamp(Math.Round(avail * BottomProgressRatio),
                                   BottomProgressMin, BottomProgressMax);

        var lines = new List<string>
        {
            $"panel={ReaderPanel.ActualWidth:0} bar=w{ChromeBottom.ActualWidth:0} avail={avail:0}"
        };

        // ① 比例宽度
        UpdateLayout();
        double sw = ProgressSlider.ActualWidth;
        lines.Add($"ratio: slider={sw:0} expect={expect:0} "
                  + $"{(Math.Abs(sw - expect) < 0.5 ? "OK" : "FAIL")} "
                  + $"(={sw / avail:P1} of avail)");

        // ② 底栏整体在版面里居中
        Point bp = ChromeBottom.TranslatePoint(new Point(0, 0), ReaderPanel);
        double panelLeft = bp.X;
        double panelRight = ReaderPanel.ActualWidth - (bp.X + ChromeBottom.ActualWidth);
        lines.Add($"框居中: left={panelLeft:0.0} right={panelRight:0.0} "
                  + $"{(Math.Abs(panelLeft - panelRight) < 1 ? "OK" : "FAIL")}");

        // ②b 框贴合内容：左侧不该有闲置空白，框长 = 内边距 + 滑块 + 间距 + 页码槽
        Point sp = ProgressSlider.TranslatePoint(new Point(0, 0), ChromeBottom);
        double leftGap = sp.X - bl - ChromeBottom.Padding.Left;
        double wantBar = bl + br + ChromeBottom.Padding.Left + ChromeBottom.Padding.Right
                         + sw + PageInfo.Margin.Left + BottomSlotWidth;
        lines.Add($"贴内容: 左闲置={leftGap:0.0} (expect 0) "
                  + $"{(Math.Abs(leftGap) < 1 ? "OK" : "FAIL")}  "
                  + $"框长={ChromeBottom.ActualWidth:0} expect={wantBar:0} "
                  + $"{(Math.Abs(ChromeBottom.ActualWidth - wantBar) < 1 ? "OK" : "FAIL")}");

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
            PageInfo.Text = text;
            // 先放开定宽槽量文本自然宽度（判断会不会触发省略号），再恢复定宽
            PageInfo.Width = double.NaN;
            UpdateLayout();
            widths.Add(PageInfo.ActualWidth);
            PageInfo.Width = BottomSlotWidth;
            UpdateLayout();
            sliders.Add(ProgressSlider.ActualWidth);
            bars.Add(ChromeBottom.ActualWidth);
            lefts.Add(PageInfo.TranslatePoint(new Point(0, 0), ChromeBottom).X);
            sliderX.Add(ProgressSlider.TranslatePoint(new Point(0, 0), ReaderPanel).X);
            lines.Add($"page \"{text}\": 文本自然宽={widths[^1]:0}/{BottomSlotWidth:0} "
                      + $"left={lefts[^1]:0.0} bar={bars[^1]:0} sliderX={sliderX[^1]:0.0}");
        }

        bool stable = sliders.All(v => Math.Abs(v - sliders[0]) < 0.5)
                      && bars.All(v => Math.Abs(v - bars[0]) < 0.5);
        bool anchored = lefts.All(v => Math.Abs(v - lefts[0]) < 0.5);
        bool noClip = widths.Take(3).All(v => v <= BottomSlotWidth + 0.5);
        bool growsRight = widths[2] > widths[0] + 0.5;   // 长文本确实更宽，说明是左对齐而非右对齐
        bool capWorks = widths[3] > BottomSlotWidth + 0.5;   // 离谱长度确实超出槽宽，会走省略号
        bool sliderStill = sliderX.All(v => Math.Abs(v - sliderX[0]) < 0.5);
        lines.Add($"框长不变: {(stable ? "OK" : "FAIL")}  "
                  + $"起笔不动: {(anchored ? "OK" : "FAIL")}  "
                  + $"现实形态不截断: {(noClip ? "OK" : "FAIL")}  "
                  + $"向右生长: {(growsRight ? "OK" : "FAIL")}  "
                  + $"超长封顶: {(capWorks ? "OK" : "FAIL")}  "
                  + $"滑块不挪: {(sliderStill ? "OK" : "FAIL")}");

        // ③b 页码必须紧贴在进度条右侧 18px，且右槽不越出底栏内区
        double wantLeft = sp.X + sw + PageInfo.Margin.Left;
        double pageRight = lefts[0] + BottomSlotWidth;
        bool adjacent = Math.Abs(lefts[0] - wantLeft) < 1.5;
        bool inside = pageRight <= ChromeBottom.ActualWidth - br - ChromeBottom.Padding.Right + 0.5;
        lines.Add($"贴右: left={lefts[0]:0.0} want={wantLeft:0.0} {(adjacent ? "OK" : "FAIL")}  "
                  + $"不越界: 右={pageRight:0.0} 内右={ChromeBottom.ActualWidth - br - ChromeBottom.Padding.Right:0.0} "
                  + $"{(inside ? "OK" : "FAIL")}");

        // ④ 章节名已移除：底栏里不该再解析出 BottomChapter
        lines.Add($"无章节名: {(ChromeBottom.FindName("BottomChapter") == null ? "OK" : "FAIL")}");

        // ⑤ 已读段填充：宽度应 ≈ (value-min)/(max-min) × (轨道宽 - thumb 宽)
        PageInfo.Text = cases[1];   // 用「常见」文本截图，极长形态由上一步的数值断言覆盖
        ProgressSlider.Value = 62;
        UpdateLayout();
        ProgressSlider.ApplyTemplate();
        var track = ProgressSlider.Template?.FindName("PART_Track", ProgressSlider) as Track;
        if (track == null)
        {
            lines.Add("fill: PART_Track not found (FAIL)");
        }
        else
        {
            double trackW = track.ActualWidth, thumbW = track.Thumb?.ActualWidth ?? 0;
            double fill = track.DecreaseRepeatButton?.ActualWidth ?? -1;
            double want = (ProgressSlider.Value - ProgressSlider.Minimum)
                          / (ProgressSlider.Maximum - ProgressSlider.Minimum)
                          * (trackW - thumbW);
            lines.Add($"fill: track={trackW:0} thumb={thumbW:0} fill={fill:0} "
                      + $"expect={want:0} {(Math.Abs(fill - want) < 2 ? "OK" : "FAIL")}");

            // ⑥a 点击落点换算（规范 v2.3）：轨道 25% / 75% 处点下去应得到约 25 / 75。
            //    点击定位走的就是 PercentAtPoint → Track.ValueFromPoint 这一条换算路径。
            double span = trackW - thumbW;
            double at25 = PercentAtPoint(new Point(thumbW / 2 + span * 0.25, track.ActualHeight / 2));
            double at75 = PercentAtPoint(new Point(thumbW / 2 + span * 0.75, track.ActualHeight / 2));
            lines.Add($"点击落点: 25%→{at25:0.0} 75%→{at75:0.0} "
                      + $"{(Math.Abs(at25 - 25) < 2 && Math.Abs(at75 - 75) < 2 ? "OK" : "FAIL")}");
        }
        Snap(dir, "11-bottom-bar.png");   // 62% 下的底栏形态，供人眼确认填充与居中

        // ⑥b 点击定位接线（规范 v2.3）。只量换算不够——第一版换算全对却点不动：
        //     隐式 Slider 样式 IsMoveToPointEnabled=True，其类处理器在预览阶段改值并
        //     e.Handled = true，挂在 Slider 上的实例处理器根本收不到事件。所以三条一起看：
        //     属性已关 / 点位能命中进度条（没被浮层盖住）/ 按点位跳页真的生效。
        var clickTrack = ProgressSlider.Template?.FindName("PART_Track", ProgressSlider) as Track;
        bool moveToPointOff = !ProgressSlider.IsMoveToPointEnabled;
        bool hotZone = false;
        if (clickTrack != null)
        {
            Point onTrack = ProgressSlider.TranslatePoint(
                new Point(clickTrack.ActualWidth / 2, ProgressSlider.ActualHeight / 2), ReaderPanel);
            hotZone = ReaderPanel.InputHitTest(onTrack) is DependencyObject hit
                      && IsWithinVisual(hit, ProgressSlider);
        }
        long offset0 = CurrentGlobalOffset();
        int ch0 = _currentChapter, p0 = _currentPage;
        if (clickTrack != null)
        {
            // 70% 处「点一下」：走的就是 OnBottomBarClicked 的内核（同一条 TrySeekAtBarPointAsync）
            await TrySeekAtBarPointAsync(new Point(clickTrack.ActualWidth * 0.7, clickTrack.ActualHeight / 2));
            await Task.Delay(500);
        }
        double clickedValue = ProgressSlider.Value;
        bool moved = _currentChapter != ch0 || _currentPage != p0;
        bool seekOk = clickTrack != null && Math.Abs(clickedValue - 70) < 3 && moved;
        lines.Add($"⑥ 点击定位: moveToPointOff={(moveToPointOff ? "OK" : "FAIL")} "
                  + $"热区命中={(hotZone ? "OK" : "FAIL")} "
                  + $"70%处→value={clickedValue:0.0} 落点=ch{_currentChapter}p{_currentPage}(原 ch{ch0}p{p0}) "
                  + $"{(seekOk ? "OK" : "FAIL")}");

        // 还原阅读位置与回退提示，别把探针的位移留给后面的守卫
        HideJumpBack();
        await RepaginateAsync(offset0);
        await Task.Delay(400);
        bool backOk = _currentChapter == ch0 && _currentPage == p0;
        lines.Add($"还原: ch{_currentChapter}p{_currentPage} (expect ch{ch0}p{p0}) {(backOk ? "OK" : "FAIL")}");

        PageInfo.Text = page;
        ProgressSlider.Value = value;
        UpdateLayout();
        lines.Add($"restored: page=\"{PageInfo.Text}\" value={ProgressSlider.Value:0.0}");

        File.WriteAllLines(Path.Combine(dir, "diag-bottom.txt"), lines);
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
        UpdateLayout();

        // ① 三块纵向几何
        double hostH = PageHost.ActualHeight;
        double headH = HeadHost.ActualHeight;
        double bodyH = Page.ActualHeight;
        double footH = FootHost.ActualHeight;
        double frameH = ReaderPanel.ActualHeight;
        double headTop = HeadHost.TranslatePoint(new Point(0, 0), this).Y;
        double footBottom = FootHost.TranslatePoint(new Point(0, 0), this).Y + footH;
        bool geoOk = Math.Abs(headTop) < 0.6 && Math.Abs(headH + bodyH + footH - hostH) < 0.6
                     && Math.Abs(footBottom - frameH) < 1.0;
        lines.Add($"① 几何: 阅读区={hostH:0}/{frameH:0} 页眉块={headH:0} 正文={bodyH:0} 页脚块={footH:0} "
                  + $"页眉顶={headTop:0.0} 页脚底={footBottom:0.0} {(geoOk ? "OK" : "FAIL")}");

        // ② 文字宽 = 版心宽；分隔线宽 = min(窗口宽 × 长度%, 窗口宽 − 2 × max(左, 右)) 且恒居中；线在朝正文一侧
        double cw = Page.ContentWidth;
        double panelLeft = ReaderPanel.TranslatePoint(new Point(0, 0), this).X;
        double divLeft = HeadDivider.TranslatePoint(new Point(0, 0), this).X - panelLeft;
        double divW = HeadDivider.ActualWidth;
        double expectW = Typo.DividerLength(ReaderPanel.ActualWidth,
            _typo.HeadLen, _typo.HeadMl, _typo.HeadMr);
        double headDivY = HeadDivider.TranslatePoint(new Point(0, 0), this).Y;
        double bodyTop = Page.TranslatePoint(new Point(0, 0), this).Y;
        double footDivY = FootDivider.TranslatePoint(new Point(0, 0), this).Y;
        double bodyBottom = bodyTop + Page.ActualHeight;
        bool widthOk = Math.Abs(HeadTextRow.ActualWidth - cw) < 1
                       && Math.Abs(FootTextRow.ActualWidth - cw) < 1;
        double expectLeft = (ReaderPanel.ActualWidth - expectW) / 2;   // 恒居中 ⇒ 两侧留白相等
        bool lineOk = Math.Abs(divW - expectW) < 1 && Math.Abs(divLeft - expectLeft) < 1
                      && headDivY <= bodyTop - 0.5 && footDivY + FootDivider.ActualHeight >= bodyBottom + 0.5;
        lines.Add($"② 宽度: 文字={HeadTextRow.ActualWidth:0}/{FootTextRow.ActualWidth:0} 版心={cw:0} "
                  + $"{(widthOk ? "OK" : "FAIL")}  线宽={divW:0} expect={expectW:0} 线左={divLeft:0}/{expectLeft:0} "
                  + $"线位 上={headDivY:0.0}≤{bodyTop:0.0} 下={footDivY:0.0}≥{bodyBottom:0.0} "
                  + $"{(lineOk ? "OK" : "FAIL")}");

        // ③ chrome 联动（200ms 淡入淡出，等 350ms 落定再量）。
        //    量「浮现」那一侧必须先锁定 chrome：否则 320ms 后它会自动收起，
        //    页眉页脚正在淡回，量到的就是中途值（曾误报 FAIL）。
        HideChrome(force: true);
        await Task.Delay(350);
        double headHidden = HeadHost.Opacity, footHidden = FootHost.Opacity;
        Snap(dir, "12-running-bands.png");   // chrome 隐去时的常驻形态，供人眼确认
        _chromePinned = true;
        ShowChrome();
        await Task.Delay(350);
        double headShown = HeadHost.Opacity;
        bool chromeStillUp = _chromeVisible;
        _chromePinned = false;
        bool fadeOk = Math.Abs(headHidden - 1) < 0.05 && Math.Abs(footHidden - 1) < 0.05
                      && Math.Abs(headShown) < 0.05 && chromeStillUp;
        lines.Add($"③ chrome 联动: 隐去 head={headHidden:0.00} foot={footHidden:0.00} (expect 1)  "
                  + $"浮现 head={headShown:0.00} (expect 0) chrome 仍在={chromeStillUp}  {(fadeOk ? "OK" : "FAIL")}");

        // ④ 文本、进度同源、翻页更新（翻完必须翻回原页）
        string headText = RunningHeadText.Text;
        string leftBefore = RunningFootLeft.Text;
        string rightText = RunningFootRight.Text;
        string expectRight = $"全书 {ProgressSlider.Value:0}%";
        int chapter = _currentChapter, page = _currentPage;
        await NextPageAsync();
        await Task.Delay(200);
        string leftAfter = RunningFootLeft.Text;
        await PrevPageAsync();
        await Task.Delay(200);
        bool pageRestored = _currentChapter == chapter && _currentPage == page;
        lines.Add($"④ 文本: 页眉=\"{headText}\" 页脚左=\"{leftBefore}\" 页脚右=\"{rightText}\"");
        lines.Add($"   进度同源: {(rightText == expectRight ? "OK" : "FAIL")} (expect \"{expectRight}\")");
        lines.Add($"   翻页更新: \"{leftBefore}\" -> \"{leftAfter}\" {(leftAfter != leftBefore ? "OK" : "FAIL")}  "
                  + $"翻回原页: {(pageRestored ? "OK" : "FAIL")}");

        // ④b 不得误截断、左右不得重叠
        var mHead = RunningHeadText.DebugMetrics;
        var mLeft = RunningFootLeft.DebugMetrics;
        var mRight = RunningFootRight.DebugMetrics;
        bool noTrim = mHead is { Trimmed: false } && mLeft is { Trimmed: false } && mRight is { Trimmed: false };
        bool noOverlap = RunningFootLeft.ActualWidth == 0 || RunningFootRight.ActualWidth == 0
                         || RunningFootLeft.ActualWidth + RunningFootRight.ActualWidth <= FootTextRow.ActualWidth + 0.5;
        lines.Add($"④b 截断/重叠: head={(mHead?.Trimmed ?? false ? "TRIM" : "none")} "
                  + $"left={(mLeft?.Trimmed ?? false ? "TRIM" : "none")} right={(mRight?.Trimmed ?? false ? "TRIM" : "none")} "
                  + $"{(noTrim ? "OK" : "FAIL")}  左右不重叠: {(noOverlap ? "OK" : "FAIL")}");
        lines.Add($"    实际绘制: 页眉=\"{mHead?.Shown}\" 左=\"{mLeft?.Shown}\" 右=\"{mRight?.Shown}\"");

        // ⑤ 隐藏即整块收起、正文顶上来（块高可变，允许重排）
        double bodyBefore = Page.ActualHeight;
        await SetRunningAsync(_running.WithHead(RunningHeadMode.Hidden).WithFoot(RunningFootMode.Hidden));
        UpdateLayout();
        double bodyAfter = Page.ActualHeight;
        bool hideOk = HeadHost.Visibility == Visibility.Collapsed
                      && FootHost.Visibility == Visibility.Collapsed
                      && bodyAfter > bodyBefore + 1;
        lines.Add($"⑤ 隐藏: head={HeadHost.Visibility} foot={FootHost.Visibility} "
                  + $"正文高 {bodyBefore:0}->{bodyAfter:0}（应变大） {(hideOk ? "OK" : "FAIL")}");

        // ⑥ 字号三档 + 持久化往返
        var sizes = new List<string>();
        foreach (double size in new[] { 10d, 11d, 12d })
        {
            await SetRunningAsync(_running.WithFontSize(size));
            sizes.Add($"{size:0}->{RunningHeadText.FontSize:0}/{RunningFootLeft.FontSize:0}/{RunningFootRight.FontSize:0}");
        }
        double? savedSize = await _library.GetSettingAsync<double>(KeyPageHfFontSize);
        bool sizeOk = Math.Abs(RunningHeadText.FontSize - 12) < 0.01
                      && savedSize.HasValue && Math.Abs(savedSize.Value - 12) < 0.01;
        lines.Add($"⑥ 字号: {string.Join("  ", sizes)}  持久化={savedSize:0} {(sizeOk ? "OK" : "FAIL")}");

        // 恢复默认：探针不得污染本机配置
        await SetRunningAsync(RunningHeadFoot.Default);
        SyncRunningPanel();
        HideChrome(force: true);
        await Task.Delay(300);
        lines.Add($"restored: head={_running.Head} foot={_running.Foot} size={_running.FontSize:0} "
                  + $"页眉=\"{RunningHeadText.Text}\" 页脚左=\"{RunningFootLeft.Text}\" 页脚右=\"{RunningFootRight.Text}\"");
        ShowChrome();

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
        UpdateLayout();

        // ① 一级 → 二级
        OpenDrawer(3);
        await Task.Delay(300);
        OnOpenTypoSub(this, new RoutedEventArgs());
        UpdateLayout();
        bool navOk = SetHome.Visibility == Visibility.Collapsed
                     && SubTypo.Visibility == Visibility.Visible
                     && SubVoice.Visibility == Visibility.Collapsed
                     && SubTap.Visibility == Visibility.Collapsed;
        lines.Add($"① 导航: 一级={SetHome.Visibility} 排版={SubTypo.Visibility} "
                  + $"朗读={SubVoice.Visibility} 点击区={SubTap.Visibility} {(navOk ? "OK" : "FAIL")}");

        // ①b 分段不越界：页脚 5 段最容易挤出 322 宽的抽屉（原型 nowrap 会把最后一段推出可见区）
        UpdateLayout();
        double maxRight = 0;
        foreach (var child in FootSeg.Children.OfType<FrameworkElement>())
        {
            var pt = child.TranslatePoint(new Point(child.ActualWidth, 0), FootSeg);
            maxRight = Math.Max(maxRight, pt.X);
        }
        bool noClip = FootSeg.Children.Count == 5 && maxRight <= FootSeg.ActualWidth + 0.5;
        lines.Add($"①b 页脚分段: 段数={FootSeg.Children.Count} 最右={maxRight:0} "
                  + $"可用={FootSeg.ActualWidth:0} {(noClip ? "OK" : "FAIL")}");

        // ② 对齐
        HaCenter.IsChecked = true;
        await Task.Delay(80);
        var headAlign = RunningHeadText.HorizontalAlignment;
        FaLeft.IsChecked = true;
        await Task.Delay(80);
        bool footSingle = RunningFootSingle.Visibility == Visibility.Visible
                          && RunningFootLeft.Visibility == Visibility.Collapsed
                          && RunningFootRight.Visibility == Visibility.Collapsed;
        string singleText = RunningFootSingle.Text;
        FaRight.IsChecked = true;
        await Task.Delay(80);
        var footAlign = RunningFootSingle.HorizontalAlignment;
        FaSplit.IsChecked = true;
        await Task.Delay(80);
        bool footSplit = RunningFootLeft.Visibility == Visibility.Visible
                         && RunningFootRight.Visibility == Visibility.Visible
                         && RunningFootSingle.Visibility == Visibility.Collapsed;
        bool alignOk = headAlign == HorizontalAlignment.Center && footSingle
                       && footAlign == HorizontalAlignment.Right && footSplit;
        lines.Add($"② 对齐: 页眉居中={headAlign} 页脚居左单行={footSingle}(\"{singleText}\") "
                  + $"页脚居右={footAlign} 回分列={footSplit} {(alignOk ? "OK" : "FAIL")}");

        // ③ 分隔线开关（独立 Rectangle，不再靠 Border 厚度）
        HeadDividerToggle.IsChecked = false;
        FootDividerToggle.IsChecked = false;
        await Task.Delay(120);
        UpdateLayout();
        bool noLine = HeadDivider.Visibility == Visibility.Collapsed
                      && FootDivider.Visibility == Visibility.Collapsed;
        // 线关掉后，下/上边距必须变成「页眉文字→正文」「正文→页脚文字」的间距（同量，不能凭空多出 1px 的线）；
        // 正文自带上下留白（PagePadding），所以文字侧还要再加上它，量的才是真正的字间距离
        double bodyTopY = Page.TranslatePoint(new Point(0, 0), this).Y;
        double bodyBottomY = bodyTopY + Page.ActualHeight;
        double headTextBottomY = RunningHeadText.TranslatePoint(new Point(0, 0), this).Y
                                 + RunningHeadText.ActualHeight;
        double footTextTopY = RunningFootLeft.TranslatePoint(new Point(0, 0), this).Y;
        var paperNoLine = Page.PagePadding;
        double gapHeadNoLine = bodyTopY + paperNoLine.Top - headTextBottomY;
        double gapFootNoLine = footTextTopY - (bodyBottomY - paperNoLine.Bottom);
        double expectHeadGap = _typo.HeadMb + _typo.BodyMt;
        double expectFootGap = _typo.FootMt + _typo.BodyMb;
        bool gapOk = Math.Abs(gapHeadNoLine - expectHeadGap) < 1
                     && Math.Abs(gapFootNoLine - expectFootGap) < 1;
        HeadDividerToggle.IsChecked = true;
        FootDividerToggle.IsChecked = true;
        await Task.Delay(120);
        bool lineBack = HeadDivider.Visibility == Visibility.Visible
                        && FootDivider.Visibility == Visibility.Visible;
        lines.Add($"③ 分隔线: 关={noLine} 开={lineBack} 无线时间距 眉→文={gapHeadNoLine:0.0}/{expectHeadGap:0}"
                  + $"(下边距{_typo.HeadMb:0}+正文留白{_typo.BodyMt:0}) "
                  + $"文→脚={gapFootNoLine:0.0}/{expectFootGap:0} {(gapOk ? "OK" : "FAIL")} "
                  + $"{(noLine && lineBack && gapOk ? "OK" : "FAIL")}");

        // ④a 边距是几何距离（窗口基准）：文字距顶 / 文字→线 / 线→文字 / 文字→底 / 线距左右边
        HeadMtSlider.Value = 34;
        HeadMbSlider.Value = 18;
        FootMtSlider.Value = 12;
        FootMbSlider.Value = 40;
        // 分隔线：页眉 100% + 左 60 / 右 24（居中 ⇒ 取 60 生效，两侧各 60）；
        // 页脚 50% + 202/202（百分比先撞线：L = W × 50%），用来验「上下各自独立」
        HeadLenSlider.Value = 100;
        HeadMlSlider.Value = 60;
        HeadMrSlider.Value = 24;
        FootLenSlider.Value = 50;
        FootMlSlider.Value = 202;
        FootMrSlider.Value = 202;
        await Task.Delay(250);
        UpdateLayout();
        double headTopY = RunningHeadText.TranslatePoint(new Point(0, 0), this).Y;
        double headBottomY = headTopY + RunningHeadText.ActualHeight;
        double headDivTopY = HeadDivider.TranslatePoint(new Point(0, 0), this).Y;
        double footDivTopY = FootDivider.TranslatePoint(new Point(0, 0), this).Y;
        double footTopY = RunningFootLeft.TranslatePoint(new Point(0, 0), this).Y;
        double footBottomY = footTopY + RunningFootLeft.ActualHeight;
        double windowW = ReaderPanel.ActualWidth;
        double hDivLeft = HeadDivider.TranslatePoint(new Point(0, 0), this).X
                          - ReaderPanel.TranslatePoint(new Point(0, 0), this).X;
        double hDivRightGap = windowW - (hDivLeft + HeadDivider.ActualWidth);
        double fDivLeft = FootDivider.TranslatePoint(new Point(0, 0), this).X
                          - ReaderPanel.TranslatePoint(new Point(0, 0), this).X;
        double fDivRightGap = windowW - (fDivLeft + FootDivider.ActualWidth);
        double hDivExpect = Math.Max(0, Math.Min(windowW, windowW - 2 * 60));       // 100% 撞间距上限 → W − 120
        double fDivExpect = Math.Max(0, Math.Min(windowW * 0.5, windowW - 404));    // 50% 先撞线 → W / 2
        double gapHead = headDivTopY - headBottomY;
        double gapFoot = footTopY - (footDivTopY + FootDivider.ActualHeight);
        double gapBottom = ReaderPanel.ActualHeight - footBottomY;
        // 居中守卫：左右间距不等（60 / 24）也必须两侧留白相等，取较大者生效
        bool geoOk = Math.Abs(headTopY - 34) < 1 && Math.Abs(gapHead - 18) < 1
                     && Math.Abs(gapFoot - 12) < 1 && Math.Abs(gapBottom - 40) < 1
                     && Math.Abs(HeadDivider.ActualWidth - hDivExpect) < 1
                     && Math.Abs(hDivLeft - hDivRightGap) < 1 && Math.Abs(hDivLeft - 60) < 1
                     && Math.Abs(FootDivider.ActualWidth - fDivExpect) < 1
                     && Math.Abs(fDivLeft - fDivRightGap) < 1;
        lines.Add($"④a 边距几何: 页眉顶={headTopY:0.0}(34) 眉→线={gapHead:0.0}(18) "
                  + $"线→脚={gapFoot:0.0}(12) 脚→底={gapBottom:0.0}(40) "
                  + $"眉线宽={HeadDivider.ActualWidth:0}/{hDivExpect:0} 两侧={hDivLeft:0.0}/{hDivRightGap:0.0} "
                  + $"脚线宽={FootDivider.ActualWidth:0}/{fDivExpect:0} 两侧={fDivLeft:0.0}/{fDivRightGap:0.0} "
                  + $"{(geoOk ? "OK" : "FAIL")}");

        // ④a2 上下线各自独立：只关页脚线，页眉线必须还在；线长随窗口宽变化（非固定 px）
        FootDividerToggle.IsChecked = false;
        await Task.Delay(150);
        bool footOff = FootDivider.Visibility == Visibility.Collapsed
                       && HeadDivider.Visibility == Visibility.Visible;
        FootDividerToggle.IsChecked = true;
        Width += 120;
        await Task.Delay(450);
        UpdateLayout();
        double w2 = ReaderPanel.ActualWidth;
        double hDivAfter = HeadDivider.ActualWidth;
        bool lenFollows = Math.Abs(hDivAfter - Math.Max(0, Math.Min(w2, w2 - 120))) < 1.5
                          && w2 - windowW > 100;
        Width -= 120;
        await Task.Delay(450);
        UpdateLayout();
        lines.Add($"④a2 线各自独立: 只关页脚线 页眉线在={footOff} 窗口 {windowW:0}->{w2:0} "
                  + $"眉线宽 {HeadDivider.ActualWidth:0}->{hDivAfter:0} "
                  + $"{(footOff && lenFollows ? "OK" : "FAIL")}");

        // ④b 正文边距 → PagePadding 与版心宽（版心宽受 40em 上限约束，故按 min 求期望；四向都要落到内边距）
        // ④a2 改过窗口宽，等布局落定再取基线（曾因量到过渡帧的版心而误报）
        await Task.Delay(200);
        UpdateLayout();
        double cwBefore = Page.ContentWidth;
        BodyMtSlider.Value = 16;
        BodyMbSlider.Value = 18;
        BodyMlSlider.Value = 24;
        BodyMrSlider.Value = 16;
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
        BodyMlSlider.Value = 202;
        BodyMrSlider.Value = 202;
        await Task.Delay(350);
        double winW1 = Page.ActualWidth, cwW1 = Page.ContentWidth;
        Width += 160;
        await Task.Delay(450);
        UpdateLayout();
        double winW2 = Page.ActualWidth, cwW2 = Page.ContentWidth;
        var sidePaper = Page.PagePadding;
        double cwW2Expect = Math.Min(Math.Max(1, winW2 - sidePaper.Left - sidePaper.Right),
                                     Page.FontSize * Page.MaxContentEms);
        bool resizeOk = winW2 - winW1 > 150 && cwW2 - cwW1 > 150
                        && Math.Abs(cwW2 - cwW2Expect) < 1.5;
        Width -= 160;
        await Task.Delay(450);
        UpdateLayout();
        lines.Add($"④c 窗口响应: 阅读区 {winW1:0}->{winW2:0} 版心 {cwW1:0}->{cwW2:0} "
                  + $"expect={cwW2Expect:0} {(resizeOk ? "OK" : "FAIL")}");

        // ⑤ 字距：与分页器同口径（自然宽 + 字距 × 字符数）量最宽行
        LetterSpacingSlider.Value = 0.12;
        await Task.Delay(400);
        double spacingEms = Page.LetterSpacingEms;
        double spacingPx = Page.FontSize * spacingEms;
        var tf = new Typeface(Page.FontFamily, FontStyles.Normal, Page.FontWeight, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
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
        Wt600.IsChecked = true;
        await Task.Delay(150);
        var heavy = Page.FontWeight;
        Wt400.IsChecked = true;
        await Task.Delay(150);
        var normal = Page.FontWeight;
        bool weightOk = heavy == FontWeights.SemiBold && normal == FontWeights.Normal;
        lines.Add($"⑥ 字重: 半粗={heavy} 常规={normal} {(weightOk ? "OK" : "FAIL")}");

        // ⑦ 自定义模板：占位符即时填充（输入即渲染）
        HeadCustom.IsChecked = true;
        await Task.Delay(150);
        HeadCustomBox.Text = "{章节}·第{本章页码}页";
        await Task.Delay(250);
        string customText = RunningHeadText.Text;
        bool customOk = HeadCustomRow.Visibility == Visibility.Visible
                        && customText.Length > 0 && !customText.Contains('{');
        lines.Add($"⑦ 自定义: row={HeadCustomRow.Visibility} 页眉=\"{customText}\" {(customOk ? "OK" : "FAIL")}");

        // ⑧ 恢复默认：取消不落地 → 确认后全回初始
        LetterSpacingSlider.Value = 0.2;
        await Task.Delay(150);
        OnResetTypo(this, new RoutedEventArgs());
        await Task.Delay(300);
        bool overlayShown = ConfirmOverlay.Visibility == Visibility.Visible;
        OnConfirmCancel(this, new RoutedEventArgs());
        await Task.Delay(300);
        bool cancelKept = ConfirmOverlay.Visibility == Visibility.Collapsed
                          && Math.Abs(Page.LetterSpacingEms - 0.2) < 0.005;
        OnResetTypo(this, new RoutedEventArgs());
        await Task.Delay(250);
        OnConfirmOk(this, new RoutedEventArgs());
        await Task.Delay(600);
        bool resetOk = Math.Abs(Page.LetterSpacingEms) < 0.005
                       && Math.Abs(Page.ParagraphGapEms - 0.55) < 0.005
                       && _typo.HeadAlign == HeadAlign.Left && _typo.FootAlign == FootAlign.Split
                       && _typo.HeadDivider && _typo.FootDivider && _typo.FontWeight == 400
                       && Math.Abs(_typo.HeadMt - 58) < 0.01 && Math.Abs(_typo.HeadMb - 12) < 0.01
                       && Math.Abs(_typo.FootMt - 12) < 0.01
                       && Math.Abs(_typo.HeadLen - 100) < 0.01 && Math.Abs(_typo.FootLen - 100) < 0.01
                       && Math.Abs(_typo.HeadMl - 202) < 0.01 && Math.Abs(_typo.HeadMr - 202) < 0.01
                       && Math.Abs(_typo.BodyMt - 10) < 0.01 && Math.Abs(_typo.BodyMb - 10) < 0.01
                       && Math.Abs(_typo.BodyMl - 202) < 0.01 && Math.Abs(_typo.BodyMr - 202) < 0.01
                       && Math.Abs(Page.PagePadding.Left - 202) < 0.01
                       && Math.Abs(Page.PagePadding.Right - 202) < 0.01
                       && Math.Abs(Page.PagePadding.Top - 10) < 0.01
                       && Math.Abs(Page.PagePadding.Bottom - 10) < 0.01;
        lines.Add($"⑧ 恢复默认: 确认框={overlayShown} 取消不落地={cancelKept} 全回初始={resetOk} "
                  + $"{(overlayShown && cancelKept && resetOk ? "OK" : "FAIL")}");
        Snap(dir, "13-typo-panel.png");

        // 收尾：二级 → 一级 → 关抽屉；再兜一次默认，确保配置不被探针改写
        CloseSub();
        CloseDrawer();
        await Task.Delay(300);
        lines.Add($"restored: head={_running.Head} foot={_running.Foot} "
                  + $"headAlign={_typo.HeadAlign} footAlign={_typo.FootAlign} weight={_typo.FontWeight}");

        File.WriteAllLines(Path.Combine(dir, "diag-typo.txt"), lines);
    }

    /// <summary>
    /// 进度拖动回退提示守卫（规范 v2.2 §3.5 / v2.3）。四条硬约束：
    /// ① 出现：浮层可见、文案含「回到」、水平居中且距底 76px；
    /// ② 页码：文案里的「第 N 页」是章内页码（N = 章内页序 + 1），不是全书绝对页码；
    /// ③ 点击：回到记录位置（此处即原地）并自行隐去；
    /// ④ 普通翻页：提示立即消失，探针不改变阅读位置。
    /// </summary>
    private async Task DumpJumpBackAsync(string dir)
    {
        var lines = new List<string>();
        int chapter = _currentChapter, page = _currentPage;

        // 制造「拖动前 ≠ 落点」的场景，再翻回原页
        await NextPageAsync();
        await Task.Delay(150);
        int movedChapter = _currentChapter, movedPage = _currentPage;
        await PrevPageAsync();
        await Task.Delay(200);
        bool backHome = _currentChapter == chapter && _currentPage == page;
        lines.Add($"铺垫: 翻页到 ch{movedChapter}p{movedPage} 后翻回 ch{_currentChapter}p{_currentPage} "
                  + $"{(backHome ? "OK" : "FAIL")}");

        long offset = CurrentGlobalOffset();
        ShowJumpBack((offset, chapter, page));
        await Task.Delay(400);
        string text = JumpBack.Content as string ?? string.Empty;
        Point jb = JumpBack.TranslatePoint(new Point(0, 0), ReaderPanel);
        double center = jb.X + JumpBack.ActualWidth / 2;
        double bottomGap = ReaderPanel.ActualHeight - (jb.Y + JumpBack.ActualHeight);
        bool shown = JumpBack.Visibility == Visibility.Visible && JumpBack.Opacity > 0.9
                     && text.Contains("回到");
        bool geometry = Math.Abs(center - ReaderPanel.ActualWidth / 2) < 1.5
                        && Math.Abs(bottomGap - 76) < 1.5;
        lines.Add($"① 出现: {JumpBack.Visibility} opacity={JumpBack.Opacity:0.00} text=\"{text}\" "
                  + $"{(shown ? "OK" : "FAIL")}");

        // 页码口径（规范 v2.3）：取章内第几页（= 底栏 x / y 的 x），不是全书绝对页码
        int localPage = page + 1;
        int absPage = AbsolutePageOf(chapter, page);
        bool pageOk = text.Contains($"第 {localPage} 页", StringComparison.Ordinal)
                      && (absPage == localPage || !text.Contains($"第 {absPage} 页", StringComparison.Ordinal));
        lines.Add($"   页码: 章内=第 {localPage} 页 全书绝对={absPage} {(pageOk ? "OK" : "FAIL")}");
        lines.Add($"   几何: 中线={center:0.0}/{ReaderPanel.ActualWidth / 2:0.0} 距底={bottomGap:0} (expect 76) "
                  + $"{(geometry ? "OK" : "FAIL")}");

        // ② 点击回退（此处记录位置就是当前页，等价于原地不动）
        OnJumpBackClick(this, new RoutedEventArgs());
        await Task.Delay(700);
        bool clickOk = _currentChapter == chapter && _currentPage == page
                       && JumpBack.Visibility == Visibility.Collapsed;
        lines.Add($"② 点击: ch{_currentChapter}p{_currentPage} (expect ch{chapter}p{page}) "
                  + $"隐藏={JumpBack.Visibility} {(clickOk ? "OK" : "FAIL")}");

        // ③ 普通翻页后立即消失（先翻一页再翻回，避免从首页跨章）
        ShowJumpBack((offset, movedChapter, movedPage));
        await Task.Delay(350);
        bool wasShown = JumpBack.Visibility == Visibility.Visible;
        await NextPageAsync();
        await Task.Delay(450);
        bool hidden = JumpBack.Visibility == Visibility.Collapsed;
        await PrevPageAsync();
        await Task.Delay(300);
        bool positionOk = _currentChapter == chapter && _currentPage == page;
        lines.Add($"③ 翻页隐藏: 出现={wasShown} 翻页后={JumpBack.Visibility} {(wasShown && hidden ? "OK" : "FAIL")}  "
                  + $"位置未漂移={(positionOk ? "OK" : "FAIL")} (ch{_currentChapter}p{_currentPage})");

        File.WriteAllLines(Path.Combine(dir, "diag-jumpback.txt"), lines);
    }
}
#endif
