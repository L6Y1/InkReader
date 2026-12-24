# CHG-20261223-02 验证分层与探针切片化

状态：待用户验收

## 目标

让日常编码与验收修复的中间轮次不必反复跑整套 UI 走查：探针支持按场景切片独立运行，验证脚本支持按切片执行或跳过探针，同时保留「工作项首次交付用户验收前、提交前」的完整四关全量验证兜底。

## 包含

- **探针切片化（`src/InkReader.App/Diagnostics/UiProbe.cs`）**：
  - 支持环境变量 `INKREADER_PROBE_ONLY`（逗号分隔切片名；未设置、空串或 `all` 表示全量；忽略大小写与首尾空白）。非法切片名写入 `probe-error.txt` 并正常关窗退出，使校验脚本能立即报错。
  - 将现有走查整理为 13 个命名切片，覆盖全部 14 个诊断文件：

    | 切片名 | 产出诊断文件 | 来源 |
    |---|---|---|
    | `reader` | `diag.txt` | 启动页书架守卫、默认书《灯下漫记》满页排版与跳章章名一致性及基础截图 |
    | `tapzones` | `diag-tapzones.txt` | `DumpTapZonesAsync` |
    | `chrome` | `diag-chrome.txt` | `DumpChromeTrigger` |
    | `bottom` | `diag-bottom.txt` | `DumpBottomBar` |
    | `running` | `diag-running.txt` | `DumpRunningBands` |
    | `typo` | `diag-typo.txt` | `DumpTypoPanelAsync` |
    | `jumpback` | `diag-jumpback.txt` | `DumpJumpBackAsync` |
    | `tts` | `diag-tts.txt` | `DumpTtsPanelAsync` + `DumpDoubaoTtsAsync`（合并为一次写出，不再 `AppendAllLines`） |
    | `voice` | `diag-voice.txt` | `DumpVoiceSettingsAsync` |
    | `select` | `diag-select.txt` | `DumpSelectionAsync` |
    | `toc` | `diag-toc.txt`、`diag-contrast.txt` | `DumpTocScrollAsync` + 目录/书签/搜索截图与 `CheckListContrast` |
    | `cleanup` | `diag-cleanup.txt` | `DumpCleanupAsync` |
    | `toc-rules` | `diag-toc-rules.txt` | `DumpTocRulesAsync` |

  - **切片自包含（Setup / Teardown）**：每个切片执行前统一执行环境复位，并自行保证前置条件，不再依赖排在它前面的切片留下的现场：
    - 界面状态复位：关闭抽屉、回到书架或打开指定测试书（按切片声明）、主题还原为纸白、关闭悬浮边栏/弹层、清空搜索关键字。
    - 业务与配置状态复位：通过 `SettingsStore` / 设置对象把临时库中的替换净化配置、目录规则配置、朗读模式与云端凭据/角色配置重置为默认初值并重新载入内存视图模型，保证 `cleanup` 的「未确认」初态、`toc-rules` 的「5 条内置规则且未打开书」初态、`tts` 的「系统朗读且未配置密钥」初态在任意顺序与任意单独运行下都成立；`select` 依赖的书签、`toc` 依赖的书架与当前章位置等由各切片 Setup 自行准备。
    - 收尾放在 `finally`：停止本切片启动的朗读、还原主题与抽屉、不留阻塞后台任务。
  - 探针收尾（`_window.Close()`）与 `probe-error.txt` 异常记录保持原有机制不变；部分切片运行只产出本次所跑切片的诊断文件与截图。
- **验证脚本参数化（`tools/verify.sh`）**：
  - 无参 `bash tools/verify.sh`：行为与现状完全一致（编译 0 警告 → 架构规则 → 全量单测 → 全量探针，校验 14 个诊断文件齐全、无 `FAIL`、无 `probe-error.txt`、正式数据库与正式朗读缓存未修改）。
  - `bash tools/verify.sh --probe <a,b,c>`（逗号分隔，支持 `--probe=a,b` 与重复 `--probe`，逗号与切片名首尾空白自动处理）：跑第 1、2 关与第 3 关**全量单元测试**，第 4 关设置 `INKREADER_PROBE_ONLY` 只跑指定切片；第 4 关只要求「本次所跑切片对应的诊断文件」存在且无 `FAIL`、无 `probe-error.txt`，同样校验正式数据库与正式朗读缓存未被修改。每次运行前显式删除 `artifacts/verify/` 下的旧诊断文件（`diag*.txt` 与 `probe-error.txt`）并检查删除退出码，杜绝旧诊断文件残留造成误判（不做目录级 `rm -rf`）。
  - `bash tools/verify.sh --skip-probe`：只跑第 1～3 关（编译 + 架构规则 + 全量单测），不启动 GUI 窗口，供内环快速验证使用。
  - 参数非法（未知选项、未知切片名、`--probe` 后无参数、与 `--skip-probe` 冲突）时打印用法并以非零退出码立即失败。
- **验证流程分层（`AGENTS.md`、`docs/testing.md`，并在 `docs/decisions.md` 记录决策）**：
  - 新增「改动范围 → 建议探针切片」速查表，以及「共享敏感路径 → 必须全量探针」清单（至少包含 `src/InkReader.App/Themes/`、`Styles.xaml`、`App.xaml.cs`、`MainWindow.*`、`Controls/PageView*`、`Text/`、`Services/` 公共导航与外壳绑定、`ShellViewModel*` 等；具体清单在阶段 2 实施计划中核对源码路径后写定）。
  - 三档规则写入文档：
    1. **编码内环（每完成一个逻辑块）**：跑全量单元测试（或 `--skip-probe` 脚本）+ 改动相关切片（`--probe <...>`）；命中共享敏感路径时跑全量探针。
    2. **验收修复中间轮次（用户验收反馈 bug，修完交回用户复验前）**：按第 5 节「需要确认的问题」用户选定的口径执行。
    3. **工作项首次交付用户验收前、以及用户要求提交前**：必须运行无参 `bash tools/verify.sh` 完整验证并通过。

## 不包含

- 不改变任何产品功能、UI 视觉、业务行为或用户可见文案。
- 不放宽现有任何探针断言与单元测试断言；除为切片独立所做的 Setup/Teardown 与 `diag-tts.txt` 合并写盘外，不改写检查口径。
- 不做全量 `Task.Delay` 的条件轮询大重构（303 处固定等待的耗时治理留作后续独立工作项，本工作项只消除切片独立性所必需的等待问题）。
- 不调整单元测试项目结构，不引入新测试框架，不引入 CI 配置。
- 不处理其他 `待用户验收` 工作项的状态或归档；不修改 `CHANGELOG.md`（按 `AGENTS.md` §9.1，测试、门禁与流程调整不写入）。
- 不执行 `git commit` / `git push` / 合并（等用户明确指示）。

## 验收标准

1. **全量基线不变**：无参 `bash tools/verify.sh` 四关全部通过；14 个诊断文件齐全、无 `FAIL`、无 `probe-error.txt`，正式数据库与正式朗读缓存未修改。改造后全量探针各检查项结论与改造前基线一致（不新增失败项）。
2. **13 个切片均可独立单跑**：对每个切片分别执行 `bash tools/verify.sh --probe <切片名>`，全部返回 0；每次只要求并产出该切片对应的诊断文件且无 `FAIL`，正式数据库与缓存未被修改。
3. **组合与乱序无串扰**：在同一进程内一次运行多个切片，至少覆盖以下组合并全部无 `FAIL`、无 `probe-error.txt`：
   - `toc-rules,cleanup`（把依赖「未打开书」的 `toc-rules` 放在前面跑）；
   - `cleanup,toc-rules`（`cleanup` 开关书与改规则之后再跑 `toc-rules`）；
   - `voice,tts`（先保存过云端密钥/拉过目录后再跑 `tts`，验证凭据与模式复位生效）；
   - 13 个切片逆序跑一遍全绿。
4. **参数校验与失败兜底有效**：
   - `bash tools/verify.sh --probe not-exist` 立即以非零退出码失败且不启动探针；
   - 直接设 `INKREADER_PROBE_ONLY=not-exist` 运行程序时写出 `probe-error.txt` 并关窗退出；
   - `bash tools/verify.sh --skip-probe` 通过且第 4 关未执行（不启动 App 进程，输出明确标识跳过探针）。
5. **文档一致**：`AGENTS.md` §3.4、§6.1 与 `docs/testing.md` §1、§2、§4 的描述与实际脚本参数、切片名、环境变量完全一致；`docs/testing.md` 包含切片速查表、共享敏感路径清单和三档验证规则；`docs/decisions.md` 新增对应决策记录。`MainWindow.xaml.cs` 仍 ≤150 行，`Views/` 与 `async void` 架构检查通过。

## 需要确认的问题

1. **验收修复中间轮次（第 2 档）跑什么？**——已于 2026-12-23 由用户确认采用**方案 A**：修完验收 bug 交回复验前，若改动未命中「共享敏感路径清单」，允许只跑「全量单测 + 受影响探针切片」；命中共享敏感路径或跨多个模块时跑完整 `verify.sh`。首次交付用户验收前仍必须完整 `verify.sh`。

## 实施计划

### 预计改动
- `src/InkReader.App/Diagnostics/UiProbe.cs`：
  - 新增切片描述表（名称 → 诊断文件列表 → Setup 委托 → 执行委托），解析 `INKREADER_PROBE_ONLY`（未设置 / 空白 / `all` 为全量 13 个切片按原顺序；非法名称写 `probe-error.txt` 后关窗）。
  - 新增统一的 `ResetForSliceAsync`（关抽屉、关阅读页回书架、还原纸白主题与排版关键项、清空搜索、停止朗读并清空角色、重置临时库中的净化 / 目录规则 / 朗读设置与凭据并重新载入对应 ViewModel）与各切片专属 `SetupForSliceAsync`（按切片开《灯下漫记》跳到第 4 章或第 1 章首页、确保净化测试书在第 1 章且未确认、清空目录规则测试书旧书签、还原底栏/页眉页脚工具栏状态等），每个切片用 `try / finally` 保证收尾。
  - `DumpTtsPanelAsync` 与 `DumpDoubaoTtsAsync` 合并写入同一个 `lines` 列表一次写出 `diag-tts.txt`，保留 `DumpTtsPanelAsync` 原有全部断言与截图。
- `tools/verify.sh`：解析 `--probe <list>`（逗号分隔，可重复）与 `--skip-probe`，默认无参行为不变；本地维护切片 → 诊断文件映射（与 `UiProbe` 一致），按本次选择生成期望 diag 清单与 `INKREADER_PROBE_ONLY` 传给探针；保留生产数据库与朗读缓存前后比对。
- `AGENTS.md`（§3.4、§6.1、§5 相关验证表述）、`docs/testing.md`（§1、§2、§4 及切片速查表与共享敏感路径清单）、`docs/decisions.md`（新增 DEC 记录，编号按现有顺延）。

### 风险
- 切片间共享临时 SQLite 连接，不能靠删库文件复位；必须通过公开的配置存储接口重置对应设置键并重新载入内存 VM，漏重置某键会导致乱序失败（用验收标准 3 的乱序组合与逆序测试拦截）。
- `DumpTtsPanelAsync` 与 `DumpDoubaoTtsAsync` 内部断言依赖特定豆包目录缓存 / 凭据状态，合并进同一 `tts` 切片后仍保持原执行先后，避免相互干扰。
- `CheckListContrast` 依赖目录 / 书签 / 搜索列表里有容器项，归入 `toc` 切片时需保证书签列表有至少一条书签且列表已生成容器。

## 假设

以下为 Agent 自行作出的假设，用户确认范围时如无异议即按此执行：

- 第 3 关单元测试实测全量约 22 秒，因此 `--probe` 部分验证默认保留全量单元测试（跨层保护且足够快），另用 `--skip-probe` 提供不跑探针的内环选项，不单独提供「只跑某项目单测」的脚本参数。
- 全量探针默认执行顺序保持与现在业务顺序等价（`reader` → `tapzones` → … → `toc` → `cleanup` → `toc-rules` 的对应原顺序），保证全量截图时序与现有基线尽量接近；单切片或自选切片运行时只生成所涉截图，不要求未跑切片的截图存在。
- `tts` 切片把原 `DumpTtsPanelAsync` 与 `DumpDoubaoTtsAsync` 合为一个切片，是因为两者共同写 `diag-tts.txt` 且后者依赖前者的抽屉与平台上下文；合并后单跑 `tts` 即可完整覆盖 `diag-tts.txt`，且检查条目数不减少。
- 探针各切片的截图仍输出到同一 `artifacts/verify` 根目录（每次脚本运行前删除旧诊断文件，旧截图保留不删），部分运行时只新产出本次切片相关的诊断文件与截图；诊断文件每次均只包含本次运行结果，截图用于临时查看时需按本次运行时间甄别。
- 本工作项不涉及 UI 需求，跳过阶段 1 UI 设计；范围确认后按 `AGENTS.md` §3.3 补充简短「实施计划」小节再开始编码。

## 自动化验证结果

验证日期：2026-12-23；分支：`work/CHG-20261223-02-verify-slicing`；以下所有 GUI 探针均在同一桌面会话中串行运行。完整日志保存在已被 git 忽略的 `artifacts/verify-logs/` 下。

1. **无参完整基线门禁（验收标准 1）**：最终执行 `bash tools/verify.sh` 返回退出码 `0`，总耗时 **155 秒**，末行输出 `ALL GREEN: build 0 warnings, architecture rules ok, tests passed, probe diag clean, production data untouched.`
   - 第 1、2 关：解决方案编译 0 警告 0 错误；架构检查通过，`MainWindow.xaml.cs` 为 **123** 行（≤150），无 `async void`、`Views/` 未引用数据层。
   - 第 3 关全量单测：共 **806** 个全部通过（Core 247、Data 21、Speech 210、App 328），0 失败 0 跳过。
   - 第 4 关探针：14 个诊断文件齐全、无 `FAIL`、无 `probe-error.txt`；正式数据库（含 `-wal`）与正式朗读缓存前后未变。
   - 与未改动 `HEAD`（用临时 git worktree 原样跑基线探针）逐文件比对：**14 个 diag 中 13 个逐字节完全一致**；仅 `diag.txt` 第 4 行 `firstLine` 不同——因为 `diag.txt` 现在由 `reader` 切片在检查第 4 章满页排版后写出，记录的是第 4 章首行，而基线是在全走查末尾（第 1 章）补写；其中 `view`、`FontSize`、`chapterHeader=OK`、`highlight` 等所有版式与检查结论完全一致，**没有任何检查项结论退化或新增 `FAIL`**。
2. **13 个切片独立单跑（验收标准 2）**：13 个切片在同一最终代码版本上分别执行 `bash tools/verify.sh --probe <切片名>` **全部返回 0**，均输出 `PARTIAL PROBE GREEN`；每次运行后 `artifacts/verify/` 中的 `diag*.txt` 数量与文件名严格等于该切片应产出的清单（`toc` 为 `diag-toc.txt` + `diag-contrast.txt` 2 个，其余 12 个各 1 个），无跨切片残留误判。
   - 耗时实测：reader 14s、tapzones 13s、chrome 11s、bottom 13s、running 13s、typo 20s、tts 22s、voice 33s、select 13s、jumpback 14s、toc 37s、cleanup 44s、toc-rules 28s（均含解决方案编译、架构检查与 806 个全量单测）。
3. **组合与乱序无串扰（验收标准 3）**：同一进程内一次运行多个切片，以下 4 组全部返回 0、输出 `PARTIAL PROBE GREEN`、无 `probe-error.txt`、产出 diag 全部无 `FAIL`：
   - `toc-rules,cleanup`：62s，产出 2 个 diag；
   - `cleanup,toc-rules`：63s，产出 2 个 diag；
   - `voice,tts`：46s，产出 2 个 diag；
   - 13 切片全逆序 `toc-rules,cleanup,toc,select,voice,tts,jumpback,typo,running,bottom,chrome,tapzones,reader`：156s，产出全部 14 个 diag。
   - 另在早期同机制构建上验证过 `INKREADER_PROBE_ONLY` 空白/`all`/大小写混用等解析分支。
4. **参数校验与失败兜底（验收标准 4）**：
   - `bash tools/verify.sh --probe not-exist`：退出码 **`2`**，在编译前立即报错并打印可用切片列表，未启动探针窗口。
   - 直接设 `INKREADER_PROBE_ONLY=not-exist` 运行程序：窗口自动关闭，在探针目录写出 `probe-error.txt`，首行为 `InvalidOperationException: INKREADER_PROBE_ONLY 包含未知切片："not-exist"。可用切片：...`。
   - `bash tools/verify.sh --skip-probe`：退出码 `0`（热缓存增量构建实测 6s），4 个测试项目 806 个单测全部通过，未启动 GUI 探针，末行输出 `TESTS GREEN: ... (probe skipped).`。
5. **文档一致与架构约束（验收标准 5）**：`AGENTS.md`（§3.4、§5、§6.1）、`docs/testing.md`（§1、§2、§4）、`docs/decisions.md`（DEC-025）已与实际脚本参数、13 个切片名、`INKREADER_PROBE_ONLY`、诊断文件清理口径一致；`MainWindow.xaml.cs` 123 行、架构检查通过；`CHANGELOG.md` 未修改。

## 用户验收步骤

### 验收环境
- 操作系统：Windows（本机桌面会话，验收时会自动弹出并关闭一个 WPF 窗口，期间请勿点击或移动窗口）。
- 命令环境：Git Bash（仓库已确认在分支 `work/CHG-20261223-02-verify-slicing` 上）。
- 项目根目录：`D:\AI\WB\workspaces\2026-12-07-10-57-05`（Git Bash 路径 `/d/AI/WB/workspaces/2026-12-07-10-57-05`）。
- 说明：本工作项只调整验证脚本、Debug 探针与流程文档，不改变软件界面、功能或交互；因此验收以命令行可观察的输出、退出码和生成文件为准。除最后一条外均可在 Git Bash 中复制执行。

### 场景 A：无参完整验证兜底（覆盖验收标准 1）
1. 在 Git Bash 执行 `cd /d/AI/WB/workspaces/2026-12-07-10-57-05 && git branch --show-current`。预期：输出 `work/CHG-20261223-02-verify-slicing`。
2. 执行 `bash tools/verify.sh`（约 2.5 分钟，会自动走完整编译、架构检查、806 个单元测试与全部 13 个探针切片）。预期：命令结束无报错，最后一行输出 `ALL GREEN: build 0 warnings, architecture rules ok, tests passed, probe diag clean, production data untouched.`。
3. 依次执行 `ls artifacts/verify/diag*.txt | wc -l` 和 `grep -H "FAIL" artifacts/verify/diag*.txt; test -f artifacts/verify/probe-error.txt && echo HAS_ERROR`。预期：第一行数字为 `14`；第二段没有任何输出（`HAS_ERROR` 也不打印）。

### 场景 B：单切片独立运行与产物隔离（覆盖验收标准 2）
1. 执行 `bash tools/verify.sh --probe toc`，然后执行 `ls artifacts/verify/diag*.txt`。预期：命令返回 0，末行包含 `PARTIAL PROBE GREEN` 和 `slices [toc]`；`artifacts/verify/` 下的 `diag*.txt` **只有** `diag-contrast.txt` 与 `diag-toc.txt` 两个文件（没有其它切片的 diag 残留）。
2. 在 Git Bash 粘贴运行循环：`for s in reader tapzones chrome bottom running typo jumpback tts voice select cleanup toc-rules; do bash tools/verify.sh --probe "$s" >/tmp/v-$s.log 2>&1 && echo "$s OK" || echo "$s FAIL"; done`（约 5 分钟）。预期：12 行输出全部以 ` OK` 结尾，没有任何一行 `FAIL`。

### 场景 C：同进程乱序与组合无串扰（覆盖验收标准 3）
1. 依次执行下面三条命令：
   - `bash tools/verify.sh --probe toc-rules,cleanup`
   - `bash tools/verify.sh --probe cleanup,toc-rules`
   - `bash tools/verify.sh --probe voice,tts`
   预期：三条命令各自末行都输出 `PARTIAL PROBE GREEN`，且 `slices [...]` 方括号内列出的切片顺序与传入顺序一致。
2. 执行 13 切片全逆序：`bash tools/verify.sh --probe toc-rules,cleanup,toc,select,voice,tts,jumpback,typo,running,bottom,chrome,tapzones,reader`。预期：返回 0，末行输出 `PARTIAL PROBE GREEN ... slices [toc-rules,cleanup,...,reader] ...`（`slices` 列表保持逆序）。

### 场景 D：非法参数与边界兜底（覆盖验收标准 4 与边界情况）
1. 执行 `bash tools/verify.sh --probe not-exist; echo "exit=$?"`。预期：几秒内立即失败（不进入 `[1/4] build`，也不弹出窗口），输出 `ARGUMENT ERROR: unknown probe slice 'not-exist'` 与可用切片列表，最后 `exit=2`。
2. 验证空参数与参数冲突：先执行 `bash tools/verify.sh --probe; echo "exit=$?"`，再执行 `bash tools/verify.sh --probe toc --skip-probe; echo "exit=$?"`。预期：两条都立即失败并显示用法提示，最后均为 `exit=2`（不会运行编译或测试）。
3. 执行 `bash tools/verify.sh --skip-probe; echo "exit=$?"`。预期：约 6～20 秒跑完编译、架构检查与 806 个单元测试后结束，全程不弹出探针窗口，输出 `TESTS GREEN: ... (probe skipped).`，最后 `exit=0`。
4. 验证探针程序自身的未知切片兜底（绕过脚本直接设环境变量）：执行 `mkdir -p artifacts/manual-invalid && rm -f artifacts/manual-invalid/probe-error.txt && INKREADER_PROBE="artifacts/manual-invalid" INKREADER_PROBE_ONLY=not-exist dotnet run --project src/InkReader.App`，随后执行 `head -n 1 artifacts/manual-invalid/probe-error.txt`。预期：窗口短暂出现后自行关闭、命令回到提示符，且 `head` 打印的异常信息里包含 `INKREADER_PROBE_ONLY 包含未知切片` 与 `"not-exist"`。

### 场景 E：流程文档一致性（覆盖验收标准 5）
1. 打开 `AGENTS.md` 查看 §3.4 表格，以及 `docs/testing.md` 第 2 节（§2.2 三档规则、§2.3 13 切片速查表、§2.4 共享敏感路径清单）和 `docs/decisions.md` 的 `DEC-025`。预期：三处对「编码内环 / 验收修复中间轮次可跑相关切片或跳过探针，命中共享敏感路径或跨模块升级全量，首次交付验收前与提交前必须无参完整验证」的描述一致。
