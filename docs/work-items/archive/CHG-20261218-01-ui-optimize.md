# CHG-20261218-01 UI 原型 v2.9 / v3.0 落地 WPF

状态：已完成

## 目标

把已确认的设计原型（`docs/design/prototype/index.html`，v2.9 总体重组 1A/2B/3A/4B + v3.0 排版页改版）逐项落到 WPF 应用源码，保持现有功能与测试全绿，最终以 `bash tools/verify.sh` 四关通过为准。

## 包含

1. **设计令牌**（v2.9）：`ReaderThemes` 新增 `AccentFill / OnFill / Card / Field / Track / ScrollThumb / Ok / OkSoft / Warn / WarnSoft / Danger / DangerSoft` 并写入 `Ink.*`；`Styles.xaml` 默认值同步。
2. **基础控件**：按钮四级（primary 实心 accent-fill / secondary 描边 / ghost / danger，含 sm / lg / block）；分段控件改为轨道式（槽 surface2 / 选中 surface 浮起 + accent 字）；开关 36×20 开启 accent-fill；滑杆统一「进度填充轨道 + 16px 拇指」（去掉只有底栏才填充的特例）；滚动条 10px `--sb`。
3. **设置首页**：字号滑杆带单位「19 px」；新增行距滑杆（12–26 → 1.2–2.6 倍，值「1.7 倍」）；入口改名「朗读设置」、副标题「语音平台 · 默认音色 · 缓存」；排版入口副标题「页眉页脚 · 正文边距 · 字体与间距」。
4. **排版页 v3.0**：标题行 + 恢复默认（移入标题行）；「纸面预览」卡（按 0.2 比例且与阅读页同源公式）；「正文 / 页面」两页签；卡片化（文字 / 段落 / 页眉 / 页脚 / 正文边距）；正文字体两列网格；显示开关（2B：与内容模式分离，关闭时整卡退透明 + 提示）；分隔线子块（恒居中说明）；全部滑杆去步进盒、数值带单位；恢复默认确认文案更新且重置含字号 → 19。
5. **朗读设置二级页签**（4B）：标题「朗读设置」+「语音服务 / 音色与缓存」`.seg-tabs`；语音服务页（朗读方式 / 在线服务 / 平台与凭据 / 目录状态卡）；音色与缓存页（档位短标签 / 语速 / 默认音色手风琴槽（一次一个，展开隐藏缓存块）/ 缓存块）；档位短标签 2.0 / 1.0 / 大模型 / 精品。
6. **音色选择器 v2.9**：44px 行高、当前行浅强调底 + 左 3px 竖条 + 勾选、试听为中性描边小按钮（播放中强调描边）、列表高 228；默认音色槽内选择器隐藏档位胶囊与说明。
7. **朗读页签四态**（1A）：`unconfigured`（配置清单，不出现可点击的开始朗读）/ `ready`（已就绪 + 开始朗读 + 切换为系统朗读 + 书籍信息卡）/ `system`（未开始 + 系统朗读说明 + 切换到 AI 分角色）/ `playing`（正在朗读 / 已暂停 / 合成失败 + 服务行 + 控制条 + 语速）；错误条 `.tts-notice` 按 `CanRetry / CanOpenSettings` 给按钮；试听前自动暂停。
8. **探针与测试同步**：`UiProbe.cs` 断言与 XAML 结构同步；受影响的 VM 单元测试同步/新增。
9. **文档**：`docs/design/ui-spec.md` 修订表加 v2.9 / v3.0；`CHANGELOG.md` Unreleased；`docs/project-status.md`；`docs/conventions.md` 如有新实现规则。

## 不包含

- 不改动原型 HTML（已确认的设计稿保持原样）；
- 不提交、不推送、不合并（由用户决定）；
- 不引入新的第三方依赖；
- 不改朗读引擎/缓存/平台实现行为（只改界面状态呈现与派生属性）。

## 验收标准

1. `dotnet build InkReader.slnx -c Debug -warnaserror` 通过。
2. 架构规则通过（无 `async void`、视图后置不碰数据层、`MainWindow.xaml.cs ≤ 150` 行）。
3. 全部单元测试通过（含新增/同步的测试）。
4. `INKREADER_PROBE="artifacts/verify" dotnet run --project src/InkReader.App --no-build` 11 个诊断文件齐全、无 `FAIL`、无 `probe-error.txt`。
5. 四套主题下界面与原型一致（令牌生效、按钮/分段/开关/滑杆外观）。
6. 设置首页：字号显示「19 px」与行距「1.7 倍」可拖；入口文案为「朗读设置」。
7. 排版页：「纸面预览」随设置即时变化；显示开关关闭时整卡退透明且有提示；恢复默认含字号归 19；页眉/页脚隐藏时阅读页整块（含分隔线）不渲染。
8. 朗读设置：二级页签可切；默认音色槽手风琴同时只展开一个且展开时隐藏缓存块；档位短标签显示正确。
9. 朗读页四态按配置与播放状态切换，未配置时只显示清单与「去完成设置」。

## UI 设计

见 `docs/design/prototype/index.html`（v2.9 / v3.0，用户已确认）。

## 实施计划

| 步骤 | 内容 | 涉及文件 | 验证 |
|---|---|---|---|
| 1 | 设计令牌 + 默认值 | `Themes/ReaderThemes.cs`、`Themes/Styles.xaml` | build |
| 2 | 基础控件（按钮 / 分段 / 开关 / 滑杆 / 滚动条） | `Themes/Styles.xaml` | build + 探针 |
| 3 | 设置首页（字号单位、行距滑杆、入口改名、副标题） | `Views/settings/SettingsHomeView.xaml`、`ViewModels/Settings/SettingsViewModel.cs`、`SettingsStore.cs`（行距读写兼容） | build + 单测 |
| 4 | 排版页 v3.0（预览、页签、卡片、显示开关、两列字体、恢复默认） | `Views/settings/TypographyPanelView.xaml(.cs)`、`ViewModels/Settings/TypographySettings.cs`、`ViewModels/Settings/SettingsViewModel.cs`、`Core/Settings/RunningHeadFoot.cs`、`Views/ReaderView.xaml(.cs)`、`ViewModels/ReaderViewModel.cs` | build + 单测 |
| 5 | 朗读设置二级页签 + 档位短标签 + 手风琴 + 文案 | `Views/settings/VoicePanelView.xaml(.cs)`、`ViewModels/Settings/VoiceSettingsViewModel.cs`、`ViewModels/Settings/SettingsViewModel.cs`、`Views/DrawerView.xaml.cs`、`ViewModels/ShellViewModel.cs` | build + 单测 |
| 6 | 音色选择器造型与槽内隐藏胶囊 | `Views/VoicePickerView.xaml(.cs)`、`ViewModels/Speech/VoicePickerViewModel.cs`、`Views/settings/VoicePanelView.xaml` | build + 单测 |
| 7 | 朗读页签四态 | `Views/SpeechPanelView.xaml(.cs)`、`ViewModels/ReaderViewModel.cs`、`ViewModels/Speech/SpeechPanelViewModel.cs`、`ViewModels/Speech/RoleGroupViewModel.cs` | build + 单测 |
| 8 | 探针断言同步 | `Diagnostics/UiProbe.cs` | 探针 11 文件无 FAIL |
| 9 | 测试同步/新增 | `tests/InkReader.App.Tests/*`、`tests/InkReader.Core.Tests/*` | `dotnet test` |
| 10 | 文档同步 | `docs/design/ui-spec.md`、`CHANGELOG.md`、`docs/project-status.md`、`docs/conventions.md` | 审阅 |
| 11 | 全量验证 + 验收清单 | — | `bash tools/verify.sh` |

## 实现结果

### 改动文件
- **令牌与主题**：`Themes/ReaderThemes.cs`、`Themes/Styles.xaml`（`Ink.AccentFill / OnFill / Card / Field / Track / ScrollThumb / Ok / OkSoft / Warn / WarnSoft / Danger / DangerSoft` 四套主题值 + 默认值；按钮 `PrimaryButton / SecondaryButton / QuietButton / DangerButton / SubActButton / OutlineAccentButton`、`IconButton / IconToggle`、`SegRadio / LhRadio / MiniSegRadio`、隐式 `Button` 内容居中、隐式 `ProgressBar` 高 4px、带填充轨道的 Slider 与 10px 滚动条）。
- **图标与消息**：`Themes/Icons.xaml` 新增 `Ico.Check`；`ViewModels/Messages.cs` 新增 `PreviewVoiceEnded`（试听结束后由阅读页发回，选择器复位 `IsTrialPlaying`）。
- **设置首页与排版页**：`Views/settings/SettingsHomeView.xaml`；`Views/settings/TypographyPanelView.xaml(.cs)`（纸面预览、正文 / 页面页签、卡片化、显示开关与内容模式分离、两列字体、分隔线子块、恢复默认）；`ViewModels/Settings/TypographySettings.cs`（`RunningHeadSettings` 显示开关 `IsHeadShown / IsFootShown` 与记住的 `_headContent / _footContent`、`IsHeadCustomMode / IsFootCustomMode`，兼容 `IsHeadHidden / IsFootHidden`）；`ViewModels/Settings/SettingsViewModel.cs`（字号文本「 px」、行距连续 1.2–2.6 与三档快捷、`VoiceTab` 与 `OpenVoicePanel(tab)`）。
- **朗读设置**：`Views/settings/VoicePanelView.xaml`（二级页签、默认音色手风琴槽、档位短标签、缓存摘要、页脚文案；保留全部后置事件与控件名）；`ViewModels/Settings/VoiceSettingsViewModel.cs`（`TierOptionVm` 短标签、`DefaultVoiceSlotVm` 传入 messenger 与紧凑选择器、`ExpandedSlot / HasExpandedSlot`、`CacheSummaryText`、`ModeHint`、`FootText`、`ChevronUp`）；`ViewModels/Speech/SpeechPanelViewModel.cs`（`Picker` 传入 messenger）；`ViewModels/ShellViewModel.cs`（`OpenDrawer(DrawerTab.Settings, "voice" | "voices")` 分别直达两个页签）。
- **音色选择器**：`Views/VoicePickerView.xaml`（去外层卡片、44 行高当前行、试听中性描边按钮与播放中态、固定高 228 列表、空态）；`ViewModels/Speech/VoicePickerViewModel.cs`（`VoiceOptionVm` 可观察 `IsTrialPlaying`、`PreviewVoiceEnded` 复位、`Open(..., showTierChips)`、`HasTierFilter / ShowTierSummary`、`Close()` 恢复默认形态）。
- **朗读页签四态**：`ViewModels/ReaderViewModel.SpeechHome.cs`（新建 partial：`SpeechHomePhase`、`SpeechChecklistItemVm`、配置清单 `RebuildSpeechChecklist`、徽标 / 服务行副文 / 书籍信息卡 / 剩余分钟估算 `EstimateRemainMinutes`、`GoSpeechSettingsCommand`、`ChangeSpeechTierCommand`、`SwitchToSystemSpeechCommand`、`SwitchToAiSpeechCommand`、`StartSpeechCommand`、`StopSpeechCommand`）；`ViewModels/ReaderViewModel.cs`（各源属性变化时调 `NotifySpeechHome()`；`TrialVoiceAsync` 结束时发 `PreviewVoiceEnded`）；`Views/SpeechPanelView.xaml`（四态视图、共用服务行、错误条 `.tts-notice`、角色区、控制条、语速、底注；保留全部旧角色面板与子页的控件名与后置事件）。
- **服务层**：`Services/Speech/SpeechSettingsStore.cs`：`SaveSecretsAsync` 末尾补发 `CatalogChanged`（凭据保存后「是否已配置」会变）。
- **探针**：`Diagnostics/UiProbe.cs`：`DumpTtsPanelAsync`（② 系统未开始、③ 播放中、⑧ 未配置清单、⑨ 豆包未配置清单）、`DumpDoubaoTtsAsync`（⑬ 就绪）、`DumpVoiceSettingsAsync`（① 二级页签、③b 切换、④ 槽头高 44、⑤ 槽内紧凑形态、⑥ 缓存块收起提示、⑰ 单档选择器 228、⑳ 直达页签）、`DumpTypoPanelAsync`（①a 默认正文页签与预览尺寸、①a2 页面页签、①b 页脚 4 段、结尾切回正文并截图 `13b`）。
- **测试**：同步 `SettingsViewModelTests`（字号带单位、行距连续与三档快捷、恢复默认含字号）、`VoiceSettingsDoubaoTests`（槽内不显示档位说明）、`VoicePickerTests`（紧凑形态 2 条）；新增 `ReaderSpeechHomeTests`（9 条）、`SettingsPanelsTests`（8 条）。
- **文档**：`docs/design/ui-spec.md`（修订表 v2.9 / v3.0）、`CHANGELOG.md`（Unreleased Added / Changed）、`docs/project-status.md`、`docs/conventions.md`（§12）、`docs/testing.md`。

### 自动化验证结果
- `bash tools/verify.sh`：四关全部通过（2026-12-18）。
  - 编译 `-warnaserror`：0 警告 0 错误。
  - 架构规则：`MainWindow.xaml.cs` 123 行（上限 150）；视图后置不引用数据层；无 `async void`。
  - 测试：584 个全部通过（Core 84、Data 16、Speech 210、App 274）。
  - 走查探针：11 个诊断文件齐全、无 `FAIL`、无 `probe-error.txt`；正式数据库与正式朗读缓存未被修改。

### 假设（实现期自行决定）
- 朗读页签四态中的「播放中」判定为 `IsTtsActive`（系统朗读与 AI 分角色共用），「已就绪 / 未配置」只看当前 AI 分角色配置；未配置时 `StartSpeechCommand` 不启动新逻辑，仍复用原有 `ToggleTtsAsync` 的错误提示路径，旧 `ToggleTtsCommand` 语义不变。
- 书籍信息卡的「上次读到」只有页码（现有数据没有可靠的「上次阅读时间」），书未打开时显示「上次读到：尚未开始」；章节为空时只显示页码 / 进度。
- 豆包目录 `Idle`（已保存密钥但尚未拉取）在配置清单里给「待获取」+「去刷新」操作；目录 `Loading` 且有旧缓存时该行算已就绪并显示「正在更新音色列表…」；`Failed` 有缓存时算已就绪并提示「更新失败：…（仍使用上次缓存）」+「重试」。
- 平台角标放在标题行右侧，由 `Speech.ShowProviderBadge`（当前为 AI 分角色）控制；系统朗读与系统播放时隐藏。
- 设置 · 朗读二级页签只是呈现状态，不落库；`OpenVoice` 命令默认进「语音服务」页签，「voices」直达只经抽屉消息参数传入。
- 错位 / 排版页滑杆：字号滑杆仍按 0.5 步进；「行距」在首页是 12–26 连续滑杆，在排版页正文页签保留「紧凑 / 标准 / 宽松」三档快捷（值恰为 1.4 / 1.7 / 2.0 时点亮）。
- 默认音色槽的禁用行（豆包目录空 / 未获取）沿用原有 `IsEnabled = false`，点行不展开；展开箭头为下箭头旋转 180°。

### 实现期修复记录（未影响已确认设计，均属探针 / 测试口径同步）
- 探针 `DumpTtsPanelAsync` ⑧ 与 `DumpDoubaoTtsAsync` ⑬ 原先用 `SpeechStartButton.Visibility != Visible` 判断「不在屏上」，但面板用 `Bool2Vis` 隐藏整块时按钮自身的 `Visibility` 仍是 `Visible`；改用 `IsVisible`。
- 探针 `DumpVoiceSettingsAsync` ④ 量的是列表容器高度（含 1px 边框 + 8 间距 = 54），改为量模板里的 `SlotHead`（44）；⑩ 组内分隔线随「在线服务」分组一起内缩两层 6（相对 host 左 12、宽 host−24），按 `.set-div.in-group` 几何修正期望。
- 探针 `DumpTypoPanelAsync` ①b 仍按旧版页脚 5 段断言，v3.0 页脚内容为 4 段（页码·进度 / 页码 / 进度 / 自定义），改为 4 段。
- 探针 `DumpBottomBar` ③b 与 `DividerGeometry` 的 1px 断言未考虑 125% 缩放 + `UseLayoutRounding`（1 DIP 舍入为 1 物理像素 = 0.8 DIP，整框收 1 DIP），容差按 `1 / DpiScale` 放宽；底部胶囊本身未改。

## 缺陷记录

（暂无用户验收缺陷）

## 用户验收步骤

### 验收环境
- 操作系统：Windows 11
- 窗口尺寸：1180 × 760（与原型一致；高分屏 125% 缩放也可）
- 测试书：自动生成的测试书（或书架里任意一本有章节的书）
- 启动：`dotnet run --project src/InkReader.App`（Debug）

### 场景 A：设计令牌与基础控件外观
1. 打开任意一本书进入阅读页，展开「设置」抽屉，切到「设置」首页，依次切换「纸白 / 护眼 / 羊皮纸 / 夜间」四套主题。
2. 依次查看设置首页、排版页、朗读设置页里的主按钮、描边按钮、分段控件、开关、滑杆和抽屉滚动条。
3. 预期：主按钮是实心强调色 + 反白字；分段控件是「轨道 + 选中块浮起」；开关 36×20、开启时强调色；滑杆左侧有填充进度、16px 圆头拇指；滚动条细窄；四套主题下文字和控件对比度正常，没有写死的颜色残留。

### 场景 B：设置首页（字号单位、行距滑杆、入口文案）
1. 在设置首页找到「排版」卡片里的字号滑杆，观察右侧数值；拖动它。
2. 找到「行距」滑杆（如首页未显示，向下滚动），观察右侧数值并拖动到最左（1.2 倍）和最右（2.6 倍）。
3. 观察两个入口标题与副标题。
4. 预期：字号数值形如「19 px」并随拖动变化；行距数值形如「1.7 倍」，可连续停在 1.3 / 2.1 等非整档值；入口显示「朗读设置 · 语音平台 · 默认音色 · 缓存」与「排版 · 页眉页脚 · 正文边距 · 字体与间距」。

### 场景 C：排版页 v3.0（预览、页签、卡片、显示开关、恢复默认）
1. 点开设置首页「排版」入口，进入排版页。
2. 观察左上「纸面预览」卡；依次拖动字号 / 行距 / 字距 / 段距等滑杆，观察预览。
3. 点「正文 / 页面」两个页签来回切换；在「页面」页查看页眉、页脚、分隔线、正文边距四张卡片。
4. 在「页面」页把「页眉」右上角「显示」开关关掉，再打开；关掉期间切换页眉「内容」（章节名 / 书名章节 / 自定义）。
5. 回到阅读页观察页眉页脚；再回排版页点标题行右侧「恢复默认」，确认后观察。
6. 预期：预览随设置即时变化且版式不跳动；两个页签各自显示对应卡片（正文：文字 / 段落；页面：页眉 / 页脚 / 正文边距）；关掉「显示」后该卡退透明并出现提示，阅读页页眉整块（含分隔线）不渲染，重新打开后恢复原来的内容模式（隐藏期间切内容只记住选择，不改变隐藏状态）；「恢复默认」弹出确认，确认后字号回到 19 px、行距 1.7 倍、页眉页脚恢复显示与默认内容。

### 场景 D：朗读设置二级页签与默认音色手风琴
1. 从设置首页进入「朗读设置」；观察标题与下方两个页签。
2. 点「音色与缓存」页签；查看「音色档位」短标签（腾讯云四档为 2.0 / 1.0 / 大模型 / 精品，豆包为单档说明行）、「播放 · 语速」、默认音色三行、缓存块。
3. 点「旁白」展开选择器，再点「男声」，再点「男声」收起。
4. 预期：默认进入「语音服务」页签；切到「音色与缓存」后上方服务内容收起；默认音色展开时行高 44、左侧强调竖条与 180° 箭头，同一时间只展开一个；展开期间缓存块收起并显示「缓存设置已暂时收起，完成选择后恢复」；槽内选择器没有档位胶囊行与档位说明行，列表固定高度约 228；选中音色后自动收起并 toast。
   - 从朗读页签错误条 / 配置清单里的「去填写」或「去完成设置」进入时，应直达「语音服务」页签。

### 场景 E：音色选择器（朗读页签子页 & 豆包平台）
1. 在朗读页签（已就绪态）点某个角色行进入音色选择子页；观察列表行高、当前行样式、试听按钮。
2. 点任意一行右侧「试听」，再点另一项的「试听」。
3. 若配置了豆包平台：在设置 · 朗读「音色与缓存」展开默认音色槽，观察选择器（无胶囊、无说明行）；点角色后观察目录搜索与空态。
4. 预期：行高约 44；当前行浅强调底 + 左侧竖条 + 右侧勾选；试听按钮为中性描边小按钮，播放中的那项强调描边，切换或播完自动复位；列表高 228；豆包单档下槽内无胶囊行与说明行。

### 场景 F：朗读页签四态
1. 清空朗读配置或切到一个没有密钥的平台（如豆包未填密钥），打开抽屉「朗读」页签。
2. 观察标题行、错误条（如果刚点过开始朗读）、服务行、配置清单与主按钮；然后到设置里补齐配置（腾讯云 SecretId / SecretKey，或豆包 API Key + AccessKey / SecretKey 并等目录就绪）后回到朗读页签。
3. 预期（未配置）：标题右侧胶囊「待配置」；服务行「AI 分角色 · 平台」+「还需要 N 项配置才能开始」；「开始前还差 N 项」清单逐项列出（未填项黄点 +「去填写 / 重试 / 去刷新」，已就绪项绿点），没有可点的「开始朗读」；下方「去完成设置」与「配置完成后」三条权益；配置保存后清单即时刷新（无需重启）。
4. 预期（就绪）：胶囊「已就绪」；服务行写明可用音色数（腾讯云「档位名 · N 个音色可用 · 默认音色已设置」/ 豆包「N 个音色可用 · 默认音色已设置」）；主按钮「开始朗读」+ 居中弱操作「切换为系统朗读」；书籍信息卡显示封面、书名、章节、页码 / 全书进度、进度条与「上次读到：第 x 页」；底部说明从上次位置继续。
5. 预期（系统朗读）：胶囊「未开始」，服务行「系统朗读 · 使用系统自带语音，无需配置」，主按钮「开始朗读」，下方卡片「想要按角色分音色？」+「切换到 AI 分角色」。
6. 预期（播放中）：胶囊「正在朗读」/「已暂停」/「合成失败」/「正在分析」按状态变色；服务行显示「第 x 页 · 第 i / n 段 · 整页单一音色（系统）或约剩 X 分钟（AI）」；角色区下方控制条有上一句 / 暂停·继续 / 下一句 / 结束，底部语速滑杆与说明；朗读出错时顶部出现错误条并给「重试 / 打开设置 / 换一档」中适用的按钮。

### 场景 G：朗读页签系统播放与错误条
1. 在系统朗读态点「开始朗读」，观察播放中的胶囊与服务行；点「结束」。
2. 在没有密钥的 AI 分角色态点「开始朗读」。
3. 预期：系统播放时胶囊「系统朗读中」，服务行「系统朗读 · 第 x 页 · 整页单一音色」，控制条可用；无密钥时出现错误条且不开始播放，「打开设置」可直达设置 · 朗读（语音服务页签）。

### 场景 H：边界与回归
1. 把窗口缩到很窄（约 1000 × 680）再拉宽，重复场景 C / D / F。
2. 在排版页把页眉 / 页脚都隐藏，翻几页再恢复显示；在朗读页切到系统朗读再切回 AI 分角色。
3. 预期：窄窗口下抽屉内控件不重叠、不截断关键按钮，滑杆与数值仍可见；隐藏页眉页脚后正文上移、无残留分隔线；朗读方式来回切换后角标 / 四态正确（系统态不显示平台角标），已保存的音色与设置不丢。

### 仅需自动化确认的验收项（无需手工操作）
- 验收标准 1–4：`bash tools/verify.sh` 四关全过（最近一次 2026-12-18：0 警告 0 错误、584 测试通过、探针 11 个诊断文件无 FAIL）。
- 自动化探针截图可对照 `artifacts/verify/`：`13-typo-panel.png`、`13b-typo-panel-text.png`、`14-drawer-tts-idle.png`、`14b-drawer-tts-playing.png`、`14d-drawer-tts-nokey.png`、`14g-drawer-tts-doubao.png`、`15b-settings-voice-service.png`、`15d-settings-voice-voices.png`。

## 验收记录

- 2026-12-21：工作分支改动经 PR #2 合并到 `main`；项目工作暂时全部完成，用户指示将本工作项从 `docs/work-items/active/` 移入 `docs/work-items/archive/`，状态改为 `已完成`。本次为项目阶段收尾归档，未新增逐场景手工验收记录。
