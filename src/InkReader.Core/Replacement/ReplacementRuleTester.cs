using System.Text.RegularExpressions;

namespace InkReader.Core.Replacement;

public enum ReplacementRuleTestStatus
{
    Ok,
    NoMatch,
    EmptySample,
    InvalidPattern,
    Timeout,
}

/// <summary>规则编辑界面测试区的一次计算结果。</summary>
public sealed record ReplacementRuleTestResult(
    ReplacementRuleTestStatus Status,
    string Preview,
    int MatchCount,
    string? Error);

/// <summary>
/// 规则测试区：用与运行时完全相同的 <see cref="ReplacementEngine"/> 在示例文本上试跑一条规则，
/// 单次匹配限时 <see cref="ReplacementEngine.MatchTimeout"/>。不写库、不影响当前书。
/// </summary>
public static class ReplacementRuleTester
{
    public static ReplacementRuleTestResult Test(ReplacementRule rule, string sample)
    {
        if (string.IsNullOrEmpty(sample)) return new ReplacementRuleTestResult(ReplacementRuleTestStatus.EmptySample, sample ?? string.Empty, 0, null);

        if (!rule.IsDuplicateFolder)
        {
            if (string.IsNullOrEmpty(rule.Pattern))
                return new ReplacementRuleTestResult(ReplacementRuleTestStatus.InvalidPattern, sample, 0, "请填写匹配正则");
            try
            {
                _ = new Regex(rule.Pattern, RegexOptions.CultureInvariant, ReplacementEngine.MatchTimeout);
            }
            catch (ArgumentException ex)
            {
                return new ReplacementRuleTestResult(ReplacementRuleTestStatus.InvalidPattern, sample, 0, "正则表达式无效：" + ex.Message);
            }
        }

        var probe = rule.Clone();
        probe.Enabled = true;

        ReplacementEngine engine;
        try
        {
            engine = ReplacementEngine.Create([probe], strictTimeouts: true);
        }
        catch (ArgumentException ex)
        {
            return new ReplacementRuleTestResult(ReplacementRuleTestStatus.InvalidPattern, sample, 0, "正则表达式无效：" + ex.Message);
        }

        try
        {
            if (probe.Target == ReplacementTarget.Title)
            {
                var title = engine.CleanTitle(sample);
                return title.MatchCount > 0
                    ? new ReplacementRuleTestResult(ReplacementRuleTestStatus.Ok, title.Title, title.MatchCount, null)
                    : new ReplacementRuleTestResult(ReplacementRuleTestStatus.NoMatch, sample, 0, null);
            }

            var chapter = engine.CleanChapter(sample);
            if (probe.IsAuthorNoteFolder)
            {
                if (chapter.Notes.Count == 0)
                    return new ReplacementRuleTestResult(ReplacementRuleTestStatus.NoMatch, sample, 0, null);
                // 作者话在正文中保留原文，预览里替换为折叠条以便直观看到效果
                string preview = chapter.Text;
                for (int i = chapter.Notes.Count - 1; i >= 0; i--)
                {
                    var note = chapter.Notes[i];
                    preview = string.Concat(preview.AsSpan(0, note.Start),
                        $"▸ 作者话 · {note.CharCount} 字 · 点按展开",
                        preview.AsSpan(note.End));
                }
                return new ReplacementRuleTestResult(ReplacementRuleTestStatus.Ok, preview, chapter.Notes.Count, null);
            }

            int count = 0;
            foreach (int value in chapter.RuleHits.Values) count += value;
            return count > 0
                ? new ReplacementRuleTestResult(ReplacementRuleTestStatus.Ok, chapter.Text, count, null)
                : new ReplacementRuleTestResult(ReplacementRuleTestStatus.NoMatch, sample, 0, null);
        }
        catch (RegexMatchTimeoutException)
        {
            return new ReplacementRuleTestResult(ReplacementRuleTestStatus.Timeout, string.Empty, 0, "匹配超时，请简化规则");
        }
        catch (ArgumentException ex)
        {
            return new ReplacementRuleTestResult(ReplacementRuleTestStatus.InvalidPattern, sample, 0, "正则表达式无效：" + ex.Message);
        }
    }
}
