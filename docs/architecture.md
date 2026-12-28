# 墨阅 InkReader — 架构不变量与硬坑守则

> 只记录代码里看不出来但违反就会出 Bug 的架构契约、WPF/朗读/规则引擎反直觉硬坑，以及 UI 探针编写守则。修改代码或探针前按需阅读。

## 1. 分层与依赖红线

- **四层职责**：`Core`（纯 `net10.0`：编码、目录规则、替换净化、分页、搜索、设置模型）→ `Data`（SQLite 仓储与 `LibraryService`）；`Speech`（纯 `net10.0`：仅依赖 BCL + `System.Text.Json`，零 WPF/Data 引用）；`App`（WPF MVVM + 走查探针）。
- **禁引 `Microsoft.Windows.Compatibility` 元包**：它传递引入的私有 `System.Private.Windows.Core.dll` 落在输出目录后，会盖掉 .NET 10 框架同名程序集，导致所有剪贴板/粘贴操作抛 `FileNotFoundException`；`System.Speech` 与 `ProtectedData` 必须单独引用（`ClipboardTests` 守卫）。
- **代码后置与异步门禁**：`Views/` 代码后置只做纯视觉/动画/焦点/指针几何，禁引数据层类型；全项目禁 `async void`（不等待的调用写成 `_ = RunAsync()` 并在内部捕获异常写崩溃日志）；`MainWindow.xaml.cs` ≤ 150 行（均由 `tools/verify.sh` 静态拦截）。
- **版本号单点真源**：根目录 `Directory.Build.props` 声明 `<Version>`，打包脚本 `installer/build-installer.bat` 动态读取传参给 Inno Setup。

## 2. 核心状态与坐标不变量

- **原文字符偏移是唯一坐标真源**：`PageSlice.StartCharOffset`、`ReaderPage.GlobalOffset`、进度、书签、搜索命中与朗读起点一律使用原 TXT 字符下标。`PageSlice.Text` 必须保留含段首空白的原文切片（统一 2 字缩进只在视觉行跳过空白并把 `SourceStart` 指回原文下标；段首行落在页首切页时边界退回段落起点）；净化文本坐标只存在于 `CleanedChapter.TextMap`。
- **`ReaderSession` 独占阅读位置**：通过递增操作序号取消过期异步加载，视图与 VM 不另存章/页序号。发布新页时必须先调用 `RefreshDerived(page)` 刷新标题/页眉脚等派生属性，**最后**再赋 `CurrentPage`。
- **后台自动跟随不撤销用户操作**：朗读跟随翻页一律比较全书偏移，仅在 `lineGlobal >= 当前页末尾` 时移动，绝不往回拽；一次性起读偏移在首个 `await` 前取走并在 `StopTts()` 清空。
- **设置读取与异步命令**：
  - 值类型设置一律按可空类型读取（`GetSettingAsync<double?>` / `<int?>`），区分「键缺失」与「存了 0」；可选参数禁以 `0` 混充 `null`（入口折算为 `x > 0 ? x : null`）。
  - 滑块类设置用 400ms 版本号防抖 + `Dispatcher.InvokeAsync` 回界面线程写库，程序退出时刷盘；成组单选互斥由 VM 保证。
  - 绑定到按钮的异步命令必须快速返回（否则 `AsyncRelayCommand` 执行期按钮不可点），长循环放内部任务并保留 `Pending*` 属性供测试/探针对齐；循环写状态前须核对是否仍是当前轮次。
  - 启动加载完成时 `SpeechSettingsStore.Load` 须对实际变化的字段补发变更事件，防早先构造的 VM 停留在缺省态；不同直达目标的入口拆成独立命令（如 `OpenSettingsCommand` 回首页、`OpenVoiceSettingsCommand` 直达朗读设置），勿往共享命令塞子页参数。
  - VM 单元测试不依赖 `Application` 对象，统一用 `LibraryService.OpenAt` + `TestHost.cs` 操作临时数据库。

## 3. WPF 排版、样式与控件硬坑

- **排版语义**：行高按 CSS 口径 `字号 × 倍数`（非字体自然行高）；空行折叠；字距/字重/段距/边距改动必须**同时**传给 `WpfTextPager` 与 `PageView`。`PageView.LayoutBoxes` 是绘制、点击命中、右键判区与选区包围盒的唯一几何源；拖选须挂在 `TapZoneGrid` Preview 事件上以 4px 位移区分点格翻页（`_suppressTap`）。避头折行允许单行多带 1 个字符。
- **XAML 编写红线**：严禁用正则批量改 XAML；注释禁含 `--`；`ControlTemplate` 内元素通过 `TemplateBinding` 或 `Template.FindName` 访问；不在容器面板设 `Cursor`（防子元素继承不可见指针）。
- **样式与对比度**：
  - 隐式 `ListBox` 必须显式设 `Foreground`（否则夜间模式默认黑字）；选中态次要文字升为正文色保对比度。
  - `PathIcon` 描边绑 `AncestorType=Control`（`Border` 内显式设为 `Ink.Text2`）。
  - 需触发器生效的属性不在元素上写本地值；主题 `SolidColorBrush` 必须延迟创建。
  - 局部滑块样式从隐式样式派生键控样式（如 `InkSeekSlider`），勿改全局隐式 `Slider`；书架新菜单用显式 `x:Key` 样式，勿改服务于书签右键的全局隐式 `MenuItem`。
- **布局与边栏**：
  - 变长文本禁放 `Auto` 列；内容自适应宽容器禁放 `*` 列；需折行的分段用 `WrapPanel`；抽屉 `SegBar` 页签增减后须核对最右页签右边界。
  - 判鼠标真正离开窗口须同时满足左键未按下且指针在窗口外；左键拖拽途中禁自动收起边栏；停止/重启计时器的函数须检查全部返回路径；`TranslatePoint` 量边栏位置前须先处于可见态（隐藏态带 12px 位移）；分页器仅在版心尺寸变化 > 0.5px 时重排。
- **关键控件陷阱**：
  - **底栏 `ProgressSlider`**：必须显式 `IsMoveToPointEnabled="False"`（隐式样式默认 True 会在预览阶段吞掉点击），点击定位挂祖先 `ChromeBottom.PreviewMouseLeftButtonDown` 调 `Track.ValueFromPoint`，命中 thumb 时放行原生拖动。
  - **页眉页脚分隔线**：必须是 `Auto / * / Auto` 布局下的独立水平居中 `Rectangle` 并由代码算 `Width`（过窄夹到 0），禁在 `Border` 上用内边距/边框或 `Margin` 内缩。
  - **自定义模板 `ComboBox`**：`DisplayMemberPath` 对选中项无效（会露出 `ToString()`），一律用 `ItemTemplate`；排查看 `SelectionBoxItemTemplate != null`。
  - **`PasswordBox.Password`**：严禁绑定，后置监听 `PasswordChanged` 经 DPAPI（`CurrentUser`，entropy `InkReader.Speech.v1`）加密存库后 `Clear()`；日志与异常禁现明文。
  - **`OverlayScrollViewer`**：模板绑定只读属性 `VerticalOffset` / `HorizontalOffset` 必须显式写 `Mode=OneWay`，否则启动即抛 `XamlParseException`。
  - **混合行高目录列表**：固定 `VirtualizationMode=Standard`（`Recycling` 会复用容器导致 34/38 行高互换）；卷头在 `PreviewMouseLeftButtonDown` 拦截直接触发命令防改 `SelectedItem`；隐藏面板切回可见后在 `DispatcherPriority.Loaded` 补滚；像素滚动远端定位按真实容器位置重试校正（`ApplyTocScrollTarget`，最多 6 次）；**严禁**插入顶部/末尾补白行。

## 4. 朗读与规则引擎契约

- **语音平台扩展**：唯一扩展点是实现 `ITtsProvider` / `ITextAnalysisProvider` 并在 `SpeechProviderRegistry` 注册；上层服务、VM 与 XAML 零平台分支（`SpeechPipelineTests` 假平台守卫）。语速映射与文本上限差异放在 provider 内部。
- **平台隔离与动态目录**：凭据、默认音色、固定角色（缓存键 `(providerId, bookId)`）与音频缓存（键含平台 Id）全按分区隔离；豆包音色目录 `DoubaoVoiceDirectory` 为五态状态机（24h 过期，失败保留旧缓存），消费者须按需经 `SpeechSettingsStore.Catalog` 读取，**禁在构造函数缓存 `VoiceCatalog`**。
- **火山引擎协议细节**：OpenAPI HMAC 签名（`VolcOpenApiSigner`）对**原始字节**做 HMAC，签 `host;x-content-sha256;x-date`；Seed TTS 3.0 JSONL 响应逐行消费，收到 `final` 且 `reason = TTS_STREAM_FINAL_REASON_CLOSED` 才算完整。豆包情感请求扩展点集中于 `DoubaoRequestBuilder` 虚方法。
- **播放与缓存**：全应用仅阅读页持有一个播放器（设置页发 `Messages.PreviewVoice` 复用），音色选择器共用 `VoicePickerViewModel` / `VoicePickerView`；合成串行单飞 + 预取下一句 + 后台并发预取下一章分析（换章核对固定角色/档位/旁白快照，不一致则重建队列）。音频缓存键包含平台、音色、语速、文本与有效对白情感（中性沿用旧键），写入先 `.tmp` 再改名；平台拒收情感参数时自动去参重试并记住音色。
- **AI 章节分析防护**：提示词「已知角色」只传本章正文实际出现的名字；分段定位先去空白归一化并映射回原文偏移，段首片段兜底，`ChapterOffset == -1` 必须显式跳过；写分析缓存前校验退化（无角色段、含对白却全旁白、或含对白却单条旁白占比 ≥50%）与 JSON 异常，最多纠错重试 3 次，降级结果**绝不写缓存**；修改解析/定位逻辑须同步递增分析提供器版本 `Id` 淘汰旧缓存。
- **规则引擎（`Core.Rules` / `Toc` / `Replacement`）**：测试器与运行期共用 `RegexSafety`（200ms 超时、`CultureInvariant`、`\A(?:…)\z` 整行锚定；严格模式报错禁保存，运行期跳过或回落原文）。规则对象不存 `Scope / BookId`（归属看所在配置 `*.global` / `*.book.{id}`，执行顺序固定「本书 → 全局」先命中先生效）。`TocRuleEngine.Fingerprint` 覆盖有序启用规则全部有效字段并写入索引缓存校验；规则变更经 250ms 防抖 + 代数取消在后台重建索引并按全局偏移重映射书签。两面板共用 `RulePanelStyles.xaml`。

## 5. UI 走查探针（`UiProbe`）编写守则

- **切片自包含与唯一产出**：新增检查归入既有切片（或同步登记 `UiProbe.AllSlices` 与 `tools/verify.sh`）；前置环境在 `ResetForSliceAsync` 后自备、收尾放入 `finally`（翻页复位、切回系统朗读、关抽屉）；新增持久化设置键须加入 `SliceResetScalarKeys` 或书籍键清理。每个 `diag*.txt` 只由唯一切片一次写出；结束必须关闭主窗。
- **几何、可见性与隔离**：
  - 窗口几何量 `ReaderPanel` / `PageHost`，禁用 `Window.ActualWidth/Height`；子控件可见性查 `IsVisible`（非 `Visibility`）；`UseLayoutRounding` 下 1px 容差按 `1 / DpiScale` 算；浮层滚动条面板直接比较有无滚动条时的宿主 `ActualWidth`（不用 `ViewportWidth`）。
  - 自渲染截图按约 `1.48×` DPI 换算；`Popup` 是独立视觉根，需单独截图。
  - 交互断言须同时检查「事件接线」与「实际结果」；保存目录规则先在 `SaveAsync()` 返回后立刻读 `ToastMessage`，再 `await Reader.PendingTocRebuild` 对齐重建提示。
  - 探针严禁发起真实网络请求、严禁读写正式 `%LOCALAPPDATA%\InkReader` 数据库与朗读缓存。
