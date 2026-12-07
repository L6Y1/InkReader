namespace InkReader.Core.Paging;

/// <summary>
/// 按字符数估算的简单分页器（骨架实现 / 无 UI 环境使用）。
/// 优先在目标字数附近的换行处断页，避免把段落切得太碎。
/// </summary>
public sealed class CharsPerPagePager : ITextPager
{
    private const int NewlineLookahead = 240;

    public int CharsPerPage { get; set; }

    public CharsPerPagePager(int charsPerPage = 900)
    {
        CharsPerPage = charsPerPage > 0 ? charsPerPage : 900;
    }

    public IReadOnlyList<PageSlice> Paginate(string chapterText, int chapterIndex)
    {
        var pages = new List<PageSlice>();
        if (chapterText.Length == 0)
        {
            pages.Add(new PageSlice(chapterIndex, 0, 0, string.Empty));
            return pages;
        }

        int pageStart = 0;
        int pageIndex = 0;
        while (pageStart < chapterText.Length)
        {
            int target = pageStart + CharsPerPage;
            int end;
            if (target >= chapterText.Length)
            {
                end = chapterText.Length;
            }
            else
            {
                int searchEnd = Math.Min(target + NewlineLookahead, chapterText.Length);
                int nl = chapterText.IndexOf('\n', target, searchEnd - target);
                end = nl >= 0 ? nl + 1 : target;
            }
            if (end <= pageStart) end = pageStart + 1; // 保护性兜底

            pages.Add(new PageSlice(chapterIndex, pageIndex, pageStart,
                chapterText.Substring(pageStart, end - pageStart)));
            pageStart = end;
            pageIndex++;
        }
        return pages;
    }
}
