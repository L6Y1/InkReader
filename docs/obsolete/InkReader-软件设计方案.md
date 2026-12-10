# 墨阅（InkReader）— Windows TXT 小说阅读器 软件设计方案

> **历史草案（2026-12-10 归档）**：这是项目启动时的设计方案草案，描述的是当时的设想，与最终实现有多处不同（例如：实际使用 .NET 10，数据层项目为 `InkReader.Data`，排版引擎位于 `InkReader.App/Text`）。本文档不再维护，不能作为当前设计的依据。
> 当前有效的产品说明见 `docs/product.md`。

> 版本：v0.1 草案
> 目标平台：Windows 10 / 11（x64）
> 技术栈：C# / .NET 8 / WPF / SQLite
> 核心指标：千万字级 TXT 秒开、流畅翻页、低内存占用

---

## 1. 项目概述

### 1.1 产品定位

一款专注于 **大体积纯文本文（TXT）小说** 的 Windows 桌面阅读器。面向网文读者（单本书籍常为百万至千万字，文件 3–60 MB），解决三大痛点：

1. **大文件打开慢、滚动卡**：记事本打开 10 MB 以上文件即明显卡顿；
2. **无章节目录**：TXT 无结构信息，长书定位困难；
3. **阅读体验差**：无进度记忆、无夜间模式、无书架管理。

### 1.2 设计目标（验收指标）

| 指标 | 目标值 |
|---|---|
| 千万字（~50 MB）文件打开到可读 | ≤ 5 s（索引建立） |
| 章节切换 | ≤ 100 ms |
| 单页翻页响应 | ≤ 16 ms（一帧内） |
| 稳态内存占用（阅读千万字书籍） | ≤ 150 MB |
| 编码识别准确率（GBK/UTF-8/UTF-16） | ≥ 99% |
| 断点续读 | 恢复到字符级位置 |
| 安装包体积（依赖运行时） | ≤ 20 MB |

### 1.3 非目标（v1 不做）

- EPUB / MOBI / PDF 等格式（预留格式插件接口）；
- 在线书源、下载功能；
- 移动端 / macOS / Linux（架构上不排斥未来迁移 Avalonia）。

---

## 2. 技术选型与理由

| 项 | 选择 | 理由 |
|---|---|---|
| 语言/运行时 | C# / .NET 8 (LTS) | 长文本处理性能充足（余量 10 倍以上），`async/await` 异步模型成熟，`Span<char>` 支持零拷贝切片 |
| UI 框架 | WPF | Windows 原生渲染性能好，XAML 样式系统适合做主题切换，`OnRender` 自绘可控 |
| 架构模式 | MVVM | `CommunityToolkit.Mvvm`，源代码生成器减少样板代码 |
| 本地数据 | SQLite (`sqlite-net-pcl`) | 书架 / 进度 / 书签 / 搜索历史，单文件数据库免部署 |
| 日志 | Serilog | 滚动日志，便于排查编码与解析问题 |
| TTS | `System.Speech`（内置） | 免费离线朗读，v1 够用；后续可换 Azure TTS |
| 打包 | `dotnet publish` 自包含单文件 + Inno Setup | 用户免装运行时 |
| 测试 | xUnit + 核心引擎 CLI 自测 | 核心层与 UI 解耦，可直接对 50 MB 文本跑自动化基准 |

---

## 3. 系统架构

### 3.1 分层架构（自底向上）

```
┌─────────────────────────────────────────────┐
│  L2 表现层  InkReader.App (WPF)             │
│  Views (XAML) / ViewModels / 主题资源字典    │
├─────────────────────────────────────────────┤
│  L1 服务层  InkReader.Services              │
│  LibraryService / ProgressService /          │
│  SettingsService / TtsService / SearchService│
├─────────────────────────────────────────────┤
│  L0 核心引擎  InkReader.Core（无 UI 依赖）   │
│  EncodingDetector / ChapterIndexer /         │
│  TextPager / ChapterCache                    │
├─────────────────────────────────────────────┤
│  数据层  SQLite (bookshelf.db) + TXT 文件    │
└─────────────────────────────────────────────┘
```

**关键原则：**

- **L0 不引用任何 WPF 类型**，可独立单测、可跑命令行基准测试；
- 所有耗时操作（索引、搜索、TTS）均为 `async`，**绝不阻塞 UI 线程**；
- UI 只与 ViewModel 交互，ViewModel 只与 Service 交互，Service 组合 Core 引擎完成业务。

### 3.2 打开一本书的数据流

```
选择 .txt
   │
   ▼
[EncodingDetector] 读文件头 64KB 采样 → 判定编码（GBK/UTF-8/UTF-16/BOM）
   │
   ▼
[ChapterIndexer] FileStream 流式扫描全文
   │  正则匹配章节标题 → (章节号, 标题, 字节偏移, 字符长度)
   │  进度通过 IProgress<float> 报告到打开动画
   ▼
生成 ChapterIndex（纯元数据，通常 < 5MB 内存）
   │
   ▼
[ChapterCache] 仅加载「当前章 ± 2 章」正文（按需解码）
   │
   ▼
[TextPager] 按当前字号/行距/版心尺寸 → 切页 → 渲染
   │
   ▼
阅读界面就绪（此时全文正文并未全部进入内存）
```

### 3.3 关键数据结构

```csharp
// 章节索引条目（打开文件时一次性构建，常驻内存）
public record ChapterEntry
{
    public int Index;          // 章序号
    public string Title;       // 章节标题
    public long ByteOffset;    // 在文件中的字节偏移
    public long CharLength;    // 该章字符数
}

// 书籍运行时上下文
public class BookContext
{
    public string FilePath;
    public Encoding Encoding;          // 已探测编码
    public List<ChapterEntry> Chapters;
    public long TotalChars;            // 总字符数（用于百分比）
}

// 分页结果（按章节缓存）
public record PageSlice
{
    public int ChapterIndex;
    public int PageIndex;
    public string Text;                // 该页文本
    public int StartCharOffset;        // 页首在章内的字符偏移（进度恢复用）
}
```

---

## 4. 核心模块设计

### 4.1 编码检测器（EncodingDetector）

策略（顺序执行，命中即停）：

1. BOM 检测：UTF-8 / UTF-16 LE / UTF-16 BE BOM 直接判定；
2. 采样分析：取文件头 + 中部 + 尾部共 3 × 32 KB：
   - 尝试严格 UTF-8 解码，若零失败 → UTF-8；
   - 按 GB18030 解码后对常见汉字区做频率校验 → GB18030（向下兼容 GBK/GB2312）；
3. 兜底 GB18030（中文环境下误判代价最小）；
4. **允许用户手动纠正**，纠正结果按文件路径记忆到数据库。

### 4.2 章节索引器（ChapterIndexer）

- `FileStream` + `StreamReader` 流式读取，**不落整文件到内存**；
- 默认章节正则（可由用户在设置中自定义）：

```
^\s*(第[0-9一二三四五六七八九十百千万零两]{1,15}[章节卷回集部篇][^\n]{0,30}
  |Chapter\s+\d+.{0,30}
  |(序章|楔子|尾声|后记|番外)[^\n]{0,20})\s*$
```

- 仅接受「行首 + 前一行为空行」的匹配，抑制正文误判；
- 无任何匹配时退化为**固定长度虚拟分章**（如每 5 万字一章，标题显示「片段 N」）；
- 索引结果可选缓存到 SQLite（按文件路径 + 修改时间 + 大小哈希失效），二次打开瞬时完成。

### 4.3 分页引擎（TextPager）— 本项目性能核心

职责：把一章文本按**当前渲染参数**（字体、字号、行距、版心宽高、段落缩进）切为页。

- 测量：`FormattedText` 逐段测高，段落级二分逼近页边界（不做字符级测量，避免超线性复杂度）；
- 缓存：`ChapterIndex → Page[]` 字典 + LRU（默认保留 5 章的页缓存）；
- 失效：字号/行距/主题版心变化时仅重算当前章，后台重算邻近章；
- 翻页 = 取相邻 `PageSlice` + 一次 `TextBlock` 文本替换，O(1)。

### 4.4 渲染控件（PageView）

自研轻量控件继承 `Control`：

- `OnRender` 中用 `DrawingContext` + `FormattedText` 绘制当前页文本（单页模式，无滚动视口、无虚拟化列表，天然不会因文本量膨胀而卡）；
- 键盘（方向键 / PgUp PgDn / 空格）、鼠标滚轮、点击屏幕左右区域翻页；
- 阅读进度条支持拖拽跳章。

### 4.5 阅读进度与书架

- 进度粒度：`(bookId, chapterIndex, chapterCharOffset)`，同时换算全局字符百分比显示；
- 自动保存：翻页 / 关闭窗口 / 每 30 秒心跳；
- 书架：导入即入库（记录路径、大小、字符数、封面占位色、最近阅读时间）；
- 书签、标注：字符级定位，存储章节 + 偏移 + 摘录文本。

### 4.6 全文搜索（SearchService）

- `IAsyncEnumerable<SearchHit>` 流式返回，边搜边显示（每批 50 条）；
- 后台 `Task` + `CancellationToken`，新搜索立即取消旧任务；
- 点击结果直接跳转章节并高亮命中词；
- 千万字全文顺序搜索预计 1–2 s，流式呈现下无等待感；v2 可选章节级缓存索引。

### 4.7 主题与排版

| 主题 | 背景 | 前景 | 场景 |
|---|---|---|---|
| 纸白 | #FFFFFF | #222 | 白天 |
| 护眼 | #C7EDCC | #333 | 长时间阅读 |
| 羊皮纸 | #F4F0E1 | #4A3B2A | 氛围阅读 |
| 夜间 | #1E1E1E | #B0B0B0 | 夜间 |

- 字体：默认 霞鹜文楷 / 微软雅黑，可换任意系统字体；
- 排版参数：字号 12–36、行距 1.2–2.2、段首缩进 0/2 字符、段间距可调；
- 全部通过 XAML 动态资源实现，切换主题零重启。

### 4.8 TTS 朗读（v1 可选模块）

- `System.Speech.Synthesis` 顺序朗读当前页 → 翻页续读；
- 朗读光标句高亮；
- 速率 / 音量 / 音色可调。

---

## 5. 数据库设计（SQLite）

```sql
CREATE TABLE book (
    id            INTEGER PRIMARY KEY,
    file_path     TEXT UNIQUE NOT NULL,
    title         TEXT,             -- 默认取文件名，可改
    file_size     INTEGER,
    total_chars   INTEGER,
    encoding_name TEXT,
    added_at      INTEGER,
    last_read_at  INTEGER
);

CREATE TABLE reading_progress (
    book_id            INTEGER PRIMARY KEY REFERENCES book(id),
    chapter_index      INTEGER NOT NULL,
    chapter_char_offset INTEGER NOT NULL,
    percent            REAL,
    updated_at         INTEGER
);

CREATE TABLE bookmark (
    id            INTEGER PRIMARY KEY,
    book_id       INTEGER NOT NULL REFERENCES book(id),
    chapter_index INTEGER NOT NULL,
    char_offset   INTEGER NOT NULL,
    excerpt       TEXT,             -- 摘录片段
    note          TEXT,
    created_at    INTEGER
);

CREATE TABLE settings (
    key   TEXT PRIMARY KEY,
    value TEXT                -- JSON 序列化
);

CREATE TABLE chapter_index_cache (   -- 可选加速
    book_id       INTEGER PRIMARY KEY REFERENCES book(id),
    file_stamp    TEXT,              -- size+mtime 哈希，变更即失效
    chapters_json TEXT
);
```

---

## 6. 项目结构

```
InkReader.sln
├─ src/
│  ├─ InkReader.Core/               # L0 引擎（netstandard2.0 兼容可移植）
│  │  ├─ Encoding/EncodingDetector.cs
│  │  ├─ Chaptering/ChapterIndexer.cs, ChapterEntry.cs, Regexes.cs
│  │  ├─ Paging/TextPager.cs, PageSlice.cs, LruCache.cs
│  │  └─ Search/StreamSearcher.cs
│  ├─ InkReader.Services/           # L1 服务
│  │  ├─ LibraryService.cs / ProgressService.cs
│  │  ├─ SettingsService.cs / SearchService.cs / TtsService.cs
│  │  └─ Data/SqliteDb.cs, Entities/
│  └─ InkReader.App/                # L2 WPF 表现层
│     ├─ App.xaml / MainWindow.xaml（书架 + 阅读双状态）
│     ├─ Views/ BookShelfView / ReaderView / DirectoryDrawer / SettingsDialog
│     ├─ Controls/ PageView.cs（自绘翻页控件）
│     ├─ ViewModels/ BookShelfVM / ReaderVM / SettingsVM
│     └─ Themes/ Light.xaml / Dark.xaml / Sepia.xaml / EyeCare.xaml
├─ tests/
│  └─ InkReader.Core.Tests/         # xUnit + 50MB 样张基准
└─ tools/
   └─ CoreBench/                    # CLI 基准：索引耗时 / 分页耗时 / 内存峰值
```

---

## 7. UI 布局设计

**主窗口（单窗口双模式）**

- **书架模式**：网格卡片（封面占位色 + 书名 + 进度条 + 最近阅读时间）；顶部「导入」按钮；双击卡片进入阅读模式；
- **阅读模式**：
  - 顶栏（鼠标悬停顶部 10% 区域滑出）：返回书架 / 目录 / 书签 / 搜索 / 朗读 / 设置 / 主题快切；
  - 左侧目录抽屉：章节列表（当前章高亮，支持进度百分比着色），点击跳章；
  - 底部状态条：章节名 · 当前页/总页 · 全书百分比 · 可拖动进度条；
  - 阅读区：单页居中版心，最大行宽 ~42em；
  - 快捷键：`←→↑↓/Space/PgUp/PgDn` 翻页，`Esc` 退出阅读，`Ctrl+F` 搜索，`F11` 全屏，`+/-` 字号。

---

## 8. 性能设计专项

| 风险点 | 对策 |
|---|---|
| 千万字索引建立耗时 | 流式扫描 + 每行正则预筛（先 `char.IsDigit/汉字` 粗筛再跑正则）；索引结果缓存 SQLite；扫描期间 UI 显示进度动画 |
| 分页度量开销 | 段落级二分；页缓存 LRU；排版参数变化只即时重算当前章 |
| 正文内存膨胀 | 任意时刻仅持有当前章 ±2 章解码文本 + 5 章页缓存，其余留在磁盘 |
| 搜索卡 UI | 全异步 + 流式返回 + 取消令牌 |
| UI 线程卡顿 | 所有 Core 调用经 `Task.Run` 包装；渲染仅处理当前页文本 |
| GC 压力 | 大文本读取用 `ArrayPool`/`Span`；页缓存复用 `StringBuilder` |

**基准验收（tools/CoreBench 自动输出）：**
50 MB 样张：索引 ≤ 5 s；随机跳章 100 次平均 ≤ 100 ms；连续翻页 1000 次平均 ≤ 10 ms；稳态内存 ≤ 150 MB。

---

## 9. 开发里程碑

| 阶段 | 内容 | 产出 |
|---|---|---|
| M1（1 周） | Core 引擎：编码检测 + 章节索引 + 流式读取 + CLI 基准 | 核心层全绿测试 + 性能报告 |
| M2（1 周） | PageView 自绘翻页 + TextPager + 最小阅读窗口 | 能打开大书并流畅翻页 |
| M3（1 周） | SQLite 书架 + 进度记忆 + 目录抽屉 | 断点续读完整闭环 |
| M4（1–2 周） | 4 套主题 + 排版设置 + 全文搜索 + 书签 + TTS | 功能完整版 |
| M5（0.5 周） | 自包含发布 + Inno Setup 安装包 + 崩溃日志 | v1.0 发布物 |

---

## 10. 主要风险与应对

| 风险 | 影响 | 应对 |
|---|---|---|
| 章节正则误判（正文含「第一章」字样） | 目录错乱 | 空行 + 行首双重约束；用户可自定义正则；虚拟分章兜底 |
| GB18030 误判为 UTF-8 等编码乱码 | 全文乱码 | 严格解码探测 + 频率校验 + 手动指定并记忆 |
| `FormattedText` 度量在大字号下变慢 | 翻页掉帧 | 段落级二分 + 后台预分页 + 页缓存 |
| 文件在阅读中被外部修改/删除 | 数据不一致 | 打开时记录 size+mtime，切换章节时校验，变更则重建索引并尽量保进度 |
| 用户系统缺 .NET 运行时 | 无法启动 | 自包含单文件发布，代价约 +60 MB（或提供两个下载包） |

---

## 11. v2 展望（预留接口，不在 v1 实施）

- 格式插件化（EPUB 渲染管线复用分页/书架/进度）；
- 仿真翻页动画；
- 阅读数据统计（时速、字数、热力图）；
- 云同步进度（WebDAV）；
- Avalonia 跨平台迁移（Core/Services 层已解耦，可直接复用）。
