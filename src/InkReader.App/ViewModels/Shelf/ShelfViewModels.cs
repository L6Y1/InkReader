using CommunityToolkit.Mvvm.ComponentModel;

namespace InkReader.App.ViewModels;

/// <summary>书架界面需要重新落焦的目标。</summary>
public enum ShelfFocusTarget
{
    None,
    CurrentTab,
    NewShelfButton,
    SortButton,
    MoreButton,
    MoreShelvesButton,
    ShelfNameInput,
    BookCardOrNeighbor,
    SearchBox,
    ImportEmptyButton,
    BookBatchCopyButton,
    BookBatchDeleteButton,
}

/// <summary>焦点回退请求；<see cref="Argument"/> 按目标携带书架 id 或卡片定位信息。</summary>
public sealed record ShelfFocusRequest(ShelfFocusTarget Target, object? Argument = null);

/// <summary>卡片从列表消失时，用原位置索引承接焦点。</summary>
public sealed record ShelfBookFocusHint(long BookId, int Index);

/// <summary>书架切换条上的一项；Id 为 null 表示内置「全部书籍」。</summary>
public sealed partial class ShelfTabVm : ObservableObject
{
    public long? Id { get; }
    public string Name { get; }
    public bool IsAllBooks => Id is null;
    public string ToolTip => Name;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>「更多」弹层批量删除模式下的勾选态（仅视图状态）。</summary>
    [ObservableProperty]
    private bool _isBatchSelected;

    /// <summary>批量复制目标书架弹层中的勾选态（仅视图状态）。</summary>
    [ObservableProperty]
    private bool _isCopyTargetSelected;

    public string AutomationName => IsSelected ? $"{Name}，已选中" : Name;

    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(AutomationName));

    public ShelfTabVm(long? id, string name)
    {
        Id = id;
        Name = name;
    }
}

/// <summary>排序弹层中的一行字段选项。</summary>
public sealed partial class ShelfSortOptionVm : ObservableObject
{
    public ShelfSortField Field { get; }
    public string Label { get; }

    [ObservableProperty]
    private bool _isSelected;

    public string AutomationName => IsSelected ? $"排序字段：{Label}，当前选中" : $"排序字段：{Label}";

    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(AutomationName));

    public ShelfSortOptionVm(ShelfSortField field)
    {
        Field = field;
        Label = new ShelfSort(field, ShelfSortDirection.Descending).FieldLabel;
    }
}

/// <summary>书籍菜单「书架归属」子菜单中的一行。</summary>
public sealed class ShelfMembershipVm
{
    public long ShelfId { get; }
    public string Name { get; }
    public bool IsMember { get; }
    public string AutomationName => IsMember ? $"{Name}，已加入" : $"{Name}，未加入";

    public ShelfMembershipVm(long shelfId, string name, bool isMember)
    {
        ShelfId = shelfId;
        Name = name;
        IsMember = isMember;
    }
}

/// <summary>新建 / 重命名书架对话框的状态。</summary>
public sealed partial class ShelfNameDialogVm : ObservableObject
{
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string ConfirmText { get; init; } = string.Empty;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _errorText = string.Empty;

    public bool HasError => ErrorText.Length > 0;

    partial void OnNameChanged(string value)
    {
        if (ErrorText.Length > 0) ErrorText = string.Empty;
    }

    partial void OnErrorTextChanged(string value) => OnPropertyChanged(nameof(HasError));
}
