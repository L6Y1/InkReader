using System.Windows;
using System.Windows.Media;
using InkReader.App.Services;
using InkReader.App.ViewModels;
using InkReader.Core.Replacement;
using InkReader.Core.Paging;

namespace InkReader.App.Text;

/// <summary>把分页参数转成基于文字实际度量的分页器。</summary>
public sealed class WpfChapterPager : IChapterPager
{
    private readonly WpfTextPager _inner;

    private WpfChapterPager(PagerSpec spec)
    {
        _inner = new WpfTextPager(
            BodyFontResolver.CreateFontFamily(spec.FontStack),
            spec.FontSize,
            spec.LineSpacing,
            spec.Width,
            spec.Height,
            spec.Dpi,
            spec.IndentMode,
            spec.ParagraphGapPx,
            spec.FirstPageReserve,
            spec.LetterSpacingPx,
            FontWeight.FromOpenTypeWeight(spec.Weight));
    }

    public static IChapterPager Create(PagerSpec spec) => new WpfChapterPager(spec);

    /// <summary>每行的像素高度，探针用它核对分页器的度量。</summary>
    public double LineHeight => _inner.LineHeight;

    public IReadOnlyList<PageSlice> Paginate(CleanedChapter chapter, int chapterIndex, string? skipLeadingTitle,
        IReadOnlySet<int>? expandedNotes = null)
        => _inner.Paginate(chapter, chapterIndex, skipLeadingTitle, expandedNotes);

    /// <summary>把一页的切片转换成视觉行，供版心控件绘制。</summary>
    public static IReadOnlyList<VisualLine>? Layout(PageSlice slice) => WpfTextPager.GetLayout(slice);
}
