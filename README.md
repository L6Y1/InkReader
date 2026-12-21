# 墨阅 InkReader

本地 TXT 长篇阅读器，面向 Windows 桌面。书架、分页阅读、目录、书签、搜索、朗读。

| 项 | 值 |
|---|---|
| 当前版本 | v1.3（2026-12-10 发布） |
| 支持平台 | Windows 10 / 11，x64 |
| 技术栈 | C# / .NET 10 / WPF / MVVM / SQLite / xUnit |
| 解决方案 | `InkReader.slnx` |
| 远端 | https://github.com/L6Y1/InkReader |

main 分支上有一批已经实现、尚未发布的功能（进度条点击定位、回退提示使用章内页码、界面层迁移到 MVVM、AI 分角色云端朗读、火山引擎 · 豆包 3.0 语音平台、规范 v2.9 / v3.0 的界面重组与排版页改版等），见 `CHANGELOG.md` 的 `[Unreleased]`。当前进行中的工作项为空，原有工作项已全部归档到 `docs/work-items/archive/`。

## 构建

需要 .NET 10 SDK。

```bash
dotnet build InkReader.slnx -c Debug -warnaserror
```

## 测试

```bash
# 完整验证：编译（警告视为错误）→ 全量测试 → 界面走查探针
bash tools/verify.sh
```

详细说明见 `docs/testing.md`。

## 运行

```bash
dotnet run --project src/InkReader.App
```

## 生成安装包

需要先安装 Inno Setup 6。在仓库根目录执行：

```text
installer\build-installer.bat
```

发布流程见 `docs/release.md`。

## 目录结构

```text
AGENTS.md              Agent 工作流程
CHANGELOG.md           更新日志
src/InkReader.Core    纯逻辑，可以单元测试：编码识别、章节索引、分页、搜索、设置模型
src/InkReader.Data    SQLite 仓储与书架服务
src/InkReader.Speech  朗读：文本分析、断句切片、语音合成平台接入（腾讯云超自然音色 2.0）、缓存
src/InkReader.App     WPF 界面、主题、自绘控件、走查探针
tests/                InkReader.Core.Tests / InkReader.Data.Tests / InkReader.Speech.Tests / InkReader.App.Tests
docs/                 产品说明、设计规范、工作项、测试、决策、发布、已知问题
installer/            安装包脚本
tools/                verify.sh、CoreBench（性能基准）、ShotTool（截图）
```

## 文档入口

| 想了解的内容 | 文档 |
|---|---|
| 产品目标、支持的功能、限制 | `docs/product.md` |
| 当前项目状态、未发布的改动 | `docs/project-status.md` |
| UI 设计规范和原型 | `docs/design/ui-spec.md`、`docs/design/prototype/index.html` |
| 正在进行和已经完成的需求 | `docs/work-items/active/`、`docs/work-items/archive/` |
| 如何验证，以及各项检查的含义 | `docs/testing.md` |
| 尚未解决的问题和风险 | `docs/known-issues.md` |
| 长期有效的决策及其原因 | `docs/decisions.md` |
| 实现约定（排版、控件、边栏、底栏、版本号） | `docs/conventions.md` |
| Agent 处理需求的流程 | `AGENTS.md` |
| 已经被取代的历史文档 | `docs/obsolete/` |

## 当前已知限制

- 只支持 TXT 格式，不支持 EPUB、MOBI、PDF。
- 只支持 Windows。
- 未解决的问题列表见 `docs/known-issues.md`。
