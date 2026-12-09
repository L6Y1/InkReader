# 关键实现约定（Conventions）

> 由 HANDOFF §5 迁出。实现类约定（排版语义、自绘控件、九宫格、边栏、底栏几何）都查这里。
> 最后更新：2026-12-08。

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
