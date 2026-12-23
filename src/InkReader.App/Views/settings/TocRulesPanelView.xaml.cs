using System.Windows.Controls;

namespace InkReader.App.Views.Settings;

/// <summary>
/// 目录规则二级面板（规范 §3.16）：全局规则 / 本书规则两页签、当前书识别统计、
/// 内置目录规则库与自建规则列表，以及面板内三级规则编辑视图。
/// 绑定与状态全在 <c>SettingsViewModel.Toc</c> 与 <c>TocRuleEditorViewModel</c>。
/// </summary>
public partial class TocRulesPanelView : UserControl
{
    public TocRulesPanelView()
    {
        InitializeComponent();
    }
}
