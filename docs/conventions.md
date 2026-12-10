# 关键实现约定（Conventions）

> 由 HANDOFF §5 迁出。实现类约定（排版语义、自绘控件、九宫格、边栏、底栏几何）都查这里。
> 最后更新：2026-12-10。

## 1. 排版语义照 CSS 口径

- `line-height = 字号 × 倍数`，**不是**字体自然行高 × 倍数（早期实现按后者导致行高偏松约 30%）。
- 段间距 `0.55em`；空行折叠，不占视觉行；页首要预留章标题高度；正文首行与章标题重复时跳过。
- 字距 `em` 值 → `字距 = 字号 × ems`，行宽另加 `字距 × 字符数`（`TextLayoutEngine.Measure` 第五参）。字距 / 字重 / 段距 / 正文边距改动必须**同时**传给 `WpfTextPager`（见 `EnsurePager`）与 `PageView`，否则分页断点与渲染会错位。折行「避头」规则允许一行多带 1 个字符（见 pitfalls 19）。
- 相关文件：`src/InkReader.Core/Text/WpfTextPager.cs`、`src/InkReader.Core/Text/VisualLine.cs`、`src/InkReader.App/Controls/PageView.cs`。
- CSS 几何映射：`max-width:860` → `Width={Binding ActualWidth, ElementName=ShelfBody} MaxWidth=860`；`aspect-ratio 2/3` → `AspectBox`；`auto-fill minmax(150px,1fr)` → `AutoFillPanel`。

## 2. 自绘控件（`src/InkReader.App/Controls/`）

| 控件 | 作用 |
|---|---|
| `VerticalText` | 竖排逐字绘制，`Pitch = 字号 + 字距`，越界自动停止（WPF `TextBlock` 竖排不可靠，故自绘） |
| `AspectBox` | 固定 2:3 封面比例 |
| `AutoFillPanel` | 等价 CSS `auto-fill`，列宽最小 150，gap 28/24 |
| `ProgressRing` | 环形进度 + 环内百分比（继续阅读卡） |
| `HighlightTextBlock` | 搜索命中关键词高亮 |
| `SpacedTextBlock` | 页眉页脚（running head / foot）字距排版（v1.2 新增） |

## 3. 九宫格点击区

- 模型：`src/InkReader.Core/Settings/TapZoneMap.cs` —— 不可变 3×3，索引 = 行×3 + 列；动作以 id 字符串持久化（`prev` / `next` / `chrome` / `bookmark` / `none`）；`FromStorage` 对缺失、未知、长度不符的项逐格回退默认，配置损坏不阻塞启动。
- 配置键：`reader.tap_zones`（string[9]）。
- UI：`MainWindow.xaml` 中 `<Grid x:Name="TapZoneGrid"/>`，由 `BuildTapZones()` 按映射生成 9 格；上一页/下一页格保留原型那枚悬停才浮出的 44px 圆形箭头（纯装饰、不参与命中）。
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
- **点胶囊与拖滑块是同一套落点逻辑**（规范 v2.3）：处理器挂 `ChromeBottom.PreviewMouseLeftButtonDown`（祖先在隧道里先跑，热区 = 整条胶囊，不必点中 4px 细轨）→ `PercentAtPoint`（`Track.ValueFromPoint`，自带 thumb 半宽端点校正）→ `TrySeekAtBarPointAsync` / `SeekToPercentAsync`；拖动松手的 `OnProgressDragCommitted` 走同一个 `SeekToPercentAsync`。**`ProgressSlider` 必须显式 `IsMoveToPointEnabled="False"`**：隐式 `Slider` 样式默认开它，类处理器会在预览阶段改值并 `e.Handled = true`，挂在 Slider 自身的处理器收不到事件（见 pitfalls 23）。命中 thumb 时放行，别抢原生拖动。
- **回退提示的页码是章内页码**（`from.Page + 1`，与底栏 `x / y` 的 x 同源），不是全书绝对页码；`AbsolutePageOf` 只作备用换算，别再拿它拼文案。

## 6. 页眉页脚与边距（窗口基准，规范 v2.2）

- **四个边距都是几何距离，不是 Border 内边距**：页眉上边距 = 文字距窗口顶；页眉下边距 = 文字距分隔线（线隐藏时即距正文）；页脚上边距 = 距分隔线（同上）；页脚下边距 = 文字距窗口底；分隔线左右边距 = 线与窗口左右边的距离。
- **布局是 `Auto / * / Auto`，不是固定百分比**：`HeadHost` = 文字（顶部 `Margin=HeadMt`）+ 空 `Border`（`Height=HeadMb`）+ 1px `Rectangle`；`FootHost` 对称。空行永远存在，所以「文字→线」与「线隐藏时的文字→正文上缘」是同一个量；正文自身还有 `BodyMt` / `BodyMb`（默认各 10px，走 `Page.PagePadding`），线隐藏时**眉→文 = `HeadMb` + `BodyMt`**，写守卫要按两段之和算。
- **分隔线是独立 `Rectangle`，不是 Border 边框**。挂在 Border 上时线的位置由容器行高钉死，调下边距只有文字动、线不动——这是 v2.2 实现最容易被误报成「设置无效」的地方。
- **文字宽 = `Page.ContentWidth` = min(阅读区宽 − 正文左右边距, 字号 × `MaxContentEms`)**；72em 上限只在超宽屏兜底，别拿它当固定版心（见 pitfalls 21）。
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
| 产品版本 | `v1.3` / `v1.3.1` / git tag | 发布点：minor = 功能批次，patch = 已发布后的修复 | 发布时涨；未发布批次里的修补并入当版，不单开 patch |

判定（改动的「性质」决定涨哪个号）：

- 新功能 → 规范大版本（`feat`）+ 产品 minor。
- 已确认条目的语义纠错 / 边界补录 → 规范子号 + 产品 patch（已发布时）；`fix` 或 `feat` 按改动量选。
- 纯实现 bug、文档没写错 → **规范不动**，只有产品 patch。
- 文案级调整 → 规范不动，并入当次提交。

记录位置（一处一个主键，别混）：

1. **规范修订表**：`修订` 列直接写号（`v2.2` 或 `v2.2.1`），摘要一句话，状态按确认流程；不加额外版本列。
2. **CHANGELOG**：只以产品号分节（`[Unreleased]` → `[v1.3]`），条目末尾注 `（规范 v2.2.1）`；子号本身不立段。
3. **commit**：只写规范号——`feat(ui): …（规范 v2.3）` / `fix(reader): …（规范 v2.2.1）`，不写产品号。
4. **tag**：只打产品号（`v1.3` / `v1.3.1`），规范子号**不打 tag**，否则两套号互相追尾。

映射表（规范 ↔ 产品）：

| 规范 | 产品 | 状态 |
| --- | --- | --- |
| v2.1 | v1.2（tag） | 已发布 |
| v2.2 / v2.2.1 | v1.3（tag） | 已发布（12-10） |
