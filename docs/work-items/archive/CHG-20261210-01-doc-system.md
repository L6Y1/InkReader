# CHG-20261210-01 文档体系重建

状态：已完成

## 目标

把原有职责重叠的文档整理为按用途分层的文档体系，让用户和 Agent 都能从 `README.md` 出发找到当前有效的信息。

## 包含

- 把被取代的文档移到 `docs/obsolete/`，并在文件开头注明已被取代
- 把 UI 设计规范和原型移到 `docs/design/`
- 新建 `README.md`、`docs/product.md`、`docs/project-status.md`、`docs/testing.md`、`docs/release.md`、`docs/known-issues.md`
- 把 `docs/decisions.md` 改为带编号的决策记录
- 把踩坑清单中仍然有效的实现规则并入 `docs/conventions.md`
- 更新源文件注释和 `AGENTS.md` 中指向旧路径的引用

## 不包含

- 改造 `tools/verify.sh`（使用临时数据库和临时测试书，异常时失败）。见 ISS-002、ISS-003
- 统一安装包脚本和项目文件中的版本号。见 ISS-004
- 为已经完成的历史功能补写工作项。历史功能没有按工作项流程记录，在 `CHANGELOG.md` 和 git 历史中查询
- 修改程序代码的行为

## 验收标准

- 仓库根目录有 `README.md`，其中的构建、测试、运行命令可以使用
- `docs/obsolete/` 中有 `HANDOFF.md`、`InkReader-软件设计方案.md`、`pitfalls.md` 三个历史文档，每个文件的开头都注明了已被取代
- `docs/design/ui-spec.md` 和 `docs/design/prototype/index.html` 的内容与移动前一致
- 踩坑清单中每一条仍然有效的规则，都能在 `docs/conventions.md` 或 `docs/testing.md` 中找到对应内容
- 原决策记录中的每一条决策，在新的 `docs/decisions.md` 中都有对应编号的记录
- 源文件注释和 `AGENTS.md` 中没有指向旧文档路径的引用
- 编译通过，0 个警告

## 用户验收步骤

### 验收环境

- 操作系统：Windows 10 / 11
- 分支：`main`（改动已提交到 `main`）

### 场景 A：从入口找到信息

1. 打开 `README.md`
2. 查看“文档入口”表格
3. 预期：表格中列出的文件都存在

### 场景 B：历史文档

1. 打开 `docs/obsolete/` 中的三个文件
2. 预期：每个文件的开头都注明了这是历史文档，以及对应的新文档位置

### 场景 C：已知问题

1. 打开 `docs/known-issues.md`
2. 对照 `docs/project-status.md` 中的“尚未解决的问题”
3. 预期：两处列出的问题一致

### 场景 D：实现规则

1. 打开 `docs/obsolete/pitfalls.md`，任选一条
2. 在 `docs/conventions.md` 第 8 节或 `docs/testing.md` 第 4.3 节中查找对应内容
3. 预期：能找到对应的规则

## 验证结果

- `dotnet build InkReader.slnx -c Debug -warnaserror`：通过，0 个警告，0 个错误
- `dotnet test InkReader.slnx -c Debug --no-build`：106 个测试全部通过（Core 84 个，Data 16 个，App 6 个）
- 探针：本次没有运行。原因：探针使用正式数据库，运行后会修改测试书的数据（ISS-002）。本次改动只涉及文档和源文件注释，没有修改程序逻辑

## 验收记录

- 2026-12-11：用户确认验收通过
- 完成检查时再次运行：编译 0 个警告、0 个错误；106 个测试全部通过（Core 84 个，Data 16 个，App 6 个）
- 探针本次没有运行，原因同上。本工作项的归档和状态更新在分支 `work/CHG-20261211-01-mvvm-migration` 上完成，随该分支合并到 `main`
