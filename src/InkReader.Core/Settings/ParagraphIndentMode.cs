namespace InkReader.Core.Settings;

/// <summary>段首缩进方式（规范 v3.0 段落卡）。</summary>
public enum ParagraphIndentMode
{
    /// <summary>统一 2 字缩进：忽略 TXT 原文段首空白，每段首行统一缩进 2 个字。</summary>
    UniformTwoChars = 0,

    /// <summary>保持原文缩进：不追加缩进，按 TXT 原文自带的空白渲染每段缩进。</summary>
    Source = 1,
}

/// <summary>段首缩进方式与存储值 <c>reader.indent_chars</c> 的换算（2 = 统一，0 = 原文）。</summary>
public static class ParagraphIndent
{
    /// <summary>统一 2 字缩进的字符数。</summary>
    public const int UniformChars = 2;

    /// <summary>保持原文缩进对应的存储值。</summary>
    public const int SourceChars = 0;

    /// <summary>缺失（null）与任何非 0 值都按统一 2 字缩进处理，0 表示保持原文。</summary>
    public static ParagraphIndentMode FromStoredChars(int? stored)
        => stored == SourceChars ? ParagraphIndentMode.Source : ParagraphIndentMode.UniformTwoChars;

    public static int ToStoredChars(ParagraphIndentMode mode)
        => mode == ParagraphIndentMode.Source ? SourceChars : UniformChars;
}
