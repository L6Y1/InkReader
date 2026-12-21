# CHG-20261221-02 段首缩进改为「统一 2 字 / 保持原文」两选

状态：待用户验收

## 目标
排版「段落」卡里的段首缩进不再是一个开关，而是两种明确的方式：
「统一 2 字缩进」忽略 TXT 原文自带的段首空白，每段首行统一缩进 2 个字；
「保持原文缩进」不追加缩进，直接按 TXT 源文件里的空白渲染每段缩进。

## 包含
- 段落卡的「段首缩进」由开关改为两选分段：**统一 2 字缩进**（默认）／**保持原文缩进**，下方随当前方式显示一行说明
- 统一 2 字缩进：每个段落折行前去掉原文段首空白（全角空格、半角空格、Tab），只对视觉首行施加 2 字几何缩进，续行不缩进
- 保持原文缩进：不加几何缩进，原样渲染 TXT 原文的段首空白
- 纸面预览随当前方式反映段首缩进
- 两种方式即时重排并保存；重启、换书后保持；「恢复默认」回到统一 2 字缩进
- 旧设置沿用：`reader.indent_chars` 的 0 迁移为「保持原文缩进」，2 / 非 0 / 缺失迁移为「统一 2 字缩进」
- 页面切片 `PageSlice.Text`、全书偏移、朗读与书签定位仍使用原文（含段首空白），只有视觉行跳过被裁掉的空白
- 单元测试、界面探针与相关文档同步更新

## 不包含
- 修改段间距、行距、字间距、字重、字体等其它排版项
- 修改 TXT 源文件或入库文本的空白
- 修改搜索匹配、朗读断句的文本内容
- 新增「不缩进」第三档（保持原文模式下无缩进段落的显示就是无缩进）
- 修改目录 / 书签 / 搜索列表滚动逻辑

## 验收标准
- 排版 · 正文 · 段落卡显示两选分段「统一 2 字缩进」「保持原文缩进」，默认选中「统一 2 字缩进」，下方有一行当前方式说明；最右选项不挤出分段槽
- 统一 2 字缩进下，TXT 段首无论自带两个全角空格、多个半角空格、Tab 还是无空白，每段首行都从版心左侧缩进 2 个字，不叠加原文空白；续行不缩进
- 保持原文缩进下，不追加几何缩进，按 TXT 原文段首空白显示（例如四格全角仍是四格，无空白段落顶格）
- 切换方式后正文立即重新排版，纸面预览同步变化，重启程序后保持所选方式
- 旧版本存下 `reader.indent_chars = 0`（原开关关闭）时显示为「保持原文缩进」；存 2 或缺失时显示为「统一 2 字缩进」
- 「恢复默认」后回到「统一 2 字缩进」并保存
- 统一 2 字缩进下仍可正常选中正文、使用「从这里开始听」与朗读跟随；跨页处页切片连续、不丢字符
- 自动化验证（`bash tools/verify.sh`）四关全部通过

## 需要确认的问题
- 无

### 假设
- 选项名称润色为「统一 2 字缩进」「保持原文缩进」（原文提到的「统一2格缩进」「保持txt原文缩进」在界面里用更简短的中文表达，提示文案说明包含 TXT 原文空白）
- 仍沿用原存储键 `reader.indent_chars`（2 = 统一 2 字缩进，0 = 保持原文缩进），不新增键，也不做一次性迁移；原开关关闭（0）的语义就是「不自动加缩进、按原文空白渲染」，与「保持原文缩进」一致
- 「保持原文缩进」下不保留旧开关关闭时也没有的自动几何缩进；原文没有空白的段落就是顶格
- 统一 2 字缩进裁掉的只是视觉首行的段首空白；`PageSlice.Text` 保持原文切片，因此朗读、书签、全书偏移不受影响

## UI 设计

### 段落卡结构
- 标题「段落」下第一项：标签「段首缩进」+ 轨道式两选分段（`SegTrack` + `LhRadio`，与「行距」「字重」同一套样式）
  - 左项「统一 2 字缩进」，右项「保持原文缩进」；选中项浮起 + 强调色文字
- 分段槽下一行 11px 次要色说明，随选中项切换：
  - 统一：`忽略原文段首空白，每段首行统一缩进 2 个字`
  - 原文：`按 TXT 原文自带的空白缩进渲染，不额外添加缩进`
- 其下保持原「字间距」「段落间距」两行滑杆与原有间距

### 交互
- 点击任一项立即切换并重排当前页，纸面预览同步刷新
- 两项互斥；点已选中项不重复保存 / 不重复重排
- 切换方式后正文停在当前阅读位置（沿用分页器「重排后按全书偏移恢复位置」）

### 状态与边界
- 默认状态：统一 2 字缩进
- 恢复默认：回到统一 2 字缩进（并写入 2）
- 空段落 / 纯空白行：仍按空行折叠，不参与缩进
- 统一模式段落只有 1 个字符或极短：仍缩进 2 字；跨页续接的首段不缩进
- 保持原文模式：段落自带的段首空白原样显示，不做半角 / 全角归一化

### 验收截图
- `artifacts/verify/13c-typo-panel-paragraph.png`：正文页签滚动到段落卡，展示两选分段、选中态与说明行

## 实施计划

### 预计改动
- `src/InkReader.Core/Settings/ParagraphIndentMode.cs`：新增 `ParagraphIndentMode`（UniformTwoChars / Source）与 `ParagraphIndent` 存储值换算
- `src/InkReader.App/Text/TextLayoutEngine.cs`：新增 `CountLeadingIndentWhitespace`
- `src/InkReader.App/Text/WpfTextPager.cs`：按缩进方式处理段首空白与首行几何缩进；段首行切页时页边界回到段落起点，保持 `PageSlice.Text` 连续与 `SourceStart` 正确
- `src/InkReader.App/Text/WpfChapterPager.cs`、`src/InkReader.App/ViewModels/ReaderSession.cs`：`PagerSpec` 的缩进参数改为 `ParagraphIndentMode`
- `src/InkReader.App/Controls/PageView.cs`、`Views/ReaderView.xaml(.cs)`：`PageView` 依赖属性改为 `ParagraphIndentMode`，兼容旧 `RenderFromText` 路径
- `src/InkReader.App/ViewModels/Settings/SettingsViewModel.cs`：`IsIndentUniform / IsIndentSource`、`IndentMode`、`IndentModeHint`，读入 / 保存 / 恢复默认
- `src/InkReader.App/Views/settings/TypographyPanelView.xaml(.cs)`：段落卡两选分段与说明行；纸面预览随方式变化
- `src/InkReader.App/Diagnostics/UiProbe.cs`：排版面板检查增加段首缩进两选（界面选中、提示、版心首行缩进、切换事件、分段不越界、恢复默认），并补段落卡截图
- `tests/InkReader.App.Tests/WpfTextPagerTests.cs`、`SettingsViewModelTests.cs`、`PageSelectionTests.cs`、`TestHost.cs`：更新并新增测试
- `docs/design/ui-spec.md`、`docs/design/prototype/index.html`、`docs/conventions.md`、`docs/testing.md`、`CHANGELOG.md`：同步文档与原型

### 风险
- 分页器直接修改段落文本会导致 `PageSlice.Text` 与全书偏移错位：只裁视觉文本，原始切片与 `SourceStart` 必须保持原文坐标
- 段首行恰好落在页首切页时，若页边界取裁掉空白后的偏移，上一页会丢字符：切页边界必须回到段落起点
- 分页与渲染（`PageView.RenderFromText`）两处缩进口径不一致会导致断点与绘制错位：两处共用同一规则

## 实现结果

### 改动文件
- `src/InkReader.Core/Settings/ParagraphIndentMode.cs`（新增）：缩进方式枚举与存储值换算（2 = 统一 2 字，0 = 保持原文）
- `src/InkReader.App/Text/TextLayoutEngine.cs`：`CountLeadingIndentWhitespace` 统计段首空白
- `src/InkReader.App/Text/WpfTextPager.cs`：统一模式裁掉段首空白后按 2 字几何缩进折行；保持原文模式原样折行不加缩进；页切片保持原文、`SourceStart` 指回原文下标；段首行切页时页边界回到段落起点
- `src/InkReader.App/Text/WpfChapterPager.cs`、`ViewModels/ReaderSession.cs`、`Views/ReaderView.xaml(.cs)`：`PagerSpec` 与 `PageView` 改用 `ParagraphIndentMode`
- `src/InkReader.App/Controls/PageView.cs`：`ParagraphIndentMode` 依赖属性与 `RenderFromText` 同规则缩进
- `src/InkReader.App/ViewModels/Settings/SettingsViewModel.cs`：两选布尔状态、`IndentMode` / `IndentModeHint`、读入 / 保存 / 恢复默认 / 通知
- `src/InkReader.App/Views/settings/TypographyPanelView.xaml(.cs)`：段落卡两选分段（`IndentUniform / IndentSource / IndentHint`）与纸面预览
- `src/InkReader.App/Diagnostics/UiProbe.cs`：`diag-typo.txt` 新增 ⑥b 段首缩进检查，恢复默认检查加入缩进方式，新增 `13c-typo-panel-paragraph.png`
- `tests/InkReader.App.Tests/WpfTextPagerTests.cs`：新增 4 个分页测试（统一裁空白、保持原文、续行不缩进、段首行切页连续）
- `tests/InkReader.App.Tests/SettingsViewModelTests.cs`：读入映射、两选互斥与通知、持久化、恢复默认
- `tests/InkReader.App.Tests/PageSelectionTests.cs`、`TestHost.cs`：适配 `ParagraphIndentMode`
- `docs/design/ui-spec.md`（v3.0.1 修订行与正文）、`docs/design/prototype/index.html`、`docs/conventions.md` 第 1 节、`docs/testing.md`、`CHANGELOG.md`
- `tools/verify.sh` 未改动（沿用 CHG-20261221-01 已登记的 12 个诊断文件）

### 自动化验证结果
- `bash tools/verify.sh`：四关全部通过（2026-12-21）
  - 编译 `-warnaserror`：0 警告 0 错误
  - 架构规则：`MainWindow.xaml.cs` 123 行（上限 150）；视图后置不引用数据层；无 `async void`
  - 测试：590 个全部通过（Core 84、Data 16、Speech 210、App 280）
  - 走查探针：12 个诊断文件齐全、无 `FAIL`、无 `probe-error.txt`；正式数据库与朗读缓存未被修改
- 探针 `diag-typo.txt`：
  - `⑥b 段首缩进: 默认统一=True 统一生效=True(首行缩进=38.0) 切原文=True 原文生效=True(首行缩进=0.0) 事件=1 提示=True 分段=2 最右=240/240 OK`
  - `⑧ 恢复默认: 确认框=True 取消不落地=True 全回初始=True OK`

## 用户验收步骤

### 验收环境
- 操作系统：Windows 11
- 窗口尺寸：1180 × 760
- 测试书：准备一份 TXT，包含以下段落（文件名任意，导入墨阅）：
  ```text
  第一章 原文缩进测试

  　　这是两格全角空格开头的段落。
  　　　　这是四格全角空格开头的段落。
      这是四个半角空格开头的段落。
  这是无缩进的段落。
  ```

### 场景 A：两选分段与默认状态
1. 打开上述测试书，打开抽屉「设置」→「排版」→ 确认在「正文」页签
2. 向下滚动到「段落」卡
3. 预期：看到「段首缩进」标签，下方是两选分段「统一 2 字缩进」「保持原文缩进」，默认选中「统一 2 字缩进」，说明行显示「忽略原文段首空白，每段首行统一缩进 2 个字」，两项文字均完整显示、不被裁切

### 场景 B：统一 2 字缩进忽略原文空白
1. 保持选中「统一 2 字缩进」，关闭抽屉回到正文，翻到「第一章 原文缩进测试」这一页
2. 预期：四个段落的首行都从版心左侧缩进相同的 2 个字（四格全角、四个半角、无缩进段落对齐一致），不再出现原文缩进叠加成 4 格的情况；续行不缩进

### 场景 C：保持原文缩进
1. 打开抽屉 →「设置」→「排版」→ 段落卡，点击「保持原文缩进」
2. 预期：说明行变为「按 TXT 原文自带的空白缩进渲染，不额外添加缩进」，纸面预览的段首缩进消失；关闭抽屉回到正文
3. 预期：第一段约 2 格、第二段 4 格、第三段约 2 格、第四段顶格，按 TXT 原文空白显示

### 场景 D：即时重排与重启保持
1. 在场景 C 的「保持原文缩进」状态下切回「统一 2 字缩进」，观察正文立即恢复四段对齐 2 字
2. 再切到「保持原文缩进」，关闭程序后重新打开该书
3. 预期：重新进入排版页，仍选中「保持原文缩进」，正文按原文缩进显示

### 场景 E：恢复默认
1. 在「保持原文缩进」状态下点击排版页右上角「恢复默认」→ 确认
2. 预期：回到「统一 2 字缩进」，正文四段首行恢复统一 2 字缩进

### 场景 F：正文交互不回退（可选抽查）
1. 在「统一 2 字缩进」下，用鼠标拖选某段开头几个字，右键「从这里开始听」
2. 预期：选中与朗读起点落在你选中的文字上，不是段首被隐藏的空白上；翻页、目录跳章、书签位置与之前一致

## 验收记录

（等待用户验收）
