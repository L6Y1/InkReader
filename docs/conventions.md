# 实现约定（Conventions）

> 记录当前仍然有效的实现规则：排版语义、自绘控件、点击区、边栏、底栏、页眉页脚、版本号、WPF 实现注意事项、MVVM、朗读、规则库。
> 修改代码前先读本文档。遇到新的、以后还会用到的实现规则时，补充到对应的小节；一次性的问题不要记录在这里。
> 最后更新：2026-12-23。

## 1. 排版语义照 CSS 口径

- `line-height = 字号 × 倍数`，**不是**字体自然行高 × 倍数（早期实现按后者导致行高偏松约 30%）。
- 段间距 `0.55em`；空行折叠，不占视觉行；页首要预留章标题高度；正文首行与章标题重复时跳过。
- 段首缩进两种方式（`ParagraphIndentMode`，存储键 `reader.indent_chars`：2 = 统一 2 字 / 0 = 保持原文）：统一模式在每个段落折行前用 `TextLayoutEngine.CountLeadingIndentWhitespace` 裁掉原文段首空白（全角 / 半角空格、Tab），只对视觉首行施加 2em 几何缩进；保持原文模式不施加几何缩进，原样渲染原文段首空白。**`PageSlice.Text` 必须保持原文切片**（含段首空白），只有视觉行跳过空白且 `SourceStart` 指回原文下标；段首行恰好落在页首切页时，页边界回到段落起点（`breakRaw = offset`），否则整页偏移会丢字符。分页器与 `PageView.RenderFromText` 两处逻辑必须一致。
- 字距 `em` 值 → `字距 = 字号 × ems`，行宽另加 `字距 × 字符数`（`TextLayoutEngine.Measure` 第五参）。字距 / 字重 / 段距 / 正文边距改动必须**同时**传给 `WpfTextPager`（见 `EnsurePager`）与 `PageView`，否则分页断点与渲染会错位。折行「避头」规则允许一行多带 1 个字符（见第 8 节第 16 条）。
- 相关文件：`src/InkReader.App/Text/WpfTextPager.cs`、`src/InkReader.App/Text/VisualLine.cs`、`src/InkReader.App/Controls/PageView.cs`。
- CSS 几何映射：`max-width:860` → `Width={Binding ActualWidth, ElementName=ShelfBody} MaxWidth=860`；`aspect-ratio 2/3` → `AspectBox`；`auto-fill minmax(150px,1fr)` → `AutoFillPanel`。

## 2. 自绘控件（`src/InkReader.App/Controls/`）

| 控件 | 作用 |
|---|---|
| `VerticalText` | 竖排逐字绘制，`Pitch = 字号 + 字距`，越界自动停止（WPF `TextBlock` 竖排不可靠，故自绘） |
| `AspectBox` | 固定 2:3 封面比例 |
| `AutoFillPanel` | 等价 CSS `auto-fill`，列宽最小 150，gap 28/24 |
| `ProgressRing` | 环形进度 + 环内百分比（继续阅读卡） |
| `HighlightTextBlock` | 搜索命中关键词高亮 |
| `SpacedTextBlock` | 页眉页脚（running head / foot）字距排版 |

## 3. 九宫格点击区

- 模型：`src/InkReader.Core/Settings/TapZoneMap.cs` —— 不可变 3×3，索引 = 行×3 + 列；动作以 id 字符串持久化（`prev` / `next` / `chrome` / `bookmark` / `none`）；`FromStorage` 对缺失、未知、长度不符的项逐格回退默认，配置损坏不阻塞启动。
- 配置键：`reader.tap_zones`（string[9]）。
- UI：`Views/ReaderView.xaml` 中 `<Grid x:Name="TapZoneGrid"/>`，由 `ReaderView` 的 `BuildTapZones()` 按 `Settings.TapZones.Map` 生成 9 格，映射变化时重新生成；上一页/下一页格保留原型那枚悬停才浮出的 44px 圆形箭头（纯装饰、不参与命中）。
- 默认映射：

| | 左列 | 中列 | 右列 |
|---|---|---|---|
| 上 | 上一页 | 无动作 | 下一页 |
| 中 | 上一页 | **开合上下边栏** | 下一页 |
| 下 | 上一页 | 无动作 | 下一页 |

- 编辑器：设置 → 点击区，3×3 按钮，点一下轮转 `上一页 → 下一页 → 上下边栏 → 添加书签 → 无动作`；已绑定格 accent-soft 底 + 强调色，空置格 surface 底 + 次要文字；附「恢复默认」。
- 行为细节：`ToggleChromeByTap()` 唤出即 `_chromePinned = true` 锁定，**只有再次点击该格才收起**；翻页格**不碰**边栏状态（旧实现在翻页时 `HideChrome(force:true)`，顺手清掉了 `_chromePinned`，锁定只能用一次）；添加书签与顶栏共用 `AddBookmarkAtCurrentAsync()`。

## 4. 边栏（chrome）显隐

- 模型是**指针位置驱动**，不是「显示后倒计时」：指针进唤出范围就露出，离开后 320ms 收起。相关：`OnRootMouseMove` / `OnRootMouseLeave` / `InChromeTrigger` / `ShowChrome` / `HideChrome`。
- **唤出范围** = 顶/底 `10px` 贴边整宽带（保留「甩到窗口边缘」手势）+ 顶栏/底栏胶囊包围盒外扩 `24 / 12`。包围盒用 `TranslatePoint` + `Rect.Contains` 取真实视觉位置，**不是**按整页宽判定（旧实现 `p.Y < 64 || p.Y > H-56` 会让页面左右空白也弹边栏）。
- **两个延时**：`ChromeHideDelay = 320ms`（指针离开），`ChromeWakeGrace = 2400ms`（键盘、开书、关抽屉、拖进度条松手等指针不在范围内的程序化唤出）。觉得收得太快就改这两个常量。
- **锁定语义**：`_chromePinned` 只由点击区中心格和 `T` 键改写。`HideChrome` 不再清它，收不收由调用方决定。
- **两个拖拽陷阱**：按住左键途中既不排收起、也不在 `MouseLeave` 里收起——否则拖底栏进度条时指针必然离开包围盒，会连正在操作的滑块带整条底栏一起收掉。`MouseLeave` 还要再判「指针是否真在版面内」，挡掉 ToolTip 弹层与鼠标捕获造成的误报。

## 5. 底栏布局（进度条 + 页码）

- **底栏只放两样东西**：进度条、右侧页码。章节名/章节数已按需求移除（原来左侧 `BottomChapter` 显示 `ch.Title`）。
- **背景框贴合内容**（`HorizontalAlignment="Center"`，无 `MaxWidth/MinWidth`）：长度 = 内边距 40 + 滑块 + 间距 18 + 页码槽 120，**与页码长短无关**。早期版本是 `MaxWidth 900 / MinWidth 640` 的定宽条，章节名删掉后框内一半是空白；后来试过「左右对称 120 空槽」让滑块居中，框仍比内容长一截，最终左槽也去掉。**左侧不留空槽**是刻意的：留了框就比内容长。代价是滑块比胶囊中线偏左约 `(18+120)/2 ≈ 69px`，但胶囊整体在窗口里居中，重心不歪。
- **页码槽必须定宽**（`BottomSlotWidth = 120`，XAML `Width="120"` 同值）：胶囊水平居中，槽一宽一窄整条滑块就会跟着左右挪。120 覆盖现实最长形态（实测 `12 / 108 · 100%` ≈ 93px），离谱长度（`12345 / 123456789 · 100%` ≈ 159px）走省略号——这就是「有最大长度」。不能用 `*` 列：框现在是内容自适应宽，`*` 列在测量时会塌成 0。
- **滑块宽度 = (版面宽 − 底栏左右边距 48) × `BottomProgressRatio`(0.48)**，由 `UpdateBottomBarMetrics()` 在 `ReaderPanel.SizeChanged` 时算，`Math.Clamp(…, 160, 500)` 兜底。挂 `ReaderPanel` 而不是 `ChromeBottom`，因为框贴合内容、量不到可用宽。上限 500 是为了别越过 40em 版心（约 808px）太多——滑块拉满时框宽 681（面板 1165），与顶栏胶囊（612）观感协调。
- **已读段填充**用 `Track.DecreaseRepeatButton` 的模板实现（样式键 `InkTrackFill`）：它的宽度天然等于 thumb 左侧的轨道长度，跟着 `Value` 走，不需要绑定或换算。整条 Slider 用的是**键控样式 `InkSeekSlider`**（基于隐式样式，只换 Decrease 按钮），不是改隐式样式——否则设置面板的字号滑块也会长出填充色。
- **页码左对齐**（`TextAlignment="Left"` + `HorizontalAlignment="Left"`），紧贴进度条右侧 `18px`。要点是**起笔位置不动**：位数变多只往右长，不会像右对齐那样把整串字往左拽、翻页时抖一下。
- **点胶囊与拖滑块是同一套落点逻辑**（规范 v2.3）：处理器挂 `ChromeBottom.PreviewMouseLeftButtonDown`（祖先在隧道里先跑，热区 = 整条胶囊，不必点中 4px 细轨）→ `PercentAtPoint`（`Track.ValueFromPoint`，自带 thumb 半宽端点校正）→ `TrySeekAtBarPointAsync` / `SeekToPercentAsync`；拖动松手的 `OnProgressDragCommitted` 走同一个 `SeekToPercentAsync`。**`ProgressSlider` 必须显式 `IsMoveToPointEnabled="False"`**：隐式 `Slider` 样式默认开它，类处理器会在预览阶段改值并 `e.Handled = true`，挂在 Slider 自身的处理器收不到事件（见第 8 节第 19 条）。命中 thumb 时放行，别抢原生拖动。
- **回退提示的页码是章内页码**（`from.Page + 1`，与底栏 `x / y` 的 x 同源），不是全书绝对页码；`AbsolutePageOf` 只作备用换算，别再拿它拼文案。

## 6. 页眉页脚与边距（窗口基准，规范 v2.2）

- **四个边距都是几何距离，不是 Border 内边距**：页眉上边距 = 文字距窗口顶；页眉下边距 = 文字距分隔线（线隐藏时即距正文）；页脚上边距 = 距分隔线（同上）；页脚下边距 = 文字距窗口底；分隔线左右边距 = 线与窗口左右边的距离。
- **布局是 `Auto / * / Auto`，不是固定百分比**：`HeadHost` = 文字（顶部 `Margin=HeadMt`）+ 空 `Border`（`Height=HeadMb`）+ 1px `Rectangle`；`FootHost` 对称。空行永远存在，所以「文字→线」与「线隐藏时的文字→正文上缘」是同一个量；正文自身还有 `BodyMt` / `BodyMb`（默认各 10px，走 `Page.PagePadding`），线隐藏时**眉→文 = `HeadMb` + `BodyMt`**，写守卫要按两段之和算。
- **分隔线是独立 `Rectangle`，不是 Border 边框**。挂在 Border 上时线的位置由容器行高钉死，调下边距只有文字动、线不动——这是 v2.2 实现最容易被误报成「设置无效」的地方。
- **文字宽 = `Page.ContentWidth` = min(阅读区宽 − 正文左右边距, 字号 × `MaxContentEms`)**；72em 上限只在超宽屏兜底，别拿它当固定版心（见第 8 节第 17 条）。
- **分隔线长度是窗口基准 + 恒居中**（规范 v2.2 §3.7）：`L = min(W × 长度%, W − 2 × max(左间距, 右间距))`，`W = ReaderPanel.ActualWidth`，`HeadDivider/FootDivider` 用 `HorizontalAlignment=Center` + 代码设 `Width`，**不要再用 `Margin` 左右内缩**。居中要求两侧空白相等，所以左右间距**取较大者生效**（较小一侧被抬高到同值）；间距是硬下限、百分比是期望长度。默认 `100% + 202/202 ⇒ L = W − 404`，与旧模型逐像素一致；正文撞上 72em 上限后线与正文不再等宽（线按窗口、正文按边距）。
- **页眉线 / 页脚线各自一套**：显隐 `page.headDivider` / `page.footDivider`，长度 `…Len`，间距 `…Ml` / `…Mr`。旧键 `page.divider` / `page.hfMl` / `page.hfMr`（上下共用）只读一次：`Typography.FromStorage` 在「没写过新键」的那一侧用它兜底，`typo.divider.v6` 再一次性把 8 个新键写死——升级后与旧 UI 逐像素一致。
- **线显隐与文字显隐是两件事**：隐藏页眉/页脚 = 整块 `Collapsed`（含该侧线，正文顶上来）；只关线 = 线 `Collapsed`、块高少 1px，`HeadMb` / `FootMt` 照旧生效。
- **隐藏即整块 `Visibility=Collapsed`**（连分隔线一起），正文顶上来、每页行数变多。旧 v2.1 的「隐藏不重排」已废弃；重排由 `Page.SizeChanged → InvalidatePagerIfResized` 兜住，不需要在 `ApplyRunning` 里手动 `InvalidatePager`。
- **默认值按旧观感折算**：`HeadMt 58 / HeadMb 12 / FootMt 12 / FootMb 86`，分隔线 `长度 100% + 间距 202/202`（≈ 1165 宽阅读区下 40em 版心的两侧留白），正文上下留白 `BodyMt·BodyMb 10`。旧库里的 0 值由 `typo.margins.v3`（页眉页脚六项）、`typo.body.v4`（正文上下两项，仅改仍是旧默认 0 的项）做一次性迁移，否则升级后页眉会贴到窗口顶、正文会贴到分隔线。
- 滑杆上限相应放宽：上/下外边距 0–160、间隔 0–64、分隔线间距 0–400、长度 0–100%（`BandEdgeMarginMax` / `BandGapMarginMax` / `DividerGapMax` / `DividerLenMax`）。

## 7. 版本与记录（规范 / 产品 / tag）

三层各管一段，**一个号只表示一件事**：

| 层 | 形式 | 含义 | 何时递增 |
| --- | --- | --- | --- |
| 规范大版本 | `v2.3` | 一批设计变更：新面板 / 新交互 / 新设置项 / 改布局模型 | 设计真源内容变了才涨 |
| 规范子版本 | `v2.2.1` | 同批次内的**口径修正**：对已确认条目重新定义边界或语义，不新增控件 / 设置项 | 仅这类改动。首个为 `v2.2.1`（正文行长模型），更早并入 v2.2 的边距修正不回填 |
| 产品版本 | `vX.Y` / `vX.Y.Z` / git tag | 发布点：minor = 功能批次，patch = 已发布后的修复 | 发布时涨；未发布批次里的修补并入当版，不单开 patch |

判定（改动的「性质」决定涨哪个号）：

- 新功能 → 规范大版本（`feat`）+ 产品 minor。
- 已确认条目的语义纠错 / 边界补录 → 规范子号 + 产品 patch（已发布时）；`fix` 或 `feat` 按改动量选。
- 纯实现 bug、文档没写错 → **规范不动**，只有产品 patch。
- 文案级调整 → 规范不动，并入当次提交。

记录位置（一处一个主键，别混）：

1. **规范修订表**：`修订` 列直接写号（`v2.2` 或 `v2.2.1`），摘要一句话并附正文章节链接，状态按确认流程（确认即回写正文）；不加额外版本列。
2. **CHANGELOG**：只以产品号分节（`[Unreleased]` → `[vX.Y]`），条目末尾注 `（规范 v2.2.1）`；子号本身不立段。
3. **commit**：只写规范号——`feat(ui): …（规范 v2.3）` / `fix(reader): …（规范 v2.2.1）`，不写产品号。
4. **tag**：只打产品号（`vX.Y` / `vX.Y.Z`），规范子号**不打 tag**，否则两套号互相追尾。

映射表（规范 ↔ 产品）：

| 规范 | 产品 | 状态 |
| --- | --- | --- |
| v2.1 | 尚未发布 | 已实现，已合并到 `main` |
| v2.2 / v2.2.1 | 尚未发布 | 已实现，已合并到 `main` |
| v2.3 | 尚未发布 | 已实现，已合并到 `main` |
| v2.4 / v2.5 | 尚未发布 | 已实现，已合并到 `main`（v2.5 加正文选中与从选中处起读） |
| v2.6 / v2.7 / v2.8 / v2.9 / v3.0 | 尚未发布 | 已实现，已合并到 `main` |

## 8. WPF 实现注意事项

以下规则来自已经遇到过的问题，编写代码时直接遵守。验证相关的规则见 `docs/testing.md` 第 4.3 节。

### 代码修改

1. **不要用正则批量修改 XAML**。一次正则替换曾经误删 400 多行。修改 XAML 时使用精确的文本替换。
2. **XAML 注释中不能出现连续的两个连字符**，否则会破坏 XML 结构。需要表示范围时使用其他符号。
3. **`ControlTemplate` 中的 `x:Name` 不是代码后置字段**，在代码中直接引用会产生编译错误。需要在代码中访问模板内的元素时，用模板绑定把值传进去，或者在模板应用之后使用 `Template.FindName`。

### 样式与资源

4. **隐式 `ListBox` 样式必须显式设置 `Foreground`**。否则列表文字使用系统默认的黑色，在夜间主题下会与背景颜色相同。
5. **图标的描边颜色使用 `AncestorType=Control` 绑定**。绑定为 `FrameworkElement` 时，在 `ContentPresenter` 中取不到前景色，图标不显示。`Border` 内的图标需要显式设置为 `Ink.Text2`。
6. **属性的本地值会覆盖样式触发器**。需要触发器生效的属性，在样式中设置基础值，不要在元素上直接写属性值。
7. **主题画刷必须延迟创建**。`SolidColorBrush` 不能在构造函数中创建，使用 `=> field ??= new SolidColorBrush(...)` 的写法。
8. **修改隐式 `Slider` 样式会影响整个应用**。只修改某一个滑块的外观时，新建一个基于隐式样式的样式（如 `InkSeekSlider`），只让用到它的滑块引用这个样式。

### 布局

9. **长度会变化的文本不要放在 `Auto` 列中**。文本长度变化时，相邻列的宽度会跟着变化。文本所在的位置使用固定宽度或等分的列，并设置最大宽度和省略号。
10. **内容自适应宽度的容器中不要使用 `*` 列**。`*` 列在测量阶段会被压缩为 0，在排版阶段又按剩余空间重新分配，结果不稳定。这样的容器中使用固定宽度的列。
11. **需要折行的分段选项使用 `WrapPanel`**。等分宽度并且不换行时，选项可能被挤出可见区域，无法点击。

### 边栏与鼠标

12. **不要在面板上设置 `Cursor`**。子元素会继承面板的指针设置，没有设置指针的子元素会显示为不可见的指针。指针由各个控件自己设置。
13. **判断鼠标是否离开窗口时，要排除鼠标捕获和提示框的影响**。拖动滑块或显示提示框时，窗口会触发 `MouseLeave` 事件。判断鼠标是否真的离开，需要同时满足：左键没有按下，并且鼠标位置在窗口范围之外。
14. **按住左键拖动的过程中，边栏不能自动收起**。拖动滑块时鼠标会离开边栏的范围，如果此时收起边栏，正在操作的滑块也会一起消失。
15. **「进入方法时先停止计时器、中途返回、结束时重新启动」的结构要检查所有返回路径**。曾经有返回路径跳过了重新启动计时器，导致边栏的自动收起失效。
16. **使用 `TranslatePoint` 得到的位置包含界面变换的位移**。边栏在隐藏时有 12px 的位移，此时量出的位置与边栏可见时不同。测量前先让边栏处于可见状态。
17. **分页器在界面完成布局之前可能拿到 1px 的高度**。只有版心尺寸的变化超过 0.5px 时才重新分页，并在打开书之后补充一次重新分页。

### 排版与进度条

18. **行宽可能比版心宽度多出一个字符**。为了避免收尾标点出现在行首，折行规则允许一行多带一个字符。这不是排版错误，相关断言的容差按一个字宽计算。
19. **关闭 `Slider` 的 `IsMoveToPointEnabled`，并把点击处理挂在它的上级元素上**。本项目的隐式 `Slider` 样式开启了 `IsMoveToPointEnabled`。WPF 滑块控件的处理逻辑在预览阶段先改变数值，然后把事件标记为已处理，挂在滑块自身的点击处理不会被调用。它只改变数值，不触发拖动，所以跳转不会发生。正确的做法是：显式设置 `IsMoveToPointEnabled="False"`；把点击处理挂在滑块的上级元素上（底栏进度条挂在 `ChromeBottom` 上）；点击到滑块圆头时不处理，留给滑块原生拖动；使用 `Track.ValueFromPoint` 把点击位置换算为数值。
20. **不要在 Border 上用内边距或边框实现页眉页脚的边距和分隔线**。边距需要表示文字到窗口边缘、文字到分隔线之间的几何距离。使用 `Auto / * / Auto` 布局，分隔线使用独立的 `Rectangle`，文字与分隔线之间使用固定高度的间隔元素。
21. **分隔线使用水平居中加代码设置宽度，不使用 `Margin` 左右内缩**。分隔线宽度 = min（窗口宽度 × 长度百分比，窗口宽度 − 2 × 左右间距中的较大值）。窗口宽度小于两侧间距之和时，宽度取 0，不能出现负值。
22. **行宽跟随窗口宽度，不固定为某个字数对应的宽度**。行宽 = min（阅读区宽度 − 左右边距，字号 × 72）。只设置字数上限时，在较宽的窗口中调整边距不会改变行宽。

### 文字对比度

23. **选中状态下的次要文字需要提高对比度**。夜间主题下，次要文字颜色在普通背景上的对比度符合要求，在选中背景上不符合要求。选中状态下的次要文字使用正文文字颜色。

### 输入控件

24. **透明的输入框必须由外层 `Border` 提供可见边界**。`BareTextBox` 是透明、无边框的裸输入框，单独放在面板上看起来像没画完的控件。设置页的输入项统一用「30 高 `Border`（`Ink.Field` 底 + 1px 描边 + 圆角 6）+ 内嵌 `BareTextBox`」，并且每个输入框上方有 `Ink.Text3` 的小标签说明填什么。
25. **`PasswordBox.Password` 不能双向绑定**。密钥框一律在代码后置里监听 `PasswordChanged` 写进视图模型，保存成功后调用 `Clear()` 把三个框清空；界面只显示掩码行（`已保存 · ****末四位`），不回填明文。

### 抽屉页签

26. **页签数量变化后要重新核算每个页签的宽度与字号**。抽屉顶部的 `SegBar` 是等分列，第五个页签加入后单个页签从约 68px 降到 55px，图标缩到 14px、文字 12.5px、右间距 4px 才放得下。改动页签数量时，同步检查最右页签的右边界是否越过 `SegBar` 的实际宽度（探针 `diag-tts.txt` 会断言这一项）。

### 下拉框

27. **自定义 `ComboBox` 模板下，`DisplayMemberPath` 对选中项不生效**。隐式样式把模板换成了自己的 `ContentPresenter`，选中项区域拿不到 `DisplayMemberPath` 生成的模板，于是退化成 `object.ToString()`——`record` 类型的项就露出一整串 `DefaultVoiceOption { Id = 403015, Name = 云大渊 }`（BUG-04）。要显示某个字段就用 `ItemTemplate`（`<DataTemplate><TextBlock Text="{Binding Name}"/></DataTemplate>`），下拉项与选中项共用它。排查时不要读 `ComboBox.Text`：用 `ItemTemplate` 之后它也返回 `ToString()`，判据是 `SelectionBoxItemTemplate` 是否为 null。

### 列表滚动

28. **隐藏的列表不能只靠 `SelectionChanged` 里的 `ScrollIntoView` 跟随当前项**。目录面板随抽屉关闭是 `Collapsed`，当前章通常在目录隐藏期间更新，此时对 `ListBox` 调用 `ScrollIntoView` 不生效，重新打开后列表停在第一章。要在面板真正变为可见并完成布局后再补一次滚动（`DrawerView` 监听 `IsTocPanelVisible`，用 `DispatcherPriority.Loaded` 排在绑定与布局之后）；`SelectionChanged` 里只在 `ChapterList.IsVisible` 时滚动，覆盖抽屉内点选其它章。探针 `diag-toc.txt` 会检查当前章容器是否落在列表视口内以及滚动偏移。
29. **按条目类型切换容器样式的虚拟化列表要用 `Standard` 虚拟化，不能用回收模式**。`ItemContainerStyleSelector` 只在容器第一次生成时选样式，`VirtualizationMode=Recycling` 复用的容器不会重新套样式：目录里卷头（34）与章节行（38）的高度会互换（CHG-20261221-03 实测：打开目录 / 切回目录后滚动偏移停在半途、顶部吸顶卷头错误）。目录 `ChapterList` 因此固定用 `VirtualizationMode=Standard`。另外像素滚动下 `ScrollableHeight` 先按已实现的行估算（混合行高时未实现的卷头还会按章节行高 38 估算），`ScrollToVerticalOffset` 会被夹到估算值、落点也会偏几像素；定位到远端时必须等布局完成后核对偏移并重试，到达后再按对齐条目的真实容器位置校正（`DrawerView.ApplyTocScrollTarget`，最多 6 次）；吸顶判定也优先用已实现容器的真实位置（`FindTopTocIndex` / `ContainerTop`），不要只看固定行高累计值。
30. **列表里的特殊行（如卷头）不要靠 `ListBox` 选中来响应点击**。卷头是 34 高的 `ListBoxItem`，点它会被列表选成 `SelectedItem`，经双向绑定改掉 `CurrentChapter`。目录在 `PreviewMouseLeftButtonDown` 里找到卷头行内的 `Button`、直接执行 `ToggleTocGroupCommand` 并吃掉事件；列表内的卷头按钮与吸顶卷头绑定同一个命令（探针 `diag-toc.txt` 会断言两个按钮的 `Command` 是同一实例、`CommandParameter` 都是该卷）。
31. **目录列表不插入任何补白行：滚动范围必须等于内容高度；收起定位等布局后再算并夹在可滚动范围内**。不要为了让最后一章贴顶而在末尾加「视口 − 34 − 38」的补白行，也不要为了把收起卷头推到底部而在开头加顶部留白行——两者都计入 `ListBox` 滚动范围，会把可滚动高度撑大于内容高度，滚动时上下露出大片空白（CHG-20261221-03 两轮实测：第二轮补白 + `TocLead` 被用户打回，第三轮全部移除）。目录条目只保留卷头与章节行；打开定位时内容足够则当前章贴吸顶卷头下方，靠近末尾则滚到列表最底、当前章完整可见；收起当前卷时在 `DispatcherPriority.Loaded` 后累计行高，把 `x` 卷头目标偏移夹在 `[0, 列表总高 − 视口高]` 内（`clamp(卷头顶部 + 34 − 视口, 0, 最大偏移)`）：前序内容够一屏时贴底，不足或全部收起时自然停在顶部，不补留白、不出现顶部空白。

## 9. 工程规则

1. **提交前运行完整验证**：`bash tools/verify.sh`，四关全部通过。
2. **提交信息**按「现象 / 根因（含诊断证据）/ 改动 / 验证」四段编写，带具体数字（测试数量、对比度等）。
3. **文档中引用提交**时使用 tag 或功能名称，不写提交哈希。
4. **已经推送的分支**不 rebase，不 force push。
5. **只给用户带来可感知变化的改动**写入 `CHANGELOG.md`。
6. **走查截图（`artifacts/`）和工作日志（`.workbuddy/`）**不纳入版本管理。
7. **需求、分支、提交和发布**的流程规则见 `AGENTS.md` 和 `docs/release.md`。
8. **依赖只引用真正用到的包，不用 Windows 兼容元包**。`Microsoft.Windows.Compatibility` 会带进 `System.Drawing.Common` 等一整排包，其中 `System.Drawing.Common` 的 `lib/net10.0` 里附了一份 WPF 的 `System.Private.Windows.Core.dll`；这份副本落在输出目录会盖掉框架自带的同名程序集（它引用 `System.Reflection.Metadata 11.0.0.0`，.NET 10 运行时只有 10.0.0.0），结果是**所有剪贴板操作抛 `FileNotFoundException`**，粘贴、Ctrl+V 全部失效。需要 `System.Speech`、`System.Security.Cryptography.ProtectedData` 时单独引用。`tests/InkReader.App.Tests/ClipboardTests.cs` 会检查输出目录里没有框架程序集副本，并真实读写一次剪贴板。

## 10. 界面层（MVVM）

1. **视图的代码后置只做视觉**。它只能读写视图模型的属性、调用视图模型的命令，以及动画、布局计算、焦点和计时这类不进入视图模型的行为。不得引用 `LibraryService`、`AppDatabase`、`BookContext` 和 `InkReader.Data` 命名空间，`tools/verify.sh` 会检查。
2. **视图模型不引用控件，不直接读写数据库**。数据访问通过构造函数注入的 `LibraryService`；设置的键名只在 `Services/SettingsStore.cs` 中出现。
3. **阅读位置只在 `ReaderSession` 中修改**。每次操作开始时它把操作序号加一并取消上一次操作，序号不一致的加载结果直接丢弃。新增会改变阅读位置的操作时走 `ReaderSession` 的方法，不在视图或视图模型里另存章序号和页序号。
4. **不写 `async void`**。不等待完成的异步调用写成 `_ = 方法()`，并在方法内部捕获异常、写入崩溃日志。
5. **用户可以编辑的控件使用双向绑定**。成组的单选状态（行距、抽屉页签等）各用一个布尔属性，视图模型在初始化读入期间不响应这些属性的变化，也不保存。
6. **滑块类的设置延迟保存**。拖动过程中只更新界面，停止变化 400 毫秒后保存最后一次的值，程序退出时保存尚未写入的值。防抖用 `Task.Delay` + 版本号，到点后用 `Dispatcher.InvokeAsync` 回到界面线程写库：数据层的连接由界面线程创建，且测试线程没有消息循环时也要能走到写库。
7. **视图模型单元测试不依赖 `Application` 对象**。使用 `LibraryService.OpenAt` 打开临时数据库，样书写入临时目录；公共环境见 `tests/InkReader.App.Tests/TestHost.cs`。
8. **快捷键绑定在视图上**。翻页、`T`、`+`、`-` 绑定在 `ReaderView` 上，只在焦点位于阅读页内时生效；Ctrl+O、Ctrl+F、Esc 绑定在主窗口上。新增快捷键时先确定它应该在哪个视图内生效。
9. **值类型的设置一律按可空类型读取**：`GetSettingAsync<double?>` / `<int?>`。仓储在键不存在时返回 `default`，传 `double` 得到的是 0，与「用户存了 0」分不出来（BUG-05：字号被夹成 14）。
10. **成组单选的互斥由视图模型保证**。选中一项时把另外几项的标记清掉，取消选中不改变实际取值（BUG-07）。
11. **视图模型里由绑定触发的异步操作留下任务引用**。绑定触发时无法 `await`，把任务存到内部属性（如 `ReaderViewModel.PendingChapterJump`、`PendingSpeechRun`）供测试和探针对齐时序，方法内部捕获异常并写崩溃日志。
12. **绑定到按钮的异步命令必须很快返回，长循环放到内部任务里**。`AsyncRelayCommand` 在执行期间 `CanExecute` 为 false，绑定它的按钮会整段时间不可点。朗读这类「一直跑到用户停止」的操作，命令只做启动与停止，循环用 `_ = RunAsync()` 或存到属性里；循环的回写状态要判断自己是否仍是当前那一轮，否则停止后立刻重开会被旧循环的 `finally` 关掉。缺陷见 CHG-20261214-01 的 BUG-01。
13. **派生属性要先算好，再发布它依赖的源属性**。界面只订阅少数几个属性（`ReaderView` 只监听 `CurrentPage`），收到通知就立刻把整页画出来；渲染时读到的 `HeaderText`、页眉页脚如果还没刷新，画出来的就是上一页的内容——而且这些属性之后再变化没有订阅者，错误状态会一直留着。`ApplyCurrentPage()` 因此先调 `RefreshDerived(page)`、最后才赋 `CurrentPage`；同理，`ChapterTitle` 这类由 `CurrentPage` 派生的计算属性，通知要排在赋值之后。缺陷见 CHG-20261214-01 的 BUG-03。

14. **不要用「值为 0」兼作「不要这个功能」的开关，除非下游参数就是非空类型**。`SeekToOffsetAsync(offset, highlightLength = 0)` 的 0 本意是「不高亮」，但内部签名是 `int?`，`0` 装箱后是非 null，于是每一次「只定位不高亮」的调用都被当成「高亮 0 个字符」，再由 `Math.Max(…, 1)` 兜成 1 个字符——打开书恢复进度时正好把第一个字涂成被选中的样子。可选参数要在入口处折算成 `null`（`x > 0 ? x : null`）再往下传。缺陷见 CHG-20261214-01 的 BUG-06。

## 11. 朗读

1. **分层**：`src/InkReader.Speech` 是纯 `net10.0` 类库，不引用 WPF、不引用 `InkReader.Data`，只依赖 BCL 与 `System.Text.Json`。界面层的组装在 `Services/Speech/SpeechSettingsStore.CreateServices()`，密钥读写、设置键名、视图模型都留在 App 层。
2. **接入新平台只有一个扩展点**：实现 `ITtsProvider`（或 `ITextAnalysisProvider`），给出 `Id` / `DisplayName` / `VoiceCatalog` / `MaxTextLength`，然后在 `SpeechProviderRegistry` 注册一行。`SpeechServices`、`CloudSpeechService`、视图模型和 XAML 里**不允许出现平台分支**——`SpeechPipelineTests` 用一个假平台跑通全流程来锁这条规则。
3. **平台差异用接口属性表达，不用分支表达**。文本上限读 `MaxTextLength`，音色列表读 `Catalog`，音色不存在时由 `VoiceCatalog.Coerce` 回落。当前腾讯云基础合成上限 150 字，切片刻意留余量取 146。
4. **切片不跨句合并**。`SentenceSplitter` 逐句判断，一句放得下就整句，放不下才从次级标点尽量靠后切，最后才硬切；硬切不拆代理对。切片同时返回原文偏移，播放跟随翻页依赖这个偏移。
5. **合成串行单飞 + 预取 1 条**。超自然音色默认 10 并发，并发请求既容易触发限流也放大费用，所以同一时刻只有一个合成请求在飞，播到第 N 句时预取第 N+1 句。跳句时用 `_skipTo` 丢弃已经在飞的过期结果，不要取消整个播放。
6. **缓存键要包含所有影响音频的输入**：平台 `Id`、音色、语速、文本、有效对白情感（类别与强度）。分析结果按 `平台 Id + 章节文本` 缓存。写入先落 `.tmp` 再改名，避免进程中断留下半个文件。缓存根目录在探针模式下跟随 `INKREADER_PROBE`，绝不写正式目录。
7. **密钥只以密文落库**。DPAPI `ProtectedData.Protect/Unprotect`（`CurrentUser`，entropy `InkReader.Speech.v1`），界面只显示末 4 位掩码。密钥不写日志、不拼进异常消息，测试会断言异常文本里没有明文。
8. **错误必须分类**。统一用 `SpeechException(SpeechErrorKind, …)`，界面按 `CanOpenSettings` / `CanRetry` 决定给「去设置」还是「重试」按钮，不靠错误文本匹配。限流、配额、认证、网络、文本过长分别对应不同的处理路径。
9. **分析失败降级，不阻塞朗读**。文本分析返回不可用时按整段旁白朗读；认证、配额这类属于服务配置问题的错误才向上抛给界面提示。
10. **角色音色的解析顺序固定**：本书映射 → 按性别与年龄自动分配 → 旁白默认音色。映射里存了已下架的音色时回落到默认，不报错、不清空用户设置。
11. **音色分配只由 `RoleVoiceAssigner` 一处决定，界面展示与播放队列必须同一个来源**。`BuildRoster` 给出角色表，`Build(script, roster)` 用同一张表切队列——两处各自算一遍就会出现「面板写着俏皮女声、播出来却是磁性男声」。分配规则两条：先圈同性别、年龄相差不超过一档的音色（`AgeGroups.Rank` 比距离），范围内优先挑没人用的、年龄最接近的、设置里的默认音色（同类角色的第一个用它）；范围全占完才允许复用，且宁可复用同段位音色，也不把童声配给老者。旁白音色留给旁白，只有同性别音色全被占才让步。
12. **临时角色不落库，固定角色按书保存**（规范 v2.7 §3.12）。临时角色的自动分配结果只在当前章内存：换章、重新分析时按当时角色表与当前档位重算（已确认行为）。要稳定某个角色的音色，须由用户点图钉设为固定角色，写入每本书固定表 `tts.roles.fixed.{bookId}`（有序「归一化角色名=音色 Id」数组）；仅「设为固定」与「给固定角色改音色」写入、「删除固定角色」移除，旁白不入固定表。旧 `tts.roles.{bookId}` + `tts.roles.manual.{bookId}` 只在固定键不存在时一次性迁移（只迁手动选过且音色有效者，纯自动映射不迁），迁移后写回固定键（空表也写）作为迁移标记，之后旧键不再读取。
13. **系统朗读与云端朗读共用一套界面状态**。`IsTtsActive` / `IsTtsPaused` / `TtsPauseText` 由两个路径共同维护，分流只发生在 `ToggleTtsAsync` 的启动处，避免抽屉里出现两套播放状态。
14. **语速映射放在 provider 内部**。界面用 0–100，腾讯云要 −10~10（0.1 步长），由 `TencentTtsProvider.MapSpeed` 换算，界面与视图模型不出现平台参数。语速是缓存键的一部分，改语速不复用旧音频。
15. **同一个界面组件只实现一次**。音色选择器（搜索 + 固定高 240 的列表 + 逐项试听）在朗读页签与设置 · 朗读都要用，就抽成 `VoicePickerViewModel` + `VoicePickerView`，宿主用 `Open(currentVoiceId, onSelect, onTrial)` 注入「选中做什么」「试听怎么播」；不要在第二个位置复制一套列表逻辑——复制之后筛选规则、高度、当前标记迟早各走一边。角色行与默认音色行现在共用这一份（规范 §3.8 / §3.9）。
16. **播放器只有阅读页一个**。设置页的试听不注入 `IAudioPlayer`，而是发 `Messages.PreviewVoice`，由 `ReaderViewModel.PreviewVoiceAsync` 用自己那一个播放器播（内部复用 `TrialVoiceAsync`，同样先停正在进行的朗读）。再起第二个播放器就是 BUG-08 的两路叠音。
17. **同类列表行只留一套行样式**。角色行与默认音色行都是「30 圆形首字头像 + 主行 12.5 + 次行 11.5 `Ink.Text2` + 右侧附件」，`Padding 8,6` / 圆角 8 / 行距 2 也照抄；展开或高亮时都是「左侧 2px `Accent` 竖条 + 文字转 `Accent`」。想改其中一处，先确认另一处要不要一起改——12-14 就因为设置页单独用了「60px 定宽标签 + 音色名同行」的排法，两处界面对不上而返工一次。
18. **命中测试与绘制共用一套行几何**。`PageView.LayoutBoxes` 是唯一的行框来源：绘制、`TryHitText`（点击换算字符下标）、右键判区、`SelectionBounds`（选区包围盒定位浮层）都从它出发，`HeaderReserve` 也只在里面算一次；不要在绘制里按墨迹自己排、在命中里再按 `FormattedText` 排第二遍——两份排版一旦差一个像素，「点在这」和「画在那」就开始漂。字符下标用 `CharIndexAt` 按半字宽取字缝，和 `DrawRunBackground` 的同一套宽度口径。拖选必须从 `TapZoneGrid` 的 Preview 事件接进来（正文控件被九宫格盖住，收不到鼠标），用 4px 位移阈值区分「拖选」与「点格翻页」：按下只记锚点，位移够阈值才扩选并置 `_suppressTap`，抬起时由它吃掉本该翻页的那一下。
19. **「位置未知」不是「位置就是这里」**。`ChapterOffset = -1` 只表示「不知道这段在原文哪里」，任何靠位置做决定的逻辑都要显式跳过它，而不是让它命中。12-14 的 BUG-09 就是这么来的：分段定位用逐字 `IndexOf` 与模型返回的正文比较，模型把段首缩进、段间空行改掉一个就整段置 -1，起点选择又写成 `EndOffset < 0 || EndOffset > offset`，`-1` 直接命中，于是「从这里开始听」永远从章首读。同理，**和模型返回的文字比较时先归一化**（这里去掉全部空白），并把归一化串的下标映射回原文字符下标；定位失败时用段首片段（6–24 字）兜底，起点仍然对得上。反方向的保底同样要写清：起点落在第一个已知段之前时从第一句读——宁可重读，也不要静默跳过开头几句。这类「写进缓存的派生数据」修了算法还要换缓存键（`openai-compatible:v2 → v3`），否则旧数据里的 -1 会一直生效，用户那边看起来像没修。
20. **自动跟随不许撤销用户的操作**。凡是「后台状态变化 → 移动视图」的逻辑（朗读跟随翻页、播放进度对齐、定位到搜索结果），都要先问「这是用户刚放到这里的吗」，只在**推进方向越过当前视图**时移动，绝不往回拽。12-14 的 BUG-10：跟随写的是「这一句不在当前页就 Seek 过去」，用户往后翻一页后，正在读的那句落在页首之前，于是每读一句就把页面拽回一次；再点顶栏朗读，起点就取到了被拽回的那一页，表现成「没从当前页开始读」。判据写成「这一句越过当前页末尾」后，两种情形一起解决：朗读自己推进时照常翻页，用户翻页时页面留在用户手上。配套的还有一条：**一次性的指令参数用完就作废**（`_speechStartGlobal` 在 `StopTts()` 里清空、在第一个 `await` 之前取走），否则下一次操作会沿用上一次的旧参数。
21. **换章衔接靠预取，跨章跟随只按全书位置**。下一章的文本与 AI 分析在本章开始播放时就并发预取（`PlanAsync` / `PrefetchNextAsync`），第一句的合成等本章最后一句的 `LinePlaying` 再启动，换章时缓存全命中，同时保持「同一时刻只有一个合成请求」；预取失败先记下，到换章处再按原路径报错，不重复调用分析。换章时若预取快照与当前角色映射 / 档位不一致（播放中改过音色或切过档），必须重建角色表与队列，不能沿用旧快照。`FollowLineAsync` 一律比较全书位置（`lineGlobal >= 当前页末尾`），不要要求当前页与朗读句同章——跨章时当前页必然还在上一章，按同章判断会把跨章跟随整个挡掉（BUG-12）。`CloudSpeechService.SpeakAsync` 开始新一批句子时要清空 `CurrentLine`，否则 `Changed` 通知会拿「新章序号 + 上一章末句的章内偏移」算出错误的全书位置。
22. **模型输出要校验自洽性，退化结果不能当成功写进永久缓存**。12-15 的 BUG-13：第 898 章分析结果里 `roles` 列了 8 个角色，`segments` 却只有一条「旁白」，代码照单全收并写进按章节文本哈希的分析缓存，之后每次读这一章都命中坏缓存，角色列表永远只有旁白。凡是按内容缓存模型产物的地方，都要在写缓存前做一步领域校验：角色表非空却没有任何角色段，或正文有成对引号对白却整章只有旁白，都算退化——不接受、不缓存，带纠错说明自动重试一次；仍退化就按分析失败走既有降级路径（本次是整章旁白）且不写缓存，下次还会重试。修掉接受逻辑后必须同时升提示词版本（`openai-compatible:v3 → v4`）淘汰用户机上已经落盘的坏缓存，否则改完看不到效果。
23. **固定角色不进自动分配，也不随切档重挑**（v2.7 固定角色表取代了 BUG-14 的「手动标记 `tts.roles.manual.*`」方案）。`GetEffectiveRoleVoicesAsync` 只返回固定表 + 旁白默认；`BuildRoster` 里 `RoleVoiceAssigner` 只给未固定角色按当前档位、性别与年龄分配，固定角色作为显式映射原样保留（含跨档音色）；临时角色在朗读页签改音色只改当前章内存（不写固定表、不自动变固定），固定角色改音色写回固定表、未出场时只保存。预取快照校验比较固定表 + 档位 + 旁白，任一变化就重建下一章队列（BUG-12 / BUG-14 的快照原则继续有效）。
24. **朗读页签的角色面板分层固定**：`SpeechRoleEntry`（`ReaderViewModel` 按分析角色表 + 固定表构造，含未出场固定角色）→ `RoleVoiceVm`（行状态）→ `RoleGroupViewModel`（组内源列表、搜索、计数、空态、未出场分隔行；可见集合用增量 `Sync` 而不是清空重建，以保留滚动位置）→ `SpeechPanelViewModel`（旁白 / 固定 / 临时三组编排、音色选择子页 `PickingRole` / `IsPickingVoice`、toast）。视图代码后置只做视觉行为：互斥两页切换时记录与恢复抽屉 / 面板滚动并归还角色行焦点、清除按钮后聚焦搜索框、Esc 先收子页或清搜索词、组内列表滚到边界后把滚轮交还抽屉；不得引用数据层。子页复用 `VoicePickerView` 时不得改设置页的就地展开用法。
25. **对白情感保持平台无关，只在真正影响音频时改变缓存键**。分析提示词只给角色对白标情感（旁白在解析时强制未标注）；`SpeechSegment` / `SpokenLine` / `SynthesisRequest` 只带平台无关的 `SpeechEmotion` + 强度（轻 60 / 中 100 / 强 150，夹到 `[50, 200]`），到 provider 内部才映射为云端字段（腾讯云 `EmotionCategory` / `EmotionIntensity`），未标注 / 中性与旧调用不提交情感参数。音频缓存键仅在情感有效时追加 `emotion:{类别}:{强度}`，中性沿用旧键；切句后各合成单元继承所属段的情感。多情感音色限制由 provider 兜底：平台报情感参数错误时去掉情感重试一次并记住该音色，不中断朗读、不把平台能力差异泄漏到上层；分析提示词改版必须升 `Id`（v4 → v5）让旧分析缓存失效重析一次。
26. **动态音色目录按平台独立状态机**（规范 v2.8 §3.13）。`DoubaoVoiceDirectory` 持有 `Unconfigured / Idle / Loading / Ready / Failed` 五态与缓存（`tts.doubao.voices.cache`，24 小时过期；`HasCache` 区分拉取中 / 失败有无旧缓存）；`SpeechSettingsStore.Catalog` 按当前平台返回，切平台触发 `CatalogChanged` 与 `ProviderChanged`，目录开始 / 成功 / 失败只触发 `CatalogChanged`。视图模型与共用选择器必须按需读目录（`Func<VoiceCatalog>` 或走 `SpeechSettingsStore.Catalog`），不要在构造时缓存 `VoiceCatalog`——平台切换或目录拉取完成后，下一次展开 / 刷新才会拿到新目录。空目录是合法状态：`DefaultFor / Coerce / VoicesIn / NameOf` 返回空串或「未选择」而不抛异常；失败保留旧缓存、空结果覆盖为空目录、并发共享一个拉取任务、未配置凭据不发请求。新增运行时目录平台照此实现，缓存键与刷新策略各自独立。
27. **平台隔离靠键分区，不靠界面分支**。豆包凭据（`secret.doubao_api_key` / `secret.volc_access_key` / `secret.volc_secret_key`）、默认音色（`tts.doubao.voice.narrator|male|female`）、固定角色（`tts.roles.fixed.doubao.{bookId}`）与目录缓存都是独立键；腾讯云旧键与旧映射迁移只服务腾讯云；`SpeechSettingsStore` 的固定角色缓存键为 `(providerId, bookId)`，切平台只读当前平台分区，不删除、不改写另一平台的任何键。音频缓存键含平台 Id，天然隔离。新增平台各自开分区，不要复用或迁移别的平台的键。
28. **豆包请求体的对白情感扩展点**：`SynthesisRequest` 已带 `SpeechEmotion` / `EmotionIntensity`，缓存键也已含有效情感；豆包本期忽略情感，文本、`voice_settings`、行内标签与整包请求体全部集中在 `DoubaoRequestBuilder` 的 virtual 方法（`BuildText` / `BuildVoiceSettings` / `EnableInlineTag` / `BuildPayload`）。接入对白情感时只改这个类（例如 `BuildText` 拼指令或标签、`BuildVoiceSettings` 加情感字段、`EnableInlineTag = true`）并补它的测试；provider 只负责传输、流解析与错误映射，不要在里面散写请求字段或情感分支；`enable_inline_tag` 等开关默认值以官方文档为准并显式写明，不依赖服务端默认值。
29. **火山引擎接口的两处协议细节要锁死**。① OpenAPI 签名（`VolcOpenApiSigner`）：`StringToSign = "HMAC-SHA256\n{X-Date}\n{yyyyMMdd}/{region}/{service}/request\nHex(SHA256(CanonicalRequest))"`，kDate / kRegion / kService / kSigning 都对**原始字节**做 HMAC（不要对十六进制字符串再签）；生产请求签 `host;x-content-sha256;x-date` 并带 `X-Content-Sha256`、`X-Date`；算法用官方示例向量做固定回归，`X-Date` / 时间戳由参数传入，不在算法里取当前时间。② Seed TTS 3.0 合成响应是 JSONL（`ready` / `audio`（base64）/ `final` / `error`），必须 `StreamReader.ReadLineAsync` 逐行消费（处理半行、多行、UTF-8 BOM），收到 `final` 且 `is_final = true`、`reason = TTS_STREAM_FINAL_REASON_CLOSED` 才算完整，缺 `final` 的流中断按 `Network` 报错；`error` 事件按 `code / type` 映射错误类别，不看 `message` 文案。
30. **分析提示词的「已知角色」只传本章正文里出现过的名字；模型输出的塌缩与解析失败都要重试、都不写坏缓存**（12-17 BUG-15）。把上一章那些本章没出场的角色名（尤其「女子」「清秀青年」这类泛称）交给 DeepSeek，会让它把整章并成一条超长旁白甚至输出缺 `}` 的坏 JSON（第 898 章带已知角色 11/11 次失败，去掉后一次成功）；`BuildUserContent` 因此只保留 `request.Text.Contains(name)` 的角色名。`AnalyzeAsync` 的尝试循环要同时接住 `SpeechErrorKind.Analysis` 异常（坏 JSON / 非 JSON）与退化结果（最多 3 次），重试去掉已知角色并附纠错说明；退化判定除了「全是旁白」（`LooksUnsegmented`）还要判「塌缩」（`LooksCollapsed`）——正文含成对引号对白时，一条旁白段覆盖全章非空白字符 ≥ 50% 即退化（JSON 合法、有角色段也能混过旧校验被写进缓存，第 899 章旁白 2 条里最长一条 3062 / 3176 字）。改这类逻辑要同步升 `Id`（v5 → v6）淘汰坏缓存；诊断「模型为什么这样输出」时用真实提供器对目标章节直接调用并记录 `finish_reason` 与旁白占比，不要只凭缓存内容下结论。
31. **启动时代的设置读入必须补发变更事件**（12-17 BUG-16）。`ShellViewModel` 构造时先建 `ReaderViewModel` / 设置面板，之后 `SettingsViewModel.LoadAsync` 才调 `SpeechSettingsStore.Load(values)`；`Load` 直接写字段而不发事件，会让早先创建的视图模型停留在缺省值（`IsCloudMode = false`），出现「状态行写着系统朗读（离线）、角标却读当前平台的腾讯云 · 24k」这种前后矛盾。`SpeechSettingsStore.Load` 读入前记录旧的朗读方式 / 平台 / 档位 / 目录音色，读入后只在确实变化时补发 `ModeChanged` / `CatalogChanged` / `ProviderChanged` / `TierChanged`（音色列表按 `SequenceEqual` 比较，重复读入同一份设置不重复通知）；新增依赖 Store 事件的派生状态时，要同时检查 `Load` 是否会漏发通知。
32. **入口专用的直达不要塞进共享命令**（12-17 BUG-17）。同一个视图模型命令可能被多个入口共用（顶栏齿轮与朗读页签「打开设置」都绑 `OpenSettingsCommand`），为某一个入口把二级页参数直接写进共享命令，会顺带改变其他入口。入口行为不同就拆命令：`OpenSettingsCommand` 只发 `OpenDrawer(DrawerTab.Settings)`（设置首页），`OpenVoiceSettingsCommand` 才带 `settingsPage = "voice"`（仅朗读页签错误条与常驻目录提示条）。`ShellViewModel.OpenDrawer(tab, settingsPage)` 约定：显式进入设置页签且未带 `voice` 时一律 `CloseSubPage()` 回首页（已在二级面板时同样复位），只有 `voice` 才 `OpenVoicePanel()`。新增带二级页参数的入口时，确认所有调用点，并在探针里把各入口分别断言一次。
33. **只对某一种朗读方式有意义的派生显示，要随方式切换显隐**（12-17 BUG-18）。平台角标 `ProviderBadge` 只描述云端朗读（平台短名 + 采样率），系统朗读时整页用本地系统音色，右侧角标必须隐藏；只控制值或在某一模式下保证一致都不够，要显式派生 `ShowProviderBadge => _reader.IsCloudMode` 并在 `OnIsCloudModeChanged` 里通知刷新（`Speech.View` 用 `Bool2Vis` 绑定 `Speech.ShowProviderBadge`）。同理，新增依赖朗读方式、平台或目录的状态显示时，三处都要走同一份 Store 变更通知并在探针里分别断言可见性，不能只在「AI 分角色」路径上验证。

## 12. 界面设计 v2.9 / v3.0 实现约定

1. **派生显示状态集中在视图模型的 partial 文件**。朗读页签四态放在 `ReaderViewModel.SpeechHome.cs`：`SpeechHomePhase`（`Unconfigured / Ready / System / Playing`）与四个布尔视图（`IsSpeechUnconfiguredView` 等）一一对应；徽标、服务行副文、配置清单都是只读派生属性，源状态变化时在对应的 `On*Changed` 里统一调 `NotifySpeechHome()`，不要在 XAML 里拼多重转换器。
2. **「已配置 / 已就绪」的判据只有一处**。`IsAiSpeechConfigured`：腾讯云看 `HasTencentSecret`，豆包看 `HasDoubaoApiKey && Catalog.Voices.Count > 0`；配置清单（`SpeechChecklist`）只按它和目录状态（Unconfigured / Idle / Loading / Ready / Failed，含 `HasCache`）生成，`Left` 统计未打勾项数。`SpeechSettingsStore.SaveSecretsAsync` 保存凭据后也要发 `CatalogChanged`，因为清单第一项与「是否已配置」会随凭据有无变化（`Load` 的补发规则见 §11.31）。
3. **主按钮语义与旧命令分开**。四态的主行动走 `StartSpeechCommand` / `GoSpeechSettingsCommand` / `SwitchToSystemSpeechCommand` / `SwitchToAiSpeechCommand`，`ToggleTtsCommand` 保持原有语义（未配置时仍走错误提示条路径），不要为了新样式改写旧命令。
4. **视图里的可见性断言必须用 `IsVisible`**。面板用 `Bool2Vis` 绑 `Visibility` 隐藏整块时，内部按钮自身的 `Visibility` 属性仍是 `Visible`；探针或代码判断某按钮是否真正显示用 `IsVisible`（判定「某页签的内容不在屏上」才看容器的 `Visibility`）。
5. **页眉页脚「显示」开关与内容模式分离**（决策 2B）。`RunningHeadSettings` 另存 `_headContent / _footContent`，`IsHeadShown / IsFootShown` 为开关，`Model.Head == Hidden` 才表示不渲染；隐藏期间切换内容模式只改记住的模式与选中态、不改模型；`IsHeadHidden / IsFootHidden` 保留为取反兼容属性，`IsHeadCustomMode / IsFootCustomMode` 按记住的模式判断以便显示自定义输入框。
6. **排版页滑杆都是连续值**。字号 14–26（步进 0.5，显示「19 px」）、行距 1.2–2.6（滑杆 12–26 → 1.2–2.6 倍，显示「1.7 倍」）、页边距等直接绑定真实数值；排版页「紧凑 / 标准 / 宽松」三档是快捷按钮（`IsSpacingCompact / Normal / Loose` 仅在值恰为 1.4 / 1.7 / 2.0 时点亮），与首页行距滑杆同源。新增/调整排版数值时同步 `SettingsViewModelTests` 的字号、行距断言。
7. **共用音色选择器两种形态**。`VoicePickerViewModel.Open(currentId, onSelect, onTrial, tierId, showTierChips: true)`：朗读页签子页与默认音色槽共用一份列表；槽内传 `showTierChips: false`，此时 `HasTierFilter == false`、`ShowTierSummary == false`（列表不渲染档位胶囊与说明行，`TierSummary` 仍保留给设置页档位行），`Close()` 复原为默认形态。试听状态由 `IsTrialPlaying` 标记当前项，收到 `Messages.PreviewVoiceEnded` 时复位（仅当音色匹配），换项时旧状态清掉。
8. **二级页签只改呈现，不落库**。`SettingsViewModel.VoiceTab { Service, Voices }` 同时只亮一个布尔属性（`IsVoiceServiceTab / IsVoiceVoicesTab`，`_syncingVoiceTab` 防回环）；`SelectVoiceTab` 只改页签，`OpenVoicePanel(tab)` 才进页面并 `Reload` + 自动检查豆包目录；抽屉直达用 `OpenDrawer(DrawerTab.Settings, "voice" | "voices")`，不带参数一律回设置首页（§11.32）。
9. **令牌与控件默认值**。新语义色一律走 `Ink.AccentFill / OnFill / Card / Field / Track / ScrollThumb / Ok / OkSoft / Warn / WarnSoft / Danger / DangerSoft`（`ReaderThemes` 四套主题给值，`Styles.xaml` 给默认值），不要在 XAML 里写死色值；按钮按用途选 `PrimaryButton / SecondaryButton / QuietButton / DangerButton / SubActButton / IconButton / IconToggle` 或 `SegRadio / LhRadio / MiniSegRadio / OutlineAccentButton`；隐式 `Button` 的 `HorizontalContentAlignment / VerticalContentAlignment` 已居中，隐式 `ProgressBar` 高 4px（书籍进度条等特例显式覆盖）。
10. **1px 分隔线与小尺寸几何在探针里按物理像素断言**。窗口开启 `UseLayoutRounding`，非 100% 缩放下 1 DIP 会舍入成整物理像素（125% 时 1px = 0.8 DIP），探针判断高度/越界时用 `1 / DpiScale` 做下界或容差，不要写死 1.0 或 0.5 DIP。

## 13. 规则库（目录规则 / 替换净化）实现约定

1. **匹配口径只有一套**。目录规则与替换净化的测试区复用真实执行路径（`TocRuleEngine.TryMatchCore(strict)` / `ReplacementRuleTester`），正则统一经 `RegexSafety` 编译（`CultureInvariant`、200ms 超时、整行锚定 `\A(?:…)\z`、统一错误文案「正则表达式无效：…」）。严格模式负责把超时 / 模板错误报给测试区并禁用保存；运行期遇到超时 / 非法正则 / 非法模板只跳过或回落整行原文，不阻断索引与阅读。
2. **规则对象不保存范围，归属看所在配置**。`TocRule` / `ReplacementRule` 都没有 `Scope / BookId`：存在全局配置即全局规则，存在本书配置即本书规则；执行顺序固定「本书规则（列表顺序）→ 全局规则（内置按固定顺序 → 自建按创建顺序）」，先命中先生效。界面页签只是呈现状态（`IsGlobalTab / IsBookTab` 不落库），每个页签显示的集合由 `TocProfiles.RulesForGlobalTab / RulesForBookTab` 与 `ReplacementProfiles` 对应方法给出，不要用 `Scope` 过滤。
3. **内置规则按 id 固定，保护与默认值不落盘**。内置规则的类型、适用范围不可编辑（点选被禁用的另一项时把选中态拨回原值，不能只 `return`，否则两个单选框会同时选中）；防误判守卫由 `BuiltinTocRules.GuardOf(rule)`（`Origin == Builtin` 且 id 匹配）提供；恢复内置默认只重置内置规则并全部启用，全局自建与本书规则不受影响。内置作者话 / 尾注正则的修订号（`BuiltinRevision`，当前 4）只用于把等于旧默认值的已存正则升级到新默认，用户自定义正则保留。
4. **规则指纹必须覆盖影响识别的全部启用规则字段**。`TocRuleEngine.Fingerprint` 对有序启用规则的 `Id / Kind / Pattern / TitleTemplate / Guard` 计算 SHA-256，禁用规则不参与；`ChapterIndex.RulesFingerprint` 写入索引缓存（`ChapterIndexSerializer.CurrentVersion = 8`），`ChapterIndexCache.TryGetAsync` 指纹不一致即按未命中重建。给 `TocRule` 增加会影响标题结果的字段时，必须同步指纹计算与测试，否则改了规则仍会命中旧缓存。
5. **规则变化即时生效走后台重建，顺序固定**。`TocRulesViewModel.Changed` / `ReplacementViewModel.Changed` 由阅读页订阅：目录规则变化时 `ReaderViewModel` 做 250ms 防抖（代数 + `CancellationTokenSource` 取消旧任务），锚点取 `Session.Current.GlobalOffset`（页首原文偏移），依次：`ReindexBookAsync` → 按全局字符偏移重映射并写回书签 → `ReaderSession.ReplaceIndexAsync` → 重建目录行 / 加载书签 / 清空搜索并提示「目录规则已变更，请重新搜索」→ `Toc.BindIndex` → 立即保存进度 → toast「目录已更新：N 章 · M 卷」。失败保留旧目录并 toast「重新识别失败：…」；切书 / 关书 / 新规则到来取消旧任务。替换净化的规则变化只重排当前章并提示「替换净化设置已变更，请重新搜索」，不重建索引。
6. **规则编辑器状态**。`HasUnsavedChanges` 基于打开时的快照（名称 / 类型或作用对象 / 正则 / 模板或替换值 / 适用范围），返回与 `Esc` 据此决定是否弹「放弃未保存的修改？」；示例输入 150ms 防抖（`PendingTest` 供测试对齐，关闭 / 保存时取消）；`CanSave` 由名称非空 + 正则可编译（重复段落折叠可空）+ 测试区未处于错误态共同决定，测试区错误（无效正则 / 超时 / 模板无效）时隐藏预览并禁用保存。
7. **样式只维护一份**。目录规则与替换净化两个面板的卡片、分段、复选、规则行、小按钮、文字按钮样式统一放在 `Views/settings/RulePanelStyles.xaml`（合并进 `App.xaml`），新面板只引用 `RulePanelStyles.xaml` 的 key 或复用全局 `Styles.xaml` 控件样式，不在面板内复制第二套本地样式；颜色一律走 `Ink.*` 动态资源，保证四套主题自动跟随。
8. **探针里的规则保存提示与重建提示分开断言**。有打开的书时保存目录规则会立刻触发后台重建，250ms 后的「正在重新识别目录…」会覆盖刚出现的「规则已保存」toast：在 `await editor.SaveAsync()` 返回后先读 `_shell.ToastMessage == "规则已保存"`，再 `await Reader.PendingTocRebuild` 对齐重建完成并断言「目录已更新：N 章 · M 卷」。
9. **设置面板滚动条是浮层，不占布局宽度**。`SettingsPanelView` 的 `PanelSet` 使用 `Styles.xaml` 的 `OverlayScrollViewer`（滚动条与内容同格、靠右并向右越出 6px 落在抽屉右侧留白），并显式 `HorizontalScrollBarVisibility="Disabled"`；二级面板直接作为 `PanelSet` 内容的兄弟视图，不要在外层再套一层占位滚动条。判断内容宽度按「滚动区 `ActualWidth` − 12（左右各 6 边距）」并在「有滚动条 / 无滚动条」两种状态之间比较，不要用 `ViewportWidth`（浮层后它等于内容宽，旧实现下才扣掉 10px，测不出宽度跳变）。模板里 `PART_VerticalScrollBar` / `PART_HorizontalScrollBar` 的 `Value` 绑定源 `VerticalOffset` / `HorizontalOffset` 是只读依赖属性，`ScrollBar.Value` 默认双向绑定，必须写 `Mode=OneWay`，否则 XAML 解析抛 `XamlParseException`（启动即崩在 `window.Show()` 的模板实例化）。
