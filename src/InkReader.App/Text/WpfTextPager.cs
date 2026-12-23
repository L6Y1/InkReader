using System.Windows;
using System.Windows.Media;
using InkReader.Core.Replacement;
using InkReader.Core.Paging;
using InkReader.Core.Settings;

namespace InkReader.App.Text;

/// <summary>
/// 基于 FormattedText 实际度量的分页器（设计文档中 TextPager 的 WPF 实现）。
/// 逐段折行后按行高累计，超出页高即在当前行之前切页；段首支持缩进。
/// 排版参数变化时由调用方重建本实例并清空页缓存。
///
/// 净化：输入是 <see cref="CleanedChapter"/>（净化后文本 + 原文映射 + 作者话列表）。
/// <see cref="PageSlice.StartCharOffset"/> 是页首字符的原文下标，<see cref="PageSlice.Text"/>
/// 是净化文本的切片；作者话在排版流中替换为折叠条（或展开的标题条 + 小字号正文）。
///
/// 一致性保证：PageView 对本页字符串复用同一套折行参数（宽度、缩进、
/// StartsMidParagraph 标志与行种类度量），因此「页边界 = 实际渲染行边界」严格一致。
/// </summary>
public sealed class WpfTextPager : ITextPager
{
    /// <summary>折叠条 / 标题条文字相对正文字号的缩放。</summary>
    public const double NoteBarFontScale = 0.76;

    /// <summary>展开后的作者话正文相对正文字号的缩放。</summary>
    public const double NoteBodyFontScale = 0.86;

    /// <summary>折叠条左右内边距。</summary>
    public const double NoteBarPadX = 10;

    /// <summary>折叠条上下内边距（总高 = 0.76 × 行高 + 2 × 4）。</summary>
    public const double NoteBarPadY = 4;

    /// <summary>折叠条 / 标题条的块高度（与 PageView 同口径）。</summary>
    public static double NoteBarHeightFor(double lineHeight) => lineHeight * NoteBarFontScale + NoteBarPadY * 2;

    /// <summary>展开的作者话正文行高（与 PageView 同口径）。</summary>
    public static double NoteBodyLineHeightFor(double lineHeight) => lineHeight * NoteBodyFontScale;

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

    /// <summary>ITextPager 实现（不跳过章标题重复行，不净化）。</summary>
    public IReadOnlyList<PageSlice> Paginate(string chapterText, int chapterIndex)
        => Paginate(CleanedChapter.Identity(chapterText), chapterIndex, null, null);

    /// <summary>分页（纯文本、无净化、无折叠作者话）；<paramref name="skipLeadingTitle"/> 命中正文首行时跳过该行。</summary>
    public IReadOnlyList<PageSlice> Paginate(string chapterText, int chapterIndex, string? skipLeadingTitle)
        => Paginate(CleanedChapter.Identity(chapterText), chapterIndex, skipLeadingTitle, null);

    /// <summary>
    /// 按净化结果分页。<paramref name="skipLeadingTitle"/> 是清洗后的章标题（正文首行与它相同则跳过）；
    /// <paramref name="expandedNotes"/> 为已展开的作者话序号集合，未列出的作者话排为折叠条。
    /// </summary>
    public IReadOnlyList<PageSlice> Paginate(CleanedChapter chapter, int chapterIndex, string? skipLeadingTitle,
        IReadOnlySet<int>? expandedNotes = null)
    {
        string text = chapter.Text;
        if (text.Length == 0)
            return new PageSlice[] { new(chapterIndex, 0, chapter.Map.ToRaw(0), string.Empty) };
        if (_contentHeight <= 0 || _maxWidth <= 0)
            return new PageSlice[] { new(chapterIndex, 0, chapter.Map.ToRaw(0), text) };

        var pages = new List<PageSlice>();
        var pageLines = new List<VisualLine>(); // 当前页的视觉行（源坐标为页内下标）
        int pageStartClean = 0;
        int pageIndex = 0;
        double used = 0;
        bool curStartsMidPara = false; // 当前页首是否段中续接

        var noteStarts = new Dictionary<int, AuthorNote>();
        foreach (var note in chapter.Notes)
        {
            if (note.Paragraphs.Count > 0) noteStarts[note.Paragraphs[0].Start] = note;
        }

        double PageHeight() => Math.Max(_lineHeight, pageIndex == 0 ? _contentHeight - _firstPageReserve : _contentHeight);

        // nextStartsMid 描述的是「切页后新的一页」是否从段中续接；当前页的标记用 curStartsMidPara
        void AddPage(int endClean, bool nextStartsMid)
        {
            int rawStart = chapter.Map.ToRaw(pageStartClean);
            pages.Add(new PageSlice(chapterIndex, pageIndex++, rawStart,
                text[pageStartClean..endClean], curStartsMidPara, pageLines));
            pageLines = new List<VisualLine>();
            pageStartClean = endClean;
            curStartsMidPara = nextStartsMid;
        }

        void EnsureRoom(double lineHeight, int breakClean, bool startsMid)
        {
            if (used > 0 && used + lineHeight > PageHeight())
            {
                AddPage(breakClean, startsMid);
                used = 0;
            }
        }

        void EmitNote(AuthorNote note, bool expanded)
        {
            string label = expanded
                ? $"▾ 作者话 · {note.CharCount} 字 · 点按收起"
                : $"▸ 作者话 · {note.CharCount} 字 · 点按展开";
            double barHeight = NoteBarHeightFor(_lineHeight);
            EnsureRoom(barHeight, note.Start, false);
            used += barHeight;
            pageLines.Add(new VisualLine(label, -1, 0, ParagraphEnd: !expanded,
                Kind: expanded ? VisualLineKind.NoteHeader : VisualLineKind.NoteBar, Note: note.Index));
            if (!expanded)
            {
                used += _paragraphGap;
                return;
            }

            double noteFont = _fontSize * NoteBodyFontScale;
            double noteLetter = _letterSpacing * NoteBodyFontScale;
            double noteLineHeight = NoteBodyLineHeightFor(_lineHeight);
            foreach (var range in note.Paragraphs)
            {
                int ps = range.Start, pe = range.End;
                if (pe > ps && text[pe - 1] == '\r') pe--;
                if (ps >= pe) continue;
                string para = text[ps..pe];
                if (para.Trim().Length == 0) continue;

                int leading = IndentMode == ParagraphIndentMode.UniformTwoChars
                    ? TextLayoutEngine.CountLeadingIndentWhitespace(para)
                    : 0;
                string body = leading > 0 ? para[leading..] : para;
                double indent = IndentMode == ParagraphIndentMode.UniformTwoChars
                    ? UniformIndentWidth * NoteBodyFontScale
                    : 0;
                var lines = TextLayoutEngine.WrapParagraphMapped(body, _typeface,
                    noteFont, _pixelsPerDip, _maxWidth, indent, noteLetter);

                int bodyStart = ps + leading;
                int consumed = 0;
                for (int li = 0; li < lines.Count; li++)
                {
                    var line = lines[li];
                    int lineStartClean = bodyStart + consumed;
                    bool paragraphEnd = li == lines.Count - 1;
                    EnsureRoom(noteLineHeight, li == 0 ? ps : lineStartClean, li != 0);
                    used += noteLineHeight;
                    pageLines.Add(new VisualLine(line.Text, lineStartClean - pageStartClean, line.Indent,
                        paragraphEnd, VisualLineKind.NoteBody, note.Index));
                    consumed += line.Text.Length;
                    if (paragraphEnd) used += _paragraphGap;
                }
            }
        }

        int offset = 0;
        bool firstContent = true;
        while (offset < text.Length)
        {
            int nl = text.IndexOf('\n', offset);
            bool hasNewline = nl >= 0;
            int contentEnd = hasNewline ? nl : text.Length;
            if (contentEnd > offset && text[contentEnd - 1] == '\r') contentEnd--;
            int nextOffset = hasNewline ? nl + 1 : text.Length;
            int paragraphStart = offset;
            string paragraph = text[paragraphStart..contentEnd];

            // 正文首行重复章标题时不再重复渲染（标题已由页首标题承担）
            if (firstContent && skipLeadingTitle is { Length: > 0 } &&
                paragraph.Trim() == skipLeadingTitle.Trim())
            {
                firstContent = false;
                offset = nextOffset;
                continue;
            }

            // 空行不占版面：段间距统一由 paragraphGap 表达，避免「空行 + 段间距」双层留白
            if (paragraph.Trim().Length == 0)
            {
                offset = nextOffset;
                continue;
            }
            firstContent = false;

            // 作者话块：折叠条一行，或展开为标题条 + 小字号正文
            if (noteStarts.TryGetValue(paragraphStart, out var note))
            {
                EmitNote(note, expandedNotes?.Contains(note.Index) == true);
                offset = note.End < text.Length && text[note.End] == '\n' ? note.End + 1 : note.End;
                continue;
            }

            // 统一 2 字缩进：去掉原文段首空白，只按 2 字几何缩进渲染；
            // 保持原文缩进：不加几何缩进，原样保留段首空白。两种方式下 PageSlice.Text 都是净化文本切片，
            // 只有视觉行跳过段首空白，SourceStart 仍指回页内文本下标（不影响朗读、书签与高亮定位）。
            int leading = IndentMode == ParagraphIndentMode.UniformTwoChars
                ? TextLayoutEngine.CountLeadingIndentWhitespace(paragraph)
                : 0;
            string body = leading > 0 ? paragraph[leading..] : paragraph;
            double firstLineIndent = IndentMode == ParagraphIndentMode.UniformTwoChars ? UniformIndentWidth : 0;
            var lines = TextLayoutEngine.WrapParagraphMapped(body, _typeface,
                _fontSize, _pixelsPerDip, _maxWidth, firstLineIndent, _letterSpacing);

            int bodyStart = paragraphStart + leading;
            int consumed = 0;
            for (int li = 0; li < lines.Count; li++)
            {
                var line = lines[li];
                int lineStartClean = bodyStart + consumed;
                double lineHeight = _lineHeight;
                if (used > 0 && used + lineHeight > PageHeight())
                {
                    // 页满：在当前行之前切页。段首行切页时页边界回到段落起点（包含原文段首空白），
                    // 保证 PageSlice.Text 连续且不丢字符；视觉行的 SourceStart 再相对页首跳过空白。
                    int breakClean = li == 0 ? paragraphStart : lineStartClean;
                    AddPage(breakClean, breakClean != paragraphStart);
                    used = 0;
                }
                used += lineHeight;
                bool paragraphEnd = li == lines.Count - 1 && hasNewline;
                // 源坐标转为页内下标（已跳过被隐藏的段首空白）
                pageLines.Add(new VisualLine(line.Text, lineStartClean - pageStartClean, line.Indent, paragraphEnd));
                consumed += line.Text.Length;
                // 段间距：与 PageView 的绘制规则保持一致，页边界因此也一致
                if (paragraphEnd) used += _paragraphGap;
            }
            offset = bodyStart + consumed;
            if (hasNewline) offset++; // 换行符计入字符偏移
        }

        if (pageStartClean < text.Length || pageLines.Count > 0)
        {
            int rawStart = chapter.Map.ToRaw(pageStartClean);
            pages.Add(new PageSlice(chapterIndex, pageIndex, rawStart,
                text[pageStartClean..], curStartsMidPara, pageLines));
        }
        if (pages.Count == 0)
            pages.Add(new PageSlice(chapterIndex, 0, chapter.Map.ToRaw(0), string.Empty));
        return pages;
    }

    /// <summary>从 PageSlice.Layout 取出视觉行列表（非本分页器产物时返回 null）。</summary>
    public static IReadOnlyList<VisualLine>? GetLayout(PageSlice slice)
        => slice.Layout as IReadOnlyList<VisualLine>;
}
