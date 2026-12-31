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
        // 无边框窗口高度增大后，最后 1 帧虚拟化估算可能需额外一次布局落定
        _window.UpdateLayout();
        await Task.Delay(150);
        lines.Add(DescribeToc("① 打开目录", target, expectScrolled: true));

        // ② 滚动到第二卷中间：吸顶卷头切换为第二卷
        int mid = Math.Max(0, target - 5);   // 第 16 章：仍在第二卷内
        ScrollToRow(mid, extra: 10);
        await Task.Delay(350);
        lines.Add(DescribeSticky("② 滚到第二卷中段", mid, expectVisible: true));

        // ③ 真实卷头到达视口顶部：吸顶层隐藏，由真实卷头接管（不出现两行卷头）
        var lastGroup = Reader.TocGroups.Count > 0 ? Reader.TocGroups[^1] : null;
        // 若最后一卷总高小于视口高度，它本身无法滚至 y=0；此时改选下方内容充足的中间卷验证交界接管
        var handoffGroup = lastGroup;
        if (lastGroup is not null && Reader.TocGroups.Count >= 2)
        {
            double maxOffset = TocScrollableHeight();
            if (RowTop(TocPos(lastGroup)) > maxOffset + 1)
                handoffGroup = Reader.TocGroups[^2];
        }
        if (lastGroup is not null && handoffGroup is not null)
        {
            ScrollToOffset(RowTop(TocPos(handoffGroup)));
            await Task.Delay(300);
            // 像素虚拟化混合行高时未实现的卷头按章节行高估算，落点会偏几像素：
            // 按卷头容器的真实位置校正到视口顶部，等价于用户把卷头正好滚到顶
            for (int k = 0; k < 4; k++)
            {
                if (list.ItemContainerGenerator.ContainerFromItem(handoffGroup) is not ListBoxItem topRow) break;
                double y = topRow.TranslatePoint(new Point(0, 0), list).Y;
                if (Math.Abs(y) <= 1.5) break;
                ScrollToc(sv => sv.ScrollToVerticalOffset(sv.VerticalOffset + y));
                await Task.Delay(200);
            }
            bool handoff = sticky.Visibility != Visibility.Visible && RealHeaderAtTop(handoffGroup);
            lines.Add($"③ 真实卷头接管: sticky={sticky.Visibility} 真实卷头在顶={RealHeaderAtTop(handoffGroup)} "
                      + $"{(handoff ? "OK" : "FAIL")}");

            // ④ 两卷交界处：略滚过卷头，吸顶卷头已切换为该卷
            ScrollToc(sv => sv.ScrollToVerticalOffset(sv.VerticalOffset + 12));
            await Task.Delay(350);
            lines.Add(DescribeSticky("④ 两卷交界吸顶", Reader.Chapters[handoffGroup.StartChapter].Index, expectVisible: true));
            Snap(dir, "04c-drawer-toc-boundary.png");

            // ⑤ 收起当前卷（列表内卷头按钮与吸顶卷头绑定同一个命令）：章节行隐藏、选中清空、
            //    阅读位置不变；卷头落在视口底部，上方由前面展开卷的章节填满，顶部吸顶仍有卷头
            // 若上面为测交界切到了中间卷，先把最后一卷滚动回视口内再点它收起
            if (!ReferenceEquals(handoffGroup, lastGroup))
            {
                ScrollToOffset(TocScrollableHeight());
                await Task.Delay(250);
            }
            var groupButton = list.ItemContainerGenerator.ContainerFromItem(lastGroup) is ListBoxItem groupRow
                ? FindDescendant<Button>(groupRow) : null;
            var currentChapter = Reader.Chapters[target];
            int beforeChapter = Position.Chapter;
            bool wiring = groupButton is not null && groupButton.Command is not null
                          && groupButton.CommandParameter == lastGroup
                          && sticky.Command is not null
                          && ReferenceEquals(sticky.CommandParameter, sticky.Content)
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

        double RoundRowH(double dip)
        {
            double scale = VisualTreeHelper.GetDpi(list).DpiScaleY;
            return scale > 0 ? Math.Round(dip * scale) / scale : dip;
        }

        double ListViewportBottom()
            => FindDescendant<ScrollContentPresenter>(list) is { } scp
                ? scp.TranslatePoint(new Point(0, scp.ActualHeight), list).Y
                : list.ActualHeight;

        double RowTop(int tocPosition)
        {
            double groupH = RoundRowH(34);
            double chapterH = RoundRowH(38);
            double y = 0;
            for (int i = 0; i < tocPosition && i < Reader.TocItems.Count; i++)
            {
                y += Reader.TocItems[i] switch
                {
                    TocGroupVm => groupH,
                    _ => chapterH,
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
            return p.Y >= -0.5 && Math.Abs(p.Y + row.ActualHeight - ListViewportBottom()) <= 1.5;
        }

        bool RowAtBottom(ChapterItemVm chapter)
        {
            if (list.ItemContainerGenerator.ContainerFromItem(chapter) is not ListBoxItem row) return false;
            var p = row.TranslatePoint(new Point(0, 0), list);
            double stickyHeight = sticky.Visibility == Visibility.Visible ? sticky.ActualHeight : 0;
            return p.Y >= stickyHeight - 0.5
                   && Math.Abs(p.Y + row.ActualHeight - ListViewportBottom()) <= 1.5;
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
            // 虚拟化像素滚动的可滚动高度按已实现行估算，高 DPI 下与理论行高存在数像素舍入差；
            // 若末章容器实际贴底也说明底部无空白
            bool lastAtBottom = Reader.Chapters.Count > 0 && RowAtBottom(Reader.Chapters[^1]);
            bool noBlank = offset <= Math.Max(0, total - viewport) + 4 || lastAtBottom;
            bool ok = index == expectedChapter && visible && offsetOk && topOk && noBlank;
            return $"{label}: 选中={index}(expect {expectedChapter}) offset={offset:0}/{scroller?.ScrollableHeight:0} 视口高={viewport:0} "
                   + $"当前行=[{rowTop:0},{rowBottom:0}] 可见={(visible ? "是" : "否")} "
                   + $"顶部={(topOk ? "正确" : "错误")} 无空白={(noBlank ? "是" : "否")} {(ok ? "OK" : "FAIL")}";
        }
    }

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

}
#endif
