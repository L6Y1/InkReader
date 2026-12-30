using System.Windows.Controls;

namespace InkReader.App.Views.Settings;

/// <summary>设置面板：一级首页和五个二级面板（排版 / 朗读 / 目录规则 / 替换净化 / 点击区），同一时间只显示其中一个。</summary>
public partial class SettingsPanelView : UserControl
{
    public SettingsPanelView()
    {
        InitializeComponent();
    }
}
