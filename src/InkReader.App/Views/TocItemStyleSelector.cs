using System.Windows;
using System.Windows.Controls;
using InkReader.App.ViewModels;

namespace InkReader.App.Views;

/// <summary>目录列表的容器样式选择：卷头行（34 高、无选中态）与章节行（38 高、TocRow）。</summary>
public sealed class TocItemStyleSelector : StyleSelector
{
    public Style? ChapterStyle { get; set; }
    public Style? GroupStyle { get; set; }

    public override Style SelectStyle(object item, DependencyObject container)
        => item switch
        {
            TocGroupVm => GroupStyle!,
            _ => ChapterStyle!,
        };
}
