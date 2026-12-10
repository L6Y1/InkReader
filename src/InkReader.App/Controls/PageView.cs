using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using InkReader.App.Text;

namespace InkReader.App.Controls;

/// <summary>
/// 自绘翻页控件。两种渲染路径：
/// 1) PageLines 非空：直接绘制分页器产出的视觉行（含缩进与源坐标），支持命中高亮；
/// 2) PageLines 为空：对 PageText 自行折行（兼容旧调用方）。
/// 单页模式——没有滚动视口和虚拟化列表，渲染成本与文本总量无关。
/// </summary>
public sealed class PageView : Control
{
    private Typeface? _typeface;
    private double _lineHeight;
    private double _paragraphGap;
    private double _letterSpacing;

    /// <summary>字距路径的单字符绘制缓存（键 = 字符；字体 / 字号 / 字距 / 前景变化时整体失效）。</summary>
    private readonly Dictionary<char, (FormattedText Glyph, double Width)> _charCache = [];

    static PageView()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(PageView),
            new FrameworkPropertyMetadata(typeof(PageView)));
        // 字体与前景属性变化同样使版式缓存失效
        FontSizeProperty.OverrideMetadata(typeof(PageView),
            new FrameworkPropertyMetadata(19d, FrameworkPropertyMetadataOptions.AffectsRender, OnLayoutInvalidated));
        FontFamilyProperty.OverrideMetadata(typeof(PageView),
            new FrameworkPropertyMetadata(
                new FontFamily("LXGW WenKai, KaiTi, STKaiti, SimSun, serif"),
                FrameworkPropertyMetadataOptions.AffectsRender, OnLayoutInvalidated));
        ForegroundProperty.OverrideMetadata(typeof(PageView),
            new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));
    }

    public PageView()
    {
        Background = Brushes.White;
        Foreground = Brushes.Black;
    }

    // ---- 依赖属性 ----

    public static readonly DependencyProperty PageTextProperty = DependencyProperty.Register(
        nameof(PageText), typeof(string), typeof(PageView),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender, OnLayoutInvalidated));

    public string PageText
    {
        get => (string)GetValue(PageTextProperty);
        set => SetValue(PageTextProperty, value);
    }

    /// <summary>分页器产出的视觉行（优先于 PageText 的渲染路径）。</summary>
    public static readonly DependencyProperty PageLinesProperty = DependencyProperty.Register(
        nameof(PageLines), typeof(IReadOnlyList<VisualLine>), typeof(PageView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<VisualLine>? PageLines
    {
        get => (IReadOnlyList<VisualLine>?)GetValue(PageLinesProperty);
        set => SetValue(PageLinesProperty, value);
    }

    public static readonly DependencyProperty PageStartsMidParagraphProperty = DependencyProperty.Register(
        nameof(PageStartsMidParagraph), typeof(bool), typeof(PageView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>页首是否处于段中续接状态（与分页器 PageSlice.StartsMidParagraph 对应）。</summary>
    public bool PageStartsMidParagraph
    {
        get => (bool)GetValue(PageStartsMidParagraphProperty);
        set => SetValue(PageStartsMidParagraphProperty, value);
    }

    public static readonly DependencyProperty LineSpacingProperty = DependencyProperty.Register(
        nameof(LineSpacing), typeof(double), typeof(PageView),
        new FrameworkPropertyMetadata(1.7d, FrameworkPropertyMetadataOptions.AffectsRender, OnLayoutInvalidated));

    public double LineSpacing
    {
        get => (double)GetValue(LineSpacingProperty);
        set => SetValue(LineSpacingProperty, value);
    }

    public static readonly DependencyProperty ParagraphIndentCharsProperty = DependencyProperty.Register(
        nameof(ParagraphIndentChars), typeof(int), typeof(PageView),
        new FrameworkPropertyMetadata(2, FrameworkPropertyMetadataOptions.AffectsRender));

    public int ParagraphIndentChars
    {
        get => (int)GetValue(ParagraphIndentCharsProperty);
        set => SetValue(ParagraphIndentCharsProperty, value);
    }

    /// <summary>段间距（em）：段末行之后追加的空白，与分页器使用同一数值。</summary>
    public static readonly DependencyProperty ParagraphGapEmsProperty = DependencyProperty.Register(
        nameof(ParagraphGapEms), typeof(double), typeof(PageView),
        new FrameworkPropertyMetadata(0.55d, FrameworkPropertyMetadataOptions.AffectsRender, OnLayoutInvalidated));

    public double ParagraphGapEms
    {
        get => (double)GetValue(ParagraphGapEmsProperty);
        set => SetValue(ParagraphGapEmsProperty, value);
    }

    /// <summary>
    /// 字间距（em，规范 v2.2 排版·字间距）：分页折行与渲染同口径
    /// （每字符之后追加 em × 字号），大于 0 时走逐字符绘制路径。
    /// </summary>
    public static readonly DependencyProperty LetterSpacingEmsProperty = DependencyProperty.Register(
        nameof(LetterSpacingEms), typeof(double), typeof(PageView),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender, OnLayoutInvalidated));

    public double LetterSpacingEms
    {
        get => (double)GetValue(LetterSpacingEmsProperty);
        set => SetValue(LetterSpacingEmsProperty, value);
    }

    public static readonly DependencyProperty PagePaddingProperty = DependencyProperty.Register(
        nameof(PagePadding), typeof(Thickness), typeof(PageView),
        new FrameworkPropertyMetadata(new Thickness(48, 48, 48, 48), FrameworkPropertyMetadataOptions.AffectsRender));

    public Thickness PagePadding
    {
        get => (Thickness)GetValue(PagePaddingProperty);
        set => SetValue(PagePaddingProperty, value);
    }

    /// <summary>版心最大宽度（em 数，规范 §3.6：默认 72em，仅防超宽屏行长失控；常规窗口下由左右边距决定）。</summary>
    public static readonly DependencyProperty MaxContentEmsProperty = DependencyProperty.Register(
        nameof(MaxContentEms), typeof(double), typeof(PageView),
        new FrameworkPropertyMetadata(72d, FrameworkPropertyMetadataOptions.AffectsRender));

    public double MaxContentEms
    {
        get => (double)GetValue(MaxContentEmsProperty);
        set => SetValue(MaxContentEmsProperty, value);
    }

    /// <summary>章标题（仅每章首页由调用方设置；空则不绘制）。</summary>
    public static readonly DependencyProperty HeaderTextProperty = DependencyProperty.Register(
        nameof(HeaderText), typeof(string), typeof(PageView),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public string HeaderText
    {
        get => (string)GetValue(HeaderTextProperty);
        set => SetValue(HeaderTextProperty, value);
    }

    /// <summary>章标题字体（标题/封面用思源宋体系）。</summary>
    public static readonly DependencyProperty DisplayFontFamilyProperty = DependencyProperty.Register(
        nameof(DisplayFontFamily), typeof(FontFamily), typeof(PageView),
        new FrameworkPropertyMetadata(new FontFamily("Source Han Serif SC, SimSun, STSong"),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public FontFamily DisplayFontFamily
    {
        get => (FontFamily)GetValue(DisplayFontFamilyProperty);
        set => SetValue(DisplayFontFamilyProperty, value);
    }

    /// <summary>版心实际宽度 = min(阅读区宽 − 左右边距, 字号 × MaxContentEms)，分页器必须用同一值保持断点一致。</summary>
    public double ContentWidth
    {
        get
        {
            double avail = Math.Max(1, ActualWidth - PagePadding.Left - PagePadding.Right);
            return Math.Min(avail, FontSize * MaxContentEms);
        }
    }

    /// <summary>版心左边界：在 PagePadding.Left/Right 圈出的内区中居中（左右边距不对称时同样成立）。</summary>
    private double ContentLeft
        => PagePadding.Left + (ActualWidth - PagePadding.Left - PagePadding.Right - ContentWidth) / 2;

    /// <summary>页内高亮起始下标（-1 关闭高亮）。</summary>
    public static readonly DependencyProperty HighlightStartProperty = DependencyProperty.Register(
        nameof(HighlightStart), typeof(int), typeof(PageView),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

    public int HighlightStart
    {
        get => (int)GetValue(HighlightStartProperty);
        set => SetValue(HighlightStartProperty, value);
    }

    public static readonly DependencyProperty HighlightLengthProperty = DependencyProperty.Register(
        nameof(HighlightLength), typeof(int), typeof(PageView),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public int HighlightLength
    {
        get => (int)GetValue(HighlightLengthProperty);
        set => SetValue(HighlightLengthProperty, value);
    }

    public static readonly DependencyProperty HighlightBrushProperty = DependencyProperty.Register(
        nameof(HighlightBrush), typeof(Brush), typeof(PageView),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xC9, 0x3C)),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush HighlightBrush
    {
        get => (Brush)GetValue(HighlightBrushProperty);
        set => SetValue(HighlightBrushProperty, value);
    }

    private static void OnLayoutInvalidated(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (PageView)d;
        view._typeface = null;
        view._charCache.Clear();
        view.InvalidateVisual();
    }

    /// <summary>
    /// 字重与前景不是本类的重载属性（走 Control 基类元数据），字体缓存失效要在这里补挂：
    /// 字重换了 Typeface 就换了；前景换了单字符缓存的 FormattedText 颜色就错了。
    /// </summary>
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (ReferenceEquals(e.Property, FontWeightProperty) ||
            ReferenceEquals(e.Property, ForegroundProperty))
        {
            _typeface = null;
            _charCache.Clear();
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var bg = Background ?? Brushes.White;
        dc.DrawRectangle(bg, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (ActualWidth <= 0 || ActualHeight <= 0) return;

        double padT = PagePadding.Top;
        double maxW = ContentWidth;
        double maxH = ActualHeight - padT - PagePadding.Bottom;
        if (maxW <= 0 || maxH <= 0) return;

        EnsureLayout();
        if (_typeface == null) return;

        // 章标题（思源宋 · 1.25 倍字号 · 下方 1.6em 留白）
        if (!string.IsNullOrEmpty(HeaderText))
        {
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double headerSize = FontSize * 1.25;
            var displayTypeface = new Typeface(DisplayFontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            double titleH = TextLayoutEngine.SampleLineHeight(displayTypeface, headerSize, dpi);
            var hft = TextLayoutEngine.Create(HeaderText, displayTypeface, headerSize, dpi, Foreground ?? Brushes.Black);
            dc.DrawText(hft, new Point(ContentLeft, padT));
            padT += titleH + FontSize * 1.6;
            maxH -= titleH + FontSize * 1.6;
        }

        if (PageLines is { Count: > 0 } lines)
            RenderFromLines(dc, lines, ContentLeft, padT, maxH);
        else
            RenderFromText(dc, ContentLeft, padT, maxW, maxH);
    }

    private void RenderFromLines(DrawingContext dc, IReadOnlyList<VisualLine> lines,
        double padL, double padT, double maxH)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var brush = Foreground ?? Brushes.Black;
        double y = padT;

        foreach (var line in lines)
        {
            if (y + _lineHeight > padT + maxH) break;
            double x = padL + line.Indent;
            DrawHighlight(dc, line, x, y, dpi);
            DrawLine(dc, line.Text, x, y, dpi, brush);
            y += _lineHeight;
            if (line.ParagraphEnd) y += _paragraphGap;
        }
    }

    /// <summary>按源坐标计算命中区间在本行内的部分并画底色。</summary>
    private void DrawHighlight(DrawingContext dc, VisualLine line, double x, double y, double dpi)
    {
        int hs = HighlightStart;
        if (hs < 0 || HighlightLength <= 0) return;

        int lineStart = line.SourceStart;
        int lineEnd = lineStart + line.Text.Length;
        int ovStart = Math.Max(hs, lineStart);
        int ovEnd = Math.Min(hs + HighlightLength, lineEnd);
        if (ovStart >= ovEnd) return;

        int prefix = ovStart - lineStart;
        int ovLen = ovEnd - ovStart;
        // 字距路径：前缀推进 = 自然宽 + 前缀字符数 × 字距（与 DrawLine 的推进一致）；
        // 命中宽度不含末字符的追加字距（视觉上底色贴住最后一个字形即可）
        double offsetX = prefix > 0
            ? TextLayoutEngine.Measure(line.Text.Substring(0, prefix), _typeface!, FontSize, dpi, _letterSpacing)
            : 0;
        double width = TextLayoutEngine.Measure(
            line.Text.Substring(prefix, ovLen), _typeface!, FontSize, dpi)
                      + Math.Max(0, ovLen - 1) * _letterSpacing;

        dc.DrawRoundedRectangle(HighlightBrush, null,
            new Rect(x + offsetX, y + 1.5, width, _lineHeight - 3), 3, 3);
    }

    private void RenderFromText(DrawingContext dc, double padL, double padT, double maxW, double maxH)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double indentW = ParagraphIndentChars * FontSize;
        var brush = Foreground ?? Brushes.Black;
        string text = PageText ?? string.Empty;

        double y = padT;
        int offset = 0;
        int paragraphIndex = 0;
        bool overflow = false;

        while (offset < text.Length && !overflow)
        {
            int nl = text.IndexOf('\n', offset);
            bool hasNewline = nl >= 0;
            string paragraph = hasNewline ? text[offset..nl] : text[offset..];
            if (paragraph.Length > 0 && paragraph[^1] == '\r') paragraph = paragraph[..^1];

            if (paragraph.Trim().Length == 0)
            {
                offset += paragraph.Length + (hasNewline ? 1 : 0);
                continue;
            }

            // 与分页器一致的缩进规则：跨页续接的首段不缩进
            double indent = paragraphIndex == 0 && PageStartsMidParagraph ? 0 : indentW;
            var lines = TextLayoutEngine.WrapParagraphMapped(paragraph, _typeface!,
                FontSize, dpi, maxW, indent, _letterSpacing);

            for (int li = 0; li < lines.Count; li++)
            {
                var line = lines[li];
                if (y + _lineHeight > padT + maxH) { overflow = true; break; }
                double x = padL + line.Indent;
                var mapped = new VisualLine(line.Text, offset + line.SourceStart, line.Indent);
                DrawHighlight(dc, mapped, x, y, dpi);
                DrawLine(dc, line.Text, x, y, dpi, brush);
                y += _lineHeight;
                if (li == lines.Count - 1 && hasNewline) y += _paragraphGap;
            }

            offset += paragraph.Length + (hasNewline ? 1 : 0);
            paragraphIndex++;
        }
    }

    /// <summary>诊断用：当前行高与段间距。</summary>
    internal (double LineHeight, double ParagraphGap)? DebugMetrics
        => _typeface == null ? null : (_lineHeight, _paragraphGap);

    private void EnsureLayout()
    {
        if (_typeface != null) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _typeface = new Typeface(FontFamily, FontStyles.Normal, FontWeight, FontStretches.Normal);
        // CSS line-height 语义：行高 = 字号 × 倍数
        _lineHeight = FontSize * LineSpacing;
        _paragraphGap = FontSize * ParagraphGapEms;
        _letterSpacing = FontSize * LetterSpacingEms;
    }

    /// <summary>绘制一行正文：字距为 0 走整行 FormattedText；大于 0 逐字符推进（与折行度量同口径）。</summary>
    private void DrawLine(DrawingContext dc, string text, double x, double y, double dpi, Brush brush)
    {
        if (_letterSpacing <= 0)
        {
            var ft = TextLayoutEngine.Create(text, _typeface!, FontSize, dpi, brush);
            dc.DrawText(ft, new Point(x, y + Math.Max(0, (_lineHeight - ft.Height) / 2)));
            return;
        }

        foreach (char c in text)
        {
            if (!_charCache.TryGetValue(c, out var entry))
            {
                var glyph = TextLayoutEngine.Create(c.ToString(), _typeface!, FontSize, dpi, brush);
                entry = (glyph, glyph.WidthIncludingTrailingWhitespace);
                _charCache[c] = entry;
            }
            dc.DrawText(entry.Glyph, new Point(x, y + Math.Max(0, (_lineHeight - entry.Glyph.Height) / 2)));
            x += entry.Width + _letterSpacing;
        }
    }
}
