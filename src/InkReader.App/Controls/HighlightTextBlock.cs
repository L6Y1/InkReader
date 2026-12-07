using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace InkReader.App.Controls;

/// <summary>
/// 关键词高亮文本（搜索结果摘要，对应原型 <c>mark</c>）：
/// 命中片段用强调色半透明底 + 强调色文字，其余沿用 Text2 色。
/// 主题切换时颜色随 DynamicResource 热更新。
/// </summary>
public sealed class HighlightTextBlock : TextBlock
{
    public static readonly DependencyProperty SourceTextProperty = DependencyProperty.Register(
        nameof(SourceText), typeof(string), typeof(HighlightTextBlock),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure, OnRebuild));

    public static readonly DependencyProperty KeywordProperty = DependencyProperty.Register(
        nameof(Keyword), typeof(string), typeof(HighlightTextBlock),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure, OnRebuild));

    public string SourceText
    {
        get => (string)GetValue(SourceTextProperty);
        set => SetValue(SourceTextProperty, value);
    }

    public string Keyword
    {
        get => (string)GetValue(KeywordProperty);
        set => SetValue(KeywordProperty, value);
    }

    private static void OnRebuild(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((HighlightTextBlock)d).Rebuild();

    private void Rebuild()
    {
        Inlines.Clear();
        string text = SourceText ?? string.Empty;
        string keyword = Keyword ?? string.Empty;
        if (text.Length == 0) return;

        if (keyword.Length == 0)
        {
            Inlines.Add(new Run(text));
            return;
        }

        int pos = 0;
        while (pos < text.Length)
        {
            int hit = text.IndexOf(keyword, pos, StringComparison.OrdinalIgnoreCase);
            if (hit < 0)
            {
                Inlines.Add(new Run(text[pos..]));
                break;
            }
            if (hit > pos) Inlines.Add(new Run(text[pos..hit]));

            var mark = new Run(text.Substring(hit, keyword.Length));
            mark.SetResourceReference(BackgroundProperty, "Ink.AccentSoft");
            mark.SetResourceReference(ForegroundProperty, "Ink.Accent");
            Inlines.Add(mark);
            pos = hit + keyword.Length;
        }
    }
}
