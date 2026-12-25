namespace InkReader.App.ViewModels;

/// <summary>书架排序字段（顺序与 UI 弹层固定一致）。</summary>
public enum ShelfSortField
{
    LastRead,
    AddedAt,
    Title,
    Progress,
    WordCount,
}

/// <summary>排序方向。</summary>
public enum ShelfSortDirection
{
    Ascending,
    Descending,
}

/// <summary>一个书架的排序选择；缺省为「最近阅读 · 降序」。</summary>
public sealed record ShelfSort(ShelfSortField Field, ShelfSortDirection Direction)
{
    public static ShelfSort Default { get; } = new(ShelfSortField.LastRead, ShelfSortDirection.Descending);

    public static ShelfSortDirection NaturalDirection(ShelfSortField field)
        => field == ShelfSortField.Title ? ShelfSortDirection.Ascending : ShelfSortDirection.Descending;

    public string FieldLabel => Field switch
    {
        ShelfSortField.LastRead => "最近阅读",
        ShelfSortField.AddedAt => "加入时间",
        ShelfSortField.Title => "书名",
        ShelfSortField.Progress => "阅读进度",
        ShelfSortField.WordCount => "字数",
        _ => "最近阅读",
    };

    public string DirectionLabel => Direction == ShelfSortDirection.Ascending ? "升序" : "降序";

    public string ButtonText => $"排序：{FieldLabel} · {DirectionLabel}";

    public string ToStorage() => $"{(int)Field}:{(int)Direction}";

    public static ShelfSort FromStorage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Default;
        var parts = raw.Split(':');
        if (parts.Length != 2) return Default;
        if (!Enum.TryParse<ShelfSortField>(parts[0], out var field) ||
            !Enum.TryParse<ShelfSortDirection>(parts[1], out var direction) ||
            !Enum.IsDefined(field) || !Enum.IsDefined(direction))
            return Default;
        return new ShelfSort(field, direction);
    }
}
