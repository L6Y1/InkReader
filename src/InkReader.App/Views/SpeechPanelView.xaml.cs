using System.Windows.Controls;

namespace InkReader.App.Views;

/// <summary>
/// 朗读页签：状态行、当前段、控制行、角色与音色。交互全部由视图模型的命令驱动，
/// 这里不引用数据层，也不做平台判断。
/// </summary>
public partial class SpeechPanelView : UserControl
{
    public SpeechPanelView() => InitializeComponent();
}
