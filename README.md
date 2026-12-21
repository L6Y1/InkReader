# 墨阅 InkReader

本地 TXT 长篇阅读器，面向 Windows 桌面：大文件打开快、自动识别章节，带书架、进度记忆、排版自定义与 AI 分角色朗读。

|  |  |
|---|---|
| 发布状态 | 尚未发布，已实现的功能见 `CHANGELOG.md` 的 `[Unreleased]` |
| 支持平台 | Windows 10 / 11，x64 |
| 技术栈 | C# / .NET 10 / WPF / MVVM / SQLite / xUnit |
| 解决方案 | `InkReader.slnx` |
| 远端 | https://github.com/L6Y1/InkReader |

## 功能一览

- **书架与阅读**：导入本地 TXT，卡片式书架按最近阅读排序；分页阅读、进度记忆、编码自动识别（UTF-8 / GBK 等）、章节索引缓存
- **导航**：自动章节目录、书签、全书搜索（命中高亮、点击跳转）；进度条支持拖动与点击定位，跳页后可一键回退
- **排版**：纸白 / 护眼 / 羊皮书 / 夜间四套主题；字号、行距、字距、字重、段距、边距、对齐、页眉页脚与分隔线全部可调、即时生效
- **朗读**：系统朗读（离线）与 AI 分角色（在线）——AI 分辨旁白与角色、按角色用不同音色逐句朗读，对白可带情感；语音平台可选腾讯云（四档 49 个音色）或火山引擎 · 豆包 3.0（291 个音色）；固定角色按书保存，正文拖选后可「从这里开始听」
- **交互**：阅读页九宫格点击区（动作可自定义）、顶栏底栏自动隐藏、快捷键翻页与调字号

AI 分角色朗读需自备语音平台密钥并联网，离线时可切回系统朗读。功能明细与限制见 `docs/product.md`。

## 构建与运行

需要 .NET 10 SDK。

```bash
dotnet build InkReader.slnx -c Debug -warnaserror   # 构建（警告视为错误）
dotnet run --project src/InkReader.App              # 运行
bash tools/verify.sh                                # 完整验证：构建 → 全量测试 → 界面走查探针
```

验证方法详见 `docs/testing.md`。

## 生成安装包

需要先安装 Inno Setup 6，在仓库根目录执行：

```text
installer\build-installer.bat
```

发布流程见 `docs/release.md`。

## 目录结构

```text
AGENTS.md              Agent 工作流程
CHANGELOG.md           更新日志
-src
--src/InkReader.Core    纯逻辑，可以单元测试：编码识别、章节索引、分页、搜索、设置模型
--src/InkReader.Data    SQLite 仓储与书架服务
--src/InkReader.Speech  朗读：文本分析、断句切片、语音合成平台接入（腾讯云 / 火山引擎 · 豆包 3.0）、缓存
--src/InkReader.App     WPF 界面、主题、自绘控件、走查探针
-tests/                InkReader.Core.Tests / InkReader.Data.Tests / InkReader.Speech.Tests / InkReader.App.Tests
-docs/                 产品说明、设计规范、工作项、测试、决策、发布、已知问题、实现约定
-installer/            安装包脚本
-tools/                verify.sh、CoreBench（性能基准）、ShotTool（截图）
```

## 文档入口

| 想了解的内容 | 文档 |
|---|---|
| 产品目标、支持的功能、限制 | `docs/product.md` |
| 未发布的改动与改动历史 | `CHANGELOG.md` |
| UI 设计规范和原型 | `docs/design/ui-spec.md`、`docs/design/prototype/index.html` |
| 正在进行和已经完成的需求 | `docs/work-items/active/`、`docs/work-items/archive/` |
| 如何验证，以及各项检查的含义 | `docs/testing.md` |
| 尚未解决的问题和风险 | `docs/known-issues.md` |
| 长期有效的决策及其原因 | `docs/decisions.md` |
| 实现约定（排版、控件、边栏、底栏、版本号） | `docs/conventions.md` |
| Agent 处理需求的流程 | `AGENTS.md` |

## 已知限制

- 只支持 TXT 格式，不支持 EPUB、MOBI、PDF。
- 只支持 Windows。
- 全书绝对页码是估算值，界面显示的章内页码不受影响。
- 未解决的问题列表见 `docs/known-issues.md`。