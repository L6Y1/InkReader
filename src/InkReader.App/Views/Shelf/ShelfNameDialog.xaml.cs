using System.Windows.Controls;
using System.Windows.Input;
using InkReader.App.ViewModels;

namespace InkReader.App.Views.Shelf;

/// <summary>新建 / 重命名书架对话框（回车提交、Tab 在输入框与按钮间循环）。</summary>
public partial class ShelfNameDialog : UserControl
{
    public ShelfNameDialog()
    {
        InitializeComponent();
        DialogCard.AddHandler(PreviewKeyDownEvent, new KeyEventHandler(OnDialogKeyDown));
    }

    private void OnNameInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not ShelfViewModel vm) return;
        e.Handled = true;
        vm.SubmitShelfNameCommand.Execute(null);
    }

    private void OnDialogKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab) return;
        e.Handled = true;
        var order = new Control[] { NameInput, CancelButton, ConfirmButton };
        int index = Array.FindIndex(order, c => c.IsKeyboardFocused);
        int next = (index + (Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1) + order.Length) % order.Length;
        order[next].Focus();
    }
}
