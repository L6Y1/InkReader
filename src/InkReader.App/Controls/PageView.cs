using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using InkReader.App.Text;
using InkReader.Core.Settings;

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

    /// <summary>字距路径的单字符绘制缓存（键 = 字符 + 字号；字体 / 字距 / 前景变化时整体失效）。</summary>
    private readonly Dictionary<(char C, double Size), (FormattedText Glyph, double Width)> _charCache = [];

    /// <summary>折叠条 / 标题条的最小点击热区高度（与点击区触控目标同量级）。</summary>
    internal const double MinNoteHitHeight = 32;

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

    public static readonly DependencyProperty ParagraphIndentModeProperty = DependencyProperty.Register(
        nameof(ParagraphIndentMode), typeof(ParagraphIndentMode), typeof(PageView),
        new FrameworkPropertyMetadata(ParagraphIndentMode.UniformTwoChars, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>段首缩进方式：统一 2 字（默认）或保持原文缩进。</summary>
    public ParagraphIndentMode ParagraphIndentMode
    {
        get => (ParagraphIndentMode)GetValue(ParagraphIndentModeProperty);
        set => SetValue(ParagraphIndentModeProperty, value);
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

    /// <summary>折叠条 / 标题条的圆角底色（跟随主题的次级表面色）。</summary>
    public static readonly DependencyProperty NoteBackgroundBrushProperty = DependencyProperty.Register(
        nameof(NoteBackgroundBrush), typeof(Brush), typeof(PageView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? NoteBackgroundBrush
    {
        get => (Brush?)GetValue(NoteBackgroundBrushProperty);
        set => SetValue(NoteBackgroundBrushProperty, value);
    }

    /// <summary>折叠条 / 展开作者话正文的文字色（比正文字色浅一档）。</summary>
    public static readonly DependencyProperty NoteForegroundBrushProperty = DependencyProperty.Register(
        nameof(NoteForegroundBrush), typeof(Brush), typeof(PageView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnLayoutInvalidated));

    public Brush? NoteForegroundBrush
    {
        get => (Brush?)GetValue(NoteForegroundBrushProperty);
        set => SetValue(NoteForegroundBrushProperty, value);
    }

    // ---- 选中文字（规范 v2.5 §3.10）：拖选后右键「从这里开始听」 ----

    /// <summary>选中区起点（页内源坐标，-1 表示没有选中）。</summary>
    public static readonly DependencyProperty SelectionStartProperty = DependencyProperty.Register(
        nameof(SelectionStart), typeof(int), typeof(PageView),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

    public int SelectionStart
    {
        get => (int)GetValue(SelectionStartProperty);
        set => SetValue(SelectionStartProperty, value);
    }

    public static readonly DependencyProperty SelectionLengthProperty = DependencyProperty.Register(
        nameof(SelectionLength), typeof(int), typeof(PageView),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public int SelectionLength
    {
        get => (int)GetValue(SelectionLengthProperty);
        set => SetValue(SelectionLengthProperty, value);
    }

    /// <summary>选中底色：比搜索命中的 HighlightBrush 重一档，两种底色不混。</summary>
    public static readonly DependencyProperty SelectionBrushProperty = DependencyProperty.Register(
        nameof(SelectionBrush), typeof(Brush), typeof(PageView),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromArgb(0x3D, 0xC2, 0x4E, 0x32)),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush SelectionBrush
    {
        get => (Brush)GetValue(SelectionBrushProperty);
        set => SetValue(SelectionBrushProperty, value);
    }

    /// <summary>是否有选中内容（右键菜单只在这种情况下出现）。</summary>
    public bool HasSelection => SelectionStart >= 0 && SelectionLength > 0;

    /// <summary>
    /// 页面里的一段视觉行：行、行首 x、行顶 y、行高，以及本行实际使用的字号与字距
    /// （正文 / 作者话折叠条 / 展开作者话正文各按同一套缩放口径）。
    /// 绘制与命中测试共用这一套几何。
    /// </summary>
    private readonly record struct LineBox(VisualLine Line, double X, double Y, double Height, double FontSize, double LetterSpacing);

    /// <summary>设置选中区（页内源坐标）；长度为 0 等于取消选中。</summary>
    public void SetSelection(int start, int length)
    {
        SelectionStart = length > 0 ? Math.Max(0, start) : -1;
        SelectionLength = Math.Max(0, length);
    }

    public void ClearSelection()
    {
        if (SelectionStart < 0 && SelectionLength == 0) return;
        SelectionStart = -1;
        SelectionLength = 0;
    }

    /// <summary>右键落点是否在选中区内（决定弹出「从这里开始听」还是清掉选中）。</summary>
    public bool IsInSelection(int sourceIndex)
        => HasSelection && sourceIndex >= SelectionStart && sourceIndex < SelectionStart + SelectionLength;

    /// <summary>
    /// 把页内一点换算成源坐标下标（拖选与右键命中都走这里）。
    /// 只在渲染行路径（PageLines）下有效；落在正文区域之外返回 false。
    /// </summary>
    public bool TryHitText(Point point, out int sourceIndex)
    {
        sourceIndex = -1;
        if (PageLines is not { Count: > 0 } lines) return false;
        if (ActualWidth <= 0 || ActualHeight <= 0) return false;
        EnsureLayout();
        if (_typeface is null) return false;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double padT = PagePadding.Top + HeaderReserve(dpi);
        double bottom = ActualHeight - PagePadding.Bottom;
        if (point.Y < padT || point.Y >= bottom) return false;

        foreach (var box in LayoutBoxes(lines, ContentLeft, padT, bottom))
        {
            if (point.Y < box.Y || point.Y >= box.Y + box.Height) continue;
            // 折叠条 / 标题条不可选中：点在它上面不算命中正文
            if (!box.Line.IsSelectableText || box.Line.SourceStart < 0) return false;
            sourceIndex = box.Line.SourceStart + CharIndexAt(box, point.X, dpi);
            return true;
        }
        return false;
    }

    /// <summary>
    /// 把页内一点换算成作者话序号：落在折叠条或展开标题条（含热区）上返回 true。
    /// 热区横向铺满版心、纵向至少 <see cref="MinNoteHitHeight"/>。
    /// </summary>
    public bool TryHitNote(Point point, out int noteIndex)
    {
        noteIndex = -1;
        if (PageLines is not { Count: > 0 } lines) return false;
        if (ActualWidth <= 0 || ActualHeight <= 0) return false;
        EnsureLayout();
        if (_typeface is null) return false;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double padT = PagePadding.Top + HeaderReserve(dpi);
        double bottom = ActualHeight - PagePadding.Bottom;
        if (point.Y < padT || point.Y >= bottom) return false;

        double left = ContentLeft;
        double right = left + ContentWidth;
        if (point.X < left || point.X > right) return false;

        foreach (var box in LayoutBoxes(lines, left, padT, bottom))
        {
            if (!box.Line.IsNoteToggle || box.Line.Note < 0) continue;
            double top = box.Y;
            double height = box.Height;
            if (height < MinNoteHitHeight)
            {
                double extra = (MinNoteHitHeight - height) / 2;
                top -= extra;
                height += extra * 2;
            }
            if (point.Y < top || point.Y >= top + height) continue;
            noteIndex = box.Line.Note;
            return true;
        }
        return false;
    }

    /// <summary>诊断与测试：一段文字在当前版心字体下的宽度（与绘制、折行同口径）。</summary>
    internal double MeasureWidth(string text)
    {
        EnsureLayout();
        if (_typeface is null || string.IsNullOrEmpty(text)) return 0;
        return TextLayoutEngine.Measure(text, _typeface, FontSize,
            VisualTreeHelper.GetDpi(this).PixelsPerDip, _letterSpacing);
    }

    /// <summary>
    /// 选中区在控件内的包围盒（没有选中时为 <see cref="Rect.Empty"/>）：
    /// 「从这里开始听」按钮靠它决定浮在选区上方还是下方。
    /// </summary>
    internal Rect SelectionBounds
    {
        get
        {
            if (PageLines is not { Count: > 0 } lines || !HasSelection) return Rect.Empty;
            EnsureLayout();
            if (_typeface is null) return Rect.Empty;

            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double padT = TextAreaTop;
            double bottom = ActualHeight - PagePadding.Bottom;

            Rect bounds = Rect.Empty;
            foreach (var box in LayoutBoxes(lines, ContentLeft, padT, bottom))
            {
                if (!box.Line.IsSelectableText || box.Line.SourceStart < 0) continue;
                int lineStart = box.Line.SourceStart;
                int lineEnd = lineStart + box.Line.Text.Length;
                int ovStart = Math.Max(SelectionStart, lineStart);
                int ovEnd = Math.Min(SelectionStart + SelectionLength, lineEnd);
                if (ovStart >= ovEnd) continue;

                int prefix = ovStart - lineStart;
                int ovLen = ovEnd - ovStart;
                double offsetX = prefix > 0
                    ? TextLayoutEngine.Measure(box.Line.Text.Substring(0, prefix), _typeface, box.FontSize, dpi, box.LetterSpacing)
                    : 0;
                double width = TextLayoutEngine.Measure(box.Line.Text.Substring(prefix, ovLen), _typeface, box.FontSize, dpi)
                               + Math.Max(0, ovLen - 1) * box.LetterSpacing;
                var run = new Rect(box.X + offsetX, box.Y, width, box.Height);
                bounds = bounds.IsEmpty ? run : Rect.Union(bounds, run);
            }
            return bounds;
        }
    }

    /// <summary>诊断与测试：正文区左上角（版心左边界 / 首行行顶，与绘制同口径）。</summary>
    internal double TextAreaLeft => ContentLeft;

    internal double TextAreaTop
    {
        get
        {
            EnsureLayout();
            return PagePadding.Top + HeaderReserve(VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }
    }

    /// <summary>选中区覆盖的文字（页内切片文本的一段）。</summary>
    public string SelectedText
    {
        get
        {
            string text = PageText ?? string.Empty;
            if (!HasSelection) return string.Empty;
            int start = Math.Clamp(SelectionStart, 0, text.Length);
            int length = Math.Clamp(SelectionLength, 0, text.Length - start);
            return text.Substring(start, length);
        }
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

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // 章标题（思源宋 · 1.25 倍字号 · 下方 1.6em 留白）
        if (!string.IsNullOrEmpty(HeaderText))
        {
            double headerSize = FontSize * 1.25;
            var displayTypeface = new Typeface(DisplayFontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var hft = TextLayoutEngine.Create(HeaderText, displayTypeface, headerSize, dpi, Foreground ?? Brushes.Black);
            dc.DrawText(hft, new Point(ContentLeft, padT));
            double reserve = HeaderReserve(dpi);
            padT += reserve;
            maxH -= reserve;
        }

        if (PageLines is { Count: > 0 } lines)
        {
            var brush = Foreground ?? Brushes.Black;
            var noteBrush = NoteForegroundBrush ?? brush;
            foreach (var box in LayoutBoxes(lines, ContentLeft, padT, padT + maxH))
            {
                if (box.Line.IsNoteToggle)
                {
                    DrawNoteToggle(dc, box, dpi);
                    continue;
                }
                // 先选中底色、再命中高亮、最后文字：两种底色都不压字
                DrawRunBackground(dc, box, SelectionStart, SelectionLength, SelectionBrush, dpi);
                DrawRunBackground(dc, box, HighlightStart, HighlightLength, HighlightBrush, dpi);
                var lineBrush = box.Line.Kind == VisualLineKind.NoteBody ? noteBrush : brush;
                DrawLine(dc, box.Line.Text, box.X, box.Y, dpi, lineBrush, box.FontSize, box.LetterSpacing, box.Height, null);
            }
        }
        else
        {
            RenderFromText(dc, ContentLeft, padT, maxW, maxH);
        }
    }

    /// <summary>章标题占用的高度（标题行高 + 1.6em 留白）：绘制与命中测试同口径。</summary>
    private double HeaderReserve(double dpi)
    {
        if (string.IsNullOrEmpty(HeaderText)) return 0;
        var displayTypeface = new Typeface(DisplayFontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        return TextLayoutEngine.SampleLineHeight(displayTypeface, FontSize * 1.25, dpi)
               + FontSize * 1.6;
    }

    /// <summary>视觉行 → 行框（含缩进、行高与段间距）。绘制与命中测试都必须用这一套坐标。</summary>
    private List<LineBox> LayoutBoxes(IReadOnlyList<VisualLine> lines, double padL, double padT, double bottom)
    {
        var boxes = new List<LineBox>(lines.Count);
        double y = padT;
        foreach (var line in lines)
        {
            var box = MakeBox(line, padL + line.Indent, y);
            if (y + box.Height > bottom) break;
            boxes.Add(box);
            y += box.Height;
            if (line.ParagraphEnd) y += _paragraphGap;
        }
        return boxes;
    }

    /// <summary>按行种类取字号 / 行高 / 字距（与 <see cref="WpfTextPager"/> 同口径）。</summary>
    private LineBox MakeBox(VisualLine line, double x, double y)
        => line.Kind switch
        {
            VisualLineKind.NoteBar or VisualLineKind.NoteHeader
                => new LineBox(line, x, y, WpfTextPager.NoteBarHeightFor(_lineHeight),
                    FontSize * WpfTextPager.NoteBarFontScale, _letterSpacing * WpfTextPager.NoteBarFontScale),
            VisualLineKind.NoteBody
                => new LineBox(line, x, y, WpfTextPager.NoteBodyLineHeightFor(_lineHeight),
                    FontSize * WpfTextPager.NoteBodyFontScale, _letterSpacing * WpfTextPager.NoteBodyFontScale),
            _ => new LineBox(line, x, y, _lineHeight, FontSize, _letterSpacing),
        };

    /// <summary>绘制作者话折叠条 / 展开标题条：版心通宽的圆角底 + 小一号的单行文字。</summary>
    private void DrawNoteToggle(DrawingContext dc, LineBox box, double dpi)
    {
        if (NoteBackgroundBrush is { } bg)
        {
            dc.DrawRoundedRectangle(bg, null,
                new Rect(ContentLeft, box.Y, ContentWidth, box.Height), 6, 6);
        }
        var fg = NoteForegroundBrush ?? Foreground ?? Brushes.Black;
        double pad = WpfTextPager.NoteBarPadX;
        double maxTextWidth = Math.Max(0, ContentWidth - pad * 2);
        DrawLine(dc, box.Line.Text, box.X + pad, box.Y, dpi, fg, box.FontSize, box.LetterSpacing, box.Height, maxTextWidth);
    }

    /// <summary>按源坐标计算命中区间在本行内的部分并画底色（高亮与选中共用）。</summary>
    private void DrawRunBackground(DrawingContext dc, LineBox box, int start, int length, Brush? brush, double dpi)
    {
        if (brush is null || start < 0 || length <= 0) return;
        if (!box.Line.IsSelectableText || box.Line.SourceStart < 0) return;

        string text = box.Line.Text;
        int lineStart = box.Line.SourceStart;
        int lineEnd = lineStart + text.Length;
        int ovStart = Math.Max(start, lineStart);
        int ovEnd = Math.Min(start + length, lineEnd);
        if (ovStart >= ovEnd) return;

        int prefix = ovStart - lineStart;
        int ovLen = ovEnd - ovStart;
        // 字距路径：前缀推进 = 自然宽 + 前缀字符数 × 字距（与 DrawLine 的推进一致）；
        // 命中宽度不含末字符的追加字距（视觉上底色贴住最后一个字形即可）
        double offsetX = prefix > 0
            ? TextLayoutEngine.Measure(text.Substring(0, prefix), _typeface!, box.FontSize, dpi, box.LetterSpacing)
            : 0;
        double width = TextLayoutEngine.Measure(text.Substring(prefix, ovLen), _typeface!, box.FontSize, dpi)
                      + Math.Max(0, ovLen - 1) * box.LetterSpacing;

        dc.DrawRoundedRectangle(brush, null,
            new Rect(box.X + offsetX, box.Y + 1.5, width, Math.Max(1, box.Height - 3)), 3, 3);
    }

    /// <summary>点在一行内 → 该行第几个字（按半字宽取最近的字缝）。</summary>
    private int CharIndexAt(LineBox box, double x, double dpi)
    {
        string text = box.Line.Text;
        if (x <= box.X) return 0;

        double acc = 0;
        for (int i = 0; i < text.Length; i++)
        {
            double w = TextLayoutEngine.Measure(text[i].ToString(), _typeface!, box.FontSize, dpi) + box.LetterSpacing;
            if (x < box.X + acc + w / 2) return i;
            acc += w;
        }
        return text.Length;
    }

    private void RenderFromText(DrawingContext dc, double padL, double padT, double maxW, double maxH)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double indentW = ParagraphIndent.UniformChars * FontSize;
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

            // 与分页器一致的缩进规则：跨页续接的首段不缩进；统一 2 字模式忽略原文段首空白，
            // 保持原文模式不追加缩进、原样渲染段首空白。源坐标仍相对原文。
            bool applyIndent = ParagraphIndentMode == ParagraphIndentMode.UniformTwoChars
                               && !(paragraphIndex == 0 && PageStartsMidParagraph);
            int leading = applyIndent ? TextLayoutEngine.CountLeadingIndentWhitespace(paragraph) : 0;
            string body = leading > 0 ? paragraph[leading..] : paragraph;
            double indent = applyIndent ? indentW : 0;
            var lines = TextLayoutEngine.WrapParagraphMapped(body, _typeface!,
                FontSize, dpi, maxW, indent, _letterSpacing);

            for (int li = 0; li < lines.Count; li++)
            {
                var line = lines[li];
                if (y + _lineHeight > padT + maxH) { overflow = true; break; }
                double x = padL + line.Indent;
                var mapped = new VisualLine(line.Text, offset + leading + line.SourceStart, line.Indent);
                var box = MakeBox(mapped, x, y);
                DrawRunBackground(dc, box, SelectionStart, SelectionLength, SelectionBrush, dpi);
                DrawRunBackground(dc, box, HighlightStart, HighlightLength, HighlightBrush, dpi);
                DrawLine(dc, line.Text, x, y, dpi, brush, FontSize, _letterSpacing, _lineHeight, null);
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

    /// <summary>
    /// 绘制一行文字：字距为 0 走整行 FormattedText；大于 0 逐字符推进（与折行度量同口径）。
    /// <paramref name="maxWidth"/> 有值时限制为单行并在溢出时省略（折叠条用）。
    /// </summary>
    private void DrawLine(DrawingContext dc, string text, double x, double y, double dpi, Brush brush,
        double fontSize, double letterSpacing, double lineHeight, double? maxWidth)
    {
        if (letterSpacing <= 0)
        {
            var ft = TextLayoutEngine.Create(text, _typeface!, fontSize, dpi, brush);
            if (maxWidth is { } mw && mw > 0)
            {
                ft.MaxTextWidth = mw;
                ft.MaxLineCount = 1;
                ft.Trimming = TextTrimming.CharacterEllipsis;
            }
            dc.DrawText(ft, new Point(x, y + Math.Max(0, (lineHeight - ft.Height) / 2)));
            return;
        }

        double limit = maxWidth is { } m ? x + m : double.PositiveInfinity;
        foreach (char c in text)
        {
            var key = (c, fontSize);
            if (!_charCache.TryGetValue(key, out var entry))
            {
                var glyph = TextLayoutEngine.Create(c.ToString(), _typeface!, fontSize, dpi, brush);
                entry = (glyph, glyph.WidthIncludingTrailingWhitespace);
                _charCache[key] = entry;
            }
            if (x + entry.Width > limit) break;
            dc.DrawText(entry.Glyph, new Point(x, y + Math.Max(0, (lineHeight - entry.Glyph.Height) / 2)));
            x += entry.Width + letterSpacing;
        }
    }
}
