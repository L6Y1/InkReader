using System.Windows.Controls;

namespace InkReader.App.Views.Settings;

/// <summary>
/// 正文净化二级面板（规范 §3.15 B / C）：列表态（总开关、内置规则确认、本书统计、候选水印、规则列表）
/// 与规则编辑态（面板内三级视图）互斥显示。绑定与状态全在 <c>SettingsViewModel.Cleanup</c> 与
/// <c>CleanupRuleEditorViewModel</c>，这里只负责加载视图。
/// </summary>
public partial class CleanupPanelView : UserControl
{
    public CleanupPanelView()
    {
        InitializeComponent();
    }
}
