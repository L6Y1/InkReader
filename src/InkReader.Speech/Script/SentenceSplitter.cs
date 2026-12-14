namespace InkReader.Speech;

/// <summary>切片结果：<see cref="Start"/> 是这段文字在章节正文中的起始字符位置。</summary>
public readonly record struct TextChunk(int Start, string Text)
{
    public int End => Start + Text.Length;

    public int Length => Text.Length;
}

/// <summary>
/// 句级断句 + 按平台上限切片。
///
/// 规则：
/// 1. 先按句末标点（。！？；及其半角）断句，引号内的句末标点不算结尾；
/// 2. 单句不超过上限时原样成为一条，不把相邻的两句合并（「上一句 / 下一句」按句走）；
/// 3. 超长句先从次级标点（，、：—…）尽量靠后处切开，仍超限才硬切（规范允许的例外）。
///
/// 返回的每一段都对应原文的连续区间，因此可以用 <see cref="TextChunk.Start"/> 做播放跟随。
/// </summary>
public static class SentenceSplitter
{
    /// <summary>腾讯云基础合成中文上限 150 字，默认留 4 字余量。</summary>
    public const int DefaultMaxLength = 146;

    private const string Terminators = "。！？!?；;";
    private const string SecondaryBreaks = "，、：:—－·…,";
    private const string OpenQuotes = "「『“‘（(《〈【〔[";
    private const string CloseQuotes = "」』”’）)》〉】〕]";

    public static IReadOnlyList<TextChunk> Split(string text, int maxLength = DefaultMaxLength)
    {
        if (string.IsNullOrEmpty(text)) return [];
        if (maxLength < 8) throw new ArgumentOutOfRangeException(nameof(maxLength), "上限过小，无法保证不切断句子。");

        var chunks = new List<TextChunk>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) break;

            int end = FindSentenceEnd(text, i);
            if (end <= i) break;

            if (end - i <= maxLength)
                AddTrimmed(chunks, text, i, end);
            else
                AddLongSentence(chunks, text, i, end, maxLength);

            i = end;
        }
        return chunks;
    }

    /// <summary>句子的结束位置（不含）：引号内的句末标点不结束句子；换行结束句子。</summary>
    private static int FindSentenceEnd(string text, int start)
    {
        int depth = 0;
        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '\r' or '\n') return i;

            if (OpenQuotes.Contains(c)) { depth++; continue; }
            if (CloseQuotes.Contains(c)) { if (depth > 0) depth--; continue; }

            if (depth == 0 && Terminators.Contains(c))
                return ConsumeTail(text, i + 1);
        }
        return text.Length;
    }

    /// <summary>把紧跟句末标点的收尾符号（连续标点、省略号、右引号、右括号）并入本句。</summary>
    private static int ConsumeTail(string text, int index)
    {
        while (index < text.Length)
        {
            char c = text[index];
            if (Terminators.Contains(c) || c == '…' || CloseQuotes.Contains(c))
            {
                index++;
                continue;
            }
            break;
        }
        return index;
    }

    private static void AddLongSentence(List<TextChunk> chunks, string text, int start, int end, int maxLength)
    {
        int cursor = start;
        while (cursor < end)
        {
            if (end - cursor <= maxLength)
            {
                AddTrimmed(chunks, text, cursor, end);
                return;
            }

            int limit = cursor + maxLength;
            int cut = FindSecondaryBreak(text, cursor, limit);
            if (cut <= cursor)
            {
                // 整段没有可切的标点：硬切，但不能切开代理对
                cut = limit;
                if (cut > cursor + 1 && char.IsHighSurrogate(text[cut - 1]) && char.IsLowSurrogate(text[cut])) cut--;
            }

            AddTrimmed(chunks, text, cursor, cut);
            cursor = cut;
            while (cursor < end && char.IsWhiteSpace(text[cursor])) cursor++;
        }
    }

    /// <summary>在 [start, limit) 内找最后一个次级标点，返回切点（含该标点）。找不到返回 -1。</summary>
    private static int FindSecondaryBreak(string text, int start, int limit)
    {
        for (int i = Math.Min(limit, text.Length) - 1; i > start; i--)
            if (SecondaryBreaks.Contains(text[i])) return i + 1;
        return -1;
    }

    private static void AddTrimmed(List<TextChunk> chunks, string text, int start, int end)
    {
        while (start < end && char.IsWhiteSpace(text[start])) start++;
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        if (end - start <= 0) return;
        chunks.Add(new TextChunk(start, text[start..end]));
    }
}
