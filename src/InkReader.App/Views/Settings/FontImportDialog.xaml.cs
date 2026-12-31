using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using InkReader.App.ViewModels.Settings;
using Microsoft.Win32;

namespace InkReader.App.Views.Settings;

/// <summary>字体导入居中弹窗（纯视觉：多选文件对话框、拖拽高亮与遮罩关闭）。</summary>
public partial class FontImportDialog : UserControl
{
    public FontImportDialog()
    {
        InitializeComponent();
    }

    private void OnMaskMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is FontManagerViewModel vm)
        {
            vm.CloseImportCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnPickFilesClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not FontManagerViewModel vm) return;
        var dlg = new OpenFileDialog
        {
            Title = "选择要导入的字体文件",
            Filter = "字体文件 (*.ttf;*.otf;*.ttc)|*.ttf;*.otf;*.ttc|所有文件 (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true && dlg.FileNames.Length > 0)
            vm.AddFiles(dlg.FileNames);
    }

    private void OnFontDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        SetDropHighlight(true);
    }

    private void OnFontDragLeave(object sender, DragEventArgs e) => SetDropHighlight(false);

    private void OnFontDrop(object sender, DragEventArgs e)
    {
        SetDropHighlight(false);
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths
            && DataContext is FontManagerViewModel vm)
        {
            e.Handled = true;
            vm.AddFiles(paths);
        }
    }

    private void SetDropHighlight(bool active)
    {
        if (FontDropZone is null) return;
        FontDropZone.SetResourceReference(
            Border.BorderBrushProperty,
            active ? "Ink.Accent" : "Ink.Border");
        FontDropZone.SetResourceReference(
            Border.BackgroundProperty,
            active ? "Ink.AccentSoft" : "Ink.Field");
    }
}
