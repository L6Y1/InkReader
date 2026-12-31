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

        // ⑩ 字号范围（10–48）+ 正文字体设置弹窗 + 字体导入弹窗（全在探针临时目录内完成，不碰正式字体目录）
        bool rangeOk = Math.Abs(SettingsViewModel.MinFontSize - 10) < 0.01
                       && Math.Abs(SettingsViewModel.MaxFontSize - 48) < 0.01
                       && Math.Abs(Drawer.PanelSetHost.SetHome.FontSizeSlider.Minimum - 10) < 0.01
                       && Math.Abs(Drawer.PanelSetHost.SetHome.FontSizeSlider.Maximum - 48) < 0.01
                       && Math.Abs(SubTypo.TypoTextPane.TySizeSlider.Minimum - 10) < 0.01
                       && Math.Abs(SubTypo.TypoTextPane.TySizeSlider.Maximum - 48) < 0.01;
        Settings.FontSize = 48;
        await Task.Delay(80);
        bool maxApplied = Math.Abs(Page.FontSize - 48) < 0.01;
        Settings.FontSize = 10;
        await Task.Delay(80);
        bool minApplied = Math.Abs(Page.FontSize - 10) < 0.01;
        Settings.FontSize = 19;
        await Task.Delay(120);
        lines.Add($"⑩ 字号范围: 10–48绑定={rangeOk} 48生效={maxApplied} 10生效={minApplied} "
                  + $"{(rangeOk && maxApplied && minApplied ? "OK" : "FAIL")}");

        var fm = Settings.FontManager;
        fm.Open();
        await Task.Delay(220);
        _window.UpdateLayout();
        bool fmOpen = fm.IsOpen && _window.FontManagerDialog.Visibility == Visibility.Visible
                      && fm.FilteredFonts.Count >= Settings.Fonts.Count;
        Snap(dir, "13d-font-manager.png");

        fm.OpenImport();
        await Task.Delay(180);
        _window.UpdateLayout();
        string fakeTxt = Path.Combine(dir, "bad-font.txt");
        File.WriteAllText(fakeTxt, "not a font");
        string srcSysFont = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "georgia.ttf");
        string tempTtf = Path.Combine(dir, "probe-sample.ttf");
        bool hasSampleTtf = File.Exists(srcSysFont);
        if (hasSampleTtf) File.Copy(srcSysFont, tempTtf, overwrite: true);
        var queue = hasSampleTtf ? new[] { fakeTxt, tempTtf } : new[] { fakeTxt };
        fm.AddFiles(queue);
        await Task.Delay(150);
        _window.UpdateLayout();
        bool importQueueOk = fm.IsImportOpen
                             && _window.FontImportDialog.Visibility == Visibility.Visible
                             && fm.PendingItems.Any(p => p.IsInvalid)
                             && (!hasSampleTtf || fm.PendingItems.Any(p => p.IsReady));
        Snap(dir, "13e-font-import.png");

        bool importApplyOk = true;
        bool deleteFallbackOk = true;
        if (hasSampleTtf)
        {
            await fm.ConfirmImportAsync();
            await Task.Delay(250);
            _window.UpdateLayout();
            var imported = fm.ImportedOptions.FirstOrDefault();
            importApplyOk = imported is not null
                            && !fm.IsImportOpen
                            && Settings.SelectedFont.Name == imported.Name
                            && Settings.IsCustomActiveFont
                            && SubTypo.TypoTextPane.CustomActiveFontBadge.Visibility == Visibility.Visible;
            if (imported?.ImportedId is { } importedId)
            {
                await fm.DeleteImportedAsync(importedId);
                await Task.Delay(200);
                deleteFallbackOk = fm.ImportedOptions.Count == 0
                                   && Settings.SelectedFont.Name == Settings.Fonts[0].Name
                                   && !Settings.IsCustomActiveFont;
            }
        }
        else
        {
            fm.CloseImport();
        }

        // Esc 先关导入（若仍开），再关字体设置弹窗
        bool escClosedManager = fm.HandleEscape() && !fm.IsOpen
                                && _window.FontManagerDialog.Visibility == Visibility.Collapsed;
        lines.Add($"⑪ 字体弹窗与导入: 管理器={fmOpen} 导入队列={importQueueOk} "
                  + $"导入生效={importApplyOk} 删除回退={deleteFallbackOk} Esc关闭={escClosedManager} "
                  + $"{(fmOpen && importQueueOk && importApplyOk && deleteFallbackOk && escClosedManager ? "OK" : "FAIL")}");

        // 收尾：二级 → 一级 → 关抽屉；再兜一次默认，确保配置不被探针改写
        Settings.CloseSubPage();
        _shell.CloseDrawer();
        await Task.Delay(300);
        var rm = running.Model;
        lines.Add($"restored: head={rm.Head} foot={rm.Foot} "
                  + $"headAlign={m.HeadAlign} footAlign={m.FootAlign} weight={m.FontWeight}");

        File.WriteAllLines(Path.Combine(dir, "diag-typo.txt"), lines);
    }
}
#endif
