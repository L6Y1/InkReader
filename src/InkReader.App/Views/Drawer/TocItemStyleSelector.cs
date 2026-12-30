using System.Windows;
using System.Windows.Controls;
using InkReader.App.ViewModels;

namespace InkReader.App.Views.Drawer;

/// <summary>目录列表容器样式选择器：卷头行高 34，章节行高 38。</summary>
public sealed class TocItemStyleSelector : StyleSelector
{
    public Style? ChapterStyle { get; init; }
    public Style? GroupStyle { get; init; }

    public override Style? SelectStyle(object item, DependencyObject container)
        => item is TocGroupVm ? GroupStyle : ChapterStyle;
}
