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

            // 3. 方案 A：通过书卡左上角悬停勾选按钮进入多选并默认勾选该书（长按已改为打开详情页）
            var pressCard = Descendants<Button>(ShelfView.BookGrid).First();
            var hoverSelect = FindDescendantByName<Button>(pressCard, "HoverSelectButton")!;
            hoverSelect.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(120);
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
            // 精确调整窗口高度：让视口高度比内容高度多出约 16px（无滚动条），进入多选后底部留白 +48px 必触发滚动条出现
            double originalH = _window.Height;
            Shelf.CardWidth = 185;
            await Task.Delay(120);
            _window.UpdateLayout();
            double chromeOverhead = _window.ActualHeight - ShelfView.ShelfScrollViewer.ViewportHeight;
            double targetH = Math.Max(_window.MinHeight,
                Math.Ceiling(chromeOverhead + ShelfView.ShelfScrollViewer.ExtentHeight + 16));
            _window.Height = targetH;
            await Task.Delay(160);
            _window.UpdateLayout();
            var visBefore = ShelfView.ShelfScrollViewer.ComputedVerticalScrollBarVisibility;
            double vwBefore = ShelfView.ShelfScrollViewer.ViewportWidth;
            double bodyWBefore = ShelfView.ShelfBody.ActualWidth;
            double gridWBefore = ShelfView.BookGrid.ActualWidth;

            var card = Descendants<Button>(ShelfView.BookGrid).First();
            // 方案 A：通过书卡左上角悬停勾选按钮进入多选，检查浮层滚动条出现不闪动
            var hoverSelect = FindDescendantByName<Button>(card, "HoverSelectButton")!;
            hoverSelect.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(120);
            var visAfter = ShelfView.ShelfScrollViewer.ComputedVerticalScrollBarVisibility;
            double vwAfter = ShelfView.ShelfScrollViewer.ViewportWidth;
            double bodyWAfter = ShelfView.ShelfBody.ActualWidth;
            double gridWAfter = ShelfView.BookGrid.ActualWidth;
            bool scrollbarAppeared = visBefore != Visibility.Visible && visAfter == Visibility.Visible;
            bool stable = Math.Abs(vwAfter - vwBefore) < 0.5
                          && Math.Abs(bodyWAfter - bodyWBefore) < 0.5
                          && Math.Abs(gridWAfter - gridWBefore) < 0.5;
            Add("⑰ 进入多选触发滚动条出现不闪动", scrollbarAppeared && stable,
                $"滚动条={visBefore}→{visAfter} 宽度={vwBefore:F0}→{vwAfter:F0}/"
                + $"{bodyWBefore:F0}→{bodyWAfter:F0}/{gridWBefore:F0}→{gridWAfter:F0} 窗高={_window.Height:F0}");
            Shelf.ExitBookBatchModeCommand.Execute(null);
            Shelf.CardWidth = ShelfViewModel.DefaultCardWidth;
            if (Shelf.PendingCardWidthSave is { } resetSave) await resetSave;
            _window.Height = originalH;
            await Task.Delay(150);
        }

        // ---- ⑮ 长按书籍启动多选：批量复制多目标 / 移出本书架 / 从书库删除，完成后自动退出 ----
        {
            // 走真实按钮入口（ButtonAutomationPeer.Invoke 会执行 Command），而不是只转发 ClickEvent
            static void Invoke(Button button)
                => ((System.Windows.Automation.Provider.IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
            // 方案 A：通过书卡左上角悬停勾选按钮进入多选（长按改为打开详情页）
            async Task SelectCardForBatchAsync(Button card)
            {
                var hoverSelect = FindDescendantByName<Button>(card, "HoverSelectButton")!;
                hoverSelect.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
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
            await SelectCardForBatchAsync(firstCard);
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
            await SelectCardForBatchAsync(flipCard);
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
            await SelectCardForBatchAsync(hostCard);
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
            await SelectCardForBatchAsync(deleteCard);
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

        // ---- ⑲ 书卡自定义大小（弹层 / 快捷档 / 每书架独立持久化） ----
        {
            var sizeShelf = await _library.CreateShelfAsync("尺寸测试架");
            try
            {
                await Shelf.RefreshAsync();
                bool defaultOk = Math.Abs(Shelf.CardWidth - 150) < 0.5;
                Shelf.ToggleCardSizePopupCommand.Execute(null);
                await Task.Delay(120);
                bool popupOpened = Shelf.IsCardSizePopupOpen && ShelfView.CardSizePopup.IsOpen;
                SnapPopup(dir, "25s-shelf-card-size-popup.png", ShelfView.CardSizePopup);

                Shelf.SetCardSizePresetCommand.Execute(ShelfViewModel.SmallCardWidth);
                if (Shelf.PendingCardWidthSave is { } s1) await s1;
                bool smallOk = Math.Abs(Shelf.CardWidth - 120) < 0.5 && Shelf.IsCardSizeSmall;

                Shelf.SetCardSizePresetCommand.Execute(ShelfViewModel.LargeCardWidth);
                if (Shelf.PendingCardWidthSave is { } s2) await s2;
                bool largeOk = Math.Abs(Shelf.CardWidth - 195) < 0.5 && Shelf.IsCardSizeLarge;
                Shelf.ClosePopupsCommand.Execute(null);

                await Shelf.SelectShelfAsync(sizeShelf.Id);
                bool customShelfDefaultOk = Math.Abs(Shelf.CardWidth - 150) < 0.5;
                Shelf.CardWidth = 180;
                if (Shelf.PendingCardWidthSave is { } s3) await s3;

                await Shelf.SelectShelfAsync(null);
                bool allRestoredOk = Math.Abs(Shelf.CardWidth - 195) < 0.5;

                await Shelf.SelectShelfAsync(sizeShelf.Id);
                bool customRestoredOk = Math.Abs(Shelf.CardWidth - 180) < 0.5;

                Add("⑲ 书卡自定义大小弹层与每书架独立持久化",
                    defaultOk && popupOpened && smallOk && largeOk
                    && customShelfDefaultOk && allRestoredOk && customRestoredOk,
                    $"默认={defaultOk} 弹层={popupOpened} 小={smallOk} 大={largeOk} "
                    + $"新架默认={customShelfDefaultOk} 切回全部={allRestoredOk} 切回新架={customRestoredOk}");
            }
            finally
            {
                Shelf.ClosePopupsCommand.Execute(null);
                await _library.DeleteShelfAsync(sizeShelf.Id);
                await Shelf.SelectShelfAsync(null);
                Shelf.CardWidth = ShelfViewModel.DefaultCardWidth;
                if (Shelf.PendingCardWidthSave is { } sf) await sf;
                await Shelf.RefreshAsync();
            }
        }

        // ---- ⑳ 书籍详情页全流程（长按进详情 / 真实目录 / 元数据持久化 / 大图与 Esc / 跳章） ----
        {
            await Shelf.SelectShelfAsync(null);
            await Shelf.RefreshAsync();
            await Task.Delay(150);
            _window.UpdateLayout();

            var detailFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var detailPressDown = typeof(ShelfView).GetMethod("OnBookCardPressDown", detailFlags)!;
            var firstCard = Descendants<Button>(ShelfView.BookGrid).First();
            detailPressDown.Invoke(ShelfView, [firstCard, new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
                Source = firstCard,
            }]);
            await Task.Delay(450);
            firstCard.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
                Source = firstCard,
            });
            firstCard.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(150);

            bool detailOpened = _shell.IsDetailOpen && !Shelf.IsBookBatchMode && !Reader.IsBookOpen;
            if (_shell.BookDetail.PendingTocLoad is { } tocTask) await tocTask;
            await Task.Delay(150);
            bool tocLoaded = _shell.BookDetail.TocItems.Count > 0 && !_shell.BookDetail.IsTocLoading;

            // 回归断言：长按进入详情页后若松开鼠标恰好落在目录行上（无前置 MouseDown），不得误触发跳章
            _window.UpdateLayout();
            var firstChapterItem = _shell.BookDetail.TocItems.OfType<ChapterItemVm>().FirstOrDefault();
            bool orphanUpIgnored = false;
            if (firstChapterItem is not null
                && _window.BookDetailView.DetailChapterList.ItemContainerGenerator.ContainerFromItem(firstChapterItem) is ListBoxItem firstRow)
            {
                firstRow.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
                    Source = firstRow,
                });
                await Task.Delay(120);
                orphanUpIgnored = _shell.IsDetailOpen && !Reader.IsBookOpen;
            }

            // 回归断言：作者行/简介卡各一枚「修改」按钮（位于右端 / 右下角）；默认只读不可点选直接输入，
            // 点按钮进入编辑并聚焦（光标至文末），点页面其他位置退出编辑并自动保存
            _window.UpdateLayout();
            var detailView = _window.BookDetailView;
            var authorBox = detailView.AuthorTextBox;
            var authorEditButton = detailView.AuthorEditButton;
            var descBox = detailView.DescriptionTextBox;
            var descEditButton = detailView.DescriptionEditButton;
            bool viewReadonly = authorBox.IsReadOnly && !authorBox.IsHitTestVisible && !authorBox.Focusable
                                && descBox.IsReadOnly && !descBox.IsHitTestVisible && !descBox.Focusable;
            Point authorBtnPos = authorEditButton.TranslatePoint(new Point(0, 0), detailView);
            Point authorBoxPos = authorBox.TranslatePoint(new Point(0, 0), detailView);
            Point descBtnPos = descEditButton.TranslatePoint(new Point(0, 0), detailView);
            Point descBoxPos = descBox.TranslatePoint(new Point(0, 0), detailView);
            bool authorBtnOnRight = authorEditButton.Visibility == Visibility.Visible
                                    && authorBtnPos.X >= authorBoxPos.X + authorBox.ActualWidth;
            double descRightDelta = Math.Abs((descBtnPos.X + descEditButton.ActualWidth)
                                             - (descBoxPos.X + descBox.ActualWidth));
            bool descBtnBottomRight = descEditButton.Visibility == Visibility.Visible
                                      && descBtnPos.Y >= descBoxPos.Y + descBox.ActualHeight
                                      && descRightDelta <= 4;

            static void ClickAway(FrameworkElement target) =>
                target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseDownEvent,
                    Source = target,
                });

            _shell.BookDetail.Author = "待存作者";
            _shell.BookDetail.Description = "待存简介文本";
            await Task.Delay(60);
            _window.UpdateLayout();

            // 作者：点「修改」进入编辑并聚焦，输入后点标题（页面其他位置）→ 退出编辑并自动保存
            authorEditButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            bool authorEditing = !authorBox.IsReadOnly && authorBox.IsHitTestVisible
                                 && authorBox.Text.Length > 0 && authorBox.CaretIndex == authorBox.Text.Length;
            authorBox.Text = "按钮编辑作者";
            ClickAway(detailView.DetailTitle);
            if (_shell.BookDetail.PendingMetadataSave is { } authorSave) await authorSave;
            await Task.Delay(80);
            bool authorExited = authorBox.IsReadOnly && !authorBox.IsHitTestVisible && !authorBox.Focusable
                                && _shell.BookDetail.Author == "按钮编辑作者"
                                && _shell.BookDetail.Book?.Author == "按钮编辑作者";
            string authorDiag = $"只读回退={authorBox.IsReadOnly}/{authorBox.IsHitTestVisible}/{authorBox.Focusable} "
                                + $"vm作者=「{_shell.BookDetail.Author}」书作者=「{_shell.BookDetail.Book?.Author}」";

            // 简介：点「修改」进入编辑并聚焦，点页面其他位置 → 退出编辑
            descEditButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            bool descEditing = !descBox.IsReadOnly && descBox.IsHitTestVisible
                               && descBox.Text.Length > 0 && descBox.CaretIndex == descBox.Text.Length;
            ClickAway(detailView.DetailTitle);
            await Task.Delay(80);
            bool descExited = descBox.IsReadOnly && !descBox.IsHitTestVisible && !descBox.Focusable;

            Add("⑳a 详情页作者/简介「修改」按钮位置、只读与点击别处退出编辑",
                viewReadonly && authorBtnOnRight && descBtnBottomRight
                && authorEditing && authorExited && descEditing && descExited,
                $"默认只读={viewReadonly} 作者按钮在右={authorBtnOnRight}(差={authorBtnPos.X - (authorBoxPos.X + authorBox.ActualWidth):F0}) "
                + $"简介按钮右下={descBtnBottomRight}(下移={descBtnPos.Y - (descBoxPos.Y + descBox.ActualHeight):F0},右差={descRightDelta:F1}) "
                + $"作者编辑={authorEditing} 作者点别处退出并保存={authorExited}({authorDiag}) 简介编辑={descEditing} 简介点别处退出={descExited}");

            _shell.BookDetail.Author = "墨阅测试作者";
            _shell.BookDetail.Description = "这是一段用于验证持久化的书籍简介。";
            await _shell.BookDetail.FlushPendingMetadataAsync();

            SetThemeForProbe("纸白");
            await Task.Delay(120);
            Snap(dir, "25t-book-detail-paper.png");
            SetThemeForProbe("夜间");
            await Task.Delay(120);
            Snap(dir, "25u-book-detail-night.png");
            SetThemeForProbe("纸白");

            // 大图预览与 Esc 逐级退出
            _shell.BookDetail.OpenCoverPreviewCommand.Execute(null);
            await Task.Delay(100);
            bool previewOpened = _shell.BookDetail.IsCoverPreviewOpen;
            _shell.EscapeCommand.Execute(null);
            await Task.Delay(80);
            bool escClosedPreview = !_shell.BookDetail.IsCoverPreviewOpen && _shell.IsDetailOpen;
            _shell.EscapeCommand.Execute(null);
            await Task.Delay(100);
            bool escClosedDetail = !_shell.IsDetailOpen && !_shell.IsReaderOpen;

            // 重新进入验证作者/简介已持久化，然后点击第 2 章直跳阅读页
            var targetVm = Shelf.Books[0];
            Shelf.OpenBookDetailCommand.Execute(targetVm);
            await WaitUntilAsync(() => _shell.IsDetailOpen, 2000);
            if (_shell.BookDetail.PendingTocLoad is { } tocTask2) await tocTask2;
            bool metadataPersisted = _shell.BookDetail.Author == "墨阅测试作者"
                                     && _shell.BookDetail.Description == "这是一段用于验证持久化的书籍简介。";

            var secondChapter = _shell.BookDetail.TocItems.OfType<ChapterItemVm>().Skip(1).FirstOrDefault();
            bool jumpedToChapter = false;
            if (secondChapter is not null)
            {
                _shell.BookDetail.OpenChapterCommand.Execute(secondChapter);
                await WaitUntilAsync(() => _shell.IsReaderOpen && Reader.CurrentPage is not null, 4000);
                await Task.Delay(250);
                jumpedToChapter = _shell.IsReaderOpen
                                  && Reader.CurrentPage?.ChapterIndex == secondChapter.Index
                                  && Reader.CurrentPage?.PageIndex == 0;
                await _shell.CloseReaderCommand.ExecuteAsync(null);
            }

            // 还原元数据
            await _library.UpdateBookMetadataAsync(targetVm.Book.Id, null, null);
            await Shelf.RefreshAsync();

            Add("⑳ 书籍详情页长按进入、目录、元数据与跳章",
                detailOpened && tocLoaded && orphanUpIgnored && previewOpened && escClosedPreview
                && escClosedDetail && metadataPersisted && jumpedToChapter,
                $"长按打开={detailOpened} 目录={tocLoaded}({_shell.BookDetail.TocItems.Count}) "
                + $"孤立松手忽略={orphanUpIgnored} "
                + $"大图={previewOpened} Esc退大图={escClosedPreview} Esc退详情={escClosedDetail} "
                + $"元数据保留={metadataPersisted} 跳章={jumpedToChapter}");
        }

        File.WriteAllLines(Path.Combine(dir, "diag-shelf.txt"), lines);
    }
}
#endif
