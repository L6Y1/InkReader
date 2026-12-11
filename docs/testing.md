# 测试与验证

> 只记录当前可以执行的验证方法。最后更新：2026-12-11。

## 1. 完整验证

交付用户验收前，以及每次提交前，必须运行完整验证：

```bash
bash tools/verify.sh
```

脚本在仓库根目录运行，依次执行四关，任何一关失败都会以非零状态退出：

| 关卡 | 内容 | 通过条件 |
|---|---|---|
| 1 | `dotnet build InkReader.slnx -c Debug -warnaserror` | 编译成功，0 个警告 |
| 2 | 架构规则检查 | `Views/` 下的代码后置不引用 `LibraryService`、`AppDatabase`、`BookContext` 和 `InkReader.Data` 命名空间；`src/InkReader.App` 中没有 `async void`；`MainWindow.xaml.cs` 不超过 150 行 |
| 3 | `dotnet test InkReader.slnx -c Debug --no-build` | 全部测试通过 |
| 4 | 走查探针（见第 4 节） | 8 个诊断文件全部存在，其中没有 `FAIL`；没有 `probe-error.txt`；正式数据库没有被修改 |

探针的输出目录是 `artifacts/verify/`，每次运行前会先清空。`artifacts/` 不纳入版本管理。

## 2. 按改动范围运行最小验证

每完成一个逻辑块，先运行对应层的验证：

| 改动范围 | 命令 |
|---|---|
| `src/InkReader.Core` | `dotnet test tests/InkReader.Core.Tests` |
| `src/InkReader.Data` | `dotnet test tests/InkReader.Data.Tests` |
| `src/InkReader.App` | `dotnet test tests/InkReader.App.Tests`，并运行一次探针 |
| 多个层 | 运行完整验证 |

## 3. 单元测试

测试项目使用 xUnit。最近一次完整验证（2026-12-10）共有 106 个测试：

| 项目 | 覆盖内容 | 数量 |
|---|---|---|
| `tests/InkReader.Core.Tests` | 编码识别、章节索引、分页、页眉页脚、排版设置、搜索、点击区映射 | 84 |
| `tests/InkReader.Data.Tests` | 书架仓储、书签仓储、阅读进度与设置、章节索引缓存、书架服务 | 16 |
| `tests/InkReader.App.Tests` | WPF 文本分页 | 6 |

- Core 测试不依赖界面，可以直接运行。
- Data 测试使用临时数据库，不读取用户的书架数据。
- App 测试分为两类：WPF 文本分页测试，以及界面层迁移到 MVVM 之后新增的视图模型测试（`ReaderSessionTests`、`ReaderViewModelTests`、`SettingsStoreTests`、`SettingsViewModelTests`、`ShelfViewModelTests`）。视图模型测试使用临时数据库和临时生成的样书，不需要 `Application` 对象，公共环境在 `TestHost.cs` 中。
- `SearchViewModel` 通过 `Application.Current.Dispatcher` 把搜索结果送回界面线程，没有 `Application` 对象时无法测试，目前没有单元测试，见 `docs/known-issues.md` 的 ISS-006。

## 4. 界面走查探针

探针只在 Debug 版本中存在，发布版本不包含。它会自动打开界面，把关键状态渲染成截图，并写出诊断文件。

```bash
INKREADER_PROBE="<输出目录>" dotnet run --project src/InkReader.App
```

### 4.1 截图

截图按顺序编号，包括书架（纸白、夜间、网格、继续阅读）、阅读页、各个抽屉（目录、搜索、设置、点击区、书签）、底栏、页眉页脚和排版面板。自渲染截图的尺寸约为界面逻辑尺寸的 1.48 倍（例如 1748 × 1084 的图片），裁剪或放大时按这个比例换算。

### 4.2 诊断文件

每项检查输出一行结果，未通过的检查标记为 `FAIL`。

| 文件 | 检查内容 |
|---|---|
| `diag.txt` | 版心、行高、书架卡片宽度 |
| `diag-contrast.txt` | 抽屉前景色的对比度 |
| `diag-tapzones.txt` | 九宫格结构、动作映射、锁定规则 |
| `diag-chrome.txt` | 边栏唤出范围的几何关系 |
| `diag-bottom.txt` | 底栏几何关系，以及进度条点击定位是否接通 |
| `diag-running.txt` | 页眉页脚的几何关系、文字与分隔线宽度、联动、隐藏后的重排 |
| `diag-typo.txt` | 排版二级面板的导航、分段不越界、对齐、分隔线、边距、字距、字重、自定义、恢复默认 |
| `diag-jumpback.txt` | 回退提示的出现位置、页码口径、点击回退、翻页后隐藏 |

### 4.3 编写探针断言时要注意的规则

- 探针运行结束时必须关闭主窗口，否则 `tools/verify.sh` 的第 4 关会一直等待。
- 比较窗口几何时使用 `ReaderPanel` 或 `PageHost` 的尺寸。不要使用 `Window.ActualHeight` 和 `ActualWidth`，这两个值包含标题栏和边框。
- 分页器可能在界面完成布局前拿到 1px 的高度。断言前要等待布局完成。
- 折行的避头规则允许一行多出一个字符。给字距或行宽写断言时，容差按一个字宽计算，不使用 0.5px。
- 涉及翻页的断言，结束时要把页码翻回去。探针不应该改变测试书的阅读位置。
- 量边栏位置前，先让边栏处于显示状态并等待动画结束。边栏隐藏时有 12px 的位移，量出的位置与可见状态不同。
- 新增交互功能时，断言要同时检查“事件是否接通”和“结果是否生效”，只检查计算结果的断言发现不了接线问题。

## 5. 视觉回归对比

对比程序界面与原型时：

1. 使用无头 Chrome 渲染原型 `docs/design/prototype/index.html` 并截图。需要指定独立的 `--user-data-dir`，避免与已经打开的浏览器冲突；
2. 运行探针，取得程序自渲染的截图；
3. 逐项比对尺寸、间距、组件结构和配色；
4. 需要判断是否逐像素一致时，使用 Pillow 的 `ImageChops.difference(a, b).getbbox()`，结果为 `None` 表示两张图一致。

探针使用临时数据库和自动生成的测试书。连续运行探针时，输出是稳定的。书签的时间和“上次读到”的时间包含分钟数，跨分钟后这两处文字会不同。

## 6. 手工验收

自动化验证通过后，由用户按工作项中的验收步骤进行手工验收。

- 验收环境：Windows 10 / 11，参考窗口尺寸 1180 × 760；
- 每个场景包含编号的操作步骤和预期结果；
- 验收步骤覆盖工作项的全部验收标准；
- 视觉、交互手感、需求是否符合预期，只能通过手工验收确认。

## 7. 测试数据

- 探针运行时使用自动生成的测试书。`ProbeTestData` 在输出目录的 `testdata/` 中生成 3 本内容固定的测试书：`灯下漫记`（30 章，探针打开的是这一本）、`山河旧事`、`纸上随笔`。
- 探针使用输出目录中的临时数据库（`artifacts/verify/data/inkreader.db`），每次运行前清空，不读写正式数据库（`%LOCALAPPDATA%\InkReader\inkreader.db`）。`tools/verify.sh` 在运行前后比较正式数据库和它的日志文件，发现变化时返回失败。

## 8. 已知环境限制

- 测试和探针需要在 Windows 的桌面会话中运行，不能在没有界面的环境中运行。
- 探针进程的退出码不可靠，因此验证脚本通过检查诊断文件来判断结果。
- 目前没有持续集成配置，所有验证都在本地运行。

## 9. 可以在持续集成中执行的检查

| 检查 | 是否可以自动化 | 说明 |
|---|---|---|
| 编译（警告视为错误） | 可以 | |
| Core 单元测试 | 可以 | |
| Data 单元测试 | 可以 | 使用临时数据库 |
| App 单元测试 | 可以 | 需要 Windows 运行环境；视图模型测试使用临时数据库 |
| 界面走查探针 | 需要桌面会话 | 见 `docs/known-issues.md` 的 ISS-002、ISS-003 |
| 视觉回归对比 | 需要桌面会话和 Chrome | |
| 手工验收 | 不可以 | 由用户执行 |
