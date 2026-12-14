using System.Windows;
using System.Windows.Controls;
using InkReader.App.ViewModels.Settings;

namespace InkReader.App.Views.Settings;

/// <summary>
/// 朗读二级面板：语速、朗读方式、在线服务与密钥、默认音色、缓存。
/// 密码框不参与绑定（避免明文进绑定系统），只在保存时把输入交给视图模型。
/// </summary>
public partial class VoicePanelView : UserControl
{
    public VoicePanelView()
    {
        InitializeComponent();
        // 密钥输入框是只写的：保存成功后清空，界面只留末 4 位
        AiKeyBox.PasswordChanged += (_, _) => Pass(vm => vm.AiKeyInput = AiKeyBox.Password);
        TencentIdBox.PasswordChanged += (_, _) => Pass(vm => vm.TencentSecretIdInput = TencentIdBox.Password);
        TencentKeyBox.PasswordChanged += (_, _) => Pass(vm => vm.TencentSecretKeyInput = TencentKeyBox.Password);
    }

    private void OnSaveServiceClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel { VoicePanel: { } panel }) return;
        panel.SaveServiceCommand.Execute(null);
        AiKeyBox.Clear();
        TencentIdBox.Clear();
        TencentKeyBox.Clear();
    }

    private void Pass(Action<VoiceSettingsViewModel> apply)
    {
        if (DataContext is SettingsViewModel { VoicePanel: { } panel }) apply(panel);
    }
}
