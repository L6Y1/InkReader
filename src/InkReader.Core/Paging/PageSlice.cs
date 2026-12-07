namespace InkReader.Core.Paging;

/// <summary>
/// 一页文本（翻页 = 取相邻 PageSlice，O(1)）。
/// </summary>
/// <param name="StartsMidParagraph">
/// 页首是否处于段中续接状态（跨页断段的续接部分）。
/// 为 true 时首段不应用段首缩进，与分页器的折行宽度保持一致。
/// </param>
/// <param name="Layout">
/// 可选的版式数据（由具体平台的 pager 附加，如 WPF 的视觉行列表）。
/// Core 层不解释其内容，仅负责透传。
/// </param>
public readonly record struct PageSlice(
    int ChapterIndex,
    int PageIndex,
    int StartCharOffset,
    string Text,
    bool StartsMidParagraph = false,
    object? Layout = null);
