using System.Globalization;
using InkReader.Data.Models;

namespace InkReader.App.ViewModels;

/// <summary>
/// 书架排序谓词。所有视图共用同一套口径，并列时落到稳定次序，避免刷新或切换书架后跳动。
/// </summary>
internal static class ShelfSortComparer
{
    public static List<ShelfBookEntry> Sort(IEnumerable<ShelfBookEntry> entries, ShelfSort sort)
    {
        var list = entries.ToList();
        list.Sort((a, b) => Compare(a, b, sort));
        return list;
    }

    private static int Compare(ShelfBookEntry a, ShelfBookEntry b, ShelfSort sort)
    {
        int primary = sort.Field switch
        {
            ShelfSortField.LastRead => CompareLastRead(a, b, sort.Direction),
            ShelfSortField.AddedAt => CompareDirection(a.JoinedAt.CompareTo(b.JoinedAt), sort.Direction),
            ShelfSortField.Title => CompareDirection(CompareTitle(a.Book.Title, b.Book.Title), sort.Direction),
            ShelfSortField.Progress => CompareDirection(
                (a.Book.Progress?.Percent ?? 0).CompareTo(b.Book.Progress?.Percent ?? 0), sort.Direction),
            ShelfSortField.WordCount => CompareDirection(
                a.Book.TotalChars.CompareTo(b.Book.TotalChars), sort.Direction),
            _ => 0,
        };
        if (primary != 0) return primary;

        // 最近阅读无时钟值的书无论方向都排在有值的书之后，它们之间按加入时间倒序。
        if (sort.Field == ShelfSortField.LastRead &&
            (a.Book.LastReadAt is null || b.Book.LastReadAt is null))
        {
            int joined = b.JoinedAt.CompareTo(a.JoinedAt);
            if (joined != 0) return joined;
            int title = CompareTitle(a.Book.Title, b.Book.Title);
            return title != 0 ? title : a.Book.Id.CompareTo(b.Book.Id);
        }

        int stableTitle = CompareTitle(a.Book.Title, b.Book.Title);
        if (stableTitle != 0) return stableTitle;
        int stableJoined = b.JoinedAt.CompareTo(a.JoinedAt);
        return stableJoined != 0 ? stableJoined : a.Book.Id.CompareTo(b.Book.Id);
    }

    private static int CompareLastRead(ShelfBookEntry a, ShelfBookEntry b, ShelfSortDirection direction)
    {
        if (a.Book.LastReadAt is null && b.Book.LastReadAt is null) return 0;
        if (a.Book.LastReadAt is null) return 1;
        if (b.Book.LastReadAt is null) return -1;
        return CompareDirection(a.Book.LastReadAt.Value.CompareTo(b.Book.LastReadAt.Value), direction);
    }

    private static int CompareDirection(int natural, ShelfSortDirection direction)
        => direction == ShelfSortDirection.Ascending ? natural : -natural;

    /// <summary>按书架展示书名的中文区域规则比较（忽略英文大小写）。</summary>
    private static int CompareTitle(string a, string b)
        => string.Compare(ShelfViewModel.DisplayTitle(a), ShelfViewModel.DisplayTitle(b),
            CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
}
