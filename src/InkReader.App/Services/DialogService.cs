using System.Windows;
using Microsoft.Win32;

namespace InkReader.App.Services;

/// <summary>需要与用户交互的系统对话框。</summary>
public interface IDialogService
{
    /// <summary>让用户选择一个或多个 TXT 文件；用户取消时返回空数组。</summary>
    IReadOnlyList<string> PickTxtFiles();
}

public sealed class DialogService : IDialogService
{
    public IReadOnlyList<string> PickTxtFiles()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "TXT 小说 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            Multiselect = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileNames : [];
    }
}
