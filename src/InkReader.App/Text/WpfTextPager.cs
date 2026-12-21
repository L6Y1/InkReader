using System.Windows;
using System.Windows.Media;
using InkReader.Core.Paging;
using InkReader.Core.Settings;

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
    private readonly double _paragraphGap;
    private readonly double _letterSpacing;

    /// <summary>首页为章标题预留的高度（标题 + 1.6em 留白），由渲染端同口径计算。</summary>
    private readonly double _firstPageReserve;

    public double FontSize => _fontSize;
    public double LineSpacing { get; }
    public double LineHeight => _lineHeight;

    /// <summary>段首缩进方式（统一 2 字 / 保持原文）。</summary>
    public ParagraphIndentMode IndentMode { get; }

    /// <summary>段首缩进字符数：统一模式为 2，保持原文为 0。</summary>
    public int ParagraphIndentChars => IndentMode == ParagraphIndentMode.UniformTwoChars ? ParagraphIndent.UniformChars : 0;

    public WpfTextPager(FontFamily fontFamily, double fontSize, double lineSpacing,
        double maxTextWidth, double contentHeight, double pixelsPerDip,
        ParagraphIndentMode indentMode = ParagraphIndentMode.UniformTwoChars,
        double paragraphGap = 0, double firstPageReserve = 0,
        double letterSpacing = 0, FontWeight? fontWeight = null)
    {
        _typeface = new Typeface(fontFamily, FontStyles.Normal, fontWeight ?? FontWeights.Normal, FontStretches.Normal);
        _fontSize = fontSize;
        LineSpacing = lineSpacing;
        _pixelsPerDip = pixelsPerDip;
        _maxWidth = maxTextWidth;
        _contentHeight = contentHeight;
        IndentMode = indentMode;
        _paragraphGap = Math.Max(0, paragraphGap);
        _firstPageReserve = Math.Max(0, firstPageReserve);
        _letterSpacing = Math.Max(0, letterSpacing);
        // 与 CSS line-height 对齐：行高 = 字号 × 倍数（非字体自然行高再乘倍数）
        _lineHeight = fontSize * lineSpacing;
    }

    public double IndentWidth => ParagraphIndentChars * _fontSize;

    /// <summary>统一 2 字缩进的几何宽度（字号 × 2）。</summary>
    private double UniformIndentWidth => ParagraphIndent.UniformChars * _fontSize;

    /// <summary>ITextPager 实现（不跳过章标题重复行）。</summary>
    public IReadOnlyList<PageSlice> Paginate(string chapterText, int chapterIndex)
        => Paginate(chapterText, chapterIndex, null);

    /// <summary>分页；<paramref name="skipLeadingTitle"/> 命中正文首行时跳过该行（避免标题重复）。</summary>
    public IReadOnlyList<PageSlice> Paginate(string chapterText, int chapterIndex, string? skipLeadingTitle)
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
        bool firstContent = true;
        while (offset < chapterText.Length)
        {
            int nl = chapterText.IndexOf('\n', offset);
            bool hasNewline = nl >= 0;
            string paragraph = hasNewline ? chapterText[offset..nl] : chapterText[offset..];
            if (paragraph.Length > 0 && paragraph[^1] == '\r') paragraph = paragraph[..^1];
            int paragraphStart = offset;

            // 正文首行重复章标题时不再重复渲染（标题已由页首标题承担）
            if (firstContent && skipLeadingTitle is { Length: > 0 } &&
                paragraph.Trim() == skipLeadingTitle.Trim())
            {
                firstContent = false;
                offset += paragraph.Length + (hasNewline ? 1 : 0);
                continue;
            }

            firstContent = false;

            // 空行不占版面：段间距统一由 paragraphGap 表达，避免「空行 + 段间距」双层留白
            if (paragraph.Trim().Length == 0)
            {
                offset += paragraph.Length + (hasNewline ? 1 : 0);
                continue;
            }

            // 统一 2 字缩进：去掉原文段首空白，只按 2 字几何缩进渲染；
            // 保持原文缩进：不加几何缩进，原样保留段首空白。两种方式下 PageSlice.Text 都是原文切片，
            // 只有视觉行跳过段首空白，SourceStart 仍指回原文下标（不影响朗读、书签与高亮定位）。
            int leading = IndentMode == ParagraphIndentMode.UniformTwoChars
                ? TextLayoutEngine.CountLeadingIndentWhitespace(paragraph)
                : 0;
            string body = leading > 0 ? paragraph[leading..] : paragraph;
            double firstLineIndent = IndentMode == ParagraphIndentMode.UniformTwoChars ? UniformIndentWidth : 0;
            var lines = TextLayoutEngine.WrapParagraphMapped(body, _typeface,
                _fontSize, _pixelsPerDip, _maxWidth, firstLineIndent, _letterSpacing);

            int bodyStart = offset + leading;
            int consumed = 0;
            for (int li = 0; li < lines.Count; li++)
            {
                var line = lines[li];
                int rawLineStart = bodyStart + consumed;
                // 首页顶部有章标题，可用高度相应减少（与 PageView 的绘制口径一致）
                double pageHeight = Math.Max(_lineHeight,
                    pageIndex == 0 ? _contentHeight - _firstPageReserve : _contentHeight);
                if (used > 0 && used + _lineHeight > pageHeight)
                {
                    // 页满：在当前行之前切页。段首行切页时页边界回到段落起点（包含原文段首空白），
                    // 保证 PageSlice.Text 连续且不丢字符；视觉行的 SourceStart 再相对页首跳过空白。
                    int breakRaw = li == 0 ? offset : rawLineStart;
                    pages.Add(new PageSlice(chapterIndex, pageIndex++, pageStart,
                        chapterText[pageStart..breakRaw], curStartsMidPara, pageLines));
                    pageLines = new List<VisualLine>();
                    pageStart = breakRaw;
                    used = 0;
                    curStartsMidPara = breakRaw != paragraphStart;
                }
                used += _lineHeight;
                bool paragraphEnd = li == lines.Count - 1 && hasNewline;
                // 源坐标转为页内下标（已跳过被隐藏的段首空白）
                pageLines.Add(new VisualLine(line.Text, rawLineStart - pageStart, line.Indent, paragraphEnd));
                consumed += line.Text.Length;
                // 段间距：与 PageView 的绘制规则保持一致，页边界因此也一致
                if (paragraphEnd) used += _paragraphGap;
            }
            offset = bodyStart + consumed;
            if (hasNewline) offset++; // 换行符计入字符偏移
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
