# CHG-20261223-01 目录规则与替换净化：正则规则库、全局与本书规则

状态：待用户验收

## 目标
把「章节 / 卷识别」和「非正文文本识别」都做成可查看、可编辑、可停用的正则规则库，拆成两个独立功能——**目录规则**（章节 / 卷识别）与**替换净化**（原「正文净化」，识别并替换 / 折叠作者说、请假条、卷后语、水印广告等非正文内容）；两个功能都按「全局规则 / 本书规则」分组管理，规则匹配结果可在目录、阅读页和搜索结果中直接观察。

## 包含
- 设置首页「更多设置」：「正文净化」改名为「替换净化」；新增「目录规则」入口
- 两个设置二级面板均使用「全局规则 | 本书规则」两页签：
  - 全局规则：对所有书籍生效（目录规则 = 内置 + 全局自建；替换净化 = 内置 + 全局自建）
  - 本书规则：仅对当前打开的书生效（目录规则 = 本书自建；替换净化 = 本书学习的水印 + 本书自建），**匹配时优先于全局规则**
- 目录规则功能：
  - 内置目录规则库（正则实现现有全部识别能力）：中文章节、同行卷章（卷前缀 + 章标题）、中文卷部、英文章节、特殊条目，默认全部启用，保持现有目录识别结果不变；可逐条停用 / 编辑 / 恢复默认
  - 自建目录规则：名称、类型（章节 / 卷）、整行正则、可选标题模板、适用范围（全部书籍 / 仅当前书）；新建、编辑、删除
  - 目录规则测试区：多行示例逐行识别，列出每行被识别为「章节 / 卷」后的显示标题；无效正则、匹配超时、标题模板无效给出错误并禁止保存
  - 规则行命中统计：当前书该规则识别出多少章 / 多少卷（来自当前章节索引）
  - 目录规则变化（开关、保存、删除、恢复默认）后，已打开的书在后台按新规则重建章节索引，保持原文阅读位置；目录、页眉、书签、进度、搜索随之更新
  - 章节索引缓存记录规则指纹：规则变化后旧缓存自动失效，不读到按旧规则建立的目录
- 替换净化功能（原正文净化能力保留并重构）：
  - 现有 7 条内置规则（水印 / 广告整行、导航行、行内域名、翻页残句、重复段落折叠、作者话折叠、标题求票与更新后缀）与首次确认流程、总开关、本书统计、候选水印、规则编辑、恢复默认全部保留
  - 内置「作者话折叠」规则的正则扩展：作者说 / 作者有话说、请假条、卷后语 / 卷尾语 / 卷末语、卷尾总结 / 月末总结 / 卷尾感言 / 完本感言 / 上架感言等非正文文本统一由该规则识别并折叠（仍为 7 条内置规则，不改变确认条数与统计口径）
  - 规则按「全局规则 / 本书规则」分组：全局自建规则存全局配置；本书自建规则存本书配置（不再以「适用范围」混存在全局配置里）；本书规则优先于全局规则执行
  - 旧版净化配置一次性兼容迁移到新存储键，用户已确认状态、自建规则、本书学习规则与忽略表不丢
- 共用规则基础：两侧规则编辑共用的正则校验（200ms 超时）、测试状态模型与面板样式（卡片、规则行、分段控件、按钮、输入框）
- 测试、界面走查探针与相关文档同步更新

## 不包含
- 联网规则包下载、规则导入导出、云同步
- 目录规则中增加「忽略行 / 排除行」规则类型（遇到内置规则误判可停用该内置规则或收紧其正则）
- 规则拖拽排序（顺序固定：本书规则按列表顺序 → 全局规则按「内置 → 自建」列表顺序）
- 手动编辑目录、合并 / 拆分章节、修改 TXT 原文件
- 改变阅读页折叠条外观、分页、搜索、朗读、点击区的既有交互模型
- 替换净化的删除文本重新展示（仍不提供「查看被删原文」入口）
- 替换净化新增内置规则条数（仍为 7 条）或新增候选学习类型

## 验收标准
- 设置首页「更多设置」出现「目录规则」入口；原「正文净化」入口改名为「替换净化」，副标题、待确认药丸与打开提示文案（`· 7 条替换净化规则待确认`）同步更新
- 进入「目录规则」面板：顶部为「全局规则 | 本书规则」两页签；全局页签内置 5 条规则默认全部启用；本书页签在打开书后显示当前书名，未打开书时显示「打开一本书后可配置本书规则」且不出现新建入口
- 不改任何目录规则时，既有测试书的目录（章节、卷分组、同行卷章、装饰符、重名与去重、标题空格归一）与改动前完全一致
- 在目录规则「全局规则 › 新建」创建章节规则（如 `^【(?<num>\d+)】(?<title>.+)$`，模板 `第${num}章 ${title}`）并保存：当前书含 `【1】起风` 这类行时按新规则识别为「第1章 起风」；换另一本书同样生效
- 在「本书规则 › 新建」创建的规则仅对当前书生效，切到另一本书不生效、不显示；同一行同时命中本书规则与全局规则时，按本书规则的识别结果与标题生效
- 停用目录内置规则「中文章节」后，只有 `第X章` 标题的书重新识别为无标题分章（全文 / 片段），恢复内置规则默认后目录恢复；编辑内置规则并保存后立即按新正则重新识别
- 目录规则编辑器测试区：输入多行示例后约 150ms 显示命中预览（逐行 `章节 · 标题` 或 `卷 · 标题`）与状态行「识别 N 行」/「没有匹配」；正则无效显示「正则表达式无效：…」、超时显示「匹配超时，请简化规则」、标题模板无法展开时显示错误，三种情况均隐藏预览且保存禁用；内置规则可「恢复此规则默认值」，自建规则可删除
- 打开书后修改任一目录规则：底部提示「正在重新识别目录…」，完成后提示「目录已更新：N 章 · M 卷」；目录即时更新，当前阅读位置仍停在原文字符偏移对应的段落（不跳章首）；书签仍指向同一段原文；已显示的搜索结果清空并提示「目录规则已变更，请重新搜索」
- 目录规则列表每行的 meta 反映当前书命中：`章节 · 已识别 N 章` / `卷 · 已识别 N 卷` / `未命中` / `已停用` / 重新识别期间 `重新识别中…`；未打开书时不显示命中数
- 未打开书时修改目录规则：不触发索引重建；随后打开的书按新规则建立目录并写入带新规则指纹的缓存；再次打开命中缓存秒开；规则再变化后缓存自动失效重建
- 替换净化面板显示「全局规则 | 本书规则」两页签与总开关、本书统计；首次确认卡位于全局页签，候选水印位于本书页签；确认 / 暂不启用 / 重新选择、总开关、统计、候选启用与忽略、规则编辑、恢复内置默认的行为与既有验收一致
- 替换净化全局页签新建的规则换一本书仍生效；本书页签新建的规则仅当前书生效且不出现在另一本书的规则列表；同一行内容同时满足本书规则与全局规则时按本书规则处理
- 作者话折叠规则识别 `作者说：…`、`请假条：…`、`卷后语：…` / `卷尾语：…` 等非正文段落并折叠为一条（如 `▸ 作者话 · N 字 · 点按展开`），点开可读；旧版已确认规则自动升级到新默认正则，手动改过正则的保留
- 旧版配置迁移：升级后首次打开，替换净化的确认状态、总开关、自建全局规则、仅本书自建规则、本书学习规则、已忽略候选均保留且归入对应页签
- 四套主题（纸白 / 护眼 / 羊皮纸 / 夜间）下两个面板的页签、规则行、标签、编辑器与测试区可读；既有分页、目录、搜索、朗读、点击区行为不回归
- 设置面板的滚动条浮在抽屉右侧留白内、不占布局宽度：切换「全局规则 / 本书规则」页签或列表变长 / 变短时，页签与卡片的宽度保持一致，不因右侧滚动条出现或消失而变宽变窄
- 自动化验证（`bash tools/verify.sh`）四关全部通过，探针新增目录规则诊断文件且既有诊断无 FAIL

## 需要确认的问题
- **内置目录规则「特殊条目」里的 `请假条`、`完本感言`、`上架感言` 如何处理？** 推荐方案：从目录内置规则移到替换净化的「作者话折叠」（作为非正文文本折叠，不再单独占一章），目录内置「特殊条目」只保留结构型条目（序章 / 序言 / 楔子 / 引子 / 尾声 / 后记 / 番外 / 终章 / 前传 / 外传 / 附录）。若希望这类条目继续作为目录章节，则保留在「特殊条目」正则里，替换净化的作者话规则仅在它们不是章节时生效。
- **目录规则修改后的生效方式**：推荐在当前有打开的书时立即后台重建索引并保持原文位置（大文件重建期间仍可继续阅读，完成后再无缝切换）；若更希望「只对下次打开生效」以避免重建开销，请说明。

### 假设
- 目录规则的内置规则默认启用，没有「待确认」流程（因为它们的默认组合就是当前已有识别行为）；替换净化的内置规则仍保持「首次待确认」。
- 目录规则字段只有两种类型：章节、卷；卷头不进入可阅读章节序列，只形成目录分组（沿用现有目录模型）。
- 匹配语义：对每行先做现有的去首尾空白与去两侧装饰符，长度超过 40 字的行不参与匹配；正则按**整行**锚定匹配（引擎自动包裹 `\A(?:…)\z`，用户写不写 `^ $` 都可以）；标题模板留空时使用整行文本，模板支持 `$1` / `${name}` 捕获组引用，结果去首尾空白，为空时回落为整行文本。
- 命名捕获组约定（可选，不写也能用）：`num`、`unit` 提供标题编号 / 单位（章 / 回 / 节 / 话 / 篇 / 集或卷 / 部），引擎用现有 `ChapterNumerals` 解析编号用于重复章节判定与卷归并；章节规则的 `volume` 捕获组表示同行卷前缀，`vol_num` / `vol_unit` 表示该卷的编号 / 单位。缺少这些捕获组时编号 / 单位为空，相关结构判定按标题文本兜底。
- 内置目录规则保留现有的防误判语义（章节尾部像正文叙述句不切章；卷头是叙述句、「第X部完）」类卷尾标记、总结 / 感言类标题不算卷头），这些保护只随内置规则存在，自建规则不做额外过滤（由正则自行约束）。
- 目录规则匹配顺序 = 本书规则（列表顺序）→ 全局规则（列表顺序：内置按固定编号，自建按创建顺序），先命中的规则生效；替换净化同理：本书规则（学习规则 → 本书自建）→ 全局规则（内置 → 全局自建）。
- 修改目录规则不修改原 TXT 文件；章节索引的字节 / 字符偏移基准不变，只重建章节边界与标题。
- 替换净化「作者话折叠」折叠条文案（`▸ 作者话 · N 字 · 点按展开`）与统计项名称「折叠作者话」保持不变，仅扩展其识别正则与说明文案。
- 未发布的旧存储键（`cleanup.*`）只读一次做兼容迁移，不删除旧键。
- 本工作项实现并验收后，`CHG-20261221-04` 中的「正文净化」入口名称、规则分组（统一规则列表）与作者话正则以本工作项为准；`CHG-20261221-03` 的目录识别行为以默认内置目录规则等价复现，不改变既有目录分组与去重口径。

## UI 设计

### 设置首页「更多设置」入口

「更多设置」列表调整为 5 项（沿用 `SetLinkButton`，宽 286，高约 52，间距 6）：

| 顺序 | 入口 | 副标题 | 右侧标记 |
|---|---|---|---|
| 1 | 排版 | 页眉页脚 · 正文边距 · 字体与间距 | `›` |
| 2 | 朗读设置 | 语音平台 · 默认音色 · 缓存 | `›` |
| 3 | **目录规则** | 章节 · 卷 · 正则规则 | `›` |
| 4 | **替换净化**（原「正文净化」） | 水印 · 广告 · 作者话 · 标题后缀 | 替换净化内置规则未确认时，箭头左侧保留「待确认」药丸（样式同现有）；`›` |
| 5 | 点击区 | 九宫格动作映射 | `›` |

抽屉仍为 5 个页签；两个面板都是设置下的二级面板，内容区宽 298、左右 6 边距，共用设置面板滚动条；`Esc` 分级退出（确认框 → 面板内规则编辑 → 二级面板 → 抽屉 → 书架）。

### 共用规则组件（两个面板一致的部分）

- **页签**：标题下方一个轨道式两段分段控件（复用 `SegTrack` + `SegRadio`，高约 30）：`全局规则` | `本书规则`。只改呈现状态、不落库（与朗读设置二级页签同一规则）；每次进入面板默认停在「全局规则」。
- **页签说明行**：页签下方 11px `Ink.Text2`，随页签切换：
  - 目录规则 · 全局：`对所有书籍生效；内置规则保持现有识别行为。`
  - 目录规则 · 本书：有书时 `仅对《书名》生效，匹配优先于全局规则。`；无书时 `打开一本书后可配置本书规则。`
  - 替换净化 · 全局：`对所有书籍生效；内置规则需确认后才会清理正文。`
  - 替换净化 · 本书：有书时 `仅对《书名》生效，优先于全局规则。`；无书时 `打开一本书后可配置本书规则。`
- **规则列表**：标题行「规则」+ 右侧「已启用 a / b」+「+ 新建」；规则行沿用现有样式（行高 ≥ 54、内边距 8×6、悬停 `Ink.Surface2`、相邻行 1px `Ink.Border` 分隔、右侧 36×20 开关）；名称 13px SemiBold + 紧随来源标签（`内置` / `自建` / `仅本书`），第二行 meta 11px `Ink.Text2`；停用时名称与 meta 转 `Ink.Text2`；点击行非开关区进入编辑，开关区不触发进入。
- **规则顺序**：全局页签 = 内置（按内置编号）→ 自建（按创建顺序）；本书页签 = 本书学习（仅替换净化，按创建顺序）→ 本书自建（按创建顺序）。
- **编辑器（三级视图）**：返回条（← + 标题「编辑规则」/「新建规则」）+ 字段纵向排列 + 底部全宽主按钮（高 34，新建「创建规则」/ 编辑「保存规则」）+ 仅自建规则显示的「删除规则」（`Ink.Danger` 文字按钮）+ 仅内置规则显示的「恢复此规则默认值」；字段与按钮尺寸、输入框样式、分段控件、测试区预览框与状态行样式全部沿用现有规则编辑界面；有未保存修改返回 / `Esc` 弹「放弃未保存的修改？」。
- **键盘**：`Tab` 顺序 = 名称 → 类型（目录规则）或作用于（替换净化）→ 匹配 → 标题模板（目录规则）或替换为（替换净化）→ 适用范围 → 示例 → 保存 → 删除；分段控件方向键切换；示例多行框内 `Enter` 换行，其余输入框 `Enter` 触发保存（输入法组合输入期间除外）；`Esc` 只退一级。

### 设置 › 目录规则（二级面板）

```text
┌──────────────────────────────────┐  ← 内容宽 298，左右 6 边距
│ ←  目录规则                       │  ← 返回条 + 15px 标题
│                                  │
│ ┌──────────────┬───────────────┐ │  ← 两段页签：全局规则 | 本书规则
│ │   全局规则    │   本书规则     │ │
│ └──────────────┴───────────────┘ │
│ 对所有书籍生效；内置规则保持现有   │  ← 11px Text2 说明行
│ 识别行为。                        │
│                                  │
│ 当前书                    灯下漫记 │  ← 仅打开书时显示；右侧书名 11px Text2，单行省略 ≤120
│ 已识别 128 章 · 4 卷              │  ← 索引就绪时；重建中显示「正在重新识别目录…」
│                                  │
│ 规则      已启用 5 / 5    + 新建  │  ← 分组标题行（同替换净化规则标题行）
│ ┌──────────────────────────────┐ │
│ │ 中文章节            [内置] (●)│ │  ← 名称 + 标签 + 右侧开关
│ │ 章节 · 已识别 120 章           │ │  ← meta：类型 · 状态 / 命中
│ ├──────────────────────────────┤ │
│ │ 同行卷章            [内置] (●)│ │
│ │ 章节 · 已识别 8 章             │ │
│ ├──────────────────────────────┤ │
│ │ 中文卷部            [内置] (●)│ │
│ │ 卷 · 已识别 4 卷               │ │
│ ├──────────────────────────────┤ │
│ │ 英文章节            [内置] (●)│ │
│ │ 章节 · 未命中                  │ │
│ ├──────────────────────────────┤ │
│ │ 特殊条目            [内置] (●)│ │
│ │ 章节 · 未命中                  │ │
│ └──────────────────────────────┘ │
│                                  │
│          恢复内置规则默认          │  ← 居中文字按钮，12px 上边距
└──────────────────────────────────┘
```

**全局规则页签**
- 列表 = 5 条内置目录规则 + 全局自建规则；底部「恢复内置规则默认」仅在此页签显示。
- 内置规则行标签 `内置`（`Ink.Surface2` 底 / `Ink.Text2` 字）；全局自建规则行标签 `自建`（`Ink.OkSoft` 底 / `Ink.Ok` 字）。
- 停用开关立即生效并触发当前书后台重建（有书时）。
- 「恢复内置规则默认」：确认框标题「恢复内置规则默认？」，正文「内置目录规则的名称、匹配与标题模板恢复初始值并重新启用；自建规则和本书规则不受影响。」，按钮「恢复默认」；确认后内置 5 条恢复默认并全部启用，toast「内置规则已恢复默认」，当前书重新识别。

**本书规则页签**
- 打开书时：列表 = 当前书的本书自建规则，标签同时显示 `自建` + `仅本书`（`Ink.AccentSoft` 底 / `Ink.Accent` 字）；无规则时居中显示「还没有本书规则」。
- 未打开书时：不显示规则列表、计数与「+ 新建」，只显示一行弱卡片提示「打开一本书后可配置本书规则；本书规则只对当前书生效，并在匹配时优先于全局规则。」（`Ink.Surface2` 底、圆角 10、内边距 12、11.5px `Ink.Text2`）。
- 切换书籍后自动刷新当前书名与本书规则列表。

**规则行 meta**（固定格式「类型 · 状态」）：
- 类型：`章节` / `卷`；
- 状态：停用 → `已停用`；未打开书 → `打开书籍后统计`；重新识别中 → `重新识别中…`；命中 > 0 → `已识别 N 章`（卷规则 `已识别 N 卷`）；命中 0 → `未命中`。

**目录规则编辑器（三级视图）**

```text
┌──────────────────────────────────┐
│ ←  编辑规则                       │  ← 新建时「新建规则」
│                                  │
│ 名称                              │
│ ┌──────────────────────────────┐ │  ← 单行输入，高 32，最大 24 字
│ │ 中文章节                      │ │
│ └──────────────────────────────┘ │
│ 类型                              │
│ ┌──────────┬──────────┐          │  ← 两段 SegRadio：章节 / 卷
│ │   章节    │    卷     │          │
│ └──────────┴──────────┘          │
│ 作为目录中的章节条目。             │  ← 11px Text2 说明，随类型切换
│                                  │
│ 匹配（正则）                       │
│ ┌──────────────────────────────┐ │  ← 3 行高多行框，等宽 12px
│ │ ^第(?<num>[0-9零一二…]{1,15}) │ │
│ │ (?<unit>[章回节话篇集])\s*    │ │
│ │ (?<title>.*?)\s*$            │ │
│ └──────────────────────────────┘ │
│ 对去掉首尾空白与两侧装饰符后的整行 │  ← 11px Text2 提示
│ 匹配；整行命中才算标题，无需另写  │
│ ^ $。40 字以上的行不参与识别。     │
│                                  │
│ 标题模板（可选）                   │
│ ┌──────────────────────────────┐ │  ← 单行输入，高 32
│ │ 第${num}${unit} ${title}      │ │
│ └──────────────────────────────┘ │
│ 留空表示使用整行原文；支持 $1 或   │
│ ${name} 引用捕获组。              │
│                                  │
│ 适用范围                          │  ← 仅自建规则可改；内置固定「全部书籍」
│ ┌────────────┬────────────┐      │
│ │  全部书籍   │  仅当前书   │      │
│ └────────────┴────────────┘      │
│ 内置规则对所有书籍生效。            │  ← 说明行（内置 / 本书固定时显示，自建时隐藏）
│                                  │
│ 试试这条规则                      │
│ ┌──────────────────────────────┐ │  ← 多行示例框 3 行
│ │ 第一章 晨雾                   │ │
│ │ 他抬头看了看天，没有说话。     │ │
│ │ 第五卷名震一方第十卷…          │ │
│ └──────────────────────────────┘ │
│ ┌──────────────────────────────┐ │  ← 命中预览框（只列出命中的行）
│ │ 章节 · 第一章 晨雾             │ │
│ └──────────────────────────────┘ │
│ 识别 1 行                         │  ← 状态行
│                                  │
│ [          保存规则            ]  │  ← 主按钮，高 34，全宽
│          删除规则                 │  ← 仅自建规则
└──────────────────────────────────┘
```

- 进入方式：点击规则行带入当前值；「+ 新建」进入空表单（名称为空、类型默认「章节」、正则空、模板空、适用范围默认当前页签的归属：全局页签 → 全部书籍，本书页签 → 仅当前书；未打开书时「仅当前书」禁用）。
- **类型**：`章节` / `卷` 两段 `SegRadio`；内置规则的类型固定（禁用态）并给说明「内置规则的类型固定，不可修改。」；说明行随选择切换：
  - 章节：`作为目录中的章节条目；正则可用 volume 捕获组表示同行卷前缀。`
  - 卷：`作为目录中的卷分组头，不进入可阅读章节。`
- **匹配（正则）**：多行 3 行等宽字体（`Cascadia Mono, Consolas, monospace`）12px，允许换行但按单行正则处理；为空保存禁用。
- **标题模板（可选）**：单行输入，占位文字 `留空表示使用整行原文`；非空且格式错误（未知捕获组 / 非法替换语法）时测试区报错并禁用保存。
- **适用范围**：自建规则两段 `SegRadio`「全部书籍 / 仅当前书」；内置固定「全部书籍」；未打开书时「仅当前书」禁用并给说明「先打开一本书，才能为当前书添加规则。」；本书规则固定「仅当前书」并给说明「本书规则只对当前书生效。」
- **测试区**：
  - 示例为空：只显示占位提示「粘贴几行文本，每行按标题规则独立识别」。
  - 输入变化约 150ms 防抖后计算（单次匹配限时 200ms）；按与真实索引相同的规则判断（去空白 / 装饰符、40 字上限、整行锚定、内置规则防误判、标题模板展开）。
  - 有效且有命中：预览框逐行显示 `章节 · 第一章 晨雾` / `卷 · 第一卷 启程`，状态行 `识别 N 行`（`Ink.Ok`）。
  - 有效但无命中：预览隐藏，状态行 `没有匹配`（`Ink.Text2`）。
  - 正则无效：预览隐藏，状态行 `正则表达式无效：…`（`Ink.Danger`）。
  - 匹配超时：预览隐藏，状态行 `匹配超时，请简化规则`（`Ink.Danger`）。
  - 标题模板无效：预览隐藏，状态行 `标题模板无效：…`（`Ink.Danger`）。
  - 以上错误状态与超时均禁用保存。
- **保存**：主按钮底部全宽；校验通过后写入并启用规则、返回规则列表、toast「规则已保存」；当前有书时立即触发后台重新识别并将面板 meta 切到「重新识别中…」。
- **删除**：仅自建规则显示；确认框「删除规则？」「「规则名」将从当前书籍移除。」（全局自建：「将从所有书籍移除。」）；确认后删除、回列表、toast「规则已删除」并触发重建。
- **恢复此规则默认值**：仅内置规则显示在测试区上方，把编辑器字段恢复为内置初始值（未保存状态）。

### 设置 › 替换净化（二级面板，原「正文净化」）

```text
┌──────────────────────────────────┐  ← 内容宽 298，左右 6 边距
│ ←  替换净化                       │
│                                  │
│ ┌──────────────────────────────┐ │  ← 总开关卡（沿用现有，标题「净化当前 TXT」）
│ │ 净化当前 TXT            ( ●) │ │
│ │ 清理站点水印、广告、作者话等非 │ │
│ │ 正文文本；原文文件不会被修改。 │ │
│ └──────────────────────────────┘ │
│                                  │
│ ┌──────────────────────────────┐ │  ← 本书统计卡（总开关开且有启用规则时）
│ │ 本书净化              灯下漫记 │ │
│ │  12,431     310              │ │
│ │  ...（沿用现有 2×2 数字块）    │ │
│ └──────────────────────────────┘ │
│                                  │
│ ┌──────────────┬───────────────┐ │  ← 两段页签：全局规则 | 本书规则
│ │   全局规则    │   本书规则     │ │
│ └──────────────┴───────────────┘ │
│ 对所有书籍生效；内置规则需确认后   │  ← 11px Text2 说明行
│ 才会清理正文。                    │
│                                  │
│ ===== 全局规则页签 =====          │
│ [内置规则待确认卡 / 已跳过弱提示]   │  ← 沿用现有，只在此页签显示
│ 规则      已启用 5 / 7    + 新建  │
│ [内置 7 条 → 全局自建规则列表]     │
│          恢复内置规则默认          │
│                                  │
│ ===== 本书规则页签 =====          │
│ [候选水印卡]                      │  ← 沿用现有，只在此页签显示
│ 规则      已启用 1 / 2    + 新建  │
│ [本书学习规则 → 本书自建规则列表]   │
└──────────────────────────────────┘
```

**布局与状态**
- 顶部顺序固定：返回条 → 总开关卡 → 本书统计卡（仅总开关打开且有启用规则时显示）→ 页签 → 说明行 → 页签内容。
- **全局规则页签**：待确认时显示确认卡（7 条内置规则、全选、启用所选 / 暂不启用）；已跳过时显示弱提示条「内置规则已暂不启用 · 重新选择 ›」；规则列表 = 内置 7 条 → 全局自建规则；底部「恢复内置规则默认」。与现有面板相比，**「暂不启用 / 已跳过」只收起确认卡，规则列表与「+ 新建」仍保留**（内置规则均为停用状态，可随时手动开启或新建自建规则）。
- **本书规则页签**：候选水印卡（仅总开关打开、有候选时显示）+ 规则列表（本书学习水印规则 → 本书自建规则）；未打开书时显示弱卡片提示「打开一本书后可配置本书规则；本书规则只对当前书生效，并在匹配时优先于全局规则。」且不显示候选卡、规则列表与「+ 新建」；有书但无规则时居中显示「还没有本书规则」。
- 规则行标签：本书学习水印规则只显示 `仅本书`；本书自建规则显示 `自建` + `仅本书`；全局自建规则显示 `自建`；内置规则显示 `内置`。
- 规则行 meta 沿用现有格式「作用对象 · 形态 · 状态/命中」：`正文 · 整行 · 已命中 1,204 处` / `正文 · 整段 · 已折叠 12 处` / `未命中` / `统计中…` / `已停用`；规则停用、未打开书等情况与现有实现一致。
- **总开关**：关闭时保留规则配置、确认状态与统计，正文恢复原样；关闭时统计卡与候选卡隐藏（统计数字保留在规则 meta 中）；打开后未确认的待确认卡、统计与候选按现有流程显示。
- **总开关打开但没有任何启用规则**：总开关卡下方显示 `Ink.Warn` 提示「还没有启用的规则，净化不会生效」，统计卡与候选区隐藏。
- 本面板所有计数（`已启用 a / b`）只统计当前页签的规则；新建规则后分母 +1。
- 规则编辑界面字段、文案、交互与现有「正文净化 › 编辑规则」一致（名称 / 作用于正文或标题 / 匹配（正则）/ 替换为 / 适用范围 / 试试这条规则 / 保存 / 删除 / 恢复此规则默认值），仅将面板与文案中的「正文净化」统一改为「替换净化」；从本书页签点「+ 新建」时「适用范围」默认「仅当前书」，从全局页签新建默认「全部书籍」。
- 规则 / 总开关变化后的阅读页重排、搜索结果清空提示（文案改为「替换净化设置已变更，请重新搜索」）、统计重扫、候选刷新与现有行为一致。

### 状态与边界

- 目录规则为空（全部内置规则被停用且无自建规则）：索引器找不到标题，按既有无标题逻辑输出「全文 / 片段 N」，不报错。
- 目录规则全部停用 / 保存非法规则：保存时校验阻止非法规则入库；运行期若遇到非法正则或超时，跳过该条规则继续匹配后续规则。
- 目录规则重建期间再次修改规则：取消上一次重建（防抖 250ms 合并连续开关），只应用最后一次规则；失败时保留旧目录并 toast「重新识别失败：…」。
- 目录规则重建期间切书 / 关闭书：取消重建，旧任务结果丢弃。
- 打开书时同时载入本书目录规则：先取书籍 id → 载入本书目录规则并构建引擎 → 用该引擎判定索引缓存指纹 / 建立索引。
- 替换净化总开关从关闭到打开：若规则启用数为 0 仅显示警告、不扫描；规则变化触发当前章重排并保留原文阅读位置；切书只换本书规则 / 候选 / 统计。
- 替换净化首次确认流程仅针对 7 条内置规则，状态（待确认 / 已确认 / 已跳过）继续保存在全局配置；已确认后编辑内置规则不会回到待确认。
- 两个面板都处在三级编辑视图时按 `Esc` 只退回本面板的规则列表，不关闭抽屉；返回条同理。

### 主题与组件关系

- 全部颜色走 `Ink.*` 动态资源（Surface / Surface2 / Border / Text / Text2 / Accent / AccentSoft / AccentFill / OnFill / Ok / OkSoft / Warn / WarnSoft / Danger / DangerSoft / Card），四套主题自动跟随，不写死色值。
- 现有 `CleanupPanelView.xaml` 内的卡片、分段、复选框、规则行、小按钮、文字按钮样式抽到共用资源字典 `RulePanelStyles.xaml`，`TocRulesPanelView` 与 `ReplacementPanelView` 共用；不复制第二套样式。
- 复用控件：`SetLinkButton`、`ToggleSwitch`、`SegRadio`、`PrimaryButton`、`QuietButton`、`SubActButton`、现有确认框与 Toast。
- 两个新面板与 `TypographyPanelView` / `VoicePanelView` / `TapZonesPanelView` 同级挂入 `SettingsPanelView`，由 `SettingsViewModel` 的页面状态切换；规则编辑为面板内三级视图。

### 手工验收步骤（提纲）

1. 设置首页检查入口：目录规则、替换净化（带待确认药丸）；打开无规则变化测试书，核对目录与升级前一致。
2. 目录规则全局页签：查看 5 条内置规则与命中数；新建一条章节规则，用测试区验证有效 / 无匹配 / 无效正则 / 超时 / 模板错误；保存后核对当前书目录与 toast；换书验证全局生效；停用「中文章节」再恢复默认。
3. 目录规则本书页签：切到另一本书不显示前一本的本书规则；新建本书规则仅当前书生效；同一行同时命中本书规则与全局规则时按本书规则显示。
4. 打开书后切换任一目录规则：观察「正在重新识别目录…」「目录已更新」，核对阅读位置、书签、搜索提示与目录标题。
5. 替换净化：检查页签与总开关 / 统计 / 确认卡迁移；全局与本书各新建一条规则并换书验证作用范围；扩展后的作者话规则折叠 `请假条：…` / `卷后语：…`；旧配置迁移后规则仍在。
6. 四套主题下检查两面板与编辑器；回归翻页、目录吸顶 / 折叠、搜索、朗读、点击区。

## 技术设计（代码结构）

### 分层总览

```text
设置抽屉（设置首页 · 更多设置）
├─ 目录规则 ▸ TocRulesPanelView / TocRulesViewModel / TocRuleEditorViewModel
│     │  读写 toc.global / toc.book.{bookId}
│     ▼
│  Core.Toc：TocRule 模型 · BuiltinTocRules 内置规则库 · TocProfiles 配置
│           TocRuleEngine 编译快照（TryMatch / Fingerprint）· TocRuleTester
│     │  打开书 / 规则变化时作为 ChapterIndexer 的输入
│     ▼
├─ 章节索引：Chaptering.ChapterIndexer → ChapterIndex（新增 RuleHits / RulesFingerprint）
│     │  LibraryService.OpenBookAsync / ReindexBookAsync · ChapterIndexCache
│     ▼
└─ 替换净化 ▸ ReplacementPanelView / ReplacementViewModel / ReplacementRuleEditorViewModel
      │  读写 replace.global / replace.book.{bookId} / replace.master
      ▼
   Core.Replacement：ReplacementRule · BuiltinReplacementRules · ReplacementProfiles
                     ReplacementEngine · ReplacementRuleTester · ReplacementBookScanner

共用：Core.Rules（RuleOrigin / RegexSafety / 测试状态）；App/Views/settings/RulePanelStyles.xaml
```

### Core · 共用规则基础（`src/InkReader.Core/Rules/`）

- `RuleScope`：`Global`（全局规则，全部书籍）/ `Book`（本书规则，仅当前书）。
- `RuleOrigin`：`Builtin`（内置）、`Learned`（本书学习，仅替换净化使用）、`Custom`（自建）。规则归属由所在配置（全局 / 本书）决定，规则对象上不再保存 `Scope` / `BookId`。
- `RegexSafety`：统一正则编译选项（`CultureInvariant`）、单次匹配超时 200ms、整行锚定工具（`\A(?:pattern)\z`）、`TryCompile(pattern, out Regex?, out string? error)`（错误文案「正则表达式无效：…」）与超时判定；替换净化与目录规则共用，避免两处超时口径不一致。
- 规则归属判定、形态文字等展示用帮助方法留在 Core 对应领域或 App 展示层，不放进共用基础。

### Core · 目录规则（`src/InkReader.Core/Toc/`）

**规则模型（`TocRule.cs`）**

| 字段 | 类型 | 说明 |
|---|---|---|
| `Id` | string | 内置 `toc.<name>`；自建 `toc.custom.<guid>`（全局）或 `toc.book.<bookId>.<guid>`（本书） |
| `Name` | string | 显示名（≤24 字） |
| `Kind` | `TocRuleKind` | `Chapter`（章节）/ `Volume`（卷） |
| `Pattern` | string | 整行正则 |
| `TitleTemplate` | string | 可选，空 = 整行原文；支持 `$1` / `${name}` |
| `Enabled` | bool | 是否启用 |
| `Origin` | `RuleOrigin` | `Builtin` / `Custom` |

- 规则不保存 `Scope` / `BookId`：存在于 `TocGlobalProfile.Rules` 即全局规则，存在于 `TocBookProfile.Rules` 即本书规则。
- 内置规则的防误判保护不落盘，由 `BuiltinTocRules.GuardOf(rule)`（按 `Id` 且 `Origin == Builtin`）提供，见下文。

**内置规则库（`BuiltinTocRules.cs`）**

`{N}` 为数字字符类 `[0-9０-９零〇○一二两三四五六七八九十百千万亿億壹贰叁肆伍陆柒捌玖拾佰仟廿卅.\-－]{1,15}`。5 条内置规则默认全部启用、顺序固定：

| 顺序 | Id | 名称 | 类型 | 匹配正则（整行锚定） | 标题模板 | 防误判 |
|---|---|---|---|---|---|---|
| 1 | `toc.chapter.cn` | 中文章节 | 章节 | `^第(?<num>{N})(?<unit>[章回节话篇集])\s*(?<title>.*?)\s*$` | `第${num}${unit} ${title}` | 章节叙述句 |
| 2 | `toc.chapter.volume-line` | 同行卷章 | 章节 | `^(?<volume>第(?<vol_num>{N})(?<vol_unit>[卷部])[^\n]*?)(?<lead>第?)(?<num>{N})(?<unit>[章回节话篇集])\s*(?<title>.*?)\s*$` | `${lead}${num}${unit} ${title}` | 无 |
| 3 | `toc.volume.cn` | 中文卷部 | 卷 | `^第(?<num>{N})(?<unit>[卷部])[^\n]{0,30}$` | 空（整行） | 卷叙述句 |
| 4 | `toc.chapter.en` | 英文章节 | 章节 | `^(?<lead>(?:Chapter\|CHAPTER\|chapter)\s+)(?<num>\d+)\s*(?<title>.*?)\s*$` | `${lead}${num} ${title}` | 无 |
| 5 | `toc.chapter.special` | 特殊条目 | 章节 | `^(?<kw>序章\|序言\|楔子\|引子\|尾声\|后记\|番外\|终章\|前传\|外传\|附录)[^\n]{0,20}$`（按确认结果决定是否保留 `请假条\|完本感言\|上架感言`） | 空（整行） | 章节叙述句（取 `kw` 组之后的尾部） |

- 防误判（`TocRuleGuards.cs`，复刻现有 `ChapterHeadingParser` 的语义，仅对内置规则生效）：
  - **章节叙述句**：取 `unit`（无则 `kw`）捕获组之后的尾部文本；含 `。` 且（去空白后长度 > 8，或含 `，；：`）则拒绝该行（如「尾声里，她跌坐在许七安怀里。」）。
  - **卷叙述句**：取 `unit` 组之后的尾部文本；像章节叙述句、以「是」开头、是卷尾标记（`完 / 完结 / 结束 / 终 / 终了 / 完本`，如「第X部完）」）、以「总结 / 感言 / 小结 / 汇报 / 后记」开头，或以 `。！!？?` 收尾时拒绝（如「第一卷是京察风云！」「第二卷总结」；「第一卷（完）」保留）。
- 与现有行为对齐的细节：`StripDecoration`（去两侧装饰符）、40 字行长上限、索引器的「标题前须空行（卷头后紧跟章标题除外）」、同卷号归并、缺章标记卷名残行的抢救、重复章节去重、外来章节清理等**结构性逻辑全部留在 `ChapterIndexer`**，不放进正则规则；内置规则只负责「这一行是不是标题、是什么类型、标题文本是什么、编号 / 单位是什么」。

**引擎（`TocRuleEngine.cs`）**

- 输入：按优先级排好序的启用规则列表（`TocProfiles.ResolveActive` 产出）。构造时编译每条规则（整行锚定），持有 `Fingerprint`（对有序启用规则集合计算 SHA-256：`Id`、`Kind`、`Pattern`、`TitleTemplate`、内置防误判标记；禁用规则不参与）。
- `TocRuleEngine.Default`：仅 5 条内置默认规则，供不关心规则库的调用方（`BookLoader` 默认参数、旧测试）使用。
- `TryMatch(string line, out TocMatchResult result)`：
  1. 去首尾空白与两侧装饰符；空行或长度 > 40 → 不匹配；
  2. 按顺序尝试每条规则：整行正则匹配（超时 / 非法跳过）→ 内置防误判 → 生成结果；
  3. 结果字段：`RuleId`、`Kind`、`Title`（模板结果去首尾空白；为空或未写模板则整行文本）、`Unit` / `Number`（由 `num` / `unit` 组解析，`ChapterNumerals`）、`VolumeTitle` / `VolumeUnit` / `VolumeNumber`（由 `volume` / `vol_num` / `vol_unit` 组得到，仅章节规则且组存在时）；
  4. 命中即返回 `true`；全部未命中返回 `false`。输出可转换为现有 `ChapterHeadingInfo`，`ChapterIndexer` 主体不用改语义。
- `TocRuleTester`：复用 `RegexSafety` 与 `TocRuleEngine` 的匹配流程（严格模式：无效 / 超时 / 模板展开异常直接返回错误状态），对多行示例逐行识别，返回 `MatchedLines`（类型 + 标题）、命中行数、错误状态。测试区与真实索引共用同一个匹配函数，避免「测试能过、导入不认」。

**配置与迁移（`TocProfiles.cs`）**

```csharp
sealed class TocGlobalProfile {
    int BuiltinRevision;              // 内置默认值修订号，当前 1
    List<TocRule> Rules;              // 内置 5 条（固定顺序）→ 全局自建（创建顺序）
}
sealed class TocBookProfile {
    List<TocRule> Rules;              // 本书自建（创建顺序）
}
```

- `LoadGlobal(json?)`：缺失的内置规则补默认（启用）；保留已存开关与编辑值；类型固定为内置默认类型（与替换净化内置规则一致，可编辑字段为 `Name` / `Pattern` / `TitleTemplate` / `Enabled`）；自建规则按保存顺序追加、去除误存的内置 id。
- `LoadBook(json?)`：仅保留自建规则并强制 `Origin = Custom`。
- `RulesForGlobalTab(global)`、`RulesForBookTab(book)` 供界面列表直接使用；`ResolveActive(global, book)` 产出执行顺序：**本书规则（启用，列表顺序）→ 全局规则（启用，内置按编号 → 自建按创建顺序）**。
- `ResetBuiltinsToEnabled(global)`：内置 5 条恢复默认并启用，保留全局自建规则；本书配置不受影响。
- 存储键：`toc.global`、`toc.book.{bookId}`；`SettingsStore` 增加 `KeyTocGlobal` 与 `TocBookKey(bookId)`。

**索引器与索引模型改动（`Chaptering/`）**

- `ChapterIndexer.BuildIndex(filePath, encoding, bomLength, TocRuleEngine? rules = null, progress, ct)`：用 `rules`（默认 `TocRuleEngine.Default`）替换 `ChapterHeadingParser.TryParse`；`ChapterHeadingParser` 与 `ChapterRegexes` 删除（去装饰 / 叙述句判定迁到 `TocRuleGuards` / `TocRuleEngine`），`ChapterNumerals`、`ChapterHeadingInfo`、`ChapterIndexer` 的归并与去重逻辑保留。
- `ChapterIndex` 新增：
  - `RulesFingerprint`（string）：建立该索引时的规则指纹；
  - `RuleHits`（`IReadOnlyDictionary<string,int>`）：每个规则 id 命中为标题的行数（章节 + 卷，按接受为标题时累计）；
  - `Reconstruct` 增加对应参数。
- 索引器记录命中规则 id：每接受一个标题项累计 `RuleHits[ruleId]++`；虚拟分章（无标题）没有命中。

### Core · 替换净化（`src/InkReader.Core/Replacement/`，原 `Cleanup/` 改名）

- 类型重命名（机械改名 + 同步测试）：`CleanupRule` → `ReplacementRule`、`BuiltinCleanupRules` → `BuiltinReplacementRules`、`CleanupProfiles` → `ReplacementProfiles`、`CleanupEngine` → `ReplacementEngine`、`CleanupRuleTester` → `ReplacementRuleTester`、`CleanupBookScanner` → `ReplacementBookScanner`；`CleanedChapter` / `TextMap` / `AuthorNote` / `DeletedSpan` 等结果模型名称不变（它们描述净化结果本身）。
- `ReplacementRule`：字段收敛为 `Id / Name / Target / Kind / Pattern / Replacement / Enabled`，**移除 `Scope` / `BookId`**——规则属于全局还是本书由所在配置决定；`CleanupRuleShapes` 保留（内置按 id、学习规则固定整行、自建按是否首尾锚定）。
- 配置拆分（JSON 字段名沿用，减少迁移成本）：

```csharp
sealed class ReplacementGlobalProfile {
    CleanupConfirmState Confirmation;  // Pending / Confirmed / Skipped
    bool MasterEnabled;
    int BuiltinRevision;               // 3 → 4
    List<ReplacementRule> Rules;       // 内置 7 条 → 全局自建
}
sealed class ReplacementBookProfile {
    List<ReplacementRule> Rules;       // 本书学习（Learned）→ 本书自建（Custom）
    List<string> Ignored;              // 已忽略候选
}
```

- `ReplacementProfiles.ResolveActive(global, book)`：总开关关闭时为空；否则 **本书规则（启用：学习 → 自建）→ 全局规则（启用：内置 → 自建）**。`ReplacementEngine` 管线顺序不变（归一化 → 整行 → 行内 + 标点修复 → 重复段落 → 作者话 → 标题）。
- 作者话正则扩展（`BuiltinReplacementRules`）：
  - `DefaultAuthorNotePattern` 与 `ReplacementEngine.TailNoteStartRegex` 补充：`作者说` 现有变体、`请假条`（含 `请假条：` 与现有请假短句）、`卷后语 / 卷尾语 / 卷末语 / 卷后记 / 卷尾闲话 / 卷末闲话 / 卷后说明 / 卷尾说明` 等；保留现有月末总结 / 第X卷总结 / 卷尾总结 / 完本感言 / 上架感言等。
  - `CurrentRevision = 4`，新增 `Revision3AuthorNotePattern` 保存当前默认值；`LoadGlobal` 对存储修订 < 4 且作者话正则等于修订 1 / 2 / 3 默认值的自动升级到新默认，用户自定义正则保留。
  - 内置说明文案：`AuthorNoteId => "把作者说、PS、请假条、卷后语、卷尾总结等非正文文本折叠为一行，点按可展开"`。
- 存储键：`replace.master`、`replace.global`、`replace.book.{bookId}`。
- 兼容迁移（`LoadAsync` / `AttachBookAsync` 内一次性完成，不删除旧键）：
  - 全局：`replace.global` 缺失时读 `cleanup.global`：内置 + `Scope == Global` 的自建规则迁入新全局配置；`BuiltinRevision` / 确认状态 / 总开关沿用（`replace.master` 缺失时读 `cleanup.master`）。
  - 本书：`replace.book.{bookId}` 缺失时读 `cleanup.book.{bookId}` 的 `Rules`（→ 学习规则）与 `Ignored`；同时从 `cleanup.global` 中取出 `Kind == Custom && Scope == Book && BookId == bookId` 的规则迁入本书配置的本书自建规则；写回新键，之后不再读旧键。

### 索引缓存与重建流程

- **缓存指纹**：`ChapterIndexSerializer.CurrentVersion` 7 → 8；DTO 增加 `RulesFingerprint` 与 `RuleHits`；`ChapterIndexCache.TryGetAsync(bookId, filePath, expectedFingerprint)` 在版本匹配之外要求指纹一致，否则按未命中重建并覆盖缓存。不需要改表结构（指纹存于 `chapters_json` 内）。
- **打开流程**（`ReaderViewModel.OpenBookAsync`）：
  1. `LibraryService.OpenBookAsync(path, progress, ct, tocRuleResolver)`：先登记 / 取书籍 id → `await tocRuleResolver(bookId)` 得到本书生效的 `TocRuleEngine`（`TocRulesViewModel.PrepareForBookAsync(bookId)`：加载 `toc.book.{bookId}`、与全局配置合成、重建引擎、挂载当前书）→ 带指纹查缓存 → 未命中则 `BookLoader.Open(path, detection, progress, ct, engine)`；
  2. 索引完成后 `TocRulesViewModel.BindIndex(bookId, ctx.Index)` 刷新规则命中 meta 与「当前书已识别 N 章 · M 卷」；
  3. 既有 `tocRuleResolver` 为空时（测试与其他调用方）使用 `TocRuleEngine.Default`，行为与现在一致。
- **重建流程**（`TocRulesViewModel.Changed` → `ReaderViewModel.RebuildTocAsync`）：
  1. 无打开的书：只更新引擎快照，直接返回；
  2. 防抖 250ms 合并连续操作；以代数 + `CancellationTokenSource` 取消上一次重建；记录锚点 `anchor = Session.Current.GlobalOffset`，toast「正在重新识别目录…」；
  3. 后台 `LibraryService.ReindexBookAsync(bookId, path, detection, engine, progress, ct)`：`BookLoader.Open` 重建索引 → 写入缓存（新指纹与新命中数）→ 返回新 `BookContext`；
  4. 回到界面线程且代数仍有效：校验 `Session.IsOpen` 且书未切换 → 用旧索引把书签的 `(chapterIndex, charOffset)` 换算成全局字符偏移并用新索引重映射、写回仓储 → `ReaderSession.ReplaceIndexAsync(newCtx, anchor)`（清空页缓存与作者话展开态，按锚点重新定位章节与页内偏移并重排）→ 重建目录行 / 卷分组、刷新书签、立即保存进度（覆盖旧的章序号）→ `Toc.BindIndex(newIndex)` → `SearchViewModel.OnIndexChanged("目录规则已变更，请重新搜索")` → toast「目录已更新：N 章 · M 卷」；
  5. 失败 / 取消：代数不匹配直接丢弃；当前书失败时保留旧目录与旧索引，记崩溃日志并 toast「重新识别失败：…」。
- **书签 / 进度坐标**：书签与进度保存的 `chapterIndex` 是章节序号，索引重建后会失效，必须通过全局字符偏移重映射；`BookmarkRepository` 增加 `UpdatePositionAsync(id, chapterIndex, charOffset)`；重排完成后立刻保存一次当前进度，避免防抖窗口内用旧章序号写库。
- **测试区与真实匹配同源**：`TocRuleTester` 直接调用 `TocRuleEngine` 的严格匹配路径；`ReplacementRuleTester` 复用 `ReplacementEngine` 的严格模式，二者只共享 `RegexSafety` 与测试状态枚举（`RuleTestState { Info, Ok, Error }`）。

### App · 视图模型与交互

- `SettingsViewModel`：
  - 新增 `TocRulesViewModel Toc`、`Page.Toc`、`IsTocOpen`、`IsTocEditorOpen`、`OpenTocCommand`；
  - `CleanupViewModel Cleanup` → `ReplacementViewModel Replacement`，`Page.Cleanup` → `Page.Replacement`，`OpenCleanupCommand` → `OpenReplacementCommand`，`IsCleanupOpen / IsCleanupEditorOpen` 同步改名；
  - `LoadAsync` 调 `Toc.LoadAsync()` 与 `Replacement.LoadAsync()`；`BackToHome` / `CloseSubPage` / `HandleEscape` 对两个面板分别调用 `HandleEditorBack()`（有未保存修改先弹确认框）。
- `TocRulesViewModel`：
  - 状态：`_global` / `_book` / `_bookId` / `_engine` / `_index` / `_isRebuilding`、`ActiveTab`（`Global` / `Book`，不落库）、`GlobalRules` / `BookRules` 两个 `ObservableCollection<TocRuleRowVm>`、`Editor`（`TocRuleEditorViewModel`）；
  - 对外：`Engine`、`PrepareForBookAsync(bookId)`、`BindIndex(bookId, index)`、`DetachBook()`、`Changed` 事件；
  - 命令：切换页签、切换开关、新建、编辑、保存、删除、恢复内置默认、恢复此规则默认；所有改动先落库 → 重建引擎 → 刷新列表 / 计数 → 触发 `Changed`；
  - meta 生成读取 `_index.RuleHits` 与 `_isRebuilding`；无书时显示「打开书籍后统计」。
- `TocRuleEditorViewModel`：与 `CleanupRuleEditorViewModel` 同构（字段、校验、150ms 防抖测试、超时 / 无效 / 模板错误状态、未保存修改跟踪、保存 / 删除 / 恢复默认）；差异：字段为 `Name / Kind / Pattern / TitleTemplate / Scope`，测试调用 `TocRuleTester`。
- `ReplacementViewModel` / `ReplacementRuleEditorViewModel`：在原 `CleanupViewModel` / `CleanupRuleEditorViewModel` 基础上改为全局 / 本书两套配置与两个规则集合；新增 `ActiveTab`、`GlobalRules` / `BookRules`、`SelectGlobalTab / SelectBookTab`；`IsGlobalTab` 驱动确认卡、恢复默认按钮；`IsBookTab` 驱动候选卡；新建规则默认适用范围取当前页签；扫描、统计、候选、持久化逻辑保持不变。
- `ReaderSession`：新增 `ReplaceIndexAsync(BookContext newContext, long anchorGlobalOffset)`——替换 `_ctx`、清页缓存与展开态、按锚点定位并分页，沿用 `Begin()` 代数取消旧加载；`ChapterCleaner` / `TitleCleaner` 保持注入方式（类型改为 `ReplacementEngine`）。
- `SearchViewModel`：构造注入类型改为 `ReplacementEngine`；`OnCleanupChanged` 保留为替换净化变化入口（文案「替换净化设置已变更，请重新搜索」），新增 `OnIndexChanged(string status)` 供目录重建后清空结果并显示「目录规则已变更，请重新搜索」。
- `ReaderViewModel`：接入 `_settings.Toc` 的打开回调、`BindIndex`、`DetachBook` 与 `RebuildTocAsync`；`Cleanup` 引用统一改名 `Replacement`。
- `Data`：`LibraryService.OpenBookAsync` 增加可选 `Func<long, Task<TocRuleEngine>>` 解析器参数与 `ReindexBookAsync(bookId, path, detection, engine, progress, ct)`；`BookmarkRepository.UpdatePositionAsync`；`ChapterIndexSerializer` v8；`ChapterIndexCache.TryGetAsync` 增加期望指纹参数。
- `BookLoader.Open` 增加可选 `TocRuleEngine? rules = null`（默认 `TocRuleEngine.Default`）。

### 文件变更清单

```text
新增
  src/InkReader.Core/Rules/RuleOrigin.cs、RuleScope.cs、RegexSafety.cs、RuleTestState.cs
  src/InkReader.Core/Toc/TocRule.cs、TocRuleKind.cs、BuiltinTocRules.cs、TocRuleGuards.cs
  src/InkReader.Core/Toc/TocRuleEngine.cs、TocRuleTester.cs、TocProfiles.cs
  src/InkReader.App/ViewModels/Settings/TocRulesViewModel.cs、TocRuleEditorViewModel.cs
  src/InkReader.App/Views/settings/TocRulesPanelView.xaml(.cs)
  src/InkReader.App/Views/settings/RulePanelStyles.xaml
  tests/.../TocRuleEngineTests.cs、TocProfilesTests.cs（Core）
  tests/.../TocRulesSettingsTests.cs、ReaderTocRulesTests.cs（App）

改名（原 Cleanup → Replacement）
  src/InkReader.Core/Cleanup/ → Replacement/（6 个 Cleanup* 类型 + 命名空间）
  src/InkReader.App/ViewModels/Settings/CleanupViewModel.cs → ReplacementViewModel.cs
  src/InkReader.App/ViewModels/Settings/CleanupRuleEditorViewModel.cs → ReplacementRuleEditorViewModel.cs
  src/InkReader.App/Views/settings/CleanupPanelView.xaml(.cs) → ReplacementPanelView.xaml(.cs)
  tests/.../CleanupSettingsTests.cs → ReplacementSettingsTests.cs（ReaderCleanupTests 相应改名或保留）

修改
  src/InkReader.Core/Chaptering/ChapterIndexer.cs、ChapterIndex.cs、ChapterEntry.cs（如需记录命中规则）
  src/InkReader.Core/IO/BookLoader.cs
  src/InkReader.Data/Serialization/ChapterIndexSerializer.cs、Cache/ChapterIndexCache.cs
  src/InkReader.Data/Repositories/BookmarkRepository.cs、Services/LibraryService.cs
  src/InkReader.App/Services/SettingsStore.cs
  src/InkReader.App/ViewModels/ReaderViewModel.cs、ReaderSession.cs、SearchViewModel.cs
  src/InkReader.App/ViewModels/Settings/SettingsViewModel.cs
  src/InkReader.App/Views/settings/SettingsHomeView.xaml、SettingsPanelView.xaml
  src/InkReader.App/Diagnostics/UiProbe.cs、ProbeTestData.cs、tools/verify.sh
  删除  src/InkReader.Core/Chaptering/ChapterHeadingParser.cs、ChapterRegexes.cs（语义迁入 Toc 引擎与守卫）
```

## 实施计划

### 新增与修改的状态
- 新增配置：`TocGlobalProfile`（`toc.global`）、`TocBookProfile`（`toc.book.{bookId}`）；`ChapterIndex.RulesFingerprint` / `RuleHits`；索引缓存 DTO v8。
- 修改配置：替换净化配置改存 `replace.global` / `replace.book.{bookId}` / `replace.master`，`BuiltinRevision` 3 → 4；`cleanup.*` 仅作一次性只读迁移源。
- 新增界面状态（不落库）：两个面板的 `ActiveTab`、编辑器打开状态、测试状态、目录重建的代数 / 取消令牌 / 防抖任务。
- 修改界面状态：`SettingsViewModel` 页面枚举与 `IsTocEditorOpen / IsReplacementEditorOpen` 参与 `Esc` 分级。

### 如何保持现有行为不变
- 内置目录规则组合必须逐条复现现有 `ChapterHeadingParser` 的判定：先写「默认引擎等价性」测试，把现有 `ChapterStructureTests` / `ChapterIndexerTests` 全部改为经默认 `TocRuleEngine` 运行并通过后，再接规则库与界面；`StripDecoration`、行长上限、空行约束、叙述句 / 卷尾标记守卫、卷归并、重复章节去重都保持原逻辑或迁移到具名守卫并逐条对照。
- 默认引擎 `TocRuleEngine.Default` 供所有不传规则的调用方使用，现有 `LibraryService.OpenBookAsync(path)` 与 `BookLoader.Open(path)` 重载保持原签名与结果。
- 替换净化引擎管线、统计、候选学习、搜索删除区间过滤、朗读跳过逻辑不动；作者话默认正则仅扩充词表，旧默认值通过 `BuiltinRevision` 自动升级且不覆盖用户自定义正则。
- 旧配置迁移保留确认状态、规则 id、学习规则与忽略表；迁移失败（JSON 损坏）按现有容错回退默认值，不阻断启动。
- 旧索引缓存版本 v7 及更早直接按未命中处理，重建后自带新指纹。

### 预计改动分阶段
1. **Core · 规则基础与目录规则**：`Rules/` + `Toc/` + `ChapterIndexer` / `ChapterIndex` 接入；默认引擎跑通全部既有章节结构测试；新增 `TocRuleEngineTests`（内置规则、自建规则、类型、模板、捕获组、优先顺序、守卫、超时 / 无效跳过、指纹稳定性）与 `TocProfilesTests`（默认、容错、顺序、恢复默认、book profile）。
2. **Core · 替换净化改名与扩展**：`Cleanup/` → `Replacement/`、模型去 `Scope` / `BookId`、配置拆分与迁移、作者话正则扩展（Revision 4）；更新既有 `CleanupTests`。
3. **Data**：`ChapterIndexSerializer` v8（指纹 + 命中数）、`ChapterIndexCache` 指纹校验、`LibraryService` 打开解析器与 `ReindexBookAsync`、`BookmarkRepository.UpdatePositionAsync`；测试缓存指纹失效 / 命中、v7 失效、书签重映射。
4. **App · 视图模型与阅读联动**：`ReaderSession.ReplaceIndexAsync`、`ReaderViewModel` 打开与重建流程、`SearchViewModel.OnIndexChanged`、`TocRulesViewModel` / `TocRuleEditorViewModel`、`ReplacementViewModel` 改名与页签拆分、`SettingsStore` 键。
5. **App · 视图与样式**：`RulePanelStyles.xaml` 抽取、`TocRulesPanelView`、`ReplacementPanelView` 改名与页签、`SettingsHomeView` / `SettingsPanelView` 接入、`SettingsViewModel` 导航分级。
6. **探针与文档**：`ProbeTestData` 增加一本用自定义标题格式的书（如 `【1】起风`），`UiProbe` 增加 `diag-toc-rules.txt` 与截图，更新 `diag-cleanup.txt` 为替换净化新分组；`tools/verify.sh` 必需诊断列表加入 `diag-toc-rules.txt`；文档更新在用户确认设计并实现完成后进行（`ui-spec.md` 升 v3.6、`CHANGELOG.md`、`docs/product.md`、`docs/testing.md`、`docs/decisions.md`）。

### 新增自动化测试
- Core `TocRuleEngineTests`：5 条内置规则命中与标题输出；章节 / 卷类型；标题模板与 `$1` / `${name}`；`num` / `unit` / `volume` 捕获解析；本书规则优先于全局、先命中先生效；内置守卫（叙述句、部尾标记、总结 / 感言）；装饰符与 40 字上限；超时 / 非法正则跳过；测试器严格模式（有效 / 无匹配 / 无效 / 超时 / 模板无效）；指纹对启停与编辑敏感、对禁用规则不敏感。
- Core `TocProfilesTests`：默认 5 条启用；缺失补默认、禁用保留；自建规则归属；`ResolveActive` 顺序；恢复内置默认不动自建与本书；JSON 损坏容错。
- Core `ReplacementProfilesTests` / 扩展 `CleanupTests`：全局 / 本书拆分与优先级；作者话新词（作者说 / 请假条 / 卷后语等）与 Revision 4 迁移（旧默认自动升级、自定义保留）；迁移后新旧键并存不重复迁移。
- Data：`ChapterIndexCache` 指纹匹配命中、指纹不一致未命中、v7 缓存未命中、`RuleHits` 往返；`BookmarkRepository.UpdatePositionAsync`。
- App `TocRulesSettingsTests`：两页签切换与默认页签、无书时本书页签状态、规则行 meta、开关 / 新建 / 校验 / 保存 / 删除 / 恢复默认、测试区状态、持久化与重载、配置迁移。
- App `ReaderTocRulesTests`：打开书使用本书规则；修改规则触发重建并保持原文锚点；目录标题与分组刷新；书签重映射；搜索清空提示；重建失败保留旧目录；切书 / 快速连续切换取消旧重建；无书时改规则不重建。
- App `ReplacementSettingsTests`（原 `CleanupSettingsTests` 适配）：确认流程、总开关、统计、候选、编辑器、页签作用域、旧配置迁移；`ReaderCleanupTests` 适配改名与页签。

### 走查探针
- `diag-toc-rules.txt`：设置入口、目录规则面板全局页签（5 条内置 + 命中数）、本书页签（有书 / 无书）、测试区各状态、新建全局规则后测试书目录变化、切书全局生效 / 本书不生效、停用内置规则后重建、位置与书签保持、恢复默认。
- `diag-cleanup.txt` 适配替换净化页签与文案；新增截图：目录规则全局 / 本书 / 编辑器 / 夜间；替换净化全局 / 本书 / 夜间。
- 探针仍使用临时数据库与临时目录，不触碰正式库。

### 风险
- **默认规则等价性**：把现有命令式解析拆成「正则 + 捕获组 + 模板 + 守卫」时，中文数字、空格归一、同行卷章、装饰符与守卫的边界容易差一个字符；用现有全部 `ChapterStructureTests` 作为回归基线，任何差异先修规则再继续。
- **重建开销与并发**：大书重建索引约秒级；必须后台执行、可取消、防抖合并，并用代数丢弃过期结果；重建期间用户继续阅读旧索引，切换时以全局字符偏移为锚点，避免位置漂移。
- **书签 / 进度坐标失效**：索引变化后旧章序号失效，需要按全局偏移重映射书签并立刻保存进度，否则重开书会跳到错误位置。
- **缓存指纹**：指纹必须覆盖所有影响标题识别的启用规则字段及顺序，遗漏会导致规则改了仍命中旧缓存；用「修改规则 → 缓存失效」测试锁定。
- **规则编辑器体验**：目录规则暴露了捕获组 / 模板 / 整行锚定等概念，文案和测试区必须让用户不写正则也能通过示例理解结果；保持「整行匹配、模板可留空、正则无效 / 超时 / 模板错误明确提示」。
- **改名与迁移**：`Cleanup` → `Replacement` 涉及 29 个文件与探针断言，纯机械改动靠编译与全量测试兜底；旧配置迁移逻辑需覆盖「全局自建 + 仅本书自建 + 学习规则 + 忽略表 + 修订号」组合。
- **XAML 样式抽取**：`CleanupPanelView.xaml` 的本地样式迁到共用字典时，容易漏掉 `StaticResource` 引用导致运行期资源找不到；抽取后两个面板逐一走查四套主题。

## 设计确认

- 2026-12-23：用户确认本工作项的范围、设计与两个待确认问题的答复：
  1. 内置目录规则「特殊条目」移除 `请假条 / 完本感言 / 上架感言`，改由替换净化「作者话折叠」识别与折叠；
  2. 目录规则修改后立即在后台重建当前书索引（同时保持原文阅读位置与书签）。

## 实施结果

### 实际交付

- **共用规则基础**：`src/InkReader.Core/Rules/Rules.cs`（`RuleOrigin` / `RuleScope` / `RuleTestState` / `RegexSafety`）；新增 `Chaptering/ChapterUnits.cs`；`ChapterIndex` 增加 `RulesFingerprint` 与 `RuleHits`。
- **目录规则（Core.Toc）**：`TocRule.cs`（模型、`TocMatchResult`、`TocRuleGuards` 防误判）、`BuiltinTocRules.cs`（5 条内置规则，「特殊条目」已移除请假条 / 完本感言 / 上架感言）、`TocRuleEngine.cs`（编译快照、整行锚定、模板校验 `ValidateTemplate`、`Fingerprint`、`Default` / `Empty`）、`TocProfiles.cs`（全局 / 本书配置、`ResolveActive`、`ResetBuiltinsToEnabled`）、`TocRuleTester.cs`（严格模式逐行测试）。
- **索引与缓存**：`ChapterIndexer.BuildIndex(..., TocRuleEngine? rules = null)` 改用规则引擎并累计 `RuleHits`；删除 `ChapterHeadingParser.cs` / `ChapterRegexes.cs`；`BookLoader.Open(..., TocRuleEngine? rules = null)`；`ChapterIndexSerializer.CurrentVersion = 8`（DTO 增加 `RulesFingerprint` / `RuleHits`）；`ChapterIndexCache.TryGetAsync(..., expectedRulesFingerprint)`；`LibraryService.OpenBookAsync(..., tocRuleResolver)` 与 `ReindexBookAsync`；`BookmarkRepository.UpdatePositionAsync`。
- **替换净化（Core.Replacement，原 Cleanup）**：`Cleanup/` → `Replacement/` 整体改名（6 个类型 + 命名空间）；`ReplacementRule` 去掉 `Scope / BookId`；`ReplacementProfiles` 拆分 `ReplacementGlobalProfile`（`BuiltinRevision = 4`）与 `ReplacementBookProfile`，`ResolveActive` 顺序「本书（学习 → 自建）→ 全局（内置 → 自建）」；`BuiltinReplacementRules` 作者话正则扩展（请假条 / 请假申请 / 请假通知、卷后语 / 卷尾语 / 卷末语 / 卷后记 / 卷尾闲话 / 卷末闲话 / 卷后总结 / 卷后说明 / 卷尾说明、写在卷末、作者君有话说等）并保留历史默认用于自动升级；新增 `ReplacementLegacyMigration.cs`（旧 `cleanup.*` 只读迁移，旧全局中 `Scope = Book` 的自建规则按 `BookId` 拆入各本书配置）。
- **App 视图模型**：新增 `TocRulesViewModel` / `TocRuleEditorViewModel`（两页签、规则行 meta 命中统计、编辑校验、150ms 防抖测试、未保存修改确认、恢复内置 / 恢复此规则默认、本书规则随书载入、`Changed` 事件）；`CleanupViewModel` / `CleanupRuleEditorViewModel` → `ReplacementViewModel` / `ReplacementRuleEditorViewModel`（全局 / 本书两个规则集合、确认卡与候选卡按页签显示、新建默认跟随页签、自建规则改范围在全局与本书间移动）；`SettingsViewModel` 新增 `Toc` / `Page.Toc` / `IsTocOpen` / `IsTocEditorOpen` / `OpenTocCommand`，`Cleanup` 系列改名 `Replacement`，`BackToHome` / `CloseSubPage` / `HandleEscape` 支持两个面板的编辑态分级。
- **阅读联动**：`ReaderViewModel.OpenBookAsync` 打开书时经规则解析器载入本书规则并 `BindIndex`；`OnTocRulesChanged` → 250ms 防抖 `DebounceRebuildTocAsync` → `RebuildTocAsync`（toast「正在重新识别目录…」→ `ReindexBookAsync` → 书签按全局偏移重映射并写回 → `Session.ReplaceIndexAsync(newBook, anchor)` → 重建目录 / 书签 / 搜索提示 / 命中统计 → 立即保存进度 → toast「目录已更新：N 章 · M 卷」；失败 toast「重新识别失败：…」并保留旧目录）；`ReaderSession.ReplaceIndexAsync`；`SearchViewModel.IndexChangedStatus` / `OnIndexChanged`；`ReplacementChangedStatus = "替换净化设置已变更，请重新搜索"`。
- **视图与样式**：新增 `RulePanelStyles.xaml`（合并进 `App.xaml`）、`TocRulesPanelView.xaml(.cs)`；`CleanupPanelView` → `ReplacementPanelView` 重写为两页签 + 编辑器绑定；`SettingsHomeView` 5 个入口（新增「目录规则」、替换净化更名与副标题 / 待确认药丸）；`SettingsPanelView` 挂载 `SubToc` / `SubReplace`；`Styles.xaml` 新增 `OverlayScrollViewer`（浮层滚动条不占布局宽度），`PanelSet` 改用它，`ReplaceTabHost` / `TocTabHost` 供探针测量页签宽度。
- **探针与验证脚本**：`ProbeTestData` 新增测试书「格式试验」（3 章 `【1】起风` / `【2】落雨` / `【3】归人`）；`UiProbe.DumpCleanupAsync` 重写为替换净化两页签走查，并保留阅读页作者话折叠条 / 搜索过滤 / 夜间折叠条检查；新增 `DumpTocRulesAsync`（输出 `diag-toc-rules.txt` 与截图 `23-*` / `24-*`）；`tools/verify.sh` 必需诊断文件加入 `diag-toc-rules.txt`；探针新增页签宽度断言（`diag-cleanup.txt`「③ 页签宽度不随滚动条变化」「⑥ 管理态页签宽度稳定」、`diag-toc-rules.txt`「①b 页签宽度稳定」）。
- **文档**：`docs/design/ui-spec.md` v3.6（§3.15 改写、新增 §3.16、修订表 / 组件索引 / §4.3 / §5 / §7 同步）；`CHANGELOG.md`、`docs/product.md`、`docs/testing.md`、`docs/decisions.md`（DEC-024）、`docs/conventions.md`（§13）。

### 与设计的差异

- 标题模板 `${num}` 展开口径为 .NET 正则替换原样输出捕获文本（例如捕获 `二` 得到 `二`，不做数字归一）；数字归一（`ChapterNumerals`）只用于编号解析与重复章节判定。测试区对未知捕获组提前报「标题模板无效：未找到捕获组 …」并禁止保存；运行期非法模板回落整行原文。
- `TocRuleGuards` 与 `TocMatchResult` 直接放在 `TocRule.cs`，未单独拆出 `TocRuleGuards.cs`；`Core.Rules` 合并为单个 `Rules.cs`。
- 修正了内置规则编辑器的类型分段控件缺陷：禁用状态下点选另一类型时原实现只 `return`，导致两个单选项同时选中；现改为拨回规则原本类型（已补回归断言）。
- 设置面板滚动条由占位列改为浮层（`Styles.xaml` 新增 `OverlayScrollViewer`，供 `SettingsPanelView.PanelSet` 使用）：用户验收发现右侧滚动条出现时会挤压页签与卡片宽度，滚动条消失后宽度又跳回；现改为滚动条与内容同格、靠右并向右越出 6px 落在抽屉右侧留白，内容宽度恒定（探针页签宽度断言已补）。
- 测试区超时输入使用 39 字（`38 × 'a' + 'b'`）：40 字以上行按规则不参与识别，验证超时需在 40 字上限内构造输入。
- 未修改 `docs/design/prototype/index.html`（本工作项不包含原型改造，UI 规范 §3.15 / §3.16 正文为准）。

## 自动化验证结果

- 运行 `bash tools/verify.sh`（2026-12-23），四关全部通过：
  `ALL GREEN: build 0 warnings, architecture rules ok, tests passed, probe diag clean, production data untouched.`
  - 编译：0 警告 0 错误；
  - 架构规则：通过（`MainWindow.xaml.cs` 123 行，上限 150）；
  - 测试：Speech 210、Core 247、Data 21、App 328，共 806 个全部通过；新增 Core `TocRulesTests`，App `TocRulesSettingsTests` / `ReaderTocRulesTests`，重写 / 新增 Core `ReplacementTests` 与 App `ReplacementSettingsTests`，扩展 `ChapterIndexCacheTests`、`ReplacementTests`（迁移 / 修订 4）；
  - 探针：14 个诊断文件齐全、无 `FAIL`、无 `probe-error.txt`，正式数据库与朗读缓存未被修改；`diag-cleanup.txt`（替换净化）与 `diag-toc-rules.txt`（目录规则）全部 `OK`；验收修正后再次运行全绿（新增页签宽度断言：`diag-cleanup.txt`「③ 页签宽度不随滚动条变化」「⑥ 管理态页签宽度稳定」与 `diag-toc-rules.txt`「①b 页签宽度稳定」）；新增截图 `23-toc-rules-global-nobook.png`、`23b-toc-rules-global.png`、`24-toc-editor-invalid.png`、`24b-toc-editor-new.png`、`24c-toc-rules-book-tab.png`、`24d-toc-rules-night.png` 与替换净化系列 `17-replace-*` / `18*-replace-*` / `19*-replace-*` / `20-reader-note-*` / `21-search-*` / `22*-replace-*`。

## 缺陷记录

用户验收缺陷（2026-12-23）：
- **设置面板右侧滚动条挤压页签与卡片宽度**：在「替换净化」「目录规则」面板中，内容较长出现滚动条时（如全局规则页签），页签与卡片整体变窄约 10px；切到内容较短的本书规则页签滚动条消失后宽度又跳回，切换时界面左右抖动。根因是设置面板 `ScrollViewer` 的纵向滚动条占据布局列宽（滚动条宽 10px），内容区宽度随滚动条显隐在 298 / 288 之间变化。修复：`Styles.xaml` 新增 `OverlayScrollViewer` 模板，滚动条与 `ScrollContentPresenter` 放在同一格、靠右并向右越出 6px 落在抽屉右侧 12px 留白内，不占布局列宽；`SettingsPanelView.PanelSet` 改用该模板。验证：探针 `diag-cleanup.txt`「③ 页签宽度不随滚动条变化」（全局有滚动条 = True / 本书无滚动条 = False，页签宿主宽均 284.7 = 滚动区宽 296.7 − 12）与「⑥ 管理态页签宽度稳定」、`diag-toc-rules.txt`「①b 页签宽度稳定」全部 OK；截图 `18-replace-managed.png` / `18b-replace-rules.png` 中页签与卡片左右边缘对齐、滚动条位于右侧留白。
  - 修复过程中一度出现启动报错：浮层模板里 `ScrollBar.Value` 绑定 `ScrollViewer.VerticalOffset` / `HorizontalOffset`（只读依赖属性）未显式指定 `Mode=OneWay`，而 `ScrollBar.Value` 默认双向绑定，XAML 解析抛 `XamlParseException`（`window.Show()` 时实例化模板即失败）；已在两处绑定补 `Mode=OneWay`，并把该坑写入 `docs/conventions.md` §13 第 9 条。
  - 面板加宽后排版探针「⑥b 段首缩进」因 `UniformGrid` 分列按物理像素向上舍入出现 0.67px 越界（界面显示正常，分段完整在槽内），按 `docs/testing.md` 约定把容差从固定 0.5 改为 `1 / DpiScale`（并输出两位小数便于核对）。

自动化验证阶段修正（首轮交付前）：
- 内置规则编辑器在类型禁用时点选另一类型会导致「章节 / 卷」两个单选项同时选中；已改为拨回原类型并补充断言。
- 探针「新建全局规则」的保存提示被随后后台重建的 toast 覆盖；已改为保存返回后立即读取「规则已保存」，再等待 `Reader.PendingTocRebuild` 对齐重建完成。

## 用户验收步骤

### 验收环境
- 操作系统：Windows 11
- 窗口尺寸：1180 × 760（四套主题均可）
- 测试书：书架中任选一本带 `第X章` 标题的 TXT；另准备一本标题为 `【1】起风` 这类格式的 TXT（或使用任意无标准章节标题的书）

### 场景 A：设置入口与目录规则全局页签
1. 打开抽屉 › 设置，查看「更多设置」。
2. 预期：依次为 排版 / 朗读设置 / 目录规则 / 替换净化 / 点击区；「替换净化」副标题为「水印 · 广告 · 作者话 · 标题后缀」，未确认时带「待确认」药丸；「目录规则」副标题为「章节 · 卷 · 正则规则」。
3. 打开一本带 `第X章` 标题的书，进入 设置 › 目录规则 › 全局规则。
4. 预期：顶部两段页签「全局规则 | 本书规则」；当前书信息块显示书名与「已识别 N 章 · M 卷」；5 条内置规则全部启用，meta 显示「章节 · 已识别 N 章」/「卷 · 已识别 M 卷」/「未命中」。
5. 切到「本书规则」页签。
6. 预期：当前书没有本书规则时显示「还没有本书规则」；关闭书后再进入，只显示提示「打开一本书后可配置本书规则；本书规则只对当前书生效，并在匹配时优先于全局规则。」，不显示规则列表、「+ 新建」与计数。

### 场景 B：目录规则编辑器与测试区
1. 在目录规则全局页签点击任一内置规则。
2. 预期：进入「编辑规则」三级页；类型与适用范围选中态固定（再点另一项不会改变）；可「恢复此规则默认值」，无「删除规则」。
3. 在「试试这条规则」粘贴多行示例（含一行标题、一行正文、一行超长正文）。
4. 预期：约 0.15 秒后预览只列出命中行（`章节 · 标题` 或 `卷 · 标题`），状态行「识别 N 行」；清空示例恢复占位提示。
5. 依次把正则改成非法正则、`^(a+)+$`（示例输入 39 个字符，末尾为非 a 字符）、把模板改成 `${missing}` 并输入示例。
6. 预期：分别显示「正则表达式无效：…」「匹配超时，请简化规则」「标题模板无效：…」，预览隐藏且「保存规则」禁用。
7. 修改任一字段后点返回或按 Esc。
8. 预期：弹出「放弃未保存的修改？」，确认后回规则列表且修改未保存。

### 场景 C：新建目录规则与全局 / 本书作用范围
1. 准备一本含 `【1】起风`、`【2】落雨`、`【3】归人` 三行标题的 TXT，先打开一次（此时目录为「全文」）。
2. 目录规则 › 全局规则 ›「+ 新建」：名称「方括号章节」、类型「章节」、正则 `^【(?<num>\d+)】(?<title>.+)$`、模板 `第${num}章 ${title}`；示例粘贴 `【1】起风`，确认预览「章节 · 第1章 起风」后点「创建规则」。
3. 预期：toast「规则已保存」，列表末尾出现「方括号章节 [自建]」；约 0.25 秒后底部提示「正在重新识别目录…」并很快提示「目录已更新：3 章 · 0 卷」；目录变为第1章 起风 / 第2章 落雨 / 第3章 归人；重建完成后规则行 meta 为「章节 · 已识别 3 章」。
4. 关闭本书，再打开同一本书。
5. 预期：底部提示「章节索引缓存命中，秒开」，目录仍为按新规则识别的 3 章（缓存带规则指纹）。
6. 修改「方括号章节」的模板为 `第${num}回 ${title}` 并保存；关闭书再重新打开。
7. 预期：旧缓存失效重建，目录变为第1回 起风 等；换另一本含 `【1】…` 格式的书打开，全局规则同样生效。
8. 切到本书规则页签 ›「+ 新建」，新建一条只匹配 `【2】` 的规则（例如正则 `^【2】(?<title>.+)$`、模板 `本书章 · ${title}`）并保存。
9. 预期：保存后自动重建，目录第 2 章变为「本书章 · 落雨」，第 1、3 章仍由全局规则识别；规则行带「自建」「仅本书」标签且 meta 为「章节 · 已识别 1 章」。
10. 关闭本书，改打开另一本书。
11. 预期：本书规则页签为空，那本书的目录不出现「本书章 · 落雨」；再打开原书，本书规则随书载入并继续优先生效。

### 场景 D：修改目录规则后的阅读位置、书签与搜索
1. 打开一本 `第X章` 标题的书，翻到第 2 章中途页添加一条书签；搜索一个常见词留下搜索结果。
2. 进入 目录规则 › 全局规则，停用内置规则「中文章节」的开关。
3. 预期：底部提示「正在重新识别目录…」，完成后提示「目录已更新：1 章 · 0 卷」，目录变为「全文」；阅读页仍停在原来那段原文所在的页面（不会跳回章首）；书签仍指向同一段原文；已显示的搜索结果被清空，状态行显示「目录规则已变更，请重新搜索」；规则行 meta 变为「章节 · 已停用」。
4. 重新打开「中文章节」开关。
5. 预期：目录恢复为 3 章与原标题，仍停在原文字符偏移对应的页面；书签仍指向同一段原文；摘要恢复「已识别 3 章 · 0 卷」。

### 场景 E：目录规则保存 / 恢复默认 / 删除
1. 目录规则 › 全局规则底部点击「恢复内置规则默认」→ 确认「恢复默认」。
2. 预期：toast「内置规则已恢复默认」，5 条内置规则恢复初始并全部启用；全局自建规则与本书规则保留；当前书重新识别。
3. 点击任一全局自建规则，在编辑页点「删除规则」。
4. 预期：确认框正文为「「规则名」将从所有书籍移除。」；确认后 toast「规则已删除」，回规则列表，规则不再出现。
5. 在本书规则页签删除一条本书自建规则。
6. 预期：确认框正文为「「规则名」将从当前书籍移除。」；删除后只影响当前书，切换到其他书不显示。

### 场景 F：替换净化改名、两页签与旧配置迁移
1. 打开 设置 › 替换净化。
2. 预期：标题为「替换净化」；顶部顺序为 返回条 → 总开关卡 → 本书统计卡 → 「全局规则 | 本书规则」页签 → 说明行；全局页签含确认卡（或弱提示）、7 条内置规则与全局自建规则、底部「恢复内置规则默认」；本书页签有书时显示候选水印卡与本书规则（本书学习 → 本书自建），无书时只显示提示。
3. 在全局页签「+ 新建」一条规则并保存，换一本书打开。
4. 预期：该规则换书后仍在全局页签生效；在本书页签「+ 新建」的规则只对当前书生效、不出现在另一本书的本书规则列表。
5. 将一条全局自建规则编辑为「仅当前书」并保存。
6. 预期：规则从全局页签消失，出现在本书页签并同时带「自建」「仅本书」标签。
7. 若是从旧版本升级：首次进入替换净化。
8. 预期：确认状态、总开关、原全局自建规则、原「仅本书」自建规则（进入对应书时可见）、本书学习水印规则与已忽略候选都保留并归入对应页签，无需手动操作。

### 场景 G：非正文文本（作者话 / 请假条 / 卷后语）折叠
1. 打开一本含 `作者说：…`、`请假条：…`、`卷后语：…` 或 `卷尾语：…` 等段落的 TXT，确认 7 条内置规则并打开总开关。
2. 预期：这些段落与 PS / 月末总结一样折叠为一条 `▸ 作者话 · N 字 · 点按展开`，其后直到章末都属于同一处折叠；点按展开为小字正文，再点收起，原文位置不跳回章首。
3. 在搜索中搜索被折叠的作者话里出现过的词。
4. 预期：结果照常列出；点击命中自动展开该处作者话并高亮命中词；搜索被删除的水印 / 导航 / 广告文本时为 0 处。
5. 若从旧版本升级且已确认过内置规则：内置作者话正则自动升级为包含请假条 / 卷后语的新默认值；若之前手动改过作者话正则，则保持你的自定义值不变。

### 场景 H：四套主题与回归
1. 在纸白 / 护眼 / 羊皮纸 / 夜间四套主题下分别打开 目录规则、替换净化 两个面板及各自的规则编辑器、测试区与确认框。
2. 预期：文字、标签、页签、规则行、测试区预览与状态行均清晰可读，无写死色值导致的黑底黑字或低对比。
3. 回归检查：目录卷分组折叠 / 吸顶、翻页、搜索、朗读、九宫格点击区、页眉页脚排版与升级前一致；打开书在未修改规则时目录与升级前完全一致。
4. 打开一本已导出水印 / 作者话统计的书，在 设置 › 替换净化 的全局规则页签（内容较长、右侧出现滚动条）与本书规则页签（内容较短、无滚动条）之间来回切换；再在 设置 › 目录规则 两个页签之间切换。
5. 预期：页签与卡片左右边缘始终对齐、宽度不随右侧滚动条出现或消失而变化；滚动条位于抽屉右侧留白内，不遮挡卡片与文字。

### 验收反馈请提供
- 通过 / 哪一步失败；看到的实际结果；视觉问题尽量附截图或录屏。
