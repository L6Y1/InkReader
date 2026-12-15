using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace InkReader.App.ViewModels.Speech;

/// <summary>
/// 朗读面板的一组角色（固定角色 / 临时角色）：源列表、组内搜索、计数胶囊、空态与未出场分隔段。
/// 固定组按「本章出场 → 未出场」拆成两个集合；临时组所有角色都在 <see cref="Present"/>。
/// </summary>
public partial class RoleGroupViewModel : ObservableObject
{
    private readonly List<RoleVoiceVm> _source = [];
    private readonly bool _splitMissing;
    private readonly string _emptyAllText;

    public RoleGroupViewModel(string label, string emptyAllText, bool splitMissing)
    {
        Label = label;
        _emptyAllText = emptyAllText;
        _splitMissing = splitMissing;
    }

    public string Label { get; }

    public ObservableCollection<RoleVoiceVm> Present { get; } = [];

    public ObservableCollection<RoleVoiceVm> Missing { get; } = [];

    /// <summary>组内搜索词，逐字绑定。</summary>
    [ObservableProperty]
    private string _query = string.Empty;

    partial void OnQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasQuery));
        OnPropertyChanged(nameof(Keyword));
        Refresh(resetToTop: true);
    }

    public string Keyword => Query.Trim();

    public bool HasQuery => Query.Length > 0;

    public bool HasMembers => _source.Count > 0;

    public int Total => _source.Count;

    public int MatchCount => Present.Count + Missing.Count;

    public string CountText => Keyword.Length > 0 ? $"{MatchCount} / {Total}" : Total.ToString();

    public bool ShowDivider => Missing.Count > 0;

    public string DividerText => $"本章未出场 · {Missing.Count}";

    public bool IsEmpty => Total == 0;

    public bool IsNoMatch => Total > 0 && MatchCount == 0;

    public bool ShowEmpty => IsEmpty || IsNoMatch;

    public string EmptyText => IsEmpty ? _emptyAllText : $"没有匹配的{Label}";

    /// <summary>列表需要回到顶部时通知视图（输入 / 清空搜索词后）。</summary>
    public event Action? ResetScrollRequested;

    /// <summary>换一批源成员（重新分析 / 换章 / 固定 / 删除后调用），保留当前搜索词。</summary>
    public void SetSource(IEnumerable<RoleVoiceVm> roles, bool resetToTop)
    {
        _source.Clear();
        _source.AddRange(roles);
        Refresh(resetToTop);
    }

    /// <summary>新章 / 清空时用：清掉搜索词并换源成员，输入框随绑定清空。</summary>
    public void Load(IEnumerable<RoleVoiceVm> roles)
    {
        _source.Clear();
        _source.AddRange(roles);
        if (Query.Length > 0)
        {
            Query = string.Empty;   // OnQueryChanged 会按新源刷新并回到顶部
            return;
        }
        Refresh(resetToTop: true);
    }

    /// <summary>清空搜索词（按钮 / Esc / 联动）；原本就没有文字时不做任何事，保持列表滚动位置。</summary>
    [RelayCommand]
    private void ClearQuery()
    {
        if (Query.Length > 0)
            Query = string.Empty;
    }

    /// <summary>按当前搜索词（去首尾空白、忽略大小写、只匹配角色名）重算本组可见成员。</summary>
    public void Refresh(bool resetToTop)
    {
        string keyword = Keyword;
        var present = new List<RoleVoiceVm>();
        var missing = new List<RoleVoiceVm>();
        foreach (var role in _source)
        {
            if (keyword.Length > 0
                && role.Speaker.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            if (_splitMissing && role.IsMissing)
                missing.Add(role);
            else
                present.Add(role);
        }
        Sync(Present, present);
        Sync(Missing, missing);
        NotifyState();
        if (resetToTop) ResetScrollRequested?.Invoke();
    }

    /// <summary>
    /// 把可见集合就地同步成 <paramref name="desired"/>：相同行不重建，只增删 / 调整顺序，
    /// 这样暂停、切句、固定 / 删除触发的刷新不会让列表滚动位置跳回顶部。
    /// </summary>
    private static void Sync(ObservableCollection<RoleVoiceVm> target, List<RoleVoiceVm> desired)
    {
        for (int i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], desired[i])) continue;
            int existing = -1;
            for (int j = i + 1; j < target.Count; j++)
            {
                if (ReferenceEquals(target[j], desired[i])) { existing = j; break; }
            }
            if (existing >= 0) target.Move(existing, i);
            else target.Insert(i, desired[i]);
        }
        while (target.Count > desired.Count)
            target.RemoveAt(target.Count - 1);
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(HasMembers));
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(MatchCount));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(ShowDivider));
        OnPropertyChanged(nameof(DividerText));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsNoMatch));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }
}
