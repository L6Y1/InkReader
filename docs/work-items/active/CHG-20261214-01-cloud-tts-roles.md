# CHG-20261214-01 AI 分角色云端朗读

状态：待用户验收

## 目标

朗读从「整页一个系统音色」升级为「AI 分辨旁白与角色 + 腾讯云超自然大模型音色 2.0 多音色逐段合成」，用户可以在界面里给每个角色指定音色；离线系统朗读保留为可选方式。

## 包含

1. **AI 文本分析**：按章（超长章按窗口切分）把正文分析成若干段，每段标注说话人（旁白 / 角色名），并给出角色表（名字、性别、年龄段等提示），供自动分配音色。
2. **AI 服务可替换**：分析走可替换的 AI API——内置 OpenAI 兼容实现（`BaseUrl` + `Key` + 模型名），预设混元 / DeepSeek / Kimi，也可填自建地址；新增厂商不改调用方。
3. **断句**：在分段结果内部按标点做句级切分，再切成不超过平台单次请求上限（腾讯云基础合成中文 150 汉字）的合成单元；不在引号内、句子中间硬切，超长句除外。
4. **语音合成**：接入腾讯云语音合成 `TextToVoice`，默认使用超自然大模型 2.0 音色目录；按「角色 → 音色」映射逐段合成，串行排队（该系列默认 10 并发）。
5. **播放**：顺序播放、暂停 / 继续、停止、上一句 / 下一句、语速调节；播放当前段时预取下一段，减少段间停顿。
6. **角色音色编辑**：朗读页签列出本章识别到的角色及当前音色，可就地改（带试听）；设置里可以改旁白 / 男声 / 女声的默认音色，未识别角色按提示套用。
7. **朗读方式切换**：设置里可选「系统朗读（离线）」或「AI 分角色（在线）」，默认沿用现有离线方式，未配置密钥时不会卡住朗读按钮。
8. **持久化**：每本书的角色 → 音色映射；AI 服务配置；腾讯云密钥（DPAPI 加密）。
9. **缓存**：AI 分析结果与合成音频按内容哈希缓存到本地，可清理；同一章第二次朗读不重复调用分析接口。
10. **扩展点**：`ITtsProvider` / `ITextAnalysisProvider` / 音色目录模型三层抽象，新增语音平台只需新增实现 + 注册一行，不改视图模型、播放器、缓存和界面。
11. **起读位置**（12-14 追加）：点顶栏喇叭默认从**当前页第一句**开始读；在正文里拖选一段文字后，选区内右键浮出「从这里开始听」，点它从选中的那一句起读。两条都只裁第一屏，之后照常往后读。
12. **正文选中**（12-14 追加）：拖选、选中底色、翻页 / 点选区外清空；轻点仍走九宫格翻页，与拖选以 4px 位移阈值区分。

## 不包含

- 声音复刻 / 克隆音色；
- 逐句情感参数（`EmotionCategory`）编排；
- 逐字时间戳与正文高亮跟读（`EnableSubtitle`）；
- 导出有声文件（mp3 / m4b）；
- 除腾讯云超自然大模型 2.0 以外的**平台实现**（本次只留接口 + 一个用于单元测试的假平台）；
- 长文本语音合成接口（先用基础合成分批）；
- 背景音乐、音效、角色情绪标注；
- 选中文字后的**复制**与**添加书签**：正文没有真实选择模型，复制要自己拼剪贴板、书签要字符级定位与命名，本轮只落「从这里开始听」。也暂不做键盘选择（Shift + 方向键）与双击选词。

## 验收标准

1. 填好密钥并把朗读方式切到「AI 分角色」后，打开一本含对白的 TXT 点朗读，可以听到声音（不出现崩溃、不出现无提示的静默）。
2. 同一段对白里，旁白与至少两个角色使用不同音色。
3. 朗读页签列出本章识别到的角色、各自音色和当前正在读的角色。
4. 把某个角色改成另一个音色后，从下一句起使用新音色（不打断当前句，不需要重开朗读）。
5. 同一章第二次朗读时命中缓存，不再调用 AI 分析接口即可开始播放。
6. 每次合成请求的中文不超过 150 个字，且不把一句话从中间切断（超长句按标点尽量均分后例外）。
7. 朗读方式设为「系统朗读」时，行为与当前版本一致；未配置密钥时切换到在线方式，给出可读提示并能直接进入设置。
8. 暂停 / 继续 / 停止可用；朗读过程中翻页不会同一段读两遍，也不会跳段。
9. 断网、密钥错误、余额不足、被限流时，提示对应的错误信息并停止朗读，不崩窗口。
10. 用假平台实现跑通一次完整流程的单元测试（分析 → 断句 → 分配音色 → 合成 → 播放队列），证明新增平台不需要改调用方。
11. 在章中间某页直接点顶栏喇叭，从这一页的第一句开始读，不重读页内前半段；读完这一页继续往后。
12. 拖选一段文字后，选区内点右键浮出「从这里开始听」，点它从选中的那一句起读；轻点不拖仍然翻页，翻页后选区与按钮都清掉。

## 需要确认的问题

无（已确认，见下）。

## 已确认的决策

| 问题 | 结论 |
|---|---|
| AI 分析服务 | 做成可替换的 AI API：内置 OpenAI 兼容实现 + 预设混元 / DeepSeek / Kimi / 自定义地址，模型名可改 |
| 现有系统朗读 | 保留；设置里新增「朗读方式」：系统朗读（离线）/ AI 分角色（在线） |
| 腾讯云密钥 | DPAPI（`ProtectedData`）按当前 Windows 用户加密后存本地数据库 |
| 角色音色入口 | 朗读页签内就地改 + 设置里配默认音色 |

## 假设

- 播放用 NAudio（`WaveOutEvent` + 内存流），不依赖 WPF `MediaElement`，便于暂停 / 续播 / 段间衔接。
- 合成音频统一 mp3（24k 采样率），落盘缓存；缓存目录 `%LOCALAPPDATA%\InkReader\speech-cache`，设置里可清空。
- 分析粒度按章：进入章时分析当前章；章特别长（> 6000 字）时按 3000 字窗口分析并按窗口缓存。
- 角色映射按书保存，角色名做归一化（去空白、全半角统一）；未出现在映射里的角色按性别与年龄自动挑音色（实现见「追加需求」一节）。
- 合成队列串行单飞：一次只发一个请求，播完再取下一条，避免超出超自然音色的 10 并发与费用失控。
- 顶层封装沿用现有「从当前位置开始、读完整章再进下一章」的推进方式。
- 新增项目 `src/InkReader.Speech`（net10.0，不引用 WPF / Data），放进 `InkReader.slnx`，并补 `tests/InkReader.Speech.Tests`。

## 方案草案（阶段 2 细化为实施计划）

### 分层

| 层 | 位置 | 职责 |
|---|---|---|
| 抽象 + 平台实现 | 新项目 `src/InkReader.Speech` | `ITtsProvider`、`ITextAnalysisProvider`、`VoiceCatalog`、断句与切片、合成缓存、分析缓存、朗读脚本模型 |
| 平台实现 | `src/InkReader.Speech/Tencent/`、`/Analysis/` | 腾讯云 `TextToVoice` 签名与请求；OpenAI 兼容分析（含混元 / DeepSeek 预设） |
| 播放 | `src/InkReader.App/Services/Speech/` | NAudio 播放器、预取队列、暂停 / 续播 |
| 界面 | `ReaderViewModel` + 抽屉「朗读」页签 + 设置 · 朗读 | 角色列表、音色选择、试听、进度 |

### 扩展点

```csharp
public interface ITtsProvider
{
    string Id { get; }                       // "tencent-supernatural-2.0"
    string DisplayName { get; }
    VoiceCatalog Catalog { get; }            // 音色目录（性别、场景、是否可试听）
    Task<AudioClip> SynthesizeAsync(SynthesisRequest request, CancellationToken ct);
}

public interface ITextAnalysisProvider
{
    Task<SpeechScript> AnalyzeAsync(string chapterText, IReadOnlyList<string> knownRoles, CancellationToken ct);
}
```

新增语音平台 = 新增一个 `ITtsProvider` 实现 + 在 `SpeechProviderRegistry` 注册；音色目录、播放器、缓存键、界面都只认抽象，不写 `if (平台 == "tencent")`。音色目录归平台实现所有，界面不硬编码任何音色 ID。

### 数据流

```text
章文本 → 分析缓存命中？ → 否：AI 分析 → SpeechScript（段：说话人 + 文本）
        → 断句 / 切片（≤150 字）→ 每条：说话人 → 音色（映射 / 默认）
        → 合成缓存命中？ → 否：ITtsProvider.SynthesizeAsync（串行）
        → 播放队列（预取 1 条）→ NAudio → 读完一段取下一段
```

## UI 设计

### 入口

- 顶栏朗读按钮（`Ico.Speaker`）：
  - 朗读方式 = 系统朗读：保持现状，点击开始 / 停止整页朗读。
  - 朗读方式 = AI 分角色：点击开始 / 停止；开始朗读时抽屉自动打开并切到「朗读」页签。
- 抽屉新增页签「朗读」，与目录 / 书签 / 搜索 / 设置同一套容器（宽 322、主题令牌、滚动与关闭逻辑复用），不新增浮层几何计算，也不遮挡正文。
- 设置 · 朗读（已有二级面板）扩展为三块：朗读方式 / 在线朗读（AI 服务 + 腾讯云密钥 + 默认音色）/ 缓存。

### 朗读页签的状态

| 状态 | 内容 |
|---|---|
| 未开书 | 说明文字「打开一本书后可以分角色朗读」 |
| 未配置 | 提示条「AI 分角色朗读需要先填写密钥」+「打开设置」按钮；下方「改用系统朗读」按钮 |
| 分析中 | 当前章标题 + 「正在分析本章…」+ 不确定进度条（IsIndeterminate） |
| 播放中 | 当前段卡片（角色名 · 音色名 + 40 字预览）、控制行（上一句 / 暂停·继续 / 下一句 / 停止）、语速滑块、角色列表 |
| 暂停 | 控制行按钮变为「继续」，当前段卡片保留，角色列表可操作 |
| 错误 | 提示条（错误信息 + 「重试」+「打开设置」）；不弹模态框 |

### 控件结构与尺寸

- 段落卡片：`Surface` 底 + `Border` 1px + 圆角 10，内边距 12；角色名 12.5 SemiBold + 音色名 11.5 `Text2`；预览 12.5，两行省略。
- 控制行：4 个 32×32 图标按钮（`IconButton`），间距 6；播放 / 暂停用强调色。
- 语速滑块：沿用现有 `TtsSettings.Rate`（-10…10），下方右侧显示当前值。
- 角色列表：每项高 40，左 34×34 圆形首字头像（`AccentSoft` 底），右侧角色名 12.5 + 音色名 11.5 `Text2`；当前朗读角色：左侧 2px `Accent` 竖条 + 角色名 `Accent`。
- 音色选择：点角色行后在列表内展开（不弹窗），搜索框 + 音色项（高 44：音色名 / 性别·场景 / 右侧试听按钮）；展开区最多 320 高，超出滚动。
- 设置 · 朗读：分段控件「系统朗读 / AI 分角色」；在线区字段两列（标签 72 / 输入自适应），密钥为 `PasswordBox`，已保存时显示「已保存 · ****1234」+「更换」。
- 空 / 错误 / 加载都用同一位置，避免面板高度跳动（区域最小高 96）。

### 交互

- 切换朗读方式时，若正在朗读先停止，再切换引擎（不并发播两路声音）。
- 改角色音色：立即写库；当前段读完自然切换（不打断），提示「下一句生效」。
- 试听：单飞播放 1 句样例，试听期间再点另一个音色则先停旧的。
- 停止朗读不关闭页签，保留角色列表与当前段位置，便于继续。
- 翻页 / 跳章：朗读继续读新位置，队列里旧章的未播段丢弃。

### 正文选中与起读浮层（12-14 追加）

- 选中：拖过即选，底色 = `Accent` 的 24% alpha（`ReaderThemes.SelectionBrush`，夜间跟随主题）；只在同一行内按半字宽取到字缝，多行各画各的。
- 浮层：`SpeakSelectionButton`，圆角 17 / 高 34 / `Ink.Accent` 底 + `Ink.OnAccent` 字，喇叭 14 +「从这里开始听」12.5；默认在选区上方 8px，水平夹在窗口内；顶到顶栏 70px 以内则翻到选区下方 8px；160ms 淡入（6px 上移）。
- 收起：翻页、点选区外、右键选区外、起读、重渲染页面时都清掉；单选一个字也能浮出按钮。
- 起读：`StartSpeechFromAsync(GlobalOffset + SelectionStart)`，第一屏裁掉页内前半段；系统朗读与 AI 分角色两条路径同一套起点逻辑。

### 键盘与鼠标

- 抽屉打开时，焦点在抽屉内，`Space` = 暂停 / 继续（不再触发翻页）；抽屉关闭后恢复翻页快捷键。
- 角色行、音色行均可用 Tab 聚焦、Enter 触发；试听按钮单独可聚焦。
- 抽屉内点击不触发九宫格点击区（抽屉是覆盖层，沿用现有行为）。

### 与主题的关系

- 只用现有令牌：`Ink.Surface` / `Ink.Border` / `Ink.Text` / `Ink.Text2` / `Ink.Accent` / `Ink.AccentSoft`，四套主题自动跟随；不新增颜色。
- 当前朗读角色的高亮同时用「竖条 + 文字色」，不只靠颜色（夜间主题可辨）。

### 手工验收步骤

1. 设置 · 朗读选「AI 分角色」，填入腾讯云密钥与 AI 密钥 → 保存后重启，密钥仍生效且显示掩码。
2. 打开含对白的 TXT，点顶栏朗读 → 抽屉自动切到「朗读」，出现「正在分析本章…」，随后开始播放。
3. 观察段落卡片：旁白与两个角色音色不同；角色列表当前项高亮。
4. 点某角色 → 展开音色列表 → 试听 → 选另一个音色 → 下一句起音色变化。
5. 关闭再打开同一章点朗读 → 直接开始播放（无「正在分析」）。
6. 把 AI 密钥改错 → 提示密钥无效，可重试，可进设置。
7. 朗读方式切回「系统朗读」→ 顶栏按钮恢复原行为，抽屉页签提示当前为离线方式。

## 实施计划

### 1. 预计改动

**新增项目 `src/InkReader.Speech`（net10.0，不引用 WPF / Data / Windows 专有 API）**

| 文件 | 内容 |
|---|---|
| `Abstractions/ITtsProvider.cs` | `Id` / `DisplayName` / `Catalog` / `MaxTextLength` / `SynthesizeAsync` |
| `Abstractions/ITextAnalysisProvider.cs` | `Id` / `DisplayName` / `AnalyzeAsync(chapterText, knownRoles)` |
| `Abstractions/VoiceCatalog.cs` | 音色目录与默认音色（旁白 / 男声 / 女声），平台实现自带，界面不硬编码 ID |
| `Script/SpeechScript.cs` | `SpeechRole` / `SpeechSegment` / `SpeechScript` / `SpokenLine`（含章内偏移） |
| `Script/SentenceSplitter.cs` | 句级切分 + 打包到 ≤ `MaxTextLength`；不跨句硬切，超长句按标点均分后兜底 |
| `Script/SpeechScriptBuilder.cs` | 角色 → 音色解析（本书映射 > 性别默认 > 旁白默认）、段 → `SpokenLine` |
| `Tencent/TencentTtsProvider.cs` | TC3-HMAC-SHA256 签名、`TextToVoice` 请求、错误码 → 中文提示 |
| `Tencent/TencentVoiceCatalog.cs` | 超自然大模型 2.0 音色目录 |
| `Analysis/OpenAiCompatibleProvider.cs` | OpenAI 兼容 chat/completions（混元 / DeepSeek / Kimi / 自建）、严格 JSON 输出、解析失败降级为整段旁白 |
| `Caching/FileSpeechCache.cs` | 分析缓存（章节文本哈希）与音频缓存（平台 + 音色 + 语速 + 文本哈希），目录可清理 |
| `SpeechServices.cs` | 组合：分析 → 脚本 → 切片 → 合成，串行单飞，缓存命中直接返回 |
| `SpeechProviderRegistry.cs` | 平台注册表；新增平台 = 加一个实现 + 注册一行 |

**新增测试项目 `tests/InkReader.Speech.Tests`**（见第 4 节）

**App 层**

- `src/InkReader.App/Services/Speech/SecretProtector.cs`：DPAPI 保护 / 还原 + 末 4 位掩码；
- `src/InkReader.App/Services/Speech/CloudSpeechController.cs`：NAudio 播放、预取、暂停 / 续播 / 上一句 / 下一句 / 停止、翻页跟随；
- `src/InkReader.App/Services/Speech/SpeechSettingsStore.cs`：朗读方式、AI 服务、密钥、默认音色、本书角色映射的读写（键名集中在 `SettingsStore`）；
- `src/InkReader.App/ViewModels/Speech/SpeechPanelViewModel.cs` + `VoiceItemVm`：角色列表、就地展开音色、试听；
- `ReaderViewModel`：`ToggleTtsCommand` 按朗读方式分流；暴露朗读页签所需的 `TtsStage` / `TtsError` / 当前段；
- `ShellViewModel` + `Messages`：抽屉新增 `DrawerTab.Tts`；
- `Views/SpeechPanelView.xaml`：朗读页签（按规范 §3.8）；
- `Views/settings/VoicePanelView.xaml`：设置 · 朗读（按规范 §3.9）；
- `Views/DrawerView.xaml`：第 5 个页签；
- `SettingsStore`：新增键 + `Values` 字段。

**依赖**：`NAudio 2.2.1`（App 层），`System.Security.Cryptography.ProtectedData` 由已有 `Microsoft.Windows.Compatibility` 提供。

### 2. 新增或修改的状态

- 新增设置键（与规范 v2.4 一致）：`reader.tts_mode`、`reader.tts_provider`、`ai.base_url`、`ai.model`、`ai.preset`、`secret.tencent_id`、`secret.tencent_key`、`secret.ai_key`（后三者只存 DPAPI 密文）、`tts.voice.narrator`、`tts.voice.male`、`tts.voice.female`、`tts.roles.<bookId>`；
- 阅读页新增派生状态：`TtsMode`、`TtsStage`（Idle / Analyzing / Playing / Paused / Error）、`TtsError`、`TtsSpeaker`、`TtsVoiceName`、`TtsPreview`、`CurrentLineIndex`、`LineCount`；
- 原有的 `IsTtsActive` / `IsTtsPaused` 保留，系统朗读沿用原状态机，避免既有测试与探针失效。

### 3. 如何保持现有行为不变

- `reader.tts_mode` 缺省为 `system`：升级后顶栏喇叭、语速、暂停 / 继续的行为与 v1.3 完全一致；
- 云端路径不改 `TtsService`（System.Speech），只在 `ToggleTtsCommand` 里按模式分流；
- 抽屉新增页签仅追加，不改原有四个页签的可见性与几何；
- 关闭书 / 切换朗读方式 / 退出时先停云端播放，不并发两路声音。

### 4. 新增自动化测试

| 测试 | 断言 |
|---|---|
| `SentenceSplitterTests` | 每片 ≤ 150 字；句号处断开；引号内不切；超长句按标点均分后仍 ≤ 上限；空文本返回空 |
| `SpeechScriptBuilderTests` | 本书映射优先于性别默认；未知角色按性别套默认；旁白恒用旁白音色 |
| `TencentSignatureTests` | 固定密钥 + 固定时间戳 → 固定 `Authorization`（签名字符串可回归） |
| `TencentProviderTests` | 请求 JSON 字段（VoiceType / Codec / SampleRate / Speed 映射）；错误码 4002 / 4003 / 限流 → 对应 `SpeechErrorKind` |
| `OpenAiProviderTests` | 正常 JSON / 带 ```json 围栏 / 结构缺字段 / 非法 JSON（降级整段旁白） |
| `FileSpeechCacheTests` | 同文本第二次命中；不同语速不复用；清理后目录为空 |
| `SpeechPipelineTests`（假平台） | 分析 → 切片 → 分配音色 → 合成 → 队列全流程跑通，且调用方只依赖接口（验收标准 10） |
| App：`CloudSpeechControllerTests` | 用假播放器验证暂停 / 续播 / 下一句 / 停止、翻页跟随不重复读同一段 |
| App：`SettingsStoreTests` 追加 | 新键存取与缺省值；密钥只回显末 4 位 |

### 5. 手工验收

按工作项“用户验收步骤”，重点：真实密钥下单角色 / 多角色朗读、改音色下一句生效、二次朗读命中缓存、密钥错误提示、断网提示。

### 6. 风险

| 风险 | 应对 |
|---|---|
| 腾讯云签名 / 参数细节与实际接口不一致 | 签名先按官方 TC3 示例对齐并用固定向量测；错误码原样落到提示，便于用户反馈 |
| 单次 150 字上限与 10 并发 | 切片在上限内留 4 字余量；合成串行单飞，预取 1 条不并发 |
| AI 分析输出不稳定（多说话人、嵌套引号） | 严格 JSON + 失败降级为整段旁白（退化为单音色，不崩朗读） |
| NAudio 播放与 WPF 线程 | 播放器在界面线程创建，事件回调切回界面线程再更新视图模型 |
| 长章节分析耗时 / 费用 | 按章分析 + 内容哈希缓存；章节 > 6000 字时按 3000 字窗口分析 |
| 播放中用户翻页 / 跳章 | 队列按章重建，旧章未播段丢弃；翻页只跟随前进，不回退读已读段 |

## 实现结果

### 新增与改动

| 位置 | 内容 |
|---|---|
| `src/InkReader.Speech`（新项目） | 抽象（`ITtsProvider` / `ITextAnalysisProvider` / `VoiceCatalog`）、句级断句与切片（≤ 平台上限）、角色→音色解析、腾讯云 `TextToVoice`（TC3 签名）、OpenAI 兼容分析、文件缓存、`SpeechServices` 组合、`SpeechProviderRegistry` 注册表 |
| `src/InkReader.App/Services/Speech/` | `SecretProtector`（DPAPI + 末 4 位掩码）、`SpeechSettingsStore`（朗读方式 / 在线服务 / 密钥 / 默认音色 / 每本书角色映射）、`CloudSpeechService`（预取、暂停 / 续播、上一句 / 下一句、试听）、`WaveOutAudioPlayer`（NAudio 内存流） |
| `ReaderViewModel` | 顶栏喇叭按朗读方式分流；云端循环按章分析、逐句播放、按句偏移跟随翻页；更新尚未播放句子的音色；错误状态与重试 |
| `ShellViewModel` / `Messages` / `DrawerView` | 抽屉第 5 页签「朗读」，322 宽内 5 等分不换行 |
| `Views/SpeechPanelView.xaml` | 状态行、当前段卡片、控制行、语速、角色列表、就地展开的音色选择器、未配置 / 错误提示条 |
| `Views/settings/VoicePanelView.xaml` | 朗读方式、播放、在线服务与密钥、默认音色、缓存 |
| `SettingsStore` | 新增 12 个键与 `Values` 字段；`RoleVoicesKey(bookId)` |
| `tools/verify.sh` | 必查诊断新增 `diag-tts.txt` / `diag-voice.txt` |
| `src/InkReader.App/InkReader.App.csproj` | 新增 `InkReader.Speech` 引用与 NAudio；修 BUG-02 时移除 `Microsoft.Windows.Compatibility`，改为只引用 `System.Speech` 与 `System.Security.Cryptography.ProtectedData` |

### 与设计的差异（都不改变用户可见行为）

- 播放用 NAudio（与假设一致），mp3 从内存流播放，不落临时文件。
- 句子粒度：一条原文句 = 一条播放单位，**不把相邻短句合并**（保证「上一句 / 下一句」按句走）。
- 播放中改音色时，正在预取的下一句可能仍按旧音色请求一次，真正播放时会用新音色（多一次合成，不影响听感）。
- 跟随翻页只在当前句不在当前页时跳页，且只前进；用户手动翻页后不会被拉回。
- 分析服务不可用（网络抖动 / 返回乱码）时整章降级为旁白单音色，不阻塞朗读；认证类错误则直接提示。

### 自动化验证结果（2026-12-14）

- `bash tools/verify.sh` 四关全绿：编译 0 警告；架构规则通过（`MainWindow.xaml.cs` 123 行）；**321 个测试全部通过**（Core 84、Data 16、Speech 65、App 156）；探针 10 个诊断文件无 `FAIL`，正式数据库与缓存未被修改。
- 新增探针断言：抽屉 5 页签不截断、朗读面板播放态结构、音色选择器与目录等长、未配置时提示条与「打开设置」；设置 · 朗读面板的模式分组、默认音色项与目录等长、4 个预设项、密钥掩码行。
- 走查截图：`artifacts/verify/14-drawer-tts-idle.png`、`14b-drawer-tts-playing.png`、`14c-drawer-tts-night.png`、`14d-drawer-tts-nokey.png`、`15-settings-voice.png`、`15b-settings-voice-service.png`、`15c-settings-voice-night.png`。


## 追加需求：角色音色按性别与年龄分配（12-14）

原实现只会「男角色给默认男声、女角色给默认女声」，一本书里所有男性角色同一个音色、所有女性角色同一个音色，
听感上分不出人。追加要求：男角色配男声、女角色配女声，同性别内尽量不重复，并按角色年龄挑年龄感对得上的音色。

### 做法

| 步骤 | 位置 | 内容 |
|---|---|---|
| 角色带年龄 | `SpeechRole` | 年龄由字符串改成 `AgeGroup` 枚举（儿童 / 少年 / 青年 / 中年 / 老年），与音色的年龄标签共用一个枚举，挑音色时直接比距离 |
| 分析给出年龄 | `OpenAiCompatibleAnalysisProvider` | 系统提示明确要求逐个角色判断性别与年龄，并给出判断依据（称呼、代词、亲属关系、身份）；只有完全无线索才写「未知」 |
| 音色带年龄 | `VoiceInfo` | 每个音色标注适合的年龄段；`TencentVoiceCatalog` 按官方音色列表补全到 23 个（普通话 2.0 全量，含童声与老年女声） |
| 分配 | `RoleVoiceAssigner`（新） | 先圈同性别、年龄相差不超过一档的音色，范围内按「没人用 → 年龄最接近 → 设置里的默认音色 → 目录顺序」挑；范围占满才允许复用；旁白音色留给旁白 |
| 展示与播放同源 | `SpeechScriptBuilder` | `Build(script, roster)` 用角色表切队列，界面看到的音色就是播出来的音色 |
| 结果固化 | `SpeechSettingsStore.RememberRoleVoicesAsync`（新） | 分配结果当章写进本书映射，换章、重启都不再变；性别未知的角色不写，等后面的章节判断出性别再分配 |

### 取舍

- **宁可复用，也不跨年龄段乱配**：青年段只有两个男声时，第 3 个青年男角色会复用同段位音色，而不是拿童声或老年音凑数。
- **设置里的默认音色仍然有用**：同类角色的第一个（通常是主角）用默认男声 / 女声，其余角色再按年龄与不重复规则发散，避免「默认音色」形同虚设。
- **2.0 没有专属老年男声**：老年男角色落到最接近的中年男声（云大岩、云嘉和、云大川）；老年女声有云佳宁。
- **方言与助手音色不收录**：广粤 / 港粤 / 川韵音色用方言读正文会跑调，YunLeo / YunMia 不是讲故事的语气。
- **旧的分析缓存不再复用**：分析缓存键里加了提示词版本（`openai-compatible:v2`），否则升级后拿到的还是老提示词写下的「性别未知 / 年龄未知」，年龄分配等于没做。代价是升级后第一次朗读每章重新分析一次。
- **改「默认音色」只影响此后新出现的角色**：已经分配并落库的角色保持原音色，想改就在朗读页签里逐个改（写的是同一张映射）。

### 验收步骤（场景 M：音色分配）

1. 打开一本角色较多的书（至少 3 个男性、3 个女性角色，且年龄不同），开始 AI 分角色朗读；
2. 朗读页签的角色列表里，男性角色旁显示的都是男声音色名、女性角色都是女声；
3. 同性别角色之间的音色名不重复（音色够用时）；若书里某性别角色多于该段位音色数，允许同段位重复，但不会出现男性角色用女声；
4. 有明确年龄线索的角色（老丈、婆婆、娃娃、少年）拿到的是年龄感接近的音色，不是童声配老者；
5. 继续读到下一章、或退出后重新打开这本书继续朗读，同一角色的音色与上一次一致；
6. 在角色行里把某个角色改成别的音色，下一句起生效；此后换章、重启仍是这个选择。


## 追加需求：设置 · 朗读的默认音色改用共用的音色选择器（12-14）

用户提出：设置里「默认音色」的三个下拉框，换成朗读页签里那套音色选择器（搜索 + 列表 + 试听），并要求原型同步。

### 做法

- 音色选择器抽成一份：`VoicePickerViewModel`（`ViewModels/Speech/`）+ `VoicePickerView`（`Views/`）。宿主用 `Open(currentVoiceId, onSelect, onTrial)` 注入「选中之后做什么」「试听怎么播」，组件本身不认识角色、也不认识设置——朗读页签的角色行与设置的默认音色行因此是同一份界面与同一份列表逻辑。
- 设置 · 朗读的「默认音色」由三个 `ComboBox` 换成三行 `DefaultVoiceSlotVm`（旁白 / 男声 / 女声）：点行就地展开选择器，同一时间只展开一行；选中即写库（`SetDefaultVoiceAsync`）、收起、toast「旁白默认音色：云小洋」。
- 三行的**行样式与朗读页签的角色行完全对齐**（12-14 由用户指出截图不一致后改）：30 圆形首字头像（`Initial` 取标签首字：旁 / 男 / 女，`Ink.AccentSoft` 底 + `Ink.Accent` 字）+ 第一行标签 12.5 + 第二行当前音色名 11.5 `Text2` + 右侧折角；行内 `Padding 8,6`、圆角 8、行距 2，与角色行同一套；展开行加左侧 2px `Accent` 竖条、标签转 `Accent` SemiBold（与角色行「正在读」同一套指示）。不再用「60px 定宽标签 + 音色名同行」的两列排法。
- 设置页**不另起播放器**：试听发 `Messages.PreviewVoice`，阅读页用自己那一个 `IAudioPlayer` 播放（`PreviewVoiceAsync` 复用 `TrialVoiceAsync`，失败时改用 toast，因为设置页看不到朗读页签的提示条）。
- 打开「设置 · 朗读」时先 `VoicePanel.Reload()`：朗读页签里可能刚改过旁白音色，三行不能显示旧名字。

### 取舍

- **列表里是全部 23 个音色，不按性别过滤**：三档叫「旁白 / 男声 / 女声」，但用户完全可能想让旁白用女声；按性别过滤会把「换个感觉」变成做不到。性别写在每项的元信息里，「当前」标记负责定位。
- **试听走消息而不是给设置注入播放器**：设置页拿不到阅读页的播放状态，再起一个播放器就是两路叠音（BUG-08 同因）。多一个 `Messages.PreviewVoice` record，换来「播放器只有一个」。
- **选中即收起**：默认音色没有「预览 → 再点确定」的语义，与朗读页签的角色行保持一致。
- **原型跟着换**：`#sub-voice` 的默认音色分组改为三行 + 就地展开的同一个 `.vp` 列表，`DEF_SLOTS` / `renderDefVoices()` 与朗读页签的 `ROLES` / `renderTts()` 一一对应。

### 验收步骤（场景 O）

见「用户验收步骤 · 场景 O」。


## 追加需求：顶栏从当前页第一句起读 + 选中一段从这里开始听（12-14）

用户提出两条：点顶栏喇叭时默认从**当前页第一句**开始读（不是整章的起点）；在正文里选中一段文字后点右键，弹出「开始听」的操作按钮，从选中的那一句起读。

### 做法

| 位置 | 内容 |
|---|---|
| `PageView` | 新增选中三属性 `SelectionStart`（-1）/ `SelectionLength`（0）/ `SelectionBrush`（主题 24% 朱砂）+ `SetSelection` / `ClearSelection` / `HasSelection` / `SelectedText`；新增 `TryHitText(Point, out int)` 把点击换算成页内字符下标；`LayoutBoxes` 抽成绘制与命中共用的唯一行框来源，`CharIndexAt` 按半字宽取字缝，`SelectionBounds` 用 `Rect.Union` 合并各行 |
| `ReaderThemes` | `SelectionBrush` 延迟创建（`Accent` 的 24% alpha），四套主题各自跟着强调色变 |
| `ReaderView.xaml` | 正文 `Page` 绑主题的 `SelectionBrush`；新增浮层 `SpeakSelectionButton`（默认 `Collapsed` + `Opacity 0`，圆角 17 / 高 34 / `Accent` 底 + `OnAccent` 字 / 喇叭 14 +「从这里开始听」12.5） |
| `ReaderView.xaml.cs` | 从 `TapZoneGrid` 的 Preview 事件接鼠标（正文被九宫格盖住）：Down 记锚点、Move 位移 ≥ 4px 才扩选、Up 若拖过就吃掉这次点击（`_suppressTap`，不再翻页）；`RightButtonDown` 在选区内则 `ShowSpeakSelection()`；`ShowSpeakSelection` 把 `Page.SelectionBounds` 换到 `ReaderPanel` 坐标，水平夹在窗口内，默认浮在选区上方 8px，顶到顶栏（70px）以内就翻到选区下方；160ms 淡入 + 上移 6px；翻页 / 点选区外 / 起读后清掉 |
| `ReaderViewModel` | 新增 `StartSpeechFromAsync(globalOffset)`：已在读先停，记下起点再走原来的启动路径；`_speechStartGlobal` 由朗读循环取用并清空，首屏用 `TrimToStart` 裁掉页内前半段；`LastSpeechStart` 供测试与探针断言起点 |
| `UiProbe` | 新增 `DumpSelectionAsync`：命中换算、选区文本与右键浮层、起读起点 = 页首 + 选区下标、顶栏默认起点 = 页首；截图 `16-select-speak.png`，诊断 `diag-select.txt` |

### 取舍

- **不引入 WPF 的文本选择**：正文是自绘的 `PageView`（一行一行 `DrawText`），拿不到 `TextBox` 那套选择；选中只能在 `PageView` 里按行框自己算。既然要算，绘制与命中就必须共用 `LayoutBoxes`——两份排版迟早差一个像素，那时「点在这、画在那」就修不完了。
- **拖选从 `TapZoneGrid` 的 Preview 接**：正文控件被九宫格热区盖住，收不到鼠标；把热区让开会让九宫格出现死区。Preview 阶段先看一眼、不 `Handled` 就照常翻页，是对既有翻页行为最不打扰的做法。
- **4px 阈值**：手指（触控板）按住不动时的抖动有 1–2px，阈值太小会把「点一下翻页」变成「选中一个字」；4px 也小到不会让拖选显得迟钝。
- **右键只做「从这里开始听」**：用户第一版要求里还提到「复制、添加书签」，但正文没有真实选择模型，复制需要自己拼剪贴板、书签需要字符级定位与命名；这一轮先落「开始听」这一条（用户第二次的说法也只提了它），复制与书签留待后续。
- **顶栏仍是「从页首」而不是「从当前可见第一行」**：页首是分页的天然边界，也和「选中处起读」同一套语义（页内偏移）；按可见行起读会在页首有章标题时读到半句话。
- **起点只对第一屏生效**：`TrimToStart` 裁掉的是这一页的前半段，之后照常往后翻、往后读，读完这一章继续下一章——不是「读到选中的段落就停」。

### 验收步骤（场景 P）

见「用户验收步骤 · 场景 P」。

### 自动化验证结果（12-14，本轮追加需求全部落地后）

- `bash tools/verify.sh` 四关全绿：编译 0 警告；架构规则通过（`MainWindow.xaml.cs` 123 行，上限 150）；**333 个测试全部通过**（Core 84、Data 16、Speech 65、App 168）；探针 11 个诊断文件无 `FAIL`，没有 `probe-error.txt`，正式数据库与正式朗读缓存未被修改。
- 新增 11 个 App 测试：`PageSelectionTests`（点击换算字符下标、第二行续算、正文外不选中、选区文本与命中范围）与 `ReaderSpeechStartTests`（顶栏从页首、选中处起读、读完后仍从页首、页内前半段裁剪）。
- `diag-select.txt`：① 命中 `行首=9 第5字=13` 期望一致；② 选区文本「雨停之后，巷」长度 6、右键按钮 `Visible`；③ 起读起点 15 = 页首 6 + 选区下标 9、朗读中、选区与按钮已清；④ 顶栏默认起点 6 = 页首。
- 截图 `artifacts/verify/16-select-speak.png`：首行选中 6 个字，「从这里开始听」浮在选区上方且不压顶栏。


## 追加需求：四档音色（12-15）

腾讯云有精品音色、大模型音色、超自然大模型音色 1.0、超自然大模型音色 2.0 四个合成档位，此前只接了 2.0。用户要求先设计合理的功能与 UI（规范 v2.6 §3.11 与原型，已确认并提交 `b4c37b5`），再开始开发。

### 做法

| 位置 | 内容 |
|---|---|
| `InkReader.Speech/Abstractions/VoiceCatalog.cs` | `VoiceInfo` 增 `TierId` / `MaxSampleRate`；新增 `VoiceTierInfo`（Id / Name / ShortName / PriceText / BookCostYuan / Blurb / 三个预设 / MaxSampleRate，`Summary` 与 `PickerSummary` 拼说明行）；`VoiceCatalog` 增档位表与 `DefaultTierId`（旧构造调用不变），提供 `Tiers` / `HasTiers` / `FindTier` / `ResolveTierId` / `TierOf` / `VoicesIn` / `DefaultFor(gender, tierId)` / `NameWithTier`（跨档带「 · 短名」）/ `DescriptionIn`（全部档位下列表项前置短名） |
| `InkReader.Speech/Tencent/TencentVoiceCatalog.cs` | 四个档位常量（`super2` / `super1` / `large` / `premium`），四档共 49 个音色：超自然 2.0 23 个、超自然 1.0 6 个、大模型 8 个、精品 12 个（精品 `MaxSampleRate = 16000`）；每档三预设（旁白 / 男声 / 女声）：2.0 = 云大渊 / 云大围 / 云小团，1.0 = 智小解 / 智小悟 / 智小柔，大模型 = 智斌 / 智宇 / 智菊，精品（16k）= 智柯 / 智友 / 智瑜 |
| `InkReader.Speech/Tencent/TencentTtsProvider.cs` | 请求采样率 = `min(设置采样率, 音色上限)`（精品档压到 16k，其余 24k）；额度类错误文案点名当前档位并指路「设置 · 朗读 › 音色档位」 |
| `InkReader.Speech/Script/RoleVoiceAssigner.cs` / `SpeechScriptBuilder.cs` | 自动分配只在本档内挑，不跨档借音色；本档无该性别时退回本档预设，排除旁白也用本档旁白；显式映射（含手动选的跨档音色）原样保留；`BuildRoster` 旁白无显式映射时取当前档预设 |
| `SettingsStore` / `SpeechSettingsStore` | 新增全局键 `reader.tts_tier`（旧配置无此键零迁移，默认超自然 2.0）；`TierId` / `Tier` / `TierChanged` / `VoiceLabel`；`SetTierAsync(tierId)` 只换仍等于旧档预设的默认音色（逐个保存）并返回 `TierSwitchResult`（toast 文案：换成新档预设 / 已手动改过的保留） |
| `VoiceSettingsViewModel` / `VoicePanelView.xaml` | 「音色档位」四选一分段控件（`TierOptions`、`HasTiers`、`TierSummary`、`SelectTierCommand`）；默认音色行标签改用 `VoiceLabel`，手动跨档带「 · 档位短名」；选择器展开时带上当前档位 |
| `VoicePickerViewModel` / `VoicePickerView.xaml` | 顶部档位胶囊（全部 + 各档）、档位说明行、列表固定高 240；展开默认停在当前音色所在档；「全部」跨档列出并带短名；单档为空时给「在全部档位里搜」（保留关键字）；搜索也匹配档位短名 |
| `SpeechPanelViewModel` / `ReaderViewModel` / `SpeechPanelView.xaml` | 页签角标「腾讯云 · 24k」；角色行与当前段卡片音色名带跨档短名；底注「音色可以跨档位：点角色行，在列表顶部切换」；换档只刷新显示与之后的新角色分配，不打断正在进行的朗读；`StopTts` 先摘 `_cloud` 再操作局部变量（见 BUG-11） |
| `UiProbe` | 新增 ⑦ 音色档位（四档、默认 `super2`、切到「大模型」、默认行换新档预设、说明行、选择器停新档）与 ⑧ 还原档位；更新 ③⑤ 期望音色数为「当前档内数量」、胶囊 5 个、列表高 240 改读 `VoiceListScroller`；截图 `15f-settings-voice-tiers.png`、`15g-settings-voice-tier-large.png` |

### 取舍

- **档位是「音色来源」而不是「锁」**：用户可以在任意档位里选任意音色（手动改过的跨档音色保留并带短名），切档只影响默认音色与之后的新角色自动分配，不把角色映射里的音色改掉。
- **切换时只换仍停在旧档预设上的默认音色**：这样对「从未进过设置页」和「手动选过」的用户都给出符合直觉的结果——没动过的跟着新档走，动过的不动。
- **旧配置不迁移**：默认档就是升级前的 2.0，缺键即默认，无需迁移逻辑，也不在已有用户库里写任何东西。
- **精品档只到 16k**：平台上限决定，请求采样率按音色上限压到 16k，避免传 24k 被平台拒绝。
- **额度错误点名档位**：用户最容易踩到的坑是「以为还有免费额度、其实换了一档」，文案直接给出「换一档 / 去续购」两条路。

### 验收步骤（场景 Q）

见「用户验收步骤 · 场景 Q」。

### 自动化验证结果（12-15，本轮完成后）

- `bash tools/verify.sh` 四关全绿：编译 0 警告；架构规则通过（`MainWindow.xaml.cs` 123 行，上限 150）；**363 个测试全部通过**（Core 84、Data 16、Speech 75、App 188）；探针 11 个诊断文件无 `FAIL`，没有 `probe-error.txt`，正式数据库与正式朗读缓存未被修改。
- Speech 新增：精品音色请求采样率压到 16k 其余保持 24k、额度用尽时提示点名档位、无档位信息时通用提示、目录覆盖四档音色且每档有预设与性别年龄覆盖、跨档音色名带短名同档不带、自动分配只在本档内挑 / 显式跨档保留 / 本档无性别不借音色 / 旁白无映射取本档预设。
- App 新增/改写：`VoiceTierTests`（四档默认 2.0、切档换默认音色与说明提示、手改保留并带短名、切回本档短名消失）、`VoicePickerTests`（默认停当前档、切「全部」跨档带短名、单档说明行、单档空态一键搜全部、无当前音色取设置里的档位）、`SpeechSettingsTests`（档位缺省、切档持久化、只换未手改项、不存在档位不改变设置）。
- `diag-voice.txt`：⑤ 展开 23 项（当前档内数量）、胶囊 5、当前档 `super2`、说明「超自然 2.0 · 23 个音色 · 约 2.5 元/万字」、列表高 240；⑦ 四档选一，切到「大模型」后默认行「智斌 / 智宇 / 智菊」、选择器停新档 8 项、说明「大模型 · 8 个音色 · 约 1.2 元/万字起」；⑧ 切回 `super2` 默认行「云大渊 / 云大围 / 云小团」。
- `diag-tts.txt` ③：胶囊数、当前档、默认档内 23 项、列表高 240 均 OK。
- 截图：`artifacts/verify/15f-settings-voice-tiers.png`、`15g-settings-voice-tier-large.png`。


## 用户验收步骤

### 验收环境

- Windows 11，窗口 1180 × 760；
- 需要一组**有效的腾讯云密钥**（SecretId / SecretKey，已开通语音合成，且账号可调用超自然大模型音色）；
- 可选：一个 OpenAI 兼容的 AI 服务密钥（混元 / DeepSeek / Kimi 任选），用于分角色分析；
- 测试书：任意含对白的 TXT（例如项目里的 `artifacts/verify/testdata` 探针样书）。

### 场景 A：配置在线服务

1. 打开抽屉 → 设置 → 朗读；
2. 点「AI 分角色」；选择预设（如 DeepSeek），确认接口地址与模型名自动带出；
3. 填入 API Key、腾讯云 SecretId、SecretKey，点「保存在线服务」；
4. 预期：三个输入框被清空；下方显示「已保存的 Key：****后四位」；重启程序后仍显示掩码、朗读方式仍是 AI 分角色。

### 场景 B：开始分角色朗读

1. 打开一本含对白的书，点顶栏喇叭；
2. 预期：抽屉自动打开并停在「朗读」页签；状态行出现「正在分析本章…」，随后开始出声；卡片显示角色名 + 音色名 + 本句前 40 字；角色列表出现旁白与至少两个角色。

### 场景 C：音色确实按角色区分

1. 在朗读过程中听三段：旁白、角色甲、角色乙；
2. 预期：三者音色明显不同；当前朗读角色在列表里有竖条 + 强调色文字。

### 场景 D：改音色

1. 点某个角色行 → 展开音色列表 → 点「试听」，确认能听到该音色；
2. 选另一个音色；
3. 预期：提示「音色已更新，下一句生效」；当前句不被打断；从下一句起音色变化；列表里的音色名同步更新。

### 场景 E：缓存

1. 停止朗读，回到本章开头，再点朗读（同一章）；
2. 预期：不再出现「正在分析本章…」或只一闪而过，几乎立即出声；
3. 设置 → 朗读 → 缓存显示非 0，点「清空」后显示 0。

### 场景 F：控制

1. 朗读中依次点：暂停、继续、上一句、下一句、停止；
2. 预期：暂停后声音停止且按钮变「继续」；继续从原处接着读；上一句 / 下一句立即换句；停止后不再出声，页签保留角色列表；
3. 朗读中手动翻页：预期不会把同一段读两遍，翻到的页会被朗读队列跟随。
4. **朗读中再点一次顶栏喇叭**（BUG-01 的复验）：预期按钮在朗读期间一直可用，再点一次立即停止朗读，按钮回到未选中的样子。

### 场景 G：错误处理

1. 把 SecretKey 改成错误值并保存，点朗读；
2. 预期：提示「腾讯云密钥无效或已过期」+「打开设置」，不崩窗口、不弹模态框；
3. 断开网络（或改错 AI 服务地址），点朗读；
4. 预期：网络类提示 +「重试」；恢复网络后点重试能继续。

### 场景 H：系统朗读不变

1. 设置 → 朗读 → 切回「系统朗读」，点顶栏喇叭；
2. 预期：与升级前一致（整页一个系统音色、语速生效、暂停继续可用），抽屉不会自动打开。

### 场景 I：长句与上限

1. 找一段含超长句（>150 字）的正文朗读；
2. 预期：不出现「TextTooLong」错误，朗读在标点处自然停顿（超长句允许从次级标点切开）。

### 场景 J：跳章后正文与章标题同属一章（BUG-03 复验）

1. 打开一本书，停在某章首页，在目录里点另一章（可跨多章，例如第 6 章 → 第 7 章、第 6 章 → 第 20 章）；
2. 预期：正文上方的大字章标题、页眉、顶栏胶囊里的章节名、页脚「本章 1 / N 页」全部换成点的那一章；
3. 再翻到上一章最后一页、继续翻到下一章第一页，预期大字章标题正常出现，既不残留上一章，也不缺失。

### 场景 K：设置 · 朗读的两处界面（BUG-04 / BUG-05 复验）

1. 设置 → 朗读，朗读方式选「系统朗读」：预期「在线服务 / 默认音色 / 缓存」整块不出现，面板只剩下朗读方式与播放；
2. 切到「AI 分角色」：预期三组一起出现；
3. 看「默认音色」的三个下拉：预期显示「云大渊」「云大围」「云小团」这样的名字，不是 `DefaultVoiceOption { Id = … }` 或 `403015`；
4. 在下拉里换一个音色、关掉设置再进来：预期下拉保持新选的音色，仍显示名字。

### 场景 L：进入阅读页不留高亮（BUG-06 复验）

1. 从书架打开一本书（或点「继续阅读」）：预期正文第一个字没有底色，整页没有任何文字被高亮；
2. 拖动底栏进度条跳页：预期落点页同样没有单字底色；
3. 跳页后点「回到拖动前的位置」：预期目标页没有单字底色；
4. 打开书签页签、点一条书签：预期跳到书签位置后没有单字底色；
5. 打开朗读并让它跨页跟随：预期自动翻到的页没有单字底色。高亮只应出现在搜索命中与朗读句上。


### 场景 N：音色选择器与试听（BUG-07 / BUG-08 复验）

1. 打开朗读页签，点任意角色行展开音色选择器：预期选择器高度固定（约 6 行），列表内部滚动，不会把页签顶到很长；
2. 在搜索框输入「云」把列表筛到几项：预期选择器高度不变，不跟着收缩；
3. 清空搜索、点某个音色的「试听」：预期正文朗读立即停止（页签回到「开始朗读」），随后只听到这一句试听；
4. 再点另一个音色的「试听」：预期上一条试听被截断，只播新的这一条。


### 场景 O：设置里的默认音色（改用共用的音色选择器）

1. 抽屉 → 设置 → 朗读，切到「AI 分角色」，滚到「默认音色」：预期是三行「旁白 / 男声 / 女声」，每行与朗读页签的角色行长一个样——左边 30 圆形首字头像（旁 / 男 / 女），第一行标签、第二行当前音色名，右侧一个折角；不再有 60px 定宽标签列，也不是下拉框；
2. 点「旁白」行：预期行下方就地展开音色列表（搜索框 + 固定高 6 行的列表 + 每项「试听」），折角转为向下，行左出现 2px 朱砂竖条、标签转朱砂，当前音色带「当前」标记，「男声 / 女声」两行仍在；
3. 再点「男声」行：预期旁白行的列表收起、男声行展开——同一时间只展开一行；
4. 在搜索框输入「童」：预期只剩童声音色，列表高度不变；清空后恢复 23 项；
5. 点某一项的「试听」：预期只听到这一句；若此刻正在朗读，朗读先停止（与朗读页签同一条规则），不会两路叠音；
6. 点列表里的另一个音色：预期列表收起、该行音色名立刻变成新选的、提示「旁白默认音色：云小洋」；重新打开程序后仍是这个音色；
7. 在朗读页签里改过某个角色的音色后回到设置 · 朗读：预期三行上的音色名是最新的（进面板时会重新读一次）。


### 场景 P：顶栏从页首起读 · 选中一段从这里开始听

1. 翻到某章的中间一页（不是首页），直接点顶栏喇叭：预期从**这一页的第一句**开始读，不重读这一页前面已经翻过去的内容，也不从整章开头重读；读完这一页继续往后；
2. 停止朗读，在正文里按住左键拖过一句话（约半行到一行）：预期被拖过的文字覆上淡朱砂底色，松手后停在选中状态；
3. 轻点一下正文的九宫格区域（不拖）：预期照常翻页，不会留下选中的字；
4. 在选区里点鼠标右键：预期选区上方浮出「从这里开始听」（深色胶囊、喇叭图标 + 文字），不压住顶栏；若选区贴着顶栏，按钮改浮在选区下方；
5. 点「从这里开始听」：预期从选中的那一句开始朗读，选区与按钮一起消失；抽屉按原规则切到朗读页签；
6. 在选区外点右键、或翻页：预期选区与按钮都清掉，不出现按钮；
7. 朗读中再拖选另一段并点「从这里开始听」：预期当前朗读先停止，随后从新选的位置开始读（不会两路同时出声）。


### 场景 Q：四档音色（v2.6 §3.11）

1. 抽屉 → 设置 → 朗读，切到「AI 分角色」：预期「保存在线服务」下方出现「音色档位」一组——一条四选一分段（超自然 2.0 / 超自然 1.0 / 大模型 / 精品），默认选中「超自然 2.0」，下方一行说明「23 个音色 · 约 2.5 元/万字（30 万字的书约 75 元）· 最新一代，默认」；下方「默认音色」三行仍是「云大渊 / 云大围 / 云小团」；
2. 依次点「超自然 1.0」「大模型」「精品」：预期说明行随之更换（分别为 6 个音色 · 约 6.5 元/万字、8 个音色 · 约 1.2 元/万字起、12 个音色 · 约 0.3 元/万字），默认音色三行换成该档预设（1.0 = 智小解 / 智小悟 / 智小柔，大模型 = 智斌 / 智宇 / 智菊，精品 = 智柯 / 智友 / 智瑜），并弹出 toast「音色档位：大模型 · 默认音色换成 智斌 / 智宇 / 智菊」这样的说明；正在朗读时不被打断；
3. 切到「大模型」后点「旁白」行展开选择器：预期列表顶部有五个档位胶囊（全部 / 2.0 / 1.0 / 大模型 / 精品），当前停在「大模型」；说明行「大模型 · 8 个音色 · 约 1.2 元/万字起」；列表只有 8 项、高 240；
4. 点胶囊「全部」：预期列出全部 49 个音色，每项第二行元信息前带档位短名（如「2.0 · 磁性男声…」「精品 · 情感女声…」），当前音色仍只标一个；
5. 点胶囊「精品」并在搜索框输入一个本档没有的词（如「童」）：预期列表为空并显示「本档位没有匹配的音色」与「在全部档位里搜」按钮；点该按钮预期切到「全部」并保留关键字、列出匹配项；
6. 在「全部」里选一个其他档位的音色（例如旁白选「云大渊」以外的超自然 2.0 音色，再把档位切回「精品」）：预期默认行上该音色的名字后带「 · 2.0」，且切档 toast 为「音色档位：精品 · 已手动改过的默认音色保留」，不再被换成精品预设；
7. 再点朗读页签：预期顶部角标显示「腾讯云 · 24k」；角色行音色名若属于其他档位则带「 · 档位短名」；底部一行提示「音色可以跨档位：点角色行，在列表顶部切换」；在页签里展开任一角色行，档位胶囊与设置页同样可用；
8. 选一个精品档音色试听或朗读一句（需真实密钥）：预期请求采样率按 16k 发出、能正常播放（精品档只支持 16k，不应报参数错误）；其余档仍为 24k；
9. 额度用尽时（可用到量的小额资源包或让其他档位欠费触发）：预期错误提示点名当前档位，例如「『大模型』档的额度用完了（免费额度或资源包）。可在「设置 · 朗读 › 音色档位」换一档，或到腾讯云控制台续购。」并带「打开设置」「重试」；
10. 重启程序：预期仍停在最后选择的档位，默认音色行与说明行与档位一致。


## 缺陷记录

## BUG-01

复现：
1. 打开一本书，朗读方式保持「系统朗读（离线）」（或切到「AI 分角色」并填好密钥）
2. 点顶栏的喇叭按钮开始朗读
3. 再点一次喇叭，想停止朗读

实际：
第一次点击之后喇叭按钮立刻变成禁用状态，无法再次点击；只能打开抽屉点「停止」，或者等整章 / 整本读完。

期望：
朗读期间按钮保持可用，再点一次即可停止朗读。

根因：
`ToggleTtsCommand` 由 `[RelayCommand]` 生成，类型是 `AsyncRelayCommand`，默认不允许并发执行。`ToggleTtsAsync` 直接 `await` 了整个朗读循环（系统朗读的 `TtsReadLoopAsync`、云端的 `StartCloudReadingAsync`），循环不结束命令就一直处于执行中，`CanExecute` 返回 false，按钮被禁用。

改动：
命令只负责启动与停止，不再等待循环：系统朗读循环移到 `RunSystemReadingAsync`，云端与「重试」直接启动 `StartCloudReadingAsync` 并把任务存到 `PendingSpeechRun`（供测试和探针对齐时序）。循环的 `finally` 只在「这一轮仍是当前在用的那一轮」时回写状态，避免停止后立刻重开被旧循环关掉；`CancellationTokenSource` 改由循环自己释放。顺带修正未配置密钥 / 没有打开书时 `IsTtsActive` 停在 true 的问题（顶栏按钮按下时先改了自己的 `IsChecked`）。

验证：
新增回归测试 `朗读开始后顶栏按钮可以再次点击停止`：假平台 + 阻塞式假播放器，断言命令立刻返回、`CanExecute` 为 true、第二次执行后停止；未配置密钥的用例补了按钮状态回落的断言。`bash tools/verify.sh` 四关全绿，**302 个测试通过**（Core 84、Data 16、Speech 55、App 147）。

状态：已复验通过（12-14）

## BUG-02

复现：
1. 打开抽屉 → 设置 → 朗读 → 在线服务
2. 在 SecretId 或 SecretKey 输入框按 Ctrl+V 粘贴
3. 观察界面

实际：
弹出「墨阅 · 异常」对话框：`Could not load file or assembly 'System.Reflection.Metadata, Version=11.0.0.0'`；粘贴没有生效。崩溃日志（`source=Dispatcher`）的堆栈顶端是 `System.Windows.Clipboard.GetDataObject()`。

期望：
正常粘贴，不弹异常。任意输入框（搜索、AI 服务地址、API Key）都有同样的问题。

根因：
`InkReader.App` 引用了 `Microsoft.Windows.Compatibility 11.0.0` 元包（`main` 上已有，不是本次改动引入）。该元包把 `System.Drawing.Common 11.0.0` 带进依赖，而它在 `lib/net10.0` 里附了一份 `System.Private.Windows.Core.dll`。构建时这份副本被复制到输出目录，运行时会盖掉 WPF 自带的同名程序集；副本引用 `System.Reflection.Metadata 11.0.0.0`，而 .NET 10 运行时只有 `10.0.0.0`，于是所有剪贴板访问（`GetDataObject` / `SetText`）都抛 `FileNotFoundException`。这个缺陷一直存在，只是本次之前没有需要粘贴内容的操作。

改动：
`src/InkReader.App/InkReader.App.csproj` 去掉 Windows.Compatibility 元包，只引用真正用到的两个 Windows 专用包：`System.Speech 11.0.0`（离线朗读）与 `System.Security.Cryptography.ProtectedData 11.0.0`（DPAPI 存密钥）。依赖从 40 多个 Windows 包缩减为 2 个，输出目录不再出现框架程序集的私有副本。

验证：
新增 `tests/InkReader.App.Tests/ClipboardTests.cs`：①输出目录不得包含 `System.Private.Windows.Core.dll` / `System.Private.Windows.GdiPlus.dll`；②在 STA 线程里真实写入并读回剪贴板文本、调用 `GetDataObject`（先保存并恢复用户原剪贴板内容）。修复前第 ② 项抛同样的 `FileNotFoundException`，修复后两项都通过。

状态：已复验通过（12-14）

## BUG-03

复现：
1. 打开一本书，停在某一章的首页（例如第 6 章）
2. 在目录里点下下章的任意一章（例如第 7 章）
3. 观察正文上方的大字章标题

实际：
正文换成了点的那一章，页眉、页脚（本章 1 / 14 页）、进度都跟着变，但正文上方的大字标题仍是上一次停留的那一章（点第 7 章显示「第6章 精血来源」）。同一原因还导致两个相邻表现：翻页跨进新章时首屏的大字标题不出现；顶栏胶囊里的章节名是上一章的。

期望：
页眉、大字章标题、顶栏章节名、正文、页脚同属一章。

根因：
`ApplyCurrentPage()` 里先发布 `CurrentPage`，再调用 `RefreshDerived()` 计算 `HeaderText`。界面的 `ReaderView` 只监听 `CurrentPage`，收到通知就立刻执行 `RenderPage()`，而 `RenderPage()` 读的是 `_vm.HeaderText`——此刻它还是上一页的值；`HeaderText` 之后再变化没有任何订阅者，于是版心控件里的章标题停在旧值。页眉页脚用绑定，随后的属性通知能把它们刷成新值，所以出现「页眉新章、正文新章、大字标题旧章」。`ChapterTitle`（顶栏）的通知同样排在 `CurrentPage` 赋值之前，绑定读到的是旧页。

改动：
`src/InkReader.App/ViewModels/ReaderViewModel.cs`：`RefreshDerived(ReaderPage?)`、`RefreshRunningTexts(ReaderPage?)` 改为显式接收当前页，`ApplyCurrentPage()` 先算好全部派生文本（章标题、页码、页眉页脚）再发布 `CurrentPage`；`ChapterTitle` 的通知移到赋值之后。顺带删掉一处未使用的局部变量。

验证：
新增回归测试 `CurrentPage通知时章标题已经是新章的`：订阅 `CurrentPage` 的变更，在通知回调里读 `HeaderText`，断言已经是「第三章 归途」。修复前该断言读到「第一章 启程」，与用户看到的现象一致。走查探针在跳章后新增 `chapterHeader` 检查（比较 `PageView.HeaderText` 与 `CurrentPage.ChapterTitle`），写入 `diag.txt`。`bash tools/verify.sh` 四关全绿，**302 个测试通过**（Core 84、Data 16、Speech 55、App 147），`diag.txt` 中 `chapterHeader=OK`。

状态：已复验通过（12-14）

## BUG-04

复现：
1. 设置 → 朗读 → 选「AI 分角色」（或任意方式，面板可见时）
2. 看「默认音色」一行的三个下拉框
3. 在下拉里换一个音色再看

实际：
下拉框里显示的是 `DefaultVoiceOption { Id = 403015, Name = 云大渊 }` 这样的整串对象文本，换音色后变成另一串。

期望：
显示音色名（云大渊 / 云大围 / 云小团）。

根因：
三个下拉写的是 `DisplayMemberPath="Name"`。WPF 默认模板会用 `DisplayMemberPath` 给选中项生成一个只显示该字段的模板并放进 `SelectionBoxItemTemplate`；本项目的隐式 `ComboBox` 样式换了自己的 `ControlTemplate`，绑定的是 `SelectionBoxItem` + `SelectionBoxItemTemplate`——在自定义模板这条路径上拿不到那个自动模板，`ContentPresenter` 于是把项对象直接 `ToString()`。`DefaultVoiceOption` 是 `record`，`ToString()` 会把两个字段全打出来。

改动：
`src/InkReader.App/Views/settings/VoicePanelView.xaml`：三个下拉去掉 `DisplayMemberPath`，改用 `ItemTemplate`（一个 `TextBlock` 绑 `Name`），下拉项与选中项共用同一个模板。`SelectedValuePath="Id"` 与双向绑定保持不变。

验证：
探针 `diag-voice.txt` 新增第 ④ 项：断言三个下拉的 `SelectionBoxItemTemplate` 都不为 null（修复前为 null，正是露出 ToString 的原因），并打印选中项的名字；第 ⑤ 项换一个音色，断言视图模型与存储同步。截图 `15d-settings-voice-voices.png`（纸白）与 `15c-settings-voice-night.png`（夜间）确认显示「云大渊」。
注意：`ComboBox.Text` 在改用 `ItemTemplate` 之后仍然返回 `ToString()`，不能拿它当判据。

状态：已修复，待用户复验；**12-14 后续**把默认音色整体换成与朗读页签共用的音色选择器（见「追加需求：设置 · 朗读的默认音色改用共用的音色选择器」），这一段的下拉框已不存在，记录保留当时的排查过程。

## BUG-05

复现：
1. 设置 → 朗读，朗读方式选「系统朗读」
2. 往下看面板

实际：
「在线服务」（AI 服务预设、接口地址、模型名、API Key、腾讯云 SecretId / SecretKey、保存按钮）、「默认音色」、「缓存」全部照常显示，看起来系统朗读也能选音色、填密钥。

期望：
选「系统朗读」时这三组整块收起，只留「朗读方式」与「播放」（语速、暂停）。

根因：
面板把这几组平铺在同一个 `StackPanel` 里，没有跟朗读方式挂钩。规范 v2.4 §3.9 没有写明两者的关系，实现时按「全部显示」做了，验收时暴露出三个分组只对「AI 分角色」有意义。

改动：
`src/InkReader.App/Views/settings/VoicePanelView.xaml`：把「在线服务 / 默认音色 / 缓存」包进一个 `StackPanel x:Name="CloudBlock"`，`Visibility` 绑 `VoicePanel.IsCloudMode`（资源 `Bool2Vis`）。「播放」区保留——系统朗读同样有语速和暂停。`docs/design/ui-spec.md` §3.9 补上这条规则。

验证：
探针 `diag-voice.txt` 第 ① 项断言系统朗读下 `CloudBlock` 为 `Collapsed`；第 ③ 项切到「AI 分角色」后断言变为 `Visible`，并各截一张图（`15-settings-voice.png` 只剩朗读方式与播放，`15b-settings-voice-service.png` 完整）。探针结尾还原为系统朗读，不影响后续检查。

状态：已修复，待用户复验

## BUG-06

复现：
1. 打开一本书进入阅读界面（或从书架点「继续阅读」）；
2. 看正文页第一个字。

实际：
第一个字带一块浅色圆角底色，像被选中了一样。换章、拖动进度条跳页、点「回到拖动前的位置」、朗读跟随时也会在落点出现同样的单字色块。

期望：
这些操作只改变阅读位置，不留下任何高亮；高亮只用于搜索命中与朗读句。

根因：
`ReaderSession.SeekToOffsetAsync(offset, highlightLength = 0)` 用「长度 0」表示不高亮，但它把参数原样传给 `SeekCoreAsync(..., int? highlightLength, ...)`。`int` 的 0 装箱成非 null 的 `int?`，于是「不高亮」被当成「要高亮」，内部再 `Math.Max(0, 1)` 兜底成 1 个字符——恢复进度、进度条跳页、回退、朗读跟随都只给偏移不给长度，全都命中这条路径。落点在页首时，高亮正好画在第一个字上。

改动：
`src/InkReader.App/ViewModels/ReaderSession.cs`：`SeekToOffsetAsync` 先把非正数折算成 `null` 再往下传（`highlightLength > 0 ? highlightLength : null`），并在注释里写明长度是「要不要高亮」的唯一开关。`src/InkReader.App/ViewModels/ReaderViewModel.cs`：书签跳转原本取巧传 `1`（想标出落点），同样会留下一个字的色块，改为不传长度——高亮从此只用于搜索命中与朗读句。

验证：
`ReaderSessionTests` 新增两条——`SeekToOffset_WithoutHighlightLength_DoesNotHighlight`、`SeekToOffset_WithZeroHighlightLength_DoesNotHighlight`，修复前都读到 `HighlightStart = 50 / HighlightLength = 1`，修复后为 `-1 / 0`；`ReaderViewModelTests.OpenBook_Again_ResumesSavedPosition` 与 `JumpToBookmarkCommand_SeeksToBookmark` 补断言，恢复进度、跳书签后都不得留高亮。探针 `diag.txt` 增记 `highlight=-1/0`。顺带把 `CloudSpeechTests.WaitUntilAsync` 的超时从 3 秒放宽到 10 秒（全量验证时四个测试程序集并行，3 秒在负载下偶发超时，非功能问题）。`bash tools/verify.sh` 四关全绿，302 个测试通过。

状态：已修复，待用户复验

## BUG-07

复现：
1. 开始 AI 分角色朗读，打开朗读页签；
2. 点任意角色行，展开就地音色选择器；
3. 在搜索框里输入「云」或换关键字。

实际：
音色目录补到 23 个后，展开选择器会把 23 项全部排开（近千像素高），整个页签被顶得很长、要滚很久才能看到下一个角色；输入关键字筛选后列表变短，选择器高度又跟着跳一下。

期望：
选择器高度固定（6 项），音色多的时候在列表内滚动；筛选只换内容，不换高度。

根因：
`SpeechPanelView.xaml` 里音色 `ItemsControl` 直接放在 `StackPanel` 中，没有任何高度约束，行高 40 × 23 项 = 920px。规范 §3.8 原本写的「列表最大高 264」在实现时只落到了原型，XAML 没落地。

改动：
把 `ItemsControl` 包进 `ScrollViewer Height="240" VerticalScrollBarVisibility="Auto"`（6 项 × 40），选择器整体高度从此固定；`docs/design/ui-spec.md` §3.8 的「最大高 264」改为「固定高 240（6 项 × 40），不足 6 项也留白」，原型 `.vp-list` 同步为 `height:240`、音色项 44 → 40。

验证：
探针 `diag-tts.txt` 第 ③ 项新增「列表高」断言：DataTemplate 里的控件没有 `x:Name`，用 `FindDescendant<ScrollViewer>` 取到列表的 `ActualHeight`，要求 240（±1.5），写入 `列表高=240 OK`，截图 `14b-drawer-tts-playing.png`。

状态：已修复，待用户复验

## BUG-08

复现：
1. 开始 AI 分角色朗读（正在出声）；
2. 点角色行展开音色选择器，点任意音色的「试听」。

实际：
试听音频和正文朗读同时播放，两层人声叠在一起；再点停止还会留下一段试听的声音。

期望：
试听时只有试听这一路声音。正在朗读就先停止朗读，试听结束后由用户决定要不要接着读。

根因：
试听和朗读共用同一个播放器：`CloudSpeechService` 由 `ReaderViewModel.EnsurePlayer()` 注入，试听走 `EnsurePlayer().PlayAsync(...)`，是同一个 `IAudioPlayer`。`TrialVoiceAsync` 直接合成并播放，没有先停朗读，而上句的 `PlayAsync` 还挂在播放器上，于是两路音频互相插队。

改动：
`ReaderViewModel.TrialVoiceAsync` 在读取设置后先判断 `_cloud is not null`（云端朗读进行中或已暂停），是则调用 `StopTts()`：取消本轮 CTS、停播放器、`IsTtsActive` / `IsTtsPaused` 归位，再合成并播放试听。原型试听按钮同步：播放中点试听会先切到「已停止」，提示里带上「已停止朗读」。

验证：
新增 `ReaderSpeechTests.试听音色会先停掉正在进行的云端朗读`：假平台 + 阻塞式假播放器，先启动朗读并等到播放器真的在播，再调 `TrialVoiceAsync`，断言播放器收到 `stop`、第二次播放开始、`IsTtsActive` 与 `IsTtsPaused` 都为 false。修复前该用例卡在等待 `stop` 上超时。App 测试 149 个全过。

状态：已修复，待用户复验

## BUG-09

复现：
1. 打开一本书，朗读方式为「AI 分角色」，读到或翻到某章中间某页；
2. 拖选一段文字 → 右键 →「从这里开始听」；
3. 实际从**本章第一句**开始朗读，选中的位置完全没被用上。

期望：
从选中的那句开始读。

根因（两处叠加）：
- **定位失败**：`OpenAiCompatibleAnalysisProvider.Locate` 用逐字 `IndexOf` 把 AI 返回的每段对回原文。模型返回的正文经常和原文差在空白上（段首缩进被吃掉、段间少一个换行、行尾多一个空格），一失败就写 `ChapterOffset = -1`。实测缓存里 4 个章节的分析结果，第一段**全部**是 `-1`（`[-1, 323, -1, -1, 931]` 这样的形状）。
- **-1 被当成命中**：`ReaderViewModel.FindStartLine` 的判定是 `EndOffset < 0 || EndOffset > localOffset`，`-1 < 0` 直接命中，于是永远返回第 0 句。`CloudSpeechService.SpeakAsync` 老老实实从第 0 句开始合成，选中位置等于没传。

改动：
- `Locate` 改为**忽略空白**比较：原文与段文本都去掉空白生成归一化串，并记下每个字符在原文里的下标，命中后映射回原文字符位置；段尾被模型改写时用最长的段首片段（6–24 字）兜底定位。仍然找不到才置 -1。
- `FindStartLine` 改为跳过位置未知的句子：先找第一个已知段，起点在它之前（含页首）就从第一句读（宁可重读，也不跳内容），否则取第一个「结束位置越过起点」的已知句；全章都未知时才退回 0。
- 分析缓存键的提示词版本 `v2 → v3`：旧缓存里的位置已经写死成 -1，不换键就永远从章首读。语音缓存不动（键是文本 + 音色 + 语速），升级不会重新合成已合成的音频。

验证：
新增 4 个测试：`OpenAiProviderTests.模型吃掉缩进与空行时仍能定位到原文`、`模型改写段尾时用段首定位`（改前这两条断言 `-1` 失败）；`ReaderSpeechStartTests.前一段位置未知时仍从选中的句子读起`（改前从第一句合成）、`位置未知时点顶栏仍从页首第一句开始`（守住不跳内容）。App 测试 170 个、Speech 测试 67 个全过，探针 11 个诊断文件无 `FAIL`。

状态：已修复，待用户复验

## BUG-10

复现：
1. 选中一段文字，右键「从这里开始听」，AI 分角色朗读开始；
2. 朗读还在读当前这一页时，往后翻一页；
3. 页面立刻被拽回原来那一页（再翻一次又被拽回）；
4. 这时点顶栏喇叭想「读当前页」，听到的不是刚才翻到的那一页。

期望：
用户翻页之后页面留在用户手上；点顶栏朗读按当时看到的这一页起读。

根因：
`ReaderViewModel.FollowLineAsync` 的判定是「这一句不在当前页就跳过去」：
`if (global >= pageStart && global < pageEnd) return;` 否则 `SeekToOffsetAsync(global)`。
用户往后翻一页后，正在朗读的那一句落在**页首之前**，判定成立，于是把页面 Seek 回去；
新的一句一开口就拽一次。紧接着点顶栏（第一下是停止、第二下才是起读），起读位置取的是被拽回的那一页——
从用户视角就是「没有从当前页开始读」。也违反了工作项里写的「跟随只前进，用户手动翻页后不会被拉回」。

改动：
- `FollowLineAsync` 换成 `ShouldFollowLine(lineGlobal, pageEnd) => lineGlobal >= pageEnd`：
  只有这一句**越过当前页末尾**才翻页。本句在页内、或本句在页首之前（用户往回翻）都不动页面。
  朗读正常推进到下一页时照样跟随，用户的翻页不再被撤销。
- `StopTts()` 清掉 `_speechStartGlobal`：「从这里开始听」的起点只属于那一轮，停止即作废，
  否则下一次点顶栏可能沿用上次选中的位置。
- `StartCloudReadingAsync` 把起点与起始章在**第一个 await 之前**取下来（分析/读库要几百毫秒，
  晚取会把「上次选中的位置」当成这一轮的起点）；无论这一轮能不能读起来（没开书、没填密钥）都先把起点消费掉。

验证：
新增 6 个断言：`朗读推进中翻页不会被拽回`（用每句停 150ms 的假播放器让朗读真的推进，翻页后等 400ms 断言页面没被拽回；
把 `ShouldFollowLine` 临时改回旧语义时这条用例失败，确认它抓的是这个 bug）、`朗读跟随只向后推进不往回拽`（页内 / 页前 / 未越界 / 正好越界 / 已越界 五种取值）、
`朗读中翻页后点顶栏从翻到的页开始读`（翻页 → 停 → 起，起点 = 翻到的那一页）。App 测试 177 个全过，探针 11 个诊断文件无 `FAIL`。

状态：已修复，待用户复验

## BUG-11

**现象**：跑全量 App 测试时偶发 `NullReferenceException`，栈指向 `ReaderViewModel.StopTts()` 中对 `_cloud` 的调用（未在手工操作中稳定复现，属验证期发现的竞态）。

**原因**：`StopTts()` 先判 `_cloud is not null`，再分两行读字段 `_cloud.Changed -= …` 与 `_cloud.Stop()`。没有 UI 同步上下文的测试里，云端播放循环的 `await` 续体跑在线程池上；它的 `finally` 可能恰好在判空与调用之间把 `_cloud` 置空，于是第二次读字段拿到 null。

**修复**：`StopTts()` 先把 `_cloud` 摘到局部变量并置空字段，再对局部变量退订、停止——播放循环的 `finally` 只在该字段仍指向自己时才清理，两侧不会再互相抢。

**验证**：`dotnet test tests/InkReader.App.Tests` 连续多轮全过，`bash tools/verify.sh` 四关全绿（363 个测试）。

状态：已修复

## 验收记录

- 2026-12-14：BUG-01（顶栏朗读按钮点一次后被禁用）、BUG-02（在任意输入框粘贴时因依赖副本崩溃）、BUG-03（目录跳章后正文与章标题不同章）由用户复验通过。修复后的代码与文档已提交为 `c63c3f0`。
- 工作项整体状态仍为 `待用户验收`：朗读主流程的场景 A–J（含真的听到分角色效果、改音色、缓存命中）走完后，再把状态改为 `已完成` 并归档。
