# 踩坑清单（Pitfalls）

> **历史文档（2026-12-10 归档）**：本文档已拆分到新的文档中，不再追加内容。
> 仍然有效的实现规则已并入 `docs/conventions.md` 第 8 节；验证方法已并入 `docs/testing.md`；尚未解决的问题见 `docs/known-issues.md`；长期决策见 `docs/decisions.md`。本文档只作历史参考。

> 由 HANDOFF §7 迁出。改代码前请读。新坑按编号追加到这里，不进 HANDOFF。
> 最后更新：2026-12-08。

1. **不要用正则改 XAML**。一次 `re.search` 替换自闭合标签曾吞掉 400+ 行。事故可从 `.workbuddy/file-history/<sessionId>/<hash>@vN` 回滚，再手动重放补丁。
2. **隐式 `ListBox` 样式必须显式覆盖 `Foreground`**。WPF 主题默认样式给 ListBox 设了系统黑，列表文字会继承黑色（夜间黑底黑字，对比度仅 1.2:1）。
3. **图标 Stroke 绑定用 `AncestorType=Control`**。原来绑 `FrameworkElement`，在 `ContentPresenter` 内取不到 Foreground，图标全部隐形。Border 内图标需显式给 `Ink.Text2`。
4. **`SolidColorBrush` 不能在建构造期创建**。`ReaderThemes` 的刷子必须懒加载：`public SolidColorBrush AccentBrush => _accentBrush ??= new SolidColorBrush(Accent);`
5. **分页器可能拿到 1px 高度**（页面尚未布局），需 `InvalidatePagerIfResized()` 守卫：仅当版心尺寸变化 >0.5 才重排，并在 `OpenBookAsync` 后补一次重排。
6. **XAML 注释里不能出现 `--`**，会破坏 XML（项目里用 `·` 替代）。
7. **属性本地值会压过触发器**。目录页数原先把 `Foreground` 写成属性本地值，导致 `IsCurrent` 触发器失效；改为样式基值才生效。
8. **文本次要色在小字/选中底上的对比度**：夜间 `text-2` 在 `surface` 上 4.85:1（达标），但压在 `accent-soft` 选中底上只有 3.65:1，故 `ListSecondaryText` 在选中态提亮到 `text`（≈6.8:1）。
9. **计时器要在 early return 之前判断该不该重启**。`ShowChrome` 曾经写成「先 `_chromeTimer.Stop()`，再 `if (已可见) return`，末尾才 `Start()`」——鼠标进热区后再动一下就把计时器永久停掉，自动隐藏彻底失效。凡是「进方法先 Stop、中途 return、末尾 Start」的结构都要先走一遍所有 return 路径。
10. **不要给面板设 `Cursor`**。光标按视觉树自下向上解析：给 `ReaderPanel` 设 `Cursors.None` 想「沉浸式隐藏光标」，一来被九宫格 cell 的 `Hand` 盖掉（写了也没用），二来会**向下泄漏**——抽屉空白区、遮罩这些没自己光标的子元素全变成隐形光标。已删除该赋值，光标只由各控件自己决定；真要全局隐藏得用 `Mouse.OverrideCursor`。
11. **鼠标捕获与 ToolTip 弹层会让 `Window.MouseLeave` 误报**。拖 Slider 时指针飘出窗口、或 ToolTip 单独一个 HWND，都会触发 `MouseLeave`。判断「真的离开了」要同时满足：左键没按下、且 `Mouse.GetPosition` 落在版面矩形之外。
12. **`TranslatePoint` 量到的是含 `RenderTransform` 的位置**。边栏隐藏时 `ChromeTopShift` 有 -12px 位移，此时量出的原点是 y=2 而非 XAML 里的 14。`InChromeHull` 复用它，所以隐藏态与可见态之间天然有 12px 滞回——是好事（防抖），但别误以为是坐标系算错。探针 `DumpChromeTrigger` 里先 `ShowChrome()` + 等 300ms 动画落定再量。
13. **改隐式 `Slider` 样式会牵动全应用**。给底栏加「已读段填充」时若直接改隐式样式，设置面板的字号滑块也会变成红条（原型里没有）。要改外观就加键控样式（`InkSeekSlider`，`BasedOn="{StaticResource {x:Type Slider}}"`），只把用到的那个实例指过去。
14. **别用 `Auto` 列给「长度会变的文本」排版**。右侧页码位数一变，中间列的宽度就跟着变，翻页时滑块长度肉眼可见地跳。文本侧一律「定宽/等分槽 + `MaxWidth` + 省略号」。
15. **`*` 列在「内容自适应宽」的容器里会失稳**。底栏框改成贴合内容后，`* / Auto / *` 三列在测量时把 `*` 塌成内容宽（空列 = 0）、排版时又按剩余空间重分，页码可能被挤压。自适应容器里的对称占位要用**定宽列**（`Width="120"`），测量与排版两种模式下行为一致。
16. **探针跑完必须关窗**。`tools/verify.sh` 第 3 关是 `dotnet run` 后**同步等进程退出**再查 `diag*.txt` 的；`ProbeAsync` 结束时若不 `Application.Current.Shutdown()`，窗口常驻、门禁就永远挂在那里（表现为 verify 跑十几分钟没输出、`artifacts/verify` 里文件却已写全）。
17. **`ControlTemplate` 里的 `x:Name` 不是代码后置字段**。模板内的元素（如回退胶囊的 `JumpBackText`）生成编译错误 `CS0103 不存在名称`；要么在模板外用 `TemplateBinding Content` 把值传进去，要么 `Template.FindName("X", control)` 且必须在模板应用之后。
18. **原型 `flex:1 + nowrap` 的分段控件照抄会裁字**。页脚「内容」有五段（页码·进度 / 页码 / 进度 / 自定义 / 隐藏），322 宽抽屉里等分放不下、`nowrap` 会把最后一段推出可见区（点不到）。改用 `WrapPanel`：每段保持自身宽度，挤不下就折行；`diag-typo.txt` ①b 守这条（段数 5 + 最右 ≤ 可用宽）。
19. **折行「避头」规则允许一行刻意超出 1 个字符**。`WrapParagraphMapped` 为避免收尾标点落到行首会多带一个字符，因此行宽可能略大于 `ContentWidth`（不是排版 bug）。给字距/行宽写守卫时容差按 **一个字宽** 算，别用 0.5px；`diag-typo.txt` ⑤ 会在超出一个整字时 FAIL。
20. **「固定 5% 带子 + 像素边距」是两种互斥的布局模型**。把边距做成 Border `Padding`、线做成 Border 边框时：文字在带子里垂直居中（padding 只挪半个量）、线的位置被行高钉死、隐藏内容也不会让正文吃到空间。用户说的「上边距 = 内容距窗口顶」「下边距 = 内容距分隔线」在这种模型里根本表达不出来。要按几何距离做，必须换 `Auto / * / Auto` + 独立 `Rectangle` 线 + 空行间隔；代价是隐藏边栏会重排（行数变化），这是必然结果，别再按「隐藏不重排」写守卫。正文本体另有上下留白（`BodyMt`/`BodyMb`，默认各 10px，走 `Page.PagePadding`）：线隐藏时「眉→文」= 页眉下边距 + 正文上边距，守卫按两段之和算（`diag-typo.txt` ③）。

21. **把「固定 em 上限」当版心，边距滑块就成了摆设**。版心钉死 40em（760px）、左右边距上限只有 80px 时，只要窗口比上限宽，调边距最多挪动整块居中位置，行长一 px 都不变——用户会直接报「边距无用、窗口变了正文不变」。行宽必须跟窗口走：`宽度 = min(阅读区 − 左右边距, 字号 × 上限em)`，上限只给超宽屏兜底（72em），默认值交给左右边距（202）。探针 ④b 守「收窄边距 → 行长变宽」，④c 守「窗口 +160 → 行长 +160」。

22. **「线恒居中」和「左右边距各自独立」不能同时满足**。居中的定义就是两侧空白相等，所以一旦让左右间距各自生效，线必然偏移；让线居中，左右必须相等。正确的做法是把左右间距定义成**两侧最小留白**（硬下限），`L = min(W × 长度%, W − 2 × max(左, 右))`，居中后两侧实际留白都是 `(W − L) / 2`——左 60 / 右 24 的结果是两侧各 60，不是「左边 60、右边 24」。别在 UI 上给用户「左右分别调能拉出不对称线」的暗示，也别忘了 0% 与「窗口比两侧留白还窄」时线宽要夹到 0（不能出负宽）。

23. **`Slider` 的 `IsMoveToPointEnabled` 会把「点击」从你手里抢走**。本项目**隐式 `Slider` 样式就开了它**（`Styles.xaml`，`IsMoveToPointEnabled=True`），`InkSeekSlider` 是 `BasedOn` 继承，所以底栏进度条一直带着它。WPF 的实现（`Slider.OnPreviewMouseLeftButtonDown`）是：
    ```csharp
    if (IsMoveToPointEnabled && Track?.Thumb != null && !Track.Thumb.IsMouseOver)
    {
        UpdateValue(Track.ValueFromPoint(e.MouseDevice.GetPosition(Track)));
        e.Handled = true;   // ← 类处理器，跑在实例处理器之前
    }
    ```
    后果有三层，正是「点击无效」的完整成因：① 值立刻跳到点位（thumb 看着动了），但**没有 Thumb 拖动**，于是 `DragStarted/DragCompleted` 都不发，**不提交跳页**；② `e.Handled = true` 让挂在 **Slider 自己**上的 `PreviewMouseLeftButtonDown +=`（`handledEventsToo=false`）**永远不会被调用**——事件看起来"接好了"，其实从未触发；③ 下一次 `RenderPage` 按当前页重算 `Value`，滑块又弹回去。
    正确做法（三条缺一不可）：
    - 显式 `IsMoveToPointEnabled="False"`（本地值压过样式 setter），点击行为自己接管；
    - 处理器挂在 **Slider 的祖先**（本项目挂 `ChromeBottom` 的 `PreviewMouseLeftButtonDown`）：祖先在隧道里先跑，顺带把热区从 4px 细轨扩到整条胶囊；命中 thumb 时**放行**，别抢拖动；
    - 换算用 `Track.ValueFromPoint(pointInTrack)`（自带 thumb 半宽端点校正），不要手算 `x / ActualWidth`。
    守：`diag-bottom.txt` ⑥ 三条一起看——`IsMoveToPointEnabled` 已关 / `InputHitTest` 能命中山进度条（没被浮层挡住）/ 按 70% 点位跳页真的生效并还原。**教训：只量换算的守卫会漏掉接线**，第一版就栽在这里。
