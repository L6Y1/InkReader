using System.Windows.Controls;

namespace InkReader.App.Views.Settings;

/// <summary>
/// 替换净化二级面板：全局/本书规则列表与独立三级编辑视图。
/// </summary>
public partial class ReplacementPanelView : UserControl
{
    internal Button EditorDeleteButton => EditorView.EditorDeleteButton;
    internal Button EditorSaveButton => EditorView.EditorSaveButton;
    internal TextBlock EditorTestStatus => EditorView.EditorTestStatus;
    internal Button RestoreRuleButton => EditorView.RestoreRuleButton;
    internal TextBox RuleNameBox => EditorView.RuleNameBox;
    internal TextBox RulePatternBox => EditorView.RulePatternBox;
    internal RadioButton ScopeBook => EditorView.ScopeBook;
    internal RadioButton ScopeGlobal => EditorView.ScopeGlobal;
    internal RadioButton TargetBody => EditorView.TargetBody;

    public ReplacementPanelView()
    {
        InitializeComponent();
    }
}
