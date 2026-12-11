using System.Windows;
using Microsoft.Win32;

namespace InkReader.App.Services;

/// <summary>需要与用户交互的系统对话框。</summary>
public interface IDialogService
{
    /// <summary>让用户选择一个 TXT 文件；用户取消时返回 null。</summary>
    string? PickTxtFile();
}

public sealed class DialogService : IDialogService
{
    public string? PickTxtFile()
    {
        var dialog = new OpenFileDialog { Filter = "TXT 小说 (*.txt)|*.txt|所有文件 (*.*)|*.*" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
