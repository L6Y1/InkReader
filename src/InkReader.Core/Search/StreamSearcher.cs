using System.Runtime.CompilerServices;
using InkReader.Core.Replacement;
using InkReader.Core.IO;

namespace InkReader.Core.Search;

/// <summary>
/// 流式全文搜索：逐章按需加载、边搜边返回（IAsyncEnumerable）。
/// 调用方可用 CancellationToken 随时中止（新搜索取消旧任务）。
///
/// 搜索始终在原文上匹配（偏移天然是原文坐标）。传入 <paramref name="cleanup"/> 时，
/// 匹配与关键词有交集的已净化删除区间被过滤掉：被删除的文本不出现在搜索结果中，
/// 而保留在正文里的文本（含作者话）照常命中。
/// </summary>
public sealed class StreamSearcher
{
    private const int ExcerptRadius = 20;

    public async IAsyncEnumerable<SearchHit> SearchAsync(BookContext book, string keyword,
        bool ignoreCase = true, [EnumeratorCancellation] CancellationToken ct = default,
        ReplacementEngine? cleanup = null)
    {
        if (string.IsNullOrEmpty(keyword)) yield break;
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        for (int c = 0; c < book.Index.Chapters.Count; c++)
        {
            ct.ThrowIfCancellationRequested();
            string text = await book.LoadChapterTextAsync(c, ct).ConfigureAwait(false);
            var entry = book.Index.Chapters[c];
            TextMap? map = cleanup is { HasBodyRules: true } ? cleanup.CleanChapter(text).Map : null;

            int pos = 0;
            while ((pos = text.IndexOf(keyword, pos, comparison)) >= 0)
            {
                int length = keyword.Length;
                if (map is not null && map.IntersectsDeleted(pos, pos + length))
                {
                    pos += length;
                    continue;
                }
                int start = Math.Max(0, pos - ExcerptRadius);
                int end = Math.Min(text.Length, pos + length + ExcerptRadius);
                string excerpt = text[start..end].Replace('\n', ' ').Replace('\r', ' ');
                yield return new SearchHit(c, pos, entry.CharOffset + pos, excerpt);
                pos += length;
            }
        }
    }
}
