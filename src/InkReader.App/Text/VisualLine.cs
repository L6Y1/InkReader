namespace InkReader.App.Text;

/// <summary>视觉行的种类：普通正文 / 折叠作者话条 / 展开作者话标题条 / 展开作者话正文。</summary>
public enum VisualLineKind
{
    Body,
    NoteBar,
    NoteHeader,
    NoteBody,
}

/// <summary>
/// 一个视觉行：折行结果 + 在页内文本中的源坐标 + 实际缩进。
/// 由分页器产出、渲染层直接绘制，两侧不再各自折行（断点天然一致）。
/// </summary>
/// <param name="Text">本行文本。</param>
/// <param name="SourceStart">本行第一个字符在页文本中的下标（折叠条 / 标题条为 -1）。</param>
/// <param name="Indent">本行实际左缩进（DPI 无关单位），首行含段首缩进。</param>
/// <param name="ParagraphEnd">本行是否为段落最后一行（段间距在它之后追加）。</param>
/// <param name="Kind">行种类；非正文行使用不同字号 / 颜色 / 行高。</param>
/// <param name="Note">作者话行所属的作者话序号（章内从 0 开始）；正文行为 -1。</param>
public readonly record struct VisualLine(
    string Text,
    int SourceStart,
    double Indent,
    bool ParagraphEnd = false,
    VisualLineKind Kind = VisualLineKind.Body,
    int Note = -1)
{
    /// <summary>折叠条或展开标题条：可点击切换展开状态。</summary>
    public bool IsNoteToggle => Kind is VisualLineKind.NoteBar or VisualLineKind.NoteHeader;

    /// <summary>正文或展开的作者话正文：可以选中、参与高亮。</summary>
    public bool IsSelectableText => Kind is VisualLineKind.Body or VisualLineKind.NoteBody;

    /// <summary>属于正文排版半径（用于诊断与测试）。</summary>
    public bool IsBody => Kind == VisualLineKind.Body;
}
