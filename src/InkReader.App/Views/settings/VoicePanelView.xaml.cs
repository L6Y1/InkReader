using System.Windows;
using System.Windows.Controls;
using InkReader.App.ViewModels.Settings;

namespace InkReader.App.Views.Settings;

/// <summary>
/// 朗读二级面板：语速、朗读方式、在线服务（AI 分析服务 / 语音平台 / 语音合成凭据 / 目录状态卡）、
/// 音色档位、默认音色、缓存。
/// 密码框不参与绑定（避免明文进绑定系统），只在保存时把输入交给视图模型；
/// 校验通过并保存成功后才清空全部密码框，校验失败时保留输入方便补全。
/// </summary>
public partial class VoicePanelView : UserControl
{
    private VoiceSettingsViewModel? _panel;

    public VoicePanelView()
    {
        InitializeComponent();
        // 密钥输入框是只写的：保存成功后清空，界面只留末 4 位
        AiKeyBox.PasswordChanged += (_, _) => Pass(vm => vm.AiKeyInput = AiKeyBox.Password);
        TencentIdBox.PasswordChanged += (_, _) => Pass(vm => vm.TencentSecretIdInput = TencentIdBox.Password);
        TencentKeyBox.PasswordChanged += (_, _) => Pass(vm => vm.TencentSecretKeyInput = TencentKeyBox.Password);
        DoubaoApiKeyBox.PasswordChanged += (_, _) => Pass(vm => vm.DoubaoApiKeyInput = DoubaoApiKeyBox.Password);
        VolcAccessKeyBox.PasswordChanged += (_, _) => Pass(vm => vm.VolcAccessKeyInput = VolcAccessKeyBox.Password);
        VolcSecretKeyBox.PasswordChanged += (_, _) => Pass(vm => vm.VolcSecretKeyInput = VolcSecretKeyBox.Password);
        DataContextChanged += (_, _) => HookPanel();
        HookPanel();
    }

    /// <summary>订阅 / 换绑「保存成功」事件：保存成功才清空所有密钥输入框。</summary>
    private void HookPanel()
    {
        if (_panel is not null) _panel.Saved -= OnSaved;
        _panel = (DataContext as SettingsViewModel)?.VoicePanel;
        if (_panel is not null) _panel.Saved += OnSaved;
    }

    private void OnSaved(object? sender, EventArgs e)
    {
        AiKeyBox.Clear();
        TencentIdBox.Clear();
        TencentKeyBox.Clear();
        DoubaoApiKeyBox.Clear();
        VolcAccessKeyBox.Clear();
        VolcSecretKeyBox.Clear();
    }

    private void OnSaveServiceClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel { VoicePanel: { } panel }) return;
        panel.SaveServiceCommand.Execute(null);
    }

    private void Pass(Action<VoiceSettingsViewModel> apply)
    {
        if (DataContext is SettingsViewModel { VoicePanel: { } panel }) apply(panel);
    }
}
