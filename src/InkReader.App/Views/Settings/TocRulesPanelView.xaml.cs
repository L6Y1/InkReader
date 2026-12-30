using System.Windows.Controls;

namespace InkReader.App.Views.Settings;

/// <summary>
/// 目录规则二级面板：全局/本书规则列表与独立三级编辑视图。
/// </summary>
public partial class TocRulesPanelView : UserControl
{
    internal TextBox TocEditorNameBox => EditorView.TocEditorNameBox;
    internal RadioButton TocKindChapter => EditorView.TocKindChapter;
    internal RadioButton TocKindVolume => EditorView.TocKindVolume;
    internal Button TocSaveButton => EditorView.TocSaveButton;
    internal RadioButton TocScopeBook => EditorView.TocScopeBook;
    internal RadioButton TocScopeGlobal => EditorView.TocScopeGlobal;
    internal TextBlock TocTestStatus => EditorView.TocTestStatus;

    public TocRulesPanelView()
    {
        InitializeComponent();
    }
}
