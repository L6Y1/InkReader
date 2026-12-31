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

internal sealed partial class UiProbe
{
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
            ("右上角窗口三键", w - 20, 4,     false),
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

        double topW = ReaderView.ChromeTop.ActualWidth;
        double botW = ReaderView.ChromeBottom.ActualWidth;
        bool widthFixed = !double.IsNaN(ReaderView.ChromeTop.Width) && Math.Abs(topW - botW) < 1;
        lines.Add($"顶栏等宽底栏: top={topW:0} bottom={botW:0} fixed={!double.IsNaN(ReaderView.ChromeTop.Width)} "
                  + $"{(widthFixed ? "OK" : "FAIL")}");
        bool titleInStarCol = ReaderView.ReaderTitle.Parent is System.Windows.Controls.Grid g
                              && g.ColumnDefinitions.Count >= 3
                              && g.ColumnDefinitions[1].Width.IsStar;
        lines.Add($"标题列定宽弹性: {titleInStarCol} {(titleInStarCol ? "OK" : "FAIL")}");
        bool sameRadius = ReaderView.ChromeTop.CornerRadius == ReaderView.ChromeBottom.CornerRadius;
        lines.Add($"顶底圆角一致: top={ReaderView.ChromeTop.CornerRadius.TopLeft:0} bottom={ReaderView.ChromeBottom.CornerRadius.TopLeft:0} "
                  + $"{(sameRadius ? "OK" : "FAIL")}");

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

}
#endif
