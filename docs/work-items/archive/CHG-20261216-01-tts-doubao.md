# CHG-20261216-01 接入火山引擎豆包语音合成 Seed TTS 3.0

状态：已完成（12-17 验收通过；BUG-15、BUG-16、BUG-17、BUG-18 均已复验通过）

## 目标

AI 分角色朗读在腾讯云之外新增可选语音合成平台「火山引擎 · 豆包 3.0（Seed TTS 3.0）」：用户在设置里填好火山引擎凭证、把语音平台切到豆包后，可以用 3.0 音色完成旁白与角色对白的合成；切回腾讯云时原有配置不受影响。

## 包含

1. **新平台实现**（`src/InkReader.Speech/Doubao/`，实现 `ITtsProvider`）
   - 接入 Seed TTS 3.0 单向流式 HTTP 接口：`POST https://voice.cn-beijing.volces.com/api/v3/text-to-speech/{voice_id}/streaming`，请求头 `X-Api-Key`，请求体 `text`、`model_id: "doubao-seed-tts-3.0"`、`output_format`（mp3 / 24000 Hz / 64 kbps）、`voice_settings`（语速）。**纯文本合成**：情感参数（`EmotionCategory` / `EmotionIntensity`）不发送，不使用指令（`instructions`）与行内情感标签（2026-12-16 确认，选项 A）。
   - 响应为 JSONL 事件流（`ready` / `audio` / `final` / `error`）：逐行解析，`audio` 事件的 base64 音频片段按序解码拼接，收到 `final`（`is_final: true`）结束；`error` 事件与 HTTP 非 2xx 的错误正文按 `code` 映射到现有 `SpeechErrorKind`。
   - 平台 Id `doubao-seed-tts-3.0`、显示名「火山引擎 · 豆包 3.0」、角标短名「豆包 3.0」；`MaxTextLength = 10000`。
2. **语音平台切换**：设置 · 朗读的「在线服务」里新增「语音平台」二选一（腾讯云 / 火山引擎 · 豆包 3.0），沿用现有设置键 `reader.tts_provider`，默认仍为腾讯云；切换即时生效并持久化；凭据区、目录状态卡、档位说明、默认音色随当前平台显示。
3. **豆包凭据**：API Key（合成，`X-Api-Key`）、AccessKey 与 Secret Key（拉取音色列表，OpenAPI 签名）；与现有密钥一样只以 DPAPI 密文落库，界面只回显末 4 位，不写日志、不进异常消息。
4. **运行时音色目录（不写死在应用里）**
   - 用 AccessKey / Secret Key 调火山引擎 OpenAPI `ListSpeakers`：`POST https://open.volcengineapi.com/?Action=ListSpeakers&Version=2025-05-20`，服务 `speech_saas_prod`、Region `cn-beijing`，`ResourceIDs: ["seed-tts-3.0"]`，`Limit = 100` 翻页拉全（2026-12-16 实测 19 页共 1820 个）。
   - 本地筛选：`Languages` 含 `zh`，且 `Categories` 含「有声阅读」「通用场景」「角色扮演」之一（三类互不重叠）。2026-12-16 结果为 **291 个**：有声阅读 61（男 32 / 女 29）、通用场景 52（男 22 / 女 30）、角色扮演 178（男 129 / 女 49）；合计男 183 / 女 108；`multi_*` 74 + `ICL_*` 217；年龄：青年 219 / 中年 39 / 少年·少女 19 / 儿童 9 / 老年 5；全部 `Status: online`、`ResourceID: seed-tts-3.0`。
   - 条目字段：音色名去掉接口自带的后缀「 3.0」（如 `四郎`、`擎苍`）；场景取命中的分类；性别取 `Gender`（男 / 女）；年龄取 `Age`；描述统一为 `场景 · 性别 · 年龄`（如 `角色扮演 · 男 · 青年`、`有声阅读 · 男 · 中年`）。
   - 目录顺序：场景顺序 有声阅读 → 通用场景 → 角色扮演，同场景内按接口返回顺序（不按接口原始混合顺序展示）。
   - 目录缓存到本地（拉取时间 + 音色数组），重启后可用；超过 24 小时或手动刷新时重拉；失败时保留上次成功的缓存并提示可重试；未填 AccessKey 时提示未填写；返回空结果时提示为空。
   - 空目录 / 未获取时：默认音色显示「未选择」且不可展开，音色选择入口禁用；朗读页签常驻「音色列表未获取」提示；不发出无效合成请求。
   - 豆包平台单档「3.0」：`291 个音色 · 约 1.47 元/万字符（30 万字的书约 88 元）· 按输入字符计费，汉字 1 字 = 2 计费字符`；目录为空时以「未获取音色列表」代替「N 个音色」。
5. **沿用现有朗读链路**：角色自动分配、音色选择器、朗读页签、默认音色三行、逐项试听、固定角色在豆包平台下都按上述目录工作；音频缓存键含平台 Id，不与腾讯云串用；`SpeechServices`、播放器不出现平台分支。
6. **平台隔离**：两套平台的凭据、档位 / 目录、默认音色、固定角色映射互不覆盖；切回腾讯云后原有配置与缓存照旧可用；固定角色按平台分别保存，切到豆包时只显示豆包平台的固定角色。
7. **目录模型适配**：现有 `VoiceCatalog` 要求「音色目录不能为空」，需要支持豆包平台「尚未获取 / 拉取中 / 已获取 / 空结果」的动态目录，并让设置页、选择器、分配器只读当前平台目录。

## 不包含

- Seed TTS 2.0 / 1.0 音色；
- 声音复刻 / 音色克隆 / 音色设计等音色来源；
- 豆包 3.0 的指令遵循（`instructions`）、行内情感标签（`enable_inline_tag`）、SSML、字幕时间戳、发音词典、水印、双向 WebSocket 流式、长文本接口；
- 豆包平台的多档位（3.0 只有一档）；
- 音色选择器里按场景筛选的胶囊 / 下拉（本期只在搜索框搜音色名与描述）；
- 移除腾讯云、把腾讯云改为非默认；
- 把音色目录内置在应用代码里（目录由接口运行时拉取）；
- 用量 / 费用看板、余额查询。

## 验收标准

1. 设置 · 朗读切到「AI 分角色」后，「在线服务」里可在「腾讯云」与「火山引擎 · 豆包 3.0」之间切换语音平台（切换即时生效并持久化），重启后保持上次选择。
2. 切到豆包平台后，凭据区显示 API Key、AccessKey、Secret Key 三项；保存后只回显末 4 位，明文不落库、不进日志、不进异常消息。
3. 填好 AccessKey / SecretKey 并保存后，应用自动调用 `ListSpeakers` 拉取并筛选目录，只包含 `Languages` 含 `zh` 且 `Categories` 含「有声阅读」「通用场景」「角色扮演」之一的音色（2026-12-16 数据为 291 个：61 / 52 / 178），音色名不带「 3.0」后缀，描述为「场景 · 性别 · 年龄」。
4. 目录有可读状态：已获取（带数量与更新时间）/ 拉取中 / 未填 AccessKey / 拉取失败 / 失败但保留旧缓存 / 空结果；失败可重试、可手动刷新；缓存 24 小时内重启不重复拉取。
5. 目录为空或未获取时，默认音色三行显示「未选择」且不可展开，音色选择入口禁用，朗读页签常驻「音色列表未获取」提示并带「打开设置」，点开始朗读不发出任何分析 / 合成请求，界面不崩溃。
6. 切到豆包平台、API Key 与目录齐全后，打开含对白的书点朗读可以听到声音：状态行角标为「豆包 3.0 · 24k」，旁白与角色按当前角色表所选音色合成，朗读页签角色行、音色选择器、默认音色三行与逐项试听都按豆包目录工作；选择器无档位胶囊行，说明行显示「豆包 3.0 · 291 个音色 · 约 1.47 元/万字符」，搜「角色扮演」可筛出 178 个音色。
7. 真实 API Key 下，`multi_*` 与 `ICL_*` 各选一个音色试听，结果（能否出声、能否被 3.0 流式接口接受）记录到工作项。
8. 豆包平台的失败都有可读提示且不崩溃：API Key 无效（Auth）、额度不足 / 未开通（Quota）、限流 / 并发超限（RateLimited）、断网 / 超时（Network）、文本超长（TextTooLong，本地 10000 字上限即拦）、参数错误（BadRequest）、服务端错误（Server）、流中途 `error` 事件；目录拉取失败（AK/SK 无效、无权限、限流、断网、服务端错误）在设置页状态卡显示可读原因。
9. 切回腾讯云：腾讯云密钥、档位、默认音色、固定角色、音频缓存都照旧可用；两个平台的默认音色与固定角色互不覆盖：切到豆包时只显示豆包平台的固定角色，切回腾讯云原固定角色原样还在，再切回豆包仍生效。
10. 同一句文本分别用两个平台合成，缓存命中互不串用（缓存键含平台 Id）。
11. `bash tools/verify.sh` 四关全部通过；新增测试覆盖：流式 JSONL 解析（分块半行、多段音频、`final`、`error`、非 2xx）、错误码映射、`ListSpeakers` 签名 / 翻页 / 三类场景筛选 / 名称清理 / 描述与排序、目录缓存读写与过期、DPAPI 往返、平台切换与默认音色回落、豆包平台缓存键、空目录守卫。

## 需要确认的问题

无。2026-12-16 用户已确认三项：

1. 对白情感：**选 A** —— 豆包平台首版只做纯文本合成，provider 忽略情感参数，不发送行内情感标签。
2. 音色口径：**运行时实时调用 `ListSpeakers` 拉取**，本地筛选 `Languages` 含 `zh` 且 `Categories` 含「有声阅读」或「通用场景」或「角色扮演」；据此 2026-12-16 为 291 个（`multi_*` 74 + `ICL_*` 217），全部收录；ICL 的 3.0 流式可用性按验收标准 7 用真实 Key 实测。
3. 目录前提：**选 A** —— 接受 API Key + AccessKey + SecretKey 三项凭证，运行时拉取、不内置音色目录。

## 假设

- 豆包平台显示名「火山引擎 · 豆包 3.0」，平台 Id `doubao-seed-tts-3.0`（参与音频缓存键），角标短名「豆包 3.0」；档位为单档「3.0」（全名「豆包 3.0」，短名「3.0」）。
- 默认三项（旁白 / 男声 / 女声）为 擎苍（`multi_male_qingcang_v3_uranus_bigtts`，有声阅读 / 男 / 中年）/ 悬疑解说（`multi_male_xuanyijieshuo_v3_uranus_bigtts`，有声阅读 / 男 / 青年）/ 温柔淑女（`multi_female_wenroushunv_v3_uranus_bigtts`，通用场景 / 女 / 青年）；若目录里没有这些音色，按性别回落到目录第一个可用音色；目录为空时显示「未选择」。
- 切平台不丢另一平台的配置：腾讯云的档位、默认音色、固定角色原样保留；豆包平台的默认音色与固定角色同样独立保存。
- 输出统一 mp3（24 kHz），语速沿用界面 −10～10 刻度映射到 `voice_settings.speed`（具体取值范围在实现阶段对照文档确认）；不开启字幕、不使用指令 / 行内标签 / 情感标签。
- 音频拼装取流内全部 `audio` 片段解码后的连续字节，不在本地转码；`error` 事件按 `code` 映射，不看 `message` 文案。
- 新增设置键：`secret.doubao_api_key`、`secret.volc_access_key`、`secret.volc_secret_key`、`tts.doubao.voices.cache`（最终命名在实施计划定稿）；固定角色表按平台分区（最终键名在实施计划定稿）。
- 改动集中在 `src/InkReader.Speech`（新增 `Doubao/`，`VoiceCatalog` 支持动态目录）、`src/InkReader.App`（`SpeechSettingsStore`、`VoiceSettingsViewModel`、`VoicePanelView`、`SpeechPanelViewModel`、`VoicePickerViewModel`、`ReaderViewModel` 朗读前置校验、`UiProbe`）与对应测试。

## 平台要点（2026-12-16 调研）

| 项 | 结论 |
|---|---|
| 合成接口 | 仅单向流式 HTTP：`POST https://voice.cn-beijing.volces.com/api/v3/text-to-speech/{voice_id}/streaming`；无同步非流式接口 |
| 鉴权 | `X-Api-Key`；`model_id` 默认 `doubao-seed-tts-3.0`；`text` 最长 10000 字符 |
| 输出 | JSONL：`ready` / `audio`（base64）/ `final`（`is_final`）/ `error`；`output_format` 支持 mp3、pcm、ogg_opus，mp3 默认 24000 Hz |
| 可调项 | `voice_settings.speed` / `volume` / `pitch` / `instructions` / `fidelity_boost`（默认 `true`）等；`enable_inline_tag` 默认 `true`（本期不发送） |
| 错误码 | 400 `validation_error`（`text_too_long`、`invalid_voice_id` 等）/ `invalid_request`；401 `authentication_error`（`invalid_api_key` 等）；402 `insufficient_credits`；403 `authorization_error`；404 `not_found`；429 `rate_limit_error`；500 `internal_error` |
| 音色列表 | `ListSpeakers`（Version `2025-05-20`）只接受 OpenAPI HMAC-SHA256 签名；`ResourceIDs: ["seed-tts-3.0"]` 返回 1820 个（全部 online）；`Languages` 含 `zh` 398 个；再筛「有声阅读 / 通用场景 / 角色扮演」291 个（61 / 52 / 178） |
| 计费 | 按输入文本字符数：汉字 1 字 = 2 计费字符，字母 / 标点 / 空格各 1；官方资源包 1.47 元/万字符（20 万字 29.4 元，5000 万字 1.44 元/万字符）→ 30 万汉字约 88 元 |
| 风险 | ① `ICL_*` 音色（291 个中占 217 个）的 3.0 流式可用性待真实 Key 实测；② 3.0 只有流式接口，必须读到 `final` 才算完整音频，流中断要能报错；③ 响应是 JSONL 文本流，必须用流式读取逐行消费，不能等整个响应结束 |

## UI 设计

### 范围与复用

- 只改动三处界面：**设置 · 朗读**（在线服务 / 音色档位 / 默认音色）、**音色选择器**（`VoicePickerView`，设置与朗读页签共用）、**朗读页签**（平台角标与目录缺失提示）。
- 不新增颜色与控件样式：分段单选沿用 `朗读方式` 的 `SegRadio`（`--surface2` 容器，圆角 9，内边距 3，标签 12.5px）；输入框沿用 30 高、圆角 8、`--surface` 底、1px `--border` 边；按钮沿用 `PrimaryButton`（保存在线服务）与 `SoftButton`（刷新 / 重试，26 高、11.5px）；说明文字沿用 11px `--text2`、行高 16、可折行；错误原因用 `--danger`。四种主题（纸白 / 护眼 / 羊皮纸 / 夜间）全部走现有语义令牌，不写死颜色。
- 原型已同步：`docs/design/prototype/index.html` 的「设置 · 朗读」二级面板新增语音平台切换与豆包平台状态，并附「演示状态 →」遍历目录六种状态。

### 分隔线（设置 · 朗读，2026-12-16 设计补充）

朗读二级面板内新增 3 条分隔线（用户按截图标记的位置）：

1. 「朗读方式」分组末尾的说明文字之后、「在线服务」标题之前；
2. 「在线服务」内部：AI 服务（分析服务预设 / 接口地址 / 模型名 / AI 密钥）之后、「语音平台」小标题之前；
3. 「在线服务」末尾（「保存在线服务」按钮与目录状态卡之后）、「音色档位」标题之前。

样式与行为：

- 线高 1，颜色 `Ink.Border`（不新增颜色，四种主题跟随令牌）；左右与分组内容列对齐（与分组标题、说明文字的左 / 右边缘齐平，原型为距抽屉内容区左右各 12；WPF 与 `VoicePanelView` 现有说明文字同一边距），是一条不顶到抽屉两侧的内缩细线。
- 上下留白各 12（原型 12 / 线 1 / 12，与原分组间距 24 基本持平）；线 2 上方到「AI 密钥」行 12、下方到「语音平台」12。
- 两条分组分隔线（1、3）仅随「AI 分角色」出现：「在线服务」整块在系统朗读模式下收起时，线 1、线 3 一同收起，不留下孤线或双线；线 2 在两平台下都显示，切平台、目录状态变化都不影响它。
- 纯视觉元素：不可聚焦（`Focusable=False`、`IsHitTestVisible=False`），不参与 Tab 顺序、不响应点击；不改变任何控件间距以外的行为。
- 其余分组（音色档位 / 播放 / 默认音色 / 缓存）之间本次不加分隔线。

### 1. 设置 · 朗读 › 在线服务（顺序自上而下）

1. **AI 服务（分角色分析）**：不变（分析服务预设、接口地址、模型名、API Key + 掩码）。
2. **语音平台**（新增，位于 AI 密钥之后、语音合成凭据之前）
   - 小标题 `语音平台`（11px，`--text2`，`6,0,6,6`）；
   - 分段二选一，等分两列：`腾讯云` | `火山引擎 · 豆包 3.0`，默认选中 `腾讯云`；
   - 平台说明（11px `--text2`，行高 16，`6,4,6,8`）：
     - 腾讯云：`四档音色，按档位计价；需要腾讯云语音合成密钥。`
     - 豆包：`单档 3.0 音色，运行时从官方接口拉取音色目录；按输入字符计费。`
   - 行为：点击即切换并写库（`reader.tts_provider`），不需要点「保存在线服务」；toast `语音平台：腾讯云` / `语音平台：火山引擎 · 豆包 3.0`。切换后凭据区、目录状态卡、音色档位、默认音色三行随之刷新；不打断另一平台已有配置，不删除任何缓存。若切到豆包时已存有 AccessKey / SecretKey 且目录缓存缺失或已过期，立即按 §4 规则自动拉取。
3. **语音合成凭据区**（随平台二选一显示，两套输入框是各自独立的控件，未保存的输入不串到另一平台；任一次点保存后所有密钥输入框清空，沿用现状）
   - **腾讯云**：现有内容不变（`腾讯云语音合成` 小标题、SecretId、掩码行、SecretKey）。
   - **火山引擎 · 豆包 3.0**：
     - 小标题 `火山引擎 · 豆包 3.0`（11px `--text2`，`6,0,6,6`）；
     - 三个密码框自上而下：`API Key`、`AccessKey`、`SecretKey`，每个由「标签 11px `--text2` → 30 高密码框 → 掩码行 11px `--text2`（`已保存 · ****abcd` 或 `未填写`，只回显末 4 位）」组成，框间距 8，最后一个掩码行下间距 6；
     - 说明行（11px `--text2`，行高 16，`6,0,6,8`）：`API Key 用于语音合成；AccessKey 与 SecretKey 用于拉取音色列表。密钥按当前用户用 DPAPI 加密后存本地，界面只回显末 4 位。`
   - 保存校验（仅豆包）：AccessKey 与 SecretKey 必须成对，只填一项时 toast `火山引擎的 AccessKey 与 SecretKey 需要一起填写`，不保存豆包凭据（输入框不清空，方便补全）；API Key 可单独保存，AccessKey / SecretKey 也可单独保存（目录能拉取，朗读时会提示先填 API Key）。校验通过后 toast `在线朗读设置已保存`，并刷新三处掩码。
4. **保存在线服务**：沿用现有按钮与位置。
5. **目录状态卡**（仅豆包平台显示，位于「保存在线服务」按钮之后、`音色档位` 之前）
   - 容器：圆角 8、1px `--border` 边、`--surface2` 底、内边距 `10,8`、外边距 `6,0,6,10`；两列：左列文字（占满），右列按钮（`SoftButton`，26 高，11.5px，垂直居中，左边距 8）。
   - 主行 11.5px `--text`，次行 11px `--text2`（行高 16，上边距 3，可折行）。六种状态：

| 状态 | 主行 | 次行 | 右侧按钮 |
| --- | --- | --- | --- |
| 未填 AccessKey / SecretKey | `音色列表未获取`（`--text2`） | `填写 AccessKey 与 SecretKey 并保存后自动拉取` | 无 |
| 拉取中（无旧缓存） | `正在获取音色列表…` | — | `刷新`（禁用，不透明度 0.45） |
| 拉取中（有旧缓存，过期自动更新或手动刷新） | `正在更新音色列表…` | `仍可用 12-15 20:10 的 291 个音色` | `刷新`（禁用） |
| 已获取 | `已获取 291 个音色` | `12-16 23:05 更新 · 中文 · 有声阅读 / 通用场景 / 角色扮演` | `刷新` |
| 获取失败（无旧缓存） | `音色列表获取失败：AccessKey 或 SecretKey 无效`（`--danger`） | `请检查密钥后重试` | `重试` |
| 更新失败（保留旧缓存） | `音色列表更新失败：网络无法连接`（`--danger`） | `仍使用 12-15 20:10 的 291 个音色` | `重试` |
| 空结果 | `已获取 0 个音色` | `没有符合「中文 · 有声阅读 / 通用场景 / 角色扮演」的音色；可稍后点「刷新」重试` | `刷新` |

   - 失败原因文案（由错误类别映射，不显示原始堆栈与任何密钥）：`AccessKey 或 SecretKey 无效`、`账号没有语音合成权限`、`请求过于频繁，请稍后重试`、`网络无法连接，请检查网络后重试`、`服务暂时不可用，请稍后重试`、其余 `请求失败，请稍后重试`。
   - 时间格式 `MM-dd HH:mm`（非当年带年份，如 `2025-12-16 23:05`）；「已获取」次行中「中文 · 场景…」说明本地筛选口径，提醒用户这不是全部 1820 个音色。
   - 触发与反馈：
     - 手动点 `刷新` / `重试`：立即进入拉取中，按钮禁用；成功后回到已获取并 toast `音色列表已更新：291 个音色`（手动触发才 toast，失败不 toast，只更新状态卡）；失败按上表显示并保留旧缓存可用。
     - 自动拉取：① 保存凭据时填了成对的 AccessKey / SecretKey → 强制刷新；② 打开设置 · 朗读或切到豆包平台时，已有 AccessKey / SecretKey 且无缓存或缓存超过 24 小时 → 拉取（有旧缓存时先按旧缓存显示可用，状态卡显示「正在更新」）；③ 24 小时内、未改密钥不重复请求。
     - 空结果会覆盖缓存为空目录，直到用户刷新或重新保存密钥。
6. **AI 服务 / 腾讯云其余行为不变**。

### 2. 设置 · 朗读 › 音色档位

- 腾讯云：现状不变（四档分段 + 说明行）。
- 豆包：**不显示分段控件**（只有一档），分组标题 `音色档位` 下直接给一行说明（11px `--text2`，行高 16，折行，`6,0,6,10`）：
  - 目录有音色：`291 个音色 · 约 1.47 元/万字符（30 万字的书约 88 元）· 按输入字符计费，汉字 1 字 = 2 计费字符`
  - 目录为空 / 未获取：`未获取音色列表 · 约 1.47 元/万字符（30 万字的书约 88 元）· 按输入字符计费，汉字 1 字 = 2 计费字符`
- 无切换交互、无 toast。

### 3. 设置 · 朗读 › 默认音色

- 说明文字按平台与目录状态切换（11px `--text2`，行高 16，`6,0,6,8`）：
  - 腾讯云：现状不变；
  - 豆包 · 目录有音色：`当前平台的默认音色；没有单独指定音色的角色按性别与年龄套用。点一行展开，可搜索、试听。`
  - 豆包 · 未获取 / 拉取失败：`音色列表未获取：填写 AccessKey 与 SecretKey 并保存后会自动拉取。`
  - 豆包 · 已获取但 0 个音色：`音色列表为空：没有符合筛选条件的音色，可在「在线服务」点「刷新」重试。`
- 三行（旁白 / 男声 / 女声）：
  - 豆包 · 目录有音色：显示 `擎苍` / `悬疑解说` / `温柔淑女`（或用户上次在豆包平台选定的音色），行样式、展开选择器、试听、选中即写库并收起、toast `旁白默认音色：擎苍` 与现状一致；
  - 豆包 · 目录为空或未获取：三行第二行文字均为 `未选择`，整行禁用——不透明度 0.55、无 hover 底色、右侧展开箭头隐藏、点击不展开选择器、不弹出 toast；头像仍为 `旁` / `男` / `女` 的 `--accent-soft` 圆（禁用时一并变淡）。
- 平台切换时三行按当前平台重新载入：切回腾讯云显示腾讯云上次的默认音色；切回豆包显示豆包上次的默认音色。

### 4. 音色选择器（`VoicePickerView`，设置与朗读页签共用）

- 自上而下：搜索框 → 档位筛选 → 档位说明 → 固定高 240 列表。
- **档位筛选胶囊行**：仅当平台有 2 个及以上档位时出现（腾讯云 5 枚 `全部 / 2.0 / 1.0 / 大模型 / 精品` 不变）；豆包只有一档 → 整行不出现（不是只显示一枚 `3.0`）。
- **档位说明行**：有档位的平台始终显示（11px `--text2`，单行省略）：
  - 腾讯云不变；
  - 豆包：`豆包 3.0 · 291 个音色 · 约 1.47 元/万字符`。
- **列表**（高 240、行高 40、滚动条不变）：第一行音色名（`四郎`、`擎苍`）；第二行描述 `场景 · 性别 · 年龄`（`角色扮演 · 男 · 青年`、`有声阅读 · 男 · 中年`、`通用场景 · 女 · 青年`）；右侧 `当前` 与 `试听` 不变。
- **顺序**：音色档位说明后紧接 有声阅读 → 通用场景 → 角色扮演，同场景内按接口返回顺序。
- **搜索**：沿用现有匹配（音色名 + 描述）；搜 `角色扮演` / `儿童` / `女` 可筛出对应音色；无结果空态 `没有匹配的音色`（豆包单档不出现「在全部档位里搜」按钮）。
- 试听仍走 `Messages.PreviewVoice`，由阅读页唯一播放器播放（现状不变）。
- 键盘 / 鼠标：Tab 聚焦搜索框、行、试听按钮，Esc 返回（现状不变）；豆包不引入新键位。

### 5. 朗读页签（`SpeechPanelView`）

- **状态行右侧角标**：腾讯云保持 `腾讯云 · 24k`；豆包显示 `豆包 3.0 · 24k`（由目录带出的平台短名 + 采样率）。
- **角色行音色名**：豆包单档不带任何后缀，如 `擎苍`；副行格式不变。
- **目录为空 / 未获取（豆包）**：
  - 提示条（沿用现有 AccentSoft 底、圆角 8、内边距 `10,8`，位于状态行下方）常驻显示：`音色列表未获取：请先到「设置 · 朗读 › 在线服务」填写火山引擎 AccessKey 与 SecretKey 并刷新音色列表。`，右侧 / 下方带 `打开设置` 按钮（沿用现有 `SoftButton`，打开设置页签）；
  - 点 `开始朗读`：不进入分析、不发出任何合成请求，不新增第二条提示，继续显示同一条提示；
  - 点角色行想进入音色选择子页：入口禁用，不进入子页，toast `音色列表未获取，请先到「设置 · 朗读」刷新音色列表`；
  - 目录恢复后提示条消失，恢复现有行为。
- **未填 API Key（豆包）**：点 `开始朗读` 走现有错误提示条：`AI 分角色朗读需要先填写火山引擎豆包 3.0 的 API Key，请到「设置 · 朗读」里填写。`，按钮 `打开设置`，不启动播放。校验顺序：先 API Key，再音色目录。
- **目录就绪后**：角色自动分配、固定角色、临时角色、音色选择子页、试听、状态行与错误提示全部沿用现状；固定角色只显示当前平台的固定角色（切平台不串用）。
- 错误提示（Auth / Quota / RateLimited / Network / TextTooLong / BadRequest / Server / 流中途 error）沿用现有提示条样式与「重试 / 打开设置」按钮，不新增控件。

### 6. 键盘、鼠标与无障碍

- 平台分段沿用 `SegRadio` 的键盘行为（Tab 聚焦、方向键切换、选中即触发），焦点视觉沿用 `InkFocusVisual`。
- 目录状态卡按钮为 `SoftButton`（可 Tab 聚焦，Enter / Space 触发）；禁用态不可聚焦、不响应点击。
- 禁用状态的默认音色行不可聚焦、不可点击；说明文字仍可读。
- 安全：三个密码框均为只写 `PasswordBox`，不提供「显示明文」；掩码行、错误原因、toast、日志、异常消息都不含明文与完整密钥。

### 7. 手工验收步骤（设计与实现自检用，正式验收清单在阶段 4 展开）

1. 设置 · 朗读 → 切「AI 分角色」→「在线服务」出现「语音平台」二选一；切到 `火山引擎 · 豆包 3.0`：说明行变为豆包文案，凭据区换成 API Key / AccessKey / SecretKey 三项，状态卡显示「音色列表未获取」，音色档位只剩一行说明，默认音色三行显示「未选择」且点击无反应；重启应用后仍停在豆包。
2. 填 API Key、AccessKey、SecretKey 点「保存在线服务」：三行掩码只回显末 4 位；状态卡短暂「正在获取音色列表…」→「已获取 291 个音色 · 更新时间」；档位说明带 291 个音色；默认音色三行显示 擎苍 / 悬疑解说 / 温柔淑女。
3. 关闭重开设置：24 小时内不再拉取，直接显示「已获取 291 个音色」。
4. 点「刷新」：状态变「正在更新音色列表…」（仍可用旧缓存）→ 回到已获取并 toast「音色列表已更新：291 个音色」。
5. 断网点「刷新」：状态卡显示「音色列表更新失败：网络无法连接…」+「仍使用 … 的 291 个音色」，默认音色仍可用；恢复网络点「重试」成功。
6. 把 AccessKey / SecretKey 改成错误值保存：状态卡显示「音色列表获取失败：AccessKey 或 SecretKey 无效」+「重试」，不崩溃；只填 AccessKey 点保存：toast「火山引擎的 AccessKey 与 SecretKey 需要一起填写」，输入框不清空。
7. 默认音色点一行展开：选择器无档位胶囊行，说明行「豆包 3.0 · 291 个音色 · 约 1.47 元/万字符」，列表项第二行为「场景 · 性别 · 年龄」，搜索 `角色扮演` 只剩角色扮演音色；点「试听」出声，选中后收起并 toast。
8. 打开有对白的书点朗读：状态行角标「豆包 3.0 · 24k」，旁白与角色按所选音色朗读；朗读页签三张面板、角色行、音色选择子页与试听正常。
9. 未填 API Key 或目录为空时点「开始朗读」：只出现提示条与「打开设置」，不发出任何分析 / 合成请求；点角色行只弹 toast，不进子页。
10. 切回「腾讯云」：四档分段、腾讯云密钥掩码、默认音色、固定角色、音色选择器与朗读照旧；再切回豆包，豆包凭据、目录、默认音色与固定角色照旧。
11. 分隔线：设置 · 朗读下，「朗读方式」与「在线服务」之间、「在线服务」与「音色档位」之间、以及「AI 密钥」与「语音平台」之间各有 1 条 1px 细线，左右与文字列对齐、上下留白均匀；切「系统朗读」后在线服务上下两条随区块一起收起，「AI 密钥」与「语音平台」那条在腾讯云与豆包两个平台下都还在。

## 实施计划

2026-12-16 用户确认设计后定稿；实施按此进行，实现期的口径调整同步写回本小节。

### 预计改动（文件与职责）

**`src/InkReader.Speech`（纯 .NET 类库，不依赖 WPF / 数据层）**

- 新增 `Doubao/DoubaoVoiceCatalog.cs`：平台常量（`ProviderId = "doubao-seed-tts-3.0"`、显示名「火山引擎 · 豆包 3.0」、短名「豆包 3.0」、单档 `Id = "seed-tts-3.0"`、`Name = "豆包 3.0"`、`ShortName = "3.0"`）、默认三项（擎苍 / 悬疑解说 / 温柔淑女）与按性别回落规则；`Create(IReadOnlyList<VoiceInfo> voices)` 允许空目录（不抛异常）。
- 新增 `Doubao/DoubaoSeedTtsOptions.cs`、`Doubao/DoubaoSeedTtsProvider.cs`：`ITtsProvider` 实现；流式 HTTP + JSONL 逐行解析（`StreamReader.ReadLineAsync`，处理半行 / 多行）；`audio` 片段 Base64 解码按序拼接；必须收到 `final`（`reason = TTS_STREAM_FINAL_REASON_CLOSED`）才算完整；错误码按 `error.code` / `type` 与 HTTP 状态映射到 `SpeechErrorKind`。
- 新增 `Doubao/DoubaoRequestBuilder.cs`：**情感参数预留的单一扩展点**——`BuildText(request)`、`BuildVoiceSettings(request)`、`EnableInlineTag`、`BuildPayload(request, options)` 集中在这个类；本期 `BuildText` 原样返回文本、`BuildVoiceSettings` 只写 `speed`、`enable_inline_tag = false`、不发送 `instructions` 与情感标签；后续接入对白情感时只改这个类（请求已带 `SpeechEmotion` / `EmotionIntensity`，缓存键也已含有效情感）并补它的测试。provider 只负责传输、流解析与错误映射。
- 新增 `Doubao/DoubaoSpeechSpeed.cs`（或在 provider 内静态方法）：界面 −10～10 刻度映射 `voice_settings.speed`（0.5–2.0、默认 1.0），采用对称倍率 `2^(刻度/10)` 四舍五入到两位小数（−10→0.5、0→1.0、+10→2.0）。
- 新增 `Doubao/VolcOpenApiSigner.cs`：火山引擎 OpenAPI HMAC-SHA256 V4 签名（CanonicalRequest / StringToSign / kSigning / Authorization，`SignedHeaders=host;x-content-sha256;x-date`，`X-Date`、`X-Content-Sha256`），时间戳由参数传入便于用固定向量回归。
- 新增 `Doubao/VolcSpeakerClient.cs`：`ListSpeakers` 翻页拉全（`ResourceIDs: ["seed-tts-3.0"]`、`Limit = 100`、`Page` 从 1 起，直到累计 ≥ `Total` 或返回空页，带页数上限防死循环），本地筛选（`Languages` 含精确 `zh`；`Categories` 任一对象含「有声阅读 / 通用场景 / 角色扮演」），场景顺序 有声阅读 → 通用场景 → 角色扮演、同场景保留接口顺序；名称去掉尾部「 3.0」；描述 `场景 · 性别 · 年龄`；`Age` 的 `少年/少女` 归 `AgeGroup.Teen`（`AgeGroups.Parse` 补该写法）；错误映射到 `SpeechErrorKind`（不把 AK/SK 写进异常）。
- 修改 `Abstractions/VoiceCatalog.cs`：允许空音色列表；新增 `ProviderShortName`（角标用，腾讯云「腾讯云」/ 豆包「豆包 3.0」）、`HasTierSelector => Tiers.Count > 1`（单档平台不显示档位胶囊 / 分段，描述不带档位前缀）；`Tiers` 对单档平台在空目录时仍保留档位定义（供单价说明）；`NameWithTier` / `DescriptionIn` 仅在多档时带档位短名；`Coerce` 在空目录时返回原值或空串，不抛异常。
- 修改 `Abstractions/ITextAnalysisProvider.cs`：`AgeGroups.Parse` 增加 `少年/少女`、`少女` → `Teen`。
- 修改 `Abstractions/ITtsProvider.cs`（如需）仅补注释；`SpeechServices`、`CloudSpeechService`、播放器不加平台分支。

**`src/InkReader.App`**

- 修改 `Services/SettingsStore.cs`：新增键（见下）与 `Values` 字段、`LoadAsync` 读取。
- 新增 `Services/Speech/DoubaoVoiceDirectory.cs`：豆包目录的缓存与拉取状态机（`Unconfigured / Idle / Loading / Ready / Failed`；保留上次成功缓存与时间；成功空结果覆盖为空目录；失败保留旧缓存；同一时刻只跑一个拉取任务；拉取函数和时钟可注入供测试）；缓存 DTO（`version`、`fetchedAt` UTC、`voices[{id,name,gender,scene,age}]`）。
- 修改 `Services/Speech/SpeechSettingsStore.cs`：
  - `Catalog` 改为当前平台目录（腾讯云静态目录 / 豆包目录按平台切换）；新增 `CatalogChanged`、`ProviderChanged` 事件；`SetProviderAsync` 只接受两个平台 Id 并持久化 `reader.tts_provider`，切到豆包且凭据齐全时触发自动拉取（记录 `PendingDoubaoRefresh` 供测试 / 探针对齐）。
  - 豆包凭据：`DoubaoApiKey` / `VolcAccessKey` / `VolcSecretKey` 与掩码、`HasDoubaoApiKey` / `HasVolcKeys`、`SetDoubaoSecretAsync(apiKey?, accessKey?, secretKey?)`（只更新非空项；成对 AK/SK 保存后强制刷新目录）。
  - 默认音色按平台分区：腾讯云沿用 `tts.voice.*`，豆包用 `tts.doubao.voice.*`；`NarratorVoiceId / MaleVoiceId / FemaleVoiceId / TierId / Tier / VoiceLabel` 按当前平台返回；豆包目录为空时 `VoiceLabel` 返回「未选择」、`SetDefaultVoiceAsync` 不写入。
  - 固定角色按平台分区：腾讯云沿用 `tts.roles.fixed.{bookId}`（含旧数据迁移），豆包用 `tts.roles.fixed.doubao.{bookId}`（不做旧迁移，解析不因目录尚未加载而丢弃已保存项）；`_fixedCache` 键含平台与书号。
  - `CreateServices()`：当前平台为豆包时创建 `DoubaoSeedTtsProvider`（ApiKey + 当前豆包目录），腾讯云保持原样；分析服务与 `FileSpeechCache` 不变。
  - `EnsureDoubaoCatalogFreshAsync()`：凭据齐全且（无缓存或缓存超过 24 小时）才拉取，已有旧缓存时先按旧缓存可用；`RefreshDoubaoCatalogAsync()` 供手动刷新 / 重试，成功写回缓存键；24 小时内不重复请求。
- 修改 `ViewModels/Settings/VoiceSettingsViewModel.cs`：新增 `IsTencentProvider` / `IsDoubaoProvider`（点击即 `SetProviderAsync` 并 toast「语音平台：…」）、`ProviderHint`；豆包凭据输入与掩码、`SaveServiceAsync` 校验（AK/SK 成对，失败 toast 且不清空输入；成功清空并 toast「在线朗读设置已保存」，成对 AK/SK 触发强制刷新）；目录状态卡文案属性（六态 + Idle：`DirectoryTitle / DirectoryDetail / DirectoryActionText / DirectoryActionEnabled / ShowDirectoryAction / DirectoryIsError`）与 `RefreshDoubaoCommand`；`ShowTierSelector`、`TierSummary`（豆包单档说明，空目录为「未获取音色列表 · …」）、`DefaultVoiceHint`（平台 / 目录状态四种文案）、默认音色 `IsEnabled`；订阅 `CatalogChanged` 与目录 `Changed` 刷新全部派生属性与选择器目录。
- 修改 `Views/settings/VoicePanelView.xaml(.cs)`：3 条 1px 分隔线（`Ink.Border`，与内容列同边距，上下留白 12；线 1 / 3 在 `CloudBlock` 内随系统朗读收起，线 2 在两平台都显示）；「语音平台」二选一 + 平台说明；腾讯云 / 豆包凭据区互斥显示（3 个只写 `PasswordBox` + 掩码行 + 说明）；目录状态卡；音色档位分组改为「分段仅多档显示 + 说明行始终显示」；默认音色说明绑 `DefaultVoiceHint`、行禁用态（不透明度 0.55、隐藏箭头、不可点击）；保存按钮改为成功才清空全部密钥框。
- 修改 `ViewModels/Speech/VoicePickerViewModel.cs`、`Views/VoicePickerView.xaml`：目录提供器改为按需读取（平台切换后选择器读到新目录）；`HasTierFilter` 仅多档、`ShowTierSummary` 单档 / 多档均显示；单档无「在全部档位里搜」，空态文案「没有匹配的音色」。
- 修改 `ViewModels/Speech/SpeechPanelViewModel.cs`：`Catalog` 动态读取当前平台；`ProviderBadge` 用 `ProviderShortName`（豆包「豆包 3.0 · 24k」、腾讯云不变）；`OnCatalogChanged()` 收起子页并刷新标签；`OpenRolePicker` 在目录为空时 toast「音色列表未获取，请先到「设置 · 朗读」刷新音色列表」且不进子页。
- 修改 `ViewModels/ReaderViewModel.cs`、`Views/SpeechPanelView.xaml`：新增常驻目录提示条（豆包 + AI 分角色 + 目录为空：`音色列表未获取：请先到「设置 · 朗读 › 在线服务」填写火山引擎 AccessKey 与 SecretKey 并刷新音色列表。` +「打开设置」）；开始朗读前置校验按平台（豆包先 API Key，文案「AI 分角色朗读需要先填写火山引擎豆包 3.0 的 API Key，请到「设置 · 朗读」里填写。」，再目录为空则不新增错误条、不发请求）；「打开设置」改为直达设置 · 朗读二级面板。
- 修改 `ViewModels/Messages.cs`、`ViewModels/ShellViewModel.cs`、`ViewModels/Settings/SettingsViewModel.cs`：`OpenDrawer` 支持可选的设置二级页参数（`"voice"`），打开设置 · 朗读时调用 `VoicePanel.Reload()` 并触发 `EnsureDoubaoCatalogFreshAsync()`。
- 修改 `App.xaml.cs` / `Diagnostics/UiProbe.cs`：探针模式给 `SpeechSettingsStore` 注入确定性的假 `ListSpeakers`（不发真实网络请求），新增 `diag-voice.txt` 断言（平台切换、分隔线可见性与对齐、豆包目录状态卡与默认音色禁用态、单档选择器说明与搜索、切回腾讯云恢复）；`diag-tts.txt` 补豆包角标与常驻提示条检查；同步检查截图。
- 文档：`CHANGELOG.md` [Unreleased]、`docs/conventions.md`（§11 补豆包目录状态与扩展点、平台分区键）、`docs/product.md`、`docs/design/ui-spec.md`（v2.8 实现状态）、`docs/project-status.md`、本工作项状态与验收清单。

### 新增 / 修改的状态与设置键（定稿）

| 设置 | 键 | 说明 |
| --- | --- | --- |
| 语音平台 | `reader.tts_provider` | 已有键；值为 `tencent-supernatural-2.0`（默认）或 `doubao-seed-tts-3.0` |
| 豆包 API Key | `secret.doubao_api_key` | DPAPI 密文；合成 `X-Api-Key` |
| 火山引擎 AccessKey | `secret.volc_access_key` | DPAPI 密文；`ListSpeakers` 签名 |
| 火山引擎 Secret Key | `secret.volc_secret_key` | DPAPI 密文；`ListSpeakers` 签名 |
| 豆包目录缓存 | `tts.doubao.voices.cache` | JSON 字符串：`fetchedAt`（UTC）+ 音色数组；24 小时过期 |
| 豆包默认音色 | `tts.doubao.voice.narrator` / `.male` / `.female` | 独立于腾讯云 `tts.voice.*` |
| 固定角色（豆包） | `tts.roles.fixed.doubao.{bookId}` | 独立于腾讯云 `tts.roles.fixed.{bookId}` |

- 豆包目录状态机：`Unconfigured`（未填 AK/SK）/ `Idle`（已填未拉取）/ `Loading`（区分有无旧缓存）/ `Ready`（含 0 个音色的空结果）/ `Failed`（区分有无旧缓存）；由 `DoubaoVoiceDirectory` 持有，`SpeechSettingsStore` 暴露给视图模型。
- 事件：`SpeechSettingsStore.CatalogChanged`（切换平台或豆包目录更新）、`DoubaoVoiceDirectory.Changed`；`TierChanged` 仅腾讯云切档时触发。

### 如何保持现有行为不变

- 缺省平台仍为腾讯云：`reader.tts_provider` 缺失 / 为空 / 未知值均落回 `tencent-supernatural-2.0`；腾讯云的目录、档位、默认音色、固定角色、密钥、缓存键、选择器与朗读文案保持原样（`Catalog` 的 `ProviderShortName` 对腾讯云为「腾讯云」，角标仍是「腾讯云 · 24k」）。
- `SpeechServices`、`CloudSpeechService`、`VoiceCatalog` 的消费方（`SpeechScriptBuilder` / `RoleVoiceAssigner`）不加平台分支：豆包通过单档目录 + 空目录守卫接入既有链路；音频缓存键仍为 `audio|{平台Id}|{voiceId}|{speed}|{text}[|emotion:…]`，两平台天然隔离。
- 固定角色旧键 `tts.roles.fixed.{bookId}` 与旧映射迁移逻辑只服务腾讯云；切平台不删除、不改写另一平台的任何键与缓存。
- 新增 UI 全部复用现有语义令牌与控件样式（`SegRadio`、`PrimaryButton`、`SoftButton`、输入框样式），不改颜色与主题。

### 新增自动化测试

- `InkReader.Speech.Tests`：`DoubaoProviderTests`（请求体字段、语速映射、纯文本不发送情感 / 指令且 `enable_inline_tag=false`、情感扩展点行为、分块半行 / 多行 JSONL、多段 `audio` 拼接、`final` 结束、流中途 `error`、缺 `final` 的流中断、非 2xx JSON / 纯文本、全部错误码与 HTTP 状态映射、空文本 / 超长 / 未配置 / 非法音色本地拦截、不泄露 API Key）；`VolcSpeakerClientTests`（签名固定向量与头、翻页直至 Total、`zh` 精确筛选与三类场景、场景排序与接口内顺序、名称去「 3.0」、描述与年龄映射、`少年/少女` 解析、错误映射）；`DoubaoVoiceCatalogTests`（单档定义、默认三项及缺失回落、空目录不抛异常与显示名「未选择」、说明文案）。
- `InkReader.App.Tests`：`SpeechSettingsTests` 增补（新键 DPAPI 往返与掩码、平台切换持久化与 `CatalogChanged`、平台隔离的默认音色与固定角色、豆包空目录守卫、缓存键含平台 Id、`CreateServices` 返回豆包 provider）；`DoubaoDirectoryTests`（缓存读写、24 小时过期与不重复拉取、强制刷新、失败无缓存 / 保留旧缓存、空结果覆盖缓存、并发去重、凭据缺失不请求）；`VoiceSettingsDoubaoTests`（平台切换提示与文案、凭据校验 toast 与输入保留、目录六态文案与按钮状态、单档说明、默认音色四种提示与禁用态、选择器随平台刷新）；`VoicePickerTests` 增补（单档无胶囊、说明行、空态无「在全部档位里搜」、搜「角色扮演」）；`ReaderSpeechDoubaoTests`（缺 API Key 文案、目录为空常驻提示条且开始朗读不发请求 / 不新增错误条、角色行 toast、目录恢复后隐藏、角标「豆包 3.0 · 24k」、「打开设置」直达朗读二级）。

### 手工验收

- 按本工作项 `UI 设计 §7` 的 11 条步骤执行；真实 Key 相关（验收标准 7：`multi_*` 与 `ICL_*` 各选一个试听）由用户验收时在真实账号下完成，不写入自动化测试。自动化验证以 `bash tools/verify.sh` 四关全绿及探针 `diag-voice.txt` / `diag-tts.txt` 新增断言为准。

### 风险

- `ICL_*` 音色（291 个中 217 个）在 3.0 流式接口的可用性待真实 Key 实测；若个别音色不可用，接口按其错误码提示（`BadRequest` / `Auth` 等），不崩溃。
- `ListSpeakers` 签名细节（CanonicalQueryString 排序 / RFC3986 编码、签入头集合、payload 哈希）若与线上不一致会统一返回鉴权失败；用固定向量测试锁算法，并在真实 Key 验收时确认目录拉取成功。
- 3.0 只有流式接口，必须读到 `final` 才算完整音频；流中断按 `Network` 报错并允许重试；超时由 `HttpClient.Timeout` 兜底。
- `VoiceCatalog` 允许空目录后，所有消费方（分配器、构建器、视图模型）都要能处理空目录；用空目录守卫测试与探针覆盖。
- 豆包忽略情感但缓存键仍按有效情感区分（为后续情感支持保留正确性），同一句话不同情感的音频可能重复合成一次，属可接受成本。

## 实现结果

### 新增与改动

| 位置 | 内容 |
|---|---|
| `src/InkReader.Speech/Doubao/DoubaoVoiceCatalog.cs` | 平台常量（`doubao-seed-tts-3.0` / 「火山引擎 · 豆包 3.0」/ 短名「豆包 3.0」）、单档 `3.0` 与计价说明、默认三项（擎苍 / 悬疑解说 / 温柔淑女）及缺失时按性别回落；`Create` 允许空目录 |
| `src/InkReader.Speech/Doubao/DoubaoSeedTtsOptions.cs`、`DoubaoSpeechSpeed.cs` | 合成选项（默认 `voice.cn-beijing.volces.com`、`doubao-seed-tts-3.0`、mp3 / 24000 / 64000）；界面 −10～10 刻度映射 `voice_settings.speed`（`2^(刻度/10)`，`AwayFromZero` 保留两位：−10→0.50、0→1.00、+10→2.00） |
| `src/InkReader.Speech/Doubao/DoubaoRequestBuilder.cs` | **对白情感的唯一扩展点**：virtual `BuildText`（本期原样）、`BuildVoiceSettings`（本期只写 `speed`）、`EnableInlineTag`（本期 `false`）、`BuildPayload` |
| `src/InkReader.Speech/Doubao/DoubaoSeedTtsProvider.cs` | 单向流式合成：`POST /api/v3/text-to-speech/{voice_id}/streaming`、`X-Api-Key`、`X-Request-Id`；`StreamReader.ReadLineAsync` 逐行解析 JSONL（`ready` / `audio` base64 / `alignment` / `final` / `error`），音频片段按序解码拼接；只认 `final.is_final` 且 `reason = TTS_STREAM_FINAL_REASON_CLOSED` 为完整，缺 `final` 按 `Network` 报错；错误码按 `code / type / HTTP 状态` 映射到 `SpeechErrorKind`（文案以句号结尾，不泄露密钥） |
| `src/InkReader.Speech/Doubao/VolcOpenApiSigner.cs` | OpenAPI HMAC-SHA256 V4 签名（`X-Date`、`X-Content-Sha256`、`Authorization`；生产签 `host;x-content-sha256;x-date`，密钥派生用原始字节）；计时器可注入，用官方计费接口固定向量锁回归 |
| `src/InkReader.Speech/Doubao/VolcSpeakerClient.cs` | `ListSpeakers`（`Version=2025-05-20`、`speech_saas_prod` / `cn-beijing`、`ResourceIDs=["seed-tts-3.0"]`、`Limit=100`、从 1 翻页至 `Total` / 空页，50 页上限）；本地筛选 `Languages` 含精确 `zh` 且 `Categories` 命中「有声阅读 / 通用场景 / 角色扮演」；排序 有声阅读 → 通用场景 → 角色扮演（同场景保留接口顺序）；名称去尾部「 3.0」；描述 `场景 · 性别 · 年龄`；HTTP / API 错误映射（401 / 403 → `Auth` 文案无句号，目录失败原因不带句号） |
| `src/InkReader.Speech/Abstractions/VoiceCatalog.cs`、`ITextAnalysisProvider.cs` | 允许空音色；新增 `ProviderShortName`；单档平台保留档位定义但 `HasTierSelector=false`（不显示分段 / 胶囊、描述不带档位短名）；`DefaultFor(gender, tierId)` 预设不在目录时回落，空目录返回空串；`VoicesIn` / `NameOf` / `Coerce` 空目录安全；`AgeGroups.Parse` 补「少年/少女」→ `Teen` |
| `src/InkReader.App/Services/SettingsStore.cs` | 新增 7 个键与 `Values` 字段：`secret.doubao_api_key`、`secret.volc_access_key`、`secret.volc_secret_key`、`tts.doubao.voices.cache`、`tts.doubao.voice.narrator / .male / .female`；`RoleFixedDoubaoKey(bookId)` |
| `src/InkReader.App/Services/Speech/DoubaoVoiceDirectory.cs`（新） | 目录缓存与状态机：`Unconfigured / Idle / Loading / Ready / Failed`，缓存 JSON（`version`、`fetchedAt` UTC、音色数组），24 小时过期；失败保留旧缓存并记 `FailureMessage`；空结果覆盖为空目录；并发共享同一拉取任务；拉取函数、时钟、落盘可注入 |
| `src/InkReader.App/Services/Speech/SpeechSettingsStore.cs` | `Catalog` 按当前平台返回；`CatalogChanged` / `ProviderChanged`；`SetProviderAsync`（只认两个平台 Id、持久化 `reader.tts_provider`、切豆包且需刷新时触发自动拉取，`PendingDoubaoRefresh` 供等待）；豆包凭据三项与掩码、`SetDoubaoSecretAsync`（只更新非空项，成对 AK/SK 保存后强制刷新）；`RefreshDoubaoCatalogAsync` / `EnsureDoubaoCatalogFreshAsync`；默认音色与固定角色按平台分区（腾讯云旧键与迁移不变，豆包独立键不迁移）；`CreateServices` 豆包平台创建 `DoubaoSeedTtsProvider`（API Key + 当前目录），分析服务与 `FileSpeechCache` 不变 |
| `src/InkReader.App/ViewModels/Settings/VoiceSettingsViewModel.cs`、`Views/settings/VoicePanelView.xaml(.cs)` | 语音平台二选一（点击即切并 toast）、平台说明、两套凭据区互斥（3 个只写 `PasswordBox` + 掩码行，输入经 `PasswordChanged` 进 VM，保存成功由 `Saved` 事件清空全部密钥框）、豆包成对校验、目录状态卡（六态 + Idle，属性由 `BuildDirectoryCard()` 一处产出）、单档说明行（空目录为「未获取音色列表 · …」）、默认音色 `IsEnabled` 与三态说明、3 条 `PanelDivider`（1px `Ink.Border`、`6,12,6,12`、`Focusable=False`、`IsHitTestVisible=False`、`SnapsToDevicePixels=True`；线 1 / 3 在 `CloudBlock` 内、线 2 在两平台都显示） |
| `src/InkReader.App/ViewModels/Speech/VoicePickerViewModel.cs`、`Views/VoicePickerView.xaml` | 目录改为 `Func<VoiceCatalog>` 按需读取（`OnCatalogChanged` 在展开中重建 / 收起时只通知派生属性）；`HasTierFilter` 仅多档；新增 `ShowTierSummary`（有档位就显示，单档也有说明行且可搜）；`TierSummary` 单档为 `档位全名 · N 个音色 · 单价`；空态文案「没有匹配的音色」、单档平台 `CanSearchAllTiers=false` |
| `src/InkReader.App/ViewModels/Speech/SpeechPanelViewModel.cs` | `Catalog` 按需读取；`ProviderBadge` 用 `ProviderShortName`（「豆包 3.0 · 24k」）；`OpenRolePicker` 目录为空只 toast 不进子页；`OnCatalogChanged()` 收起子页并刷新角标与角色行音色名 |
| `src/InkReader.App/ViewModels/Messages.cs`、`ShellViewModel.cs`、`SettingsViewModel.cs` | `OpenDrawer(DrawerTab Tab, string? SettingsPage = null)`；`settingsPage == "voice"` 时切页签后 `OpenVoicePanel()`（Reload + 显示二级页 + `EnsureDoubaoCatalogFreshAsync()`）；朗读页签与设置面板的所有「打开设置」都直达「设置 · 朗读」 |
| `src/InkReader.App/ViewModels/ReaderViewModel.cs`、`Views/SpeechPanelView.xaml` | 常驻目录提示条（`ShowCatalogMissing` = AI 分角色 + 豆包 + 目录为空，`CatalogMissingText` +「打开设置」）；开始朗读前置校验：豆包先 `HasDoubaoApiKey`（错误文案「AI 分角色朗读需要先填写火山引擎豆包 3.0 的 API Key，请到「设置 · 朗读」里填写。」），再目录为空（清错误、不发请求、不加第二条提示）；`OnCatalogChanged` 同步提示条、朗读页签与当前句音色名；`StopTts` 竞态修复（见下） |
| `src/InkReader.App/App.xaml.cs`、`Diagnostics/UiProbe.cs` | 探针模式给 `SpeechSettingsStore` 注入确定性假 `ListSpeakers`（`CreateSpeechSettings`：可替换的 `DoubaoFetch` + 固定时钟 `2026-12-16 15:05 UTC`），不发真实网络请求也不碰正式库与缓存；`DumpTtsPanelAsync` 追加 ⑨–⑫（豆包未获取态角标 / 常驻提示条 / 缺 API Key 错误条 / 角色行 toast / 「打开设置」直达朗读二级）；`DumpVoiceSettingsAsync` 追加 ⑨–⑳（未配置卡、分隔线几何、成对校验与密码框联动、保存并自动拉取、拉取中保留旧缓存、刷新成功 toast、失败保留旧缓存（`SpeechException` 注入）、重试成功、单档选择器与搜索 / 空态、选中写库、切回腾讯云恢复）；新增 `DumpDoubaoTtsAsync` ⑬–⑯（目录就绪态角标 / 提示条隐藏 / 角色行名、选择子页单档形态、场景搜索与空态、选定即生效）；截图 `14f-drawer-tts-doubao-missing.png`、`14g-drawer-tts-doubao.png`、`14h-drawer-tts-doubao-pick.png`、`15h-settings-voice-doubao.png`、`15i-settings-voice-doubao-ready.png`、`15j-settings-voice-doubao-picker.png`、`15k-settings-voice-doubao-fail.png` |
| 测试 | Speech 新增 `DoubaoProviderTests` / `DoubaoVoiceCatalogTests` / `VolcSpeakerClientTests`（Speech 共 206 条）；App 新增 `DoubaoDirectoryTests` / `VoiceSettingsDoubaoTests`（9 条）/ `ReaderSpeechDoubaoTests`（3 条），`SpeechSettingsTests` / `VoicePickerTests` 增补（App 共 248 条） |
| 附带修复 | `ReaderViewModel.StopTts` 在「刚开始朗读立刻停止」时偶尔没调用播放器 `Stop()`：原顺序先 `Cancel()` CTS 再读 `_cloud`，取消会让播放循环立即走到 `finally` 把 `_cloud` 置空，随后读到 `null` 跳过 `cloud.Stop()`（`ReaderSpeechTests.朗读开始后顶栏按钮可以再次点击停止` 偶发失败）。改为**先摘下 `_cloud` 引用再取消 CTS**，连续 5 次运行该测试类均通过 |

### 与设计 / 计划的差异（口径补齐，不改变已确认的用户可见行为）

- 目录状态卡的 `Idle` 态（已填成对 AccessKey / SecretKey、还没有缓存、尚未拉取）单独给一行：主行「音色列表未获取」（`--text2`）、次行「点击「刷新」获取音色列表」、右侧「刷新」可用；设计表只列了「未填 / 拉取中 / 已获取 / 失败 / 空结果」，此态与「未填」区分，避免已填密钥时找不到刷新入口。
- 豆包保存时先做成对校验、再写库：校验失败时不仅不保存豆包凭据，也不写 AI 服务字段、不清空任何输入；腾讯云保持原有顺序（先存 AI 服务再校验密钥）。
- 豆包目录拉取失败（`Failed`）且无可用音色时，默认音色说明使用「音色列表未获取：填写 AccessKey 与 SecretKey 并保存后会自动拉取。」；只有 `Ready` 且 0 个音色才用「音色列表为空…」文案。
- 默认音色的禁用同时拦在视图模型命令入口（`ToggleDefaultVoicePicker` 检查 `slot.IsEnabled`），不只靠视觉禁用；目录为空时若选择器已展开会先收起。
- 「豆包 + 缺 API Key + 目录也为空」时，点开始朗读会出现错误提示条（缺 API Key），常驻目录提示条仍在下方：「不新增第二条提示」指不因目录为空再弹一条目录错误；两者同时可见是设计两条规则（§F）叠加的结果。
- 分隔线几何断言以「请求高度 `Height == 1`、实测高度受窗口 `UseLayoutRounding` 取整到物理像素（150% 缩放下为 2 物理像素 ≈ 1.33 DIP）」为口径，其余边距 / 宽度 / 横向位置 / 命中属性精确比对。
- 豆包凭据保存成功后由视图代码后置监听 `Saved` 事件清空六个密码框（含腾讯云与 AI 密钥框，沿用「保存成功清空全部密钥输入框」）；校验失败（成对缺失 / 腾讯云校验失败）时密码框里的输入保留。

### 自动化验证结果（2026-12-17）

- `bash tools/verify.sh` 四关全绿：编译 **0 警告 0 错误**；架构规则通过（`MainWindow.xaml.cs` 123 行，上限 150）；**554 个测试全部通过**（Core 84、Data 16、Speech 206、App 248）；探针 11 个诊断文件齐全、无 `FAIL`、无 `probe-error.txt`，正式数据库与正式 `speech-cache` 未被修改。
- `diag-voice.txt` ①–⑳ 全 OK：①–⑧ 腾讯云既有断言不变；⑨ 豆包未配置（平台 / 凭据区互换 / 目录卡「音色列表未获取」/ 默认音色三行禁用 / 分段隐藏 / 单档说明 / toast）；⑩ 分隔线几何（3 条高 1（请求）、宽 277、X=6、边距 6,12,6,12、不可聚焦不命中）；⑪ 成对校验（输入联动 / 拒绝保存 / 保留输入 / toast）；⑫ 保存并拉取（三项掩码 `****0001 / ****0001 / ****0002`、密码框清空、`Ready`「已获取 12 个音色」「12-16 23:05 更新 · 中文 · 有声阅读 / 通用场景 / 角色扮演」、默认行 擎苍 / 悬疑解说 / 温柔淑女、单档说明、toast）；⑬ 拉取中保留旧缓存（「正在更新音色列表…」/「仍可用 12-16 23:05 的 12 个音色」/ 按钮禁用）；⑭ 手动刷新成功 toast；⑮ 失败保留旧缓存（「音色列表更新失败：AccessKey 或 SecretKey 无效」/ `DirectoryIsError` / 按钮「重试」/ 音色仍 12）；⑯ 重试成功；⑰ 单档选择器（胶囊 0 / 胶囊行 Collapsed / 说明行 Visible「豆包 3.0 · 12 个音色 · 约 1.47 元/万字符」/ 12 项顺序 / 描述「有声阅读 · 男 · 中年」/ 列表高 240）；⑱ 搜索（角色扮演命中 四郎 / 小何 / 老周 / 阿嬷 / 星野；空态「没有匹配的音色」且无跨档搜索按钮）；⑲ 选中默认音色（云舒写库 / 收起 / toast）；⑳ 切回腾讯云（四档、说明「23 个音色 · 约 2.5 元/万字…」、默认行 云大渊 / 云大围 / 云小团、豆包卡 Collapsed、三条分隔线仍可见、toast）。
- `diag-tts.txt` ①–⑯ 全 OK：①–⑧ 腾讯云既有断言不变；⑨ 豆包目录未获取（角标「豆包 3.0 · 24k」、常驻提示条与「打开设置」）；⑩ 缺 API Key 错误条（文案与按钮、不启动播放）；⑪ 目录为空点角色行只 toast「音色列表未获取，请先到「设置 · 朗读」刷新音色列表」且不进子页；⑫ 「打开设置」直达设置 · 朗读（凭据区与目录卡可见）；⑬ 目录就绪态（提示条 Collapsed、旁白「擎苍」、临时行「温柔淑女 · 女声」）；⑭ 豆包选择子页（无胶囊、说明行 Visible、12 项、当前 1 个、列表高 240）；⑮ 搜索与空态；⑯ 选定音色「林晚 → 小何 · 下一句生效」。
- 截图：`14f-drawer-tts-doubao-missing.png`、`14g-drawer-tts-doubao.png`、`14h-drawer-tts-doubao-pick.png`、`15h-settings-voice-doubao.png`、`15i-settings-voice-doubao-ready.png`、`15j-settings-voice-doubao-picker.png`、`15k-settings-voice-doubao-fail.png`；既有 `15c-settings-voice-night.png` 仍为腾讯云夜间态，未受影响。

## 用户验收步骤

### 验收环境

- Windows 10 / 11，窗口 1180 × 760（系统缩放 150% 亦可）；
- **豆包平台**：火山引擎 API Key（Seed TTS 3.0 合成）+ AccessKey / SecretKey（已开通语音合成，可调 `ListSpeakers`）；
- **腾讯云平台**（复验切回与隔离）：已开通的 SecretId / SecretKey；
- 可选：一个 OpenAI 兼容的 AI 服务密钥（混元 / DeepSeek / Kimi，用于分角色分析）；
- 测试书：含对白的 TXT（可用 `artifacts/verify/testdata` 的探针样书或任意网文）；
- 自动化项（验收标准 11）已由 `bash tools/verify.sh` 覆盖，无需手工执行。

### 场景 A：切换语音平台并持久化（验收标准 1）

1. 打开抽屉 → 设置 → 朗读 → 点「AI 分角色」；
2. 在「在线服务」中找到「语音平台」分段：预期左项「腾讯云」选中，右侧说明「四档音色，按档位计价；需要腾讯云语音合成密钥。」，凭据区是腾讯云的 SecretId / SecretKey；
3. 点「火山引擎 · 豆包 3.0」：预期底部提示「语音平台：火山引擎 · 豆包 3.0」；说明变为「单档 3.0 音色，运行时从官方接口拉取音色目录；按输入字符计费。」；凭据区换成 API Key / AccessKey / SecretKey 三项；目录状态卡显示「音色列表未获取」（次行「填写 AccessKey 与 SecretKey 并保存后自动拉取」、无按钮）；「音色档位」只剩一行「未获取音色列表 · 约 1.47 元/万字符（30 万字的书约 88 元）· 按输入字符计费，汉字 1 字 = 2 计费字符」；默认音色三行显示「未选择」且变淡、点击无反应；
4. 直接关闭程序再打开，进入设置 → 朗读：预期仍停在豆包平台（凭据区为豆包三项、平台说明为豆包文案）。

### 场景 B：豆包凭据保存与校验（验收标准 2）

1. 在豆包凭据区只填 API Key 与 AccessKey，点「保存在线服务」：预期 toast「火山引擎的 AccessKey 与 SecretKey 需要一起填写」；三项输入框内容保留（未被清空）；掩码行仍为「未填写」；
2. 补填 SecretKey 后点「保存在线服务」：预期三个输入框清空；三行分别显示「已保存 · ****末四位」；toast「在线朗读设置已保存」；
3. 只填 API Key 点保存：预期可单独保存（提示保存成功），AccessKey / SecretKey 不被清掉；
4. 关闭重开程序：预期三行掩码仍在；界面、日志、错误提示里都看不到明文密钥。

### 场景 C：目录自动拉取、状态卡与刷新（验收标准 3、4）

1. 保存成对的 AccessKey / SecretKey 后：预期状态卡先显示「正在获取音色列表…」，随后变为「已获取 291 个音色」，次行「MM-dd HH:mm 更新 · 中文 · 有声阅读 / 通用场景 / 角色扮演」；档位说明变为「291 个音色 · 约 1.47 元/万字符（30 万字的书约 88 元）· 按输入字符计费，汉字 1 字 = 2 计费字符」；默认音色三行变为 擎苍 / 悬疑解说 / 温柔淑女；
2. 24 小时内关闭重开设置：预期直接显示「已获取 291 个音色」，不再转圈、无新请求（可看日志或秒开）；
3. 点状态卡右侧「刷新」：预期短暂显示「正在更新音色列表…」+「仍可用 … 的 291 个音色」、按钮禁用，完成后 toast「音色列表已更新：291 个音色」；
4. 断网点「刷新」：预期标题「音色列表更新失败：网络无法连接，请检查网络后重试」（红色），次行「仍使用 … 的 291 个音色」，按钮变「重试」，默认音色仍可用；恢复网络点「重试」回到已获取并 toast；
5. 把 AccessKey / SecretKey 改成错误的成对值并保存：预期状态卡「音色列表获取失败：AccessKey 或 SecretKey 无效」+「请检查密钥后重试」+「重试」；不崩溃；
6. （可选）把账号下可访问的音色清空或换一个无音色的资源无法手工构造，空结果态以自动化测试为准。

### 场景 D：默认音色与音色选择器（验收标准 6）

1. 在「默认音色」点「旁白」行：预期展开与朗读页签同一个选择器，但**没有档位胶囊行**，顶部说明行「豆包 3.0 · 291 个音色 · 约 1.47 元/万字符」；列表高固定 240，每项第一行是音色名（如 `擎苍`、`四郎`，不带「 3.0」后缀）、第二行是「场景 · 性别 · 年龄」（如 `有声阅读 · 男 · 中年`、`角色扮演 · 男 · 青年`），顺序为有声阅读 → 通用场景 → 角色扮演；当前音色只有一行标「当前」；
2. 在搜索框输入「角色扮演」：预期只剩角色扮演类音色（共 178 个）；输入不存在的词：空态显示「没有匹配的音色」，**没有**「在全部档位里搜」按钮；
3. 清空搜索，点某个音色的「试听」：预期出声（若正在朗读会先停）；选定一个音色：预期选择器收起，行上名字更新并 toast「旁白默认音色：××」；
4. 切到腾讯云再切回豆包：预期豆包三行仍显示刚才选定的旁白音色，腾讯云三行保持原样。

### 场景 E：豆包朗读与朗读页签（验收标准 6）

1. 确认豆包 API Key、目录（已获取 291 个音色）与 AI 服务（可选）就绪，打开一本含对白的书，点顶栏喇叭；
2. 预期：抽屉自动打开并停在「朗读」页签；状态行右侧角标「豆包 3.0 · 24k」；分析后开始出声，卡片显示角色名、音色名与本句预览；
3. 在朗读页签点某个角色行：预期进入音色选择子页，选择器同样是单档形态（无胶囊、说明行「豆包 3.0 · 291 个音色 · 约 1.47 元/万字符」），选定后自动返回；角色行音色名不带档位后缀；
4. 试听任一音色正常出声；停止朗读后无残留声音。

### 场景 F：目录为空 / 缺 API Key 的守卫（验收标准 5）

1. （准备）保持豆包平台但不要填 AccessKey / SecretKey（或换一台干净环境只切平台）并切到「AI 分角色」；
2. 打开朗读页签：预期状态行角标「豆包 3.0 · 24k」；状态行下方常驻提示条「音色列表未获取：请先到「设置 · 朗读 › 在线服务」填写火山引擎 AccessKey 与 SecretKey 并刷新音色列表。」带「打开设置」；默认音色三行在设置里为「未选择」且不可展开；
3. 点「开始朗读」：预期不开始播放、不出现第二条目录提示；若 API Key 也未填，出现现有错误条「AI 分角色朗读需要先填写火山引擎豆包 3.0 的 API Key，请到「设置 · 朗读」里填写。」+「打开设置」，常驻提示条仍在；
4. 只填 API Key 并保存（不填 AK/SK）后再点「开始朗读」：预期既不报错也不开始播放，只保留常驻目录提示条；
5. 点角色行（若已有角色）或列表里的音色入口：预期只 toast「音色列表未获取，请先到「设置 · 朗读」刷新音色列表」，不进入子页；
6. 点「打开设置」：预期直接打开「设置 · 朗读」二级面板（不是设置首页）；
7. 填好 AccessKey / SecretKey 刷新目录后回到朗读页签：预期提示条消失，可正常开始朗读。

### 场景 G：真实 Key 试听 `multi_*` 与 `ICL_*`（验收标准 7，需真实凭证）

1. 在豆包目录就绪后，在设置 · 朗读的默认音色选择器里搜索一个 `multi_` 开头的音色（如 `擎苍`），点「试听」：记录是否出声；
2. 再搜索一个 `ICL_` 开头的音色（如某个角色扮演类音色），点「试听」：记录是否出声；
3. 预期：主流 `multi_*` 音色能正常出声；`ICL_*` 若接口接受也应出声，若个别音色不可用，界面给出可读错误提示且不崩溃；
4. 把两个音色的试听结果（能否出声、报了什么错）反馈给 Agent，记入本工作项的验收记录。同时确认场景 C 中 `ListSpeakers` 真实签名拉取成功（不是 401）。

### 场景 H：平台隔离与切回腾讯云（验收标准 9）

1. 先配置好腾讯云（SecretId / SecretKey、档位、默认音色可与默认不同、给某个角色设一个固定角色并设过音色），听一段确认可用；
2. 切到豆包，完成凭据、目录与朗读；在豆包下给某个角色设一个固定角色（可与腾讯云不同）；
3. 切回「腾讯云」：预期四档分段、腾讯云凭据掩码、默认音色三行、朗读页签里只显示腾讯云的固定角色、朗读与试听照旧；档位与默认音色保持切走前的选择；
4. 再切回「火山引擎 · 豆包 3.0」：预期豆包凭据掩码、目录状态（已获取 291 个音色）、默认音色与豆包自己的固定角色都在；
5. 预期豆包与腾讯云下同一个角色名可以各自使用不同音色，互不覆盖。

### 场景 I：缓存隔离（验收标准 10）

1. 用腾讯云朗读同一章的前几句，确认出声；
2. 切到豆包，用豆包朗读同一章同样的句子，确认出声且音色是豆包音色（不会直接播腾讯云的缓存音频、报错）；
3. 切回腾讯云再读同一段：预期仍正常出声；`%LOCALAPPDATA%\InkReader\speech-cache` 中两种平台的缓存文件同时存在、互不覆盖。

### 场景 J：错误提示（验收标准 8）

1. 把豆包 API Key 改成错误值并保存，在有目录的情况下点「开始朗读」：预期错误提示条给出可读原因（认证类，如「API Key 无效…」）与「打开设置」，不崩溃；改回正确 Key 后重试成功；
2. 断网点「开始朗读」：预期网络类错误 +「重试」；恢复网络后点重试能继续；
3. 用错误 AccessKey / SecretKey 刷新目录：预期状态卡显示可读原因（见场景 C-5），不显示堆栈、不含任何密钥；
4. （可选）把账号额度耗尽或触发限流时，错误提示分别对应额度 / 限流文案，不崩溃。

### 场景 K：设置 · 朗读的分隔线（设计补充）

1. 设置 · 朗读切「AI 分角色」并切到豆包平台，滚动查看整块面板：预期在「朗读方式说明」与「在线服务」之间、「已保存的 Key」与「语音平台」之间、「保存在线服务 / 目录状态卡」与「音色档位」之间各有 1 条 1px 浅色细线；线的左右两端与分组文字 / 输入框左右边缘齐平，不顶到抽屉两侧，上下留白均匀；三条线都不能获得键盘焦点、点击无线条本身反应；
2. 切回「腾讯云」：「已保存的 Key」与「语音平台」之间、以及在线服务上下两条线仍在；
3. 切「系统朗读」：预期在线服务整块收起，在线服务上下两条线（线 ①、③）一起消失；切回「AI 分角色」一起回来；
4. 四种主题（纸白 / 护眼 / 羊皮纸 / 夜间）下线条颜色跟随主题令牌（夜间不刺眼），无固定颜色。

### 场景 L：腾讯云回归（验收标准 9 与既有行为）

1. 切回腾讯云后按 CHG-20261214-01 的验收步骤抽查：四档档位与说明、默认音色与选择器（档位胶囊 5 个）、角色自动分配、固定 / 临时角色与音色选择子页、试听、云端朗读与错误提示均与之前一致；
2. 朗读页签的错误提示条「打开设置」与「保存」按钮行为正常；系统朗读仍正常（不打开朗读页签）。

### 场景 W：换章后的角色分析（BUG-15 复验）

1. 确认 AI 分角色与 AI 服务密钥正常；打开一本多章的书（如《凡人修仙传》），选中某章靠后的语句，右键「从这里开始听」。
2. 本章读完自动切到下一章：预期下一章按角色朗读，朗读页签角色列表出现该章角色（不再只有「旁白」）；因分析提示词版本升级（v5 → v6），旧章节首次会重新分析一次（状态行出现「正在分析本章…」），属正常。
3. 观察下一章播放：旁白只念旁白，不再出现「旁白把整章连台词念一遍、角色对白再念一遍」的情况。
4. 换另一章重复一次「从靠后的语句起读 → 切下一章」：预期同样正常；网络抖动导致分析失败时会自动重试（最多 3 次），仍失败才降级为旁白，且下次会重新分析。
5. 回归：朗读页签角色分组、改音色、固定 / 临时角色、试听与腾讯云平台朗读均与之前一致。

### 场景 X：重启后朗读页签状态与平台角标一致（BUG-16 复验）

1. 设置 · 朗读选「AI 分角色」并选好语音平台（腾讯云或火山引擎 · 豆包 3.0），确认凭证保存后退出应用。
2. 重新启动应用，打开一本书，切到朗读页签。
3. 预期：状态行左侧为「AI 分角色 · 未开始」，「开始朗读」按钮下方为云端说明「开始朗读后，这里会按旁白、固定角色与临时角色列出角色音色。」（已有角色时直接显示角色面板）；右侧角标显示当前平台（「腾讯云 · 24k」或「豆包 3.0 · 24k」）；不再出现「系统朗读（离线）」或「当前为系统朗读…」。
4. 切回「系统朗读」后重启：预期状态行仍为「系统朗读（离线）」，右侧不显示平台角标（系统朗读用本地系统音色，与云平台无关，BUG-18）；再切回「AI 分角色」并重启，确认立即恢复云端状态与平台角标。
5. 豆包平台且目录未获取时重启（AI 分角色）：预期状态行「AI 分角色 · 未开始」、角标「豆包 3.0 · 24k」，并显示常驻「音色列表未获取」提示条。

### 场景 Y：顶栏齿轮与朗读页签「打开设置」的去向（BUG-17 复验）

1. 打开任意一本书，点顶栏右侧的设置（齿轮）按钮：预期抽屉切到「设置」页签首页（显示主题、字号、行距、字体入口，没有返回箭头）。
2. 先在设置页签进入某个二级面板（如点「朗读」），再点顶栏齿轮：预期回到设置首页。
3. 朗读页签出现错误提示条（如未配置密钥点开始朗读）或常驻目录提示条（豆包 + 目录未获取）时，点提示条里的「打开设置」：预期直达「设置 · 朗读」二级面板（保留原行为）。
4. 切到其他页签再点齿轮：预期打开设置首页，不是上次停留的朗读二级面板。

### 场景 Z：系统朗读不显示平台角标（BUG-18 复验）

1. 设置 · 朗读选「系统朗读」，打开一本书并切到朗读页签。
2. 预期：状态行为「● 系统朗读（离线）」，右侧**不再显示**「腾讯云 · 24k」/「豆包 3.0 · 24k」等平台角标；按钮下方仍是系统朗读说明。
3. 切到「AI 分角色」（腾讯云或豆包平台）：预期右侧角标立即出现（「腾讯云 · 24k」或「豆包 3.0 · 24k」），状态行「AI 分角色 · 未开始」。
4. 再切回「系统朗读」：预期角标立即消失；重启应用后同样不显示。

## 缺陷记录

## BUG-15

**现象**（12-17 反馈）：手动选中一章靠后的语句「从这里开始听」，读完本章切到下一章时，下一章没有按预期分析出角色——朗读页签的角色列表只有「旁白」，整章都用旁白音色念；再往后一章的分析结果也不对（整章台词会被旁白先念一遍）。

复现：
1. 打开《凡人修仙传》第 897 章，选中靠后的语句，右键「从这里开始听」（AI 分角色、DeepSeek）；
2. 本章读完自动进入第 898 章，打开朗读页签看角色列表；
3. 继续进入第 899 章，观察朗读内容与角色列表。

实际：
第 898 章角色列表只有「旁白」，整章旁白朗读；第 899 章虽有角色，但一条旁白段里把整章台词也念了一遍。

期望：
下一章的分析与本章一样按角色分段，朗读页签显示该章角色，旁白只念旁白。

**原因**（用本机正式配置对第 898 / 899 章实测复现）：
1. 后续章节的分析请求带上了「已知角色：…」（上一章的角色名）。对第 898 章（上一章角色名在本章正文里一次都没出现）反复实测：带「已知角色」时 DeepSeek 每次都（11/11 次）把整章并成一条超长旁白，且经常漏掉闭合 `}` 输出坏 JSON；去掉后同一章一次就得到正常的分角色结果（8 角色 / 52 段 / 对白 27 段）。第 899 章带「已知角色」时也出现过塌缩。
2. `AnalyzeAsync` 的循环只在「结果全是旁白」时重试；`ParseWire` 抛出的解析失败（`Analysis` 类异常）直接跳出循环，`SpeechServices.GetScriptAsync` 静默降级成整章旁白且不写缓存——这是 10:28 第 898 章没有角色的直接原因（当时 `speech-cache/analysis` 里没有 898 的缓存，下一步的 899 反而写了一份）。
3. 退化校验只看「是不是全是旁白」：模型输出的「一条旁白吞掉整章 + 顺手分几句对白」JSON 合法、也有角色段，旧校验放行并写进缓存。10:29 写下的第 899 章分析缓存正是这样：旁白 2 条，最长一条 3062 字（全章非空白 3176 字），朗读时旁白把整章台词先念一遍、角色段再念一遍。

**修复**：
1. `OpenAiCompatibleAnalysisProvider.BuildUserContent`：「已知角色」只保留在本章正文里真的出现过的名字（原文里没有的名字不可能当说话人）；全部不出现时写「（暂无）」。
2. `AnalyzeAsync`：最多 3 次尝试；解析类失败（含坏 JSON、非 JSON 内容）与退化结果一样进入下一次尝试；重试请求不再带「已知角色」并追加覆盖「并成旁白 / JSON 不完整」的纠错说明；3 次都不合格才抛 `Analysis` 交给上层降级（仍不写缓存）。
3. 新增 `LooksCollapsed`：正文含成对引号对白时，若有一条旁白段覆盖全章非空白字符的 50% 以上，视为塌缩退化（不接受、不缓存、重试）；纯旁白章节不判。
4. 提示词版本 `openai-compatible:v5 → v6`：淘汰用户机上按旧校验写下的塌缩坏缓存（如 10:29 的第 899 章），旧章节各重新分析一次。

**验证**：
- `bash tools/verify.sh` 四关全绿：编译 0 警告；架构规则通过；**559 个测试全部通过**（Core 84、Data 16、Speech 210、App 249；Speech 新增 4 条：已知角色只留正文出现过的、非 JSON 重试且重试不带已知角色、单条旁白吞整章按退化重试、塌缩判定只针对含引号对白章节；原「连续两次全标旁白」改为 3 次；App 新增 1 条端到端回归「从章末角色句起读、下一章分析首次返回非 JSON 时重试后角色照常进入朗读面板」）；探针诊断无 `FAIL`、无 `probe-error.txt`，正式数据库与正式缓存未被修改（本次无界面改动）。
- 真实 DeepSeek 复测（用本机配置、不落缓存）：`AnalyzeAsync(第 898 章, 上一章角色名)` 1 次尝试成功（8 角色 / 52 段 / 对白 27 段，最大旁白占 21%）；`AnalyzeAsync(第 899 章, 累计角色名)` 1 次尝试成功（最大旁白占 24%）。

状态：已修复，用户已复验（12-17）

## BUG-16

**现象**（12-17 反馈）：启动应用后打开朗读页签，「开始朗读」按钮上方同时出现「系统朗读」与「腾讯云」两种文本——状态行左侧显示「系统朗读（离线）」，按钮下方是系统朗读说明，右侧角标却是「腾讯云 · 24k」；而设置里实际保存的是「AI 分角色」+ 腾讯云。

复现：
1. 设置 · 朗读选「AI 分角色」并选定语音平台（腾讯云或火山引擎 · 豆包 3.0），确认凭证已保存后退出应用；
2. 重新启动应用，打开一本书并切到朗读页签；
3. 观察状态行与「开始朗读」按钮下方说明、右侧平台角标。

实际：
状态行显示「系统朗读（离线）」，按钮下方显示「当前为系统朗读：整页使用一个系统音色。要按角色分音色，请在「设置 · 朗读」里切到 AI 分角色。」，右侧角标却显示当前云平台「腾讯云 · 24k」（豆包平台为「豆包 3.0 · 24k」）。

期望：
状态行显示「AI 分角色 · 未开始」，说明为云端说明，与右侧平台角标一致；朗读方式与语音平台都按库中保存的设置启动。

**原因**：
1. 启动顺序：`ShellViewModel` 构造时先创建 `SettingsViewModel` 与 `ReaderViewModel`，此时 `SpeechSettingsStore` 还是缺省值（`Mode = System`、平台腾讯云），`ReaderViewModel` 构造里只读一次 `Mode`，得到 `IsCloudMode = false`；
2. 随后 `InitializeAsync → SettingsViewModel.LoadAsync → SpeechSettingsStore.Load(values)` 把库里的「AI 分角色」与平台读进来，但 `Load` 直接改字段，没有对比前后值补发 `ModeChanged` / `CatalogChanged` / `ProviderChanged` / `TierChanged`；
3. 朗读页签角标 `ProviderBadge` 每次按需读取 `Catalog`，所以已经显示新平台；状态行 `SpeechStageText` 与「当前为系统朗读」说明依赖 `IsCloudMode`，仍停在缺省的 `false`，于是两种文本同时出现。

**修复**：
1. `SpeechSettingsStore.Load` 读入前记录旧的朗读方式、平台、档位与当前目录音色，读入完成后仅在值确实变化时补发 `ModeChanged` / `CatalogChanged` / `ProviderChanged` / `TierChanged`（音色列表按 `SequenceEqual` 比较，同一份设置重复读入不重复通知）；
2. `ReaderViewModel` 订阅的 `ModeChanged` 随之把 `IsCloudMode` 更新为库中的朗读方式，状态行、系统 / 云端说明与 `ShowCatalogMissing` 一并刷新；`ProviderBadge` 与目录相关界面同样得到通知。

**验证**：
- `bash tools/verify.sh` 四关全绿：编译 0 警告 0 错误；架构规则通过（`MainWindow.xaml.cs` 123 行）；**561 个测试全部通过**（Core 84、Data 16、Speech 210、App 251；App 新增 2 条回归：`SpeechSettingsStore.Load` 按前后差异补发方式 / 平台 / 目录 / 档位通知且重复读入不重复通知；按真实启动顺序先建阅读页后读入云端设置，朗读页签状态行显示「AI 分角色 · 未开始」且角标为「腾讯云 · 24k」）；探针诊断文件全部通过、无 `FAIL`、无 `probe-error.txt`，正式数据库与正式朗读缓存未被修改（本次无界面改动）。

状态：已修复，用户已复验（12-17）

## BUG-17

**现象**（12-17 反馈）：阅读页顶栏右侧的设置按钮（齿轮，`ReaderView.xaml` 第 172 行）点击后直接进入「设置 · 朗读」二级面板，而不是打开设置页签首页。

复现：
1. 打开任意一本书进入阅读页；
2. 点顶栏右侧的设置（齿轮）按钮；
3. 观察抽屉：落在「设置 · 朗读」二级面板（带返回箭头），而不是设置首页。

实际：
抽屉打开在设置页签的「朗读」二级面板。

期望：
抽屉打开在设置页签首页（主题、字号、行距、字体入口）；只有朗读页签提示条的「打开设置」才直达「设置 · 朗读」二级面板。

**原因**：
1. `ReaderViewModel.OpenSettings` 在接入豆包时被改成 `OpenDrawer(DrawerTab.Settings, "voice")`，以让朗读页签错误提示条与常驻目录提示条的「打开设置」直达朗读二级面板；
2. 顶栏齿轮与朗读页签提示条共用同一个 `OpenSettingsCommand`，齿轮也被一起带进二级面板；
3. `ShellViewModel.OpenDrawer` 只在切换页签时 `CloseSubPage()`，若当前已在设置页签（如已停在朗读二级）再点齿轮，`tab == _tab` 不会复位二级面板。

**修复**：
1. 拆分命令：`OpenSettingsCommand` → `OpenDrawer(DrawerTab.Settings)`（顶栏齿轮，设置首页）；新增 `OpenVoiceSettingsCommand` → `OpenDrawer(DrawerTab.Settings, "voice")`（仅朗读页签的两个提示条按钮，`SpeechPanelView.xaml` 绑定切换）；
2. `ShellViewModel.OpenDrawer`：进入设置页签且未带 `settingsPage = "voice"` 时一律 `CloseSubPage()` 回设置首页（已在朗读二级时点齿轮同样回首页）；只有带 `voice` 才 `OpenVoicePanel()`；
3. 同步探针 `diag-tts.txt` ⑫（先执行顶栏齿轮命令断言设置首页，再执行提示条「打开设置」命令断言朗读二级）与测试：`ReaderViewModelTests.DrawerCommands_RequestTheMatchingTab` 断言设置命令不带二级参数，新增 `OpenVoiceSettingsCommand_RequestsSettingsVoicePage`；`ReaderSpeechDoubaoTests` 验证提示条命令发 `(Settings,"voice")`、齿轮命令发 `(Settings)`，以及壳层 `OpenDrawer(Settings)` 从朗读二级回到设置首页。

**验证**：
- `bash tools/verify.sh` 四关全绿：编译 0 警告 0 错误；架构规则通过（`MainWindow.xaml.cs` 123 行）；**562 个测试全部通过**（Core 84、Data 16、Speech 210、App 252；App 新增 1 条）；探针诊断文件全部通过、无 `FAIL`、无 `probe-error.txt`（`diag-tts.txt` ⑫ 顶栏齿轮首页与提示条直达均 OK），正式数据库与正式朗读缓存未被修改。

状态：已修复，用户已复验（12-17）

## BUG-18

**现象**（12-17 反馈）：朗读页签在「系统朗读」时，状态行右侧仍显示云平台角标「豆包 3.0 · 24k」（腾讯云平台为「腾讯云 · 24k」）；系统本地 TTS 朗读与在线云平台无关，这个角标不应出现。

复现：
1. 设置 · 朗读切到「系统朗读」；
2. 打开任意一本书，切到朗读页签；
3. 观察状态行左侧「系统朗读（离线）」与右侧平台角标。

实际：
右侧显示当前所选平台的角标（截图中为「豆包 3.0 · 24k」）。

期望：
系统朗读时只显示「系统朗读（离线）」，右侧不显示平台角标；切到「AI 分角色」时角标才出现。

**原因**：
1. `ProviderBadge` 只按当前平台目录拼「平台短名 · 24k」，`SpeechPanelView.xaml` 的状态行右侧 `TextBlock` 始终可见，没有按朗读方式控制显隐；题述的 BUG-16 修复只保证了「AI 分角色」时状态行与角标一致，未处理主动切回系统朗读的情形。

**修复**：
1. `SpeechPanelViewModel` 新增 `ShowProviderBadge => _reader.IsCloudMode` 与 `OnModeChanged()`（通知 `ShowProviderBadge`）；
2. `ReaderViewModel.OnIsCloudModeChanged` 同步调用 `Speech.OnModeChanged()`，切换朗读方式 / 启动读入设置后角标显隐立即刷新；
3. `SpeechPanelView.xaml` 状态行右侧角标改名为 `SpeechProviderBadge`，`Visibility` 绑定 `Speech.ShowProviderBadge`（`Bool2Vis`）。

**验证**：
- `bash tools/verify.sh` 四关全绿：编译 0 警告 0 错误；架构规则通过；**562 个测试全部通过**（Core 84、Data 16、Speech 210、App 252；扩展 `ReaderSpeechTests` 3 条现有回归：缺省系统朗读角标隐藏、切云端出现且值正确、切回系统再次隐藏；启动读入云端设置与系统朗读不出现角标断言同步）；探针 `diag-tts.txt` ② 系统朗读时 `SpeechProviderBadge` 非 Visible、③ 切回 AI 分角色后 Visible；无 `FAIL`、无 `probe-error.txt`，正式数据库与正式朗读缓存未被修改。

状态：已修复，用户已复验（12-17）

## 验收记录

- 2026-12-17：用户确认「验证通过」，验收通过。代码与文档随 CHG-20261216-01 的提交进入 `work/CHG-20261216-01-tts-doubao` 分支，未合并 `main`。
- 2026-12-17（BUG-15 / BUG-16 / BUG-17）：验收通过后用户报告的三个问题，修复都落在本工作分支 `work/CHG-20261216-01-tts-doubao` 上（BUG-16 的修复还依赖本工作项对 `SpeechSettingsStore` 的豆包目录改造），已改归本工作项的「缺陷记录」；工作项从 `archive/` 移回 `active/`，状态改为「待用户验收」——BUG-15 已复验通过，待复验场景 X（BUG-16）与场景 Y（BUG-17）。
- 实现与自动化验证结果见上文「自动化验证结果（2026-12-17）」：`bash tools/verify.sh` 四关全部通过（554 个测试，探针诊断无 `FAIL`）；BUG-15 修复后 559 个测试通过，BUG-16 修复后 561 个测试通过，BUG-17 修复后 562 个测试通过。
- 2026-12-17（场景 X、Y）：用户确认 BUG-16、BUG-17 复验通过；本工作项全部验收通过，状态改为「已完成」并归档到 `docs/work-items/archive/`，分支 `work/CHG-20261216-01-tts-doubao` 尚未合并到 `main`。
- 2026-12-17（BUG-18）：归档后用户反馈「系统朗读时朗读页签仍显示云平台角标」；按缺陷流程将工作项从 `archive/` 移回 `active/`，状态改为「待用户验收」，待复验场景 Z（系统朗读隐藏角标、切回 AI 分角色恢复）。
- 2026-12-17（场景 Z）：用户确认 BUG-18 复验通过；本工作项全部验收完成，状态改为「已完成」并重新归档到 `docs/work-items/archive/`，代码与文档随 CHG-20261216-01 的提交进入 `work/CHG-20261216-01-tts-doubao` 分支，尚未合并 `main`。

#### 合并记录（12-17）

- 用户要求将 `work/CHG-20261216-01-tts-doubao` 快进合并到 `main`；本次只合并，不推送、不提升版本号、不打 tag。`main` 现包含火山引擎 · 豆包 3.0（Seed TTS 3.0）语音平台（规范 v2.8）与 BUG-15～BUG-18 修复。
