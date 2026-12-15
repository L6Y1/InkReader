# 测试与验证

> 只记录当前可以执行的验证方法。最后更新：2026-12-15。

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
| 4 | 走查探针（见第 4 节） | 11 个诊断文件全部存在，其中没有 `FAIL`；没有 `probe-error.txt`；正式数据库和朗读缓存没有被修改 |

探针的输出目录是 `artifacts/verify/`，每次运行前会先清空。`artifacts/` 不纳入版本管理。

## 2. 按改动范围运行最小验证

每完成一个逻辑块，先运行对应层的验证：

| 改动范围 | 命令 |
|---|---|
| `src/InkReader.Core` | `dotnet test tests/InkReader.Core.Tests` |
| `src/InkReader.Data` | `dotnet test tests/InkReader.Data.Tests` |
| `src/InkReader.Speech` | `dotnet test tests/InkReader.Speech.Tests` |
| `src/InkReader.App` | `dotnet test tests/InkReader.App.Tests`，并运行一次探针 |
| 多个层 | 运行完整验证 |

## 3. 单元测试

测试项目使用 xUnit。最近一次完整验证（2026-12-15）共有 376 个测试：

| 项目 | 覆盖内容 | 数量 |
|---|---|---|
| `tests/InkReader.Core.Tests` | 编码识别、章节索引、分页、页眉页脚、排版设置、搜索、点击区映射 | 84 |
| `tests/InkReader.Data.Tests` | 书架仓储、书签仓储、阅读进度与设置、章节索引缓存、书架服务 | 16 |
| `tests/InkReader.Speech.Tests` | 断句与切片、脚本装配、分段定位（空白差异与改写段尾）、角色音色分配（性别 / 年龄 / 不重复 / 只在本档位内）、四档音色目录与跨档命名、精品档 16k 采样率、腾讯云签名与错误映射（额度文案点名档位）、OpenAI 兼容解析与退化校验重试（全标旁白 / 无角色段 / 纯旁白不重试）、降级不写缓存、文件缓存、全流程降级 | 80 |
| `tests/InkReader.App.Tests` | WPF 文本分页、正文选中与命中换算、视图模型、朗读播放与设置（含角色映射写回、试听先停朗读、共用的音色选择器与行样式、选择器档位胶囊与空态、音色档位切换与持久化、切档后旧档自动分配按新档重挑而手动跨档保留、从选中处起读的起点与未知位置、朗读跟随不拽回翻页、换章衔接的预取时机与跨章跟随翻页） | 196 |

- Core 测试不依赖界面，可以直接运行。
- Data 测试使用临时数据库，不读取用户的书架数据。
- Speech 测试不访问网络：用假的 `HttpMessageHandler` 记录请求体与请求头，断言语义而不是字节顺序；缓存测试写入临时目录；全流程测试用一个假平台（假语音合成 + 假文本分析）跑通「分析 → 角色 → 断句 → 合成 → 缓存」，用来保证接入新平台不需要改动调用方。密钥相关断言会检查异常文本中不出现明文。
- App 测试分为两类：WPF 文本分页测试，以及界面层迁移到 MVVM 之后新增的视图模型测试（`ReaderSessionTests`、`ReaderViewModelTests`、`SettingsStoreTests`、`SettingsViewModelTests`、`ShelfViewModelTests`、`ReaderSpeechTests`、`SpeechSettingsTests`、`CloudSpeechTests`、`VoicePickerTests`、`VoiceTierTests`）。视图模型测试使用临时数据库和临时生成的样书，不需要 `Application` 对象，公共环境在 `TestHost.cs` 中。
- 正文选中的测试（`PageSelectionTests`）与分页测试一样在 STA 线程里构造 `PageView`，固定行高与段间距后直接用坐标点断言「点在哪 → 第几个字」，避免依赖字体度量；`ReaderSpeechStartTests` 用会记录合成文本的假朗读与假播放器验证起点：顶栏默认从页首、选中处从该句起读、读完继续往下走，以及「前一段位置未知时仍从选中的句子读起」。`ReaderSpeechChapterTests` 用可逐句放行的假播放器与可控制放行时机的假分析验证换章衔接：从章末起读时下一章开口页面跟到下一章、下一章分析在本章播放期间完成且第一句合成等本章最后一句开始播放才启动、预取之后改角色音色下一章用新音色、预取失败到换章处才报错且不重复分析。段落定位的测试（`OpenAiProviderTests`）直接用「模型把缩进/空行吃掉」与「模型改写段尾」两种返回，断言偏移指回原文的正确字符。
- 朗读相关的界面测试不需要联网：`CloudSpeechTests` 使用假的语音平台与假播放器（`WaveOutEvent` 不启动），覆盖逐句播放、跳句、暂停与续播、改音色、缓存、`LinePlaying` 只在真正播放时通知、换一批句子开始时通知里不带上一批的末句；`SpeechSettingsTests` 验证密钥以密文落库、掩码末 4 位、模式通知、角色映射，以及音色档位的缺省值、持久化与「切档只换未手改的默认音色」；`VoiceTierTests` 验证设置面板的四档单选、切档换默认音色与说明行、手动音色带跨档短名；`VoicePickerTests` 验证选择器默认停当前音色所在档、档位胶囊切换、跨档短名、单档空态与「在全部档位里搜」。
- `ClipboardTests` 需要桌面会话：它在 STA 线程里真实写入、读回一次剪贴板文本（先保存并恢复用户原内容），并检查输出目录里没有 WPF 框架程序集的私有副本。后者是 2026-12-14 粘贴崩溃的回归守卫，见 `docs/conventions.md` 第 9 节第 8 条。
- `SearchViewModel` 通过 `Application.Current.Dispatcher` 把搜索结果送回界面线程，没有 `Application` 对象时无法测试，目前没有单元测试，见 `docs/known-issues.md` 的 ISS-006。

## 4. 界面走查探针

探针只在 Debug 版本中存在，发布版本不包含。它会自动打开界面，把关键状态渲染成截图，并写出诊断文件。

```bash
INKREADER_PROBE="<输出目录>" dotnet run --project src/InkReader.App
```

### 4.1 截图

截图按顺序编号，包括书架（纸白、夜间、网格、继续阅读）、阅读页、各个抽屉（目录、搜索、设置、点击区、书签、朗读）、底栏、页眉页脚、排版面板和设置内的朗读页。自渲染截图的尺寸约为界面逻辑尺寸的 1.48 倍（例如 1748 × 1084 的图片），裁剪或放大时按这个比例换算。朗读相关的截图是 `14-drawer-tts-idle.png`、`14b-drawer-tts-playing.png`、`14c-drawer-tts-night.png`、`14d-drawer-tts-nokey.png`、`15-settings-voice.png`（系统朗读，下半个面板收起）、`15b-settings-voice-service.png`（AI 分角色，完整面板）、`15c-settings-voice-night.png`（夜间）、`15d-settings-voice-voices.png`（默认音色的三行，与朗读页签角色行同一副样子）、`15e-settings-voice-picker.png`（点某一行就地展开的音色选择器）、`15f-settings-voice-tiers.png`（设置 · 朗读的音色档位四选一与说明行）、`15g-settings-voice-tier-large.png`（切到「大模型」档后的默认音色行与 toast）、`16-select-speak.png`（正文选中一段并浮出「从这里开始听」）。

### 4.2 诊断文件

每项检查输出一行结果，未通过的检查标记为 `FAIL`。

| 文件 | 检查内容 |
|---|---|
| `diag.txt` | 版心、行高、书架卡片宽度；跳章后 `chapterHeader` 检查正文标题与当前章是否一致 |
| `diag-contrast.txt` | 抽屉前景色的对比度 |
| `diag-tapzones.txt` | 九宫格结构、动作映射、锁定规则 |
| `diag-chrome.txt` | 边栏唤出范围的几何关系 |
| `diag-bottom.txt` | 底栏几何关系，以及进度条点击定位是否接通 |
| `diag-running.txt` | 页眉页脚的几何关系、文字与分隔线宽度、联动、隐藏后的重排 |
| `diag-typo.txt` | 排版二级面板的导航、分段不越界、对齐、分隔线、边距、字距、字重、自定义、恢复默认 |
| `diag-jumpback.txt` | 回退提示的出现位置、页码口径、点击回退、翻页后隐藏 |
| `diag-tts.txt` | 抽屉五个页签的几何关系、朗读页在未开始与播放状态下显示的内容、角色行展开音色列表（默认停当前档、胶囊数量、列表高 240）、未配置密钥时的错误提示 |
| `diag-voice.txt` | 设置内朗读页的朗读方式、预设项、默认音色三行、密钥掩码行；系统朗读时在线服务块是否收起、切到 AI 分角色后是否出现、点默认音色行展开的选择器（当前档内的音色数、档位胶囊 5 个、当前档、说明行、当前标记一个、列表高 240）、选中后行上的名字与存储是否同步、是否自动收起；音色档位四档单选与说明行、切到「大模型」后默认音色行换成新档预设且选择器停在新档、切回默认档还原 |
| `diag-select.txt` | 正文选中：坐标换算的字符下标、选区文本与右键浮出的「从这里开始听」、从选中处起读的起点（页首 + 选区下标）、顶栏喇叭的默认起点（页首） |

### 4.3 编写探针断言时要注意的规则

- 探针运行结束时必须关闭主窗口，否则 `tools/verify.sh` 的第 4 关会一直等待。
- 比较窗口几何时使用 `ReaderPanel` 或 `PageHost` 的尺寸。不要使用 `Window.ActualHeight` 和 `ActualWidth`，这两个值包含标题栏和边框。
- 分页器可能在界面完成布局前拿到 1px 的高度。断言前要等待布局完成。
- 折行的避头规则允许一行多出一个字符。给字距或行宽写断言时，容差按一个字宽计算，不使用 0.5px。
- 涉及翻页的断言，结束时要把页码翻回去。探针不应该改变测试书的阅读位置。
- 量边栏位置前，先让边栏处于显示状态并等待动画结束。边栏隐藏时有 12px 的位移，量出的位置与可见状态不同。
- 新增交互功能时，断言要同时检查“事件是否接通”和“结果是否生效”，只检查计算结果的断言发现不了接线问题。
- 朗读相关的断言不要走真实网络：播放态用视图模型的 `LoadRoster` 直接构造，试听用小段文本的假平台或直接跳过。唯一允许走真实链路的是“未配置密钥”分支，它在发起请求前就会返回错误提示。探针不应产生云服务费用，也不应写入 `%LOCALAPPDATA%\InkReader\speech-cache`。
- 抽屉页签增多后，页签几何断言要比较最右侧页签的右边界是否超过 `SegBar` 的可用宽度，只看页签数量发现不了挤压。
- 朗读相关检查结束时，把朗读方式还原为系统朗读并清空角色列表，避免影响后续截图与诊断。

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
- 视觉、交互手感、需求是否符合预期，只能通过手工验收确认；
- 朗读功能需要真实的腾讯云密钥和网络：音色是否好听、角色分配是否合理、断句是否自然、播放是否跟手，只能由用户试听确认。自动化验证只覆盖请求格式、错误分类、顺序播放与缓存，不评价音频质量。

## 7. 测试数据

- 探针运行时使用自动生成的测试书。`ProbeTestData` 在输出目录的 `testdata/` 中生成 3 本内容固定的测试书：`灯下漫记`（30 章，探针打开的是这一本）、`山河旧事`、`纸上随笔`。
- 探针使用输出目录中的临时数据库（`artifacts/verify/data/inkreader.db`），每次运行前清空，不读写正式数据库（`%LOCALAPPDATA%\InkReader\inkreader.db`）。`tools/verify.sh` 在运行前后比较正式数据库和它的日志文件，发现变化时返回失败。
- 朗读缓存同理：探针设置 `INKREADER_PROBE` 时，缓存根目录落在输出目录的 `speech-cache/` 下，正式缓存 `%LOCALAPPDATA%\InkReader\speech-cache` 不会被写入。`tools/verify.sh` 在探针前后比较正式缓存的文件数与总大小，发现变化时返回失败。测试里涉及缓存的用例一律使用临时目录。

## 8. 已知环境限制

- 测试和探针需要在 Windows 的桌面会话中运行，不能在没有界面的环境中运行。
- 探针进程的退出码不可靠，因此验证脚本通过检查诊断文件来判断结果。
- 朗读的单元测试不联网，因此真实平台的接口变更、密钥失效、并发限流无法在自动化验证中发现，需要在手工验收时确认。
- 目前没有持续集成配置，所有验证都在本地运行。

## 9. 可以在持续集成中执行的检查

| 检查 | 是否可以自动化 | 说明 |
|---|---|---|
| 编译（警告视为错误） | 可以 | |
| Core 单元测试 | 可以 | |
| Data 单元测试 | 可以 | 使用临时数据库 |
| Speech 单元测试 | 可以 | 不访问网络，使用假 HTTP 处理器与临时缓存目录 |
| App 单元测试 | 可以 | 需要 Windows 运行环境；视图模型测试使用临时数据库，朗读播放测试使用假播放器 |
| 界面走查探针 | 需要桌面会话 | 见 `docs/known-issues.md` 的 ISS-002、ISS-003 |
| 视觉回归对比 | 需要桌面会话和 Chrome | |
| 手工验收 | 不可以 | 由用户执行 |
