using System.Windows;

namespace InkReader.App.Views.Shelf;

/// <summary>单本拖放经过书架标签时的高亮附加属性，供 ShelfStyles.xaml 的模板触发器使用。</summary>
public static class ShelfDropHighlight
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(ShelfDropHighlight), new PropertyMetadata(false));

    public static void SetIsActive(DependencyObject element, bool value)
        => element.SetValue(IsActiveProperty, value);

    public static bool GetIsActive(DependencyObject element)
        => (bool)element.GetValue(IsActiveProperty);
}
