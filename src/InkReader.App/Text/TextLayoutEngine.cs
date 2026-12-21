using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace InkReader.App.Text;

/// <summary>
/// 文本排版引擎：基于 FormattedText 的逐段折行与度量。
/// 分页器与渲染层共用同一套折行逻辑，保证「分页边界 = 实际渲染行」一致。
/// </summary>
public static class TextLayoutEngine
{
    /// <summary>绘制段落首行时避免出现在行首的标点（避头规则）。</summary>
    private static readonly char[] ClosingPunctuation = "，。；：？！、）】》”’…—·～".ToCharArray();

    /// <summary>
    /// 段落开头连续空白字符的长度（全角空格、半角空格、Tab 等）。
    /// 统一 2 字缩进模式下忽略这些原文自带的段首空白，只按 2 字几何缩进渲染。
    /// </summary>
    public static int CountLeadingIndentWhitespace(string paragraph)
    {
        int i = 0;
        while (i < paragraph.Length && char.IsWhiteSpace(paragraph[i])) i++;
        return i;
    }

    /// <summary>测量一段文本的渲染宽度（DPI 无关单位）。</summary>
    public static double Measure(string text, Typeface typeface, double fontSize, double pixelsPerDip)
        => Measure(text, typeface, fontSize, pixelsPerDip, 0);

    /// <summary>
    /// 带字距的测量（规范 v2.2 排版·字间距）：CSS 语义为每个字符之后追加
    /// letterSpacing，故宽度 = 自然宽 + 字距 × 字符数（含末字符，与折行判定一致）。
    /// </summary>
    public static double Measure(string text, Typeface typeface, double fontSize,
        double pixelsPerDip, double letterSpacing)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var ft = Create(text, typeface, fontSize, pixelsPerDip);
        return ft.WidthIncludingTrailingWhitespace + letterSpacing * text.Length;
    }

    /// <summary>测量代表行高（含中英基线差异），用于计算行距。</summary>
    public static double SampleLineHeight(Typeface typeface, double fontSize, double pixelsPerDip)
    {
        var ft = Create("汉Ag", typeface, fontSize, pixelsPerDip);
        return ft.Height;
    }

    /// <summary>
    /// 把一个段落按最大宽度折行为视觉行列表（只含文本）。
    /// 中文任意字符处可断；避免 ASCII 单词被切断；行首不出现收尾标点。
    /// </summary>
    public static List<string> WrapParagraph(string paragraph, Typeface typeface,
        double fontSize, double pixelsPerDip, double maxWidth, double firstLineIndent = 0,
        double letterSpacing = 0)
        => WrapParagraphMapped(paragraph, typeface, fontSize, pixelsPerDip, maxWidth, firstLineIndent, letterSpacing)
            .Select(l => l.Text)
            .ToList();

    /// <summary>
    /// 折行的坐标映射版本：每行附源文本下标与实际缩进，供渲染层直接绘制与命中高亮。
    /// </summary>
    public static List<VisualLine> WrapParagraphMapped(string paragraph, Typeface typeface,
        double fontSize, double pixelsPerDip, double maxWidth, double firstLineIndent = 0,
        double letterSpacing = 0)
    {
        var lines = new List<VisualLine>();
        if (maxWidth <= 0) { lines.Add(new VisualLine(paragraph, 0, firstLineIndent)); return lines; }

        int start = 0;
        bool firstLine = true;
        while (start < paragraph.Length)
        {
            int remaining = paragraph.Length - start;
            double indent = firstLine ? firstLineIndent : 0;
            double avail = maxWidth - indent;
            if (avail <= 0) avail = fontSize; // 极端窄版心兜底

            // 二分搜索本行最大可容纳字符数
            int lo = 1, hi = remaining;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) >> 1;
                double w = Measure(paragraph.Substring(start, mid), typeface, fontSize, pixelsPerDip, letterSpacing);
                if (w <= avail) lo = mid; else hi = mid - 1;
            }

            int take = lo;
            int breakAt = start + take;

            if (take > 4 && breakAt < paragraph.Length)
            {
                // 避头：断行处若是收尾标点，多带一个字符
                if (IsClosingPunctuation(paragraph[breakAt]))
                {
                    take++;
                }
                // 避免 ASCII 单词被切断：回退到最近的空格
                else if (IsAsciiWordChar(paragraph[breakAt - 1]) && IsAsciiWordChar(paragraph[breakAt]))
                {
                    int sp = paragraph.LastIndexOf(' ', breakAt - 1, take);
                    if (sp > start) take = sp - start + 1;
                }
            }

            if (take <= 0 || take > remaining) take = Math.Max(1, Math.Min(lo, remaining));
            lines.Add(new VisualLine(paragraph.Substring(start, take), start, indent));
            start += take;
            firstLine = false;
        }

        if (lines.Count == 0) lines.Add(new VisualLine(string.Empty, 0, firstLineIndent));
        return lines;
    }

    /// <summary>创建 FormattedText（未指定前景时用于纯度量）。</summary>
    public static FormattedText Create(string text, Typeface typeface,
        double fontSize, double pixelsPerDip, Brush? foreground = null)
    {
        return new FormattedText(
            string.IsNullOrEmpty(text) ? " " : text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            foreground ?? Brushes.Black,
            pixelsPerDip);
    }

    private static bool IsClosingPunctuation(char c)
        => Array.IndexOf(ClosingPunctuation, c) >= 0;

    private static bool IsAsciiWordChar(char c)
        => char.IsAsciiLetterOrDigit(c) || c == '_';
}
