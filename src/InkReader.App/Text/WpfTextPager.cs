using System.Windows;
using System.Windows.Media;
using InkReader.Core.Paging;

namespace InkReader.App.Text;

/// <summary>
/// 基于 FormattedText 实际度量的分页器（设计文档中 TextPager 的 WPF 实现）。
/// 逐段折行后按行高累计，超出页高即在当前行之前切页；段首支持缩进。
/// 排版参数变化时由调用方重建本实例并清空页缓存。
///
/// 一致性保证：PageView 对本页字符串复用同一套折行参数（宽度、缩进、
/// StartsMidParagraph 标志），因此「页边界 = 实际渲染行边界」严格一致。
/// </summary>
public sealed class WpfTextPager : ITextPager
{
    private readonly Typeface _typeface;
    private readonly double _fontSize;
    private readonly double _pixelsPerDip;
    private readonly double _maxWidth;
    private readonly double _contentHeight;
    private readonly double _lineHeight;

    public double FontSize => _fontSize;
    public double LineSpacing { get; }
    public double LineHeight => _lineHeight;

    /// <summary>段首缩进字符数（按全角宽度近似）。</summary>
    public int ParagraphIndentChars { get; }

    public WpfTextPager(FontFamily fontFamily, double fontSize, double lineSpacing,
        double maxTextWidth, double contentHeight, double pixelsPerDip,
        int paragraphIndentChars = 2)
    {
        _typeface = new Typeface(fontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _fontSize = fontSize;
        LineSpacing = lineSpacing;
        _pixelsPerDip = pixelsPerDip;
        _maxWidth = maxTextWidth;
        _contentHeight = contentHeight;
        ParagraphIndentChars = paragraphIndentChars;
        _lineHeight = TextLayoutEngine.SampleLineHeight(_typeface, fontSize, pixelsPerDip) * lineSpacing;
    }

    public double IndentWidth => ParagraphIndentChars * _fontSize;

    public IReadOnlyList<PageSlice> Paginate(string chapterText, int chapterIndex)
    {
        if (chapterText.Length == 0)
            return new PageSlice[] { new(chapterIndex, 0, 0, string.Empty) };
        if (_contentHeight <= 0 || _maxWidth <= 0)
            return new PageSlice[] { new(chapterIndex, 0, 0, chapterText) };

        var pages = new List<PageSlice>();
        var pageLines = new List<VisualLine>(); // 当前页的视觉行（源坐标为页内下标）
        int pageStart = 0;
        int pageIndex = 0;
        double used = 0;
        bool curStartsMidPara = false; // 当前页首是否段中续接

        int offset = 0;
        while (offset < chapterText.Length)
        {
            int nl = chapterText.IndexOf('\n', offset);
            bool hasNewline = nl >= 0;
            string paragraph = hasNewline ? chapterText[offset..nl] : chapterText[offset..];
            if (paragraph.Length > 0 && paragraph[^1] == '\r') paragraph = paragraph[..^1];
            int paragraphStart = offset;

            var lines = TextLayoutEngine.WrapParagraphMapped(paragraph, _typeface,
                _fontSize, _pixelsPerDip, _maxWidth, IndentWidth);

            int lineOffset = offset;
            foreach (var line in lines)
            {
                if (used > 0 && used + _lineHeight > _contentHeight)
                {
                    // 页满：在当前行之前切页
                    pages.Add(new PageSlice(chapterIndex, pageIndex++, pageStart,
                        chapterText[pageStart..lineOffset], curStartsMidPara, pageLines));
                    pageLines = new List<VisualLine>();
                    pageStart = lineOffset;
                    used = 0;
                    curStartsMidPara = lineOffset != paragraphStart;
                }
                used += _lineHeight;
                // 源坐标转为页内下标
                pageLines.Add(new VisualLine(line.Text, lineOffset - pageStart, line.Indent));
                lineOffset += line.Text.Length;
            }
            if (hasNewline) lineOffset++; // 换行符计入字符偏移
            offset = lineOffset;
        }

        if (pageStart < chapterText.Length)
            pages.Add(new PageSlice(chapterIndex, pageIndex, pageStart,
                chapterText[pageStart..], curStartsMidPara, pageLines));
        if (pages.Count == 0)
            pages.Add(new PageSlice(chapterIndex, 0, 0, string.Empty));
        return pages;
    }

    /// <summary>从 PageSlice.Layout 取出视觉行列表（非本分页器产物时返回 null）。</summary>
    public static IReadOnlyList<VisualLine>? GetLayout(PageSlice slice)
        => slice.Layout as IReadOnlyList<VisualLine>;
}
