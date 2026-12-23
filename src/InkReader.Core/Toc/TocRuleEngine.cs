using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using InkReader.Core.Chaptering;
using InkReader.Core.Rules;

namespace InkReader.Core.Toc;

/// <summary>
/// 目录规则编译快照：按给定顺序逐条尝试整行匹配，先命中先生效，线程安全。
/// 匹配前统一做去首尾空白与两侧装饰符、40 字上限；内置规则附带防误判保护。
/// </summary>
public sealed class TocRuleEngine
{
    /// <summary>标题行最大长度（去装饰后超过视为正文）。与索引器共用同一口径。</summary>
    public const int MaxHeadingLength = 40;

    private sealed class CompiledRule
    {
        public required TocRule Rule { get; init; }
        public required Regex? Regex { get; init; }
        public required TocRuleGuard Guard { get; init; }
    }

    private readonly List<CompiledRule> _rules;

    /// <summary>没有任何规则的恒不匹配引擎。</summary>
    public static TocRuleEngine Empty { get; } = new([]);

    /// <summary>仅 5 条内置默认规则的引擎（不传规则的调用方与既有测试使用）。</summary>
    public static TocRuleEngine Default { get; } = Create(BuiltinTocRules.CreateDefaults());

    /// <summary>本引擎包含的启用规则（快照顺序即匹配顺序）。</summary>
    public IReadOnlyList<TocRule> Rules { get; }

    /// <summary>
    /// 规则指纹：对有序启用规则的 Id、类型、正则、标题模板与内置守卫计算 SHA-256（禁用规则不参与）。
    /// 章节索引缓存据此判断目录是否仍与当前规则一致。
    /// </summary>
    public string Fingerprint { get; }

    private TocRuleEngine(List<CompiledRule> rules)
    {
        _rules = rules;
        Rules = rules.Select(r => r.Rule).ToList();
        Fingerprint = ComputeFingerprint(rules);
    }

    /// <summary>
    /// 从规则集合创建引擎（忽略未启用、正则非法的规则；运行期非法 / 超时的规则不阻断索引）。
    /// 传入顺序即匹配优先级。
    /// </summary>
    public static TocRuleEngine Create(IEnumerable<TocRule> rules)
    {
        var compiled = new List<CompiledRule>();
        foreach (var source in rules)
        {
            if (!source.Enabled) continue;
            var rule = source.Clone();
            var guard = BuiltinTocRules.GuardOf(rule);
            RegexSafety.TryCompileWholeLine(rule.Pattern, out var regex, out _);
            if (regex is null) continue;
            compiled.Add(new CompiledRule { Rule = rule, Regex = regex, Guard = guard });
        }
        return compiled.Count == 0 ? Empty : new TocRuleEngine(compiled);
    }

    private static string ComputeFingerprint(List<CompiledRule> rules)
    {
        if (rules.Count == 0) return string.Empty;
        var sb = new StringBuilder();
        foreach (var r in rules)
        {
            sb.Append(r.Rule.Id).Append('\u001f')
              .Append((int)r.Rule.Kind).Append('\u001f')
              .Append(r.Rule.Pattern).Append('\u001f')
              .Append(r.Rule.TitleTemplate).Append('\u001f')
              .Append((int)r.Guard).Append('\u001e');
        }
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash);
    }

    /// <summary>判断一行是否为目录标题。返回 false 表示不是标题或命中规则被防误判保护拒绝。</summary>
    public bool TryMatch(string line, out TocMatchResult result)
        => TryMatchCore(line, strict: false, out result, out _);

    /// <summary>严格模式：正则超时、标题模板展开失败返回 false 并给出错误文案（规则测试区使用）。</summary>
    internal bool TryMatchCore(string line, bool strict, out TocMatchResult result, out string? error)
    {
        result = default;
        error = null;

        string text = TocRuleGuards.StripDecoration(line ?? string.Empty);
        if (text.Length == 0 || text.Length > MaxHeadingLength) return false;

        foreach (var compiled in _rules)
        {
            if (compiled.Regex is null) continue;
            Match match;
            try
            {
                match = compiled.Regex.Match(text);
            }
            catch (RegexMatchTimeoutException)
            {
                if (strict)
                {
                    error = "匹配超时，请简化规则";
                    return false;
                }
                continue;
            }
            if (!match.Success) continue;
            if (!TocRuleGuards.Accept(compiled.Guard, text, match)) continue;

            string title = text;
            string template = compiled.Rule.TitleTemplate ?? string.Empty;
            if (template.Length > 0)
            {
                if (!ValidateTemplate(compiled.Regex, template, out string? templateError))
                {
                    if (strict)
                    {
                        error = templateError;
                        return false;
                    }
                    // 运行期遇到非法模板：回落为整行原文，不影响索引
                }
                else
                {
                    try
                    {
                        string rendered = match.Result(template).Trim();
                        if (rendered.Length > 0) title = rendered;
                    }
                    catch (ArgumentException ex)
                    {
                        if (strict)
                        {
                            error = "标题模板无效：" + ex.Message;
                            return false;
                        }
                    }
                }
            }

            ChapterUnit? unit = ParseUnit(match, "unit");
            int? number = ParseNumber(match, "num");

            string? volumeTitle = null;
            ChapterUnit? volumeUnit = null;
            int? volumeNumber = null;
            if (compiled.Rule.Kind == TocRuleKind.Chapter)
            {
                var volumeGroup = match.Groups["volume"];
                if (volumeGroup.Success)
                {
                    string vt = volumeGroup.Value.Trim();
                    if (vt.Length > 0)
                    {
                        volumeTitle = vt;
                        volumeUnit = ParseUnit(match, "vol_unit");
                        volumeNumber = ParseNumber(match, "vol_num");
                    }
                }
            }

            result = new TocMatchResult(compiled.Rule.Id, compiled.Rule.Kind, title, unit, number,
                volumeTitle, volumeUnit, volumeNumber);
            return true;
        }
        return false;
    }

    /// <summary>校验标题模板里的 $数字 / ${名称} 引用都指向正则里存在的捕获组，避免保存后展开失败。</summary>
    private static bool ValidateTemplate(Regex regex, string template, out string? error)
    {
        error = null;
        int[] numbers = regex.GetGroupNumbers();
        string[] names = regex.GetGroupNames();
        for (int i = 0; i < template.Length; i++)
        {
            if (template[i] != '$' || i + 1 >= template.Length) continue;
            char next = template[i + 1];
            if (next == '$') { i++; continue; }
            if (next == '{')
            {
                int close = template.IndexOf('}', i + 2);
                if (close < 0)
                {
                    error = "标题模板无效：${ 缺少右花括号";
                    return false;
                }
                string name = template[(i + 2)..close];
                if (!IsValidReference(name, numbers, names))
                {
                    error = $"标题模板无效：未找到捕获组 {name}";
                    return false;
                }
                i = close;
            }
            else if (char.IsAsciiDigit(next))
            {
                int j = i + 1;
                while (j < template.Length && char.IsAsciiDigit(template[j])) j++;
                string digits = template[(i + 1)..j];
                if (!IsValidReference(digits, numbers, names))
                {
                    error = $"标题模板无效：未找到捕获组 {digits}";
                    return false;
                }
                i = j - 1;
            }
        }
        return true;
    }

    private static bool IsValidReference(string token, int[] numbers, string[] names)
    {
        if (token.Length == 0) return false;
        if (int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
            return numbers.Contains(number);
        return names.Contains(token, StringComparer.Ordinal);
    }

    private static int? ParseNumber(Match match, string groupName)
    {
        var group = match.Groups[groupName];
        if (!group.Success) return null;
        return ChapterNumerals.TryParse(group.Value, out int value) ? value : null;
    }

    private static ChapterUnit? ParseUnit(Match match, string groupName)
    {
        var group = match.Groups[groupName];
        if (!group.Success || group.Length == 0) return null;
        return ChapterUnits.TryParse(group.Value[0], out var unit) ? unit : null;
    }
}
