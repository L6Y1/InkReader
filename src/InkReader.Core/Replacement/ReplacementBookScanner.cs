using InkReader.Core.IO;

namespace InkReader.Core.Replacement;

/// <summary>后台扫描进度（已完成章数 / 总章数）。</summary>
public readonly record struct ReplacementScanProgress(int Done, int Total);

/// <summary>候选水印：在若干章的开头 / 结尾反复出现的行。</summary>
public sealed record ReplacementCandidate(string Text, int Chapters, int TotalChapters);

/// <summary>一本书的净化扫描结果：统计、逐规则命中与候选水印。</summary>
public sealed class ReplacementBookReport
{
    public int Chapters { get; init; }
    public int DeletedLines { get; init; }
    public int InlineHits { get; init; }
    public int DuplicateParagraphs { get; init; }
    public int AuthorNotes { get; init; }
    public int TitleCleaned { get; init; }
    public IReadOnlyDictionary<string, int> RuleHits { get; init; } = new Dictionary<string, int>();
    public IReadOnlyList<ReplacementCandidate> Candidates { get; init; } = [];

    public bool IsEmpty => DeletedLines == 0 && InlineHits == 0 && DuplicateParagraphs == 0
                           && AuthorNotes == 0 && TitleCleaned == 0;
}

/// <summary>
/// 后台扫描一本书：逐章读取原文、用当前引擎净化并汇总统计，同时从各章首尾高频行学习候选水印。
/// 只读不写；可由调用方取消（换书 / 改规则）。单章净化在读取时即时完成，不缓存全书记忆。
/// </summary>
public static class ReplacementBookScanner
{
    /// <summary>候选至少出现在 3 章。</summary>
    public const int MinCandidateChapters = 3;

    /// <summary>候选至少要出现在 20% 的章节里。</summary>
    public const double MinCandidateRatio = 0.2;

    private const int CandidateMinChars = 4;
    private const int CandidateMaxChars = 80;
    private const int CandidateLinesPerEdge = 2;
    private const int MaxCandidates = 5;

    /// <summary>候选比较键：去首尾空白并做匹配前归一化（全角→半角、去零宽）。</summary>
    public static string CandidateKey(string line)
        => ReplacementEngine.Normalize((line ?? string.Empty).Trim()).Text;

    public static async Task<ReplacementBookReport> ScanAsync(
        BookContext book,
        ReplacementEngine engine,
        IReadOnlyCollection<string>? ignoredCandidates = null,
        IProgress<ReplacementScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(engine);

        int total = book.Index.Chapters.Count;
        var ignored = ignoredCandidates is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(ignoredCandidates, StringComparer.Ordinal);

        int deletedLines = 0, inlineHits = 0, duplicateParas = 0, authorNotes = 0, titleCleaned = 0;
        var ruleHits = new Dictionary<string, int>(StringComparer.Ordinal);
        var candidateCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var candidateSamples = new Dictionary<string, string>(StringComparer.Ordinal);

        for (int c = 0; c < total; c++)
        {
            ct.ThrowIfCancellationRequested();
            var entry = book.Index.Chapters[c];
            string raw = await book.LoadChapterTextAsync(c, ct).ConfigureAwait(false);

            if (engine.HasBodyRules)
            {
                var cleaned = engine.CleanChapter(raw);
                deletedLines += cleaned.DeletedLines;
                inlineHits += cleaned.InlineHits;
                duplicateParas += cleaned.DuplicateParagraphs;
                authorNotes += cleaned.Notes.Count;
                MergeHits(ruleHits, cleaned.RuleHits);
                LearnCandidates(raw, entry.Title, engine, candidateCounts, candidateSamples);
            }

            var title = engine.CleanTitle(entry.Title);
            if (title.Changed) titleCleaned++;
            MergeHits(ruleHits, title.RuleHits);

            progress?.Report(new ReplacementScanProgress(c + 1, total));
        }

        var candidates = new List<ReplacementCandidate>();
        int threshold = Math.Max(MinCandidateChapters, (int)Math.Ceiling(total * MinCandidateRatio));
        foreach (var (key, count) in candidateCounts)
        {
            if (count < threshold) continue;
            if (ignored.Contains(key)) continue;
            string sample = candidateSamples[key];
            if (engine.MatchesLineRule(sample)) continue;   // 已被启用中的整行规则处理，无需再列候选
            candidates.Add(new ReplacementCandidate(sample.Trim(), count, total));
        }
        candidates.Sort((a, b) =>
        {
            int byCount = b.Chapters.CompareTo(a.Chapters);
            return byCount != 0 ? byCount : string.CompareOrdinal(a.Text, b.Text);
        });
        if (candidates.Count > MaxCandidates) candidates.RemoveRange(MaxCandidates, candidates.Count - MaxCandidates);

        return new ReplacementBookReport
        {
            Chapters = total,
            DeletedLines = deletedLines,
            InlineHits = inlineHits,
            DuplicateParagraphs = duplicateParas,
            AuthorNotes = authorNotes,
            TitleCleaned = titleCleaned,
            RuleHits = ruleHits,
            Candidates = candidates,
        };
    }

    private static void MergeHits(Dictionary<string, int> total, IReadOnlyDictionary<string, int> hits)
    {
        foreach (var (ruleId, count) in hits)
        {
            total.TryGetValue(ruleId, out int current);
            total[ruleId] = current + count;
        }
    }

    /// <summary>
    /// 取一章最前 / 最后各若干行作为候选水印样本（排除与章标题相同的行）。
    /// 作者话起始行（PS、作者有话说等）不算候选水印，也不占用首尾取样行数——
    /// 章末作者话常覆盖到章末，需越过它继续向内取真正的水印候选行。
    /// </summary>
    private static void LearnCandidates(string raw, string chapterTitle, ReplacementEngine engine,
        Dictionary<string, int> counts, Dictionary<string, string> samples)
    {
        var lines = SplitNonEmptyLines(raw);
        if (lines.Count == 0) return;
        string titleKey = CandidateKey(chapterTitle);
        var seenInChapter = new HashSet<string>(StringComparer.Ordinal);

        void Consider(string line)
        {
            string trimmed = line.Trim();
            if (trimmed.Length < CandidateMinChars || trimmed.Length > CandidateMaxChars) return;
            if (!HasWordContent(trimmed)) return;
            string key = CandidateKey(trimmed);
            if (key.Length == 0 || key == titleKey) return;
            if (!seenInChapter.Add(key)) return;
            counts.TryGetValue(key, out int n);
            counts[key] = n + 1;
            if (!samples.ContainsKey(key)) samples[key] = trimmed;
        }

        int taken = 0;
        for (int i = 0; i < lines.Count && taken < CandidateLinesPerEdge; i++)
        {
            if (engine.IsAuthorNoteStart(lines[i])) continue;
            Consider(lines[i]);
            taken++;
        }
        taken = 0;
        for (int i = lines.Count - 1; i >= 0 && taken < CandidateLinesPerEdge; i--)
        {
            if (engine.IsAuthorNoteStart(lines[i])) continue;
            Consider(lines[i]);
            taken++;
        }
    }

    private static List<string> SplitNonEmptyLines(string raw)
    {
        var list = new List<string>();
        int start = 0;
        while (start < raw.Length)
        {
            int nl = raw.IndexOf('\n', start);
            int end = nl >= 0 ? nl : raw.Length;
            if (end > start && raw[end - 1] == '\r') end--;
            if (raw.AsSpan(start, end - start).Trim().Length > 0) list.Add(raw[start..end]);
            if (nl < 0) break;
            start = nl + 1;
        }
        return list;
    }

    private static bool HasWordContent(string text)
    {
        foreach (char c in text)
            if (char.IsLetterOrDigit(c) || c >= 0x4E00) return true;
        return false;
    }
}
