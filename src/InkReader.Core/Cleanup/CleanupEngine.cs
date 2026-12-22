using System.Text;
using System.Text.RegularExpressions;

namespace InkReader.Core.Cleanup;

/// <summary>
/// 正文净化引擎：由一组已启用且适用于当前书的规则编译出的不可变快照，线程安全。
///
/// 管线顺序（规范 §3.15 / 工作项）：
///   匹配前归一化（全角→半角、去零宽字符，仅用于匹配）→ 整行规则 → 行内规则并接回（标点修复）
///   → 重复段落折叠 → 作者话识别与折叠 → 标题清洗。
/// 原文永远是底本：产出净化文本与原文↔净化文本映射，不修改原文。
/// </summary>
public sealed class CleanupEngine
{
    /// <summary>单次正则匹配的时限（防止灾难性回溯卡住阅读）。</summary>
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(200);

    /// <summary>重复段落折叠：去空白后少于该长度的段落不合并（短段如「哈哈哈」「……」保留）。</summary>
    public const int MinDuplicateParagraphChars = 10;

    /// <summary>
    /// 卷尾总结 / 感言 / 更新说明类作者话的起始段（这类作者话通常跨多段且没有逐段前缀，
    /// 如「迟来的卷尾总结和更新问题。」）。与作者话规则本身一样，命中后到章末都属于作者话。
    /// </summary>
    private static readonly Regex TailNoteStartRegex = new(
        @"(?i)^\s*(?:(?:迟来的?|迟到的?|补上的?|补发的?|后来的?)\s*)?(?:月末总结|月初总结|月末小结|月度总结|季度总结|年度总结|年终总结|半年总结|卷末总结|本卷总结|第[0-9０-９零〇○一二两三四五六七八九十百千万亿两]+[卷部](?:总结|感言|小结|汇报)|卷尾总结|卷尾感言|完本感言|完结感言|上架感言|新书感言|完本总结|完结总结|番外说明|完结说明|新书说明|更新说明|更新问题|关于更新|更新通知|单章说明|加更说明|月票总结|码字总结)",
        RegexOptions.CultureInvariant, MatchTimeout);

    private sealed class Compiled
    {
        public required CleanupRule Rule { get; init; }
        public Regex? Regex { get; init; }
    }

    /// <summary>没有任何启用规则的恒等引擎。</summary>
    public static CleanupEngine Empty { get; } = new([], strictTimeouts: false);

    private readonly List<Compiled> _lineRules;
    private readonly List<Compiled> _inlineRules;
    private readonly List<Compiled> _titleRules;
    private readonly Compiled? _duplicateRule;
    private readonly Compiled? _noteRule;
    private readonly bool _strictTimeouts;

    /// <summary>本引擎包含的启用规则（快照顺序即执行顺序）。</summary>
    public IReadOnlyList<CleanupRule> Rules { get; }

    public bool HasBodyRules => _lineRules.Count > 0 || _inlineRules.Count > 0
                                || _duplicateRule is not null || _noteRule is not null;

    public bool HasTitleRules => _titleRules.Count > 0;

    private CleanupEngine(List<Compiled> compiled, bool strictTimeouts)
    {
        _strictTimeouts = strictTimeouts;
        _lineRules = [];
        _inlineRules = [];
        _titleRules = [];
        foreach (var c in compiled)
        {
            if (c.Rule.IsDuplicateFolder)
            {
                _duplicateRule ??= c;
                continue;
            }
            if (c.Rule.IsAuthorNoteFolder)
            {
                _noteRule ??= c;
                continue;
            }
            if (c.Regex is null) continue;
            if (c.Rule.Target == CleanupTarget.Title) _titleRules.Add(c);
            else if (c.Rule.Shape == CleanupRuleShape.Line) _lineRules.Add(c);
            else _inlineRules.Add(c);
        }
        Rules = compiled.Select(c => c.Rule).ToList();
    }

    /// <summary>
    /// 从规则集合创建引擎（忽略未启用规则）。<paramref name="strictTimeouts"/> 为 true 时
    /// 正则超时 / 无效直接抛出异常，供规则测试区判定；运行时为 false，超时的规则在该处被跳过。
    /// </summary>
    public static CleanupEngine Create(IEnumerable<CleanupRule> rules, bool strictTimeouts = false)
    {
        var compiled = new List<Compiled>();
        foreach (var rule in rules)
        {
            if (!rule.Enabled) continue;
            if (rule.IsDuplicateFolder)
            {
                compiled.Add(new Compiled { Rule = rule });
                continue;
            }

            string pattern = rule.Pattern ?? string.Empty;
            if (rule.IsAuthorNoteFolder && pattern.Length == 0) pattern = BuiltinCleanupRules.DefaultAuthorNotePattern;
            if (pattern.Length == 0) continue;   // 非程序化规则没有正则则不生效

            Regex regex;
            try
            {
                regex = new Regex(pattern, RegexOptions.CultureInvariant, MatchTimeout);
            }
            catch (ArgumentException) when (!strictTimeouts)
            {
                continue;   // 非法正则：运行时跳过（保存时已校验）
            }
            compiled.Add(new Compiled { Rule = rule, Regex = regex });
        }
        return compiled.Count == 0 ? Empty : new CleanupEngine(compiled, strictTimeouts);
    }

    /// <summary>清洗一章正文。</summary>
    public CleanedChapter CleanChapter(string rawText)
    {
        string raw = rawText ?? string.Empty;
        if (!HasBodyRules || raw.Length == 0) return CleanedChapter.Identity(raw);

        var output = new StringBuilder(raw.Length + 16);
        var rawOf = new List<int>(raw.Length + 16);
        var deleted = new List<DeletedSpan>();
        var ruleHits = new Dictionary<string, int>(StringComparer.Ordinal);
        var notes = new List<AuthorNote>();
        int deletedLines = 0, inlineHits = 0, duplicateCount = 0;

        // ---- 逐行：整行规则 → 行内规则 ----
        int lineStart = 0;
        while (lineStart <= raw.Length)
        {
            if (lineStart == raw.Length) break;
            int nl = raw.IndexOf('\n', lineStart);
            bool hasNewline = nl >= 0;
            int contentEnd = hasNewline ? nl : raw.Length;
            int nextStart = hasNewline ? nl + 1 : raw.Length;
            if (contentEnd > lineStart && raw[contentEnd - 1] == '\r') contentEnd--;

            string content = raw[lineStart..contentEnd];
            string trimmed = content.Trim();

            if (trimmed.Length == 0)
            {
                // 空行不参与规则，原样保留
                for (int i = lineStart; i < contentEnd; i++) { output.Append(raw[i]); rawOf.Add(i); }
                if (hasNewline) { output.Append('\n'); rawOf.Add(nl); }
                lineStart = nextStart;
                continue;
            }

            // 整行规则：对去首尾空白后的归一化行做匹配
            string? deletedBy = null;
            NormalizedLine normalizedFull = Normalize(content);
            int trimLead = 0, trimTrail = normalizedFull.Text.Length;
            while (trimLead < trimTrail && char.IsWhiteSpace(normalizedFull.Text[trimLead])) trimLead++;
            while (trimTrail > trimLead && char.IsWhiteSpace(normalizedFull.Text[trimTrail - 1])) trimTrail--;
            string normalizedTrimmed = normalizedFull.Text[trimLead..trimTrail];

            foreach (var rule in _lineRules)
            {
                bool matched;
                try { matched = rule.Regex!.IsMatch(normalizedTrimmed); }
                catch (RegexMatchTimeoutException) when (!_strictTimeouts) { matched = false; }
                if (!matched) continue;
                deletedBy = rule.Rule.Id;
                break;
            }

            if (deletedBy is not null)
            {
                deleted.Add(new DeletedSpan(lineStart, nextStart, deletedBy));
                AddHit(ruleHits, deletedBy);
                deletedLines++;
                lineStart = nextStart;
                continue;
            }

            // 行内规则：按顺序在行上处理（保留原文未匹配字符与原始字符形态）
            var line = new MappedLine();
            for (int i = lineStart; i < contentEnd; i++) line.Add(raw[i], i);

            foreach (var rule in _inlineRules)
            {
                int hits = ApplyInline(line, rule.Regex!, rule.Rule.Id, rule.Rule.Replacement ?? string.Empty,
                    contentEnd, deleted);
                if (hits == 0) continue;
                inlineHits += hits;
                AddHit(ruleHits, rule.Rule.Id, hits);
            }

            for (int i = 0; i < line.Chars.Count; i++) { output.Append(line.Chars[i]); rawOf.Add(line.Raw[i]); }
            if (hasNewline) { output.Append('\n'); rawOf.Add(nl); }
            lineStart = nextStart;
        }

        string text = output.ToString();

        // ---- 重复段落折叠 ----
        if (_duplicateRule is not null)
        {
            (text, rawOf) = FoldDuplicateParagraphs(text, rawOf, _duplicateRule.Rule.Id, deleted,
                ref duplicateCount, ruleHits);
        }

        // ---- 作者话识别（文本不变，仅标记区间） ----
        if (_noteRule is not null)
        {
            notes = FindAuthorNotes(text, _noteRule.Regex!, _noteRule.Rule.Id, ruleHits);
        }

        if (ruleHits.Count == 0 && deleted.Count == 0 && notes.Count == 0)
            return CleanedChapter.Identity(raw);

        return CleanedChapter.Create(raw, text, rawOf.ToArray(), deleted, notes,
            deletedLines, inlineHits, duplicateCount, ruleHits);
    }

    /// <summary>清洗章节标题（仅显示用；失败 / 无变化时返回原标题）。</summary>
    public CleanTitleResult CleanTitle(string? rawTitle)
    {
        string title = rawTitle ?? string.Empty;
        if (!HasTitleRules || title.Length == 0) return new CleanTitleResult(title, false, 0, EmptyHits);

        var line = new MappedLine();
        for (int i = 0; i < title.Length; i++) line.Add(title[i], i);

        var hitsByRule = new Dictionary<string, int>(StringComparer.Ordinal);
        int total = 0;
        foreach (var rule in _titleRules)
        {
            int hits = ApplyInline(line, rule.Regex!, rule.Rule.Id, rule.Rule.Replacement ?? string.Empty,
                title.Length, deleted: null, repair: false);
            if (hits == 0) continue;
            total += hits;
            AddHit(hitsByRule, rule.Rule.Id, hits);
        }
        if (total == 0) return new CleanTitleResult(title, false, 0, EmptyHits);

        string cleaned = new string(line.Chars.ToArray()).TrimEnd();
        return new CleanTitleResult(cleaned, !string.Equals(cleaned, title, StringComparison.Ordinal), total, hitsByRule);
    }

    /// <summary>该行是否会被启用中的整行规则删除（候选水印排除已由全局规则处理的行）。</summary>
    public bool MatchesLineRule(string line)
    {
        if (_lineRules.Count == 0) return false;
        string trimmed = (line ?? string.Empty).Trim();
        if (trimmed.Length == 0) return false;
        NormalizedLine normalized = Normalize(trimmed);
        foreach (var rule in _lineRules)
        {
            bool matched;
            try { matched = rule.Regex!.IsMatch(normalized.Text); }
            catch (RegexMatchTimeoutException) when (!_strictTimeouts) { matched = false; }
            if (matched) return true;
        }
        return false;
    }

    /// <summary>该行是否会作为作者话起始段（与作者话规则同一套匹配口径，用于排除候选水印误学习）。</summary>
    public bool IsAuthorNoteStart(string line)
    {
        if (_noteRule is null) return false;
        string trimmed = (line ?? string.Empty).Trim();
        if (trimmed.Length == 0) return false;
        string normalized = Normalize(trimmed).Text;
        try
        {
            if (TailNoteStartRegex.IsMatch(normalized)) return true;
            return _noteRule.Regex!.IsMatch(normalized);
        }
        catch (RegexMatchTimeoutException) when (!_strictTimeouts)
        {
            return false;
        }
    }

    private static readonly IReadOnlyDictionary<string, int> EmptyHits = new Dictionary<string, int>();

    private static void AddHit(Dictionary<string, int> hits, string ruleId, int count = 1)
    {
        if (count <= 0) return;
        hits.TryGetValue(ruleId, out int current);
        hits[ruleId] = current + count;
    }

    // ---- 行内替换（正文行内规则与标题规则共用） ----

    private sealed class MappedLine
    {
        public List<char> Chars { get; } = [];
        public List<int> Raw { get; } = [];   // 每个字符在原文（或原标题）中的下标；替换文本沿用匹配起点处下标

        public void Add(char c, int raw)
        {
            Chars.Add(c);
            Raw.Add(raw);
        }
    }

    /// <summary>
    /// 在行上执行一条行内规则：归一化后匹配，保留未匹配原文，空替换时删除匹配并记录删除区间，
    /// 随后在接合点做标点修复。返回匹配数；正则超时在非严格模式下返回 0（放弃本规则）。
    /// </summary>
    private int ApplyInline(MappedLine line, Regex regex, string ruleId, string replacement,
        int lineRawEnd, List<DeletedSpan>? deleted, bool repair = true)
    {
        if (line.Chars.Count == 0) return 0;

        // 归一化视图：每个归一化字符记录它在 line.Chars 中的下标
        var normBuilder = new StringBuilder(line.Chars.Count);
        var normToChar = new List<int>(line.Chars.Count);
        for (int i = 0; i < line.Chars.Count; i++)
        {
            char c = line.Chars[i];
            if (IsZeroWidth(c)) continue;
            normBuilder.Append(ToHalfWidth(c));
            normToChar.Add(i);
        }
        if (normBuilder.Length == 0) return 0;
        string norm = normBuilder.ToString();

        var matches = new List<Match>();
        try
        {
            foreach (Match m in regex.Matches(norm))
            {
                if (m.Length > 0) matches.Add(m);   // 零宽匹配不删除任何内容
            }
        }
        catch (RegexMatchTimeoutException) when (!_strictTimeouts)
        {
            return 0;
        }
        if (matches.Count == 0) return 0;

        var next = new MappedLine();
        var boundaries = new List<int>();
        int cur = 0;
        foreach (var m in matches)
        {
            int cStart = normToChar[m.Index];
            int normEnd = m.Index + m.Length;
            int cEnd = normEnd < norm.Length ? normToChar[normEnd] : line.Chars.Count;

            for (int i = cur; i < cStart; i++) next.Add(line.Chars[i], line.Raw[i]);

            string rep = string.Empty;
            if (replacement.Length > 0)
            {
                try { rep = m.Result(replacement); }
                catch (ArgumentException) { rep = replacement; }
            }
            int rawAnchor = cStart < line.Chars.Count ? line.Raw[cStart] : lineRawEnd;
            foreach (char ch in rep) next.Add(ch, rawAnchor);

            if (rep.Length == 0)
            {
                if (deleted is not null && cEnd > cStart)
                {
                    int rawStart = line.Raw[cStart];
                    int rawEnd = line.Raw[cEnd - 1] + 1;
                    if (rawEnd > rawStart) deleted.Add(new DeletedSpan(rawStart, rawEnd, ruleId));
                }
                boundaries.Add(next.Chars.Count);
            }
            cur = cEnd;
        }
        for (int i = cur; i < line.Chars.Count; i++) next.Add(line.Chars[i], line.Raw[i]);

        if (repair && boundaries.Count > 0 && replacement.Length == 0)
            RepairPunctuation(next, boundaries);

        line.Chars.Clear();
        line.Raw.Clear();
        line.Chars.AddRange(next.Chars);
        line.Raw.AddRange(next.Raw);
        return matches.Count;
    }

    /// <summary>
    /// 删除接合点的标点修复：不残留双空格、双逗号、句首逗号，句终标点前的逗号让位。
    /// <paramref name="boundaries"/> 是删除后接合点在当前行中的位置（升序）。
    /// </summary>
    private static void RepairPunctuation(MappedLine line, List<int> boundaries)
    {
        int removed = 0;
        foreach (int original in boundaries)
        {
            int pos = Math.Clamp(original - removed, 0, line.Chars.Count);
            for (int guard = 0; guard < 8 && pos <= line.Chars.Count; guard++)
            {
                if (pos >= line.Chars.Count) break;
                char? left = pos > 0 ? line.Chars[pos - 1] : null;
                char right = line.Chars[pos];

                bool dropRight = false;
                bool dropLeft = false;

                if (right == ' ' || right == '\t' || right == '\u3000')
                {
                    // 双空格：左侧已是空白（或已被删成空白）时去掉接合点右侧空白
                    if (left is null || left == ' ' || left == '\t' || left == '\u3000')
                        dropRight = true;
                }
                else if (IsCommaLike(right))
                {
                    if (left is null || IsCommaLike(left.Value) || IsOpening(left.Value) || IsSpace(left.Value))
                        dropRight = true;
                }
                else if (left is not null && IsCommaLike(left.Value) && IsSentenceEnd(right))
                {
                    dropLeft = true;
                }

                if (dropRight)
                {
                    line.Chars.RemoveAt(pos);
                    line.Raw.RemoveAt(pos);
                    removed++;
                    continue;
                }
                if (dropLeft)
                {
                    line.Chars.RemoveAt(pos - 1);
                    line.Raw.RemoveAt(pos - 1);
                    removed++;
                    pos--;
                    continue;
                }
                break;
            }
        }
    }

    private static bool IsSpace(char? c) => c is ' ' or '\t' or '\u3000' or '\u00A0';
    private static bool IsCommaLike(char c) => c is '，' or '、' or '；' or '：' or ',' or ';' or ':';
    private static bool IsSentenceEnd(char c) => c is '。' or '！' or '？' or '!' or '?' or '…';
    private static bool IsOpening(char c) => c is '（' or '【' or '「' or '『' or '“' or '《' or '〈' or '(' or '[';

    // ---- 重复段落折叠 ----

    private static (string Text, List<int> RawOf) FoldDuplicateParagraphs(string text, List<int> rawOf,
        string ruleId, List<DeletedSpan> deleted, ref int duplicateCount, Dictionary<string, int> ruleHits)
    {
        bool any = false;
        string? previousKey = null;
        var keep = new bool[text.Length];
        Array.Fill(keep, true);

        int lineStart = 0;
        while (lineStart < text.Length)
        {
            int nl = text.IndexOf('\n', lineStart);
            bool hasNewline = nl >= 0;
            int contentEnd = hasNewline ? nl : text.Length;
            int nextStart = hasNewline ? nl + 1 : text.Length;
            string content = text[lineStart..contentEnd];
            string key = content.Trim();

            if (key.Length == 0)
            {
                lineStart = nextStart;
                continue;
            }

            if (key.Length >= MinDuplicateParagraphChars && previousKey is not null
                && string.Equals(key, previousKey, StringComparison.Ordinal))
            {
                // 删除整行（含换行）
                for (int i = lineStart; i < nextStart; i++) keep[i] = false;
                if (deleted is not null)
                {
                    int rawStart = rawOf[lineStart];
                    int rawEnd = rawOf[nextStart - 1] + 1;
                    if (rawEnd > rawStart) deleted.Add(new DeletedSpan(rawStart, rawEnd, ruleId));
                }
                duplicateCount++;
                AddHit(ruleHits, ruleId);
                any = true;
                lineStart = nextStart;
                continue;
            }

            previousKey = key;
            lineStart = nextStart;
        }

        if (!any) return (text, rawOf);

        var sb = new StringBuilder(text.Length);
        var newRaw = new List<int>(rawOf.Count);
        for (int i = 0; i < text.Length; i++)
        {
            if (!keep[i]) continue;
            sb.Append(text[i]);
            newRaw.Add(rawOf[i]);
        }
        return (sb.ToString(), newRaw);
    }

    // ---- 作者话识别 ----

    private List<AuthorNote> FindAuthorNotes(string text, Regex regex, string ruleId, Dictionary<string, int> ruleHits)
    {
        var notes = new List<AuthorNote>();
        // 非空段落序列：(start, end, isNote)
        var paragraphs = new List<(int Start, int End, bool IsNote)>();
        int lineStart = 0;
        while (lineStart < text.Length)
        {
            int nl = text.IndexOf('\n', lineStart);
            bool hasNewline = nl >= 0;
            int contentEnd = hasNewline ? nl : text.Length;
            int nextStart = hasNewline ? nl + 1 : text.Length;
            string content = text[lineStart..contentEnd];
            if (content.Trim().Length > 0)
            {
                string normalized = Normalize(content).Text;
                bool isNote = false;
                try
                {
                    isNote = TailNoteStartRegex.IsMatch(normalized) || regex.IsMatch(normalized);
                }
                catch (RegexMatchTimeoutException) when (!_strictTimeouts) { isNote = false; }
                paragraphs.Add((lineStart, contentEnd, isNote));
            }
            lineStart = nextStart;
        }

        // 作者话一旦在某段开头命中，其后直到章末的全部段落都属于这一处作者话：
        // 中间不再逐段判断是否正文（例如两段 ps 之间说明加更情况的段落也并入同一处）。
        int first = paragraphs.FindIndex(p => p.IsNote);
        if (first < 0) return notes;

        int last = paragraphs.Count - 1;
        var ranges = new List<TextRange>(last - first + 1);
        int chars = 0;
        for (int i = first; i <= last; i++)
        {
            var para = paragraphs[i];
            ranges.Add(new TextRange(para.Start, para.End));
            for (int k = para.Start; k < para.End; k++)
                if (!char.IsWhiteSpace(text[k])) chars++;
        }
        if (chars > 0)
        {
            notes.Add(new AuthorNote(0, paragraphs[first].Start, paragraphs[last].End, chars, ranges));
            AddHit(ruleHits, ruleId);
        }
        return notes;
    }

    // ---- 归一化（仅用于匹配） ----

    internal readonly record struct NormalizedLine(string Text, int[] Map);

    /// <summary>匹配前归一化：全角 ASCII → 半角、全角空格 → 空格、去掉零宽字符；Map 记录每个字符的原下标。</summary>
    internal static NormalizedLine Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        var map = new List<int>(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (IsZeroWidth(c)) continue;
            sb.Append(ToHalfWidth(c));
            map.Add(i);
        }
        return new NormalizedLine(sb.ToString(), map.ToArray());
    }

    private static bool IsZeroWidth(char c)
        => c is '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF';

    private static char ToHalfWidth(char c)
    {
        if (c >= '\uFF01' && c <= '\uFF5E') return (char)(c - 0xFEE0);
        if (c == '\u3000') return ' ';
        return c;
    }
}
