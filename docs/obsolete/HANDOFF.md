# InkReader 交接说明（HANDOFF）

> **历史文档（2026-12-10 归档）**：本文档已被新的文档体系取代，不再维护，文中的路径和流程规则可能已经过时，只作历史参考。
> 当前有效的内容位置：项目入口见 `README.md`；项目状态见 `docs/project-status.md`；流程规则见 `AGENTS.md`；工程规则见 `docs/conventions.md`；UI 规范见 `docs/design/ui-spec.md`。

> 本文档用于把项目上下文交接给新的对话 / 新的协作者，只保留状态与流程约束。最后更新：2026-12-10（v2.3 实现，未发布）。
> 阅读顺序：本文 → `docs/ui-v2/UI设计规范-v2.md` → `docs/conventions.md` → `docs/InkReader-软件设计方案.md`；遇到坑查 `docs/pitfalls.md`，查取舍查 `docs/decisions.md`，查版本史查 `CHANGELOG.md` 与 git tag。

## 0. 流程约束（硬规则）

1. **严禁 agent 在任何情况下操作 main 分支**；确需操作，决定权交给用户。main 只接受快进（ff）合并 + tag，且每次合并在 `CHANGELOG.md` 落一行。
2. 提交信息按「现象 / 根因（含诊断证据）/ 改动 / 验证」四段写，带具体对比度或测试数字。
3. **feat 提交前必须验证全绿**：直接跑 `bash tools/verify.sh`（编译 0 警告 → 测试全过 → 走查探针 `diag-*.txt` 无 `FAIL`，三关一体）。
4. 文档引用提交一律用 **tag 或功能名**，禁止裸哈希；已推送的分支永不 rebase / force push。
5. 稳定点（本功能走查全绿且无待办）即 ff 合 main + 打 tag；dev 连续 2 个 feat 未合 main 视为违规。
6. **版本号三层各记一段**（细则见 `conventions.md §7`）：规范大版本 = 设计批次，规范子号 = 同批次口径修正（首个 v2.2.1 已用于正文行长修正），产品版本 = 发布点且只有它打 tag；commit 只写规范号，CHANGELOG 只以产品号分节。
7. 对话归档前检查单：新坑已进 `pitfalls.md`、用户取舍已进 `decisions.md`、工作区无未提交改动、HANDOFF 状态表为最新一击——四条全勾才可归档。

## 1. 项目与仓库

**墨阅 InkReader** —— 本地 TXT 长篇阅读器，书架 + 分页阅读 + 目录 + 书签 + 搜索 + 朗读。

| 项 | 值 |
|---|---|
| 本地路径 | `D:/AI/WB/workspaces/2026-12-07-10-57-05` |
| 远端 | https://github.com/L6Y1/InkReader |
| 分支 | `dev`（日常开发）→ 稳定点 ff 合 `main` 并打 tag（当前 tag：v1.0 / v1.1 / v1.2 / v1.3） |
| 技术栈 | C# / .NET 10 / WPF / MVVM / SQLite / xUnit |
| 解决方案 | `InkReader.slnx` |
| 当前状态 | v1.0 / v1.1 / v1.2 / v1.3 已发布；规范 v2.2 / v2.2.1（排版自定义面板、回退提示、页眉页脚窗口基准几何边距、正文上下 10px 留白、行长随窗口、分隔线长度模型与上下独立）已在 v1.3 发布（dev 与 main 同步）；规范 v2.3（进度条点击定位、回退提示改章内页码）已在 dev 实现，未发布 |

```
src/InkReader.Core   纯逻辑、可单测：IO 解析、分页、搜索、点击区模型、设置模型
src/InkReader.Data   SQLite 仓储与业务服务（书架、书签、阅读进度、设置 KV）
src/InkReader.App    WPF 界面、主题、自绘控件、走查探针
tests/               InkReader.Core.Tests / InkReader.Data.Tests / InkReader.App.Tests
docs/                设计方案 + UI 规范 v2 + 原型 + conventions / pitfalls / decisions
installer/           安装打包脚本
tools/               辅助工具
```

提交历史以 `git log` 与 tag 为准（早期哈希曾因 rebase 改写，勿在文档中引用裸哈希）。

## 2. 设计真源

- `docs/ui-v2/UI设计规范-v2.md` 与 `docs/ui-v2/prototype/index.html` 为**唯一真源**。改 UI 必须逐项对齐原型（尺寸、间距、组件结构、配色、字距），不接受“差不多”。
- 规范头部有**修订记录表**：每轮设计变更加一行，用户确认后状态改「已确认」；feat 提交信息注明对齐的规范修订号。
- 对照方法：无头 Chrome 渲染原型截图（需 `--user-data-dir` 独立配置目录，避免与已开浏览器冲突），再与程序自渲染截图逐项比对。

## 3. 主题与令牌

- 9 个语义令牌写入 `Application.Resources` 的 `Ink.*`：

| 令牌 | 用途 |
|---|---|
| `Ink.Bg` / `Ink.Surface` / `Ink.Surface2` | 页面底 / 卡片面 / 次级面 |
| `Ink.Border` | 描边、分隔、未选中色卡外框 |
| `Ink.Text` / `Ink.Text2` | 正文主色 / 次要文字 |
| `Ink.Accent` / `Ink.AccentSoft` / `Ink.OnAccent` | 强调色 / 强调半透明底 / 强调之上的文字 |

- 控件一律走 `DynamicResource`，切换主题只改令牌值即自动重解析；印章朱砂恒色用 `Ink.Seal`。
- 4 套主题（纸白 / 护眼 / 羊皮书 / 夜间）定义在 `src/InkReader.App/Themes/ReaderThemes.cs`。
- **主题色卡选中规则（易错）**：未选中 = 当前主题的 `Ink.Border` / `Ink.Text2`；选中 = `Ink.Accent` + `SemiBold`。不要用“色卡自己那套主题”的边框色，夜间主题边框接近纯黑，会看起来像被选中。

## 4. 验证手段

```bash
# 编译 + 测试
dotnet build InkReader.slnx -c Debug
dotnet test InkReader.slnx -c Debug --no-build

# 走查模式：自动渲染多张状态截图 + 诊断文件
INKREADER_PROBE="<输出目录>" dotnet run --project src/InkReader.App
```

- 自渲染截图是 **DPI 1.48 倍（1748×1084）**，裁剪放大时按此换算。
- 探针是**无值守**流程：`ProbeAsync` 收尾会 `Application.Current.Shutdown()`，`verify.sh` 第 3 关靠进程退出来往下走。想手工留界面看，把 `UiProbe.cs` `finally` 里的 Shutdown 注释掉。
- 探针诊断文件：`diag.txt`（版心/行高/卡片宽）、`diag-foreground.txt`（列表生效前景色及来源）、`diag-contrast.txt`（抽屉前景色对比度守卫）、`diag-tapzones.txt`（九宫格结构/映射/锁定语义）、`diag-chrome.txt`（边栏唤出范围几何守卫）、`diag-bottom.txt`（底栏几何守卫 + 点击定位接线：move-to-point 已关 / 热区命中 / 按点位跳页生效）、`diag-running.txt`（页眉页脚三块几何/文字与线宽/联动/隐藏重排）、`diag-typo.txt`（排版二级面板：导航/分段不越界/对齐/分隔线/边距几何/字距/字重/自定义/恢复默认）、`diag-jumpback.txt`（回退提示：出现几何/章内页码口径/点击回退/翻页隐藏）。
- 视觉回归：用 Pillow `ImageChops.difference(a, b).getbbox()`，`None` 表示逐像素一致。
- 探针每次运行会给测试书加书签并推进进度，书架/书签截图在多次运行间存在非回归性差异；**探针自身不能改变阅读位置**，加翻页类断言必须把页码翻回去（现有 `pin+flip` 已这样做）。
- 排版语义、自绘控件、九宫格、边栏、底栏几何等实现约定见 `docs/conventions.md`；改代码前先读 `docs/pitfalls.md`。
