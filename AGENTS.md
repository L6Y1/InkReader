# InkReader Agent 工作规程

> 协作模式：**1 名人类产品决策/验收者 + AI 编码 Agent**。本文件只规定流程、分支与边界；细节按需阅读对应文档。

## 1. 项目结构

- `src/InkReader.Core`：纯逻辑（编码识别、目录规则、替换净化、分页、搜索、设置模型）
- `src/InkReader.Data`：SQLite 仓储与书架服务
- `src/InkReader.Speech`：纯 `net10.0` 朗读层（断句、分析、合成、缓存、平台扩展）
- `src/InkReader.App`：WPF 桌面界面（MVVM、主题令牌、自绘控件、走查探针）
- `tests/`：四个对应 xUnit 测试项目；`tools/verify.bat` / `tools/verify.sh`：编译 / 静态门禁 / 单测 / 探针门禁脚本

## 2. 核心铁律

1. **手动测试优先于提交**：任何改动跑通验证后，**一律停在未提交状态交用户手动测试**；未经用户明确指示，绝不执行 `git commit`、`git push`、提 PR 或打 tag。
2. **默认零文档改动**：全仓只允许存在 5 个入库 Markdown 文件（`AGENTS.md`、`README.md`、`CHANGELOG.md`、`docs/ui-system.md`、`docs/architecture.md`）外加不入库的根目录 `.task.md`（`verify.sh` 拦截多余 `.md` 与超限行数）。**日常任务禁止修改 `AGENTS.md`、`docs/ui-system.md`、`docs/architecture.md`**（仅在新增全局令牌/通用控件/新页面规格时改 `ui-system.md`；仅在踩到新的反直觉硬坑时往 `architecture.md` 追加 ≤3 行）。
3. **代码与脚本即真源**：不在文档中抄写类名、存储键、单测数量或截图清单；能写进 `tools/verify.sh` 静态拦截的规则不靠文档叮嘱。
4. **只在真实分歧时提问**：无重大歧义时自行采用合理假设并明确列出。

## 3. 首轮必做动作（Step 0）与三轨流程（S / M / L）

收到编码类需求后，**修改任何文件前**必须在仓库根目录依次执行：
1. 查 `git status -sb`：① 若在 `main`，先同步 `origin/main` 并切出 `git checkout -b work/batch-MMDD`（L 任务用 `work/<feature>`）；② 若已在 `work/*` 且留有**上一项任务**的未提交改动，先停下询问用户是否打本地 Commit 存档，禁止把两项任务混在同一脏工作区。
2. 若根目录存在 `.task.md`，先读首行「分支与状态」（若属已完结旧任务或与当前分支不符，**直接删除 `.task.md`**，勿被旧任务误导）；改 UI / XAML **必读** `docs/ui-system.md`；改代码 / 排版 / 朗读 / 规则 / 探针 **必读** `docs/architecture.md`。
3. **首条回复第一行必须亮牌**：`【轨道：Track S/M/L｜分支：work/...】`（纯问答除外）。

**量化定轨（满足任意一条即禁走 Track S，必须升为 M 或 L；拿不准一律走 M）**：
- 新增设置项、数据库表/列、或新的面板/弹层/菜单项；
- 预计改动 >3 个代码文件或跨越 ≥2 个工程项目；
- 交互/方案存在 ≥2 种合理做法需要用户取舍。

| 轨道 | 适用场景 | 确认节奏 | 流程 |
|---|---|---|---|
| **Track S** | Bug 修复、局部微调、小重构 | 0 前置确认 | 补回归单测/探针断言 + 修复 → `tools\verify.bat --smart` → 汇报根因与 1–2 个手工复验点 → **停在未提交态**等用户实测 |
| **Track M** | 常规新功能、跨模块改动 | 1 次对齐 | 按下方 5 行模板输出 15–20 行短卡片（同步覆写 `.task.md`）→ **本轮立即停手等确认（禁同轮改代码）** → 编码 + 测试/探针 → `tools\verify.bat --smart` → 交手工验收 |
| **Track L** | 全新子系统、重交互探索 | 2 次确认 | 覆写 `.task.md`：① 对齐边界并在 `work/<feature>` 搭真实 WPF 界面骨架出图，**停手等第 1 次确认**（不维护 HTML 原型）；② 完整实现底层逻辑与探针切片 → **无参全量 `tools\verify.bat`** → 交手工验收 |

Track M 对齐卡模板（覆写到根目录 `.task.md`，15–20 行以内；切勿漏写前导点建成 `task.md`）：
- **分支与状态**：`work/...`｜`待确认`（确认后改 `进行中`；任务归档提交或提 PR 前删除 `.task.md`）
- **做什么**：...
- **不做**：...
- **UI 与行为要点**：...
- **验收点（5–8 条可观察结果）**：...

- **硬停顿与验收边界**：Track M / L 处于「待确认」时严禁提前写业务代码；自动化通过只代表代码符合自动检查，**不等价于用户验收通过**。

## 4. Git 分支与中途变更调度

- **禁止直改或本地合并 `main`**：开新分支前先同步 `origin/main`；所有改动在 `work/*` 分支开发（`verify.sh` 静态拦截 `main` 上的脏改动与本地超前提交），推送后走 **GitHub PR** 合入 `main`；已推送分支禁 rebase / force push。
- **S 与 M 同车（批次分支 `work/batch-MMDD` 或主题名），L 专车（`work/<feature>`）**：
  - 高频 S / M 共用同一批次分支，每项经用户手动测试并指示提交后删除 `.task.md`、打 1 个本地存档 Commit；若用户测完直接提下一项而未提提交，先提醒是否打本地 Commit 存档以便后续独立回退。
  - L 任务独占特性分支；若当前批次分支已有 S/M 提交，先跑全量验证推送提 PR 清台（或封存批次分支回 `main`），再从 `main` 开 `work/<feature>`。
  - 若当前分支 0 提交就原地升级为 L，丢弃试探改动后直接 `git branch -m work/<feature>`。
- **任务升级与中途插曲**：
  - S 排查发现实为 M/L：立即停手并撤销试探改动，补发对齐卡（升 M 留原批次分支；升 L 先清台再开专车）。
  - L 中途遇**无关小问题**：不阻塞则记入 `.task.md` 末尾待办栏，不动代码；阻塞必立刻修则用 `git worktree` 基于 `main` 旁路热修提 PR，L 分支再同步 `main`。
  - L 中途遇**需求变更**：① **纠偏型**（不改则当前核心功能残缺）→ 更新 `.task.md` 验收点确认后在当前 L 分支原地改（独立旧提交先回退再写，不叠废代码）；② **生长型**（基础闭环已可用，追加新能力）→ 先将当前 L 分支收口提 PR 落袋（或切叠栈子分支 `work/<L>-<addon>`），严禁塞进主 L 分支。

## 5. 验证门禁、提交与 CHANGELOG

- **内环与 S / M 交测**：仓库根目录执行 `tools\verify.bat --smart`（Windows PowerShell 5.1 **禁写 `&&`**，请分步执行或用 `;`；Bash 用 `bash tools/verify.sh --smart`）；**严禁**因报错、超时或找不到 `bash` 而擅自退化为只跑 `dotnet build` / `dotnet test` 绕过门禁。
- **Track L 交测与推送 / 提 PR 收口前**：**必须**清理 `.task.md` 并运行无参全量 `tools\verify.bat`（或 `bash tools/verify.sh`）直至输出 `ALL GREEN`（全部诊断文件无 `FAIL`、无 `probe-error.txt`、正式数据库与朗读缓存未改动）。
- **Commit Message**：按「现象 / 根因 / 改动 / 验证」四段编写，带具体数字（测试数、对比度等）；文档中引用提交不写裸哈希。
- **`CHANGELOG.md`**：仅在有用户可感知的**产品大方向改动**时更新 `[Unreleased]`（合并同主题条目；禁写反引号代码、类名/文件名、`px`/`ms` 数值、设置键与内部实现，`verify.sh` 会静态拦截）：
  - 正确：`- 修改目录规则后自动重新识别当前书目录，保持原阅读位置与书签`
  - 错误（拦截）：`` - `TocRulesViewModel` 经 250ms 防抖重建目录并写 `toc.book` ``

## 6. 按需阅读与发版

| 场景 | 文档 |
|---|---|
| 跨对话续接当前未完任务 | `.task.md`（若存在且首行分支匹配） |
| 修改 UI、主题、交互或布局 | `docs/ui-system.md` |
| 修改代码、排版、朗读、规则引擎或探针 | `docs/architecture.md` |
| 了解项目概况、构建命令与产品边界 | `README.md` |
| 发版（仅用户明确要求时） | 按 `installer/build-installer.bat` 顶部 SOP 在 `work/release-vX.Y.Z` 更新 `Directory.Build.props` 与 `CHANGELOG.md`、全量验证通过后走 PR 合入 `main` 打 `vX.Y.Z` tag 并打包验证 |
