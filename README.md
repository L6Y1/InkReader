# 墨阅 InkReader

本地 TXT 长篇阅读器，面向 Windows 桌面：大文件打开快、自动识别章节，带多书架、进度记忆、排版自定义、替换净化与 AI 分角色朗读。

|  |  |
|---|---|
| 发布状态 | 尚未发布，已实现的功能见 `CHANGELOG.md` 的 `[Unreleased]` |
| 支持平台 | Windows 10 / 11，x64 |
| 技术栈 | C# / .NET 10 / WPF / MVVM / SQLite / xUnit |
| 解决方案 | `InkReader.slnx` |
| 远端 | https://github.com/L6Y1/InkReader |

## 功能一览

- **多书架与阅读**：导入本地 TXT，支持多书架管理（含「全部书籍」总览与批量删除）、五种字段升降序独立排序、拖拽快速入架、长按多选批量复制/移出/删除；分页阅读、进度记忆、编码自动识别（UTF-8 / GBK 等）、章节索引缓存
- **导航与规则库**：自动识别章节与卷 / 部分组（吸顶卷头、折叠定位）、书签、全书搜索（命中高亮）；进度条支持拖动与点击定位、跳页一键回退；设置内置「目录规则」与「替换净化」（全局 / 本书两级规则、实时测试预览、作者话折叠，不改写原 TXT）
- **排版**：纸白 / 护眼 / 羊皮书 / 夜间四套主题；字号、行距、字距、字重、段距、缩进方式、边距、对齐、页眉页脚与分隔线全部可调、即时生效（带纸面预览）
- **朗读**：系统朗读（离线）与 AI 分角色（在线）——自动分辨旁白与角色、按角色分配不同音色并支持对白情感；可选腾讯云（四档音色）或火山引擎 · 豆包 3.0（运行时拉取官方音色目录）；固定角色按书保存，正文拖选后可「从这里开始听」
- **交互**：阅读页九宫格点击区（动作可自定义）、顶栏底栏自动隐藏、快捷键翻页与调字号

## 构建与运行

需要 .NET 10 SDK。

```bash
dotnet build InkReader.slnx -c Debug -warnaserror   # 构建（警告视为错误）
dotnet run --project src/InkReader.App              # 运行
tools\verify.bat --smart                            # 内环验证（PowerShell/CMD）：自动路由探针切片
tools\verify.bat                                    # 完整验证（PowerShell/CMD）：四关全量门禁
# Bash 环境也可直接调用：bash tools/verify.sh --smart  /  bash tools/verify.sh
```

## 生成安装包

需要先安装 Inno Setup 6，在仓库根目录执行（版本号统一取自 `Directory.Build.props`）：

```text
installer\build-installer.bat
```

## 目录结构

```text
Directory.Build.props  版本号单点真源
AGENTS.md              Agent 协作规程（S/M/L 三轨流程与分支策略）
CHANGELOG.md           产品级更新日志
src/
├── InkReader.Core     纯逻辑：编码识别、目录规则、替换净化、分页、搜索、设置模型
├── InkReader.Data     SQLite 仓储与书架服务
├── InkReader.Speech   朗读：文本分析、断句切片、语音平台接入、缓存
└── InkReader.App      WPF 界面、主题、自绘控件、走查探针
tests/                 Core / Data / Speech / App 四个 xUnit 测试项目
docs/                  UI 设计系统（ui-system.md）与架构守则（architecture.md）
installer/             安装包脚本与发布 SOP（见 build-installer.bat 顶部注释）
tools/                 verify.sh、CoreBench（性能基准）、ShotTool（截图）
```

## 文档入口

| 想了解的内容 | 文档 |
|---|---|
| 产品级更新记录 | `CHANGELOG.md` |
| UI 令牌、组件与交互规格 | `docs/ui-system.md` |
| 架构不变量、硬坑与探针守则 | `docs/architecture.md` |
| Agent 工作流程与分支策略 | `AGENTS.md` |

## 已知限制

- 只支持 Windows 10 / 11（x64），只支持本地 TXT 格式（不支持 EPUB / MOBI / PDF）。
- 全书绝对页码是估算值，界面显示的章内页码不受影响。
- AI 分角色朗读需自备语音平台密钥并联网（豆包 3.0 首版为纯文本合成，不提交对白情感），离线时可切回系统朗读。
- 崩溃日志记录在 `%LOCALAPPDATA%\InkReader\logs`。
