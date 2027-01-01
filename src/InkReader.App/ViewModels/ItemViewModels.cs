using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using InkReader.App.Themes;

namespace InkReader.App.ViewModels;

/// <summary>目录中的一个章节。</summary>
public partial class ChapterItemVm : ObservableObject
{
    public int Index { get; init; }

    /// <summary>目录行显示的章标题（按当前净化规则清洗后的标题，可随规则变化刷新）。</summary>
    [ObservableProperty]
    private string _title = string.Empty;

    /// <summary>所属卷分组下标；-1 表示本书平铺（无卷分组）。</summary>
    public int GroupIndex { get; init; } = -1;

    /// <summary>是否为当前章。目录行据此显示强调色和左侧竖条。</summary>
    [ObservableProperty]
    private bool _isCurrent;

    /// <summary>估算的页数，例如「12 页」；尚未估算时为空。</summary>
    [ObservableProperty]
    private string _pageCount = string.Empty;
}

/// <summary>目录中的卷分组头（原文卷 / 部，或隐含「未分卷」组）。点击切换该组折叠。</summary>
public partial class TocGroupVm : ObservableObject
{
    public int GroupIndex { get; init; }

    /// <summary>卷标题（可随净化规则变化刷新）。</summary>
    [ObservableProperty]
    private string _title = string.Empty;

    public bool IsImplicit { get; init; }
    public int StartChapter { get; init; }
    public int ChapterCount { get; init; }

    /// <summary>是否展开；默认展开。</summary>
    [ObservableProperty]
    private bool _isExpanded = true;

    public bool IsCollapsed => !IsExpanded;

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(IsCollapsed));
}

/// <summary>书架卡片：2:3 渐变封面（书籍 id 哈希取色）+ 竖排书名与字数。</summary>
public sealed partial class ShelfItemVm : ObservableObject
{
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string VerticalTitle { get; init; }
    public required string CoverSubtitle { get; init; }
    public required Brush CoverBrush { get; init; }
    public ImageSource? CoverImage { get; init; }
    public bool HasCustomCover => CoverImage is not null;
    public double Percent { get; init; }
    public required Data.Models.BookRecord Book { get; init; }

    /// <summary>长按启动书籍多选后的勾选态（仅视图状态）。</summary>
    [ObservableProperty]
    private bool _isBatchSelected;
}

/// <summary>书签。GlobalOffset 为全书字符偏移，跳转直接重排定位。</summary>
public sealed class BookmarkVm
{
    public required long Id { get; init; }
    public required string Title { get; init; }
    public required string Excerpt { get; init; }
    public required string Meta { get; init; }
    public required long GlobalOffset { get; init; }
}

/// <summary>搜索结果。Keyword 供摘要高亮。</summary>
public sealed class SearchResultVm
{
    public required string ChapterTitle { get; init; }
    public required string Excerpt { get; init; }
    public required string Keyword { get; init; }
    public required long GlobalOffset { get; init; }
    public required int KeywordLength { get; init; }
}

/// <summary>设置首页中的一张主题色卡。</summary>
public partial class ThemeItemVm : ObservableObject
{
    public required ReaderTheme Theme { get; init; }
    public string Name => Theme.Name;

    /// <summary>色块：上下两段硬切渐变（62% 底色 / 38% 强调色）。</summary>
    public required LinearGradientBrush ChipBrush { get; init; }

    /// <summary>是否为当前主题。</summary>
    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>正文字体来源分类。</summary>
public enum FontSourceKind { Preset, Imported, System }

/// <summary>正文字体选项：名称、渲染用的字体栈和界面上的显示名。</summary>
public partial class FontOptionVm : ObservableObject
{
    public required string Name { get; init; }
    public required string Stack { get; init; }
    public required string DisplayName { get; init; }

    /// <summary>真实字体族名（系统/已导入字体用于去重与展示）。</summary>
    public string FamilyName { get; init; } = string.Empty;

    /// <summary>字体来源：内置推荐 / 已导入 / 本机系统。</summary>
    public FontSourceKind Source { get; init; } = FontSourceKind.Preset;

    /// <summary>已导入字体记录 ID（仅 <see cref="FontSourceKind.Imported"/> 有效）。</summary>
    public string? ImportedId { get; init; }

    /// <summary>已导入字体托管文件名。</summary>
    public string? FileName { get; init; }

    /// <summary>导入时的原始文件名。</summary>
    public string? OriginalFileName { get; init; }

    /// <summary>预构建的 WPF 字体对象，避免列表滚动时反复解析 URI。</summary>
    public FontFamily? CachedFamily { get; init; }

    /// <summary>界面绑定的预览字体对象。</summary>
    public FontFamily PreviewFontFamily => CachedFamily ?? new FontFamily(Stack);

    public bool IsImported => Source == FontSourceKind.Imported;

    public string SourceLabel => Source switch
    {
        FontSourceKind.Imported => "已导入",
        FontSourceKind.System => "系统",
        _ => "推荐",
    };

    /// <summary>是否为当前使用的字体。</summary>
    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>点击区编辑器中的一个格子。</summary>
public partial class TapZoneCellVm : ObservableObject
{
    public int Index { get; init; }

    /// <summary>图标资源键，由界面换算成图标。</summary>
    [ObservableProperty]
    private string _iconKey = string.Empty;

    [ObservableProperty]
    private string _label = string.Empty;

    /// <summary>是否绑定了动作。已绑定的格子使用强调色。</summary>
    [ObservableProperty]
    private bool _isBound;
}
