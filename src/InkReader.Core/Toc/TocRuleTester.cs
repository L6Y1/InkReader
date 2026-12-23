using InkReader.Core.Rules;

namespace InkReader.Core.Toc;

public enum TocRuleTestStatus
{
    Ok,
    NoMatch,
    EmptySample,
    InvalidPattern,
    Timeout,
    InvalidTemplate,
}

/// <summary>目录规则测试区的一次计算结果：逐行命中的预览文本（「章节 · 标题」/「卷 · 标题」）。</summary>
public sealed record TocRuleTestResult(
    TocRuleTestStatus Status,
    string Preview,
    int MatchCount,
    string? Error);

/// <summary>
/// 目录规则测试区：用与真实索引相同的 <see cref="TocRuleEngine"/> 逐行试跑一条规则
/// （去首尾空白与装饰符、40 字上限、整行锚定、内置防误判、标题模板展开），
/// 单次匹配限时 <see cref="RegexSafety.MatchTimeout"/>。不写库、不影响当前书。
/// </summary>
public static class TocRuleTester
{
    public static TocRuleTestResult Test(TocRule rule, string sample)
    {
        string text = sample ?? string.Empty;
        if (text.Length == 0)
            return new TocRuleTestResult(TocRuleTestStatus.EmptySample, string.Empty, 0, null);

        if (!RegexSafety.TryCompileWholeLine(rule.Pattern, out _, out string? compileError))
            return new TocRuleTestResult(TocRuleTestStatus.InvalidPattern, string.Empty, 0, compileError);

        var probe = rule.Clone();
        probe.Enabled = true;
        var engine = TocRuleEngine.Create([probe]);

        var preview = new List<string>();
        foreach (string rawLine in SplitLines(text))
        {
            if (engine.TryMatchCore(rawLine, strict: true, out var match, out string? error))
            {
                string kind = match.Kind == TocRuleKind.Volume ? "卷" : "章节";
                preview.Add($"{kind} · {match.Title}");
            }
            else if (error is not null)
            {
                bool timeout = error.StartsWith("匹配超时", StringComparison.Ordinal);
                return new TocRuleTestResult(
                    timeout ? TocRuleTestStatus.Timeout : TocRuleTestStatus.InvalidTemplate,
                    string.Empty, 0, error);
            }
        }

        return preview.Count > 0
            ? new TocRuleTestResult(TocRuleTestStatus.Ok, string.Join("\n", preview), preview.Count, null)
            : new TocRuleTestResult(TocRuleTestStatus.NoMatch, string.Empty, 0, null);
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        int start = 0;
        while (start <= text.Length)
        {
            int nl = text.IndexOf('\n', start);
            int end = nl >= 0 ? nl : text.Length;
            if (end > start && text[end - 1] == '\r') end--;
            yield return text[start..end];
            if (nl < 0) yield break;
            start = nl + 1;
        }
    }
}
