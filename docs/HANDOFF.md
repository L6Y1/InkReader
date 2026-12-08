# InkReader 交接说明（HANDOFF）

> 本文档用于把项目上下文交接给新的对话 / 新的协作者。最后更新：2026-12-08。
> 阅读顺序建议：本文 → `docs/ui-v2/UI设计规范-v2.md` → `docs/InkReader-软件设计方案.md`。

## 重要提醒：严禁agent在任何情况下操作main分支，如果确实需要操作，则需要将操作的决定权交给用户

## 1. 项目与仓库

**墨阅 InkReader** —— 本地 TXT 长篇阅读器，书架 + 分页阅读 + 目录 + 书签 + 搜索 + 朗读。

| 项 | 值 |
|---|---|
| 本地路径 | `D:/AI/WB/workspaces/2026-12-07-10-57-05` |
| 远端 | https://github.com/L6Y1/InkReader （分支 `main`） |
| 技术栈 | C# / .NET 10 / WPF / MVVM / SQLite / xUnit |
| 解决方案 | `InkReader.slnx`（分层见下） |
| 当前状态 | v1.0 已发布并入库；编译 0 警告；测试 51/51（Core 29 / Data 16 / App 6） |

```
src/InkReader.Core   纯逻辑、可单测：IO 解析、分页、搜索、点击区模型、设置模型
src/InkReader.Data   SQLite 仓储与业务服务（书架、书签、阅读进度、设置 KV）
src/InkReader.App    WPF 界面、主题、自绘控件、走查探针
tests/               InkReader.Core.Tests / InkReader.Data.Tests / InkReader.App.Tests
docs/                设计方案 + UI 规范 v2 + 原型
installer/           安装打包脚本
tools/               辅助工具
```

## 2. 提交链（注意哈希已因 rebase 改写）

远端建库时 GitHub 自动生成了一个只含 `LICENSE` 的 initial commit，本地历史为使线性被 rebase 到它之上，因此**本地早期哈希全部改写**。旧哈希对照仅供查阅历史笔记用。

| 当前哈希 | 旧哈希 | 内容 |
|---|---|---|
| `6fdc2a4` | — | GitHub 建库自动生成的 initial commit（仅 LICENSE） |
| `2f894bc` | `cf81bd9` | Initial commit: 墨阅 InkReader v1.0 (UI v2) |
| `3187a8e` | `c70fb0f` | 按 UI 设计规范 v2 重做界面，逐项对齐原型 |
| `172b34c` | `67b0aec` | 修复设置面板主题色卡「夜间」始终显示为选中态 |
| `e79da9e` | `377fb42` | 修复夜间主题下目录与书签文本黑底黑字、对比度过低 |
| `8f3a66e` | `15085fe` | 阅读页九宫格点击区，动作可自定义 |
| `530a20f` | — | docs: 新增 HANDOFF.md 项目交接说明 |
| `a369008` | — | 边栏显隐改为指针驱动，修复自动隐藏失效与热区误触发 |
| `8e5628a` | — | 去掉面板级 `Cursor` 赋值，避免抽屉继承成隐形光标 |

## 3. 设计真源

- `docs/ui-v2/UI设计规范-v2.md` 与 `docs/ui-v2/prototype/index.html` 为**唯一真源**。改 UI 必须逐项对齐原型（尺寸、间距、组件结构、配色、字距），不接受“差不多”。
- 对照方法：无头 Chrome 渲染原型截图（需 `--user-data-dir` 独立配置目录，避免与已开浏览器冲突），再与程序自渲染截图逐项比对。

## 4. 主题与令牌

- 9 个语义令牌写入 `Application.Resources` 的 `Ink.*`：

| 令牌 | 用途 |
|---|---|
| `Ink.Bg` / `Ink.Surface` / `Ink.Surface2` | 页面底 / 卡片面 / 次级面 |
| `Ink.Border` | 描边、分隔、未选中色卡外框 |
| `Ink.Text` / `Ink.Text2` | 正文主色 / 次要文字 |
| `Ink.Accent` / `Ink.AccentSoft` / `Ink.OnAccent` | 强调色 / 强调半透明底 / 强调之上的文字 |

- 控件一律走 `DynamicResource`，切换主题只改令牌值即自动重解析；印章朱砂恒色用 `Ink.Seal`。
- 4 套主题（纸白 / 护眼 / 羊皮书 / 夜间）定义在 `src/InkReader.App/Themes/ReaderThemes.cs`。
- **主题色卡选中规则（易错）**：未选中 = 当前主题的 `Ink.Border` / `Ink.Text2`；选中 = `Ink.Accent` + `SemiBold`。不要用“色卡自己那套主题”的边框色，夜间主题边框接近纯黑，会看起来像被选中。

## 5. 关键实现约定

### 5.1 排版语义照 CSS 口径

- `line-height = 字号 × 倍数`，**不是**字体自然行高 × 倍数（早期实现按后者导致行高偏松约 30%）。
- 段间距 `0.55em`；空行折叠，不占视觉行；页首要预留章标题高度；正文首行与章标题重复时跳过。
- 相关文件：`src/InkReader.Core/Text/WpfTextPager.cs`、`src/InkReader.Core/Text/VisualLine.cs`、`src/InkReader.App/Controls/PageView.cs`。
- CSS 几何映射：`max-width:860` → `Width={Binding ActualWidth, ElementName=ShelfBody} MaxWidth=860`；`aspect-ratio 2/3` → `AspectBox`；`auto-fill minmax(150px,1fr)` → `AutoFillPanel`。

### 5.2 自绘控件（`src/InkReader.App/Controls/`）

| 控件 | 作用 |
|---|---|
| `VerticalText` | 竖排逐字绘制，`Pitch = 字号 + 字距`，越界自动停止（WPF `TextBlock` 竖排不可靠，故自绘） |
| `AspectBox` | 固定 2:3 封面比例 |
| `AutoFillPanel` | 等价 CSS `auto-fill`，列宽最小 150，gap 28/24 |
| `ProgressRing` | 环形进度 + 环内百分比（继续阅读卡） |
| `HighlightTextBlock` | 搜索命中关键词高亮 |

### 5.3 九宫格点击区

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

### 5.4 边栏（chrome）显隐

- 模型是**指针位置驱动**，不是「显示后倒计时」：指针进唤出范围就露出，离开后 320ms 收起。相关：`OnRootMouseMove` / `OnRootMouseLeave` / `InChromeTrigger` / `ShowChrome` / `HideChrome`。
- **唤出范围** = 顶/底 `10px` 贴边整宽带（保留「甩到窗口边缘」手势）+ 顶栏/底栏胶囊包围盒外扩 `24 / 12`。包围盒用 `TranslatePoint` + `Rect.Contains` 取真实视觉位置，**不是**按整页宽判定（旧实现 `p.Y < 64 || p.Y > H-56` 会让页面左右空白也弹边栏）。
- **两个延时**：`ChromeHideDelay = 320ms`（指针离开），`ChromeWakeGrace = 2400ms`（键盘、开书、关抽屉、拖进度条松手等指针不在范围内的程序化唤出）。觉得收得太快就改这两个常量。
- **锁定语义**：`_chromePinned` 只由点击区中心格和 `T` 键改写。`HideChrome` 不再清它，收不收由调用方决定。
- **两个拖拽陷阱**：按住左键途中既不排收起、也不在 `MouseLeave` 里收起——否则拖底栏进度条时指针必然离开包围盒，会连正在操作的滑块带整条底栏一起收掉。`MouseLeave` 还要再判「指针是否真在版面内」，挡掉 ToolTip 弹层与鼠标捕获造成的误报。

### 5.5 底栏布局（进度条 + 页码）

- **底栏只放两样东西**：进度条、右侧页码。章节名/章节数已按需求移除（原来左侧 `BottomChapter` 显示 `ch.Title`）。
- **背景框贴合内容**（`HorizontalAlignment="Center"`，无 `MaxWidth/MinWidth`）：长度 = 内边距 40 + 滑块 + 间距 18 + 页码槽 120，**与页码长短无关**。早期版本是 `MaxWidth 900 / MinWidth 640` 的定宽条，章节名删掉后框内一半是空白；后来试过「左右对称 120 空槽」让滑块居中，框仍比内容长一截，最终左槽也去掉。**左侧不留空槽**是刻意的：留了框就比内容长。代价是滑块比胶囊中线偏左约 `(18+120)/2 ≈ 69px`，但胶囊整体在窗口里居中，重心不歪。
- **页码槽必须定宽**（`BottomSlotWidth = 120`，XAML `Width="120"` 同值）：胶囊水平居中，槽一宽一窄整条滑块就会跟着左右挪。120 覆盖现实最长形态（实测 `12 / 108 · 100%` ≈ 93px），离谱长度（`12345 / 123456789 · 100%` ≈ 159px）走省略号——这就是「有最大长度」。不能用 `*` 列：框现在是内容自适应宽，`*` 列在测量时会塌成 0。
- **滑块宽度 = (版面宽 − 底栏左右边距 48) × `BottomProgressRatio`(0.48)**，由 `UpdateBottomBarMetrics()` 在 `ReaderPanel.SizeChanged` 时算，`Math.Clamp(…, 160, 500)` 兜底。挂 `ReaderPanel` 而不是 `ChromeBottom`，因为框贴合内容、量不到可用宽。上限 500 是为了别越过 40em 版心（约 808px）太多——滑块拉满时框宽 681（面板 1165），与顶栏胶囊（612）观感协调。
- **已读段填充**用 `Track.DecreaseRepeatButton` 的模板实现（样式键 `InkTrackFill`）：它的宽度天然等于 thumb 左侧的轨道长度，跟着 `Value` 走，不需要绑定或换算。整条 Slider 用的是**键控样式 `InkSeekSlider`**（基于隐式样式，只换 Decrease 按钮），不是改隐式样式——否则设置面板的字号滑块也会长出填充色。
- **页码左对齐**（`TextAlignment="Left"` + `HorizontalAlignment="Left"`），紧贴进度条右侧 `18px`。要点是**起笔位置不动**：位数变多只往右长，不会像右对齐那样把整串字往左拽、翻页时抖一下。

## 6. 验证手段

```bash
# 编译 + 测试
dotnet build InkReader.slnx -c Debug
dotnet test InkReader.slnx -c Debug --no-build

# 走查模式：自动渲染多张状态截图 + 诊断文件
INKREADER_PROBE="<输出目录>" dotnet run --project src/InkReader.App
```

- 自渲染截图是 **DPI 1.48 倍（1748×1084）**，裁剪放大时按此换算。
- 探针产出的诊断文件：
  - `diag.txt` —— 版心尺寸、行高、卡片宽度。
  - `diag-foreground.txt` —— 列表实际生效的 Foreground 及其取值来源。
  - `diag-contrast.txt` —— 三个抽屉列表前景色必须等于当前主题 `text` 的回归守卫。
  - `diag-tapzones.txt` —— 九宫格结构、映射、正中格开合边栏、左右列翻页、持久化往返，以及**锁定语义**（`pin+flip` 翻页后 pinned/visible 仍为 True、`pin released` 再点收起）。
  - `diag-chrome.txt` —— 边栏唤出范围的几何守卫：左/右空白必须 `False`、胶囊中心与顶/底边缘带必须 `True`、页面正中必须 `False`，逐条打 `OK` / `FAIL`。
  - `diag-bottom.txt` —— 底栏几何守卫：滑块宽 = (版面宽 − 48) × 0.48、胶囊在版面里居中、**胶囊紧贴内容**（左侧闲置为 0、框长 = 内边距 + 滑块 + 18 + 槽）、四种页码长度下框长与滑块位置都不变（现实形态不截断、离谱长度被槽封顶走省略号）、页码起笔不动且只向右生长、页码紧贴滑块右侧且不越界、底栏里解析不到 `BottomChapter`（章节名已移除）、已读段填充宽与 `Value` 成比例。配套 `11-bottom-bar.png`（62% 下的底栏形态）。
- 视觉回归：用 Pillow `ImageChops.difference(a, b).getbbox()`，`None` 表示逐像素一致。

## 7. 踩坑清单（改代码前请读）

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

## 8. 已知取舍与待办

- 封面右下角展示字数而非作者名；页码与目录页数是估算值；超长书名顶栏截断（`MaxWidth 280`）。
- 九宫格鼠标指针统一手型（原来左右热区本就覆盖整页宽度，统一才不在空置格闪烁）；键盘可用（格子是 Button，可 Tab 聚焦、回车触发）。
- **阅读态不再隐藏光标**：原想用 `ReaderPanel.Cursor = Cursors.None` 做沉浸式隐藏，但九宫格 cell 自带 `Hand` 会盖掉它，且该赋值会下漏到抽屉。现已移除，光标恒为手型（见 §7 第 10 条）。
- 边栏唤出范围是固定的 `10px` 贴边带 + 包围盒外扩 `24/12`，暂未开放设置项。若用户嫌鼠标划过就弹，可加「工具栏自动隐藏 / 唤醒延迟」两个开关。
- 底栏滑块宽度比例固定为 `0.48 × (版面宽 − 48)`，`Clamp(160, 500)` 封顶。滑块拉满时底栏框宽 783，仍小于 40em 版心；想更宽就调 `BottomProgressMax`（框宽会跟着滑块走，因为框贴合内容）。
- 底栏不再显示章节名（`BottomChapter` 已删，`UpdateBottomBar` 里那句赋值一并去掉）；章节信息改由顶栏 `ReaderTitle`（书名 · 章节名）承担，需要再确认章节时看顶栏或目录抽屉。页码居滑块右侧 18px、槽宽 120。**别再往底栏左侧加占位列**——框是贴合内容的，加一列空槽框就立刻变长（这是用户明确反馈过的问题）；真要放东西就接受滑块不再居中，并把 `DumpBottomBar` 的「贴内容」断言一起改掉。
- 上/下中格默认无动作，符合“只给中间格开合边栏”的原始需求；要整列开合边栏，在设置里改这两格即可。
- `artifacts/`（走查截图）与 `.workbuddy/`（工作日志）被 `.gitignore` 排除，仓库内没有图片。
- 可选项：补 `CHANGELOG.md`；把关键对比图挪进 `docs/` 纳入版本管理。

## 9. 备注

- 走查探针每次运行都会给测试书加一条书签并推进阅读进度，因此书架卡片与书签抽屉的截图在多次运行之间会因时间文字、滚动条位置而不同——这类差异不是回归。已用同一构建连跑两次验证过：`01-shelf-light.png` 两次也差，差异集中在继续阅读卡区域。
- 但**探针自身不能改变阅读位置**，否则后续所有阅读页截图都会漂。往 `DumpTapZonesAsync` 里加翻页类断言时，必须把页码翻回去（现有的 `pin+flip` 已经这样做）。
- 提交信息惯例：按「现象 / 根因（含诊断证据）/ 改动 / 验证」四段写，带具体对比度或测试数字。
