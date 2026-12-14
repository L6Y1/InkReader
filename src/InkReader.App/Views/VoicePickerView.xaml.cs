using System.Windows.Controls;

namespace InkReader.App.Views;

/// <summary>
/// 就地展开的音色选择器（规范 v2.4 §3.8）。只负责画：搜索、固定高 240 的列表与试听，
/// 选中 / 试听做什么由 <see cref="ViewModels.Speech.VoicePickerViewModel"/> 的回调决定，
/// 朗读页签与设置 · 朗读共用。
/// </summary>
public partial class VoicePickerView : UserControl
{
    public VoicePickerView() => InitializeComponent();
}
