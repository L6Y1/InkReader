namespace InkReader.Core.Paging;

/// <summary>
/// 分页策略接口。M2 起由 WPF 层提供基于 FormattedText 实际度量的实现；
/// 引擎层仅依赖本抽象，保持 Core 无 UI 依赖。
/// </summary>
public interface ITextPager
{
    /// <summary>把一章文本切分为页。</summary>
    IReadOnlyList<PageSlice> Paginate(string chapterText, int chapterIndex);
}
