using System.Runtime.CompilerServices;
using InkReader.Core.IO;

namespace InkReader.Core.Search;

/// <summary>
/// 流式全文搜索：逐章按需加载、边搜边返回（IAsyncEnumerable）。
/// 调用方可用 CancellationToken 随时中止（新搜索取消旧任务）。
/// </summary>
public sealed class StreamSearcher
{
    private const int ExcerptRadius = 20;

    public async IAsyncEnumerable<SearchHit> SearchAsync(BookContext book, string keyword,
        bool ignoreCase = true, [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(keyword)) yield break;
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        for (int c = 0; c < book.Index.Chapters.Count; c++)
        {
            ct.ThrowIfCancellationRequested();
            string text = await book.LoadChapterTextAsync(c, ct).ConfigureAwait(false);
            var entry = book.Index.Chapters[c];

            int pos = 0;
            while ((pos = text.IndexOf(keyword, pos, comparison)) >= 0)
            {
                int start = Math.Max(0, pos - ExcerptRadius);
                int end = Math.Min(text.Length, pos + keyword.Length + ExcerptRadius);
                string excerpt = text[start..end].Replace('\n', ' ').Replace('\r', ' ');
                yield return new SearchHit(c, pos, entry.CharOffset + pos, excerpt);
                pos += keyword.Length;
            }
        }
    }
}
