namespace InkReader.App.Text;

/// <summary>
/// 一个视觉行：折行结果 + 在页内文本中的源坐标 + 实际缩进。
/// 由分页器产出、渲染层直接绘制，两侧不再各自折行（断点天然一致）。
/// </summary>
/// <param name="Text">本行文本。</param>
/// <param name="SourceStart">本行第一个字符在页文本中的下标。</param>
/// <param name="Indent">本行实际左缩进（DPI 无关单位），首行含段首缩进。</param>
/// <param name="ParagraphEnd">本行是否为段落最后一行（段间距在它之后追加）。</param>
public readonly record struct VisualLine(string Text, int SourceStart, double Indent, bool ParagraphEnd = false);
