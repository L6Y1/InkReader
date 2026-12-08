namespace InkReader.Core.Settings;

/// <summary>阅读页九宫格的单击动作。</summary>
public enum TapAction
{
    /// <summary>空置：点击不产生动作。</summary>
    None = 0,
    PrevPage,
    NextPage,
    ToggleChrome,
    AddBookmark,
}

/// <summary>
/// 阅读页九宫格点击区（3 行 × 3 列，索引 = 行 * 3 + 列）。
/// 以动作 id 字符串持久化，便于跨版本兼容与人工排查（不用枚举序号，避免重排后错位）。
/// </summary>
public sealed class TapZoneMap
{
    public const int Columns = 3;
    public const int Rows = 3;
    public const int CellCount = Columns * Rows;

    /// <summary>循环切换顺序：上一页 → 下一页 → 开合边栏 → 添加书签 → 无动作。</summary>
    private static readonly TapAction[] CycleOrder =
        [TapAction.PrevPage, TapAction.NextPage, TapAction.ToggleChrome, TapAction.AddBookmark, TapAction.None];

    /// <summary>默认：左列上一页、右列下一页、正中格开合上下边栏，上下中格空置。</summary>
    public static TapZoneMap Default { get; } = new(
    [
        TapAction.PrevPage, TapAction.None, TapAction.NextPage,
        TapAction.PrevPage, TapAction.ToggleChrome, TapAction.NextPage,
        TapAction.PrevPage, TapAction.None, TapAction.NextPage,
    ]);

    private readonly TapAction[] _cells;

    private TapZoneMap(TapAction[] cells) => _cells = cells;

    /// <summary>读取某一格的动作；越界按「空置」处理。</summary>
    public TapAction this[int index]
        => index >= 0 && index < CellCount ? _cells[index] : TapAction.None;

    /// <summary>按列（0/1/2）与行（0/1/2）读取，便于 UI 布局代码与测试书写。</summary>
    public TapAction At(int row, int column) => this[row * Columns + column];

    /// <summary>替换某一格的动作，返回新实例（不可变，便于对比与回滚）。</summary>
    public TapZoneMap With(int index, TapAction action)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, CellCount);
        var next = (TapAction[])_cells.Clone();
        next[index] = action;
        return new TapZoneMap(next);
    }

    /// <summary>按 <see cref="CycleOrder"/> 轮转到下一个动作。</summary>
    public TapZoneMap Next(int index)
    {
        int at = Array.IndexOf(CycleOrder, this[index]);
        return With(index, CycleOrder[(at + 1) % CycleOrder.Length]);
    }

    /// <summary>该格是否绑定了动作（空置格不显示可点光标、不高亮）。</summary>
    public bool IsBound(int index) => this[index] != TapAction.None;

    public string[] ToStorage() => _cells.Select(ToId).ToArray();

    /// <summary>
    /// 从持久化结果恢复：缺失、未知或长度不符的项回退到默认值，
    /// 保证配置文件损坏或旧版本残留时界面仍然可用。
    /// </summary>
    public static TapZoneMap FromStorage(IEnumerable<string?>? raw)
    {
        var cells = (TapAction[])Default._cells.Clone();
        if (raw is null) return Default;

        int i = 0;
        foreach (string? item in raw)
        {
            if (i >= CellCount) break;                       // 多余项忽略
            if (TryParseId(item, out TapAction action)) cells[i] = action;
            i++;                                             // 未知项保留默认
        }
        return i == 0 ? Default : new TapZoneMap(cells);
    }

    /// <summary>动作 → 存储 id。</summary>
    public static string ToId(TapAction action) => action switch
    {
        TapAction.PrevPage => "prev",
        TapAction.NextPage => "next",
        TapAction.ToggleChrome => "chrome",
        TapAction.AddBookmark => "bookmark",
        _ => "none",
    };

    /// <summary>存储 id → 动作（兼容旧写法：书名号内的中文名，均小写比较）。</summary>
    public static bool TryParseId(string? id, out TapAction action)
    {
        switch (id?.Trim().ToLowerInvariant())
        {
            case "prev":
            case "prev-page":
                action = TapAction.PrevPage;
                return true;
            case "next":
            case "next-page":
                action = TapAction.NextPage;
                return true;
            case "chrome":
            case "toggle-chrome":
                action = TapAction.ToggleChrome;
                return true;
            case "bookmark":
            case "add-bookmark":
                action = TapAction.AddBookmark;
                return true;
            case "none":
            case "":
                action = TapAction.None;
                return true;
            default:
                action = TapAction.None;
                return false;
        }
    }
}
