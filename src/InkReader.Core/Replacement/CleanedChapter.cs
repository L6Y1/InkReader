namespace InkReader.Core.Replacement;

/// <summary>被规则删除的一段原文区间（原文下标，右开）与命中的规则。</summary>
public readonly record struct DeletedSpan(int RawStart, int RawEnd, string RuleId);

/// <summary>半开文本区间（净化后文本中的下标）。</summary>
public readonly record struct TextRange(int Start, int End)
{
    public int Length => End - Start;
}

/// <summary>
/// 一处作者话：连续的作者话段落合并为一处。Start / End 是净化工后文本中的范围
/// （含段落之间的换行、不含末尾换行），Paragraphs 为各段落的正文范围，CharCount 为正文非空白字符数。
/// </summary>
public sealed record AuthorNote(
    int Index,
    int Start,
    int End,
    int CharCount,
    IReadOnlyList<TextRange> Paragraphs);

/// <summary>
/// 原文 ↔ 净化文本的区间映射。净化文本的每个字符都能指回它在原文中的下标；
/// 原文中被删除的字符映射到删除点的插入位置。所有显示 / 分页坐标用净化文本，
/// 进度、书签、搜索、朗读坐标用原文，转换只在本类发生。
/// </summary>
public sealed class TextMap
{
    private readonly int[] _toRaw;    // 净化下标 → 原文下标（长度 = Clean.Length + 1）
    private readonly int[] _toClean;  // 原文下标 → 净化下标（长度 = Raw.Length + 1）

    public string Raw { get; }
    public string Clean { get; }
    public IReadOnlyList<DeletedSpan> Deleted { get; }
    public bool IsIdentity { get; }

    internal TextMap(string raw, string clean, int[] rawOf, IReadOnlyList<DeletedSpan> deleted)
    {
        if (rawOf.Length != clean.Length)
            throw new ArgumentException("rawOf 长度必须等于净化文本长度", nameof(rawOf));

        Raw = raw;
        Clean = clean;
        Deleted = deleted;

        _toRaw = new int[clean.Length + 1];
        Array.Copy(rawOf, _toRaw, rawOf.Length);
        _toRaw[clean.Length] = raw.Length;

        _toClean = new int[raw.Length + 1];
        int j = 0;
        for (int i = 0; i <= raw.Length; i++)
        {
            while (j < clean.Length && rawOf[j] < i) j++;
            _toClean[i] = j;
        }

        bool identity = clean.Length == raw.Length;
        if (identity)
        {
            for (int i = 0; i < rawOf.Length; i++)
                if (rawOf[i] != i) { identity = false; break; }
        }
        IsIdentity = identity && deleted.Count == 0;
    }

    /// <summary>净化文本下标 → 原文下标（越界时夹到两端；末尾返回原文长度）。</summary>
    public int ToRaw(int cleanIndex)
    {
        if (cleanIndex <= 0) return _toRaw[0];
        if (cleanIndex >= _toRaw.Length) return Raw.Length;
        return _toRaw[cleanIndex];
    }

    /// <summary>原文下标 → 净化文本下标（被删除的字符落在删除点的插入位置）。</summary>
    public int ToClean(int rawIndex)
    {
        if (rawIndex <= 0) return _toClean[0];
        if (rawIndex >= _toClean.Length) return Clean.Length;
        return _toClean[rawIndex];
    }

    /// <summary>原文该下标的字符是否被删除。</summary>
    public bool IsDeleted(int rawIndex)
    {
        if (rawIndex < 0 || rawIndex >= Raw.Length) return false;
        return _toClean[rawIndex + 1] == _toClean[rawIndex];
    }

    /// <summary>原文区间 [start, end) 是否与任何删除区间有交集（搜索过滤用）。</summary>
    public bool IntersectsDeleted(int rawStart, int rawEnd)
    {
        if (Deleted.Count == 0) return false;
        int start = Math.Max(0, rawStart);
        int end = Math.Min(Raw.Length, rawEnd);
        if (start >= end) return false;
        foreach (var span in Deleted)
        {
            if (span.RawStart < end && span.RawEnd > start) return true;
        }
        return false;
    }
}

/// <summary>
/// 一章净化的结果：原文、净化后正文、映射、作者话列表与命中计数。
/// 未启用任何正文规则时返回恒等结果（Text == RawText，映射为恒等）。
/// </summary>
public sealed class CleanedChapter
{
    private static readonly IReadOnlyDictionary<string, int> EmptyHits = new Dictionary<string, int>();

    public string RawText { get; }
    public string Text { get; }
    public TextMap Map { get; }
    public IReadOnlyList<AuthorNote> Notes { get; }
    public int DeletedLines { get; }
    public int InlineHits { get; }
    public int DuplicateParagraphs { get; }
    public IReadOnlyDictionary<string, int> RuleHits { get; }

    private CleanedChapter(string rawText, string text, TextMap map, IReadOnlyList<AuthorNote> notes,
        int deletedLines, int inlineHits, int duplicateParagraphs, IReadOnlyDictionary<string, int> ruleHits)
    {
        RawText = rawText;
        Text = text;
        Map = map;
        Notes = notes;
        DeletedLines = deletedLines;
        InlineHits = inlineHits;
        DuplicateParagraphs = duplicateParagraphs;
        RuleHits = ruleHits;
    }

    public static CleanedChapter Identity(string rawText)
    {
        string raw = rawText ?? string.Empty;
        var rawOf = new int[raw.Length];
        for (int i = 0; i < rawOf.Length; i++) rawOf[i] = i;
        var map = new TextMap(raw, raw, rawOf, []);
        return new CleanedChapter(raw, raw, map, [], 0, 0, 0, EmptyHits);
    }

    internal static CleanedChapter Create(string rawText, string text, int[] rawOf,
        IReadOnlyList<DeletedSpan> deleted, IReadOnlyList<AuthorNote> notes,
        int deletedLines, int inlineHits, int duplicateParagraphs, IReadOnlyDictionary<string, int> ruleHits)
    {
        var map = new TextMap(rawText, text, rawOf, deleted);
        return new CleanedChapter(rawText, text, map, notes, deletedLines, inlineHits, duplicateParagraphs, ruleHits);
    }
}

/// <summary>标题清洗结果：清洗后的标题、是否变化、命中总数与逐规则命中。</summary>
public sealed record CleanTitleResult(
    string Title,
    bool Changed,
    int MatchCount,
    IReadOnlyDictionary<string, int> RuleHits);
