# CHG-20261211-01 界面层一次性迁移到 MVVM

状态：已完成

## 目标

把阅读器的界面层一次性改为 MVVM 结构：窗口只负责视觉，业务逻辑进入可以单元测试的视图模型和阅读会话。迁移后的外观、排版和交互与迁移前一致。

## 包含

- 引入 CommunityToolkit.Mvvm 作为界面层的基础库
- 把 `MainWindow` 拆成书架、阅读页、抽屉和设置面板几个视图，每个视图对应一个视图模型
- 新增 `ReaderSession`，由它统一管理阅读位置、页缓存和进行中的加载，过期请求的结果不再写回
- 页缓存设置上限，解决 ISS-001
- 快捷键从窗口级的按键处理改为视图级的按键绑定
- 设置读写的键名和排版设置的一次性迁移，从窗口代码移到 `SettingsStore`
- 探针脱离 `MainWindow`，改为读取视图模型的公开属性，并使用临时数据库，解决 ISS-002 和 ISS-003
- 验证脚本增加架构规则检查，并在探针异常时返回失败
- 更新 `docs/conventions.md`、`docs/testing.md`、`docs/decisions.md`、`docs/known-issues.md`、`CHANGELOG.md`

## 不包含

- 修改分页算法、排版结果、主题、样式和交互设计。`docs/design/ui-spec.md` 的内容不变
- 重新分页的防抖和后台线程分页
- 搜索结果数量上限
- 数据库表结构的版本管理
- 安装包体积和版本号统一（ISS-004）
- 新增项目，或引入依赖注入容器
- `CHG-20261210-01`（文档体系重建）的验收

## 验收标准

1. 迁移后的界面外观和交互与迁移前一致，由用户按手工验收步骤确认。“与设计不一致的地方”中列出的已知差异，逐条由用户确认
2. 迁移前的 106 个单元测试全部通过
3. 在搜索框和页眉页脚模板框中可以输入空格、`T`、`+`、`-`，这些字符不会触发翻页、锁定工具栏或调整字号
4. 阅读页内的方向键、空格、PageUp、PageDown、`T`、`+`、`-` 快捷键的行为与迁移前一致
5. 用迁移前的数据库文件启动，书架、阅读位置、书签和全部设置与迁移前一致
6. `MainWindow.xaml.cs` 不超过 150 行；`Views/` 目录下的代码后置不引用 `LibraryService`、`AppDatabase`、`BookContext`，由验证脚本检查
7. 连续快速跳章、换书过程中跳章、拖动进度条后立即翻页这三种情况有单元测试，最终显示的位置是最后一次操作的位置
8. 逐章翻阅一本超过 7 章的书后，内存中保留的分页结果不超过 7 章
9. 运行 `bash tools/verify.sh` 不修改 `%LOCALAPPDATA%\InkReader\inkreader.db`；探针中途异常时脚本返回失败
10. `src/InkReader.App` 的代码中不再出现 `async void`

## 需要确认的问题

见“设计”第 10 节列出的 5 个确认点。

## 假设

- 用户在 2026-12-11 的答复“处理掉空的分支后，引入 CommunityToolkit.Mvvm，存在差异时逐条确认；开始工作”，是对本工作项范围和验收标准的确认。范围或验收标准与用户预期不一致时，在设计确认时提出修改
- 迁移期间 `main` 上不开始新的功能工作项。新功能在本工作项合并之后再开始
- `CHG-20261210-01` 仍是待用户验收状态。本工作项会修改它涉及的文档，验收时应一并核对
- 空分支 `work/CHG-20261211-reader-input-nav` 已于 2026-12-11 删除。它与 `main` 指向同一个提交，没有独立的改动
- CommunityToolkit.Mvvm 使用 8.4 版。本机的包缓存中没有这个包，还原时需要联网

## 设计确认

- 2026-12-11：用户答复“开始mvvm的工作”，没有对设计提出修改。按“设计”第 10 节列出的 5 个设计点执行

## 设计

### 1. 目录结构

```text
src/InkReader.App/
├── App.xaml(.cs)              组装入口：创建数据层服务、设置存储、视图模型和主窗口
├── MainWindow.xaml(.cs)        外壳：书架视图、阅读视图、抽屉、提示消息、确认框的容器
├── Views/                      视图（XAML 和代码后置）
│   ├── ShelfView               书架、继续阅读卡片
│   ├── ReaderView              版心、页眉页脚、九宫格、上下工具栏、进度条、回退提示
│   ├── DrawerView              抽屉：目录、书签、搜索、设置
│   └── settings/               设置首页、排版、朗读、点击区面板
├── ViewModels/                 视图模型（不引用控件）
│   ├── ShellViewModel          页面切换、抽屉页签、提示消息、确认框、窗口标题
│   ├── ShelfViewModel          书架列表、筛选、继续阅读、移出书架
│   ├── ReaderViewModel         当前页、目录、书签、回退提示、朗读状态
│   ├── SearchViewModel         搜索关键词、结果、状态
│   ├── ReaderSession           阅读位置、页缓存、加载代次（不是视图模型）
│   └── Settings/               主题、字号与行距、排版、页眉页脚、点击区、朗读
├── Services/                   TtsService、SettingsStore、DialogService、ThemeService
├── Behaviors/                  滑块拖动提交等附加行为
├── Converters/                 可见性、数值格式转换
├── Controls/、Text/、Themes/   保持不变
└── Diagnostics/UiProbe.cs      走查探针（只在 Debug 中编译）
```

### 2. 视图和视图模型的对应

行号指迁移前 `MainWindow.xaml` 中的位置。

| 迁移前的位置 | 新视图 | 视图模型 | 内容 |
|---|---|---|---|
| 11 到 312 行 | `ShelfView` | `ShelfViewModel` | 书架工具栏、筛选框、继续阅读卡片、书架网格、空状态 |
| 313 到 543 行 | `ReaderView` | `ReaderViewModel` | 版心、页眉页脚、九宫格、上下工具栏、进度条、回退提示 |
| 544 到 749 行 | `DrawerView` | `ReaderViewModel`、`SearchViewModel` | 抽屉容器、目录、书签、搜索 |
| 750 到 1550 行 | `DrawerView` 中的设置面板 | `SettingsViewModel` 和它的子视图模型 | 设置首页、排版、朗读、点击区 |
| 其余部分 | 留在 `MainWindow` | `ShellViewModel` | 遮罩、提示消息、确认框 |

书架和阅读页继续用可见性切换，不使用模板替换内容。这样视觉树的加载顺序和布局时机与迁移前一致。

### 3. 状态归属

| 迁移前的字段（`MainWindow`） | 迁移后的位置 |
|---|---|
| `_ctx`、`_bookId`、`_bookFileName` | `ReaderSession` 保存书上下文和书编号；文件名进入 `ReaderViewModel` |
| `_currentChapter`、`_currentPage`、`_chapterPages` | `ReaderSession`。对外发布当前页：章序号、章标题、页序号、总页数、页切片、全书百分比 |
| `_pager`、`_lastPager*` | `ReaderSession` 保存分页参数。分页器仍由 `WpfTextPager` 实现 |
| `_pendingHighlight` | `ReaderSession` 定位方法的参数 |
| `_jumpBackFrom`、`_progressDragging` | `ReaderViewModel` 的回退目标和拖动状态 |
| `_searchCts` | `SearchViewModel`，使用命令自带的取消令牌 |
| `_ttsActive`、`_ttsCts` | `ReaderViewModel` 的朗读状态。朗读引擎仍是 `TtsService` |
| `_chapterItems` | `ReaderViewModel.Chapters`。条目改为可通知的对象，不再调用 `Items.Refresh()` |
| `_theme`、`_tapZones`、`_running`、`_typo`、`_lineSpacing`、`_fontIndex`、朗读语速 | `SettingsViewModel` 的子视图模型，通过 `SettingsStore` 读写 |
| `_shelfBooks`、筛选框内容 | `ShelfViewModel` |
| `_drawerOpen`、`_subPanel`、确认框内容 | `ShellViewModel` |
| `_chromeVisible`、`_chromePinned`、`_chromeHideDelay` | 保留在 `ReaderView` 的代码后置中 |

### 4. `ReaderSession`

`ReaderSession` 只依赖 `InkReader.Core`，不引用任何控件，可以用假的分页器做单元测试。

对外的方法：

- `OpenBookAsync(path)`：打开书并恢复进度
- `NextPageAsync()`、`PrevPageAsync()`：翻页和翻章
- `GoToChapterAsync(index)`：跳章
- `SeekToOffsetAsync(globalOffset, highlightLength)`：按全书偏移定位，并设置高亮
- `RepaginateAsync(PagerSpec)`：排版或版心尺寸变化后重新分页，并停留在原来的阅读位置

规则：

- 每次操作开始时，把内部的操作序号加一，并取消上一次尚未完成的操作
- 操作中的异步加载结束后，先比较操作序号。序号不一致说明已经有更新的操作，这次的结果直接丢弃
- 章序号和页序号只在异步加载之后、序号一致时修改。迁移前的实现在加载之前就写入章序号，这是旧结果覆盖新状态的原因
- 页缓存使用 `InkReader.Core` 中已有的 `LruCache`，最多保留 7 章。换书或分页参数变化时清空
- 位置变化时发布当前页的快照。进度保存、目录高亮、页面渲染都由订阅方完成

分页的接口定义在 App 层：`IChapterPager.Paginate(text, chapterIndex, title)`，由 `WpfTextPager` 实现。分页参数（版心宽高、DPI、字体、字号、行距、缩进、字距、段距、字重、首页预留高度）由 `ReaderView` 根据布局计算并传给 `ReaderSession`。

### 5. 输入

| 按键 | 迁移前 | 迁移后 | 绑定位置 |
|---|---|---|---|
| 右方向键、空格、PageDown | 窗口级处理，光标在输入框内也会触发 | 下一页命令 | `ReaderView` |
| 左方向键、PageUp | 同上 | 上一页命令 | `ReaderView` |
| `T` | 同上 | 锁定或解除锁定工具栏 | `ReaderView` |
| `+`、`-` | 同上，书架页也会触发 | 字号增减命令 | `ReaderView` |
| Ctrl+O、Ctrl+F | 窗口级处理 | `ShellViewModel` 的命令 | `MainWindow` |
| Esc | 窗口级处理，按顺序退出 | `ShellViewModel.EscapeCommand`，按确认框、二级面板、抽屉、阅读页的顺序退出 | `MainWindow` |
| 搜索框内回车 | `OnSearchKeyDown` | 搜索命令 | 搜索面板 |

视图上的按键绑定只在焦点位于该视图内部时生效，所以输入框里的按键不会再触发翻页。打开书和关闭抽屉之后，视图把键盘焦点放到阅读区。

### 6. 保留在视图代码后置的内容

以下内容属于纯视觉行为，继续写在视图的代码后置中：

- 工具栏和底栏随指针位置显示、隐藏和锁定，包括 320 毫秒和 2400 毫秒两个计时
- 抽屉、提示消息、回退提示、翻页的动画和自动消失的计时
- 进度条的拖动开始、拖动结束和点击定位。位置换算成百分比后交给视图模型的命令
- 页眉页脚、分隔线、进度条宽度随窗口尺寸变化的布局计算
- 应用主题资源、打开文件对话框、文件拖放、键盘焦点的转移
- 把当前页的页切片交给版心控件绘制

约束规则：视图的代码后置只能读写视图模型的属性、调用视图模型的命令，不能引用数据层的类型。这条规则由验证脚本检查。

### 7. 设置读写

`SettingsStore` 位于 `Services/`，把设置项的键名集中在一处，向视图模型提供有类型的读写方法。迁移前写在 `MainWindow` 中的 7 个设置键和 4 个排版一次性迁移（`typo.margins.v3`、`typo.body.v4`、`typo.body.v5`、`typo.divider.v6`）原样移到这里。

启动时 `SettingsStore` 读入全部设置并完成一次性迁移，视图模型在初始化范围内接收这些值。初始化范围内的属性变化不触发保存，代替迁移前的 `_loadingSettings` 标记。

### 8. 探针

步骤 1（在任何界面改动之前完成）：

- 设置了环境变量 `INKREADER_PROBE` 时，程序在探针的输出目录中新建一个临时数据库，不使用正式数据库
- `tools/verify.sh` 检查 8 个诊断文件全部存在、没有 `probe-error.txt`、诊断内容中没有 `FAIL`，任何一项不满足都返回失败

步骤 5 之后：

- 探针改为独立的类，不再属于 `MainWindow`。它读取视图模型的公开属性，以及视图为探针提供的内部状态属性

### 9. 验证脚本新增的架构检查

`tools/verify.sh` 增加第 4 关，出现以下任一情况时返回失败：

- `Views/` 目录下的代码引用了 `LibraryService`、`AppDatabase`、`BookContext` 或 `InkReader.Data` 命名空间
- `src/InkReader.App` 中出现 `async void`
- `MainWindow.xaml.cs` 超过 150 行

### 10. 需要确认的设计点

1. `+` 和 `-` 字号快捷键只在阅读页生效，在书架页不再生效
2. 滑块类设置的保存时机，从“每次变化立即保存”改为“停止变化 400 毫秒后保存，关闭窗口时保存剩余的值”
3. 页缓存最多保留 7 章。回到被淘汰的章时需要重新分页
4. （已取消）原定把迁移前的 18 张截图和 8 个诊断文件存放在 `docs/design/baseline/` 并纳入版本管理。2026-12-11 用户认为它没有用处，要求删除，不再做基线对比
5. 焦点在抽屉的输入框里时，翻页快捷键不再响应；打开书和关闭抽屉后，键盘焦点移到阅读区

## 实施计划

设计确认之后，按以下步骤执行。每个步骤结束时运行对应的验证，不提交代码。

| 步骤 | 内容 | 结束时运行的验证 |
|---|---|---|
| 1 | 探针和验证脚本改用临时数据库（原计划还包括记录基线，已取消） | 完整验证；确认正式数据库的修改时间没有变化 |
| 2 | 添加 CommunityToolkit.Mvvm；编写 `SettingsStore`、`ReaderSession` 和全部视图模型，暂不接入界面 | 新增的单元测试；原有 106 个测试 |
| 3 | 拆出 `ShelfView`、`ReaderView`、`DrawerView` 和设置面板，事件处理器逐个换成绑定和命令 | 编译（警告视为错误）；完整验证 |
| 4 | 切换到新的窗口结构，删除 `MainWindow` 中旧的窗口代码；改写探针 | 完整验证；架构检查 |
| 5 | 整理已知差异清单；编写用户验收步骤 | 完整验证 |

### 新增的单元测试

- `ReaderSessionTests`：翻页和翻章的边界；按偏移定位；快速连续跳章时只采用最后一次的结果；换书过程中旧书的加载不写回；页缓存淘汰后重新分页
- `SettingsStoreTests`：使用临时数据库读写每一项设置；4 个一次性迁移在旧数据上的结果，以及迁移只执行一次
- `ReaderViewModelTests`：进度保存的防抖；回退提示的文字和目标；朗读时翻页
- `SearchViewModelTests`：新搜索开始后，旧搜索的结果不再加入列表
- `ShelfViewModelTests`：筛选、移出书架、继续阅读卡片的选择

### 如何保持现有行为不变

- XAML 按视觉块整体移动到新的视图文件中，只改事件绑定为属性和命令绑定。不使用正则批量修改 XAML
- `docs/conventions.md` 第 8 节的 23 条规则在迁移后逐条核对
- 色卡、字体列表、点击区编辑器在迁移前由代码动态生成；迁移后改为带数据模板的列表控件，尺寸、间距和颜色取原代码中的数值

### 风险

- CommunityToolkit.Mvvm 需要联网下载。下载失败时步骤 2 无法开始
- 按键绑定依赖键盘焦点。焦点落在阅读区之外时快捷键不响应，需要在探针和手工验收中覆盖
- 把代码动态生成的界面改为数据模板，容易出现一两像素的间距差异，需要逐个面板对比
- 步骤 3 和步骤 4 完成之前，程序处于不能正常运行的状态。这段时间没有可以验收的中间版本
- 探针读取的内部状态发生变化，诊断文件中的数值可能受影响。迁移前的基线已删除，没有可供逐项对比的参照，数值的变化只能通过核对 `docs/design/ui-spec.md` 和手工验收发现

## 实现结果

### 步骤 1：探针和验证脚本改用临时数据库（2026-12-11 完成）

改动：

- `src/InkReader.App/App.xaml.cs`：新增 `OpenLibrary()`。Debug 版本设置了 `INKREADER_PROBE` 时，使用探针输出目录中的临时数据库，每次运行前清空
- `src/InkReader.App/MainWindow.xaml.cs`：数据层服务改为通过 `App.OpenLibrary()` 创建，正式环境的行为不变
- `src/InkReader.App/Diagnostics/ProbeTestData.cs`：新增。生成 3 本内容固定的测试书并登记到书架
- `src/InkReader.App/UiProbe.cs`：开书前生成测试书；测量工具栏和底栏期间锁定工具栏，避免 320 毫秒的自动收起影响测量和截图
- `tools/verify.sh`：检查 8 个诊断文件全部存在、没有 `probe-error.txt`、诊断内容中没有 `FAIL`、正式数据库及其日志文件在运行前后没有变化
- `docs/design/baseline/`：当时新增，存放 18 张截图和 8 个诊断文件。2026-12-11 按用户要求删除

验证结果：

- `bash tools/verify.sh`：通过。编译 0 个警告，106 个测试全部通过，探针没有 `FAIL`，正式数据库的修改时间保持在 2026-12-10 19:39
- 连续运行探针 3 次，8 个诊断文件完全一致，18 张截图中 17 张逐字节一致。`10-shelf-continue.png` 包含“上次读到”的时间，跨分钟后分钟数不同
- 验证脚本的失败路径：诊断文件缺失、诊断内容有 `FAIL`、存在 `probe-error.txt` 时都返回失败；全部正常时通过

### 步骤 2：引入 CommunityToolkit.Mvvm，编写设置存储、阅读会话和视图模型（2026-12-11 代码完成，测试待运行）

改动：

- `src/InkReader.App/InkReader.App.csproj`：引用 CommunityToolkit.Mvvm 8.4.2
- `Services/SettingsStore.cs`、`Services/ThemeService.cs`、`Services/DialogService.cs`：新增。设置键名、4 个一次性迁移、保存和防抖保存移到 `SettingsStore`
- `Text/WpfChapterPager.cs`：新增。按 `PagerSpec` 创建 `WpfTextPager`，实现 `IChapterPager`
- `ViewModels/`：新增 `ReaderSession`、`ReaderViewModel`、`SearchViewModel`、`ShelfViewModel`、`ShellViewModel`、`Messages`，以及 `Settings/` 下的主题、字号与行距、排版、页眉页脚、点击区、朗读视图模型
- `Converters/`：新增可见性、数值格式、图标几何等转换器

单元测试：

- `tests/InkReader.App.Tests/ReaderSessionTests.cs`：16 个测试，2026-12-11 运行通过。覆盖翻页和翻章的边界、按偏移定位与高亮、分页参数不变时不重新分页、版心变化后停留在原位置、页缓存不超过 7 章、较早的打开请求不覆盖较新的书、关闭后的状态
- `tests/InkReader.App.Tests/SettingsStoreTests.cs`、`ShelfViewModelTests.cs`、`SettingsViewModelTests.cs`：已编译，尚未运行

### 步骤 3 和步骤 4：拆分视图，切换窗口结构，改写探针（2026-12-11 代码完成，完整验证待运行）

改动：

- `MainWindow.xaml` 从 1606 行减到 87 行，`MainWindow.xaml.cs` 从 2694 行减到 106 行。窗口只承载 `ShelfView`、`ReaderView`、`DrawerView`、`ToastView` 和确认框，以及 Ctrl+O、Ctrl+F、Esc 三个窗口级快捷键
- `Views/`：新增 `ShelfView`、`ReaderView`、`DrawerView`、`ToastView`，以及 `settings/` 下的设置首页、排版、朗读、点击区面板。事件处理器改为属性和命令绑定，翻页等快捷键改为 `ReaderView` 上的按键绑定
- `App.xaml.cs`：组装数据层服务、视图模型和主窗口；窗口标题改为绑定
- `Diagnostics/UiProbe.cs`：改为独立的类，读取视图模型的公开属性，结束时关闭主窗口。`UiProbe.cs` 从项目根目录移到 `Diagnostics/`
- `tools/verify.sh`：增加第 2 关架构规则检查（见“设计”第 9 节），共四关
- 迁移前的 `MainWindow.xaml`、`MainWindow.xaml.cs`、`UiProbe.cs` 共三个文件的副本保存在 `artifacts/mvvm-ref/` 中作为对照，不纳入版本管理

验证结果：

- `dotnet build InkReader.slnx -c Debug -warnaserror`：通过，0 个警告
- 架构规则的三项检查（`Views/` 下的代码后置不引用数据层类型、没有 `async void`、`MainWindow.xaml.cs` 不超过 150 行）：逐项检查通过
- 完整验证 `bash tools/verify.sh`：2026-12-11 19:08 运行，第 1 关编译和第 2 关架构检查通过，第 3 关 121 个测试中 12 个失败（清单见“尚未完成”），脚本停在测试关，第 4 关未执行

### 与设计不一致的地方（待用户逐条确认）

| 编号 | 设计中的写法 | 实际实现 | 原因 |
|---|---|---|---|
| 1 | 目录结构中有 `Behaviors/` 目录，用于滑块拖动提交等附加行为 | 没有建立 `Behaviors/`。进度条的拖动、点击定位保留在 `ReaderView` 的代码后置中，通过视图模型的命令提交 | 拖动过程中需要读取进度条的几何位置，属于纯视觉行为 |
| 2 | `ReaderSession.OpenBookAsync(path)` 打开书并恢复进度 | `ReaderSession.OpenAsync` 接收一个打开书的委托；登记书架、读取和恢复进度由 `ReaderViewModel` 完成 | `ReaderSession` 只依赖 `InkReader.Core`，不接触书架数据库 |
| 3 | 遮罩、提示消息、确认框留在 `MainWindow` | 遮罩移到 `DrawerView` 中，与抽屉面板一起做开合动画。提示消息和确认框仍在 `MainWindow` 中 | 遮罩的淡入淡出需要与抽屉同步 |
| 4 | 探针结束时调用 `Application.Shutdown()` | 探针结束时调用主窗口的 `Close()`，由窗口的关闭流程保存进度并释放朗读引擎 | 与用户正常关闭窗口走同一条路径 |
| 5 | `ThemeService` 直接写应用资源 | 没有 `Application` 对象时只发布主题变化事件，不写资源 | 让视图模型可以在没有 `Application` 的单元测试中运行。程序运行时行为不变 |
| 6 | 单元测试清单中有 `SearchViewModelTests`，`ReaderViewModelTests` 包含朗读时翻页 | 没有搜索和朗读的单元测试（ISS-006） | 搜索结果通过 `Application.Current.Dispatcher` 送回界面线程，朗读依赖系统语音合成 |
| 7 | 验证脚本共三关 | 验证脚本共四关，第 2 关是架构规则检查；`AGENTS.md`、`docs/testing.md`、`docs/conventions.md` 中的“三关”相应改为“四关” | “设计”第 9 节已列出这项检查，这里只更新各文档中的关卡数量 |
| 8 | 保存迁移前的基线，验收时逐项对比 | 不保存基线。`docs/design/baseline/` 已按用户要求删除，验收标准 1 改为手工验收 | 用户认为基线没有用处（2026-12-11） |

### 验证结果（2026-12-11 修复后复跑，四关全绿）

- `bash tools/verify.sh` 通过：编译 0 个警告 → 架构规则三项通过（`MainWindow.xaml.cs` 123 行）→ **221 个测试全部通过**（Core 84、Data 16、App 121）→ 探针 8 个诊断文件齐全、无 `FAIL`、无 `probe-error.txt`，正式数据库没有被修改
- 上一次 19:08 的 12 个失败测试已全部修复，根因见 BUG-05 到 BUG-11

## 缺陷记录

| 编号 | 现象 | 根因 | 改动 | 状态 |
|---|---|---|---|---|
| BUG-01 | 2026-12-11 用户启动程序时窗口没有出现，崩溃日志（`%LOCALAPPDATA%\InkReader\logs\crash-20261211.log`）记录 `XamlParseException`：`CommandConverter cannot convert from System.String` | `Views/ReaderView.xaml` 中 `T` 键的绑定写成 `Command="ToggleChromeLock"`。字符串形式的命令名只对命令库中的内置命令有效，自定义的路由命令不能按名字解析。编译器不检查这一项，只在加载界面时出错 | 改为 `Command="{x:Static views:ReaderView.ToggleChromeLockCommand}"`，直接引用命令对象 | 已修改，重新编译通过；等待用户再次运行确认 |
| BUG-02 | 启动时崩溃：`InvalidOperationException: Sequence contains no matching element`（2026-12-11 18:37） | `SettingsViewModel.SelectedFont` 用 `Fonts.First(f => f.IsSelected)` 查找当前字体；字体列表初始全部未选中，而 `ReaderView` 在设置读入完成之前就读取它 | 当前字体改为视图模型自己的字段，初始值是默认字体；字体列表里的选中标记只用于显示。补充回归测试 `BeforeLoad_SelectedFontIsTheDefaultAndNothingIsSaved` | 已修复，待用户确认 |
| BUG-03 | 2026-12-11 18:44 启动后没有进入书架页，看到的是空白阅读页（用户报告“运行时没有正确进入到书架页面”） | 外壳把 `ShelfView` / `ReaderView` 的 `DataContext` 换成了 `ShelfViewModel` / `ReaderViewModel`，但两个页面的显隐仍用默认 `DataContext` 绑定 `ShellViewModel.IsReaderOpen`。该属性在子视图模型上不存在，绑定静默失败：书架的 `DataTrigger` 永不成立（保持 Visible），阅读页的 `Visibility` 回落到默认值 Visible，而它在 Grid 中声明在后，于是盖住了书架 | `MainWindow.xaml` 两处改为 `DataContext.IsReaderOpen` + `RelativeSource AncestorType=Window`；探针增加启动页守卫，启动时书架非 Visible 或阅读页非 Collapsed 即写 `probe-error.txt` | 已修复；守卫做负向验证：把绑定改回默认 `DataContext` 时探针报“启动页错误：书架=Visible，阅读页=Visible”，改回后通过，`01-shelf-light.png` 为书架页 |
| BUG-04 | 点窗口关闭按钮后窗口不消失、进程不退出（2026-12-11 19:06 复现；探针跑完后验证脚本无法收尾） | `OnWindowClosing` 置 `e.Cancel = true` 后启动 `ShutdownAsync`。这次保存流程全部同步完成，`Close()` 仍在 `Closing` 的处理栈里执行，WPF 以“窗口正在关闭”拒绝关闭（`InvalidOperationException`），异常作为未观察的 Task 异常只落日志，窗口于是永远关不掉 | `ShutdownAsync` 的 finally 先 `await Dispatcher.Yield(DispatcherPriority.Background)`，等 `Closing` 返回后再 `Close()`；`Close()` 外包 try/catch 记日志 | 已修复；真实库启动后关闭窗口，4 秒内进程退出（修复前窗口句柄不变、进程常驻） |
| BUG-05 | 全新数据库启动后字号是 14px（最小值）、行距和缩进也被读成用户设过的值 | `SettingsRepository.LoadAsync<T>` 在键不存在时 `return default`，传 `double` 得到的是 0 而不是 null；`SettingsStore` 用 `GetSettingAsync<double>` 读，0 被当成“用户存了 0”，随后被 `Math.Clamp(0, 14, 26)` 夹成 14。迁移前的窗口代码用 `fontSize is > 0` 挡了这一层，迁移时丢了 | `SettingsStore.LoadAsync` 的值类型改按可空类型读（`double?` / `int?`），并写明原因；`page.hfFontSize` 同步改 | 已修复；`LoadAsync_WithEmptyDatabase_ProducesDefaults`、`LoadAsync_FreshDatabase_ReturnsDefaultsAndWritesMigrationMarkers` 通过 |
| BUG-06 | 旧库里的行距 1.55 吸附档位时结果不可预测（实测落到 1.7） | `SpacingTiers.MinBy(t => Math.Abs(t - spacing))`：1.55 与两档的距离是 0.1500000000000013 和 0.1499999999999991，浮点误差让 1.7 胜出 | 距离先按 6 位小数取整，距离相同时取低的一档（1.55 → 1.4） | 已修复；`Load_SnapsLineSpacingToNearestTier` 的 8 个用例全过 |
| BUG-07 | 三档行距的单选只在界面上互斥：`IsSpacingLoose = true` 之后 `IsSpacingNormal` 仍是 true | 互斥完全依赖 `RadioButton` 的分组，视图模型自己不管，测试和一个视图模型实例上连点两档就出现两个选中 | `SetSpacing` 选中一档时把另外两档的选中标记清掉；取消选中仍然不改变行距 | 已修复；`SpacingRadios_AreMutuallyExclusive` 通过 |
| BUG-08 | 拖动进度条时底栏页码不显示「目标 73%」，仍是当前页码 | `PreviewSeek` 只把值存进 `PreviewPercent` 字段，而 `PageInfoText` 是字段支撑的属性，`OnPropertyChanged(nameof(PageInfoText))` 只发通知不重算 | 两个属性的变化改为调用 `RefreshDerived()`，由它按拖动状态重算页码文字 | 已修复；`DragPreview_ShowsTargetPercentInPageInfo` 通过 |
| BUG-09 | 字号、行距这类防抖设置在单元测试里永不写库（3 秒超时） | 防抖用 `DispatcherTimer`，测试线程没有消息循环，`Tick` 不会触发 | 防抖改为 `Task.Delay` + 版本号：每次排队加一，等到时版本号不一致就不写；到点后通过 `Dispatcher.InvokeAsync` 回到界面线程写库，没有 `Application` 时留在当前线程（与迁移前在界面线程写库一致） | 已修复；`FontSizeChange_IsSavedAfterTheDebounce` 通过 |
| BUG-10 | `Load_ClampsFontSize` 三个用例直接报 `ArgumentException: Int32 cannot be converted to Nullable<Double>` | 测试数据写成 `[InlineData(99, 26)]`（int），被测参数是 `double?`，xUnit 不做数值类型转换 | 测试数据改为 double 字面量 | 已修复（测试代码缺陷，非产品缺陷） |
| BUG-11 | 三个阅读页测试的断言不成立：设置 `SelectedChapter` 后章没跳过去；`SeekToPercent(50)` 的 `InRange(49,51)` 越界（实际 48.49）；跳页后连翻两页时假定不跨章 | 三处都是测试自己的时序/断言假设错了：跳章是异步的（`OnSelectedChapterChanged` 不等待）；按百分比定位落在目标页的**页首**，比目标最多早一页；第二次翻页恰好是章末时会正常跨到下一章 | 视图模型留出 `PendingChapterJump` 供测试等待（测试项目加 `InternalsVisibleTo`，跳章失败写崩溃日志）；落点断言改为「页首 ≤ 50% < 页尾」；翻页断言改为「前进一页：同章下一页或下一章第一页」 | 已修复（测试代码缺陷，非产品缺陷） |

## 用户验收步骤

### 验收环境
- Windows 11，窗口 1180 × 760，自动生成的测试书（3 章 × 6 段），迁移前的备份数据库

### 场景 A：启动与外观（验收标准 1）
1. 用迁移前的数据库（备份件）启动程序
2. 预期：进入书架页，封面、卡片排布、顶栏、底栏与迁移前一致
3. 打开一本读过的书
4. 预期：停在迁移前的位置，进度条位置和页码一致
5. 对照「与设计不一致的地方」8 条逐条确认

### 场景 B：阅读页交互（验收标准 1、4）
1. 依次按方向键、空格、PageUp、PageDown、`T`、`+`、`-`
2. 预期：翻页、锁定 / 解锁边栏、字号增减都正常，与迁移前一致
3. 点击进度条 25% 和 75% 处
4. 预期：跳页并浮出回退提示；点回退回到点击前的位置；普通翻页后提示消失

### 场景 C：输入框不触发快捷键（验收标准 3）
1. Ctrl+F 打开搜索，在搜索框里输入空格、`T`、`+`、`-`
2. 预期：字符正常输入，不翻页、不锁定边栏、不改变字号
3. 设置 → 排版 → 页眉 / 页脚模板框重复一次

### 场景 D：目录、书签与快速操作（验收标准 7）
1. 在目录里连续快速点三章
2. 预期：最终停在第 3 次点的章
3. 拖动进度条松手后立刻翻一页
4. 预期：从落点前进一页，不会跳回落点之前

### 场景 E：内存与数据隔离（验收标准 5、8、9）
1. 打开一本超过 7 章的书，逐章翻过两圈
2. 预期：不卡顿，任务管理器里进程内存不持续上涨
3. 记下 `%LOCALAPPDATA%\InkReader\inkreader.db` 的修改时间，运行 `bash tools/verify.sh`
4. 预期：四关通过；数据库修改时间保持不变

### 场景 F：关闭与退出（BUG-04 复验）
1. 点窗口关闭按钮
2. 预期：窗口消失，4 秒内进程退出；再次打开停在上次位置

## 验收记录

- 2026-12-15：用户验收通过；2026-12-16 工作分支 `work/CHG-20261211-01-mvvm-migration` 快进合并到 `main`。
- 2026-12-21：项目工作暂时全部完成，按用户指示将本工作项从 `docs/work-items/active/` 移入 `docs/work-items/archive/`，状态改为 `已完成`。
