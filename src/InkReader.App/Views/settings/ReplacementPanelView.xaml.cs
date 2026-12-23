using System.Windows.Controls;

namespace InkReader.App.Views.Settings;

/// <summary>
/// 替换净化二级面板（原正文净化，规范 §3.15 / §3.16）：全局规则 / 本书规则两页签、
/// 总开关、本书统计、确认卡（全局页签）、候选水印（本书页签）、规则列表与面板内三级规则编辑视图。
/// 绑定与状态全在 <c>SettingsViewModel.Replacement</c> 与 <c>ReplacementRuleEditorViewModel</c>。
/// </summary>
public partial class ReplacementPanelView : UserControl
{
    public ReplacementPanelView()
    {
        InitializeComponent();
    }
}
